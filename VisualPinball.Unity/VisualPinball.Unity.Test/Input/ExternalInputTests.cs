// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
// https://github.com/freezy/VisualPinball.Engine
//
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using VisualPinball.Engine.Common;
using VisualPinball.Unity.Simulation;
using Object = UnityEngine.Object;

namespace VisualPinball.Unity.Test
{
	/// <summary>
	/// Input from sources other than the native poller (VR controllers), merged with the physical input per
	/// source, and the virtual plunger axis.
	/// </summary>
	public class ExternalInputTests
	{
		private const NativeInputApi.InputAction Flipper = NativeInputApi.InputAction.LeftFlipper;

		private GameObject _go;
		private SimulationThread _simulation;
		private ExternalInputQueue _queue;
		private List<bool> _edges;

		[SetUp]
		public void SetUp()
		{
			_go = new GameObject("External input test");
			_go.SetActive(false);
			_simulation = new SimulationThread(_go.AddComponent<PhysicsEngine>(), null, null);
			_queue = new ExternalInputQueue();
			_simulation.ExternalInput = _queue;
			// as while the simulation runs
			_queue.AcceptsPresses = true;
			_edges = new List<bool>();
			_simulation.MainThreadInputObserver = (action, pressed) => {
				if (action == InputConstants.ActionLeftFlipper) {
					_edges.Add(pressed);
				}
			};
		}

		[TearDown]
		public void TearDown()
		{
			_simulation.Dispose();
			Object.DestroyImmediate(_go);
		}

		[Test]
		public void KeyboardHeldAndControllerReleasedKeepsTheFlipperUp()
		{
			Physical(true);
			External(0, true);
			External(0, false);
			Assert.That(_edges, Is.EqualTo(new[] { true }), "the keyboard still holds it");

			Physical(false);
			Assert.That(_edges, Is.EqualTo(new[] { true, false }));
		}

		[Test]
		public void ControllerHeldAndKeyboardReleasedKeepsTheFlipperUp()
		{
			External(1, true);
			Physical(true);
			Physical(false);
			Assert.That(_edges, Is.EqualTo(new[] { true }), "the controller still holds it");

			External(1, false);
			Assert.That(_edges, Is.EqualTo(new[] { true, false }));
		}

		[Test]
		public void EachSourceHoldsOnItsOwn()
		{
			External(0, true);
			External(1, true);
			External(0, false);
			External(0, false);
			Assert.That(_edges, Is.EqualTo(new[] { true }));

			_queue.ReleaseSource(1);
			Process();
			Assert.That(_edges, Is.EqualTo(new[] { true, false }));
		}

		[Test]
		public void ReleasingASourceLetsGoOfAllItHolds()
		{
			var start = new List<bool>();
			_simulation.MainThreadInputObserver = (action, pressed) => {
				if (action == InputConstants.ActionLeftFlipper) _edges.Add(pressed);
				if (action == InputConstants.ActionStartGame) start.Add(pressed);
			};
			Assert.That(_queue.Submit(2, Flipper, true), Is.True);
			Assert.That(_queue.Submit(2, NativeInputApi.InputAction.Start, true), Is.True);
			Process();

			_queue.ReleaseSource(2);
			Process();

			Assert.That(_edges, Is.EqualTo(new[] { true, false }));
			Assert.That(start, Is.EqualTo(new[] { true, false }));
		}

		[Test]
		public void PressesAreDroppedWhileTheGameDoesNotRunButReleasesGoThrough()
		{
			External(0, true);
			// paused
			_queue.AcceptsPresses = false;
			Assert.That(_queue.Submit(1, Flipper, true), Is.False);
			Assert.That(_queue.Submit(0, Flipper, false), Is.True);
			Process();

			Assert.That(_edges, Is.EqualTo(new[] { true, false }));
		}

		[Test]
		public void PauseKeepsWhatIsHeldAndLetsReleasesThroughOnResume()
		{
			Physical(true);
			External(0, true);

			_simulation.Pause();
			try {
				// the managed gate drops what the native poller sends while paused; the native latch holds the
				// release back until resume
				_simulation.EnqueueInputEvent(new NativeInputApi.InputEvent {
					EventType = (int)NativeInputApi.InputEventType.Action,
					Action = (int)Flipper,
					Value = 0f
				});
				Assert.That(_queue.Submit(1, Flipper, true), Is.False, "no new press while paused");
				Assert.That(_queue.Submit(0, Flipper, false), Is.True, "releases go through");
			} finally {
				_simulation.Resume();
			}
			_queue.AcceptsPresses = true;

			Process();
			Assert.That(_edges, Is.EqualTo(new[] { true }), "the keyboard still holds it");

			// what the native latch publishes on resume
			Physical(false);
			Assert.That(_edges, Is.EqualTo(new[] { true, false }));
		}

		[Test]
		public void HandingTheHoldOverWithinATickKeepsTheFlipperUp()
		{
			Physical(true);
			// the keyboard lets go as the controller presses, in the same tick
			EnqueuePhysical(false);
			Assert.That(_queue.Submit(0, Flipper, true), Is.True);
			Process();
			Assert.That(_edges, Is.EqualTo(new[] { true }));

			// and back: the keyboard presses as the controller lets go
			EnqueuePhysical(true);
			Assert.That(_queue.Submit(0, Flipper, false), Is.True);
			Process();
			Assert.That(_edges, Is.EqualTo(new[] { true }));
		}

		[Test]
		public void ATapWithinATickStillFlips()
		{
			Assert.That(_queue.Submit(0, Flipper, true), Is.True);
			Assert.That(_queue.Submit(0, Flipper, false), Is.True);
			Process();

			Assert.That(_edges, Is.EqualTo(new[] { true, false }));
		}

		[Test]
		public void TwoTapsWithinATickAreTwoTaps()
		{
			for (var i = 0; i < 2; i++) {
				Assert.That(_queue.Submit(0, Flipper, true), Is.True);
				Assert.That(_queue.Submit(0, Flipper, false), Is.True);
			}
			Process();

			Assert.That(_edges, Is.EqualTo(new[] { true, false, true, false }));
		}

		[Test]
		public void ATapDoesNotInterruptAnotherHold()
		{
			External(0, true);
			// the keyboard presses as the controller lets go and grabs again, all before the next tick
			EnqueuePhysical(true);
			Assert.That(_queue.Submit(0, Flipper, false), Is.True);
			Assert.That(_queue.Submit(0, Flipper, true), Is.True);
			Process();

			Assert.That(_edges, Is.EqualTo(new[] { true }), "held throughout");
		}

		[Test]
		public void OnlyTheAttachedReaderTakesEvents()
		{
			var queue = new ExternalInputQueue { AcceptsPresses = true };
			object before = new(), now = new();
			queue.Attach(before);
			queue.Attach(now);
			queue.Submit(0, NativeInputApi.InputAction.LeftFlipper, true);
			Assert.That(queue.TryDequeue(before, out _), Is.False, "a press for the new attachment isn't the old one's");
			queue.Detach(before);
			Assert.That(queue.TryDequeue(now, out var evt), Is.True, "nor can the old one take the queue from it");
			Assert.That(evt.Pressed, Is.True);
		}

		[Test]
		public void AReattachedQueueBringsNothingOld()
		{
			External(0, true);
			Assert.That(_queue.Submit(1, NativeInputApi.InputAction.LeftFlipper, true), Is.True);
			var other = new ExternalInputQueue();
			_simulation.ExternalInput = other;
			_simulation.ExternalInput = _queue;
			Process();

			Assert.That(_edges, Is.EqualTo(new[] { true, false }), "the old hold goes and the press from before isn't replayed");
		}

		[Test]
		public void ANewQueueLetsGoOfWhatTheOldOneHeld()
		{
			External(0, true);
			_simulation.ExternalInput = new ExternalInputQueue();
			Process();

			Assert.That(_edges, Is.EqualTo(new[] { true, false }));
		}

		[Test]
		public void ANewQueuesHoldStaysHeld()
		{
			External(0, true);
			var queue = new ExternalInputQueue();
			_simulation.ExternalInput = queue;
			queue.AcceptsPresses = true; // as while the simulation runs
			Assert.That(queue.Submit(0, Flipper, true), Is.True);
			Process();
			Process();

			Assert.That(_edges, Is.EqualTo(new[] { true, false, true }), "the old hold goes, the new one stays");
		}

		[Test]
		public void ReleasesAreNeverDropped()
		{
			Assert.That(_queue.Submit(3, Flipper, true), Is.True);
			Process();
			FillTheQueue();
			_queue.ReleaseSource(3);
			Process();

			Assert.That(_edges, Is.EqualTo(new[] { true, false }));
		}

		[Test]
		public void AFullQueueKeepsTheLastState()
		{
			Assert.That(_queue.Submit(3, Flipper, true), Is.True);
			Process();
			FillTheQueue();
			// let go and grab again while the queue is full: nothing newer may overtake the release
			Assert.That(_queue.Submit(3, Flipper, false), Is.True);
			Assert.That(_queue.Submit(3, Flipper, true), Is.True);
			Process();

			Assert.That(_edges, Is.EqualTo(new[] { true }), "still held");
			Assert.That(_queue.DroppedCount, Is.EqualTo(1), "the tap in between is merged away");

			// and the queue takes events again once that's drained
			External(3, false);
			Assert.That(_edges, Is.EqualTo(new[] { true, false }));
		}

		[Test]
		public void AStoppedSimulationTakesNoPresses()
		{
			var queue = new ExternalInputQueue();
			queue.AcceptsPresses = true;
			_simulation.ExternalInput = queue;

			Assert.That(queue.AcceptsPresses, Is.False, "the simulation thread isn't running");
			Assert.That(_queue.AcceptsPresses, Is.False, "the old queue is let go of");
			Assert.That(queue.Submit(0, Flipper, true), Is.False);
		}

		[Test]
		public void SourcesAndActionsAreChecked()
		{
			Assert.Throws<ArgumentOutOfRangeException>(() => _queue.Submit(ExternalInputQueue.MaxSources, Flipper, true));
			Assert.Throws<ArgumentOutOfRangeException>(() => _queue.Submit(-1, Flipper, true));
			Assert.Throws<ArgumentOutOfRangeException>(() => _queue.Submit(0, NativeInputApi.InputAction.PlungerAnalog, true));
		}

		[Test]
		public void VirtualAxisIsOffByDefault()
		{
			var physics = _go.GetComponent<PhysicsEngine>();
			var sensors = new PlungerSensorSystem(physics);

			Assert.That(sensors.HasVirtualAxis, Is.False);
			Assert.That(SensorSlots(physics), Is.EqualTo(1), "only the Unity fallback, as before");
			Assert.That(sensors.SubmitVirtualAxis(0.5f, 1.0), Is.False);
		}

		[Test]
		public void VirtualAxisTakesTheSlotAfterTheFallback()
		{
			var physics = _go.GetComponent<PhysicsEngine>();
			var sensors = new PlungerSensorSystem(physics);
			sensors.ConfigureSensors(new[] { new PlungerSensorConfig() });

			Assert.That(sensors.SetVirtualAxisEnabled(true), Is.True);
			Assert.That(SensorSlots(physics), Is.EqualTo(3));
			Assert.That(sensors.SubmitVirtualAxis(1.5f, 2.0), Is.True);
			var sample = PendingSamples(physics).Last();
			Assert.That(sample.SensorIndex, Is.EqualTo(2));
			Assert.That(sample.Channel, Is.EqualTo(PlungerSensorChannel.Position));
			Assert.That(sample.Value, Is.EqualTo(1f), "clamped to fully retracted");
			Assert.That(sample.TimestampUsec, Is.EqualTo(2000000));

			// configuring the sensors again keeps it
			sensors.ConfigureSensors(Array.Empty<PlungerSensorConfig>());
			Assert.That(sensors.HasVirtualAxis, Is.True);
			Assert.That(SensorSlots(physics), Is.EqualTo(2));

			Assert.That(sensors.SetVirtualAxisEnabled(false), Is.True);
			Assert.That(SensorSlots(physics), Is.EqualTo(1));
			Assert.That(sensors.SubmitVirtualAxis(0.5f, 3.0), Is.False);
		}

		[Test]
		public void VirtualAxisNeedsAFreeSlot()
		{
			var physics = _go.GetComponent<PhysicsEngine>();
			var sensors = new PlungerSensorSystem(physics);
			sensors.ConfigureSensors(new[] { new PlungerSensorConfig(), new PlungerSensorConfig(), new PlungerSensorConfig() });

			Assert.That(sensors.SetVirtualAxisEnabled(true), Is.False);
			Assert.That(sensors.HasVirtualAxis, Is.False);
			Assert.That(SensorSlots(physics), Is.EqualTo(PlungerInputState.MaxSensors));
		}

		[Test]
		public void VirtualAxisStartsFromFreshInput()
		{
			var physics = _go.GetComponent<PhysicsEngine>();
			var sensors = new PlungerSensorSystem(physics);
			sensors.SetVirtualAxisEnabled(true);
			Assert.That(sensors.SubmitVirtualAxis(1f, 1.0), Is.True);

			// off and on again before the physics took the pull
			sensors.SetVirtualAxisEnabled(false);
			sensors.SetVirtualAxisEnabled(true);

			Assert.That(PendingSamples(physics), Is.Empty);
		}

		private void FillTheQueue()
		{
			for (var i = 0; i < 1024; i++) {
				Assert.That(_queue.Submit(4, NativeInputApi.InputAction.Start, i % 2 == 0), Is.True);
			}
		}

		private void Physical(bool pressed)
		{
			_simulation.EnqueueInputEvent(new NativeInputApi.InputEvent {
				EventType = (int)NativeInputApi.InputEventType.Action,
				Action = (int)Flipper,
				Value = pressed ? 1f : 0f
			});
			Process();
		}

		private void EnqueuePhysical(bool pressed)
		{
			_simulation.EnqueueInputEvent(new NativeInputApi.InputEvent {
				EventType = (int)NativeInputApi.InputEventType.Action,
				Action = (int)Flipper,
				Value = pressed ? 1f : 0f
			});
		}

		private void External(int source, bool pressed)
		{
			Assert.That(_queue.Submit(source, Flipper, pressed), Is.True);
			Process();
		}

		private void Process()
		{
			typeof(SimulationThread).GetMethod("ProcessInputEvents", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(_simulation, null);
			_simulation.FlushMainThreadInputDispatch();
		}

		private static PhysicsEngineContext Context(PhysicsEngine physics)
			=> (PhysicsEngineContext)typeof(PhysicsEngine).GetField("_ctx", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(physics);

		private static int SensorSlots(PhysicsEngine physics) => Context(physics).PhysicsEnv.Plunger.SensorCount;

		private static PlungerSensorCommand[] PendingSamples(PhysicsEngine physics)
		{
			var ctx = Context(physics);
			lock (ctx.PendingPlungerSensorSamplesLock) {
				return ctx.PendingPlungerSensorSamples.Where(c => c.Type == PlungerSensorCommandType.Sample).ToArray();
			}
		}
	}
}
