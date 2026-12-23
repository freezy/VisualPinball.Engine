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

using Unity.Mathematics;
using VisualPinball.Engine.VPT;

namespace VisualPinball.Unity
{
	// Port of materials.h, contactlaw.h and Group::TakeLaw in rothbauerw/vpinball-unified-physics
	// (8606d0735). All quantities below are SI, including the stored displacement of the patch.
	internal readonly struct UnifiedContactLaw
	{
		internal const double Length = 0.00053975;
		internal const double Speed = Length / 0.01;
		internal const double Mass = 0.080;
		internal const double TwistLimit = 3.0 * math.PI / 16;
		internal const double TwistStiffness = 16.0 / 3 * 0.35 * 0.75;

		internal readonly double Radius, Hertz, ShearUnit, Friction, ShearLoss;
		internal readonly double ShearDragUnit, TiltDragUnit, TwistDragUnit, TiltUnit;
		private readonly double _alpha, _loss, _rolling, _rollingFactor, _gamma, _layer, _layerForce;
		private readonly double _compliance, _across;

		private UnifiedContactLaw(double radius, double young, double nu, double friction, double alpha,
			double loss, double rolling, double gamma = 0, bool rubber = false, bool bat = false, bool pair = false, bool tip = false, double layer = 0, double compliance = 0, double across = 0)
		{
			_compliance = compliance;
			_across = across;
			Radius = radius;
			var sqrtRadius = math.sqrt(radius);
			var eStar = young / (1 - nu * nu);
			var gStar = young / (2 * (1 + nu) * (2 - nu));
			Hertz = (4.0 / 3) * eStar * sqrtRadius * (pair ? 0.5 : 1);
			ShearUnit = 8 * gStar * (pair ? 0.5 : bat ? 0.33 : rubber ? 0.1 : 1) * sqrtRadius;
			TiltUnit = Hertz * radius;
			_alpha = alpha;
			_gamma = gamma * sqrtRadius;
			_loss = rubber ? 0 : loss * math.sqrt(1.5 * Hertz);
			ShearLoss = rubber ? loss : 0.4;
			ShearDragUnit = ShearLoss * math.sqrt(ShearUnit);
			TiltDragUnit = ShearLoss * math.sqrt(TiltUnit * 1.4);
			TwistDragUnit = ShearLoss * math.sqrt(TwistStiffness * TiltUnit * 0.4);
			Friction = friction;
			_rolling = rolling;
			_rollingFactor = 2.34 * loss / (math.PI * young);
			_layer = bat ? 0.0032 : tip ? UnifiedPlunger.TipRadius : layer;
			_layerForce = _layer > 0 ? Hertz * 0.33 * radius * sqrtRadius : 0;
		}

		// The viscoelastic coefficients are the results of RubberContact::CalibrateKK at
		// 1 m/s for a standard 80 g, 25 U ball. Never run the calibration in the tick.
		internal static UnifiedContactLaw Create(ItemType type, double radius, double fieldFriction = 0.3, bool glass = false,
			bool useSolidFriction = false, double flipperModulus = UnifiedDriveSettings.DefaultRubberModulus,
			double flipperDamping = UnifiedDriveSettings.DefaultRubberDamping)
		{
			switch (type) {
				case ItemType.Ball:
					return new UnifiedContactLaw(radius, 200e9, 0.3, 0.15, 0.05, 0, 0.003, pair: true);
				case ItemType.Flipper:
					return new UnifiedContactLaw(radius, flipperModulus * 1e6, 0.5, 0.8, flipperDamping, 0.05, 0, rubber: true, bat: true);
				case ItemType.Rubber:
				case ItemType.Plunger:
					return new UnifiedContactLaw(radius, 2e6, 0.5, 0.8, 0.18, 0.05, 0, rubber: true, tip: type == ItemType.Plunger);
				case ItemType.Playfield:
					if (glass) {
						return new UnifiedContactLaw(radius, 55e9, 0.5, 0.5, 0, 0.05, 0.003, 489679.25);
					}
					return new UnifiedContactLaw(radius, 7875e6, 0.5, fieldFriction, 0.5, 0.05, 0.003);
				case ItemType.Table:
					return new UnifiedContactLaw(radius, 1e9, 0.5, 0.4, 0, 0.05, 0.003, 190450.66);
				default:
					return new UnifiedContactLaw(radius, 2500e6, 0.35, useSolidFriction ? fieldFriction : 0.3, 0, 0.05, 0.003, 300355.06);
			}
		}

		// HingeBody::Setup, steel at 0.3 restitution measured at 1 m/s.
		internal static UnifiedContactLaw Hinge(double radius, double compliance = 0, double across = 0)
			=> new(radius, 100e9, 0.3, 0.3, 0.05, 0, 0, 6021252.404, compliance: compliance, across: across);

		// ContactLaw::KtIntegral divided by ShearUnit. Wire bending across
		// the contact acts in series with the steel patch shear stiffness.
		private double ShearIntegral(double u, double a, double c)
		{
			var x = a * math.sqrt(u);
			double f2, f3;
			if (x < 0.05) {
				f2 = f3 = 0;
				var power = x * x * x;
				for (var i = 3; i < 15; i++) {
					f2 += power / i;
					f3 += power * x / (i + 1);
					power *= -x;
				}
			} else {
				f2 = x * x / 2 - x + math.log(1 + x);
				f3 = x * x * x / 3 - f2;
			}
			return 2 * (f2 + c / a * f3) / (a * a * a);
		}

		// ContactLaw::Uc. The steel patch and the bending wire are springs
		// in series. Solve in sqrt(u) to avoid subtracting nearly equal depths.
		private double Squash(double d)
		{
			if (d <= 0) return 0;
			var a = Hertz * _compliance;
			var s = math.min(math.sqrt(d), math.pow(d / a, 1.0 / 3));
			for (var i = 0; i < 7; i++) {
				var ds = ((a * s + 1) * s * s - d) / ((3 * a * s + 2) * s);
				s -= ds;
				if (math.abs(ds) <= 1e-12 * s) break;
			}
			return s * s;
		}

		internal static UnifiedContactLaw Turntable(double radius) => new(radius, 7875e6, 0.5, 0.6, 0.5, 0.05, 0.03);

		internal static UnifiedContactLaw BumperRing(double radius)
			=> new(radius, 200e9 / (2 * (1 - 0.3 * 0.3)), 0, 0.35, 0.05, 0, 0, 716988.2026);

		// AutoPlunger::Part::Build, steel tine against an 80 g ball.
		internal static UnifiedContactLaw Fork(double radius)
			=> new(radius, 200e9 / (2 * (1 - 0.3 * 0.3)), 0, 0.35, 0.05, 0, 0, 4155260.78206);

		// CordFixed::PatchKt. A ball against a cylinder has two principal
		// radii. Use their geometric mean and the full section as backing.
		internal static UnifiedContactLaw Ring(double ball, double cord)
			=> new(math.sqrt(ball * ball * cord / (ball + cord)), 2e6, 0.5, 0.8, 0.18, 0.05, 0,
				rubber: true, layer: 2 * cord);

		internal double PatchStiffness(double force) => force > 0 ? ShearUnit * PatchRadius(force, 0, out _) / math.sqrt(Radius) : 0;

		// Integral of (d / (h - d))^3. The closed form loses its significant bits
		// at small compression, where the series converges rapidly.
		private static readonly double[] LayerCoefficients = {
			2.0 / 8, 6.0 / 10, 12.0 / 12, 20.0 / 14, 30.0 / 16,
			42.0 / 18, 56.0 / 20, 72.0 / 22, 90.0 / 24, 110.0 / 26,
			132.0 / 28, 156.0 / 30, 182.0 / 32, 210.0 / 34, 240.0 / 36,
			272.0 / 38, 306.0 / 40, 342.0 / 42, 380.0 / 44, 420.0 / 46,
			462.0 / 48, 506.0 / 50, 552.0 / 52, 600.0 / 54, 650.0 / 56,
			702.0 / 58, 756.0 / 60, 812.0 / 62, 870.0 / 64, 930.0 / 66,
			992.0 / 68, 1056.0 / 70, 1122.0 / 72, 1190.0 / 74, 1260.0 / 76,
		};

		private double LayerEnergy(double depth)
		{
			var s = depth / _layer;
			if (s < 0.3) {
				var sum = 0.0;
				for (var n = s < 0.01 ? 9 : s < 0.1 ? 18 : 34; n >= 0; n--) {
					sum = sum * s + LayerCoefficients[n];
				}
				return _layer * s * s * s * s * sum;
			}
			var u = _layer - depth;
			var ratio = _layer / u;
			return _layer * (1.5 + 3 * math.log(ratio) + 0.5 * ratio * ratio - 3 * ratio) + u;
		}

		internal double Energy(double depth)
		{
			if (depth <= 0) return 0;
			if (_compliance > 0) {
				var u = Squash(depth);
				return Hertz * u * math.sqrt(u) * (0.4 * u + 0.5 * (depth - u));
			}
			var v = 0.4 * Hertz * depth * depth * math.sqrt(depth);
			return _layer > 0 ? v + _layerForce * LayerEnergy(depth) : v;
		}

		internal double Force(double depth)
		{
			if (depth <= 0) return 0;
			if (_compliance > 0) depth = Squash(depth);
			var force = Hertz * depth * math.sqrt(depth);
			if (_layer > 0) {
				var ratio = depth / (_layer - depth);
				force += _layerForce * ratio * ratio * ratio;
			}
			return force;
		}

		internal double Chord(double from, double to)
		{
			return math.abs(to - from) < 1e-11 ? Force(0.5 * (from + to)) : (Energy(to) - Energy(from)) / (to - from);
		}

		internal struct Start
		{
			internal double4 Powers;
			internal double Energy;
			internal bool Ready;

			internal Start(in UnifiedContactLaw law, double depth)
			{
				Ready = true;
				if (depth <= 0) {
					Energy = 0;
					Powers = default;
					return;
				}
				var s = math.sqrt(depth);
				var q = math.sqrt(s);
				Powers = new double4(q, s, q * s, depth * s) * depth;
				if (law._compliance > 0) {
					var u = law.Squash(depth);
					Energy = law.Hertz * u * math.sqrt(u) * (0.4 * u + 0.5 * (depth - u));
				} else {
					var v = 0.4 * law.Hertz * depth * depth * s;
					Energy = law._layer > 0 ? v + law._layerForce * law.LayerEnergy(depth) : v;
				}
			}
		}

		// ContactLaw::PatchMeansP for rigid and layer contacts. Each coefficient
		// is integrated over the positive part of the signed depth path.
		private static double4 PatchMeans(in Start initial, double start, double end, out double4 slope)
		{
			var a = math.max(0, start);
			var b = math.max(0, end);
			var delta = end - start;
			var exponents = new double4(0.25, 0.5, 0.75, 1.5);
			if (a + b == 0) {
				slope = default;
				return default;
			}
			if (math.abs(delta) < 1e-5 * (a + b)) {
				var mid = 0.5 * (a + b);
				var powers = Powers(mid);
				slope = powers * exponents * (0.5 / mid);
				return powers;
			}
			var last = Powers(b);
			var mean = (b * last - initial.Powers) / (delta * (1 + exponents));
			slope = (last - mean) / delta;
			return mean;
		}

		private static double4 Powers(double d)
		{
			var s = math.sqrt(d);
			var q = math.sqrt(s);
			return new double4(q, s, q * s, d * s);
		}

		private double Stiffness(double d)
		{
			if (d <= 0) return 0;
			if (_compliance > 0) {
				var contact = 1.5 * Hertz * math.sqrt(Squash(d));
				return contact / (1 + contact * _compliance);
			}
			var k = 1.5 * Hertz * math.sqrt(d);
			if (_layer == 0) return k;
			var w = 1 / (_layer - d);
			return k + 3 * _layerForce * _layer * d * d * w * w * w * w;
		}

		internal bool InRange(double d) => _layer == 0 || d < _layer;

		// PatchOfForce: twist and rolling limits use the radius corresponding
		// to the mean elastic load. The bonded strip needs the inverse of F.
		private double PatchRadius(double force, double derivative, out double slope, double start = 0, double end = 0)
		{
			if (_layer == 0) {
				var a = math.sqrt(Radius) * math.pow(force / Hertz, 1.0 / 3);
				slope = a * derivative / (3 * force);
				return a;
			}
			// For a short chord the larger endpoint is a close upper
			// bound. Convexity keeps Newton on the safe side of the pole.
			var d = math.max(start, end);
			if (d <= 0 || math.abs(start - end) > 0.1 * math.min(d, _layer - d)) {
				var ratio = math.pow(force / _layerForce, 1.0 / 3);
				var s = math.pow(force / Hertz, 1.0 / 3);
				d = math.min(_layer * ratio / (1 + ratio), s * s);
			}
			var stiffness = Stiffness(d);
			for (var i = 0; i < 10; i++) {
				var error = Force(d) - force;
				if (math.abs(error) < force * 1e-12) break;
				d -= error / stiffness;
				stiffness = Stiffness(d);
			}
			var radius = math.sqrt(d * Radius);
			slope = 0.5 * Radius * derivative / (radius * stiffness);
			return radius;
		}

		// Group::GroupLoad. Differentiate the discrete energy gradient and
		// both integrated dampers with respect to the trial end depth.
		internal UnifiedLoad Load(ref Start initial, double start, double end, double sqrtMass, double h)
		{
			var n = NormalLoad(ref initial, start, end, sqrtMass, h, out var dn, out var elastic, out var k, out var mean, out var slope);
			// A separating patch can lose its compressive load before the
			// end of the chord. Keep its integrated shear for a grip reversal.
			if (n <= 0) return new UnifiedLoad { Mean = mean, MeanSlope = slope };
			var mid = (start + end) * 0.5;
			double patch, dp;
			if (_compliance == 0 && math.abs(end - start) <= 1e-5 * mid) {
				// The chord uses Force(mid) here. Its inverse is mid exactly.
				patch = math.sqrt(Radius * mid);
				dp = 0.25 * Radius / patch;
			} else {
				patch = PatchRadius(elastic, k, out dp, start, end);
			}
			var mu = _rollingFactor * n / (patch * patch);
			var dr = mu > _rolling && mu < 0.3 ? mu * (dn / n - 2 * dp / patch) : 0;
			return new UnifiedLoad {
				Normal = n, Slope = dn, Mean = mean, MeanSlope = slope, Radius = patch, RadiusSlope = dp,
				Rolling = math.clamp(mu, _rolling, 0.3), RollingSlope = dr
			};
		}

		// Lightweight load evaluation for SolveTangent: reuses normal load n
		// already computed by SolveNormal and skips all depth-derivative slopes.
		internal void TangentLoad(ref Start initial, double start, double end, double n,
			out double4 mean, out double patch, out double rolling)
		{
			var a = math.max(0, start);
			var b = math.max(0, end);
			var delta = end - start;
			var mid = 0.5 * (start + end);
			if (_compliance == 0 && a + b > 0 && math.abs(delta) <= 1e-5 * math.abs(mid) && math.abs(delta) < 1e-5 * (a + b)) {
				mean = Powers(0.5 * (a + b));
				patch = math.sqrt(Radius * mid);
				rolling = math.clamp(_rollingFactor * n / (patch * patch), _rolling, 0.3);
				return;
			}
			if (_compliance > 0) {
				var sa = Squash(start);
				var sb = Squash(end);
				var c = 1.5 * _compliance * Hertz;
				var exponents = new double4(0.25, 0.5, 0.75, 1.5);
				var shortMove = math.abs(delta) <= 1e-5 * math.abs(mid);
				if (shortMove) {
					mean = Powers(0.5 * (sa + sb));
				} else {
					var left = sa * Powers(sa);
					var right = sb * Powers(sb);
					mean = ((right - left) / (1 + exponents) +
						c * (math.sqrt(sb) * right - math.sqrt(sa) * left) / (1.5 + exponents)) / delta;
				}
				if (_across > 1e-12) {
					var t = ShearUnit * _across;
					mean.y = shortMove ? mean.y / (1 + t * mean.y) : (ShearIntegral(sb, t, c) - ShearIntegral(sa, t, c)) / delta;
					mean.x = math.sqrt(math.max(0, mean.y));
				}
				if (!shortMove && !initial.Ready) initial = new Start(in this, start);
				var elasticC = shortMove ? Force(mid) : (Energy(end) - initial.Energy) / delta;
				patch = PatchRadius(elasticC, 0, out _, start, end);
				rolling = math.clamp(_rollingFactor * n / (patch * patch), _rolling, 0.3);
				return;
			}
			if (a + b == 0) {
				mean = default;
				patch = 0;
				rolling = _rolling;
				return;
			}
			var shortPatch = math.abs(delta) < 1e-5 * (a + b);
			if (!shortPatch) {
				if (!initial.Ready) initial = new Start(in this, start);
				var last = Powers(b);
				mean = (b * last - initial.Powers) / (delta * (1 + new double4(0.25, 0.5, 0.75, 1.5)));
			} else {
				mean = Powers(0.5 * (a + b));
			}
			var shortElastic = math.abs(delta) <= 1e-5 * mid;
			if (shortElastic) {
				patch = math.sqrt(Radius * mid);
			} else {
				if (!initial.Ready) initial = new Start(in this, start);
				var elastic = (Energy(end) - initial.Energy) / delta;
				patch = PatchRadius(elastic, 0, out _, start, end);
			}
			rolling = math.clamp(_rollingFactor * n / (patch * patch), _rolling, 0.3);
		}

		// Scalar normal load used by SolveNormal: skips unused z/w patch moments
		// and avoids PatchMeans entirely when both _gamma and _loss are zero.
		internal double NormalLoadOnly(ref Start initial, double start, double end, double sqrtMass, double h, out double dn)
		{
			if (_compliance > 0) return NormalLoad(ref initial, start, end, sqrtMass, h, out dn, out _, out _, out _, out _);
			dn = 0;
			if (start <= 0 && end <= 0) return 0;
			var delta = end - start;
			var mid = (start + end) * 0.5;
			var shortMove = math.abs(delta) <= 1e-5 * math.abs(mid);
			if (!shortMove && !initial.Ready) initial = new Start(in this, start);
			var elastic = shortMove ? Force(mid) : (Energy(end) - initial.Energy) / delta;
			if (elastic <= 0) return 0;
			var k = shortMove ? 0.5 * Stiffness(mid) : (Force(end) - elastic) / delta;
			var damping = 1.5 * _alpha * elastic;
			var dDamping = 1.5 * _alpha * k;
			if (_gamma != 0 || _loss != 0) {
				var a = math.max(0, start);
				var b = math.max(0, end);
				if (a + b > 0) {
					var loss = _loss * sqrtMass;
					if (math.abs(delta) < 1e-5 * (a + b)) {
						var m = 0.5 * (a + b);
						var s = math.sqrt(m);
						var inv2m = 0.5 / m;
						if (loss != 0) {
							var q = math.sqrt(s);
							damping += loss * q;
							dDamping += loss * q * 0.25 * inv2m;
						}
						if (_gamma != 0) {
							damping += _gamma * s;
							dDamping += _gamma * s * 0.5 * inv2m;
						}
					} else {
						if (!initial.Ready) initial = new Start(in this, start);
						var s = math.sqrt(b);
						var invDelta = 1.0 / delta;
						if (loss != 0) {
							var q = math.sqrt(s);
							var mx = (b * q - initial.Powers.x) * (invDelta / 1.25);
							var sx = (q - mx) * invDelta;
							damping += loss * mx;
							dDamping += loss * sx;
						}
						if (_gamma != 0) {
							var my = (b * s - initial.Powers.y) * (invDelta / 1.5);
							var sy = (s - my) * invDelta;
							damping += _gamma * my;
							dDamping += _gamma * sy;
						}
					}
				}
			}
			var n = elastic + damping * delta / h;
			if (n <= 0) return 0;
			dn = k + (damping + delta * dDamping) / h;
			return n;
		}

		private double NormalLoad(ref Start initial, double start, double end, double sqrtMass, double h, out double dn,
			out double elastic, out double k, out double4 mean, out double4 slope)
		{
			dn = elastic = k = 0;
			mean = slope = default;
			if (start <= 0 && end <= 0) return 0;
			var delta = end - start;
			var mid = (start + end) * 0.5;
			var shortMove = math.abs(delta) <= 1e-5 * math.abs(mid);
			if (!shortMove && !initial.Ready) initial = new Start(in this, start);
			elastic = shortMove ? Force(mid) : (Energy(end) - initial.Energy) / delta;
			if (elastic <= 0) return 0;
			k = shortMove ? 0.5 * Stiffness(mid) : (Force(end) - elastic) / delta;
			if (_compliance > 0) {
				// d = u + C kH u^(3/2). Integrate patch powers with respect
				// to d, and the viscous term with respect to u alone.
				var a = Squash(start);
				var b = Squash(end);
				var c = 1.5 * _compliance * Hertz;
				var exponents = new double4(0.25, 0.5, 0.75, 1.5);
				var rate = math.sqrt(b) / (1 + c * math.sqrt(b));
				double viscous;
				if (shortMove) {
					var u = 0.5 * (a + b);
					mean = Powers(u);
					slope = mean * exponents * (0.5 / (u * (1 + c * math.sqrt(u))));
					viscous = rate * delta;
				} else {
					var left = a * Powers(a);
					var right = b * Powers(b);
					mean = ((right - left) / (1 + exponents) +
						c * (math.sqrt(b) * right - math.sqrt(a) * left) / (1.5 + exponents)) / delta;
					slope = (Powers(b) - mean) / delta;
					viscous = (2.0 / 3) * (right.y - left.y);
				}
				if (_across > 1e-12) {
					var t = ShearUnit * _across;
					if (shortMove) {
						var factor = 1 / (1 + t * mean.y);
						mean.y *= factor;
						slope.y *= factor * factor;
					} else {
						mean.y = (ShearIntegral(b, t, c) - ShearIntegral(a, t, c)) / delta;
						slope.y = (math.sqrt(b) / (1 + t * math.sqrt(b)) - mean.y) / delta;
					}
					mean.x = math.sqrt(math.max(0, mean.y));
					slope.x = mean.x > 0 ? 0.5 * slope.y / mean.x : 0;
				}
				var force = elastic + (1.5 * _alpha * elastic * delta + _gamma * viscous) / h;
				if (force <= 0) return 0;
				dn = k + (1.5 * _alpha * (elastic + k * delta) + _gamma * rate) / h;
				return force;
			}
			var pa = math.max(0, start);
			var pb = math.max(0, end);
			if (pa + pb > 0 && math.abs(delta) >= 1e-5 * (pa + pb) && !initial.Ready) initial = new Start(in this, start);
			mean = PatchMeans(in initial, start, end, out slope);
			var kk = _gamma;
			var loss = _loss * sqrtMass;
			var damping = 1.5 * _alpha * elastic + kk * mean.y + loss * mean.x;
			var n = elastic + damping * delta / h;
			if (n <= 0) return 0;
			dn = k + (damping + delta * (1.5 * _alpha * k + kk * slope.y + loss * slope.x)) / h;
			return n;
		}
	}

	internal struct UnifiedLoad
	{
		internal double Normal, Slope, Radius, RadiusSlope, Rolling, RollingSlope;
		internal double4 Mean, MeanSlope;
	}
}
