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

using UnityEngine;

namespace VisualPinball.Unity
{
	public enum RoomSkyMode
	{
		/// <summary>Three colours, top, horizon and bottom: open or abstract rooms.</summary>
		Gradient,
		/// <summary>One colour all around.</summary>
		Color,
		/// <summary>The room seen from the primary spot, from the baked reflection probe there: enclosed rooms.</summary>
		SpotCapture,
	}

	/// <summary>How many texels a face of the exported backdrop has at most.</summary>
	public enum RoomBackdropSize
	{
		_512 = 512,
		_1024 = 1024,
		_2048 = 2048,
	}

	/// <summary>
	/// How a room's export writes its environment (<c>room/meta/environment.json</c>): the sky, the backdrop and the fog. Authoring
	/// only: it isn't packed, the environment it describes is. Reflection probes come from the room's baked
	/// <see cref="ReflectionProbe"/>s.
	/// </summary>
	[DisallowMultipleComponent]
	[AddComponentMenu("Pinball/Room/Room Environment")]
	public class RoomEnvironmentComponent : MonoBehaviour
	{
		public RoomSkyMode Sky = RoomSkyMode.Gradient;

		[ColorUsage(false, true)] public Color Top = new(0.55f, 0.6f, 0.7f);
		[ColorUsage(false, true)] public Color Horizon = new(0.5f, 0.48f, 0.45f);
		[ColorUsage(false, true)] public Color Bottom = new(0.12f, 0.11f, 0.1f);
		[Range(0.1f, 8f)] public float Sharpness = 1f;
		[ColorUsage(false, true)] public Color SkyColor = new(0.4f, 0.4f, 0.4f);

		[Tooltip("The sky's brightness in stops: a colour (or texel) of 1 shines with 2^EV nits. Rooms are authored against the table's reference exposure (EV100 7.155).")]
		[Range(-10f, 20f)] public float IntensityEv = 7f;

		[Tooltip("Turns the sky about the vertical axis, in degrees, clockwise seen from above.")]
		public float Rotation;

		[Header("Backdrop")]
		[Tooltip("What is seen through the windows, an HDRI for example. The sky above then only lights the room and the table. None shows the sky.")]
		public Cubemap Backdrop;
		[Tooltip("The backdrop's brightness in stops, as the exposure of an HDRI Sky volume: a texel of 1 shines with 2^EV nits.")]
		[Range(-10f, 20f)] public float BackdropIntensityEv = 7f;
		[Tooltip("Turns the backdrop about the vertical axis, in degrees, clockwise seen from above. An HDRI Sky volume turns the other way: its 58 is -58 here.")]
		public float BackdropRotation;
		[Tooltip("Texels per face in the exported room, at most the cubemap's own. 2048 takes 32 MB, 1024 takes 8 MB, 512 takes 2 MB.")]
		public RoomBackdropSize BackdropSize = RoomBackdropSize._2048;

		[Header("Fog")]
		public bool Fog;
		public Color FogColor = new(0.5f, 0.5f, 0.55f);
		[Min(0f)] public float FogStart = 5f;
		[Min(0f)] public float FogEnd = 40f;
		[Tooltip("Exponential squared density per meter; 0 for linear fog between start and end.")]
		[Min(0f)] public float FogDensity;
	}
}
