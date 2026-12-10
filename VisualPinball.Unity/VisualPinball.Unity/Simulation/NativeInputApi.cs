// Visual Pinball Engine
// Copyright (C) 2023 freezy and VPE Team
// https://github.com/freezy/VisualPinball.Engine
//
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Runtime.InteropServices;
using System.Text;
using AOT;

namespace VisualPinball.Unity.Simulation
{
	/// <summary>
	/// P/Invoke wrapper for the VisualPinball.NativeInput polling library.
	/// </summary>
	/// <remarks>
	/// The enum values, packing, string buffer sizes, and protocol version must
	/// stay in lockstep with the native package. Managed code checks
	/// <see cref="ProtocolVersion"/> at startup so stale native plugins fail fast
	/// instead of silently misreading axis data.
	/// </remarks>
	public static class NativeInputApi
	{
		private const string DllName = "VisualPinball.NativeInput";

		/// <summary>
		/// Managed/native ABI version expected by this assembly.
		/// </summary>
		public const int ProtocolVersion = 2;

		/// <summary>Maximum UTF-8 bytes in a stable native device id.</summary>
		public const int DeviceIdSize = 260;

		/// <summary>Maximum UTF-8 bytes in a display device name.</summary>
		public const int DeviceNameSize = 128;

		/// <summary>Maximum UTF-8 bytes in an axis display name.</summary>
		public const int AxisNameSize = 32;
		public const int ButtonNameSize = 32;

		#region Enums

		/// <summary>
		/// Input action enum. Numeric values must match the native enum.
		/// </summary>
		public enum InputAction
		{
			LeftFlipper = 0,
			RightFlipper = 1,
			UpperLeftFlipper = 2,
			UpperRightFlipper = 3,
			LeftMagnasave = 4,
			RightMagnasave = 5,
			Start = 6,
			Plunge = 7,
			PlungerAnalog = 8,
			CoinInsert1 = 9,
			CoinInsert2 = 10,
			CoinInsert3 = 11,
			CoinInsert4 = 12,
			ExitGame = 13,
			SlamTilt = 14,
			LeftStagedFlipper = 15,
			RightStagedFlipper = 16,
			LeftNudge = 17,
			RightNudge = 18,
			CenterNudge = 19,
			Tilt = 20,
			ExtraBall = 21,
			Lockbar = 22,
			PauseGame = 23,
			CoinDoor = 24,
			Reset = 25,
			Service1 = 26,
			Service2 = 27,
			Service3 = 28,
			Service4 = 29,
			Service5 = 30,
			Service6 = 31,
			Service7 = 32,
			Service8 = 33,
		}

		/// <summary>
		/// Native input binding type. Numeric values must match the native enum.
		/// </summary>
		public enum BindingType
		{
			Keyboard = 0,
			Gamepad = 1,
			Mouse = 2,
		}

		/// <summary>
		/// Native event payload type. Numeric values must match the native enum.
		/// </summary>
		public enum InputEventType
		{
			Action = 0,
			Axis = 1,
			DevicesChanged = 2,
		}

		/// <summary>
		/// Physical meaning reported for an analog axis by native input.
		/// </summary>
		public enum AxisKind
		{
			Position = 0,
			Velocity = 1,
			Acceleration = 2,
		}

		/// <summary>
		/// Key codes used by native keyboard bindings. Values are Windows virtual
		/// key codes.
		/// </summary>
		public enum KeyCode
		{
			LShift = 0xA0,
			RShift = 0xA1,
			LControl = 0xA2,
			RControl = 0xA3,
			LAlt = 0xA4,
			RAlt = 0xA5,

			Escape = 0x1B,
			Space = 0x20,
			PageUp = 0x21,
			PageDown = 0x22,
			End = 0x23,
			Home = 0x24,
			Return = 0x0D,

			F1 = 0x70,
			F2 = 0x71,
			F3 = 0x72,
			F4 = 0x73,
			F5 = 0x74,
			F6 = 0x75,
			F7 = 0x76,
			F8 = 0x77,
			F9 = 0x78,
			F10 = 0x79,
			F11 = 0x7A,
			F12 = 0x7B,

			D0 = 0x30,
			D1 = 0x31,
			Num1 = 0x31, // alias for top-row '1'
			D2 = 0x32,
			D3 = 0x33,
			D4 = 0x34,
			D5 = 0x35,
			Num5 = 0x35, // alias for top-row '5'
			D6 = 0x36,
			D7 = 0x37,
			D8 = 0x38,
			D9 = 0x39,

			O = 0x4F,
			P = 0x50,
			T = 0x54,
			Y = 0x59,
			Z = 0x5A,
			Numpad1 = 0x61,

			A = 0x41,
			B = 0x42,
			S = 0x53,
			D = 0x44,
			W = 0x57,

			Minus = 0xBD,  // VK_OEM_MINUS
			Slash = 0xBF,  // VK_OEM_2
			Quote = 0xDE,  // VK_OEM_7
			Oem3 = 0xC0,   // VK_OEM_3 (layout dependent)
		}

		#endregion

		#region Structures

		/// <summary>
		/// Input event structure. Layout must match the native struct exactly.
		/// </summary>
		[StructLayout(LayoutKind.Sequential, Pack = 4)]
		public struct InputEvent
		{
			public long TimestampUsec;
			public int EventType; // InputEventType
			public int Action;  // InputAction
			public int DeviceIndex;
			public int AxisId;
			public float Value;
			private int _padding;
		}

		/// <summary>
		/// Input binding structure. Layout must match the native struct exactly.
		/// </summary>
		[StructLayout(LayoutKind.Sequential, Pack = 4)]
		public struct InputBinding
		{
			public int Action;      // InputAction
			public int BindingType; // BindingType
			public int KeyCode;     // KeyCode or button index
			private int _padding;
		}

		[StructLayout(LayoutKind.Sequential, Pack = 4)]
		public struct InputButtonBinding
		{
			public int Action;
			public int ButtonId;

			[MarshalAs(UnmanagedType.ByValArray, SizeConst = DeviceIdSize)]
			private byte[] _deviceId;

			public string DeviceId => DecodeUtf8(_deviceId);

			public static bool TryCreate(InputAction action, int buttonId, string deviceId, out InputButtonBinding binding)
			{
				binding = default;
				if (buttonId < 0 || !TryEncodeDeviceId(deviceId, out var bytes)) return false;
				binding = new InputButtonBinding { Action = (int)action, ButtonId = buttonId, _deviceId = bytes };
				return true;
			}
		}

		public enum InputControlKind { Button, AxisAbove, AxisBelow }

		/// <summary>
		/// The kinds of control a capture takes. Numeric values must match the native flags.
		/// </summary>
		[Flags]
		public enum InputCaptureKinds
		{
			Buttons = 1,
			Axes = 2,
			All = Buttons | Axes,
		}

		/// <summary>
		/// The controls a capture is for: of which kinds, and on which device. A control it doesn't take can't
		/// become part of the capture, so an axis that moves first can't stand in the way of a button.
		/// </summary>
		public readonly struct InputCaptureFilter
		{
			public readonly InputCaptureKinds Kinds;

			/// <summary>Stable id of the only device to capture from. Null or empty captures from all of them.</summary>
			public readonly string DeviceId;

			public InputCaptureFilter(InputCaptureKinds kinds, string deviceId = null)
			{
				Kinds = kinds;
				DeviceId = deviceId;
			}

			public bool TakesKind(InputControlKind kind) =>
				(Kinds & (kind == InputControlKind.Button ? InputCaptureKinds.Buttons : InputCaptureKinds.Axes)) != 0;

			public bool TakesDevice(string deviceId) => string.IsNullOrEmpty(DeviceId) || DeviceId == deviceId;

			public bool Takes(InputControlBinding control) => TakesKind(control.Kind) && TakesDevice(control.DeviceId);
		}

		[StructLayout(LayoutKind.Sequential, Pack = 4)]
		public struct InputControlBinding
		{
			public int Action;
			public int Group;
			public InputControlKind Kind;
			public int ControlId;
			public float Threshold;

			[MarshalAs(UnmanagedType.ByValArray, SizeConst = DeviceIdSize)]
			private byte[] _deviceId;

			public string DeviceId => DecodeUtf8(_deviceId);

			public static bool TryCreate(InputAction action, int group, InputControlKind kind, int controlId,
				float threshold, string deviceId, out InputControlBinding binding)
			{
				binding = default;
				var validDirection = kind switch {
					InputControlKind.Button => true,
					InputControlKind.AxisAbove => threshold > 0f,
					InputControlKind.AxisBelow => threshold < 0f,
					_ => false
				};
				if (group < 0 || controlId < 0 || !validDirection
					|| !float.IsFinite(threshold) || threshold is < -1f or > 1f || !TryEncodeDeviceId(deviceId, out var bytes)) return false;
				binding = new InputControlBinding {
					Action = (int)action, Group = group, Kind = kind, ControlId = controlId, Threshold = threshold, _deviceId = bytes
				};
				return true;
			}
		}

		private static bool TryEncodeDeviceId(string deviceId, out byte[] bytes)
		{
			bytes = null;
			if (string.IsNullOrEmpty(deviceId) || deviceId.IndexOf('\0') >= 0
				|| Encoding.UTF8.GetByteCount(deviceId) >= DeviceIdSize) return false;
			bytes = new byte[DeviceIdSize];
			Encoding.UTF8.GetBytes(deviceId, 0, deviceId.Length, bytes, 0);
			return true;
		}

		[StructLayout(LayoutKind.Sequential, Pack = 4)]
		public struct InputButtonInfo
		{
			public int ButtonId;
			public int IsPressed;

			[MarshalAs(UnmanagedType.ByValArray, SizeConst = ButtonNameSize)]
			private byte[] _name;

			public string Name => DecodeUtf8(_name);
		}

		// Same native layout as InputButtonInfo, without marshaling the name for each poll.
		[StructLayout(LayoutKind.Sequential, Pack = 4, Size = 2 * sizeof(int) + ButtonNameSize)]
		public struct InputButtonState
		{
			public int ButtonId;
			public int IsPressed;
		}

		/// <summary>
		/// Native device metadata returned by enumeration.
		/// </summary>
		/// <remarks>
		/// The native side fills the string fields with UTF-8; decode them manually,
		/// since <c>ByValTStr</c> would use the system ANSI codepage and garble
		/// non-ASCII device names.
		/// </remarks>
		[StructLayout(LayoutKind.Sequential, Pack = 4)]
		public struct InputDeviceInfo
		{
			public int DeviceIndex;
			public int AxisCount;
			public int IsConnected;
			private int _padding;

			[MarshalAs(UnmanagedType.ByValArray, SizeConst = DeviceIdSize)]
			private byte[] _stableId;

			[MarshalAs(UnmanagedType.ByValArray, SizeConst = DeviceNameSize)]
			private byte[] _displayName;

			public string StableId => DecodeUtf8(_stableId);
			public string DisplayName => DecodeUtf8(_displayName);
		}

		/// <summary>
		/// Native axis metadata and latest raw value for one device axis.
		/// </summary>
		[StructLayout(LayoutKind.Sequential, Pack = 4)]
		public struct InputAxisInfo
		{
			public int AxisId;
			public int UsagePage;
			public int Usage;
			public int Kind;
			public float RawValue;
			private int _padding;
			public long TimestampUsec;

			[MarshalAs(UnmanagedType.ByValArray, SizeConst = AxisNameSize)]
			private byte[] _name;

			public string Name => DecodeUtf8(_name);
		}

		/// <summary>
		/// Decodes a native null-terminated UTF-8 byte buffer.
		/// </summary>
		private static string DecodeUtf8(byte[] bytes)
		{
			if (bytes == null) {
				return string.Empty;
			}
			var length = Array.IndexOf(bytes, (byte)0);
			if (length < 0) {
				length = bytes.Length;
			}
			return length == 0 ? string.Empty : System.Text.Encoding.UTF8.GetString(bytes, 0, length);
		}

		#endregion

		#region Delegates

		/// <summary>
		/// Callback for input events. Invoked on the native input polling thread.
		/// </summary>
		[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
		public delegate void InputEventCallback(ref InputEvent evt, IntPtr userData);

		#endregion

		#region Native Functions

		/// <summary>
		/// Initializes the native input subsystem.
		/// </summary>
		[DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
		public static extern int VpeInputInit();

		/// <summary>
		/// Returns the native ABI protocol version.
		/// </summary>
		[DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
		public static extern int VpeInputGetProtocolVersion();

		/// <summary>
		/// Shuts down native input and releases native resources.
		/// </summary>
		[DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
		public static extern void VpeInputShutdown();

		/// <summary>
		/// Replaces the native action binding table.
		/// </summary>
		[DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
		public static extern void VpeInputSetBindings(InputBinding[] bindings, int count);

		[DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
		internal static extern void VpeInputSetGameplayInputEnabled(int enabled);

		/// <summary>
		/// Starts native polling and dispatches events through the supplied callback.
		/// </summary>
		[DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
		public static extern int VpeInputStartPolling(InputEventCallback callback, IntPtr userData, int pollIntervalUs);

		/// <summary>
		/// Stops native polling.
		/// </summary>
		[DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
		public static extern void VpeInputStopPolling();

		/// <summary>
		/// Enumerates connected native input devices.
		/// </summary>
		[DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
		public static extern int VpeInputListDevices([Out] InputDeviceInfo[] devices, int maxDevices);

		/// <summary>
		/// Enumerates axes for one native input device.
		/// </summary>
		[DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
		public static extern int VpeInputListDeviceAxes(int deviceIndex, [Out] InputAxisInfo[] axes, int maxAxes);

		[DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
		public static extern int VpeInputListDeviceButtons(int deviceIndex, [Out] InputButtonInfo[] buttons, int maxButtons);

		[DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
		public static extern int VpeInputReadDeviceButtons(int deviceIndex, [Out] InputButtonState[] buttons, int maxButtons);

		[DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
		public static extern void VpeInputSetButtonBindings([In] InputButtonBinding[] bindings, int count);

		[DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
		public static extern void VpeInputSetControlBindings([In] InputControlBinding[] controls, int count);

		[DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
		public static extern void VpeInputStartControlCapture(int mode);

		[DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
		public static extern int VpeInputReadControlCapture([Out] InputControlBinding[] controls, int maxControls);

		/// <summary>
		/// Starts a capture for the kinds of control in <paramref name="kinds"/> (<see cref="InputCaptureKinds"/>)
		/// on one device. <paramref name="deviceId"/> is its null-terminated UTF-8 stable id, or null for all devices.
		/// </summary>
		[DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
		public static extern void VpeInputStartFilteredControlCapture(int mode, int kinds, byte[] deviceId);

		/// <summary>
		/// Copies the controls a running capture holds so far, which are captured once all of them are released,
		/// and returns their number. Zero when no capture is running.
		/// </summary>
		[DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
		public static extern int VpeInputReadControlCapturePending([Out] InputControlBinding[] controls, int maxControls);

		/// <summary>
		/// Counts the controls that became active since the last capture started without being captured, and copies
		/// the latest of them into the first element of <paramref name="control"/> when it is non-null.
		/// </summary>
		[DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
		public static extern int VpeInputReadControlCaptureIgnored([Out] InputControlBinding[] control);

		/// <summary>
		/// Returns the native high-resolution timestamp in microseconds.
		/// </summary>
		[DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
		public static extern long VpeGetTimestampUsec();

		/// <summary>
		/// Lets the native plugin raise priority for the polling thread.
		/// </summary>
		[DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
		public static extern void VpeSetThreadPriority();

		#endregion
	}
}
