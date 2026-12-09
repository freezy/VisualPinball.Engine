// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
//
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using VisualPinball.Engine.Common;
using VisualPinball.Unity.Simulation;
using Object = UnityEngine.Object;

namespace VisualPinball.Unity.Test
{
	public class WireInputActionTests
	{
		private sealed class Destination : IApiWireDeviceDest, IApiWireDest
		{
			public readonly List<bool> Changes = new();

			public IApiWireDest Wire(string deviceItem) => this;
			public void OnChange(bool enabled) => Changes.Add(enabled);
		}

		private const string Launch = InputConstants.ActionPlunger;

		private GameObject _table;
		private Player _player;
		private SolenoidComponent _device;
		private WirePlayer _wires;
		private Destination _coil;
		private string _actionsFolder;
		private InputActionAsset _actions;
		private bool _hostBindingsPolled;

		[SetUp]
		public void SetUp()
		{
			// neither component wakes up in edit mode: the wires are the player's own, set up by hand
			_table = new GameObject("WireInputActionTests") { hideFlags = HideFlags.HideAndDontSave };
			_player = _table.AddComponent<Player>();
			_player.UpdateDuringGameplay = false;
			_device = _table.AddComponent<SolenoidComponent>();
			_coil = new Destination();

			// actions of its own, not the project's
			_actionsFolder = Path.Combine(Path.GetTempPath(), "WireInputActionTests-" + Guid.NewGuid().ToString("N"));
			var input = new InputManager(_actionsFolder);
			_actions = (InputActionAsset)typeof(InputManager).GetField("_asset", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(input);

			_hostBindingsPolled = true;
			_wires = (WirePlayer)typeof(Player).GetField("_wirePlayer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(_player);
			_wires.HostBindingsPolled = () => _hostBindingsPolled;
			_wires.Awake(null, input, null, _player, null);
			_wires.RegisterWireDevice(_device, _coil);
			AddWire(Launch);
		}

		[TearDown]
		public void TearDown()
		{
			Object.DestroyImmediate(_actions);
			Object.DestroyImmediate(_table);
			if (Directory.Exists(_actionsFolder)) {
				Directory.Delete(_actionsFolder, true);
			}
		}

		private void AddWire(string inputAction)
		{
			_wires.AddWire(new WireMapping {
				Id = "wire " + inputAction,
				Source = SwitchSource.InputSystem,
				SourceInputActionMap = InputConstants.MapCabinetSwitches,
				SourceInputAction = inputAction,
				DestinationDevice = _device,
				DestinationDeviceItem = SolenoidComponent.CoilItem,
			});
		}

		[Test]
		public void ABoundButtonReachesTheWire()
		{
			// a plunger's pull coil has no simulation thread path: it pulls and fires on the main thread,
			// from what the simulation thread reports to the player
			_player.NotifyCabinetInputAction(Launch, true);
			Assert.That(_coil.Changes, Is.EqualTo(new[] { true }));

			_player.NotifyCabinetInputAction(Launch, false);
			Assert.That(_coil.Changes, Is.EqualTo(new[] { true, false }));
		}

		[Test]
		public void TheHostBindingsReplaceTheKey()
		{
			// the key of the Unity Input System is not the one the host bound to the action
			_wires.HandleInputSystemAction(Launch, true);
			_wires.HandleInputSystemAction(Launch, false);
			Assert.That(_coil.Changes, Is.Empty);

			_wires.HandleNativeInputAction(Launch, true);
			_wires.HandleInputSystemAction(Launch, true);
			_wires.HandleInputSystemAction(Launch, false);
			Assert.That(_coil.Changes, Is.EqualTo(new[] { true }), "letting go of the key doesn't release the bound button");
		}

		[Test]
		public void WithoutHostBindingsTheKeyKeepsTheWire()
		{
			// native input polls the same default key then: one tap is one pull, in whichever order the two report it
			_hostBindingsPolled = false;
			_wires.HandleInputSystemAction(Launch, true);
			_wires.HandleNativeInputAction(Launch, true);
			_wires.HandleInputSystemAction(Launch, false);
			_wires.HandleNativeInputAction(Launch, false);
			Assert.That(_coil.Changes, Is.EqualTo(new[] { true, false }), "overlapping");

			_coil.Changes.Clear();
			_wires.HandleInputSystemAction(Launch, true);
			_wires.HandleInputSystemAction(Launch, false);
			_wires.HandleNativeInputAction(Launch, true);
			_wires.HandleNativeInputAction(Launch, false);
			Assert.That(_coil.Changes, Is.EqualTo(new[] { true, false }), "one after the other");
		}

		[Test]
		public void ARepeatedEdgeDoesNotReachTheWire()
		{
			// the observers of native input are rearmed with a release of every action
			_wires.HandleNativeInputAction(Launch, false);
			Assert.That(_coil.Changes, Is.Empty, "a plunger that isn't pulled doesn't fire");

			_wires.HandleNativeInputAction(Launch, true);
			_wires.HandleNativeInputAction(Launch, true);
			_wires.HandleNativeInputAction(Launch, false);
			_wires.HandleNativeInputAction(Launch, false);
			Assert.That(_coil.Changes, Is.EqualTo(new[] { true, false }));
		}

		[Test]
		public void ARearmUnderAHeldButtonLetsGoOnce()
		{
			// an edge may have been dropped with the rearm, so the wire lets go like every other observer,
			// and the button's own release, if it comes after all, changes nothing
			_wires.HandleNativeInputAction(Launch, true);
			_wires.HandleNativeInputAction(Launch, false);
			_wires.HandleNativeInputAction(Launch, false);
			Assert.That(_coil.Changes, Is.EqualTo(new[] { true, false }));
		}

		[Test]
		public void TheSyntheticPressComesWithTheButtonUnderHostBindings()
		{
			// the simulation thread merges the auto plunger's press into what it reports: the main thread's
			// own must not pull a second time
			_wires.SetSyntheticHold(Launch, true);
			_wires.SetSyntheticHold(Launch, false);
			Assert.That(_coil.Changes, Is.Empty);

			_wires.HandleNativeInputAction(Launch, true);
			_wires.SetSyntheticHold(Launch, true);
			_wires.SetSyntheticHold(Launch, false);
			_wires.HandleNativeInputAction(Launch, false);
			Assert.That(_coil.Changes, Is.EqualTo(new[] { true, false }));
		}

		[Test]
		public void ASyntheticPressThatWaitedIsTakenOnceTheHostBindingsStop()
		{
			// native input stopped before the simulation thread's own press got here
			_wires.SetSyntheticHold(Launch, true);
			Assert.That(_coil.Changes, Is.Empty);

			_hostBindingsPolled = false;
			_wires.ApplyWaitingSyntheticHolds();
			_wires.ApplyWaitingSyntheticHolds();
			Assert.That(_coil.Changes, Is.EqualTo(new[] { true }));

			_wires.SetSyntheticHold(Launch, false);
			Assert.That(_coil.Changes, Is.EqualTo(new[] { true, false }));
		}

		[Test]
		public void ASyntheticPressThatWaitedTakesOverFromTheSimulationThreads()
		{
			// the simulation thread's press got here, then native input stopped: its observers are rearmed with a
			// release, and the launch goes on as one pull
			_wires.SetSyntheticHold(Launch, true);
			_wires.HandleNativeInputAction(Launch, true);
			_hostBindingsPolled = false;
			_wires.HandleNativeInputAction(Launch, false);
			_wires.ApplyWaitingSyntheticHolds();
			Assert.That(_coil.Changes, Is.EqualTo(new[] { true }));

			_wires.SetSyntheticHold(Launch, false);
			Assert.That(_coil.Changes, Is.EqualTo(new[] { true, false }));
		}

		[Test]
		public void ASyntheticPressThatIsOverDoesNotWait()
		{
			_wires.SetSyntheticHold(Launch, true);
			_wires.SetSyntheticHold(Launch, false);
			_hostBindingsPolled = false;
			_wires.ApplyWaitingSyntheticHolds();
			Assert.That(_coil.Changes, Is.Empty);
		}

		[Test]
		public void TheKeyAndTheSyntheticPressHoldTheWireTogetherWithoutHostBindings()
		{
			_hostBindingsPolled = false;
			_wires.HandleInputSystemAction(Launch, true);
			_wires.SetSyntheticHold(Launch, true);
			_wires.HandleInputSystemAction(Launch, false);
			Assert.That(_coil.Changes, Is.EqualTo(new[] { true }), "the synthetic press still holds");

			_wires.SetSyntheticHold(Launch, false);
			Assert.That(_coil.Changes, Is.EqualTo(new[] { true, false }));
		}

		[Test]
		public void AHoldStillLetsGoAfterTheOtherSideTookOver()
		{
			_hostBindingsPolled = false;
			_wires.HandleInputSystemAction(Launch, true);
			_hostBindingsPolled = true;
			_wires.HandleInputSystemAction(Launch, false);
			Assert.That(_coil.Changes, Is.EqualTo(new[] { true, false }), "a key from before the host's bindings");

			_coil.Changes.Clear();
			_wires.HandleNativeInputAction(Launch, true);
			_hostBindingsPolled = false;
			_wires.HandleNativeInputAction(Launch, false);
			Assert.That(_coil.Changes, Is.EqualTo(new[] { true, false }), "a button from under the host's bindings");

			_coil.Changes.Clear();
			_wires.SetSyntheticHold(Launch, true);
			_hostBindingsPolled = true;
			_wires.SetSyntheticHold(Launch, false);
			Assert.That(_coil.Changes, Is.EqualTo(new[] { true, false }), "a synthetic press from before the host's bindings");
		}

		[Test]
		public void AnActionNativeInputDoesNotReportStaysWithTheKey()
		{
			AddWire(InputConstants.ActionCreateBall);
			_wires.HandleInputSystemAction(InputConstants.ActionCreateBall, true);
			_wires.HandleInputSystemAction(InputConstants.ActionCreateBall, false);
			Assert.That(_coil.Changes, Is.EqualTo(new[] { true, false }));
		}

		[Test]
		public void TheHostBindingsStandForTheActionsNativeInputReports()
		{
			Assert.That(WirePlayer.FollowsNativeInput(Launch, true), Is.True);
			Assert.That(WirePlayer.FollowsNativeInput(InputConstants.ActionLeftFlipper, true), Is.True);
			Assert.That(WirePlayer.FollowsNativeInput(InputConstants.ActionCoinDoorCancel, true), Is.True);
			Assert.That(WirePlayer.FollowsNativeInput(Launch, false), Is.False, "no host bindings are polled");

			Assert.That(WirePlayer.FollowsNativeInput(InputConstants.ActionTilt, true), Is.False, "goes to the tilt bob");
			Assert.That(WirePlayer.FollowsNativeInput(InputConstants.ActionPlungerAnalog, true), Is.False, "an axis");
			Assert.That(WirePlayer.FollowsNativeInput(InputConstants.ActionCreateBall, true), Is.False, "unknown to native input");
		}

		[Test]
		public void ControllerBindingsAloneAreHostBindings()
		{
			// set directly, so that nothing is sent to a native input that is running
			var controls = typeof(NativeInputManager).GetField("_configuredControlBindings", BindingFlags.Static | BindingFlags.NonPublic)!;
			var keysBefore = NativeInputManager.ConfiguredBindings;
			var controlsBefore = controls.GetValue(null);
			try {
				NativeInputManager.ConfiguredBindings = null;
				controls.SetValue(null, Array.Empty<NativeInputApi.InputControlBinding>());
				Assert.That(NativeInputManager.HasHostBindings, Is.False, "the built-in defaults");

				// a host that binds controller buttons and leaves the keyboard at its defaults
				Assert.That(NativeInputApi.InputControlBinding.TryCreate(NativeInputApi.InputAction.Plunge, 0,
					NativeInputApi.InputControlKind.Button, 0, 0f, "device", out var button), Is.True);
				controls.SetValue(null, new[] { button });
				Assert.That(NativeInputManager.HasHostBindings, Is.True);

				controls.SetValue(null, Array.Empty<NativeInputApi.InputControlBinding>());
				NativeInputManager.ConfiguredBindings = new List<NativeInputApi.InputBinding>();
				Assert.That(NativeInputManager.HasHostBindings, Is.True, "no key at all is the host's choice too");
			} finally {
				NativeInputManager.ConfiguredBindings = keysBefore;
				controls.SetValue(null, controlsBefore);
			}
		}

		[Test]
		public void NoEdgeReachesTheWiresOfATableThatIsGone()
		{
			_wires.HandleNativeInputAction(Launch, true);
			_wires.OnDestroy();
			_wires.HandleNativeInputAction(Launch, false);
			Assert.That(_coil.Changes, Is.EqualTo(new[] { true }), "the release would fire a plunger whose physics is gone");
		}
	}
}
