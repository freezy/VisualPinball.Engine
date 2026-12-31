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

using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace VisualPinball.Unity
{
	/// <summary>
	/// The ambient light a cubemap gives, as Unity computes it from the skybox, for a cubemap that isn't the
	/// skybox: what a pipeline needs when a room shows something else than what lights it. The cubemap's texels are
	/// read back once; turning the light only adds them up again, and scaling it costs nothing.
	/// </summary>
	public sealed class VpeCubemapAmbient
	{
		// the light on a surface is smooth: more texels than this don't change it
		private const int MaxSize = 32;

		private Texture _source;
		private int _size;
		private half4[] _texels;
		// the light as it was last turned, at a scale of 1
		private SphericalHarmonicsL2 _turned;
		private float _yaw;
		private bool _hasTurned;

		/// <summary>
		/// The ambient probe of <paramref name="cubemap"/>, turned by <paramref name="yaw"/> degrees like a transform
		/// and multiplied by <paramref name="scale"/>. False where the GPU can't give the texels back. Main thread.
		/// </summary>
		public bool TryCompute(Texture cubemap, float yaw, float scale, out SphericalHarmonicsL2 probe)
		{
			probe = default;
			if ((_texels == null || _source != cubemap) && !Read(cubemap)) {
				return false;
			}
			if (!_hasTurned || _yaw != yaw) {
				_turned = Project(_texels, _size, yaw, 1f);
				_yaw = yaw;
				_hasTurned = true;
			}
			probe = _turned * scale;
			return true;
		}

		public void Release()
		{
			_source = null;
			_texels = null;
			_hasTurned = false;
		}

		private bool Read(Texture cubemap)
		{
			Release();
			if (!VpeCubemapRotation.IsSupported || !SystemInfo.supportsAsyncGPUReadback) {
				return false;
			}
			var small = VpeCubemapRotation.Rotate(cubemap, Quaternion.identity, MaxSize, "VPE Room Ambient");
			try {
				var size = small.width;
				var texels = new half4[6 * size * size];
				var request = AsyncGPUReadback.Request(small, 0, 0, size, 0, size, 0, 6, TextureFormat.RGBAHalf);
				request.WaitForCompletion();
				if (request.hasError) {
					return false;
				}
				for (var face = 0; face < 6; face++) {
					NativeArray<half4>.Copy(request.GetData<half4>(face), 0, texels, face * size * size, size * size);
				}
				_source = cubemap;
				_size = size;
				_texels = texels;
				return true;
			} finally {
				small.Release();
				if (Application.isPlaying) {
					Object.Destroy(small);
				} else {
					Object.DestroyImmediate(small);
				}
			}
		}

		/// <summary>
		/// Projects the faces' texels, row by row from the top, onto the nine coefficients Unity's shaders take:
		/// convolved with the cosine lobe and divided by π, so that a sky of 1 all around lights with 1.
		/// </summary>
		internal static SphericalHarmonicsL2 Project(half4[] texels, int size, float yaw, float scale)
		{
			var c = new float3[9];
			var weights = 0f;
			math.sincos(math.radians(yaw), out var sin, out var cos);
			var i = 0;
			for (var face = 0; face < 6; face++) {
				for (var row = 0; row < size; row++) {
					var t = (row + 0.5f) / size * 2f - 1f;
					for (var col = 0; col < size; col++) {
						var s = (col + 0.5f) / size * 2f - 1f;
						float3 d = VpeSkyGradient.FaceDirection((CubemapFace)face, s, t);
						d = new float3(cos * d.x + sin * d.z, d.y, cos * d.z - sin * d.x);
						// the solid angle the texel covers, up to a factor
						var weight = math.pow(1f + s * s + t * t, -1.5f);
						weights += weight;
						var color = new float3(texels[i++].xyz) * weight;
						c[0] += color;
						c[1] += color * d.y;
						c[2] += color * d.z;
						c[3] += color * d.x;
						c[4] += color * (d.x * d.y);
						c[5] += color * (d.y * d.z);
						c[6] += color * (3f * d.z * d.z - 1f);
						c[7] += color * (d.x * d.z);
						c[8] += color * (d.x * d.x - d.y * d.y);
					}
				}
			}
			// the bands' normalization squared, times the lobe's share of each band (1, 2/3, 1/4), over the full
			// sphere of 4π
			var probe = new SphericalHarmonicsL2();
			for (var k = 0; k < 9; k++) {
				var factor = k switch {
					0 => 1f,
					< 4 => 2f,
					6 => 5f / 16f,
					8 => 15f / 16f,
					_ => 15f / 4f,
				} * scale / weights;
				for (var channel = 0; channel < 3; channel++) {
					probe[channel, k] = c[k][channel] * factor;
				}
			}
			return probe;
		}
	}
}
