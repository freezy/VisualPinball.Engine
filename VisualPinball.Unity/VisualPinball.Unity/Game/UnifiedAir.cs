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
using VisualPinball.Engine.VPT;
using static VisualPinball.Unity.UnifiedContactLaw;

namespace VisualPinball.Unity
{
	// The fork's default 2000-turn air-core winding. Axis is the normal
	// of the coil's end faces. Distances and forces are in SI.
	internal struct UnifiedAir
	{
		internal const double Amps = 1.3343949919003, Tau = 0.0033329950863099;
		internal const int Size = 128, Channels = 10;
		internal const double Reach = 0.127;
		internal double3 Centre, Axis;
		internal double Current;
		internal int Item;
		internal bool Stop;

		internal double3 Pull(in NativeArray<float> grid, double3 position, double radius, bool jacobian,
			out double3x3 slope, out double3 field)
		{
			slope = default;
			field = default;
			var p = position - Centre;
			if (Current == 0 || math.lengthsq(p) >= Reach * Reach) return 0;
			var z = math.dot(p, Axis);
			var r = p - z * Axis;
			var rr = math.length(r);
			var u = rr > 1e-9 ? r / rr : double3.zero;
			var f = 1000 * new double2(math.abs(z), rr);
			var cell = (int2)f;
			if (math.any(cell >= Size - 1)) return 0;
			var w = f - cell;
			var start = (cell.x * Size + cell.y) * Channels;
			var factor = radius * radius * radius;
			double2 g = 0, dz = 0, dr = 0, b = 0, bz = 0, br = 0;
			for (var k = 0; k < Channels; k += 2) {
				var i = start + k;
				var j = i + Size * Channels;
				var a = new double2(grid[i], grid[i + 1]);
				var c = new double2(grid[i + Channels], grid[i + Channels + 1]);
				var d = new double2(grid[j], grid[j + 1]);
				var e = new double2(grid[j + Channels], grid[j + Channels + 1]);
				var v = math.lerp(math.lerp(a, c, w.y), math.lerp(d, e, w.y), w.x);
				var vz = jacobian ? 1000 * math.lerp(d - a, e - c, w.y) : double2.zero;
				var vr = jacobian ? 1000 * math.lerp(c - a, e - d, w.x) : double2.zero;
				if (k == 8) {
					b = v;
					bz = vz;
					br = vr;
				} else {
					g += factor * v;
					dz += factor * vz;
					dr += factor * vr;
					factor *= radius * radius;
				}
			}
			var sign = z < 0 ? -1 : 1;
			field = Current * (b.x * Axis + sign * b.y * u);
			var magnitude = math.length(field);
			const double saturation = 4e-7 * math.PI_DBL * 1.35e6 / 3;
			var scale = Current * Current;
			if (magnitude > saturation) {
				scale *= saturation / magnitude;
				dz -= g * (math.dot(b, bz) / math.lengthsq(b));
				dr -= g * (math.dot(b, br) / math.lengthsq(b));
			}
			if (jacobian) {
				var across = rr > 1e-9 ? g.y / rr : dr.y;
				slope = scale * (across * double3x3.identity
					+ UnifiedPatch.Outer(Axis, (dz.x - across) * Axis + sign * dr.x * u)
					+ UnifiedPatch.Outer(u, sign * dz.y * Axis + (dr.y - across) * u));
			}
			return scale * (sign * g.x * Axis + g.y * u);
		}

		// Closest point on the annular winding block or optional stop.
		// Keep the bore analytic to avoid a faceted wall under a rolling ball.
		internal bool Probe(in BallState ball, int index, bool stop, out UnifiedContact c)
		{
			c = default;
			const double inner = 0.0144125, outer = 0.0279375, half = 0.0215875;
			var p = (double3)ball.Position * Length - Centre;
			var z = math.dot(p, Axis);
			var radial = p - z * Axis;
			var r = math.length(radial);
			var dr = stop ? math.max(0, r - inner) : r - math.clamp(r, inner, outer);
			var dz = stop ? z - 0.02 : z - math.clamp(z, -half, half);
			var d = math.sqrt(dr * dr + dz * dz);
			if (d < 1e-10) return false;
			var normal = (dz * Axis + dr * math.normalizesafe(radial)) / d;
			var radius = ball.Radius * Length;
			c = new UnifiedContact {
				A = index, B = -1, BallId = ball.Id, ItemId = Item, ColliderId = stop ? -4 : -3,
				Depth = radius - d, Normal = normal, IncomingSpeed = -math.dot(normal, (double3)ball.Velocity),
				Law = UnifiedContactLaw.Create(ItemType.Primitive, radius, 0.23)
			};
			return true;
		}
	}

	public partial struct PhysicsCycle
	{
		private void CollectCoils(in BallState ball, int index, ref float dt)
		{
			var coils = _unified.Newton.Iron.Coils;
			if (!coils.IsCreated) return;
			for (var i = 0; i < coils.Length; i++) {
				var coil = coils[i];
				var reach = 0.036 + (ball.Radius + math.length(ball.Velocity) * dt) * Length;
				if (math.lengthsq((double3)ball.Position * Length - coil.Centre) > reach * reach) continue;
				if (coil.Probe(in ball, index, false, out var c) && Near(ref c, ItemType.Primitive, ref dt)) AddContact(ref c);
				if (coil.Stop && coil.Probe(in ball, index, true, out c) && Near(ref c, ItemType.Primitive, ref dt)) AddContact(ref c);
			}
		}
	}
}
