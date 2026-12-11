// Visual Pinball Engine
// Copyright (C) 2025 freezy and VPE Team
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
using UnityEngine;
using Logger = NLog.Logger;

namespace VisualPinball.Unity
{
	public enum MultiPlayMode
	{
		PlayInParallel,
		DoNotPlay,
		FadeOutPrevious,
		StopPrevious,
	}

	/// <summary>
	/// Base component for playing a <c>SoundAsset</c> using the public methods <c>Play</c> and <c>Stop</c>.
	/// </summary>
	[PackAs("Sound")]
	[AddComponentMenu("Pinball/Sound/Sound")]
	public class SoundComponent : EnableAfterAwakeComponent, IPackable
	{
		public SoundAsset SoundAsset;
		public MultiPlayMode MultiPlayMode;
		[Range(0f, 1f)] public float Volume = 1f;
		public SoundPriority Priority = SoundPriority.Medium;
		public float CalloutMaxQueueTime = -1;

		private struct VoiceRef
		{
			public SoundVoiceManager Manager;
			public SoundVoiceHandle Handle;
		}

		private CalloutCoordinator _calloutCoordinator;
		private MusicCoordinator _musicCoordinator;
		private SoundVoiceManager _voiceManager;
		private PcmAudioRenderer _pcmRenderer;
		private Transform _cachedParent;
		private int _pcmRendererVersion = -1;
		private readonly List<VoiceRef> _voices = new(4);
		private List<ISoundComponentSoundPlayer> _coordinatorPlayers;
		private readonly SoundPlaybackContext _playbackContext = new();

		protected static readonly Logger Logger = LogManager.GetCurrentClassLogger();
		private static readonly LogOncePerKey<int> CannotPlayLog = new();

		internal SoundVoiceManager VoiceManager => _voiceManager;

		internal int ActiveVoiceCount
		{
			get
			{
				PruneFinishedVoices();
				return _voices.Count;
			}
		}

		internal AudioSource GetActiveAudioSource(int index)
		{
			PruneFinishedVoices();
			if (index < 0 || index >= _voices.Count) {
				return null;
			}
			var voice = _voices[index];
			return voice.Manager != null ? voice.Manager.GetVoiceAudioSource(voice.Handle) : null;
		}

		internal SoundVoiceHandle GetActiveVoiceHandle(int index)
		{
			PruneFinishedVoices();
			if (index < 0 || index >= _voices.Count) {
				return default;
			}
			return _voices[index].Handle;
		}

		public bool IsPlayingOrRequestingSound()
		{
			var anyPlaying = false;
			for (var i = _voices.Count - 1; i >= 0; i--) {
				var voice = _voices[i];
				if (voice.Manager != null && voice.Manager.IsVoiceActive(voice.Handle)) {
					anyPlaying = true;
				} else {
					_voices.RemoveAt(i);
				}
			}

			if (_coordinatorPlayers != null) {
				for (var i = _coordinatorPlayers.Count - 1; i >= 0; i--) {
					if (_coordinatorPlayers[i].IsPlayingOrRequestingSound()) {
						anyPlaying = true;
					} else {
						_coordinatorPlayers[i].Dispose();
						_coordinatorPlayers.RemoveAt(i);
					}
				}
			}

			return anyPlaying;
		}

		#region Packaging

		public byte[] Pack() => SoundPackable.Pack(this);

		public byte[] PackReferences(Transform root, PackagedRefs refs, PackagedFiles files) =>
			SoundReferencesPackable.PackReferences(this, files);

		public void Unpack(byte[] bytes) => SoundPackable.Unpack(bytes, this);

		public void UnpackReferences(
			byte[] data,
			Transform root,
			PackagedRefs refs,
			PackagedFiles files
		) => SoundReferencesPackable.Unpack(data, this, files);

		#endregion

		protected override void OnEnableAfterAfterAwake()
		{
			base.OnEnableAfterAfterAwake();
			_calloutCoordinator = GetComponentInParent<CalloutCoordinator>();
			_musicCoordinator = GetComponentInParent<MusicCoordinator>();
			_pcmRendererVersion = -1;
			_pcmRenderer = null;
			GetPcmRenderer();
			// only sounds that need a coordinator care whether there is one
			if (SoundAsset is CalloutAsset && _calloutCoordinator == null) {
				Logger.Warn("Sound {Name} plays a callout, but there is no callout coordinator above it. It won't play.", name);
			}
			if (SoundAsset is MusicAsset && _musicCoordinator == null) {
				Logger.Warn("Sound {Name} plays music, but there is no music coordinator above it. It won't play.", name);
			}
		}

		protected virtual void OnTransformParentChanged()
		{
			_pcmRendererVersion = -1;
			_pcmRenderer = null;
			_cachedParent = null;
		}

		protected virtual void OnDisable()
		{
			_pcmRendererVersion = -1;
			// Deactivating the emitter hierarchy immediately silenced attached AudioSources;
			// disabling only the SoundComponent allowed looping voices to fade out.
			StopAllSounds(allowFade: gameObject.activeInHierarchy);
		}

		protected virtual void OnDestroy()
		{
			StopAllSounds(allowFade: false);
			_voices.Clear();
			if (_coordinatorPlayers != null) {
				for (var i = _coordinatorPlayers.Count - 1; i >= 0; i--) {
					_coordinatorPlayers[i].Dispose();
				}
				_coordinatorPlayers.Clear();
			}
			_voiceManager = null;
			_pcmRenderer = null;
			_cachedParent = null;
			_pcmRendererVersion = -1;
		}

		protected void StartSound() => StartSound(SoundAsset, 1f);

		protected virtual void StartSound(SoundAsset asset, float gain = 1f)
		{
			if (!isActiveAndEnabled)
			{
				if (CannotPlayLog.ShouldLog(UnityObjectId.Get(this))) {
					Logger.Warn("Cannot play sound component {Name}, it is disabled.", name);
				}
				return;
			}

			if (asset == null)
			{
				if (CannotPlayLog.ShouldLog(UnityObjectId.Get(this))) {
					Logger.Warn("Cannot play sound component {Name}, it has no sound asset. Assign it in the inspector.", name);
				}
				return;
			}

			if (asset is MusicAsset)
			{
				if (IsPlayingOrRequestingSound())
				{
					// We never want to have multiple active music requests. Makes no sense.
					StopAllSounds(allowFade: true);
				}
			}
			else if (EffectiveMultiPlayMode != MultiPlayMode.PlayInParallel && IsPlayingOrRequestingSound())
			{
				switch (EffectiveMultiPlayMode)
				{
					case MultiPlayMode.DoNotPlay:
						return;
					case MultiPlayMode.FadeOutPrevious:
						StopAllSounds(allowFade: true);
						break;
					case MultiPlayMode.StopPrevious:
						StopAllSounds(allowFade: false);
						break;
				}
			}

			if (asset is SoundEffectAsset effectAsset)
			{
				var manager = GetOrCreateVoiceManager();
				if (manager.TryPlay(this, effectAsset, gameObject, _playbackContext, Volume * gain, default, GetPcmRenderer(), out var handle)) {
					_voices.Add(new VoiceRef { Manager = manager, Handle = handle });
				}
				return;
			}

			if (_coordinatorPlayers != null) {
				PruneFinishedCoordinatorPlayers();
			}
			var player = CreateCoordinatorPlayer(asset, gain);
			player.StartSound(Volume * gain);
			_coordinatorPlayers ??= new List<ISoundComponentSoundPlayer>(2);
			_coordinatorPlayers.Add(player);
		}

		protected virtual void StartImpactSound(SoundEffectAsset asset, float gain, SoundEffectPlayback playback)
		{
			if (!isActiveAndEnabled || !asset || !playback.Clip || gain <= 0) return;
			var manager = GetOrCreateVoiceManager();
			if (manager.TryPlay(this, asset, gameObject, _playbackContext, Volume * gain, playback, GetPcmRenderer(), out var handle)) {
				_voices.Add(new VoiceRef { Manager = manager, Handle = handle });
			}
		}

		protected void StopAllSounds(bool allowFade)
		{
			for (var i = _voices.Count - 1; i >= 0; i--) {
				var voice = _voices[i];
				if (voice.Manager != null) {
					voice.Manager.StopVoice(voice.Handle, allowFade);
				} else {
					_voices.RemoveAt(i);
				}
			}
			if (_coordinatorPlayers != null) {
				for (var i = _coordinatorPlayers.Count - 1; i >= 0; i--) {
					var player = _coordinatorPlayers[i];
					player.StopSound(allowFade);
					if (!player.IsPlayingOrRequestingSound()) {
						player.Dispose();
						_coordinatorPlayers.RemoveAt(i);
					}
				}
			}
			// An explicitly stopped loop must be able to follow the next active mechanism state.
			// Keep cooldowns for one-shots and uninterrupted loop starts.
			if (!allowFade && SoundAsset is SoundEffectAsset { Loop: true } loop) {
				_playbackContext.Reset(loop);
			}
		}

		internal void OnVoiceReleased(SoundVoiceManager manager, SoundVoiceHandle handle)
		{
			for (var i = _voices.Count - 1; i >= 0; i--) {
				if (ReferenceEquals(_voices[i].Manager, manager) && _voices[i].Handle == handle) {
					_voices.RemoveAt(i);
					return;
				}
			}
		}

		internal SoundVoiceManager GetOrCreateVoiceManager()
		{
			var scene = gameObject.scene;
			if (_voiceManager != null && (_voiceManager.IsEditorManager || _voiceManager.ManagedScene == scene)) {
				return _voiceManager;
			}
			_voiceManager = SoundVoiceManager.GetOrCreate(scene);
			return _voiceManager;
		}

		internal PcmAudioRenderer GetPcmRenderer()
		{
			var version = PcmAudioRenderer.TopologyVersion;
			var parent = transform.parent;
			if (_pcmRendererVersion != version || !ReferenceEquals(_cachedParent, parent) || (!ReferenceEquals(_pcmRenderer, null) && _pcmRenderer == null)) {
				_pcmRenderer = GetComponentInParent<PcmAudioRenderer>();
				_pcmRendererVersion = version;
				_cachedParent = parent;
			}
			return _pcmRenderer;
		}

		private void PruneFinishedCoordinatorPlayers()
		{
			if (_coordinatorPlayers == null) {
				return;
			}
			for (var i = _coordinatorPlayers.Count - 1; i >= 0; i--) {
				if (!_coordinatorPlayers[i].IsPlayingOrRequestingSound()) {
					_coordinatorPlayers[i].Dispose();
					_coordinatorPlayers.RemoveAt(i);
				}
			}
		}

		private void PruneFinishedVoices()
		{
			for (var i = _voices.Count - 1; i >= 0; i--) {
				var voice = _voices[i];
				if (voice.Manager == null || !voice.Manager.IsVoiceActive(voice.Handle)) {
					_voices.RemoveAt(i);
				}
			}
		}

		protected virtual MultiPlayMode EffectiveMultiPlayMode => MultiPlayMode;

		private ISoundComponentSoundPlayer CreateCoordinatorPlayer(SoundAsset asset, float gain)
		{
			if (asset is CalloutAsset)
			{
				var request = new CalloutRequest(
					(CalloutAsset)asset,
					Priority,
					CalloutMaxQueueTime,
					Volume * gain
				);
				return new SoundComponentCalloutPlayer(request, _calloutCoordinator);
			}

			if (asset is MusicAsset)
			{
				var request = new MusicRequest((MusicAsset)asset, Priority, Volume * gain);
				return new SoundComponentMusicPlayer(request, _musicCoordinator);
			}

			throw new NotImplementedException(
				$"Unknown type of sound asset '{asset.GetType()}'"
			);
		}

		public virtual bool SupportsLoopingSoundAssets() => true;

		public virtual Type GetRequiredType() => null;
	}
}
