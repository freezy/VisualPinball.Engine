// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
// https://github.com/freezy/VisualPinball.Engine
//
// SPDX-License-Identifier: GPL-3.0-or-later

using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;

namespace VisualPinball.Unity.Test
{
	/// <summary>
	/// The generic cabinet: its size from the playfield, its meshes, and which parts a table gets.
	/// </summary>
	public class GenericCabinetTests
	{
		private const float Left = 0f, Right = 952f, Top = 0f, Bottom = 2162f;

		private GameObject _tableGo;
		private TableComponent _table;

		[SetUp]
		public void SetUp()
		{
			_tableGo = new GameObject("table");
			_tableGo.SetActive(false);
			_table = _tableGo.AddComponent<TableComponent>();
			var playfieldGo = new GameObject("playfield");
			playfieldGo.transform.SetParent(_tableGo.transform, false);
			var playfield = playfieldGo.AddComponent<PlayfieldComponent>();
			playfield.Left = Left;
			playfield.Right = Right;
			playfield.Top = Top;
			playfield.Bottom = Bottom;
			playfield.RenderSlope = 3.6f;
		}

		[TearDown]
		public void TearDown()
		{
			foreach (var filter in _tableGo.GetComponentsInChildren<MeshFilter>(true)) {
				// the primitives' meshes are built-in assets
				if (filter.sharedMesh != null && filter.sharedMesh.name.StartsWith("Generic")) {
					Object.DestroyImmediate(filter.sharedMesh);
				}
			}
			foreach (var renderer in _tableGo.GetComponentsInChildren<Renderer>(true)) {
				foreach (var material in renderer.sharedMaterials) {
					if (material != null && material.name.StartsWith("Generic")) {
						Object.DestroyImmediate(material);
					}
				}
			}
			Object.DestroyImmediate(_tableGo);
		}

		[Test]
		public void SizeFollowsThePlayfield()
		{
			var standard = GenericCabinetSize.For(0.514f, 1.168f, 0.72f, 0.93f);
			Assert.That(standard.IsValid, Is.True);
			Assert.That(standard.Width, Is.EqualTo(0.72f).Within(1e-4f));
			Assert.That(standard.Length, Is.GreaterThan(1.168f));
			Assert.That(standard.LockbarHeight, Is.EqualTo(0.93f));
			Assert.That(standard.TopBack, Is.GreaterThan(standard.TopFront));

			var widebody = GenericCabinetSize.For(0.648f, 1.168f, 0.72f, 0.93f);
			Assert.That(widebody.Width, Is.GreaterThan(standard.Width), "a wider playfield gets a wider body");
			Assert.That(widebody.Width, Is.GreaterThanOrEqualTo(0.648f + 2f * TableReferenceFrame.EstimatedLockbarSideMargin - 1e-4f));
		}

		[Test]
		public void BodyMeshSpansTheSizeAndFacesOut()
		{
			var size = GenericCabinetSize.For(0.514f, 1.168f, 0.72f, 0.93f);
			var mesh = GenericCabinetMesh.Body(size);
			try {
				var bounds = mesh.bounds;
				Assert.That(bounds.min.x, Is.EqualTo(-size.Width / 2f).Within(1e-4f));
				Assert.That(bounds.max.x, Is.EqualTo(size.Width / 2f).Within(1e-4f));
				Assert.That(bounds.min.y, Is.EqualTo(0f).Within(1e-4f), "the legs stand on the floor");
				Assert.That(bounds.max.y, Is.EqualTo(size.TopBack).Within(1e-4f));
				Assert.That(bounds.min.z, Is.EqualTo(0f).Within(1e-4f));
				Assert.That(bounds.max.z, Is.EqualTo(size.Length).Within(1e-4f));
				AssertFacesOut(mesh);
				AssertOpenAboveThePlayfield(mesh, size);
			} finally {
				Object.DestroyImmediate(mesh);
			}
		}

		[Test]
		public void BackboxStandsBehindThePlayfield()
		{
			var size = GenericCabinetSize.For(0.514f, 1.168f, 0.72f, 0.93f);
			var playfieldBack = GenericCabinetSize.LockbarDepth / 2f + TableReferenceFrame.EstimatedLockbarFrontMargin + 1.168f;
			Assert.That(size.BackboxFront, Is.GreaterThan(playfieldBack));
			Assert.That(size.BackboxBottom, Is.GreaterThan(size.TopFront).And.LessThan(size.TopBack));
		}

		[Test]
		public void BackboxStandsOnTheBackWithItsScreensInFront()
		{
			var size = GenericCabinetSize.For(0.514f, 1.168f, 0.72f, 0.93f);
			var mesh = GenericCabinetMesh.Backbox(size);
			try {
				Assert.That(mesh.bounds.min.y, Is.EqualTo(size.BackboxBottom).Within(1e-4f));
				Assert.That(mesh.bounds.max.z, Is.EqualTo(size.Length).Within(1e-4f));
				AssertFacesOut(mesh);
			} finally {
				Object.DestroyImmediate(mesh);
			}
			size.Backglass(out var glass, out var glassSize);
			size.Dmd(out var dmd, out var dmdSize);
			Assert.That(glass.z, Is.LessThan(size.BackboxFront));
			Assert.That(dmd.y + dmdSize.y / 2f, Is.LessThan(glass.y - glassSize.y / 2f), "the DMD is below the backglass");
			Assert.That(glass.y + glassSize.y / 2f, Is.LessThan(size.BackboxBottom + size.BackboxHeight));
			Assert.That(dmdSize.x / dmdSize.y, Is.EqualTo(4f).Within(1e-4f));
		}

		[Test]
		public void TableWithoutCabinetGetsBodyAndBackboxWithScreens()
		{
			var parts = GenericCabinet.Prepare(_table);

			Assert.That(parts.Body, Is.Not.Null);
			Assert.That(parts.Backbox, Is.Not.Null);
			Assert.That(parts.Body.transform.parent, Is.EqualTo(_tableGo.transform));
			Assert.That(parts.Backbox.transform.parent, Is.EqualTo(_tableGo.transform));
			Assert.That(parts.Body.GetComponent<CabinetComponent>(), Is.Not.Null);
			Assert.That(parts.Backbox.GetComponent<BackboxComponent>(), Is.Not.Null);
			Assert.That(parts.BackglassScreen.Role, Is.EqualTo(CabinetScreenRole.Backglass));
			Assert.That(parts.DmdScreen.Role, Is.EqualTo(CabinetScreenRole.Dmd));
			Assert.That(parts.DmdScreen.TargetRenderer, Is.Not.Null);
			Assert.That(parts.EngineDmd, Is.Not.Null);
			Assert.That(parts.EngineDmd.Id, Is.EqualTo(GenericCabinet.DefaultDmdId));
			Assert.That(parts.EngineDmd.transform.IsChildOf(parts.DmdScreen.HideRoot.transform), Is.True,
				"the engine's DMD stays active while the engine may claim the screen");
			Assert.That(parts.EngineDmd.GetComponent<Renderer>(), Is.Null, "nothing shows until the engine asks for the display");

			// the body's front is at the lockbar, which the frame estimates in front of the playfield
			var frame = TableReferenceFrame.FromTable(_table, simulateActivation: true);
			var bodyFront = parts.Body.transform.position;
			Assert.That(Vector3.Distance(new Vector3(bodyFront.x, 0f, bodyFront.z), new Vector3(frame.Origin.x, 0f, frame.Origin.z)),
				Is.LessThan(0.05f));
			Assert.That(bodyFront.y, Is.EqualTo(frame.Origin.y).Within(1e-4f), "on the floor");
		}

		[Test]
		public void CabinetScalesWithTheTable()
		{
			var unscaled = GenericCabinetSize.For(TableReferenceFrame.FromTable(_table, simulateActivation: true));
			_tableGo.transform.localScale = new Vector3(1.1f, 1.1f, 1.1f);
			var parts = GenericCabinet.Prepare(_table);

			// as wide as the table's playfield is scaled, in metres
			var mesh = parts.Body.GetComponent<MeshFilter>().sharedMesh;
			Assert.That(mesh.bounds.size.x, Is.EqualTo(parts.Size.Width).Within(1e-4f));
			Assert.That(parts.Size.Width, Is.EqualTo(unscaled.Width * 1.1f).Within(1e-4f));
			Assert.That(parts.Body.transform.lossyScale.x, Is.EqualTo(1f).Within(1e-4f));

			// standing on the frame's floor, with the lockbar at its height
			var frame = TableReferenceFrame.FromTable(_table, simulateActivation: true);
			Assert.That(parts.Body.transform.position.y, Is.EqualTo(frame.Origin.y).Within(1e-4f));
			Assert.That(parts.Size.LockbarHeight, Is.EqualTo(frame.LockbarHeight).Within(1e-4f));
		}

		[Test]
		public void CabinetStandsLevelUnderATiltedTable()
		{
			_tableGo.transform.SetPositionAndRotation(new Vector3(1f, 0.2f, -3f), Quaternion.Euler(4f, 30f, 2f));
			var parts = GenericCabinet.Prepare(_table);

			var frame = TableReferenceFrame.FromTable(_table, simulateActivation: true);
			Assert.That(Vector3.Angle(parts.Body.transform.up, Vector3.up), Is.LessThan(1e-3f));
			Assert.That(Vector3.Angle(parts.Body.transform.forward, frame.Forward), Is.LessThan(1e-3f));
			Assert.That(parts.Body.transform.position.y, Is.EqualTo(frame.Origin.y).Within(1e-4f));
			Assert.That(Vector3.Angle(parts.Backbox.transform.up, Vector3.up), Is.LessThan(1e-3f));
		}

		[Test]
		public void TableWithBodyOnlyGetsABackboxButNoSecondBody()
		{
			new GameObject("cabinet").transform.SetParent(_tableGo.transform, false);
			_tableGo.transform.Find("cabinet").gameObject.AddComponent<CabinetComponent>();

			var parts = GenericCabinet.Prepare(_table, "display0");

			Assert.That(parts.Body, Is.Null);
			Assert.That(parts.Backbox, Is.Not.Null);
			Assert.That(_tableGo.GetComponentsInChildren<CabinetComponent>(true), Has.Length.EqualTo(1));
			Assert.That(parts.EngineDmd.Id, Is.EqualTo("display0"));
		}

		[Test]
		public void BackboxSitsOnAnAuthoredBody()
		{
			var cabinet = new GameObject("cabinet");
			cabinet.transform.SetParent(_tableGo.transform, false);
			cabinet.AddComponent<CabinetComponent>();
			var frame = TableReferenceFrame.FromTable(_table, simulateActivation: true);

			// a body whose rear deck is at 1.05 m and ends 1.6 m behind the lockbar
			var body = GameObject.CreatePrimitive(PrimitiveType.Cube);
			body.transform.SetParent(cabinet.transform, false);
			body.transform.SetPositionAndRotation((Vector3)frame.ToWorld(new float3(0f, 0.525f, 0.8f)), frame.Rotation);
			body.transform.localScale = new Vector3(0.7f, 1.05f, 1.6f);
			// a lockbar above the deck at the front, and a screen above it at the back, which the backbox doesn't stand on
			var lockbar = GameObject.CreatePrimitive(PrimitiveType.Cube);
			lockbar.transform.SetParent(cabinet.transform, false);
			lockbar.transform.SetPositionAndRotation((Vector3)frame.ToWorld(new float3(0f, 1.15f, 0.05f)), frame.Rotation);
			lockbar.transform.localScale = new Vector3(0.7f, 0.06f, 0.1f);
			var glass = GameObject.CreatePrimitive(PrimitiveType.Quad);
			glass.transform.SetParent(cabinet.transform, false);
			glass.transform.SetPositionAndRotation((Vector3)frame.ToWorld(new float3(0f, 1.6f, 1.5f)), frame.Rotation);
			cabinet.AddComponent<CabinetScreenComponent>().Target = glass.GetComponent<Renderer>();

			var parts = GenericCabinet.Prepare(_table);

			var bounds = parts.Backbox.GetComponent<MeshFilter>().sharedMesh.bounds;
			var bottom = frame.FromWorld(parts.Backbox.transform.TransformPoint(new Vector3(0f, bounds.min.y, bounds.max.z)));
			Assert.That(bottom.y, Is.EqualTo(1.05f).Within(1e-3f), "on top of the body");
			Assert.That(bottom.z, Is.EqualTo(1.6f).Within(1e-3f), "flush with its back");
		}

		[Test]
		public void BackboxSitsOnABodyThatTiltsWithThePlayfield()
		{
			// away from the world's origin, which the playfield tilts around
			_tableGo.transform.position = new Vector3(0f, 0f, 3f);
			var playfield = _tableGo.GetComponentInChildren<PlayfieldComponent>(true);
			var cabinet = new GameObject("cabinet");
			cabinet.transform.SetParent(playfield.transform, false);
			cabinet.AddComponent<CabinetComponent>();
			var frame = TableReferenceFrame.FromTable(_table, simulateActivation: true);

			// where the body is once it's tilted: its deck at 1.05 m, ending 1.6 m behind the lockbar
			var body = GameObject.CreatePrimitive(PrimitiveType.Cube);
			body.transform.SetParent(cabinet.transform, false);
			body.transform.localScale = new Vector3(0.7f, 1.05f, 1.6f);
			body.transform.SetPositionAndRotation((Vector3)frame.ToWorld(new float3(0f, 0.525f, 0.8f)), frame.Rotation);
			body.transform.RotateAround(Vector3.zero, Vector3.right, playfield.RenderSlope);

			var parts = GenericCabinet.Prepare(_table);

			var bounds = parts.Backbox.GetComponent<MeshFilter>().sharedMesh.bounds;
			var bottom = frame.FromWorld(parts.Backbox.transform.TransformPoint(new Vector3(0f, bounds.min.y, bounds.max.z)));
			Assert.That(bottom.y, Is.EqualTo(1.05f).Within(1e-3f), "on top of the body");
			Assert.That(bottom.z, Is.EqualTo(1.6f).Within(1e-3f), "flush with its back");
		}

		[Test]
		public void BackboxSitsOnADeckSlopingInBothDirections()
		{
			var cabinet = new GameObject("cabinet");
			cabinet.transform.SetParent(_tableGo.transform, false);
			cabinet.AddComponent<CabinetComponent>();
			var frame = TableReferenceFrame.FromTable(_table, simulateActivation: true);

			// one wide quad, falling towards the back and to the right: highest under the backbox at its front left corner
			static float Height(float x, float z) => 1.2f - 0.1f * z / 1.6f - 0.1f * x;
			var deck = new GameObject("deck");
			deck.transform.SetParent(cabinet.transform, false);
			deck.transform.SetPositionAndRotation((Vector3)frame.ToWorld(float3.zero), frame.Rotation);
			var mesh = new Mesh { name = "deck" };
			mesh.SetVertices(new[] {
				new Vector3(-0.6f, Height(-0.6f, 0f), 0f), new Vector3(0.6f, Height(0.6f, 0f), 0f),
				new Vector3(-0.6f, Height(-0.6f, 1.6f), 1.6f), new Vector3(0.6f, Height(0.6f, 1.6f), 1.6f),
			});
			mesh.SetTriangles(new[] { 0, 2, 1, 1, 2, 3 }, 0);
			deck.AddComponent<MeshFilter>().sharedMesh = mesh;
			deck.AddComponent<MeshRenderer>();

			var parts = GenericCabinet.Prepare(_table);

			var bounds = parts.Backbox.GetComponent<MeshFilter>().sharedMesh.bounds;
			var bottom = frame.FromWorld(parts.Backbox.transform.TransformPoint(new Vector3(0f, bounds.min.y, bounds.max.z)));
			Assert.That(bottom.y, Is.EqualTo(Height(-parts.Size.BackboxWidth * 0.5f, 1.6f - parts.Size.BackboxDepth)).Within(1e-3f));
			Object.DestroyImmediate(mesh);
		}

		[Test]
		public void BackboxSitsOnADeckSlopingDownToTheBack()
		{
			var cabinet = new GameObject("cabinet");
			cabinet.transform.SetParent(_tableGo.transform, false);
			cabinet.AddComponent<CabinetComponent>();
			var frame = TableReferenceFrame.FromTable(_table, simulateActivation: true);

			// a deck from 1.2 m at z = 0 down to 1.0 m at z = 1.6 m: under the backbox's front (1.6 - depth), it's highest
			var deck = new GameObject("deck");
			deck.transform.SetParent(cabinet.transform, false);
			deck.transform.SetPositionAndRotation((Vector3)frame.ToWorld(float3.zero), frame.Rotation);
			var mesh = new Mesh { name = "deck" };
			mesh.SetVertices(new[] { new Vector3(-0.35f, 1.2f, 0f), new Vector3(0.35f, 1.2f, 0f), new Vector3(-0.35f, 1f, 1.6f), new Vector3(0.35f, 1f, 1.6f) });
			mesh.SetTriangles(new[] { 0, 2, 1, 1, 2, 3 }, 0);
			deck.AddComponent<MeshFilter>().sharedMesh = mesh;
			deck.AddComponent<MeshRenderer>();
			// and trim beside the backbox, higher than the deck, sloping across its front
			var trim = new GameObject("trim");
			trim.transform.SetParent(cabinet.transform, false);
			trim.transform.SetPositionAndRotation((Vector3)frame.ToWorld(float3.zero), frame.Rotation);
			var trimMesh = new Mesh { name = "trim" };
			trimMesh.SetVertices(new[] { new Vector3(0.5f, 1.5f, 1.0f), new Vector3(0.6f, 1.5f, 1.0f), new Vector3(0.55f, 1.3f, 1.6f) });
			trimMesh.SetTriangles(new[] { 0, 2, 1 }, 0);
			trim.AddComponent<MeshFilter>().sharedMesh = trimMesh;
			trim.AddComponent<MeshRenderer>();

			var parts = GenericCabinet.Prepare(_table);

			var bounds = parts.Backbox.GetComponent<MeshFilter>().sharedMesh.bounds;
			var bottom = frame.FromWorld(parts.Backbox.transform.TransformPoint(new Vector3(0f, bounds.min.y, bounds.max.z)));
			var front = 1.6f - parts.Size.BackboxDepth;
			Assert.That(bottom.y, Is.EqualTo(1.2f - 0.2f * front / 1.6f).Within(1e-3f), "on the deck where it's highest under the backbox");
			Assert.That(bottom.z, Is.EqualTo(1.6f).Within(1e-3f));
			Assert.That(parts.Size.BackboxWidth * 0.5f, Is.LessThan(0.5f), "the trim is beside the backbox");
			Object.DestroyImmediate(mesh);
			Object.DestroyImmediate(trimMesh);
		}

		[Test]
		public void TableWithCabinetAndBackboxGetsNothing()
		{
			var cabinet = new GameObject("cabinet");
			cabinet.transform.SetParent(_tableGo.transform, false);
			cabinet.AddComponent<CabinetComponent>();
			var backbox = new GameObject("backbox");
			backbox.transform.SetParent(_tableGo.transform, false);
			backbox.AddComponent<BackboxComponent>();

			var parts = GenericCabinet.Prepare(_table);

			Assert.That(parts.IsEmpty, Is.True);
		}

		[Test]
		public void AuthoredDmdIsNotDuplicated()
		{
			var dmd = new GameObject("dmd");
			dmd.transform.SetParent(_tableGo.transform, false);
			dmd.AddComponent<DotMatrixDisplayComponent>().Id = GenericCabinet.DefaultDmdId;

			var parts = GenericCabinet.Prepare(_table);

			Assert.That(parts.Backbox, Is.Not.Null);
			Assert.That(parts.EngineDmd, Is.Null);
			Assert.That(parts.DmdScreen, Is.Not.Null, "a plugin's DMD can still show");
		}

		[Test]
		public void InactiveAuthoredDmdDoesNotCount()
		{
			var branch = new GameObject("off");
			branch.transform.SetParent(_tableGo.transform, false);
			branch.SetActive(false);
			var dmd = new GameObject("dmd");
			dmd.transform.SetParent(branch.transform, false);
			dmd.AddComponent<DotMatrixDisplayComponent>().Id = GenericCabinet.DefaultDmdId;

			var parts = GenericCabinet.Prepare(_table);

			Assert.That(parts.EngineDmd, Is.Not.Null, "the display player wouldn't find the authored one");
		}

		[Test]
		public void DmdUnderTheBackglassHideRootStillCounts()
		{
			var backglass = new GameObject("backglass");
			backglass.transform.SetParent(_tableGo.transform, false);
			var screen = backglass.AddComponent<CabinetScreenComponent>();
			screen.Role = CabinetScreenRole.Backglass;
			screen.HideRoot = backglass;
			var dmd = new GameObject("dmd");
			dmd.transform.SetParent(backglass.transform, false);
			dmd.AddComponent<DotMatrixDisplayComponent>().Id = GenericCabinet.DefaultDmdId;

			var parts = GenericCabinet.Prepare(_table);

			Assert.That(parts.EngineDmd, Is.Null, "a plugin may keep the backglass shown, and two displays with one id compete");
		}

		[Test]
		public void DisabledAuthoredDmdStillCounts()
		{
			var dmd = new GameObject("dmd");
			dmd.transform.SetParent(_tableGo.transform, false);
			var display = dmd.AddComponent<DotMatrixDisplayComponent>();
			display.Id = GenericCabinet.DefaultDmdId;
			display.enabled = false;

			var parts = GenericCabinet.Prepare(_table);

			Assert.That(parts.EngineDmd, Is.Null, "the display player connects disabled components too");
		}

		[Test]
		public void HidingTheBodyKeepsTheBackboxAndDisplays()
		{
			var cabinet = new GameObject("cabinet");
			cabinet.transform.SetParent(_tableGo.transform, false);
			cabinet.AddComponent<CabinetComponent>();
			var side = GameObject.CreatePrimitive(PrimitiveType.Cube);
			side.transform.SetParent(cabinet.transform, false);
			var backbox = GameObject.CreatePrimitive(PrimitiveType.Cube);
			backbox.transform.SetParent(cabinet.transform, false);
			backbox.AddComponent<BackboxComponent>();
			var screen = GameObject.CreatePrimitive(PrimitiveType.Quad);
			screen.transform.SetParent(cabinet.transform, false);
			screen.AddComponent<CabinetScreenComponent>();

			var restore = GenericCabinet.HideBody(_table);
			Assert.That(side.GetComponent<Renderer>().enabled, Is.False);
			Assert.That(backbox.GetComponent<Renderer>().enabled, Is.True);
			Assert.That(screen.GetComponent<Renderer>().enabled, Is.True);

			restore.Dispose();
			Assert.That(side.GetComponent<Renderer>().enabled, Is.True);
		}

		[Test]
		public void HidingTheBodyKeepsOnlyTheScreensTarget()
		{
			var cabinet = new GameObject("cabinet");
			cabinet.transform.SetParent(_tableGo.transform, false);
			cabinet.AddComponent<CabinetComponent>();
			var side = GameObject.CreatePrimitive(PrimitiveType.Cube);
			side.transform.SetParent(cabinet.transform, false);
			var glass = GameObject.CreatePrimitive(PrimitiveType.Quad);
			glass.transform.SetParent(cabinet.transform, false);
			// a screen on the cabinet's root, pointing at its glass
			cabinet.AddComponent<CabinetScreenComponent>().Target = glass.GetComponent<Renderer>();

			using (GenericCabinet.HideBody(_table)) {
				Assert.That(side.GetComponent<Renderer>().enabled, Is.False);
				Assert.That(glass.GetComponent<Renderer>().enabled, Is.True);
			}
		}

		[Test]
		public void HidingTheBodyKeepsScoreReelsElsewhere()
		{
			var cabinet = new GameObject("cabinet");
			cabinet.transform.SetParent(_tableGo.transform, false);
			cabinet.AddComponent<CabinetComponent>();
			var reel = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
			reel.transform.SetParent(cabinet.transform, false);
			var reels = new GameObject("reels");
			reels.transform.SetParent(_tableGo.transform, false);
			reels.AddComponent<ScoreReelDisplayComponent>().ReelObjects = new[] { reel.AddComponent<ScoreReelComponent>() };

			using (GenericCabinet.HideBody(_table)) {
				Assert.That(reel.GetComponent<Renderer>().enabled, Is.True);
			}
		}

		[Test]
		public void DestroyRemovesWhatWasAdded()
		{
			var parts = GenericCabinet.Prepare(_table);
			parts.Destroy();

			Assert.That(_tableGo.GetComponentInChildren<CabinetComponent>(true), Is.Null);
			Assert.That(_tableGo.GetComponentInChildren<BackboxComponent>(true), Is.Null);
		}

		// nothing faces up over the playfield, between the walls, the lockbar and the back wall
		private static void AssertOpenAboveThePlayfield(Mesh mesh, in GenericCabinetSize size)
		{
			var vertices = mesh.vertices;
			var normals = mesh.normals;
			var triangles = mesh.triangles;
			var inner = size.Width / 2f - GenericCabinetSize.WallThickness;
			var floor = size.BodyBottom + GenericCabinetSize.WallThickness;
			for (var i = 0; i < triangles.Length; i += 3) {
				if (normals[triangles[i]].y < 0.5f) {
					continue;
				}
				var center = (vertices[triangles[i]] + vertices[triangles[i + 1]] + vertices[triangles[i + 2]]) / 3f;
				var overPlayfield = Mathf.Abs(center.x) < inner - 1e-4f && center.y > floor + 1e-4f
					&& center.z > GenericCabinetSize.LockbarDepth && center.z < size.Length - GenericCabinetSize.WallThickness;
				Assert.That(overPlayfield, Is.False, $"triangle {i / 3} covers the playfield at {center}");
			}
		}

		private static void AssertFacesOut(Mesh mesh)
		{
			var vertices = mesh.vertices;
			var normals = mesh.normals;
			var triangles = mesh.triangles;
			for (var i = 0; i < triangles.Length; i += 3) {
				var a = vertices[triangles[i]];
				var b = vertices[triangles[i + 1]];
				var c = vertices[triangles[i + 2]];
				// clockwise as seen along the normal's opposite, which is where Unity draws the front
				var winding = Vector3.Cross(b - a, c - a);
				Assert.That(Vector3.Dot(winding, normals[triangles[i]]), Is.GreaterThan(0f), $"triangle {i / 3} is wound against its normal");
			}
		}
	}
}
