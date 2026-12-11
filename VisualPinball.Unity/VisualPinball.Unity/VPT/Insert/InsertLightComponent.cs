// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Linq;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Serialization;
using VisualPinball.Engine.Game.Engines;

namespace VisualPinball.Unity
{
	/// <summary>
	/// A mappable lamp device controlling a hybrid insert and its real spill light.
	/// An unmapped insert can also follow a parent VPE Light for existing tables.
	/// </summary>
	[ExecuteAlways]
	[PackAs("InsertLight")]
	[DisallowMultipleComponent]
	[RequireComponent(typeof(InsertComponent), typeof(MeshRenderer))]
	[AddComponentMenu("Pinball/Insert Light")]
	public class InsertLightComponent : MonoBehaviour, ILampDeviceComponent, IPackable
	{
		[FormerlySerializedAs("Level")]
		[Range(0f, 1f)]
		[Tooltip("Zero is off; one is the material's Max Brightness. Edit here to preview; map this component in Lamp Manager for ROM control.")]
		public float Intensity = 1f;

		[Tooltip("Lamp colour. Edit here to preview; RGB lamp mappings update it at runtime.")]
		public Color Color = UnityEngine.Color.white;

		[Tooltip("The lamp preset the bulb was taken from, by name: its colour, output and fades. Empty is a bulb of its own.")]
		public string Lamp = "";

		[Min(0f)]
		[Tooltip("How much light the bulb gives, relative to a #44 filament: an LED kit is brighter. Scales the lit look and the spill alike, at every level.")]
		public float Output = 1f;

		[Tooltip("The lamp's status when the game starts: off, on, or blinking. The game's lamp events take over from there.")]
		public LampStatus State;

		[Tooltip("The blink sequence as ones and zeros, one step each interval, such as 10 or 1100. Empty blinks on and off.")]
		public string BlinkPattern = "";

		[Min(0)]
		[Tooltip("How long each step of the blink pattern lasts, in milliseconds. Zero is a second.")]
		public int BlinkInterval;

		[Min(0)]
		[Tooltip("Time in seconds the lamp takes to reach full intensity.")]
		public float FadeSpeedUp;

		[Min(0)]
		[Tooltip("Time in seconds the lamp takes to turn off.")]
		public float FadeSpeedDown;

		/// <summary>A bulb of the material's beyond the first: its own colour and level.</summary>
		[Serializable]
		public class Bulb
		{
			// Off until previewed or driven: inserts share materials, and one that
			// gives its material more bulbs must not light the others' unused ones.
			[Range(0f, 1f)]
			[Tooltip("This bulb's intensity, zero to one. Edit here to preview.")]
			public float Intensity;

			[Tooltip("This bulb's colour. Edit here to preview.")]
			public Color Color = UnityEngine.Color.white;
		}

		[Tooltip("The material's second, third and fourth bulb, where it has them: each with a colour and intensity of its own, driven by its own lamp mapping. The first bulb is Intensity and Color above.")]
		public Bulb[] ExtraBulbs = { new(), new(), new() };

		/// <summary>How many bulbs the material can have: the first and three more.</summary>
		public const int MaxBulbs = 4;

		[Tooltip("What to call each bulb in Lamp Manager, such as Left, Middle and Right, so the right lamp goes to the right bulb. Empty names show as Bulb 1 to Bulb 4.")]
		public string[] BulbNames = new string[MaxBulbs];

		/// <summary>
		/// The device item of a bulb beyond the first, its one-based number
		/// appended; the first bulb's is the default lamp id, so a mapping made
		/// before the bulbs came keeps driving it.
		/// </summary>
		public const string BulbIdPrefix = "bulb_";

		[Tooltip("Turns the hue and saturation of the body and of the clear cover towards the lamp's while the lamp is lit, as far as it is lit, never their brightness: a grey cover milks a coloured lamp otherwise. A white lamp changes nothing, and a lamp that is off leaves both their own colour.")]
		public bool TintWithLamp;

		[Range(0f, 1f)]
		[Tooltip("How much of the lamp's hue the body and the cover take at full intensity.")]
		public float LampTint = 1f;

		/// <summary>The defaults a point-light spill was made with, before spills were spots.</summary>
		public const float PointSpillLumens = 0.12f;
		public const float PointSpillRange = 0.065f;
		public const float SpotSpillLumens = 1.5f;
		public const float SpotSpillRange = 0.1f;

		[Header("Environment Spill")]
		[Min(0f)]
		[Tooltip("Spill output per bulb in lumens at Max Brightness one and full intensity. Active bulbs add their output and mix their colours.")]
		public float SpillLumens = SpotSpillLumens;

		[Min(0.001f)]
		[Tooltip("Spill range in metres.")]
		public float SpillRange = SpotSpillRange;

		[Tooltip("A real light driven with all active bulbs: a wide spot just under the insert, pointing up through it at the ball and whatever else is above. Its transform remains editable.")]
		public Light SpillLight;

		public byte[] Pack() => InsertLightPackable.Pack(this);

		public byte[] PackReferences(Transform root, PackagedRefs refs, PackagedFiles files)
			=> InsertLightPackable.PackReferences(this, refs);

		public void Unpack(byte[] bytes) => InsertLightPackable.Unpack(bytes, this);

		public void UnpackReferences(byte[] bytes, Transform root, PackagedRefs refs, PackagedFiles files)
			=> InsertLightPackable.UnpackReferences(bytes, this, refs);

		private static readonly int LuminosityId = Shader.PropertyToID("_InsertLuminosity");
		private static readonly int LevelId = Shader.PropertyToID("_InsertLampLevel");
		private static readonly int ColorId = Shader.PropertyToID("_InsertLampColor");
		private static readonly int TintId = Shader.PropertyToID("_InsertLampTint");
		private static readonly int OutputId = Shader.PropertyToID("_InsertLampOutput");
		private static readonly int[] BulbColorIds = { Shader.PropertyToID("_InsertLampColorB"), Shader.PropertyToID("_InsertLampColorC"), Shader.PropertyToID("_InsertLampColorD") };
		private static readonly int[] LampIds = { Shader.PropertyToID("_OpticalLamp"), Shader.PropertyToID("_OpticalLampB"), Shader.PropertyToID("_OpticalLampC"), Shader.PropertyToID("_OpticalLampD") };
		private static readonly int SpreadId = Shader.PropertyToID("_OpticalSpread");
		private static readonly int EmissionId = Shader.PropertyToID("_EmissiveColor");
		private MeshRenderer _renderer;
		private InsertComponent _insert;
		private LightComponent _driver;
		private TableComponent _table;
		private MaterialPropertyBlock _properties;
		private MaterialPropertyBlock _coverProperties;
		private readonly List<Material> _materials = new();
		[NonSerialized] private InsertLightApi _api;
		private bool _driven;
		private LampStatus _status;
		private float _target = 1f;
		private float _level;
		private float _blinkStarted;
		private readonly float[] _bulbLevels = new float[MaxBulbs - 1];
		// The frame the fades last moved on: the setters and LateUpdate all apply, a fade moves once a frame.
		private int _fadedFrame = -1;
		private string _patternSource;
		private bool[] _pattern = { true, false };

		// Manager bookkeeping (O(1) swap-remove indices, zero allocations).
		internal int ManagerRegistryIndex = -1;
		internal int ManagerDirtyIndex = -1;
		internal int ManagerFadeIndex = -1;
		internal int LastFlushedFrame = -1;
		private bool IsRuntimePlaying => Application.IsPlaying(gameObject);

		// Parent LightComponent drive state (replaces MPB read-back in PlayMode).
		private bool _hasParentLevel;
		private float _parentLevel;
		private bool _hasParentColor;
		private Color _parentColor = UnityEngine.Color.white;

		// Cached body & cover material property presence and static values.
		private Material _cachedBodyMaterial;
		private Material _cachedCoverMaterial;
		private Material _cachedBodySource;
		private Material _cachedCoverSource;
		private bool _hasBodyLuminosity;
		private bool _hasBodyEmission;
		private bool _hasBodySpread;
		private bool _hasCoverTint;
		private float _cachedLuminosity;
		private Color _cachedEmission = UnityEngine.Color.white;
		private float _cachedSpread;
		private readonly bool[] _hasBodyLamp = new bool[MaxBulbs];
		private readonly Vector4[] _cachedLamps = new Vector4[MaxBulbs];
		private readonly bool[] _bulbActive = new bool[MaxBulbs];

		// Last applied body & cover dynamic values for diffing.
		private bool _appliedValid;
		private float _appliedLevel;
		private Color _appliedColor;
		private float _appliedTint;
		private float _appliedOutput;
		private readonly Vector4[] _appliedBulbDrives = new Vector4[MaxBulbs - 1];
		private readonly Vector4[] _workingBulbDrives = new Vector4[MaxBulbs - 1];
		private bool _coverStaticSynced;
		private bool _coverTintAppliedValid;
		private float _appliedCoverLevel;
		private Color _appliedCoverColor;
		private float _appliedCoverTint;
		private readonly Vector4[] _appliedCoverBulbDrives = new Vector4[MaxBulbs - 1];

		// Cached spill light state and pipeline light handle.
		private Light _cachedSpillLight;
		private object _spillLightHandle;
		private bool _spillStateInitialized;
		private bool _spillColorRangeInitialized;
		private bool _appliedSpillEnabled;
		private float _appliedSpillIntensity;
		private Color _appliedSpillColor;
		private float _appliedSpillRange;
		private float _appliedSpillLumens;

		private Material _runtimeBulbOverrideSource;
		private byte _runtimeBulbRadiusMask;
		private byte _runtimeBulbPositionMask;
		private readonly Vector4[] _runtimeBulbOverrideLamps = new Vector4[MaxBulbs];

#if UNITY_EDITOR
		private int _cachedBodyDirtyCount = -1;
		private int _cachedCoverDirtyCount = -1;
#endif

		public IApiLamp GetApi(Player player) => _api ??= new InsertLightApi(this);
		public IEnumerable<Light> LightSources => SpillLight != null ? new[] { SpillLight } : Array.Empty<Light>();
		public Color LampColor => Color;
		public LampStatus LampStatus => _driven || IsControlledByApi ? _status : Intensity > 0f ? LampStatus.On : LampStatus.Off;
		/// <summary>
		/// One lamp per bulb the material has: an insert with one bulb is one
		/// lamp, as any light, and one with more offers Bulb 1 to Bulb 4 as the
		/// device items to map, each with a lamp of its own.
		/// </summary>
		public IEnumerable<GamelogicEngineLamp> AvailableLamps {
			get {
				var count = BulbCount;
				if (count <= 1) {
					return new[] { new GamelogicEngineLamp(LightComponent.LampIdDefault) };
				}
				var lamps = new GamelogicEngineLamp[count];
				for (var i = 0; i < count; i++) {
					lamps[i] = new GamelogicEngineLamp(BulbId(i)) { Description = BulbLabel(i) };
				}
				return lamps;
			}
		}

		/// <summary>The bulb's name, or Bulb N where it has none.</summary>
		public string BulbLabel(int bulb)
		{
			var name = BulbNames != null && bulb >= 0 && bulb < BulbNames.Length ? BulbNames[bulb] : null;
			return string.IsNullOrWhiteSpace(name) ? $"Bulb {bulb + 1}" : name.Trim();
		}

		/// <summary>Where the material puts the bulb, in insert space, in millimetres.</summary>
		public Vector3 BulbPosition(int bulb)
		{
			var material = BulbMaterial();
			if (material == null || bulb < 0 || bulb >= LampIds.Length || !material.HasProperty(LampIds[bulb])) {
				return Vector3.zero;
			}
			var lamp = material.GetVector(LampIds[bulb]);
			return new Vector3(lamp.x, lamp.y, lamp.z) * 1000f;
		}

		/// <summary>Changes the material's active bulb count, preserving disabled bulbs' places.</summary>
		public bool SetBulbCount(int count)
		{
			var material = MutableBulbMaterial();
			if (material == null || !material.HasProperty(LuminosityId)) {
				return false;
			}
			var recordRuntimeOverride = IsRuntimePlaying;
			if (recordRuntimeOverride) {
				EnsureRuntimeBulbOverrideSource();
			}
			count = math.clamp(count, 1, MaxBulbs);
			var first = material.GetVector(LampIds[0]);
			var radius = math.max(first.w, 0.0001f);
			if (first.w <= 0f) {
				first.w = radius;
				material.SetVector(LampIds[0], first);
				if (recordRuntimeOverride) {
					RecordRuntimeBulbRadius(0, radius);
				}
			}
			for (var i = 1; i < LampIds.Length; i++) {
				if (!material.HasProperty(LampIds[i])) {
					continue;
				}
				var value = material.GetVector(LampIds[i]);
				if (i < count) {
					if (value.x == 0f && value.y == 0f && value.z == 0f) {
						var previous = material.GetVector(LampIds[i - 1]);
						value.x = previous.x;
						value.y = previous.y;
						value.z = previous.z + radius * 2.5f;
						if (recordRuntimeOverride) {
							RecordRuntimeBulbPosition(i, value);
						}
					}
					value.w = radius;
				} else {
					value.w = 0f;
				}
				material.SetVector(LampIds[i], value);
				if (recordRuntimeOverride) {
					RecordRuntimeBulbRadius(i, value.w);
				}
			}
			Apply();
			return true;
		}

		/// <summary>Moves one virtual bulb in the material, in insert-local millimetres.</summary>
		public bool SetBulbPosition(int bulb, Vector3 millimetres)
		{
			var material = MutableBulbMaterial();
			if (material == null || bulb < 0 || bulb >= LampIds.Length || !material.HasProperty(LampIds[bulb])) {
				return false;
			}
			var value = material.GetVector(LampIds[bulb]);
			value.x = millimetres.x * 0.001f;
			value.y = millimetres.y * 0.001f;
			value.z = millimetres.z * 0.001f;
			material.SetVector(LampIds[bulb], value);
			if (IsRuntimePlaying) {
				EnsureRuntimeBulbOverrideSource();
				RecordRuntimeBulbPosition(bulb, value);
			}
			Apply();
			return true;
		}

		private void EnsureRuntimeBulbOverrideSource()
		{
			var insert = _insert != null ? _insert : GetComponent<InsertComponent>();
			var source = insert != null ? insert.SourceBodyMaterial : BulbMaterial();
			if (source != _runtimeBulbOverrideSource) {
				_runtimeBulbOverrideSource = source;
				_runtimeBulbRadiusMask = 0;
				_runtimeBulbPositionMask = 0;
			}
		}

		private void RecordRuntimeBulbRadius(int bulb, float radius)
		{
			_runtimeBulbRadiusMask |= (byte)(1 << bulb);
			var saved = _runtimeBulbOverrideLamps[bulb];
			saved.w = radius;
			_runtimeBulbOverrideLamps[bulb] = saved;
		}

		private void RecordRuntimeBulbPosition(int bulb, Vector4 value)
		{
			_runtimeBulbPositionMask |= (byte)(1 << bulb);
			var saved = _runtimeBulbOverrideLamps[bulb];
			saved.x = value.x;
			saved.y = value.y;
			saved.z = value.z;
			_runtimeBulbOverrideLamps[bulb] = saved;
		}

		internal void ClearRuntimeBulbOverrides()
		{
			_runtimeBulbOverrideSource = null;
			_runtimeBulbRadiusMask = 0;
			_runtimeBulbPositionMask = 0;
		}

		internal bool RestoreRuntimeBulbOverrides(Material runtimeBody, Material sourceBody)
		{
			var mask = (byte)(_runtimeBulbRadiusMask | _runtimeBulbPositionMask);
			if (mask == 0 || runtimeBody == null || sourceBody == null || sourceBody != _runtimeBulbOverrideSource) {
				return false;
			}
			var applied = false;
			for (var i = 0; i < LampIds.Length; i++) {
				var bit = 1 << i;
				if ((mask & bit) == 0 || !runtimeBody.HasProperty(LampIds[i])) {
					continue;
				}
				var current = runtimeBody.GetVector(LampIds[i]);
				var saved = _runtimeBulbOverrideLamps[i];
				if ((_runtimeBulbPositionMask & bit) != 0) {
					current.x = saved.x;
					current.y = saved.y;
					current.z = saved.z;
				}
				if ((_runtimeBulbRadiusMask & bit) != 0) {
					current.w = saved.w;
				}
				runtimeBody.SetVector(LampIds[i], current);
				applied = true;
			}
			return applied;
		}

		private Material BulbMaterial()
		{
			var renderer = _renderer != null ? _renderer : GetComponent<MeshRenderer>();
			return renderer != null ? renderer.sharedMaterial : null;
		}

		private Material MutableBulbMaterial()
		{
			var renderer = _renderer != null ? _renderer : GetComponent<MeshRenderer>();
			if (renderer == null) {
				return null;
			}
			if (IsRuntimePlaying) {
				var current = renderer.sharedMaterial;
				var insert = _insert != null ? _insert : GetComponent<InsertComponent>();
				var ownsFallbackHere = current != null
					&& LightComponent.TryUnwrapOwnedClone(current, out _, out var cloneRenderer, out _)
					&& ReferenceEquals(cloneRenderer, renderer);
				if (ownsFallbackHere && !isActiveAndEnabled && (insert == null || !insert.isActiveAndEnabled)) {
					// Both insert components are disabled and a parent LightComponent owns slot 0:
					// edit the parent-owned fallback clone in place instead of spawning an orphan clone.
					return current;
				}
				if (insert != null) {
					return insert.GetOrCreateRuntimeBodyMaterial(renderer);
				}
				return ownsFallbackHere ? current : null;
			}
			return renderer.sharedMaterial;
		}

		/// <summary>
		/// The table's insert brightness, a factor on the output: the author's
		/// default, or what the player's user set it to. One without a table.
		/// </summary>
		public float InsertBrightness => BrightnessOverride.HasValue
			? math.max(0f, BrightnessOverride.Value)
			: _table != null ? math.max(0f, _table.InsertBrightness) : 1f;

		/// <summary>
		/// A brightness of its own for this insert, instead of the table's: set at runtime by a host that
		/// dims or boosts a group of lamps the insert belongs to (the flashers, say). Not saved.
		/// </summary>
		[NonSerialized] private float? _brightnessOverride;

		public float? BrightnessOverride {
			get => _brightnessOverride;
			set {
				if (_brightnessOverride == value) {
					return;
				}
				_brightnessOverride = value;
				if (IsRuntimePlaying) {
					MarkDirty();
				} else {
					Apply();
				}
			}
		}

		internal bool UsesTableBrightness(TableComponent table) => !_brightnessOverride.HasValue && _table == table;

		/// <summary>
		/// How many bulbs the material has switched on: the first and those
		/// beyond it up to the highest with a radius, since the shader lights
		/// every one that has one, whatever a revert left in between.
		/// </summary>
		public int BulbCount {
			get {
				var material = BulbMaterial();
				if (material == null) {
					return 1;
				}
				var count = 1;
				for (var i = 1; i < LampIds.Length; i++) {
					if (material.HasProperty(LampIds[i]) && material.GetVector(LampIds[i]).w > 0f) {
						count = i + 1;
					}
				}
				return count;
			}
		}

		/// <summary>The device item naming the bulb at that index.</summary>
		public static string BulbId(int bulb) => bulb <= 0 ? LightComponent.LampIdDefault : BulbIdPrefix + (bulb + 1);

		/// <summary>
		/// The bulb a device item names: the first for the default lamp, for
		/// no item at all and for anything unknown.
		/// </summary>
		public static int BulbIndex(string deviceItem)
		{
			if (!string.IsNullOrEmpty(deviceItem) && deviceItem.StartsWith(BulbIdPrefix)
				&& int.TryParse(deviceItem.Substring(BulbIdPrefix.Length), out var number)) {
				return math.clamp(number - 1, 0, MaxBulbs - 1);
			}
			return 0;
		}
		public IEnumerable<GamelogicEngineLamp> AvailableDeviceItems => AvailableLamps;
		IEnumerable<IGamelogicEngineDeviceItem> IWireableComponent.AvailableWireDestinations => AvailableLamps;
		IEnumerable<IGamelogicEngineDeviceItem> IDeviceComponent<IGamelogicEngineDeviceItem>.AvailableDeviceItems => AvailableLamps;

		// Once this device receives an event, a parent Light must not overwrite it.
		// The first bulb is the one a parent Light drives; the others are owned
		// on their own, so mapping only a second bulb leaves the first to the
		// parent.
		internal bool IsControlledByApi { get; private set; }
		internal bool AreExtraBulbsControlledByApi { get; private set; }
		// Whether the game set the colour: an RGB lamp's, which a lamp preset applied while it
		// runs must leave alone.
		internal bool IsColorControlledByApi { get; private set; }
		internal bool AreExtraBulbColorsControlledByApi { get; private set; }

		private void Awake() => RegisterWithPlayer();

		/// <summary>
		/// Registers the lamp with the player, as LightComponent does in Awake, so
		/// the API is there when LampPlayer maps lamps. This component executes
		/// always, so its Awake may have run in edit mode only, and a script
		/// reload since then has dropped what it registered: Enter Play Mode
		/// without a scene reload does not call Awake again, hence OnEnable, which
		/// a reload does call, registers too, and LampPlayer takes a mapped device
		/// that still missed both.
		/// </summary>
		private void RegisterWithPlayer()
		{
			var player = GetComponentInParent<Player>();
			if (player != null && player.Lamp(this) == null) {
				player.Register(GetApi(player), this);
			}
		}

		internal void ReleaseApiControl()
		{
			IsControlledByApi = false;
			AreExtraBulbsControlledByApi = false;
			IsColorControlledByApi = false;
			AreExtraBulbColorsControlledByApi = false;
			_driven = false;
			_status = LampStatus.Off;
			InsertLightManager.SetFading(this, false);
			if (IsRuntimePlaying) {
				MarkDirty();
			}
		}

		/// <summary>
		/// The game has started: the lamp takes its State, at once, and from
		/// here on fades towards whatever the status asks for.
		/// </summary>
		internal void StartGame()
		{
			_driven = true;
			_status = State;
			_target = 1f;
			_level = State == LampStatus.On ? 1f : 0f;
			_blinkStarted = Time.time;
			for (var i = 0; i < _bulbLevels.Length; i++) {
				_bulbLevels[i] = ExtraBulbs != null && i < ExtraBulbs.Length && ExtraBulbs[i] != null ? math.saturate(ExtraBulbs[i].Intensity) : 0f;
			}
			Apply();
		}

		/// <summary>
		/// A level without a status: an off lamp wakes to it, a blinking one
		/// keeps blinking at it, since fading and RGB mappings send levels alone.
		/// </summary>
		internal void SetLampIntensity(float value)
		{
			IsControlledByApi = true;
			_target = math.saturate(value);
			if (_status != LampStatus.Blinking) {
				_status = _target > 0f ? LampStatus.On : LampStatus.Off;
			}
			Intensity = _target;
			NotifyStateChanged();
		}

		internal void SetLampColor(Color value)
		{
			IsControlledByApi = true;
			IsColorControlledByApi = true;
			Color = new Color(value.r, value.g, value.b, Color.a);
			NotifyStateChanged();
		}

		internal void SetLampStatus(LampStatus status)
		{
			IsControlledByApi = true;
			_status = status;
			_target = status == LampStatus.Off ? 0f : 1f;
			Intensity = _target;
			_blinkStarted = Time.time;
			NotifyStateChanged();
		}

		/// <summary>The level shown while the game drives the lamp, on its way to what the status asks for.</summary>
		internal float Level => _level;

		/// <summary>Moves the levels on by <paramref name="seconds"/> towards what the statuses ask for, as a frame does.</summary>
		internal void Advance(float seconds)
		{
			_level = Fade(_level, Wanted(), FadeSpeedUp, FadeSpeedDown, seconds);
			for (var i = 0; i < _bulbLevels.Length; i++) {
				var bulb = ExtraBulbs != null && i < ExtraBulbs.Length ? ExtraBulbs[i] : null;
				_bulbLevels[i] = Fade(_bulbLevels[i], bulb != null ? math.saturate(bulb.Intensity) : 0f, FadeSpeedUp, FadeSpeedDown, seconds);
			}
		}

		/// <summary>Whether the blink pattern is on right now.</summary>
		internal bool IsBlinkOn => BlinkStep();

		/// <summary>Moves the blinking's start back by <paramref name="seconds"/>, as if that much time had passed.</summary>
		internal void RewindBlink(float seconds) => _blinkStarted -= seconds;

		/// <summary>The level the status asks for right now: the blink pattern's step, where it blinks.</summary>
		private float Wanted()
		{
			switch (_status) {
				case LampStatus.Off:
					return 0f;
				case LampStatus.Blinking:
					return BlinkStep() ? _target : 0f;
				default:
					return _target;
			}
		}

		/// <summary>Whether the blink pattern is on at this moment, a step each interval since the blinking began.</summary>
		private bool BlinkStep()
		{
			if (!ReferenceEquals(_patternSource, BlinkPattern)) {
				_patternSource = BlinkPattern;
				var pattern = (BlinkPattern ?? "").Trim();
				_pattern = pattern.Length < 2 ? new[] { true, false } : pattern.Select(c => c == '1').ToArray();
			}
			var interval = (BlinkInterval <= 0 ? 1000 : BlinkInterval) / 1000f;
			var step = (int)math.floor((Time.time - _blinkStarted) / interval);
			return _pattern[(step % _pattern.Length + _pattern.Length) % _pattern.Length];
		}

		/// <summary>
		/// A level on its way to another: the whole way up takes the fade up
		/// time, the whole way down the fade down time, and no time at all
		/// without either.
		/// </summary>
		private static float Fade(float level, float wanted, float up, float down, float seconds)
		{
			if (wanted > level) {
				return up > 0f ? math.min(wanted, level + seconds / up) : wanted;
			}
			return down > 0f ? math.max(wanted, level - seconds / down) : wanted;
		}

		/// <summary>
		/// Drives one bulb: the first is the lamp itself, the others their own
		/// entry, which a blinking status leaves on, since only the first bulb
		/// blinks.
		/// </summary>
		internal void SetBulbIntensity(int bulb, float value)
		{
			if (bulb <= 0) {
				SetLampIntensity(value);
				return;
			}
			AreExtraBulbsControlledByApi = true;
			ExtraBulb(bulb).Intensity = math.saturate(value);
			NotifyStateChanged();
		}

		internal void SetBulbColor(int bulb, Color value)
		{
			if (bulb <= 0) {
				SetLampColor(value);
				return;
			}
			AreExtraBulbsControlledByApi = true;
			AreExtraBulbColorsControlledByApi = true;
			var extra = ExtraBulb(bulb);
			extra.Color = new Color(value.r, value.g, value.b, extra.Color.a);
			NotifyStateChanged();
		}

		internal void SetBulbStatus(int bulb, LampStatus status)
		{
			if (bulb <= 0) {
				SetLampStatus(status);
				return;
			}
			SetBulbIntensity(bulb, status == LampStatus.Off ? 0f : 1f);
		}

		/// <summary>The entry of a bulb beyond the first, the array made whole if it was cut short.</summary>
		private Bulb ExtraBulb(int bulb)
		{
			var index = math.clamp(bulb, 1, MaxBulbs - 1) - 1;
			if (ExtraBulbs == null || ExtraBulbs.Length < MaxBulbs - 1) {
				var bulbs = new Bulb[MaxBulbs - 1];
				for (var i = 0; i < bulbs.Length; i++) {
					bulbs[i] = ExtraBulbs != null && i < ExtraBulbs.Length && ExtraBulbs[i] != null ? ExtraBulbs[i] : new Bulb();
				}
				ExtraBulbs = bulbs;
			}
			return ExtraBulbs[index] ??= new Bulb();
		}

		/// <summary>Immediate on/off preview used by Lamp Manager outside play mode.</summary>
		public bool Enabled {
			set {
				_status = value ? LampStatus.On : LampStatus.Off;
				_target = value ? 1f : 0f;
				_level = _target;
				Intensity = _target;
				Apply();
			}
		}

		/// <summary>The same preview for the bulb a device item names.</summary>
		public void SetBulbEnabled(string deviceItem, bool enabled)
		{
			var bulb = BulbIndex(deviceItem);
			if (bulb == 0) {
				Enabled = enabled;
				return;
			}
			ExtraBulb(bulb).Intensity = enabled ? 1f : 0f;
			Apply();
		}

		private void OnEnable()
		{
			RegisterWithPlayer();
			_renderer = GetComponent<MeshRenderer>();
			_insert = GetComponent<InsertComponent>();
			_driver = GetComponentInParent<LightComponent>();
			_table = GetComponentInParent<TableComponent>(true);
			if (IsRuntimePlaying) {
				var rawSlot0 = _renderer != null ? _renderer.sharedMaterial : null;
				LightComponent.ReleaseOwnedCloneForRenderer(rawSlot0, _renderer);
				if (_driver != null) {
					_driver.ReleaseOwnedRuntimeMaterialForRenderer(_renderer);
				}
			}
			_cachedBodyMaterial = null;
			_cachedCoverMaterial = null;
			_cachedBodySource = null;
			_cachedCoverSource = null;
			_appliedValid = false;
			_coverStaticSynced = false;
			_coverTintAppliedValid = false;
			_spillStateInitialized = false;
			_spillColorRangeInitialized = false;
			InsertLightManager.Register(this);
			if (IsRuntimePlaying && _driver != null) {
				_driver.ReapplyToRenderer(_renderer);
			}
			Apply();
		}

		private void OnTransformParentChanged()
		{
			_driver = GetComponentInParent<LightComponent>();
			_table = GetComponentInParent<TableComponent>(true);
			_hasParentLevel = false;
			_hasParentColor = false;
			NotifyStateChanged();
		}

		private void NotifyStateChanged()
		{
			if (IsRuntimePlaying) {
				MarkDirty();
			} else {
				Apply();
			}
		}

		internal void MarkDirty()
		{
			if (IsRuntimePlaying) {
				if (isActiveAndEnabled) {
					InsertLightManager.QueueDirty(this);
				}
			} else {
				Apply();
			}
		}

		internal void SetParentLevel(float value)
		{
			var clamped = math.saturate(value);
			Intensity = clamped;
			if (_hasParentLevel && _parentLevel == clamped) {
				return;
			}
			_hasParentLevel = true;
			_parentLevel = clamped;
			if (IsRuntimePlaying) {
				MarkDirty();
			}
		}

		internal void SetParentColor(Color value)
		{
			Color = value;
			var linear = value.linear;
			if (_hasParentColor && _parentColor == linear) {
				return;
			}
			_hasParentColor = true;
			_parentColor = linear;
			if (IsRuntimePlaying) {
				MarkDirty();
			}
		}

		internal void RecordParentLevel(float value)
		{
			var clamped = math.saturate(value);
			Intensity = clamped;
			_hasParentLevel = true;
			_parentLevel = clamped;
		}

		internal void RecordParentColor(Color value)
		{
			Color = value;
			_hasParentColor = true;
			_parentColor = value.linear;
		}

		internal void NotifyMaterialsChanged()
		{
			_cachedBodyMaterial = null;
			_cachedCoverMaterial = null;
			_cachedBodySource = null;
			_cachedCoverSource = null;
			_appliedValid = false;
			_coverStaticSynced = false;
			_coverTintAppliedValid = false;
			if (IsRuntimePlaying) {
				MarkDirty();
			} else if (isActiveAndEnabled) {
				Apply();
			}
		}

		internal void NotifyCoverPropertyBlockCleared()
		{
			_coverStaticSynced = false;
			_coverTintAppliedValid = false;
		}

		internal bool NeedsCoverTintInEditMode => _hasCoverTint && !_coverTintAppliedValid;

		/// <summary>
		/// Populates slot 1's property block in EditMode when <see cref="InsertComponent"/>
		/// is already writing cover projection or thickness, so slot 1 is written at most once.
		/// </summary>
		internal void PopulateCoverPropertyBlockIfDirty(MaterialPropertyBlock block)
		{
			if (IsRuntimePlaying || block == null || !_hasCoverTint || (_coverStaticSynced && _coverTintAppliedValid)) {
				return;
			}
			var tintActive = _hasBodyLuminosity;
			var level = tintActive ? (_appliedValid ? _appliedLevel : math.saturate(Intensity)) : 0f;
			var color = tintActive ? (_appliedValid ? _appliedColor : Color.linear) : UnityEngine.Color.white;
			var tint = tintActive && TintWithLamp ? math.saturate(LampTint) : 0f;
			block.SetFloat(LevelId, level);
			block.SetVector(ColorId, (Vector4)color);
			block.SetFloat(TintId, tint);
			for (var i = 0; i < LampIds.Length; i++) {
				block.SetVector(LampIds[i], _hasBodyLamp[i] ? _cachedLamps[i] : Vector4.zero);
			}
			block.SetFloat(SpreadId, _hasBodySpread ? _cachedSpread : 0f);
			for (var i = 0; i < BulbColorIds.Length; i++) {
				var drive = _appliedValid ? _appliedBulbDrives[i] : GetCurrentExtraBulbDrive(i);
				block.SetVector(BulbColorIds[i], drive);
				_appliedCoverBulbDrives[i] = drive;
			}
			_appliedCoverLevel = level;
			_appliedCoverColor = color;
			_appliedCoverTint = tint;
			_coverStaticSynced = true;
			_coverTintAppliedValid = true;
		}

		private Vector4 GetCurrentExtraBulbDrive(int index)
		{
			var bulb = ExtraBulbs != null && index < ExtraBulbs.Length ? ExtraBulbs[index] : null;
			var drive = bulb != null ? bulb.Color.linear : UnityEngine.Color.white;
			var bulbLevel = bulb != null ? math.saturate(bulb.Intensity) : 0f;
			return new Vector4(drive.r, drive.g, drive.b, bulbLevel);
		}

		/// <summary>Apply authoring changes immediately, or follow the current VPE lamp state.</summary>
		public void Apply() => Flush(forceMaterialRefresh: true);

		internal void FlushFromManager() => Flush(forceMaterialRefresh: false);

		private void Flush(bool forceMaterialRefresh)
		{
			if (!isActiveAndEnabled) { return; }
			InsertLightManager.DequeueDirty(this);
			LastFlushedFrame = Time.frameCount;
			InsertLightManager.FlushCount++;

			if (_renderer == null) {
				_renderer = GetComponent<MeshRenderer>();
			}
			if (_insert == null) {
				_insert = GetComponent<InsertComponent>();
			}
			if (_renderer == null) {
				InsertLightManager.SetFading(this, false);
				return;
			}

			var runtimePlaying = IsRuntimePlaying;
			RefreshMaterialCache(forceMaterialRefresh, runtimePlaying);
			if (runtimePlaying && _hasBodyLuminosity && _driver != null && !IsControlledByApi && (forceMaterialRefresh || !_hasParentLevel)) {
				_driver.SyncParentStateForInsertLight(this, _renderer);
			}
			if (runtimePlaying && forceMaterialRefresh && _insert != null && !_insert.UsesPackagedMesh && _insert.CoverMaterial != null) {
				_insert.UpdateCover(false);
			}

			if (!_hasBodyLuminosity) {
				if (runtimePlaying) {
					InsertComponent.ClearAllPropertyBlocks(_renderer, _materials.Count);
				}
				DisableSpillLight(forceMaterialRefresh);
				// A body that stopped being the hybrid one takes its tint off the cover too.
				TintCover(0f, UnityEngine.Color.white, tint: false);
				InsertLightManager.SetFading(this, false);
				return;
			}

			var level = math.saturate(Intensity);
			var color = Color.linear;
			// The game drives the lamp: by a Light above it, whose own fading and
			// blinking it follows, or through its own status, towards which it
			// fades at its own pace. Outside the game, what is authored shows.
			var game = runtimePlaying && (_driven || IsControlledByApi);
			var fadeStep = game && Time.frameCount != _fadedFrame ? Time.deltaTime : 0f;
			if (game) {
				_fadedFrame = Time.frameCount;
			}
			var useParentDriver = runtimePlaying && _driver != null && !IsControlledByApi;
			if (useParentDriver) {
				level = _hasParentLevel ? _parentLevel : 0f;
				color = _hasParentColor ? _parentColor : UnityEngine.Color.white;
			} else if (game) {
				_level = Fade(_level, Wanted(), FadeSpeedUp, FadeSpeedDown, fadeStep);
				level = _level;
			}

			var tint = TintWithLamp ? math.saturate(LampTint) : 0f;
			// The table's insert brightness scales the bulb, in the shader and the spill alike.
			var output = math.max(0f, Output) * InsertBrightness;
			var spillLevel = level;
			var spillColor = color * level;
			var bulbsChanged = !_appliedValid;
			for (var i = 0; i < BulbColorIds.Length; i++) {
				var bulb = ExtraBulbs != null && i < ExtraBulbs.Length ? ExtraBulbs[i] : null;
				var drive = bulb != null ? bulb.Color.linear : UnityEngine.Color.white;
				var bulbLevel = bulb != null ? math.saturate(bulb.Intensity) : 0f;
				if (game) {
					_bulbLevels[i] = Fade(_bulbLevels[i], bulbLevel, FadeSpeedUp, FadeSpeedDown, fadeStep);
					bulbLevel = _bulbLevels[i];
				}
				var bulbDrive = new Vector4(drive.r, drive.g, drive.b, bulbLevel);
				_workingBulbDrives[i] = bulbDrive;
				if (!bulbsChanged && bulbDrive != _appliedBulbDrives[i]) {
					bulbsChanged = true;
				}
				// Match the shader's active slots; disabled bulbs retain their authoring state.
				if (SpillLight != null && _bulbActive[i + 1]) {
					spillLevel += bulbLevel;
					spillColor += drive * bulbLevel;
				}
			}

			var levelChanged = !_appliedValid || level != _appliedLevel;
			var colorChanged = !_appliedValid || color != _appliedColor;
			var tintChanged = !_appliedValid || tint != _appliedTint;
			var outputChanged = !_appliedValid || output != _appliedOutput;
			var bodyChanged = levelChanged || colorChanged || tintChanged || outputChanged || bulbsChanged;

			if (bodyChanged) {
				if (runtimePlaying) {
					var bodyMat = _insert != null ? _insert.GetOrCreateRuntimeBodyMaterial(_renderer) : null;
					if (bodyMat != null) {
						_cachedBodyMaterial = bodyMat;
						if (levelChanged) {
							bodyMat.SetFloat(LevelId, level);
						}
						if (colorChanged) {
							bodyMat.SetVector(ColorId, (Vector4)color);
						}
						if (tintChanged) {
							bodyMat.SetFloat(TintId, tint);
						}
						if (outputChanged) {
							bodyMat.SetFloat(OutputId, output);
						}
						if (bulbsChanged) {
							for (var i = 0; i < BulbColorIds.Length; i++) {
								if (!_appliedValid || _workingBulbDrives[i] != _appliedBulbDrives[i]) {
									bodyMat.SetVector(BulbColorIds[i], _workingBulbDrives[i]);
								}
							}
						}
						InsertLightManager.BodyWriteCount++;
					}
				} else {
					_properties ??= new MaterialPropertyBlock();
					_renderer.GetPropertyBlock(_properties, 0);
					_properties.SetFloat(LevelId, level);
					_properties.SetVector(ColorId, (Vector4)color);
					_properties.SetFloat(TintId, tint);
					_properties.SetFloat(OutputId, output);
					for (var i = 0; i < BulbColorIds.Length; i++) {
						_properties.SetVector(BulbColorIds[i], _workingBulbDrives[i]);
					}
					_renderer.SetPropertyBlock(_properties, 0);
					InsertLightManager.BodyWriteCount++;
				}
			}

			_appliedLevel = level;
			_appliedColor = color;
			_appliedTint = tint;
			_appliedOutput = output;
			for (var i = 0; i < BulbColorIds.Length; i++) {
				_appliedBulbDrives[i] = _workingBulbDrives[i];
			}
			_appliedValid = true;

			TintCover(level, color);
			UpdateSpillLight(spillLevel, spillColor, color, output, forceReconcileEnabled: forceMaterialRefresh);
			InsertLightManager.SetFading(this, NeedsContinuousUpdate());
		}

		private bool NeedsContinuousUpdate()
		{
			if (!IsRuntimePlaying || !(_driven || IsControlledByApi)) {
				return false;
			}
			if (_driver == null || IsControlledByApi) {
				if (_status == LampStatus.Blinking || _level != Wanted()) {
					return true;
				}
			}
			for (var i = 0; i < _bulbLevels.Length; i++) {
				var bulb = ExtraBulbs != null && i < ExtraBulbs.Length ? ExtraBulbs[i] : null;
				var target = bulb != null ? math.saturate(bulb.Intensity) : 0f;
				if (_bulbLevels[i] != target) {
					return true;
				}
			}
			return false;
		}

		private void RefreshMaterialCache(bool forceStaticRead, bool runtimePlaying)
		{
			_renderer.GetSharedMaterials(_materials);
			var body = _materials.Count > 0 ? _materials[0] : null;
			var cover = _materials.Count > 1 ? _materials[1] : null;
			var bodyRefChanged = body != _cachedBodyMaterial;
			var coverRefChanged = cover != _cachedCoverMaterial;

			if (!forceStaticRead && !bodyRefChanged && !coverRefChanged && _cachedBodyMaterial != null) {
				return;
			}

			if (runtimePlaying && _insert != null) {
				if (bodyRefChanged) {
					_insert.SyncExternalBodySlotSwap(body);
				}
				if (coverRefChanged) {
					_insert.SyncExternalCoverSlotSwap(cover);
					_renderer.GetSharedMaterials(_materials);
					body = _materials.Count > 0 ? _materials[0] : null;
					cover = _materials.Count > 1 ? _materials[1] : null;
				}
			}

			if (bodyRefChanged) {
				_appliedValid = false;
				_coverStaticSynced = false;
			}
			if (coverRefChanged) {
				_coverStaticSynced = false;
				_coverTintAppliedValid = false;
			}

			_cachedBodyMaterial = body;
			_cachedCoverMaterial = cover;
			_cachedBodySource = _insert != null ? _insert.SourceBodyMaterial : body;
			_cachedCoverSource = _insert != null ? _insert.SourceCoverMaterial : cover;
			if (_runtimeBulbOverrideSource != null && _cachedBodySource != _runtimeBulbOverrideSource) {
				ClearRuntimeBulbOverrides();
			}
			if (runtimePlaying && _insert != null && body != null && body.HasProperty(LuminosityId)) {
				var runtimeBody = _insert.GetOrCreateRuntimeBodyMaterial(_renderer);
				if (runtimeBody != null) {
					if (_runtimeBulbOverrideSource != null && _cachedBodySource == _runtimeBulbOverrideSource) {
						RestoreRuntimeBulbOverrides(runtimeBody, _cachedBodySource);
					}
					body = runtimeBody;
					_cachedBodyMaterial = runtimeBody;
				}
			}
			var readBody = body;
			if (body != null && _insert == null) {
				var ownsFallback = LightComponent.TryUnwrapOwnedClone(body, out _, out var ownerRenderer, out _)
					&& ReferenceEquals(ownerRenderer, _renderer);
				if (!ownsFallback) {
					readBody = LightComponent.UnwrapSourceMaterial(body);
				}
			}

			_hasBodyLuminosity = readBody != null && readBody.HasProperty(LuminosityId);
			_hasCoverTint = cover != null && cover.HasProperty(TintId);

			if (_hasBodyLuminosity) {
				_cachedLuminosity = math.max(0f, readBody.GetFloat(LuminosityId));
				_hasBodyEmission = readBody.HasProperty(EmissionId);
				_cachedEmission = _hasBodyEmission ? readBody.GetColor(EmissionId) : UnityEngine.Color.white;
				var hasSpread = readBody.HasProperty(SpreadId);
				var spread = hasSpread ? readBody.GetFloat(SpreadId) : 0f;
				if (hasSpread != _hasBodySpread || spread != _cachedSpread) {
					_hasBodySpread = hasSpread;
					_cachedSpread = spread;
					_coverStaticSynced = false;
				}
				for (var i = 0; i < LampIds.Length; i++) {
					var hasLamp = readBody.HasProperty(LampIds[i]);
					var lamp = hasLamp ? readBody.GetVector(LampIds[i]) : Vector4.zero;
					if (hasLamp != _hasBodyLamp[i] || lamp != _cachedLamps[i]) {
						_hasBodyLamp[i] = hasLamp;
						_cachedLamps[i] = lamp;
						_coverStaticSynced = false;
					}
					_bulbActive[i] = hasLamp && lamp.w > 0f;
				}
			} else {
				_cachedLuminosity = 0f;
				_hasBodyEmission = false;
				_cachedEmission = UnityEngine.Color.white;
				_hasBodySpread = false;
				_cachedSpread = 0f;
				for (var i = 0; i < LampIds.Length; i++) {
					_hasBodyLamp[i] = false;
					_cachedLamps[i] = Vector4.zero;
					_bulbActive[i] = false;
				}
			}

#if UNITY_EDITOR
			_cachedBodyDirtyCount = _cachedBodySource != null ? UnityEditor.EditorUtility.GetDirtyCount(_cachedBodySource) : -1;
			_cachedCoverDirtyCount = _cachedCoverSource != null ? UnityEditor.EditorUtility.GetDirtyCount(_cachedCoverSource) : -1;
#endif
		}

		private void UpdateSpillLight(float spillLevel, Color spillColor, Color fallbackColor, float output, bool forceReconcileEnabled)
		{
			if (SpillLight == null) {
				_cachedSpillLight = null;
				_spillLightHandle = null;
				_spillStateInitialized = false;
				_spillColorRangeInitialized = false;
				return;
			}
			if (SpillLight != _cachedSpillLight) {
				_cachedSpillLight = SpillLight;
				_spillLightHandle = null;
				_spillStateInitialized = false;
				_spillColorRangeInitialized = false;
			}

			var brightness = _cachedLuminosity;
			var tint = _cachedEmission;
			var peak = math.max(tint.maxColorComponent, 1e-6f);
			// Average the linear colours and add levels so one shared light emits their sum.
			spillColor = spillLevel > 0f ? spillColor / spillLevel : fallbackColor;
			var lumens = math.max(0f, SpillLumens);
			_appliedSpillLumens = lumens;
			var spillIntensity = lumens * brightness * output * spillLevel;
			var wantEnabled = spillIntensity > 0f && spillColor.maxColorComponent > 0f;

			if (!wantEnabled) {
				DisableSpillLight(forceReconcileEnabled);
				return;
			}

			var spillRange = math.max(0.001f, SpillRange);
			var spillColorGamma = (spillColor * (tint / peak)).gamma;
			var colorChanged = !_spillColorRangeInitialized || spillColorGamma != _appliedSpillColor;
			var rangeChanged = !_spillColorRangeInitialized || spillRange != _appliedSpillRange;
			var intensityChanged = !_spillStateInitialized || spillIntensity != _appliedSpillIntensity;
			var enabledChanged = !_spillStateInitialized || !_appliedSpillEnabled || (forceReconcileEnabled && !SpillLight.enabled);

			if (!colorChanged && !rangeChanged && !intensityChanged && !enabledChanged) {
				return;
			}

			var converter = RenderPipeline.Current.LightConverter;
			if (colorChanged) {
				converter.SetColor(SpillLight, spillColorGamma, ref _spillLightHandle);
				InsertLightManager.LightConverterCallCount++;
				_appliedSpillColor = spillColorGamma;
			}
			if (rangeChanged) {
				converter.SetRange(SpillLight, spillRange, ref _spillLightHandle);
				InsertLightManager.LightConverterCallCount++;
				_appliedSpillRange = spillRange;
			}
			if (intensityChanged) {
				converter.SetIntensity(SpillLight, spillIntensity, ref _spillLightHandle);
				InsertLightManager.LightConverterCallCount++;
				_appliedSpillIntensity = spillIntensity;
			}
			if (enabledChanged) {
				SpillLight.enabled = true;
				_appliedSpillEnabled = true;
			}
			_spillStateInitialized = true;
			_spillColorRangeInitialized = true;
			InsertLightManager.SpillWriteCount++;
		}

		private void DisableSpillLight(bool forceReconcileEnabled)
		{
			if (SpillLight == null) {
				_cachedSpillLight = null;
				_spillLightHandle = null;
				_spillStateInitialized = false;
				_spillColorRangeInitialized = false;
				return;
			}
			if (SpillLight != _cachedSpillLight) {
				_cachedSpillLight = SpillLight;
				_spillLightHandle = null;
				_spillStateInitialized = false;
				_spillColorRangeInitialized = false;
			}

			var intensityChanged = !_spillStateInitialized || _appliedSpillIntensity != 0f;
			var enabledChanged = !_spillStateInitialized || _appliedSpillEnabled || (forceReconcileEnabled && SpillLight.enabled);
			if (!intensityChanged && !enabledChanged) {
				return;
			}
			if (intensityChanged) {
				RenderPipeline.Current.LightConverter.SetIntensity(SpillLight, 0f, ref _spillLightHandle);
				InsertLightManager.LightConverterCallCount++;
				_appliedSpillIntensity = 0f;
			}
			if (enabledChanged) {
				SpillLight.enabled = false;
				_appliedSpillEnabled = false;
			}
			_spillStateInitialized = true;
			InsertLightManager.SpillWriteCount++;
		}

		/// <summary>
		/// Hands the lamp's level and colour, and how much of its hue to take,
		/// to the clear cover in the renderer's second slot: directly onto the
		/// per-insert runtime cover material in PlayMode (SRP Batcher eligible),
		/// or through slot 1's property block in EditMode.
		/// </summary>
		private void TintCover(float level, Color color, bool tint = true)
		{
			if (!_hasCoverTint) {
				return;
			}
			var coverTint = tint && TintWithLamp ? math.saturate(LampTint) : 0f;
			var levelChanged = !_coverTintAppliedValid || level != _appliedCoverLevel;
			var colorChanged = !_coverTintAppliedValid || color != _appliedCoverColor;
			var tintChanged = !_coverTintAppliedValid || coverTint != _appliedCoverTint;
			var bulbsChanged = !_coverTintAppliedValid;
			if (!bulbsChanged) {
				for (var i = 0; i < BulbColorIds.Length; i++) {
					var drive = _appliedValid ? _appliedBulbDrives[i] : new Vector4(1f, 1f, 1f, 0f);
					if (drive != _appliedCoverBulbDrives[i]) {
						bulbsChanged = true;
						break;
					}
				}
			}

			if (_coverStaticSynced && !levelChanged && !colorChanged && !tintChanged && !bulbsChanged) {
				return;
			}

			if (IsRuntimePlaying) {
				var coverMat = _insert != null ? _insert.GetOrCreateRuntimeCoverMaterial(_renderer) : null;
				if (coverMat == null) {
					return;
				}
				_cachedCoverMaterial = coverMat;
				if (!_coverStaticSynced) {
					for (var i = 0; i < LampIds.Length; i++) {
						coverMat.SetVector(LampIds[i], _hasBodyLamp[i] ? _cachedLamps[i] : Vector4.zero);
					}
					coverMat.SetFloat(SpreadId, _hasBodySpread ? _cachedSpread : 0f);
					_coverStaticSynced = true;
				}
				if (levelChanged) {
					coverMat.SetFloat(LevelId, level);
				}
				if (colorChanged) {
					coverMat.SetVector(ColorId, (Vector4)color);
				}
				if (tintChanged) {
					coverMat.SetFloat(TintId, coverTint);
				}
				if (bulbsChanged) {
					for (var i = 0; i < BulbColorIds.Length; i++) {
						var drive = _appliedValid ? _appliedBulbDrives[i] : new Vector4(1f, 1f, 1f, 0f);
						if (!_coverTintAppliedValid || drive != _appliedCoverBulbDrives[i]) {
							coverMat.SetVector(BulbColorIds[i], drive);
						}
					}
				}
			} else {
				_coverProperties ??= new MaterialPropertyBlock();
				_renderer.GetPropertyBlock(_coverProperties, 1);
				_coverProperties.SetFloat(LevelId, level);
				_coverProperties.SetVector(ColorId, (Vector4)color);
				_coverProperties.SetFloat(TintId, coverTint);
				for (var i = 0; i < LampIds.Length; i++) {
					_coverProperties.SetVector(LampIds[i], _hasBodyLamp[i] ? _cachedLamps[i] : Vector4.zero);
				}
				_coverProperties.SetFloat(SpreadId, _hasBodySpread ? _cachedSpread : 0f);
				for (var i = 0; i < BulbColorIds.Length; i++) {
					var drive = _appliedValid ? _appliedBulbDrives[i] : new Vector4(1f, 1f, 1f, 0f);
					_coverProperties.SetVector(BulbColorIds[i], drive);
				}
				_renderer.SetPropertyBlock(_coverProperties, 1);
				_coverStaticSynced = true;
			}

			_appliedCoverLevel = level;
			_appliedCoverColor = color;
			_appliedCoverTint = coverTint;
			for (var i = 0; i < BulbColorIds.Length; i++) {
				_appliedCoverBulbDrives[i] = _appliedValid ? _appliedBulbDrives[i] : new Vector4(1f, 1f, 1f, 0f);
			}
			_coverTintAppliedValid = true;
			InsertLightManager.CoverWriteCount++;
		}

		private void OnDisable()
		{
			InsertLightManager.Unregister(this);
			if (SpillLight != null) {
				SpillLight.enabled = false;
			}
			_spillLightHandle = null;
			_cachedSpillLight = null;
			_spillStateInitialized = false;
			_spillColorRangeInitialized = false;
			_appliedValid = false;
			_coverStaticSynced = false;
			_coverTintAppliedValid = false;

			if (_renderer == null) {
				return;
			}

			if (IsRuntimePlaying) {
				// If InsertComponent is already disabled, both components are now disabled so release its clones immediately.
				if (_insert != null && !_insert.enabled) {
					_insert.ReleaseRuntimeMaterials(restoreSharedMaterials: true);
					if (gameObject.activeInHierarchy && _driver != null && !IsControlledByApi) {
						_driver.ReapplyToRenderer(_renderer);
					}
					return;
				}
				// Never mutate shared source material assets; only reset runtime clones still owned by InsertComponent.
				if (_insert != null && _insert.HasRuntimeBodyMaterial) {
					var runtimeBody = _insert.GetRuntimeBodyMaterialIfOwned();
					var sourceBody = _insert.SourceBodyMaterial;
					if (runtimeBody != null && runtimeBody.HasProperty(LuminosityId)) {
						if (IsControlledByApi) {
							runtimeBody.SetFloat(LevelId, 0f);
						} else if (_driver == null && sourceBody != null) {
							runtimeBody.SetFloat(LevelId, sourceBody.GetFloat(LevelId));
							runtimeBody.SetVector(ColorId, sourceBody.GetVector(ColorId));
						}
						if (AreExtraBulbsControlledByApi) {
							foreach (var id in BulbColorIds) {
								var drive = runtimeBody.HasProperty(id) ? runtimeBody.GetVector(id) : new Vector4(1f, 1f, 1f, 0f);
								drive.w = 0f;
								runtimeBody.SetVector(id, drive);
							}
						} else if (_driver == null && sourceBody != null) {
							foreach (var id in BulbColorIds) {
								if (sourceBody.HasProperty(id)) {
									runtimeBody.SetVector(id, sourceBody.GetVector(id));
								}
							}
						}
					}
				}
				if (_insert != null && _insert.HasRuntimeCoverMaterial) {
					var runtimeCover = _insert.GetRuntimeCoverMaterialIfOwned();
					if (runtimeCover != null && runtimeCover.HasProperty(TintId)) {
						runtimeCover.SetFloat(LevelId, 0f);
						runtimeCover.SetVector(ColorId, (Vector4)UnityEngine.Color.white);
						runtimeCover.SetFloat(TintId, 0f);
					}
				}
				return;
			}

			if (_renderer.sharedMaterial != null && _properties != null) {
				var material = _renderer.sharedMaterial;
				_renderer.GetPropertyBlock(_properties, 0);
				if (material.HasProperty(LuminosityId)) {
					// Each bulb the game drove goes off; the others go back to the material's own.
					if (IsControlledByApi) {
						_properties.SetFloat(LevelId, 0f);
					} else if (_driver == null) {
						_properties.SetFloat(LevelId, material.GetFloat(LevelId));
						_properties.SetVector(ColorId, material.GetVector(ColorId));
					}
					if (AreExtraBulbsControlledByApi) {
						foreach (var id in BulbColorIds) {
							var drive = _properties.HasVector(id) ? _properties.GetVector(id) : new Vector4(1f, 1f, 1f, 0f);
							drive.w = 0f;
							_properties.SetVector(id, drive);
						}
					} else if (_driver == null) {
						foreach (var id in BulbColorIds) {
							if (material.HasProperty(id)) {
								_properties.SetVector(id, material.GetVector(id));
							}
						}
					}
					_renderer.SetPropertyBlock(_properties, 0);
				}
			}
			// The cover does not stay tinted by a light that is gone, whatever
			// drives the body still holds; its projection properties in the same
			// block are left as they are.
			if (_hasCoverTint) {
				_coverProperties ??= new MaterialPropertyBlock();
				_renderer.GetPropertyBlock(_coverProperties, 1);
				_coverProperties.SetFloat(LevelId, 0f);
				_coverProperties.SetVector(ColorId, (Vector4)UnityEngine.Color.white);
				_coverProperties.SetFloat(TintId, 0f);
				_renderer.SetPropertyBlock(_coverProperties, 1);
			}
		}

		private void OnDestroy()
		{
			InsertLightManager.Unregister(this);
		}

#if UNITY_EDITOR
		internal void PollEditorChanges()
		{
			if (_renderer == null) {
				return;
			}
			var body = _renderer.sharedMaterial;
			if (body != _cachedBodyMaterial) {
				Apply();
				return;
			}
			_renderer.GetSharedMaterials(_materials);
			var cover = _materials.Count > 1 ? _materials[1] : null;
			if (cover != _cachedCoverMaterial) {
				Apply();
				return;
			}
			if (body != null && UnityEditor.EditorUtility.GetDirtyCount(body) != _cachedBodyDirtyCount) {
				Apply();
				return;
			}
			if (cover != null && UnityEditor.EditorUtility.GetDirtyCount(cover) != _cachedCoverDirtyCount) {
				Apply();
				return;
			}
			if (!_hasBodyLuminosity) {
				return;
			}
			var level = math.saturate(Intensity);
			var color = Color.linear;
			var tint = TintWithLamp ? math.saturate(LampTint) : 0f;
			var output = math.max(0f, Output) * InsertBrightness;
			if (!_appliedValid || level != _appliedLevel || color != _appliedColor || tint != _appliedTint || output != _appliedOutput
				|| SpillLight != _cachedSpillLight) {
				Apply();
				return;
			}
			for (var i = 0; i < BulbColorIds.Length; i++) {
				if (GetCurrentExtraBulbDrive(i) != _appliedBulbDrives[i]) {
					Apply();
					return;
				}
			}
			if (SpillLight != null && (_appliedSpillLumens != math.max(0f, SpillLumens)
				|| (_spillColorRangeInitialized && _appliedSpillRange != math.max(0.001f, SpillRange)))) {
				Apply();
			}
		}

		private void OnValidate()
		{
			UnityEditor.EditorApplication.delayCall += () => {
				if (this != null && isActiveAndEnabled) {
					Apply();
					UnityEditor.SceneView.RepaintAll();
				}
			};
		}
#endif
	}
}
