// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
// https://github.com/freezy/VisualPinball.Engine
//
// SPDX-License-Identifier: GPL-3.0-or-later

using NUnit.Framework;
using UnityEngine;
using VisualPinball.Unity.Simulation;

namespace VisualPinball.Unity.Test
{
	/// <summary>
	/// The triple buffer between the simulation thread and the main thread never hands the
	/// main thread a snapshot older than the one it already has.
	/// </summary>
	public class SimulationStateTests
	{
		[Test]
		public void PressOnlyMatchesOneSnapshotAfterDispatch()
		{
			var press = new InputLatencyTracker.PendingPress(NativeInputApi.InputAction.LeftFlipper, 1000, 1200);
			Assert.That(press.Consume(1199, 2000), Is.Zero);
			Assert.That(press.Consume(1200, 3000), Is.EqualTo(2000));
			Assert.That(press.Consume(3000, 4000), Is.Zero);
		}

		[Test]
		public void NativePollAccountsForClockReadDurationAndRejectsPreemption()
		{
			const NativeInputApi.InputAction action = NativeInputApi.InputAction.LeftFlipper;
			var press = InputLatencyTracker.PendingPress.FromNativePoll(action, 200, 1000, 1020);
			Assert.That(press.Consume(1019, 2000), Is.Zero);
			Assert.That(press.Consume(1020, 2000), Is.EqualTo(1190));
			var interrupted = InputLatencyTracker.PendingPress.FromNativePoll(action, 90_000, 100_000, 120_000);
			Assert.That(interrupted.Consume(120_000, 125_000), Is.Zero);
		}

		[Test]
		public void StaleOrReleasedPressDoesNotCount()
		{
			var press = new InputLatencyTracker.PendingPress(NativeInputApi.InputAction.LeftFlipper, 1000, 1200);
			Assert.That(press.Consume(2000, 101001), Is.Zero);
			InputLatencyTracker.Reset();
			InputLatencyTracker.RecordInputPolled(NativeInputApi.InputAction.LeftFlipper, true, 0);
			InputLatencyTracker.RecordInputPolled(NativeInputApi.InputAction.LeftFlipper, false, 0);
			InputLatencyTracker.RecordFlipperVisualMovement(true, long.MaxValue);
			Assert.That(InputLatencyTracker.SampleFlipperLatencyMs(), Is.Zero);
		}

		[TestCase(true)]
		[TestCase(false)]
		public void ReleasingAnotherButtonOnTheSameSideKeepsTheLatestPress(bool native)
		{
			long now = 1000;
			InputLatencyTracker.Reset(() => now);
			try {
				if (native) {
					InputLatencyTracker.RecordInputPolled(NativeInputApi.InputAction.UpperLeftFlipper, true, 0);
					InputLatencyTracker.RecordInputPolled(NativeInputApi.InputAction.LeftFlipper, true, 0);
					InputLatencyTracker.RecordInputPolled(NativeInputApi.InputAction.UpperLeftFlipper, false, 0);
				} else {
					InputLatencyTracker.RecordSwitchInputDispatched("s_flipper_lower_right", true);
					InputLatencyTracker.RecordSwitchInputDispatched("s_flipper_upper_right", true);
					InputLatencyTracker.RecordSwitchInputDispatched("s_flipper_lower_right", false);
				}
				now += 3000;
				InputLatencyTracker.RecordFlipperVisualMovement(left: native, snapshotUsec: now);
				Assert.That(InputLatencyTracker.SampleFlipperLatencyMs(), Is.EqualTo(3f));
			} finally {
				InputLatencyTracker.Reset();
			}
		}

		[Test]
		public void OnlyAPoweredStrokeOnThePressedSideCounts()
		{
			var root = new GameObject("Test flipper");
			root.SetActive(false);
			try {
				var flipper = root.AddComponent<FlipperComponent>();
				flipper.UpdateAnimationValue(0.5f);
				long now = 1000;
				InputLatencyTracker.Reset(() => now);
				InputLatencyTracker.RecordInputPolled(NativeInputApi.InputAction.LeftFlipper, true, 0);
				now += 3000;
				flipper.UpdateAnimationValue(0.4f, 0, now);
				flipper.UpdateAnimationValue(0.5f, -1, now);
				flipper.UpdateAnimationValue(0.6f, 1, now);
				Assert.That(InputLatencyTracker.SampleFlipperLatencyMs(), Is.Zero);
				flipper.UpdateAnimationValue(0.3f, -1, now);
				Assert.That(InputLatencyTracker.SampleFlipperLatencyMs(), Is.EqualTo(3f));
			} finally {
				InputLatencyTracker.Reset();
				Object.DestroyImmediate(root);
			}
		}

		[Test]
		public void AcquireWithoutNewPublicationKeepsTheCurrentSnapshot()
		{
			using var state = new SimulationState();
			Publish(state, 1000);
			Assert.That(state.AcquireReadBuffer().SimulationTimeUsec, Is.EqualTo(1000));

			// no new publication: before the fix, this swapped back to the older buffer
			Assert.That(state.AcquireReadBuffer().SimulationTimeUsec, Is.EqualTo(1000));
			Assert.That(state.AcquireReadBuffer().SimulationTimeUsec, Is.EqualTo(1000));
		}

		[Test]
		public void AcquireTakesTheNewestPublication()
		{
			using var state = new SimulationState();
			Publish(state, 1000);
			Publish(state, 2000);
			Publish(state, 3000);
			Assert.That(state.AcquireReadBuffer().SimulationTimeUsec, Is.EqualTo(3000));

			Publish(state, 4000);
			Assert.That(state.AcquireReadBuffer().SimulationTimeUsec, Is.EqualTo(4000));
			Assert.That(state.AcquireReadBuffer().SimulationTimeUsec, Is.EqualTo(4000));
		}

		[Test]
		public void SequenceGrowsWithEveryPublication()
		{
			using var state = new SimulationState();
			Publish(state, 1000);
			var first = state.AcquireReadBuffer().PublishSequence;
			Publish(state, 2000);
			var second = state.AcquireReadBuffer().PublishSequence;
			Assert.That(first, Is.GreaterThan(0));
			Assert.That(second, Is.GreaterThan(first));
		}

		[Test]
		public void NothingPublishedYieldsAnEmptySnapshot()
		{
			using var state = new SimulationState();
			Assert.That(state.AcquireReadBuffer().PublishSequence, Is.EqualTo(0));
		}

		private static void Publish(SimulationState state, long simulationTimeUsec)
		{
			state.GetWriteBuffer().SimulationTimeUsec = simulationTimeUsec;
			state.PublishWriteBuffer();
		}
	}
}
