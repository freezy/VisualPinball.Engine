// Copyright (C) 2023 freezy and VPE Team
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program. If not, see <https://www.gnu.org/licenses/>.

// ReSharper disable InconsistentNaming

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using NativeTrees;
using NLog;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using VisualPinball.Engine.Common;
using VisualPinball.Unity.Collections;
using VisualPinball.Unity.Simulation;
using AABB = NativeTrees.AABB;
using Debug = UnityEngine.Debug;
using Logger = NLog.Logger;
using Random = Unity.Mathematics.Random;

namespace VisualPinball.Unity
{
	[Serializable]
	public struct UnifiedDriveSettings
	{
		internal const double DefaultRubberModulus = 2, DefaultRubberDamping = 0.05;

		[Tooltip("Power and hold winding supply in volts. Shared by all flippers.")]
		[Range(5, 60)] public float FlipperVoltage;
		[Tooltip("Power winding inductance curve offset, in fractions of the bobbin length. Larger values move more of the pull toward the start of the stroke.")]
		[Range(0.05f, 2)] public double FlipperCoilOffset;
		[Tooltip("Unloaded spring return time for a full stroke in milliseconds.")]
		[Range(25, 120)] public float FlipperReturnMs;
		[Tooltip("Angular stiffness of the lower flipper stop in N·m/rad. A firmer pad allows less recoil on a passive hit.")]
		[Range(5, 150)] public float FlipperRestStiffness;
		[Tooltip("Damping ratio of the lower flipper stop. Higher values dissipate more energy as the pad compresses.")]
		[Range(0.1f, 1.5f)] public float FlipperRestDamping;
		[Tooltip("Angular free play in the crank linkage in degrees. Independent of the electrical end-of-stroke switch.")]
		[Range(0, 10)] public double FlipperLinkPlay;
		[Tooltip("Axial stiffness of the engaged flipper linkage in N/mm.")]
		[Range(5, 600)] public double FlipperLinkStiffness;
		[Tooltip("Damping ratio of the engaged linkage. Higher values reduce oscillation after hitting the upper stop.")]
		[Range(0, 1.5f)] public double FlipperLinkDamping;
		[Tooltip("Young's modulus of the flipper rubber in MPa. Higher values resist compression and shear.")]
		[Range(0.5f, 15)] public double FlipperRubberModulus;
		[Tooltip("Speed-dependent normal damping of the flipper rubber in s/m.")]
		[Range(0, 1)] public double FlipperRubberDamping;
		[Tooltip("Automatic launcher work in joules over the nominal 27 mm stroke. A shorter stroke delivers proportionally less.")]
		[Range(0.1f, 5)] public float LauncherEnergy;
		[Tooltip("Slingshot winding supply in volts. Does not affect bumper rings.")]
		[Range(5, 60)] public float SlingVoltage;

		public static UnifiedDriveSettings Default => new UnifiedDriveSettings {
			FlipperVoltage = 28, FlipperCoilOffset = 0.2, FlipperReturnMs = 60,
			FlipperRestStiffness = 15, FlipperRestDamping = 0.45f,
			FlipperLinkPlay = 6, FlipperLinkStiffness = 20, FlipperLinkDamping = 0.12,
			FlipperRubberModulus = DefaultRubberModulus, FlipperRubberDamping = DefaultRubberDamping,
			LauncherEnergy = 1, SlingVoltage = 28
		};
	}

	/// <summary>
	/// Central physics engine for the Visual Pinball simulation.
	///
	/// <para><b>Operating Modes</b></para>
	/// <list type="bullet">
	///   <item><b>Single-threaded</b> (default): <see cref="Update"/> runs
	///     physics and applies movements on the Unity main thread via
	///     <c>ExecutePhysicsUpdate</c>.</item>
	///   <item><b>Simulation-thread</b>: A dedicated 1 kHz thread calls
	///     <see cref="ExecuteTick"/>. The main thread reads the latest
	///     snapshot lock-free via <see cref="PhysicsEngineThreading.ApplyMovements"/>
	///     and the triple-buffered <see cref="SimulationState"/>.</item>
	/// </list>
	///
	/// <para><b>Architecture</b></para>
	/// <para>This MonoBehaviour is a thin lifecycle/API shell. All shared
	/// mutable state lives in <see cref="PhysicsEngineContext"/> (created
	/// eagerly as a field initializer, populated in <c>Awake</c>/<c>Start</c>,
	/// disposed in <c>OnDestroy</c>).
	/// All threading/tick methods live in
	/// <see cref="PhysicsEngineThreading"/> (created at end of
	/// <c>Start</c>).</para>
	///
	/// <para><b>Threading Contract</b></para>
	/// <para>Four threads participate at runtime:</para>
	/// <list type="number">
	///   <item><b>Unity main thread</b> (~60-144 Hz) - rendering, UI, event
	///     drain, visual state application.</item>
	///   <item><b>Simulation thread</b> (1000 Hz) - physics ticks, input
	///     dispatch, coil output processing, GLE time fence.</item>
	///   <item><b>Native input polling thread</b> (500-2000 Hz) - raw
	///     keyboard/gamepad polling via the <c>VisualPinball.NativeInput</c> native plugin.</item>
	///   <item><b>PinMAME emulation thread</b> (variable, time-fenced) -
	///     ROM emulation.</item>
	/// </list>
	///
	/// <para><b>Communication Channels</b></para>
	/// <list type="table">
	///   <listheader>
	///     <term>Channel</term>
	///     <description>Direction / Protection</description>
	///   </listheader>
	///   <item>
	///     <term><see cref="SimulationState"/> (triple buffer)</term>
	///     <description>Sim -> Main. Lock-free (atomic index swap).
	///     THE canonical channel for animation data (ball positions,
	///     flipper angles, etc.).</description>
	///   </item>
	///   <item>
	///     <term><c>PendingKinematicTransforms</c></term>
	///     <description>Main -> Sim. Protected by
	///     <c>PendingKinematicLock</c>.</description>
	///   </item>
	///   <item>
	///     <term><c>InputActions</c> queue</term>
	///     <description>Any -> Sim. Protected by
	///     <c>InputActionsLock</c>. Used by component APIs
	///     (<c>Schedule</c>) to enqueue state mutations.</description>
	///   </item>
	///   <item>
	///     <term><c>EventQueue</c></term>
	///     <description>Sim -> Main. NativeQueue; drained under
	///     <c>PhysicsLock</c> via <c>Monitor.TryEnter</c>.</description>
	///   </item>
	///   <item>
	///     <term><c>PhysicsLock</c></term>
	///     <description>Coarse lock held by sim thread during tick. Main
	///     thread acquires non-blockingly for callback drain.</description>
	///   </item>
	/// </list>
	///
	/// <para><b>Lock Ordering</b></para>
	/// <para><c>PhysicsLock</c> -> <c>PendingKinematicLock</c>
	/// -> <c>InputActionsLock</c></para>
	/// </summary>
	[PackAs("PhysicsEngine")]
	public class PhysicsEngine : MonoBehaviour, IPackable
	{
		private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

		#region Configuration

		[Tooltip("Use experimental contact, flipper, slingshot and plunger models. Replaces stock flipper tuning and correction. Read at startup.")]
		public bool UseUnifiedPhysics;

		public UnifiedDriveSettings UnifiedDrives = UnifiedDriveSettings.Default;

		[Tooltip("Gravity constant, in VPX units.")]
		public float GravityStrength = PhysicsConstants.GravityConst * PhysicsConstants.DefaultTableGravity;

		[Tooltip("Keyboard nudge model.")]
		public KeyboardNudgeMode KeyboardNudgeMode = KeyboardNudgeMode.CabModel;

		[Tooltip("Keyboard nudge strength scale.")]
		[Range(0f, 2f)]
		public float KeyboardNudgeStrength = 1f;

		[Tooltip("Keyboard cabinet nudge damping ratio. Higher values make keyboard nudges settle faster.")]
		[Range(CabinetPhysicsState.MinKeyboardDampingRatio, CabinetPhysicsState.MaxKeyboardDampingRatio)]
		public float KeyboardCabinetDamping = CabinetPhysicsState.DefaultKeyboardDampingRatio;

		[HideInInspector]
		[Tooltip("Simulate a mechanical plumb-bob tilt switch from cabinet nudge.")]
		public bool SimulatedPlumb = false;

		[HideInInspector]
		[Tooltip("Mechanical plumb-bob damping scale.")]
		[Range(PlumbState.MinDamping, PlumbState.MaxDamping)]
		public float PlumbDamping = PlumbState.DefaultDamping;

		[HideInInspector]
		[Tooltip("Mechanical plumb-bob tilt threshold angle in degrees.")]
		[Range(PlumbState.MinThresholdAngle, PlumbState.MaxThresholdAngle)]
		public float PlumbThresholdAngle = PlumbState.DefaultThresholdAngle;

		[Tooltip("Render-only visual nudge strength scale.")]
		[Range(0f, 2f)]
		public float VisualNudgeStrength = 1f;

		#endregion

		#region Packaging

		public byte[] Pack() => PhysicsEnginePackable.Pack(this);

		public byte[] PackReferences(Transform root, PackagedRefs refs, PackagedFiles files) => null;

		public void Unpack(byte[] bytes) => PhysicsEnginePackable.Unpack(bytes, this);

		public void UnpackReferences(byte[] data, Transform root, PackagedRefs refs, PackagedFiles files) { }

		#endregion

		#region Fields

		/// <summary>
		/// All shared mutable state. Initialized eagerly as a field
		/// initializer so that other components' <c>Awake</c> / <c>OnEnable</c>
		/// can safely call <c>Register</c> / <c>EnableCollider</c> before
		/// this MonoBehaviour's own <c>Awake</c> runs (Unity does not
		/// guarantee <c>Awake</c> order between sibling components).
		/// Populated through <see cref="Awake"/> and <see cref="Start"/>,
		/// disposed in <see cref="OnDestroy"/>.
		/// </summary>
		[NonSerialized] private readonly PhysicsEngineContext _ctx = new();

		/// <summary>
		/// Threading/tick methods. Created at end of <see cref="Start"/>
		/// once all context fields are populated.
		/// </summary>
		[NonSerialized] private PhysicsEngineThreading _threading;

		// Lifecycle-local references (used during Awake/Start, then passed
		// to _threading constructor).
		[NonSerialized] private Player _player;
		[NonSerialized] private NudgeSystem _nudgeSystem;
		[NonSerialized] private PlungerSensorSystem _plungerSensorSystem;
		[NonSerialized] private VisualNudgeComponent _visualNudge;
		[NonSerialized] private ICollidableComponent[] _colliderComponents;
		[NonSerialized] private IKinematicTransformComponent[] _kinematicTransformComponents;
		[NonSerialized] private float4x4 _worldToPlayfield;
		[NonSerialized] private int _mainThreadManagedThreadId;
		[NonSerialized] private int _simulationThreadManagedThreadId = -1;
		[NonSerialized] private int _keyboardNudgeIndex;
		[NonSerialized] private readonly HashSet<string> _unsafeLiveStateAccessWarnings = new HashSet<string>();
		[NonSerialized] private bool _inputActionsQueueWarningIssued;
		[NonSerialized] private bool _scheduledActionsQueueWarningIssued;
		[NonSerialized] private bool _pendingNudgeQueueWarningIssued;
		[NonSerialized] private bool _pendingSensorSampleQueueWarningIssued;
		[NonSerialized] private bool _pendingPlungerSampleQueueWarningIssued;

		private const int InputActionsQueueWarningThreshold = 256;
		private const int PendingNudgeQueueCap = 64;
		private const int PendingSensorSampleQueueCap = 8192; // ~5s of a 4-channel sensor at full USB rate
		private const int PendingPlungerSampleQueueCap = 4096; // ~2s of two channels at 1 kHz
		private const int ScheduledActionsWarningThreshold = 256;

		#endregion

		private static ulong NowUsec => (ulong)(Time.timeAsDouble * 1000000);
		internal ulong CurrentSimulationClockUsec => NowUsec;
		internal float CurrentSimulationClockScale => Time.timeScale;
		internal bool UsesExternalTiming => _ctx.UseExternalTiming;

		/// <summary>
		/// Check if the physics engine has completed initialization.
		/// Used by the simulation thread to wait for physics to be ready.
		/// </summary>
		public bool IsInitialized => _ctx != null && _ctx.IsInitialized;
		public NudgeSystem NudgeSystem => _nudgeSystem;
		public PlungerSensorSystem PlungerSensorSystem => _plungerSensorSystem;

		#region Ref-Return Properties

		/// <summary>
		/// Elasticity-over-velocity lookup tables, keyed by item ID.
		/// </summary>
		/// <remarks>
		/// Accessed by <see cref="CollidableApi"/> via <c>ref</c> return
		/// (see <c>CollidableApi.cs:68</c>). Must remain a ref-return
		/// property so callers can take a reference to the native map.
		/// </remarks>
		public ref NativeParallelHashMap<int, FixedList512Bytes<float>> ElasticityOverVelocityLUTs => ref _ctx.ElasticityOverVelocityLUTs;

		/// <summary>
		/// Friction-over-velocity lookup tables, keyed by item ID.
		/// </summary>
		/// <remarks>
		/// Same ref-return requirement as
		/// <see cref="ElasticityOverVelocityLUTs"/>.
		/// </remarks>
		public ref NativeParallelHashMap<int, FixedList512Bytes<float>> FrictionOverVelocityLUTs => ref _ctx.FrictionOverVelocityLUTs;

		#endregion

		#region API

		public void ScheduleAction(int timeoutMs, Action action) => ScheduleAction((uint)math.max(0, timeoutMs), action); // a negative delay (e.g. a mistyped pulse delay) would wrap to weeks
		public void ScheduleAction(uint timeoutMs, Action action)
		{
			var scheduleAt = CurrentScheduledActionTimeUsec + (ulong)timeoutMs * 1000;
			lock (_ctx.ScheduledActionsLock) {
				PushScheduledAction(new PhysicsEngineContext.ScheduledAction(scheduleAt, action));
				if (!_scheduledActionsQueueWarningIssued && _ctx.ScheduledActions.Count >= ScheduledActionsWarningThreshold) {
					_scheduledActionsQueueWarningIssued = true;
					LogQueueWarning($"[PhysicsEngine] ScheduledActions backlog reached {_ctx.ScheduledActions.Count} items. Callback production may be outpacing drain.");
				}
			}
		}

		/// <summary>
		/// Runs an action on the main thread: right away when called from there, otherwise
		/// with the next drain of scheduled actions.
		/// </summary>
		/// <remarks>
		/// <b>Thread:</b> Any thread. Lets state mutations notify Unity-side listeners.
		/// </remarks>
		internal void RunOnMainThread(Action action)
		{
			if (!_ctx.UseExternalTiming || IsMainThread) {
				action();
				return;
			}
			ScheduleAction(0, action);
		}

		/// <summary>
		/// Copy of a ball's state for handlers of physics events.
		/// </summary>
		/// <remarks>
		/// <b>Thread:</b> Main thread. With external timing, this is the state copied under
		/// <c>PhysicsLock</c> when the current batch of events was drained, so it never blocks.
		/// </remarks>
		internal bool TryGetEventBallState(int ballId, out BallState ballState)
		{
			if (!_ctx.UseExternalTiming || IsSimulationThread) {
				return _ctx.BallStates.Ref.TryGetValue(ballId, out ballState);
			}
			// an earlier handler of the same drain may have destroyed the ball (a trough drain does)
			if (!_ctx.BallComponents.ContainsKey(ballId)) {
				ballState = default;
				return false;
			}
			return _threading.TryGetDrainedBallState(ballId, out ballState);
		}

		private void PushScheduledAction(PhysicsEngineContext.ScheduledAction action)
		{
			var scheduledActions = _ctx.ScheduledActions;
			scheduledActions.Add(action);
			var index = scheduledActions.Count - 1;
			while (index > 0) {
				var parentIndex = (index - 1) / 2;
				if (scheduledActions[parentIndex].ScheduleAt <= scheduledActions[index].ScheduleAt) {
					break;
				}

				(scheduledActions[parentIndex], scheduledActions[index]) = (scheduledActions[index], scheduledActions[parentIndex]);
				index = parentIndex;
			}
		}

		internal delegate void InputAction(ref PhysicsState state);

		internal ref NativeParallelHashMap<int, BallState> Balls => ref _ctx.BallStates.Ref;
		internal ref InsideOfs InsideOfs => ref _ctx.InsideOfs;
		internal NativeQueue<EventData>.ParallelWriter EventQueue => _ctx.EventQueue.Ref.AsParallelWriter();

		/// <summary>
		/// Enqueue a state mutation to be processed on the sim thread
		/// (or main thread in single-threaded mode) inside <c>PhysicsLock</c>.
		/// </summary>
		/// <remarks>
		/// <b>Thread:</b> Any thread. Protected by <c>InputActionsLock</c>.
		/// </remarks>
		internal void Schedule(InputAction action)
		{
			lock (_ctx.InputActionsLock) {
				_ctx.InputActions.Enqueue(action);
				if (!_inputActionsQueueWarningIssued && _ctx.InputActions.Count >= InputActionsQueueWarningThreshold) {
					_inputActionsQueueWarningIssued = true;
					LogQueueWarning($"[PhysicsEngine] InputActions backlog reached {_ctx.InputActions.Count} items. Producers may be outpacing simulation-thread drain.");
				}
			}
		}

		// Use the same FIFO on both clocks. Switching back to Unity must
		// not let a new level overtake a queued simulation-thread command.
		internal void SetSlingActuator(int rubberId, bool energized)
			=> Schedule((ref PhysicsState state) => _ctx.PhysicsCycle.SetSlingActuator(rubberId, energized));

		internal void MutateState(InputAction action)
		{
			if (_ctx.UseExternalTiming) {
				Schedule(action);
				return;
			}

			lock (_ctx.PhysicsLock) {
				// Input System callbacks can outlive the native state during table teardown.
				if (!_ctx.EventQueue.Ref.IsCreated) {
					return;
				}
				var state = _ctx.CreateState();
				action(ref state);
			}
		}

		/// <summary>
		/// Monotonic counter incremented whenever a keyboard nudge is queued.
		/// </summary>
		/// <remarks>
		/// Gamelogic callbacks can consume a key press and call <see cref="Nudge"/>
		/// themselves. The player checks this counter to avoid applying the built-in
		/// default nudge twice for the same key press.
		/// </remarks>
		public int KeyboardNudgeIndex => Volatile.Read(ref _keyboardNudgeIndex);

		/// <summary>
		/// Captures the current nudge settings stored on this component.
		/// </summary>
		public CabinetNudgeSettings GetNudgeSettings() => CabinetNudgeSettings.From(this);

		/// <summary>
		/// Applies the shared nudge settings object to this physics engine.
		/// </summary>
		public void ConfigureNudge(CabinetNudgeSettings settings)
		{
			settings ??= new CabinetNudgeSettings();
			settings.Normalize();
			ConfigureKeyboardNudge((KeyboardNudgeMode)settings.keyboardMode,
				settings.keyboardStrength, settings.keyboardCabinetDamping);
			ConfigureVisualNudge(settings.visualStrength);
			ConfigureNudgeSensors(settings.ToEngineSensorConfigs());
		}

		/// <summary>
		/// Applies the cabinet input settings that are relevant to physics.
		/// </summary>
		/// <remarks>
		/// Native input polling belongs to
		/// <see cref="VisualPinball.Unity.Simulation.SimulationThreadComponent"/>,
		/// so this method intentionally applies only the nested nudge settings.
		/// </remarks>
		public void ConfigureCabinetInput(CabinetInputSettings settings)
		{
			settings ??= new CabinetInputSettings();
			settings.Normalize();
			settings.nudge.ApplyTo(this);
		}

		/// <summary>
		/// Queues a keyboard/manual nudge impulse for the next physics tick.
		/// </summary>
		/// <remarks>
		/// The request is queued instead of applied immediately so main-thread,
		/// gamelogic, and native input callers all mutate nudge state on the physics
		/// owner thread.
		/// </remarks>
		public void Nudge(float angleDeg, float force)
		{
			Interlocked.Increment(ref _keyboardNudgeIndex);
			lock (_ctx.PendingKeyboardNudgesLock) {
				if (_ctx.PendingKeyboardNudges.Count >= PendingNudgeQueueCap) {
					if (!_pendingNudgeQueueWarningIssued) {
						_pendingNudgeQueueWarningIssued = true;
						LogQueueWarning($"[PhysicsEngine] PendingKeyboardNudges backlog reached {_ctx.PendingKeyboardNudges.Count} items, dropping. Is the drain stalled?");
					}
					return;
				}
				_ctx.PendingKeyboardNudges.Enqueue(new KeyboardNudgeCommand(angleDeg, force));
			}
		}

		/// <summary>
		/// Configures keyboard nudge mode and strength, keeping the current cabinet
		/// damping setting.
		/// </summary>
		public void ConfigureKeyboardNudge(KeyboardNudgeMode mode, float strength)
		{
			ConfigureKeyboardNudge(mode, strength, KeyboardCabinetDamping);
		}

		/// <summary>
		/// Configures keyboard nudge response and updates live physics state when
		/// the engine is already running.
		/// </summary>
		public void ConfigureKeyboardNudge(KeyboardNudgeMode mode, float strength, float cabinetDamping)
		{
			KeyboardNudgeMode = mode;
			KeyboardNudgeStrength = math.clamp(strength, 0f, 2f);
			KeyboardCabinetDamping = math.clamp(cabinetDamping,
				CabinetPhysicsState.MinKeyboardDampingRatio,
				CabinetPhysicsState.MaxKeyboardDampingRatio);

			if (_ctx == null || !_ctx.IsInitialized) {
				return;
			}

			var table = GetComponentInParent<TableComponent>();
			var nudgeTime = table != null ? table.NudgeTime : 5f;
			lock (_ctx.PhysicsLock) {
				_ctx.PhysicsEnv.Nudge.Keyboard.Configure(KeyboardNudgeMode, KeyboardNudgeStrength, nudgeTime, KeyboardCabinetDamping);
			}
		}

		/// <summary>
		/// Configures the simulated mechanical plumb-bob tilt switch.
		/// </summary>
		public void ConfigurePlumb(bool simulatedPlumb, float damping, float thresholdAngle)
		{
			SimulatedPlumb = simulatedPlumb;
			PlumbDamping = PlumbState.ClampDamping(damping);
			PlumbThresholdAngle = PlumbState.ClampThresholdAngle(thresholdAngle);

			if (_ctx == null || !_ctx.IsInitialized) {
				return;
			}

			lock (_ctx.PhysicsLock) {
				_ctx.PhysicsEnv.Plumb.Configure(SimulatedPlumb, PlumbDamping, PlumbThresholdAngle);
			}
		}

		/// <summary>
		/// Configures render-only visual nudge strength and ensures the runtime
		/// camera offset component exists in Play Mode.
		/// </summary>
		public void ConfigureVisualNudge(float strength)
		{
			VisualNudgeStrength = math.clamp(strength, 0f, 2f);
			if (!Application.isPlaying) {
				return;
			}
			EnsureVisualNudge();
			_visualNudge?.Configure(this, VisualNudgeStrength);
		}

		/// <summary>
		/// Finds or adds the component that applies visual nudge to game cameras.
		/// </summary>
		private void EnsureVisualNudge()
		{
			if (_visualNudge != null) {
				return;
			}
			_visualNudge = GetComponent<VisualNudgeComponent>();
			if (_visualNudge == null) {
				_visualNudge = gameObject.AddComponent<VisualNudgeComponent>();
			}
		}

		/// <summary>
		/// Replaces the analog nudge sensor configuration.
		/// </summary>
		public void ConfigureNudgeSensors(IReadOnlyList<NudgeSensorConfig> sensors)
		{
			_nudgeSystem?.ConfigureSensors(sensors);
		}

		/// <summary>Replaces sensor state atomically and discards samples from the old mappings.</summary>
		internal void ApplyNudgeSensorConfigurations(NudgeSensorRuntimeConfig[] configs, bool[] enabled)
		{
			lock (_ctx.PhysicsLock) {
				lock (_ctx.PendingNudgeSensorSamplesLock) {
					_ctx.PendingNudgeSensorSamples.Clear();
				}
				ref var nudge = ref _ctx.PhysicsEnv.Nudge;
				nudge.ConfigureSensors(configs.Length);
				for (var i = 0; i < configs.Length; i++) {
					nudge.ConfigureSensor(i, configs[i], enabled[i]);
				}
			}
		}

		// Queued in the same stream as input samples so hotplug cannot race older motion.
		internal void EnqueueNudgeSensorReset(int index, NudgeSensorRuntimeConfig config, bool enabled)
		{
			EnqueueNudgeSensorCommand(new NudgeSensorSampleCommand(index, config, enabled));
		}

		/// <summary>
		/// Queues one mapped analog sensor sample for physics-thread processing.
		/// </summary>
		/// <remarks>
		/// A streaming accelerometer can generate thousands of samples per second,
		/// so the queue is bounded and discards stale motion if the drain stalls.
		/// Fresh samples are more useful than stale motion history after a pause or
		/// debugger break.
		/// </remarks>
		internal void EnqueueNudgeSensorSample(int sensorIndex, NudgeSensorChannel channel, float value, ulong timestampUsec)
		{
			EnqueueNudgeSensorCommand(new NudgeSensorSampleCommand(sensorIndex, channel, value, timestampUsec));
		}

		private void EnqueueNudgeSensorCommand(NudgeSensorSampleCommand command)
		{
			lock (_ctx.PendingNudgeSensorSamplesLock) {
				if (_ctx.PendingNudgeSensorSamples.Count >= PendingSensorSampleQueueCap) {
					// Motion history is stale after a long stall. Preserve the latest
					// connection reset per sensor so overflow cannot leave a lost device active.
					var resets = new NudgeSensorSampleCommand[NudgeState.MaxSensors];
					while (_ctx.PendingNudgeSensorSamples.Count > 0) {
						var pending = _ctx.PendingNudgeSensorSamples.Dequeue();
						if (pending.IsConfiguration) resets[pending.SensorIndex] = pending;
					}
					foreach (var reset in resets) {
						if (reset.IsConfiguration) _ctx.PendingNudgeSensorSamples.Enqueue(reset);
					}
					if (!_pendingSensorSampleQueueWarningIssued) {
						_pendingSensorSampleQueueWarningIssued = true;
						LogQueueWarning($"[PhysicsEngine] PendingNudgeSensorSamples backlog reached {PendingSensorSampleQueueCap} items, discarding stale motion. Is the drain stalled?");
					}
				}
				_ctx.PendingNudgeSensorSamples.Enqueue(command);
			}
		}

		/// <summary>
		/// Subscribes the nudge system to native input axis events.
		/// </summary>
		internal void AttachNativeInputManager(NativeInputManager inputManager)
		{
			_nudgeSystem?.AttachNativeInputManager(inputManager);
			_plungerSensorSystem?.AttachNativeInputManager(inputManager);
		}

		/// <summary>
		/// Unsubscribes the nudge system from a native input manager.
		/// </summary>
		internal void DetachNativeInputManager(NativeInputManager inputManager)
		{
			_nudgeSystem?.DetachNativeInputManager(inputManager);
			_plungerSensorSystem?.DetachNativeInputManager(inputManager);
		}

		#region Plunger Input

		/// <summary>
		/// Whether a keyboard or button pull-back retracts the plunger by itself
		/// after being held fully back for a second, so it can be pulled again.
		/// Cabinet preference; plungers whose <see cref="PlungerApi.DoRetract"/>
		/// was set explicitly keep their own value.
		/// </summary>
		public bool PlungerRetract { get; set; }

		/// <summary>
		/// Replaces the analog plunger sensor configuration.
		/// </summary>
		public void ConfigurePlungerSensors(IReadOnlyList<PlungerSensorConfig> sensors)
		{
			_plungerSensorSystem?.ConfigureSensors(sensors);
		}

		/// <summary>Replaces sensor state atomically and discards samples from the old mappings.</summary>
		internal void ApplyPlungerSensorConfigurations(bool[] positionMapped, bool[] velocityMapped, bool[] enabled, bool[] available)
		{
			if (_ctx == null) {
				return;
			}
			lock (_ctx.PhysicsLock) {
				lock (_ctx.PendingPlungerSensorSamplesLock) {
					_ctx.PendingPlungerSensorSamples.Clear();
				}
				ref var plunger = ref _ctx.PhysicsEnv.Plunger;
				plunger.ConfigureSensors(positionMapped.Length);
				for (var i = 0; i < positionMapped.Length; i++) {
					plunger.ConfigureSensor(i, positionMapped[i], velocityMapped[i], enabled[i] && available[i]);
				}
			}
		}

		/// <summary>
		/// Sets up or clears one slot and the slot count, leaving the other slots and their pending samples alone:
		/// the virtual axis coming and going doesn't disturb the physical plunger. What the slot had pending is
		/// dropped, so it starts from fresh input.
		/// </summary>
		internal void ApplyPlungerSensorSlot(int count, int index, bool positionMapped)
		{
			if (_ctx == null) {
				return;
			}
			lock (_ctx.PhysicsLock) {
				lock (_ctx.PendingPlungerSensorSamplesLock) {
					var pending = _ctx.PendingPlungerSensorSamples;
					for (var n = pending.Count; n > 0; n--) {
						var command = pending.Dequeue();
						if (command.Type != PlungerSensorCommandType.Sample || command.SensorIndex != index) {
							pending.Enqueue(command);
						}
					}
				}
				var plunger = _ctx.PhysicsEnv.Plunger;
				plunger.ConfigureSensors(count);
				if (index < count) {
					plunger.ConfigureSensor(index, positionMapped, false, positionMapped);
				}
				_ctx.PhysicsEnv.Plunger = plunger;
			}
		}

		/// <summary>
		/// Queues one mapped plunger reading for the physics owner.
		/// </summary>
		/// <param name="timestampUsec">Native input timestamp of the reading, in µs.</param>
		internal void EnqueuePlungerSensorSample(int sensorIndex, PlungerSensorChannel channel, float value, long timestampUsec)
		{
			EnqueuePlungerSensorCommand(PlungerSensorCommand.Sample(sensorIndex, channel, value, timestampUsec));
		}

		/// <summary>
		/// Queues a reset of all plunger sensor clocks, e.g. after input was
		/// suspended. Samples queued before it are dropped with it.
		/// </summary>
		internal void EnqueuePlungerClockReset()
		{
			EnqueuePlungerSensorCommand(PlungerSensorCommand.ResetClocks());
		}

		/// <summary>
		/// Queues the (un)availability of one sensor's device.
		/// </summary>
		internal void EnqueuePlungerSensorAvailability(int sensorIndex, bool available)
		{
			EnqueuePlungerSensorCommand(PlungerSensorCommand.SetAvailable(sensorIndex, available));
		}

		private void EnqueuePlungerSensorCommand(PlungerSensorCommand command)
		{
			if (_ctx == null) {
				return;
			}
			lock (_ctx.PendingPlungerSensorSamplesLock) {
				if (_ctx.PendingPlungerSensorSamples.Count >= PendingPlungerSampleQueueCap) {
					// The drain stalled. Old motion is useless, but availability changes must survive.
					var availability = new PlungerSensorCommand?[PlungerInputState.MaxSensors];
					while (_ctx.PendingPlungerSensorSamples.Count > 0) {
						var pending = _ctx.PendingPlungerSensorSamples.Dequeue();
						if (pending.Type == PlungerSensorCommandType.SetAvailable && (uint)pending.SensorIndex < PlungerInputState.MaxSensors) {
							availability[pending.SensorIndex] = pending;
						}
					}
					_ctx.PendingPlungerSensorSamples.Enqueue(PlungerSensorCommand.ResetClocks());
					foreach (var pending in availability) {
						if (pending.HasValue) _ctx.PendingPlungerSensorSamples.Enqueue(pending.Value);
					}
					if (!_pendingPlungerSampleQueueWarningIssued) {
						_pendingPlungerSampleQueueWarningIssued = true;
						LogQueueWarning($"[PhysicsEngine] PendingPlungerSensorSamples backlog reached {PendingPlungerSampleQueueCap} items, discarding stale motion. Is the drain stalled?");
					}
				}
				_ctx.PendingPlungerSensorSamples.Enqueue(command);
			}
		}

		/// <summary>
		/// Overrides the analog plunger with an externally provided state, e.g.
		/// from a plugin or remote control.
		/// </summary>
		/// <param name="enableOverride">False hands the plunger back to the sensors.</param>
		/// <param name="velocity">Velocity in p.u./s (negative towards the ball).</param>
		/// <param name="position">Position in p.u. (0 at rest, 1 fully retracted).</param>
		public void SetExternalPlunger(bool enableOverride, float velocity, float position)
		{
			if (_ctx == null) {
				return;
			}
			lock (_ctx.PhysicsLock) {
				_ctx.PhysicsEnv.Plunger.SetExternalPlunger(enableOverride, velocity, position);
			}
		}

		/// <summary>
		/// Snapshot of the plunger input for UI and diagnostics. Takes the physics lock.
		/// </summary>
		public PlungerInputTelemetry GetPlungerTelemetry()
		{
			if (_ctx == null) {
				return default;
			}
			PlungerInputTelemetry telemetry;
			lock (_ctx.PhysicsLock) {
				telemetry = PlungerInputTelemetry.From(in _ctx.PhysicsEnv.Plunger);
			}
			telemetry.BallContactCount = Volatile.Read(ref _ctx.PlungerBallContactCount);
			telemetry.AutoFireCount = Volatile.Read(ref _ctx.AutoPlungerLaunchCount);
			return telemetry;
		}

		/// <summary>
		/// State of the synthetic Launch Ball press of auto plungers.
		/// </summary>
		/// <param name="count">Number of presses so far. A changed count with <paramref name="held"/> false is a press that already ended.</param>
		/// <param name="held">True while a press is being held.</param>
		internal void GetAutoPlungerLaunchState(out int count, out bool held)
		{
			if (_ctx == null) {
				count = 0;
				held = false;
				return;
			}
			count = Volatile.Read(ref _ctx.AutoPlungerLaunchCount);
			held = Volatile.Read(ref _ctx.AutoPlungerLaunchHeld) != 0;
		}

		#endregion

		/// <summary>
		/// VP-script-compatible nudge status readout.
		/// </summary>
		/// <remarks>
		/// Returns the largest signed cabinet acceleration since the last read and
		/// then clears the accumulator, matching VP's polling-oriented script API.
		/// </remarks>
		public void NudgeSensorStatus(out float x, out float y)
		{
			using (SimulationTrace.Lock(_ctx.PhysicsLock, SimulationTrace.LockSite.NudgeStatus)) {
				var acceleration = _ctx.PhysicsEnv.Nudge.ReadAndResetMaxCabinetAcceleration();
				x = acceleration.x;
				y = acceleration.y;
			}
		}

		/// <summary>
		/// VP-script-compatible plumb tilt readout.
		/// </summary>
		public void NudgeTiltStatus(out float plumbX, out float plumbY, out float tiltPercent)
		{
			using (SimulationTrace.Lock(_ctx.PhysicsLock, SimulationTrace.LockSite.TiltStatus)) {
				var status = _ctx.PhysicsEnv.Plumb.ReadAndResetTiltStatus();
				plumbX = status.x;
				plumbY = status.y;
				tiltPercent = status.z;
			}
		}

		/// <summary>
		/// Returns a read-only nudge/plumb telemetry snapshot for UI and editor
		/// diagnostics.
		/// </summary>
		public NudgeTelemetry GetNudgeTelemetry()
		{
			if (_ctx == null || !_ctx.IsInitialized) {
				return default;
			}

			using (SimulationTrace.Lock(_ctx.PhysicsLock, SimulationTrace.LockSite.NudgeTelemetry)) {
				ref var nudge = ref _ctx.PhysicsEnv.Nudge;
				ref var plumb = ref _ctx.PhysicsEnv.Plumb;
				var threshold = plumb.TiltThresholdRad;
				var tiltPercent = 0f;
				if (threshold > 0f && plumb.PoleLength > 0f) {
					var psi = math.atan2(math.sqrt(plumb.Position.x * plumb.Position.x + plumb.Position.y * plumb.Position.y), -plumb.Position.z);
					tiltPercent = 100f * psi / threshold;
				}
				return new NudgeTelemetry(
					nudge.CabinetAcceleration,
					nudge.CabinetOffset,
					nudge.ActiveSourceIndex,
					plumb.Position,
					tiltPercent,
					plumb.TiltIndex,
					plumb.TiltHigh
				);
			}
		}

		/// <summary>
		/// Applies the latest physics-produced cabinet offset to visual nudge.
		/// </summary>
		internal void ApplyVisualNudge(float2 cabinetOffset)
		{
			if (_visualNudge == null) {
				return;
			}
			_visualNudge.SetCabinetOffset(cabinetOffset);
		}

		/// <summary>
		/// Moves queued plumb-bob tilt switch edges into the caller's list.
		/// </summary>
		internal void DrainPlumbTiltEvents(List<bool> destination)
		{
			lock (_ctx.PhysicsLock) {
				ref var plumb = ref _ctx.PhysicsEnv.Plumb;
				for (var i = 0; i < plumb.PendingTiltStates.Length; i++) {
					destination.Add(plumb.PendingTiltStates[i] != 0);
				}
				plumb.ClearPendingTiltEvents();
			}
		}

		internal void MarkCurrentThreadAsSimulationThread()
		{
			Interlocked.Exchange(ref _simulationThreadManagedThreadId, Thread.CurrentThread.ManagedThreadId);
		}

		private bool IsMainThread => _mainThreadManagedThreadId == Thread.CurrentThread.ManagedThreadId;
		private bool IsSimulationThread => Volatile.Read(ref _simulationThreadManagedThreadId) == Thread.CurrentThread.ManagedThreadId;
		private ulong CurrentScheduledActionTimeUsec
		{
			get {
				if (!_ctx.UseExternalTiming || IsSimulationThread) {
					return _ctx.PhysicsEnv.CurPhysicsFrameTime;
				}

				var publishedUsec = Interlocked.Read(ref _ctx.PublishedPhysicsFrameTimeUsec);
				return publishedUsec > 0 ? (ulong)publishedUsec : CurrentSimulationClockUsec;
			}
		}

		private void GuardLiveStateAccess(string accessorName)
		{
			// before Start() completes, the simulation thread doesn't touch state yet (collider setup writes it from the main thread)
			if (!_ctx.UseExternalTiming || !_ctx.IsInitialized || IsSimulationThread) {
				return;
			}

			if (!IsMainThread) {
				throw new InvalidOperationException($"Live physics state '{accessorName}' accessed from unsupported thread {Thread.CurrentThread.ManagedThreadId}. In external-timing mode, live state is owned by the simulation thread.");
			}

			if (_unsafeLiveStateAccessWarnings.Add(accessorName)) {
				LogQueueWarning($"[PhysicsEngine] Live physics state '{accessorName}' was accessed from the Unity main thread while external timing is enabled. Prefer snapshot data or schedule work onto the simulation thread.");
			}
		}

		[System.Diagnostics.Conditional("UNITY_EDITOR")]
		[System.Diagnostics.Conditional("DEVELOPMENT_BUILD")]
		private static void LogQueueWarning(string message)
		{
			Logger.Warn(message);
		}

		// State accessors
		// These return refs into native hash maps. In single-threaded
		// mode they are safe. In threaded mode, callers on the sim
		// thread (e.g. FlipperApi coil callbacks) access them inside
		// PhysicsLock. Main-thread callers should only read through
		// the triple-buffered snapshot; direct access is a pre-existing
		// thread-safety concern (see AGENTS.md audit notes).

		internal bool BallExists(int ballId)
		{
			GuardLiveStateAccess(nameof(BallExists));
			return _ctx.BallStates.Ref.ContainsKey(ballId);
		}
		internal ref BallState BallState(int ballId)
		{
			GuardLiveStateAccess(nameof(BallState));
			return ref _ctx.BallStates.Ref.GetValueByRef(ballId);
		}
		internal ref BumperState BumperState(int itemId)
		{
			GuardLiveStateAccess(nameof(BumperState));
			return ref _ctx.BumperStates.Ref.GetValueByRef(itemId);
		}
		internal ref FlipperState FlipperState(int itemId)
		{
			GuardLiveStateAccess(nameof(FlipperState));
			return ref _ctx.FlipperStates.Ref.GetValueByRef(itemId);
		}
		internal ref GateState GateState(int itemId)
		{
			GuardLiveStateAccess(nameof(GateState));
			return ref _ctx.GateStates.Ref.GetValueByRef(itemId);
		}
		internal ref DropTargetState DropTargetState(int itemId)
		{
			GuardLiveStateAccess(nameof(DropTargetState));
			return ref _ctx.DropTargetStates.Ref.GetValueByRef(itemId);
		}
		internal ref HitTargetState HitTargetState(int itemId)
		{
			GuardLiveStateAccess(nameof(HitTargetState));
			return ref _ctx.HitTargetStates.Ref.GetValueByRef(itemId);
		}
		internal ref KickerState KickerState(int itemId)
		{
			GuardLiveStateAccess(nameof(KickerState));
			return ref _ctx.KickerStates.Ref.GetValueByRef(itemId);
		}
		internal ref MagnetState MagnetState(int itemId)
		{
			GuardLiveStateAccess(nameof(MagnetState));
			return ref _ctx.MagnetStates.Ref.GetValueByRef(itemId);
		}
		internal ref TurntableState TurntableState(int itemId)
		{
			GuardLiveStateAccess(nameof(TurntableState));
			return ref _ctx.TurntableStates.Ref.GetValueByRef(itemId);
		}
		internal ref PlungerState PlungerState(int itemId)
		{
			GuardLiveStateAccess(nameof(PlungerState));
			return ref _ctx.PlungerStates.Ref.GetValueByRef(itemId);
		}
		internal ref SpinnerState SpinnerState(int itemId)
		{
			GuardLiveStateAccess(nameof(SpinnerState));
			return ref _ctx.SpinnerStates.Ref.GetValueByRef(itemId);
		}
		internal ref SpringHingeState SpringHingeState(int itemId)
		{
			GuardLiveStateAccess(nameof(SpringHingeState));
			return ref _ctx.SpringHingeStates.Ref.GetValueByRef(itemId);
		}
		internal ref SurfaceState SurfaceState(int itemId)
		{
			GuardLiveStateAccess(nameof(SurfaceState));
			return ref _ctx.SurfaceStates.Ref.GetValueByRef(itemId);
		}
		internal ref TriggerState TriggerState(int itemId)
		{
			GuardLiveStateAccess(nameof(TriggerState));
			return ref _ctx.TriggerStates.Ref.GetValueByRef(itemId);
		}
		internal void SetBallInsideOf(int ballId, int itemId)
		{
			GuardLiveStateAccess(nameof(SetBallInsideOf));
			_ctx.InsideOfs.SetInsideOf(itemId, ballId);
		}
		internal bool HasBallsInsideOf(int itemId)
		{
			GuardLiveStateAccess(nameof(HasBallsInsideOf));
			return _ctx.InsideOfs.GetInsideCount(itemId) > 0;
		}
		internal FixedList64Bytes<int> GetBallsInsideOf(int itemId)
		{
			GuardLiveStateAccess(nameof(GetBallsInsideOf));
			return _ctx.InsideOfs.GetIdsOfBallsInsideItem(itemId);
		}

		internal uint TimeMsec => _ctx.PhysicsEnv.TimeMsec;
		internal Random Random => _ctx.PhysicsEnv.Random;
		internal void Register<T>(T item) where T : MonoBehaviour
		{
			var go = item.gameObject;
			var itemId = UnityObjectId.Get(go);

			// states
			switch (item) {
				case BallComponent c:
					if (!_ctx.BallStates.Ref.ContainsKey(itemId)) {
						_ctx.BallStates.Ref[itemId] = c.CreateState();
					}
					_ctx.BallComponents.TryAdd(itemId, c);
					if (_ctx.Rolling.IsCreated && !_ctx.Rolling.Balls.ContainsKey(itemId)) {
						var generation = ++_ctx.BallGeneration;
						_ctx.RollingGenerations[itemId] = generation;
						_ctx.Rolling.RegisterBall(itemId, generation);
					}
					break;
				case BumperComponent c: _ctx.BumperStates.Ref[itemId] = c.CreateState(); break;
				case FlipperComponent c:
					_ctx.FlipperStates.Ref[itemId] = c.CreateState();
					break;
				case GateComponent c: _ctx.GateStates.Ref[itemId] = c.CreateState(); break;
				case DropTargetComponent c: _ctx.DropTargetStates.Ref[itemId] = c.CreateState(); break;
				case HitTargetComponent c: _ctx.HitTargetStates.Ref[itemId] = c.CreateState(); break;
				case KickerComponent c: _ctx.KickerStates.Ref[itemId] = c.CreateState(); break;
				case MagnetComponent c: _ctx.MagnetStates.Ref[itemId] = c.CreateState(); break;
				case PlungerComponent c:
					_ctx.PlungerStates.Ref[itemId] = c.CreateState();
					break;
				case SpinnerComponent c: _ctx.SpinnerStates.Ref[itemId] = c.CreateState(); break;
				case SpringHingeComponent c: _ctx.SpringHingeStates.Ref[itemId] = c.CreateState(); break;
				case SurfaceComponent c: _ctx.SurfaceStates.Ref[itemId] = c.CreateState(); break;
				case TurntableComponent c:
					var discState = c.CreateState();
					if (UseUnifiedPhysics && _ctx.IsInitialized) BindDiscSurface(c, ref discState);
					_ctx.TurntableStates.Ref[itemId] = discState;
					break;
				case TriggerComponent c: _ctx.TriggerStates.Ref[itemId] = c.CreateState(); break;
			}

			// animations
			if (item is IAnimationValueEmitter<float> floatAnimatedComponent) {
				_ctx.FloatAnimatedComponents.TryAdd(itemId, floatAnimatedComponent);
			}
			if (item is IAnimationValueEmitter<float2> float2AnimatedComponent) {
				_ctx.Float2AnimatedComponents.TryAdd(itemId, float2AnimatedComponent);
			}
		}

		internal BallComponent UnregisterBall(int ballId)
		{
			if (_ctx.UseExternalTiming) {
				throw new InvalidOperationException("Use UnregisterRuntimeBall() when external timing is enabled.");
			}

			var b = _ctx.BallComponents[ballId];
			_ctx.BallComponents.Remove(ballId);
			_ctx.RollingGenerations.Remove(ballId);
			if (_ctx.RollingRenderer) _ctx.RollingRenderer.ForgetBall(ballId);
			lock (_ctx.PhysicsLock) { if (_ctx.Rolling.IsCreated) _ctx.Rolling.Balls.Remove(ballId); }
			_ctx.BallStates.Ref.Remove(ballId);
			ReleaseDestroyedBallFromKickers(ballId, _ctx.KickerStates.Ref);
			ReleaseDestroyedBallFromMagnets(ballId);
			_ctx.InsideOfs.SetOutsideOfAll(ballId);
			return b;
		}

		/// <summary>
		/// Clears the active capture reference of every kicker that still points at
		/// a ball being removed. A stale reference makes the kicker reject all later
		/// captures because <c>HasBall</c> only checks for a non-zero ID.
		/// </summary>
		internal static void ReleaseDestroyedBallFromKickers(int ballId,
			NativeParallelHashMap<int, KickerState> kickerStates)
		{
			if (!kickerStates.IsCreated) {
				return;
			}

			using var enumerator = kickerStates.GetEnumerator();
			while (enumerator.MoveNext()) {
				ref var kicker = ref enumerator.Current.Value;
				if (kicker.Cup.Carried == ballId) kicker.Cup.Carried = 0;
				if (kicker.Collision.BallId == ballId) {
					kicker.Collision.BallId = 0;
				}
			}
		}

		/// <summary>
		/// Clears a destroyed ball from all magnet grab states and emits the release
		/// events. Magnet grab bitfields are keyed by InsideOfs bit indices, which get
		/// recycled once <see cref="InsideOfs.SetOutsideOfAll"/> frees them — so this
		/// must run before the ball is removed from <see cref="InsideOfs"/>.
		/// </summary>
		private void ReleaseDestroyedBallFromMagnets(int ballId)
		{
			if (!_ctx.InsideOfs.TryGetBitIndex(ballId, out var bitIndex)) {
				return;
			}
			using (var enumerator = _ctx.MagnetStates.Ref.GetEnumerator()) {
				while (enumerator.MoveNext()) {
					ref var magnet = ref enumerator.Current.Value;
					if (magnet.GrabbedBalls.IsSet(bitIndex)) {
						magnet.GrabbedBalls.SetBits(bitIndex, false);
						_ctx.EventQueue.Ref.Enqueue(new EventData(Engine.Game.EventId.MagnetEventsBallReleased, enumerator.Current.Key, ballId, true));
					}
					if (magnet.AttachedBallId == ballId) {
						magnet.AttachedBallId = 0;
						magnet.SaturationTicks = 0;
					}
					magnet.ReleasedBalls.SetBits(bitIndex, false);
				}
			}
		}

		internal void RegisterRuntimeBall(BallComponent ball)
		{
			var ballId = UnityObjectId.Get(ball.gameObject);
			var ballState = ball.CreateState();
			lock (_ctx.PhysicsLock) {
				if (_ctx.Rolling.IsCreated) {
					var generation = ++_ctx.BallGeneration;
					_ctx.RollingGenerations[ballId] = generation;
					_ctx.Rolling.RegisterBall(ballId, generation);
				}
			}
			if (_ctx.BallComponents.TryGetValue(ballId, out var existing) && existing != ball) {
				// ids are folded from Unity's entity ids; a clash would make two balls share one
				// physics state, which shows up as a ball that is rendered somewhere else than
				// where it is simulated
				var other = existing ? existing.name : "a destroyed ball";
				Logger.Error("Ball id {BallId} of {Ball} is already used by {Other}. The new ball shares that ball's physics state.", ballId, ball.name, other);
			}
			_ctx.BallComponents[ballId] = ball;

			if (_ctx.UseExternalTiming) {
				using (SimulationTrace.Lock(_ctx.PhysicsLock, SimulationTrace.LockSite.RegisterBall)) {
					ref var ballStates = ref _ctx.BallStates.Ref;
					if (!ballStates.ContainsKey(ballId)) {
						ballStates[ballId] = ballState;
					}
				}
				return;
			}

			if (!_ctx.BallStates.Ref.ContainsKey(ballId)) {
				_ctx.BallStates.Ref[ballId] = ballState;
			}
		}

		internal BallComponent UnregisterRuntimeBall(int ballId)
		{
			var ball = _ctx.BallComponents[ballId];
			_ctx.BallComponents.Remove(ballId);
			_ctx.RollingGenerations.Remove(ballId);
			if (_ctx.RollingRenderer) _ctx.RollingRenderer.ForgetBall(ballId);
			lock (_ctx.PhysicsLock) { if (_ctx.Rolling.IsCreated) _ctx.Rolling.Balls.Remove(ballId); }

			if (_ctx.UseExternalTiming) {
				using (SimulationTrace.Lock(_ctx.PhysicsLock, SimulationTrace.LockSite.UnregisterBall)) {
					if (_ctx.BallStates.Ref.IsCreated) {
						_ctx.BallStates.Ref.Remove(ballId);
					}
					ReleaseDestroyedBallFromKickers(ballId, _ctx.KickerStates.Ref);
					ReleaseDestroyedBallFromMagnets(ballId);
					_ctx.InsideOfs.SetOutsideOfAll(ballId);
				}
				return ball;
			}

			_ctx.BallStates.Ref.Remove(ballId);
			ReleaseDestroyedBallFromKickers(ballId, _ctx.KickerStates.Ref);
			ReleaseDestroyedBallFromMagnets(ballId);
			_ctx.InsideOfs.SetOutsideOfAll(ballId);

			return ball;
		}

		internal bool IsColliderEnabled(int itemId) => !_ctx.DisabledCollisionItems.Ref.Contains(itemId);

		internal void EnableCollider(int itemId)
		{
			MutateState((ref PhysicsState state) => state.EnableColliders(itemId));
		}
		internal void DisableCollider(int itemId)
		{
			MutateState((ref PhysicsState state) => state.DisableColliders(itemId));
		}

		public BallComponent GetBall(int itemId) => _ctx.BallComponents[itemId];

		public bool TryGetBall(int itemId, out BallComponent ballComponent)
			=> _ctx.BallComponents.TryGetValue(itemId, out ballComponent);

		/// <summary>
		/// Visitor for <see cref="VisitBallStates"/>. Invoked once per live ball on the
		/// simulation thread; <paramref name="index"/> runs from 0 to <paramref name="count"/> - 1.
		/// </summary>
		public delegate void BallStateVisitor(in BallState ball, int index, int count, ulong physicsTimeUsec);

		/// <summary>
		/// Schedules a read-only visit of every live ball state. Diagnostics only.
		/// </summary>
		/// <remarks>
		/// <b>Thread:</b> The visitor runs on the simulation thread inside <c>PhysicsLock</c>
		/// (inline on the main thread in single-threaded mode). It must not touch Unity APIs
		/// and should only copy what it needs. Balls are visited in hash-map order.
		/// </remarks>
		/// <summary>
		/// Simulation-tick cost diagnostics in microseconds. Resets the execute maximum on read.
		/// </summary>
		public void GetSimulationTimingDiagnostics(out long octreeRebuildLastUsec, out long octreeRebuildCount,
			out long physicsExecuteLastUsec, out long physicsExecuteMaxUsec, out long physicsBusyTotalUsec)
		{
			octreeRebuildLastUsec = Interlocked.Read(ref _ctx.LastKinematicOctreeRebuildUsec);
			octreeRebuildCount = Interlocked.Read(ref _ctx.KinematicOctreeRebuildCount);
			physicsExecuteLastUsec = Interlocked.Read(ref _ctx.LastPhysicsExecuteUsec);
			physicsExecuteMaxUsec = Interlocked.Exchange(ref _ctx.MaxPhysicsExecuteUsec, 0);
			physicsBusyTotalUsec = Interlocked.Read(ref _ctx.PhysicsBusyTotalUsec);
		}

		/// <summary>
		/// The physics' busy time in microseconds and the number of updates it was spent on, both since the
		/// start. <b>Thread:</b> Any.
		/// </summary>
		public void GetPhysicsBusy(out long busyTotalUsec, out long updates)
		{
			busyTotalUsec = Interlocked.Read(ref _ctx.PhysicsBusyTotalUsec);
			updates = Interlocked.Read(ref _ctx.PhysicsBusyCount);
		}

		/// <summary>
		/// Unregisters the ball like <see cref="UnregisterRuntimeBall"/>, unless it's inside an item that tracks
		/// what's in it, such as a trigger or a kicker, whose switch would stay closed. The check and the
		/// removal hold the physics lock together, so the ball can't enter an item in between.
		/// </summary>
		internal bool TryUnregisterRuntimeBallOutsideItems(int ballId, out BallComponent ball)
		{
			// the lock is reentrant: UnregisterRuntimeBall takes it again
			lock (_ctx.PhysicsLock) {
				if (_ctx.InsideOfs.IsInsideOfAny(ballId)) {
					ball = null;
					return false;
				}
				ball = UnregisterRuntimeBall(ballId);
				return true;
			}
		}

		public void VisitBallStates(BallStateVisitor visitor)
		{
			if (visitor == null) {
				return;
			}
			MutateState((ref PhysicsState state) => {
				var count = state.Balls.Count();
				var index = 0;
				using var enumerator = state.Balls.GetEnumerator();
				while (enumerator.MoveNext()) {
					visitor(in enumerator.Current.Value, index++, count, state.Env.CurPhysicsFrameTime);
				}
			});
		}

		/// <summary>
		/// Gets the currently captured ball while holding the physics lock in
		/// external-timing mode. Invalid stale references are repaired in place.
		/// </summary>
		internal bool TryGetKickerBallId(int itemId, out int ballId)
		{
			if (_ctx.UseExternalTiming) {
				using (SimulationTrace.Lock(_ctx.PhysicsLock, SimulationTrace.LockSite.KickerBallId)) {
					return TryGetKickerBallIdUnsafe(itemId, out ballId);
				}
			}

			return TryGetKickerBallIdUnsafe(itemId, out ballId);
		}

		private bool TryGetKickerBallIdUnsafe(int itemId, out int ballId)
		{
			ballId = 0;
			if (!_ctx.KickerStates.Ref.IsCreated ||
			    !_ctx.KickerStates.Ref.TryGetValue(itemId, out var kickerState)) {
				return false;
			}

			ballId = kickerState.Collision.BallId;
			if (ballId == 0) {
				return false;
			}

			if (_ctx.BallStates.Ref.IsCreated && _ctx.BallStates.Ref.ContainsKey(ballId)) {
				return true;
			}

			ref var liveKickerState = ref _ctx.KickerStates.Ref.GetValueByRef(itemId);
			liveKickerState.Collision.BallId = 0;
			ballId = 0;
			return false;
		}

		/// <summary>
		/// Returns the current velocity of a kinematic item, derived from its
		/// transform updates. Values are in VPX playfield space and per second
		/// (converted from the engine's internal per-10ms time base): linear
		/// velocity of the transform origin in units per second, angular
		/// velocity in radians per second, and the pivot the angular velocity
		/// refers to.
		/// </summary>
		/// <remarks>
		/// Intended for debugging and visualization (e.g. editor gizmos).
		/// Returns <c>false</c> if the item hasn't moved since the game started.<br/>
		/// <b>Thread:</b> Main thread. Acquires <c>PhysicsLock</c> non-blockingly;
		/// if the simulation thread is mid-tick, this returns <c>false</c> rather
		/// than stalling the caller (gizmo callbacks run every editor repaint for
		/// every kinematic item, so blocking here stalls the whole frame).
		/// </remarks>
		public bool TryGetKinematicVelocity(int itemId, out float3 linearVelocity, out float3 angularVelocity, out float3 pivot)
		{
			// engine time unit (DefaultStepTime, 10 ms) to seconds
			const float perSecond = (float)(1e6 / PhysicsConstants.DefaultStepTime);
			if (_ctx != null && _ctx.IsInitialized && Monitor.TryEnter(_ctx.PhysicsLock)) {
				try {
					if (_ctx.KinematicVelocities.Ref.IsCreated && _ctx.KinematicVelocities.Ref.TryGetValue(itemId, out var velocity)) {
						linearVelocity = velocity.LinearVelocity * perSecond;
						angularVelocity = velocity.AngularVelocity * perSecond;
						pivot = velocity.Pivot;
						return true;
					}
				} finally {
					Monitor.Exit(_ctx.PhysicsLock);
				}
			}
			linearVelocity = float3.zero;
			angularVelocity = float3.zero;
			pivot = float3.zero;
			return false;
		}

		#endregion

		#region Forwarding - Simulation Thread

		/// <summary>
		/// Execute a single physics tick with external timing.
		/// Forwarded to <see cref="PhysicsEngineThreading.ExecuteTick"/>.
		/// </summary>
		/// <remarks>
		/// <b>Thread:</b> Simulation thread (called by
		/// <see cref="SimulationThread"/>).
		/// </remarks>
		public void ExecuteTick(ulong timeUsec) => _threading.ExecuteTick(timeUsec);

		/// <summary>
		/// Copy current animation values into a snapshot buffer.
		/// Forwarded to <see cref="PhysicsEngineThreading.SnapshotAnimations"/>.
		/// </summary>
		/// <remarks>
		/// <b>Thread:</b> Simulation thread.
		/// </remarks>
		internal void SnapshotAnimations(ref SimulationState.Snapshot snapshot) => _threading.SnapshotAnimations(ref snapshot);

		internal bool TrySnapshotAnimations(ref SimulationState.Snapshot snapshot)
		{
			if (!_ctx.UseExternalTiming || !_ctx.IsInitialized) {
				return false;
			}

			var lockStartTicks = Stopwatch.GetTimestamp();
			lock (_ctx.PhysicsLock) {
				if (SimulationTrace.IsRecording) {
					SimulationTrace.Tick.SnapshotLockUsec = SimulationTrace.ElapsedUsec(lockStartTicks, Stopwatch.GetTimestamp());
				}
				if (!_ctx.IsInitialized) {
					return false;
				}

				_threading.SnapshotAnimations(ref snapshot);
				return true;
			}
		}

		internal void FillDiagnostics(ref SimulationState.Snapshot snapshot)
		{
			snapshot.KinematicScanUsec = Interlocked.Read(ref _ctx.LastKinematicScanUsec);
			snapshot.EventDrainUsec = Interlocked.Read(ref _ctx.LastEventDrainUsec);

			lock (_ctx.InputActionsLock) {
				snapshot.PendingInputActionCount = _ctx.InputActions.Count;
			}

			lock (_ctx.ScheduledActionsLock) {
				snapshot.PendingScheduledActionCount = _ctx.ScheduledActions.Count;
			}
		}

		#endregion

		#region Event Functions

		private void Awake()
		{
			_mainThreadManagedThreadId = Thread.CurrentThread.ManagedThreadId;
			_player = GetComponentInParent<Player>();
			_nudgeSystem = new NudgeSystem(this);
			ConfigureVisualNudge(VisualNudgeStrength);
			if (TiltBobComponent.FindFor(this) == null) {
				SimulatedPlumb = false;
			}
			_ctx.InsideOfs = new InsideOfs(Allocator.Persistent);
			var table = GetComponentInParent<TableComponent>();
			_ctx.PhysicsEnv = new PhysicsEnv(NowUsec, GetComponentInChildren<PlayfieldComponent>(), GravityStrength,
				KeyboardNudgeMode, KeyboardNudgeStrength, table != null ? table.NudgeTime : 5f,
				SimulatedPlumb, PlumbDamping, PlumbThresholdAngle, KeyboardCabinetDamping);
			Interlocked.Exchange(ref _ctx.PublishedPhysicsFrameTimeUsec, (long)_ctx.PhysicsEnv.CurPhysicsFrameTime);
			// After the environment exists, it receives the sensor layout.
			_plungerSensorSystem = new PlungerSensorSystem(this);
			_ctx.ElasticityOverVelocityLUTs = new NativeParallelHashMap<int, FixedList512Bytes<float>>(0, Allocator.Persistent);
			_ctx.FrictionOverVelocityLUTs = new NativeParallelHashMap<int, FixedList512Bytes<float>>(0, Allocator.Persistent);

			var rolling = GetComponent<RollingSoundComponent>();
			if (rolling) rolling.Prepare(_ctx);
		}

		private static void BindDiscSurface(TurntableComponent disc, ref TurntableState tableState)
		{
			var setting = disc.GetComponent<RollingSoundSurfaceComponent>();
			tableState.OverridesRollingSurface = setting && setting.enabled && setting.Mode != RollingSurfaceMode.Inherit;
			tableState.RollingSurfaceId = RollingSoundComponent.SurfaceId(disc, null);
		}

		private void Start()
		{
			var sw = Stopwatch.StartNew();
			var playfield = GetComponentInChildren<PlayfieldComponent>();

			// Turntable Awake may have run before the rolling controller was prepared.
			if (UseUnifiedPhysics && !_ctx.TurntableStates.Ref.IsEmpty) {
				foreach (var disc in GetComponentsInChildren<TurntableComponent>()) {
					if (!_ctx.TurntableStates.Ref.TryGetEntryIndex(disc.ItemId, out var entry)) continue;
					BindDiscSurface(disc, ref _ctx.TurntableStates.Ref.GetValueByEntryIndex(entry));
				}
			}

			// Collect collidables and kinematics in Start() after every item's Awake() has run,
			// so components created dynamically during Awake() (such as flipper correction triggers)
			// are always included regardless of Awake() execution order.
			var kinematicTransformComponents = GetComponentsInChildren<IKinematicTransformComponent>();
			_colliderComponents = kinematicTransformComponents.OfType<ICollidableComponent>().ToArray();
			_kinematicTransformComponents = kinematicTransformComponents.Where(c => c.IsKinematic).ToArray();

			// register frame pacing stats
			InputLatencyTracker.Reset();
			var stats = FindAnyObjectByType<FramePacingGraph>();
			if (stats) {
				long lastBusyTotalUsec = Interlocked.Read(ref _ctx.PhysicsBusyTotalUsec);
				stats.RegisterCustomMetric("Physics", Color.magenta, () => {
					var totalBusyUsec = Interlocked.Read(ref _ctx.PhysicsBusyTotalUsec);
					var deltaBusyUsec = totalBusyUsec - lastBusyTotalUsec;
					if (deltaBusyUsec < 0) {
						deltaBusyUsec = 0;
					}
					lastBusyTotalUsec = totalBusyUsec;
					return deltaBusyUsec / 1000f;
				});
				stats.RegisterCustomMetric("In Lat (ms)", new Color(0.65f, 1f, 0.3f, 0.9f), InputLatencyTracker.SampleFlipperLatencyMs);
			}

			// create static octree
			if (Logger.IsDebugEnabled) {
				Logger.Debug("Found {Items} collidable items ({Kinematic} kinematic) and {KinematicTransforms} kinematic transforms.",
					_colliderComponents.Length, _colliderComponents.Count(c => c.IsKinematic), _kinematicTransformComponents.Length);
			}
			var colliders = new ColliderReference(ref _ctx.NonTransformableColliderTransforms.Ref, Allocator.Temp);
			if (UseUnifiedPhysics) {
				colliders.Bands = new NativeParallelHashMap<int, UnifiedBandGeometry>(32, Allocator.Temp);
				colliders.Wires = new NativeParallelHashMap<int, UnifiedWire>(8, Allocator.Temp);
				colliders.BandSegments = new NativeList<UnifiedBandSegment>(64, Allocator.Temp);
			}
			var kinematicColliders = new ColliderReference(ref _ctx.NonTransformableColliderTransforms.Ref, Allocator.Temp, true);
			foreach (var colliderItem in _colliderComponents) {
				if (!colliderItem.IsCollidable) {
					_ctx.DisabledCollisionItems.Ref.Add(colliderItem.ItemId);
				}

				var translateWithinPlayfieldMatrix = colliderItem.GetLocalToPlayfieldMatrixInVpx(playfield.transform.worldToLocalMatrix);
				// todo check if we cannot only add those that are actually non-transformable
				_ctx.NonTransformableColliderTransforms.Ref[colliderItem.ItemId] = translateWithinPlayfieldMatrix;

				if (colliderItem.IsKinematic) {
					colliderItem.GetColliders(_player, this, ref kinematicColliders, translateWithinPlayfieldMatrix, 0);
				} else {
					colliderItem.GetColliders(_player, this, ref colliders, translateWithinPlayfieldMatrix, 0);
				}
			}

			// allocate colliders
			_ctx.Colliders = new NativeColliders(ref colliders, Allocator.Persistent);
			_ctx.KinematicColliders = new NativeColliders(ref kinematicColliders, Allocator.Persistent);

			// get kinematic collider matrices
			_worldToPlayfield = playfield.transform.worldToLocalMatrix;
			foreach (var item in _kinematicTransformComponents) {
				var matrix = item.GetLocalToPlayfieldMatrixInVpx(_worldToPlayfield);
				_ctx.KinematicTransforms.Ref[item.ItemId] = matrix;
				_ctx.MainThreadKinematicCache[item.ItemId] = matrix;
			}
#if UNITY_EDITOR
			_ctx.ColliderLookups = colliders.CreateLookup(Allocator.Persistent);
#endif
			_ctx.KinematicColliderLookups = kinematicColliders.CreateLookup(Allocator.Persistent);

			// create identity kinematic colliders
			kinematicColliders.TransformToIdentity(ref _ctx.KinematicTransforms.Ref);
			_ctx.KinematicCollidersAtIdentity = new NativeColliders(ref kinematicColliders, Allocator.Persistent);

			// create octree
			var elapsedMs = sw.Elapsed.TotalMilliseconds;
			_ctx.PlayfieldBounds = playfield.Bounds;
			_ctx.Octree = PhysicsStaticBroadPhase.CreateOctree(_ctx.PlayfieldBounds, Allocator.Persistent,
				OctreeObjectsPerNode, OctreeMaxDepth, initialCapacity: _ctx.Colliders.Length);

			sw.Restart();
			// Own both octrees and the cycle before any authored data or
			// baked field can fail validation. OnDestroy releases all three.
			_ctx.KinematicOctree = PhysicsStaticBroadPhase.CreateOctree(_ctx.PlayfieldBounds, Allocator.Persistent,
				KinematicOctreeObjectsPerNode, KinematicOctreeMaxDepth, initialCapacity: _ctx.KinematicColliders.Length);
			_ctx.PhysicsCycle = new PhysicsCycle(Allocator.Persistent, UseUnifiedPhysics);
			_ctx.SimulationNativeResourcesCreated = true;
			if (UseUnifiedPhysics) {
				_ctx.PhysicsCycle.SetUnifiedDrives(UnifiedDrives);
				_ctx.PhysicsCycle.BuildZones(ref _ctx.Colliders, ref _ctx.KickerStates.Ref);
				_ctx.PhysicsCycle.BuildMagnets(ref _ctx.MagnetStates.Ref);
				_ctx.PhysicsCycle.PopulateUnified(ref _ctx.Colliders, ref _ctx.Octree, ref _ctx.DropTargetStates.Ref, ref _ctx.HitTargetStates.Ref);
			} else {
				unsafe {
					fixed (NativeColliders* c = &_ctx.Colliders)
					fixed (NativeOctree<int>* o = &_ctx.Octree) {
						PhysicsPopulate.PopulateUnsafe((IntPtr)c, (IntPtr)o);
					}
				}
			}
			Logger.Info("Physics initialised: {Items} collidable items, {Colliders} colliders (built in {CollidersMs:0.0} ms, octree in {OctreeMs:0.0} ms).",
				_colliderComponents.Length, _ctx.Colliders.Length, elapsedMs, sw.Elapsed.TotalMilliseconds);

			if (colliders.Bands.IsCreated) {
				var bands = _ctx.PhysicsCycle.Bands;
				var wires = _ctx.PhysicsCycle.Wires;
				foreach (var entry in colliders.Wires) {
					wires.Add(entry.Key, entry.Value);
					_ctx.TriggerStates.Ref.GetValueByRef(entry.Key).Wire = true;
				}
				colliders.Wires.Dispose();
				foreach (var entry in colliders.Bands) bands.Add(entry.Key, entry.Value);
				colliders.Bands.Dispose();
				_ctx.PhysicsCycle.BandSegments.AddRange(colliders.BandSegments.AsArray());
				colliders.BandSegments.Dispose();
				foreach (var sling in GetComponentsInChildren<RubberSlingshotComponent>()) {
					if (!sling.isActiveAndEnabled || !sling.SlingshotWall) continue;
					if (!sling.TryResolveSpan(out var span, out var error)) {
						Logger.Warn("Cannot resolve guided sling {Name}. {Error}", sling.name, error);
						continue;
					}
					sling.HasUnifiedPlate = _ctx.PhysicsCycle.BindSling(ref _ctx.Colliders, UnityObjectId.Get(sling.gameObject),
						UnityObjectId.Get(sling.SlingshotWall.gameObject), span.PathElementIndex,
						span.ToPathCoordinate(sling.ArmContactPosition01), sling.ArmRestClearance,
						sling.ArmTipTravel, sling.SelfWired ? sling.SelfWirePulseMs * 0.001 : 0);
					if (sling.HasUnifiedPlate) {
						// Init may have driven an external coil before the cycle existed.
						if (!sling.SelfWired && sling.SlingshotApi?.IsCoilEnergized == true) {
							_ctx.PhysicsCycle.SetSlingActuator(UnityObjectId.Get(sling.gameObject), true);
						}
					} else {
						Logger.Warn("Cannot bind guided sling {Name} to {Wall}. The coil only animates. Check the free span, arm travel and static sling edge.",
							sling.name, sling.SlingshotWall.name);
					}
				}
			} else {
				var slings = GetComponentsInChildren<RubberSlingshotComponent>();
				foreach (var sling in slings) {
					if (!sling.isActiveAndEnabled || !sling.SlingshotWall || !sling.AngleCorrection.Enabled
						|| !sling.TryResolveSpan(out _, out _)) {
						continue;
					}
					if (sling.AngleCorrectionError(slings) is { } error) {
						Logger.Warn("Skipping angle correction on {Name}. {Error}", sling.name, error);
						continue;
					}
					var wallId = UnityObjectId.Get(sling.SlingshotWall.gameObject);
					if (_ctx.SurfaceStates.Ref.ContainsKey(wallId)) {
						_ctx.SurfaceStates.Ref.GetValueByRef(wallId).Slingshot.AngleCorrection = sling.AngleCorrection;
					}
				}
			}

			// get balls
			var balls = GetComponentsInChildren<BallComponent>();
			foreach (var ball in balls) {
				Register(ball);
			}

			// Create threading helper (all context fields are now populated)
			_threading = new PhysicsEngineThreading(this, _ctx, _player, _kinematicTransformComponents, _worldToPlayfield);

			// Mark as initialized for simulation thread
			_ctx.IsInitialized = true;

			// Awake built PhysicsEnv from the serialized defaults; settings applied
			// between Awake and Start (the player app pushes persisted config right
			// after table activation) only reached the component fields because the
			// Configure methods bail out while uninitialized. Push them now.
			ConfigureKeyboardNudge(KeyboardNudgeMode, KeyboardNudgeStrength, KeyboardCabinetDamping);
			ConfigurePlumb(SimulatedPlumb, PlumbDamping, PlumbThresholdAngle);
		}

		internal PhysicsState CreateState() => _ctx.CreateState();

		private bool _clockRestartedAfterHold;

		/// <summary>
		/// Starts the physics clock over at now, once, if the host held the table's gameplay
		/// (<see cref="GameplayStartGate"/>): the clock starts at activation, and the time held must neither be
		/// simulated nor count as elapsed game time. Does nothing for a table that was never held.
		/// </summary>
		/// <remarks><b>Thread:</b> Main thread only, before the player initializes the game (so timers it schedules
		/// count from the new start) and before the physics first steps, on this thread or the simulation thread.</remarks>
		internal void RestartClockAfterHold()
		{
			if (_clockRestartedAfterHold || _ctx == null || _player == null || !_player.GameplayStartGate.WasHeld) {
				return;
			}
			_clockRestartedAfterHold = true;
			var now = NowUsec;
			lock (_ctx.PhysicsLock) {
				_ctx.PhysicsEnv.RestartClock(now);
			}
			Interlocked.Exchange(ref _ctx.PublishedPhysicsFrameTimeUsec, (long)now);
		}

		/// <summary>
		/// Enable external timing control (for simulation thread).
		/// When enabled, <see cref="Update"/> delegates to
		/// <see cref="PhysicsEngineThreading.DrainExternalThreadCallbacks"/>,
		/// <see cref="PhysicsEngineThreading.UpdateKinematicTransformsFromMainThread"/>,
		/// and <see cref="PhysicsEngineThreading.ApplyMovements"/>.
		/// </summary>
		/// <remarks>
		/// <b>Thread:</b> Main thread only (called during setup/teardown).
		/// </remarks>
		public void SetExternalTiming(bool enable)
		{
			_ctx.UseExternalTiming = enable;
		}

		/// <summary>
		/// Provide the triple-buffered <see cref="SimulationState"/> so that
		/// <see cref="PhysicsEngineThreading.SnapshotAnimations"/> can write
		/// animation data and
		/// <see cref="PhysicsEngineThreading.ApplyMovements"/> can read it
		/// lock-free.
		/// </summary>
		/// <remarks>
		/// <b>Thread:</b> Main thread only (called during setup/teardown).
		/// </remarks>
		public void SetSimulationState(SimulationState state)
		{
			_ctx.SimulationState = state;
		}

		/// <summary>Refresh ball poses and flipper angles before the playfield is culled.</summary>
		public static bool LateFlipperSampling { get; set; }
		internal int OctreeObjectsPerNode { get; set; } = PhysicsStaticBroadPhase.DefaultOctreeObjectsPerNode;
		internal int OctreeMaxDepth { get; set; } = PhysicsStaticBroadPhase.DefaultOctreeMaxDepth;
		internal int KinematicOctreeObjectsPerNode { get; set; } = PhysicsStaticBroadPhase.DefaultOctreeObjectsPerNode;
		internal int KinematicOctreeMaxDepth { get; set; } = PhysicsStaticBroadPhase.DefaultOctreeMaxDepth;
		private int _lastPlayfieldRenderFrame = -1;

		[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
		private static void ResetLateFlipperSampling() => LateFlipperSampling = false;

		private void OnEnable()
		{
			_lastPlayfieldRenderFrame = -1;
			RenderPipelineManager.beginContextRendering += RefreshPlayfieldForRender;
		}

		private void RefreshPlayfieldForRender(ScriptableRenderContext context, List<Camera> cameras)
		{
			if (!LateFlipperSampling || _lastPlayfieldRenderFrame == Time.frameCount || !_ctx.UseExternalTiming) return;

			foreach (var camera in cameras) {
				if (camera && camera.cameraType == CameraType.Game && camera.targetDisplay == 0 && camera.targetTexture == null) {
					_lastPlayfieldRenderFrame = Time.frameCount;
					_threading?.RefreshPlayfieldMovements();
					break;
				}
			}
		}

		/// <summary>
		/// Unity update loop. Dispatches to either the threaded or
		/// single-threaded code path via <see cref="PhysicsEngineThreading"/>.
		/// </summary>
		private void Update()
		{
			if (_threading == null) { // Start() hasn't completed yet
				return;
			}
			if (_player != null && !_player.GameplayStartGate.IsReleased) { // the host holds gameplay
				return;
			}
			RestartClockAfterHold();
			var currentTimeUsec = NowUsec;
			if (_ctx.UseExternalTiming) {
				var tracing = SimulationTrace.IsRecording;
				var updateStartTicks = Stopwatch.GetTimestamp();
				if (tracing) {
					SimulationTrace.BeginFrame();
					ref var frame = ref SimulationTrace.Frame;
					frame.Frame = Time.frameCount;
					frame.StartUsec = SimulationTrace.TicksToUsec(updateStartTicks);
					frame.UnityTimeUsec = (long)currentTimeUsec;
					frame.RealtimeUsec = (long)(Time.realtimeSinceStartupAsDouble * 1_000_000);
					frame.UnscaledDeltaUsec = (int)(Time.unscaledDeltaTime * 1_000_000);
					frame.DeltaUsec = (int)(Time.deltaTime * 1_000_000);
					frame.TimeScale = Time.timeScale;
					frame.Gc0 = GC.CollectionCount(0);
				}

				// Simulation thread mode: physics runs on simulation thread,
				// but managed callbacks must run on Unity main thread.
				_threading.DrainExternalThreadCallbacks();

				// Collect kinematic transform changes on main thread and
				// stage them for the sim thread to apply.
				_threading.UpdateKinematicTransformsFromMainThread(currentTimeUsec);

				_threading.ApplyMovements();

				if (tracing) {
					SimulationTrace.Frame.UpdateUsec = SimulationTrace.ElapsedUsec(updateStartTicks, Stopwatch.GetTimestamp());
					SimulationTrace.CommitFrame();
				}
			} else {
				// Normal mode: Execute full physics update
				_threading.ExecutePhysicsUpdate(currentTimeUsec);
			}
		}

		private void OnDestroy()
		{
			if (_ctx == null) {
				return;
			}

			StopSimulationThreadIfRunning();

			_ctx.IsInitialized = false;
			_ctx.UseExternalTiming = false;
			_nudgeSystem?.Dispose();
			_nudgeSystem = null;
			_plungerSensorSystem?.Dispose();
			_plungerSensorSystem = null;

			lock (_ctx.PhysicsLock) {
				_ctx.Dispose();
			}
		}

		private void OnDisable()
		{
			RenderPipelineManager.beginContextRendering -= RefreshPlayfieldForRender;
			if (_ctx == null || !_ctx.UseExternalTiming) {
				return;
			}

			StopSimulationThreadIfRunning();
		}

		private void StopSimulationThreadIfRunning()
		{
			var simulationThreadComponent = GetComponent<SimulationThreadComponent>()
				?? GetComponentInParent<SimulationThreadComponent>()
				?? GetComponentInChildren<SimulationThreadComponent>();

			simulationThreadComponent?.StopSimulation();
		}

		#endregion

		public ICollider[] GetColliders(int itemId) => GetColliders(itemId, ref _ctx.ColliderLookups, ref _ctx.Colliders);
		public ICollider[] GetKinematicColliders(int itemId) => GetColliders(itemId, ref _ctx.KinematicColliderLookups, ref _ctx.KinematicColliders);

		private static ICollider[] GetColliders(int itemId, ref NativeParallelHashMap<int, NativeColliderIds> lookups, ref NativeColliders nativeColliders)
		{
			ref var colliderIds = ref lookups.GetValueByRef(itemId);
			var colliders = new ICollider[colliderIds.Length];
			for (var i = 0; i < colliderIds.Length; i++) {
				var colliderId = colliderIds[i];
				colliders[i] = nativeColliders[colliderId];
			}
			return colliders;
		}
	}
}
