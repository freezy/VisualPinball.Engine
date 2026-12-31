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

using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace VisualPinball.Unity
{
	/// <summary>
	/// Manages the playback of a single music asset according to the <c>ShouldPlay</c> property
	/// controlled by <c>MusicCoordinator</c>. Always fades towards the desired state, unless
	/// <c>StartAtFullVolume</c> is true when starting.
	/// </summary>
	public class MusicPlayer : MonoBehaviour
	{
		/// <summary>
		/// Whether music may start now. Null (the default) lets it play while the application has the focus. The player
		/// sets it in VR, where the user still wears the headset when the desktop's mirror window loses the focus.
		/// <see cref="SoundAsset.HasStopped"/> asks it too.
		/// </summary>
		public static System.Func<bool> FocusGate { get; set; }

		[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
		private static void ResetFocusGate() => FocusGate = null;

		/// <summary>Whether sound may play now, as <see cref="FocusGate"/> says.</summary>
		internal static bool CanPlayNow() => FocusGate?.Invoke() ?? HasFocus();

		private static bool HasFocus()
		{
#if UNITY_EDITOR
			return EditorApplication.isFocused;
#else
			return Application.isFocused;
#endif
		}

		public enum AfterStopAction
		{
			None,
			DeleteSelf,
			DeleteGameObject,
		}

		public bool ShouldPlay { get; set; }
		public bool IsPlaying => SoundPlayback.IsPlaying(_audioSource);
		public bool StartAtFullVolume { get; set; }

		/// <summary>
		/// The volume specified in the <c>MusicRequest</c> received by <c>MusicCoordinator</c>
		/// </summary>
		public float RequestVolume { get; set; } = 1f;
		public MusicAsset MusicAsset { get; private set; }

		private AudioSource _audioSource;
		private float _fadeDuration;
		private AfterStopAction _afterStopAction;

		public void Init(MusicAsset musicAsset, float fadeDuration, AfterStopAction afterStopAction)
		{
			MusicAsset = musicAsset;
			_fadeDuration = fadeDuration;
			_afterStopAction = afterStopAction;
		}

		private void Start()
		{
			_audioSource = gameObject.AddComponent<AudioSource>();
			_audioSource.volume = 0f;
		}

		private void Update()
		{
			if (_audioSource == null)
			{
				Destroy(this);
				return;
			}

			var canPlay = _audioSource.isActiveAndEnabled && CanPlayNow();
			if (ShouldPlay && canPlay && !SoundPlayback.IsPlaying(_audioSource))
			{
				var oldVolume = _audioSource.volume;
				MusicAsset.ConfigureAudioSource(_audioSource);
				_audioSource.volume = StartAtFullVolume
					? MusicAsset.Volume * RequestVolume
					: oldVolume;
				SoundPlayback.Play(_audioSource, MusicAsset);
			}
			else if (!ShouldPlay && SoundPlayback.IsPlaying(_audioSource) && _audioSource.volume == 0f)
			{
				SoundPlayback.Stop(_audioSource);
				switch (_afterStopAction)
				{
					case AfterStopAction.None:
						break;
					case AfterStopAction.DeleteSelf:
						Destroy(this);
						break;
					case AfterStopAction.DeleteGameObject:
						Destroy(gameObject);
						break;
				}
				return;
			}

			var targetVolume = ShouldPlay ? MusicAsset.Volume * RequestVolume : 0f;
			if (_audioSource.volume != targetVolume)
			{
				if (_fadeDuration == 0f)
				{
					_audioSource.volume = targetVolume;
				}
				else
				{
					if (_audioSource.volume < targetVolume)
						_audioSource.volume += 1 / _fadeDuration * Time.deltaTime;
					else
						_audioSource.volume -= 1 / _fadeDuration * Time.deltaTime;
					_audioSource.volume = Mathf.Clamp(_audioSource.volume, 0f, MusicAsset.Volume);
				}
			}
		}

		private void OnDestroy()
		{
			SoundPlayback.Stop(_audioSource);
			if (_audioSource != null)
				Destroy(_audioSource);
		}
	}
}
