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

using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace VisualPinball.Unity
{
	/// <summary>
	/// Shared shader IDs, GPU capability gates, 1x1 target factory, and reference math helpers for hoisting
	/// the 5-tap mip-6 sky hemisphere luminance average from <c>InsertOptics.hlsl</c> (<c>InsertSkyAverage()</c>)
	/// into a 1x1 <c>R32_SFloat</c> GPU texture (<c>_VpeSkyAverageTex</c>) gated by <c>_VpeSkyAverageValid</c>.
	/// </summary>
	/// <remarks>
	/// Per-camera GPU updates run inside each active SRP's RenderGraph (<c>UrpInsertRendering</c> under URP and
	/// <c>HdrpInsertSkyAverage</c> under HDRP) via a single-thread compute dispatch after all camera callbacks
	/// and environment updates and before any insert draws. Without an SRP updater (or on unsupported GPUs,
	/// Shader Graph Preview, or ray-tracing stages), <c>_VpeSkyAverageValid</c> stays <c>0</c> and
	/// <c>InsertOptics.hlsl</c> falls back transparently to its 5-tap sky cubemap average with identical
	/// brightness.
	/// </remarks>
	public static class VpeInsertSkyAverage
	{
		public const string ComputeShaderResourceName = "VpeInsertSkyAverage";
		public const string CubeKernelName = "SampleCube";
		public const string CubeArrayKernelName = "SampleCubeArray";
		public const float MinSkyAverage = 1e-6f;

		public static readonly int SkyAveragePropertyId = Shader.PropertyToID("_VpeSkyAverage");
		public static readonly int SkyAverageValidPropertyId = Shader.PropertyToID("_VpeSkyAverageValid");
		public static readonly int SkyAverageTexPropertyId = Shader.PropertyToID("_VpeSkyAverageTex");
		public static readonly int SkyAverageTexOutPropertyId = Shader.PropertyToID("_VpeSkyAverageTexOut");
		public static readonly int SkyCubePropertyId = Shader.PropertyToID("_VpeSkyCube");
		public static readonly int SkyDecodeHdrPropertyId = Shader.PropertyToID("_VpeSkyDecodeHdr");

		private static readonly float3 LuminanceWeights = new(0.2126f, 0.7152f, 0.0722f);

		/// <summary>
		/// Returns true if <paramref name="deviceType"/> supports Unity's inline sampler states
		/// (<c>sampler_TrilinearClamp</c>) used by <c>VpeInsertSkyAverage.compute</c>.
		/// </summary>
		public static bool IsInlineSamplerSupported(GraphicsDeviceType deviceType)
		{
			return deviceType switch {
				GraphicsDeviceType.Direct3D11 => true,
				GraphicsDeviceType.Direct3D12 => true,
				GraphicsDeviceType.Vulkan => true,
				GraphicsDeviceType.Metal => true,
				GraphicsDeviceType.PlayStation4 => true,
				GraphicsDeviceType.PlayStation5 => true,
				GraphicsDeviceType.PlayStation5NGGC => true,
				GraphicsDeviceType.XboxOne => true,
				GraphicsDeviceType.XboxOneD3D12 => true,
				GraphicsDeviceType.GameCoreXboxOne => true,
				GraphicsDeviceType.GameCoreXboxSeries => true,
				GraphicsDeviceType.Switch => true,
				_ => false,
			};
		}

		/// <summary>
		/// Returns true when the current GPU supports compute dispatch, inline sampler states, and UAV writes
		/// to a 1x1 <see cref="GraphicsFormat.R32_SFloat"/> render target.
		/// </summary>
		public static bool SupportsComputeSkyAverage()
		{
			return SystemInfo.supportsComputeShaders
				&& IsInlineSamplerSupported(SystemInfo.graphicsDeviceType)
				&& SystemInfo.IsFormatSupported(GraphicsFormat.R32_SFloat, GraphicsFormatUsage.LoadStore);
		}

		/// <summary>
		/// Creates a 1x1 <see cref="GraphicsFormat.R32_SFloat"/> random-write <see cref="RenderTexture"/>
		/// for holding the hoisted sky average on the GPU, returning <c>null</c> if GPU allocation fails.
		/// </summary>
		public static RenderTexture CreateSkyAverageTexture(string name)
		{
			var rt = new RenderTexture(1, 1, GraphicsFormat.R32_SFloat, GraphicsFormat.None) {
				name = name,
				enableRandomWrite = true,
				filterMode = FilterMode.Point,
				wrapMode = TextureWrapMode.Clamp,
				hideFlags = HideFlags.HideAndDontSave,
			};
			if (!rt.Create()) {
				rt.Release();
				if (Application.isPlaying) {
					Object.Destroy(rt);
				} else {
					Object.DestroyImmediate(rt);
				}
				return null;
			}
			return rt;
		}

		/// <summary>
		/// Sanitizes a scalar sky average: returns <c>0</c> (shader fallback) for invalid/non-positive values,
		/// otherwise clamps to at least <see cref="MinSkyAverage"/> matching <c>InsertSkyAverage()</c>.
		/// </summary>
		public static float SanitizeSkyAverage(float value)
		{
			if (float.IsNaN(value) || float.IsInfinity(value) || value <= 0f) {
				return 0f;
			}
			return math.max(value, MinSkyAverage);
		}

		/// <summary>
		/// CPU reference implementation matching <c>DecodeHDREnvironment()</c> in SRP Core
		/// (<c>EntityLighting.hlsl</c>) and <c>DecodeHdrEnv()</c> in <c>VpeInsertSkyAverage.compute</c>.
		/// </summary>
		public static float3 DecodeHdrEnvironment(float4 encoded, float4 decodeInstructions)
		{
			var alpha = math.max(decodeInstructions.w * (encoded.w - 1f) + 1f, 0f);
			var gain = decodeInstructions.x * (alpha > 0f ? math.pow(alpha, decodeInstructions.y) : (decodeInstructions.y == 0f ? 1f : 0f));
			return gain * encoded.xyz;
		}

		/// <summary>
		/// CPU reference implementation matching <c>InsertSkyAverage()</c> in <c>InsertOptics.hlsl</c>:
		/// average Rec.709 luminance of the five hemisphere samples <c>(+Y, +X, -X, +Z, -Z)</c>, clamped to
		/// <see cref="MinSkyAverage"/>.
		/// </summary>
		public static float ComputeHemisphereLuminance(
			float3 up,
			float3 posX,
			float3 negX,
			float3 posZ,
			float3 negZ)
		{
			var sum = math.dot(up, LuminanceWeights)
				+ math.dot(posX, LuminanceWeights)
				+ math.dot(negX, LuminanceWeights)
				+ math.dot(posZ, LuminanceWeights)
				+ math.dot(negZ, LuminanceWeights);
			return math.max(sum * 0.2f, MinSkyAverage);
		}

		/// <summary>Resets the hoisted sky-average shader globals to <c>0</c> (5-tap fallback).</summary>
		public static void ResetGlobals()
		{
			Shader.SetGlobalFloat(SkyAverageValidPropertyId, 0f);
			Shader.SetGlobalFloat(SkyAveragePropertyId, 0f);
		}
	}
}
