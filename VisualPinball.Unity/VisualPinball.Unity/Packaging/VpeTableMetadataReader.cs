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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using NLog;
using Logger = NLog.Logger;

namespace VisualPinball.Unity
{
	/// <summary>
	/// Lightweight metadata extracted from a packaged .vpe table.
	/// </summary>
	public sealed class VpeTableMetadataSummary
	{
		public string Title { get; set; }
		public string Abbreviation { get; set; }
		public string Manufacturer { get; set; }
		public int? OriginalReleaseYear { get; set; }

		/// <summary>
		/// The table's id from <c>table/provenance.json</c>: the same in every version and export of a table,
		/// whatever its file is called, so two packages with the same id are the same table. Null when the package
		/// has no provenance with a usable id; such a package doesn't load.
		/// </summary>
		///
		/// <remarks>
		/// It is read, not verified against the provenance's hashes: loading the table does that.
		/// </remarks>
		public string TableId { get; set; }

		/// <summary>The table's version as its author wrote it (see <see cref="TableMetadata.Version"/>), or null.</summary>
		public string Version { get; set; }

		/// <summary>The table's release date as its author wrote it, or null when there is none.</summary>
		public string ReleaseDate { get; set; }

		/// <summary>When the package was written (UTC), or null in packages from before that was recorded.</summary>
		public DateTime? ExportDate { get; set; }

		public IReadOnlyList<string> PrimaryAuthors { get; set; } = Array.Empty<string>();
		/// <summary>Primary credits followed by secondary credits, in package order.</summary>
		public IReadOnlyList<VpeTableAuthorCredit> AuthorCredits { get; internal set; } = Array.Empty<VpeTableAuthorCredit>();

		/// <summary>The package is of a table that isn't released (see <see cref="TableMetadata.IsPrivate"/>).</summary>
		public bool IsPrivate { get; set; }

		// Aspect ratio (width / height) of the packaged table screenshot, derived from the crop bounds
		// in screenshots/table-bounds.json. Null when the package has no screenshot bounds. Lets the
		// player lay out its table carousel without decoding any screenshot image.
		public float? ScreenshotAspectRatio { get; set; }

		/// <summary>The playfield's physical width in metres, or null in packages from before it was written.</summary>
		public float? PlayfieldWidth { get; set; }

		/// <summary>The playfield's physical length in metres, or null in packages from before it was written.</summary>
		public float? PlayfieldLength { get; set; }

		/// <summary>
		/// Where the table's lockbar is, in its root's space (see <see cref="LockbarReference.Source"/> for whether
		/// it's authored or estimated), or null in packages from before it was written.
		/// </summary>
		public LockbarReference? Lockbar { get; set; }
	}

	/// <summary>A display name and the ordered role titles credited to this author.</summary>
	public sealed class VpeTableAuthorCredit
	{
		public string Name { get; }
		public IReadOnlyList<string> RoleTitles { get; }

		internal VpeTableAuthorCredit(string name, IReadOnlyList<string> roleTitles)
		{
			Name = name;
			RoleTitles = roleTitles;
		}
	}

	/// <summary>
	/// Reads table metadata from <c>table/table.json</c> inside a .vpe package.
	/// </summary>
	public static class VpeTableMetadataReader
	{
		private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

		private const string TableMetadataEntryPath = "table/table.json";
		private const string ScreenshotBoundsEntryPath = "screenshots/table-bounds.json";
		private const string ProvenanceEntryPath = "table/provenance.json";
		private const int DefaultMaxDegreeOfParallelism = 6;
		private static readonly ConcurrentDictionary<string, CacheEntry> Cache = new(StringComparer.OrdinalIgnoreCase);

		private sealed class CacheEntry
		{
			public long FileSizeBytes { get; set; }
			public long LastWriteTimeUtcTicks { get; set; }
			public bool HasMetadata { get; set; }
			public VpeTableMetadataSummary Metadata { get; set; }
		}

		public static bool TryRead(string vpePath, out VpeTableMetadataSummary metadata)
		{
			metadata = null;

			if (string.IsNullOrWhiteSpace(vpePath)) {
				return false;
			}

			var fileInfo = new FileInfo(vpePath);
			if (!fileInfo.Exists) {
				return false;
			}

			if (TryReadFromCache(fileInfo, out metadata, out var hasMetadata)) {
				return hasMetadata;
			}

			try {
				// the file is ours to close: a file that isn't a zip throws in the archive's constructor, before the
				// archive owns the stream
				using var file = File.OpenRead(fileInfo.FullName);
				using var zip = new ZipArchive(file, ZipArchiveMode.Read);
				var entry = FindMetadataEntry(zip);
				if (entry == null) {
					UpdateCache(fileInfo, false, null);
					return false;
				}

				using var stream = entry.Open();
				var tableMetadata = VpeIntegrity.Parse<TableMetadata>(VpeIntegrity.ReadBounded(stream, 1024 * 1024));
				if (tableMetadata == null) {
					return false;
				}

				var primaryAuthors = tableMetadata.PrimaryAuthors?
					.Select(author => author?.Name ?? author?.VpuHandle)
					.Where(name => !string.IsNullOrWhiteSpace(name))
					.ToArray() ?? Array.Empty<string>();

				metadata = new VpeTableMetadataSummary {
					Title = tableMetadata.TableName?.Trim(),
					Abbreviation = tableMetadata.Abbreviation?.Trim(),
					Manufacturer = tableMetadata.Manufacturer?.Trim(),
					OriginalReleaseYear = tableMetadata.OriginalReleaseYear > 0 ? tableMetadata.OriginalReleaseYear : null,
					// Same open: which table this is, so a browser can tell a table's versions and copies from other tables.
					TableId = TryReadTableId(zip),
					Version = NullIfBlank(tableMetadata.Version),
					ReleaseDate = NullIfBlank(tableMetadata.ReleaseDate),
					ExportDate = ParseExportDate(tableMetadata.ExportDate),
					PrimaryAuthors = primaryAuthors,
					AuthorCredits = ReadAuthorCredits(tableMetadata.PrimaryAuthors)
						.Concat(ReadAuthorCredits(tableMetadata.SecondaryAuthors))
						.ToArray(),
					IsPrivate = tableMetadata.IsPrivate,
					// Same open: pull the screenshot aspect so the player never has to decode an image
					// just to lay out its carousel.
					ScreenshotAspectRatio = TryReadScreenshotAspect(zip),
					PlayfieldWidth = PositiveOrNull(tableMetadata.Physical?.PlayfieldWidth),
					PlayfieldLength = PositiveOrNull(tableMetadata.Physical?.PlayfieldLength),
					Lockbar = tableMetadata.Physical?.Lockbar?.ToLockbar(),
				};
				UpdateCache(fileInfo, true, metadata);

				return true;

			} catch (Exception e) {
				Logger.Debug(e, "Cannot read table metadata of {File}.", fileInfo.Name);
				UpdateCache(fileInfo, false, null);
				return false;
			}
		}

		private static float? PositiveOrNull(float? value) => value is > 0f and < float.PositiveInfinity ? value : null;

		private static IEnumerable<VpeTableAuthorCredit> ReadAuthorCredits(List<TableAuthor> authors)
		{
			if (authors == null) {
				yield break;
			}

			foreach (var author in authors) {
				var name = string.IsNullOrWhiteSpace(author?.Name) ? author?.VpuHandle : author.Name;
				if (string.IsNullOrWhiteSpace(name)) {
					continue;
				}

				var roleTitles = author.Roles?
					.Select(role => role?.Title?.Trim())
					.Where(title => !string.IsNullOrWhiteSpace(title))
					.ToArray() ?? Array.Empty<string>();
				yield return new VpeTableAuthorCredit(name.Trim(), roleTitles);
			}
		}

		public static IReadOnlyDictionary<string, VpeTableMetadataSummary> ReadMany(IEnumerable<string> vpePaths, int maxDegreeOfParallelism = 0)
		{
			if (vpePaths == null) {
				return new Dictionary<string, VpeTableMetadataSummary>(StringComparer.OrdinalIgnoreCase);
			}

			var files = vpePaths
				.Where(path => !string.IsNullOrWhiteSpace(path))
				.Select(path => new FileInfo(path))
				.Where(file => file.Exists)
				.ToArray();

			return ReadMany(files, maxDegreeOfParallelism);
		}

		public static IReadOnlyDictionary<string, VpeTableMetadataSummary> ReadMany(IEnumerable<FileInfo> vpeFiles, int maxDegreeOfParallelism = 0)
		{
			if (vpeFiles == null) {
				return new Dictionary<string, VpeTableMetadataSummary>(StringComparer.OrdinalIgnoreCase);
			}

			var result = new ConcurrentDictionary<string, VpeTableMetadataSummary>(StringComparer.OrdinalIgnoreCase);
			var options = new ParallelOptions {
				MaxDegreeOfParallelism = maxDegreeOfParallelism > 0
					? maxDegreeOfParallelism
					: System.Math.Min(DefaultMaxDegreeOfParallelism, System.Math.Max(1, Environment.ProcessorCount - 1))
			};

			Parallel.ForEach(vpeFiles, options, fileInfo => {
				if (TryRead(fileInfo.FullName, out var metadata)) {
					result[fileInfo.FullName] = metadata;
				}
			});

			return result;
		}

		private static bool TryReadFromCache(FileInfo fileInfo, out VpeTableMetadataSummary metadata, out bool hasMetadata)
		{
			metadata = null;
			hasMetadata = false;

			if (!Cache.TryGetValue(fileInfo.FullName, out var cacheEntry)) {
				return false;
			}

			if (cacheEntry.FileSizeBytes != fileInfo.Length || cacheEntry.LastWriteTimeUtcTicks != fileInfo.LastWriteTimeUtc.Ticks) {
				return false;
			}

			hasMetadata = cacheEntry.HasMetadata;
			metadata = cacheEntry.Metadata;
			return true;
		}

		private static void UpdateCache(FileInfo fileInfo, bool hasMetadata, VpeTableMetadataSummary metadata)
		{
			Cache[fileInfo.FullName] = new CacheEntry {
				FileSizeBytes = fileInfo.Length,
				LastWriteTimeUtcTicks = fileInfo.LastWriteTimeUtc.Ticks,
				HasMetadata = hasMetadata,
				Metadata = metadata
			};
		}

		// Reads screenshots/table-bounds.json from the already-open zip and returns the crop aspect
		// (cropWidth / cropHeight). Null when the entry is missing or unparseable. Cheap — the bounds
		// file is a handful of bytes, so this adds almost nothing to the metadata read.
		private static float? TryReadScreenshotAspect(ZipArchive zip)
		{
			var entry = zip.GetEntry(ScreenshotBoundsEntryPath);
			if (entry == null) {
				return null;
			}
			try {
				using var stream = entry.Open();
				using var bounded = new MemoryStream(VpeIntegrity.ReadBounded(stream, 64 * 1024), false);
				using var reader = new StreamReader(bounded);
				using var jsonReader = new JsonTextReader(reader);
				var bounds = JsonSerializer.CreateDefault().Deserialize<ScreenshotBoundsData>(jsonReader);
				if (bounds != null && bounds.cropWidth > 0 && bounds.cropHeight > 0) {
					return (float)bounds.cropWidth / bounds.cropHeight;
				}
			} catch (Exception e) {
				// aspect stays null, the player falls back to a default
				Logger.Debug(e, "Cannot read the screenshot bounds of a table package.");
			}
			return null;
		}

		// Reads the table's id from table/provenance.json in the already-open zip. Null when the entry is missing or
		// isn't a provenance record with an id: the table then has no identity for a browser, and loading it says
		// what is wrong with the file.
		private static string TryReadTableId(ZipArchive zip)
		{
			var entry = zip.GetEntry(ProvenanceEntryPath);
			if (entry == null) {
				return null;
			}
			try {
				using var stream = entry.Open();
				var provenance = VpeIntegrity.Parse<TableProvenance>(VpeIntegrity.ReadBounded(stream, TableProvenance.MaxBytes), TableProvenance.MaxBytes);
				return Guid.TryParseExact(provenance.TableId, "D", out var id) && id != Guid.Empty ? id.ToString("D") : null;
			} catch (Exception e) {
				Logger.Debug(e, "Cannot read the provenance of a table package.");
				return null;
			}
		}

		private static string NullIfBlank(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

		private static DateTime? ParseExportDate(string value)
			=> DateTime.TryParseExact(value, TableMetadata.ExportDateFormat, CultureInfo.InvariantCulture,
				DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date) ? date : null;

		// Mirrors the cropWidth/cropHeight fields of the bounds sidecar written by
		// PackageScreenshotGenerator.ScreenshotBounds (only the fields we need here).
		private sealed class ScreenshotBoundsData
		{
			public int cropWidth;
			public int cropHeight;
		}

		private static ZipArchiveEntry FindMetadataEntry(ZipArchive zip)
		{
			var exact = zip.GetEntry(TableMetadataEntryPath);
			if (exact != null) {
				return exact;
			}

			foreach (var entry in zip.Entries) {
				if (string.Equals(entry.FullName, TableMetadataEntryPath, StringComparison.OrdinalIgnoreCase)) {
					return entry;
				}
			}

			return null;
		}
	}
}
