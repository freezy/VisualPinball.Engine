// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
// SPDX-License-Identifier: GPL-3.0-or-later

using UnityEngine;

namespace VisualPinball.Unity
{
	/// <summary>
	/// Tracks activation, reparenting, and destruction for child renderers whose runtime material
	/// clone is owned by a parent <see cref="LightComponent"/> (standalone meshes or inserts with
	/// disabled insert components), ensuring zero leaked clones in player builds and clean handoff
	/// when reparented or first activated.
	/// </summary>
	[DisallowMultipleComponent]
	internal sealed class RuntimeMaterialCleanup : MonoBehaviour
	{
		private LightComponent _owner;
		private Renderer _renderer;

		internal void Bind(LightComponent owner, Renderer renderer)
		{
			_owner = owner;
			_renderer = renderer;
		}

		private void OnEnable()
		{
			if (_owner != null && _renderer != null) {
				_owner.ReapplyToRenderer(_renderer);
			}
		}

		private void OnTransformParentChanged()
		{
			var currentParent = GetComponentInParent<LightComponent>(true);
			if (currentParent == _owner) {
				return;
			}
			var oldOwner = _owner;
			_owner = currentParent;
			if (oldOwner != null) {
				oldOwner.DetachChildRenderer(_renderer);
			}
			if (currentParent != null && _renderer != null) {
				currentParent.ReapplyToRenderer(_renderer, forceRefreshSource: true);
			}
		}

		private void OnDestroy()
		{
			if (_owner != null) {
				_owner.ReleaseOwnedRuntimeMaterialForRenderer(_renderer);
			}
		}
	}
}
