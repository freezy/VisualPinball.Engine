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
using Newtonsoft.Json;
using NLog;
using Logger = NLog.Logger;

namespace VisualPinball.Unity
{
	/// <summary>
	/// Root-level <c>manifest.json</c> of a .vpe package.
	///
	/// The manifest is the entry point for any reader: it identifies the file as a VPE table
	/// package, declares the container format version, the schema version of each payload, and
	/// the component types a full restore requires. A file without a manifest is not a valid
	/// .vpe package; readers refuse it.
	///
	/// Versioning policy: <see cref="FormatVersion"/> only changes when the container layout
	/// changes incompatibly (folder structure, node addressing). Individual payload schemas
	/// evolve independently through <see cref="Schemas"/>; readers must check the schema version
	/// of a payload before parsing it and skip (with a warning) versions they don't know.
	/// </summary>
	[Serializable]
	public class VpePackageManifest
	{
		/// <summary>Container format version. See <see cref="PackageApi.FormatVersion"/>.</summary>
		public int FormatVersion = PackageApi.FormatVersion;

		/// <summary>Free-form identifier of the writing tool, for diagnostics only.</summary>
		public string WrittenBy;

		/// <summary>
		/// What the package is, <see cref="VpePackageKinds.Table"/> (.vpe) or <see cref="VpePackageKinds.Room"/>
		/// (.vpr). Each reader refuses the other kind. Tables written before rooms existed have none, which
		/// reads as a table.
		/// </summary>
		public string Kind;

		/// <summary>
		/// A table's own room: the path of the embedded room's descriptor (<see cref="VpePackageKinds.EmbeddedRoomDescriptor"/>),
		/// or null. Only tables have it.
		/// </summary>
		[JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
		public string Room;

		/// <summary>A built-in room the table asks for, <c>builtin:&lt;id&gt;</c>, or null. Only tables have it.</summary>
		[JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
		public string RoomRef;

		/// <summary>
		/// Node id (glTF <c>extras.vpeId</c> in table.glb) of the table root. Readers anchor the
		/// restored component hierarchy here instead of guessing the root from the scene. A room
		/// names its root in its descriptor instead.
		/// </summary>
		public string RootNodeId;

		/// <summary>Schema version per payload, keyed by <see cref="VpePackageSchemas"/> names.</summary>
		public Dictionary<string, int> Schemas = new();

		/// <summary>
		/// PackAs names of all component and asset types stored in items.json and assets/.
		/// Readers compare this against their registered types and can warn up front about
		/// missing plugins instead of failing mid-restore.
		/// </summary>
		public List<string> ComponentTypes = new();
	}

	public static class VpePackageSchemas
	{
		// How to change the items schema (the JSON in items.json, and what the runtime makes of it): see "Versioning
		// the items schema" in FORMAT.md. In short, every change a reader has to know about raises ItemsVersion and adds a
		// line to ItemsChanges; a change older players can't load raises ItemsReaderVersion to it too; and while VPE is in
		// alpha and beta, a change older tables can't survive raises MinItemsVersion to it as well.

		/// <summary>
		/// The version of the items schema this build writes. It goes up by one with every change to the schema that
		/// a reader has to know about, with a line added to <see cref="ItemsChanges"/>.
		/// </summary>
		public const int ItemsVersion = 13;

		/// <summary>
		/// The oldest items schema version a reader must implement to load what this build writes, stored in the manifest
		/// as <see cref="ItemsReader"/>. It stays behind <see cref="ItemsVersion"/> while the changes since only add what an
		/// older reader can ignore, so older players keep loading new tables; a change they would load wrongly raises it
		/// to <see cref="ItemsVersion"/>.
		/// </summary>
		public const int ItemsReaderVersion = 13;

		/// <summary>
		/// The oldest items schema version this build still loads. The runtime reader takes every version from here
		/// up to <see cref="ItemsVersion"/> and refuses the others, saying why.
		/// </summary>
		///
		/// <remarks>
		/// While VPE is in alpha and beta, a breaking change raises this along with <see cref="ItemsVersion"/>: a
		/// table is exported again instead of being migrated. Once older tables have to keep working, it stays
		/// behind and the reader copes with the versions in between.
		/// </remarks>
		public const int MinItemsVersion = 12;

		/// <summary>What each items schema version changed, in words a player can read. The first entry is version 2.</summary>
		public static readonly string[] ItemsChanges = {
			"switch mappings name the device they belong to, and tables from before load without working switches",
			"the names in a table's files were made consistent, and tables from before would lose the settings stored under the old names",
			"the settings of a table's objects moved from thousands of small files into one, and tables from before have them where this build no longer looks",
			"the objects of a prefab instance say which of the prefab's objects they are, so the editor links them to the prefab again even when they were renamed",
			"input action sounds can play when the button is released, which older players play on the press instead",
			"lights and renderers store authored shadow settings, including the light shape radius and static shadow casters",
			"a plunger can move a shooter knob along with it, which older players leave standing still",
			"older exports do not record which colliders were disabled and can block the ball with an unused collider",
			"the table can opt into unified physics and air-core magnet profiles, which older players would silently ignore",
			"unified physics stores flipper linkage, lower stop and rubber settings that older exports and players lack",
			"guided slingshots store kick angle settings that older exports lack and older players ignore",
			"the cabinet says where its lockbar is, which places the table in VR",
		};

		/// <summary>
		/// Why this build can't load a package as a table, by its kind, its container format and its items schema,
		/// or null when it can.
		/// </summary>
		public static string Incompatibility(VpePackageManifest manifest)
		{
			var kind = VpePackageKinds.Incompatibility(manifest, VpePackageKinds.Table);
			if (kind != null) {
				return kind;
			}
			if (manifest.FormatVersion > PackageApi.FormatVersion) {
				return $"This package uses format version {manifest.FormatVersion}, but this build only supports up " +
					$"to version {PackageApi.FormatVersion}. Update VPE to load it.";
			}
			// says what changed since, which the format version alone can't
			var items = ItemsIncompatibility(manifest);
			if (items != null) {
				return items;
			}
			if (manifest.FormatVersion == PackageApi.FormatVersion) {
				return CheckPayload(manifest, Materials, VpeMaterialSchema.Version)
					?? CheckPayload(manifest, Lights, VpeLightsPayload.CurrentVersion);
			}
			return $"This package uses format version {manifest.FormatVersion}, which this build no longer loads (it loads " +
				$"version {PackageApi.FormatVersion}). Export the table again with a current VPE, or get an updated one from its author.";
		}

		private static string CheckPayload(VpePackageManifest manifest, string schema, int supportedVersion)
			=> manifest.Schemas != null && manifest.Schemas.TryGetValue(schema, out var version) && version != supportedVersion
				? PayloadIncompatibility(schema, version, supportedVersion)
				: null;

		internal static string PayloadIncompatibility(string schema, int version, int supportedVersion)
		{
			var action = version > supportedVersion
				? "Update VPE to load it."
				: "Export the table again with a current VPE, or get an updated one from its author.";
			return $"This table uses {schema} schema {version}, but this build uses schema {supportedVersion}. {action}";
		}

		/// <summary>Why a package with another items schema version can't be loaded by this build, or null when it can.</summary>
		public static string ItemsIncompatibility(VpePackageManifest manifest)
		{
			var version = manifest.Schemas != null && manifest.Schemas.TryGetValue(Items, out var written) ? written : 0;
			// a package from before the reader version was stored needs a reader of its own version
			var reader = manifest.Schemas != null && manifest.Schemas.TryGetValue(ItemsReader, out var needed) ? needed : version;
			if (version >= MinItemsVersion && reader <= ItemsVersion) {
				return null;
			}
			var loads = MinItemsVersion == ItemsVersion ? $"{ItemsVersion}" : $"{MinItemsVersion} to {ItemsVersion}";
			var writer = string.IsNullOrWhiteSpace(manifest.WrittenBy) ? "an unknown version of VPE" : manifest.WrittenBy;
			if (reader > ItemsVersion) {
				return $"This table was exported with {writer}, which is newer than this build and changed tables in a way this " +
					$"build can't load (the table needs items schema {reader}, this build loads up to {ItemsVersion}). Update VPE to load it.";
			}
			var changes = new List<string>();
			// what came between the package's version and the oldest one still loaded
			for (var from = System.Math.Max(1, version); from < MinItemsVersion; from++) {
				changes.Add(ItemsChanges[from - 1]);
			}
			return $"This table was exported with {writer}, and VPE has changed since in a way older tables don't survive " +
				$"(items schema {version}, this build loads {loads}): {string.Join("; ", changes)}. " +
				"Export the table again with a current VPE, or get an updated one from its author.";
		}

		public const string Items = "items";
		/// <summary>The oldest items schema version that loads the package, see <see cref="ItemsReaderVersion"/>.</summary>
		public const string ItemsReader = "itemsReader";
		public const string Materials = "materials";
		public const string Inserts = "inserts";
		public const string Lights = "lights";
		public const string Sounds = "sounds";
		public const string Rolling = "rolling";
	}

	/// <summary>What a package can be, as its manifest's <see cref="VpePackageManifest.Kind"/> says.</summary>
	public static class VpePackageKinds
	{
		/// <summary>A table, <c>.vpe</c>, with its scene below <c>table/</c>.</summary>
		public const string Table = "table";

		/// <summary>A VR room, <c>.vpr</c>, with its scene below <c>room/</c>.</summary>
		public const string Room = "room";

		/// <summary>The folder a room's scene is in, in a room package and embedded in a table.</summary>
		public const string RoomFolder = "room";

		/// <summary>Where a room's descriptor is, in a room package and embedded in a table.</summary>
		public const string EmbeddedRoomDescriptor = "room/manifest.json";

		/// <summary>How a table names a built-in room: <c>builtin:&lt;id&gt;</c>.</summary>
		public const string BuiltInRoomPrefix = "builtin:";

		/// <summary>The package's kind; a manifest without one is a table's from before rooms.</summary>
		public static string Of(VpePackageManifest manifest) => string.IsNullOrEmpty(manifest.Kind) ? Table : manifest.Kind;

		/// <summary>Why a package isn't of the kind a reader loads, or null when it is.</summary>
		public static string Incompatibility(VpePackageManifest manifest, string expected)
		{
			var kind = Of(manifest);
			if (kind == expected) {
				return null;
			}
			return kind switch {
				Room => "This file is a VR room (.vpr), not a table. Put it in the VPE Rooms folder to use it in VR.",
				Table => "This file is a table (.vpe), not a VR room.",
				_ => $"This package is a '{kind}', which this build doesn't know. Update VPE to load it.",
			};
		}
	}

	public static class VpePackageManifestIo
	{
		private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

		public static void Write(IPackageStorage storage, VpePackageManifest manifest)
		{
			storage.AddFile(PackageApi.ManifestFile, PackageApi.Packer.FileExtension)
				.SetData(PackageApi.Packer.Pack(manifest));
		}

		public static VpePackageManifest TryRead(IPackageStorage storage)
		{
			if (!storage.TryGetFile(PackageApi.ManifestFile, out var file, PackageApi.Packer.FileExtension)) {
				return null;
			}
			try {
				// bounded: the manifest is read before anything about the package is known
				byte[] data;
				using (var stream = file.AsStream()) {
					data = VpeIntegrity.ReadBounded(stream, VpeIntegrity.MaxManifestBytes);
				}
				return PackageApi.Packer.Unpack<VpePackageManifest>(data);
			} catch (Exception e) {
				Logger.Warn(e, "The package manifest is corrupt, ignoring it.");
				return null;
			}
		}
	}
}
