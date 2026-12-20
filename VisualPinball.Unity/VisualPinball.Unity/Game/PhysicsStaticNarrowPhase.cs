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

// ReSharper disable ForCanBeConvertedToForeach

using Unity.Collections;
using Unity.Mathematics;
using Unity.Profiling;

namespace VisualPinball.Unity
{
	public static class PhysicsStaticNarrowPhase
	{
		private static readonly ProfilerMarker PerfMarkerNarrowPhase = new("NarrowPhase");

		internal static void FindNextCollision(
			ref NativeColliders colliders,
			ref BallState ball,
			ref NativeParallelHashSet<int> overlappingColliders,
			ref NativeList<int> sortedColliders,
			ref NativeList<ContactBufferElement> contacts,
			ref PhysicsState state,
			ref PhysicsCounters counters
		)
		{
			PerfMarkerNarrowPhase.Begin();

			SortCandidates(ref colliders, ref overlappingColliders, ref sortedColliders, ref state);
			TestCandidates(ref colliders, ref ball, ref sortedColliders, ref contacts, ref state, ref counters);
			PerfMarkerNarrowPhase.End();
		}

		internal static void SortCandidates(ref NativeColliders colliders, ref NativeParallelHashSet<int> overlappingColliders,
			ref NativeList<int> sortedColliders, ref PhysicsState state, bool includeDisabled = false)
		{
			var capacity = overlappingColliders.Capacity;
			if (capacity == 0) {
				sortedColliders.Clear();
				return;
			}

			// Pre-size from Capacity (O(1), avoiding Count()'s per-thread free-list scan
			// and IsEmpty's extra bucket scan) so indexed writes never bump a shared
			// Allocator.Temp safety handle while the hash-set enumerator is live.
			sortedColliders.ResizeUninitialized(capacity);
			var activeCount = 0;
			using (var enumerator = overlappingColliders.GetEnumerator()) {
				while (enumerator.MoveNext()) {
					var candidateId = enumerator.Current;
					if (includeDisabled || state.IsColliderActive(ref colliders, candidateId)) {
						sortedColliders[activeCount++] = candidateId;
					}
				}
			}
			sortedColliders.ResizeUninitialized(activeCount);

			// Canonicalize candidate evaluation order by ColliderId before hit tests
			// can shorten CollisionEvent.HitTime, keeping impacts and positive-time
			// contacts invariant to octree subdivision and hash-bucket layout.
			if (activeCount > 1) {
				if (activeCount <= PhysicsDynamicBroadPhase.DirectLoopMaxBalls) {
					PhysicsDynamicBroadPhase.SortAscending(ref sortedColliders);
				} else {
					sortedColliders.Sort();
				}
			}
		}

		internal static void TestCandidates(ref NativeColliders colliders, ref BallState ball,
			ref NativeList<int> sortedColliders, ref NativeList<ContactBufferElement> contacts,
			ref PhysicsState state, ref PhysicsCounters counters)
		{
			for (var i = 0; i < sortedColliders.Length; i++) {
				var overlappingColliderId = sortedColliders[i];
				counters.CountHitTest(state.GetColliderType(ref colliders, overlappingColliderId));

				float newTime;
				var newCollEvent = new CollisionEventData();

				if (!colliders.IsTransformed(overlappingColliderId)) {

					ref var matrix = ref state.GetNonTransformableColliderMatrix(overlappingColliderId, ref colliders);
					var ballTransformed = ball;
					ballTransformed.Transform(math.inverse(matrix));

					// test in the collider's reference frame: a moving kinematic collider must
					// see the ball's relative velocity, otherwise a surface gaining on a slower
					// ball reads as "receding" and generates no events (the ball gets swallowed)
					ballTransformed.Velocity -= state.GetKinematicSurfaceVelocity(ref colliders, overlappingColliderId, ballTransformed.Position);

					newTime = state.HitTest(ref colliders, overlappingColliderId, ref ballTransformed, ref newCollEvent, ref contacts);

					if (newCollEvent.IsContact || IsValidHit(ref ball, newTime, overlappingColliderId, colliders.IsKinematic)) {
						// transform hit normal back to world space
						newCollEvent.Transform(matrix);
					}

				} else if (colliders.IsKinematic) {
					// same as above, for baked (fully transformed) kinematic colliders
					var ballRelative = ball;
					ballRelative.Velocity -= state.GetKinematicSurfaceVelocity(ref colliders, overlappingColliderId, ball.Position);
					newTime = state.HitTest(ref colliders, overlappingColliderId, ref ballRelative, ref newCollEvent, ref contacts);

				} else {
					newTime = state.HitTest(ref colliders, overlappingColliderId, ref ball, ref newCollEvent, ref contacts);
				}

				SaveCollisions(ref ball, ref newCollEvent, ref contacts, overlappingColliderId, newTime, colliders.IsKinematic, ref state, ref counters);
			}
		}

		internal static bool IsValidHit(ref BallState ball, float newTime, int colliderId, bool isKinematic)
		{
			ref var current = ref ball.CollisionEvent;
			if (!(newTime >= 0f) || Math.Sign(newTime) || !(newTime <= current.HitTime)) {
				return false;
			}
			if (newTime < current.HitTime) {
				return true;
			}
			if (!current.HasCollider()) {
				return true;
			}
			if (isKinematic != current.IsKinematic) {
				return isKinematic;
			}
			return colliderId < current.ColliderId;
		}

		private static void SaveCollisions(ref BallState ball, ref CollisionEventData newCollEvent,
			ref NativeList<ContactBufferElement> contacts, int colliderId, float newTime, bool isKinematic,
			ref PhysicsState state, ref PhysicsCounters counters)
		{
			if (newCollEvent.IsContact || IsValidHit(ref ball, newTime, colliderId, isKinematic)) { // todo why newCollEvent.IsContact? it's not in vpx source
				newCollEvent.SetCollider(colliderId, isKinematic);
				newCollEvent.HitTime = newTime;
				// diagnostics: every accepted hit, since a later one at the same time replaces the event
				counters.RecordHit(ref state, in ball, in newCollEvent);
				if (newCollEvent.IsContact) { // remember all contacts?
					contacts.Add(new ContactBufferElement(ball.Id, newCollEvent));

				} else { // if (validhit)
					ball.CollisionEvent = newCollEvent;
				}
			}
		}
	}
}
