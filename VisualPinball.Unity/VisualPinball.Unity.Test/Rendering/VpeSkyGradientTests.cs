// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
//
// SPDX-License-Identifier: GPL-3.0-or-later

using NUnit.Framework;
using UnityEngine;

namespace VisualPinball.Unity.Test
{
	public sealed class VpeSkyGradientTests
	{
		private static readonly VpeSkyGradient Gradient = new(Color.blue, Color.green, Color.red);

		[Test]
		public void ColoursAreUpAtTheHorizonAndDown()
		{
			Assert.That(Gradient.Evaluate(1f), Is.EqualTo(Color.blue));
			Assert.That(Gradient.Evaluate(0f), Is.EqualTo(Color.green));
			Assert.That(Gradient.Evaluate(-1f), Is.EqualTo(Color.red));
			Assert.That(Gradient.Evaluate(5f), Is.EqualTo(Color.blue), "out of range clamps");
		}

		[Test]
		public void FacesLookWhereTheirNamesSay()
		{
			AssertDirection(CubemapFace.PositiveX, Vector3.right);
			AssertDirection(CubemapFace.NegativeX, Vector3.left);
			AssertDirection(CubemapFace.PositiveY, Vector3.up);
			AssertDirection(CubemapFace.NegativeY, Vector3.down);
			AssertDirection(CubemapFace.PositiveZ, Vector3.forward);
			AssertDirection(CubemapFace.NegativeZ, Vector3.back);
			// the top row of a side face looks up
			Assert.That(VpeSkyGradient.FaceDirection(CubemapFace.PositiveZ, 0f, -1f).y, Is.GreaterThan(0f));
			Assert.That(VpeSkyGradient.FaceDirection(CubemapFace.NegativeX, 0f, 1f).y, Is.LessThan(0f));
		}

		[Test]
		public void SideFacesRunFromTheTopColourDown()
		{
			var pixels = Gradient.FacePixels(CubemapFace.PositiveZ, 8);
			Assert.That(pixels[0].b, Is.GreaterThan(pixels[0].r), "first row is the upper one");
			Assert.That(pixels[7 * 8].r, Is.GreaterThan(pixels[7 * 8].b), "last row is the lower one");
		}

		[Test]
		public void CubemapHasMips()
		{
			var cube = Gradient.CreateCubemap(16);
			try {
				Assert.That(cube.width, Is.EqualTo(16));
				Assert.That(cube.mipmapCount, Is.EqualTo(5));
				Assert.That(cube.format, Is.EqualTo(TextureFormat.RGBAHalf));
			} finally {
				Object.DestroyImmediate(cube);
			}
		}

		private static void AssertDirection(CubemapFace face, Vector3 expected)
		{
			var dir = VpeSkyGradient.FaceDirection(face, 0f, 0f);
			Assert.That(Vector3.Distance(dir, expected), Is.LessThan(1e-5f), face.ToString());
		}
	}
}
