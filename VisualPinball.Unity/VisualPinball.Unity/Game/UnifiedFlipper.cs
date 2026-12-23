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
		private const double Eos = math.PI / 30, Preload = 0.5;
		internal int Id;
		private float _voltage;
		private double _preload, _stop, _offset, _rest, _minimum, _slop, _spring;
		private readonly double _linkStiffness, _tautDrag, _slackDrag;
		private double _x, _velocity, _power, _hold;
		private bool _rigid, _shorted, _on, _pinned;
		private float _direction;
		private double _coilOffset;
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

		internal UnifiedFlipper(int id, in FlipperState bat, in UnifiedDriveSettings settings)
		{
			this = default;
			_voltage = settings.FlipperVoltage;
			_coilOffset = settings.FlipperCoilOffset;
			_restStiffness = settings.FlipperRestStiffness;
			_restDamping = settings.FlipperRestDamping;
			Id = id;
			_direction = math.sign(bat.Static.AngleEnd - bat.Static.AngleStart);
			_stop = math.max(1e-5, math.abs(bat.Static.AngleEnd - bat.Static.AngleStart));
			_offset = Crank * math.cos(_stop / 2);
			_rest = Position(0, out _, out _);
			_minimum = Position(_stop, out var lever, out _);
			_slop = lever * math.radians(settings.FlipperLinkPlay);
			_linkStiffness = settings.FlipperLinkStiffness * 1000;
			var drag = 2 * math.sqrt(_linkStiffness * Inertia) / math.max(lever, 0.001);
			_tautDrag = settings.FlipperLinkDamping * drag;
			_slackDrag = 0.1 * drag;
			_rigid = true;
			_x = _rest;
			InverseInertia = 1 / (Inertia + Mass * lever * lever);
			_spring = ReturnSpring(settings.FlipperReturnMs * 0.001);
		}

		// Calibrate once for the authored throw. Integrate dphi / omega from
		// conservation of spring energy. phi = stop * (1 - t*t) removes the pole
		// at release and avoids simulating thousands of calibration ticks.
		private double ReturnSpring(double returnTime)
		{
			_preload = Preload;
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
				// For a slow return even the weakest spring can be too
				// fast at nominal preload. Scaling both forces by r^2
				// stretches the entire energy integral by 1/r.
				if (n == 21 && lo == 1 && seconds < returnTime) {
					var ratio = seconds / returnTime;
					_preload *= ratio * ratio;
					return k * ratio * ratio;
				}
				if (seconds > returnTime) lo = k;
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

		private double Coil(bool on, double phi, double dx, double h, ref double power, ref double hold, ref bool shorted)
		{
			if (!on && power == 0 && hold == 0) return 0;
			var from = math.max(0, (_x - _minimum) / Bobbin);
			var to = math.max(0, from - dx / Bobbin);
			dx = (from - to) * Bobbin;
			var lp = Winding(0.673, 2.205, _coilOffset, from, to, out var cp, out var p);
			var lh = Winding(4.47, 15.68, 0.0048, from, to, out var ch, out var q);
			if (on && phi < _stop - Eos) {
				shorted = true;
				return OverLoop(1.25, cp, lp, dx, _voltage, ref power, h) + OverLoop(25.05, ch, lh, dx, 0, ref hold, h);
			}
			if (shorted) power = (p * power + q * hold) / (p + q);
			shorted = false;
			var force = OverLoop(26.3, cp + ch, lp + lh, dx, on ? _voltage : 0, ref power, h);
			hold = power;
			return force;
		}

		private bool Idle(in FlipperState bat) => !bat.Solenoid.Value && bat.Movement.Angle == bat.Static.AngleStart
			&& bat.Movement.AngleSpeed == 0 && _rigid && _power < 1e-8 && _hold < 1e-8;

		internal bool CrossesStop(in Trial trial) => FreeSlider
			&& (trial.X < math.min(_minimum, _x) - 1e-9 || trial.X > math.max(_rest, _x) + 1e-9);

		// The fork measures phi towards the raised flipper on both sides.
		// Newton uses signed world rates, so only the angular row changes sign.
		private readonly double _restStiffness, _restDamping;
		internal const double SliderMass = Mass;
		private double _phi, _omega, _lever, _at, _slope;
		internal bool FreeSlider => !_rigid && !_pinned;
		internal double SliderSpeed => _velocity;
		internal double WorldRate => _omega * _direction;

		internal struct Trial
		{
			internal double Angle, Omega, X, V, Power, Hold;
			internal bool Shorted;
		}

		private void Capture(double at, double l, ref double omega)
		{
			if (_rigid || _on || _x >= at || math.abs(_velocity + l * omega) >= 0.05) return;
			omega = (Inertia * omega - Mass * l * _velocity) / (Inertia + Mass * l * l);
			_rigid = true;
			_x = at;
			_velocity = -l * omega;
		}

		internal void Begin(in FlipperState bat)
		{
			_on = bat.Solenoid.Value;
			_phi = _direction * (bat.Movement.Angle - bat.Static.AngleStart);
			_omega = _direction * bat.Movement.AngleSpeed * 100.0;
			_at = Position(_phi, out _lever, out _slope);
			// SetCoil(false) catches a loaded, nearly stationary link before
			// the first unpowered step, even if the slider was pinned.
			Capture(_at, _lever, ref _omega);
			if (_rigid) {
				_x = _at;
				_velocity = -_omega * _lever;
				if (_on) _rigid = false;
			}
			InverseInertia = 1 / (_rigid ? Inertia + Mass * _lever * _lever : Inertia);
			_pinned = false;
			if (_rigid || _x > _minimum + 1e-10 && _x < _rest - 1e-10) return;
			var m = _x - _at;
			var rate = _velocity + _lever * _omega;
			var link = m < 0 ? math.max(0, -_linkStiffness * m - _tautDrag * rate)
				: m > _slop ? math.min(0, -_linkStiffness * (m - _slop) - _tautDrag * rate) : -_slackDrag * rate;
			var fraction = math.max(0, (_x - _minimum) / Bobbin);
			Winding(0.673, 2.205, _coilOffset, fraction, fraction, out var cp, out _);
			Winding(4.47, 15.68, 0.0048, fraction, fraction, out var ch, out _);
			var net = link - 0.5 * (cp * _power * _power + ch * _hold * _hold);
			_pinned = _x <= _minimum + 1e-10 && net <= 0 && _velocity <= 0
				|| _x >= _rest - 1e-10 && net >= 0 && _velocity >= 0;
			if (_pinned) _velocity = 0;
		}

		// BatGroup::Part::Eval. End-rate coordinates use half a step times
		// the sum of the rates as the displacement. For variable inertia the
		// angular coordinate represents mean momentum, converted on acceptance.
		internal double2 Evaluate(double world, double slider, double h, out Trial trial, out double3 jac)
		{
			var half = 0.5 * h;
			var da = half * (_omega + _direction * world);
			var dx = FreeSlider ? half * (_velocity + slider) : 0;
			var angle = _phi + da;
			var at = Position(angle, out var l1, out _);
			var lm = math.abs(da) > 1e-5 ? (_at - at) / da : _lever + _slope * 0.5 * da;
			var i0 = 1 / InverseInertia;
			var i1 = _rigid ? Inertia + Mass * l1 * l1 : Inertia;
			var mean = _rigid ? 2 * i0 * i1 / (i0 + i1) : Inertia;
			var p0 = i0 * _omega;
			var p1 = mean * (_omega + _direction * world) - p0;
			var torque = -lm * (_preload + _spring * (_rest - 0.5 * (_at + at)));
			var tangent = mean + half * h * 0.5 * _spring * lm * lm;
			if (_rigid) {
				var slope = math.abs(da) > 1e-9 ? (1 / i1 - 1 / i0) / da : -2 * Mass * lm * _slope / (i0 * i0);
				torque -= 0.25 * slope * (p0 * p0 + p1 * p1);
			}
			// A compressible rest pad can push but cannot pull on the bat.
			if (_phi < 0 || angle < 0) {
				var a = math.max(0, -_phi);
				var b = math.max(0, -angle);
				var k = math.abs(da) > 1e-9 ? (a - b) / da : angle < 0 ? 1 : 0;
				var drag = 2 * _restDamping * math.sqrt(_restStiffness * i0);
				var pad = _restStiffness * 0.5 * (a + b) * k + drag * (b - a) / h;
				torque += math.max(0, pad);
				if (pad > 0 && b > 0) tangent += half * (drag + half * _restStiffness);
			}
			var power = _power;
			var hold = _hold;
			var shorted = _shorted;
			var force = Coil(_on, _phi, _rigid ? lm * da : -dx, h, ref power, ref hold, ref shorted);
			var jpx = 0.0;
			var jxx = Mass;
			var push = -force;
			if (_rigid) {
				torque += lm * force;
			} else {
				// Integrate the taut and slack portions of the link separately.
				// A chord across a change of side preserves the spring's work.
				var m0 = _x - _at;
				var m1 = _x + dx - at;
				var dm = m1 - m0;
				var e0 = m0 - math.clamp(m0, 0, _slop);
				var e1 = m1 - math.clamp(m1, 0, _slop);
				var elastic = math.abs(dm) > 1e-13 ? 0.5 * _linkStiffness * (e0 + e1) * ((e1 - e0) / dm) : _linkStiffness * e0;
				var load = -elastic - _tautDrag * (e1 - e0) / h;
				if (load * elastic >= 0) load = 0;
				var link = load - _slackDrag * (dm - (e1 - e0)) / h;
				torque += link * lm;
				push += link;
				var kn = e1 == 0 ? _slackDrag : 0;
				if (load != 0) {
					var k = math.abs(dm) > 1e-13 ? (_linkStiffness * e1 - elastic) / dm : 0.5 * _linkStiffness;
					kn += h * math.max(0, k) + (e1 == 0 ? 0 : _tautDrag);
				}
				tangent += half * kn * lm * lm;
				jpx = half * kn * lm * _direction;
				jxx += half * kn;
			}
			jac = new double3(tangent, jpx, jxx);
			trial = new Trial {
				Angle = angle, Omega = p1 / i1, X = _rigid ? at : _x + dx,
				V = _rigid ? -l1 * p1 / i1 : FreeSlider ? slider : 0,
				Power = power, Hold = hold, Shorted = shorted
			};
			return new double2(_direction * (p0 - p1 + h * torque), Mass * (_velocity - slider) + h * push);
		}

		internal void Accept(in Trial trial, ref PhysicsState state)
		{
			ref var bat = ref state.FlipperStates.GetValueByRef(Id);
			ref var motion = ref bat.Movement;
			var angle = trial.Angle;
			var omega = trial.Omega;
			_power = trial.Power;
			_hold = trial.Hold;
			_shorted = trial.Shorted;
			_x = trial.X;
			_velocity = trial.V;
			// In free play the plunger hits the stop. The bat is still free
			// to travel until the other side of the link takes up its slack.
			var up = _rigid ? angle >= _stop : _x <= _minimum + 1e-9;
			if (_rigid && up) {
				angle = _stop;
				omega = math.min(0, omega);
			} else if (!_rigid) {
				if (up || _x >= _rest - 1e-9) {
					_x = up ? _minimum : _rest;
					_velocity = up ? math.max(0, _velocity) : math.min(0, _velocity);
				}
				if (!_on) {
					var at = Position(angle, out var l, out _);
					Capture(at, l, ref omega);
				}
			}
			var down = angle <= 0;
			bat.Velocity.IsInContact = up || down;
			if (up && motion.EnableRotateEvent > 0 || down && motion.EnableRotateEvent < 0) {
				state.EventQueue.Enqueue(new EventData(up ? EventId.LimitEventsEos : EventId.LimitEventsBos,
					Id, (float)math.abs(math.degrees(omega * 0.01))));
				motion.EnableRotateEvent = 0;
			}
			motion.Angle = bat.Static.AngleStart + (float)(_direction * angle);
			motion.AngleSpeed = (float)(omega * _direction * 0.01);
			motion.AngularMomentum = motion.AngleSpeed * bat.Static.Inertia;
		}

		// No ball touches this bat. Solve the same two rows locally without
		// allocating a contact island. Retry shorter at a slider stop.
		internal void Advance(ref PhysicsState state, double remaining)
		{
			ref var bat = ref state.FlipperStates.GetValueByRef(Id);
			while (remaining > 1e-10) {
				if (Idle(in bat)) return;
				Begin(in bat);
				var h = math.min(remaining, 0.0002);
				Trial trial = default;
				while (true) {
					var w = WorldRate;
					var v = _velocity;
					var ok = false;
					for (var i = 0; i < 12; i++) {
						var r = Evaluate(w, v, h, out trial, out var j);
						if (math.abs(r.x) < 1e-12 && (!FreeSlider || math.abs(r.y) < 1e-11)) {
							ok = true;
							break;
						}
						if (!FreeSlider) w += r.x / j.x;
						else {
							var inv = 1 / (j.x * j.z - j.y * j.y);
							w += (j.z * r.x - j.y * r.y) * inv;
							v += (j.x * r.y - j.y * r.x) * inv;
						}
					}
					if (h <= 1e-9) break;
					if (!ok) {
						h *= 0.5;
						continue;
					}
					if (CrossesStop(in trial)) {
						var stop = trial.X < _minimum ? _minimum : _rest;
						h *= math.clamp((stop - _x) / (trial.X - _x), 0.01, 0.99);
						continue;
					}
					break;
				}
				Accept(in trial, ref state);
				remaining -= h;
			}
		}
	}
}
