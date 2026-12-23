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
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using VisualPinball.Engine.Common;

// ReSharper disable InconsistentNaming

namespace VisualPinball.Unity
{
	/// <summary>
	/// Burst-compiled one-millisecond physics update loop.
	/// </summary>
	/// <remarks>
	/// Cabinet nudge is advanced here before velocity integration so balls and the
	/// simulated plumb bob see the same cabinet acceleration for the tick. That
	/// mirrors VP's cabinet physics flow, where nudge is an inertial acceleration
	/// applied to the entire playfield rather than a per-ball impulse.
	/// </remarks>
	[BurstCompile(FloatPrecision.Medium, FloatMode.Fast, CompileSynchronously = true)]
	internal static class PhysicsUpdate
	{
		// [ReadOnly]
		// public ulong InitialTimeUsec;
		//
		// public float DeltaTimeMs;
		//
		// [NativeDisableParallelForRestriction]
		// public NativeParallelHashSet<int> OverlappingColliders;
		// public NativeArray<PhysicsEnv> PhysicsEnv;
		// public NativeOctree<int> Octree;
		// public NativeColliders Colliders;
		// public NativeColliders KinematicColliders;
		// public NativeColliders KinematicCollidersAtIdentity;
		// public NativeParallelHashMap<int, float4x4> KinematicTransforms;
		// public NativeParallelHashMap<int, float4x4> KinematicTargetTransforms;
		// public NativeParallelHashMap<int, float4x4> NonTransformableColliderTransforms;
		//
		// public NativeParallelHashMap<int, NativeColliderIds> KinematicColliderLookups;
		// public InsideOfs InsideOfs;
		// public NativeQueue<EventData>.ParallelWriter Events;
		// public AABB PlayfieldBounds;
		//
		// public NativeParallelHashMap<int, BallState> Balls;
		// public NativeParallelHashMap<int, BumperState> BumperStates;
		// public NativeParallelHashMap<int, DropTargetState> DropTargetStates;
		// public NativeParallelHashMap<int, FlipperState> FlipperStates;
		// public NativeParallelHashMap<int, GateState> GateStates;
		// public NativeParallelHashMap<int, HitTargetState> HitTargetStates;
		// public NativeParallelHashMap<int, KickerState> KickerStates;
		// public NativeParallelHashMap<int, PlungerState> PlungerStates;
		// public NativeParallelHashMap<int, SpinnerState> SpinnerStates;
		// public NativeParallelHashMap<int, SurfaceState> SurfaceStates;
		// public NativeParallelHashMap<int, TriggerState> TriggerStates;
		// public NativeParallelHashSet<int> DisabledCollisionItems;
		//
		// public NativeParallelHashMap<int, FixedList512Bytes<float>> ElasticityOverVelocityLUTs;
		// public NativeParallelHashMap<int, FixedList512Bytes<float>> FrictionOverVelocityLUTs;
		//
		// public bool SwapBallCollisionHandling;

		/// <summary>
		/// Advances physics until simulated time catches up to the requested time.
		/// </summary>
		/// <remarks>
		/// The Burst code is entered with pointers. Called from Mono, a Burst method goes through a
		/// marshalling wrapper made from its signature, and <see cref="PhysicsState"/> isn't blittable to
		/// it (its <c>bool</c>s): every call copied the whole state out and back, a few hundred
		/// microseconds of each millisecond tick on the simulation thread. A pointer is passed as it is.
		/// </remarks>
		public static unsafe void Execute(ref PhysicsState state, ref PhysicsEnv env, ref NativeParallelHashSet<int> overlappingColliders, ref NativeOctree<int> kinematicOctree, ref PhysicsCycle cycle, ulong initialTimeUsec)
		{
			fixed (PhysicsState* statePtr = &state)
			fixed (PhysicsEnv* envPtr = &env)
			fixed (NativeParallelHashSet<int>* overlappingCollidersPtr = &overlappingColliders)
			fixed (NativeOctree<int>* kinematicOctreePtr = &kinematicOctree)
			fixed (PhysicsCycle* cyclePtr = &cycle) {
				ExecuteBurst(statePtr, envPtr, overlappingCollidersPtr, kinematicOctreePtr, cyclePtr, initialTimeUsec);
			}
		}

		[BurstCompile]
		public static unsafe void ExecuteBurst(PhysicsState* state, PhysicsEnv* env, NativeParallelHashSet<int>* overlappingColliders, NativeOctree<int>* kinematicOctree, PhysicsCycle* cycle, ulong initialTimeUsec)
			=> Advance(ref *state, ref *env, ref *overlappingColliders, ref *kinematicOctree, ref *cycle, initialTimeUsec);

		private static void Advance(ref PhysicsState state, ref PhysicsEnv env, ref NativeParallelHashSet<int> overlappingColliders, ref NativeOctree<int> kinematicOctree, ref PhysicsCycle cycle, ulong initialTimeUsec)
		{
			// ref var state = ref UnsafeUtility.AsRef<PhysicsState>(statePtr.ToPointer());
			// ref var env = ref UnsafeUtility.AsRef<PhysicsEnv>(envPtr.ToPointer());
			// ref var overlappingColliders = ref UnsafeUtility.AsRef<NativeParallelHashSet<int>>(overlappingCollidersPtr.ToPointer());

			var subSteps = 0;
			cycle.ResetCounters();
			while (env.CurPhysicsFrameTime < initialTimeUsec)  // loop here until current (real) time matches the physics (simulated) time
			{
				// Safety cap: if we've been catching up for too many iterations (e.g. after
				// a frame hitch), skip physics time forward to prevent cascading hitches.
				if (subSteps >= PhysicsConstants.MaxSubSteps) {
					env.CurPhysicsFrameTime = initialTimeUsec;
					env.NextPhysicsFrameTime = initialTimeUsec + PhysicsConstants.PhysicsStepTime;
					// The skipped time never reaches the plunger filters, so their
					// samples no longer line up with simulation time.
					env.Plunger.ResetClocks();
					break;
				}
				subSteps++;

				// Step kinematic collider poses toward their target transforms, capped
				// per tick so fast movers can't skip past a ball. No-op when idle.
				PhysicsKinematics.StepKinematics(ref state, env.CurPhysicsFrameTime);

				env.TimeMsec = (uint)((env.CurPhysicsFrameTime - env.StartTimeUsec) / 1000);
				var physicsDiffTime = (float)((env.NextPhysicsFrameTime - env.CurPhysicsFrameTime) * (1.0 / PhysicsConstants.DefaultStepTime));

				// update velocities - always on integral physics frame boundary (spinner, gate, flipper, plunger, ball)
				#region Update Velocities

				// Nudge is evaluated once per millisecond before ball velocity updates
				// so every ball receives the same cabinet inertial acceleration for
				// this tick, and the plumb bob records the same motion.
				env.Nudge.StepOneMillisecond();
				var cabinetAcceleration = env.Nudge.CabinetAcceleration;
				env.Plumb.StepOneMillisecond(cabinetAcceleration);

				// Analog plunger input is filtered at the same cadence, before the
				// plunger velocities that read it.
				env.Plunger.StepOneMillisecond(env.NextPhysicsFrameTime);

				// balls
				var ballGravity = cycle.UseUnifiedPhysics ? float3.zero : env.Gravity;
				using (var enumerator = state.Balls.GetEnumerator()) {
					while (enumerator.MoveNext()) {
						BallVelocityPhysics.UpdateVelocities(ref enumerator.Current.Value, ballGravity, cabinetAcceleration);
					}
				}
				// flippers
				if (!cycle.UseUnifiedPhysics) {
					using var enumerator = state.FlipperStates.GetEnumerator();
					while (enumerator.MoveNext()) {
						FlipperVelocityPhysics.UpdateVelocities(ref enumerator.Current.Value);
					}
				}
				// gates
				using (var enumerator = state.GateStates.GetEnumerator()) {
					while (enumerator.MoveNext()) {
						ref var gateState = ref enumerator.Current.Value;
						if (cycle.UseUnifiedPhysics && gateState.Hinge.Ready && !gateState.Movement.IsLifting && !gateState.Movement.ForcedMove) continue;
						GateVelocityPhysics.UpdateVelocities(ref gateState.Movement, in gateState.Static);
					}
				}
				// plungers
				using (var enumerator = state.PlungerStates.GetEnumerator()) {
					while (enumerator.MoveNext()) {
						ref var plungerState = ref enumerator.Current.Value;
						if (cycle.UseUnifiedPhysics && UnifiedPlunger.Released(in plungerState)) {
							if (plungerState.Movement.FireTimer == PlungerCommands.ReleaseTicks) {
								UnifiedPlunger.Release(ref plungerState);
								PlungerDisplacementPhysics.UpdateCollider(plungerState.Movement.Position,
									ref state.Colliders.Plunger(plungerState.Static.ColliderId));
							}
							if (plungerState.Velocity.AutoFireTimer > 0) plungerState.Velocity.AutoFireTimer--;
							continue;
						}
						PlungerVelocityPhysics.UpdateVelocities(ref plungerState.Movement, ref plungerState.Velocity, in plungerState.Static, in env.Plunger);
					}
				}
				// spinners
				using (var enumerator = state.SpinnerStates.GetEnumerator()) {
					while (enumerator.MoveNext()) {
						ref var spinnerState = ref enumerator.Current.Value;
						if (cycle.UseUnifiedPhysics && spinnerState.Hinge.Ready) continue;
						SpinnerVelocityPhysics.UpdateVelocities(ref spinnerState.Movement, in spinnerState.Static);
					}
				}
				// spring hinges
				UpdateSpringHingeVelocities(ref state, in env.Gravity, in cabinetAcceleration, physicsDiffTime);
				UpdateMagnetsAndCommitSpringHinges(ref state, physicsDiffTime);
				// turntables
				using (var enumerator = state.TurntableStates.GetEnumerator()) {
					while (enumerator.MoveNext()) {
						ref var turntableState = ref enumerator.Current.Value;
						if (cycle.UseUnifiedPhysics) {
							TurntablePhysics.RefreshKinematicState(enumerator.Current.Key, ref turntableState, ref state);
							if (turntableState.Radius > 0) turntableState.Disc.Configure(in turntableState);
							continue;
						}
						TurntablePhysics.Update(enumerator.Current.Key, ref turntableState, ref state, physicsDiffTime);
					}
				}

				#endregion

				// primary physics loop
				if (cycle.UseUnifiedPhysics) cycle.BeginDrops(ref state, env.TimeMsec);
				cycle.Simulate(ref state, ref overlappingColliders, ref kinematicOctree, physicsDiffTime, env.CurPhysicsFrameTime);

				// ball trail, keep old pos of balls
				using (var enumerator = state.Balls.GetEnumerator()) {
					while (enumerator.MoveNext()) {
						BallRingCounterPhysics.Update(ref enumerator.Current.Value);
					}
				}

				env.CurPhysicsFrameTime = env.NextPhysicsFrameTime;
				env.NextPhysicsFrameTime += PhysicsConstants.PhysicsStepTime;
			}

			if (subSteps > 0) {
				UpdateAnimations(ref state, env.TimeMsec, subSteps * (PhysicsConstants.PhysicsStepTime / 1000f));
			}
		}

		/// <summary>
		/// Rebuilds the kinematic broad-phase octree. Burst entry point for
		/// <see cref="PhysicsKinematics.RebuildOctree"/>: the rebuild walks every kinematic
		/// collider of the table, and as managed code it costs milliseconds per call, which
		/// starves the 1 kHz simulation thread whenever a kinematic item moves.
		/// </summary>
		public static unsafe void RebuildKinematicOctree(ref NativeOctree<int> octree, ref PhysicsState state)
		{
			// with pointers, for the reason Execute has them
			fixed (NativeOctree<int>* octreePtr = &octree)
			fixed (PhysicsState* statePtr = &state) {
				RebuildKinematicOctreeBurst(octreePtr, statePtr);
			}
		}

		[BurstCompile]
		public static unsafe void RebuildKinematicOctreeBurst(NativeOctree<int>* octree, PhysicsState* state)
			=> PhysicsKinematics.RebuildOctree(ref *octree, ref *state);

		internal static void UpdateSpringHingeVelocities(ref PhysicsState state, in float3 gravity,
			in float2 cabinetAcceleration, float step)
		{
			var effectiveGravity = gravity;
			effectiveGravity.xy -= PhysicsConstants.Ms2ToVpuVpt2 * cabinetAcceleration;
			using var enumerator = state.SpringHingeStates.GetEnumerator();
			while (enumerator.MoveNext()) {
				ref var hingeState = ref enumerator.Current.Value;
				SpringHingeVelocityPhysics.PrepareVelocity(ref hingeState, in effectiveGravity, step);
			}
		}

		internal static void UpdateMagnetsAndCommitSpringHinges(ref PhysicsState state, float step)
		{
			// Advance every coil exactly once, then preserve legacy magnet behavior before
			// the reciprocal owned pass arbitrates captures and commits hinge velocities.
			using (var enumerator = state.MagnetStates.GetEnumerator()) {
				while (enumerator.MoveNext()) {
					MagnetPhysics.AdvanceCoil(ref enumerator.Current.Value, step);
				}
			}
			using (var enumerator = state.MagnetStates.GetEnumerator()) {
				while (enumerator.MoveNext()) {
					ref var magnetState = ref enumerator.Current.Value;
					if (!magnetState.CoupleToHinge) {
						MagnetPhysics.UpdateAfterCoil(enumerator.Current.Key, ref magnetState,
							ref state, step);
					}
				}
			}
			OwnedMagnetPhysics.Update(ref state, step);
			CommitSpringHingeVelocities(ref state);
		}

		private static void CommitSpringHingeVelocities(ref PhysicsState state)
		{
			using var enumerator = state.SpringHingeStates.GetEnumerator();
			while (enumerator.MoveNext()) {
				ref var hingeState = ref enumerator.Current.Value;
				if (!hingeState.Movement.VelocityCommitted) {
					SpringHingeVelocityPhysics.CommitFreeVelocity(ref hingeState);
				}
			}
		}

		/// <summary>
		/// Advances mechanical animations after physics substeps have completed.
		/// </summary>
		private static void UpdateAnimations(ref PhysicsState state, uint animationTimeMsec, float animationDeltaTimeMs)
		{
			// bumper
			using (var enumerator = state.BumperStates.GetEnumerator()) {
				while (enumerator.MoveNext()) {
					ref var bumperState = ref enumerator.Current.Value;
					if (state.UseUnifiedPhysics && bumperState.Jet.Ready) {
						bumperState.RingAnimation.Offset = (float)(-bumperState.Jet.Drop / UnifiedContactLaw.Length);
						bumperState.SkirtAnimation.Rotation = bumperState.SkirtAnimation.EnableAnimation
							? math.degrees((float2)bumperState.Jet.Tilt) : float2.zero;
						continue;
					}
					if (bumperState.RingItemId != 0) {
						BumperRingAnimation.Update(ref bumperState.RingAnimation, animationDeltaTimeMs);
					}
					if (bumperState.SkirtItemId != 0) {
						BumperSkirtAnimation.Update(ref bumperState.SkirtAnimation, animationDeltaTimeMs);
					}
				}
			}

			// drop target
			if (!state.UseUnifiedPhysics) {
				using var enumerator = state.DropTargetStates.GetEnumerator();
				while (enumerator.MoveNext()) {
					ref var dropTargetState = ref enumerator.Current.Value;
					DropTargetAnimation.Update(enumerator.Current.Key, ref dropTargetState.Animation, in dropTargetState.Static, ref state);
				}
			}

			// hit target
			using (var enumerator = state.HitTargetStates.GetEnumerator()) {
				while (enumerator.MoveNext()) {
					ref var hitTargetState = ref enumerator.Current.Value;
					HitTargetAnimation.Update(ref hitTargetState.Animation, in hitTargetState.Static, animationTimeMsec);
				}
			}

			// plunger
			using (var enumerator = state.PlungerStates.GetEnumerator()) {
				while (enumerator.MoveNext()) {
					ref var plungerState = ref enumerator.Current.Value;
					PlungerAnimation.Update(ref plungerState.Animation, in plungerState.Movement, in plungerState.Static);
				}
			}

			// trigger
			using (var enumerator = state.TriggerStates.GetEnumerator()) {
				while (enumerator.MoveNext()) {
					ref var triggerState = ref enumerator.Current.Value;
					if (triggerState.Wire || triggerState.Cap.Ready) continue;
					TriggerAnimation.Update(ref triggerState.Animation, ref triggerState.Movement, in triggerState.Static, animationDeltaTimeMs);
				}
			}
		}
	}
}
