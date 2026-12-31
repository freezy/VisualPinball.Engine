// Visual Pinball Engine
// Copyright (C) 2023 freezy and VPE Team
// https://github.com/freezy/VisualPinball.Engine
//
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using NLog;
using UnityEngine;
using VisualPinball.Engine.Common;
using Logger = NLog.Logger;

namespace VisualPinball.Unity.Simulation
{
	/// <summary>
	/// Serialized nudge sensor settings stored on <see cref="SimulationThreadComponent"/>.
	/// </summary>
	/// <remarks>
	/// The component stores mappings as strings so they can be packed with the
	/// table and survive native device ids that contain punctuation. At runtime
	/// <see cref="ToEngineConfig"/> converts these strings into managed
	/// <see cref="NudgeSensorConfig"/> objects used by the physics engine.
	/// </remarks>
	[Serializable]
	public sealed class SimulationThreadNudgeSensorConfig
	{
		public NudgeSensorType Type = NudgeSensorType.CabinetDirect;

		// A table is authored up to 2. The player's own sensors, which take these settings' place, go further.
		[Range(0f, 2f)]
		public float Strength = 1f;

		[Range(0f, 200f)]
		public float CabinetMassKg = 113f;

		[Tooltip("Rotates the sensor board X/Y axes into cabinet coordinates.")]
		public NudgeSensorMountRotation MountRotation = NudgeSensorMountRotation.Rotation0;

		[Tooltip("Mirrors the sensor board X axis before applying mount rotation.")]
		public bool MountMirror;

		public string X = string.Empty;
		public string Y = string.Empty;
		public string AccelerationX = string.Empty;
		public string AccelerationY = string.Empty;
		public string VelocityX = string.Empty;
		public string VelocityY = string.Empty;

		/// <summary>
		/// Clamps numeric values and normalizes null mapping strings.
		/// </summary>
		public void Normalize()
		{
			Strength = Mathf.Clamp(Strength, 0f, NudgeSensorSetup.MaxStrength);
			CabinetMassKg = Mathf.Clamp(CabinetMassKg <= 0f ? 113f : CabinetMassKg, 0f, 200f);
			MountRotation = NudgeSensorMountTransform.NormalizeRotation(MountRotation);
			X ??= string.Empty;
			Y ??= string.Empty;
			AccelerationX ??= string.Empty;
			AccelerationY ??= string.Empty;
			VelocityX ??= string.Empty;
			VelocityY ??= string.Empty;
		}

		/// <summary>
		/// Converts serialized component settings to the runtime nudge config.
		/// </summary>
		public NudgeSensorConfig ToEngineConfig()
		{
			return ToCabinetSettings().ToEngineConfig();
		}

		/// <summary>
		/// Converts this component-specific sensor shape into the shared cabinet
		/// input settings object.
		/// </summary>
		public CabinetNudgeSensorSettings ToCabinetSettings()
		{
			return CabinetNudgeSensorSettings.From(this);
		}

		/// <summary>
		/// Captures the current raw value of every mapped axis as its neutral
		/// center.
		/// </summary>
		/// <returns>The number of mappings whose raw center was updated.</returns>
		[Obsolete("Use NudgeSensorCalibration to collect fresh rest samples. This method captures a single snapshot.")]
		public int CalibrateRawCenters(IReadOnlyList<NativeInputDeviceInfo> devices)
		{
			var count = 0;
			count += CalibrateRawCenter(ref X, devices);
			count += CalibrateRawCenter(ref Y, devices);
			count += CalibrateRawCenter(ref AccelerationX, devices);
			count += CalibrateRawCenter(ref AccelerationY, devices);
			count += CalibrateRawCenter(ref VelocityX, devices);
			count += CalibrateRawCenter(ref VelocityY, devices);
			return count;
		}

		/// <summary>
		/// Clears saved neutral centers from every mapping.
		/// </summary>
		public void ResetRawCenters()
		{
			ResetRawCenter(ref X);
			ResetRawCenter(ref Y);
			ResetRawCenter(ref AccelerationX);
			ResetRawCenter(ref AccelerationY);
			ResetRawCenter(ref VelocityX);
			ResetRawCenter(ref VelocityY);
		}

		/// <summary>
		/// Updates one serialized mapping with the current raw axis center.
		/// </summary>
		private static int CalibrateRawCenter(ref string value, IReadOnlyList<NativeInputDeviceInfo> devices)
		{
			if (!SensorMapping.TryParse(value, out var mapping)) {
				return 0;
			}
			if (!TryFindAxis(devices, mapping.DeviceId, mapping.AxisId, out var axis)) {
				return 0;
			}
			mapping.RawCenter = axis.RawValue;
			value = mapping.ToString();
			return 1;
		}

		/// <summary>
		/// Clears one serialized mapping's raw center without changing device/axis
		/// identity.
		/// </summary>
		private static void ResetRawCenter(ref string value)
		{
			if (!SensorMapping.TryParse(value, out var mapping)) {
				return;
			}
			mapping.RawCenter = 0f;
			value = mapping.ToString();
		}

		/// <summary>
		/// Finds the current axis snapshot for a serialized mapping.
		/// </summary>
		private static bool TryFindAxis(IReadOnlyList<NativeInputDeviceInfo> devices, string deviceId, int axisId,
			out NativeInputAxisInfo axis)
		{
			if (devices != null) {
				for (var i = 0; i < devices.Count; i++) {
					var device = devices[i];
					if (device.Id != deviceId || device.Axes == null) {
						continue;
					}
					for (var j = 0; j < device.Axes.Count; j++) {
						if (device.Axes[j].AxisId == axisId) {
							axis = device.Axes[j];
							return true;
						}
					}
				}
			}
			axis = default;
			return false;
		}
	}

	/// <summary>
	/// Unity component that manages the high-performance simulation thread.
	/// Add this to your table GameObject to enable sub-millisecond input latency.
	///
	/// Architecture:
	/// - Simulation thread runs at 1000 Hz (1ms per tick)
	/// - Input polling thread runs at 500-1000 Hz
	/// - Unity main thread runs at display refresh rate (60-144 Hz)
	/// - Lock-free communication between threads using ring buffers and triple-buffering
	/// </summary>
	[AddComponentMenu("Pinball/Simulation Thread")]
	[RequireComponent(typeof(PhysicsEngine))]
	[PackAs("SimulationThread")]
	public class SimulationThreadComponent : MonoBehaviour, IPackable, ISimulationClockSource
	{
		private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
		private const string LogPrefix = "[VPE]";

		public static SimulationThreadComponent EnsureFor(PhysicsEngine physicsEngine)
		{
			if (!physicsEngine) {
				return null;
			}

			return physicsEngine.GetComponent<SimulationThreadComponent>()
				?? physicsEngine.gameObject.AddComponent<SimulationThreadComponent>();
		}

		public static SimulationThreadComponent EnsureForTable(GameObject tableRoot)
		{
			if (!tableRoot) {
				return null;
			}

			return EnsureFor(tableRoot.GetComponentInChildren<PhysicsEngine>(true));
		}

		#region Inspector Fields

		[Header("Simulation Settings")]
		[Tooltip("Enable the high-performance simulation thread (1000 Hz)")]
		public bool EnableSimulationThread = true;

		[Tooltip("Enable native input polling (requires the VisualPinball.NativeInput native plugin for the current platform)")]
		public bool EnableNativeInput = true;

		[Tooltip("Input polling interval in microseconds (default 500 us = 2000 Hz)")]
		[Range(100, 2000)]
		public int InputPollingIntervalUs = 500;

		[Header("Nudge Sensors")]
		[Tooltip("Default analog nudge sensor mappings used by editor/direct play mode. The player app can still override these from its user config.")]
		public List<SimulationThreadNudgeSensorConfig> NudgeSensors = new();

		[Header("Plunger Sensors")]
		[Tooltip("Default analog plunger sensor mappings used by editor/direct play mode. The player app can still override these from its user config.")]
		public List<CabinetPlungerSensorSettings> PlungerSensors = new();

		[Header("Debug")]
		[Tooltip("Show simulation statistics in console")]
		public bool ShowStatistics = false;

		[Tooltip("Statistics update interval in seconds")]
		[Range(1f, 10f)]
		public float StatisticsInterval = 5f;

		[Tooltip("In the editor, record the last ten minutes of simulation-thread and frame timing and write them as CSV files to Logs/SimulationTrace when the simulation stops. A player keeps a summary of the last minute instead. -simulation-trace (CSV files) and -no-simulation-trace (nothing) on the command line override this. Not packaged.")]
		public bool RecordSimulationTrace = true;

		#endregion

		#region Fields

		private PhysicsEngine _physicsEngine;
		private IGamelogicEngine _gamelogicEngine;
		private SimulationThread _simulationThread;
		// A thread that StopSimulation could not see end. It may still step the physics, so the physics stays with
		// it until a later StopSimulation sees it end, and no simulation starts meanwhile.
		private SimulationThread _stoppingThread;
		// Hardware-rule wire coils by input action, kept here so they outlive any one thread.
		private readonly Dictionary<string, List<ISimulationThreadCoil>> _inputActionWireCoils = new();
		private NativeInputManager _inputManager;

		private bool _started = false;
		private float _lastStatisticsTime;
		private float _simulationThreadSpeedX;
		private float _simulationThreadHz;
		private long _lastSampleSimulationUsec;
		private float _lastSampleUnscaledTime;

		public float SimulationThreadSpeedX => _simulationThreadSpeedX;
		public float SimulationThreadHz => _simulationThreadHz;
		public float InputThreadTargetHz => _inputManager?.TargetPollingHz ?? 0f;
		public float InputThreadActualHz => _inputManager?.ActualEventRateHz ?? 0f;
		public bool IsRunning => _started;
		/// <summary>
		/// Whether a stopped simulation's thread has not ended yet. <see cref="StopSimulation(int)"/> waits for it again.
		/// </summary>
		public bool IsStopping => _stoppingThread != null;

		#endregion

		#region Packaging

		public byte[] Pack() => SimulationThreadComponentPackable.Pack(this);

		public byte[] PackReferences(Transform root, PackagedRefs refs, PackagedFiles files) => null;

		public void Unpack(byte[] bytes) => SimulationThreadComponentPackable.Unpack(bytes, this);

		public void UnpackReferences(byte[] bytes, Transform root, PackagedRefs refs, PackagedFiles files) { }

		#endregion

		#region Unity Lifecycle

		private void Awake()
		{
			_physicsEngine = GetComponent<PhysicsEngine>();
			// Note: Player.GamelogicEngine is assigned in Player.Awake().
			// Script execution order can cause this Awake() to run first, so we resolve
			// the engine again in StartSimulation().
		}

		private void Start()
		{
			if (!EnableSimulationThread)
			{
				Logger.Info($"{LogPrefix} [SimulationThreadComponent] Simulation thread disabled");
				return;
			}

			StartSimulation();
		}

		/// <summary>
		/// Gameplay input from sources other than the native poller, e.g. VR controllers: each source holds
		/// actions on its own, and an action is down while the keyboard, the cabinet or any source holds it. Presses
		/// are taken while the simulation runs and isn't paused.
		/// </summary>
		/// <remarks>Needs the simulation thread: without it, presses are dropped.</remarks>
		public ExternalInputQueue ExternalInput { get; } = new();

		private GameplayStartGate _heldGate;
		private bool _pausedWhileHeld;

		/// <summary>
		/// Whether the host holds gameplay (<see cref="GameplayStartGate"/>), or permitted it but the player didn't
		/// start its gameplay yet. If so, the simulation starts once the player did.
		/// </summary>
		private bool DeferWhileHeld(Player player)
		{
			var gate = player != null ? player.GameplayStartGate : null;
			if (gate == null || gate.IsReleased) {
				return false;
			}
			if (_heldGate != gate) {
				ReleaseHeldGate();
				_heldGate = gate;
				gate.Opened += OnGameplayPermitted;
				Logger.Info($"{LogPrefix} [SimulationThreadComponent] Simulation held until gameplay is permitted");
			}
			return true;
		}

		private void OnGameplayPermitted()
		{
			if (_heldGate == null) {
				// stopped meanwhile, e.g. by another listener of the same gate
				return;
			}
			ReleaseHeldGate();
			if (this != null && isActiveAndEnabled) {
				StartSimulation();
			}
		}

		private void ReleaseHeldGate()
		{
			if (_heldGate != null) {
				_heldGate.Opened -= OnGameplayPermitted;
				_heldGate = null;
			}
		}

		private Player ResolvePlayer() => GetComponent<Player>() ?? GetComponentInParent<Player>() ?? GetComponentInChildren<Player>();

		/// <summary>
		/// Raised once on the main thread when the simulation thread died because of an
		/// exception. The table is frozen from then on.
		/// </summary>
		public event Action<Exception> SimulationFaulted;

		/// <summary>
		/// The exception that stopped the simulation thread, or null.
		/// </summary>
		public Exception SimulationFault => _simulationThread?.Fault;

		private bool _faultRaised;

		bool ISimulationClockSource.TryGetClock(out long simulationUsec, out long realUsec, out long droppedUsec)
		{
			if (!_started || _simulationThread == null) {
				simulationUsec = realUsec = droppedUsec = 0;
				return false;
			}
			ref readonly var state = ref _simulationThread.GetSharedState();
			simulationUsec = state.SimulationTimeUsec;
			realUsec = state.RealTimeUsec;
			droppedUsec = state.DroppedBacklogUsec;
			return true;
		}

		private void Update()
		{
			if (!_started || _simulationThread == null) return;

			var fault = _simulationThread.Fault;
			if (fault != null && !_faultRaised) {
				_faultRaised = true;
				SimulationFaulted?.Invoke(fault);
				// a handler may have stopped the simulation
				if (!_started || _simulationThread == null) return;
			}

			_simulationThread.SyncClockFromMainThread(_physicsEngine.CurrentSimulationClockUsec, _physicsEngine.CurrentSimulationClockScale);

			// Engines that are not thread-safe for switch updates receive queued
			// events here on Unity's main thread.
			_simulationThread.FlushMainThreadInputDispatch();

			// Read shared state from simulation thread
			ref readonly var state = ref _simulationThread.GetSharedState();

			// Apply state to Unity GameObjects
			ApplySimulationState(in state);

			UpdateSimulationSpeed(in state);

			// Show statistics
			if (ShowStatistics && Time.time - _lastStatisticsTime >= StatisticsInterval)
			{
				LogStatistics(in state);
				_lastStatisticsTime = Time.time;
			}
		}

		private void OnDestroy()
		{
			ReleaseHeldGate();
			StopSimulation();
		}

		private void OnDisable()
		{
			StopSimulation();
		}

		private void OnApplicationQuit()
		{
			StopSimulation();
		}

		#endregion

		#region Public API

		/// <summary>
		/// Starts the simulation thread, native input polling, and external physics
		/// timing.
		/// </summary>
		public void StartSimulation()
		{
			if (_started) return;
			if (_stoppingThread != null && !StopSimulation(0)) {
				Logger.Error($"{LogPrefix} [SimulationThreadComponent] Not starting: the thread of the last simulation still runs.");
				return;
			}

			try
			{
				var player = ResolvePlayer();
				if (DeferWhileHeld(player)) {
					return;
				}
				// a pause the host asked for while it held gameplay holds from the first tick
				var startPaused = _pausedWhileHeld;
				_pausedWhileHeld = false;

				// Resolve dependencies (safe even if Awake order differs)
				_physicsEngine ??= GetComponent<PhysicsEngine>();
				if (_gamelogicEngine == null) {
					_gamelogicEngine = player != null
						? player.GamelogicEngine
						: (GetComponent<IGamelogicEngine>() ?? GetComponentInParent<IGamelogicEngine>() ?? GetComponentInChildren<IGamelogicEngine>());
				}

				if (_gamelogicEngine == null) {
					Logger.Warn($"{LogPrefix} [SimulationThreadComponent] No IGamelogicEngine found (input will not reach PinMAME)");
				}

				// Enable external timing on PhysicsEngine
				// This disables Unity's Update() loop and gives control to the simulation thread
				_physicsEngine.SetExternalTiming(true);
				ApplyNudgeSensorSettings();
				ApplyPlungerSensorSettings();

				// Create simulation thread
				_simulationThread = new SimulationThread(_physicsEngine, _gamelogicEngine,
					player != null
						? new Action<string, float>((coilId, value) => player.DispatchCoilSimulationThread(coilId, value))
						: null);
				_simulationThread.ExternalInput = ExternalInput;
				if (player != null) {
					_simulationThread.MainThreadInputObserver = player.NotifyCabinetInputAction;
					var mappings = player.SwitchMapping;
					_simulationThread.SetInputSwitchMappings(mappings
						.Where(m => m.Source == SwitchSource.InputSystem && !string.IsNullOrEmpty(m.InputAction)
							&& !TiltBobComponent.OwnsTiltInputDestination(m, mappings))
						.Select(m => new InputSwitchMapping(m.InputAction, m.Id, m.IsNormallyClosed))
						.ToArray());
				}
				ConfigureTiltBobRouting();
				ApplyInputActionWireCoils(_simulationThread);
				// a table whose gameplay was held starts its clock now, not at activation
				_physicsEngine.RestartClockAfterHold();
				_simulationThread.SyncClockFromMainThread(_physicsEngine.CurrentSimulationClockUsec, _physicsEngine.CurrentSimulationClockScale);
				if (startPaused) {
					_simulationThread.Pause();
				}

				// Provide the triple-buffered SimulationState to PhysicsEngine so
				// that ApplyMovements() can read lock-free snapshots.
				_physicsEngine.SetSimulationState(_simulationThread.SharedState);

				// Initialize and start native input if enabled
				if (EnableNativeInput)
				{
					_inputManager = NativeInputManager.Instance;
					if (_inputManager.Initialize())
					{
						_inputManager.SetSimulationThread(_simulationThread);
						_physicsEngine.AttachNativeInputManager(_inputManager);
						_inputManager.StartPolling(InputPollingIntervalUs);
					}
					else
					{
						Logger.Warn($"{LogPrefix} [SimulationThreadComponent] Native input not available, falling back to Unity Input System");
					}
				}

				// Timing trace: CSVs of the last minutes for table developers, a summary of the
				// last minute for players
				SimulationTrace.Mode = SimulationTrace.ResolveMode(SimulationTrace.CommandLineOverride(), Application.isEditor, RecordSimulationTrace, VpeProfiler.IsEnabled);
				SimulationTrace.OutputDirectory = SimulationTrace.DefaultOutputDirectory();

				// Start simulation thread
				_simulationThread.Start(startPaused);
				if (startPaused) {
					GetComponent<RollingSoundComponent>()?.SetPaused(true);
				}

				_started = true;
				_faultRaised = false;
				PerformanceMonitor.SimulationClock = this;
				_lastStatisticsTime = Time.time;

				Logger.Info($"{LogPrefix} [SimulationThreadComponent] Simulation started with external physics timing");
			}
			catch (Exception ex)
			{
				Logger.Error(ex, "{Prefix:l} [SimulationThreadComponent] Failed to start simulation", LogPrefix);
			}
		}

		/// <summary>
		/// Stops the simulation and input threads and returns the physics engine to
		/// Unity-driven timing.
		/// </summary>
		/// <remarks>A thread that an earlier stop gave up on is only checked, not waited for again: teardown calls
		/// this from several places. <see cref="StopSimulation(int)"/> waits.</remarks>
		/// <returns>Whether the simulation thread has ended, or there was none. See <see cref="StopSimulation(int)"/>.</returns>
		public bool StopSimulation() => StopSimulation(_started ? SimulationThread.DefaultStopTimeoutMs : 0);

		/// <summary>
		/// Stops the simulation and input threads and returns the physics engine to
		/// Unity-driven timing, once the simulation thread has ended.
		/// </summary>
		/// <param name="timeoutMs">How long to wait for the simulation thread to end.</param>
		/// <returns>Whether the simulation thread has ended, or there was none. When it hasn't, it may still
		/// step the physics: the physics stays with it, nothing of the table may be destroyed under it, and a
		/// later call waits for it again (<see cref="IsStopping"/>).</returns>
		public bool StopSimulation(int timeoutMs)
		{
			// a start waiting for the host is called off too
			ReleaseHeldGate();
			_pausedWhileHeld = false;
			if (!_started) {
				return _stoppingThread == null || FinishStop(timeoutMs);
			}

			_physicsEngine?.DetachNativeInputManager(_inputManager);
			_inputManager?.StopPolling();
			_inputManager?.Dispose();
			_inputManager = null;
			_stoppingThread = _simulationThread;
			_simulationThread = null;

			_started = false;
			if (PerformanceMonitor.SimulationClock == this) {
				PerformanceMonitor.SimulationClock = null;
			}
			_simulationThreadSpeedX = 0f;
			_simulationThreadHz = 0f;
			_lastSampleSimulationUsec = 0;
			_lastSampleUnscaledTime = 0f;

			if (_stoppingThread == null) {
				RestoreUnityTiming();
				return true;
			}
			// what the thread used is freed once it has ended, by the stop that sees it end
			if (!_stoppingThread.Stop(timeoutMs)) {
				Logger.Error($"{LogPrefix} [SimulationThreadComponent] The simulation thread did not end within {timeoutMs} ms. The physics stays with it until it does.");
				return false;
			}
			return Stopped();
		}

		// a later wait for a thread that the first one gave up on
		private bool FinishStop(int timeoutMs) => _stoppingThread.Stop(timeoutMs) && Stopped();

		// runs the given thread as StartSimulation would, without a table, so a test can hold it
		internal void StartForTests(PhysicsEngine physicsEngine, SimulationThread thread)
		{
			_physicsEngine = physicsEngine;
			_physicsEngine.SetExternalTiming(true);
			_physicsEngine.SetSimulationState(thread.SharedState);
			_simulationThread = thread;
			thread.Start();
			_started = true;
		}

		private bool Stopped()
		{
			// the physics lets go of the shared state before it's freed
			RestoreUnityTiming();
			_stoppingThread?.Dispose();
			_stoppingThread = null;
			return true;
		}

		private void RestoreUnityTiming()
		{
			// Restore normal Unity Update() loop timing
			if (_physicsEngine != null) {
				_physicsEngine.SetExternalTiming(false);
				_physicsEngine.SetSimulationState(null);
			}
			Logger.Info($"{LogPrefix} [SimulationThreadComponent] Simulation stopped");
		}

		/// <summary>
		/// Pause the simulation (for debugging)
		/// </summary>
		public void PauseSimulation()
		{
			if (_simulationThread == null) {
				var player = ResolvePlayer();
				if (_heldGate != null || player != null && !player.GameplayStartGate.IsReleased) {
					_pausedWhileHeld = true;
				}
			}
			_simulationThread?.Pause();
			if (_simulationThread != null) GetComponent<RollingSoundComponent>()?.SetPaused(true);
		}

		/// <summary>
		/// Resume the simulation
		/// </summary>
		public void ResumeSimulation()
		{
			_pausedWhileHeld = false;
			_simulationThread?.Resume();
			if (_simulationThread != null) GetComponent<RollingSoundComponent>()?.SetPaused(false);
		}

		/// <summary>
		/// Returns a copy of the latest simulation-state snapshot (timing/latency/diagnostics) for a
		/// performance overlay. Empty <c>default</c> when not running.
		/// </summary>
		/// <remarks><b>Thread:</b> Main thread only.</remarks>
		public SimulationState.Snapshot GetCurrentSnapshot()
		{
			return _started && _simulationThread != null ? _simulationThread.GetSharedState() : default;
		}

		/// <summary>
		/// Mean milliseconds from input to the first powered flipper transform update.
		/// Returns zero without a recent sample. Excludes rendering and presentation.
		/// Works for any table with flippers (independent of the gamelogic engine's coil-latency stats).
		/// Main-thread only.
		/// </summary>
		public float SampleInputLatencyMs() => InputLatencyTracker.SampleFlipperLatencyMs();

		/// <summary>
		/// Lists native input devices that can be mapped to nudge sensors.
		/// </summary>
		public IReadOnlyList<NativeInputDeviceInfo> ListNudgeInputDevices()
		{
			var inputManager = _inputManager ?? NativeInputManager.TryGetExistingInstance();
			return inputManager == null ? Array.Empty<NativeInputDeviceInfo>() : inputManager.ListDevices();
		}

		/// <summary>
		/// Captures the current native-input settings from this component and the
		/// current nudge settings from the sibling physics engine.
		/// </summary>
		public CabinetInputSettings GetCabinetInputSettings()
		{
			_physicsEngine ??= GetComponent<PhysicsEngine>();
			var settings = new CabinetInputSettings {
				enableNativeInput = EnableNativeInput,
				inputPollingIntervalUs = InputPollingIntervalUs,
				nudge = _physicsEngine != null ? _physicsEngine.GetNudgeSettings() : new CabinetNudgeSettings()
			};
			settings.nudge.sensors = CabinetNudgeSensorSettings.FromSimulationThreadSensors(NudgeSensors);
			settings.plunger = new CabinetPlungerSettings {
				retract = _physicsEngine != null && _physicsEngine.PlungerRetract,
				sensors = CabinetPlungerSensorSettings.CloneAll(PlungerSensors)
			};
			settings.Normalize();
			return settings;
		}

		/// <summary>
		/// Applies shared cabinet-input settings to this component and, optionally,
		/// to the sibling physics engine.
		/// </summary>
		public void ApplyCabinetInputSettings(CabinetInputSettings settings, bool applyNudgeToPhysics = true)
		{
			settings ??= new CabinetInputSettings();
			settings.Normalize();

			EnableNativeInput = settings.enableNativeInput;
			InputPollingIntervalUs = settings.inputPollingIntervalUs;
			ApplyNudgeSettings(settings.nudge, applyNudgeToPhysics);
			ApplyPlungerSettings(settings.plunger, applyNudgeToPhysics);
			ApplyNativeInputSettingsIfRunning();
		}

		/// <summary>
		/// Applies only the shared plunger settings, keeping native input polling
		/// options unchanged.
		/// </summary>
		/// <param name="applyToPhysics">Also push the retract preference to the sibling physics engine.</param>
		public void ApplyPlungerSettings(CabinetPlungerSettings settings, bool applyToPhysics = true)
		{
			settings ??= new CabinetPlungerSettings();
			settings.Normalize();

			PlungerSensors = CabinetPlungerSensorSettings.CloneAll(settings.sensors);
			ApplyPlungerSensorSettings();

			if (applyToPhysics) {
				_physicsEngine ??= GetComponent<PhysicsEngine>();
				settings.ApplyTo(_physicsEngine);
			}
		}

		/// <summary>
		/// Pushes the serialized plunger sensor settings into the physics engine.
		/// </summary>
		public void ApplyPlungerSensorSettings()
		{
			_physicsEngine ??= GetComponent<PhysicsEngine>();
			if (_physicsEngine == null) {
				return;
			}
			var settings = new CabinetPlungerSettings { sensors = PlungerSensors ?? new List<CabinetPlungerSensorSettings>() };
			_physicsEngine.ConfigurePlungerSensors(settings.ToEngineSensorConfigs());
		}

		/// <summary>
		/// Applies only the shared nudge settings, keeping native input polling
		/// options unchanged.
		/// </summary>
		public void ApplyNudgeSettings(CabinetNudgeSettings settings, bool applyNudgeToPhysics = true)
		{
			settings ??= new CabinetNudgeSettings();
			settings.Normalize();

			NudgeSensors = settings.ToSimulationThreadSensorConfigs();
			ApplyNudgeSensorSettings();

			if (applyNudgeToPhysics) {
				_physicsEngine ??= GetComponent<PhysicsEngine>();
				settings.ApplyTo(_physicsEngine);
			} else {
				ConfigureTiltBobRouting();
			}
		}

		/// <summary>
		/// Routes plumb tilt edges between the simulation thread and the table's tilt-bob
		/// component that owns the authored switch mapping.
		/// </summary>
		internal void ConfigureTiltBobRouting(TiltBobComponent tiltBob = null)
		{
			if (_simulationThread == null) {
				return;
			}

			tiltBob ??= FindTiltBobComponent();
			if (tiltBob?.HasRegisteredSwitch != true) {
				_simulationThread.SetTiltBobDispatchers(null, null);
				return;
			}
			_simulationThread.SetTiltBobDispatchers(
				tiltBob.UsesPhysicalTiltInput ? tiltBob.SetPhysicalTilt : null,
				tiltBob.CreateSimulatedTiltDispatcher());
		}

		private TiltBobComponent FindTiltBobComponent()
		{
			_physicsEngine ??= GetComponent<PhysicsEngine>();
			if (_physicsEngine != null) {
				return TiltBobComponent.FindFor(_physicsEngine);
			}

			return GetComponentInParent<TiltBobComponent>(true)
			       ?? GetComponentInChildren<TiltBobComponent>(true);
		}

		/// <summary>
		/// Reconciles native input polling with the current component fields when
		/// settings are changed while Play Mode is already running.
		/// </summary>
		private void ApplyNativeInputSettingsIfRunning()
		{
			if (!_started || _simulationThread == null) {
				return;
			}

			if (!EnableNativeInput) {
				_physicsEngine?.DetachNativeInputManager(_inputManager);
				_inputManager?.StopPolling();
				return;
			}

			_inputManager ??= NativeInputManager.Instance;
			if (!_inputManager.Initialize()) {
				Logger.Warn($"{LogPrefix} [SimulationThreadComponent] Native input not available, falling back to Unity Input System");
				return;
			}

			_inputManager.SetSimulationThread(_simulationThread);
			_physicsEngine?.AttachNativeInputManager(_inputManager);
			var pollingIntervalUs = InputPollingIntervalUs;
#if UNITY_EDITOR
			if (pollingIntervalUs < 1000) {
				pollingIntervalUs = 1000;
			}
#endif
			if (_inputManager.IsPolling) {
				var targetPollingHz = pollingIntervalUs > 0 ? 1000000f / pollingIntervalUs : 0f;
				if (Mathf.Abs(_inputManager.TargetPollingHz - targetPollingHz) < 0.1f) {
					return;
				}
				_inputManager.StopPolling();
			}
			_inputManager.StartPolling(InputPollingIntervalUs);
		}

		/// <summary>
		/// Pushes serialized nudge sensor settings into the physics engine.
		/// </summary>
		public void ApplyNudgeSensorSettings()
		{
			if (_physicsEngine == null) {
				_physicsEngine = GetComponent<PhysicsEngine>();
			}
			if (_physicsEngine == null) {
				return;
			}

			NudgeSensors ??= new List<SimulationThreadNudgeSensorConfig>();
			if (NudgeSensors.Count > NudgeState.MaxSensors) {
				NudgeSensors.RemoveRange(NudgeState.MaxSensors, NudgeSensors.Count - NudgeState.MaxSensors);
			}

			var configs = new List<NudgeSensorConfig>(NudgeSensors.Count);
			for (var i = 0; i < NudgeSensors.Count; i++) {
				NudgeSensors[i] ??= new SimulationThreadNudgeSensorConfig();
				configs.Add(NudgeSensors[i].ToEngineConfig());
			}
			_physicsEngine.ConfigureNudgeSensors(configs);
		}

		/// <summary>
		/// Calibrates all mapped nudge channels around their current raw input
		/// values.
		/// </summary>
		/// <remarks>
		/// This is intentionally a center capture, not a gain calibration pass. It
		/// solves the common KL25Z/Pinscape case where a resting accelerometer does
		/// not report exactly zero, while the physics-side gain calibrator continues
		/// to learn velocity/acceleration scale from motion.
		/// </remarks>
		[Obsolete("Use NudgeSensorCalibration to collect fresh rest samples. This method captures a single snapshot.")]
		public int CalibrateNudgeSensorCenters()
		{
			var devices = ListNudgeInputDevices();
			var calibrated = 0;
			if (NudgeSensors != null) {
				foreach (var sensor in NudgeSensors) {
					calibrated += sensor?.CalibrateRawCenters(devices) ?? 0;
				}
			}
			if (calibrated > 0) {
				ApplyNudgeSensorSettings();
			}
			return calibrated;
		}

		/// <summary>
		/// Clears saved raw centers for all nudge mappings.
		/// </summary>
		public int ResetNudgeSensorCenters()
		{
			var reset = 0;
			if (NudgeSensors != null) {
				foreach (var sensor in NudgeSensors) {
					if (sensor == null) {
						continue;
					}
					sensor.ResetRawCenters();
					reset++;
				}
			}
			if (reset > 0) {
				ApplyNudgeSensorSettings();
			}
			return reset;
		}

		/// <summary>
		/// Attempts to map the first connected cabinet-style device to acceleration
		/// X/Y channels.
		/// </summary>
		public bool TryAutoConfigureFirstCabinetSensor(out string message)
		{
			var devices = ListNudgeInputDevices();
			foreach (var device in devices.OrderByDescending(NudgeSensorSetup.IsOpenPinballDevice)) {
				if (!NudgeSensorSetup.TryCreateCabinetSensor(device, out var sensor)) {
					continue;
				}
				NudgeSensors ??= new List<SimulationThreadNudgeSensorConfig>();
				if (NudgeSensors.Count > 0) {
					var existing = NudgeSensors[0];
					if (NudgeSensorSetup.IsOpenPinballDevice(device) && existing != null) {
						var mappings = existing.ToEngineConfig();
						if (devices.Any(joystick => NudgeSensorSetup.IsPinscape(joystick)
							&& NudgeSensorSetup.IsMappedToDevice(mappings, joystick.Id))) {
							message = "A Pinscape joystick is already mapped. Select the OPD preset to switch interfaces.";
							return false;
						}
					}
					sensor.mountRotation = (int)(existing?.MountRotation ?? NudgeSensorMountRotation.Rotation0);
					sensor.mountMirror = existing?.MountMirror ?? false;
					sensor.strength = existing?.Strength ?? 1f;
					sensor.cabinetMassKg = existing?.CabinetMassKg ?? 113f;
					NudgeSensors[0] = sensor.ToSimulationThreadConfig();
				} else {
					NudgeSensors.Add(sensor.ToSimulationThreadConfig());
				}
				ApplyNudgeSensorSettings();
				message = $"Mapped {device.Name} acceleration X/Y. Check range and calibrate at rest.";
				return true;
			}
			message = "No recognized cabinet sensor found. Map generic joystick axes manually.";
			return false;
		}

		internal bool EnqueueSwitchFromMainThread(string switchId, bool isClosed)
		{
			if (!_started || _simulationThread == null) {
				return false;
			}

			return _simulationThread.EnqueueExternalSwitch(switchId, isClosed);
		}

		/// <summary>
		/// Registers a hardware-rule wire coil for simulation-thread dispatch. See
		/// <see cref="SimulationThread.RegisterInputActionWireCoil"/>. The registration is kept at
		/// component scope and applied to every simulation thread this component creates, so a
		/// rule installed before <see cref="StartSimulation"/> or retained across a stop/start
		/// cycle still reaches native-input dispatch.
		/// </summary>
		/// <returns>True when the input action is one the native poller can dispatch.</returns>
		internal bool RegisterInputActionWireCoil(string inputActionHint, ISimulationThreadCoil coil)
		{
			if (coil == null || string.IsNullOrEmpty(inputActionHint)
				|| !SimulationThread.TryMapInputActionHint(inputActionHint, out _)) {
				return false;
			}
			if (!_inputActionWireCoils.TryGetValue(inputActionHint, out var coils)) {
				coils = new List<ISimulationThreadCoil>(2);
				_inputActionWireCoils[inputActionHint] = coils;
			}
			if (!coils.Contains(coil)) {
				coils.Add(coil);
			}
			_simulationThread?.RegisterInputActionWireCoil(inputActionHint, coil);
			return true;
		}

		/// <summary>Removes a hardware-rule wire coil registered for simulation-thread dispatch.</summary>
		internal void UnregisterInputActionWireCoil(string inputActionHint, ISimulationThreadCoil coil)
		{
			if (coil == null || string.IsNullOrEmpty(inputActionHint)) {
				return;
			}
			if (_inputActionWireCoils.TryGetValue(inputActionHint, out var coils)) {
				coils.Remove(coil);
				if (coils.Count == 0) {
					_inputActionWireCoils.Remove(inputActionHint);
				}
			}
			_simulationThread?.UnregisterInputActionWireCoil(inputActionHint, coil);
		}

		private void ApplyInputActionWireCoils(SimulationThread simulationThread)
		{
			foreach (var (inputActionHint, coils) in _inputActionWireCoils) {
				foreach (var coil in coils) {
					simulationThread.RegisterInputActionWireCoil(inputActionHint, coil);
				}
			}
		}

		#endregion

		#region Private Methods

		/// <summary>
		/// Apply simulation state to Unity GameObjects
		/// </summary>
		private void ApplySimulationState(in SimulationState.Snapshot state)
		{
			// Animation data (ball positions, flipper angles, etc.) is now
			// applied lock-free by PhysicsEngine.ApplyMovements() via the
			// triple-buffered snapshot. This method handles any remaining
			// state that isn't covered by the snapshot (PinMAME coils, lamps,
			// GI).
			if (_gamelogicEngine is IGamelogicSharedStateApplier sharedStateApplier) {
				sharedStateApplier.ApplySharedState(in state);
			}
		}

		/// <summary>
		/// Log statistics about simulation performance
		/// </summary>
		private void LogStatistics(in SimulationState.Snapshot state)
		{
			long simTimeMs = state.SimulationTimeUsec / 1000;
			long realTimeMs = state.RealTimeUsec / 1000;
			double ratio = (double)simTimeMs / realTimeMs;
			var snapshotAgeUsec = state.PublishRealTimeUsec > 0 ? TimestampUsec - state.PublishRealTimeUsec : 0;
			var switchToObservationUsec = state.LastSwitchDispatchUsec > 0 && state.LastSwitchObservationUsec >= state.LastSwitchDispatchUsec
				? state.LastSwitchObservationUsec - state.LastSwitchDispatchUsec
				: -1;
			var flipperToCoilOutputUsec = state.LastFlipperInputUsec > 0 && state.LastCoilOutputUsec >= state.LastFlipperInputUsec
				? state.LastCoilOutputUsec - state.LastFlipperInputUsec
				: -1;
			var coilDispatchToPublishUsec = state.LastCoilDispatchUsec > 0 && state.PublishRealTimeUsec >= state.LastCoilDispatchUsec
				? state.PublishRealTimeUsec - state.LastCoilDispatchUsec
				: -1;

			Logger.Info($"{LogPrefix} [SimulationThread] Stats: SimTime={simTimeMs}ms, RealTime={realTimeMs}ms, Ratio={ratio:F3}x, PhysicsVer={state.PhysicsStateVersion}, Tick={state.SimulationTickDurationUsec}us, Snapshot={state.SnapshotCopyUsec}us, Kinematic={state.KinematicScanUsec}us, EventDrain={state.EventDrainUsec}us, InputQ={state.PendingInputActionCount}, ScheduledQ={state.PendingScheduledActionCount}, SwitchQ={state.ExternalSwitchQueueDepth}, GLE={state.GamelogicCallbackRateHz:F1}Hz, Fence={state.FenceUpdateIntervalUsec}us, DroppedBacklog={state.DroppedBacklogUsec / 1000}ms, SnapshotAge={snapshotAgeUsec}us, Switch->PinMAME={switchToObservationUsec}us, Flipper->Coil={flipperToCoilOutputUsec}us, Coil->Publish={coilDispatchToPublishUsec}us, Balls={state.BallCount}/{state.BallSourceCount}, Floats={state.FloatAnimationCount}/{state.FloatAnimationSourceCount}, Float2={state.Float2AnimationCount}/{state.Float2AnimationSourceCount}");

			if (state.BallSnapshotsTruncated != 0 || state.FloatAnimationsTruncated != 0 || state.Float2AnimationsTruncated != 0) {
				Logger.Warn($"{LogPrefix} [SimulationThread] Snapshot truncation detected: Balls={state.BallSnapshotsTruncated != 0}, Floats={state.FloatAnimationsTruncated != 0}, Float2={state.Float2AnimationsTruncated != 0}");
			}
		}

		private static long TimestampUsec => VpeClock.NowUsec;

		/// <summary>
		/// Updates smoothed simulation speed diagnostics for the inspector.
		/// </summary>
		private void UpdateSimulationSpeed(in SimulationState.Snapshot state)
		{
			var now = Time.unscaledTime;

			if (_lastSampleUnscaledTime <= 0f) {
				_lastSampleUnscaledTime = now;
				_lastSampleSimulationUsec = state.SimulationTimeUsec;
				_simulationThreadSpeedX = 0f;
				_simulationThreadHz = 0f;
				return;
			}

			var deltaTime = now - _lastSampleUnscaledTime;
			if (deltaTime < 0.05f) {
				return;
			}

			var deltaSimulationUsec = state.SimulationTimeUsec - _lastSampleSimulationUsec;
			if (deltaSimulationUsec < 0) {
				deltaSimulationUsec = 0;
			}

			var instantSpeedX = deltaTime > 0f ? (float)deltaSimulationUsec / (deltaTime * 1_000_000f) : 0f;
			_simulationThreadSpeedX = Mathf.Lerp(_simulationThreadSpeedX, instantSpeedX, 0.3f);
			_simulationThreadHz = _simulationThreadSpeedX * 1000f;

			_lastSampleUnscaledTime = now;
			_lastSampleSimulationUsec = state.SimulationTimeUsec;
		}

		#endregion
	}
}
