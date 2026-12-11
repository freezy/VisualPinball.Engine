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
using NLog;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = NLog.Logger;
#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
#endif

namespace VisualPinball.Unity
{
	public readonly struct SoundVoiceHandle : IEquatable<SoundVoiceHandle>
	{
		internal readonly int SlotIndex;
		internal readonly uint Generation;

		public bool IsValid => Generation != 0;

		internal SoundVoiceHandle(int slotIndex, uint generation)
		{
			SlotIndex = slotIndex;
			Generation = generation;
		}

		public bool Equals(SoundVoiceHandle other) => SlotIndex == other.SlotIndex && Generation == other.Generation;
		public override bool Equals(object obj) => obj is SoundVoiceHandle other && Equals(other);
		public override int GetHashCode() => unchecked((SlotIndex * 397) ^ (int)Generation);
		public static bool operator ==(SoundVoiceHandle left, SoundVoiceHandle right) => left.Equals(right);
		public static bool operator !=(SoundVoiceHandle left, SoundVoiceHandle right) => !left.Equals(right);
	}

	/// <summary>
	/// Central pool and frame ticker for <see cref="SoundEffectAsset"/> voices.
	/// Owns preallocated <see cref="AudioSource"/> instances so both central PCM rendering and
	/// Unity reference fallback share identical routing, mix, pause, fade, 3D position, and
	/// teardown semantics without per-hit GameObject/AudioSource/Task/CTS allocations.
	/// </summary>
	[DisallowMultipleComponent, DefaultExecutionOrder(100)]
	public sealed class SoundVoiceManager : MonoBehaviour
	{
		internal const int DefaultInitialPoolSize = 32;
		internal const int MaxPoolSize = 512;

		private sealed class SceneComparer : IEqualityComparer<Scene>
		{
			public static readonly SceneComparer Instance = new();
			public bool Equals(Scene x, Scene y) => x == y;
			public int GetHashCode(Scene obj) => obj.GetHashCode();
		}

		private enum VoicePhase : byte
		{
			Idle,
			FadingIn,
			Playing,
			FadingOut,
		}

		private struct VoiceSlot
		{
			public uint Generation;
			public bool Active;
			public AudioSource Source;
			public Transform VoiceTransform;
			public Transform FollowTransform;
			public GameObject EmitterGameObject;
			public bool HasFollowTransform;
			public SoundComponent Owner;
			public VoicePhase Phase;
			public bool IsLoop;
			public bool IsMechanical;
			public float FadeFrom;
			public float FadeTo;
			public float FadeDuration;
			public float FadeElapsed;
			public float FadeOutTime;
			public int ActiveListIndex;
		}

		private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
		private static readonly LogOncePerKey<string> InvalidAssetLog = new();
		private static readonly Dictionary<Scene, SoundVoiceManager> SceneManagers = new(SceneComparer.Instance);
		private static readonly List<SoundVoiceManager> ActiveManagers = new(4);
		private static Scene _lastScene;
		private static SoundVoiceManager _lastManager;
#if UNITY_EDITOR
		private static SoundVoiceManager _editorManager;

		static SoundVoiceManager()
		{
			EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
		}

		private static void OnPlayModeStateChanged(PlayModeStateChange state)
		{
			if (state == PlayModeStateChange.ExitingEditMode) {
				DestroyEditorManager();
			} else if (state == PlayModeStateChange.EnteredEditMode) {
				SceneManagers.Clear();
				ActiveManagers.Clear();
				_lastScene = default;
				_lastManager = null;
			}
		}

		private static void DestroyEditorManager()
		{
			if (_editorManager != null) {
				var go = _editorManager.gameObject;
				_editorManager = null;
				if (go != null) {
					DestroyImmediate(go);
				}
			}
		}
#endif

		[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
		private static void ResetStatics()
		{
			SceneManagers.Clear();
			ActiveManagers.Clear();
			_lastScene = default;
			_lastManager = null;
#if UNITY_EDITOR
			_editorManager = null;
#endif
		}

		private VoiceSlot[] _slots = Array.Empty<VoiceSlot>();
		private int _createdCount;
		private readonly List<int> _activeIndices = new(DefaultInitialPoolSize);
		private readonly Stack<int> _freeSlots = new(DefaultInitialPoolSize);
		private bool _destroying;
		private bool _isEditorManager;
#if UNITY_EDITOR
		private EditorApplication.CallbackFunction _editorTickDelegate;
		private bool _editorUpdateSubscribed;
		private double _lastEditorTickTime;
#endif

		internal Scene ManagedScene { get; private set; }
		internal bool IsEditorManager => _isEditorManager;
		internal int ActiveVoiceCount => _activeIndices.Count;
		internal int PooledVoiceCount => _freeSlots.Count;
		internal int TotalCreatedAudioSources { get; private set; }
		internal int TotalDestroyedAudioSources { get; private set; }

		internal static SoundVoiceManager GetOrCreate(Scene scene)
		{
#if UNITY_EDITOR
			if (!Application.isPlaying) {
				if (_editorManager != null) {
					return _editorManager;
				}
				var editorGo = new GameObject("VPE Sound Voice Manager (Editor)") {
					hideFlags = HideFlags.HideAndDontSave,
				};
				_editorManager = editorGo.AddComponent<SoundVoiceManager>();
				_editorManager._isEditorManager = true;
				_editorManager.ManagedScene = default;
				_editorManager.WarmUp(DefaultInitialPoolSize);
				_editorManager.EnsureEditorUpdateSubscribed();
				ActiveManagers.Add(_editorManager);
				return _editorManager;
			}
#endif
			if (_lastManager != null && _lastScene == scene) {
				return _lastManager;
			}
			if (SceneManagers.TryGetValue(scene, out var existing) && existing != null) {
				_lastScene = scene;
				_lastManager = existing;
				return existing;
			}

			var go = new GameObject("VPE Sound Voice Manager");
			if (scene.IsValid() && scene.isLoaded) {
				SceneManager.MoveGameObjectToScene(go, scene);
			}
			var manager = go.AddComponent<SoundVoiceManager>();
			manager.ManagedScene = scene;
			manager.WarmUp(DefaultInitialPoolSize);
			SceneManagers[scene] = manager;
			ActiveManagers.Add(manager);
			_lastScene = scene;
			_lastManager = manager;
			return manager;
		}

		internal static void SyncAllFollowPositions()
		{
			for (var i = ActiveManagers.Count - 1; i >= 0; i--) {
				var manager = ActiveManagers[i];
				if (manager != null && manager._activeIndices.Count > 0) {
					manager.SyncFollowPositions();
				}
			}
		}

		internal static void ShutdownAll()
		{
			var managers = new List<SoundVoiceManager>(SceneManagers.Values);
			SceneManagers.Clear();
			_lastScene = default;
			_lastManager = null;
			for (var i = 0; i < managers.Count; i++) {
				var manager = managers[i];
				if (manager != null) {
					DestroyUnityObject(manager.gameObject);
				}
			}
#if UNITY_EDITOR
			DestroyEditorManager();
#endif
			ActiveManagers.Clear();
		}

		internal void WarmUp(int targetCount)
		{
			if (_destroying) {
				return;
			}
			var clamped = math.clamp(targetCount, 0, MaxPoolSize);
			if (clamped <= _createdCount) {
				return;
			}
			EnsureSlotCapacity(clamped);
			while (_createdCount < clamped) {
				CreateSlot(_createdCount);
				_freeSlots.Push(_createdCount);
				_createdCount++;
			}
		}

		internal bool TryPlay(
			SoundComponent owner,
			SoundEffectAsset asset,
			GameObject audioObj,
			SoundPlaybackContext context,
			float volume,
			SoundEffectPlayback playback,
			PcmAudioRenderer pcmRenderer,
			out SoundVoiceHandle handle
		)
		{
			handle = default;
			if (_destroying || asset == null || audioObj == null) {
				return false;
			}

			// A sound asset without clips is the table's problem, not a bug: say so once, then skip it.
			if (!asset.IsValid()) {
				if (InvalidAssetLog.ShouldLog(asset.name)) {
					Logger.Warn("Sound effect {Name} has no audio clips and won't play.", asset.name);
				}
				return false;
			}

			var now = Time.unscaledTime;
			var checkCooldown = !playback.BypassCooldown && context != null;
			if (checkCooldown && !context.CanStart(asset, now, asset.Cooldown)) {
				return false;
			}

			if (!TryRentSlot(out var slotIndex)) {
				return false;
			}

			if (checkCooldown) {
				context.RecordStart(asset, now);
			}

			ref var slot = ref _slots[slotIndex];
			var source = EnsureSlotAudioSource(ref slot);
			if (source == null) {
				_freeSlots.Push(slotIndex);
				return false;
			}

			ResetAudioSource(source);

			if (playback.Position.HasValue) {
				slot.VoiceTransform.position = playback.Position.Value;
				slot.FollowTransform = null;
				slot.EmitterGameObject = null;
				slot.HasFollowTransform = false;
			} else {
				var targetTransform = audioObj.transform;
				slot.VoiceTransform.position = targetTransform.position;
				slot.FollowTransform = targetTransform;
				slot.EmitterGameObject = audioObj;
				slot.HasFollowTransform = true;
			}

			try {
				asset.ConfigureAudioSource(source);
				if (playback.Clip != null) {
					source.clip = playback.Clip;
				}
				if (playback.Pitch > 0f) {
					source.pitch *= playback.Pitch;
				}
			} catch (Exception e) {
				Logger.Error(e, "Cannot play sound effect {Name}.", asset.name);
				AbortRent(slotIndex, source);
				return false;
			}

			// Re-acquire ref after virtual ConfigureAudioSource in case it re-entrantly resized _slots.
			slot = ref _slots[slotIndex];
			if (_destroying || source == null || source.clip == null) {
				AbortRent(slotIndex, source);
				return false;
			}

			var mechanical = Application.isPlaying && asset.Type == SoundEffectType.Mechanical;
#if UNITY_EDITOR
			mechanical &= !EditorSceneManager.IsPreviewScene(audioObj.scene);
#endif
			if (mechanical) {
				MechanicalSoundGain.Register(source);
			}

			var level = MechanicalSoundGain.AuthoredLevel(source) * volume;
			var fadeIn = asset.Loop && asset.FadeInTime > 0f;
			// A fading loop starts silent: the central mixer takes the level the moment it starts the voice.
			MechanicalSoundGain.SetAuthoredLevel(source, fadeIn ? 0f : level);

			source.enabled = true;
			SoundPlayback.Play(source, asset, pcmRenderer);

			if (slot.Generation == 0) {
				slot.Generation = 1;
			}
			slot.Active = true;
			slot.Owner = owner;
			slot.IsLoop = asset.Loop;
			slot.IsMechanical = mechanical;
			slot.FadeOutTime = asset.FadeOutTime;
			if (fadeIn) {
				slot.Phase = VoicePhase.FadingIn;
				slot.FadeFrom = 0f;
				slot.FadeTo = level;
				slot.FadeDuration = asset.FadeInTime;
				slot.FadeElapsed = 0f;
			} else {
				slot.Phase = VoicePhase.Playing;
				slot.FadeFrom = 0f;
				slot.FadeTo = 0f;
				slot.FadeDuration = 0f;
				slot.FadeElapsed = 0f;
			}

			slot.ActiveListIndex = _activeIndices.Count;
			_activeIndices.Add(slotIndex);
			handle = new SoundVoiceHandle(slotIndex, slot.Generation);

			return true;
		}

		internal bool IsVoiceActive(SoundVoiceHandle handle)
		{
			if (handle.Generation == 0 || (uint)handle.SlotIndex >= (uint)_slots.Length) {
				return false;
			}
			ref var slot = ref _slots[handle.SlotIndex];
			return slot.Active && slot.Generation == handle.Generation;
		}

		internal AudioSource GetVoiceAudioSource(SoundVoiceHandle handle)
		{
			return IsVoiceActive(handle) ? _slots[handle.SlotIndex].Source : null;
		}

		internal void StopVoice(SoundVoiceHandle handle, bool allowFade)
		{
			if (!IsVoiceActive(handle)) {
				return;
			}

			ref var slot = ref _slots[handle.SlotIndex];
			if (allowFade && slot.IsLoop && slot.FadeOutTime > 0f) {
				if (slot.Phase == VoicePhase.FadingOut) {
					return;
				}
				var source = slot.Source;
				if (source == null) {
					ReleaseSlot(handle.SlotIndex);
					return;
				}
				slot.Phase = VoicePhase.FadingOut;
				slot.FadeFrom = MechanicalSoundGain.AuthoredLevel(source);
				slot.FadeTo = 0f;
				slot.FadeDuration = slot.FadeOutTime;
				slot.FadeElapsed = 0f;
				return;
			}

			ReleaseSlot(handle.SlotIndex);
		}

		private void Update()
		{
			if (!Application.isPlaying) {
				return;
			}
			Tick(Time.deltaTime);
		}

		private void LateUpdate()
		{
			if (!Application.isPlaying || _activeIndices.Count == 0) {
				return;
			}
			SyncFollowPositions();
		}

		internal void SyncFollowPositions()
		{
			for (var i = 0; i < _activeIndices.Count; i++) {
				ref var slot = ref _slots[_activeIndices[i]];
				if (!slot.HasFollowTransform) {
					continue;
				}
				if (slot.FollowTransform != null) {
					slot.VoiceTransform.position = slot.FollowTransform.position;
				} else {
					slot.HasFollowTransform = false;
				}
			}
		}

		internal void Tick(float deltaTime)
		{
			if (_activeIndices.Count == 0) {
				return;
			}
			deltaTime = math.max(0f, deltaTime);
			var listenerPaused = AudioListener.pause;

			for (var i = _activeIndices.Count - 1; i >= 0; i--) {
				var slotIndex = _activeIndices[i];
				ref var slot = ref _slots[slotIndex];
				var source = slot.Source;
				if (source == null) {
					ReleaseSlot(slotIndex);
					continue;
				}

				if (slot.HasFollowTransform) {
					if (slot.EmitterGameObject == null || !slot.EmitterGameObject.activeInHierarchy) {
						ReleaseSlot(slotIndex);
						continue;
					}
					if (slot.FollowTransform != null) {
						slot.VoiceTransform.position = slot.FollowTransform.position;
					} else {
						slot.HasFollowTransform = false;
					}
				}

				var paused = SoundPlayback.IsPaused(source) || (listenerPaused && !source.ignoreListenerPause);
				if (!paused && SoundAsset.HasStopped(source)) {
					ReleaseSlot(slotIndex);
					continue;
				}

				if (slot.Phase == VoicePhase.FadingIn) {
					slot.FadeElapsed += deltaTime;
					var progress = slot.FadeDuration > 0f ? math.saturate(slot.FadeElapsed / slot.FadeDuration) : 1f;
					MechanicalSoundGain.SetAuthoredLevel(source, math.lerp(slot.FadeFrom, slot.FadeTo, progress));
					if (progress >= 1f) {
						slot.Phase = VoicePhase.Playing;
					}
				} else if (slot.Phase == VoicePhase.FadingOut) {
					slot.FadeElapsed += deltaTime;
					var progress = slot.FadeDuration > 0f ? math.saturate(slot.FadeElapsed / slot.FadeDuration) : 1f;
					MechanicalSoundGain.SetAuthoredLevel(source, math.lerp(slot.FadeFrom, 0f, progress));
					if (progress >= 1f) {
						ReleaseSlot(slotIndex);
					}
				}
			}
		}

		private void AbortRent(int slotIndex, AudioSource source)
		{
			ref var slot = ref _slots[slotIndex];
			if (source != null) {
				ResetAudioSource(source);
				source.enabled = false;
			}
			slot.FollowTransform = null;
			slot.EmitterGameObject = null;
			slot.HasFollowTransform = false;
			if (!_destroying) {
				_freeSlots.Push(slotIndex);
			}
		}

		private bool TryRentSlot(out int slotIndex)
		{
			if (_freeSlots.Count > 0) {
				slotIndex = _freeSlots.Pop();
				return true;
			}
			if (_createdCount < MaxPoolSize) {
				EnsureSlotCapacity(_createdCount + 1);
				slotIndex = _createdCount;
				CreateSlot(slotIndex);
				_createdCount++;
				return true;
			}
			if (_activeIndices.Count > 0) {
				var victimSlot = SelectStealCandidate();
				if (victimSlot >= 0) {
					ReleaseSlot(victimSlot);
					if (_freeSlots.Count > 0) {
						slotIndex = _freeSlots.Pop();
						return true;
					}
				}
			}
			slotIndex = -1;
			return false;
		}

		private int SelectStealCandidate()
		{
			var nonLoopCandidate = -1;
			for (var i = 0; i < _activeIndices.Count; i++) {
				var candidate = _activeIndices[i];
				ref var slot = ref _slots[candidate];
				if (slot.Phase == VoicePhase.FadingOut) {
					return candidate;
				}
				if (nonLoopCandidate < 0 && !slot.IsLoop) {
					nonLoopCandidate = candidate;
				}
			}
			// Never evict an active non-fading loop (e.g. a held mechanism loop whose predicate remains active).
			return nonLoopCandidate;
		}

		private void EnsureSlotCapacity(int required)
		{
			if (_slots.Length >= required) {
				return;
			}
			var nextSize = _slots.Length == 0 ? DefaultInitialPoolSize : _slots.Length;
			while (nextSize < required) {
				nextSize = math.min(nextSize * 2, MaxPoolSize);
			}
			Array.Resize(ref _slots, nextSize);
		}

		private void CreateSlot(int slotIndex)
		{
			var go = new GameObject("Pooled Voice");
			if (_isEditorManager) {
				go.hideFlags = HideFlags.HideAndDontSave;
			}
			go.transform.SetParent(transform, false);
			var source = go.AddComponent<AudioSource>();
			source.playOnAwake = false;
			source.enabled = false;
			TotalCreatedAudioSources++;

			_slots[slotIndex] = new VoiceSlot {
				Generation = 1,
				Source = source,
				VoiceTransform = go.transform,
				ActiveListIndex = -1,
			};
		}

		private AudioSource EnsureSlotAudioSource(ref VoiceSlot slot)
		{
			if (slot.Source != null) {
				return slot.Source;
			}
			var go = new GameObject("Pooled Voice");
			if (_isEditorManager) {
				go.hideFlags = HideFlags.HideAndDontSave;
			}
			go.transform.SetParent(transform, false);
			var source = go.AddComponent<AudioSource>();
			source.playOnAwake = false;
			source.enabled = false;
			TotalCreatedAudioSources++;
			slot.Source = source;
			slot.VoiceTransform = go.transform;
			return source;
		}

		private void ReleaseSlot(int slotIndex)
		{
			ref var slot = ref _slots[slotIndex];
			if (!slot.Active) {
				return;
			}

			var handle = new SoundVoiceHandle(slotIndex, slot.Generation);
			var owner = slot.Owner;
			var source = slot.Source;

			slot.Active = false;
			slot.Generation++;
			if (slot.Generation == 0) {
				slot.Generation = 1;
			}
			slot.Owner = null;
			slot.FollowTransform = null;
			slot.EmitterGameObject = null;
			slot.HasFollowTransform = false;
			slot.Phase = VoicePhase.Idle;

			var activeIndex = slot.ActiveListIndex;
			var lastActiveIndex = _activeIndices.Count - 1;
			if (activeIndex >= 0 && activeIndex <= lastActiveIndex) {
				if (activeIndex != lastActiveIndex) {
					var movedSlotIndex = _activeIndices[lastActiveIndex];
					_activeIndices[activeIndex] = movedSlotIndex;
					_slots[movedSlotIndex].ActiveListIndex = activeIndex;
				}
				_activeIndices.RemoveAt(lastActiveIndex);
			}
			slot.ActiveListIndex = -1;

			if (!ReferenceEquals(source, null)) {
				MechanicalSoundGain.Unregister(source);
				SoundPlayback.Stop(source);
			}
			if (source != null) {
				source.clip = null;
				source.outputAudioMixerGroup = null;
				source.enabled = false;
			} else {
				slot.Source = null;
				slot.VoiceTransform = null;
			}

			if (!_destroying) {
				_freeSlots.Push(slotIndex);
			}

			owner?.OnVoiceReleased(this, handle);
		}

		internal static void ResetAudioSource(AudioSource source)
		{
			source.clip = null;
			source.outputAudioMixerGroup = null;
			source.mute = false;
			source.bypassEffects = false;
			source.bypassListenerEffects = false;
			source.bypassReverbZones = false;
			source.playOnAwake = false;
			source.loop = false;
			source.priority = 128;
			source.volume = 1f;
			source.pitch = 1f;
			source.panStereo = 0f;
			source.spatialBlend = 0f;
			source.reverbZoneMix = 1f;
			source.dopplerLevel = 1f;
			source.spread = 0f;
			source.rolloffMode = AudioRolloffMode.Logarithmic;
			source.minDistance = 1f;
			source.maxDistance = 500f;
			source.ignoreListenerVolume = false;
			source.ignoreListenerPause = false;
			source.spatialize = false;
			source.spatializePostEffects = false;
		}

		private void OnDestroy()
		{
			_destroying = true;
#if UNITY_EDITOR
			UnsubscribeEditorUpdate();
			if (_editorManager == this) {
				_editorManager = null;
			}
#endif
			if (_lastManager == this) {
				_lastManager = null;
				_lastScene = default;
			}
			if (SceneManagers.TryGetValue(ManagedScene, out var mapped) && mapped == this) {
				SceneManagers.Remove(ManagedScene);
			}
			ActiveManagers.Remove(this);

			for (var i = _activeIndices.Count - 1; i >= 0; i--) {
				ReleaseSlot(_activeIndices[i]);
			}
			_activeIndices.Clear();
			_freeSlots.Clear();

			for (var i = 0; i < _createdCount; i++) {
				var voiceTransform = _slots[i].VoiceTransform;
				if (voiceTransform != null) {
					TotalDestroyedAudioSources++;
					DestroyUnityObject(voiceTransform.gameObject);
				}
				_slots[i] = default;
			}
			_createdCount = 0;
		}

		private static void DestroyUnityObject(UnityEngine.Object obj)
		{
			if (obj == null) {
				return;
			}
			if (Application.isPlaying) {
				Destroy(obj);
			} else {
				DestroyImmediate(obj);
			}
		}

#if UNITY_EDITOR
		private void EnsureEditorUpdateSubscribed()
		{
			if (_editorUpdateSubscribed) {
				return;
			}
			_editorTickDelegate ??= TickEditor;
			_editorUpdateSubscribed = true;
			_lastEditorTickTime = EditorApplication.timeSinceStartup;
			EditorApplication.update += _editorTickDelegate;
		}

		private void UnsubscribeEditorUpdate()
		{
			if (!_editorUpdateSubscribed) {
				return;
			}
			_editorUpdateSubscribed = false;
			if (_editorTickDelegate != null) {
				EditorApplication.update -= _editorTickDelegate;
			}
		}

		private void TickEditor()
		{
			if (this == null || _destroying) {
				UnsubscribeEditorUpdate();
				return;
			}
			var now = EditorApplication.timeSinceStartup;
			var dt = _lastEditorTickTime > 0 ? (float)(now - _lastEditorTickTime) : 0f;
			_lastEditorTickTime = now;
			if (_activeIndices.Count == 0) {
				return;
			}
			Tick(dt);
		}
#endif
	}
}
