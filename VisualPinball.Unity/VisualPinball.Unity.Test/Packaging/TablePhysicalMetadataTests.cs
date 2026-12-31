// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
// https://github.com/freezy/VisualPinball.Engine
//
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;

namespace VisualPinball.Unity.Test
{
	/// <summary>
	/// The cabinet's lockbar in a package, and the table's physical size in <c>table.json</c>.
	/// </summary>
	public class TablePhysicalMetadataTests
	{
		private string _root;

		[SetUp]
		public void SetUp()
		{
			_root = Path.Combine(Path.GetTempPath(), "vpe-physical-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(_root);
		}

		[TearDown]
		public void TearDown()
		{
			if (Directory.Exists(_root)) {
				Directory.Delete(_root, true);
			}
		}

		[Test]
		public void ReaderReturnsPhysicalSizeAndLockbar()
		{
			var package = WritePackage("physical.vpe", @"{
				""version"": ""1.0.0"",
				""tableName"": ""Physical"",
				""physical"": {
					""playfieldWidth"": 0.514,
					""playfieldLength"": 1.167,
					""lockbar"": { ""x"": 0.257, ""y"": 0.01, ""z"": -1.2, ""width"": 0.72, ""heightAboveFloor"": 0.93, ""estimated"": true }
				}
			}");

			Assert.That(VpeTableMetadataReader.TryRead(package, out var metadata), Is.True);
			Assert.That(metadata.PlayfieldWidth, Is.EqualTo(0.514f).Within(1e-5f));
			Assert.That(metadata.PlayfieldLength, Is.EqualTo(1.167f).Within(1e-5f));
			Assert.That(metadata.Lockbar.HasValue, Is.True);
			var lockbar = metadata.Lockbar.Value;
			Assert.That(lockbar.Source, Is.EqualTo(LockbarSource.Estimated));
			Assert.That(math.distance(lockbar.Center, new float3(0.257f, 0.01f, -1.2f)), Is.LessThan(1e-5f));
			Assert.That(lockbar.Width, Is.EqualTo(0.72f).Within(1e-5f));
			Assert.That(lockbar.HeightAboveFloor, Is.EqualTo(0.93f).Within(1e-5f));
		}

		[Test]
		public void ReaderReturnsNothingForOldPackages()
		{
			var package = WritePackage("old.vpe", @"{ ""version"": ""1.0.0"", ""tableName"": ""Old"" }");

			Assert.That(VpeTableMetadataReader.TryRead(package, out var metadata), Is.True);
			Assert.That(metadata.PlayfieldWidth, Is.Null);
			Assert.That(metadata.PlayfieldLength, Is.Null);
			Assert.That(metadata.Lockbar, Is.Null);
		}

		[Test]
		public void ReaderDropsAnUnusableLockbar()
		{
			var package = WritePackage("broken.vpe", @"{
				""version"": ""1.0.0"",
				""physical"": { ""playfieldWidth"": -1, ""playfieldLength"": 1.1, ""lockbar"": { ""x"": 0, ""y"": 0, ""z"": 0, ""width"": 0, ""heightAboveFloor"": 0.9 } }
			}");

			Assert.That(VpeTableMetadataReader.TryRead(package, out var metadata), Is.True);
			Assert.That(metadata.PlayfieldWidth, Is.Null);
			Assert.That(metadata.PlayfieldLength, Is.EqualTo(1.1f).Within(1e-5f));
			Assert.That(metadata.Lockbar, Is.Null);
		}

		[Test]
		public void ReaderClosesAFileThatIsNoZip()
		{
			var package = Path.Combine(_root, "not-a-zip.vpe");
			File.WriteAllText(package, "This is a text file with a .vpe extension, not a zip archive.");

			Assert.That(VpeTableMetadataReader.TryRead(package, out _), Is.False);
			// nothing holds the file any more: it opens for exclusive use (a stream left to the finalizer refuses it)
			Assert.DoesNotThrow(() => {
				using var exclusive = new FileStream(package, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
			});
		}

		[Test]
		public void MalformedPhysicalDoesNotFailTheFile()
		{
			var arrayLockbar = WritePackage("array.vpe", @"{
				""version"": ""1.0.0"",
				""tableName"": ""Array"",
				""physical"": { ""playfieldWidth"": 0.5, ""lockbar"": [ 1, 2, 3 ] }
			}");
			var textWidth = WritePackage("text.vpe", @"{
				""version"": ""1.0.0"",
				""tableName"": ""Text"",
				""physical"": { ""playfieldWidth"": ""wide"", ""future"": 1 }
			}");
			var notAnObject = WritePackage("number.vpe", @"{ ""version"": ""1.0.0"", ""tableName"": ""Number"", ""physical"": 3 }");

			foreach (var package in new[] { arrayLockbar, textWidth, notAnObject }) {
				Assert.That(VpeTableMetadataReader.TryRead(package, out var metadata), Is.True, package);
				Assert.That(metadata.Title, Is.Not.Null.And.Not.Empty, package);
				Assert.That(metadata.Lockbar, Is.Null, package);
			}
		}

		[Test]
		public void PhysicalIgnoresUnknownMembersAndNeedsAllCoordinates()
		{
			var package = WritePackage("partial.vpe", @"{
				""version"": ""1.0.0"",
				""physical"": { ""playfieldWidth"": 0.5, ""later"": true, ""lockbar"": { ""x"": 0, ""z"": -1, ""width"": 0.7, ""heightAboveFloor"": 0.9 } }
			}");

			Assert.That(VpeTableMetadataReader.TryRead(package, out var metadata), Is.True);
			Assert.That(metadata.PlayfieldWidth, Is.EqualTo(0.5f).Within(1e-5f));
			Assert.That(metadata.Lockbar, Is.Null, "a lockbar without y isn't one at y = 0");
		}

		[Test]
		public void CabinetWithUnusableLockbarHasNone()
		{
			var target = new GameObject("imported").AddComponent<CabinetComponent>();
			try {
				target.Unpack(Encoding.UTF8.GetBytes(@"{ ""lockbar"": { ""center"": { ""x"": 0, ""y"": 0, ""z"": 0 }, ""width"": 0, ""heightAboveFloor"": 0.9 } }"));
				Assert.That(target.HasLockbar, Is.False);

				target.Unpack(Encoding.UTF8.GetBytes(@"{ ""lockbar"": { ""width"": 0.7, ""heightAboveFloor"": 0.9 } }"));
				Assert.That(target.HasLockbar, Is.False, "a lockbar without a centre isn't one at the cabinet's origin");
			} finally {
				UnityEngine.Object.DestroyImmediate(target.gameObject);
			}
		}

		[Test]
		public void MetadataWritesPhysicalOnlyWhenSet()
		{
			var metadata = new TableMetadata { TableName = "x" };
			var json = Encoding.UTF8.GetString(PackageApi.Packer.Pack(metadata));
			Assert.That(json, Does.Not.Contain("physical"));

			var frame = TableReferenceFrame.Compute(float4x4.identity, float4x4.identity, 0, 952, 0, 2162);
			metadata.Physical = TablePhysicalMetadata.From(frame);
			var roundTrip = PackageApi.Packer.Unpack<TableMetadata>(PackageApi.Packer.Pack(metadata));

			Assert.That(roundTrip.Physical, Is.Not.Null);
			Assert.That(roundTrip.Physical.PlayfieldWidth, Is.EqualTo(frame.PlayfieldWidth).Within(1e-5f));
			Assert.That(roundTrip.Physical.Lockbar.Estimated, Is.True);
			Assert.That(roundTrip.Physical.Lockbar.ToLockbar(), Is.EqualTo(frame.Lockbar));
		}

		[Test]
		public void CabinetLockbarRoundTrips()
		{
			var source = new GameObject("cabinet").AddComponent<CabinetComponent>();
			var target = new GameObject("imported").AddComponent<CabinetComponent>();
			try {
				source.HasLockbar = true;
				source.LockbarCenter = new Vector3(0.1f, 0.2f, -0.3f);
				source.LockbarWidth = 0.75f;
				source.LockbarHeight = 0.95f;

				target.Unpack(source.Pack());

				Assert.That(target.HasLockbar, Is.True);
				Assert.That(target.LockbarCenter, Is.EqualTo(source.LockbarCenter));
				Assert.That(target.LockbarWidth, Is.EqualTo(0.75f));
				Assert.That(target.LockbarHeight, Is.EqualTo(0.95f));

			} finally {
				UnityEngine.Object.DestroyImmediate(source.gameObject);
				UnityEngine.Object.DestroyImmediate(target.gameObject);
			}
		}

		[Test]
		public void CabinetWithoutLockbarStaysWithout()
		{
			var source = new GameObject("cabinet").AddComponent<CabinetComponent>();
			var target = new GameObject("imported").AddComponent<CabinetComponent>();
			try {
				target.HasLockbar = true;
				target.Unpack(source.Pack());
				Assert.That(target.HasLockbar, Is.False);

				// packages from before wrote an empty object
				target.HasLockbar = true;
				target.Unpack(PackageApi.Packer.Empty);
				Assert.That(target.HasLockbar, Is.False);

			} finally {
				UnityEngine.Object.DestroyImmediate(source.gameObject);
				UnityEngine.Object.DestroyImmediate(target.gameObject);
			}
		}

		[Test]
		public void CabinetLockbarIsHandedOutInTableSpace()
		{
			var table = new GameObject("table");
			try {
				table.AddComponent<TableComponent>();
				var cabinetGo = new GameObject("cabinet");
				cabinetGo.transform.SetParent(table.transform, false);
				// turned around, as some cabinets are
				cabinetGo.transform.localPosition = new Vector3(0f, -0.05f, -1f);
				cabinetGo.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);
				var cabinet = cabinetGo.AddComponent<CabinetComponent>();
				var lockbar = new LockbarReference(new float3(0.25f, 0.02f, -1.25f), 0.7f, 0.92f, LockbarSource.Authored);

				cabinet.SetLockbar(lockbar, table.transform);

				Assert.That(cabinet.HasLockbar, Is.True);
				var back = cabinet.GetLockbar();
				Assert.That(back.HasValue, Is.True);
				Assert.That(math.distance(back.Value.Center, lockbar.Center), Is.LessThan(1e-5f));
				Assert.That(back.Value.Width, Is.EqualTo(0.7f));
				Assert.That(back.Value.HeightAboveFloor, Is.EqualTo(0.92f));
				Assert.That(back.Value.Source, Is.EqualTo(LockbarSource.Authored));

			} finally {
				UnityEngine.Object.DestroyImmediate(table);
			}
		}

		[Test]
		public void FitFindsTheLockbarAtTheFrontTop()
		{
			// a box body from z -1.3 (front) to z 0.2, 0.7 m wide, top at 0.9, a raised front rail (the lockbar)
			// at 0.95, legs down to the floor at 0, and the backbox (not passed) above the back
			var vertices = new List<float3>();
			AddBox(vertices, new float3(-0.35f, 0.6f, -1.3f), new float3(0.35f, 0.9f, 0.2f));
			AddBox(vertices, new float3(-0.36f, 0.9f, -1.32f), new float3(0.36f, 0.95f, -1.24f));
			AddBox(vertices, new float3(-0.35f, 0f, -1.3f), new float3(-0.3f, 0.6f, -1.25f));
			AddBox(vertices, new float3(0.3f, 0f, -1.3f), new float3(0.35f, 0.6f, -1.25f));

			var lockbar = CabinetLockbarFit.FromVertices(vertices, new float3(0f, 0f, 1f));

			Assert.That(lockbar.HasValue, Is.True);
			Assert.That(lockbar.Value.Center.x, Is.EqualTo(0f).Within(1e-4f));
			Assert.That(lockbar.Value.Center.y, Is.EqualTo(0.95f).Within(1e-4f));
			Assert.That(lockbar.Value.Center.z, Is.EqualTo(-1.28f).Within(1e-4f));
			Assert.That(lockbar.Value.Width, Is.EqualTo(0.72f).Within(1e-4f));
			Assert.That(lockbar.Value.HeightAboveFloor, Is.EqualTo(0.95f).Within(1e-4f));
		}

		[Test]
		public void FeetAheadOfTheBodyDoNotMoveTheLockbar()
		{
			// the body and rail as above, legs whose feet stick out 30 cm ahead of the front
			var vertices = new List<float3>();
			AddBox(vertices, new float3(-0.35f, 0.6f, -1.3f), new float3(0.35f, 0.9f, 0.2f));
			AddBox(vertices, new float3(-0.36f, 0.9f, -1.32f), new float3(0.36f, 0.95f, -1.24f));
			AddBox(vertices, new float3(-0.35f, 0f, -1.3f), new float3(-0.3f, 0.6f, -1.25f));
			AddBox(vertices, new float3(0.3f, 0f, -1.3f), new float3(0.35f, 0.6f, -1.25f));
			AddBox(vertices, new float3(-0.4f, 0f, -1.62f), new float3(-0.25f, 0.05f, -1.25f));
			AddBox(vertices, new float3(0.25f, 0f, -1.62f), new float3(0.4f, 0.05f, -1.25f));

			var lockbar = CabinetLockbarFit.FromVertices(vertices, new float3(0f, 0f, 1f));

			Assert.That(lockbar.HasValue, Is.True);
			Assert.That(lockbar.Value.Center.y, Is.EqualTo(0.95f).Within(1e-4f));
			Assert.That(lockbar.Value.Center.z, Is.EqualTo(-1.28f).Within(1e-4f));
			Assert.That(lockbar.Value.Width, Is.EqualTo(0.72f).Within(1e-4f));
			Assert.That(lockbar.Value.HeightAboveFloor, Is.EqualTo(0.95f).Within(1e-4f));
		}

		[Test]
		public void ALeglessBodyRisingToTheBackKeepsTheLockbarAtTheFront()
		{
			// no legs, the body 40 cm high at the front and 55 cm at the back
			var vertices = new List<float3>();
			foreach (var x in new[] { -0.35f, 0.35f }) {
				vertices.Add(new float3(x, 0f, -1.3f));
				vertices.Add(new float3(x, 0.4f, -1.3f));
				vertices.Add(new float3(x, 0f, 0.2f));
				vertices.Add(new float3(x, 0.55f, 0.2f));
			}

			var lockbar = CabinetLockbarFit.FromVertices(vertices, new float3(0f, 0f, 1f));

			Assert.That(lockbar.HasValue, Is.True);
			Assert.That(lockbar.Value.Center.z, Is.EqualTo(-1.3f).Within(1e-4f));
			Assert.That(lockbar.Value.Center.y, Is.EqualTo(0.4f).Within(1e-4f));
		}

		[TestCase(0.35f, 0.55f)]
		[TestCase(0.19f, 0.25f)]
		public void APitchedLeglessBodyKeepsTheLockbarAtTheFront(float frontHeight, float rearHeight)
		{
			// no legs, pitched 8° down to the front
			var pitch = quaternion.AxisAngle(new float3(1f, 0f, 0f), math.radians(-8f));
			var vertices = new List<float3>();
			foreach (var x in new[] { -0.35f, 0.35f }) {
				vertices.Add(math.mul(pitch, new float3(x, 0f, -0.65f)));
				vertices.Add(math.mul(pitch, new float3(x, frontHeight, -0.65f)));
				vertices.Add(math.mul(pitch, new float3(x, 0f, 0.65f)));
				vertices.Add(math.mul(pitch, new float3(x, rearHeight, 0.65f)));
			}
			var frontTop = math.mul(pitch, new float3(0f, frontHeight, -0.65f));

			var lockbar = CabinetLockbarFit.FromVertices(vertices, new float3(0f, 0f, 1f));

			Assert.That(lockbar.HasValue, Is.True);
			Assert.That(lockbar.Value.Center.z, Is.LessThan(-0.4f), "at the front, not the back");
			Assert.That(lockbar.Value.Center.y, Is.EqualTo(frontTop.y).Within(1e-4f));
		}

		[Test]
		public void FitWithoutLegsUsesTheDefaultHeight()
		{
			var vertices = new List<float3>();
			AddBox(vertices, new float3(-0.35f, 0.6f, -1.3f), new float3(0.35f, 0.9f, 0.2f));

			var lockbar = CabinetLockbarFit.FromVertices(vertices, new float3(0f, 0f, 1f));

			Assert.That(lockbar.HasValue, Is.True);
			Assert.That(lockbar.Value.HeightAboveFloor, Is.EqualTo(TableReferenceFrame.DefaultLockbarHeight));
		}

		[Test]
		public void FitWithoutVerticesIsNothing()
		{
			Assert.That(CabinetLockbarFit.FromVertices(new List<float3>(), new float3(0, 0, 1)), Is.Null);
		}

		private static void AddBox(List<float3> vertices, float3 min, float3 max)
		{
			for (var i = 0; i < 8; i++) {
				vertices.Add(new float3((i & 1) == 0 ? min.x : max.x, (i & 2) == 0 ? min.y : max.y, (i & 4) == 0 ? min.z : max.z));
			}
		}

		private string WritePackage(string name, string tableJson)
		{
			var package = Path.Combine(_root, name);
			using var archive = new ZipArchive(File.Create(package), ZipArchiveMode.Create);
			using var writer = new StreamWriter(archive.CreateEntry("table/table.json").Open());
			writer.Write(tableJson);
			return package;
		}
	}
}
