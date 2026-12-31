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

using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace VisualPinball.Unity
{
	/// <summary>
	/// Turns a cubemap on the GPU, mip by mip: what a pipeline needs when it samples a cubemap only in world
	/// space, like URP's default reflection, and the room around the table is turned.
	/// </summary>
	///
	/// <remarks>
	/// Each mip is turned on its own, so a prefiltered chain stays prefiltered (filtering and turning commute).
	/// The result is a half-float render texture, owned by the caller.
	/// </remarks>
	public static class VpeCubemapRotation
	{
		private const string ShaderName = "CubemapRotation";

		// Unity renders into a render texture the same way up on every graphics API, the uv's v from the first
		// row in memory; a face's first row is its top. Tests render a cube unturned and compare it on the GPU.
		private const bool FlipV = false;

		private static Material _material;

		private static readonly int SourceId = Shader.PropertyToID("_Source");
		private static readonly int InverseId = Shader.PropertyToID("_Inverse");
		private static readonly int FaceId = Shader.PropertyToID("_Face");
		private static readonly int LodId = Shader.PropertyToID("_Lod");
		private static readonly int FlipVId = Shader.PropertyToID("_FlipV");
		private static readonly int TapsId = Shader.PropertyToID("_Taps");

		// samples per texel and direction at most, where the source has no mip small enough
		private const int MaxTaps = 64;

		/// <summary>Whether the GPU can do it here.</summary>
		public static bool IsSupported => Material != null && SystemInfo.IsFormatSupported(GraphicsFormat.R16G16B16A16_SFloat, GraphicsFormatUsage.Render);

		/// <summary>
		/// Returns <paramref name="source"/> turned by <paramref name="rotation"/>: what the source shows in a
		/// direction d, the result shows in rotation × d. Main thread.
		/// </summary>
		public static RenderTexture Rotate(Texture source, Quaternion rotation, string name = null) => Rotate(source, rotation, 0, name);

		/// <summary>
		/// Like <see cref="Rotate(Texture, Quaternion, string)"/>, at most <paramref name="maxSize"/> texels a
		/// face (0 for the source's size): the result starts at the source's first mip that small, so it costs
		/// the memory and the work of that size only. A source whose mips end before that is averaged down.
		/// </summary>
		public static RenderTexture Rotate(Texture source, Quaternion rotation, int maxSize, string name = null)
		{
			if (source == null || source.dimension != TextureDimension.Cube) {
				throw new ArgumentException("The source must be a cubemap.", nameof(source));
			}
			if (!IsSupported) {
				throw new NotSupportedException("Cubemaps can't be turned on this GPU.");
			}
			var sourceMips = Mathf.Max(1, source.mipmapCount);
			var size = source.width;
			var skipped = 0;
			while (maxSize > 0 && size > maxSize && skipped < sourceMips - 1) {
				size = Mathf.Max(1, size >> 1);
				skipped++;
			}
			var taps = 1;
			if (maxSize > 0 && size > maxSize) {
				// the last mip is still too large: each texel is the mean of the ones it covers
				taps = Mathf.Min(MaxTaps, Mathf.CeilToInt((float)size / maxSize));
				size = maxSize;
			}
			var mips = sourceMips - skipped;
			var target = new RenderTexture(new RenderTextureDescriptor(size, size, GraphicsFormat.R16G16B16A16_SFloat, GraphicsFormat.None, mips) {
				dimension = TextureDimension.Cube,
				useMipMap = mips > 1,
				autoGenerateMips = false,
				sRGB = false,
			}) {
				name = name ?? source.name + " (turned)",
				hideFlags = HideFlags.DontSave,
				wrapMode = TextureWrapMode.Clamp,
				filterMode = mips > 1 ? FilterMode.Trilinear : FilterMode.Bilinear,
			};
			try {
				if (!target.Create()) {
					throw new InvalidOperationException("The turned cubemap can't be allocated.");
				}
				Render(source, target, Matrix4x4.Rotate(Quaternion.Inverse(rotation)), mips, skipped, taps, FlipV);
			} catch {
				Destroy(target);
				throw;
			}
			return target;
		}

		private static Material Material
		{
			get {
				if (_material == null) {
					var shader = Resources.Load<Shader>(ShaderName);
					if (shader != null && shader.isSupported) {
						_material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
					}
				}
				return _material;
			}
		}

		private static void Render(Texture source, RenderTexture target, Matrix4x4 inverse, int mips, int firstSourceMip, int taps, bool flipV)
		{
			var material = Material;
			var active = RenderTexture.active;
			var srgb = GL.sRGBWrite;
			try {
				GL.sRGBWrite = false;
				material.SetTexture(SourceId, source);
				material.SetMatrix(InverseId, inverse);
				material.SetFloat(FlipVId, flipV ? 1f : 0f);
				material.SetInteger(TapsId, taps);
				for (var mip = 0; mip < mips; mip++) {
					material.SetFloat(LodId, mip + firstSourceMip);
					for (var face = 0; face < 6; face++) {
						Graphics.SetRenderTarget(target, mip, (CubemapFace)face);
						material.SetFloat(FaceId, face);
						GL.PushMatrix();
						try {
							GL.LoadOrtho();
							if (!material.SetPass(0)) {
								throw new InvalidOperationException("The cubemap can't be turned.");
							}
							GL.Begin(GL.QUADS);
							GL.TexCoord2(0, 0); GL.Vertex3(0, 0, 0);
							GL.TexCoord2(1, 0); GL.Vertex3(1, 0, 0);
							GL.TexCoord2(1, 1); GL.Vertex3(1, 1, 0);
							GL.TexCoord2(0, 1); GL.Vertex3(0, 1, 0);
							GL.End();
						} finally {
							GL.PopMatrix();
						}
					}
				}
			} finally {
				material.SetTexture(SourceId, null);
				GL.sRGBWrite = srgb;
				RenderTexture.active = active;
			}
		}

		private static void Destroy(UnityEngine.Object obj)
		{
			if (obj == null) {
				return;
			}
			if (Application.isPlaying) {
				UnityEngine.Object.Destroy(obj);
			} else {
				UnityEngine.Object.DestroyImmediate(obj);
			}
		}
	}
}
