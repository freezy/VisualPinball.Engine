// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
//
// SPDX-License-Identifier: GPL-3.0-or-later

using NUnit.Framework;
using VisualPinball.Unity.Simulation;
using Filter = VisualPinball.Unity.Simulation.NativeInputApi.InputCaptureFilter;
using Kind = VisualPinball.Unity.Simulation.NativeInputApi.InputControlKind;
using Kinds = VisualPinball.Unity.Simulation.NativeInputApi.InputCaptureKinds;

namespace VisualPinball.Unity.Test
{
	public class InputCaptureFilterTests
	{
		private static NativeInputApi.InputControlBinding Control(Kind kind, string deviceId)
		{
			var threshold = kind == Kind.Button ? 0f : kind == Kind.AxisAbove ? 0.65f : -0.65f;
			Assert.That(NativeInputApi.InputControlBinding.TryCreate(NativeInputApi.InputAction.Plunge, 0, kind, 2,
				threshold, deviceId, out var control), Is.True);
			return control;
		}

		[Test]
		public void AButtonCaptureLeavesOutAxes()
		{
			var filter = new Filter(Kinds.Buttons, "board");
			Assert.That(filter.Takes(Control(Kind.Button, "board")), Is.True);
			Assert.That(filter.Takes(Control(Kind.AxisAbove, "board")), Is.False);
			Assert.That(filter.Takes(Control(Kind.AxisBelow, "board")), Is.False);
		}

		[Test]
		public void AnAxisCaptureLeavesOutButtons()
		{
			var filter = new Filter(Kinds.Axes, "board");
			Assert.That(filter.Takes(Control(Kind.AxisAbove, "board")), Is.True);
			Assert.That(filter.Takes(Control(Kind.AxisBelow, "board")), Is.True);
			Assert.That(filter.Takes(Control(Kind.Button, "board")), Is.False);
		}

		[Test]
		public void ACaptureForOneDeviceLeavesOutTheOthers()
		{
			var filter = new Filter(Kinds.Buttons, "board");
			Assert.That(filter.Takes(Control(Kind.Button, "board 2")), Is.False);
			Assert.That(filter.TakesKind(Kind.Button), Is.True);
			Assert.That(filter.TakesDevice("board 2"), Is.False);
		}

		[Test]
		public void WithoutADeviceEveryDeviceIsTaken()
		{
			Assert.That(new Filter(Kinds.All).Takes(Control(Kind.Button, "board")), Is.True);
			Assert.That(new Filter(Kinds.All, string.Empty).Takes(Control(Kind.AxisBelow, "board 2")), Is.True);
			Assert.That(new Filter(Kinds.Axes).Takes(Control(Kind.Button, "board")), Is.False);
		}

		[Test]
		public void TheKindsMatchTheNativeFlags()
		{
			Assert.That((int)Kinds.Buttons, Is.EqualTo(1));
			Assert.That((int)Kinds.Axes, Is.EqualTo(2));
			Assert.That(default(Filter).Takes(Control(Kind.Button, "board")), Is.False);
		}
	}
}
