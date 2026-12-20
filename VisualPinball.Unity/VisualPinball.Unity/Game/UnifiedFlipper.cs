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
using VisualPinball.Engine.Common;
using VisualPinball.Engine.Game;
using VisualPinball.Unity.Collections;

namespace VisualPinball.Unity
{
	// SI slider-crank, link and series-wound coil from coilmodel.h and batgroup.h.
	// Positive phi closes the bat on either side of the playfield.
	internal struct UnifiedFlipper
	{
		private const double Crank = 0.0254, Rod = 0.01905, Bobbin = 0.035;
		private const double Inertia = 2.299e-5 + 6.81e-6, Mass = 0.0413355;
		private const double Eos = math.PI / 30, Link = 20000, Preload = 0.5;
		internal int Id;
		private double _stop, _offset, _rest, _minimum, _slop, _drag, _spring;
		private double _x, _velocity, _power, _hold;
		private bool _rigid, _shorted;
		private float _direction, _startSpeed;
		internal double InverseInertia;

		private double Position(double phi, out double lever, out double slope)
		{
			math.sincos(math.PI / 2 - _stop * 0.5 + phi, out var sin, out var cos);
			var b = _offset - Crank * sin;
			var root = math.sqrt(math.max(1e-12, Rod * Rod - b * b));
			var arm = Crank * cos;
			lever = Crank * sin - b * arm / root;
			slope = arm + (arm * arm + b * Crank * sin) / root + b * b * arm * arm / (root * root * root);
			return arm + root;
		}

		internal UnifiedFlipper(int id, in FlipperState bat)
		{
			this = default;
			Id = id;
			_direction = math.sign(bat.Static.AngleEnd - bat.Static.AngleStart);
			_stop = math.max(1e-5, math.abs(bat.Static.AngleEnd - bat.Static.AngleStart));
			_offset = Crank * math.cos(_stop / 2);
			_rest = Position(0, out _, out _);
			_minimum = Position(_stop, out var lever, out _);
			_slop = lever * Eos;
			_drag = 2 * math.sqrt(Link * Inertia) / math.max(lever, 0.001);
			_rigid = true;
			_x = _rest;
			InverseInertia = 1 / (Inertia + Mass * lever * lever);
			_spring = ReturnSpring();
		}

		// Calibrate once for the authored throw. Integrate dphi / omega from
		// conservation of spring energy. phi = stop * (1 - t*t) removes the pole
		// at release and avoids simulating thousands of calibration ticks.
		private double ReturnSpring()
		{
			var lo = 1.0;
			var hi = 50000.0;
			var stroke = _rest - _minimum;
			for (var n = 0; n < 22; n++) {
				var k = 0.5 * (lo + hi);
				var seconds = 0.0;
				for (var j = 0; j < 16; j++) {
					var t = (j + 0.5) / 16;
					var x = Position(_stop * (1 - t * t), out var lever, out _);
					var twiceEnergy = (2 * Preload + k * (stroke + _rest - x)) * (x - _minimum);
					seconds += 2 * _stop * t / 16 * math.sqrt((Inertia + Mass * lever * lever) / math.max(1e-18, twiceEnergy));
				}
				if (seconds > 0.060) lo = k;
				else hi = k;
			}
			return 0.5 * (lo + hi);
		}

		private static double Winding(double air, double arm, double offset, double from, double to,
			out double chord, out double initial)
		{
			var b = (arm - air) * offset * (1 + offset);
			var a = arm - b / offset;
			initial = (a + b / (from + offset)) * 0.001;
			chord = b / (35 * (from + offset) * (to + offset));
			return 0.5 * (initial + (a + b / (to + offset)) * 0.001);
		}

		// CoilModel::OverLoop. The change in inductance supplies both back EMF
		// and the force which balances the winding's change in stored energy.
		internal static double OverLoop(double resistance, double chord, double inductance, double dx,
			double voltage, ref double current, double h)
		{
			var r = resistance + chord * dx / h;
			var u = h * r / inductance;
			var start = current;
			if (math.abs(u) < 1e-5) {
				current += h * (voltage - r * start) / inductance * (1 - 0.5 * u);
				return chord * (start * start + 4 * start * current + current * current) / 12;
			}
			var steady = voltage / r;
			var d = start - steady;
			var e = math.exp(-u);
			current = steady + d * e;
			var square = steady * steady + d * (1 - e) / u * (2 * steady + 0.5 * d * (1 + e));
			return chord * (square - 0.25 * (start * start + current * current));
		}

		private double Coil(bool on, double phi, double dx, double h)
		{
			if (!on && _power == 0 && _hold == 0) return 0;
			var from = math.max(0, (_x - _minimum) / Bobbin);
			var to = math.max(0, from - dx / Bobbin);
			dx = (from - to) * Bobbin;
			var lp = Winding(0.673, 2.205, 0.2, from, to, out var cp, out var p);
			var lh = Winding(4.47, 15.68, 0.0048, from, to, out var ch, out var q);
			if (on && phi < _stop - Eos) {
				_shorted = true;
				return OverLoop(1.25, cp, lp, dx, 28, ref _power, h) + OverLoop(25.05, ch, lh, dx, 0, ref _hold, h);
			}
			if (_shorted) _power = (p * _power + q * _hold) / (p + q);
			_shorted = false;
			var force = OverLoop(26.3, cp + ch, lp + lh, dx, on ? 28 : 0, ref _power, h);
			_hold = _power;
			return force;
		}

		internal bool Idle(in FlipperState bat) => !bat.Solenoid.Value && bat.Movement.Angle == bat.Static.AngleStart
			&& bat.Movement.AngleSpeed == 0 && _rigid && _power < 1e-8 && _hold < 1e-8;

		internal void Drive(ref FlipperState bat, double h)
		{
			ref var motion = ref bat.Movement;
			_startSpeed = motion.AngleSpeed;
			if (Idle(in bat)) return;
			var on = bat.Solenoid.Value;
			var phi = _direction * (motion.Angle - bat.Static.AngleStart);
			var omega = _direction * _startSpeed * 100.0;
			var x = Position(phi, out var lever, out var slope);
			var spring = Preload + _spring * (_rest - x);
			if (_rigid) {
				_x = x;
				_velocity = -omega * lever;
				if (on) _rigid = false;
			}
			var force = Coil(on, phi, -_velocity * h, h);
			var mismatch = _x - x;
			var rate = _velocity + lever * omega;
			if (!_rigid && !on && mismatch <= 0 && math.abs(rate) < 0.05) {
				// Catch the return stroke, preserving combined angular momentum.
				omega = (Inertia * omega - Mass * lever * _velocity) / (Inertia + Mass * lever * lever);
				_rigid = true;
			}
			InverseInertia = 1 / (_rigid ? Inertia + Mass * lever * lever : Inertia);
			if (_rigid) {
				omega += h * InverseInertia * lever * (force - spring - Mass * slope * omega * omega);
			} else {
				var extension = mismatch - math.clamp(mismatch, 0, _slop);
				var linkForce = -Link * extension - _drag * (extension == 0 ? 0.1 : 0.12) * rate;
				var next = _velocity + h * (linkForce - force) / Mass;
				_x += 0.5 * h * (_velocity + next);
				_velocity = next;
				if (_x <= _minimum) {
					_x = _minimum;
					_velocity = math.max(0, _velocity);
				} else if (_x >= _rest) {
					_x = _rest;
					_velocity = math.min(0, _velocity);
				}
				omega += h * InverseInertia * lever * (linkForce - spring);
			}
			motion.AngleSpeed = (float)(omega * _direction * 0.01);
			motion.AngularMomentum = motion.AngleSpeed * bat.Static.Inertia;
		}

		internal void Advance(ref PhysicsState state, float dt)
		{
			ref var bat = ref state.FlipperStates.GetValueByRef(Id);
			ref var motion = ref bat.Movement;
			motion.Angle += 0.5f * (_startSpeed + motion.AngleSpeed) * dt;
			var up = _direction * (motion.Angle - bat.Static.AngleEnd) >= 0 && _direction * motion.AngleSpeed >= 0;
			var down = _direction * (motion.Angle - bat.Static.AngleStart) <= 0 && _direction * motion.AngleSpeed <= 0;
			bat.Velocity.IsInContact = up || down;
			if (!up && !down) return;
			motion.Angle = up ? bat.Static.AngleEnd : bat.Static.AngleStart;
			if (up && motion.EnableRotateEvent > 0 || down && motion.EnableRotateEvent < 0) {
				state.EventQueue.Enqueue(new EventData(up ? EventId.LimitEventsEos : EventId.LimitEventsBos,
					Id, math.abs(math.degrees(motion.AngleSpeed))));
				motion.EnableRotateEvent = 0;
			}
			motion.AngleSpeed = motion.AngularMomentum = 0;
		}
	}
}
