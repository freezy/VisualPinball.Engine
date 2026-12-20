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
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using VisualPinball.Unity.Collections;

namespace VisualPinball.Unity
{
	// CordFixed::StartPath and the span part of the group solve. The two
	// post tangencies bound one elastic span. All balls on that span share
	// its extension, tension and dissipation, but keep separate shear history.
	internal unsafe partial struct UnifiedNewton
	{
		private NativeList<RouteEntry> _routes;
		private NativeList<PathNode> _nodes;

		private struct RouteEntry
		{
			internal int Contact, Next;
			internal double Side, Initial, Slope, Limit, Curvature;
			internal UnifiedSling Plate;
			internal UnifiedBandSegment* Stops;
			internal double3 Move, Gradient, Pull;
			internal bool Loaded;

			internal UnifiedResponse Response(ref UnifiedBand band, double3 normal, double3 v, double3 w,
				double radius, double h, out double impulse) =>
				band.Response(normal, v, w, radius, h, Pull, Slope, Limit, Loaded, out impulse);
		}

		// Signed radius describes which side of a circle the cord follows.
		// A run is the common tangent from the previous circle to this one.
		private struct PathNode
		{
			internal int Index;
			internal double2 Centre, Direction;
			internal double Radius, Angle, Run, Height;
			internal bool Backed;
		}

		internal void RouteBands(ref NativeList<UnifiedBall> balls, ref NativeList<UnifiedContact> contacts,
			ref NativeList<UnifiedBand> previous, ref NativeList<UnifiedSling> slings, ref NativeList<UnifiedBandSegment> segments)
		{
			_routes.ResizeUninitialized(Bands.Length);
			_nodes.ResizeUninitialized(Bands.Length + 4);
			var entries = _routes.GetUnsafePtr();
			var bands = Bands.GetUnsafePtr();
			for (var i = 0; i < contacts.Length; i++) {
				ref var first = ref contacts.GetElementAsRef(i);
				if (first.BandIndex == 0 || first.Route != 0) continue;
				var root = first.BandIndex - 1;
				var tail = root;
				entries[root] = new RouteEntry { Contact = i, Side = 1, Next = -1 };
				for (var j = i + 1; j < contacts.Length; j++) {
					ref var c = ref contacts.GetElementAsRef(j);
					if (c.BandIndex == 0 || c.ColliderId != first.ColliderId || c.Kinematic != first.Kinematic || c.SlingIndex != first.SlingIndex) continue;
					c.Route = first.Route = i + 1;
					var slot = c.BandIndex - 1;
					entries[tail].Next = slot;
					entries[slot] = new RouteEntry { Contact = j, Next = -1, Side = math.dot(first.Normal, c.Normal) >= 0 ? 1 : -1 };
					tail = slot;
				}
				if (bands[root].StopCount > 0) {
					var size = Bands.Length + 4 + bands[root].StopCount;
					if (_nodes.Length < size) _nodes.ResizeUninitialized(size);
					entries[root].Stops = segments.GetUnsafeReadOnlyPtr() + bands[root].FirstStop;
					first.Route = i + 1;
				}
				if (first.SlingIndex > 0) {
					first.Route = i + 1;
					entries[root].Plate = slings[first.SlingIndex - 1];
				} else if (tail == root && first.Route == 0) {
					ref var ball = ref balls.GetElementAsRef(first.A);
					var r = ball.Radius;
					var mass = 1 / (ball.InvMass + r * r * ball.InvInertia);
					var old = bands[root].PreviousIndex - 1;
					if (old < 0) bands[root].Begin(first.Depth, in first.Law, r, mass, default);
					else bands[root].Begin(first.Depth, in first.Law, r, mass, in previous.GetElementAsRef(old));
					continue;
				}
				var length = Trace(root, contacts.GetUnsafePtr(), bands, entries, _nodes.GetUnsafePtr(), 0, entries[root].Plate.Angle, out _);
				entries[root].Initial = length;
				var tension = bands[root].Tension + bands[root].Stiffness * length;
				for (var j = root; j >= 0; j = entries[j].Next) {
					ref var c = ref contacts.GetElementAsRef(entries[j].Contact);
					ref var ball = ref balls.GetElementAsRef(c.A);
					var r = ball.Radius;
					var mass = 1 / (ball.InvMass + r * r * ball.InvInertia);
					var load = tension * math.length(entries[j].Gradient);
					var old = bands[j].PreviousIndex - 1;
					if (old < 0) bands[j].BeginGrip(load, in c.Law, r, mass, default);
					else bands[j].BeginGrip(load, in c.Law, r, mass, in previous.GetElementAsRef(old));
				}
			}
		}

		private static void Tangent(in PathNode a, ref PathNode b)
		{
			var d = b.Centre - a.Centre;
			var d2 = math.max(1e-24, math.lengthsq(d));
			var dr = b.Radius - a.Radius;
			var run = math.sqrt(math.max(0, d2 - dr * dr));
			// A closing pinch can remove the straight run entirely.
			var direction = (run * d + dr * new double2(-d.y, d.x)) / d2;
			b.Direction = run > 0 ? direction : math.normalizesafe(direction, new double2(1, 0));
			b.Angle = math.atan2(b.Direction.y, b.Direction.x);
			b.Run = run;
		}

		// Intersection of the slice and the flat plate face (bandpath::XC).
		// The outside runs end at the two crossings. Between the crossings
		// the cord still follows the ball, even during local compression.
		private static double FaceRun(double station, double post, double y, double lift, double slice,
			double w, double alpha, out double dy, out double dx, out double dr, out double dp)
		{
			var a = station - w;
			var b = lift + post;
			var run = math.sqrt(math.max(0, a * a + b * b - post * post));
			var beta = math.atan2(post, run) - math.atan2(b, a);
			if (alpha <= beta) {
				var l = UnifiedBand.Side(station, y, slice, post, out var slope, out _, out dx, out dr);
				dy = -slope;
				dp = 0;
				return l;
			}
			math.sincos(beta, out var sn, out dx);
			dy = (dx * (y - lift) - slice) / w;
			dr = alpha + (y - lift - slice * dx) / w;
			dp = -sn - dy;
			return run + post * beta + slice * alpha;
		}

		private static double FacePath(ref RouteEntry e, in UnifiedBand band, double x, double y, double z,
			double lift, double lever, double r, double w, double fraction, out double plateGradient)
		{
			var alpha = math.atan2(w, y - lift);
			double length, dy, dx, dr, dp;
			if (lift > 0) {
				length = e.Plate.Extension(lift, out dp) + 2 * (r * alpha - w);
				dy = -2 * w / (r + y - lift);
				dp -= dy;
				dx = 0;
				dr = 2 * alpha + dy;
			} else {
				var l = FaceRun(x, band.Posts.x, y, lift, r, w, alpha, out var ly, out var lx, out var lr, out var lp);
				var b = FaceRun(band.Span - x, band.Posts.y, y, lift, r, w, alpha, out var by, out var bx, out var br, out var bp);
				length = l + b - band.Span;
				dy = ly + by;
				dx = lx - bx;
				dr = lr + br;
				dp = lp + bp;
			}
			plateGradient = dp * lever;
			if (fraction == 1) e.Loaded = true;
			else {
				e.Gradient = new double3(dy, dx, -z * dr / r);
				e.Curvature = 2 * r / (w * (r + y - lift));
			}
			return math.max(0, length);
		}

		// Funnel through mixed obstacles. Every new circle narrows the
		// range of possible headings. When that range closes, the opposite
		// limiting tangent is mandatory. Restart there with a new range.
		private static int ConstrainedPath(PathNode* nodes, int count)
		{
			var last = 0;
			var start = 1;
			while (start <= count) {
				var upper = double.PositiveInfinity;
				var lower = double.NegativeInfinity;
				var top = -1;
				var bottom = -1;
				var next = count;
				for (var i = start; i <= count; i++) {
					ref var b = ref nodes[i];
					Tangent(in nodes[last], ref b);
					if (i == count || b.Radius > 0) {
						if (b.Angle > upper) {
							next = top;
							break;
						}
						if (b.Angle > lower) {
							lower = b.Angle;
							bottom = i;
						}
					}
					if (i == count || b.Radius < 0) {
						if (b.Angle < lower) {
							next = bottom;
							break;
						}
						if (b.Angle < upper) {
							upper = b.Angle;
							top = i;
						}
					}
				}
				nodes[++last] = nodes[next];
				start = next + 1;
			}
			return last;
		}

		private static double Trace(int root, UnifiedContact* contacts, UnifiedBand* bands, RouteEntry* entries,
			PathNode* nodes, double fraction, double angle, out double plateGradient)
		{
			plateGradient = 0;
			ref var plate = ref entries[root].Plate;
			var moving = plate.Span > 0;
			var lever = 0.0;
			var lift = moving ? plate.Lift(angle, out lever) : 0;
			var count = 1;
			var constrained = bands[root].StopCount > 0 || lift > 0;
			if (lift > 0) {
				nodes[count++] = new PathNode { Index = -2, Centre = new double2(plate.Corners.x, lift - plate.Edge), Radius = plate.Edge };
				nodes[count++] = new PathNode { Index = -2, Centre = new double2(plate.Corners.y, lift - plate.Edge), Radius = plate.Edge };
			}
			double2 posts = default;
			for (var i = root; i >= 0; i = entries[i].Next) {
				ref var e = ref entries[i];
				ref var band = ref bands[i];
				constrained |= e.Side < 0;
				if (fraction < 1) {
					e.Gradient = default;
					e.Curvature = 0;
				} else e.Loaded = false;
				if (math.any(band.Posts > 0)) posts = e.Side * band.Posts;
				var move = e.Move * fraction;
				var z = band.Height + move.z;
				var slice = band.Slice(z);
				if (slice <= 1e-12) continue;
				var y = band.StartSlice - contacts[e.Contact].Depth + move.x;
				var x = math.clamp(band.Station + move.y, 0, band.Span);
				var backed = false;
				if (moving) {
					var ds = x - math.clamp(x, plate.Corners.x, plate.Corners.y);
					if (ds == 0 && entries[root].Next < 0 && band.StopCount == 0) {
						var q = y - lift;
						if (q >= slice && lift >= 0) continue;
						if (q > 0 && q < slice) {
							var w = math.sqrt((slice - q) * (slice + q));
							if (w > 1e-10 && x - w >= plate.Corners.x && x + w <= plate.Corners.y)
								return FacePath(ref e, in band, x, y, z, lift, lever, slice, w, fraction, out plateGradient);
						}
					}
					var r = slice + plate.Edge;
					if (ds * ds < r * r) {
						var stop = lift - plate.Edge + math.sqrt(r * r - ds * ds);
						if (y < stop) {
							// The separate tube contact carries local compression.
							// Keep the span on the plate while the ball is backed.
							if (lift > 0 && ds == 0) continue;
							y = stop;
							backed = true;
						}
					}
				}
				var slot = count++;
				while (slot > 1 && nodes[slot - 1].Centre.x > x) {
					nodes[slot] = nodes[slot - 1];
					slot--;
				}
				nodes[slot] = new PathNode { Index = i, Backed = backed, Centre = new double2(x, e.Side * y), Radius = -e.Side * slice, Height = z };
			}
			var span = bands[root].Span;
			if (count == 1) return 0;
			for (var i = 0; i < bands[root].StopCount; i++) {
				var stop = entries[root].Stops[i];
				var p = (double2)stop.Start * UnifiedContactLaw.Length;
				var slot = count++;
				while (slot > 1 && nodes[slot - 1].Centre.x > p.x) {
					nodes[slot] = nodes[slot - 1];
					slot--;
				}
				nodes[slot] = new PathNode {
					Index = -3, Centre = p, Radius = -math.sign(p.y) * stop.Length * UnifiedContactLaw.Length
				};
			}
			if (lift > 0) posts = default;
			nodes[0] = new PathNode { Index = -1, Centre = new double2(0, -posts.x), Radius = posts.x };
			nodes[count] = new PathNode { Index = -1, Centre = new double2(span, -posts.y), Radius = posts.y };

			// The ordered tangent chain is taut iff every turn wraps its
			// circle on the requested side. Pop shadowed balls as the next
			// tangent clears them. With no other obstacles this is linear.
			var last = 0;
			if (constrained) last = ConstrainedPath(nodes, count);
			else {
				for (var i = 1; i <= count; i++) {
					var node = nodes[i];
					while (true) {
						Tangent(in nodes[last], ref node);
						if (last == 0 || (nodes[last].Angle - node.Angle) * nodes[last].Radius > 0) break;
						last--;
					}
					nodes[++last] = node;
				}
			}
			if (last == 1) return 0;
			var length = 0.0;
			for (var j = 1; j <= last; j++) {
				ref var a = ref nodes[j - 1];
				ref var b = ref nodes[j];
				length += b.Run + (b.Radius - a.Radius) * b.Angle;
				if (j == 1 || a.Index == -3) continue;
				if (a.Index == -2 || a.Backed) {
					plateGradient += lever * (a.Direction.y - b.Direction.y);
					continue;
				}
				ref var e = ref entries[a.Index];
				if (fraction == 1) {
					e.Loaded = true;
					continue;
				}
				var g = a.Direction - b.Direction;
				e.Gradient = new double3(e.Side * g.y, g.x, (b.Angle - a.Angle) * a.Height / a.Radius);
				e.Curvature = (a.Run > 1e-9 ? a.Direction.x * a.Direction.x / a.Run : 0)
					+ (b.Run > 1e-9 ? b.Direction.x * b.Direction.x / b.Run : 0);
			}
			return math.max(0, length - span);
		}

		private static void EvaluateRoute(ref SystemRows rows, UnifiedBall* balls, UnifiedContact* contacts, int first,
			UnifiedBand* bands, RouteEntry* entries, PathNode* nodes, UnifiedDrive* drives, double h)
		{
			var root = contacts[first].BandIndex - 1;
			var norm = 0.0;
			for (var j = root; j >= 0; j = entries[j].Next) {
				ref var c = ref contacts[entries[j].Contact];
				var d = h * rows.MidVelocity(in balls[c.A]);
				entries[j].Move = new double3(math.dot(d, c.Normal), math.dot(d, bands[j].Tangent), math.dot(d, bands[j].Up));
				norm += math.lengthsq(entries[j].Move);
			}
			var start = entries[root].Initial;
			var index = contacts[first].Drive;
			var angle = entries[root].Plate.Angle;
			var dq = index < 0 ? 0 : drives[index].PlateTrial.Angle - angle;
			var metric = UnifiedSling.Arm * UnifiedSling.Arm;
			norm += metric * dq * dq;
			var mid = Trace(root, contacts, bands, entries, nodes, 0.5, angle + 0.5 * dq, out var gp);
			var end = Trace(root, contacts, bands, entries, nodes, 1, angle + dq, out _);
			var work = gp * dq;
			for (var j = root; j >= 0; j = entries[j].Next) work += math.dot(entries[j].Gradient, entries[j].Move);
			var k = bands[root].Stiffness;
			var tension = bands[root].Tension + k * mid;
			var chord = bands[root].Tension + 0.5 * k * (start + end);
			var damping = k * 0.05 / (2 * math.PI * 20 * h);
			var dl = end - start;
			var viscous = damping * dl;
			// Correct the midpoint force along the whole group's move, so
			// the sum of contact work equals the span's energy change.
			var correction = norm > 1e-24 ? ((chord + viscous) * dl - (tension + viscous) * work) / norm : 0;
			if (index >= 0) rows.Step[drives[index].Offset] -= h * ((tension + viscous) * gp + correction * metric * dq);
			for (var j = root; j >= 0; j = entries[j].Next) {
				ref var e = ref entries[j];
				ref var band = ref bands[j];
				var d = e.Move;
				var slice = band.Slice(band.Height + 0.5 * d.z);
				var dent = band.Slice(band.Height + d.z) - band.StartSlice - d.x;
				var grad = new double3(-1, 0, slice > 0 ? -(band.Height + 0.5 * d.z) / slice : 0);
				var dd = math.lengthsq(d);
				if (dd > 1e-24) grad += d * ((dent - math.dot(grad, d)) / dd);
				var normal = tension * math.max(0, -e.Gradient.x);
				var loss = 1.5 * 0.09 / h;
				var drag = math.max(-1, loss * dent);
				e.Pull = -(tension + viscous) * e.Gradient - correction * d - normal * drag * grad;
				e.Limit = 0.8 * tension * math.length(e.Gradient);
				e.Slope = 0.5 * tension * e.Curvature * (1 + drag) + (0.5 * k + damping) * e.Gradient.x * e.Gradient.x
					+ (drag > -1 ? normal * loss : 0);
			}
		}
	}
}
