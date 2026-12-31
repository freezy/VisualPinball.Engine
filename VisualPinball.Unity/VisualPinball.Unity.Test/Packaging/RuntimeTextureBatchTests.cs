// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace VisualPinball.Unity.Test
{
	public class RuntimeTextureBatchTests
	{
		private string _prefix, _cache, _previousCache;
		[SetUp] public void Setup()
		{
			_prefix = "texture-batch-" + Guid.NewGuid().ToString("N");
			_cache = Path.Combine(Path.GetTempPath(), _prefix);
			_previousCache = VpeIntegrity.CacheRoot; VpeIntegrity.CacheRoot = _cache;
		}
		[TearDown] public void Teardown()
		{
			foreach (var texture in Textures()) Object.DestroyImmediate(texture);
			VpeIntegrity.BytesHashed = null;
			VpeIntegrity.CacheRoot = _previousCache;
			if (Directory.Exists(_cache)) Directory.Delete(_cache, true);
		}

		[UnityTest] public IEnumerator WarmBatchesUploadAcrossBatchBoundaryWithoutOpeningPackage()
		{
			var (payload, integrity) = Seed(19);
			// Null storage deliberately makes any accidental source read fail.
			var task = VpeSharedTextureCache.LoadAsync(null, payload, integrity, 1, false, default);
			while (!task.IsCompleted) yield return null;
			if (task.IsFaulted) throw task.Exception.GetBaseException();
			Assert.That(task.Result.Count, Is.EqualTo(19));
			foreach (var texture in task.Result.Values) {
				Assert.That(texture, Is.Not.Null);
				Assert.That(texture.width, Is.EqualTo(8));
				Assert.That(texture.height, Is.EqualTo(8));
				Assert.That(texture.format, Is.EqualTo(TextureFormat.RGBA32));
			}
		}

		[UnityTest] public IEnumerator TexturesOverTheirBudgetAreRefusedBeforeTheyAreAllThere()
		{
			var (payload, integrity) = Seed(19);
			const long each = 8 * 8 * 4;
			var uploaded = 0;
			var task = VpeSharedTextureCache.LoadAsync(null, payload, integrity, 1, false, default, (done, _) => uploaded = done, each * 5);
			while (!task.IsCompleted) yield return null;
			Assert.That(task.IsFaulted, Is.True);
			Assert.That(task.Exception.GetBaseException(), Is.InstanceOf<InvalidPackageException>());
			Assert.That(uploaded, Is.EqualTo(5));
			Assert.That(Textures(), Is.Empty);
		}

		// a header that says 16384x16384, and nothing to decode
		private static readonly byte[] HugePng = {
			0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 0, 0, 0x40, 0, 0, 0, 0x40, 0, 8, 6, 0, 0, 0, 0, 0, 0, 0
		};

		[UnityTest] public IEnumerator AnImageOverTheBudgetIsNotDecoded()
		{
			var task = LoadSource(HugePng, 64L << 20);
			while (!task.IsCompleted) yield return null;
			Assert.That(task.IsFaulted, Is.True);
			Assert.That(task.Exception.GetBaseException(), Is.InstanceOf<InvalidPackageException>());
		}

		// also when a table left the same texture in the cache
		[UnityTest] public IEnumerator ASourceTooLargeToDecodeIsRefused([Values(false, true)] bool cached)
		{
			if (cached) {
				var descriptor = VpeTextureSources.ToPlayedPayload(Source("source"));
				var key = VpeSharedTextureCache.Key(descriptor, VpeIntegrity.Hash(HugePng), false, 1, false, VpeTextureCook.IsSupported);
				descriptor.PixelFormat = VpePixelFormats.Rgba32; descriptor.MimeType = "application/octet-stream";
				VpeSharedTextureCache.Write(key, descriptor, new byte[4 * 4 * 4], false);
				var table = LoadSource(HugePng, long.MaxValue);
				while (!table.IsCompleted) yield return null;
				Assert.That(table.Result["source"] != null, Is.True, "the cache has it");
			}
			var task = LoadSource(HugePng, 8L << 30);
			while (!task.IsCompleted) yield return null;
			Assert.That(task.IsFaulted, Is.True);
			Assert.That(task.Exception.GetBaseException(), Is.InstanceOf<InvalidPackageException>());
		}

		[UnityTest] public IEnumerator AnImageOfAnotherFormatIsLeftOut()
		{
			var task = LoadSource(new byte[] { 0x49, 0x49, 0x2A, 0, 8, 0, 0, 0 }, 64L << 20);
			while (!task.IsCompleted) yield return null;
			if (task.IsFaulted) throw task.Exception.GetBaseException();
			Assert.That(task.Result["source"] == null, Is.True, "a TIFF costs its picture, not the room");
		}

		// one of another format, and one whose header is all there is
		[UnityTest] public IEnumerator AnUnreadableOcclusionLeavesTheMask([Values(false, true)] bool hasHeader)
		{
			var (payload, task) = LoadMerged(hasHeader, 64L << 20);
			while (!task.IsCompleted) yield return null;
			if (task.IsFaulted) throw task.Exception.GetBaseException();
			var texture = task.Result[payload.Profiles[0].Lit.MaskMap.TextureId];
			Assert.That(texture != null, Is.True);
			Assert.That((texture.width, texture.height), Is.EqualTo((4, 4)));
		}

		[UnityTest] public IEnumerator AMergedMaskOverTheBudgetIsRefusedBeforeItsOcclusionIsDecoded()
		{
			var (_, task) = LoadMerged(true, 16);
			while (!task.IsCompleted) yield return null;
			Assert.That(task.IsFaulted, Is.True);
			Assert.That(task.Exception.GetBaseException(), Is.InstanceOf<InvalidPackageException>());
			// by the cook; an occlusion that failed to decode would be left out, and the mask alone refused later
			Assert.That(task.Exception.GetBaseException().Message, Does.EndWith("left."));
		}

		// a mask with an occlusion map that can't be decoded
		private (VpeMaterialsPayload, Task<Dictionary<string, Texture2D>>) LoadMerged(bool hasHeader, long maxBytes)
		{
			if (!VpeTextureCook.IsSupported) Assert.Ignore("Occlusion is merged by the GPU cook only.");
			var pixels = new Texture2D(4, 4, TextureFormat.RGBA32, false);
			pixels.SetPixels32(Enumerable.Repeat(new Color32(200, 100, 50, 255), 16).ToArray());
			var mask = pixels.EncodeToPNG();
			UnityEngine.Object.DestroyImmediate(pixels);
			var occlusion = hasHeader ? (byte[])HugePng.Clone() : new byte[] { 0x49, 0x49, 0x2A, 0, 8, 0, 0, 0 };
			if (hasHeader) {
				occlusion[18] = occlusion[22] = 0;
				occlusion[19] = occlusion[23] = 4;
			}
			var payload = new VpeMaterialsPayload {
				Textures = new[] { Source("mask"), Source("occlusion") },
				Profiles = new[] { new VpeMaterialProfile { Type = VpeMaterialTypes.Lit, Lit = new VpeLitProfile {
					MaskMap = new VpeTextureRef { TextureId = "mask" }, OcclusionMap = new VpeTextureRef { TextureId = "occlusion" }
				} } }
			};
			return (payload, LoadSources(payload, maxBytes, ("mask.png", mask), ("occlusion.png", occlusion)));
		}

		private VpeTexture Source(string id) => new() {
			Id = id, SourceName = _prefix + "-" + id, FileName = id + ".png", MimeType = "image/png", Width = 4, Height = 4
		};

		private Task<Dictionary<string, Texture2D>> LoadSource(byte[] image, long maxBytes)
		{
			var payload = new VpeMaterialsPayload { Textures = new[] { Source("source") } };
			UseAllTextures(payload);
			return LoadSources(payload, maxBytes, ("source.png", image));
		}

		private Task<Dictionary<string, Texture2D>> LoadSources(VpeMaterialsPayload payload, long maxBytes, params (string Name, byte[] Data)[] files)
		{
			var path = Path.Combine(_cache, "source.vpe"); Directory.CreateDirectory(_cache);
			using (var write = PackageApi.StorageManager.CreateStorage(path)) {
				var folder = write.AddFolder(PackageApi.TableFolder).AddFolder(PackageApi.TexturesFolder);
				foreach (var file in files) folder.AddFile(file.Name).SetData(file.Data);
			}
			return Load();

			async Task<Dictionary<string, Texture2D>> Load()
			{
				using var storage = PackageApi.StorageManager.OpenStorage(path);
				return await VpeSharedTextureCache.LoadAsync(storage.GetFolder(PackageApi.TableFolder), payload, VpeIntegrity.ReadManifest(storage), 1, false, default, null, maxBytes);
			}
		}

		[UnityTest] public IEnumerator CancellationDestroysUploadedTexturesAndJoinsReadAhead()
		{
			var (payload, integrity) = Seed(19);
			using var cancellation = new CancellationTokenSource();
			var uploaded = 0;
			var task = VpeSharedTextureCache.LoadAsync(null, payload, integrity, 1, false, cancellation.Token, (done, _) => {
				uploaded = done;
				cancellation.Cancel();
			});
			while (!task.IsCompleted) yield return null;
			Assert.That(task.IsCanceled, Is.True);
			Assert.That(uploaded, Is.EqualTo(1));
			Assert.That(Textures(), Is.Empty);
			// The canceled task has joined its worker, so removing the cache cannot race a read.
			Directory.Delete(_cache, true);
			Directory.CreateDirectory(_cache);
		}

		[UnityTest] public IEnumerator ColdDuplicateTextureDoesNotRehashOrRecookItsSource()
		{
			var original = new Texture2D(64, 32, TextureFormat.RGBA32, false);
			var pixels = new Color32[64 * 32]; var random = new System.Random(1234);
			for (var i = 0; i < pixels.Length; i++) pixels[i] = new Color32((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256), 255);
			original.SetPixels32(pixels); original.Apply(); var png = original.EncodeToPNG(); Object.DestroyImmediate(original);
			var path = Path.Combine(_cache, "duplicate.vpe"); Directory.CreateDirectory(_cache);
			using (var write = PackageApi.StorageManager.CreateStorage(path))
				write.AddFolder(PackageApi.TableFolder).AddFolder(PackageApi.TexturesFolder).AddFile("shared.png").SetData(png);
			using var storage = PackageApi.StorageManager.OpenStorage(path);
			var payload = new VpeMaterialsPayload { Textures = Enumerable.Range(0, 2).Select(i => new VpeTexture {
				Id = "duplicate-" + i, SourceName = _prefix + "-duplicate-" + i, FileName = "shared.png", MimeType = "image/png", Width = 64, Height = 32, ForceUncompressed = true, GenerateMipMaps = false
			}).ToArray() };
			UseAllTextures(payload);
			var sourceChecks = 0;
			VpeIntegrity.BytesHashed = bytes => { if (bytes == png.Length) Interlocked.Increment(ref sourceChecks); };
			var task = VpeSharedTextureCache.LoadAsync(storage.GetFolder(PackageApi.TableFolder), payload, VpeIntegrity.ReadManifest(storage), 1, false, default);
			while (!task.IsCompleted) yield return null;
			if (task.IsFaulted) throw task.Exception.GetBaseException();
			Assert.That(task.Result.Values.All(texture => texture), Is.True);
			Assert.That(task.Result.Count, Is.EqualTo(2));
			Assert.That(sourceChecks, Is.EqualTo(1), "A read-ahead miss for an already cooked key must reuse that object.");
			Assert.That(Directory.GetFiles(VpeSharedTextureCache.Root, "*.vpto", SearchOption.AllDirectories).Length, Is.EqualTo(1));
		}

		[UnityTest] public IEnumerator ANormalTooSmallForBc7IsRepackedLikeTheOthers()
		{
			if (!VpeTextureCook.IsSupported) Assert.Ignore("No GPU cook here.");
			var original = new Texture2D(6, 6, TextureFormat.RGBA32, false);
			original.SetPixels32(Enumerable.Repeat(new Color32(200, 100, 255, 255), 36).ToArray()); original.Apply();
			var png = original.EncodeToPNG(); Object.DestroyImmediate(original);
			var source = new VpeTexturePayload { Id = "normal", FileName = "normal.png", MimeType = "image/png", Width = 6, Height = 6, GenerateMipMaps = false, ByteOffset = 0, ByteLength = png.Length };
			var task = VpeTextureCook.CookAsync(new[] { source }, new System.Collections.Generic.HashSet<string> { "normal" }, png, null, default, 1, true);
			while (!task.IsCompleted) yield return null;
			if (task.IsFaulted) throw task.Exception.GetBaseException();
			var cooked = task.Result.Manifest.Textures.Single();
			Assert.That(cooked.PixelFormat, Is.EqualTo(VpePixelFormats.Rgba32), "6x6 isn't a whole number of BC7 blocks");
			Assert.That(task.Result.Manifest.AgPackedNormalIds, Does.Contain("normal"));
			var texel = task.Result.CookedData.Skip((int)cooked.ByteOffset).Take(4).ToArray();
			Assert.That(texel, Is.EqualTo(new byte[] { 255, 100, 255, 200 }), "(1, y, 1, x), as the AG unpack reads it");
		}

		[UnityTest] public IEnumerator TexturesInSubfoldersOfTheTexturesFolderLoad()
		{
			var original = new Texture2D(32, 16, TextureFormat.RGBA32, false);
			var pixels = new Color32[32 * 16]; var random = new System.Random(4321);
			for (var i = 0; i < pixels.Length; i++) pixels[i] = new Color32((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256), 255);
			original.SetPixels32(pixels); original.Apply(); var png = original.EncodeToPNG(); Object.DestroyImmediate(original);
			var fileName = PackageApi.GeneratedTexturesFolder + "/generated.png";
			var path = Path.Combine(_cache, "generated.vpe"); Directory.CreateDirectory(_cache);
			using (var write = PackageApi.StorageManager.CreateStorage(path)) {
				var textures = write.AddFolder(PackageApi.TableFolder).AddFolder(PackageApi.TexturesFolder);
				PackageApi.AddTextureFile(textures, "generated.png").SetData(new byte[] { 1 }); // an authored texture of the same name
				PackageApi.AddTextureFile(textures, fileName).SetData(png);
			}
			using var storage = PackageApi.StorageManager.OpenStorage(path);
			var texturesFolder = storage.GetFolder(PackageApi.TableFolder).GetFolder(PackageApi.TexturesFolder);
			Assert.That(PackageApi.TryGetTextureFile(texturesFolder, fileName, out var file), Is.True);
			Assert.That(file.GetData(), Is.EqualTo(png));
			Assert.That(PackageApi.TryGetTextureFile(texturesFolder, "generated.png", out var authored), Is.True);
			Assert.That(authored.GetData(), Is.EqualTo(new byte[] { 1 }));
			foreach (var invalid in new[] { "", "/generated.png", "_generated//generated.png", "../generated.png", "_generated\\generated.png", "missing/generated.png" }) {
				Assert.That(PackageApi.TryGetTextureFile(texturesFolder, invalid, out _), Is.False, invalid);
			}
			Assert.That(PackageApi.TexturePath("./a.png"), Is.Null);

			var payload = new VpeMaterialsPayload { Textures = new[] { new VpeTexture {
				Id = "generated", SourceName = _prefix + "-generated", FileName = fileName, MimeType = "image/png", Width = 32, Height = 16, ForceUncompressed = true, GenerateMipMaps = false
			} } };
			UseAllTextures(payload);
			var sources = VpeTextureSources.Load(storage.GetFolder(PackageApi.TableFolder), payload);
			Assert.That(sources.Entries.Single().ByteLength, Is.EqualTo(png.Length));
			var task = VpeSharedTextureCache.LoadAsync(storage.GetFolder(PackageApi.TableFolder), payload, VpeIntegrity.ReadManifest(storage), 1, false, default);
			while (!task.IsCompleted) yield return null;
			if (task.IsFaulted) throw task.Exception.GetBaseException();
			Assert.That(task.Result.Count, Is.EqualTo(1));
			Assert.That(task.Result.Values.Single(), Is.Not.Null);
			Assert.That(task.Result.Values.Single().width, Is.EqualTo(32));
		}

		[UnityTest] public IEnumerator NormalRefsToStrippedEditorOnlyTexturesAreIgnored()
		{
			var (payload, integrity) = Seed(1);
			// A bake-source insert profile keeps referencing its editor-only normal maps after the reader strips them.
			payload.Profiles = payload.Profiles.Append(new VpeMaterialProfile {
				Type = VpeMaterialTypes.Lit, Lit = new VpeLitProfile { NormalMap = new VpeNormalMapRef { TextureId = "editor-only-normal" } },
				InsertHybrid = new VpeInsertShaderProfile { Properties = new[] {
					new VpeInsertShaderProperty { Name = "_NormalMap", Kind = "texture", Texture = new VpeTextureRef { TextureId = "editor-only-insert-normal" } }
				} }
			}).ToArray();
			var task = VpeSharedTextureCache.LoadAsync(null, payload, integrity, 1, false, default);
			while (!task.IsCompleted) yield return null;
			if (task.IsFaulted) throw task.Exception.GetBaseException();
			Assert.That(task.Result.Keys, Is.EquivalentTo(new[] { "texture-0" }));
			Assert.That(payload.Profiles[1].Lit.NormalMap.TextureId, Is.EqualTo("editor-only-normal"));
		}

		private static void UseAllTextures(VpeMaterialsPayload payload)
		{
			payload.Profiles = payload.Textures.Select(texture => new VpeMaterialProfile {
				Type = VpeMaterialTypes.Lit, Lit = new VpeLitProfile { MaskMap = new VpeTextureRef { TextureId = texture.Id } }
			}).ToArray();
		}

		private Texture2D[] Textures() => Resources.FindObjectsOfTypeAll<Texture2D>().Where(texture => texture.name.StartsWith(_prefix, StringComparison.Ordinal)).ToArray();

		private (VpeMaterialsPayload, VpeIntegrity.Manifest) Seed(int count)
		{
			var payload = new VpeMaterialsPayload { Textures = new VpeTexture[count] };
			var integrity = new VpeIntegrity.Manifest();
			for (var i = 0; i < count; i++) {
				var source = new VpeTexture { Id = "texture-" + i, SourceName = _prefix + "-" + i, FileName = i + ".png", MimeType = "image/png", Width = 8, Height = 8 };
				payload.Textures[i] = source;
				var hash = VpeIntegrity.Hash(new[] { (byte)i });
				integrity.Entries.Add(new VpeIntegrity.Entry { Path = "table/textures/" + source.FileName, Length = 1, Sha256 = hash });
				var descriptor = VpeTextureSources.ToPlayedPayload(source);
				var key = VpeSharedTextureCache.Key(descriptor, hash, false, 1, false, VpeTextureCook.IsSupported);
				descriptor.PixelFormat = VpePixelFormats.Rgba32; descriptor.MimeType = "application/octet-stream";
				VpeSharedTextureCache.Write(key, descriptor, new byte[8 * 8 * 4], false);
			}
			UseAllTextures(payload);
			return (payload, integrity);
		}
	}
}
