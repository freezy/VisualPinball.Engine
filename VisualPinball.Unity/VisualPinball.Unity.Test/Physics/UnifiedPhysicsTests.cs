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
using System.Threading.Tasks;
using NativeTrees;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using VisualPinball.Engine.Game;
using VisualPinball.Engine.VPT;
using VisualPinball.Unity.Collections;
using Object = UnityEngine.Object;

namespace VisualPinball.Unity.Test
{
	public class UnifiedPhysicsTests
	{
		private enum SupportFace { None, Static, Kinematic }

		private sealed class Rig : IDisposable
		{
			private readonly GameObject _root = new GameObject("Unified solver test");
			internal readonly PhysicsEngineContext Context;
			internal readonly PhysicsEngine Engine;
			internal readonly int RubberId;

			internal Rig(bool unified = true, float gravity = 1.8f, bool floor = true, int bat = 0, bool target = false,
				bool rod = false, bool? sling = null, bool guided = false, float slope = 0, int points = 0, bool curved = false, int fan = 0,
				bool backstop = false, bool? spinner = null, bool? bumper = null, bool mesh = false, bool selfWired = true, int wire = 0,
				int sensors = 0, bool kicker = false, bool fallIn = true, bool drop = false, bool blade = false, bool cup = false, bool fallThrough = false,
				SupportFace support = SupportFace.None, bool sideWall = false, bool recoveryHinge = false, float wallX = 30, bool angledWall = false,
				float kickerX = 0, float targetX = 0, bool slopedDrop = false)
			{
				kicker |= cup;
				_root.SetActive(false);
				var playfield = _root.AddComponent<PlayfieldComponent>();
				Engine = _root.AddComponent<PhysicsEngine>();
				Context = (PhysicsEngineContext)typeof(PhysicsEngine).GetField("_ctx",
					System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(Engine);
				playfield.AngleTiltMin = playfield.AngleTiltMax = slope;
				var transforms = new NativeParallelHashMap<int, float4x4>(0, Allocator.Temp);
				var colliders = new ColliderReference(ref transforms, Allocator.Temp);
				var kinematicColliders = new ColliderReference(ref transforms, Allocator.Temp, true);
				try {
					if (floor) {
						var info = new ColliderInfo { ItemId = 1, ItemType = ItemType.Playfield, RollingSurfaceId = 13, Material = new PhysicsMaterialData { Friction = 0.23f } };
						colliders.Add(new PlaneCollider(new float3(0, 0, 1), 0, info));
						colliders.Add(new PlaneCollider(new float3(0, 0, -1), 500, info));
					}
					var batId = -1;
					if (bat != 0) {
						var end = bat * math.radians(41.5f);
						var info = new ColliderInfo { ItemId = 3, ItemType = ItemType.Flipper };
						batId = colliders.Add(new FlipperCollider(50, 135, 20, 12, 0, end, info), float4x4.identity);
						Context.FlipperStates.Ref[3] = new FlipperState {
							Static = new FlipperStaticData { AngleEnd = end, EndRadius = 12, FlipperRadius = 135, Inertia = 2500 },
							Tricks = new FlipperTricksData { AngleEnd = end, OriginalAngleEnd = end },
						};
					}
					var targetId = -1;
					if (sideWall) {
						var wall = new ColliderInfo { ItemId = 45, ItemType = ItemType.Surface };
						targetId = colliders.Lookups.Length;
						colliders.Add(new LineCollider(new float2(wallX, -100), new float2(wallX, 100), 0, 50, wall), float4x4.identity);
					}
					if (target || drop || blade) {
						var info = new ColliderInfo { ItemId = 4, ItemType = ItemType.HitTarget, FireEvents = true };
						if (slopedDrop) {
							targetId = colliders.Add(new TriangleCollider(
								new float3(targetX, -40, 20), new float3(targetX, 40, 20), new float3(targetX + 30, 0, 50), info), float4x4.identity);
							colliders.Add(new Line3DCollider(new float3(targetX, -40, 20), new float3(targetX, 40, 20), info), float4x4.identity);
							colliders.Add(new PointCollider(new float3(targetX, 0, 20), info), float4x4.identity);
							var backInfo = new ColliderInfo { ItemId = 4, ItemType = ItemType.Primitive, FireEvents = false };
							colliders.Add(new TriangleCollider(
								new float3(targetX + 6, -40, 20), new float3(targetX + 36, 0, 50), new float3(targetX + 6, 40, 20), backInfo), float4x4.identity);
						} else {
							targetId = colliders.Add(new TriangleCollider(new float3(targetX, targetX > 0 ? 100 : -100, 0), new float3(targetX, 0, 100),
								new float3(targetX, targetX > 0 ? -100 : 100, 0), info), float4x4.identity);
						}
						if (drop) {
							Context.DropTargetStates.Ref[4] = new DropTargetState(4,
								new DropTargetStaticState { Speed = slopedDrop ? 0.4f : 5f, RaiseDelay = 3, UseHitEvent = true },
								new DropTargetAnimationState { DropDistance = slopedDrop ? 50f : 100f });
						} else Context.HitTargetStates.Ref[4] = new HitTargetState { Blade = blade ? new UnifiedBlade(-90) : default };
					}
					var rodId = -1;
					if (rod) {
						var plunger = _root.AddComponent<PlungerComponent>();
						var collider = _root.AddComponent<PlungerColliderComponent>();
						collider.Stroke = 120;
						collider.ParkPosition = 0.2f;
						var info = new ColliderInfo { ItemId = 5, ItemType = ItemType.Plunger };
						rodId = colliders.Add(new PlungerCollider(plunger, collider, info), float4x4.identity);
						Context.PlungerStates.Ref[5] = new PlungerState {
							Static = new PlungerStaticState { FrameEnd = -120, FrameLen = 120, RestPosition = 0.2f, ColliderId = rodId, NumFrames = 32 },
							Movement = new PlungerMovementState { TravelLimit = -120, Position = -96 }
						};
					}
					var slingId = -1;
					if (sling.HasValue) {
						var info = new ColliderInfo { ItemId = 6, ItemType = ItemType.Surface, FireEvents = true };
						slingId = colliders.Lookups.Length;
						var a = guided ? new float2(-100, 6) : new float2(0, 100);
						var b = guided ? new float2(100, 6) : new float2(0, -100);
						colliders.Add(new LineSlingshotCollider(80, a, b, 0, 50, info), float4x4.identity);
						if (guided) {
							var back = new float2(0, -12);
							colliders.Add(new LineCollider(b, b + back, 0, 31, info), float4x4.identity);
							colliders.Add(new LineCollider(b + back, a + back, 0, 31, info), float4x4.identity);
							colliders.Add(new LineCollider(a + back, a, 0, 31, info), float4x4.identity);
							colliders.Add(new Line3DCollider(new float3(a, 31), new float3(b, 31), info), float4x4.identity);
						}
						Context.SurfaceStates.Ref[6] = new SurfaceState(new LineSlingshotState { IsDisabled = !sling.Value });
					}
					Context.PhysicsCycle = new PhysicsCycle(Allocator.Persistent, unified);
					var firstBand = colliders.Lookups.Length;
					if (angledWall) {
						// x + 0.05y = 65. This clips the proposed x=45 but stays
						// clear as the ball slides along x=35 around the pivot.
						var wall = new ColliderInfo { ItemId = 46, ItemType = ItemType.Surface };
						colliders.Add(new LineCollider(new float2(70, -100), new float2(60, 100), 0, 50, wall), float4x4.identity);
					}
					if (fan > 0) {
						var info = new ColliderInfo { ItemId = 91, ItemType = ItemType.Primitive };
						var x = new float3(100, 0, 0);
						var y = new float3(0, 100, 0);
						var corners = new[] { x, -y, -x, y, x };
						for (var i = 0; i < fan; i++) {
							colliders.Add(new TriangleCollider(float3.zero, corners[i], corners[i + 1], info), float4x4.identity);
						}
					}
					for (var zone = 0; zone < sensors; zone++) {
						var info = new ColliderInfo { ItemId = 50 + zone, ItemType = ItemType.Trigger, FireEvents = true };
						var x = (sensors - zone - 1) * 5f;
						var corners = new[] { new float2(x, -4), new float2(x + 1, -4), new float2(x + 1, 4), new float2(x, 4) };
						for (var j = 0; j < 4; j++) {
							colliders.Add(new LineCollider(corners[j], corners[(j + 1) % 4], 0, 30, info), float4x4.identity);
						}
						Context.TriggerStates.Ref[info.ItemId] = default;
					}
					if (kicker) {
						var info = new ColliderInfo { ItemId = 10, ItemType = ItemType.Kicker, FireEvents = true };
						colliders.Add(new CircleCollider(new float2(kickerX, 0), 10, 0, 35, info, ColliderType.KickerCircle), float4x4.identity);
						Context.KickerStates.Ref[10] = new KickerState(new KickerStaticState {
								FallThrough = fallThrough, FallIn = fallIn, LegacyMode = true, PhysicalCup = cup
							}, default,
							new ColliderMeshData(new VisualPinball.Engine.Math.Vertex3DNoTex2[1], 10, default, Allocator.Persistent));
					}
					if (wire == TriggerShape.TriggerButton || wire == TriggerShape.TriggerStar) {
						var info = new ColliderInfo { ItemId = 9, ItemType = ItemType.Trigger, FireEvents = true };
						colliders.Add(new CircleCollider(default, 25, 0, 35, info, ColliderType.TriggerCircle), float4x4.identity);
						Context.TriggerStates.Ref[9] = new TriggerState { Static = new TriggerStaticState { Shape = wire } };
					} else if (wire != 0) {
						colliders.Wires = Context.PhysicsCycle.Wires;
						var info = new ColliderInfo { ItemId = 9, ItemType = ItemType.Trigger, FireEvents = true };
						Assert.That(UnifiedWire.Bake(ref colliders, info, float4x4.identity, wire), Is.True);
						Context.TriggerStates.Ref[9] = new TriggerState { Wire = true };
					}
					if (bumper.HasValue) {
						var info = new ColliderInfo { ItemId = 8, ItemType = ItemType.Bumper, FireEvents = true };
						var radius = (float)(0.03175 / UnifiedContactLaw.Length);
						colliders.Add(new CircleCollider(default, radius, 0, 100, info, ColliderType.Bumper), float4x4.identity);
						colliders.Add(new CircleCollider(default, radius / 2, 0, 100, info), float4x4.identity);
						Context.BumperStates.Ref[8] = new BumperState { IsSwitchWiredToCoil = bumper.Value };
					}
					if (spinner.HasValue) {
						colliders.Bands = Context.PhysicsCycle.Bands;
						var info = new ColliderInfo { ItemId = 7, ItemType = spinner.Value ? ItemType.Spinner : ItemType.Gate, FireEvents = true };
						var left = new float2(-36, 0);
						var right = new float2(36, 0);
						var a = new LineCollider(left, right, 10, 60, info);
						var b = new LineCollider(right, left, 10, 60, info);
						if (spinner.Value) {
							colliders.Add(new SpinnerCollider(in a, in b, 60, info), float4x4.identity);
							Context.SpinnerStates.Ref[7] = default;
						} else {
							colliders.Add(new GateCollider(in a, in b, info), float4x4.identity);
							Context.GateStates.Ref[7] = new GateState { Static = new GateStaticState { AngleMax = math.PI / 2, Height = 60 } };
						}
					}
					if (backstop) {
						var info = new ColliderInfo { ItemId = 99, ItemType = ItemType.Primitive };
						colliders.Add(new PointCollider(new float3(-50.6f, 0, 25), info), float4x4.identity);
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
					for (var i = 0; i < points; i++) {
						// Mesh vertices in the corners of the swept box, clear of the sphere.
						var info = new ColliderInfo { ItemId = 100 + i, ItemType = ItemType.Primitive };
						colliders.Add(new PointCollider(new float3(i % 2 == 0 ? -24 : 24,
							20 + i % 4, 45 + i / 8), info), float4x4.identity);
					}
					if (guided) {
						colliders.Bands = Context.PhysicsCycle.Bands;
						colliders.BandSegments = Context.PhysicsCycle.BandSegments;
						var go = new GameObject("Guided band");
						go.transform.SetParent(_root.transform, false);
						var rubber = go.AddComponent<RubberComponent>();
						rubber._thickness = 12;
						rubber.SetGuideBindings(null);
						rubber.ApplyGuidedBake(Capsule(curved), null, Matrix4x4.Translate(new Vector3(-60, 30, 0)), default, 1);
						Assert.That(rubber.TryGetUsableGuidedPath(out var error), Is.True, error);
						var collider = go.AddComponent<RubberColliderComponent>();
						collider.ZOffset = 2;
						((ICollidableComponent)collider).GetColliders(null, null, ref colliders,
							float4x4.Translate(new float3(60, -30, 23)), 0);
					}
					if (support != SupportFace.None) {
						var info = new ColliderInfo { ItemId = 42, ItemType = ItemType.Primitive };
						var face = new TriangleCollider(new float3(-200, -200, 0), new float3(0, 200, 0),
							new float3(200, -200, 0), info);
						if (support == SupportFace.Kinematic) {
							kinematicColliders.Add(face, float4x4.identity);
							Context.KinematicTransforms.Ref[42] = float4x4.identity;
							Context.KinematicTargetTransforms.Ref[42] = float4x4.identity;
						} else {
							colliders.Add(face, float4x4.identity);
						}
					}
					if (recoveryHinge) {
						var pivot = new float3(74.5f, 0, 25);
						Context.SpringHingeStates.Ref[12] = new SpringHingeState(12, new SpringHingeStaticState {
							OwnerId = 12, Pivot = pivot, Axis = new float3(0, 0, 1),
							Inertia = 10, MinimumAngle = -math.PI, MaximumAngle = math.PI
						}, default);
						colliders.Add(new SpringHingeCollider(12, pivot, float3.zero, new float3(2, 20, 20),
							new float3(1, 0, 0), new float3(0, 1, 0), new float3(0, 0, 1),
							new ColliderInfo { ItemId = 12, Material = new PhysicsMaterialData { Elasticity = 0.5f } }));
					}
					Context.PhysicsEnv = new PhysicsEnv(0, playfield, gravity);
					Context.InsideOfs = new InsideOfs(Allocator.Persistent);
					Context.Rolling = new RollingPhysicsState(8, 64, Allocator.Persistent);
					Context.Colliders = new NativeColliders(ref colliders, Allocator.Persistent);
					if (unified) Context.PhysicsCycle.BuildZones(ref Context.Colliders, ref Context.KickerStates.Ref);
					if (guided && sling.HasValue) {
						var id = RubberId = Context.Colliders.GetItemId(firstBand);
						Assert.That(Context.PhysicsCycle.BindSling(ref Context.Colliders, id, 6, 0, 0.5f, 2, 18,
							selfWired ? 0.020 : 0), Is.True);
					}
					Context.KinematicColliders = new NativeColliders(ref kinematicColliders, Allocator.Persistent);
					Context.KinematicCollidersAtIdentity = new NativeColliders(ref kinematicColliders, Allocator.Persistent);
					Context.KinematicColliderLookups = kinematicColliders.CreateLookup(Allocator.Persistent);
					Context.ElasticityOverVelocityLUTs = new NativeParallelHashMap<int, FixedList512Bytes<float>>(0, Allocator.Persistent);
					Context.FrictionOverVelocityLUTs = new NativeParallelHashMap<int, FixedList512Bytes<float>>(0, Allocator.Persistent);
					var bounds = new AABB(new float3(-1000), new float3(1000));
					Context.Octree = new NativeOctree<int>(bounds, 16, 8, Allocator.Persistent);
					Context.KinematicOctree = new NativeOctree<int>(bounds, 16, 8, Allocator.Persistent);
					if (support == SupportFace.Kinematic) Context.KinematicOctree.Insert(0, bounds);
					if (sensors > 0 || kicker || drop || blade) Context.PhysicsCycle.PopulateUnified(ref Context.Colliders,
						ref Context.Octree, ref Context.DropTargetStates.Ref, ref Context.HitTargetStates.Ref);
					for (var id = firstBand; sensors == 0 && !kicker && id < colliders.Lookups.Length; id++) {
						Context.Octree.Insert(id, Context.Colliders.GetAabb(id));
					}
					if (batId >= 0) Context.Octree.Insert(batId, bounds);
					if (targetId >= 0 && !drop && !blade) Context.Octree.Insert(targetId, bounds);
					if (rodId >= 0) Context.Octree.Insert(rodId, bounds);
					if (slingId >= 0) {
						for (var id = slingId; id < firstBand; id++) Context.Octree.Insert(id, bounds);
					}
					if (floor && sensors == 0 && !kicker) {
						Context.Octree.Insert(0, bounds);
						Context.Octree.Insert(1, bounds);
					}
					Context.SimulationNativeResourcesCreated = true;
				} finally {
					kinematicColliders.Dispose();
					colliders.Dispose();
					transforms.Dispose();
				}
			}

			internal BallState Ball(int id = 1) => Context.BallStates.Ref[id];

			internal void AddMagnet(MagnetForceProfile profile = MagnetForceProfile.Physical)
			{
				Context.MagnetStates.Ref[11] = new MagnetState {
					IsEnabled = true, MagnetType = MagnetType.Playfield, Profile = profile,
					Strength = 10, CommandedPower = 1, Radius = 95
				};
				Context.PhysicsCycle.BuildMagnets(ref Context.MagnetStates.Ref);
			}

			internal void AddStop()
			{
				var bands = Context.PhysicsCycle.Bands;
				var segments = Context.PhysicsCycle.BandSegments;
				var guide = bands[0];
				guide.AddStop(ref segments, new float2(0, -12), 8);
				bands[0] = guide;
			}

			internal void Put(float3 position, float3 velocity = default, int id = 1, float spin = 0)
			{
				Context.BallStates.Ref[id] = new BallState {
					Id = id, Position = position, Radius = 25, Mass = 1, Velocity = velocity,
					AngularMomentum = new float3(0, 0, spin), CollisionEvent = CollisionEventData.None,
					BallOrientation = float3x3.identity, BallOrientationForUnity = float3x3.identity
				};
			}

			internal void Run(int ticks)
			{
				Advance(ticks);
				Assert.That(Context.PhysicsCycle.UnifiedFailures, Is.Zero, "Newton hit the minimum step");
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

		[Test]
		public void GuidedRubberRequiresARigidFrame()
		{
			var frame = float4x4.RotateZ(0.7f);
			frame.c3.xyz = new float3(70, -5, 20);
			Assert.That(UnifiedBandGeometry.SupportsFrame(frame), Is.True);
			Assert.That(UnifiedBandGeometry.SupportsFrame(float4x4.Scale(2)), Is.False);
			Assert.That(UnifiedBandGeometry.SupportsFrame(float4x4.Scale(1, 1, 0.7f)), Is.False);
			frame.c1 = frame.c0;
			Assert.That(UnifiedBandGeometry.SupportsFrame(frame), Is.False);
		}

		[TestCase(1, 8)]
		[TestCase(3, 16)]
		[TestCase(3, 33)]
		public void KinematicLiftCarriesRestingBallsWithoutLaunchingThem(int count, int frameMs)
		{
			using var rig = new Rig(floor: false, support: SupportFace.Kinematic);
			for (var i = 0; i < count; i++) rig.Put(new float3(50 * (i - 1), 0, 25), id: i + 1);
			rig.Run(100);
			const float speed = 0.38f;
			for (var frame = 1; frame <= 20; frame++) {
				// The first sample after a pause has a pose but no measured velocity.
				var height = speed * 0.1f * frameMs * frame;
				rig.Context.KinematicTargetTransforms.Ref[42] = float4x4.Translate(new float3(0, 0, height));
				rig.Context.KinematicVelocities.Ref[42] = new KinematicVelocityState {
					LinearVelocity = new float3(0, 0, frame == 1 ? 0 : speed),
					LastAppliedUsec = rig.Context.PhysicsEnv.CurPhysicsFrameTime
				};
				rig.Run(frameMs);
				for (var i = 1; i <= count; i++) {
					var ball = rig.Ball(i);
					Assert.That(ball.Position.z - height, Is.EqualTo(25).Within(2), $"Frame {frame}, ball {i}");
					Assert.That(math.length(ball.Velocity), Is.LessThan(1.5f));
				}
			}
		}

		[Test]
		public void KinematicSurfacePreservesCompressionFromBallImpact()
		{
			using var rig = new Rig(floor: false, support: SupportFace.Kinematic);
			using var fixedFace = new Rig(floor: false, support: SupportFace.Static);
			foreach (var table in new[] { rig, fixedFace }) {
				table.Put(new float3(0, 0, 45), new float3(0, 0, -10));
				table.Run(40);
			}
			Assert.That(rig.Ball().Velocity.z, Is.Positive);
			Assert.That(rig.Ball().Velocity.z, Is.EqualTo(fixedFace.Ball().Velocity.z).Within(0.01f));
		}

		private static RubberPathElement[] Capsule(bool curved)
		{
			RubberPathElement Span(float x, float y) => new RubberPathElement {
				Type = RubberPathElementType.FreeSpan, Start = new float2(x, y), End = new float2(-x, y),
				Control1 = new float2(x / 3, y), Control2 = new float2(-x / 3, y), Length = 200
			};
			RubberPathElement Post(float x, float angle) => new RubberPathElement {
				Type = RubberPathElementType.SupportedArc, Center = new float2(x, -20), Radius = 20,
				StartAngleRad = angle, SweepAngleRad = math.PI, Length = 20 * math.PI
			};
			var path = new[] { Span(100, 0), Post(-100, math.PI / 2), Span(-100, -40), Post(100, -math.PI / 2) };
			path[1].Start = path[0].End;
			path[1].End = path[2].Start;
			path[3].Start = path[2].End;
			path[3].End = path[0].Start;
			if (curved) {
				path[0].Control1.y = path[0].Control2.y = 20;
				path[0].Length = RubberPathMath.FreeSpanLength(path[0]);
			}
			for (var i = 1; i < path.Length; i++) path[i].StartDistance = path[i - 1].StartDistance + path[i - 1].Length;
			return path;
		}

		private static void SharedPair(Rig rig, double first, double second)
		{
			rig.Put(new float3(-35, 31, 25), new float3(0, (float)(-first / UnifiedContactLaw.Speed), 0));
			rig.Put(new float3(35, 31, 25), new float3(0, (float)(-second / UnifiedContactLaw.Speed), 0), 2);
		}

		// Two balls on one CordFixed span at 25 ms. The faster equal
		// pair collide on rebound. Use the same steel law for that impact.
		[TestCase(1, 1, .10370399, .90594594, -9.71313579, -.10370399, .90594594, 9.71313579)]
		[TestCase(2, 2, -.34804022, 1.62145094, -37.98505047, .34804022, 1.62145094, 37.98505047)]
		[TestCase(2, 1, .26359922, 1.25278851, -17.12060185, -.17757820, 1.42792956, 17.62194308)]
		[TestCase(2, 0, .17973272, 1.67556009, -15.35813960, 0, 0, 0)]
		[TestCase(2, .5, .21061008, 1.39804433, -12.28427175, -.07566133, 1.08299295, 5.45631840)]
		[TestCase(1, 1, .00041163, .91564010, -.02589251, -.00041163, .91564010, .02589251, true)]
		[TestCase(2, 2, -.13487115, 1.67545437, 7.40847307, .13487115, 1.67545437, -7.40847307, true)]
		[TestCase(2, 1, -.13688942, 1.66084078, 7.01607537, .00110649, .95217256, -.06707368, true)]
		[TestCase(2, 0, -.13344745, 1.68139788, 7.72676168, 0, 0, 0, true)]
		[TestCase(2, .5, -.13742237, 1.65834874, 6.99438123, -.01511911, .56526540, .91178391, true)]
		public void SharedSpanMatchesCordFixed(double first, double second, double ax, double ay, double aw,
			double bx, double by, double bw, bool stop = false)
		{
			using var rig = new Rig(gravity: 0, floor: false, guided: true);
			if (stop) rig.AddStop();
			SharedPair(rig, first, second);
			rig.Run(25);
			Check(rig.Ball(), ax, ay, aw);
			Check(rig.Ball(2), bx, by, bw);

			static void Check(BallState ball, double vx, double vy, double spin)
			{
				var velocity = (double2)ball.Velocity.xy * UnifiedContactLaw.Speed;
				var omega = ball.AngularMomentum.z * 100 / ball.Inertia;
				TestContext.WriteLine($"shared {velocity} spin={omega}");
				Assert.That(math.distance(velocity, new double2(vx, vy)), Is.LessThan(0.0001));
				Assert.That(omega, Is.EqualTo(spin).Within(0.001));
			}
		}

		// CordFixed::Part with two 107.95 mm free spans, tan delta .05,
		// alpha .09, 100 us steps and 10.795 mm post wraps (bandPath=true).
		[TestCase(1, .006159761, .916733366)]
		[TestCase(2, .011670496, 1.690044102)]
		[TestCase(3, .016616475, 2.347979143)]
		[TestCase(4, .021084631, 2.911943944)]
		public void GuidedSpanMatchesCordFixed(double speed, double dent, double rebound)
		{
			using var rig = new Rig(gravity: 0, floor: false, guided: true);
			Assert.That(rig.Context.Colliders.Length, Is.EqualTo(4));
			rig.Put(new float3(0, 31, 25), new float3(0, (float)(-speed / UnifiedContactLaw.Speed), 0));
			var deepest = 0.0;
			for (var i = 0; i < 25; i++) {
				rig.Run(1);
				deepest = math.max(deepest, (31 - rig.Ball().Position.y) * UnifiedContactLaw.Length);
			}
			var vy = rig.Ball().Velocity.y * UnifiedContactLaw.Speed;
			TestContext.WriteLine($"dent={deepest}, rebound={vy}");
			Assert.That(deepest, Is.EqualTo(dent).Within(0.0001));
			Assert.That(vy, Is.EqualTo(rebound).Within(0.002));
			Assert.That(rig.Ball().Position.y, Is.GreaterThan(31));
		}

		[TestCase(1, .2755455351, .9233874395, -56.8200272)]
		[TestCase(2, .2514397154, 1.700539651, -52.7073582)]
		[TestCase(3, .2129983172, 2.360170846, -47.8641087)]
		[TestCase(4, .1669458554, 2.924231518, -42.7513266)]
		public void GuidedGripMatchesCordFixed(double speed, double vx, double vy, double spin)
		{
			using var rig = new Rig(gravity: 0, floor: false, guided: true);
			rig.Put(new float3(0, 31, 25), (float3)(new double3(0.6, -speed, 0) / UnifiedContactLaw.Speed));
			rig.Run(25);
			var ball = rig.Ball();
			var velocity = (double3)ball.Velocity * UnifiedContactLaw.Speed;
			var omega = ball.AngularMomentum.z * 100 / ball.Inertia;
			TestContext.WriteLine($"cord velocity={velocity} spin={omega}");
			Assert.That(math.distance(velocity, new double3(vx, vy, 0)), Is.LessThan(.002));
			Assert.That(omega, Is.EqualTo(spin).Within(.1));
		}

		[TestCase(1, .137557216, .875355010, .238910462)]
		[TestCase(2, .123919511, 1.559109543, .568252007)]
		[TestCase(3, .102246787, 2.054743279, .981208228)]
		[TestCase(4, .076000133, 2.357200510, 1.449284102)]
		public void GuidedSpanLiftsAnOffsetBall(double speed, double vx, double vy, double vz)
		{
			using var rig = new Rig(gravity: 0, floor: false, guided: true);
			var z = (float)(0.002 / UnifiedContactLaw.Length);
			rig.Put(new float3(0, math.sqrt(31 * 31 - z * z), 25 + z),
				(float3)(new double3(0.3, -speed, 0) / UnifiedContactLaw.Speed));
			rig.Run(25);
			var velocity = (double3)rig.Ball().Velocity * UnifiedContactLaw.Speed;
			TestContext.WriteLine($"lift velocity={velocity}");
			Assert.That(math.distance(velocity, new double3(vx, vy, vz)), Is.LessThan(.002));
		}

		[Test]
		public void GuidedRubberOnAPostIsBacked()
		{
			using var rig = new Rig(gravity: 0, floor: false, guided: true);
			rig.Put(new float3(151, -20, 25), new float3(-20, 0, 0));
			rig.Run(10);
			Assert.That(rig.Ball().Velocity.x, Is.GreaterThan(0));
			Assert.That(rig.Ball().Velocity.y, Is.EqualTo(0).Within(1e-4));
		}

		// Group::Step through separation at 25 µs per step. A sweep of
		// tangential speeds exercises the transition from slip to grip.
		[TestCase(0.01, 0.0068898742, 0.4564949993)]
		[TestCase(0.10, 0.0682573184, 5.1342078367)]
		[TestCase(0.30, 0.2007328850, 17.1148473883)]
		[TestCase(0.60, 0.4336908207, 29.4204393912)]
		[TestCase(1.00, 0.6966790814, 54.7472576405)]
		[TestCase(2.00, 1.6270501731, 67.6194837572)]
		public void ObliqueReboundMatchesGroupStep(double incoming, double speed, double spin)
		{
			const double r = 25 * UnifiedContactLaw.Length;
			const double h = 25e-6;
			var balls = new NativeList<UnifiedBall>(1, Allocator.Temp);
			var contacts = new NativeList<UnifiedContact>(1, Allocator.Temp);
			var solver = new UnifiedNewton(Allocator.Temp);
			try {
				balls.Add(new UnifiedBall {
					Radius = r, InvMass = 12.5, InvInertia = 2.5 * 12.5 / (r * r),
					StartVelocity = new double3(incoming, 0, -1)
				});
				contacts.Add(new UnifiedContact {
					A = 0, B = -1, Drive = -1, Normal = new double3(0, 0, 1),
					Law = UnifiedContactLaw.Create(ItemType.Playfield, r, 0.23)
				});
				for (var i = 0; i < 11; i++) {
					Assert.That(solver.Solve(ref balls, ref contacts, h), $"step {i}");
					var b = balls[0];
					var c = contacts[0];
					c.Depth -= 0.5 * h * (b.StartVelocity.z + b.Velocity.z);
					c.Initial = c.Patch;
					contacts[0] = c;
					b.StartVelocity = b.Velocity;
					b.StartSpin = b.Spin;
					balls[0] = b;
				}
				TestContext.WriteLine($"oblique {incoming} {balls[0].Velocity.x} {balls[0].Spin.y}");
				Assert.That(balls[0].Velocity.z, Is.EqualTo(0.6215209864).Within(1e-6));
				Assert.That(balls[0].Velocity.x, Is.EqualTo(speed).Within(1e-6));
				Assert.That(balls[0].Spin.y, Is.EqualTo(spin).Within(1e-4));
			} finally {
				solver.Dispose();
				contacts.Dispose();
				balls.Dispose();
			}
		}

		// Single-step reference from GroupStep::Group::Step at 8606d0735.
		// Zero gravity, standard 80 g balls just touching. Floor and wall both
		// use the playfield material (mu .23), pair cases use steel on steel.
		[TestCase(0, 0, -1, 0, 0, -.9458873943, 0, 0, 0)]
		[TestCase(.3, .04, -1, .2876632774, .0383551036, -.9458873943, -.3035151256, 2.276363442, 0)]
		[TestCase(-.6, .15, -1, -.5654532194, .1462087725, -.9410036223, -.5565805542, -1.268482208, .1419740661)]
		[TestCase(1, 0, 0, .9901884123, 0, 0, 0, 0, 0)]
		[TestCase(1, .3, 0, .9901885418, .2985286995, 0, 0, 0, -.2726275345)]
		[TestCase(1, 0, 0, .9901879345, 0, 0, 0, 0, 0, 3)]
		public void MatchesGroupStep(double x, double y, double z, double vx, double vy, double vz,
			double wx, double wy, double wz, int count = 2)
		{
			const double r = 25 * UnifiedContactLaw.Length;
			var balls = new NativeList<UnifiedBall>(3, Allocator.Temp);
			var contacts = new NativeList<UnifiedContact>(2, Allocator.Temp);
			var solver = new UnifiedNewton(Allocator.Temp);
			try {
				if (z < 0) count = 1;
				for (var i = 0; i < count; i++) {
					balls.Add(new UnifiedBall {
						Radius = r, InvMass = 12.5, InvInertia = 2.5 * 12.5 / (r * r),
						StartVelocity = i == 0 ? new double3(x, y, z) : double3.zero
					});
				}
				for (var i = 0; i < (count > 1 ? count - 1 : x < 0 ? 2 : 1); i++) {
					contacts.Add(new UnifiedContact {
						A = count > 1 ? i : 0, B = count > 1 ? i + 1 : -1, Drive = -1,
						Normal = count > 1 ? new double3(-1, 0, 0) : i == 0 ? new double3(0, 0, 1) : new double3(1, 0, 0),
						Law = count > 1 ? UnifiedContactLaw.Create(ItemType.Ball, r / 2)
							: UnifiedContactLaw.Create(ItemType.Playfield, r, .23)
					});
				}
				Assert.That(solver.Solve(ref balls, ref contacts, count == 1 ? 25e-6 : 7.5e-6));
				if (count > 1) Assert.That(solver.LargestSystem, Is.EqualTo(count * 6));
				Assert.That(math.distance(balls[0].Velocity, new double3(vx, vy, vz)), Is.LessThan(1e-6), balls[0].Velocity.ToString());
				Assert.That(math.distance(balls[0].Spin, new double3(wx, wy, wz)) * r, Is.LessThan(1e-6), balls[0].Spin.ToString());
				if (count > 1) {
					var total = double3.zero;
					for (var i = 0; i < count; i++) total += balls[i].Velocity;
					Assert.That(math.distance(total, new double3(x, y, z)), Is.LessThan(1e-12));
					Assert.That(math.distance(balls[0].Spin, balls[1].Spin), Is.LessThan(1e-9));
				}
				if (count == 3) Assert.That(balls[2].Velocity.x, Is.EqualTo(3.183495645e-6).Within(1e-9));
			} finally {
				solver.Dispose();
				contacts.Dispose();
				balls.Dispose();
			}
		}

		[TestCase(false)]
		[TestCase(true)]
		public void OverlappingPlacementSeparatesWithoutLaunching(bool held)
		{
			using var rig = new Rig(gravity: 0, floor: false);
			rig.Put(new float3(0, 0, 25));
			rig.Put(new float3(0, 0, 25), id: 2);
			var b = rig.Ball(2);
			b.IsFrozen = held;
			rig.Context.BallStates.Ref[2] = b;
			rig.Put(new float3(200, 0, 25), new float3(0, 10, 0), 3);
			rig.Run(2);
			Assert.That(math.distance(rig.Ball().Position, rig.Ball(2).Position), Is.EqualTo(50).Within(0.001));
			Assert.That(rig.Ball(2).Position.x, Is.EqualTo(held ? 0 : -25).Within(0.001));
			Assert.That(rig.Ball().Velocity, Is.EqualTo(float3.zero));
			Assert.That(rig.Ball(2).Velocity, Is.EqualTo(float3.zero));
			Assert.That(rig.Ball(3).Position.y, Is.EqualTo(2).Within(0.001));
		}

		[Test]
		public void OverlapCleanupIsNotAVirtualKickerEntry()
		{
			using var rig = new Rig(floor: false, gravity: 0, kicker: true, kickerX: 45);
			rig.Put(new float3(0, 0, 25));
			rig.Put(new float3(0, 0, 25), id: 2);
			var held = rig.Ball(2);
			held.IsFrozen = true;
			rig.Context.BallStates.Ref[2] = held;
			rig.Run(2);
			Assert.That(rig.Ball().Position.x, Is.EqualTo(50).Within(0.001));
			Assert.That(rig.Ball().IsFrozen, Is.False);
			Assert.That(rig.Context.KickerStates.Ref[10].Collision.HasBall, Is.False);
			Assert.That(rig.Context.EventQueue.Ref.TryDequeue(out _), Is.False);
		}

		[Test]
		public void CoincidentPlacementCannotPushThroughAnUnseenWall()
		{
			using var rig = new Rig(floor: false, gravity: 0, sideWall: true);
			rig.Put(new float3(0, 0, 25));
			rig.Put(new float3(0, 0, 25), id: 2);
			var b = rig.Ball(2);
			b.IsFrozen = true;
			rig.Context.BallStates.Ref[2] = b;
			rig.Run(2);
			Assert.That(rig.Ball().Position.x, Is.LessThanOrEqualTo(5.001f));
			Assert.That(math.distance(rig.Ball().Position, b.Position), Is.GreaterThanOrEqualTo(49.999f));
			Assert.That(rig.Ball().Velocity, Is.EqualTo(float3.zero));
		}

		[Test]
		public void TeleportPastTheBatLayerCannotStallAnotherBall()
		{
			using var rig = new Rig(gravity: 0, floor: false, bat: 1);
			rig.Put(new float3(45, 0, 25));
			rig.Put(new float3(200, 0, 25), new float3(0, 10, 0), 2);
			rig.Run(1);
			// Preserve the previous patch, then place the ball more than
			// 3.2 mm into the pivot rubber. No time step can fix that depth.
			rig.Put(new float3(30, 0, 25), new float3(-1, 0, 0));
			// The player runs the fallback on a dedicated thread, where Allocator.Temp is unavailable.
			Task.Factory.StartNew(() => rig.Advance(3), TaskCreationOptions.LongRunning).GetAwaiter().GetResult();
			Assert.That(rig.Context.PhysicsCycle.UnifiedFailures, Is.EqualTo(1));
			Assert.That(rig.Ball().Position.x, Is.EqualTo(45).Within(0.001));
			Assert.That(rig.Ball().Velocity.x, Is.Zero.Within(0.001));
			Assert.That(rig.Ball(2).Position.y, Is.EqualTo(4).Within(0.001));
		}

		[Test]
		public void RecoveryDoesNotSweepSensorsAlongThePushOut()
		{
			using var rig = new Rig(gravity: 0, floor: false, bat: 1, sensors: 8);
			rig.Put(new float3(45, 0, 25));
			rig.Run(1);
			rig.Put(new float3(30, 0, 25), new float3(-1, 0, 0));
			rig.Advance(3);
			Assert.That(rig.Context.PhysicsCycle.UnifiedFailures, Is.EqualTo(1));
			while (rig.Context.EventQueue.Ref.TryDequeue(out var e))
				Assert.That(e.ItemId, Is.Not.EqualTo(50), "A push-out should skip the switch at x=35");
		}

		[TestCase(false)]
		[TestCase(true)]
		public void RecoveryStopsOnlyAtTheNearestWall(bool angledWall)
		{
			using var rig = new Rig(gravity: 0, floor: false, bat: 1, sideWall: true, wallX: 60, angledWall: angledWall);
			rig.Context.DisabledCollisionItems.Ref.Add(46);
			rig.Context.DisabledCollisionItems.Ref.Add(45);
			rig.Put(new float3(45, 0, 25));
			rig.Run(1);
			rig.Context.DisabledCollisionItems.Ref.Remove(45);
			rig.Context.DisabledCollisionItems.Ref.Remove(46);
			rig.Put(new float3(30, 0, 25), new float3(-1, 1, 0));
			rig.Advance(1);
			Assert.That(rig.Context.PhysicsCycle.UnifiedFailures, Is.Positive);
			Assert.That(rig.Ball().Position.x, Is.EqualTo(35).Within(0.001));
			Assert.That(rig.Ball().Velocity.y, Is.EqualTo(1).Within(0.001));
		}

		[Test]
		public void RecoveryVelocitySatisfiesBothCornerWalls()
		{
			using var walls = new NativeList<double4>(2, Allocator.Temp);
			var y = math.sqrt(0.75);
			walls.Add(new double4(-0.5, -y, 0, 0));
			walls.Add(new double4(-0.5, y, 0, 0));
			var v = PhysicsCycle.ResolveWallVelocity(new double3(1, 0, 2), in walls);
			for (var i = 0; i < walls.Length; i++)
				Assert.That(math.dot(v, walls[i].xyz), Is.GreaterThanOrEqualTo(-1e-9));
			Assert.That(v.z, Is.EqualTo(2));
		}

		[Test]
		public void RecoveryDoesNotScoreAcrossATargetGap()
		{
			using var rig = new Rig(gravity: 0, floor: false, bat: 1, target: true);
			rig.Put(new float3(45, 0, 25));
			rig.Run(1);
			rig.Put(new float3(25.0005f, 0, 25), new float3(-10, 0, 0));
			rig.Advance(1);
			Assert.That(rig.Context.PhysicsCycle.UnifiedFailures, Is.Positive);
			while (rig.Context.EventQueue.Ref.TryDequeue(out var e))
				Assert.That(e.ItemId, Is.Not.EqualTo(4));
		}

		[Test]
		public void RecoveryKeepsTouchingPairApartAtWall()
		{
			using var rig = new Rig(gravity: 0, floor: false, bat: 1, sideWall: true, wallX: 110);
			rig.Put(new float3(45, 0, 25));
			rig.Run(1);
			rig.Put(new float3(30, 0, 25));
			rig.Put(new float3(80, 0, 25), id: 2);
			rig.Advance(1);
			Assert.That(rig.Context.PhysicsCycle.UnifiedFailures, Is.Positive);
			Assert.That(rig.Ball(2).Position.x, Is.LessThanOrEqualTo(85.01));
			Assert.That(rig.Ball(2).Position.x - rig.Ball().Position.x, Is.GreaterThan(49.95));
		}

		[Test]
		public void RecoveryInsideVirtualKickerRequiresAnActualEntry()
		{
			using var rig = new Rig(gravity: 0, floor: false, bat: 1, kicker: true, kickerX: 45);
			rig.Context.DisabledCollisionItems.Ref.Add(10);
			rig.Put(new float3(45, 0, 25));
			rig.Run(1);
			rig.Context.DisabledCollisionItems.Ref.Remove(10);
			rig.Put(new float3(30, 0, 25));
			rig.Advance(2);
			Assert.That(rig.Context.PhysicsCycle.UnifiedFailures, Is.Positive);
			Assert.That(rig.Ball().IsFrozen, Is.False);
			Assert.That(rig.Context.KickerStates.Ref[10].Collision.HasBall, Is.False);
			rig.Put(new float3(56, 0, 25), new float3(-20, 0, 0));
			rig.Advance(1);
			Assert.That(rig.Ball().IsFrozen, Is.True);
		}

		[Test]
		public void RecoveryCannotPushABallThroughAFrozenNeighbour()
		{
			using var rig = new Rig(gravity: 0, floor: false, bat: 1);
			rig.Put(new float3(45, 0, 25));
			rig.Run(1);
			rig.Put(new float3(30, 0, 25));
			rig.Put(new float3(90, 0, 25), id: 2);
			var held = rig.Ball(2);
			held.IsFrozen = true;
			rig.Context.BallStates.Ref[2] = held;
			rig.Advance(1);
			Assert.That(rig.Context.PhysicsCycle.UnifiedFailures, Is.Positive);
			Assert.That(rig.Ball(2).Position, Is.EqualTo(held.Position));
			// The bat still compresses the pair after the push-out. Compare
			// against one full step starting at first touch.
			using var direct = new Rig(gravity: 0, floor: false, bat: 1);
			direct.Put(new float3(45, 0, 25));
			direct.Run(1);
			direct.Put(new float3(40, 0, 25));
			direct.Context.BallStates.Ref[2] = held;
			direct.Run(1);
			Assert.That(rig.Ball().Position.x, Is.EqualTo(direct.Ball().Position.x).Within(0.001));
			Assert.That(rig.Ball().Velocity.x, Is.EqualTo(direct.Ball().Velocity.x).Within(0.01));
		}

		[TestCase(95.2f)]
		[TestCase(90f)]
		public void RecoveryTransfersMomentumToANewBallContact(float x)
		{
			using var rig = new Rig(gravity: 0, floor: false, bat: 1);
			rig.Put(new float3(45, 0, 25));
			rig.Run(1);
			rig.Put(new float3(30, 0, 25), new float3(40, 0, 0));
			rig.Put(new float3(x, 0, 25), new float3(-5, 0, 0), 2);
			rig.Advance(1);
			Assert.That(rig.Context.PhysicsCycle.UnifiedFailures, Is.Positive);
			Assert.That(rig.Ball(2).Velocity.x, Is.Positive);
			Assert.That(rig.Ball(2).Position.x - rig.Ball().Position.x, Is.GreaterThan(49.95f));
		}

		[TestCase(true)]
		[TestCase(false)]
		public void RecoverySplitsMotionAtNewSolidImpact(bool target)
		{
			using var rig = new Rig(gravity: 0, floor: false, bat: 1, sideWall: !target, wallX: 70.2f, target: target, targetX: 70.2f);
			rig.Put(new float3(45, 0, 25));
			rig.Run(1);
			// The push-out ends at 45. The next 0.2 units of free travel
			// must give the same wall impact as starting there directly.
			rig.Put(new float3(30, 0, 25), new float3(40, 0, 0));
			rig.Advance(1);
			Assert.That(rig.Context.PhysicsCycle.UnifiedFailures, Is.Positive);
			using var direct = new Rig(gravity: 0, floor: false, bat: 1, sideWall: !target, wallX: 70.2f, target: target, targetX: 70.2f);
			direct.Put(new float3(45, 0, 25), new float3(40, 0, 0));
			direct.Run(1);
			Assert.That(rig.Ball().Position.x, Is.EqualTo(direct.Ball().Position.x).Within(0.001));
			Assert.That(rig.Ball().Velocity.x, Is.EqualTo(direct.Ball().Velocity.x).Within(0.01));
		}

		[Test]
		public void RecoverySplitsMotionAtNewHingeImpact()
		{
			using var rig = new Rig(gravity: 0, floor: false, bat: 1, recoveryHinge: true);
			rig.Put(new float3(45, 0, 25));
			rig.Run(1);
			// Projection puts the centre at 45. Hit the hinge at 47.5,
			// then rebound for the remaining 1.5 units of incoming travel.
			rig.Put(new float3(30, 0, 25), new float3(40, 0, 0));
			rig.Put(new float3(200, 0, 25), new float3(0, 10, 0), 2);
			rig.Advance(1);
			Assert.That(rig.Context.PhysicsCycle.UnifiedFailures, Is.EqualTo(1));
			Assert.That(rig.Ball().Velocity.x, Is.EqualTo(-20).Within(0.01));
			Assert.That(rig.Ball().Position.x, Is.EqualTo(46.75f).Within(0.02));
			Assert.That(rig.Ball(2).Position.y, Is.EqualTo(1).Within(0.001));
		}

		[Test]
		public void RecoveryPreservesIndependentTargetHit()
		{
			using var rig = new Rig(gravity: 0, floor: false, bat: 1, drop: true);
			rig.Put(new float3(45, 0, 25));
			rig.Run(1);
			// The jammed ball and the target hit have no common drive.
			rig.Put(new float3(30, 0, 25), new float3(-1, 0, 0));
			rig.Put(new float3(25, 60, 25), new float3(-20, 0, 0), 2);
			rig.Advance(4);
			Assert.That(rig.Context.PhysicsCycle.UnifiedFailures, Is.EqualTo(1));
			Assert.That(rig.Ball(2).Velocity.x, Is.Positive);
			Assert.That(rig.Context.DropTargetStates.Ref[4].Animation.ZOffset, Is.Negative);
		}

		[Test]
		public void RecoveryUsesMovingBatVelocity()
		{
			using var rig = new Rig(gravity: 0, floor: false, bat: 1);
			rig.Put(new float3(39.73f, -90, 25));
			rig.Run(1);
			rig.Put(new float3(25, -90, 25));
			var bat = rig.Context.FlipperStates.Ref[3];
			bat.Movement.AngleSpeed = 0.1f;
			rig.Context.FlipperStates.Ref[3] = bat;
			rig.Advance(1);
			Assert.That(rig.Context.PhysicsCycle.UnifiedFailures, Is.Positive);
			Assert.That(rig.Ball().Velocity.x, Is.GreaterThan(7));
		}

		[Test]
		public void PlacementRechecksSupportBeyondInitialContactRange()
		{
			using var rig = new Rig(gravity: 0);
			rig.Put(new float3(0, 0, 25.01f));
			rig.Put(new float3(0, 0, 73), id: 2);
			rig.Advance(1);
			Assert.That(rig.Ball().Position.z, Is.GreaterThanOrEqualTo(24.999f));
			Assert.That(rig.Ball(2).Position.z - rig.Ball().Position.z, Is.EqualTo(50).Within(0.001));
			Assert.That(rig.Ball().Velocity.z, Is.Zero.Within(0.001));
		}

		[Test]
		public void FailedTrialDoesNotChangeTheSharedDriveOrAcceptedPatch()
		{
			var balls = new NativeList<UnifiedBall>(2, Allocator.Temp);
			var contacts = new NativeList<UnifiedContact>(2, Allocator.Temp);
			var solver = new UnifiedNewton(Allocator.Temp);
			try {
				const double r = 25 * UnifiedContactLaw.Length;
				var axis = new double3(1, 0, 0);
				solver.Drives.Add(new UnifiedDrive { Owner = 0, Mass = 0.13, Reach = 1 });
				for (var i = 0; i < 2; i++) {
					balls.Add(new UnifiedBall {
						Radius = r, InvMass = 12.5, InvInertia = 2.5 * 12.5 / (r * r), StartVelocity = -(1 + i) * axis
					});
					contacts.Add(new UnifiedContact {
						A = i, B = -1, Rod = true, Drive = 0, Axis = axis, Normal = axis,
						Law = UnifiedContactLaw.Create(ItemType.Plunger, r)
					});
				}
				Assert.That(solver.Solve(ref balls, ref contacts, 0.1), Is.False);
				Assert.That(solver.Drives[0].End, Is.Zero);
				Assert.That(contacts[0].Initial.Stiffness, Is.Zero);
				Assert.That(solver.Solve(ref balls, ref contacts, 0.0001), Is.True);
				Assert.That(solver.LargestSystem, Is.EqualTo(13));
				var rod = solver.Drives[0];
				Assert.That(rod.End, Is.LessThan(0));
				var momentum = 0.08 * (balls[0].Velocity.x + balls[1].Velocity.x) + rod.Mass * rod.End;
				Assert.That(momentum, Is.EqualTo(-0.24).Within(1e-13));
			} finally {
				solver.Dispose();
				contacts.Dispose();
				balls.Dispose();
			}
		}

		[Test]
		public void UnifiedFlipperBoundsCoverTravelPastTheCoilStop()
		{
			var info = new ColliderInfo { ItemId = 1, ItemType = ItemType.Flipper };
			var flipper = new FlipperCollider(50, 130, 21, 13, 127, 78, info, unified: true);
			var topAtOvertravel = -math.cos(math.radians(69f)) * 130 - 13;
			Assert.That(flipper.Bounds.Aabb.Top, Is.LessThanOrEqualTo(topAtOvertravel));
		}

		[Test]
		public void UnifiedSolidFrictionIsOptInAndSurvivesPackaging()
		{
			var go = new GameObject("Ramp");
			go.SetActive(false);
			var wire = new GameObject("Wire");
			try {
				var primitive = go.AddComponent<PrimitiveColliderComponent>();
				var rail = wire.AddComponent<WireRailComponent>();
				var material = new PhysicsMaterialData { Friction = 0.8f };
				primitive.UnifiedFriction.Apply(ref material);
				Assert.That(material.UseUnifiedFriction, Is.False);
				Assert.That(material.Friction, Is.EqualTo(0.8f));
				var settings = new UnifiedFrictionOverride { Enabled = true, Coefficient = 0.045f };
				primitive.UnifiedFriction = settings;
				rail.UnifiedFriction = settings;
				var bytes = primitive.Pack();
				var railBytes = rail.Pack();
				primitive.UnifiedFriction = rail.UnifiedFriction = default;
				primitive.Unpack(bytes);
				rail.Unpack(railBytes);
				Assert.That(primitive.UnifiedFriction, Is.EqualTo(settings));
				Assert.That(rail.UnifiedFriction, Is.EqualTo(settings));
				rail.UnifiedFriction.Apply(ref material);
				Assert.That(material.UseUnifiedFriction, Is.True);
				var r = 25 * UnifiedContactLaw.Length;
				foreach (var type in new[] { ItemType.Primitive, ItemType.MetalWireGuide }) {
					Assert.That(UnifiedContactLaw.Create(type, r, material.Friction).Friction, Is.EqualTo(0.3));
					Assert.That(UnifiedContactLaw.Create(type, r, material.Friction, useSolidFriction: true).Friction,
						Is.EqualTo((double)settings.Coefficient));
				}
			} finally {
				Object.DestroyImmediate(wire);
				Object.DestroyImmediate(go);
			}
		}

		[Test]
		public void UnifiedFlipperSkipsLegacyCatchAndCorrectionSetup()
		{
			using var rig = new Rig();
			var go = new GameObject("Flipper");
			go.transform.SetParent(rig.Engine.transform, false);
			var flipper = go.AddComponent<FlipperComponent>();
			var collider = go.AddComponent<FlipperColliderComponent>();
			collider.useFlipperLiveCatch = collider.useFlipperTricksPhysics = true;
			Assert.That(flipper.CreateState().Tricks.UseFlipperLiveCatch, Is.True);
			rig.Engine.UseUnifiedPhysics = true;
			collider.FlipperCorrection = ScriptableObject.CreateInstance<FlipperCorrectionAsset>();
			try {
				var state = flipper.CreateState();
				Assert.That(state.Tricks.UseFlipperLiveCatch, Is.False);
				Assert.That(state.Tricks.UseFlipperTricksPhysics, Is.False);
				Assert.That(collider.TriggerItemId, Is.Zero);
			} finally {
				Object.DestroyImmediate(collider.FlipperCorrection);
			}
		}

		[Test]
		public void PlayfieldCrossSlopePreservesGravityAndSurvivesPackaging()
		{
			using var rig = new Rig(slope: 6.5f);
			var field = rig.Engine.GetComponent<PlayfieldComponent>();
			var level = field.PlayfieldGravity(1.8f);
			Assert.That(level.x, Is.Zero);
			field.CrossSlope = 0.5f;
			var bytes = field.Pack();
			field.CrossSlope = 0;
			field.Unpack(bytes);
			var tilted = field.PlayfieldGravity(1.8f);
			Assert.That(tilted.x, Is.GreaterThan(0));
			Assert.That(tilted.y, Is.EqualTo(level.y));
			Assert.That(math.length(tilted), Is.EqualTo(math.length(level)).Within(1e-6f));
		}

		[Test]
		public void TableMustOptInAndThePackageKeepsTheChoice()
		{
			using var rig = new Rig();
			var engine = rig.Engine;
			Assert.That(engine.UseUnifiedPhysics, Is.False);
			Assert.That(engine.UnifiedDrives, Is.EqualTo(UnifiedDriveSettings.Default));
			var settings = new UnifiedDriveSettings {
				FlipperVoltage = 42, FlipperCoilOffset = 0.6, FlipperReturnMs = 48,
				FlipperRestStiffness = 55, FlipperRestDamping = 0.75f,
				FlipperLinkPlay = 4, FlipperLinkStiffness = 450, FlipperLinkDamping = 0.45,
				FlipperRubberModulus = 8, FlipperRubberDamping = 0.12, LauncherEnergy = 1.75f, SlingVoltage = 44
			};
			foreach (var enabled in new[] { true, false }) {
				engine.UseUnifiedPhysics = enabled;
				engine.UnifiedDrives = settings;
				var bytes = engine.Pack();
				engine.UseUnifiedPhysics = !enabled;
				engine.UnifiedDrives = default;
				engine.Unpack(bytes);
				Assert.That(engine.UseUnifiedPhysics, Is.EqualTo(enabled));
				Assert.That(engine.UnifiedDrives, Is.EqualTo(settings));
			}
		}

		[Test]
		public void TableDriveSettingsControlBothFlipperStrokes()
		{
			static float2 Stroke(float voltage, float returnMs, double offset = 0.2)
			{
				using var rig = new Rig(bat: 1);
				var settings = UnifiedDriveSettings.Default;
				settings.FlipperVoltage = voltage;
				settings.FlipperCoilOffset = offset;
				settings.FlipperReturnMs = returnMs;
				rig.Context.PhysicsCycle.SetUnifiedDrives(settings);
				Power(rig, true);
				rig.Run(10);
				var rising = rig.Context.FlipperStates.Ref[3].Movement.Angle;
				rig.Run(190);
				Power(rig, false);
				rig.Run(30);
				return new float2(rising, rig.Context.FlipperStates.Ref[3].Movement.Angle);
			}
			var nominal = Stroke(28, 60);
			Assert.That(Stroke(40, 60).x, Is.GreaterThan(nominal.x));
			Assert.That(Stroke(28, 60, 0.6).x, Is.GreaterThan(nominal.x));
			Assert.That(Stroke(28, 45).y, Is.LessThan(nominal.y));
			Assert.That(Stroke(28, 120).y, Is.GreaterThan(Stroke(28, 100).y));
		}

		[TestCase(1)]
		[TestCase(-1)]
		public void EngagedLinkLimitsOvertravelOnBothFlippers(int side)
		{
			float Overtravel(bool tight)
			{
				using var rig = new Rig(bat: side);
				var settings = UnifiedDriveSettings.Default;
				settings.FlipperVoltage = 39.5f;
				settings.FlipperCoilOffset = 0.5;
				if (tight) {
					settings.FlipperLinkPlay = 4;
					settings.FlipperLinkStiffness = 450;
					settings.FlipperLinkDamping = 0.45;
				}
				rig.Context.PhysicsCycle.SetUnifiedDrives(settings);
				Power(rig, true);
				var peak = 0f;
				for (var i = 0; i < 80; i++) {
					rig.Run(1);
					peak = math.max(peak, side * rig.Context.FlipperStates.Ref[3].Movement.Angle);
				}
				return math.degrees(peak) - 41.5f;
			}

			var tight = Overtravel(true);
			Assert.That(tight, Is.InRange(3f, 7f));
			Assert.That(Overtravel(false), Is.GreaterThan(tight + 3f));
		}

		[Test]
		public void FlipperRubberChangesCompressionAndNormalLoss()
		{
			float Bounce(double modulus, double damping)
			{
				using var rig = new Rig(gravity: 0, floor: false, bat: 1);
				var settings = UnifiedDriveSettings.Default;
				settings.FlipperRubberModulus = modulus;
				settings.FlipperRubberDamping = damping;
				rig.Context.PhysicsCycle.SetUnifiedDrives(settings);
				rig.Put(new float3(57, -15, 25), new float3(-14, 0, 0));
				rig.Run(36);
				return rig.Ball().Velocity.x;
			}

			var firm = Bounce(8, 0.12);
			Assert.That(firm, Is.GreaterThan(0));
			Assert.That(firm, Is.GreaterThan(Bounce(8, 0.5)));
			Assert.That(math.abs(firm - Bounce(2, 0.12)), Is.GreaterThan(0.05f));
		}

		[TestCase(1)]
		[TestCase(-1)]
		public void RestPadChangesThePassiveRebound(int side)
		{
			float Bounce(float stiffness, float damping, float station = 45)
			{
				using var rig = new Rig(gravity: 0, floor: false, bat: side);
				var settings = UnifiedDriveSettings.Default;
				settings.FlipperRestStiffness = stiffness;
				settings.FlipperRestDamping = damping;
				rig.Context.PhysicsCycle.SetUnifiedDrives(settings);
				rig.Put(new float3(side * 57, -station, 25), new float3(-side * 14, 0, 0));
				// Allow the tip to recoil and the ball to separate from the rubber.
				rig.Run(36);
				return side * rig.Ball().Velocity.x;
			}

			var original = Bounce(15, 0.45f);
			var firm = Bounce(55, 0.75f);
			Assert.That(firm, Is.GreaterThan(original + 1));
			Assert.That(firm, Is.LessThan(14));
			Assert.That(Bounce(55, 0.25f, 105), Is.GreaterThan(Bounce(55, 0.75f, 105)));
		}

		[Test]
		public void TableSlingSupplyChangesTheImpulse()
		{
			static float ExitSpeed(float voltage)
			{
				using var rig = new Rig(sling: true);
				var settings = UnifiedDriveSettings.Default;
				settings.SlingVoltage = voltage;
				rig.Context.PhysicsCycle.SetUnifiedDrives(settings);
				rig.Put(new float3(26, 0, 25), new float3(-7, 0, 0));
				rig.Run(50);
				return rig.Ball().Velocity.x;
			}
			Assert.That(ExitSpeed(42), Is.GreaterThan(ExitSpeed(28)));
		}

		[Test]
		public void TableLauncherEnergyChangesTheAutomaticCarriageSpeed()
		{
			static float Speed(float energy)
			{
				using var rig = new Rig(rod: true);
				var settings = UnifiedDriveSettings.Default;
				settings.LauncherEnergy = energy;
				rig.Context.PhysicsCycle.SetUnifiedDrives(settings);
				var rod = rig.Context.PlungerStates.Ref[5];
				rod.Static.IsAutoPlunger = true;
				rod.Static.RestPosition = 0.5f;
				PlungerCommands.Fire(1, ref rod.Velocity, ref rod.Movement, in rod.Static);
				rig.Context.PlungerStates.Ref[5] = rod;
				rig.Run(3);
				return -rig.Context.PlungerStates.Ref[5].Movement.Speed;
			}
			Assert.That(Speed(2), Is.GreaterThan(1.9f * Speed(1)));
		}

		[TestCase(false, false, 1.8f)]
		[TestCase(false, true, 1.8f)]
		[TestCase(false, false, 0f)]
		[TestCase(true, false, 1.8f)]
		public void PlungerDriveMatchesConvergedStep(bool auto, bool sliding, float gravityZ)
		{
			var gravity = new float3(0, 0.2f, -gravityZ);
			var baseRod = new PlungerState {
				Static = new PlungerStaticState { FrameEnd = -120, FrameLen = 120, RestPosition = 0.2f, IsAutoPlunger = auto },
				Movement = new PlungerMovementState {
					Position = auto ? -96f : -40f,
					Speed = -2.5f,
					AutoPowered = auto,
					Bore = sliding ? new UnifiedPin { Stiffness = 1e6, Stretch = 1e-4, Sliding = true } : default
				}
			};
			var driven = baseRod;
			UnifiedPlunger.Drive(ref driven, gravity, 0.0002, 1.5);

			var step = new UnifiedPlunger.Step(in baseRod, gravity, 1.5);
			var start = baseRod.Movement.Speed * UnifiedContactLaw.Speed;
			var next = start;
			for (var i = 0; i < 8; i++) {
				var impulse = step.Evaluate(next, 0.0002, default, out var tangent);
				var residual = step.Mass * (start - next) + impulse;
				if (math.abs(residual) < 1e-12) break;
				next += residual / (step.Mass + tangent);
			}
			Assert.That(driven.Movement.Speed, Is.EqualTo((float)(next / UnifiedContactLaw.Speed)).Within(1e-5f));
			Assert.That(driven.Movement.Bore.Sliding, Is.EqualTo(step.Accepted.Sliding));
			Assert.That(driven.Movement.Bore.Stretch, Is.EqualTo(step.Accepted.Stretch).Within(1e-12));
		}

		[Test]
		public void SlingFreeSpanMatchesSteppedFree()
		{
			var a = default(UnifiedSling);
			a.Configure(0.14, 0.07, 0.003, new double2(0.01), 47.5);
			a.Switch(0.002, false);
			var b = a;
			// Drive through fire, stop hold (fast path), pulse end mid-span, return, and rest decay.
			for (var step = 0; step < 180; step++) {
				a.FreeSpan(0.001, 5);
				for (var k = 0; k < 5; k++) b.Free(0.0002);
				Assert.That(a.Angle, Is.EqualTo(b.Angle).Within(1e-6));
				Assert.That(a.Rate, Is.EqualTo(b.Rate).Within(1e-3));
				Assert.That(a.Current, Is.EqualTo(b.Current).Within(1e-4));
			}
		}

		private static void Power(Rig rig, bool on)
		{
			var bat = rig.Context.FlipperStates.Ref[3];
			bat.Solenoid.Value = on;
			bat.Movement.EnableRotateEvent = (sbyte)(on ? 1 : -1);
			rig.Context.FlipperStates.Ref[3] = bat;
		}

		[TestCase(1)]
		[TestCase(-1)]
		public void FlipperDrivesHoldsAndReturns(int side)
		{
			using var rig = new Rig(bat: side);
			Power(rig, true);
			rig.Run(10);
			var partial = rig.Context.FlipperStates.Ref[3].Movement;
			TestContext.WriteLine($"angle after 10 ms={math.degrees(partial.Angle)}");
			Assert.That(side * partial.Angle, Is.InRange(0.001f, 0.7f));
			rig.Run(190);
			var held = rig.Context.FlipperStates.Ref[3].Movement;
			TestContext.WriteLine($"held={math.degrees(held.Angle)}");
			Assert.That(side * math.degrees(held.Angle), Is.EqualTo(41.5).Within(1));
			Assert.That(held.EnableRotateEvent, Is.Zero);
			Power(rig, false);
			rig.Run(80);
			var rest = rig.Context.FlipperStates.Ref[3].Movement;
			// The compressible return pad rebounds before settling under preload.
			Assert.That(side * rest.Angle, Is.EqualTo(0.065983427).Within(0.005));
			Assert.That(rest.EnableRotateEvent, Is.Zero);
			rig.Run(450);
			rest = rig.Context.FlipperStates.Ref[3].Movement;
			Assert.That(math.abs(rest.Angle), Is.LessThan(0.002));
			Assert.That(math.abs(rest.AngleSpeed), Is.LessThan(0.0001));
		}

		[Test]
		public void FlipperSettledFastPathsWakeAndRespectLowVoltage()
		{
			// Settle at EOS, then settle on rest pad, then re-energize and hit with ball.
			using (var rig = new Rig(bat: 1)) {
				Power(rig, true);
				rig.Run(350);
				var held = rig.Context.FlipperStates.Ref[3].Movement;
				Assert.That(math.degrees(held.Angle), Is.EqualTo(41.5).Within(0.5));
				Assert.That(math.abs(held.AngleSpeed), Is.LessThan(1e-3));

				Power(rig, false);
				rig.Run(500);
				var settled = rig.Context.FlipperStates.Ref[3].Movement;
				Assert.That(settled.Angle, Is.LessThan(0f));
				Assert.That(math.abs(settled.AngleSpeed), Is.LessThan(1e-4));

				// Re-energizing from settled rest pad must wake up and launch.
				Power(rig, true);
				rig.Run(25);
				Assert.That(rig.Context.FlipperStates.Ref[3].Movement.Angle, Is.GreaterThan(0.5f));

				// Drop back to settled rest, then strike the settled bat with a ball.
				Power(rig, false);
				rig.Run(500);
				rig.Put(new float3(42, -95, 25), new float3(-40, 0, 0));
				rig.Run(40);
				Assert.That(rig.Ball().Velocity.x, Is.GreaterThan(0f));
			}

			// Low voltage too weak to hold EOS must fall back instead of pinning.
			using (var rig = new Rig(bat: 1)) {
				var settings = UnifiedDriveSettings.Default;
				settings.FlipperVoltage = 5f;
				rig.Context.PhysicsCycle.SetUnifiedDrives(settings);
				Power(rig, true);
				rig.Run(300);
				Assert.That(math.degrees(rig.Context.FlipperStates.Ref[3].Movement.Angle), Is.LessThan(35.0));
			}
		}

		[TestCase(1)]
		[TestCase(-1)]
		public void LinkageMatchesBatGroup(int side)
		{
			// BatGroup::Part in Group::Step with a 0.2 ms ceiling, 41.5°
			// stroke and a 200 ms pulse. Values are radians and rad/s.
			using var rig = new Rig(bat: side);
			Power(rig, true);
			void Sample(int ticks, double angle, double rate)
			{
				rig.Run(ticks);
				var m = rig.Context.FlipperStates.Ref[3].Movement;
				TestContext.WriteLine($"linkage {side * m.Angle} {side * m.AngleSpeed * 100}");
				Assert.That(side * m.Angle, Is.EqualTo(angle).Within(0.005));
				Assert.That(side * m.AngleSpeed * 100, Is.EqualTo(rate).Within(1.0));
			}
			Sample(10, 0.081734773, 18.936909284);
			Sample(10, 0.425323621, 54.928117010);
			Sample(5, 0.795245594, 80.076417958);
			Sample(5, 0.864685507, -53.033379788);
			Sample(10, 0.774778288, 22.116148216);
			Sample(160, 0.722222263, 0.000578754);
			Power(rig, false);
			Sample(20, 0.647930333, -8.106405911);
			Sample(40, 0.030284274, -22.029482022);
			Sample(20, 0.065983427, 3.966673701);
		}

		[TestCase(1)]
		[TestCase(-1)]
		public void PoweredBatLaunchesBall(int side)
		{
			using var rig = new Rig(bat: side);
			rig.Put(new float3(side * 42, -95, 25));
			Power(rig, true);
			rig.Run(50);
			var v = rig.Ball().Velocity;
			TestContext.WriteLine($"shot={v}");
			Assert.That(side * v.x, Is.InRange(5f, 130f));
			Assert.That(math.length(v), Is.LessThan(160));
		}

		[TestCase(0, 0, -0.082632964308, 0, 47.4872775107)]
		[TestCase(0.01, 0, -0.0520652574087, 5.54632711138, 24.6639008123)]
		[TestCase(0.015, 0.002, -0.0192006751208, 1.89737924336, 3.53781999679)]
		[TestCase(0.14, 0, 0, 0, 0)]
		public void IronMatchesReferenceEnergyAndGradient(double x, double h, double energy, double side, double down)
		{
			using var rig = new Rig();
			rig.AddMagnet();
			var pull = rig.Context.PhysicsCycle.Iron.Energy(x, h);
			Assert.That(pull.x, Is.EqualTo(energy).Within(1e-9));
			Assert.That(pull.y, Is.EqualTo(side).Within(1e-7));
			Assert.That(pull.z, Is.EqualTo(down).Within(1e-7));
		}

		[Test]
		public void ReversingSteelCoreCurrentStillAttracts()
		{
			using var rig = new Rig(floor: false, gravity: 0);
			rig.AddMagnet();
			var m = rig.Context.MagnetStates.Ref[11];
			m.Strength = -10;
			m.EffectiveCurrent = 1;
			rig.Context.MagnetStates.Ref[11] = m;
			rig.Put(new float3(20, 0, 35));
			rig.Run(1);
			Assert.That(rig.Ball().Velocity.x, Is.LessThan(0));
			Assert.That(rig.Ball().Velocity.z, Is.LessThan(0));
		}

		[Test]
		public void SteadyFieldPaysForFreeFlightWithPotentialEnergy()
		{
			using var rig = new Rig(floor: false, gravity: 0);
			rig.AddMagnet();
			var m = rig.Context.MagnetStates.Ref[11];
			m.EffectiveCurrent = 1;
			rig.Context.MagnetStates.Ref[11] = m;
			rig.Put(new float3(20, 0, 35), new float3(-12, 0, -4));
			var field = rig.Context.PhysicsCycle.Iron;
			double Total(BallState ball)
			{
				const double unit = UnifiedContactLaw.Length;
				var r = ball.Radius * unit;
				var mass = 7800 * (4 * math.PI / 3) * r * r * r * ball.Mass;
				var e = field.Energy(math.length(ball.Position.xy) * unit, ball.Position.z * unit - r);
				return e.x + 0.5 * mass * math.lengthsq((double3)ball.Velocity * UnifiedContactLaw.Speed);
			}
			var before = Total(rig.Ball());
			rig.Run(8);
			var after = Total(rig.Ball());
			TestContext.WriteLine($"magnetic energy change={after - before:E6}");
			// GroupStep::Group + MagnetCore::Model, 0.2 ms steps.
			Assert.That(math.distance(rig.Ball().Position, new float3(9.73400856f, 0, 29.3687309f)), Is.LessThan(0.001f));
			Assert.That(math.distance(rig.Ball().Velocity, new float3(-13.7790944f, 0, -11.5622241f)), Is.LessThan(0.001f));
			Assert.That(after, Is.EqualTo(before).Within(2e-7));
		}

		[TestCase(0, 0, 0, 0, 79.0225950757, -136.967674673)]
		[TestCase(0, 0.0154, 0, -1.65794096278, 75.0301078852, -33.2577340631)]
		[TestCase(0.00045, -0.032, -0.00294280196197, 0.627215913501, -6.5395599155, 73.0590200012)]
		[TestCase(0.033, 0.0154, -0.346631424831, 0.0876145953284, 70.3234038039, 9.79857751727)]
		public void AirCoreMatchesRotatedForceAndJacobian(double r, double z, double fr, double fz, double dr, double dz)
		{
			using var rig = new Rig();
			rig.AddMagnet(MagnetForceProfile.AirCore);
			var iron = rig.Context.PhysicsCycle.Iron;
			var coil = new UnifiedAir { Current = UnifiedAir.Amps, Axis = new double3(1, 0, 0) };
			var force = coil.Pull(in iron.AirGrid, new double3(z, r, 0), 0.01349375, true, out var slope, out _);
			Assert.That(force.x, Is.EqualTo(fz).Within(1e-9));
			Assert.That(force.y, Is.EqualTo(fr).Within(1e-9));
			Assert.That(slope.c0.x, Is.EqualTo(dz).Within(1e-7));
			Assert.That(slope.c1.y, Is.EqualTo(dr).Within(1e-7));
		}

		[Test]
		public void MissingOrTruncatedFieldIsRejectedBeforeCopy()
		{
			Assert.Throws<InvalidOperationException>(() => UnifiedIron.LoadGrid<float>("UnifiedMissing", 1));
			Assert.Throws<InvalidOperationException>(() => UnifiedIron.LoadGrid<float>("UnifiedPairs", 1));
		}

		[TestCase(false, false)]
		[TestCase(true, true)]
		[TestCase(true, false)]
		public void AirCoreRequiresAStaticUnifiedMagnet(bool unified, bool moving)
		{
			var root = new GameObject("Magnet profile");
			root.SetActive(false);
			try {
				root.AddComponent<PhysicsEngine>().UseUnifiedPhysics = unified;
				var magnet = root.AddComponent<MagnetComponent>();
				magnet.IsKinematic = moving;
				magnet.ForceProfile = MagnetForceProfile.AirCoreWithStop;
				var state = magnet.CreateState();
				Assert.That(state.Profile, Is.EqualTo(unified && !moving ? MagnetForceProfile.AirCoreWithStop : MagnetForceProfile.Physical));
			} finally {
				Object.DestroyImmediate(root);
			}
		}

		[TestCase(MagnetForceProfile.AirCore, false)]
		[TestCase(MagnetForceProfile.AirCoreWithStop, true)]
		public void UnpoweredCoilKeepsItsBoreAndOptionalStop(MagnetForceProfile profile, bool stopped)
		{
			using var rig = new Rig(floor: false, gravity: 0);
			rig.AddMagnet(profile);
			var magnet = rig.Context.MagnetStates.Ref[11];
			magnet.IsEnabled = false;
			magnet.FireImpactEvents = true;
			rig.Context.MagnetStates.Ref[11] = magnet;
			rig.Put(new float3(0, 0, -80), new float3(0, 0, 20));
			rig.Run(100);
			Assert.That(rig.Ball().Velocity.z < 0, Is.EqualTo(stopped));
			var impacts = 0;
			while (rig.Context.EventQueue.Ref.TryDequeue(out var e)) {
				if (e.EventId == EventId.BallImpact && e.Impact.ItemId == 11) impacts++;
			}
			Assert.That(impacts, Is.EqualTo(stopped ? 1 : 0));
			Assert.That(rig.Context.PhysicsCycle.UnifiedFailures, Is.Zero);
		}

		[Test]
		public void IronPullsAcrossThePlayfieldWithoutFreezing()
		{
			using var rig = new Rig(floor: true, gravity: 1.8f);
			rig.AddMagnet();
			rig.Put(new float3(28, 0, 25));
			rig.Run(1);
			var m = rig.Context.MagnetStates.Ref[11];
			Assert.That(m.EffectiveCurrent, Is.EqualTo(1 - math.exp(-0.001 * 25.3116049383 / 0.191008833)).Within(1e-6));
			rig.Run(19);
			Assert.That(rig.Ball().Position.x, Is.LessThan(25));
			rig.Run(280);
			var ball = rig.Ball();
			TestContext.WriteLine($"iron={ball.Position} v={ball.Velocity}");
			Assert.That(ball.IsFrozen, Is.False);
			Assert.That(math.abs(ball.Position.x), Is.LessThan(28));
			Assert.That(ball.Position.z, Is.InRange(24f, 25.1f));
			m.IsEnabled = false;
			rig.Context.MagnetStates.Ref[11] = m;
			rig.Run(130);
			Assert.That(rig.Context.MagnetStates.Ref[11].EffectiveCurrent, Is.Zero);
		}

		[TestCase("level", 100, 30)]
		[TestCase("rolling", 100, 16)]
		[TestCase("held", 50, 16)]
		[TestCase("rest", 50, 12)]
		[TestCase("shot", 50, 8)]
		[TestCase("shared", 25, 12)]
		[TestCase("stop", 25, 12)]
		[TestCase("sling", 50, 6)]
		[TestCase("guidedSling", 50, 6)]
		[TestCase("corner", 60, 6)]
		[TestCase("wire", 80, 4)]
		[TestCase("cap", 80, 4)]
		[TestCase("zones", 100, 16)]
		[TestCase("drop", 25, 12)]
		[TestCase("blade", 40, 6)]
		[TestCase("cup", 100, 2)]
		[TestCase("seated", 100, 2)]
		[TestCase("iron", 100, 4)]
		[TestCase("ironPair", 20, 4)]
		[TestCase("idleDevices", 1, 60)]
		[TestCase("parked", 50, 10)]
		[TestCase("slingPair", 60, 6)]
		[TestCase("air", 50, 4)]
		[TestCase("airPair", 20, 4)]
		[TestCase("band", 25, 12)]
		[TestCase("curve", 25, 12)]
		[TestCase("pair", 1, 60)]
		[TestCase("dense", 1, 60)]
		[TestCase("mesh", 1, 60)]
		[TestCase("stack", 20, 8)]
		[TestCase("bumper", 65, 4)]
		public void MeasureUnifiedWorkloads(string scenario, int ticks, int repeats)
		{
			var idle = scenario == "idleDevices";
			var parked = scenario == "parked";
			var pair = scenario == "pair" || scenario == "dense" || scenario == "mesh" || idle;
			var bat = scenario == "held" || scenario == "shot";
			var curved = scenario == "curve";
			var shared = scenario == "shared" || scenario == "stop";
			var guidedSling = scenario == "guidedSling" || scenario == "corner" || scenario == "slingPair";
			var sling = scenario == "sling" || guidedSling;
			var band = scenario == "band" || shared || curved;
			var four = pair || scenario == "level" || scenario == "rolling";
			var rest = scenario == "rest";
			var bumper = scenario == "bumper";
			var wire = scenario == "wire" || scenario == "cap";
			using var rig = new Rig(bat: bat ? 1 : 0, guided: band || rest || guidedSling, sling: sling ? true : (bool?)null, bumper: bumper ? true : (bool?)null, floor: !band, curved: curved,
				gravity: band ? 0 : 1.8f, slope: rest ? -6.5f : four && scenario != "level" ? 6.5f : 0, points: scenario == "dense" ? 32 : 0, mesh: scenario == "mesh",
				wire: scenario == "cap" ? TriggerShape.TriggerButton : wire ? TriggerShape.TriggerWireA : 0,
				sensors: scenario == "zones" || parked || idle ? 32 : 0, drop: scenario == "drop", blade: scenario == "blade", cup: scenario == "cup" || scenario == "seated");
			if (idle) {
				for (var id = 10; id < 14; id++) rig.Context.BumperStates.Ref[id] = default;
				var table = Turntable();
				table.Position = new float2(600, 600);
				table.MotorOn = false;
				rig.Context.TurntableStates.Ref[9] = table;
			}
			if (parked) {
				for (var id = 2; id <= 4; id++) {
					rig.Put(new float3(50 * id + 0.5f, 0, 25), id: id);
					var held = rig.Ball(id);
					held.IsFrozen = true;
					rig.Context.BallStates.Ref[id] = held;
					rig.Context.InsideOfs.SetInsideOf(200 + id, id);
					rig.Context.Rolling.RegisterBall(id, 1);
				}
			}
			if (idle) TestContext.WriteLine("Drive bytes " + global::Unity.Collections.LowLevel.Unsafe.UnsafeUtility.SizeOf<UnifiedDrive>());
			if (scenario == "seated") {
				rig.Put(new float3(0, 0, 25));
				rig.Run(1500);
			}
			if (scenario == "stop") rig.AddStop();
			if (scenario == "iron" || scenario == "ironPair") rig.AddMagnet();
			if (scenario == "air" || scenario == "airPair") rig.AddMagnet(MagnetForceProfile.AirCore);
			if (rest) {
				rig.Put(new float3(0, 31, 25));
				rig.Run(500);
			}
			for (var id = 1; id <= (four ? 4 : scenario == "stack" ? 3 : scenario.EndsWith("Pair") ? 2 : 1); id++) rig.Context.Rolling.RegisterBall(id, 1);
			if (scenario == "held") {
				Power(rig, true);
				rig.Run(300);
			}
			var samples = new double[7];
			var clock = new Stopwatch();
			for (var pass = -1; pass < samples.Length; pass++) {
				clock.Reset();
				for (var repeat = 0; repeat < repeats; repeat++) {
					if (four) {
						for (var id = 1; id <= 4; id++) rig.Put(new float3(100 * id, 0, 25),
							new float3(0, scenario == "level" ? 0 : 5, 0), id);
						if (pair) {
							rig.Put(new float3(-25, 0, 25), new float3(25, 0, 0));
							rig.Put(new float3(25, 0, 25), new float3(-25, 0, 0), 2);
						}
					} else if (parked) {
						rig.Put(new float3(0.5f, 0, 25), new float3(0, 0.2f, 0));
					} else if (scenario == "slingPair") {
						rig.Put(new float3(-32, 32, 25), new float3(0, -12, 0));
						rig.Put(new float3(32, 32, 25), new float3(0, -12, 0), 2);
					} else if (scenario == "cup") {
						rig.Put(new float3(0, 0, 25));
					} else if (scenario == "blade") {
						rig.Put(new float3(25, 0, 25), new float3(-60, 0, 0));
					} else if (scenario == "drop") {
						var t = rig.Context.DropTargetStates.Ref[4];
						t.Animation = new DropTargetAnimationState { DropDistance = 100 };
						rig.Context.DropTargetStates.Ref[4] = t;
						rig.Put(new float3(29, 0, 25), new float3(-60, 0, 0));
					} else if (scenario == "air" || scenario == "airPair") {
						rig.Put(new float3(0, 0, 36));
						if (scenario == "airPair") rig.Put(new float3(0, 0, 89), id: 2);
					} else if (scenario == "ironPair") {
						rig.Put(new float3(-26, 0, 25));
						rig.Put(new float3(26, 0, 25), id: 2);
					} else if (scenario == "iron") {
						rig.Put(new float3(28, 0, 25));
					} else if (scenario == "zones") {
						rig.Put(new float3(-25, 0, 25), new float3(20, 0, 0));
					} else if (wire) {
						rig.Put(new float3(-60, 0, 25), new float3(20, 0, 0));
					} else if (shared) {
						SharedPair(rig, 2, 1);
					} else if (scenario == "corner") {
						rig.Put(new float3(21, 32, 25), new float3(0, -15, 0));
					} else if (guidedSling) {
						rig.Put(new float3(0, 32, 25), new float3(0, -10, 0));
					} else if (sling) {
						rig.Put(new float3(26, 0, 25), new float3(-10, 0, 0));
					} else if (band) {
						rig.Put(new float3(0, curved ? 46 : 31, 25), new float3(10, -55, 0));
					} else if (bat) {
						rig.Put(new float3(scenario == "held" ? 0 : 42, -95, 25));
						Power(rig, true);
					} else if (bumper) {
						rig.Context.BumperStates.Ref[8] = new BumperState { IsSwitchWiredToCoil = true };
						rig.Put(new float3(85, 0, 25), new float3(-18, 0, 0));
					} else if (!rest && scenario != "seated") {
						for (var id = 1; id <= 3; id++) rig.Put(new float3(0, 0, 50 * id - 25), id: id);
					}
					clock.Start();
					rig.Advance(ticks);
					clock.Stop();
					if ((sling || wire) && (repeat + 1 < repeats || pass + 1 < samples.Length)) {
						rig.Put(new float3(350, 0, 25));
						if (scenario == "slingPair") rig.Put(new float3(-350, 0, 25), id: 2);
						rig.Run(300);
					}
					if (scenario == "shot" && (repeat + 1 < repeats || pass + 1 < samples.Length)) {
						Power(rig, false);
						rig.Run(350);
					}
				}
				if (pass >= 0) samples[pass] = clock.Elapsed.TotalMilliseconds * 1000 / (ticks * repeats);
			}
			ref var cycle = ref rig.Context.PhysicsCycle;
			Assert.That(cycle.UnifiedFailures, Is.Zero);
			Array.Sort(samples);
			var ball = rig.Ball();
			Assert.That(math.all(math.isfinite(ball.Velocity)));
			if (pair) Assert.That(ball.Velocity.x, Is.LessThan(-20));
			if (bumper) Assert.That(ball.Velocity.x, Is.GreaterThan(7f));
			if (rest) Assert.That(ball.Position.y, Is.EqualTo(30.9144f).Within(0.001f));
			if (scenario == "shot") Assert.That(ball.Velocity.x, Is.GreaterThan(25));
			TestContext.WriteLine($"PERF {scenario} {samples[3]:F3} [{samples[0]:F3},{samples[6]:F3}] steps={cycle.Counters.Iterations} visits={cycle.Counters.BroadPhaseVisits} hits={cycle.Counters.HitTests} rounds={cycle.UnifiedRounds} halvings={cycle.UnifiedHalvings} history={rig.Context.Rolling.Balls[1].History.Length} pos={ball.Position} velocity={ball.Velocity}");
		}

		[Test]
		public void MeasureRepeatedShots()
		{
			using var rig = new Rig(bat: 1);
			var watch = new Stopwatch();
			for (var i = 0; i <= 20; i++) {
				rig.Put(new float3(42, -95, 25));
				Power(rig, true);
				if (i > 0) watch.Start();
				rig.Run(50);
				watch.Stop();
				Assert.That(rig.Ball().Velocity.x, Is.InRange(5f, 130f));
				Power(rig, false);
				rig.Run(100);
			}
			TestContext.WriteLine($"Powered stroke with ball, {watch.Elapsed.TotalMilliseconds:F2} us/tick");
		}

		[Test]
		public void ChordCrossesTwoSensorsInTimeOrderWithoutMovingTheBall()
		{
			using var rig = new Rig(sensors: 2, gravity: 0, floor: false);
			rig.Put(new float3(-1, 0, 25), new float3(80, 0, 0));
			rig.Run(1);
			foreach (var id in new[] { 51, 50 }) {
				Assert.That(rig.Context.EventQueue.Ref.TryDequeue(out var hit), Is.True);
				Assert.That(hit.ItemId, Is.EqualTo(id));
				Assert.That(hit.EventId, Is.EqualTo(EventId.HitEventsHit));
				Assert.That(rig.Context.EventQueue.Ref.TryDequeue(out var exit), Is.True);
				Assert.That(exit.ItemId, Is.EqualTo(id));
				Assert.That(exit.EventId, Is.EqualTo(EventId.HitEventsUnhit));
			}
			Assert.That(rig.Ball().Position.x, Is.EqualTo(7).Within(0.00001));
			rig.Put(new float3(-1, 0, 31), new float3(80, 0, 0));
			rig.Run(1);
			Assert.That(rig.Context.EventQueue.Ref.TryDequeue(out _), Is.False);
		}

		[Test]
		public void MeshRegionRequiresAnOverlappingEdge()
		{
			var a = new float3(0, -10, 0);
			var b = new float3(0, 10, 0);
			var pad = new TriangleCollider(b, new float3(0, 0, 0), new float3(10, 0, 0), new ColliderInfo { ItemId = 15, ItemType = ItemType.Primitive });
			Assert.That(PhysicsCycle.SharesEdge(a, b, in pad), Is.True);
			var slot = new float3(0.2f, 0, 0);
			Assert.That(PhysicsCycle.SharesEdge(a - slot, b - slot, in pad), Is.False);
			Assert.That(PhysicsCycle.SharesEdge(b, 2 * b, in pad), Is.False);
		}

		[Test]
		public void DisabledCupRestoresFloorAndOpensItsSwitch()
		{
			using var rig = new Rig(cup: true);
			rig.Context.DisabledCollisionItems.Ref.Add(10);
			rig.Put(new float3(0, 0, 25));
			rig.Run(300);
			Assert.That(rig.Ball().Position.z, Is.EqualTo(25).Within(0.1f));
			Assert.That(rig.Context.KickerStates.Ref[10].Collision.HasBall, Is.False);

			rig.Context.DisabledCollisionItems.Ref.Remove(10);
			rig.Run(800);
			Assert.That(rig.Context.KickerStates.Ref[10].Collision.HasBall, Is.True);
			Assert.That(rig.Ball().HasFixedTransform, Is.False);
			rig.Context.DisabledCollisionItems.Ref.Add(10);
			rig.Run(2);
			Assert.That(rig.Context.KickerStates.Ref[10].Collision.HasBall, Is.False);
			Assert.That(rig.Context.InsideOfs.IsInsideOf(10, 1), Is.False);
			Assert.That(rig.Ball().Position.z, Is.EqualTo(25).Within(0.1f));
			Assert.That(rig.Ball().IsFrozen, Is.False);
		}

		[Test]
		public void ParkedBallFollowsTheCupSeatWhenEnabled()
		{
			using var rig = new Rig(cup: true, gravity: 0);
			rig.Context.DisabledCollisionItems.Ref.Add(10);
			rig.Put(new float3(0, 0, 25));
			var b = rig.Ball();
			b.IsFrozen = true;
			var k = rig.Context.KickerStates.Ref[10];
			k.Collision.BallId = b.Id;
			rig.Context.KickerStates.Ref[10] = k;
			rig.Context.BallStates.Ref[1] = b;
			rig.Run(1);
			Assert.That(rig.Ball().Position.z, Is.EqualTo(25));
			rig.Context.DisabledCollisionItems.Ref.Remove(10);
			rig.Run(1);
			Assert.That(rig.Ball().IsFrozen, Is.True);
			Assert.That(rig.Ball().Position.z, Is.EqualTo(25 - UnifiedCup.Seat).Within(0.001));
		}

		[TestCase(true)]
		[TestCase(false)]
		public void InterruptedLiftReleasesOnlyItsOriginalBall(bool removed)
		{
			using var rig = new Rig(cup: true, gravity: 0);
			rig.Put(new float3(0, 0, 25 - UnifiedCup.Seat));
			var b = rig.Ball();
			var k = rig.Context.KickerStates.Ref[10];
			var launch = new float3(0, -12, 12);
			k.Cup.Kick(ref b, launch);
			rig.Context.KickerStates.Ref[10] = k;
			rig.Context.BallStates.Ref[1] = b;
			rig.Run(1);
			Assert.That(rig.Ball().OnCupArm, Is.True);
			if (removed) {
				PhysicsEngine.ReleaseDestroyedBallFromKickers(1, rig.Context.KickerStates.Ref);
				Assert.That(rig.Context.KickerStates.Ref[10].Cup.Carried, Is.Zero);
				rig.Put(new float3(100, 0, 25));
			} else {
				rig.Context.DisabledCollisionItems.Ref.Add(10);
			}
			rig.Run(1);
			Assert.That(rig.Ball().OnCupArm, Is.False);
			Assert.That(rig.Ball().IsFrozen, Is.False);
			Assert.That(rig.Ball().Velocity, Is.EqualTo(removed ? float3.zero : launch));
			Assert.That(rig.Ball().Position.z, Is.GreaterThanOrEqualTo(25));
			Assert.That(rig.Context.KickerStates.Ref[10].Cup.Carried, Is.Zero);
		}

		[Test]
		public void SecondKickDoesNotStrandTheFirstBall()
		{
			using var rig = new Rig(cup: true, gravity: 0);
			rig.Put(new float3(0, 0, 25 - UnifiedCup.Seat));
			var first = rig.Ball();
			var second = new BallState { Id = 2, Velocity = new float3(20, 0, 0) };
			var k = rig.Context.KickerStates.Ref[10];
			k.Cup.Kick(ref first, new float3(0, 20, 0));
			k.Cup.Kick(ref second, second.Velocity);
			Assert.That(second.IsFrozen, Is.False);
			Assert.That(k.Cup.Carried, Is.EqualTo(first.Id));
			rig.Context.KickerStates.Ref[10] = k;
			rig.Context.BallStates.Ref[1] = first;
			rig.Run(30);
			Assert.That(rig.Ball().IsFrozen, Is.False);
		}

		[Test]
		public void InclinedCupReleasesAtTheTangent()
		{
			using var rig = new Rig(cup: true, gravity: 0);
			var start = new float3(0, 0, 25 - UnifiedCup.Seat);
			rig.Put(start);
			var b = rig.Ball();
			var k = rig.Context.KickerStates.Ref[10];
			var launch = new float3(0, -12, 12);
			k.Cup.Kick(ref b, launch);
			rig.Context.KickerStates.Ref[10] = k;
			rig.Context.BallStates.Ref[1] = b;
			rig.Run(14);
			Assert.That(rig.Ball().IsFrozen, Is.True);
			Assert.That(rig.Ball().HasFixedTransform, Is.False);
			Assert.That(rig.Ball().Position.z, Is.GreaterThan(start.z));
			rig.Run(1);
			Assert.That(rig.Ball().OnCupArm, Is.False);
			var r = 17 * UnifiedCup.Mm;
			var remaining = 1.5f - math.PI * 0.25f * r / math.length(launch);
			var expected = start + r * new float3(0, math.sqrt(0.5f) - 1, math.sqrt(0.5f)) + remaining * launch;
			Assert.That(math.distance(rig.Ball().Position, expected), Is.LessThan(0.001f));
			Assert.That(math.distance(rig.Ball().Velocity, launch), Is.LessThan(0.001f));
		}

		[Test]
		public void FastRollCrossesPhysicalCupWithoutParking()
		{
			using var rig = new Rig(cup: true);
			rig.Put(new float3(-70, 0, 25), new float3(90, 0, 0));
			rig.Run(20);
			Assert.That(rig.Context.KickerStates.Ref[10].Collision.HasBall, Is.False);
			Assert.That(rig.Ball().Position.x, Is.GreaterThan(60));
			Assert.That(rig.Ball().Position.z, Is.GreaterThan(24));
		}

		[Test]
		public void PhysicalCupIsAnExplicitColliderSetting()
		{
			var root = new GameObject();
			root.SetActive(false);
			try {
				var collider = root.AddComponent<KickerColliderComponent>();
				Assert.That(collider.PhysicalCup, Is.False);
				collider.PhysicalCup = true;
				var bytes = KickerColliderPackable.Pack(collider);
				collider.PhysicalCup = false;
				KickerColliderPackable.Unpack(bytes, collider);
				Assert.That(collider.PhysicalCup, Is.True);
			} finally {
				Object.DestroyImmediate(root);
			}
		}

		[Test]
		public void PhysicalCupSettlesOnTheSeatAndKicksAlongAnArc()
		{
			using var rig = new Rig(cup: true);
			rig.Put(new float3(0, 0, 25));
			rig.Run(1500);
			var b = rig.Ball();
			var depth = (25 - b.Position.z) / UnifiedCup.Mm;
			TestContext.WriteLine($"cup depth={depth} p={b.Position} v={b.Velocity}");
			Assert.That(b.IsFrozen, Is.False);
			Assert.That(depth, Is.EqualTo(10.659).Within(0.05));
			Assert.That(math.length(b.Velocity), Is.LessThan(0.05f));
			var k = rig.Context.KickerStates.Ref[10];
			Assert.That(k.Collision.BallId, Is.EqualTo(1));
			k.Cup.Kick(ref b, new float3(20, 0, 0));
			k.Collision.BallId = 0;
			rig.Context.KickerStates.Ref[10] = k;
			rig.Context.BallStates.Ref[1] = b;
			rig.Run(10);
			Assert.That(rig.Ball().IsFrozen, Is.True);
			Assert.That(rig.Ball().Position.z, Is.GreaterThan(b.Position.z + 15));
			rig.Run(15);
			Assert.That(rig.Ball().IsFrozen, Is.False);
			Assert.That(rig.Ball().Velocity.x, Is.EqualTo(20).Within(0.01));
			var hits = 0;
			var exits = 0;
			while (rig.Context.EventQueue.Ref.TryDequeue(out var e)) {
				if (e.ItemId == 10 && e.EventId == EventId.HitEventsHit) hits++;
				if (e.ItemId == 10 && e.EventId == EventId.HitEventsUnhit) exits++;
			}
			Assert.That(hits, Is.EqualTo(1));
			Assert.That(exits, Is.EqualTo(1));
		}

		[Test]
		public void FallThroughKickerDropsBallWithoutParking()
		{
			using var rig = new Rig(kicker: true, gravity: 0, floor: false, fallThrough: true);
			Assert.That(rig.Context.KickerStates.Ref[10].UnifiedZone, Is.False);
			rig.Put(new float3(-11, 0, 25), new float3(20, 0, 0));
			rig.Run(4);
			Assert.That(rig.Ball().IsFrozen, Is.False);
			Assert.That(rig.Ball().Position.z, Is.LessThan(0));
			Assert.That(rig.Context.KickerStates.Ref[10].Collision.HasBall, Is.False);
			Assert.That(rig.Context.EventQueue.Ref.TryDequeue(out var hit), Is.True);
			Assert.That(hit.EventId, Is.EqualTo(EventId.HitEventsHit));
			Assert.That(rig.Context.EventQueue.Ref.TryDequeue(out _), Is.False);
		}

		[Test]
		public void CoplanarSeamsCancelFromBothSides()
		{
			using var rig = new Rig(gravity: 0, floor: false, fan: 4);
			// Spawn clear of the surface so the solver sees a real impact.
			rig.Put(new float3(0, 0, 30), new float3(0, 0, -20));
			rig.Run(6);
			Assert.That(rig.Ball().Velocity.z, Is.Positive);
			Assert.That(math.length(rig.Ball().Velocity.xy), Is.LessThan(1e-5f));
		}

		[Test]
		public void ResumingPreparedMagnetReleasesTheHeldSwitch()
		{
			using var rig = new Rig();
			rig.AddMagnet();
			rig.Put(new float3(0, 0, 25));
			rig.Context.InsideOfs.SetInsideOf(11, 1);
			Assert.That(rig.Context.InsideOfs.TryGetBitIndex(1, out var bit), Is.True);
			var m = rig.Context.MagnetStates.Ref[11];
			m.GrabbedBalls.SetBits(bit, true);
			m.EffectiveStrength = 10;
			ref var state = ref rig.Context.UpdateState();
			MagnetPhysics.UpdateAfterCoil(11, ref m, ref state, 0.1f);
			Assert.That(m.GrabbedBalls.Value, Is.Zero);
			Assert.That(rig.Context.EventQueue.Ref.TryDequeue(out var release), Is.True);
			Assert.That(release.EventId, Is.EqualTo(EventId.MagnetEventsBallReleased));
		}

		[Test]
		public void GrabTemporarilySuspendsThePreparedMagnet()
		{
			using var rig = new Rig();
			rig.AddMagnet();
			var m = rig.Context.MagnetStates.Ref[11];
			Assert.That(m.UnifiedIron, Is.True);
			m.GrabRadius = 20;
			Assert.That(m.UnifiedIron, Is.False);
			m.GrabRadius = 0;
			Assert.That(m.UnifiedIron, Is.True);
			m.Profile = MagnetForceProfile.AirCore;
			Assert.That(m.UnifiedIron, Is.False);
		}

		[Test]
		public void PolygonWireFollowsEntryAndExit()
		{
			using var rig = new Rig(sensors: 1, gravity: 0, floor: false);
			rig.Context.TriggerStates.Ref[50] = AnimatedWire();
			rig.Put(new float3(0.5f, 0, 25));
			rig.Run(1);
			Assert.That(rig.Context.TriggerStates.Ref[50].Movement.HeightOffset, Is.Negative);
			rig.Put(new float3(5, 0, 25));
			rig.Run(1);
			Assert.That(rig.Context.TriggerStates.Ref[50].Movement.HeightOffset, Is.Zero);
		}

		private static TriggerState AnimatedWire() => new() {
			Static = new TriggerStaticState { Shape = TriggerShape.TriggerWireC, TableScaleZ = 1, AnimSpeed = 1 }
		};

		[Test]
		public void CaptureReconcilesSensorsBeforeTheNextTick()
		{
			using var rig = new Rig(sensors: 3, kicker: true, gravity: 0, floor: false);
			rig.Context.TriggerStates.Ref[52] = AnimatedWire();
			// Enter the sensor spanning x=10..11 just before capture at x=10.
			rig.Put(new float3(12, 0, 25), new float3(-100, 0, 0));
			rig.Run(1);
			Assert.That(rig.Ball().IsFrozen, Is.True);
			Assert.That(rig.Context.InsideOfs.IsInsideOf(50, 1), Is.False);
			Assert.That(rig.Context.InsideOfs.IsInsideOf(52, 1), Is.True);
			Assert.That(rig.Context.TriggerStates.Ref[52].Movement.HeightOffset, Is.Negative);
		}

		[Test]
		public void CaptureCancelsOnlyTheCapturedBallsRemainingCrossings()
		{
			using var rig = new Rig(sensors: 2, kicker: true, gravity: 0, floor: false);
			rig.Put(new float3(-11, 0, 25), new float3(250, 0, 0));
			rig.Run(2);
			Assert.That(rig.Ball().IsFrozen, Is.True);
			while (rig.Context.EventQueue.Ref.TryDequeue(out var e)) {
				Assert.That(e.ItemId, Is.Not.EqualTo(50), "Sensor at x=5 is beyond the parked ball");
			}
		}

		[TestCase(true, 25)]
		[TestCase(false, 50)]
		public void VirtualKickerParksThroughFlightAndReleasesOnce(bool fallIn, float height)
		{
			using var rig = new Rig(kicker: true, fallIn: fallIn, gravity: 0, floor: false);
			Assert.That(rig.Context.KickerStates.Ref[10].UnifiedZone, Is.True);
			rig.Put(new float3(-11, 0, 25), new float3(250, 0, 0), spin: 9);
			rig.Run(3);
			Assert.That(rig.Ball().IsFrozen, Is.True);
			Assert.That(rig.Ball().Position, Is.EqualTo(new float3(0, 0, height)));
			Assert.That(rig.Ball().Velocity, Is.EqualTo(float3.zero));
			Assert.That(rig.Ball().AngularMomentum, Is.EqualTo(float3.zero));
			Assert.That(rig.Context.EventQueue.Ref.TryDequeue(out var hit), Is.True);
			Assert.That(hit.EventId, Is.EqualTo(EventId.HitEventsHit));
			var kicker = rig.Context.KickerStates.Ref[10];
			Assert.That(kicker.Collision.BallId, Is.EqualTo(1));
			kicker.Collision.BallId = 0;
			rig.Context.KickerStates.Ref[10] = kicker;
			rig.Put(new float3(0, 0, 25), new float3(20, 0, 0));
			rig.Run(8);
			Assert.That(rig.Ball().IsFrozen, Is.False);
			Assert.That(rig.Context.EventQueue.Ref.TryDequeue(out var exit), Is.True);
			Assert.That(exit.EventId, Is.EqualTo(EventId.HitEventsUnhit));
			Assert.That(rig.Context.EventQueue.Ref.TryDequeue(out _), Is.False);
		}

		// ButtonCap::Part, 25 us reference steps, button and star.
		[TestCase(TriggerShape.TriggerButton, 13, 50, 14.0429904)]
		[TestCase(TriggerShape.TriggerStar, 18, 42, 14.0698054)]
		public void CapRolloverMatchesButtonCap(int shape, int make, int release, double speed)
		{
			using var rig = new Rig(wire: shape);
			rig.Put(new float3(-60, 0, 25), new float3(20, 0, 0));
			var times = new System.Collections.Generic.List<int>();
			for (var j = 1; j <= 160; j++) {
				rig.Advance(1);
				while (rig.Context.EventQueue.Ref.TryDequeue(out var e)) {
					if (e.ItemId != 9) continue;
					TestContext.WriteLine($"cap {shape} {j} {e.EventId} {rig.Ball().Velocity.x}");
					times.Add(j);
				}
			}
			var cap = rig.Context.TriggerStates.Ref[9].Cap;
			TestContext.WriteLine($"cap end {shape} {cap.Sink} {cap.Rate} {rig.Ball().Velocity} {rig.Context.PhysicsCycle.UnifiedHalvings}");
			Assert.That(rig.Context.PhysicsCycle.UnifiedFailures, Is.Zero);
			Assert.That(times.Count, Is.EqualTo(2));
			Assert.That(times[0], Is.EqualTo(make).Within(1));
			Assert.That(times[1], Is.EqualTo(release).Within(1));
			Assert.That(rig.Ball().Velocity.x, Is.EqualTo(speed).Within(0.06));
			Assert.That(cap.Moving, Is.False);
		}

		// WireSwitchGroup::Part across the lane, 50 us reference steps.
		[TestCase(TriggerShape.TriggerWireA, 24, 54, 13.1916623)]
		[TestCase(TriggerShape.TriggerWireB, 23, 59, 13.6590714)]
		[TestCase(TriggerShape.TriggerWireC, 22, 46, 14.0754312)]
		[TestCase(TriggerShape.TriggerWireD, 23, 49, 13.8240650)]
		public void WireRolloverClosesThenReleases(int shape, int make, int release, double speed)
		{
			using var rig = new Rig(wire: shape);
			rig.Put(new float3(-60, 0, 25), new float3(20, 0, 0));
			var hits = 0;
			var releases = 0;
			for (var j = 1; j <= 160; j++) {
				rig.Advance(1);
				while (rig.Context.EventQueue.Ref.TryDequeue(out var e)) {
					if (e.ItemId != 9) continue;
					TestContext.WriteLine($"wire {shape} {j} {e.EventId} {rig.Ball().Velocity.x}");
					if (e.EventId == EventId.HitEventsHit) {
						Assert.That(j, Is.EqualTo(make).Within(1));
						hits++;
					}
					if (e.EventId == EventId.HitEventsUnhit) {
						Assert.That(j, Is.EqualTo(release).Within(4));
						releases++;
					}
				}
			}
			var w = rig.Context.PhysicsCycle.Wires[9];
			TestContext.WriteLine($"wire end {shape} {w.Angle} {w.Rate} {rig.Ball().Velocity} {rig.Context.PhysicsCycle.UnifiedHalvings}");
			Assert.That(rig.Context.PhysicsCycle.UnifiedFailures, Is.Zero);
			Assert.That(hits, Is.EqualTo(1));
			Assert.That(releases, Is.EqualTo(1));
			Assert.That(rig.Ball().Velocity.x, Is.EqualTo(speed).Within(0.06));
			Assert.That(w.Angle, Is.EqualTo(0).Within(0.001));
			rig.Run(140);
			Assert.That(rig.Context.PhysicsCycle.Wires[9].Moving, Is.False);
		}

		[Test]
		public void GuidedPlateUsesAuthoredClearanceAndTravel()
		{
			var plate = new UnifiedSling();
			plate.Configure(0.11, 0.071, 0.003, new double2(0.01), 48);
			var unit = UnifiedContactLaw.Length;
			Assert.That(plate.FitTravel(0, 0.0005), Is.False);
			Assert.That(plate.FitTravel(2 * unit, 18 * unit), Is.True);
			Assert.That(plate.Position / unit, Is.EqualTo(-2).Within(1e-6));
			Assert.That(plate.Lift(math.PI / 9, out _) / unit, Is.EqualTo(16).Within(1e-6));
			Assert.That(math.csum(plate.Corners) / 2, Is.EqualTo(0.071).Within(1e-9));
		}

		[Test]
		public void GuidedPlateHasOneSwitchAndObeysWiring()
		{
			float Rebound(bool enabled, bool wired, bool command)
			{
				using var rig = new Rig(gravity: 0, floor: false, sling: enabled, guided: true, selfWired: wired);
				rig.Put(new float3(0, 32, 25), new float3(0, -6, 0));
				rig.Run(5);
				Assert.That(rig.Context.PhysicsCycle.SetSlingActuator(rig.RubberId, command), Is.True);
				Assert.That(rig.Context.PhysicsCycle.SetSlingActuator(rig.RubberId + 1, !command), Is.False);
				rig.Run(45);
				var hits = 0;
				while (rig.Context.EventQueue.Ref.TryDequeue(out var e)) {
					if (e.ItemId == 6 && e.EventId == EventId.SurfaceEventsSlingshot) hits++;
				}
				var v = rig.Ball().Velocity.y;
				TestContext.WriteLine($"guide launch {enabled} {wired} {command} {v} hits={hits}");
				Assert.That(hits, Is.EqualTo(enabled ? 1 : 0));
				return v;
			}
			var passive = Rebound(false, true, false);
			Assert.That(Rebound(true, false, false), Is.EqualTo(passive).Within(0.001));
			Assert.That(Rebound(true, true, false), Is.GreaterThan(passive + 1));
			Assert.That(Rebound(true, false, true), Is.GreaterThan(passive + 1));
		}

		[TestCase(0f)]
		[TestCase(12f)]
		[TestCase(18f)]
		[TestCase(22f)]
		[TestCase(25f)]
		[TestCase(30f)]
		[TestCase(40f)]
		[TestCase(60f)]
		public void GuidedPlateOffCentre(float offset)
		{
			using var rig = new Rig(gravity: 0, floor: false, sling: true, guided: true);
			rig.Put(new float3(offset, 32, 25), new float3(0, -15, 0));
			rig.Run(60);
			var v = rig.Ball().Velocity;
			TestContext.WriteLine($"off centre {offset} {v} halvings {rig.Context.PhysicsCycle.UnifiedHalvings}");
			Assert.That(v.y, Is.GreaterThan(0));
			Assert.That(math.length(v), Is.LessThan(40));
		}

		[TestCase(12, -4.7625, 2, 0.109091291155, -0.0215703347288, -0.463206961366, 0.0124108799142)]
		[TestCase(12, 2, 2, 0.108651730064, -0.0552820177026, -0.38036689053, 0.0242785282743)]
		[TestCase(12, 5, 2, 0.10915234274, -0.0662516962394, -0.358613814077, 0.0312645266875)]
		[TestCase(20, -4.7625, 2, 0.109034274816, 0.00145465545881, -0.425333884984, 0.00917073114921)]
		[TestCase(20, 2, 2, 0.10841149512, -0.040001722772, -0.272475507096, 0.017443468248)]
		[TestCase(20, 5, 2, 0.108841180468, -0.0573345955144, -0.216142653374, 0.0226873183308)]
		[TestCase(24, -4.7625, 2, 0.109050350651, 0.0115697744998, -0.430694003201, 0.00892336736122)]
		[TestCase(24, 2, 2, 0.108350438571, -0.0171592056731, -0.257098351253, 0.016067044256)]
		[TestCase(24, 5, 2, 0.108747025314, -0.0298872303408, -0.190522934097, 0.0207980241482)]
		[TestCase(26, 2, 0.2, 0.108049327758, 0.000114659690008, -0.0353867014442, 0.00660543233639)]
		[TestCase(28, -4.7625, 2, 0.109077831632, 0.0138340432361, -0.440842563496, 0.009042938486)]
		[TestCase(28, 2, 2, 0.108331459075, -0.00238371147137, -0.252569496869, 0.0154869804455)]
		[TestCase(28, 5, 2, 0.10870831219, -0.00752762073169, -0.178600368174, 0.0198438766034)]
		[TestCase(30, 0.01, 1, 0.108079346484, 0.000349817685901, -0.201955792202, 0.00892842010678)]
		[TestCase(35, -4.7625, 1, 0.108722867162, -0.00975207962277, -0.415674396558, 0.00858352307054)]
		public void RoundedPlateMatchesBandPath(double offset, double liftMm, double pinchMm,
			double length, double dx, double dy, double torque)
		{
			const double unit = UnifiedContactLaw.Length;
			const double span = 200 * unit;
			var plate = new UnifiedSling();
			plate.Configure(span, 0.5 * span, 6 * unit, new double2(20 * unit), 47.5);
			var lift = liftMm * 0.001;
			var r = 31 * unit;
			const double a = 0.00635 + 6 * unit;
			var b = a + lift;
			var angle = math.atan2(b, plate.Height) - math.asin(a / math.sqrt(b * b + plate.Height * plate.Height));
			plate.Lift(angle - plate.Rest, out var lever);
			foreach (var side in new[] { -1, 1 }) {
				var extra = UnifiedNewton.CornerPath(in plate, 0.5 * span + side * offset * unit,
					r + lift - 0.001 * pinchMm, r, lift, out var g);
				Assert.That(extra + span, Is.EqualTo(length).Within(1e-9));
				Assert.That(g.x, Is.EqualTo(side * dx).Within(1e-7));
				Assert.That(g.y, Is.EqualTo(dy).Within(1e-7));
				Assert.That(g.w * lever, Is.EqualTo(torque).Within(1e-7));
			}
		}

		[TestCase(26, -4.7625, 2, 0.109798258901, 0.0158922147478, -0.429690568037, 0.0253850456961)]
		[TestCase(26, 2, 2, 0.108626845038, -0.00829856322186, -0.25400186639, 0.0264222957976)]
		[TestCase(26, 5, 2, 0.108887213952, -0.0175402935359, -0.183459751674, 0.0278200850827)]
		[TestCase(30, -4.7625, 2, 0.109871283305, 0.0179992732637, -0.440995558611, 0.0253850456961)]
		[TestCase(30, 2, 2, 0.108613995186, -0.0000202173396751, -0.252122010299, 0.0258457258673)]
		[TestCase(30, 5, 2, 0.108852550083, -0.00051080334581, -0.175015528043, 0.0265709026762)]
		[TestCase(32, -4.7625, 2, 0.109911440345, 0.0192213690288, -0.44724217011, 0.0253850456961)]
		[TestCase(32, 2, 2, 0.108613993746, 0, -0.252118422119, 0.0258444366277)]
		[TestCase(32, 5, 2, 0.108855904302, 0.00298620673401, -0.172153574185, 0.0263477273665)]
		public void TwoPinchesMatchBandPath(double offset, double liftMm, double pinchMm,
			double length, double dx, double dy, double torque)
		{
			const double unit = UnifiedContactLaw.Length;
			const double span = 200 * unit;
			var plate = new UnifiedSling();
			plate.Configure(span, 0.5 * span, 6 * unit, new double2(20 * unit), 47.5);
			var lift = liftMm * 0.001;
			const double r = 31 * unit;
			const double a = 0.00635 + 6 * unit;
			var b = a + lift;
			var angle = math.atan2(b, plate.Height) - math.asin(a / math.sqrt(b * b + plate.Height * plate.Height));
			plate.Lift(angle - plate.Rest, out var lever);
			var left = new double3(0.5 * span - offset * unit, r + lift - pinchMm * 0.001, r);
			var right = new double3(span - left.x, left.yz);
			Assert.That(UnifiedNewton.PairedPath(in plate, right, left, lift, out var extra, out var g, out var h), Is.True);
			Assert.That(extra + span, Is.EqualTo(length).Within(1e-9));
			Assert.That(g.x, Is.EqualTo(dx).Within(1e-7));
			Assert.That(h.x, Is.EqualTo(-dx).Within(1e-7));
			Assert.That(g.y, Is.EqualTo(dy).Within(1e-7));
			Assert.That((g.w + h.w) * lever, Is.EqualTo(torque).Within(1e-7));
		}

		[Test]
		public void TwoBallsShareOneSlingPlate()
		{
			using var rig = new Rig(gravity: 0, floor: false, sling: true, guided: true);
			rig.Put(new float3(-32, 32, 25), new float3(0, -12, 0));
			rig.Put(new float3(32, 32, 25), new float3(0, -12, 0), 2);
			rig.Run(60);
			var a = rig.Ball().Velocity;
			var b = rig.Ball(2).Velocity;
			TestContext.WriteLine($"shared plate {a} {b}");
			Assert.That(a.y, Is.GreaterThan(0));
			Assert.That(b.y, Is.EqualTo(a.y).Within(0.01));
			Assert.That(b.x, Is.EqualTo(-a.x).Within(0.01));
		}

		// CordFixed::Part with PlateTube, no gravity, 100 us substeps.
		[TestCase(5f, 15.0340)]
		[TestCase(8f, 13.6124)]
		[TestCase(10f, 13.1673)]
		[TestCase(15f, 14.1466)]
		[TestCase(25f, 21.5166)]
		public void PlateWithBallMatchesCordFixed(float approach, double expected)
		{
			using var rig = new Rig(sling: true, floor: false, gravity: 0);
			rig.Put(new float3(26, 0, 25), new float3(-approach, 0, 0));
			rig.Run(50);
			var speed = rig.Ball().Velocity.x;
			TestContext.WriteLine($"plate return {approach} {speed}");
			Assert.That(speed, Is.EqualTo(expected).Within(0.1));
		}

		[TestCase(5f)]
		[TestCase(8f)]
		[TestCase(10f)]
		[TestCase(15f)]
		[TestCase(25f)]
		[Repeat(6)]
		public void SlingFiresOnceAndAcceleratesSlowReturns(float approach)
		{
			var passive = 0f;
			foreach (var enabled in new[] { false, true }) {
				using var rig = new Rig(sling: enabled);
				rig.Put(new float3(26, 0, 25), new float3(-approach, 0, 0));
				rig.Run(50);
				var hits = 0;
				while (rig.Context.EventQueue.Ref.TryDequeue(out var e)) {
					if (e.ItemId == 6 && e.EventId == EventId.SurfaceEventsSlingshot) hits++;
				}
				var speed = rig.Ball().Velocity.x;
				TestContext.WriteLine($"sling={enabled} speed={speed} hits={hits}");
				Assert.That(hits, Is.EqualTo(enabled ? 1 : 0));
				Assert.That(speed, Is.GreaterThan(0f).And.LessThan(150f));
				// A fast incoming ball can leave before the plate catches the band.
				// Closing the switch alone must not inject a minimum launch speed.
				if (enabled && approach <= 10f) Assert.That(speed, Is.GreaterThan(passive + 4));
				passive = speed;
			}
		}

		[Test]
		public void RodSpringWorkIsIndependentOfTheOuterSpringCrossing()
		{
			const double x = -0.003, dx = 0.026;
			var chord = UnifiedPlunger.StoredChord(x, dx, out var slope);
			var left = UnifiedPlunger.StoredChord(x, 0.004, out _);
			var right = UnifiedPlunger.StoredChord(x + 0.004, dx - 0.004, out _);
			Assert.That(chord * dx, Is.EqualTo(left * 0.004 + right * (dx - 0.004)).Within(1e-12));
			Assert.That(UnifiedPlunger.StoredChord(x + dx, -dx, out _), Is.EqualTo(chord).Within(1e-10));
			var plus = UnifiedPlunger.StoredChord(x, dx + 1e-7, out _);
			var minus = UnifiedPlunger.StoredChord(x, dx - 1e-7, out _);
			Assert.That(slope, Is.EqualTo((plus - minus) / 2e-7).Within(1e-5));
		}

		// CordFixed::Part with a 25.4 mm plate, 50.8 mm pivot height
		// and 100 ms drive. No ball, so only the cord loads the coil.
		[TestCase(5, 0.006378383906, 6.846095212)]
		[TestCase(10, 0.04705740825, 7.205297652)]
		[TestCase(15, 0.1334306352, 6.963494435)]
		[TestCase(25, 0.2727961174, 7.009122356)]
		[TestCase(50, 0.1492764162, 7.263711849)]
		[TestCase(100, 0.1882118408, 7.438660445)]
		[TestCase(120, 0, 0.000855684449)]
		public void MovingPlateMatchesCordFixed(int ms, double angle, double amps)
		{
			var plate = new UnifiedSling();
			plate.Configure(0.10795, 0.053975, 6 * UnifiedContactLaw.Length, new double2(0.010795), 47.5);
			plate.Switch(0.001, false);
			for (var i = 0; i < ms * 10; i++) plate.Free(0.0001);
			TestContext.WriteLine($"plate {ms} {plate.Angle} {plate.Current} {plate.Position}");
			Assert.That(plate.Angle, Is.EqualTo(angle).Within(0.001));
			Assert.That(plate.Current, Is.EqualTo(amps).Within(0.01));
		}

		private static TurntableState Turntable(float height = 0) => new() {
			Height = height, Radius = (float)(0.0762 / UnifiedContactLaw.Length), MaxSpeed = 250,
			SpinUp = 250, SpinDown = 62.5f, TargetSpeed = 250, MotorOn = true, VisualSpeedFactor = 6
		};

		[Test]
		public void SegmentChecksBothEndsAtArrival()
		{
			var a = new float3(0, 0, 50);
			var b = new float3(0, 0, 100);
			var point = new float3(26, 0, 49);
			var sweep = new float3(-2, 0, 4);
			var g = new UnifiedGeometry();
			Assert.That(g.Segment(point, sweep, a, b, 25), Is.True);
			Assert.That(g.Segment(point, sweep, b, a, 25), Is.True);
			Assert.That(g.Segment(new float3(30, 0, 44.7f), new float3(-10, 10, 10), a, b, 25), Is.True);
			Assert.That(g.Segment(point, new float3(-2, 0, -4), a, b, 25), Is.False);
			Assert.That(g.Segment(new float3(24, 0, 49), sweep, a, b, 25), Is.False);
		}

		[Test]
		public void ExternalSlingCanEnergizeBeforePlateBinding()
		{
			using var rig = new Rig();
			var physics = rig.Engine;
			var root = physics.gameObject;
			physics.UseUnifiedPhysics = true;
			var sling = root.AddComponent<RubberSlingshotComponent>();
			sling.SelfWired = false;
			sling.SlingshotWall = root.AddComponent<SurfaceComponent>();
			var api = new RubberSlingshotApi(root, null, physics, sling);
			var changes = 0;
			api.CoilStatusChanged += (_, _) => changes++;
			api.SetCoil(true);
			api.SetCoil(true);
			Assert.That(api.HasUnifiedPlate, Is.False);
			Assert.That(api.IsCoilEnergized, Is.True);
			Assert.That(api.CoilEnergizeCount, Is.EqualTo(1));
			Assert.That(changes, Is.EqualTo(1));
		}

		[Test]
		public void SlingCommandsStayOrderedWhenUnityResumesStepping()
		{
			using var rig = new Rig(sling: true, guided: true, selfWired: false);
			rig.Context.UseExternalTiming = true;
			rig.Engine.SetSlingActuator(rig.RubberId, true);
			rig.Context.UseExternalTiming = false;
			rig.Engine.SetSlingActuator(rig.RubberId, false);
			Assert.That(rig.Context.InputActions.Count, Is.EqualTo(2));
			ref var state = ref rig.Context.UpdateState();
			while (rig.Context.InputActions.Count > 0) rig.Context.InputActions.Dequeue()(ref state);
			rig.Put(new float3(0, 32, 25), new float3(0, -6, 0));
			rig.Run(50);
			Assert.That(rig.Ball().Velocity.y, Is.LessThan(6));
		}

		[TestCase(true)]
		[TestCase(false)]
		public void DisabledMotorRampPreservesUnloadedSpeed(bool powered)
		{
			var table = Turntable();
			table.Speed = 100;
			table.MotorOn = powered;
			if (powered) table.SpinUp = 0;
			else table.SpinDown = 0;
			table.Disc.Configure(in table);
			for (var i = 0; i < 100; i++) UnifiedDisc.Free(ref table, 0.001);
			Assert.That(table.Speed, Is.EqualTo(100).Within(1e-5));
			Assert.That(table.RotationAngle, Is.EqualTo(60).Within(1e-4));
		}

		[Test]
		public void LiveDiscCalibrationPreservesPublishedSpeed()
		{
			var table = Turntable();
			table.Speed = 100;
			table.SpinUp = table.SpinDown = 0;
			table.Disc.Configure(in table);
			UnifiedDisc.Free(ref table, 0.001);
			var angle = table.RotationAngle;
			table.VisualSpeedFactor = 3;
			table.Disc.Configure(in table);
			UnifiedDisc.Free(ref table, 0.001);
			Assert.That(table.Speed, Is.EqualTo(100).Within(1e-5));
			Assert.That(table.RotationAngle, Is.EqualTo(angle + 0.3).Within(1e-5));
			table.VisualSpeedFactor = 0;
			table.Disc.Configure(in table);
			UnifiedDisc.Free(ref table, 0.001);
			var loaded = table;
			loaded.Disc = default;
			loaded.Disc.Configure(in loaded);
			Assert.That(table.Disc.Rate, Is.EqualTo(loaded.Disc.Rate).Within(1e-8));
			Assert.That(table.Disc.Rate, Is.EqualTo(math.radians(400.0)).Within(1e-8));
			Assert.That(table.Speed, Is.EqualTo(100).Within(1e-5));
		}

		[Test]
		public void ZeroVisualSpeedLeavesTurntableArtStill()
		{
			var table = Turntable();
			table.VisualSpeedFactor = 0;
			table.RotationAngle = 42;
			table.Disc.Configure(in table);
			for (var i = 0; i < 100; i++) UnifiedDisc.Free(ref table, 0.001);
			Assert.That(table.RotationAngle, Is.EqualTo(42));
			Assert.That(table.Disc.Rate, Is.GreaterThan(0));
			table.VisualSpeedFactor = 6;
			table.Disc.Configure(in table);
			var rate = table.Disc.Rate;
			UnifiedDisc.Free(ref table, 0.001);
			var step = math.degrees(0.0005 * (rate + table.Disc.Rate));
			Assert.That(table.RotationAngle, Is.EqualTo(42 + step).Within(1e-5));
		}

		// DiscGroup::Part, 250 rpm motor, 1 s spin-up, 4 s coast.
		[TestCase(100, 6.7845533974)]
		[TestCase(1000, 24.8764646000)]
		[TestCase(1500, 25.8890947046)]
		[TestCase(2500, 19.6713592444)]
		[TestCase(5500, 1.0181528637)]
		public void DiscMotorMatchesFork(int ms, double rate)
		{
			var table = Turntable();
			for (var i = 0; i < ms; i++) {
				table.MotorOn = i < 1500;
				table.Disc.Configure(in table);
				UnifiedDisc.Free(ref table, 0.001);
			}
			Assert.That(table.Disc.Rate, Is.EqualTo(rate).Within(1e-6));
		}

		[TestCase(0, 1)]
		[TestCase(0, -1)]
		[TestCase(80, 1)]
		public void DiscContactDrivesOnlySupportedBall(float height, int sign)
		{
			using var rig = new Rig();
			var table = Turntable(height);
			table.TargetSpeed *= sign;
			table.OverridesRollingSurface = height > 0 || sign < 0;
			table.RollingSurfaceId = height > 0 ? 17 : 0;
			rig.Context.Rolling.RegisterBall(1, 1);
			rig.Context.TurntableStates.Ref[9] = table;
			rig.Put(new float3(75, 0, 25 + height));
			rig.Put(new float3(-75, 0, 45 + height), id: 2);
			rig.Run(25);
			var loaded = rig.Context.TurntableStates.Ref[9];
			var rolling = rig.Context.Rolling.Balls[1];
			Assert.That(rolling.Supported, Is.True);
			Assert.That(rolling.SupportItemId, Is.EqualTo(9));
			Assert.That(rolling.Surface, Is.EqualTo(height > 0 ? 17 : sign < 0 ? 0 : 13));
			var expected = rig.Ball().Velocity.y - (float)(rig.Ball().Position.x * loaded.Disc.Rate * 0.01);
			Assert.That(rolling.Velocity.y, Is.EqualTo(expected).Within(0.001f));
			table.Disc.Configure(in table);
			for (var i = 0; i < 25; i++) UnifiedDisc.Free(ref table, 0.001);
			Assert.That(sign * rig.Ball().Velocity.y, Is.GreaterThan(0.01f));
			Assert.That(rig.Ball(2).Velocity.y, Is.Zero);
			Assert.That(math.abs(loaded.Disc.Rate), Is.LessThan(math.abs(table.Disc.Rate)));
			Assert.That(rig.Ball().Position.z, Is.EqualTo(25 + height).Within(0.01f));
		}

		// BumperGroup::Part with a 40 ms pulse, g.z = -9.7155 m/s².
		[TestCase(5, 0.000222674, 0.150006231)]
		[TestCase(10, 0.001883928, 0.534627198)]
		[TestCase(15, 0.005768438, 1.047753056)]
		[TestCase(20, 0.009516765, -0.097752583)]
		[TestCase(40, 0.010, 0)]
		[TestCase(60, 0.009019906, -0.163181907)]
		[TestCase(90, 0.000216883, 0.158893248)]
		public void RingPulseMatchesFork(int ms, double drop, double speed)
		{
			var jet = new UnifiedBumper();
			jet.Build(0.03175);
			jet.Fire();
			for (var i = 0; i < ms; i++) {
				var left = 0.1f;
				while (left > 1e-7f) {
					var step = left;
					jet.LimitStep(ref step);
					jet.FreeRing(step * 0.01, -9.7155);
					left -= step;
				}
			}
			TestContext.WriteLine($"ring {ms} {jet.Drop} {jet.Rate} {jet.Current}");
			Assert.That(jet.Drop, Is.EqualTo(drop).Within(0.000001));
			Assert.That(jet.Rate, Is.EqualTo(speed).Within(0.0005));
		}

		[TestCase(true)]
		[TestCase(false)]
		public void BumperSkirtClosesBeforeRingStrikes(bool wired)
		{
			using var rig = new Rig(bumper: wired);
			rig.Put(new float3(85, 0, 25), new float3(-18, 0, 0));
			var closed = false;
			for (var i = 1; i <= 65; i++) {
				rig.Run(1);
				var jet = rig.Context.BumperStates.Ref[8].Jet;
				closed |= jet.Closed;

				if (!wired) Assert.That(jet.Current, Is.Zero);
			}
			Assert.That(closed, Is.True);
			Assert.That(rig.Context.BumperStates.Ref[8].Jet.Closed, Is.False);
			// C++ Group::Step with a 7.5 µs ceiling and both bumper profiles.
			Assert.That(rig.Ball().Velocity.x, Is.EqualTo(wired ? 10.56f : 5.5688f).Within(0.5f));
			Assert.That(rig.Ball().Position.x, Is.EqualTo(wired ? 114.28f : 96.194f).Within(2f));
		}

		[Test]
		public void OppositeBallsShareOneSkirt()
		{
			using var rig = new Rig(bumper: true);
			rig.Put(new float3(0, 85, 25), new float3(0, -18, 0));
			rig.Put(new float3(0, -85, 25), new float3(0, 18, 0), 2);
			rig.Run(16);
			var jet = rig.Context.BumperStates.Ref[8].Jet;
			Assert.That(math.length(jet.Tilt), Is.LessThan(1e-6));
			Assert.That(jet.Current, Is.Zero);
			Assert.That(rig.Ball().Velocity.y, Is.EqualTo(-rig.Ball(2).Velocity.y).Within(0.001f));
		}

		[Test]
		public void OneWayGateBlocksOnlyReverseTravel()
		{
			foreach (var direction in new[] { 1, -1 }) {
				using var rig = new Rig(spinner: false);
				rig.Put(new float3(0, direction * 35, 25), new float3(0, -direction * 25, 0));
				rig.Run(12);
				var motion = rig.Context.GateStates.Ref[7].Movement;
				TestContext.WriteLine($"gate {direction} {rig.Ball().Velocity} {motion.Angle} {motion.AngleSpeed}");
				Assert.That(rig.Ball().Velocity.y, Is.Negative);
				Assert.That(math.abs(rig.Ball().Velocity.x), Is.LessThan(0.01));
				if (direction == 1) Assert.That(motion.Angle, Is.Positive);
				else Assert.That(motion.Angle, Is.Zero);
			}
		}

		[TestCase(1)]
		[TestCase(-1)]
		public void SpinnerTakesMomentumInBothDirections(int direction)
		{
			using var rig = new Rig(spinner: true);
			rig.Put(new float3(0, -direction * 35, 25), new float3(0, direction * 25, 0));
			rig.Run(12);
			var motion = rig.Context.SpinnerStates.Ref[7].Movement;
			TestContext.WriteLine($"spinner {direction} {rig.Ball().Velocity} {motion.Angle} {motion.AngleSpeed}");
			Assert.That(motion.AngleSpeed * direction, Is.Positive);
			Assert.That(rig.Ball().Velocity.y * direction, Is.InRange(1f, 24.999f));
		}

		[TestCase(true)]
		[TestCase(false)]
		public void SecondFirePreservesReleaseInProgress(bool automatic)
		{
			using var rig = new Rig(rod: true);
			var rod = rig.Context.PlungerStates.Ref[5];
			rod.Static.IsAutoPlunger = automatic;
			rod.Static.RestPosition = 0.5f;
			PlungerCommands.Fire(1f, ref rod, true);
			rig.Context.PlungerStates.Ref[5] = rod;
			rig.Run(5);
			rod = rig.Context.PlungerStates.Ref[5];
			var before = rod.Movement;
			Assert.That(before.Speed, Is.Not.Zero);
			rod.Velocity.PullForce = 5;
			PlungerCommands.Fire(1f, ref rod, true);
			Assert.That(rod.Velocity.PullForce, Is.Zero);
			Assert.That(rod.Movement.FireTimer, Is.EqualTo(before.FireTimer));
			Assert.That(rod.Movement.Position, Is.EqualTo(before.Position));
			Assert.That(rod.Movement.Speed, Is.EqualTo(before.Speed));
			PlungerCommands.Fire(1f, ref rod, false);
			Assert.That(rod.Movement.FireTimer, Is.EqualTo(PlungerCommands.ReleaseTicks));
		}

		[Test]
		public void AutomaticForkDrivesThroughBothTines()
		{
			using var rig = new Rig(rod: true);
			rig.Put(new float3(0, -121, 25));
			var rod = rig.Context.PlungerStates.Ref[5];
			rod.Static.IsAutoPlunger = true;
			PlungerCommands.Fire(1, ref rod.Velocity, ref rod.Movement, in rod.Static);
			rig.Context.PlungerStates.Ref[5] = rod;
			rig.Run(25);
			var v = rig.Ball().Velocity;
			TestContext.WriteLine($"fork launch {v}");
			Assert.That(math.abs(v.x), Is.LessThan(0.01));
			Assert.That(-v.y, Is.InRange(5f, 100f));
			Assert.That(rig.Context.PlungerStates.Ref[5].Movement.AutoPowered, Is.False);
		}

		[TestCase(5, 0.0056160921, 2.2405930859)]
		[TestCase(10, 0.0222893236, 4.4113503684)]
		[TestCase(15, 0.0212827345, -1.5186582186)]
		[TestCase(30, 0.0015112748, 0.5748785292)]
		public void AutomaticCarriageMatchesAutoPlunger(int ticks, double distance, double speed)
		{
			using var rig = new Rig(rod: true);
			var rod = rig.Context.PlungerStates.Ref[5];
			rod.Static.IsAutoPlunger = true;
			rod.Static.RestPosition = 0.5f;
			PlungerCommands.Fire(1, ref rod.Velocity, ref rod.Movement, in rod.Static);
			rig.Context.PlungerStates.Ref[5] = rod;
			rig.Run(ticks);
			var m = rig.Context.PlungerStates.Ref[5].Movement;
			Assert.That((-60 - m.Position) * UnifiedContactLaw.Length, Is.EqualTo(distance).Within(0.00005));
			Assert.That(-m.Speed * UnifiedContactLaw.Speed, Is.EqualTo(speed).Within(0.01));
		}

		[Test]
		public void AutomaticCarriageReportsThePhysicalForwardStop()
		{
			using var rig = new Rig(rod: true);
			var rod = rig.Context.PlungerStates.Ref[5];
			rod.Static.IsAutoPlunger = true;
			rod.Static.RestPosition = 0.5f;
			PlungerCommands.Fire(1, ref rod.Velocity, ref rod.Movement, in rod.Static);
			rig.Context.PlungerStates.Ref[5] = rod;
			rig.Run(16);
			var hits = 0;
			while (rig.Context.EventQueue.Ref.TryDequeue(out var e))
				if (e.EventId == EventId.LimitEventsEos && e.ItemId == 5) hits++;
			Assert.That(hits, Is.EqualTo(1));
		}

		[Test]
		public void RodBoreRemembersSlidingAndReleasesAtRest()
		{
			var pin = default(UnifiedPin);
			var first = pin.Evaluate(0.0002, 0.0002, 1, out var moving, out var slope);
			Assert.That(first, Is.EqualTo(-1.7).Within(1e-10));
			Assert.That(slope, Is.Zero);
			Assert.That(moving.Sliding);
			Assert.That(moving.Evaluate(0.0002, 0.0002, 1, out _, out _), Is.EqualTo(-1.445).Within(1e-10));
			Assert.That(moving.Evaluate(0, 0.0002, 0, out var clear, out _), Is.Zero);
			Assert.That(clear.Stretch, Is.Zero);
		}

		[TestCase(0.02, 10, 0.0115408654, -1.6368547447)]
		[TestCase(0.02, 20, -0.0075227681, -0.7967811472)]
		[TestCase(0.02, 30, 0.0055901329, 1.6870801215)]
		[TestCase(0.05, 10, 0.0381198449, -2.2986680634)]
		[TestCase(0.05, 20, 0.0063529521, -3.9066430886)]
		[TestCase(0.05, 30, 0.0039951797, 2.2295063545)]
		public void RodMatchesPlungerRodRelease(double pull, int ticks, double position, double speed)
		{
			// Group::Step, PlungerRod::Part, 0.2 ms ceiling, g = 9.7155 m/s².
			using var rig = new Rig(rod: true);
			var rod = rig.Context.PlungerStates.Ref[5];
			var start = rod.Static.RestPosition + (float)(pull / (UnifiedContactLaw.Length * rod.Static.FrameLen));
			PlungerCommands.Fire(start, ref rod.Velocity, ref rod.Movement, in rod.Static);
			rig.Context.PlungerStates.Ref[5] = rod;
			rig.Run(ticks);
			var m = rig.Context.PlungerStates.Ref[5].Movement;
			var x = (m.Position + 96) * UnifiedContactLaw.Length;
			var v = m.Speed * UnifiedContactLaw.Speed;
			TestContext.WriteLine($"rod trace {pull} {ticks} {x} {v}");
			Assert.That(x, Is.EqualTo(position).Within(0.0001));
			Assert.That(v, Is.EqualTo(speed).Within(0.02));
		}

		[Test]
		public void RodSpringTransfersMoreMomentumAtFullPull()
		{
			var last = 0f;
			foreach (var pull in new[] { 0.5f, 1f }) {
				using var rig = new Rig(rod: true);
				rig.Put(new float3(0, -121, 25));
				var rod = rig.Context.PlungerStates.Ref[5];
				PlungerCommands.Fire(pull, ref rod.Velocity, ref rod.Movement, in rod.Static);
				rig.Context.PlungerStates.Ref[5] = rod;
				rig.Run(50);
				var speed = -rig.Ball().Velocity.y;
				var motion = rig.Context.PlungerStates.Ref[5].Movement;
				TestContext.WriteLine($"pull={pull} speed={speed} hits={motion.BallContactCount}");
				Assert.That(motion.BallContactCount, Is.EqualTo(1));
				Assert.That(speed, Is.GreaterThan(last + 5f).And.LessThan(120f));
				last = speed;
			}
		}

		[Test]
		public void TwoBallsShareOneTargetBlade()
		{
			using var rig = new Rig(gravity: 0, floor: false, blade: true);
			rig.Put(new float3(25, 30, 25), new float3(-60, 0, 0));
			rig.Put(new float3(25, -30, 25), new float3(-60, 0, 0), 2);
			rig.Run(15);
			var x = rig.Context.HitTargetStates.Ref[4].Blade.Position / UnifiedContactLaw.Length;
			Assert.That(x, Is.EqualTo(72.3905471).Within(0.05));
			Assert.That(rig.Ball().Velocity.x, Is.EqualTo(-26.2909729).Within(0.05));
			Assert.That(rig.Ball(2).Velocity.x, Is.EqualTo(rig.Ball().Velocity.x).Within(0.001));
			rig.Run(35);
			Assert.That(rig.Ball(2).Velocity.x, Is.EqualTo(59.9999723).Within(0.05));
		}

		[TestCase(5, 4.74366382, 4.99998179)]
		[TestCase(20, 18.9778831, 19.9999634)]
		[TestCase(60, 56.9386977, 59.9999365)]
		[TestCase(100, 94.9008063, 99.9999178)]
		public void StandupMatchesBladeTravelAndReturn(double speed, double travel, double rebound)
		{
			using var rig = new Rig(gravity: 0, floor: false, blade: true);
			rig.Put(new float3(25, 0, 25), new float3((float)-speed, 0, 0));
			rig.Run(15);
			var x = rig.Context.HitTargetStates.Ref[4].Blade.Position / UnifiedContactLaw.Length;
			rig.Run(25);
			TestContext.WriteLine($"blade {speed} x={x} v={rig.Ball().Velocity.x} end={rig.Context.HitTargetStates.Ref[4].Blade.Position}");
			Assert.That(x, Is.EqualTo(travel).Within(0.05));
			Assert.That(rig.Ball().Velocity.x, Is.EqualTo(rebound).Within(0.05));
			Assert.That(rig.Context.HitTargetStates.Ref[4].Blade.Position, Is.Zero);
		}

		[Test]
		public void DropStaysSolidInTransitAndRaisesAfterDelay()
		{
			using var rig = new Rig(gravity: 0, floor: false, drop: true);
			rig.Put(new float3(29, 0, 25), new float3(-100, 0, 0));
			rig.Run(4);
			Assert.That(rig.Context.DropTargetStates.Ref[4].Animation.ZOffset, Is.InRange(-20f, -14f));
			rig.Put(new float3(29, 0, 25), new float3(-100, 0, 0));
			rig.Run(2);
			Assert.That(rig.Ball().Velocity.x, Is.GreaterThan(0));
			rig.Run(15);
			var t = rig.Context.DropTargetStates.Ref[4];
			Assert.That(t.Animation.IsDropped, Is.True);
			Assert.That(t.Animation.ZOffset, Is.EqualTo(-100));
			t.Animation.MoveAnimation = true;
			t.Animation.TimeStamp = rig.Context.PhysicsEnv.TimeMsec + 1;
			rig.Context.DropTargetStates.Ref[4] = t;
			rig.Put(new float3(29, 0, 25), new float3(-100, 0, 0));
			rig.Run(3);
			Assert.That(rig.Ball().Velocity.x, Is.EqualTo(-100).Within(0.001));
			Assert.That(rig.Context.DropTargetStates.Ref[4].Animation.ZOffset, Is.EqualTo(-100));
			rig.Run(20);
			Assert.That(rig.Context.DropTargetStates.Ref[4].Animation.IsDropped, Is.False);
			var dropped = 0;
			var raised = 0;
			while (rig.Context.EventQueue.Ref.TryDequeue(out var e)) {
				if (e.EventId == EventId.TargetEventsDropped) dropped++;
				if (e.EventId == EventId.TargetEventsRaised) raised++;
			}
			Assert.That(dropped, Is.EqualTo(1));
			Assert.That(raised, Is.EqualTo(1));
		}

		[Test]
		public void FastTriangleHitAlsoTripsTarget()
		{
			using var rig = new Rig(gravity: 0, target: true);
			rig.Put(new float3(29, 0, 25), new float3(-100, 0, 0));
			rig.Run(3);
			var hits = 0;
			while (rig.Context.EventQueue.Ref.TryDequeue(out var e)) {
				if (e.ItemId == 4 && e.EventId == EventId.HitEventsHit) hits++;
			}
			Assert.That(hits, Is.EqualTo(1));
			Assert.That(rig.Ball().Velocity.x, Is.InRange(1f, 99.99f));
			Assert.That(rig.Ball().Position.x, Is.GreaterThan(25));
		}

		[Test]
		public void BallLandsOnPlasticTop()
		{
			using var rig = new Rig(gravity: 0, bat: 1);
			rig.Put(new float3(0, -90, 76), new float3(0, 0, -20));
			rig.Run(3);
			Assert.That(rig.Ball().Velocity.z, Is.InRange(1f, 19.99f));
			Assert.That(rig.Ball().Position.z, Is.GreaterThan(75));
		}

		[Test]
		public void GlassIsAtTheAuthoredHeight()
		{
			using var rig = new Rig(gravity: 0);
			rig.Put(new float3(0, 0, 471), new float3(0, 0, 80));
			rig.Run(3);
			Assert.That(rig.Ball().Velocity.z, Is.InRange(-80f, -1f));
		}

		[Test]
		public void StackSharesLoadWithPlayfield()
		{
			using var rig = new Rig();
			rig.Put(new float3(0, 0, 25));
			rig.Put(new float3(0, 0, 75), id: 2);
			rig.Run(1000);
			for (int id = 1; id <= 2; id++) {
				var ball = rig.Ball(id);
				Assert.That(ball.Position.z, Is.EqualTo(id * 50 - 25).Within(0.05));
				Assert.That(math.length(ball.Velocity), Is.LessThan(0.05));
			}
		}

		[Test]
		public void SpawnOverlapDoesNotCreateEnergy()
		{
			using var rig = new Rig(gravity: 0);
			rig.Put(new float3(0, 0, 18));
			rig.Run(10);
			Assert.That(math.length(rig.Ball().Velocity), Is.Zero);
		}

		[TestCase(false, 99.01f)]
		[TestCase(true, 99.10f)]
		public void FreeFallUsesExactlyOneGravityStep(bool unified, float expected)
		{
			using var rig = new Rig(unified, floor: false);
			rig.Put(new float3(0, 0, 100));
			rig.Run(10);
			Assert.That(rig.Ball().Velocity.z, Is.EqualTo(-1.8f).Within(0.0001));
			Assert.That(rig.Ball().Position.z, Is.EqualTo(expected).Within(0.001));
		}

		[Test]
		public void SlidingBallRollsWithoutGainingEnergy()
		{
			using var rig = new Rig();
			rig.Put(new float3(0, 0, 25), new float3(8, 0, 0));
			rig.Run(350);
			var ball = rig.Ball();
			var spin = ball.AngularMomentum / ball.Inertia;
			var energy = math.lengthsq(ball.Velocity) + ball.Inertia * math.lengthsq(spin);
			Assert.That(energy, Is.LessThan(64));
			Assert.That(ball.Velocity.x, Is.InRange(4f, 6f));
			Assert.That(math.abs(ball.Velocity.x - spin.y * ball.Radius), Is.LessThan(0.1f));
		}

		[Test]
		public void TouchingBallsAreIndependentOfInsertionOrder()
		{
			using var first = new Rig();
			using var second = new Rig();
			for (var i = 1; i <= 3; i++) {
				first.Put(new float3(50 * i, 0, 25), new float3(i == 1 ? 20 : 0, 0, 0), i);
				second.Put(new float3(50 * (4 - i), 0, 25), new float3(i == 3 ? 20 : 0, 0, 0), 4 - i);
			}
			first.Run(10);
			second.Run(10);
			for (var i = 1; i <= 3; i++) {
				Assert.That(first.Ball(i).Position, Is.EqualTo(second.Ball(i).Position));
				Assert.That(first.Ball(i).Velocity, Is.EqualTo(second.Ball(i).Velocity));
			}
			Assert.That(first.Ball(3).Velocity.x, Is.InRange(10f, 20f));
		}

		[Test]
		public void SupportAndTwist()
		{
			using var rig = new Rig();
			rig.Put(new float3(0, 0, 25), spin: 50);
			rig.Run(1000);
			var ball = rig.Ball();
			TestContext.WriteLine($"z={ball.Position.z}, vz={ball.Velocity.z}, momentum={ball.AngularMomentum.z}");
			Assert.That(ball.Position.z, Is.EqualTo(25).Within(0.01));
			Assert.That(math.abs(ball.Velocity.z), Is.LessThan(0.02));
			Assert.That(ball.AngularMomentum.z, Is.InRange(0f, 49.99f));
		}

		[Test]
		public void RetainedSweepRespectsReenabledCollider()
		{
			using var rig = new Rig(gravity: 0, floor: false, backstop: true);
			rig.Context.DisabledCollisionItems.Ref.Add(99);
			rig.Put(new float3(-25.6f, 0, 25));
			rig.Run(1);
			Assert.That(rig.Context.PhysicsCycle.Counters.Point, Is.Zero);
			rig.Context.DisabledCollisionItems.Ref.Remove(99);
			rig.Put(new float3(-25.6f, 0, 25), new float3(-2, 0, 0));
			rig.Run(1);
			Assert.That(rig.Context.PhysicsCycle.Counters.Point, Is.Positive);
			Assert.That(rig.Ball().Velocity.x, Is.Positive);
		}

		[Test]
		public void ReboundFindsPointOutsideOriginalSweep()
		{
			using var rig = new Rig(gravity: 0, floor: false, backstop: true);
			rig.Put(new float3(-25, 0, 25), new float3(25, 0, 0));
			rig.Put(new float3(25, 0, 25), new float3(-25, 0, 0), 2);
			rig.Run(1);
			Assert.That(rig.Context.PhysicsCycle.Counters.Point, Is.Positive);
			Assert.That(rig.Ball().Velocity.x, Is.GreaterThan(-20));
		}

		[Test]
		public void FirstStationaryStepAtPeakCompressionStillResolvesRebound()
		{
			using var rig = new Rig(gravity: 0, floor: false, guided: true);
			// Establish the unloaded contact before placing it at peak compression.
			// Initial overlap on spawn deliberately stores no elastic energy.
			rig.Put(new float3(0, 31, 25));
			rig.Run(1);
			rig.Put(new float3(0, 30.8f, 25));
			rig.Run(1);
			Assert.That(rig.Context.PhysicsCycle.Counters.Iterations, Is.GreaterThan(1));
			Assert.That(rig.Ball().Velocity.y, Is.Positive);
		}

		[Test]
		public void PairImpactRecordsOneFloorSamplePerBallPerTick()
		{
			using var rig = new Rig();
			rig.Context.Rolling.RegisterBall(1, 1);
			rig.Context.Rolling.RegisterBall(2, 1);
			rig.Put(new float3(-25, 0, 25), new float3(25, 0, 0));
			rig.Put(new float3(25, 0, 25), new float3(-25, 0, 0), 2);
			rig.Run(1);
			Assert.That(rig.Context.PhysicsCycle.Counters.Iterations, Is.GreaterThan(1));
			for (var id = 1; id <= 2; id++) Assert.That(rig.Context.Rolling.Balls[id].History.Length, Is.EqualTo(1));
		}

		[Test]
		public void PairExchangesMomentumOnce()
		{
			using var rig = new Rig(gravity: 0, floor: false);
			rig.Put(new float3(-26, 0, 25), new float3(20, 0, 0));
			rig.Put(new float3(26, 0, 25), id: 2);
			rig.Run(5);
			var a = rig.Ball().Velocity.x;
			var b = rig.Ball(2).Velocity.x;
			TestContext.WriteLine($"v1={a}, v2={b}");
			Assert.That(a + b, Is.EqualTo(20).Within(0.001));
			Assert.That(b, Is.InRange(18f, 20f));
		}

		[Test]
		public void FallingBallReboundsWithLoss()
		{
			using var rig = new Rig(gravity: 0);
			rig.Put(new float3(0, 0, 30), new float3(0, 0, -20));
			rig.Run(6);
			TestContext.WriteLine($"v={rig.Ball().Velocity.z}");
			Assert.That(rig.Ball().Velocity.z, Is.InRange(7f, 17f));
		}

		// Reference points from CoilModel::OverLoop and ContactLaw::Law in
		// vpinball-unified-physics 8606d0735, compiled with the default material rows.
		[Test]
		public void WindingMatchesReferenceOverMove()
		{
			var current = 6.0;
			var force = UnifiedFlipper.OverLoop(1.25, 0.05, 0.0012, 0.00015, 28, ref current, 0.0002);
			Assert.That(current, Is.EqualTo(9.0412095423952).Within(1e-10));
			Assert.That(force, Is.EqualTo(1.4357046073933).Within(1e-10));
		}

		[TestCase(0.00001, 5.2260106014456e-08, 0.0130675022286695)]
		[TestCase(0.0008, 0.00431354713320793, 17.2583025862472)]
		[TestCase(0.001, 0.0091862998341526, 33.1249747745292)]
		[TestCase(0.0025, 2.11142505819125, 9783.86387581659)]
		public void BatRubberMatchesReference(double depth, double energy, double force)
		{
			var law = UnifiedContactLaw.Create(ItemType.Flipper, 25 * UnifiedContactLaw.Length);
			Assert.That(law.Energy(depth), Is.EqualTo(energy).Within(energy * 1e-10));
			Assert.That(law.Force(depth), Is.EqualTo(force).Within(force * 1e-10));
		}

		[Test]
		public void CarryReturnsFalseWhenBandModeChanges()
		{
			var law = UnifiedContactLaw.Create(ItemType.Rubber, 25 * UnifiedContactLaw.Length);
			var prevBand = new UnifiedContact { BandIndex = 1, LoadImpulse = 0.01, Normal = new double3(0, 1, 0), Law = law };
			var nextSolid = new UnifiedContact { BandIndex = 0, Normal = new double3(0, 1, 0) };
			Assert.That(nextSolid.Carry(in prevBand), Is.False);
			Assert.That(nextSolid.Continuing, Is.True);
			Assert.That(nextSolid.Law.Hertz, Is.Zero);

			var prevSolid = new UnifiedContact { BandIndex = 0, LoadImpulse = 0.01, Normal = new double3(0, 1, 0), Law = law };
			var nextBand = new UnifiedContact { BandIndex = 1, Normal = new double3(0, 1, 0) };
			Assert.That(nextBand.Carry(in prevSolid), Is.False);
			Assert.That(nextBand.Continuing, Is.True);

			var sameSolid = new UnifiedContact { BandIndex = 0, Normal = new double3(0, 1, 0) };
			Assert.That(sameSolid.Carry(in prevSolid), Is.True);
			Assert.That(sameSolid.Law.Hertz, Is.EqualTo(law.Hertz));
		}

		[Test]
		public void NormalLoadOnlyAndTangentLoadMatchFullLoad()
		{
			var r = 25 * UnifiedContactLaw.Length;
			var sqrtMass = math.sqrt(UnifiedContactLaw.Mass);
			var laws = new[] {
				UnifiedContactLaw.Create(ItemType.Playfield, r, 0.23),
				UnifiedContactLaw.Create(ItemType.Ball, r * 0.5),
				UnifiedContactLaw.Create(ItemType.Flipper, r),
				UnifiedContactLaw.Create(ItemType.Primitive, r),
				UnifiedContactLaw.Hinge(r, 1e-6, 5e-7),
			};
			var cases = new[] {
				(1e-5, 1e-5 + 1e-12, 1e-3), // short move
				(1e-5, 1.8e-5, 1e-4),       // long compression
				(2e-5, 1.2e-5, 1e-4),       // long unloading
				(0.0, 5e-6, 1e-4),          // fresh entry
			};
			foreach (var law in laws) {
				foreach (var (start, end, h) in cases) {
					var sFull = new UnifiedContactLaw.Start(in law, start);
					var full = law.Load(ref sFull, start, end, sqrtMass, h);
					var sLazy = default(UnifiedContactLaw.Start);
					var nOnly = law.NormalLoadOnly(ref sLazy, start, end, sqrtMass, h, out var dnOnly);
					Assert.That(nOnly, Is.EqualTo(full.Normal).Within(1e-10 * math.max(1, full.Normal)));
					Assert.That(dnOnly, Is.EqualTo(full.Slope).Within(1e-9 * math.max(1, math.abs(full.Slope))));
					if (full.Normal > 0) {
						law.TangentLoad(ref sLazy, start, end, nOnly, out var mean, out var patch, out var rolling);
						Assert.That(math.length(mean - full.Mean), Is.LessThan(1e-12 * math.max(1, math.length(full.Mean))));
						Assert.That(patch, Is.EqualTo(full.Radius).Within(1e-12 * math.max(1, full.Radius)));
						Assert.That(rolling, Is.EqualTo(full.Rolling).Within(1e-12));
					}
				}
			}
		}

		[Test]
		public void RollingObserveAccumulateMatchesPerBallPath()
		{
			using var rig = new Rig(unified: true);
			for (var i = 1; i <= 3; i++) {
				rig.Put(new float3(i * 120, 200, 25), new float3(8 * i, 5, 0), id: i);
				rig.Context.Rolling.RegisterBall(i, 1);
			}
			ref var state = ref rig.Context.UpdateState();
			var contacts = new NativeList<ContactBufferElement>(4, Allocator.Temp);
			var candAcc = new NativeList<RollingCandidate>(8, Allocator.Temp);
			var owners = new NativeList<int>(8, Allocator.Temp);
			var candRef = new NativeList<RollingCandidate>(8, Allocator.Temp);
			try {
				for (var id = 1; id <= 3; id++) {
					var evt = new CollisionEventData { HitNormal = new float3(0, 0, 1), HitDistance = 0f, IsContact = true };
					evt.SetCollider(0, false);
					contacts.Add(new ContactBufferElement(id, evt));
				}
				RollingPhysics.Observe(ref state, ref contacts, ref candAcc, 0.05f, 0.001, owners, finish: false);
				RollingPhysics.Observe(ref state, ref contacts, ref candAcc, 0.05f, 0.002, owners, finish: true);
				var accBalls = new RollingBallState[3];
				for (var i = 0; i < 3; i++) accBalls[i] = state.Rolling.Balls[i + 1];

				for (var id = 1; id <= 3; id++) state.Rolling.Balls[id] = new RollingBallState { BallId = id, Generation = 1 };
				RollingPhysics.Observe(ref state, ref contacts, ref candRef, 0.1f, 0.002, default, finish: true);
				for (var i = 0; i < 3; i++) {
					var refBall = state.Rolling.Balls[i + 1];
					Assert.That(accBalls[i].Supported, Is.EqualTo(refBall.Supported));
					Assert.That(accBalls[i].Surface, Is.EqualTo(refBall.Surface));
					Assert.That(accBalls[i].Speed, Is.EqualTo(refBall.Speed).Within(1e-4f));
				}
			} finally {
				contacts.Dispose();
				candAcc.Dispose();
				owners.Dispose();
				candRef.Dispose();
			}
		}

		[Test]
		public void BumperFastPathsMatchReferenceSolvers()
		{
			// 1. FreeRing fast paths (pinned top/bottom, unpowered closed-form, large-h fallback) vs reference loop
			var ringCases = new (double drop, double rate, double current, bool fire, double h, double g)[] {
				(0, 0, 0, true, 1e-5, 9.81),
				(0, 0, 0.5, false, 2e-4, 9.81),
				(UnifiedBumper.Stroke, 0, 7.4290262669143008, true, 1e-4, 9.81),
				(UnifiedBumper.Stroke, 0, 5.0, true, 2e-4, -20.0),
				(UnifiedBumper.Stroke, 0, 4.0, false, 2e-4, 9.81),
				(UnifiedBumper.Stroke, 0, 1.0, false, 0.01, 9.81), // large h exercises u > 1 fallback
				(0.004, -1.2, 0, false, 2e-4, 9.81), // unpowered closed-form
				(0.004, 1.5, 3.2, true, 1.5e-4, 9.81), // mid-stroke powered
			};
			foreach (var (drop, rate, cur, fire, h, g) in ringCases) {
				var fast = new UnifiedBumper();
				fast.Build(45 * UnifiedContactLaw.Length);
				if (fire) fast.Fire();
				fast.Drop = drop;
				fast.Rate = rate;
				fast.Current = cur;
				var reference = fast;

				fast.FreeRing(h, g);

				var end = reference.Rate;
				for (var i = 0; i < 10; i++) {
					var imp = reference.RingImpulse(end, h, g, out var c, out var t);
					if (reference.Rate == 0 && (reference.Drop == 0 && imp <= 0 || reference.Drop == UnifiedBumper.Stroke && imp >= 0)) {
						reference.AcceptRing(0, c, h, g);
						break;
					}
					var res = UnifiedBumper.RingMass * (reference.Rate - end) + imp;
					if (math.abs(res) <= 1e-13 || i == 9) {
						reference.AcceptRing(end, c, h, g);
						break;
					}
					end += res / (UnifiedBumper.RingMass + t);
				}

				Assert.That(fast.Drop, Is.EqualTo(reference.Drop).Within(1e-13));
				Assert.That(fast.Rate, Is.EqualTo(reference.Rate).Within(1e-12));
				Assert.That(fast.Current, Is.EqualTo(reference.Current).Within(1e-12));
			}

			// 2. FreeTilt 1D radial solve & iter-0 unroll vs 2D TiltImpulse + inverse, and needTangent=false
			foreach (var radius in new[] { 25 * UnifiedContactLaw.Length, 45 * UnifiedContactLaw.Length, 70 * UnifiedContactLaw.Length }) {
				var limit = math.asin(0.00318 / math.max(0.004, radius - 0.00025));
				var tilts = new[] {
					new double2(1e-9, 0),
					new double2(0.4 * limit, -0.3 * limit),
					new double2(limit, 0),
					new double2(0.8 * limit, 0.8 * limit), // > _limit
				};
				foreach (var tilt in tilts) {
					var fast = new UnifiedBumper();
					fast.Build(radius);
					fast.Tilt = tilt;
					var reference = fast;

					var impTrue = fast.TiltImpulse(new double2(0.5, -0.3), 2e-4, out _, needTangent: true);
					var impFalse = fast.TiltImpulse(new double2(0.5, -0.3), 2e-4, out _, needTangent: false);
					Assert.That(math.length(impTrue - impFalse), Is.LessThan(1e-14));

					fast.FreeTilt(2e-4);
					var end = double2.zero;
					for (var i = 0; i < 6; i++) {
						var res = reference.TiltImpulse(end, 2e-4, out var k);
						if (math.lengthsq(res) < 1e-32) break;
						end += math.mul(math.inverse(k), res);
					}
					reference.AcceptTilt(end, 2e-4);
					Assert.That(math.length(fast.Tilt - reference.Tilt), Is.LessThan(1e-14));
				}
			}

			// 3. ProbeRing / ProbeSkirt geometry (on-axis, inner lip, rim, tilted skirt, non-standard radius)
			var probeJet = new UnifiedBumper();
			var nonStdRadius = 55 * UnifiedContactLaw.Length;
			probeJet.Build(nonStdRadius);
			probeJet.Tilt = new double2(0.04, -0.02);
			var ball = new BallState { Id = 1, Radius = 25f, Position = new float3(0, 0, 25f), Velocity = new float3(0, 0, -5f) };
			var pos0 = new double3(0, 0, 25 * UnifiedContactLaw.Length);
			probeJet.ProbeRing(pos0, (double3)ball.Velocity, 25 * UnifiedContactLaw.Length, 0, new double2(1, 0), out var hitAxis);
			Assert.That(math.all(math.isfinite(hitAxis.Normal)), Is.True);
			probeJet.ProbeSkirt(pos0, (double3)ball.Velocity, 25 * UnifiedContactLaw.Length, 0, new double2(1, 0), out var hitSkirtAxis);
			Assert.That(math.all(math.isfinite(hitSkirtAxis.Normal)), Is.True);
			var cRing = new UnifiedContact { A = 0, B = -1, BallId = 1 };
			probeJet.FinishRing(25 * UnifiedContactLaw.Length, in hitAxis, ref cRing);
			Assert.That(cRing.Ring && cRing.Law.Hertz > 0, Is.True);
			var cSkirt = new UnifiedContact { A = 0, B = -1, BallId = 1 };
			probeJet.FinishSkirt(pos0, 25 * UnifiedContactLaw.Length, in hitSkirtAxis, ref cSkirt);
			Assert.That(cSkirt.Skirt && cSkirt.Law.Hertz > 0 && cSkirt.InverseDriveMass > 0, Is.True);

			// 4. Multi-bumper cycle exercising shared StopCache and mid-tick MovingJets entry-index insertion
			using var rig = new Rig(unified: true, bumper: true);
			var bExtra = new BumperState { IsSwitchWiredToCoil = true };
			bExtra.Jet.Build(45 * UnifiedContactLaw.Length);
			bExtra.Jet.Fire();
			rig.Context.BumperStates.Ref[10] = bExtra;
			rig.Put(new float3(-90, 0, 25), new float3(20, 0, 0), id: 1);
			rig.Run(60);
			Assert.That(rig.Context.BumperStates.Ref[10].Jet.Drop, Is.GreaterThan(0));
			Assert.That(rig.Context.BumperStates.Ref[8].Jet.Moving || rig.Ball().Velocity.x < 0, Is.True);
		}

		[Test]
		public void HingeAdvanceAndSampleMatchReference()
		{
			// 1. Compare UnifiedHinge.Advance & Evaluate (fast sliding bound, Halley cbrt, SinCosSinc,
			// resting-at-stop early-out) against an independent reference using UnifiedPin.Evaluate directly.
			const double wire = 0.0012, density = 7850, plateHeight = 0.03175, plateOffset = 0.006;
			const double linearDensity = density * math.PI * 0.25 * wire * wire;
			const double cam = 0.003, switchForce = 0.02;
			var width = 80 * UnifiedContactLaw.Length;
			var height = 60 * UnifiedContactLaw.Length;
			var axis = new float3(1, 0, 0);
			var front = new float3(0, 1, 0);

			// Verify precomputed K scale constants against UnifiedPin.PrepareBase
			UnifiedPin.PrepareBase(1.0, out var kHingeRef, out _, out _, 1.0, wire / 2, 0.3);
			UnifiedPin.PrepareBase(1.0, out var kWireRef, out _, out _, 1.0, 0.0005, 0.3);
			Assert.That(kHingeRef, Is.EqualTo(1.0801257904265522).Within(1e-12));
			Assert.That(kWireRef, Is.EqualTo(0.70585922535762846).Within(1e-12));

			var cases = new (bool spinner, float angle, float rate, float min, float max, float dt, double3 g)[] {
				(true, 0.2f, 0.45f, 0f, 0f, 0.02f, new double3(0.4, 1.15, -9.81)),              // fast sliding spinner
				(true, 2.5f, 0.35f, 0f, 0f, 0.02f, new double3(0.4, 1.15, -9.81)),              // spinner in cam region (cos < 0)
				(true, 0.11f, 0f, 0f, 0f, 0.0025f, new double3(0.4, 1.15, -9.81)),              // sticking / slow spinner
				(false, 0f, 0f, 0f, math.PI / 2, 0.02f, new double3(0, -1.15, -9.81)),          // M1: gate resting against min=0 (t0 < 0 -> early return)
				(false, math.PI / 2, 0f, 0f, math.PI / 2, 0.02f, new double3(0, 1.15, 1.15)),   // M1: gate resting against max (t0 > 0, h*|t0| < 0.1*I -> early return)
				(false, 0f, 0f, 0f, math.PI / 2, 0.02f, new double3(0, -500.0, -9.81)),         // M1: high gravity (h*|t0| >= 0.1*Inertia -> must NOT early return)
				(false, 0.4f, 0.18f, -math.PI / 2, math.PI / 2, 0.02f, new double3(0.4, 1.15, -9.81)), // swinging two-way gate
				(false, 0.001f, -0.25f, 0f, math.PI / 2, 0.02f, new double3(0.4, 1.15, -9.81)), // gate hitting min=0 stop & bouncing
			};

			foreach (var (spinner, initAngle, initRate, min, max, dt, g) in cases) {
				using var rigFast = new Rig(unified: true);
				using var rigRef = new Rig(unified: true);
				ref var stFast = ref rigFast.Context.UpdateState();
				ref var stRef = ref rigRef.Context.UpdateState();
				var vpeG = (float3)(g / (UnifiedContactLaw.Speed / 0.01));
				stFast.Env.Gravity = vpeG;
				stRef.Env.Gravity = vpeG;

				var fast = new UnifiedHinge();
				fast.Build(spinner, axis, width, height);

				// Independent physical parameters matching HEAD Build()
				double mass = 0, moment = 0, inertia = 0;
				if (spinner) {
					var m = width * plateHeight * 0.0008 * density;
					mass = m + 0.01 * linearDensity;
					moment = m * plateOffset;
					inertia = m * (plateHeight * plateHeight / 12 + plateOffset * plateOffset);
				} else {
					var depth = math.clamp(height - 25 * UnifiedContactLaw.Length, 0.002, 0.049);
					var x = width / 4;
					void AddW(double len, double a, double b)
					{
						var m = linearDensity * len;
						mass += m;
						moment += m * (a + b) * 0.5;
						inertia += m * (a * a + a * b + b * b) / 3;
					}
					AddW(2 * math.length(new double2(x, depth)), 0, depth);
					AddW(2 * math.length(new double2(x, 0.45 * depth)), depth, depth * 0.55);
				}

				float aFast = initAngle, rFast = initRate;
				float aRef = initAngle, rRef = initRate;
				var pinRef = default(UnifiedPin);
				var gy = math.dot(g, (double3)front);
				var mu = spinner ? 0.1 : 0.3;

				for (var step = 0; step < 8; step++) {
					fast.Advance(ref stFast, 7, ref aFast, ref rFast, min, max, dt, g);

					var start = (double)rRef * 100;
					var h = dt * 0.01;
					var next = start;
					for (var i = 0; i < 8; i++) {
						var omega = 0.5 * (start + next);
						var da = h * omega;
						math.sincos(aRef + 0.5 * da, out var sin, out var cos);
						var sinc = math.abs(da) < 1e-6 ? 1 : math.sin(0.5 * da) / (0.5 * da);
						var torque = moment * (cos * gy + sin * g.z) * sinc;
						var gradient = moment * (sin * gy - cos * g.z);
						if (spinner && cos < 0) {
							torque += switchForce * cam * cos * sin - 0.01 * cam * cam * sin * sin * omega;
							gradient += switchForce * cam * (sin * sin - cos * cos);
						}
						var down = sin * (double3)front - new double3(0, 0, cos);
						var force = mass * g + (moment * omega * omega) * down;
						var load = math.length(force - math.dot(force, (double3)axis) * (double3)axis);
						var friction = pinRef.Evaluate(da, h, load, out var bearing, out var pinSlope, inertia, wire / 2, mu);
						var slope = 0.5 * h * h * (0.5 * gradient + pinSlope);
						var res = inertia * (start - next) + h * (torque + friction);
						if (math.abs(res) < 1e-13 || i == 7) {
							pinRef = bearing;
							break;
						}
						next += res / (inertia + slope);
					}
					aRef += (float)(0.5 * h * (start + next));
					if (spinner && min == max) {
						aRef -= (float)(2 * math.PI * math.floor(aRef / (2 * math.PI)));
					} else if (aRef < min || aRef > max) {
						var high = aRef > max;
						aRef = high ? max : min;
						if (high ? next > 0 : next < 0) {
							var spd = math.abs(next) * 0.005;
							next = math.abs(next) < 0.1 ? 0 : -next * UnifiedPlunger.StopRestitution(spd);
							pinRef = default;
						}
					}
					rRef = (float)(next * 0.01);

					Assert.That(aFast, Is.EqualTo(aRef).Within(1e-6f));
					Assert.That(rFast, Is.EqualTo(rRef).Within(1e-6f));
					// M3: verify _pin state (Stiffness, Stretch, Sliding) directly
					Assert.That(fast.Pin.Sliding, Is.EqualTo(pinRef.Sliding));
					Assert.That(fast.Pin.Stiffness, Is.EqualTo(pinRef.Stiffness).Within(1e-6 * math.max(1, pinRef.Stiffness)));
					Assert.That(fast.Pin.Stretch, Is.EqualTo(pinRef.Stretch).Within(1e-6 * math.max(1e-6, math.abs(pinRef.Stretch))));
				}

				// Verify resting-gate early-out cases stayed exactly pinned at the stop
				if (!spinner && initRate == 0 && math.abs(g.y) < 10) {
					Assert.That(aFast, Is.EqualTo(initAngle));
					Assert.That(rFast, Is.EqualTo(0f));
				}
			}

			// 2. Verify SwitchWire Evaluate() against independent UnifiedPin.Evaluate
			var wireHinge = new UnifiedHinge();
			wireHinge.BuildWire(new float3(1, 0, 0), new float3(0, 1, 0), 0.002, new double2(1e-5, 5e-6), 4e-7, new double2(0.02, 0.01), 0.3);
			var wImp = wireHinge.Evaluate(0.1, 2.0, 1.8, 2e-4, new double3(0, 1.1, -9.81), default, out var wPin, out var wTan);
			Assert.That(math.isfinite(wImp) && math.isfinite(wTan) && wPin.Stiffness > 0, Is.True);

			// 3. L1: Compare PrepareSample + SamplePrepared against exact original Sample() math
			var lineInfo = new ColliderInfo { ItemId = 7, ItemType = ItemType.Gate };
			var line = new LineCollider(new float2(-40, 0), new float2(40, 0), 10, 60, lineInfo);
			static float2 ClosestRef(float2 p, float2 a, float2 b)
			{
				var e = b - a;
				return a + e * math.saturate(math.dot(p - a, e) / math.lengthsq(e));
			}

			var gate = new UnifiedHinge();
			var gAxis = new float3(-1, 0, 0);
			var gFront = new float3(0, -1, 0);
			gate.Build(false, gAxis, 80 * UnifiedContactLaw.Length, 50 * UnifiedContactLaw.Length);
			var gDepthVpu = (float)(math.clamp(50 * UnifiedContactLaw.Length - 25 * UnifiedContactLaw.Length, 0.002, 0.049) / UnifiedContactLaw.Length);
			foreach (var ballPos in new[] { new float3(12, 18, 25), new float3(0, 5, 32), new float3(-35, 10, 45) }) {
				gate.PrepareSample(in line, 0.3f, ballPos, out var pivot, out var delta, out var down, out var uv);
				var refPivot = new float3(0.5f * (line.V1 + line.V2), line.ZHigh);
				var refDelta = ballPos - refPivot;
				math.sincos(0.3f, out var sn, out var cs);
				var refDown = sn * gFront - new float3(0, 0, cs);
				var refUv = new float2(math.dot(refDelta, gAxis), math.dot(refDelta, refDown));
				var hw = 0.5f * math.distance(line.V1, line.V2);
				for (var side = -1; side <= 1; side += 2) {
					gate.SamplePrepared(delta, down, uv, 25f, side, out var gap, out var normal);
					var p = new float2(side * refUv.x, refUv.y);
					var corner = new float2(0.5f * hw, gDepthVpu);
					var a = ClosestRef(p, new float2(hw, 0), corner);
					var b = ClosestRef(p, new float2(0, gDepthVpu * 0.55f), corner);
					var foot = math.distancesq(p, a) < math.distancesq(p, b) ? a : b;
					foot.x *= side;
					var offset = refDelta - foot.x * gAxis - foot.y * refDown;
					var refGap = math.length(offset) - 25f - (float)(wire / 2 / UnifiedContactLaw.Length);
					var refNormal = math.normalizesafe(offset, gFront);
					Assert.That(gap, Is.EqualTo(refGap).Within(1e-5f));
					Assert.That(math.length(normal - refNormal), Is.LessThan(1e-5f));
				}
			}

			var spin = new UnifiedHinge();
			spin.Build(true, axis, 80 * UnifiedContactLaw.Length, 50 * UnifiedContactLaw.Length);
			spin.PrepareSample(in line, 0.5f, new float3(5, 10, 45), out _, out var sDelta, out var sDown, out var sUv);
			spin.SamplePrepared(sDelta, sDown, sUv, 25f, 1, out var sGap, out var sNormal);
			var sFoot = math.clamp(sUv,
				new float2(-40f, (float)((plateOffset - 0.5 * plateHeight) / UnifiedContactLaw.Length)),
				new float2(40f, (float)((plateOffset + 0.5 * plateHeight) / UnifiedContactLaw.Length)));
			var sOff = sDelta - sFoot.x * axis - sFoot.y * sDown;
			Assert.That(sGap, Is.EqualTo(math.length(sOff) - 25f - (float)(0.0004 / UnifiedContactLaw.Length)).Within(1e-5f));
			Assert.That(math.length(sNormal - math.normalizesafe(sOff, front)), Is.LessThan(1e-5f));
		}

		[Test]
		public void DiscClosedFormAndProbeMatchReference()
		{
			// 1. Verify UnifiedDisc.Free closed-form and Evaluate() against an independent 5-iteration
			// reference using UnifiedPin.Spring directly (checking Rate, Speed, RotationAngle & ShaftPin).
			const double friction = 0.02, shaft = 0.003175;
			const double torsion = 79e9 * 0.5 * math.PI * shaft * shaft * shaft * shaft / 0.030;

			var cases = new (float speed, bool motorOn, bool cw, float radius, double h, int steps)[] {
				(0f, true, true, 120f, 1e-3, 30),    // spin-up from rest crossing stick -> slide
				(40f, true, true, 120f, 2e-4, 8),    // spinning motor on (slide)
				(0.5f, false, true, 120f, 1e-3, 30), // coasting through zero crossing slide -> stick
				(25f, false, true, 300f, 1e-3, 12),  // plate-dominated disc with non-zero viscous coast drag
				(0f, false, true, 120f, 2e-4, 4),    // idle at rest early return
			};

			foreach (var (initSpeed, motorOn, cw, radius, h, steps) in cases) {
				var fastTable = new TurntableState {
					Position = new float2(300, 600),
					Height = 6f,
					Radius = radius,
					Speed = initSpeed,
					MaxSpeed = 100f,
					SpinUp = 15f,
					SpinDown = 4f,
					MotorOn = motorOn,
					SpinClockwise = cw,
					VisualSpeedFactor = 4f
				};
				TurntablePhysics.RefreshTargetSpeed(ref fastTable);
				fastTable.Disc.Configure(in fastTable);

				var refRate = fastTable.Disc.Rate;
				var refAngle = math.radians((double)fastTable.RotationAngle);
				var refPin = default(UnifiedPin);
				var inertia = fastTable.Disc.Inertia;
				var drive = fastTable.Disc.Drive;
				var damping = fastTable.Disc.Damping;
				var scale = math.radians(4.0);

				for (var step = 0; step < steps; step++) {
					UnifiedDisc.Free(ref fastTable, h);

					if (!(refRate == 0 && drive == 0 && refPin.Stretch == 0)) {
						var end = refRate;
						var accepted = refPin;
						for (var i = 0; i < 5; i++) {
							var move = 0.5 * h * (refRate + end);
							var torque = refPin.Spring(move, h, torsion, inertia, friction, out accepted, out var slope);
							var tan = 0.5 * h * (damping + h * slope);
							var imp = h * (drive + torque) - damping * move;
							var res = inertia * (refRate - end) + imp;
							if (math.abs(res) < 1e-14 || i == 4) break;
							end += res / (inertia + tan);
						}
						refPin = accepted;
						refAngle += 0.5 * h * (refRate + end);
						refAngle -= (2 * math.PI) * math.floor(refAngle / (2 * math.PI));
						refRate = end;
					}

					Assert.That(fastTable.Disc.Rate, Is.EqualTo(refRate).Within(1e-12));
					Assert.That(fastTable.Speed, Is.EqualTo((float)(refRate / scale)).Within(1e-5f));
					Assert.That(fastTable.RotationAngle, Is.EqualTo((float)math.degrees(refAngle)).Within(1e-4f));
					Assert.That(fastTable.Disc.ShaftPin.Sliding, Is.EqualTo(refPin.Sliding));
					Assert.That(fastTable.Disc.ShaftPin.Stiffness, Is.EqualTo(refPin.Stiffness).Within(1e-6));
					Assert.That(fastTable.Disc.ShaftPin.Stretch, Is.EqualTo(refPin.Stretch).Within(1e-12));
				}

				// Also verify Evaluate() directly matches UnifiedPin.Spring
				var impFast = fastTable.Disc.Evaluate(fastTable.Disc.Rate * 0.9, h, out var pinEval, out var tanEval);
				var mv = 0.5 * h * (refRate + refRate * 0.9);
				var tqRef = refPin.Spring(mv, h, torsion, inertia, friction, out var pinEvalRef, out var slpRef);
				var impRef = h * (drive + tqRef) - damping * mv;
				var tanRef = 0.5 * h * (damping + h * slpRef);
				Assert.That(impFast, Is.EqualTo(impRef).Within(1e-12));
				Assert.That(tanEval, Is.EqualTo(tanRef).Within(1e-12));
				Assert.That(pinEval.Sliding, Is.EqualTo(pinEvalRef.Sliding));
				Assert.That(pinEval.Stretch, Is.EqualTo(pinEvalRef.Stretch).Within(1e-12));
			}

			// 2. Verify ProbeGeometry + RimEffectiveRadius against original Probe math
			var disc = new TurntableState { Position = new float2(300, 600), Height = 6f, Radius = 120f };
			var probeBalls = new[] {
				new BallState { Position = new float3(300, 600, 31f), Velocity = new float3(5, 0, -1), Radius = 25f },   // dead center (delta=0)
				new BallState { Position = new float3(360, 620, 31f), Velocity = new float3(10, -4, 0), Radius = 25f },  // flat face
				new BallState { Position = new float3(430, 600, 22f), Velocity = new float3(-15, 0, 0), Radius = 25f },  // rim corner (full blend)
				new BallState { Position = new float3(423, 600, 25f), Velocity = new float3(-10, 0, 0), Radius = 25f },  // partial rim blend (5-15 deg)
				new BallState { Position = new float3(700, 600, 25f), Velocity = new float3(0, 0, 0), Radius = 25f },    // outside rejection
			};
			foreach (var b in probeBalls) {
				var ok = UnifiedDisc.ProbeGeometry(in disc, in b, 0.02f, out var hit);
				var delta = b.Position.xy - disc.Position;
				var outer = disc.Radius + b.Radius + 0.02f * math.length(b.Velocity.xy);
				var refOk = math.lengthsq(delta) <= outer * outer;
				Assert.That(ok, Is.EqualTo(refOk));
				if (!ok) continue;
				var r = math.length(delta);
				var radial = math.normalizesafe(delta, new float2(1, 0));
				var top = disc.Height;
				var bottom = top - (float)(shaft / UnifiedContactLaw.Length);
				var pt = new float3(disc.Position + radial * math.min(r, disc.Radius), math.clamp(b.Position.z, bottom, top));
				var dist = math.distance(b.Position, pt);
				var n = math.normalizesafe(b.Position - pt, new float3(0, 0, 1));
				Assert.That(math.length(hit.Point - pt), Is.LessThan(1e-5f));
				Assert.That(math.length(hit.Normal - n), Is.LessThan(1e-5f));
				Assert.That(hit.Depth, Is.EqualTo((b.Radius - dist) * UnifiedContactLaw.Length).Within(1e-9));
				Assert.That(hit.IncomingSpeed, Is.EqualTo(-math.dot(b.Velocity, n)).Within(1e-5));
				var refRim = r > disc.Radius && (b.Position.z > top || b.Position.z < bottom);
				Assert.That(hit.RimBlend, Is.EqualTo(refRim));
				if (refRim) {
					var rad = b.Radius * UnifiedContactLaw.Length;
					var ang = math.acos(math.min(1, math.max(math.abs(n.z), math.length(n.xy))));
					var blend = math.saturate((math.degrees(ang) - 5) / 10);
					Assert.That(UnifiedDisc.RimEffectiveRadius(rad, hit.Normal),
						Is.EqualTo(rad / math.sqrt(1 + blend * rad / 0.001)).Within(1e-12));
				}
			}
		}

		[Test]
		public void WireAdvanceAndProbeMatchReference()
		{
			// 1. Verify UnifiedHinge.Advance (SwitchWire=true fast sliding bound, 2D normalLoad,
			// SinCosSinc, Halley Cbrt) against an independent reference using UnifiedPin.Evaluate directly.
			const double wirePivot = 0.0005, wireMu = 0.3;
			var axis = new float3(1, 0, 0);
			var lane = new float3(0, 1, 0);
			var zAxis = math.cross((double3)lane, (double3)axis);
			var g = new double3(0.3, 1.15, -9.81);
			var vpeG = (float3)(g / (UnifiedContactLaw.Speed / 0.01));
			double mass = 0.0018, inertia = 3.8e-7;
			var first = new double2(3.2e-5, 1.2e-5);
			var peak = new double2(0.032, 0.025);
			var full = 0.28;
			math.sincos(full, out var fullSn, out var fullCs);
			var gSlope = new double2(first.y * (fullCs - 1) - first.x * fullSn, first.x * (fullCs - 1) + first.y * fullSn) / full;
			var preload = 0.02 * peak.x;
			var spring0 = (0.03 * (peak.x * fullCs + peak.y * fullSn) - preload) / full;

			var cases = new (float angle, float rate, float dt)[] {
				(0.18f, -0.35f, 0.02f),  // fast return stroke (sliding bypass)
				(0.10f, 0.12f, 0.02f),   // depressing stroke
				(0.001f, -0.25f, 0.02f), // hitting Angle=0 stop & recovering impact speed
				(0.278f, 0.25f, 0.02f),  // hitting Angle=Full stop
				(0.05f, 0.0005f, 0.005f),// slow sticking regime
				(0f, 0f, 0.02f),         // idle at rest early return
			};

			foreach (var (initAngle, initRate, dt) in cases) {
				using var rigFast = new Rig(unified: true);
				using var rigRef = new Rig(unified: true);
				ref var stFast = ref rigFast.Context.UpdateState();
				ref var stRef = ref rigRef.Context.UpdateState();
				stFast.Env.Gravity = vpeG;
				stRef.Env.Gravity = vpeG;

				var fast = new UnifiedHinge();
				fast.BuildWire(axis, lane, mass, first, inertia, peak, full);
				float aFast = initAngle, rFast = initRate;
				float aRef = initAngle, rRef = initRate;
				var pinRef = default(UnifiedPin);
				var gy = math.dot(g, (double3)lane);
				var gz = math.dot(g, zAxis);

				for (var step = 0; step < 8; step++) {
					fast.Advance(ref stFast, 9, ref aFast, ref rFast, 0f, (float)full, dt, g);

					var start = (double)rRef * 100;
					var h = dt * 0.01;
					var next = start;
					if (!(start == 0 && aRef == 0)) {
						for (var i = 0; i < 8; i++) {
							var omega = 0.5 * (start + next);
							var da = h * omega;
							math.sincos(aRef + 0.5 * da, out var sin, out var cos);
							var along = first.x * cos + first.y * sin;
							var up = first.y * cos - first.x * sin;
							var loadForce = mass * g + omega * omega * (along * (double3)lane + up * zAxis);
							var normalLoad = math.length(math.cross(loadForce, axis));
							var drag = pinRef.Evaluate(da, h, normalLoad, out var bearing, out var pinSlope, inertia, wirePivot, wireMu);
							var spring = spring0 + gy * gSlope.x - gz * gSlope.y;
							var blade = preload + gy * first.y - gz * first.x + spring * (aRef + 0.5 * da);
							var slope = 0.5 * h * h * (0.5 * (spring + gy * along + gz * up) + pinSlope);
							var res = inertia * (start - next) + h * (drag - blade + gy * up - gz * along);
							if (math.abs(res) < 1e-13 || i == 7) {
								pinRef = bearing;
								break;
							}
							next += res / (inertia + slope);
						}
						var prevA = aRef;
						aRef += (float)(0.5 * h * (start + next));
						if (aRef < 0 || aRef > (float)full) {
							var high = aRef > (float)full;
							aRef = high ? (float)full : 0f;
							if (high ? next > 0 : next < 0) {
								if (!high) {
									var acc = (next - start) / h;
									next = -math.sqrt(math.max(0, start * start - 2 * prevA * acc));
								}
								var spd = math.abs(next) * 0.005;
								var rest = UnifiedWire.Restitution(spd);
								next = math.abs(next) < 0.1 || start == 0 ? 0 : -next * rest;
								if (!high && 2 * next * inertia <= 0.0002 * preload) next = 0;
								pinRef = default;
							}
						}
						rRef = (float)(next * 0.01);
					}

					Assert.That(aFast, Is.EqualTo(aRef).Within(1e-6f));
					Assert.That(rFast, Is.EqualTo(rRef).Within(1e-6f));
					Assert.That(fast.Pin.Sliding, Is.EqualTo(pinRef.Sliding));
					Assert.That(fast.Pin.Stiffness, Is.EqualTo(pinRef.Stiffness).Within(1e-6 * math.max(1, pinRef.Stiffness)));
					Assert.That(fast.Pin.Stretch, Is.EqualTo(pinRef.Stretch).Within(1e-6 * math.max(1e-6, math.abs(pinRef.Stretch))));
				}
			}

			// 2. Verify Drop(angle), Restitution(speed), and ProbeGeometry/FinishProbe across shapes A-D
			var stopTable = new[] {
				0.579223932028, 0.516391014608, 0.451613456432, 0.386926962126,
				0.324478843821, 0.266258295333, 0.213845843782, 0.168246470822,
				0.129841527416, 0.0984542318724, 0.0734911602585, 0.054110491328
			};
			foreach (var spd in new[] { 0.0, 0.001, 0.05, 0.5, 5.0 }) {
				var u = math.clamp(math.log(math.max(1, spd * 1e4)) / math.log(3.0), 0, 11);
				var idx = math.min((int)u, 10);
				var expectedRest = math.lerp(stopTable[idx], stopTable[idx + 1], u - idx);
				Assert.That(UnifiedWire.Restitution(spd), Is.EqualTo(expectedRest).Within(1e-12));
			}

			foreach (var shape in new[] { TriggerShape.TriggerWireA, TriggerShape.TriggerWireB, TriggerShape.TriggerWireC, TriggerShape.TriggerWireD }) {
				using var rig = new Rig(unified: true, wire: shape);
				var wire = rig.Context.PhysicsCycle.Wires[9];
				Assert.That(wire.Drop(0), Is.EqualTo(0));
				Assert.That(wire.Drop(0.15), Is.EqualTo(wire.Peak.y * (1 - math.cos(0.15)) + wire.Peak.x * math.sin(0.15)).Within(1e-15));

				// Ball touching peak at Angle=0, blocked at Angle=Full, near-miss dt shortening, and far rejection
				var ballTouch = new BallState { Id = 1, Position = new float3(0, 0, 25f), Velocity = new float3(0, 20f, 0), Radius = 25f };
				var ballApproach = new BallState { Id = 2, Position = new float3(0, -40f, 25f), Velocity = new float3(0, 50f, 0), Radius = 25f };
				var ballFar = new BallState { Id = 3, Position = new float3(0, 200f, 25f), Velocity = new float3(0, 0, 0), Radius = 25f };

				wire.Angle = 0f;
				var dtTouch = 0.02f;
				Assert.That(wire.ProbeGeometry(in ballTouch, ref dtTouch, out var hit0), Is.True);
				Assert.That(dtTouch, Is.EqualTo(0.005f));
				var cSplit = new UnifiedContact { A = 0, B = -1, BallId = 1, ColliderId = 0, ItemId = 9 };
				wire.FinishProbe(25 * UnifiedContactLaw.Length, in hit0, ref cSplit);
				Assert.That(cSplit.Wire && cSplit.Hinge, Is.True);
				Assert.That(cSplit.Depth, Is.GreaterThan(0));
				Assert.That(cSplit.Law.Hertz, Is.GreaterThan(0));
				Assert.That(cSplit.InverseDriveMass, Is.GreaterThan(0));
				Assert.That(math.length(cSplit.Normal), Is.EqualTo(1.0).Within(1e-12));

				// At Angle=Full with ball pushing downward (torque > 0), wire must be blocked (InverseDriveMass == 0)
				wire.Angle = wire.Full;
				wire.Rate = 0f;
				var dtFull = 0.02f;
				var ballOver = new BallState { Id = 1, Position = new float3(0, 0, 20f), Velocity = new float3(0, 0, -10f), Radius = 25f };
				if (wire.ProbeGeometry(in ballOver, ref dtFull, out var hitFull)) {
					var cFull = new UnifiedContact { A = 0, B = -1, BallId = 1, ColliderId = 0, ItemId = 9 };
					wire.FinishProbe(25 * UnifiedContactLaw.Length, in hitFull, ref cFull);
					Assert.That(cFull.InverseDriveMass, Is.EqualTo(0));
				}

				// Approaching ball outside contact gap shortens dt without returning a contact
				wire.Angle = 0f;
				var dtApproach = 1.0f;
				Assert.That(wire.ProbeGeometry(in ballApproach, ref dtApproach, out _), Is.False);
				Assert.That(dtApproach, Is.LessThan(1.0f));

				var dtFar = 0.02f;
				Assert.That(wire.ProbeGeometry(in ballFar, ref dtFar, out _), Is.False);
				Assert.That(dtFar, Is.EqualTo(0.02f));
			}
		}

		[Test]
		public void CapProbeAndAdvanceMatchReference()
		{
			// 1. M1/L1: Verify ProbeGeometry + FinishProbe against an independent HEAD Probe reference
			// (own profile points, division by lengthsq, normalizesafe, original IncomingSpeed).
			const double travel = UnifiedCap.Travel, cornerConst = 0.00079375;
			var circleInfo = new ColliderInfo { ItemId = 9, ItemType = ItemType.Trigger };
			var circle = new CircleCollider(new float2(100f, 200f), 25f, 0f, 35f, circleInfo, ColliderType.TriggerCircle);
			var capRadiusSi = circle.Radius * UnifiedContactLaw.Length;
			var ballPositions = new[] {
				new float3(100f, 200f, 25f),   // dead center (rho == 0)
				new float3(110f, 205f, 25f),   // top slope / star ridges
				new float3(124f, 200f, 24f),   // outer slope
				new float3(127f, 200f, 22f),   // near-contact star/button outer corner cap (AtCap=true)
				new float3(160f, 200f, 25f),   // outside cap
			};
			foreach (var star in new[] { false, true }) {
				var cap = new UnifiedCap();
				cap.Build(capRadiusSi, star);
				cap.Sink = 0.001;
				cap.Rate = 0.25;

				// Build independent HEAD profile
				var refProfile = new System.Collections.Generic.List<float3>();
				if (!star) {
					var r = math.min(capRadiusSi, cornerConst);
					refProfile.Add((float3)new double3(0, travel - r, r));
					refProfile.Add((float3)new double3(capRadiusSi - r, travel - r, r));
					refProfile.Add((float3)new double3(capRadiusSi - r, travel - 0.00397 + r, r));
				} else {
					var pts = new double2[] {
						new(0, 0.292), new(0.19, 0.292), new(0.47, 0.256),
						new(0.79, 0.177), new(0.97, 0.105), new(0.97, -0.037)
					};
					var norms = new double2[5];
					var lens = new double[5];
					var turns = new double[5];
					for (var i = 0; i < 6; i++) {
						pts[i] *= new double2(capRadiusSi, travel / 0.292);
						if (i == 0) continue;
						var d = pts[i] - pts[i - 1];
						lens[i - 1] = math.length(d);
						var n = math.normalize(new double2(-d.y, d.x));
						if (i > 1) turns[i - 1] = math.length(n - norms[i - 2]) / math.length(n + norms[i - 2]);
						norms[i - 1] = n;
					}
					var kink = math.min(0.0002, math.min(lens[0] / turns[1], lens[3] / turns[3]));
					for (var i = 1; i <= 2; i++) kink = math.min(kink, lens[i] / (turns[i] + turns[i + 1]));
					var corner = math.min(cornerConst, math.min((lens[3] - kink * turns[3]) / turns[4], lens[4] / (turns[4] + 1)));
					refProfile.Add((float3)new double3(0, travel - kink, kink));
					for (var i = 1; i <= 4; i++) {
						var a = norms[i - 1];
						var b = norms[i];
						var r = i == 4 ? corner : kink;
						var p = pts[i] - r * (a + b) / (1 + math.dot(a, b));
						if (i == 4) {
							var q = p + (r - kink) * a;
							refProfile.Add((float3)new double3(q.x, q.y, kink));
						}
						refProfile.Add((float3)new double3(p.x, p.y, r));
					}
					refProfile.Add((float3)new double3(pts[5].x - corner, pts[5].y + corner, corner));
					Assert.That(refProfile.Count, Is.EqualTo(7));
				}

				foreach (var bp in ballPositions) {
					var ball = new BallState { Id = 1, Position = bp, Velocity = new float3(12f, -4f, -2f), Radius = 25f };
					cap.ProbeGeometry(in circle, in ball, out var hit);
					var cSplit = new UnifiedContact { A = 0, B = -1, BallId = 1, ColliderId = 0, ItemId = 9 };
					cap.FinishProbe(ball.Radius * UnifiedContactLaw.Length, in hit, ref cSplit);

					// Independent HEAD Probe math
					var pos = (double3)(ball.Position - new float3(circle.Center, circle.ZLow)) * UnifiedContactLaw.Length;
					var rho = math.length(pos.xy);
					var p = new double2(rho, pos.z + cap.Sink);
					var refGap = double.PositiveInfinity;
					var refNormal2 = new double2(0, 1);
					var refCurv = 0.0;
					for (var i = 1; i < refProfile.Count; i++) {
						double3 a = refProfile[i - 1], b = refProfile[i];
						if (a.z != b.z) continue;
						var run = b.xy - a.xy;
						var t = math.saturate(math.dot(p - a.xy, run) / math.max(1e-20, math.lengthsq(run)));
						var centre = a.xy + t * run;
						var dist = math.distance(p, centre) - a.z;
						if (dist >= refGap) continue;
						refGap = dist;
						refNormal2 = math.normalizesafe(p - centre, new double2(0, 1));
						var sr = centre.x + a.z * refNormal2.x;
						refCurv = sr > 0.0001 ? refNormal2.x / sr : 0;
						if (t == 0 && i > 1 || t == 1) refCurv += 1 / math.max(0.0002, a.z);
					}
					var br = ball.Radius * UnifiedContactLaw.Length;
					var refN = new double3(refNormal2.x * math.normalizesafe(pos.xy), refNormal2.y);
					var refAxis = new double3(0, 0, -1);
					var refIncoming = -math.dot((double3)ball.Velocity - cap.Rate / UnifiedContactLaw.Speed * refAxis, refN);
					var refLaw = UnifiedContactLaw.Create(ItemType.Primitive, 1 / math.max(1 / (50 * br), 1 / br + refCurv));

					Assert.That(cSplit.Depth, Is.EqualTo(br - refGap).Within(1e-12));
					Assert.That(math.length(cSplit.Normal - refN), Is.LessThan(1e-12));
					Assert.That(cSplit.IncomingSpeed, Is.EqualTo(refIncoming).Within(1e-11));
					Assert.That(cSplit.InverseDriveMass, Is.EqualTo(1.0 / (star ? 0.0025 : 0.001)).Within(1e-12));
					Assert.That(cSplit.Law.Hertz, Is.EqualTo(refLaw.Hertz).Within(1e-11 * refLaw.Hertz));
					Assert.That(cSplit.Cap, Is.True);
				}

				// 2. M2: Verify Advance() across mid-travel, bottom stop (Sink=0), and full-travel stop (Sink=Travel + Close)
				var advCases = new (double sink, double rate, bool expectTopStop, bool expectBottomStop)[] {
					(0.002, -0.35, false, false), // mid-travel free return
					(0.0002, -0.35, true, false), // hits Sink == 0 stop & bounces/settles
					(0.0030, 0.50, false, true),  // crosses Close and hits Sink == Travel stop
				};
				foreach (var (initSink, initRate, expectTop, expectBottom) in advCases) {
					using var rig = new Rig(unified: true);
					rig.Put(new float3(0, 0, 25), id: 1);
					ref var state = ref rig.Context.UpdateState();
					var g = -state.Env.Gravity.z * UnifiedContactLaw.Speed / 0.01;
					var fast = new UnifiedCap();
					fast.Build(capRadiusSi, star);
					fast.Accept(new UnifiedDrive { End = initRate }, 1);
					fast.Coupled = false;
					fast.Sink = initSink;
					fast.Rate = initRate;
					double refSink = initSink, refRate = initRate;
					var bodyMass = star ? 0.0025 : 0.001;
					var move = default(TriggerMovementState);
					bool hitTop = false, hitBottom = false;
					for (var step = 0; step < 12; step++) {
						const double h = 2e-4;
						fast.Advance(ref state, 9, ref move, h, g);

						var k = UnifiedCap.Spring / bodyMass;
						var next = refRate + h * (g - 0.1 / bodyMass - k * (refSink + 0.5 * h * refRate)) / (1 + 0.25 * h * h * k);
						var end = refSink + 0.5 * h * (refRate + next);
						if (end < 0 || end > UnifiedCap.Travel) {
							var stop = end < 0 ? 0 : UnifiedCap.Travel;
							if (end < 0) hitTop = true;
							else hitBottom = true;
							var a = (next - refRate) / h;
							var impact = math.sqrt(math.max(0, refRate * refRate + 2 * (stop - refSink) * a));
							next = (end < 0 ? 0.2 : -0.2) * impact;
							if (2 * math.abs(next) <= 0.0002 * math.abs(a)) next = 0;
							end = stop;
						}
						refSink = end;
						refRate = next;

						Assert.That(fast.Sink, Is.EqualTo(refSink).Within(1e-14));
						Assert.That(fast.Rate, Is.EqualTo(refRate).Within(1e-13));
					}
					if (expectTop) Assert.That(hitTop, Is.True);
					if (expectBottom) Assert.That(hitBottom, Is.True);
				}
			}
		}

		[Test]
		public void ZonesChordAndFinishMatchReference()
		{
			// Independent HEAD reference for UnifiedZones (Inside + Chord + Finish)
			var hexVerts = new float2[] {
				new(0, 12), new(10, 6), new(10, -6), new(0, -12), new(-10, -6), new(-10, 6)
			};
			// Non-convex L-shape with horizontal & vertical edges
			var lVerts = new float2[] {
				new(20, 0), new(40, 0), new(40, 8), new(28, 8), new(28, 20), new(20, 20)
			};
			// M1 repro polygon with slanted edges
			var slantVerts = new float2[] {
				new(13, -9), new(8, 2), new(2, 12), new(-14, 14)
			};
			var kickerCentre = new float2(-30, 0);
			const float kickerRadius = 10f;
			// M2 repro kicker (centre (-10,-1), radius 13)
			var kicker2Centre = new float2(-10, -1);
			const float kicker2Radius = 13f;
			const float zLow = 0f, zHigh = 30f;

			var transforms = new NativeParallelHashMap<int, float4x4>(4, Allocator.Temp);
			var colRef = new ColliderReference(ref transforms, Allocator.Temp);
			var colliders = default(NativeColliders);
			var hasColliders = false;
			var bodiesF = new NativeList<UnifiedBall>(2, Allocator.Temp);
			try {
			var hexInfo = new ColliderInfo { ItemId = 101, ItemType = ItemType.Trigger, FireEvents = true };
			for (var i = 0; i < hexVerts.Length; i++) {
				colRef.Add(new LineCollider(hexVerts[i], hexVerts[(i + 1) % hexVerts.Length], zLow, zHigh, hexInfo), float4x4.identity);
			}
			var lInfo = new ColliderInfo { ItemId = 102, ItemType = ItemType.Trigger, FireEvents = true };
			for (var i = 0; i < lVerts.Length; i++) {
				colRef.Add(new LineCollider(lVerts[i], lVerts[(i + 1) % lVerts.Length], zLow, zHigh, lInfo), float4x4.identity);
			}
			var kickerInfo = new ColliderInfo { ItemId = 103, ItemType = ItemType.Kicker, FireEvents = true };
			colRef.Add(new CircleCollider(kickerCentre, kickerRadius, zLow, zHigh, kickerInfo, ColliderType.KickerCircle), float4x4.identity);
			var slantInfo = new ColliderInfo { ItemId = 104, ItemType = ItemType.Trigger, FireEvents = true };
			for (var i = 0; i < slantVerts.Length; i++) {
				colRef.Add(new LineCollider(slantVerts[i], slantVerts[(i + 1) % slantVerts.Length], -10f, 35f, slantInfo), float4x4.identity);
			}
			var kicker2Info = new ColliderInfo { ItemId = 105, ItemType = ItemType.Kicker, FireEvents = true };
			colRef.Add(new CircleCollider(kicker2Centre, kicker2Radius, zLow, zHigh, kicker2Info, ColliderType.KickerCircle), float4x4.identity);

			colliders = new NativeColliders(ref colRef, Allocator.Temp);
			hasColliders = true;
			using var rig = new Rig(unified: true);
			using var rigRef = new Rig(unified: true);
			rig.Context.KickerStates.Ref[103] = new KickerState(new KickerStaticState { FallThrough = false, PhysicalCup = false }, default,
				new ColliderMeshData(new VisualPinball.Engine.Math.Vertex3DNoTex2[1], 10, default, Allocator.Persistent));
			rigRef.Context.KickerStates.Ref[103] = new KickerState(new KickerStaticState { FallThrough = false, PhysicalCup = false }, default,
				new ColliderMeshData(new VisualPinball.Engine.Math.Vertex3DNoTex2[1], 10, default, Allocator.Persistent));
			rig.Context.KickerStates.Ref[105] = new KickerState(new KickerStaticState { FallThrough = false, PhysicalCup = false }, default,
				new ColliderMeshData(new VisualPinball.Engine.Math.Vertex3DNoTex2[1], 10, default, Allocator.Persistent));
			rigRef.Context.KickerStates.Ref[105] = new KickerState(new KickerStaticState { FallThrough = false, PhysicalCup = false }, default,
				new ColliderMeshData(new VisualPinball.Engine.Math.Vertex3DNoTex2[1], 10, default, Allocator.Persistent));
			foreach (var tid in new[] { 101, 102, 104 }) {
				rig.Context.TriggerStates.Ref[tid] = default;
				rigRef.Context.TriggerStates.Ref[tid] = default;
			}

			using var zones = new UnifiedZones(Allocator.Temp);
			zones.Build(ref colliders, ref rig.Context.KickerStates.Ref);

			// Reference zone list matching HEAD UnifiedZones
			var refZones = new (int item, float3 low, float3 high, float2 centre, float radius, float4[] edges)[] {
				(101, new float3(-10, -12, zLow), new float3(10, 12, zHigh), default, 0f,
					new[] {
						new float4(hexVerts[0], hexVerts[1]), new float4(hexVerts[1], hexVerts[2]), new float4(hexVerts[2], hexVerts[3]),
						new float4(hexVerts[3], hexVerts[4]), new float4(hexVerts[4], hexVerts[5]), new float4(hexVerts[5], hexVerts[0])
					}),
				(102, new float3(20, 0, zLow), new float3(40, 20, zHigh), default, 0f,
					new[] {
						new float4(lVerts[0], lVerts[1]), new float4(lVerts[1], lVerts[2]), new float4(lVerts[2], lVerts[3]),
						new float4(lVerts[3], lVerts[4]), new float4(lVerts[4], lVerts[5]), new float4(lVerts[5], lVerts[0])
					}),
				(103, new float3(kickerCentre - kickerRadius, zLow), new float3(kickerCentre + kickerRadius, zHigh), kickerCentre, kickerRadius, null),
				(104, new float3(-14, -9, -10f), new float3(13, 14, 35f), default, 0f,
					new[] {
						new float4(slantVerts[0], slantVerts[1]), new float4(slantVerts[1], slantVerts[2]),
						new float4(slantVerts[2], slantVerts[3]), new float4(slantVerts[3], slantVerts[0])
					}),
				(105, new float3(kicker2Centre - kicker2Radius, zLow), new float3(kicker2Centre + kicker2Radius, zHigh), kicker2Centre, kicker2Radius, null)
			};

			bool RefInside(int zi, double3 pt)
			{
				var rz = refZones[zi];
				if (math.any(pt < rz.low) || math.any(pt > rz.high)) return false;
				if (rz.radius > 0) return math.distancesq(pt.xy, (double2)rz.centre) < (double)rz.radius * rz.radius;
				var inside = false;
				foreach (var ef in rz.edges) {
					double4 e = ef;
					if ((e.y > pt.y) != (e.w > pt.y) && pt.x < e.x + (e.z - e.x) * (pt.y - e.y) / (e.w - e.y)) inside = !inside;
				}
				return inside;
			}

			void RunRefFinish(ref PhysicsState st, float3[] starts, UnifiedBall[] balls)
			{
				var crossings = new System.Collections.Generic.List<(double time, int ball, int entry, int zone, bool inside)>();
				void RefQueue(int zone, in UnifiedBall b, double time, bool inside)
				{
					var idx = crossings.Count;
					crossings.Add((time, b.Id, b.Entry, zone, inside));
					while (idx > 0 && crossings[idx - 1].time > time) {
						crossings[idx] = crossings[idx - 1];
						idx--;
					}
					crossings[idx] = (time, b.Id, b.Entry, zone, inside);
				}

				for (var bi = 0; bi < balls.Length; bi++) {
					var body = balls[bi];
					var a = starts[bi];
					var b = st.Balls.GetValueByEntryIndex(body.Entry).Position;
					var lo = math.min(a, b);
					var hi = math.max(a, b);
					if (st.InsideOfs.TryGetBitIndex(body.Id, out var bit)) {
						using var occ = st.InsideOfs.OccupiedItems();
						while (occ.MoveNext()) {
							if (!occ.Current.Value.IsSet(bit)) continue;
							var zi = System.Array.FindIndex(refZones, rz => rz.item == occ.Current.Key);
							if (zi < 0) continue;
							var rz = refZones[zi];
							if (rz.radius > 0 && body.InvMass == 0 || st.DisabledCollisionItems.Contains(rz.item)) continue;
							if (math.any(hi < rz.low) || math.any(lo > rz.high)) RefQueue(zi, in body, 0, false);
						}
					}
					for (var zi = 0; zi < refZones.Length; zi++) {
						var rz = refZones[zi];
						if (math.any(hi < rz.low) || math.any(lo > rz.high)) continue;
						if (rz.radius > 0 && body.InvMass == 0 || st.DisabledCollisionItems.Contains(rz.item)) continue;
						var held = st.InsideOfs.IsInsideOf(rz.item, body.Id);
						double3 start = a, end = b, d = end - start;
						var cuts = new System.Collections.Generic.List<double>();
						void RefCut(double t)
						{
							if (!(t > 0 && t < 1)) return;
							var k = cuts.Count;
							cuts.Add(t);
							while (k > 0 && cuts[k - 1] > t) { cuts[k] = cuts[k - 1]; k--; }
							cuts[k] = t;
						}
						if (rz.radius > 0) {
							var q = start.xy - rz.centre;
							var qa = math.lengthsq(d.xy);
							var qb = math.dot(q, d.xy);
							var disc = qb * qb - qa * (math.lengthsq(q) - (double)rz.radius * rz.radius);
							if (qa > 0 && disc > 0) {
								var root = math.sqrt(disc);
								RefCut((-qb - root) / qa);
								RefCut((-qb + root) / qa);
							}
						} else {
							foreach (var ef in rz.edges) {
								double4 edge = ef;
								var r = edge.zw - edge.xy;
								var ea = edge.xy - start.xy;
								var det = d.x * r.y - d.y * r.x;
								if (det == 0) continue;
								var u = (ea.x * d.y - ea.y * d.x) / det;
								if (u >= 0 && u <= 1) RefCut((ea.x * r.y - ea.y * r.x) / det);
							}
						}
						if (d.z != 0) {
							RefCut((rz.low.z - start.z) / d.z);
							RefCut((rz.high.z - start.z) / d.z);
						}
						var from = 0.0;
						for (var c = 0; c <= cuts.Count; c++) {
							var to = c == cuts.Count ? 1 : cuts[c];
							if (to <= from) continue;
							var inside = RefInside(zi, start + (0.5 * (from + to)) * d);
							if (inside != held) RefQueue(zi, in body, from, inside);
							held = inside;
							from = to;
						}
						var final = RefInside(zi, end);
						if (held != final) RefQueue(zi, in body, 1, final);
					}
				}
				for (var ci = 0; ci < crossings.Count; ci++) {
					var e = crossings[ci];
					if (e.entry < 0) continue;
					var rz = refZones[e.zone];
					ref var ball = ref st.Balls.GetValueByEntryIndex(e.entry);
					if (rz.radius > 0) {
						ref var kicker = ref st.KickerStates.GetValueByRef(rz.item);
						if (e.inside) {
							if (ball.IsFrozen || kicker.Collision.HasBall) continue;
							UnifiedZones.Park(ref st, ref ball, ref kicker.Collision, rz.item, new float3(rz.centre, rz.low.z), kicker.Static.FallIn);
							for (var j = ci + 1; j < crossings.Count; j++) {
								if (crossings[j].ball == ball.Id) crossings[j] = (crossings[j].time, crossings[j].ball, -1, crossings[j].zone, crossings[j].inside);
							}
						} else if (kicker.Collision.BallId == ball.Id || !st.InsideOfs.IsInsideOf(rz.item, ball.Id)) continue;
					}
					if (!e.inside) st.InsideOfs.SetOutsideOf(rz.item, e.ball);
					else if (rz.radius == 0) st.InsideOfs.SetInsideOf(rz.item, e.ball);
					st.EventQueue.Enqueue(new EventData(e.inside ? EventId.HitEventsHit : EventId.HitEventsUnhit, rz.item, e.ball, true));
					if (rz.radius > 0 && e.inside) {
						for (var zi = 0; zi < refZones.Length; zi++) {
							var tz = refZones[zi];
							if (tz.radius > 0 || st.DisabledCollisionItems.Contains(tz.item)) continue;
							var inside = RefInside(zi, ball.Position);
							if (inside == st.InsideOfs.IsInsideOf(tz.item, ball.Id)) continue;
							if (inside) st.InsideOfs.SetInsideOf(tz.item, ball.Id);
							else st.InsideOfs.SetOutsideOf(tz.item, ball.Id);
							st.EventQueue.Enqueue(new EventData(inside ? EventId.HitEventsHit : EventId.HitEventsUnhit, tz.item, ball.Id, true));
						}
					}
				}
			}

			rig.Put(new float3(-100, 0, 15), id: 1);
			rig.Put(new float3(-100, 20, 15), id: 2);
			rigRef.Put(new float3(-100, 0, 15), id: 1);
			rigRef.Put(new float3(-100, 20, 15), id: 2);

			ref var stFast = ref rig.Context.UpdateState();
			ref var stRef = ref rigRef.Context.UpdateState();
			Assert.That(stFast.Balls.TryGetEntryIndex(1, out var e1F), Is.True);
			Assert.That(stFast.Balls.TryGetEntryIndex(2, out var e2F), Is.True);
			Assert.That(stRef.Balls.TryGetEntryIndex(1, out var e1R), Is.True);
			Assert.That(stRef.Balls.TryGetEntryIndex(2, out var e2R), Is.True);

			bodiesF.Add(new UnifiedBall { Id = 1, Entry = e1F, InvMass = 1 });
			bodiesF.Add(new UnifiedBall { Id = 2, Entry = e2F, InvMass = 1 });
			var bodiesR = new[] {
				new UnifiedBall { Id = 1, Entry = e1R, InvMass = 1 },
				new UnifiedBall { Id = 2, Entry = e2R, InvMass = 1 }
			};

			// Deterministic adversarial chords + 200 seeded random chords
			var chords = new System.Collections.Generic.List<(float3 s1, float3 e1, float3 s2, float3 e2, bool disableHex, bool freezeB2)> {
				// M1 repro: slanted polygon (13,-9) (8,2) (2,12) (-14,14), ball ending strictly on vertex (13,-9)
				(new float3(-8, -14, -5), new float3(13, -9, 30), new float3(50, 50, 15), new float3(50, 50, 15), false, false),
				// M2 repro: unregistered ball starting inside kicker (-10,-1,r=13) on short chord ending strictly on circle (3,-1)
				(new float3(2.99998021f, -1.00239551f, 15f), new float3(3f, -1f, 15f), new float3(50, 50, 15), new float3(50, 50, 15), false, false),
				// Frozen-ball-only test: ball 1 stays far away while frozen ball 2 (InvMass==0) enters unoccupied kicker 103
				(new float3(80, 80, 15), new float3(80, 80, 15), new float3(-45, 0, 15), new float3(-30, 0, 15), false, true),
				// Stationary inside hex (clear of kicker 105 at (-10,-1,r=13)), stationary outside
				(new float3(6, 0, 15), new float3(6, 0, 15), new float3(50, 50, 15), new float3(50, 50, 15), false, false),
				// Disabled hex while ball 1 is ALREADY registered inside it: teleporting outside must skip exit
				(new float3(200, 200, 15), new float3(205, 200, 15), new float3(-20, 0, 15), new float3(0, 0, 15), true, false),
				// Re-enable hex while ball 1 is outside: now exit fires via occupied snapshot
				(new float3(200, 200, 15), new float3(205, 200, 15), new float3(50, 50, 15), new float3(50, 50, 15), false, false),
				// End lands strictly on hex edge (x=10, y=0) and on L-shape vertex (28, 8)
				(new float3(0, 0, 15), new float3(10, 0, 15), new float3(24, 4, 15), new float3(28, 8, 15), false, false),
				// Collinear along horizontal L edge y=0 and vertical edge x=20
				(new float3(15, 0, 15), new float3(35, 0, 15), new float3(20, -5, 15), new float3(20, 15, 15), false, false),
				// Vertical-only Z crossing & landing right on zHigh / zLow
				(new float3(0, 0, 15), new float3(0, 0, 30), new float3(24, 4, -5), new float3(24, 4, 0), false, false),
				// Kicker circle: tangent (disc == 0), landing on radius (dist == 10), entering & parking
				(new float3(-45, 10, 15), new float3(-15, 10, 15), new float3(-45, 0, 15), new float3(-40, 0, 15), false, false),
				// Short chords near slanted polygon edges & unregistered ball starting inside hex
				(new float3(0, 0, 15), new float3(0.001f, 0.002f, 15f), new float3(10.5f, -3.5f, 15f), new float3(10.499f, -3.501f, 15f), false, false),
				// Teleport out of hex to far outside _boundsLow.._boundsHigh
				(new float3(200, 200, 15), new float3(205, 200, 15), new float3(200, 200, 15), new float3(205, 200, 15), false, false),
			};
			var rng = new global::Unity.Mathematics.Random(0xF12C0DEu);
			for (var i = 0; i < 200; i++) {
				var s1 = rng.NextFloat3(new float3(-45, -18, -5), new float3(45, 25, 35));
				var e1 = s1 + rng.NextFloat3(new float3(-25, -25, -10), new float3(25, 25, 10));
				var s2 = rng.NextFloat3(new float3(-45, -18, -5), new float3(45, 25, 35));
				var e2 = s2 + rng.NextFloat3(new float3(-25, -25, -10), new float3(25, 25, 10));
				chords.Add((s1, e1, s2, e2, false, false));
			}

			for (var step = 0; step < chords.Count; step++) {
				var (s1, e1, s2, e2, disableHex, freezeB2) = chords[step];
				// Reset kicker holds between steps so kicker parking can be re-tested
				foreach (var kid in new[] { 103, 105 }) {
					ref var kf = ref stFast.KickerStates.GetValueByRef(kid);
					ref var kr = ref stRef.KickerStates.GetValueByRef(kid);
					if (kf.Collision.HasBall || kr.Collision.HasBall) {
						kf.Collision.BallId = 0;
						kr.Collision.BallId = 0;
						stFast.Balls.GetValueByEntryIndex(e1F).IsFrozen = false;
						stRef.Balls.GetValueByEntryIndex(e1R).IsFrozen = false;
						stFast.Balls.GetValueByEntryIndex(e2F).IsFrozen = false;
						stRef.Balls.GetValueByEntryIndex(e2R).IsFrozen = false;
					}
				}
				stFast.DisabledCollisionItems.Clear();
				stRef.DisabledCollisionItems.Clear();
				if (disableHex) {
					stFast.DisabledCollisionItems.Add(101);
					stRef.DisabledCollisionItems.Add(101);
				}
				var b2F = bodiesF[1]; b2F.InvMass = freezeB2 ? 0 : 1; bodiesF[1] = b2F;
				bodiesR[1].InvMass = freezeB2 ? 0 : 1;

				stFast.Balls.GetValueByEntryIndex(e1F).Position = s1;
				stFast.Balls.GetValueByEntryIndex(e2F).Position = s2;
				zones.Begin(ref stFast, ref bodiesF);
				stFast.Balls.GetValueByEntryIndex(e1F).Position = e1;
				stFast.Balls.GetValueByEntryIndex(e2F).Position = e2;
				zones.Finish(ref stFast, ref bodiesF);

				stRef.Balls.GetValueByEntryIndex(e1R).Position = e1;
				stRef.Balls.GetValueByEntryIndex(e2R).Position = e2;
				RunRefFinish(ref stRef, new[] { s1, s2 }, bodiesR);

				Assert.That(rig.Context.EventQueue.Ref.Count, Is.EqualTo(rigRef.Context.EventQueue.Ref.Count), $"Step {step} event count mismatch");
				while (rig.Context.EventQueue.Ref.TryDequeue(out var evF)) {
					Assert.That(rigRef.Context.EventQueue.Ref.TryDequeue(out var evR), Is.True);
					Assert.That(evF.EventId, Is.EqualTo(evR.EventId), $"Step {step} EventId mismatch");
					Assert.That(evF.ItemId, Is.EqualTo(evR.ItemId), $"Step {step} ItemId mismatch");
					Assert.That(evF.BallId, Is.EqualTo(evR.BallId), $"Step {step} BallId mismatch");
				}
				// Verify ball positions, frozen flags, and kicker capture state match HEAD
				ref var b1Fast = ref stFast.Balls.GetValueByEntryIndex(e1F);
				ref var b1Ref = ref stRef.Balls.GetValueByEntryIndex(e1R);
				ref var b2Fast = ref stFast.Balls.GetValueByEntryIndex(e2F);
				ref var b2Ref = ref stRef.Balls.GetValueByEntryIndex(e2R);
				Assert.That(math.length(b1Fast.Position - b1Ref.Position), Is.LessThan(1e-5f), $"Step {step} ball 1 pos mismatch");
				Assert.That(math.length(b2Fast.Position - b2Ref.Position), Is.LessThan(1e-5f), $"Step {step} ball 2 pos mismatch");
				Assert.That(b1Fast.IsFrozen, Is.EqualTo(b1Ref.IsFrozen), $"Step {step} ball 1 frozen mismatch");
				Assert.That(b2Fast.IsFrozen, Is.EqualTo(b2Ref.IsFrozen), $"Step {step} ball 2 frozen mismatch");
				foreach (var kid in new[] { 103, 105 }) {
					Assert.That(stFast.KickerStates.GetValueByRef(kid).Collision.BallId,
						Is.EqualTo(stRef.KickerStates.GetValueByRef(kid).Collision.BallId), $"Step {step} kicker {kid} BallId mismatch");
				}
				foreach (var itemId in new[] { 101, 102, 103, 104, 105 }) {
					Assert.That(stFast.InsideOfs.IsInsideOfReadOnly(itemId, 1), Is.EqualTo(stRef.InsideOfs.IsInsideOfReadOnly(itemId, 1)), $"Step {step} InsideOf({itemId},1)");
					Assert.That(stFast.InsideOfs.IsInsideOfReadOnly(itemId, 2), Is.EqualTo(stRef.InsideOfs.IsInsideOfReadOnly(itemId, 2)), $"Step {step} InsideOf({itemId},2)");
				}
				if (step == 1) {
					// M2 repro must capture ball 1 in kicker 105
					Assert.That(stFast.KickerStates.GetValueByRef(105).Collision.BallId, Is.EqualTo(1));
					Assert.That(b1Fast.IsFrozen, Is.True);
				} else if (step == 2) {
					// Frozen ball 2 alone must NOT be captured by unoccupied kicker 103
					Assert.That(stFast.KickerStates.GetValueByRef(103).Collision.BallId, Is.EqualTo(0));
				} else if (step == 4) {
					// Disabled hex must keep ball 1 registered inside despite teleporting outside
					Assert.That(stFast.InsideOfs.IsInsideOfReadOnly(101, 1), Is.True);
				} else if (step == 5) {
					// Re-enabled hex must now exit ball 1
					Assert.That(stFast.InsideOfs.IsInsideOfReadOnly(101, 1), Is.False);
				}
			}

			// Verify InsideOfs.IsInsideOfReadOnly does not pollute _bitLookup for an outside ball
			using var io = new InsideOfs(Allocator.Temp);
			io.SetInsideOf(101, 1);
			Assert.That(io.IsInsideOfReadOnly(101, 2), Is.False);
			Assert.That(io.TryGetBitIndex(2, out _), Is.False);

			// Verify exact 64-zone boundary (useMask == true, bit 63) and > 64 fallback (useMask == false, zone 65)
			foreach (var count in new[] { 64, 66 }) {
				var lastIdx = count - 1;
				var lastItem = 500 + lastIdx;
				var manyTransforms = new NativeParallelHashMap<int, float4x4>(4, Allocator.Temp);
				var manyColRef = new ColliderReference(ref manyTransforms, Allocator.Temp);
				var manyColliders = default(NativeColliders);
				var hasManyColliders = false;
				var bodiesMany = new NativeList<UnifiedBall>(1, Allocator.Temp);
				try {
					for (var z = 0; z < count; z++) {
						var info = new ColliderInfo { ItemId = 500 + z, ItemType = ItemType.Trigger, FireEvents = true };
						var x0 = z * 20f;
						var pts = new[] { new float2(x0, 0), new float2(x0 + 10, 0), new float2(x0 + 10, 10), new float2(x0, 10) };
						for (var j = 0; j < 4; j++) {
							manyColRef.Add(new LineCollider(pts[j], pts[(j + 1) % 4], 0, 30, info), float4x4.identity);
						}
					}
					manyColliders = new NativeColliders(ref manyColRef, Allocator.Temp);
					hasManyColliders = true;
					using var manyZones = new UnifiedZones(Allocator.Temp);
					using var rigMany = new Rig(unified: true);
					for (var z = 0; z < count; z++) rigMany.Context.TriggerStates.Ref[500 + z] = default;
					manyZones.Build(ref manyColliders, ref rigMany.Context.KickerStates.Ref);
					rigMany.Put(new float3(lastIdx * 20f - 5f, 5f, 15f), id: 1);
					ref var stMany = ref rigMany.Context.UpdateState();
					Assert.That(stMany.Balls.TryGetEntryIndex(1, out var em1), Is.True);
					bodiesMany.Add(new UnifiedBall { Id = 1, Entry = em1, InvMass = 1 });
					manyZones.Begin(ref stMany, ref bodiesMany);
					stMany.Balls.GetValueByEntryIndex(em1).Position = new float3(lastIdx * 20f + 5f, 5f, 15f);
					manyZones.Finish(ref stMany, ref bodiesMany);
					Assert.That(stMany.InsideOfs.IsInsideOfReadOnly(lastItem, 1), Is.True);
					Assert.That(rigMany.Context.EventQueue.Ref.TryDequeue(out var evEnter) && evEnter.EventId == EventId.HitEventsHit && evEnter.ItemId == lastItem, Is.True);
					manyZones.Begin(ref stMany, ref bodiesMany);
					stMany.Balls.GetValueByEntryIndex(em1).Position = new float3(lastIdx * 20f + 15f, 5f, 15f);
					manyZones.Finish(ref stMany, ref bodiesMany);
					Assert.That(stMany.InsideOfs.IsInsideOfReadOnly(lastItem, 1), Is.False);
					Assert.That(rigMany.Context.EventQueue.Ref.TryDequeue(out var evExit) && evExit.EventId == EventId.HitEventsUnhit && evExit.ItemId == lastItem, Is.True);
				} finally {
					bodiesMany.Dispose();
					if (hasManyColliders) manyColliders.Dispose();
					manyColRef.Dispose();
					manyTransforms.Dispose();
				}
			}
			} finally {
				bodiesF.Dispose();
				if (hasColliders) colliders.Dispose();
				colRef.Dispose();
				transforms.Dispose();
			}
		}

		[Test]
		public void CupCollectAndAdvanceMatchReference()
		{
			// 1. Drive real production PhysicsCycle.CollectCups & InCupHole across 3 rotated System 7 cups,
			// exercising mesh-contact cache hits, misses, FIFO evictions, dt shrinking between cups, and alternating radii.
			UnifiedCupMesh.Build(out var refFaces, out var refBounds);
			var transforms = new NativeParallelHashMap<int, float4x4>(4, Allocator.Temp);
			var colRef = new ColliderReference(ref transforms, Allocator.Temp);
			var colliders = default(NativeColliders);
			var hasColliders = false;
			var cycle = new PhysicsCycle(Allocator.Temp, useUnifiedPhysics: true);
			var cycleRef = new PhysicsCycle(Allocator.Temp, useUnifiedPhysics: true);
			var cycleCup0Only = new PhysicsCycle(Allocator.Temp, useUnifiedPhysics: true);
			var transforms0 = new NativeParallelHashMap<int, float4x4>(2, Allocator.Temp);
			var colRef0 = new ColliderReference(ref transforms0, Allocator.Temp);
			var colliders0 = default(NativeColliders);
			var hasColliders0 = false;
			try {
				Assert.That(refFaces.Length, Is.EqualTo(245));
				Assert.That(refBounds.Length, Is.EqualTo(245));

				// Cup 0 at (0,0,0) and Cup 1 at (14,0,0) share overlap so Cup 0 shrinks dt before Cup 1 runs;
				// Cup 2 at (200,0,0) is isolated at 240 deg orientation.
				var cupSpecs = new (int item, float3 center, float orient)[] {
					(10, new float3(0f, 0f, 0f), 0f),
					(11, new float3(14f, 0f, 0f), 120f),
					(12, new float3(200f, 0f, 0f), 240f),
				};
				using var rigCups = new Rig(unified: true);
				foreach (var (item, center, orient) in cupSpecs) {
					var info = new ColliderInfo { ItemId = item, ItemType = ItemType.Kicker, FireEvents = true };
					colRef.Add(new CircleCollider(center.xy, 10f, center.z, center.z + 35f, info, ColliderType.KickerCircle), float4x4.identity);
					if (item == 10) {
						colRef0.Add(new CircleCollider(center.xy, 10f, center.z, center.z + 35f, info, ColliderType.KickerCircle), float4x4.identity);
					}
					rigCups.Context.KickerStates.Ref[item] = new KickerState(
						new KickerStaticState { FallThrough = false, PhysicalCup = true, Orientation = orient },
						default,
						new ColliderMeshData(new VisualPinball.Engine.Math.Vertex3DNoTex2[1], 10, default, Allocator.Persistent));
				}
				colliders = new NativeColliders(ref colRef, Allocator.Temp);
				hasColliders = true;
				colliders0 = new NativeColliders(ref colRef0, Allocator.Temp);
				hasColliders0 = true;
				cycle.BuildZones(ref colliders, ref rigCups.Context.KickerStates.Ref);
				cycleCup0Only.BuildZones(ref colliders0, ref rigCups.Context.KickerStates.Ref);

				ref var stCups = ref rigCups.Context.UpdateState();
				// Verify production InCupHole across all 3 cups (inside, outside, and |delta.z| >= 0.01)
				foreach (var (_, center, _) in cupSpecs) {
					Assert.That(cycle.InCupHole(ref stCups, center + new float3(0f, 0f, 0.005f)), Is.True);
					Assert.That(cycle.InCupHole(ref stCups, center + new float3(0f, 0f, 0.02f)), Is.False);
					Assert.That(cycle.InCupHole(ref stCups, center + new float3(0f, UnifiedCup.Hole + 1f, 0f)), Is.False);
				}

				// Independent HEAD reference for CollectCups + CupContact + Near(ItemType.Primitive),
				// feeding contacts through cycleRef.AddContactForTest so deduplication & ordering match exactly.
				void RefCollectCups(in BallState ball, ref float dt, ref int meshContacts)
				{
					bool RefNear(double depth, double incoming, ref float curDt)
					{
						var gap = (float)(-depth / UnifiedContactLaw.Length);
						var speed = (float)incoming;
						if (gap > 0.001f) {
							if (speed > 0 && gap <= speed * curDt) curDt = math.min(curDt, math.max(0.0005f, gap / speed));
							return false;
						}
						if (math.abs(speed) > 0.25f || gap < -0.03f) curDt = math.min(curDt, 0.0025f);
						return true;
					}
					bool RefCupContact(in BallState b, int item, float3 v, ref float curDt)
					{
						var dist = math.length(v);
						if (dist < 1e-6f) return false;
						var n = v / dist;
						var depth = (b.Radius - dist) * UnifiedContactLaw.Length;
						var incoming = -math.dot(n, b.Velocity);
						if (!RefNear(depth, incoming, ref curDt)) return false;
						var c = new UnifiedContact {
							A = 0, B = -1, BallId = b.Id, ColliderId = -2, ItemId = item,
							Normal = n, Depth = depth, IncomingSpeed = incoming,
							Law = UnifiedContactLaw.Create(ItemType.Primitive, b.Radius * UnifiedContactLaw.Length)
						};
						cycleRef.AddContactForTest(ref c);
						return true;
					}
					foreach (var (item, center, orient) in cupSpecs) {
						var rot = float2x2.Rotate(math.radians(orient));
						var delta = ball.Position - center;
						var reach = ball.Radius + math.length(ball.Velocity) * dt + 0.001f;
						var extent = UnifiedCup.Hole + reach;
						if (delta.z > reach || delta.z < -extent || math.lengthsq(delta.xy) > extent * extent) continue;
						var r = math.length(delta.xy);
						if (r < UnifiedCup.Hole || delta.z < 0) {
							var rim = new float3(math.normalizesafe(delta.xy, new float2(1, 0)) * UnifiedCup.Hole,
								math.clamp(delta.z, -12.7f * UnifiedCup.Mm, 0));
							RefCupContact(in ball, item, delta - rim, ref dt);
						}
						var local = new float3(math.mul(math.transpose(rot), delta.xy), delta.z);
						var reachSq = reach * reach;
						for (var i = 0; i < refFaces.Length; i++) {
							var v = local - refFaces[i].Closest(local);
							if (math.lengthsq(v) > reachSq) continue;
							if (RefCupContact(in ball, item, new float3(math.mul(rot, v.xy), v.z), ref dt)) meshContacts++;
						}
					}
				}

				// Seated ball z for r=25 is ~5.27 VPE units (cup floor is at z ~ -18.5); for r=20, seat z ~ 1.0..3.5.
				// Wave A: 5 poses near cup floor/walls revisited immediately -> guaranteed mesh-contact cache hits.
				// Wave B: 6 distinct poses around Cup 2 -> forces FIFO eviction past 8 slots, then revisited -> hits again.
				var probes = new System.Collections.Generic.List<(float3 pos, float3 vel, float rad, float dt)> {
					// Probe 0: overlaps Cup 0 and Cup 1 at cup floor contact depth so Cup 0 shrinks dt before Cup 1 runs
					(new float3(7f, 0f, 6.2f), new float3(0f, 0f, -15f), 25f, 0.05f),
					// Probe 1: approaching cup floor just above gap=0.001 so Near(gap,speed) shrinks dt without adding contact
					(new float3(200f, 0f, 7.6f), new float3(0f, 0f, -20f), 25f, 0.05f),
					// Wave A (indices 2..5): real mesh-face contacts in Cup 0 & Cup 2 with alternating radii (25, 20, 22)
					(new float3(0f, 0f, 5.2f), new float3(1f, 0f, -2f), 25f, 0.01f),
					(new float3(2.5f, -1.5f, 1.8f), new float3(-2f, 1f, -1f), 20f, 0.015f),
					(new float3(200f, 0f, 5.3f), new float3(0f, 2f, -3f), 25f, 0.01f),
					(new float3(203f, 2f, 3.2f), new float3(-1f, -1f, -2f), 22f, 0.012f),
				};
				// Immediate jittered revisits of Wave A (must hit cache with real mesh contacts!)
				for (var rev = 1; rev <= 2; rev++) {
					for (var k = 2; k < 6; k++) {
						var p = probes[k];
						probes.Add((p.pos + new float3(0.01f * rev, -0.01f * rev, 0.005f * rev), p.vel * 0.9f, p.rad, p.dt * 0.8f));
					}
				}
				// Wave B: 6 far-separated poses inside Cup 2 contacting cup walls/floor to force FIFO wrap-around (> 8 slots)
				var waveBStart = probes.Count;
				probes.Add((new float3(195f, -5f, 5.8f), new float3(2f, 0f, -1f), 25f, 0.01f));
				probes.Add((new float3(205f, 5f, 5.8f), new float3(-2f, 0f, -1f), 25f, 0.01f));
				probes.Add((new float3(195f, 5f, 2.0f), new float3(0f, -3f, -1f), 20f, 0.01f));
				probes.Add((new float3(205f, -5f, 5.8f), new float3(0f, 3f, -1f), 25f, 0.01f));
				probes.Add((new float3(200f, -6f, 6.0f), new float3(1f, 2f, -1f), 25f, 0.01f));
				probes.Add((new float3(200f, 6f, 2.2f), new float3(-1f, -2f, -1f), 20f, 0.01f));
				// Immediate jittered revisits of Wave B (must hit evicted-and-refilled slots with mesh contacts!)
				for (var k = waveBStart; k < waveBStart + 6; k++) {
					var p = probes[k];
					probes.Add((p.pos + new float3(0.01f, 0.01f, 0f), p.vel, p.rad, p.dt));
				}

				// First verify Cup 0 alone shrinks dt on Probe 0 while Cup 1 is still in range
				var p0 = probes[0];
				var b0 = new BallState { Id = 1, Position = p0.pos, Velocity = p0.vel, Radius = p0.rad };
				var dtCup0Only = p0.dt;
				cycleCup0Only.ResetCupTest(1);
				cycleCup0Only.CollectCups(ref stCups, in b0, 0, ref dtCup0Only);
				Assert.That(dtCup0Only, Is.LessThan(p0.dt), "Cup 0 alone must shrink dt on Probe 0");
				var reachAfterCup0 = p0.rad + math.length(p0.vel) * dtCup0Only + 0.001f;
				Assert.That(math.length(p0.pos.xy - cupSpecs[1].center.xy), Is.LessThan(UnifiedCup.Hole + reachAfterCup0),
					"Cup 1 must remain in range after Cup 0 shrinks dt");

				int cacheHits = 0, cacheMisses = 0, meshContactsOnHit = 0, meshContactsOnMiss = 0;
				for (var idx = 0; idx < probes.Count; idx++) {
					var (pos, vel, rad, initDt) = probes[idx];
					var ball = new BallState { Id = 1, Position = pos, Velocity = vel, Radius = rad };

					// Predict cache hits/misses using production FindCupSweepSlot before CollectCups runs
					var anyHit = false;
					var anyMiss = false;
					var reachPrev = rad + math.length(vel) * initDt + 0.001f;
					var extPrev = UnifiedCup.Hole + reachPrev;
					foreach (var (_, center, orient) in cupSpecs) {
						var d = pos - center;
						if (d.z > reachPrev || d.z < -extPrev || math.lengthsq(d.xy) > extPrev * extPrev) continue;
						var local = new float3(math.mul(math.transpose(float2x2.Rotate(math.radians(orient))), d.xy), d.z);
						if (cycle.FindCupSweepSlot(local, reachPrev) >= 0) { cacheHits++; anyHit = true; }
						else { cacheMisses++; anyMiss = true; }
					}

					var dtFast = initDt;
					cycle.ResetCupTest(1);
					cycle.CollectCups(ref stCups, in ball, 0, ref dtFast);

					var dtRef = initDt;
					var probeMeshContacts = 0;
					cycleRef.ResetCupTest(1);
					RefCollectCups(in ball, ref dtRef, ref probeMeshContacts);
					if (anyHit && !anyMiss) meshContactsOnHit += probeMeshContacts;
					if (anyMiss && !anyHit) meshContactsOnMiss += probeMeshContacts;

					Assert.That(dtFast, Is.EqualTo(dtRef).Within(1e-7f), $"Probe {idx} dt mismatch");
					var got = cycle.Contacts;
					var exp = cycleRef.Contacts;
					Assert.That(got.Length, Is.EqualTo(exp.Length), $"Probe {idx} contact count mismatch");
					for (var ci = 0; ci < got.Length; ci++) {
						var gc = got[ci];
						var ec = exp[ci];
						Assert.That(gc.ItemId, Is.EqualTo(ec.ItemId), $"Probe {idx} contact {ci} ItemId");
						Assert.That(math.length(gc.Normal - ec.Normal), Is.LessThan(1e-6), $"Probe {idx} contact {ci} Normal");
						Assert.That(gc.GeometricDepth, Is.EqualTo(ec.GeometricDepth).Within(1e-10), $"Probe {idx} contact {ci} GeometricDepth");
						Assert.That(gc.IncomingSpeed, Is.EqualTo(ec.IncomingSpeed).Within(1e-6), $"Probe {idx} contact {ci} IncomingSpeed");
						Assert.That(gc.Law.Hertz, Is.EqualTo(ec.Law.Hertz).Within(1e-9 * ec.Law.Hertz), $"Probe {idx} contact {ci} Law.Hertz");
					}
				}
				Assert.That(cacheHits, Is.GreaterThan(0), "Expected > 0 cache hits");
				Assert.That(cacheMisses, Is.GreaterThan(UnifiedZones.CupSweepSlots), "Expected > 8 misses (evictions)");
				Assert.That(meshContactsOnHit, Is.GreaterThan(0), "Expected mesh contacts on pure cache-hit probes");
				Assert.That(meshContactsOnMiss, Is.GreaterThan(0), "Expected mesh contacts on pure cache-miss probes");
			} finally {
				cycleCup0Only.Dispose();
				if (hasColliders0) colliders0.Dispose();
				colRef0.Dispose();
				transforms0.Dispose();
				cycleRef.Dispose();
				cycle.Dispose();
				if (hasColliders) colliders.Dispose();
				colRef.Dispose();
				transforms.Dispose();
				refFaces.Dispose();
				refBounds.Dispose();
			}

			// 2. Verify UnifiedCup.Advance against independent HEAD reference (enter, occupied, frozen, NaN, hysteresis, exit) + carried Kick arc
			using var rig = new Rig(unified: true);
			using var rigRef = new Rig(unified: true);
			rig.Put(new float3(0, 0, 25), id: 1);
			rig.Put(new float3(0, 0, 25), id: 2);
			rigRef.Put(new float3(0, 0, 25), id: 1);
			rigRef.Put(new float3(0, 0, 25), id: 2);
			ref var stFast = ref rig.Context.UpdateState();
			ref var stRef = ref rigRef.Context.UpdateState();
			Assert.That(stFast.Balls.TryGetEntryIndex(1, out var e1F), Is.True);
			Assert.That(stFast.Balls.TryGetEntryIndex(2, out var e2F), Is.True);
			Assert.That(stRef.Balls.TryGetEntryIndex(1, out var e1R), Is.True);
			Assert.That(stRef.Balls.TryGetEntryIndex(2, out var e2R), Is.True);
			var bodiesF = new NativeList<UnifiedBall>(2, Allocator.Temp);
			try {
				bodiesF.Add(new UnifiedBall { Id = 1, Entry = e1F, InvMass = 1 });
				bodiesF.Add(new UnifiedBall { Id = 2, Entry = e2F, InvMass = 1 });
				var cupFast = new UnifiedCup(new float3(0, 0, 0), 45f);
				var cupRef = new UnifiedCup(new float3(0, 0, 0), 45f);
				var colFast = default(KickerCollisionState);
				var colRefState = default(KickerCollisionState);
				const int item = 10;

				void RunRefAdvance(ref UnifiedCup cup, ref KickerCollisionState col, ref PhysicsState st, int[] entries)
				{
					for (var i = 0; i < entries.Length; i++) {
						ref var ball = ref st.Balls.GetValueByEntryIndex(entries[i]);
						var delta = ball.Position - cup.Center;
						var was = st.InsideOfs.IsInsideOf(item, ball.Id);
						var now = math.lengthsq(delta.xy) < UnifiedCup.Hole * UnifiedCup.Hole && delta.z >= 0 &&
							delta.z <= ball.Radius - (was ? 7.15f : 10.15f) * UnifiedCup.Mm;
						if (was == now) continue;
						if (now) {
							if (col.HasBall || ball.IsFrozen) continue;
							st.InsideOfs.SetInsideOf(item, ball.Id);
							col.BallId = col.LastCapturedBallId = ball.Id;
						} else {
							st.InsideOfs.SetOutsideOf(item, ball.Id);
							if (col.BallId == ball.Id) col.BallId = 0;
						}
						st.EventQueue.Enqueue(new EventData(now ? EventId.HitEventsHit : EventId.HitEventsUnhit, item, ball.Id, true));
					}
				}

				var cases = new (float3 p1, bool f1, float3 p2, bool f2)[] {
					// Both outside on playfield (empty cup fast path, must not pollute _bitLookup)
					(new float3(0, 0, 25f), false, new float3(50, 0, 25f), false),
					// NaN position on empty cup must NOT capture
					(new float3(float.NaN, 0f, float.NaN), false, new float3(50, 0, 25f), false),
					// Frozen ball 1 at seat depth (empty cup, must NOT capture)
					(new float3(0, 0, 25f - UnifiedCup.Seat), true, new float3(50, 0, 25f), false),
					// Ball 1 unfrozen at seat depth -> enters cup; ball 2 at seat depth -> blocked by HasBall
					(new float3(0, 0, 25f - UnifiedCup.Seat), false, new float3(2, 0, 25f - UnifiedCup.Seat), false),
					// Ball 1 rises into hysteresis band (between 10.15mm and 7.15mm) -> stays inside
					(new float3(0, 0, 25f - 8.5f * UnifiedCup.Mm), false, new float3(50, 0, 25f), false),
					// Ball 1 exits above 7.15mm -> fires Unhit and clears BallId; ball 2 enters on same step
					(new float3(0, 0, 25f - 6.0f * UnifiedCup.Mm), false, new float3(0, 0, 25f - UnifiedCup.Seat), false),
					// Ball 2 exits outside hole radius
					(new float3(50, 0, 25f), false, new float3(UnifiedCup.Hole + 2f, 0, 25f - UnifiedCup.Seat), false),
				};

				for (var step = 0; step < cases.Length; step++) {
					var (p1, f1, p2, f2) = cases[step];
					stFast.Balls.GetValueByEntryIndex(e1F).Position = p1;
					stFast.Balls.GetValueByEntryIndex(e1F).IsFrozen = f1;
					stFast.Balls.GetValueByEntryIndex(e2F).Position = p2;
					stFast.Balls.GetValueByEntryIndex(e2F).IsFrozen = f2;
					stRef.Balls.GetValueByEntryIndex(e1R).Position = p1;
					stRef.Balls.GetValueByEntryIndex(e1R).IsFrozen = f1;
					stRef.Balls.GetValueByEntryIndex(e2R).Position = p2;
					stRef.Balls.GetValueByEntryIndex(e2R).IsFrozen = f2;

					cupFast.Advance(ref stFast, ref colFast, item, ref bodiesF, 0.01f);
					RunRefAdvance(ref cupRef, ref colRefState, ref stRef, new[] { e1R, e2R });

					Assert.That(colFast.BallId, Is.EqualTo(colRefState.BallId), $"Step {step} BallId");
					Assert.That(stFast.InsideOfs.IsInsideOfReadOnly(item, 1), Is.EqualTo(stRef.InsideOfs.IsInsideOfReadOnly(item, 1)), $"Step {step} Inside(1)");
					Assert.That(stFast.InsideOfs.IsInsideOfReadOnly(item, 2), Is.EqualTo(stRef.InsideOfs.IsInsideOfReadOnly(item, 2)), $"Step {step} Inside(2)");
					Assert.That(rig.Context.EventQueue.Ref.Count, Is.EqualTo(rigRef.Context.EventQueue.Ref.Count), $"Step {step} EventCount");
					while (rig.Context.EventQueue.Ref.TryDequeue(out var evF)) {
						Assert.That(rigRef.Context.EventQueue.Ref.TryDequeue(out var evR), Is.True);
						Assert.That(evF.EventId, Is.EqualTo(evR.EventId), $"Step {step} EventId");
						Assert.That(evF.BallId, Is.EqualTo(evR.BallId), $"Step {step} BallId");
					}
					if (step == 0) {
						Assert.That(stFast.InsideOfs.TryGetBitIndex(1, out _), Is.False);
						Assert.That(stFast.InsideOfs.TryGetBitIndex(2, out _), Is.False);
					}
				}

				// Verify carried Kick arc advances ball smoothly to launch velocity and releases IsFrozen
				ref var kickBall = ref stFast.Balls.GetValueByEntryIndex(e1F);
				kickBall.Position = new float3(0, 0, 25f - UnifiedCup.Seat);
				kickBall.IsFrozen = false;
				var launch = new float3(0, -12f, 12f);
				cupFast.Kick(ref kickBall, launch);
				Assert.That(cupFast.Carried, Is.EqualTo(1));
				Assert.That(kickBall.IsFrozen, Is.True);
				for (var s = 0; s < 50 && cupFast.Carried != 0; s++) {
					var stepDt = 0.05f;
					cupFast.Limit(ref stepDt);
					cupFast.Advance(ref stFast, ref colFast, item, ref bodiesF, stepDt);
				}
				Assert.That(cupFast.Carried, Is.EqualTo(0));
				Assert.That(stFast.Balls.GetValueByEntryIndex(e1F).IsFrozen, Is.False);
				Assert.That(math.length(stFast.Balls.GetValueByEntryIndex(e1F).Velocity - launch), Is.LessThan(1e-5f));
			} finally {
				bodiesF.Dispose();
			}

			// 3. Full simulation smoke check: ball rolls into physical cup, settles, then kicks out
			using var simRig = new Rig(cup: true);
			simRig.Put(new float3(0, -15, 25), new float3(0, 4, 0), id: 1);
			simRig.Run(180);
			Assert.That(simRig.Ball().Position.z, Is.LessThan(25f - 9f * UnifiedCup.Mm));
			Assert.That(simRig.Context.KickerStates.Ref[10].Collision.BallId, Is.EqualTo(1));
			var kickedBall = simRig.Ball();
			var kState = simRig.Context.KickerStates.Ref[10];
			kState.Cup.Kick(ref kickedBall, new float3(20f, 0f, 0f));
			kState.Collision.BallId = 0;
			simRig.Context.KickerStates.Ref[10] = kState;
			simRig.Context.BallStates.Ref[1] = kickedBall;
			simRig.Run(30);
			Assert.That(simRig.Ball().IsFrozen, Is.False);
			Assert.That(simRig.Context.KickerStates.Ref[10].Collision.BallId, Is.EqualTo(0));
			Assert.That(simRig.Context.InsideOfs.IsInsideOfReadOnly(10, 1), Is.False);
		}

		[Test]
		public void DropTargetRelativeCacheAndStrokeMatchReference()
		{
			// 1. Verify UnifiedDrop.Begin / Hit / Limit / Advance with NativeList<int2> entry indices,
			// covering RaiseDelay, Speed==0, HitEvent during wait and while moving, re-hit mid-raise,
			// and two targets finishing in the same Advance (RemoveAtSwapBack).
			using var rig = new Rig(drop: true);
			rig.Context.DropTargetStates.Ref[5] = new DropTargetState(5,
				new DropTargetStaticState { Speed = 2f, RaiseDelay = 10, UseHitEvent = true },
				new DropTargetAnimationState { DropDistance = 50f, ZOffset = -50f, IsDropped = true, MoveAnimation = true, MoveDown = false, TimeStamp = 100 });
			rig.Context.DropTargetStates.Ref[6] = new DropTargetState(6,
				new DropTargetStaticState { Speed = 0f, RaiseDelay = 0, UseHitEvent = true },
				new DropTargetAnimationState { DropDistance = 40f, ZOffset = 0f, HitEvent = true });
			rig.Context.DropTargetStates.Ref[7] = new DropTargetState(7,
				new DropTargetStaticState { Speed = 2f, RaiseDelay = 10, UseHitEvent = true },
				new DropTargetAnimationState { DropDistance = 20f, ZOffset = -20f, IsDropped = true, MoveAnimation = true, MoveDown = false, TimeStamp = 100, HitEvent = true });
			rig.Context.DropTargetStates.Ref[8] = new DropTargetState(8,
				new DropTargetStaticState { Speed = 2f, RaiseDelay = 0, UseHitEvent = true },
				new DropTargetAnimationState { DropDistance = 20f, ZOffset = -20f, IsDropped = true, MoveAnimation = true, MoveDown = false, TimeStamp = 0 });

			var moving = new NativeList<int2>(4, Allocator.Temp);
			try {
				ref var st = ref rig.Context.UpdateState();
				// At t=105: item 5 waiting (non-solid), item 6 HitEvent -> moving with Speed=0,
				// item 7 has HitEvent while already MoveAnimation=true (waiting) -> MoveDown=true without duplicate entry,
				// item 8 rising immediately.
				UnifiedDrop.Begin(ref st, ref moving, 105);
				Assert.That(moving.Length, Is.EqualTo(2)); // items 6 and 8 (item 7's HitEvent while MoveAnimation=true keeps legacy quirk)
				Assert.That(st.DropTargetStates.GetValueByRef(7).Animation.MoveDown, Is.True);
				Assert.That(UnifiedDrop.Sample(in st.DropTargetStates.GetValueByRef(5), out _, out _), Is.False);
				Assert.That(UnifiedDrop.Sample(in st.DropTargetStates.GetValueByRef(4), out var off4, out var spd4), Is.True);
				Assert.That(off4, Is.EqualTo(0f));
				Assert.That(spd4, Is.EqualTo(0f));

				// At t=112: items 5, 6, 7, 8 are all active in moving
				UnifiedDrop.Begin(ref st, ref moving, 112);
				Assert.That(moving.Length, Is.EqualTo(4));
				Assert.That(UnifiedDrop.Sample(in st.DropTargetStates.GetValueByRef(5), out var off5, out var spd5), Is.True);
				Assert.That(off5, Is.EqualTo(-50f));
				Assert.That(spd5, Is.EqualTo(20f).Within(1e-6f));

				// Limit clamps dt to shortest positive remaining stroke (item 8: 20 / 20 = 1.0)
				var dt = 10f;
				UnifiedDrop.Limit(ref st, ref moving, ref dt);
				Assert.That(dt, Is.EqualTo(1.0f).Within(1e-6f));

				// Advance 1.0: item 8 finishes raising AND item 7 finishes dropping in the same Advance (tests RemoveAtSwapBack),
				// while item 5 rises from -50 to -30.
				UnifiedDrop.Advance(ref st, ref moving, 1.0f);
				Assert.That(st.DropTargetStates.GetValueByRef(8).Animation.IsDropped, Is.False);
				Assert.That(st.DropTargetStates.GetValueByRef(8).Animation.ZOffset, Is.EqualTo(0f));
				Assert.That(st.DropTargetStates.GetValueByRef(7).Animation.IsDropped, Is.True);
				Assert.That(st.DropTargetStates.GetValueByRef(7).Animation.ZOffset, Is.EqualTo(-20f));
				Assert.That(st.DropTargetStates.GetValueByRef(5).Animation.ZOffset, Is.EqualTo(-30f).Within(1e-5f));
				Assert.That(moving.Length, Is.EqualTo(2)); // items 5 and 6 remain

				// Re-hit item 5 mid-raise -> reverses downward without duplicating entry, then completes drop
				Assert.That(st.DropTargetStates.TryGetEntryIndex(5, out var e5), Is.True);
				UnifiedDrop.Hit(ref st.DropTargetStates.GetValueByEntryIndex(e5).Animation, 5, e5, ref moving);
				Assert.That(moving.Length, Is.EqualTo(2));
				Assert.That(st.DropTargetStates.GetValueByRef(5).Animation.MoveDown, Is.True);
				UnifiedDrop.Advance(ref st, ref moving, 1.0f);
				Assert.That(st.DropTargetStates.GetValueByRef(5).Animation.IsDropped, Is.True);
				Assert.That(st.DropTargetStates.GetValueByRef(5).Animation.ZOffset, Is.EqualTo(-50f).Within(1e-5f));
				Assert.That(moving.Length, Is.EqualTo(1)); // only Speed==0 item 6 remains
				var sawDropped5 = false;
				var sawDropped7 = false;
				var sawRaised8 = false;
				while (rig.Context.EventQueue.Ref.TryDequeue(out var ev)) {
					if (ev.EventId == EventId.TargetEventsDropped && ev.ItemId == 5) sawDropped5 = true;
					if (ev.EventId == EventId.TargetEventsDropped && ev.ItemId == 7) sawDropped7 = true;
					if (ev.EventId == EventId.TargetEventsRaised && ev.ItemId == 8) sawRaised8 = true;
				}
				Assert.That(sawDropped5 && sawDropped7 && sawRaised8, Is.True);
			} finally {
				moving.Dispose();
			}

			// 2. Per-tick comparison against uncached reference rig (BroadPhase invalidated every tick)
			// using Z-sensitive drop geometry (sloped Triangle, Line3D top edge, Point corner, back Primitive).
			using var cachedRig = new Rig(drop: true, slopedDrop: true);
			using var refRig = new Rig(drop: true, slopedDrop: true);

			void SetupPhase(float3 ballPos, float3 ballVel, DropTargetAnimationState anim)
			{
				foreach (var r in new[] { cachedRig, refRig }) {
					var s = r.Context.DropTargetStates.Ref[4];
					s.Animation = anim;
					r.Context.DropTargetStates.Ref[4] = s;
					r.Put(ballPos, ballVel, id: 1);
					while (r.Context.EventQueue.Ref.TryDequeue(out _)) { }
					r.Context.PhysicsCycle.Counters = default;
					r.Context.PhysicsCycle.InvalidateBroadPhaseForTest();
				}
			}

			(int cachedDropHits, int refDropHits, int firstMoveDownTick, int firstMoveDownIters) AssertTicksMatch(int ticks)
			{
				var cachedDropHits = 0;
				var refDropHits = 0;
				var firstMoveDownTick = -1;
				var firstMoveDownIters = 0;
				for (var t = 0; t < ticks; t++) {
					refRig.Context.PhysicsCycle.InvalidateBroadPhaseForTest();
					cachedRig.Run(1);
					refRig.Run(1);
					var cc = cachedRig.Context.PhysicsCycle.Counters;
					var rc = refRig.Context.PhysicsCycle.Counters;
					cachedDropHits += cc.Triangle + cc.Line3D + cc.Point;
					refDropHits += rc.Triangle + rc.Line3D + rc.Point;
					var cb = cachedRig.Ball();
					var rb = refRig.Ball();
					Assert.That(cb.Position.x, Is.EqualTo(rb.Position.x).Within(1e-4f), $"tick {t} pos.x");
					Assert.That(cb.Position.y, Is.EqualTo(rb.Position.y).Within(1e-4f), $"tick {t} pos.y");
					Assert.That(cb.Position.z, Is.EqualTo(rb.Position.z).Within(1e-4f), $"tick {t} pos.z");
					Assert.That(cb.Velocity.x, Is.EqualTo(rb.Velocity.x).Within(1e-3f), $"tick {t} vel.x");
					Assert.That(cb.Velocity.y, Is.EqualTo(rb.Velocity.y).Within(1e-3f), $"tick {t} vel.y");
					Assert.That(cb.Velocity.z, Is.EqualTo(rb.Velocity.z).Within(1e-3f), $"tick {t} vel.z");
					var cd = cachedRig.Context.DropTargetStates.Ref[4].Animation;
					var rd = refRig.Context.DropTargetStates.Ref[4].Animation;
					if (firstMoveDownTick < 0 && cd.MoveDown) {
						firstMoveDownTick = t;
						firstMoveDownIters = cc.Iterations;
					}
					Assert.That(cd.ZOffset, Is.EqualTo(rd.ZOffset).Within(1e-5f), $"tick {t} ZOffset");
					Assert.That(cd.IsDropped, Is.EqualTo(rd.IsDropped), $"tick {t} IsDropped");
					Assert.That(cd.MoveDown, Is.EqualTo(rd.MoveDown), $"tick {t} MoveDown");
					Assert.That(cd.MoveAnimation, Is.EqualTo(rd.MoveAnimation), $"tick {t} MoveAnimation");
					while (refRig.Context.EventQueue.Ref.TryDequeue(out var rev)) {
						Assert.That(cachedRig.Context.EventQueue.Ref.TryDequeue(out var cev), Is.True, $"tick {t} missing event {rev.EventId}");
						Assert.That(cev.EventId, Is.EqualTo(rev.EventId), $"tick {t} event id");
						Assert.That(cev.ItemId, Is.EqualTo(rev.ItemId), $"tick {t} event item");
					}
					Assert.That(cachedRig.Context.EventQueue.Ref.IsEmpty, Is.True, $"tick {t} extra event");
				}
				return (cachedDropHits, refDropHits, firstMoveDownTick, firstMoveDownIters);
			}

			// Phase A: Resting ball just clear of rising sloped target (gap ~1.9 > dropReach ~0.401).
			// Analytical first contact: 3 wait ticks (RaiseDelay=3) + 6 rising ticks: (23 - zOff)/sqrt(2) <= 25.001
			// => zOff >= -12.357, crossed during tick 9 (zOff: -12.6 -> -12.2 at +0.4/tick). Substituting reach (0.001)
			// for dropReach would skip Near() splitting on tick 9 and delay first contact to tick 10 with Iterations == 1 on tick 9.
			SetupPhase(new float3(-18f, 0f, 25f), float3.zero, new DropTargetAnimationState {
				DropDistance = 50f, ZOffset = -15f, IsDropped = true, MoveAnimation = true, MoveDown = false, TimeStamp = 0
			});
			var phaseA = AssertTicksMatch(30);
			Assert.That(phaseA.firstMoveDownTick, Is.EqualTo(9), "rising target must split and hit on analytical tick 9 (3 RaiseDelay + 6 rising)");
			Assert.That(phaseA.firstMoveDownIters, Is.GreaterThan(1), "arrival tick must split dt via Near() rather than overshooting");
			Assert.That(cachedRig.Ball().Velocity.x, Is.LessThan(-0.01f), "rising target must strike resting ball");
			Assert.That(cachedRig.Ball().Position.x, Is.LessThan(-18.01f), "resting ball must be displaced by rising target");
			Assert.That(cachedRig.Context.DropTargetStates.Ref[4].Animation.MoveDown, Is.True, "rising target must register hit and reverse");
			Assert.That(phaseA.cachedDropHits, Is.LessThan(phaseA.refDropHits),
				"relative-frame cache must skip drop-target Triangle/Line3D/Point hit tests while gap > dropReach");

			// Phase B: Slow ball approaching stationary raised sloped target from gap ~3 -> warms cache, strikes, slows & triggers drop.
			SetupPhase(new float3(-26f, 0f, 25f), new float3(2f, 0f, 0f), new DropTargetAnimationState {
				DropDistance = 50f, ZOffset = 0f, IsDropped = false, MoveAnimation = false
			});
			var phaseB = AssertTicksMatch(40);
			Assert.That(cachedRig.Ball().Velocity.x, Is.LessThan(1.5f), "ball must decelerate on striking raised sloped drop target");
			Assert.That(cachedRig.Context.DropTargetStates.Ref[4].Animation.MoveDown || cachedRig.Context.DropTargetStates.Ref[4].Animation.IsDropped, Is.True,
				"raised drop target must drop when struck");
			Assert.That(phaseB.cachedDropHits, Is.LessThan(phaseB.refDropHits),
				"stationary drop-target cache must skip drop-target hit tests during approach");

			// Phase C: Dropped target (non-solid) -> ball rolls straight through matching uncached reference.
			SetupPhase(new float3(-15f, 0f, 25f), new float3(10f, 0f, 0f), new DropTargetAnimationState {
				DropDistance = 50f, ZOffset = -50f, IsDropped = true, MoveAnimation = false
			});
			AssertTicksMatch(35);
			Assert.That(cachedRig.Ball().Position.x, Is.GreaterThan(15f));
		}

		[Test]
		public void RollingObserveResetsFrozenBallBetweenSubsteps()
		{
			using var rig = new Rig(unified: true);
			rig.Put(new float3(0, 0, 25), new float3(10, 0, 0), id: 1);
			ref var state = ref rig.Context.UpdateState();
			var initRolling = new RollingBallState {
				BallId = 1, Supported = true, ReservedSupport = true, SupportItemId = 1,
				Surface = 1, ReservedSurface = 1, LastSupportTime = 0.01
			};
			initRolling.History.Add(new RollingSample { Time = 0.01, Surface = 1, Weight = 1f });
			state.Rolling.Balls[1] = initRolling;
			Assert.That(state.Rolling.Balls.TryGetEntryIndex(1, out var rollingIdx), Is.True);
			var writesBefore = state.Rolling.Transitions.Cursors[1];

			var contacts = new NativeList<ContactBufferElement>(4, Allocator.Temp);
			var candidates = new NativeList<RollingCandidate>(4, Allocator.Temp);
			var owners = new NativeList<int>(4, Allocator.Temp);
			try {
				// Seed pre-freeze candidates for ball 1 interleaved with ball 2 to verify order-preserving removal.
				candidates.Add(new RollingCandidate { Surface = 2, ItemId = 20, Weight = 1f, Speed = 5f });
				owners.Add(2);
				candidates.Add(new RollingCandidate { Surface = 1, ItemId = 1, Weight = 2f, Speed = 10f });
				owners.Add(1);
				candidates.Add(new RollingCandidate { Surface = 3, ItemId = 30, Weight = 1f, Speed = 5f });
				owners.Add(2);

				// Intermediate substep observes ball frozen (e.g. cup kick arm)
				ref var b = ref state.Balls.GetValueByRef(1);
				b.IsFrozen = true;
				RollingPhysics.Observe(ref state, ref contacts, ref candidates, 0.005f, 0.015, owners, finish: false);
				ref var midRolling = ref state.Rolling.Balls.GetValueByEntryIndex(rollingIdx);
				Assert.That(midRolling.Supported, Is.False);
				Assert.That(midRolling.ReservedSupport, Is.False);
				Assert.That(midRolling.History.Length, Is.EqualTo(0));
				Assert.That(candidates.Length, Is.EqualTo(2));
				Assert.That(owners.Length, Is.EqualTo(2));
				Assert.That(candidates[0].Surface, Is.EqualTo(2));
				Assert.That(candidates[1].Surface, Is.EqualTo(3));
				Assert.That(owners[0], Is.EqualTo(2));
				Assert.That(owners[1], Is.EqualTo(2));

				// Ball releases before final substep of the same tick with no contacts, even past SeamSeconds
				b.IsFrozen = false;
				RollingPhysics.Observe(ref state, ref contacts, ref candidates, 0.005f, 0.25, owners, finish: true);
				ref var endRolling = ref state.Rolling.Balls.GetValueByEntryIndex(rollingIdx);
				Assert.That(endRolling.Supported, Is.False);
				Assert.That(endRolling.ReservedSupport, Is.False);
				Assert.That(state.Rolling.Transitions.Cursors[1], Is.EqualTo(writesBefore),
					"no spurious arrival or departure transition should be emitted after mid-tick frozen reset");
			} finally {
				owners.Dispose();
				candidates.Dispose();
				contacts.Dispose();
			}
		}

		[Test]
		public void BackedRubberEnergyMatchesForce()
		{
			var law = UnifiedContactLaw.Create(ItemType.Flipper, 25 * UnifiedContactLaw.Length);
			foreach (var d in new[] { 1e-5, 0.0008, 0.001, 0.0025 }) {
				Assert.That(law.Chord(d - 1e-9, d + 1e-9), Is.EqualTo(law.Force(d)).Within(1e-5));
			}
		}

		[TestCase(false)]
		[TestCase(true)]
		public void MeasureSupportedBalls(bool unified)
		{
			using var rig = new Rig(unified);
			for (var i = 1; i <= 4; i++) rig.Put(new float3(i * 80, 0, 25), id: i);
			rig.Run(100);
			var watch = Stopwatch.StartNew();
			rig.Run(5000);
			watch.Stop();
			TestContext.WriteLine($"Rounds={rig.Context.PhysicsCycle.UnifiedRounds}, halvings={rig.Context.PhysicsCycle.UnifiedHalvings}");
			TestContext.WriteLine($"Unified={unified}, four balls, {watch.Elapsed.TotalMilliseconds / 5:F2} us/tick");
			Assert.That(rig.Ball().Position.z, Is.EqualTo(25).Within(0.1));
		}
	}
}
