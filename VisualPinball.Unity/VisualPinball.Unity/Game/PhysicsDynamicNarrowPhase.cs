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

using Unity.Collections;
using Unity.Profiling;
using VisualPinball.Unity.Collections;

namespace VisualPinball.Unity
{
	internal static class PhysicsDynamicNarrowPhase
	{
		private static readonly ProfilerMarker PerfMarkerDynamicNarrowPhase = new("DynamicNarrowPhase");

		internal static void FindNextCollision(ref BallState ball, ref NativeList<int> collidingBalls,
			ref NativeList<ContactBufferElement> contacts, ref PhysicsState state, ref PhysicsCounters counters)
		{
			// don't play with frozen balls
			if (ball.IsFrozen || collidingBalls.Length == 0) {
				return;
			}
			PerfMarkerDynamicNarrowPhase.Begin();

			ref var collEvent = ref ball.CollisionEvent;
			for (var i = 0; i < collidingBalls.Length; i++) {
				counters.BallTests++;
				var collidingBallId = collidingBalls[i];
				ref var collBall = ref state.Balls.GetValueByRef(collidingBallId);

				var newCollEvent = new CollisionEventData();
				var newTime = BallCollider.HitTest(ref newCollEvent, ref ball, in collBall, collEvent.HitTime);
				var validHit = newTime >= 0 && !Math.Sign(newTime) && newTime <= collEvent.HitTime;

				if (newCollEvent.IsContact || validHit) {
					newCollEvent.SetBallItem(collidingBallId);
					newCollEvent.HitTime = newTime;
					counters.RecordHit(ref state, in ball, in newCollEvent);
					if (newCollEvent.IsContact) {
						contacts.Add(new ContactBufferElement(ball.Id, newCollEvent));

					} else { // if (validhit)
						collEvent = newCollEvent;
					}
				}
			}
			PerfMarkerDynamicNarrowPhase.End();
		}
	}
}
