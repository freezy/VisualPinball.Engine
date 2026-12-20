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

		internal static double Drive(ref PlungerState rod, float3 gravity, double h)
		{
			ref var m = ref rod.Movement;
			var rest = rod.Static.FrameEnd + rod.Static.FrameLen * rod.Static.RestPosition;
			var x = (m.Position - rest) * Length;
			var v = m.Speed * Speed;
			var g = (double3)gravity * (Speed / 0.01);
			var limit = SleeveRub + BoreFriction * RodMass * math.length(g.xz);
			// The free rate and tangent mass linearize the same midpoint
			// equation for the coupled ball/rod contact rows.
			m.StartSpeed = m.Speed;
			var next = v;
			var tangent = RodMass;
			for (var i = 0; i < 5; i++) {
				var mid = 0.5 * (v + next);
				var chord = StoredChord(x, mid * h, out var slope);
				var momentum = RodMass * v + (RodMass * g.y - chord - Drag * mid) * h;
				tangent = RodMass + 0.5 * h * (Drag + slope * h);
				if (math.abs(momentum) <= limit * h) {
					next = 0;
					break;
				}
				var residual = momentum - math.sign(momentum) * limit * h - RodMass * next;
				next += residual / tangent;
				if (math.abs(residual) < 1e-12) break;
			}
			var stop = math.max(ForwardStop, (rod.Static.FrameEnd - rest) * Length);
			if (x + 0.5 * (v + next) * h < stop && next < 0) {
				next = math.max(0, -0.5 * next);
			}
			m.Speed = (float)(next / Speed);
			return tangent;
		}
	}
}
