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
