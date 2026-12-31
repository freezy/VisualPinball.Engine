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
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace VisualPinball.Unity.Test
{
	/// <summary>
	/// Everything here is read back from the GPU, so it checks what a shader samples, not what the CPU arrays say.
	/// </summary>
	public class CubemapRotationTests
	{
		private const int Size = 8;

		[SetUp]
		public void Setup()
		{
			if (!VpeCubemapRotation.IsSupported) {
				Assert.Ignore("Cubemaps can't be turned on this GPU.");
			}
		}

		[Test]
		public void UnturnedComesOutAsItWent()
		{
			var source = new Cubemap(Size, TextureFormat.RGBAHalf, false) { filterMode = FilterMode.Point };
			RenderTexture turned = null, copy = null;
			try {
				for (var face = 0; face < 6; face++) {
					var pixels = new Color[Size * Size];
					for (var i = 0; i < pixels.Length; i++) {
						pixels[i] = new Color((face + 1) / 6f, (i % Size + 0.5f) / Size, (i / Size + 0.5f) / Size, 1f);
					}
					source.SetPixels(pixels, (CubemapFace)face);
				}
				source.Apply(false, false);
				turned = VpeCubemapRotation.Rotate(source, Quaternion.identity);
				copy = Cube(Size);
				Graphics.CopyTexture(source, copy);

				for (var face = 0; face < 6; face++) {
					var expected = Read(copy, face);
					var actual = Read(turned, face);
					for (var i = 0; i < expected.Length; i++) {
						Assert.That(Distance(actual[i], expected[i]), Is.LessThan(0.01f), $"{(CubemapFace)face} texel {i % Size},{i / Size}: {actual[i]}, {expected[i]} expected");
					}
				}
			} finally {
				Object.DestroyImmediate(source);
				Object.DestroyImmediate(turned);
				Object.DestroyImmediate(copy);
			}
		}

		[Test]
		public void ASourceWithoutSmallMipsIsAveragedDown()
		{
			// a checkerboard, which single samples would take as all black or all white
			var source = new Cubemap(64, TextureFormat.RGBAHalf, false) { filterMode = FilterMode.Point };
			RenderTexture turned = null;
			try {
				var pixels = new Color[64 * 64];
				for (var i = 0; i < pixels.Length; i++) {
					pixels[i] = (i % 64 + i / 64) % 2 == 0 ? Color.white : Color.black;
				}
				for (var face = 0; face < 6; face++) {
					source.SetPixels(pixels, (CubemapFace)face);
				}
				source.Apply(false, false);
				turned = VpeCubemapRotation.Rotate(source, Quaternion.identity, 4);
				Assert.That(turned.width, Is.EqualTo(4));
				Assert.That(turned.mipmapCount, Is.EqualTo(1));
				foreach (var texel in Read(turned, 0)) {
					Assert.That(texel.r, Is.EqualTo(0.5f).Within(0.05f));
				}
			} finally {
				Object.DestroyImmediate(source);
				Object.DestroyImmediate(turned);
			}
		}

		[Test]
		public void TurnsLikeATransform()
		{
			var source = new Cubemap(Size, TextureFormat.RGBAHalf, false) { filterMode = FilterMode.Point };
			RenderTexture turned = null;
			try {
				for (var face = 0; face < 6; face++) {
					var pixels = new Color[Size * Size];
					for (var i = 0; i < pixels.Length; i++) {
						pixels[i] = face == (int)CubemapFace.PositiveZ ? Color.red : Color.black;
					}
					source.SetPixels(pixels, (CubemapFace)face);
				}
				source.Apply(false, false);
				// a room turned by +90° puts what was ahead (+Z) on the right (+X)
				turned = VpeCubemapRotation.Rotate(source, Quaternion.Euler(0f, 90f, 0f));
				Assert.That(Center(turned, CubemapFace.PositiveX).r, Is.GreaterThan(0.9f));
				Assert.That(Center(turned, CubemapFace.PositiveZ).r, Is.LessThan(0.1f));
				Assert.That(Center(turned, CubemapFace.NegativeX).r, Is.LessThan(0.1f));
			} finally {
				Object.DestroyImmediate(source);
				Object.DestroyImmediate(turned);
			}
		}

		[TestCase(35f)]
		[TestCase(-35f)]
		public void GradientSkyIsBrightAboveTheHorizon(float elevation)
		{
			var gradient = new VpeSkyGradient(Color.red, Color.green, Color.blue, 1f);
			var sky = gradient.CreateCubemap(32);
			RenderTexture turned = null;
			try {
				// turned so +X shows what the sky has at this elevation, ahead on the +X side
				var rotation = Quaternion.Euler(0f, 0f, -elevation);
				turned = VpeCubemapRotation.Rotate(sky, rotation);
				var looked = Quaternion.Inverse(rotation) * Vector3.right;
				Assert.That(looked.y, Is.EqualTo(Mathf.Sin(elevation * Mathf.Deg2Rad)).Within(1e-4f));

				var expected = gradient.Evaluate(looked.y);
				var actual = Center(turned, CubemapFace.PositiveX);
				Assert.That(Distance(actual, expected), Is.LessThan(0.08f), $"{actual}, {expected} expected");
			} finally {
				Object.DestroyImmediate(sky);
				Object.DestroyImmediate(turned);
			}
		}

		private static RenderTexture Cube(int size)
		{
			var cube = new RenderTexture(new RenderTextureDescriptor(size, size, GraphicsFormat.R16G16B16A16_SFloat, GraphicsFormat.None, 1) {
				dimension = TextureDimension.Cube,
			});
			cube.Create();
			return cube;
		}

		// The face's texels as they are in memory, from its first row.
		private static Color[] Read(RenderTexture cube, int face)
		{
			var request = AsyncGPUReadback.Request(cube, 0, 0, cube.width, 0, cube.height, face, 1, TextureFormat.RGBAFloat);
			request.WaitForCompletion();
			Assert.That(request.hasError, Is.False, "readback failed");
			var data = request.GetData<float>();
			var colors = new Color[cube.width * cube.height];
			for (var i = 0; i < colors.Length; i++) {
				colors[i] = new Color(data[i * 4], data[i * 4 + 1], data[i * 4 + 2], data[i * 4 + 3]);
			}
			return colors;
		}

		// The mean of the four texels around a face's centre: the direction the face is named after.
		private static Color Center(RenderTexture cube, CubemapFace face)
		{
			var pixels = Read(cube, (int)face);
			var half = cube.width / 2;
			var sum = pixels[(half - 1) * cube.width + half - 1] + pixels[(half - 1) * cube.width + half]
				+ pixels[half * cube.width + half - 1] + pixels[half * cube.width + half];
			return sum / 4f;
		}

		private static float Distance(Color a, Color b) => Mathf.Max(Mathf.Abs(a.r - b.r), Mathf.Max(Mathf.Abs(a.g - b.g), Mathf.Abs(a.b - b.b)));
	}
}
