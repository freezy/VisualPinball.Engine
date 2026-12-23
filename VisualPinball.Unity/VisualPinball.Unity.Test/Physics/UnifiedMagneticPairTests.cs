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

using NUnit.Framework;
using Unity.Burst;
using Unity.Collections;
using Unity.Mathematics;
using VisualPinball.Unity.Collections;

namespace VisualPinball.Unity.Test
{
	[BurstCompile]
	public class UnifiedMagneticPairTests
	{
		[BurstCompile(CompileSynchronously = true)]
		private static void Repeat(ref UnifiedMultipoles solver, ref NativeList<double4> poles, int count)
		{
			for (var i = 0; i < count; i++) solver.Solve(in poles);
		}

		[Test]
		public void MeasureWarmPair()
		{
			var solver = new UnifiedMultipoles();
			var poles = new NativeList<double4>(1, Allocator.TempJob);
			try {
				solver.Build(true);
				poles.Add(new double4(0, 0, 0, 1));
				solver.Balls.Add(new UnifiedMultipoles.Body { Id = 1, Position = new double3(-0.014, 0, 0.0135) });
				solver.Balls.Add(new UnifiedMultipoles.Body { Id = 2, Position = new double3(0.014, 0, 0.0135) });
				const int count = 500;
				var timer = new System.Diagnostics.Stopwatch();
				var times = new double[9];
				for (var i = -2; i < times.Length; i++) {
					timer.Restart();
					Repeat(ref solver, ref poles, count);
					timer.Stop();
					if (i >= 0) times[i] = timer.Elapsed.TotalMilliseconds * 1000 / count;
				}
				System.Array.Sort(times);
				var f = solver.Balls[0].Force;
				TestContext.WriteLine($"Warm magnetic pair (Burst={BurstCompiler.IsEnabled}) {times[4]:F4} [{times[0]:F4}, {times[8]:F4}] us {f}");
				Assert.That(math.distance(f, new double3(-0.654217057879, 0, 0.578888070194)), Is.LessThan(1e-6));
				Assert.That(math.abs(f.x + solver.Balls[1].Force.x), Is.LessThan(1e-5));
			} finally {
				solver.Dispose();
				poles.Dispose();
			}
		}

		[TestCase(true)]
		[TestCase(false)]
		public void DipolesConserveMomentumAndChangeSignWithOrientation(bool axial)
		{
			var balls = new NativeList<UnifiedMultipoles.Body>(2, Allocator.Temp);
			try {
				var field = axial ? new double3(0.003, 0, 0) : new double3(0, 0.003, 0);
				balls.Add(new UnifiedMultipoles.Body { Radius = 0.012, Field = field });
				balls.Add(new UnifiedMultipoles.Body { Radius = 0.015, Field = field, Position = new double3(0.026, 0, 0) });
				UnifiedIron.Dipoles(ref balls);
				Assert.That(math.length(balls[0].Force + balls[1].Force), Is.Zero);
				Assert.That(balls[0].Force.x * (axial ? 1 : -1), Is.GreaterThan(0));
			} finally { balls.Dispose(); }
		}

		// Independent cold starts of MagnetBalls::Solver::Evaluate, at rated current.
		[TestCase(-14, 14, 0, 13.5, -0.65253856114, 0, 0.58133122523)]
		[TestCase(3, 31, 3, 13.5, 2.0988363935, 0.24551594986, -1.0935985211)]
		[TestCase(0, 0, 0, 40.5, 0, 0, 8.544703746)]
		[TestCase(18, -26, 5, 16, 0.058090899819, -0.0031805677331, 0.043754446173)]
		[TestCase(0, 27, 0, 13.5, 9.1344384376, 1.8722923731, -3.0345377514, true)]
		public void MatchSolver(double x, double x2, double y2, double z2, double fx, double fy, double fz, bool third = false)
		{
			var solver = new UnifiedMultipoles();
			var poles = new NativeList<double4>(1, Allocator.Temp);
			try {
				poles.Add(new double4(0, 0, 0, 1));
				solver.Build(true);
				solver.Balls.Add(new UnifiedMultipoles.Body { Position = new double3(x, 0, 13.5) * 0.001 });
				solver.Balls.Add(new UnifiedMultipoles.Body { Id = 1, Position = new double3(x2, y2, z2) * 0.001 });
				if (third) solver.Balls.Add(new UnifiedMultipoles.Body { Id = 2, Position = new double3(0, 0.028, 0.014) });
				solver.Solve(in poles);
				var force = solver.Balls[0].Force;
				TestContext.WriteLine($"Reference ({fx}, {fy}, {fz}), measured {force}");
				Assert.That(math.distance(force, new double3(fx, fy, fz)), Is.LessThan(1e-5));
				solver.Solve(in poles);
				Assert.That(math.all(math.isfinite(solver.Balls[0].Force)), Is.True);
				solver.Reset();
				solver.Solve(in poles);
				Assert.That(math.distance(force, solver.Balls[0].Force), Is.LessThan(1e-10));
			} finally {
				solver.Dispose();
				poles.Dispose();
			}
		}

		[Test]
		public void SteelIronEnergyGradientAndHessianMatchFiniteDifferences()
		{
			var iron = new UnifiedIron();
			var magnets = new NativeParallelHashMap<int, MagnetState>(2, Allocator.Temp);
			var ballMap = new NativeParallelHashMap<int, BallState>(2, Allocator.Temp);
			var balls = new NativeList<UnifiedBall>(2, Allocator.Temp);
			try {
				// Pole 0 at origin, Pole 1 far away (out of range for ball 0 -> exercises pre-sqrt radial cull)
				magnets[1] = new MagnetState {
					MagnetType = MagnetType.Playfield, Profile = MagnetForceProfile.Physical,
					Strength = 10f, EffectiveStrength = 10f, Position = float2.zero, Height = 0f, IsEnabled = true
				};
				magnets[2] = new MagnetState {
					MagnetType = MagnetType.Playfield, Profile = MagnetForceProfile.Physical,
					Strength = 10f, EffectiveStrength = 10f, Position = new float2(600f, 0f), Height = 0f, IsEnabled = true
				};
				iron.Build(ref magnets);
				var state = new PhysicsState { MagnetStates = magnets, Balls = ballMap };
				iron.Begin(ref state);

				// 1. Verify Energy(x, gap) derivatives against central finite differences across both gap <= MinGap
				// and gap > MinGap (log-height grid) and radial spacing transition at x = 0.030.
				const double h = 1e-7;
				var radii = new[] { 0.0005, 0.0123, 0.0297, 0.0303, 0.055 };
				var gaps = new[] { -0.0003, 0.0, 0.00008, 0.00015, 0.0012, 0.0065, 0.022 };
				foreach (var x in radii) {
					foreach (var g in gaps) {
						var e = iron.Energy(x, g);
						var ex = (iron.Energy(x + h, g).x - iron.Energy(x - h, g).x) / (2 * h);
						var eg = (iron.Energy(x, g + h).x - iron.Energy(x, g - h).x) / (2 * h);
						Assert.That(e.y, Is.EqualTo(ex).Within(1e-4 * (1 + math.abs(ex))), $"dE/dx at x={x}, g={g}");
						Assert.That(e.z, Is.EqualTo(eg).Within(1e-4 * (1 + math.abs(eg))), $"dE/dg at x={x}, g={g}");
					}
				}
				// Out-of-range returns zero
				Assert.That(iron.Energy(0.5, 0.0), Is.EqualTo(double3.zero));
				Assert.That(iron.Energy(0.01, 0.5), Is.EqualTo(double3.zero));

				// 2. Verify Prepare (AtValue/EnergyValue) + Gradient (SteelGradient with Gonzalez correction + Hessian)
				// for both gap <= MinGap (z=25 VPX) and gap > MinGap (z=30 VPX -> ~2.7 mm gap) and on-axis r=0.
				var testPosVpx = new[] {
					new float3(0f, 0f, 25f),
					new float3(22f, 15f, 25f),
					new float3(22f, 15f, 30f),
					new float3(68f, -12f, 35f),
				};
				var deltas = new[] {
					new double3(0.0004, -0.0003, 0.0),
					new double3(0.0005, 0.0002, 0.0003),
				};
				foreach (var pos in testPosVpx) {
					ballMap[1] = new BallState { Id = 1, Position = pos, Radius = 25f, Mass = 1f };
					Assert.That(state.Balls.TryGetEntryIndex(1, out var entry), Is.True);
					balls.Clear();
					var rSi = 25.0 * UnifiedContactLaw.Length;
					balls.Add(new UnifiedBall { Id = 1, Entry = entry, Radius = rSi, InvMass = 1.0 });
					iron.Prepare(ref state, ref balls, 0.001);
					Assert.That(iron.Affects(0), Is.True);
					foreach (var delta in deltas) {
						var gNoJac = iron.Gradient(0, rSi, delta, false, out var hNoJac);
						var gJac = iron.Gradient(0, rSi, delta, true, out var hJac);
						// Gradient must be identical whether jacobian is true or false
						Assert.That(math.distance(gNoJac, gJac), Is.LessThan(1e-13));
						Assert.That(hNoJac, Is.EqualTo(double3x3.zero));
						// Hessian must be symmetric
						Assert.That(hJac.c0.y, Is.EqualTo(hJac.c1.x).Within(1e-11));
						Assert.That(hJac.c0.z, Is.EqualTo(hJac.c2.x).Within(1e-11));
						Assert.That(hJac.c1.z, Is.EqualTo(hJac.c2.y).Within(1e-11));
						// Compare Jacobian Hessian at midpoint (delta=0) against central finite difference of gradient
						// for gap > MinGap (for gap < MinGap, HEAD intentionally evaluates d2E/dx2 at baseRow).
						var g0 = iron.Gradient(0, rSi, double3.zero, true, out var hMid);
						Assert.That(math.all(math.isfinite(g0)), Is.True);
						if (pos.z > 25.2f) {
							var epsVpx = 1e-3f; // ~5.4e-7 m
							var epsSi = epsVpx * UnifiedContactLaw.Length;
							for (var axis = 0; axis < 3; axis++) {
								var step = axis == 0 ? new float3(epsVpx, 0, 0) : axis == 1 ? new float3(0, epsVpx, 0) : new float3(0, 0, epsVpx);
								ballMap[1] = new BallState { Id = 1, Position = pos + step, Radius = 25f, Mass = 1f };
								iron.Prepare(ref state, ref balls, 0.001);
								var gp = iron.Gradient(0, rSi, double3.zero, false, out _);
								ballMap[1] = new BallState { Id = 1, Position = pos - step, Radius = 25f, Mass = 1f };
								iron.Prepare(ref state, ref balls, 0.001);
								var gm = iron.Gradient(0, rSi, double3.zero, false, out _);
								var colFd = (gp - gm) / (2 * epsSi);
								var colH = axis == 0 ? hMid.c0 : axis == 1 ? hMid.c1 : hMid.c2;
								Assert.That(math.distance(colH, colFd), Is.LessThan(1e-3 * (1 + math.length(colFd))),
									$"Hessian col {axis} at pos={pos}");
							}
							ballMap[1] = new BallState { Id = 1, Position = pos, Radius = 25f, Mass = 1f };
							iron.Prepare(ref state, ref balls, 0.001);
						} else {
							// For gap <= MinGap, dE/dg is constant in gap so H_zz == 0 identically, and H_xz == d(g_z)/dx
							Assert.That(hMid.c2.z, Is.EqualTo(0.0).Within(1e-12));
						}
					}
				}
			} finally {
				balls.Dispose();
				ballMap.Dispose();
				magnets.Dispose();
				iron.Dispose();
			}
		}

		[Test]
		public void MultipoleClusterNonCoplanarAndWarmSeedMatchSymmetry()
		{
			// Exercises 4-ball tight near cluster (deg=3 -> _farBase + _nearTrans O(N^2) Feedback),
			// 2 far balls (FarForce half-m), non-coplanar elevation (ct != 0 SeriesTerm + packed Re/Im rotation),
			// single-pole rotated warm-start (angle != 0), and multi-pole warm-start (angle == 0 MemCpy fast path).
			var solver = new UnifiedMultipoles();
			var poles1 = new NativeList<double4>(1, Allocator.Temp);
			var poles2 = new NativeList<double4>(2, Allocator.Temp);
			try {
				solver.Build(true);
				poles1.Add(new double4(0, 0, 0, 1));
				poles2.Add(new double4(0, 0, 0, 1));
				poles2.Add(new double4(0.15, 0, 0, 1));

				// 4-ball symmetric square cluster over pole 0 (all adjacent gaps < 12 mm -> deg >= 2, plus 2 far balls on pole 1)
				var basePositions = new[] {
					new double3(-0.019, 0.0, 0.0135),
					new double3( 0.019, 0.0, 0.0135),
					new double3( 0.0, -0.019, 0.0135),
					new double3( 0.0,  0.019, 0.0135),
					new double3( 0.132, 0.0, 0.0155), // elevated -> ct != 0
					new double3( 0.168, 0.005, 0.0135),
				};
				for (var i = 0; i < basePositions.Length; i++) {
					solver.Balls.Add(new UnifiedMultipoles.Body { Id = i + 1, Position = basePositions[i] });
				}
				// Cold solve under 1 pole
				solver.Solve(in poles1);
				var f0 = solver.Balls[0].Force;
				var f1 = solver.Balls[1].Force;
				var f2 = solver.Balls[2].Force;
				var f3 = solver.Balls[3].Force;
				Assert.That(math.all(math.isfinite(f0)), Is.True);
				// Lateral dipole-dipole repulsion over vertical steel-core pole (symmetric across cluster)
				Assert.That(f0.x, Is.LessThan(0.0));
				Assert.That(f1.x, Is.GreaterThan(0.0));
				Assert.That(f2.y, Is.LessThan(0.0));
				Assert.That(f3.y, Is.GreaterThan(0.0));

				// Rotate entire configuration by +15 deg around Z for single-pole warm seed (angle != 0)
				math.sincos(0.2617993878, out var s, out var c);
				for (var i = 0; i < basePositions.Length; i++) {
					var p = basePositions[i];
					var b = solver.Balls[i];
					b.Position = new double3(c * p.x - s * p.y, s * p.x + c * p.y, p.z);
					solver.Balls[i] = b;
				}
				solver.Solve(in poles1);
				var fRotWarm = solver.Balls[0].Force;
				// Compare against cold solve at rotated pose (rotated force must match rotated f0)
				solver.Reset();
				solver.Solve(in poles1);
				var fRotCold = solver.Balls[0].Force;
				Assert.That(math.distance(fRotWarm, fRotCold), Is.LessThan(2e-2));
				var f0Rot = new double3(c * f0.x - s * f0.y, s * f0.x + c * f0.y, f0.z);
				Assert.That(math.distance(fRotCold, f0Rot), Is.LessThan(1e-6));

				// Multi-pole warm solve (poles.Length == 2 -> angle == 0 MemCpy fast path in Seed)
				solver.Reset();
				for (var i = 0; i < basePositions.Length; i++) {
					var b = solver.Balls[i];
					b.Position = basePositions[i];
					solver.Balls[i] = b;
				}
				solver.Solve(in poles2);
				var fMultiCold = solver.Balls[4].Force;
				Assert.That(math.all(math.isfinite(fMultiCold)), Is.True);
				solver.Solve(in poles2);
				var fMultiWarm = solver.Balls[4].Force;
				Assert.That(math.distance(fMultiWarm, fMultiCold), Is.LessThan(1e-3));
			} finally {
				solver.Dispose();
				poles1.Dispose();
				poles2.Dispose();
			}
		}
	}
}
