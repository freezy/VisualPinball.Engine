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
using Unity.Mathematics;
using VisualPinball.Unity.Collections;

namespace VisualPinball.Unity
{
	// bandpd::Path. A state is an arriving tangent, not just a circle.
	// The arrival determines which exit angles can follow without crossing
	// an obstacle. Only spans with competing constraints enter the search.
	internal struct UnifiedCordGraph : IDisposable
	{
		private enum Kind : byte { Notch, Post, Solid, Corner, Ball, Crossing }
		private struct Node
		{
			internal Kind Type;
			internal int Ball, Host, Index;
			internal double2 P, Normal;
			internal double Radius, Sign, Z;
			internal double3 Gradient;
		}

		private struct Run
		{
			internal double Angle, Length, Cost;
			internal int Parent;
			internal byte Status;
		}

		private NativeList<Node> _nodes;
		private NativeList<Run> _runs;
		private NativeList<int> _open;
		private double2 _corners;
		private double _lift, _edge, _span;
		private int _first, _end;
		internal double LiftSlope;

		internal UnifiedCordGraph(Allocator allocator)
		{
			this = default;
			_nodes = new NativeList<Node>(16, allocator);
			_runs = new NativeList<Run>(64, allocator);
			_open = new NativeList<int>(16, allocator);
		}

		public void Dispose()
		{
			if (_nodes.IsCreated) _nodes.Dispose();
			if (_runs.IsCreated) _runs.Dispose();
			if (_open.IsCreated) _open.Dispose();
		}

		internal void Begin(double span, double2 posts, double2 corners, double edge, double lift)
		{
			_span = span;
			_edge = edge;
			_lift = lift;
			_corners = corners;
			_nodes.Clear();
			for (var k = 0; k < 2; k++) {
				var p = new double2(k * span, 0);
				_nodes.Add(new Node { Type = Kind.Notch, P = p, Sign = 1 });
				p.y = -posts[k];
				_nodes.Add(new Node { Type = Kind.Post, P = p, Radius = posts[k], Sign = 1 });
			}
			if (edge > 0) {
				for (var k = 0; k < 2; k++) _nodes.Add(new Node {
					Type = Kind.Corner, Index = k, P = new double2(corners[k], lift - edge), Radius = edge, Sign = 1
				});
			}
			_first = _nodes.Length;
		}

		internal void Stop(double2 p, double radius)
		{
			_nodes.Add(new Node { Type = Kind.Solid, P = p, Radius = radius, Sign = 1 });
			_first++;
		}

		internal void Ball(int index, double2 p, double radius, double z, double side)
		{
			if (radius > 1e-12) _nodes.Add(new Node { Type = Kind.Ball, Index = index, P = p, Radius = radius, Z = z, Sign = -side });
		}

		internal int First => _first;
		internal int End => _end;
		internal int Index(int i) => _nodes[i].Index;
		internal double3 Gradient(int i) => _nodes[i].Gradient;

		private static double2 Perp(double2 d) => new double2(-d.y, d.x);
		private static double Cross(double2 a, double2 b) => a.x * b.y - a.y * b.x;
		private static double2 Direction(double a)
		{
			math.sincos(a, out var s, out var c);
			return new double2(c, s);
		}

		private double2 PlatePoint(double2 p) => new double2(math.clamp(p.x, _corners.x, _corners.y), _lift - _edge);

		private void Crossing(int ball, int host, double2 p, double2 normal)
		{
			for (var i = 0; i < _end; i++) {
				if (i == ball || i == host) continue;
				var n = _nodes[i];
				if (math.distance(n.P, p) < n.Radius - 1e-11) return;
			}
			if (_edge > 0 && math.distance(p, PlatePoint(p)) < _edge - 1e-11) return;
			var sign = host >= 0 && host < 4 ? _nodes[ball].Sign : 1;
			_nodes.Add(new Node { Type = Kind.Crossing, Ball = ball, Host = host, P = p, Sign = sign, Normal = normal });
		}

		private void Intersections()
		{
			_end = _nodes.Length;
			for (var j = _first; j < _end; j++) {
				var b = _nodes[j];
				if (_edge > 0 && math.abs(_lift - b.P.y) < b.Radius) {
					var y = _lift - b.P.y;
					var width = math.sqrt(b.Radius * b.Radius - y * y);
					for (var k = -1; k <= 1; k += 2) {
						var x = b.P.x + k * width;
						if (x >= _corners.x && x <= _corners.y)
							Crossing(j, -1, new double2(x, _lift), new double2(0, 1));
					}
				}
				for (var i = 1; i < _first; i++) {
					var a = _nodes[i];
					if (a.Radius == 0) continue;
					var d = b.P - a.P;
					var l = math.length(d);
					if (l >= a.Radius + b.Radius || l <= math.abs(a.Radius - b.Radius)) continue;
					var x = (l * l + a.Radius * a.Radius - b.Radius * b.Radius) / (2 * l);
					var y = math.sqrt(math.max(0, a.Radius * a.Radius - x * x));
					for (var k = -1; k <= 1; k += 2) {
						var offset = (d * x + k * y * Perp(d)) / l;
						Crossing(j, i, a.P + offset, offset / a.Radius);
					}
				}
			}
		}

		private static double Distance(double2 p, double2 a, double2 b)
		{
			var d = b - a;
			return math.length(p - a - d * math.saturate(math.dot(p - a, d) / math.max(1e-30, math.lengthsq(d))));
		}

		private bool Clear(double2 a, double2 b)
		{
			for (var i = 0; i < _end; i++) {
				var n = _nodes[i];
				if (n.Radius <= 0) continue;
				if (Distance(n.P, a, b) < n.Radius - 1e-11) return false;
				if (i < 4 || (a.x - n.P.x) * (b.x - n.P.x) >= 0) continue;
				var y = math.lerp(a.y, b.y, (n.P.x - a.x) / (b.x - a.x));
				if (n.Sign * (y - n.P.y) < -n.Radius) return false;
			}
			if (_edge <= 0) return true;
			if (math.distance(a, PlatePoint(a)) < _edge - 1e-11 || math.distance(b, PlatePoint(b)) < _edge - 1e-11) return false;
			var h = _lift - _edge;
			if ((a.y - h) * (b.y - h) >= 0) return true;
			var x = math.lerp(a.x, b.x, (h - a.y) / (b.y - a.y));
			return x < _corners.x || x > _corners.y;
		}

		private bool Tangent(in Node a, in Node b, ref Run run)
		{
			var d = b.P - a.P;
			var l = math.length(d);
			var diff = b.Sign * b.Radius - a.Sign * a.Radius;
			if (l < 1e-14 || l < math.abs(diff) - 1e-12) return false;
			if ((a.Radius == 0 || b.Radius == 0) && math.abs(l - math.abs(diff)) < 1e-12) {
				var n = -d / diff;
				run.Angle = math.atan2(-n.x, n.y);
				return true;
			}
			var length = math.sqrt(math.max(0, l * l - diff * diff));
			var dir = (d * length + Perp(d) * diff) / (l * l);
			run.Angle = math.atan2(dir.y, dir.x);
			run.Length = length;
			return Clear(a.P + Perp(dir) * (a.Sign * a.Radius), b.P + Perp(dir) * (b.Sign * b.Radius));
		}

		private static double Turn(double sign, double a, double b)
		{
			var angle = sign * (a - b);
			return angle < -1e-9 ? angle + 2 * math.PI_DBL : math.max(0, angle);
		}

		private bool Arc(int i, double start, double end, out double length)
		{
			var c = _nodes[i];
			var arc = Turn(c.Sign, start, end);
			length = arc * c.Radius;
			if (i < 4 && c.Radius == 0) return true;
			if (arc > math.PI_DBL) return false;
			if (i < 4 || arc == 0) return true;
			if (c.Type == Kind.Corner && (c.Index == 0 ? start - arc < -1e-9 : start > 1e-9 || start - arc < -math.PI_DBL - 1e-9)) return false;
			var mid = c.P + (c.Sign * c.Radius) * Perp(Direction(start - 0.5 * c.Sign * arc));
			for (var j = _first; j < _end; j++) {
				if (j == i) continue;
				var b = _nodes[j];
				if (math.distance(mid, b.P) < b.Radius - 1e-11) return false;
				var d = b.P - c.P;
				var l = math.length(d);
				if (l >= c.Radius + b.Radius || l <= math.abs(c.Radius - b.Radius)) continue;
				var x = (l * l + c.Radius * c.Radius - b.Radius * b.Radius) / (2 * l);
				var y = math.sqrt(math.max(0, c.Radius * c.Radius - x * x));
				for (var k = -1; k <= 1; k += 2) {
					var p = (x * d + k * y * Perp(d)) * c.Sign;
					var t = Turn(c.Sign, start, math.atan2(-p.x, p.y));
					if (t > 1e-9 && t < arc - 1e-9) return false;
				}
			}
			return true;
		}

		private void Relax(int slot, double cost, int parent)
		{
			ref var run = ref _runs.GetElementAsRef(slot);
			if (run.Status == 3 || run.Status == 4 && cost >= run.Cost) return;
			if (run.Status != 4) _open.Add(slot);
			run.Cost = cost;
			run.Parent = parent;
			run.Status = 4;
		}

		// A small open set is typical even for 3+ pinches. Cache each
		// visibility test, including failed tangents, for the whole search.
		internal bool Solve(out double extension)
		{
			Intersections();
			var n = _nodes.Length;
			var begin = n * n;
			var sink = begin + 2;
			_runs.Clear();
			_runs.Resize(sink + 1, NativeArrayOptions.ClearMemory);
			_open.Clear();
			Relax(begin, 0, -1);
			Relax(begin + 1, 0, -1);
			extension = LiftSlope = 0;
			while (_open.Length > 0) {
				var best = 0;
				for (var k = 1; k < _open.Length; k++) {
					if (_runs[_open[k]].Cost < _runs[_open[best]].Cost) best = k;
				}
				var slot = _open[best];
				_open.RemoveAtSwapBack(best);
				var arrival = _runs[slot];
				_runs.GetElementAsRef(slot).Status = 3;
				if (slot == sink) {
					extension = math.max(0, arrival.Cost - _span);
					for (var step = arrival.Parent; step < begin; step = _runs[step].Parent) {
						var i = step % n;
						if (i >= 4) Accumulate(i, _runs[step].Angle, _runs[slot].Angle);
						slot = step;
					}
					return true;
				}
				var current = slot >= begin ? slot - begin : slot % n;
				if (current == 2 || current == 3) {
					if (Arc(current, arrival.Angle, 0, out var arc)) Relax(sink, arrival.Cost + arc, slot);
					continue;
				}
				for (var next = 2; next < n; next++) {
					if (next == current) continue;
					var edge = current * n + next;
					ref var run = ref _runs.GetElementAsRef(edge);
					if (run.Status == 0) {
						var a = _nodes[current];
						var b = _nodes[next];
						run.Status = Tangent(in a, in b, ref run) ? (byte)1 : (byte)2;
					}
					if (run.Status == 2 || run.Status == 3) continue;
					if (Arc(current, arrival.Angle, run.Angle, out var length))
						Relax(edge, arrival.Cost + length + run.Length, slot);
				}
			}
			return false;
		}

		// Envelope theorem at regular tangencies. At a crossing the vertex
		// is constrained to both surfaces. Resolve its length derivative
		// along the two constraint normals before assigning it to each owner.
		private void Accumulate(int i, double a, double b)
		{
			var node = _nodes[i];
			var g = Direction(a) - Direction(b);
			if (node.Type == Kind.Corner) LiftSlope += g.y;
			if (node.Type == Kind.Ball) {
				_nodes.GetElementAsRef(i).Gradient += new double3(g, -node.Z * Turn(node.Sign, a, b) / node.Radius);
			} else if (node.Type == Kind.Crossing) {
				ref var ball = ref _nodes.GetElementAsRef(node.Ball);
				var n = (node.P - ball.P) / ball.Radius;
				var det = Cross(n, node.Normal);
				if (math.abs(det) < 1e-12) return;
				var scale = Cross(g, node.Normal) / det;
				ball.Gradient += scale * new double3(n, -ball.Z / ball.Radius);
				if (node.Host < 0 || _nodes[node.Host].Type == Kind.Corner)
					LiftSlope += node.Normal.y * Cross(n, g) / det;
			}
		}
	}
}
