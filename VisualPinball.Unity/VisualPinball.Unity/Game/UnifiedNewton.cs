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
using System.Runtime.InteropServices;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using static VisualPinball.Unity.UnifiedContactLaw;

namespace VisualPinball.Unity
{
	internal enum DriveKind : byte { None, Disc, Jet, Rod, Hinge, Bat, Plate, Cap, Blade }

	// Only one prediction is live per drive. A tag guards the union
	// because an inactive member's Ready flag would read unrelated bytes.
	[StructLayout(LayoutKind.Explicit)]
	internal struct DrivePrediction
	{
		[FieldOffset(0)] internal UnifiedFlipper BatPrediction;
		[FieldOffset(0)] internal UnifiedPlunger.Step Rod;
		[FieldOffset(0)] internal UnifiedHinge Hinge;
		[FieldOffset(0)] internal UnifiedBumper Jet;
		[FieldOffset(0)] internal UnifiedDisc Disc;
		[FieldOffset(0)] internal UnifiedSling PlatePrediction;
	}

	internal struct UnifiedDrive
	{
		internal int ItemId, SlingIndex, Owner, Offset;
		internal int BatIndex;
		internal DriveKind Kind;
		internal bool Bat => Kind == DriveKind.Bat;
		internal bool Cap => Kind == DriveKind.Cap;
		internal bool Blade => Kind == DriveKind.Blade;
		internal bool Skirt;
		internal double Current, TiltY, Angle;
		internal double3 Reaction, Gravity;
		internal double Start, Free, End, Mass, Reach;
		internal UnifiedPin Bearing;
		internal UnifiedSling.Trial PlateTrial;
		internal UnifiedFlipper.Trial BatTrial;
		internal DrivePrediction Model;
	}

	// GroupStep::Group. Use end velocities as coordinates: dc = h (v0+v1)/2
	// and dw = w1-w0. This is a diagonal change of variables in the same
	// momentum equations, with a velocity-sized Newton correction.
	internal unsafe partial struct UnifiedNewton : IDisposable
	{
		internal NativeList<UnifiedDrive> Drives;
		internal int FailedRoot;
		internal UnifiedIron Iron;
		internal NativeList<UnifiedBand> Bands;
		private NativeList<double> _storage;
		private NativeList<UnifiedFrictionEdge> _edges;
		internal int Rounds, Halvings, Failed, LargestSystem;

		internal UnifiedNewton(Allocator allocator)
		{
			this = default;
			Bands = new NativeList<UnifiedBand>(4, allocator);
			_routes = new NativeList<RouteEntry>(4, allocator);
			_nodes = new NativeList<PathNode>(8, allocator);
			_graph = new UnifiedCordGraph(allocator);
			Drives = new NativeList<UnifiedDrive>(8, allocator);
			_edges = new NativeList<UnifiedFrictionEdge>(64, allocator);
			_storage = new NativeList<double>(24 * 30, allocator);
		}

		public void Dispose()
		{
			if (_edges.IsCreated) _edges.Dispose();
			if (_storage.IsCreated) _storage.Dispose();
			if (Bands.IsCreated) Bands.Dispose();
			if (_routes.IsCreated) _routes.Dispose();
			if (_nodes.IsCreated) _nodes.Dispose();
			_graph.Dispose();
			if (Drives.IsCreated) Drives.Dispose();
			Iron.Dispose();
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
			_edges.ResizeUninitialized(contacts.Length);
			var edges = _edges.GetUnsafePtr();
			var b = balls.GetUnsafePtr();
			var c = contacts.GetUnsafePtr();
			var drives = Drives.GetUnsafePtr();
			for (var i = 0; i < Drives.Length; i++) drives[i].Offset = -1;
			for (var i = 0; i < balls.Length; i++) {
				b[i].Parent = i;
				b[i].Offset = b[i].Head = -1;
				b[i].Velocity = b[i].StartVelocity + (double3)b[i].Acceleration * (100 * Speed * h);
				b[i].Spin = b[i].StartSpin;
				var invM = b[i].InvMass;
				if (invM > 0 && b[i].SqrtMass == 0) {
					b[i].SqrtMass = math.sqrt(1 / invM);
					b[i].SqrtTangentMass = math.sqrt(1 / (invM + b[i].Radius * b[i].Radius * b[i].InvInertia));
				}
			}
			for (var i = 0; i < contacts.Length; i++) {
				if (c[i].B >= 0 && b[c[i].B].InvMass > 0) Join(b, c[i].A, c[i].B);
				if (c[i].Drive >= 0) Join(b, c[i].A, drives[c[i].Drive].Owner);
				if (c[i].Route > 0) Join(b, c[i].A, c[c[i].Route - 1].A);
			}
			for (var i = contacts.Length - 1; i >= 0; i--) {
				edges[i].Begin(in c[i].Initial);
				edges[i].Fresh = c[i].Depth <= 0;
				c[i].Start.Ready = false;
				var root = Root(b, c[i].A);
				c[i].Next = b[root].Head;
				b[root].Head = i;
			}
			for (var root = 0; root < balls.Length; root++) {
				if (b[root].NeedsProjection) continue;
				var head = b[root].Head;
				if (head < 0) {
					if (b[root].Parent != root || !Iron.Affects(root)) continue;
					// Free flight in a field is still a position-dependent solve.
					b[root].Offset = 0;
					_storage.ResizeUninitialized(6 * 12);
					var flight = new SystemRows(6, _storage.GetUnsafePtr());
					flight.Init(in b[root], h);
					if (!Iterate(ref flight, b, c, drives, head, h, 6, root)) return Reject(root);
					flight.Read(ref b[root]);
					continue;
				}
				ref var first = ref c[head];
				ref var single = ref b[first.A];
				if (first.Next < 0 && first.B < 0 && first.Drive < 0 && !first.Rotating && !first.Linear && !first.Skirt
					&& first.SlingIndex == 0 && first.BandIndex == 0 && first.MeshGradient == 0 && math.abs(first.Normal.z) == 1
					&& math.lengthsq(first.Normal.xy) == 0 && math.lengthsq(first.SurfaceVelocity) == 0 && !Iron.Affects(first.A)
					&& (math.abs(single.StartVelocity.z) < 0.01 || math.lengthsq(single.Velocity.xy) == 0 && math.lengthsq(single.StartSpin) == 0)) {
					var free = single.Velocity;
					if (SolveNormal(ref single, ref first, h)) {
						if (first.LoadImpulse == 0 || math.lengthsq(free.xy) == 0 && math.lengthsq(single.StartVelocity.xy) == 0
							&& math.lengthsq(single.StartSpin) == 0 && math.lengthsq(first.Initial.Shear) == 0
							&& math.lengthsq(first.Initial.Roll) == 0 && first.Initial.Twist == 0) continue;
						if (SolveTangent(ref single, ref first, h, ref edges[head])) continue;
					}
					// At a slip boundary let the full Newton solver decide
					// whether to shorten the step.
					edges[head].Begin(in first.Initial);
					single.Velocity = free;
				}
				var n = 0;
				for (var i = head; i >= 0; i = c[i].Next) {
					Assign(ref b[c[i].A], ref n);
					if (c[i].B >= 0) Assign(ref b[c[i].B], ref n);
				}
				var ballDofs = n;
				for (var i = head; i >= 0; i = c[i].Next) {
					if (c[i].Drive < 0) continue;
					ref var drive = ref drives[c[i].Drive];
					if (drive.Offset >= 0) continue;
					drive.Offset = n++;
					if (drive.Skirt || drive.Bat && drive.Model.BatPrediction.FreeSlider) n++;
				}
				LargestSystem = math.max(LargestSystem, n);
				_storage.ResizeUninitialized(n * (n + 6));
				var matrix = new SystemRows(n, _storage.GetUnsafePtr());
				var offset = 0;
				for (var i = head; i >= 0; i = c[i].Next) {
					if (b[c[i].A].Offset == offset) {
						matrix.Init(in b[c[i].A], h);
						offset += 6;
					}
					if (c[i].B >= 0 && b[c[i].B].Offset == offset) {
						matrix.Init(in b[c[i].B], h);
						offset += 6;
					}
					if (c[i].Drive >= 0) {
						ref var d = ref drives[c[i].Drive];
						matrix.Init(d.Offset, d.Free, d.Mass, d.Reach);
						if (d.Skirt) matrix.Init(d.Offset + 1, 0, d.Mass, d.Reach);
						if (d.Bat && d.Model.BatPrediction.FreeSlider) {
							matrix.Init(d.Offset + 1, d.Model.BatPrediction.SliderSpeed, UnifiedFlipper.SliderMass, 1);
						}
					}
				}
				if (!Iterate(ref matrix, b, c, drives, head, h, ballDofs)) return Reject(root);
				offset = 0;
				for (var i = head; i >= 0; i = c[i].Next) {
					if (b[c[i].A].Offset == offset) {
						matrix.Read(ref b[c[i].A]);
						offset += 6;
					}
					if (c[i].B >= 0 && b[c[i].B].Offset == offset) {
						matrix.Read(ref b[c[i].B]);
						offset += 6;
					}
					if (c[i].Drive >= 0) {
						ref var d = ref drives[c[i].Drive];
						if (d.Bat && h > 1.1e-9 && d.Model.BatPrediction.CrossesStop(in d.BatTrial)) return Reject(root);
						d.End = matrix.X[d.Offset];
						if (d.Skirt) d.TiltY = matrix.X[d.Offset + 1];
					}
				}
			}
			for (var i = 0; i < balls.Length; i++) {
				// Tiny stop searches amplify roundoff in a rate difference.
				b[i].LastAcceleration = h < 1e-7 ? default : (b[i].Velocity - b[i].StartVelocity) / h;
				b[i].LastSpinAcceleration = h < 1e-7 ? default : (b[i].Spin - b[i].StartSpin) / h;
			}
			return true;
		}

		private bool Reject(int root)
		{
			FailedRoot = root;
			return false;
		}

		// The other five rows are identically zero for a stationary ball
		// supported by one horizontal face. Keep the same nonlinear equation
		// and start at the previous rate to avoid re-solving gravity at rest.
		private bool SolveNormal(ref UnifiedBall ball, ref UnifiedContact c, double h)
		{
			var free = ball.Velocity.z;
			var v = ball.StartVelocity.z;
			var mass = 1 / ball.InvMass;
			var sqrtMass = ball.SqrtMass;
			for (var round = 0; round < 12; round++) {
				Rounds++;
				var end = c.Depth - 0.5 * h * (ball.StartVelocity.z + v) * c.Normal.z;
				if (!c.Law.InRange(end)) return false;
				c.LoadImpulse = h * c.Law.NormalLoadOnly(ref c.Start, c.Depth, end, sqrtMass, h, out var slope);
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

		// On a playfield, gravity can have an in-plane component even
		// at rest. SolveNormal fixes the depth independently of friction.
		// The remaining unknowns are in-plane velocity v, rim velocity
		// u = spin x arm, and one independent twist rate.
		private bool SolveTangent(ref UnifiedBall ball, ref UnifiedContact c, double h, ref UnifiedFrictionEdge edge)
		{
			var end = c.Depth - 0.5 * h * (ball.StartVelocity.z + ball.Velocity.z) * c.Normal.z;
			var normalLoad = c.LoadImpulse / h;
			c.Law.TangentLoad(ref c.Start, c.Depth, end, normalLoad, out var mean, out var patchRadius, out var rolling);
			var radius = ball.Radius;
			var arm = -(radius - 0.25 * math.max(0, end + c.Depth)) * c.Normal.z;
			if (math.abs(arm) < 1e-9) return false;
			if (mean.y <= 0) {
				// No shear support: ball keeps free tangential velocity and start spin.
				c.Patch = default;
				ball.Spin = ball.StartSpin;
				return true;
			}
			var nz = c.Normal.z;
			var v = ball.StartVelocity.xy;
			var w = ball.StartSpin;
			var hv = h * ball.InvMass;
			var hw = h * ball.InvInertia;
			var kt = c.Law.ShearUnit * mean.y;
			var kr = c.Law.TiltUnit * mean.w;
			var grip = c.Law.Friction * normalLoad;
			var drag = 0.5 * kt * h + c.Law.ShearDragUnit * ball.SqrtTangentMass * mean.x;
			var tiltDrag = 0.5 * kr * h + c.Law.TiltDragUnit * radius * ball.SqrtMass * mean.z;
			var limit = normalLoad * radius * rolling;
			var kTwist = kr * TwistStiffness;
			var dragTwist = 0.5 * kTwist * h + c.Law.TwistDragUnit * radius * ball.SqrtMass * mean.z;
			var cap = TwistLimit * grip * patchRadius;
			var initShear = c.Initial.Shear.xy;
			var initRoll = c.Initial.Roll.xy;
			var initTwist = c.Initial.Twist;
			var oldK = c.Initial.Stiffness;
			var oldTiltK = c.Initial.TiltStiffness;
			if (kr > oldTiltK) initTwist *= oldTiltK / kr;
			var invArm = 1.0 / arm;
			var halfHv = 0.5 * hv;
			var halfHw = 0.5 * hw;
			var halfHwArm2 = halfHw * arm * arm;

			for (var i = 0; i < 12; i++) {
				Rounds++;
				var omega = 0.5 * (ball.StartSpin + w);
				var slip = 0.5 * (ball.StartVelocity.xy + v) + arm * new double2(omega.y, -omega.x);
				var shear = initShear;
				var roll = initRoll;
				var shearForce = UnifiedPatch.Spring2D(ref shear, oldK, kt, drag, slip, grip, h, true, ref edge, c.Normal, out var k);
				var rollTorque = UnifiedPatch.Spring2D(ref roll, oldTiltK, kr, tiltDrag, omega.xy, limit, h, false, ref edge, c.Normal, out var s);
				var twistRate = omega.z * nz;
				var trialTwist = kTwist * initTwist + dragTwist * twistRate;
				double twistSlope;
				double nextTwist;
				if (math.abs(trialTwist) <= cap) {
					twistSlope = dragTwist;
					nextTwist = initTwist + h * twistRate;
				} else {
					trialTwist = math.sign(trialTwist) * cap;
					twistSlope = 0;
					nextTwist = initTwist + (trialTwist - kTwist * initTwist) * (h / dragTwist);
				}

				var f = -shearForce;
				var moment = new double3(-rollTorque, -nz * trialTwist);
				var rv = ball.Velocity.xy - v + hv * f;
				var rw = ball.StartSpin - w + hw * (moment + arm * new double3(-f.y, f.x, 0));
				if (math.lengthsq(rv) + radius * radius * math.lengthsq(rw) < 1e-18) {
					ball.Velocity.xy = v;
					ball.Spin = w;
					c.Patch.Shear = new double3(shear, 0);
					c.Patch.Roll = new double3(roll, 0);
					c.Patch.Twist = nextTwist;
					c.Patch.FinalizeTangent(in c.Law, kt, kr, end, edge.Sliding);
					return true;
				}

				// Both impulse rows depend on the same slip correction d = dv + du.
				// Eliminate dv, leaving a 2x2 system. Rotate the tilt stiffness
				// into rim coordinates, so the result is valid during sliding too.
				var ru = arm * new double2(rw.y, -rw.x);
				var t = new double2x2(1 + halfHw * s.c1.y, -halfHw * s.c0.y, -halfHw * s.c1.x, 1 + halfHw * s.c0.x);
				var a = halfHv * k;
				var j = math.mul(t, double2x2.identity + a) + halfHwArm2 * k;
				var det = j.c0.x * j.c1.y - j.c1.x * j.c0.y;
				var rhs = math.mul(t, rv) + ru;
				var d = new double2(j.c1.y * rhs.x - j.c1.x * rhs.y, -j.c0.y * rhs.x + j.c0.x * rhs.y) / det;
				if (!math.all(math.isfinite(d))) return false;
				var dv = rv - math.mul(a, d);
				var du = d - dv;
				var fraction = math.min(1, edge.Find(new double3(0.5 * d, 0), 0));
				if (fraction < 1) edge.Apply(fraction);
				v += fraction * dv;
				w.xy += (fraction * invArm) * new double2(-du.y, du.x);
				w.z += fraction * rw.z / (1 + halfHw * twistSlope);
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
			internal readonly double* J, Step, X, Mass, Free, Reach, Weight;

			internal SystemRows(int n, double* storage)
			{
				N = n;
				J = storage;
				Step = J + n * n;
				X = Step + n;
				Mass = X + n;
				Free = Mass + n;
				Reach = Free + n;
				Weight = Reach + n;
			}

			internal void Init(int index, double free, double mass, double reach)
			{
				X[index] = Free[index] = free;
				Mass[index] = mass;
				Reach[index] = reach;
				Weight[index] = reach / mass;
			}

			internal void Init(in UnifiedBall b, double h)
			{
				if (b.Offset < 0) return;
				var mass = 1 / b.InvMass;
				var inertia = 1 / b.InvInertia;
				for (var j = 0; j < 3; j++) {
					Init(b.Offset + j, b.Velocity[j], mass, 1);
					X[b.Offset + j] = b.StartVelocity[j] + h * b.LastAcceleration[j];
					Init(b.Offset + j + 3, b.Spin[j], inertia, b.Radius);
					X[b.Offset + j + 3] += h * b.LastSpinAcceleration[j];
				}
			}

			internal void Read(ref UnifiedBall b)
			{
				if (b.Offset < 0) return;
				b.Velocity = *(double3*)(X + b.Offset);
				b.Spin = *(double3*)(X + b.Offset + 3);
			}

			internal void Reset(bool jacobian)
			{
				if (jacobian) UnsafeUtility.MemClear(J, N * N * sizeof(double));
				for (var j = 0; j < N; j++) {
					if (jacobian) J[j * N + j] = Mass[j];
					Step[j] = Mass[j] * (Free[j] - X[j]);
				}
			}

			internal double3 MidVelocity(in UnifiedBall b) => b.Offset < 0 ? b.StartVelocity
				: 0.5 * (b.StartVelocity + *(double3*)(X + b.Offset));
			internal double3 MidSpin(in UnifiedBall b) => b.Offset < 0 ? b.StartSpin
				: 0.5 * (b.StartSpin + *(double3*)(X + b.Offset + 3));
		}

		// Columns are derivatives with respect to a body's three rates. Use
		// contiguous triples in the row-major matrix, including off-diagonal
		// blocks for a pair. C(arm) maps spin to cross(spin, arm).
		private static double3x3 Arm(double3 r) => new(
			new double3(0, -r.z, r.y), new double3(r.z, 0, -r.x), new double3(-r.y, r.x, 0));

		private static void Block(ref SystemRows rows, int row, int col, double3x3 block, double factor)
		{
			var t = math.transpose(block) * factor;
			var p = rows.J + row * rows.N + col;
			*(double3*)p += t.c0;
			*(double3*)(p + rows.N) += t.c1;
			*(double3*)(p + 2 * rows.N) += t.c2;
		}

		private static void BallRows(ref SystemRows rows, int row, int col, double3x3 arm,
			double3x3 df, double3x3 dm, double factor)
		{
			Block(ref rows, row, col, df, factor);
			Block(ref rows, row + 3, col, dm - math.mul(arm, df), factor);
		}

		private static void Impulse(ref SystemRows rows, int offset, double3 arm, in UnifiedResponse result, double h)
		{
			*(double3*)(rows.Step + offset) += h * result.Force;
			*(double3*)(rows.Step + offset + 3) += h * (math.cross(arm, result.Force) + result.Moment);
		}

		private static bool Assemble(ref SystemRows rows, UnifiedBall* bodies, ref UnifiedContact c, RouteEntry* routes,
			UnifiedDrive* drives, double h, bool jacobian, UnifiedBand* bands, ref UnifiedFrictionEdge edge)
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
			var sqrtMass = a.SqrtMass;
			var sqrtTangentMass = a.SqrtTangentMass;
			if (pair) {
				v -= rows.MidVelocity(in b);
				wb = rows.MidSpin(in b);
				var inv = a.InvMass + b.InvMass;
				var invT = inv + a.Radius * a.Radius * a.InvInertia + b.Radius * b.Radius * b.InvInertia;
				sqrtMass = math.sqrt(1 / inv);
				sqrtTangentMass = math.sqrt(1 / invT);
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
				if (c.Rotating) {
					v -= c.Lever * q;
					wb = c.Axis * q;
				} else if (c.Skirt) {
					wb = new double3(q, 0.5 * rows.X[drive->Offset + 1], 0);
					v -= math.cross(wb, c.Lever);
				} else if (c.Linear) {
					v -= c.Axis * q;
				}
				if (c.MeshGradient > 0) nEnd *= c.MeshGradient;
				end -= h * math.dot(v, nEnd);
				mid = 0.5 * (end + c.Depth);
			}
			if (c.BandIndex == 0 && !c.Law.InRange(end)) return false;
			var half = c.BandIndex > 0 ? 0 : 0.5 * math.max(0, mid);
			// The slip reversal search must use the same arm as this
			// trial. The edge buffer is reused across unrelated contacts.
			edge.Depth = half;
			var ra = -(a.Radius - half) * n;
			var rb = pair ? (b.Radius - half) * n : double3.zero;
			var u = v + math.cross(w, ra) - math.cross(wb, rb);
			var slip = u - math.dot(u, n) * n;
			var result = c.Route > 0
				? routes[c.BandIndex - 1].Response(ref bands[c.BandIndex - 1], n, v, w, a.Radius, h, out c.LoadImpulse)
				: c.BandIndex > 0
				? bands[c.BandIndex - 1].Evaluate(c.Depth, end, h, n, v, w - wb, a.Radius, out c.LoadImpulse)
				: c.Evaluate(end, n, slip, w - wb, sqrtMass, sqrtTangentMass, a.Radius, h, jacobian, ref edge);
			if (c.LoadImpulse == 0 && !edge.Active) return true;

			var ia = a.Offset;
			var ib = pair ? b.Offset : -1;
			Impulse(ref rows, ia, ra, in result, h);
			if (ib >= 0) Impulse(ref rows, ib, rb, in result, -h);
			var driveV = c.Rotating ? -c.Lever : c.Linear ? -c.Axis : double3.zero;
			var driveW = c.Rotating ? -c.Axis : double3.zero;
			if (c.Skirt) {
				var reaction = -h * (math.cross(c.Lever, result.Force) + result.Moment);
				rows.Step[drive->Offset] += reaction.x;
				rows.Step[drive->Offset + 1] += reaction.y;
			} else if (drive != null) {
				if (c.Rod || c.Hinge) drive->Reaction -= result.Force;
				rows.Step[drive->Offset] += h * (math.dot(driveV, result.Force)
					+ math.dot(driveW, result.Moment));
			}
			if (!jacobian) return true;

			var factor = -0.5 * h;
			var depth = -h * nEnd;
			var df = UnifiedPatch.Outer(result.ForceSlope, depth) - result.SlipSlope;
			var dm = UnifiedPatch.Outer(result.MomentSlope, depth);
			var ca = Arm(ra);
			// On a fixed face the angular columns never change normal depth.
			var dfA = pair ? math.mul(df, ca) : -math.mul(result.SlipSlope, ca);
			var dmA = pair ? math.mul(dm, ca) - result.SpinSlope : -result.SpinSlope;
			BallRows(ref rows, ia, ia, ca, df, dm, factor);
			BallRows(ref rows, ia, ia + 3, ca, dfA, dmA, factor);
			if (ib >= 0) {
				var cb = Arm(rb);
				var dfB = math.mul(df, cb);
				var dmB = math.mul(dm, cb) - result.SpinSlope;
				BallRows(ref rows, ib, ib, cb, df, dm, factor);
				BallRows(ref rows, ib, ib + 3, cb, dfB, dmB, factor);
				BallRows(ref rows, ia, ib, ca, df, dm, -factor);
				BallRows(ref rows, ia, ib + 3, ca, dfB, dmB, -factor);
				BallRows(ref rows, ib, ia, cb, df, dm, -factor);
				BallRows(ref rows, ib, ia + 3, cb, dfA, dmA, -factor);
			}
			if (c.Skirt) {
				// Two columns for the massless skirt. The same arm maps the
				// ball's reaction back to the two moments at its pivot.
				var arm = Arm(c.Lever);
				var force = -math.mul(df, arm);
				var moment = -math.mul(dm, arm) + result.SpinSlope;
				var torque = -math.mul(ca, force) + moment;
				var back = math.mul(arm, df) - dm;
				var spin = math.mul(arm, dfA) - dmA;
				var self = math.mul(arm, force) - moment;
				for (var axis = 0; axis < 2; axis++) {
					var col = drive->Offset + axis;
					var row = rows.J + col * rows.N;
					for (var k = 0; k < 3; k++) {
						rows.J[(ia + k) * rows.N + col] += factor * force[axis][k];
						rows.J[(ia + k + 3) * rows.N + col] += factor * torque[axis][k];
						row[ia + k] += factor * back[k][axis];
						row[ia + 3 + k] += factor * spin[k][axis];
					}
					row[drive->Offset] += factor * self.c0[axis];
					row[drive->Offset + 1] += factor * self.c1[axis];
				}
			} else if (drive != null) {
				var j = drive->Offset;
				var force = math.mul(df, driveV);
				var moment = math.mul(dm, driveV) - math.mul(result.SpinSlope, driveW);
				var torque = math.cross(ra, force) + moment;
				for (var k = 0; k < 3; k++) {
					rows.J[(ia + k) * rows.N + j] += factor * force[k];
					rows.J[(ia + k + 3) * rows.N + j] += factor * torque[k];
				}
				var row = rows.J + j * rows.N;
				*(double3*)(row + ia) += factor * (math.mul(driveV, df) + math.mul(driveW, dm));
				*(double3*)(row + ia + 3) += factor * (math.mul(driveV, dfA) + math.mul(driveW, dmA));
				row[j] += factor * (math.dot(driveV, force) + math.dot(driveW, moment));
			}
			return true;
		}

		private void FieldRow(ref SystemRows rows, UnifiedBall* balls, int index, double h, bool jacobian)
		{
			if (!Iron.Affects(index)) return;
			ref var b = ref balls[index];
			var move = h * rows.MidVelocity(in b);
			var gradient = Iron.Gradient(index, b.Radius, move, jacobian, out var hessian);
			*(double3*)(rows.Step + b.Offset) -= h * gradient;
			if (jacobian) Block(ref rows, b.Offset, b.Offset, hessian, 0.25 * h * h);
		}

		private bool Iterate(ref SystemRows rows, UnifiedBall* balls, UnifiedContact* contacts,
			UnifiedDrive* drives, int head, double h, int ballDofs, int flight = -1)
		{
			var best = double.MaxValue;
			var stalled = 0;
			var bands = Bands.GetUnsafePtr();
			var routes = _routes.GetUnsafePtr();
			var nodes = _nodes.GetUnsafePtr();
			var edges = _edges.GetUnsafePtr();
			var checkOnly = false;
			for (var round = 0; round < 60; round++) {
				Rounds++;
				rows.Reset(!checkOnly);
				if (Iron.Active) {
					if (flight >= 0) FieldRow(ref rows, balls, flight, h, !checkOnly);
					// Visit in assignment order. A ball touching multiple
					// surfaces contributes only one field energy difference.
					var slot = 0;
					for (var i = head; i >= 0 && slot < ballDofs; i = contacts[i].Next) {
						if (balls[contacts[i].A].Offset == slot) {
							FieldRow(ref rows, balls, contacts[i].A, h, !checkOnly);
							slot += 6;
						}
						if (contacts[i].B >= 0 && balls[contacts[i].B].Offset == slot) {
							FieldRow(ref rows, balls, contacts[i].B, h, !checkOnly);
							slot += 6;
						}
					}
				}
				// Drives are numbered in order of first contact. Evaluate each
				// linkage once, before summing impulses from all balls on it.
				var next = ballDofs;
				var needsReactions = false;
				for (var i = head; i >= 0 && next < rows.N; i = contacts[i].Next) {
					if (contacts[i].Drive < 0) continue;
					ref var d = ref drives[contacts[i].Drive];
					if (d.Offset != next) continue;
					var j = next++;
					if (d.Blade) {
						// No inertia. The blade's midpoint load does exactly
						// the work stored in the spring over this displacement.
						var stiffness = h * UnifiedBlade.Spring;
						rows.Step[j] = -stiffness * (d.Angle + 0.25 * h * rows.X[j]);
						if (!checkOnly) rows.J[j * rows.N + j] = 0.25 * h * stiffness;
						continue;
					}
					if (d.Cap) {
						var mid = d.Angle + 0.25 * h * (d.Start + rows.X[j]);
						rows.Step[j] -= h * (d.Mass * d.Gravity.z + 0.1 + UnifiedCap.Spring * mid);
						if (!checkOnly) rows.J[j * rows.N + j] += 0.25 * h * h * UnifiedCap.Spring;
						needsReactions |= d.Start == 0 && (d.Angle == 0 || d.Angle == UnifiedCap.Travel);
						continue;
					}
					if (d.Skirt) {
						var impulse = d.Model.Jet.TiltImpulse(new double2(rows.X[j], rows.X[j + 1]), h, out var slope, !checkOnly);
						rows.Step[j] = impulse.x;
						rows.Step[next] = impulse.y;
						if (!checkOnly) {
							rows.J[j * rows.N + j] = slope.c0.x;
							rows.J[j * rows.N + next] = slope.c1.x;
							rows.J[next * rows.N + j] = slope.c0.y;
							rows.J[next * rows.N + next] = slope.c1.y;
						}
						next++;
						continue;
					}
					if (d.SlingIndex > 0) {
						needsReactions |= d.Model.PlatePrediction.Seated;
						rows.Step[j] = d.Model.PlatePrediction.Evaluate(rows.X[j], h, true, out d.PlateTrial, out var slope);
						if (!checkOnly) rows.J[j * rows.N + j] = slope;
						continue;
					}
					if (d.Kind == DriveKind.Disc) {
						rows.Step[j] += d.Model.Disc.Evaluate(rows.X[j], h, out d.Bearing, out var slope);
						if (!checkOnly) rows.J[j * rows.N + j] += slope;
						continue;
					}
					if (d.Kind == DriveKind.Jet) {
						rows.Step[j] += d.Model.Jet.RingImpulse(rows.X[j], h, d.Gravity.z, out d.Current, out var slope);
						if (!checkOnly) rows.J[j * rows.N + j] += slope;
						continue;
					}
					if (!d.Bat) {
						if (d.Kind == DriveKind.Rod && d.Model.Rod.Active || d.Kind == DriveKind.Hinge) {
							d.Reaction = default;
							needsReactions = true;
						}
						continue;
					}
					var free = d.Model.BatPrediction.FreeSlider;
					var r = d.Model.BatPrediction.Evaluate(rows.X[j], free ? rows.X[j + 1] : 0, h, out d.BatTrial, out var k);
					rows.Step[j] = r.x;
					if (!checkOnly) rows.J[j * rows.N + j] = k.x;
					if (free) {
						rows.Step[next] = r.y;
						if (!checkOnly) {
							rows.J[j * rows.N + next] = rows.J[next * rows.N + j] = k.y;
							rows.J[next * rows.N + next] = k.z;
						}
						next++;
					}
				}
				for (var i = head; i >= 0; i = contacts[i].Next) {
					if (contacts[i].Route == i + 1) EvaluateRoute(ref rows, balls, contacts, i, bands, routes, nodes, drives, h);
					if (!Assemble(ref rows, balls, ref contacts[i], routes, drives, h, !checkOnly, bands, ref edges[i])) return false;
				}
				if (needsReactions) {
					next = ballDofs;
					for (var i = head; i >= 0 && next < rows.N; i = contacts[i].Next) {
						if (contacts[i].Drive < 0) continue;
						ref var d = ref drives[contacts[i].Drive];
						if (d.Offset < next) continue;
						var j = d.Offset;
						next = j + 1;
						// Keep a seated plate or cap pinned while the total impulse,
						// including every ball on the face, pushes into the stop.
						if (d.SlingIndex > 0 && d.Model.PlatePrediction.Seated ||
							d.Cap && d.Start == 0 && (d.Angle == 0 || d.Angle == UnifiedCap.Travel)) {
							var impulse = rows.Step[j] + rows.Mass[j] * rows.X[j];
							if (d.Cap ? (d.Angle == 0 ? impulse < 0 : impulse > 0) : d.Model.PlatePrediction.Blocked(impulse)) {
								rows.Step[j] = -rows.Mass[j] * rows.X[j];
								if (!checkOnly) {
									for (var k = 0; k < rows.N; k++) rows.J[j * rows.N + k] = 0;
									rows.J[j * rows.N + j] = rows.Mass[j];
								}
							}
							continue;
						}
						double tangent;
						if (d.Kind == DriveKind.Rod && d.Model.Rod.Active) rows.Step[j] += d.Model.Rod.Evaluate(rows.X[j], h, d.Reaction, out tangent);
						else if (d.Kind == DriveKind.Hinge) {
							rows.Step[j] += d.Model.Hinge.Evaluate(d.Angle, d.Start, rows.X[j], h, d.Gravity, d.Reaction, out d.Bearing, out tangent);
						} else continue;
						if (!checkOnly) rows.J[j * rows.N + j] += tangent;
					}
				}
				var residual = 0.0;
				for (var i = 0; i < rows.N; i++) {
					residual = math.max(residual, math.abs(rows.Step[i]) * rows.Weight[i]);
				}
				if (residual <= 1e-10) return true;
				if (checkOnly) {
					if (residual <= 1e-7) return true;
					checkOnly = false;
					continue;
				}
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
				// Limit the common correction to the first change of mode
				// across all contacts in this connected group.
				var fraction = 1.0;
				for (var i = head; i >= 0; i = contacts[i].Next) {
					ref var edge = ref edges[i];
					if (!edge.Active) continue;
					ref var c = ref contacts[i];
					ref var a = ref balls[c.A];
					var normal = edge.Normal;
					var dv = *(double3*)(rows.Step + a.Offset);
					var du = math.cross(*(double3*)(rows.Step + a.Offset + 3), -(a.Radius - edge.Depth) * normal);
					if (c.B >= 0 && balls[c.B].Offset >= 0) {
						ref var b = ref balls[c.B];
						dv -= *(double3*)(rows.Step + b.Offset);
						du -= math.cross(*(double3*)(rows.Step + b.Offset + 3), (b.Radius - edge.Depth) * normal);
					}
					if (c.Drive >= 0) {
						var drive = rows.Step[drives[c.Drive].Offset];
						if (c.Rotating) dv -= drive * c.Lever;
						if (c.Linear) dv -= drive * c.Axis;
						if (c.Skirt) dv -= math.cross(new double3(drive, rows.Step[drives[c.Drive].Offset + 1], 0), c.Lever);
					}
					var dn = math.dot(dv, normal);
					fraction = math.min(fraction, edge.Find((0.5 * scale) * (dv - dn * normal + du), -0.5 * h * scale * dn));
				}
				if (fraction < 1) {
					for (var i = head; i >= 0; i = contacts[i].Next) edges[i].Apply(fraction);
					scale *= fraction;
					checkOnly = false;
					for (var i = 0; i < rows.N; i++) rows.X[i] += scale * rows.Step[i];
					continue;
				}
				// Re-evaluate the accepted rates so patch history belongs to
				// the corrected trajectory. A final residual needs no matrix.
				checkOnly = change <= 1e-11 || energy <= 1e-7 && residual < 1e-5;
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
		internal static bool SolveLinear([NoAlias] double* a, [NoAlias] double* b, int n)
		{
			if (n <= 12) return SolveLinearDense(a, b, n);
			var nonzero = stackalloc int[96];
			for (var col = 0; col < n; col++) {
				var pivot = col;
				var big = math.abs(a[col * n + col]);
				for (var row = col + 1; row < n; row++) {
					var size = math.abs(a[row * n + col]);
					if (size <= big) continue;
					big = size;
					pivot = row;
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
				p[col] = reciprocal;
				var count = 0;
				var sparse = n - col > 12 && n <= 96;
				if (sparse) {
					for (var j = col + 1; j < n; j++) if (p[j] != 0) nonzero[count++] = j;
					sparse = count * 2 < n - col;
				}
				for (var row = col + 1; row < n; row++) {
					var r = a + row * n;
					if (r[col] == 0) continue;
					var f = r[col] * reciprocal;
					if (sparse) {
						for (var k = 0; k < count; k++) {
							var j = nonzero[k];
							r[j] -= f * p[j];
						}
					} else {
						for (var j = col + 1; j < n; j++) r[j] -= f * p[j];
					}
					b[row] -= f * b[col];
				}
			}
			for (var i = n - 1; i >= 0; i--) {
				var value = b[i];
				var r = a + i * n;
				for (var j = i + 1; j < n; j++) value -= r[j] * b[j];
				b[i] = value * r[i];
			}
			return true;
		}

		private static bool SolveLinearDense([NoAlias] double* a, [NoAlias] double* b, int n)
		{
			for (var col = 0; col < n; col++) {
				var pivot = col;
				var big = math.abs(a[col * n + col]);
				for (var row = col + 1; row < n; row++) {
					var size = math.abs(a[row * n + col]);
					if (size <= big) continue;
					big = size;
					pivot = row;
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
				p[col] = reciprocal;
				for (var row = col + 1; row < n; row++) {
					var r = a + row * n;
					if (r[col] == 0) continue;
					var f = r[col] * reciprocal;
					for (var j = col + 1; j < n; j++) r[j] -= f * p[j];
					b[row] -= f * b[col];
				}
			}
			for (var i = n - 1; i >= 0; i--) {
				var value = b[i];
				var r = a + i * n;
				for (var j = i + 1; j < n; j++) value -= r[j] * b[j];
				b[i] = value * r[i];
			}
			return true;
		}
	}
}
