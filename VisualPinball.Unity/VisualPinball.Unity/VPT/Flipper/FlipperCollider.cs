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

using System.Runtime.CompilerServices;
using NLog;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using VisualPinball.Engine.Common;
using VisualPinball.Engine.Game;
using Logger = NLog.Logger;

namespace VisualPinball.Unity
{
	/// <summary>
	/// Our custom flipper collider.
	/// </summary>
	///
	/// <remarks>
	/// Defined by base radius, max radius, end radius, start angle, end angle
	/// </remarks>
	internal struct FlipperCollider : ICollider
	{
		public int Id
		{
			get => Header.Id;
			set => Header.Id = value;
		}

		public ColliderHeader Header;
		public float3 Position;

		private CircleCollider _hitCircleBase;
		internal float BaseRadius => _hitCircleBase.Radius;
		internal float Bottom => _hitCircleBase.ZLow;
		internal float Top => _hitCircleBase.ZHigh;
		private readonly float _zLow;
		private readonly float _zHigh;

		public ColliderBounds Bounds { get; private set; }

		public static readonly Logger Logger = LogManager.GetCurrentClassLogger();

		#region Setup

		public FlipperCollider(float height, float flipperRadius, float startRadius, float endRadius,
			float startAngle, float endAngle, ColliderInfo info, bool unified = false) : this()
		{
			var baseRadius = math.max(startRadius, 0.01f);
			_hitCircleBase = new CircleCollider(
				float2.zero, // flipper collision is always done through the center and a matrix
				baseRadius,
				0,
				height,
				info
			);

			Header.Init(info, ColliderType.Flipper);
			Position = float3.zero;

			var bounds = _hitCircleBase.Bounds;
			_zLow = bounds.Aabb.ZLow;
			_zHigh = bounds.Aabb.ZHigh;

			// The unified bat can move past either nominal stop as the linkage
			// slips and the return pad compresses. Its pivot and reach are fixed.
			var reach = math.max(baseRadius, flipperRadius + endRadius) + 0.1f;
			Bounds = new ColliderBounds(Header.ItemId, Header.Id, unified
				? new Aabb(-reach, reach, -reach, reach, _zLow, _zHigh)
				: ComputeSweepBounds(flipperRadius, baseRadius, endRadius, startAngle, endAngle, _zLow, _zHigh));
		}

		/// <summary>
		/// Bounds of everything the flipper can occupy: the base circle plus the end
		/// circle at every angle of the sweep from <paramref name="startAngle"/> to
		/// <paramref name="endAngle"/>, sampled every two degrees. Local space, the
		/// base at the origin; angle 0 points to -y, 90 to +x (see the hit test).
		/// </summary>
		/// <remarks>
		/// The previous closed-form version extended the box towards the sweep
		/// extremes but dropped the base radius on the sides the flipper never
		/// points to, so a ball touching the base from those sides was outside the
		/// box. That went unnoticed while the broad phase inflated the ball's box by a
		/// full step of velocity.
		/// </remarks>
		internal static Aabb ComputeSweepBounds(float flipperRadius, float baseRadius, float endRadius, float startAngle, float endAngle, float zLow, float zHigh)
		{
			const float margin = 0.1f;
			var r2 = endRadius + margin;
			var r3 = baseRadius + margin;
			var aabb = new Aabb(-r3, r3, -r3, r3, zLow, zHigh);

			var a0 = math.radians(startAngle);
			var a1 = math.radians(endAngle);
			var steps = math.max(1, (int)math.ceil(math.abs(a1 - a0) / math.radians(2f)));
			for (var i = 0; i <= steps; i++) {
				var a = math.lerp(a0, a1, (float)i / steps);
				var center = new float2(math.sin(a), -math.cos(a)) * flipperRadius;
				aabb.Left = math.min(aabb.Left, center.x - r2);
				aabb.Right = math.max(aabb.Right, center.x + r2);
				aabb.Top = math.min(aabb.Top, center.y - r2);
				aabb.Bottom = math.max(aabb.Bottom, center.y + r2);
			}
			return aabb;
		}

		#endregion

		#region Narrowphase

		public float HitTest(ref CollisionEventData collEvent, ref InsideOfs insideOfs, ref FlipperHitData hitData,
			in FlipperMovementState movementState, in FlipperTricksData tricks, in FlipperStaticData matData, in BallState ball,
			float dTime)
		{
			var lastFace = hitData.LastHitFace;

			// for effective computing, adding a last face hit value to speed calculations
			// a ball can only hit one face never two
			// also if a ball hits a face then it can not hit either radius
			// so only check these if a face is not hit
			// endRadius is more likely than baseRadius ... so check it first

			// first face
			var hitTime = HitTestFlipperFace(ref collEvent, ref hitData, movementState, tricks, matData, ball, dTime, lastFace);
			if (hitTime >= 0) {
				return hitTime;
			}

			// second face
			hitTime = HitTestFlipperFace(ref collEvent, ref hitData, movementState, tricks, matData, ball, dTime, !lastFace);
			if (hitTime >= 0) {
				hitData.LastHitFace = !lastFace; // change this face to check first // HACK
				return hitTime;
			}

			// end radius
			hitTime = HitTestFlipperEnd(ref collEvent, ref hitData, movementState, tricks, matData, ball, dTime);
			if (hitTime >= 0) {
				return hitTime;
			}

			hitTime = _hitCircleBase.HitTest(ref collEvent, ref insideOfs, in ball, dTime);
			if (hitTime >= 0) {
				collEvent.HitVelocity.x = 0;  // Tangent velocity of contact point (rotate Normal right)
				collEvent.HitVelocity.y = 0;  // rad units*d/t (Radians*diameter/time)
				hitData.HitMomentBit = true;
				return hitTime;
			}

			return -1;
		}

		private float HitTestFlipperFace(ref CollisionEventData collEvent, ref FlipperHitData hitData,
			in FlipperMovementState movementState, in FlipperTricksData tricks, in FlipperStaticData matData, in BallState ball,
			float dTime, bool face1)
		{
			var angleCur = movementState.Angle;
			var angleSpeed = movementState.AngleSpeed; // rotation rate

			var flipperBase = _hitCircleBase.Center;
			var feRadius = matData.EndRadius;

			var angleMin = math.min(matData.AngleStart, tricks.AngleEnd);
			var angleMax = math.max(matData.AngleStart, tricks.AngleEnd);

			var ballRadius = ball.Radius;
			var ballVx = ball.Velocity.x;
			var ballVy = ball.Velocity.y;

			// flipper positions at zero degrees rotation
			var ffnx = hitData.ZeroAngNorm.x; // flipper face normal vector //Face2
			if (face1) {
				// negative for face1 (left face)
				ffnx = -ffnx;
			}

			var ffny = hitData.ZeroAngNorm.y; // norm y component same for either face

			// face segment V1 point
			var vp = new float2(
				_hitCircleBase.Radius * ffnx,    // face endpoint of line segment on base radius
				_hitCircleBase.Radius * ffny
			);

			// flipper face normal
			var faceNormal = new float2();

			float bffnd = 0;     // ball flipper face normal distance (negative for normal side)
			float ballVtx = 0;   // new ball position at time t in flipper face coordinate
			float ballVty = 0;
			float contactAng = 0;

			// Modified False Position control
			float t = 0;
			float t0 = 0;
			float t1 = 0;
			float d0 = 0;
			float d1 = 0;
			float dp = 0;

			// start first interval ++++++++++++++++++++++++++
			int k;
			for (k = 1; k <= PhysicsConstants.Internations; ++k) {
				// determine flipper rotation direction, limits and parking
				contactAng = angleCur + angleSpeed * t; // angle at time t

				if (contactAng >= angleMax) {           // stop here
					contactAng = angleMax;

				} else if (contactAng <= angleMin) {    // stop here
					contactAng = angleMin;
				}

				var radSin = math.sin(contactAng); // Green's transform matrix... rotate angle delta
				var radCos = math.cos(contactAng); // rotational transform from current position to position at time t

				faceNormal = new float2(
					(float)(ffnx * radCos) - (float)(ffny * radSin), // rotate to time t, norm and face offset point
					(float)ffny * (float)radCos + (float)ffnx * (float)radSin
				);

				// rotate and translate to world position
				var vt = new float2(
					vp.x * radCos - vp.y * radSin + flipperBase.x,
					vp.y * radCos + vp.x * radSin + flipperBase.y
				);

				// new ball position relative to rotated line segment endpoint
				ballVtx = ball.Position.x + ballVx * t - vt.x;
				ballVty = ball.Position.y + ballVy * t - vt.y;

				bffnd = ballVtx * faceNormal.x + ballVty * faceNormal.y - ballRadius; // normal distance to segment

				if (math.abs(bffnd) <= PhysicsConstants.Precision) {
					break;
				}

				// loop control, boundary checks, next estimate, etc.

				if (k == 1) { // end of pass one ... set full interval pass, t = dtime

					// test for already inside flipper plane, either embedded or beyond the face endpoints
					if (bffnd < -(ball.Radius + feRadius)) {
						return -1.0f; // wrong side of face, or too deeply embedded
					}

					if (bffnd <= PhysicsConstants.PhysTouch) {
						break; // inside the clearance limits, go check face endpoints
					}

					t0 = t1 = dTime;
					d0 = 0;
					d1 = bffnd; // set for second pass, so t=dtime

				} else if (k == 2) {
					// end pass two, check if zero crossing on initial interval, exit
					if (dp * bffnd > 0.0) {
						return -1.0f; // no solution ... no obvious zero crossing
					}

					t0 = 0;
					t1 = dTime;
					d0 = dp;
					d1 = bffnd; // testing MFP estimates

				} else {
					// (k >= 3) MFP root search +++++++++++++++++++++++++++++++++++++++++
					if (bffnd * d0 <= 0.0) {
						// zero crossing
						t1 = t;
						d1 = bffnd;
						if (dp * bffnd > 0.0) {
							d0 *= 0.5f;
						}

					} else {
						// move right limits
						t0 = t;
						d0 = bffnd;
						if (dp * bffnd > 0.0) {
							d1 *= 0.5f;
						}
					} // move left limits
				}

				t = t0 - d0 * (t1 - t0) / (d1 - d0); // next estimate
				dp = bffnd; // remember
			}

			// +++ End time iteration loop found time t soultion ++++++
			if (float.IsNaN(t) || float.IsInfinity(t)
			                   || t < 0
			                   || t > dTime // time is outside this frame ... no collision
			                   || k > PhysicsConstants.Internations && math.abs(bffnd) > ball.Radius * 0.25) {
				// last ditch effort to accept a near solution

				return -1.0f; // no solution
			}

			// here ball and flipper face are in contact... past the endpoints, also, don"t forget embedded and near solution
			var faceTangent = new float2(); // flipper face tangent
			if (face1) {
				// left face?
				faceTangent.x = -faceNormal.y;
				faceTangent.y = faceNormal.x;

			} else {
				// rotate to form Tangent vector
				faceTangent.x = faceNormal.y;
				faceTangent.y = -faceNormal.x;
			}

			var bfftd = ballVtx * faceTangent.x + ballVty * faceTangent.y; // ball to flipper face tangent distance

			var len = matData.FlipperRadius * hitData.ZeroAngNorm.x; // face segment length ... e.G. same on either face
			if (bfftd < -PhysicsConstants.ToleranceEndPoints || bfftd > len + PhysicsConstants.ToleranceEndPoints) {
				return -1.0f; // not in range of touching
			}

			var hitZ = ball.Position.z + ball.Velocity.z * t; // check for a hole, relative to ball rolling point at hittime

			// check limits of object's height and depth
			if (hitZ + ballRadius * 0.5 < _zLow || hitZ - ballRadius * 0.5 > _zHigh) {
				return -1.0f;
			}

			// ok we have a confirmed contact, calc the stats, remember there are "near" solution, so all
			// parameters need to be calculated from the actual configuration, i.E contact radius must be calc"ed

			// hit normal is same as line segment normal
			collEvent.HitNormal.x = faceNormal.x;
			collEvent.HitNormal.y = faceNormal.y;
			collEvent.HitNormal.z = 0;

			var dist = new float2( // calculate moment from flipper base center
				ball.Position.x + ballVx * t - ballRadius * faceNormal.x - _hitCircleBase.Center.x, // center of ball + projected radius to contact point
				ball.Position.y + ballVy * t - ballRadius * faceNormal.y - _hitCircleBase.Center.y // all at time t
			);

			var distance = math.sqrt(dist.x * dist.x + dist.y * dist.y); // distance from base center to contact point
			var invDist = 1.0f / distance;

			collEvent.HitVelocity.x = -dist.y * invDist;
			collEvent.HitVelocity.y = dist.x * invDist; // Unit Tangent velocity of contact point(rotate Normal clockwise)
			//collEvent.Hitvelocity.Z = 0.0f; // used as normal velocity so far, only if isContact is set, see below

			if (contactAng >= angleMax && angleSpeed > 0 || contactAng <= angleMin && angleSpeed < 0) {
				// hit limits ???
				angleSpeed = 0.0f; // rotation stopped
			}

			hitData.HitMomentBit = distance == 0;

			var dv = new float2( // delta velocity ball to face
				ballVx - collEvent.HitVelocity.x * angleSpeed * distance,
				ballVy - collEvent.HitVelocity.y * angleSpeed * distance
			);

			var bnv = dv.x * collEvent.HitNormal.x + dv.y * collEvent.HitNormal.y; // dot Normal to delta v

			if (math.abs(bnv) <= PhysicsConstants.ContactVel && bffnd <= PhysicsConstants.PhysTouch) {
				collEvent.IsContact = true;
				collEvent.HitOrgNormalVelocity = bnv;

			} else if (bnv > PhysicsConstants.LowNormVel) {
				return -1.0f; // not hit ... ball is receding from endradius already, must have been embedded
			}

			collEvent.HitDistance = bffnd; // normal ...Actual contact distance ...
			//coll.M_hitRigid = true;                               // collision type

			return t;
		}

		private float HitTestFlipperEnd(ref CollisionEventData collEvent, ref FlipperHitData hitData,
			in FlipperMovementState movementState, in FlipperTricksData tricks, in FlipperStaticData matData, in BallState ball, float dTime)
		{
			var angleCur = movementState.Angle;
			var angleSpeed = movementState.AngleSpeed; // rotation rate

			var flipperBase = _hitCircleBase.Center;

			var angleMin = math.min(matData.AngleStart, tricks.AngleEnd);
			var angleMax = math.max(matData.AngleStart, tricks.AngleEnd);

			var ballRadius = ball.Radius;
			var feRadius = matData.EndRadius;

			var ballEndRadius = feRadius + ballRadius; // magnititude of (ball - flipperEnd)

			var ballX = ball.Position.x;
			var ballY = ball.Position.y;

			var ballVx = ball.Velocity.x;
			var ballVy = ball.Velocity.y;

			var vp = new float2(
				0.0f,                   // m_flipperradius * sin(0);
				-matData.FlipperRadius  // m_flipperradius * (-cos(0));
			);

			float ballVtx = 0;
			float ballVty = 0; // new ball position at time t in flipper face coordinate
			float contactAng = 0;
			float bFend = 0;
			float cbceDist = 0;
			float t0 = 0;
			float t1 = 0;
			float d0 = 0;
			float d1 = 0;
			float dp = 0;

			// start first interval ++++++++++++++++++++++++++
			float t = 0;
			int k;
			for (k = 1; k <= PhysicsConstants.Internations; ++k) {
				// determine flipper rotation direction, limits and parking
				contactAng = angleCur + angleSpeed * t; // angle at time t

				if (contactAng >= angleMax) {
					contactAng = angleMax;              // stop here

				} else if (contactAng <= angleMin) {
					contactAng = angleMin;              // stop here
				}

				var radSin = math.sin(contactAng); // Green's transform matrix... rotate angle delta
				var radCos = math.cos(contactAng); // rotational transform from zero position to position at time t

				// rotate angle delta unit vector, rotates system according to flipper face angle
				var vt = new float2(
					vp.x * radCos - vp.y * radSin + flipperBase.x, // rotate and translate to world position
					vp.y * radCos + vp.x * radSin + flipperBase.y
				);

				ballVtx = ballX + ballVx * t - vt.x; // new ball position relative to flipper end radius
				ballVty = ballY + ballVy * t - vt.y;

				// center ball to center end radius distance
				cbceDist = math.sqrt(ballVtx * ballVtx + ballVty * ballVty);

				// ball face-to-radius surface distance
				bFend = cbceDist - ballEndRadius;

				if (math.abs(bFend) <= PhysicsConstants.Precision) {
					break;
				}

				if (k == 1) {
					// end of pass one ... set full interval pass, t = dtime
					// test for extreme conditions
					if (bFend < -(ball.Radius + feRadius)) {
						// too deeply embedded, ambiguous position
						return -1.0f;
					}

					if (bFend <= PhysicsConstants.PhysTouch) {
						// inside the clearance limits
						break;
					}

					// set for second pass, force t=dtime
					t0 = t1 = dTime;
					d0 = 0;
					d1 = bFend;

				} else if (k == 2) {
					// end pass two, check if zero crossing on initial interval, exit if none
					if (dp * bFend > 0.0) {
						// no solution ... no obvious zero crossing
						return -1.0f;
					}

					t0 = 0;
					t1 = dTime;
					d0 = dp;
					d1 = bFend; // set initial boundaries

				} else {
					// (k >= 3) // MFP root search
					if (bFend * d0 <= 0.0) {
						// zero crossing
						t1 = t;
						d1 = bFend;
						if (dp * bFend > 0) {
							d0 *= 0.5f;
						}

					} else {
						t0 = t;
						d0 = bFend;
						if (dp * bFend > 0) {
							d1 *= 0.5f;
						}
					} // move left interval limit
				}

				t = t0 - d0 * (t1 - t0) / (d1 - d0); // estimate next t
				dp = bFend; // remember
			}

			//+++ End time interaction loop found time t solution ++++++

			// time is outside this frame ... no collision
			if (float.IsNaN(t) || float.IsInfinity(t) || t < 0 || t > dTime ||
			    k > PhysicsConstants.Internations && math.abs(bFend) > ball.Radius * 0.25) {
				// last ditch effort to accept a solution
				return -1.0f; // no solution
			}

			// here ball and flipper end are in contact .. well in most cases, near and embedded solutions need calculations
			var hitZ = ball.Position.z + ball.Velocity.z * t; // check for a hole, relative to ball rolling point at hittime

			// check limits of object"s height and depth
			if (hitZ + ballRadius * 0.5 < _zLow || hitZ - ballRadius * 0.5 > _zHigh) {
				return -1.0f;
			}

			// ok we have a confirmed contact, calc the stats, remember there are "near" solution, so all
			// parameters need to be calculated from the actual configuration, i.E. contact radius must be calc"ed
			var invCbceDist = 1.0f / cbceDist;
			collEvent.HitNormal.x = ballVtx * invCbceDist; // normal vector from flipper end to ball
			collEvent.HitNormal.y = ballVty * invCbceDist;
			collEvent.HitNormal.z = 0.0f;

			// vector from base to flipperEnd plus the projected End radius
			var dist = new float2(
				ball.Position.x + ballVx * t - ballRadius * collEvent.HitNormal.x - _hitCircleBase.Center.x,
				ball.Position.y + ballVy * t - ballRadius * collEvent.HitNormal.y - _hitCircleBase.Center.y
			);

			// distance from base center to contact point
			var distance = math.sqrt(dist.x * dist.x + dist.y * dist.y);

			// hit limits ???
			if (contactAng >= angleMax && angleSpeed > 0 || contactAng <= angleMin && angleSpeed < 0) {
				angleSpeed = 0f; // rotation stopped
			}

			// Unit Tangent vector velocity of contact point(rotate normal right)
			var invDistance = 1.0f / distance;
			collEvent.HitVelocity.x = -dist.y * invDistance;
			collEvent.HitVelocity.y = dist.x * invDistance;
			hitData.HitMomentBit = distance == 0;

			// recheck using actual contact angle of velocity direction
			var dv = new float2(
				ballVx - collEvent.HitVelocity.x * angleSpeed * distance, // delta velocity ball to face
				ballVy - collEvent.HitVelocity.y * angleSpeed * distance
			);

			var bnv = dv.x * collEvent.HitNormal.x + dv.y * collEvent.HitNormal.y; // dot Normal to delta v

			if (bnv >= 0) {
				// not hit ... ball is receding from face already, must have been embedded or shallow angled
				return -1.0f;
			}

			if (math.abs(bnv) <= PhysicsConstants.ContactVel && bFend <= PhysicsConstants.PhysTouch) {
				collEvent.IsContact = true;
				collEvent.HitOrgNormalVelocity = bnv;
			}

			collEvent.HitDistance = bFend; // actual contact distance ..

			return t;
		}

		#endregion

		#region Contact

		public void Contact(ref BallState ball, ref FlipperMovementState movementState, in CollisionEventData collEvent,
			in FlipperStaticData matData, in FlipperVelocityData velData, float dTime, in float3 acceleration,
			in float3 frictionAcceleration, in float3 frictionVelocity, in float3 frictionAngularMomentum)
		{
			var normal = collEvent.HitNormal;

			if (collEvent.HitDistance < -PhysicsConstants.Embedded) {
				// magic to avoid balls being pushed by each other through resting flippers!
				ball.Velocity += 0.1f * normal;
			}

			GetRelativeVelocity(normal, ball, in movementState, out var vRel, out var rB, out var rF);
			var frictionBall = ball;
			frictionBall.Velocity = frictionVelocity;
			frictionBall.AngularMomentum = frictionAngularMomentum;
			GetRelativeVelocity(normal, frictionBall, in movementState, out var frictionVRel,
				out var frictionRB, out var frictionRF);

			// this should be zero, but only up to +/- C_CONTACTVEL
			var normVel = math.dot(vRel, normal);

			// If some collision has changed the ball's velocity, we may not have to do anything.
			if (normVel <= PhysicsConstants.ContactVel) {
				// compute accelerations of point on ball and flipper
				var aB = BallState.SurfaceAcceleration(in ball, in rB, in acceleration);
				var aF = FlipperMovementState.SurfaceAcceleration(in movementState, in velData, in rF);
				var aRel = aB - aF;
				var frictionAB = BallState.SurfaceAcceleration(in frictionBall, in frictionRB, in frictionAcceleration);
				var frictionAF = FlipperMovementState.SurfaceAcceleration(in movementState, in velData, in frictionRF);
				var frictionARel = frictionAB - frictionAF;

				// time derivative of the normal vector
				var normalDeriv = Math.CrossZ(movementState.AngleSpeed, normal);

				// Relative acceleration in the normal direction. The gap closes with the acceleration
				// of the ball's center, not of its material contact point: the centripetal term of the
				// latter (w x (w x rB), >= 0 along the normal for any spin) read as accelerating away,
				// and a spinning ball lost its support. Friction below keeps the material point (slip).
				var normAcc = math.dot(acceleration - aF, normal) + 2.0f * math.dot(normalDeriv, vRel);

				if (normAcc >= 0) {
					return; // objects accelerating away from each other, nothing to do
				}

				// hypothetical accelerations arising from a unit contact force in normal direction
				var aBc = ball.InvMass * normal;
				var cross = math.cross(rF, -normal);
				var aFc = math.cross(cross / matData.Inertia, rF);
				var contactForceAcc = math.dot(normal, aBc - aFc);

				// find j >= 0 such that normAcc + j * contactForceAcc >= 0  (bodies should not accelerate towards each other)
				var j = -normAcc / contactForceAcc;

				// kill any existing normal velocity
				ball.Velocity += (j * dTime * ball.InvMass - collEvent.HitOrgNormalVelocity) * normal;
				movementState.ApplyImpulse(j * dTime * cross, matData.Inertia);

				// apply friction

				// first check for slippage
				var frictionNormVel = math.dot(frictionVRel, normal);
				var slip = frictionVRel - frictionNormVel * normal; // calc the tangential slip velocity
				var frictionNormAcc = math.dot(frictionAcceleration - frictionAF, normal) + 2.0f * math.dot(normalDeriv, frictionVRel);
				var frictionNormalForce = math.max(0f, -frictionNormAcc / contactForceAcc);
				var maxFriction = frictionNormalForce * Header.Material.Friction;
				var slipSpeed = math.length(slip);
				float3 slipDir;
				float3 crossF;
				float numer;
				float denomF;

				if (slipSpeed < PhysicsConstants.Precision) {
					// slip speed zero - static friction case
					var slipAcc = frictionARel - math.dot(frictionARel, normal) * normal; // calc the tangential slip acceleration

					// neither slip velocity nor slip acceleration? nothing to do here
					if (math.lengthsq(slipAcc) < 1e-6) {
						return;
					}

					slipDir = math.normalize(slipAcc);
					numer = math.dot(-slipDir, frictionARel);
					crossF = math.cross(rF, slipDir);
					denomF = math.dot(slipDir, math.cross(crossF / matData.Inertia, rF)); // the flipper's inertia adds to the ball's, as in the dynamic case

				} else {
					// nonzero slip speed - dynamic friction case
					slipDir = slip / slipSpeed;

					numer = math.dot(-slipDir, frictionVRel);
					crossF = math.cross(rF, slipDir);
					denomF = math.dot(slipDir, math.cross(crossF / matData.Inertia, rF));
				}

				var crossB = math.cross(rB, slipDir);
				var denomB = ball.InvMass + math.dot(slipDir, math.cross(crossB / ball.Inertia, rB));
				var friction = math.clamp(numer / (denomB + denomF), -maxFriction, maxFriction);

				ball.ApplySurfaceImpulse(dTime * friction * crossB, dTime * friction * slipDir);
				movementState.ApplyImpulse(-dTime * friction * crossF, matData.Inertia);
			}
		}

		internal float3 SurfaceVelocity(in FlipperMovementState movement, in float3 point)
		{
			var arm = point - new float3(_hitCircleBase.Center, point.z);
			return FlipperMovementState.SurfaceVelocity(in movement, in arm);
		}

		private void GetRelativeVelocity(in float3 normal, in BallState ball, in FlipperMovementState movementState, out float3 vRel, out float3 rB, out float3 rF)
		{
			rB = -ball.Radius * normal;
			var hitPos = ball.Position + rB;

			var cF = new float3(
				_hitCircleBase.Center.x,
				_hitCircleBase.Center.y,
				ball.Position.z // make sure collision happens in same z plane where ball is
			);

			rF = hitPos - cF; // displacement relative to flipper center
			var vB = BallState.SurfaceVelocity(in ball, in rB);
			var vF = FlipperMovementState.SurfaceVelocity(in movementState, in rF);
			vRel = vB - vF;
		}

		#endregion

		#region LiveCatch

		public static void LiveCatch(ref BallState ball, ref CollisionEventData collEvent, in FlipperTricksData tricks, float3 flipperPos, in FlipperStaticData matData, uint msec) {
			if (!tricks.UseFlipperLiveCatch)
				return;

			// Vector from position of the flipper ball to ball
			var flipperToBall = ball.Position - flipperPos;
			var hitTangent = Math.CrossZ(1f, collEvent.HitNormal);
			var ballPosition = math.dot(hitTangent, flipperToBall);
			var liveDist = math.abs(ballPosition);
			//Logger.Info("BallPosition = {0}", liveDist);
			if (liveDist >= tricks.LiveCatchDistanceMax) {
				//Logger.Info("BallPosition = {0} -> no calculation", ballPosition);
				return;
			}
			if (liveDist <= tricks.LiveCatchDistanceMin) {
				//Logger.Info("BallPosition = {0} -> no calculation", ballPosition);
				return;
			}

			var impactSpeed = math.max(math.dot(collEvent.HitNormal, ball.Velocity) * -1f, -collEvent.HitOrgNormalVelocity);
			if (impactSpeed <= tricks.LiveCatchMinimalBallSpeed) {
				return;
			}

			var catchTime = (float)(msec - tricks.FlipperAngleEndTime * 1000);
			if (catchTime > tricks.LiveCatchFullTime) {
				return;
			}

			var flipperAxis = hitTangent;
			if (ballPosition < 0f) {
				flipperAxis = -flipperAxis;
			}
			var tangentSpeed = math.dot(ball.Velocity, flipperAxis);
			var movingTowardTip = tangentSpeed > 0f;

			if (liveDist <= tricks.LiveCatchBaseDampenDistance) {
				if (movingTowardTip && liveDist < tricks.LiveCatchBaseDampenDistance) {
					ball.Velocity *= tricks.LiveCatchBaseDampen;
					ball.AngularMomentum *= tricks.LiveCatchBaseDampen;
				}
				return;
			}

			// Modern VPW live catch zeroes the flipper-face rebound, but keeps VPE's orientation-independent normal.
			ball.Velocity -= math.dot(collEvent.HitNormal, ball.Velocity) * collEvent.HitNormal;

			var liveCatchBounceSpeed = tricks.LiveCatchMinimalBounceSpeedMultiplier;
			if (catchTime > tricks.LiveCatchPerfectTime && tricks.LiveCatchFullTime > 0f) {
				liveCatchBounceSpeed += (catchTime - tricks.LiveCatchPerfectTime) * tricks.LiveCatchInaccurateBounceSpeedMultiplier / tricks.LiveCatchFullTime;
			}
			if (catchTime <= tricks.LiveCatchPerfectTime && movingTowardTip) {
				ball.Velocity -= flipperAxis * tangentSpeed;
			}

			// VPX applies this as table Y velocity; VPE applies the same speed away from the flipper face.
			ball.Velocity += collEvent.HitNormal * liveCatchBounceSpeed;
			ball.AngularMomentum = float3.zero;
		}

		#endregion
		#region Collision

		public void Collide(ref BallState ball, ref CollisionEventData collEvent, ref FlipperMovementState movementState,
			ref NativeQueue<EventData>.ParallelWriter events, in int ballId, in FlipperTricksData tricks, in FlipperStaticData matData,
			in FlipperVelocityData velData, in FlipperHitData hitData, uint timeMsec)
			=> Collide(ref ball, ref collEvent, ref movementState, ref events, in ballId, in tricks,
				in matData, in velData, in hitData, timeMsec, out _);

		public void Collide(ref BallState ball, ref CollisionEventData collEvent, ref FlipperMovementState movementState,
			ref NativeQueue<EventData>.ParallelWriter events, in int ballId, in FlipperTricksData tricks, in FlipperStaticData matData,
			in FlipperVelocityData velData, in FlipperHitData hitData, uint timeMsec, out float impactSpeed)
		{
			impactSpeed = 0;
			var normal = collEvent.HitNormal;
			GetRelativeVelocity(normal, ball, movementState, out var vRel, out var rB, out var rF);

			var bnv = math.dot(normal, vRel); // relative normal velocity

			if (bnv >= -PhysicsConstants.LowNormVel) {
				// nearly receding ... make sure of conditions
				if (bnv > PhysicsConstants.LowNormVel) {
					// otherwise if clearly approaching .. process the collision
					// is this velocity clearly receding (i.E must > a minimum)
					return;
				}

				//#ifdef PhysicsConstants.EMBEDDED
				if (collEvent.HitDistance < -PhysicsConstants.Embedded) {
					bnv = -PhysicsConstants.EmbedShot; // has ball become embedded???, give it a kick

				} else {
					return;
				}

				//#endif
			}

			//#ifdef PhysicsConstants.DISP_GAIN
			// correct displacements, mostly from low velocity blindness, an alternative to true acceleration processing
			var hitDist = -PhysicsConstants.DispGain * collEvent.HitDistance; // distance found in hit detection
			if (hitDist > 1.0e-4) {
				if (hitDist > PhysicsConstants.DispLimit) {
					hitDist = PhysicsConstants.DispLimit; // crossing ramps, delta noise
				}

				// push along norm, back to free area; use the norm, but is not correct
				ball.Position += hitDist * collEvent.HitNormal;
			}
			//#endif

			// angular response to impulse in normal direction
			var angResp = math.cross(rF, normal);

			/*
			 * Check if flipper is in contact with its stopper and the collision impulse
			 * would push it beyond the stopper. In that case, don"t allow any transfer
			 * of kinetic energy from ball to flipper. This avoids overly dead bounces
			 * in that case.
			 */
			var angImp = -angResp.z; // minus because impulse will apply in -normal direction
			var flipperResponseScaling = 1.0f;
			if (velData.IsInContact && velData.ContactTorque * angImp >= 0f) {
				// if impulse pushes against stopper, allow no loss of kinetic energy to flipper
				// (still allow flipper recoil, but a diminished amount)
				angResp.x = 0;
				angResp.y = 0;
				angResp.z = 0;
				flipperResponseScaling = 0.5f;
			}

			/*
			 * Rubber has a coefficient of restitution which decreases with the impact velocity.
			 * We use a heuristic model which decreases the COR according to a falloff parameter:
			 * 0 = no falloff, 1 = half the COR at 1 m/s (18.53 speed units)
			 */
			var epsilon = Math.ElasticityWithFalloff(Header.Material.Elasticity, Header.Material.ElasticityFalloff, bnv);
			if (tricks.UseFlipperTricksPhysics)
				epsilon *= tricks.ElasticityMultiplier;

			var pv1 = angResp / matData.Inertia;
			var impulse = -(1.0f + epsilon) * bnv / (ball.InvMass + math.dot(normal, math.cross(pv1, rF)));
			var flipperImp = -(impulse * flipperResponseScaling) * normal;

			var rotI = math.cross(rF, flipperImp);
			if (velData.IsInContact) {
				if (rotI.z * velData.ContactTorque < 0) {
					// pushing against the solenoid?

					// Get a bound on the time the flipper needs to return to static conditions.
					// If it"s too short, we treat the flipper as static during the whole collision.
					var recoilTime = -rotI.z / velData.ContactTorque; // time flipper needs to eliminate this impulse, in 10ms

					// Check ball normal velocity after collision. If the ball rebounded
					// off the flipper, we need to make sure it does so with full
					// reflection, i.E., treat the flipper as static, otherwise
					// we get overly dead bounces.
					var bnvAfter = bnv + impulse * ball.InvMass;

					if (recoilTime <= 0.5 || bnvAfter > 0) {
						// treat flipper as static for this impact
						impulse = -(1.0f + epsilon) * bnv * ball.Mass;
						flipperImp.x = 0;
						flipperImp.y = 0;
						flipperImp.z = 0;
						rotI.x = 0;
						rotI.y = 0;
						rotI.z = 0;
					}
				}
			}

			ball.Velocity += impulse * ball.InvMass * normal; // new velocity for ball after impact
			movementState.ApplyImpulse(rotI, matData.Inertia);

			// apply friction
			var tangent = vRel - math.dot(vRel, normal) * normal; // calc the tangential velocity

			var tangentSpSq = math.lengthsq(tangent);
			if (tangentSpSq > 1e-6) {
				tangent /= math.sqrt(tangentSpSq); // normalize to get tangent direction
				var vt = math.dot(vRel, tangent); // get speed in tangential direction

				// compute friction impulse
				var crossB = math.cross(rB, tangent);
				var pv12 = crossB / ball.Inertia;
				var kt = ball.InvMass + math.dot(tangent, math.cross(pv12, rB));

				var crossF = math.cross(rF, tangent);
				var pv13 = crossF / matData.Inertia;
				kt += math.dot(tangent, math.cross(pv13, rF)); // flipper only has angular response

				// friction impulse can't be greater than coefficient of friction times collision impulse (Coulomb friction cone)
				var maxFriction = Header.Material.Friction * impulse;
				var jt = math.clamp(-vt / kt, -maxFriction, maxFriction);

				ball.ApplySurfaceImpulse(
					jt * crossB,
					jt * tangent
				);
				movementState.ApplyImpulse(-jt * crossF, matData.Inertia);
			}

			LiveCatch(ref ball, ref collEvent, in tricks, new float3(_hitCircleBase.Center, ball.Position.z), in matData, timeMsec);

			// event
			if (bnv < -0.25f && timeMsec - movementState.LastHitTime > 250) {
				// limit rate to 250 milliseconds per event
				var flipperHit = hitData.HitMomentBit ? -1.0f : -bnv;
				// Match the VP flipper collide callback, including its existing debounce.
				if (flipperHit > 0) impactSpeed = flipperHit; // move event processing to end of collision handler...
				if (flipperHit < 0f) {
					// simple hit event
					events.Enqueue(new EventData(EventId.HitEventsHit, Header.ItemId, ballId, true));

				} else {
					// collision velocity (normal to face)
					events.Enqueue(new EventData(EventId.FlipperEventsCollide, Header.ItemId, ballId, flipperHit));
				}
			}
			movementState.LastHitTime = timeMsec; // keep resetting until idle for 250 milliseconds
		}

		#endregion

		#region Transformation

		public static bool IsTransformable(float4x4 matrix, bool printDetails = false)
		{
			// position: fully transformable: 3d (center + ZLow)
			// scale: none
			// rotation: z is start angle, otherwise none

			var scale = matrix.GetScale();
			var rotation = matrix.GetRotationVector();
			var rotated = math.abs(rotation.x) > Collider.Tolerance || math.abs(rotation.y) > Collider.Tolerance;
			var scaled = math.abs(scale.x - 1) > Collider.Tolerance || math.abs(scale.y - 1) > Collider.Tolerance || math.abs(scale.z - 1) > Collider.Tolerance;

			if (printDetails) {
				if (rotated) {
					Logger.Warn("Flipper rotation is at {RotationX}/{RotationY}, but only z-rotation is supported.", rotation.x, rotation.y);
				}
				if (scaled) {
					Logger.Warn("Flipper scale is at {ScaleX}/{ScaleY}/{ScaleZ}, but no scale is supported.", scale.x, scale.y, scale.z);
				}
			}

			return !rotated && !scaled;
		}

		public void Transform(FlipperCollider flipperCollider, float4x4 matrix)
		{
			#if UNITY_EDITOR
			if (!IsTransformable(matrix, true)) {
				throw new System.InvalidOperationException($"Matrix {matrix} cannot transform flipper.");
			}
			#endif

			TransformAabb(matrix);
			_hitCircleBase = _hitCircleBase.Transform(matrix);
			Position = matrix.MultiplyPoint(flipperCollider.Position);
		}

		public FlipperCollider Transform(float4x4 matrix)
		{
			Transform(this, matrix);
			return this;
		}

		public Aabb GetTransformedAabb(float4x4 matrix)
		{
			return Bounds.Aabb.Transform(matrix);
		}

		public FlipperCollider TransformAabb(float4x4 matrix)
		{
			Bounds = new ColliderBounds(Header.ItemId, Header.Id, GetTransformedAabb(matrix));
			return this;
		}

		#endregion

		public override string ToString() => $"FlipperCollider[{Header.ItemId}] ({_hitCircleBase.Center.x}/{_hitCircleBase.Center.y}) {_zLow} -> {_zHigh}";
	}
}
