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

namespace VisualPinball.Unity
{
	/// <summary>
	/// Restores authored light state after a glTF import. Shared by the runtime and the editor
	/// import paths so both produce the same lights.
	///
	/// Two steps: the export multiplies light intensities by
	/// <see cref="PackageApi.LightIntensityFactor"/> (glTF's lumen conversion swallows most of
	/// it), which the import divides back out; then the lights payload (meta/lights.json, the
	/// authored source of truth) is applied on top, overriding whatever survived the glTF
	/// round-trip.
	/// </summary>
	public static class VpeLightRestore
	{
		public static void NormalizeImportedLightIntensities(GameObject table)
		{
			if (!table || PackageApi.LightIntensityFactor <= 0f || Mathf.Approximately(PackageApi.LightIntensityFactor, 1f)) {
				return;
			}

			foreach (var light in table.GetComponentsInChildren<Light>(true)) {
				var originalIntensity = light.intensity;
				light.lightUnit = UnityEngine.Rendering.LightUnit.Lumen;
				light.intensity = originalIntensity / PackageApi.LightIntensityFactor;
				NormalizeHdrpLightIntensity(light, originalIntensity);
			}
		}

		private static void NormalizeHdrpLightIntensity(Light light, float originalUnityIntensity)
		{
			foreach (var component in light.GetComponents<Component>()) {
				if (component == null || component.GetType().FullName != "UnityEngine.Rendering.HighDefinition.HDAdditionalLightData") {
					continue;
				}

				var intensityProperty = component.GetType().GetProperty("intensity");
				if (intensityProperty == null || !intensityProperty.CanRead || !intensityProperty.CanWrite) {
					continue;
				}

				var value = intensityProperty.GetValue(component);
				if (value is not float hdIntensity) {
					continue;
				}

				// HDRP usually mirrors Light.intensity. Only compensate separately if it still contains the
				// boosted glTF import value, otherwise setting Light.intensity above already normalized it.
				var tolerance = Mathf.Max(0.001f, Mathf.Abs(originalUnityIntensity) * 0.001f);
				if (Mathf.Abs(hdIntensity - originalUnityIntensity) <= tolerance) {
					intensityProperty.SetValue(component, hdIntensity / PackageApi.LightIntensityFactor);
				}
			}
		}

		/// <summary>
		/// Applies the lights payload (meta/lights.json) to the imported table. Lights resolve by
		/// node id, falling back to their index for lights on synthetic nodes.
		/// </summary>
		public static void RestoreLightProfiles(GameObject table, IPackageFolder tableFolder, Func<string, Transform> resolveNode, bool room = false, ICollection<Light> removed = null)
		{
			if (!table || tableFolder == null || !tableFolder.TryGetFolder(PackageApi.MetaFolder, out var metaFolder)) {
				return;
			}

			if (!metaFolder.TryGetFile(PackageApi.LightsFile, out var payloadFile, PackageApi.Packer.FileExtension)) {
				return;
			}
			using var stream = payloadFile.AsStream();
			var payload = VpeIntegrity.ParseVersioned<VpeLightsPayload>(
				VpeIntegrity.ReadBounded(stream, VpeIntegrity.MaxManifestBytes), "version", VpePackageSchemas.Lights, VpeLightsPayload.CurrentVersion);
			RestoreLightProfiles(table, payload, resolveNode, room, removed);
		}

		/// <summary>
		/// Applies a lights payload to an imported scene.
		///
		/// An entry with a node id binds only to the light on that node (or below its glTF orientation
		/// helpers, see <see cref="FindLight"/>), never to another light: when the node carries none, as
		/// for area lights, which glTF can't hold, the light is created on the node. In a table, entries
		/// without a node id (lights on synthetic nodes) fall back to their index among the scene's lights.
		///
		/// In a <paramref name="room"/>, entries bind by node id only, and lights marked
		/// <see cref="LightBakeModes.Baked"/> are removed: they are already in the lightmaps and would
		/// light the scene a second time. They are added to <paramref name="removed"/>, since in play mode they are
		/// there until the frame ends.
		/// </summary>
		public static void RestoreLightProfiles(GameObject root, VpeLightsPayload payload, Func<string, Transform> resolveNode, bool room = false, ICollection<Light> removed = null)
		{
			if (!root || payload.Lights == null || payload.Lights.Count == 0) {
				return;
			}

			var lights = root.GetComponentsInChildren<Light>(true);
			for (var i = 0; i < payload.Lights.Count; i++) {
				var profile = payload.Lights[i];
				var baked = room && profile.Bake == LightBakeModes.Baked;
				var target = ResolveLightProfileTarget(profile, room ? null : lights, i, resolveNode, create: !baked);
				if (!target) {
					continue;
				}
				if (baked) {
					RemoveLight(target);
					removed?.Add(target);
					continue;
				}
				profile.Apply(target, room);
			}
		}

		private static void RemoveLight(Light light)
		{
			// Off first: a deferred Destroy leaves it lighting the frame it was removed in.
			light.enabled = false;
			RenderPipeline.Current.LightConverter.RemoveLight(light);
		}

		/// <summary>
		/// The light a packaged node stands for. glTF spots and directional lights point the other
		/// way than Unity's, so glTFast puts them on a rotated <c>*_Orientation</c> child, once when
		/// exporting and again when instantiating, each named after its parent: at runtime the light
		/// sits two helpers below the node its id names. The editor import folds them back into the
		/// prefab's light.
		///
		/// A helper is known by more than its name: it sits on its parent's origin turned half a turn
		/// about Y, which an authored child of the same name hardly does, and only one that leads to a
		/// light counts. glTFast appends the import's helper, so they are looked for from the last child
		/// back.
		/// </summary>
		public static Light FindLight(Transform node) => FindLight(node, 0);

		private static Light FindLight(Transform node, int depth)
		{
			if (!node) {
				return null;
			}
			if (node.TryGetComponent<Light>(out var light)) {
				return light;
			}
			if (depth >= MaxOrientationHelpers) {
				return null;
			}
			var helperName = node.name + "_Orientation";
			for (var i = node.childCount - 1; i >= 0; i--) {
				var child = node.GetChild(i);
				if (child.name != helperName || !IsOrientationHelper(child)) {
					continue;
				}
				light = FindLight(child, depth + 1);
				if (light) {
					return light;
				}
			}
			return null;
		}

		// One helper from the export, one from the import.
		private const int MaxOrientationHelpers = 2;

		private static readonly Quaternion HalfTurn = Quaternion.Euler(0f, 180f, 0f);

		private static bool IsOrientationHelper(Transform child)
			=> child.localPosition.sqrMagnitude < 1e-10f && Quaternion.Angle(child.localRotation, HalfTurn) < 0.1f;

		private static Light ResolveLightProfileTarget(
			LightSourcePackable profile,
			IReadOnlyList<Light> lights,
			int profileIndex,
			Func<string, Transform> resolveNode,
			bool create)
		{
			if (string.IsNullOrEmpty(profile.NodeId)) {
				return lights != null && profileIndex >= 0 && profileIndex < lights.Count ? lights[profileIndex] : null;
			}

			var node = resolveNode?.Invoke(profile.NodeId);
			if (!node) {
				return null;
			}
			var light = FindLight(node);
			if (light || !create) {
				return light;
			}
			// Created on the node itself: it has the authored transform, and a Unity light points along
			// +Z, unlike glTF's, so it needs none of the helpers.
			return RenderPipeline.Current.LightConverter.AddLight(node.gameObject);
		}
	}
}
