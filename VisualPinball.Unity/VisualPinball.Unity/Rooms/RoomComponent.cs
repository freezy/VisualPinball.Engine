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
	/// <summary>How much a room may cost to render, which its validation measures it against.</summary>
	public enum RoomBudgetTier
	{
		/// <summary>A few hundred triangles, no lightmaps: the fallback room and low-end machines.</summary>
		Light,
		/// <summary>The VR budget: about 300k triangles, 256 MB of textures, 4 lights, 4 lightmaps, 4 probes.</summary>
		Standard,
	}

	/// <summary>
	/// The root of a VR room (a <c>.vpr</c>): a small, mostly static scene with baked lighting and one or more
	/// spots a table stands at. It knows nothing about tables.
	/// </summary>
	[AddComponentMenu("Pinball/Room/Room")]
	[DisallowMultipleComponent]
	[PackAs("Room")]
	public class RoomComponent : MonoBehaviour, IPackable
	{
		[Tooltip("Stable id of the room, kept from export to export (a GUID).")]
		public string RoomId;

		public string Title = "Room";
		public string Author;
		[Tooltip("The license of the room and everything in it, for example CC0-1.0.")]
		public string License;
		[TextArea]
		public string Description;
		[Tooltip("The room's own version, major.minor.patch.")]
		public string Version = "1.0.0";
		public RoomBudgetTier BudgetTier = RoomBudgetTier.Standard;

		/// <summary>A new id when the room has none, as a freshly made or duplicated room needs.</summary>
		public void EnsureId()
		{
			if (!IsValidId(RoomId)) {
				RoomId = Guid.NewGuid().ToString("N");
			}
		}

		/// <summary>Whether an id is a GUID in its 32-digit form, lowercase.</summary>
		public static bool IsValidId(string id)
		{
			if (string.IsNullOrEmpty(id) || id.Length != 32) {
				return false;
			}
			foreach (var c in id) {
				if (!(c >= '0' && c <= '9' || c >= 'a' && c <= 'f')) {
					return false;
				}
			}
			return true;
		}

		#region Packaging

		public byte[] Pack() => PackageApi.Packer.Pack(new RoomPackable {
			RoomId = RoomId,
			Title = Title,
			Author = Author,
			License = License,
			Description = Description,
			Version = Version,
			BudgetTier = BudgetTier,
		});

		public byte[] PackReferences(Transform root, PackagedRefs refs, PackagedFiles files) => null;

		public void Unpack(byte[] bytes)
		{
			var data = PackageApi.Packer.Unpack<RoomPackable>(bytes);
			if (data == null) {
				return;
			}
			RoomId = data.RoomId;
			Title = data.Title;
			Author = data.Author;
			License = data.License;
			Description = data.Description;
			Version = data.Version;
			BudgetTier = data.BudgetTier;
		}

		public void UnpackReferences(byte[] bytes, Transform root, PackagedRefs refs, PackagedFiles files) { }

		#endregion
	}

	public class RoomPackable
	{
		public string RoomId;
		public string Title;
		public string Author;
		public string License;
		public string Description;
		public string Version;
		public RoomBudgetTier BudgetTier;
	}
}
