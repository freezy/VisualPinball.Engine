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

		internal static void PrepareBase(double load, out double k, out double drag, out double limit,
			double mass = UnifiedPlunger.RodMass, double pivot = 0, double mu = 0.2)
		{
			k = 8 * 23.8e9 * math.pow(3 * load * (pivot > 0 ? pivot : UnifiedPlunger.TipRadius) / (4 * 115e9), 1.0 / 3);
			if (pivot > 0) k *= pivot * pivot;
			drag = 0.4 * math.sqrt(k * mass);
			limit = pivot > 0 ? mu * pivot * load : 1.5 + mu * load;
		}

		internal void StartAndLimit(double k, double baseLimit, out double start, out double limit)
		{
			start = Stretch * math.min(1, Stiffness / k);
			limit = Sliding ? baseLimit * 0.85 : baseLimit;
		}

		internal void Prepare(double load, out double k, out double drag, out double start, out double limit,
			double mass = UnifiedPlunger.RodMass, double pivot = 0, double mu = 0.2)
		{
			PrepareBase(load, out k, out drag, out var baseLimit, mass, pivot, mu);
			StartAndLimit(k, baseLimit, out start, out limit);
		}

		internal static double SpringPrepared(double move, double invH, double k, double drag, double start, double limit,
			out UnifiedPin accepted, out double tangent)
		{
			var slope = 0.5 * k + drag * invH;
			return SpringSlope(move, k, start, limit, slope, 1.0 / slope, out accepted, out tangent);
		}

		internal static double SpringSlope(double move, double k, double start, double limit, double slope, double invSlope,
			out UnifiedPin accepted, out double tangent)
		{
			accepted = default;
			var kStart = k * start;
			var trial = -kStart - slope * move;
			var force = math.clamp(trial, -limit, limit);
			accepted.Stiffness = k;
			accepted.Sliding = trial != force;
			accepted.Stretch = start + (accepted.Sliding ? (-force - kStart) * invSlope : move);
			tangent = accepted.Sliding ? 0 : slope;
			return force;
		}

		internal double Evaluate(double move, double h, double load, out UnifiedPin accepted, out double tangent,
			double mass = UnifiedPlunger.RodMass, double pivot = 0, double mu = 0.2)
		{
			accepted = default;
			tangent = 0;
			if (load <= 0) return 0;
			Prepare(load, out var k, out var drag, out var start, out var limit, mass, pivot, mu);
			return SpringPrepared(move, 1.0 / h, k, drag, start, limit, out accepted, out tangent);
		}

		internal double Spring(double move, double h, double k, double mass, double limit,
			out UnifiedPin accepted, out double tangent)
		{
			var start = Stretch * math.min(1, Stiffness / k);
			var drag = 0.4 * math.sqrt(k * mass);
			if (Sliding) limit *= 0.85;
			return SpringPrepared(move, 1.0 / h, k, drag, start, limit, out accepted, out tangent);
		}
	}
}
