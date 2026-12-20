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

using System;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using static VisualPinball.Unity.UnifiedContactLaw;

namespace VisualPinball.Unity
{
	internal struct UnifiedDrive
	{
		internal int ItemId, SlingIndex, Owner, Offset;
		internal bool Bat;
		internal double Start, Free, End, Mass, Reach;
	}

	// GroupStep::Group. Use end velocities as coordinates: dc = h (v0+v1)/2
	// and dw = w1-w0. This is a diagonal change of variables in the same
	// momentum equations, with a velocity-sized Newton correction.
	internal unsafe struct UnifiedNewton : IDisposable
	{
		internal NativeList<UnifiedDrive> Drives;
		private NativeList<double> _storage;
		internal int Rounds, Halvings, Failed, LargestSystem;

		internal UnifiedNewton(Allocator allocator)
		{
			this = default;
			Drives = new NativeList<UnifiedDrive>(8, allocator);
			_storage = new NativeList<double>(24 * 30, allocator);
		}

		public void Dispose()
		{
			if (_storage.IsCreated) _storage.Dispose();
			if (Drives.IsCreated) Drives.Dispose();
		}

		private static int Root(UnifiedBall* b, int i)
		{
			while (b[i].Parent != i) {
				b[i].Parent = b[b[i].Parent].Parent;
				i = b[i].Parent;
			}
			return i;
		}

		private static void Join(UnifiedBall* b, int i, int j)
		{
			i = Root(b, i);
			j = Root(b, j);
			b[math.max(i, j)].Parent = math.min(i, j);
		}

		// Connect only through moving bodies. Two balls resting on the same
		// playfield (or against the same held ball) have independent systems.
		internal bool Solve(ref NativeList<UnifiedBall> balls, ref NativeList<UnifiedContact> contacts, double h)
		{
			var b = balls.GetUnsafePtr();
			var c = contacts.GetUnsafePtr();
			var drives = Drives.GetUnsafePtr();
			for (var i = 0; i < Drives.Length; i++) drives[i].Offset = -1;
			for (var i = 0; i < balls.Length; i++) {
				b[i].Parent = i;
				b[i].Offset = b[i].Head = -1;
				b[i].Velocity = b[i].StartVelocity + (double3)b[i].Acceleration * (100 * Speed * h);
				b[i].Spin = b[i].StartSpin;
			}
			for (var i = 0; i < contacts.Length; i++) {
				if (c[i].B >= 0 && b[c[i].B].InvMass > 0) Join(b, c[i].A, c[i].B);
				if (c[i].Drive >= 0) Join(b, c[i].A, drives[c[i].Drive].Owner);
			}
			for (var i = contacts.Length - 1; i >= 0; i--) {
				var root = Root(b, c[i].A);
				c[i].Next = b[root].Head;
				b[root].Head = i;
			}
			for (var root = 0; root < balls.Length; root++) {
				var head = b[root].Head;
				if (head < 0) continue;
				ref var first = ref c[head];
				ref var single = ref b[first.A];
				if (first.Next < 0 && first.B < 0 && first.Drive < 0 && !first.Bat && !first.Rod
					&& first.SlingIndex == 0 && first.Band.Span == 0 && math.abs(first.Normal.z) == 1
					&& math.lengthsq(first.Normal.xy) == 0 && math.lengthsq(first.SurfaceVelocity) == 0
					&& math.lengthsq(single.Velocity.xy) == 0 && math.lengthsq(single.StartVelocity.xy) == 0
					&& math.lengthsq(single.StartSpin) == 0 && math.lengthsq(first.Initial.Shear) == 0
					&& math.lengthsq(first.Initial.Roll) == 0 && first.Initial.Twist == 0) {
					if (!SolveNormal(ref single, ref first, h)) return false;
					continue;
				}
				var n = 0;
				for (var i = head; i >= 0; i = c[i].Next) {
					Assign(ref b[c[i].A], ref n);
					if (c[i].B >= 0) Assign(ref b[c[i].B], ref n);
				}
				var ballDofs = n;
				for (var i = head; i >= 0; i = c[i].Next) {
					if (c[i].Drive >= 0 && drives[c[i].Drive].Offset < 0) drives[c[i].Drive].Offset = n++;
				}
				LargestSystem = math.max(LargestSystem, n);
				_storage.ResizeUninitialized(n * (n + 5));
				var matrix = new SystemRows(n, _storage.GetUnsafePtr());
				for (var i = head; i >= 0; i = c[i].Next) {
					matrix.Init(in b[c[i].A]);
					if (c[i].B >= 0) matrix.Init(in b[c[i].B]);
					if (c[i].Drive >= 0) {
						ref var d = ref drives[c[i].Drive];
						matrix.Init(d.Offset, d.Free, d.Mass, d.Reach);
					}
				}
				if (!Iterate(ref matrix, b, c, drives, head, h, ballDofs)) return false;
				for (var i = head; i >= 0; i = c[i].Next) {
					matrix.Read(ref b[c[i].A]);
					if (c[i].B >= 0) matrix.Read(ref b[c[i].B]);
					if (c[i].Drive >= 0) {
						ref var d = ref drives[c[i].Drive];
						d.End = matrix.X[d.Offset];
					}
				}
			}
			return true;
		}

		// The other five rows are identically zero for a stationary ball
		// supported by one horizontal face. Keep the same nonlinear equation
		// and start at the previous rate to avoid re-solving gravity at rest.
		private bool SolveNormal(ref UnifiedBall ball, ref UnifiedContact c, double h)
		{
			var free = ball.Velocity.z;
			var v = ball.StartVelocity.z;
			var mass = 1 / ball.InvMass;
			for (var round = 0; round < 12; round++) {
				Rounds++;
				var end = c.Depth - 0.5 * h * (ball.StartVelocity.z + v) * c.Normal.z;
				if (!c.Law.InRange(end)) return false;
				c.LoadImpulse = h * c.Law.NormalLoad(c.Depth, end, mass, h, out var slope);
				var dv = (mass * (free - v) + c.Normal.z * c.LoadImpulse) / (mass + 0.5 * h * h * slope);
				if (math.abs(dv) <= 1e-10) {
					ball.Velocity.z = v;
					c.Patch = default;
					return true;
				}
				v += dv;
			}
			return false;
		}

		private static void Assign(ref UnifiedBall b, ref int n)
		{
			if (b.Offset >= 0 || b.InvMass == 0) return;
			b.Offset = n;
			n += 6;
		}

		private struct SystemRows
		{
			internal readonly int N;
			internal readonly double* J, Step, X, Mass, Free, Reach;

			internal SystemRows(int n, double* storage)
			{
				N = n;
				J = storage;
				Step = J + n * n;
				X = Step + n;
				Mass = X + n;
				Free = Mass + n;
				Reach = Free + n;
			}

			internal void Init(int index, double free, double mass, double reach)
			{
				X[index] = Free[index] = free;
				Mass[index] = mass;
				Reach[index] = reach;
			}

			internal void Init(in UnifiedBall b)
			{
				if (b.Offset < 0) return;
				for (var j = 0; j < 3; j++) {
					Init(b.Offset + j, b.Velocity[j], 1 / b.InvMass, 1);
					Init(b.Offset + j + 3, b.Spin[j], 1 / b.InvInertia, b.Radius);
				}
			}

			internal void Read(ref UnifiedBall b)
			{
				if (b.Offset < 0) return;
				b.Velocity = *(double3*)(X + b.Offset);
				b.Spin = *(double3*)(X + b.Offset + 3);
			}

			internal void Reset()
			{
				UnsafeUtility.MemClear(J, N * N * sizeof(double));
				for (var j = 0; j < N; j++) {
					J[j * N + j] = Mass[j];
					Step[j] = Mass[j] * (Free[j] - X[j]);
				}
			}

			internal double3 MidVelocity(in UnifiedBall b) => b.Offset < 0 ? b.StartVelocity
				: 0.5 * (b.StartVelocity + *(double3*)(X + b.Offset));
			internal double3 MidSpin(in UnifiedBall b) => b.Offset < 0 ? b.StartSpin
				: 0.5 * (b.StartSpin + *(double3*)(X + b.Offset + 3));
		}

		// One column of the map from body rates to relative patch rates.
		// Its transpose maps a force and moment back to the momentum rows.
		private struct Column
		{
			internal int Index;
			internal double3 V, W;
			internal double Plate;
		}

		private static int BallColumns(Column* cols, int count, int offset, double sign, double3 arm)
		{
			if (offset < 0) return count;
			for (var j = 0; j < 3; j++) {
				var axis = double3.zero;
				axis[j] = sign;
				cols[count + j] = new Column { Index = offset + j, V = axis };
				cols[count + j + 3] = new Column { Index = offset + j + 3, V = math.cross(axis, arm), W = axis };
			}
			return count + 6;
		}

		private static bool Assemble(ref SystemRows rows, UnifiedBall* bodies, ref UnifiedContact c,
			UnifiedDrive* drives, double h, Column* cols)
		{
			ref var a = ref bodies[c.A];
			var pair = c.B >= 0;
			ref var b = ref bodies[pair ? c.B : c.A];
			var v = rows.MidVelocity(in a) - c.SurfaceVelocity;
			var w = rows.MidSpin(in a);
			var drive = c.Drive >= 0 ? drives + c.Drive : null;
			var q = drive != null ? 0.5 * (drive->Start + rows.X[drive->Offset]) : 0;
			var n = c.Normal;
			var nEnd = n;
			var end = c.Depth;
			var mid = end;
			var wb = double3.zero;
			var inv = a.InvMass;
			var invT = inv + a.Radius * a.Radius * a.InvInertia;
			if (pair) {
				v -= rows.MidVelocity(in b);
				wb = rows.MidSpin(in b);
				inv += b.InvMass;
				invT += b.InvMass + b.Radius * b.Radius * b.InvInertia;
				// The depth change is the difference of distances, even for a
				// glancing pair. Evaluate friction in the mid-step contact plane.
				var separation = a.Radius + b.Radius - c.Depth;
				var r = n * separation;
				var move = v * h;
				end += separation - math.length(r + move);
				mid += separation - math.length(r + 0.5 * move);
				nEnd = math.normalizesafe(r + move, n);
				n = math.normalizesafe(r + 0.5 * move, n);
			} else {
				if (c.Bat) {
					v -= c.Lever * q;
					wb = c.Axis * q;
				} else if (c.Rod) {
					v -= c.Axis * q;
				}
				end -= h * math.dot(v, n);
				mid = 0.5 * (end + c.Depth);
			}
			if (c.Band.Span == 0 && !c.Law.InRange(end)) return false;
			var half = c.Band.Span > 0 ? 0 : 0.5 * math.max(0, mid);
			var ra = -(a.Radius - half) * n;
			var rb = pair ? (b.Radius - half) * n : double3.zero;
			var u = v + math.cross(w, ra) - math.cross(wb, rb);
			var slip = u - math.dot(u, n) * n;
			var plateStart = c.Depth - UnifiedSling.Gap + c.BandWeight * c.PlatePosition;
			var plateEnd = plateStart + (end - c.Depth) + c.BandWeight * q * h;
			var result = c.Evaluate(end, n, slip, w - wb, 1 / inv, 1 / invT, a.Radius, h, plateEnd, plateStart, v);
			if (c.LoadImpulse == 0) return true;

			var count = BallColumns(cols, 0, a.Offset, 1, ra);
			if (pair) count = BallColumns(cols, count, b.Offset, -1, rb);
			if (drive != null) {
				cols[count++] = new Column {
					Index = drive->Offset, V = c.Bat ? -c.Lever : c.Rod ? -c.Axis : double3.zero,
					W = c.Bat ? -c.Axis : double3.zero, Plate = c.BandWeight
				};
			}
			// The same columns apply equal and opposite impulses. All contact
			// blocks sharing a ball or a part add to the same rows of J.
			for (var j = 0; j < count; j++) {
				ref var column = ref cols[j];
				rows.Step[column.Index] += h * (math.dot(column.V, result.Force)
					+ math.dot(column.W, result.Moment) - column.Plate * result.PlateForce);
				var dd = -h * math.dot(column.V, nEnd);
				var dp = result.PlateSlope * (dd + h * column.Plate);
				var df = result.ForceSlope * dd + n * dp - math.mul(result.SlipSlope, column.V);
				var dm = result.MomentSlope * dd - math.mul(result.SpinSlope, column.W);
				for (var i = 0; i < count; i++) {
					ref var row = ref cols[i];
					rows.J[row.Index * rows.N + column.Index] -= 0.5 * h *
						(math.dot(row.V, df) + math.dot(row.W, dm) - row.Plate * dp);
				}
			}
			return true;
		}

		private bool Iterate(ref SystemRows rows, UnifiedBall* balls, UnifiedContact* contacts,
			UnifiedDrive* drives, int head, double h, int ballDofs)
		{
			var best = double.MaxValue;
			var stalled = 0;
			var cols = stackalloc Column[12];
			for (var round = 0; round < 60; round++) {
				Rounds++;
				rows.Reset();
				for (var i = head; i >= 0; i = contacts[i].Next) {
					if (!Assemble(ref rows, balls, ref contacts[i], drives, h, cols)) return false;
				}
				var residual = 0.0;
				for (var i = 0; i < rows.N; i++) {
					residual = math.max(residual, math.abs(rows.Step[i]) * rows.Reach[i] / rows.Mass[i]);
				}
				if (residual <= 1e-10) return true;
				if (!SolveLinear(rows.J, rows.Step, rows.N)) return false;

				var scale = 1.0;
				var energy = 0.0;
				var change = 0.0;
				for (var i = 0; i < rows.N; i += i < ballDofs ? 3 : 1) {
					var vector = i < ballDofs;
					var dv = vector ? math.length(*(double3*)(rows.Step + i)) : math.abs(rows.Step[i]);
					if (!math.isfinite(dv)) return false;
					var reach = rows.Reach[i];
					var speed = vector ? math.length(*(double3*)(rows.X + i)) : math.abs(rows.X[i]);
					change = math.max(change, dv * reach);
					// Group::NewtonEnergyLeft operates on translation and spin
					// norms, so convergence is independent of the world axes.
					energy += rows.Mass[i] * math.max(speed, 1 / reach) * dv;
					if (dv * reach > 1e-7 && (speed - dv) * reach <= 1e-5) energy = double.PositiveInfinity;
					if (dv > 0) scale = math.min(scale, (reach == 1 ? 0.004 / h : 500) / dv);
				}
				if (change <= 1e-11 || energy <= 1e-7 && residual < 1e-5) return true;
				if (change <= best * 0.5) {
					stalled = 0;
					best = change;
				} else if (++stalled >= 12) {
					return false;
				}
				for (var i = 0; i < rows.N; i++) rows.X[i] += scale * rows.Step[i];
			}
			return false;
		}

		// Group::SolveLinear. Partial pivoting on the active island only.
		// Skip zero multipliers, common in the angular and normal rows.
		internal static bool SolveLinear(double* a, double* b, int n)
		{
			for (var col = 0; col < n; col++) {
				var pivot = col;
				for (var row = col + 1; row < n; row++) {
					if (math.abs(a[row * n + col]) > math.abs(a[pivot * n + col])) pivot = row;
				}
				var p = a + col * n;
				if (pivot != col) {
					var q = a + pivot * n;
					for (var j = col; j < n; j++) {
						var swap = p[j];
						p[j] = q[j];
						q[j] = swap;
					}
					var rhs = b[col];
					b[col] = b[pivot];
					b[pivot] = rhs;
				}
				if (math.abs(p[col]) < 1e-300) return false;
				var reciprocal = 1 / p[col];
				for (var row = col + 1; row < n; row++) {
					var r = a + row * n;
					if (r[col] == 0) continue;
					var f = r[col] * reciprocal;
					for (var j = col + 1; j < n; j++) r[j] -= f * p[j];
					b[row] -= f * b[col];
				}
			}
			for (var i = n - 1; i >= 0; i--) {
				for (var j = i + 1; j < n; j++) b[i] -= a[i * n + j] * b[j];
				b[i] /= a[i * n + i];
			}
			return true;
		}
	}
}
