// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using VisualPinball.Engine.Game.Engines;
using ColorChannel = VisualPinball.Engine.Math.ColorChannel;
using Object = UnityEngine.Object;

namespace VisualPinball.Unity.Test
{
	public class InsertLightPerformanceTests
	{
		private readonly List<Object> _cleanup = new();

		private T Track<T>(T obj) where T : Object
		{
			if (obj != null) {
				_cleanup.Add(obj);
			}
			return obj;
		}

		[TearDown]
		public void CleanUpEditModeAssets()
		{
			if (!Application.isPlaying) {
				DestroyTrackedObjects();
			}
		}

		[UnityTearDown]
		public IEnumerator LeavePlayModeAndCleanUpAfterEachTest()
		{
			DestroyTrackedObjects();
			if (Application.isPlaying) {
				yield return new ExitPlayMode();
			}
			DestroyTrackedObjects();
		}

		private static EnterPlayMode EnterPlayModeWithCurrentSettings()
		{
			var expectDomainReload = !EditorSettings.enterPlayModeOptionsEnabled
				|| (EditorSettings.enterPlayModeOptions & EnterPlayModeOptions.DisableDomainReload) == 0;
			return new EnterPlayMode(expectDomainReload);
		}

		private void DestroyTrackedObjects()
		{
			for (var i = _cleanup.Count - 1; i >= 0; i--) {
				var obj = _cleanup[i];
				if (obj != null) {
					Object.DestroyImmediate(obj);
				}
			}
			_cleanup.Clear();
		}

		[UnityTest]
		public IEnumerator SteadyAndOff120InsertsPerformZeroWritesAndZeroAllocationsPerFrame()
		{
			Assert.That(Application.isPlaying, Is.False);
			yield return EnterPlayModeWithCurrentSettings();
			Assert.That(Application.isPlaying, Is.True);

			try {
				var bodyShader = Shader.Find("Pinball/Insert Hybrid");
				var coverShader = Shader.Find("Pinball/Insert Cover");
				if (bodyShader == null || coverShader == null) {
					Assert.Ignore("Requires the insert hybrid and cover shaders.");
				}

				var bodyMat = Track(new Material(bodyShader) { name = "Shared Insert Body" });
			bodyMat.SetFloat("_InsertLuminosity", 5f);
			bodyMat.SetFloat("_InsertLampLevel", 1f);
			bodyMat.SetColor("_EmissiveColor", Color.white * 5f);
			var coverMat = Track(new Material(coverShader) { name = "Shared Insert Cover" });
			coverMat.SetFloat("_InsertLampTint", 0f);
			var playfieldNormal = Track(new Texture2D(4, 4, TextureFormat.RGBA32, false));
			var playfieldMat = Track(new Material(bodyShader) { name = "Mock Playfield" });
			playfieldMat.SetTexture("_NormalMap", playfieldNormal);
			var playfieldMesh = Track(CreatePlanarPlayfieldMesh());

			var root = Track(new GameObject("Insert Perf 120 Table"));
			root.SetActive(false);
			var clonedMaterials = new List<Material>();
			var renderers = new List<MeshRenderer>(120);

			var table = root.AddComponent<TableComponent>();
			root.AddComponent<TestLampGamelogicEngine>();
			var player = root.AddComponent<Player>();

			// Planar playfield assembled before Player activates.
			var pfGo = new GameObject("Playfield");
			pfGo.transform.SetParent(root.transform, false);
			pfGo.AddComponent<PlayfieldComponent>();
			pfGo.AddComponent<MeshFilter>().sharedMesh = playfieldMesh;
			var pfRenderer = pfGo.AddComponent<MeshRenderer>();
			pfRenderer.sharedMaterial = playfieldMat;

			for (var i = 0; i < 120; i++) {
				var parent = root.transform;
				if (i % 4 == 1) {
					var lightParent = new GameObject($"ParentLight_{i}");
					lightParent.transform.SetParent(root.transform, false);
					lightParent.AddComponent<LightComponent>();
					parent = lightParent.transform;
				}

				var go = new GameObject($"Insert_{i}");
				go.transform.SetParent(parent, false);
				go.transform.localPosition = new Vector3((i % 12) * 0.05f - 0.3f, 0f, (i / 12) * 0.05f - 0.25f);
				var insert = go.AddComponent<InsertComponent>();
				var mr = go.GetComponent<MeshRenderer>();
				mr.sharedMaterial = bodyMat;
				if (i % 2 == 0) {
					insert.SetCoverMaterial(coverMat);
					insert.UsePlayfieldNormals = i % 4 == 0;
				}
				if (i % 5 == 0) {
					insert.UseImportedMesh(true);
				}
				var control = go.AddComponent<InsertLightComponent>();
				control.State = i % 3 == 0 ? LampStatus.On : LampStatus.Off;
				control.TintWithLamp = i % 2 == 0;
				control.LampTint = 0.5f;

				if (i % 3 != 2) {
					var spillGo = new GameObject("Spill");
					spillGo.transform.SetParent(go.transform, false);
					var spill = spillGo.AddComponent<Light>();
					RenderPipeline.Current.LightConverter.UpdateLight(spill, new VisualPinball.Engine.VPT.Light.LightData(), true);
					control.SpillLight = spill;
					control.SpillLumens = 1.5f;
				}

				if (i % 4 != 1) {
					table.MappingConfig.Lamps.Add(new LampMapping {
						Id = $"l{i}",
						Source = LampSource.Lamp,
						Device = control,
						DeviceItem = LightComponent.LampIdDefault,
						Type = LampType.SingleOnOff,
					});
				}
				renderers.Add(mr);
			}

			// Activate entire hierarchy once so Player.Awake/Start and LightComponent.Awake see all children.
			root.SetActive(true);
			yield return null;
			yield return null;

			Assert.That(player, Is.Not.Null);

			// Collect all runtime material clones and verify zero MPBs on every insert renderer.
			foreach (var mr in renderers) {
				Assert.That(mr.HasPropertyBlock(), Is.False, $"Renderer {mr.name} must not have a MaterialPropertyBlock at runtime for SRP Batcher eligibility.");
				var mats = mr.sharedMaterials;
				for (var slot = 0; slot < mats.Length; slot++) {
					if (mats[slot] != null && mats[slot] != bodyMat && mats[slot] != coverMat) {
						clonedMaterials.Add(mats[slot]);
					}
				}
			}
			Assert.That(clonedMaterials.Count, Is.GreaterThanOrEqualTo(120), "Runtime inserts should own cloned material instances.");
			Assert.That(bodyMat.GetFloat("_InsertLampLevel"), Is.EqualTo(1f), "Shared body material asset must never be mutated.");
			Assert.That(coverMat.GetFloat("_InsertLampTint"), Is.EqualTo(0f), "Shared cover material asset must never be mutated.");
			Assert.That(InsertLightManager.DirtyCount, Is.Zero);
			Assert.That(InsertLightManager.ActiveFadeCount, Is.Zero);
			Assert.That(InsertLightManager.IsLateUpdateActive, Is.False);

			// Warm up, then verify 0 writes, 0 flushes, and 0 manager LateUpdates across 10 steady frames.
			InsertLightManager.ResetCounters();
			for (var frame = 0; frame < 10; frame++) {
				yield return null;
			}
			Assert.That(InsertLightManager.BodyWriteCount, Is.Zero, "Steady/off inserts must perform 0 body writes per frame.");
			Assert.That(InsertLightManager.CoverWriteCount, Is.Zero, "Steady/off inserts must perform 0 cover writes per frame.");
			Assert.That(InsertLightManager.SpillWriteCount, Is.Zero, "Steady/off inserts must perform 0 spill writes per frame.");
			Assert.That(InsertLightManager.LightConverterCallCount, Is.Zero, "Steady/off inserts must perform 0 LightConverter calls per frame.");
			Assert.That(InsertLightManager.FlushCount, Is.Zero, "Steady/off inserts must perform 0 flushes per frame.");
			Assert.That(InsertLightManager.LateUpdateCount, Is.Zero, "Manager LateUpdate must be disabled when no inserts are dirty or fading.");

			// Verify 0 B warmed-up allocations on steady-state FlushFromManager across all 120 inserts.
			var lights = new InsertLightComponent[renderers.Count];
			for (var i = 0; i < renderers.Count; i++) {
				lights[i] = renderers[i].GetComponent<InsertLightComponent>();
				lights[i].FlushFromManager();
			}
			InsertLightManager.ResetCounters();
			var beforeAlloc = GC.GetAllocatedBytesForCurrentThread();
			for (var i = 0; i < lights.Length; i++) {
				lights[i].FlushFromManager();
			}
			var afterAlloc = GC.GetAllocatedBytesForCurrentThread();
			Assert.That(afterAlloc - beforeAlloc, Is.Zero, "Warmed-up steady FlushFromManager across 120 inserts must allocate 0 bytes.");
			Assert.That(InsertLightManager.BodyWriteCount, Is.Zero, "Unchanged inserts must perform 0 body writes even when flushed.");
			Assert.That(InsertLightManager.CoverWriteCount, Is.Zero, "Unchanged inserts must perform 0 cover writes even when flushed.");
			Assert.That(InsertLightManager.SpillWriteCount, Is.Zero, "Unchanged inserts must perform 0 spill writes even when flushed.");

			Object.Destroy(root);
			yield return null;
			yield return null;
			foreach (var clone in clonedMaterials) {
				Assert.That(clone == null, Is.True, "All owned runtime material clones must be destroyed on table unload/destroy.");
			}
			} finally {
				DestroyTrackedObjects();
			}

			yield return new ExitPlayMode();
			Assert.That(Application.isPlaying, Is.False);
		}

		[UnityTest]
		public IEnumerator DirectBulbRgbMultiBulbAndFadeInvalidateAndSettleCleanly()
		{
			Assert.That(Application.isPlaying, Is.False);
			yield return EnterPlayModeWithCurrentSettings();
			Assert.That(Application.isPlaying, Is.True);

			try {
				var bodyShader = Shader.Find("Pinball/Insert Hybrid");
				var coverShader = Shader.Find("Pinball/Insert Cover");
				if (bodyShader == null || coverShader == null) {
					Assert.Ignore("Requires the insert hybrid and cover shaders.");
				}

				var bodyMat = Track(new Material(bodyShader) { name = "RGB Body Source" });
			bodyMat.SetFloat("_InsertLuminosity", 10f);
			bodyMat.SetVector("_OpticalLamp", new Vector4(0f, -0.01f, 0f, 0.008f));
			bodyMat.SetVector("_OpticalLampB", new Vector4(0.01f, -0.01f, 0f, 0.008f));
			var coverMat = Track(new Material(coverShader) { name = "RGB Cover Source" });
			var root = Track(new GameObject("RGB Fade Test"));
			root.SetActive(false);

			var table = root.AddComponent<TableComponent>();
			root.AddComponent<TestLampGamelogicEngine>();
			var player = root.AddComponent<Player>();
			var pfGo = new GameObject("Playfield");
			pfGo.transform.SetParent(root.transform, false);
			pfGo.AddComponent<PlayfieldComponent>();

			var go = new GameObject("Insert");
			go.transform.SetParent(root.transform, false);
			var insert = go.AddComponent<InsertComponent>();
			var mr = go.GetComponent<MeshRenderer>();
			mr.sharedMaterial = bodyMat;
			insert.SetCoverMaterial(coverMat);

			var control = go.AddComponent<InsertLightComponent>();
			control.TintWithLamp = true;
			control.LampTint = 0.75f;
			control.SpillLumens = 2f;
			var spillGo = new GameObject("Spill");
			spillGo.transform.SetParent(go.transform, false);
			var spill = spillGo.AddComponent<Light>();
			RenderPipeline.Current.LightConverter.UpdateLight(spill, new VisualPinball.Engine.VPT.Light.LightData(), true);
			control.SpillLight = spill;

			table.MappingConfig.Lamps.Add(new LampMapping { Id = "60", Source = LampSource.Lamp, Device = control, DeviceItem = LightComponent.LampIdDefault, Type = LampType.RgbMulti, Channel = ColorChannel.Red });
			table.MappingConfig.Lamps.Add(new LampMapping { Id = "61", Source = LampSource.Lamp, Device = control, DeviceItem = LightComponent.LampIdDefault, Type = LampType.RgbMulti, Channel = ColorChannel.Green });
			table.MappingConfig.Lamps.Add(new LampMapping { Id = "62", Source = LampSource.Lamp, Device = control, DeviceItem = LightComponent.LampIdDefault, Type = LampType.RgbMulti, Channel = ColorChannel.Blue });
			table.MappingConfig.Lamps.Add(new LampMapping { Id = "63", Source = LampSource.Lamp, Device = control, DeviceItem = LightComponent.LampIdDefault, Type = LampType.RgbMulti, Channel = ColorChannel.Alpha });
			table.MappingConfig.Lamps.Add(new LampMapping { Id = "70", Source = LampSource.Lamp, Device = control, DeviceItem = "bulb_2", Type = LampType.SingleOnOff });

			root.SetActive(true);
			yield return null;
			yield return null;

			Assert.That(mr.HasPropertyBlock(), Is.False);
			var runtimeBody = mr.sharedMaterials[0];
			var runtimeCover = mr.sharedMaterials[1];
			Assert.That(runtimeBody, Is.Not.SameAs(bodyMat));
			Assert.That(runtimeCover, Is.Not.SameAs(coverMat));

			// Same-frame RGBA updates coalesce into a single body + cover + spill write.
			InsertLightManager.ResetCounters();
			player.SetLamp("60", 255f);
			player.SetLamp("61", 128f);
			player.SetLamp("62", 64f);
			player.SetLamp("63", 255f);
			yield return null;

			Assert.That(InsertLightManager.BodyWriteCount, Is.EqualTo(1), "Same-frame R+G+B+A events must coalesce into 1 body write.");
			Assert.That(InsertLightManager.CoverWriteCount, Is.EqualTo(1), "Same-frame R+G+B+A events must coalesce into 1 cover write.");
			Assert.That(InsertLightManager.SpillWriteCount, Is.EqualTo(1), "Same-frame R+G+B+A events must coalesce into 1 spill write.");
			Assert.That(runtimeBody.GetFloat("_InsertLampLevel"), Is.EqualTo(1f).Within(1e-4f));
			Assert.That(runtimeCover.GetFloat("_InsertLampLevel"), Is.EqualTo(1f).Within(1e-4f));
			Assert.That(runtimeCover.GetFloat("_InsertLampTint"), Is.EqualTo(0.75f).Within(1e-4f));
			Assert.That(spill.enabled, Is.True);
			Assert.That(mr.HasPropertyBlock(), Is.False);

			// Next steady frame must do 0 writes.
			InsertLightManager.ResetCounters();
			yield return null;
			Assert.That(InsertLightManager.BodyWriteCount, Is.Zero);
			Assert.That(InsertLightManager.CoverWriteCount, Is.Zero);
			Assert.That(InsertLightManager.SpillWriteCount, Is.Zero);

			// Multi-bulb update invalidates properly.
			player.SetLamp("70", 1f);
			yield return null;
			Assert.That(runtimeBody.GetVector("_InsertLampColorB").w, Is.EqualTo(1f).Within(1e-4f));
			Assert.That(runtimeCover.GetVector("_InsertLampColorB").w, Is.EqualTo(1f).Within(1e-4f));

			// Table InsertBrightness & BrightnessOverride invalidate immediately.
			table.InsertBrightness = 0.5f;
			yield return null;
			Assert.That(runtimeBody.GetFloat("_InsertLampOutput"), Is.EqualTo(0.5f).Within(1e-4f));
			control.BrightnessOverride = 0.25f;
			yield return null;
			Assert.That(runtimeBody.GetFloat("_InsertLampOutput"), Is.EqualTo(0.25f).Within(1e-4f));
			control.BrightnessOverride = null;
			yield return null;
			Assert.That(runtimeBody.GetFloat("_InsertLampOutput"), Is.EqualTo(0.5f).Within(1e-4f));

			// Fade down starts on first dirty flush, runs until settled, and then stops manager LateUpdate.
			control.FadeSpeedDown = 0.15f;
			control.FadeSpeedUp = 0.15f;
			player.SetLamp("63", 0f);
			player.SetLamp("70", 0f);
			yield return null;
			Assert.That(InsertLightManager.ActiveFadeCount, Is.EqualTo(1), "Fade down must register in ActiveFadeCount on flush.");
			Assert.That(runtimeBody.GetFloat("_InsertLampLevel"), Is.LessThan(1f), "Fade down must begin decreasing level on first frame.");

			var deadline = Time.time + 2f;
			while (InsertLightManager.ActiveFadeCount > 0 && Time.time < deadline) {
				yield return null;
			}
			Assert.That(InsertLightManager.ActiveFadeCount, Is.Zero, "Fade down must finish and unregister from active fades.");
			Assert.That(runtimeBody.GetFloat("_InsertLampLevel"), Is.Zero.Within(1e-4f));
			Assert.That(runtimeBody.GetVector("_InsertLampColorB").w, Is.Zero.Within(1e-4f));
			Assert.That(spill.enabled, Is.False);

			// Fade up starts and settles back to 1.
			player.SetLamp("63", 255f);
			yield return null;
			Assert.That(InsertLightManager.ActiveFadeCount, Is.EqualTo(1), "Fade up must register in ActiveFadeCount on flush.");
			deadline = Time.time + 2f;
			while (InsertLightManager.ActiveFadeCount > 0 && Time.time < deadline) {
				yield return null;
			}
			Assert.That(InsertLightManager.ActiveFadeCount, Is.Zero);
			Assert.That(runtimeBody.GetFloat("_InsertLampLevel"), Is.EqualTo(1f).Within(1e-4f));

			InsertLightManager.ResetCounters();
			yield return null;
			yield return null;
			Assert.That(InsertLightManager.BodyWriteCount, Is.Zero);
			Assert.That(InsertLightManager.SpillWriteCount, Is.Zero);
			Assert.That(InsertLightManager.IsLateUpdateActive, Is.False);

			Object.Destroy(root);
			yield return null;
			yield return null;
			Assert.That(runtimeBody == null, Is.True);
			Assert.That(runtimeCover == null, Is.True);
			} finally {
				DestroyTrackedObjects();
			}

			yield return new ExitPlayMode();
			Assert.That(Application.isPlaying, Is.False);
		}

		[UnityTest]
		public IEnumerator ParentLightComponentDrivesInsertWithoutPropertyBlocksAndInvalidatesProperly()
		{
			Assert.That(Application.isPlaying, Is.False);
			yield return EnterPlayModeWithCurrentSettings();
			Assert.That(Application.isPlaying, Is.True);

			try {
				var bodyShader = Shader.Find("Pinball/Insert Hybrid");
				var coverShader = Shader.Find("Pinball/Insert Cover");
				if (bodyShader == null || coverShader == null) {
					Assert.Ignore("Requires the insert hybrid and cover shaders.");
				}

				var bodyMat = Track(new Material(bodyShader) { name = "Parent Driven Body" });
			bodyMat.SetFloat("_InsertLuminosity", 8f);
			bodyMat.SetColor("_EmissiveColor", Color.white * 8f);
			var coverMat = Track(new Material(coverShader) { name = "Parent Driven Cover" });
			var litShader = Shader.Find("HDRP/Lit") ?? Shader.Find("Universal Render Pipeline/Lit");
			Material litBodyMat = null;
			if (litShader != null) {
				litBodyMat = Track(new Material(litShader) { name = "Ordinary Emissive Insert" });
				if (litBodyMat.HasProperty("_BaseColor")) {
					litBodyMat.SetColor("_BaseColor", Color.white);
				}
				if (litBodyMat.HasProperty("_EmissiveColor")) {
					litBodyMat.SetColor("_EmissiveColor", Color.white * 10f);
				}
				if (litBodyMat.HasProperty("_EmissionColor")) {
					litBodyMat.SetColor("_EmissionColor", Color.white);
					litBodyMat.EnableKeyword("_EMISSION");
				}
			}

			var root = Track(new GameObject("Parent Light Test"));
			root.SetActive(false);

			root.AddComponent<TableComponent>();
			root.AddComponent<TestLampGamelogicEngine>();
			root.AddComponent<Player>();
			var pfGo = new GameObject("Playfield");
			pfGo.transform.SetParent(root.transform, false);
			pfGo.AddComponent<PlayfieldComponent>();

			var lightGo = new GameObject("ParentLight");
			lightGo.transform.SetParent(root.transform, false);
			var driver = lightGo.AddComponent<LightComponent>();
			driver.FadeSpeedUp = 0f;
			driver.FadeSpeedDown = 0f;

			// Case 1: Active InsertLightComponent + InsertComponent.
			var insertGo = new GameObject("ChildInsert");
			insertGo.transform.SetParent(lightGo.transform, false);
			var insert = insertGo.AddComponent<InsertComponent>();
			var mr = insertGo.GetComponent<MeshRenderer>();
			mr.sharedMaterial = bodyMat;
			insert.SetCoverMaterial(coverMat);
			var control = insertGo.AddComponent<InsertLightComponent>();
			control.TintWithLamp = true;
			control.LampTint = 1f;
			var spillGo = new GameObject("Spill");
			spillGo.transform.SetParent(insertGo.transform, false);
			control.SpillLight = spillGo.AddComponent<Light>();
			RenderPipeline.Current.LightConverter.UpdateLight(control.SpillLight, new VisualPinball.Engine.VPT.Light.LightData(), true);

			// Case 2: Disabled InsertLightComponent + InsertComponent (parent must still drive body).
			var disabledGo = new GameObject("DisabledControlInsert");
			disabledGo.transform.SetParent(lightGo.transform, false);
			var disabledInsert = disabledGo.AddComponent<InsertComponent>();
			var disabledMr = disabledGo.GetComponent<MeshRenderer>();
			disabledMr.sharedMaterial = bodyMat;
			var disabledControl = disabledGo.AddComponent<InsertLightComponent>();
			disabledControl.enabled = false;

			// Case 3: Standalone hybrid MeshRenderer (no InsertComponent).
			var standaloneGo = new GameObject("StandaloneHybrid");
			standaloneGo.transform.SetParent(lightGo.transform, false);
			var standaloneMr = standaloneGo.AddComponent<MeshRenderer>();
			standaloneMr.sharedMaterial = bodyMat;

			// Case 4: Ordinary emissive InsertComponent (opaque, no _InsertLampLevel) must not receive MPB and must match linear fade.
			InsertComponent ordinaryInsert = null;
			InsertLightComponent ordinaryControl = null;
			MeshRenderer ordinaryMr = null;
			if (litBodyMat != null) {
				var ordinaryGo = new GameObject("OrdinaryInsert");
				ordinaryGo.transform.SetParent(lightGo.transform, false);
				ordinaryInsert = ordinaryGo.AddComponent<InsertComponent>();
				ordinaryMr = ordinaryGo.GetComponent<MeshRenderer>();
				ordinaryMr.sharedMaterial = litBodyMat;
				ordinaryControl = ordinaryGo.AddComponent<InsertLightComponent>();
				ordinaryControl.enabled = false;
			}

			// Case 5: Initially non-emissive insert that later joins parent lamp via SetBake.
			var nonEmissiveMat = Track(new Material(Shader.Find("Hidden/InternalErrorShader") ?? bodyShader) { name = "NonEmissive" });
			if (nonEmissiveMat.HasProperty("_InsertLuminosity")) {
				nonEmissiveMat.SetFloat("_InsertLuminosity", 0f);
			}
			var lateJoinGo = new GameObject("LateJoinInsert");
			lateJoinGo.transform.SetParent(lightGo.transform, false);
			var lateJoinInsert = lateJoinGo.AddComponent<InsertComponent>();
			var lateJoinMr = lateJoinGo.GetComponent<MeshRenderer>();
			lateJoinMr.sharedMaterial = nonEmissiveMat;
			lateJoinGo.AddComponent<InsertLightComponent>();

			// Case 6: Initially non-emissive insert that later swaps slot 0 directly and calls Apply().
			var rawSwapJoinGo = new GameObject("RawSwapJoinInsert");
			rawSwapJoinGo.transform.SetParent(lightGo.transform, false);
			rawSwapJoinGo.AddComponent<InsertComponent>();
			var rawSwapJoinMr = rawSwapJoinGo.GetComponent<MeshRenderer>();
			rawSwapJoinMr.sharedMaterial = nonEmissiveMat;
			var rawSwapJoinControl = rawSwapJoinGo.AddComponent<InsertLightComponent>();

			// Case 7: Never-activated standalone hybrid child must not allocate a clone while inactive.
			var neverActiveGo = new GameObject("NeverActiveStandalone");
			neverActiveGo.transform.SetParent(lightGo.transform, false);
			var neverActiveMr = neverActiveGo.AddComponent<MeshRenderer>();
			neverActiveMr.sharedMaterial = bodyMat;
			neverActiveGo.SetActive(false);

			// Second parent lamp for reparent + SetBake handoff testing.
			var lightBGo = new GameObject("ParentLightB");
			lightBGo.transform.SetParent(root.transform, false);
			var lightBSource = lightBGo.AddComponent<Light>();
			lightBSource.intensity = 1f;
			var driverB = lightBGo.AddComponent<LightComponent>();
			driverB.FadeSpeedUp = 0f;
			driverB.FadeSpeedDown = 0f;

			root.SetActive(true);
			yield return null;
			yield return null;

			Assert.That(mr.HasPropertyBlock(), Is.False, "Parent-driven insert must not use MaterialPropertyBlock.");
			Assert.That(disabledMr.HasPropertyBlock(), Is.False, "Disabled-controller insert must not use MaterialPropertyBlock.");
			Assert.That(standaloneMr.HasPropertyBlock(), Is.False, "Standalone hybrid mesh under LightComponent must not use MaterialPropertyBlock.");
			Material runtimeBodyOrdinary = null;
			if (ordinaryMr != null) {
				Assert.That(ordinaryMr.HasPropertyBlock(), Is.False, "Opaque ordinary emissive insert must not use MaterialPropertyBlock.");
				runtimeBodyOrdinary = ordinaryMr.sharedMaterial;
			}

			var runtimeBodyWithControl = mr.sharedMaterials[0];
			var runtimeBodyDisabledControl = disabledMr.sharedMaterial;
			var runtimeBodyStandalone = standaloneMr.sharedMaterial;
			Assert.That(runtimeBodyWithControl, Is.Not.SameAs(bodyMat));
			Assert.That(runtimeBodyDisabledControl, Is.Not.SameAs(bodyMat));
			Assert.That(runtimeBodyStandalone, Is.Not.SameAs(bodyMat));
			Assert.That(runtimeBodyWithControl.GetFloat("_InsertLampLevel"), Is.Zero);
			Assert.That(control.SpillLight.enabled, Is.False);

			// Drive color and intensity from parent LightComponent.
			InsertLightManager.ResetCounters();
			driver.Color = Color.cyan;
			driver.FadeTo(0.5f);
			yield return null;

			Assert.That(mr.HasPropertyBlock(), Is.False);
			Assert.That(disabledMr.HasPropertyBlock(), Is.False);
			Assert.That(standaloneMr.HasPropertyBlock(), Is.False);
			if (ordinaryMr != null && runtimeBodyOrdinary != null && runtimeBodyOrdinary.HasProperty("_BaseColor")) {
				Assert.That(ordinaryMr.HasPropertyBlock(), Is.False);
				var expectedFaded = new Color(0.5f, 0.5f, 0.5f, 0.5f);
				var baseIdx = runtimeBodyOrdinary.shader.FindPropertyIndex("_BaseColor");
				var baseFlags = baseIdx >= 0 ? runtimeBodyOrdinary.shader.GetPropertyFlags(baseIdx) : UnityEngine.Rendering.ShaderPropertyFlags.None;
				var baseAutoLinearized = baseIdx >= 0
					&& ((baseFlags & UnityEngine.Rendering.ShaderPropertyFlags.Gamma) != 0
						|| (runtimeBodyOrdinary.shader.GetPropertyType(baseIdx) == UnityEngine.Rendering.ShaderPropertyType.Color
							&& (baseFlags & UnityEngine.Rendering.ShaderPropertyFlags.HDR) == 0));
				var expectedStoredBase = !baseAutoLinearized && QualitySettings.activeColorSpace == ColorSpace.Linear ? expectedFaded.linear : expectedFaded;
				var actualBase = runtimeBodyOrdinary.GetColor("_BaseColor");
				Assert.That(actualBase.r, Is.EqualTo(expectedStoredBase.r).Within(1e-3f), "Opaque emissive insert _BaseColor must avoid double-linearization and match MPB GPU value.");
				Assert.That(actualBase.a, Is.EqualTo(0.5f).Within(1e-3f));
				if (runtimeBodyOrdinary.HasProperty("_EmissionColor") && !runtimeBodyOrdinary.HasProperty("_EmissiveColor")) {
					var emIdx = runtimeBodyOrdinary.shader.FindPropertyIndex("_EmissionColor");
					var emFlags = emIdx >= 0 ? runtimeBodyOrdinary.shader.GetPropertyFlags(emIdx) : UnityEngine.Rendering.ShaderPropertyFlags.None;
					var emAutoLinearized = emIdx >= 0
						&& ((emFlags & UnityEngine.Rendering.ShaderPropertyFlags.Gamma) != 0
							|| (runtimeBodyOrdinary.shader.GetPropertyType(emIdx) == UnityEngine.Rendering.ShaderPropertyType.Color
								&& (emFlags & UnityEngine.Rendering.ShaderPropertyFlags.HDR) == 0));
					var expectedStoredEm = !emAutoLinearized && QualitySettings.activeColorSpace == ColorSpace.Linear ? expectedFaded.linear : expectedFaded;
					var actualEmission = runtimeBodyOrdinary.GetColor("_EmissionColor");
					Assert.That(actualEmission.r, Is.EqualTo(expectedStoredEm.r).Within(1e-3f), "URP ordinary emissive insert fractional fade must match MPB GPU value.");
				}
			}
			Assert.That(runtimeBodyWithControl.GetFloat("_InsertLampLevel"), Is.EqualTo(0.5f).Within(1e-4f));
			Assert.That(runtimeBodyWithControl.GetVector("_InsertLampColor"), Is.EqualTo((Vector4)Color.cyan.linear));
			Assert.That(mr.sharedMaterials[1].GetFloat("_InsertLampLevel"), Is.EqualTo(0.5f).Within(1e-4f));
			Assert.That(control.SpillLight.enabled, Is.True);
			Assert.That(runtimeBodyDisabledControl.GetFloat("_InsertLampLevel"), Is.EqualTo(0.5f).Within(1e-4f), "Parent must still drive insert body when InsertLightComponent is disabled.");
			Assert.That(runtimeBodyStandalone.GetFloat("_InsertLampLevel"), Is.EqualTo(0.5f).Within(1e-4f));
			Assert.That(InsertLightManager.BodyWriteCount, Is.EqualTo(1), "Color + level from parent in same frame should coalesce to 1 body write.");

			// Deactivating and reactivating a disabled-controller child reapplies the steady parent's level.
			disabledGo.SetActive(false);
			yield return null;
			disabledGo.SetActive(true);
			yield return null;
			runtimeBodyDisabledControl = disabledMr.sharedMaterial;
			Assert.That(runtimeBodyDisabledControl.GetFloat("_InsertLampLevel"), Is.EqualTo(0.5f).Within(1e-4f), "Reactivated child must re-receive steady parent lamp state.");

			// Ownership handoff between insert and parent fallback clone on an ordinary emissive insert:
			// preserves explicit RGB tint across disable, updates fallback clone while inactive, unwraps SourceBodyMaterial,
			// and replays parent emission when only InsertLightComponent is enabled.
			if (ordinaryInsert != null && ordinaryControl != null && ordinaryMr != null) {
				var fractionalTint = new Color(0.25f, 0.5f, 0.75f, 1f);
				driver.Color = fractionalTint;
				yield return null;
				var emissiveProp = ordinaryMr.sharedMaterial.HasProperty("_EmissiveColor") ? "_EmissiveColor" : "_EmissionColor";
				var tintedBeforeDisable = ordinaryMr.sharedMaterial.HasProperty(emissiveProp)
					? ordinaryMr.sharedMaterial.GetColor(emissiveProp)
					: Color.black;
				if (emissiveProp == "_EmissionColor" && ordinaryMr.sharedMaterial.HasProperty("_EmissionColor")) {
					var emIdx = ordinaryMr.sharedMaterial.shader.FindPropertyIndex("_EmissionColor");
					var emFlags = emIdx >= 0 ? ordinaryMr.sharedMaterial.shader.GetPropertyFlags(emIdx) : UnityEngine.Rendering.ShaderPropertyFlags.None;
					var emAutoLinearized = emIdx >= 0
						&& ((emFlags & UnityEngine.Rendering.ShaderPropertyFlags.Gamma) != 0
							|| (ordinaryMr.sharedMaterial.shader.GetPropertyType(emIdx) == UnityEngine.Rendering.ShaderPropertyType.Color
								&& (emFlags & UnityEngine.Rendering.ShaderPropertyFlags.HDR) == 0));
					var expectedTintStored = !emAutoLinearized && QualitySettings.activeColorSpace == ColorSpace.Linear ? fractionalTint.linear : fractionalTint;
					Assert.That(tintedBeforeDisable.r, Is.EqualTo(expectedTintStored.r).Within(1e-3f), "URP fractional tint must match MPB GPU value.");
					Assert.That(tintedBeforeDisable.g, Is.EqualTo(expectedTintStored.g).Within(1e-3f));
					Assert.That(tintedBeforeDisable.b, Is.EqualTo(expectedTintStored.b).Within(1e-3f));
				}

				ordinaryInsert.enabled = false;
				yield return null;
				runtimeBodyOrdinary = ordinaryMr.sharedMaterial;
				Assert.That(runtimeBodyOrdinary, Is.Not.SameAs(litBodyMat), "Parent fallback clone should take ownership when both insert components are disabled.");
				Assert.That(ordinaryInsert.SourceBodyMaterial, Is.SameAs(litBodyMat), "SourceBodyMaterial must unwrap parent-owned fallback clone to the authored source.");
				Assert.That(ordinaryMr.HasPropertyBlock(), Is.False);
				if (runtimeBodyOrdinary.HasProperty(emissiveProp)) {
					var tintedAfterDisable = runtimeBodyOrdinary.GetColor(emissiveProp);
					Assert.That(tintedAfterDisable.r, Is.EqualTo(tintedBeforeDisable.r).Within(1e-3f), "Ownership handoff must preserve explicit parent RGB tint.");
					Assert.That(tintedAfterDisable.g, Is.EqualTo(tintedBeforeDisable.g).Within(1e-3f), "Ownership handoff must preserve explicit parent RGB tint.");
					Assert.That(tintedAfterDisable.b, Is.EqualTo(tintedBeforeDisable.b).Within(1e-3f), "Ownership handoff must preserve explicit parent RGB tint.");
				}

				// Deactivate while both insert components remain disabled; parent updates must still reach its fallback clone.
				ordinaryInsert.gameObject.SetActive(false);
				driver.FadeTo(0.8f);
				ordinaryInsert.gameObject.SetActive(true);
				yield return null;
				runtimeBodyOrdinary = ordinaryMr.sharedMaterial;
				if (runtimeBodyOrdinary.HasProperty("_BaseColor")) {
					Assert.That(runtimeBodyOrdinary.GetColor("_BaseColor").a, Is.EqualTo(0.8f).Within(1e-3f), "Parent fallback clone must stay updated across child deactivation when both insert components are disabled.");
				}

				// Enabling only InsertLightComponent on an ordinary emissive insert must replay parent's steady state onto the insert-owned clone.
				ordinaryControl.enabled = true;
				yield return null;
				runtimeBodyOrdinary = ordinaryMr.sharedMaterial;
				Assert.That(runtimeBodyOrdinary, Is.Not.SameAs(litBodyMat), "Insert-owned runtime clone must replace fallback clone when InsertLightComponent enables.");
				Assert.That(ordinaryMr.HasPropertyBlock(), Is.False);
				if (runtimeBodyOrdinary.HasProperty("_BaseColor")) {
					Assert.That(runtimeBodyOrdinary.GetColor("_BaseColor").a, Is.EqualTo(0.8f).Within(1e-3f), "Enabling only InsertLightComponent must replay steady parent state on ordinary emissive insert.");
				}
			}

			// SetBake round-trip while parent owns fallback clone and parent GameObject is inactive, plus late-join non-emissive insert.
			var bakedHybridMat = Track(new Material(bodyShader) { name = "BakedHybrid" });
			bakedHybridMat.SetFloat("_InsertLuminosity", 8f);
			bakedHybridMat.SetFloat("_InsertLampLevel", 1f);
			bakedHybridMat.SetVector("_InsertLampColor", (Vector4)Color.white);
			var bakeData = Track(ScriptableObject.CreateInstance<InsertBakeData>());
			bakeData.Material = bakedHybridMat;

			driver.Color = Color.magenta;
			driver.FadeTo(0.65f);
			yield return null;

			// Case 5: Initially non-emissive insert joins parent lamp upon SetBake and tracks subsequent fades.
			lateJoinInsert.SetBake(bakeData);
			yield return null;
			Assert.That(lateJoinMr.sharedMaterial, Is.Not.SameAs(bakedHybridMat));
			Assert.That(lateJoinMr.sharedMaterial.GetFloat("_InsertLampLevel"), Is.EqualTo(0.65f).Within(1e-4f), "Initially non-emissive insert must join parent lamp on SetBake.");
			Assert.That(lateJoinMr.sharedMaterial.GetVector("_InsertLampColor"), Is.EqualTo((Vector4)Color.magenta.linear));

			// Case 6: Raw slot swap from non-emissive to hybrid followed by Apply() must also pick up steady parent state.
			rawSwapJoinMr.sharedMaterial = bakedHybridMat;
			rawSwapJoinControl.Apply();
			Assert.That(rawSwapJoinMr.sharedMaterial, Is.Not.SameAs(bakedHybridMat));
			Assert.That(rawSwapJoinMr.sharedMaterial.GetFloat("_InsertLampLevel"), Is.EqualTo(0.65f).Within(1e-4f), "Raw slot swap followed by Apply() must sync steady parent level.");
			Assert.That(rawSwapJoinMr.sharedMaterial.GetVector("_InsertLampColor"), Is.EqualTo((Vector4)Color.magenta.linear));

			// Case 7: Never-activated standalone hybrid child never allocates a fallback clone before destroy,
			// and never-activated insert calling SetCoverMaterial never allocates a cover clone before destroy.
			Assert.That(neverActiveMr.sharedMaterial, Is.SameAs(bodyMat), "Never-activated standalone child must not allocate a fallback clone.");
			var neverActiveCoverGo = new GameObject("NeverActiveCoverInsert");
			neverActiveCoverGo.SetActive(false);
			neverActiveCoverGo.transform.SetParent(root.transform, false);
			var neverActiveInsert = neverActiveCoverGo.AddComponent<InsertComponent>();
			var neverActiveCoverMr = neverActiveCoverGo.GetComponent<MeshRenderer>();
			neverActiveCoverMr.sharedMaterial = bodyMat;
			neverActiveInsert.SetCoverMaterial(coverMat);
			var neverActiveMats = neverActiveCoverMr.sharedMaterials;
			Assert.That(neverActiveMats.Length, Is.GreaterThanOrEqualTo(2));
			Assert.That(neverActiveMats[1], Is.SameAs(coverMat), "Never-activated insert must not allocate a runtime cover clone on SetCoverMaterial.");
			Object.Destroy(neverActiveGo);
			Object.Destroy(neverActiveCoverGo);
			yield return null;

			// LightComponent.Enabled = true followed by child Apply() must preserve level 1 rather than resetting to _value.
			driver.FadeTo(0f);
			yield return null;
			driver.Enabled = true;
			yield return null;
			control.Apply();
			Assert.That(mr.sharedMaterials[0].GetFloat("_InsertLampLevel"), Is.EqualTo(1f).Within(1e-4f), "Apply() after LightComponent.Enabled = true must preserve effective parent level 1.");

			driver.FadeTo(0.35f);
			yield return null;
			Assert.That(lateJoinMr.sharedMaterial.GetFloat("_InsertLampLevel"), Is.EqualTo(0.35f).Within(1e-4f), "Late-joined insert must follow subsequent parent fades.");
			Assert.That(rawSwapJoinMr.sharedMaterial.GetFloat("_InsertLampLevel"), Is.EqualTo(0.35f).Within(1e-4f), "Raw-swapped insert must follow subsequent parent fades.");

			// Hybrid material replacement on parent-owned fallback clone preserves parent color even across level-only updates and Editor sync.
			disabledInsert.enabled = false;
			yield return null;
			var fallbackBeforeSwap = disabledMr.sharedMaterial;
			Assert.That(fallbackBeforeSwap, Is.Not.SameAs(bodyMat));
			var swappedHybridMat = Track(new Material(bodyShader) { name = "SwappedHybrid" });
			swappedHybridMat.SetFloat("_InsertLuminosity", 8f);
			swappedHybridMat.SetFloat("_InsertLampLevel", 1f);
			swappedHybridMat.SetVector("_InsertLampColor", (Vector4)Color.white);
			disabledMr.sharedMaterial = swappedHybridMat;
			driver.FadeTo(0.45f);
			yield return null;
			runtimeBodyDisabledControl = disabledMr.sharedMaterial;
			Assert.That(runtimeBodyDisabledControl, Is.Not.SameAs(swappedHybridMat));
			Assert.That(runtimeBodyDisabledControl.GetFloat("_InsertLampLevel"), Is.EqualTo(0.45f).Within(1e-4f));
			Assert.That(runtimeBodyDisabledControl.GetVector("_InsertLampColor"), Is.EqualTo((Vector4)Color.magenta.linear), "Replacing hybrid slot on parent-owned fallback clone must retain steady parent color.");

			// Runtime bulb edit while both insert components are disabled and parent owns slot 0 must edit fallback clone in place
			// without capturing the fallback clone as _sourceBodyMaterial, and must survive fallback clone recreation on reparent.
			var authoredLamp0 = swappedHybridMat.GetVector("_OpticalLamp");
			Assert.That(disabledControl.SetBulbPosition(0, new Vector3(10f, -20f, 30f)), Is.True, "SetBulbPosition must succeed on hybrid fallback clone.");
			Assert.That(disabledMr.sharedMaterial, Is.SameAs(runtimeBodyDisabledControl), "Bulb edit while disabled under parent fallback clone must edit fallback clone in place.");
			Assert.That(disabledInsert.SourceBodyMaterial, Is.SameAs(swappedHybridMat), "Bulb edit under parent fallback clone must keep SourceBodyMaterial unwrapped to real source.");

			// SetBake round-trip while parent GameObject is inactive must unwrap parent fallback clone instead of saving it in _unbakedMaterial.
			lightGo.SetActive(false);
			disabledInsert.SetBake(bakeData);
			disabledInsert.SetBake(null);
			lightGo.SetActive(true);
			yield return null;
			Assert.That(disabledInsert.SourceBodyMaterial, Is.SameAs(swappedHybridMat), "SetBake(null) after SetBake while parent was inactive must restore the live unbaked material.");
			runtimeBodyDisabledControl = disabledMr.sharedMaterial;
			Assert.That(runtimeBodyDisabledControl, Is.Not.SameAs(swappedHybridMat));

			// Reparenting from lamp A to lamp B transfers ownership, restores runtime bulb overrides on the recreated fallback clone,
			// and SetBake round-trip still restores the authored material.
			driverB.Color = Color.yellow;
			driverB.FadeTo(0.9f);
			disabledGo.transform.SetParent(lightBGo.transform, false);
			disabledInsert.SetBake(bakeData);
			disabledInsert.SetBake(null);
			yield return null;
			Assert.That(disabledInsert.SourceBodyMaterial, Is.SameAs(swappedHybridMat), "SetBake(null) after reparenting must restore the real authored material.");
			Assert.That(disabledMr.sharedMaterial.GetFloat("_InsertLampLevel"), Is.EqualTo(0.9f).Within(1e-4f), "Reparented disabled insert must adopt new parent lamp level.");
			Assert.That(disabledMr.sharedMaterial.GetVector("_InsertLampColor"), Is.EqualTo((Vector4)Color.yellow.linear));
			var reparentedPosMm = disabledControl.BulbPosition(0);
			Assert.That(reparentedPosMm.x, Is.EqualTo(10f).Within(1e-3f), "Runtime bulb position edit (mm) must survive fallback clone recreation on reparent.");
			Assert.That(reparentedPosMm.y, Is.EqualTo(-20f).Within(1e-3f));
			Assert.That(reparentedPosMm.z, Is.EqualTo(30f).Within(1e-3f));

			// Copying insert A's edited parent-owned fallback clone onto insert B (with cover) and calling Apply() on B
			// must unwrap A's source without destroying A's clone and must not copy A's bulb edits into B's body or cover.
			var cloneOwnerFallback = disabledMr.sharedMaterial;
			var copyTargetGo = new GameObject("CopyTargetInsert");
			copyTargetGo.transform.SetParent(root.transform, false);
			var copyTargetInsert = copyTargetGo.AddComponent<InsertComponent>();
			var copyTargetMr = copyTargetGo.GetComponent<MeshRenderer>();
			copyTargetMr.sharedMaterial = cloneOwnerFallback;
			copyTargetInsert.SetCoverMaterial(coverMat);
			var copyTargetControl = copyTargetGo.AddComponent<InsertLightComponent>();
			copyTargetControl.TintWithLamp = true;
			copyTargetControl.LampTint = 1f;
			copyTargetControl.Apply();
			Assert.That(cloneOwnerFallback != null, Is.True, "Applying insert B with A's fallback clone must not destroy A's fallback clone.");
			Assert.That(disabledMr.sharedMaterial, Is.SameAs(cloneOwnerFallback));
			Assert.That(copyTargetInsert.SourceBodyMaterial, Is.SameAs(swappedHybridMat), "Insert B must unwrap A's fallback clone to the real authored source.");
			Assert.That(copyTargetMr.sharedMaterials[0].GetVector("_OpticalLamp"), Is.EqualTo(authoredLamp0), "Insert B body must not inherit A's runtime bulb edits.");
			Assert.That(copyTargetMr.sharedMaterials[1].GetVector("_OpticalLamp"), Is.EqualTo(authoredLamp0), "Insert B cover must not inherit A's runtime bulb edits.");
			Object.Destroy(copyTargetGo);
			yield return null;

			// Copying an enabled insert's own runtime body clone (with bulb edits) onto insert B must unwrap to the real authored source,
			// not inherit A's bulb edits, and disabling B after destroying A must restore the live authored material.
			var insertOwnerGo = new GameObject("InsertCloneOwnerA");
			insertOwnerGo.transform.SetParent(root.transform, false);
			insertOwnerGo.AddComponent<InsertComponent>();
			var insertOwnerMr = insertOwnerGo.GetComponent<MeshRenderer>();
			insertOwnerMr.sharedMaterial = swappedHybridMat;
			var insertOwnerControl = insertOwnerGo.AddComponent<InsertLightComponent>();
			insertOwnerControl.Apply();
			Assert.That(insertOwnerControl.SetBulbPosition(0, new Vector3(15f, -25f, 35f)), Is.True);
			var insertOwnedClone = insertOwnerMr.sharedMaterial;
			Assert.That(insertOwnedClone, Is.Not.SameAs(swappedHybridMat));

			var copyFromInsertGo = new GameObject("CopyFromInsertB");
			copyFromInsertGo.transform.SetParent(root.transform, false);
			var copyFromInsertComp = copyFromInsertGo.AddComponent<InsertComponent>();
			var copyFromInsertMr = copyFromInsertGo.GetComponent<MeshRenderer>();
			copyFromInsertMr.sharedMaterial = insertOwnedClone;
			var copyFromInsertControl = copyFromInsertGo.AddComponent<InsertLightComponent>();
			copyFromInsertControl.Apply();
			Assert.That(copyFromInsertComp.SourceBodyMaterial, Is.SameAs(swappedHybridMat), "Insert B must unwrap A's insert-owned clone to the real authored source.");
			Assert.That(copyFromInsertMr.sharedMaterial.GetVector("_OpticalLamp"), Is.EqualTo(authoredLamp0), "Insert B must not inherit A's insert-owned bulb edits.");
			Object.Destroy(insertOwnerGo);
			yield return null;
			copyFromInsertControl.enabled = false;
			copyFromInsertComp.enabled = false;
			yield return null;
			Assert.That(copyFromInsertMr.sharedMaterial, Is.SameAs(swappedHybridMat), "Disabling insert B after destroying insert A must restore the live authored material.");
			Object.Destroy(copyFromInsertGo);
			yield return null;

			// Assigning insert A's edited fallback clone to a standalone child under lamp B must unwrap and clone the real authored source, not A's edits.
			standaloneGo.transform.SetParent(lightBGo.transform, false);
			standaloneMr.sharedMaterial = cloneOwnerFallback;
			driverB.FadeTo(0.8f);
			yield return null;
			Assert.That(standaloneMr.sharedMaterial, Is.Not.SameAs(cloneOwnerFallback));
			Assert.That(standaloneMr.sharedMaterial.GetVector("_OpticalLamp"), Is.EqualTo(authoredLamp0), "Parent-owned fallback path must unwrap another renderer's runtime clone before cloning.");
			Assert.That(cloneOwnerFallback != null, Is.True);
			standaloneMr.sharedMaterial = bodyMat;
			driverB.FadeTo(0.9f);
			yield return null;

			// Removing only InsertLightComponent on a surviving renderer must keep the parent's fallback clone and steady state intact.
			runtimeBodyDisabledControl = disabledMr.sharedMaterial;
			Object.Destroy(disabledControl);
			yield return null;
			Assert.That(disabledMr.sharedMaterial, Is.SameAs(runtimeBodyDisabledControl), "Destroying only InsertLightComponent must not drop parent fallback clone from surviving renderer.");
			Assert.That(disabledMr.sharedMaterial.GetFloat("_InsertLampLevel"), Is.EqualTo(0.9f).Within(1e-4f));

			// Moving a fresh enabled opaque emissive insert (with NO RuntimeMaterialCleanup hook) off an off lamp must restore
			// BOTH renderer visibility AND authored body material values; and late-registering a standalone renderer holding
			// another insert's off ordinary emissive fallback clone must unwrap before emission classification.
			if (ordinaryInsert != null && ordinaryControl != null && ordinaryMr != null && litBodyMat != null) {
				var freshOpaqueGo = new GameObject("FreshEnabledOpaqueInsert");
				freshOpaqueGo.transform.SetParent(lightGo.transform, false);
				freshOpaqueGo.AddComponent<InsertComponent>();
				var freshOpaqueMr = freshOpaqueGo.GetComponent<MeshRenderer>();
				freshOpaqueMr.sharedMaterial = litBodyMat;
				driver.ReapplyToRenderer(freshOpaqueMr, forceRefreshSource: true);
				driver.FadeTo(0f);
				yield return null;
				Assert.That(freshOpaqueGo.GetComponent<RuntimeMaterialCleanup>(), Is.Null, "Enabled insert-owned opaque insert should not have RuntimeMaterialCleanup.");
				Assert.That(freshOpaqueMr.enabled, Is.False, "Off lamp should hide enabled opaque emissive faux bulb.");
				freshOpaqueGo.transform.SetParent(root.transform, false);
				yield return null;
				Assert.That(freshOpaqueMr.enabled, Is.True, "Detaching enabled opaque emissive insert from an off lamp must restore renderer visibility.");
				if (freshOpaqueMr.sharedMaterial.HasProperty("_BaseColor") && litBodyMat.HasProperty("_BaseColor")) {
					Assert.That(freshOpaqueMr.sharedMaterial.GetColor("_BaseColor"), Is.EqualTo(litBodyMat.GetColor("_BaseColor")), "Detaching enabled opaque emissive insert must restore authored base color.");
				}
				var emissivePropFresh = litBodyMat.HasProperty("_EmissiveColor") ? "_EmissiveColor" : "_EmissionColor";
				if (freshOpaqueMr.sharedMaterial.HasProperty(emissivePropFresh)) {
					Assert.That(freshOpaqueMr.sharedMaterial.GetColor(emissivePropFresh), Is.EqualTo(litBodyMat.GetColor(emissivePropFresh)), "Detaching enabled opaque emissive insert must restore authored emission.");
				}
				// Reattach enabled ordinary insert (no InsertLightComponent), then swap slot 0 to non-emissive:
				// next lamp update must dispose the displaced insert-owned clone before filtering on emission.
				freshOpaqueGo.transform.SetParent(lightGo.transform, false);
				driver.FadeTo(0.5f);
				yield return null;
				var displacedInsertOwnedClone = freshOpaqueMr.sharedMaterial;
				Assert.That(displacedInsertOwnedClone, Is.Not.SameAs(litBodyMat));
				freshOpaqueMr.sharedMaterial = nonEmissiveMat;
				driver.FadeTo(0.75f);
				yield return null;
				Assert.That(displacedInsertOwnedClone == null, Is.True, "Swapping ordinary insert (no controller) to non-emissive must dispose displaced insert-owned clone.");
				Object.Destroy(freshOpaqueGo);
				yield return null;

				// Disabled opaque emissive insert under off lamp + both late-registered AND already-registered standalone renderers holding that off fallback clone.
				ordinaryControl.enabled = false;
				ordinaryInsert.enabled = false;
				driver.FadeTo(0f);
				yield return null;
				Assert.That(ordinaryMr.enabled, Is.False, "Off lamp should hide disabled opaque emissive faux bulb.");
				var offFallbackClone = ordinaryMr.sharedMaterial;
				var lateStandaloneGo = new GameObject("LateStandaloneFromOffFallback");
				lateStandaloneGo.transform.SetParent(lightBGo.transform, false);
				var lateStandaloneMr = lateStandaloneGo.AddComponent<MeshRenderer>();
				lateStandaloneMr.sharedMaterial = offFallbackClone;
				driverB.ReapplyToRenderer(lateStandaloneMr, forceRefreshSource: true);

				// Already-registered standalone renderer receives foreign fallback clone, then lamp B updates before donor detaches.
				var existingStandaloneGo = new GameObject("ExistingStandaloneReceivingForeignFallback");
				existingStandaloneGo.transform.SetParent(lightBGo.transform, false);
				var existingStandaloneMr = existingStandaloneGo.AddComponent<MeshRenderer>();
				existingStandaloneMr.sharedMaterial = litBodyMat;
				driverB.ReapplyToRenderer(existingStandaloneMr, forceRefreshSource: true);
				existingStandaloneMr.sharedMaterial = offFallbackClone;
				driverB.FadeTo(0.8f);
				yield return null;

				// Detach donor FIRST so donor's fallback clone is destroyed; both standalone receivers must hold live authored litBodyMat.
				ordinaryInsert.transform.SetParent(root.transform, false);
				yield return null;
				Assert.That(ordinaryMr.enabled, Is.True, "Detaching disabled opaque emissive insert from an off lamp must restore renderer visibility.");
				Assert.That(offFallbackClone == null, Is.True, "Donor's fallback clone should be destroyed upon detach.");
				Assert.That(lateStandaloneMr.sharedMaterial, Is.SameAs(litBodyMat), "Late-registered standalone renderer must rebind to the live authored source material.");
				Assert.That(existingStandaloneMr.sharedMaterial, Is.SameAs(litBodyMat), "Already-registered standalone renderer must rebind away from foreign fallback clone.");
				driverB.FadeTo(0f);
				yield return null;
				Assert.That(lateStandaloneMr.enabled, Is.False, "Late-registered standalone renderer must track lamp B fades.");
				Assert.That(existingStandaloneMr.enabled, Is.False);
				driverB.FadeTo(0.9f);
				yield return null;
				Assert.That(lateStandaloneMr.enabled, Is.True);
				Assert.That(existingStandaloneMr.enabled, Is.True);
				Object.Destroy(lateStandaloneGo);
				Object.Destroy(existingStandaloneGo);
			}

			// Enabled hybrid insert with runtime bulb edit reparented between lamps with identical color/level must keep bulb edit on body & cover,
			// and calling SetCoverMaterial with its own live cover clone must unwrap cleanly instead of assigning a destroyed cover handle.
			driver.Color = Color.yellow;
			driver.FadeTo(0.9f);
			driverB.Color = Color.yellow;
			driverB.FadeTo(0.9f);
			yield return null;
			Assert.That(control.SetBulbPosition(0, new Vector3(12f, -18f, 24f)), Is.True);
			yield return null;
			insertGo.transform.SetParent(lightBGo.transform, false);
			yield return null;
			var movedHybridPos = control.BulbPosition(0);
			Assert.That(movedHybridPos.x, Is.EqualTo(12f).Within(1e-3f), "Reparenting enabled hybrid insert must preserve runtime bulb edits on body.");
			Assert.That(movedHybridPos.y, Is.EqualTo(-18f).Within(1e-3f));
			Assert.That(movedHybridPos.z, Is.EqualTo(24f).Within(1e-3f));
			var movedCoverLamp0 = mr.sharedMaterials[1].GetVector("_OpticalLamp");
			Assert.That(movedCoverLamp0.x, Is.EqualTo(0.012f).Within(1e-4f), "Reparenting enabled hybrid insert must keep cover in sync with runtime bulb edits.");
			var currentCoverClone = mr.sharedMaterials[1];
			Assert.That(currentCoverClone, Is.Not.SameAs(coverMat));
			insert.SetCoverMaterial(currentCoverClone);
			yield return null;
			Assert.That(insert.CoverMaterial, Is.SameAs(coverMat), "SetCoverMaterial with current cover clone must unwrap to authored coverMat before destroying old clone.");
			Assert.That(mr.sharedMaterials[1] != null, Is.True, "Cover slot must hold a live material after reapplying current cover clone.");
			runtimeBodyWithControl = mr.sharedMaterials[0];

			// Reparenting a standalone child from lamp A -> unlit root -> lamp B must re-attach to lamp B.
			standaloneGo.transform.SetParent(root.transform, false);
			Assert.That(standaloneMr.sharedMaterial, Is.SameAs(bodyMat), "Moving standalone child to unlit parent must release old lamp's fallback clone.");
			standaloneGo.transform.SetParent(lightBGo.transform, false);
			yield return null;
			Assert.That(standaloneMr.sharedMaterial, Is.Not.SameAs(bodyMat), "Moving standalone child from unlit root to lamp B must acquire lamp B's fallback clone.");
			Assert.That(standaloneMr.sharedMaterial.GetFloat("_InsertLampLevel"), Is.EqualTo(0.9f).Within(1e-4f), "Standalone child moved via unlit parent must adopt lamp B level.");

			// Swapping a parent-owned fallback clone to a non-emissive material must destroy the displaced clone on next parent event (without Editor sync).
			InsertLightManager.UnregisterEditorParentLight(driverB);
			var displacedFallback = standaloneMr.sharedMaterial;
			standaloneMr.sharedMaterial = nonEmissiveMat;
			driverB.FadeTo(0.85f);
			yield return null;
			Assert.That(displacedFallback == null, Is.True, "Swapping parent fallback clone to non-emissive material must dispose the displaced clone on next parent update.");
			standaloneMr.sharedMaterial = bodyMat;
			driverB.FadeTo(0.9f);
			yield return null;

			// Editor Play Mode asset edit sync updates parent-owned fallback clone when source asset changes.
			swappedHybridMat.SetFloat("_InsertLuminosity", 14f);
			UnityEditor.EditorUtility.SetDirty(swappedHybridMat);
			driverB.SyncEditorOwnedRuntimeMaterialsIfDirty();
			Assert.That(disabledMr.sharedMaterial.GetFloat("_InsertLuminosity"), Is.EqualTo(14f).Within(1e-4f), "Editor source asset edits must sync to parent-owned fallback clones.");

			// Destroying child renderers while parent stays alive must release fallback clones via RuntimeMaterialCleanup (isolated from Editor sync).
			InsertLightManager.UnregisterEditorParentLight(driver);
			InsertLightManager.UnregisterEditorParentLight(driverB);
			runtimeBodyDisabledControl = disabledMr.sharedMaterial;
			runtimeBodyStandalone = standaloneMr.sharedMaterial;
			Object.Destroy(disabledGo);
			Object.Destroy(standaloneGo);
			yield return null;
			yield return null;
			Assert.That(runtimeBodyDisabledControl == null, Is.True, "Destroying disabled insert child must release parent-owned fallback clone without Editor sync.");
			Assert.That(runtimeBodyStandalone == null, Is.True, "Destroying standalone hybrid child must release parent-owned fallback clone without Editor sync.");

			// Steady frame after parent update does 0 writes.
			InsertLightManager.ResetCounters();
			yield return null;
			Assert.That(InsertLightManager.BodyWriteCount, Is.Zero);
			Assert.That(InsertLightManager.CoverWriteCount, Is.Zero);
			Assert.That(InsertLightManager.SpillWriteCount, Is.Zero);

			Object.Destroy(root);
			yield return null;
			yield return null;
			Assert.That(runtimeBodyWithControl == null, Is.True);
			Assert.That(runtimeBodyDisabledControl == null, Is.True);
			Assert.That(runtimeBodyStandalone == null, Is.True);
			if (runtimeBodyOrdinary != null) {
				Assert.That(runtimeBodyOrdinary == null, Is.True);
			}
			} finally {
				DestroyTrackedObjects();
			}

			yield return new ExitPlayMode();
			Assert.That(Application.isPlaying, Is.False);
		}

		[UnityTest]
		public IEnumerator RuntimeMaterialSwapsCoverProjectionThicknessAndDisableCleanUpClones()
		{
			Assert.That(Application.isPlaying, Is.False);
			yield return EnterPlayModeWithCurrentSettings();
			Assert.That(Application.isPlaying, Is.True);

			try {
				var bodyShader = Shader.Find("Pinball/Insert Hybrid");
				var coverShader = Shader.Find("Pinball/Insert Cover");
				if (bodyShader == null || coverShader == null) {
					Assert.Ignore("Requires the insert hybrid and cover shaders.");
				}

				var bodyMatA = Track(new Material(bodyShader) { name = "Body A" });
			bodyMatA.SetFloat("_InsertLuminosity", 4f);
			var bodyMatB = Track(new Material(bodyShader) { name = "Body B" });
			bodyMatB.SetFloat("_InsertLuminosity", 12f);
			var coverMatA = Track(new Material(coverShader) { name = "Cover A" });
			var coverMatB = Track(new Material(coverShader) { name = "Cover B" });
			var coverMatC = Track(new Material(coverShader) { name = "Cover C" });
			var pfNormal = Track(new Texture2D(4, 4, TextureFormat.RGBA32, false));
			var pfMat = Track(new Material(bodyShader) { name = "PF Mat" });
			pfMat.SetTexture("_NormalMap", pfNormal);
			var pfMesh = Track(CreatePlanarPlayfieldMesh());

			var root = Track(new GameObject("Swap & Cover Test"));
			root.SetActive(false);
			root.AddComponent<TableComponent>();
			var pfGo = new GameObject("Playfield");
			pfGo.transform.SetParent(root.transform, false);
			pfGo.AddComponent<PlayfieldComponent>();
			pfGo.AddComponent<MeshFilter>().sharedMesh = pfMesh;
			pfGo.AddComponent<MeshRenderer>().sharedMaterial = pfMat;

			var go = new GameObject("Insert");
			go.transform.SetParent(root.transform, false);
			var insert = go.AddComponent<InsertComponent>();
			var mr = go.GetComponent<MeshRenderer>();
			mr.sharedMaterial = bodyMatA;
			insert.SetCoverMaterial(coverMatA);
			insert.UsePlayfieldNormals = true;
			var control = go.AddComponent<InsertLightComponent>();
			control.TintWithLamp = true;
			control.LampTint = 0.5f;
			control.Intensity = 0.8f;
			root.SetActive(true);
			control.Apply();
			yield return null;

			Assert.That(mr.HasPropertyBlock(), Is.False);
			var cloneBodyA = mr.sharedMaterials[0];
			var cloneCoverA = mr.sharedMaterials[1];
			Assert.That(cloneCoverA.GetTexture("_CoverNormalMap"), Is.SameAs(pfNormal));
			Assert.That(cloneCoverA.GetFloat("_InsertLampTint"), Is.EqualTo(0.5f).Within(1e-4f));

			// Updating playfield normal map and calling RefreshCover() while clone still owns slot 1 updates projection.
			var pfNormal2 = Track(new Texture2D(4, 4, TextureFormat.RGBA32, false));
			pfMat.SetTexture("_NormalMap", pfNormal2);
			insert.RefreshCover();
			Assert.That(cloneCoverA.GetTexture("_CoverNormalMap"), Is.SameAs(pfNormal2), "RefreshCover() must update projection while clone still owns slot 1.");
			pfMat.SetTexture("_NormalMap", pfNormal);

			// Disabling playfield normals restores cover normal map without erasing lamp tint.
			insert.UsePlayfieldNormals = false;
			yield return null;
			Assert.That(mr.HasPropertyBlock(), Is.False);
			Assert.That(cloneCoverA.GetTexture("_CoverNormalMap"), Is.Null);
			Assert.That(cloneCoverA.GetFloat("_InsertLampTint"), Is.EqualTo(0.5f).Within(1e-4f));

			// Packaged cover thickness update invalidates cover cleanly on a packaged insert (Outline == null).
			var packagedGo = new GameObject("PackagedInsert");
			packagedGo.transform.SetParent(root.transform, false);
			var packagedMesh = go.GetComponent<MeshFilter>().sharedMesh;
			packagedGo.AddComponent<MeshFilter>().sharedMesh = packagedMesh;
			var packagedMr = packagedGo.AddComponent<MeshRenderer>();
			packagedMr.sharedMaterials = new[] { bodyMatA, coverMatA };
			InsertComponent packagedInsert;
			using (InsertComponent.DeferGenerationForPackageImport()) {
				packagedInsert = packagedGo.AddComponent<InsertComponent>();
				packagedInsert.UseImportedMesh(true);
				packagedInsert.RestorePackagedCoverThickness(7.5f);
			}
			packagedGo.SetActive(false);
			packagedGo.SetActive(true);
			yield return null;
			Assert.That(packagedMr.HasPropertyBlock(), Is.False);
			Assert.That(packagedMr.sharedMaterials[1].GetFloat("_CoverThickness"), Is.EqualTo(7.5f).Within(1e-4f));
			packagedInsert.RestorePackagedCoverThickness(9.25f);
			yield return null;
			Assert.That(packagedMr.sharedMaterials[1].GetFloat("_CoverThickness"), Is.EqualTo(9.25f).Within(1e-4f));

			// Runtime body material swap destroys old clone and clones new material.
			mr.sharedMaterial = bodyMatB;
			control.Apply();
			yield return null;
			var cloneBodyB = mr.sharedMaterials[0];
			Assert.That(cloneBodyA == null, Is.True, "Old runtime body clone must be destroyed on material swap.");
			Assert.That(cloneBodyB, Is.Not.SameAs(bodyMatB));
			Assert.That(mr.HasPropertyBlock(), Is.False);

			// Runtime cover material swap via SetCoverMaterial destroys old cover clone and re-applies tint.
			insert.SetCoverMaterial(coverMatB);
			yield return null;
			var cloneCoverB = mr.sharedMaterials[1];
			Assert.That(cloneCoverA == null, Is.True, "Old runtime cover clone must be destroyed on cover swap.");
			Assert.That(cloneCoverB, Is.Not.SameAs(coverMatB));
			Assert.That(cloneCoverB.GetFloat("_InsertLampTint"), Is.EqualTo(0.5f).Within(1e-4f));
			Assert.That(mr.HasPropertyBlock(), Is.False);

			// Raw slot 1 cover replacement reconciled via RefreshCover() (no lamp event) destroys displaced clone and reapplies thickness + tint.
			mr.sharedMaterials = new[] { mr.sharedMaterials[0], coverMatC };
			insert.RefreshCover();
			yield return null;
			var cloneCoverC = mr.sharedMaterials[1];
			Assert.That(cloneCoverB == null, Is.True, "Displaced runtime cover clone must be destroyed on raw slot 1 replacement.");
			Assert.That(cloneCoverC, Is.Not.SameAs(coverMatC));
			Assert.That(cloneCoverC.GetFloat("_InsertLampTint"), Is.EqualTo(0.5f).Within(1e-4f));
			Assert.That(cloneCoverC.GetFloat("_CoverThickness"), Is.EqualTo(insert.CoverThickness).Within(1e-4f));
			Assert.That(mr.HasPropertyBlock(), Is.False);

			// Reassigning slot 1 back to the same source cover asset also reconciles cleanly via RefreshCover().
			mr.sharedMaterials = new[] { mr.sharedMaterials[0], coverMatC };
			insert.RefreshCover();
			yield return null;
			Assert.That(cloneCoverC == null, Is.True, "Displaced clone must be destroyed when slot 1 is reset to its source material.");
			cloneCoverC = mr.sharedMaterials[1];
			Assert.That(cloneCoverC, Is.Not.SameAs(coverMatC));
			Assert.That(cloneCoverC.GetFloat("_InsertLampTint"), Is.EqualTo(0.5f).Within(1e-4f));
			Assert.That(mr.HasPropertyBlock(), Is.False);

			// Removing slot 1 and calling RefreshCover() destroys the displaced clone and clears CoverMaterial.
			mr.sharedMaterials = new[] { mr.sharedMaterials[0] };
			insert.RefreshCover();
			yield return null;
			Assert.That(cloneCoverC == null, Is.True, "Removing slot 1 and calling RefreshCover() must destroy the displaced cover clone.");
			Assert.That(insert.CoverMaterial, Is.Null, "Removing slot 1 and calling RefreshCover() must clear CoverMaterial.");

			// Re-attach coverMatC before deactivation/destroy tests below.
			insert.SetCoverMaterial(coverMatC);
			yield return null;
			cloneCoverC = mr.sharedMaterials[1];

			// Disabling InsertComponent alone on an active runtime GameObject keeps active lamp intact.
			insert.enabled = false;
			yield return null;
			Assert.That(mr.sharedMaterials[0], Is.SameAs(cloneBodyB), "Disabling InsertComponent alone must not reset an active lamp back to source material.");
			insert.enabled = true;
			yield return null;

			// Deactivating the whole GameObject restores source materials and destroys runtime clones; re-activating re-clones cleanly.
			go.SetActive(false);
			yield return null;
			Assert.That(cloneBodyB == null, Is.True, "Deactivating insert must clean up runtime body clone.");
			Assert.That(cloneCoverC == null, Is.True, "Deactivating insert must clean up runtime cover clone.");
			Assert.That(mr.sharedMaterials[0], Is.SameAs(bodyMatB), "Deactivating must restore source body material.");
			Assert.That(mr.sharedMaterials[1], Is.SameAs(coverMatC), "Deactivating must restore source cover material.");

			go.SetActive(true);
			yield return null;
			Assert.That(mr.sharedMaterials[0], Is.Not.SameAs(bodyMatB));
			Assert.That(mr.sharedMaterials[1], Is.Not.SameAs(coverMatC));
			Assert.That(mr.HasPropertyBlock(), Is.False);
			cloneBodyB = mr.sharedMaterials[0];
			cloneCoverC = mr.sharedMaterials[1];

			// Removing InsertComponent alone restores source materials onto the surviving MeshRenderer and destroys clones.
			Object.DestroyImmediate(control);
			Object.DestroyImmediate(insert);
			yield return null;
			Assert.That(cloneBodyB == null, Is.True, "Destroying InsertComponent must destroy runtime body clone.");
			Assert.That(cloneCoverC == null, Is.True, "Destroying InsertComponent must destroy runtime cover clone.");
			Assert.That(mr.sharedMaterials[0], Is.SameAs(bodyMatB), "Destroying InsertComponent must restore source body material on surviving renderer.");
			Assert.That(mr.sharedMaterials[1], Is.SameAs(coverMatC), "Destroying InsertComponent must restore source cover material on surviving renderer.");
			} finally {
				DestroyTrackedObjects();
			}

			yield return new ExitPlayMode();
			Assert.That(Application.isPlaying, Is.False);
		}

		[UnityTest]
		public IEnumerator SpillLightTogglingAndFadingSkipRedundantConverterCalls()
		{
			Assert.That(Application.isPlaying, Is.False);
			yield return EnterPlayModeWithCurrentSettings();
			Assert.That(Application.isPlaying, Is.True);

			try {
				var bodyShader = Shader.Find("Pinball/Insert Hybrid");
				if (bodyShader == null) {
					Assert.Ignore("Requires the insert hybrid shader.");
				}

				var bodyMat = Track(new Material(bodyShader) { name = "Spill Guard Body" });
			bodyMat.SetFloat("_InsertLuminosity", 5f);
			var root = Track(new GameObject("Spill Guard Test"));
			root.SetActive(false);

			var table = root.AddComponent<TableComponent>();
			root.AddComponent<TestLampGamelogicEngine>();
			var player = root.AddComponent<Player>();
			var pfGo = new GameObject("Playfield");
			pfGo.transform.SetParent(root.transform, false);
			pfGo.AddComponent<PlayfieldComponent>();

			var go = new GameObject("Insert");
			go.transform.SetParent(root.transform, false);
			go.AddComponent<InsertComponent>();
			go.GetComponent<MeshRenderer>().sharedMaterial = bodyMat;
			var control = go.AddComponent<InsertLightComponent>();
			control.Intensity = 0f;
			control.State = LampStatus.Off;
			control.SpillLumens = 2f;
			control.SpillRange = 0.1f;

			var spillGo = new GameObject("Spill");
			spillGo.transform.SetParent(go.transform, false);
			var spill = spillGo.AddComponent<Light>();
			RenderPipeline.Current.LightConverter.UpdateLight(spill, new VisualPinball.Engine.VPT.Light.LightData(), true);
			control.SpillLight = spill;

			table.MappingConfig.Lamps.Add(new LampMapping {
				Id = "10",
				Source = LampSource.Lamp,
				Device = control,
				DeviceItem = LightComponent.LampIdDefault,
				Type = LampType.SingleFading,
				FadingSteps = 100,
			});

			root.SetActive(true);
			yield return null;
			yield return null;
			Assert.That(spill.enabled, Is.False);
			Assert.That(spill.intensity, Is.Zero);

			// Repeated steady off frames perform 0 LightConverter calls.
			InsertLightManager.ResetCounters();
			yield return null;
			yield return null;
			Assert.That(InsertLightManager.LightConverterCallCount, Is.Zero);
			Assert.That(InsertLightManager.SpillWriteCount, Is.Zero);

			// Turning on calls SetColor + SetRange + SetIntensity (3 calls).
			InsertLightManager.ResetCounters();
			player.SetLamp("10", 50f);
			yield return null;
			Assert.That(spill.enabled, Is.True);
			Assert.That(InsertLightManager.LightConverterCallCount, Is.EqualTo(3));

			// Changing only intensity (same color & range) calls ONLY SetIntensity (1 call).
			InsertLightManager.ResetCounters();
			player.SetLamp("10", 100f);
			yield return null;
			Assert.That(InsertLightManager.LightConverterCallCount, Is.EqualTo(1));

			// Replacing SpillLight invalidates handle and syncs color, range, and intensity to the new Light.
			var spillGo2 = new GameObject("Spill2");
			spillGo2.transform.SetParent(go.transform, false);
			var spill2 = spillGo2.AddComponent<Light>();
			RenderPipeline.Current.LightConverter.UpdateLight(spill2, new VisualPinball.Engine.VPT.Light.LightData(), true);
			InsertLightManager.ResetCounters();
			control.SpillLight = spill2;
			control.Apply();
			Assert.That(spill2.enabled, Is.True);
			Assert.That(InsertLightManager.LightConverterCallCount, Is.EqualTo(3));

			// Turning off sets intensity to 0 (1 call) and disables; next off event does 0 calls.
			InsertLightManager.ResetCounters();
			player.SetLamp("10", 0f);
			yield return null;
			Assert.That(spill2.enabled, Is.False);
			Assert.That(spill2.intensity, Is.Zero);
			Assert.That(InsertLightManager.LightConverterCallCount, Is.EqualTo(1));

			InsertLightManager.ResetCounters();
			player.SetLamp("10", 0f);
			yield return null;
			Assert.That(InsertLightManager.LightConverterCallCount, Is.Zero);

			// External SpillLight toggle is reconciled on explicit Apply().
			spill2.enabled = true;
			control.Apply();
			Assert.That(spill2.enabled, Is.False);
			} finally {
				DestroyTrackedObjects();
			}

			yield return new ExitPlayMode();
			Assert.That(Application.isPlaying, Is.False);
		}

		[UnityTest]
		public IEnumerator EditModePreviewTransitionsCleanlyToPlayModeAndBack()
		{
			Assert.That(Application.isPlaying, Is.False);

			// Part 1: Verify EditMode preview uses MPBs without mutating shared material assets,
			// then tear down before EnterPlayMode so no test-assembly scripts survive into Play Mode serialization.
			{
				var editBodyShader = Shader.Find("Pinball/Insert Hybrid");
				var editCoverShader = Shader.Find("Pinball/Insert Cover");
				if (editBodyShader == null || editCoverShader == null) {
					Assert.Ignore("Requires the insert hybrid and cover shaders.");
				}
				var editBodyMat = Track(new Material(editBodyShader) { name = "Transition Edit Body" });
				editBodyMat.SetFloat("_InsertLuminosity", 6f);
				editBodyMat.SetColor("_EmissiveColor", Color.white * 6f);
				var editCoverMat = Track(new Material(editCoverShader) { name = "Transition Edit Cover" });

				var editRoot = Track(new GameObject("Transition Edit Table"));
				editRoot.AddComponent<TableComponent>();
				var editLightGo = new GameObject("ParentLight");
				editLightGo.transform.SetParent(editRoot.transform, false);
				var editDriver = editLightGo.AddComponent<LightComponent>();
				var editGo = new GameObject("Insert");
				editGo.transform.SetParent(editLightGo.transform, false);
				var editInsert = editGo.AddComponent<InsertComponent>();
				var editMr = editGo.GetComponent<MeshRenderer>();
				editMr.sharedMaterial = editBodyMat;
				editInsert.SetCoverMaterial(editCoverMat);
				var editControl = editGo.AddComponent<InsertLightComponent>();
				editControl.TintWithLamp = true;
				editControl.LampTint = 0.5f;

				editDriver.Enabled = true;
				editControl.Apply();
				Assert.That(editMr.sharedMaterials[0], Is.SameAs(editBodyMat));
				Assert.That(editMr.sharedMaterials[1], Is.SameAs(editCoverMat));
				Assert.That(editMr.HasPropertyBlock(), Is.True, "EditMode preview uses MaterialPropertyBlock without mutating assets.");
				DestroyTrackedObjects();
			}

			// Part 2: Enter Play Mode using the project's existing EditorSettings (never mutating EditorSettings mid-test),
			// then verify surviving-insert MPB clearing, LightComponent preview-cache deduplication, and ExitingPlayMode restore.
			yield return EnterPlayModeWithCurrentSettings();
			Assert.That(Application.isPlaying, Is.True);

			try {
				var bodyShader = Shader.Find("Pinball/Insert Hybrid");
				var coverShader = Shader.Find("Pinball/Insert Cover");
				if (bodyShader == null || coverShader == null) {
					Assert.Ignore("Requires the insert hybrid and cover shaders.");
				}

				var bodyMat = Track(new Material(bodyShader) { name = "Transition Play Body" });
				bodyMat.SetFloat("_InsertLuminosity", 6f);
				bodyMat.SetColor("_EmissiveColor", Color.white * 6f);
				var coverMat = Track(new Material(coverShader) { name = "Transition Play Cover" });

				var root = Track(new GameObject("Transition Play Table"));
				root.SetActive(false);
				root.AddComponent<TableComponent>();
				root.AddComponent<TestLampGamelogicEngine>();
				var pfGo = new GameObject("Playfield");
				pfGo.transform.SetParent(root.transform, false);
				pfGo.AddComponent<PlayfieldComponent>();
				root.AddComponent<Player>();

				var lightGo = new GameObject("ParentLight");
				lightGo.transform.SetParent(root.transform, false);
				var driver = lightGo.AddComponent<LightComponent>();

				var go = new GameObject("Insert");
				go.transform.SetParent(lightGo.transform, false);
				var insert = go.AddComponent<InsertComponent>();
				var mr = go.GetComponent<MeshRenderer>();
				mr.sharedMaterial = bodyMat;
				insert.SetCoverMaterial(coverMat);
				var control = go.AddComponent<InsertLightComponent>();
				control.TintWithLamp = true;
				control.LampTint = 0.5f;

				// Seed a pre-Awake LightComponent._materials entry (simulating prior EditMode preview cache before Play Mode Awake).
				typeof(LightComponent).GetMethod("CollectFauxBulbs", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(driver, null);

				root.SetActive(true);
				yield return null;

				// Seed leftover EditMode MPBs AFTER OnEnable so we directly verify InitializeSurvivingInsertsOnPlayModeEntry() clears them.
				var leftoverBlock = new MaterialPropertyBlock();
				leftoverBlock.SetFloat("_InsertLampLevel", 1f);
				mr.SetPropertyBlock(leftoverBlock, 0);
				mr.SetPropertyBlock(leftoverBlock, 1);
				Assert.That(mr.HasPropertyBlock(), Is.True);

				InsertLightManager.InitializeSurvivingInsertsOnPlayModeEntry();
				Assert.That(mr.HasPropertyBlock(), Is.False, "InitializeSurvivingInsertsOnPlayModeEntry must immediately clear surviving EditMode MPBs.");
				yield return null;

				var runtimeBody = mr.sharedMaterials[0];
				var runtimeCover = mr.sharedMaterials[1];
				Assert.That(runtimeBody, Is.Not.SameAs(bodyMat));
				Assert.That(runtimeCover, Is.Not.SameAs(coverMat));
				var materials = (ICollection)typeof(LightComponent).GetField("_materials", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(driver);
				Assert.That(materials.Count, Is.EqualTo(1), "Play Mode Awake must clear prior EditMode preview entries.");

				// Simulate ExitingPlayMode cleanup (identical hook invoked by PlayModeStateChange.ExitingPlayMode).
				var originalBulb0Mm = control.BulbPosition(0);
				Assert.That(control.SetBulbPosition(0, new Vector3(5f, -5f, 5f)), Is.True);
				InsertLightManager.ReleaseAllPlayModeRuntimeMaterials();
				yield return null;

				Assert.That(mr.sharedMaterials[0], Is.SameAs(bodyMat), "ExitingPlayMode cleanup must restore source body material.");
				Assert.That(mr.sharedMaterials[1], Is.SameAs(coverMat), "ExitingPlayMode cleanup must restore source cover material.");
				Assert.That(runtimeBody == null, Is.True, "ExitingPlayMode cleanup must destroy runtime body clone.");
				Assert.That(runtimeCover == null, Is.True, "ExitingPlayMode cleanup must destroy runtime cover clone.");

				// Re-applying from the same source must NOT resurrect stale runtime bulb overrides on the fresh runtime clone.
				control.Apply();
				Assert.That(mr.sharedMaterials[0], Is.Not.SameAs(bodyMat));
				Assert.That(control.BulbPosition(0), Is.EqualTo(originalBulb0Mm), "ExitingPlayMode cleanup must clear runtime bulb overrides so a fresh clone starts from authored positions.");
			} finally {
				DestroyTrackedObjects();
			}

			yield return new ExitPlayMode();
			Assert.That(Application.isPlaying, Is.False);
		}

		[Test]
		public void EditModePreservesSharedMaterialAssetsAndSkipsUnchangedCoverWrites()
		{
			var bodyShader = Shader.Find("Pinball/Insert Hybrid");
			var coverShader = Shader.Find("Pinball/Insert Cover");
			if (bodyShader == null || coverShader == null) {
				Assert.Ignore("Requires the insert hybrid and cover shaders.");
			}

			Assert.That(Application.isPlaying, Is.False);

			var bodyMat = Track(new Material(bodyShader) { name = "EditMode Body" });
			bodyMat.SetFloat("_InsertLampLevel", 1f);
			var coverMat = Track(new Material(coverShader) { name = "EditMode Cover" });
			coverMat.SetFloat("_InsertLampTint", 0f);
			var pfNormal = Track(new Texture2D(4, 4, TextureFormat.RGBA32, false));
			var pfMat = Track(new Material(bodyShader) { name = "EditMode PF" });
			pfMat.SetTexture("_NormalMap", pfNormal);
			var pfMesh = Track(CreatePlanarPlayfieldMesh());

			var root = Track(new GameObject("EditMode Insert Test"));
			root.AddComponent<TableComponent>();
			var pfGo = new GameObject("Playfield");
			pfGo.transform.SetParent(root.transform, false);
			pfGo.AddComponent<PlayfieldComponent>();
			pfGo.AddComponent<MeshFilter>().sharedMesh = pfMesh;
			pfGo.AddComponent<MeshRenderer>().sharedMaterial = pfMat;

			var go = new GameObject("Insert");
			go.transform.SetParent(root.transform, false);
			var insert = go.AddComponent<InsertComponent>();
			var mr = go.GetComponent<MeshRenderer>();
			mr.sharedMaterial = bodyMat;
			insert.SetCoverMaterial(coverMat);
			insert.UsePlayfieldNormals = true;
			var control = go.AddComponent<InsertLightComponent>();
			control.TintWithLamp = true;
			control.LampTint = 0.6f;
			control.Intensity = 0.4f;
			control.Apply();

			Assert.That(mr.sharedMaterials[0], Is.SameAs(bodyMat), "EditMode must never replace shared body material asset with a clone.");
			Assert.That(mr.sharedMaterials[1], Is.SameAs(coverMat), "EditMode must never replace shared cover material asset with a clone.");
			Assert.That(bodyMat.GetFloat("_InsertLampLevel"), Is.EqualTo(1f), "EditMode must never mutate shared body material asset.");
			Assert.That(coverMat.GetFloat("_InsertLampTint"), Is.EqualTo(0f), "EditMode must never mutate shared cover material asset.");

			// Subsequent non-forced UpdateCover calls with unchanged state must perform 0 writes.
			InsertLightManager.ResetCounters();
			insert.UpdateCover(false);
			insert.UpdateCover(false);
			Assert.That(InsertLightManager.CoverWriteCount, Is.Zero, "Unchanged cover projection must not rewrite slot 1.");
		}

		private static Mesh CreatePlanarPlayfieldMesh()
		{
			var mesh = new Mesh { name = "Test Planar Playfield" };
			mesh.vertices = new[] {
				new Vector3(-1f, 0f, -1f),
				new Vector3(1f, 0f, -1f),
				new Vector3(1f, 0f, 1f),
				new Vector3(-1f, 0f, 1f),
			};
			mesh.uv = new[] {
				new Vector2(0f, 0f),
				new Vector2(1f, 0f),
				new Vector2(1f, 1f),
				new Vector2(0f, 1f),
			};
			mesh.triangles = new[] { 0, 2, 1, 0, 3, 2 };
			mesh.RecalculateNormals();
			return mesh;
		}

		private sealed class TestLampGamelogicEngine : MonoBehaviour, IGamelogicEngine
		{
			public string Name => "Test Lamp Engine";
			public Task OnInit(Player player, TableApi tableApi, BallManager ballManager, CancellationToken ct) => Task.CompletedTask;
			public event EventHandler<RequestedDisplays> OnDisplaysRequested { add { } remove { } }
			public event EventHandler<string> OnDisplayClear { add { } remove { } }
			public event EventHandler<DisplayFrameData> OnDisplayUpdateFrame { add { } remove { } }
			public void DisplayChanged(DisplayFrameData displayFrameData) { }
			public GamelogicEngineSwitch[] RequestedSwitches => Array.Empty<GamelogicEngineSwitch>();
			public void Switch(string id, bool isClosed) { }
			public GamelogicEngineLamp[] RequestedLamps => Array.Empty<GamelogicEngineLamp>();
			public event EventHandler<LampEventArgs> OnLampChanged { add { } remove { } }
			public event EventHandler<LampsEventArgs> OnLampsChanged { add { } remove { } }
			public GamelogicEngineCoil[] RequestedCoils => Array.Empty<GamelogicEngineCoil>();
			public event EventHandler<CoilEventArgs> OnCoilChanged { add { } remove { } }
			public GamelogicEngineWire[] AvailableWires => Array.Empty<GamelogicEngineWire>();
			public event EventHandler<EventArgs> OnStarted { add { } remove { } }
			public void SetCoil(string id, bool isEnabled) { }
			public void SetLamp(string id, float value, bool isCoil = false, LampSource source = LampSource.Lamp) { }
			public bool GetSwitch(string id) => false;
			public bool GetCoil(string id) => false;
			public LampState GetLamp(string id) => default;
			public event EventHandler<SwitchEventArgs2> OnSwitchChanged { add { } remove { } }
		}
	}
}
