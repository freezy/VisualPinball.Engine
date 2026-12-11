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
				control.FadeSpeedDown = 0.15f;
				control.FadeSpeedUp = 0.15f;
				player.SetLamp("63", 0f);
				player.SetLamp("70", 0f);
				yield return null;
				Assert.That(InsertLightManager.ActiveFadeCount, Is.EqualTo(1), "Fade down must register in ActiveFadeCount on flush.");
				mr.GetPropertyBlock(bodyBlock, 0);
				Assert.That(bodyBlock.GetFloat("_InsertLampLevel"), Is.LessThan(1f), "Fade down must begin decreasing level on first frame.");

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
