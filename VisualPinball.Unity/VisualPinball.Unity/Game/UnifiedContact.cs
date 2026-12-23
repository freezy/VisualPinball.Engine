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
	internal struct UnifiedBall
	{
		internal int Id;
		internal int Parent, Offset, Head;
		internal int PrevStart, PrevEnd;
		internal bool NeedsProjection;
		internal int Entry;
		internal float3 Rotation;
		internal double Radius, InvMass, InvInertia, SqrtMass, SqrtTangentMass;
		internal double3 Velocity, Spin, StartVelocity, StartSpin;
		internal float3 Acceleration;
		internal double3 LastAcceleration, LastSpinAcceleration;

		internal UnifiedBall(in BallState ball, float3 acceleration)
		{
			Id = ball.Id;
			Entry = -1;
			Rotation = default;
			Parent = Offset = Head = -1;
			PrevStart = PrevEnd = 0;
			NeedsProjection = false;
			Radius = ball.Radius * Length;
			InvMass = ball.IsFrozen ? 0 : 1 / (ball.Mass * Mass);
			InvInertia = 2.5 * InvMass / (Radius * Radius);
			SqrtMass = InvMass > 0 ? math.sqrt(1 / InvMass) : 0;
			SqrtTangentMass = InvMass > 0 ? math.sqrt(1 / (InvMass + Radius * Radius * InvInertia)) : 0;
			Velocity = StartVelocity = ball.IsFrozen ? double3.zero : (double3)ball.Velocity * Speed;
			Spin = StartSpin = ball.IsFrozen ? double3.zero : (double3)ball.AngularMomentum * (100.0 / ball.Inertia);
			Acceleration = acceleration;
			LastAcceleration = LastSpinAcceleration = default;
		}

	}

	// Group::EdgeStops / EdgeApply. One search state per contact and solve
	// attempt. The accepted patch remembers only the resulting friction mode.
	internal struct UnifiedFrictionEdge
	{
		internal double3 Normal;
		internal double Depth, Hit;
		private double3 _trial, _slip;
		private double _drag, _limit, _limitSlope;
		private bool _set, _switched, _held;
		internal bool Sliding, Active, Fresh;

		internal void Begin(in UnifiedPatch initial)
		{
			_set = initial.HasMode;
			Sliding = initial.Sliding;
			Active = _held = _switched = false;
		}

		internal bool Read(double3 trial, double3 slip, double drag, double limit, double slope, double3 normal)
		{
			if (!_set || !Sliding && !_switched && !Active) {
				var over = (!_set && Fresh && math.lengthsq(slip) > 0) || math.lengthsq(trial) > limit * limit;
				if (_set && over) _switched = true;
				Sliding = over;
				_set = true;
			}
			Active = true;
			Normal = normal;
			_trial = trial;
			_slip = slip;
			_drag = drag;
			_limit = limit;
			_limitSlope = slope;
			return Sliding;
		}

		// First outward intersection of |a + s b| with the changing
		// Coulomb limit l + s dl. A sliding contact stops on reversal.
		internal double Find(double3 change, double depthChange)
		{
			Hit = 2;
			if (!Active || _held) return Hit;
			if (Sliding) {
				var dot = math.dot(change, _slip);
				if (dot < 0) Hit = -math.lengthsq(_slip) / dot;
				else if (math.lengthsq(_slip) < 1e-26 && math.lengthsq(change) > 0) Hit = 0;
			} else {
				var b = change * _drag;
				var dl = _limitSlope * depthChange;
				var qa = math.lengthsq(b) - dl * dl;
				var qb = 2 * (math.dot(_trial, b) - _limit * dl);
				var qc = math.lengthsq(_trial) - _limit * _limit;
				if (qc > 0) Hit = 0;
				else if (math.abs(qa) <= 1e-12 * (math.abs(qb) + math.abs(qc))) {
					if (qb > 0) Hit = -qc / qb;
				} else {
					var disc = qb * qb - 4 * qa * qc;
					if (disc >= 0) {
						var root = (math.sqrt(disc) - qb) / (2 * qa);
						if (root >= 0) Hit = root;
					}
				}
			}
			return _switched && !Sliding ? 2 : Hit;
		}

		internal void Apply(double fraction)
		{
			if (!Active || _held || Hit > fraction) return;
			// A second return to grip is held to prevent Newton cycling.
			_held = _switched;
			if (!_switched || Sliding) Sliding = !Sliding;
			_switched = true;
		}
	}

	// A material patch is carried only over consecutive steps of the same touch.
	// Keep the force as the patch grows, the displacement as it shrinks.
	internal struct UnifiedPatch
	{
		internal double3 Shear, Roll;
		internal double Twist, Stiffness, TiltStiffness;
		internal bool HasMode, Sliding;

		private static double3 Transport(double3 value, double3 from, double3 to)
		{
			// Shortest rotation carrying one normal to the other (Rodrigues).
			var axis = math.cross(from, to);
			return value + math.cross(axis, value) + math.cross(axis, math.cross(axis, value)) / (1 + math.dot(from, to));
		}

		internal void Turn(double3 from, double3 to)
		{
			if (math.all(from == to)) return;
			Shear = Transport(Shear, from, to);
			Roll = Transport(Roll, from, to);
		}

		internal static double3x3 Outer(double3 a, double3 b) => new(a * b.x, a * b.y, a * b.z);

		// Discrete spring gradient. During slip the shear force opposes
		// velocity. Tilt and twist return to their caps along the trial torque.
		// The stored stretch is changed only in the trial patch.
		private static double3 Spring(ref double3 stretch, double oldK, double k, double dk, double damping, double dd,
			double3 rate, double3x3 projection, double limit, double dLimit, double h, bool grip, bool jacobian, ref UnifiedFrictionEdge edge, double3 normal,
			out double3x3 rateSlope, out double3 depthSlope)
		{
			if (k > oldK) stretch *= oldK / k;
			var drag = 0.5 * k * h + damping;
			var trial = k * stretch + drag * rate;
			var sq = math.lengthsq(trial);
			if (grip ? !edge.Read(trial, rate, drag, limit, dLimit, normal) : sq <= limit * limit) {
				if (jacobian) {
					rateSlope = projection * drag;
					depthSlope = (0.5 * dk * h + dd) * rate + (k <= oldK ? dk * stretch : double3.zero);
				} else {
					rateSlope = default;
					depthSlope = default;
				}
				stretch += h * rate;
				if (grip && sq > limit * limit && k * k * math.lengthsq(stretch) > limit * limit)
					stretch *= limit / (k * math.length(stretch));
				return trial;
			}
			if (grip) {
				var held = k * math.length(stretch);
				if (held > limit) stretch *= limit / held;
				var speed = math.length(rate);
				if (speed > 1e-14) {
					var direction = rate / speed;
					if (jacobian) {
						rateSlope = (projection - Outer(direction, direction)) * (limit / speed);
						depthSlope = dLimit * direction;
					} else {
						rateSlope = default;
						depthSlope = default;
					}
					return limit * direction;
				}
				rateSlope = default;
				depthSlope = default;
				return default;
			}
			var norm = math.sqrt(sq);
			var axis = trial / norm;
			if (jacobian) {
				var dTrial = (0.5 * dk * h + dd) * rate + (k <= oldK ? dk * stretch : double3.zero);
				rateSlope = (projection - Outer(axis, axis)) * (drag * limit / norm);
				depthSlope = dLimit * axis + (limit / norm) * (dTrial - axis * math.dot(axis, dTrial));
			} else {
				rateSlope = default;
				depthSlope = default;
			}
			var value = limit * axis;
			stretch += (value - k * stretch) * (h / drag);
			return value;
		}

		// 2D tangent-plane spring for SolveTangent (normal = (0,0,+-1), constant load/depth).
		internal static double2 Spring2D(ref double2 stretch, double oldK, double k, double drag,
			double2 rate, double limit, double h, bool grip, ref UnifiedFrictionEdge edge, double3 normal,
			out double2x2 rateSlope)
		{
			if (k > oldK) stretch *= oldK / k;
			var trial = k * stretch + drag * rate;
			var sq = math.lengthsq(trial);
			if (grip ? !edge.Read(new double3(trial, 0), new double3(rate, 0), drag, limit, 0, normal) : sq <= limit * limit) {
				rateSlope = new double2x2(drag, 0, 0, drag);
				stretch += h * rate;
				if (grip && sq > limit * limit && k * k * math.lengthsq(stretch) > limit * limit)
					stretch *= limit / (k * math.length(stretch));
				return trial;
			}
			if (grip) {
				var held = k * math.length(stretch);
				if (held > limit) stretch *= limit / held;
				var speed = math.length(rate);
				if (speed > 1e-14) {
					var dir = rate / speed;
					var s = limit / speed;
					rateSlope = new double2x2(
						(1 - dir.x * dir.x) * s, -dir.x * dir.y * s,
						-dir.y * dir.x * s, (1 - dir.y * dir.y) * s);
					return limit * dir;
				}
				rateSlope = default;
				return default;
			}
			var norm = math.sqrt(sq);
			var axis = trial / norm;
			var sc = drag * limit / norm;
			rateSlope = new double2x2(
				(1 - axis.x * axis.x) * sc, -axis.x * axis.y * sc,
				-axis.y * axis.x * sc, (1 - axis.y * axis.y) * sc);
			var value = limit * axis;
			stretch += (value - k * stretch) * (h / drag);
			return value;
		}

		internal void FinalizeTangent(in UnifiedContactLaw law, double kt, double kr, double end, bool sliding)
		{
			HasMode = true;
			Sliding = sliding;
			if (end <= 0) {
				this = default;
				return;
			}
			var root = math.sqrt(end);
			Stiffness = law.ShearUnit * root;
			TiltStiffness = law.TiltUnit * root * end;
			Shear *= math.min(1, kt / Stiffness);
			var scale = math.min(1, kr / TiltStiffness);
			Roll *= scale;
			Twist *= scale;
		}

		internal void Evaluate(in UnifiedContactLaw law, in UnifiedLoad load, double3 normal, double3 slip,
			double3 spin, double sqrtMass, double sqrtTangentMass, double arm, double h, double end, bool jacobian, ref UnifiedResponse result, ref UnifiedFrictionEdge edge)
		{
			var mean = load.Mean;
			if (mean.y <= 0) {
				this = default;
				return;
			}
			var dp = load.MeanSlope;
			var axial = jacobian ? Outer(normal, normal) : default;
			var plane = jacobian ? double3x3.identity - axial : default;
			var shearUnit = law.ShearUnit;
			var tiltUnit = law.TiltUnit;
			var kt = shearUnit * mean.y;
			var kr = tiltUnit * mean.w;
			var grip = law.Friction * load.Normal;
			var dg = law.Friction * load.Slope;
			var drag = law.ShearDragUnit * sqrtTangentMass;
			var force = Spring(ref Shear, Stiffness, kt, shearUnit * dp.y, drag * mean.x, drag * dp.x,
				slip, plane, grip, dg, h, true, jacobian, ref edge, normal, out result.SlipSlope, out var df);
			HasMode = true;
			Sliding = edge.Sliding;
			var twistRate = math.dot(spin, normal);
			var tiltDrag = law.TiltDragUnit * arm * sqrtMass;
			var limit = load.Normal * arm * load.Rolling;
			var dLimit = jacobian ? arm * (load.Slope * load.Rolling + load.Normal * load.RollingSlope) : 0;
			var torque = Spring(ref Roll, TiltStiffness, kr, tiltUnit * dp.w, tiltDrag * mean.z, tiltDrag * dp.z,
				spin - twistRate * normal, plane, limit, dLimit, h, false, jacobian, ref edge, normal, out result.SpinSlope, out var dm);
			// Twist is scalar along the normal. A capped torque has no
			// derivative with respect to rate in this one-dimensional space.
			var twDrag = law.TwistDragUnit * arm * sqrtMass;
			var k = kr * TwistStiffness;
			if (kr > TiltStiffness) Twist *= TiltStiffness / kr;
			var dragTwist = 0.5 * k * h + twDrag * mean.z;
			var trial = k * Twist + dragTwist * twistRate;
			var cap = TwistLimit * grip * load.Radius;
			double dtw = 0;
			if (math.abs(trial) <= cap) {
				if (jacobian) {
					var dk = tiltUnit * TwistStiffness * dp.w;
					dtw = (0.5 * dk * h + twDrag * dp.z) * twistRate + (kr <= TiltStiffness ? dk * Twist : 0);
					result.SpinSlope += axial * dragTwist;
				}
				Twist += h * twistRate;
			} else {
				trial = math.sign(trial) * cap;
				if (jacobian) dtw = math.sign(trial) * TwistLimit * (dg * load.Radius + grip * load.RadiusSlope);
				Twist += (trial - k * Twist) * (h / dragTwist);
			}
			torque += normal * trial;
			result.Force -= force;
			result.Moment = -torque;
			if (jacobian) {
				result.ForceSlope -= df;
				result.MomentSlope = -dm - normal * dtw;
			}

			if (end <= 0) {
				this = default;
				return;
			}
			var root = math.sqrt(end);
			Stiffness = shearUnit * root;
			TiltStiffness = tiltUnit * root * end;
			Shear *= math.min(1, kt / Stiffness);
			var scale = math.min(1, kr / TiltStiffness);
			Roll *= scale;
			Twist *= scale;
		}
	}

	internal struct UnifiedResponse
	{
		internal double3 Force, Moment, ForceSlope, MomentSlope;
		internal double3x3 SlipSlope, SpinSlope;
	}

	internal struct UnifiedContact
	{
		internal int A, B, BallId, OtherId, ColliderId, ItemId;
		internal bool Kinematic, Bat, BatBase, Rod, Continuing, Used;
		internal bool Hinge, Spinner, Ring, Skirt, Disc, Wire, Cap, Blade;
		internal bool Linear => Rod || Ring || Plate || Cap || Blade;
		internal bool Rotating => Bat || Hinge || Disc;
		internal double StartLinearSpeed;
		internal int SlingIndex;
		internal int BandIndex; // one-based in the current contact buffer
		internal int Route; // one-based contact leading a shared cord
		internal bool Plate;
		internal double3 Normal, SurfaceVelocity, Lever, Axis;
		internal double Depth, IncomingSpeed, InverseDriveMass, StartOmega;
		internal double MeshGradient;
		private double _zero;
		internal double GeometricDepth => Depth + _zero;
		// Expected depth after integrating the last accepted relative motion.
		internal double KinematicEndDepth;
		internal double PlacementDepth;
		internal UnifiedContactLaw Law;
		internal UnifiedContactLaw.Start Start;
		internal UnifiedPatch Patch;
		internal UnifiedPatch Initial;
		internal int Next, Drive;
		internal double LoadImpulse;

		internal bool Carry(in UnifiedContact previous)
		{
			_zero = previous._zero;
			if (Kinematic) KinematicEndDepth = previous.KinematicEndDepth;
			Continuing = previous.LoadImpulse > 0;
			if (!Continuing) return false;
			if ((BandIndex > 0) != (previous.BandIndex > 0)) return false;
			Law = previous.Law;
			Initial = previous.Patch;
			Initial.Turn(previous.Normal, Normal);
			return true;
		}

		// Initial overlap at spawn or a seam is not stored elastic energy.
		internal void SetOrigin(bool found)
		{
			if (!found) _zero = math.max(0, Depth);
			_zero = math.clamp(Depth, 0, _zero);
			Depth -= _zero;
		}

		// Each Newton evaluation starts from the accepted patch. Writing a
		// trial here never changes the last accepted contact buffer.
		internal UnifiedResponse Evaluate(double end, double3 normal, double3 slip, double3 spin,
			double sqrtMass, double sqrtTangentMass, double radius, double h, bool jacobian, ref UnifiedFrictionEdge edge)
		{
			var load = Law.Load(ref Start, Depth, end, sqrtMass, h);
			if (MeshGradient > 0) {
				load.Normal *= MeshGradient;
				load.Slope *= MeshGradient;
			}
			var response = new UnifiedResponse();
			LoadImpulse = h * load.Normal;
			Patch = Initial;
			if (LoadImpulse <= 0 && load.Mean.y <= 0) {
				edge.Active = false;
				Patch = default;
				return response;
			}
			response.Force = load.Normal * normal;
			response.ForceSlope = load.Slope * normal;
			if (B >= 0) Patch.Turn(Normal, normal);
			Patch.Evaluate(in Law, in load, normal, slip, spin, sqrtMass, sqrtTangentMass, radius, h, end, jacobian, ref response, ref edge);
			if (B >= 0) Patch.Turn(normal, Normal);
			return response;
		}
	}
}
