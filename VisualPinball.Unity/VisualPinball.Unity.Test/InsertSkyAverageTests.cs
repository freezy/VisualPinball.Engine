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
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace VisualPinball.Unity.Test
{
	public class InsertSkyAverageTests
	{
		private const int TestCubeSize = 128; // 8 mips (0..7) so mip 6 is distinct from both mip 5 and mip 7.
		private const int ExpectedSampleMip = 6;
		private static readonly int SkyTexturePropertyId = Shader.PropertyToID("_SkyTexture");

		[Test]
		public void SanitizeSkyAverageReturnsFallbackForInvalidOrNonPositiveValues()
		{
			Assert.That(VpeInsertSkyAverage.SanitizeSkyAverage(0f), Is.EqualTo(0f));
			Assert.That(VpeInsertSkyAverage.SanitizeSkyAverage(-1f), Is.EqualTo(0f));
			Assert.That(VpeInsertSkyAverage.SanitizeSkyAverage(float.NaN), Is.EqualTo(0f));
			Assert.That(VpeInsertSkyAverage.SanitizeSkyAverage(float.PositiveInfinity), Is.EqualTo(0f));
			Assert.That(VpeInsertSkyAverage.SanitizeSkyAverage(float.NegativeInfinity), Is.EqualTo(0f));
		}

		[Test]
		public void SanitizeSkyAverageClampsTinyPositiveValuesToMinimum()
		{
			Assert.That(VpeInsertSkyAverage.SanitizeSkyAverage(1e-9f), Is.EqualTo(VpeInsertSkyAverage.MinSkyAverage));
			Assert.That(VpeInsertSkyAverage.SanitizeSkyAverage(0.42f), Is.EqualTo(0.42f).Within(1e-6f));
		}

		[Test]
		public void ComputeHemisphereLuminanceMatchesRec709AverageAndMinimumClamp()
		{
			var avg = VpeInsertSkyAverage.ComputeHemisphereLuminance(
				new float3(1f, 0f, 0f),
				new float3(0f, 1f, 0f),
				new float3(0f, 0f, 1f),
				new float3(1f, 1f, 1f),
				new float3(0f, 0f, 0f));

			// (0.2126 + 0.7152 + 0.0722 + 1.0 + 0.0) * 0.2 = 0.4
			Assert.That(avg, Is.EqualTo(0.4f).Within(1e-6f));

			var black = VpeInsertSkyAverage.ComputeHemisphereLuminance(
				float3.zero, float3.zero, float3.zero, float3.zero, float3.zero);
			Assert.That(black, Is.EqualTo(VpeInsertSkyAverage.MinSkyAverage));
		}

		[Test]
		public void DecodeHdrEnvironmentMatchesLinearAndRgbmDecode()
		{
			// Linear HDR texture: decode.w == 0 -> alpha == 1 -> gain == decode.x
			var linear = VpeInsertSkyAverage.DecodeHdrEnvironment(
				new float4(0.5f, 0.25f, 1.0f, 0.2f),
				new float4(2.5f, 2.2f, 0f, 0f));
			Assert.That(linear.x, Is.EqualTo(1.25f).Within(1e-6f));
			Assert.That(linear.y, Is.EqualTo(0.625f).Within(1e-6f));
			Assert.That(linear.z, Is.EqualTo(2.5f).Within(1e-6f));

			// RGBM-encoded texture: decode.w == 1 -> gain == decode.x * pow(a, decode.y)
			var rgbm = VpeInsertSkyAverage.DecodeHdrEnvironment(
				new float4(0.5f, 0.5f, 0.5f, 0.5f),
				new float4(4.0f, 2.0f, 0f, 1f));
			// gain = 4 * 0.5^2 = 1.0
			Assert.That(rgbm.x, Is.EqualTo(0.5f).Within(1e-6f));
			Assert.That(rgbm.y, Is.EqualTo(0.5f).Within(1e-6f));
			Assert.That(rgbm.z, Is.EqualTo(0.5f).Within(1e-6f));
		}

		[Test]
		public void InlineSamplerSupportGatesDesktopAndExcludesGles3AndNull()
		{
			Assert.That(VpeInsertSkyAverage.IsInlineSamplerSupported(GraphicsDeviceType.Direct3D11), Is.True);
			Assert.That(VpeInsertSkyAverage.IsInlineSamplerSupported(GraphicsDeviceType.Direct3D12), Is.True);
			Assert.That(VpeInsertSkyAverage.IsInlineSamplerSupported(GraphicsDeviceType.Vulkan), Is.True);
			Assert.That(VpeInsertSkyAverage.IsInlineSamplerSupported(GraphicsDeviceType.Metal), Is.True);
			Assert.That(VpeInsertSkyAverage.IsInlineSamplerSupported(GraphicsDeviceType.OpenGLES3), Is.False);
			Assert.That(VpeInsertSkyAverage.IsInlineSamplerSupported(GraphicsDeviceType.OpenGLCore), Is.False);
			Assert.That(VpeInsertSkyAverage.IsInlineSamplerSupported(GraphicsDeviceType.Null), Is.False);
		}

		[Test]
		public void ResetGlobalsRestoresFiveTapFallback()
		{
			Shader.SetGlobalFloat(VpeInsertSkyAverage.SkyAveragePropertyId, 0.85f);
			Shader.SetGlobalFloat(VpeInsertSkyAverage.SkyAverageValidPropertyId, 1f);

			VpeInsertSkyAverage.ResetGlobals();

			Assert.That(Shader.GetGlobalFloat(VpeInsertSkyAverage.SkyAveragePropertyId), Is.EqualTo(0f));
			Assert.That(Shader.GetGlobalFloat(VpeInsertSkyAverage.SkyAverageValidPropertyId), Is.EqualTo(0f));
		}

		[Test]
		public void ComputeShaderResourceLoadsWithBothKernels()
		{
			var shader = Resources.Load<ComputeShader>(VpeInsertSkyAverage.ComputeShaderResourceName);
			Assert.That(shader, Is.Not.Null);
			Assert.That(shader.HasKernel(VpeInsertSkyAverage.CubeKernelName), Is.True);
			Assert.That(shader.HasKernel(VpeInsertSkyAverage.CubeArrayKernelName), Is.True);
		}

		[Test]
		public void SampleCubeGpuDispatchMatchesLinearHdrHemisphereAverageAtMip6()
		{
			RequireGpuComputeAndReadbackSupport();

			var shader = Resources.Load<ComputeShader>(VpeInsertSkyAverage.ComputeShaderResourceName);
			Assert.That(shader, Is.Not.Null);
			var kernel = shader.FindKernel(VpeInsertSkyAverage.CubeKernelName);
			var target = VpeInsertSkyAverage.CreateSkyAverageTexture("Test Sky Average (Linear Cube)");
			Assert.That(target, Is.Not.Null);

			Cubemap cube = null;
			try {
				cube = new Cubemap(TestCubeSize, GraphicsFormat.R16G16B16A16_SFloat, TextureCreationFlags.MipChain);
				var up = new Color(1f, 0f, 0f, 1f);
				var posX = new Color(0f, 1f, 0f, 1f);
				var negX = new Color(0f, 0f, 1f, 1f);
				var posZ = new Color(1f, 1f, 1f, 1f);
				var negZ = new Color(0.5f, 0.5f, 0.5f, 1f);
				// Bright -Y face and bright non-mip-6 decoys prove only mip 6 of (+Y, +X, -X, +Z, -Z) is sampled.
				var down = new Color(100f, 100f, 100f, 1f);
				var decoyMip = new Color(50f, 50f, 50f, 1f);

				FillCubemapFaceWithMip6Signal(cube, CubemapFace.PositiveY, up, decoyMip);
				FillCubemapFaceWithMip6Signal(cube, CubemapFace.PositiveX, posX, decoyMip);
				FillCubemapFaceWithMip6Signal(cube, CubemapFace.NegativeX, negX, decoyMip);
				FillCubemapFaceWithMip6Signal(cube, CubemapFace.PositiveZ, posZ, decoyMip);
				FillCubemapFaceWithMip6Signal(cube, CubemapFace.NegativeZ, negZ, decoyMip);
				FillCubemapFaceWithMip6Signal(cube, CubemapFace.NegativeY, down, decoyMip);
				cube.Apply(updateMipmaps: false, makeNoLongerReadable: false);

				var decodeHdr = new Vector4(2.5f, 1f, 0f, 0f);
				var gpuResult = DispatchSampleCube(shader, kernel, cube, decodeHdr, target);
				var expected = VpeInsertSkyAverage.ComputeHemisphereLuminance(
					VpeInsertSkyAverage.DecodeHdrEnvironment(new float4(up.r, up.g, up.b, up.a), decodeHdr),
					VpeInsertSkyAverage.DecodeHdrEnvironment(new float4(posX.r, posX.g, posX.b, posX.a), decodeHdr),
					VpeInsertSkyAverage.DecodeHdrEnvironment(new float4(negX.r, negX.g, negX.b, negX.a), decodeHdr),
					VpeInsertSkyAverage.DecodeHdrEnvironment(new float4(posZ.r, posZ.g, posZ.b, posZ.a), decodeHdr),
					VpeInsertSkyAverage.DecodeHdrEnvironment(new float4(negZ.r, negZ.g, negZ.b, negZ.a), decodeHdr));

				Assert.That(gpuResult, Is.EqualTo(expected).Within(1e-3f));
			} finally {
				if (cube != null) {
					Object.DestroyImmediate(cube);
				}
				DestroyRenderTexture(target);
			}
		}

		[Test]
		public void SampleCubeGpuDispatchMatchesRgbmDecodeAndBlackMinimumClamp()
		{
			RequireGpuComputeAndReadbackSupport();

			var shader = Resources.Load<ComputeShader>(VpeInsertSkyAverage.ComputeShaderResourceName);
			Assert.That(shader, Is.Not.Null);
			var kernel = shader.FindKernel(VpeInsertSkyAverage.CubeKernelName);
			var target = VpeInsertSkyAverage.CreateSkyAverageTexture("Test Sky Average (RGBM Cube)");
			Assert.That(target, Is.Not.Null);

			Cubemap cube = null;
			try {
				cube = new Cubemap(TestCubeSize, GraphicsFormat.R8G8B8A8_UNorm, TextureCreationFlags.MipChain);
				// Exact 8-bit UNorm values (128/255, 64/255, 192/255) avoid quantization drift.
				const float c128 = 128f / 255f;
				const float c64 = 64f / 255f;
				const float c192 = 192f / 255f;
				var up = new Color(c128, c128, c128, c128);
				var posX = new Color(c192, c64, c128, c192);
				var negX = new Color(c64, c192, c128, c128);
				var posZ = new Color(c192, c192, c192, c64);
				var negZ = new Color(c128, c64, c192, c192);
				var decoy = new Color(1f, 1f, 1f, 1f);

				FillCubemapFaceWithMip6Signal(cube, CubemapFace.PositiveY, up, decoy);
				FillCubemapFaceWithMip6Signal(cube, CubemapFace.PositiveX, posX, decoy);
				FillCubemapFaceWithMip6Signal(cube, CubemapFace.NegativeX, negX, decoy);
				FillCubemapFaceWithMip6Signal(cube, CubemapFace.PositiveZ, posZ, decoy);
				FillCubemapFaceWithMip6Signal(cube, CubemapFace.NegativeZ, negZ, decoy);
				FillCubemapFaceWithMip6Signal(cube, CubemapFace.NegativeY, decoy, decoy);
				cube.Apply(updateMipmaps: false, makeNoLongerReadable: false);

				var rgbmDecode = new Vector4(4f, 2f, 0f, 1f);
				var gpuRgbm = DispatchSampleCube(shader, kernel, cube, rgbmDecode, target);
				var expectedRgbm = VpeInsertSkyAverage.ComputeHemisphereLuminance(
					VpeInsertSkyAverage.DecodeHdrEnvironment(new float4(up.r, up.g, up.b, up.a), rgbmDecode),
					VpeInsertSkyAverage.DecodeHdrEnvironment(new float4(posX.r, posX.g, posX.b, posX.a), rgbmDecode),
					VpeInsertSkyAverage.DecodeHdrEnvironment(new float4(negX.r, negX.g, negX.b, negX.a), rgbmDecode),
					VpeInsertSkyAverage.DecodeHdrEnvironment(new float4(posZ.r, posZ.g, posZ.b, posZ.a), rgbmDecode),
					VpeInsertSkyAverage.DecodeHdrEnvironment(new float4(negZ.r, negZ.g, negZ.b, negZ.a), rgbmDecode));

				Assert.That(gpuRgbm, Is.EqualTo(expectedRgbm).Within(2e-3f));

				// Black mip 6 (with bright non-mip-6 decoys) must clamp cleanly to MinSkyAverage (1e-6).
				var black = new Color(0f, 0f, 0f, 0f);
				FillAllCubemapFacesWithMip6Signal(cube, black, decoy);
				cube.Apply(updateMipmaps: false, makeNoLongerReadable: false);

				var gpuBlackRgbm = DispatchSampleCube(shader, kernel, cube, rgbmDecode, target);
				Assert.That(gpuBlackRgbm, Is.EqualTo(VpeInsertSkyAverage.MinSkyAverage).Within(1e-7f));

				var gpuBlackLinear = DispatchSampleCube(shader, kernel, cube, new Vector4(1f, 1f, 0f, 0f), target);
				Assert.That(gpuBlackLinear, Is.EqualTo(VpeInsertSkyAverage.MinSkyAverage).Within(1e-7f));
			} finally {
				if (cube != null) {
					Object.DestroyImmediate(cube);
				}
				DestroyRenderTexture(target);
			}
		}

		[Test]
		public void SampleCubeArrayGpuDispatchReadsSliceZeroMip6AndClampsBlackSky()
		{
			RequireGpuComputeAndReadbackSupport();
			if (!SystemInfo.supportsCubemapArrayTextures) {
				Assert.Ignore("CubemapArray textures are not supported on this graphics device.");
			}

			var shader = Resources.Load<ComputeShader>(VpeInsertSkyAverage.ComputeShaderResourceName);
			Assert.That(shader, Is.Not.Null);
			var kernel = shader.FindKernel(VpeInsertSkyAverage.CubeArrayKernelName);
			var target = VpeInsertSkyAverage.CreateSkyAverageTexture("Test Sky Average (CubeArray)");
			Assert.That(target, Is.Not.Null);

			CubemapArray cubeArray = null;
			var previousSky = Shader.GetGlobalTexture(SkyTexturePropertyId);
			try {
				cubeArray = new CubemapArray(TestCubeSize, 2, GraphicsFormat.R16G16B16A16_SFloat, TextureCreationFlags.MipChain);
				var up = new Color(2f, 0f, 0f, 1f);
				var posX = new Color(0f, 2f, 0f, 1f);
				var negX = new Color(0f, 0f, 2f, 1f);
				var posZ = new Color(1.5f, 1.5f, 1.5f, 1f);
				var negZ = new Color(0.5f, 0.5f, 0.5f, 1f);
				// Bright -Y face, bright non-mip-6 decoys, and bright slice 1 must all be excluded.
				var down = new Color(100f, 100f, 100f, 1f);
				var decoyMip = new Color(40f, 40f, 40f, 1f);
				var slice1 = new Color(50f, 50f, 50f, 1f);

				FillCubemapArrayFaceWithMip6Signal(cubeArray, 0, CubemapFace.PositiveY, up, decoyMip);
				FillCubemapArrayFaceWithMip6Signal(cubeArray, 0, CubemapFace.PositiveX, posX, decoyMip);
				FillCubemapArrayFaceWithMip6Signal(cubeArray, 0, CubemapFace.NegativeX, negX, decoyMip);
				FillCubemapArrayFaceWithMip6Signal(cubeArray, 0, CubemapFace.PositiveZ, posZ, decoyMip);
				FillCubemapArrayFaceWithMip6Signal(cubeArray, 0, CubemapFace.NegativeZ, negZ, decoyMip);
				FillCubemapArrayFaceWithMip6Signal(cubeArray, 0, CubemapFace.NegativeY, down, decoyMip);
				FillAllCubemapArrayFacesWithMip6Signal(cubeArray, 1, slice1, slice1);
				cubeArray.Apply(updateMipmaps: false, makeNoLongerReadable: false);

				var gpuResult = DispatchSampleCubeArray(shader, kernel, cubeArray, target);
				var expected = VpeInsertSkyAverage.ComputeHemisphereLuminance(
					new float3(up.r, up.g, up.b),
					new float3(posX.r, posX.g, posX.b),
					new float3(negX.r, negX.g, negX.b),
					new float3(posZ.r, posZ.g, posZ.b),
					new float3(negZ.r, negZ.g, negZ.b));

				Assert.That(gpuResult, Is.EqualTo(expected).Within(1e-3f));

				// Black slice 0 mip 6 (with bright decoys and bright slice 1) must clamp to MinSkyAverage (1e-6).
				FillAllCubemapArrayFacesWithMip6Signal(cubeArray, 0, Color.black, decoyMip);
				cubeArray.Apply(updateMipmaps: false, makeNoLongerReadable: false);

				var gpuBlack = DispatchSampleCubeArray(shader, kernel, cubeArray, target);
				Assert.That(gpuBlack, Is.EqualTo(VpeInsertSkyAverage.MinSkyAverage).Within(1e-7f));
			} finally {
				Shader.SetGlobalTexture(SkyTexturePropertyId, previousSky);
				if (cubeArray != null) {
					Object.DestroyImmediate(cubeArray);
				}
				DestroyRenderTexture(target);
			}
		}

		private static void RequireGpuComputeAndReadbackSupport()
		{
			if (!VpeInsertSkyAverage.SupportsComputeSkyAverage()) {
				Assert.Ignore("Compute sky-average hoisting is not supported on this graphics device.");
			}
			if (!SystemInfo.IsFormatSupported(GraphicsFormat.R32_SFloat, GraphicsFormatUsage.ReadPixels)) {
				Assert.Ignore("R32_SFloat GPU texture readback is not supported on this graphics device.");
			}
		}

		private static float DispatchSampleCube(
			ComputeShader shader,
			int kernel,
			Cubemap cube,
			Vector4 decodeHdr,
			RenderTexture target)
		{
			shader.SetTexture(kernel, VpeInsertSkyAverage.SkyCubePropertyId, cube);
			shader.SetVector(VpeInsertSkyAverage.SkyDecodeHdrPropertyId, decodeHdr);
			shader.SetTexture(kernel, VpeInsertSkyAverage.SkyAverageTexOutPropertyId, target);
			shader.Dispatch(kernel, 1, 1, 1);
			return ReadBackSingleFloat(target);
		}

		private static float DispatchSampleCubeArray(
			ComputeShader shader,
			int kernel,
			CubemapArray cubeArray,
			RenderTexture target)
		{
			Shader.SetGlobalTexture(SkyTexturePropertyId, cubeArray);
			shader.SetTexture(kernel, VpeInsertSkyAverage.SkyAverageTexOutPropertyId, target);
			shader.Dispatch(kernel, 1, 1, 1);
			return ReadBackSingleFloat(target);
		}

		private static float ReadBackSingleFloat(RenderTexture target)
		{
			if (SystemInfo.supportsAsyncGPUReadback) {
				var request = AsyncGPUReadback.Request(target);
				request.WaitForCompletion();
				Assert.That(request.hasError, Is.False, "AsyncGPUReadback failed for sky-average target.");
				return request.GetData<float>()[0];
			}

			var previous = RenderTexture.active;
			var staging = new Texture2D(1, 1, GraphicsFormat.R32_SFloat, TextureCreationFlags.None);
			try {
				RenderTexture.active = target;
				staging.ReadPixels(new Rect(0, 0, 1, 1), 0, 0, false);
				staging.Apply(false, false);
				return staging.GetPixel(0, 0).r;
			} finally {
				RenderTexture.active = previous;
				Object.DestroyImmediate(staging);
			}
		}

		private static void FillAllCubemapFacesWithMip6Signal(Cubemap cube, Color mip6Color, Color otherMipColor)
		{
			FillCubemapFaceWithMip6Signal(cube, CubemapFace.PositiveX, mip6Color, otherMipColor);
			FillCubemapFaceWithMip6Signal(cube, CubemapFace.NegativeX, mip6Color, otherMipColor);
			FillCubemapFaceWithMip6Signal(cube, CubemapFace.PositiveY, mip6Color, otherMipColor);
			FillCubemapFaceWithMip6Signal(cube, CubemapFace.NegativeY, mip6Color, otherMipColor);
			FillCubemapFaceWithMip6Signal(cube, CubemapFace.PositiveZ, mip6Color, otherMipColor);
			FillCubemapFaceWithMip6Signal(cube, CubemapFace.NegativeZ, mip6Color, otherMipColor);
		}

		private static void FillCubemapFaceWithMip6Signal(Cubemap cube, CubemapFace face, Color mip6Color, Color otherMipColor)
		{
			for (var mip = 0; mip < cube.mipmapCount; mip++) {
				var dim = math.max(TestCubeSize >> mip, 1);
				var color = mip == ExpectedSampleMip ? mip6Color : otherMipColor;
				var pixels = new Color[dim * dim];
				for (var i = 0; i < pixels.Length; i++) {
					pixels[i] = color;
				}
				cube.SetPixels(pixels, face, mip);
			}
		}

		private static void FillAllCubemapArrayFacesWithMip6Signal(CubemapArray cubeArray, int slice, Color mip6Color, Color otherMipColor)
		{
			FillCubemapArrayFaceWithMip6Signal(cubeArray, slice, CubemapFace.PositiveX, mip6Color, otherMipColor);
			FillCubemapArrayFaceWithMip6Signal(cubeArray, slice, CubemapFace.NegativeX, mip6Color, otherMipColor);
			FillCubemapArrayFaceWithMip6Signal(cubeArray, slice, CubemapFace.PositiveY, mip6Color, otherMipColor);
			FillCubemapArrayFaceWithMip6Signal(cubeArray, slice, CubemapFace.NegativeY, mip6Color, otherMipColor);
			FillCubemapArrayFaceWithMip6Signal(cubeArray, slice, CubemapFace.PositiveZ, mip6Color, otherMipColor);
			FillCubemapArrayFaceWithMip6Signal(cubeArray, slice, CubemapFace.NegativeZ, mip6Color, otherMipColor);
		}

		private static void FillCubemapArrayFaceWithMip6Signal(CubemapArray cubeArray, int slice, CubemapFace face, Color mip6Color, Color otherMipColor)
		{
			for (var mip = 0; mip < cubeArray.mipmapCount; mip++) {
				var dim = math.max(TestCubeSize >> mip, 1);
				var color = mip == ExpectedSampleMip ? mip6Color : otherMipColor;
				var pixels = new Color[dim * dim];
				for (var i = 0; i < pixels.Length; i++) {
					pixels[i] = color;
				}
				cubeArray.SetPixels(pixels, face, slice, mip);
			}
		}

		private static void DestroyRenderTexture(RenderTexture rt)
		{
			if (rt == null) {
				return;
			}
			rt.Release();
			Object.DestroyImmediate(rt);
		}
	}
}
