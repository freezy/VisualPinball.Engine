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

using System.Collections.Generic;
using System.Diagnostics;
using NativeTrees;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using VisualPinball.Engine.Common;
using VisualPinball.Engine.VPT;
using MathRandom = Unity.Mathematics.Random;

namespace VisualPinball.Unity.Test
{
	/// <summary>
	/// Broad-phase tests covering octree leaf-size and depth tuning, direct swept-AABB
	/// ball-ball broad phase (including the >32-ball sweep-and-prune fallback, canonical
	/// ordering, non-finite guards, and single-ball early-out), and zero-kinematic bypass.
	/// </summary>
	public class PhysicsBroadPhaseTests
	{
		private static readonly AABB PlayfieldBounds = new(new float3(0f, 0f, 0f), new float3(952f, 2162f, 210f));

		private struct LeafEntryCounter : IOctreeRangeVisitor<int>
		{
			public int Entries;

			public bool OnVisit(int obj, AABB objBounds, AABB queryRange)
			{
				Entries++;
				return true;
			}
		}

		[Test]
		public void OctreeObjectsPerNodeSweepReducesVisitsWithIdenticalCandidates()
		{
			Assert.That(PhysicsStaticBroadPhase.DefaultOctreeObjectsPerNode, Is.EqualTo(64));
			Assert.That(PhysicsStaticBroadPhase.DefaultOctreeMaxDepth, Is.EqualTo(5));

			const int colliderCount = 10240;
			var thresholds = new[] { 1024, 128, 64, 32, 16 };
			var colliderBounds = new AABB[colliderCount];
			var rng = new MathRandom(0x56504532u);

			// Playfield floor and glass planes (span full bounds, like PlaneCollider)
			colliderBounds[0] = new AABB(new float3(float.MinValue), new float3(float.MaxValue));
			colliderBounds[1] = new AABB(new float3(float.MinValue), new float3(float.MaxValue));
			for (var i = 2; i < colliderCount; i++) {
				// Realistic playfield vertical distribution: ~85% near playfield surface, ~15% upper ramps/rails
				var z = i % 7 == 0 ? rng.NextFloat(60f, 140f) : rng.NextFloat(2f, 58f);
				var center = new float3(
					rng.NextFloat(20f, 932f),
					rng.NextFloat(20f, 2142f),
					z);
				// ~6% long ramp/rail colliders spanning multiple octants, ~94% local playfield geometry
				var halfSize = i % 16 == 0
					? new float3(rng.NextFloat(15f, 90f), rng.NextFloat(40f, 220f), rng.NextFloat(5f, 25f))
					: new float3(rng.NextFloat(2f, 22f), rng.NextFloat(2f, 22f), rng.NextFloat(2f, 20f));
				colliderBounds[i] = new AABB(center - halfSize, center + halfSize);
			}

			var sixBalls = new[] {
				CreateBall(1, new float3(220f, 450f, 25f), new float3(45f, -30f, 0f)),
				CreateBall(2, new float3(760f, 1650f, 25f), new float3(-20f, 65f, 0f)),
				CreateBall(3, new float3(500f, 1050f, 25f), new float3(0f, 0f, 0f)),
				CreateBall(4, new float3(140f, 1820f, 25f), new float3(80f, -55f, 2f)),
				CreateBall(5, new float3(840f, 620f, 55f), new float3(-40f, -25f, -3f)),
				CreateBall(6, new float3(480f, 1950f, 25f), new float3(12f, 18f, 0f))
			};

			var baselineCandidates = new HashSet<int>[sixBalls.Length];
			var visitsByThreshold = new Dictionary<int, int>();
			var overlaps = new NativeParallelHashSet<int>(128, Allocator.Persistent);
			try {
				const int queryRepeats = 50;
				foreach (var threshold in thresholds) {
					var octree = PhysicsStaticBroadPhase.CreateOctree(PlayfieldBounds, Allocator.Persistent,
						threshold, initialCapacity: colliderCount);
					try {
						var buildSw = Stopwatch.StartNew();
						for (var i = 0; i < colliderCount; i++) {
							octree.Insert(i, colliderBounds[i]);
						}
						buildSw.Stop();

						var entryCounter = new LeafEntryCounter();
						octree.Range(PlayfieldBounds, ref entryCounter);

						var twoBallCounters = new PhysicsCounters();
						var sixBallCounters = new PhysicsCounters();
						var twoBallUnique = 0;
						var sixBallUnique = 0;

						// Warm up and verify candidate-set parity per ball
						for (var b = 0; b < sixBalls.Length; b++) {
							var c = new PhysicsCounters();
							PhysicsStaticBroadPhase.FindOverlaps(in octree, in sixBalls[b], ref overlaps,
								PhysicsConstants.PhysFactor, ref c);
							var currentSet = ToHashSet(in overlaps);
							if (b < 2) {
								twoBallCounters.BroadPhaseVisits += c.BroadPhaseVisits;
								twoBallUnique += currentSet.Count;
							}
							sixBallCounters.BroadPhaseVisits += c.BroadPhaseVisits;
							sixBallUnique += currentSet.Count;

							if (baselineCandidates[b] == null) {
								baselineCandidates[b] = currentSet;
							} else {
								Assert.That(currentSet, Is.EquivalentTo(baselineCandidates[b]),
									$"objectsPerNode={threshold} changed overlapping candidates for ball {sixBalls[b].Id}");
							}
						}

						var querySw = Stopwatch.StartNew();
						var timingCounters = new PhysicsCounters();
						for (var r = 0; r < queryRepeats; r++) {
							for (var b = 0; b < sixBalls.Length; b++) {
								PhysicsStaticBroadPhase.FindOverlaps(in octree, in sixBalls[b], ref overlaps,
									PhysicsConstants.PhysFactor, ref timingCounters);
							}
						}
						querySw.Stop();
						var avgSixBallQueryUsec = querySw.Elapsed.TotalMilliseconds * 1000.0 / queryRepeats;

						visitsByThreshold[threshold] = sixBallCounters.BroadPhaseVisits;
						var duplication = (double)entryCounter.Entries / colliderCount;
						TestContext.Progress.WriteLine(
							$"Octree sweep objectsPerNode={threshold,4} (depth={PhysicsStaticBroadPhase.DefaultOctreeMaxDepth}): " +
							$"build={buildSw.Elapsed.TotalMilliseconds:F2} ms, entries={entryCounter.Entries,6} ({duplication:F2}x), " +
							$"2-ball visits={twoBallCounters.BroadPhaseVisits,5} (unique={twoBallUnique,3}), " +
							$"6-ball visits={sixBallCounters.BroadPhaseVisits,5} (unique={sixBallUnique,3}), " +
							$"6-ball query={avgSixBallQueryUsec:F1} us");
					} finally {
						octree.Dispose();
					}
				}

				Assert.That(visitsByThreshold[PhysicsStaticBroadPhase.DefaultOctreeObjectsPerNode],
					Is.LessThan(visitsByThreshold[1024] / 2),
					"lowering objectsPerNode from 1024 to default must cut octree broad-phase visits by more than half");
			} finally {
				overlaps.Dispose();
			}
		}

		[Test]
		public void BroadSpanningCollidersStayMemoryBoundedInOctree()
		{
			// Adversarial case: 70 thin playfield-spanning slabs (2 VPU thick, exceeding objectsPerNode=64)
			// plus 2 infinite plane bounds. Holding objectsPerNode=64 at depth 10 (where each Z layer is
			// ~0.205 VPU, so the 2 VPU slab spans ~10 layers) would explode to ~10 * 4^10 * 70 (~734M entries;
			// the old objectsPerNode=1024 threshold would not split 70 slabs); at DefaultOctreeMaxDepth=5 it
			// stays bounded by 4^5 XY leaves.
			const int spanningCount = 70;
			const int localCount = 200;
			var totalCount = spanningCount + 2 + localCount;
			var octree = PhysicsStaticBroadPhase.CreateOctree(PlayfieldBounds, Allocator.Persistent,
				initialCapacity: totalCount);
			var overlaps = new NativeParallelHashSet<int>(totalCount, Allocator.Persistent);
			try {
				octree.Insert(0, new AABB(new float3(float.MinValue), new float3(float.MaxValue)));
				octree.Insert(1, new AABB(new float3(float.MinValue), new float3(float.MaxValue)));
				for (var i = 0; i < spanningCount; i++) {
					octree.Insert(2 + i, new AABB(new float3(0f, 0f, 24f), new float3(952f, 2162f, 26f)));
				}
				var rng = new MathRandom(0x5350414Eu);
				for (var i = 0; i < localCount; i++) {
					var c = new float3(rng.NextFloat(50f, 900f), rng.NextFloat(50f, 2100f), rng.NextFloat(5f, 80f));
					octree.Insert(2 + spanningCount + i, new AABB(c - 10f, c + 10f));
				}

				var counter = new LeafEntryCounter();
				octree.Range(PlayfieldBounds, ref counter);
				Assert.That(counter.Entries, Is.LessThan(150_000),
					"default octree maxDepth must bound leaf duplication for broad coplanar colliders");

				var ball = CreateBall(1, new float3(450f, 1000f, 25f), float3.zero);
				PhysicsStaticBroadPhase.FindOverlaps(in octree, in ball, ref overlaps, PhysicsConstants.PhysFactor);
				for (var id = 0; id < spanningCount + 2; id++) {
					Assert.That(overlaps.Contains(id), Is.True, $"spanning collider {id} must still be found");
				}
			} finally {
				overlaps.Dispose();
				octree.Dispose();
			}
		}

		[Test]
		public void SimultaneousStaticHitsResolveIdenticallyAcrossOctreeThresholds()
		{
			var velocityAt1024 = SimulateCoplanarStaticHit(1024);
			var velocityAt64 = SimulateCoplanarStaticHit(64);
			var velocityAt32 = SimulateCoplanarStaticHit(32);

			Assert.That(velocityAt64.z, Is.EqualTo(velocityAt1024.z),
				"simultaneous static hit response at objectsPerNode=64 must match 1024");
			Assert.That(velocityAt32.z, Is.EqualTo(velocityAt1024.z),
				"simultaneous static hit response at objectsPerNode=32 must match 1024");
			// Collider 0 (elasticity 0.1) must canonically beat collider 1 (elasticity 0.9)
			Assert.That(velocityAt64.z, Is.EqualTo(3f).Within(0.1f));
		}

		private static float3 SimulateCoplanarStaticHit(int objectsPerNode)
		{
			using var harness = new PhysicsStateHarness();
			var nonTransformable = new NativeParallelHashMap<int, float4x4>(1, Allocator.Persistent);
			var staticRefs = new ColliderReference(ref nonTransformable, Allocator.Persistent);
			var overlapping = new NativeParallelHashSet<int>(16, Allocator.Persistent);
			var disabled = new NativeParallelHashSet<int>(1, Allocator.Persistent);
			var staticOctree = PhysicsStaticBroadPhase.CreateOctree(PlayfieldBounds, Allocator.Persistent, objectsPerNode);
			var kinematicOctree = PhysicsStaticBroadPhase.CreateOctree(PlayfieldBounds, Allocator.Persistent, objectsPerNode);
			var cycle = new PhysicsCycle(Allocator.Persistent);
			try {
				// Two coplanar upward-facing triangles at z = 0 with different restitution
				var lowBounce = new ColliderInfo {
					ItemId = 1,
					ItemType = ItemType.Primitive,
					Material = new PhysicsMaterialData { Elasticity = 0.1f }
				};
				var highBounce = new ColliderInfo {
					ItemId = 2,
					ItemType = ItemType.Primitive,
					Material = new PhysicsMaterialData { Elasticity = 0.9f }
				};
				staticRefs.Add(new TriangleCollider(
					new float3(100f, 100f, 0f), new float3(100f, 200f, 0f), new float3(200f, 100f, 0f), lowBounce), float4x4.identity);
				staticRefs.Add(new TriangleCollider(
					new float3(100f, 100f, 0f), new float3(100f, 200f, 0f), new float3(200f, 100f, 0f), highBounce), float4x4.identity);

				// Add 70 non-overlapping fillers in the same first-level octant so 64 and 32 subdivide while 1024 stays flat
				var fillerInfo = new ColliderInfo { ItemId = 3, ItemType = ItemType.Primitive };
				for (var i = 0; i < 70; i++) {
					var x = 260f + (i % 7) * 25f;
					var y = 260f + (i / 7) * 25f;
					staticRefs.Add(new TriangleCollider(
						new float3(x, y, 0f), new float3(x, y + 10f, 0f), new float3(x + 10f, y, 0f), fillerInfo), float4x4.identity);
				}

				harness.SetStaticColliders(ref staticRefs);
				harness.Balls.Add(1, CreateBall(1, new float3(130f, 130f, 26f), new float3(0f, 0f, -30f)));

				var state = harness.CreateState();
				state.Octree = staticOctree;
				state.DisabledCollisionItems = disabled;
				PhysicsPopulate.Populate(ref state.Colliders, ref state.Octree);

				cycle.ResetCounters();
				cycle.Simulate(ref state, ref overlapping, ref kinematicOctree, PhysicsConstants.PhysFactor);
				return state.Balls[1].Velocity;
			} finally {
				cycle.Dispose();
				kinematicOctree.Dispose();
				staticOctree.Dispose();
				disabled.Dispose();
				overlapping.Dispose();
				staticRefs.Dispose();
				nonTransformable.Dispose();
			}
		}

		[Test]
		public void StaticNarrowPhaseCanonicalizesEqualTimeHitsAndSustainedContactsRegardlessOfInsertionOrder()
		{
			using var harness = new PhysicsStateHarness();
			var nonTransformable = new NativeParallelHashMap<int, float4x4>(1, Allocator.Persistent);
			var staticRefs = new ColliderReference(ref nonTransformable, Allocator.Persistent);
			var disabled = new NativeParallelHashSet<int>(1, Allocator.Persistent);
			var sortedColliders = new NativeList<int>(8, Allocator.Persistent);
			var contactsA = new NativeList<ContactBufferElement>(8, Allocator.Persistent);
			var contactsB = new NativeList<ContactBufferElement>(8, Allocator.Persistent);
			// Capacity 16 -> bucket mask is 31 or 15; IDs 0 and 32 collide in the same hash bucket,
			// so inserting (0, 32) vs (32, 0) guarantees opposite enumerator visitation order.
			var setA = new NativeParallelHashSet<int>(16, Allocator.Persistent);
			var setB = new NativeParallelHashSet<int>(16, Allocator.Persistent);
			try {
				var lowBounce = new ColliderInfo {
					ItemId = 1,
					ItemType = ItemType.Primitive,
					Material = new PhysicsMaterialData { Elasticity = 0.1f, Friction = 0.3f }
				};
				var highBounce = new ColliderInfo {
					ItemId = 2,
					ItemType = ItemType.Primitive,
					Material = new PhysicsMaterialData { Elasticity = 0.9f, Friction = 0.3f }
				};
				// Collider 0: floor at z = 0
				staticRefs.Add(new TriangleCollider(
					new float3(100f, 100f, 0f), new float3(100f, 200f, 0f), new float3(200f, 100f, 0f), lowBounce), float4x4.identity);
				// Colliders 1..31: fillers
				var fillerInfo = new ColliderInfo { ItemId = 3, ItemType = ItemType.Primitive };
				for (var i = 1; i < 32; i++) {
					staticRefs.Add(new TriangleCollider(
						new float3(600f, 600f, 0f), new float3(600f, 610f, 0f), new float3(610f, 600f, 0f), fillerInfo), float4x4.identity);
				}
				// Collider 32: coplanar floor at z = 0 with different restitution (same hash bucket as 0)
				staticRefs.Add(new TriangleCollider(
					new float3(100f, 100f, 0f), new float3(100f, 200f, 0f), new float3(200f, 100f, 0f), highBounce), float4x4.identity);

				harness.SetStaticColliders(ref staticRefs);
				var state = harness.CreateState();
				state.DisabledCollisionItems = disabled;

				setA.Add(0);
				setA.Add(32);
				setB.Add(32);
				setB.Add(0);

				// 1) Equal-time impact: collider 0 must win in both insertion orders
				var hitBallA = CreateBall(1, new float3(130f, 130f, 26f), new float3(0f, 0f, -30f));
				hitBallA.CollisionEvent.ClearCollider(PhysicsConstants.PhysFactor);
				var hitBallB = hitBallA;

				Assert.That(PhysicsStaticNarrowPhase.IsValidHit(ref hitBallA, float.NaN, 0, false), Is.False,
					"NaN hit time must be rejected even on an empty search horizon");

				var countersA = new PhysicsCounters();
				var countersB = new PhysicsCounters();
				PhysicsStaticNarrowPhase.FindNextCollision(ref state.Colliders, ref hitBallA, ref setA, ref sortedColliders, ref contactsA, ref state, ref countersA);
				PhysicsStaticNarrowPhase.FindNextCollision(ref state.Colliders, ref hitBallB, ref setB, ref sortedColliders, ref contactsB, ref state, ref countersB);

				Assert.That(hitBallA.CollisionEvent.ColliderId, Is.EqualTo(0), "order (0, 32) must pick lowest ColliderId");
				Assert.That(hitBallB.CollisionEvent.ColliderId, Is.EqualTo(0), "order (32, 0) must pick lowest ColliderId");

				// 2) Sustained contacts: contacts must be emitted in canonical [0, 32] order in both insertion orders
				contactsA.Clear();
				contactsB.Clear();
				var contactBallA = CreateBall(2, new float3(130f, 130f, 25f), float3.zero);
				contactBallA.CollisionEvent.ClearCollider(PhysicsConstants.PhysFactor);
				var contactBallB = contactBallA;

				PhysicsStaticNarrowPhase.FindNextCollision(ref state.Colliders, ref contactBallA, ref setA, ref sortedColliders, ref contactsA, ref state, ref countersA);
				PhysicsStaticNarrowPhase.FindNextCollision(ref state.Colliders, ref contactBallB, ref setB, ref sortedColliders, ref contactsB, ref state, ref countersB);

				Assert.That(contactsA.Length, Is.EqualTo(2));
				Assert.That(contactsB.Length, Is.EqualTo(2));
				Assert.That(contactsA[0].CollEvent.ColliderId, Is.EqualTo(0));
				Assert.That(contactsA[1].CollEvent.ColliderId, Is.EqualTo(32));
				Assert.That(contactsB[0].CollEvent.ColliderId, Is.EqualTo(0));
				Assert.That(contactsB[1].CollEvent.ColliderId, Is.EqualTo(32));
			} finally {
				setB.Dispose();
				setA.Dispose();
				contactsB.Dispose();
				contactsA.Dispose();
				sortedColliders.Dispose();
				disabled.Dispose();
				staticRefs.Dispose();
				nonTransformable.Dispose();
			}
		}

		[Test]
		public void StaticNarrowPhaseCanonicalizesPositiveTimeFlipperContactRegardlessOfInsertionOrder()
		{
			using var harness = new PhysicsStateHarness();
			var nonTransformable = new NativeParallelHashMap<int, float4x4>(1, Allocator.Persistent);
			var staticRefs = new ColliderReference(ref nonTransformable, Allocator.Persistent);
			var flipperStates = new NativeParallelHashMap<int, FlipperState>(1, Allocator.Persistent);
			var disabled = new NativeParallelHashSet<int>(1, Allocator.Persistent);
			var sortedColliders = new NativeList<int>(8, Allocator.Persistent);
			var contactsA = new NativeList<ContactBufferElement>(8, Allocator.Persistent);
			var contactsB = new NativeList<ContactBufferElement>(8, Allocator.Persistent);
			var setA = new NativeParallelHashSet<int>(16, Allocator.Persistent);
			var setB = new NativeParallelHashSet<int>(16, Allocator.Persistent);
			try {
				const int flipperItemId = 10;
				var flipperInfo = new ColliderInfo { ItemId = flipperItemId, ItemType = ItemType.Flipper };
				// Collider 0: stationary flipper whose end circle sits at (0, -80) with radius 20
				staticRefs.Add(new FlipperCollider(50f, 80f, 20f, 20f, 0f, 0f, flipperInfo), float4x4.identity);
				flipperStates.Add(flipperItemId, new FlipperState(
					new FlipperStaticData { FlipperRadius = 80f, EndRadius = 20f, AngleStart = 0f, AngleEnd = 0f, Inertia = 1000f },
					new FlipperMovementState { Angle = 0f, AngleSpeed = 0f },
					default,
					new FlipperHitData { ZeroAngNorm = new float2(1f, 0f) },
					new FlipperTricksData { AngleEnd = 0f },
					default));

				// Colliders 1..31: fillers so the floor plane lands at collider 32 (same hash bucket as 0)
				var fillerInfo = new ColliderInfo { ItemId = 11, ItemType = ItemType.Primitive };
				for (var i = 1; i < 32; i++) {
					staticRefs.Add(new TriangleCollider(
						new float3(600f, 600f, 0f), new float3(600f, 610f, 0f), new float3(610f, 600f, 0f), fillerInfo), float4x4.identity);
				}

				// Collider 32: floor plane at z = 0 hit at t = 0.50 < 0.75 (flipper contact time)
				staticRefs.Add(new PlaneCollider(new float3(0f, 0f, 1f), 0f,
					new ColliderInfo { ItemId = 12, ItemType = ItemType.Playfield }));

				harness.SetStaticColliders(ref staticRefs);
				var state = harness.CreateState();
				state.FlipperStates = flipperStates;
				state.DisabledCollisionItems = disabled;

				setA.Add(0);
				setA.Add(32);
				setB.Add(32);
				setB.Add(0);

				// Ball grazes flipper end circle at t = 0.06 / 0.08 = 0.75 with |bnv| = 0.08 <= ContactVel (0.099),
				// and hits the floor plane earlier at t = 1.0 / 2.0 = 0.50. Because candidates are pre-sorted by
				// ColliderId, both (0, 32) and (32, 0) evaluate collider 0 before collider 32 shrinks HitTime.
				var ballA = CreateBall(1, new float3(45.06f, -80f, 26f), new float3(-0.08f, 0f, -2f));
				ballA.CollisionEvent.ClearCollider(1f);
				var ballB = ballA;

				var countersA = new PhysicsCounters();
				var countersB = new PhysicsCounters();
				PhysicsStaticNarrowPhase.FindNextCollision(ref state.Colliders, ref ballA, ref setA, ref sortedColliders, ref contactsA, ref state, ref countersA);
				PhysicsStaticNarrowPhase.FindNextCollision(ref state.Colliders, ref ballB, ref setB, ref sortedColliders, ref contactsB, ref state, ref countersB);

				Assert.That(ballA.CollisionEvent.ColliderId, Is.EqualTo(32));
				Assert.That(ballB.CollisionEvent.ColliderId, Is.EqualTo(32));
				Assert.That(ballA.CollisionEvent.HitTime, Is.EqualTo(0.5f).Within(1e-4f));
				Assert.That(ballB.CollisionEvent.HitTime, Is.EqualTo(0.5f).Within(1e-4f));
				Assert.That(contactsA.Length, Is.EqualTo(1), "flipper positive-time contact must be discovered in canonical order (0, 32)");
				Assert.That(contactsB.Length, Is.EqualTo(1), "flipper positive-time contact must be identical under reversed insertion order (32, 0)");
				Assert.That(contactsA[0].CollEvent.ColliderId, Is.EqualTo(0));
				Assert.That(contactsB[0].CollEvent.ColliderId, Is.EqualTo(0));
				Assert.That(contactsA[0].CollEvent.HitTime, Is.GreaterThan(0.5f));
				Assert.That(contactsB[0].CollEvent.HitTime, Is.EqualTo(contactsA[0].CollEvent.HitTime));
			} finally {
				setB.Dispose();
				setA.Dispose();
				contactsB.Dispose();
				contactsA.Dispose();
				sortedColliders.Dispose();
				disabled.Dispose();
				flipperStates.Dispose();
				staticRefs.Dispose();
				nonTransformable.Dispose();
			}
		}

		[Test]
		public void PositiveTimeFlipperContactAfterEarlierFloorHitIsDeferredUntilReached()
		{
			using var harness = new PhysicsStateHarness();
			var nonTransformable = new NativeParallelHashMap<int, float4x4>(1, Allocator.Persistent);
			var staticRefs = new ColliderReference(ref nonTransformable, Allocator.Persistent);
			var flipperStates = new NativeParallelHashMap<int, FlipperState>(1, Allocator.Persistent);
			var overlapping = new NativeParallelHashSet<int>(16, Allocator.Persistent);
			var disabled = new NativeParallelHashSet<int>(1, Allocator.Persistent);
			var bounds = new AABB(new float3(-200f, -200f, -50f), new float3(200f, 200f, 150f));
			var staticOctree = PhysicsStaticBroadPhase.CreateOctree(bounds, Allocator.Persistent);
			var kinematicOctree = PhysicsStaticBroadPhase.CreateOctree(bounds, Allocator.Persistent);
			var cycle = new PhysicsCycle(Allocator.Persistent);
			try {
				const int flipperItemId = 10;
				var flipperInfo = new ColliderInfo { ItemId = flipperItemId, ItemType = ItemType.Flipper };
				staticRefs.Add(new FlipperCollider(35f, 80f, 20f, 20f, 0f, 0f, flipperInfo), float4x4.identity);
				flipperStates.Add(flipperItemId, new FlipperState(
					new FlipperStaticData { FlipperRadius = 80f, EndRadius = 20f, AngleStart = 0f, AngleEnd = 0f, Inertia = 1000f },
					new FlipperMovementState { Angle = 0f, AngleSpeed = 0f },
					default,
					new FlipperHitData { ZeroAngNorm = new float2(1f, 0f) },
					new FlipperTricksData { AngleEnd = 0f },
					default));
				staticRefs.Add(new PlaneCollider(new float3(0f, 0f, 1f), 0f,
					new ColliderInfo {
						ItemId = 12,
						ItemType = ItemType.Playfield,
						Material = new PhysicsMaterialData { Elasticity = 1f, Friction = 0f }
					}));

				harness.SetStaticColliders(ref staticRefs);
				// Iteration 1 (dTime = 1.0): Flipper (collider 0) queues a positive-time contact at
				// t = 0.08 / 0.09 ≈ 0.889 (hitZ ≈ -0.55, within [0, 35] +/- 12.5), while the floor
				// (collider 1) hits earlier at t = 10 / 40 = 0.25 and rebounds vz to +40.
				// PruneContactsAfterHitTime drops the t ≈ 0.889 contact; on Iteration 2 (remaining
				// dTime = 0.75), bFend starts at 0.0575 (> PhysTouch) and by t_local ≈ 0.639 the
				// ball has bounced above the flipper (hitZ ≈ 50.55, hitZ - 12.5 > 35), so no
				// flipper contact ever occurs and horizontal velocity remains -0.09.
				var ball = CreateBall(1, new float3(45.08f, -80f, 35f), new float3(-0.09f, 0f, -40f));
				ball.ExternalAcceleration = new float3(-5f, 0f, 0f);
				harness.Balls.Add(1, ball);

				var state = harness.CreateState();
				state.Octree = staticOctree;
				state.FlipperStates = flipperStates;
				state.DisabledCollisionItems = disabled;
				PhysicsPopulate.Populate(ref state.Colliders, ref state.Octree);

				cycle.ResetCounters();
				cycle.Simulate(ref state, ref overlapping, ref kinematicOctree, 1f);

				Assert.That(cycle.Counters.Iterations, Is.EqualTo(2));
				Assert.That(cycle.Counters.Contacts, Is.Zero,
					"flipper contact at t ≈ 0.889 must be pruned when the step stops at t = 0.25");
				Assert.That(state.Balls[1].Velocity.x, Is.EqualTo(-0.09f).Within(1e-5f),
					"pruned future flipper contact must not apply a premature horizontal impulse");
			} finally {
				cycle.Dispose();
				kinematicOctree.Dispose();
				staticOctree.Dispose();
				disabled.Dispose();
				overlapping.Dispose();
				flipperStates.Dispose();
				staticRefs.Dispose();
				nonTransformable.Dispose();
			}
		}

		[Test]
		public void DynamicBroadPhaseDenseClusterOver32OverlapsSortsDeterministically()
		{
			const int ballCount = 40;
			var dTime = PhysicsConstants.PhysFactor;
			var balls = new NativeParallelHashMap<int, BallState>(ballCount, Allocator.Persistent);
			var ballBounds = new NativeList<BallBroadPhaseBounds>(ballCount, Allocator.Persistent);
			var overlaps = new NativeList<int>(ballCount, Allocator.Persistent);
			try {
				// All 40 balls overlap the same point; assign decreasing X with increasing ID
				// so Prepare's Min.x sort orders them in reverse BallId order, exercising the
				// NativeList<int>.Sort() branch for >32 overlapping candidates in a single query.
				for (var i = 0; i < ballCount; i++) {
					var id = i + 1;
					var x = 400f - i * 0.5f;
					balls.Add(id, CreateBall(id, new float3(x, 500f, 25f), float3.zero));
				}

				PhysicsDynamicBroadPhase.Prepare(ref balls, dTime, ref ballBounds);
				var queryBall = balls[ballCount];
				PhysicsDynamicBroadPhase.FindOverlaps(in ballBounds, in queryBall, dTime, ref overlaps);

				Assert.That(overlaps.Length, Is.EqualTo(ballCount - 1),
					"dense cluster query must exceed DirectLoopMaxBalls (32) overlapping candidates");
				for (var i = 0; i < overlaps.Length; i++) {
					Assert.That(overlaps[i], Is.EqualTo(i + 1),
						$"index {i} must be sorted in ascending BallId order");
				}
			} finally {
				overlaps.Dispose();
				ballBounds.Dispose();
				balls.Dispose();
			}
		}

		[TestCase(0)]
		[TestCase(1)]
		[TestCase(2)]
		[TestCase(6)]
		[TestCase(32)]
		[TestCase(64)]
		public void DynamicBroadPhaseMatchesOctreeAcrossBallCounts(int ballCount)
		{
			var dTime = PhysicsConstants.PhysFactor;
			var balls = new NativeParallelHashMap<int, BallState>(math.max(1, ballCount), Allocator.Persistent);
			var ballBounds = new NativeList<BallBroadPhaseBounds>(math.max(1, ballCount), Allocator.Persistent);
			var directOverlaps = new NativeList<int>(math.max(1, ballCount), Allocator.Persistent);
			var octreeOverlaps = new NativeParallelHashSet<int>(math.max(1, ballCount), Allocator.Persistent);
			var referenceOctree = new NativeOctree<int>(PlayfieldBounds, 16, 6, Allocator.Persistent);
			try {
				var rng = new MathRandom(0x42414C4Cu + (uint)ballCount);
				var allBalls = new BallState[ballCount];
				for (var i = 0; i < ballCount; i++) {
					var id = i + 1;
					float3 position;
					float3 velocity;
					var isFrozen = false;

					if (i == 1 && ballCount >= 2) {
						// Fast ball sweeping across ball 1's path
						position = allBalls[0].Position + new float3(56f, 0f, 0f);
						velocity = new float3(-120f, 0f, 0f);
					} else if (i == 2 && ballCount >= 3) {
						// Frozen ball overlapping ball 1 (must always be excluded)
						position = allBalls[0].Position + new float3(5f, 0f, 0f);
						velocity = float3.zero;
						isFrozen = true;
					} else if (i % 7 == 6) {
						// Additional frozen balls distributed across the playfield
						position = new float3(rng.NextFloat(50f, 900f), rng.NextFloat(50f, 2100f), 25f);
						velocity = float3.zero;
						isFrozen = true;
					} else if (i % 4 == 3 && i > 0) {
						// Cluster near a previous ball to exercise multi-way overlaps
						position = allBalls[i - 1].Position + new float3(rng.NextFloat(-52f, 52f), rng.NextFloat(-52f, 52f), 0f);
						velocity = new float3(rng.NextFloat(-90f, 90f), rng.NextFloat(-90f, 90f), 0f);
					} else {
						position = new float3(rng.NextFloat(50f, 900f), rng.NextFloat(50f, 2100f), 25f);
						velocity = new float3(rng.NextFloat(-120f, 120f), rng.NextFloat(-120f, 120f), rng.NextFloat(-10f, 10f));
					}

					var ball = CreateBall(id, position, velocity, isFrozen);
					allBalls[i] = ball;
					balls.Add(id, ball);
					referenceOctree.Insert(id, ball.GetSweptAabb(dTime));
				}

				PhysicsDynamicBroadPhase.Prepare(ref balls, dTime, ref ballBounds);

				for (var i = 0; i < ballCount; i++) {
					var ball = allBalls[i];
					if (ball.IsFrozen) {
						continue;
					}

					PhysicsDynamicBroadPhase.FindOverlaps(in ballBounds, in ball, dTime, ref directOverlaps);

					octreeOverlaps.Clear();
					referenceOctree.RangeAABBUnique(ball.GetSweptAabb(dTime), octreeOverlaps);
					var expected = new List<int>();
					using (var it = octreeOverlaps.GetEnumerator()) {
						while (it.MoveNext()) {
							var otherId = it.Current;
							if (otherId != ball.Id && !balls[otherId].IsFrozen) {
								expected.Add(otherId);
							}
						}
					}
					expected.Sort();

					var actual = new List<int>(directOverlaps.Length);
					for (var j = 0; j < directOverlaps.Length; j++) {
						var otherId = directOverlaps[j];
						Assert.That(otherId, Is.Not.EqualTo(ball.Id), "self-exclusion must hold");
						Assert.That(balls[otherId].IsFrozen, Is.False, "frozen balls must be excluded");
						actual.Add(otherId);
					}

					Assert.That(actual, Is.EqualTo(expected),
						$"ballCount={ballCount}, ballId={ball.Id}: broad phase must match reference octree in canonical ascending ID order");
				}
			} finally {
				referenceOctree.Dispose();
				octreeOverlaps.Dispose();
				directOverlaps.Dispose();
				ballBounds.Dispose();
				balls.Dispose();
			}
		}

		[Test]
		public void SimultaneousBallCollisionsResolveIdenticallyAcrossDirectAndSweepPaths()
		{
			var directResult = SimulateSimultaneousThreeBallCollision(distantBallCount: 0);
			var sweepResult = SimulateSimultaneousThreeBallCollision(distantBallCount: 35);

			for (var i = 0; i < 3; i++) {
				Assert.That(sweepResult[i].Position.x, Is.EqualTo(directResult[i].Position.x), $"ball {i + 1} pos.x");
				Assert.That(sweepResult[i].Position.y, Is.EqualTo(directResult[i].Position.y), $"ball {i + 1} pos.y");
				Assert.That(sweepResult[i].Position.z, Is.EqualTo(directResult[i].Position.z), $"ball {i + 1} pos.z");
				Assert.That(sweepResult[i].Velocity.x, Is.EqualTo(directResult[i].Velocity.x), $"ball {i + 1} vel.x");
				Assert.That(sweepResult[i].Velocity.y, Is.EqualTo(directResult[i].Velocity.y), $"ball {i + 1} vel.y");
				Assert.That(sweepResult[i].Velocity.z, Is.EqualTo(directResult[i].Velocity.z), $"ball {i + 1} vel.z");
			}
		}

		private static BallState[] SimulateSimultaneousThreeBallCollision(int distantBallCount)
		{
			using var harness = new PhysicsStateHarness();
			var overlapping = new NativeParallelHashSet<int>(8, Allocator.Persistent);
			var disabled = new NativeParallelHashSet<int>(1, Allocator.Persistent);
			var staticOctree = PhysicsStaticBroadPhase.CreateOctree(PlayfieldBounds, Allocator.Persistent);
			var kinematicOctree = PhysicsStaticBroadPhase.CreateOctree(PlayfieldBounds, Allocator.Persistent);
			var cycle = new PhysicsCycle(Allocator.Persistent);
			try {
				// Ball 3 stationary at x=300; Ball 1 at x=354 moving left at 50; Ball 2 at x=246 moving right at 50.
				// Both hit Ball 3 simultaneously at t = 0.08 < PhysFactor (0.1).
				harness.Balls.Add(1, CreateBall(1, new float3(354f, 500f, 25f), new float3(-50f, 0f, 0f)));
				harness.Balls.Add(2, CreateBall(2, new float3(246f, 500f, 25f), new float3(50f, 0f, 0f)));
				harness.Balls.Add(3, CreateBall(3, new float3(300f, 500f, 25f), float3.zero));

				for (var i = 0; i < distantBallCount; i++) {
					var id = 100 + i;
					harness.Balls.Add(id, CreateBall(id, new float3(100f + (i % 7) * 110f, 1200f + (i / 7) * 120f, 25f), float3.zero));
				}

				var state = harness.CreateState();
				state.Octree = staticOctree;
				state.DisabledCollisionItems = disabled;

				cycle.ResetCounters();
				cycle.Simulate(ref state, ref overlapping, ref kinematicOctree, PhysicsConstants.PhysFactor);

				return new[] { state.Balls[1], state.Balls[2], state.Balls[3] };
			} finally {
				cycle.Dispose();
				kinematicOctree.Dispose();
				staticOctree.Dispose();
				disabled.Dispose();
				overlapping.Dispose();
			}
		}

		[Test]
		public void SingleActiveBallEarlyOutsEvenWithFrozenBalls()
		{
			using var harness = new PhysicsStateHarness();
			var overlapping = new NativeParallelHashSet<int>(8, Allocator.Persistent);
			var disabled = new NativeParallelHashSet<int>(1, Allocator.Persistent);
			var staticOctree = PhysicsStaticBroadPhase.CreateOctree(PlayfieldBounds, Allocator.Persistent);
			var kinematicOctree = PhysicsStaticBroadPhase.CreateOctree(PlayfieldBounds, Allocator.Persistent);
			var cycle = new PhysicsCycle(Allocator.Persistent);
			try {
				Assert.That(PhysicsDynamicBroadPhase.HasMultipleActiveBalls(ref harness.Balls), Is.False, "0 balls");

				harness.Balls.Add(1, CreateBall(1, new float3(200f, 300f, 25f), new float3(10f, 0f, 0f)));
				Assert.That(PhysicsDynamicBroadPhase.HasMultipleActiveBalls(ref harness.Balls), Is.False, "1 active ball");

				// Add overlapping frozen balls: still only 1 active ball
				harness.Balls.Add(2, CreateBall(2, new float3(210f, 300f, 25f), float3.zero, isFrozen: true));
				harness.Balls.Add(3, CreateBall(3, new float3(205f, 300f, 25f), float3.zero, isFrozen: true));
				Assert.That(PhysicsDynamicBroadPhase.HasMultipleActiveBalls(ref harness.Balls), Is.False, "1 active + 2 frozen");

				var state = harness.CreateState();
				state.Octree = staticOctree;
				state.DisabledCollisionItems = disabled;

				cycle.ResetCounters();
				cycle.Simulate(ref state, ref overlapping, ref kinematicOctree, PhysicsConstants.PhysFactor);

				Assert.That(cycle.DynamicBroadPhasePrepareCount, Is.Zero,
					"dynamic broad-phase preparation must early-out when at most one non-frozen ball is active");
				Assert.That(cycle.Counters.BallTests, Is.Zero,
					"dynamic narrow phase must not run when at most one non-frozen ball is active");
				Assert.That(state.Balls[1].Velocity.x, Is.EqualTo(10f).Within(1e-4f));

				// Adding a second active ball enables dynamic broad phase
				harness.Balls.Add(4, CreateBall(4, new float3(500f, 500f, 25f), float3.zero));
				Assert.That(PhysicsDynamicBroadPhase.HasMultipleActiveBalls(ref harness.Balls), Is.True, "2 active balls");

				cycle.ResetCounters();
				cycle.Simulate(ref state, ref overlapping, ref kinematicOctree, PhysicsConstants.PhysFactor);
				Assert.That(cycle.DynamicBroadPhasePrepareCount, Is.GreaterThan(0),
					"dynamic broad-phase preparation must run when multiple active balls exist");
			} finally {
				cycle.Dispose();
				kinematicOctree.Dispose();
				staticOctree.Dispose();
				disabled.Dispose();
				overlapping.Dispose();
			}
		}

		[Test]
		public void SweptFastBallsCollideThroughPhysicsCycle()
		{
			using var harness = new PhysicsStateHarness();
			var overlapping = new NativeParallelHashSet<int>(8, Allocator.Persistent);
			var disabled = new NativeParallelHashSet<int>(1, Allocator.Persistent);
			var staticOctree = PhysicsStaticBroadPhase.CreateOctree(PlayfieldBounds, Allocator.Persistent);
			var kinematicOctree = PhysicsStaticBroadPhase.CreateOctree(PlayfieldBounds, Allocator.Persistent);
			var cycle = new PhysicsCycle(Allocator.Persistent);
			try {
				// Centers 54 units apart (surfaces 4 units apart), closing at 100 units/step -> collide at t = 0.04 < PhysFactor (0.1)
				harness.Balls.Add(1, CreateBall(1, new float3(200f, 300f, 25f), new float3(50f, 0f, 0f)));
				harness.Balls.Add(2, CreateBall(2, new float3(254f, 300f, 25f), new float3(-50f, 0f, 0f)));

				var state = harness.CreateState();
				state.Octree = staticOctree;
				state.DisabledCollisionItems = disabled;

				cycle.ResetCounters();
				cycle.Simulate(ref state, ref overlapping, ref kinematicOctree, PhysicsConstants.PhysFactor);

				var ball1 = state.Balls[1];
				var ball2 = state.Balls[2];
				Assert.That(cycle.Counters.BallTests, Is.GreaterThan(0));
				Assert.That(ball1.Velocity.x, Is.LessThan(0f), "ball 1 must rebound after head-on collision");
				Assert.That(ball2.Velocity.x, Is.GreaterThan(0f), "ball 2 must rebound after head-on collision");
				Assert.That(ball1.Velocity.x + ball2.Velocity.x, Is.EqualTo(0f).Within(1e-3f),
					"symmetric head-on collision must conserve linear momentum");
			} finally {
				cycle.Dispose();
				kinematicOctree.Dispose();
				staticOctree.Dispose();
				disabled.Dispose();
				overlapping.Dispose();
			}
		}

		[Test]
		public void DynamicBroadPhaseCoversStaticTimeHorizonRaiseMidIteration()
		{
			using var harness = new PhysicsStateHarness();
			var nonTransformable = new NativeParallelHashMap<int, float4x4>(1, Allocator.Persistent);
			var staticRefs = new ColliderReference(ref nonTransformable, Allocator.Persistent);
			var overlapping = new NativeParallelHashSet<int>(16, Allocator.Persistent);
			var disabled = new NativeParallelHashSet<int>(1, Allocator.Persistent);
			var bounds = new AABB(new float3(-50f, -50f, -50f), new float3(50f, 300f, 150f));
			var staticOctree = PhysicsStaticBroadPhase.CreateOctree(bounds, Allocator.Persistent);
			var kinematicOctree = PhysicsStaticBroadPhase.CreateOctree(bounds, Allocator.Persistent);
			var cycle = new PhysicsCycle(Allocator.Persistent);
			try {
				var elasticWall = new ColliderInfo {
					ItemId = 1,
					ItemType = ItemType.Primitive,
					Material = new PhysicsMaterialData { Elasticity = 1f, Friction = 0f }
				};
				// Two opposing vertical walls at x = +/-1.15 around y = 0 so the trigger ball (radius 1, vx = 400)
				// exhausts PhysicsConstants.StaticCnts (10) in 0.007125 step units, leaving dTime = 0.000875 on
				// iteration 11 where ApplyStaticTime raises hitTime from 0.000875 up to StaticTime (0.02).
				staticRefs.Add(new TriangleCollider(
					new float3(1.15f, -40f, 0f), new float3(1.15f, 40f, 0f), new float3(1.15f, -40f, 100f), elasticWall), float4x4.identity);
				staticRefs.Add(new TriangleCollider(
					new float3(-1.15f, -40f, 0f), new float3(-1.15f, -40f, 100f), new float3(-1.15f, 40f, 0f), elasticWall), float4x4.identity);
				harness.SetStaticColliders(ref staticRefs);

				// Read actual map enumeration order so triggerId runs before ballAId and ballBId.
				harness.Balls.Add(1, default);
				harness.Balls.Add(2, default);
				harness.Balls.Add(3, default);
				var order = new List<int>(3);
				using (var it = harness.Balls.GetEnumerator()) {
					while (it.MoveNext()) {
						order.Add(it.Current.Key);
					}
				}
				var triggerId = order[0];
				var ballAId = order[1];
				var ballBId = order[2];

				harness.Balls[triggerId] = new BallState {
					Id = triggerId, Position = new float3(0f, 0f, 25f), Velocity = new float3(400f, 0f, 0f),
					Radius = 1f, Mass = 1f, CollisionEvent = CollisionEventData.None
				};
				// After 0.007125 step units, Ball A reaches x = 0.35625 and Ball B reaches x = 3.85625
				// (center distance 3.5, radii 1 each -> collide at t = 0.015 inside the raised 0.02 StaticTime window).
				harness.Balls[ballAId] = new BallState {
					Id = ballAId, Position = new float3(0f, 200f, 25f), Velocity = new float3(50f, 0f, 0f),
					Radius = 1f, Mass = 1f, CollisionEvent = CollisionEventData.None
				};
				harness.Balls[ballBId] = new BallState {
					Id = ballBId, Position = new float3(4.2125f, 200f, 25f), Velocity = new float3(-50f, 0f, 0f),
					Radius = 1f, Mass = 1f, CollisionEvent = CollisionEventData.None
				};

				var state = harness.CreateState();
				state.Octree = staticOctree;
				state.DisabledCollisionItems = disabled;
				PhysicsPopulate.Populate(ref state.Colliders, ref state.Octree);

				cycle.ResetCounters();
				cycle.Simulate(ref state, ref overlapping, ref kinematicOctree, 0.008f);

				Assert.That(state.Balls[ballAId].Velocity.x, Is.LessThan(0f),
					"Ball A must rebound instead of tunneling when ApplyStaticTime raises hitTime to StaticTime");
				Assert.That(state.Balls[ballBId].Velocity.x, Is.GreaterThan(0f),
					"Ball B must rebound instead of tunneling when ApplyStaticTime raises hitTime to StaticTime");
			} finally {
				cycle.Dispose();
				kinematicOctree.Dispose();
				staticOctree.Dispose();
				disabled.Dispose();
				overlapping.Dispose();
				staticRefs.Dispose();
				nonTransformable.Dispose();
			}
		}

		[Test]
		public void DynamicBroadPhaseHandlesNonFiniteAndEqualMinXBounds()
		{
			const int ballCount = 40;
			var dTime = PhysicsConstants.PhysFactor;
			var balls = new NativeParallelHashMap<int, BallState>(ballCount + 4, Allocator.Persistent);
			var ballBounds = new NativeList<BallBroadPhaseBounds>(ballCount + 4, Allocator.Persistent);
			var overlaps = new NativeList<int>(ballCount + 4, Allocator.Persistent);
			var octreeOverlaps = new NativeParallelHashSet<int>(ballCount + 4, Allocator.Persistent);
			var referenceOctree = new NativeOctree<int>(PlayfieldBounds, 16, 6, Allocator.Persistent);
			try {
				// 40 balls sharing identical Min.x to stress-test the >32-ball comparator and prefix-max pruning
				for (var i = 0; i < ballCount; i++) {
					var id = i + 1;
					var ball = CreateBall(id, new float3(300f, 50f + i * 35f, 25f), float3.zero);
					balls.Add(id, ball);
					referenceOctree.Insert(id, ball.GetSweptAabb(dTime));
				}

				// Non-finite position, finite position with NaN velocity (touching ball 1), and Inf velocity
				var nanPosBall = CreateBall(997, new float3(float.NaN, 100f, 25f), float3.zero);
				var nanVelBall = CreateBall(998, new float3(300f, 50f, 25f), new float3(float.NaN, 0f, 0f));
				var infVelBall = CreateBall(999, new float3(300f, 50f, 25f), new float3(float.PositiveInfinity, 0f, 0f));
				balls.Add(nanPosBall.Id, nanPosBall);
				balls.Add(nanVelBall.Id, nanVelBall);
				balls.Add(infVelBall.Id, infVelBall);

				PhysicsDynamicBroadPhase.Prepare(ref balls, dTime, ref ballBounds);
				Assert.That(ballBounds.Length, Is.EqualTo(ballCount),
					"balls with non-finite position or velocity must be excluded from dynamic broad phase");

				PhysicsDynamicBroadPhase.FindOverlaps(in ballBounds, in nanPosBall, dTime, ref overlaps);
				Assert.That(overlaps.Length, Is.Zero, "querying with non-finite position must return empty");

				PhysicsDynamicBroadPhase.FindOverlaps(in ballBounds, in nanVelBall, dTime, ref overlaps);
				Assert.That(overlaps.Length, Is.Zero, "querying with NaN velocity must return empty");

				PhysicsDynamicBroadPhase.FindOverlaps(in ballBounds, in infVelBall, dTime, ref overlaps);
				Assert.That(overlaps.Length, Is.Zero, "querying with infinite velocity must return empty");

				for (var i = 0; i < ballCount; i++) {
					var ball = balls[i + 1];
					PhysicsDynamicBroadPhase.FindOverlaps(in ballBounds, in ball, dTime, ref overlaps);

					octreeOverlaps.Clear();
					referenceOctree.RangeAABBUnique(ball.GetSweptAabb(dTime), octreeOverlaps);
					var expected = new List<int>();
					using (var it = octreeOverlaps.GetEnumerator()) {
						while (it.MoveNext()) {
							if (it.Current != ball.Id) {
								expected.Add(it.Current);
							}
						}
					}
					expected.Sort();

					var actual = new List<int>(overlaps.Length);
					for (var j = 0; j < overlaps.Length; j++) {
						actual.Add(overlaps[j]);
					}
					Assert.That(actual, Is.EqualTo(expected), $"ball {ball.Id} equal-Min.x parity");
				}
			} finally {
				referenceOctree.Dispose();
				octreeOverlaps.Dispose();
				overlaps.Dispose();
				ballBounds.Dispose();
				balls.Dispose();
			}
		}

		[Test]
		public void ZeroKinematicCollidersBypassKinematicBroadAndNarrowPhase()
		{
			using var harness = new PhysicsStateHarness();
			var nonTransformable = new NativeParallelHashMap<int, float4x4>(1, Allocator.Persistent);
			var staticRefs = new ColliderReference(ref nonTransformable, Allocator.Persistent);
			var overlapping = new NativeParallelHashSet<int>(8, Allocator.Persistent);
			var disabled = new NativeParallelHashSet<int>(1, Allocator.Persistent);
			var staticOctree = PhysicsStaticBroadPhase.CreateOctree(PlayfieldBounds, Allocator.Persistent);
			var kinematicOctree = PhysicsStaticBroadPhase.CreateOctree(PlayfieldBounds, Allocator.Persistent);
			var cycle = new PhysicsCycle(Allocator.Persistent);
			try {
				staticRefs.Add(new PlaneCollider(new float3(0f, 0f, 1f), 0f,
					new ColliderInfo { ItemId = 1, ItemType = ItemType.Playfield }));
				harness.SetStaticColliders(ref staticRefs);

				var ball = CreateBall(1, new float3(200f, 300f, 25f), new float3(5f, 0f, 0f));
				harness.Balls.Add(1, ball);

				var state = harness.CreateState();
				Assert.That(state.KinematicColliders.Length, Is.Zero);
				state.Octree = staticOctree;
				state.DisabledCollisionItems = disabled;

				// Populate static octree with the 1 floor collider, and intentionally populate
				// kinematicOctree with overlapping dummy IDs to prove it is never queried.
				staticOctree.Insert(0, ball.GetSweptAabb(PhysicsConstants.PhysFactor));
				for (var dummy = 0; dummy < 5; dummy++) {
					kinematicOctree.Insert(dummy, ball.GetSweptAabb(PhysicsConstants.PhysFactor));
				}

				cycle.ResetCounters();
				cycle.Simulate(ref state, ref overlapping, ref kinematicOctree, PhysicsConstants.PhysFactor);

				Assert.That(cycle.Counters.Iterations, Is.EqualTo(1));
				Assert.That(cycle.Counters.BroadPhaseVisits, Is.EqualTo(1),
					"only the static octree may be queried when KinematicColliders.Length == 0");
				Assert.That(cycle.Counters.HitTests, Is.EqualTo(1),
					"kinematic narrow phase must not run when KinematicColliders.Length == 0");
			} finally {
				cycle.Dispose();
				kinematicOctree.Dispose();
				staticOctree.Dispose();
				disabled.Dispose();
				overlapping.Dispose();
				staticRefs.Dispose();
				nonTransformable.Dispose();
			}
		}

		[Test]
		public void NonEmptyKinematicCollidersRunKinematicBroadAndNarrowPhase()
		{
			using var harness = new PhysicsStateHarness();
			var nonTransformable = new NativeParallelHashMap<int, float4x4>(1, Allocator.Persistent);
			var kinematicTargets = new NativeParallelHashMap<int, float4x4>(1, Allocator.Persistent);
			var kinematicRefs = new ColliderReference(ref nonTransformable, Allocator.Persistent, true);
			var overlapping = new NativeParallelHashSet<int>(8, Allocator.Persistent);
			var disabled = new NativeParallelHashSet<int>(1, Allocator.Persistent);
			var staticOctree = PhysicsStaticBroadPhase.CreateOctree(PlayfieldBounds, Allocator.Persistent);
			var kinematicOctree = PhysicsStaticBroadPhase.CreateOctree(PlayfieldBounds, Allocator.Persistent);
			var cycle = new PhysicsCycle(Allocator.Persistent);
			try {
				const int kinematicItemId = 42;
				var identity = float4x4.identity;
				kinematicRefs.Add(new TriangleCollider(
					new float3(150f, 250f, 0f), new float3(150f, 350f, 0f), new float3(250f, 250f, 0f),
					new ColliderInfo { ItemId = kinematicItemId, ItemType = ItemType.Primitive }), identity);
				using var kinematicColliders = new NativeColliders(ref kinematicRefs, Allocator.Persistent);
				harness.KinematicTransforms.Add(kinematicItemId, identity);

				var ball = CreateBall(1, new float3(180f, 280f, 26f), new float3(0f, 0f, -30f));
				harness.Balls.Add(1, ball);

				var state = harness.CreateState();
				state.Octree = staticOctree;
				state.DisabledCollisionItems = disabled;
				state.KinematicColliders = kinematicColliders;
				state.KinematicCollidersAtIdentity = kinematicColliders;
				state.KinematicTargetTransforms = kinematicTargets;
				PhysicsKinematics.RebuildOctree(ref kinematicOctree, ref state);

				cycle.ResetCounters();
				cycle.Simulate(ref state, ref overlapping, ref kinematicOctree, PhysicsConstants.PhysFactor);

				Assert.That(cycle.Counters.BroadPhaseVisits, Is.GreaterThan(0),
					"kinematic octree must be queried when KinematicColliders.Length > 0");
				Assert.That(cycle.Counters.HitTests, Is.GreaterThan(0),
					"kinematic narrow phase must run when KinematicColliders.Length > 0");
				Assert.That(state.Balls[1].Velocity.z, Is.GreaterThanOrEqualTo(0f),
					"ball descending onto kinematic floor must collide");
			} finally {
				cycle.Dispose();
				kinematicOctree.Dispose();
				staticOctree.Dispose();
				disabled.Dispose();
				overlapping.Dispose();
				kinematicRefs.Dispose();
				kinematicTargets.Dispose();
				nonTransformable.Dispose();
			}
		}

		private static BallState CreateBall(int id, in float3 position, in float3 velocity, bool isFrozen = false)
			=> new() {
				Id = id,
				Position = position,
				Velocity = velocity,
				Radius = 25f,
				Mass = 1f,
				IsFrozen = isFrozen,
				CollisionEvent = CollisionEventData.None
			};

		private static HashSet<int> ToHashSet(in NativeParallelHashSet<int> set)
		{
			var result = new HashSet<int>();
			using var enumerator = set.GetEnumerator();
			while (enumerator.MoveNext()) {
				result.Add(enumerator.Current);
			}
			return result;
		}
	}
}
