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
using VisualPinball.Engine.Game;
using static VisualPinball.Unity.UnifiedContactLaw;

namespace VisualPinball.Unity
{
	// SpinnerGroup and GateGroup in the fork share a horizontal bearing.
	// The axis follows the authored line. Positive rotation takes the hanging
	// part towards Front. All dimensions below the geometry boundary are SI.
	internal struct UnifiedHinge
	{
		private const double Wire = 0.0012, Density = 7850;
		private const double PlateHeight = 0.03175, PlateOffset = 0.006;
		private const double LinearDensity = Density * math.PI * 0.25 * Wire * Wire;
		private const double Cam = 0.003, SwitchForce = 0.02;
		// 8 * 23.8e9 * pivot^2 * (3 * pivot / (4 * 115e9))^(1/3)
		private const double HingePinKScale = 1.0801257904265522; // pivot = Wire / 2 = 0.0006
		private const double WirePinKScale = 0.70585922535762846; // pivot = 0.0005
		private const float SwitchCloseCos = -0.866025404f; // -cos(30 deg)
		private const float SwitchOpenCos = -0.857167301f;  // -cos(31 deg)
		private const float SpinnerVMin = (float)((PlateOffset - 0.5 * PlateHeight) / Length);
		private const float SpinnerVMax = (float)((PlateOffset + 0.5 * PlateHeight) / Length);
		private const float SpinnerGapPad = (float)(0.0004 / Length);
		private const float GateGapPad = (float)(Wire / 2 / Length);

		private double _mass, _moment, _depth;
		private double _vertical, _preload, _spring;
		private double2 _gravitySlope;
		private double _pinKScale, _pinDragScale, _pinMuPivot;
		private double _cachedLoad, _cachedCbrt;
		private float _halfWidth, _depthVpu;
		private float2 _gateEdgeA, _gateEdgeB;
		private float _gateInvLenSqA, _gateInvLenSqB;
		internal bool SwitchWire;

		internal void BuildWire(float3 axis, float3 lane, double mass, double2 first, double inertia, double2 peak, double full)
		{
			SwitchWire = true;
			_axis = axis;
			_front = lane;
			_mass = mass;
			_moment = first.x;
			_vertical = first.y;
			Inertia = inertia;
			_pinKScale = WirePinKScale;
			_pinDragScale = 0.4 * math.sqrt(inertia);
			_pinMuPivot = 0.3 * 0.0005;
			_cachedLoad = 0;
			_cachedCbrt = 0;
			math.sincos(full, out var sn, out var cs);
			_gravitySlope = new double2(first.y * (cs - 1) - first.x * sn, first.x * (cs - 1) + first.y * sn) / full;
			_preload = 0.02 * peak.x;
			_spring = (0.03 * (peak.x * cs + peak.y * sn) - _preload) / full;
		}
		private float3 _axis, _front;
		private UnifiedPin _pin;
		private bool _switch;
		internal bool Spinner;
		internal bool Coupled;
		internal double EndRate;
		internal float3 Axis => _axis;
		internal void Accept(in UnifiedDrive drive)
		{
			EndRate = drive.End;
			_pin = drive.Bearing;
			Coupled = true;
		}
		internal double Inertia;
		internal bool Ready => Inertia > 0;
		internal UnifiedPin Pin => _pin;
		internal static float Sweep => (float)(0.05 / Length);

		internal static Aabb Bounds(in LineCollider line)
		{
			var low = math.min(line.V1, line.V2);
			var high = math.max(line.V1, line.V2);
			return new Aabb(new float3(low, line.ZHigh) - Sweep, new float3(high, line.ZHigh) + Sweep);
		}

		private void AddWire(double length, double a, double b)
		{
			var m = LinearDensity * length;
			_mass += m;
			_moment += m * (a + b) * 0.5;
			Inertia += m * (a * a + a * b + b * b) / 3;
		}

		internal void Build(bool spinner, float3 axis, double width, double height)
		{
			this = default;
			Spinner = spinner;
			_axis = axis;
			_front = new float3(-axis.y, axis.x, 0);
			_halfWidth = 0.5f * (float)(width / Length);
			if (spinner) {
				var m = width * PlateHeight * 0.0008 * Density;
				_mass = m + 0.01 * LinearDensity;
				_moment = m * PlateOffset;
				Inertia = m * (PlateHeight * PlateHeight / 12 + PlateOffset * PlateOffset);
			} else {
				_depth = math.clamp(height - 25 * Length, 0.002, 0.049);
				_depthVpu = (float)(_depth / Length);
				var corner = new float2(0.5f * _halfWidth, _depthVpu);
				_gateEdgeA = corner - new float2(_halfWidth, 0);
				_gateInvLenSqA = 1f / math.lengthsq(_gateEdgeA);
				_gateEdgeB = corner - new float2(0, _depthVpu * 0.55f);
				_gateInvLenSqB = 1f / math.lengthsq(_gateEdgeB);
				var x = width / 4;
				AddWire(2 * math.length(new double2(x, _depth)), 0, _depth);
				AddWire(2 * math.length(new double2(x, 0.45 * _depth)), _depth, _depth * 0.55);
			}
			_pinKScale = HingePinKScale;
			_pinDragScale = 0.4 * math.sqrt(Inertia);
			_pinMuPivot = (spinner ? 0.1 : 0.3) * (Wire / 2);
		}

		private static double Cbrt(double x, double guess)
		{
			if (x <= 0) return 0;
			var g3 = guess * guess * guess;
			if (guess <= 0 || x > 2 * g3 || x < 0.5 * g3) return math.pow(x, 1.0 / 3);
			var y = guess;
			var y3 = g3;
			y *= (y3 + 2 * x) / (2 * y3 + x);
			y3 = y * y * y;
			if (math.abs(y3 - x) > 1e-13 * x) {
				y *= (y3 + 2 * x) / (2 * y3 + x);
				y3 = y * y * y;
				if (math.abs(y3 - x) > 1e-13 * x) y *= (y3 + 2 * x) / (2 * y3 + x);
			}
			return y;
		}

		private static void SinCosSinc(double u, out double sin, out double cos, out double sinc)
		{
			var au = math.abs(u);
			if (au <= 0.1) {
				var u2 = u * u;
				sinc = au < 5e-7 ? 1 : 1 + u2 * (-1.0 / 6 + u2 * (1.0 / 120 + u2 * (-1.0 / 5040 + u2 / 362880)));
				sin = u * (1 + u2 * (-1.0 / 6 + u2 * (1.0 / 120 + u2 * (-1.0 / 5040 + u2 / 362880))));
				cos = 1 + u2 * (-0.5 + u2 * (1.0 / 24 + u2 * (-1.0 / 720 + u2 / 40320)));
			} else {
				math.sincos(u, out sin, out cos);
				sinc = sin / u;
			}
		}

		private double EvaluatePin(double da, double invH, double load, ref double cachedLoad, ref double cachedCbrt,
			out UnifiedPin accepted, out double pinSlope)
		{
			if (load <= 0) {
				accepted = default;
				pinSlope = 0;
				return 0;
			}
			if (load != cachedLoad) {
				cachedCbrt = Cbrt(load, cachedCbrt);
				cachedLoad = load;
			}
			var k = _pinKScale * cachedCbrt;
			var drag = _pinDragScale * math.sqrt(k);
			_pin.StartAndLimit(k, _pinMuPivot * load, out var start, out var limit);
			return UnifiedPin.SpringPrepared(da, invH, k, drag, start, limit, out accepted, out pinSlope);
		}

		internal void PrepareSample(in LineCollider line, float angle, float3 centre,
			out float3 pivot, out float3 delta, out float3 down, out float2 uv)
		{
			pivot = new float3(0.5f * (line.V1 + line.V2), line.ZHigh);
			delta = centre - pivot;
			math.sincos(angle, out var sin, out var cos);
			down = sin * _front - new float3(0, 0, cos);
			uv = new float2(math.dot(delta, _axis), math.dot(delta, down));
		}

		internal void SamplePrepared(float3 delta, float3 down, float2 uv, float radius, int side,
			out float gap, out float3 normal)
		{
			float2 foot;
			if (Spinner) {
				foot = math.clamp(uv, new float2(-_halfWidth, SpinnerVMin), new float2(_halfWidth, SpinnerVMax));
			} else {
				// The wire W is symmetric about the middle apex.
				var p = new float2(side * uv.x, uv.y);
				var aStart = new float2(_halfWidth, 0);
				var a = aStart + _gateEdgeA * math.saturate(math.dot(p - aStart, _gateEdgeA) * _gateInvLenSqA);
				var bStart = new float2(0, _depthVpu * 0.55f);
				var b = bStart + _gateEdgeB * math.saturate(math.dot(p - bStart, _gateEdgeB) * _gateInvLenSqB);
				foot = math.distancesq(p, a) < math.distancesq(p, b) ? a : b;
				foot.x *= side;
			}
			var offset = delta - foot.x * _axis - foot.y * down;
			var len = math.length(offset);
			gap = len - radius - (Spinner ? SpinnerGapPad : GateGapPad);
			normal = len > 1e-19f ? offset / len : _front;
		}

		// Discrete gravity work and pivot friction. Use the actual reaction
		// from every contact on this shaft to compute the bearing load.
		internal double Evaluate(double angle, double start, double next, double h, double3 gravity,
			double3 reaction, out UnifiedPin accepted, out double tangent)
		{
			var omega = 0.5 * (start + next);
			var da = h * omega;
			math.sincos(angle + 0.5 * da, out var sin, out var cos);
			var gy = math.dot(gravity, (double3)_front);
			var invH = 1.0 / h;
			if (SwitchWire) {
				var along = _moment * cos + _vertical * sin;
				var up = _vertical * cos - _moment * sin;
				var z = math.cross((double3)_front, (double3)_axis);
				var gz = math.dot(gravity, z);
				var loadForce = _mass * gravity + reaction + omega * omega * (along * (double3)_front + up * z);
				var normalLoad = math.length(math.cross(loadForce, _axis));
				var drag = EvaluatePin(da, invH, normalLoad, ref _cachedLoad, ref _cachedCbrt, out accepted, out var slope);
				// The blade preload includes the gravity torque at both stops.
				var spring = _spring + gy * _gravitySlope.x - gz * _gravitySlope.y;
				var blade = _preload + gy * _vertical - gz * _moment + spring * (angle + 0.5 * da);
				tangent = 0.5 * h * h * (0.5 * (spring + gy * along + gz * up) + slope);
				return h * (drag - blade + gy * up - gz * along);
			}
			var sinc = math.abs(da) < 1e-6 ? 1 : math.sin(0.5 * da) / (0.5 * da);
			var torque = _moment * (cos * gy + sin * gravity.z) * sinc;
			var gradient = _moment * (sin * gy - cos * gravity.z);
			if (Spinner && cos < 0) {
				// The leaf engages the cam over the upper half-turn.
				torque += SwitchForce * Cam * cos * sin - 0.01 * Cam * Cam * sin * sin * omega;
				gradient += SwitchForce * Cam * (sin * sin - cos * cos);
			}
			var down = sin * (double3)_front - new double3(0, 0, cos);
			var force = _mass * gravity + reaction + (_moment * omega * omega) * down;
			var load = math.length(force - math.dot(force, (double3)_axis) * (double3)_axis);
			var friction = EvaluatePin(da, invH, load, ref _cachedLoad, ref _cachedCbrt, out accepted, out var pinSlope);
			tangent = 0.5 * h * h * (0.5 * gradient + pinSlope);
			return h * (torque + friction);
		}

		internal void Advance(ref PhysicsState state, int id, ref float angle, ref float rate,
			float min, float max, float dt, bool twoWay = false)
		{
			Advance(ref state, id, ref angle, ref rate, min, max, dt, (double3)state.Env.Gravity * (Speed / 0.01), twoWay);
		}

		internal void Advance(ref PhysicsState state, int id, ref float angle, ref float rate,
			float min, float max, float dt, double3 g, bool twoWay = false)
		{
			if (!Spinner && min == max) {
				angle = min;
				rate = 0;
				Coupled = false;
				return;
			}
			var start = (double)rate * 100;
			var h = dt * 0.01;
			var next = start;
			if (Coupled) {
				next = EndRate;
				Coupled = false;
			} else if (SwitchWire) {
				if (start == 0 && angle == 0) return;
				// Keep the free-step switch-wire equations in sync with Evaluate().
				var gy = math.dot(g, (double3)_front);
				var zAxis = math.cross((double3)_front, (double3)_axis);
				var gz = math.dot(g, zAxis);
				var spring = _spring + gy * _gravitySlope.x - gz * _gravitySlope.y;
				var bladeBase = _preload + gy * _vertical - gz * _moment;
				var massGy = _mass * gy;
				var massGz = _mass * gz;
				math.sincos((double)angle, out var sin0, out var cos0);
				var invH = 1.0 / h;
				var halfH2 = 0.5 * h * h;
				var cachedLoad = _cachedLoad;
				var cachedCbrt = _cachedCbrt;
				var pinSliding = _pin.Sliding;
				var pinForceBound = _pin.Stiffness * math.abs(_pin.Stretch);
				var effMuPivot = pinSliding ? _pinMuPivot * 0.85 : _pinMuPivot;
				var minLoadForBound = 0.125 * cachedLoad;
				var quarterCachedK = 0.25 * _pinKScale * cachedCbrt;
				for (var i = 0; i < 8; i++) {
					var omega = 0.5 * (start + next);
					var da = h * omega;
					var halfDa = 0.5 * da;
					SinCosSinc(halfDa, out var sd, out var cd, out _);
					var sin = sin0 * cd + cos0 * sd;
					var cos = cos0 * cd - sin0 * sd;
					var along = _moment * cos + _vertical * sin;
					var up = _vertical * cos - _moment * sin;
					var omega2 = omega * omega;
					var fFront = massGy + omega2 * along;
					var fZ = massGz + omega2 * up;
					var normalLoad = math.sqrt(fFront * fFront + fZ * fZ);
					double drag, pinSlope;
					var k = 0.0;
					var pinStart = 0.0;
					var slope = 0.0;
					var sliding = false;
					var fastSlide = false;
					if (normalLoad <= 0) {
						drag = 0;
						pinSlope = 0;
						fastSlide = true;
					} else {
						var limit = effMuPivot * normalLoad;
						if (normalLoad >= minLoadForBound && quarterCachedK * math.abs(da) > limit + pinForceBound) {
							drag = da > 0 ? -limit : limit;
							pinSlope = 0;
							sliding = true;
							fastSlide = true;
						} else {
							if (normalLoad != cachedLoad) {
								cachedCbrt = Cbrt(normalLoad, cachedCbrt);
								cachedLoad = normalLoad;
							}
							k = _pinKScale * cachedCbrt;
							var pinDrag = _pinDragScale * math.sqrt(k);
							pinStart = _pin.Stretch * math.min(1, _pin.Stiffness / k);
							slope = 0.5 * k + pinDrag * invH;
							var trial = -k * pinStart - slope * da;
							drag = math.clamp(trial, -limit, limit);
							sliding = trial != drag;
							pinSlope = sliding ? 0 : slope;
						}
					}
					var blade = bladeBase + spring * (angle + halfDa);
					var residual = Inertia * (start - next) + h * (drag - blade + gy * up - gz * along);
					if (math.abs(residual) < 1e-13 || i == 7) {
						if (normalLoad <= 0) {
							_pin = default;
						} else {
							if (fastSlide) {
								if (normalLoad != cachedLoad) {
									cachedCbrt = Cbrt(normalLoad, cachedCbrt);
									cachedLoad = normalLoad;
								}
								k = _pinKScale * cachedCbrt;
								var pinDrag = _pinDragScale * math.sqrt(k);
								pinStart = _pin.Stretch * math.min(1, _pin.Stiffness / k);
								slope = 0.5 * k + pinDrag * invH;
							}
							_pin = new UnifiedPin {
								Stiffness = k,
								Sliding = sliding,
								Stretch = pinStart + (sliding ? (-drag - k * pinStart) / slope : da)
							};
							_cachedLoad = cachedLoad;
							_cachedCbrt = cachedCbrt;
						}
						break;
					}
					next += residual / (Inertia + halfH2 * (0.5 * (spring + gy * along + gz * up) + pinSlope));
				}
			} else {
				// Keep the free-step cam, load and pin friction equations in sync with Evaluate().
				var gy = math.dot(g, (double3)_front);
				if (start == 0 && angle == 0 && math.abs(gy) < 1e-6 * (Speed / 0.01)) return;
				math.sincos((double)angle, out var sin0, out var cos0);
				var gz = g.z;
				// Gate resting against a stop with gravity pushing into the stop stays pinned at zero rate.
				if (!Spinner && start == 0 && _pin.Stiffness == 0 && min != max && (angle == min || angle == max)) {
					var t0 = _moment * (cos0 * gy + sin0 * gz);
					if ((angle == min && t0 <= 0 || angle == max && t0 >= 0) && h * math.abs(t0) < 0.1 * Inertia) return;
				}
				var massGy = _mass * gy;
				var massGz = _mass * gz;
				var invH = 1.0 / h;
				var halfH2 = 0.5 * h * h;
				var cachedLoad = _cachedLoad;
				var cachedCbrt = _cachedCbrt;
				var pinSliding = _pin.Sliding;
				var pinForceBound = _pin.Stiffness * math.abs(_pin.Stretch);
				var effMuPivot = pinSliding ? _pinMuPivot * 0.85 : _pinMuPivot;
				var minLoadForBound = 0.125 * cachedLoad;
				var quarterCachedK = 0.25 * _pinKScale * cachedCbrt;
				for (var i = 0; i < 8; i++) {
					var omega = 0.5 * (start + next);
					var da = h * omega;
					SinCosSinc(0.5 * da, out var sd, out var cd, out var sinc);
					var sin = sin0 * cd + cos0 * sd;
					var cos = cos0 * cd - sin0 * sd;
					var torque = _moment * (cos * gy + sin * gz) * sinc;
					var gradient = _moment * (sin * gy - cos * gz);
					if (Spinner && cos < 0) {
						torque += SwitchForce * Cam * cos * sin - 0.01 * Cam * Cam * sin * sin * omega;
						gradient += SwitchForce * Cam * (sin * sin - cos * cos);
					}
					var mOmega2 = _moment * omega * omega;
					var fFront = massGy + mOmega2 * sin;
					var fZ = massGz - mOmega2 * cos;
					var load = math.sqrt(fFront * fFront + fZ * fZ);
					double friction, pinSlope;
					var k = 0.0;
					var pinStart = 0.0;
					var slope = 0.0;
					var sliding = false;
					var fastSlide = false;
					if (load <= 0) {
						friction = 0;
						pinSlope = 0;
						fastSlide = true;
					} else {
						var limit = effMuPivot * load;
						// Since load >= 0.125 * cachedLoad implies 0.5 * k >= 0.25 * cachedK and
						// |k * pinStart| <= Stiffness * |Stretch|, the bearing is provably sliding
						// against da without computing cbrt(load) or sqrt(k) on intermediate iterations.
						if (load >= minLoadForBound && quarterCachedK * math.abs(da) > limit + pinForceBound) {
							friction = da > 0 ? -limit : limit;
							pinSlope = 0;
							sliding = true;
							fastSlide = true;
						} else {
							if (load != cachedLoad) {
								cachedCbrt = Cbrt(load, cachedCbrt);
								cachedLoad = load;
							}
							k = _pinKScale * cachedCbrt;
							var drag = _pinDragScale * math.sqrt(k);
							pinStart = _pin.Stretch * math.min(1, _pin.Stiffness / k);
							slope = 0.5 * k + drag * invH;
							var trial = -k * pinStart - slope * da;
							friction = math.clamp(trial, -limit, limit);
							sliding = trial != friction;
							pinSlope = sliding ? 0 : slope;
						}
					}
					var residual = Inertia * (start - next) + h * (torque + friction);
					if (math.abs(residual) < 1e-13 || i == 7) {
						if (load <= 0) {
							_pin = default;
						} else {
							if (fastSlide) {
								if (load != cachedLoad) {
									cachedCbrt = Cbrt(load, cachedCbrt);
									cachedLoad = load;
								}
								k = _pinKScale * cachedCbrt;
								var drag = _pinDragScale * math.sqrt(k);
								pinStart = _pin.Stretch * math.min(1, _pin.Stiffness / k);
								slope = 0.5 * k + drag * invH;
							}
							_pin = new UnifiedPin {
								Stiffness = k,
								Sliding = sliding,
								Stretch = pinStart + (sliding ? (-friction - k * pinStart) / slope : da)
							};
							_cachedLoad = cachedLoad;
							_cachedCbrt = cachedCbrt;
						}
						break;
					}
					next += residual / (Inertia + halfH2 * (0.5 * gradient + pinSlope));
				}
			}
			var previousAngle = angle;
			angle += (float)(0.5 * h * (start + next));
			if (Spinner && min == max) {
				angle -= 2 * math.PI * math.floor(angle / (2 * math.PI));
			} else if (angle < min || angle > max) {
				var high = angle > max;
				angle = high ? max : min;
				if (high ? next > 0 : next < 0) {
					if (!SwitchWire && math.abs(next) > 0.1) state.EventQueue.Enqueue(new EventData(
						high || twoWay ? EventId.LimitEventsEos : EventId.LimitEventsBos, id, (float)math.abs(math.degrees(next * 0.01))));
					if (SwitchWire && !high) {
						// Recover the impact speed at the stop. Using the speed
						// past it gives the blade extra work on short bounces.
						var acceleration = (next - start) / h;
						next = -math.sqrt(math.max(0, start * start - 2 * previousAngle * acceleration));
					}
					var speed = math.abs(next) * 0.005;
					var restitution = SwitchWire ? UnifiedWire.Restitution(speed) : UnifiedPlunger.StopRestitution(speed);
					next = math.abs(next) < 0.1 || SwitchWire && start == 0 ? 0 : -next * restitution;
					// Settle if the complete bounce fits within one substep.
					if (SwitchWire && !high && 2 * next * Inertia <= 0.0002 * _preload) next = 0;
					_pin = default;
				}
			}
			rate = (float)(next * 0.01);
			if (Spinner && min == max) {
				var closed = math.cos(angle) < (_switch ? SwitchOpenCos : SwitchCloseCos);
				if (closed && !_switch) state.EventQueue.Enqueue(new EventData(EventId.SpinnerEventsSpin, id, true));
				_switch = closed;
			}
		}
	}
}
