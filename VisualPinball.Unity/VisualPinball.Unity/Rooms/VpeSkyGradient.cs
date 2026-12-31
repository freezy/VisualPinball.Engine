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

namespace VisualPinball.Unity
{
	/// <summary>
	/// A sky that only changes with the height of the direction: a colour straight up, one at the horizon and
	/// one straight down, in linear radiance. Made into a small cubemap, so it takes the same path through the
	/// pipelines as a room's captured sky.
	/// </summary>
	public readonly struct VpeSkyGradient
	{
		public readonly Color Top;
		public readonly Color Horizon;
		public readonly Color Bottom;
		/// <summary>How quickly the horizon colour gives way above and below it: 1 linear, larger for a thinner band.</summary>
		public readonly float Sharpness;

		public VpeSkyGradient(Color top, Color horizon, Color bottom, float sharpness = 1f)
		{
			Top = top;
			Horizon = horizon;
			Bottom = bottom;
			Sharpness = math.max(0.01f, sharpness);
		}

		/// <summary>The colour in a direction with the given height (the y of the unit direction, -1 to 1).</summary>
		public Color Evaluate(float y)
		{
			y = math.clamp(y, -1f, 1f);
			var t = math.pow(math.abs(y), 1f / Sharpness);
			return Color.Lerp(Horizon, y >= 0f ? Top : Bottom, t);
		}

		/// <summary>
		/// The direction a texel of a cubemap face looks in, unit length. <paramref name="s"/> runs from -1 at the
		/// face's left edge to 1 at its right, <paramref name="t"/> from -1 at its top row to 1 at its bottom,
		/// as the cube map convention of D3D and OpenGL has it, which Unity's faces follow.
		/// </summary>
		public static Vector3 FaceDirection(CubemapFace face, float s, float t)
		{
			Vector3 dir = face switch {
				CubemapFace.PositiveX => new Vector3(1f, -t, -s),
				CubemapFace.NegativeX => new Vector3(-1f, -t, s),
				CubemapFace.PositiveY => new Vector3(s, 1f, t),
				CubemapFace.NegativeY => new Vector3(s, -1f, -t),
				CubemapFace.PositiveZ => new Vector3(s, -t, 1f),
				_ => new Vector3(-s, -t, -1f),
			};
			return dir.normalized;
		}

		/// <summary>
		/// The texels of one face, row by row from the top, as <see cref="Cubemap.SetPixels(Color[], CubemapFace)"/>
		/// takes them.
		/// </summary>
		public Color[] FacePixels(CubemapFace face, int size)
		{
			var pixels = new Color[size * size];
			for (var row = 0; row < size; row++) {
				var t = (row + 0.5f) / size * 2f - 1f;
				for (var col = 0; col < size; col++) {
					var s = (col + 0.5f) / size * 2f - 1f;
					var color = Evaluate(FaceDirection(face, s, t).y);
					color.a = 1f;
					pixels[row * size + col] = color;
				}
			}
			return pixels;
		}

		/// <summary>
		/// A cubemap of the sky with mips, in half floats, no longer readable. Whoever asks owns it.
		/// </summary>
		public Cubemap CreateCubemap(int size = 32, string name = "Sky Gradient")
		{
			var cube = new Cubemap(size, TextureFormat.RGBAHalf, true) {
				name = name,
				wrapMode = TextureWrapMode.Clamp,
				filterMode = FilterMode.Trilinear,
			};
			try {
				for (var face = 0; face < 6; face++) {
					cube.SetPixels(FacePixels((CubemapFace)face, size), (CubemapFace)face);
				}
				cube.Apply(true, true);
			} catch {
				if (Application.isPlaying) {
					Object.Destroy(cube);
				} else {
					Object.DestroyImmediate(cube);
				}
				throw;
			}
			return cube;
		}
	}
}
