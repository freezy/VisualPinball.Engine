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
using System.Collections;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using VisualPinball.Engine.Test.Test;
using VisualPinball.Engine.Test.VPT.Plunger;
using VisualPinball.Engine.VPT.Plunger;
using VisualPinball.Engine.VPT.Table;
using VisualPinball.Unity.Editor;
using Object = UnityEngine.Object;

namespace VisualPinball.Unity.Test
{
	public class PlungerTests
	{
		[TearDown]
		public void LeaveTheSceneUnmodified()
		{
			// Importing a table marks the test runner's scene as modified, and the editor would ask to save it when the run ends.
			var scene = SceneManager.GetActiveScene();
			if (scene.isDirty && string.IsNullOrEmpty(scene.path)) {
				EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
			}
		}

		[Test]
		public void ShouldWriteImportedPlungerData()
		{
			const string tmpFileName = "ShouldWritePlungerData.vpx";
			var go = VpxImportEngine.ImportIntoScene(VpxPath.Plunger, options: ConvertOptions.SkipNone);
			var ta = go.GetComponent<TableComponent>();
			ta.TableContainer.Export(tmpFileName);

			var writtenTable = FileTableContainer.Load(tmpFileName);
			PlungerDataTests.ValidatePlungerData1(writtenTable.Plunger("Plunger1").Data, false);
			PlungerDataTests.ValidatePlungerData2(writtenTable.Plunger("Plunger2").Data);

			File.Delete(tmpFileName);
			Object.DestroyImmediate(go);
		}

		[UnityTest]
		public IEnumerator PackageRestoresRodAndSpringDeformation()
		{
			var name = "PlungerPackagingTest-" + Guid.NewGuid().ToString("N");
			var path = Path.Combine(Path.GetTempPath(), name + ".vpe");
			var source = new GameObject("Table");
			var material = new Material(Shader.Find("Standard"));
			var baked = new Mesh();
			Mesh rodMesh = null;
			Mesh springMesh = null;
			GameObject editor = null;
			GameObject runtime = null;
			try {
				var table = source.AddComponent<TableComponent>();
				var plunger = new GameObject("Plunger");
				plunger.transform.SetParent(source.transform, false);
				var settings = plunger.AddComponent<PlungerComponent>();
				var collider = plunger.AddComponent<PlungerColliderComponent>();
				collider.Stroke = 60f;
				collider.ParkPosition = 0.3f;
				var rod = new GameObject("Rod");
				rod.transform.SetParent(plunger.transform, false);
				rod.AddComponent<PlungerRodMeshComponent>().TipShape = "0 .34; 2 .6; 5 .7";
				var spring = new GameObject("Spring");
				spring.transform.SetParent(plunger.transform, false);
				spring.AddComponent<PlungerSpringMeshComponent>().SpringLoops = 5f;
				var data = settings.CopyDataTo(settings.InstantiateData(), null, null, false);
				var generator = new PlungerMeshGenerator(data);
				rodMesh = AddPlungerMesh(rod, generator, PlungerMeshGenerator.Rod, material);
				springMesh = AddPlungerMesh(spring, generator, PlungerMeshGenerator.Spring, material);
				new PackageWriter(source).WritePackageSync(path);

				var editorImport = new PackageReader(path).ImportIntoScene(name);
				while (!editorImport.IsCompleted) yield return null;
				editorImport.GetAwaiter().GetResult();
				editor = Object.FindObjectsByType<TableComponent>(FindObjectsInactive.Include, FindObjectsSortMode.None)
					.Single(t => t != table).gameObject;

				var runtimeImport = new RuntimePackageReader(path).ImportIntoScene();
				while (!runtimeImport.IsCompleted) yield return null;
				runtime = runtimeImport.GetAwaiter().GetResult();

				foreach (var imported in new[] { editor, runtime }) {
					var importedPlunger = imported.GetComponentInChildren<PlungerComponent>();
					AssertDeforms(importedPlunger, importedPlunger.GetComponentInChildren<PlungerRodMeshComponent>(), rodMesh, baked);
					importedPlunger.UpdateParkPosition(collider.ParkPosition);
					AssertDeforms(importedPlunger, importedPlunger.GetComponentInChildren<PlungerSpringMeshComponent>(), springMesh, baked);
				}
			} finally {
				if (editor) Object.DestroyImmediate(editor);
				if (runtime) Object.DestroyImmediate(runtime);
				Object.DestroyImmediate(source);
				Object.DestroyImmediate(material);
				Object.DestroyImmediate(baked);
				if (rodMesh) Object.DestroyImmediate(rodMesh);
				if (springMesh) Object.DestroyImmediate(springMesh);
				AssetDatabase.DeleteAsset("Assets/Resources/" + name);
				File.Delete(path);
			}
		}

		private static Mesh AddPlungerMesh(GameObject part, PlungerMeshGenerator generator, string id, Material material)
		{
			var mesh = generator.GetMesh(9f, id).ToUnityMesh(id);
			part.AddComponent<MeshFilter>().sharedMesh = mesh;
			var renderer = part.AddComponent<SkinnedMeshRenderer>();
			renderer.sharedMesh = mesh;
			renderer.sharedMaterial = material;
			return mesh;
		}

		private static void AssertDeforms(PlungerComponent plunger, PlungerMeshComponent part, Mesh source, Mesh baked)
		{
			var renderer = part.GetComponent<SkinnedMeshRenderer>();
			Assert.That(renderer, Is.Not.Null);
			Assert.That(part.GetComponent<MeshRenderer>(), Is.Null);
			Assert.That(renderer.sharedMesh.vertexCount, Is.EqualTo(source.vertexCount));
			Assert.That(renderer.sharedMesh.bounds.center.y, Is.EqualTo(source.bounds.center.y).Within(1e-6));
			Assert.That(renderer.sharedMesh.blendShapeCount, Is.EqualTo(1));
			Assert.That(renderer.GetBlendShapeWeight(0), Is.EqualTo(0.3f).Within(1e-6));
			var expectedDeltas = new Vector3[source.vertexCount];
			source.GetBlendShapeFrameVertices(0, source.GetBlendShapeFrameCount(0) - 1, expectedDeltas, null, null);
			Assert.That(expectedDeltas[0].z, Is.GreaterThan(0f));
			plunger.UpdateParkPosition(0f);
			renderer.BakeMesh(baked);
			var atRest = baked.vertices[0];
			plunger.UpdateParkPosition(1f);
			renderer.BakeMesh(baked);
			Assert.That(baked.vertices[0].z - atRest.z, Is.EqualTo(expectedDeltas[0].z).Within(1e-5));
		}

		#region Knob

		private const float VpxPerMeter = 1852.71f;

		[Test]
		public void KnobTravelsWithTheTipOfTheRod()
		{
			var plunger = CreatePlunger("Plunger", out var root, out var playfield, 80f, 0.5f / 3f);
			Mesh rod = null;
			try {
				var knob = CreateKnob(playfield.transform, new Vector3(0.1f, 0.2f, 0.3f));
				plunger.Knob = knob;

				// what the rod's mesh does with the animation value
				var data = plunger.CopyDataTo(plunger.InstantiateData(), null, null, false);
				rod = new PlungerMeshGenerator(data).GetMesh(0f, PlungerMeshGenerator.Rod).ToUnityMesh("rod");
				var deltas = new Vector3[rod.vertexCount];
				rod.GetBlendShapeFrameVertices(0, rod.GetBlendShapeFrameCount(0) - 1, deltas, null, null);
				var tip = deltas[0];
				Assert.That(tip.z, Is.GreaterThan(0f));

				var rest = RestValue(80f, 0.5f / 3f);
				Assert.That(rest, Is.EqualTo(21f / 26f).Within(1e-6));
				var authored = knob.localPosition;
				foreach (var value in new[] { rest, 0f, 25f / 26f, 0.5f, rest }) {
					plunger.UpdateAnimationValue(value);
					var moved = knob.localPosition - authored;
					Assert.That(moved.x, Is.EqualTo(0f).Within(1e-6), $"x at {value}");
					Assert.That(moved.y, Is.EqualTo(0f).Within(1e-6), $"y at {value}");
					Assert.That(moved.z, Is.EqualTo((value - rest) * tip.z).Within(1e-6), $"z at {value}");
				}

				// fully pulled, it is 21 of the stroke's 25 frames behind where it rests
				plunger.UpdateAnimationValue(0f);
				Assert.That(knob.localPosition.z - authored.z, Is.EqualTo(-PulledTravel(80f, 0.5f / 3f)).Within(1e-6));
				Assert.That(PulledTravel(80f, 0.5f / 3f), Is.EqualTo(21f / 25f * 80f / VpxPerMeter).Within(1e-7));
			} finally {
				Object.DestroyImmediate(root);
				if (rod) Object.DestroyImmediate(rod);
			}
		}

		[Test]
		public void KnobOutsideThePlayfieldKeepsTheDirectionItWasAuthoredWith()
		{
			var shooter = CreatePlunger("Shooter", out var root, out var playfield, 80f, 0.5f / 3f);
			try {
				// a table that stands somewhere, with a playfield that was turned in the editor
				root.transform.SetPositionAndRotation(new Vector3(1f, 2f, 3f), Quaternion.Euler(0f, 40f, 0f));
				playfield.transform.localRotation = Quaternion.Euler(0f, 15f, 0f);
				playfield.RenderSlope = 3.6f;
				var second = AddPlunger("Second", playfield.transform, 60f, 0.3f);
				second.transform.localPosition = new Vector3(0.2f, 0f, 0.1f);
				second.transform.localRotation = Quaternion.Euler(0f, 90f, 0f);

				var cabinet = new GameObject("Cabinet").transform;
				cabinet.SetParent(root.transform, false);
				cabinet.localRotation = Quaternion.Euler(10f, 180f, 0f);
				cabinet.localScale = new Vector3(2f, 0.5f, 1.5f);
				var outside = CreateKnob(cabinet, new Vector3(0.1f, 0.2f, 0.3f));
				var inside = CreateKnob(playfield.transform, new Vector3(-0.1f, 0.05f, 0.2f));
				shooter.Knob = outside;
				second.Knob = inside;

				var authoredPull = shooter.transform.TransformVector(Vector3.back);
				var outsideAuthored = outside.position;
				var outsideAuthoredLocal = outside.localPosition;

				// what the playfield does when the game starts
				playfield.ApplyRenderSlope();
				var tiltedPull = shooter.transform.TransformVector(Vector3.back);
				Assert.That(Vector3.Angle(authoredPull, tiltedPull), Is.GreaterThan(1f));
				var insideAtRest = inside.position;

				// at rest, the knobs are where they were placed
				shooter.UpdateAnimationValue(RestValue(80f, 0.5f / 3f));
				second.UpdateAnimationValue(RestValue(60f, 0.3f));
				AssertVector(outside.position, outsideAuthored, "outside knob at rest");
				AssertVector(inside.position, insideAtRest, "inside knob at rest");

				// the knob on the cabinet slides the way the plunger pointed in the editor
				shooter.UpdateAnimationValue(0f);
				AssertVector(outside.position - outsideAuthored, authoredPull * PulledTravel(80f, 0.5f / 3f), "outside knob pulled");
				AssertVector(inside.position, insideAtRest, "the other plunger's knob");

				// the knob on the playfield is tilted with the plunger
				second.UpdateAnimationValue(0f);
				AssertVector(inside.position - insideAtRest, second.transform.TransformVector(Vector3.back) * PulledTravel(60f, 0.3f), "inside knob pulled");
				AssertVector(outside.position - outsideAuthored, authoredPull * PulledTravel(80f, 0.5f / 3f), "outside knob, after the other plunger moved");

				// and back
				shooter.UpdateAnimationValue(RestValue(80f, 0.5f / 3f));
				second.UpdateAnimationValue(RestValue(60f, 0.3f));
				AssertVector(outside.localPosition, outsideAuthoredLocal, "outside knob back at rest");
				AssertVector(inside.position, insideAtRest, "inside knob back at rest");
			} finally {
				Object.DestroyImmediate(root);
			}
		}

		[Test]
		public void KnobAxisAndTravelCorrectAKnobThatIsNotParallel()
		{
			var plunger = CreatePlunger("Plunger", out var root, out var playfield, 80f, 0.5f / 3f);
			try {
				// a cabinet that is scaled unevenly skews what stands turned in it
				var cabinet = new GameObject("Cabinet").transform;
				cabinet.SetParent(root.transform, false);
				cabinet.localScale = new Vector3(2f, 0.5f, 1.5f);
				var knob = CreateKnob(cabinet, new Vector3(0.1f, 0.2f, 0.3f));
				// its shaft is off the plunger's line, and its z axis points away from the player
				knob.localRotation = Quaternion.Euler(-10f, 0f, 0f);
				knob.localScale = new Vector3(3f, 3f, 3f);
				plunger.Knob = knob;
				plunger.KnobAxis = PlungerKnobAxis.Z;
				var authored = knob.position;
				var rest = RestValue(80f, 0.5f / 3f);
				var travel = PulledTravel(80f, 0.5f / 3f);
				// where the knob's mesh has its axes
				var shaft = knob.TransformVector(Vector3.forward).normalized;
				Assert.That(Vector3.Angle(shaft, knob.forward), Is.GreaterThan(1f));

				plunger.UpdateAnimationValue(rest);
				plunger.UpdateAnimationValue(0f);
				AssertVector(knob.position - authored, -shaft * travel, "along the knob's z axis, towards the player");

				plunger.KnobAxis = PlungerKnobAxis.Y;
				plunger.UpdateAnimationValue(0.5f);
				var moved = knob.position - authored;
				Assert.That(moved.magnitude, Is.GreaterThan(0.01f));
				Assert.That(Vector3.Cross(moved, knob.TransformVector(Vector3.up).normalized).magnitude, Is.EqualTo(0f).Within(1e-6), "along the knob's y axis");

				plunger.KnobAxis = PlungerKnobAxis.Plunger;
				plunger.KnobTravel = -0.5f;
				plunger.UpdateAnimationValue(0f);
				AssertVector(knob.position - authored, Vector3.forward * (travel * 0.5f), "half as far, the other way");

				// tuned while the plunger is held: it doesn't wait for the rod to move
				plunger.KnobTravel = 1f;
				plunger.UpdateAnimationValue(0f);
				AssertVector(knob.position - authored, Vector3.back * travel, "travel changed at a standstill");
				plunger.KnobAxis = PlungerKnobAxis.Z;
				plunger.UpdateAnimationValue(0f);
				AssertVector(knob.position - authored, -shaft * travel, "axis changed at a standstill");
			} finally {
				Object.DestroyImmediate(root);
			}
		}

		[Test]
		public void KnobThatIsUnlinkedDestroyedOrWrongIsLeftAlone()
		{
			var plunger = CreatePlunger("Plunger", out var root, out var playfield, 80f, 0.5f / 3f);
			try {
				var rest = RestValue(80f, 0.5f / 3f);
				var knob = CreateKnob(root.transform, new Vector3(0.1f, 0.2f, 0.3f));
				var authored = knob.localPosition;

				// no knob: nothing to move
				plunger.UpdateAnimationValue(rest);
				plunger.UpdateAnimationValue(0f);
				AssertVector(knob.localPosition, authored, "not linked");

				// linked while pulled: the next movement takes it along
				plunger.Knob = knob;
				plunger.UpdateAnimationValue(0.5f);
				Assert.That(knob.localPosition.z, Is.LessThan(authored.z));

				// unlinked while the plunger is held: back to where it rests, without waiting for the rod to move
				plunger.Knob = null;
				plunger.UpdateAnimationValue(0.5f);
				AssertVector(knob.localPosition, authored, "unlinked");

				// linked while the plunger is held: it joins the rod right away
				plunger.Knob = knob;
				plunger.UpdateAnimationValue(0.5f);
				Assert.That(authored.z - knob.localPosition.z, Is.EqualTo((rest - 0.5f) * 26f / 25f * 80f / VpxPerMeter).Within(1e-6));
				plunger.Knob = null;
				plunger.UpdateAnimationValue(0f);
				AssertVector(knob.localPosition, authored, "unlinked again");

				// destroyed while linked
				plunger.Knob = knob;
				plunger.UpdateAnimationValue(0.5f);
				Object.DestroyImmediate(knob.gameObject);
				Assert.DoesNotThrow(() => plunger.UpdateAnimationValue(0f));

				// the plunger's own parent can't be its knob
				var playfieldAuthored = playfield.transform.localPosition;
				var plungerAuthored = plunger.transform.localPosition;
				plunger.Knob = playfield.transform;
				plunger.UpdateAnimationValue(0.5f);
				plunger.Knob = plunger.transform;
				plunger.UpdateAnimationValue(0f);
				AssertVector(playfield.transform.localPosition, playfieldAuthored, "playfield");
				AssertVector(plunger.transform.localPosition, plungerAuthored, "plunger");

				// a stroke of a single frame doesn't move the rod, nor the knob
				var shortPlunger = AddPlunger("Short", playfield.transform, 2f, 0.5f / 3f);
				var shortKnob = CreateKnob(root.transform, authored);
				shortPlunger.Knob = shortKnob;
				shortPlunger.UpdateAnimationValue(0.5f);
				AssertVector(shortKnob.localPosition, authored, "single frame");
			} finally {
				Object.DestroyImmediate(root);
			}
		}

		[UnityTest]
		public IEnumerator PackageRestoresTheKnob()
		{
			var name = "PlungerKnobPackagingTest-" + Guid.NewGuid().ToString("N");
			var path = Path.Combine(Path.GetTempPath(), name + ".vpe");
			var source = new GameObject("Table");
			GameObject editor = null;
			GameObject runtime = null;
			try {
				var table = source.AddComponent<TableComponent>();
				var shooter = AddPlunger("Shooter", source.transform, 80f, 0.5f / 3f);
				var kickback = AddPlunger("Kickback", source.transform, 60f, 0.3f);
				var cabinet = new GameObject("Cabinet").transform;
				cabinet.SetParent(source.transform, false);
				var knob = CreateKnob(cabinet, new Vector3(0.1f, 0.2f, 0.3f));
				shooter.Knob = knob;
				shooter.KnobAxis = PlungerKnobAxis.Y;
				shooter.KnobTravel = -0.75f;

				// a plunger without a knob stores what it stored before there were knobs
				Assert.That(kickback.PackReferences(source.transform, new PackagedRefs(source.transform), null), Is.Null);
				Assert.That(System.Text.Encoding.UTF8.GetString(kickback.Pack()), Is.EqualTo("{\"width\":25.0,\"height\":20.0}"));

				new PackageWriter(source).WritePackageSync(path);

				var editorImport = new PackageReader(path).ImportIntoScene(name);
				while (!editorImport.IsCompleted) yield return null;
				editorImport.GetAwaiter().GetResult();
				editor = Object.FindObjectsByType<TableComponent>(FindObjectsInactive.Include, FindObjectsSortMode.None)
					.Single(t => t != table).gameObject;

				var runtimeImport = new RuntimePackageReader(path).ImportIntoScene();
				while (!runtimeImport.IsCompleted) yield return null;
				runtime = runtimeImport.GetAwaiter().GetResult();

				foreach (var imported in new[] { editor, runtime }) {
					var plungers = imported.GetComponentsInChildren<PlungerComponent>(true);
					var importedShooter = plungers.Single(p => p.name == "Shooter");
					Assert.That(importedShooter.Knob, Is.Not.Null);
					Assert.That(importedShooter.Knob.name, Is.EqualTo("Knob"));
					Assert.That(importedShooter.Knob.parent.name, Is.EqualTo("Cabinet"));
					Assert.That(importedShooter.Knob.IsChildOf(imported.transform), Is.True);
					Assert.That(importedShooter.KnobAxis, Is.EqualTo(PlungerKnobAxis.Y));
					Assert.That(importedShooter.KnobTravel, Is.EqualTo(-0.75f));

					var importedKickback = plungers.Single(p => p.name == "Kickback");
					Assert.That(importedKickback.Knob, Is.Null);
					Assert.That(importedKickback.KnobAxis, Is.EqualTo(PlungerKnobAxis.Plunger));
					Assert.That(importedKickback.KnobTravel, Is.EqualTo(1f));
				}
			} finally {
				if (editor) Object.DestroyImmediate(editor);
				if (runtime) Object.DestroyImmediate(runtime);
				Object.DestroyImmediate(source);
				AssetDatabase.DeleteAsset("Assets/Resources/" + name);
				File.Delete(path);
			}
		}

		[Test]
		public void KnobSettingsMissingFromAPackageKeepTheirDefaults()
		{
			var plunger = CreatePlunger("Plunger", out var root, out _, 80f, 0.5f / 3f);
			try {
				var refs = new PackagedRefs(root.transform);
				plunger.KnobTravel = 3f;
				plunger.UnpackReferences(System.Text.Encoding.UTF8.GetBytes("{\"knobRef\":{\"id\":null,\"type\":null}}"), root.transform, refs, null);
				Assert.That(plunger.Knob, Is.Null);
				Assert.That(plunger.KnobAxis, Is.EqualTo(PlungerKnobAxis.Plunger));
				Assert.That(plunger.KnobTravel, Is.EqualTo(1f));

				// a plunger that is packed without a knob has none when it is restored, whatever its prefab says
				var packed = plunger.Pack();
				plunger.Knob = root.transform.GetChild(0);
				plunger.KnobAxis = PlungerKnobAxis.Z;
				plunger.KnobTravel = 3f;
				plunger.Unpack(packed);
				Assert.That(plunger.Knob, Is.Null);
				Assert.That(plunger.KnobAxis, Is.EqualTo(PlungerKnobAxis.Plunger));
				Assert.That(plunger.KnobTravel, Is.EqualTo(1f));
			} finally {
				Object.DestroyImmediate(root);
			}
		}

		private static PlungerComponent CreatePlunger(string name, out GameObject root, out PlayfieldComponent playfield, float stroke, float parkPosition)
		{
			root = new GameObject("Table");
			var playfieldObject = new GameObject("Playfield");
			playfieldObject.transform.SetParent(root.transform, false);
			playfield = playfieldObject.AddComponent<PlayfieldComponent>();
			return AddPlunger(name, playfieldObject.transform, stroke, parkPosition);
		}

		private static PlungerComponent AddPlunger(string name, Transform parent, float stroke, float parkPosition)
		{
			var plungerObject = new GameObject(name);
			plungerObject.transform.SetParent(parent, false);
			var plunger = plungerObject.AddComponent<PlungerComponent>();
			var collider = plungerObject.AddComponent<PlungerColliderComponent>();
			collider.Stroke = stroke;
			collider.ParkPosition = parkPosition;
			return plunger;
		}

		private static Transform CreateKnob(Transform parent, Vector3 localPosition)
		{
			var knob = new GameObject("Knob").transform;
			knob.SetParent(parent, false);
			knob.localPosition = localPosition;
			return knob;
		}

		// the animation value the physics publishes while the plunger rests
		private static float RestValue(float stroke, float parkPosition)
		{
			var frames = (int)(stroke * 25f / 80f) + 1;
			return (float)(int)((1f - parkPosition) * (frames - 1) + 0.5f) / frames;
		}

		// how far the rod's tip travels from where it rests to fully pulled, in meters
		private static float PulledTravel(float stroke, float parkPosition)
		{
			var frames = (int)(stroke * 25f / 80f) + 1;
			return (float)(int)((1f - parkPosition) * (frames - 1) + 0.5f) / (frames - 1) * stroke / VpxPerMeter;
		}

		private static void AssertVector(Vector3 actual, Vector3 expected, string what)
		{
			Assert.That(Vector3.Distance(actual, expected), Is.LessThan(1e-5f), $"{what}: {actual:F6} instead of {expected:F6}");
		}

		#endregion
	}
}
