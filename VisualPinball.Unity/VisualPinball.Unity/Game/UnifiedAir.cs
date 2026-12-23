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
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using VisualPinball.Engine.VPT;
using static VisualPinball.Unity.UnifiedContactLaw;

namespace VisualPinball.Unity
{
	// The fork's default 2000-turn air-core winding. Axis is the normal
	// of the coil's end faces. Distances and forces are in SI.
	internal unsafe struct UnifiedAir
	{
		internal const double Amps = 1.3343949919003, Tau = 0.0033329950863099;
		internal const int Size = 128, Channels = 10;
		private const int RowStride = Size * Channels;
		internal const double Reach = 0.127;
		private const double ReachSq = Reach * Reach;
		private const double Saturation = 4e-7 * math.PI_DBL * 1.35e6 / 3;
		private const double SaturationSq = Saturation * Saturation;
		internal double3 Centre, Axis;
		internal double Current;
		internal int Item;
		internal bool Stop;

		// Field-only lookup (channel k == 8) for Interact() dipole magnetization,
		// skipping all four force channels, radius powers, and saturation math.
		internal double3 PullField(in NativeArray<float> grid, double3 position)
		{
			var p = position - Centre;
			if (Current == 0 || math.lengthsq(p) >= ReachSq) return 0;
			var z = math.dot(p, Axis);
			var r = p - z * Axis;
			var rr = math.length(r);
			var u = rr > 1e-9 ? r / rr : double3.zero;
			var f = 1000 * new double2(math.abs(z), rr);
			var cell = (int2)f;
			if (cell.x < 0 || cell.y < 0 || cell.x >= Size - 1 || cell.y >= Size - 1) return 0;
			var w = f - cell;
			var wx0 = 1 - w.x;
			var wy0 = 1 - w.y;
			var w00 = wx0 * wy0;
			var w01 = wx0 * w.y;
			var w10 = w.x * wy0;
			var w11 = w.x * w.y;
			var ptr = (float*)grid.GetUnsafeReadOnlyPtr() + (cell.x * Size + cell.y) * Channels + 8;
			var a = new double2(ptr[0], ptr[1]);
			var c = new double2(ptr[Channels], ptr[Channels + 1]);
			var d = new double2(ptr[RowStride], ptr[RowStride + 1]);
			var e = new double2(ptr[RowStride + Channels], ptr[RowStride + Channels + 1]);
			var b = w00 * a + w01 * c + w10 * d + w11 * e;
			var sign = z < 0 ? -1 : 1;
			return Current * (b.x * Axis + sign * b.y * u);
		}

		internal double3 Pull(in NativeArray<float> grid, double3 position, double radius, bool jacobian,
			out double3x3 slope, out double3 field)
		{
			slope = default;
			field = default;
			var p = position - Centre;
			if (Current == 0 || math.lengthsq(p) >= ReachSq) return 0;
			var z = math.dot(p, Axis);
			var r = p - z * Axis;
			var rr = math.length(r);
			var u = rr > 1e-9 ? r / rr : double3.zero;
			var f = 1000 * new double2(math.abs(z), rr);
			var cell = (int2)f;
			if (cell.x < 0 || cell.y < 0 || cell.x >= Size - 1 || cell.y >= Size - 1) return 0;
			var w = f - cell;
			var wx0 = 1 - w.x;
			var wy0 = 1 - w.y;
			var w00 = wx0 * wy0;
			var w01 = wx0 * w.y;
			var w10 = w.x * wy0;
			var w11 = w.x * w.y;
			var ptr = (float*)grid.GetUnsafeReadOnlyPtr() + (cell.x * Size + cell.y) * Channels;
			var r2 = radius * radius;
			var factor = r2 * radius;
			var sign = z < 0 ? -1 : 1;
			// Accumulate corner radial polynomials first so bilinear weights and derivatives apply once outside the loop.
			double2 sa = 0, sc = 0, sd = 0, se = 0;
			for (var k = 0; k < 8; k += 2) {
				var pk = ptr + k;
				sa += factor * new double2(pk[0], pk[1]);
				sc += factor * new double2(pk[Channels], pk[Channels + 1]);
				sd += factor * new double2(pk[RowStride], pk[RowStride + 1]);
				se += factor * new double2(pk[RowStride + Channels], pk[RowStride + Channels + 1]);
				factor *= r2;
			}
			var g = w00 * sa + w01 * sc + w10 * sd + w11 * se;
			var pb = ptr + 8;
			var ba = new double2(pb[0], pb[1]);
			var bc = new double2(pb[Channels], pb[Channels + 1]);
			var bd = new double2(pb[RowStride], pb[RowStride + 1]);
			var be = new double2(pb[RowStride + Channels], pb[RowStride + Channels + 1]);
			var b = w00 * ba + w01 * bc + w10 * bd + w11 * be;
			field = Current * (b.x * Axis + sign * b.y * u);
			var fieldSq = math.lengthsq(field);
			var scale = Current * Current;
			var saturated = fieldSq > SaturationSq;
			if (saturated) scale *= Saturation / math.sqrt(fieldSq);
			if (jacobian) {
				var wz0 = 1000 * wy0;
				var wz1 = 1000 * w.y;
				var wr0 = 1000 * wx0;
				var wr1 = 1000 * w.x;
				var dz = wz0 * (sd - sa) + wz1 * (se - sc);
				var dr = wr0 * (sc - sa) + wr1 * (se - sd);
				if (saturated) {
					var bz = wz0 * (bd - ba) + wz1 * (be - bc);
					var br = wr0 * (bc - ba) + wr1 * (be - bd);
					var invB2 = 1.0 / math.lengthsq(b);
					dz -= g * (math.dot(b, bz) * invB2);
					dr -= g * (math.dot(b, br) * invB2);
				}
				var across = rr > 1e-9 ? g.y / rr : dr.y;
				slope = scale * (across * double3x3.identity
					+ UnifiedPatch.Outer(Axis, (dz.x - across) * Axis + sign * dr.x * u)
					+ UnifiedPatch.Outer(u, sign * dz.y * Axis + (dr.y - across) * u));
			}
			return scale * (sign * g.x * Axis + g.y * u);
		}

		// Closest point on the annular winding block or optional stop.
		// Keep the bore analytic to avoid a faceted wall under a rolling ball.
		internal bool ProbeGeometry(double z, double r, double3 radialDir, double3 ballVel, double radius, bool stop,
			out double depth, out double3 normal, out double incoming)
		{
			const double inner = 0.0144125, outer = 0.0279375, half = 0.0215875;
			var dr = stop ? math.max(0, r - inner) : r - math.clamp(r, inner, outer);
			var dz = stop ? z - 0.02 : z - math.clamp(z, -half, half);
			var d = math.sqrt(dr * dr + dz * dz);
			if (d < 1e-10) {
				depth = 0;
				normal = default;
				incoming = 0;
				return false;
			}
			normal = (dz * Axis + dr * radialDir) / d;
			depth = radius - d;
			incoming = -math.dot(normal, ballVel);
			return true;
		}
	}

	public partial struct PhysicsCycle
	{
		private void CollectCoils(in BallState ball, int index, ref float dt)
		{
			var coils = _unified.Newton.Iron.Coils;
			if (!coils.IsCreated || coils.Length == 0) return;
			var posSi = (double3)ball.Position * Length;
			var vel = (double3)ball.Velocity;
			var ballSpeed = math.length(ball.Velocity);
			var radiusSi = ball.Radius * Length;
			var baseReach = 0.036 + radiusSi;
			for (var i = 0; i < coils.Length; i++) {
				var coil = coils[i];
				var p = posSi - coil.Centre;
				var reach = baseReach + ballSpeed * dt * Length;
				if (math.lengthsq(p) > reach * reach) continue;
				var z = math.dot(p, coil.Axis);
				var radial = p - z * coil.Axis;
				var r = math.length(radial);
				var radialDir = math.normalizesafe(radial);
				CollectCoilSurface(in coil, in ball, index, z, r, radialDir, vel, radiusSi, false, ref dt);
				if (coil.Stop) CollectCoilSurface(in coil, in ball, index, z, r, radialDir, vel, radiusSi, true, ref dt);
			}
		}

		private void CollectCoilSurface(in UnifiedAir coil, in BallState ball, int index,
			double z, double r, double3 radialDir, double3 vel, double radiusSi, bool stop, ref float dt)
		{
			if (!coil.ProbeGeometry(z, r, radialDir, vel, radiusSi, stop, out var depth, out var normal, out var incoming)) return;
			var gap = (float)(-depth / Length);
			var speed = (float)incoming;
			if (!Near(gap, speed, ref dt)) return;
			// Matches Near(ref contact, ItemType.Primitive, ref dt) dt clamp.
			if (math.abs(speed) > 0.25f || gap < -0.03f) dt = math.min(dt, 0.0025f);
			if (_unified.CoilLawRadius != ball.Radius) {
				_unified.CoilLawRadius = ball.Radius;
				_unified.CoilLaw = UnifiedContactLaw.Create(ItemType.Primitive, radiusSi, 0.23);
			}
			var c = new UnifiedContact {
				A = index, B = -1, BallId = ball.Id, ItemId = coil.Item, ColliderId = stop ? -4 : -3,
				Depth = depth, Normal = normal, IncomingSpeed = incoming,
				Law = _unified.CoilLaw
			};
			AddContact(ref c);
		}
	}
}
