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
	// SoftCut + DentSet in SI, with kH factored out. Differentiate the
	// overlap integrals and the shared elastic displacement with respect
	// to the ball centre. No perturbed probes or per-probe heap allocation.
	internal struct UnifiedDents : IDisposable
	{
		internal struct Scalar
		{
			internal double Value;
			internal double3 Gradient;
			internal Scalar(double v, double3 g) { Value = v; Gradient = g; }
			public static implicit operator Scalar(double v) => new Scalar(v, 0);
			public static Scalar operator +(Scalar a, Scalar b) => new Scalar(a.Value + b.Value, a.Gradient + b.Gradient);
			public static Scalar operator -(Scalar a, Scalar b) => new Scalar(a.Value - b.Value, a.Gradient - b.Gradient);
			public static Scalar operator *(Scalar a, Scalar b) => new Scalar(a.Value * b.Value, a.Value * b.Gradient + b.Value * a.Gradient);
			public static Scalar operator /(Scalar a, Scalar b)
			{
				var q = a.Value / b.Value;
				return new Scalar(q, (a.Gradient - q * b.Gradient) / b.Value);
			}
			internal Scalar Root()
			{
				var s = math.sqrt(math.max(0, Value));
				return new Scalar(s, s > 0 ? Gradient * (0.5 / s) : 0);
			}
		}

		internal struct Dent
		{
			internal double3 Normal;
			internal Scalar Depth, Elastic, Volume, Energy, Load;
			internal double Root;
			internal double3 Centre;
			internal double3x3 Derivative;
			internal int First, Count, Region, Component, Pieces;
		}

		private struct Cut
		{
			internal double3 Inward, Origin;
			internal Scalar Offset;
		}

		internal NativeList<Dent> Faces;
		private NativeList<Cut> _cuts;
		private NativeList<Scalar> _coupling;

		internal UnifiedDents(Allocator allocator)
		{
			Faces = new NativeList<Dent>(8, allocator);
			_cuts = new NativeList<Cut>(16, allocator);
			_coupling = new NativeList<Scalar>(64, allocator);
		}

		public void Dispose()
		{
			if (Faces.IsCreated) Faces.Dispose();
			if (_cuts.IsCreated) _cuts.Dispose();
			if (_coupling.IsCreated) _coupling.Dispose();
		}

		internal void Clear()
		{
			Faces.Clear();
			_cuts.Clear();
		}

		internal void Add(double3 n, double d, int region)
		{
			Faces.Add(new Dent { Normal = n, Depth = new Scalar(d, -n), First = _cuts.Length, Region = region, Component = Faces.Length });
		}

		private static Scalar Offset(in Dent f, double3 inward, double u, double radius, double sqrt2R)
		{
			var h = radius - f.Depth;
			var x = new Scalar(u, inward);
			return sqrt2R * x / (h + (h * h + x * x).Root()).Root();
		}

		internal void Clip(double3 inward, double3 offsetFromEdge, double radius)
			=> Clip(inward, offsetFromEdge, radius, math.sqrt(2 * radius));

		internal void Clip(double3 inward, double3 offsetFromEdge, double radius, double sqrt2R)
		{
			ref var f = ref Faces.GetElementAsRef(Faces.Length - 1);
			var offset = Offset(in f, inward, math.dot(inward, offsetFromEdge), radius, sqrt2R);
			if (offset.Value >= sqrt2R * math.sqrt(f.Depth.Value)) return;
			for (var k = f.First; k < _cuts.Length; k++) {
				if (math.dot(_cuts[k].Inward, inward) > 0.99999999) return;
			}
			_cuts.Add(new Cut { Inward = inward, Origin = offsetFromEdge, Offset = offset });
			f.Count++;
		}

		internal bool Outside(double3 offsetFromVertex)
		{
			var f = Faces[Faces.Length - 1];
			for (var i = f.First; i < f.First + f.Count; i++) {
				var cut = _cuts[i];
				if (math.dot(cut.Inward, cut.Origin - offsetFromVertex) < -1e-7) return true;
			}
			return false;
		}

		// Keep the exposed boundary for crease matching. Each piece
		// appends three consecutive cuts after that boundary.
		internal void AddPiece(double3 a, double3 b, double3 c, double radius)
			=> AddPiece(a, b, c, radius, math.sqrt(2 * radius));

		internal void AddPiece(double3 a, double3 b, double3 c, double radius, double sqrt2R)
		{
			ref var f = ref Faces.GetElementAsRef(Faces.Length - 1);
			PieceEdge(in f, a, b, radius, sqrt2R);
			PieceEdge(in f, b, c, radius, sqrt2R);
			PieceEdge(in f, c, a, radius, sqrt2R);
			f.Pieces++;
		}

		private void PieceEdge(in Dent f, double3 a, double3 b, double radius, double sqrt2R)
		{
			var inward = math.normalizesafe(math.cross(a - b, f.Normal));
			_cuts.Add(new Cut { Inward = inward, Origin = a, Offset = Offset(in f, inward, math.dot(inward, a), radius, sqrt2R) });
		}

		// Exact integrals over a circular segment, normalised to the
		// uncut Hertz patch. The first moment is in unit disk coordinates.
		private static void Segment(Scalar q, bool geometry, out Scalar energy, out Scalar load, out Scalar volume, out Scalar moment)
		{
			if (math.abs(q.Value) >= 1) {
				energy = load = volume = q.Value > 0 ? 1 : 0;
				moment = 0;
				return;
			}
			var x = q.Value;
			var y = 1 - x * x;
			energy = new Scalar(0.5 + x * (8 + 4 * y + 3 * y * y) / 16, 0.9375 * y * y * q.Gradient);
			load = new Scalar(0.5 + x * (2 + y) / 4, 0.75 * y * q.Gradient);
			if (!geometry) {
				volume = moment = 0;
				return;
			}
			var s = math.sqrt(y);
			volume = new Scalar(0.5 + (math.asin(x) + x * s * (3 + 2 * y) / 3) / math.PI_DBL,
				8 * s * y / (3 * math.PI_DBL) * q.Gradient);
			moment = new Scalar(8 * y * y * s / (15 * math.PI_DBL), -8 * x * s * y / (3 * math.PI_DBL) * q.Gradient);
		}

		// A vertex may constrain the disk from several directions. Integrate
		// its clipped chords by the divergence theorem. Only a chord's own
		// displacement contributes to the first variation of its area.
		private void Polygon(in Dent f, Scalar rho, bool geometry, out Scalar energy, out Scalar load, out Scalar volume,
			out double3 m, out double3x3 dm, bool volumeOnly = false)
		{
			energy = load = volume = 0;
			m = 0;
			dm = default;
			var arc = 0.0;
			var active = 0;
			var fEnd = f.First + f.Count;
			var invRho = 1.0 / rho.Value;
			const double twoPi = 2 * math.PI_DBL;
			const double invTwoPi = 1.0 / twoPi;
			for (var i = f.First; i < fEnd; i++) {
				var cut = _cuts[i];
				var q = cut.Offset / rho;
				var x = q.Value;
				if (x >= 1) continue;
				if (x <= -1) {
					energy = load = volume = 0;
					return;
				}
				active++;
				var t = cut.Inward;
				var axis = math.cross(f.Normal, t);
				var x2 = x * x;
				var w = math.sqrt(1 - x2);
				var lo = -w;
				var hi = w;
				for (var j = f.First; j < fEnd; j++) {
					if (j == i) continue;
					var b = _cuts[j];
					var a = math.dot(b.Inward, axis);
					var d = x * math.dot(t, b.Inward) - b.Offset.Value * invRho;
					if (a > 1e-12) lo = math.max(lo, d / a);
					else if (a < -1e-12) hi = math.min(hi, d / a);
					else if (d > 0) hi = lo;
				}
				if (hi <= lo) continue;
				// The disk boundary runs counterclockwise from each lower
				// endpoint on the circle to the first entering cut.
				if (lo == -w) {
					var a = -x * t + lo * axis;
					var span = twoPi;
					for (var j = f.First; j < fEnd; j++) {
						var b = _cuts[j];
						var u = j == i ? x : b.Offset.Value * invRho;
						if (math.abs(u) >= 1) continue;
						var end = -u * b.Inward + math.sqrt(1 - u * u) * math.cross(f.Normal, b.Inward);
						var angle = math.atan2(math.dot(f.Normal, math.cross(a, end)), math.dot(a, end));
						span = math.min(span, angle < 0 ? angle + twoPi : angle);
					}
					arc += span;
				}
				if (volumeOnly) {
					// Fraction needs only the projected volume. Its chord kernel
					// g(y) = 1 - x^2 - y^2 is quadratic, so its mean is exact.
					var width = hi - lo;
					var mean = 1 - x2 - (lo * lo + lo * hi + hi * hi) / 3;
					var scale = width * invTwoPi;
					volume.Value += scale * x * (1 + mean);
					volume.Gradient += (4 * scale * mean) * q.Gradient;
					continue;
				}
				// Gauss-Legendre on the smooth radial primitives. Factoring
				// 1 - s^5 keeps the kernel regular at the disk centre.
				var half = 0.5 * (hi - lo);
				var halfInvTwoPi = half * invTwoPi;
				var midY = 0.5 * (lo + hi);
				var oneMinusX2 = 1 - x2;
				for (var j = 0; j < 8; j++) {
					var k = j >> 1;
					var p = k == 0 ? 0.18343464249565 : k == 1 ? 0.52553240991633 : k == 2 ? 0.79666647741363 : 0.96028985649754;
					var weight = k == 0 ? 0.36268378337836 : k == 1 ? 0.31370664587789 : k == 2 ? 0.22238103445337 : 0.10122853629038;
					var y = midY + ((j & 1) == 0 ? -half * p : half * p);
					var g = math.max(0, oneMinusX2 - y * y);
					var s = math.sqrt(g);
					var dl = halfInvTwoPi * weight;
					var v = dl * q.Gradient;
					var dlx = dl * x;
					var baseTerm = s + 1 / (1 + s);
					load.Value += dlx * baseTerm;
					load.Gradient += 3 * s * v;
					energy.Value += dlx * (baseTerm + g * s);
					energy.Gradient += 5 * g * s * v;
					if (!geometry) continue;
					volume.Value += dlx * (1 + g);
					volume.Gradient += 4 * g * v;
					m += dl * g * g * t;
					dm += UnifiedPatch.Outer(-x * t + y * axis, 4 * g * v);
				}
			}
			var fraction = active == 0 ? 1 : arc * invTwoPi;
			load.Value += fraction;
			energy.Value += fraction;
			volume.Value += fraction;
		}

		private void Measure(ref Dent f, double radius, double sqrt2R, bool geometry)
		{
			var e = f.Elastic;
			if (e.Value <= 0) {
				f.Root = 0;
				f.Load = f.Energy = 0;
				return;
			}
			var root = e.Root();
			f.Root = root.Value;
			var rho = sqrt2R * root;
			Scalar energy = 1, load = 1, volume = 1;
			double3 m = 0;
			var dm = default(double3x3);
			if (f.Pieces > 0) {
				energy = load = volume = 0;
				var part = new Dent { Normal = f.Normal, First = f.First + f.Count, Count = 3 };
				for (var i = 0; i < f.Pieces; i++, part.First += 3) {
					Polygon(in part, rho, geometry, out var pe, out var pl, out var pv, out var pm, out var pd);
					energy += pe;
					load += pl;
					volume += pv;
					m += pm;
					dm += pd;
				}
			} else if (f.Count == 1) {
				var cut = _cuts[f.First];
				Segment(cut.Offset / rho, geometry, out energy, out load, out volume, out var moment);
				if (geometry) {
					m = moment.Value * cut.Inward;
					dm = UnifiedPatch.Outer(cut.Inward, moment.Gradient);
				}
			} else if (f.Count > 1) {
				Polygon(in f, rho, geometry, out energy, out load, out volume, out m, out dm);
			}
			f.Energy = 0.4 * e * e * root * energy;
			f.Load = e * root * load;
			if (!geometry) return;
			f.Volume = volume;
			f.Centre = (e.Value - radius) * f.Normal;
			f.Derivative = UnifiedPatch.Outer(f.Normal, e.Gradient);
			if (volume.Value <= 1e-12 || f.Count == 0) return;
			var scale = rho / volume;
			f.Centre += scale.Value * m;
			f.Derivative += scale.Value * dm + UnifiedPatch.Outer(m, scale.Gradient);
		}

		// Use the projected cuts of the neighbouring face for V(a -> b).
		// For a single common crease this is exactly the complement.
		private Scalar Fraction(in Dent a, in Dent b, double radius, double sqrt2R)
		{
			if (a.Pieces == 0 && b.Pieces == 0 && a.Count == 1 && b.Count == 1 && math.dot(_cuts[a.First].Inward, _cuts[b.First].Inward) < 0) return a.Volume;
			var other = a;
			var rho = sqrt2R * a.Elastic.Root();
			other.First = _cuts.Length;
			other.Count = 0;
			other.Pieces = b.Pieces;
			for (var k = b.First; k < b.First + b.Count + 3 * b.Pieces; k++) {
				var t = _cuts[k].Inward;
				var edge = math.cross(b.Normal, t);
				var dir = math.normalizesafe(math.cross(a.Normal, edge));
				if (math.lengthsq(dir) == 0) {
					if (k >= b.First + b.Count) _cuts.Add(new Cut { Offset = 2 * radius });
					continue;
				}
				if (math.dot(dir, t) < 0) dir = -dir;
				var u = math.dot(_cuts[k].Origin, dir);
				var offset = Offset(in a, dir, u, radius, sqrt2R);
				// A convex cut excluding the whole disk makes the projected volume zero.
				if (b.Pieces == 0 && offset.Value <= -rho.Value) {
					_cuts.ResizeUninitialized(other.First);
					return 1;
				}
				_cuts.Add(new Cut { Inward = dir, Offset = offset });
				if (k < b.First + b.Count) other.Count++;
			}
			var projected = ProjectedVolume(in other, rho);
			_cuts.ResizeUninitialized(other.First);
			return a.Volume / (a.Volume + projected);
		}

		private Scalar ProjectedVolume(in Dent f, Scalar rho)
		{
			if (f.Pieces > 0) {
				Scalar sum = 0;
				var part = new Dent { Normal = f.Normal, First = f.First + f.Count, Count = 3 };
				for (var i = 0; i < f.Pieces; i++, part.First += 3) {
					Polygon(in part, rho, false, out _, out _, out var v, out _, out _, volumeOnly: true);
					sum += v;
				}
				return sum;
			}
			if (f.Count == 0) return 1;
			if (f.Count == 1) {
				Segment(_cuts[f.First].Offset / rho, true, out _, out _, out var segment, out _);
				return segment;
			}
			Polygon(in f, rho, false, out _, out _, out var volume, out _, out _, volumeOnly: true);
			return volume;
		}

		private Scalar Coupling(in Dent a, in Dent b, double radius, double sqrt2R, double couplingScale)
		{
			var d = a.Centre - b.Centre;
			var r = math.length(d);
			if (r < 1e-12 || a.Volume.Value <= 1e-12 || b.Volume.Value <= 1e-12) return 0;
			Scalar fade = 1;
			if (a.Count > 0 && b.Count > 0 && a.Component == b.Component) {
				fade = Fraction(in a, in b, radius, sqrt2R) + Fraction(in b, in a, radius, sqrt2R) - 1;
			}
			return couplingScale * fade /
				new Scalar(r, math.mul(d / r, a.Derivative - b.Derivative));
		}

		private bool Linked(in Dent a, in Dent b)
		{
			for (var i = a.First; i < a.First + a.Count; i++) {
				var axis = math.cross(a.Normal, _cuts[i].Inward);
				for (var j = b.First; j < b.First + b.Count; j++) {
					var other = math.cross(b.Normal, _cuts[j].Inward);
					if (math.abs(math.dot(axis, other)) >= 0.9999999
						&& math.lengthsq(math.cross(axis, _cuts[i].Origin - _cuts[j].Origin)) < 1e-14) return true;
				}
			}
			return false;
		}

		// e_i = d_i - sum(phi_ij P_j). Solve the usual two-face case
		// with its 2x2 Newton step, and use block relaxation at vertices.
		internal bool Solve(double radius) => Solve(radius, math.sqrt(2 * radius));

		internal bool Solve(double radius, double sqrt2R)
		{
			var count = Faces.Length;
			var needGeometry = count >= 2;
			for (var i = 0; i < count; i++) {
				ref var f = ref Faces.GetElementAsRef(i);
				f.Elastic = f.Depth;
				Measure(ref f, radius, sqrt2R, needGeometry);
			}
			if (!needGeometry || TryCouple(count, radius, sqrt2R)) return true;

			// A singular or stalled coupling solve can leave partial iterates.
			// Keep each face clipped to its finite area. Substituting the full
			// supporting plane here can launch a ball grazing a rail edge.
			for (var i = 0; i < count; i++) {
				ref var f = ref Faces.GetElementAsRef(i);
				f.Elastic = f.Depth;
				Measure(ref f, radius, sqrt2R, false);
			}
			return false;
		}

		private bool TryCouple(int count, double radius, double sqrt2R)
		{
			for (var i = 0; i < count; i++) {
				for (var j = i + 1; j < count; j++) {
					ref var a = ref Faces.GetElementAsRef(i);
					ref var b = ref Faces.GetElementAsRef(j);
					if (a.Component == b.Component || !Linked(in a, in b)) continue;
					var previous = b.Component;
					for (var k = 0; k < count; k++) {
						ref var face = ref Faces.GetElementAsRef(k);
						if (face.Component == previous) face.Component = a.Component;
					}
				}
			}
			var couplingScale = 4 * math.sqrt(radius) / (3 * math.PI_DBL);
			_coupling.ResizeUninitialized(count * count);
			for (var i = 0; i < count; i++) {
				for (var j = i + 1; j < count; j++) {
					var value = Coupling(in Faces.GetElementAsRef(i), in Faces.GetElementAsRef(j), radius, sqrt2R, couplingScale);
					_coupling[i * count + j] = _coupling[j * count + i] = value;
				}
			}
			if (count == 2) {
				var phi0 = _coupling[1];
				if (phi0.Value == 0 && math.lengthsq(phi0.Gradient) == 0) return true;
			}
			for (var pass = 0; pass < 24; pass++) {
				double change = 0;
				if (count == 2) {
					ref var a = ref Faces.GetElementAsRef(0);
					ref var b = ref Faces.GetElementAsRef(1);
					var phi = _coupling[1];
					var ra = a.Depth - a.Elastic - phi * b.Load;
					var rb = b.Depth - b.Elastic - phi * a.Load;
					var x = phi.Value * Stiffness(in a, sqrt2R);
					var y = phi.Value * Stiffness(in b, sqrt2R);
					var det = 1 - x * y;
					if (det <= 1e-8) return false;
					var da = (ra - y * rb) / det;
					var db = (rb - x * ra) / det;
					a.Elastic += da;
					b.Elastic += db;
					change = math.max(Norm(da), Norm(db));
					Measure(ref a, radius, sqrt2R, false);
					Measure(ref b, radius, sqrt2R, false);
				} else {
					for (var i = 0; i < count; i++) {
						ref var f = ref Faces.GetElementAsRef(i);
						var e = f.Depth;
						for (var j = 0; j < count; j++) {
							if (i != j) e -= _coupling.GetElementAsRef(i * count + j) * Faces.GetElementAsRef(j).Load;
						}
						// A converged face already holds the load for this exact displacement.
						var delta = Norm(e - f.Elastic);
						if (delta == 0) continue;
						change = math.max(change, delta);
						f.Elastic = e;
						Measure(ref f, radius, sqrt2R, false);
					}
				}
				if (change > 1e-13) continue;
				for (var i = 0; i < count; i++) {
					ref var f = ref Faces.GetElementAsRef(i);
					f.Energy += 0.5 * f.Load * (f.Depth - f.Elastic);
				}
				return true;
			}
			return false;
		}

		private static double Norm(Scalar a) => math.max(math.abs(a.Value), 1e-4 * math.cmax(math.abs(a.Gradient)));

		private double Stiffness(in Dent f, double sqrt2R)
		{
			if (f.Root <= 0) return 0;
			var k = 1.5 * f.Root;
			if (f.Count == 0) return k;
			var q = _cuts[f.First].Offset.Value / (sqrt2R * f.Root);
			return k * math.saturate(0.5 + 0.5 * q);
		}
	}
}
