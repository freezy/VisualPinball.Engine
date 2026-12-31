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

using UnityEngine;

namespace VisualPinball.Unity
{
	/// <summary>
	/// Where the table browser's carousel stands in the room (optional): its centre on the floor, facing along
	/// its forward axis (+Z) towards the user. Without one, the player places it in front of the primary spot.
	/// </summary>
	[AddComponentMenu("Pinball/Room/Browser Spot")]
	[DisallowMultipleComponent]
	[PackAs("RoomBrowserSpot")]
	public class RoomBrowserSpotComponent : MonoBehaviour, IPackable
	{
		[Tooltip("How wide the carousel may get, in meters.")]
		public float Width = 3f;

		#region Packaging

		public byte[] Pack() => PackageApi.Packer.Pack(new RoomBrowserSpotPackable { Width = Width });

		public byte[] PackReferences(Transform root, PackagedRefs refs, PackagedFiles files) => null;

		public void Unpack(byte[] bytes)
		{
			var data = PackageApi.Packer.Unpack<RoomBrowserSpotPackable>(bytes);
			if (data != null) {
				Width = data.Width;
			}
		}

		public void UnpackReferences(byte[] bytes, Transform root, PackagedRefs refs, PackagedFiles files) { }

		#endregion

		private void OnDrawGizmos()
		{
			var matrix = Gizmos.matrix;
			Gizmos.matrix = Matrix4x4.TRS(transform.position, Quaternion.Euler(0f, transform.eulerAngles.y, 0f), Vector3.one);
			Gizmos.color = new Color(0.7f, 0.5f, 1f, 0.8f);
			Gizmos.DrawWireCube(new Vector3(0f, 1.2f, 0f), new Vector3(Width, 1.6f, 0.05f));
			Gizmos.DrawLine(new Vector3(0f, 0.01f, 0f), new Vector3(0f, 0.01f, 0.5f));
			Gizmos.matrix = matrix;
		}
	}

	public class RoomBrowserSpotPackable
	{
		public float Width;
	}
}
