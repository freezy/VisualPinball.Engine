// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using VisualPinball.Engine.Game;
using VisualPinball.Unity.Collections;

namespace VisualPinball.Unity.Test
{
	public class SpringHingeIntegrationTests
	{
		[Test]
		public void DynamicBroadPhaseDetectsOverlapAfterAStationaryBallIsAccelerated()
		{
			var balls = new NativeParallelHashMap<int, BallState>(2, Allocator.Persistent);
			var ballBounds = new NativeList<BallBroadPhaseBounds>(2, Allocator.Persistent);
			var overlaps = new NativeList<int>(2, Allocator.Persistent);
			try {
				balls.Add(1, CreateBall(1, float3.zero, float3.zero));
				balls.Add(2, CreateBall(2, new float3(20f, 0f, 0f), float3.zero));
				PhysicsDynamicBroadPhase.Prepare(ref balls, 0.5f, ref ballBounds);

				var other = balls[2];
				PhysicsDynamicBroadPhase.FindOverlaps(in ballBounds, in other, 0.5f, ref overlaps);
				Assert.That(overlaps.Contains(1), Is.False);

				ref var accelerated = ref balls.GetValueByRef(1);
				accelerated.Velocity = new float3(40f, 0f, 0f);
				PhysicsDynamicBroadPhase.Prepare(ref balls, 0.5f, ref ballBounds);

				PhysicsDynamicBroadPhase.FindOverlaps(in ballBounds, in other, 0.5f, ref overlaps);
				Assert.That(overlaps.Contains(1), Is.True,
					"the second ball must query the accelerated ball's updated swept bounds");
			} finally {
				overlaps.Dispose();
				ballBounds.Dispose();
				balls.Dispose();
			}
		}

		[Test]
		public void PhysicsCycleDetectsSecondaryBallCollisionAfterMidTickAcceleration()
		{
			using var harness = new PhysicsStateHarness();
			var overlapping = new NativeParallelHashSet<int>(8, Allocator.Persistent);
			var disabled = new NativeParallelHashSet<int>(1, Allocator.Persistent);
			var bounds = new NativeTrees.AABB(new float3(-100f), new float3(300f));
			var staticOctree = PhysicsStaticBroadPhase.CreateOctree(bounds, Allocator.Persistent);
			var kinematicOctree = PhysicsStaticBroadPhase.CreateOctree(bounds, Allocator.Persistent);
			var cycle = new PhysicsCycle(Allocator.Persistent);
			try {
				// Ball 3 hits stationary Ball 2 at t = 0.01 (gap = 1, speed = 100), transferring
				// velocity to Ball 2 so it reaches stationary Ball 1 (gap = 4) before dTime = 0.1.
				// Iteration 1 runs with SwapBallCollisionHandling = false (3 > 2 collides), then
				// flips to true for Iteration 2 where only querying Ball 1 (1 < 2) resolves the
				// collision against accelerated Ball 2 — requiring Ball 2's cached bounds to have
				// been refreshed mid-tick.
				harness.Balls.Add(1, new BallState { Id = 1, Position = new float3(6f, 0f, 0f), Velocity = float3.zero, Mass = 1f, Radius = 1f, CollisionEvent = CollisionEventData.None });
				harness.Balls.Add(2, new BallState { Id = 2, Position = new float3(0f, 0f, 0f), Velocity = float3.zero, Mass = 1f, Radius = 1f, CollisionEvent = CollisionEventData.None });
				harness.Balls.Add(3, new BallState { Id = 3, Position = new float3(-3f, 0f, 0f), Velocity = new float3(100f, 0f, 0f), Mass = 1f, Radius = 1f, CollisionEvent = CollisionEventData.None });

				var state = harness.CreateState();
				state.Octree = staticOctree;
				state.DisabledCollisionItems = disabled;

				cycle.ResetCounters();
				cycle.Simulate(ref state, ref overlapping, ref kinematicOctree, 0.1f);

				Assert.That(state.Balls[1].Velocity.x, Is.GreaterThan(10f),
					"stationary ball 1 must find mid-tick accelerated ball 2 through refreshed dynamic bounds");
				Assert.That(cycle.Counters.Iterations, Is.EqualTo(3),
					"secondary collision must resolve on iteration 2 via Ball 1's query (3 total iterations, not 4 with stale bounds)");
				Assert.That(cycle.DynamicBroadPhasePrepareCount, Is.EqualTo(3));
			} finally {
				cycle.Dispose();
				kinematicOctree.Dispose();
				staticOctree.Dispose();
				disabled.Dispose();
				overlapping.Dispose();
			}
		}

		[Test]
		public void SpinCorrectionDoesNotRemoveMomentumFromAttachedBall()
		{
			var ball = CreateBall(1, float3.zero, float3.zero);
			ball.AngularMomentum = new float3(100f, 0f, 0f);
			ball.LastPositions = new BallPositions(new float3(1f, 0f, 0f));
			var freeBall = ball;
			var attachedBall = ball;
			attachedBall.AttachedMagnetId = 20;

			PhysicsCycle.ApplyBallSpinCorrection(ref freeBall);
			PhysicsCycle.ApplyBallSpinCorrection(ref attachedBall);

			Assert.That(math.length(freeBall.AngularMomentum), Is.LessThan(100f));
			Assert.That(attachedBall.AngularMomentum, Is.EqualTo(ball.AngularMomentum));
		}

		[Test]
		public void UnsupportedActiveColliderClassificationExcludesPassiveSurfaces()
		{
			Assert.That(PhysicsStaticCollision.IsUnsupportedActiveCollider(ColliderType.Bumper), Is.True);
			Assert.That(PhysicsStaticCollision.IsUnsupportedActiveCollider(ColliderType.Flipper), Is.True);
			Assert.That(PhysicsStaticCollision.IsUnsupportedActiveCollider(ColliderType.LineSlingShot), Is.True);
			Assert.That(PhysicsStaticCollision.IsUnsupportedActiveCollider(ColliderType.Plunger), Is.True);
			Assert.That(PhysicsStaticCollision.IsUnsupportedActiveCollider(ColliderType.KickerCircle), Is.True);
			Assert.That(PhysicsStaticCollision.IsUnsupportedActiveCollider(ColliderType.Plane), Is.False);
			Assert.That(PhysicsStaticCollision.IsUnsupportedActiveCollider(ColliderType.SpringHinge), Is.False);
		}

		[Test]
		public void HingeImpactUsesThresholdAndDeduplicatesRepeatedPosition()
		{
			using var harness = new PhysicsStateHarness();
			var state = harness.CreateState();
			var collider = CreateCollider(2f);
			var hinge = new SpringHingeState(12, new SpringHingeStaticState {
				OwnerId = 12,
				Pivot = float3.zero,
				Axis = new float3(0f, 0f, 1f),
				Inertia = 10f,
				MinimumAngle = -math.PI,
				MaximumAngle = math.PI
			}, default);
			var ball = CreateBall(1, new float3(10f, 3f, 0f), new float3(0f, -1f, 0f));

			collider.Collide(ref ball, ref hinge, default, ref state);
			Assert.That(harness.EventQueue.Count, Is.Zero);

			ball.Velocity = new float3(0f, -3f, 0f);
			collider.Collide(ref ball, ref hinge, default, ref state);
			ball.Velocity = new float3(0f, -3f, 0f);
			collider.Collide(ref ball, ref hinge, default, ref state);

			Assert.That(harness.EventQueue.Count, Is.EqualTo(1));
			Assert.That(harness.EventQueue.Dequeue().EventId, Is.EqualTo(EventId.HitEventsHit));
		}

		private static SpringHingeCollider CreateCollider(float hitThreshold)
		{
			var pivot = float3.zero;
			var centre = new float3(10f, 0f, 0f);
			var extents = new float3(5f, 2f, 2f);
			var x = new float3(1f, 0f, 0f);
			var y = new float3(0f, 1f, 0f);
			var z = new float3(0f, 0f, 1f);
			return new SpringHingeCollider(12, in pivot, in centre, in extents,
				in x, in y, in z, new ColliderInfo {
					ItemId = 12,
					FireEvents = true,
					HitThreshold = hitThreshold
				});
		}

		private static BallState CreateBall(int id, in float3 position, in float3 velocity)
			=> new() { Id = id, Position = position, Velocity = velocity, Mass = 1f, Radius = 1f };
	}
}
