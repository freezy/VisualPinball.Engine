// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace VisualPinball.Unity.Test
{
	public class NormalRepackComputeTests
	{
		[Test]
		public void LargerSourceIsShrunkNotCropped()
		{
			// 4x4 normal map: red is set in the right half, green in the top half (texel rows run bottom-up)
			var result = Repack(4, 4, (x, y) => new Color32((byte)(x >= 2 ? 255 : 0), (byte)(y >= 2 ? 255 : 0), 0, 255), 2, 2);
			// the AG layout keeps x in alpha and y in green; each texel is the whole 2x2 block it covers
			Assert.That(result[1].a, Is.EqualTo(255), "bottom right holds the right half's x");
			Assert.That(result[1].g, Is.EqualTo(0), "bottom right holds the bottom half's y");
			Assert.That(result[2].a, Is.EqualTo(0), "top left holds the left half's x");
			Assert.That(result[2].g, Is.EqualTo(255), "top left holds the top half's y");
		}

		[Test]
		public void TheEdgeIsKeptWhenTheSizesAreNotAWholeRatioApart()
		{
			// 3x1 normal map with red only in its last column, shrunk to 2x1
			var result = Repack(3, 1, (x, _) => new Color32((byte)(x == 2 ? 255 : 0), 0, 0, 255), 2, 1);
			Assert.That(result[0].a, Is.EqualTo(0), "the left texel covers the first column only");
			Assert.That(result[1].a, Is.InRange(120, 135), "the right texel averages the last two columns");
		}

		// a flat part, its steep edge, the edge's padding and a slope without a flat texel in reach, in the AG layout
		private static Color32 EdgedPart(int x, int y) => x < 8 ? new Color32(255, 128, 255, 129) : x < 16 ? new Color32(255, 128, 255, 210) : new Color32(255, 40, 255, 128);

		[Test]
		public void SteepEdgesNextToFlatTexelsAreSoftenedInTheSmallerMips()
		{
			var repack = new VpeNormalRepackCompute();
			if (!repack.Initialize()) Assert.Ignore("Compute shaders are not available.");
			const int size = 32;
			var normals = new RenderTexture(size, size, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear) { enableRandomWrite = true, useMipMap = true, autoGenerateMips = false };
			var source = new Texture2D(size, size, TextureFormat.RGBA32, false, true);
			try {
				source.SetPixels32(Enumerable.Range(0, size * size).Select(i => EdgedPart(i % size, i / size)).ToArray());
				source.Apply(false);
				normals.Create();
				Graphics.CopyTexture(source, 0, 0, normals, 0, 0);
				normals.GenerateMips();
				repack.SoftenSteepEdges(normals);

				var full = Read(normals, 0);
				Assert.That(full[8].a, Is.EqualTo(210), "the full size keeps its edges");
				var half = Read(normals, 1);
				Assert.That(half[3].a, Is.EqualTo(129), "flat texels stay");
				Assert.That(half[4].a, Is.InRange(152, 154), "the edge keeps a part of its tilt");
				Assert.That(half[5].a, Is.InRange(152, 154));
				Assert.That(half[6].a, Is.EqualTo(210), "steep texels out of a flat one's reach stay");
				Assert.That(half[12].g, Is.EqualTo(40), "slopes stay");
			} finally {
				Object.DestroyImmediate(normals);
				Object.DestroyImmediate(source);
			}
		}

		[Test]
		public void TheCpuSoftensTheSameEdges()
		{
			const int size = 16;
			var pixels = Enumerable.Range(0, size * size).SelectMany(i => {
				var c = EdgedPart(i % size * 2, i / size * 2);
				return new[] { c.r, c.g, c.b, c.a };
			}).ToArray();
			var softened = VpeTextureCook.SoftenSteepEdges(pixels, size, size);
			Assert.That(new[] { 3, 4, 5, 6 }.Select(x => (int)softened[x * 4 + 3]), Is.EqualTo(new[] { 129, 153, 153, 210 }));
			Assert.That(softened[12 * 4 + 1], Is.EqualTo(40));
			Assert.That(pixels[4 * 4 + 3], Is.EqualTo(210), "the source isn't changed");
		}

		[Test]
		public void OnlyMapsOfOpaqueMaterialsWithMetalAreSoftened()
		{
			VpeMaterialProfile Lit(string normal, string surface = VpeSurfaceTypes.Opaque, float metal = 1f, string mask = "mask") => new() {
				Type = VpeMaterialTypes.Lit,
				Lit = new VpeLitProfile {
					NormalMap = new VpeNormalMapRef { TextureId = normal }, SurfaceType = surface, MetallicRemap = new Vector2(0f, metal),
					MaskMap = mask == null ? null : new VpeTextureRef { TextureId = mask },
				},
			};
			var payload = new VpeMaterialsPayload {
				Profiles = new[] {
					Lit("ramp"), Lit("ramp"), Lit("clear", VpeSurfaceTypes.Transparent), Lit("rubber", metal: 0f), Lit("ball", mask: null),
					Lit("shared"), Lit("shared", VpeSurfaceTypes.Transparent), Lit("decal"),
					new VpeMaterialProfile { Decal = new VpeDecalProfile { NormalMap = new VpeNormalMapRef { TextureId = "decal" } } },
				},
			};
			Assert.That(VpeTextureCook.CollectEdgedNormalTextureIds(payload), Is.EquivalentTo(new[] { "ramp" }));
			Assert.That(VpeTextureCook.CollectEdgedNormalTextureIds(new VpeMaterialsPayload()), Is.Empty);
		}

		private static Color32[] Read(RenderTexture source, int mip)
		{
			var size = source.width >> mip;
			var level = RenderTexture.GetTemporary(size, size, 0, source.graphicsFormat);
			var read = new Texture2D(size, size, TextureFormat.RGBA32, false, true);
			var active = RenderTexture.active;
			try {
				Graphics.CopyTexture(source, 0, mip, level, 0, 0);
				RenderTexture.active = level;
				read.ReadPixels(new Rect(0, 0, size, size), 0, 0, false);
				return read.GetPixels32();
			} finally {
				RenderTexture.active = active;
				RenderTexture.ReleaseTemporary(level);
				Object.DestroyImmediate(read);
			}
		}

		private static Color32[] Repack(int width, int height, Func<int, int, Color32> pixel, int cookedWidth, int cookedHeight)
		{
			var repack = new VpeNormalRepackCompute();
			if (!repack.Initialize()) Assert.Ignore("Compute shaders are not available.");
			var source = new Texture2D(width, height, TextureFormat.RGBA32, false, true);
			var dest = new RenderTexture(cookedWidth, cookedHeight, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear) { enableRandomWrite = true };
			var read = new Texture2D(cookedWidth, cookedHeight, TextureFormat.RGBA32, false, true);
			var active = RenderTexture.active;
			try {
				var pixels = new Color32[width * height];
				for (var y = 0; y < height; y++) {
					for (var x = 0; x < width; x++) pixels[y * width + x] = pixel(x, y);
				}
				source.SetPixels32(pixels);
				source.Apply(false);
				dest.Create();
				repack.Repack(source, dest, cookedWidth, cookedHeight);
				RenderTexture.active = dest;
				read.ReadPixels(new Rect(0, 0, cookedWidth, cookedHeight), 0, 0, false);
				read.Apply(false);
				return read.GetPixels32();
			} finally {
				RenderTexture.active = active;
				Object.DestroyImmediate(source);
				Object.DestroyImmediate(dest);
				Object.DestroyImmediate(read);
			}
		}
	}
}
