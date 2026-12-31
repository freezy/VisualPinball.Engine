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
	/// The table frame F: origin on the floor below the lockbar, +Z along the table, level.
	/// </summary>
	public class TableReferenceFrameTests
	{
		private const float Left = 0f, Right = 952f, Top = 0f, Bottom = 2162f;
		private const float Tolerance = 1e-4f;

		private static float Width(float right = Right) => (right - Left) * Physics.ScaleInv;
		private static float Length => (Bottom - Top) * Physics.ScaleInv;

		[Test]
		public void AuthoredLockbarPutsOriginOnTheFloorBelowIt()
		{
			var authored = new LockbarReference(new float3(0.25f, 0.05f, -1.25f), 0.72f, 0.95f, LockbarSource.Authored);

			var frame = TableReferenceFrame.Compute(float4x4.identity, float4x4.identity, Left, Right, Top, Bottom, authored);

			AssertNear(new float3(0.25f, 0.05f - 0.95f, -1.25f), frame.Origin);
			AssertNear(new float3(0.25f, 0.05f, -1.25f), frame.LockbarCenter);
			AssertNear(new float3(0, 0, 1), frame.Forward);
			AssertNear(new float3(1, 0, 0), frame.Right);
			Assert.That(frame.IsEstimated, Is.False);
			Assert.That(frame.LockbarHeight, Is.EqualTo(0.95f).Within(Tolerance));
			Assert.That(frame.LockbarWidth, Is.EqualTo(0.72f).Within(Tolerance));
			Assert.That(frame.PlayfieldWidth, Is.EqualTo(Width()).Within(Tolerance));
			Assert.That(frame.PlayfieldLength, Is.EqualTo(Length).Within(Tolerance));
		}

		[Test]
		public void EstimatedLockbarSitsInFrontOfThePlayfield()
		{
			var frame = TableReferenceFrame.Compute(float4x4.identity, float4x4.identity, Left, Right, Top, Bottom);

			Assert.That(frame.IsEstimated, Is.True);
			// VPX y runs towards the player, which is world -Z: the front edge is at -Length
			var expectedLockbar = new float3(Width() * 0.5f, TableReferenceFrame.EstimatedLockbarRise,
				-Length - TableReferenceFrame.EstimatedLockbarFrontMargin);
			AssertNear(expectedLockbar, frame.LockbarCenter);
			AssertNear(expectedLockbar - new float3(0, TableReferenceFrame.DefaultLockbarHeight, 0), frame.Origin);
			Assert.That(frame.LockbarHeight, Is.EqualTo(TableReferenceFrame.DefaultLockbarHeight).Within(Tolerance));
			Assert.That(frame.LockbarWidth, Is.EqualTo(Width() + 2 * TableReferenceFrame.EstimatedLockbarSideMargin).Within(Tolerance));
			AssertNear(new float3(0, 0, 1), frame.Forward);
		}

		[Test]
		public void InvalidAuthoredLockbarFallsBackToTheEstimate()
		{
			var invalid = new LockbarReference(new float3(0, 0, 0), 0f, 0.9f, LockbarSource.Authored);

			var frame = TableReferenceFrame.Compute(float4x4.identity, float4x4.identity, Left, Right, Top, Bottom, invalid);

			Assert.That(frame.IsEstimated, Is.True);
			Assert.That(frame.LockbarHeight, Is.EqualTo(TableReferenceFrame.DefaultLockbarHeight).Within(Tolerance));
		}

		[Test]
		public void RenderSlopeNeverTiltsTheFrame()
		{
			var activated = Activated(float4x4.identity, quaternion.identity);

			var frame = TableReferenceFrame.Compute(float4x4.identity, activated, Left, Right, Top, Bottom);

			// level: +Z stays horizontal along the table, +Y up
			AssertNear(new float3(0, 0, 1), frame.Forward);
			AssertNear(new float3(0, 1, 0), math.mul(frame.Rotation, new float3(0, 1, 0)));
			Assert.That(frame.HeadingDegrees, Is.EqualTo(0f).Within(Tolerance));

			// the playfield turned around the world origin, so its front edge (at -Length) went down
			var slope = math.radians(3.6f);
			var frontEdge = new float3(Width() * 0.5f, -Length * math.sin(slope), -Length * math.cos(slope));
			var expectedLockbar = frontEdge + new float3(0, TableReferenceFrame.EstimatedLockbarRise, -TableReferenceFrame.EstimatedLockbarFrontMargin);
			AssertNear(expectedLockbar, frame.LockbarCenter);
			Assert.That(frame.Origin.y, Is.EqualTo(expectedLockbar.y - TableReferenceFrame.DefaultLockbarHeight).Within(Tolerance));
		}

		[Test]
		public void AuthoredLockbarDoesNotMoveWithTheSlope()
		{
			var authored = new LockbarReference(new float3(0.26f, 0.02f, -1.2f), 0.7f, 0.92f, LockbarSource.Authored);

			var flat = TableReferenceFrame.Compute(float4x4.identity, float4x4.identity, Left, Right, Top, Bottom, authored);
			var activated = TableReferenceFrame.Compute(float4x4.identity, Activated(float4x4.identity, quaternion.identity),
				Left, Right, Top, Bottom, authored);

			AssertNear(flat.Origin, activated.Origin);
			AssertNear(flat.Forward, activated.Forward);
		}

		[Test]
		public void FrameFollowsATurnedAndMovedTable()
		{
			var tableToWorld = float4x4.TRS(new float3(2f, 0.5f, 3f), quaternion.RotateY(math.radians(90f)), new float3(1f));
			var authored = new LockbarReference(new float3(0.25f, 0f, -1.2f), 0.7f, 0.9f, LockbarSource.Authored);

			var frame = TableReferenceFrame.Compute(tableToWorld, tableToWorld, Left, Right, Top, Bottom, authored);

			// the table's +Z now points along world +X
			AssertNear(new float3(1, 0, 0), frame.Forward);
			Assert.That(frame.HeadingDegrees, Is.EqualTo(90f).Within(1e-3f));
			var lockbarWorld = math.transform(tableToWorld, authored.Center);
			AssertNear(lockbarWorld, frame.LockbarCenter);
			AssertNear(lockbarWorld - new float3(0, 0.9f, 0), frame.Origin);
		}

		[Test]
		public void EstimateIsInTableRootSpace()
		{
			var turn = quaternion.RotateY(math.radians(-30f));
			var tableToWorld = float4x4.TRS(new float3(-1f, 0.2f, 4f), turn, new float3(1f));
			var playfieldToWorld = Activated(tableToWorld, turn);

			var frame = TableReferenceFrame.Compute(tableToWorld, playfieldToWorld, Left, Right, Top, Bottom);

			AssertNear(frame.LockbarCenter, math.transform(tableToWorld, frame.Lockbar.Center));
		}

		[Test]
		public void WidebodyKeepsTheLockbarCentred()
		{
			const float wideRight = 1180f;

			var standard = TableReferenceFrame.Compute(float4x4.identity, float4x4.identity, Left, Right, Top, Bottom);
			var wide = TableReferenceFrame.Compute(float4x4.identity, float4x4.identity, Left, wideRight, Top, Bottom);

			Assert.That(wide.PlayfieldWidth, Is.EqualTo(Width(wideRight)).Within(Tolerance));
			Assert.That(wide.LockbarWidth - standard.LockbarWidth, Is.EqualTo(Width(wideRight) - Width()).Within(Tolerance));
			Assert.That(wide.Origin.x, Is.EqualTo(Width(wideRight) * 0.5f).Within(Tolerance));
			// same height and depth: only the width differs, so a placement relative to the lockbar carries over
			Assert.That(wide.Origin.y, Is.EqualTo(standard.Origin.y).Within(Tolerance));
			Assert.That(wide.Origin.z, Is.EqualTo(standard.Origin.z).Within(Tolerance));
		}

		[Test]
		public void PointsRoundTripThroughTheFrame()
		{
			var turn = quaternion.RotateY(math.radians(135f));
			var tableToWorld = float4x4.TRS(new float3(1f, 0f, -2f), turn, new float3(1f));
			var frame = TableReferenceFrame.Compute(tableToWorld, Activated(tableToWorld, turn),
				Left, Right, Top, Bottom);
			var point = new float3(0.3f, 1.1f, 0.4f);

			AssertNear(point, frame.FromWorld(frame.ToWorld(point)));
			AssertNear(frame.ToWorld(point), math.transform(frame.LocalToWorld, point));
			AssertNear(point, math.transform(frame.WorldToLocal, frame.ToWorld(point)));
			AssertNear(float3.zero, frame.FromWorld(frame.Origin));
			AssertNear(new float3(0, frame.LockbarHeight, 0), frame.FromWorld(frame.LockbarCenter));
		}

		[Test]
		public void FromTableSimulatesActivation()
		{
			var tableGo = new GameObject("table");
			try {
				var table = tableGo.AddComponent<TableComponent>();
				var playfieldGo = new GameObject("playfield");
				playfieldGo.transform.SetParent(tableGo.transform, false);
				var playfield = playfieldGo.AddComponent<PlayfieldComponent>();
				playfield.Left = Left;
				playfield.Right = Right;
				playfield.Top = Top;
				playfield.Bottom = Bottom;
				playfield.RenderSlope = 3.6f;

				var simulated = TableReferenceFrame.FromTable(table, simulateActivation: true);
				var expected = TableReferenceFrame.Compute(float4x4.identity, Activated(float4x4.identity, quaternion.identity),
					Left, Right, Top, Bottom);

				AssertNear(expected.Origin, simulated.Origin);
				AssertNear(expected.Forward, simulated.Forward);

			} finally {
				Object.DestroyImmediate(tableGo);
			}
		}

		[Test]
		public void ActivationIsWhatRotateAroundDoesUnderAnUnevenlyScaledParent()
		{
			var scene = UnevenScene(out _, out var playfield, out _);
			try {
				var predicted = TableReferenceFrame.ActivatedPlayfieldToWorld(playfield.transform, playfield.RenderSlope);
				var tiltedFirst = math.mul(float4x4.RotateX(math.radians(-playfield.RenderSlope)), (float4x4)playfield.transform.localToWorldMatrix);

				// what PlayfieldComponent.Awake does
				playfield.transform.RotateAround(Vector3.zero, Vector3.right, -playfield.RenderSlope);

				AssertNear((float4x4)playfield.transform.localToWorldMatrix, predicted);
				// the parent's uneven scale applies after the turn: a turn put in front of the matrix is something else
				Assert.That(MaxDifference(tiltedFirst, predicted), Is.GreaterThan(1e-3f));

			} finally {
				Object.DestroyImmediate(scene);
			}
		}

		[Test]
		public void FromTableSimulatesActivationUnderAnUnevenlyScaledParent()
		{
			var scene = UnevenScene(out var table, out var playfield, out var cabinet);
			try {
				// a cabinet under the playfield tilts with it
				var predicted = TableReferenceFrame.FromTable(table, simulateActivation: true);
				playfield.transform.RotateAround(Vector3.zero, Vector3.right, -playfield.RenderSlope);
				AssertSameFrame(TableReferenceFrame.FromTable(table), predicted);
				Assert.That(predicted.IsEstimated, Is.False);

				// one beside it doesn't
				cabinet.transform.SetParent(table.transform, true);
				playfield.transform.RotateAround(Vector3.zero, Vector3.right, playfield.RenderSlope);
				predicted = TableReferenceFrame.FromTable(table, simulateActivation: true);
				playfield.transform.RotateAround(Vector3.zero, Vector3.right, -playfield.RenderSlope);
				AssertSameFrame(TableReferenceFrame.FromTable(table), predicted);

				// no authored lockbar: the estimate, from the playfield's front edge
				cabinet.HasLockbar = false;
				playfield.transform.RotateAround(Vector3.zero, Vector3.right, playfield.RenderSlope);
				predicted = TableReferenceFrame.FromTable(table, simulateActivation: true);
				playfield.transform.RotateAround(Vector3.zero, Vector3.right, -playfield.RenderSlope);
				AssertSameFrame(TableReferenceFrame.FromTable(table), predicted);
				Assert.That(predicted.IsEstimated, Is.True);

			} finally {
				Object.DestroyImmediate(scene);
			}
		}

		[Test]
		public void RootAtOriginMeasuresTheTableAsAPackageLoadsIt()
		{
			var scene = UnevenScene(out var table, out var playfield, out _);
			try {
				var written = TableReferenceFrame.FromTable(table, simulateActivation: true, rootAtOrigin: true);

				// the package's root stands at the origin, unturned and unscaled, then the playfield activates
				table.transform.SetParent(null, true);
				table.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
				table.transform.localScale = Vector3.one;
				playfield.transform.RotateAround(Vector3.zero, Vector3.right, -playfield.RenderSlope);
				var loaded = TableReferenceFrame.FromTable(table);

				AssertSameFrame(loaded, written);

			} finally {
				Object.DestroyImmediate(table.gameObject);
				Object.DestroyImmediate(scene);
			}
		}

		[Test]
		public void AScaledPlayfieldMeasuresWhatItShows()
		{
			var tableGo = new GameObject("table");
			try {
				var table = tableGo.AddComponent<TableComponent>();
				var playfield = AddPlayfield(tableGo.transform);
				playfield.transform.localScale = new Vector3(1.5f, 2f, 1f);

				var frame = TableReferenceFrame.FromTable(table);

				// VPX x is the playfield's x, VPX y its -z
				Assert.That(frame.PlayfieldWidth, Is.EqualTo(Width() * 1.5f).Within(Tolerance));
				Assert.That(frame.PlayfieldLength, Is.EqualTo(Length).Within(Tolerance));
				Assert.That(frame.LockbarWidth, Is.EqualTo(Width() * 1.5f + 2f * TableReferenceFrame.EstimatedLockbarSideMargin).Within(Tolerance));

			} finally {
				Object.DestroyImmediate(tableGo);
			}
		}

		[Test]
		public void AnUnconfiguredCabinetDoesNotHideAConfiguredOne()
		{
			var tableGo = new GameObject("table");
			try {
				var table = tableGo.AddComponent<TableComponent>();
				AddPlayfield(tableGo.transform);
				var unconfigured = new GameObject("cabinet").AddComponent<CabinetComponent>();
				unconfigured.transform.SetParent(tableGo.transform, false);
				var configured = new GameObject("cabinet 2").AddComponent<CabinetComponent>();
				configured.transform.SetParent(tableGo.transform, false);
				configured.HasLockbar = true;
				configured.LockbarCenter = new Vector3(0.25f, 0.1f, -1.2f);
				configured.LockbarWidth = 0.7f;
				configured.LockbarHeight = 0.9f;

				Assert.That(TableReferenceFrame.FindAuthoredLockbar(table, out var lockbar), Is.SameAs(configured));
				AssertNear(new float3(0.25f, 0.1f, -1.2f), lockbar.Center);
				var frame = TableReferenceFrame.FromTable(table);
				Assert.That(frame.IsEstimated, Is.False);
				AssertNear(new float3(0.25f, 0.1f - 0.9f, -1.2f), frame.Origin);
				Assert.That(TableReferenceFrame.FindAuthoredLockbar(table, out _, c => c != configured), Is.Null, "left out by the caller");
				Assert.That(TableReferenceFrame.FromTable(table, includes: c => c != configured).IsEstimated, Is.True);

			} finally {
				Object.DestroyImmediate(tableGo);
			}
		}

		/// <summary>
		/// A scene scaled unevenly above a turned table, a turned and unevenly scaled node between the table and its
		/// playfield, and a cabinet with a lockbar under the playfield.
		/// </summary>
		private static GameObject UnevenScene(out TableComponent table, out PlayfieldComponent playfield, out CabinetComponent cabinet)
		{
			var scene = new GameObject("scene");
			scene.transform.localScale = new Vector3(1f, 2f, 1.5f);
			table = new GameObject("table").AddComponent<TableComponent>();
			table.transform.SetParent(scene.transform, false);
			table.transform.localPosition = new Vector3(0.3f, 0.1f, -0.2f);
			table.transform.localRotation = Quaternion.Euler(0f, 20f, 0f);
			var holder = new GameObject("holder");
			holder.transform.SetParent(table.transform, false);
			holder.transform.localPosition = new Vector3(0f, 0.05f, 0.1f);
			holder.transform.localRotation = Quaternion.Euler(5f, -10f, 0f);
			holder.transform.localScale = new Vector3(1.2f, 0.8f, 1f);
			playfield = AddPlayfield(holder.transform);
			playfield.transform.localPosition = new Vector3(0.05f, 0.4f, 0.1f);
			playfield.transform.localRotation = Quaternion.Euler(0f, 3f, 2f);
			playfield.RenderSlope = 6f;
			cabinet = new GameObject("cabinet").AddComponent<CabinetComponent>();
			cabinet.transform.SetParent(playfield.transform, false);
			cabinet.transform.localPosition = new Vector3(0.1f, 0.2f, -0.6f);
			cabinet.HasLockbar = true;
			cabinet.LockbarCenter = new Vector3(0f, 0.3f, -1f);
			cabinet.LockbarWidth = 0.7f;
			cabinet.LockbarHeight = 0.9f;
			return scene;
		}

		private static PlayfieldComponent AddPlayfield(Transform parent)
		{
			var playfield = new GameObject("playfield").AddComponent<PlayfieldComponent>();
			playfield.transform.SetParent(parent, false);
			playfield.Left = Left;
			playfield.Right = Right;
			playfield.Top = Top;
			playfield.Bottom = Bottom;
			playfield.RenderSlope = 3.6f;
			return playfield;
		}

		/// <summary>A playfield right at a rigid parent, activated with the default slope.</summary>
		private static float4x4 Activated(float4x4 parentToWorld, quaternion parentRotation)
			=> TableReferenceFrame.ActivatedPlayfieldToWorld(parentToWorld, parentRotation, float3.zero, quaternion.identity, new float3(1f), 3.6f);

		private static void AssertSameFrame(TableReferenceFrame expected, TableReferenceFrame actual)
		{
			AssertNear(expected.Origin, actual.Origin);
			AssertNear(expected.LockbarCenter, actual.LockbarCenter);
			AssertNear(expected.Lockbar.Center, actual.Lockbar.Center);
			Assert.That(Quaternion.Angle(expected.Rotation, actual.Rotation), Is.LessThan(0.01f), "rotation");
			Assert.That(actual.PlayfieldWidth, Is.EqualTo(expected.PlayfieldWidth).Within(Tolerance), "playfield width");
			Assert.That(actual.PlayfieldLength, Is.EqualTo(expected.PlayfieldLength).Within(Tolerance), "playfield length");
			Assert.That(actual.LockbarWidth, Is.EqualTo(expected.LockbarWidth).Within(Tolerance), "lockbar width");
			Assert.That(actual.LockbarHeight, Is.EqualTo(expected.LockbarHeight).Within(Tolerance), "lockbar height");
			Assert.That(actual.Lockbar.Source, Is.EqualTo(expected.Lockbar.Source));
		}

		private static float MaxDifference(float4x4 a, float4x4 b)
		{
			var d = a - b;
			return math.cmax(math.max(math.max(math.abs(d.c0), math.abs(d.c1)), math.max(math.abs(d.c2), math.abs(d.c3))));
		}

		private static void AssertNear(float4x4 expected, float4x4 actual)
		{
			Assert.That(MaxDifference(expected, actual), Is.LessThan(Tolerance), $"expected {expected}, got {actual}");
		}

		private static void AssertNear(float3 expected, float3 actual)
		{
			Assert.That(math.distance(expected, actual), Is.LessThan(Tolerance), $"expected {expected}, got {actual}");
		}
	}
}
