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
using Unity.Collections;
using Unity.Mathematics;
using VisualPinball.Unity.Collections;
using static VisualPinball.Unity.UnifiedContactLaw;

namespace VisualPinball.Unity
{
	public partial struct PhysicsCycle
	{
		// Match directed edges once, in playfield space. Isolated one-sided
		// triangles without an authored rim must not acquire a capsule.
		private void BuildMesh(ref NativeColliders colliders)
		{
			var edges = new HashSet<(int, float3, float3)>();
			for (var id = 0; id < colliders.Length; id++) {
				ref var h = ref colliders.GetHeader(id);
				if (!h.IsTransformed) continue;
				if (h.Type == ColliderType.Triangle) {
					ref var t = ref colliders.Triangle(id);
					edges.Add((h.ItemId, t.Rgv0, t.Rgv1));
					edges.Add((h.ItemId, t.Rgv1, t.Rgv2));
					edges.Add((h.ItemId, t.Rgv2, t.Rgv0));
				} else if (h.Type == ColliderType.Line3D) {
					ref var l = ref colliders.Line3D(id);
					edges.Add((h.ItemId, l.Start, l.End));
					edges.Add((h.ItemId, l.End, l.Start));
				}
			}
			ref var rims = ref _unified.MeshRims;
			rims.ResizeUninitialized(colliders.Length);
			for (var id = 0; id < colliders.Length; id++) {
				ref var h = ref colliders.GetHeader(id);
				rims[id] = 0;
				if (h.Type != ColliderType.Triangle || !h.IsTransformed) continue;
				ref var t = ref colliders.Triangle(id);
				rims[id] = (byte)((edges.Contains((h.ItemId, t.Rgv1, t.Rgv0)) ? 1 : 0)
					| (edges.Contains((h.ItemId, t.Rgv2, t.Rgv1)) ? 2 : 0)
					| (edges.Contains((h.ItemId, t.Rgv0, t.Rgv2)) ? 4 : 0));
			}
		}

		// Only visit the broad phase's pressed features. Two triangles can
		// share a plane yet own different edges of the clipped region.
		private void FlushMesh(ref NativeColliders colliders, in BallState ball)
		{
			ref var mesh = ref _unified.Mesh;
			ref var dents = ref _unified.Dents;
			var radius = ball.Radius * Length;
			for (var i = 0; i < mesh.Length; i++) {
				ref var first = ref mesh.GetElementAsRef(i);
				if (first.Used || colliders.GetHeader(first.ColliderId).Type != ColliderType.Triangle) continue;
				dents.Clear();
				for (var j = i; j < mesh.Length; j++) {
					ref var face = ref mesh.GetElementAsRef(j);
					if (face.Used || face.ItemId != first.ItemId || colliders.GetHeader(face.ColliderId).Type != ColliderType.Triangle) continue;
					if (face.Depth <= 0 || face.Depth >= radius) {
						AddContact(ref face);
						face.Used = true;
						continue;
					}
					var normal = math.normalize(face.Normal);
					dents.Add(normal, face.Depth, j);
					for (var k = j; k < mesh.Length; k++) {
						ref var tri = ref mesh.GetElementAsRef(k);
						if (tri.Used || tri.ItemId != face.ItemId || colliders.GetHeader(tri.ColliderId).Type != ColliderType.Triangle
							|| math.lengthsq(face.Normal - tri.Normal) > 1e-10 || math.abs(face.Depth - tri.Depth) > 1e-7) continue;
						tri.Used = true;
						ref var f = ref colliders.Triangle(tri.ColliderId);
						TrimMeshEdge(ref colliders, in ball, in tri, f.Rgv0, f.Rgv1, normal, radius);
						TrimMeshEdge(ref colliders, in ball, in tri, f.Rgv1, f.Rgv2, normal, radius);
						TrimMeshEdge(ref colliders, in ball, in tri, f.Rgv2, f.Rgv0, normal, radius);
					}
				}
				var count = dents.Faces.Length;
				if (count == 0) continue;
				if (count == 1 && dents.Faces[0].Count == 0 || !dents.Solve(radius)) {
					for (var j = 0; j < count; j++) EmitMesh(dents.Faces[j].Region);
					continue;
				}
				// Crease-linked shares describe a single patch. Disconnected
				// dents have their own contact directions and friction memory.
				for (var j = 0; j < count; j++) {
					var d = dents.Faces[j];
					var energy = d.Energy;
					if (d.Count > 0) {
						for (var k = 0; k < count; k++) {
							if (k == j || dents.Faces[k].Component != d.Component) continue;
							if (k < j) { energy = default; break; }
							energy += dents.Faces[k].Energy;
						}
					}
					var force = math.length(energy.Gradient);
					if (!(energy.Value > 0 && force > 0)) continue;
					var c = mesh[d.Region];
					c.Used = false;
					c.Depth = math.pow(energy.Value / 0.4, 0.4);
					c.Normal = -energy.Gradient / force;
					c.MeshGradient = force / (c.Depth * math.sqrt(c.Depth));
					c.IncomingSpeed = -math.dot((double3)ball.Velocity, c.Normal);
					AddContact(ref c);
				}
			}
			for (var i = 0; i < mesh.Length; i++) {
				ref var c = ref mesh.GetElementAsRef(i);
				if (!c.Used) AddContact(ref c);
			}
			mesh.Clear();
		}

		private void EmitMesh(int index)
		{
			var c = _unified.Mesh[index];
			c.Used = false;
			AddContact(ref c);
		}

		private void TrimMeshEdge(ref NativeColliders colliders, in BallState ball, in UnifiedContact face,
			float3 a, float3 b, double3 normal, double radius)
		{
			var offset = ball.Position - a;
			var e = b - a;
			var t = math.saturate(math.dot(offset, e) / math.max(1e-12f, math.lengthsq(e)));
			if (math.lengthsq(offset - t * e) > ball.Radius * ball.Radius) return;
			var internalEdge = false;
			ref var mesh = ref _unified.Mesh;
			for (var k = 0; k < mesh.Length; k++) {
				ref var other = ref mesh.GetElementAsRef(k);
				if (other.ItemId != face.ItemId) continue;
				var id = other.ColliderId;
				switch (colliders.GetHeader(id).Type) {
					case ColliderType.Triangle:
						if (internalEdge || id == face.ColliderId || math.lengthsq(other.Normal - face.Normal) >= 1e-10) break;
						ref var tri = ref colliders.Triangle(id);
						internalEdge = OppositeEdge(a, b, t, tri.Rgv0, tri.Rgv1)
							|| OppositeEdge(a, b, t, tri.Rgv1, tri.Rgv2)
							|| OppositeEdge(a, b, t, tri.Rgv2, tri.Rgv0);
						break;
					case ColliderType.Point:
						var p = colliders.Point(id).P;
						if (math.all(p == a) || math.all(p == b)) other.Used = true;
						break;
					case ColliderType.Line3D:
						ref var line = ref colliders.Line3D(id);
						if (SameEdge(a, b, line.Start, line.End) || SameEdge(b, a, line.Start, line.End)) other.Used = true;
						break;
				}
			}
			if (!internalEdge) _unified.Dents.Clip(math.normalizesafe(math.cross((double3)e, normal)), (double3)offset * Length, radius);
		}

		// A triangulated playfield can have T-junctions. Clipping a
		// coplanar patch at both sides of such a seam erases its support.
		// Require positive overlap at the closest point. Edges which
		// merely share a vertex, or form a real gap, remain boundaries.
		private static bool OppositeEdge(float3 a, float3 b, float t, float3 c, float3 d)
		{
			if (SameEdge(b, a, c, d)) return true;
			var e = b - a;
			var lengthSq = math.lengthsq(e);
			var hi = math.dot(c - a, e);
			var lo = math.dot(d - a, e);
			if (hi <= lo || hi <= 0 || lo >= lengthSq || t * lengthSq < lo || t * lengthSq > hi) return false;
			const float toleranceSq = 1e-8f;
			return math.lengthsq(math.cross(c - a, e)) <= toleranceSq * lengthSq
				&& math.lengthsq(math.cross(d - a, e)) <= toleranceSq * lengthSq;
		}

		private static bool SameEdge(float3 a, float3 b, float3 c, float3 d) => math.all(a == c) && math.all(b == d);
	}
}
