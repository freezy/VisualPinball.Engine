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
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using VisualPinball.Unity.Collections;

namespace VisualPinball.Unity
{
	// bandpd::Path. A state is an arriving tangent, not just a circle.
	// The arrival determines which exit angles can follow without crossing
	// an obstacle. Only spans with competing constraints enter the search.
	internal unsafe struct UnifiedCordGraph : IDisposable
	{
		private enum Kind : byte { Notch, Post, Solid, Corner, Ball, Crossing }
		private struct Node
		{
			internal Kind Type;
			internal int Ball, Host, Index;
			internal uint OverlapMask;
			internal double2 P, Normal;
			internal double Radius, InteriorSq, Sign, Z;
			internal double3 Gradient;
		}

		private struct Run
		{
			internal double Angle, Length, Cost, Priority, Heuristic;
			internal double2 Dir;
			internal int Parent;
		}

		private NativeList<Node> _nodes;
		private NativeList<Run> _runs;
		private NativeList<byte> _status;
		private NativeList<int> _open;
		private NativeList<double2> _angles;
		private double2 _corners;
		private double _lift, _edge, _edgeInteriorSq, _span;
		private int _first, _end;
		internal double LiftSlope;

		internal UnifiedCordGraph(Allocator allocator)
		{
			this = default;
			_nodes = new NativeList<Node>(16, allocator);
			_runs = new NativeList<Run>(64, allocator);
			_status = new NativeList<byte>(64, allocator);
			_open = new NativeList<int>(16, allocator);
			_angles = new NativeList<double2>(16, allocator);
		}

		public void Dispose()
		{
			if (_nodes.IsCreated) _nodes.Dispose();
			if (_runs.IsCreated) _runs.Dispose();
			if (_status.IsCreated) _status.Dispose();
			if (_open.IsCreated) _open.Dispose();
			if (_angles.IsCreated) _angles.Dispose();
		}

		internal void Begin(double span, double2 posts, double2 corners, double edge, double lift)
		{
			_span = span;
			_edge = edge;
			_edgeInteriorSq = Interior(edge);
			_lift = lift;
			_corners = corners;
			_nodes.Clear();
			for (var k = 0; k < 2; k++) {
				var p = new double2(k * span, 0);
				_nodes.Add(new Node { Type = Kind.Notch, P = p, Sign = 1 });
				p.y = -posts[k];
				_nodes.Add(new Node { Type = Kind.Post, P = p, Radius = posts[k], InteriorSq = Interior(posts[k]), Sign = 1 });
			}
			if (edge > 0) {
				for (var k = 0; k < 2; k++) _nodes.Add(new Node {
					Type = Kind.Corner, Index = k, P = new double2(corners[k], lift - edge),
					Radius = edge, InteriorSq = _edgeInteriorSq, Sign = 1
				});
			}
			_first = _nodes.Length;
		}

		internal void Stop(double2 p, double radius)
		{
			_nodes.Add(new Node { Type = Kind.Solid, P = p, Radius = radius, InteriorSq = Interior(radius), Sign = -math.sign(p.y) });
			_first++;
		}

		internal void Ball(int index, double2 p, double radius, double z, double side)
		{
			if (radius > 1e-12) _nodes.Add(new Node {
				Type = Kind.Ball, Index = index, P = p, Radius = radius, InteriorSq = Interior(radius), Z = z, Sign = -side
			});
		}

		internal int First => _first;
		internal int End => _end;
		internal int Index(int i) => _nodes[i].Index;
		internal double3 Gradient(int i) => _nodes[i].Gradient;

		private static double2 Perp(double2 d) => new double2(-d.y, d.x);
		private static double Cross(double2 a, double2 b) => a.x * b.y - a.y * b.x;

		private double2 PlatePoint(double2 p) => new double2(math.clamp(p.x, _corners.x, _corners.y), _lift - _edge);

		private void Crossing(int ball, int host, double2 p, double2 normal)
		{
			var nodes = _nodes.GetUnsafePtr();
			for (var i = 0; i < _end; i++) {
				if (i == ball || i == host) continue;
				if (math.distancesq(nodes[i].P, p) < nodes[i].InteriorSq) return;
			}
			if (_edge > 0 && math.distancesq(p, PlatePoint(p)) < _edgeInteriorSq) return;
			var sign = host >= 0 && host < 4 ? nodes[ball].Sign : 1;
			_nodes.Add(new Node { Type = Kind.Crossing, Ball = ball, Host = host, P = p, Sign = sign, Normal = normal });
		}

		private void Intersections()
		{
			_end = _nodes.Length;
			var count = _end * (_end - _first);
			_angles.ResizeUninitialized(count);
			var angles = _angles.GetUnsafePtr();
			for (var s = 0; s < count; s++) angles[s] = new double2(10);
			for (var j = _first; j < _end; j++) {
				var b = _nodes[j];
				var ballBit = j - _first < 32 ? (1u << (j - _first)) : ~0u;
				if (_edge > 0 && math.abs(_lift - b.P.y) < b.Radius) {
					var y = _lift - b.P.y;
					var width = math.sqrt(b.Radius * b.Radius - y * y);
					for (var k = -1; k <= 1; k += 2) {
						var x = b.P.x + k * width;
						if (x >= _corners.x && x <= _corners.y)
							Crossing(j, -1, new double2(x, _lift), new double2(0, 1));
					}
				}
				var rowBase = (j - _first) * _end;
				for (var i = 0; i < _end; i++) {
					var a = _nodes[i];
					if (i == j || a.Radius == 0) continue;
					// Ball-ball pairs are symmetric; process once for i < j and mirror.
					if (i >= _first && i > j) continue;
					var d = b.P - a.P;
					var l2 = math.lengthsq(d);
					var sum = a.Radius + b.Radius;
					if (l2 >= sum * sum) continue;
					_nodes.GetElementAsRef(i).OverlapMask |= ballBit;
					if (i >= _first) {
						var iBit = i - _first < 32 ? (1u << (i - _first)) : ~0u;
						_nodes.GetElementAsRef(j).OverlapMask |= iBit;
					}
					var diff = a.Radius - b.Radius;
					if (l2 <= diff * diff) continue;
					var l = math.sqrt(l2);
					var invL = 1.0 / l;
					var x = (l2 + a.Radius * a.Radius - b.Radius * b.Radius) * (0.5 * invL);
					var y = math.sqrt(math.max(0, a.Radius * a.Radius - x * x));
					var perpD = Perp(d);
					var slotJI = rowBase + i;
					var slotIJ = (i - _first) * _end + j;
					var invAR = 1.0 / a.Radius;
					for (var k = -1; k <= 1; k += 2) {
						var offset = (d * x + k * y * perpD) * invL;
						var p = offset * a.Sign;
						angles[slotJI][k > 0 ? 1 : 0] = math.atan2(-p.x, p.y);
						if (i < _first) {
							Crossing(j, i, a.P + offset, offset * invAR);
						} else {
							var offsetB = (offset - d) * b.Sign;
							angles[slotIJ][k > 0 ? 1 : 0] = math.atan2(-offsetB.x, offsetB.y);
						}
					}
				}
			}
		}

		private static double Interior(double radius)
		{
			var r = math.max(0, radius - 1e-11);
			return r * r;
		}

		private bool Clear(double2 a, double2 b, int aIdx, int bIdx, Node* nodes)
		{
			var d = b - a;
			var lenSq = math.lengthsq(d);
			var invLenSq = 1.0 / math.max(1e-30, lenSq);
			var dx = b.x - a.x;
			for (var i = 0; i < _end; i++) {
				ref var n = ref nodes[i];
				if (n.Radius <= 0) continue;
				if (i != aIdx && i != bIdx) {
					var ap = n.P - a;
					var t = math.saturate(math.dot(ap, d) * invLenSq);
					if (math.lengthsq(ap - d * t) < n.InteriorSq) return false;
				}
				if (i < 4 || (a.x - n.P.x) * (b.x - n.P.x) >= 0) continue;
				var y = math.lerp(a.y, b.y, (n.P.x - a.x) / dx);
				if (n.Sign * (y - n.P.y) < -n.Radius) return false;
			}
			if (_edge <= 0) return true;
			if (math.distancesq(a, PlatePoint(a)) < _edgeInteriorSq || math.distancesq(b, PlatePoint(b)) < _edgeInteriorSq) return false;
			var h = _lift - _edge;
			if ((a.y - h) * (b.y - h) >= 0) return true;
			var x = math.lerp(a.x, b.x, (h - a.y) / (b.y - a.y));
			return x < _corners.x || x > _corners.y;
		}

		private bool Tangent(int aIdx, int bIdx, Node* nodes, double2 goal, ref Run run)
		{
			ref var a = ref nodes[aIdx];
			ref var b = ref nodes[bIdx];
			var d = b.P - a.P;
			var l2 = math.lengthsq(d);
			if (l2 < 1e-28) return false;
			var diff = b.Sign * b.Radius - a.Sign * a.Radius;
			var absDiff = math.abs(diff);
			var l = math.sqrt(l2);
			if (l < absDiff - 1e-12) return false;
			if ((a.Radius == 0 || b.Radius == 0) && math.abs(l - absDiff) < 1e-12) {
				var n = -d / diff;
				run.Dir = new double2(n.y, -n.x);
				var endPt = b.Radius == 0 ? b.P : a.P;
				run.Heuristic = math.distance(endPt, goal) * (1.0 - 1e-12);
				run.Length = 0;
				run.Angle = math.atan2(-n.x, n.y);
				return true;
			}
			var length = math.sqrt(math.max(0, l2 - diff * diff));
			var dir = (d * length + Perp(d) * diff) / l2;
			var perpDir = Perp(dir);
			var pA = a.P + perpDir * (a.Sign * a.Radius);
			var pB = b.P + perpDir * (b.Sign * b.Radius);
			if (!Clear(pA, pB, aIdx, bIdx, nodes)) return false;
			run.Dir = dir;
			run.Heuristic = math.distance(pB, goal) * (1.0 - 1e-12);
			run.Length = length;
			run.Angle = math.atan2(dir.y, dir.x);
			return true;
		}

		private static double Turn(double sign, double a, double b)
		{
			var angle = sign * (a - b);
			return angle < -1e-9 ? angle + 2 * math.PI_DBL : math.max(0, angle);
		}

		private bool Arc(int i, double start, double2 startDir, double end, double2 endDir, Node* nodes, double2* angles,
			out double length)
		{
			ref var c = ref nodes[i];
			var arc = Turn(c.Sign, start, end);
			length = arc * c.Radius;
			if (i < 4 && c.Radius == 0) return true;
			if (arc > math.PI_DBL) return false;
			if (i < 4 || arc == 0) return true;
			// Crossing nodes have zero radius and were already verified clear of all circles.
			if (i >= _end) return true;
			if (c.Type == Kind.Corner && (c.Index == 0 ? start - arc < -1e-9 : start > 1e-9 || start - arc < -math.PI_DBL - 1e-9)) return false;
			var mask = c.OverlapMask;
			if (mask == 0) return true;
			// Unit bisector of startDir and endDir equals Direction(start - 0.5 * c.Sign * arc) for arc in (0, PI].
			var sum = startDir + endDir;
			var sumSq = math.lengthsq(sum);
			var midDir = sumSq > 1e-12
				? sum / math.sqrt(sumSq)
				: new double2(c.Sign * startDir.y, -c.Sign * startDir.x);
			var mid = c.P + (c.Sign * c.Radius) * Perp(midDir);
			for (var j = _first; j < _end; j++) {
				if (j == i) continue;
				if (j - _first < 32 && (mask & (1u << (j - _first))) == 0) continue;
				ref var b = ref nodes[j];
				if (math.distancesq(mid, b.P) < b.InteriorSq) return false;
				var ang = angles[(j - _first) * _end + i];
				if (ang.x > math.PI_DBL) continue;
				for (var k = 0; k < 2; k++) {
					var t = Turn(c.Sign, start, ang[k]);
					if (t > 1e-9 && t < arc - 1e-9) return false;
				}
			}
			return true;
		}

		private void Relax(int slot, double cost, double priority, int parent, Run* runs, byte* status)
		{
			var st = status[slot];
			if (st == 3 || st == 4 && cost >= runs[slot].Cost) return;
			if (st != 4) _open.Add(slot);
			runs[slot].Cost = cost;
			runs[slot].Priority = priority;
			runs[slot].Parent = parent;
			status[slot] = 4;
		}

		// A* with Euclidean distance heuristic h(p) = |p - (span, 0)| * (1 - 1e-12).
		// Every transition follows an arc plus tangent run of length >= |pB - pA|
		// (up to Turn's 1e-9 rad wrap tolerance, ~1e-11 m), matching Dijkstra
		// while prioritizing forward progress toward the right post.
		internal bool Solve(out double extension)
		{
			Intersections();
			var n = _nodes.Length;
			var begin = n * n;
			var sink = begin + 2;
			_runs.ResizeUninitialized(sink + 1);
			_status.ResizeUninitialized(sink + 1);
			var runs = _runs.GetUnsafePtr();
			var status = _status.GetUnsafePtr();
			var nodes = _nodes.GetUnsafePtr();
			var angles = _angles.GetUnsafePtr();
			UnsafeUtility.MemClear(status, sink + 1);
			_open.Clear();
			var goal = new double2(_span, 0);
			var startDir = new double2(1, 0);
			runs[begin] = new Run { Dir = startDir, Parent = -1 };
			Relax(begin, 0, _span * (1.0 - 1e-12), -1, runs, status);
			if (nodes[1].Radius > 0) {
				runs[begin + 1] = new Run { Dir = startDir, Parent = -1 };
				Relax(begin + 1, 0, _span * (1.0 - 1e-12), -1, runs, status);
			}
			runs[sink] = new Run { Dir = startDir };
			var skipRightPost = nodes[3].Radius == 0;
			extension = LiftSlope = 0;
			while (_open.Length > 0) {
				var openPtr = _open.GetUnsafePtr();
				var best = 0;
				var bestPrio = runs[openPtr[0]].Priority;
				for (var k = 1; k < _open.Length; k++) {
					var prio = runs[openPtr[k]].Priority;
					if (prio < bestPrio) {
						bestPrio = prio;
						best = k;
					}
				}
				var slot = openPtr[best];
				_open.RemoveAtSwapBack(best);
				var arrival = runs[slot];
				status[slot] = 3;
				if (slot == sink) {
					extension = math.max(0, arrival.Cost - _span);
					for (var step = arrival.Parent; step < begin; step = runs[step].Parent) {
						var i = step % n;
						if (i >= 4) Accumulate(i, runs[step].Angle, runs[step].Dir, runs[slot].Angle, runs[slot].Dir, nodes);
						slot = step;
					}
					return true;
				}
				var current = slot >= begin ? slot - begin : slot % n;
				if (current == 2 || current == 3) {
					if (Arc(current, arrival.Angle, arrival.Dir, 0, startDir, nodes, angles, out var arc)) {
						var c = arrival.Cost + arc;
						Relax(sink, c, c, slot, runs, status);
					}
					continue;
				}
				var rowBase = current * n;
				for (var next = 2; next < n; next++) {
					if (next == current || (skipRightPost && next == 3)) continue;
					var edge = rowBase + next;
					var st = status[edge];
					if (st == 0) {
						st = Tangent(current, next, nodes, goal, ref runs[edge]) ? (byte)1 : (byte)2;
						status[edge] = st;
					}
					if (st == 2 || st == 3) continue;
					ref var run = ref runs[edge];
					if (Arc(current, arrival.Angle, arrival.Dir, run.Angle, run.Dir, nodes, angles, out var length)) {
						var cost = arrival.Cost + length + run.Length;
						Relax(edge, cost, cost + run.Heuristic, slot, runs, status);
					}
				}
			}
			return false;
		}

		// Envelope theorem at regular tangencies. At a crossing the vertex
		// is constrained to both surfaces. Resolve its length derivative
		// along the two constraint normals before assigning it to each owner.
		private void Accumulate(int i, double a, double2 aDir, double b, double2 bDir, Node* nodes)
		{
			ref var node = ref nodes[i];
			var g = aDir - bDir;
			if (node.Type == Kind.Corner) LiftSlope += g.y;
			if (node.Type == Kind.Ball) {
				node.Gradient += new double3(g, -node.Z * Turn(node.Sign, a, b) / node.Radius);
			} else if (node.Type == Kind.Crossing) {
				ref var ball = ref nodes[node.Ball];
				var n = (node.P - ball.P) / ball.Radius;
				var det = Cross(n, node.Normal);
				if (math.abs(det) < 1e-12) return;
				var scale = Cross(g, node.Normal) / det;
				ball.Gradient += scale * new double3(n, -ball.Z / ball.Radius);
				if (node.Host < 0 || nodes[node.Host].Type == Kind.Corner)
					LiftSlope += node.Normal.y * Cross(n, g) / det;
			}
		}
	}
}
