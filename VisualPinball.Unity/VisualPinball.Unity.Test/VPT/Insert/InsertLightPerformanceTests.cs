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
		public IEnumerator SteadyAndOff120InsertsPerformZeroWritesZeroAllocationsAndZeroClonesPerFrame()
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

				// Turn ON a mix of mapped inserts (including ones with active SpillLight) and parent lamps, then settle,
				// so the 10-frame idle window covers BOTH steady-lit (with spill lights on) and steady-off inserts.
				var litSpillCount = 0;
				for (var i = 0; i < 120; i++) {
					if (i % 4 != 1 && i % 3 == 0) {
						player.SetLamp($"l{i}", 1f);
					}
				}
				yield return null;
				yield return null;
				for (var i = 0; i < renderers.Count; i++) {
					var ctrl = renderers[i].GetComponent<InsertLightComponent>();
					if (ctrl != null && ctrl.SpillLight != null && ctrl.SpillLight.enabled) {
						litSpillCount++;
					}
				}
				Assert.That(litSpillCount, Is.GreaterThanOrEqualTo(20), "Steady test must exercise active lit inserts with enabled spill lights.");

				// Verify ZERO runtime material clones were created: every insert still shares the authored materials.
				foreach (var mr in renderers) {
					var mats = mr.sharedMaterials;
					Assert.That(mats[0], Is.SameAs(bodyMat), $"Renderer {mr.name} must share authored body material without cloning.");
					if (mats.Length > 1) {
						Assert.That(mats[1], Is.SameAs(coverMat), $"Renderer {mr.name} must share authored cover material without cloning.");
					}
				}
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

				Assert.That(mr.sharedMaterials[0], Is.SameAs(bodyMat), "Must share authored body material without cloning.");
				Assert.That(mr.sharedMaterials[1], Is.SameAs(coverMat), "Must share authored cover material without cloning.");

				var bodyBlock = new MaterialPropertyBlock();
				var coverBlock = new MaterialPropertyBlock();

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
				mr.GetPropertyBlock(bodyBlock, 0);
				mr.GetPropertyBlock(coverBlock, 1);
				Assert.That(bodyBlock.GetFloat("_InsertLampLevel"), Is.EqualTo(1f).Within(1e-4f));
				Assert.That(coverBlock.GetFloat("_InsertLampLevel"), Is.EqualTo(1f).Within(1e-4f));
				Assert.That(coverBlock.GetFloat("_InsertLampTint"), Is.EqualTo(0.75f).Within(1e-4f));
				Assert.That(spill.enabled, Is.True);

				// Next steady frame must do 0 writes.
				InsertLightManager.ResetCounters();
				yield return null;
				Assert.That(InsertLightManager.BodyWriteCount, Is.Zero);
				Assert.That(InsertLightManager.CoverWriteCount, Is.Zero);
				Assert.That(InsertLightManager.SpillWriteCount, Is.Zero);

				// Multi-bulb update invalidates properly.
				player.SetLamp("70", 1f);
				yield return null;
				mr.GetPropertyBlock(bodyBlock, 0);
				mr.GetPropertyBlock(coverBlock, 1);
				Assert.That(bodyBlock.GetVector("_InsertLampColorB").w, Is.EqualTo(1f).Within(1e-4f));
				Assert.That(coverBlock.GetVector("_InsertLampColorB").w, Is.EqualTo(1f).Within(1e-4f));

				// Table InsertBrightness & BrightnessOverride invalidate immediately.
				table.InsertBrightness = 0.5f;
				yield return null;
				mr.GetPropertyBlock(bodyBlock, 0);
				Assert.That(bodyBlock.GetFloat("_InsertLampOutput"), Is.EqualTo(0.5f).Within(1e-4f));
				control.BrightnessOverride = 0.25f;
				yield return null;
				mr.GetPropertyBlock(bodyBlock, 0);
				Assert.That(bodyBlock.GetFloat("_InsertLampOutput"), Is.EqualTo(0.25f).Within(1e-4f));
				control.BrightnessOverride = null;
				yield return null;
				mr.GetPropertyBlock(bodyBlock, 0);
				Assert.That(bodyBlock.GetFloat("_InsertLampOutput"), Is.EqualTo(0.5f).Within(1e-4f));

				// Fade down starts on first dirty flush, runs until settled, and then stops manager LateUpdate.
				// Use a long duration for the 1-frame mid-fade check so slow CI frames cannot complete it in one step.
				control.FadeSpeedDown = 2f;
				control.FadeSpeedUp = 2f;
				player.SetLamp("63", 0f);
				player.SetLamp("70", 0f);
				yield return null;
				Assert.That(InsertLightManager.ActiveFadeCount, Is.EqualTo(1), "Fade down must register in ActiveFadeCount on flush.");
				mr.GetPropertyBlock(bodyBlock, 0);
				Assert.That(bodyBlock.GetFloat("_InsertLampLevel"), Is.LessThan(1f), "Fade down must begin decreasing level on first frame.");

				control.FadeSpeedDown = 0.05f;
				var deadline = Time.time + 2f;
				while (InsertLightManager.ActiveFadeCount > 0 && Time.time < deadline) {
					yield return null;
				}
				Assert.That(InsertLightManager.ActiveFadeCount, Is.Zero, "Fade down must finish and unregister from active fades.");
				mr.GetPropertyBlock(bodyBlock, 0);
				Assert.That(bodyBlock.GetFloat("_InsertLampLevel"), Is.Zero.Within(1e-4f));
				Assert.That(bodyBlock.GetVector("_InsertLampColorB").w, Is.Zero.Within(1e-4f));
				Assert.That(spill.enabled, Is.False);

				// Fade up starts and settles back to 1.
				player.SetLamp("63", 255f);
				yield return null;
				Assert.That(InsertLightManager.ActiveFadeCount, Is.EqualTo(1), "Fade up must register in ActiveFadeCount on flush.");
				control.FadeSpeedUp = 0.05f;
				deadline = Time.time + 2f;
				while (InsertLightManager.ActiveFadeCount > 0 && Time.time < deadline) {
					yield return null;
				}
				Assert.That(InsertLightManager.ActiveFadeCount, Is.Zero, "Fade up must finish and unregister from active fades.");
				Assert.That(InsertLightManager.IsLateUpdateActive, Is.False, "Manager LateUpdate must disable itself once fades settle.");
				mr.GetPropertyBlock(bodyBlock, 0);
				Assert.That(bodyBlock.GetFloat("_InsertLampLevel"), Is.EqualTo(1f).Within(1e-4f));
				Assert.That(mr.sharedMaterials[0], Is.SameAs(bodyMat));
				Assert.That(mr.sharedMaterials[1], Is.SameAs(coverMat));
			} finally {
				DestroyTrackedObjects();
			}

			yield return new ExitPlayMode();
			Assert.That(Application.isPlaying, Is.False);
		}

		[UnityTest]
		public IEnumerator ParentLightComponentDrivesInsertWithoutIdleChurnAndInvalidatesProperly()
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
				bodyMat.SetFloat("_InsertLuminosity", 6f);
				bodyMat.SetFloat("_InsertLampLevel", 1f);
				bodyMat.SetColor("_EmissiveColor", Color.white * 6f);
				var coverMat = Track(new Material(coverShader) { name = "Parent Driven Cover" });

				var root = Track(new GameObject("Parent Light Drive Test"));
				root.SetActive(false);
				root.AddComponent<TableComponent>();
				root.AddComponent<TestLampGamelogicEngine>();
				root.AddComponent<Player>();
				var pfGo = new GameObject("Playfield");
				pfGo.transform.SetParent(root.transform, false);
				pfGo.AddComponent<PlayfieldComponent>();

				var lightGoA = new GameObject("ParentLightA");
				lightGoA.transform.SetParent(root.transform, false);
				var driverA = lightGoA.AddComponent<LightComponent>();
				driverA.FadeSpeedUp = 0f;
				driverA.FadeSpeedDown = 0f;
				var nestedGroupA = new GameObject("NestedGroupA");
				nestedGroupA.transform.SetParent(lightGoA.transform, false);

				var lightGoB = new GameObject("ParentLightB");
				lightGoB.transform.SetParent(root.transform, false);
				var driverB = lightGoB.AddComponent<LightComponent>();
				driverB.FadeSpeedUp = 0f;
				driverB.FadeSpeedDown = 0f;
				var driverBLightGo = new GameObject("DriverBLight");
				driverBLightGo.transform.SetParent(lightGoB.transform, false);
				driverBLightGo.AddComponent<Light>();

				var go = new GameObject("Insert");
				go.transform.SetParent(lightGoA.transform, false);
				var insert = go.AddComponent<InsertComponent>();
				var mr = go.GetComponent<MeshRenderer>();
				mr.sharedMaterial = bodyMat;
				insert.SetCoverMaterial(coverMat);
				var control = go.AddComponent<InsertLightComponent>();
				control.TintWithLamp = true;
				control.LampTint = 0.6f;

				root.SetActive(true);
				yield return null;
				yield return null;

				var bodyBlock = new MaterialPropertyBlock();
				var coverBlock = new MaterialPropertyBlock();

				// Off at start, zero clones, and zero per-frame churn while steady.
				Assert.That(mr.sharedMaterials[0], Is.SameAs(bodyMat));
				Assert.That(mr.sharedMaterials[1], Is.SameAs(coverMat));
				mr.GetPropertyBlock(bodyBlock, 0);
				Assert.That(bodyBlock.GetFloat("_InsertLampLevel"), Is.Zero.Within(1e-4f));

				InsertLightManager.ResetCounters();
				yield return null;
				yield return null;
				Assert.That(InsertLightManager.BodyWriteCount, Is.Zero);
				Assert.That(InsertLightManager.CoverWriteCount, Is.Zero);
				Assert.That(InsertLightManager.FlushCount, Is.Zero);

				// Same-frame parent color + fade coalesces into 1 body + 1 cover write.
				InsertLightManager.ResetCounters();
				driverA.Color = new Color(0.25f, 0.5f, 1f, 1f);
				driverA.FadeTo(0.75f);
				yield return null;
				Assert.That(InsertLightManager.BodyWriteCount, Is.EqualTo(1), "Same-frame parent Color + FadeTo must coalesce into 1 body write.");
				Assert.That(InsertLightManager.CoverWriteCount, Is.EqualTo(1), "Same-frame parent Color + FadeTo must coalesce into 1 cover write.");
				mr.GetPropertyBlock(bodyBlock, 0);
				mr.GetPropertyBlock(coverBlock, 1);
				Assert.That(bodyBlock.GetFloat("_InsertLampLevel"), Is.EqualTo(0.75f).Within(1e-4f));
				Assert.That(coverBlock.GetFloat("_InsertLampLevel"), Is.EqualTo(0.75f).Within(1e-4f));
				Assert.That(coverBlock.GetFloat("_InsertLampTint"), Is.EqualTo(0.6f).Within(1e-4f));

				// Reparenting to another LightComponent immediately syncs the new parent's level and color.
				driverB.Color = Color.red;
				driverB.FadeTo(0.4f);
				go.transform.SetParent(lightGoB.transform, false);
				yield return null;
				mr.GetPropertyBlock(bodyBlock, 0);
				Assert.That(bodyBlock.GetFloat("_InsertLampLevel"), Is.EqualTo(0.4f).Within(1e-4f));
				Assert.That(bodyBlock.GetVector("_InsertLampColor"), Is.EqualTo((Vector4)Color.red.linear));

				// Same-frame parent update followed immediately by disabling InsertLightComponent must not drop the queued write.
				driverB.FadeTo(0.6f);
				control.enabled = false;
				yield return null;
				mr.GetPropertyBlock(bodyBlock, 0);
				Assert.That(bodyBlock.GetFloat("_InsertLampLevel"), Is.EqualTo(0.6f).Within(1e-4f), "Disabling InsertLightComponent mid-frame must commit queued parent level.");

				// Subsequent parent fade while InsertLightComponent is disabled drives slot 0 MPB directly.
				driverB.FadeTo(0.9f);
				yield return null;
				mr.GetPropertyBlock(bodyBlock, 0);
				Assert.That(bodyBlock.GetFloat("_InsertLampLevel"), Is.EqualTo(0.9f).Within(1e-4f));

				// Replacing InsertLightComponent on an already-registered renderer must rebind parent tracking.
				Object.DestroyImmediate(control);
				var replacementControl = go.AddComponent<InsertLightComponent>();
				replacementControl.TintWithLamp = true;
				replacementControl.LampTint = 0.5f;
				yield return null;
				driverB.FadeTo(0.3f);
				yield return null;
				mr.GetPropertyBlock(bodyBlock, 0);
				mr.GetPropertyBlock(coverBlock, 1);
				Assert.That(bodyBlock.GetFloat("_InsertLampLevel"), Is.EqualTo(0.3f).Within(1e-4f));
				Assert.That(coverBlock.GetFloat("_InsertLampLevel"), Is.EqualTo(0.3f).Within(1e-4f), "Replaced InsertLightComponent must receive subsequent parent updates.");

				// ReleaseApiControl must refresh parent level and color changed while API-controlled.
				replacementControl.SetLampIntensity(1f);
				yield return null;
				driverB.Color = Color.green;
				driverB.FadeTo(0.2f);
				yield return null;
				replacementControl.ReleaseApiControl();
				yield return null;
				mr.GetPropertyBlock(bodyBlock, 0);
				Assert.That(bodyBlock.GetFloat("_InsertLampLevel"), Is.EqualTo(0.2f).Within(1e-4f), "ReleaseApiControl must sync parent level changed during API control.");
				Assert.That(bodyBlock.GetVector("_InsertLampColor"), Is.EqualTo((Vector4)Color.green.linear), "ReleaseApiControl must sync parent color changed during API control.");

				// Standalone emissive mesh (no InsertComponent / InsertLightComponent) added under a nested group and moved between lamps detaches from old lamp and follows new lamp.
				var standaloneGo = new GameObject("StandaloneBulbMesh");
				var standaloneMr = standaloneGo.AddComponent<MeshRenderer>();
				standaloneMr.sharedMaterial = bodyMat;
				standaloneGo.transform.SetParent(nestedGroupA.transform, false);
				driverA.FadeTo(0.7f);
				yield return null;
				var standaloneBlock = new MaterialPropertyBlock();
				standaloneMr.GetPropertyBlock(standaloneBlock);
				Assert.That(standaloneBlock.GetFloat("_InsertLampLevel"), Is.EqualTo(0.7f).Within(1e-4f), "Standalone mesh added under lamp A must receive lamp A updates.");

				standaloneGo.transform.SetParent(lightGoB.transform, false);
				yield return null;
				standaloneMr.GetPropertyBlock(standaloneBlock);
				Assert.That(standaloneBlock.GetFloat("_InsertLampLevel"), Is.EqualTo(0.2f).Within(1e-4f), "Standalone mesh moved to lamp B must immediately sync lamp B state.");

				driverB.FadeTo(0.85f);
				yield return null;
				standaloneMr.GetPropertyBlock(standaloneBlock);
				Assert.That(standaloneBlock.GetFloat("_InsertLampLevel"), Is.EqualTo(0.85f).Within(1e-4f), "Standalone mesh moved to lamp B must continue receiving lamp B fades.");

				// A previously childless insert must also notify its parent lamp when a standalone child is attached under it.
				var childUnderInsertGo = new GameObject("ChildUnderInsert");
				var childUnderInsertMr = childUnderInsertGo.AddComponent<MeshRenderer>();
				childUnderInsertMr.sharedMaterial = bodyMat;
				childUnderInsertGo.transform.SetParent(go.transform, false);
				driverB.FadeTo(0.45f);
				yield return null;
				var childUnderInsertBlock = new MaterialPropertyBlock();
				childUnderInsertMr.GetPropertyBlock(childUnderInsertBlock);
				Assert.That(childUnderInsertBlock.GetFloat("_InsertLampLevel"), Is.EqualTo(0.45f).Within(1e-4f), "Standalone mesh parented under a previously childless insert must receive parent lamp updates.");

				// Slot resizing: 1->2->3 growth must preserve unrelated renderer-wide overrides and shield every new slot
				// from stale renderer-wide faux-bulb overrides; 2->1 shrink with an existing renderer-wide block must keep
				// targeting slot 0 without freezing lamp updates; [null, fauxBulb] -> [] -> [hybrid] must unhide the renderer.
				var litShader = Shader.Find("HDRP/Lit") ?? Shader.Find("Universal Render Pipeline/Lit");
				if (litShader != null) {
					var fauxBulbMat = Track(new Material(litShader) { name = "Faux Bulb Slot 0" });
					if (fauxBulbMat.HasProperty("_BaseColor")) {
						fauxBulbMat.SetColor("_BaseColor", Color.red);
					}
					if (fauxBulbMat.HasProperty("_EmissiveColor") && fauxBulbMat.HasProperty("_EmissiveColorLDR")) {
						fauxBulbMat.SetColor("_EmissiveColorLDR", Color.white);
						fauxBulbMat.SetColor("_EmissiveColor", Color.white * 2f);
					}
					if (fauxBulbMat.HasProperty("_EmissionColor")) {
						fauxBulbMat.EnableKeyword("_EMISSION");
						fauxBulbMat.SetColor("_EmissionColor", Color.white * 2f);
					}
					var nonEmissiveMat = Track(new Material(litShader) { name = "Non-Emissive Slot 1" });
					var nonEmissiveMat2 = Track(new Material(litShader) { name = "Non-Emissive Slot 2" });
					if (nonEmissiveMat.HasProperty("_BaseColor")) {
						nonEmissiveMat.SetColor("_BaseColor", Color.blue);
						nonEmissiveMat2.SetColor("_BaseColor", Color.green);
					}

					var converter = RenderPipeline.Current.MaterialConverter;
					if (converter.GetEmissiveIntensity(fauxBulbMat) > 0f && converter.GetEmissiveIntensity(nonEmissiveMat) <= 0f) {
						var resizeGo = new GameObject("ResizeStandalone");
						var resizeMr = resizeGo.AddComponent<MeshRenderer>();
						resizeMr.sharedMaterial = fauxBulbMat;
						var wholeOverride = new MaterialPropertyBlock();
						wholeOverride.SetFloat("_WholeOverrideTag", 33f);
						resizeMr.SetPropertyBlock(wholeOverride);
						resizeGo.transform.SetParent(lightGoA.transform, false);
						driverA.FadeTo(0f);
						yield return null;
						Assert.That(resizeMr.enabled, Is.False, "Single faux-bulb slot should hide renderer when off.");

						// Grow 1->2 without clearing the renderer-wide block, then grow 2->3 and verify both new slots are shielded.
						var customSlot0 = new MaterialPropertyBlock();
						customSlot0.SetFloat("_CustomSlotTag", 7f);
						resizeMr.SetPropertyBlock(customSlot0, 0);
						resizeMr.sharedMaterials = new[] { fauxBulbMat, nonEmissiveMat };
						driverA.FadeTo(0f);
						yield return null;
						Assert.That(resizeMr.enabled, Is.True, "Adding a non-emissive slot must prevent hiding the whole renderer.");
						var wholeAfterGrow = new MaterialPropertyBlock();
						var slot0AfterGrow = new MaterialPropertyBlock();
						var slot1AfterGrow = new MaterialPropertyBlock();
						resizeMr.GetPropertyBlock(wholeAfterGrow);
						resizeMr.GetPropertyBlock(slot0AfterGrow, 0);
						resizeMr.GetPropertyBlock(slot1AfterGrow, 1);
						Assert.That(wholeAfterGrow.GetFloat("_WholeOverrideTag"), Is.EqualTo(33f).Within(1e-4f), "Growing 1->2 must preserve unrelated renderer-wide overrides.");
						Assert.That(slot0AfterGrow.GetFloat("_CustomSlotTag"), Is.EqualTo(7f).Within(1e-4f), "Growing 1->2 must preserve an existing slot-0 property block.");
						Assert.That(slot1AfterGrow.GetFloat("_WholeOverrideTag"), Is.EqualTo(33f).Within(1e-4f), "Newly seeded slot 1 per-slot block must inherit unrelated renderer-wide overrides so they keep rendering.");
						if (nonEmissiveMat.HasProperty("_BaseColor")) {
							Assert.That(slot1AfterGrow.GetColor("_BaseColor"), Is.EqualTo(Color.blue), "Newly added slot 1 must override stale renderer-wide faux-bulb tint with its authored base color.");
						}

						// Pre-seed slot 3 with an independent custom _BaseColor after growing 2->4 (before the next lamp update):
						// slot 2 (empty per-slot block) should inherit _WholeOverrideTag and restore authored green,
						// while slot 3 (existing per-slot block) must keep its custom magenta untouched.
						resizeMr.sharedMaterials = new[] { fauxBulbMat, nonEmissiveMat, nonEmissiveMat2, nonEmissiveMat2 };
						var customSlot3 = new MaterialPropertyBlock();
						customSlot3.SetColor("_BaseColor", Color.magenta);
						resizeMr.SetPropertyBlock(customSlot3, 3);
						driverA.FadeTo(0f);
						yield return null;
						var slot2AfterGrow = new MaterialPropertyBlock();
						var slot3AfterGrow = new MaterialPropertyBlock();
						resizeMr.GetPropertyBlock(slot2AfterGrow, 2);
						resizeMr.GetPropertyBlock(slot3AfterGrow, 3);
						Assert.That(slot2AfterGrow.GetFloat("_WholeOverrideTag"), Is.EqualTo(33f).Within(1e-4f), "Later 2->4 growth must inherit unrelated renderer-wide overrides onto empty slot 2.");
						if (nonEmissiveMat2.HasProperty("_BaseColor")) {
							Assert.That(slot2AfterGrow.GetColor("_BaseColor"), Is.EqualTo(Color.green), "Later 2->4 growth must shield empty slot 2 from stale renderer-wide faux-bulb tint.");
							Assert.That(slot3AfterGrow.GetColor("_BaseColor"), Is.EqualTo(Color.magenta), "Growth must not overwrite an existing independent per-slot _BaseColor override.");
						}

						// Start with a 1-slot faux bulb, install an independent slot-0 _BaseColor (magenta),
						// then grow 1->2 while replacing slot 0 with a non-emissive material: magenta must stay intact.
						var slot0OverrideGo = new GameObject("Slot0OverrideStandalone");
						var slot0OverrideMr = slot0OverrideGo.AddComponent<MeshRenderer>();
						slot0OverrideMr.sharedMaterial = fauxBulbMat;
						slot0OverrideGo.transform.SetParent(lightGoA.transform, false);
						driverA.FadeTo(0f);
						yield return null;
						var customSlot0Color = new MaterialPropertyBlock();
						customSlot0Color.SetColor("_BaseColor", Color.magenta);
						slot0OverrideMr.SetPropertyBlock(customSlot0Color, 0);
						slot0OverrideMr.sharedMaterials = new[] { nonEmissiveMat, nonEmissiveMat2 };
						driverA.FadeTo(0.5f);
						yield return null;
						var slot0ColorAfterGrow = new MaterialPropertyBlock();
						slot0OverrideMr.GetPropertyBlock(slot0ColorAfterGrow, 0);
						if (nonEmissiveMat.HasProperty("_BaseColor")) {
							Assert.That(slot0ColorAfterGrow.GetColor("_BaseColor"), Is.EqualTo(Color.magenta), "Independent slot-0 _BaseColor must not be overwritten when slot 0 becomes non-emissive during growth.");
						}

						// Start with [null, fauxBulb], hide when off, shrink to [], then assign [bodyMat]: renderer must be visible again.
						var emptyShrinkGo = new GameObject("EmptyShrinkStandalone");
						var emptyShrinkMr = emptyShrinkGo.AddComponent<MeshRenderer>();
						emptyShrinkMr.sharedMaterials = new Material[] { null, fauxBulbMat };
						emptyShrinkGo.transform.SetParent(lightGoA.transform, false);
						driverA.FadeTo(0f);
						yield return null;
						Assert.That(emptyShrinkMr.enabled, Is.False, "[null, fauxBulb] should hide renderer when off.");
						emptyShrinkMr.sharedMaterials = Array.Empty<Material>();
						driverA.FadeTo(0f);
						yield return null;
						Assert.That(emptyShrinkMr.enabled, Is.True, "Shrinking [null, fauxBulb] to [] must restore renderer visibility.");
						emptyShrinkMr.sharedMaterials = new[] { bodyMat };
						driverA.FadeTo(0.6f);
						yield return null;
						Assert.That(emptyShrinkMr.enabled, Is.True, "Re-assigning a hybrid material after [] must keep the renderer visible.");
					}

					// Now shrink 2->1 on a hybrid renderer while a renderer-wide block already exists: lamp updates must stay on slot 0 and not freeze.
					var shrinkGo = new GameObject("ShrinkStandalone");
					var shrinkMr = shrinkGo.AddComponent<MeshRenderer>();
					shrinkMr.sharedMaterials = new[] { bodyMat, nonEmissiveMat };
					shrinkGo.transform.SetParent(lightGoA.transform, false);
					driverA.FadeTo(0.3f);
					yield return null;
					var wholeCustom = new MaterialPropertyBlock();
					wholeCustom.SetFloat("_WholeCustomTag", 99f);
					shrinkMr.SetPropertyBlock(wholeCustom);
					shrinkMr.sharedMaterials = new[] { bodyMat };
					driverA.FadeTo(0.8f);
					yield return null;
					var shrinkSlot0 = new MaterialPropertyBlock();
					var shrinkWhole = new MaterialPropertyBlock();
					shrinkMr.GetPropertyBlock(shrinkSlot0, 0);
					shrinkMr.GetPropertyBlock(shrinkWhole);
					Assert.That(shrinkWhole.GetFloat("_WholeCustomTag"), Is.EqualTo(99f).Within(1e-4f), "Shrinking 2->1 must preserve an existing renderer-wide property block.");
					Assert.That(shrinkSlot0.GetFloat("_InsertLampLevel"), Is.EqualTo(0.8f).Within(1e-4f), "Shrinking 2->1 with an existing renderer-wide block must keep updating slot 0 so lamp output does not freeze.");

					// Disabled API-controlled insert swapping body shader (hybrid -> non-hybrid -> hybrid) must not let parent relight it.
					replacementControl.SetLampIntensity(0f);
					yield return null;
					replacementControl.enabled = false;
					mr.sharedMaterials = new[] { nonEmissiveMat, coverMat };
					driverB.FadeTo(0.9f);
					yield return null;
					mr.sharedMaterials = new[] { bodyMat, coverMat };
					driverB.FadeTo(0.95f);
					yield return null;
					mr.GetPropertyBlock(bodyBlock, 0);
					Assert.That(bodyBlock.GetFloat("_InsertLampLevel"), Is.Zero.Within(1e-4f), "Parent lamp must not relight a disabled API-controlled insert after a body shader swap.");
				}

				Assert.That(mr.sharedMaterials[0], Is.SameAs(bodyMat));
				Assert.That(mr.sharedMaterials[1], Is.SameAs(coverMat));
				Assert.That(bodyMat.GetFloat("_InsertLampLevel"), Is.EqualTo(1f), "Shared body material must never be mutated.");
			} finally {
				DestroyTrackedObjects();
			}

			yield return new ExitPlayMode();
			Assert.That(Application.isPlaying, Is.False);
		}

		[UnityTest]
		public IEnumerator RuntimeMaterialSwapsCoverProjectionThicknessAndDisableStayClean()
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

				var bodyMatA = Track(new Material(bodyShader) { name = "Swap Body A" });
				bodyMatA.SetFloat("_InsertLuminosity", 5f);
				var bodyMatB = Track(new Material(bodyShader) { name = "Swap Body B" });
				bodyMatB.SetFloat("_InsertLuminosity", 9f);
				var nonHybridMat = Track(new Material(Shader.Find("Standard") ?? bodyShader) { name = "Non-Hybrid Body" });
				var coverMatA = Track(new Material(coverShader) { name = "Swap Cover A" });
				var coverMatB = Track(new Material(coverShader) { name = "Swap Cover B" });
				var pfNormal = Track(new Texture2D(4, 4, TextureFormat.RGBA32, false));
				var pfMat = Track(new Material(bodyShader) { name = "Swap PF Mat" });
				pfMat.SetTexture("_NormalMap", pfNormal);
				var pfMesh = Track(CreatePlanarPlayfieldMesh());

				var root = Track(new GameObject("Swap Test"));
				root.SetActive(false);
				root.AddComponent<TableComponent>();
				root.AddComponent<TestLampGamelogicEngine>();
				root.AddComponent<Player>();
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
				yield return null;
				yield return null;

				Assert.That(mr.sharedMaterials[0], Is.SameAs(bodyMatA));
				Assert.That(mr.sharedMaterials[1], Is.SameAs(coverMatA));

				var coverBlock = new MaterialPropertyBlock();
				mr.GetPropertyBlock(coverBlock, 1);
				Assert.That(coverBlock.GetTexture("_CoverNormalMap"), Is.SameAs(pfNormal));
				Assert.That(coverBlock.GetFloat("_InsertLampTint"), Is.EqualTo(0.5f).Within(1e-4f));

				// Unchanged UpdateCover(false) performs 0 writes.
				InsertLightManager.ResetCounters();
				insert.UpdateCover(false);
				Assert.That(InsertLightManager.CoverWriteCount, Is.Zero);

				// Toggling UsePlayfieldNormals off and back on composes slot 1 into a single write with cover tint preserved.
				InsertLightManager.ResetCounters();
				insert.UsePlayfieldNormals = false;
				yield return null;
				Assert.That(InsertLightManager.CoverWriteCount, Is.EqualTo(1), "Disabling playfield normals must compose projection removal, thickness, and tint into 1 slot 1 write.");
				mr.GetPropertyBlock(coverBlock, 1);
				Assert.That(coverBlock.GetTexture("_CoverNormalMap"), Is.Null, "Disabling playfield normals must clear projected normal map from slot 1.");
				Assert.That(coverBlock.GetFloat("_CoverThickness"), Is.GreaterThan(0f));
				Assert.That(coverBlock.GetFloat("_InsertLampTint"), Is.EqualTo(0.5f).Within(1e-4f));

				InsertLightManager.ResetCounters();
				insert.UsePlayfieldNormals = true;
				yield return null;
				Assert.That(InsertLightManager.CoverWriteCount, Is.EqualTo(1), "Enabling playfield normals must coalesce cover projection and tint into 1 slot 1 write.");
				mr.GetPropertyBlock(coverBlock, 1);
				Assert.That(coverBlock.GetTexture("_CoverNormalMap"), Is.SameAs(pfNormal));
				Assert.That(coverBlock.GetFloat("_InsertLampTint"), Is.EqualTo(0.5f).Within(1e-4f));

				// Swapping body and cover materials at runtime keeps shared references (0 clones) and updates MPBs cleanly.
				mr.sharedMaterials = new[] { bodyMatB, coverMatB };
				insert.RefreshCover();
				yield return null;
				Assert.That(mr.sharedMaterials[0], Is.SameAs(bodyMatB));
				Assert.That(mr.sharedMaterials[1], Is.SameAs(coverMatB));
				mr.GetPropertyBlock(coverBlock, 1);
				Assert.That(coverBlock.GetFloat("_InsertLampTint"), Is.EqualTo(0.5f).Within(1e-4f));

				// Swapping cover material directly during an active fade (without calling RefreshCover) must sync cover
				// thickness and tint automatically while preserving unrelated slot-1 overrides when playfield normals are off.
				insert.UsePlayfieldNormals = false;
				yield return null;
				mr.GetPropertyBlock(coverBlock, 1);
				coverBlock.SetFloat("_CustomCoverTag", 12.5f);
				mr.SetPropertyBlock(coverBlock, 1);
				control.FadeSpeedUp = 2f;
				control.SetLampIntensity(0f);
				yield return null;
				control.SetLampIntensity(1f);
				mr.sharedMaterials = new[] { bodyMatB, coverMatA };
				control.FlushFromManager();
				Assert.That(insert.CoverMaterial, Is.SameAs(coverMatA), "Active fade flush must automatically sync a raw cover material swap.");
				mr.GetPropertyBlock(coverBlock, 1);
				Assert.That(coverBlock.GetFloat("_CoverThickness"), Is.GreaterThan(0f));
				Assert.That(coverBlock.GetFloat("_CustomCoverTag"), Is.EqualTo(12.5f).Within(1e-4f), "Raw cover swap with playfield normals disabled must preserve unrelated slot-1 overrides.");

				// Swapping away from an actively projected cover to a non-projection shader must also preserve unrelated slot-1 overrides.
				var nonProjectionCoverShader = Shader.Find("HDRP/Lit") ?? Shader.Find("Universal Render Pipeline/Lit");
				if (nonProjectionCoverShader != null) {
					var nonProjectionCoverMat = Track(new Material(nonProjectionCoverShader) { name = "Non-Projection Cover" });
					insert.UsePlayfieldNormals = true;
					yield return null;
					mr.GetPropertyBlock(coverBlock, 1);
					coverBlock.SetFloat("_CustomProjectedCoverTag", 25f);
					mr.SetPropertyBlock(coverBlock, 1);
					mr.sharedMaterials = new[] { bodyMatB, nonProjectionCoverMat };
					control.FlushFromManager();
					Assert.That(insert.CoverMaterial, Is.SameAs(nonProjectionCoverMat));
					mr.GetPropertyBlock(coverBlock, 1);
					Assert.That(coverBlock.GetFloat("_CustomProjectedCoverTag"), Is.EqualTo(25f).Within(1e-4f), "Swapping from an actively projected cover to a non-projection shader must preserve unrelated slot-1 overrides.");

					// Disabling playfield normals on a cover material with an authored _CoverNormalMap restores it in-place without wiping unrelated slot-1 overrides,
					// and a subsequent cover swap while normals stay off reconciles to the second cover's authored normal map while steady updates do 0 writes.
					var authoredCoverNormal = Track(new Texture2D(4, 4, TextureFormat.RGBA32, false));
					var authoredCoverNormalB = Track(new Texture2D(4, 4, TextureFormat.RGBA32, false));
					var authoredNormalCoverMat = Track(new Material(coverShader) { name = "Authored Normal Cover A" });
					authoredNormalCoverMat.SetTexture("_CoverNormalMap", authoredCoverNormal);
					var authoredNormalCoverMatB = Track(new Material(coverShader) { name = "Authored Normal Cover B" });
					authoredNormalCoverMatB.SetTexture("_CoverNormalMap", authoredCoverNormalB);
					mr.sharedMaterials = new[] { bodyMatB, authoredNormalCoverMat };
					insert.RefreshCover();
					yield return null;
					mr.GetPropertyBlock(coverBlock, 1);
					coverBlock.SetFloat("_CustomAuthoredCoverTag", 44f);
					mr.SetPropertyBlock(coverBlock, 1);
					insert.UsePlayfieldNormals = false;
					yield return null;
					mr.GetPropertyBlock(coverBlock, 1);
					Assert.That(coverBlock.GetTexture("_CoverNormalMap"), Is.SameAs(authoredCoverNormal), "Disabling playfield normals on a cover with an authored normal map must restore it in place.");
					Assert.That(coverBlock.GetFloat("_CustomAuthoredCoverTag"), Is.EqualTo(44f).Within(1e-4f), "In-place cover projection restore must preserve unrelated slot-1 overrides.");

					InsertLightManager.ResetCounters();
					insert.UpdateCover(false);
					Assert.That(InsertLightManager.CoverWriteCount, Is.Zero, "Steady UpdateCover(false) after in-place cover projection restore must perform 0 writes.");

					mr.sharedMaterials = new[] { bodyMatB, authoredNormalCoverMatB };
					control.FlushFromManager();
					mr.GetPropertyBlock(coverBlock, 1);
					Assert.That(coverBlock.GetTexture("_CoverNormalMap"), Is.SameAs(authoredCoverNormalB), "Swapping to a second cover while playfield normals remain off must reconcile to the second cover's authored normal map.");
					Assert.That(coverBlock.GetFloat("_CustomAuthoredCoverTag"), Is.EqualTo(44f).Within(1e-4f), "Reconciling a second cover's authored normal map must preserve unrelated slot-1 overrides.");

					// In-place edit to the same cover material's normal map (including clearing to null) must reconcile on RefreshCover().
					authoredNormalCoverMatB.SetTexture("_CoverNormalMap", authoredCoverNormal);
					insert.RefreshCover();
					mr.GetPropertyBlock(coverBlock, 1);
					Assert.That(coverBlock.GetTexture("_CoverNormalMap"), Is.SameAs(authoredCoverNormal), "In-place edit to cover normal map must reconcile on RefreshCover() while playfield normals remain off.");
					Assert.That(coverBlock.GetFloat("_CustomAuthoredCoverTag"), Is.EqualTo(44f).Within(1e-4f), "In-place cover normal reconciliation must preserve unrelated slot-1 overrides.");

					authoredNormalCoverMatB.SetTexture("_CoverNormalMap", null);
					insert.RefreshCover();
					mr.GetPropertyBlock(coverBlock, 1);
					Assert.That(coverBlock.GetTexture("_CoverNormalMap"), Is.Null, "Removing the authored normal map on the same cover material must clear the stale normal map override on RefreshCover().");

					insert.UsePlayfieldNormals = true;
					mr.sharedMaterials = new[] { bodyMatB, coverMatB };
					insert.RefreshCover();
					yield return null;
				}
				control.FadeSpeedUp = 0.05f;
				control.ReleaseApiControl();
				yield return null;

				// Packaged insert (no generated Outline) updates cover thickness cleanly via RestorePackagedCoverThickness.
				var packagedMesh = Track(CreateTwoSubmeshPackagedMesh());
				var packagedGo = new GameObject("PackagedInsert");
				packagedGo.SetActive(false);
				packagedGo.transform.SetParent(root.transform, false);
				var packagedInsert = packagedGo.AddComponent<InsertComponent>();
				packagedInsert.UseImportedMesh(true);
				packagedGo.GetComponent<MeshFilter>().sharedMesh = packagedMesh;
				var packagedMr = packagedGo.GetComponent<MeshRenderer>();
				packagedMr.sharedMaterials = new[] { bodyMatB, coverMatB };
				packagedGo.SetActive(true);
				packagedInsert.RestorePackagedCoverThickness(7.5f);
				yield return null;
				Assert.That(packagedInsert.Outline, Is.Null);
				packagedMr.GetPropertyBlock(coverBlock, 1);
				Assert.That(coverBlock.GetFloat("_CoverThickness"), Is.EqualTo(7.5f).Within(1e-4f));

				// Swapping to a non-hybrid material clears cover tint cleanly.
				if (!nonHybridMat.HasProperty("_InsertLuminosity")) {
					mr.sharedMaterials = new[] { nonHybridMat, coverMatB };
					control.NotifyMaterialsChanged();
					yield return null;
					mr.GetPropertyBlock(coverBlock, 1);
					Assert.That(coverBlock.GetFloat("_InsertLampTint"), Is.Zero.Within(1e-4f));
				}

				// Disabling InsertLightComponent clears cover tint and unregisters cleanly.
				control.enabled = false;
				yield return null;
				mr.GetPropertyBlock(coverBlock, 1);
				Assert.That(coverBlock.GetFloat("_InsertLampTint"), Is.Zero.Within(1e-4f));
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

				// External SpillLight toggle is reconciled on both queued lamp events and explicit Apply().
				spill2.enabled = true;
				player.SetLamp("10", 0f);
				yield return null;
				Assert.That(spill2.enabled, Is.False);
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
			// then verify surviving-insert re-registration, LightComponent preview-cache deduplication, and zero material clones.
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

				InsertLightManager.InitializeSurvivingInsertsOnPlayModeEntry();
				yield return null;

				Assert.That(mr.sharedMaterials[0], Is.SameAs(bodyMat), "Play Mode must share authored body material without cloning.");
				Assert.That(mr.sharedMaterials[1], Is.SameAs(coverMat), "Play Mode must share authored cover material without cloning.");
				var materials = (ICollection)typeof(LightComponent).GetField("_materials", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(driver);
				Assert.That(materials.Count, Is.EqualTo(1), "Play Mode Awake must clear prior EditMode preview entries.");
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

		private static Mesh CreateTwoSubmeshPackagedMesh()
		{
			var mesh = new Mesh { name = "Test Packaged Insert" };
			mesh.vertices = new[] {
				new Vector3(-0.02f, 0f, -0.02f),
				new Vector3(0.02f, 0f, -0.02f),
				new Vector3(0.02f, 0f, 0.02f),
				new Vector3(-0.02f, 0f, 0.02f),
			};
			mesh.uv = new[] {
				new Vector2(0f, 0f),
				new Vector2(1f, 0f),
				new Vector2(1f, 1f),
				new Vector2(0f, 1f),
			};
			mesh.subMeshCount = 2;
			mesh.SetTriangles(new[] { 0, 2, 1, 0, 3, 2 }, 0);
			mesh.SetTriangles(new[] { 0, 2, 1, 0, 3, 2 }, 1);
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
