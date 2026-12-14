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

using System;
using System.Diagnostics;
using System.Reflection;
using NativeTrees;
using NUnit.Framework;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEngine;
using VisualPinball.Unity.Simulation;
using Object = UnityEngine.Object;
using Random = Unity.Mathematics.Random;

namespace VisualPinball.Unity.Test
{
	public class PhysicsStateEnvTests
	{
		private static readonly FieldInfo ContextField =
			typeof(PhysicsEngine).GetField("_ctx", BindingFlags.Instance | BindingFlags.NonPublic);

		private sealed class EngineThreadingFixture : IDisposable
		{
			internal readonly GameObject Root;
			internal readonly PlayfieldComponent Playfield;
			internal readonly PhysicsEngine Engine;
			internal readonly PhysicsEngineContext Context;
			internal readonly PhysicsEngineThreading Threading;

			internal EngineThreadingFixture(string name, ulong startTimeUsec = 0, float gravityStrength = 0.75f)
			{
				Root = new GameObject(name);
				Root.SetActive(false);
				Playfield = Root.AddComponent<PlayfieldComponent>();
				Engine = Root.AddComponent<PhysicsEngine>();
				Context = (PhysicsEngineContext)ContextField.GetValue(Engine);

				var transforms = new NativeParallelHashMap<int, float4x4>(0, Allocator.Temp);
				var colliders = new ColliderReference(ref transforms, Allocator.Temp);
				var empty = new ColliderReference(ref transforms, Allocator.Temp, true);
				try {
					Context.PhysicsEnv = new PhysicsEnv(startTimeUsec, Playfield, gravityStrength);
					Context.InsideOfs = new InsideOfs(Allocator.Persistent);
					Context.Rolling = new RollingPhysicsState(4, 64, Allocator.Persistent);
					Context.Colliders = new NativeColliders(ref colliders, Allocator.Persistent);
					Context.KinematicColliders = new NativeColliders(ref empty, Allocator.Persistent);
					Context.KinematicCollidersAtIdentity = new NativeColliders(ref empty, Allocator.Persistent);
					Context.KinematicColliderLookups = new NativeParallelHashMap<int, NativeColliderIds>(0, Allocator.Persistent);
					Context.ElasticityOverVelocityLUTs = new NativeParallelHashMap<int, FixedList512Bytes<float>>(0, Allocator.Persistent);
					Context.FrictionOverVelocityLUTs = new NativeParallelHashMap<int, FixedList512Bytes<float>>(0, Allocator.Persistent);
					var bounds = new AABB(new float3(-100f), new float3(200f));
					Context.Octree = new NativeOctree<int>(bounds, 16, 8, Allocator.Persistent);
					Context.KinematicOctree = new NativeOctree<int>(bounds, 16, 8, Allocator.Persistent);
					Context.PhysicsCycle = new PhysicsCycle(Allocator.Persistent);
					Context.SimulationNativeResourcesCreated = true;
					Context.IsInitialized = true;
				} finally {
					empty.Dispose();
					colliders.Dispose();
					transforms.Dispose();
				}

				Threading = new PhysicsEngineThreading(Engine, Context, null, Array.Empty<IKinematicTransformComponent>(), float4x4.identity);
			}

			public void Dispose()
			{
				// Root stayed inactive so PhysicsEngine.OnDestroy won't fire; dispose the engine's own context directly.
				Context.Dispose();
				Object.DestroyImmediate(Root);
			}
		}

		[Test]
		public void LateRefreshTakesBallsAndPoweredFlippersFromOneNewSnapshot()
		{
			using var fixture = new EngineThreadingFixture("Late refresh");
			using var state = new SimulationState();
			var context = fixture.Context;
			context.SimulationState = state;
			var ball = new GameObject("Ball");
			ball.transform.SetParent(fixture.Root.transform);
			context.BallComponents.Add(1, ball.AddComponent<BallComponent>());
			var flipper = fixture.Root.AddComponent<FlipperComponent>();
			context.FlipperStates.Ref.TryAdd(2, default);
			context.FloatAnimatedComponents.Add(2, flipper);
			var threading = new PhysicsEngineThreading(fixture.Engine, context, null, Array.Empty<IKinematicTransformComponent>(), float4x4.identity);

			ref var snapshot = ref state.GetWriteBuffer();
			snapshot.BallCount = 1;
			snapshot.BallSnapshots[0] = new SimulationState.BallSnapshot {
				Id = 1, Position = new float3(100, 100, 30), Orientation = float3x3.identity
			};
			snapshot.FloatAnimationCount = 1;
			snapshot.FloatAnimations[0] = new SimulationState.FloatAnimation { ItemId = 2, Value = -0.5f, PoweredDirection = -1 };
			var angle = 0f;
			flipper.OnAnimationValueChanged += value => angle = value;
			state.PublishWriteBuffer();
			threading.RefreshPlayfieldMovements();
			Assert.That(ball.transform.localPosition, Is.Not.EqualTo(Vector3.zero));
			Assert.That(angle, Is.EqualTo(-0.5f));

			ball.transform.localPosition = Vector3.zero;
			threading.RefreshPlayfieldMovements();
			Assert.That(ball.transform.localPosition, Is.EqualTo(Vector3.zero), "Same publication should be skipped");
		}

		[TestCase(0, 2)] // capture
		[TestCase(2, 2)] // held
		[TestCase(2, 0)] // release
		public void LateRefreshKeepsHeldBallWithItsOwner(int initialMagnet, int newerMagnet)
		{
			using var fixture = new EngineThreadingFixture("Late refresh with magnet");
			using var state = new SimulationState();
			var context = fixture.Context;
			context.SimulationState = state;
			context.UseExternalTiming = true;
			var ball = new GameObject("Ball");
			ball.transform.SetParent(fixture.Root.transform);
			context.BallComponents.Add(1, ball.AddComponent<BallComponent>());

			void Publish(int magnet, float x)
			{
				context.BallStates.Ref[1] = new BallState {
					Id = 1, Position = new float3(x, 100, 30), BallOrientationForUnity = float3x3.identity,
					AttachedMagnetId = magnet
				};
				fixture.Threading.SnapshotAnimations(ref state.GetWriteBuffer());
				state.PublishWriteBuffer();
			}

			Publish(initialMagnet, 100);
			fixture.Threading.ApplyMovements();
			var original = ball.transform.localPosition;
			Publish(newerMagnet, 200);
			fixture.Threading.RefreshPlayfieldMovements();
			Assert.That(ball.transform.localPosition, Is.EqualTo(original));
			fixture.Threading.ApplyMovements();
			Assert.That(ball.transform.localPosition, Is.Not.EqualTo(original));
		}

		[Test]
		public void PhysicsStateSizeIsCompactWithoutInlineCabinetState()
		{
			var stateSize = UnsafeUtility.SizeOf<PhysicsState>();
			var stepEnvSize = UnsafeUtility.SizeOf<PhysicsStepEnv>();
			var fullEnvSize = UnsafeUtility.SizeOf<PhysicsEnv>();
			var nudgeSize = UnsafeUtility.SizeOf<NudgeState>();
			var plungerSize = UnsafeUtility.SizeOf<PlungerInputState>();

			TestContext.WriteLine(
				$"SizeOf<PhysicsState>={stateSize} B, SizeOf<PhysicsStepEnv>={stepEnvSize} B, " +
				$"SizeOf<PhysicsEnv>={fullEnvSize} B (NudgeState={nudgeSize} B, PlungerInputState={plungerSize} B)");

			Assert.That(stepEnvSize, Is.LessThanOrEqualTo(32), "PhysicsStepEnv should stay compact (Gravity, CurPhysicsFrameTime, TimeMsec, Random)");
			Assert.That(stateSize, Is.LessThan(2048), "PhysicsState must not embed PhysicsEnv inline");
			Assert.That(stateSize, Is.LessThan(fullEnvSize), "PhysicsState must stay smaller than the full cabinet PhysicsEnv");
		}

		[Test]
		public unsafe void UpdateStateMutatesInPlaceAndPreservesBatchStartTimestamps()
		{
			using var fixture = new EngineThreadingFixture("PhysicsStateEnvTests InPlace", startTimeUsec: 5000);
			var context = fixture.Context;
			context.PhysicsEnv.TimeMsec = 5;
			context.PhysicsEnv.Random = new Random(4242u);
			var expectedRandomState = context.PhysicsEnv.Random.state;
			context.SwapBallCollisionHandling = true;

			ref var state = ref context.UpdateState();

			Assert.That((IntPtr)UnsafeUtility.AddressOf(ref state), Is.EqualTo((IntPtr)UnsafeUtility.AddressOf(ref context.PhysicsState)),
				"UpdateState must return a reference to the persistent context.PhysicsState");
			Assert.That(state.Env.CurPhysicsFrameTime, Is.EqualTo(5000UL));
			Assert.That(state.Env.TimeMsec, Is.EqualTo(5u));
			Assert.That(state.Env.Gravity, Is.EqualTo(context.PhysicsEnv.Gravity));
			Assert.That(state.Env.Random.state, Is.EqualTo(expectedRandomState));
			Assert.That(state.SwapBallCollisionHandling, Is.True);

			state.SwapBallCollisionHandling = false;

			PhysicsUpdate.Execute(
				ref state,
				ref context.PhysicsEnv,
				ref context.OverlappingColliders,
				ref context.KinematicOctree,
				ref context.PhysicsCycle,
				15000UL);

			Assert.That(context.PhysicsEnv.CurPhysicsFrameTime, Is.EqualTo(15000UL));
			Assert.That(context.PhysicsEnv.TimeMsec, Is.EqualTo(9u));
			Assert.That(state.Env.CurPhysicsFrameTime, Is.EqualTo(5000UL),
				"state.Env must preserve the batch-start CurPhysicsFrameTime across catch-up substeps");
			Assert.That(state.Env.TimeMsec, Is.EqualTo(5u),
				"state.Env must preserve the batch-start TimeMsec across catch-up substeps");

			ref var refreshed = ref context.UpdateState();
			Assert.That(refreshed.Env.CurPhysicsFrameTime, Is.EqualTo(15000UL));
			Assert.That(refreshed.Env.TimeMsec, Is.EqualTo(9u));
			Assert.That(refreshed.SwapBallCollisionHandling, Is.True,
				"UpdateState must re-sync SwapBallCollisionHandling from context");
		}

		[Test]
		public void ExecuteTickAndSingleThreadedUpdatePreserveBatchSemanticsAcrossSnapAndReentrantMutate()
		{
			// Threaded tick path: SnapKinematicPose runs before UpdateState(), InputAction sees batch-start time,
			// and PhysicsState.Env stays at batch-start time after ExecuteTick catch-up.
			using (var threaded = new EngineThreadingFixture("PhysicsStateEnvTests Threaded", startTimeUsec: 5000)) {
				threaded.Context.UseExternalTiming = true;
				threaded.Context.KinematicTransforms.Ref[10] = float4x4.identity;
				// Small isolated delta triggers SnapKinematicPose during ApplyPendingKinematicTransforms.
				threaded.Context.PendingKinematicTransforms.Ref[10] = new KinematicTransformSample {
					Matrix = float4x4.Translate(new float3(0.5f, 0f, 0f)),
					SampleTimeUsec = 5000UL
				};

				ulong observedActionTime = ulong.MaxValue;
				var observedSnapMatrix = float4x4.zero;
				threaded.Engine.Schedule((ref PhysicsState s) => {
					observedActionTime = s.Env.CurPhysicsFrameTime;
					observedSnapMatrix = s.KinematicTransforms[10];
				});

				threaded.Threading.ExecuteTick(15000UL);

				var expectedSnapMatrix = float4x4.Translate(new float3(0.5f, 0f, 0f));
				Assert.That(observedActionTime, Is.EqualTo(5000UL),
					"Queued input actions must see the batch-start CurPhysicsFrameTime");
				Assert.That(observedSnapMatrix, Is.EqualTo(expectedSnapMatrix),
					"SnapKinematicPose must run before UpdateState and queued input actions");
				Assert.That(threaded.Context.PhysicsEnv.CurPhysicsFrameTime, Is.EqualTo(15000UL));
				Assert.That(threaded.Context.PhysicsState.Env.CurPhysicsFrameTime, Is.EqualTo(5000UL),
					"Persistent PhysicsState.Env must stay at batch-start time until the next tick");
				Assert.That(threaded.Context.KinematicTransforms.Ref[10], Is.EqualTo(expectedSnapMatrix));
			}

			// Single-threaded tick path: reentrant MutateState inside a scheduled action runs with an isolated
			// snapshot at the post-batch time without clobbering PhysicsEngineContext.PhysicsState.
			using (var singleThreaded = new EngineThreadingFixture("PhysicsStateEnvTests SingleThreaded", startTimeUsec: 5000)) {
				singleThreaded.Context.UseExternalTiming = false;
				ulong reentrantObservedTime = 0UL;
				singleThreaded.Context.ScheduledActions.Add(new PhysicsEngineContext.ScheduledAction(10000UL, () => {
					singleThreaded.Engine.MutateState((ref PhysicsState localState) => {
						reentrantObservedTime = localState.Env.CurPhysicsFrameTime;
					});
				}));

				singleThreaded.Threading.ExecutePhysicsUpdate(15000UL);

				Assert.That(singleThreaded.Context.PhysicsEnv.CurPhysicsFrameTime, Is.EqualTo(15000UL));
				Assert.That(reentrantObservedTime, Is.EqualTo(15000UL),
					"Reentrant MutateState after PhysicsUpdate.Execute must see the updated PhysicsEnv timestamp");
				Assert.That(singleThreaded.Context.PhysicsState.Env.CurPhysicsFrameTime, Is.EqualTo(5000UL),
					"Reentrant MutateState must not overwrite the persistent PhysicsState snapshot");
			}
		}

		[Test]
		public void BatchLocalRandomProducesDeterministicCollisionScatterWithoutMutatingPhysicsEnv()
		{
			using var fixture = new EngineThreadingFixture("PhysicsStateEnvTests RNG");
			var context = fixture.Context;
			context.PhysicsEnv.Random = new Random(98765u);
			var initialRandomState = context.PhysicsEnv.Random.state;

			var material = new PhysicsMaterialData {
				Elasticity = 0.8f,
				ElasticityFalloff = 0f,
				Friction = 0f,
				ScatterAngleRad = math.radians(15f)
			};
			var collEvent = CollisionEventData.None;
			var hitNormal = new float3(0f, 1f, 0f);
			var initialBall = new BallState {
				Id = 1,
				Mass = 1f,
				Radius = 25f,
				Position = new float3(0f, 25f, 25f),
				Velocity = new float3(0f, -10f, 0f)
			};

			ref var firstBatch = ref context.UpdateState();
			var firstBall = initialBall;
			BallCollider.Collide3DWall(ref firstBall, in material, in collEvent, in hitNormal, ref firstBatch);

			Assert.That(math.abs(firstBall.Velocity.x), Is.GreaterThan(1e-5f),
				"Non-zero scatter angle must deflect the post-collision velocity via state.Env.Random");
			Assert.That(context.PhysicsEnv.Random.state, Is.EqualTo(initialRandomState),
				"Mutating state.Env.Random during collision scatter must not mutate _ctx.PhysicsEnv.Random");
			Assert.That(firstBatch.Env.Random.state, Is.Not.EqualTo(initialRandomState));

			ref var secondBatch = ref context.UpdateState();
			var secondBall = initialBall;
			BallCollider.Collide3DWall(ref secondBall, in material, in collEvent, in hitNormal, ref secondBatch);

			Assert.That(secondBall.Velocity, Is.EqualTo(firstBall.Velocity),
				"Reloading batch-local Random from unchanged _ctx.PhysicsEnv.Random must produce identical scatter");
		}

		[Test]
		public void ProcessPendingPlungerSensorSamplesRunsEndStagingWhenQueueIsEmpty()
		{
			using var fixture = new EngineThreadingFixture("PhysicsStateEnvTests Plunger Threading");
			var context = fixture.Context;
			var threading = fixture.Threading;

			context.PhysicsEnv.Plunger.ConfigureSensors(1);
			context.PhysicsEnv.Plunger.ConfigureSensor(0, positionMapped: true, velocityMapped: false, enabled: true);

			// Pull-back case: sample staged at batchEnd=50_000, then an empty queue arrives with earlier batchEnd=45_000.
			context.PendingPlungerSensorSamples.Enqueue(PlungerSensorCommand.Sample(0, PlungerSensorChannel.Position, 0.5f, 10_000));
			threading.ProcessPendingPlungerSensorSamples(50_000);
			Assert.That(context.PhysicsEnv.Plunger.Sensor0.PendingCount, Is.EqualTo(1));

			Assert.That(context.PendingPlungerSensorSamples.Count, Is.EqualTo(0));
			threading.ProcessPendingPlungerSensorSamples(45_000);

			context.PhysicsEnv.Plunger.StepOneMillisecond(45_000);
			Assert.That(context.PhysicsEnv.Plunger.Sensor0.PendingCount, Is.EqualTo(0),
				"EndStaging must still run when the incoming queue is empty so internally staged future samples are pulled back to batchEndUsec");
			Assert.That(context.PhysicsEnv.Plunger.Sensor0.HasPositionReading, Is.True);
			Assert.That(context.PhysicsEnv.Plunger.Sensor0.PositionReading, Is.EqualTo(0.5f).Within(1e-6f));

			// Catch-up lag case: sample staged at batchEnd=10_000, then an empty queue arrives far later (> MaxLatencyUsec).
			context.PhysicsEnv.Plunger.ResetClocks();
			context.PendingPlungerSensorSamples.Enqueue(PlungerSensorCommand.Sample(0, PlungerSensorChannel.Position, 0.75f, 20_000));
			threading.ProcessPendingPlungerSensorSamples(10_000);
			Assert.That(context.PhysicsEnv.Plunger.Sensor0.PendingCount, Is.EqualTo(1));

			Assert.That(context.PendingPlungerSensorSamples.Count, Is.EqualTo(0));
			threading.ProcessPendingPlungerSensorSamples(100_000);

			context.PhysicsEnv.Plunger.StepOneMillisecond(50_000);
			Assert.That(context.PhysicsEnv.Plunger.Sensor0.PendingCount, Is.EqualTo(1),
				"EndStaging on an empty queue must shift stale staged samples forward to the new batchEndUsec");

			context.PhysicsEnv.Plunger.StepOneMillisecond(100_000);
			Assert.That(context.PhysicsEnv.Plunger.Sensor0.PendingCount, Is.EqualTo(0));
			Assert.That(context.PhysicsEnv.Plunger.Sensor0.PositionReading, Is.EqualTo(0.75f).Within(1e-6f));
		}

		[Test]
		public void ProcessPendingNudgeAndKeyboardCommandsMutateInPlace()
		{
			using var fixture = new EngineThreadingFixture("PhysicsStateEnvTests Nudge Threading");
			var context = fixture.Context;
			var threading = fixture.Threading;
			context.PhysicsEnv.Nudge = new NudgeState(KeyboardNudgeMode.CabModel, 1f, 5f);

			var config = new NudgeSensorRuntimeConfig {
				Type = NudgeSensorType.CabinetDirect,
				Strength = 1f,
				CabinetMassKg = 113f,
				AccelerationXMapped = 1,
				AccelerationYMapped = 1
			};
			context.PendingNudgeSensorSamples.Enqueue(new NudgeSensorSampleCommand(0, config, enabled: true));
			context.PendingNudgeSensorSamples.Enqueue(new NudgeSensorSampleCommand(0, NudgeSensorChannel.AccelerationY, 0f, 1000UL));
			context.PendingNudgeSensorSamples.Enqueue(new NudgeSensorSampleCommand(0, NudgeSensorChannel.AccelerationY, -12f, 2000UL));
			threading.ProcessPendingNudgeSensorSamples();

			Assert.That(context.PhysicsEnv.Nudge.SensorCount, Is.EqualTo(1));
			for (var i = 0; i < 10; i++) {
				context.PhysicsEnv.Nudge.StepOneMillisecond();
			}
			Assert.That(context.PhysicsEnv.Nudge.ActiveSourceIndex, Is.EqualTo(0));
			Assert.That(context.PhysicsEnv.Nudge.CabinetAcceleration.y, Is.LessThan(0f));

			context.PendingKeyboardNudges.Enqueue(new KeyboardNudgeCommand(0f, 1.5f));
			threading.ProcessPendingKeyboardNudges();
			context.PhysicsEnv.Nudge.StepOneMillisecond();

			Assert.That(context.PhysicsEnv.Nudge.KeyboardNudgeIndex, Is.EqualTo(1));
			Assert.That(context.PhysicsEnv.Nudge.ActiveSourceIndex, Is.EqualTo(-1));
			Assert.That(math.lengthsq(context.PhysicsEnv.Nudge.CabinetAcceleration), Is.GreaterThan(0f));
		}

		[Test]
		public void MeasureTenThousandInPlaceStateAndSensorUpdates()
		{
			using var fixture = new EngineThreadingFixture("PhysicsStateEnvTests Timing");
			var context = fixture.Context;
			var threading = fixture.Threading;
			context.PhysicsEnv.Plunger.ConfigureSensors(1);
			context.PhysicsEnv.Plunger.ConfigureSensor(0, positionMapped: true, velocityMapped: false, enabled: true);
			context.PhysicsEnv.Nudge.ConfigureSensor(0, new NudgeSensorRuntimeConfig {
				Type = NudgeSensorType.CabinetDirect,
				Strength = 1f,
				CabinetMassKg = 113f,
				AccelerationXMapped = 1,
				AccelerationYMapped = 1
			});

			// Warm up JIT
			for (var i = 0; i < 100; i++) {
				context.UpdateState();
				threading.ProcessPendingNudgeSensorSamples();
				threading.ProcessPendingPlungerSensorSamples((ulong)(i * 1000));
			}

			const int ticks = 10000;
			var start = Stopwatch.GetTimestamp();
			for (var i = 0; i < ticks; i++) {
				var nowUsec = (ulong)(i * 1000);
				context.UpdateState();
				if ((i & 3) == 0) {
					context.PendingNudgeSensorSamples.Enqueue(new NudgeSensorSampleCommand(0, NudgeSensorChannel.AccelerationX, 0.01f, nowUsec));
					context.PendingPlungerSensorSamples.Enqueue(PlungerSensorCommand.Sample(0, PlungerSensorChannel.Position, 0.1f, (long)nowUsec));
				}
				threading.ProcessPendingNudgeSensorSamples();
				threading.ProcessPendingPlungerSensorSamples(nowUsec);
				if ((i & 3) == 0) {
					context.PhysicsEnv.Plunger.StepOneMillisecond(nowUsec);
				}
			}
			var elapsedMs = (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
			TestContext.WriteLine($"{ticks} ticks (UpdateState + sensor drains): {elapsedMs:0.00} ms ({elapsedMs * 1000.0 / ticks:0.00} us/tick)");
		}
	}
}
