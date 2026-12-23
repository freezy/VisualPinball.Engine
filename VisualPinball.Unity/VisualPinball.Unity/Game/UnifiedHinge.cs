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
		private double _mass, _moment, _depth;
		private double _vertical, _preload, _spring;
		private double2 _gravitySlope;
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
		internal void Accept(in UnifiedDrive drive)
		{
			EndRate = drive.End;
			_pin = drive.Bearing;
			Coupled = true;
		}
		internal double Inertia;
		internal bool Ready => Inertia > 0;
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
			if (spinner) {
				var m = width * PlateHeight * 0.0008 * Density;
				_mass = m + 0.01 * LinearDensity;
				_moment = m * PlateOffset;
				Inertia = m * (PlateHeight * PlateHeight / 12 + PlateOffset * PlateOffset);
			} else {
				_depth = math.clamp(height - 25 * Length, 0.002, 0.049);
				var x = width / 4;
				AddWire(2 * math.length(new double2(x, _depth)), 0, _depth);
				AddWire(2 * math.length(new double2(x, 0.45 * _depth)), _depth, _depth * 0.55);
			}
		}

		private static float2 Closest(float2 p, float2 a, float2 b)
		{
			var edge = b - a;
			return a + edge * math.saturate(math.dot(p - a, edge) / math.lengthsq(edge));
		}

		internal void Sample(in LineCollider line, float angle, float3 centre, float radius, int side, ref UnifiedGeometry geometry)
		{
			var pivot = new float3(0.5f * (line.V1 + line.V2), line.ZHigh);
			var delta = centre - pivot;
			math.sincos(angle, out var sin, out var cos);
			var down = sin * _front - new float3(0, 0, cos);
			var uv = new float2(math.dot(delta, _axis), math.dot(delta, down));
			var hw = 0.5f * math.distance(line.V1, line.V2);
			float2 foot;
			if (Spinner) {
				foot = math.clamp(uv, new float2(-hw, (float)((PlateOffset - 0.5 * PlateHeight) / Length)),
					new float2(hw, (float)((PlateOffset + 0.5 * PlateHeight) / Length)));
			} else {
				// The wire W is symmetric about the middle apex.
				var p = new float2(side * uv.x, uv.y);
				var depth = (float)(_depth / Length);
				var corner = new float2(0.5f * hw, depth);
				var a = Closest(p, new float2(hw, 0), corner);
				var b = Closest(p, new float2(0, depth * 0.55f), corner);
				foot = math.distancesq(p, a) < math.distancesq(p, b) ? a : b;
				foot.x *= side;
			}
			var offset = delta - foot.x * _axis - foot.y * down;
			geometry.Gap = math.length(offset) - radius - (float)((Spinner ? 0.0004 : Wire / 2) / Length);
			geometry.Normal = math.normalizesafe(offset, _front);
			geometry.Axis = _axis;
			geometry.Pivot = pivot;
			geometry.EffectiveRadius = radius;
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
			if (SwitchWire) {
				var along = _moment * cos + _vertical * sin;
				var up = _vertical * cos - _moment * sin;
				var z = math.cross((double3)_front, (double3)_axis);
				var gz = math.dot(gravity, z);
				var loadForce = _mass * gravity + reaction + omega * omega * (along * (double3)_front + up * z);
				var normalLoad = math.length(math.cross(loadForce, _axis));
				var drag = _pin.Evaluate(da, h, normalLoad, out accepted, out var slope, Inertia, 0.0005, 0.3);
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
			var friction = _pin.Evaluate(da, h, load, out accepted, out var pinSlope, Inertia, Wire / 2, Spinner ? 0.1 : 0.3);
			tangent = 0.5 * h * h * (0.5 * gradient + pinSlope);
			return h * (torque + friction);
		}

		internal void Advance(ref PhysicsState state, int id, ref float angle, ref float rate,
			float min, float max, float dt, bool twoWay = false)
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
			} else {
				if (start == 0 && angle == 0 && (SwitchWire || math.abs(math.dot(state.Env.Gravity, _front)) < 1e-6f)) return;
				var g = (double3)state.Env.Gravity * (Speed / 0.01);
				for (var i = 0; i < 8; i++) {
					var impulse = Evaluate(angle, start, next, h, g, default, out var bearing, out var slope);
					var residual = Inertia * (start - next) + impulse;
					if (math.abs(residual) < 1e-13 || i == 7) {
						_pin = bearing;
						break;
					}
					next += residual / (Inertia + slope);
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
				var closed = math.cos(angle) < -math.cos(math.radians(_switch ? 31f : 30f));
				if (closed && !_switch) state.EventQueue.Enqueue(new EventData(EventId.SpinnerEventsSpin, id, true));
				_switch = closed;
			}
		}
	}
}
