// Visual Pinball Engine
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

using System;
using System.Collections.Generic;
using System.Linq;
using NLog;
using UnityEngine;
using UnityEngine.InputSystem;
using VisualPinball.Engine.Common;
using VisualPinball.Unity.Simulation;
using Logger = NLog.Logger;

namespace VisualPinball.Unity
{
	public class WirePlayer
	{
		/// <summary>
		/// Maps the wire destination component to the wire destination API.
		/// </summary>
		private readonly Dictionary<IWireableComponent, IApiWireDeviceDest> _wireDevices = new Dictionary<IWireableComponent, IApiWireDeviceDest>();
		private readonly Dictionary<string, List<WireDestConfig>> _keyWireAssignments = new Dictionary<string, List<WireDestConfig>>();

		/// <summary>
		/// Combines what holds an input action: the Unity Input System's key, the host's bindings in native
		/// input and the auto plunger's synthetic Launch Ball press.
		/// </summary>
		private readonly InputActionHoldAggregator _holds = new();

		/// <summary>
		/// Whether native input polls bindings that the host configured. For the actions native input
		/// reports, they then replace the ones of the Unity Input System, which the host doesn't configure.
		/// </summary>
		internal Func<bool> HostBindingsPolled = () => NativeInputManager.HasHostBindings
			&& NativeInputManager.TryGetExistingInstance()?.IsPolling == true;

		/// <summary>
		/// The synthetic presses that were asked for. Under the host's bindings they wait here.
		/// </summary>
		private readonly HashSet<string> _syntheticRequests = new();

		private bool _destroyed;
		private readonly Dictionary<string, List<WireDestConfig>> _gleDestAssignments = new Dictionary<string, List<WireDestConfig>>();
		private readonly Dictionary<string, List<WireDestConfig>> _gleSrcAssignments = new Dictionary<string, List<WireDestConfig>>();
		private readonly Dictionary<WireDestConfig, Dictionary<bool, Queue<float>>> _gleSignals = new Dictionary<WireDestConfig, Dictionary<bool, Queue<float>>>();

		private Player _player;
		private PhysicsEngine _physicsEngine;
		private TableComponent _tableComponent;
		private InputManager _inputManager;
		private SwitchPlayer _switchPlayer;

		private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
		// keyed by the device instance, item and failure, so one broken wire never hides another
		private static readonly LogOncePerKey<(int device, string item, int kind)> UnknownWireLog = new();

		private static int DeviceKey(IWireableComponent device) => device == null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(device);

		private static string DeviceName(IWireableComponent device) => device is UnityEngine.Object obj ? (obj ? obj.name : null) : device?.name;
		internal Dictionary<string, (bool, float)> WireStatuses { get; } = new Dictionary<string, (bool, float)>();

		internal IApiWireDeviceDest WireDevice(IWireableComponent c) => c != null &&  _wireDevices.ContainsKey(c) ? _wireDevices[c] : null;
		internal void RegisterWireDevice(IWireableComponent component, IApiWireDeviceDest wireDeviceApi) => _wireDevices[component] = wireDeviceApi;

		#region Lifecycle

		public void Awake(TableComponent tableComponent, InputManager inputManager, SwitchPlayer switchPlayer, Player player, PhysicsEngine physicsEngine)
		{
			_tableComponent = tableComponent;
			_inputManager = inputManager;
			_switchPlayer = switchPlayer;
			_player = player;
			_physicsEngine = physicsEngine;
		}

		public void OnStart()
		{
			_player.OnUpdate += OnUpdate;
			_keyWireAssignments.Clear();
			_gleDestAssignments.Clear();
			var config = _tableComponent.MappingConfig;
			foreach (var wireData in config.Wires) {
				AddWire(wireData);
			}

			_inputManager.Enable(HandleKeyInput);
		}

		private void OnUpdate(object sender, EventArgs e)
		{
			ApplyWaitingSyntheticHolds();
			foreach (var wireConfig in _gleSignals.Keys) {
				if (!wireConfig.IsActive) {
					continue;
				}
				foreach (var isEnabled in _gleSignals[wireConfig].Keys) {
					var queue = _gleSignals[wireConfig][isEnabled];
					if (queue.Count == 0) {
						continue;
					}
					var lagSec = Time.realtimeSinceStartup - queue.Peek();
					if (lagSec > WireDestConfig.DynamicThresholdSec) {
						if (Logger.IsDebugEnabled) {
							Logger.Debug("Disabling dynamic wire to {DeviceItem} @ {Device} due to inactivity.", wireConfig.DeviceItem, wireConfig.Device.gameObject.name);
						}
						_wireDevices[wireConfig.Device].Wire(wireConfig.DeviceItem).OnChange(!isEnabled);
						wireConfig.IsActive = false;
					}
				}
			}
		}

		public void OnDestroy()
		{
			_destroyed = true;
			_inputManager.Disable(HandleKeyInput);
			_player.OnUpdate -= OnUpdate;
		}

		#endregion

		#region Setup

		internal void AddWire(WireMapping wireMapping, bool isHardwareRule = false)
		{
			WireStatuses[wireMapping.Id] = (false, 0);
			switch (wireMapping.Source) {

				case SwitchSource.Playfield: {
					// mapping values must be set
					if (wireMapping.SourceDevice == null || string.IsNullOrEmpty(wireMapping.SourceDeviceItem)) {
						Logger.Warn($"Ignore wire \"{wireMapping.Description}\" with unset source.");
						break;
					}

					// check if device exists
					if (!_switchPlayer.SwitchDeviceExists(wireMapping.SourceDevice)) {
						Logger.Warn("Wire {Wire} starts at {Device}, which is not a registered switch device.", wireMapping.Description, wireMapping.SourceDevice.name);
						break;
					}

					var deviceSwitch = _switchPlayer.Switch(wireMapping.SourceDevice, wireMapping.SourceDeviceItem);
					if (deviceSwitch != null) {
						deviceSwitch.AddWireDest(SetupWireDestConfig(wireMapping, isHardwareRule));
						Logger.Debug("Wiring device switch {Source} to {Destination}.", wireMapping.Src, wireMapping.Dst);

					} else {
						Logger.Warn($"Unknown switch \"{wireMapping.Src}\" to wire to \"{wireMapping.Dst}\".");
					}
					break;
				}

				case SwitchSource.InputSystem: {
					var inputAction = InputManager.GetCanonicalActionName(wireMapping.SourceInputAction);
					if (!_keyWireAssignments.ContainsKey(inputAction)) {
						_keyWireAssignments[inputAction] = new List<WireDestConfig>();
					}
					var destConfig = SetupWireDestConfig(wireMapping, isHardwareRule);
					_keyWireAssignments[inputAction].Add(destConfig);
					if (isHardwareRule) {
						RegisterSimulationThreadWireCoil(inputAction, destConfig);
					}
					break;
				}

				case SwitchSource.Constant:
					// todo
					break;

				default:
					Logger.Warn($"Unknown wire switch source \"{wireMapping.Source}\".");
					break;
			}
		}

		private WireDestConfig SetupWireDestConfig(WireMapping wireMapping, bool isHardwareRule)
		{
			var wireDest = new WireDestConfig(wireMapping) { IsHardwareRule = isHardwareRule };
			if (!wireMapping.IsDynamic) {
				return wireDest;
			}
			if (GetGamelogicEngineIds(wireMapping, out var srcId, out var destId)) {

				_gleSignals[wireDest] = new Dictionary<bool, Queue<float>> {
					[true] = new Queue<float>(),
					[false] = new Queue<float>()
				};

				// reference the queue both by src and dest
				if (!_gleSrcAssignments.ContainsKey(srcId)) {
					_gleSrcAssignments[srcId] = new List<WireDestConfig>();
				}
				_gleSrcAssignments[srcId].Add(wireDest);

				if (!_gleDestAssignments.ContainsKey(destId)) {
					_gleDestAssignments[destId] = new List<WireDestConfig>();
				}
				_gleDestAssignments[destId].Add(wireDest);

				Logger.Debug("Added dynamic wire {Wire} ({SourceId} -> {DestinationId}).", wireMapping.Description, srcId, destId);

			} else {
				Logger.Warn($"GLE IDs not found for dynamic wire {wireMapping.Description} ({srcId} -> {destId}).");
			}
			return wireDest;
		}

		private bool GetGamelogicEngineIds(WireMapping wireMapping, out string src, out string dest)
		{
			var sourceMapping = _tableComponent.MappingConfig.Switches.FirstOrDefault(switchMapping => {
				return switchMapping.Source switch {
					SwitchSource.InputSystem => switchMapping.InputActionMap == wireMapping.SourceInputActionMap &&
												InputManager.GetCanonicalActionName(switchMapping.InputAction) == InputManager.GetCanonicalActionName(wireMapping.SourceInputAction),
					SwitchSource.Playfield => switchMapping.Device == wireMapping.SourceDevice && switchMapping.DeviceItem == wireMapping.SourceDeviceItem,
					_ => false
				};
			});
			var destMapping = _tableComponent.MappingConfig.Coils.FirstOrDefault(coilMapping =>
				coilMapping.Device == wireMapping.DestinationDevice &&
				coilMapping.DeviceItem == wireMapping.DestinationDeviceItem);

			src = sourceMapping?.Id;
			dest = destMapping?.Id;
			return sourceMapping != null && destMapping != null;
		}

		internal void RemoveWire(WireMapping wireMapping)
		{
			switch (wireMapping.Source) {

				case SwitchSource.Playfield: {
					// mapping values must be set
					if (wireMapping.SourceDevice == null || string.IsNullOrEmpty(wireMapping.SourceDeviceItem)) {
						break;
					}

					// check if device exists
					if (!_switchPlayer.SwitchDeviceExists(wireMapping.SourceDevice)) {
						Logger.Warn("Wire {Wire} starts at {Device}, which is not a registered switch device.", wireMapping.Description, wireMapping.SourceDevice.name);
						break;
					}

					var deviceSwitch = _switchPlayer.Switch(wireMapping.SourceDevice, wireMapping.SourceDeviceItem);
					if (deviceSwitch != null) {
						deviceSwitch.RemoveWireDest(wireMapping.DestinationDeviceItem);

					} else {
						Logger.Warn($"Unknown switch \"{wireMapping.Src}\" to wire to \"{wireMapping.Dst}\".");
					}
					break;
				}

				case SwitchSource.InputSystem: {
					var inputAction = InputManager.GetCanonicalActionName(wireMapping.SourceInputAction);
					if (!_keyWireAssignments.ContainsKey(inputAction)) {
						_keyWireAssignments[inputAction] = new List<WireDestConfig>();
					}
					var assignment = _keyWireAssignments[inputAction]
						.FirstOrDefault(a => a.IsHardwareRule && a.Device == wireMapping.DestinationDevice && a.DeviceItem == wireMapping.DestinationDeviceItem);
					_keyWireAssignments[inputAction].Remove(assignment);
					if (assignment != null) {
						UnregisterSimulationThreadWireCoil(inputAction, assignment);
					}
					break;
				}

				case SwitchSource.Constant:
					break;

				default:
					Logger.Warn($"Unknown wire switch source \"{wireMapping.Source}\".");
					break;
			}
		}

		// Hardware-rule wires driven by an input action (a P-ROC flipper, say) must energize on the
		// simulation thread: native input polling dispatches switches but not wires, and the managed
		// Input System wire path (HandleKeyInput) is inactive while native polling owns the keys. When the
		// wire's coil supports the simulation-thread path, hand it to the simulation thread so it fires in
		// the same tick as the key press. Coils without that path stay on the (main-thread) wire path.
		// Destinations the simulation thread fires itself. While native polling owns the keys,
		// the managed path must not fire them a second time.
		private readonly HashSet<WireDestConfig> _simulationThreadWireDests = new();

		private void RegisterSimulationThreadWireCoil(string inputAction, WireDestConfig destConfig)
		{
			if (TryGetSimulationThreadCoil(destConfig, out var coil)
				&& _player.RegisterInputActionWireCoil(inputAction, coil)) {
				_simulationThreadWireDests.Add(destConfig);
			}
		}

		private void UnregisterSimulationThreadWireCoil(string inputAction, WireDestConfig destConfig)
		{
			_simulationThreadWireDests.Remove(destConfig);
			if (!TryGetSimulationThreadCoil(destConfig, out var coil)) {
				return;
			}
			// The same rule installed twice yields two assignments sharing one native
			// registration. Keep that registration while another assignment on this action
			// still routes to the coil, or the survivor would suppress its managed fallback
			// with nothing firing on the simulation thread.
			if (_keyWireAssignments.TryGetValue(inputAction, out var remaining)
				&& remaining.Any(other => other != destConfig
					&& _simulationThreadWireDests.Contains(other)
					&& TryGetSimulationThreadCoil(other, out var otherCoil)
					&& ReferenceEquals(otherCoil, coil))) {
				return;
			}
			_player.UnregisterInputActionWireCoil(inputAction, coil);
		}

		private bool IsDispatchedOnSimulationThread(WireDestConfig wireConfig)
			=> _simulationThreadWireDests.Contains(wireConfig)
				&& NativeInputManager.TryGetExistingInstance()?.IsPolling == true;

		private bool TryGetSimulationThreadCoil(WireDestConfig destConfig, out ISimulationThreadCoil coil)
		{
			coil = null;
			if (destConfig?.Device == null || !_wireDevices.ContainsKey(destConfig.Device)) {
				return false;
			}
			if (_wireDevices[destConfig.Device].Wire(destConfig.DeviceItem) is DeviceCoil deviceCoil
			    && deviceCoil.SupportsSimulationThreadDispatch) {
				coil = deviceCoil;
				return true;
			}
			return false;
		}

		#endregion

		#region Runtime

		private void HandleKeyInput(object obj, InputActionChange change)
		{
			switch (change) {
				case InputActionChange.ActionStarted:
				case InputActionChange.ActionCanceled:
					var action = (InputAction)obj;
					HandleInputSystemAction(InputManager.GetCanonicalActionName(action.name), change == InputActionChange.ActionStarted);
					break;
			}
		}

		/// <summary>
		/// Takes an edge of an input action from the Unity Input System.
		/// </summary>
		internal void HandleInputSystemAction(string actionName, bool isEnabled)
		{
			// Under the host's bindings, an action follows what native input reports (HandleNativeInputAction)
			// and not the key of the Unity Input System. A key that went down before that still lets go here.
			if (isEnabled && IsHostBound(actionName)) {
				return;
			}
			if (_holds.SetPhysical(actionName, isEnabled, out isEnabled)) {
				DispatchInputAction(actionName, isEnabled);
			}
		}

		/// <summary>
		/// Takes an edge of an input action from native input: the state the game sees, of the keys and
		/// buttons bound to the action and of the auto plunger's synthetic press.
		/// </summary>
		/// <remarks>
		/// Native polling fires the coils that support it on the simulation thread. Under the host's
		/// bindings the other wires, such as the one to a plunger's pull coil, follow the same edges here,
		/// on the main thread. Without host bindings, native input polls the default keys, like the Unity
		/// Input System, which keeps the wires then.
		/// </remarks>
		internal void HandleNativeInputAction(string actionName, bool isEnabled)
		{
			// A release always counts, for a button that went down under the host's bindings. It repeats
			// when the observers of native input are rearmed, so only changes reach the wires.
			if (_destroyed || isEnabled && !HostBindingsPolled()) {
				return;
			}
			if (!isEnabled) {
				// a synthetic press that waited takes over before the simulation thread's lets go
				ApplySyntheticHold(actionName);
			}
			if (_holds.SetNative(actionName, isEnabled, out isEnabled)) {
				DispatchInputAction(actionName, isEnabled, true);
			}
		}

		/// <summary>
		/// Whether the host's bindings stand for an input action, in place of the Unity Input System's.
		/// </summary>
		/// <param name="hostBindingsPolled">Whether native input polls bindings that the host configured.</param>
		internal static bool FollowsNativeInput(string actionName, bool hostBindingsPolled)
		{
			// Tilt goes to the tilt bob and the analog plunger is an axis: neither is reported as an edge.
			return hostBindingsPolled
				&& SimulationThread.TryMapInputActionHint(actionName, out var action)
				&& action != NativeInputApi.InputAction.Tilt
				&& action != NativeInputApi.InputAction.PlungerAnalog
				&& SimulationThread.GetInputActionName((int)action) == actionName;
		}

		private bool IsHostBound(string actionName) => FollowsNativeInput(actionName, HostBindingsPolled());

		/// <summary>
		/// Holds or releases a synthetic press of an input action, combined with the physical one.
		/// </summary>
		internal void SetSyntheticHold(string actionName, bool held)
		{
			if (held) {
				_syntheticRequests.Add(actionName);
			} else {
				_syntheticRequests.Remove(actionName);
			}
			ApplySyntheticHold(actionName);
		}

		private void ApplySyntheticHold(string actionName)
		{
			// Under the host's bindings the simulation thread owns the synthetic press and reports it together
			// with the button, so a press waits for as long as they apply. A release always counts.
			var held = _syntheticRequests.Contains(actionName);
			if (held && IsHostBound(actionName)) {
				return;
			}
			if (_holds.SetSynthetic(actionName, held, out var isEnabled)) {
				DispatchInputAction(actionName, isEnabled);
			}
		}

		/// <summary>
		/// Takes the synthetic presses that waited under the host's bindings, once those stopped.
		/// </summary>
		internal void ApplyWaitingSyntheticHolds()
		{
			foreach (var actionName in _syntheticRequests) {
				ApplySyntheticHold(actionName);
			}
		}

		internal void DispatchInputAction(string actionName, bool isEnabled)
		{
			DispatchInputAction(actionName, isEnabled, false);
		}

		private void DispatchInputAction(string actionName, bool isEnabled, bool fromNativeInput)
		{
			if (_keyWireAssignments == null || !_keyWireAssignments.ContainsKey(actionName)) {
				return;
			}
			foreach (var wireConfig in _keyWireAssignments[actionName]) {
				if (wireConfig.Device == null || !_wireDevices.ContainsKey(wireConfig.Device)) {
					continue;
				}
				if (IsDispatchedOnSimulationThread(wireConfig)) {
					// The native poller fires this coil on the simulation thread in the same
					// tick as the key. Publish the state to the main-thread listeners (coil
					// sounds, animations, editor UI) without the physics callbacks. Without
					// native polling the managed path below remains the fallback.
					if (TryGetSimulationThreadCoil(wireConfig, out var simulationCoil)
						&& simulationCoil is DeviceCoil deviceCoil) {
						deviceCoil.PublishSimulationThreadDispatchedState(isEnabled);
					}
					WireStatuses[wireConfig.Id] = (isEnabled, 0);
					continue;
				}
				if (fromNativeInput && wireConfig.IsDynamic) {
					// The gamelogic engine got the switch on the simulation thread before this edge reached
					// the main thread. Its coil event drives the coil: there is nothing left to anticipate.
					continue;
				}

				var device = _wireDevices[wireConfig.Device];
				var wire = device.Wire(wireConfig.DeviceItem);
				if (wire != null) {
					if (!wireConfig.IsDynamic) {
						wire.OnChange(isEnabled);
						WireStatuses[wireConfig.Id] = (isEnabled, 0);

					} else {
						_gleSignals[wireConfig][isEnabled].Enqueue(Time.realtimeSinceStartup);
						if (wireConfig.IsActive) {
							// the dynamic wire is active, so trigger directly.
							wire.OnChange(isEnabled);
							WireStatuses[wireConfig.Id] = (isEnabled, -2);

						} else {
							WireStatuses[wireConfig.Id] = (WireStatuses[wireConfig.Id].Item1, -1);
						}
					}
#if UNITY_EDITOR
					RefreshUI();
#endif
				}
				else {
					if (UnknownWireLog.ShouldLog((DeviceKey(wireConfig.Device), wireConfig.DeviceItem, 0))) {
						Logger.Warn("Unknown wire {DeviceItem} in wire device {Device}.", wireConfig.DeviceItem, DeviceName(wireConfig.Device) ?? "(none)");
					}
				}
			}
		}

		public void HandleSwitchChange(WireDestConfig wireConfig, bool isEnabled)
		{
			var device = _player.WireDevice(wireConfig.Device);
			if (device != null) {
				var wire = device.Wire(wireConfig.DeviceItem);
				if (wire != null) {

					if (!wireConfig.IsDynamic) {
						wire.OnChange(isEnabled);
						WireStatuses[wireConfig.Id] = (isEnabled, 0);

						// if it's pulse, schedule to re-open
						if (isEnabled && wireConfig.IsPulseSource) {
							_physicsEngine.ScheduleAction(wireConfig.PulseDelay, () => {
								wire.OnChange(false);
								WireStatuses[wireConfig.Id] = (false, 0);
#if UNITY_EDITOR
								RefreshUI();
#endif
							});
						}

					} else {
						_gleSignals[wireConfig][isEnabled].Enqueue(Time.realtimeSinceStartup);
						if (wireConfig.IsActive) {
							// the dynamic wire is active, so trigger directly.
							wire.OnChange(isEnabled);
							WireStatuses[wireConfig.Id] = (isEnabled, -2);

							// if it's pulse, schedule to re-open
							if (isEnabled && wireConfig.IsPulseSource) {
								_physicsEngine.ScheduleAction(wireConfig.PulseDelay, () => {
									wire.OnChange(false);
									WireStatuses[wireConfig.Id] = (false, -2);
#if UNITY_EDITOR
									RefreshUI();
#endif
								});
							}

						} else {
							WireStatuses[wireConfig.Id] = (WireStatuses[wireConfig.Id].Item1, -1);
						}
					}

#if UNITY_EDITOR
					RefreshUI();
#endif
				}

			} else {
				if (UnknownWireLog.ShouldLog((DeviceKey(wireConfig.Device), wireConfig.DeviceItem, 1))) {
					Logger.Warn("Cannot find wire device {Device} of {DeviceItem}.", DeviceName(wireConfig.Device) ?? "(none)", wireConfig.DeviceItem);
				}
			}
		}

		/// <summary>
		/// Gets called by the GLE for coils linked to a dynamic wire.
		/// </summary>
		/// <param name="id">GLE ID of the coil</param>
		/// <param name="isEnabled">Whether to enable or disable the coil.</param>
		public void HandleCoilEvent(string id, bool isEnabled)
		{
			if (!_gleDestAssignments.ContainsKey(id)) {
				return;
			}
			foreach (var wireConfig in _gleDestAssignments[id]) {
				if (wireConfig.Device == null || !_wireDevices.ContainsKey(wireConfig.Device)) {
					continue;
				}
				var now = Time.realtimeSinceStartup;
				var device = _wireDevices[wireConfig.Device];
				var wire = device.Wire(wireConfig.DeviceItem);
				if (wire != null) {
					var lagSec = GetLag(wireConfig, isEnabled);
					if (lagSec > 0) {

						// switch event was less than threshold ago, so let's check if the wire is active
						if (!wireConfig.IsActive) {
							// it wasn't active. so let's activate it
							if (Logger.IsDebugEnabled) {
								Logger.Debug("Enabling dynamic wire from {CoilId} to {DeviceItem} @ {Device} ({LagSec}s).", id, wireConfig.DeviceItem, wireConfig.Device.gameObject.name, lagSec);
							}
							wireConfig.IsActive = true;
							wireConfig.ActiveSince = now;

							// since it wasn't active before, we need to emit, because the wire didn't catch it.
							wire.OnChange(isEnabled);
							WireStatuses[wireConfig.Id] = (isEnabled, lagSec);

						} else {
							// just update lag time
							WireStatuses[wireConfig.Id] = (WireStatuses[wireConfig.Id].Item1, lagSec);
						}

						// if it was already active, do nothing, since it was emitted by the wire already,
						// but that's only the case if it was *after* it became active. otherwise, emit.
						if (now - lagSec < wireConfig.ActiveSince) {
							wire.OnChange(isEnabled);
							WireStatuses[wireConfig.Id] = (isEnabled, lagSec);
						}

#if UNITY_EDITOR
						RefreshUI();
#endif

					} else {
						// so we got a coil with no or too old switch in the queue. we assume this comes from the GLE
						// without a corresponding switch event.
						wire.OnChange(isEnabled);
					}

				} else {
					if (UnknownWireLog.ShouldLog((DeviceKey(wireConfig.Device), wireConfig.DeviceItem, 2))) {
						Logger.Warn("Unknown dynamic wire {DeviceItem} in wire device {Device}.", wireConfig.DeviceItem, DeviceName(wireConfig.Device) ?? "(none)");
					}
				}
			}
		}

		private float GetLag(WireDestConfig wireConfig, bool isEnabled)
		{
			var timeNow = Time.realtimeSinceStartup;
			var queue = _gleSignals[wireConfig][isEnabled];
			var lagSec = -1f;
			var numDequeue = 0;
			while (queue.Count > 0) {
				numDequeue++;
				var timeQueue = queue.Dequeue();
				lagSec = timeNow - timeQueue;
				if (lagSec < WireDestConfig.DynamicThresholdSec) {
					return lagSec;
				}
				lagSec = -1f - numDequeue;
			}
			return lagSec;
		}

		#endregion

#if UNITY_EDITOR
		private void RefreshUI()
		{
			if (!_player.UpdateDuringGameplay) {
				return;
			}

			foreach (var manager in (UnityEditor.EditorWindow[])Resources.FindObjectsOfTypeAll(Type.GetType("VisualPinball.Unity.Editor.WireManager, VisualPinball.Unity.Editor")))
			{
				manager.Repaint();
			}
		}
#endif
	}

	public class WireDestConfig
	{
		/// <summary>
		/// Threshold in milliseconds within a confirming signal from the GLE
		/// is expected. Should the signal arrive outside the threshold, the
		/// dynamic wire's enabled status will be toggled.
		/// </summary>
		public const float DynamicThresholdSec = 600 / 1000f;

		/// <summary>
		/// ID reference from the wire, to easily identify the wire.
		/// </summary>
		public readonly string Id;

		/// <summary>
		/// Reference to the destination device.
		/// </summary>
		public readonly IWireableComponent Device;

		/// <summary>
		/// The item within the device.
		/// </summary>
		public readonly string DeviceItem;

		/// <summary>
		/// If true, this is a pulse source, in which case there is only the
		/// enable event and the disable event is automatically triggered
		/// after <see cref="PulseDelay"/> milliseconds.
		/// </summary>
		public bool IsPulseSource;

		/// <summary>
		/// If it's a pulse source, the pulse delay in milliseconds.
		/// </summary>
		public readonly int PulseDelay;

		/// <summary>
		/// Wires that are added during gameplay (MPF does this). We tag
		/// it as such here so we can filter when removing the wire.
		/// </summary>
		public bool IsHardwareRule;

		/// <summary>
		/// Unlike hardware rules, dynamic wires are permanently added, but
		/// they dynamically enable and disable depending on the GLE. <p/>
		///
		/// If a dynamic wire is enabled, it stays active until the output
		/// signal isn't received from the GLE within a certain threshold
		/// (<see cref="DynamicThresholdSec"/>). If it's disabled, no signal
		/// is sent until we get it from the GLE.
		/// </summary>
		///
		/// <remarks>
		/// The goal is to compensate lag introduced by the GLE. The typical
		/// use case are flippers. By additionally linking the flipper button
		/// switch to the flipper coil with a dynamic wire, VPE will instantly
		/// trigger the flipper coil and only stop doing so if no coil signal
		/// is received from the GLE.
		/// </remarks>
		public readonly bool IsDynamic;

		/// <summary>
		/// Status flag for dynamic wires. If true, the wire will emit events
		/// to the destination, otherwise it won't.
		/// </summary>
		internal bool IsActive;

		/// <summary>
		/// Status flag for dynamic wires. Timestamp (<see cref="UnityEngine.Time.realtimeSinceStartup"/>)
		/// when the wire became active.
		/// </summary>
		internal float ActiveSince;

		public WireDestConfig(WireMapping wireMapping)
		{
			Id = wireMapping.Id;
			Device = wireMapping.DestinationDevice;
			DeviceItem = wireMapping.DestinationDeviceItem;
			PulseDelay = wireMapping.PulseDelay;
			IsDynamic = wireMapping.IsDynamic;
			IsPulseSource = false;
			IsHardwareRule = false;
			IsActive = !wireMapping.IsDynamic;
		}

		public WireDestConfig WithPulse(bool isPulseSource)
		{
			IsPulseSource = isPulseSource;
			return this;
		}
	}
}
