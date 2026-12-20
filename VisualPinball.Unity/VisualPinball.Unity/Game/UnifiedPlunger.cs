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
using static VisualPinball.Unity.UnifiedContactLaw;

namespace VisualPinball.Unity
{
	// PlungerRod::Settings and Derive (plungerrod.h). Hand and sensor input
	// stay with VPE. From release the two springs and the ball drive the rod.
	internal static class UnifiedPlunger
	{
		internal const double TipRadius = 0.0047625;
		private const double Wire = 0.001, Diameter = 0.011, Coils = 24.5;
		private const double SpringMass = (Coils + 8) * math.PI * Diameter * (0.25 * math.PI * Wire * Wire) * 7850;
		internal const double RodMass = 0.125 + SpringMass / 3;
		private const double MainRate = 79.3e9 * Wire * Wire * Wire * Wire / (8 * Diameter * Diameter * Diameter * Coils);
		private const double OuterRate = 9400, Preload = 0.1524 - 0.0933;
		private const double OuterRest = MainRate * Preload / OuterRate;
		private const double ForwardStop = -(0.01905 - 0.0085 - OuterRest);
		private const double Drag = 1, SleeveRub = 1.5, BoreFriction = 0.2;

		internal static bool Released(in PlungerState rod) => !rod.Static.IsAutoPlunger && rod.Movement.FireTimer > 0;

		// PlungerRod::StoredChord. Integrate the outer spring only over
		// the part of the step where it touches the housing.
		internal static double StoredChord(double x, double dx, out double slope)
		{
			var chord = MainRate * (Preload + x + 0.5 * dx);
			slope = 0.5 * MainRate;
			var a = OuterRest - x;
			var b = a - dx;
			if (a >= 0 && b >= 0) {
				slope += 0.5 * OuterRate;
				return chord - 0.5 * OuterRate * (a + b);
			}
			if (a <= 0 && b <= 0) return chord;
			a = math.max(a, 0);
			b = math.max(b, 0);
			var outer = 0.5 * OuterRate * (b * b - a * a) / dx;
			slope += (-OuterRate * b - outer) / dx;
			return chord + outer;
		}

		// BodyPart::PinStep. The accepted displacement carries the force in
		// the bearing patch. Trial iterations never change the previous state.
		internal struct Pin
		{
			internal double Stiffness, Stretch;
			internal bool Sliding;

			internal double Evaluate(double move, double h, double load, out Pin accepted, out double tangent)
			{
				accepted = default;
				tangent = 0;
				if (load <= 0) return 0;
				var k = 8 * 23.8e9 * math.pow(3 * load * TipRadius / (4 * 115e9), 1.0 / 3);
				var start = Stretch * math.min(1, Stiffness / k);
				var drag = 0.4 * math.sqrt(k * RodMass);
				var limit = (SleeveRub + BoreFriction * load) * (Sliding ? 0.85 : 1);
				var slope = 0.5 * k + drag / h;
				var trial = -k * start - slope * move;
				var force = math.clamp(trial, -limit, limit);
				accepted.Stiffness = k;
				accepted.Sliding = trial != force;
				accepted.Stretch = start + (accepted.Sliding ? (-force - k * start) / slope : move);
				tangent = accepted.Sliding ? 0 : slope;
				return force;
			}
		}

		internal struct Step
		{
			internal bool Active;
			private double _x, _v;
			private double3 _weight;
			private Pin _pin;
			internal Pin Accepted;

			internal Step(in PlungerState rod, float3 gravity)
			{
				Active = true;
				var rest = rod.Static.FrameEnd + rod.Static.FrameLen * rod.Static.RestPosition;
				_x = (rod.Movement.Position - rest) * Length;
				_v = rod.Movement.Speed * Speed;
				_weight = (double3)gravity * (RodMass * Speed / 0.01);
				_pin = rod.Movement.Bore;
				Accepted = default;
			}

			// Additional momentum beyond the diagonal mass row. The axial
			// ball impulse is in the contact row. Only side thrust loads the bore.
			internal double Evaluate(double next, double h, double3 reaction, out double tangent)
			{
				var mid = 0.5 * (_v + next);
				var dx = mid * h;
				var chord = StoredChord(_x, dx, out var slope);
				var load = math.length((_weight + reaction).xz);
				var friction = _pin.Evaluate(dx, h, load, out Accepted, out var pinSlope);
				tangent = 0.5 * h * (Drag + (slope + pinSlope) * h);
				return h * (_weight.y - chord - Drag * mid + friction);
			}
		}

		internal static void Drive(ref PlungerState rod, float3 gravity, double h)
		{
			var step = new Step(in rod, gravity);
			ref var m = ref rod.Movement;
			m.StartSpeed = m.Speed;
			var start = m.Speed * Speed;
			var next = start;
			for (var i = 0; i < 8; i++) {
				var impulse = step.Evaluate(next, h, default, out var tangent);
				var residual = RodMass * (start - next) + impulse;
				if (math.abs(residual) < 1e-12) break;
				next += residual / (RodMass + tangent);
			}
			m.Bore = step.Accepted;
			m.Speed = (float)(next / Speed);
		}

		// BodyStopPlace::Setup for the default steel spring stops (e = 0.5
		// at 0.1 m/s). Both ends have the same dimensionless KK response.
		private static readonly double[] Restitution = {
				0.822337983147, 0.785526962833, 0.742918744594, 0.694417323846,
				0.640286641918, 0.581243763809, 0.518506339405, 0.453761795895,
				0.389037946470, 0.326482603790, 0.268094482078, 0.215470860048
		};

		internal static void LimitStep(in PlungerState rod, ref float dt)
		{
			var speed = rod.Movement.Speed;
			if (speed == 0) return;
			var rest = rod.Static.FrameEnd + rod.Static.FrameLen * rod.Static.RestPosition;
			var stop = speed < 0 ? math.max(rod.Static.FrameEnd, rest + (float)(ForwardStop / Length))
				: math.min(rod.Static.FrameStart, rest + (float)((0.0933 - (Coils + 8) * Wire) / Length));
			var arrival = (stop - rod.Movement.Position) / speed;
			if (arrival > 0) dt = math.min(dt, math.max(0.000001f, arrival));
		}

		internal static void ApplyStops(ref PlungerMovementState motion, in PlungerStaticState rod, float dt)
		{
			var rest = rod.FrameEnd + rod.FrameLen * rod.RestPosition;
			var lower = math.max(rod.FrameEnd, rest + (float)(ForwardStop / Length));
			var upper = math.min(rod.FrameStart, rest + (float)((0.0933 - (Coils + 8) * Wire) / Length));
			var speed = motion.Speed;
			if (speed == 0 || dt <= 0) return;
			var stop = speed < 0 ? lower : upper;
			var over = motion.Position - stop;
			if (over * speed < 0) return;
			var u = math.clamp(math.log(math.max(1, math.abs(speed) * Speed * 1e4)) / math.log(3.0), 0, 11);
			var i = math.min((int)u, 10);
			var e = (float)math.lerp(Restitution[i], Restitution[i + 1], u - i);
			// Integrate only the unused fraction of this step away from the stop.
			motion.Position = stop - e * math.clamp(over, -math.abs(speed) * dt, math.abs(speed) * dt);
			motion.Speed = -e * speed;
		}
	}
}
