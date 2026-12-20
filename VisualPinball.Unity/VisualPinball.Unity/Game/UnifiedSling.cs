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
	// hitsling.cpp's single-winding plate, reduced to the displacement of
	// its centre. The lever reflects the pivot inertia onto the plunger axis.
	internal struct UnifiedSling
	{
		private const double Arm = 0.0508, Bobbin = 0.0353;
		internal const double Gap = 0.0047625;
		private const double Travel = 2 * Arm * 0.17364817766693033; // sin(20 degrees / 2)
		private const double Offset = 0.3, B = (15.77 - 5.26) * Offset * (1 + Offset);
		private const double A = 15.77 - B / Offset;
		internal const double InverseMass = 1 / (0.0413355 + 2 * 1.383e-5 / (Arm * Arm));
		internal int ColliderId;
		internal bool Kinematic;
		internal double Position, Velocity;
		internal double Compression;
		internal int BallId;
		private double _current, _remaining, _startSpeed;
		private bool _closed;
		internal bool Closed => _closed;
		internal bool Active => Position > 0 || _remaining > 0 || _current > 1e-8;

		internal bool Switch(double compression, bool disabled)
		{
			if (disabled) _remaining = 0;
			var closed = compression >= 0.00079375;
			var fire = !disabled && closed && !_closed && _remaining <= 0;
			_closed = closed;
			if (fire) _remaining = 0.1;
			return fire;
		}

		// Transverse stiffness T(1/a + 1/b) of a stretched span. VPE's
		// sling line provides its endpoints, but no ring circumference. Use
		// the midpoint of CordRing's automatic tension range (35 to 60 N).
		internal static void BandLoad(double span, double weight, double start, double end, double h,
			out double force, out double slope)
		{
			var k = 4 * 47.5 / math.max(0.003, span * weight);
			var mid = math.max(0, 0.5 * (start + end));
			var loss = 1.5 * 0.09 / h;
			var factor = 1 + loss * (end - start);
			force = math.max(0, k * mid * factor);
			slope = force > 0 ? k * (0.5 * factor + mid * loss) : 0;
		}

		internal void Drive(double h)
		{
			_startSpeed = Velocity;
			if (!Active) return;
			var dx = math.clamp(Velocity * h, -Position, Travel - Position);
			var force = Coil(Travel - Position, dx, _remaining > 0, ref _current, h);
			_remaining = math.max(0, _remaining - h);
			Velocity += h * InverseMass * (force - 0.3 - 61.9 * Position - 0.001 * Velocity / (Arm * Arm));
		}

		// AE-23-800 winding, shared with the bumper ring.
		internal static double Coil(double gap, double dx, bool powered, ref double current, double h)
		{
			var from = gap / Bobbin + Offset;
			var to = from - dx / Bobbin;
			var inductance = (A + 0.5 * B * (1 / from + 1 / to)) * 0.001;
			var chord = B / (35.3 * from * to);
			return UnifiedFlipper.OverLoop(3.769, chord, inductance, dx, powered ? 28 : 0, ref current, h);
		}

		internal void Advance(double h)
		{
			Position += 0.5 * h * (_startSpeed + Velocity);
			if (Position <= 0) {
				Position = 0;
				Velocity = math.max(0, Velocity);
			} else if (Position >= Travel) {
				Position = Travel;
				Velocity = math.min(0, Velocity);
			}
		}
	}
}
