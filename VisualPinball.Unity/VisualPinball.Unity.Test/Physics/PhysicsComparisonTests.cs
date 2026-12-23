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
using NativeTrees;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using VisualPinball.Engine.VPT;
using Object = UnityEngine.Object;

namespace VisualPinball.Unity.Test
{
	public class PhysicsComparisonTests
	{
		private sealed class Rig : IDisposable
		{
			private readonly GameObject _root = new GameObject("Unified solver test");
			internal readonly PhysicsEngineContext Context;
			internal readonly PhysicsEngine Engine;

			internal Rig(bool unified, bool floor, float slope, bool mesh, bool fold, float angle = 2,
				float? splitGap = null, bool edgeColliders = true)
			{
				const float gravity = 1.8f;
				_root.SetActive(false);
				var playfield = _root.AddComponent<PlayfieldComponent>();
				Engine = _root.AddComponent<PhysicsEngine>();
				Context = (PhysicsEngineContext)typeof(PhysicsEngine).GetField("_ctx",
					System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(Engine);
				playfield.AngleTiltMin = playfield.AngleTiltMax = slope;
				var transforms = new NativeParallelHashMap<int, float4x4>(0, Allocator.Temp);
				var colliders = new ColliderReference(ref transforms, Allocator.Temp);
				var empty = new ColliderReference(ref transforms, Allocator.Temp, true);
				try {
					if (floor) {
						var info = new ColliderInfo { ItemId = 1, ItemType = ItemType.Playfield, Material = new PhysicsMaterialData { Friction = 0.23f } };
						colliders.Add(new PlaneCollider(new float3(0, 0, 1), 0, info));
						colliders.Add(new PlaneCollider(new float3(0, 0, -1), 500, info));
					}
					if (fold) {
						// Two planes with a common edge parallel to Y. Positive
						// angles make a valley, negative angles make a ridge.
						var info = new ColliderInfo { ItemId = 300, ItemType = ItemType.Primitive,
							Material = new PhysicsMaterialData { Elasticity = 0.5f, Friction = 0.3f } };
						var a = new float3(0, -200, 0);
						var b = new float3(0, 200, 0);
						var z = 200 * math.tan(math.radians(angle));
						colliders.Add(new TriangleCollider(a, b, new float3(200, 0, z), info), float4x4.identity);
						if (splitGap.HasValue) {
							var joint = new float3(0, splitGap.Value * 0.5f, 0);
							var corner = new float3(-200, 0, z);
							colliders.Add(new TriangleCollider(b, joint, corner, info), float4x4.identity);
							colliders.Add(new TriangleCollider(-joint, a, corner, info), float4x4.identity);
							if (edgeColliders) {
								colliders.Add(new Line3DCollider(b, joint, info), float4x4.identity);
								colliders.Add(new Line3DCollider(-joint, a, info), float4x4.identity);
							}
						} else {
							colliders.Add(new TriangleCollider(b, a, new float3(-200, 0, z), info), float4x4.identity);
						}
						if (edgeColliders) colliders.Add(new Line3DCollider(a, b, info), float4x4.identity);
					}
					if (mesh) {
						// Diagonal wall and triangle planes intersect the corners of
						// the swept boxes but lie outside both spheres.
						for (var i = 0; i < 16; i++) {
							var info = new ColliderInfo { ItemId = 200 + i, ItemType = ItemType.Primitive };
							var x = i < 8 ? -25 : 25;
							var y = 21 + i % 8 * 0.4f;
							var a = new float2(x + 20, y);
							var b = new float2(x + 10, y + 10);
							colliders.Add(new LineCollider(a, b, 0, 50, info));
							info.ItemId += 16;
							colliders.Add(new TriangleCollider(new float3(a, 0), new float3(b, 0), new float3(a, 50), info), float4x4.identity);
						}
					}

					Context.PhysicsCycle = new PhysicsCycle(Allocator.Persistent, unified);
					Context.Colliders = new NativeColliders(ref colliders, Allocator.Persistent);
					Context.PhysicsEnv = new PhysicsEnv(0, playfield, gravity);
					Context.InsideOfs = new InsideOfs(Allocator.Persistent);
					Context.Rolling = new RollingPhysicsState(8, 64, Allocator.Persistent);
					Context.KinematicColliders = new NativeColliders(ref empty, Allocator.Persistent);
					Context.KinematicCollidersAtIdentity = new NativeColliders(ref empty, Allocator.Persistent);
					Context.KinematicColliderLookups = new NativeParallelHashMap<int, NativeColliderIds>(0, Allocator.Persistent);
					Context.ElasticityOverVelocityLUTs = new NativeParallelHashMap<int, FixedList512Bytes<float>>(0, Allocator.Persistent);
					Context.FrictionOverVelocityLUTs = new NativeParallelHashMap<int, FixedList512Bytes<float>>(0, Allocator.Persistent);
					var bounds = new AABB(new float3(-1000), new float3(1000));
					Context.Octree = new NativeOctree<int>(bounds, 16, 8, Allocator.Persistent);
					Context.KinematicOctree = new NativeOctree<int>(bounds, 16, 8, Allocator.Persistent);
					if (unified) {
						Context.PhysicsCycle.BuildZones(ref Context.Colliders, ref Context.KickerStates.Ref);
						Context.PhysicsCycle.PopulateUnified(ref Context.Colliders, ref Context.Octree, ref Context.DropTargetStates.Ref, ref Context.HitTargetStates.Ref);
					} else PhysicsPopulate.Populate(ref Context.Colliders, ref Context.Octree);
					Context.SimulationNativeResourcesCreated = true;
				} finally {
					empty.Dispose();
					colliders.Dispose();
					transforms.Dispose();
				}
			}

			internal BallState Ball() => Context.BallStates.Ref[1];

			internal void Put(float3 position, float3 velocity = default, int id = 1, float spin = 0)
			{
				Context.BallStates.Ref[id] = new BallState {
					Id = id, Position = position, Radius = 25, Mass = 1, Velocity = velocity,
					AngularMomentum = new float3(0, 0, spin), CollisionEvent = CollisionEventData.None,
					BallOrientation = float3x3.identity, BallOrientationForUnity = float3x3.identity
				};
			}

			internal void Advance(int ticks)
			{
				while (ticks > 0) {
					var count = math.min(100, ticks);
					ref var state = ref Context.UpdateState();
					PhysicsUpdate.Execute(ref state, ref Context.PhysicsEnv, ref Context.OverlappingColliders,
						ref Context.KinematicOctree, ref Context.PhysicsCycle, Context.PhysicsEnv.CurPhysicsFrameTime + (ulong)count * 1000);
					ticks -= count;
				}
			}

			public void Dispose()
			{
				Context.Dispose();
				Object.DestroyImmediate(_root);
			}
		}

		[TestCase(-0.25f)]
		[TestCase(0.25f)]
		public void SplitFaceWithoutEdgeCollidersMatchesUnsplitFace(float x)
		{
			// The pressure patch crosses the seam, but the centre only projects
			// onto one side. An internal edge must not cut away half the patch.
			using var whole = new Rig(true, false, 0, false, true, 0, edgeColliders: false);
			using var split = new Rig(true, false, 0, false, true, 0, splitGap: 0, edgeColliders: false);
			var position = new float3(x, 40, 24.99f);
			whole.Put(position);
			split.Put(position);
			whole.Advance(1);
			split.Advance(1);
			Assert.That(math.distance(whole.Ball().Velocity, split.Ball().Velocity), Is.LessThan(1e-5f));
			Assert.That(split.Context.PhysicsCycle.UnifiedFailures, Is.Zero);
		}

		[Test]
		public void IncompleteSplitLeavesAnExposedEdge()
		{
			using var rig = new Rig(true, false, 0, false, true, 0, splitGap: 8, edgeColliders: false);
			rig.Put(new float3(0.25f, 0, 24.99f));
			rig.Advance(1);
			// No reverse chain spans the gap. The clipped patch still
			// generates a lateral reaction at the exposed edge.
			Assert.That(math.abs(rig.Ball().Velocity.x), Is.GreaterThan(1e-5f));
		}

		[TestCase(-1)]
		[TestCase(1)]
		public void RollingAcrossSplitCoplanarEdgeKeepsSupport(int direction)
		{
			using var rig = new Rig(true, false, 0, false, true, 0, splitGap: 0);
			rig.Put(new float3(-direction * 4, 40, 25), new float3(direction * 2, 0, 0));
			for (var i = 0; i < 65; i++) {
				rig.Advance(1);
				Assert.That(rig.Ball().Position.z, Is.EqualTo(25).Within(0.02), $"tick {i}");
			}
			Assert.That(direction * rig.Ball().Position.x, Is.GreaterThan(2));
			Assert.That(rig.Context.PhysicsCycle.UnifiedFailures, Is.Zero);
		}

		[TestCase(false)]
		[TestCase(true)]
		public void MeasureMatchedWorkloads(bool unified)
		{
			foreach (var scenario in new[] { "flight", "rolling", "pair", "mesh", "flat", "valley", "ridge" }) {
				var fold = scenario == "flat" || scenario == "valley" || scenario == "ridge";
				var pair = scenario == "pair" || scenario == "mesh";
				var count = pair || scenario == "rolling" ? 4 : 1;
				var ticks = fold ? 10 : 50;
				var repeats = fold ? 24 : 12;
				using var rig = new Rig(unified, !fold && scenario != "flight", fold ? 0 : 6.5f, scenario == "mesh", fold,
					scenario == "flat" ? 0 : scenario == "valley" ? 2 : -2);
				for (var i = 1; i <= count; i++) rig.Context.Rolling.RegisterBall(i, 1);
				var samples = new double[9];
				var timer = new Stopwatch();
				for (var pass = -2; pass < samples.Length; pass++) {
					timer.Reset();
					for (var repeat = 0; repeat < repeats; repeat++) {
						if (fold) rig.Put(new float3(0, 0, 28), new float3(0, 0, -30));
						else if (scenario == "flight") rig.Put(new float3(0, 0, 170), new float3(0, 20, 0));
						else {
							for (var id = 1; id <= count; id++) rig.Put(new float3(100 * id, 0, 25), new float3(0, 5, 0), id);
							if (pair) {
								rig.Put(new float3(-25, 0, 25), new float3(25, 0, 0));
								rig.Put(new float3(25, 0, 25), new float3(-25, 0, 0), 2);
							}
						}
						timer.Start();
						rig.Advance(ticks);
						timer.Stop();
					}
					if (pass >= 0) samples[pass] = timer.Elapsed.TotalMilliseconds * 1000 / (ticks * repeats);
				}
				Array.Sort(samples);
				var b = rig.Ball();
				Assert.That(math.all(math.isfinite(b.Position)), Is.True);
				Assert.That(math.all(math.isfinite(b.Velocity)), Is.True);
				if (unified) Assert.That(rig.Context.PhysicsCycle.UnifiedFailures, Is.Zero);
				TestContext.WriteLine($"MATCH {unified} {scenario} {samples[4]:F4} [{samples[0]:F4},{samples[8]:F4}] p={b.Position} v={b.Velocity}");
			}
		}
	}
}
