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

namespace VisualPinball.Unity
{
	// SlingSettings and CordFixed::PlateDef. The crank and connecting rod
	// drive a finite plate. Positive displacement pushes the cord outward.
	internal struct UnifiedSling
	{
		internal const double Arm = 0.0508, Gap = 0.0047625;
		private const double Link = 0.01905, Bobbin = 0.0353, Stop = math.PI / 9;
		internal const double InvBobbin = 1.0 / Bobbin, Offset = 0.3;
		private const double Pivot = 0.00635;
		private const double B = (15.77 - 5.26) * Offset * (1 + Offset);
		private const double A = 15.77 - B / Offset;
		private const double BOver353 = B / 35.3;
		private const double DampingCoeff = 0.05 / (2 * math.PI * 20);
		private const double XRest = Link + Arm * 0.17364817766693033;
		private const double XStop = 2 * Link - XRest;
		private const double SinHalfStop = 0.17364817766693033, CosHalfStop = 0.984807753012208;
		private const double LeverEnd = Arm * CosHalfStop;
		private const double IEnd = 2 * 1.383e-5 + 0.0413355 * LeverEnd * LeverEnd;
		private const double InvIEnd = 1.0 / IEnd;
		private const double GapRest = XRest - XStop;
		private const double FromRest = GapRest * InvBobbin + Offset, InvFromRest = 1.0 / FromRest;
		private const double InvFromStop = 1.0 / Offset;
		private const double InductanceStop = 15.77e-3;
		private const double ChordStop = BOver353 * InvFromStop * InvFromStop;
		private const double InductanceRest = (A + B * InvFromRest) * 0.001;
		private const double ChordRest = BOver353 * InvFromRest * InvFromRest;
		internal int ColliderId, BallId, Guide; // one-based cord collider, zero for standalone lines
		internal int RubberId;
		internal bool WallProxy, Actuator;
		internal bool Kinematic, Closed, Command;
		internal double Pulse;
		internal float Voltage;
		internal double Compression, Angle, Rate, Current;
		// Geometry fields below are cached by Configure(); only mutate via Configure() or FitTravel().
		internal double Span, Radius, Tension, EA, HalfSqrtEAOverT, Rest, Height;
		internal double2 Corners, Posts;
		private double _remaining;
		private double _sinLRest, _cosLRest, _posRest, _armRest, _loadRest;
		private double _sinLStop, _cosLStop, _posStop, _armStop, _lStop, _gradStop, _loadStop;
		private bool _hasCache;
		internal bool Active => Angle > 0 || Command || _remaining > 0 || Current > 1e-8;
		internal bool Seated => Rate == 0 && (Angle == 0 || Angle == Stop);
		internal bool Blocked(double impulse) => Angle == 0 ? impulse < 0 : impulse > 0;
		internal double Stiffness => (EA + Tension) / Span;
		internal double Edge => Radius + 0.001;
		internal double Position => Lift(Angle, out _);
		internal double Inertia => Kinematics(Angle, out _, out _);

		internal void Configure(double span, double centre, double radius, double2 posts, double tension,
			double gap = Gap, double height = Arm)
		{
			Span = span;
			Pulse = 0.1;
			Voltage = 28;
			Radius = radius;
			Posts = posts;
			Height = height;
			Tension = tension;
			EA = 2e6 * math.PI * radius * radius;
			var half = math.min(0.0127, span * 0.25);
			centre = math.clamp(centre, half, span - half);
			Corners = new double2(centre - half, centre + half);
			// Invert the face height at rest, including the section radius.
			var a = Pivot + radius;
			var b = a - gap;
			Rest = math.atan2(b, height) - math.asin(math.clamp(a / math.sqrt(b * b + height * height), -1, 1));
			HalfSqrtEAOverT = 0.5 * math.sqrt(EA / Tension);
			_hasCache = false;
			math.sincos(Rest, out _sinLRest, out _cosLRest);
			_posRest = LiftFromSinCos(_sinLRest, _cosLRest, out _armRest);
			_loadRest = 0.3 * LeverEnd;
			if (_posRest > 0) {
				var lRest = Extension(_posRest, out var gRest);
				_loadRest += (Tension + Stiffness * lRest) * gRest * _armRest;
			}
			math.sincos(Stop + Rest, out _sinLStop, out _cosLStop);
			_posStop = LiftFromSinCos(_sinLStop, _cosLStop, out _armStop);
			_lStop = _posStop > 0 ? Extension(_posStop, out _gradStop) : 0;
			_loadStop = (0.3 + 61.9 * GapRest) * LeverEnd;
			if (_posStop > 0) _loadStop += (Tension + Stiffness * _lStop) * _gradStop * _armStop;
			_hasCache = true;
		}

		internal bool FitTravel(double gap, double travel)
		{
			// The authored tip travel refers to the full end-stop stroke.
			// Fit the contact height without changing the coil linkage.
			var lo = math.sqrt(math.max(0, gap * (2 * (Pivot + Radius) - gap)));
			var hi = math.max(lo, 4 * travel);
			for (var i = 0; i < 32; i++) {
				Configure(Span, math.csum(Corners) * 0.5, Radius, Posts, Tension, gap, (lo + hi) * 0.5);
				if (Lift(Stop, out _) + gap < travel) lo = Height;
				else hi = Height;
			}
			return math.abs(Lift(Stop, out _) + gap - travel) < 1e-8 && math.abs(Position + gap) < 1e-8;
		}

		internal bool Switch(double compression, bool disabled)
		{
			if (disabled) _remaining = 0;
			var closed = compression >= 0.00079375;
			var fire = !disabled && closed && !Closed && _remaining <= 0;
			Closed = closed;
			if (fire) _remaining = Pulse;
			return fire;
		}

		private static void SinCosDelta(double sin0, double cos0, double dq, out double sin, out double cos)
		{
			var dq2 = dq * dq;
			var dSin = dq * (1.0 - dq2 * (1.0 / 6.0 - dq2 * (1.0 / 120.0 - dq2 * (1.0 / 5040.0))));
			var dCos = 1.0 - dq2 * (0.5 - dq2 * (1.0 / 24.0 - dq2 * (1.0 / 720.0 - dq2 * (1.0 / 40320.0))));
			sin = sin0 * dCos + cos0 * dSin;
			cos = cos0 * dCos - sin0 * dSin;
		}

		internal double Lift(double angle, out double lever)
		{
			if (_hasCache) {
				if (angle == 0) {
					lever = _armRest;
					return _posRest;
				}
				if (angle == Stop) {
					lever = _armStop;
					return _posStop;
				}
			}
			math.sincos(angle + Rest, out var sn, out var cs);
			return LiftFromSinCos(sn, cs, out lever);
		}

		private double LiftFromSinCos(double sn, double cs, out double lever)
		{
			var a = Pivot + Radius;
			var invCs = 1.0 / cs;
			lever = (a * sn + Height) * (invCs * invCs);
			return (a + Height * sn) * invCs - a;
		}

		private static double Kinematics(double angle, out double x, out double lever)
		{
			math.sincos(angle - 0.5 * Stop, out var sn, out var cs);
			return KinematicsFromSinCos(sn, cs, out x, out lever);
		}

		private static double KinematicsFromSinCos(double sn, double cs, out double x, out double lever)
		{
			var b = Arm * (CosHalfStop - cs);
			var root = math.sqrt(math.max(1e-12, Link * Link - b * b));
			x = root - Arm * sn;
			lever = Arm * (cs + b * sn / root);
			return 2 * 1.383e-5 + 0.0413355 * lever * lever;
		}

		// AE-23-800 winding, shared with the bumper ring.
		internal static double Coil(double gap, double dx, bool powered, ref double current, double h, double voltage = 28)
		{
			if (!powered && current == 0) return 0;
			var from = gap * InvBobbin + Offset;
			return CoilPrepared(from, 1.0 / from, dx, powered, ref current, h, voltage);
		}

		internal static double CoilPrepared(double from, double invFrom, double dx, bool powered, ref double current, double h, double voltage)
		{
			if (!powered && current == 0) return 0;
			var invTo = dx == 0 ? invFrom : 1.0 / (from - dx * InvBobbin);
			var inductance = (A + 0.5 * B * (invFrom + invTo)) * 0.001;
			var chord = BOver353 * invFrom * invTo;
			return UnifiedFlipper.OverLoop(3.769, chord, inductance, dx, powered ? voltage : 0, ref current, h);
		}

		// As the plate lifts a free band, both edges pick up load. The
		// straight runs leave their posts on the notch side of the wrap.
		internal double Extension(double y, out double gradient)
		{
			gradient = 0;
			if (y <= 0) return 0;
			if (_hasCache && y == _posStop) {
				gradient = _gradStop;
				return _lStop;
			}
			var l = 0.0;
			var edge = Edge;
			var edgeSq = edge * edge;
			for (var i = 0; i < 2; i++) {
				var x = i == 0 ? Corners.x : Span - Corners.y;
				var z = y - edge;
				var r2 = x * x + z * z;
				var s2 = r2 - edgeSq;
				if (s2 > 0 && x > 0) {
					var s = math.sqrt(s2);
					var invR2 = 1.0 / r2;
					var sinB = (z * s + x * edge) * invR2;
					var cosB = (x * s - z * edge) * invR2;
					var beta = math.atan2(sinB, cosB);
					l += s + edge * beta - x;
					gradient += sinB;
				} else {
					var s = math.sqrt(math.max(0, s2));
					var beta = math.atan2(z, x) + math.atan2(edge, s);
					l += s + edge * beta - x;
					gradient += math.sin(beta);
				}
			}
			return l;
		}

		internal struct Trial
		{
			internal double Angle, Rate, Current;
		}

		private struct StepBasis
		{
			internal double I0, InvI0, X0, Lever0, SinK0, CosK0;
			internal double Pos0, Arm0, SinL0, CosL0, L0, Grad0;
			internal double Gap0, From0, InvFrom0;
		}

		private StepBasis PrepareBasis(bool needBand)
		{
			StepBasis basis;
			if (Angle == 0) {
				basis = new StepBasis {
					I0 = IEnd, InvI0 = InvIEnd, X0 = XRest, Lever0 = LeverEnd,
					SinK0 = -SinHalfStop, CosK0 = CosHalfStop,
					Gap0 = GapRest, From0 = FromRest, InvFrom0 = InvFromRest
				};
				if (needBand && _hasCache) {
					basis.SinL0 = _sinLRest;
					basis.CosL0 = _cosLRest;
					basis.Pos0 = _posRest;
					basis.Arm0 = _armRest;
					basis.L0 = _posRest > 0 ? Extension(_posRest, out basis.Grad0) : 0;
					return basis;
				}
			} else if (Angle == Stop) {
				basis = new StepBasis {
					I0 = IEnd, InvI0 = InvIEnd, X0 = XStop, Lever0 = LeverEnd,
					SinK0 = SinHalfStop, CosK0 = CosHalfStop,
					Gap0 = 0, From0 = Offset, InvFrom0 = InvFromStop
				};
				if (needBand && _hasCache) {
					basis.SinL0 = _sinLStop;
					basis.CosL0 = _cosLStop;
					basis.Pos0 = _posStop;
					basis.Arm0 = _armStop;
					basis.L0 = _lStop;
					basis.Grad0 = _gradStop;
					return basis;
				}
			} else {
				math.sincos(Angle - 0.5 * Stop, out var snK, out var csK);
				var i0 = KinematicsFromSinCos(snK, csK, out var x0, out var lever0);
				var gap0 = math.max(0, x0 - XStop);
				var from0 = gap0 * InvBobbin + Offset;
				basis = new StepBasis {
					I0 = i0, InvI0 = 1.0 / i0, X0 = x0, Lever0 = lever0, SinK0 = snK, CosK0 = csK,
					Gap0 = gap0, From0 = from0, InvFrom0 = 1.0 / from0
				};
			}
			if (needBand) {
				math.sincos(Angle + Rest, out var snL, out var csL);
				basis.SinL0 = snL;
				basis.CosL0 = csL;
				basis.Pos0 = LiftFromSinCos(snL, csL, out basis.Arm0);
				basis.L0 = basis.Pos0 > 0 ? Extension(basis.Pos0, out basis.Grad0) : 0;
			}
			return basis;
		}

		// The Newton coordinate is twice the mean rate less the start
		// rate. MeanInertia recovers the actual end momentum and rate.
		internal double Evaluate(double end, double h, bool routed, out Trial trial, out double slope)
		{
			var basis = PrepareBasis(!routed);
			return EvaluateCore(in basis, end, h, 1.0 / h, routed, out trial, out slope,
				out _, out _, out _, out _, out _, out _, out _, out _, out _);
		}

		private double EvaluateCore(in StepBasis basis, double end, double h, double invH, bool routed,
			out Trial trial, out double slope,
			out double endI, out double endX, out double endLever, out double endSinK, out double endCosK,
			out double endPos, out double endArm, out double endSinL, out double endCosL)
		{
			var dq = 0.5 * h * (Rate + end);
			var q1 = Angle + dq;
			var i0 = basis.I0;
			var x0 = basis.X0;
			var lever = basis.Lever0;
			double i1, x1;
			if (dq == 0) {
				i1 = i0;
				x1 = x0;
				endLever = lever;
				endSinK = basis.SinK0;
				endCosK = basis.CosK0;
			} else {
				if (math.abs(dq) <= 0.05) SinCosDelta(basis.SinK0, basis.CosK0, dq, out endSinK, out endCosK);
				else math.sincos(q1 - 0.5 * Stop, out endSinK, out endCosK);
				i1 = KinematicsFromSinCos(endSinK, endCosK, out x1, out endLever);
			}
			endI = i1;
			endX = x1;
			var invI1 = dq == 0 ? basis.InvI0 : 1.0 / i1;
			var mean = dq == 0 ? i0 : 2 * i0 * i1 / (i0 + i1);
			var p0 = i0 * Rate;
			var p1 = mean * (Rate + end) - p0;
			var dx = x0 - x1;
			trial = new Trial { Angle = q1, Rate = p1 * invI1, Current = Current };
			var coil = CoilPrepared(basis.From0, basis.InvFrom0, math.min(dx, basis.Gap0),
				Command || _remaining > 0, ref trial.Current, h, Voltage);
			var hasDq = math.abs(dq) > 1e-10;
			var invDq = hasDq ? 1.0 / dq : 0;
			var moment = (coil - 0.3 - 61.9 * (XRest - 0.5 * (x0 + x1))) * (hasDq ? dx * invDq : lever);
			if (hasDq) moment -= 0.25 * (p0 * p0 + p1 * p1) * (invI1 - basis.InvI0) * invDq;
			endPos = basis.Pos0;
			endArm = basis.Arm0;
			endSinL = basis.SinL0;
			endCosL = basis.CosL0;
			if (!routed) {
				var a = basis.Pos0;
				double b, arm;
				if (dq == 0) {
					b = a;
					arm = basis.Arm0;
				} else {
					if (math.abs(dq) <= 0.05) SinCosDelta(basis.SinL0, basis.CosL0, dq, out endSinL, out endCosL);
					else math.sincos(q1 + Rest, out endSinL, out endCosL);
					b = LiftFromSinCos(endSinL, endCosL, out arm);
					endPos = b;
					endArm = arm;
				}
				if (a > 0 || b > 0) {
					var l0 = basis.L0;
					double l1, grad;
					if (dq == 0) {
						l1 = l0;
						grad = basis.Grad0;
					} else {
						l1 = Extension(b, out grad);
					}
					var tension = Tension + Stiffness * (0.5 * (l0 + l1) + DampingCoeff * (l1 - l0) * invH);
					moment -= tension * (hasDq ? (l1 - l0) * invDq : grad * arm);
				}
			}
			slope = mean + 0.5 * h * (0.001 + h * 0.5 * 61.9 * lever * lever);
			return p0 - p1 + h * moment - 0.001 * dq;
		}

		internal void Accept(in Trial trial, double h)
		{
			Angle = math.clamp(trial.Angle, 0, Stop);
			Rate = Angle > 0 && Angle < Stop ? trial.Rate : 0;
			Current = trial.Current;
			_remaining = math.max(0, _remaining - h);
			if (_remaining < 1e-8) _remaining = 0;
		}

		internal void Free(double h) => FreeSpan(h, 1);

		internal void FreeSpan(double totalH, int steps)
		{
			if (!Active || totalH <= 0 || steps <= 0) return;
			// Fast path: seated against a stop with constant power state over totalH.
			if (_hasCache && Rate == 0 && (Angle == 0 || Angle == Stop)) {
				var atStop = Angle == Stop;
				var powered = Command || _remaining > 0;
				var constantPower = Command || !powered || _remaining >= totalH;
				if (constantPower) {
					var cStart = Current;
					var cEnd = Current;
					var chord0 = atStop ? ChordStop : ChordRest;
					var ind0 = atStop ? InductanceStop : InductanceRest;
					double coilTotal;
					if (!powered && cStart == 0) {
						coilTotal = 0;
					} else if (powered && math.abs(cStart - Voltage / 3.769) < 1e-12) {
						cEnd = Voltage / 3.769;
						coilTotal = 0.5 * chord0 * cEnd * cEnd;
					} else {
						coilTotal = UnifiedFlipper.OverLoop(3.769, chord0, ind0, 0, powered ? Voltage : 0, ref cEnd, totalH);
					}
					var load = atStop ? _loadStop : _loadRest;
					// Check pinning at both the step-average coil force and the weaker endpoint current.
					var cMin = math.min(cStart, cEnd);
					var cMax = math.max(cStart, cEnd);
					var fMin = 0.5 * chord0 * cMin * cMin;
					var fMax = 0.5 * chord0 * cMax * cMax;
					var pinned = atStop
						? (coilTotal * LeverEnd > load && fMin * LeverEnd > load)
						: (coilTotal * LeverEnd < load && fMax * LeverEnd < load);
					if (pinned) {
						Current = cEnd;
						_remaining = math.max(0, _remaining - totalH);
						if (_remaining < 1e-8) _remaining = 0;
						return;
					}
				}
			}
			var h = totalH / steps;
			var invH = 1.0 / h;
			var stepBasis = PrepareBasis(true);
			for (var k = 0; k < steps; k++) {
				if (!Active) return;
				var end = Rate;
				Trial trial = default;
				double endI = stepBasis.I0, endX = stepBasis.X0, endLever = stepBasis.Lever0;
				double endSinK = stepBasis.SinK0, endCosK = stepBasis.CosK0;
				double endPos = stepBasis.Pos0, endArm = stepBasis.Arm0;
				double endSinL = stepBasis.SinL0, endCosL = stepBasis.CosL0;
				for (var i = 0; i < 12; i++) {
					var r = EvaluateCore(in stepBasis, end, h, invH, false, out trial, out var slope,
						out endI, out endX, out endLever, out endSinK, out endCosK,
						out endPos, out endArm, out endSinL, out endCosL);
					if (math.abs(r) < 1e-14 || i == 11 || Rate == 0 && (Angle == 0 && r < 0 || Angle == Stop && r > 0)) {
						break;
					}
					end += r / slope;
				}
				var clamped = trial.Angle < 0 || trial.Angle > Stop;
				Accept(in trial, h);
				if (k + 1 < steps) {
					if (clamped) {
						stepBasis = PrepareBasis(true);
					} else {
						var gap = math.max(0, endX - XStop);
						var from = gap * InvBobbin + Offset;
						stepBasis.I0 = endI;
						stepBasis.InvI0 = 1.0 / endI;
						stepBasis.X0 = endX;
						stepBasis.Lever0 = endLever;
						stepBasis.SinK0 = endSinK;
						stepBasis.CosK0 = endCosK;
						stepBasis.Gap0 = gap;
						stepBasis.From0 = from;
						stepBasis.InvFrom0 = 1.0 / from;
						stepBasis.Pos0 = endPos;
						stepBasis.Arm0 = endArm;
						stepBasis.SinL0 = endSinL;
						stepBasis.CosL0 = endCosL;
						stepBasis.L0 = endPos > 0 ? Extension(endPos, out stepBasis.Grad0) : 0;
					}
				}
			}
		}
	}
}
