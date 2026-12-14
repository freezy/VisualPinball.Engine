// Visual Pinball Engine
// Copyright (C) 2023 freezy and VPE Team
// https://github.com/freezy/VisualPinball.Engine
//
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using VisualPinball.Unity.Simulation;
using InputAction = VisualPinball.Unity.Simulation.NativeInputApi.InputAction;

namespace VisualPinball.Unity
{
	// The simulation records an edge, then Unity consumes it on the first powered stroke.
	// The measurement ends at the transform, before GPU work and display presentation.
	internal static class InputLatencyTracker
	{
		private const long DisplayDurationUsec = 2_000_000;
		private static readonly object LockObj = new();
		private static PendingPress _left, _right;
		private static long _sumUsec, _lastMovementUsec;
		private static int _count;
		private static float _lastMs;
		private static bool _nativeClockAvailable = true;

		internal struct PendingPress
		{
			// A shot must still be held. Bound the match even for a held key that
			// never energized a coil (e.g. a press during attract mode).
			internal const long MaxLatencyUsec = 100_000;
			private readonly long _start, _dispatch;
			internal readonly InputAction Action;

			internal PendingPress(InputAction action, long start, long dispatch)
			{
				Action = action;
				_start = start;
				_dispatch = dispatch;
			}

			internal long Consume(long snapshot, long now)
			{
				if (_dispatch == 0 || snapshot < _dispatch) return 0;
				var elapsed = now - _start;
				this = default;
				return elapsed > 0 && elapsed <= MaxLatencyUsec ? elapsed : 0;
			}
		}

		internal static void Reset()
		{
			lock (LockObj) {
				_left = _right = default;
				_sumUsec = _lastMovementUsec = 0;
				_count = 0;
				_lastMs = 0;
				_nativeClockAvailable = true;
			}
		}

		internal static void RecordSwitchInputDispatched(string switchId, bool isClosed)
		{
			switch (switchId) {
				case "s_flipper_lower_left": RecordInputPolled(InputAction.LeftFlipper, isClosed, 0); break;
				case "s_flipper_upper_left": RecordInputPolled(InputAction.UpperLeftFlipper, isClosed, 0); break;
				case "s_flipper_lower_right": RecordInputPolled(InputAction.RightFlipper, isClosed, 0); break;
				case "s_flipper_upper_right": RecordInputPolled(InputAction.UpperRightFlipper, isClosed, 0); break;
			}
		}

		internal static void RecordInputPolled(InputAction action, bool pressed, long nativeTimestamp)
		{
			var left = action is InputAction.LeftFlipper or InputAction.UpperLeftFlipper;
			if (!left && action is not (InputAction.RightFlipper or InputAction.UpperRightFlipper)) return;

			lock (LockObj) {
				ref var pending = ref (left ? ref _left : ref _right);
				if (!pressed) {
					if (pending.Action == action) pending = default;
					return;
				}
				pending = default;
				// Subtract timestamps only within the same clock. The snapshot and
				// visual timestamps both use VpeClock, regardless of the native epoch.
				long pollAge = 0;
				if (nativeTimestamp > 0 && _nativeClockAvailable) {
					try {
						pollAge = NativeInputApi.VpeGetTimestampUsec() - nativeTimestamp;
						if (pollAge < 0 || pollAge > PendingPress.MaxLatencyUsec) return;
					} catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException || e is TypeLoadException) {
						_nativeClockAvailable = false;
					}
				}
				var now = VpeClock.NowUsec;
				pending = new PendingPress(action, now - pollAge, now);
			}
		}

		internal static void RecordFlipperVisualMovement(bool left, long snapshotUsec)
		{
			lock (LockObj) {
				var now = VpeClock.NowUsec;
				var elapsed = left ? _left.Consume(snapshotUsec, now) : _right.Consume(snapshotUsec, now);
				if (elapsed == 0) return;
				// The stats overlay may have been closed since the previous shot.
				if (now - _lastMovementUsec > DisplayDurationUsec) {
					_count = 0;
					_sumUsec = 0;
				}
				_sumUsec += elapsed;
				_count++;
				_lastMovementUsec = now;
			}
		}

		internal static float SampleFlipperLatencyMs()
		{
			lock (LockObj) {
				if (_count > 0) {
					_lastMs = _sumUsec / (1000f * _count);
					_sumUsec = 0;
					_count = 0;
				}
				return VpeClock.NowUsec - _lastMovementUsec <= DisplayDurationUsec ? _lastMs : 0;
			}
		}
	}
}
