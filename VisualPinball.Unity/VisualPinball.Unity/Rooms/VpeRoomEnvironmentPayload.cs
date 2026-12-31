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
using System.IO;
using Newtonsoft.Json;

namespace VisualPinball.Unity
{
	/// <summary>
	/// <c>room/meta/environment.json</c> (schema <c>environment</c>): what a room sets up around it besides its
	/// objects, pipeline-neutral. There is no exposure (the table's reference exposure is everyone's) and no
	/// ambient light of its own: it comes from the sky.
	/// </summary>
	public sealed class VpeRoomEnvironmentPayload
	{
		public const int CurrentVersion = 1;
		public const int MaxReflectionProbes = 16;
		public const int MaxLightmaps = 16;
		public const int MaxLightmapRenderers = 65536;

		public int Version = CurrentVersion;
		public SkyData Sky;
		public BackdropData Backdrop;
		public List<ProbeData> ReflectionProbes = new();
		public FogData Fog;
		public LightmapsData Lightmaps;

		public static class SkyKinds
		{
			/// <summary>A cubemap: for enclosed rooms the exporter's capture from the primary spot.</summary>
			public const string Cubemap = "cubemap";
			public const string Color = "color";
			public const string Gradient = "gradient";
		}

		public sealed class SkyData
		{
			public string Kind = SkyKinds.Cubemap;
			/// <summary>A BC6H cubemap DDS, relative to <c>room/</c>.</summary>
			public string Cubemap;
			public PackableColor Color;
			public PackableColor Top;
			public PackableColor Horizon;
			public PackableColor Bottom;
			public float Sharpness = 1f;
			/// <summary>The sky's brightness in stops: a texel (or colour) of 1 shines with 2^IntensityEv.</summary>
			public float IntensityEv;
			/// <summary>Degrees, like a transform's yaw: clockwise seen from above.</summary>
			public float Rotation;
		}

		/// <summary>What is seen behind the room instead of the sky, which then only lights it.</summary>
		public sealed class BackdropData
		{
			/// <summary>A BC6H cubemap DDS, relative to <c>room/</c>.</summary>
			public string Cubemap;
			/// <summary>As the sky's: a texel of 1 shines with 2^IntensityEv.</summary>
			public float IntensityEv;
			/// <summary>As the sky's, and apart from it.</summary>
			public float Rotation;
		}

		public sealed class ProbeData
		{
			/// <summary>The node it was captured at.</summary>
			public string NodeId;
			/// <summary>A BC6H cubemap DDS with its prefiltered mips, relative to <c>room/</c>.</summary>
			public string Cubemap;
			public PackableFloat3 Size;
			public PackableFloat3 Offset;
			public bool BoxProjection;
			public float BlendDistance;
			public int Importance;
			public float Intensity = 1f;
		}

		public sealed class FogData
		{
			public bool Enabled;
			public PackableColor Color;
			public float Start;
			public float End;
			/// <summary>Exponential squared density per meter; 0 for linear fog.</summary>
			public float Density;
		}

		public static class LightmapModes
		{
			public const string NonDirectional = "nonDirectional";
			public const string Directional = "directional";
		}

		public sealed class LightmapsData
		{
			public string Mode = LightmapModes.NonDirectional;
			public List<LightmapData> Maps = new();
			public List<RendererData> Renderers = new();
		}

		public sealed class LightmapData
		{
			/// <summary>A BC6H 2D DDS with its mips, relative to <c>room/</c>.</summary>
			public string Color;
			/// <summary>A BC7 2D DDS (linear) in directional mode, or null.</summary>
			public string Direction;
		}

		public sealed class RendererData
		{
			public string NodeId;
			/// <summary>Which of the node's renderers, in the order the node has them.</summary>
			public int Slot;
			public int Index;
			/// <summary>xy scale, zw offset into the lightmap.</summary>
			public float[] ScaleOffset;
		}

		/// <summary>Parses and checks the payload. Throws <see cref="InvalidPackageException"/> for anything wrong.</summary>
		public static VpeRoomEnvironmentPayload Read(byte[] json)
		{
			VpeRoomEnvironmentPayload payload;
			try {
				payload = VpeIntegrity.ParseVersioned<VpeRoomEnvironmentPayload>(json, "version", VpeRoomSchemas.Environment, CurrentVersion, ignoreUnknownFields: true);
			} catch (Exception e) when (e is InvalidDataException or JsonException or ArgumentException or FormatException or OverflowException) {
				throw new InvalidPackageException("The room's environment can't be read: " + e.Message, e);
			}
			var error = payload.Validate();
			if (error != null) {
				throw new InvalidPackageException("The room's environment is invalid: " + error);
			}
			return payload;
		}

		/// <summary>What is wrong with the payload, or null.</summary>
		public string Validate()
		{
			if (Sky != null) {
				switch (Sky.Kind) {
					case SkyKinds.Cubemap:
						if (!VpeRoomPaths.IsEntry(Sky.Cubemap)) return $"the sky's cubemap '{Sky.Cubemap}' isn't a path inside the room";
						break;
					case SkyKinds.Color:
						if (!Finite(Sky.Color)) return "the sky's colour has values that are no numbers";
						break;
					case SkyKinds.Gradient:
						if (!Finite(Sky.Top) || !Finite(Sky.Horizon) || !Finite(Sky.Bottom) || !Finite(Sky.Sharpness)) return "the sky's gradient has values that are no numbers";
						break;
					default:
						return $"unknown sky kind '{Sky.Kind}'";
				}
				if (!Finite(Sky.IntensityEv) || Sky.IntensityEv < -20f || Sky.IntensityEv > 20f) return "the sky's intensity is out of range";
				if (!Finite(Sky.Rotation)) return "the sky's rotation is no number";
			}
			if (Backdrop != null) {
				if (Sky == null) return "there is a backdrop, but no sky to light the room";
				if (!VpeRoomPaths.IsEntry(Backdrop.Cubemap)) return $"the backdrop's cubemap '{Backdrop.Cubemap}' isn't a path inside the room";
				if (!Finite(Backdrop.IntensityEv) || Backdrop.IntensityEv < -20f || Backdrop.IntensityEv > 20f) return "the backdrop's intensity is out of range";
				if (!Finite(Backdrop.Rotation)) return "the backdrop's rotation is no number";
			}
			ReflectionProbes ??= new List<ProbeData>();
			if (ReflectionProbes.Count > MaxReflectionProbes) return $"{ReflectionProbes.Count} reflection probes, at most {MaxReflectionProbes} are allowed";
			foreach (var probe in ReflectionProbes) {
				if (probe == null || string.IsNullOrEmpty(probe.NodeId)) return "a reflection probe has no node";
				if (!VpeRoomPaths.IsEntry(probe.Cubemap)) return $"the reflection probe cubemap '{probe.Cubemap}' isn't a path inside the room";
				if (!Finite(probe.Size.X) || !Finite(probe.Size.Y) || !Finite(probe.Size.Z) || probe.Size.X <= 0f || probe.Size.Y <= 0f || probe.Size.Z <= 0f) return "a reflection probe has no size";
				if (!Finite(probe.Offset.X) || !Finite(probe.Offset.Y) || !Finite(probe.Offset.Z) || !Finite(probe.BlendDistance) || !Finite(probe.Intensity)) return "a reflection probe has values that are no numbers";
			}
			if (Fog != null && (!Finite(Fog.Color) || !Finite(Fog.Start) || !Finite(Fog.End) || !Finite(Fog.Density) || Fog.Density < 0f)) return "the fog has values out of range";
			if (Lightmaps != null) {
				if (Lightmaps.Mode != LightmapModes.NonDirectional && Lightmaps.Mode != LightmapModes.Directional) return $"unknown lightmap mode '{Lightmaps.Mode}'";
				Lightmaps.Maps ??= new List<LightmapData>();
				Lightmaps.Renderers ??= new List<RendererData>();
				if (Lightmaps.Maps.Count > MaxLightmaps) return $"{Lightmaps.Maps.Count} lightmaps, at most {MaxLightmaps} are allowed";
				if (Lightmaps.Renderers.Count > MaxLightmapRenderers) return "too many lightmapped renderers";
				foreach (var map in Lightmaps.Maps) {
					if (map == null || !VpeRoomPaths.IsEntry(map.Color)) return "a lightmap has no colour map inside the room";
					if (map.Direction != null && !VpeRoomPaths.IsEntry(map.Direction)) return $"the directional map '{map.Direction}' isn't a path inside the room";
					if (map.Direction != null && Lightmaps.Mode != LightmapModes.Directional) return $"the directional map '{map.Direction}' is there, but the lightmaps aren't directional";
				}
				foreach (var renderer in Lightmaps.Renderers) {
					if (renderer == null || string.IsNullOrEmpty(renderer.NodeId)) return "a lightmapped renderer has no node";
					if (renderer.Slot < 0 || renderer.Index < 0 || renderer.Index >= Lightmaps.Maps.Count) return $"the renderer on '{renderer.NodeId}' points to no lightmap";
					if (renderer.ScaleOffset == null || renderer.ScaleOffset.Length != 4) return $"the renderer on '{renderer.NodeId}' has no scale and offset";
					foreach (var value in renderer.ScaleOffset) {
						if (!Finite(value)) return $"the renderer on '{renderer.NodeId}' has a scale or offset that is no number";
					}
				}
			}
			return null;
		}

		/// <summary>
		/// The generated lighting files the payload names, each with the shape and encoding it must have: BC6H for
		/// the sky, the backdrop, the probes and the colour lightmaps, linear BC7 for directional maps (their alpha matters).
		/// The writer checks what it writes against this, the reader what it reads.
		/// </summary>
		public IEnumerable<(string Path, bool Cube, VpeDdsFormat Format)> LightingFiles()
		{
			if (Sky?.Kind == SkyKinds.Cubemap) {
				yield return (Sky.Cubemap, true, VpeDdsFormat.Bc6h);
			}
			if (Backdrop != null) {
				yield return (Backdrop.Cubemap, true, VpeDdsFormat.Bc6h);
			}
			foreach (var probe in ReflectionProbes ?? new List<ProbeData>()) {
				yield return (probe.Cubemap, true, VpeDdsFormat.Bc6h);
			}
			foreach (var map in Lightmaps?.Maps ?? new List<LightmapData>()) {
				yield return (map.Color, false, VpeDdsFormat.Bc6h);
				if (map.Direction != null) {
					yield return (map.Direction, false, VpeDdsFormat.Bc7);
				}
			}
		}

		private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

		private static bool Finite(PackableColor color) => Finite(color.R) && Finite(color.G) && Finite(color.B) && Finite(color.A);
	}
}
