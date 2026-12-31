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
	/// <summary>
	/// The sky of a room: a cubemap of linear radiance, which the pipeline shows behind the room and derives the
	/// ambient light and the default reflections from. With a <see cref="Backdrop"/>, that one shows instead, and
	/// the sky only lights.
	/// </summary>
	public struct VpeRoomSky
	{
		/// <summary>A cubemap (a <see cref="Cubemap"/> or a cube <see cref="RenderTexture"/>) with mips.</summary>
		public Texture Cubemap;

		/// <summary>
		/// How bright the cubemap's texels are, in stops, as HDRP's HDRI sky takes it in exposure mode: a texel of 1
		/// is <c>2^ExposureEv</c>. The scene's warehouse sky is 6.04.
		/// </summary>
		public float ExposureEv;

		/// <summary>
		/// Turns the sky around the vertical axis like a transform's yaw, in degrees, clockwise seen from above: what
		/// the cubemap holds towards +Z is seen towards <c>Quaternion.Euler(0, Rotation, 0) * Vector3.forward</c>.
		/// Unity's sky shaders turn the other way round; the appliers convert.
		/// </summary>
		public float Rotation;

		/// <summary>
		/// What is seen behind the room instead of the sky, a cubemap with mips, or null: the view out of an enclosed
		/// room, whose light is the room's own.
		/// </summary>
		public Texture Backdrop;

		/// <summary>The backdrop's brightness in stops above <see cref="ExposureEv"/>, so it follows a change of that.</summary>
		public float BackdropExposureEv;

		/// <summary>How far the backdrop is turned from the sky, in degrees, in the sense of <see cref="Rotation"/>.</summary>
		public float BackdropRotation;
	}

	/// <summary>Fog in the room. Linear between <see cref="Start"/> and <see cref="End"/> when there's no density.</summary>
	public struct VpeRoomFog
	{
		public bool Enabled;
		public Color Color;
		public float Start;
		public float End;
		/// <summary>Exponential squared density, per meter. 0 for linear fog.</summary>
		public float Density;
	}

	/// <summary>What a room sets up around the table, apart from its own objects.</summary>
	public sealed class VpeRoomEnvironmentFrame
	{
		public VpeRoomSky Sky;
		public VpeRoomFog Fog;

		/// <summary>
		/// Whether the sky's brightness is on its way somewhere, a little further with every frame. A pipeline may leave what is
		/// slow to compute for the last one, which doesn't fade.
		/// </summary>
		public bool Fading;
	}

	/// <summary>
	/// A reflection probe of a room with a cubemap made when the room was exported: captured at its node, in the
	/// world's orientation at the time, and turned with the room since (see <see cref="VpeCubemapRotation"/>).
	/// </summary>
	public struct VpeRoomReflectionProbe
	{
		public Texture Cubemap;
		/// <summary>Size of its box, in meters, in the node's axes.</summary>
		public Vector3 Size;
		/// <summary>Where the box's centre is from the node (the capture point), in the node's axes.</summary>
		public Vector3 Offset;
		public bool BoxProjection;
		public float BlendDistance;
		public int Importance;
		public float Intensity;
	}

	/// <summary>
	/// Implemented by the active render pipeline to set up a room's environment. A room takes over the sky, the
	/// ambient light derived from it, the default reflections and the fog, and gives them back as they were.
	/// </summary>
	public interface IVpeRoomEnvironmentApplier
	{
		/// <summary>
		/// Takes over the environment (on the first call, keeping what it replaces) and sets it up as the frame
		/// says. What can fail is made before anything shown changes: a failing call leaves the environment as it
		/// was. Main thread.
		/// </summary>
		void Apply(VpeRoomEnvironmentFrame frame);

		/// <summary>Gives the environment back as it was before the first <see cref="Apply"/>. Does nothing when not applied.</summary>
		void Restore();

		/// <summary>
		/// Adds a reflection probe for a node, on a new child of it that goes with the node, with a cubemap made for
		/// it. Main thread.
		/// </summary>
		ReflectionProbe AddReflectionProbe(Transform node, in VpeRoomReflectionProbe spec);
	}

	/// <summary>
	/// Implemented by an environment applier whose pipeline reads a room's lightmaps on another scale than the one
	/// they are baked in: HDRP's, radiance before its exposure.
	/// </summary>
	public interface IVpeRoomLightmapAdapter
	{
		/// <summary>
		/// The lightmap as this pipeline reads it: a new texture, the caller's to destroy, or the lightmap itself
		/// when it reads it as it is. Throws <see cref="InvalidPackageException"/> before allocating anything when
		/// the copy would take more than <paramref name="maxBytes"/> on the GPU. Main thread.
		/// </summary>
		Texture2D AdaptLightmap(Texture2D lightmap, long maxBytes);
	}

	/// <summary>
	/// Implemented by an environment applier whose pipeline can't draw every material a room may come with: a build only
	/// has the shader variants it was made with, and a room is made after it.
	/// </summary>
	public interface IVpeRoomMaterialAdapter
	{
		/// <summary>
		/// Changes a room's material, which is the room's alone, to one this pipeline's builds have the variants for,
		/// and which looks the same. Main thread.
		/// </summary>
		void AdaptMaterial(Material material);
	}

	/// <summary>
	/// Bridges a room's environment to the render pipeline, the same pattern as <see cref="VpeEnvironment"/>:
	/// the SRP assembly registers its applier before any scene loads.
	/// </summary>
	public static class VpeRoomEnvironment
	{
		private static IVpeRoomEnvironmentApplier _applier;

		public static bool HasApplier => _applier != null;

		internal static IVpeRoomEnvironmentApplier Applier => _applier;

		/// <summary>Whether a room's environment is in place.</summary>
		public static bool IsApplied { get; private set; }

		/// <summary>
		/// A room was shown, or moved as a whole: for what a pipeline keeps about the scene's renderers. With the room's root.
		/// </summary>
		public static event System.Action<Transform> RoomPlaced;

		/// <summary>Raises <see cref="RoomPlaced"/>. For what shows the rooms. Main thread.</summary>
		public static void NotifyRoomPlaced(Transform root) => RoomPlaced?.Invoke(root);

		public static void Register(IVpeRoomEnvironmentApplier applier)
		{
			if (IsApplied && _applier != null && _applier != applier) {
				_applier.Restore();
				IsApplied = false;
			}
			_applier = applier;
		}

		/// <summary>
		/// Sets the room's environment up. When the pipeline fails taking it over, the scene's own is given back
		/// before the exception goes on; when it fails changing a room's, the room's stays as it was.
		/// </summary>
		public static void Apply(VpeRoomEnvironmentFrame frame)
		{
			if (_applier == null || frame == null) {
				return;
			}
			var taking = !IsApplied;
			IsApplied = true;
			try {
				_applier.Apply(frame);
			} catch {
				if (taking) {
					Restore();
				}
				throw;
			}
		}

		public static void Restore()
		{
			if (!IsApplied) {
				return;
			}
			IsApplied = false;
			_applier?.Restore();
		}

		/// <summary>
		/// A room's lightmap as the pipeline reads it (see <see cref="IVpeRoomLightmapAdapter"/>): a new texture,
		/// the caller's, or the same one.
		/// </summary>
		public static Texture2D AdaptLightmap(Texture2D lightmap, long maxBytes)
			=> lightmap && _applier is IVpeRoomLightmapAdapter adapter ? adapter.AdaptLightmap(lightmap, maxBytes) ?? lightmap : lightmap;

		/// <summary>Makes a room's own material one the pipeline can draw in a build (see <see cref="IVpeRoomMaterialAdapter"/>).</summary>
		public static void AdaptMaterial(Material material)
		{
			if (material && _applier is IVpeRoomMaterialAdapter adapter) {
				adapter.AdaptMaterial(material);
			}
		}

		/// <summary>Without a pipeline applier the probe is a built-in custom probe.</summary>
		public static ReflectionProbe AddReflectionProbe(Transform node, in VpeRoomReflectionProbe spec)
		{
			if (node == null) {
				return null;
			}
			return _applier != null ? _applier.AddReflectionProbe(node, spec) : AddBuiltInProbe(node, spec);
		}

		/// <summary>
		/// The probe as Unity's own renderers read it, which URP does too: its box is aligned to the world's axes,
		/// so a turned node's box becomes the box around it. Its child stays on the node, at the capture point.
		/// </summary>
		public static ReflectionProbe AddBuiltInProbe(Transform node, in VpeRoomReflectionProbe spec)
		{
			var go = new GameObject("Reflection Probe");
			go.transform.SetParent(node, false);
			go.transform.rotation = Quaternion.identity;
			var probe = go.AddComponent<ReflectionProbe>();
			var rotation = node.rotation;
			var scale = node.lossyScale;
			var size = Vector3.Scale(spec.Size, scale);
			var right = rotation * new Vector3(size.x, 0f, 0f);
			var up = rotation * new Vector3(0f, size.y, 0f);
			var forward = rotation * new Vector3(0f, 0f, size.z);
			probe.mode = UnityEngine.Rendering.ReflectionProbeMode.Custom;
			probe.customBakedTexture = spec.Cubemap;
			probe.size = Abs(right) + Abs(up) + Abs(forward);
			probe.center = rotation * Vector3.Scale(spec.Offset, scale);
			probe.boxProjection = spec.BoxProjection;
			probe.blendDistance = spec.BlendDistance;
			probe.importance = spec.Importance;
			probe.intensity = spec.Intensity;
			return probe;
		}

		private static Vector3 Abs(Vector3 v) => new(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));
	}
}
