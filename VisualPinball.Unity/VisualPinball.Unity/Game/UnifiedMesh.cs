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
		// Low three bits mark edges with a reverse triangle or authored line.
		// The next three mark complete coplanar seams, including T-junctions.
		private const int SeamShift = 3;
		private const float EdgeToleranceSq = 1e-8f;

		private void BuildMesh(ref NativeColliders colliders)
		{
			var edges = new MeshEdges();
			ref var rims = ref _unified.MeshRims;
			rims.ResizeUninitialized(colliders.Length);
			for (var id = 0; id < colliders.Length; id++) {
				rims[id] = 0;
				ref var h = ref colliders.GetHeader(id);
				if (!h.IsTransformed) continue;
				if (h.Type == ColliderType.Triangle) {
					ref var t = ref colliders.Triangle(id);
					edges.Add(h.ItemId, t.Rgv0, t.Rgv1, id, 1);
					edges.Add(h.ItemId, t.Rgv1, t.Rgv2, id, 2);
					edges.Add(h.ItemId, t.Rgv2, t.Rgv0, id, 4);
				} else if (h.Type == ColliderType.Line3D) {
					ref var l = ref colliders.Line3D(id);
					edges.Add(h.ItemId, l.Start, l.End);
					edges.Add(h.ItemId, l.End, l.Start);
				}
			}
			for (var id = 0; id < colliders.Length; id++) {
				ref var h = ref colliders.GetHeader(id);
				if (h.Type != ColliderType.Triangle || !h.IsTransformed) continue;
				ref var t = ref colliders.Triangle(id);
				edges.Match(ref colliders, ref rims, id, 1, t.Rgv0, t.Rgv1);
				edges.Match(ref colliders, ref rims, id, 2, t.Rgv1, t.Rgv2);
				edges.Match(ref colliders, ref rims, id, 4, t.Rgv2, t.Rgv0);
			}
		}

		// Load-time adjacency only. A face can press without its neighbour
		// being a candidate, so the pressed set alone cannot identify seams.
		private sealed class MeshEdges
		{
			// One-based links keep zero as the empty bucket. Normalise signed
			// zeros before hashing vertices from mirrored geometry.
			private readonly Dictionary<(int Item, float3 Start), int> _heads = new();
			private readonly List<(int Next, int Face, int Bit, float3 End)> _edges = new();
			private readonly List<int> _chain = new();

			internal void Add(int item, float3 a, float3 b, int face = -1, int bit = 0)
			{
				a = math.select(a, float3.zero, a == 0);
				_heads.TryGetValue((item, a), out var head);
				_edges.Add((head, face, bit, b));
				_heads[(item, a)] = _edges.Count;
			}

			internal void Match(ref NativeColliders colliders, ref NativeList<byte> rims, int id, int bit, float3 a, float3 b)
			{
				// Walk back from B to A along the original chord. Each link
				// must start at the preceding endpoint and make forward progress.
				var item = colliders.GetItemId(id);
				var normal = colliders.Triangle(id).Normal();
				var axis = a - b;
				var lengthSq = math.lengthsq(axis);
				var cursor = b;
				var progress = 0f;
				_chain.Clear();
				while (_heads.TryGetValue((item, math.select(cursor, float3.zero, cursor == 0)), out var head)) {
					var next = -1;
					var best = progress;
					for (var i = head; i != 0; i = _edges[i - 1].Next) {
						var edge = _edges[i - 1];
						var complete = math.all(edge.End == a);
						if (complete && _chain.Count == 0) rims[id] |= (byte)bit;
						if (edge.Face < 0 || edge.Face == id) continue;
						var delta = edge.End - b;
						var along = math.dot(delta, axis);
						if (along <= best) continue;
						if (!complete && (along >= lengthSq || math.lengthsq(math.cross(delta, axis)) > EdgeToleranceSq * lengthSq)) continue;
						if (math.lengthsq(colliders.Triangle(edge.Face).Normal() - normal) >= 1e-10f) continue;
						next = i - 1;
						best = along;
						if (complete) break;
					}
					if (next < 0) return;
					_chain.Add(next);
					progress = best;
					cursor = _edges[next].End;
					if (!math.all(cursor == a)) continue;
					rims[id] |= (byte)(bit << SeamShift);
					foreach (var index in _chain) {
						var edge = _edges[index];
						rims[edge.Face] |= (byte)(edge.Bit << SeamShift);
					}
					return;
				}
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
					// Grow one pressed region through shared edges. Opposite
					// shores of a slot need independent clipping planes. Next
					// is scratch until Newton assembles its contact lists.
					face.Used = true;
					face.Next = -1;
					var tail = j;
					for (var k = j; k >= 0; k = mesh.GetElementAsRef(k).Next) {
						ref var tri = ref mesh.GetElementAsRef(k);
						ref var source = ref colliders.Triangle(tri.ColliderId);
						for (var m = j + 1; m < mesh.Length; m++) {
							ref var neighbour = ref mesh.GetElementAsRef(m);
							if (neighbour.Used || neighbour.ItemId != face.ItemId || colliders.GetHeader(neighbour.ColliderId).Type != ColliderType.Triangle
								|| math.lengthsq(face.Normal - neighbour.Normal) > 1e-10 || math.abs(face.Depth - neighbour.Depth) > 1e-7) continue;
							ref var next = ref colliders.Triangle(neighbour.ColliderId);
							if (!SharesEdge(source.Rgv0, source.Rgv1, in next) && !SharesEdge(source.Rgv1, source.Rgv2, in next)
								&& !SharesEdge(source.Rgv2, source.Rgv0, in next)) continue;
							mesh.GetElementAsRef(tail).Next = m;
							neighbour.Next = -1;
							neighbour.Used = true;
							tail = m;
						}
						ref var f = ref colliders.Triangle(tri.ColliderId);
						var seams = tri.ColliderId < _unified.MeshRims.Length ? _unified.MeshRims[tri.ColliderId] >> SeamShift : 0;
						TrimMeshEdge(ref colliders, in ball, in tri, f.Rgv0, f.Rgv1, normal, radius, (seams & 1) != 0);
						TrimMeshEdge(ref colliders, in ball, in tri, f.Rgv1, f.Rgv2, normal, radius, (seams & 2) != 0);
						TrimMeshEdge(ref colliders, in ball, in tri, f.Rgv2, f.Rgv0, normal, radius, (seams & 4) != 0);
					}
					if (face.Next >= 0 && dents.Faces[dents.Faces.Length - 1].Count > 0)
						CheckMeshConcavity(ref colliders, in ball, j, radius);
				}
				var count = dents.Faces.Length;
				if (count == 0) continue;
				if (count == 1 && dents.Faces[0].Count == 0) {
					EmitMesh(ref mesh.GetElementAsRef(dents.Faces[0].Region));
					continue;
				}
				dents.Solve(radius);
				// Crease-linked shares describe a single patch. Disconnected
				// dents have their own contact directions and friction memory.
				for (var j = 0; j < count; j++) {
					ref var d = ref dents.Faces.GetElementAsRef(j);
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
					ref var c = ref mesh.GetElementAsRef(d.Region);
					c.Depth = math.pow(energy.Value / 0.4, 0.4);
					c.Normal = -energy.Gradient / force;
					c.MeshGradient = force / (c.Depth * math.sqrt(c.Depth));
					c.IncomingSpeed = -math.dot((double3)ball.Velocity, c.Normal);
					EmitMesh(ref c);
				}
			}
			for (var i = 0; i < mesh.Length; i++) {
				ref var c = ref mesh.GetElementAsRef(i);
				if (!c.Used) AddContact(ref c);
			}
			mesh.Clear();
		}

		// Removing shared edges leaves a convex intersection only if
		// every triangle lies inside every remaining half-plane.
		private void CheckMeshConcavity(ref NativeColliders colliders, in BallState ball, int head, double radius)
		{
			ref var mesh = ref _unified.Mesh;
			ref var dents = ref _unified.Dents;
			for (var k = head; k >= 0; k = mesh.GetElementAsRef(k).Next) {
				ref var t = ref colliders.Triangle(mesh.GetElementAsRef(k).ColliderId);
				if (!dents.Outside((double3)(ball.Position - t.Rgv0) * Length)
					&& !dents.Outside((double3)(ball.Position - t.Rgv1) * Length)
					&& !dents.Outside((double3)(ball.Position - t.Rgv2) * Length)) continue;

				// A concave patch is the union of disjoint triangle interiors.
				// Integrate their contributions into one contact and one history.
				for (var i = head; i >= 0; i = mesh.GetElementAsRef(i).Next) {
					ref var part = ref colliders.Triangle(mesh.GetElementAsRef(i).ColliderId);
					dents.AddPiece((double3)(ball.Position - part.Rgv0) * Length,
						(double3)(ball.Position - part.Rgv1) * Length, (double3)(ball.Position - part.Rgv2) * Length, radius);
				}
				return;
			}
		}

		private void EmitMesh(ref UnifiedContact c)
		{
			// Write the result in place. Only the mesh scratch entry is spent;
			// the accepted copy must remain available for the next patch match.
			c.Used = false;
			AddContact(ref c);
			c.Used = true;
		}

		private void TrimMeshEdge(ref NativeColliders colliders, in BallState ball, in UnifiedContact face,
			float3 a, float3 b, double3 normal, double radius, bool internalEdge)
		{
			var offset = ball.Position - a;
			var e = b - a;
			var closest = UnifiedGeometry.EdgeOffset(ball.Position, a, b, out var t, out _);
			if (math.lengthsq(closest) > ball.Radius * ball.Radius) return;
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

		internal static bool SharesEdge(float3 a, float3 b, in TriangleCollider t)
			=> OppositeEdge(a, b, -1, t.Rgv0, t.Rgv1) || OppositeEdge(a, b, -1, t.Rgv1, t.Rgv2) || OppositeEdge(a, b, -1, t.Rgv2, t.Rgv0);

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
			if (hi <= lo || hi <= 0 || lo >= lengthSq || t >= 0 && (t * lengthSq < lo || t * lengthSq > hi)) return false;
			return math.lengthsq(math.cross(c - a, e)) <= EdgeToleranceSq * lengthSq
				&& math.lengthsq(math.cross(d - a, e)) <= EdgeToleranceSq * lengthSq;
		}

		private static bool SameEdge(float3 a, float3 b, float3 c, float3 d) => math.all(a == c) && math.all(b == d);
	}
}
