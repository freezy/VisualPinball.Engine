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

using System.Collections.Generic;
using UnityEngine;

namespace VisualPinball.Unity
{
	/// <summary>
	/// Owns dynamically generated static-batch <see cref="Mesh"/> assets and chunk GameObjects
	/// created by <see cref="StaticMeshConsolidator"/> for a table root, guaranteeing zero leaked
	/// meshes on table unload or destruction and supporting clean same-frame rollback/restoration.
	/// </summary>
	[DisallowMultipleComponent]
	[ExecuteAlways]
	public sealed class StaticMeshConsolidationOwner : MonoBehaviour
	{
		private readonly List<Mesh> _ownedMeshes = new();
		private readonly List<GameObject> _ownedContainers = new();
		private readonly List<MeshRenderer> _ownedChunkRenderers = new();
		private readonly List<MeshRenderer> _disabledSourceRenderers = new();

		public bool IsConsolidated { get; private set; }
		public StaticMeshConsolidationResult LastResult { get; private set; }
		public IReadOnlyList<Mesh> OwnedMeshes => _ownedMeshes;
		public IReadOnlyList<GameObject> OwnedContainers => _ownedContainers;
		public IReadOnlyList<MeshRenderer> DisabledSourceRenderers => _disabledSourceRenderers;

		internal void Register(
			List<Mesh> ownedMeshes,
			List<GameObject> ownedContainers,
			List<MeshRenderer> ownedChunkRenderers,
			List<MeshRenderer> disabledSourceRenderers,
			StaticMeshConsolidationResult result)
		{
			_ownedMeshes.Clear();
			_ownedContainers.Clear();
			_ownedChunkRenderers.Clear();
			_disabledSourceRenderers.Clear();

			if (ownedMeshes != null) {
				_ownedMeshes.AddRange(ownedMeshes);
			}
			if (ownedContainers != null) {
				_ownedContainers.AddRange(ownedContainers);
			}
			if (ownedChunkRenderers != null) {
				_ownedChunkRenderers.AddRange(ownedChunkRenderers);
			}
			if (disabledSourceRenderers != null) {
				_disabledSourceRenderers.AddRange(disabledSourceRenderers);
			}

			LastResult = result;
			IsConsolidated = _ownedMeshes.Count > 0 || _disabledSourceRenderers.Count > 0;
		}

		/// <summary>
		/// Synchronously deactivates chunk containers, re-enables every consolidated source
		/// <see cref="MeshRenderer"/>, and destroys all dynamically created merged <see cref="Mesh"/>
		/// assets and chunk containers so same-frame rendering and reconsolidation remain consistent.
		/// </summary>
		public void RestoreAndDispose()
		{
			RestoreAndDispose(fromOnDestroy: false);
		}

		private void OnDestroy()
		{
			// Handles both full table destruction and direct destruction of just this owner component:
			// always release owned meshes, deactivate/remove chunk containers, and restore surviving sources.
			RestoreAndDispose(fromOnDestroy: true);
		}

		private void RestoreAndDispose(bool fromOnDestroy)
		{
			DeactivateAndDestroyOwnedContainers(fromOnDestroy);

			for (var i = 0; i < _disabledSourceRenderers.Count; i++) {
				var renderer = _disabledSourceRenderers[i];
				if (renderer && (!fromOnDestroy || !IsGameObjectDestroying(renderer.gameObject))) {
					renderer.enabled = true;
				}
			}
			_disabledSourceRenderers.Clear();

			DestroyOwnedMeshes();
			IsConsolidated = false;
			LastResult = default;
		}

		private void DeactivateAndDestroyOwnedContainers(bool fromOnDestroy)
		{
			// Disable chunk renderers and deactivate containers synchronously before Unity's deferred
			// PlayMode Destroy runs, preventing same-frame double-rendering or re-pickup on reconsolidation.
			for (var i = 0; i < _ownedChunkRenderers.Count; i++) {
				var chunkRenderer = _ownedChunkRenderers[i];
				if (chunkRenderer) {
					chunkRenderer.enabled = false;
				}
			}
			_ownedChunkRenderers.Clear();

			for (var i = 0; i < _ownedContainers.Count; i++) {
				var container = _ownedContainers[i];
				if (!container) {
					continue;
				}

				if (fromOnDestroy && IsGameObjectDestroying(container)) {
					continue;
				}

				if (Application.isPlaying) {
					if (container.activeSelf) {
						container.SetActive(false);
					}
					Destroy(container);
				} else {
#if UNITY_6000_7_OR_NEWER
					DestroyImmediate(container);
#else
					if (!fromOnDestroy || container.activeInHierarchy) {
						DestroyImmediate(container);
					} else {
#if UNITY_EDITOR
						var deferredContainer = container;
						UnityEditor.EditorApplication.delayCall += () => {
							if (deferredContainer) {
								DestroyImmediate(deferredContainer);
							}
						};
#endif
					}
#endif
				}
			}
			_ownedContainers.Clear();
		}

		private static bool IsGameObjectDestroying(GameObject go)
		{
			if (!go) {
				return true;
			}
#if UNITY_6000_7_OR_NEWER
			return go.IsDestroying();
#else
			var tr = go.transform;
			if (go.activeInHierarchy) {
				return false;
			}
			for (var cur = tr; cur != null; cur = cur.parent) {
				if (!cur.gameObject.activeSelf) {
					return false;
				}
			}
			return true;
#endif
		}

		private void DestroyOwnedMeshes()
		{
			for (var i = 0; i < _ownedMeshes.Count; i++) {
				var mesh = _ownedMeshes[i];
				if (!mesh) {
					continue;
				}
				DestroyUnityObject(mesh);
			}
			_ownedMeshes.Clear();
		}

		private static void DestroyUnityObject(Object obj)
		{
			if (Application.isPlaying) {
				Destroy(obj);
			} else {
				DestroyImmediate(obj);
			}
		}
	}
}
