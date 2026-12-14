// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
// https://github.com/freezy/VisualPinball.Engine
//
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using NUnit.Framework;
using VisualPinball.Plugins;

namespace VisualPinball.Unity.Test
{
	/// <summary>
	/// The numbers a table's named mappings are driven by come from the engine the Player runs: the first component on the
	/// manifest's root node that a registered reader understands.
	/// </summary>
	public class PackagedMappingNumbersTests
	{
		private sealed class Reader : IPackagedMappingNumberReader
		{
			public string ComponentType { get; }
			public readonly List<string> Payloads = new List<string>();
			private readonly int? _number;

			public Reader(string componentType, int? number)
			{
				ComponentType = componentType;
				_number = number;
			}

			public MappingNumberLookup Read(ReadOnlyMemory<byte> payload)
			{
				Payloads.Add(Encoding.UTF8.GetString(payload.ToArray()));
				if (_number == null) {
					return null;
				}
				var found = _number.Value;
				return (PluginGameOutputKind kind, string id, out int number) => {
					number = kind == PluginGameOutputKind.Coil && id == "c_named" ? found : 0;
					return number != 0;
				};
			}
		}

		private string _path;
		private Reader _engine;
		private Reader _knowsNone;
		private Reader _later;

		[SetUp]
		public void SetUp()
		{
			_path = Path.Combine(Path.GetTempPath(), $"vpe-mapping-numbers-{Guid.NewGuid():N}.vpe");
			// the registry has no removal, and the integrations' own readers stay registered: types of this run only
			var run = Guid.NewGuid().ToString("N");
			PackagedMappingNumberReaders.Register(_engine = new Reader("Engine" + run, 46));
			PackagedMappingNumberReaders.Register(_knowsNone = new Reader("KnowsNone" + run, null));
			PackagedMappingNumberReaders.Register(_later = new Reader("Later" + run, 48));
		}

		[TearDown]
		public void TearDown()
		{
			File.Delete(_path);
		}

		[Test]
		public void ReadsTheFirstEngineOnTheRootThatAReaderKnows()
		{
			Write("root",
				Node("other", (_engine.ComponentType, "{\"node\":\"other\"}")),
				Node("root", ("NoReader", "{}"), (_knowsNone.ComponentType, "{\"b\":1}"), (_engine.ComponentType, null), (_later.ComponentType, "{}")));

			var numbers = Read();

			Assert.That(Number(numbers, "c_named"), Is.EqualTo(46));
			Assert.That(Number(numbers, "c_other"), Is.Null);
			Assert.That(_knowsNone.Payloads, Is.EqualTo(new[] { "{\"b\":1}" }), "a reader that knows no numbers passes on to the next");
			Assert.That(_engine.Payloads, Is.EqualTo(new[] { Encoding.UTF8.GetString(PackageApi.Packer.Empty) }),
				"the root's component only, and without data as an empty object");
			Assert.That(_later.Payloads, Is.Empty);
		}

		[Test]
		public void FindsNoNumberWithoutARootNode()
		{
			Write(null, Node("root", (_engine.ComponentType, "{}")));

			Assert.That(Number(Read(), "c_named"), Is.Null);
			Assert.That(_engine.Payloads, Is.Empty);
		}

		[Test]
		public void FindsNoNumberWhenNoReaderKnowsTheRootsEngine()
		{
			Write("root", Node("root", ("NoReader", "{}")), Node("other", (_engine.ComponentType, "{}")));

			Assert.That(Number(Read(), "c_named"), Is.Null);
			Assert.That(_engine.Payloads, Is.Empty);
		}

		private MappingNumberLookup Read() => PackagedGameInformation.ReadMappingNumbersAsync(_path).GetAwaiter().GetResult();

		private static int? Number(MappingNumberLookup numbers, string id) => numbers(PluginGameOutputKind.Coil, id, out var number) ? number : (int?)null;

		private static PackagedItems.Node Node(string id, params (string Type, string Data)[] components)
		{
			var node = new PackagedItems.Node { Id = id };
			foreach (var (type, data) in components) {
				node.Components.Add(new PackagedItems.Entry { Type = type, Data = data == null ? null : Encoding.UTF8.GetBytes(data) });
			}
			return node;
		}

		private void Write(string rootNodeId, params PackagedItems.Node[] nodes)
		{
			using var storage = PackageApi.StorageManager.CreateStorage(_path);
			VpePackageManifestIo.Write(storage, new VpePackageManifest {
				WrittenBy = "test",
				RootNodeId = rootNodeId,
				Schemas = new Dictionary<string, int> { [VpePackageSchemas.Items] = VpePackageSchemas.ItemsVersion },
			});
			storage.AddFolder(PackageApi.TableFolder).AddFile(PackageApi.ItemsFile, PackageApi.Packer.FileExtension).SetData(PackagedItems.Write(nodes));
		}
	}
}
