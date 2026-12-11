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
using UnityEngine.Rendering;

namespace VisualPinball.Unity.Test
{
	public class InsertSkyAverageTests
	{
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
	}
}
