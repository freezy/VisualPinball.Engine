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
	// BodyPart::PinStep. The accepted displacement carries the force in
	// the bearing patch. Trial iterations never change the previous state.
	internal struct UnifiedPin
	{
		internal double Stiffness, Stretch;
		[System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.U1)]
		internal bool Sliding;

		internal double Evaluate(double move, double h, double load, out UnifiedPin accepted, out double tangent,
			double mass = UnifiedPlunger.RodMass, double pivot = 0, double mu = 0.2)
		{
			accepted = default;
			tangent = 0;
			if (load <= 0) return 0;
			var k = 8 * 23.8e9 * math.pow(3 * load * (pivot > 0 ? pivot : UnifiedPlunger.TipRadius) / (4 * 115e9), 1.0 / 3);
			if (pivot > 0) k *= pivot * pivot;
			return Spring(move, h, k, mass, pivot > 0 ? mu * pivot * load : 1.5 + mu * load, out accepted, out tangent);
		}

		internal double Spring(double move, double h, double k, double mass, double limit,
			out UnifiedPin accepted, out double tangent)
		{
			accepted = default;
			var start = Stretch * math.min(1, Stiffness / k);
			var drag = 0.4 * math.sqrt(k * mass);
			if (Sliding) limit *= 0.85;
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
}
