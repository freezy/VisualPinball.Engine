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
		private const double Pivot = 0.00635;
		private const double Offset = 0.3, B = (15.77 - 5.26) * Offset * (1 + Offset);
		private const double A = 15.77 - B / Offset;
		private const double XRest = Link + Arm * 0.17364817766693033;
		private const double XStop = 2 * Link - XRest;
		internal int ColliderId, BallId, Guide; // one-based cord collider, zero for standalone lines
		internal int RubberId;
		internal bool WallProxy, Actuator;
		internal bool Kinematic, Closed, Command;
		internal double Pulse;
		internal float Voltage;
		internal double Compression, Angle, Rate, Current;
		internal double Span, Radius, Tension, EA, Rest, Height;
		internal double2 Corners, Posts;
		private double _remaining;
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

		internal double Lift(double angle, out double lever)
		{
			math.sincos(angle + Rest, out var sn, out var cs);
			var a = Pivot + Radius;
			lever = (a * sn + Height) / (cs * cs);
			return (a + Height * sn) / cs - a;
		}

		private static double Kinematics(double angle, out double x, out double lever)
		{
			math.sincos(angle - 0.5 * Stop, out var sn, out var cs);
			var b = Arm * (0.984807753012208 - cs);
			var root = math.sqrt(math.max(1e-12, Link * Link - b * b));
			x = root - Arm * sn;
			lever = Arm * (cs + b * sn / root);
			return 2 * 1.383e-5 + 0.0413355 * lever * lever;
		}

		// AE-23-800 winding, shared with the bumper ring.
		internal static double Coil(double gap, double dx, bool powered, ref double current, double h, double voltage = 28)
		{
			var from = gap / Bobbin + Offset;
			var to = from - dx / Bobbin;
			var inductance = (A + 0.5 * B * (1 / from + 1 / to)) * 0.001;
			var chord = B / (35.3 * from * to);
			return UnifiedFlipper.OverLoop(3.769, chord, inductance, dx, powered ? voltage : 0, ref current, h);
		}

		// As the plate lifts a free band, both edges pick up load. The
		// straight runs leave their posts on the notch side of the wrap.
		internal double Extension(double y, out double gradient)
		{
			gradient = 0;
			if (y <= 0) return 0;
			var l = 0.0;
			for (var i = 0; i < 2; i++) {
				var x = i == 0 ? Corners.x : Span - Corners.y;
				var z = y - Edge;
				var s = math.sqrt(math.max(0, x * x + z * z - Edge * Edge));
				var beta = math.atan2(z, x) + math.atan2(Edge, s);
				l += s + Edge * beta - x;
				gradient += math.sin(beta);
			}
			return l;
		}

		internal struct Trial
		{
			internal double Angle, Rate, Current;
		}

		// The Newton coordinate is twice the mean rate less the start
		// rate. MeanInertia recovers the actual end momentum and rate.
		internal double Evaluate(double end, double h, bool routed, out Trial trial, out double slope)
		{
			var dq = 0.5 * h * (Rate + end);
			var q1 = Angle + dq;
			var i0 = Kinematics(Angle, out var x0, out var lever);
			var i1 = Kinematics(q1, out var x1, out _);
			var mean = 2 * i0 * i1 / (i0 + i1);
			var p0 = i0 * Rate;
			var p1 = mean * (Rate + end) - p0;
			var dx = x0 - x1;
			trial = new Trial { Angle = q1, Rate = p1 / i1, Current = Current };
			var coil = Coil(math.max(0, x0 - XStop), math.min(dx, x0 - XStop), Command || _remaining > 0, ref trial.Current, h, Voltage);
			var moment = (coil - 0.3 - 61.9 * (XRest - 0.5 * (x0 + x1))) * (math.abs(dq) > 1e-10 ? dx / dq : lever);
			if (math.abs(dq) > 1e-10) moment -= 0.25 * (p0 * p0 + p1 * p1) * (1 / i1 - 1 / i0) / dq;
			if (!routed) {
				var a = Position;
				var b = Lift(q1, out _);
				if (a > 0 || b > 0) {
					var l0 = Extension(a, out _);
					var l1 = Extension(b, out var grad);
					var tension = Tension + Stiffness * (0.5 * (l0 + l1) + 0.05 * (l1 - l0) / (2 * math.PI * 20 * h));
					Lift(q1, out var arm);
					moment -= tension * (math.abs(dq) > 1e-10 ? (l1 - l0) / dq : grad * arm);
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

		internal void Free(double h)
		{
			if (!Active) return;
			var end = Rate;
			for (var i = 0; i < 12; i++) {
				var r = Evaluate(end, h, false, out var trial, out var slope);
				if (math.abs(r) < 1e-14 || i == 11 || Rate == 0 && (Angle == 0 && r < 0 || Angle == Stop && r > 0)) {
					Accept(in trial, h);
					return;
				}
				end += r / slope;
			}
		}
	}
}
