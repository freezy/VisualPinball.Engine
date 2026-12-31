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
	/// Where a table stands in a room. The object sits on the floor below the lockbar's centre, its forward axis
	/// (+Z) towards the backbox. The player turns and moves the whole room so that this point and heading coincide
	/// with the table's; the table never moves.
	/// </summary>
	[AddComponentMenu("Pinball/Room/Table Spot")]
	[PackAs("RoomTableSpot")]
	public class RoomTableSpotComponent : MonoBehaviour, IPackable
	{
		// Footprints drawn by the gizmo, in meters: a standard and a widebody cabinet, lockbar at the origin.
		public const float StandardWidth = 0.74f;
		public const float WidebodyWidth = 0.84f;
		public const float CabinetLength = 1.38f;
		public const float LockbarHeight = 0.93f;
		// the body's underside, and the backbox at the far end of the cabinet
		public const float BodyBottom = 0.53f;
		public const float BackboxDepth = 0.28f;
		public const float BackboxBottom = 1f;
		public const float BackboxHeight = 0.8f;
		// where the player stands in front of the lockbar
		public const float PlayerZoneDepth = 0.9f;
		public const float PlayerZoneWidth = 1.2f;

		[Tooltip("Stable id of the spot within the room.")]
		public string SpotId = "primary";

		[Tooltip("How the spot is called where the user picks one.")]
		public string Label = "Center";

		[Tooltip("The room's lighting is captured from the primary spot, and a table stands here unless the user picks another. Exactly one spot is primary.")]
		public bool Primary = true;

		#region Packaging

		public byte[] Pack() => PackageApi.Packer.Pack(new RoomTableSpotPackable {
			SpotId = SpotId,
			Label = Label,
			Primary = Primary,
		});

		public byte[] PackReferences(Transform root, PackagedRefs refs, PackagedFiles files) => null;

		public void Unpack(byte[] bytes)
		{
			var data = PackageApi.Packer.Unpack<RoomTableSpotPackable>(bytes);
			if (data == null) {
				return;
			}
			SpotId = data.SpotId;
			Label = data.Label;
			Primary = data.Primary;
		}

		public void UnpackReferences(byte[] bytes, Transform root, PackagedRefs refs, PackagedFiles files) { }

		#endregion

		#region Gizmos

		private void OnDrawGizmos()
		{
			var matrix = Gizmos.matrix;
			Gizmos.matrix = Matrix4x4.TRS(transform.position, Quaternion.Euler(0f, transform.eulerAngles.y, 0f), Vector3.one);

			// standard and widebody footprints, from the lockbar towards the backbox
			Gizmos.color = Primary ? new Color(1f, 0.55f, 0.1f, 0.9f) : new Color(1f, 0.8f, 0.4f, 0.7f);
			DrawFootprint(StandardWidth);
			Gizmos.color = new Color(Gizmos.color.r, Gizmos.color.g, Gizmos.color.b, 0.4f);
			DrawFootprint(WidebodyWidth);

			// the lockbar, at its height
			Gizmos.color = Color.white;
			Gizmos.DrawLine(new Vector3(-StandardWidth / 2f, LockbarHeight, 0f), new Vector3(StandardWidth / 2f, LockbarHeight, 0f));
			Gizmos.DrawLine(Vector3.zero, new Vector3(0f, LockbarHeight, 0f));

			// the body and the backbox at its far end, which the player looks at
			Gizmos.color = Primary ? new Color(1f, 0.55f, 0.1f, 0.5f) : new Color(1f, 0.8f, 0.4f, 0.4f);
			Gizmos.DrawWireCube(new Vector3(0f, (BodyBottom + LockbarHeight) / 2f, CabinetLength / 2f),
				new Vector3(StandardWidth, LockbarHeight - BodyBottom, CabinetLength));
			var backbox = new Vector3(0f, BackboxBottom + BackboxHeight / 2f, CabinetLength - BackboxDepth / 2f);
			var backboxSize = new Vector3(StandardWidth, BackboxHeight, BackboxDepth);
			Gizmos.color = new Color(1f, 0.55f, 0.1f, 0.25f);
			Gizmos.DrawCube(backbox, backboxSize);
			Gizmos.color = new Color(1f, 0.55f, 0.1f, 1f);
			Gizmos.DrawWireCube(backbox, backboxSize);

			// where the player stands
			Gizmos.color = new Color(0.3f, 0.8f, 1f, 0.5f);
			Gizmos.DrawWireCube(new Vector3(0f, 0f, -PlayerZoneDepth / 2f), new Vector3(PlayerZoneWidth, 0f, PlayerZoneDepth));

			// heading
			Gizmos.color = Color.yellow;
			Gizmos.DrawLine(new Vector3(0f, 0.01f, 0f), new Vector3(0f, 0.01f, 0.4f));
			Gizmos.matrix = matrix;
		}

		private static void DrawFootprint(float width)
		{
			Gizmos.DrawWireCube(new Vector3(0f, 0f, CabinetLength / 2f), new Vector3(width, 0f, CabinetLength));
		}

		#endregion
	}

	public class RoomTableSpotPackable
	{
		public string SpotId;
		public string Label;
		public bool Primary;
	}
}
