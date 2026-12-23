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
	public class UnifiedMeshTests
	{
		[Test]
		public void DenseFanPreservesCoupledForceAndOneContactRegion()
		{
			const double r = 0.0135, d = 0.0001;
			const int count = 48;
			var dents = new UnifiedDents(Allocator.Temp);
			try {
				// A shallow cone triangulated around its apex. Every wedge shares
				// an edge with the next, but none shares its supporting plane.
				var apex = new double3(0, 0, r - d);
				for (var i = 0; i < count; i++) {
					var a = i * 2 * math.PI_DBL / count;
					var b = (i + 1) * 2 * math.PI_DBL / count;
					var left = new double3(math.cos(a), math.sin(a), -0.003);
					var right = new double3(math.cos(b), math.sin(b), -0.003);
					var n = math.normalize(math.cross(left, right));
					dents.Add(n, r - math.dot(apex, n), i);
					dents.Clip(math.normalize(math.cross(n, left)), apex, r);
					dents.Clip(math.normalize(math.cross(right, n)), apex, r);
				}
				Assert.That(dents.Solve(r), Is.True);
				double3 gradient = 0;
				for (var i = 0; i < count; i++) {
					Assert.That(dents.Faces[i].Component, Is.EqualTo(dents.Faces[0].Component));
					gradient += dents.Faces[i].Energy.Gradient;
				}
				Assert.That(math.length(gradient.xy), Is.LessThan(1e-12));
				// Reference value from full eight-point quadrature of every projected wedge.
				Assert.That(-gradient.z, Is.EqualTo(9.55019e-7).Within(1e-12));
			} finally { dents.Dispose(); }
		}

		// DentSet::Solve, Share for two half planes at kH=1, in metres.
		[TestCase(0, 0, 4.63820654995e-11, 4.49749532467e-08, -8.28251169634e-07)]
		[TestCase(2, 0, 6.90060512311e-11, 8.83906099642e-08, -1.11833406323e-06)]
		[TestCase(2, 0.00012, 7.99814437964e-11, 9.439097557e-08, -1.24567718664e-06)]
		[TestCase(-2, 0, 3.46817937027e-11, 2.47865719352e-08, -6.50484411391e-07)]
		[TestCase(-2, 0.00012, 3.74656531282e-11, 2.15070824983e-08, -6.97297720599e-07)]
		[TestCase(6, 0.00012, 2.51328438121e-10, 3.89279191984e-07, -2.63486963778e-06)]
		[TestCase(-6, 0.00012, 2.36550218611e-11, 5.9893050057e-09, -4.7031780149e-07)]
		public void CreaseMatchesReference(double angle, double offset, double energy, double side, double down)
		{
			const double radius = 0.01349375;
			var p = new double3(offset, 0, radius - 0.00014);
			var dents = new UnifiedDents(Allocator.Temp);
			try {
				math.sincos(math.radians(angle), out var sn, out var cs);
				for (var i = 1; i >= -1; i -= 2) {
					var n = new double3(-i * sn, 0, cs);
					dents.Add(n, radius - math.dot(p, n), 0);
					dents.Clip(new double3(i * cs, 0, sn), p, radius);
				}
				Assert.That(dents.Solve(radius), Is.True);
				var u = dents.Faces[0].Energy;
				Assert.That(u.Value, Is.EqualTo(energy).Within(1e-17));
				Assert.That(u.Gradient.x, Is.EqualTo(side).Within(1e-13));
				Assert.That(u.Gradient.z, Is.EqualTo(down).Within(1e-13));
			} finally { dents.Dispose(); }
		}

		[Test]
		public void EdgeEndUsesTheSamePlaneInBothDirections()
		{
			var a = new float3(31, 100, 0);
			var b = float3.zero;
			// Projecting from A rounds to 10961.001 against a squared
			// length of 10961. The signed projection from B is positive.
			var p = new float3(-23.783417f, 7.3728595f, 0);
			UnifiedGeometry.EdgeOffset(p, a, b, out _, out var forward);
			UnifiedGeometry.EdgeOffset(p, b, a, out _, out var reverse);
			Assert.That(forward && reverse, Is.True);

			var outside = p - 0.01f * a;
			var delta = UnifiedGeometry.EdgeOffset(outside, a, b, out _, out var inside);
			Assert.That(inside, Is.False);
			Assert.That(delta, Is.EqualTo(outside - b));
		}

		[TestCase(2, 0.001)]
		[TestCase(3, 0.022)]
		public void FailedCouplingPreservesTheClippedContactArea(int count, double spacing)
		{
			// Two nearly coincident faces make the first Newton step singular.
			// Two close faces and a distant third stall after partial vertex updates.
			const double r = 0.0135, d = 0.0001;
			var dents = new UnifiedDents(Allocator.Temp);
			try {
				for (var i = 0; i < count; i++) {
					var angle = i == 2 ? 0.9 : i * spacing;
					dents.Add(new double3(0, math.sin(angle), math.cos(angle)), d, i);
					dents.Clip(new double3(1, 0, 0), new double3(0, 0, i * 0.00001), r);
				}
				Assert.That(dents.Solve(r), Is.False);
				for (var i = 0; i < count; i++) {
					Assert.That(dents.Faces[i].Energy.Value, Is.EqualTo(0.2 * math.pow(d, 2.5)).Within(1e-16));
					Assert.That(dents.Faces[i].Elastic.Value, Is.EqualTo(d));
				}
			} finally { dents.Dispose(); }
		}

		[Test]
		public void ConcaveCornerRetainsThreeQuartersOfThePatch()
		{
			const double r = 0.0135, d = 0.0001;
			var dents = new UnifiedDents(Allocator.Temp);
			try {
				var x = new double3(1, 0, 0);
				var y = new double3(0, 1, 0);
				dents.Add(new double3(0, 0, 1), d, 0);
				dents.Clip(-x, 0, r);
				dents.Clip(-y, 0, r);
				Assert.That(dents.Outside(-x), Is.True);
				dents.AddPiece(0, -x, y, r);
				dents.AddPiece(0, y, x, r);
				dents.AddPiece(0, x, -y, r);
				Assert.That(dents.Solve(r), Is.True);
				var u = dents.Faces[0].Energy;
				Assert.That(u.Value, Is.EqualTo(0.3 * math.pow(d, 2.5)).Within(1e-15));
				Assert.That(u.Gradient.z, Is.EqualTo(-0.75 * math.pow(d, 1.5)).Within(1e-12));
				Assert.That(u.Gradient.x, Is.Negative);
				Assert.That(u.Gradient.y, Is.EqualTo(u.Gradient.x).Within(1e-12));
			} finally { dents.Dispose(); }
		}

		[Test]
		public void QuarterDiskAtCorner()
		{
			const double r = 0.0135, d = 0.0001;
			var dents = new UnifiedDents(Allocator.Temp);
			try {
				dents.Add(new double3(0, 0, 1), d, 0);
				dents.Clip(new double3(1, 0, 0), 0, r);
				dents.Clip(new double3(0, 1, 0), 0, r);
				Assert.That(dents.Solve(r), Is.True);
				var u = dents.Faces[0].Energy;
				Assert.That(u.Value, Is.EqualTo(0.1 * math.pow(d, 2.5)).Within(1e-15));
				Assert.That(u.Gradient.z, Is.EqualTo(-0.25 * math.pow(d, 1.5)).Within(1e-12));
			} finally { dents.Dispose(); }
		}
	}
}
