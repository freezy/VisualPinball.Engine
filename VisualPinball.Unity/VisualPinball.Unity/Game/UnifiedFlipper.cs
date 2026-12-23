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
		private const double Crank = 0.0254, Rod = 0.01905, Bobbin = 0.035, InvBobbin = 1.0 / Bobbin;
		private const double Inertia = 2.299e-5 + 6.81e-6, InvInertia = 1.0 / Inertia, Mass = 0.0413355;
		private const double Eos = math.PI / 30, Preload = 0.5;
		private const double HoldOffset = 0.0048;
		private const double HoldB = (15.68 - 4.47) * HoldOffset * (1 + HoldOffset);
		private const double HoldA = 15.68 - HoldB / HoldOffset;
		private const double HoldBOver35 = HoldB / 35.0;
		private const double LpMin = 2.205e-3, LhMin = 15.68e-3, LMin = LpMin + LhMin;
		private const double ChMin = HoldBOver35 / (HoldOffset * HoldOffset);
		internal int Id;
		private float _voltage;
		private double _preload, _stop, _baseAngle, _offset, _rest, _minimum, _slop, _spring;
		private readonly double _linkStiffness, _tautDrag, _slackDrag, _restDragBase;
		private readonly double _powerA, _powerB, _powerBOver35;
		private readonly double _cpMin, _cpRest, _chRest, _holdSteady, _restPhi, _heldPhi, _holdPinCurrentSq;
		private double _x, _velocity, _power, _hold;
		private double _cachedPhi, _cachedSin, _cachedCos;
		private byte _cacheSteps;
		private bool _rigid, _shorted, _on, _pinned;
		private float _direction;
		private double _coilOffset;
		internal double InverseInertia;

		private static void SinCosDelta(double sin0, double cos0, double da, out double sin, out double cos)
		{
			var da2 = da * da;
			var dSin = da * (1.0 - da2 * (1.0 / 6.0 - da2 * (1.0 / 120.0 - da2 * (1.0 / 5040.0))));
			var dCos = 1.0 - da2 * (0.5 - da2 * (1.0 / 24.0 - da2 * (1.0 / 720.0 - da2 * (1.0 / 40320.0))));
			sin = sin0 * dCos + cos0 * dSin;
			cos = cos0 * dCos - sin0 * dSin;
		}

		private double PositionFromSinCos(double sin, double cos, out double lever, out double rootSq, out double invRoot)
		{
			var b = _offset - Crank * sin;
			rootSq = math.max(1e-12, Rod * Rod - b * b);
			var root = math.sqrt(rootSq);
			invRoot = 1.0 / root;
			var arm = Crank * cos;
			lever = Crank * sin - b * arm * invRoot;
			return arm + root;
		}

		private double SlopeFromSinCos(double sin, double cos, double rootSq, double invRoot)
		{
			var b = _offset - Crank * sin;
			var arm = Crank * cos;
			return arm + (arm * arm + b * Crank * sin) * invRoot + b * b * arm * arm * (invRoot / rootSq);
		}

		private double Position(double phi, out double lever)
		{
			math.sincos(_baseAngle + phi, out var sin, out var cos);
			return PositionFromSinCos(sin, cos, out lever, out _, out _);
		}

		private double Position(double phi, out double lever, out double slope)
		{
			math.sincos(_baseAngle + phi, out var sin, out var cos);
			var at = PositionFromSinCos(sin, cos, out lever, out var rootSq, out var invRoot);
			slope = SlopeFromSinCos(sin, cos, rootSq, invRoot);
			return at;
		}

		private void SinCosAt(double phi, out double sin, out double cos)
		{
			var d = phi - _cachedPhi;
			if (_cacheSteps < 32 && math.abs(d) <= 0.05) {
				SinCosDelta(_cachedSin, _cachedCos, d, out sin, out cos);
				_cacheSteps++;
			} else {
				math.sincos(_baseAngle + phi, out sin, out cos);
				_cacheSteps = 0;
			}
			_cachedPhi = phi;
			_cachedSin = sin;
			_cachedCos = cos;
		}

		internal UnifiedFlipper(int id, in FlipperState bat, in UnifiedDriveSettings settings)
		{
			this = default;
			_voltage = settings.FlipperVoltage;
			_coilOffset = settings.FlipperCoilOffset;
			_powerB = (2.205 - 0.673) * _coilOffset * (1 + _coilOffset);
			_powerA = 2.205 - _powerB / _coilOffset;
			_powerBOver35 = _powerB / 35.0;
			_cpMin = _powerBOver35 / (_coilOffset * _coilOffset);
			_holdSteady = _voltage / 26.3;
			_restStiffness = settings.FlipperRestStiffness;
			_restDragBase = 2 * settings.FlipperRestDamping * math.sqrt(_restStiffness);
			Id = id;
			_direction = math.sign(bat.Static.AngleEnd - bat.Static.AngleStart);
			_stop = math.max(1e-5, math.abs(bat.Static.AngleEnd - bat.Static.AngleStart));
			_baseAngle = math.PI / 2 - _stop * 0.5;
			_offset = Crank * math.cos(_stop / 2);
			_rest = Position(0, out _);
			_minimum = Position(_stop, out var lever);
			_slop = lever * math.radians(settings.FlipperLinkPlay);
			_linkStiffness = settings.FlipperLinkStiffness * 1000;
			var drag = 2 * math.sqrt(_linkStiffness * Inertia) / math.max(lever, 0.001);
			_tautDrag = settings.FlipperLinkDamping * drag;
			_slackDrag = 0.1 * drag;
			_rigid = true;
			_cacheSteps = 255;
			_x = _rest;
			InverseInertia = 1 / (Inertia + Mass * lever * lever);
			_spring = ReturnSpring(settings.FlipperReturnMs * 0.001);
			var restFrac = math.max(0, (_rest - _minimum) / Bobbin);
			Winding(_powerA, _powerB, _powerBOver35, _coilOffset, restFrac, restFrac, out _cpRest, out _);
			Winding(HoldA, HoldB, HoldBOver35, HoldOffset, restFrac, restFrac, out _chRest, out _);
			if (_restStiffness > 0) {
				var phi = 0.0;
				for (var k = 0; k < 6; k++) {
					var pos = Position(phi, out var lev, out var slp);
					var spr = _preload + _spring * (_rest - pos);
					var f = -_restStiffness * phi - lev * spr;
					var df = -_restStiffness - slp * spr - lev * lev * _spring;
					phi = math.min(0, phi - f / df);
				}
				_restPhi = phi;
			}
			_heldPhi = _stop;
			_holdPinCurrentSq = double.PositiveInfinity;
			if (_linkStiffness > 0) {
				var eqAt = (_preload + _spring * _rest + _linkStiffness * _minimum) / (_spring + _linkStiffness);
				var phi = _stop;
				for (var k = 0; k < 6; k++) {
					var pos = Position(phi, out var lev);
					if (math.abs(lev) <= 1e-6) break;
					phi += (pos - eqAt) / lev;
				}
				_heldPhi = phi;
				var eqSpring = _preload + _spring * (_rest - eqAt);
				if (eqSpring >= 0) _holdPinCurrentSq = 2.0 * eqSpring / (_cpMin + ChMin);
			}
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
					var x = Position(_stop * (1 - t * t), out var lever);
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

		private static double Winding(double a, double b, double bOver35, double offset, double from, double to,
			out double chord, out double initial)
		{
			var invFrom = 1.0 / (from + offset);
			initial = (a + b * invFrom) * 0.001;
			if (from == to) {
				chord = bOver35 * (invFrom * invFrom);
				return initial;
			}
			var invTo = 1.0 / (to + offset);
			chord = bOver35 * invFrom * invTo;
			return 0.5 * (initial + (a + b * invTo) * 0.001);
		}

		private struct CoilFrom
		{
			internal double From, InvFromP, InitP, InvFromH, InitH;
			internal bool Valid, HasHold;
		}

		// CoilModel::OverLoop. The change in inductance supplies both back EMF
		// and the force which balances the winding's change in stored energy.
		internal static double OverLoop(double resistance, double chord, double inductance, double dx,
			double voltage, ref double current, double h)
		{
			var start = current;
			if (voltage == 0) {
				if (start == 0) return 0;
				var hr0 = h * resistance + chord * dx;
				var u0 = hr0 / inductance;
				if (math.abs(u0) < 1e-5) {
					current = start - u0 * start * (1 - 0.5 * u0);
					return chord * (start * start + 4 * start * current + current * current) / 12;
				}
				var e0 = math.exp(-u0);
				current = start * e0;
				var sq0 = 0.5 * start * start * (1 - e0 * e0) / u0;
				return chord * (sq0 - 0.25 * (start * start + current * current));
			}
			var hr = h * resistance + chord * dx;
			var u = hr / inductance;
			if (math.abs(u) < 1e-5) {
				current += (h * voltage - hr * start) / inductance * (1 - 0.5 * u);
				return chord * (start * start + 4 * start * current + current * current) / 12;
			}
			var steady = voltage * h / hr;
			var d = start - steady;
			var e = math.exp(-u);
			current = steady + d * e;
			var square = steady * steady + d * (1 - e) / u * (2 * steady + 0.5 * d * (1 + e));
			return chord * (square - 0.25 * (start * start + current * current));
		}

		private CoilFrom PrepareCoilFrom(bool on, double phi, double power, double hold)
		{
			if (!on && power == 0 && hold == 0) return default;
			var from = math.max(0, (_x - _minimum) * InvBobbin);
			var invFromP = 1.0 / (from + _coilOffset);
			var cf = new CoilFrom {
				Valid = true,
				From = from,
				InvFromP = invFromP,
				InitP = (_powerA + _powerB * invFromP) * 0.001,
			};
			if (!(on && phi < _stop - Eos && hold == 0)) {
				var invFromH = 1.0 / (from + HoldOffset);
				cf.HasHold = true;
				cf.InvFromH = invFromH;
				cf.InitH = (HoldA + HoldB * invFromH) * 0.001;
			}
			return cf;
		}

		private static double WindingFrom(double a, double b, double bOver35, double offset, double from, double to,
			double invFrom, double initial, out double chord)
		{
			if (from == to) {
				chord = bOver35 * (invFrom * invFrom);
				return initial;
			}
			var invTo = 1.0 / (to + offset);
			chord = bOver35 * invFrom * invTo;
			return 0.5 * (initial + (a + b * invTo) * 0.001);
		}

		private double Coil(bool on, double phi, double dx, double h, ref double power, ref double hold, ref bool shorted,
			in CoilFrom cf)
		{
			if (!on && power == 0 && hold == 0) return 0;
			double lp, cp, p, lh, ch, q;
			if (dx == 0 && _x <= _minimum) {
				lp = LpMin;
				cp = _cpMin;
				p = LpMin;
				if (on && phi < _stop - Eos) {
					shorted = true;
					var pf = OverLoop(1.25, cp, lp, 0, _voltage, ref power, h);
					return hold == 0 ? pf : pf + OverLoop(25.05, ChMin, LhMin, 0, 0, ref hold, h);
				}
				lh = LhMin;
				ch = ChMin;
				q = LhMin;
				if (shorted) power = (p * power + q * hold) / (p + q);
				shorted = false;
				if (on && math.abs(power - _holdSteady) < 1e-12) {
					power = _holdSteady;
					hold = _holdSteady;
					return 0.5 * (cp + ch) * (_holdSteady * _holdSteady);
				}
				var forceAtMin = OverLoop(26.3, cp + ch, lp + lh, 0, on ? _voltage : 0, ref power, h);
				hold = power;
				return forceAtMin;
			}
			var from = cf.Valid ? cf.From : math.max(0, (_x - _minimum) * InvBobbin);
			var to = math.max(0, from - dx * InvBobbin);
			dx = (from - to) * Bobbin;
			var invFromP = cf.Valid ? cf.InvFromP : 1.0 / (from + _coilOffset);
			p = cf.Valid ? cf.InitP : (_powerA + _powerB * invFromP) * 0.001;
			lp = WindingFrom(_powerA, _powerB, _powerBOver35, _coilOffset, from, to, invFromP, p, out cp);
			if (on && phi < _stop - Eos) {
				shorted = true;
				var pf = OverLoop(1.25, cp, lp, dx, _voltage, ref power, h);
				if (hold == 0) return pf;
				var invFromH0 = cf.HasHold ? cf.InvFromH : 1.0 / (from + HoldOffset);
				var q0 = cf.HasHold ? cf.InitH : (HoldA + HoldB * invFromH0) * 0.001;
				lh = WindingFrom(HoldA, HoldB, HoldBOver35, HoldOffset, from, to, invFromH0, q0, out ch);
				return pf + OverLoop(25.05, ch, lh, dx, 0, ref hold, h);
			}
			var invFromH = cf.HasHold ? cf.InvFromH : 1.0 / (from + HoldOffset);
			q = cf.HasHold ? cf.InitH : (HoldA + HoldB * invFromH) * 0.001;
			lh = WindingFrom(HoldA, HoldB, HoldBOver35, HoldOffset, from, to, invFromH, q, out ch);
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
		private readonly double _restStiffness;
		internal const double SliderMass = Mass;
		private double _phi, _omega, _lever, _at, _slope, _sin0, _cos0, _i0;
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
			double phi = _direction * (bat.Movement.Angle - bat.Static.AngleStart);
			var omega = _direction * bat.Movement.AngleSpeed * 100.0;
			SinCosAt(phi, out var sin, out var cos);
			var at = PositionFromSinCos(sin, cos, out var lever, out var rootSq, out var invRoot);
			var slope = SlopeFromSinCos(sin, cos, rootSq, invRoot);
			BeginStep(bat.Solenoid.Value, phi, omega, at, lever, slope, sin, cos);
		}

		private void BeginStep(bool on, double phi, double omega, double at, double lever, double slope, double sin, double cos)
		{
			_on = on;
			_phi = phi;
			_omega = omega;
			_at = at;
			_lever = lever;
			_slope = slope;
			_sin0 = sin;
			_cos0 = cos;
			// SetCoil(false) catches a loaded, nearly stationary link before
			// the first unpowered step, even if the slider was pinned.
			Capture(_at, _lever, ref _omega);
			if (_rigid) {
				_x = _at;
				_velocity = -_omega * _lever;
				if (_on) _rigid = false;
			}
			_i0 = _rigid ? Inertia + Mass * _lever * _lever : Inertia;
			InverseInertia = _rigid ? 1.0 / _i0 : InvInertia;
			_pinned = false;
			if (_rigid || _x > _minimum + 1e-10 && _x < _rest - 1e-10) return;
			var m = _x - _at;
			var rate = _velocity + _lever * _omega;
			var link = m < 0 ? math.max(0, -_linkStiffness * m - _tautDrag * rate)
				: m > _slop ? math.min(0, -_linkStiffness * (m - _slop) - _tautDrag * rate) : -_slackDrag * rate;
			double cp, ch;
			if (_x <= _minimum) {
				cp = _cpMin;
				ch = ChMin;
			} else if (_x == _rest) {
				cp = _cpRest;
				ch = _chRest;
			} else {
				var fraction = math.max(0, (_x - _minimum) * InvBobbin);
				Winding(_powerA, _powerB, _powerBOver35, _coilOffset, fraction, fraction, out cp, out _);
				Winding(HoldA, HoldB, HoldBOver35, HoldOffset, fraction, fraction, out ch, out _);
			}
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
			CoilFrom none = default;
			return Evaluate(world, slider, h, 1.0 / h, out trial, out jac, false, 0, 0, 0, false, in none,
				out _, out _, out _, out _, out _, out _);
		}

		private double2 Evaluate(double world, double slider, double h, double invH, out Trial trial, out double3 jac,
			bool hasPinnedCoil, double pinnedForce, double pinnedPower, double pinnedHold, bool pinnedShorted,
			in CoilFrom cf, out double endAt, out double endLever, out double endSin, out double endCos,
			out double endRootSq, out double endInvRoot)
		{
			var half = 0.5 * h;
			var da = half * (_omega + _direction * world);
			var dx = FreeSlider ? half * (_velocity + slider) : 0;
			var angle = _phi + da;
			double at, l1;
			if (da == 0) {
				at = _at;
				l1 = _lever;
				endSin = _sin0;
				endCos = _cos0;
				endRootSq = 0;
				endInvRoot = 0;
			} else {
				if (math.abs(da) <= 0.05) SinCosDelta(_sin0, _cos0, da, out endSin, out endCos);
				else math.sincos(_baseAngle + angle, out endSin, out endCos);
				at = PositionFromSinCos(endSin, endCos, out l1, out endRootSq, out endInvRoot);
			}
			endAt = at;
			endLever = l1;
			var absDa = math.abs(da);
			var invDa = absDa > 1e-9 ? 1.0 / da : 0;
			var lm = absDa > 1e-5 ? (_at - at) * invDa : _lever + _slope * 0.5 * da;
			var i0 = _i0;
			var i1 = _rigid ? Inertia + Mass * l1 * l1 : Inertia;
			var invI1 = _rigid ? 1.0 / i1 : InvInertia;
			var mean = _rigid ? 2 * i0 * i1 / (i0 + i1) : Inertia;
			var p0 = i0 * _omega;
			var p1 = mean * (_omega + _direction * world) - p0;
			var torque = -lm * (_preload + _spring * (_rest - 0.5 * (_at + at)));
			var tangent = mean + half * h * 0.5 * _spring * lm * lm;
			if (_rigid) {
				var slope = absDa > 1e-9 ? (invI1 - InverseInertia) * invDa : -2 * Mass * lm * _slope * (InverseInertia * InverseInertia);
				torque -= 0.25 * slope * (p0 * p0 + p1 * p1);
			}
			// A compressible rest pad can push but cannot pull on the bat.
			if (_phi < 0 || angle < 0) {
				var a = math.max(0, -_phi);
				var b = math.max(0, -angle);
				var k = absDa > 1e-9 ? (a - b) * invDa : angle < 0 ? 1 : 0;
				var drag = _restDragBase * math.sqrt(i0);
				var pad = _restStiffness * 0.5 * (a + b) * k + drag * (b - a) * invH;
				torque += math.max(0, pad);
				if (pad > 0 && b > 0) tangent += half * (drag + half * _restStiffness);
			}
			double power, hold, force;
			bool shorted;
			if (hasPinnedCoil) {
				force = pinnedForce;
				power = pinnedPower;
				hold = pinnedHold;
				shorted = pinnedShorted;
			} else {
				power = _power;
				hold = _hold;
				shorted = _shorted;
				force = Coil(_on, _phi, _rigid ? lm * da : -dx, h, ref power, ref hold, ref shorted, in cf);
			}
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
				var de = e1 - e0;
				var hasDm = math.abs(dm) > 1e-13;
				var invDm = hasDm ? 1.0 / dm : 0;
				var elastic = hasDm ? 0.5 * _linkStiffness * (e0 + e1) * (de * invDm) : _linkStiffness * e0;
				var load = -elastic - _tautDrag * de * invH;
				if (load * elastic >= 0) load = 0;
				var link = load - _slackDrag * (dm - de) * invH;
				torque += link * lm;
				push += link;
				var kn = e1 == 0 ? _slackDrag : 0;
				if (load != 0) {
					var k = hasDm ? (_linkStiffness * e1 - elastic) * invDm : 0.5 * _linkStiffness;
					kn += h * math.max(0, k) + (e1 == 0 ? 0 : _tautDrag);
				}
				tangent += half * kn * lm * lm;
				jpx = half * kn * lm * _direction;
				jxx += half * kn;
			}
			var endOmega = p1 * invI1;
			jac = new double3(tangent, jpx, jxx);
			trial = new Trial {
				Angle = angle, Omega = endOmega, X = _rigid ? at : _x + dx,
				V = _rigid ? -l1 * endOmega : FreeSlider ? slider : 0,
				Power = power, Hold = hold, Shorted = shorted
			};
			return new double2(_direction * (p0 - p1 + h * torque), Mass * (_velocity - slider) + h * push);
		}

		private void ApplyTrial(in Trial trial, bool hasEndPose, double endAt, double endLever,
			ref FlipperState bat, ref PhysicsState state,
			out double angle, out double omega, out bool inContact, out bool clamped)
		{
			ref var motion = ref bat.Movement;
			angle = trial.Angle;
			omega = trial.Omega;
			_power = trial.Power;
			_hold = trial.Hold;
			_shorted = trial.Shorted;
			_x = trial.X;
			_velocity = trial.V;
			// In free play the plunger hits the stop. The bat is still free
			// to travel until the other side of the link takes up its slack.
			var up = _rigid ? angle >= _stop : _x <= _minimum + 1e-9;
			clamped = false;
			if (_rigid && up) {
				angle = _stop;
				omega = math.min(0, omega);
				clamped = true;
			} else if (!_rigid) {
				if (up || _x >= _rest - 1e-9) {
					_x = up ? _minimum : _rest;
					_velocity = up ? math.max(0, _velocity) : math.min(0, _velocity);
				}
				if (!_on) {
					var at = hasEndPose ? endAt : Position(angle, out endLever);
					Capture(at, endLever, ref omega);
				}
			}
			var down = angle <= 0;
			inContact = up || down;
			if (up && motion.EnableRotateEvent > 0 || down && motion.EnableRotateEvent < 0) {
				state.EventQueue.Enqueue(new EventData(up ? EventId.LimitEventsEos : EventId.LimitEventsBos,
					Id, (float)math.abs(math.degrees(omega * 0.01))));
				motion.EnableRotateEvent = 0;
			}
		}

		internal void Accept(in Trial trial, ref PhysicsState state)
		{
			ref var bat = ref state.FlipperStates.GetValueByRef(Id);
			ref var motion = ref bat.Movement;
			ApplyTrial(in trial, false, 0, 0, ref bat, ref state,
				out var angle, out var omega, out var inContact, out _);
			bat.Velocity.IsInContact = inContact;
			motion.Angle = bat.Static.AngleStart + (float)(_direction * angle);
			motion.AngleSpeed = (float)(omega * _direction * 0.01);
			motion.AngularMomentum = motion.AngleSpeed * bat.Static.Inertia;
		}

		// No ball touches this bat. Solve the same two rows locally without
		// allocating a contact island. Retry shorter at a slider stop.
		internal void Advance(ref PhysicsState state, double remaining)
		{
			if (remaining <= 1e-10) return;
			ref var bat = ref state.FlipperStates.GetValueByRef(Id);
			if (Idle(in bat)) return;
			var on = bat.Solenoid.Value;
			double phi = _direction * (bat.Movement.Angle - bat.Static.AngleStart);
			var omega = _direction * bat.Movement.AngleSpeed * 100.0;
			// Fast path: settled on compressible rest pad under return preload.
			if (!on && _rigid && _restStiffness > 0 && _power < 1e-8 && _hold < 1e-8
				&& bat.Movement.EnableRotateEvent >= 0
				&& math.abs(phi - _restPhi) < 1e-5 && math.abs(omega) < 1e-3) {
				bat.Velocity.IsInContact = true;
				bat.Movement.Angle = bat.Static.AngleStart + (float)(_direction * _restPhi);
				bat.Movement.AngleSpeed = 0;
				bat.Movement.AngularMomentum = 0;
				return;
			}
			// Fast path: held steady at EOS stop with pinned plunger.
			if (on && !_rigid && !_shorted && _x <= _minimum + 1e-10 && _velocity == 0
				&& _heldPhi >= _stop - Eos && bat.Movement.EnableRotateEvent <= 0
				&& math.abs(phi - _heldPhi) < 1e-5 && math.abs(omega) < 1e-3
				&& _power * _power >= _holdPinCurrentSq) {
				var powerEnd = _power;
				if (math.abs(powerEnd - _holdSteady) >= 1e-12) {
					powerEnd = _holdSteady + (powerEnd - _holdSteady) * math.exp(-remaining * (26.3 / LMin));
				} else {
					powerEnd = _holdSteady;
				}
				if (powerEnd * powerEnd >= _holdPinCurrentSq) {
					_power = powerEnd;
					_hold = powerEnd;
					_x = _minimum;
					_velocity = 0;
					bat.Velocity.IsInContact = true;
					bat.Movement.Angle = bat.Static.AngleStart + (float)(_direction * _heldPhi);
					bat.Movement.AngleSpeed = 0;
					bat.Movement.AngularMomentum = 0;
					return;
				}
			}
			SinCosAt(phi, out var sin, out var cos);
			var at = PositionFromSinCos(sin, cos, out var lever, out var rootSq, out var invRoot);
			var slope = SlopeFromSinCos(sin, cos, rootSq, invRoot);
			ref var motion = ref bat.Movement;
			var inContact = bat.Velocity.IsInContact;
			while (remaining > 1e-10) {
				BeginStep(on, phi, omega, at, lever, slope, sin, cos);
				var h = math.min(remaining, 0.0002);
				Trial trial = default;
				double endAt = at, endLever = lever, endSin = sin, endCos = cos, endRootSq = rootSq, endInvRoot = invRoot;
				var pinned = !_rigid && !FreeSlider;
				CoilFrom cf = pinned ? default : PrepareCoilFrom(_on, _phi, _power, _hold);
				while (true) {
					var invH = 1.0 / h;
					var w = WorldRate;
					var v = _velocity;
					var ok = false;
					double pPower = _power, pHold = _hold, pForce = 0;
					bool pShorted = _shorted;
					if (pinned) pForce = Coil(_on, _phi, 0, h, ref pPower, ref pHold, ref pShorted, in cf);
					for (var i = 0; i < 12; i++) {
						var r = Evaluate(w, v, h, invH, out trial, out var j, pinned, pForce, pPower, pHold, pShorted,
							in cf, out endAt, out endLever, out endSin, out endCos, out endRootSq, out endInvRoot);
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
				ApplyTrial(in trial, true, endAt, endLever, ref bat, ref state,
					out var angle, out omega, out inContact, out var clamped);
				phi = angle;
				remaining -= h;
				if (!clamped && _cacheSteps < 32) _cacheSteps++;
				if (remaining > 1e-10) {
					if (clamped) {
						SinCosAt(phi, out sin, out cos);
						at = PositionFromSinCos(sin, cos, out lever, out rootSq, out invRoot);
						slope = SlopeFromSinCos(sin, cos, rootSq, invRoot);
					} else {
						at = endAt;
						lever = endLever;
						sin = endSin;
						cos = endCos;
						// endInvRoot == 0 signals Evaluate took the da == 0 branch; slope is unchanged.
						if (endInvRoot > 0) {
							rootSq = endRootSq;
							invRoot = endInvRoot;
							slope = SlopeFromSinCos(sin, cos, rootSq, invRoot);
						}
					}
				} else if (!clamped && _cacheSteps < 32) {
					_cachedPhi = phi;
					_cachedSin = endSin;
					_cachedCos = endCos;
				}
			}
			bat.Velocity.IsInContact = inContact;
			motion.Angle = bat.Static.AngleStart + (float)(_direction * phi);
			motion.AngleSpeed = (float)(omega * _direction * 0.01);
			motion.AngularMomentum = motion.AngleSpeed * bat.Static.Inertia;
		}
	}
}
