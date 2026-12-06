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
using UnityEngine;

namespace VisualPinball.Unity
{
	/// <summary>
	/// A looping sound of the room (a fridge's hum, rain on a window, a far-away crowd), where this object is. The
	/// player plays it while the room is shown, through its own audio rather than a table's.
	/// </summary>
	[AddComponentMenu("Pinball/Room/Ambience")]
	[PackAs("RoomAmbience")]
	public class RoomAmbienceComponent : MonoBehaviour, IPackable
	{
		[Tooltip("The sound, played in a loop.")]
		public SoundAsset Sound;

		[Range(0f, 1f)]
		public float Volume = 0.5f;

		[Tooltip("Heard from where this object is (on), or the same everywhere (off).")]
		public bool Spatial = true;

		[Tooltip("Up to this distance, in meters, the sound is as loud as it gets.")]
		public float MinDistance = 1f;

		[Tooltip("From this distance, in meters, the sound gets no quieter.")]
		public float MaxDistance = 15f;

		/// <summary>Sets an audio source up to play the ambience, without starting it.</summary>
		public void ConfigureAudioSource(AudioSource source)
		{
			if (Sound != null && Sound.IsValid()) {
				Sound.ConfigureAudioSource(source);
			}
			source.loop = true;
			source.playOnAwake = false;
			source.volume = Volume;
			source.spatialBlend = Spatial ? 1f : 0f;
			source.rolloffMode = AudioRolloffMode.Logarithmic;
			source.minDistance = Mathf.Max(0.01f, MinDistance);
			source.maxDistance = Mathf.Max(source.minDistance, MaxDistance);
		}

		#region Packaging

		public byte[] Pack() => PackageApi.Packer.Pack(new RoomAmbiencePackable {
			Volume = Volume,
			Spatial = Spatial,
			MinDistance = MinDistance,
			MaxDistance = MaxDistance,
		});

		public byte[] PackReferences(Transform root, PackagedRefs refs, PackagedFiles files)
		{
			if (!Sound) {
				return Array.Empty<byte>();
			}
			return PackageApi.Packer.Pack(new RoomAmbienceReferencesPackable {
				SoundAssetRef = files.AddAsset(Sound),
			});
		}

		public void Unpack(byte[] bytes)
		{
			var data = PackageApi.Packer.Unpack<RoomAmbiencePackable>(bytes);
			if (data == null) {
				return;
			}
			Volume = data.Volume;
			Spatial = data.Spatial;
			MinDistance = data.MinDistance;
			MaxDistance = data.MaxDistance;
		}

		public void UnpackReferences(byte[] bytes, Transform root, PackagedRefs refs, PackagedFiles files)
		{
			if (bytes == null || bytes.Length == 0) {
				return;
			}
			var data = PackageApi.Packer.Unpack<RoomAmbienceReferencesPackable>(bytes);
			Sound = files.GetAsset<SoundAsset>(data.SoundAssetRef);
		}

		#endregion

		private void OnDrawGizmosSelected()
		{
			if (!Spatial) {
				return;
			}
			Gizmos.color = new Color(0.4f, 0.9f, 0.5f, 0.6f);
			Gizmos.DrawWireSphere(transform.position, MinDistance);
			Gizmos.color = new Color(0.4f, 0.9f, 0.5f, 0.25f);
			Gizmos.DrawWireSphere(transform.position, MaxDistance);
		}
	}

	public class RoomAmbiencePackable
	{
		public float Volume;
		public bool Spatial;
		public float MinDistance;
		public float MaxDistance;
	}

	public struct RoomAmbienceReferencesPackable
	{
		public int SoundAssetRef;
	}
}
