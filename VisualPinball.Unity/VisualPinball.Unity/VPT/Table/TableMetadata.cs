// Visual Pinball Engine
// Copyright (C) 2023 freezy and VPE Team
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
using Newtonsoft.Json.Linq;
using Unity.Mathematics;
using UnityEngine;

namespace VisualPinball.Unity
{
	[Serializable]
	public class TableMetadata
	{
		[JsonProperty("version", Required = Required.Always)]
		public string Version = "1.0.0";

		[JsonProperty("tableName")]
		public string TableName;

		[JsonProperty("abbreviation")]
		public string Abbreviation;

		[JsonProperty("primaryAuthors")]
		public List<TableAuthor> PrimaryAuthors = new();

		[JsonProperty("secondaryAuthors")]
		public List<TableAuthor> SecondaryAuthors = new();

		[JsonProperty("releaseDate")]
		public string ReleaseDate;

		[JsonProperty("originalReleaseYear")]
		public int OriginalReleaseYear;

		[JsonProperty("manufacturer")]
		public string Manufacturer;

		/// <summary>
		/// The table isn't released: this package is for its testers. What they measure with it (the
		/// player's benchmark) is kept apart from the released table's results and isn't shown publicly.
		/// </summary>
		///
		/// <remarks>
		/// Only written to JSON when set. It isn't part of the metadata hash: releasing a table doesn't
		/// make it another one.
		/// </remarks>
		[JsonProperty("isPrivate", DefaultValueHandling = DefaultValueHandling.Ignore)]
		[Tooltip("The table isn't released yet: this package is for its testers. Benchmark results measured with it are kept apart from the released table's and aren't shown publicly.")]
		public bool IsPrivate;

		/// <summary>
		/// When the package was written, in UTC as <c>yyyy-MM-ddTHH:mm:ssZ</c>. The exporter sets it; null for a
		/// table that comes from a scene, and in packages written before it existed.
		/// </summary>
		///
		/// <remarks>
		/// A property, so Unity doesn't keep it in the scene: it describes a .vpe file, not the table. It isn't
		/// part of the metadata hash either: exporting a table again doesn't make it another one.
		/// </remarks>
		[JsonProperty("exportDate", DefaultValueHandling = DefaultValueHandling.Ignore)]
		public string ExportDate { get; set; }

		/// <summary>The format of <see cref="ExportDate"/>.</summary>
		public const string ExportDateFormat = "yyyy-MM-ddTHH:mm:ssZ";

		/// <summary>
		/// How big the table is physically and where its lockbar is, so a browser or the VR setup knows it
		/// without loading the table. The exporter sets it; null for a table that comes from a scene, and in
		/// packages written before it existed.
		/// </summary>
		///
		/// <remarks>
		/// A property, so Unity doesn't keep it in the scene: the exporter measures it from the table. It isn't
		/// part of the metadata hash. When it can't be read, it's left out rather than failing the whole file.
		/// </remarks>
		[JsonProperty("physical", NullValueHandling = NullValueHandling.Ignore)]
		[JsonConverter(typeof(LenientJsonConverter<TablePhysicalMetadata>))]
		public TablePhysicalMetadata Physical { get; set; }

		/// <summary>
		/// User-supplied backglass image. Not written to JSON; the PackageWriter encodes it to
		/// screenshots/backglass.jpg when packing the table.
		/// </summary>
		[JsonIgnore]
		public Texture2D BackglassImage;
	}

	/// <summary>The physical size of a table and its lockbar, in metres (see <see cref="TableMetadata.Physical"/>).</summary>
	public class TablePhysicalMetadata
	{
		[JsonProperty("playfieldWidth")]
		public float PlayfieldWidth;

		[JsonProperty("playfieldLength")]
		public float PlayfieldLength;

		/// <summary>Where the lockbar is, in the table root's space. The estimate when the table doesn't say.</summary>
		[JsonProperty("lockbar", NullValueHandling = NullValueHandling.Ignore)]
		public TableLockbarMetadata Lockbar;

		public static TablePhysicalMetadata From(in TableReferenceFrame frame) => new() {
			PlayfieldWidth = frame.PlayfieldWidth,
			PlayfieldLength = frame.PlayfieldLength,
			Lockbar = TableLockbarMetadata.From(frame.Lockbar),
		};
	}

	/// <summary>A <see cref="LockbarReference"/> in <c>table.json</c>. Missing values make it unusable.</summary>
	public class TableLockbarMetadata
	{
		[JsonProperty("x")]
		public float? X;

		[JsonProperty("y")]
		public float? Y;

		[JsonProperty("z")]
		public float? Z;

		[JsonProperty("width")]
		public float? Width;

		[JsonProperty("heightAboveFloor")]
		public float? HeightAboveFloor;

		/// <summary>Whether the lockbar was guessed from the playfield, rather than authored on the cabinet.</summary>
		[JsonProperty("estimated")]
		public bool Estimated;

		public static TableLockbarMetadata From(LockbarReference lockbar) => new() {
			X = lockbar.Center.x,
			Y = lockbar.Center.y,
			Z = lockbar.Center.z,
			Width = lockbar.Width,
			HeightAboveFloor = lockbar.HeightAboveFloor,
			Estimated = lockbar.Source == LockbarSource.Estimated,
		};

		/// <summary>The lockbar, or null when the values aren't usable.</summary>
		public LockbarReference? ToLockbar()
		{
			if (X is not { } x || Y is not { } y || Z is not { } z || Width is not { } width || HeightAboveFloor is not { } height) {
				return null;
			}
			var lockbar = new LockbarReference(new float3(x, y, z), width, height,
				Estimated ? LockbarSource.Estimated : LockbarSource.Authored);
			return lockbar.IsValid ? lockbar : null;
		}
	}

	/// <summary>
	/// Reads an optional object that must not fail the file it's in: anything that isn't the expected object
	/// reads as null. Unknown members inside are ignored, so a later version can add some.
	/// </summary>
	internal sealed class LenientJsonConverter<T> : JsonConverter where T : class
	{
		public override bool CanConvert(Type objectType) => objectType == typeof(T);

		public override bool CanWrite => false;

		public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer)
			=> throw new NotSupportedException();

		public override object ReadJson(JsonReader reader, Type objectType, object existingValue, JsonSerializer serializer)
		{
			var token = JToken.Load(reader);
			if (token.Type != JTokenType.Object) {
				return null;
			}
			try {
				var lenient = new JsonSerializer {
					ContractResolver = serializer.ContractResolver,
					MissingMemberHandling = MissingMemberHandling.Ignore,
					TypeNameHandling = TypeNameHandling.None,
				};
				return token.ToObject<T>(lenient);
			} catch (Exception e) when (e is JsonException or FormatException or InvalidCastException or OverflowException or ArgumentException) {
				return null;
			}
		}
	}

	[Serializable]
	public class TableAuthor
	{
		[JsonProperty("name")]
		public string Name;

		[JsonProperty("roles")]
		public List<TableAuthorRole> Roles = new();

		[JsonProperty("vpuHandle")]
		[VpuUsername]
		public string VpuHandle;
	}

	[Serializable]
	public class TableAuthorRole
	{
		[JsonProperty("title")]
		public string Title;

		[JsonProperty("description", NullValueHandling = NullValueHandling.Ignore)]
		[TextArea]
		public string Description;
	}

	internal sealed class VpuUsernameAttribute : PropertyAttribute { }
}
