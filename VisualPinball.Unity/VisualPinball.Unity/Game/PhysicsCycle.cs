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
using NativeTrees;
using Unity.Collections;
using Unity.Mathematics;
using Unity.Profiling;
using VisualPinball.Engine.Common;
using VisualPinball.Engine.VPT;
using VisualPinball.Unity.Collections;

namespace VisualPinball.Unity
{
	/// <summary>
	/// Per-update work counters of the physics cycle, for diagnostics. Reset at
	/// the start of every <see cref="PhysicsUpdate.Execute"/>.
	/// </summary>
	public struct PhysicsCounters
	{
		/// <summary>Inner cycle iterations (hit-time sub steps) across all ticks of the update.</summary>
		public int Iterations;
		/// <summary>Static and kinematic collider hit tests.</summary>
		public int HitTests;
		/// <summary>Ball-ball hit tests.</summary>
		public int BallTests;
		/// <summary>Contacts handed to the contact solver.</summary>
		public int Contacts;
		/// <summary>Octree objects visited (bounds tests) by the static and kinematic broad phases.</summary>
		public int BroadPhaseVisits;
		/// <summary>Most collider hit tests one ball needed in one iteration.</summary>
		public int MaxBallHitTests;
		public int MaxBallId;
		public float3 MaxBallPosition;
		public int Triangle;
		public int Line3D;
		public int Line;
		public int Point;
		public int Plane;
		public int Circle;
		public int Flipper;
		public int Other;
		/// <summary>Most negative hit distance (deepest penetration) reported by any hit or contact in the update.</summary>
		public float DeepestHitDistance;
		public int DeepestHitColliderId;
		public int DeepestHitItemId;
		public int DeepestHitType;
		public int DeepestHitIsContact;
		public int DeepestHitBallId;
		public float3 DeepestHitNormal;
		public float3 DeepestHitBallPosition;
		public float3 DeepestHitBallVelocity;

		internal void RecordHit(ref PhysicsState state, in BallState ball, in CollisionEventData collEvent)
		{
			if (collEvent.HitDistance >= DeepestHitDistance) {
				return;
			}
			DeepestHitDistance = collEvent.HitDistance;
			DeepestHitColliderId = collEvent.ColliderId;
			DeepestHitIsContact = collEvent.IsContact ? 1 : 0;
			DeepestHitBallId = ball.Id;
			DeepestHitNormal = collEvent.HitNormal;
			DeepestHitBallPosition = ball.Position;
			DeepestHitBallVelocity = ball.Velocity;
			if (collEvent.ColliderId >= 0) {
				ref var colliders = ref (collEvent.IsKinematic ? ref state.KinematicColliders : ref state.Colliders);
				ref var header = ref state.GetColliderHeader(ref colliders, collEvent.ColliderId);
				DeepestHitItemId = header.ItemId;
				DeepestHitType = (int)header.Type;
			} else {
				DeepestHitItemId = collEvent.BallId;
				DeepestHitType = -1;
			}
		}

		internal void CountHitTest(ColliderType type)
		{
			HitTests++;
			switch (type) {
				case ColliderType.Triangle: Triangle++; break;
				case ColliderType.Line3D: Line3D++; break;
				case ColliderType.Line:
				case ColliderType.LineZ:
				case ColliderType.LineSlingShot: Line++; break;
				case ColliderType.Point: Point++; break;
				case ColliderType.Plane: Plane++; break;
				case ColliderType.Circle:
				case ColliderType.Bumper:
				case ColliderType.KickerCircle:
				case ColliderType.TriggerCircle: Circle++; break;
				case ColliderType.Flipper: Flipper++; break;
				default: Other++; break;
			}
		}
	}

	public partial struct PhysicsCycle : IDisposable
	{
		private NativeList<ContactBufferElement> _contacts;
		private NativeList<BallBroadPhaseBounds> _ballBounds;
		private NativeList<int> _overlappingBalls;
		private NativeList<int> _sortedColliders;
		private NativeList<RollingCandidate> _rollingCandidates;
		private static readonly ProfilerMarker PerfMarker = new("PhysicsCycle");
		private static readonly ProfilerMarker PerfMarkerDisplacement = new("Displacement");
		private static readonly ProfilerMarker PerfMarkerCollision = new("Collision");
		private static readonly ProfilerMarker PerfMarkerContacts = new("Contacts");
		internal int DynamicBroadPhasePrepareCount { get; private set; }
		internal PhysicsCounters Counters;

		public PhysicsCycle(Allocator a) : this(a, false) { }

		public PhysicsCycle(Allocator a, bool useUnifiedPhysics)
		{
			_unified = useUnifiedPhysics ? new UnifiedWorkspace(a) : default;
			_contacts = new NativeList<ContactBufferElement>(a);
			_ballBounds = new NativeList<BallBroadPhaseBounds>(0, a);
			_overlappingBalls = new NativeList<int>(0, a);
			_sortedColliders = new NativeList<int>(0, a);
			_rollingCandidates = new NativeList<RollingCandidate>(RollingPhysics.MaxCandidates, a);
			DynamicBroadPhasePrepareCount = 0;
			Counters = default;
		}

		internal void Simulate(ref PhysicsState state, ref NativeParallelHashSet<int> overlappingColliders, ref NativeOctree<int> kinematicOctree, float dTime, ulong physicsTimeUsec = 0)
		{
			PerfMarker.Begin();
			state.UseUnifiedPhysics = UseUnifiedPhysics;
			if (state.UseUnifiedPhysics) {
				SimulateUnified(ref state, ref overlappingColliders, ref kinematicOctree, dTime, physicsTimeUsec);
				PerfMarker.End();
				return;
			}
			var staticCounts = PhysicsConstants.StaticCnts;
			var rollingTime = physicsTimeUsec / 1000000.0;

			var hasMultipleActiveBalls = PhysicsDynamicBroadPhase.HasMultipleActiveBalls(ref state.Balls);

			while (dTime > 0) {
				Counters.Iterations++;

				var hitTime = dTime;       // begin time search from now ...  until delta ends
				var mechanismStopTime = -1f;
				var springHingeHitTime = -1f;

				ApplyFlipperTime(ref hitTime, ref mechanismStopTime, ref state);
				ApplySpringHingeTime(ref hitTime, ref mechanismStopTime, ref state);

				// clear contacts
				_contacts.Clear();

				var checkDynamicBroadPhase = false;
				if (hasMultipleActiveBalls) {
					// ApplyStaticTime can raise hitTime up to PhysicsConstants.StaticTime once
					// staticCounts is exhausted mid-loop, so prepare candidate bounds over the
					// widest horizon any ball query in this iteration can search.
					var dynamicPrepareTime = math.max(hitTime, PhysicsConstants.StaticTime);
					PhysicsDynamicBroadPhase.Prepare(ref state.Balls, dynamicPrepareTime, ref _ballBounds);
					DynamicBroadPhasePrepareCount++;
					if (_ballBounds.Length > 1) {
						checkDynamicBroadPhase = true;
					} else {
						hasMultipleActiveBalls = false;
					}
				}

				using (var enumerator = state.Balls.GetEnumerator()) {
					while (enumerator.MoveNext()) {
						ref var ball = ref enumerator.Current.Value;

						if (ball.IsFrozen) {
							continue;
						}

						// init contacts and event
						ball.CollisionEvent.ClearCollider(hitTime); // search upto current hit time

						// hit testing (overlappingColliders is cleared in broad phase); the
						// broad phase covers the same time window the narrow phase searches
						var hitTestsBefore = Counters.HitTests;
						PhysicsStaticBroadPhase.FindOverlaps(in state.Octree, in ball, ref overlappingColliders, hitTime, ref Counters);
						PhysicsStaticNarrowPhase.FindNextCollision(ref state.Colliders, ref ball, ref overlappingColliders, ref _sortedColliders, ref _contacts, ref state, ref Counters);

						if (state.KinematicColliders.Length > 0) {
							PhysicsStaticBroadPhase.FindOverlaps(in kinematicOctree, in ball, ref overlappingColliders, hitTime, ref Counters);
							PhysicsStaticBroadPhase.FindMovingKinematicOverlaps(ref state, in ball, ref overlappingColliders, hitTime);
							PhysicsStaticNarrowPhase.FindNextCollision(ref state.KinematicColliders, ref ball, ref overlappingColliders, ref _sortedColliders, ref _contacts, ref state, ref Counters);
						}
						RecordSpringHingeHitTime(ref springHingeHitTime, in ball, ref state);

						// no negative time allowed
						if (ball.CollisionEvent.HitTime < 0) {
							ball.CollisionEvent.ClearCollider();
						}

						if (checkDynamicBroadPhase) {
							PhysicsDynamicBroadPhase.FindOverlaps(in _ballBounds, in ball, hitTime, ref _overlappingBalls);
							if (_overlappingBalls.Length > 0) {
								PhysicsDynamicNarrowPhase.FindNextCollision(ref ball, ref _overlappingBalls, ref _contacts, ref state, ref Counters);
							}
						}

						var ballHitTests = Counters.HitTests - hitTestsBefore;
						if (ballHitTests > Counters.MaxBallHitTests) {
							Counters.MaxBallHitTests = ballHitTests;
							Counters.MaxBallId = ball.Id;
							Counters.MaxBallPosition = ball.Position;
						}

						// apply static time
						ApplyStaticTime(ref hitTime, ref staticCounts, in ball);
					}
				}
				ClampToMechanismStop(ref hitTime, mechanismStopTime);
				ClampToSpringHingeHit(ref hitTime, springHingeHitTime);
				PruneContactsAfterHitTime(ref _contacts, hitTime);
				Counters.Contacts += _contacts.Length;

				#region Displacement
				PerfMarkerDisplacement.Begin();

				AdvanceBodies(ref state, hitTime);
				PerfMarkerDisplacement.End();
				#endregion

				// collision
				PerfMarkerCollision.Begin();
				var ballContactCount = SortBallContactsFirst(ref _contacts);
				using (var enumerator = state.Balls.GetEnumerator()) {
					while (enumerator.MoveNext()) {
						ref var ball = ref enumerator.Current.Value;

						// dynamic collision (ball/ball)
						PhysicsDynamicCollision.Collide(hitTime, ref ball, ref state);

						// static & kinematic collision
						var staticHit = ball.CollisionEvent;
						var velocityBeforeHit = ball.Velocity;
						PhysicsStaticCollision.Collide(hitTime, ref ball, ref state);
						if (ballContactCount > 0) {
							RecordBallSupportImpact(ball.Id, in staticHit, ball.Velocity - velocityBeforeHit,
								ref state, ballContactCount, hitTime);
						}
					}
				}
				PerfMarkerCollision.End();

				// handle contacts
				PerfMarkerContacts.Begin();
				PrepareContacts(ref state);
				MarkBackedBallContacts(ref state, ballContactCount);
				for (var i = 0; i < _contacts.Length; i++) {
					ref var contact = ref _contacts.GetElementAsRef(i);
					if (contact.IsDuplicate) {
						continue;
					}
					ref var ball = ref state.Balls.GetValueByRef(contact.BallId);
					if (ball.IsFrozen) {
						// captured by a kicker in this very collision phase: the contact was found
						// where the ball was before, its recovery would move it out of the kicker
						continue;
					}
					if (i < ballContactCount) {
						ResolveBallContact(i, ballContactCount, ref ball, ref state, hitTime);
						continue;
					}
					var velocityBefore = ball.Velocity;
					var angularMomentumBefore = ball.AngularMomentum;
					ColliderType colliderType;
					if (contact.CollEvent.IsKinematic) {
						colliderType = state.GetColliderType(ref state.KinematicColliders, contact.CollEvent.ColliderId);
						ContactPhysics.Update(ref contact, ref ball, ref state, ref state.KinematicColliders, hitTime);
					} else {
						colliderType = contact.CollEvent.ColliderId >= 0
							? state.GetColliderType(ref state.Colliders, contact.CollEvent.ColliderId)
							: ColliderType.None;
						ContactPhysics.Update(ref contact, ref ball, ref state, ref state.Colliders, hitTime);
					}
					// A spring hinge solves its contact along a normal it recomputes after the
					// displacement, so the hit normal can't split its response into normal and
					// friction parts: passing it on would turn its normal impulse into slip.
					if (colliderType != ColliderType.SpringHinge) {
						PassOn(ref _contacts, i, ball.Velocity - velocityBefore,
							ball.AngularMomentum - angularMomentumBefore, colliderType != ColliderType.Flipper);
					}
				}
				PerfMarkerContacts.End();

				rollingTime += hitTime * PhysicsConstants.DefaultStepTime / 1000000.0;
				RollingPhysics.Observe(ref state, ref _contacts, ref _rollingCandidates, hitTime, rollingTime);

				// clear contacts
				_contacts.Clear();

				using (var enumerator = state.Balls.GetEnumerator()) {
					while (enumerator.MoveNext()) {
						ApplyBallSpinCorrection(ref enumerator.Current.Value);
					}
				}

				dTime -= hitTime;

				state.SwapBallCollisionHandling = !state.SwapBallCollisionHandling;
			}

			PerfMarker.End();
		}

		private static void AdvanceBodies(ref PhysicsState state, float hitTime)
		{
			// balls
			using (var enumerator = state.Balls.GetEnumerator()) {
				while (enumerator.MoveNext()) {
					BallDisplacementPhysics.UpdateDisplacements(ref enumerator.Current.Value, hitTime); // use static method instead of member
				}
			}
			AdvanceMechanisms(ref state, hitTime);
		}

		private static void AdvanceMechanisms(ref PhysicsState state, float hitTime)
		{
			// flippers
			if (!state.UseUnifiedPhysics) {
				using var enumerator = state.FlipperStates.GetEnumerator();
				while (enumerator.MoveNext()) {
					ref var flipperState = ref enumerator.Current.Value;
					FlipperDisplacementPhysics.UpdateDisplacement(enumerator.Current.Key, ref flipperState.Movement,
						ref flipperState.Tricks, in flipperState.Static, hitTime, ref state.EventQueue);
				}
			}
			// gates
			using (var enumerator = state.GateStates.GetEnumerator()) {
				while (enumerator.MoveNext()) {
					ref var gateState = ref enumerator.Current.Value;
					if (state.UseUnifiedPhysics && gateState.Hinge.Ready && !gateState.Movement.IsLifting && !gateState.Movement.ForcedMove) {
						ref var m = ref gateState.Movement;
						gateState.Hinge.Advance(ref state, enumerator.Current.Key, ref m.Angle, ref m.AngleSpeed,
							gateState.Static.TwoWay ? -gateState.Static.AngleMax : gateState.Static.AngleMin, gateState.Static.AngleMax, hitTime, gateState.Static.TwoWay);
						continue;
					}
					GateDisplacementPhysics.UpdateDisplacement(enumerator.Current.Key, ref gateState.Movement, in gateState.Static,
						hitTime, ref state.EventQueue);
				}
			}
			// plunger
			using (var enumerator = state.PlungerStates.GetEnumerator()) {
				while (enumerator.MoveNext()) {
					ref var plungerState = ref enumerator.Current.Value;
					ref var plungerCollider = ref state.Colliders.Plunger(plungerState.Static.ColliderId);
					PlungerDisplacementPhysics.UpdateDisplacement(enumerator.Current.Key, ref plungerState.Movement, ref plungerCollider,
						in plungerState.Static, hitTime, ref state.EventQueue, state.UseUnifiedPhysics && UnifiedPlunger.Released(in plungerState));
				}
			}
			// spinners
			using (var enumerator = state.SpinnerStates.GetEnumerator()) {
				while (enumerator.MoveNext()) {
					ref var spinnerState = ref enumerator.Current.Value;
					if (state.UseUnifiedPhysics && spinnerState.Hinge.Ready) {
						ref var m = ref spinnerState.Movement;
						spinnerState.Hinge.Advance(ref state, enumerator.Current.Key, ref m.Angle, ref m.AngleSpeed,
							spinnerState.Static.AngleMin, spinnerState.Static.AngleMax, hitTime);
						continue;
					}
					SpinnerDisplacementPhysics.UpdateDisplacement(enumerator.Current.Key, ref spinnerState.Movement, in spinnerState.Static,
						hitTime, ref state.EventQueue);
				}
			}
			// spring hinges
			using (var enumerator = state.SpringHingeStates.GetEnumerator()) {
				while (enumerator.MoveNext()) {
					ref var hingeState = ref enumerator.Current.Value;
					SpringHingeDisplacementPhysics.UpdateDisplacement(ref hingeState, hitTime);
				}
			}
		}

		internal void ResetCounters()
		{
			DynamicBroadPhasePrepareCount = 0;
			Counters = default;
			Counters.DeepestHitDistance = float.MaxValue;
		}

		internal static void ApplyBallSpinCorrection(ref BallState ball)
		{
			if (ball.AttachedMagnetId == 0) {
				BallSpinHackPhysics.Update(ref ball);
			}
		}

		private void PrepareContacts(ref PhysicsState state)
		{
			for (var i = 0; i < _contacts.Length; i++) {
				ref var contact = ref _contacts.GetElementAsRef(i);
				ref var ball = ref state.Balls.GetValueByRef(contact.BallId);
				contact.FrictionVelocity = ball.Velocity;
				contact.FrictionAngularMomentum = ball.AngularMomentum;
				contact.FrictionAcceleration = state.Env.Gravity + ball.ExternalAcceleration;
				contact.PriorContactVelocity = float3.zero;
				contact.IsDuplicate = false;
			}

			for (var i = 0; i < _contacts.Length; i++) {
				ref var contact = ref _contacts.GetElementAsRef(i);
				contact.IsDuplicate = IsDuplicateContact(i, ref state);
			}

			for (var i = 0; i < _contacts.Length; i++) {
				ref var contact = ref _contacts.GetElementAsRef(i);
				if (contact.IsDuplicate) {
					continue;
				}
				var frictionAcceleration = contact.FrictionAcceleration;
				// Project the load against the other active contact half-spaces. Reusing
				// the running remainder is exact for orthogonal contacts and converges for
				// wedges; using the original acceleration for every normal double-counts
				// support at oblique multi-contact corners.
				for (var pass = 0; pass < 8; pass++) {
					var removedSupport = false;
					for (var j = 0; j < _contacts.Length; j++) {
						if (i == j) {
							continue;
						}
						var other = _contacts[j];
						if (other.IsDuplicate || other.BallId != contact.BallId || other.CollEvent.ColliderId < 0) {
							continue;
						}
						var normal = GetContactNormalInPlayfield(in other, ref state);
						var supported = ContactPhysics.SupportedAcceleration(in frictionAcceleration, in normal);
						if (math.lengthsq(supported) <= 1e-10f) {
							continue;
						}
						frictionAcceleration -= supported;
						removedSupport = true;
					}
					if (!removedSupport) {
						break;
					}
				}
				contact.FrictionAcceleration = frictionAcceleration;
			}
		}

		private void ResolveBallContact(int index, int ballContactCount, ref BallState ball,
			ref PhysicsState state, float hitTime)
		{
			var contact = _contacts[index];
			ref var other = ref state.Balls.GetValueByRef(contact.CollEvent.BallId);
			var reverseIndex = -1;
			for (var i = index + 1; i < ballContactCount; i++) {
				if (_contacts[i].BallId == other.Id && _contacts[i].CollEvent.BallId == ball.Id) {
					reverseIndex = i;
					break;
				}
			}

			// Both balls report the same contact. Apply the free pair's impulse once, and
			// pass each ball's change on to its later static contacts.
			var velocityBefore = ball.Velocity;
			var angularBefore = ball.AngularMomentum;
			var otherVelocityBefore = other.Velocity;
			var otherAngularBefore = other.AngularMomentum;
			if (other.IsFrozen || contact.HasBackingSupport
			                   || reverseIndex >= 0 && _contacts[reverseIndex].HasBackingSupport) {
				BallCollider.HandleSupportedBallContact(ref ball, in other, in contact.CollEvent,
					hitTime, in state.Env.Gravity, in contact.FrictionAcceleration);
				if (!other.IsFrozen && reverseIndex >= 0) {
					var reverse = _contacts[reverseIndex];
					BallCollider.HandleSupportedBallContact(ref other, in ball, in reverse.CollEvent,
						hitTime, in state.Env.Gravity, in reverse.FrictionAcceleration);
				}
			} else {
				BallCollider.HandleFreeBallContact(ref ball, ref other, in contact.CollEvent);
			}
			PassOn(ref _contacts, index, ball.Velocity - velocityBefore, ball.AngularMomentum - angularBefore, true);
			if (reverseIndex >= 0) {
				_contacts.GetElementAsRef(reverseIndex).IsDuplicate = true;
			}
			if (!other.IsFrozen) {
				PassOn(ref _contacts, index, other.Velocity - otherVelocityBefore,
					other.AngularMomentum - otherAngularBefore, true, otherBall: true);
			}
		}

		private void RecordBallSupportImpact(int ballId, in CollisionEventData hit, in float3 velocityChange,
			ref PhysicsState state, int ballContactCount, float hitTime)
		{
			// The collision handler clears the hit. Save its support direction for the
			// ball contacts, but only if the collision actually gave a normal response.
			if (hit.ColliderId < 0 || hit.HitTime > hitTime || hit.HitDistance > PhysicsConstants.PhysTouch
			    || math.dot(velocityChange, hit.HitNormal) <= 0f) {
				return;
			}
			ref var colliders = ref (hit.IsKinematic ? ref state.KinematicColliders : ref state.Colliders);
			if (colliders.GetHeader(hit.ColliderId).ItemType == ItemType.Trigger) {
				return;
			}
			for (var i = 0; i < ballContactCount; i++) {
				ref var contact = ref _contacts.GetElementAsRef(i);
				if (contact.CollEvent.BallId == ballId && math.dot(hit.HitNormal, contact.CollEvent.HitNormal) > 0.5f) {
					contact.HasBackingImpact = true;
				}
			}
		}

		private void MarkBackedBallContacts(ref PhysicsState state, int ballContactCount)
		{
			// Follow the load from a solid support through each ball it holds. This
			// covers vertical stacks and queues held by a stop on a sloped playfield.
			for (var pass = 0; pass < ballContactCount; pass++) {
				var changed = false;
				for (var i = 0; i < ballContactCount; i++) {
					ref var contact = ref _contacts.GetElementAsRef(i);
					var normal = contact.CollEvent.HitNormal;
					ref var ball = ref state.Balls.GetValueByRef(contact.BallId);
					if (contact.HasBackingSupport || ball.IsFrozen
					    || math.dot(state.Env.Gravity + ball.ExternalAcceleration, normal) >= 0f) {
						continue;
					}
					ref var other = ref state.Balls.GetValueByRef(contact.CollEvent.BallId);
					if (other.IsFrozen || math.dot(other.Velocity, normal) <= PhysicsConstants.ContactVel
					                   && (contact.HasBackingImpact || HasBackingContact(other.Id, in normal))) {
						contact.HasBackingSupport = true;
						changed = true;
					}
				}
				if (!changed) {
					break;
				}
			}
		}

		private bool HasBackingContact(int ballId, in float3 normal)
		{
			for (var i = 0; i < _contacts.Length; i++) {
				var support = _contacts[i];
				if (support.BallId == ballId && !support.IsDuplicate
				    && math.dot(support.CollEvent.HitNormal, normal) > 0.5f
				    && (support.CollEvent.ColliderId >= 0 || support.HasBackingSupport)) {
					return true;
				}
			}
			return false;
		}

		/// <summary>
		/// Passes what a resolved contact did to its ball on to the later contacts of the same
		/// ball. Friction removes the full slip at once, so they must see what the friction of
		/// this one did, or two contacts sharing the slip (the wires of a wire ramp) would each
		/// remove all of it; only the friction part counts, the normal solve of a contact is
		/// not slip. Static contacts also cancel the velocity change of the contacts before
		/// them along their normal: all of it for a ball/ball contact, the friction part for a
		/// static one.
		/// </summary>
		/// <param name="passesTakeBack">Whether a negative normal change of a static contact is it
		/// taking back the lift of the contacts before it (BallCollider.HandleStaticContact), which
		/// the later contacts must not take back again. A flipper's isn't.</param>
		/// <param name="otherBall">Pass the change to the other ball in a ball/ball contact, even
		/// if the broad phase only gave the pair one contact record.</param>
		internal static void PassOn(ref NativeList<ContactBufferElement> contacts, int contactIndex,
			float3 deltaVelocity, float3 deltaAngularMomentum, bool passesTakeBack, bool otherBall = false)
		{
			var contact = contacts[contactIndex];
			var ballId = otherBall ? contact.CollEvent.BallId : contact.BallId;
			var normal = math.normalizesafe(contact.CollEvent.HitNormal);
			var normalVelocity = math.dot(deltaVelocity, normal);
			var frictionVelocity = deltaVelocity - normalVelocity * normal;
			var priorVelocity = IsBallContact(in contact)
				? deltaVelocity
				: frictionVelocity + (passesTakeBack ? math.min(normalVelocity, 0f) : 0f) * normal;
			for (var j = contactIndex + 1; j < contacts.Length; j++) {
				ref var later = ref contacts.GetElementAsRef(j);
				if (later.IsDuplicate || later.BallId != ballId) {
					continue;
				}
				later.FrictionVelocity += frictionVelocity;
				later.FrictionAngularMomentum += deltaAngularMomentum;
				later.PriorContactVelocity += priorVelocity;
			}
		}

		internal static void PruneContactsAfterHitTime(ref NativeList<ContactBufferElement> contacts, float hitTime)
		{
			var write = 0;
			for (var i = 0; i < contacts.Length; i++) {
				if (contacts[i].CollEvent.HitTime <= hitTime) {
					if (write != i) {
						contacts[write] = contacts[i];
					}
					write++;
				}
			}
			if (write != contacts.Length) {
				contacts.ResizeUninitialized(write);
			}
		}

		private static bool IsBallContact(in ContactBufferElement contact)
			=> contact.CollEvent.ColliderId < 0 && contact.CollEvent.BallId != 0;

		/// <summary>
		/// Moves the ball/ball contacts in front of the others, keeping the order otherwise.
		/// They are resolved first: their friction, stopping the spin of a ball pressed against
		/// another ball, changes the ball's velocity on its other supports, which the static
		/// contacts resolved after them cancel.
		/// </summary>
		internal static int SortBallContactsFirst(ref NativeList<ContactBufferElement> contacts)
		{
			var ballContacts = 0;
			for (var i = 0; i < contacts.Length; i++) {
				if (!IsBallContact(contacts[i])) {
					continue;
				}
				var ballContact = contacts[i];
				for (var j = i; j > ballContacts; j--) {
					contacts[j] = contacts[j - 1];
				}
				contacts[ballContacts++] = ballContact;
			}
			return ballContacts;
		}

		private bool IsDuplicateContact(int contactIndex, ref PhysicsState state)
		{
			var current = _contacts[contactIndex];
			if (current.CollEvent.ColliderId < 0) {
				return false;
			}

			ref var currentColliders = ref (current.CollEvent.IsKinematic
				? ref state.KinematicColliders
				: ref state.Colliders);
			ref var currentHeader = ref state.GetColliderHeader(ref currentColliders, current.CollEvent.ColliderId);
			for (var i = 0; i < contactIndex; i++) {
				var previous = _contacts[i];
				if (previous.IsDuplicate || previous.CollEvent.ColliderId < 0 ||
				    previous.CollEvent.IsKinematic != current.CollEvent.IsKinematic) {
					continue;
				}
				ref var previousColliders = ref (previous.CollEvent.IsKinematic
					? ref state.KinematicColliders
					: ref state.Colliders);
				ref var previousHeader = ref state.GetColliderHeader(ref previousColliders, previous.CollEvent.ColliderId);
				if (ContactPhysics.IsDuplicateContact(in current, in currentHeader, in previous, in previousHeader)) {
					return true;
				}
			}
			return false;
		}

		private static float3 GetContactNormalInPlayfield(in ContactBufferElement contact, ref PhysicsState state)
		{
			var normal = contact.CollEvent.HitNormal;
			ref var colliders = ref (contact.CollEvent.IsKinematic
				? ref state.KinematicColliders
				: ref state.Colliders);
			if (!colliders.IsTransformed(contact.CollEvent.ColliderId)) {
				ref var matrix = ref state.GetNonTransformableColliderMatrix(contact.CollEvent.ColliderId, ref colliders);
				normal = matrix.MultiplyVector(normal);
			}
			return math.normalizesafe(normal);
		}
		
		internal static void ApplyStaticTime(ref float hitTime, ref float staticCounts, in BallState ball)
		{
			// for each collision event
			var collEvent = ball.CollisionEvent;
			if (collEvent.HasCollider() && collEvent.HitTime <= hitTime) {       // smaller hit time??
				hitTime = collEvent.HitTime;                                     // record actual event time
				if (hitTime < PhysicsConstants.StaticTime) {           // less than static time interval
					if (--staticCounts < 0) {
						staticCounts = 0;                                       // keep from wrapping
						hitTime = PhysicsConstants.StaticTime;
					}
				}
			}
		}

		internal static void RecordSpringHingeHitTime(ref float springHingeHitTime,
			in BallState ball, ref PhysicsState state)
		{
			var collEvent = ball.CollisionEvent;
			if (!collEvent.HasCollider() || collEvent.HitTime <= 0f) {
				return;
			}
			ref var colliders = ref (collEvent.IsKinematic
				? ref state.KinematicColliders
				: ref state.Colliders);
			if (colliders.GetHeader(collEvent.ColliderId).Type != ColliderType.SpringHinge) {
				return;
			}
			if (springHingeHitTime <= 0f || collEvent.HitTime < springHingeHitTime) {
				springHingeHitTime = collEvent.HitTime;
			}
		}

		internal static void ClampToSpringHingeHit(ref float hitTime, float springHingeHitTime)
		{
			if (springHingeHitTime > 0f && hitTime > springHingeHitTime) {
				hitTime = springHingeHitTime;
			}
		}

		private void ApplyFlipperTime(ref float hitTime, ref float mechanismStopTime, ref PhysicsState state)
		{
			// for each flipper
			using (var enumerator = state.FlipperStates.GetEnumerator()) {
				while (enumerator.MoveNext()) {
					ref var flipperState = ref enumerator.Current.Value;
					var flipperHitTime = flipperState.Movement.GetHitTime(flipperState.Static.AngleStart, flipperState.Tricks.AngleEnd);

					// if flipper comes to a rest before the end of the cycle, advance to that time
					if (flipperHitTime > 0 && flipperHitTime < hitTime) { //!! >= 0.f causes infinite loop
						hitTime = flipperHitTime;
						mechanismStopTime = flipperHitTime;
					}
				}
			}
		}

		private static void ApplySpringHingeTime(ref float hitTime, ref float mechanismStopTime,
			ref PhysicsState state)
		{
			using (var enumerator = state.SpringHingeStates.GetEnumerator()) {
				while (enumerator.MoveNext()) {
					var hingeHitTime = SpringHingeDisplacementPhysics.GetStopTime(enumerator.Current.Value);
					if (hingeHitTime > 0f && hingeHitTime < hitTime) {
						hitTime = hingeHitTime;
						mechanismStopTime = hingeHitTime;
					}
				}
			}
		}

		internal static void ClampToMechanismStop(ref float hitTime, float mechanismStopTime)
		{
			if (mechanismStopTime > 0f && hitTime > mechanismStopTime) {
				hitTime = mechanismStopTime;
			}
		}

		public void Dispose()
		{
			_unified.Dispose();
			_contacts.Dispose();
			if (_ballBounds.IsCreated) {
				_ballBounds.Dispose();
			}
			if (_overlappingBalls.IsCreated) {
				_overlappingBalls.Dispose();
			}
			if (_sortedColliders.IsCreated) {
				_sortedColliders.Dispose();
			}
			if (_rollingCandidates.IsCreated) {
				_rollingCandidates.Dispose();
			}
		}
	}
}
