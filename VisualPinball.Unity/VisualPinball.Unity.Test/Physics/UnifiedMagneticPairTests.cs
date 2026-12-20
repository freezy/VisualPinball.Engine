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
using Unity.Collections;
using Unity.Mathematics;

namespace VisualPinball.Unity.Test
{
	public class UnifiedMagneticPairTests
	{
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
	}
}
