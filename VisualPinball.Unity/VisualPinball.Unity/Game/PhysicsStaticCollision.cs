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

// ReSharper disable ConvertIfStatementToSwitchStatement

using Unity.Mathematics;
using VisualPinball.Engine.VPT;
using VisualPinball.Unity.Collections;

namespace VisualPinball.Unity
{
	internal static class PhysicsStaticCollision
	{
		internal static void Collide(float hitTime, ref BallState ball, ref PhysicsState state)
		{
			// a frozen ball is not hit-tested, so whatever event it carries is not from this cycle
			if (ball.IsFrozen) {
				return;
			}

			// find balls with hit objects and minimum time
			if (ball.CollisionEvent.ColliderId < 0 || ball.CollisionEvent.HitTime > hitTime) {
				return;
			}

			if (ball.CollisionEvent.IsKinematic) {
				Collide(ref state.KinematicColliders, ref ball, ref state);
			} else {
				Collide(ref state.Colliders, ref ball, ref state);
			}
		}

		private static void TransformBallIntoColliderSpace(ref NativeColliders colliders, ref BallState ball, ref PhysicsState state, int colliderId)
		{
			if (colliders.IsTransformed(colliderId)) {
				return;
			}
			ref var matrix = ref state.GetNonTransformableColliderMatrix(colliderId, ref colliders);
			ball.Transform(math.inverse(matrix));
		}

		private static void TransformBallFromColliderSpace(ref NativeColliders colliders, ref BallState ball, ref PhysicsState state, int colliderId)
		{
			if (colliders.IsTransformed(colliderId)) {
				return;
			}
			ref var matrix = ref state.GetNonTransformableColliderMatrix(colliderId, ref colliders);
			ball.Transform(matrix);
		}

		private static void Collide(ref NativeColliders colliders, ref BallState ball, ref PhysicsState state)
		{
			var colliderId = ball.CollisionEvent.ColliderId;
			var collHeader = state.GetColliderHeader(ref colliders, colliderId);
			var incoming = ball.Velocity;
			var normal = ball.CollisionEvent.HitNormal;
			var position = ball.Position;
			TransformBallIntoColliderSpace(ref colliders, ref ball, ref state, colliderId);

			// Measure in the solver's space, relative to the moving surface at contact.
			var hitNormal = ball.CollisionEvent.HitNormal;
			var surfaceVelocity = state.GetKinematicSurfaceVelocity(in ball.CollisionEvent, ball.Position - ball.Radius * hitNormal);
			var impactSpeed = math.max(0, -math.dot(ball.Velocity - surfaceVelocity, hitNormal));

			if (CollidesWithItem(ref colliders, ref collHeader, ref ball, ref state)) {
				TransformBallFromColliderSpace(ref colliders, ref ball, ref state, colliderId);
				QueueImpact(in collHeader, in ball, incoming, normal, position, impactSpeed, ref state);
				return;
			}
			switch (state.GetColliderType(ref colliders, colliderId)) {

				case ColliderType.Circle: {
					ref var circleCollider = ref colliders.Circle(colliderId);
					circleCollider.Collide(ref ball, ref state.EventQueue, in ball.CollisionEvent, ref state);
					break;
				}

				case ColliderType.Plane:
					ref var planeCollider = ref colliders.Plane(colliderId);
					planeCollider.Collide(ref ball, in ball.CollisionEvent, ref state);
					break;

				case ColliderType.Line:
					ref var lineCollider = ref colliders.Line(colliderId);
					lineCollider.Collide(ref ball, ref state.EventQueue, in ball.CollisionEvent, ref state);
					break;

				case ColliderType.LineZ:
					ref var lineZCollider = ref colliders.LineZ(colliderId);
					lineZCollider.Collide(ref ball, ref state.EventQueue, in ball.CollisionEvent, ref state);
					break;

				case ColliderType.Triangle:
					ref var triangleCollider = ref colliders.Triangle(colliderId);
					triangleCollider.Collide(ref ball, ref state.EventQueue, in ball.CollisionEvent, ref state);
					break;

				case ColliderType.Line3D:
					ref var line3DCollider = ref colliders.Line3D(colliderId);
					line3DCollider.Collide(ref ball, ref state.EventQueue, in ball.CollisionEvent, ref state);
					break;

				case ColliderType.Point:
					ref var pointCollider = ref colliders.Point(colliderId);
					pointCollider.Collide(ref ball, ref state.EventQueue, in ball.CollisionEvent, ref state);
					break;

				case ColliderType.Bumper:
					ReleaseBeforeUnsupportedInteraction(ref ball, in collHeader, ref state);
					ref var bumperState = ref state.GetBumperState(colliderId, ref colliders);
					BumperCollider.Collide(ref ball, ref state.EventQueue, ref ball.CollisionEvent, ref state,
						in collHeader, in bumperState.Static, ref state.InsideOfs, bumperState.IsSwitchWiredToCoil);
					break;

				case ColliderType.Flipper:
					ReleaseBeforeUnsupportedInteraction(ref ball, in collHeader, ref state);
					ref var flipperState = ref state.GetFlipperState(colliderId, ref colliders);
					ref var flipperCollider = ref colliders.Flipper(colliderId);
					flipperCollider.Collide(ref ball, ref ball.CollisionEvent, ref flipperState.Movement,
						ref state.EventQueue, in ball.Id, in flipperState.Tricks, in flipperState.Static,
						in flipperState.Velocity, in flipperState.Hit, state.Env.TimeMsec, out impactSpeed
					);
					break;

				case ColliderType.SpringHinge:
					ref var springHingeState = ref state.GetSpringHingeState(colliderId, ref colliders);
					ref var springHingeCollider = ref colliders.SpringHinge(colliderId);
					// The hinge sweep includes angular velocity at the witness point.
					impactSpeed = -ball.CollisionEvent.HitOrgNormalVelocity;
					springHingeCollider.Collide(ref ball, ref springHingeState, in ball.CollisionEvent, ref state);
					break;

				case ColliderType.Gate:
					ref var gateState = ref state.GetGateState(colliderId, ref colliders);
					GateCollider.Collide(ref ball, ref ball.CollisionEvent, ref gateState.Movement, ref state.EventQueue,
						in collHeader, in gateState.Static);
					break;

				case ColliderType.LineSlingShot:
					ReleaseBeforeUnsupportedInteraction(ref ball, in collHeader, ref state);
					ref var surfaceState = ref state.GetSurfaceState(colliderId, ref colliders);
					ref var surfaceCollider = ref colliders.LineSlingShot(colliderId);
					surfaceCollider.Collide(ref ball, ref state.EventQueue, in surfaceState.Slingshot,
						in ball.CollisionEvent, ref state);
					break;

				case ColliderType.Plunger:
					ReleaseBeforeUnsupportedInteraction(ref ball, in collHeader, ref state);
					ref var plungerState = ref state.GetPlungerState(colliderId, ref colliders);
					PlungerCollider.Collide(ref ball, ref ball.CollisionEvent, ref plungerState.Movement, in plungerState.Static, ref state.Env.Random);
					break;

				case ColliderType.Spinner:
					ref var spinnerState = ref state.GetSpinnerState(colliderId, ref colliders);
					ref var spinnerCollider = ref colliders.Spinner(colliderId);
					spinnerCollider.Collide(in ball, ref ball.CollisionEvent, ref spinnerState.Movement, in spinnerState.Static);
					break;

				case ColliderType.TriggerCircle:
					TriggerCollide(ref ball, ref state, in collHeader, ref colliders);
					break;

				case ColliderType.KickerCircle: {
					ReleaseBeforeUnsupportedInteraction(ref ball, in collHeader, ref state);
					ref var kickerState = ref state.GetKickerState(colliderId, ref colliders);
					ref var circleCollider = ref colliders.Circle(colliderId);
					KickerCollider.Collide(new float3(circleCollider.Center, circleCollider.ZLow), ref ball, ref state.EventQueue, ref state.InsideOfs,
						ref kickerState.Collision,
						in kickerState.Static, in kickerState.CollisionMesh, in ball.CollisionEvent, collHeader.ItemId,
						false);
					break;
				}
			}

			TransformBallFromColliderSpace(ref colliders, ref ball, ref state, colliderId);

			QueueImpact(in collHeader, in ball, incoming, normal, position, impactSpeed, ref state);
			// remove trial hit object pointer
			ball.CollisionEvent.ClearCollider();
		}

		internal static void QueueImpact(in ColliderHeader header, in BallState ball, float3 incoming,
			float3 normal, float3 position, float speed, ref PhysicsState state)
		{
			// Triggers, captures, resting contact, and receding candidates are not impacts.
			if (!header.FireImpactEvents || header.ItemType == ItemType.Trigger
				|| header.Type == ColliderType.KickerCircle || speed <= 0.25f || speed < header.Threshold
				|| math.lengthsq(ball.Velocity - incoming) < 0.000001f) return;
			state.EventQueue.Enqueue(new EventData(new BallImpact {
				ItemId = header.ItemId, BallId = ball.Id, TimeMsec = state.Env.TimeMsec,
				Position = position, Normal = normal, IncomingVelocity = incoming,
				Velocity = ball.Velocity, Speed = speed
			}));
		}

		private static void ReleaseBeforeUnsupportedInteraction(ref BallState ball,
			in ColliderHeader collider, ref PhysicsState state)
		{
			MagnetPhysics.ReleaseOwnedAttachmentForUnsupportedInteraction(ref state,
				ref ball, collider.ItemId);
		}

		internal static bool IsUnsupportedActiveCollider(ColliderType colliderType)
			=> colliderType is ColliderType.Bumper or ColliderType.Flipper
				or ColliderType.LineSlingShot or ColliderType.Plunger
				or ColliderType.KickerCircle;

		private static bool CollidesWithItem(ref NativeColliders colliders, ref ColliderHeader collHeader, ref BallState ball, ref PhysicsState state)
		{
			// hit target
			var colliderId = ball.CollisionEvent.ColliderId;
			if (collHeader.ItemType == ItemType.HitTarget) {

				var normal = collHeader.Type == ColliderType.Triangle
					? colliders.Triangle(colliderId).Normal()
					: ball.CollisionEvent.HitNormal;

				if (state.HasDropTargetState(colliderId, ref colliders)) {
					ref var dropTargetState = ref state.GetDropTargetState(colliderId, ref colliders);
					TargetCollider.DropTargetCollide(ref ball, ref state.EventQueue, ref dropTargetState.Animation, in normal, in ball.CollisionEvent, in collHeader, ref state);
					return true;
				}

				if (state.HasHitTargetState(colliderId, ref colliders)) {
					ref var hitTargetState = ref state.GetHitTargetState(colliderId, ref colliders);
					TargetCollider.HitTargetCollide(ref ball, ref state.EventQueue, ref hitTargetState.Animation, in normal, in ball.CollisionEvent, in collHeader, ref state);
					return true;
				}

			// trigger
			} else if (collHeader.ItemType == ItemType.Trigger) {
				TriggerCollide(ref ball, ref state, in collHeader, ref colliders);
				return true;
			}

			return false;
		}

		private static void TriggerCollide(ref BallState ball, ref PhysicsState state, in ColliderHeader collHeader, ref NativeColliders colliders)
		{
			ref var triggerState = ref state.GetTriggerState(collHeader.Id, ref colliders);
			var wasInside = state.InsideOfs.IsInsideOf(collHeader.ItemId, ball.Id);
			TriggerCollider.Collide(ref ball, ref state.EventQueue, ref ball.CollisionEvent, ref state.InsideOfs, ref triggerState.Animation, in collHeader);
			var exitedTrigger = wasInside && !state.InsideOfs.IsInsideOf(collHeader.ItemId, ball.Id);

			if (!state.UseUnifiedPhysics && triggerState.FlipperCorrection.IsEnabled && exitedTrigger) {
				ref var flipperCorrectionState = ref triggerState.FlipperCorrection;
				ref var fs = ref state.FlipperStates.GetValueByRef(flipperCorrectionState.FlipperItemId);
				ref var flipperPos = ref state.Colliders.Flipper(flipperCorrectionState.FlipperColliderId).Position;
				FlipperCorrection.OnBallLeaveFlipper(ref ball, ref flipperCorrectionState, in fs.Movement, in fs.Tricks, flipperPos, in fs.Static, state.Env.TimeMsec);
			}
		}
	}
}
