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
			var activated = TableReferenceFrame.ActivatedPlayfieldToWorld(float4x4.identity, 3.6f);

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
			var activated = TableReferenceFrame.Compute(float4x4.identity, TableReferenceFrame.ActivatedPlayfieldToWorld(float4x4.identity, 3.6f),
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
			var tableToWorld = float4x4.TRS(new float3(-1f, 0.2f, 4f), quaternion.RotateY(math.radians(-30f)), new float3(1f));
			var playfieldToWorld = TableReferenceFrame.ActivatedPlayfieldToWorld(tableToWorld, 3.6f);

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
			var tableToWorld = float4x4.TRS(new float3(1f, 0f, -2f), quaternion.RotateY(math.radians(135f)), new float3(1f));
			var frame = TableReferenceFrame.Compute(tableToWorld, TableReferenceFrame.ActivatedPlayfieldToWorld(tableToWorld, 3.6f),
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
				var expected = TableReferenceFrame.Compute(float4x4.identity, TableReferenceFrame.ActivatedPlayfieldToWorld(float4x4.identity, 3.6f),
					Left, Right, Top, Bottom);

				AssertNear(expected.Origin, simulated.Origin);
				AssertNear(expected.Forward, simulated.Forward);

			} finally {
				Object.DestroyImmediate(tableGo);
			}
		}

		private static void AssertNear(float3 expected, float3 actual)
		{
			Assert.That(math.distance(expected, actual), Is.LessThan(Tolerance), $"expected {expected}, got {actual}");
		}
	}
}
