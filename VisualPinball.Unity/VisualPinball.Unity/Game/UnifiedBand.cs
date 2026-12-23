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
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using VisualPinball.Unity.Collections;
using static VisualPinball.Unity.UnifiedContactLaw;

namespace VisualPinball.Unity
{
	internal struct UnifiedBandSegment
	{
		internal float2 Start, Direction;
		internal float Length, Station;
	}

	// Static guide geometry. The line is only a broad-phase proxy: its
	// diagonal encloses the entire element, including the cord thickness.
	// In the narrow phase we probe the actual centreline, never the diagonal.
	internal struct UnifiedBandGeometry
	{
		private float3 _origin, _x, _y;
		private float _radius;
		private float2 _posts;
		private float3 _outward;
		private RubberPathElement _element;
		private int _first, _pieces;
		private int _firstStop, _stops;
		private float _distance;
		private double _spanMeters;
		private float3 _up;
		private double _tension, _ea, _halfSqrtEAOverT;
		internal int ElementIndex, Sling;

		// ContactSurfaceHost::CordRing. Prefer the standard ring nearest
		// 47.5 N. Outside the 35..60 N interval choose the closest endpoint.
		internal static double Tension(double loop, double radius, double ea)
		{
			var closest = double.MaxValue;
			var result = 0.0;
			for (var quarter = 3; quarter <= 80; quarter++) {
				var rest = math.PI * (quarter * 0.00635 + 2 * radius);
				var t = ea * (loop / rest - 1);
				var distance = math.abs(t - 47.5);
				if (distance >= closest) continue;
				closest = distance;
				result = t;
			}
			return result > 0 ? result : 0.001 * ea;
		}

		internal static bool SupportsFrame(in float4x4 frame)
		{
			var x = frame.c0.xyz;
			var y = frame.c1.xyz;
			var z = frame.c2.xyz;
			const float tolerance = 1e-4f;
			return math.abs(math.lengthsq(x) - 1) < tolerance && math.abs(math.lengthsq(y) - 1) < tolerance
				&& math.abs(math.lengthsq(z) - 1) < tolerance && math.abs(math.dot(x, y)) < tolerance
				&& math.abs(math.dot(x, z)) < tolerance && math.abs(math.dot(y, z)) < tolerance;
		}

		internal static void Bake(ref ColliderReference colliders, IReadOnlyList<RubberPathElement> path,
			float radius, float4x4 matrix, ColliderInfo info)
		{
			var loop = 0.0;
			for (var i = 0; i < path.Count; i++) loop += path[i].Length * Length;
			var r = radius * Length;
			var ea = 2e6 * math.PI * r * r;
			var geometry = new UnifiedBandGeometry {
				_origin = matrix.c3.xyz,
				_x = math.normalize(matrix.c0.xyz), _y = math.normalize(matrix.c1.xyz), _radius = radius,
				_ea = ea, _tension = Tension(loop, r, ea)
			};
			geometry._halfSqrtEAOverT = 0.5 * math.sqrt(ea / geometry._tension);
			geometry._up = math.normalizesafe(math.cross(geometry._x, geometry._y));
			for (var i = 0; i < path.Count; i++) {
				var e = path[i];
				if (e.Length <= 0) continue;
				geometry._element = e;
				geometry.ElementIndex = i;
				var arc = e.Type == RubberPathElementType.SupportedArc;
				geometry._pieces = arc ? 0 : RubberPathMath.FreeSpanSubdivisionCount(e, 0.02f);
				geometry._posts = default;
				if (!arc) {
					geometry._first = colliders.BandSegments.Length;
					geometry._distance = 0;
					var start = e.Start;
					for (var j = 1; j <= geometry._pieces; j++) {
						var end = j == geometry._pieces ? e.End : RubberPathMath.PointAt(e, j / (float)geometry._pieces);
						var axis = end - start;
						var length = math.length(axis);
						if (length > 1e-6f) {
							colliders.BandSegments.Add(new UnifiedBandSegment {
								Start = start, Direction = axis / length, Length = length, Station = geometry._distance
							});
							geometry._distance += length;
						}
						start = end;
					}
					geometry._pieces = colliders.BandSegments.Length - geometry._first;
					if (geometry._pieces == 0) continue;
					geometry._spanMeters = geometry._distance * Length;
					var before = path[(i + path.Count - 1) % path.Count];
					var after = path[(i + 1) % path.Count];
					if (before.Type == RubberPathElementType.SupportedArc) geometry._posts.x = before.Radius;
					if (after.Type == RubberPathElementType.SupportedArc) geometry._posts.y = after.Radius;
					var outward = geometry._posts.x > 0 ? e.Start - before.Center : e.End - after.Center;
					geometry._outward = geometry._x * outward.x + geometry._y * outward.y;
					geometry._stops = 0;
					for (var k = 0; k < path.Count; k++) {
						if (k == (i + 1) % path.Count || k == (i + path.Count - 1) % path.Count) continue;
						var post = path[k];
						if (post.Type != RubberPathElementType.SupportedArc || post.Radius <= 0) continue;
						if (math.distancesq(post.Center, before.Center) < 1e-6f || math.distancesq(post.Center, after.Center) < 1e-6f) continue;
						geometry.AddStop(ref colliders.BandSegments, post.Center, post.Radius);
					}
				}
				var low = arc ? e.Center - e.Radius : math.min(math.min(e.Start, e.End), math.min(e.Control1, e.Control2));
				var high = arc ? e.Center + e.Radius : math.max(math.max(e.Start, e.End), math.max(e.Control1, e.Control2));
				var center = geometry.World((low + high) * 0.5f);
				var half = (high - low) * 0.5f;
				var extent = math.abs(geometry._x) * half.x + math.abs(geometry._y) * half.y + radius;
				var id = colliders.Lookups.Length;
				colliders.Add(new Line3DCollider(center - extent, center + extent, info), float4x4.identity);
				colliders.Bands.Add(id, geometry);
			}
		}

		private float3 World(float2 p) => _origin + _x * p.x + _y * p.y;

		// Non-end posts can intercept a displaced cord. Store their local
		// circles after the contiguous run of curve pieces at bake time.
		internal void AddStop(ref NativeList<UnifiedBandSegment> segments, float2 centre, float radius)
		{
			var axis = math.normalizesafe(_element.End - _element.Start);
			var normal = new float2(-axis.y, axis.x);
			if (math.dot(_x * normal.x + _y * normal.y, _outward) < 0) normal = -normal;
			var p = centre - _element.Start;
			var x = math.dot(axis, p);
			var y = math.dot(normal, p);
			if (x <= 0 || x >= _distance || math.abs(y) < radius - 1e-4f) return;
			if (_stops == 0) _firstStop = segments.Length;
			for (var j = 0; j < _stops; j++) {
				if (math.distancesq(segments[_firstStop + j].Start, new float2(x, y)) < 1e-6f) return;
			}
			segments.Add(new UnifiedBandSegment { Start = new float2(x, y), Length = radius });
			_stops++;
		}

		internal bool MakePlate(ref NativeList<UnifiedBandSegment> segments, float coordinate, out UnifiedSling plate, out float3 point)
		{
			var p = RubberPathMath.PointAt(_element, math.saturate(coordinate));
			point = World(p);
			plate = default;
			if (_pieces == 0 || _distance * Length < 0.020 || Sling > 0) return false;
			var best = float.MaxValue;
			var station = 0f;
			for (var i = 0; i < _pieces; i++) {
				var s = segments[_first + i];
				var t = math.clamp(math.dot(p - s.Start, s.Direction), 0, s.Length);
				var d = math.distancesq(p, s.Start + t * s.Direction);
				if (d >= best) continue;
				best = d;
				station = s.Station + t;
			}
			plate.Configure(_distance * Length, station * Length, _radius * Length, (double2)_posts * Length, _tension);
			return true;
		}

		internal unsafe bool Sample(ref NativeList<UnifiedBandSegment> segments, in BallState ball, float3 previous, ref UnifiedGeometry sample, out UnifiedBand band)
		{
			band = default;
			var d = ball.Position - _origin;
			var p = new float2(math.dot(d, _x), math.dot(d, _y));
			var e = _element;
			float2 point;
			if (_pieces == 0) {
				var offset = p - e.Center;
				var angle = (math.atan2(offset.y, offset.x) - e.StartAngleRad) * math.sign(e.SweepAngleRad);
				angle -= 2 * math.PI * math.floor(angle / (2 * math.PI));
				if (angle > math.abs(e.SweepAngleRad) + 1e-5f && angle < 2 * math.PI - 1e-5f) return false;
				point = e.Center + math.normalizesafe(offset, new float2(1, 0)) * e.Radius;
			} else {
				var closest = float.MaxValue;
				point = e.Start;
				var distance = _distance;
				var station = 0f;
				var tangent = float2.zero;
				var segPtr = segments.GetUnsafeReadOnlyPtr() + _first;
				for (var i = 0; i < _pieces; i++) {
					ref readonly var piece = ref segPtr[i];
					var t = math.dot(p - piece.Start, piece.Direction);
					var foot = piece.Start + piece.Direction * math.clamp(t, 0, piece.Length);
					var sq = math.distancesq(p, foot);
					if (sq >= closest) continue;
					closest = sq;
					point = foot;
					station = piece.Station + t;
					tangent = piece.Direction;
				}
				if (distance == 0 || station < 0 || station >= distance) return false;
				if (_spanMeters >= 0.020) {
					band = new UnifiedBand {
						Span = _spanMeters, Station = station * Length, Radius = (ball.Radius + _radius) * Length,
						Tension = _tension, EA = _ea, HalfSqrtEAOverT = _halfSqrtEAOverT,
						Tangent = _x * tangent.x + _y * tangent.y
					};
				}
			}
			var delta = ball.Position - World(point);
			if (band.Span > 0) {
				// CordFixed::DentFill uses the slice of the ball in the guide
				// plane. Preserve the incoming side even past the rest line.
				var up = _up;
				var height = math.dot(delta, up);
				var side = math.normalizesafe(math.cross(up, (float3)band.Tangent));
				var incoming = math.lengthsq(previous) > 0 ? previous : delta;
				if (math.dot(side, incoming) < 0) side = -side;
				if (math.abs(height) < ball.Radius + _radius && math.lengthsq(side) > 0) {
					band.Up = up;
					band.Height = height * Length;
					band.StartSlice = band.Slice(band.Height);
					if (math.dot(side, _outward) > 0) {
						band.Posts = (double2)_posts * Length;
						band.Sling = Sling;
						band.FirstStop = _firstStop;
						band.StopCount = _stops;
					}
					sample.Normal = side;
					sample.Gap = math.dot(delta, side) - (float)(band.StartSlice * (1.0 / Length));
					sample.EffectiveRadius = ball.Radius * _radius / (ball.Radius + _radius);
					return true;
				}
				// Outside the slice, retain the radial gap for approaching
				// balls so an overhead crossing can still shorten the step.
				band = default;
			}
			var size = math.length(delta);
			if (size < 1e-6f) return false;
			sample.Normal = delta / size;
			sample.Gap = size - ball.Radius - _radius;
			sample.EffectiveRadius = ball.Radius * _radius / (ball.Radius + _radius);
			return true;
		}
	}

	// CordFixed::Span and SideLen, one ball between two guide tangencies.
	// The taut path consists of the straight runs plus the wrap on the ball.
	internal struct UnifiedBand
	{
		internal const double DampingCoeff = 0.05 / (2 * math.PI * 20);
		internal const double LossCoeff = 1.5 * 0.09;
		internal double Span, Station, Radius, Tension, EA, HalfSqrtEAOverT;
		internal int PreviousIndex, Sling;
		internal int FirstStop, StopCount;
		internal double3 Tangent, Up;
		internal double Height, StartSlice;
		internal double Slice(double z) => math.sqrt(math.max(0, Radius * Radius - z * z));
		internal double2 Posts;
		private double _length0;
		private double2 _grip, _stretch, _damping;
		internal double Stiffness => (EA + Tension) / Span;

		// BandPath: the tangent walks around each post under load. For a
		// single outside ball this is the internal common tangent of two
		// circles. The change of wrap at both ends is (R + post) * beta.
		private static double SideCore(double a, double y, double slice, double post,
			out double slope, out double along, out double beta, out double s)
		{
			y += post;
			var radius = slice + post;
			var d2 = math.max(a * a + y * y, 1e-18);
			var invD2 = 1.0 / d2;
			s = math.sqrt(math.max(0, d2 - radius * radius));
			slope = (radius * a - s * y) * invD2;
			along = (s * a + radius * y) * invD2;
			beta = math.atan2(slope, along);
			return s + radius * beta;
		}

		internal static double Side(double a, double y, double slice, double post, out double slope, out double curvature, out double along, out double beta)
		{
			var result = SideCore(a, y, slice, post, out slope, out along, out beta, out var s);
			curvature = s > 1e-9 ? along * along / s : 0;
			return result;
		}

		private double ExtensionNoCurvature(double depth, double station, double slice, out double slope)
		{
			slope = 0;
			if (depth <= 0 || slice <= 0) return 0;
			var y = slice - depth;
			var left = SideCore(station, y, slice, Posts.x, out var l, out _, out _, out _);
			var right = SideCore(Span - station, y, slice, Posts.y, out var r, out _, out _, out _);
			slope = l + r;
			return math.max(0, left + right - Span);
		}

		private double Extension(double depth, double station, double z, double slice, out double slope, out double curvature, out double along, out double lift)
		{
			slope = curvature = along = lift = 0;
			if (depth <= 0 || slice <= 0) return 0;
			var y = slice - depth;
			var left = Side(station, y, slice, Posts.x, out var l, out var dl, out var a, out var alpha);
			var right = Side(Span - station, y, slice, Posts.y, out var r, out var dr, out var b, out var beta);
			lift = (alpha + beta) * z / slice;
			slope = l + r;
			curvature = dl + dr;
			along = a - b;
			return math.max(0, left + right - Span);
		}

		// CordFixed::BeginSpan. Put the patch in series with the free
		// lengths on either side. The twist spring is one sixth as stiff.
		internal void Begin(double depth, in UnifiedContactLaw law, double ballRadius, double mass, in UnifiedBand previous)
		{
			_length0 = Extension(depth, Station, Height, StartSlice, out var g, out _, out var lateral, out var lift);
			var pull = Tension + Stiffness * _length0;
			BeginGrip(pull * math.sqrt(g * g + lateral * lateral + lift * lift), in law, ballRadius, mass, in previous);
		}

		internal void BeginGrip(double load, in UnifiedContactLaw law, double ballRadius, double mass, in UnifiedBand previous)
		{
			_grip = _damping = _stretch = default;
			var patch = law.PatchStiffness(load);
			if (patch <= 0) return;
			var w = (Radius - ballRadius) * (HalfSqrtEAOverT > 0 ? HalfSqrtEAOverT : 0.5 * math.sqrt(EA / Tension));
			var stiffness = (EA + Tension) * (1 / math.max(Station, w) + 1 / math.max(Span - Station, w));
			var k = new double2(stiffness, stiffness / 6);
			_grip = k * patch / (k + patch);
			_damping = 0.05 * math.sqrt(_grip * mass);
			_stretch = previous._trial * math.min(1, previous._grip / _grip);
		}

		// Chord of the capped spring potential. Only commit stretch left
		// inside the friction limits. Each Newton trial uses the same start.
		private static double Chord(double k, double initial, double speed, double h, double limit, double damping,
			out double stretch, out double slope)
		{
			stretch = slope = 0;
			if (k <= 0 || limit <= 0) return 0;
			var cap = limit / k;
			var x0 = math.clamp(initial, -cap, cap);
			var delta = speed * h;
			var x1 = x0 + delta;
			stretch = math.clamp(x1, -cap, cap);
			if (math.abs(x1) <= cap || math.abs(delta) <= 1e-14) {
				var trial = k * (x0 + 0.5 * delta) + damping * speed;
				slope = math.abs(trial) < limit ? 0.5 * k * h + damping : 0;
				return math.clamp(trial, -limit, limit);
			}
			var force = (limit * (math.abs(x1) - 0.5 * cap) - 0.5 * k * x0 * x0) / delta;
			slope = h * (math.sign(x1) * limit - force) / delta;
			return force;
		}

		internal UnifiedResponse Evaluate(double start, double end, double h, double3 normal,
			double3 velocity, double3 spin, double radius, out double impulse)
		{
			var travel = math.dot(velocity, Tangent) * h;
			var dz = math.dot(velocity, Up) * h;
			var slice0 = StartSlice;
			var slice1 = Slice(Height + dz);
			var pull = Load(start, end, travel, dz, h, slice1, out var slope, out var limit);
			return Response(normal, velocity, spin, radius, h, pull, slope, limit, end + slice1 - slice0 > 0, out impulse);
		}

		internal UnifiedResponse Response(double3 normal, double3 velocity, double3 spin, double radius, double h,
			double3 pull, double slope, double limit, bool loaded, out double impulse)
		{
			impulse = math.max(0, pull.x * h);
			_trial = default;
			if (impulse <= 0) return default;
			var dz = math.dot(velocity, Up) * h;
			var slice0 = StartSlice;
			var slice1 = Slice(Height + dz);

			// The grip acts along the span and vertically. Its torque uses
			// the average radius vector to the cord, including its height.
			var n = math.normalizesafe((slice0 + slice1) * normal + (2 * Height + dz) * Up, normal);
			var cross = math.cross(n, Tangent);
			var b = Up * math.dot(cross, Up);
			var surface = math.cross(spin, -n * radius);
			var st = math.dot(velocity + surface, Tangent);
			var sb = math.dot(velocity, b) + math.dot(surface, cross);
			var ft = Chord(_grip.x, _stretch.x, st, h, limit, _damping.x, out var xt, out var dt);
			var fb = Chord(_grip.y, _stretch.y, sb, h, limit, _damping.y, out var xb, out var db);
			_trial = loaded ? new double2(xt, xb) : double2.zero;
			var force = normal * pull.x + Tangent * (pull.y - ft) + Up * pull.z - b * fb;
			return new UnifiedResponse {
				Force = force, ForceSlope = normal * slope,
				Moment = radius * (math.cross(n, Tangent * ft + cross * fb) + math.cross(normal, force)),
				SlipSlope = UnifiedPatch.Outer(Tangent, Tangent) * dt + UnifiedPatch.Outer(b, b) * db
			};
		}

		private double2 _trial;

		internal void DiscardTrial() => _trial = default;

		// Discrete extension gradient and its derivative. At fixed station
		// the elastic work is exactly the change of k (L-l0)^2 / 2.
		private double3 Load(double start, double end, double travel, double dz, double h, double slice1,
			out double slope, out double limit)
		{
			var x = math.clamp(Station + travel, 0, Span);
			var slice0 = StartSlice;
			var z = Height + dz;
			var zm = Height + 0.5 * dz;
			var delta = end - start;
			var dent = delta + slice1 - slice0;
			var slice = Slice(zm);
			var mid = start + 0.5 * delta + slice - slice0;
			var l0 = _length0;
			var l1 = ExtensionNoCurvature(start + dent, x, slice1, out var g1);
			var lm = Extension(mid, 0.5 * (Station + x), zm, slice, out var g, out var dg, out var lateral, out var lift);
			var dl = l1 - l0;
			var move = new double3(-delta, x - Station, dz);
			var norm = math.lengthsq(move);
			var gradient = new double3(-g, lateral, -lift);
			if (norm > 1e-20) gradient += move * ((dl - math.dot(gradient, move)) / norm);
			var derivative = math.abs(delta) > 1e-9 && travel == 0 && dz == 0 ? (g1 + gradient.x) / delta : 0.5 * dg;
			var k = Stiffness;
			var invH = 1.0 / h;
			var damping = k * DampingCoeff * invH;
			var pull = Tension + 0.5 * k * (l0 + l1) + damping * dl;
			var loss = LossCoeff * invH;
			var midPull = Tension + k * lm;
			limit = 0.8 * midPull * math.sqrt(g * g + lateral * lateral + lift * lift);
			var drag = math.max(-1, loss * dent);
			var dentGradient = new double3(-1, 0, slice > 0 ? -zm / slice : 0);
			if (norm > 1e-20) dentGradient += move * ((dent - math.dot(dentGradient, move)) / norm);
			var force = -pull * gradient - midPull * g * drag * dentGradient;
			slope = pull * derivative - (0.5 * k + damping) * g1 * gradient.x
				+ 0.5 * (k * g * g + midPull * dg) * drag + (drag > -1 ? midPull * g * loss : 0);
			return force;
		}
	}
}
