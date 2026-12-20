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

using Unity.Mathematics;
using UnityEngine;
using VisualPinball.Engine.Common;
using Random = Unity.Mathematics.Random;

namespace VisualPinball.Unity
{
	/// <summary>
	/// An infinite plane, aligned parallel to the playfield.
	/// </summary>
	///
	/// <remarks>
	/// Defined by normal (float3), distance to playfield
	/// </remarks>
	internal struct PlaneCollider : ICollider
	{
		public int Id
		{
			get => Header.Id;
			set => Header.Id = value;
		}

		public ColliderHeader Header;

		private readonly float3 _normal;
		private readonly float _distance;

		internal float3 Normal => _normal;
		internal float Distance => _distance;

		public ColliderBounds Bounds => new(Header.ItemId, Header.Id, new Aabb(float.MinValue, float.MaxValue, float.MinValue, float.MaxValue, float.MinValue, float.MaxValue));

		public PlaneCollider(float3 normal, float distance, ColliderInfo info) : this()
		{
			Header.Init(info, ColliderType.Plane);
			_normal = normal;
			_distance = distance;
		}

		public override string ToString() => $"PlaneCollider[{Header.ItemId}] {_distance} at ({_normal.x}/{_normal.y}/{_normal.z})";

		#region Narrowphase

		public float HitTest(ref CollisionEventData collEvent, in BallState ball, float dTime)
		{
			// speed in normal direction
			var bnv = math.dot(_normal, ball.Velocity);

			// return if clearly ball is receding from object
			if (bnv > PhysicsConstants.ContactVel) {
				return -1.0f;
			}

			// distance from plane to ball surface
			var bnd = math.dot(_normal, ball.Position) - ball.Radius - _distance;

			//!! solely responsible for ball through playfield?? check other places, too (radius*2??)
			if (bnd < ball.Radius * -2.0) {
				// excessive penetration of plane ... no collision HACK
				return -1.0f;
			}

			// A slow ball inside the touch layer is a contact. One embedded deeper used to be
			// ignored ("large distance, small velocity") and could sink through the playfield: it
			// collides now, so Collide pushes it out.
			var isContact = false;
			float hitTime;
			if (bnd <= PhysicsConstants.PhysTouch) {
				if (math.abs(bnv) <= PhysicsConstants.ContactVel && bnd >= -PhysicsConstants.PhysTouch) {
					hitTime = 0;
					isContact = true;

				} else if (bnd <= 0) {
					hitTime = 0; // zero time for rigid fast bodies

				} else {
					hitTime = bnd / -bnv;
				}

			} else if (math.abs(bnv) > PhysicsConstants.LowNormVel) { // not velocity low?
				hitTime = bnd / -bnv; // rate ok for safe divide

			} else {
				return -1.0f; // wait for touching
			}

			// time is outside this frame ... no collision
			if (float.IsNaN(hitTime) || float.IsInfinity(hitTime) || hitTime < 0 || hitTime > dTime) {
				return -1.0f;
			}

			// HitTest runs in the Burst-compiled physics loop, so it can't log. A zero
			// normal here would mean the playfield plane was created with one.
			collEvent.HitNormal = _normal;
			collEvent.HitDistance = bnd; // actual contact distance

			collEvent.IsContact = isContact;
			if (isContact) {
				collEvent.HitOrgNormalVelocity = bnv; // remember original normal velocity
			}

			return hitTime;
		}

		#endregion

		#region Collision

		public void Collide(ref BallState ball, in CollisionEventData collEvent, ref PhysicsState state)
		{
			BallCollider.Collide3DWall(ref ball, in Header.Material, in collEvent, in collEvent.HitNormal, ref state);

			// distance from plane to ball surface
			var bnd = math.dot(_normal, ball.Position) - ball.Radius - _distance;
			if (bnd < 0) {
				// if ball has penetrated, push it out of the plane
				ball.Position -= _normal * bnd;
			}
		}

		#endregion
	}
}
