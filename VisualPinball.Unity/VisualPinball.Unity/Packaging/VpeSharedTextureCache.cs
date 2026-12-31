// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEngine;
using ZstdSharp;

namespace VisualPinball.Unity
{
	/// <summary>One immutable cooked object per source/recipe, shared across packages. Warm reads never hash payloads.</summary>
	public static class VpeSharedTextureCache
	{
		public const int Version = 1;
		public const int MaxObjectBytes = 512 * 1024 * 1024;
		// what a source of a package that isn't trusted may take decoded, one at a time
		private const long MaxSourceBytes = 512L << 20;
		// enough for nearly every image's size
		private const int HeaderBytes = 64 << 10;
		public static long QuotaBytes = 10L * 1024 * 1024 * 1024;
		private static readonly object Gate = new();
		private static readonly Dictionary<string, DateTime> Recency = new(StringComparer.Ordinal);
		private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();
		public static string Root => Path.Combine(VpeIntegrity.CacheRoot, "TextureCache", "v2", "objects");

		public sealed class Header
		{
			public int Version = VpeSharedTextureCache.Version;
			public string Key;
			public int Width, Height, Mips, Length;
			/// <summary>6 for a cubemap (face by face, each with its mips), 0 or 1 for a 2D texture.</summary>
			public int Faces;
			public string Format, Mime, Digest;
			public bool NormalPacked, Compressed;
		}
		public sealed class ObjectData { public Header Header; public byte[] Bytes; }

		/// <summary>
		/// The cooked object's name. It holds what changes the cooked bytes, and not the graphics API or GPU: BC7 and
		/// RGBA are the same on all of them, and VR runs on Direct3D 11 next to a Direct3D 12 desktop, so a table
		/// must not cook again because the player switched APIs.
		/// </summary>
		public static string Key(VpeTexturePayload source, string hash, bool normal, int divisor, bool compress, bool cookSupported = true)
		{
			if (!VpeIntegrity.IsHash(hash)) throw new InvalidDataException("Missing source SHA-256.");
			return VpeIntegrity.KeyHash(new { Domain = "VPE-TEXTURE-RECIPE", Version, Cook = VpeTextureCookSettings.FormatVersion, Source = hash, source.MimeType, source.PixelFormat, source.Width, source.Height, source.GenerateMipMaps, source.ForceUncompressed, Normal = normal, Divisor = source.ForceUncompressed ? 1 : divisor, Compress = !source.ForceUncompressed && compress, Compute = cookSupported });
		}
		public static string ObjectPath(string key)
		{
			if (!VpeIntegrity.IsHash(key)) throw new InvalidDataException("Invalid texture object key.");
			return Path.Combine(Root, key.Substring(0, 2), key + ".vpto");
		}

		/// <summary>A cached object, or null if it isn't there, is damaged or is larger than <paramref name="maxBytes"/>.</summary>
		/// <param name="key">The object's key.</param>
		/// <param name="force">Whether to hash the payload even if its receipt says it was checked.</param>
		/// <param name="maxBytes">The most the decoded payload may take: a larger object isn't read, nor allocated for.</param>
		public static ObjectData TryRead(string key, bool force = false, long maxBytes = MaxObjectBytes)
		{
			var path = ObjectPath(key);
			try {
				using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536);
				var info = new FileInfo(path);
				info.Refresh();
				using var reader = new BinaryReader(stream);
				var length = reader.ReadInt32();
				if (length < 1 || length > 16384) throw new InvalidDataException("Invalid texture header length.");
				var bytes = reader.ReadBytes(length);
				if (bytes.Length != length) throw new EndOfStreamException();
				var header = VpeIntegrity.Parse<Header>(bytes, 16384);
				Validate(header, key);
				// over the caller's budget isn't damage: the object stays, its receipt too
				if (header.Length > maxBytes) return null;
				var identity = VpeIntegrity.Hash(bytes);
				if (System.Text.Encoding.ASCII.GetString(reader.ReadBytes(64)) != identity) throw new InvalidDataException("Texture header checksum mismatch.");
				var storedLength = reader.ReadInt32();
				if (storedLength <= 0 || storedLength > MaxObjectBytes || stream.Length - stream.Position != storedLength) throw new InvalidDataException("Truncated texture object.");
				var payload = reader.ReadBytes(storedLength);
				if (payload.Length != storedLength) throw new EndOfStreamException();
				if (header.Compressed) {
					var expanded = new byte[header.Length];
					using var decompressor = new Decompressor();
					var written = decompressor.Unwrap(payload, expanded);
					if (written != expanded.Length) throw new InvalidDataException("Invalid decompressed texture length.");
					payload = expanded;
				}
				if (payload.Length != header.Length) throw new InvalidDataException("Texture payload length mismatch.");
				if (force || !VpeIntegrity.ReceiptMatches(path, info, identity, "textures")) {
					if (VpeIntegrity.Hash(payload) != header.Digest) throw new InvalidDataException("Texture checksum mismatch.");
					VpeIntegrity.EnsureUnchanged(path, info);
					VpeIntegrity.SaveReceipt(path, info, identity, "textures");
				}
				lock (Gate) Recency[path] = DateTime.UtcNow;
				return new ObjectData { Header = header, Bytes = payload };
			} catch (Exception e) when (e is IOException || e is InvalidDataException || e is UnauthorizedAccessException || e is Newtonsoft.Json.JsonException || e is ArgumentException || e is ZstdException) {
				VpeIntegrity.InvalidateReceipt(path, "textures");
				Logger.Debug(e, "Texture object unavailable: {Key}", key);
				return null;
			}
		}

		private static void Validate(Header header, string key)
		{
			if (header.Version != Version || header.Key != key || !VpeIntegrity.IsHash(header.Digest) || header.Length <= 0 || header.Length > MaxObjectBytes) throw new InvalidDataException("Invalid texture object header.");
			if (string.IsNullOrEmpty(header.Format)) return; // Encoded passthrough is intentionally distinct from raw GPU output.
			if (header.Width < 1 || header.Height < 1 || header.Width > 32768 || header.Height > 32768 || header.Mips < 1 || header.Mips > 16) throw new InvalidDataException("Invalid GPU texture dimensions.");
			if (header.Format != VpePixelFormats.Bc7 && header.Format != VpePixelFormats.Bc6h && header.Format != VpePixelFormats.Rgba32) throw new InvalidDataException("Unsupported cached pixel format.");
			if (ExpectedLength(header.Format, header.Width, header.Height, header.Mips, header.Faces) != header.Length) throw new InvalidDataException("GPU texture layout mismatch.");
		}

		/// <summary>
		/// The bytes of a cached GPU texture: per face its mips from the largest down, BC6H and BC7 in 16-byte 4x4 blocks.
		/// Cubemaps (six square faces) only in the block formats. -1 for a layout the cache doesn't hold.
		/// </summary>
		public static long ExpectedLength(string format, int width, int height, int mips, int faces)
		{
			faces = faces <= 0 ? 1 : faces;
			if (faces != 1 && (faces != 6 || width != height || format == VpePixelFormats.Rgba32)) return -1;
			var block = format == VpePixelFormats.Bc7 || format == VpePixelFormats.Bc6h;
			if (!block && format != VpePixelFormats.Rgba32) return -1;
			long expected = 0; var w = width; var h = height;
			for (var i = 0; i < mips; i++) { expected += block ? (long)((w + 3) / 4) * ((h + 3) / 4) * 16 : (long)w * h * 4; w = System.Math.Max(1, w / 2); h = System.Math.Max(1, h / 2); }
			return expected * faces;
		}

		/// <summary>The key of a package's generated lighting texture (a DDS entry), by the entry's SHA-256.</summary>
		public static string LightingKey(string sha256)
		{
			if (!VpeIntegrity.IsHash(sha256)) throw new InvalidDataException("Missing source SHA-256.");
			return VpeIntegrity.KeyHash(new { Domain = "VPE-LIGHTING-DDS", Version, Source = sha256 });
		}

		/// <summary>A generated lighting texture from the cache, or null. sRGB BC7 isn't cached.</summary>
		/// <param name="key">The texture's <see cref="LightingKey"/>.</param>
		/// <param name="maxBytes">What the reader's budget has left: a larger object isn't read, nor decoded.</param>
		public static VpeDdsImage TryReadLighting(string key, long maxBytes = MaxObjectBytes)
		{
			var cached = TryRead(key, maxBytes: maxBytes);
			if (cached == null) return null;
			var format = cached.Header.Format == VpePixelFormats.Bc6h ? VpeDdsFormat.Bc6h : cached.Header.Format == VpePixelFormats.Bc7 ? VpeDdsFormat.Bc7 : (VpeDdsFormat?)null;
			if (format == null) return null;
			try { return new VpeDdsImage(format.Value, cached.Header.Width, cached.Header.Height, cached.Header.Mips, cached.Header.Faces <= 0 ? 1 : cached.Header.Faces, cached.Bytes); }
			catch (InvalidDataException) { return null; }
		}

		/// <summary>Keeps a generated lighting texture, so a later load reads it without hashing the package's entry again.</summary>
		public static void WriteLighting(string key, VpeDdsImage image)
		{
			if (image.Format == VpeDdsFormat.Bc7Srgb) return;
			var output = new VpeTexturePayload {
				Width = image.Width, Height = image.Height, MipCount = image.MipCount, MimeType = "image/vnd-ms.dds",
				PixelFormat = image.Format == VpeDdsFormat.Bc6h ? VpePixelFormats.Bc6h : VpePixelFormats.Bc7,
			};
			Write(key, output, image.Data, false, image.Faces);
		}

		public static void Write(string key, VpeTexturePayload output, byte[] data, bool normalPacked) => Write(key, output, data, normalPacked, 1);

		private static void Write(string key, VpeTexturePayload output, byte[] data, bool normalPacked, int faces)
		{
			if (data.Length > MaxObjectBytes) return;
			var header = new Header { Key = key, Width = output.Width, Height = output.Height, Mips = output.MipCount, Faces = faces == 1 ? 0 : faces, Length = data.Length, Format = output.PixelFormat, Mime = output.MimeType, NormalPacked = normalPacked, Digest = VpeIntegrity.Hash(data), Compressed = VpeTextureCache.CompressPayloadOnWrite };
			Validate(header, key);
			var payload = data;
			if (header.Compressed) { using var compressor = new Compressor(3); payload = compressor.Wrap(data).ToArray(); }
			var path = ObjectPath(key);
			lock (Gate) {
				if (TryRead(key) != null) return;
				Directory.CreateDirectory(Path.GetDirectoryName(path));
				var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
				try {
					using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
						using var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true);
						var bytes = VpeIntegrity.Json(header);
						writer.Write(bytes.Length); writer.Write(bytes); writer.Write(System.Text.Encoding.ASCII.GetBytes(VpeIntegrity.Hash(bytes))); writer.Write(payload.Length); writer.Write(payload); writer.Flush(); stream.Flush(true);
					}
					VpeIntegrity.Publish(temp, path);
					if (TryRead(key, true) == null) throw new IOException("Cannot verify the written texture object.");
				} finally { if (File.Exists(temp)) File.Delete(temp); }
			}
		}

		/// <summary>Runs only as explicit maintenance or after cache creation, never a warm-load prerequisite.</summary>
		public static void Trim() => TrimTo(QuotaBytes);
		public static void Clear() => TrimTo(0);

		public static int VerifyAll(CancellationToken ct = default)
		{
			if (!Directory.Exists(Root)) return 0;
			var failures = 0;
			foreach (var path in Directory.EnumerateFiles(Root, "*.vpto", SearchOption.AllDirectories)) {
				ct.ThrowIfCancellationRequested();
				var key = Path.GetFileNameWithoutExtension(path);
				if (VpeIntegrity.IsHash(key) && TryRead(key, true) == null) failures++;
			}
			return failures;
		}

		private static void TrimTo(long quota)
		{
			lock (Gate) {
				if (!Directory.Exists(Root)) return;
				foreach (var temp in new DirectoryInfo(Root).EnumerateFiles("*.tmp", SearchOption.AllDirectories).Where(f => f.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1))) {
					try { temp.Delete(); } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
				}
				var files = new DirectoryInfo(Root).EnumerateFiles("*.vpto", SearchOption.AllDirectories).ToArray();
				var total = files.Sum(f => f.Length);
				foreach (var file in files.OrderBy(f => Recency.TryGetValue(f.FullName, out var used) ? used : f.LastWriteTimeUtc)) {
					if (total <= quota) break;
					try { var length = file.Length; file.Delete(); total -= length; Recency.Remove(file.FullName); VpeIntegrity.InvalidateReceipt(file.FullName, "textures"); } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
				}
			}
		}

		/// <param name="maxBytes">
		/// The most all the textures may take uploaded, for packages that aren't trusted. Checked before each is cooked and
		/// before each is uploaded, with the same outcome whether it's cached or not; one that goes over it throws an
		/// <see cref="InvalidPackageException"/>. A source's own size is limited too then. Without it, nothing is checked.
		/// </param>
		public static async Task<Dictionary<string, Texture2D>> LoadAsync(IPackageFolder table, VpeMaterialsPayload payload, VpeIntegrity.Manifest integrity, int divisor, bool compress, CancellationToken ct, Action<int, int> progress = null, long maxBytes = long.MaxValue)
		{
			// Before the split: it prunes the occlusion maps nothing references once they're merged. Only the cook
			// merges them; without it the table loads without its baked occlusion.
			var cookSupported = VpeTextureCook.IsSupported;
			Dictionary<string, VpeBakedOcclusion.Merge> occlusionMerges;
			if (cookSupported) {
				occlusionMerges = VpeBakedOcclusion.Prepare(payload);
			} else {
				VpeBakedOcclusion.Strip(payload);
				occlusionMerges = new Dictionary<string, VpeBakedOcclusion.Merge>(StringComparer.Ordinal);
			}
			SplitNormalUses(payload);
			var normals = VpeTextureCook.CollectNormalTextureIds(payload);
			// Only VR needs the edges softened: a monitor's temporal antialiasing doesn't let them glitter.
			var edgedNormals = cookSupported && VpeGraphics.XrActive ? VpeTextureCook.CollectEdgedNormalTextureIds(payload) : new HashSet<string>();
			var digests = integrity.Entries.ToDictionary(e => e.Path, StringComparer.Ordinal);
			compress &= SystemInfo.SupportsTextureFormat(TextureFormat.BC7);
			var textures = new Dictionary<string, Texture2D>(StringComparer.Ordinal);
			var normalPacked = new List<string>();
			var wrote = false;
			var bounded = maxBytes < long.MaxValue;
			long used = 0;
			InvalidPackageException OverBudget() => new($"The textures take more than the {maxBytes >> 20} MiB they may.");
			// whether an image says how large it gets decoded; one that doesn't isn't decoded at all
			bool Sized(byte[] image) => !bounded || VpeGlbPreflight.Dimensions(image) != null;
			// an object that alone takes more than what's left isn't read, and its source is refused in its place
			long CacheLimit() => System.Math.Min(MaxObjectBytes, System.Math.Max(0, maxBytes - used));
			var writtenKeys = new HashSet<string>(StringComparer.Ordinal);
			// the folder the textures are in: table/, or room/ for a room; warm loads may pass no folder at all
			var folderName = table?.Name ?? PackageApi.TableFolder;
			VpeIntegrity.Entry DigestOf(VpeTexture texture) => digests.TryGetValue(folderName + "/" + PackageApi.TexturesFolder + "/" + texture.FileName, out var digest)
				? digest : throw new InvalidDataException("Texture missing from integrity manifest.");
			Task<byte[]> ReadSourceAsync(VpeTexture texture) {
				var digest = DigestOf(texture);
				return Task.Run(() => {
					if (!PackageApi.TryGetTextureFile(table.GetFolder(PackageApi.TexturesFolder), texture.FileName, out var file)) throw new FileNotFoundException("Texture missing from the package.", texture.FileName);
					using var stream = file.AsStream();
					var bytes = VpeIntegrity.ReadBounded(stream, MaxObjectBytes);
					if (bytes.LongLength != digest.Length || VpeIntegrity.Hash(bytes) != digest.Sha256) throw new InvalidDataException("Texture source checksum mismatch: " + texture.FileName);
					return bytes;
				}, ct);
			}
			var requests = (payload.Textures ?? Array.Empty<VpeTexture>()).Where(t => t != null && !t.EditorOnly).Select(source => {
				var digest = DigestOf(source);
				var descriptor = VpeTextureSources.ToPlayedPayload(source);
				var hash = digest.Sha256;
				if (edgedNormals.Contains(source.Id)) {
					hash = VpeIntegrity.KeyHash(new { Domain = "VPE-NORMAL-EDGES", Version = 2, VpeTextureCook.EdgeTilt, Source = digest.Sha256 });
				}
				// A mask with baked occlusion is a recipe of both sources (the source is the one with more texels,
				// the other is sampled into it). An occlusion map that is the mask cooks like the map itself.
				var merge = occlusionMerges.TryGetValue(source.Id, out var m) && m.Mask != null ? m : null;
				if (merge != null) {
					hash = VpeIntegrity.KeyHash(new {
						Domain = "VPE-BAKED-OCCLUSION", Version = 3, Source = digest.Sha256,
						Sampled = DigestOf(merge.CooksFromOcclusion ? merge.Mask : merge.Occlusion).Sha256,
						// the size the sampled mask is scaled down to
						MaskWidth = merge.CooksFromOcclusion ? merge.Mask.Width : 0, MaskHeight = merge.CooksFromOcclusion ? merge.Mask.Height : 0,
						merge.CooksFromOcclusion, AoMin = merge.AoRemap.x, AoMax = merge.AoRemap.y,
						// How ComposeInto samples the mask.
						MaskRepeats = merge.CooksFromOcclusion && merge.Mask.WrapMode == VpeWrapModes.Repeat,
						MaskPointFiltered = merge.CooksFromOcclusion && merge.Mask.FilterMode == VpeFilterModes.Point,
					});
				}
				return (Source: source, Descriptor: descriptor, Digest: digest, Key: Key(descriptor, hash, normals.Contains(source.Id), divisor, compress, cookSupported), Merge: merge);
			}).ToArray();
			if (bounded && table != null) {
				// all of them, also those that are cached: whether a room loads doesn't depend on what was loaded before
				var files = requests.SelectMany(r => r.Merge == null ? new[] { r.Source.FileName } : new[] { r.Merge.Mask.FileName, r.Merge.Occlusion.FileName })
					.Distinct(StringComparer.Ordinal).ToArray();
				await Task.Run(() => {
					foreach (var file in files) {
						ct.ThrowIfCancellationRequested();
						CheckSourceSize(table, file);
					}
				}, ct);
			}
			// A batch amortizes Unity's main-thread continuation over several cache reads.
			// Only the current batch and one worker batch are retained, never the whole table.
			var keys = requests.Select(request => request.Key).ToArray();
			var cacheLimit = CacheLimit();
			Task<List<ObjectData>> next = keys.Length == 0 ? null : Task.Run(() => ReadBatch(keys, 0, ct, cacheLimit), ct);
			List<ObjectData> batch = null;
			var batchStart = 0;
			var uploadSlice = System.Diagnostics.Stopwatch.StartNew();
			try {
				for (var i = 0; i < requests.Length; i++) {
					ct.ThrowIfCancellationRequested();
					var (source, descriptor, digest, key, merge) = requests[i];
					if (batch == null || i == batchStart + batch.Count) {
						// Waiting for I/O already gives the UI a frame; it must not consume the upload budget too.
						uploadSlice.Stop();
						batch = await next;
						uploadSlice.Start();
						batchStart = i;
						var following = i + batch.Count;
						var limit = CacheLimit();
						next = following < requests.Length ? Task.Run(() => ReadBatch(keys, following, ct, limit), ct) : null;
					}
					var cached = batch[i - batchStart];
					batch[i - batchStart] = null; // Release consumed CPU payloads while the next batch reads.
					// Read-ahead can see a duplicate before its first occurrence has populated the cache.
					if (cached == null && writtenKeys.Contains(key)) {
						uploadSlice.Stop();
						var limit = CacheLimit();
						cached = await Task.Run(() => TryRead(key, maxBytes: limit), ct);
						uploadSlice.Start();
					}
					byte[] data;
					if (cached != null) {
						data = cached.Bytes;
						descriptor.Width = cached.Header.Width; descriptor.Height = cached.Header.Height; descriptor.MipCount = cached.Header.Mips;
						descriptor.PixelFormat = cached.Header.Format; descriptor.MimeType = cached.Header.Mime;
						if (cached.Header.NormalPacked) normalPacked.Add(source.Id);
					} else {
						data = await ReadSourceAsync(source);
						var sampledBytes = merge != null && cookSupported ? await ReadSourceAsync(merge.CooksFromOcclusion ? merge.Mask : merge.Occlusion) : null;
						descriptor.ByteOffset = 0; descriptor.ByteLength = data.Length;
						// decodes the sampled image as well, on the cook's worker: once the cook knows that the result fits
						void MergeOcclusion(byte[] rgba, int width, int height) {
							if (merge.CooksFromOcclusion) {
								// the mask as the cook would make it: at its authored size, not the source file's
								var mask = VpeBakedOcclusion.Downsample(VpeBakedOcclusion.DecodeMask(sampledBytes, out var maskWidth, out var maskHeight),
									maskWidth, maskHeight, merge.Mask.Width, merge.Mask.Height, out maskWidth, out maskHeight);
								VpeBakedOcclusion.ComposeInto(rgba, width, height, mask, maskWidth, maskHeight, merge.AoRemap,
									merge.Mask.WrapMode == VpeWrapModes.Repeat, merge.Mask.FilterMode == VpeFilterModes.Point);
							} else {
								var occlusion = VpeBakedOcclusion.DecodeOcclusion(sampledBytes, out var occlusionWidth, out var occlusionHeight);
								VpeBakedOcclusion.MultiplyInto(rgba, width, height, occlusion, occlusionWidth, occlusionHeight, merge.AoRemap);
							}
						}
						VpeTextureCook.Result cooked = null;
						try {
							if (cookSupported && Sized(data) && (sampledBytes == null || Sized(sampledBytes))) {
								var transforms = sampledBytes != null ? new Dictionary<string, Action<byte[], int, int>>(StringComparer.Ordinal) { [source.Id] = MergeOcclusion } : null;
								cooked = await VpeTextureCook.CookAsync(new[] { descriptor }, normals, data, null, ct, divisor, compress, transforms, bounded ? maxBytes - used : long.MaxValue, edgedNormals);
							}
						}
						catch (Exception e) when (!(e is OperationCanceledException) && !(e is OutOfMemoryException) && !(e is InvalidPackageException)) { Logger.Warn(e, "Texture cook failed; using encoded source {Texture}", source.FileName); }
						if (merge != null && cooked == null) {
							// Fall back to the authored mask as it was: its bytes (the encoded occlusion map is no
							// mask) and its occlusion remap. Not cached, so the next load cooks it again.
							Logger.Warn("Cannot cook the baked occlusion into {Texture}; the table loads without it.", source.FileName);
							if (merge.CooksFromOcclusion) {
								data = await ReadSourceAsync(merge.Mask);
								descriptor = VpeTextureSources.ToPlayedPayload(merge.Mask);
								descriptor.Id = source.Id;
							}
							VpeBakedOcclusion.RestoreRemap(payload, merge);
						}
						if (cooked == null && !Sized(data)) {
							Logger.Warn("The texture {Texture} is no PNG or JPEG image; continuing without it.", source.FileName);
							textures.Add(source.Id, null);
							progress?.Invoke(i + 1, requests.Length);
							continue;
						}
						var packed = cooked?.Manifest.AgPackedNormalIds.Contains(source.Id) == true;
						if (cooked != null) { descriptor = cooked.Manifest.Textures.Single(); data = cooked.CookedData; }
						if (packed) normalPacked.Add(source.Id);
						// Encoded fallbacks are cached only where nothing cooks (compute availability is part of the
						// recipe). A cook that failed where it's supported isn't: the key is shared by every graphics
						// API, so another one, or the next load, would take the uncooked source as cooked.
						// Nor is a normal map that kept the steep edges its key says are softened.
						if (cooked != null ? !cooked.KeptEdges : !cookSupported) {
							try { await Task.Run(() => Write(key, descriptor, data, packed), ct); writtenKeys.Add(key); wrote = true; }
							catch (Exception e) when (e is IOException || e is InvalidDataException || e is UnauthorizedAccessException) { Logger.Warn(e, "Cannot persist shared texture cache."); }
						}
					}
					descriptor.ByteOffset = 0; descriptor.ByteLength = data.Length;
					long size = 0;
					if (bounded) {
						// cooked data is uploaded as it is, an encoded image as RGBA
						size = !string.IsNullOrEmpty(descriptor.PixelFormat) ? data.Length
							: VpeGlbPreflight.Dimensions(data) is var (width, height) ? VpeGlbPreflight.DecodedBytes(width, height, descriptor.GenerateMipMaps) : 0;
						if (used + size > maxBytes) throw OverBudget();
					}
					using var provider = new VpeMaterialReader.TextureProvider(new[] { descriptor }, data);
					Texture2D texture = null;
					try { texture = provider.Get(source.Id); }
					catch (Exception e) when (!(e is OperationCanceledException) && !(e is OutOfMemoryException)) { Logger.Warn(e, "Cannot upload texture {Texture}; continuing without it.", source.FileName); }
					textures.Add(source.Id, texture);
					if (texture) used += size;
					progress?.Invoke(i + 1, requests.Length);
					if (uploadSlice.ElapsedMilliseconds >= 8) { await Task.Yield(); uploadSlice.Restart(); }
				}
				VpeTextureCook.RewriteNormalRefs(payload, new VpeTextureCache.Manifest { AgPackedNormalIds = normalPacked.ToArray() });
				if (wrote) {
					try { await Task.Run(Trim, ct); }
					catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Logger.Warn(e, "Cannot trim shared texture cache."); }
				}
				return textures;
			} catch {
				// Observe the bounded read-ahead task before releasing this load attempt.
				if (next != null) { try { await next; } catch { /* Preserve the original failure. */ } }
				foreach (var texture in textures.Values) if (texture) { if (Application.isPlaying) UnityEngine.Object.Destroy(texture); else UnityEngine.Object.DestroyImmediate(texture); }
				throw;
			}
		}

		// Refuses an image too large to decode, by its header. One without a readable header isn't decoded at all, and
		// a missing one fails when it's read.
		private static void CheckSourceSize(IPackageFolder table, string fileName)
		{
			if (!table.TryGetFolder(PackageApi.TexturesFolder, out var textures) || !PackageApi.TryGetTextureFile(textures, fileName, out var file)) {
				return;
			}
			(int Width, int Height)? size;
			using (var stream = file.AsStream()) {
				var start = new byte[HeaderBytes];
				int length = 0, read;
				while (length < start.Length && (read = stream.Read(start, length, start.Length - length)) > 0) {
					length += read;
				}
				Array.Resize(ref start, length);
				size = VpeGlbPreflight.Dimensions(start);
			}
			if (size == null) {
				// a JPEG's size comes after its metadata, which can be long
				using var stream = file.AsStream();
				size = VpeGlbPreflight.Dimensions(VpeIntegrity.ReadBounded(stream, MaxObjectBytes));
			}
			if (size is not var (width, height)) {
				return;
			}
			if (width <= 0 || height <= 0 || width > VpeGlbPreflight.MaxImageSide || height > VpeGlbPreflight.MaxImageSide) {
				throw new InvalidPackageException($"The texture '{fileName}' is {width}×{height}; images are at most {VpeGlbPreflight.MaxImageSide} on a side.");
			}
			var bytes = VpeGlbPreflight.DecodedBytes(width, height, false);
			if (bytes > MaxSourceBytes) {
				throw new InvalidPackageException($"The texture '{fileName}' takes {bytes >> 20} MiB decoded, more than the {MaxSourceBytes >> 20} MiB an image may.");
			}
		}

		// Stop after 16 objects or 32 MiB. A single object may cross the byte budget, but
		// TryRead caps it at MaxObjectBytes. Even oversized inputs retain at most two bounded batches.
		internal static List<ObjectData> ReadBatch(IReadOnlyList<string> keys, int start, CancellationToken ct, long maxBytes = MaxObjectBytes)
		{
			var batch = new List<ObjectData>(16);
			long bytes = 0;
			while (start + batch.Count < keys.Count && batch.Count < 16 && bytes < 32L * 1024 * 1024) {
				ct.ThrowIfCancellationRequested();
				var data = TryRead(keys[start + batch.Count], maxBytes: maxBytes);
				batch.Add(data); // Keep misses in position so the main thread can cook the right source.
				bytes += data?.Bytes.LongLength ?? 0;
			}
			return batch;
		}

		private static void SplitNormalUses(VpeMaterialsPayload payload)
		{
			var textures = (payload.Textures ?? Array.Empty<VpeTexture>()).ToList();
			var copies = new Dictionary<string, string>(StringComparer.Ordinal);
			string NormalId(string id) {
				if (string.IsNullOrEmpty(id)) return id;
				if (copies.TryGetValue(id, out var copyId)) return copyId;
				// Editor-only textures are stripped before loading, but the bake-source insert
				// profiles that reference them stay in the payload. Leave those refs dangling.
				var source = textures.SingleOrDefault(t => t.Id == id);
				if (source == null) return id;
				var copy = PackageApi.Packer.Unpack<VpeTexture>(PackageApi.Packer.Pack(source));
				copy.Id = id + ":normal";
				while (textures.Any(t => t.Id == copy.Id)) copy.Id += ":normal";
				textures.Add(copy); copies.Add(id, copy.Id); return copy.Id;
			}
			foreach (var profile in payload.Profiles ?? Array.Empty<VpeMaterialProfile>()) {
				if (profile?.Lit?.NormalMap != null) profile.Lit.NormalMap.TextureId = NormalId(profile.Lit.NormalMap.TextureId);
				if (profile?.Decal?.NormalMap != null) profile.Decal.NormalMap.TextureId = NormalId(profile.Decal.NormalMap.TextureId);
				foreach (var insert in new[] { profile?.InsertHybrid, profile?.InsertCover })
					foreach (var property in insert?.Properties ?? Array.Empty<VpeInsertShaderProperty>())
						if (property?.Texture != null && property.Name is "_NormalMap" or "_CoverNormalMap") property.Texture.TextureId = NormalId(property.Texture.TextureId);
			}
			var used = new HashSet<string>(((JContainer)JToken.Parse(System.Text.Encoding.UTF8.GetString(PackageApi.Packer.Pack(payload.Profiles ?? Array.Empty<VpeMaterialProfile>())))).DescendantsAndSelf().OfType<JProperty>().Where(p => p.Name == "textureId").Select(p => (string)p.Value), StringComparer.Ordinal);
			payload.Textures = textures.Where(t => used.Contains(t.Id)).ToArray();
		}
	}
}
