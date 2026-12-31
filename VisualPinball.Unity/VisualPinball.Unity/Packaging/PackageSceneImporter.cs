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
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GLTFast;
using GLTFast.Loading;
using GLTFast.Logging;
using Newtonsoft.Json.Linq;
using NLog;
using UnityEngine;
using Logger = NLog.Logger;

namespace VisualPinball.Unity
{
	/// <summary>
	/// What a table and a room load the same way from their root folder in a package: the scene GLB with its
	/// node ids, the nodes' state and components (behind an allowlist for rooms), their references, the
	/// materials and their textures. The front ends add what is theirs: <see cref="RuntimePackageReader"/> the
	/// table's globals, metadata and simulation, the room reader the environment and lightmaps.
	/// </summary>
	internal sealed class PackageSceneImporter
	{
		// While restoring many small items we stay on the main thread and only yield once the
		// frame budget is used up, so the loading UI keeps animating without paying a yield's
		// frame latency every few items.
		internal const long RuntimeYieldBudgetMilliseconds = 25;

		private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

		// what a component is given that was written without data
		private static readonly byte[] EmptyPayload = PackageApi.Packer.Empty;

		private readonly string _path;
		private readonly IPackageFolder _folder;
		private readonly string _rootNodeId;
		private readonly string _sceneFile;
		private readonly string _kind;
		private readonly Func<Type, bool> _allow;
		private readonly Stopwatch _yieldStopwatch = new();
		internal IReadOnlyCollection<string> UnknownTypeNames => _unknownTypeNames;
		private readonly HashSet<string> _unknownTypeNames = new(StringComparer.Ordinal);
		private Dictionary<string, Transform> _nodes;
		private GameObject _root;
		private PackagedRefs _refs;
		private PackagedFiles _files;

		/// <param name="path">The package file, for glTF's base URI.</param>
		/// <param name="folder">The root folder (<c>table/</c> or <c>room/</c>).</param>
		/// <param name="sceneFile">The scene GLB in the root folder (<c>table.glb</c>, <c>room.glb</c>).</param>
		/// <param name="rootNodeId">The node id of the scene's root.</param>
		/// <param name="kind">What the package is, for messages ("table", "room").</param>
		/// <param name="allow">Which component types may be restored; null for all. Others refuse the package.</param>
		internal PackageSceneImporter(string path, IPackageFolder folder, string sceneFile, string rootNodeId, string kind, Func<Type, bool> allow = null)
		{
			_path = path;
			_folder = folder;
			_sceneFile = sceneFile;
			_rootNodeId = rootNodeId;
			_kind = kind;
			_allow = allow;
			_yieldStopwatch.Start();
		}

		/// <summary>How glTFast spreads its work over frames; null for all at once.</summary>
		internal IDeferAgent DeferAgent { get; set; }
		/// <summary>Which glTF components are instantiated: all for tables, meshes and lights for rooms.</summary>
		internal ComponentType InstantiationMask { get; set; } = ComponentType.All;

		/// <summary>Checks the scene's GLB bytes before glTFast reads them; throws to refuse the package.</summary>
		internal Action<byte[]> Preflight { get; set; }

		/// <summary>Builds the scene inactive and returns its root inactive, so nothing of it renders before the caller checked it.</summary>
		internal bool StageInactive { get; set; }

		/// <summary>
		/// When set, the textures the material resolver derives for this import (repacked normal maps, remapped
		/// masks) go into it, made for this import alone: its owner destroys them. Null keeps the resolver's caches.
		/// </summary>
		internal List<UnityEngine.Object> DerivedTextures { get; set; }
		/// <summary>
		/// The glTF import that owns the scene's meshes, textures and materials, after <see cref="ImportModelsAsync"/>.
		/// Whoever unloads the scene disposes it.
		/// </summary>
		internal GltfImport Gltf { get; private set; }
		internal int ResolutionDivisor { get; set; } = 1;

		/// <summary>The most the material profiles' textures may take uploaded. Unlimited unless set, for packages that aren't trusted.</summary>
		internal long MaxMaterialTextureBytes { get; set; } = long.MaxValue;
		internal bool CompressTextures { get; set; }

		internal IPackageFolder Folder => _folder;
		internal GameObject Root => _root;
		internal Dictionary<string, Transform> Nodes => _nodes;
		internal PackagedRefs Refs => _refs;
		internal PackagedFiles Files => _files;

		/// <summary>The scene's transform with this node id, or null.</summary>
		internal Transform Node(string nodeId) => nodeId != null && _nodes != null ? _nodes.GetValueOrDefault(nodeId) : null;

		internal void RestartYieldClock() => _yieldStopwatch.Restart();

		/// <summary>The lookups the components' references are restored through; after the scene is imported.</summary>
		internal void BuildRefs()
		{
			_refs = new PackagedRefs(_root.transform);
			_refs.SetNodeIdsForRead(_nodes);
			_files = new PackagedFiles(_folder, _refs);
		}

		/// <summary>Warns once about the component types the package lists that this build doesn't know.</summary>
		internal void WarnMissingComponentTypes(IReadOnlyCollection<string> componentTypes)
		{
			if (componentTypes == null || componentTypes.Count == 0) {
				return;
			}
			var missing = componentTypes
				.Where(name => !string.IsNullOrEmpty(name) && !_refs.TryGetType(name, out _))
				.ToList();
			if (missing.Count > 0) {
				Logger.Warn(
					$"This package uses component types that are not registered in this build: {string.Join(", ", missing)}. " +
					"Their data will be skipped — a plugin may be missing.");
			}
		}

		/// <summary>
		/// Imports the scene GLB and instantiates it, maps the node ids, and returns the root the descriptor names,
		/// under <paramref name="parent"/>.
		/// </summary>
		internal async Task<GameObject> ImportModelsAsync(
			Transform parent,
			IProgress<RuntimePackageLoadProgress> progress,
			CancellationToken cancellationToken)
		{
			var sceneFile = _folder.GetFile(_sceneFile);
			var sceneData = sceneFile.GetData();
			if (sceneData == null || sceneData.Length == 0) {
				throw new InvalidPackageException($"Scene data file '{_sceneFile}' is missing or empty.");
			}
			Preflight?.Invoke(sceneData);

			_nodes = null;
			// These scans only touch the raw GLB bytes (chunk walking + JSON), so they can run on a
			// worker thread while glTFast parses the same buffer on the main path.
			var sceneScanTask = Task.Run(() => {
				var nodeTree = VpeNodeIds.TryParse(sceneData);
				var noTangents = CollectMeshesWithoutGltfTangents(sceneData);
				return (nodeTree, noTangents);
			}, cancellationToken);

			var importRoot = new GameObject("__vpe_runtime_import");
			importRoot.hideFlags = HideFlags.HideAndDontSave;
			if (StageInactive) {
				importRoot.SetActive(false);
			}
			if (parent != null) {
				importRoot.transform.SetParent(parent, false);
			}

			try {
				// The player shows a loading screen during import, so trade per-frame smoothness for
				// total wall time: without time-slicing, glTFast finishes mesh/scene setup in one go.
				var gltf = new GltfImport(
					// a package's scene is self-contained: nothing is fetched from outside it
					downloadProvider: new NoDownloads(),
					deferAgent: DeferAgent ?? new UninterruptedDeferAgent(),
					materialGenerator: RuntimeGltfMaterialGenerator.Create(),
					// Filter the expected "shader missing" warnings for the glTF shadergraphs we
					// intentionally strip; the resolver replaces every glTF material anyway.
					logger: new GltfShaderMissingFilterLogger(new ConsoleLogger()));
				Gltf = gltf;
				var uri = new Uri(Path.GetFullPath(_path));
				ReportProgress(progress, RuntimePackageLoadStage.ImportingScene, 0f, "Reading table scene...");
				var loadStopwatch = Stopwatch.StartNew();
				var loaded = await gltf.Load(sceneData, uri, cancellationToken: cancellationToken);
				loadStopwatch.Stop();
				ReportProgress(progress, RuntimePackageLoadStage.ImportingScene, 1f, "Scene data imported.");
				cancellationToken.ThrowIfCancellationRequested();
				if (!loaded) {
					throw new Exception($"Failed loading {_sceneFile} from package.");
				}

				ReportProgress(progress, RuntimePackageLoadStage.InstantiatingScene, 0f, "Building scene hierarchy...");
				var instantiateStopwatch = Stopwatch.StartNew();
				// The instantiator's NodeCreated hook gives the exact glTF-node-index → GameObject
				// mapping, which (combined with the node ids in the glTF extras) binds the package's
				// stable node ids to the instantiated transforms without any structural guessing.
				var gameObjectsByNodeIndex = new Dictionary<uint, GameObject>();
				var instantiator = new GameObjectInstantiator(gltf, importRoot.transform, null, new InstantiationSettings { Mask = InstantiationMask });
				instantiator.NodeCreated += (nodeIndex, go) => gameObjectsByNodeIndex[nodeIndex] = go;
				var instantiated = await gltf.InstantiateMainSceneAsync(instantiator, cancellationToken);
				instantiateStopwatch.Stop();
				ReportProgress(progress, RuntimePackageLoadStage.InstantiatingScene, 1f, "Scene hierarchy ready.");
				cancellationToken.ThrowIfCancellationRequested();
				if (!instantiated) {
					throw new Exception($"Failed instantiating {_sceneFile} scene.");
				}

				if (importRoot.transform.childCount == 0) {
					throw new Exception("The .vpe scene did not instantiate any root object.");
				}

				var (nodeTree, meshesWithoutTangents) = await sceneScanTask;
				if (nodeTree == null) {
					throw new Exception($"{_sceneFile} carries no node tree.");
				}
				_nodes = VpeNodeIds.MapInstantiatedNodes(nodeTree, gameObjectsByNodeIndex);

				var rootSelectStopwatch = Stopwatch.StartNew();
				if (string.IsNullOrEmpty(_rootNodeId)
					|| !_nodes.TryGetValue(_rootNodeId, out var tableRoot)
					|| !tableRoot) {
					throw new Exception("Could not resolve the manifest's root node id in the imported scene.");
				}
				rootSelectStopwatch.Stop();

				var table = tableRoot.gameObject;
				_root = table;
				if (StageInactive) {
					table.SetActive(false);
				}
				table.transform.SetParent(parent, false);
				var fixupStopwatch = Stopwatch.StartNew();
				ClearGeneratedTangents(table, meshesWithoutTangents);
				VpeLightRestore.NormalizeImportedLightIntensities(table);
				fixupStopwatch.Stop();
				Logger.Debug(
					$"RuntimePackageReader: glb stages: load={loadStopwatch.ElapsedMilliseconds}ms, " +
					$"instantiate={instantiateStopwatch.ElapsedMilliseconds}ms, rootSelect={rootSelectStopwatch.ElapsedMilliseconds}ms, " +
					$"fixups={fixupStopwatch.ElapsedMilliseconds}ms, nodeIds={_nodes.Count}.");

				if (Application.isPlaying) {
					UnityEngine.Object.Destroy(importRoot);
				} else {
					UnityEngine.Object.DestroyImmediate(importRoot);
				}
				return table;

			} catch {
				if (Application.isPlaying) {
					UnityEngine.Object.Destroy(importRoot);
				} else {
					UnityEngine.Object.DestroyImmediate(importRoot);
				}
				throw;
			}
		}

		private static HashSet<string> CollectMeshesWithoutGltfTangents(byte[] glbData)
		{
			var result = new HashSet<string>(StringComparer.Ordinal);
			try {
				if (glbData == null || glbData.Length < 20) {
					return result;
				}

				if (BinaryPrimitives.ReadUInt32LittleEndian(glbData.AsSpan(0, 4)) != 0x46546C67 /* glTF */) {
					return result;
				}

				var offset = 12;
				while (offset + 8 <= glbData.Length) {
					var length = BinaryPrimitives.ReadInt32LittleEndian(glbData.AsSpan(offset, 4));
					var type = BinaryPrimitives.ReadUInt32LittleEndian(glbData.AsSpan(offset + 4, 4));
					offset += 8;
					if (length < 0 || offset + length > glbData.Length) {
						return result;
					}

					if (type == 0x4E4F534A /* JSON */) {
						var json = Encoding.UTF8.GetString(glbData, offset, length).TrimEnd('\0', ' ');
						var root = JObject.Parse(json);
						foreach (var mesh in root["meshes"] as JArray ?? new JArray()) {
							var name = mesh.Value<string>("name");
							if (string.IsNullOrWhiteSpace(name)) {
								continue;
							}

							var primitives = mesh["primitives"] as JArray;
							if (primitives == null || primitives.Count == 0) {
								continue;
							}

							var hasTangents = false;
							foreach (var primitive in primitives) {
								if (primitive["attributes"]?["TANGENT"] != null) {
									hasTangents = true;
									break;
								}
							}

							if (!hasTangents) {
								result.Add(name);
							}
						}

						break;
					}

					offset += length;
				}
			} catch (Exception ex) {
				Logger.Warn(ex, "RuntimePackageReader: failed to inspect GLB mesh tangent metadata.");
			}

			return result;
		}

		private static void ClearGeneratedTangents(GameObject table, HashSet<string> meshesWithoutTangents)
		{
			if (!table || meshesWithoutTangents == null || meshesWithoutTangents.Count == 0) {
				return;
			}

			var cleared = 0;
			var visited = new HashSet<int>();
			foreach (var meshFilter in table.GetComponentsInChildren<MeshFilter>(true)) {
				var mesh = meshFilter.sharedMesh;
				if (!mesh || string.IsNullOrWhiteSpace(mesh.name) || !meshesWithoutTangents.Contains(mesh.name)) {
					continue;
				}
				if (!visited.Add(UnityObjectId.Get(mesh))) {
					continue;
				}
				if (mesh.tangents == null || mesh.tangents.Length == 0) {
					continue;
				}

				mesh.tangents = Array.Empty<Vector4>();
				cleared++;
			}

			if (cleared > 0) {
				Logger.Debug($"RuntimePackageReader: cleared generated tangents on {cleared} imported meshes that had no GLB TANGENT attribute.");
			}
		}

		private void ApplyItemData(GameObject gameObject, byte[] item)
		{
			var itemData = ItemPackable.Unpack(item);
			itemData.ApplyRuntime(gameObject);
			// The table node can itself carry an ItemPackable that reactivates it, which would run
			// Awake and OnEnable of components added later, before their data is restored.
			if (gameObject == _root) {
				_root.SetActive(false);
			}
		}

		private static Component AddPackageComponent(GameObject gameObject, Type type)
		{
			// In the Editor, AddComponent calls Reset even while the table is inactive.
			// Suppress insert generation only for this synchronous call, before Unpack marks
			// its GLB mesh as packaged; other inserts can keep updating during the import.
			using var scope = InsertComponent.DeferGenerationForPackageImport();
			return gameObject.AddComponent(type);
		}

		/// <summary>
		/// First pass: applies the state of every node and creates its components with their data, in the order of the
		/// package. Returns the components that carry references, for the second pass.
		/// </summary>
		internal async Task<List<(Component Component, PackagedItems.Entry Entry)>> RestoreItemsAsync(
			List<PackagedItems.Node> nodes,
			IProgress<RuntimePackageLoadProgress> progress,
			CancellationToken cancellationToken)
		{
			const RuntimePackageLoadStage stage = RuntimePackageLoadStage.RestoringPackables;
			const string statusPrefix = "Restoring table objects";
			var references = new List<(Component, PackagedItems.Entry)>();
			var totalOperations = 0;
			foreach (var node in nodes) {
				totalOperations += (node.Item != null ? 1 : 0) + node.Components.Count;
			}
			if (totalOperations == 0) {
				ReportProgress(progress, stage, 1f, $"{statusPrefix} complete.");
				return references;
			}

			ReportProgress(progress, stage, 0f, statusPrefix + "...");
			var processedOperations = 0;
			// how many components of a type the current node has been given so far
			var created = new Dictionary<Type, int>();

			foreach (var node in nodes) {
				cancellationToken.ThrowIfCancellationRequested();

				var item = _refs.GetNode(node.Id);
				if (item == null) {
					throw new Exception($"Cannot find node '{node.Id}' in the imported scene. The package does not match its scene GLB.");
				}

				if (node.Item != null) {
					ApplyItemData(item.gameObject, node.Item);
					processedOperations++;
					await ReportProgressAndYieldAsync(progress, stage, statusPrefix, processedOperations, totalOperations, cancellationToken);
				}

				created.Clear();
				foreach (var entry in node.Components) {
					processedOperations++;
					if (!_refs.TryGetType(entry.Type, out var type)) {
						// Forward compatibility: data of unknown component types (newer VPE,
						// missing plugin) is skipped instead of failing the whole import.
						if (_unknownTypeNames.Add(entry.Type)) {
							Logger.Warn("Skipping unknown component type {Type} while reading the package. A plugin may be missing.", entry.Type);
						}
						continue;
					}

					if (_allow != null && !_allow(type)) {
						// what isn't on the list could run behaviour the package's kind must not have
						throw new InvalidPackageException($"A {_kind} package may not carry {entry.Type} components ('{item.name}').");
					}
					created.TryGetValue(type, out var index);
					created[type] = index + 1;
					var comp = PackagedItems.FindComponent(item.gameObject, type, index);
					if (!comp) {
						comp = AddPackageComponent(item.gameObject, type);
					}
					if (!comp) {
						throw new Exception($"Cannot create component {entry.Type} on '{item.name}'.");
					}
					entry.RestoreColliderState(comp);
					var data = entry.Data ?? EmptyPayload;
					if (comp is IPackable packable) {
						packable.Unpack(data);
					} else {
						PackageApi.Packer.Unpack(data, comp);
					}
					if (entry.Refs != null) {
						references.Add((comp, entry));
					}
					await ReportProgressAndYieldAsync(progress, stage, statusPrefix, processedOperations, totalOperations, cancellationToken);
				}
			}

			ReportProgress(progress, stage, 1f, $"{statusPrefix} complete.");
			return references;
		}

		/// <summary>
		/// Second pass: now that every component exists, hands each one the references it was written with.
		/// </summary>
		internal async Task RestoreReferencesAsync(
			List<(Component Component, PackagedItems.Entry Entry)> references,
			IProgress<RuntimePackageLoadProgress> progress,
			CancellationToken cancellationToken)
		{
			const RuntimePackageLoadStage stage = RuntimePackageLoadStage.RestoringReferences;
			const string statusPrefix = "Restoring gameplay references";
			if (references.Count == 0) {
				ReportProgress(progress, stage, 1f, $"{statusPrefix} complete.");
				return;
			}

			ReportProgress(progress, stage, 0f, statusPrefix + "...");
			for (var i = 0; i < references.Count; i++) {
				cancellationToken.ThrowIfCancellationRequested();
				var (comp, entry) = references[i];
				if (comp is not IPackable packable) {
					Logger.Warn($"Cannot unpack references for type {entry.Type} on {comp.name} because the component does not implement {nameof(IPackable)}.");
				} else {
					try {
						packable.UnpackReferences(entry.Refs, _root.transform, _refs, _files);
					} catch (Exception ex) {
						Logger.Warn(ex, $"Failed unpacking references for type {entry.Type} on {comp.name}.");
					}
				}
				await ReportProgressAndYieldAsync(progress, stage, statusPrefix, i + 1, references.Count, cancellationToken);
			}

			ReportProgress(progress, stage, 1f, $"{statusPrefix} complete.");
		}

		internal async Task<MaterialPrefetchResult> PrepareMaterialTexturesAsync(IPackageStorage storage, Task<MaterialPrefetchResult> prefetchTask, CancellationToken cancellationToken, Action<int, int> progress)
		{
			MaterialPrefetchResult prefetch = null;
			try { prefetch = await prefetchTask; }
			catch (Exception ex) when (!(ex is OperationCanceledException)) {
				Logger.Warn(ex, "RuntimePackageReader: material data prefetch failed; reading synchronously.");
			}
			cancellationToken.ThrowIfCancellationRequested();
			var tableFolder = _folder;
			var payload = prefetch?.Payload;
			if (payload == null && !VpeMaterialReader.TryLoad(tableFolder, false, out payload, out _, false)) return null;
			var textures = await VpeSharedTextureCache.LoadAsync(tableFolder, payload, VpeIntegrity.ReadManifest(storage), ResolutionDivisor, CompressTextures, cancellationToken, progress, MaxMaterialTextureBytes);
			return new MaterialPrefetchResult { Payload = payload, Textures = textures };
		}

		internal async Task ApplyMaterialProfilesAsync(MaterialPrefetchResult prepared)
		{
			if (prepared == null) return;
			var applied = false;
			try { applied = await VpeMaterialReader.TryApplyAsync(prepared.Payload, null, null, _root.transform, id => _nodes.GetValueOrDefault(id), "materials", prepared.Textures, DerivedTextures); }
			finally { if (!applied) DestroyPreparedTextures(prepared); }
		}

		internal static void DestroyPreparedTextures(MaterialPrefetchResult prepared)
		{
			if (prepared?.Textures == null) return;
			foreach (var texture in prepared.Textures.Values) {
				if (!texture) continue;
				if (Application.isPlaying) UnityEngine.Object.Destroy(texture);
				else UnityEngine.Object.DestroyImmediate(texture);
			}
			prepared.Textures.Clear();
		}

		// Runs on a worker thread, reading from the storage the load opened.
		internal static MaterialPrefetchResult PrefetchMaterialData(IPackageFolder tableFolder)
		{
			return VpeMaterialReader.TryLoad(tableFolder, false, out var payload, out _, false)
				? new MaterialPrefetchResult { Payload = payload } : null;
		}

		internal sealed class MaterialPrefetchResult
		{
			public VpeMaterialsPayload Payload;
			public Dictionary<string, Texture2D> Textures;
		}

		internal async Task ReportProgressAndYieldAsync(
			IProgress<RuntimePackageLoadProgress> progress,
			RuntimePackageLoadStage stage,
			string statusPrefix,
			int processed,
			int total,
			CancellationToken cancellationToken)
		{
			ReportProgress(progress, stage, GetProgress01(processed, total), FormatStageMessage(statusPrefix, processed, total));

			if (_yieldStopwatch.ElapsedMilliseconds < RuntimeYieldBudgetMilliseconds) {
				return;
			}

			cancellationToken.ThrowIfCancellationRequested();
			await Task.Yield();
			_yieldStopwatch.Restart();
		}

		internal static void ReportProgress(IProgress<RuntimePackageLoadProgress> progress, RuntimePackageLoadStage stage, float stageProgress01, string message)
		{
			if (progress == null) {
				return;
			}

			var (stageStart, stageEnd) = GetStageRange(stage);
			var value01 = Mathf.Lerp(stageStart, stageEnd, Mathf.Clamp01(stageProgress01));
			progress.Report(new RuntimePackageLoadProgress(stage, value01, message));
		}

		internal static float GetProgress01(int processed, int total)
		{
			if (total <= 0) {
				return 1f;
			}

			return Mathf.Clamp01(processed / (float)total);
		}

		internal static string FormatStageMessage(string statusPrefix, int processed, int total)
		{
			if (total <= 0) {
				return $"{statusPrefix} complete.";
			}

			return $"{statusPrefix} ({processed}/{total})";
		}

		// Tuned to the post-cook load profile: the scene import and the material/texture stage
		// dominate, and on a first load the texture cook reports fine-grained progress within the
		// RestoringMaterials range.
		private static (float Start, float End) GetStageRange(RuntimePackageLoadStage stage)
		{
			return stage switch {
				RuntimePackageLoadStage.OpeningPackage => (0f, 0.04f),
				RuntimePackageLoadStage.ImportingScene => (0.04f, 0.22f),
				RuntimePackageLoadStage.InstantiatingScene => (0.22f, 0.30f),
				RuntimePackageLoadStage.LoadingSounds => (0.30f, 0.33f),
				RuntimePackageLoadStage.LoadingAssets => (0.33f, 0.36f),
				RuntimePackageLoadStage.LoadingColliderMeshes => (0.36f, 0.40f),
				RuntimePackageLoadStage.RestoringPackables => (0.40f, 0.58f),
				RuntimePackageLoadStage.RestoringReferences => (0.58f, 0.63f),
				RuntimePackageLoadStage.RestoringGlobals => (0.63f, 0.66f),
				RuntimePackageLoadStage.RestoringTableMetadata => (0.66f, 0.67f),
				RuntimePackageLoadStage.RestoringMaterials => (0.67f, 0.97f),
				RuntimePackageLoadStage.Finalizing => (0.97f, 1f),
				_ => (0f, 1f),
			};
		}

		// Refuses every request: a GLB that names external buffers or images doesn't load.
		internal sealed class NoDownloads : IDownloadProvider
		{
			public Task<IDownload> Request(Uri url) => Task.FromResult<IDownload>(new Refused(url));
			public Task<ITextureDownload> RequestTexture(Uri url, bool nonReadable) => Task.FromResult<ITextureDownload>(new Refused(url));

			private sealed class Refused : ITextureDownload
			{
				public Refused(Uri url) => Error = $"A package's scene may not load '{url}' from outside the package.";
				public bool Success => false;
				public string Error { get; }
				public byte[] Data => null;
				public string Text => null;
				public bool? IsBinary => null;
				public Texture2D Texture => null;
				public void Dispose() { }
			}
		}
	}
}
