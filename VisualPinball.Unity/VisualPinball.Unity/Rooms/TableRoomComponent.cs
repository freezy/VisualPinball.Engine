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
	/// The VR room a table comes with, for its export: an exported room (<c>.vpr</c>) the table carries, copied
	/// into the <c>.vpe</c> byte for byte, or else a built-in room the table asks for by name. Not packed itself:
	/// the package's manifest says it (<c>room</c>, <c>roomRef</c>).
	/// </summary>
	[DisallowMultipleComponent]
	[AddComponentMenu("Pinball/Room/Table Room")]
	public class TableRoomComponent : MonoBehaviour
	{
		[Tooltip("An exported room (.vpr) the table carries. Its path, absolute or relative to the project folder.")]
		public string RoomFile;

		[Tooltip("A built-in room the table asks for when it carries none, by its name (\"studio\", \"game-room\").")]
		public string BuiltInRoom;

		/// <summary>What the manifest's <c>roomRef</c> says, or null.</summary>
		public string RoomRef => string.IsNullOrWhiteSpace(BuiltInRoom) ? null : VpePackageKinds.BuiltInRoomPrefix + BuiltInRoom.Trim().ToLowerInvariant();
	}
}
