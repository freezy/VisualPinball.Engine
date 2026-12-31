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
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GLTFast;
using GLTFast.Logging;
using NLog;
using UnityEngine;
using UnityEngine.Networking;
using Logger = NLog.Logger;

#if UNITY_EDITOR
using UnityEditor;
#endif

namespace VisualPinball.Unity
{
	public class PackagedFiles
	{
		private const int RuntimeYieldInterval = 8;
		public RollingSoundGraph Rolling { get; }

		private readonly IPackageFolder _tableFolder;
		private readonly PackagedRefs _typeLookup;

		private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

		public PackagedFiles(IPackageFolder tableFolder, PackagedRefs typeLookup)
		{
			_tableFolder = tableFolder;
			_typeLookup = typeLookup;
			Rolling = new RollingSoundGraph(this, tableFolder);
		}

		private string UniqueName(IPackageFolder folder, string name, string fileExtension = null)
		{
			var baseName = name;
			var i = 1;
			while (true) {
				if (folder.TryGetFile(name, out _, fileExtension ?? PackageApi.Packer.FileExtension)) {
					name = $"{baseName} ({++i})";
				} else {
					return name;
				}
			}
		}

		#region Collider Meshes

		// Different components can share a folded entity ID. Keep the owner itself in the key.
		private readonly Dictionary<(IColliderMesh Owner, int Index), string> _colliderMeshGuids = new();
		private readonly Dictionary<string, Mesh> _colliderMeshes = new();
		private Dictionary<string, ColliderMeshMetaPackable> _colliderMeshMeta;

		public string GetColliderMeshGuid(IColliderMesh cm, ushort index)
		{
			return _colliderMeshGuids.GetValueOrDefault((cm, index));
		}

		public void AddColliderMeshGuid(IColliderMesh cm, string guid, int index)
		{
			_colliderMeshGuids.Add((cm, index), guid);
		}

#if UNITY_EDITOR
		public async Task UnpackMeshes(string assetPath)
		{
			if (!_tableFolder.TryGetFolder(PackageApi.MetaFolder, out var metaFolder)) {
				return;
			}
			if (!_tableFolder.TryGetFile(PackageApi.ColliderMeshesFile, out var colliderMeshes)) {
				return;
			}
			if (!metaFolder.TryGetFile(PackageApi.ColliderMeshesMeta, out var colliderMeta, PackageApi.Packer.FileExtension)) {
				return;
			}
			var glbPath = Path.Combine(assetPath, "colliders.glb");
			try {
				AssetDatabase.StartAssetEditing();

				// dump glb
				await using var glbFileStream = new FileStream(glbPath, FileMode.Create, FileAccess.Write);
				await colliderMeshes.AsStream().CopyToAsync(glbFileStream);

			} finally {
				// resume asset database refreshing
				AssetDatabase.StopAssetEditing();
				AssetDatabase.Refresh();
			}

			var glbRelativePath = Path.GetRelativePath(Path.Combine(Application.dataPath, ".."), glbPath);
			var glbPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(glbRelativePath);
			if (glbPrefab == null) {
				throw new Exception($"Could not load colliders.glb at path: {glbRelativePath}");
			}

			_colliderMeshMeta = ColliderMeshMetaPackable.Unpack(colliderMeta.GetData());
			var n = glbPrefab.transform.childCount;
			_colliderMeshes.Clear();
			for (var i = 0; i < n; i++) {
				var collider = glbPrefab.transform.GetChild(i);
				var key = collider.name; // key is guid-index
				if (_colliderMeshMeta.TryGetValue(key, out var meta)) {
					if (meta.PrefabGuid != null) {
						var prefabPath = AssetDatabase.GUIDToAssetPath(meta.PrefabGuid);
						if (prefabPath != null) {
							var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
							if (prefab != null) {
								// this is only half-tested (with empty string), since we currently don't have prefabs with a deeper hierarchy
								var meshGo = prefab.transform.Find(meta.PathWithinPrefab);
								if (meshGo != null) {
									var meshFilter = meshGo.GetComponent<MeshFilter>();
									if (meshFilter != null) {
										var mesh = meshGo.GetComponent<MeshFilter>().sharedMesh;
										if (mesh != null) {
											collider.GetComponent<MeshFilter>().sharedMesh = mesh;
										}
									} else {
										Logger.Warn($"Cannot find mesh at path {meta.PathWithinPrefab} in prefab {prefabPath}.");
									}
								} else {
									Logger.Warn($"Cannot find mesh at path {meta.PathWithinPrefab} in prefab {prefabPath}.");
								}
							} else {
								Logger.Warn($"Cannot load prefab for collider mesh at {prefabPath}.");
							}
						} else {
							Logger.Warn($"Cannot find prefab for collider mesh {key}.");
						}
					}
				} else {
					Logger.Warn($"Cannot fine meta data for collider mesh {key}.");
				}
				_colliderMeshes.Add(key, collider.GetComponent<MeshFilter>().sharedMesh);
			}
		}
#endif

		public async Task UnpackMeshesRuntime(CancellationToken cancellationToken = default)
		{
			if (!_tableFolder.TryGetFile(PackageApi.ColliderMeshesFile, out var colliderMeshes)) {
				return;
			}

			var colliderMeshData = colliderMeshes.GetData();
			if (colliderMeshData == null || colliderMeshData.Length == 0) {
				return;
			}

			var importRoot = new GameObject("__vpe_runtime_colliders");
			importRoot.hideFlags = HideFlags.HideAndDontSave;
			try {
				// Colliders need placeholder materials too; use the pipeline generator included in players.
				var gltf = new GltfImport(downloadProvider: new PackageSceneImporter.NoDownloads(), deferAgent: new GLTFast.UninterruptedDeferAgent(), materialGenerator: RuntimeGltfMaterialGenerator.Create(), logger: new ConsoleLogger());
				var loaded = await gltf.Load(colliderMeshData, cancellationToken: cancellationToken);
				cancellationToken.ThrowIfCancellationRequested();
				if (!loaded) {
					throw new Exception("Unable to load colliders.glb from .vpe package.");
				}

				var instantiated = await gltf.InstantiateMainSceneAsync(importRoot.transform, cancellationToken);
				cancellationToken.ThrowIfCancellationRequested();
				if (!instantiated) {
					throw new Exception("Unable to instantiate colliders.glb scene.");
				}

				_colliderMeshes.Clear();
				foreach (var meshFilter in importRoot.GetComponentsInChildren<MeshFilter>(true)) {
					if (!meshFilter || !meshFilter.sharedMesh || meshFilter.transform == importRoot.transform) {
						continue;
					}

					_colliderMeshes[meshFilter.gameObject.name] = meshFilter.sharedMesh;
				}

			} finally {
				if (Application.isPlaying) {
					UnityEngine.Object.Destroy(importRoot);
				} else {
					UnityEngine.Object.DestroyImmediate(importRoot);
				}
			}
		}

		public Mesh GetColliderMesh(string guid, int index)
		{
			return _colliderMeshes.GetValueOrDefault($"{guid}-{index}");
		}

		#endregion

		#region Assets

		private readonly HashSet<ScriptableObject> _scriptableObjects = new();
		private readonly Dictionary<int, ScriptableObject> _deserializedAssets = new();
		private readonly Dictionary<int, MetaPackable> _assetMetas = new();

		public int AddAsset<T>(T scriptableObject) where T : ScriptableObject
		{
			if (scriptableObject == null) {
				return 0;
			}

			var instanceId = UnityObjectId.Get(scriptableObject);
			if (!_typeLookup.HasType(scriptableObject.GetType())) {
				throw new Exception($"Unsupported asset type {scriptableObject.GetType().FullName}");
			}

			if (!_assetMetas.ContainsKey(instanceId)) {
				_scriptableObjects.Add(scriptableObject);
				var packer = PackerFactory.GetPacker<T>();
				_assetMetas.Add(instanceId, packer != null
					? packer.Pack(instanceId, scriptableObject, this)
					: new MetaPackable { InstanceId = UnityObjectId.Get(scriptableObject) }
				);
			}

			return instanceId;
		}

		public T GetAsset<T>(int instanceId) where T : ScriptableObject
		{
			if (_deserializedAssets.TryGetValue(instanceId, out var asset)) {
				return asset as T;
			}
			return null;
		}

		/// <summary>PackAs names of all asset types written by PackAssets, for the manifest.</summary>
		public IReadOnlyCollection<string> UsedAssetTypeNames => _usedAssetTypeNames;
		private readonly HashSet<string> _usedAssetTypeNames = new();

		public void PackAssets()
		{
			Rolling.Write(_scriptableObjects.OfType<PhysicsMaterialAsset>().ToArray());
			if (_scriptableObjects.Count == 0) {
				return;
			}
			var assetFolder = _tableFolder.AddFolder(PackageApi.AssetFolder);
			foreach (var so in _scriptableObjects) {
				var subFolder = _typeLookup.GetName(so.GetType());
				_usedAssetTypeNames.Add(subFolder);
				if (!assetFolder.TryGetFolder(subFolder, out var assetTypeFolder)) {
					assetTypeFolder = assetFolder.AddFolder(subFolder);
				}
				var name = UniqueName(assetTypeFolder, so.name);

				// pack file
				var file = assetTypeFolder.AddFile(name, PackageApi.Packer.FileExtension);
				file.SetData(MetaPackable.Pack(so));

				// pack meta
				var fileMeta = assetTypeFolder.AddFile($"{name}.meta", PackageApi.Packer.FileExtension);
				fileMeta.SetData(MetaPackable.PackMeta(_assetMetas[UnityObjectId.Get(so)]));
			}
		}

#if UNITY_EDITOR
		public void UnpackAssets(string assetPath)
		{
			if (!_tableFolder.TryGetFolder(PackageApi.AssetFolder, out var assetFolder)) {
				return;
			}
			assetFolder.VisitFolders(assetTypeFolder => {
				assetTypeFolder.VisitFiles(assetFile => {

					if (assetFile.Name.Contains(".meta")) {
						return;
					}
					var metaFilename = $"{Path.GetFileNameWithoutExtension(assetFile.Name)}.meta{Path.GetExtension(assetFile.Name)}";
					if (!assetTypeFolder.TryGetFile(metaFilename, out var metaFile)) {
						throw new Exception($"Cannot find meta file {metaFilename} for {assetFile.Name}");
					}

					var type = _typeLookup.GetType(assetTypeFolder.Name);
					if (type == null) {
						throw new Exception($"Unknown asset type {assetTypeFolder.Name}");
					}

					var asset = PackageApi.Packer.Unpack(type, assetFile.GetData()) as ScriptableObject;
					if (asset == null) {
						throw new Exception($"Failed to unpack asset {assetFile.Name}");
					}

					var packer = PackerFactory.GetPacker(type);
					var meta = packer == null
						? MetaPackable.UnpackMeta(metaFile.GetData())
						: packer.Unpack(metaFile.GetData(), asset, this);

					var folder = Path.Combine(assetPath, assetTypeFolder.Name);
					if (!Directory.Exists(folder)) {
						Directory.CreateDirectory(folder);
					}
					var relativePath = Path.GetRelativePath(Path.Combine(Application.dataPath, ".."), folder);
					AssetDatabase.CreateAsset(asset, Path.Combine(relativePath, Path.GetFileNameWithoutExtension(assetFile.Name) + ".asset"));

					_deserializedAssets.Add(meta.InstanceId, asset);
				});
			});
		}
#endif

		/// <param name="allowType">The asset types the package may carry; another refuses it. Null for any.</param>
		public async Task UnpackAssetsRuntime(CancellationToken cancellationToken = default, Action<int, int> progress = null, Func<Type, bool> allowType = null)
		{
			if (!_tableFolder.TryGetFolder(PackageApi.AssetFolder, out var assetFolder)) {
				return;
			}

			var pendingAssets = new List<(IPackageFile AssetFile, IPackageFile MetaFile, Type Type)>();
			assetFolder.VisitFolders(assetTypeFolder => {
				var type = _typeLookup.GetType(assetTypeFolder.Name);
				if (type == null) {
					throw new Exception($"Unknown asset type {assetTypeFolder.Name}");
				}
				if (allowType != null && !allowType(type)) {
					throw new InvalidPackageException($"This package may not carry {assetTypeFolder.Name} assets.");
				}

				assetTypeFolder.VisitFiles(assetFile => {
					if (assetFile.Name.Contains(".meta")) {
						return;
					}

					var metaFilename = $"{Path.GetFileNameWithoutExtension(assetFile.Name)}.meta{Path.GetExtension(assetFile.Name)}";
					if (!assetTypeFolder.TryGetFile(metaFilename, out var metaFile)) {
						throw new Exception($"Cannot find meta file {metaFilename} for {assetFile.Name}");
					}

					pendingAssets.Add((assetFile, metaFile, type));
				});
			});

			for (var index = 0; index < pendingAssets.Count; index++) {
				cancellationToken.ThrowIfCancellationRequested();

				var pendingAsset = pendingAssets[index];
				var asset = PackageApi.Packer.Unpack(pendingAsset.Type, pendingAsset.AssetFile.GetData()) as ScriptableObject;
				if (asset == null) {
					throw new Exception($"Failed to unpack asset {pendingAsset.AssetFile.Name}");
				}

				MetaPackable meta;
				try {
					var packer = PackerFactory.GetPacker(pendingAsset.Type);
					meta = packer == null
						? MetaPackable.UnpackMeta(pendingAsset.MetaFile.GetData())
						: packer.Unpack(pendingAsset.MetaFile.GetData(), asset, this);
				} catch {
					DestroyUnpacked(asset);
					throw;
				}

				// an asset made earlier under the same id is replaced before anything refers to it
				if (_deserializedAssets.TryGetValue(meta.InstanceId, out var replaced) && replaced != asset) {
					DestroyUnpacked(replaced);
				}
				_deserializedAssets[meta.InstanceId] = asset;
				progress?.Invoke(index + 1, pendingAssets.Count);

				if ((index + 1) % RuntimeYieldInterval == 0) {
					await Task.Yield();
				}
			}
		}

		#endregion

		#region Sounds

		private readonly Dictionary<string, SoundMetaPackable> _soundMeta = new();
		private readonly Dictionary<string, AudioClip> _audioClips = new();

		/// <summary>The clips unpacked so far, for whoever owns the package's scene to destroy with it.</summary>
		internal IEnumerable<AudioClip> AudioClips => _audioClips.Values;

		/// <summary>The assets unpacked at runtime so far, for whoever owns the package's scene to destroy with it.</summary>
		internal IEnumerable<ScriptableObject> Assets => _deserializedAssets.Values;

#if UNITY_EDITOR
		public string Add(AudioClip clip)
		{
			if (!clip) {
				return null;
			}
			if (!_tableFolder.TryGetFolder(PackageApi.SoundFolder, out var soundFolder)) {
				soundFolder = _tableFolder.AddFolder(PackageApi.SoundFolder);
			}
			var path = AssetDatabase.GetAssetPath(clip);
			var guid = AssetDatabase.AssetPathToGUID(path);
			foreach (var existing in _soundMeta.Values) {
				if (existing.Guid == guid) return guid;
			}
			var extension = Path.GetExtension(path);
			var filename = UniqueName(soundFolder, Path.GetFileNameWithoutExtension(path), extension) + extension;
			using var writeStream = soundFolder.AddFile(filename).AsStream();
			using var readStream = File.OpenRead(VpeAudioAssetIndex.SourcePath(path));
			readStream.CopyTo(writeStream);

			var meta = new SoundMetaPackable {
				Guid = guid
			};
			// Capture the clip's import intent so editor re-import restores it instead of
			// falling back to Unity's defaults.
			if (AssetImporter.GetAtPath(path) is AudioImporter audioImporter) {
				meta = VpeAudioAssetIndex.Capture(audioImporter, guid);
			}
			_soundMeta.Add(filename, meta);

			return guid;
		}
#else
		public string Add(AudioClip clip)
		{
			throw new Exception("Cannot add AudioClip during runtime.");
		}
#endif

		public AudioClip GetAudioClip(string guid)
		{
			if (_audioClips.TryGetValue(guid, out var clip)) {
				return clip;
			}
			Logger.Warn("Cannot find audio clip {Guid} in the package.", guid);
			return null;
		}

		/// <summary>Whether any sounds were packed, for the manifest.</summary>
		public bool HasSounds => _soundMeta.Count > 0;

		public void PackSoundMetas()
		{
			if (_soundMeta.Count == 0) {
				return;
			}
			if (!_tableFolder.TryGetFolder(PackageApi.MetaFolder, out var metaFolder)) {
				metaFolder = _tableFolder.AddFolder(PackageApi.MetaFolder);
			}
			var soundMeta = metaFolder.AddFile(PackageApi.SoundFolder, PackageApi.Packer.FileExtension);
			soundMeta.SetData(PackageApi.Packer.Pack(_soundMeta));
		}

#if UNITY_EDITOR

		public void UnpackSounds(string assetPath, VpeIntegrity.Manifest integrity)
		{
			if (!_tableFolder.TryGetFolder(PackageApi.SoundFolder, out var soundFolder)) {
				return;
			}
			if (!_tableFolder.TryGetFolder(PackageApi.MetaFolder, out var metaFolder)) {
				return;
			}
			if (!metaFolder.TryGetFile(PackageApi.SoundFolder, out var soundMeta, PackageApi.Packer.FileExtension)) {
				return;
			}
			var soundMetas = PackageApi.Packer.Unpack<Dictionary<string, SoundMetaPackable>>(soundMeta.GetData());
			var dumpedSounds = new Dictionary<string, string>();
			var pendingSources = new Dictionary<string, string>();
			var entries = integrity.Entries.ToDictionary(e => e.Path, StringComparer.Ordinal);
			var folder = Path.Combine(assetPath, "Sounds");

			try {
				// dump sounds in batch and load them afterwards
				AssetDatabase.StartAssetEditing();
				soundFolder.VisitFiles(soundFile => {
					if (soundMetas.TryGetValue(soundFile.Name, out var meta)) {

						// check if we don't already have this file
						var sourceBytes = soundFile.GetData();
						if (!entries.TryGetValue(_tableFolder.Name + "/" + PackageApi.SoundFolder + "/" + soundFile.Name, out var entry) || entry.Length != sourceBytes.LongLength) throw new InvalidDataException("Sound missing from integrity manifest.");
						var matched = VpeAudioAssetIndex.Resolve(sourceBytes, meta, expectedHash: entry.Sha256);
						if (matched) {
							_audioClips.Add(meta.Guid, matched);
							return;
						}
						var identity = (VpeAudioIdentity.Canonical(sourceBytes) ?? VpeIntegrity.Hash(sourceBytes)) + VpeAudioAssetIndex.IntentKey(meta);
						if (pendingSources.TryGetValue(identity, out var pendingPath)) {
							dumpedSounds.Add(meta.Guid, pendingPath);
							return;
						}
						string path;

						if (!Directory.Exists(folder)) {
							Directory.CreateDirectory(folder);
						}
						// GetFileName guards against hostile entry names escaping the import folder.
						path = Path.Combine(folder, Path.GetFileName(soundFile.Name));
						File.WriteAllBytes(path, sourceBytes);
						var relativePath = Path.GetRelativePath(Path.Combine(Application.dataPath, ".."), path);
						VpeSoundImportPreprocessor.Register(relativePath.Replace('\\', '/'), meta);
						dumpedSounds.Add(meta.Guid, relativePath);
						pendingSources.Add(identity, relativePath);
					} else {
						Logger.Warn("Cannot find meta data for sound file {File}, skipping it.", soundFile.Name);
					}
				});

			} finally {
				// resume asset database refreshing
				AssetDatabase.StopAssetEditing();
				AssetDatabase.Refresh();
				VpeSoundImportPreprocessor.Clear();
			}

			// load dumped sounds
			foreach (var (guid, path) in dumpedSounds) {
				_audioClips.Add(guid, AssetDatabase.LoadAssetAtPath<AudioClip>(path));
			}
		}
#endif

		public async Task UnpackSoundsRuntime(CancellationToken cancellationToken = default, Action<int, int> progress = null)
		{
			if (!_tableFolder.TryGetFolder(PackageApi.SoundFolder, out var soundFolder)) {
				return;
			}
			if (!_tableFolder.TryGetFolder(PackageApi.MetaFolder, out var metaFolder)) {
				return;
			}
			if (!metaFolder.TryGetFile(PackageApi.SoundFolder, out var soundMeta, PackageApi.Packer.FileExtension)) {
				return;
			}

			var soundMetas = PackageApi.Packer.Unpack<Dictionary<string, SoundMetaPackable>>(soundMeta.GetData());
			if (soundMetas == null || soundMetas.Count == 0) {
				return;
			}

			_audioClips.Clear();
			var pendingSounds = new List<(string Guid, string Name, byte[] Data)>();
			soundFolder.VisitFiles(soundFile => {
				if (!soundMetas.TryGetValue(soundFile.Name, out var meta)) {
					Logger.Warn($"Missing meta data for sound file {soundFile.Name}.");
					return;
				}
				if (string.IsNullOrEmpty(meta.Guid)) {
					// nothing can refer to it
					Logger.Warn($"Sound file {soundFile.Name} has no GUID in its meta data.");
					return;
				}

				pendingSounds.Add((meta.Guid, soundFile.Name, soundFile.GetData()));
			});

			// Unity completes file requests on a later frame. Starting a bounded batch avoids
			// paying that frame once per clip, without opening every file at the same time.
			const int batchSize = 8;
			for (var start = 0; start < pendingSounds.Count; start += batchSize) {
				cancellationToken.ThrowIfCancellationRequested();
				var count = System.Math.Min(batchSize, pendingSounds.Count - start);
				var loads = new Task<AudioClip>[count];
				for (var i = 0; i < count; i++) {
					var sound = pendingSounds[start + i];
					loads[i] = LoadAudioClipRuntime(sound.Name, sound.Data, cancellationToken);
				}
				try {
					await Task.WhenAll(loads);
					cancellationToken.ThrowIfCancellationRequested();
				} catch {
					// WhenAll has observed every request. Dispose clips whose siblings failed or
					// were canceled before ownership could pass to the restored sound assets.
					foreach (var load in loads) {
						if (load.Status != TaskStatus.RanToCompletion || !load.Result) continue;
						if (Application.isPlaying) UnityEngine.Object.Destroy(load.Result);
						else UnityEngine.Object.DestroyImmediate(load.Result);
					}
					throw;
				}
				for (var i = 0; i < count; i++) {
					var clip = loads[i].Result;
					if (!clip) continue;
					// a clip loaded earlier under the same GUID is replaced before anything refers to it
					if (_audioClips.TryGetValue(pendingSounds[start + i].Guid, out var replaced) && replaced != clip) DestroyUnpacked(replaced);
					_audioClips[pendingSounds[start + i].Guid] = clip;
					progress?.Invoke(start + i + 1, pendingSounds.Count);
				}
			}
		}

		private static void DestroyUnpacked(UnityEngine.Object obj)
		{
			if (!obj) return;
			if (Application.isPlaying) UnityEngine.Object.Destroy(obj);
			else UnityEngine.Object.DestroyImmediate(obj);
		}

		private static AudioType GetAudioType(string fileName)
		{
			switch (Path.GetExtension(fileName).ToLowerInvariant()) {
				case ".wav":
					return AudioType.WAV;
				case ".ogg":
					return AudioType.OGGVORBIS;
				case ".mp3":
					return AudioType.MPEG;
				case ".aif":
				case ".aiff":
					return AudioType.AIFF;
				default:
					return AudioType.UNKNOWN;
			}
		}

		private static async Task<AudioClip> LoadAudioClipRuntime(string fileName, byte[] bytes, CancellationToken cancellationToken)
		{
			if (bytes == null || bytes.Length == 0) {
				return null;
			}

			var audioType = GetAudioType(fileName);
			if (audioType == AudioType.UNKNOWN) {
				Logger.Warn($"Unsupported sound format for runtime loading: {fileName}");
				return null;
			}

			Directory.CreateDirectory(Application.temporaryCachePath);
			var extension = Path.GetExtension(fileName);
			var tempPath = Path.Combine(Application.temporaryCachePath, $"vpe-audio-{Guid.NewGuid():N}{extension}");
			try {
				File.WriteAllBytes(tempPath, bytes);
				var uri = new Uri(tempPath).AbsoluteUri;
				using var request = UnityWebRequestMultimedia.GetAudioClip(uri, audioType);
				var op = request.SendWebRequest();
				while (!op.isDone) {
					cancellationToken.ThrowIfCancellationRequested();
					await Task.Yield();
				}

				if (request.result != UnityWebRequest.Result.Success) {
					Logger.Warn($"Failed to load audio file {fileName}: {request.error}");
					return null;
				}

				var clip = DownloadHandlerAudioClip.GetContent(request);
				if (clip) {
					clip.name = Path.GetFileNameWithoutExtension(fileName);
				}
				return clip;

			} finally {
				try {
					if (File.Exists(tempPath)) {
						File.Delete(tempPath);
					}
				} catch (Exception e) {
					// best effort cleanup
					Logger.Debug(e, "Cannot delete temporary sound file {Path:l}.", tempPath);
				}
			}
		}

		#endregion


	}
}
