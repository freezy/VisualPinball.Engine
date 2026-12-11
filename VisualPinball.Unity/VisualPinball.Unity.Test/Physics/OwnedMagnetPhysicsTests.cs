// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using VisualPinball.Engine.Common;
using VisualPinball.Engine.Game;
using VisualPinball.Unity.Collections;

namespace VisualPinball.Unity.Test
{
	public class OwnedMagnetPhysicsTests
	{
		[Test]
		public void UnconstrainedHoldExchangesProjectedMomentumReciprocally()
		{
			var hinge = CreateHinge(inertia: 5f);
			SpringHingeVelocityPhysics.PrepareVelocity(ref hinge, float3.zero, 0.01f);
			var magnet = CreateMagnet(stiffness: 40f, damping: 8f, maxForce: 10000f);
			var target = new float3(2f, 0f, 0f);
			var ball = CreateBall(1, target + new float3(0.2f, 0.1f, 0f),
				new float3(0.3f, 1.2f, 0f));
			var before = ProjectedAngularMomentum(in ball, in hinge);
			var oldVelocity = ball.Velocity;

			var held = OwnedMagnetPhysics.SolveHold(ref ball, ref hinge, in magnet,
				in target, 0.01f, out var saturated);

			Assert.That(held, Is.True);
			Assert.That(saturated, Is.False);
			Assert.That(ProjectedAngularMomentum(in ball, in hinge),
				Is.EqualTo(before).Within(2e-5f));
			AssertFloat3(ball.ExternalAcceleration, (ball.Velocity - oldVelocity) / 0.01f);
		}

		[Test]
		public void TightHoldApproachesLoadedHingeInertiaWithoutMassDoubleCounting()
		{
			const float step = 0.001f;
			const float toyInertia = 4f;
			const float hingeStiffness = 2f;
			const float angleError = 0.2f;
			const float radius = 2f;
			var hinge = CreateHinge(inertia: toyInertia, stiffness: hingeStiffness,
				angle: angleError);
			SpringHingeVelocityPhysics.PrepareVelocity(ref hinge, float3.zero, step);
			var magnet = CreateMagnet(stiffness: 1e9f, damping: 0f, maxForce: 1e9f);
			var target = new float3(radius, 0f, 0f);
			var ball = CreateBall(1, target, float3.zero);

			OwnedMagnetPhysics.SolveHold(ref ball, ref hinge, in magnet, in target,
				step, out _);

			var loadedInertia = toyInertia + ball.Mass * radius * radius;
			var expected = -step * hingeStiffness * angleError
				/ (loadedInertia + step * step * hingeStiffness);
			Assert.That(hinge.Movement.AngularVelocity, Is.EqualTo(expected).Within(2e-7f));
		}

		[Test]
		public void HoldCapIsAProjectedVectorImpulse()
		{
			const float step = 0.1f;
			var hinge = CreateHinge(inertia: 2f);
			SpringHingeVelocityPhysics.PrepareVelocity(ref hinge, float3.zero, step);
			var magnet = CreateMagnet(stiffness: 100f, damping: 20f, maxForce: 3f);
			var target = new float3(2f, 0f, 0f);
			var ball = CreateBall(1, target + new float3(1f, 1f, 1f),
				new float3(3f, -2f, 1f));
			var oldVelocity = ball.Velocity;

			OwnedMagnetPhysics.SolveHold(ref ball, ref hinge, in magnet, in target,
				step, out var saturated);

			var impulse = ball.Mass * (ball.Velocity - oldVelocity);
			Assert.That(saturated, Is.True);
			Assert.That(math.length(impulse), Is.EqualTo(magnet.MaxHoldForce * step).Within(2e-6f));
		}

		[Test]
		public void OwnedHoldSmoothlyDampsBallSpin()
		{
			const float step = 0.1f;
			var hinge = CreateHinge(inertia: 10f);
			SpringHingeVelocityPhysics.PrepareVelocity(ref hinge, float3.zero, step);
			var magnet = CreateMagnet(stiffness: 4f, damping: 4f, maxForce: 50f);
			var target = new float3(2f, 0f, 0f);
			var ball = CreateBall(1, target, float3.zero);
			ball.AngularMomentum = new float3(3f, -4f, 5f);
			var originalSpin = ball.AngularMomentum;

			Assert.That(OwnedMagnetPhysics.SolveHold(ref ball, ref hinge, in magnet,
				in target, step, out _), Is.True);

			AssertFloat3(ball.AngularMomentum, originalSpin * 0.95f);
			Assert.That(math.length(ball.AngularMomentum), Is.GreaterThan(0f),
				"capture must damp spin gradually rather than stop it in one tick");
		}

		[Test]
		public void BallGravityTransfersThroughHoldWithoutDoubleCountingMass()
		{
			const float step = 0.01f;
			var gravity = new float3(0f, -1f, 0f);
			var hinge = CreateHinge(inertia: 4f);
			hinge.Static.CentreOfMassArm = new float3(2f, 0f, 0f);
			SpringHingeVelocityPhysics.PrepareVelocity(ref hinge, in gravity, step);
			var magnet = CreateMagnet(stiffness: 1e7f, damping: 1000f, maxForce: 1e9f);
			var target = new float3(2f, 0f, 0f);
			var ball = CreateBall(1, target, gravity * step);

			OwnedMagnetPhysics.SolveHold(ref ball, ref hinge, in magnet, in target,
				step, out _);

			var toyTorque = math.dot(hinge.Static.Axis,
				math.cross(hinge.Static.CentreOfMassArm, hinge.Static.Mass * gravity));
			var ballTorque = math.dot(hinge.Static.Axis,
				math.cross(ball.Position - hinge.Static.Pivot, ball.Mass * gravity));
			Assert.That(ProjectedAngularMomentum(in ball, in hinge),
				Is.EqualTo(step * (toyTorque + ballTorque)).Within(2e-4f));
		}

		[TestCase(1f)]
		[TestCase(2f)]
		public void LoadedOscillationPeriodConvergesToPointMassIdentity(float radius)
		{
			var coarse = MeasureLoadedPeriod(radius, 0.0002f);
			var fine = MeasureLoadedPeriod(radius, 0.0001f);
			var expected = math.TAU * math.sqrt((4f + radius * radius) / 200f);

			Assert.That(coarse, Is.EqualTo(expected).Within(expected * 0.02f));
			Assert.That(fine, Is.EqualTo(expected).Within(expected * 0.012f));
			Assert.That(math.abs(fine - expected), Is.LessThanOrEqualTo(math.abs(coarse - expected) + 0.002f));
		}

		[Test]
		public void ActiveStopBlocksOutwardHoldButAllowsReleaseDirection()
		{
			const float step = 0.01f;
			var hinge = CreateHinge(inertia: 2f);
			hinge.Movement.ActiveStop = 1;
			SpringHingeVelocityPhysics.PrepareVelocity(ref hinge, float3.zero, step);
			var magnet = CreateMagnet(stiffness: 100f, damping: 0f, maxForce: 10000f);
			var target = new float3(2f, 0f, 0f);
			var ball = CreateBall(1, target + new float3(0f, 1f, 0f), float3.zero);

			OwnedMagnetPhysics.SolveHold(ref ball, ref hinge, in magnet, in target,
				step, out _);

			Assert.That(hinge.Movement.AngularVelocity, Is.Zero);
			Assert.That(hinge.Movement.ActiveStop, Is.EqualTo(1));

			hinge = CreateHinge(inertia: 2f);
			hinge.Movement.ActiveStop = 1;
			SpringHingeVelocityPhysics.PrepareVelocity(ref hinge, float3.zero, step);
			ball = CreateBall(1, target - new float3(0f, 1f, 0f), float3.zero);

			OwnedMagnetPhysics.SolveHold(ref ball, ref hinge, in magnet, in target,
				step, out _);

			Assert.That(hinge.Movement.AngularVelocity, Is.LessThan(0f));
			Assert.That(hinge.Movement.ActiveStop, Is.Zero);
		}

		[Test]
		public void CaptureArbitrationChoosesNearestThenStableBallId()
		{
			using var harness = new PhysicsStateHarness();
			var transforms = new NativeParallelHashMap<int, float4x4>(1, Allocator.Temp);
			var references = new ColliderReference(ref transforms, Allocator.Temp);
			try {
				var hinge = CreateHinge(inertia: 10f);
				harness.SpringHingeStates.Add(hinge.AnimationItemId, hinge);
				references.Add(CreateCollider());
				harness.SetStaticColliders(ref references);
				var magnet = CreateMagnet(stiffness: 100f, damping: 10f, maxForce: 10000f);
				harness.MagnetStates.Add(20, magnet);
				harness.Balls.Add(2, CreateBall(2, new float3(10.1f, 3f, 0f), float3.zero));
				harness.Balls.Add(1, CreateBall(1, new float3(9.9f, 3f, 0f), float3.zero));
				var state = harness.CreateState();
				ref var stateHinge = ref state.SpringHingeStates.GetValueByRef(hinge.AnimationItemId);
				SpringHingeVelocityPhysics.PrepareVelocity(ref stateHinge, float3.zero, 0.01f);

				OwnedMagnetPhysics.Update(ref state, 0.01f);

				Assert.That(state.MagnetStates[20].AttachedBallId, Is.EqualTo(1));
				Assert.That(state.Balls[1].AttachedMagnetId, Is.EqualTo(20));
				Assert.That(state.Balls[2].AttachedMagnetId, Is.Zero);
			} finally {
				references.Dispose();
				transforms.Dispose();
			}
		}

		[Test]
		public void CaptureRejectsHeldTargetAwayFromProxySurface()
		{
			using var harness = new PhysicsStateHarness();
			var transforms = new NativeParallelHashMap<int, float4x4>(1, Allocator.Temp);
			var references = new ColliderReference(ref transforms, Allocator.Temp);
			try {
				var hinge = CreateHinge(inertia: 10f);
				harness.SpringHingeStates.Add(hinge.AnimationItemId, hinge);
				references.Add(CreateCollider());
				harness.SetStaticColliders(ref references);
				var magnet = CreateMagnet(stiffness: 100f, damping: 10f, maxForce: 10000f);
				magnet.LocalHeldCentreArm = new float3(10f, 10f, 0f);
				harness.MagnetStates.Add(20, magnet);
				harness.Balls.Add(1, CreateBall(1, new float3(10f, 10f, 0f), float3.zero));
				var state = harness.CreateState();
				ref var stateHinge = ref state.SpringHingeStates.GetValueByRef(hinge.AnimationItemId);
				SpringHingeVelocityPhysics.PrepareVelocity(ref stateHinge, float3.zero, 0.01f);

				OwnedMagnetPhysics.Update(ref state, 0.01f);

				Assert.That(state.MagnetStates[20].AttachedBallId, Is.Zero);
				Assert.That(state.Balls[1].AttachedMagnetId, Is.Zero);
			} finally {
				references.Dispose();
				transforms.Dispose();
			}
		}

		[Test]
		public void CaptureRequiresAvailableWorkEvenAtZeroRelativeSpeed()
		{
			var hinge = CreateHinge(inertia: 10f);
			SpringHingeVelocityPhysics.PrepareVelocity(ref hinge, float3.zero, 0.01f);
			var magnet = CreateMagnet(stiffness: 100f, damping: 10f, maxForce: 10000f);
			var pole = new float3(10f, 0f, 0f);
			var target = new float3(10f, 3f, 0f);
			var ball = CreateBall(1, target, float3.zero);

			magnet.EffectiveCurrent = 0f;
			magnet.EffectiveStrength = 0f;
			Assert.That(OwnedMagnetPhysics.CanCapture(in ball, in magnet, in hinge,
				in pole, in target), Is.False);

			magnet.EffectiveCurrent = 1f;
			magnet.EffectiveStrength = magnet.Strength;
			Assert.That(OwnedMagnetPhysics.CanCapture(in ball, in magnet, in hinge,
				in pole, in target), Is.True);
		}

		[TestCase(0.8f, true)]
		[TestCase(1.2f, false)]
		public void CaptureUsesSolverContactTolerance(float penetrationMultiplier,
			bool shouldCapture)
		{
			using var harness = new PhysicsStateHarness();
			var transforms = new NativeParallelHashMap<int, float4x4>(1, Allocator.Temp);
			var references = new ColliderReference(ref transforms, Allocator.Temp);
			try {
				var hinge = CreateHinge(inertia: 10f);
				harness.SpringHingeStates.Add(hinge.AnimationItemId, hinge);
				references.Add(CreateCollider());
				harness.SetStaticColliders(ref references);
				harness.MagnetStates.Add(20,
					CreateMagnet(stiffness: 100f, damping: 10f, maxForce: 10000f));
				harness.Balls.Add(1, CreateBall(1,
					new float3(10f, 3f - PhysicsConstants.PhysTouch * penetrationMultiplier, 0f),
					float3.zero));
				var state = harness.CreateState();
				ref var stateHinge = ref state.SpringHingeStates.GetValueByRef(hinge.AnimationItemId);
				SpringHingeVelocityPhysics.PrepareVelocity(ref stateHinge, float3.zero, 0.01f);

				OwnedMagnetPhysics.Update(ref state, 0.01f);

				Assert.That(state.MagnetStates[20].AttachedBallId,
					Is.EqualTo(shouldCapture ? 1 : 0));
			} finally {
				references.Dispose();
				transforms.Dispose();
			}
		}

		[Test]
		public void CaptureEstimateBoundsStationaryHingeThreshold()
		{
			var hinge = CreateHinge(inertia: 1e20f);
			SpringHingeVelocityPhysics.PrepareVelocity(ref hinge, float3.zero, 0.01f);
			var magnet = CreateMagnet(stiffness: 4f, damping: 4f, maxForce: 50f);
			var pole = new float3(10f, 0f, 0f);
			var target = new float3(10f, 3f, 0f);
			var speed = OwnedMagnetPhysics.EstimateStationaryHingeCaptureSpeed(in magnet,
				in pole, in target);
			var accepted = CreateBall(1, target, new float3(0f, 0f, speed * 0.99f));
			var rejected = CreateBall(2, target, new float3(0f, 0f, speed * 1.01f));

			Assert.That(OwnedMagnetPhysics.CanCapture(in accepted, in magnet, in hinge,
				in pole, in target), Is.True);
			Assert.That(OwnedMagnetPhysics.CanCapture(in rejected, in magnet, in hinge,
				in pole, in target), Is.False);
		}

		[Test]
		public void BashMagnetCapturesPostImpactStandardBall()
		{
			using var harness = new PhysicsStateHarness();
			var transforms = new NativeParallelHashMap<int, float4x4>(1, Allocator.Temp);
			var references = new ColliderReference(ref transforms, Allocator.Temp);
			try {
				var hinge = CreateHinge(inertia: 2500f);
				harness.SpringHingeStates.Add(hinge.AnimationItemId, hinge);
				var pivot = float3.zero;
				var centre = new float3(100f, 0f, 0f);
				var extents = new float3(10f, 100f, 100f);
				var x = new float3(1f, 0f, 0f);
				var y = new float3(0f, 1f, 0f);
				var z = new float3(0f, 0f, 1f);
				references.Add(new SpringHingeCollider(hinge.AnimationItemId, in pivot,
					in centre, in extents, in x, in y, in z,
					new ColliderInfo { ItemId = hinge.AnimationItemId }));
				harness.SetStaticColliders(ref references);

				var target = new float3(135f, 0f, 0f);
				var magnet = CreateMagnet(stiffness: 4f, damping: 4f, maxForce: 50f);
				magnet.Radius = 45.5f;
				magnet.Strength = 40000f;
				magnet.EffectiveStrength = magnet.Strength;
				magnet.PoleRadius = 11.79f;
				magnet.GrabRadius = 20.009268f;
				magnet.LocalPoleArm = new float3(110f, 0f, 0f);
				magnet.LocalHeldCentreArm = target;
				harness.MagnetStates.Add(20, magnet);
				harness.Balls.Add(1, new BallState {
					Id = 1,
					Position = target - new float3(PhysicsConstants.PhysTouch * 0.8f, 0f, 0f),
					Velocity = new float3(3f, 0f, 0f),
					Mass = 1f,
					Radius = 25f
				});
				var state = harness.CreateState();
				ref var stateHinge = ref state.SpringHingeStates.GetValueByRef(hinge.AnimationItemId);
				SpringHingeVelocityPhysics.PrepareVelocity(ref stateHinge, float3.zero,
					PhysicsConstants.PhysFactor);

				OwnedMagnetPhysics.Update(ref state, PhysicsConstants.PhysFactor);

				Assert.That(state.MagnetStates[20].AttachedBallId, Is.EqualTo(1));
				Assert.That(state.Balls[1].AttachedMagnetId, Is.EqualTo(20));
			} finally {
				references.Dispose();
				transforms.Dispose();
			}
		}

		[Test]
		public void SchedulerAdvancesOwnedCoilAndCommitsHingeExactlyOnce()
		{
			using var harness = new PhysicsStateHarness();
			var hinge = CreateHinge(inertia: 4f, stiffness: 2f, angle: 0.2f);
			harness.SpringHingeStates.Add(12, hinge);
			var magnet = CreateMagnet(stiffness: 100f, damping: 10f, maxForce: 1000f);
			magnet.EffectiveCurrent = 0f;
			magnet.EffectiveStrength = 0f;
			magnet.RiseTime = 1f;
			harness.MagnetStates.Add(20, magnet);
			var state = harness.CreateState();
			PhysicsUpdate.UpdateSpringHingeVelocities(ref state, float3.zero, float2.zero, 0.1f);

			PhysicsUpdate.UpdateMagnetsAndCommitSpringHinges(ref state, 0.1f);

			var expectedCurrent = 0.1f / 1.1f;
			Assert.That(state.MagnetStates[20].EffectiveCurrent,
				Is.EqualTo(expectedCurrent).Within(1e-6f));
			Assert.That(state.SpringHingeStates[12].Movement.VelocityCommitted, Is.True);
			var expectedOmega = -0.1f * 2f * 0.2f / (4f + 0.01f * 2f);
			Assert.That(state.SpringHingeStates[12].Movement.AngularVelocity,
				Is.EqualTo(expectedOmega).Within(1e-6f));
		}

		[Test]
		public void SchedulerPreservesLegacyMagnetMembership()
		{
			using var harness = new PhysicsStateHarness();
			var magnet = CreateMagnet(stiffness: 0f, damping: 0f, maxForce: 0f);
			magnet.CoupleToHinge = false;
			magnet.GrabRadius = 0f;
			magnet.LocalPoleArm = float3.zero;
			magnet.Position = float2.zero;
			magnet.Height = 0f;
			harness.MagnetStates.Add(20, magnet);
			harness.Balls.Add(1, CreateBall(1, new float3(2f, 0f, 0f), float3.zero));
			var state = harness.CreateState();

			PhysicsUpdate.UpdateMagnetsAndCommitSpringHinges(ref state, 0.01f);

			Assert.That(harness.InsideOfs.IsInsideOf(20, 1), Is.True);
		}

		[Test]
		public void ReleasePreservesBallAndHingeMotionAndFiresOnce()
		{
			using var harness = CreateAttachedHarness(out var references, out var transforms);
			try {
				ref var magnet = ref harness.MagnetStates.GetValueByRef(20);
				magnet.EffectiveCurrent = 0f;
				magnet.EffectiveStrength = 0f;
				ref var ball = ref harness.Balls.GetValueByRef(1);
				ball.Velocity = new float3(1f, 2f, 3f);
				ball.AngularMomentum = new float3(4f, 5f, 6f);
				var oldVelocity = ball.Velocity;
				var oldSpin = ball.AngularMomentum;
				ref var hinge = ref harness.SpringHingeStates.GetValueByRef(12);
				hinge.Movement.AngularVelocity = 0.75f;
				SpringHingeVelocityPhysics.PrepareVelocity(ref hinge, float3.zero, 0.01f);
				var state = harness.CreateState();

				OwnedMagnetPhysics.Update(ref state, 0.01f);

				AssertFloat3(state.Balls[1].Velocity, oldVelocity);
				AssertFloat3(state.Balls[1].AngularMomentum, oldSpin);
				Assert.That(state.SpringHingeStates[12].Movement.AngularVelocity,
					Is.EqualTo(0.75f).Within(1e-6f));
				Assert.That(state.MagnetStates[20].AttachedBallId, Is.Zero);
				Assert.That(state.Balls[1].AttachedMagnetId, Is.Zero);
				Assert.That(CountEvents(harness, EventId.MagnetEventsBallReleased), Is.EqualTo(1));
			} finally {
				references.Dispose();
				transforms.Dispose();
			}
		}

		[Test]
		public void HardSecondBallHitReleasesHeldBallBeforeCapturingReplacement()
		{
			using var harness = CreateAttachedHarness(out var references, out var transforms);
			try {
				ref var heldBall = ref harness.Balls.GetValueByRef(1);
				heldBall.Velocity = new float3(0f, 100f, 0f);
				harness.Balls.Add(2, CreateBall(2, new float3(10f, 3f, 0f), float3.zero));
				ref var hinge = ref harness.SpringHingeStates.GetValueByRef(12);
				SpringHingeVelocityPhysics.PrepareVelocity(ref hinge, float3.zero, 0.01f);
				var state = harness.CreateState();

				OwnedMagnetPhysics.Update(ref state, 0.01f);

				Assert.That(state.Balls[1].AttachedMagnetId, Is.Zero);
				Assert.That(state.Balls[2].AttachedMagnetId, Is.EqualTo(20));
				Assert.That(state.MagnetStates[20].AttachedBallId, Is.EqualTo(2));
				var released = 0;
				var grabbed = 0;
				while (harness.EventQueue.TryDequeue(out var eventData)) {
					released += eventData.EventId == EventId.MagnetEventsBallReleased ? 1 : 0;
					grabbed += eventData.EventId == EventId.MagnetEventsBallGrabbed ? 1 : 0;
				}
				Assert.That(released, Is.EqualTo(1));
				Assert.That(grabbed, Is.EqualTo(1));
			} finally {
				references.Dispose();
				transforms.Dispose();
			}
		}

		[Test]
		public void SustainedSeparatingCapSaturationReleasesOnce()
		{
			using var harness = new PhysicsStateHarness();
			var transforms = new NativeParallelHashMap<int, float4x4>(1, Allocator.Temp);
			var references = new ColliderReference(ref transforms, Allocator.Temp);
			try {
				var hinge = CreateHinge(inertia: 10f);
				harness.SpringHingeStates.Add(hinge.AnimationItemId, hinge);
				references.Add(CreateCollider());
				harness.SetStaticColliders(ref references);
				var magnet = CreateMagnet(stiffness: 1000f, damping: 100f, maxForce: 0.01f);
				magnet.AttachedBallId = 1;
				var ball = CreateBall(1, new float3(10f, 3.1f, 0f), new float3(0f, 10f, 0f));
				ball.AttachedMagnetId = 20;
				harness.Balls.Add(1, ball);
				var bitIndex = harness.InsideOfs.GetOrCreateBitIndex(1);
				magnet.GrabbedBalls.SetBits(bitIndex, true);
				harness.MagnetStates.Add(20, magnet);
				var state = harness.CreateState();

				for (var i = 0; i < 3; i++) {
					ref var stateHinge = ref state.SpringHingeStates.GetValueByRef(hinge.AnimationItemId);
					SpringHingeVelocityPhysics.PrepareVelocity(ref stateHinge, float3.zero, 0.01f);
					OwnedMagnetPhysics.Update(ref state, 0.01f);
					ref var stateBall = ref state.Balls.GetValueByRef(1);
					stateBall.Position += stateBall.Velocity * 0.01f;
				}

				Assert.That(state.MagnetStates[20].AttachedBallId, Is.Zero);
				Assert.That(state.Balls[1].AttachedMagnetId, Is.Zero);
			} finally {
				references.Dispose();
				transforms.Dispose();
			}
		}

		[Test]
		public void AttachedBallUsesGapHysteresisBeyondGrabRadius()
		{
			using var harness = CreateAttachedHarness(out var references, out var transforms);
			try {
				ref var ball = ref harness.Balls.GetValueByRef(1);
				ball.Position = new float3(16f, 3f, 0f);
				ref var hinge = ref harness.SpringHingeStates.GetValueByRef(12);
				SpringHingeVelocityPhysics.PrepareVelocity(ref hinge, float3.zero, 0.01f);
				var state = harness.CreateState();

				OwnedMagnetPhysics.Update(ref state, 0.01f);

				Assert.That(state.MagnetStates[20].AttachedBallId, Is.EqualTo(1));
				Assert.That(state.Balls[1].AttachedMagnetId, Is.EqualTo(20));
				Assert.That(CountEvents(harness, EventId.MagnetEventsBallReleased), Is.Zero);
			} finally {
				references.Dispose();
				transforms.Dispose();
			}
		}

		[Test]
		public void EqualDistanceCaptureUsesBallIdIndependentOfRegistrationOrder()
		{
			Assert.That(CaptureFromRegistrationOrder(1, 2), Is.EqualTo(1));
			Assert.That(CaptureFromRegistrationOrder(2, 1), Is.EqualTo(1));
		}

		[Test]
		public void UnsupportedActiveInteractionReleasesOnceAndPreservesMotion()
		{
			using var harness = CreateAttachedHarness(out var references, out var transforms);
			try {
				ref var ball = ref harness.Balls.GetValueByRef(1);
				ball.Velocity = new float3(1f, 2f, 3f);
				ball.AngularMomentum = new float3(4f, 5f, 6f);
				var velocity = ball.Velocity;
				var spin = ball.AngularMomentum;
				var state = harness.CreateState();

				Assert.That(MagnetPhysics.ReleaseOwnedAttachmentForUnsupportedInteraction(
					ref state, ref ball, 77), Is.True);
				Assert.That(MagnetPhysics.ReleaseOwnedAttachmentForUnsupportedInteraction(
					ref state, ref ball, 77), Is.False);

				AssertFloat3(ball.Velocity, velocity);
				AssertFloat3(ball.AngularMomentum, spin);
				Assert.That(ball.AttachedMagnetId, Is.Zero);
				Assert.That(state.MagnetStates[20].AttachedBallId, Is.Zero);
				var released = 0;
				var diagnosed = 0;
				while (harness.EventQueue.TryDequeue(out var eventData)) {
					released += eventData.EventId == EventId.MagnetEventsBallReleased ? 1 : 0;
					diagnosed += eventData.EventId == EventId.PhysicsDiagnosticsUnsupportedOwnedInteraction ? 1 : 0;
				}
				Assert.That(released, Is.EqualTo(1));
				Assert.That(diagnosed, Is.EqualTo(1));
			} finally {
				references.Dispose();
				transforms.Dispose();
			}
		}

		[Test]
		public void TurntableReleasesAttachedBallBeforeApplyingLegacyForce()
		{
			using var harness = CreateAttachedHarness(out var references, out var transforms);
			try {
				var state = harness.CreateState();
				var turntable = new TurntableState {
					Position = float2.zero,
					Radius = 100f,
					Speed = 10f,
					TargetSpeed = 10f,
					MotorOn = true
				};

				TurntablePhysics.Update(77, ref turntable, ref state, PhysicsConstants.PhysFactor);

				Assert.That(state.Balls[1].AttachedMagnetId, Is.Zero);
				Assert.That(state.MagnetStates[20].AttachedBallId, Is.Zero);
				Assert.That(math.lengthsq(state.Balls[1].Velocity), Is.GreaterThan(0f));
				var first = harness.EventQueue.Dequeue();
				var second = harness.EventQueue.Dequeue();
				Assert.That(first.EventId, Is.EqualTo(EventId.MagnetEventsBallReleased));
				Assert.That(second.EventId, Is.EqualTo(EventId.PhysicsDiagnosticsUnsupportedOwnedInteraction));
				Assert.That(second.IntParam, Is.EqualTo(77));
			} finally {
				references.Dispose();
				transforms.Dispose();
			}
		}

		[Test]
		public void PassiveSupportBalancesFullOwnedHoldLoad()
		{
			const float step = PhysicsConstants.PhysFactor;
			var gravity = new float3(0f, -1f, 0f);
			var hinge = CreateHinge(inertia: 10f);
			SpringHingeVelocityPhysics.PrepareVelocity(ref hinge, in gravity, step);
			var magnet = CreateMagnet(stiffness: 10000f, damping: 1000f, maxForce: 10000f);
			var target = new float3(10f, 3f, 0f);
			var ball = CreateBall(1, target, gravity * step);

			Assert.That(OwnedMagnetPhysics.SolveHold(ref ball, ref hinge, in magnet,
				in target, step, out _), Is.True);
			var contact = new CollisionEventData {
				HitNormal = new float3(0f, 1f, 0f),
				HitOrgNormalVelocity = ball.Velocity.y
			};
			BallCollider.HandleStaticContact(ref ball, in contact, 0f, step,
				in gravity, float3.zero);

			Assert.That(ball.Velocity.y, Is.GreaterThanOrEqualTo(-1e-5f));
			Assert.That(hinge.Movement.CommittedMagneticTorque, Is.Not.Zero);
		}

		[TestCase(100)]
		[TestCase(20000)]
		public void ProxyGapValidationMatchesRegardlessOfStaticColliderPosition(int fillerCount)
		{
			var target = new float3(10f, 3f, 0f);
			var ball = CreateBall(1, target, float3.zero);
			var hinge = CreateHinge(inertia: 10f);

			AssertProxyGapPlacement(fillerCount, ProxyPlacement.First, in ball, in hinge, in target, true);
			AssertProxyGapPlacement(fillerCount, ProxyPlacement.Last, in ball, in hinge, in target, true);
			AssertProxyGapPlacement(fillerCount, ProxyPlacement.Missing, in ball, in hinge, in target, false);
			AssertProxyGapPlacement(fillerCount, ProxyPlacement.ForeignOwnerOnly, in ball, in hinge, in target, false);
		}

		[Test]
		public void ProxyGapValidationFailsClosedOnDefaultNativeColliders()
		{
			using var harness = new PhysicsStateHarness();
			var hinge = CreateHinge(inertia: 10f);
			harness.SpringHingeStates.Add(hinge.AnimationItemId, hinge);
			harness.MagnetStates.Add(20, CreateMagnet(stiffness: 100f, damping: 10f, maxForce: 10000f));
			var target = new float3(10f, 3f, 0f);
			var ball = CreateBall(1, target, float3.zero);
			harness.Balls.Add(1, ball);
			var state = harness.CreateState();
			ref var stateHinge = ref state.SpringHingeStates.GetValueByRef(hinge.AnimationItemId);
			SpringHingeVelocityPhysics.PrepareVelocity(ref stateHinge, float3.zero, 0.01f);

			Assert.That(OwnedMagnetPhysics.HasValidProxyGap(in ball, in stateHinge, in target, ref state), Is.False);

			OwnedMagnetPhysics.Update(ref state, 0.01f);

			Assert.That(state.MagnetStates[20].AttachedBallId, Is.Zero);
			Assert.That(state.Balls[1].AttachedMagnetId, Is.Zero);
		}

		[Test]
		public void ProxyGapValidationUsesAnyValidProxyForOwner()
		{
			var target = new float3(10f, 3f, 0f);
			var ball = CreateBall(1, target, float3.zero);
			var hinge = CreateHinge(inertia: 10f);
			var farProxy = CreateCollider(ownerId: 12, centre: new float3(40f, 0f, 0f));
			var matchingProxy = CreateCollider(ownerId: 12, centre: new float3(10f, 0f, 0f));
			var foreignProxy = CreateCollider(ownerId: 99, centre: new float3(10f, 0f, 0f));

			// Second proxy on the same owner matches even when the first fails and another owner sits between them.
			AssertProxyGapWithColliders(in ball, in hinge, in target, true, farProxy, foreignProxy, matchingProxy);

			// First proxy matches and second proxy fails.
			AssertProxyGapWithColliders(in ball, in hinge, in target, true, matchingProxy, farProxy);

			// None of the owner's proxies match, even though a foreign owner's proxy sits on the target.
			AssertProxyGapWithColliders(in ball, in hinge, in target, false, farProxy, foreignProxy);

			// Deep penetration on one proxy still succeeds if another proxy of the same owner has a valid gap.
			var penetratingBall = CreateBall(1, new float3(10f, 3f - PhysicsConstants.PhysTouch * 2f, 0f), float3.zero);
			var borderlineBall = CreateBall(1, new float3(10f, 3f - PhysicsConstants.PhysTouch * 1.25f, 0f), float3.zero);
			var shiftedProxy = CreateCollider(ownerId: 12,
				centre: new float3(10f, -PhysicsConstants.PhysTouch * 0.5f, 0f));
			AssertProxyGapWithColliders(in penetratingBall, in hinge, in target, false, matchingProxy, shiftedProxy);
			AssertProxyGapWithColliders(in borderlineBall, in hinge, in target, true, matchingProxy, shiftedProxy);
		}

		[Test]
		public void OwnedMagnetAcquireHoldAndReleaseTransitionsWithDenseStaticColliders()
		{
			const int fillerCount = 20000;
			using var harness = new PhysicsStateHarness();
			var transforms = new NativeParallelHashMap<int, float4x4>(1, Allocator.Persistent);
			var references = new ColliderReference(ref transforms, Allocator.Persistent);
			try {
				AddFillerStaticColliders(ref references, fillerCount);
				references.Add(CreateCollider());
				harness.SetStaticColliders(ref references);

				var hinge = CreateHinge(inertia: 10f);
				harness.SpringHingeStates.Add(hinge.AnimationItemId, hinge);
				harness.MagnetStates.Add(20, CreateMagnet(stiffness: 1000f, damping: 100f, maxForce: 10000f));
				harness.Balls.Add(1, CreateBall(1, new float3(10f, 3f, 0f), float3.zero));
				var state = harness.CreateState();

				// Acquire with proxy at the end of 20,000 static colliders.
				ref var stateHinge = ref state.SpringHingeStates.GetValueByRef(hinge.AnimationItemId);
				SpringHingeVelocityPhysics.PrepareVelocity(ref stateHinge, float3.zero, 0.01f);
				OwnedMagnetPhysics.Update(ref state, 0.01f);

				Assert.That(state.MagnetStates[20].AttachedBallId, Is.EqualTo(1));
				Assert.That(state.Balls[1].AttachedMagnetId, Is.EqualTo(20));
				Assert.That(CountEvents(harness, EventId.MagnetEventsBallGrabbed), Is.EqualTo(1));

				// Hold while beyond grab radius (within release hysteresis) and valid proxy gap.
				ref var heldBall = ref state.Balls.GetValueByRef(1);
				heldBall.Position = new float3(16f, 3f, 0f);
				heldBall.Velocity = float3.zero;
				SpringHingeVelocityPhysics.PrepareVelocity(ref stateHinge, float3.zero, 0.01f);
				OwnedMagnetPhysics.Update(ref state, 0.01f);

				Assert.That(state.MagnetStates[20].AttachedBallId, Is.EqualTo(1));
				Assert.That(state.Balls[1].AttachedMagnetId, Is.EqualTo(20));
				Assert.That(CountEvents(harness, EventId.MagnetEventsBallReleased), Is.Zero);

				// Release when proxy gap becomes invalid (ball penetrates past -PhysTouch).
				heldBall.Position = new float3(10f, 3f - PhysicsConstants.PhysTouch * 2f, 0f);
				heldBall.Velocity = float3.zero;
				SpringHingeVelocityPhysics.PrepareVelocity(ref stateHinge, float3.zero, 0.01f);
				OwnedMagnetPhysics.Update(ref state, 0.01f);

				Assert.That(state.MagnetStates[20].AttachedBallId, Is.Zero);
				Assert.That(state.Balls[1].AttachedMagnetId, Is.Zero);
				Assert.That(CountEvents(harness, EventId.MagnetEventsBallReleased), Is.EqualTo(1));
			} finally {
				references.Dispose();
				transforms.Dispose();
			}
		}

		[Test]
		public void ProxyGapValidationRejectsNaNAndHonorsExactThresholds()
		{
			var hinge = CreateHinge(inertia: 10f);
			AssertPositiveThresholdAndNaNProxyGap(in hinge);
			AssertNegativeThresholdProxyGap(in hinge);
		}

		[Test]
		public void ProxyGapLookupScalesInvariantlyWithStaticColliderCount()
		{
			const int smallCount = 100;
			const int largeCount = 20000;
			const int iterations = 4000;
			var minFloorTicks = (long)(Stopwatch.Frequency * 0.002);

			foreach (var placement in new[] { ProxyPlacement.First, ProxyPlacement.Last, ProxyPlacement.Missing }) {
				var expected = placement != ProxyPlacement.Missing;
				MeasureInterleavedProxyGapMedianTicks(smallCount, largeCount, placement, iterations, expected,
					out var smallTicks, out var largeTicks);
				var smallUs = smallTicks * 1_000_000.0 / Stopwatch.Frequency;
				var largeUs = largeTicks * 1_000_000.0 / Stopwatch.Frequency;

				TestContext.WriteLine(
					$"HasValidProxyGap [{placement}] ({iterations} calls): {smallCount} colliders = {smallUs:F1} us, {largeCount} colliders = {largeUs:F1} us");

				Assert.That(largeTicks, Is.LessThanOrEqualTo(System.Math.Max(smallTicks * 4L, minFloorTicks)),
					$"HasValidProxyGap [{placement}] should be invariant to total static collider count ({smallCount}: {smallUs:F1} us vs {largeCount}: {largeUs:F1} us).");
			}
		}

		private static MagnetState CreateMagnet(float stiffness, float damping, float maxForce)
		{
			return new MagnetState {
				Radius = 30f,
				Strength = 1000f,
				EffectiveCurrent = 1f,
				EffectiveStrength = 1000f,
				PoleRadius = 5f,
				GrabRadius = 5f,
				MagnetType = MagnetType.Spatial,
				Profile = MagnetForceProfile.Physical,
				CoupleToHinge = true,
				HingeOwnerId = 12,
				LocalPoleArm = new float3(10f, 0f, 0f),
				LocalHeldCentreArm = new float3(10f, 3f, 0f),
				HoldStiffness = stiffness,
				HoldDamping = damping,
				MaxHoldForce = maxForce,
				IsEnabled = true,
				CommandedPower = 1f
			};
		}

		private static float MeasureLoadedPeriod(float radius, float step)
		{
			var hinge = CreateHinge(inertia: 4f, stiffness: 200f, angle: 0.05f);
			var magnet = CreateMagnet(stiffness: 5e5f, damping: 1400f, maxForce: 1e9f);
			var referenceArm = new float3(radius, 0f, 0f);
			var initialTarget = SpringHingeVelocityPhysics.RotateAroundAxis(in referenceArm,
				hinge.Static.Axis, hinge.Movement.Angle);
			var ball = CreateBall(1, initialTarget, float3.zero);
			var previousAngle = hinge.Movement.Angle;
			var firstDownwardCrossing = -1f;
			var elapsed = 0f;
			for (var i = 0; i < 25000; i++) {
				SpringHingeVelocityPhysics.PrepareVelocity(ref hinge, float3.zero, step);
				var target = SpringHingeVelocityPhysics.RotateAroundAxis(in referenceArm,
					hinge.Static.Axis, hinge.Movement.Angle);
				OwnedMagnetPhysics.SolveHold(ref ball, ref hinge, in magnet, in target,
					step, out var saturated);
				Assert.That(saturated, Is.False);
				ball.Position += ball.Velocity * step;
				SpringHingeDisplacementPhysics.UpdateDisplacement(ref hinge, step);
				elapsed += step;
				if (previousAngle > 0f && hinge.Movement.Angle <= 0f) {
					var crossing = elapsed - step * (-hinge.Movement.Angle)
						/ (previousAngle - hinge.Movement.Angle);
					if (firstDownwardCrossing >= 0f) {
						return crossing - firstDownwardCrossing;
					}
					firstDownwardCrossing = crossing;
				}
				previousAngle = hinge.Movement.Angle;
			}
			Assert.Fail("Loaded hinge did not complete a measured period.");
			return float.NaN;
		}

		private static SpringHingeState CreateHinge(float inertia, float stiffness = 0f,
			float angle = 0f)
		{
			return new SpringHingeState(12, new SpringHingeStaticState {
				OwnerId = 12,
				Pivot = float3.zero,
				Axis = new float3(0f, 0f, 1f),
				Mass = 1f,
				Inertia = inertia,
				EquilibriumAngle = 0f,
				Stiffness = stiffness,
				MinimumAngle = -math.PI,
				MaximumAngle = math.PI
			}, new SpringHingeMovementState { Angle = angle });
		}

		private static SpringHingeCollider CreateCollider()
			=> CreateCollider(12, new float3(10f, 0f, 0f));

		private static SpringHingeCollider CreateCollider(int ownerId, float3 centre)
		{
			var pivot = float3.zero;
			var extents = new float3(5f, 2f, 2f);
			var x = new float3(1f, 0f, 0f);
			var y = new float3(0f, 1f, 0f);
			var z = new float3(0f, 0f, 1f);
			return new SpringHingeCollider(ownerId, in pivot, in centre, in extents,
				in x, in y, in z, new ColliderInfo { ItemId = ownerId });
		}

		private enum ProxyPlacement
		{
			First,
			Last,
			Missing,
			ForeignOwnerOnly
		}

		private static void AddFillerStaticColliders(ref ColliderReference references, int count)
		{
			var info = new ColliderInfo { ItemId = 999 };
			for (var i = 0; i < count; i++) {
				references.Add(new PointCollider(new float3(i, -100f, 0f), info), float4x4.identity);
			}
		}

		private static void PopulateProxyPlacement(ref ColliderReference references, int fillerCount,
			ProxyPlacement placement)
		{
			switch (placement) {
				case ProxyPlacement.First:
					references.Add(CreateCollider());
					AddFillerStaticColliders(ref references, fillerCount);
					break;
				case ProxyPlacement.Last:
					AddFillerStaticColliders(ref references, fillerCount);
					references.Add(CreateCollider());
					break;
				case ProxyPlacement.Missing:
					AddFillerStaticColliders(ref references, fillerCount);
					break;
				case ProxyPlacement.ForeignOwnerOnly:
					AddFillerStaticColliders(ref references, fillerCount);
					references.Add(CreateCollider(ownerId: 99, centre: new float3(10f, 0f, 0f)));
					break;
				default:
					throw new ArgumentOutOfRangeException(nameof(placement), placement, null);
			}
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		private static void AssertProxyGapWithColliders(in BallState ball, in SpringHingeState hinge,
			in float3 target, bool expectedValid, params SpringHingeCollider[] proxies)
		{
			using var harness = new PhysicsStateHarness();
			var transforms = new NativeParallelHashMap<int, float4x4>(1, Allocator.Persistent);
			var references = new ColliderReference(ref transforms, Allocator.Persistent);
			try {
				for (var i = 0; i < proxies.Length; i++) {
					references.Add(proxies[i]);
				}
				harness.SetStaticColliders(ref references);
				var state = harness.CreateState();

				Assert.That(OwnedMagnetPhysics.HasValidProxyGap(in ball, in hinge, in target, ref state),
					Is.EqualTo(expectedValid));
			} finally {
				references.Dispose();
				transforms.Dispose();
			}
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		private static void AssertPositiveThresholdAndNaNProxyGap(in SpringHingeState hinge)
		{
			// Exact +PhysTouch target boundary (extents.y == 0, radius == 0 => Separation == +PhysTouch).
			using var harness = new PhysicsStateHarness();
			var transforms = new NativeParallelHashMap<int, float4x4>(1, Allocator.Persistent);
			var references = new ColliderReference(ref transforms, Allocator.Persistent);
			try {
				var pivot = float3.zero;
				var centre = new float3(10f, 0f, 0f);
				var extents = new float3(5f, 0f, 2f);
				var x = new float3(1f, 0f, 0f);
				var y = new float3(0f, 1f, 0f);
				var z = new float3(0f, 0f, 1f);
				var collider = new SpringHingeCollider(12, in pivot, in centre, in extents,
					in x, in y, in z, new ColliderInfo { ItemId = 12 });
				references.Add(collider);
				harness.SetStaticColliders(ref references);
				var state = harness.CreateState();

				var exactPositiveTarget = new float3(10f, PhysicsConstants.PhysTouch, 0f);
				var outsidePositiveTarget = new float3(10f, PhysicsConstants.PhysTouch + 1e-4f, 0f);
				var ball = new BallState { Id = 1, Position = exactPositiveTarget, Mass = 1f, Radius = 0f };

				Assert.That(collider.Distance(in hinge, in exactPositiveTarget, ball.Radius).Separation,
					Is.EqualTo(PhysicsConstants.PhysTouch));
				Assert.That(OwnedMagnetPhysics.HasValidProxyGap(in ball, in hinge, in exactPositiveTarget, ref state),
					Is.True);
				Assert.That(OwnedMagnetPhysics.HasValidProxyGap(in ball, in hinge, in outsidePositiveTarget, ref state),
					Is.False);

				var nanTarget = new float3(10f, float.NaN, 0f);
				var nanBall = new BallState { Id = 1, Position = new float3(10f, float.NaN, 0f), Mass = 1f, Radius = 0f };
				var nanRadiusBall = new BallState { Id = 1, Position = exactPositiveTarget, Mass = 1f, Radius = float.NaN };
				Assert.That(OwnedMagnetPhysics.HasValidProxyGap(in ball, in hinge, in nanTarget, ref state),
					Is.False);
				Assert.That(OwnedMagnetPhysics.HasValidProxyGap(in nanBall, in hinge, in exactPositiveTarget, ref state),
					Is.False);
				Assert.That(OwnedMagnetPhysics.HasValidProxyGap(in nanRadiusBall, in hinge, in exactPositiveTarget, ref state),
					Is.False);
			} finally {
				references.Dispose();
				transforms.Dispose();
			}
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		private static void AssertNegativeThresholdProxyGap(in SpringHingeState hinge)
		{
			// Exact -PhysTouch boundary on both targetGap and currentGap (point on box face => Separation == -radius).
			using var harness = new PhysicsStateHarness();
			var transforms = new NativeParallelHashMap<int, float4x4>(1, Allocator.Persistent);
			var references = new ColliderReference(ref transforms, Allocator.Persistent);
			try {
				var collider = CreateCollider();
				references.Add(collider);
				harness.SetStaticColliders(ref references);
				var state = harness.CreateState();

				var surfacePoint = new float3(10f, 2f, 0f);
				var exactBall = new BallState {
					Id = 1,
					Position = surfacePoint,
					Mass = 1f,
					Radius = PhysicsConstants.PhysTouch
				};
				var pastThresholdBall = new BallState {
					Id = 1,
					Position = new float3(10f, 2f - 1e-4f, 0f),
					Mass = 1f,
					Radius = PhysicsConstants.PhysTouch
				};

				Assert.That(collider.Distance(in hinge, in surfacePoint, exactBall.Radius).Separation,
					Is.EqualTo(-PhysicsConstants.PhysTouch));
				Assert.That(OwnedMagnetPhysics.HasValidProxyGap(in exactBall, in hinge, in surfacePoint, ref state),
					Is.True);
				Assert.That(OwnedMagnetPhysics.HasValidProxyGap(in pastThresholdBall, in hinge, in surfacePoint, ref state),
					Is.False);

				var pastNegativeTarget = new float3(10f, 2f - 1e-4f, 0f);
				Assert.That(OwnedMagnetPhysics.HasValidProxyGap(in exactBall, in hinge, in pastNegativeTarget, ref state),
					Is.False);
			} finally {
				references.Dispose();
				transforms.Dispose();
			}
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		private static void AssertProxyGapPlacement(int fillerCount, ProxyPlacement placement,
			in BallState ball, in SpringHingeState hinge, in float3 target, bool expectedValid)
		{
			using var harness = new PhysicsStateHarness();
			var transforms = new NativeParallelHashMap<int, float4x4>(1, Allocator.Persistent);
			var references = new ColliderReference(ref transforms, Allocator.Persistent);
			try {
				PopulateProxyPlacement(ref references, fillerCount, placement);
				harness.SetStaticColliders(ref references);
				harness.SpringHingeStates.Add(hinge.AnimationItemId, hinge);
				harness.MagnetStates.Add(20, CreateMagnet(stiffness: 100f, damping: 10f, maxForce: 10000f));
				harness.Balls.Add(1, ball);
				var state = harness.CreateState();
				ref var stateHinge = ref state.SpringHingeStates.GetValueByRef(hinge.AnimationItemId);
				SpringHingeVelocityPhysics.PrepareVelocity(ref stateHinge, float3.zero, 0.01f);

				Assert.That(OwnedMagnetPhysics.HasValidProxyGap(in ball, in stateHinge, in target, ref state),
					Is.EqualTo(expectedValid),
					$"Expected HasValidProxyGap == {expectedValid} for {placement} with {fillerCount} static colliders.");

				OwnedMagnetPhysics.Update(ref state, 0.01f);

				Assert.That(state.MagnetStates[20].AttachedBallId, Is.EqualTo(expectedValid ? 1 : 0),
					$"Expected AttachedBallId == {(expectedValid ? 1 : 0)} for {placement} with {fillerCount} static colliders.");
			} finally {
				references.Dispose();
				transforms.Dispose();
			}
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		private static void MeasureInterleavedProxyGapMedianTicks(int smallFillerCount, int largeFillerCount,
			ProxyPlacement placement, int iterations, bool expectedValid,
			out long smallMedianTicks, out long largeMedianTicks)
		{
			const int samples = 5;
			using var harness = new PhysicsStateHarness();
			var smallTransforms = new NativeParallelHashMap<int, float4x4>(1, Allocator.Persistent);
			var smallReferences = new ColliderReference(ref smallTransforms, Allocator.Persistent);
			var largeTransforms = new NativeParallelHashMap<int, float4x4>(1, Allocator.Persistent);
			var largeReferences = new ColliderReference(ref largeTransforms, Allocator.Persistent);
			var smallColliders = default(NativeColliders);
			var largeColliders = default(NativeColliders);
			var hasSmallColliders = false;
			var hasLargeColliders = false;
			try {
				PopulateProxyPlacement(ref smallReferences, smallFillerCount, placement);
				smallColliders = new NativeColliders(ref smallReferences, Allocator.Persistent);
				hasSmallColliders = true;
				PopulateProxyPlacement(ref largeReferences, largeFillerCount, placement);
				largeColliders = new NativeColliders(ref largeReferences, Allocator.Persistent);
				hasLargeColliders = true;

				var hinge = CreateHinge(inertia: 10f);
				var target = new float3(10f, 3f, 0f);
				var ball = CreateBall(1, target, float3.zero);
				var state = harness.CreateState();

				// Warmup both sizes
				for (var i = 0; i < 64; i++) {
					state.Colliders = smallColliders;
					Assert.That(OwnedMagnetPhysics.HasValidProxyGap(in ball, in hinge, in target, ref state),
						Is.EqualTo(expectedValid));
					state.Colliders = largeColliders;
					Assert.That(OwnedMagnetPhysics.HasValidProxyGap(in ball, in hinge, in target, ref state),
						Is.EqualTo(expectedValid));
				}

				var smallTimings = new long[samples];
				var largeTimings = new long[samples];
				for (var s = 0; s < samples; s++) {
					if ((s & 1) == 0) {
						state.Colliders = smallColliders;
						smallTimings[s] = MeasureProxyGapBatchTicks(in ball, in hinge, in target, ref state,
							iterations, expectedValid);
						state.Colliders = largeColliders;
						largeTimings[s] = MeasureProxyGapBatchTicks(in ball, in hinge, in target, ref state,
							iterations, expectedValid);
					} else {
						state.Colliders = largeColliders;
						largeTimings[s] = MeasureProxyGapBatchTicks(in ball, in hinge, in target, ref state,
							iterations, expectedValid);
						state.Colliders = smallColliders;
						smallTimings[s] = MeasureProxyGapBatchTicks(in ball, in hinge, in target, ref state,
							iterations, expectedValid);
					}
				}

				state.Colliders = default;
				Array.Sort(smallTimings);
				Array.Sort(largeTimings);
				smallMedianTicks = smallTimings[samples / 2];
				largeMedianTicks = largeTimings[samples / 2];
			} finally {
				if (hasLargeColliders) {
					largeColliders.Dispose();
				}
				if (hasSmallColliders) {
					smallColliders.Dispose();
				}
				largeReferences.Dispose();
				largeTransforms.Dispose();
				smallReferences.Dispose();
				smallTransforms.Dispose();
			}
		}

		private static long MeasureProxyGapBatchTicks(in BallState ball, in SpringHingeState hinge,
			in float3 target, ref PhysicsState state, int iterations, bool expectedValid)
		{
			var start = Stopwatch.GetTimestamp();
			var validCount = 0;
			for (var i = 0; i < iterations; i++) {
				if (OwnedMagnetPhysics.HasValidProxyGap(in ball, in hinge, in target, ref state)) {
					validCount++;
				}
			}
			var elapsed = Stopwatch.GetTimestamp() - start;
			Assert.That(validCount, Is.EqualTo(expectedValid ? iterations : 0));
			return elapsed;
		}

		private static PhysicsStateHarness CreateAttachedHarness(out ColliderReference references,
			out NativeParallelHashMap<int, float4x4> transforms)
		{
			var harness = new PhysicsStateHarness();
			transforms = new NativeParallelHashMap<int, float4x4>(1, Allocator.Temp);
			references = new ColliderReference(ref transforms, Allocator.Temp);
			var hinge = CreateHinge(inertia: 10f);
			harness.SpringHingeStates.Add(hinge.AnimationItemId, hinge);
			references.Add(CreateCollider());
			harness.SetStaticColliders(ref references);
			var magnet = CreateMagnet(stiffness: 1000f, damping: 100f, maxForce: 10000f);
			magnet.AttachedBallId = 1;
			var ball = CreateBall(1, new float3(10f, 3f, 0f), float3.zero);
			ball.AttachedMagnetId = 20;
			harness.Balls.Add(1, ball);
			var bitIndex = harness.InsideOfs.GetOrCreateBitIndex(1);
			magnet.GrabbedBalls.SetBits(bitIndex, true);
			harness.MagnetStates.Add(20, magnet);
			return harness;
		}

		private static int CaptureFromRegistrationOrder(int firstBallId, int secondBallId)
		{
			using var harness = new PhysicsStateHarness();
			var transforms = new NativeParallelHashMap<int, float4x4>(1, Allocator.Temp);
			var references = new ColliderReference(ref transforms, Allocator.Temp);
			try {
				var hinge = CreateHinge(inertia: 10f);
				harness.SpringHingeStates.Add(hinge.AnimationItemId, hinge);
				references.Add(CreateCollider());
				harness.SetStaticColliders(ref references);
				harness.MagnetStates.Add(20,
					CreateMagnet(stiffness: 1000f, damping: 100f, maxForce: 10000f));
				harness.Balls.Add(firstBallId, CreateBall(firstBallId,
					firstBallId == 1 ? new float3(9f, 3f, 0f) : new float3(11f, 3f, 0f),
					float3.zero));
				harness.Balls.Add(secondBallId, CreateBall(secondBallId,
					secondBallId == 1 ? new float3(9f, 3f, 0f) : new float3(11f, 3f, 0f),
					float3.zero));
				ref var stateHinge = ref harness.SpringHingeStates.GetValueByRef(hinge.AnimationItemId);
				SpringHingeVelocityPhysics.PrepareVelocity(ref stateHinge, float3.zero, 0.01f);
				var state = harness.CreateState();

				OwnedMagnetPhysics.Update(ref state, 0.01f);

				return state.MagnetStates[20].AttachedBallId;
			} finally {
				references.Dispose();
				transforms.Dispose();
			}
		}

		private static int CountEvents(PhysicsStateHarness harness, EventId eventId)
		{
			var count = 0;
			while (harness.EventQueue.TryDequeue(out var eventData)) {
				if (eventData.EventId == eventId) {
					count++;
				}
			}
			return count;
		}

		private static BallState CreateBall(int id, in float3 position, in float3 velocity)
			=> new() { Id = id, Position = position, Velocity = velocity, Mass = 1f, Radius = 1f };

		private static float ProjectedAngularMomentum(in BallState ball, in SpringHingeState hinge)
			=> math.dot(hinge.Static.Axis, math.cross(ball.Position - hinge.Static.Pivot,
				ball.Mass * ball.Velocity) + ball.AngularMomentum)
			   + hinge.Static.Inertia * hinge.Movement.AngularVelocity;

		private static void AssertFloat3(in float3 actual, in float3 expected)
		{
			Assert.That(actual.x, Is.EqualTo(expected.x).Within(2e-5f));
			Assert.That(actual.y, Is.EqualTo(expected.y).Within(2e-5f));
			Assert.That(actual.z, Is.EqualTo(expected.z).Within(2e-5f));
		}
	}
}
