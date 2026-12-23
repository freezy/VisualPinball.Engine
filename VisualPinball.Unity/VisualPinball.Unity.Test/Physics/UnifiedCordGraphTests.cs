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
	public class UnifiedCordGraphTests
	{
		[TestCase(-0.011)]
		[TestCase(0.011)]
		public void ClearPostDoesNotDeflectRestingSpan(double y)
		{
			var graph = new UnifiedCordGraph(Allocator.Temp);
			try {
				graph.Begin(0.18, new double2(0.010795), default, 0, 0);
				graph.Stop(new double2(0.075, y), 0.010);
				Assert.That(graph.Solve(out var length), Is.True);
				Assert.That(length, Is.Zero.Within(1e-10));
			} finally { graph.Dispose(); }
		}

		// bandpd::evaluate, in metres. Gradients are dL/d(ball, plate).
		[TestCase(0, 0.00269416372281, 0.04168811532, -0.3511109563, -0.596338755, -0.415912253, 1.349815551)]
		[TestCase(1, 0.00341088859421, 0.009025783147, -0.4437319763, -0.596338755, -0.5206568942, 1.287219779)]
		[TestCase(2, 0.00269416372281, 0.04168811532, -0.3511109563, -0.596338755, -0.415912253, 1.349815551)]
		[TestCase(3, 0.00243142124914, 0.04168811532, -0.3511109563, -0.5451288116, -0.415912253, 1.298605608)]
		[TestCase(4, 0.00115514667563, -0.04528815147, -0.03442430033, -0.307879067, 0, 0)]
		[TestCase(5, 0.00253529132881, -0.04528815147, -0.03442430033, -0.5331877641, 0.4168813042, 0)]
		[TestCase(6, 0.00344525383897, -0.07883333418, -0.577693192, -0.3166641058, 0, 0)]
		public void MatchBandPath(int fixture, double length, double ax, double ay, double by, double cy, double lift)
		{
			var graph = new UnifiedCordGraph(Allocator.Temp);
			try {
				const double r = 0.01673225;
				var offset = fixture == 1 ? -0.005 : 0;
				graph.Begin(0.18, new double2(0.010795), new double2(0.045, 0.135), fixture < 4 ? 0.009589 : 0, 0.002 + offset);
				if (fixture >= 2) graph.Stop(new double2(0.075, -0.011), 0.01);
				var a = fixture == 6 ? new double2(0.025, 0.008) : fixture >= 4 ? new double2(0.074, 0.014) : new double2(0.045, 0.016 + offset);
				var b = fixture >= 4 ? new double2(0.110, 0.009) : new double2(0.091, 0.016 + offset);
				var c = fixture == 5 ? new double2(0.145, -0.014) : new double2(0.136, 0.015 + offset);
				var z = fixture == 3 ? 0.004 : 0;
				graph.Ball(0, a, r, 0, 1);
				graph.Ball(1, b, math.sqrt(r * r - z * z), z, 1);
				graph.Ball(2, c, r, 0, fixture == 5 ? -1 : 1);
				Assert.That(graph.Solve(out var actual), Is.True);
				var i = graph.First;
				Assert.That(actual, Is.EqualTo(length).Within(1e-11));
				Assert.That(graph.Gradient(i).x, Is.EqualTo(ax).Within(1e-8));
				Assert.That(graph.Gradient(i).y, Is.EqualTo(ay).Within(1e-8));
				Assert.That(graph.Gradient(i + 1).y, Is.EqualTo(by).Within(1e-8));
				Assert.That(graph.Gradient(i + 2).y, Is.EqualTo(cy).Within(1e-8));
				Assert.That(graph.LiftSlope, Is.EqualTo(lift).Within(1e-8));
				if (fixture == 3) Assert.That(graph.Gradient(i + 1).z, Is.EqualTo(-0.1278438764).Within(1e-8));
			} finally { graph.Dispose(); }
		}

		[Test]
		public void ClearRejectsBackwardTangentCrossingOwnVertical()
		{
			// Regression: skipping the vertical-side check on endpoint circles
			// allowed a backward doubling-back tangent where no valid path exists.
			var graph = new UnifiedCordGraph(Allocator.Temp);
			try {
				graph.Begin(0.18, new double2(0.010795), default, 0, 0);
				graph.Ball(0, new double2(0.0957976, 0.0159578), 0.0134152, 0, -1);
				graph.Ball(1, new double2(0.1036349, -0.0138700), 0.0134152, 0, 1);
				graph.Ball(2, new double2(0.0096027, 0.0275003), 0.0167323, 0, 1);
				Assert.That(graph.Solve(out _), Is.False);
			} finally { graph.Dispose(); }
		}

		[Test]
		public void ContainedBallAndArcBisectorRemainValid()
		{
			// Exercises OverlapMask containment (small circle inside large) and
			// the arc bisector path in UnifiedCordGraph.Arc.
			var graph = new UnifiedCordGraph(Allocator.Temp);
			try {
				graph.Begin(0.18, new double2(0.01), default, 0, 0);
				graph.Ball(0, new double2(0.09, -0.03), 0.018, 0, 1);
				graph.Ball(1, new double2(0.09, -0.03), 0.008, 0, 1);
				Assert.That(graph.Solve(out var ext), Is.True);
				Assert.That(ext, Is.GreaterThan(0.01));
				// Outer ball carries the cord; inner contained ball has zero gradient.
				Assert.That(math.length(graph.Gradient(graph.First)), Is.GreaterThan(0.5));
				Assert.That(math.length(graph.Gradient(graph.First + 1)), Is.LessThan(1e-12));
			} finally { graph.Dispose(); }
		}
	}
}
