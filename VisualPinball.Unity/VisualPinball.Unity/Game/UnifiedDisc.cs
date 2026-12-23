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

using System.Runtime.InteropServices;
using Unity.Mathematics;
using static VisualPinball.Unity.UnifiedContactLaw;

namespace VisualPinball.Unity
{
	// DiscGroup::Motor. The visual scale converts VPE's speed units to an
	// angular rate. Use the same physical rate for contact and rendering.
	internal struct UnifiedDisc
	{
		private const double Friction = 0.02, Sliding = 0.85 * Friction;
		private const double Shaft = 0.003175;
		private const double Torsion = 79e9 * 0.5 * math.PI * Shaft * Shaft * Shaft * Shaft / 0.030;
		private const double InvTorsion = 1.0 / Torsion;
		private double _rated, _up, _down, _drag, _coast, _torque, _shaftDrag;
		private double _scale, _angle;
		private UnifiedPin _shaft;
		[MarshalAs(UnmanagedType.U1)]
		private bool _freewheel;
		internal double Rate, Inertia, Radius;
		internal bool Ready => Inertia > 0;
		internal UnifiedPin ShaftPin => _shaft;
		internal double Drive, Damping;

		internal struct ProbeHit
		{
			internal float3 Point, Normal;
			internal double Depth, IncomingSpeed, EffectiveRadius;
			internal bool RimBlend;
		}

		private void Derive(double radius, double rated, double up, double down)
		{
			Radius = radius;
			_rated = rated;
			_up = up;
			_down = down;
			var plate = 0.5 * 7850 * math.PI * 0.003175 * radius * radius * radius * radius;
			var inferred = Sliding * down / (0.95 * rated);
			Inertia = math.max(plate, inferred);
			_shaftDrag = 0.4 * math.sqrt(Torsion * Inertia);
			_drag = 3 * Inertia / up;
			_torque = _drag * rated + Sliding;
			_coast = 0;
			if (plate <= inferred) return;
			// The disc alone weighs more than the coast time suggests.
			// Find the additional viscous drag giving 5% speed at ramp-down.
			var lo = 1e-9;
			var hi = 1000 * Inertia;
			for (var i = 0; i < 48; i++) {
				var b = math.sqrt(lo * hi);
				var coast = Inertia / b * math.log((rated + Sliding / b) / (0.05 * rated + Sliding / b));
				if (coast > down) lo = b;
				else hi = b;
			}
			_coast = math.min(_drag, hi);
		}

		internal void Configure(in TurntableState table)
		{
			// Recalibrate from the public speed on live edits. Use the same
			// physical scale for hidden artwork as on a fresh load.
			var scale = math.radians(table.VisualSpeedFactor > 0 ? (double)table.VisualSpeedFactor : 4);
			if (!Ready || scale != _scale) {
				_scale = scale;
				Rate = table.Speed * scale;
			}
			if (!Ready) _angle = math.radians((double)table.RotationAngle);
			var max = math.abs((double)table.MaxSpeed);
			var rated = max > 0 ? max * _scale : 250 * (2 * math.PI / 60);
			var up = table.SpinUp > 0 && max > 0 ? max / table.SpinUp : 1;
			var down = table.SpinDown > 0 && max > 0 ? max / table.SpinDown : 4;
			var radius = table.Radius * Length;
			if (radius != Radius || _rated != rated || _up != up || _down != down) Derive(radius, rated, up, down);
			// Keep a finite inertia for contact even with a disabled ramp.
			_freewheel = (table.MotorOn ? table.SpinUp : table.SpinDown) <= 0;
			Drive = table.MotorOn && !_freewheel ? math.sign(table.TargetSpeed) * _torque : 0;
			Damping = Drive != 0 ? _drag : _coast;
		}

		// The authored turntable marks a circular region of the playfield.
		// Reuse its collider for a flush face. A raised disc also has a rim.
		internal static bool OnFace(in TurntableState table, float3 p) => table.Radius > 0
			&& math.abs(p.z - table.Height) < 0.01f && math.distancesq(p.xy, table.Position) <= table.Radius * table.Radius;

		internal static void Attach(in TurntableState table, int id, float3 point, in UnifiedContactLaw law, ref UnifiedContact c)
		{
			c.Disc = true;
			c.ItemId = id;
			c.Axis = new double3(0, 0, 1);
			var r = point.xy - table.Position;
			c.Lever = new double3(-r.y, r.x, 0) * Length;
			c.StartOmega = table.Disc.Rate;
			c.InverseDriveMass = 1 / table.Disc.Inertia;
			c.Law = law;
		}

		internal static bool ProbeGeometry(in TurntableState table, in BallState ball, float dt, out ProbeHit hit)
		{
			var delta = ball.Position.xy - table.Position;
			var deltaSq = math.lengthsq(delta);
			var outer = table.Radius + ball.Radius + dt * math.length(ball.Velocity.xy);
			if (deltaSq > outer * outer) {
				hit = default;
				return false;
			}
			var r = math.sqrt(deltaSq);
			var radial = r > 1e-19f ? delta / r : new float2(1, 0);
			var top = table.Height;
			var bottom = top - (float)(Shaft / Length);
			var z = ball.Position.z;
			var point = new float3(table.Position + radial * math.min(r, table.Radius), math.clamp(z, bottom, top));
			var diff = ball.Position - point;
			var distance = math.length(diff);
			var n = distance > 1e-19f ? diff / distance : new float3(0, 0, 1);
			hit = new ProbeHit {
				Point = point,
				Normal = n,
				Depth = (ball.Radius - distance) * Length,
				IncomingSpeed = -math.dot(ball.Velocity, n),
				EffectiveRadius = ball.Radius * Length,
				RimBlend = r > table.Radius && (z > top || z < bottom)
			};
			return true;
		}

		internal static double RimEffectiveRadius(double radius, float3 n)
		{
			var angle = math.acos(math.min(1, math.max(math.abs(n.z), math.length(n.xy))));
			var blend = math.saturate((math.degrees(angle) - 5) / 10);
			return radius / math.sqrt(1 + blend * radius / 0.001);
		}

		internal double Evaluate(double end, double h, out UnifiedPin pin, out double tangent)
		{
			if (_freewheel) {
				pin = default;
				tangent = 0;
				return 0;
			}
			var move = 0.5 * h * (Rate + end);
			var start = _shaft.Stretch * math.min(1, _shaft.Stiffness * InvTorsion);
			var limit = _shaft.Sliding ? Sliding : Friction;
			var torque = UnifiedPin.SpringPrepared(move, 1.0 / h, Torsion, _shaftDrag, start, limit, out pin, out var slope);
			tangent = 0.5 * h * (Damping + h * slope);
			return h * (Drive + torque) - Damping * move;
		}

		// The free-step residual is piecewise-linear and strictly decreasing in end (constant
		// Torsion, _shaftDrag, Inertia, Damping and Drive), so its root is exact in closed form.
		internal static void Free(ref TurntableState table, double h)
		{
			ref var disc = ref table.Disc;
			if (disc.Rate == 0 && disc.Drive == 0 && disc._shaft.Stretch == 0) return;
			if (disc._freewheel) {
				Accept(ref table, disc.Rate, default, h);
				return;
			}
			var start = disc._shaft.Stretch * math.min(1, disc._shaft.Stiffness * InvTorsion);
			var limit = disc._shaft.Sliding ? Sliding : Friction;
			var slope = 0.5 * Torsion + disc._shaftDrag / h;
			var halfHDamp = 0.5 * h * disc.Damping;
			var halfHSlope = 0.5 * h * h * slope;
			var aStick = disc.Inertia + halfHDamp + halfHSlope;
			var end = ((disc.Inertia - halfHDamp - halfHSlope) * disc.Rate + h * (disc.Drive - Torsion * start)) / aStick;
			var move = 0.5 * h * (disc.Rate + end);
			var trial = -Torsion * start - slope * move;
			UnifiedPin pin;
			if (math.abs(trial) <= limit) {
				pin = new UnifiedPin { Stiffness = Torsion, Sliding = false, Stretch = start + move };
			} else {
				var torque = trial > limit ? limit : -limit;
				var aSlide = disc.Inertia + halfHDamp;
				end = ((disc.Inertia - halfHDamp) * disc.Rate + h * (disc.Drive + torque)) / aSlide;
				pin = new UnifiedPin { Stiffness = Torsion, Sliding = true, Stretch = start + (-torque - Torsion * start) / slope };
			}
			Accept(ref table, end, in pin, h);
		}

		internal static void Accept(ref TurntableState table, double end, in UnifiedPin pin, double h)
		{
			ref var disc = ref table.Disc;
			disc._shaft = pin;
			// This angle drives only the artwork. Keep it fixed while hidden
			// so resuming the animation does not replay the shaft's travel.
			if (table.VisualSpeedFactor > 0) {
				disc._angle += 0.5 * h * (disc.Rate + end);
				disc._angle -= (2 * math.PI) * math.floor(disc._angle / (2 * math.PI));
				table.RotationAngle = (float)math.degrees(disc._angle);
			}
			disc.Rate = end;
			table.Speed = (float)(end / disc._scale);
		}
	}
}
