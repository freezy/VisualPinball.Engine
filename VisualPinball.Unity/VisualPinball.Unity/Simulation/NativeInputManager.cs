// Visual Pinball Engine
// Copyright (C) 2023 freezy and VPE Team
// https://github.com/freezy/VisualPinball.Engine
//
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using System.Text;
using System.Threading;
using AOT;
using NLog;
using Logger = NLog.Logger;

namespace VisualPinball.Unity.Simulation
{
	/// <summary>
	/// Manages native input polling and forwards events to the simulation thread.
	/// Runs input polling on a separate thread at high frequency (500-1000 Hz).
	/// </summary>
	/// <remarks>
	/// Axis events are also exposed to <see cref="NudgeSystem"/> for analog
	/// cabinet sensors. Device enumeration is intentionally cached by native index
	/// so the polling callback can resolve stable device ids without doing
	/// allocation-heavy enumeration work on the hot path.
	/// </remarks>
	public class NativeInputManager : IDisposable
	{
		private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
		private const string LogPrefix = "[VPE]";
		private static int _loggedFirstEvent;

		#region Fields

		private static volatile NativeInputManager _instance;
		private static readonly object _instanceLock = new object();

		private volatile SimulationThread _simulationThread;
		private bool _initialized = false;
		private bool _hasNativeGameplayGate;
		private bool _polling = false;
		private int _pollIntervalUs = 0;
		private const double PerfSampleWindowSeconds = 0.25;
		private long _inputPerfWindowStartTicks = Stopwatch.GetTimestamp();
		private int _inputEventsInWindow;
		private float _actualEventRateHz;

		// Immutable snapshot mapping native device indices to stable device ids, swapped as a whole
		// on the main thread so the input polling thread can read it lock-free. Rebuilt after
		// StartPolling, because that's when the native side switches to its polling enumeration,
		// which is the only index space consistent with axis events.
		private volatile Dictionary<int, string> _deviceIdsByIndex = new();
		private int _deviceRevision;
		public int DeviceRevision => Volatile.Read(ref _deviceRevision);

		// Input configuration
		private readonly List<NativeInputApi.InputBinding> _bindings = new();

		// Optional override supplied by the host app (e.g. the player's custom key bindings). When set,
		// StartPolling sends these to the native layer instead of the built-in defaults. Static so it
		// survives the per-table singleton churn (Dispose nulls _instance).
		private static volatile List<NativeInputApi.InputBinding> _configuredBindings;
		private static volatile NativeInputApi.InputControlBinding[] _configuredControlBindings = Array.Empty<NativeInputApi.InputControlBinding>();
		private bool _hasNativeButtons;
		private bool _hasNativeButtonStates;
		private bool _hasNativeControlBindings;
		private bool _hasNativeCaptureFilter;
		private NativeInputApi.InputCaptureFilter _captureFilter;
		private int _captureMode;
		private int _ignoredCaptures;
		private bool _completedCaptureCounted;
		private readonly NativeInputApi.InputControlBinding[] _ignoredCapture = new NativeInputApi.InputControlBinding[1];
		// a capture has at most eight controls
		private readonly NativeInputApi.InputControlBinding[] _unfilteredCapture = new NativeInputApi.InputControlBinding[8];

		// Set from the main thread (Application.isFocused). When the app window isn't focused, native input
		// is dropped so background key presses (e.g. typing in another app) don't reach the game.
		private static volatile bool _appFocused = true;
		// Set by the simulation when it pauses and resumes. While paused, native input is dropped so menu
		// navigation doesn't reach the game.
		private static volatile bool _gamePaused;

		// Callback delegate (must be kept alive to prevent GC)
		private NativeInputApi.InputEventCallback _callbackDelegate;

		#endregion

		#region Singleton

		public static NativeInputManager Instance
		{
			get
			{
				if (_instance == null)
				{
					lock (_instanceLock)
					{
						if (_instance == null)
						{
							_instance = new NativeInputManager();
						}
					}
				}
				return _instance;
			}
		}

		public static NativeInputManager TryGetExistingInstance()
		{
			return Volatile.Read(ref _instance);
		}

		/// <summary>
		/// Whether the native polling thread is currently running.
		/// </summary>
		public bool IsPolling => _polling;

		/// <summary>
		/// Requested native polling rate in hertz.
		/// </summary>
		public float TargetPollingHz => _polling && _pollIntervalUs > 0 ? 1000000f / _pollIntervalUs : 0f;

		/// <summary>
		/// Measured incoming event rate over a short rolling window.
		/// </summary>
		public float ActualEventRateHz => _polling ? Volatile.Read(ref _actualEventRateHz) : 0f;

		/// <summary>
		/// Raised on the input polling thread for raw analog axis events.
		/// </summary>
		public event Action<NativeInputApi.InputEvent> AxisInputReceived;

		/// <summary>
		/// Raised after a device arrival/removal was detected and the device-id
		/// cache has been refreshed. Invoked on the input polling thread.
		/// </summary>
		public event Action DevicesChanged;

		private NativeInputManager()
		{
			// Private constructor for singleton
		}

		#endregion

		#region Public API

		/// <summary>
		/// Initializes the native input system and verifies managed/native protocol
		/// compatibility.
		/// </summary>
		public bool Initialize()
		{
			if (_initialized) return true;

			int result = NativeInputApi.VpeInputInit();
			if (result == 0)
			{
				Logger.Warn("{Prefix:l} [NativeInputManager] Failed to initialize native input system", LogPrefix);
				return false;
			}

			try {
				var protocolVersion = NativeInputApi.VpeInputGetProtocolVersion();
				if (protocolVersion != NativeInputApi.ProtocolVersion) {
					Logger.Warn("{Prefix:l} [NativeInputManager] Native input protocol mismatch: managed={Managed}, native={Native}. Is the native input plugin up to date?", LogPrefix, NativeInputApi.ProtocolVersion, protocolVersion);
					NativeInputApi.VpeInputShutdown();
					return false;
				}
			} catch (EntryPointNotFoundException) {
				Logger.Warn("{Prefix:l} [NativeInputManager] Native input plugin is too old for protocol {Protocol}", LogPrefix, NativeInputApi.ProtocolVersion);
				NativeInputApi.VpeInputShutdown();
				return false;
			}

			_initialized = true;
			try {
				NativeInputApi.VpeInputSetGameplayInputEnabled(_appFocused && !_gamePaused ? 1 : 0);
				_hasNativeGameplayGate = true;
			} catch (EntryPointNotFoundException) {
				// Older plugins and other platforms still use the managed focus gate.
			}
			try {
				NativeInputApi.VpeInputListDeviceButtons(-1, null, 0);
				_hasNativeButtons = true;
			} catch (EntryPointNotFoundException) {
				_hasNativeButtons = false;
			}
			try {
				NativeInputApi.VpeInputReadDeviceButtons(-1, null, 0);
				_hasNativeButtonStates = true;
			} catch (EntryPointNotFoundException) {
				_hasNativeButtonStates = false;
			}
			try {
				NativeInputApi.VpeInputReadControlCapture(null, 0);
				_hasNativeControlBindings = true;
			} catch (EntryPointNotFoundException) {
				_hasNativeControlBindings = false;
			}
			try {
				NativeInputApi.VpeInputReadControlCaptureIgnored(null);
				_hasNativeCaptureFilter = true;
			} catch (EntryPointNotFoundException) {
				_hasNativeCaptureFilter = false;
			}
			Logger.Info($"{LogPrefix} [NativeInputManager] Initialized");

			// Setup default bindings
			SetupDefaultBindings();

			return true;
		}

		/// <summary>
		/// Sets the simulation thread that receives action input events.
		/// </summary>
		public void SetSimulationThread(SimulationThread simulationThread)
		{
			_simulationThread = simulationThread;
		}

		/// <summary>
		/// Adds a keyboard action binding to the built-in binding list.
		/// </summary>
		public void AddBinding(NativeInputApi.InputAction action, NativeInputApi.KeyCode keyCode)
		{
			_bindings.Add(new NativeInputApi.InputBinding
			{
				Action = (int)action,
				BindingType = (int)NativeInputApi.BindingType.Keyboard,
				KeyCode = (int)keyCode
			});
		}

		/// <summary>
		/// Clears the built-in binding list.
		/// </summary>
		public void ClearBindings()
		{
			_bindings.Clear();
		}

		/// <summary>
		/// Keyboard bindings supplied by the host and sent to the native layer on the next <see cref="StartPolling"/>.
		/// Null uses the built-in defaults. An empty list disables keyboard bindings.
		/// Set this from your config before launching a table (and again whenever the user edits bindings).
		/// Static so it outlives the per-table singleton lifecycle.
		/// </summary>
		public static List<NativeInputApi.InputBinding> ConfiguredBindings
		{
			get => _configuredBindings;
			set => _configuredBindings = value;
		}

		/// <summary>Applies controller bindings to current and future polling sessions.</summary>
		public static void ConfigureButtonBindings(IReadOnlyList<NativeInputApi.InputButtonBinding> bindings)
		{
			var controls = new List<NativeInputApi.InputControlBinding>();
			for (var i = 0; i < (bindings?.Count ?? 0); i++) {
				var binding = bindings[i];
				if (NativeInputApi.InputControlBinding.TryCreate((NativeInputApi.InputAction)binding.Action, i,
						NativeInputApi.InputControlKind.Button, binding.ButtonId, 0f, binding.DeviceId, out var control)) {
					controls.Add(control);
				}
			}
			ConfigureControlBindings(controls);
		}

		public static void ConfigureControlBindings(IReadOnlyList<NativeInputApi.InputControlBinding> controls)
		{
			_configuredControlBindings = controls?.ToArray() ?? Array.Empty<NativeInputApi.InputControlBinding>();
			TryGetExistingInstance()?.SendControlBindings();
		}

		/// <summary>
		/// Whether the host configured bindings of its own: keyboard bindings in place of the built-in
		/// defaults, controller bindings, or both.
		/// </summary>
		internal static bool HasHostBindings => _configuredBindings != null || _configuredControlBindings.Length > 0;

		public bool SupportsControllerButtons => _hasNativeButtons;
		public bool SupportsDeviceButtonStates => _hasNativeButtonStates;
		public bool SupportsControlBindings => _hasNativeControlBindings;
		/// <summary>Whether the plugin filters a capture itself. Without it, the filter is applied to what comes back.</summary>
		public bool SupportsControlCaptureFilter => _hasNativeCaptureFilter;

		private void SendControlBindings()
		{
			if (!_initialized || !_hasNativeButtons) return;
			var controls = _configuredControlBindings;
			if (_hasNativeControlBindings) {
				NativeInputApi.VpeInputSetControlBindings(controls, controls.Length);
				return;
			}
			// Older plugins can still handle standalone digital bindings.
			var buttons = new List<NativeInputApi.InputButtonBinding>();
			foreach (var group in controls.GroupBy(control => (control.Action, control.Group))) {
				if (group.Count() != 1) continue;
				var control = group.First();
				if (control.Kind == NativeInputApi.InputControlKind.Button
					&& NativeInputApi.InputButtonBinding.TryCreate((NativeInputApi.InputAction)control.Action,
						control.ControlId, control.DeviceId, out var button)) buttons.Add(button);
			}
			NativeInputApi.VpeInputSetButtonBindings(buttons.ToArray(), buttons.Count);
		}

		[Obsolete("Say which controls the capture is for.")]
		public bool StartControlCapture(bool combo) =>
			StartControlCapture(combo, new NativeInputApi.InputCaptureFilter(NativeInputApi.InputCaptureKinds.All));

		/// <summary>
		/// Listens for the next control that <paramref name="filter"/> takes, or as a combo for the controls it takes
		/// that are held together. Read the result with <see cref="ReadControlCapture"/> and what moved without
		/// being taken with <see cref="ReadIgnoredControlCapture"/>.
		/// </summary>
		public bool StartControlCapture(bool combo, NativeInputApi.InputCaptureFilter filter)
		{
			if (!_polling || !_hasNativeControlBindings || (filter.Kinds & NativeInputApi.InputCaptureKinds.All) == 0) return false;
			_captureMode = combo ? 2 : 1;
			_captureFilter = filter;
			_ignoredCaptures = 0;
			_completedCaptureCounted = false;
			if (_hasNativeCaptureFilter) {
				var deviceId = string.IsNullOrEmpty(filter.DeviceId) ? null : Encoding.UTF8.GetBytes(filter.DeviceId + '\0');
				NativeInputApi.VpeInputStartFilteredControlCapture(_captureMode, (int)filter.Kinds, deviceId);
			} else {
				NativeInputApi.VpeInputStartControlCapture(_captureMode);
			}
			return true;
		}

		public int ReadControlCapture(NativeInputApi.InputControlBinding[] controls)
		{
			if (!_polling || !_hasNativeControlBindings) return 0;
			if (_hasNativeCaptureFilter) return NativeInputApi.VpeInputReadControlCapture(controls, controls.Length);
			// A plugin without the capture filter hands back whatever moved first.
			var count = global::System.Math.Min(
				NativeInputApi.VpeInputReadControlCapture(_unfilteredCapture, _unfilteredCapture.Length), _unfilteredCapture.Length);
			var taken = FilterCompletedCapture(_captureFilter, _captureMode, _unfilteredCapture, count,
				out var rejected, out var lastRejected);
			if (taken < 0) {
				_ignoredCapture[0] = lastRejected;
				_ignoredCaptures += rejected;
				NativeInputApi.VpeInputStartControlCapture(_captureMode);
				return 0;
			}
			// The completed capture stays readable: what it left out is counted on the first read only.
			if (count > 0 && !_completedCaptureCounted) {
				_completedCaptureCounted = true;
				if (rejected > 0) {
					_ignoredCapture[0] = lastRejected;
					_ignoredCaptures += rejected;
				}
			}
			Array.Copy(_unfilteredCapture, controls, global::System.Math.Min(taken, controls.Length));
			return taken;
		}

		/// <summary>
		/// What a plugin without the capture filter does with a completed capture: moves the controls
		/// <paramref name="filter"/> takes to the front of <paramref name="controls"/> and returns their number, or -1
		/// when what is left is no answer and the capture listens again: nothing, or a single control for a combo
		/// (<paramref name="mode"/> 2). <paramref name="rejected"/> counts the controls left out,
		/// <paramref name="lastRejected"/> is the last of them.
		/// </summary>
		internal static int FilterCompletedCapture(NativeInputApi.InputCaptureFilter filter, int mode,
			NativeInputApi.InputControlBinding[] controls, int count, out int rejected,
			out NativeInputApi.InputControlBinding lastRejected)
		{
			var taken = 0;
			lastRejected = default;
			for (var i = 0; i < count; i++) {
				if (filter.Takes(controls[i])) controls[taken++] = controls[i];
				else lastRejected = controls[i];
			}
			rejected = count - taken;
			return rejected > 0 && taken < mode ? -1 : taken;
		}

		/// <summary>
		/// Copies the controls the running capture holds so far: they are captured once all of them are let go.
		/// Returns their number. Zero when no capture runs, and always with a plugin without the capture filter.
		/// </summary>
		public int ReadPendingControlCapture(NativeInputApi.InputControlBinding[] controls) =>
			_polling && _hasNativeCaptureFilter ? NativeInputApi.VpeInputReadControlCapturePending(controls, controls.Length) : 0;

		/// <summary>
		/// Counts the controls that became active since the capture started without being captured: those its filter
		/// doesn't take and, with a plugin that has the capture filter, a control let go on its own while a combo is
		/// captured. <paramref name="control"/> is the latest of them. Stays readable after the capture ended.
		/// A plugin without the capture filter counts them when the capture comes back.
		/// </summary>
		public int ReadIgnoredControlCapture(out NativeInputApi.InputControlBinding control)
		{
			var count = !_hasNativeControlBindings ? 0
				: _hasNativeCaptureFilter ? NativeInputApi.VpeInputReadControlCaptureIgnored(_ignoredCapture) : _ignoredCaptures;
			control = count > 0 ? _ignoredCapture[0] : default;
			return count;
		}

		public void CancelControlCapture()
		{
			if (_hasNativeControlBindings) NativeInputApi.VpeInputStartControlCapture(0);
		}

		/// <summary>
		/// Whether the app window currently has focus. The host sets this each frame from
		/// <c>Application.isFocused</c>; native input events are dropped while it is false.
		/// </summary>
		public static bool AppFocused
		{
			get => _appFocused;
			set {
				if (_appFocused == value) return;
				if (!value) _instance?.SetNativeGameplayInput(false);
				_appFocused = value;
				if (value) _instance?.SetNativeGameplayInput(!_gamePaused);
				GameplayInputGateChanged?.Invoke(_appFocused && !_gamePaused);
			}
		}

		/// <summary>
		/// Raised when gameplay input starts or stops reaching the game because of
		/// <see cref="AppFocused"/> or <see cref="GamePaused"/>. The argument is
		/// true when input flows again. Consumers that integrate input over time
		/// use it to restart their clocks.
		/// </summary>
		public static event Action<bool> GameplayInputGateChanged;

		/// <summary>
		/// Whether the game is paused. The simulation sets it when it pauses and resumes; native input events
		/// are dropped while it is true.
		/// </summary>
		public static bool GamePaused
		{
			get => _gamePaused;
			set {
				if (_gamePaused == value) return;
				if (value) _instance?.SetNativeGameplayInput(false);
				_gamePaused = value;
				if (!value) _instance?.SetNativeGameplayInput(_appFocused);
				GameplayInputGateChanged?.Invoke(_appFocused && !_gamePaused);
			}
		}

		private void SetNativeGameplayInput(bool enabled)
		{
			if (_hasNativeGameplayGate) NativeInputApi.VpeInputSetGameplayInputEnabled(enabled ? 1 : 0);
		}

		/// <summary>
		/// Enumerates native input devices and refreshes the device-index cache.
		/// </summary>
		/// <remarks>
		/// Calling this has the side effect of swapping the immutable
		/// index-to-stable-id snapshot used by the polling thread.
		/// </remarks>
		public IReadOnlyList<NativeInputDeviceInfo> ListDevices()
		{
			var result = new List<NativeInputDeviceInfo>();
			if (!_initialized) {
				return result;
			}

			var count = NativeInputApi.VpeInputListDevices(null, 0);
			if (count <= 0) {
				RebuildDeviceIdCache(result);
				return result;
			}

			var devices = new NativeInputApi.InputDeviceInfo[count];
			var copied = NativeInputApi.VpeInputListDevices(devices, devices.Length);
			for (var i = 0; i < global::System.Math.Min(count, copied); i++) {
				var axes = ListDeviceAxes(devices[i].DeviceIndex);
				result.Add(new NativeInputDeviceInfo(
					devices[i].DeviceIndex,
					devices[i].StableId ?? string.Empty,
					devices[i].DisplayName ?? string.Empty,
					devices[i].IsConnected != 0,
					axes
				));
			}
			RebuildDeviceIdCache(result);
			return result;
		}

		/// <summary>
		/// Resolves a native device index (as carried by axis events) to the device's stable id.
		/// Safe to call from the input polling thread.
		/// </summary>
		public bool TryGetDeviceId(int deviceIndex, out string deviceId)
		{
			return _deviceIdsByIndex.TryGetValue(deviceIndex, out deviceId);
		}

		/// <summary>
		/// Replaces the polling-thread device-id snapshot with data from the latest
		/// enumeration.
		/// </summary>
		private void RebuildDeviceIdCache(IReadOnlyList<NativeInputDeviceInfo> devices)
		{
			var cache = new Dictionary<int, string>(devices.Count);
			for (var i = 0; i < devices.Count; i++) {
				cache[devices[i].DeviceIndex] = devices[i].Id;
			}
			_deviceIdsByIndex = cache;
		}

		/// <summary>
		/// Enumerates native axes for one device.
		/// </summary>
		public IReadOnlyList<NativeInputAxisInfo> ListDeviceAxes(int deviceIndex)
		{
			if (!_initialized) {
				return Array.Empty<NativeInputAxisInfo>();
			}

			var count = NativeInputApi.VpeInputListDeviceAxes(deviceIndex, null, 0);
			if (count <= 0) {
				return Array.Empty<NativeInputAxisInfo>();
			}

			var axes = new NativeInputApi.InputAxisInfo[count];
			var copied = NativeInputApi.VpeInputListDeviceAxes(deviceIndex, axes, axes.Length);
			var result = new NativeInputAxisInfo[global::System.Math.Min(count, copied)];
			for (var i = 0; i < result.Length; i++) {
				result[i] = new NativeInputAxisInfo(
					axes[i].AxisId,
					axes[i].Name ?? string.Empty,
					axes[i].UsagePage,
					axes[i].Usage,
					(NativeInputApi.AxisKind)axes[i].Kind,
					axes[i].RawValue,
					axes[i].TimestampUsec
				);
			}
			return result;
		}

		/// <summary>Reads the latest button snapshot without polling hardware from the caller.</summary>
		public IReadOnlyList<NativeInputApi.InputButtonInfo> ListDeviceButtons(int deviceIndex)
		{
			if (!_initialized || !_hasNativeButtons) return Array.Empty<NativeInputApi.InputButtonInfo>();
			var count = NativeInputApi.VpeInputListDeviceButtons(deviceIndex, null, 0);
			if (count <= 0) return Array.Empty<NativeInputApi.InputButtonInfo>();
			var buttons = new NativeInputApi.InputButtonInfo[count];
			var available = NativeInputApi.VpeInputListDeviceButtons(deviceIndex, buttons, buttons.Length);
			if (available < buttons.Length) Array.Resize(ref buttons, available);
			return buttons;
		}

		/// <summary>Copies the latest button state and returns the total number of buttons on the device.</summary>
		public int ReadDeviceButtons(string deviceId, NativeInputApi.InputButtonState[] states)
		{
			if (!_polling || !_hasNativeButtonStates) return 0;
			foreach (var (index, id) in _deviceIdsByIndex) {
				if (id == deviceId) return NativeInputApi.VpeInputReadDeviceButtons(index, states, states.Length);
			}
			return 0;
		}

		/// <summary>
		/// Starts native input polling and sends the current action bindings to the
		/// native layer.
		/// </summary>
		/// <param name="pollIntervalUs">Polling interval in microseconds (default 500)</param>
		public bool StartPolling(int pollIntervalUs = 500)
		{
			#if UNITY_EDITOR
			// Avoid extremely aggressive polling in the editor; it can delay/derail PinMAME stop/start.
			if (pollIntervalUs < 1000) {
				pollIntervalUs = 1000;
			}
			#endif

			if (!_initialized)
			{
				Logger.Error("{Prefix:l} [NativeInputManager] Cannot start polling, not initialized", LogPrefix);
				return false;
			}

			if (_polling)
			{
				Logger.Warn($"{LogPrefix} [NativeInputManager] Already polling");
				return true;
			}

			// Send bindings to native layer: host-supplied custom bindings if present, else the defaults
			var configured = _configuredBindings;
			var toSend = configured?.ToArray() ?? _bindings.ToArray();
			NativeInputApi.VpeInputSetBindings(toSend, toSend.Length);
			SendControlBindings();
			Logger.Debug("{Prefix:l} [NativeInputManager] Sent {Count} bindings ({Kind:l})", LogPrefix, toSend.Length, configured == null ? "default" : "custom");

			// Create callback delegate (keep reference to prevent GC)
			_callbackDelegate = OnInputEvent;

			// Start polling thread
			_simulationThread?.ResetInputNotifications(true);
			int result = NativeInputApi.VpeInputStartPolling(_callbackDelegate, IntPtr.Zero, pollIntervalUs);
			if (result == 0)
			{
				Logger.Warn("{Prefix:l} [NativeInputManager] Failed to start polling", LogPrefix);
				return false;
			}

			_polling = true;
			_pollIntervalUs = pollIntervalUs;
			Logger.Info($"{LogPrefix} [NativeInputManager] Started polling at {pollIntervalUs}us interval ({1000000 / pollIntervalUs} Hz)");

			// The native side switched to its polling device enumeration; refresh the
			// cache and notify sensor consumers about the devices that actually opened.
			OnNativeDevicesChanged();

			return true;
		}

		/// <summary>
		/// Stops native input polling.
		/// </summary>
		public void StopPolling()
		{
			if (!_polling) return;

			NativeInputApi.VpeInputStopPolling();
			_simulationThread?.ResetInputNotifications(false);
			_polling = false;
			Interlocked.Increment(ref _deviceRevision);
			_pollIntervalUs = 0;
			Volatile.Write(ref _actualEventRateHz, 0f);

			Logger.Info($"{LogPrefix} [NativeInputManager] Stopped polling");
		}

		#endregion

		#region Private Methods

		/// <summary>
		/// Configures the built-in default keyboard bindings.
		/// </summary>
		private void SetupDefaultBindings()
		{
			ClearBindings();
			_bindings.AddRange(BuildDefaultBindings());
			Logger.Debug("{Prefix:l} [NativeInputManager] Configured {Count} default bindings", LogPrefix, _bindings.Count);
		}

		/// <summary>
		/// Builds the built-in default keyboard bindings. Public and static so a host app (e.g. a
		/// key-rebinding UI) can read the defaults to seed its own configuration and merge overrides.
		/// </summary>
		public static List<NativeInputApi.InputBinding> BuildDefaultBindings()
		{
			var list = new List<NativeInputApi.InputBinding>();
			void Add(NativeInputApi.InputAction action, NativeInputApi.KeyCode keyCode)
			{
				list.Add(new NativeInputApi.InputBinding {
					Action = (int)action,
					BindingType = (int)NativeInputApi.BindingType.Keyboard,
					KeyCode = (int)keyCode
				});
			}

			// Flippers
			Add(NativeInputApi.InputAction.LeftFlipper, NativeInputApi.KeyCode.LShift);
			Add(NativeInputApi.InputAction.RightFlipper, NativeInputApi.KeyCode.RShift);
			Add(NativeInputApi.InputAction.LeftStagedFlipper, NativeInputApi.KeyCode.LShift);
			Add(NativeInputApi.InputAction.RightStagedFlipper, NativeInputApi.KeyCode.RShift);
			Add(NativeInputApi.InputAction.UpperLeftFlipper, NativeInputApi.KeyCode.A);
			Add(NativeInputApi.InputAction.UpperRightFlipper, NativeInputApi.KeyCode.Quote);

			// Magna saves
			Add(NativeInputApi.InputAction.LeftMagnasave, NativeInputApi.KeyCode.LControl);
			Add(NativeInputApi.InputAction.RightMagnasave, NativeInputApi.KeyCode.RControl);

			// Start
			Add(NativeInputApi.InputAction.Start, NativeInputApi.KeyCode.D1);

			// Coin chutes
			Add(NativeInputApi.InputAction.CoinInsert1, NativeInputApi.KeyCode.D5);
			Add(NativeInputApi.InputAction.CoinInsert2, NativeInputApi.KeyCode.D4);
			Add(NativeInputApi.InputAction.CoinInsert3, NativeInputApi.KeyCode.D3);
			Add(NativeInputApi.InputAction.CoinInsert4, NativeInputApi.KeyCode.D6);

			// Cabinet/service controls
			Add(NativeInputApi.InputAction.ExtraBall, NativeInputApi.KeyCode.B);
			Add(NativeInputApi.InputAction.Lockbar, NativeInputApi.KeyCode.LAlt);
			Add(NativeInputApi.InputAction.PauseGame, NativeInputApi.KeyCode.P);
			Add(NativeInputApi.InputAction.ExitGame, NativeInputApi.KeyCode.Escape);
			Add(NativeInputApi.InputAction.SlamTilt, NativeInputApi.KeyCode.Home);
			Add(NativeInputApi.InputAction.CoinDoor, NativeInputApi.KeyCode.End);
			Add(NativeInputApi.InputAction.Reset, NativeInputApi.KeyCode.F3);
			Add(NativeInputApi.InputAction.Service1, NativeInputApi.KeyCode.D7);
			Add(NativeInputApi.InputAction.Service2, NativeInputApi.KeyCode.D8);
			Add(NativeInputApi.InputAction.Service3, NativeInputApi.KeyCode.D9);
			Add(NativeInputApi.InputAction.Service4, NativeInputApi.KeyCode.D0);
			Add(NativeInputApi.InputAction.Service6, NativeInputApi.KeyCode.PageUp);
			Add(NativeInputApi.InputAction.Service7, NativeInputApi.KeyCode.PageDown);

			// Nudging
			Add(NativeInputApi.InputAction.LeftNudge, NativeInputApi.KeyCode.Z);
			Add(NativeInputApi.InputAction.RightNudge, NativeInputApi.KeyCode.Slash);
			Add(NativeInputApi.InputAction.CenterNudge, NativeInputApi.KeyCode.Space);
			Add(NativeInputApi.InputAction.Tilt, NativeInputApi.KeyCode.T);

			// Plunger
			Add(NativeInputApi.InputAction.Plunge, NativeInputApi.KeyCode.Return);

			return list;
		}

		/// <summary>
		/// Receives native input events on the input polling thread.
		/// </summary>
		[MonoPInvokeCallback(typeof(NativeInputApi.InputEventCallback))]
		private static void OnInputEvent(ref NativeInputApi.InputEvent evt, IntPtr userData)
		{
			if (Interlocked.Exchange(ref _loggedFirstEvent, 1) == 0) {
				Logger.Debug("{Prefix:l} [NativeInputManager] First event: Type={Type}, Action={Action}, Device={Device}, Axis={Axis}, Value={Value}, Timestamp={Timestamp}",
					LogPrefix, evt.EventType, evt.Action, evt.DeviceIndex, evt.AxisId, evt.Value, evt.TimestampUsec);
			}
			if (Logger.IsTraceEnabled) {
				Logger.Trace($"{LogPrefix} [NativeInputManager] Received from native: Type={evt.EventType}, Action={evt.Action}, Device={evt.DeviceIndex}, Axis={evt.AxisId}, Value={evt.Value}, Timestamp={evt.TimestampUsec}");
			}

			// Device hotplug notifications must be handled regardless of window
			// focus, or the device-id cache goes stale while unfocused.
			if (evt.EventType == (int)NativeInputApi.InputEventType.DevicesChanged) {
				Volatile.Read(ref _instance)?.OnNativeDevicesChanged();
				return;
			}

			// Drop input while the app window isn't focused or the game is paused, so background key presses
			// and menu navigation don't reach the game. Nothing else happens: what the game holds stays held.
			if (!_appFocused || _gamePaused) {
				return;
			}

			var instance = Volatile.Read(ref _instance);
			instance?.MarkInputEventActivity();
			if (evt.EventType == (int)NativeInputApi.InputEventType.Axis) {
				instance?.AxisInputReceived?.Invoke(evt);
				return;
			}

			// Forward action events to simulation thread via ring buffer.
			instance?._simulationThread?.EnqueueInputEvent(evt);
		}

		/// <summary>
		/// Refreshes native device metadata after a hotplug notification.
		/// </summary>
		/// <remarks>
		/// Called on the input polling thread. Rebuilding via <see cref="ListDevices"/>
		/// is safe here because the native listing takes its own lock and the id
		/// cache is swapped atomically.
		/// </remarks>
		private void OnNativeDevicesChanged()
		{
			try {
				ListDevices();
				Interlocked.Increment(ref _deviceRevision);
				DevicesChanged?.Invoke();
			} catch (Exception e) {
				Logger.Error(e, "{Prefix:l} [NativeInputManager] Failed to refresh devices after hotplug", LogPrefix);
			}
		}

		/// <summary>
		/// Updates the rolling input event-rate measurement.
		/// </summary>
		private void MarkInputEventActivity()
		{
			Interlocked.Increment(ref _inputEventsInWindow);

			var nowTicks = Stopwatch.GetTimestamp();
			var startTicks = Volatile.Read(ref _inputPerfWindowStartTicks);
			var elapsedSeconds = (nowTicks - startTicks) / (double)Stopwatch.Frequency;
			if (elapsedSeconds < PerfSampleWindowSeconds) {
				return;
			}

			if (Interlocked.CompareExchange(ref _inputPerfWindowStartTicks, nowTicks, startTicks) != startTicks) {
				return;
			}

			var eventsInWindow = Interlocked.Exchange(ref _inputEventsInWindow, 0);
			var rate = elapsedSeconds > 0.0 ? eventsInWindow / elapsedSeconds : 0.0;
			Volatile.Write(ref _actualEventRateHz, (float)rate);
		}

		#endregion

		#region Dispose

		/// <summary>
		/// Stops polling, shuts down native input, and releases the singleton
		/// instance.
		/// </summary>
		public void Dispose()
		{
			StopPolling();

			if (_initialized)
			{
				NativeInputApi.VpeInputShutdown();
				_initialized = false;
				_hasNativeGameplayGate = false;
				_hasNativeButtons = false;
				_hasNativeButtonStates = false;
				_hasNativeControlBindings = false;
				_hasNativeCaptureFilter = false;
			}

			_instance = null;
		}

		#endregion
	}

	/// <summary>
	/// Managed snapshot of one native input device and its axes.
	/// </summary>
	public sealed class NativeInputDeviceInfo
	{
		/// <summary>
		/// Creates a native input device snapshot.
		/// </summary>
		public NativeInputDeviceInfo(int deviceIndex, string id, string name, bool isConnected, IReadOnlyList<NativeInputAxisInfo> axes)
		{
			DeviceIndex = deviceIndex;
			Id = id;
			Name = name;
			IsConnected = isConnected;
			Axes = axes;
		}

		public int DeviceIndex { get; }
		public string Id { get; }
		public string Name { get; }
		public bool IsConnected { get; }
		public IReadOnlyList<NativeInputAxisInfo> Axes { get; }
	}

	/// <summary>
	/// Managed snapshot of one native input axis and its latest raw value.
	/// </summary>
	public readonly struct NativeInputAxisInfo
	{
		/// <summary>
		/// Creates a native input axis snapshot.
		/// </summary>
		public NativeInputAxisInfo(int axisId, string name, int usagePage, int usage, NativeInputApi.AxisKind kind, float rawValue, long timestampUsec)
		{
			AxisId = axisId;
			Name = name;
			UsagePage = usagePage;
			Usage = usage;
			Kind = kind;
			RawValue = rawValue;
			TimestampUsec = timestampUsec;
		}

		public int AxisId { get; }
		public string Name { get; }
		public int UsagePage { get; }
		public int Usage { get; }
		public NativeInputApi.AxisKind Kind { get; }
		public float RawValue { get; }
		public long TimestampUsec { get; }
	}
}
