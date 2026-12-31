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
using GLTFast.Logging;
using Newtonsoft.Json.Linq;
using NLog;
using UnityEngine;
using VisualPinball.Unity.Simulation;
using static VisualPinball.Unity.PackageSceneImporter;
using Logger = NLog.Logger;

namespace VisualPinball.Unity
{
	/// <summary>
	/// Loads a table package into the scene at runtime: the scene and its components through
	/// <see cref="PackageSceneImporter"/>, then what only a table has (sounds, assets, collider meshes,
	/// globals, metadata, simulation).
	/// </summary>
	public class RuntimePackageReader
	{
		private readonly string _vpePath;
		private PackageSceneImporter _scene;
		private GameObject _table;
		private IPackageFolder _tableFolder;
		private PackagedRefs _refs;
		private PackagedFiles _files;
		private readonly List<UnityEngine.Object> _derivedTextures = new();
		private VpePackageManifest _manifest;
		private TableProvenance _provenance;

		private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

		public RuntimePackageReader(string vpePath)
		{
			_vpePath = vpePath;
			ContentResolver = new PackagedContentResolver(vpePath);
		}

		/// <summary>Resolves inert content bundles for runtime consumers without exposing zip internals.</summary>
		public IPackagedContentResolver ContentResolver { get; }

		/// <summary>
		/// The glTF import that owns the loaded table's meshes and the glTF's textures and materials, once the scene
		/// was imported. Whoever removes the table for good, before the process ends, disposes it.
		/// </summary>
		public IDisposable SceneImport => _scene?.Gltf;

		public async Task<GameObject> ImportIntoScene(Transform parent = null, CancellationToken cancellationToken = default)
		{
			return await ImportIntoScene(parent, null, cancellationToken);
		}

		public async Task<GameObject> ImportIntoScene(
			Transform parent,
			IProgress<RuntimePackageLoadProgress> progress,
			CancellationToken cancellationToken = default)
		{
			return await ImportIntoScene(parent, progress, null, cancellationToken);
		}

		/// <summary>The callback sees a fully restored inactive table and completes before game logic activation.</summary>
		public async Task<GameObject> ImportIntoScene(
			Transform parent,
			IProgress<RuntimePackageLoadProgress> progress,
			Func<GameObject, CancellationToken, Task> beforeActivation,
			CancellationToken cancellationToken = default)
		{
			if (string.IsNullOrWhiteSpace(_vpePath)) {
				throw new ArgumentException("No .vpe path was provided.");
			}
			if (!File.Exists(_vpePath)) {
				throw new FileNotFoundException($"Cannot find .vpe package at {_vpePath}");
			}

			var importStopwatch = Stopwatch.StartNew();
			ReportProgress(progress, RuntimePackageLoadStage.OpeningPackage, 0f, $"Opening {Path.GetFileName(_vpePath)}...");

			// The material payload and the source textures are the biggest reads besides the
			// scene itself; pull them off disk (and parse the JSON payload) on a worker thread while
			// the main thread imports the scene and restores items. When a valid cooked-texture
			// cache exists for this package, the worker loads it instead of the source textures. A
			// second worker reads the component data of all nodes and cuts it into its payloads.
			// The workers read from the storage opened here: opening a package checks its whole
			// directory, which is paid once per load, and the storage serializes the reads of its
			// entries. They start once the file turned out to be a package, so a rejected file
			// isn't still being read in the background, and they are joined before the storage is
			// closed.

			var openStopwatch = Stopwatch.StartNew();
			IPackageStorage opened;
			try {
				opened = await Task.Run(() => PackageApi.StorageManager.OpenStorage(_vpePath, cancellationToken), cancellationToken);
			} catch (Exception e) when (!(e is OperationCanceledException)) {
				throw new InvalidPackageException($"This file can't be opened as a .vpe table package: {e.Message}", e);
			}
			using var storage = opened;
			_manifest = VpePackageManifestIo.TryRead(storage);
			if (_manifest == null) {
				throw new InvalidPackageException(
					"This file has no package manifest — it is not a .vpe table package (or was written by an " +
					"incompatible pre-release version of VPE).");
			}
			var incompatibility = VpePackageSchemas.Incompatibility(_manifest);
			if (incompatibility != null) {
				throw new InvalidPackageException(incompatibility);
			}
			// a folder is there through its files, so a package without the table folder has no scene either
			try { _tableFolder = storage.GetFolder(PackageApi.TableFolder); }
			catch (ArgumentException) { _tableFolder = null; }
			if (_tableFolder == null || !_tableFolder.TryGetFile(PackageApi.SceneFile, out _)) {
				throw new InvalidPackageException($"This package has no scene ('{PackageApi.TableFolder}/{PackageApi.SceneFile}').");
			}
			try { _provenance = TableProvenance.Read(_tableFolder, out _); }
			catch (Exception e) { throw new InvalidPackageException("Invalid table metadata or ancestry: " + e.Message, e); }
			openStopwatch.Stop();

			_scene = new PackageSceneImporter(_vpePath, _tableFolder, PackageApi.SceneFile, _manifest.RootNodeId, "table") {
				ResolutionDivisor = VpeTextureCookSettings.ResolutionDivisor,
				CompressTextures = VpeTextureCookSettings.CompressTextures,
				// what the material resolvers derive for this table (repacked normal maps, remapped masks) is the
				// table's: destroyed with it, not kept in the resolvers' process-wide caches
				DerivedTextures = _derivedTextures,
			};
			_scene.RestartYieldClock();
			LoadAttempt.Current?.SetPackage(_manifest.FormatVersion, _manifest.WrittenBy, _manifest.ComponentTypes?.Count ?? 0);
			LoadAttempt.Current?.SetPhase(LoadAttempt.PhaseImport);
			Logger.Debug($"RuntimePackageReader: Opened package (format v{_manifest.FormatVersion}) in {openStopwatch.ElapsedMilliseconds}ms.");
			ReportProgress(progress, RuntimePackageLoadStage.OpeningPackage, 1f, "Package opened.");

			using var materialCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			Task<PackageSceneImporter.MaterialPrefetchResult> materialPrefetchTask = null;
			Task<List<PackagedItems.Node>> itemsTask = null;
			Task<PackageSceneImporter.MaterialPrefetchResult> materialPreparation = null;
			var reportMaterialProgress = false;
			try {
				var tableFolder = _tableFolder;
				materialPrefetchTask = Task.Run(() => PackageSceneImporter.PrefetchMaterialData(tableFolder), cancellationToken);
				itemsTask = Task.Run(() => PackagedItems.Read(tableFolder), cancellationToken);
				// The PackAsAttribute type scan reflects over every loaded assembly; warm it on a worker
				// so building PackagedRefs after the scene import is effectively free.
				var typeScanTask = Task.Run(PackagedRefs.WarmUpTypeScan, cancellationToken);

				var importModelsStopwatch = Stopwatch.StartNew();
				_table = await _scene.ImportModelsAsync(parent, progress, cancellationToken);
				importModelsStopwatch.Stop();
				LoadAttempt.Current?.Mark("scene");
				Logger.Debug(
					$"RuntimePackageReader: Imported {PackageApi.SceneFile} in {importModelsStopwatch.ElapsedMilliseconds}ms " +
					$"from '{Path.GetFileName(_vpePath)}'.");
				cancellationToken.ThrowIfCancellationRequested();
				var restoreActive = _table.activeSelf;
				var loadSucceeded = false;
				_table.SetActive(false);

				try {
					var refsStopwatch = Stopwatch.StartNew();
					try {
						await typeScanTask;
					} catch (Exception ex) {
						Logger.Warn(ex, "RuntimePackageReader: background type scan failed; scanning on the main thread.");
					}
					_scene.BuildRefs();
					_refs = _scene.Refs;
					_files = _scene.Files;
					_scene.WarnMissingComponentTypes(_manifest.ComponentTypes);
					refsStopwatch.Stop();
					LoadAttempt.Current?.Mark("refs");
					Logger.Debug($"RuntimePackageReader: Built refs/files in {refsStopwatch.ElapsedMilliseconds}ms.");

					// Texture I/O/uploads can overlap audio requests and component restoration. Assign
					// materials only after packables/globals, so their restoration order stays unchanged.
					materialPreparation = _scene.PrepareMaterialTexturesAsync(storage, materialPrefetchTask, materialCancellation.Token, (done, total) => {
						if (reportMaterialProgress) ReportProgress(progress, RuntimePackageLoadStage.RestoringMaterials, GetProgress01(done, total), $"Preparing texture {done}/{total}…");
					});

					var unpackSoundsStopwatch = Stopwatch.StartNew();
					ReportProgress(progress, RuntimePackageLoadStage.LoadingSounds, 0f, "Loading table audio...");
					await _files.UnpackSoundsRuntime(cancellationToken, (processed, total) => {
						ReportProgress(progress, RuntimePackageLoadStage.LoadingSounds, GetProgress01(processed, total),
							FormatStageMessage("Loading table audio", processed, total));
					});
					ReportProgress(progress, RuntimePackageLoadStage.LoadingSounds, 1f, "Audio ready.");
					unpackSoundsStopwatch.Stop();
					LoadAttempt.Current?.Mark("sounds");
					Logger.Debug($"RuntimePackageReader: Unpacked sounds in {unpackSoundsStopwatch.ElapsedMilliseconds}ms.");

					var unpackAssetsStopwatch = Stopwatch.StartNew();
					ReportProgress(progress, RuntimePackageLoadStage.LoadingAssets, 0f, "Loading runtime assets...");
					await _files.UnpackAssetsRuntime(cancellationToken, (processed, total) => {
						ReportProgress(progress, RuntimePackageLoadStage.LoadingAssets, GetProgress01(processed, total),
							FormatStageMessage("Loading runtime assets", processed, total));
					});
					_files.Rolling.Read(schema: _manifest.Schemas.TryGetValue(VpePackageSchemas.Rolling, out var rollingSchema) ? rollingSchema : RollingSoundGraph.Version);
					ReportProgress(progress, RuntimePackageLoadStage.LoadingAssets, 1f, "Runtime assets ready.");
					unpackAssetsStopwatch.Stop();
					LoadAttempt.Current?.Mark("assets");
					Logger.Debug($"RuntimePackageReader: Unpacked assets in {unpackAssetsStopwatch.ElapsedMilliseconds}ms.");

					var unpackMeshesStopwatch = Stopwatch.StartNew();
					ReportProgress(progress, RuntimePackageLoadStage.LoadingColliderMeshes, 0f, "Loading collider meshes...");
					await _files.UnpackMeshesRuntime(cancellationToken);
					ReportProgress(progress, RuntimePackageLoadStage.LoadingColliderMeshes, 1f, "Collider meshes ready.");
					unpackMeshesStopwatch.Stop();
					LoadAttempt.Current?.Mark("meshes");
					Logger.Debug($"RuntimePackageReader: Unpacked meshes in {unpackMeshesStopwatch.ElapsedMilliseconds}ms.");

					List<PackagedItems.Node> nodes;
					try {
						nodes = await itemsTask;
					} catch (Exception e) when (!(e is OperationCanceledException)) {
						throw new InvalidPackageException($"The settings of this table's objects ('{PackageApi.TableFolder}/{PackageApi.ItemsFile}{PackageApi.Packer.FileExtension}') can't be read: {e.Message}", e);
					}

					var readItemsStopwatch = Stopwatch.StartNew();
					var references = await _scene.RestoreItemsAsync(nodes, progress, cancellationToken);
					readItemsStopwatch.Stop();
					LoadAttempt.Current?.Mark("packables");
					Logger.Debug($"RuntimePackageReader: Restored packables in {readItemsStopwatch.ElapsedMilliseconds}ms.");

					var readRefsStopwatch = Stopwatch.StartNew();
					await _scene.RestoreReferencesAsync(references, progress, cancellationToken);
					PlungerMeshComponent.RestorePackagedMeshes(_table.transform);
					var slingshots = _table.GetComponentsInChildren<RubberSlingshotComponent>(true);
					foreach (var slingshot in slingshots) {
						slingshot.ValidateAfterUnpack();
					}
					// After the items, as the editor import does: the lights payload finds each light by
					// its node id, while a lamp's own light sources go by sibling paths that glTFast's
					// orientation helpers and the export's skipped inactive objects shift.
					VpeLightRestore.RestoreLightProfiles(_table, _tableFolder, _scene.Node);
					readRefsStopwatch.Stop();
					LoadAttempt.Current?.Mark("references");
					Logger.Debug($"RuntimePackageReader: Restored references in {readRefsStopwatch.ElapsedMilliseconds}ms.");

					var globalsStopwatch = Stopwatch.StartNew();
					await ReadGlobalsAsync(progress, cancellationToken);
					globalsStopwatch.Stop();
					LoadAttempt.Current?.Mark("globals");
					Logger.Debug($"RuntimePackageReader: Read globals in {globalsStopwatch.ElapsedMilliseconds}ms.");

					var tableMetadataStopwatch = Stopwatch.StartNew();
					ReportProgress(progress, RuntimePackageLoadStage.RestoringTableMetadata, 0f, "Reading table metadata...");
					ReadTableMetadata();
					SimulationThreadComponent.EnsureForTable(_table);
					ReportProgress(progress, RuntimePackageLoadStage.RestoringTableMetadata, 1f, "Table metadata ready.");
					tableMetadataStopwatch.Stop();
					LoadAttempt.Current?.Mark("metadata");
					Logger.Debug($"RuntimePackageReader: Read table metadata in {tableMetadataStopwatch.ElapsedMilliseconds}ms.");

					var materialsStopwatch = Stopwatch.StartNew();
					ReportProgress(progress, RuntimePackageLoadStage.RestoringMaterials, 0f, "Applying material profiles...");
					reportMaterialProgress = true;
					var preparedMaterials = await materialPreparation;
					await _scene.ApplyMaterialProfilesAsync(preparedMaterials);
					ReportProgress(progress, RuntimePackageLoadStage.RestoringMaterials, 1f, "Material profiles applied.");
					materialsStopwatch.Stop();
					LoadAttempt.Current?.Mark("materials");
					Logger.Debug($"RuntimePackageReader: Restored material profiles in {materialsStopwatch.ElapsedMilliseconds}ms.");
					foreach (var consumer in _table.GetComponentsInChildren<MonoBehaviour>(true).OfType<IPackagedContentConsumer>()) {
						consumer.SetPackagedContentResolver(ContentResolver);
					}
					if (beforeActivation != null) await beforeActivation(_table, cancellationToken);
					cancellationToken.ThrowIfCancellationRequested();
					// the table owns the rolling sound assets only once nothing can fail anymore: a component on a
					// table that never activated doesn't release them, the reader does (see the catch below)
					_files.Rolling.AttachOwner(_table);
					DerivedTextureOwner.Attach(_table, _derivedTextures);
					loadSucceeded = true;

				} finally {
					if (loadSucceeded && _table) {
						var activateStopwatch = Stopwatch.StartNew();
						_table.SetActive(restoreActive);
						activateStopwatch.Stop();
						LoadAttempt.Current?.Mark("activate");
						Logger.Debug($"RuntimePackageReader: Activated table in {activateStopwatch.ElapsedMilliseconds}ms.");
					}
				}

				if (Application.isPlaying && _table) {
					if (!_table.activeInHierarchy) {
						Logger.Info("RuntimePackageReader: skipped static mesh consolidation (table inactive after activation).");
					} else if (_scene.UnknownTypeNames.Count > 0) {
						Logger.Info(
							"RuntimePackageReader: skipped static mesh consolidation ({Count} unknown package component types: {Types}).",
							_scene.UnknownTypeNames.Count,
							string.Join(", ", _scene.UnknownTypeNames));
					} else {
						try {
							var batchResult = StaticMeshConsolidator.Consolidate(_table, null, cancellationToken);
							if (batchResult.CreatedChunks > 0) {
								LoadAttempt.Current?.Mark("staticBatch");
							}
						} catch (Exception ex) when (!(ex is OperationCanceledException)) {
							Logger.Warn(ex, "RuntimePackageReader: static mesh consolidation failed; keeping unbatched renderers.");
							_table.GetComponent<StaticMeshConsolidationOwner>()?.RestoreAndDispose();
						}
					}
				}

				cancellationToken.ThrowIfCancellationRequested();

				importStopwatch.Stop();
				ReportProgress(progress, RuntimePackageLoadStage.Finalizing, 1f, "Table ready.");
				Logger.Info("Imported {File} in {ImportMs} ms (package format {Format}, written by {WrittenBy:l})",
					Path.GetFileName(_vpePath), importStopwatch.ElapsedMilliseconds, _manifest.FormatVersion, _manifest.WrittenBy ?? "unknown");
				return _table;

			} catch {
				// Join preparation before disposing package storage or destroying the scene. A
				// sibling failure must not leave a cook/read task or unowned Unity textures alive.
				materialCancellation.Cancel();
				if (materialPreparation != null) {
					try { PackageSceneImporter.DestroyPreparedTextures(await materialPreparation); }
					catch { /* Preserve the original load failure; LoadAsync cleans up its own failure. */ }
				}
				// The workers read from the storage this method closes on its way out.
				foreach (var worker in new Task[] { materialPrefetchTask, itemsTask }) {
					if (worker == null) continue;
					try { await worker; }
					catch { /* Preserve the original load failure. */ }
				}
				importStopwatch.Stop();
				_files?.Rolling.Dispose();
				DerivedTextureOwner.DestroyAll(_derivedTextures);
				DestroyLoadedTable();
				throw;
			}
		}

		private async Task ReadGlobalsAsync(IProgress<RuntimePackageLoadProgress> progress, CancellationToken cancellationToken)
		{
			var tableComponent = _table.GetComponent<TableComponent>();
			if (!tableComponent) {
				throw new Exception("Cannot find table component on table object.");
			}
			if (!_tableFolder.TryGetFolder(PackageApi.GlobalFolder, out var globalStorage)) {
				ReportProgress(progress, RuntimePackageLoadStage.RestoringGlobals, 1f, "Table wiring ready.");
				return;
			}

			tableComponent.MappingConfig = new MappingConfig {
				Switches = ReadGlobalList<SwitchMapping>(globalStorage, PackageApi.SwitchesFile),
				Coils = ReadGlobalList<CoilMapping>(globalStorage, PackageApi.CoilsFile),
				Lamps = ReadGlobalList<LampMapping>(globalStorage, PackageApi.LampsFile),
				Wires = ReadGlobalList<WireMapping>(globalStorage, PackageApi.WiresFile),
			};

			var totalMappings = tableComponent.MappingConfig.Switches.Count +
				tableComponent.MappingConfig.Coils.Count +
				tableComponent.MappingConfig.Lamps.Count +
				tableComponent.MappingConfig.Wires.Count;

			if (totalMappings == 0) {
				ReportProgress(progress, RuntimePackageLoadStage.RestoringGlobals, 1f, "Table wiring ready.");
				return;
			}

			ReportProgress(progress, RuntimePackageLoadStage.RestoringGlobals, 0f, "Restoring table wiring...");
			var processedMappings = 0;

			foreach (var sw in tableComponent.MappingConfig.Switches) {
				sw.RestoreReference(_refs);
				processedMappings++;
				await _scene.ReportProgressAndYieldAsync(progress, RuntimePackageLoadStage.RestoringGlobals, "Restoring table wiring",
					processedMappings, totalMappings, cancellationToken);
			}
			foreach (var coil in tableComponent.MappingConfig.Coils) {
				coil.RestoreReference(_refs);
				processedMappings++;
				await _scene.ReportProgressAndYieldAsync(progress, RuntimePackageLoadStage.RestoringGlobals, "Restoring table wiring",
					processedMappings, totalMappings, cancellationToken);
			}
			foreach (var lamp in tableComponent.MappingConfig.Lamps) {
				lamp.RestoreReference(_refs);
				processedMappings++;
				await _scene.ReportProgressAndYieldAsync(progress, RuntimePackageLoadStage.RestoringGlobals, "Restoring table wiring",
					processedMappings, totalMappings, cancellationToken);
			}
			foreach (var wire in tableComponent.MappingConfig.Wires) {
				wire.RestoreReferences(_refs);
				processedMappings++;
				await _scene.ReportProgressAndYieldAsync(progress, RuntimePackageLoadStage.RestoringGlobals, "Restoring table wiring",
					processedMappings, totalMappings, cancellationToken);
			}

			ReportProgress(progress, RuntimePackageLoadStage.RestoringGlobals, 1f, "Table wiring ready.");
		}

		internal static List<T> ReadGlobalList<T>(IPackageFolder folder, string fileName)
		{
			if (!folder.TryGetFile(fileName, out var file, PackageApi.Packer.FileExtension)) {
				return new List<T>();
			}

			return PackageApi.Packer.Unpack<List<T>>(file.GetData()) ?? new List<T>();
		}

		private void ReadTableMetadata()
		{
			var tableComponent = _table.GetComponent<TableComponent>();
			if (!tableComponent) {
				throw new Exception("Cannot find table component on table object.");
			}

			if (_tableFolder.TryGetFile(PackageApi.TableMetadataFile, out var tableMetadataFile, PackageApi.Packer.FileExtension)) {
				tableComponent.Metadata = PackageApi.Packer.Unpack<TableMetadata>(tableMetadataFile.GetData()) ?? new TableMetadata();
				tableComponent.RestoreProvenance(_provenance);
				LoadAttempt.Current?.SetIdentity(_provenance?.TableId, tableComponent.Metadata.Version, tableComponent.Metadata.IsPrivate);
			}
		}

		private void DestroyLoadedTable()
		{
			if (!_table) {
				return;
			}

			if (Application.isPlaying) {
				UnityEngine.Object.Destroy(_table);
			} else {
				UnityEngine.Object.DestroyImmediate(_table);
			}
			_table = null;
		}

	}

	/// <summary>
	/// Destroys with a table what the material resolvers derived for it (repacked normal maps, remapped masks),
	/// which only its materials use. Also in the editor, for a table imported there (a room's table preview).
	/// </summary>
	[ExecuteAlways]
	internal sealed class DerivedTextureOwner : MonoBehaviour
	{
		private readonly List<UnityEngine.Object> _textures = new();

		/// <summary>Hands the textures to the table, emptying the list.</summary>
		internal static void Attach(GameObject table, List<UnityEngine.Object> textures)
		{
			if (textures.Count == 0) {
				return;
			}
			table.AddComponent<DerivedTextureOwner>()._textures.AddRange(textures);
			textures.Clear();
		}

		internal static void DestroyAll(List<UnityEngine.Object> textures)
		{
			foreach (var texture in textures) {
				if (texture == null) {
					continue;
				}
				if (Application.isPlaying) {
					Destroy(texture);
				} else {
					DestroyImmediate(texture);
				}
			}
			textures.Clear();
		}

		private void OnDestroy() => DestroyAll(_textures);
	}
}
