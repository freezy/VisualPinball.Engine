// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
// https://github.com/freezy/VisualPinball.Engine
//
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using VisualPinball.Unity.Editor;
using Object = UnityEngine.Object;

namespace VisualPinball.Unity.Test
{
	public class RoomPackagingTests
	{
		private readonly List<string> _files = new();
		private readonly List<Object> _objects = new();
		private readonly List<VpeLoadedRoom> _rooms = new();
		private readonly List<string> _assetFolders = new();

		[TearDown]
		public void TearDown()
		{
			foreach (var room in _rooms) {
				room.Destroy();
			}
			foreach (var obj in _objects) {
				if (obj) {
					Object.DestroyImmediate(obj);
				}
			}
			foreach (var file in _files) {
				try {
					File.Delete(file);
				} catch (IOException e) {
					Debug.LogWarning($"{file} stays: {e.Message}");
				}
			}
			foreach (var folder in _assetFolders) {
				AssetDatabase.DeleteAsset(folder);
			}
			_rooms.Clear();
			_objects.Clear();
			_files.Clear();
			_assetFolders.Clear();
		}

		[UnityTest]
		public IEnumerator ARoomComesBackWithItsSpotsLightsAndEnvironment()
		{
			var (room, spot, probeNode) = Room("Lounge");
			var light = new GameObject("Lamp").AddComponent<Light>();
			light.transform.SetParent(room.transform, false);
			light.type = LightType.Point;
			light.intensity = 3f;
			var options = Options(probeNode);
			var path = Temp(".vpr");
			PackageWriter.ForRoom(room, options).WritePackageSync(path);

			var descriptor = RuntimeRoomReader.ReadDescriptor(path);
			Assert.That(descriptor.RoomId, Is.EqualTo(room.GetComponent<RoomComponent>().RoomId));
			Assert.That(descriptor.Title, Is.EqualTo("Lounge"));
			Assert.That(descriptor.Spots.Select(s => s.Id), Is.EqualTo(new[] { "front" }));

			var load = Load(path);
			while (!load.IsCompleted) {
				yield return null;
			}
			var loaded = Take(load);

			Assert.That(loaded.Root, Is.Not.Null);
			Assert.That(loaded.Root.activeSelf, Is.False, "a room loads inactive");
			Assert.That(loaded.Root.GetComponent<RoomComponent>().RoomId, Is.EqualTo(descriptor.RoomId));
			Assert.That(loaded.Spots, Has.Count.EqualTo(1));
			Assert.That(loaded.Spots[0].Anchor.name, Is.EqualTo(spot.name));
			Assert.That(loaded.Spots[0].Anchor.localPosition.x, Is.EqualTo(spot.transform.localPosition.x).Within(1e-4f));
			Assert.That(loaded.Spots[0].Spot.Primary, Is.True);
			Assert.That(loaded.RealtimeLights.Select(l => l.Light.type), Is.EqualTo(new[] { LightType.Point }));

			var sky = loaded.Environment.Sky;
			Assert.That(sky.Cubemap, Is.InstanceOf<Cubemap>());
			Assert.That(sky.Cubemap.width, Is.EqualTo(4));
			Assert.That(sky.ExposureEv, Is.EqualTo(2f));
			Assert.That(sky.Rotation, Is.EqualTo(90f));
			Assert.That(loaded.Environment.Fog.Enabled, Is.True);
			Assert.That(loaded.Environment.Fog.End, Is.EqualTo(30f));
			Assert.That(loaded.ReflectionProbes, Has.Count.EqualTo(1));
			Assert.That(loaded.ReflectionProbes[0].Node.name, Is.EqualTo(probeNode.name), "the probe binds to the object the export named");
			Assert.That(loaded.ReflectionProbes[0].Spec.Size.y, Is.EqualTo(3f));
			Assert.That(loaded.OwnedAssets, Does.Contain(sky.Cubemap));
		}

		[UnityTest]
		public IEnumerator ABackdropComesBackBesideTheSkyThatLights()
		{
			var (room, _, probeNode) = Room("Loft");
			var options = WithBackdrop(Options(probeNode));
			var path = Temp(".vpr");
			PackageWriter.ForRoom(room, options).WritePackageSync(path);

			var load = Load(path);
			while (!load.IsCompleted) {
				yield return null;
			}
			var loaded = Take(load);
			var sky = loaded.Environment.Sky;
			Assert.That(sky.Cubemap.width, Is.EqualTo(4), "the sky still lights");
			Assert.That(sky.Backdrop, Is.InstanceOf<Cubemap>());
			Assert.That(sky.Backdrop.width, Is.EqualTo(16));
			Assert.That(sky.ExposureEv + sky.BackdropExposureEv, Is.EqualTo(7.5f).Within(1e-4f));
			Assert.That(Mathf.DeltaAngle(sky.Rotation + sky.BackdropRotation, -58f), Is.EqualTo(0f).Within(1e-3f));
			Assert.That(loaded.OwnedAssets, Does.Contain(sky.Backdrop));
		}

		[Test]
		public void ABackdropNeedsAnImageAndASky()
		{
			var (room, _, probeNode) = Room("Loft");
			var path = Temp(".vpr");

			var options = WithBackdrop(Options(probeNode));
			options.Lighting.Remove("lighting/backdrop.dds");
			var e = ExportError(() => PackageWriter.ForRoom(room, options).WritePackageSync(path));
			Assert.That(e, Is.InstanceOf<InvalidOperationException>());
			Assert.That(e.Message, Does.Contain("lighting/backdrop.dds"));

			var environment = WithBackdrop(Options(probeNode)).Environment;
			environment.ReflectionProbes.Clear();
			Assert.That(environment.Validate(), Is.Null);
			environment.Backdrop.Cubemap = "../outside.dds";
			Assert.That(environment.Validate(), Does.Contain("backdrop"));
			environment.Backdrop.Cubemap = "lighting/backdrop.dds";
			environment.Backdrop.IntensityEv = float.NaN;
			Assert.That(environment.Validate(), Does.Contain("intensity"));
			environment.Backdrop.IntensityEv = 0f;
			environment.Sky = null;
			Assert.That(environment.Validate(), Does.Contain("no sky"));
		}

		[Test]
		public void TheAmbientLightOfACubemapIsItsCosineWeightedMean()
		{
			var ambient = new VpeCubemapAmbient();
			var directions = new[] { Vector3.up, Vector3.down, Vector3.forward, Vector3.right };
			var results = new Color[4];

			var even = new VpeSkyGradient(Color.white, Color.white, Color.white).CreateCubemap(64);
			_objects.Add(even);
			if (!ambient.TryCompute(even, 0f, 2f, out var probe)) {
				Assert.Ignore("needs a GPU that renders and reads back half-float cubemaps");
			}
			probe.Evaluate(directions, results);
			Assert.That(results.Select(c => c.g), Is.All.EqualTo(2f).Within(0.01f), "a sky of 1 lights with 1, times the scale");

			// 1 above the horizon falling to 0 at it: a surface facing up gets the mean of y over the cosine lobe, 2/3
			var above = new VpeSkyGradient(Color.white, Color.black, Color.black).CreateCubemap(64);
			_objects.Add(above);
			Assert.That(ambient.TryCompute(above, 0f, 1f, out probe), Is.True, "another cubemap is read anew");
			probe.Evaluate(directions, results);
			Assert.That(results[0].g, Is.EqualTo(2f / 3f).Within(0.04f), "up");
			Assert.That(results[1].g, Is.EqualTo(0f).Within(0.04f), "down");
			Assert.That(results[2].g, Is.EqualTo(results[3].g).Within(0.01f), "the same all around");
		}

		[Test]
		public void TheAmbientLightOfACubemapTurnsLikeATransform()
		{
			// lit from ahead (+Z) only
			var cube = new Cubemap(16, TextureFormat.RGBAHalf, true);
			_objects.Add(cube);
			for (var face = 0; face < 6; face++) {
				var color = face == (int)CubemapFace.PositiveZ ? Color.white : Color.black;
				cube.SetPixels(Enumerable.Repeat(color, 16 * 16).ToArray(), (CubemapFace)face);
			}
			cube.Apply(true);
			var ambient = new VpeCubemapAmbient();
			if (!ambient.TryCompute(cube, 0f, 1f, out var straight)) {
				Assert.Ignore("needs a GPU that renders and reads back half-float cubemaps");
			}
			Assert.That(ambient.TryCompute(cube, 30f, 1f, out var turned), Is.True);
			var rotation = Quaternion.Euler(0f, 30f, 0f);
			var before = new[] { Vector3.forward, Vector3.right, Vector3.up, new Vector3(0.6f, 0f, 0.8f) };
			var after = before.Select(d => rotation * d).ToArray();
			var expected = new Color[4];
			var actual = new Color[4];
			straight.Evaluate(before, expected);
			turned.Evaluate(after, actual);
			Assert.That(expected[0].g, Is.GreaterThan(expected[1].g + 0.2f), "it is lit from ahead");
			Assert.That(ambient.TryCompute(cube, 30f, 0.25f, out var dimmed), Is.True);
			dimmed.Evaluate(after, actual);
			Assert.That(actual[0].g, Is.EqualTo(expected[0].g / 4f).Within(0.01f), "dimmed, still turned");
			turned.Evaluate(after, actual);
			for (var i = 0; i < 4; i++) {
				Assert.That(actual[i].g, Is.EqualTo(expected[i].g).Within(0.01f), before[i].ToString());
			}
		}

		[Test]
		public void ARoomWithOtherComponentsIsRefusedOnExport()
		{
			var (room, _, _) = Room("Arcade");
			var lamp = new GameObject("Lamp");
			lamp.transform.SetParent(room.transform, false);
			lamp.AddComponent<Light>();
			lamp.AddComponent<LightComponent>();
			var path = Temp(".vpr");

			var e = ExportError(() => PackageWriter.ForRoom(room).WritePackageSync(path));
			Assert.That(e, Is.InstanceOf<InvalidOperationException>());
			Assert.That(e.Message, Does.Contain(nameof(LightComponent)));
			Assert.That(File.Exists(path), Is.False, "nothing is written");
		}

		[Test]
		public void TheRoomAllowlistHoldsRoomComponentsOnly()
		{
			Assert.That(RuntimeRoomReader.IsAllowed(typeof(RoomComponent)), Is.True);
			Assert.That(RuntimeRoomReader.IsAllowed(typeof(RoomTableSpotComponent)), Is.True);
			Assert.That(RuntimeRoomReader.IsAllowed(typeof(RoomAmbienceComponent)), Is.True);
			Assert.That(RuntimeRoomReader.IsAllowed(typeof(RoomBrowserSpotComponent)), Is.True);
			Assert.That(RuntimeRoomReader.IsAllowed(typeof(LightComponent)), Is.False);
			Assert.That(RuntimeRoomReader.IsAllowed(typeof(TableComponent)), Is.False);
		}

		/// <summary>
		/// The reader's side of the allowlist: a package's components that aren't on it refuse the package, even
		/// when the writer that made it didn't check (here: a table package read as a room's scene).
		/// </summary>
		[UnityTest]
		public IEnumerator ComponentsOffTheAllowlistRefuseThePackageOnRead()
		{
			var table = new GameObject("Table");
			_objects.Add(table);
			table.AddComponent<TableComponent>();
			var lamp = new GameObject("Lamp");
			lamp.transform.SetParent(table.transform, false);
			lamp.AddComponent<Light>();
			lamp.AddComponent<LightComponent>();
			var path = Temp(".vpe");
			new PackageWriter(table).WritePackageSync(path);

			var task = ReadAsRoomScene(path);
			while (!task.IsCompleted) {
				yield return null;
			}
			Assert.That(task.IsFaulted, Is.True, "the package is refused");
			var error = task.Exception!.GetBaseException();
			Assert.That(error, Is.InstanceOf<InvalidPackageException>());
			Assert.That(error.Message, Does.Contain("may not carry"));
		}

		[UnityTest]
		public IEnumerator ATableLoaderRefusesARoomAndARoomLoaderATable()
		{
			var (room, _, probeNode) = Room("Den");
			var roomPath = Temp(".vpr");
			PackageWriter.ForRoom(room, Options(probeNode)).WritePackageSync(roomPath);
			var table = new GameObject("Table");
			_objects.Add(table);
			table.AddComponent<TableComponent>();
			table.AddComponent<TableRoomComponent>().BuiltInRoom = " Game-Room ";
			var tablePath = Temp(".vpe");
			new PackageWriter(table).WritePackageSync(tablePath);
			using (var storage = PackageApi.StorageManager.OpenStorage(tablePath)) {
				var manifest = VpePackageManifestIo.TryRead(storage);
				Assert.That(manifest.Room, Is.Null, "the table carries no room");
				Assert.That(manifest.RoomRef, Is.EqualTo("builtin:game-room"), "but names a built-in one");
			}

			var asTable = new RuntimePackageReader(roomPath).ImportIntoScene();
			while (!asTable.IsCompleted) {
				yield return null;
			}
			Assert.That(asTable.IsFaulted, Is.True, "a room isn't loaded as a table");
			Assert.That(asTable.Exception!.GetBaseException(), Is.InstanceOf<InvalidPackageException>());
			Assert.That(asTable.Exception.GetBaseException().Message, Does.Contain("room"));

			var asRoom = Load(tablePath);
			while (!asRoom.IsCompleted) {
				yield return null;
			}
			Assert.That(asRoom.IsFaulted, Is.True, "a table without a room isn't loaded as a room");
			Assert.That(asRoom.Exception!.GetBaseException(), Is.InstanceOf<InvalidPackageException>());
			Assert.That(asRoom.Exception.GetBaseException().Message, Does.Contain("carries no room"));
			Assert.Throws<InvalidPackageException>(() => RuntimeRoomReader.ReadDescriptor(tablePath));
		}

		[UnityTest]
		public IEnumerator ATableCarriesItsRoomByteForByteAndStillLoadsAsATable()
		{
			var (room, _, probeNode) = Room("Garage");
			var roomPath = Temp(".vpr");
			PackageWriter.ForRoom(room, Options(probeNode)).WritePackageSync(roomPath);

			var table = new GameObject("Table");
			_objects.Add(table);
			table.AddComponent<TableComponent>();
			var tableRoom = table.AddComponent<TableRoomComponent>();
			tableRoom.RoomFile = roomPath;
			tableRoom.BuiltInRoom = "Studio";
			var tablePath = Temp(".vpe");
			new PackageWriter(table).WritePackageSync(tablePath);

			using (var storage = PackageApi.StorageManager.OpenStorage(tablePath)) {
				var manifest = VpePackageManifestIo.TryRead(storage);
				Assert.That(VpePackageKinds.Of(manifest), Is.EqualTo(VpePackageKinds.Table));
				Assert.That(manifest.Room, Is.EqualTo(VpePackageKinds.EmbeddedRoomDescriptor));
				Assert.That(manifest.RoomRef, Is.Null, "a table that carries its room names none");
			}
			var original = RoomEntries(roomPath);
			var carried = RoomEntries(tablePath);
			Assert.That(carried.Keys, Is.EquivalentTo(original.Keys));
			foreach (var (entry, sha) in original) {
				Assert.That(carried[entry], Is.EqualTo(sha), $"{entry} isn't the room's own");
			}

			var load = Load(tablePath);
			while (!load.IsCompleted) {
				yield return null;
			}
			var loaded = Take(load);
			Assert.That(loaded.Descriptor.Title, Is.EqualTo("Garage"));
			Assert.That(loaded.Root.GetComponentInChildren<TableComponent>(true), Is.Null, "nothing of the table comes with its room");

			var asTable = new RuntimePackageReader(tablePath).ImportIntoScene();
			while (!asTable.IsCompleted) {
				yield return null;
			}
			if (asTable.IsFaulted) {
				throw asTable.Exception!.GetBaseException();
			}
			_objects.Add(asTable.Result);
			Assert.That(asTable.Result.GetComponentInChildren<RoomComponent>(true), Is.Null, "nothing of the room comes with its table");
		}

		[UnityTest]
		public IEnumerator ALightingFileSeveralEntriesNameIsMadeOnce()
		{
			var (room, _, probeNode) = Room("Cellar");
			var options = Options(probeNode);
			options.Environment.ReflectionProbes[0].Cubemap = "lighting/sky.dds";
			options.Lighting.Remove("lighting/probe-0.dds");
			var path = Temp(".vpr");
			PackageWriter.ForRoom(room, options).WritePackageSync(path);

			var load = Load(path);
			while (!load.IsCompleted) {
				yield return null;
			}
			var loaded = Take(load);

			Assert.That(loaded.ReflectionProbes[0].Spec.Cubemap, Is.SameAs(loaded.Environment.Sky.Cubemap));
			Assert.That(loaded.OwnedAssets.OfType<Cubemap>().Count(), Is.EqualTo(1));
		}

		[UnityTest]
		public IEnumerator AnAmbienceKeepsItsSound()
		{
			var (room, _, probeNode) = Room("Porch");
			var assetFolder = "Assets/__RoomSoundTest_" + Guid.NewGuid().ToString("N");
			_assetFolders.Add(assetFolder);
			Directory.CreateDirectory(assetFolder);
			var wav = assetFolder + "/hum.wav";
			using (var writer = new BinaryWriter(File.Create(wav))) {
				writer.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
				writer.Write(38);
				writer.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt "));
				writer.Write(16);
				writer.Write((short)1);
				writer.Write((short)1);
				writer.Write(44100);
				writer.Write(88200);
				writer.Write((short)2);
				writer.Write((short)16);
				writer.Write(System.Text.Encoding.ASCII.GetBytes("data"));
				writer.Write(2);
				writer.Write((short)1000);
			}
			AssetDatabase.ImportAsset(wav);
			var sound = ScriptableObject.CreateInstance<SoundEffectAsset>();
			sound.Clips = new[] { AssetDatabase.LoadAssetAtPath<AudioClip>(wav) };
			AssetDatabase.CreateAsset(sound, assetFolder + "/hum.asset");
			var speaker = new GameObject("Speaker");
			speaker.transform.SetParent(room.transform, false);
			var ambience = speaker.AddComponent<RoomAmbienceComponent>();
			ambience.Sound = sound;
			ambience.Volume = 0.25f;
			var path = Temp(".vpr");
			PackageWriter.ForRoom(room, Options(probeNode)).WritePackageSync(path);

			var load = Load(path);
			while (!load.IsCompleted) {
				yield return null;
			}
			var loaded = Take(load);

			var restored = loaded.Root.GetComponentInChildren<RoomAmbienceComponent>(true);
			Assert.That(restored, Is.Not.Null);
			Assert.That(restored.Volume, Is.EqualTo(0.25f));
			Assert.That(restored.Sound, Is.InstanceOf<SoundEffectAsset>());
			Assert.That(restored.Sound.Clips, Has.Length.EqualTo(1));
			Assert.That(restored.Sound.Clips[0], Is.Not.Null);
			Assert.That(loaded.OwnedAssets, Does.Contain(restored.Sound), "the room destroys its sound asset");
			Assert.That(loaded.OwnedAssets, Does.Contain(restored.Sound.Clips[0]));
		}

		[UnityTest]
		public IEnumerator ALightmappedRendererKeepsItsSecondUvsAndItsLightmap()
		{
			var (room, _, probeNode) = Room("Gallery");
			var wall = new GameObject("Wall");
			wall.transform.SetParent(room.transform, false);
			var mesh = new Mesh {
				name = "Wall",
				vertices = new[] { new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(0, 1, 0), new Vector3(1, 1, 0) },
				normals = new[] { Vector3.back, Vector3.back, Vector3.back, Vector3.back },
				uv = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1), new Vector2(1, 1) },
				uv2 = new[] { new Vector2(0.1f, 0.1f), new Vector2(0.4f, 0.1f), new Vector2(0.1f, 0.4f), new Vector2(0.4f, 0.4f) },
				triangles = new[] { 0, 2, 1, 1, 2, 3 },
			};
			_objects.Add(mesh);
			wall.AddComponent<MeshFilter>().sharedMesh = mesh;
			var material = new Material(Shader.Find("HDRP/Lit"));
			_objects.Add(material);
			wall.AddComponent<MeshRenderer>().sharedMaterial = material;
			var options = Options(probeNode);
			options.Environment.Lightmaps = new VpeRoomEnvironmentPayload.LightmapsData {
				Maps = { new VpeRoomEnvironmentPayload.LightmapData { Color = "lighting/lightmap-0.dds" } },
				Renderers = { new VpeRoomEnvironmentPayload.RendererData { Slot = 0, Index = 0, ScaleOffset = new[] { 0.5f, 0.5f, 0.25f, 0f } } },
			};
			options.Lighting["lighting/lightmap-0.dds"] = new VpeDdsImage(VpeDdsFormat.Bc6h, 4, 4, 1, 1, new byte[16]);
			options.LightmapRendererNodes.Add(wall.transform);
			var path = Temp(".vpr");
			PackageWriter.ForRoom(room, options).WritePackageSync(path);

			var load = Load(path);
			while (!load.IsCompleted) {
				yield return null;
			}
			var loaded = Take(load);

			var restored = loaded.Root.GetComponentsInChildren<MeshFilter>(true).Single(f => f.name == "Wall").sharedMesh;
			var uv2 = new List<Vector2>();
			restored.GetUVs(1, uv2);
			Assert.That(uv2, Has.Count.EqualTo(4), "the second UV set survives the glTF");
			Assert.That(uv2.Min(v => v.x), Is.EqualTo(0.1f).Within(1e-4f));
			Assert.That(uv2.Max(v => v.y), Is.EqualTo(0.4f).Within(1e-4f));
			Assert.That(loaded.Lightmaps, Has.Length.EqualTo(1));
			Assert.That(loaded.Lightmaps[0].lightmapColor.width, Is.EqualTo(4));
			Assert.That(loaded.LightmapBindings, Has.Count.EqualTo(1));
			Assert.That(loaded.LightmapBindings[0].Renderer.name, Is.EqualTo("Wall"));
			Assert.That(loaded.LightmapBindings[0].ScaleOffset, Is.EqualTo(new Vector4(0.5f, 0.5f, 0.25f, 0f)));
		}

		[UnityTest]
		public IEnumerator APipelinesLightmapCopyReplacesTheFilesAndIsTheRooms()
		{
			var previous = VpeRoomEnvironment.Applier;
			var adapter = new LightmapAdapter();
			VpeRoomEnvironment.Register(adapter);
			try {
				var (room, _, probeNode) = Room("Copy");
				var wall = GameObject.CreatePrimitive(PrimitiveType.Quad);
				wall.name = "Wall";
				Object.DestroyImmediate(wall.GetComponent<UnityEngine.Collider>());
				wall.transform.SetParent(room.transform, false);
				var options = Options(probeNode);
				options.Environment.Lightmaps = new VpeRoomEnvironmentPayload.LightmapsData {
					Maps = {
						new VpeRoomEnvironmentPayload.LightmapData { Color = "lighting/lightmap-0.dds" },
						new VpeRoomEnvironmentPayload.LightmapData { Color = "lighting/lightmap-0.dds" },
					},
					Renderers = { new VpeRoomEnvironmentPayload.RendererData { Slot = 0, Index = 0, ScaleOffset = new[] { 1f, 1f, 0f, 0f } } },
				};
				options.Lighting["lighting/lightmap-0.dds"] = new VpeDdsImage(VpeDdsFormat.Bc6h, 4, 4, 1, 1, new byte[16]);
				options.LightmapRendererNodes.Add(wall.transform);
				var path = Temp(".vpr");
				PackageWriter.ForRoom(room, options).WritePackageSync(path);

				var load = Load(path);
				while (!load.IsCompleted) {
					yield return null;
				}
				var loaded = Take(load);

				Assert.That(adapter.Copies, Has.Count.EqualTo(1), "a file two lightmaps name is converted once");
				Assert.That(adapter.Sources[0] == null, "the file's texture is destroyed once it is converted");
				Assert.That(loaded.Lightmaps[0].lightmapColor, Is.SameAs(adapter.Copies[0]));
				Assert.That(loaded.Lightmaps[1].lightmapColor, Is.SameAs(adapter.Copies[0]));
				Assert.That(loaded.OwnedAssets, Does.Contain(adapter.Copies[0]), "the room destroys the copy");
				Assert.That(adapter.MaxBytes[0], Is.GreaterThan(0));
			} finally {
				VpeRoomEnvironment.Register(previous);
			}
		}

		[Test]
		public void AFailingEnvironmentChangeKeepsTheRoomsAndAFailingTakeOverGivesTheScenesBack()
		{
			var previous = VpeRoomEnvironment.Applier;
			VpeRoomEnvironment.Restore();
			var applier = new FailingApplier();
			VpeRoomEnvironment.Register(applier);
			try {
				var frame = new VpeRoomEnvironmentFrame();
				applier.Fail = true;
				Assert.Throws<InvalidOperationException>(() => VpeRoomEnvironment.Apply(frame));
				Assert.That(VpeRoomEnvironment.IsApplied, Is.False);
				Assert.That(applier.Restores, Is.EqualTo(1), "a failed take-over gives the scene's environment back");

				applier.Fail = false;
				VpeRoomEnvironment.Apply(frame);
				applier.Fail = true;
				Assert.Throws<InvalidOperationException>(() => VpeRoomEnvironment.Apply(frame));
				Assert.That(VpeRoomEnvironment.IsApplied, Is.True, "the room's environment stays");
				Assert.That(applier.Restores, Is.EqualTo(1));
			} finally {
				VpeRoomEnvironment.Restore();
				VpeRoomEnvironment.Register(previous);
			}
		}

		[Test]
		public void TheGpuBytesOfATextureCountItsLayersMipsAndSamples()
		{
			var plain = new Texture2D(8, 8, TextureFormat.RGBA32, false);
			var mipped = new Texture2D(8, 8, TextureFormat.RGBA32, true);
			var cube = new Cubemap(4, TextureFormat.RGBA32, false);
			var volume = new Texture3D(4, 4, 4, TextureFormat.RGBA32, true);
			var msaa = new RenderTexture(new RenderTextureDescriptor(4, 4, RenderTextureFormat.ARGB32, 0) { msaaSamples = 4 });
			_objects.AddRange(new Object[] { plain, mipped, cube, volume, msaa });
			Assert.That(RuntimeRoomReader.GpuBytes(plain), Is.EqualTo(8 * 8 * 4));
			Assert.That(RuntimeRoomReader.GpuBytes(mipped), Is.EqualTo((64 + 16 + 4 + 1) * 4));
			Assert.That(RuntimeRoomReader.GpuBytes(cube), Is.EqualTo(6 * 4 * 4 * 4));
			Assert.That(RuntimeRoomReader.GpuBytes(volume), Is.EqualTo((4 * 4 * 4 + 2 * 2 * 2 + 1) * 4));
			Assert.That(RuntimeRoomReader.GpuBytes(msaa), Is.EqualTo(4 * 4 * 4 * 4));
		}

		private sealed class LightmapAdapter : IVpeRoomEnvironmentApplier, IVpeRoomLightmapAdapter
		{
			public readonly List<Texture2D> Sources = new();
			public readonly List<Texture2D> Copies = new();
			public readonly List<long> MaxBytes = new();

			public Texture2D AdaptLightmap(Texture2D lightmap, long maxBytes)
			{
				Sources.Add(lightmap);
				MaxBytes.Add(maxBytes);
				var copy = new Texture2D(lightmap.width, lightmap.height, TextureFormat.RGBAHalf, false, true) { name = lightmap.name + " (copy)" };
				Copies.Add(copy);
				return copy;
			}

			public void Apply(VpeRoomEnvironmentFrame frame) { }

			public void Restore() { }

			public ReflectionProbe AddReflectionProbe(Transform node, in VpeRoomReflectionProbe spec) => VpeRoomEnvironment.AddBuiltInProbe(node, spec);
		}

		private sealed class FailingApplier : IVpeRoomEnvironmentApplier
		{
			public bool Fail;
			public int Restores;

			public void Apply(VpeRoomEnvironmentFrame frame)
			{
				if (Fail) {
					throw new InvalidOperationException("no");
				}
			}

			public void Restore() => Restores++;

			public ReflectionProbe AddReflectionProbe(Transform node, in VpeRoomReflectionProbe spec) => null;
		}

		[Test]
		public void TheGlbPreflightReadsImageSizesAndRefusesOutsideData()
		{
			var png = PngHeader(4, 4);
			var small = Glb("{\"asset\":{\"version\":\"2.0\"},\"buffers\":[{\"byteLength\":24}],\"bufferViews\":[{\"buffer\":0,\"byteLength\":24}],\"images\":[{\"bufferView\":0,\"mimeType\":\"image/png\"}]}", png);
			Assert.That(VpeGlbPreflight.CheckImages(small, 1L << 30, "room"), Is.EqualTo((16L + 4 + 1) * 4), "with its mips");
			var strip = Glb("{\"asset\":{\"version\":\"2.0\"},\"buffers\":[{\"byteLength\":24}],\"bufferViews\":[{\"buffer\":0,\"byteLength\":24}],\"images\":[{\"bufferView\":0}]}", PngHeader(1024, 1));
			Assert.That(VpeGlbPreflight.CheckImages(strip, 1L << 30, "room"), Is.EqualTo(2047L * 4), "a strip's mips take as much as the strip");

			var huge = Glb("{\"asset\":{\"version\":\"2.0\"},\"buffers\":[{\"byteLength\":24}],\"bufferViews\":[{\"buffer\":0,\"byteLength\":24}],\"images\":[{\"bufferView\":0},{\"bufferView\":0}]}", PngHeader(16384, 16384));
			Assert.Throws<InvalidPackageException>(() => VpeGlbPreflight.CheckImages(huge, 1L << 30, "room"), "two unused 16k images decode to more than 1 GiB");

			var outside = Glb("{\"asset\":{\"version\":\"2.0\"},\"images\":[{\"uri\":\"data:image/png;base64,AAAA\"}]}", null);
			Assert.Throws<InvalidPackageException>(() => VpeGlbPreflight.CheckImages(outside, 1L << 30, "room"));
			var buffer = Glb("{\"asset\":{\"version\":\"2.0\"},\"buffers\":[{\"uri\":\"http://example.invalid/b.bin\",\"byteLength\":4}]}", null);
			Assert.Throws<InvalidPackageException>(() => VpeGlbPreflight.CheckImages(buffer, 1L << 30, "room"));
			var wrapping = Glb("{\"asset\":{\"version\":\"2.0\"},\"buffers\":[{\"byteLength\":24}],\"bufferViews\":[{\"buffer\":0,\"byteOffset\":9223372034707292160,\"byteLength\":4294967320}],\"images\":[{\"bufferView\":0}]}", png);
			Assert.Throws<InvalidPackageException>(() => VpeGlbPreflight.CheckImages(wrapping, 1L << 30, "room"), "a view whose end wraps around");
			// one 4x4 image: two samplers that say the same, one that doesn't, and a texture of the same again
			var sampled = Glb("{\"asset\":{\"version\":\"2.0\"},\"buffers\":[{\"byteLength\":24}],\"bufferViews\":[{\"buffer\":0,\"byteLength\":24}],\"images\":[{\"bufferView\":0}],"
				+ "\"samplers\":[{\"wrapS\":10497,\"minFilter\":9729,\"magFilter\":9729},{},{\"wrapS\":33071}],\"textures\":[{\"source\":0,\"sampler\":0},{\"source\":0,\"sampler\":1},{\"source\":0,\"sampler\":2},{\"source\":0,\"sampler\":2}]}", png);
			Assert.That(VpeGlbPreflight.CheckImages(sampled, 1L << 30, "room"), Is.EqualTo(2 * (16L + 4 + 1) * 4), "a texture for each way it's sampled");
			var outOfRange = Glb("{\"asset\":{\"version\":\"2.0\"},\"buffers\":[{\"byteLength\":24}],\"bufferViews\":[{\"buffer\":0,\"byteOffset\":99999999999999999999,\"byteLength\":24}],\"images\":[{\"bufferView\":0}]}", png);
			Assert.Throws<InvalidPackageException>(() => VpeGlbPreflight.CheckImages(outOfRange, 1L << 30, "room"), "an offset no integer holds");
		}

		[TestCase("{")]
		[TestCase("{\"version\":1,\"spots\":42,\"sky\":5}")]
		public void MalformedRoomFilesAreInvalidPackages(string json)
		{
			var bytes = System.Text.Encoding.UTF8.GetBytes(json);
			Assert.Throws<InvalidPackageException>(() => VpeRoomDescriptor.Read(bytes));
			Assert.Throws<InvalidPackageException>(() => VpeRoomEnvironmentPayload.Read(bytes));
		}

		[Test]
		public void AnEnvironmentsColoursAreNumbers()
		{
			var odd = new PackableColor(float.NaN, 0f, 0f, 1f);
			var bright = new PackableColor(40f, 40f, 40f, 1f);
			VpeRoomEnvironmentPayload Sky(string kind, PackableColor color) => new() {
				Sky = new VpeRoomEnvironmentPayload.SkyData { Kind = kind, Color = color, Top = color, Horizon = color, Bottom = color },
			};
			foreach (var kind in new[] { VpeRoomEnvironmentPayload.SkyKinds.Color, VpeRoomEnvironmentPayload.SkyKinds.Gradient }) {
				Assert.That(Sky(kind, odd).Validate(), Is.Not.Null, kind);
				Assert.That(Sky(kind, bright).Validate(), Is.Null, kind);
			}
			Assert.That(new VpeRoomEnvironmentPayload { Fog = new VpeRoomEnvironmentPayload.FogData { Enabled = true, Color = odd } }.Validate(), Is.Not.Null);
		}

		[Test]
		public void ARoomWithoutASceneIsNotEmbedded()
		{
			var (room, _, _) = Room("Cellar");
			var whole = Temp(".vpr");
			PackageWriter.ForRoom(room).WritePackageSync(whole);
			// the same package, its integrity entries included, only without the scene
			var broken = Temp(".vpr");
			using (var from = PackageApi.StorageManager.OpenStorage(whole))
			using (var to = PackageApi.StorageManager.CreateStorage(broken)) {
				VpePackageManifestIo.Write(to, VpePackageManifestIo.TryRead(from));
				CopyWithoutScene(from.GetFolder(VpePackageKinds.RoomFolder), to.AddFolder(VpePackageKinds.RoomFolder));
			}
			Assert.That(RuntimeRoomReader.ReadDescriptor(broken), Is.Not.Null);
			using (var target = PackageApi.StorageManager.CreateStorage(Temp(".vpe"))) {
				Assert.Throws<InvalidPackageException>(() => VpeRoomEmbedding.Embed(broken, target));
			}

			static void CopyWithoutScene(IPackageFolder from, IPackageFolder to)
			{
				from.VisitFiles(file => {
					if (file.Name != RuntimeRoomReader.SceneFile) {
						to.AddFile(file.Name).SetData(file.GetData());
					}
				});
				from.VisitFolders(folder => CopyWithoutScene(folder, to.AddFolder(folder.Name)));
			}
		}

		[Test]
		public void ARoomWithoutASceneIsRefused()
		{
			var path = Temp(".vpr");
			using (var storage = PackageApi.StorageManager.CreateStorage(path)) {
				storage.AddFolder(VpePackageKinds.RoomFolder).AddFile("other.json").SetData(new byte[] { 1 });
			}
			using (var storage = PackageApi.StorageManager.OpenStorage(path)) {
				Assert.Throws<InvalidPackageException>(() => RuntimeRoomReader.CheckEntries(storage, VpePackageKinds.RoomFolder));
			}
		}

		[UnityTest]
		public IEnumerator ARoomExportedWithoutOptionsKeepsItsColoursAndFog()
		{
			var (room, _, _) = Room("Patio");
			var environment = room.AddComponent<RoomEnvironmentComponent>();
			environment.Sky = RoomSkyMode.Color;
			environment.SkyColor = new Color(0.2f, 0.4f, 0.6f);
			environment.Fog = true;
			environment.FogStart = 3f;
			var path = Temp(".vpr");
			PackageWriter.ForRoom(room).WritePackageSync(path);

			var task = Load(path);
			while (!task.IsCompleted) {
				yield return null;
			}
			var loaded = Take(task);
			Assert.That(loaded.Environment, Is.Not.Null);
			Assert.That(loaded.Environment.Sky.Cubemap, Is.Not.Null, "the colour's sky");
			PackableColor color;
			using (var storage = PackageApi.StorageManager.OpenStorage(path)) {
				var meta = storage.GetFolder(VpePackageKinds.RoomFolder).GetFolder(PackageApi.MetaFolder);
				Assert.That(meta.TryGetFile(RuntimeRoomReader.EnvironmentFile, out var file, PackageApi.Packer.FileExtension), Is.True);
				color = VpeRoomEnvironmentPayload.Read(file.GetData()).Sky.Color;
			}
			Assert.That((color.R, color.G, color.B), Is.EqualTo((0.2f, 0.4f, 0.6f)));
			Assert.That(loaded.Environment.Fog.Enabled, Is.True);
			Assert.That(loaded.Environment.Fog.Start, Is.EqualTo(3f));

			environment.Sky = RoomSkyMode.SpotCapture;
			Assert.That(ExportError(() => PackageWriter.ForRoom(room).WritePackageSync(Temp(".vpr"))), Is.InstanceOf<InvalidOperationException>(), "its image isn't there");
		}

		// a PNG signature and IHDR, enough for a header read
		private static byte[] PngHeader(int width, int height)
		{
			var b = new byte[24];
			new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52 }.CopyTo(b, 0);
			b[16] = (byte)(width >> 24); b[17] = (byte)(width >> 16); b[18] = (byte)(width >> 8); b[19] = (byte)width;
			b[20] = (byte)(height >> 24); b[21] = (byte)(height >> 16); b[22] = (byte)(height >> 8); b[23] = (byte)height;
			return b;
		}

		private static byte[] Glb(string json, byte[] bin)
		{
			var jsonBytes = System.Text.Encoding.UTF8.GetBytes(json);
			var jsonLength = (jsonBytes.Length + 3) & ~3;
			var binLength = bin == null ? 0 : (bin.Length + 3) & ~3;
			using var stream = new MemoryStream();
			using var writer = new BinaryWriter(stream);
			writer.Write(0x46546C67u);
			writer.Write(2u);
			writer.Write((uint)(12 + 8 + jsonLength + (bin == null ? 0 : 8 + binLength)));
			writer.Write((uint)jsonLength);
			writer.Write(0x4E4F534Au);
			writer.Write(jsonBytes);
			for (var i = jsonBytes.Length; i < jsonLength; i++) {
				writer.Write((byte)0x20);
			}
			if (bin != null) {
				writer.Write((uint)binLength);
				writer.Write(0x004E4942u);
				writer.Write(bin);
				for (var i = bin.Length; i < binLength; i++) {
					writer.Write((byte)0);
				}
			}
			writer.Flush();
			return stream.ToArray();
		}

		[Test]
		public void AnUnboundProbeIsRefusedOnExport()
		{
			var (room, _, _) = Room("Attic");
			var outside = new GameObject("Elsewhere");
			_objects.Add(outside);
			var path = Temp(".vpr");

			var e = ExportError(() => PackageWriter.ForRoom(room, Options(outside.transform)).WritePackageSync(path));
			Assert.That(e, Is.InstanceOf<InvalidOperationException>());
			Assert.That(e.Message, Does.Contain("Elsewhere"));
		}

		private (GameObject Room, GameObject Spot, Transform ProbeNode) Room(string title)
		{
			var room = new GameObject(title);
			_objects.Add(room);
			var component = room.AddComponent<RoomComponent>();
			component.Title = title;
			component.EnsureId();
			var spot = new GameObject("Front Spot");
			spot.transform.SetParent(room.transform, false);
			spot.transform.localPosition = new Vector3(1.5f, 0f, -2f);
			var spotComponent = spot.AddComponent<RoomTableSpotComponent>();
			spotComponent.SpotId = "front";
			spotComponent.Label = "Front";
			spotComponent.Primary = true;
			var probe = new GameObject("Probe Point");
			probe.transform.SetParent(room.transform, false);
			probe.transform.localPosition = new Vector3(0f, 1.2f, 0f);
			return (room, spot, probe.transform);
		}

		private static RoomExportOptions Options(Transform probeNode)
		{
			var options = new RoomExportOptions {
				Environment = new VpeRoomEnvironmentPayload {
					Sky = new VpeRoomEnvironmentPayload.SkyData {
						Kind = VpeRoomEnvironmentPayload.SkyKinds.Cubemap,
						Cubemap = "lighting/sky.dds",
						IntensityEv = 2f,
						Rotation = 90f,
					},
					Fog = new VpeRoomEnvironmentPayload.FogData {
						Enabled = true,
						Color = new PackableColor(0.5f, 0.5f, 0.6f, 1f),
						Start = 5f,
						End = 30f,
					},
					ReflectionProbes = {
						new VpeRoomEnvironmentPayload.ProbeData {
							Cubemap = "lighting/probe-0.dds",
							Size = new PackableFloat3(4f, 3f, 5f),
							BoxProjection = true,
						},
					},
				},
			};
			options.Lighting["lighting/sky.dds"] = Cube(4);
			options.Lighting["lighting/probe-0.dds"] = Cube(8);
			options.ProbeNodes.Add(probeNode);
			return options;
		}

		private static RoomExportOptions WithBackdrop(RoomExportOptions options)
		{
			options.Environment.Backdrop = new VpeRoomEnvironmentPayload.BackdropData {
				Cubemap = "lighting/backdrop.dds",
				IntensityEv = 7.5f,
				Rotation = -58f,
			};
			options.Lighting["lighting/backdrop.dds"] = Cube(16);
			return options;
		}

		// a BC6H cubemap of the given size with all its mips, every block zero (black)
		private static VpeDdsImage Cube(int size)
		{
			var mips = 1;
			long bytes = 0;
			for (var s = size; ; s /= 2, mips++) {
				bytes += (long)((s + 3) / 4) * ((s + 3) / 4) * 16;
				if (s == 1) {
					break;
				}
			}
			return new VpeDdsImage(VpeDdsFormat.Bc6h, size, size, mips, 6, new byte[bytes * 6]);
		}

		private Task<VpeLoadedRoom> Load(string path) => new RuntimeRoomReader(path).LoadAsync(null);

		// a finished load's room, destroyed after the test
		private VpeLoadedRoom Take(Task<VpeLoadedRoom> task)
		{
			if (task.IsFaulted) {
				throw task.Exception!.GetBaseException();
			}
			_rooms.Add(task.Result);
			return task.Result;
		}

		// what the export threw, unwrapped from the synchronous runner's AggregateException; null when it didn't
		private static Exception ExportError(Action export)
		{
			try {
				export();
				return null;
			} catch (AggregateException e) {
				return e.GetBaseException();
			} catch (Exception e) {
				return e;
			}
		}

		// the table's scene read the way a room's is, with the room allowlist
		private async Task ReadAsRoomScene(string path)
		{
			using var storage = PackageApi.StorageManager.OpenStorage(path);
			var folder = storage.GetFolder(PackageApi.TableFolder);
			var manifest = VpePackageManifestIo.TryRead(storage);
			var scene = new PackageSceneImporter(path, folder, PackageApi.SceneFile, manifest.RootNodeId, "room", RuntimeRoomReader.IsAllowed);
			var root = await scene.ImportModelsAsync(null, null, default);
			_objects.Add(root);
			scene.BuildRefs();
			await scene.RestoreItemsAsync(PackagedItems.Read(folder), null, default);
		}

		// the room's entries and their SHA-256, by their path below room/
		private static Dictionary<string, string> RoomEntries(string path)
		{
			using var storage = PackageApi.StorageManager.OpenStorage(path);
			var prefix = VpePackageKinds.RoomFolder + "/";
			return VpeIntegrity.ReadManifest(storage).Entries
				.Where(entry => entry.Path.StartsWith(prefix, StringComparison.Ordinal))
				.ToDictionary(entry => entry.Path.Substring(prefix.Length), entry => entry.Sha256);
		}

		private string Temp(string extension)
		{
			var path = Path.Combine(Path.GetTempPath(), $"vpe-room-{Guid.NewGuid():N}{extension}");
			_files.Add(path);
			return path;
		}
	}
}
