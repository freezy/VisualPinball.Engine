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
		private const double Drag = 1;

		private const double AutoStroke = 0.027, AutoMass = 0.08, AutoReturnRate = 100;
		private const double InvSpeed = 1.0 / Speed;
		private const double InvLog3 = 0.9102392266268373; // 1 / ln(3)
		internal static bool Released(in PlungerState rod) => rod.Movement.FireTimer > 0;

		internal static void Release(ref PlungerState rod)
		{
			ref var motion = ref rod.Movement;
			motion.Speed = 0;
			motion.Bore = default;
			if (!rod.Static.IsAutoPlunger) return;
			// A fire command arrives with VP's pull-back position. The automatic
			// carriage starts at the authored cradle, with no spring pull-back.
			motion.Position = rod.Static.FrameEnd + rod.Static.FrameLen * rod.Static.RestPosition;
			motion.AutoPowered = true;
		}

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

		internal struct BoreCache
		{
			internal float3 Gravity;
			internal double3 Weight;
			internal double Load, K, Drag, Limit;
			internal bool Valid;

			internal void Update(float3 gravity)
			{
				if (Valid && math.all(gravity == Gravity)) return;
				Valid = true;
				Gravity = gravity;
				Weight = (double3)gravity * (RodMass * Speed / 0.01);
				Load = math.length(Weight.xz);
				if (Load > 0) {
					UnifiedPin.PrepareBase(Load, out K, out Drag, out Limit);
				} else {
					K = Drag = Limit = 0;
				}
			}
		}

		internal struct Step
		{
			internal double Mass;
			internal bool Active => Mass > 0;
			private double _force;
			private double _x, _v;
			private double3 _weight;
			private UnifiedPin _pin;
			private double _pinLoad, _pinK, _pinDrag, _pinStart, _pinLimit;
			internal UnifiedPin Accepted;

			internal Step(in PlungerState rod, float3 gravity, double energy = 1)
				: this(in rod, gravity, energy, default) { }

			internal Step(in PlungerState rod, float3 gravity, double energy, in BoreCache bore)
			{
				Mass = rod.Static.IsAutoPlunger ? AutoMass : RodMass;
				_force = rod.Movement.AutoPowered ? energy / AutoStroke : 0;
				var rest = rod.Static.FrameEnd + rod.Static.FrameLen * rod.Static.RestPosition;
				_x = (rod.Movement.Position - rest) * Length;
				_v = rod.Movement.Speed * Speed;
				_weight = (double3)gravity * (Mass * Speed / 0.01);
				_pin = rod.Movement.Bore;
				if (Mass == RodMass && bore.Valid && bore.Load > 0 && math.all(gravity == bore.Gravity)) {
					_pinLoad = bore.Load;
					_pinK = bore.K;
					_pinDrag = bore.Drag;
					_pin.StartAndLimit(bore.K, bore.Limit, out _pinStart, out _pinLimit);
				} else {
					_pinLoad = -1;
					_pinK = _pinDrag = _pinStart = _pinLimit = 0;
				}
				Accepted = default;
			}

			// Additional momentum beyond the diagonal mass row. The axial
			// ball impulse is in the contact row. Only side thrust loads the bore.
			internal double Evaluate(double next, double h, double3 reaction, out double tangent)
			{
				var mid = 0.5 * (_v + next);
				var dx = mid * h;
				if (Mass == AutoMass) {
					// AutoPlunger::Part. The local y axis points away from the ball.
					// Constant force supplies the configured work over 27 mm.
					tangent = 0.25 * h * h * AutoReturnRate;
					return h * (_weight.y + 1 - AutoReturnRate * (_x + 0.5 * dx) - _force);
				}
				var chord = StoredChord(_x, dx, out var slope);
				var load = math.length((_weight + reaction).xz);
				double friction, pinSlope;
				if (load <= 0) {
					Accepted = default;
					friction = 0;
					pinSlope = 0;
				} else {
					if (load != _pinLoad) {
						_pinLoad = load;
						_pin.Prepare(load, out _pinK, out _pinDrag, out _pinStart, out _pinLimit);
					}
					friction = UnifiedPin.SpringPrepared(dx, 1.0 / h, _pinK, _pinDrag, _pinStart, _pinLimit,
						out Accepted, out pinSlope);
				}
				tangent = 0.5 * h * (Drag + (slope + pinSlope) * h);
				return h * (_weight.y - chord - Drag * mid + friction);
			}
		}

		internal static void Drive(ref PlungerState rod, float3 gravity, double h, double energy = 1)
		{
			BoreCache bore = default;
			bore.Update(gravity);
			Drive(ref rod, h, energy, in bore);
		}

		internal static void Drive(ref PlungerState rod, double h, double energy, in BoreCache bore)
		{
			ref var m = ref rod.Movement;
			m.StartSpeed = m.Speed;
			var start = m.Speed * Speed;
			var rest = rod.Static.FrameEnd + rod.Static.FrameLen * rod.Static.RestPosition;
			var x = (m.Position - rest) * Length;
			if (rod.Static.IsAutoPlunger) {
				var wy = (double)bore.Gravity.y * (AutoMass * Speed / 0.01);
				var force = m.AutoPowered ? energy / AutoStroke : 0;
				var dv = h * (wy + 1 - AutoReturnRate * (x + 0.5 * h * start) - force)
					/ (AutoMass + 0.25 * h * h * AutoReturnRate);
				m.Bore = default;
				m.Speed = (float)((start + dv) * InvSpeed);
				return;
			}
			var weightY = bore.Weight.y;
			var hasPin = bore.Load > 0;
			double pinK = 0, pinStart = 0, pinLimit = 0, pinSlopeBase = 0, invPinSlope = 0;
			if (hasPin) {
				pinK = bore.K;
				m.Bore.StartAndLimit(pinK, bore.Limit, out pinStart, out pinLimit);
				pinSlopeBase = 0.5 * pinK + bore.Drag / h;
				invPinSlope = 1.0 / pinSlopeBase;
			}
			var next = start;
			UnifiedPin accepted = default;
			for (var i = 0; i < 8; i++) {
				var mid = 0.5 * (start + next);
				var dx = mid * h;
				var chord = StoredChord(x, dx, out var slope);
				double friction, pinSlope;
				if (hasPin) {
					friction = UnifiedPin.SpringSlope(dx, pinK, pinStart, pinLimit, pinSlopeBase, invPinSlope,
						out accepted, out pinSlope);
				} else {
					accepted = default;
					friction = 0;
					pinSlope = 0;
				}
				var tangent = 0.5 * h * (Drag + (slope + pinSlope) * h);
				var residual = RodMass * (start - next) + h * (weightY - chord - Drag * mid + friction);
				if (math.abs(residual) < 1e-12) break;
				next += residual / (RodMass + tangent);
			}
			m.Bore = accepted;
			m.Speed = (float)(next * InvSpeed);
		}

		// BodyStopPlace::Setup for the default steel spring stops (e = 0.5
		// at 0.1 m/s). Both ends have the same dimensionless KK response.
		private static readonly double[] Restitution = {
				0.822337983147, 0.785526962833, 0.742918744594, 0.694417323846,
				0.640286641918, 0.581243763809, 0.518506339405, 0.453761795895,
				0.389037946470, 0.326482603790, 0.268094482078, 0.215470860048
		};

		internal static double StopRestitution(double speed)
		{
			var u = math.clamp(math.log(math.max(1, speed * 1e4)) * InvLog3, 0, 11);
			var i = math.min((int)u, 10);
			return math.lerp(Restitution[i], Restitution[i + 1], u - i);
		}

		internal static float Stop(in PlungerStaticState rod, float speed)
		{
			var rest = rod.FrameEnd + rod.FrameLen * rod.RestPosition;
			if (rod.IsAutoPlunger) return speed < 0 ? math.max(rod.FrameEnd, rest - (float)(AutoStroke / Length)) : rest;
			return speed < 0 ? math.max(rod.FrameEnd, rest + (float)(ForwardStop / Length))
				: math.min(rod.FrameStart, rest + (float)((0.0933 - (Coils + 8) * Wire) / Length));
		}

		internal static void LimitStep(in PlungerState rod, ref float dt)
		{
			var speed = rod.Movement.Speed;
			if (speed == 0) return;
			var stop = Stop(in rod.Static, speed);
			var arrival = (stop - rod.Movement.Position) / speed;
			if (arrival > 0) dt = math.min(dt, math.max(0.000001f, arrival));
		}

		internal static void ApplyStops(ref PlungerMovementState motion, in PlungerStaticState rod, float dt)
		{
			var speed = motion.Speed;
			if (speed == 0 || dt <= 0) return;
			var stop = Stop(in rod, speed);
			var over = motion.Position - stop;
			if (over * speed < 0) return;
			if (rod.IsAutoPlunger && speed < 0) motion.AutoPowered = false;
			if (rod.IsAutoPlunger && speed > 0 && speed * Speed < 0.01) {
				motion.Position = stop;
				motion.Speed = 0;
				return;
			}
			var e = (float)StopRestitution(math.abs(speed) * Speed);
			// Integrate only the unused fraction of this step away from the stop.
			motion.Position = stop - e * math.clamp(over, -math.abs(speed) * dt, math.abs(speed) * dt);
			motion.Speed = -e * speed;
		}
	}
}
