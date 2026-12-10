// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
// https://github.com/freezy/VisualPinball.Engine
//
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Text.RegularExpressions;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using VisualPinball.Unity.Simulation;
using Object = UnityEngine.Object;

namespace VisualPinball.Unity.Test
{
	/// <summary>
	/// A stop that gives up on the simulation thread says so, and the thread is still waited for later.
	/// </summary>
	public class SimulationThreadStopTests
	{
		private SimulationTraceMode _traceMode;
		private string _traceSummaryPath;
		private GameObject _table;
		private SimulationThread _simulation;
		private ManualResetEventSlim _hold;

		[SetUp]
		public void SetUp()
		{
			_traceMode = SimulationTrace.Mode;
			_traceSummaryPath = SimulationTrace.SummaryPath;
			SimulationTrace.Mode = SimulationTraceMode.Off;
			SimulationTrace.SummaryPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vpe-simthread-stop-test.txt");

			_table = new GameObject("Simulation stop test");
			_table.SetActive(false);
			_simulation = new SimulationThread(_table.AddComponent<PhysicsEngine>(), null, null);
			_hold = new ManualResetEventSlim(true);
			_simulation.WorkerStartedForTests = () => _hold.Wait();
		}

		[TearDown]
		public void TearDown()
		{
			_hold.Set();
			try {
				Assert.That(_simulation.Stop(), Is.True, "the thread ends once let go");
				_simulation.Dispose();
			} finally {
				_hold.Dispose();
				Object.DestroyImmediate(_table);
				SimulationTrace.Mode = _traceMode;
				SimulationTrace.SummaryPath = _traceSummaryPath;
			}
		}

		[Test]
		public void AStopThatSeesTheThreadEndSaysSo()
		{
			_simulation.Start();

			Assert.That(_simulation.Stop(), Is.True);
			Assert.That(_simulation.WorkerAlive, Is.False);
			Assert.That(_simulation.Stop(), Is.True, "a second stop has nothing to wait for");
		}

		[Test]
		public void ANeverStartedSimulationStopsAtOnce()
		{
			Assert.That(_simulation.Stop(0), Is.True);
			Assert.That(_simulation.WorkerAlive, Is.False);
		}

		[Test]
		public void AStopThatGivesUpSaysSoAndALaterStopWaitsForTheThread()
		{
			_hold.Reset();
			_simulation.Start();

			Assert.That(_simulation.Stop(50), Is.False);
			Assert.That(_simulation.WorkerAlive, Is.True);
			Assert.That(_simulation.Stop(0), Is.False, "a later stop still waits for the thread");

			_hold.Set();
			Assert.That(_simulation.Stop(), Is.True);
			Assert.That(_simulation.WorkerAlive, Is.False);
		}

		[Test]
		public void NoNewThreadStartsWhileTheLastOneRuns()
		{
			_hold.Reset();
			_simulation.Start();
			Assert.That(_simulation.Stop(50), Is.False);

			Assert.Throws<InvalidOperationException>(() => _simulation.Start());

			_hold.Set();
			Assert.That(_simulation.Stop(), Is.True);
			_simulation.Start();
			Assert.That(_simulation.WorkerAlive, Is.True, "a thread that ended makes way for the next");
		}

		[Test]
		public void DisposeKeepsWhatTheThreadUsesUntilItEnds()
		{
			_hold.Reset();
			_simulation.Start();
			Assert.That(_simulation.Stop(50), Is.False);

			LogAssert.Expect(LogType.Error, new Regex("Thread still runs"));
			_simulation.Dispose();
			Assert.That(_simulation.GetSharedState().CoilStates.IsCreated, Is.True, "the thread may still write the state");
			Assert.Throws<ObjectDisposedException>(() => _simulation.Start());

			_hold.Set();
			Assert.That(_simulation.Stop(), Is.True);
			Assert.That(_simulation.GetSharedState().CoilStates.IsCreated, Is.False, "freed once the thread has ended");
		}

		[Test]
		public void DisposeFreesAtOnceWhenTheThreadEnds()
		{
			_simulation.Start();

			_simulation.Dispose();

			Assert.That(_simulation.WorkerAlive, Is.False);
			Assert.That(_simulation.GetSharedState().CoilStates.IsCreated, Is.False);
		}
	}
}
