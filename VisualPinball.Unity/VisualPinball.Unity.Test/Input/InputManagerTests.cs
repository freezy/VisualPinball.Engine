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
		public void DisabledTimeScaleActionsListenToNoDevice()
		{
			var inputManager = DefaultBindings();
			var slowMotion = inputManager.FindAction(InputConstants.MapDebug, InputConstants.ActionSlowMotion);
			var timeLapse = inputManager.FindAction(InputConstants.MapDebug, InputConstants.ActionTimeLapse);
			// the defaults put both on the gamepad's left stick, which also nudges
			Assert.That(slowMotion.bindings.Select(b => b.effectivePath), Has.Some.StartsWith("<Gamepad>/leftStick"));
			Assert.That(timeLapse.bindings.Select(b => b.effectivePath), Has.Some.StartsWith("<Gamepad>/leftStick"));

			inputManager.DisableBindings(InputConstants.MapDebug, InputConstants.ActionSlowMotion);
			inputManager.DisableBindings(InputConstants.MapDebug, InputConstants.ActionTimeLapse);

			Assert.That(slowMotion.bindings.Select(b => b.effectivePath), Is.All.Empty);
			Assert.That(timeLapse.bindings.Select(b => b.effectivePath), Is.All.Empty);
		}

		[Test]
		public void DisablingAnActionKeepsTheOtherActionsBound()
		{
			var inputManager = DefaultBindings();
			var leftFlipper = inputManager.FindAction(InputConstants.MapCabinetSwitches, InputConstants.ActionLeftFlipper);

			inputManager.DisableBindings(InputConstants.MapDebug, InputConstants.ActionSlowMotion);

			Assert.That(leftFlipper.bindings.Select(b => b.effectivePath), Is.EqualTo(leftFlipper.bindings.Select(b => b.path)));
			Assert.That(leftFlipper.bindings.Select(b => b.effectivePath), Has.Some.StartsWith("<Gamepad>"));
		}
	}
}
