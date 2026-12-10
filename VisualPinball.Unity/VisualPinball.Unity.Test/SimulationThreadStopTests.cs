// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
// https://github.com/freezy/VisualPinball.Engine
//
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using NLog;
using NLog.Config;
using NLog.Targets;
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
		private LoggingConfiguration _logConfig;
		private CapturedLog _log;
		private LoggingRule _logRule;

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

			// Engine fixtures replace the logging configuration with one that doesn't reach Unity's
			// console, so what is logged here is read from a target of its own.
			if (LogManager.Configuration == null) {
				LogManager.Configuration = new LoggingConfiguration();
			}
			_logConfig = LogManager.Configuration;
			_log = new CapturedLog { Name = "simulation-stop-test", Layout = "${message}" };
			_logRule = new LoggingRule("*", LogLevel.Error, LogLevel.Fatal, _log);
			_logConfig.AddTarget(_log);
			_logConfig.LoggingRules.Add(_logRule);
			LogManager.ReconfigExistingLoggers();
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
				// the engine never woke up, so its OnDestroy won't free what its context allocated up front
				var context = Context(_table.GetComponent<PhysicsEngine>());
				if (context.OverlappingColliders.IsCreated) {
					context.OverlappingColliders.Dispose();
					context.OverlappingColliders = default;
				}
				Object.DestroyImmediate(_table);
				_logConfig.LoggingRules.Remove(_logRule);
				_logConfig.RemoveTarget(_log.Name);
				LogManager.ReconfigExistingLoggers();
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

			LoggingErrors(() => _simulation.Dispose());
			Assert.That(_log.Lines, Has.Some.Contains("Thread still runs"));
			Assert.That(_simulation.GetSharedState().CoilStates.IsCreated, Is.True, "the thread may still write the state");
			Assert.Throws<ObjectDisposedException>(() => _simulation.Start());

			_hold.Set();
			Assert.That(_simulation.Stop(), Is.True);
			Assert.That(_simulation.GetSharedState().CoilStates.IsCreated, Is.False, "freed once the thread has ended");
		}

		[Test]
		public void AComponentKeepsThePhysicsWithAThreadThatDoesNotEnd()
		{
			_hold.Reset();
			var physics = _table.GetComponent<PhysicsEngine>();
			var component = _table.AddComponent<SimulationThreadComponent>();
			component.StartForTests(physics, _simulation);

			Assert.That(LoggingErrors(() => component.StopSimulation(50)), Is.False);
			Assert.That(_log.Lines, Has.Some.Contains("did not end within"));
			Assert.That(component.IsRunning, Is.False);
			Assert.That(component.IsStopping, Is.True);
			Assert.That(physics.UsesExternalTiming, Is.True, "the physics stays with the thread");
			Assert.That(Context(physics).SimulationState, Is.SameAs(_simulation.SharedState), "and keeps reading its state");
			Assert.That(_simulation.GetSharedState().CoilStates.IsCreated, Is.True, "the thread may still write the state");

			var watch = Stopwatch.StartNew();
			Assert.That(component.StopSimulation(), Is.False);
			Assert.That(watch.ElapsedMilliseconds, Is.LessThan(SimulationThread.DefaultStopTimeoutMs / 2), "a thread an earlier stop gave up on is only checked");

			LoggingErrors(component.StartSimulation);
			Assert.That(_log.Lines, Has.Some.Contains("Not starting"));
			Assert.That(component.IsRunning, Is.False, "no simulation starts next to the thread");

			_hold.Set();
			Assert.That(component.StopSimulation(SimulationThread.DefaultStopTimeoutMs), Is.True);
			Assert.That(component.IsStopping, Is.False);
			Assert.That(physics.UsesExternalTiming, Is.False, "the physics is Unity's again");
			Assert.That(Context(physics).SimulationState, Is.Null);
			Assert.That(_simulation.GetSharedState().CoilStates.IsCreated, Is.False, "freed once the thread has ended");
		}

		[Test]
		public void AComponentWhoseThreadEndsHandsThePhysicsBackAtOnce()
		{
			var physics = _table.GetComponent<PhysicsEngine>();
			var component = _table.AddComponent<SimulationThreadComponent>();
			component.StartForTests(physics, _simulation);

			Assert.That(component.StopSimulation(), Is.True);
			Assert.That(component.IsRunning, Is.False);
			Assert.That(component.IsStopping, Is.False);
			Assert.That(physics.UsesExternalTiming, Is.False);
			Assert.That(Context(physics).SimulationState, Is.Null);
			Assert.That(_simulation.GetSharedState().CoilStates.IsCreated, Is.False);
		}

		/// <summary>
		/// Runs what logs the errors a test expects. They are checked in the captured log: whether they
		/// also reach Unity's console depends on the logging configuration of the fixtures before this one.
		/// </summary>
		private static T LoggingErrors<T>(Func<T> action)
		{
			LogAssert.ignoreFailingMessages = true;
			try {
				return action();
			} finally {
				LogAssert.ignoreFailingMessages = false;
			}
		}

		private static void LoggingErrors(Action action) => LoggingErrors(() => { action(); return true; });

		/// <summary>
		/// The errors logged during a test. Other threads may log while a test reads them.
		/// </summary>
		private sealed class CapturedLog : TargetWithLayout
		{
			private readonly ConcurrentQueue<string> _lines = new ConcurrentQueue<string>();

			public string[] Lines => _lines.ToArray();

			protected override void Write(LogEventInfo logEvent) => _lines.Enqueue(RenderLogEvent(Layout, logEvent));
		}

		private static PhysicsEngineContext Context(PhysicsEngine physics) =>
			(PhysicsEngineContext)typeof(PhysicsEngine).GetField("_ctx", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(physics);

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
