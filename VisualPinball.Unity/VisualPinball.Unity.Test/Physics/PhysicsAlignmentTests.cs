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

using NativeTrees;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using VisualPinball.Engine.Common;
using VisualPinball.Engine.Game;
using VisualPinball.Engine.Math;
using VisualPinball.Engine.VPT;

namespace VisualPinball.Unity.Test
{
	/// <summary>
	/// Physics fixes ported from Visual Pinball, mostly its FIX_PHYSICS path.
	/// </summary>
	public class PhysicsAlignmentTests
	{
		private const float Tolerance = 1e-5f;

		#region Wall touch band

		[Test]
		public void SlowWallTouchIsAContact()
		{
			// wall along y, facing +x
			var wall = new LineCollider(new float2(0f, 100f), new float2(0f, -100f), 0f, 50f, new ColliderInfo { ItemId = 1 });
			var ball = new BallState {
				Mass = 1f,
				Radius = 25f,
				Position = new float3(25.02f, 0f, 25f), // 0.02 off the wall: inside the touch band
				Velocity = new float3(-0.05f, 0f, 0f), // slower than ContactVel
			};
			var insideOfs = default(InsideOfs);
			var collEvent = new CollisionEventData();

			var hitTime = wall.HitTest(ref collEvent, ref insideOfs, in ball, PhysicsConstants.PhysFactor);

			Assert.That(hitTime, Is.Zero, "a slow touch is a contact now, not a collision at a remapped time");
			Assert.That(collEvent.IsContact, Is.True);
			Assert.That(collEvent.HitOrgNormalVelocity, Is.EqualTo(-0.05f).Within(Tolerance));
			Assert.That(collEvent.HitDistance, Is.EqualTo(0.02f).Within(1e-4f));
		}

		#endregion

		#region Contact friction

		private static readonly float3 DownGravity = new(0f, 0f, -1f);

		[TestCase(1f)]
		[TestCase(4f)]
		public void RestingContactVelocityGainIsMassIndependent(float mass)
		{
			var ball = new BallState { Mass = mass, Radius = 25f };
			var floor = new CollisionEventData { ColliderId = 1, HitNormal = new float3(0f, 0f, 1f) };

			BallCollider.HandleStaticContact(ref ball, in floor, 0f, 0.1f, in DownGravity, float3.zero);

			Assert.That(ball.Velocity.z, Is.EqualTo(0.1f).Within(Tolerance),
				"the contact cancels one step of gravity, it must not throw a heavy ball off its support");
		}

		[Test]
		public void BallSurfaceAccelerationIsMassIndependent()
		{
			var ball = new BallState { Mass = 4f, Radius = 25f };

			var acceleration = BallState.SurfaceAcceleration(in ball, new float3(0f, 0f, -25f), in DownGravity);

			AssertFloat3(acceleration, DownGravity);
		}

		[Test]
		public void BallSlidingAlongAWallIsBrakedByWallFriction()
		{
			// the ball approaches the wall slowly while sliding along it; gravity is parallel to
			// the wall, so a cone bounded by gravity alone has no budget at all, and the static
			// branch would only push along gravity
			var ball = new BallState { Mass = 1f, Radius = 25f, Velocity = new float3(-0.05f, 5f, 0f) };
			var wall = new CollisionEventData {
				ColliderId = 1,
				HitNormal = new float3(1f, 0f, 0f),
				HitOrgNormalVelocity = -0.05f,
			};
			var frictionVelocity = ball.Velocity;
			var frictionAngularMomentum = ball.AngularMomentum;

			BallCollider.HandleStaticContact(ref ball, in wall, 0.3f, 0.1f, in DownGravity, float3.zero,
				in DownGravity, in frictionVelocity, in frictionAngularMomentum);

			Assert.That(ball.Velocity.x, Is.EqualTo(0f).Within(Tolerance), "the approach is cancelled");
			Assert.That(ball.Velocity.y, Is.EqualTo(5f - 0.3f * 0.05f).Within(Tolerance),
				"kinetic friction bounded by mu times the normal impulse brakes the slide");
			Assert.That(ball.Velocity.z, Is.EqualTo(0f).Within(Tolerance), "no static friction along gravity");
			Assert.That(ball.AngularMomentum.z, Is.Not.EqualTo(0f), "wall friction spins the ball");
		}

		[Test]
		public void SupportContactKeepsTheStaticFrictionQuench()
		{
			// on a support, a residual normal velocity below 0.025 after the normal solve still
			// selects the static branch: friction counters the tangential gravity of the 6 degree
			// slope, not the slide (VPX's spin quench, kept for supports)
			var slope = math.radians(6f);
			var gravity = new float3(0f, math.sin(slope), -math.cos(slope));
			var ball = new BallState { Mass = 1f, Radius = 25f, Velocity = new float3(2f, 0f, -0.2f) };
			var floor = new CollisionEventData { ColliderId = 1, HitNormal = new float3(0f, 0f, 1f) };
			var frictionVelocity = ball.Velocity;
			var frictionAngularMomentum = ball.AngularMomentum;

			BallCollider.HandleStaticContact(ref ball, in floor, 0.3f, 0.1f, in gravity, float3.zero,
				in gravity, in frictionVelocity, in frictionAngularMomentum);

			Assert.That(ball.Velocity.x, Is.EqualTo(2f).Within(Tolerance));
			// with I = 2/5 m r^2 the impulse denominator is 3.5 / m
			Assert.That(ball.Velocity.y, Is.EqualTo(-0.1f * math.sin(slope) / 3.5f).Within(Tolerance));
		}

		[Test]
		public void SlidingFrictionRemovesASmallSlipInOneStep()
		{
			// VPX applied a tenth of the slip-removing impulse per 0.1 step (dTime times it)
			var ball = new BallState { Mass = 1f, Radius = 25f, Velocity = new float3(0.05f, 0f, 0f) };
			var floor = new CollisionEventData { ColliderId = 1, HitNormal = new float3(0f, 0f, 1f) };
			var frictionVelocity = ball.Velocity;
			var frictionAngularMomentum = ball.AngularMomentum;

			BallCollider.HandleStaticContact(ref ball, in floor, 1f, 0.1f, in DownGravity, float3.zero,
				in DownGravity, in frictionVelocity, in frictionAngularMomentum);

			Assert.That(TangentialSlipSpeed(in ball, new float3(0f, 0f, 1f)), Is.LessThan(1e-4f),
				"a slip within the Coulomb cone is removed at once: the ball rolls");
			Assert.That(ball.Velocity.x, Is.EqualTo(0.05f * (1f - 1f / 3.5f)).Within(Tolerance));
		}

		[Test]
		public void LaterContactsOfTheSameBallSeeTheFrictionOfEarlierOnes()
		{
			var normal = new float3(0f, 0f, 1f);
			var contacts = new NativeList<ContactBufferElement>(3, Allocator.Temp);
			try {
				contacts.Add(new ContactBufferElement(7, new CollisionEventData { HitNormal = normal }));
				contacts.Add(new ContactBufferElement(7, new CollisionEventData { HitNormal = normal }));
				contacts.Add(new ContactBufferElement(8, new CollisionEventData { HitNormal = normal }));

				PhysicsCycle.PassOn(ref contacts, 0, new float3(1f, 2f, 3f), new float3(4f, 5f, 6f), true);

				AssertFloat3(contacts[0].FrictionVelocity, float3.zero);
				AssertFloat3(contacts[1].FrictionVelocity, new float3(1f, 2f, 0f), "the normal part is not slip");
				AssertFloat3(contacts[1].FrictionAngularMomentum, new float3(4f, 5f, 6f));
				AssertFloat3(contacts[1].PriorContactVelocity, new float3(1f, 2f, 0f), "a static contact passes on its friction");
				AssertFloat3(contacts[2].FrictionVelocity, float3.zero, "another ball");
			} finally {
				contacts.Dispose();
			}
		}

		#endregion

		#region Flipper contact

		private const float FlipperInertia = 1f / 3f * 80f * 80f;

		// a resting flipper with its base at the origin, the ball touching a face whose normal is +x
		private static void FlipperContact(ref BallState ball, float friction, in float3 acceleration)
		{
			var flipper = new FlipperCollider(50f, 80f, 30f, 15f, 0f, 0f, new ColliderInfo { ItemId = 1 });
			flipper.Header.Material.Friction = friction;
			var movement = new FlipperMovementState();
			var staticData = new FlipperStaticData { Inertia = FlipperInertia };
			var velocityData = new FlipperVelocityData();
			var collEvent = new CollisionEventData {
				HitNormal = new float3(1f, 0f, 0f),
				HitDistance = 0.02f,
				HitOrgNormalVelocity = math.dot(ball.Velocity, new float3(1f, 0f, 0f)),
			};
			var frictionVelocity = ball.Velocity;
			var frictionAngularMomentum = ball.AngularMomentum;
			flipper.Contact(ref ball, ref movement, in collEvent, in staticData, in velocityData, 0.1f,
				in acceleration, in acceleration, in frictionVelocity, in frictionAngularMomentum);
		}

		[Test]
		public void SpinningBallKeepsFlipperContactSupport()
		{
			var acceleration = new float3(-1f, 0f, -1f); // pressing the ball onto the face
			var still = new BallState { Mass = 1f, Radius = 25f, Position = new float3(55f, -40f, 25f), Velocity = new float3(-0.05f, 0f, 0f) };
			FlipperContact(ref still, 0f, in acceleration);
			Assert.That(still.Velocity.x, Is.GreaterThan(-0.01f), "sanity: the contact kills the approach");

			// w = 4 about z: a centripetal acceleration of w^2 r = 400 along the normal at the material point
			var spinning = still;
			spinning.Velocity = new float3(-0.05f, 0f, 0f);
			spinning.AngularMomentum = new float3(0f, 0f, 4f * spinning.Inertia);
			FlipperContact(ref spinning, 0f, in acceleration);

			Assert.That(spinning.Velocity.x, Is.GreaterThan(-0.01f), "spin must not release the contact");
		}

		[Test]
		public void FlipperStaticFrictionAddsTheFlipperInertia()
		{
			// the ball rests on the face and gravity pulls it along the face (-y): static friction
			var acceleration = new float3(-1f, -1f, 0f);
			var ball = new BallState { Mass = 1f, Radius = 25f, Position = new float3(55f, -40f, 25f), Velocity = new float3(-0.05f, 0f, 0f) };
			FlipperContact(ref ball, 10f, in acceleration);

			// rF = (30, -40), slip direction -y: the flipper term is |rF.x|^2 / I = 900 / I, the ball's 2.5
			Assert.That(ball.Velocity.y, Is.EqualTo(0.1f / (3.5f + 900f / FlipperInertia)).Within(Tolerance));
		}

		#endregion

		#region Flipper inertia

		[TestCase(21.5f, 13f, 130f)] // VPX defaults
		[TestCase(30f, 15f, 80f)]
		[TestCase(15f, 15f, 100f)]
		[TestCase(40f, 8f, 60f)]
		public void FlipperInertiaShapeMatchesTheConvexHullOfItsCircles(float baseRadius, float endRadius, float flipperRadius)
		{
			// numerically integrate r^2 over the hull of the two circles: a point is inside if it is
			// within the interpolated circle at some point between the two centers
			const float cell = 0.25f;
			double area = 0, moment = 0;
			for (var x = -baseRadius; x <= flipperRadius + endRadius; x += cell) {
				for (var y = -baseRadius; y <= baseRadius; y += cell) {
					var inside = false;
					for (var i = 0; i <= 200 && !inside; i++) {
						var t = i / 200f;
						var cx = t * flipperRadius;
						var r = math.lerp(baseRadius, endRadius, t);
						inside = (x - cx) * (x - cx) + y * y <= r * r;
					}
					if (inside) {
						area += cell * cell;
						moment += cell * cell * (x * x + y * y);
					}
				}
			}

			var shape = FlipperComponent.InertiaShape(baseRadius, endRadius, flipperRadius);

			Assert.That(shape, Is.EqualTo((float)(moment / area)).Within(1).Percent);
		}

		#endregion

		#region Ball/ball

		[Test]
		public void BallBallCollisionNormalIsTakenAtHitTime()
		{
			// an oblique hit on a resting ball: the moving ball touches it side by side at t = 1
			var resting = new BallState { Id = 1, Mass = 1f, Radius = 25f, Position = new float3(0f, 0f, 25f) };
			var moving = new BallState { Id = 2, Mass = 1f, Radius = 25f, Position = new float3(-60f, -10f, 25f), Velocity = new float3(10f, 10f, 0f) };
			var collEvent = new CollisionEventData();

			var hitTime = BallCollider.HitTest(ref collEvent, ref moving, in resting, 2f);

			Assert.That(hitTime, Is.EqualTo(1f).Within(1e-4f));
			AssertFloat3(collEvent.HitNormal, new float3(-1f, 0f, 0f), "from the hit ball towards the moving one");
		}

		[Test]
		public void SlowlyTouchingBallPairIsAContact()
		{
			var still = new BallState { Id = 1, Mass = 1f, Radius = 25f, Position = new float3(50.02f, 0f, 25f) }; // 0.02 apart
			var moving = new BallState { Id = 2, Mass = 1f, Radius = 25f, Position = new float3(0f, 0f, 25f), Velocity = new float3(0.05f, 0f, 0f) };
			var collEvent = new CollisionEventData();

			Assert.That(BallCollider.HitTest(ref collEvent, ref moving, in still, 0.1f), Is.Zero);
			Assert.That(collEvent.IsContact, Is.True);
			Assert.That(collEvent.HitOrgNormalVelocity, Is.EqualTo(-0.05f).Within(Tolerance));
			Assert.That(collEvent.HitDistance, Is.EqualTo(0.02f).Within(1e-4f));
		}

		[Test]
		public void OnlyAPathologicalBallOverlapIsACollision()
		{
			var moving = new BallState { Id = 2, Mass = 1f, Radius = 25f, Position = new float3(0f, 0f, 25f), Velocity = new float3(0.05f, 0f, 0f) };

			// the resting band: the contact drains the overlap
			var still = new BallState { Id = 1, Mass = 1f, Radius = 25f, Position = new float3(49.94f, 0f, 25f) };
			var collEvent = new CollisionEventData();
			Assert.That(BallCollider.HitTest(ref collEvent, ref moving, in still, 0.1f), Is.Zero);
			Assert.That(collEvent.IsContact, Is.True);

			// deep past it: a collision, so the displacement correction digs the balls out
			still.Position = new float3(49.4f, 0f, 25f);
			collEvent = new CollisionEventData();
			Assert.That(BallCollider.HitTest(ref collEvent, ref moving, in still, 0.1f), Is.Zero);
			Assert.That(collEvent.IsContact, Is.False);
		}

		[Test]
		public void BallContactSupportsTheBallOnTop()
		{
			var gravity = new float3(0f, 0f, -PhysicsConstants.GravityConst);
			var top = new BallState { Id = 1, Mass = 1f, Radius = 25f, Velocity = gravity * PhysicsConstants.PhysFactor };
			var bottom = new BallState { Id = 2, Mass = 1f, Radius = 25f };
			var contact = new CollisionEventData { HitNormal = new float3(0f, 0f, 1f) };

			HandleBallContact(ref top, in bottom, in contact, in gravity);

			Assert.That(top.Velocity.z, Is.EqualTo(0f).Within(Tolerance), "the step of gravity is cancelled");
		}

		[Test]
		public void TwoFreeBallsInSlowContactDoNotCancelTheirApproachTwice()
		{
			var a = new BallState { Id = 1, Mass = 1f, Radius = 25f, Velocity = new float3(0.025f, 0f, 0f) };
			var b = new BallState { Id = 2, Mass = 1f, Radius = 25f, Velocity = new float3(-0.025f, 0f, 0f) };
			var aAgainstB = new CollisionEventData { HitNormal = new float3(-1f, 0f, 0f) }; // from b towards a

			BallCollider.HandleFreeBallContact(ref a, ref b, in aAgainstB);

			Assert.That(a.Velocity.x - b.Velocity.x, Is.EqualTo(0f).Within(Tolerance), "no separation");
			Assert.That(a.Velocity.x + b.Velocity.x, Is.EqualTo(0f).Within(Tolerance), "momentum conserved");
		}

		[TestCase(1f, false)]
		[TestCase(3f, false)]
		[TestCase(3f, true)]
		public void SlowlyApproachingFreeBallsConserveMomentumThroughThePhysicsCycle(float otherMass, bool vertical)
		{
			using var harness = new PhysicsStateHarness();
			var direction = vertical ? new float3(0f, 0f, -1f) : new float3(1f, 0f, 0f);
			var a = new BallState { Id = 1, Mass = 1f, Radius = 25f, Position = new float3(0f, 0f, 75f), Velocity = 1.05f * direction };
			var b = new BallState { Id = 2, Mass = otherMass, Radius = 25f, Position = a.Position + 50f * direction, Velocity = direction };
			harness.Balls.Add(a.Id, a);
			harness.Balls.Add(b.Id, b);
			var state = harness.CreateState();
			var playfield = new GameObject("playfield");
			try {
				state.Env = new PhysicsEnv(0, playfield.AddComponent<PlayfieldComponent>(), 1f).ToStepEnv();
				SimulateBallContacts(ref state);

				var expectedVelocity = (a.Mass * a.Velocity + b.Mass * b.Velocity) / (a.Mass + b.Mass);
				AssertFloat3(harness.Balls[a.Id].Velocity, expectedVelocity, "trailing ball");
				AssertFloat3(harness.Balls[b.Id].Velocity, expectedVelocity, "leading ball");
			} finally {
				Object.DestroyImmediate(playfield);
			}
		}

		[Test]
		public void FreeBallContactFrictionTransfersMomentumBetweenTheBalls()
		{
			var a = new BallState { Id = 1, Mass = 1f, Radius = 25f, Velocity = new float3(0.05f, 1f, 0f) };
			var b = new BallState { Id = 2, Mass = 2f, Radius = 25f };
			var contact = new CollisionEventData { HitNormal = new float3(-1f, 0f, 0f) };

			BallCollider.HandleFreeBallContact(ref a, ref b, in contact);

			Assert.That(b.Velocity.y, Is.GreaterThan(0f), "friction pulls the other ball along");
			AssertFloat3(a.Mass * a.Velocity + b.Mass * b.Velocity, new float3(0.05f, 1f, 0f));
		}

		[TestCase(0.5f, 0f)] // the playfield reports a contact
		[TestCase(PhysicsConstants.GravityConst, 0f)] // an impact at the start of the step
		[TestCase(1.5625f, 0.015625f)] // the impact consumes the whole step
		public void StackedBallsKeepTheirSupportThroughThePhysicsCycle(float gravityStrength, float floorGap)
		{
			using var harness = new PhysicsStateHarness();
			var transforms = new NativeParallelHashMap<int, float4x4>(1, Allocator.Temp);
			var colliders = new ColliderReference(ref transforms, Allocator.Temp);
			var playfield = new GameObject("playfield");
			try {
				var component = playfield.AddComponent<PlayfieldComponent>();
				component.AngleTiltMin = component.AngleTiltMax = 0f;
				var env = new PhysicsEnv(0, component, gravityStrength);
				var floor = new PlaneCollider(new float3(0f, 0f, 1f), 0f, new ColliderInfo { ItemId = 1 });
				colliders.Add(floor);
				harness.SetStaticColliders(ref colliders);
				for (var i = 0; i < 3; i++) {
					var ball = new BallState {
						Id = i + 1, Mass = 1f, Radius = 25f, Position = new float3(0f, 0f, 25f + floorGap + i * 50f),
						Velocity = env.Gravity * PhysicsConstants.PhysFactor,
					};
					harness.Balls.Add(ball.Id, ball);
				}
				var state = harness.CreateState();
				state.Env = env.ToStepEnv();
				SimulateBallContacts(ref state, hasFloor: true);

				Assert.That(harness.Balls[1].Position.z, Is.GreaterThanOrEqualTo(25f - PhysicsConstants.PhysTouch));
				for (var i = 2; i <= 3; i++) {
					Assert.That(harness.Balls[i].Velocity.z, Is.EqualTo(0f).Within(Tolerance), $"ball {i}");
				}
			} finally {
				Object.DestroyImmediate(playfield);
				colliders.Dispose();
				transforms.Dispose();
			}
		}

		[TestCase(2)]
		[TestCase(3)]
		public void BallQueuesOnASlopeKeepTheirSupport(int count)
		{
			using var harness = new PhysicsStateHarness();
			var transforms = new NativeParallelHashMap<int, float4x4>(1, Allocator.Temp);
			var colliders = new ColliderReference(ref transforms, Allocator.Temp);
			var playfield = new GameObject("playfield");
			try {
				var component = playfield.AddComponent<PlayfieldComponent>();
				component.AngleTiltMin = component.AngleTiltMax = 6.5f;
				var env = new PhysicsEnv(0, component, 0.5f);
				colliders.Add(new PlaneCollider(new float3(0f, 0f, 1f), 0f, new ColliderInfo { ItemId = 1 }));
				var stop = new LineCollider(new float2(100f, 0f), new float2(-100f, 0f),
					0f, 50f, new ColliderInfo { ItemId = 2 });
				colliders.Add(stop, float4x4.identity);
				harness.SetStaticColliders(ref colliders);
				for (var i = 0; i < count; i++) {
					var ball = new BallState {
						Id = i + 1, Mass = 1f, Radius = 25f, Position = new float3(0f, -25f - i * 50f, 25f),
						Velocity = env.Gravity * PhysicsConstants.PhysFactor,
					};
					harness.Balls.Add(ball.Id, ball);
				}
				var state = harness.CreateState();
				state.Env = env.ToStepEnv();
				SimulateBallContacts(ref state, hasFloor: true);

				Assert.That(harness.Balls[1].Velocity.y, Is.LessThanOrEqualTo(Tolerance), "the stop holds the first ball");
				for (var i = 2; i <= count; i++) {
					var ball = harness.Balls[i];
					Assert.That(ball.Velocity.y, Is.EqualTo(0f).Within(Tolerance), $"ball {i} stops along the queue");
					AssertFloat3(ball.AngularMomentum, float3.zero, $"ball {i} does not spin");
				}
			} finally {
				Object.DestroyImmediate(playfield);
				colliders.Dispose();
				transforms.Dispose();
			}
		}

		[Test]
		public void FreeBallAgainstAFrozenBallTakesTheWholeResponse()
		{
			var gravity = new float3(0f, 0f, -PhysicsConstants.GravityConst);
			var a = new BallState { Id = 1, Mass = 1f, Radius = 25f, Velocity = new float3(0.05f, 0f, 0f) };
			var locked = new BallState { Id = 2, Mass = 1f, Radius = 25f, IsFrozen = true };
			var contact = new CollisionEventData { HitNormal = new float3(-1f, 0f, 0f) };

			HandleBallContact(ref a, in locked, in contact, in gravity);

			Assert.That(a.Velocity.x, Is.EqualTo(0f).Within(Tolerance));
		}

		[Test]
		public void TwoBallsRollingSideBySideAreNotBrakedByTheirContact()
		{
			const float speed = 10f;
			var a = new BallState { Id = 1, Mass = 1f, Radius = 25f, Velocity = new float3(0.025f, speed, 0f) };
			var b = new BallState { Id = 2, Mass = 1f, Radius = 25f, Velocity = new float3(-0.025f, speed, 0f) };
			// rolling on the playfield along +y: their surfaces move together where they touch
			a.AngularMomentum = new float3(-speed / a.Radius * a.Inertia, 0f, 0f);
			b.AngularMomentum = a.AngularMomentum;
			var aAgainstB = new CollisionEventData { HitNormal = new float3(-1f, 0f, 0f) };

			BallCollider.HandleFreeBallContact(ref a, ref b, in aAgainstB);

			Assert.That(a.Velocity.y, Is.EqualTo(speed).Within(1e-5f), "a static ball would see a slip of 10 and brake");
			Assert.That(b.Velocity.y, Is.EqualTo(speed).Within(1e-5f));
			Assert.That(a.AngularMomentum.x, Is.EqualTo(-speed / a.Radius * a.Inertia).Within(1e-3f));
		}

		[Test]
		public void BallContactPassesAnImpactOn()
		{
			// a ball hit into a resting pair earlier in the cycle: the contact cancels a contact-scale
			// approach only, the rest reaches the other ball through their collision (Newton's cradle)
			var a = new BallState { Id = 1, Mass = 1f, Radius = 25f, Velocity = new float3(2f, 0f, 0f) };
			var b = new BallState { Id = 2, Mass = 1f, Radius = 25f };
			var contact = new CollisionEventData { HitNormal = new float3(-1f, 0f, 0f) };

			BallCollider.HandleFreeBallContact(ref a, ref b, in contact);

			Assert.That(a.Velocity.x, Is.EqualTo(2f - 0.5f * PhysicsConstants.ContactVel).Within(Tolerance));
			Assert.That(b.Velocity.x, Is.EqualTo(0.5f * PhysicsConstants.ContactVel).Within(Tolerance));
		}

		[Test]
		public void StaticContactCancelsTheLiftOfEarlierContacts()
		{
			// the friction of a ball/ball or wall contact resolved before lifted the ball by 0.05
			var ball = new BallState { Mass = 1f, Radius = 25f, Velocity = new float3(0f, 0f, 0.05f) };
			var floor = new CollisionEventData { ColliderId = 1, HitNormal = new float3(0f, 0f, 1f) };
			var priorContactVelocity = new float3(0f, 0f, 0.05f);
			var frictionVelocity = ball.Velocity;
			var frictionAngularMomentum = ball.AngularMomentum;

			BallCollider.HandleStaticContact(ref ball, in floor, 0f, 0.1f, in DownGravity, float3.zero,
				in DownGravity, in frictionVelocity, in frictionAngularMomentum, true, in priorContactVelocity);

			Assert.That(ball.Velocity.z, Is.EqualTo(0.1f).Within(Tolerance), "only the gravity compensation, no lift");
		}

		[Test]
		public void BallContactsPassOnAllOfTheirVelocityChange()
		{
			var contacts = new NativeList<ContactBufferElement>(2, Allocator.Temp);
			try {
				var ballContact = new CollisionEventData { HitNormal = new float3(1f, 0f, 0f) };
				ballContact.SetBallItem(9);
				contacts.Add(new ContactBufferElement(7, ballContact));
				contacts.Add(new ContactBufferElement(7, new CollisionEventData { ColliderId = 1, HitNormal = new float3(0f, 0f, 1f) }));

				PhysicsCycle.PassOn(ref contacts, 0, new float3(1f, 0f, 2f), float3.zero, true);

				AssertFloat3(contacts[1].PriorContactVelocity, new float3(1f, 0f, 2f));
				AssertFloat3(contacts[1].FrictionVelocity, new float3(0f, 0f, 2f), "friction still ignores the normal solve");
			} finally {
				contacts.Dispose();
			}
		}

		[Test]
		public void BallContactsAreResolvedFirst()
		{
			var contacts = new NativeList<ContactBufferElement>(4, Allocator.Temp);
			try {
				var ballContact = new CollisionEventData();
				ballContact.SetBallItem(9);
				contacts.Add(new ContactBufferElement(1, new CollisionEventData { ColliderId = 10 }));
				contacts.Add(new ContactBufferElement(2, ballContact));
				contacts.Add(new ContactBufferElement(3, new CollisionEventData { ColliderId = 11 }));
				contacts.Add(new ContactBufferElement(4, ballContact));

				PhysicsCycle.SortBallContactsFirst(ref contacts);

				Assert.That(new[] { contacts[0].BallId, contacts[1].BallId, contacts[2].BallId, contacts[3].BallId },
					Is.EqualTo(new[] { 2, 4, 1, 3 }));
			} finally {
				contacts.Dispose();
			}
		}

		[Test]
		public void SlowBallImpactIsInelasticAndKeepsPositions()
		{
			// a resting-scale impact on a shallow overlap: no restitution bounce and no displacement
			// pop, both kept the balls of a resting stack bouncing forever
			var hit = new BallState { Id = 1, Mass = 1f, Radius = 25f, Position = new float3(0f, 0f, 25f) };
			var moving = new BallState { Id = 2, Mass = 1f, Radius = 25f, Position = new float3(49.9f, 0f, 25f), Velocity = new float3(-0.2f, 0f, 0f) };
			var hitEvent = new CollisionEventData { HitNormal = new float3(-1f, 0f, 0f), HitDistance = -0.1f };
			var movingEvent = new CollisionEventData { HitNormal = new float3(1f, 0f, 0f), HitDistance = -0.1f };

			Assert.That(BallCollider.Collide(ref hit, ref moving, in hitEvent, in movingEvent, false), Is.True);

			Assert.That(hit.Velocity.x, Is.EqualTo(-0.1f).Within(Tolerance));
			Assert.That(moving.Velocity.x, Is.EqualTo(-0.1f).Within(Tolerance));
			Assert.That(hit.Position.x, Is.EqualTo(0f));
			Assert.That(moving.Position.x, Is.EqualTo(49.9f));
		}

		[Test]
		public void BallImpactKeepsItsRestitution()
		{
			var hit = new BallState { Id = 1, Mass = 1f, Radius = 25f, Position = new float3(0f, 0f, 25f) };
			var moving = new BallState { Id = 2, Mass = 1f, Radius = 25f, Position = new float3(50f, 0f, 25f), Velocity = new float3(-2f, 0f, 0f) };
			var hitEvent = new CollisionEventData { HitNormal = new float3(-1f, 0f, 0f) };
			var movingEvent = new CollisionEventData { HitNormal = new float3(1f, 0f, 0f) };

			BallCollider.Collide(ref hit, ref moving, in hitEvent, in movingEvent, false);

			Assert.That(hit.Velocity.x, Is.EqualTo(-1.8f).Within(Tolerance));
			Assert.That(moving.Velocity.x, Is.EqualTo(-0.2f).Within(Tolerance));
		}

		[Test]
		public void PackedBallsGetNoFrictionFromEachOthersNormalResponse()
		{
			// four balls in a square, moving together: A (0, 0), B (50, 0), C (50, 50), D (0, 50).
			// No pair is approaching, so none has a normal impulse to spend on friction.
			var a = new BallState { Id = 1, Mass = 1f, Radius = 25f, Velocity = new float3(0.05f, 0.05f, 0f) };
			var b = a;
			b.Id = 2;
			var c = a;
			c.Id = 3;
			var d = a;
			d.Id = 4;
			BallCollider.HandleFreeBallContact(ref b, ref c, new CollisionEventData { HitNormal = new float3(0f, -1f, 0f) });
			BallCollider.HandleFreeBallContact(ref a, ref d, new CollisionEventData { HitNormal = new float3(0f, -1f, 0f) });
			BallCollider.HandleFreeBallContact(ref a, ref b, new CollisionEventData { HitNormal = new float3(-1f, 0f, 0f) });

			AssertFloat3(a.Velocity, new float3(0.05f, 0.05f, 0f), "a group moving together is not braked");
			AssertFloat3(b.Velocity, new float3(0.05f, 0.05f, 0f));
			Assert.That(a.AngularMomentum.z, Is.EqualTo(0f).Within(Tolerance), "no spin");
		}

		[Test]
		public void TouchingBallsMovingTogetherDoNotBrakeEachOther()
		{
			// a rolls behind b along +x, touching: no approach, so no response
			var a = new BallState { Id = 1, Mass = 1f, Radius = 25f, Velocity = new float3(1f, 0f, 0f) };
			var b = new BallState { Id = 2, Mass = 1f, Radius = 25f, Velocity = new float3(1f, 0f, 0f) };

			BallCollider.HandleFreeBallContact(ref a, ref b, new CollisionEventData { HitNormal = new float3(-1f, 0f, 0f) });

			Assert.That(a.Velocity.x, Is.EqualTo(1f).Within(Tolerance));
			Assert.That(b.Velocity.x, Is.EqualTo(1f).Within(Tolerance));
		}

		[Test]
		public void StackLoadIsCancelledBeforeTheFloorContact()
		{
			// both balls gained a step of gravity, before the floor contact: the top one is held by the
			// bottom one for the load, as before
			var gravity = new float3(0f, 0f, -PhysicsConstants.GravityConst);
			var step = gravity * PhysicsConstants.PhysFactor;
			var top = new BallState { Id = 1, Mass = 1f, Radius = 25f, Velocity = step };
			var bottom = new BallState { Id = 2, Mass = 1f, Radius = 25f, Velocity = step };

			HandleBallContact(ref top, in bottom, new CollisionEventData { HitNormal = new float3(0f, 0f, 1f) }, in gravity);

			Assert.That(top.Velocity.z, Is.EqualTo(0f).Within(Tolerance));
		}

		[Test]
		public void StaticContactTakesBackALiftLargerThanTheStepsLoad()
		{
			// a short step: the earlier lift of 0.05 is more than the 0.01 of gravity to compensate
			var ball = new BallState { Mass = 1f, Radius = 25f, Velocity = new float3(0f, 0f, 0.05f) };
			var floor = new CollisionEventData { ColliderId = 1, HitNormal = new float3(0f, 0f, 1f) };
			var priorContactVelocity = new float3(0f, 0f, 0.05f);
			var frictionVelocity = ball.Velocity;
			var frictionAngularMomentum = ball.AngularMomentum;

			BallCollider.HandleStaticContact(ref ball, in floor, 0f, 0.01f, in DownGravity, float3.zero,
				in DownGravity, in frictionVelocity, in frictionAngularMomentum, true, in priorContactVelocity);

			Assert.That(ball.Velocity.z, Is.EqualTo(0.01f).Within(Tolerance), "only the gravity compensation");
		}

		[Test]
		public void TwoSupportsTakeBackALiftOnlyOnce()
		{
			// a ball on the two wires of a wire ramp, lifted by 0.05 by an earlier contact, on a short step
			var normals = new[] { new float3(0.5f, 0f, math.sqrt(0.75f)), new float3(-0.5f, 0f, math.sqrt(0.75f)) };
			var ball = new BallState { Mass = 1f, Radius = 25f, Velocity = new float3(0f, 0f, 0.05f) };
			var contacts = new NativeList<ContactBufferElement>(2, Allocator.Temp);
			try {
				foreach (var normal in normals) {
					var contact = new ContactBufferElement(7, new CollisionEventData { ColliderId = 1, HitNormal = normal });
					contact.PriorContactVelocity = new float3(0f, 0f, 0.05f);
					contacts.Add(contact);
				}
				for (var i = 0; i < contacts.Length; i++) {
					var velocityBefore = ball.Velocity;
					var frictionVelocity = ball.Velocity;
					var frictionAngularMomentum = ball.AngularMomentum;
					BallCollider.HandleStaticContact(ref ball, contacts[i].CollEvent, 0f, 0.01f, in DownGravity, float3.zero,
						in DownGravity, in frictionVelocity, in frictionAngularMomentum, true, contacts[i].PriorContactVelocity);
					PhysicsCycle.PassOn(ref contacts, i, ball.Velocity - velocityBefore, float3.zero, true);
				}
			} finally {
				contacts.Dispose();
			}

			// without the lift each wire would give 0.01 * cos(30) along its normal, 0.015 up together
			Assert.That(ball.Velocity.z, Is.GreaterThanOrEqualTo(0f), "the lift is not taken back twice, into the wires");
			Assert.That(ball.Velocity.z, Is.LessThanOrEqualTo(0.015f + Tolerance), "no lift left");
		}

		[Test]
		public void StaticContactNeverPullsABallItDidNotLiftIntoTheSurface()
		{
			// receding at hit time, nothing lifted it in this pass: no response at all
			var ball = new BallState { Mass = 1f, Radius = 25f, Velocity = new float3(0f, 0f, 0.05f) };
			var floor = new CollisionEventData { ColliderId = 1, HitNormal = new float3(0f, 0f, 1f), HitOrgNormalVelocity = 0.05f };
			var frictionVelocity = ball.Velocity;
			var frictionAngularMomentum = ball.AngularMomentum;

			BallCollider.HandleStaticContact(ref ball, in floor, 0f, 0.01f, in DownGravity, float3.zero,
				in DownGravity, in frictionVelocity, in frictionAngularMomentum, true, float3.zero);

			Assert.That(ball.Velocity.z, Is.EqualTo(0.05f).Within(Tolerance));
		}

		private static void HandleBallContact(ref BallState ball, in BallState other, in CollisionEventData contact, in float3 gravity)
		{
			BallCollider.HandleSupportedBallContact(ref ball, in other, in contact, PhysicsConstants.PhysFactor, in gravity, in gravity);
		}

		private static void SimulateBallContacts(ref PhysicsState state, bool hasFloor = false)
		{
			var overlapping = new NativeParallelHashSet<int>(8, Allocator.Temp);
			var disabled = new NativeParallelHashSet<int>(1, Allocator.Temp);
			var bounds = new AABB(new float3(-200f), new float3(200f));
			var staticOctree = new NativeOctree<int>(bounds, 16, 4, Allocator.Temp);
			var kinematicOctree = new NativeOctree<int>(bounds, 16, 4, Allocator.Temp);
			var ballOctree = new NativeOctree<int>(bounds, 16, 4, Allocator.Temp);
			var cycle = new PhysicsCycle(Allocator.Temp);
			try {
				state.Octree = staticOctree;
				state.DisabledCollisionItems = disabled;
				if (hasFloor) {
					PhysicsPopulate.Populate(ref state.Colliders, ref state.Octree);
				}
				cycle.Simulate(ref state, ref overlapping, ref kinematicOctree, ref ballOctree, PhysicsConstants.PhysFactor);
			} finally {
				cycle.Dispose();
				ballOctree.Dispose();
				kinematicOctree.Dispose();
				staticOctree.Dispose();
				disabled.Dispose();
				overlapping.Dispose();
			}
		}

		#endregion

		#region Collider generation

		[Test]
		public void RampEntranceHasASingleJoint()
		{
			var go = new GameObject("ramp");
			var nonTransformable = new NativeParallelHashMap<int, float4x4>(1, Allocator.Persistent);
			var colliders = new ColliderReference(ref nonTransformable, Allocator.Persistent);
			try {
				var ramp = go.AddComponent<RampComponent>();
				var rampCollider = go.AddComponent<RampColliderComponent>();
				ramp.DragPoints = new[] { new DragPointData(500f, 1500f), new DragPointData(500f, 1000f) };
				var api = new RampApi(go, null, null);

				new RampColliderGenerator(api, ramp, rampCollider, float4x4.identity).GenerateColliders(0f, ref colliders);

				// a flat ramp: the edge joints and the start and end joints, each once
				var joints = colliders.Line3DColliders;
				Assert.That(joints.Length, Is.GreaterThan(0));
				for (var i = 0; i < joints.Length; i++) {
					for (var j = i + 1; j < joints.Length; j++) {
						var a = joints[i].Bounds.Aabb;
						var b = joints[j].Bounds.Aabb;
						Assert.That(a.Min == b.Min && a.Max == b.Max, Is.False,
							$"joints {i} and {j} are the same edge");
					}
				}
			} finally {
				colliders.Dispose();
				nonTransformable.Dispose();
				Object.DestroyImmediate(go);
			}
		}

		#endregion

		#region Reversed winding

		// VPX's default wall outline, its canonical (counterclockwise) winding
		private static DragPointData[] WallOutline() => new[] {
			new DragPointData(0f, 0f), new DragPointData(0f, 100f), new DragPointData(100f, 100f), new DragPointData(100f, 0f)
		};

		[Test]
		public void WindingOrderMatchesVisualPinball()
		{
			var canonical = new[] { new RenderVertex2D(0f, 0f), new RenderVertex2D(0f, 100f), new RenderVertex2D(100f, 100f), new RenderVertex2D(100f, 0f) };
			var reversed = new[] { canonical[3], canonical[2], canonical[1], canonical[0] };

			Assert.That(VisualPinball.Engine.VPT.Mesh.IsClockwise(canonical), Is.False);
			Assert.That(VisualPinball.Engine.VPT.Mesh.IsClockwise(reversed), Is.True);
		}

		[Test]
		public void NormalizingTheWindingKeepsTheSlingshotOnItsSegment()
		{
			// the slingshot is the segment from (0, 100) to (100, 100), authored backwards
			var outline = new[] {
				new RenderVertex2D(100f, 0f), new RenderVertex2D(100f, 100f) { IsSlingshot = true },
				new RenderVertex2D(0f, 100f), new RenderVertex2D(0f, 0f)
			};

			Assert.That(VisualPinball.Engine.VPT.Mesh.NormalizeWindingOrder(outline), Is.True);

			Assert.That(outline[0].X, Is.EqualTo(0f));
			Assert.That(outline[0].Y, Is.EqualTo(0f));
			for (var i = 0; i < outline.Length; i++) {
				var to = outline[(i + 1) % outline.Length];
				var isTheSlingshotSegment = outline[i].X == 0f && outline[i].Y == 100f && to.X == 100f && to.Y == 100f;
				Assert.That(outline[i].IsSlingshot, Is.EqualTo(isTheSlingshotSegment), $"segment {i}");
			}
		}

		[Test]
		public void ReversedWallCollidesBothWaysAndKeepsItsTop()
		{
			var canonical = GenerateWallColliders(WallOutline(), out var canonicalTriangles);
			var reversedOutline = WallOutline();
			System.Array.Reverse(reversedOutline);
			var reversed = GenerateWallColliders(reversedOutline, out var reversedTriangles);

			Assert.That(canonical, Is.EqualTo(4));
			Assert.That(reversed, Is.EqualTo(2 * canonical), "every side collides from both sides");
			Assert.That(canonicalTriangles, Is.GreaterThan(0));
			Assert.That(reversedTriangles, Is.EqualTo(canonicalTriangles), "the top is triangulated in either winding");
		}

		[Test]
		public void ASlingshotFiresItsEventWhenTheWallsOtherHitsDont()
		{
			var go = new GameObject("wall");
			var nonTransformable = new NativeParallelHashMap<int, float4x4>(1, Allocator.Persistent);
			var colliders = new ColliderReference(ref nonTransformable, Allocator.Persistent);
			try {
				var wall = go.AddComponent<SurfaceComponent>();
				var wallCollider = go.AddComponent<SurfaceColliderComponent>();
				wallCollider.HitEvent = false;
				var outline = WallOutline();
				outline[1].IsSlingshot = true;
				wall.DragPoints = outline;
				var api = new SurfaceApi(go, null, null);

				new SurfaceColliderGenerator(api, wall, wallCollider, float4x4.identity).GenerateColliders(ref colliders);

				Assert.That(colliders.LineSlingshotColliders.Length, Is.EqualTo(1));
				Assert.That(colliders.LineSlingshotColliders[0].Header.FireEvents, Is.True, "slingshots always have hit events");
				Assert.That(colliders.LineColliders.Length, Is.EqualTo(3));
				for (var i = 0; i < colliders.LineColliders.Length; i++) {
					Assert.That(colliders.LineColliders[i].Header.FireEvents, Is.False, $"side {i} keeps the wall's setting");
				}
			} finally {
				colliders.Dispose();
				nonTransformable.Dispose();
				Object.DestroyImmediate(go);
			}
		}

		[Test]
		public void AWallHitRightAfterASlingshotFiresOnceTheBallTravelled()
		{
			var events = new NativeQueue<EventData>(Allocator.Temp);
			try {
				var writer = events.AsParallelWriter();
				var wall = new ColliderHeader { ItemId = 7, ItemType = ItemType.Surface, FireEvents = true };
				var slingshot = new LineSlingshotCollider(80f, new float2(0f, 0f), new float2(100f, 0f), 0f, 50f,
					new ColliderInfo { ItemId = 8, ItemType = ItemType.Surface, FireEvents = true });
				var state = new PhysicsState();
				var ball = new BallState { Id = 1, Mass = 1f, Radius = 25f, Position = new float3(48f, 25f, 25f), EventPosition = new float3(-500f, -500f, 25f) };

				// travelled since the last hit in steps that each stay below the rest distance, and only together go beyond it
				ball.Velocity = new float3(0.5f, 0f, 0f);
				for (var i = 0; i < 4; i++) {
					BallDisplacementPhysics.UpdateDisplacements(ref ball, 1f);
				}
				Assert.That(ball.EventSqrDistance, Is.EqualTo(1f).Within(1e-5f));

				// the slingshot kicks, and remembers where
				ball.Velocity = new float3(0f, -5f, 0f);
				slingshot.Collide(ref ball, ref writer, new LineSlingshotState(), new CollisionEventData { HitNormal = new float3(0f, 1f, 0f) }, ref state);
				Assert.That(events.Count, Is.EqualTo(1));
				Assert.That(events.Dequeue().EventId, Is.EqualTo(EventId.SurfaceEventsSlingshot));
				Assert.That(ball.EventPosition, Is.EqualTo(ball.Position));

				// a wall right there is hit, as in Visual Pinball: the slingshot is no hit that resets the travel
				Collider.FireHitEvent(ref ball, ref writer, in wall);
				Assert.That(events.Count, Is.EqualTo(1), "it travelled since the last hit");
				Assert.That(events.Dequeue().EventId, Is.EqualTo(EventId.HitEventsHit));
				Assert.That(ball.EventSqrDistance, Is.Zero);

				// and then rests against it
				Collider.FireHitEvent(ref ball, ref writer, in wall);
				Assert.That(events.Count, Is.Zero, "the same place without travel is a resting contact");
			} finally {
				events.Dispose();
			}
		}

		private static int GenerateWallColliders(DragPointData[] outline, out int triangles)
		{
			var go = new GameObject("wall");
			var nonTransformable = new NativeParallelHashMap<int, float4x4>(1, Allocator.Persistent);
			var colliders = new ColliderReference(ref nonTransformable, Allocator.Persistent);
			try {
				var wall = go.AddComponent<SurfaceComponent>();
				var wallCollider = go.AddComponent<SurfaceColliderComponent>();
				wall.DragPoints = outline;
				var api = new SurfaceApi(go, null, null);

				new SurfaceColliderGenerator(api, wall, wallCollider, float4x4.identity).GenerateColliders(ref colliders);

				triangles = colliders.TriangleColliders.Length;
				return colliders.LineColliders.Length;
			} finally {
				colliders.Dispose();
				nonTransformable.Dispose();
				Object.DestroyImmediate(go);
			}
		}

		#endregion

		#region Playfield

		[Test]
		public void SlowBallEmbeddedInThePlayfieldCollides()
		{
			var playfield = new PlaneCollider(new float3(0f, 0f, 1f), 0f, new ColliderInfo { ItemId = 1 });
			var ball = new BallState { Mass = 1f, Radius = 25f, Position = new float3(0f, 0f, 24f), Velocity = new float3(0f, 0f, -0.05f) };
			var collEvent = new CollisionEventData();

			Assert.That(playfield.HitTest(ref collEvent, in ball, 0.1f), Is.Zero, "1 deep: collides instead of sinking through");
			Assert.That(collEvent.IsContact, Is.False);
			Assert.That(collEvent.HitDistance, Is.EqualTo(-1f).Within(Tolerance));

			ball.Position.z = 24.98f;
			collEvent = new CollisionEventData();
			Assert.That(playfield.HitTest(ref collEvent, in ball, 0.1f), Is.Zero);
			Assert.That(collEvent.IsContact, Is.True, "inside the touch layer it is still a contact");
			Assert.That(collEvent.HitOrgNormalVelocity, Is.EqualTo(-0.05f).Within(Tolerance));
		}

		#endregion

		private static float TangentialSlipSpeed(in BallState ball, in float3 hitNormal)
		{
			var contactOffset = -ball.Radius * hitNormal;
			var surfaceVelocity = BallState.SurfaceVelocity(in ball, in contactOffset);
			var slip = surfaceVelocity - hitNormal * math.dot(surfaceVelocity, hitNormal);
			return math.length(slip);
		}

		private static void AssertFloat3(float3 actual, float3 expected, string message = null)
		{
			Assert.That(actual.x, Is.EqualTo(expected.x).Within(Tolerance), message);
			Assert.That(actual.y, Is.EqualTo(expected.y).Within(Tolerance), message);
			Assert.That(actual.z, Is.EqualTo(expected.z).Within(Tolerance), message);
		}
	}
}
