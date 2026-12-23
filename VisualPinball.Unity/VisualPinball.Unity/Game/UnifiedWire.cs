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

using Unity.Collections;
using Unity.Mathematics;
using VisualPinball.Engine.Game;
using VisualPinball.Engine.VPT;
using VisualPinball.Unity.Collections;
using static VisualPinball.Unity.UnifiedContactLaw;

namespace VisualPinball.Unity
{
	// WireSwitchGroup::Part. Positions in the vertical plane of the wire
	// are (along the lane, up), measured from the pivot below the field.
	internal struct UnifiedWire
	{
		internal UnifiedHinge Hinge;
		internal double2 Peak;
		internal float Angle, Rate, Full;
		internal bool Moving;
		internal int Owner;
		private bool _closed;
		// A second ball can depress a returning wire. Preserve the
		// owner through the matching unhit, even if another ball joins.
		internal void Press(int ball)
		{
			if (!_closed) Owner = ball;
		}
		private float3 _axis, _lane, _up, _pivot;
		private int _clamp;
		private FixedList512Bytes<float2> _points;
		// Per-segment precomputed (dx, dy, length, invLenSq) for _points[i] -> _points[i+1].
		private FixedList512Bytes<float4> _segments;
		private const double Radius = 0.0005;
		private const double Pivot = -19.3;
		private const double InvLog3 = 1.0 / 1.0986122886681098;

		internal struct ProbeHit
		{
			internal double3 Normal, Lever, Local;
			internal double2 Foot;
			internal double Depth, IncomingSpeed;
			internal int Segment;
			internal bool Blocked;
		}

		// BodyStopPlace::Setup for SpringStopSteel (e = 0.2 at 0.1 m/s).
		private static readonly double[] StopTable = {
			0.579223932028, 0.516391014608, 0.451613456432, 0.386926962126,
			0.324478843821, 0.266258295333, 0.213845843782, 0.168246470822,
			0.129841527416, 0.0984542318724, 0.0734911602585, 0.054110491328
		};

		internal static double Restitution(double speed)
		{
			var u = math.clamp(math.log(math.max(1, speed * 1e4)) * InvLog3, 0, 11);
			var i = math.min((int)u, 10);
			return math.lerp(StopTable[i], StopTable[i + 1], u - i);
		}

		// WireShape::MakeCentreline, millimetres at the default 30 degree
		// bend step and 10 degree arch step. These parts have fixed sizes.
		// Keep the reference's named peak separate from the rounded bends.
		internal static bool Bake(ref ColliderReference colliders, ColliderInfo info, float4x4 frame, int shape)
		{
			// The centreline and wire gauge below are physical dimensions.
			if (!UnifiedBandGeometry.SupportsFrame(in frame)) return false;
			var wire = new UnifiedWire();
			double centre;
			double2 peak;
			double2[] points;
			switch (shape) {
				case TriggerShape.TriggerWireA:
					centre = 37.92755667;
					peak = new double2(32.56601982, 6.39385827);
					wire._clamp = 2;
					points = new double2[] {
						new(7.339567795, -17.35558631),
						new(21.5614802, -13.70717198),
						new(22.0456177, -13.46700139),
						new(22.39025715, -13.05071461),
						new(31.99585214, 5.304341197),
						new(32.43133199, 5.786408863),
						new(33.04569647, 5.997568084),
						new(33.68552462, 5.885087538),
						new(52.34993681, -2.597150939),
						new(52.80900453, -2.946318728),
						new(53.07183589, -3.459720131),
						new(53.08669488, -4.036296693),
						new(50.88575755, -15.01051534)
					};
					break;
				case TriggerShape.TriggerWireB:
					centre = 39.21656161;
					peak = new double2(38.56780325, 6.55661526);
					wire._clamp = 2;
					points = new double2[] {
						new(1.577763163, -17.97310008),
						new(19.99393618, -14.04298082),
						new(20.37783577, -13.89441331),
						new(20.69603865, -13.6332656),
						new(37.68788757, 5.562567214),
						new(38.09785992, 5.872459103),
						new(38.59588702, 5.999263387),
						new(39.10413803, 5.923163309),
						new(39.54318436, 5.656051659),
						new(60.98471126, -14.14078303),
						new(61.54214433, -14.44450519),
						new(72.87770293, -17.36598459)
					};
					break;
				case TriggerShape.TriggerWireC:
					centre = 30.06977294;
					peak = new double2(34.28489344, 8);
					wire._clamp = 2;
					points = new double2[] {
						new(7.339567795, -17.35558631),
						new(21.27879644, -13.77969018),
						new(21.73676834, -13.55970892),
						new(22.07544951, -13.1809939),
						new(22.24310992, -12.7013899),
						new(23.68391034, -2.449562218),
						new(23.81553654, -2.03525116),
						new(24.07639788, -1.687500567),
						new(34.28489344, 8)
					};
					break;
				case TriggerShape.TriggerWireD:
					centre = 41.20237183;
					peak = new double2(41.2, 5.8);
					wire._clamp = 2;
					points = new double2[] {
						new(6.591948439, -17.80860895),
						new(21.4976408, -14.43628036),
						new(22.01397187, -14.19051637),
						new(22.37489226, -13.74696909),
						new(28.03650215, -2.356887249),
						new(29.31174367, -0.2536504031),
						new(30.91981928, 1.607515617),
						new(32.8157079, 3.174503967),
						new(34.94633056, 4.403443858),
						new(37.25203645, 5.259928807),
						new(39.66827302, 5.719979906),
						new(42.12739316, 5.770717158),
						new(44.56054919, 5.410720079),
						new(46.89962032, 4.650067463),
						new(49.07911985, 3.510055214),
						new(51.0380286, 2.022600117),
						new(52.72150322, 0.2293462789),
						new(54.08241169, -1.819500787),
						new(55.0826528, -4.06657975),
						new(55.69422292, -6.448979408),
						new(55.9, -8.9),
						new(55.9, -13.5),
						new(56.07416698, -14.15),
						new(56.55, -14.62583302),
						new(57.2, -14.8),
						new(63.7, -14.8)
					};
					break;
				default:
					return false;
			}
			var lane = math.normalizesafe(frame.c1.xyz);
			wire._lane = lane;
			wire._axis = math.normalizesafe(math.cross(frame.c2.xyz, lane));
			wire._up = math.cross(lane, wire._axis);
			wire._pivot = frame.c3.xyz + (float)(0.001 / Length) * ((float)Pivot * math.normalize(frame.c2.xyz) - lane * (float)centre);
			wire.Peak = (peak - new double2(0, Pivot)) * 0.001;
			wire.Full = (float)(math.acos((wire.Peak.y - 0.001 * (peak.y + 3)) / math.length(wire.Peak))
				- math.atan2(wire.Peak.x, wire.Peak.y));
			double mass = 0, inertia = 0;
			var first = double2.zero;
			var low = frame.c3.xyz;
			var high = low;
			var previous = double2.zero;
			for (var i = 0; i < points.Length; i++) {
				var p = (points[i] - new double2(0, Pivot)) * 0.001;
				wire._points.Add((float2)p);
				var start = wire.World(p, 0);
				var end = wire.World(p, wire.Full);
				low = math.min(low, math.min(start, end));
				high = math.max(high, math.max(start, end));
				if (i > 0) {
					var segD = (float2)p - (float2)previous;
					var lenSq = math.lengthsq(segD);
					var segLen = math.sqrt(lenSq);
					wire._segments.Add(new float4(segD.x, segD.y, segLen, lenSq > 0 ? 1f / lenSq : 0f));
					var m = 7850 * math.PI * Radius * Radius * math.distance(p, previous);
					mass += m;
					first += 0.5 * m * (p + previous);
					inertia += m * (math.lengthsq(p) + math.dot(p, previous) + math.lengthsq(previous)) / 3;
				}
				previous = p;
			}
			wire.Hinge.BuildWire(wire._axis, lane, mass, first, inertia, wire.Peak, wire.Full);
			colliders.Wires.Add(info.ItemId, wire);
			var pad = (float)(0.001 / Length);
			colliders.Add(new Line3DCollider(low - pad, high + pad, info), float4x4.identity);
			return true;
		}

		private float3 World(double2 p, double angle)
		{
			math.sincos(angle, out var sn, out var cs);
			return _pivot + (float)((p.x * cs + p.y * sn) / Length) * _lane
				+ (float)((p.y * cs - p.x * sn) / Length) * math.cross(_lane, _axis);
		}

		internal double Drop(double angle)
		{
			if (angle == 0) return 0;
			math.sincos(angle, out var sn, out var cs);
			return Peak.y * (1 - cs) + Peak.x * sn;
		}

		internal void Advance(ref PhysicsState state, int id, float dt)
		{
			Advance(ref state, id, dt, (double3)state.Env.Gravity * (Speed / 0.01));
		}

		internal void Advance(ref PhysicsState state, int id, float dt, double3 g)
		{
			Hinge.Advance(ref state, id, ref Angle, ref Rate, 0, Full, dt, g);
			var drop = Drop(Angle);
			ref var trigger = ref state.TriggerStates.GetValueByRef(id);
			trigger.Movement.HeightOffset = -(float)(drop / Length);
			var closed = drop >= (_closed ? 0.0025 : 0.003);
			if (closed == _closed) return;
			_closed = closed;
			if (state.Balls.ContainsKey(Owner)) {
				if (closed) state.InsideOfs.SetInsideOf(id, Owner);
				else state.InsideOfs.SetOutsideOf(id, Owner);
			}
			state.EventQueue.Enqueue(new EventData(closed ? EventId.HitEventsHit : EventId.HitEventsUnhit, id, Owner, true));
		}

		// Integrate squared bending and twisting moments under a unit force.
		// Two-point Gauss integration is exact on each straight piece.
		private double Compliance(int segment, double2 contact, double3 force, out double across)
		{
			const double ei = 200e9 * math.PI * 1e-12 / 64;
			var sum = double4.zero;
			for (var i = _clamp; i <= segment; i++) {
				double2 a = _points[i];
				double2 d;
				double length;
				double2 b;
				if (i == segment) {
					b = contact;
					d = b - a;
					length = math.length(d);
				} else {
					var seg = _segments[i];
					b = _points[i + 1];
					d = new double2(seg.x, seg.y);
					length = seg.z;
				}
				if (length <= 1e-12) continue;
				var mid = contact - 0.5 * (a + b);
				var moment = mid * mid + d * d / 12;
				var mixed = mid.x * mid.y + d.x * d.y / 12;
				var twist = (mid.x * d.y - mid.y * d.x) / length;
				sum += length * new double4(moment.y, -mixed, moment.x, math.csum(moment) + 0.3 * twist * twist);
			}
			// The planar chain has no mixed terms with the out-of-plane
			// direction. Project onto the patch and take its stiffest axis.
			sum /= ei;
			var matrix = new double3x3(sum.x, sum.y, 0, sum.y, sum.z, 0, 0, 0, sum.w);
			var e = math.normalizesafe(math.cross(force, new double3(0, 0, 1)), new double3(1, 0, 0));
			var f = math.cross(force, e);
			var ce = math.mul(matrix, e);
			var a11 = math.dot(e, ce);
			var a12 = math.dot(f, ce);
			var a22 = math.dot(f, math.mul(matrix, f));
			across = math.max(0, 0.5 * (a11 + a22 - math.length(new double2(a11 - a22, 2 * a12))));
			return math.dot(force, math.mul(matrix, force));
		}

		internal bool ProbeGeometry(in BallState ball, ref float dt, out ProbeHit hit)
		{
			float3 along, vertical;
			if (Angle == 0) {
				along = _lane;
				vertical = _up;
			} else {
				math.sincos(Angle, out var sn, out var cs);
				along = cs * _lane - sn * _up;
				vertical = sn * _lane + cs * _up;
			}
			var delta = ball.Position - _pivot;
			var p = new float2(math.dot(delta, along), math.dot(delta, vertical)) * (float)Length;
			var closest = float.MaxValue;
			var foot = float2.zero;
			var segment = 0;
			var segCount = _segments.Length;
			for (var i = 0; i < segCount; i++) {
				var a = _points[i];
				var seg = _segments[i];
				var d = seg.xy;
				var q = a + math.saturate(math.dot(p - a, d) * seg.w) * d;
				var sq = math.distancesq(p, q);
				if (sq >= closest) continue;
				closest = sq;
				foot = q;
				segment = i;
			}
			var deltaSi = (double3)delta * Length;
			var offset = deltaSi - (double3)along * foot.x - (double3)vertical * foot.y;
			var len = math.length(offset);
			var n = len > 1e-19 ? offset / len : (double3)_up;
			var lever = math.cross((double3)_axis, deltaSi - n * (ball.Radius * Length));
			var speed = -math.dot((double3)ball.Velocity - Rate * lever / Length, n);
			var gap = (len - Radius) / Length - ball.Radius;
			if (gap > 0.001) {
				if (speed > 0 && gap <= speed * dt) dt = math.min(dt, math.max(0.0005f, (float)(gap / speed)));
				hit = default;
				return false;
			}
			dt = math.min(dt, 0.005f);
			var torque = -math.dot(lever, n);
			hit = new ProbeHit {
				Normal = n,
				Lever = lever,
				Local = new double3(math.dot(n, along), math.dot(n, vertical), math.dot(n, _axis)),
				Foot = foot,
				Depth = -gap * Length,
				IncomingSpeed = speed,
				Segment = segment,
				Blocked = Angle <= 0 && torque < 0 && Rate <= 0 || Angle >= Full && torque > 0 && Rate >= 0
			};
			return true;
		}

		internal void FinishProbe(double ballRadiusSi, in ProbeHit hit, ref UnifiedContact c)
		{
			c.Hinge = c.Wire = true;
			c.Normal = hit.Normal;
			c.Axis = _axis;
			c.Lever = hit.Lever;
			c.StartOmega = Rate * 100.0;
			c.Depth = hit.Depth;
			c.IncomingSpeed = hit.IncomingSpeed;
			c.InverseDriveMass = hit.Blocked ? 0 : 1 / Hinge.Inertia;
			var compliance = Compliance(hit.Segment, hit.Foot, hit.Local, out var across);
			c.Law = UnifiedContactLaw.Hinge(ballRadiusSi, compliance, across);
		}

		internal bool Probe(in BallState ball, ref UnifiedContact c, ref float dt)
		{
			if (!ProbeGeometry(in ball, ref dt, out var hit)) return false;
			FinishProbe(ball.Radius * Length, in hit, ref c);
			return true;
		}
	}
}
