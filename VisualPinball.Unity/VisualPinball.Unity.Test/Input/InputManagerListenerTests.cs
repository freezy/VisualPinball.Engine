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

		[Test]
		public void TheActionsStayOnUntilTheLastListenerLeaves()
		{
			// disabling the actions cancels the ones held, and the cancellations reach whoever still listens: the plunger
			// key that quit the table fired the plunger of a table whose physics was already gone
			var input = new InputManager();
			var actions = Actions(input);
			var wasEnabled = actions.enabled;
			Action<object, InputActionChange> player = (_, _) => { };
			Action<object, InputActionChange> switches = (_, _) => { };
			Action<object, InputActionChange> wires = (_, _) => { };
			try {
				input.Enable(player);
				input.Enable(wires);
				input.Enable(wires);

				input.Disable(player);
				Assert.That(actions.enabled, Is.True, "the wires still listen");

				input.Disable(switches);
				Assert.That(actions.enabled, Is.True, "the switches never listened");

				input.Disable(wires);
				Assert.That(actions.enabled, Is.False, "nobody listens anymore, and the wires listened once");

			} finally {
				input.Disable(player);
				input.Disable(wires);
				if (wasEnabled) {
					actions.Enable();
				}
			}
		}
	}
}
