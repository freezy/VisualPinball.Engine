// Visual Pinball Engine
// Copyright (C) 2023 freezy and VPE Team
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

#region ReSharper
// ReSharper disable CompareOfFloatsByEqualityOperator
// ReSharper disable ClassNeverInstantiated.Global
// ReSharper disable MemberCanBePrivate.Global
// ReSharper disable InconsistentNaming
#endregion

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NLog;
using Unity.Mathematics;
using UnityEngine;
using VisualPinball.Engine.Game.Engines;
using VisualPinball.Engine.VPT;
using VisualPinball.Engine.VPT.Light;
using VisualPinball.Engine.VPT.Table;
using Light = UnityEngine.Light;
using Material = UnityEngine.Material;
using Logger = NLog.Logger;

namespace VisualPinball.Unity
{
	[SelectionBase]
	[PackAs("Lamp")]
	[AddComponentMenu("Pinball/Game Item/Light")]
	public class LightComponent : MainRenderableComponent<LightData>, ILampDeviceComponent, IPackable
	{
		#region Data

		[Min(0)]
		[Tooltip("The radius of the bulb mesh")]
		public float BulbSize = 20f;

		public LampStatus State;
		public string BlinkPattern;
		public int BlinkInterval;

		[Min(0)]
		[Tooltip("Time in seconds the lamp takes to reach 100% of intensity.")]
		public float FadeSpeedUp;

		[Min(0)]
		[Tooltip("Time in seconds the lamp takes to turn off.")]
		public float FadeSpeedDown;

		private bool FadeEnabled => FadeSpeedUp > 0f || FadeSpeedDown > 0f;

		#endregion

		#region Packaging

		public byte[] Pack() => LightPackable.Pack(this);

		public byte[] PackReferences(Transform root, PackagedRefs refs, PackagedFiles files) => Array.Empty<byte>();

		public void Unpack(byte[] bytes) => LightPackable.Unpack(bytes, this);

		public void UnpackReferences(byte[] data, Transform root, PackagedRefs refs, PackagedFiles files) { }

		#endregion

		#region Overrides and Constants

		public override ItemType ItemType => ItemType.Light;
		public override string ItemName => "Light";

		public override LightData InstantiateData() => new LightData();

		public override bool HasProceduralMesh => false;

		protected override Type MeshComponentType { get; } = typeof(MeshComponent<LightData, LightComponent>);
		protected override Type ColliderComponentType { get; } = null;

		public const string LampIdDefault = "default_lamp";
		private const string BulbMeshName = "Light (Bulb)";
		private const string SocketMeshName = "Light (Socket)";

		private const string BaseColorName = "_BaseColor";
		private const string ColorPropertyName = "_Color";
		private static readonly int BaseColor = Shader.PropertyToID(BaseColorName);
		private static readonly int ColorProperty = Shader.PropertyToID(ColorPropertyName);

		private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

		#endregion

		#region API

		public IApiLamp GetApi(Player player) => _api ??= new LightApi(gameObject, player, null);
		public IEnumerable<Light> LightSources => GetComponentsInChildren<Light>();

		public Color LampColor => _color;

		public LampStatus LampStatus => State;

		[NonSerialized]
		private LightApi _api;

		#endregion

		#region Wiring

		public IEnumerable<GamelogicEngineLamp> AvailableLamps => new[] {
			new GamelogicEngineLamp(LampIdDefault),
		};

		public IEnumerable<GamelogicEngineLamp> AvailableDeviceItems => AvailableLamps;
		IEnumerable<IGamelogicEngineDeviceItem> IWireableComponent.AvailableWireDestinations => AvailableLamps;
		IEnumerable<IGamelogicEngineDeviceItem> IDeviceComponent<IGamelogicEngineDeviceItem>.AvailableDeviceItems => AvailableLamps;

		#endregion

		#region Transformation

		public override void UpdateTransforms()
		{
			base.UpdateTransforms();

			var vpxPos = (float3)transform.localPosition.TranslateToVpx();

			transform.localPosition = vpxPos.TranslateToWorld();

			// bulb size
			foreach (var mf in GetComponentsInChildren<MeshFilter>(true)) {
				if (!mf.sharedMesh) {
					continue;
				}
				switch (mf.sharedMesh.name) {
					case BulbMeshName:
					case SocketMeshName:
						mf.gameObject.transform.localScale = new Vector3(BulbSize, BulbSize, BulbSize);
						break;
				}
			}

			// insert mesh position
			var insertMeshComponent = GetComponentInChildren<LightInsertMeshComponent>();
			if (insertMeshComponent) {
				var t = insertMeshComponent.transform;
				t.localPosition = Physics.TranslateToWorld(-vpxPos.x, -vpxPos.y, insertMeshComponent.PositionZ);
			}
		}

		#endregion

		#region Runtime

		/// <summary>
		/// The current light intensity, between 0 and 1.
		/// </summary>
		private float _value;
		private float _materialLevel;
		private float _newValue;
		private float _oldValue;
		private float _newValueAt;
		private float _oldValueAt;
		/// <summary>
		/// Whether the blink coroutine drives the intensity, so the fade in <see cref="Update"/> keeps out of its way.
		/// </summary>
		private bool _blinking;
		private float _blinkIntensity;

		private sealed class MaterialEntry
		{
			public Renderer Renderer;
			public Material SourceMaterial;
			public float Intensity;
			public InsertComponent Insert;
			public InsertLightComponent InsertLight;
			public bool HasInsertLampLevel;
			public Material OwnedRuntimeMaterial;
#if UNITY_EDITOR
			public int SourceDirtyCount;
			public string SourceAssetPath;
			public int SourcePathRevision;
#endif
		}

		private static readonly Dictionary<Material, (LightComponent owner, Renderer renderer, Material source)> _ownedCloneRegistry = new();

		internal static void ClearOwnedCloneRegistry() => _ownedCloneRegistry.Clear();

		internal static Material UnwrapSourceMaterial(Material material)
		{
			if (material == null) {
				return null;
			}
			if (_ownedCloneRegistry.TryGetValue(material, out var record) && record.source != null) {
				return record.source;
			}
			return InsertComponent.UnwrapSourceMaterial(material);
		}

		internal static bool TryUnwrapOwnedClone(Material material, out LightComponent owner, out Renderer cloneRenderer, out Material sourceMaterial)
		{
			if (material != null && _ownedCloneRegistry.TryGetValue(material, out var record)) {
				owner = record.owner;
				cloneRenderer = record.renderer;
				sourceMaterial = record.source;
				return true;
			}
			owner = null;
			cloneRenderer = null;
			sourceMaterial = null;
			return false;
		}

		internal static void ReleaseOwnedCloneForRenderer(Material material, Renderer callerRenderer)
		{
			if (material == null || ReferenceEquals(callerRenderer, null) || !_ownedCloneRegistry.TryGetValue(material, out var record)) {
				return;
			}
			if (!ReferenceEquals(record.renderer, callerRenderer)) {
				return;
			}
			if (record.owner != null) {
				record.owner.ReleaseOwnedRuntimeMaterialForRenderer(record.renderer);
			} else {
				_ownedCloneRegistry.Remove(material);
			}
		}

		private bool IsRuntimePlaying => Application.IsPlaying(gameObject);
		private Color _color;
		private bool _hasExplicitEmissiveColor;
		private float _brightness = 1f;
		private bool _hasLights;
		private bool _awoken;
#if UNITY_EDITOR
		internal int EditorSyncIndex = -1;
#endif
		private readonly List<(Light, float)> _lights = new();
		private readonly List<MaterialEntry> _materials = new();
		private readonly List<(Renderer renderer, InsertComponent insert, Color baseColor, bool hasBaseColor, bool hasColor, bool initialEnabled)> _fauxBulbs = new();
		private MaterialPropertyBlock _propBlock;

		/// <summary>
		/// Boolean on/off toggle used by the editor lamp preview (see <c>LampManager</c>).
		/// Runtime fading goes through <see cref="FadeTo"/> instead.
		/// </summary>
		/// <remarks>
		/// This must NOT use the runtime fade value <c>_value</c>: it is only initialized in
		/// <c>Awake()</c>, which never runs in edit mode, so there it is always 0. Using it
		/// made "on" a no-op &mdash; the faux bulb stayed hidden and its emissive got zeroed
		/// (and left that way) via a leftover MaterialPropertyBlock. "On" means full intensity.
		/// </remarks>
		public bool Enabled {
			set {
				SetLightIntensity(value ? 1f : 0f);
				SetMaterialIntensity(value ? 1f : 0f);
			}
		}

		/// <summary>
		/// A factor on the lamp's light sources and emissive surfaces, on top of its level: set at runtime
		/// by a host that dims or boosts a group of lamps (general illumination, flashers). Not saved.
		/// Inserts take the table's insert brightness instead, see <see cref="InsertLightComponent.InsertBrightness"/>.
		/// </summary>
		public float Brightness {
			get => _brightness;
			set {
				value = math.max(0f, value);
				if (_brightness == value) {
					return;
				}
				_brightness = value;
				if (_hasLights) { // only once Awake has collected them
					SetLightIntensity(_value);
					SetMaterialIntensity(_value);
				}
			}
		}

		public Color Color {
			get => _color;
			set {
				_color = value;
				_hasExplicitEmissiveColor = true;
				foreach (var (unityLight, _) in _lights) {
					unityLight.color = value;
				}
				var runtimePlaying = IsRuntimePlaying;
#if UNITY_EDITOR
				var removedOwned = false;
#endif
				for (var i = _materials.Count - 1; i >= 0; i--) {
					var entry = _materials[i];
					if (!entry.Renderer || !entry.Renderer.transform.IsChildOf(transform)) {
						if (entry.OwnedRuntimeMaterial != null) {
							ReleaseOwnedEntryMaterial(entry);
#if UNITY_EDITOR
							removedOwned = true;
#endif
						}
						_materials.RemoveAt(i);
						continue;
					}
					RefreshEntryIfMaterialChanged(entry);
					if (entry.InsertLight != null && entry.InsertLight.IsControlledByApi) { continue; }
					if (!entry.HasInsertLampLevel && entry.Intensity <= 0f) { continue; }
					if (runtimePlaying && WillInsertReplayOnReactivation(entry) && !entry.Renderer.gameObject.activeInHierarchy) {
						if (entry.InsertLight != null && entry.HasInsertLampLevel) {
							entry.InsertLight.RecordParentColor(value);
						}
						continue;
					}
					if (runtimePlaying && entry.InsertLight != null && entry.HasInsertLampLevel) {
						if (entry.InsertLight.isActiveAndEnabled) {
							entry.InsertLight.SetParentColor(value);
							continue;
						}
						entry.InsertLight.RecordParentColor(value);
					}
					if (runtimePlaying && (entry.Insert != null || entry.HasInsertLampLevel)) {
						var runtimeMat = GetOrCreateRuntimeMaterial(entry);
						if (runtimeMat != null) {
							if (entry.HasInsertLampLevel) {
								// Keep RGB and level independent: colour events while off must
								// stay dark, and subsequent fades must retain the latest colour.
								runtimeMat.SetVector(InsertLampColor, (Vector4)value.linear);
							} else {
								RenderPipeline.Current.MaterialConverter.SetEmissiveColor(runtimeMat, value * (entry.Intensity * _brightness));
							}
						}
						continue;
					}
					GetLampPropertyBlock(entry.Renderer, entry.Insert != null, _propBlock);
					if (entry.HasInsertLampLevel) {
						if (entry.InsertLight != null) {
							entry.InsertLight.Color = value;
						}
						// Keep RGB and level independent: colour events while off must
						// stay dark, and subsequent fades must retain the latest colour.
						_propBlock.SetVector(InsertLampColor, (Vector4)value.linear);
					} else {
						RenderPipeline.Current.MaterialConverter.SetEmissiveColor(_propBlock, value * (entry.Intensity * _brightness));
					}
					SetLampPropertyBlock(entry.Renderer, entry.Insert != null, _propBlock);
				}
#if UNITY_EDITOR
				if (removedOwned && !HasAnyOwnedRuntimeMaterial) {
					InsertLightManager.UnregisterEditorParentLight(this);
				}
#endif
			}
		}

		private void Awake()
		{
			var player = GetComponentInParent<Player>();
			if (player == null) {
				Logger.Warn("Cannot find player for lamp {Name}. Is it part of a table?", name);
				return;
			}
			player.Register(GetApi(player), this);

			// Insert spill lights follow the emissive renderer in LateUpdate. They
			// must not also be cached and driven as independent native lamps here.
			var lights = GetComponentsInChildren<Light>()
				.Where(light => light.GetComponentInParent<InsertLightComponent>()?.SpillLight != light).ToArray();
			_value = 0;
			_materialLevel = 0f;
			_hasExplicitEmissiveColor = false;
			var insertLight = GetComponentInChildren<InsertLightComponent>(true);
			_color = insertLight?.Color ?? lights.FirstOrDefault()?.color ?? Color.white;

			// remember intensities (clear prior EditMode preview caches on Fast Enter Play Mode)
			ReleaseOwnedRuntimeMaterials();
			_lights.Clear();
			_materials.Clear();
			_fauxBulbs.Clear();
			foreach (var unityLight in lights) {
				if (insertLight != null) {
					unityLight.color = _color;
				}
				_lights.Add((unityLight, unityLight.intensity));
				if (FadeEnabled) {
					unityLight.enabled = true;
					unityLight.intensity = 0;

				} else {
					unityLight.enabled = false;
				}
			}

			// remember material emissions
			CollectFauxBulbs();

			// Ensure emissive meshes start dark until the first lamp event updates them.
			// Without this, materials with baked emissive defaults (e.g. FauxBulb) can
			// appear lit even while the logical lamp value is off.
			SetMaterialIntensity(0f);
			SetFauxBulbVisibility(0f);

			_hasLights = _lights.Count > 0 || _materials.Count > 0;
			_awoken = true;
		}

		private void CollectFauxBulbs()
		{
			_propBlock = new MaterialPropertyBlock(); // this is just something we can recycle
			var runtimePlaying = IsRuntimePlaying;
			foreach (var mr in GetComponentsInChildren<MeshRenderer>(true)) {
				mr.TryGetComponent<InsertLightComponent>(out var insertLight);
				if (insertLight != null && insertLight.IsControlledByApi) { continue; }
				mr.TryGetComponent<InsertComponent>(out var insert);
				var sourceMaterial = insert != null && insert.SourceBodyMaterial != null
					? insert.SourceBodyMaterial
					: UnwrapSourceMaterial(mr.sharedMaterial);
				if (runtimePlaying && insert == null && mr.sharedMaterial != null && sourceMaterial != null && sourceMaterial != mr.sharedMaterial) {
					mr.sharedMaterial = sourceMaterial;
				}
				var emissiveIntensity = sourceMaterial != null
					? RenderPipeline.Current.MaterialConverter.GetEmissiveIntensity(sourceMaterial)
					: 0f;
				var hasInsertLampLevel = sourceMaterial != null && sourceMaterial.HasProperty(InsertLampLevel);
				if (emissiveIntensity <= 0f && !hasInsertLampLevel && insert == null && insertLight == null) { continue; }
				var entry = new MaterialEntry {
					Renderer = mr,
					SourceMaterial = sourceMaterial,
					Intensity = emissiveIntensity,
					Insert = insert,
					InsertLight = insertLight,
					HasInsertLampLevel = hasInsertLampLevel,
				};
				_materials.Add(entry);
				if (emissiveIntensity <= 0f && !hasInsertLampLevel) {
					continue;
				}

				// Transparent emissive renderers are lamp-lit *surfaces* (e.g. insert lens
				// materials on pipelines that fake transmission with emission): they get the
				// emissive drive above, but must stay visible when the lamp is off.
				// Hybrid inserts are opaque surfaces with the same requirement.
				// Other opaque emitters are faux bulbs that dim/hide with the lamp.
				if (hasInsertLampLevel || (sourceMaterial != null && sourceMaterial.renderQueue > (int)UnityEngine.Rendering.RenderQueue.GeometryLast)) {
					if (runtimePlaying && hasInsertLampLevel) {
						if (insertLight != null && insertLight.isActiveAndEnabled) {
							insertLight.SetParentColor(_color);
						} else {
							if (insertLight != null) {
								insertLight.RecordParentColor(_color);
							}
							if (mr.gameObject.activeInHierarchy) {
								var runtimeMat = GetOrCreateRuntimeMaterial(entry);
								if (runtimeMat != null) {
									runtimeMat.SetVector(InsertLampColor, (Vector4)_color.linear);
								}
							} else if (!WillInsertReplayOnReactivation(entry)) {
								EnsureCleanupHook(mr);
							}
						}
					}
					continue;
				}
				var hasBaseColor = sourceMaterial != null && sourceMaterial.HasProperty(BaseColor);
				var hasColor = sourceMaterial != null && sourceMaterial.HasProperty(ColorProperty);
				var baseColor = hasBaseColor
					? sourceMaterial.GetColor(BaseColor)
					: hasColor ? sourceMaterial.GetColor(ColorProperty) : Color.white;
				_fauxBulbs.Add((mr, insert, baseColor, hasBaseColor, hasColor, mr.enabled));
			}
		}

		private Material GetOrCreateRuntimeMaterial(MaterialEntry entry, bool allowRefresh = true)
		{
			if (entry.Renderer == null) {
				return null;
			}
			var insertCanOwnClone = entry.Insert != null
				&& (entry.Insert.isActiveAndEnabled || (entry.InsertLight != null && entry.InsertLight.isActiveAndEnabled));
			if (insertCanOwnClone && entry.Renderer is MeshRenderer meshRenderer) {
				if (entry.OwnedRuntimeMaterial != null) {
					ReleaseOwnedEntryMaterial(entry);
#if UNITY_EDITOR
					if (!HasAnyOwnedRuntimeMaterial) {
						InsertLightManager.UnregisterEditorParentLight(this);
					}
#endif
				}
				if (allowRefresh) {
					var currentSource = entry.Insert.SourceBodyMaterial;
					if (currentSource != null && currentSource != entry.SourceMaterial) {
						RefreshEntrySource(entry, currentSource);
					}
				}
				var prevInsertClone = entry.Insert.GetRuntimeBodyMaterialIfOwned();
				var insertRuntimeMat = entry.Insert.GetOrCreateRuntimeBodyMaterial(meshRenderer);
				if (insertRuntimeMat != null && insertRuntimeMat != prevInsertClone && entry.HasInsertLampLevel) {
					if (entry.InsertLight != null) {
						entry.InsertLight.RestoreRuntimeBulbOverrides(insertRuntimeMat, entry.SourceMaterial);
					}
					insertRuntimeMat.SetVector(InsertLampColor, (Vector4)_color.linear);
					insertRuntimeMat.SetFloat(InsertLampLevel, _materialLevel);
				}
				return insertRuntimeMat;
			}
			if (entry.OwnedRuntimeMaterial != null && entry.Renderer.sharedMaterial == entry.OwnedRuntimeMaterial) {
				InsertComponent.ClearAllPropertyBlocks(entry.Renderer, 1);
				return entry.OwnedRuntimeMaterial;
			}
			if (entry.OwnedRuntimeMaterial != null) {
				var old = entry.OwnedRuntimeMaterial;
				entry.OwnedRuntimeMaterial = null;
				_ownedCloneRegistry.Remove(old);
				if (Application.isPlaying) {
					Destroy(old);
				} else {
					DestroyImmediate(old);
				}
			}
			// Never allocate a brand-new fallback clone on an inactive GameObject (Unity will not
			// invoke OnDestroy on a never-activated GameObject); bind the activation hook instead so
			// first activation allocates and applies parent state immediately.
			if (!entry.Renderer.gameObject.activeInHierarchy) {
				EnsureCleanupHook(entry.Renderer);
				return null;
			}
			var rawSlot = entry.Renderer.sharedMaterial;
			if (rawSlot == null) {
				return null;
			}
			var source = UnwrapSourceMaterial(rawSlot);
			if (allowRefresh && source != entry.SourceMaterial) {
				RefreshEntrySource(entry, source);
			}
			var trackedSource = entry.SourceMaterial != null ? entry.SourceMaterial : source;
			entry.OwnedRuntimeMaterial = new Material(source) {
				name = source.name + " (Runtime)",
				hideFlags = HideFlags.DontSave,
			};
			_ownedCloneRegistry[entry.OwnedRuntimeMaterial] = (this, entry.Renderer, trackedSource);
			if (entry.HasInsertLampLevel) {
				if (entry.InsertLight != null) {
					entry.InsertLight.RestoreRuntimeBulbOverrides(entry.OwnedRuntimeMaterial, trackedSource);
				}
				entry.OwnedRuntimeMaterial.SetVector(InsertLampColor, (Vector4)_color.linear);
				entry.OwnedRuntimeMaterial.SetFloat(InsertLampLevel, _materialLevel);
			}
			EnsureCleanupHook(entry.Renderer);
#if UNITY_EDITOR
			entry.SourceDirtyCount = UnityEditor.EditorUtility.GetDirtyCount(trackedSource);
			entry.SourceAssetPath = UnityEditor.AssetDatabase.GetAssetPath(trackedSource);
			entry.SourcePathRevision = InsertLightManager.GetMaterialPathRevision(entry.SourceAssetPath);
			InsertLightManager.RegisterEditorParentLight(this);
#endif
			entry.Renderer.sharedMaterial = entry.OwnedRuntimeMaterial;
			InsertComponent.ClearAllPropertyBlocks(entry.Renderer, 1);
			return entry.OwnedRuntimeMaterial;
		}

		private void EnsureCleanupHook(Renderer renderer)
		{
			if (!Application.isPlaying || renderer == null || renderer.gameObject == gameObject) {
				return;
			}
			if (!renderer.TryGetComponent<RuntimeMaterialCleanup>(out var cleanup)) {
				cleanup = renderer.gameObject.AddComponent<RuntimeMaterialCleanup>();
				cleanup.hideFlags = HideFlags.HideInInspector | HideFlags.DontSave;
			}
			cleanup.Bind(this, renderer);
		}

		internal void DetachChildRenderer(Renderer renderer)
		{
			for (var i = _materials.Count - 1; i >= 0; i--) {
				var entry = _materials[i];
				var isDestroyed = !entry.Renderer;
				if (isDestroyed || (!ReferenceEquals(renderer, null) && ReferenceEquals(entry.Renderer, renderer))) {
					ReleaseOwnedEntryMaterial(entry);
					if (!isDestroyed && entry.Insert != null && entry.Insert.HasRuntimeBodyMaterial) {
						if (!entry.HasInsertLampLevel) {
							entry.Insert.ResetRuntimeBodyToSource();
						} else if (entry.InsertLight == null || !entry.InsertLight.isActiveAndEnabled) {
							entry.Insert.ResetRuntimeHybridLampStateToSource(InsertLampLevel, InsertLampColor);
						}
					}
					_materials.RemoveAt(i);
				}
			}
			for (var i = _fauxBulbs.Count - 1; i >= 0; i--) {
				var fauxRenderer = _fauxBulbs[i].renderer;
				var isDestroyed = !fauxRenderer;
				if (isDestroyed || (!ReferenceEquals(renderer, null) && ReferenceEquals(fauxRenderer, renderer))) {
					if (!isDestroyed) {
						fauxRenderer.enabled = _fauxBulbs[i].initialEnabled;
						InsertComponent.ClearAllPropertyBlocks(fauxRenderer, 1);
					}
					_fauxBulbs.RemoveAt(i);
				}
			}
#if UNITY_EDITOR
			if (!HasAnyOwnedRuntimeMaterial) {
				InsertLightManager.UnregisterEditorParentLight(this);
			}
#endif
		}

		internal void SyncParentStateForInsertLight(InsertLightComponent light, Renderer renderer)
		{
			if (!IsRuntimePlaying || !_awoken || light == null || renderer == null || light.IsControlledByApi) {
				return;
			}
			MaterialEntry entry = null;
			for (var i = 0; i < _materials.Count; i++) {
				if (_materials[i].Renderer == renderer) {
					entry = _materials[i];
					break;
				}
			}
			if (entry == null && renderer is MeshRenderer mr) {
				entry = TryRegisterRendererEntry(mr);
			}
			if (entry != null) {
				RefreshEntryIfMaterialChanged(entry);
				if (entry.HasInsertLampLevel) {
					light.RecordParentColor(_color);
					light.RecordParentLevel(_materialLevel);
				}
			}
		}

		private static bool WillInsertReplayOnReactivation(MaterialEntry entry)
			=> entry.Insert != null && (entry.Insert.enabled || (entry.InsertLight != null && entry.InsertLight.enabled));

		internal void ReleaseOwnedRuntimeMaterialForRenderer(Renderer renderer)
		{
			for (var i = _materials.Count - 1; i >= 0; i--) {
				var entry = _materials[i];
				var isDestroyed = !entry.Renderer;
				if (isDestroyed || (!ReferenceEquals(renderer, null) && ReferenceEquals(entry.Renderer, renderer))) {
					ReleaseOwnedEntryMaterial(entry);
					if (isDestroyed) {
						_materials.RemoveAt(i);
					}
				}
			}
#if UNITY_EDITOR
			if (!HasAnyOwnedRuntimeMaterial) {
				InsertLightManager.UnregisterEditorParentLight(this);
			}
#endif
		}

		private static void ReleaseOwnedEntryMaterial(MaterialEntry entry)
		{
			if (entry.OwnedRuntimeMaterial == null) {
				return;
			}
			var owned = entry.OwnedRuntimeMaterial;
			entry.OwnedRuntimeMaterial = null;
			_ownedCloneRegistry.Remove(owned);
			if (entry.Renderer != null && entry.Renderer.sharedMaterial == owned) {
				entry.Renderer.sharedMaterial = entry.SourceMaterial;
			}
			if (Application.isPlaying) {
				Destroy(owned);
			} else {
				DestroyImmediate(owned);
			}
		}

		private void RefreshEntryIfMaterialChanged(MaterialEntry entry)
		{
			if (entry.Renderer == null) {
				return;
			}
			var current = entry.Renderer.sharedMaterial;
			if (entry.OwnedRuntimeMaterial != null) {
				if (current == entry.OwnedRuntimeMaterial) {
					return;
				}
				// Slot 0 was displaced externally (e.g. swapped to a non-emissive material or null);
				// dispose the old clone before callers filter on emission.
				ReleaseOwnedEntryMaterial(entry);
#if UNITY_EDITOR
				if (!HasAnyOwnedRuntimeMaterial) {
					InsertLightManager.UnregisterEditorParentLight(this);
				}
#endif
			}
			if (entry.Insert != null) {
				if (IsRuntimePlaying && entry.Insert.HasRuntimeBodyMaterial && current != entry.Insert.GetRuntimeBodyMaterialIfOwned()) {
					entry.Insert.SyncExternalBodySlotSwap(current);
				}
				var currentSource = entry.Insert.SourceBodyMaterial;
				if (currentSource != entry.SourceMaterial) {
					RefreshEntrySource(entry, currentSource);
				}
				return;
			}
			var unwrapped = UnwrapSourceMaterial(current);
			if (IsRuntimePlaying && current != null && unwrapped != null && unwrapped != current) {
				entry.Renderer.sharedMaterial = unwrapped;
			}
			if (unwrapped != entry.SourceMaterial) {
				RefreshEntrySource(entry, unwrapped);
			}
		}

		private MaterialEntry TryRegisterRendererEntry(MeshRenderer mr)
		{
			if (mr == null) {
				return null;
			}
			mr.TryGetComponent<InsertLightComponent>(out var insertLight);
			if (insertLight != null && insertLight.IsControlledByApi) {
				return null;
			}
			mr.TryGetComponent<InsertComponent>(out var insert);
			var sourceMaterial = insert != null && insert.SourceBodyMaterial != null
				? insert.SourceBodyMaterial
				: UnwrapSourceMaterial(mr.sharedMaterial);
			if (IsRuntimePlaying && insert == null && mr.sharedMaterial != null && sourceMaterial != null && sourceMaterial != mr.sharedMaterial) {
				mr.sharedMaterial = sourceMaterial;
			}
			var emissiveIntensity = sourceMaterial != null
				? RenderPipeline.Current.MaterialConverter.GetEmissiveIntensity(sourceMaterial)
				: 0f;
			var hasInsertLampLevel = sourceMaterial != null && sourceMaterial.HasProperty(InsertLampLevel);
			if (emissiveIntensity <= 0f && !hasInsertLampLevel && insert == null && insertLight == null) {
				return null;
			}
			var entry = new MaterialEntry {
				Renderer = mr,
				SourceMaterial = sourceMaterial,
				Intensity = emissiveIntensity,
				Insert = insert,
				InsertLight = insertLight,
				HasInsertLampLevel = hasInsertLampLevel,
			};
			_materials.Add(entry);
			_hasLights = true;
			if (sourceMaterial != null) {
				RefreshEntrySource(entry, sourceMaterial);
			}
			return entry;
		}

		internal void ReapplyToRenderer(Renderer renderer, bool forceRefreshSource = false)
		{
			if (!IsRuntimePlaying || !_awoken || renderer == null) {
				return;
			}
			MaterialEntry entry = null;
			for (var i = 0; i < _materials.Count; i++) {
				if (_materials[i].Renderer == renderer) {
					entry = _materials[i];
					break;
				}
			}
			if (entry == null && renderer is MeshRenderer mr) {
				entry = TryRegisterRendererEntry(mr);
			}
			if (entry != null) {
				if (forceRefreshSource) {
					var rawCurrent = entry.Renderer.sharedMaterial;
					if (entry.Insert != null && entry.Insert.HasRuntimeBodyMaterial && rawCurrent != entry.Insert.GetRuntimeBodyMaterialIfOwned()) {
						entry.Insert.SyncExternalBodySlotSwap(rawCurrent);
					}
					var currentSource = entry.OwnedRuntimeMaterial != null && rawCurrent == entry.OwnedRuntimeMaterial
						? entry.SourceMaterial
						: entry.Insert != null ? entry.Insert.SourceBodyMaterial : UnwrapSourceMaterial(rawCurrent);
					if (entry.Insert == null && rawCurrent != null && rawCurrent != entry.OwnedRuntimeMaterial && currentSource != null && currentSource != rawCurrent) {
						entry.Renderer.sharedMaterial = currentSource;
					}
					RefreshEntrySource(entry, currentSource);
				} else {
					RefreshEntryIfMaterialChanged(entry);
				}
				var inactiveAndWillReplay = !renderer.gameObject.activeInHierarchy && WillInsertReplayOnReactivation(entry);
				if (!inactiveAndWillReplay
					&& (entry.InsertLight == null || !entry.InsertLight.IsControlledByApi)
					&& (entry.HasInsertLampLevel || entry.Intensity > 0f)) {
					if (entry.InsertLight != null && entry.HasInsertLampLevel) {
						if (entry.InsertLight.isActiveAndEnabled) {
							entry.InsertLight.SetParentColor(_color);
							entry.InsertLight.SetParentLevel(_materialLevel);
							ApplyFauxBulbVisibilityForRenderer(renderer, _materialLevel);
							return;
						}
						entry.InsertLight.RecordParentColor(_color);
						entry.InsertLight.RecordParentLevel(_materialLevel);
					}
					if (entry.Insert != null || entry.HasInsertLampLevel) {
						var runtimeMat = GetOrCreateRuntimeMaterial(entry, allowRefresh: false);
						if (runtimeMat != null) {
							ApplyCurrentStateToRuntimeMaterial(entry, runtimeMat);
						}
					}
				}
			}
			ApplyFauxBulbVisibilityForRenderer(renderer, _materialLevel);
		}

		private void ApplyCurrentStateToRuntimeMaterial(MaterialEntry entry, Material runtimeMat)
		{
			if (entry.HasInsertLampLevel) {
				runtimeMat.SetVector(InsertLampColor, (Vector4)_color.linear);
				runtimeMat.SetFloat(InsertLampLevel, _materialLevel);
			} else if (_hasExplicitEmissiveColor) {
				RenderPipeline.Current.MaterialConverter.SetEmissiveColor(runtimeMat, _color * (entry.Intensity * _brightness));
			} else {
				RenderPipeline.Current.MaterialConverter.SetEmissiveIntensity(entry.SourceMaterial, runtimeMat, _materialLevel * entry.Intensity * _brightness);
			}
		}

#if UNITY_EDITOR
		internal bool HasAnyOwnedRuntimeMaterial {
			get {
				for (var i = 0; i < _materials.Count; i++) {
					if (_materials[i].OwnedRuntimeMaterial != null) {
						return true;
					}
				}
				return false;
			}
		}

		internal void SyncEditorOwnedRuntimeMaterialsIfDirty()
		{
			if (!IsRuntimePlaying) {
				return;
			}
			var anyRemaining = false;
			for (var i = _materials.Count - 1; i >= 0; i--) {
				var entry = _materials[i];
				if (entry.OwnedRuntimeMaterial == null) {
					continue;
				}
				if (!entry.Renderer || !entry.Renderer.transform.IsChildOf(transform)) {
					ReleaseOwnedEntryMaterial(entry);
					_materials.RemoveAt(i);
					continue;
				}
				if (entry.SourceMaterial == null || entry.Renderer.sharedMaterial != entry.OwnedRuntimeMaterial) {
					ReleaseOwnedEntryMaterial(entry);
					if (entry.Renderer.sharedMaterial != null) {
						ReapplyToRenderer(entry.Renderer, forceRefreshSource: true);
						if (entry.OwnedRuntimeMaterial != null) {
							anyRemaining = true;
						}
					}
					continue;
				}
				anyRemaining = true;
				var dirtyCount = UnityEditor.EditorUtility.GetDirtyCount(entry.SourceMaterial);
				var pathRevision = InsertLightManager.GetMaterialPathRevision(entry.SourceAssetPath);
				if (dirtyCount == entry.SourceDirtyCount && pathRevision == entry.SourcePathRevision) {
					continue;
				}
				entry.SourceDirtyCount = dirtyCount;
				entry.SourcePathRevision = pathRevision;
				if (entry.OwnedRuntimeMaterial.shader != entry.SourceMaterial.shader) {
					var old = entry.OwnedRuntimeMaterial;
					_ownedCloneRegistry.Remove(old);
					entry.OwnedRuntimeMaterial = new Material(entry.SourceMaterial) {
						name = entry.SourceMaterial.name + " (Runtime)",
						hideFlags = HideFlags.DontSave,
					};
					_ownedCloneRegistry[entry.OwnedRuntimeMaterial] = (this, entry.Renderer, entry.SourceMaterial);
					entry.Renderer.sharedMaterial = entry.OwnedRuntimeMaterial;
					InsertComponent.ClearAllPropertyBlocks(entry.Renderer, 1);
					Destroy(old);
				} else {
					entry.OwnedRuntimeMaterial.CopyPropertiesFromMaterial(entry.SourceMaterial);
				}
				RefreshEntrySource(entry, entry.SourceMaterial);
				if (entry.InsertLight != null && entry.HasInsertLampLevel) {
					entry.InsertLight.RestoreRuntimeBulbOverrides(entry.OwnedRuntimeMaterial, entry.SourceMaterial);
				}
				if (entry.InsertLight != null && entry.InsertLight.IsControlledByApi) {
					continue;
				}
				if (!entry.HasInsertLampLevel && entry.Intensity <= 0f) {
					continue;
				}
				ApplyCurrentStateToRuntimeMaterial(entry, entry.OwnedRuntimeMaterial);
				ApplyFauxBulbVisibilityForRenderer(entry.Renderer, _materialLevel);
			}
			if (!anyRemaining) {
				InsertLightManager.UnregisterEditorParentLight(this);
			}
		}
#endif

		private void RefreshEntrySource(MaterialEntry entry, Material source)
		{
			entry.SourceMaterial = source;
			entry.HasInsertLampLevel = source != null && source.HasProperty(InsertLampLevel);
			var emissiveIntensity = source != null
				? RenderPipeline.Current.MaterialConverter.GetEmissiveIntensity(source)
				: 0f;
			entry.Intensity = emissiveIntensity;
			var shouldBeFauxBulb = emissiveIntensity > 0f
				&& !entry.HasInsertLampLevel
				&& source != null
				&& source.renderQueue <= (int)UnityEngine.Rendering.RenderQueue.GeometryLast;
			var fauxIndex = -1;
			for (var i = 0; i < _fauxBulbs.Count; i++) {
				if (_fauxBulbs[i].renderer == entry.Renderer) {
					fauxIndex = i;
					break;
				}
			}
			if (!shouldBeFauxBulb) {
				if (fauxIndex >= 0) {
					var initialEnabled = _fauxBulbs[fauxIndex].initialEnabled;
					_fauxBulbs.RemoveAt(fauxIndex);
					if (entry.Renderer != null) {
						entry.Renderer.enabled = initialEnabled;
						InsertComponent.ClearAllPropertyBlocks(entry.Renderer, 1);
					}
				}
			} else {
				var hasBaseColor = source.HasProperty(BaseColor);
				var hasColor = source.HasProperty(ColorProperty);
				var baseColor = hasBaseColor
					? source.GetColor(BaseColor)
					: hasColor ? source.GetColor(ColorProperty) : Color.white;
				var initialEnabled = fauxIndex >= 0 ? _fauxBulbs[fauxIndex].initialEnabled : (entry.Renderer != null && entry.Renderer.enabled);
				var fauxEntry = (entry.Renderer, entry.Insert, baseColor, hasBaseColor, hasColor, initialEnabled);
				if (fauxIndex >= 0) {
					_fauxBulbs[fauxIndex] = fauxEntry;
				} else {
					_fauxBulbs.Add(fauxEntry);
				}
			}
		}

		internal void ReleaseOwnedRuntimeMaterials()
		{
			for (var i = 0; i < _materials.Count; i++) {
				ReleaseOwnedEntryMaterial(_materials[i]);
			}
#if UNITY_EDITOR
			InsertLightManager.UnregisterEditorParentLight(this);
#endif
		}

		private void OnDestroy()
		{
			ReleaseOwnedRuntimeMaterials();
		}

		private void Update()
		{
			if (_blinking || _value == _newValue) {
				return;
			}
			var durationSeconds = _newValueAt - _oldValueAt;
			var position = durationSeconds == 0
				? 1
				: (Time.fixedTime - _oldValueAt) / durationSeconds;
			_value = position >= 1  // done?
				? _newValue
				: math.lerp(_oldValue, _newValue, position);
			SetLightIntensity(_value);
			SetMaterialIntensity(_value);
		}

		public void FadeTo(float value)
		{
			if (!_hasLights) {
				return;
			}
			StopBlinking();
			if (FadeEnabled) {
				_oldValue = _value;
				_oldValueAt = Time.fixedTime;
				_newValue = value;
				_newValueAt = Time.fixedTime + (_value < value
					? FadeSpeedUp * (1 - _value)
					: FadeSpeedDown * _value);

			} else {
				_newValue = value;
				_value = value;
				SetLightIntensity(value);
				SetMaterialIntensity(value);
			}
		}

		public void StartBlinking(float blinkIntensity)
		{
			if (!_hasLights) {
				return;
			}
			StopAllCoroutines();
			_blinking = true;
			_blinkIntensity = blinkIntensity;
			StartCoroutine(nameof(Blink), blinkIntensity);
		}

		private void OnEnable()
		{
			// deactivating the object stopped the blink coroutine, but the lamp is still blinking; starting over also stops one
			// that kept running while only the component was disabled
			if (_blinking) {
				StartBlinking(_blinkIntensity);
			}
		}

		private void StopBlinking()
		{
			if (!_blinking) {
				return;
			}
			StopAllCoroutines();
			_blinking = false;
		}

		private IEnumerator Blink(float blinkIntensity)
		{
			// parse blink sequence
			var blinkInterval = BlinkInterval == 0 ? 1000 : BlinkInterval;
			var blinkPattern = BlinkPattern.Trim().Length < 2 ? "10" : BlinkPattern.Trim();
			var sequence = blinkPattern.ToCharArray().Select(c => c == '1').ToArray();

			// step time is stored in ms but we need seconds
			var stepTime = blinkInterval / 1000f;

			while (true) {
				foreach (var on in sequence) {
					yield return Fade(on ? 1 * blinkIntensity : 0);
					var timeFading = on ? FadeSpeedUp : FadeSpeedDown;
					if (timeFading < stepTime) {
						yield return new WaitForSeconds(stepTime - timeFading);
					}
				}
			}
		}

		private IEnumerator Fade(float value)
		{
			var counter = 0f;
			var durationSeconds = _value < value
				? FadeSpeedUp * (1 - _value)
				: FadeSpeedDown * _value;

			if (durationSeconds == 0) {
				_value = value;
				SetLightIntensity(value);
				SetMaterialIntensity(value);

			} else {
				while (counter <= durationSeconds) {
					counter += Time.deltaTime;
					var position = counter / durationSeconds;
					var newValue = Mathf.Lerp(_value, value, position);
					yield return SetIntensity(newValue);
				}
			}
		}

		private IEnumerator SetIntensity(float value)
		{
			_value = value;
			SetLightIntensity(value);
			SetMaterialIntensity(value);
			yield return null;
		}

		private void SetLightIntensity(float value)
		{
			foreach (var (unityLight, intensity) in _lights) {
				if (value > 0) {
					unityLight.intensity = intensity * value * _brightness;
					unityLight.enabled = true;

				} else {
					unityLight.enabled = false;
				}
			}
		}

		private void SetMaterialIntensity(float value)
		{
			_materialLevel = value;
			_hasExplicitEmissiveColor = false;
			// In edit mode the runtime caches aren't initialized (Awake doesn't run), so collect
			// them on first use here too — mirrors SetFauxBulbVisibility. This lets a single
			// editor "on" restore a bulb's emissive instead of needing an off→on cycle.
			if (_materials.Count == 0 && !Application.isPlaying) {
				CollectFauxBulbs();
			}
			var runtimePlaying = IsRuntimePlaying;
#if UNITY_EDITOR
			var removedOwned = false;
#endif
			for (var i = _materials.Count - 1; i >= 0; i--) {
				var entry = _materials[i];
				if (!entry.Renderer || !entry.Renderer.transform.IsChildOf(transform)) {
					if (entry.OwnedRuntimeMaterial != null) {
						ReleaseOwnedEntryMaterial(entry);
#if UNITY_EDITOR
						removedOwned = true;
#endif
					}
					_materials.RemoveAt(i);
					continue;
				}
				RefreshEntryIfMaterialChanged(entry);
				if (entry.InsertLight != null && entry.InsertLight.IsControlledByApi) { continue; }
				if (!entry.HasInsertLampLevel && entry.Intensity <= 0f) { continue; }
				if (runtimePlaying && WillInsertReplayOnReactivation(entry) && !entry.Renderer.gameObject.activeInHierarchy) {
					if (entry.InsertLight != null && entry.HasInsertLampLevel) {
						entry.InsertLight.RecordParentLevel(value);
					}
					continue;
				}
				if (runtimePlaying && entry.InsertLight != null && entry.HasInsertLampLevel) {
					if (entry.InsertLight.isActiveAndEnabled) {
						entry.InsertLight.SetParentLevel(value);
						continue;
					}
					entry.InsertLight.RecordParentLevel(value);
				}
				if (runtimePlaying && (entry.Insert != null || entry.HasInsertLampLevel)) {
					var runtimeMat = GetOrCreateRuntimeMaterial(entry);
					if (runtimeMat != null) {
						if (entry.HasInsertLampLevel) {
							runtimeMat.SetVector(InsertLampColor, (Vector4)_color.linear);
							runtimeMat.SetFloat(InsertLampLevel, value);
						} else {
							RenderPipeline.Current.MaterialConverter.SetEmissiveIntensity(entry.SourceMaterial, runtimeMat, value * entry.Intensity * _brightness);
						}
					}
					continue;
				}
				GetLampPropertyBlock(entry.Renderer, entry.Insert != null, _propBlock);
				if (entry.HasInsertLampLevel) {
					// Expose the current ROM intensity in the Insert Light inspector,
					// and keep editor lamp previews in sync with its next update.
					if (entry.InsertLight != null) {
						entry.InsertLight.Intensity = math.saturate(value);
					}
					_propBlock.SetFloat(InsertLampLevel, value);
				} else {
					RenderPipeline.Current.MaterialConverter.SetEmissiveIntensity(entry.SourceMaterial, _propBlock, value * entry.Intensity * _brightness);
				}
				SetLampPropertyBlock(entry.Renderer, entry.Insert != null, _propBlock);
			}
#if UNITY_EDITOR
			if (removedOwned && !HasAnyOwnedRuntimeMaterial) {
				InsertLightManager.UnregisterEditorParentLight(this);
			}
#endif
			SetFauxBulbVisibility(value);
		}

		private static readonly int InsertLampLevel = Shader.PropertyToID("_InsertLampLevel");
		private static readonly int InsertLampColor = Shader.PropertyToID("_InsertLampColor");

		// A generated insert's second material is its cover, not another lamp surface.
		private static void GetLampPropertyBlock(Renderer renderer, bool isInsert, MaterialPropertyBlock block)
		{
			if (isInsert) { renderer.GetPropertyBlock(block, 0); }
			else { renderer.GetPropertyBlock(block); }
		}

		private static void SetLampPropertyBlock(Renderer renderer, bool isInsert, MaterialPropertyBlock block)
		{
			if (isInsert) { renderer.SetPropertyBlock(block, 0); }
			else { renderer.SetPropertyBlock(block); }
		}

		private void SetFauxBulbVisibility(float value)
		{
			var runtimePlaying = IsRuntimePlaying;
			if (_fauxBulbs.Count == 0 && _materials.Count == 0 && !runtimePlaying) {
				CollectFauxBulbs();
			}

			if (_fauxBulbs.Count == 0) {
				return;
			}

			var clampedValue = Mathf.Clamp01(value);
			for (var i = _fauxBulbs.Count - 1; i >= 0; i--) {
				var fauxRenderer = _fauxBulbs[i].renderer;
				if (!fauxRenderer) {
					_fauxBulbs.RemoveAt(i);
					continue;
				}
				if (!fauxRenderer.transform.IsChildOf(transform)) {
					fauxRenderer.enabled = _fauxBulbs[i].initialEnabled;
					InsertComponent.ClearAllPropertyBlocks(fauxRenderer, 1);
					_fauxBulbs.RemoveAt(i);
					continue;
				}
				ApplyFauxBulbVisibilityEntry(_fauxBulbs[i], clampedValue, runtimePlaying);
			}
		}

		private void ApplyFauxBulbVisibilityForRenderer(Renderer targetRenderer, float value)
		{
			if (_fauxBulbs.Count == 0 || targetRenderer == null) {
				return;
			}
			var runtimePlaying = IsRuntimePlaying;
			var clampedValue = Mathf.Clamp01(value);
			for (var i = 0; i < _fauxBulbs.Count; i++) {
				if (_fauxBulbs[i].renderer == targetRenderer) {
					ApplyFauxBulbVisibilityEntry(_fauxBulbs[i], clampedValue, runtimePlaying);
					break;
				}
			}
		}

		private void ApplyFauxBulbVisibilityEntry((Renderer renderer, InsertComponent insert, Color baseColor, bool hasBaseColor, bool hasColor, bool initialEnabled) faux, float clampedValue, bool runtimePlaying)
		{
			var (renderer, insert, baseColor, hasBaseColor, hasColor, _) = faux;
			if (!renderer) {
				return;
			}

			// outside of play mode, just toggle
			if (!runtimePlaying) {
				renderer.gameObject.SetActive(clampedValue > 0.001f);
				return;
			}

			renderer.enabled = clampedValue > 0.001f;

			var faded = new Color(
				baseColor.r * clampedValue,
				baseColor.g * clampedValue,
				baseColor.b * clampedValue,
				baseColor.a * clampedValue
			);
			if (insert != null && renderer is MeshRenderer meshRenderer) {
				MaterialEntry matchedEntry = null;
				for (var m = 0; m < _materials.Count; m++) {
					if (_materials[m].Renderer == renderer) {
						matchedEntry = _materials[m];
						break;
					}
				}
				if (!renderer.gameObject.activeInHierarchy && (matchedEntry == null || WillInsertReplayOnReactivation(matchedEntry))) {
					return;
				}
				var runtimeMat = matchedEntry != null
					? GetOrCreateRuntimeMaterial(matchedEntry, allowRefresh: false)
					: null;
				if (runtimeMat == null && insert.isActiveAndEnabled) {
					runtimeMat = insert.GetOrCreateRuntimeBodyMaterial(meshRenderer);
				}
				if (runtimeMat != null) {
					if (hasBaseColor) {
						runtimeMat.SetColor(BaseColor, ToMaterialColorForMpbParity(runtimeMat, BaseColorName, faded));
					}
					if (hasColor) {
						runtimeMat.SetColor(ColorProperty, ToMaterialColorForMpbParity(runtimeMat, ColorPropertyName, faded));
					}
				}
				return;
			}

			renderer.GetPropertyBlock(_propBlock);
			if (hasBaseColor) {
				_propBlock.SetColor(BaseColor, faded);
			}
			if (hasColor) {
				_propBlock.SetColor(ColorProperty, faded);
			}
			renderer.SetPropertyBlock(_propBlock);
		}

		private static Color ToMaterialColorForMpbParity(Material target, string propertyName, Color color)
		{
			if (QualitySettings.activeColorSpace != ColorSpace.Linear || target == null || target.shader == null) {
				return color;
			}
			var shader = target.shader;
			var index = shader.FindPropertyIndex(propertyName);
			if (index < 0) {
				return color.linear;
			}
			var flags = shader.GetPropertyFlags(index);
			if ((flags & UnityEngine.Rendering.ShaderPropertyFlags.Gamma) != 0) {
				return color;
			}
			var isOrdinaryColor = shader.GetPropertyType(index) == UnityEngine.Rendering.ShaderPropertyType.Color
				&& (flags & UnityEngine.Rendering.ShaderPropertyFlags.HDR) == 0;
			return isOrdinaryColor ? color : color.linear;
		}

		#endregion

		#region Conversion

		public override IEnumerable<MonoBehaviour> SetData(LightData data)
		{
			var updatedComponents = new List<MonoBehaviour> { this };

			// transforms
			var tf = transform;
			tf.localPosition = Physics.TranslateToWorld(data.Center.X, data.Center.Y, 0);
			tf.localScale = Physics.ScaleInvVector;
			tf.localRotation = Quaternion.Euler(new Vector3(-90, 0, 0));
			BulbSize = data.MeshRadius;

			// logical params
			State = (LampStatus)data.State;
			BlinkPattern = data.BlinkPattern;
			BlinkInterval = data.BlinkInterval;
			FadeSpeedUp = data.FadeSpeedUp;
			FadeSpeedDown = data.FadeSpeedDown;

			// insert mesh
			var insertMeshComponent = GetComponentInChildren<LightInsertMeshComponent>();
			if (insertMeshComponent) {
				insertMeshComponent.DragPoints = data.DragPoints;
			}

			// physical params
			var unityLight = GetComponentInChildren<Light>(true);
			if (unityLight) {
				RenderPipeline.Current.LightConverter.UpdateLight(unityLight, data, insertMeshComponent);
			}

			return updatedComponents;
		}


		public override IEnumerable<MonoBehaviour> SetReferencedData(LightData data, Table table, IMaterialProvider materialProvider, ITextureProvider textureProvider, Dictionary<string, IMainComponent> components)
		{
			// surface
			ParentToSurface(data.Surface, data.Center, components);

			// visibility
			if (!data.ShowBulbMesh) {
				foreach (var mf in GetComponentsInChildren<MeshFilter>()) {
					if (!mf.sharedMesh) {
						continue;
					}
					switch (mf.sharedMesh.name) {
						case BulbMeshName:
						case SocketMeshName:
							mf.gameObject.SetActive(false);
							break;
					}
				}
			}

			// insert mesh
			var insertMeshComponent = GetComponentInChildren<LightInsertMeshComponent>();
			if (insertMeshComponent) {
				if (!data.ShowBulbMesh && string.Equals(data.OffImage, table.Data.Image, StringComparison.OrdinalIgnoreCase)) {
					insertMeshComponent.CreateMesh(data, table, textureProvider, materialProvider);
				} else {
					insertMeshComponent.gameObject.SetActive(false);
				}
			}

			return Array.Empty<MonoBehaviour>();
		}

		public override LightData CopyDataTo(LightData data, string[] materialNames, string[] textureNames, bool forExport)
		{
			var pos = (Vector3)transform.localPosition.TranslateToVpx();

			// name and position
			data.Name = name;
			data.Center = pos.ToVertex2Dxy();
			data.MeshRadius = BulbSize;

			// logical params
			data.State = (int)State;
			data.BlinkPattern = BlinkPattern;
			data.BlinkInterval = BlinkInterval;
			data.FadeSpeedUp = FadeSpeedUp;
			data.FadeSpeedDown = FadeSpeedDown;

			// insert mesh
			var insertMeshComponent = GetComponentInChildren<LightInsertMeshComponent>();
			if (insertMeshComponent) {
				data.DragPoints = insertMeshComponent.DragPoints;
			}

			// visibility
			data.ShowBulbMesh = false;
			foreach (var mf in GetComponentsInChildren<MeshFilter>(true)) {
				if (!mf.sharedMesh) {
					continue;
				}

				switch (mf.sharedMesh.name) {
					case BulbMeshName:
					case SocketMeshName:
						data.ShowBulbMesh = data.ShowBulbMesh || mf.gameObject.activeInHierarchy;
						break;
				}
			}

			return data;
		}

		public override void CopyFromObject(GameObject go)
		{
			var srcMainComp = go.GetComponent<LightComponent>();
			if (srcMainComp) {
				BulbSize = srcMainComp.BulbSize;
				State = srcMainComp.State;
				BlinkPattern = srcMainComp.BlinkPattern;
				BlinkInterval = srcMainComp.BlinkInterval;
				FadeSpeedUp = srcMainComp.FadeSpeedUp;
				FadeSpeedDown = srcMainComp.FadeSpeedDown;
			}
		}

		#endregion
	}
}
