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
using System.IO;
using System.Text.RegularExpressions;
using Newtonsoft.Json;

namespace VisualPinball.Unity
{
	/// <summary>
	/// A room's descriptor, <c>room/manifest.json</c>: what the room is and where its table spots are. It is
	/// the room's own, so it travels with the <c>room/</c> subtree when a table embeds the room.
	/// </summary>
	public sealed class VpeRoomDescriptor
	{
		public const int CurrentVersion = 1;
		public const int MaxSpots = 16;
		private const int MaxText = 512;

		private static readonly Regex Id = new("^[a-z0-9][a-z0-9._-]{0,63}$");
		private static readonly Regex RoomIdPattern = new("^[0-9a-f]{32}$");

		public int Version = CurrentVersion;
		/// <summary>The room's id, a GUID as 32 lowercase hex digits, kept from export to export.</summary>
		public string RoomId;
		public string Title;
		/// <summary>The node id of the room's root in <c>room.glb</c>.</summary>
		public string RootNodeId;
		public List<Spot> Spots = new();
		/// <summary>Schema version per payload of the room, by payload name, like a package manifest's.</summary>
		public Dictionary<string, int> Schemas = new(StringComparer.Ordinal);
		/// <summary>A picture of the room, relative to <c>room/</c>, or null.</summary>
		public string Thumbnail;

		public sealed class Spot
		{
			public string Id;
			public string NodeId;
			public string Label;
			public bool Primary;
		}

		/// <summary>The spot a table stands at unless the user picks another.</summary>
		public Spot PrimarySpot => Spots?.Find(spot => spot.Primary);

		/// <summary>Parses and checks a descriptor. Throws <see cref="InvalidPackageException"/> for anything wrong.</summary>
		public static VpeRoomDescriptor Read(byte[] json)
		{
			VpeRoomDescriptor descriptor;
			try {
				descriptor = VpeIntegrity.ParseVersioned<VpeRoomDescriptor>(json, "version", VpeRoomSchemas.Descriptor, CurrentVersion, ignoreUnknownFields: true);
			} catch (Exception e) when (e is InvalidDataException or JsonException or ArgumentException or FormatException or OverflowException) {
				throw new InvalidPackageException("The room's descriptor can't be read: " + e.Message, e);
			}
			var error = descriptor.Validate();
			if (error != null) {
				throw new InvalidPackageException("The room's descriptor is invalid: " + error);
			}
			return descriptor;
		}

		/// <summary>What is wrong with the descriptor, or null.</summary>
		public string Validate()
		{
			if (Version != CurrentVersion) {
				return $"version {Version}, {CurrentVersion} expected";
			}
			if (RoomId == null || !RoomIdPattern.IsMatch(RoomId)) {
				return "the room id is no GUID";
			}
			if (string.IsNullOrEmpty(RootNodeId) || RootNodeId.Length > MaxText) {
				return "the root node id is missing";
			}
			if (Title?.Length > MaxText) {
				return "the title is too long";
			}
			if (Spots == null || Spots.Count == 0) {
				return "the room has no table spot";
			}
			if (Spots.Count > MaxSpots) {
				return $"the room has {Spots.Count} spots, at most {MaxSpots} are allowed";
			}
			var ids = new HashSet<string>(StringComparer.Ordinal);
			var primaries = 0;
			foreach (var spot in Spots) {
				if (spot == null || spot.Id == null || !Id.IsMatch(spot.Id)) {
					return $"the spot id '{spot?.Id}' isn't allowed (lowercase letters, digits, '.', '_' and '-')";
				}
				if (!ids.Add(spot.Id)) {
					return $"the spot id '{spot.Id}' is there twice";
				}
				if (string.IsNullOrEmpty(spot.NodeId) || spot.NodeId.Length > MaxText) {
					return $"the spot '{spot.Id}' has no node";
				}
				if (spot.Label?.Length > MaxText) {
					return $"the spot '{spot.Id}' has a label that is too long";
				}
				if (spot.Primary) {
					primaries++;
				}
			}
			if (primaries != 1) {
				return $"the room has {primaries} primary spots, one is needed";
			}
			if (Thumbnail != null && !VpeRoomPaths.IsEntry(Thumbnail)) {
				return $"the thumbnail '{Thumbnail}' isn't a path inside the room";
			}
			return null;
		}
	}

	/// <summary>The names of a room's own payloads, for schema checks and messages.</summary>
	public static class VpeRoomSchemas
	{
		/// <summary><c>room/manifest.json</c>.</summary>
		public const string Descriptor = "room";
		/// <summary><c>room/meta/environment.json</c>.</summary>
		public const string Environment = "environment";
	}

	/// <summary>Paths of a room's entries, relative to its <c>room/</c> folder.</summary>
	public static class VpeRoomPaths
	{
		private static readonly Regex Entry = new("^[A-Za-z0-9._-]+(/[A-Za-z0-9._-]+)*$");

		/// <summary>Whether a path names an entry inside the room: no root, no "..", no backslash.</summary>
		public static bool IsEntry(string path)
		{
			if (string.IsNullOrEmpty(path) || path.Length > 260 || !Entry.IsMatch(path)) {
				return false;
			}
			foreach (var part in path.Split('/')) {
				if (part == "." || part == "..") {
					return false;
				}
			}
			return true;
		}
	}
}
