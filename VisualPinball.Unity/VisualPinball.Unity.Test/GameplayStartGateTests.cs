// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
// https://github.com/freezy/VisualPinball.Engine
//
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace VisualPinball.Unity.Test
{
	public class GameplayStartGateTests
	{
		[Test]
		public void OpenGateStartsRightAway()
		{
			var gate = new GameplayStartGate();
			var started = false;
			var opened = false;
			gate.Opened += () => opened = true;

			gate.Pass(() => started = true);

			Assert.That(gate.IsOpen, Is.True);
			Assert.That(gate.HasPassed, Is.True);
			Assert.That(started, Is.True);
			Assert.That(opened, Is.False, "a gate that was never held doesn't announce opening");
		}

		[Test]
		public void HeldGateStartsPlayerThenListenersOnPermit()
		{
			var gate = new GameplayStartGate();
			var order = new List<string>();
			Assert.That(gate.Hold(), Is.True);
			gate.Opened += () => order.Add("simulation");

			gate.Pass(() => order.Add("player"));

			Assert.That(order, Is.Empty);
			Assert.That(gate.IsOpen, Is.False);
			Assert.That(gate.HasPassed, Is.False);
			Assert.That(gate.IsReleased, Is.False);

			gate.Permit();

			Assert.That(order, Is.EqualTo(new[] { "player", "simulation" }));
			Assert.That(gate.IsOpen, Is.True);
			Assert.That(gate.HasPassed, Is.True);

			gate.Permit();
			Assert.That(order, Has.Count.EqualTo(2), "permitting twice starts nothing twice");
		}

		[Test]
		public void PermitBeforeStartLetsTheStartThroughLater()
		{
			var gate = new GameplayStartGate();
			var order = new List<string>();
			gate.Hold();
			gate.Opened += () => order.Add("simulation");

			// the host permits before the table's Start ran
			gate.Permit();
			Assert.That(gate.IsOpen, Is.True);
			Assert.That(gate.HasPassed, Is.False);
			Assert.That(gate.IsReleased, Is.False, "the simulation waits for the player");
			Assert.That(gate.WasHeld, Is.True, "the clock still has to start over");
			Assert.That(order, Is.Empty);

			gate.Pass(() => order.Add("player"));
			Assert.That(order, Is.EqualTo(new[] { "player", "simulation" }));
			Assert.That(gate.HasPassed, Is.True);
			Assert.That(gate.IsReleased, Is.True);
		}

		[Test]
		public void NeverHeldGateWasNotHeld()
		{
			var gate = new GameplayStartGate();
			Assert.That(gate.IsReleased, Is.True, "a table that is never held runs as before");
			gate.Pass(() => { });
			gate.Permit();

			Assert.That(gate.WasHeld, Is.False);
			Assert.That(gate.IsReleased, Is.True);
		}

		[Test]
		public void ThrowingListenerDoesNotStopTheOthers()
		{
			var gate = new GameplayStartGate();
			var reached = false;
			gate.Hold();
			gate.Opened += () => throw new System.InvalidOperationException("boom");
			gate.Opened += () => reached = true;
			gate.Pass(() => { });

			UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
			try {
				gate.Permit();
			} finally {
				UnityEngine.TestTools.LogAssert.ignoreFailingMessages = false;
			}

			Assert.That(reached, Is.True);
		}

		[Test]
		public void CannotHoldAfterGameplayStarted()
		{
			var gate = new GameplayStartGate();
			gate.Pass(() => { });

			Assert.That(gate.Hold(), Is.False);
			Assert.That(gate.IsOpen, Is.True);
		}

		[Test]
		public void AbandonedStartDoesNotRun()
		{
			var gate = new GameplayStartGate();
			var started = false;
			gate.Hold();
			gate.Pass(() => started = true);

			gate.Abandon();
			gate.Permit();

			Assert.That(started, Is.False);
			Assert.That(gate.HasPassed, Is.False);
		}

		[Test]
		public void FailingEarlyPermittedStartStillReleasesTheSimulation()
		{
			var gate = new GameplayStartGate();
			var opened = false;
			gate.Hold();
			gate.Opened += () => opened = true;
			gate.Permit();

			Assert.Throws<System.InvalidOperationException>(() => gate.Pass(() => throw new System.InvalidOperationException("boom")));
			Assert.That(opened, Is.True);
			Assert.That(gate.IsReleased, Is.True);
		}

		[Test]
		public void FailingPlayerStartStillOpensTheGate()
		{
			var gate = new GameplayStartGate();
			var opened = false;
			gate.Hold();
			gate.Opened += () => opened = true;
			gate.Pass(() => throw new System.InvalidOperationException("boom"));

			UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
			try {
				gate.Permit();
			} finally {
				UnityEngine.TestTools.LogAssert.ignoreFailingMessages = false;
			}

			Assert.That(opened, Is.True);
			Assert.That(gate.IsOpen, Is.True);
		}

		[Test]
		public void FailingAsyncPlayerStartStillReleasesTheSimulation()
		{
			// the player's start is async void, like Player.StartGameplay: what it throws goes to the
			// synchronization context, never through the gate, which opens all the same
			var previous = SynchronizationContext.Current;
			var context = new PostedContext();
			SynchronizationContext.SetSynchronizationContext(context);
			try {
				var gate = new GameplayStartGate();
				var opened = false;
				var started = false;
				gate.Hold();
				gate.Opened += () => opened = true;
				gate.Pass(async () => {
					started = true;
					await Task.CompletedTask;
					throw new System.InvalidOperationException("boom");
				});

				gate.Permit();

				Assert.That(started, Is.True);
				Assert.That(opened, Is.True);
				Assert.That(gate.IsOpen, Is.True);
				Assert.That(gate.IsReleased, Is.True);
				Assert.That(context.Posted, Has.Count.EqualTo(1));
				var (callback, state) = context.Posted[0];
				Assert.Throws<System.InvalidOperationException>(() => callback(state));

			} finally {
				SynchronizationContext.SetSynchronizationContext(previous);
			}
		}

		/// <summary>Keeps what's posted to it, to run it in the test instead of on Unity's loop.</summary>
		private sealed class PostedContext : SynchronizationContext
		{
			public readonly List<(SendOrPostCallback, object)> Posted = new();

			public override void Post(SendOrPostCallback callback, object state) => Posted.Add((callback, state));
		}
	}
}
