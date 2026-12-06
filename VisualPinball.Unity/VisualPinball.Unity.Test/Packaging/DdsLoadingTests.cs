// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace VisualPinball.Unity.Test
{
	public class DdsLoadingTests
	{
		private string _cache, _previousCache;

		[SetUp]
		public void Setup()
		{
			_cache = Path.Combine(Path.GetTempPath(), "vpe-dds-" + Guid.NewGuid().ToString("N"));
			_previousCache = VpeIntegrity.CacheRoot;
			VpeIntegrity.CacheRoot = _cache;
		}

		[TearDown]
		public void Teardown()
		{
			VpeIntegrity.CacheRoot = _previousCache;
			if (Directory.Exists(_cache)) {
				Directory.Delete(_cache, true);
			}
		}

		[Test]
		public void LayoutCountsBlocksPerMipAndFace()
		{
			Assert.That(VpeDdsImage.MipLength(1, 1), Is.EqualTo(16));
			Assert.That(VpeDdsImage.MipLength(5, 8), Is.EqualTo(2 * 2 * 16));
			Assert.That(VpeDdsImage.FullMipCount(16, 16), Is.EqualTo(5));
			Assert.That(VpeDdsImage.FullMipCount(16, 4), Is.EqualTo(5));
			// 16 + 8 + 4 + 2 + 1: 16 blocks, 4, then three single blocks
			Assert.That(VpeDdsImage.ChainLength(16, 16, 5), Is.EqualTo((16 + 4 + 1 + 1 + 1) * 16));
			Assert.That(VpeDdsImage.DataLength(16, 16, 5, 6), Is.EqualTo(6 * (16 + 4 + 1 + 1 + 1) * 16));

			var image = Image(VpeDdsFormat.Bc6h, 16, 16, 5, 6);
			Assert.That(image.Offset(0, 0), Is.EqualTo(0));
			Assert.That(image.Offset(0, 1), Is.EqualTo(16 * 16));
			Assert.That(image.Offset(1, 0), Is.EqualTo(VpeDdsImage.ChainLength(16, 16, 5)));
			Assert.That(image.Offset(5, 4), Is.EqualTo(image.Data.Length - 16));
		}

		[TestCase(VpeDdsFormat.Bc6h, 64, 32, 7, 1)]
		[TestCase(VpeDdsFormat.Bc7, 8, 8, 1, 1)]
		[TestCase(VpeDdsFormat.Bc7Srgb, 20, 12, 3, 1)]
		[TestCase(VpeDdsFormat.Bc6h, 32, 32, 6, 6)]
		[TestCase(VpeDdsFormat.Bc7, 16, 16, 5, 6)]
		public void RoundTripsThroughTheFile(VpeDdsFormat format, int width, int height, int mips, int faces)
		{
			var image = Image(format, width, height, mips, faces);
			var read = VpeDdsImage.Parse(image.ToBytes());
			Assert.That(read.Format, Is.EqualTo(format));
			Assert.That(read.Width, Is.EqualTo(width));
			Assert.That(read.Height, Is.EqualTo(height));
			Assert.That(read.MipCount, Is.EqualTo(mips));
			Assert.That(read.Faces, Is.EqualTo(faces));
			Assert.That(read.Data, Is.EqualTo(image.Data));
		}

		[Test]
		public void RefusesWhatItDoesntRead()
		{
			var bytes = Image(VpeDdsFormat.Bc6h, 8, 8, 4, 1).ToBytes();
			Assert.Throws<InvalidDataException>(() => VpeDdsImage.Parse(new byte[10]));

			var wrongMagic = (byte[])bytes.Clone();
			wrongMagic[0] = (byte)'X';
			Assert.Throws<InvalidDataException>(() => VpeDdsImage.Parse(wrongMagic));

			var truncated = new byte[bytes.Length - 16];
			Array.Copy(bytes, truncated, truncated.Length);
			Assert.Throws<InvalidDataException>(() => VpeDdsImage.Parse(truncated));

			var signed = (byte[])bytes.Clone();
			signed[128] = 96; // DXGI_FORMAT_BC6H_SF16
			Assert.Throws<InvalidDataException>(() => VpeDdsImage.Parse(signed));

			var bc1 = (byte[])bytes.Clone();
			bc1[128] = 71; // DXGI_FORMAT_BC1_UNORM
			Assert.Throws<InvalidDataException>(() => VpeDdsImage.Parse(bc1));

			var legacy = (byte[])bytes.Clone();
			legacy[84] = (byte)'D'; legacy[85] = (byte)'X'; legacy[86] = (byte)'T'; legacy[87] = (byte)'5';
			Assert.Throws<InvalidDataException>(() => VpeDdsImage.Parse(legacy));

			var tooManyMips = (byte[])bytes.Clone();
			tooManyMips[28] = 9;
			Assert.Throws<InvalidDataException>(() => VpeDdsImage.Parse(tooManyMips));

			Assert.Throws<InvalidDataException>(() => new VpeDdsImage(VpeDdsFormat.Bc6h, 16, 8, 1, 6, new byte[VpeDdsImage.DataLength(16, 8, 1, 6)]));
			Assert.Throws<InvalidDataException>(() => new VpeDdsImage(VpeDdsFormat.Bc7, 6, 8, 1, 1, new byte[VpeDdsImage.DataLength(6, 8, 1, 1)]), "whole blocks only");

			var pixelFormat = (byte[])bytes.Clone();
			pixelFormat[76] = 24;
			Assert.Throws<InvalidDataException>(() => VpeDdsImage.Parse(pixelFormat));

			var cubeFlagOnly = (byte[])bytes.Clone();
			cubeFlagOnly[113] = 0xFE; // DDSCAPS2_CUBEMAP and all faces in the legacy header, no cube flag in the DX10 one
			Assert.Throws<InvalidDataException>(() => VpeDdsImage.Parse(cubeFlagOnly));

			var cube = Image(VpeDdsFormat.Bc6h, 8, 8, 1, 6).ToBytes();
			cube[113] = 0x02; // the cube flag in both headers, but only DDSCAPS2_CUBEMAP and the first face
			Assert.Throws<InvalidDataException>(() => VpeDdsImage.Parse(cube));
		}

		[Test]
		public void ChecksTheLimitBeforeReadingThePixels()
		{
			var image = Image(VpeDdsFormat.Bc6h, 64, 64, 7, 6);
			var bytes = image.ToBytes();
			Assert.Throws<InvalidDataException>(() => VpeDdsImage.Parse(bytes, image.Data.Length - 1));

			var stream = new MemoryStream(bytes);
			Assert.Throws<InvalidDataException>(() => VpeDdsImage.Parse(stream, bytes.Length, image.Data.Length - 1));
			Assert.That(stream.Position, Is.EqualTo(VpeDdsImage.DataOffset), "only the header was read");

			var read = VpeDdsImage.Parse(new MemoryStream(bytes), bytes.Length, image.Data.Length);
			Assert.That(read.Data, Is.EqualTo(image.Data));
			Assert.Throws<InvalidDataException>(() => VpeDdsImage.Parse(new MemoryStream(bytes), bytes.Length - 16));
			var longer = new byte[bytes.Length + 1];
			bytes.CopyTo(longer, 0);
			Assert.Throws<InvalidDataException>(() => VpeDdsImage.Parse(new MemoryStream(longer), bytes.Length));
		}

		[TestCase(VpeDdsFormat.Bc6h)]
		[TestCase(VpeDdsFormat.Bc7)]
		public void Uploads2DWithItsMipChain(VpeDdsFormat format)
		{
			if (!VpeDdsImage.IsSupported(format)) Assert.Ignore($"{format} can't be sampled on this GPU.");
			var texture = Image(format, 64, 32, 7, 1).CreateTexture2D("test");
			try {
				Assert.That(texture.width, Is.EqualTo(64));
				Assert.That(texture.height, Is.EqualTo(32));
				Assert.That(texture.mipmapCount, Is.EqualTo(7));
				Assert.That(texture.graphicsFormat, Is.EqualTo(VpeDdsImage.ToGraphicsFormat(format)));
				Assert.That(texture.isReadable, Is.False);
			} finally {
				Object.DestroyImmediate(texture);
			}
		}

		[TestCase(VpeDdsFormat.Bc6h, 5)]
		[TestCase(VpeDdsFormat.Bc6h, 1)]
		[TestCase(VpeDdsFormat.Bc7, 3)]
		public void UploadsCubemapsFaceByFaceAndMipByMip(VpeDdsFormat format, int mips)
		{
			if (!VpeDdsImage.IsSupported(format)) Assert.Ignore($"{format} can't be sampled on this GPU.");
			var cube = Image(format, 16, 16, mips, 6).CreateCubemap("test");
			try {
				Assert.That(cube.width, Is.EqualTo(16));
				Assert.That(cube.mipmapCount, Is.EqualTo(mips));
				Assert.That(cube.graphicsFormat, Is.EqualTo(VpeDdsImage.ToGraphicsFormat(format)));
			} finally {
				Object.DestroyImmediate(cube);
			}
		}

		[Test]
		public void CacheKeepsCubemapsAndBc6hMipChains()
		{
			var cube = Image(VpeDdsFormat.Bc6h, 32, 32, 6, 6);
			var key = VpeSharedTextureCache.LightingKey(VpeIntegrity.Hash(cube.Data));
			Assert.That(VpeSharedTextureCache.TryReadLighting(key), Is.Null);
			VpeSharedTextureCache.WriteLighting(key, cube);
			var read = VpeSharedTextureCache.TryReadLighting(key);
			Assert.That(read, Is.Not.Null);
			Assert.That(read.Format, Is.EqualTo(VpeDdsFormat.Bc6h));
			Assert.That(read.Faces, Is.EqualTo(6));
			Assert.That(read.MipCount, Is.EqualTo(6));
			Assert.That(read.Data, Is.EqualTo(cube.Data));
			Assert.That(VpeSharedTextureCache.TryReadLighting(key, cube.Data.Length - 1), Is.Null, "over the reader's budget");
			Assert.That(VpeSharedTextureCache.TryReadLighting(key, cube.Data.Length), Is.Not.Null);

			var flat = Image(VpeDdsFormat.Bc7, 64, 16, 7, 1);
			var flatKey = VpeSharedTextureCache.LightingKey(VpeIntegrity.Hash(flat.Data));
			VpeSharedTextureCache.WriteLighting(flatKey, flat);
			Assert.That(VpeSharedTextureCache.TryReadLighting(flatKey).Data, Is.EqualTo(flat.Data));

			Assert.That(VpeSharedTextureCache.ExpectedLength(VpePixelFormats.Bc6h, 32, 32, 6, 6), Is.EqualTo(cube.Data.Length));
			Assert.That(VpeSharedTextureCache.ExpectedLength(VpePixelFormats.Rgba32, 32, 32, 1, 6), Is.EqualTo(-1), "no uncompressed cubemaps");
			Assert.That(VpeSharedTextureCache.ExpectedLength(VpePixelFormats.Bc6h, 32, 16, 1, 6), Is.EqualTo(-1), "cubemap faces are square");
		}

		// Pixel data that differs per byte, so a misplaced mip or face shows.
		private static VpeDdsImage Image(VpeDdsFormat format, int width, int height, int mips, int faces)
		{
			var data = new byte[VpeDdsImage.DataLength(width, height, mips, faces)];
			for (var i = 0; i < data.Length; i++) {
				data[i] = (byte)(i * 31 + (i >> 8));
			}
			return new VpeDdsImage(format, width, height, mips, faces, data);
		}
	}
}
