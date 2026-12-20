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
		internal int Entry;
		internal float3 Rotation;
		internal double Radius, InvMass, InvInertia;
		internal double3 Velocity, Spin, StartVelocity, StartSpin;
		internal float3 Acceleration;

		internal UnifiedBall(in BallState ball, float3 acceleration)
		{
			Id = ball.Id;
			Entry = -1;
			Rotation = default;
			Parent = Offset = Head = -1;
			Radius = ball.Radius * Length;
			InvMass = ball.IsFrozen ? 0 : 1 / (ball.Mass * Mass);
			InvInertia = 2.5 * InvMass / (Radius * Radius);
			Velocity = StartVelocity = ball.IsFrozen ? double3.zero : (double3)ball.Velocity * Speed;
			Spin = StartSpin = ball.IsFrozen ? double3.zero : (double3)ball.AngularMomentum * (100.0 / ball.Inertia);
			Acceleration = acceleration;
		}

	}

	// A material patch is carried only over consecutive steps of the same touch.
	// Keep the force as the patch grows, the displacement as it shrinks.
	internal struct UnifiedPatch
	{
		internal double3 Shear, Roll;
		internal double Twist, Stiffness, TiltStiffness;

		private static double3 Transport(double3 value, double3 from, double3 to)
		{
			// Shortest rotation carrying one normal to the other (Rodrigues).
			var axis = math.cross(from, to);
			return value + math.cross(axis, value) + math.cross(axis, math.cross(axis, value)) / (1 + math.dot(from, to));
		}

		internal void Turn(double3 from, double3 to)
		{
			Shear = Transport(Shear, from, to);
			Roll = Transport(Roll, from, to);
		}

		internal static double3x3 Outer(double3 a, double3 b) => new(a * b.x, a * b.y, a * b.z);

		// Discrete spring gradient. During slip the shear force opposes
		// velocity. Tilt and twist return to their caps along the trial torque.
		// The stored stretch is changed only in the trial patch.
		private static double3 Spring(ref double3 stretch, double oldK, double k, double dk, double damping, double dd,
			double3 rate, double3x3 projection, double limit, double dLimit, double h, bool grip,
			out double3x3 rateSlope, out double3 depthSlope)
		{
			if (k > oldK) stretch *= oldK / k;
			var drag = 0.5 * k * h + damping;
			var trial = k * stretch + drag * rate;
			var dTrial = (0.5 * dk * h + dd) * rate;
			if (k <= oldK) dTrial += dk * stretch;
			var sq = math.lengthsq(trial);
			if (sq <= limit * limit) {
				rateSlope = projection * drag;
				depthSlope = dTrial;
				stretch += h * rate;
				return trial;
			}
			if (grip) {
				var held = k * math.length(stretch);
				if (held > limit) stretch *= limit / held;
				var speed = math.length(rate);
				if (speed > 1e-14) {
					var direction = rate / speed;
					rateSlope = (projection - Outer(direction, direction)) * (limit / speed);
					depthSlope = dLimit * direction;
					return limit * direction;
				}
			}
			var norm = math.sqrt(sq);
			var axis = trial / norm;
			rateSlope = (projection - Outer(axis, axis)) * (drag * limit / norm);
			depthSlope = dLimit * axis + (limit / norm) * (dTrial - axis * math.dot(axis, dTrial));
			var value = limit * axis;
			stretch += (value - k * stretch) * (h / drag);
			return value;
		}

		internal void Evaluate(in UnifiedContactLaw law, in UnifiedLoad load, double3 normal, double3 slip,
			double3 spin, double mass, double tangentMass, double arm, double h, double end, ref UnifiedResponse result)
		{
			var mean = load.Mean;
			if (mean.y <= 0 || load.Normal <= 0) {
				this = default;
				return;
			}
			var dp = load.MeanSlope;
			var axial = Outer(normal, normal);
			var plane = double3x3.identity - axial;
			var shearUnit = law.ShearUnit;
			var tiltUnit = law.Hertz * law.Radius;
			var kt = shearUnit * mean.y;
			var kr = tiltUnit * mean.w;
			var grip = law.Friction * load.Normal;
			var dg = law.Friction * load.Slope;
			var drag = law.ShearLoss * math.sqrt(shearUnit * tangentMass);
			var force = Spring(ref Shear, Stiffness, kt, shearUnit * dp.y, drag * mean.x, drag * dp.x,
				slip, plane, grip, dg, h, true, out result.SlipSlope, out var df);
			var twistRate = math.dot(spin, normal);
			var tiltDrag = law.ShearLoss * arm * math.sqrt(tiltUnit * 1.4 * mass);
			var limit = load.Normal * arm * load.Rolling;
			var dLimit = arm * (load.Slope * load.Rolling + load.Normal * load.RollingSlope);
			var torque = Spring(ref Roll, TiltStiffness, kr, tiltUnit * dp.w, tiltDrag * mean.z, tiltDrag * dp.z,
				spin - twistRate * normal, plane, limit, dLimit, h, false, out result.SpinSlope, out var dm);
			// Twist is scalar along the normal. A capped torque has no
			// derivative with respect to rate in this one-dimensional space.
			var twDrag = law.ShearLoss * arm * math.sqrt(TwistStiffness * tiltUnit * 0.4 * mass);
			var k = kr * TwistStiffness;
			var dk = tiltUnit * TwistStiffness * dp.w;
			if (kr > TiltStiffness) Twist *= TiltStiffness / kr;
			var dragTwist = 0.5 * k * h + twDrag * mean.z;
			var trial = k * Twist + dragTwist * twistRate;
			var cap = TwistLimit * grip * load.Radius;
			double dtw;
			if (math.abs(trial) <= cap) {
				dtw = (0.5 * dk * h + twDrag * dp.z) * twistRate + (kr <= TiltStiffness ? dk * Twist : 0);
				result.SpinSlope += axial * dragTwist;
				Twist += h * twistRate;
			} else {
				trial = math.sign(trial) * cap;
				dtw = math.sign(trial) * TwistLimit * (dg * load.Radius + grip * load.RadiusSlope);
				Twist += (trial - k * Twist) * (h / dragTwist);
			}
			torque += normal * trial;
			result.Force -= force;
			result.Moment = -torque;
			result.ForceSlope -= df;
			result.MomentSlope = -dm - normal * dtw;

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
		internal double PlateForce, PlateSlope;
	}

	internal struct UnifiedContact
	{
		internal int A, B, BallId, OtherId, ColliderId, ItemId;
		internal bool Kinematic, Bat, Rod, Continuing, Used;
		internal double StartLinearSpeed;
		internal int SlingIndex;
		internal int BandIndex; // one-based in the current contact buffer
		internal double BandWeight, BandSpan, PlatePosition;
		internal double3 Normal, SurfaceVelocity, Lever, Axis;
		internal double Depth, IncomingSpeed, InverseDriveMass, StartOmega;
		private double _zero;
		internal UnifiedContactLaw Law;
		internal UnifiedContactLaw.Start Start;
		internal UnifiedPatch Patch;
		internal UnifiedPatch Initial;
		internal int Next, Drive;
		internal double LoadImpulse;

		internal void Carry(in UnifiedContact previous)
		{
			_zero = previous._zero;
			Continuing = previous.LoadImpulse > 0;
			if (!Continuing) return;
			if ((BandIndex > 0) != (previous.BandIndex > 0)) return;
			Law = previous.Law;
			Initial = previous.Patch;
			Initial.Turn(previous.Normal, Normal);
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
			double mass, double tangentMass, double radius, double h, double plateEnd, double plateStart)
		{
			var load = Law.Load(in Start, Depth, end, mass, h);
			var response = new UnifiedResponse();
			if (SlingIndex > 0) {
				var plate = Law.NormalLoad(new UnifiedContactLaw.Start(in Law, plateStart), plateStart, plateEnd, mass, h, out var plateSlope);
				UnifiedSling.BandLoad(BandSpan, BandWeight, Depth, end, h, out load.Normal, out load.Slope);
				response.PlateForce = plate;
				response.PlateSlope = plateSlope;
				load.Normal += plate;
			}
			LoadImpulse = h * load.Normal;
			Patch = Initial;
			if (LoadImpulse <= 0) {
				Patch = default;
				return response;
			}
			response.Force = load.Normal * normal;
			response.ForceSlope = load.Slope * normal;
			if (B >= 0) Patch.Turn(Normal, normal);
			Patch.Evaluate(in Law, in load, normal, slip, spin, mass, tangentMass, radius, h, end, ref response);
			if (B >= 0) Patch.Turn(normal, Normal);
			return response;
		}
	}
}
