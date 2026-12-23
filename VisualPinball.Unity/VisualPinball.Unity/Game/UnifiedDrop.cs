// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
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

using Unity.Collections;
using Unity.Mathematics;
using VisualPinball.Engine.Game;
using VisualPinball.Unity.Collections;

namespace VisualPinball.Unity
{
	// DropTargetSimple. The target is a prescribed vertical slide. Only the
	// down and waiting phases are non-solid. All times here are in VPE units.
	internal static class UnifiedDrop
	{
		internal static void Begin(ref PhysicsState state, ref NativeList<int2> moving, uint timeMsec)
		{
			moving.Clear();
			if (state.DropTargetStates.IsEmpty) return;
			using var it = state.DropTargetStates.GetEnumerator();
			while (it.MoveNext()) {
				ref var target = ref it.Current.Value;
				ref var a = ref target.Animation;
				a.TimeMsec = timeMsec;
				if (a.HitEvent) {
					var id = it.Current.Key;
					if (state.DropTargetStates.TryGetEntryIndex(id, out var entry)) {
						Hit(ref a, id, entry, ref moving);
					}
				} else if (a.MoveAnimation && !Waiting(in target)) {
					var id = it.Current.Key;
					if (state.DropTargetStates.TryGetEntryIndex(id, out var entry)) {
						moving.Add(new int2(id, entry));
					}
				}
			}
		}

		internal static void Hit(ref DropTargetAnimationState a, int id, int entry, ref NativeList<int2> moving)
		{
			a.HitEvent = false;
			if (!a.MoveAnimation) {
				if (a.IsDropped) return;
				moving.Add(new int2(id, entry));
			}
			a.MoveDown = a.MoveAnimation = true;
		}

		private static bool Waiting(in DropTargetState t)
			=> !t.Animation.MoveDown && t.Animation.TimeMsec - t.Animation.TimeStamp < t.Static.RaiseDelay;

		internal static bool Sample(in DropTargetState t, out float offset, out float speed)
		{
			offset = t.Animation.ZOffset;
			speed = 0;
			if (!t.Animation.MoveAnimation) return !t.Animation.IsDropped;
			if (Waiting(in t)) return false;
			speed = (t.Animation.MoveDown ? -10 : 10) * math.max(0, t.Static.Speed);
			return true;
		}

		internal static void Limit(ref PhysicsState state, ref NativeList<int2> moving, ref float dt)
		{
			for (var i = 0; i < moving.Length; i++) {
				ref var t = ref state.DropTargetStates.GetValueByEntryIndex(moving[i].y);
				var left = t.Animation.MoveDown ? t.Animation.DropDistance + t.Animation.ZOffset : -t.Animation.ZOffset;
				if (t.Static.Speed > 0 && left > 0) dt = math.min(dt, left / (10 * t.Static.Speed));
			}
		}

		internal static void Advance(ref PhysicsState state, ref NativeList<int2> moving, float dt)
		{
			for (var i = moving.Length - 1; i >= 0; i--) {
				var m = moving[i];
				ref var t = ref state.DropTargetStates.GetValueByEntryIndex(m.y);
				ref var a = ref t.Animation;
				var down = a.MoveDown;
				a.ZOffset += (down ? -10 : 10) * math.max(0, t.Static.Speed) * dt;
				if (down ? a.ZOffset > -a.DropDistance + 1e-5f : a.ZOffset < -1e-5f) continue;
				a.ZOffset = down ? -a.DropDistance : 0;
				a.MoveDown = a.MoveAnimation = false;
				a.IsDropped = down;
				a.TimeStamp = 0;
				moving.RemoveAtSwapBack(i);
				if (t.Static.UseHitEvent) {
					state.EventQueue.Enqueue(new EventData(down ? EventId.TargetEventsDropped : EventId.TargetEventsRaised, m.x));
				}
			}
		}
	}
}
