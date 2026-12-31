// Visual Pinball Engine
// Copyright (C) 2023 freezy and VPE Team
// https://github.com/freezy/VisualPinball.Engine
//
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime;
using System.Threading;
using NLog;
using Unity.Mathematics;
using Logger = NLog.Logger;
using VisualPinball.Engine.Common;
using VisualPinball.Unity;

namespace VisualPinball.Unity.Simulation
{
	/// <summary>
	/// High-performance simulation thread that runs physics and PinMAME
	/// at 1000 Hz (1ms per tick) independent of rendering frame rate.
	///
	/// Goals:
	/// - Sub-millisecond input latency
	/// - Decoupled from rendering
	/// - Allocation-free hot path
	/// - Lock-free communication with main thread
	/// </summary>
	public class SimulationThread : IDisposable
	{
		private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
		private const string LogPrefix = "[VPE]";

		#region Constants

		private const long TickIntervalUsec = 1000; // 1ms = 1000 microseconds
		private const long BusyWaitThresholdUsec = 25; // Keep active spin short to avoid starving render/main thread

		/// <summary>
		/// Maximal tick backlog the loop replays after a stall. Missed ticks beyond
		/// this are dropped from the timetable instead of being run back to back,
		/// which would otherwise fast-forward the game at several times real time
		/// until the timetable is caught up (a 1.5 s stall used to replay as ~1.5 s
		/// of physics at 4-5x). Dropping only shortens the timetable; the simulation
		/// clock itself is not advanced, so dropping never pushes it ahead of Unity's
		/// scaled clock. If Unity time got ahead during the stall, the regular main-thread
		/// clock sync in <see cref="SimulationTick"/> catches up in short batches
		/// with inputs, outputs and snapshots serviced between them.
		/// The bound is generous enough to absorb frame hitches and sleep jitter
		/// unnoticed, and short enough that a skip reads as a brief hitch.
		/// </summary>
		private const long MaxBacklogUsec = 100_000;
		private const int MaxCoilOutputsPerTick = 128;

		#endregion

		#region Fields

		private readonly PhysicsEngine _physicsEngine;
		private readonly IGamelogicEngine _gamelogicEngine;
		private readonly IGamelogicTimeFence _timeFence;
		private readonly IGamelogicCoilOutputFeed _coilOutputFeed;
		private readonly IGamelogicSharedStateWriter _sharedStateWriter;
		private readonly IGamelogicPerformanceStats _gamelogicPerformanceStats;
		private readonly IGamelogicLatencyStats _gamelogicLatencyStats;
		private readonly IGamelogicInputDispatcher _inputDispatcher;
		private readonly RealtimeOutputPoll _realtimeOutputs;
		private readonly Action<string, float> _simulationCoilDispatcher;
		private readonly InputEventBuffer _inputBuffer;
		private readonly SimulationState _sharedState;
		private readonly System.Random _nudgeRandom = new System.Random();
		private readonly List<bool> _pendingPlumbTiltEvents = new List<bool>(8);

		private Thread _thread;
		private volatile bool _running = false;
		// Dispose came while the thread still ran: what it uses is freed once a later Stop sees it end.
		private bool _disposePending;
		private bool _disposed;
		// frees the trace that a stop abandoned because the thread still ran
		private Action _freeAbandonedTrace;
		// runs first thing on the simulation thread, so a test can hold it there
		internal Action WorkerStartedForTests;
		private volatile bool _paused = false;
		private volatile Exception _fault;

		// Timing (Stopwatch ticks - avoids high-frequency P/Invoke)
		private readonly long _tickIntervalTicks;
		private readonly long _busyWaitThresholdTicks;
		private readonly long _preciseSleepThresholdTicks;
		private readonly long _maxBacklogTicks;
		private long _lastTickTicks;
		private long _simulationTimeUsec;
		private long _droppedBacklogUsec;
		private bool _rebaseTimetable;
		private bool _catchingUp;
		private long _lastTimeFenceUsec = long.MinValue;
		private long _lastTimeFenceIntervalUsec;
		private long _lastSimulationTickDurationUsec;
		private long _lastSnapshotCopyUsec;
		private long _lastSwitchDispatchUsec;
		private long _lastFlipperInputUsec;
		private long _lastCoilDispatchUsec;
		private double _simulationClockScale = 1.0;
		private long _latestMainThreadClockUsec;
		private volatile bool _hasMainThreadClockSync;

		// Input state tracking (allocation-free indexed arrays). _actionStates is the state the
		// game sees: the physical state combined with synthetic presses (the auto plunger's
		// Launch Ball). _physicalActionStates is what the native poller reported.
		private readonly bool[] _actionStates;
		private readonly bool[] _physicalActionStates;
		// What the external sources (e.g. VR controllers) hold, merged into _actionStates with the physical state.
		private readonly ExternalInputHolds _externalHolds;
		// a new one with every queue assigned; the simulation thread lets go of the holds when it sees another one
		private sealed class ExternalInputAttachment
		{
			public readonly ExternalInputQueue Queue;
			public ExternalInputAttachment(ExternalInputQueue queue) => Queue = queue;
		}
		private volatile ExternalInputAttachment _externalInput;
		private ExternalInputAttachment _drainedExternalInput;
		// set on a new start, before the thread runs: the next drain lets go of the holds
		private volatile bool _releaseExternalHolds;
		// external events of this tick applied after the native input, in order (allocation-free after warm-up)
		private readonly List<(int source, int action, bool pressed)> _deferredExternalEvents = new(64);
		private AutoPlungerLaunchTracker _autoPlungerLaunchTracker;
		private bool _autoPlungerLaunchHeld;
		// Switches driven by each input action. An action can drive several switches (e.g. a lower
		// and an upper flipper switch on the same button), each with its own polarity and state.
		private readonly InputSwitchBinding[][] _actionBindings;

		// Hardware-rule wires that connect an input action to a simulation-thread-capable coil (e.g. a
		// P-ROC flipper: "Left Flipper" -> flipper main coil). The native input poller dispatches these
		// on the simulation thread so the coil energizes in the same tick as the key, instead of relying
		// on the managed Input System callback (which the native path bypasses). Guarded by its own lock:
		// registration happens on the main thread when rules are (de)installed, dispatch on the sim thread
		// only on an actual input transition, so contention is negligible.
		private readonly Dictionary<int, List<ISimulationThreadCoil>> _actionWireCoils = new();
		private readonly object _actionWireCoilLock = new object();
		private volatile bool _inputMappingsBuilt;
		private volatile InputSwitchMapping[] _inputSwitchMappings;

		// Statistics
		private long _tickCount = 0;
		private long _inputEventsProcessed = 0;
		private long _inputEventsDropped = 0;

		private volatile bool _gamelogicStarted;
		private volatile bool _needsInitialSwitchSync;
		private bool _externalSwitchQueueWarningIssued;
		private bool _externalSwitchQueueDropWarningIssued;

		private readonly object _externalSwitchQueueLock = new object();
		private readonly Queue<PendingSwitchEvent> _externalSwitchQueue = new Queue<PendingSwitchEvent>(128);
		private const int MaxExternalSwitchQueueSize = 8192;

		private readonly struct PendingSwitchEvent
		{
			public readonly string SwitchId;
			public readonly bool IsClosed;

			public PendingSwitchEvent(string switchId, bool isClosed)
			{
				SwitchId = switchId;
				IsClosed = isClosed;
			}
		}

		#endregion

		#region Constructor

		public SimulationThread(PhysicsEngine physicsEngine, IGamelogicEngine gamelogicEngine,
			Action<string, float> simulationCoilDispatcher)
		{
			_physicsEngine = physicsEngine ?? throw new ArgumentNullException(nameof(physicsEngine));
			_gamelogicEngine = gamelogicEngine;
			_timeFence = gamelogicEngine as IGamelogicTimeFence;
			_coilOutputFeed = gamelogicEngine as IGamelogicCoilOutputFeed;
			_sharedStateWriter = gamelogicEngine as IGamelogicSharedStateWriter;
			_gamelogicPerformanceStats = gamelogicEngine as IGamelogicPerformanceStats;
			_gamelogicLatencyStats = gamelogicEngine as IGamelogicLatencyStats;
			_inputDispatcher = GamelogicInputDispatcherFactory.Create(gamelogicEngine);
			_realtimeOutputs = RealtimeOutputPoll.For(gamelogicEngine);
			_simulationCoilDispatcher = simulationCoilDispatcher;

			_inputBuffer = new InputEventBuffer(1024);
			_sharedState = new SimulationState();

			// Precompute timing constants
			_tickIntervalTicks = (Stopwatch.Frequency * TickIntervalUsec) / 1_000_000;
			_busyWaitThresholdTicks = (Stopwatch.Frequency * BusyWaitThresholdUsec) / 1_000_000;
			_preciseSleepThresholdTicks = (Stopwatch.Frequency * (SimulationSleep.MarginUsec + BusyWaitThresholdUsec)) / 1_000_000;
			_maxBacklogTicks = (Stopwatch.Frequency * MaxBacklogUsec) / 1_000_000;
			if (_tickIntervalTicks <= 0) {
				_tickIntervalTicks = 1;
			}

			// Initialize input state + mapping arrays
			var actionCount = Enum.GetValues(typeof(NativeInputApi.InputAction)).Length;
			_actionStates = new bool[actionCount];
			_physicalActionStates = new bool[actionCount];
			_externalHolds = new ExternalInputHolds(actionCount);
			_actionBindings = new InputSwitchBinding[actionCount][];
			_needsInitialSwitchSync = true;

			if (_gamelogicEngine != null) {
				_gamelogicEngine.OnStarted += OnGamelogicStarted;
			}
		}

		#endregion

		#region Public API

		/// <summary>
		/// Start the simulation thread.
		/// </summary>
		/// <remarks><b>Thread:</b> Main thread only.</remarks>
		/// <exception cref="InvalidOperationException">The thread of an earlier run is still going, because
		/// <see cref="Stop"/> did not see it end, or the simulation was disposed.</exception>
		public void Start() => Start(false);

		/// <summary>
		/// Starts the simulation thread, paused if asked to, e.g. when the host paused before gameplay started.
		/// </summary>
		/// <remarks><b>Thread:</b> Main thread only.</remarks>
		public void Start(bool paused)
		{
			if (_running) return;
			if (_disposed || _disposePending) {
				throw new ObjectDisposedException(nameof(SimulationThread));
			}
			if (_thread != null && !AwaitExit(0, false)) {
				// two threads would step the same physics
				throw new InvalidOperationException("The simulation thread of the last run has not ended yet.");
			}

			_running = true;
			_paused = paused;
			_fault = null;
			NativeInputManager.GamePaused = paused;
			// nothing from before this start: no queued press, no hold
			_externalInput?.Queue?.Clear();
			_releaseExternalHolds = true;
			UpdateExternalInputGate();
			_gamelogicStarted = _gamelogicEngine != null;
			_lastTickTicks = Stopwatch.GetTimestamp();
			_simulationTimeUsec = _hasMainThreadClockSync ? Interlocked.Read(ref _latestMainThreadClockUsec) : 0;
			_lastTimeFenceUsec = long.MinValue;
			_tickCount = 0;
			_inputEventsProcessed = 0;
			_inputEventsDropped = 0;
			_needsInitialSwitchSync = true;

			SimulationTrace.Begin();

			_thread = new Thread(SimulationThreadFunc)
			{
				Name = "VPE Simulation Thread",
				IsBackground = true,
				Priority = ThreadPriority.AboveNormal
			};
			_thread.Start();

			Logger.Info($"{LogPrefix} [SimulationThread] Started at 1000 Hz");
		}

		/// <summary>
		/// The exception that stopped the simulation thread, or null while it runs fine.
		/// </summary>
		/// <remarks><b>Thread:</b> Any thread.</remarks>
		public Exception Fault => _fault;

		/// <summary>
		/// How long <see cref="Stop"/> waits for the thread to end by default.
		/// </summary>
		public const int DefaultStopTimeoutMs = 5000;

		/// <summary>
		/// Whether the thread of the last <see cref="Start"/> still runs. It does after a <see cref="Stop"/> that
		/// returned false, until a later <see cref="Stop"/> sees it end.
		/// </summary>
		/// <remarks><b>Thread:</b> Main thread only.</remarks>
		public bool WorkerAlive => _thread != null && _thread.IsAlive;

		/// <summary>
		/// Stop the simulation thread, and wait for it to end.
		/// </summary>
		/// <param name="timeoutMs">How long to wait for the thread to end.</param>
		/// <returns>Whether the thread has ended, or never ran. When it hasn't, it may still be stepping the
		/// physics: a later call waits for it again, and nothing may start that the thread would race.</returns>
		/// <remarks><b>Thread:</b> Main thread only.</remarks>
		public bool Stop(int timeoutMs = DefaultStopTimeoutMs)
		{
			// a session left from the pause menu must not keep the next one's input gated
			NativeInputManager.GamePaused = false;
			if (!_running) {
				// a thread that an earlier stop gave up on
				return _thread == null || AwaitExit(timeoutMs, false);
			}

			_running = false;
			UpdateExternalInputGate();
			var exited = AwaitExit(timeoutMs, true);

			while (_inputNotifications.TryDequeue(out _)) { }
			Logger.Info($"{LogPrefix} [SimulationThread] Stopped after {_tickCount} ticks, {_inputEventsProcessed} input events, {_inputEventsDropped} dropped");
			return exited;
		}

		// Waits for the thread that _running no longer keeps going. Ends the trace when it's the first wait.
		private bool AwaitExit(int timeoutMs, bool firstWait)
		{
			var exited = !_thread.IsAlive || _thread.Join(math.max(0, timeoutMs));
			if (!exited) {
				if (firstWait) {
					// the thread may still be writing into the trace buffers; never free them under it
					Logger.Warn($"{LogPrefix} [SimulationThread] Thread did not exit within {timeoutMs} ms, abandoning the simulation trace.");
					_freeAbandonedTrace = SimulationTrace.Abandon();
				}
				return false;
			}
			if (firstWait) {
				SimulationTrace.End();
			} else {
				Logger.Info($"{LogPrefix} [SimulationThread] The thread has exited after all.");
				if (_freeAbandonedTrace != null) {
					// waits for a summary that may be writing its file: not on the main thread
					System.Threading.Tasks.Task.Run(_freeAbandonedTrace);
					_freeAbandonedTrace = null;
				}
			}
			_thread = null;
			if (_disposePending) {
				ReleaseResources();
			}
			return true;
		}

		/// <summary>
		/// Pause the simulation (for debugging).
		/// </summary>
		/// <remarks><b>Thread:</b> Main thread only (sets volatile flag).</remarks>
		public void Pause()
		{
			NativeInputManager.GamePaused = true; // input stops at the source while paused
			_paused = true;
			UpdateExternalInputGate();
		}

		/// <summary>
		/// Resume the simulation.
		/// </summary>
		/// <remarks><b>Thread:</b> Main thread only (sets volatile flag).</remarks>
		public void Resume()
		{
			_paused = false;
			NativeInputManager.GamePaused = false;
			UpdateExternalInputGate();
		}

		/// <summary>
		/// The queue of gameplay input from sources other than the native poller, e.g. VR controllers. Their held
		/// state merges with the physical one: an action is down while any of them holds it.
		/// </summary>
		/// <remarks><b>Thread:</b> Main thread only.</remarks>
		public ExternalInputQueue ExternalInput {
			get => _externalInput?.Queue;
			set {
				var previous = _externalInput;
				if (previous?.Queue == value) {
					return;
				}
				if (previous?.Queue != null) {
					previous.Queue.AcceptsPresses = false;
					previous.Queue.Detach(previous);
				}
				// nothing from before it was attached, and what the old queue's sources held is let go of when the
				// simulation thread first drains this one
				value?.Clear();
				var attachment = new ExternalInputAttachment(value);
				value?.Attach(attachment);
				_externalInput = attachment;
				UpdateExternalInputGate();
			}
		}

		// Like the native input, external presses are only taken while the game runs.
		private void UpdateExternalInputGate()
		{
			var queue = ExternalInput;
			if (queue != null) {
				queue.AcceptsPresses = _running && !_paused;
			}
		}

		/// <summary>
		/// Enqueue an input event from the input polling thread.
		/// </summary>
		/// <remarks><b>Thread:</b> Native input polling thread (thread-safe via lock-free ring buffer).</remarks>
		public void EnqueueInputEvent(NativeInputApi.InputEvent evt)
		{
			// While paused (e.g. the in-game menu is open) input is menu-exclusive: drop it so held/pressed
			// keys don't accumulate in the ring buffer and flush into the game on resume.
			if (_paused) {
				return;
			}
			if (!_inputBuffer.TryEnqueue(evt)) {
				Interlocked.Increment(ref _inputEventsDropped);
			}
		}

		/// <summary>
		/// Get the current shared state (for main thread to read).
		/// Returns a peek at the current read buffer without acquiring a new
		/// one. The actual acquire happens in
		/// <see cref="PhysicsEngine.ApplyMovements"/> to avoid
		/// double-swapping per frame.
		/// </summary>
		/// <remarks><b>Thread:</b> Main thread only.</remarks>
		public ref readonly SimulationState.Snapshot GetSharedState()
		{
			return ref _sharedState.PeekReadBuffer();
		}

		/// <summary>
		/// The triple-buffered SimulationState, so the caller can pass it to
		/// <see cref="PhysicsEngine.SetSimulationState"/>.
		/// </summary>
		/// <remarks><b>Thread:</b> Main thread only (used during initialization).</remarks>
		public SimulationState SharedState => _sharedState;

		/// <summary>
		/// Dispatches plumb tilt state changes on the main thread through the
		/// table's plumb tilt component. Set by <see cref="SimulationThreadComponent"/>
		/// only when that component exists and is enabled by player settings.
		/// </summary>
		public Action<bool> MainThreadTiltDispatcher { get; set; }
		private sealed class TiltDispatchers
		{
			public readonly Action<bool> Physical;
			public readonly Action<bool> Simulated;

			public TiltDispatchers(Action<bool> physical, Action<bool> simulated)
			{
				Physical = physical;
				Simulated = simulated;
			}
		}

		private volatile TiltDispatchers _tiltDispatchers;
		public Action<string, bool> MainThreadInputObserver { get; set; }
		private readonly System.Collections.Concurrent.ConcurrentQueue<(int Action, bool Pressed, int Generation)> _inputNotifications = new();
		private int _inputNotificationGeneration;
		private int _observedInputNotificationGeneration;
		private volatile bool _publishInputNotifications = true;

		internal void ResetInputNotifications(bool? enabled = null)
		{
			if (enabled.HasValue) _publishInputNotifications = enabled.Value;
			Interlocked.Increment(ref _inputNotificationGeneration);
			while (_inputNotifications.TryDequeue(out _)) { }
		}

		internal static string GetInputActionName(int index) => (NativeInputApi.InputAction)index switch {
				NativeInputApi.InputAction.LeftFlipper => InputConstants.ActionLeftFlipper,
				NativeInputApi.InputAction.RightFlipper => InputConstants.ActionRightFlipper,
				NativeInputApi.InputAction.UpperLeftFlipper => InputConstants.ActionUpperLeftFlipper,
				NativeInputApi.InputAction.UpperRightFlipper => InputConstants.ActionUpperRightFlipper,
				NativeInputApi.InputAction.LeftMagnasave => InputConstants.ActionLeftMagnasave,
				NativeInputApi.InputAction.RightMagnasave => InputConstants.ActionRightMagnasave,
				NativeInputApi.InputAction.Start => InputConstants.ActionStartGame,
				NativeInputApi.InputAction.Plunge => InputConstants.ActionPlunger,
				NativeInputApi.InputAction.PlungerAnalog => InputConstants.ActionPlungerAnalog,
				NativeInputApi.InputAction.CoinInsert1 => InputConstants.ActionInsertCoin1,
				NativeInputApi.InputAction.CoinInsert2 => InputConstants.ActionInsertCoin2,
				NativeInputApi.InputAction.CoinInsert3 => InputConstants.ActionInsertCoin3,
				NativeInputApi.InputAction.CoinInsert4 => InputConstants.ActionInsertCoin4,
				NativeInputApi.InputAction.CoinDoor => InputConstants.ActionCoinDoorOpenClose,
				NativeInputApi.InputAction.Service1 => InputConstants.ActionCoinDoorCancel,
				NativeInputApi.InputAction.Service2 => InputConstants.ActionCoinDoorDown,
				NativeInputApi.InputAction.Service3 => InputConstants.ActionCoinDoorUp,
				NativeInputApi.InputAction.Service4 => InputConstants.ActionCoinDoorEnter,
				NativeInputApi.InputAction.SlamTilt => InputConstants.ActionSlamTilt,
				NativeInputApi.InputAction.LeftNudge => InputConstants.ActionLeftNudge,
				NativeInputApi.InputAction.RightNudge => InputConstants.ActionRightNudge,
				NativeInputApi.InputAction.CenterNudge => InputConstants.ActionCenterNudge,
				NativeInputApi.InputAction.Tilt => InputConstants.ActionTilt,
				_ => null
		};

		/// <summary>
		/// When true, native cabinet Tilt input is routed to
		/// <see cref="MainThreadTiltDispatcher"/> instead of directly to any
		/// input-action switch mapping when no tilt-bob component route is set.
		/// </summary>
		public bool DispatchPhysicalTiltInputToMainThread { get; set; }

		private readonly Queue<(Action<bool> Dispatch, bool Pressed)> _mainThreadTiltStates = new();
		private readonly object _mainThreadTiltLock = new();

		internal void SetTiltBobDispatchers(Action<bool> physical, Action<bool> simulated)
		{
			lock (_mainThreadTiltLock) {
				_tiltDispatchers = physical != null || simulated != null ? new TiltDispatchers(physical, simulated) : null;
			}
		}

		/// <summary>
		/// Flush any queued main-thread input dispatches.
		/// </summary>
		/// <remarks><b>Thread:</b> Main thread only.</remarks>
		public void FlushMainThreadInputDispatch()
		{
			_inputDispatcher.FlushMainThread();
			var generation = Volatile.Read(ref _inputNotificationGeneration);
			if (_observedInputNotificationGeneration != generation) {
				_observedInputNotificationGeneration = generation;
				// Rearm held observers without sending switches, wires or synthetic presses.
				for (var i = 0; i < _actionStates.Length; i++) {
					var actionName = GetInputActionName(i);
					if (actionName != null && i != (int)NativeInputApi.InputAction.Tilt)
						MainThreadInputObserver?.Invoke(actionName, false);
				}
			}
			while (_inputNotifications.TryDequeue(out var notification)) {
				if (!_publishInputNotifications || notification.Generation != generation) continue;
				var name = GetInputActionName(notification.Action);
				if (name != null) MainThreadInputObserver?.Invoke(name, notification.Pressed);
			}

			while (true) {
				(Action<bool> Dispatch, bool Pressed) tiltState;
				lock (_mainThreadTiltLock) {
					if (_mainThreadTiltStates.Count == 0) {
						break;
					}
					tiltState = _mainThreadTiltStates.Dequeue();
				}
				tiltState.Dispatch(tiltState.Pressed);
			}
		}

		private void QueueMainThreadTiltState(Action<bool> dispatch, bool pressed)
		{
			lock (_mainThreadTiltLock) {
				_mainThreadTiltStates.Enqueue((dispatch, pressed));
			}
		}

		/// <summary>
		/// Publish the latest Unity-scaled simulation clock sample from the
		/// main thread so the simulation thread can stay aligned with
		/// single-threaded timing semantics, including slow-motion and
		/// time-lapse modes.
		/// </summary>
		/// <remarks><b>Thread:</b> Main thread only.</remarks>
		public void SyncClockFromMainThread(ulong currentClockUsec, float timeScale)
		{
			Interlocked.Exchange(ref _latestMainThreadClockUsec, (long)currentClockUsec);
			Volatile.Write(ref _simulationClockScale, math.max(0.0, timeScale));
			_hasMainThreadClockSync = true;
		}

		/// <summary>
		/// Enqueue a switch event that originated from the main thread (or any
		/// non-polling thread). The event is picked up by the simulation
		/// thread on the next tick.
		/// </summary>
		/// <remarks><b>Thread:</b> Any thread (protected by lock).</remarks>
		public bool EnqueueExternalSwitch(string switchId, bool isClosed)
		{
			if (string.IsNullOrEmpty(switchId)) {
				return false;
			}

			InputLatencyTracker.RecordSwitchInputDispatched(switchId, isClosed);

			lock (_externalSwitchQueueLock) {
				if (_externalSwitchQueue.Count >= MaxExternalSwitchQueueSize) {
					if (!_externalSwitchQueueDropWarningIssued) {
						_externalSwitchQueueDropWarningIssued = true;
						Logger.Warn($"{LogPrefix} [SimulationThread] External switch queue is full ({MaxExternalSwitchQueueSize}). Dropping switch events.");
					}
					return false;
				}
				_externalSwitchQueue.Enqueue(new PendingSwitchEvent(switchId, isClosed));
				if (!_externalSwitchQueueWarningIssued && _externalSwitchQueue.Count >= MaxExternalSwitchQueueSize / 2) {
					_externalSwitchQueueWarningIssued = true;
					Logger.Warn($"{LogPrefix} [SimulationThread] External switch queue backlog reached {_externalSwitchQueue.Count} items.");
				}
				return true;
			}
		}

		#endregion

		#region Simulation Thread

		private void SimulationThreadFunc()
		{
			WorkerStartedForTests?.Invoke();
			// names the thread in the Unity profiler (development builds)
			UnityEngine.Profiling.Profiler.BeginThreadProfiling("VPE", "Simulation");
			// Editor playmode is a hostile environment for time-critical threads (domain/scene reload,
			// asset imports, editor windows). Keep time-critical only for player builds.
			// Wait for physics engine to be fully initialized
			// This prevents accessing physics state before it's ready
			Logger.Debug("{Prefix:l} [SimulationThread] Waiting for physics initialization...", LogPrefix);
			int waitCount = 0;
			while (_running && _physicsEngine != null && !_physicsEngine.IsInitialized && waitCount < 100)
			{
				Thread.Sleep(50);
				waitCount++;
			}

			if (waitCount >= 100)
			{
				// _running stays set, so Stop() still joins the thread and ends the trace
				Logger.Error("{Prefix:l} [SimulationThread] Timeout waiting for physics initialization", LogPrefix);
				return;
			}

			Logger.Debug("{Prefix:l} [SimulationThread] Physics initialized, starting simulation", LogPrefix);

			// Try to enable no-GC region for hot path
			bool noGcRegion = false;
			var pollsRealtimeOutputs = false;
			try
			{
				// Allocate 10MB for no-GC region
				if (GC.TryStartNoGCRegion(10 * 1024 * 1024, true))
				{
					noGcRegion = true;
					Logger.Debug("{Prefix:l} [SimulationThread] No-GC region enabled", LogPrefix);
				}
			}
			catch (Exception ex)
			{
				// Mono doesn't implement it; the simulation runs fine without
				Logger.Debug(ex, "{Prefix:l} [SimulationThread] Cannot start a no-GC region", LogPrefix);
			}

			try
			{
				// Build input mappings once (not on hot path)
				BuildInputMappingsIfNeeded();

				// Where the system sleeps for less than a millisecond, the wait for a tick sleeps
				// instead of spinning (not in the editor, which doesn't spin either).
				#if UNITY_EDITOR
				const bool preciseSleep = false;
				#else
				SimulationSleep.SetUpThread();
				var preciseSleep = SimulationSleep.IsSupported;
				#endif

				// The initialization wait above may have taken a while; start the
				// timetable now so it does not begin with a backlog.
				_lastTickTicks = Stopwatch.GetTimestamp();
				var iterationStartTicks = _lastTickTicks;

				// From here until the loop exits, the real-time outputs are polled on every tick instead of every frame.
				if (_realtimeOutputs != null) {
					_realtimeOutputs.SimulationThreadStarted();
					pollsRealtimeOutputs = true;
				}

				// Main simulation loop
				while (_running)
				{
					if (_paused)
					{
						// A game without a time fence keeps running while the table is paused, and so do its
						// lamps. Keep taking its real-time outputs, or they pile up until the resume and overflow.
						_realtimeOutputs?.PollFromSimulationThread();
						Thread.Sleep(10);
						// Unity time stands still while paused (the menu sets timeScale to
						// zero); hold the timetable so no backlog accumulates to replay.
						_lastTickTicks = Stopwatch.GetTimestamp();
						iterationStartTicks = _lastTickTicks;
						continue;
					}

					// the self test's stall, where a real one (descheduling) lands: in the wait
					var stall = Profiling.PerfSelfTest.SimulationStallMs;
					if (stall > 0) {
						Profiling.PerfSelfTest.SimulationStallMs = 0;
						Thread.Sleep(stall);
					}
					// Timing: Sleep until next tick, then busy-wait for precision.
					long targetTicks = _lastTickTicks + _tickIntervalTicks;
					long nowTicks = Stopwatch.GetTimestamp();
					long sleepTicks = targetTicks - nowTicks;
					var tracing = SimulationTrace.IsRecording;
					if (tracing) {
						SimulationTrace.Tick.WaitRequestedUsec = (int)SimulationTrace.TicksToUsec(sleepTicks);
						SimulationTrace.Tick.DroppedUsec = 0;
						SimulationTrace.Tick.WaitMode = 0;
					}

					// Bound the catch-up after a stall (GC, editor hitch, overloaded ticks):
					// keep at most MaxBacklogUsec of missed ticks to replay and drop the rest
					// from the timetable, instead of replaying every missed tick at multiple
					// real-time speed. See MaxBacklogUsec for why the clock is left alone.
					if (-sleepTicks > _maxBacklogTicks)
					{
						var skippedTicks = -sleepTicks - _maxBacklogTicks;
						_lastTickTicks += skippedTicks;
						targetTicks += skippedTicks;
						sleepTicks += skippedTicks;
						_droppedBacklogUsec += (skippedTicks * 1_000_000L) / Stopwatch.Frequency;
						if (tracing) {
							SimulationTrace.Tick.DroppedUsec = (int)SimulationTrace.TicksToUsec(skippedTicks);
						}
					}

					if (preciseSleep && sleepTicks > _preciseSleepThresholdTicks)
					{
						// under a millisecond, which Thread.Sleep can't do: sleep until just before the tick
						SimulationSleep.Sleep(targetTicks);
						if (tracing) {
							SimulationTrace.Tick.WaitMode = 2;
						}
					}
					else if (sleepTicks > _busyWaitThresholdTicks)
					{
						var sleepMs = (int)(((sleepTicks - _busyWaitThresholdTicks) * 1000) / Stopwatch.Frequency);
						if (sleepMs > 0) {
							Thread.Sleep(sleepMs);
						} else {
							Thread.Yield();
						}
						if (tracing) {
							SimulationTrace.Tick.WaitMode = sleepMs > 0 ? 2 : 1;
						}
					}

					#if !UNITY_EDITOR
					// Busy-wait for precision (last 100us)
					var spinner = new SpinWait();
					while (Stopwatch.GetTimestamp() < targetTicks)
					{
						spinner.SpinOnce();
					}
					#endif

					if (tracing) {
						var startTicks = Stopwatch.GetTimestamp();
						SimulationTrace.Tick.StartUsec = SimulationTrace.TicksToUsec(startTicks);
						SimulationTrace.Tick.TargetUsec = SimulationTrace.TicksToUsec(targetTicks);
						SimulationTrace.Tick.WaitUsec = SimulationTrace.ElapsedUsec(iterationStartTicks, startTicks);
					}

					// Execute simulation tick (hot path - must be allocation-free!)
					SimulationTick();
					iterationStartTicks = Stopwatch.GetTimestamp();

					if (_rebaseTimetable)
					{
						// The main clock already accounts for the stall. Don't also
						// replay the timetable debt. While behind, start the next
						// batch immediately so catch-up isn't paced at one per ms.
						_rebaseTimetable = false;
						_lastTickTicks = _catchingUp ? iterationStartTicks - _tickIntervalTicks : iterationStartTicks;
					}
					else
					{
						_lastTickTicks = targetTicks;
					}
					_tickCount++;
				}
			}
			catch (Exception ex)
			{
				// Logged below, once the no-GC region is closed: formatting the exception
				// allocates, and the region may already be exhausted. _running stays set, so
				// Stop() still joins the thread and ends the trace.
				_fault = ex;
			}
			finally
			{
				// the frame update polls again, also when the loop died
				if (pollsRealtimeOutputs) {
					_realtimeOutputs.SimulationThreadStopped();
				}

				// Exit no-GC region
				if (noGcRegion && GCSettings.LatencyMode == GCLatencyMode.NoGCRegion)
				{
					try
					{
						GC.EndNoGCRegion();
						Logger.Debug("{Prefix:l} [SimulationThread] No-GC region ended", LogPrefix);
					}
					catch (InvalidOperationException)
					{
						// the region was already left because its budget ran out
					}
				}
			}

			if (_fault != null)
			{
				Logger.Fatal(_fault, "{Prefix:l} [SimulationThread] Simulation thread died after {Ticks} ticks", LogPrefix, _tickCount);
				VpeLog.Flush(TimeSpan.FromSeconds(2));
			}
			UnityEngine.Profiling.Profiler.EndThreadProfiling();
		}

		/// <summary>
		/// Single simulation tick - MUST BE ALLOCATION-FREE!
		/// </summary>
		/// <remarks><b>Thread:</b> Simulation thread only.</remarks>
		private void SimulationTick()
		{
			var tickStartTicks = Stopwatch.GetTimestamp();
			var tracing = SimulationTrace.IsRecording;
			if (tracing) {
				ref var trace = ref SimulationTrace.Tick;
				trace.Index = _tickCount;
				trace.SimTimeUsec = _simulationTimeUsec;
				trace.SyncedClockUsec = _hasMainThreadClockSync ? Interlocked.Read(ref _latestMainThreadClockUsec) : 0;
				trace.ClockJumpUsec = 0;
				trace.Gc0 = GC.CollectionCount(0);
			}

			if (_hasMainThreadClockSync) {
				var syncedClockUsec = Interlocked.Read(ref _latestMainThreadClockUsec);
				if (syncedClockUsec > _simulationTimeUsec) {
					var ahead = syncedClockUsec - _simulationTimeUsec;
					var correction = ClockCorrectionUsec(ahead);
					if (tracing) {
						SimulationTrace.Tick.ClockJumpUsec = (int)correction;
					}
					_simulationTimeUsec += correction;
					_catchingUp = ahead > correction && ahead - correction >= ScaledTickIntervalUsec();
					_rebaseTimetable = true;
				}
			}

			// 0. Process switch events that originated on Unity/main thread.
			ProcessExternalSwitchEvents();
			var switchesDoneTicks = Stopwatch.GetTimestamp();

			// 1. Process input events from ring buffer
			ProcessInputEvents();
			var inputDoneTicks = Stopwatch.GetTimestamp();

			// 2. Apply low-latency coil outputs from gamelogic to simulation-side handlers.
			ProcessGamelogicOutputs(tracing);
			var outputsDoneTicks = Stopwatch.GetTimestamp();

			// 3. Update physics simulation
			UpdatePhysics();
			var physicsDoneTicks = Stopwatch.GetTimestamp();

			// 4. Move the emulation fence after inputs+outputs+physics.
			// Throttle updates to reduce fence wake/sleep churn in PinMAME.
			if (_timeFence != null && _simulationTimeUsec != _lastTimeFenceUsec) {
				_lastTimeFenceIntervalUsec = _lastTimeFenceUsec == long.MinValue ? 0 : _simulationTimeUsec - _lastTimeFenceUsec;
				_timeFence.SetTimeFence(_simulationTimeUsec / 1_000_000.0);
				_lastTimeFenceUsec = _simulationTimeUsec;
			}
			var fenceDoneTicks = Stopwatch.GetTimestamp();

			// 5. Publish the real-time outputs (DOF) as soon as the emulation reported them, before the shared state.
			_realtimeOutputs?.PollFromSimulationThread();

			// 6. Write to shared state and swap buffers
			WriteSharedState();

			// Increment simulation time
			_simulationTimeUsec += ScaledTickIntervalUsec();
			var tickEndTicks = Stopwatch.GetTimestamp();
			_lastSimulationTickDurationUsec = (tickEndTicks - tickStartTicks) * 1_000_000L / Stopwatch.Frequency;

			if (tracing) {
				ref var trace = ref SimulationTrace.Tick;
				trace.SwitchesUsec = SimulationTrace.ElapsedUsec(tickStartTicks, switchesDoneTicks);
				trace.InputUsec = SimulationTrace.ElapsedUsec(switchesDoneTicks, inputDoneTicks);
				trace.OutputsUsec = SimulationTrace.ElapsedUsec(inputDoneTicks, outputsDoneTicks);
				trace.FenceUsec = SimulationTrace.ElapsedUsec(physicsDoneTicks, fenceDoneTicks);
				trace.TotalUsec = SimulationTrace.ElapsedUsec(tickStartTicks, tickEndTicks);
				SimulationTrace.CommitTick();
			}
		}

		/// <summary>
		/// Process all pending input events from the ring buffer.
		/// </summary>
		/// <remarks><b>Thread:</b> Simulation thread only.</remarks>
		private void ProcessInputEvents()
		{
			BuildInputMappingsIfNeeded();

			// The external presses go first and their releases last: the two queues have no common order within a
			// tick, and a hold handed over from one source to another must not open the switch in between.
			ProcessExternalInput();

			while (_inputBuffer.TryDequeue(out var evt))
			{
				if (evt.EventType != (int)NativeInputApi.InputEventType.Action) {
					continue;
				}

				var actionIndex = evt.Action;
				if ((uint)actionIndex >= (uint)_actionStates.Length) {
					continue;
				}

				bool isPressed = evt.Value > 0.5f;
				if (_physicalActionStates[actionIndex] == isPressed) {
					continue;
				}
				_physicalActionStates[actionIndex] = isPressed;
				UpdateActionState(actionIndex, evt.TimestampUsec);
			}

			// after Launch Ball's synthetic hold, which overlaps an external release as the native input does
			ProcessAutoPlungerLaunch();
			ApplyDeferredExternalEvents();

			// If the GLE just started, ensure it sees the current input state.
			if (_gamelogicEngine != null && _gamelogicStarted && _needsInitialSwitchSync) {
				SyncAllMappedSwitches();
				_needsInitialSwitchSync = false;
			}
		}

		/// <summary>
		/// Drains the external sources' presses into their held state, and keeps their releases for
		/// <see cref="ApplyDeferredExternalEvents"/>, after the native input, so another source pressing within the
		/// tick takes the hold over. Once a source and action has an event kept for later, the ones after it wait
		/// too, in order: a second tap of the same source still counts, after whatever else holds the action.
		/// </summary>
		/// <remarks><b>Thread:</b> Simulation thread only.</remarks>
		private void ProcessExternalInput()
		{
			// read once: a queue assigned meanwhile waits for the next tick, which lets go of the holds first
			var attachment = _externalInput;
			if (_releaseExternalHolds || attachment != _drainedExternalInput) {
				_releaseExternalHolds = false;
				_drainedExternalInput = attachment;
				_deferredExternalEvents.Clear();
				for (var i = 0; i < _actionStates.Length; i++) {
					for (var source = 0; source < ExternalInputQueue.MaxSources; source++) {
						if (_externalHolds.Holds(source, i)) {
							_deferredExternalEvents.Add((source, i, false));
						}
					}
				}
			}
			var queue = attachment?.Queue;
			if (queue == null) {
				return;
			}
			while (queue.TryDequeue(attachment, out var evt)) {
				if (evt.ReleasesAll) {
					for (var i = 0; i < _actionStates.Length; i++) {
						if (_externalHolds.Holds(evt.Source, i) || HasDeferredExternalEvent(evt.Source, i)) {
							_deferredExternalEvents.Add((evt.Source, i, false));
						}
					}
					continue;
				}
				if ((uint)evt.Action >= (uint)_actionStates.Length) {
					continue;
				}
				if (!evt.Pressed || HasDeferredExternalEvent(evt.Source, evt.Action)) {
					_deferredExternalEvents.Add((evt.Source, evt.Action, evt.Pressed));
					continue;
				}
				if (_externalHolds.Set(evt.Source, evt.Action, true)) {
					// no native timestamp: external edges stay out of the input latency stats
					UpdateActionState(evt.Action, null);
				}
			}
		}

		private bool HasDeferredExternalEvent(int source, int action)
		{
			for (var i = 0; i < _deferredExternalEvents.Count; i++) {
				if (_deferredExternalEvents[i].source == source && _deferredExternalEvents[i].action == action) {
					return true;
				}
			}
			return false;
		}

		private void ApplyDeferredExternalEvents()
		{
			for (var i = 0; i < _deferredExternalEvents.Count; i++) {
				var (source, action, pressed) = _deferredExternalEvents[i];
				if (_externalHolds.Set(source, action, pressed)) {
					UpdateActionState(action, null);
				}
			}
			_deferredExternalEvents.Clear();
		}

		/// <summary>
		/// Merges the physical, external and synthetic state of an action into the one the game sees, and
		/// dispatches the edge if it changed.
		/// </summary>
		private void UpdateActionState(int actionIndex, long? timestampUsec)
		{
			var effective = _physicalActionStates[actionIndex] || _externalHolds.IsHeld(actionIndex) || IsSyntheticallyHeld(actionIndex);
			if (_actionStates[actionIndex] == effective) {
				return;
			}
			_actionStates[actionIndex] = effective;
			DispatchInputActionEdge(actionIndex, effective, timestampUsec);
		}

		private bool IsSyntheticallyHeld(int actionIndex)
		{
			return actionIndex == (int)NativeInputApi.InputAction.Plunge && _autoPlungerLaunchHeld;
		}

		/// <summary>
		/// Turns the auto plungers' synthetic Launch Ball state into edges of the
		/// Plunge action, combined with the physical button.
		/// </summary>
		/// <remarks>
		/// <b>Thread:</b> Simulation thread only.<br/>
		/// The thread that receives the physical button owns the synthetic press:
		/// this one while native input polls, the main thread's
		/// <see cref="Player"/> otherwise.
		/// </remarks>
		private void ProcessAutoPlungerLaunch()
		{
			if (NativeInputManager.TryGetExistingInstance()?.IsPolling != true) {
				if (_autoPlungerLaunchTracker.Reset() == AutoPlungerLaunchTracker.Change.Release) {
					SetSyntheticPlunge(false);
				}
				return;
			}
			_physicsEngine.GetAutoPlungerLaunchState(out var count, out var held);
			switch (_autoPlungerLaunchTracker.Update(count, held)) {
				case AutoPlungerLaunchTracker.Change.Press:
					SetSyntheticPlunge(true);
					break;
				case AutoPlungerLaunchTracker.Change.Release:
					SetSyntheticPlunge(false);
					break;
				case AutoPlungerLaunchTracker.Change.Pulse:
					SetSyntheticPlunge(true);
					SetSyntheticPlunge(false);
					break;
			}
		}

		private void SetSyntheticPlunge(bool held)
		{
			_autoPlungerLaunchHeld = held;
			var actionIndex = (int)NativeInputApi.InputAction.Plunge;
			if ((uint)actionIndex >= (uint)_actionStates.Length) {
				return;
			}
			UpdateActionState(actionIndex, null);
		}

		/// <summary>
		/// Dispatches one edge of the state the game sees to observers, wires,
		/// tilt and the gamelogic engine.
		/// </summary>
		/// <param name="timestampUsec">Native timestamp of a physical edge, null for synthetic ones.</param>
		private void DispatchInputActionEdge(int actionIndex, bool isPressed, long? timestampUsec)
		{
			// Notify observers on Unity's thread without redispatching switches, wires or tilt.
			// Initial GLE switch synchronization runs separately below; these are real
			// input edges and remain audible even when there is no gamelogic engine.
			if (_publishInputNotifications && actionIndex != (int)NativeInputApi.InputAction.Tilt) {
				_inputNotifications.Enqueue((actionIndex, isPressed, Volatile.Read(ref _inputNotificationGeneration)));
			}

			// Fire any hardware-rule wire coils bound to this action on the simulation thread, so a
			// P-ROC flipper energizes within the same tick as the key press. This is the wire path the
			// managed Input System would otherwise own, which native polling bypasses.
			DispatchInputActionWires(actionIndex, isPressed);

			if (timestampUsec.HasValue || !isPressed) {
				InputLatencyTracker.RecordInputPolled((NativeInputApi.InputAction)actionIndex, isPressed, timestampUsec.GetValueOrDefault());
			}

			if (actionIndex == (int)NativeInputApi.InputAction.Tilt) {
				var dispatcher = _tiltDispatchers?.Physical;
				if (dispatcher != null) {
					QueueMainThreadTiltState(dispatcher, isPressed);
				} else if (DispatchPhysicalTiltInputToMainThread && MainThreadTiltDispatcher is { } legacyDispatcher) {
					QueueMainThreadTiltState(legacyDispatcher, isPressed);
					_inputEventsProcessed++;
					return;
				}
			}

			// Only forward to GLE once it's ready (or at least has started)
			if (_gamelogicEngine != null && _gamelogicStarted) {
				if (isPressed && IsNudgeAction(actionIndex)) {
					// The default nudge is suppressed when the gamelogic reacted to the
					// key by nudging itself. For main-thread-dispatched GLEs the switch
					// is only queued here, so the decision must run after the main
					// thread actually delivered it; hence the after-dispatch callback.
					var nudgeIndexBeforeSwitchDispatch = _physicsEngine.KeyboardNudgeIndex;
					var nudgeActionIndex = actionIndex;
					SendMappedSwitch(actionIndex, isPressed, () => {
						if (nudgeIndexBeforeSwitchDispatch == _physicsEngine.KeyboardNudgeIndex) {
							ApplyDefaultKeyboardNudge(nudgeActionIndex);
						}
					});
				} else {
					SendMappedSwitch(actionIndex, isPressed);
				}
			} else if (isPressed && IsNudgeAction(actionIndex)) {
				ApplyDefaultKeyboardNudge(actionIndex);
			}
			_inputEventsProcessed++;
		}

		private void ProcessGamelogicOutputs(bool tracing)
		{
			if (tracing) {
				SimulationTrace.Tick.CoilDispatchUsec = 0;
				SimulationTrace.Tick.CoilDispatchCount = 0;
			}
			if (_coilOutputFeed == null || _simulationCoilDispatcher == null) {
				return;
			}

			var processed = 0;
			long dispatchTicks = 0;
			while (processed < MaxCoilOutputsPerTick && _coilOutputFeed.TryDequeueCoilEvent(out var coilEvent)) {
				_lastCoilDispatchUsec = GetTimestampUsec();
				var start = tracing ? Stopwatch.GetTimestamp() : 0;
				_simulationCoilDispatcher(coilEvent.Id, coilEvent.Value);
				if (tracing) dispatchTicks += Stopwatch.GetTimestamp() - start;
				processed++;
			}
			if (tracing && processed > 0) {
				SimulationTrace.Tick.CoilDispatchCount = processed;
				SimulationTrace.Tick.CoilDispatchUsec = SimulationTrace.ElapsedUsec(0, dispatchTicks);
			}
		}

		private void ProcessExternalSwitchEvents()
		{
			while (true) {
				PendingSwitchEvent evt;
				lock (_externalSwitchQueueLock) {
					if (_externalSwitchQueue.Count == 0) {
						break;
					}
					evt = _externalSwitchQueue.Dequeue();
				}

				if (_gamelogicEngine != null && _gamelogicStarted) {
					_inputDispatcher.DispatchSwitch(evt.SwitchId, evt.IsClosed);
				}
			}
		}

		private void SendMappedSwitch(int actionIndex, bool isPressed, Action afterDispatch = null)
		{
			var bindings = (uint)actionIndex < (uint)_actionBindings.Length ? _actionBindings[actionIndex] : null;
			if (bindings == null) {
				// No switch mapped: the GLE never sees the action, run the follow-up now.
				afterDispatch?.Invoke();
				return;
			}

			// VP-style coin door behavior toggles only on key-down, so a release may dispatch nothing.
			// The follow-up runs once, with the last switch this action dispatches.
			var lastDispatched = -1;
			for (var i = 0; i < bindings.Length; i++) {
				if (!bindings[i].ToggleOnPress || isPressed) {
					lastDispatched = i;
				}
			}
			if (lastDispatched < 0) {
				afterDispatch?.Invoke();
				return;
			}

			_lastSwitchDispatchUsec = GetTimestampUsec();
			if (isPressed && IsFlipperAction(actionIndex)) {
				_lastFlipperInputUsec = _lastSwitchDispatchUsec;
			}
			for (var i = 0; i <= lastDispatched; i++) {
				var binding = bindings[i];
				bool isClosed;
				if (binding.ToggleOnPress) {
					if (!isPressed) {
						continue;
					}
					isClosed = !binding.State;
				} else {
					isClosed = binding.InvertsPressed ? !isPressed : isPressed;
				}
				binding.State = isClosed;

				if (Logger.IsTraceEnabled && (isPressed || actionIndex == (int)NativeInputApi.InputAction.Start)) {
					Logger.Trace("{Prefix:l} [SimulationThread] Input {Action} -> Switch({SwitchId}, {IsClosed})", LogPrefix, (NativeInputApi.InputAction)actionIndex, binding.SwitchId, isClosed);
				}
				var followUp = i == lastDispatched ? afterDispatch : null;
				if (followUp != null && _inputDispatcher is MainThreadQueuedInputDispatcher queuedDispatcher) {
					queuedDispatcher.DispatchSwitch(binding.SwitchId, isClosed, followUp);
				} else {
					_inputDispatcher.DispatchSwitch(binding.SwitchId, isClosed);
					followUp?.Invoke();
				}
			}
		}

		private static bool IsFlipperAction(int actionIndex)
		{
			return actionIndex == (int)NativeInputApi.InputAction.LeftFlipper
				|| actionIndex == (int)NativeInputApi.InputAction.RightFlipper
				|| actionIndex == (int)NativeInputApi.InputAction.LeftStagedFlipper
				|| actionIndex == (int)NativeInputApi.InputAction.RightStagedFlipper
				|| actionIndex == (int)NativeInputApi.InputAction.UpperLeftFlipper
				|| actionIndex == (int)NativeInputApi.InputAction.UpperRightFlipper;
		}

		private static bool IsNudgeAction(int actionIndex)
		{
			return actionIndex == (int)NativeInputApi.InputAction.LeftNudge
				|| actionIndex == (int)NativeInputApi.InputAction.RightNudge
				|| actionIndex == (int)NativeInputApi.InputAction.CenterNudge;
		}

		/// <summary>
		/// Applies the built-in keyboard nudge for tables whose gamelogic did not
		/// handle the nudge key itself.
		/// </summary>
		/// <remarks>
		/// VP tables can script their own nudge response. The simulation thread
		/// therefore applies this fallback only after switch dispatch has had a
		/// chance to call into gamelogic and increment the physics engine's keyboard
		/// nudge counter.
		/// </remarks>
		private void ApplyDefaultKeyboardNudge(int actionIndex)
		{
			const float baseForce = 2f;
			var angle = ((float)_nudgeRandom.NextDouble() - 0.5f) * 15f * baseForce;
			var force = (0.6f + (float)_nudgeRandom.NextDouble() * 0.8f) * baseForce;
			if (actionIndex == (int)NativeInputApi.InputAction.LeftNudge) {
				_physicsEngine.Nudge(75f + angle, force);
			} else if (actionIndex == (int)NativeInputApi.InputAction.RightNudge) {
				_physicsEngine.Nudge(285f + angle, force);
			} else if (actionIndex == (int)NativeInputApi.InputAction.CenterNudge) {
				_physicsEngine.Nudge(angle, force);
			}
		}

		private void SyncAllMappedSwitches()
		{
			for (var i = 0; i < _actionBindings.Length; i++)
			{
				var bindings = _actionBindings[i];
				if (bindings == null) {
					continue;
				}
				for (var j = 0; j < bindings.Length; j++) {
					_inputDispatcher.DispatchSwitch(bindings[j].SwitchId, bindings[j].State);
				}
			}
		}

		private void BuildInputMappingsIfNeeded()
		{
			if (_inputMappingsBuilt) {
				return;
			}
			BuildInputMappings();
			_inputMappingsBuilt = true;
			_needsInitialSwitchSync = true;
		}

		private void BuildInputMappings()
		{
			Array.Clear(_actionBindings, 0, _actionBindings.Length);

			if (_gamelogicEngine == null) {
				return;
			}

			// The table's switch mappings are authoritative: native polling bypasses the Input System
			// path in SwitchPlayer, so a switch the author bound to a key in the switch manager only
			// works if it lands here. The GLE's hints are the fallback for when no table is attached.
			var inputSwitchMappings = _inputSwitchMappings;
			if (inputSwitchMappings != null) {
				for (var i = 0; i < inputSwitchMappings.Length; i++) {
					var mapping = inputSwitchMappings[i];
					AssignInputSwitch(mapping.InputAction, mapping.SwitchId, mapping.NormallyClosed);
				}

			} else {
				var requestedSwitches = _gamelogicEngine.RequestedSwitches;
				for (var i = 0; i < requestedSwitches.Length; i++) {
					var sw = requestedSwitches[i];
					if (sw == null || string.IsNullOrEmpty(sw.InputActionHint)) {
						continue;
					}
					AssignInputSwitch(sw.InputActionHint, sw.Id, sw.NormallyClosed);
				}
			}

			if (Logger.IsDebugEnabled)
			{
				Logger.Debug($"{LogPrefix} [SimulationThread] Built input action -> switch mappings");
			}

			if (Logger.IsDebugEnabled) {
				LogMapping(NativeInputApi.InputAction.Start, "Start");
				LogMapping(NativeInputApi.InputAction.CoinInsert1, "CoinInsert1");
				LogMapping(NativeInputApi.InputAction.LeftFlipper, "LeftFlipper");
				LogMapping(NativeInputApi.InputAction.RightFlipper, "RightFlipper");
			}
		}

		private void AssignInputSwitch(string inputAction, string switchId, bool normallyClosed)
		{
			if (string.IsNullOrEmpty(inputAction) || string.IsNullOrEmpty(switchId)) {
				return;
			}

			// Aliases such as "Fire 1" share a native action with their canonical name.
			if (!TryMapInputActionHint(inputAction, out var action)
				&& !TryMapInputActionHint(InputManager.GetCanonicalActionName(inputAction), out action)) {
				Logger.Debug("{Prefix:l} [SimulationThread] Input action {InputAction} of switch {SwitchId} has no native input equivalent, ignoring.", LogPrefix, inputAction, switchId);
				return;
			}

			var actionIndex = (int)action;
			if ((uint)actionIndex >= (uint)_actionBindings.Length) {
				return;
			}

			var bindings = _actionBindings[actionIndex];
			if (bindings != null) {
				for (var i = 0; i < bindings.Length; i++) {
					if (bindings[i].SwitchId == switchId) {
						return;
					}
				}
			}

			var toggleOnPress = inputAction == InputConstants.ActionCoinDoorOpenClose;
			var binding = new InputSwitchBinding {
				SwitchId = switchId,
				InvertsPressed = normallyClosed,
				ToggleOnPress = toggleOnPress,
				State = toggleOnPress
					? normallyClosed
					: (normallyClosed ? !_actionStates[actionIndex] : _actionStates[actionIndex]),
			};
			if (bindings == null) {
				_actionBindings[actionIndex] = new[] { binding };
			} else {
				Array.Resize(ref bindings, bindings.Length + 1);
				bindings[^1] = binding;
				_actionBindings[actionIndex] = bindings;
			}
		}

		private void LogMapping(NativeInputApi.InputAction action, string name)
		{
			var idx = (int)action;
			var bindings = (uint)idx < (uint)_actionBindings.Length ? _actionBindings[idx] : null;
			var mapped = bindings == null ? null : string.Join(", ", Array.ConvertAll(bindings, b => b.SwitchId));
			Logger.Debug("{Prefix:l} [SimulationThread] Mapping: {Action}={Switches:l}", LogPrefix, name, mapped);
		}

		/// <summary>
		/// Sets the table's input-action-to-switch mappings (switches whose source is the Input
		/// System). These replace the gamelogic engine's input action hints when routing native
		/// input to switches. Called on the main thread.
		/// </summary>
		internal void SetInputSwitchMappings(InputSwitchMapping[] mappings)
		{
			ResetInputNotifications();
			_inputSwitchMappings = mappings;
			_inputMappingsBuilt = false;
			_needsInitialSwitchSync = true;
		}

		/// <summary>
		/// Registers a hardware-rule wire coil so the simulation-thread input loop energizes it when the
		/// given input action fires. Only coils that expose the simulation-thread dispatch path are
		/// eligible; others must keep to the main-thread wire path. Called on the main thread.
		/// </summary>
		internal void RegisterInputActionWireCoil(string inputActionHint, ISimulationThreadCoil coil)
		{
			if (coil == null || !TryMapInputActionHint(inputActionHint, out var action)) {
				return;
			}
			var actionIndex = (int)action;
			lock (_actionWireCoilLock) {
				if (!_actionWireCoils.TryGetValue(actionIndex, out var list)) {
					list = new List<ISimulationThreadCoil>(2);
					_actionWireCoils[actionIndex] = list;
				}
				if (!list.Contains(coil)) {
					list.Add(coil);
				}
			}
		}

		/// <summary>Removes a previously registered hardware-rule wire coil. Called on the main thread.</summary>
		internal void UnregisterInputActionWireCoil(string inputActionHint, ISimulationThreadCoil coil)
		{
			if (coil == null || !TryMapInputActionHint(inputActionHint, out var action)) {
				return;
			}
			lock (_actionWireCoilLock) {
				if (_actionWireCoils.TryGetValue((int)action, out var list)) {
					list.Remove(coil);
				}
			}
		}

		/// <summary>Drops all registered hardware-rule wire coils, e.g. when the gamelogic engine restarts.</summary>
		internal void ClearInputActionWireCoils()
		{
			lock (_actionWireCoilLock) {
				_actionWireCoils.Clear();
			}
		}

		private void DispatchInputActionWires(int actionIndex, bool enabled)
		{
			lock (_actionWireCoilLock) {
				if (!_actionWireCoils.TryGetValue(actionIndex, out var list) || list.Count == 0) {
					return;
				}
				var value = enabled ? 1f : 0f;
				for (var i = 0; i < list.Count; i++) {
					list[i].OnCoilSimulationThread(value);
				}
			}
		}

		internal static bool TryMapInputActionHint(string inputActionHint, out NativeInputApi.InputAction action)
		{
			// Keep this allocation-free and fast: match against known InputConstants strings.
			if (inputActionHint == InputConstants.ActionLeftFlipper) {
				action = NativeInputApi.InputAction.LeftFlipper;
				return true;
			}
			if (inputActionHint == InputConstants.ActionRightFlipper) {
				action = NativeInputApi.InputAction.RightFlipper;
				return true;
			}
			if (inputActionHint == InputConstants.ActionUpperLeftFlipper) {
				action = NativeInputApi.InputAction.UpperLeftFlipper;
				return true;
			}
			if (inputActionHint == InputConstants.ActionUpperRightFlipper) {
				action = NativeInputApi.InputAction.UpperRightFlipper;
				return true;
			}
			if (inputActionHint == InputConstants.ActionLeftMagnasave) {
				action = NativeInputApi.InputAction.LeftMagnasave;
				return true;
			}
			if (inputActionHint == InputConstants.ActionRightMagnasave) {
				action = NativeInputApi.InputAction.RightMagnasave;
				return true;
			}
			if (inputActionHint == InputConstants.ActionStartGame) {
				action = NativeInputApi.InputAction.Start;
				return true;
			}
			if (inputActionHint == InputConstants.ActionPlunger) {
				action = NativeInputApi.InputAction.Plunge;
				return true;
			}
			if (inputActionHint == InputConstants.ActionPlungerAnalog) {
				action = NativeInputApi.InputAction.PlungerAnalog;
				return true;
			}
			if (inputActionHint == InputConstants.ActionInsertCoin1) {
				action = NativeInputApi.InputAction.CoinInsert1;
				return true;
			}
			if (inputActionHint == InputConstants.ActionInsertCoin2) {
				action = NativeInputApi.InputAction.CoinInsert2;
				return true;
			}
			if (inputActionHint == InputConstants.ActionInsertCoin3) {
				action = NativeInputApi.InputAction.CoinInsert3;
				return true;
			}
			if (inputActionHint == InputConstants.ActionInsertCoin4) {
				action = NativeInputApi.InputAction.CoinInsert4;
				return true;
			}
			if (inputActionHint == InputConstants.ActionCoinDoorOpenClose) {
				action = NativeInputApi.InputAction.CoinDoor;
				return true;
			}
			if (inputActionHint == InputConstants.ActionCoinDoorCancel || inputActionHint == InputConstants.ActionCoinDoorBack || inputActionHint == InputConstants.ActionCoinDoorUpDown) {
				action = NativeInputApi.InputAction.Service1;
				return true;
			}
			if (inputActionHint == InputConstants.ActionCoinDoorDown || inputActionHint == InputConstants.ActionCoinDoorMinus || inputActionHint == InputConstants.ActionCoinDoorAdvance) {
				action = NativeInputApi.InputAction.Service2;
				return true;
			}
			if (inputActionHint == InputConstants.ActionCoinDoorUp || inputActionHint == InputConstants.ActionCoinDoorPlus) {
				action = NativeInputApi.InputAction.Service3;
				return true;
			}
			if (inputActionHint == InputConstants.ActionCoinDoorEnter || inputActionHint == InputConstants.ActionCoinDoorSelect) {
				action = NativeInputApi.InputAction.Service4;
				return true;
			}
			if (inputActionHint == InputConstants.ActionSelfTest) {
				action = NativeInputApi.InputAction.Service1;
				return true;
			}
			if (inputActionHint == InputConstants.ActionLeftAdvance) {
				action = NativeInputApi.InputAction.UpperLeftFlipper;
				return true;
			}
			if (inputActionHint == InputConstants.ActionRightAdvance) {
				action = NativeInputApi.InputAction.UpperRightFlipper;
				return true;
			}
			if (inputActionHint == InputConstants.ActionSlamTilt) {
				action = NativeInputApi.InputAction.SlamTilt;
				return true;
			}
			if (inputActionHint == InputConstants.ActionLeftNudge) {
				action = NativeInputApi.InputAction.LeftNudge;
				return true;
			}
			if (inputActionHint == InputConstants.ActionRightNudge) {
				action = NativeInputApi.InputAction.RightNudge;
				return true;
			}
			if (inputActionHint == InputConstants.ActionCenterNudge) {
				action = NativeInputApi.InputAction.CenterNudge;
				return true;
			}
			if (inputActionHint == InputConstants.ActionTilt) {
				action = NativeInputApi.InputAction.Tilt;
				return true;
			}

			action = default;
			return false;
		}

		/// <summary>
		/// Update physics simulation (1ms step).
		/// </summary>
		/// <remarks><b>Thread:</b> Simulation thread only.</remarks>
		private void UpdatePhysics()
		{
			if (_physicsEngine != null)
			{
				// Execute physics tick directly on simulation thread
				// This works now because we changed Allocator.Temp to Allocator.TempJob
				// in the physics hot path, allowing custom threads to execute physics.
				var startTicks = Stopwatch.GetTimestamp();
				_physicsEngine.ExecuteTick((ulong)_simulationTimeUsec);
				var executeDoneTicks = Stopwatch.GetTimestamp();
				ProcessPlumbTiltEvents();
				if (SimulationTrace.IsRecording) {
					SimulationTrace.Tick.PhysicsUsec = SimulationTrace.ElapsedUsec(startTicks, executeDoneTicks);
					SimulationTrace.Tick.PlumbUsec = SimulationTrace.ElapsedUsec(executeDoneTicks, Stopwatch.GetTimestamp());
				}
			}
		}

		/// <summary>
		/// Queues physics-produced plumb-bob tilt edges for the authored table
		/// component that owns switch dispatch.
		/// </summary>
		/// <remarks>
		/// Main-thread gamelogic engines receive these through the same external
		/// switch queue as regular main-thread input so switch state, wires, and ROM
		/// input stay in sync.
		/// </remarks>
		private void ProcessPlumbTiltEvents()
		{
			lock (_mainThreadTiltLock) {
				var routes = _tiltDispatchers;
				var dispatcher = routes != null ? routes.Simulated
					: DispatchPhysicalTiltInputToMainThread ? null : MainThreadTiltDispatcher;
				if (dispatcher == null) return;
				_pendingPlumbTiltEvents.Clear();
				_physicsEngine.DrainPlumbTiltEvents(_pendingPlumbTiltEvents);
				foreach (var pressed in _pendingPlumbTiltEvents) {
					_mainThreadTiltStates.Enqueue((dispatcher, pressed));
				}
			}
		}

		/// <summary>
		/// Write simulation state to shared memory and publish the buffer.
		/// Called on the sim thread after physics has executed, so reading
		/// physics state maps is safe (single writer, sequential).
		/// </summary>
		private void WriteSharedState()
		{
			ref var writeBuffer = ref _sharedState.GetWriteBuffer();

			// Update timing
			writeBuffer.SimulationTimeUsec = _simulationTimeUsec;
			writeBuffer.RealTimeUsec = GetTimestampUsec();
			writeBuffer.SimulationTickDurationUsec = _lastSimulationTickDurationUsec;
			writeBuffer.FenceUpdateIntervalUsec = _lastTimeFenceIntervalUsec;
			writeBuffer.DroppedBacklogUsec = _droppedBacklogUsec;
			writeBuffer.LastSwitchDispatchUsec = _lastSwitchDispatchUsec;
			writeBuffer.LastFlipperInputUsec = _lastFlipperInputUsec;
			writeBuffer.LastCoilDispatchUsec = _lastCoilDispatchUsec;
			lock (_externalSwitchQueueLock) {
				writeBuffer.ExternalSwitchQueueDepth = _externalSwitchQueue.Count;
			}
			var diagStartTicks = Stopwatch.GetTimestamp();
			_physicsEngine.FillDiagnostics(ref writeBuffer);
			if (_gamelogicPerformanceStats != null && _gamelogicPerformanceStats.TryGetPerformanceStats(out var performanceStats)) {
				writeBuffer.GamelogicCallbackRateHz = performanceStats.CallbackRateHz;
			}
			if (_gamelogicLatencyStats != null && _gamelogicLatencyStats.TryGetLatencyStats(out var latencyStats)) {
				writeBuffer.LastSwitchObservationUsec = latencyStats.LastSwitchObservationUsec;
				writeBuffer.LastCoilOutputUsec = latencyStats.LastCoilOutputUsec;
			}
			var diagDoneTicks = Stopwatch.GetTimestamp();

			// Copy PinMAME state (coils, lamps, GI)
			writeBuffer.CoilCount = 0;
			writeBuffer.LampCount = 0;
			writeBuffer.GICount = 0;
			_sharedStateWriter?.WriteSharedState(ref writeBuffer);
			if (SimulationTrace.IsRecording) {
				SimulationTrace.Tick.DiagUsec = SimulationTrace.ElapsedUsec(diagStartTicks, diagDoneTicks);
				SimulationTrace.Tick.WriterUsec = SimulationTrace.ElapsedUsec(diagDoneTicks, Stopwatch.GetTimestamp());
			}

			// Increment physics state version (main thread will detect changes)
			writeBuffer.PhysicsStateVersion++;

			// Snapshot animation data from physics state maps into the buffer.
			// Acquire the physics lock for the snapshot copy so teardown cannot
			// dispose the native maps between ExecuteTick() and publication.
			var snapshotStartUsec = GetTimestampUsec();
			if (!_physicsEngine.TrySnapshotAnimations(ref writeBuffer)) {
				return;
			}
			_lastSnapshotCopyUsec = GetTimestampUsec() - snapshotStartUsec;
			writeBuffer.SnapshotCopyUsec = _lastSnapshotCopyUsec;
			if (SimulationTrace.IsRecording) {
				SimulationTrace.Tick.SnapshotUsec = (int)_lastSnapshotCopyUsec;
			}
			writeBuffer.PublishRealTimeUsec = GetTimestampUsec();

			// Atomically publish this buffer (lock-free triple-buffer swap)
			_sharedState.PublishWriteBuffer();
		}

		private static long GetTimestampUsec() => VpeClock.NowUsec;

		// PhysicsUpdate steps all the way to the requested clock under PhysicsLock.
		// A wholesale jump after an expensive contact multiplies the same work
		// before inputs, the emulation fence or a new snapshot get another turn.
		internal static long ClockCorrectionUsec(long aheadUsec) => math.min(aheadUsec, PhysicsConstants.PhysicsStepTime);

		private long ScaledTickIntervalUsec()
		{
			var scaledTickUsec = (long)math.round(TickIntervalUsec * Volatile.Read(ref _simulationClockScale));
			return scaledTickUsec < 0 ? 0 : scaledTickUsec;
		}

		#endregion

		private void OnGamelogicStarted(object sender, EventArgs e)
		{
			ResetInputNotifications();
			_gamelogicStarted = true;
			_inputMappingsBuilt = false; // switches can be populated after init
			_needsInitialSwitchSync = true;
		}

		#region Dispose

		/// <summary>
		/// Stops the thread and frees what it used. If the thread doesn't end in time, that is freed only once a
		/// later <see cref="Stop"/> sees it end, since the thread may still use it.
		/// </summary>
		public void Dispose()
		{
			if (_disposed || _disposePending) {
				return;
			}
			if (_gamelogicEngine != null) {
				_gamelogicEngine.OnStarted -= OnGamelogicStarted;
			}
			// a thread that an earlier stop already waited for gets no second full wait
			if (Stop(_running ? DefaultStopTimeoutMs : 0)) {
				ReleaseResources();
			} else {
				_disposePending = true;
				Logger.Error($"{LogPrefix} [SimulationThread] Thread still runs; what it uses stays allocated until it exits.");
			}
		}

		private void ReleaseResources()
		{
			_disposePending = false;
			_disposed = true;
			_inputDispatcher?.Dispose();
			lock (_externalSwitchQueueLock) {
				_externalSwitchQueue.Clear();
			}
			_inputBuffer?.Dispose();
			_sharedState?.Dispose();
		}

		#endregion
	}

	/// <summary>
	/// One switch driven by an input action on the simulation thread.
	/// </summary>
	internal sealed class InputSwitchBinding
	{
		public string SwitchId;
		public bool InvertsPressed;
		public bool ToggleOnPress;
		public bool State;
	}

	/// <summary>
	/// A switch the table maps to an input action, as handed to the simulation thread.
	/// </summary>
	internal readonly struct InputSwitchMapping
	{
		public readonly string InputAction;
		public readonly string SwitchId;
		public readonly bool NormallyClosed;

		public InputSwitchMapping(string inputAction, string switchId, bool normallyClosed)
		{
			InputAction = inputAction;
			SwitchId = switchId;
			NormallyClosed = normallyClosed;
		}
	}
}
