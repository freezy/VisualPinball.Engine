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
	// BumperGroup::Part. The bottom of the bumper is at the local playfield.
	// Positive ring travel is down. Skirt tilt is a rotation vector about
	// the top centre. The stem follows the tilt without its own inertia.
	internal struct UnifiedBumper
	{
		internal const double RingMass = 0.105, Stroke = 0.010;
		internal const double TiltWeight = 1.874e-6;
		private const double Seat = 0.1 * math.PI / 180;
		private const double Clearance = 0.00318, Pivot = Clearance + 0.00227;
		private const double Radius = 0.03175;
		internal double Drop, Rate, Current;
		internal double2 Tilt;
		private double _pulse, _rim, _limit, _spring;
		private int _owner;
		internal bool Closed;
		private bool _pending;
		internal bool Ready => _rim > 0;
		internal bool Active => _pulse > 0 || Current > 1e-8 || Drop > 0 || Rate != 0;
		internal bool Moving => Active || math.lengthsq(Tilt) > 0;

		internal void Build(double radius)
		{
			_rim = math.max(0.004, radius - 0.00025);
			_limit = math.asin(Clearance / _rim);
			_spring = 0.38 / _limit - 0.02 / math.sqrt(_limit * _limit + Seat * Seat);
		}

		internal void Fire()
		{
			_pending = false;
			if (_pulse <= 0) _pulse = 0.04;
		}

		internal void CycleStart()
		{
			if (_pending) Fire();
		}

		internal void LimitStep(ref float dt)
		{
			if (!Active) return;
			dt = math.min(dt, 0.02f);
			if (_pulse > 1e-9) dt = math.min(dt, (float)(_pulse * 100));
			if (Rate == 0) return;
			var t = (Rate > 0 ? Stroke - Drop : -Drop) / Rate;
			if (t > 1e-9) dt = math.min(dt, (float)(100 * t));
		}

		internal double RingImpulse(double end, double h, double gravity, out double current, out double tangent)
		{
			var dx = 0.5 * h * (Rate + end);
			current = Current;
			var force = UnifiedSling.Coil(Stroke - Drop, math.clamp(dx, -Drop, Stroke - Drop), _pulse > 0, ref current, h);
			tangent = 0.5 * h * (0.5 + 50 * h);
			return h * (force - 1.6 - 100 * (Drop + 0.5 * dx) - RingMass * gravity) - 0.5 * dx;
		}

		internal void AcceptRing(double end, double current, double h, double gravity)
		{
			Drop += 0.5 * h * (Rate + end);
			Rate = end;
			Current = current;
			_pulse -= h;
			if (_pulse < 1e-8) _pulse = 0;
			var top = Drop <= 1e-9 && end < 0;
			var bottom = Drop >= Stroke - 1e-9 && end > 0;
			if (!top && !bottom) return;
			Drop = top ? 0 : Stroke;
			var rebound = (top ? 0.4 : 0.3) * math.abs(end);
			var force = RingImpulse(0, h, gravity, out _, out _) / h;
			var acceleration = (top ? -force : force) / RingMass;
			// A hop shorter than the Hertz impact duration stays on the stop.
			var stiffness = 4.0 / 3 * math.sqrt(0.005) * (top ? 40e6 : 200e9 / 1.82);
			if (acceleration > 0 && 2 * rebound < acceleration * 2.94 * math.pow(1.25 * RingMass / stiffness, 0.4)
				* math.pow(math.max(1e-15, rebound), -0.2)) rebound = 0;
			Rate = top ? rebound : -rebound;
		}

		internal void FreeRing(double h, double gravity)
		{
			var end = Rate;
			for (var i = 0; i < 10; i++) {
				var impulse = RingImpulse(end, h, gravity, out var current, out var tangent);
				if (Rate == 0 && (Drop == 0 && impulse <= 0 || Drop == Stroke && impulse >= 0)) {
					AcceptRing(0, current, h, gravity);
					return;
				}
				var residual = RingMass * (Rate - end) + impulse;
				if (math.abs(residual) <= 1e-13 || i == 9) {
					AcceptRing(end, current, h, gravity);
					return;
				}
				end += residual / (RingMass + tangent);
			}
		}

		// Exact radial potential difference divided by the change in squared
		// tilt. Use twice the mean rate as the unknown, so the contact rows
		// have the same midpoint factor as the other drives.
		internal double2 TiltImpulse(double2 end, double h, out double2x2 tangent)
		{
			var step = 0.5 * h * end;
			var next = Tilt + step;
			var a = math.sqrt(math.lengthsq(Tilt) + Seat * Seat);
			var b = math.sqrt(math.lengthsq(next) + Seat * Seat);
			var k = h * _rim * (0.02 / (a + b) + 0.5 * _spring);
			var loss = 1.9 * _rim * _rim;
			var grad = -h * _rim * 0.02 / (b * (a + b) * (a + b)) * next;
			var sum = Tilt + next;
			var diag = (k + loss) * double2x2.identity;
			var jac = diag + new double2x2(grad.x * sum, grad.y * sum);
			var impulse = k * sum + loss * step;
			// The rim can slide round the playfield at full tilt. Resist
			// only the outward component, then project the accepted pose.
			var beta = math.length(next);
			if (beta > _limit) {
				var axis = next / beta;
				const double stop = 200;
				impulse += stop * (beta - _limit) * axis;
				jac += stop * ((1 - _limit / beta) * double2x2.identity + (_limit / beta) * new double2x2(axis.x * axis, axis.y * axis));
			}
			tangent = 0.5 * h * jac;
			return -impulse;
		}

		internal bool NearRimStop => math.lengthsq(Tilt) >= 0.81 * _limit * _limit;

		internal void AcceptTilt(double2 end, double h)
		{
			Tilt += 0.5 * h * end;
			var beta = math.length(Tilt);
			if (beta > _limit) Tilt *= _limit / beta;
			if (beta < 1e-9) Tilt = default;
		}

		internal void FreeTilt(double h)
		{
			var end = double2.zero;
			for (var i = 0; i < 6; i++) {
				var residual = TiltImpulse(end, h, out var k);
				if (math.lengthsq(residual) < 1e-32) break;
				end += math.mul(math.inverse(k), residual);
			}
			AcceptTilt(end, h);
		}

		internal void Switch(ref PhysicsState state, int id, int ball, bool wired)
		{
			math.sincos(math.length(Tilt), out var sin, out var cos);
			var closed = 0.04489 * (sin + cos - 1) >= 0.00079375;
			if (Closed == closed) return;
			Closed = closed;
			if (closed) {
				_owner = ball;
				if (wired && _pulse == 0) _pending = true;
				state.InsideOfs.SetInsideOf(id, ball);
			} else if (state.Balls.ContainsKey(_owner)) {
				state.InsideOfs.SetOutsideOf(id, _owner);
			}
			state.EventQueue.Enqueue(new EventData(closed ? EventId.HitEventsHit : EventId.HitEventsUnhit, id, _owner, true));
		}

		private static double3 Rotate(double3 v, double2 tilt)
		{
			var angle = math.length(tilt);
			if (angle < 1e-12) return v;
			var axis = new double3(tilt / angle, 0);
			math.sincos(angle, out var sin, out var cos);
			return cos * v + sin * math.cross(axis, v) + (1 - cos) * math.dot(axis, v) * axis;
		}

		// contactbumper.h's surface of revolution. The skirt tapers from
		// its inner lip to a rounded rim. The steel sheet has constant gauge.
		internal void Probe(bool ring, in CircleCollider circle, in BallState ball, ref UnifiedContact c)
		{
			var pos = (double3)(ball.Position - new float3(circle.Center, circle.ZLow)) * Length;
			var pivot = new double3(0, 0, Pivot);
			var local = ring ? pos : Rotate(pos - pivot, -Tilt);
			var radial = math.length(local.xy);
			var dir = math.normalizesafe(local.xy, new double2(1, 0));
			var p = new double2(radial, local.z);
			var scale = circle.Radius * Length / Radius;
			var a = ring ? new double2(0.0225 * scale, 0.0221875 - Drop) : new double2(0.02245 * scale, 0);
			var b = ring ? new double2(Radius * scale, 0.0298875 - Drop) : new double2(_rim, -0.00202);
			var span = math.length(b - a);
			var tangent = (b - a) / span;
			var start = ring ? 0.00095 * tangent.x : 0;
			var taper = ring ? 0 : 0.00025 / span;
			var along = math.dot(p - a, tangent);
			var distance = math.length(p - a - along * tangent);
			var s = math.clamp(along + distance * taper / math.sqrt(1 - taper * taper), 0, span);
			var centre = a + tangent * s;
			var round = start + taper * s;
			if (!ring && radial < a.x && math.abs(p.y) < math.length(p - centre) - round) {
				centre = new double2(math.max(0.019 * scale, radial), 0);
				round = 0;
			}
			var n = math.normalizesafe(p - centre, new double2(0, 1));
			var normal = new double3(dir * n.x, n.y);
			var radius = ball.Radius * Length;
			c.Depth = radius + round - math.length(p - centre);
			c.Normal = ring ? normal : Rotate(normal, Tilt);
			var curvature = 1 / radius + n.x / math.max(0.0001, centre.x + n.x * round);
			if ((s == 0 || s == span) && round > 0) curvature += 1 / round;
			var effective = 1 / math.max(1 / (50 * radius), curvature);
			c.Law = ring ? UnifiedContactLaw.BumperRing(effective) : UnifiedContactLaw.Create(VisualPinball.Engine.VPT.ItemType.Bumper, effective);
			c.IncomingSpeed = -math.dot((double3)ball.Velocity, c.Normal);
			if (ring) {
				c.Ring = true;
				c.Axis = new double3(0, 0, -1);
				c.StartLinearSpeed = Rate;
				c.IncomingSpeed -= Rate * c.Normal.z / Speed;
				if (Rate != 0 || Drop > 0 && Drop < Stroke || (Drop == 0 ? c.Normal.z > 0 : c.Normal.z < 0)) c.InverseDriveMass = 1 / RingMass;
			} else {
				c.Skirt = true;
				c.Lever = pos - pivot - radius * c.Normal;
				c.InverseDriveMass = 1 / TiltWeight;
			}
		}
	}
}
