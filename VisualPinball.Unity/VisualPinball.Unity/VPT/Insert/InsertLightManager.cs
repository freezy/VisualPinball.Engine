// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Generic;
using UnityEngine;

namespace VisualPinball.Unity
{
	/// <summary>
	/// Centralizes dirty flushes and active fades/blinks for <see cref="InsertLightComponent"/>
	/// so steady or off inserts incur zero per-frame MonoBehaviour LateUpdate overhead.
	/// </summary>
	[DefaultExecutionOrder(50)]
	internal sealed class InsertLightManager : MonoBehaviour
	{
		private static InsertLightManager _instance;
		private static bool _quitting;

		private static readonly List<InsertLightComponent> _registeredLights = new();
		private static readonly List<InsertLightComponent> _dirtyLights = new();
		private static readonly List<InsertLightComponent> _processingDirty = new();
		private static readonly List<InsertLightComponent> _activeFades = new();

#if UNITY_EDITOR
		private static readonly List<InsertComponent> _editorCovers = new();
		private static readonly List<LightComponent> _editorParentLights = new();
		private static readonly Dictionary<string, int> _materialPathRevisions = new(System.StringComparer.OrdinalIgnoreCase);

		internal static int GetMaterialPathRevision(string assetPath)
		{
			if (string.IsNullOrEmpty(assetPath)) {
				return 0;
			}
			return _materialPathRevisions.TryGetValue(assetPath, out var revision) ? revision : 0;
		}

		internal static void BumpMaterialPathRevision(string assetPath)
		{
			if (string.IsNullOrEmpty(assetPath)) {
				return;
			}
			_materialPathRevisions.TryGetValue(assetPath, out var revision);
			_materialPathRevisions[assetPath] = revision + 1;
		}
#endif

		internal static long BodyWriteCount;
		internal static long CoverWriteCount;
		internal static long SpillWriteCount;
		internal static long LightConverterCallCount;
		internal static long FlushCount;
		internal static long LateUpdateCount;

		internal static int RegisteredCount => _registeredLights.Count;
		internal static int DirtyCount => _dirtyLights.Count;
		internal static int ActiveFadeCount => _activeFades.Count;
		internal static bool IsLateUpdateActive => _instance != null && _instance.enabled;

		internal static void ResetCounters()
		{
			BodyWriteCount = 0;
			CoverWriteCount = 0;
			SpillWriteCount = 0;
			LightConverterCallCount = 0;
			FlushCount = 0;
			LateUpdateCount = 0;
		}

		[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
		private static void ResetStaticState()
		{
			_instance = null;
			_quitting = false;
			for (var i = 0; i < _registeredLights.Count; i++) {
				var light = _registeredLights[i];
				if (light != null) {
					light.ManagerRegistryIndex = -1;
					light.ManagerDirtyIndex = -1;
					light.ManagerFadeIndex = -1;
				}
			}
			_registeredLights.Clear();
			_dirtyLights.Clear();
			_processingDirty.Clear();
			_activeFades.Clear();
			LightComponent.ClearOwnedCloneRegistry();
			InsertComponent.ClearRuntimeCloneSources();
#if UNITY_EDITOR
			for (var i = 0; i < _editorCovers.Count; i++) {
				var cover = _editorCovers[i];
				if (cover != null) {
					cover.EditorCoverIndex = -1;
				}
			}
			_editorCovers.Clear();
			for (var i = 0; i < _editorParentLights.Count; i++) {
				var parentLight = _editorParentLights[i];
				if (parentLight != null) {
					parentLight.EditorSyncIndex = -1;
				}
			}
			_editorParentLights.Clear();
#endif
			ResetCounters();
		}

		/// <summary>
		/// Handles Fast Enter Play Mode (Domain Reload and/or Scene Reload disabled), where
		/// surviving [ExecuteAlways] inserts do not receive a fresh OnEnable on Play Mode entry.
		/// </summary>
		[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
		internal static void InitializeSurvivingInsertsOnPlayModeEntry()
		{
			var inserts = FindObjectsByType<InsertComponent>(FindObjectsInactive.Exclude);
			for (var i = 0; i < inserts.Length; i++) {
				var insert = inserts[i];
				if (insert != null && insert.isActiveAndEnabled && Application.IsPlaying(insert.gameObject)) {
#if UNITY_EDITOR
					RegisterEditorCover(insert);
#endif
					insert.ReinitializeForPlayModeEntry();
				}
			}
			var lights = FindObjectsByType<InsertLightComponent>(FindObjectsInactive.Exclude);
			for (var i = 0; i < lights.Length; i++) {
				var light = lights[i];
				if (light != null && light.isActiveAndEnabled && Application.IsPlaying(light.gameObject)) {
					Register(light);
					light.NotifyMaterialsChanged();
					light.Apply();
				}
			}
		}

#if UNITY_EDITOR
		[UnityEditor.InitializeOnLoadMethod]
		private static void InitializeEditorHooks()
		{
			UnityEditor.EditorApplication.update -= OnEditorUpdate;
			UnityEditor.EditorApplication.update += OnEditorUpdate;
			UnityEditor.EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
			UnityEditor.EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
		}

		private static void OnPlayModeStateChanged(UnityEditor.PlayModeStateChange state)
		{
			switch (state) {
				case UnityEditor.PlayModeStateChange.ExitingPlayMode:
					_quitting = true;
					ReleaseAllPlayModeRuntimeMaterials();
					if (_instance != null) {
						var go = _instance.gameObject;
						_instance = null;
						DestroyImmediate(go);
					}
					break;
				case UnityEditor.PlayModeStateChange.EnteredEditMode:
					_quitting = false;
					ReinitializeEditModeInserts();
					break;
				case UnityEditor.PlayModeStateChange.EnteredPlayMode:
					_quitting = false;
					break;
			}
		}

		internal static void ReleaseAllPlayModeRuntimeMaterials()
		{
			var inserts = FindObjectsByType<InsertComponent>(FindObjectsInactive.Include);
			for (var i = 0; i < inserts.Length; i++) {
				var insert = inserts[i];
				if (insert != null) {
					insert.ReleaseRuntimeMaterials(restoreSharedMaterials: true);
				}
			}
			var lights = FindObjectsByType<InsertLightComponent>(FindObjectsInactive.Include);
			for (var i = 0; i < lights.Length; i++) {
				var light = lights[i];
				if (light != null) {
					light.ClearRuntimeBulbOverrides();
				}
			}
			var parentLights = FindObjectsByType<LightComponent>(FindObjectsInactive.Include);
			for (var i = 0; i < parentLights.Length; i++) {
				var parentLight = parentLights[i];
				if (parentLight != null) {
					parentLight.ReleaseOwnedRuntimeMaterials();
				}
			}
		}

		private static void ReinitializeEditModeInserts()
		{
			var inserts = FindObjectsByType<InsertComponent>(FindObjectsInactive.Exclude);
			for (var i = 0; i < inserts.Length; i++) {
				var insert = inserts[i];
				if (insert != null && insert.isActiveAndEnabled && !Application.IsPlaying(insert.gameObject)) {
					RegisterEditorCover(insert);
					insert.UpdateCover(true);
				}
			}
			var lights = FindObjectsByType<InsertLightComponent>(FindObjectsInactive.Exclude);
			for (var i = 0; i < lights.Length; i++) {
				var light = lights[i];
				if (light != null && light.isActiveAndEnabled && !Application.IsPlaying(light.gameObject)) {
					Register(light);
					light.NotifyMaterialsChanged();
				}
			}
		}

		private static void OnEditorUpdate()
		{
			for (var i = _editorCovers.Count - 1; i >= 0; i--) {
				var insert = _editorCovers[i];
				if (insert == null) {
					RemoveEditorCoverAt(i);
					continue;
				}
				if (!Application.IsPlaying(insert.gameObject)) {
					if (!insert.isActiveAndEnabled) {
						RemoveEditorCoverAt(i);
						continue;
					}
					if (!insert.UsesPackagedMesh) {
						insert.UpdateCover(false);
					}
				} else {
					if (!insert.isActiveAndEnabled && !insert.HasAnyRuntimeMaterial) {
						RemoveEditorCoverAt(i);
						continue;
					}
					// Keep PlayMode clones synced with any Editor material asset edits regardless of Selection,
					// including cover-only inserts and clones retained while InsertComponent is disabled.
					insert.SyncEditorSourceMaterialsIfDirty();
				}
			}

			for (var i = _editorParentLights.Count - 1; i >= 0; i--) {
				var parentLight = _editorParentLights[i];
				if (parentLight == null || !Application.IsPlaying(parentLight.gameObject) || !parentLight.HasAnyOwnedRuntimeMaterial) {
					RemoveEditorParentLightAt(i);
					continue;
				}
				parentLight.SyncEditorOwnedRuntimeMaterialsIfDirty();
			}

			for (var i = _registeredLights.Count - 1; i >= 0; i--) {
				var light = _registeredLights[i];
				if (light == null || !light.isActiveAndEnabled) {
					RemoveRegisteredAt(i);
					continue;
				}
				if (!Application.IsPlaying(light.gameObject)) {
					light.PollEditorChanges();
				}
			}
		}

		internal static void RegisterEditorCover(InsertComponent insert)
		{
			if (insert == null || insert.EditorCoverIndex >= 0) {
				return;
			}
			insert.EditorCoverIndex = _editorCovers.Count;
			_editorCovers.Add(insert);
		}

		internal static void UnregisterEditorCover(InsertComponent insert)
		{
			if (insert == null || insert.EditorCoverIndex < 0) {
				return;
			}
			RemoveEditorCoverAt(insert.EditorCoverIndex);
		}

		internal static void RegisterEditorParentLight(LightComponent light)
		{
			if (light == null || light.EditorSyncIndex >= 0) {
				return;
			}
			light.EditorSyncIndex = _editorParentLights.Count;
			_editorParentLights.Add(light);
		}

		internal static void UnregisterEditorParentLight(LightComponent light)
		{
			if (light == null || light.EditorSyncIndex < 0) {
				return;
			}
			RemoveEditorParentLightAt(light.EditorSyncIndex);
		}

		private static void RemoveEditorParentLightAt(int index)
		{
			var last = _editorParentLights.Count - 1;
			var removed = _editorParentLights[index];
			if (index != last) {
				var moved = _editorParentLights[last];
				_editorParentLights[index] = moved;
				if (moved != null) {
					moved.EditorSyncIndex = index;
				}
			}
			_editorParentLights.RemoveAt(last);
			if (removed != null) {
				removed.EditorSyncIndex = -1;
			}
		}

		private static void RemoveEditorCoverAt(int index)
		{
			var last = _editorCovers.Count - 1;
			var removed = _editorCovers[index];
			if (index != last) {
				var moved = _editorCovers[last];
				_editorCovers[index] = moved;
				if (moved != null) {
					moved.EditorCoverIndex = index;
				}
			}
			_editorCovers.RemoveAt(last);
			if (removed != null) {
				removed.EditorCoverIndex = -1;
			}
		}
#endif

		internal static void Register(InsertLightComponent light)
		{
			if (light == null || light.ManagerRegistryIndex >= 0) {
				return;
			}
			light.ManagerRegistryIndex = _registeredLights.Count;
			_registeredLights.Add(light);
		}

		internal static void Unregister(InsertLightComponent light)
		{
			if (light == null) {
				return;
			}
			DequeueDirty(light);
			SetFading(light, false);
			if (light.ManagerRegistryIndex >= 0) {
				RemoveRegisteredAt(light.ManagerRegistryIndex);
			}
		}

		internal static void QueueDirty(InsertLightComponent light)
		{
			if (_quitting || light == null || !light.isActiveAndEnabled || !Application.IsPlaying(light.gameObject)) {
				return;
			}
			if (light.ManagerDirtyIndex < 0) {
				light.ManagerDirtyIndex = _dirtyLights.Count;
				_dirtyLights.Add(light);
			}
			var instance = EnsureInstance();
			if (instance != null && !instance.enabled) {
				instance.enabled = true;
			}
		}

		internal static void DequeueDirty(InsertLightComponent light)
		{
			if (light == null || light.ManagerDirtyIndex < 0) {
				return;
			}
			var index = light.ManagerDirtyIndex;
			var last = _dirtyLights.Count - 1;
			if (index != last) {
				var moved = _dirtyLights[last];
				_dirtyLights[index] = moved;
				if (moved != null) {
					moved.ManagerDirtyIndex = index;
				}
			}
			_dirtyLights.RemoveAt(last);
			light.ManagerDirtyIndex = -1;
		}

		internal static void SetFading(InsertLightComponent light, bool fading)
		{
			if (light == null) {
				return;
			}
			if (fading) {
				if (_quitting || !light.isActiveAndEnabled || !Application.IsPlaying(light.gameObject)) {
					return;
				}
				if (light.ManagerFadeIndex < 0) {
					light.ManagerFadeIndex = _activeFades.Count;
					_activeFades.Add(light);
				}
				var instance = EnsureInstance();
				if (instance != null && !instance.enabled) {
					instance.enabled = true;
				}
			} else if (light.ManagerFadeIndex >= 0) {
				RemoveFadeAt(light.ManagerFadeIndex);
			}
		}

		internal static void NotifyTableBrightnessChanged(TableComponent table)
		{
			if (table == null) {
				return;
			}
			for (var i = _registeredLights.Count - 1; i >= 0; i--) {
				var light = _registeredLights[i];
				if (light == null || !light.isActiveAndEnabled) {
					continue;
				}
				if (light.UsesTableBrightness(table)) {
					if (Application.IsPlaying(light.gameObject)) {
						light.MarkDirty();
					} else {
						light.Apply();
					}
				}
			}
		}

		private static void RemoveRegisteredAt(int index)
		{
			var last = _registeredLights.Count - 1;
			var removed = _registeredLights[index];
			if (index != last) {
				var moved = _registeredLights[last];
				_registeredLights[index] = moved;
				if (moved != null) {
					moved.ManagerRegistryIndex = index;
				}
			}
			_registeredLights.RemoveAt(last);
			if (removed != null) {
				removed.ManagerRegistryIndex = -1;
			}
		}

		private static void RemoveFadeAt(int index)
		{
			var last = _activeFades.Count - 1;
			var removed = _activeFades[index];
			if (index != last) {
				var moved = _activeFades[last];
				_activeFades[index] = moved;
				if (moved != null) {
					moved.ManagerFadeIndex = index;
				}
			}
			_activeFades.RemoveAt(last);
			if (removed != null) {
				removed.ManagerFadeIndex = -1;
			}
		}

		private static InsertLightManager EnsureInstance()
		{
			if (_instance != null) {
				return _instance;
			}
			if (!Application.isPlaying || _quitting) {
				return null;
			}
			var go = new GameObject("InsertLightManager") {
				hideFlags = HideFlags.HideAndDontSave,
			};
			DontDestroyOnLoad(go);
			_instance = go.AddComponent<InsertLightManager>();
			_instance.enabled = false;
			return _instance;
		}

		private void OnApplicationQuit()
		{
			_quitting = true;
		}

		private void OnDestroy()
		{
			if (_instance == this) {
				_instance = null;
			}
		}

		private void LateUpdate()
		{
			LateUpdateCount++;
			var frame = Time.frameCount;

			if (_dirtyLights.Count > 0) {
				// Move current dirty list into scratch buffer so re-entrant QueueDirty calls are preserved for next pass.
				_processingDirty.Clear();
				for (var i = 0; i < _dirtyLights.Count; i++) {
					var light = _dirtyLights[i];
					if (light != null) {
						light.ManagerDirtyIndex = -1;
						_processingDirty.Add(light);
					}
				}
				_dirtyLights.Clear();

				for (var i = 0; i < _processingDirty.Count; i++) {
					var light = _processingDirty[i];
					if (light != null && light.isActiveAndEnabled) {
						light.FlushFromManager();
					}
				}
				_processingDirty.Clear();
			}

			for (var i = _activeFades.Count - 1; i >= 0; i--) {
				if (i >= _activeFades.Count) {
					i = _activeFades.Count - 1;
					if (i < 0) {
						break;
					}
				}
				var light = _activeFades[i];
				if (light == null || !light.isActiveAndEnabled) {
					RemoveFadeAt(i);
					continue;
				}
				if (light.LastFlushedFrame == frame) {
					continue;
				}
				light.FlushFromManager();
			}

			if (_dirtyLights.Count == 0 && _activeFades.Count == 0) {
				enabled = false;
			}
		}
	}

#if UNITY_EDITOR
	internal sealed class InsertMaterialAssetPostprocessor : UnityEditor.AssetPostprocessor
	{
		private static void OnPostprocessAllAssets(string[] importedAssets, string[] deletedAssets, string[] movedAssets, string[] movedFromAssetPaths)
		{
			if (importedAssets == null) {
				return;
			}
			for (var i = 0; i < importedAssets.Length; i++) {
				var path = importedAssets[i];
				if (path != null && path.EndsWith(".mat", System.StringComparison.OrdinalIgnoreCase)) {
					InsertLightManager.BumpMaterialPathRevision(path);
				}
			}
		}
	}

	internal sealed class InsertMaterialAssetSaveProcessor : UnityEditor.AssetModificationProcessor
	{
		private static string[] OnWillSaveAssets(string[] paths)
		{
			if (paths != null) {
				for (var i = 0; i < paths.Length; i++) {
					var path = paths[i];
					if (path != null && path.EndsWith(".mat", System.StringComparison.OrdinalIgnoreCase)) {
						InsertLightManager.BumpMaterialPathRevision(path);
					}
				}
			}
			return paths;
		}
	}
#endif
}
