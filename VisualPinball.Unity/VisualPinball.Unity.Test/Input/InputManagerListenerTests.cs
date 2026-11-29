// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
//
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Reflection;
using NUnit.Framework;
using UnityEngine.InputSystem;

namespace VisualPinball.Unity.Test
{
	public class InputManagerListenerTests
	{
		private static InputActionAsset Actions(InputManager input)
			=> (InputActionAsset)typeof(InputManager).GetField("_asset", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(input);

		// counts the maps going off: what a listener gets when the actions are disabled, after the cancellations of
		// the ones held
		private static Action<object, InputActionChange> Counting(Action count) => (_, change) => {
			if (change == InputActionChange.ActionMapDisabled) {
				count();
			}
		};

		[Test]
		public void TheActionsStayOnUntilTheLastListenerLeaves()
		{
			// disabling the actions cancels the ones held, and the cancellations reach whoever still listens: the plunger
			// key that quit the table fired the plunger of a table whose physics was already gone
			var input = new InputManager();
			var actions = Actions(input);
			var map = actions.actionMaps[0];
			var wasEnabled = actions.enabled;
			int playerHeard = 0, switchesHeard = 0, wiresHeard = 0, everybodyHeard = 0;
			var player = Counting(() => playerHeard++);
			var switches = Counting(() => switchesHeard++);
			var wires = Counting(() => wiresHeard++);
			var everybody = Counting(() => everybodyHeard++);
			InputSystem.onActionChange += everybody;
			try {
				input.Enable(player);
				input.Enable(wires);
				input.Enable(wires);

				map.Disable();
				map.Enable();
				Assert.That(everybodyHeard, Is.EqualTo(1), "one map went off");
				Assert.That((playerHeard, wiresHeard), Is.EqualTo((1, 1)), "the wires listen once");

				input.Disable(player);
				Assert.That(actions.enabled, Is.True, "the wires still listen");

				input.Disable(switches);
				Assert.That(actions.enabled, Is.True, "the switches never listened");

				input.Disable(wires);
				Assert.That(actions.enabled, Is.False, "nobody listens anymore, and the wires listened once");
				Assert.That(everybodyHeard, Is.GreaterThan(1), "the maps went off");
				Assert.That((playerHeard, switchesHeard, wiresHeard), Is.EqualTo((1, 0, 1)), "the actions went off after their listeners left");

			} finally {
				InputSystem.onActionChange -= everybody;
				input.Disable(player);
				input.Disable(wires);
				if (wasEnabled) {
					actions.Enable();
				}
			}
		}
	}
}
