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
using System.Globalization;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GLTFast;
using GLTFast.Export;
using GLTFast.Logging;
using NLog;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;
using Logger = NLog.Logger;
using Object = UnityEngine.Object;

namespace VisualPinball.Unity.Editor
{
	public class PackageWriter : IPackagedContentResolver
	{
		private readonly GameObject _table;
		private readonly PackagedRefs _refs;
		private IPackageFolder _tableFolder;
		private PackagedFiles _files;
		private IPackageFolder _globalFolder;
		private IPackageFolder _metaFolder;
		private VpeMaterialsPayload _capturedMaterialPayload;
		private IReadOnlyList<VpeTextureBlobSource> _capturedBlobSources;
		private IReadOnlyDictionary<Material, string> _capturedMaterialIds;
		private IReadOnlyDictionary<Texture2D, string> _capturedTextureIds;
		private bool _wroteInsertAuthoring;
		private IReadOnlyDictionary<string, byte[]> _capturedMaterialTextureBlobs;
		private readonly bool _runtimeCompressSideChannelTextures;
		private readonly bool _runtimeCompressNormalMaps;
		private readonly string _screenshotFolder;
		private readonly VpeOcclusionBakeSettings _occlusionBake;
		private IReadOnlyDictionary<string, GlbImageSwap.ImageReplacement> _originalGltfImageReplacements;
		private Dictionary<Transform, string> _nodeIdByTransform;
		private readonly SortedSet<string> _usedTypeNames = new(StringComparer.Ordinal);
		// a room (.vpr) instead of a table: its scene below room/, room components only, its descriptor and environment
		private readonly bool _isRoom;
		private readonly RoomExportOptions _roomOptions;
		private readonly List<PackagedContentWriter.PreparedContent> _contentBundles = new();

		private const bool ExportActivesOnly = true;

		private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

		/// <summary>The folder the package screenshots are read from, or null for a package without screenshots.</summary>
		internal string ScreenshotFolder => _screenshotFolder;

		/// <summary>The table being exported.</summary>
		internal GameObject Table => _table;

		public PackageWriter(
			GameObject table,
			bool runtimeCompressSideChannelTextures = true,
			bool runtimeCompressNormalMaps = true,
			string screenshotFolder = null,
			VpeOcclusionBakeSettings occlusionBake = null)
		{
			_table = table;
			_runtimeCompressSideChannelTextures = runtimeCompressSideChannelTextures;
			_runtimeCompressNormalMaps = runtimeCompressNormalMaps;
			_screenshotFolder = screenshotFolder;
			_occlusionBake = occlusionBake;
			_refs = new PackagedRefs(table.transform);
		}

		/// <summary>A writer of a VR room (.vpr) from its root, the object with the <see cref="RoomComponent"/>.</summary>
		public static PackageWriter ForRoom(GameObject room, RoomExportOptions options = null) => new(room, options ?? new RoomExportOptions());

		private PackageWriter(GameObject room, RoomExportOptions options) : this(room)
		{
			_isRoom = true;
			_roomOptions = options;
		}

		/// <summary>
		/// Synchronous export (blocks the calling thread). Prefer <see cref="WritePackageAsync"/> from
		/// the editor so the UI stays responsive.
		/// </summary>
		public void WritePackageSync(string path)
		{
			AsyncHelper.RunSync(() => WritePackage(path, null, CancellationToken.None));
		}

		/// <summary>
		/// Exports the package without freezing Unity: the editor keeps repainting at the yield points
		/// between stages, the heavy texture byte-load runs on worker threads, and the whole run is
		/// cancelable. <paramref name="progress"/> receives a stage-weighted fraction plus a label.
		/// </summary>
		public Task WritePackageAsync(string path, IProgress<ExportProgress> progress = null, CancellationToken cancellationToken = default)
		{
			return WritePackage(path, progress, cancellationToken);
		}

		/// <summary>
		/// Adds an inert directory to the next package written by this writer. The directory is
		/// scanned immediately so its reference can be serialized by table components.
		/// </summary>
		public PackagedContentRef AddDirectory(string kind, string sourceRoot, ContentPackOptions options = null)
		{
			var prepared = PackagedContentWriter.PrepareDirectory(kind, sourceRoot, options);
			_contentBundles.Add(prepared);
			return prepared.Reference;
		}

		public Task<string> ResolveAsync(PackagedContentRef contentRef, IProgress<float> progress, CancellationToken ct)
		{
			throw new NotSupportedException("PackageWriter only creates content bundles. Resolve with PackageReader.ContentResolver or RuntimePackageReader.ContentResolver.");
		}

		private TableMetadata _metadataSnapshot;
		private TableProvenance _provenanceSnapshot;

		private async Task WritePackage(string path, IProgress<ExportProgress> progress, CancellationToken ct)
		{
			if (_isRoom) {
				PrepareRoom();
			} else {
				PrepareTable();
			}
			string builtRoom = null;
			try {
				var tableRoom = _isRoom ? null : _table.GetComponent<TableRoomComponent>();
				if (tableRoom && tableRoom.RoomScene) {
					// fresh with every export, so the table never carries an outdated room
					builtRoom = Path.GetFullPath(FileUtil.GetUniqueTempPathInProject() + ".vpr");
					await RoomSceneExport.WriteAsync(AssetDatabase.GetAssetPath(tableRoom.RoomScene), builtRoom, progress.Within(0f, 0.2f, "VR room: "), ct);
					_roomPath = builtRoom;
					progress = progress.Within(0.2f, 1f);
				} else {
					_roomPath = RoomFilePath(tableRoom);
				}
				await WritePackageFiles(path, progress, ct, new Stopwatch());
			} finally {
				if (builtRoom != null) {
					TryDeletePartial(builtRoom);
				}
			}
		}

		// the exported room the table names, or null; one that is missing is told before the long export
		private static string RoomFilePath(TableRoomComponent room)
		{
			if (!room || string.IsNullOrWhiteSpace(room.RoomFile)) {
				return null;
			}
			var path = Path.IsPathRooted(room.RoomFile)
				? room.RoomFile
				: Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Application.dataPath)!, room.RoomFile));
			return File.Exists(path) ? path : throw new FileNotFoundException($"The table's VR room, '{path}', doesn't exist.", path);
		}

		private void PrepareTable()
		{
			var tableComponent = _table.GetComponent<TableComponent>();
			if (!tableComponent) throw new InvalidOperationException("Table component is required.");
			if (!tableComponent.HasProvenance) {
				UnityEditor.Undo.RecordObject(tableComponent, "Initialize table identity");
				tableComponent.RestoreProvenance(TableProvenance.New("legacyScene"));
				UnityEditor.EditorUtility.SetDirty(tableComponent);
				UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(tableComponent.gameObject.scene);
				UnityEditor.PrefabUtility.RecordPrefabInstancePropertyModifications(tableComponent);
			}
			_metadataSnapshot = TableProvenance.CopyMetadata(tableComponent.Metadata ?? new TableMetadata());
			// the package's, not the table's: only the snapshot that is written gets it
			_metadataSnapshot.ExportDate = DateTime.UtcNow.ToString(TableMetadata.ExportDateFormat, CultureInfo.InvariantCulture);
			_metadataSnapshot.Physical = MeasurePhysical(tableComponent);
			_provenanceSnapshot = tableComponent.Provenance.Snapshot(_metadataSnapshot);
			if (_provenanceSnapshot.Kind == "diagnostic") throw new InvalidOperationException("Materials-only imports cannot be exported as complete tables.");
			TableProvenanceEditor.CheckRelease(_provenanceSnapshot, _metadataSnapshot.Version);
		}

		private async Task WritePackageFiles(string path, IProgress<ExportProgress> progress, CancellationToken ct, Stopwatch sw)
		{
			sw.Start();
			var destination = Path.GetFullPath(path);
			path = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";

			Logger.Info($"Writing {(_isRoom ? "room" : "table")} to {path}...");
			// an edit-mode slingshot preview poses the arm and the cord; export the rest pose
			RubberSlingshotInspector.StopAllPreviews();
			IPackageStorage storage = null;
			List<GameObject> reactivatedObjects = null;
			List<GameObject> excludedObjects = null;
			BallTemplates ballTemplates = null;
			try {
				Report(progress, 0f, "Starting export…");
				storage = PackageApi.StorageManager.CreateStorage(path);

				_tableFolder = storage.AddFolder(_isRoom ? VpePackageKinds.RoomFolder : PackageApi.TableFolder);
				var contentWriter = new PackagedContentWriter(_tableFolder);
				_globalFolder = _tableFolder.AddFolder(PackageApi.GlobalFolder);
				_metaFolder = _tableFolder.AddFolder(PackageApi.MetaFolder);
				_files = new PackagedFiles(_tableFolder, _refs);

				// Cabinet and backbox are authored inactive; activate them (located via their
				// marker components) so they flow into the active-only export. Restored in finally.
				reactivatedObjects = ActivateMarkedObjects();
				excludedObjects = DeactivateExcludedObjects();

				// The balls the troughs create come from prefabs outside the table. Copied under it
				// before the node ids are assigned, they are exported like any other node.
				ballTemplates = BallTemplates.Add(_table);

				// Every exported node gets a stable id; items, refs, mappings, renderer states and
				// light profiles all reference nodes by these ids. The ids are written into the glTF
				// node extras after the scene export (see SaveGltfToBytes).
				_nodeIdByTransform = VpeNodeIds.AssignIds(_table.transform);
				_refs.SetNodeIdsForWrite(_nodeIdByTransform);

				// Content sources must receive their stable refs before component data is serialized.
				foreach (var source in _table.GetComponentsInChildren<MonoBehaviour>(true).OfType<IPackagedContentSource>()) {
					ct.ThrowIfCancellationRequested();
					source.PreparePackagedContent(this);
				}
				foreach (var bundle in _contentBundles.OrderBy(item => item.Reference.Id, StringComparer.Ordinal)) {
					ct.ThrowIfCancellationRequested();
					contentWriter.Write(bundle);
				}

				// prepare scene data
				ct.ThrowIfCancellationRequested();
				Report(progress, 0.03f, "Preparing scene…");
				await Yield();
				var sw1 = Stopwatch.StartNew();
				var saveScene = PrepareScene();
				Logger.Info($"Scene prepared in {sw1.ElapsedMilliseconds}ms.");

				// prepare non-scene meshes
				sw1 = Stopwatch.StartNew();
				var saveColliderMeshes = PrepareColliderMeshes();
				Logger.Info($"Collider meshes prepared in {sw1.ElapsedMilliseconds}ms.");

				// write component data
				ct.ThrowIfCancellationRequested();
				Report(progress, 0.06f, "Writing components…");
				await Yield();
				sw1 = Stopwatch.StartNew();
				var packed = PackItems();
				if (_isRoom) {
					CheckRoomComponents(packed);
				}
				Logger.Info($"Component data packed in {sw1.ElapsedMilliseconds}ms.");

				// Pack the references in a pass of their own, as they are restored: after the data of every
				// component. Then both go into the one file that holds them.
				sw1 = Stopwatch.StartNew();
				PackItemReferences(packed);
				WritePackageFile(_tableFolder, PackageApi.ItemsFile + PackageApi.Packer.FileExtension, PackagedItems.Write(packed.Nodes));
				Logger.Info($"References packed and items written in {sw1.ElapsedMilliseconds}ms.");

				// write globals (this captures the material metadata + the deferred texture sources)
				ct.ThrowIfCancellationRequested();
				Report(progress, 0.14f, "Translating materials…");
				await Yield();
				sw1 = Stopwatch.StartNew();
				if (!_isRoom) {
					WriteTableMetadata();
					WriteGlobals();
				}
				WriteMaterialProfiles();
				WriteInsertAuthoring();
				WriteLightProfiles();
				Logger.Info($"Globals written in {sw1.ElapsedMilliseconds}ms.");

				// Load the texture bytes (disk read + PNG16→8) on worker threads — the heaviest part of
				// the export, kept off the main thread so the editor stays responsive.
				ct.ThrowIfCancellationRequested();
				sw1 = Stopwatch.StartNew();
				await MaterializeTextureBlobsAsync(progress, 0.25f, 0.68f, ct);
				Logger.Info($"Textures loaded in {sw1.ElapsedMilliseconds}ms.");

				// Bakes after the materials are captured: the occlusion goes into the receivers' profiles.
				if (_occlusionBake != null) {
					ct.ThrowIfCancellationRequested();
					Report(progress, 0.68f, "Baking ambient occlusion…");
					await Yield();
					sw1 = Stopwatch.StartNew();
					await BakeOcclusionAsync(progress, 0.68f, 0.71f, ct);
					Logger.Info($"Ambient occlusion baked in {sw1.ElapsedMilliseconds}ms.");
				}

				// write assets & co
				ct.ThrowIfCancellationRequested();
				Report(progress, 0.71f, "Writing assets…");
				sw1 = Stopwatch.StartNew();
				_files.PackAssets();
				_files.PackSoundMetas();
				Logger.Info($"Assets and files written in {sw1.ElapsedMilliseconds}ms.");

				// glTFast still reads Unity mesh data at the start of SaveToStreamAndDispose. Start both saves while
				// we're still on the main thread, but write into memory first because the package zip stream only
				// supports one active file entry at a time.
				Report(progress, 0.74f, "Building meshes…");
				await Yield();
				sw1 = Stopwatch.StartNew();
				var saveSceneTask = saveScene();
				var saveColliderMeshesTask = saveColliderMeshes?.Invoke();

				var sceneData = await saveSceneTask;
				ct.ThrowIfCancellationRequested();
				Report(progress, 0.85f, "Writing package…");
				// The GLB payload is mostly already-compressed image data and packed buffers; deflate
				// barely shrinks it but costs real time on both export and load.
				WritePackageFile(_tableFolder, _isRoom ? RuntimeRoomReader.SceneFile : PackageApi.SceneFile, sceneData, PackageCompression.Stored);
				Logger.Info($"Scene written in {sw1.ElapsedMilliseconds}ms ({sceneData.Length} bytes).");
				WriteMaterialPayload();

				if (saveColliderMeshesTask != null) {
					sw1 = Stopwatch.StartNew();
					var colliderMeshesData = await saveColliderMeshesTask;
					WritePackageFile(_tableFolder, PackageApi.ColliderMeshesFile, colliderMeshesData, PackageCompression.Stored);
					Logger.Info($"Collider meshes written in {sw1.ElapsedMilliseconds}ms ({colliderMeshesData.Length} bytes).");
				}

				// screenshots (encoded to jpg, stored under a top-level screenshots/ folder)
				ct.ThrowIfCancellationRequested();
				Report(progress, 0.95f, "Writing screenshots…");
				await Yield();
				sw1 = Stopwatch.StartNew();
				if (_isRoom) {
					WriteRoomPayloads();
				} else {
					WriteScreenshots(storage);
				}
				Logger.Info($"Screenshots written in {sw1.ElapsedMilliseconds}ms.");

				// the room the table carries, as it was exported
				EmbedRoom(storage, ct);

				// the manifest is written last so it can list everything the package contains
				WriteManifest(storage);

				storage.Close();
				storage = null;
				using (var output = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None)) output.Flush(true);
				VpeIntegrity.Publish(path, destination);
				if (!_isRoom) {
					TableProvenanceEditor.RecordRelease(_provenanceSnapshot, _metadataSnapshot.Version);
				}
				Report(progress, 1f, "Done.");

				sw.Stop();
				Debug.Log($"Done! File saved to {destination} in {sw.ElapsedMilliseconds}ms.");

			} catch (OperationCanceledException) {
				storage?.Close();
				storage = null;
				TryDeletePartial(path);
				Logger.Info("Export canceled.");
				throw;
			} catch (Exception) {
				storage?.Close();
				storage = null;
				TryDeletePartial(path);
				throw;
			} finally {
				try {
					storage?.Close();
				} finally {
					// the author's table back as it was, even when the package can't be closed
					ballTemplates?.Remove();
					RestoreExcludedObjects(excludedObjects);
					RestoreMarkedObjects(reactivatedObjects);
				}
			}
		}

		private static void Report(IProgress<ExportProgress> progress, float fraction, string message)
		{
			progress?.Report(new ExportProgress(fraction, message));
		}

		// Yields control back to Unity so the editor repaints and pending progress callbacks run.
		private static async Task Yield()
		{
			await Task.Yield();
		}

		private static void TryDeletePartial(string path)
		{
			try {
				if (File.Exists(path)) {
					File.Delete(path);
				}
			} catch (Exception ex) {
				Logger.Warn(ex, $"Failed deleting partial export '{path}'.");
			}
		}

		// Loads the deferred texture byte sources captured by WriteMaterialProfiles into final blobs,
		// in parallel on worker threads, reporting per-texture progress within [startFraction, endFraction].
		private async Task MaterializeTextureBlobsAsync(IProgress<ExportProgress> progress, float startFraction, float endFraction, CancellationToken ct)
		{
			if (_capturedBlobSources == null || _capturedBlobSources.Count == 0) {
				_capturedMaterialTextureBlobs = new Dictionary<string, byte[]>(StringComparer.Ordinal);
				return;
			}

			// Initialize libvips on the main thread BEFORE fanning out, so the worker threads don't race
			// its lazy native init (which hard-crashes Unity — see EnsureVipsInitialized).
			VpeTextureBlobLoader.EnsureVipsInitialized();

			var total = _capturedBlobSources.Count;
			Report(progress, startFraction, $"Loading textures (0/{total})…");
			var sources = _capturedBlobSources;
			_capturedMaterialTextureBlobs = await Task.Run(() => VpeTextureBlobLoader.LoadAll(
				sources,
				done => Report(progress, Mathf.Lerp(startFraction, endFraction, (float)done / total), $"Loading textures ({done}/{total})…"),
				ct), ct);
		}

		private void WriteManifest(IPackageStorage storage)
		{
			foreach (var assetTypeName in _files.UsedAssetTypeNames) {
				_usedTypeNames.Add(assetTypeName);
			}
			var manifest = new VpePackageManifest {
				FormatVersion = PackageApi.FormatVersion,
				WrittenBy = GetWriterId(),
				Kind = _isRoom ? VpePackageKinds.Room : VpePackageKinds.Table,
				RootNodeId = _nodeIdByTransform[_table.transform],
				Schemas = new Dictionary<string, int> {
					[VpePackageSchemas.Items] = VpePackageSchemas.ItemsVersion,
					[VpePackageSchemas.ItemsReader] = VpePackageSchemas.ItemsReaderVersion,
				},
				ComponentTypes = _usedTypeNames.ToList(),
			};
			if (_capturedMaterialPayload != null) {
				manifest.Schemas[VpePackageSchemas.Materials] = VpeMaterialSchema.Version;
			}
			if (_wroteInsertAuthoring) {
				manifest.Schemas[VpePackageSchemas.Inserts] = InsertAuthoringPayload.Version;
			}
			if (_wroteLightProfiles) {
				manifest.Schemas[VpePackageSchemas.Lights] = VpeLightsPayload.CurrentVersion;
			}
			if (_files.HasSounds) {
				manifest.Schemas[VpePackageSchemas.Sounds] = 1;
				manifest.Schemas[VpePackageSchemas.Rolling] = RollingSoundGraph.Version;
			}
			if (_isRoom) {
				// the room's own versions are in its descriptor too, which travels with it into tables
			} else if (_embeddedRoom) {
				manifest.Room = VpePackageKinds.EmbeddedRoomDescriptor;
			} else {
				manifest.RoomRef = _table.GetComponent<TableRoomComponent>()?.RoomRef;
			}
			VpePackageManifestIo.Write(storage, manifest);
		}

		// the exported room the table carries, or null
		private string _roomPath;
		private bool _embeddedRoom;

		private void PrepareRoom()
		{
			var room = _table.GetComponent<RoomComponent>();
			if (!room) throw new InvalidOperationException("A room is exported from the object with its Room component.");
			if (!RoomComponent.IsValidId(room.RoomId)) {
				Undo.RecordObject(room, "Give the room an id");
				room.EnsureId();
				EditorUtility.SetDirty(room);
				UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(room.gameObject.scene);
			}
		}

		// The room reader refuses everything but room components; refused here already, before anything is written.
		private static void CheckRoomComponents(PackedItems packed)
		{
			var refused = packed.Components
				.Where(component => !RuntimeRoomReader.IsAllowed(component.Packable.GetType()))
				.Select(component => $"{component.Packable.GetType().Name} on '{component.Node.name}'")
				.ToList();
			if (refused.Count > 0) {
				throw new InvalidOperationException("A room may only carry room components, and has: " + string.Join(", ", refused) + ".");
			}
		}

		// room/manifest.json, meta/environment.json and the generated lighting the options carry
		private void WriteRoomPayloads()
		{
			var room = _table.GetComponent<RoomComponent>();
			var descriptor = new VpeRoomDescriptor {
				RoomId = room.RoomId,
				Title = room.Title,
				RootNodeId = _nodeIdByTransform[_table.transform],
				Schemas = new Dictionary<string, int>(StringComparer.Ordinal) {
					[VpePackageSchemas.Items] = VpePackageSchemas.ItemsVersion,
					[VpePackageSchemas.ItemsReader] = VpePackageSchemas.ItemsReaderVersion,
					[VpeRoomSchemas.Environment] = VpeRoomEnvironmentPayload.CurrentVersion,
				},
				Thumbnail = null,
			};
			if (_capturedMaterialPayload != null) {
				descriptor.Schemas[VpePackageSchemas.Materials] = VpeMaterialSchema.Version;
			}
			if (_wroteLightProfiles) {
				descriptor.Schemas[VpePackageSchemas.Lights] = VpeLightsPayload.CurrentVersion;
			}
			foreach (var spot in _table.GetComponentsInChildren<RoomTableSpotComponent>(true)) {
				if (!spot.gameObject.activeInHierarchy) {
					throw new InvalidOperationException($"The table spot '{spot.SpotId}' is inactive, so it isn't exported.");
				}
				descriptor.Spots.Add(new VpeRoomDescriptor.Spot {
					Id = spot.SpotId,
					NodeId = _nodeIdByTransform[spot.transform],
					Label = spot.Label,
					Primary = spot.Primary,
				});
			}
			var error = descriptor.Validate();
			if (error != null) {
				throw new InvalidOperationException("The room can't be exported: " + error + ".");
			}
			WritePackageFile(_tableFolder, RuntimeRoomReader.DescriptorFile + PackageApi.Packer.FileExtension, PackageApi.Packer.Pack(descriptor));

			var environment = _roomOptions.Environment ?? RoomExportOptions.AuthoredEnvironment(_table);
			BindRoomNodes(environment);
			WarnOffAxisProbes(environment);
			error = environment.Validate();
			if (error != null) {
				throw new InvalidOperationException("The room's environment can't be exported: " + error + ".");
			}
			CheckRoomLighting(environment);
			WritePackageFile(_metaFolder, RuntimeRoomReader.EnvironmentFile + PackageApi.Packer.FileExtension, PackageApi.Packer.Pack(environment));
			foreach (var (entry, image) in _roomOptions.Lighting.OrderBy(pair => pair.Key, StringComparer.Ordinal)) {
				if (!VpeRoomPaths.IsEntry(entry)) {
					throw new InvalidOperationException($"'{entry}' isn't a path inside the room.");
				}
				var parts = entry.Split('/');
				var folder = _tableFolder;
				for (var i = 0; i < parts.Length - 1; i++) {
					folder = folder.TryGetFolder(parts[i], out var existing) ? existing : folder.AddFolder(parts[i]);
				}
				WritePackageFile(folder, parts[^1], image.ToBytes(), PackageCompression.Stored);
			}
		}

		// what a player would refuse is refused here: every file the environment names is there, in the shape and
		// encoding its role needs, nothing else is written, and all of it fits the room's lighting budget
		private void CheckRoomLighting(VpeRoomEnvironmentPayload environment)
		{
			// as a reader looks them up: ignoring case, each file read and charged once
			var needed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			long bytes = 0;
			foreach (var (path, cube, format) in environment.LightingFiles()) {
				if (!_roomOptions.Lighting.TryGetValue(path, out var image) || image == null) {
					throw new InvalidOperationException($"The room's environment names '{path}', but the export has no image for it.");
				}
				if (!path.EndsWith(".dds", StringComparison.OrdinalIgnoreCase)) {
					throw new InvalidOperationException($"'{path}' must be a .dds file.");
				}
				if (image.IsCubemap != cube || image.Format != format) {
					throw new InvalidOperationException($"'{path}' is a {(image.IsCubemap ? "cubemap" : "2D texture")} in {image.Format}; its role needs a {(cube ? "cubemap" : "2D texture")} in {format}.");
				}
				if (image.Data.LongLength > VpeDdsImage.MaxDataBytes) {
					throw new InvalidOperationException($"'{path}' takes {image.Data.LongLength >> 20} MiB, more than the {VpeDdsImage.MaxDataBytes >> 20} MiB a lighting file may.");
				}
				if (needed.Add(path)) {
					bytes += image.Data.LongLength;
				}
			}
			if (new HashSet<string>(_roomOptions.Lighting.Keys, StringComparer.OrdinalIgnoreCase).Count != _roomOptions.Lighting.Count) {
				throw new InvalidOperationException("The export has lighting files whose names differ in case only.");
			}
			foreach (var path in _roomOptions.Lighting.Keys) {
				if (!needed.Contains(path)) {
					throw new InvalidOperationException($"'{path}' is in the export, but the room's environment doesn't name it.");
				}
			}
			if (bytes > RuntimeRoomReader.DefaultMaxLightingBytes) {
				throw new InvalidOperationException($"The room's lighting takes {bytes >> 20} MiB, more than the {RuntimeRoomReader.DefaultMaxLightingBytes >> 20} MiB a room may.");
			}
		}

		// the environment names objects by node id, which this export made: from the objects the options name
		private void BindRoomNodes(VpeRoomEnvironmentPayload environment)
		{
			var probes = environment.ReflectionProbes ?? new List<VpeRoomEnvironmentPayload.ProbeData>();
			if (_roomOptions.ProbeNodes.Count != probes.Count) {
				throw new InvalidOperationException($"The room's export names {_roomOptions.ProbeNodes.Count} objects for {probes.Count} reflection probes.");
			}
			for (var i = 0; i < probes.Count; i++) {
				if (probes[i] != null) {
					probes[i].NodeId = RoomNodeId(_roomOptions.ProbeNodes[i], "reflection probe");
				}
			}
			var renderers = environment.Lightmaps?.Renderers ?? new List<VpeRoomEnvironmentPayload.RendererData>();
			if (_roomOptions.LightmapRendererNodes.Count != renderers.Count) {
				throw new InvalidOperationException($"The room's export names {_roomOptions.LightmapRendererNodes.Count} objects for {renderers.Count} lightmapped renderers.");
			}
			for (var i = 0; i < renderers.Count; i++) {
				if (renderers[i] != null) {
					renderers[i].NodeId = RoomNodeId(_roomOptions.LightmapRendererNodes[i], "lightmapped renderer");
				}
			}
		}

		// URP (and the built-in pipeline) keep a reflection probe's box aligned with the world's axes. The player turns
		// the room so that the spot it puts the table on runs along the table: a box-projected probe turned against
		// a spot by other than a multiple of 90° then gets the box around its box, and reflects off the wrong walls.
		private void WarnOffAxisProbes(VpeRoomEnvironmentPayload environment)
		{
			var probes = environment.ReflectionProbes ?? new List<VpeRoomEnvironmentPayload.ProbeData>();
			var spots = _table.GetComponentsInChildren<RoomTableSpotComponent>(true);
			for (var i = 0; i < probes.Count && i < _roomOptions.ProbeNodes.Count; i++) {
				var node = _roomOptions.ProbeNodes[i];
				if (probes[i] is not { BoxProjection: true } || !node) {
					continue;
				}
				foreach (var spot in spots) {
					var turn = Mathf.Repeat(node.eulerAngles.y - spot.transform.eulerAngles.y, 90f);
					if (Mathf.Min(turn, 90f - turn) > 1f) {
						Debug.LogWarning($"The reflection probe on '{node.name}' is turned by {turn:0.#}° against the table spot '{spot.SpotId}': " +
							"URP keeps probe boxes aligned with the world's axes, so its box projection is only approximate there. " +
							"Turn the probe or the spot by a multiple of 90° for URP.", node);
					}
				}
			}
		}

		private string RoomNodeId(Transform node, string what)
		{
			if (node && _nodeIdByTransform.TryGetValue(node, out var id)) {
				return id;
			}
			throw new InvalidOperationException($"The {what} on '{(node ? node.name : "nothing")}' isn't exported with the room: it's inactive or outside it.");
		}

		private void EmbedRoom(IPackageStorage storage, CancellationToken ct)
		{
			_embeddedRoom = false;
			if (_roomPath == null) {
				return;
			}
			var descriptor = VpeRoomEmbedding.Embed(_roomPath, storage, ct);
			_embeddedRoom = true;
			Logger.Info($"Embedded the room '{descriptor.Title}' from {_roomPath}.");
		}

		private static string GetWriterId()
		{
			try {
				var packageInfo = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(PackageWriter).Assembly);
				var version = packageInfo?.version ?? "unknown";
				return $"VPE {version} (Unity {Application.unityVersion})";
			} catch (Exception) {
				return "VPE";
			}
		}

		// Cabinet/backbox are authored inactive but must be exported; activate the GameObjects
		// carrying the marker components (CabinetComponent/BackboxComponent) and return the ones
		// we flipped so they can be restored afterwards.
		private List<GameObject> ActivateMarkedObjects()
		{
			var reactivated = new List<GameObject>();
			foreach (var go in CollectMarkedObjects()) {
				if (go && !go.activeSelf) {
					go.SetActive(true);
					reactivated.Add(go);
				}
			}
			return reactivated;
		}

		private static void RestoreMarkedObjects(List<GameObject> reactivated)
		{
			if (reactivated == null) {
				return;
			}
			foreach (var go in reactivated) {
				if (go) {
					go.SetActive(false);
				}
			}
		}

		private List<GameObject> DeactivateExcludedObjects()
		{
			var excluded = new HashSet<GameObject>();
			foreach (var spline in _table.GetComponentsInChildren<DragPointSplineComponent>(true)) {
				excluded.Add(spline.gameObject);
			}
			foreach (var marker in _table.GetComponentsInChildren<GeneratedDragPointSplineComponent>(true)) {
				excluded.Add(marker.gameObject);
			}

			var deactivated = new List<GameObject>();
			try {
				foreach (var go in excluded) {
					if (go && go.activeSelf) {
						go.SetActive(false);
						deactivated.Add(go);
					}
				}
			} catch {
				RestoreExcludedObjects(deactivated);
				throw;
			}
			return deactivated;
		}

		private static void RestoreExcludedObjects(List<GameObject> deactivated)
		{
			if (deactivated == null) {
				return;
			}
			foreach (var go in deactivated) {
				if (go) {
					go.SetActive(true);
				}
			}
		}

		/// <summary>
		/// Copies of the ball prefabs the troughs create balls from, under the table for the export, with
		/// the troughs pointing at the copies until <see cref="Remove"/> puts everything back.
		/// </summary>
		private sealed class BallTemplates
		{
			private const string ContainerName = "Ball Templates";

			private readonly GameObject _container;
			private readonly List<(TroughComponent Trough, GameObject Ball, GameObject[] BallPrefabs)> _troughs = new();

			private BallTemplates(GameObject container) => _container = container;

			public static BallTemplates Add(GameObject table)
			{
				var templates = new Dictionary<GameObject, GameObject>();
				GameObject container = null;
				BallTemplates result = null;

				GameObject Template(GameObject prefab)
				{
					if (prefab == null) {
						return null;
					}
					if (templates.TryGetValue(prefab, out var template)) {
						return template;
					}
					if (prefab.GetComponent<BallComponent>() == null) {
						Debug.LogWarning($"Ball prefab '{prefab.name}' has no BallComponent on its root and is not packaged; the default ball is used instead.", prefab);
						templates[prefab] = null;
						return null;
					}
					if (container == null) {
						container = new GameObject(ContainerName) { hideFlags = HideFlags.DontSave };
						container.transform.SetParent(table.transform, false);
						result = new BallTemplates(container);
					}
					template = Object.Instantiate(prefab, container.transform, false);
					template.name = prefab.name;
					template.SetActive(true); // exported active; the trough deactivates it on import
					template.GetComponent<BallComponent>().IsPackageTemplate = true;
					templates[prefab] = template;
					return template;
				}

				// only troughs that are exported (active ones): an inactive trough's template would come
				// out as a live ball nobody deactivates
				var troughs = table.GetComponentsInChildren<TroughComponent>(false);
				var swaps = new List<(TroughComponent, GameObject, GameObject[])>();

				void GiveBack()
				{
					foreach (var (trough, ball, prefabs) in swaps) {
						trough.Ball = ball;
						trough.BallPrefabs = prefabs;
					}
				}

				try {
					foreach (var trough in troughs) {
						var prefabs = trough.BallPrefabs ?? Array.Empty<GameObject>();
						if (trough.Ball == null && prefabs.All(prefab => prefab == null)) {
							continue;
						}
						// recorded before the swap, so a failure below can give it back
						swaps.Add((trough, trough.Ball, trough.BallPrefabs));
						trough.Ball = Template(trough.Ball);
						trough.BallPrefabs = prefabs.Select(Template).ToArray();
					}
				} catch {
					// the caller gets no cleanup object to undo this with
					GiveBack();
					if (container != null) {
						Object.DestroyImmediate(container);
					}
					throw;
				}
				if (result == null) {
					// nothing copied: give the troughs their prefabs back
					GiveBack();
					return null;
				}
				result._troughs.AddRange(swaps);
				return result;
			}

			public void Remove()
			{
				foreach (var (trough, ball, prefabs) in _troughs) {
					if (trough != null) {
						trough.Ball = ball;
						trough.BallPrefabs = prefabs;
					}
				}
				_troughs.Clear();
				if (_container != null) {
					Object.DestroyImmediate(_container);
				}
			}
		}

		private List<GameObject> CollectMarkedObjects()
		{
			var objects = new List<GameObject>();
			foreach (var cabinet in _table.GetComponentsInChildren<CabinetComponent>(true)) {
				if (cabinet && !objects.Contains(cabinet.gameObject)) {
					objects.Add(cabinet.gameObject);
				}
			}
			foreach (var backbox in _table.GetComponentsInChildren<BackboxComponent>(true)) {
				if (backbox && !objects.Contains(backbox.gameObject)) {
					objects.Add(backbox.gameObject);
				}
			}
			return objects;
		}

		// Encodes the generated screenshots to jpg (libvips via NetVips) and stores them under a
		// top-level "screenshots/" folder in the package, alongside the user-supplied backglass
		// image. Each one also gets a small copy under "screenshots/thumbs/", so a table browser
		// doesn't have to decode the full 4K renders. Missing screenshots are skipped.
		private void WriteScreenshots(IPackageStorage storage)
		{
			IPackageFolder screenshotsFolder = null;
			IPackageFolder thumbsFolder = null;

			if (!string.IsNullOrEmpty(_screenshotFolder)) {

				// The table crop-bounds sidecar (json), packaged next to the screenshots.
				var boundsPath = Path.GetFullPath(Path.Combine(_screenshotFolder, PackageScreenshotGenerator.FilenameBounds));
				PackageScreenshotGenerator.ScreenshotBounds? bounds = null;
				if (File.Exists(boundsPath)) {
					var boundsData = File.ReadAllBytes(boundsPath);
					screenshotsFolder ??= storage.AddFolder(PackageApi.ScreenshotsFolder);
					var boundsName = Path.GetFileNameWithoutExtension(PackageScreenshotGenerator.FilenameBounds);
					screenshotsFolder.AddFile(boundsName, ".json").SetData(boundsData);
					Logger.Info($"Packaged screenshot bounds '{boundsName}.json'.");
					try {
						bounds = JsonUtility.FromJson<PackageScreenshotGenerator.ScreenshotBounds>(Encoding.UTF8.GetString(boundsData));
					} catch (Exception ex) {
						Logger.Warn(ex, $"Cannot parse screenshot bounds '{boundsPath}'; thumbnails won't be cropped.");
					}
				}

				foreach (var fileName in PackageScreenshotGenerator.ScreenshotFileNames) {
					var pngPath = Path.GetFullPath(Path.Combine(_screenshotFolder, fileName));
					if (!File.Exists(pngPath)) {
						Logger.Warn($"Screenshot '{pngPath}' not found; skipping.");
						continue;
					}

					byte[] jpegData, thumbData;
					try {
						using var image = NetVips.Image.NewFromFile(pngPath);
						jpegData = image.JpegsaveBuffer(q: 90);
						thumbData = EncodeThumbnail(image, bounds, PackageApi.ScreenshotThumbnailWidth);
					} catch (Exception ex) {
						Logger.Warn(ex, $"Failed to encode screenshot '{pngPath}' to jpg; skipping.");
						continue;
					}

					screenshotsFolder ??= storage.AddFolder(PackageApi.ScreenshotsFolder);
					thumbsFolder ??= screenshotsFolder.AddFolder(PackageApi.ScreenshotThumbnailsFolder);
					var name = Path.GetFileNameWithoutExtension(fileName);
					screenshotsFolder.AddFile(name, ".jpg").SetData(jpegData);
					thumbsFolder.AddFile(name, ".jpg").SetData(thumbData);
					Logger.Info($"Packaged screenshot '{name}.jpg' ({jpegData.Length / 1024f:F1} KB, thumbnail {thumbData.Length / 1024f:F1} KB).");
				}
			}

			WriteBackglass(storage, ref screenshotsFolder, ref thumbsFolder);
		}

		// Crops the image to the table bounds (when known and inside the image) and downscales it to
		// at most maxWidth, never up.
		private static byte[] EncodeThumbnail(NetVips.Image image, PackageScreenshotGenerator.ScreenshotBounds? bounds, int maxWidth)
		{
			NetVips.Image cropped = null;
			try {
				var source = image;
				if (bounds is { } b && b.cropWidth > 0 && b.cropHeight > 0 && b.cropX >= 0 && b.cropY >= 0
				    && b.cropX + b.cropWidth <= image.Width && b.cropY + b.cropHeight <= image.Height) {
					cropped = image.Crop(b.cropX, b.cropY, b.cropWidth, b.cropHeight);
					source = cropped;
				}
				if (source.Width <= maxWidth) {
					return source.JpegsaveBuffer(q: 90);
				}
				using var scaled = source.Resize((double)maxWidth / source.Width, NetVips.Enums.Kernel.Lanczos3);
				return scaled.JpegsaveBuffer(q: 90);

			} finally {
				cropped?.Dispose();
			}
		}

		// Encodes the user-supplied backglass image (linked in the table metadata) to jpg and
		// stores it as screenshots/backglass.jpg, plus a downscaled copy under screenshots/thumbs/
		// when it's wider than that. No-op when no backglass image is linked.
		private void WriteBackglass(IPackageStorage storage, ref IPackageFolder screenshotsFolder, ref IPackageFolder thumbsFolder)
		{
			var tableComponent = _table.GetComponent<TableComponent>();
			if (!tableComponent || tableComponent.Metadata == null || !tableComponent.Metadata.BackglassImage) {
				return;
			}

			var assetPath = UnityEditor.AssetDatabase.GetAssetPath(tableComponent.Metadata.BackglassImage);
			if (string.IsNullOrEmpty(assetPath)) {
				Logger.Warn("Backglass image is not a saved asset; skipping.");
				return;
			}

			var fullPath = Path.GetFullPath(assetPath);
			if (!File.Exists(fullPath)) {
				Logger.Warn($"Backglass image '{fullPath}' not found; skipping.");
				return;
			}

			byte[] jpegData, thumbData = null;
			try {
				using var image = NetVips.Image.NewFromFile(fullPath);
				jpegData = image.JpegsaveBuffer(q: 90);
				if (image.Width > PackageApi.BackglassThumbnailWidth) {
					thumbData = EncodeThumbnail(image, null, PackageApi.BackglassThumbnailWidth);
				}
			} catch (Exception ex) {
				Logger.Warn(ex, $"Failed to encode backglass '{fullPath}' to jpg; skipping.");
				return;
			}

			screenshotsFolder ??= storage.AddFolder(PackageApi.ScreenshotsFolder);
			screenshotsFolder.AddFile("backglass", ".jpg").SetData(jpegData);
			Logger.Info($"Packaged backglass 'backglass.jpg' ({jpegData.Length / 1024f:F1} KB).");
			if (thumbData != null) {
				thumbsFolder ??= screenshotsFolder.AddFolder(PackageApi.ScreenshotThumbnailsFolder);
				thumbsFolder.AddFile("backglass", ".jpg").SetData(thumbData);
				Logger.Info($"Packaged backglass thumbnail ({thumbData.Length / 1024f:F1} KB).");
			}
		}

		private Func<Task<byte[]>> PrepareScene()
		{
			// make table meshes readable
			var meshFilters = _table.GetComponentsInChildren<MeshFilter>(!ExportActivesOnly);
			var skinnedMeshRenderers = _table.GetComponentsInChildren<SkinnedMeshRenderer>(!ExportActivesOnly);
			SetMeshesReadable(meshFilters, skinnedMeshRenderers);
			foreach (var insert in _table.GetComponentsInChildren<InsertComponent>(!ExportActivesOnly)) {
				insert.PrepareForPackageExport();
			}

			var logger = new ConsoleLogger();

			#region glTF Settings

			var exportSettings = new ExportSettings {

				// Format = GltfFormat.Json,
				Format = GltfFormat.Binary,
				FileConflictResolution = FileConflictResolution.Abort,
				Deterministic = false,

				// Export everything except cameras or animation
				ComponentMask = ~(ComponentType.Camera | ComponentType.Animation),

				// Boost light intensities
				LightIntensityFactor = PackageApi.LightIntensityFactor,

				// Ensure mesh vertex attributes colors and texture coordinate (channels 1 through 8) are always
				// exported, even if they are not used/referenced.
				PreservedVertexAttributes = VertexAttributeUsage.None,

				// Enable Draco compression
				Compression = Compression.Uncompressed,

				// Optional: Tweak the Draco compression settings
				// DracoSettings = new DracoExportSettings {
				// 	positionQuantization = 12,
				// },

				JpgQuality = 90,

				ImageDestination = ImageDestination.Automatic,
			};

			var gameObjectExportSettings = new GameObjectExportSettings {

				// Include inactive GameObjects in export
				OnlyActiveInHierarchy = ExportActivesOnly,

				// Keep disabled components out of the export. Insert/lamp Light components are
				// typically disabled at author time (LightComponent.Awake flips them on when a
				// lamp fires); we temporarily re-enable them below so they flow into the glb,
				// then restore. Flipping DisabledComponents=true wholesale would also drag in
				// disabled MeshRenderers with degenerate meshes that crash gltFast.
				DisabledComponents = false

				// Only export GameObjects on certain layers
				//LayerMask = LayerMask.GetMask("Default", "MyCustomLayer"),
			};

			#endregion

			var export = new GameObjectExport(exportSettings, gameObjectExportSettings, logger: logger);
			var disabledRenderers = DisableInvalidMeshRenderers(meshFilters, skinnedMeshRenderers, _table.transform);
			List<MeshRenderer> reenabledInsertRenderers = null;
			List<Light> reenabledLights = null;
			IDisposable gltfExportScope = null;
			try {
				reenabledInsertRenderers = EnableDisabledInsertRenderers();
				reenabledLights = EnableDisabledLights();
				var renderers = _table.GetComponentsInChildren<Renderer>(!ExportActivesOnly);
				// glTFast re-encodes images (JPEG for opaque base color). The package format is
				// lossless, so the original asset bytes are swapped back in after export — for
				// captured materials the textures are stripped anyway, this covers the
				// unsupported-shader materials that keep their textures in the GLB.
				_originalGltfImageReplacements = BuildOriginalGltfImageReplacements(renderers);
				gltfExportScope = VpeMaterialTranslator.PrepareGltfExport(renderers);
				export.AddScene(new [] { _table }, _table.transform.worldToLocalMatrix, "VPE Table");

			} finally {
				gltfExportScope?.Dispose();
				if (reenabledLights != null) { RestoreDisabledLights(reenabledLights); }
				if (reenabledInsertRenderers != null) { RestoreDisabledInsertRenderers(reenabledInsertRenderers); }
				RestoreDisabledRenderers(disabledRenderers);
			}

			return () => SaveGltfToBytes(export, isScene: true);
		}

		// Temporarily re-enables Light components that are disabled at author time so gltFast
		// emits them into the KHR_lights_punctual extension. Inserts and flasher bulbs are the
		// main targets: VPE's LightComponent disables the Unity Light by default and only
		// enables it while a lamp is actively firing at runtime.
		private List<Light> EnableDisabledLights()
		{
			var toRestore = new List<Light>();
			foreach (var light in _table.GetComponentsInChildren<Light>(!ExportActivesOnly)) {
				if (!light.enabled) {
					light.enabled = true;
					toRestore.Add(light);
				}
			}
			return toRestore;
		}

		private List<MeshRenderer> EnableDisabledInsertRenderers()
		{
			var toRestore = new List<MeshRenderer>();
			foreach (var insert in _table.GetComponentsInChildren<InsertComponent>(!ExportActivesOnly)) {
				var renderer = insert.GetComponent<MeshRenderer>();
				var mesh = insert.GetComponent<MeshFilter>()?.sharedMesh;
				if (!renderer || renderer.enabled || IsInvalidMeshForGltfExport(mesh, out _)) { continue; }
				// A stale bake hides its renderer in the editor and shows a gizmo instead.
				// The player still needs the finished geometry in table.glb.
				renderer.enabled = true;
				toRestore.Add(renderer);
				if (insert.IsShowingGeometry) {
					Logger.Warn($"Exporting insert '{insert.name}' with a stale bake; rebake it to align its maps with the generated mesh.");
				}
			}
			return toRestore;
		}

		private static void RestoreDisabledInsertRenderers(List<MeshRenderer> renderers)
		{
			foreach (var renderer in renderers) {
				if (renderer) { renderer.enabled = false; }
			}
		}

		private static void RestoreDisabledLights(List<Light> reenabledLights)
		{
			foreach (var light in reenabledLights) {
				if (light) {
					light.enabled = false;
				}
			}
		}

		private Func<Task<byte[]>> PrepareColliderMeshes()
		{
			ColliderMeshReadability.EnsureReadableImmediately(_table);
			var meshGos = new List<GameObject>();
			var colliderMeshesMeta = new Dictionary<string, ColliderMeshMetaPackable>();
			GameObjectExport export = null;
			GameObject exportRoot = null;
			try {
				foreach (var colMesh in _table.GetComponentsInChildren<IColliderMesh>(!ExportActivesOnly)) {
					for (var index = 0; index < colMesh.NumColliderMeshes; index++) {
						var mesh = colMesh.GetColliderMesh(index);
						if (!mesh) {
							continue;
						}
						if (IsInvalidMeshForGltfExport(mesh, out var reason)) {
							var path = ((Component)colMesh).transform.GetPath(_table.transform);
							Logger.Warn($"Skipping collider mesh '{mesh.name}' for '{path}' during package export because {reason}.");
							Debug.LogWarning($"Skipping collider mesh '{mesh.name}' for '{path}' during package export because {reason}.", (Object)colMesh);
							continue;
						}
						var guid = Guid.NewGuid().ToString();
						var meshGo = new GameObject($"{guid}-{index}");
						var meshFilter = meshGo.AddComponent<MeshFilter>();
						meshGo.AddComponent<MeshRenderer>();
						meshFilter.sharedMesh = mesh;
						meshGos.Add(meshGo);
						colliderMeshesMeta.Add(guid, ColliderMeshMetaPackable.Instantiate(colMesh, index));
						_files.AddColliderMeshGuid(colMesh, guid, index);
					}
				}

				if (meshGos.Count > 0) {
					Logger.Info($"Found {meshGos.Count} collider meshes.");
					var logger = new ConsoleLogger();
					var exportSettings = new ExportSettings {
						Format = GltfFormat.Binary,
					};
					export = new GameObjectExport(exportSettings, logger: logger);
					// Keep collider nodes below a container even when there is only one mesh.
					// The Editor glTF importer renames a lone root node to the asset filename.
					exportRoot = new GameObject("Colliders");
					foreach (var meshGo in meshGos) meshGo.transform.SetParent(exportRoot.transform, false);
					export.AddScene(new[] { exportRoot }, _table.transform.worldToLocalMatrix, "Colliders");

					var glbMeta = _metaFolder.AddFile(PackageApi.ColliderMeshesMeta, PackageApi.Packer.FileExtension);
					glbMeta.SetData(PackageApi.Packer.Pack(colliderMeshesMeta));
				}

			} finally {

				// cleanup scene
				if (exportRoot) Object.DestroyImmediate(exportRoot);
				foreach (var meshGo in meshGos) {
					if (meshGo) Object.DestroyImmediate(meshGo);
				}
			}

			return export == null ? null : () => SaveGltfToBytes(export, isScene: false);
		}

		/// <summary>The nodes that go into the items file, and the components their entries were packed from.</summary>
		private sealed class PackedItems
		{
			public readonly List<PackagedItems.Node> Nodes = new();
			public readonly List<(IPackable Packable, PackagedItems.Entry Entry, Transform Node)> Components = new();
		}

		/// <summary>
		/// Walks the table's hierarchy and packs the state of every game object and the data of every
		/// <see cref="IPackable"/> component on it. A node is listed, by its stable id, when the package has
		/// something to say about it.
		/// </summary>
		private PackedItems PackItems()
		{
			var packed = new PackedItems();

			// walk the entire tree: the order of the nodes is the order they are restored in
			foreach (var t in _table.transform.GetComponentsInChildren<Transform>(!ExportActivesOnly)) {

				if (!_nodeIdByTransform.TryGetValue(t, out var id)) {
					throw new InvalidOperationException(
						$"No node id assigned for '{t.name}' — the hierarchy changed during export.");
				}
				var node = new PackagedItems.Node { Id = id };
				var itemData = ItemPackable.Instantiate(t.gameObject).Pack();
				if (itemData?.Length > 0) {
					node.Item = ValidPayload(itemData, "game object state", t);
				}

				// for each game object, loop through all components
				foreach (var component in t.gameObject.GetComponents<Component>()) {
					switch (component) {
						case null:
							Debug.LogWarning($"Skipping missing component on {t.name} during package export.", t.gameObject);
							break;

						// only the copies of the troughs' ball prefabs carry their ball; a ball placed in the
						// scene is exported as its mesh, as before
						case BallComponent { IsPackageTemplate: false }:
							break;

						case IPackable packageable: {

							var packName = _refs.GetName(packageable.GetType());
							if (packName == null) {
								throw new InvalidOperationException(
									$"Component {packageable.GetType().FullName} on '{t.name}' has no name to be packaged under.");
							}

							// Every component gets an entry, also one that packs no data: the entry is what
							// creates the component on import, and its position among the entries of its type
							// tells which one it is.
							var data = packageable.Pack();
							var entry = new PackagedItems.Entry {
								Type = packName,
								ColliderDisabled = component is ICollidableComponent && component is Behaviour { enabled: false },
								Data = data?.Length > 0 ? ValidPayload(data, $"data of {packName}", t) : null,
							};
							node.Components.Add(entry);
							packed.Components.Add((packageable, entry, t));
							_usedTypeNames.Add(packName);
							break;
						}

						// those are covered by the glTF export
						case Transform:
						case MeshFilter:
						case MeshRenderer:
						case Light:
						case SkinnedMeshRenderer:
							break;

						// carried by the owning component's packable (wire rail route)
						case UnityEngine.Splines.SplineContainer:
							break;

						default:
							PackNativeComponent(component);
							break;
					}
				}

				if (node.Item != null || node.Components.Count > 0) {
					packed.Nodes.Add(node);
				}
			}
			return packed;
		}

		/// <summary>Packs the references of the components into the entries their data went into.</summary>
		private void PackItemReferences(PackedItems packed)
		{
			foreach (var (packageable, entry, t) in packed.Components) {
				var references = packageable.PackReferences(_table.transform, _refs, _files);
				if (references?.Length > 0) {
					entry.Refs = ValidPayload(references, $"references of {entry.Type}", t);
				}
			}
		}

		// A payload goes into the items file as it is, so one that isn't JSON would break the file for every node.
		private static byte[] ValidPayload(byte[] payload, string what, Transform node)
		{
			try {
				PackagedItems.ValidatePayload(payload);
			} catch (InvalidDataException e) {
				throw new InvalidOperationException($"Cannot export the {what} on '{node.name}': {e.Message}", e);
			}
			return payload;
		}

		private byte[] PackNativeComponent(Component comp)
		{
			if (!comp) {
				return null;
			}

			if (_refs.HasType(comp.GetType())) {

				try {
					return PackageApi.Packer.Pack(comp);
				} catch (Exception e) {
					Debug.LogError(e);
					return null;
				}
			}

			Debug.LogWarning($"Unknown component {comp.GetType()} ({comp.name})");
			return null;
		}

		private void WriteGlobals()
		{
			var tableComponent = _table.GetComponent<TableComponent>();
			if (!tableComponent) {
				throw new Exception("Cannot find table component on table object.");
			}

			foreach (var sw in tableComponent.MappingConfig.Switches) {
				sw.SaveReference(_refs);
			}
			foreach (var coil in tableComponent.MappingConfig.Coils) {
				coil.SaveReference(_refs);
			}
			foreach (var wire in tableComponent.MappingConfig.Wires) {
				wire.SaveReferences(_refs);
			}
			foreach (var lp in tableComponent.MappingConfig.Lamps) {
				lp.SaveReference(_refs);
			}

			_globalFolder.AddFile(PackageApi.SwitchesFile, PackageApi.Packer.FileExtension).SetData(PackageApi.Packer.Pack(tableComponent.MappingConfig.Switches));
			_globalFolder.AddFile(PackageApi.CoilsFile, PackageApi.Packer.FileExtension).SetData(PackageApi.Packer.Pack(tableComponent.MappingConfig.Coils));
			_globalFolder.AddFile(PackageApi.WiresFile, PackageApi.Packer.FileExtension).SetData(PackageApi.Packer.Pack(tableComponent.MappingConfig.Wires));
			_globalFolder.AddFile(PackageApi.LampsFile, PackageApi.Packer.FileExtension).SetData(PackageApi.Packer.Pack(tableComponent.MappingConfig.Lamps));
		}

		/// <summary>
		/// The table's physical size and lockbar for <c>table.json</c>, as the runtime sees them once the table is
		/// loaded with its root at the origin and activated. Null if the table has no playfield.
		/// </summary>
		private TablePhysicalMetadata MeasurePhysical(TableComponent tableComponent)
		{
			var playfield = tableComponent.GetComponentInChildren<PlayfieldComponent>(true);
			if (!playfield) {
				Logger.Warn("The table has no playfield, so its physical size isn't written.");
				return null;
			}
			// the pose the package is written with (a running table's playfield already tilted), with the table's
			// root at the origin, as the package puts it; activation then tilts the playfield there, and a cabinet
			// under it with it
			var frame = TableReferenceFrame.FromTable(tableComponent, simulateActivation: true, rootAtOrigin: true, includes: IsExported);
			return TablePhysicalMetadata.From(frame);
		}

		// Whether a cabinet will be in the active-only export, before ActivateMarkedObjects turned the marked ones on.
		private bool IsExported(CabinetComponent cabinet)
		{
			for (var t = cabinet.transform; t && t != _table.transform; t = t.parent) {
				if (!t.gameObject.activeSelf && !t.TryGetComponent<CabinetComponent>(out _) && !t.TryGetComponent<BackboxComponent>(out _)) {
					return false;
				}
			}
			return true;
		}

		private void WriteTableMetadata()
		{
			var tableComponent = _table.GetComponent<TableComponent>();
			if (!tableComponent) {
				throw new Exception("Cannot find table component on table object.");
			}

			tableComponent.Metadata ??= new TableMetadata();
			_tableFolder.AddFile(PackageApi.TableMetadataFile, PackageApi.Packer.FileExtension).SetData(PackageApi.Packer.Pack(_metadataSnapshot));
			_tableFolder.AddFile(TableProvenance.FileName).SetData(VpeIntegrity.Json(_provenanceSnapshot));
		}

		private void WriteMaterialProfiles()
		{
			var renderers = _table.GetComponentsInChildren<Renderer>(!ExportActivesOnly);

			var capture = VpeMaterialTranslator.Capture(_table.transform, renderers, t => _nodeIdByTransform.GetValueOrDefault(t));
			var payload = capture.Payload;
			_capturedMaterialPayload = null;
			_capturedBlobSources = null;
			_capturedMaterialTextureBlobs = null;
			_capturedMaterialIds = capture.ProfileIdsByMaterial;
			_capturedTextureIds = capture.TextureIdsByTexture;
			if (payload?.Profiles == null || payload.Profiles.Length == 0) {
				if (VpeMaterialTranslator.Active == null) {
					Logger.Info("Skipping materials export: no IVpeMaterialTranslator is registered.");
				}
				return;
			}
			ApplyMaterialTextureCompressionMode(payload, _runtimeCompressSideChannelTextures);
			ApplyMaterialNormalCompressionMode(payload, _runtimeCompressNormalMaps);
			_capturedMaterialPayload = payload;
			// Deferred: the actual texture bytes are loaded later off the main thread by
			// MaterializeTextureBlobsAsync. Here we only record the sources (file paths / inline bytes).
			_capturedBlobSources = capture.TextureBlobSources;

			var sourceCount = capture.TextureBlobSources?.Count ?? 0;
			Logger.Info(
				$"Captured material payload: {payload.Profiles.Length} profile(s), " +
				$"{sourceCount} source texture(s) (bytes loaded later off-thread).");
		}

		// Bakes the playfield's ambient occlusion into a texture of the source layer and points the profiles of the
		// meshes it was baked for at it. Runs after the materials are captured and their bytes are loaded.
		private async Task BakeOcclusionAsync(IProgress<ExportProgress> progress, float startFraction, float endFraction, CancellationToken ct)
		{
			if (_capturedMaterialPayload?.Profiles == null || _capturedMaterialIds == null) {
				return;
			}
			var bake = await VpeOcclusionBaker.BakePlayfieldAsync(_table, _occlusionBake,
				done => Report(progress, Mathf.Lerp(startFraction, endFraction, done), "Baking ambient occlusion…"), ct);
			if (bake == null) {
				return;
			}

			// A profile another mesh uses too would hand that mesh the playfield's occlusion.
			var receiverNodes = new HashSet<string>(bake.Receivers
				.Select(r => _nodeIdByTransform.GetValueOrDefault(r.transform))
				.Where(id => id != null), StringComparer.Ordinal);
			var profileIds = new HashSet<string>(StringComparer.Ordinal);
			foreach (var material in bake.Materials) {
				if (material && _capturedMaterialIds.TryGetValue(material, out var profileId)) {
					profileIds.Add(profileId);
				}
			}
			foreach (var binding in _capturedMaterialPayload.Bindings ?? Array.Empty<VpeMaterialBinding>()) {
				if (binding != null && profileIds.Contains(binding.ProfileId) && !receiverNodes.Contains(binding.NodeId)) {
					Logger.Warn($"Not baking ambient occlusion into material profile '{binding.ProfileId}': a mesh other than the playfield uses it too.");
					profileIds.Remove(binding.ProfileId);
				}
			}
			var profiles = _capturedMaterialPayload.Profiles
				.Where(p => p?.Lit != null && p.Type == VpeMaterialTypes.Lit && profileIds.Contains(p.Id))
				.ToArray();
			if (profiles.Length == 0) {
				Logger.Warn("Baked the playfield's ambient occlusion, but none of its materials can take it.");
				return;
			}

			var textures = _capturedMaterialPayload.Textures ?? Array.Empty<VpeTexture>();
			var id = "baked-occlusion";
			string FileName(string textureId) => $"{PackageApi.GeneratedTexturesFolder}/{textureId}.png";
			for (var i = 2; textures.Any(t => t != null && (t.Id == id || t.FileName == FileName(id))); i++) {
				id = $"baked-occlusion-{i}";
			}
			var texture = new VpeTexture {
				Id = id,
				FileName = FileName(id),
				MimeType = "image/png",
				ColorSpace = VpeColorSpaces.Linear,
				WrapMode = VpeWrapModes.Clamp,
				FilterMode = VpeFilterModes.Trilinear,
				GenerateMipMaps = true,
				RuntimeCompress = _runtimeCompressSideChannelTextures,
				SourceName = "Baked ambient occlusion",
				Width = bake.Width,
				Height = bake.Height,
			};
			_capturedMaterialPayload.Textures = textures.Append(texture).ToArray();
			_capturedMaterialTextureBlobs = new Dictionary<string, byte[]>(
				_capturedMaterialTextureBlobs ?? new Dictionary<string, byte[]>(), StringComparer.Ordinal) {
				[texture.FileName] = bake.Png,
			};
			foreach (var profile in profiles) {
				profile.Lit.OcclusionMap = new VpeTextureRef { TextureId = texture.Id };
			}
			Logger.Info($"Baked the playfield's ambient occlusion ({bake.Width}x{bake.Height}, {bake.Png.Length / 1024f:F0} KB) " +
				$"for {string.Join(", ", profiles.Select(p => p.Name))}.");
		}

		private void WriteInsertAuthoring()
		{
			_wroteInsertAuthoring = false;
			var payload = InsertAuthoringPayload.Capture(_table.transform, _nodeIdByTransform,
				_capturedMaterialIds, _capturedTextureIds);
			if (payload.Inserts.Length == 0) { return; }
			_metaFolder.AddFile(PackageApi.InsertAuthoringFile, PackageApi.Packer.FileExtension)
				.SetData(payload.Pack(out var buffer));
			if (buffer.Length > 0) {
				_metaFolder.AddFile(PackageApi.InsertAuthoringBufferFile).SetData(buffer);
			}
			_wroteInsertAuthoring = true;
			Logger.Info($"Packaged editor authoring data for {payload.Inserts.Length} insert(s).");
		}

		private bool _wroteLightProfiles;

		private void WriteLightProfiles()
		{
			var payload = new VpeLightsPayload {
				Version = VpeLightsPayload.CurrentVersion,
				Lights = _table.GetComponentsInChildren<Light>(!ExportActivesOnly)
					.Select(light => LightSourcePackable.From(
						_table.transform, light, _nodeIdByTransform.GetValueOrDefault(light.transform)))
					.ToList(),
			};

			_wroteLightProfiles = payload.Lights.Count > 0;
			if (!_wroteLightProfiles) {
				return;
			}

			_metaFolder
				.AddFile(PackageApi.LightsFile, PackageApi.Packer.FileExtension)
				.SetData(PackageApi.Packer.Pack(payload));

			Logger.Info($"Captured lights payload: {payload.Lights.Count} light profile(s).");
		}

		// Writes the materials payload plus the lossless source texture layer: one plain image
		// file per texture under table/textures/. Stored, not deflated — PNG/JPEG bytes don't
		// deflate meaningfully and the inflate cost is pure waste at load time.
		private void WriteMaterialPayload()
		{
			if (_capturedMaterialPayload == null) {
				return;
			}

			var textureCount = 0;
			var textureBytes = 0L;
			if (_capturedMaterialPayload.Textures != null
				&& _capturedMaterialPayload.Textures.Length > 0
				&& _capturedMaterialTextureBlobs != null) {
				IPackageFolder texturesFolder = null;
				foreach (var texture in _capturedMaterialPayload.Textures) {
					if (texture == null
						|| string.IsNullOrWhiteSpace(texture.FileName)
						|| !_capturedMaterialTextureBlobs.TryGetValue(texture.FileName, out var data)
						|| data == null
						|| data.Length == 0) {
						continue;
					}
					if (PackageApi.TexturePath(texture.FileName) == null) {
						// the materials reference it: a package without its file wouldn't load
						throw new InvalidOperationException($"Cannot write texture '{texture.Id}': its file name '{texture.FileName}' is not a plain path below {PackageApi.TableFolder}/{PackageApi.TexturesFolder}/.");
					}
					texturesFolder ??=_tableFolder.AddFolder(PackageApi.TexturesFolder);
					PackageApi.AddTextureFile(texturesFolder, texture.FileName).SetData(data, PackageCompression.Stored);
					textureCount++;
					textureBytes += data.LongLength;
				}
			}

			_metaFolder
				.AddFile(PackageApi.MaterialsFile, PackageApi.Packer.FileExtension)
				.SetData(PackageApi.Packer.Pack(_capturedMaterialPayload));

			Logger.Info(
				$"Packaged materials: profiles={_capturedMaterialPayload.Profiles?.Length ?? 0}, " +
				$"textures={textureCount} ({textureBytes / 1024f / 1024f:F2} MB) at " +
				$"{PackageApi.TableFolder}/{PackageApi.TexturesFolder}/.");
		}

		private static void ApplyMaterialTextureCompressionMode(VpeMaterialsPayload payload, bool runtimeCompress)
		{
			if (payload?.Textures == null) {
				return;
			}
			foreach (var asset in payload.Textures) {
				if (asset != null) {
					asset.RuntimeCompress = runtimeCompress && !asset.ForceUncompressed;
				}
			}
		}

		private static void ApplyMaterialNormalCompressionMode(VpeMaterialsPayload payload, bool runtimeCompress)
		{
			if (payload?.Profiles == null) {
				return;
			}
			foreach (var profile in payload.Profiles) {
				if (profile == null) {
					continue;
				}
				ApplyNormalCompressionMode(profile.Lit?.NormalMap, runtimeCompress);
				ApplyNormalCompressionMode(profile.Decal?.NormalMap, runtimeCompress);
			}
		}

		private static void ApplyNormalCompressionMode(VpeNormalMapRef normalMap, bool runtimeCompress)
		{
			// Cooked normals (non-RGB packing) skip the runtime repack entirely, so the
			// runtime-compression toggle has no business overriding them.
			if (normalMap != null && normalMap.Packing == VpeNormalPackings.Rgb) {
				normalMap.RuntimeCompress = runtimeCompress;
			}
		}

		private async Task<byte[]> SaveGltfToBytes(GameObjectExport export, bool isScene)
		{
			using var stream = new MemoryStream();
			await export.SaveToStreamAndDispose(stream);
			var glbData = stream.ToArray();
			if (!isScene) {
				return glbData;
			}

			// Lossless source guarantee: swap glTFast's re-encoded images back to the original
			// asset bytes.
			glbData = ReplaceCompressedGltfImagesWithOriginals(glbData);

			// Stamp the stable node ids into the glTF node extras. This must succeed — a package
			// whose ids don't bind would mis-wire components on import.
			glbData = VpeNodeIds.InjectIds(glbData, _table.transform, _nodeIdByTransform);
			return glbData;
		}

		private byte[] ReplaceCompressedGltfImagesWithOriginals(byte[] glbData)
		{
			if (_originalGltfImageReplacements == null || _originalGltfImageReplacements.Count == 0) {
				return glbData;
			}

			try {
				var rewritten = GlbImageSwap.ReplaceImages(
					glbData,
					_originalGltfImageReplacements,
					out var replacementCount,
					out var originalBytes,
					out var replacementBytes);
				if (replacementCount > 0) {
					Logger.Info(
						$"Replaced {replacementCount} compressed GLB image(s) with original asset bytes " +
						$"({originalBytes / 1024f / 1024f:F2} MB -> {replacementBytes / 1024f / 1024f:F2} MB).");
				}
				return rewritten;
			} catch (Exception ex) {
				Logger.Warn(ex, "Failed replacing compressed GLB images with original asset bytes. Keeping glTFast image payloads.");
				return glbData;
			}
		}

		private static IReadOnlyDictionary<string, GlbImageSwap.ImageReplacement> BuildOriginalGltfImageReplacements(
			IEnumerable<Renderer> renderers)
		{
			var replacements = new Dictionary<string, GlbImageSwap.ImageReplacement>(StringComparer.Ordinal);
			if (renderers == null) {
				return replacements;
			}

			// Image names in the GLB are derived from the source file stem. Two different source
			// files with the same stem would make the name-based replacement ambiguous — those
			// stems are excluded (their GLB images keep glTFast's encoding) and reported.
			var sourcesByStem = new Dictionary<string, string>(StringComparer.Ordinal);
			var ambiguousStems = new HashSet<string>(StringComparer.Ordinal);

			foreach (var renderer in renderers) {
				if (!renderer) {
					continue;
				}
				var materials = renderer.sharedMaterials;
				if (materials == null) {
					continue;
				}
				foreach (var material in materials) {
					CollectOriginalGltfImageReplacements(material, replacements, sourcesByStem, ambiguousStems);
				}
			}

			foreach (var stem in ambiguousStems) {
				replacements.Remove($"{stem}.jpg");
				replacements.Remove($"{stem}.jpeg");
				replacements.Remove($"{stem}.png");
				Logger.Warn(
					$"Multiple source textures share the file stem '{stem}'; their GLB images keep " +
					"glTFast's encoding to avoid swapping in the wrong bytes. Rename the source files for a lossless GLB.");
			}
			return replacements;
		}

		private static void CollectOriginalGltfImageReplacements(
			Material material,
			IDictionary<string, GlbImageSwap.ImageReplacement> replacements,
			IDictionary<string, string> sourcesByStem,
			ISet<string> ambiguousStems)
		{
			if (!material || replacements == null) {
				return;
			}

			var propertyNames = material.GetTexturePropertyNames();
			foreach (var propertyName in propertyNames) {
				if (string.IsNullOrWhiteSpace(propertyName) || material.GetTexture(propertyName) is not Texture2D texture) {
					continue;
				}

				var assetPath = AssetDatabase.GetAssetPath(texture);
				if (string.IsNullOrWhiteSpace(assetPath) || !File.Exists(assetPath)) {
					continue;
				}

				var extension = Path.GetExtension(assetPath);
				var mimeType = GetImageMimeType(extension);
				if (mimeType == null) {
					continue;
				}

				var stem = Path.GetFileNameWithoutExtension(assetPath);
				if (sourcesByStem.TryGetValue(stem, out var existingPath)) {
					if (!string.Equals(existingPath, assetPath, StringComparison.OrdinalIgnoreCase)) {
						ambiguousStems.Add(stem);
					}
					continue;
				}
				sourcesByStem[stem] = assetPath;

				var replacement = new GlbImageSwap.ImageReplacement {
					Name = Path.GetFileName(assetPath),
					MimeType = mimeType,
					Data = File.ReadAllBytes(assetPath)
				};
				replacements[$"{stem}.jpg"] = replacement;
				replacements[$"{stem}.jpeg"] = replacement;
				replacements[$"{stem}.png"] = replacement;
			}
		}

		private static string GetImageMimeType(string extension)
		{
			if (string.Equals(extension, ".png", StringComparison.OrdinalIgnoreCase)) {
				return "image/png";
			}
			if (string.Equals(extension, ".jpg", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(extension, ".jpeg", StringComparison.OrdinalIgnoreCase)) {
				return "image/jpeg";
			}
			return null;
		}

		private static void WritePackageFile(IPackageFolder folder, string fileName, byte[] data, PackageCompression compression = PackageCompression.Default)
		{
			if (data == null || data.Length == 0) {
				throw new InvalidOperationException($"Cannot write empty package file '{fileName}'.");
			}

			folder.AddFile(fileName).SetData(data, compression);
		}

		private static void SetMeshesReadable(MeshFilter[] meshFilters, SkinnedMeshRenderer[] skinnedMeshRenderers)
		{
			ColliderMeshReadability.EnsureReadableImmediately(
				meshFilters.Select(meshFilter => meshFilter.sharedMesh)
					.Concat(skinnedMeshRenderers.Select(renderer => renderer.sharedMesh))
			);
		}

		private static List<Renderer> DisableInvalidMeshRenderers(MeshFilter[] meshFilters, SkinnedMeshRenderer[] skinnedMeshRenderers, Transform root)
		{
			var disabledRenderers = new List<Renderer>();

			foreach (var mf in meshFilters) {
				var renderer = mf.GetComponent<Renderer>();
				if (renderer && renderer.enabled && IsInvalidMeshForGltfExport(mf.sharedMesh, out var reason)) {
					DisableRendererForExport(renderer, mf.sharedMesh, root, reason, disabledRenderers);
				}
			}

			foreach (var smr in skinnedMeshRenderers) {
				if (smr.enabled && IsInvalidMeshForGltfExport(smr.sharedMesh, out var reason)) {
					DisableRendererForExport(smr, smr.sharedMesh, root, reason, disabledRenderers);
				}
			}

			return disabledRenderers;
		}

		private static void DisableRendererForExport(Renderer renderer, Mesh mesh, Transform root, string reason, List<Renderer> disabledRenderers)
		{
			if (disabledRenderers.Contains(renderer)) {
				return;
			}

			renderer.enabled = false;
			disabledRenderers.Add(renderer);

			var path = renderer.transform.GetPath(root);
			var meshName = mesh ? mesh.name : "<none>";
			Logger.Warn($"Skipping mesh '{meshName}' on '{path}' during package export because {reason}.");
			Debug.LogWarning($"Skipping mesh '{meshName}' on '{path}' during package export because {reason}.", renderer);
		}

		private static void RestoreDisabledRenderers(List<Renderer> disabledRenderers)
		{
			foreach (var renderer in disabledRenderers) {
				if (renderer) {
					renderer.enabled = true;
				}
			}
		}

		private static bool IsInvalidMeshForGltfExport(Mesh mesh, out string reason)
		{
			if (!mesh) {
				reason = "no mesh is assigned";
				return true;
			}
			if (mesh.vertexCount == 0) {
				reason = "it has no vertices";
				return true;
			}
			if (mesh.subMeshCount == 0) {
				reason = "it has no submeshes";
				return true;
			}
			if (mesh.GetVertexAttributes().Length == 0) {
				reason = "it has no vertex attributes";
				return true;
			}
			if (!mesh.HasVertexAttribute(VertexAttribute.Position)) {
				reason = "it has no position vertex attribute";
				return true;
			}

			reason = null;
			return false;
		}
	}
}
