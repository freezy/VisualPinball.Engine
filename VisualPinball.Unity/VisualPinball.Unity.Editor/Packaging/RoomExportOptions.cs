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
		/// <summary>The sky, probes, fog and lightmaps; null for a room that sets none.</summary>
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
	}
}
