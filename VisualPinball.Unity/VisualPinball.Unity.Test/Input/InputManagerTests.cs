// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
//
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.Linq;
using NUnit.Framework;
using VisualPinball.Engine.Common;

namespace VisualPinball.Unity.Test
{
	public class InputManagerTests
	{
		private string _directory;

		[SetUp]
		public void SetUp() => _directory = Path.Combine(Path.GetTempPath(), "vpe-input-manager-tests-" + Path.GetRandomFileName());

		[TearDown]
		public void TearDown()
		{
			if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
		}

		// the engine's default bindings, not the ones of the project the test runs in
		private InputManager DefaultBindings() => new InputManager(_directory);

		[Test]
		public void NoControllerChangesTheTimeScaleByDefault()
		{
			var inputManager = DefaultBindings();
			var slowMotion = inputManager.FindAction(InputConstants.MapDebug, InputConstants.ActionSlowMotion);
			var timeLapse = inputManager.FindAction(InputConstants.MapDebug, InputConstants.ActionTimeLapse);

			// a gamepad's stick nudges too: what sets the time scale is up to the user
			Assert.That(slowMotion.bindings.Select(b => b.path), Is.EqualTo(new[] { "<Keyboard>/s" }));
			Assert.That(timeLapse.bindings, Is.Empty);
		}

		[Test]
		public void ReleasingTheSlowMotionKeyLeavesItUnbound()
		{
			var inputManager = DefaultBindings();
			var slowMotion = inputManager.FindAction(InputConstants.MapDebug, InputConstants.ActionSlowMotion);
			var leftFlipper = inputManager.FindAction(InputConstants.MapCabinetSwitches, InputConstants.ActionLeftFlipper);
			var flipperBindings = leftFlipper.bindings.Select(b => b.effectivePath).ToArray();

			inputManager.DisableKeyboardBindings(InputConstants.MapDebug, InputConstants.ActionSlowMotion);

			Assert.That(slowMotion.bindings.Select(b => b.effectivePath), Is.All.Empty);
			Assert.That(flipperBindings, Is.Not.Empty);
			Assert.That(leftFlipper.bindings.Select(b => b.effectivePath), Is.EqualTo(flipperBindings));
		}
	}
}
