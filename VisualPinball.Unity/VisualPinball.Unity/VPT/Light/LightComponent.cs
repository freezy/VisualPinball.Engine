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
using System.Runtime.CompilerServices;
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

		private static readonly int BaseColor = Shader.PropertyToID("_BaseColor");
		private static readonly int ColorProperty = Shader.PropertyToID("_Color");
		private static readonly int EmissiveColorProperty = Shader.PropertyToID("_EmissiveColor");
		private static readonly int EmissionColorProperty = Shader.PropertyToID("_EmissionColor");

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

		private const byte WroteInsertLamp = 1 << 0;
		private const byte WroteEmission = 1 << 1;
		private const byte WroteBaseColor = 1 << 2;
		private const byte WroteColor = 1 << 3;
		private const byte AllWroteMask = WroteInsertLamp | WroteEmission | WroteBaseColor | WroteColor;

		// Keyed weakly by Renderer so slot override tracking survives reparenting between lamps
		// without preventing GC of destroyed renderers.
		private static readonly ConditionalWeakTable<Renderer, byte[]> _rendererSlotMasks = new();

		private static byte GetSlotAppliedMask(Renderer renderer, int slotIndex)
		{
			if (renderer == null || slotIndex < 0 || !_rendererSlotMasks.TryGetValue(renderer, out var masks) || slotIndex >= masks.Length) {
				return 0;
			}
			return masks[slotIndex];
		}

		private static void MarkSlotApplied(Renderer renderer, int slotIndex, byte bits)
		{
			if (renderer == null || slotIndex < 0 || bits == 0) {
				return;
			}
			if (!_rendererSlotMasks.TryGetValue(renderer, out var masks) || slotIndex >= masks.Length) {
				var resized = new byte[math.max(slotIndex + 1, 2)];
				if (masks != null) {
					Array.Copy(masks, resized, masks.Length);
					_rendererSlotMasks.Remove(renderer);
				}
				masks = resized;
				_rendererSlotMasks.Add(renderer, masks);
			}
			masks[slotIndex] |= bits;
		}

		private static void ClearSlotAppliedMask(Renderer renderer, int slotIndex)
		{
			if (renderer != null && slotIndex >= 0 && _rendererSlotMasks.TryGetValue(renderer, out var masks) && slotIndex < masks.Length) {
				masks[slotIndex] = 0;
			}
		}

		private sealed class MaterialEntry
		{
			public Renderer Renderer;
			public int SlotIndex;
			public bool UseSlotBlock;
			public Material CachedMaterial;
#if UNITY_EDITOR
			public int CachedDirtyCount = -1;
#endif
			public float Intensity;
			public InsertComponent Insert;
			public InsertLightComponent InsertLight;
			public bool HasInsertLampLevel;
			public bool IsFauxBulb;
			public bool CanHideRenderer;
			public bool InitialEnabled;
			public Color BaseColor;
			public bool HasBaseColor;
			public bool HasColor;
		}

		private bool IsRuntimePlaying => Application.IsPlaying(gameObject);
		private Color _color;
		private bool _hasExplicitEmissiveColor;
		private float _brightness = 1f;
		private bool _hasLights;
		private bool _awoken;
		private readonly List<(Light, float)> _lights = new();
		private readonly List<MaterialEntry> _materials = new();
		private readonly List<Material> _slotMaterials = new();
		private MaterialPropertyBlock _propBlock;

		private bool OwnsRenderer(Renderer renderer)
			=> renderer != null && renderer.GetComponentInParent<LightComponent>(true) == this;

		private Material GetSlotMaterial(Renderer renderer, int slotIndex)
		{
			if (renderer == null || slotIndex < 0) {
				return null;
			}
			if (slotIndex == 0) {
				return renderer.sharedMaterial;
			}
			renderer.GetSharedMaterials(_slotMaterials);
			var mat = slotIndex < _slotMaterials.Count ? _slotMaterials[slotIndex] : null;
			_slotMaterials.Clear();
			return mat;
		}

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
				for (var i = _materials.Count - 1; i >= 0; i--) {
					var entry = _materials[i];
					if (!OwnsRenderer(entry.Renderer)) {
						RestoreDetachedVisibilityIfUnowned(entry);
						_materials.RemoveAt(i);
						continue;
					}
					RefreshEntryIfMaterialChanged(entry);
					if (entry.InsertLight != null && entry.InsertLight.IsControlledByApi) { continue; }
					if (!entry.HasInsertLampLevel && entry.Intensity <= 0f) { continue; }
					if (runtimePlaying && entry.SlotIndex == 0 && entry.InsertLight != null && entry.HasInsertLampLevel) {
						if (entry.InsertLight.isActiveAndEnabled) {
							entry.InsertLight.SetParentColor(value);
							continue;
						}
						entry.InsertLight.RecordParentColor(value);
					}
					GetLampPropertyBlock(entry.Renderer, entry.UseSlotBlock, entry.SlotIndex, _propBlock);
					if (entry.HasInsertLampLevel) {
						if (entry.SlotIndex == 0 && entry.InsertLight != null) {
							entry.InsertLight.Color = value;
						}
						// Keep RGB and level independent: colour events while off must
						// stay dark, and subsequent fades must retain the latest colour.
						_propBlock.SetVector(InsertLampColor, (Vector4)value.linear);
						MarkSlotApplied(entry.Renderer, entry.SlotIndex, WroteInsertLamp);
					} else {
						RenderPipeline.Current.MaterialConverter.SetEmissiveColor(_propBlock, value * (entry.Intensity * _brightness));
						MarkSlotApplied(entry.Renderer, entry.SlotIndex, WroteEmission);
					}
					SetLampPropertyBlock(entry.Renderer, entry.UseSlotBlock, entry.SlotIndex, _propBlock);
				}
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
			_lights.Clear();
			_materials.Clear();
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

			_hasLights = _lights.Count > 0 || _materials.Count > 0;
			_awoken = true;
		}

		private void CollectFauxBulbs()
		{
			_propBlock = new MaterialPropertyBlock(); // this is just something we can recycle
			var runtimePlaying = IsRuntimePlaying;
			foreach (var mr in GetComponentsInChildren<MeshRenderer>(true)) {
				if (!OwnsRenderer(mr)) { continue; }
				mr.TryGetComponent<InsertLightComponent>(out var insertLight);
				if (insertLight != null && insertLight.IsControlledByApi) { continue; }
				mr.TryGetComponent<InsertComponent>(out var insert);
				mr.GetSharedMaterials(_slotMaterials);
				var rawCount = _slotMaterials.Count;
				var slotCount = insert != null ? math.min(1, rawCount) : rawCount;
				if (slotCount == 0 && (insert != null || insertLight != null)) {
					slotCount = 1;
				}
				var useSlotBlock = insert != null || rawCount > 1;
				var initialEnabled = mr.enabled;
				var anyQualifyingSlot = insert != null || insertLight != null;
				if (!anyQualifyingSlot) {
					for (var s = 0; s < slotCount; s++) {
						var mat = s < rawCount ? _slotMaterials[s] : null;
						if (mat != null && (mat.HasProperty(InsertLampLevel) || RenderPipeline.Current.MaterialConverter.GetEmissiveIntensity(mat) > 0f)) {
							anyQualifyingSlot = true;
							break;
						}
					}
				}
				if (!anyQualifyingSlot) {
					_slotMaterials.Clear();
					continue;
				}
				var firstIndex = _materials.Count;
				var hasAnyNonNull = false;
				var allNonNullAreFaux = true;
				for (var s = 0; s < slotCount; s++) {
					var material = s < rawCount ? _slotMaterials[s] : null;
					var emissiveIntensity = material != null
						? RenderPipeline.Current.MaterialConverter.GetEmissiveIntensity(material)
						: 0f;
					var hasInsertLampLevel = material != null && material.HasProperty(InsertLampLevel);
					var isFauxBulb = IsOpaqueFauxBulb(material, emissiveIntensity, hasInsertLampLevel);
					if (material != null) {
						hasAnyNonNull = true;
						if (!isFauxBulb) {
							allNonNullAreFaux = false;
						}
					}
					var entry = new MaterialEntry {
						Renderer = mr,
						SlotIndex = s,
						UseSlotBlock = useSlotBlock,
						Insert = s == 0 ? insert : null,
						InsertLight = s == 0 ? insertLight : null,
						InitialEnabled = initialEnabled,
					};
					ApplyMaterialMetadata(entry, material, emissiveIntensity, hasInsertLampLevel, isFauxBulb);
					_materials.Add(entry);
					ReconcileRetainedOverrides(mr, s, useSlotBlock, material, _propBlock);

					if (runtimePlaying && hasInsertLampLevel) {
						if (s == 0 && insertLight != null && insertLight.isActiveAndEnabled) {
							insertLight.SetParentColor(_color);
						} else {
							if (s == 0 && insertLight != null) {
								insertLight.RecordParentColor(_color);
							}
							GetLampPropertyBlock(mr, useSlotBlock, s, _propBlock);
							_propBlock.SetVector(InsertLampColor, (Vector4)_color.linear);
							SetLampPropertyBlock(mr, useSlotBlock, s, _propBlock);
							MarkSlotApplied(mr, s, WroteInsertLamp);
						}
					}
				}
				_slotMaterials.Clear();
				var canHideRenderer = hasAnyNonNull && allNonNullAreFaux;
				for (var i = firstIndex; i < _materials.Count; i++) {
					_materials[i].CanHideRenderer = canHideRenderer && _materials[i].IsFauxBulb;
				}
			}
		}

		private static bool IsOpaqueFauxBulb(Material material, float emissiveIntensity, bool hasInsertLampLevel)
			=> emissiveIntensity > 0f
				&& !hasInsertLampLevel
				&& material != null
				&& material.renderQueue <= (int)UnityEngine.Rendering.RenderQueue.GeometryLast;

		private static void ApplyMaterialMetadata(MaterialEntry entry, Material material, float emissiveIntensity, bool hasInsertLampLevel, bool isFauxBulb)
		{
			entry.CachedMaterial = material;
#if UNITY_EDITOR
			entry.CachedDirtyCount = material != null ? UnityEditor.EditorUtility.GetDirtyCount(material) : -1;
#endif
			entry.Intensity = emissiveIntensity;
			entry.HasInsertLampLevel = hasInsertLampLevel;
			entry.IsFauxBulb = isFauxBulb;
			if (isFauxBulb) {
				entry.HasBaseColor = material.HasProperty(BaseColor);
				entry.HasColor = material.HasProperty(ColorProperty);
				entry.BaseColor = entry.HasBaseColor
					? material.GetColor(BaseColor)
					: entry.HasColor ? material.GetColor(ColorProperty) : Color.white;
			} else {
				entry.HasBaseColor = false;
				entry.HasColor = false;
				entry.BaseColor = Color.white;
			}
		}

		private static void RestoreLampProperties(Renderer renderer, int slotIndex, bool useSlotBlock, Material restoreFrom, byte maskToRestore, MaterialPropertyBlock propBlock)
		{
			if (renderer == null || restoreFrom == null) {
				return;
			}
			var mask = (byte)(GetSlotAppliedMask(renderer, slotIndex) & maskToRestore);
			if (mask == 0) {
				return;
			}
			if (!renderer.HasPropertyBlock()) {
				ClearSlotAppliedMask(renderer, slotIndex);
				return;
			}
			propBlock ??= new MaterialPropertyBlock();
			GetLampPropertyBlock(renderer, useSlotBlock, slotIndex, propBlock);
			var wroteAny = false;
			// MaterialPropertyBlock has no per-property removal API, so keep the slot's mask bits
			// set as long as the block remains attached; subsequent material swaps, reparents, or edits
			// then keep syncing those previously overridden properties to the active material's values.
			if ((mask & WroteBaseColor) != 0 && restoreFrom.HasProperty(BaseColor)) {
				propBlock.SetColor(BaseColor, restoreFrom.GetColor(BaseColor));
				wroteAny = true;
			}
			if ((mask & WroteColor) != 0 && restoreFrom.HasProperty(ColorProperty)) {
				propBlock.SetColor(ColorProperty, restoreFrom.GetColor(ColorProperty));
				wroteAny = true;
			}
			if ((mask & WroteInsertLamp) != 0 && restoreFrom.HasProperty(InsertLampLevel)) {
				propBlock.SetFloat(InsertLampLevel, restoreFrom.GetFloat(InsertLampLevel));
				if (restoreFrom.HasProperty(InsertLampColor)) {
					propBlock.SetVector(InsertLampColor, restoreFrom.GetVector(InsertLampColor));
				}
				wroteAny = true;
			}
			if ((mask & WroteEmission) != 0) {
				if (restoreFrom.HasProperty(InsertLampLevel)) {
					if (restoreFrom.HasProperty(EmissiveColorProperty)) {
						propBlock.SetVector(EmissiveColorProperty, (Vector4)restoreFrom.GetColor(EmissiveColorProperty));
						wroteAny = true;
					}
					if (restoreFrom.HasProperty(EmissionColorProperty)) {
						propBlock.SetColor(EmissionColorProperty, restoreFrom.GetColor(EmissionColorProperty));
						wroteAny = true;
					}
				} else {
					var authoredIntensity = RenderPipeline.Current.MaterialConverter.GetEmissiveIntensity(restoreFrom);
					RenderPipeline.Current.MaterialConverter.SetEmissiveIntensity(restoreFrom, propBlock, authoredIntensity);
					wroteAny = true;
				}
			}
			if (wroteAny) {
				SetLampPropertyBlock(renderer, useSlotBlock, slotIndex, propBlock);
			}
		}

		internal static void ReconcileRetainedOverrides(Renderer renderer, int slotIndex, bool useSlotBlock, Material current, MaterialPropertyBlock propBlock = null, bool restoreAll = false)
		{
			if (renderer == null || current == null || GetSlotAppliedMask(renderer, slotIndex) == 0) {
				return;
			}
			if (restoreAll) {
				RestoreLampProperties(renderer, slotIndex, useSlotBlock, current, AllWroteMask, propBlock);
				return;
			}
			var emissiveIntensity = RenderPipeline.Current.MaterialConverter.GetEmissiveIntensity(current);
			var hasInsertLampLevel = current.HasProperty(InsertLampLevel);
			var isFauxBulb = IsOpaqueFauxBulb(current, emissiveIntensity, hasInsertLampLevel);
			if (!hasInsertLampLevel && emissiveIntensity <= 0f) {
				RestoreLampProperties(renderer, slotIndex, useSlotBlock, current, AllWroteMask, propBlock);
			} else if (hasInsertLampLevel) {
				RestoreLampProperties(renderer, slotIndex, useSlotBlock, current, WroteEmission | WroteBaseColor | WroteColor, propBlock);
			} else if (!isFauxBulb) {
				RestoreLampProperties(renderer, slotIndex, useSlotBlock, current, WroteBaseColor | WroteColor, propBlock);
			}
		}

		private void RestoreLampProperties(MaterialEntry entry, Material restoreFrom, byte maskToRestore = AllWroteMask)
		{
			_propBlock ??= new MaterialPropertyBlock();
			RestoreLampProperties(entry.Renderer, entry.SlotIndex, entry.UseSlotBlock, restoreFrom, maskToRestore, _propBlock);
		}

		private void RestoreDetachedVisibilityIfUnowned(MaterialEntry entry)
		{
			if (entry.Renderer != null && entry.Renderer.GetComponentInParent<LightComponent>(true) == null) {
				if (entry.CanHideRenderer) {
					entry.Renderer.enabled = entry.InitialEnabled;
				}
				if (!entry.HasInsertLampLevel || entry.InsertLight == null || !entry.InsertLight.isActiveAndEnabled) {
					RestoreLampProperties(entry, entry.CachedMaterial);
				}
			}
		}

		private bool RefreshEntryIfMaterialChanged(MaterialEntry entry)
		{
			if (entry.Renderer == null) {
				return false;
			}
			var current = GetSlotMaterial(entry.Renderer, entry.SlotIndex);
#if UNITY_EDITOR
			var currentDirtyCount = current != null ? UnityEditor.EditorUtility.GetDirtyCount(current) : -1;
			if (current == entry.CachedMaterial && currentDirtyCount == entry.CachedDirtyCount) {
				return false;
			}
#else
			if (current == entry.CachedMaterial) {
				return false;
			}
#endif
			var emissiveIntensity = current != null
				? RenderPipeline.Current.MaterialConverter.GetEmissiveIntensity(current)
				: 0f;
			var hasInsertLampLevel = current != null && current.HasProperty(InsertLampLevel);
			var isFauxBulb = IsOpaqueFauxBulb(current, emissiveIntensity, hasInsertLampLevel);
			ApplyMaterialMetadata(entry, current, emissiveIntensity, hasInsertLampLevel, isFauxBulb);
			if (!hasInsertLampLevel && emissiveIntensity <= 0f) {
				RestoreLampProperties(entry, current, AllWroteMask);
			} else if (hasInsertLampLevel) {
				// Restore any prior non-hybrid emission or faux-bulb base-color overrides so they do not darken/tint a hybrid shader.
				RestoreLampProperties(entry, current, WroteEmission | WroteBaseColor | WroteColor);
			} else if (!isFauxBulb) {
				RestoreLampProperties(entry, current, WroteBaseColor | WroteColor);
			}
			RecomputeCanHideForRenderer(entry.Renderer);
			return true;
		}

#if UNITY_EDITOR
		internal void RefreshMaterialStateForRenderer(Renderer renderer)
		{
			if (renderer == null) {
				return;
			}
			var changed = false;
			for (var i = 0; i < _materials.Count; i++) {
				if (_materials[i].Renderer == renderer && RefreshEntryIfMaterialChanged(_materials[i])) {
					changed = true;
				}
			}
			if (changed) {
				ReapplyToRenderer(renderer);
			}
		}
#endif

		private void RecomputeCanHideForRenderer(Renderer renderer)
		{
			if (renderer == null) {
				return;
			}
			renderer.TryGetComponent<InsertComponent>(out var insert);
			renderer.GetSharedMaterials(_slotMaterials);
			var rawCount = _slotMaterials.Count;
			var slotCount = insert != null ? math.min(1, rawCount) : rawCount;
			var hasAnyNonNull = false;
			var allNonNullAreFaux = true;
			for (var s = 0; s < slotCount; s++) {
				var mat = _slotMaterials[s];
				if (mat == null) {
					continue;
				}
				hasAnyNonNull = true;
				var intensity = RenderPipeline.Current.MaterialConverter.GetEmissiveIntensity(mat);
				var hasLampLevel = mat.HasProperty(InsertLampLevel);
				if (!IsOpaqueFauxBulb(mat, intensity, hasLampLevel)) {
					allNonNullAreFaux = false;
					break;
				}
			}
			_slotMaterials.Clear();

			var canHide = hasAnyNonNull && allNonNullAreFaux;
			var wasCanHide = false;
			var initialEnabled = renderer.enabled;
			for (var i = 0; i < _materials.Count; i++) {
				var item = _materials[i];
				if (item.Renderer != renderer) {
					continue;
				}
				if (item.CanHideRenderer) {
					wasCanHide = true;
					initialEnabled = item.InitialEnabled;
				}
				item.CanHideRenderer = canHide && item.IsFauxBulb;
			}
			if (wasCanHide && !canHide) {
				if (IsRuntimePlaying) {
					renderer.enabled = initialEnabled;
				} else {
					renderer.gameObject.SetActive(true);
				}
			}
		}

		internal void DetachRenderer(Renderer renderer)
		{
			if (ReferenceEquals(renderer, null)) {
				return;
			}
			for (var i = _materials.Count - 1; i >= 0; i--) {
				var entry = _materials[i];
				var isDestroyed = !entry.Renderer;
				if (isDestroyed || ReferenceEquals(entry.Renderer, renderer)) {
					if (!isDestroyed) {
						if (entry.CanHideRenderer) {
							entry.Renderer.enabled = entry.InitialEnabled;
						}
						if (!entry.HasInsertLampLevel || entry.InsertLight == null || !entry.InsertLight.isActiveAndEnabled) {
							RestoreLampProperties(entry, entry.CachedMaterial);
						}
					}
					_materials.RemoveAt(i);
				}
			}
		}

		internal void ReapplyToRenderer(Renderer renderer)
		{
			if (!IsRuntimePlaying || !_awoken || renderer == null || !OwnsRenderer(renderer)) {
				return;
			}
			var found = false;
			for (var i = 0; i < _materials.Count; i++) {
				if (_materials[i].Renderer == renderer) {
					found = true;
					break;
				}
			}
			if (!found && renderer is MeshRenderer mr) {
				mr.TryGetComponent<InsertLightComponent>(out var insertLight);
				if (insertLight != null && insertLight.IsControlledByApi) {
					return;
				}
				mr.TryGetComponent<InsertComponent>(out var insert);
				var material = mr.sharedMaterial;
				var emissiveIntensity = material != null ? RenderPipeline.Current.MaterialConverter.GetEmissiveIntensity(material) : 0f;
				var hasInsertLampLevel = material != null && material.HasProperty(InsertLampLevel);
				if (emissiveIntensity > 0f || hasInsertLampLevel || insert != null || insertLight != null) {
					var isFauxBulb = IsOpaqueFauxBulb(material, emissiveIntensity, hasInsertLampLevel);
					var entry = new MaterialEntry {
						Renderer = mr,
						SlotIndex = 0,
						UseSlotBlock = insert != null,
						Insert = insert,
						InsertLight = insertLight,
						InitialEnabled = mr.enabled,
						CanHideRenderer = isFauxBulb,
					};
					ApplyMaterialMetadata(entry, material, emissiveIntensity, hasInsertLampLevel, isFauxBulb);
					_materials.Add(entry);
					_propBlock ??= new MaterialPropertyBlock();
					ReconcileRetainedOverrides(mr, 0, insert != null, material, _propBlock);
					_hasLights = true;
					found = true;
				}
			}
			if (!found) {
				return;
			}
			_propBlock ??= new MaterialPropertyBlock();
			var clampedValue = Mathf.Clamp01(_materialLevel);
			for (var i = 0; i < _materials.Count; i++) {
				var entry = _materials[i];
				if (entry.Renderer != renderer) {
					continue;
				}
				RefreshEntryIfMaterialChanged(entry);
				if (entry.InsertLight != null && entry.InsertLight.IsControlledByApi) { continue; }
				if (!entry.HasInsertLampLevel && entry.Intensity <= 0f) { continue; }
				if (entry.SlotIndex == 0 && entry.InsertLight != null && entry.HasInsertLampLevel) {
					if (entry.InsertLight.isActiveAndEnabled) {
						entry.InsertLight.SetParentColor(_color);
						entry.InsertLight.SetParentLevel(_materialLevel);
						continue;
					}
					entry.InsertLight.RecordParentColor(_color);
					entry.InsertLight.RecordParentLevel(_materialLevel);
				}
				GetLampPropertyBlock(entry.Renderer, entry.UseSlotBlock, entry.SlotIndex, _propBlock);
				if (entry.HasInsertLampLevel) {
					_propBlock.SetVector(InsertLampColor, (Vector4)_color.linear);
					_propBlock.SetFloat(InsertLampLevel, _materialLevel);
					MarkSlotApplied(entry.Renderer, entry.SlotIndex, WroteInsertLamp);
				} else if (_hasExplicitEmissiveColor) {
					RenderPipeline.Current.MaterialConverter.SetEmissiveColor(_propBlock, _color * (entry.Intensity * _brightness));
					MarkSlotApplied(entry.Renderer, entry.SlotIndex, WroteEmission);
				} else {
					RenderPipeline.Current.MaterialConverter.SetEmissiveIntensity(entry.CachedMaterial, _propBlock, _materialLevel * entry.Intensity * _brightness);
					MarkSlotApplied(entry.Renderer, entry.SlotIndex, WroteEmission);
				}
				if (entry.IsFauxBulb) {
					if (entry.CanHideRenderer) {
						entry.Renderer.enabled = clampedValue > 0.001f;
					}
					var faded = new Color(
						entry.BaseColor.r * clampedValue,
						entry.BaseColor.g * clampedValue,
						entry.BaseColor.b * clampedValue,
						entry.BaseColor.a * clampedValue
					);
					if (entry.HasBaseColor) {
						_propBlock.SetColor(BaseColor, faded);
						MarkSlotApplied(entry.Renderer, entry.SlotIndex, WroteBaseColor);
					}
					if (entry.HasColor) {
						_propBlock.SetColor(ColorProperty, faded);
						MarkSlotApplied(entry.Renderer, entry.SlotIndex, WroteColor);
					}
				}
				SetLampPropertyBlock(entry.Renderer, entry.UseSlotBlock, entry.SlotIndex, _propBlock);
			}
		}

		internal void SyncParentStateForInsertLight(InsertLightComponent light, Renderer renderer)
		{
			if (!IsRuntimePlaying || !_awoken || light == null || renderer == null || light.IsControlledByApi || !OwnsRenderer(renderer)) {
				return;
			}
			MaterialEntry entry = null;
			for (var i = 0; i < _materials.Count; i++) {
				if (_materials[i].Renderer == renderer && _materials[i].SlotIndex == 0) {
					entry = _materials[i];
					break;
				}
			}
			if (entry == null) {
				renderer.TryGetComponent<InsertComponent>(out var insert);
				var material = renderer.sharedMaterial;
				var emissiveIntensity = material != null ? RenderPipeline.Current.MaterialConverter.GetEmissiveIntensity(material) : 0f;
				var hasInsertLampLevel = material != null && material.HasProperty(InsertLampLevel);
				var isFauxBulb = IsOpaqueFauxBulb(material, emissiveIntensity, hasInsertLampLevel);
				entry = new MaterialEntry {
					Renderer = renderer,
					SlotIndex = 0,
					UseSlotBlock = insert != null,
					Insert = insert,
					InsertLight = light,
					InitialEnabled = renderer.enabled,
					CanHideRenderer = isFauxBulb,
				};
				ApplyMaterialMetadata(entry, material, emissiveIntensity, hasInsertLampLevel, isFauxBulb);
				_materials.Add(entry);
				_propBlock ??= new MaterialPropertyBlock();
				ReconcileRetainedOverrides(renderer, 0, insert != null, material, _propBlock);
				_hasLights = true;
			} else {
				entry.InsertLight = light;
				RefreshEntryIfMaterialChanged(entry);
			}
			if (entry.HasInsertLampLevel) {
				light.RecordParentColor(_color);
				light.RecordParentLevel(_materialLevel);
			}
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
			// them on first use here. This lets a single editor "on" restore a bulb's emissive
			// instead of needing an off→on cycle.
			if (_materials.Count == 0 && !Application.isPlaying) {
				CollectFauxBulbs();
			}
			var runtimePlaying = IsRuntimePlaying;
			var clampedValue = Mathf.Clamp01(value);
			for (var i = _materials.Count - 1; i >= 0; i--) {
				var entry = _materials[i];
				if (!OwnsRenderer(entry.Renderer)) {
					RestoreDetachedVisibilityIfUnowned(entry);
					_materials.RemoveAt(i);
					continue;
				}
				RefreshEntryIfMaterialChanged(entry);
				if (entry.InsertLight != null && entry.InsertLight.IsControlledByApi) { continue; }
				if (!entry.HasInsertLampLevel && entry.Intensity <= 0f) { continue; }
				if (runtimePlaying && entry.SlotIndex == 0 && entry.InsertLight != null && entry.HasInsertLampLevel) {
					if (entry.InsertLight.isActiveAndEnabled) {
						entry.InsertLight.SetParentLevel(value);
						continue;
					}
					entry.InsertLight.RecordParentLevel(value);
				}
				GetLampPropertyBlock(entry.Renderer, entry.UseSlotBlock, entry.SlotIndex, _propBlock);
				if (entry.HasInsertLampLevel) {
					// Expose the current ROM intensity in the Insert Light inspector,
					// and keep editor lamp previews in sync with its next update.
					if (entry.SlotIndex == 0 && entry.InsertLight != null) {
						entry.InsertLight.Intensity = math.saturate(value);
					}
					_propBlock.SetFloat(InsertLampLevel, value);
					MarkSlotApplied(entry.Renderer, entry.SlotIndex, WroteInsertLamp);
				} else {
					RenderPipeline.Current.MaterialConverter.SetEmissiveIntensity(entry.CachedMaterial, _propBlock, value * entry.Intensity * _brightness);
					MarkSlotApplied(entry.Renderer, entry.SlotIndex, WroteEmission);
				}
				if (entry.IsFauxBulb) {
					if (!runtimePlaying) {
						if (entry.CanHideRenderer) {
							entry.Renderer.gameObject.SetActive(clampedValue > 0.001f);
						}
					} else {
						if (entry.CanHideRenderer) {
							entry.Renderer.enabled = clampedValue > 0.001f;
						}
						var faded = new Color(
							entry.BaseColor.r * clampedValue,
							entry.BaseColor.g * clampedValue,
							entry.BaseColor.b * clampedValue,
							entry.BaseColor.a * clampedValue
						);
						if (entry.HasBaseColor) {
							_propBlock.SetColor(BaseColor, faded);
							MarkSlotApplied(entry.Renderer, entry.SlotIndex, WroteBaseColor);
						}
						if (entry.HasColor) {
							_propBlock.SetColor(ColorProperty, faded);
							MarkSlotApplied(entry.Renderer, entry.SlotIndex, WroteColor);
						}
					}
				}
				SetLampPropertyBlock(entry.Renderer, entry.UseSlotBlock, entry.SlotIndex, _propBlock);
			}
		}

		private static readonly int InsertLampLevel = Shader.PropertyToID("_InsertLampLevel");
		private static readonly int InsertLampColor = Shader.PropertyToID("_InsertLampColor");

		// A generated insert's second material is its cover, not another lamp surface,
		// and multi-material standalone renderers use per-slot blocks so slots don't overwrite each other.
		private static void GetLampPropertyBlock(Renderer renderer, bool useSlotBlock, int slotIndex, MaterialPropertyBlock block)
		{
			if (useSlotBlock) { renderer.GetPropertyBlock(block, slotIndex); }
			else { renderer.GetPropertyBlock(block); }
		}

		private static void SetLampPropertyBlock(Renderer renderer, bool useSlotBlock, int slotIndex, MaterialPropertyBlock block)
		{
			if (useSlotBlock) { renderer.SetPropertyBlock(block, slotIndex); }
			else { renderer.SetPropertyBlock(block); }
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
