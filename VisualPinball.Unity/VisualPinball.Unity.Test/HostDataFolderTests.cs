// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
// https://github.com/freezy/VisualPinball.Engine
//
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.IO;
using NUnit.Framework;

namespace VisualPinball.Unity.Test
{
	/// <summary>
	/// The folders a host can move: where gamelogic engines keep their data, and where packaged content is extracted to.
	/// </summary>
	public class HostDataFolderTests
	{
		private string _root;
		private string _dataRootOverride;
		private string _defaultCacheRoot;

		[SetUp]
		public void SetUp()
		{
			_root = Path.Combine(Path.GetTempPath(), "vpe-host-folders-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(_root);
			_dataRootOverride = GamelogicPaths.DataRootOverride;
			_defaultCacheRoot = PackagedContentResolver.DefaultCacheRoot;
			GamelogicPaths.DataRootOverride = null;
			PackagedContentResolver.DefaultCacheRoot = null;
		}

		[TearDown]
		public void TearDown()
		{
			GamelogicPaths.DataRootOverride = _dataRootOverride;
			PackagedContentResolver.DefaultCacheRoot = _defaultCacheRoot;
			if (Directory.Exists(_root)) {
				Directory.Delete(_root, true);
			}
		}

		[Test]
		public void TheDataRootIsInTheProfileUnlessTheHostMovesIt()
		{
			var profile = GamelogicPaths.DataRoot;
			Assert.That(Path.GetFileName(profile), Is.EqualTo("Visual Pinball Engine"));

			var moved = Path.Combine(_root, "data");
			GamelogicPaths.DataRootOverride = moved;
			Assert.That(GamelogicPaths.DataRoot, Is.EqualTo(moved));
			Assert.That(Directory.Exists(moved), Is.False, "asking where the folder is doesn't create it");

			GamelogicPaths.DataRootOverride = null;
			Assert.That(GamelogicPaths.DataRoot, Is.EqualTo(profile));
		}

		[TestCase("")]
		[TestCase("   ")]
		public void AnEmptyDataRootOverrideIsNone(string value)
		{
			var profile = GamelogicPaths.DataRoot;

			GamelogicPaths.DataRootOverride = value;

			Assert.That(GamelogicPaths.DataRootOverride, Is.Null);
			Assert.That(GamelogicPaths.DataRoot, Is.EqualTo(profile));
		}

		[Test]
		public void PackagedContentGoesToTheDefaultCacheRootOfTheHost()
		{
			var cache = Path.Combine(_root, "content");
			PackagedContentResolver.DefaultCacheRoot = cache;

			_ = new PackagedContentResolver(Path.Combine(_root, "table.vpe"));

			Assert.That(Directory.Exists(cache), Is.True, "the resolver creates its cache root");
		}

		[Test]
		public void AResolversOwnCacheRootWinsOverTheDefault()
		{
			var cache = Path.Combine(_root, "content");
			var own = Path.Combine(_root, "own");
			PackagedContentResolver.DefaultCacheRoot = cache;

			_ = new PackagedContentResolver(Path.Combine(_root, "table.vpe"), new PackagedContentCacheOptions { CacheRoot = own });

			Assert.That(Directory.Exists(own), Is.True);
			Assert.That(Directory.Exists(cache), Is.False);
		}
	}
}
