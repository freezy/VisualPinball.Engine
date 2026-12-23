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

using Unity.Collections;
using Unity.Mathematics;
using VisualPinball.Engine.VPT;
using VisualPinball.Unity.Collections;

namespace VisualPinball.Unity
{
	// Signed gaps in the collider's local VP units. A pressed surface must still
	// be sampled while separating: the ordinary HitTest rejects receding balls.
	internal struct UnifiedGeometry
	{
		internal float3 Normal;
		internal float Gap;
		internal float3 Pivot;
		internal float3 Axis;
		internal float EffectiveRadius;
		internal bool Bat;
		internal bool BatTop, BatBase;
		internal float Station;

		private bool Radial(float3 offset, float radius, float surfaceRadius = 0)
		{
			var distance = math.length(offset);
			if (distance < 1e-6f) return false;
			Normal = offset / distance;
			Gap = distance - radius - surfaceRadius;
			if (surfaceRadius > 0) EffectiveRadius = radius * surfaceRadius / (radius + surfaceRadius);
			return true;
		}

		private bool Flat(float3 offset, float3 normal, float radius)
		{
			Normal = normal;
			var distance = math.dot(offset, normal);
			Gap = distance - radius;
			return distance >= 0 && math.lengthsq(normal) > 0.99f;
		}

		// Exact common tangent and circular end caps of the tapered bat.
		private bool Flipper(in FlipperCollider bat, in FlipperState state, float3 point, float3 travel, float radius)
		{
			if (math.max(point.z, point.z + travel.z) < bat.Bottom
				|| math.min(point.z, point.z + travel.z) > bat.Top + radius) return false;
			Pivot = bat.Position;
			Axis = new float3(0, 0, 1);
			Bat = true;
			math.sincos(state.Movement.Angle, out var sin, out var cos);
			var along = new float2(sin, -cos);
			var across = new float2(cos, sin);
			var delta = point.xy - Pivot.xy;
			var length = state.Static.FlipperRadius;
			var tip = state.Static.EndRadius;
			if (length <= math.abs(bat.BaseRadius - tip)) return false;
			var taper = (bat.BaseRadius - tip) / length;
			var side = math.sqrt(1 - taper * taper);
			var lateral = math.dot(delta, across);
			var station = math.dot(delta, along) - math.abs(lateral) * taper / side;
			float distance;
			if (station <= 0 || station >= length) {
				BatBase = station <= 0;
				var cap = station <= 0 ? bat.BaseRadius : tip;
				var offset = station <= 0 ? delta : delta - length * along;
				distance = math.length(offset) - cap;
				Normal = new float3(math.normalizesafe(offset, across), 0);
				EffectiveRadius = radius * cap / (radius + cap);
			} else {
				Normal = new float3(taper * along + (lateral >= 0 ? side : -side) * across, 0);
				distance = math.dot(Normal.xy, delta) - bat.BaseRadius;
			}
			// The rubber is a band. An airborne ball can clear it, graze its
			// upper edge, or land on the inset plastic top of the bat.
			var bottom = math.min(bat.Top, bat.Bottom + (float)(0.009144 / UnifiedContactLaw.Length));
			var top = math.min(bat.Top, bottom + (float)(0.011176 / UnifiedContactLaw.Length));
			var z = point.z - math.clamp(point.z, bottom, top);
			var up = point.z - bat.Top;
			var rim = math.max(0, distance + (float)(0.0032 / UnifiedContactLaw.Length));
			if (up >= 0 && rim * rim + up * up <= distance * distance + z * z) {
				BatTop = true;
				BatBase = false;
				EffectiveRadius = radius;
				var toward = rim * Normal + new float3(0, 0, up);
				Normal = math.normalizesafe(toward, new float3(0, 0, 1));
				Gap = math.length(toward) - radius;
			} else if (z != 0 && distance > 0) {
				return Radial(distance * Normal + new float3(0, 0, z), radius);
			} else {
				Gap = distance - radius;
			}
			return true;
		}

		internal static bool Owns(in ColliderHeader h)
		{
			if (h.ItemType == ItemType.Trigger || h.ItemType == ItemType.Kicker) return false;
			switch (h.Type) {
				case ColliderType.Plane:
				case ColliderType.Triangle:
				case ColliderType.Circle:
				case ColliderType.Line:
				case ColliderType.LineZ:
				case ColliderType.Line3D:
				case ColliderType.LineSlingShot:
				case ColliderType.Point:
				case ColliderType.Flipper:
					return true;
				default:
					return false;
			}
		}

		internal bool Sample(ref NativeColliders colliders, int id, in ColliderHeader header, ref PhysicsState state,
			in BallState ball, float horizon, ref NativeParallelHashMap<int, float4x4> inverses,
			float3 offset = default, float3 velocity = default, byte rims = 0)
		{
			EffectiveRadius = ball.Radius;
			var matrix = float4x4.identity;
			var point = ball.Position - offset;
			var travel = (ball.Velocity - velocity) * horizon;
			var local = !header.IsTransformed;
			var scale = 1f;
			var normalMatrix = float3x3.identity;
			if (local) {
				matrix = state.GetNonTransformableColliderMatrix(id, ref colliders);
				if (!inverses.TryGetValue(header.ItemId, out var inverse)) {
					inverse = math.inverse(matrix);
					inverses.Add(header.ItemId, inverse);
				}
				point = math.transform(inverse, point);
				travel = math.rotate(inverse, travel);
				scale = math.length(matrix.c0.xyz);
				if (!(scale > 1e-6f)) return false;
				EffectiveRadius /= scale;
				normalMatrix = math.transpose(new float3x3(inverse.c0.xyz, inverse.c1.xyz, inverse.c2.xyz));
			}
			if (!SampleLocal(ref colliders, id, in header, ref state, point, travel, ball.Radius / scale, rims)) return false;
			if (local) {
				// Convert the tangent plane back to world VP units. With
				// nonuniform scale the distance depends on its direction.
				var n = math.mul(normalMatrix, Normal);
				var length = math.length(n);
				if (!(length > 1e-6f)) return false;
				Normal = n / length;
				Gap = (Gap + ball.Radius / scale) / length - ball.Radius;
				EffectiveRadius *= scale;
				if (Bat || header.Type == ColliderType.Plunger || header.Type == ColliderType.LineSlingShot) {
					Pivot = math.transform(matrix, Pivot);
					Axis = math.normalizesafe(math.rotate(matrix, Axis));
				}
			}
			return true;
		}

		private bool SampleLocal(ref NativeColliders colliders, int id, in ColliderHeader header, ref PhysicsState state, float3 p, float3 travel, float radius, byte rims)
		{
			switch (header.Type) {
				case ColliderType.Plane: {
					ref var plane = ref colliders.Plane(id);
					Normal = plane.Normal;
					// PlayfieldApi stores glass height as a positive table height.
					var glass = header.ItemType == ItemType.Playfield && Normal.z < -0.9f;
					var distance = glass ? -math.abs(plane.Distance) : plane.Distance;
					Gap = math.dot(p, Normal) - distance - radius;
					return Gap >= -radius;
				}
				case ColliderType.Triangle: {
					ref var tri = ref colliders.Triangle(id);
					var a = tri.Rgv0;
					if (!Flat(p - a, tri.Normal(), radius)) return false;
					// Mesh edges and vertices have their own colliders. For an incoming
					// face test the projection at arrival, not at the start of the sweep.
					if (!colliders.IsKinematic && header.IsTransformed && Gap > 0.001f && Gap > -math.dot(travel, Normal) + 0.001f) return false;
					var q = p + travel * Arrival(travel);
					if (math.dot(math.cross(tri.Rgv1 - a, q - a), Normal) <= 0
						&& math.dot(math.cross(tri.Rgv2 - tri.Rgv1, q - tri.Rgv1), Normal) <= 0
						&& math.dot(math.cross(a - tri.Rgv2, q - tri.Rgv2), Normal) <= 0) return true;
					// The contact disk can reach a crease before its centre is
					// on this face. Keep the intersected part for SoftCut.
					if (rims == 0 || Gap >= 0 || Gap <= -radius || colliders.IsKinematic || !header.IsTransformed
						|| header.ItemType == ItemType.HitTarget || header.ItemType == ItemType.Rubber) return false;
					return (rims & 1) != 0 && Touches(p, a, tri.Rgv1, radius)
						|| (rims & 2) != 0 && Touches(p, tri.Rgv1, tri.Rgv2, radius)
						|| (rims & 4) != 0 && Touches(p, tri.Rgv2, a, radius);
				}
				case ColliderType.LineSlingShot: {
					ref var line = ref colliders.LineSlingShot(id);
					if (!Flat(new float3(p.xy - line.V1, 0), new float3(line.Normal, 0), radius)) return false;
					var edge = line.V2 - line.V1;
					var q = p + travel * Arrival(travel);
					var t = math.dot(q.xy - line.V1, edge) / math.max(1e-12f, math.lengthsq(edge));
					Station = t;
					Axis = new float3(math.normalizesafe(edge), 0);
					return t >= 0 && t <= 1 && q.z >= line.ZLow - radius * 0.5f && q.z <= line.ZHigh + radius * 0.5f;
				}
				case ColliderType.Line: {
					ref var line = ref colliders.Line(id);
					if (!Flat(new float3(p.xy - line.V1, 0), new float3(line.Normal, 0), radius)) return false;
					if (!colliders.IsKinematic && header.IsTransformed && Gap > 0.001f && Gap > -math.dot(travel, Normal) + 0.001f) return false;
					var q = p + travel * Arrival(travel);
					var edge = line.V2 - line.V1;
					var t = math.dot(q.xy - line.V1, edge);
					return t >= 0 && t <= math.lengthsq(edge) && q.z >= line.ZLow - radius * 0.5f && q.z <= line.ZHigh + radius * 0.5f;
				}
				case ColliderType.Line3D: {
					ref var line = ref colliders.Line3D(id);
					return Segment(p, travel, line.Start, line.End, radius);
				}
				case ColliderType.Point:
					return Radial(p - colliders.Point(id).P, radius);
				case ColliderType.LineZ: {
					ref var line = ref colliders.LineZ(id);
					if (!Radial(new float3(p.xy - line.XY, 0), radius)) return false;
					var z = p.z + travel.z * Arrival(travel);
					return z >= line.ZLow && z <= line.ZHigh;
				}
				case ColliderType.Circle: {
					ref var circle = ref colliders.Circle(id);
					if (!Radial(new float3(p.xy - circle.Center, 0), radius, circle.Radius)) return false;
					var z = p.z + travel.z * Arrival(travel);
					return z >= circle.ZLow - 0.5f * radius && z <= circle.ZHigh + 0.5f * radius;
				}
				case ColliderType.Plunger: {
					ref var rod = ref colliders.Plunger(id);
					var tip = (float)(UnifiedPlunger.TipRadius / UnifiedContactLaw.Length);
					var face = rod.LineSegEnd;
					var center = new float3((face.V1.x + face.V2.x) * 0.5f, face.V1.y + tip, face.ZLow + 25);
					Axis = new float3(0, 1, 0);
					// The cylindrical part trails the hemispherical nose.
					center.y += math.clamp(p.y - center.y, 0, (float)(0.006 / UnifiedContactLaw.Length));
					return Radial(p - center, radius, tip);
				}
				case ColliderType.Flipper:
					return Flipper(in colliders.Flipper(id), in state.GetFlipperState(id, ref colliders), p, travel, radius);
				default:
					return false;
			}
		}

		private static bool Touches(float3 p, float3 a, float3 b, float r)
			=> math.lengthsq(EdgeOffset(p, a, b, out _, out _)) < r * r;

		// Evaluate both end planes from their own vertex. Comparing the first
		// dot with |AB|² can round past B even when B's dot is still inside.
		// Include ties because a standalone line may have no point collider.
		internal static float3 EdgeOffset(float3 p, float3 a, float3 b, out float t, out bool inside)
		{
			var e = b - a;
			var fromA = math.dot(p - a, e);
			var fromB = math.dot(b - p, e);
			inside = fromA >= 0 && fromB >= 0;
			if (fromA <= 0) {
				t = 0;
				return p - a;
			}
			if (fromB <= 0) {
				t = 1;
				return p - b;
			}
			t = math.saturate(fromA / math.max(1e-12f, math.lengthsq(e)));
			return p - a - t * e;
		}

		// Test the infinite cylinder first. The centre can move past
		// an endpoint before the radial gap closes.
		internal bool Segment(float3 p, float3 travel, float3 a, float3 b, float radius)
		{
			var axis = b - a;
			var lengthSq = math.max(math.lengthsq(axis), 1e-12f);
			var t = math.dot(p - a, axis) / lengthSq;
			var offset = p - a - t * axis;
			if (!Radial(offset, radius)) return false;
			var q = p;
			if (Gap > 0.001f) {
				// Solve the radial quadratic before checking the end planes.
				// The linear closing-speed estimate is early for glancing hits.
				var radial = travel - axis * (math.dot(travel, axis) / lengthSq);
				var approach = -math.dot(offset, radial);
				if (approach <= 0) return false;
				var c = Gap * (Gap + 2 * radius);
				var discriminant = approach * approach - math.lengthsq(radial) * c;
				if (discriminant < 0) return false;
				q += travel * math.saturate(c / (approach + math.sqrt(discriminant)));
			}
			return math.dot(q - a, axis) >= 0 && math.dot(b - q, axis) >= 0;
		}

		private float Arrival(float3 travel) => Gap <= 0 ? 0 : math.saturate(Gap / math.max(1e-9f, -math.dot(travel, Normal)));
	}
}
