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
using System.Threading;
using System.Linq;
using System.Threading.Tasks;
using GLTFast;
using NLog;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using Logger = NLog.Logger;
using Object = UnityEngine.Object;

namespace VisualPinball.Unity
{
	/// <summary>A room as <see cref="RuntimeRoomReader"/> loaded it, its root inactive. Owns what it holds.</summary>
	public sealed class VpeLoadedRoom
	{
		private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

		public VpeRoomDescriptor Descriptor;
		public GameObject Root;
		/// <summary>The root's heading as instantiated: the one the sky and the probes were captured in.</summary>
		public float CaptureYaw;
		public readonly List<(VpeRoomDescriptor.Spot Spot, Transform Anchor)> Spots = new();
		/// <summary>The sky and the fog, or null when the room sets none.</summary>
		public VpeRoomEnvironmentFrame Environment;
		public readonly List<(Transform Node, VpeRoomReflectionProbe Spec)> ReflectionProbes = new();
		public LightmapData[] Lightmaps = Array.Empty<LightmapData>();
		public LightmapsMode LightmapsMode = LightmapsMode.NonDirectional;
		public readonly List<(Renderer Renderer, int Index, Vector4 ScaleOffset)> LightmapBindings = new();
		/// <summary>The lights left after the baked ones went, with their restored intensity.</summary>
		public readonly List<(Light Light, float Intensity)> RealtimeLights = new();
		/// <summary>What was made for the room (textures, materials, clips, sky, probes, lightmaps), destroyed with it.</summary>
		public readonly List<Object> OwnedAssets = new();
		/// <summary>The imports that own the room's meshes and glTF materials and textures, disposed with it.</summary>
		public readonly List<IDisposable> OwnedImports = new();

		public void Destroy()
		{
			if (Root) {
				DestroyObject(Root);
			}
			Root = null;
			foreach (var asset in OwnedAssets) {
				if (asset) {
					DestroyObject(asset);
				}
			}
			OwnedAssets.Clear();
			foreach (var owned in OwnedImports) {
				try {
					owned?.Dispose();
				} catch (Exception e) {
					// one that can't be disposed keeps the rest from going no longer
					Logger.Error(e, "An import of the room can't be disposed.");
				}
			}
			OwnedImports.Clear();
		}

		internal static void DestroyObject(Object obj)
		{
			if (Application.isPlaying) {
				Object.Destroy(obj);
			} else {
				Object.DestroyImmediate(obj);
			}
		}
	}

	/// <summary>
	/// Loads a VR room: a <c>.vpr</c>, or the room a <c>.vpe</c> carries below <c>room/</c>. The scene goes through
	/// the same importer as a table's, with only room components allowed, and the room adds its environment
	/// (sky, probes, fog) and lightmaps, which are generated DDS (BC6H/BC7) read straight into textures.
	/// Nothing below <c>table/</c> is read.
	/// </summary>
	public sealed class RuntimeRoomReader
	{
		/// <summary>The scene file below <c>room/</c>.</summary>
		public const string SceneFile = "room.glb";
		public const string DescriptorFile = "manifest";
		public const string EnvironmentFile = "environment";
		/// <summary>The package format rooms came with: older packages carry none.</summary>
		public const int RoomFormatVersion = 3;

		/// <summary>The decoded bytes of a room's generated lighting data (sky, probes, lightmaps) at most.</summary>
		public const long DefaultMaxLightingBytes = 256L << 20;
		/// <summary>The bytes of all the room's entries together at most, unpacked.</summary>
		public const long MaxRoomBytes = 2L << 30;
		/// <summary>The bytes of <c>room.glb</c> at most.</summary>
		public const long MaxSceneBytes = 768L << 20;
		/// <summary>The bytes of <c>items.json</c> at most.</summary>
		public const long MaxItemsBytes = 32L << 20;
		/// <summary>The triangles of the room's meshes at most: ten times the authoring budget (plan 8.6).</summary>
		public const long MaxTriangles = 3_000_000;
		/// <summary>The GPU bytes of the room's material textures at most: four times the authoring budget.</summary>
		public const long MaxTextureBytes = 1L << 30;

		private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

		private static readonly HashSet<Type> AllowedComponents = new() {
			typeof(RoomComponent),
			typeof(RoomTableSpotComponent),
			typeof(RoomAmbienceComponent),
			typeof(RoomBrowserSpotComponent),
		};

		private readonly string _path;

		public RuntimeRoomReader(string path)
		{
			_path = path;
		}

		/// <summary>The most the room's lighting data may take decoded.</summary>
		public long MaxLightingBytes { get; set; } = DefaultMaxLightingBytes;

		/// <summary>Whether a room may carry components of this type: room components only, never behaviour of a table.</summary>
		public static bool IsAllowed(Type type) => AllowedComponents.Contains(type);

		/// <summary>Reads only the descriptor, for a library listing. Throws <see cref="InvalidPackageException"/>.</summary>
		public static VpeRoomDescriptor ReadDescriptor(string path, CancellationToken cancellationToken = default)
		{
			using var storage = Open(path, cancellationToken);
			var (folder, _) = RoomFolder(storage);
			return ReadDescriptor(folder);
		}

		/// <summary>Loads the room under <paramref name="parent"/>, its root inactive. Main thread.</summary>
		public async Task<VpeLoadedRoom> LoadAsync(Transform parent, CancellationToken cancellationToken = default)
		{
			if (string.IsNullOrWhiteSpace(_path)) {
				throw new ArgumentException("No room path was provided.");
			}
			if (!File.Exists(_path)) {
				throw new FileNotFoundException($"Cannot find the room at {_path}");
			}
			using var storage = await Task.Run(() => Open(_path, cancellationToken), cancellationToken);
			var (folder, _) = RoomFolder(storage);
			var descriptor = ReadDescriptor(folder);
			var lengths = CheckEntries(storage, folder.Name);

			var room = new VpeLoadedRoom { Descriptor = descriptor };
			PackageSceneImporter scene = null;
			Task<PackageSceneImporter.MaterialPrefetchResult> prefetch = null;
			PackageSceneImporter.MaterialPrefetchResult materials = null;
			try {
				scene = new PackageSceneImporter(_path, folder, SceneFile, descriptor.RootNodeId, "room", IsAllowed) {
					ResolutionDivisor = VpeTextureCookSettings.ResolutionDivisor,
					CompressTextures = VpeTextureCookSettings.CompressTextures,
					// no cameras: a room's glTF brings meshes and lights, everything else is a room component
					InstantiationMask = ComponentType.Mesh | ComponentType.Light,
					Preflight = glb => VpeGlbPreflight.CheckImages(glb, MaxTextureBytes, "room"),
					StageInactive = true,
					// what the resolver derives for the room's materials is the room's: counted and destroyed with it
					DerivedTextures = room.OwnedAssets,
				};
				prefetch = Task.Run(() => PackageSceneImporter.PrefetchMaterialData(folder), cancellationToken);
				List<PackagedItems.Node> nodes;
				try {
					nodes = folder.TryGetFile(PackageApi.ItemsFile, out _, PackageApi.Packer.FileExtension)
						? PackagedItems.Read(folder)
						: new List<PackagedItems.Node>();
				} catch (Exception e) when (e is not OperationCanceledException and not InvalidPackageException) {
					throw new InvalidPackageException($"The room's objects can't be read: {e.Message}", e);
				}

				try {
					room.Root = await scene.ImportModelsAsync(parent, null, cancellationToken);
				} finally {
					if (scene.Gltf != null) {
						room.OwnedImports.Add(scene.Gltf);
					}
				}
				room.Root.SetActive(false);
				room.CaptureYaw = room.Root.transform.eulerAngles.y;
				CheckTriangles(room.Root);
				// what the scene's own images leave is for the material profiles' textures
				scene.MaxMaterialTextureBytes = MaxTextureBytes - CheckTextureBytes(room, scene.Gltf);
				scene.BuildRefs();

				var preparing = scene.PrepareMaterialTexturesAsync(storage, prefetch, cancellationToken, null);
				prefetch = null; // joined by the preparation
				var baked = new HashSet<Light>();
				try {
					// the ambience's sounds; of the assets, sound assets only
					await scene.Files.UnpackSoundsRuntime(cancellationToken, null);
					room.OwnedAssets.AddRange(scene.Files.AudioClips);
					await scene.Files.UnpackAssetsRuntime(cancellationToken, null, typeof(SoundAsset).IsAssignableFrom);
					room.OwnedAssets.AddRange(scene.Files.Assets);
					var references = await scene.RestoreItemsAsync(nodes, null, cancellationToken);
					await scene.RestoreReferencesAsync(references, null, cancellationToken);
					VpeLightRestore.RestoreLightProfiles(room.Root, folder, scene.Node, room: true, baked);
				} finally {
					materials = await preparing;
				}
				await scene.ApplyMaterialProfilesAsync(materials);
				if (materials?.Textures != null) {
					room.OwnedAssets.AddRange(materials.Textures.Values);
				}
				materials = null;
				OwnMaterials(room, scene.Gltf);
				CheckTextureBytes(room, scene.Gltf);
				// also the glTF ones that no profile replaced, but not glTFast's default, which every import shares
				var shared = scene.Gltf?.GetDefaultMaterial();
				foreach (var material in room.Root.GetComponentsInChildren<Renderer>(true)
					         .SelectMany(r => r.sharedMaterials).Where(m => m && m != shared).Distinct()) {
					VpeRoomEnvironment.AdaptMaterial(material);
				}

				foreach (var light in room.Root.GetComponentsInChildren<Light>(true)) {
					// a removed one can still be there until the frame ends
					if (!baked.Contains(light)) {
						room.RealtimeLights.Add((light, light.intensity));
					}
				}
				foreach (var spot in descriptor.Spots) {
					var anchor = scene.Node(spot.NodeId);
					if (!anchor || !anchor.IsChildOf(room.Root.transform)) {
						throw new InvalidPackageException($"The room's spot '{spot.Id}' names no object of the room.");
					}
					room.Spots.Add((spot, anchor));
				}

				var budget = MaxLightingBytes;
				ReadEnvironment(folder, lengths, scene, room, ref budget);
				cancellationToken.ThrowIfCancellationRequested();
				return room;

			} catch {
				try {
					// the prefetch reads the storage: it's joined before the storage closes
					if (prefetch != null) {
						try {
							PackageSceneImporter.DestroyPreparedTextures(await prefetch);
						} catch (Exception) {
							// the load's own failure is the one reported
						}
					}
					PackageSceneImporter.DestroyPreparedTextures(materials);
					if (room.Root) {
						OwnMaterials(room, scene?.Gltf);
					}
					var files = scene?.Files;
					if (files != null) {
						var owned = new HashSet<Object>(room.OwnedAssets);
						room.OwnedAssets.AddRange(files.AudioClips.Where(owned.Add));
						room.OwnedAssets.AddRange(files.Assets.Where(owned.Add));
					}
				} catch (Exception e) {
					Logger.Warn(e, "Cleaning up after a failed room load failed.");
				} finally {
					room.Destroy();
				}
				throw;
			}
		}

		/// <summary>
		/// Checks the sizes integrity.json lists for the room's entries (which opening the package checked) against the
		/// room limits, before anything is read, and returns them by path. Paths compare ignoring case, as the
		/// container looks them up. Throws <see cref="InvalidPackageException"/>.
		/// </summary>
		internal static Dictionary<string, long> CheckEntries(IPackageStorage storage, string folderName)
		{
			var lengths = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
			var manifest = VpeIntegrity.ReadManifest(storage);
			if (manifest?.Entries != null) {
				foreach (var entry in manifest.Entries) {
					lengths[entry.Path] = entry.Length;
				}
			}
			var prefix = folderName + "/";
			long total = 0;
			foreach (var (path, length) in lengths) {
				if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) {
					total += length;
				}
			}
			if (total > MaxRoomBytes) {
				throw new InvalidPackageException($"The room takes {MiB(total)} MiB, more than the {MiB(MaxRoomBytes)} MiB a room may.");
			}
			if (!storage.GetFolder(folderName).TryGetFile(SceneFile, out _)) {
				throw new InvalidPackageException("The room has no scene.");
			}
			if (lengths.TryGetValue(prefix + SceneFile, out var scene) && scene > MaxSceneBytes) {
				throw new InvalidPackageException($"The room's scene takes {MiB(scene)} MiB, more than the {MiB(MaxSceneBytes)} MiB it may.");
			}
			if (lengths.TryGetValue(prefix + PackageApi.ItemsFile + PackageApi.Packer.FileExtension, out var items) && items > MaxItemsBytes) {
				throw new InvalidPackageException($"The room's objects take {MiB(items)} MiB, more than the {MiB(MaxItemsBytes)} MiB they may.");
			}
			return lengths;
		}

		// what is drawn: every renderer's mesh counts, also a mesh many renderers share
		private static void CheckTriangles(GameObject root)
		{
			long triangles = 0;
			var counts = new Dictionary<Mesh, long>();
			void Add(Mesh mesh)
			{
				if (!mesh) {
					return;
				}
				if (!counts.TryGetValue(mesh, out var count)) {
					for (var i = 0; i < mesh.subMeshCount; i++) {
						if (mesh.GetTopology(i) == MeshTopology.Triangles) {
							count += (long)mesh.GetIndexCount(i) / 3;
						}
					}
					counts[mesh] = count;
				}
				triangles += count;
			}
			foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true)) {
				Add(filter.sharedMesh);
			}
			foreach (var skinned in root.GetComponentsInChildren<SkinnedMeshRenderer>(true)) {
				Add(skinned.sharedMesh);
			}
			if (triangles > MaxTriangles) {
				throw new InvalidPackageException($"The room has {triangles:N0} triangles, more than the {MaxTriangles:N0} a room may.");
			}
		}

		// The materials the resolver made for the room's renderers are the room's. The glTF ones go with the import,
		// and glTFast's default material is shared by every import: neither is the room's to destroy.
		private static void OwnMaterials(VpeLoadedRoom room, GltfImport gltf)
		{
			var owned = new HashSet<Object>(room.OwnedAssets);
			if (gltf != null) {
				for (var i = 0; i < gltf.MaterialCount; i++) {
					owned.Add(gltf.GetMaterial(i));
				}
				owned.Add(gltf.GetDefaultMaterial());
			}
			foreach (var renderer in room.Root.GetComponentsInChildren<Renderer>(true)) {
				foreach (var material in renderer.sharedMaterials) {
					if (material && owned.Add(material)) {
						room.OwnedAssets.Add(material);
					}
				}
			}
		}

		// the textures the room holds on the GPU: the glTF's, the ones its material profiles brought, and every one
		// its renderers' materials sample, which includes what the material resolver derived from them (normal
		// maps repacked, mask maps remapped)
		private static long CheckTextureBytes(VpeLoadedRoom room, GltfImport gltf)
		{
			var textures = new HashSet<Texture>(room.OwnedAssets.OfType<Texture>());
			if (gltf != null) {
				for (var i = 0; i < gltf.TextureCount; i++) {
					var texture = gltf.GetTexture(i);
					if (texture) {
						textures.Add(texture);
					}
				}
			}
			if (room.Root) {
				var materials = new HashSet<Material>();
				foreach (var renderer in room.Root.GetComponentsInChildren<Renderer>(true)) {
					foreach (var material in renderer.sharedMaterials) {
						if (material && materials.Add(material)) {
							foreach (var id in material.GetTexturePropertyNameIDs()) {
								var texture = material.GetTexture(id);
								if (texture) {
									textures.Add(texture);
								}
							}
						}
					}
				}
			}
			long bytes = 0;
			foreach (var texture in textures) {
				bytes += GpuBytes(texture);
			}
			if (bytes > MaxTextureBytes) {
				throw new InvalidPackageException($"The room's textures take {MiB(bytes)} MiB, more than the {MiB(MaxTextureBytes)} MiB a room may.");
			}
			return bytes;
		}

		private static IPackageStorage Open(string path, CancellationToken cancellationToken)
		{
			try {
				return PackageApi.StorageManager.OpenStorage(path, cancellationToken);
			} catch (Exception e) when (e is not OperationCanceledException) {
				throw new InvalidPackageException($"This file can't be opened as a VR room: {e.Message}", e);
			}
		}

		// A room package's room/, or the one a table carries. Never anything of a table's.
		private static (IPackageFolder Folder, VpePackageManifest Manifest) RoomFolder(IPackageStorage storage)
		{
			var manifest = VpePackageManifestIo.TryRead(storage)
				?? throw new InvalidPackageException("This file has no package manifest: it is no VR room.");
			if (manifest.FormatVersion < RoomFormatVersion) {
				throw new InvalidPackageException($"This package uses format version {manifest.FormatVersion}; rooms start with version {RoomFormatVersion}. Export it again.");
			}
			if (manifest.FormatVersion > PackageApi.FormatVersion) {
				throw new InvalidPackageException($"This room uses format version {manifest.FormatVersion}, but this build only supports up to version {PackageApi.FormatVersion}. Update VPE to load it.");
			}
			var embedded = VpePackageKinds.Of(manifest) == VpePackageKinds.Table && manifest.Room == VpePackageKinds.EmbeddedRoomDescriptor;
			if (!embedded) {
				var kind = VpePackageKinds.Incompatibility(manifest, VpePackageKinds.Room);
				if (kind != null) {
					throw new InvalidPackageException(manifest.Room == null && VpePackageKinds.Of(manifest) == VpePackageKinds.Table
						? "This table carries no room of its own."
						: kind);
				}
			}
			IPackageFolder folder;
			try { folder = storage.GetFolder(VpePackageKinds.RoomFolder); }
			catch (ArgumentException) { folder = null; }
			if (folder == null) {
				throw new InvalidPackageException($"This package has no '{VpePackageKinds.RoomFolder}/' folder.");
			}
			return (folder, manifest);
		}

		private static VpeRoomDescriptor ReadDescriptor(IPackageFolder folder)
		{
			if (!folder.TryGetFile(DescriptorFile, out var file, PackageApi.Packer.FileExtension)) {
				throw new InvalidPackageException($"The room has no descriptor ('{VpePackageKinds.EmbeddedRoomDescriptor}').");
			}
			byte[] json;
			using (var stream = file.AsStream()) {
				json = VpeIntegrity.ReadBounded(stream, VpeIntegrity.MaxManifestBytes);
			}
			var descriptor = VpeRoomDescriptor.Read(json);
			var incompatibility = SchemaIncompatibility(descriptor);
			if (incompatibility != null) {
				throw new InvalidPackageException(incompatibility);
			}
			return descriptor;
		}

		/// <summary>Why this build can't load a room by the schemas its descriptor lists, or null.</summary>
		public static string SchemaIncompatibility(VpeRoomDescriptor descriptor)
		{
			var schemas = descriptor.Schemas ?? new Dictionary<string, int>();
			var items = VpePackageSchemas.ItemsIncompatibility(new VpePackageManifest { Schemas = schemas, WrittenBy = descriptor.Title });
			if (items != null) {
				return items.Replace("table", "room");
			}
			foreach (var (schema, supported) in new[] {
				(VpePackageSchemas.Materials, VpeMaterialSchema.Version),
				(VpePackageSchemas.Lights, VpeLightsPayload.CurrentVersion),
				(VpeRoomSchemas.Environment, VpeRoomEnvironmentPayload.CurrentVersion),
			}) {
				if (schemas.TryGetValue(schema, out var version) && version != supported) {
					return VpePackageSchemas.PayloadIncompatibility(schema, version, supported).Replace("table", "room");
				}
			}
			return null;
		}

		// The length of every entry, from integrity.json, which opening the package checked against the archive.
		private static void ReadEnvironment(IPackageFolder folder, Dictionary<string, long> lengths, PackageSceneImporter scene, VpeLoadedRoom room, ref long budget)
		{
			if (!folder.TryGetFolder(PackageApi.MetaFolder, out var meta)
				|| !meta.TryGetFile(EnvironmentFile, out var file, PackageApi.Packer.FileExtension)) {
				return;
			}
			byte[] json;
			using (var stream = file.AsStream()) {
				json = VpeIntegrity.ReadBounded(stream, VpeIntegrity.MaxManifestBytes);
			}
			var payload = VpeRoomEnvironmentPayload.Read(json);

			// a file several entries name is read, made and charged once
			var left = budget;
			var limit = budget;
			var made = new Dictionary<string, (bool Cube, VpeDdsFormat Format, Texture Texture)>(StringComparer.OrdinalIgnoreCase);
			Texture Load(string path, bool cube, VpeDdsFormat format, string name)
			{
				if (made.TryGetValue(path, out var known)) {
					if (known.Cube != cube || known.Format != format) {
						throw new InvalidPackageException($"The room's '{path}' is named as two different kinds of lighting data.");
					}
					return known.Texture;
				}
				var image = ReadDds(folder, lengths, path, ref left, cube, format);
				Texture texture = cube ? image.CreateCubemap(name) : image.CreateTexture2D(name);
				Own(room, texture);
				made[path] = (cube, format, texture);
				return texture;
			}

			if (payload.Sky != null || payload.Fog != null) {
				room.Environment = new VpeRoomEnvironmentFrame();
			}
			if (payload.Sky != null) {
				var sky = payload.Sky;
				Texture cubemap = sky.Kind switch {
					VpeRoomEnvironmentPayload.SkyKinds.Cubemap => Load(sky.Cubemap, true, VpeDdsFormat.Bc6h, "Room Sky"),
					VpeRoomEnvironmentPayload.SkyKinds.Color => Own(room, new VpeSkyGradient(sky.Color, sky.Color, sky.Color, 1f).CreateCubemap(16)),
					_ => Own(room, new VpeSkyGradient(sky.Top, sky.Horizon, sky.Bottom, sky.Sharpness).CreateCubemap(64)),
				};
				room.Environment.Sky = new VpeRoomSky { Cubemap = cubemap, ExposureEv = sky.IntensityEv, Rotation = sky.Rotation };
				if (payload.Backdrop != null) {
					room.Environment.Sky.Backdrop = Load(payload.Backdrop.Cubemap, true, VpeDdsFormat.Bc6h, "Room Backdrop");
					room.Environment.Sky.BackdropExposureEv = payload.Backdrop.IntensityEv - sky.IntensityEv;
					room.Environment.Sky.BackdropRotation = payload.Backdrop.Rotation - sky.Rotation;
				}
			}
			if (payload.Fog != null) {
				room.Environment.Fog = new VpeRoomFog {
					Enabled = payload.Fog.Enabled,
					Color = payload.Fog.Color,
					Start = payload.Fog.Start,
					End = payload.Fog.End,
					Density = payload.Fog.Density,
				};
			}
			foreach (var probe in payload.ReflectionProbes) {
				var node = RoomNode(scene, room, probe.NodeId, "reflection probe");
				var cubemap = Load(probe.Cubemap, true, VpeDdsFormat.Bc6h, "Room Probe");
				room.ReflectionProbes.Add((node, new VpeRoomReflectionProbe {
					Cubemap = cubemap,
					Size = probe.Size,
					Offset = probe.Offset,
					BoxProjection = probe.BoxProjection,
					BlendDistance = probe.BlendDistance,
					Importance = probe.Importance,
					Intensity = probe.Intensity,
				}));
			}
			if (payload.Lightmaps != null && payload.Lightmaps.Maps.Count > 0) {
				var lightmaps = payload.Lightmaps;
				var directional = lightmaps.Mode == VpeRoomEnvironmentPayload.LightmapModes.Directional;
				room.LightmapsMode = directional ? LightmapsMode.CombinedDirectional : LightmapsMode.NonDirectional;
				room.Lightmaps = new LightmapData[lightmaps.Maps.Count];
				// the pipeline's copy of a lightmap (URP reads them through its reference exposure), once per file
				var adapted = new Dictionary<Texture2D, Texture2D>();
				Texture2D Adapt(Texture2D color)
				{
					if (adapted.TryGetValue(color, out var known)) {
						return known;
					}
					// the copy is what the GPU holds: charged instead of the file's texture, which goes; checked before
					// it is made
					var original = GpuBytes(color);
					var copy = VpeRoomEnvironment.AdaptLightmap(color, left + original);
					if (copy != color) {
						Own(room, copy);
						var extra = GpuBytes(copy) - original;
						if (extra > left) {
							throw new InvalidPackageException($"The room's lighting data takes more than the {MiB(limit)} MiB a room may.");
						}
						left -= System.Math.Max(0, extra);
						room.OwnedAssets.Remove(color);
						VpeLoadedRoom.DestroyObject(color);
					}
					adapted[color] = copy;
					return copy;
				}
				for (var i = 0; i < lightmaps.Maps.Count; i++) {
					var map = lightmaps.Maps[i];
					var data = new LightmapData { lightmapColor = Adapt((Texture2D)Load(map.Color, false, VpeDdsFormat.Bc6h, "Room Lightmap " + i)) };
					if (directional && map.Direction != null) {
						data.lightmapDir = (Texture2D)Load(map.Direction, false, VpeDdsFormat.Bc7, "Room Lightmap Dir " + i);
					}
					room.Lightmaps[i] = data;
				}
				foreach (var binding in lightmaps.Renderers) {
					var node = RoomNode(scene, room, binding.NodeId, "lightmapped renderer");
					var renderers = node.GetComponents<Renderer>();
					if (binding.Slot >= renderers.Length) {
						Logger.Warn($"The room's object '{node.name}' has no renderer {binding.Slot} for its lightmap; it stays unlit by it.");
						continue;
					}
					var s = binding.ScaleOffset;
					room.LightmapBindings.Add((renderers[binding.Slot], binding.Index, new Vector4(s[0], s[1], s[2], s[3])));
				}
			}
			budget = left;
		}

		private static Transform RoomNode(PackageSceneImporter scene, VpeLoadedRoom room, string nodeId, string what)
		{
			var node = scene.Node(nodeId);
			if (!node || !node.IsChildOf(room.Root.transform)) {
				throw new InvalidPackageException($"A {what} of the room names no object of the room ('{nodeId}').");
			}
			return node;
		}

		// what a texture takes on the GPU, from its size, format, layers and mips
		internal static long GpuBytes(Texture texture)
		{
			if (!texture || texture.graphicsFormat == GraphicsFormat.None) {
				return 0;
			}
			// layers stay through the mips, a volume's depth halves with them
			var (layers, depth) = texture switch {
				Cubemap => (6, 1),
				CubemapArray array => (6 * array.cubemapCount, 1),
				Texture2DArray array => (array.depth, 1),
				Texture3D volume => (1, volume.depth),
				RenderTexture { dimension: UnityEngine.Rendering.TextureDimension.Cube } => (6, 1),
				RenderTexture { dimension: UnityEngine.Rendering.TextureDimension.Tex3D } target => (1, target.volumeDepth),
				RenderTexture target => (System.Math.Max(1, target.volumeDepth), 1),
				_ => (1, 1),
			};
			var samples = texture is RenderTexture { antiAliasing: > 1 } msaa ? msaa.antiAliasing : 1;
			var mips = System.Math.Max(1, texture.mipmapCount);
			long bytes = 0;
			for (var mip = 0; mip < mips; mip++) {
				bytes += (long)GraphicsFormatUtility.ComputeMipmapSize(System.Math.Max(1, texture.width >> mip), System.Math.Max(1, texture.height >> mip), texture.graphicsFormat)
					* System.Math.Max(1, depth >> mip);
			}
			return bytes * layers * samples;
		}

		private static T Own<T>(VpeLoadedRoom room, T asset) where T : Object
		{
			room.OwnedAssets.Add(asset);
			return asset;
		}

		// A generated DDS of the room, checked against what is left of the room's budget before it is read.
		private static VpeDdsImage ReadDds(IPackageFolder folder, Dictionary<string, long> lengths, string path, ref long budget, bool cube, VpeDdsFormat format)
		{
			if (!VpeRoomPaths.IsEntry(path) || !path.EndsWith(".dds", StringComparison.OrdinalIgnoreCase)) {
				throw new InvalidPackageException($"'{path}' isn't a DDS file of the room.");
			}
			var parts = path.Split('/');
			var dir = folder;
			for (var i = 0; i < parts.Length - 1; i++) {
				if (!dir.TryGetFolder(parts[i], out dir)) {
					throw new InvalidPackageException($"The room's '{path}' is missing.");
				}
			}
			if (!dir.TryGetFile(parts[^1], out var file)) {
				throw new InvalidPackageException($"The room's '{path}' is missing.");
			}
			if (!lengths.TryGetValue(folder.Name + "/" + path, out var length)) {
				throw new InvalidPackageException($"The room's '{path}' isn't in the package's integrity list.");
			}
			if (length - VpeDdsImage.DataOffset > budget) {
				throw new InvalidPackageException($"The room's lighting data is larger than the {MiB(DefaultMaxLightingBytes)} MiB a room may have.");
			}
			VpeDdsImage image;
			using (var stream = file.AsStream()) {
				image = VpeDdsImage.Parse(stream, length, System.Math.Min(budget, VpeDdsImage.MaxDataBytes));
			}
			if (image.IsCubemap != cube) {
				throw new InvalidPackageException($"The room's '{path}' is {(image.IsCubemap ? "a cubemap" : "no cubemap")}, {(cube ? "a cubemap" : "a 2D texture")} is needed.");
			}
			if (image.Format != format) {
				throw new InvalidPackageException($"The room's '{path}' is {image.Format}, {format} is needed.");
			}
			if (!VpeDdsImage.IsSupported(image.Format)) {
				throw new InvalidPackageException($"This GPU can't sample the room's '{path}' ({image.Format}).");
			}
			budget -= image.Data.LongLength;
			return image;
		}

		private static long MiB(long bytes) => bytes >> 20;
	}
}
