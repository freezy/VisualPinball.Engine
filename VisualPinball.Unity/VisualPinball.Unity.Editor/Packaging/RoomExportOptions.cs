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
using System.Collections.Generic;
using UnityEngine;

namespace VisualPinball.Unity.Editor
{
	/// <summary>
	/// What a room's export writes besides its scene: its environment and the generated lighting the
	/// environment points to, by path below <c>room/</c> (<c>lighting/sky.dds</c>).
	/// </summary>
	public sealed class RoomExportOptions
	{
		/// <summary>The sky, probes, fog and lightmaps; null for the room's <see cref="AuthoredEnvironment"/>.</summary>
		public VpeRoomEnvironmentPayload Environment;

		/// <summary>The DDS files the environment names.</summary>
		public readonly Dictionary<string, VpeDdsImage> Lighting = new(StringComparer.Ordinal);

		/// <summary>
		/// The object of each of the environment's reflection probes, in their order. Node ids are made anew
		/// with every export, so the writer fills in the probes' <c>NodeId</c> from these.
		/// </summary>
		public readonly List<Transform> ProbeNodes = new();

		/// <summary>The object of each of the environment's lightmapped renderers, in their order, like <see cref="ProbeNodes"/>.</summary>
		public readonly List<Transform> LightmapRendererNodes = new();

		/// <summary>
		/// The sky's colours and the fog of a room's <see cref="RoomEnvironmentComponent"/>; empty without one. What needs
		/// lighting files is the caller's to generate, so a captured sky or a backdrop can't be written this way.
		/// </summary>
		/// <exception cref="InvalidOperationException">The component's sky or backdrop needs lighting files.</exception>
		public static VpeRoomEnvironmentPayload AuthoredEnvironment(GameObject room)
		{
			var payload = new VpeRoomEnvironmentPayload();
			if (!room.TryGetComponent<RoomEnvironmentComponent>(out var environment)) {
				return payload;
			}
			if (environment.Sky == RoomSkyMode.SpotCapture || environment.Backdrop) {
				throw new InvalidOperationException("The room's captured sky or backdrop needs lighting files, which come with the export's options.");
			}
			payload.Sky = AuthoredSky(environment);
			payload.Fog = AuthoredFog(environment);
			return payload;
		}

		/// <summary>The component's colour or gradient, the latter also for a captured sky, whose image isn't made here.</summary>
		public static VpeRoomEnvironmentPayload.SkyData AuthoredSky(RoomEnvironmentComponent environment)
		{
			var sky = new VpeRoomEnvironmentPayload.SkyData { IntensityEv = environment.IntensityEv, Rotation = environment.Rotation };
			if (environment.Sky == RoomSkyMode.Color) {
				sky.Kind = VpeRoomEnvironmentPayload.SkyKinds.Color;
				sky.Color = ToPackable(environment.SkyColor);
			} else {
				sky.Kind = VpeRoomEnvironmentPayload.SkyKinds.Gradient;
				sky.Top = ToPackable(environment.Top);
				sky.Horizon = ToPackable(environment.Horizon);
				sky.Bottom = ToPackable(environment.Bottom);
				sky.Sharpness = environment.Sharpness;
			}
			return sky;
		}

		/// <summary>The component's fog, or null when it's off.</summary>
		public static VpeRoomEnvironmentPayload.FogData AuthoredFog(RoomEnvironmentComponent environment)
			=> !environment.Fog ? null : new VpeRoomEnvironmentPayload.FogData {
				Enabled = true,
				Color = ToPackable(environment.FogColor),
				Start = environment.FogStart,
				End = environment.FogEnd,
				Density = environment.FogDensity,
			};

		private static PackableColor ToPackable(Color color) => new(color.r, color.g, color.b, color.a);
	}
}
