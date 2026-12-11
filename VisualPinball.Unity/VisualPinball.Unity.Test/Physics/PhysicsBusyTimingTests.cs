// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
// https://github.com/freezy/VisualPinball.Engine
//
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using NativeTrees;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using VisualPinball.Engine.Common;
using VisualPinball.Unity.Simulation;
using Object = UnityEngine.Object;
using ThreadState = System.Threading.ThreadState;

namespace VisualPinball.Unity.Test
{
	/// <summary>
	/// Verifies allocation-free busy-time instrumentation and timing boundaries in
	/// <see cref="PhysicsEngineThreading"/> for both threaded and single-threaded modes.
	/// </summary>
	public class PhysicsBusyTimingTests
	{
		private const int WarmupTicks = 16;
		private const int MeasuredTicks = 2_000;

		private static readonly FieldInfo ContextField = typeof(PhysicsEngine)
			.GetField("_ctx", BindingFlags.Instance | BindingFlags.NonPublic);
		private static readonly FieldInfo ThreadingField = typeof(PhysicsEngine)
			.GetField("_threading", BindingFlags.Instance | BindingFlags.NonPublic);
		private static readonly FieldInfo SimulationThreadIdField = typeof(PhysicsEngine)
			.GetField("_simulationThreadManagedThreadId", BindingFlags.Instance | BindingFlags.NonPublic);

		private static readonly List<DeferredCleanup> PendingCleanups = new();
		private static bool _cleanupHooked;

		private GameObject _table;
		private PhysicsEngine _physicsEngine;
		private PhysicsEngineContext _ctx;
		private PhysicsEngineThreading _threading;
		private ulong _nextTimeUsec;
		private bool _ctxFullyInitialized;
		private bool _cleanupDeferred;

		[SetUp]
		public void SetUp()
		{
			DrainPendingCleanups();
			Assert.That(SimulationTrace.IsRecording, Is.False,
				"Cannot run physics busy-timing fixture while a SimulationTrace session is actively recording.");

			_ctxFullyInitialized = false;
			_cleanupDeferred = false;

			var insideOfsCreated = false;
			var nonTransformableCreated = false;
			var collidersCreated = false;
			var kinematicCollidersCreated = false;
			var kinematicColliderLookupsCreated = false;
			var kinematicCollidersAtIdentityCreated = false;
			var octreeCreated = false;
			var kinematicOctreeCreated = false;
			var ballOctreeCreated = false;
			var physicsCycleCreated = false;

			try {
				_table = new GameObject("Physics busy timing test");
				_table.SetActive(false);

				var playfield = _table.AddComponent<PlayfieldComponent>();
				playfield.Left = 0f;
				playfield.Right = 1000f;
				playfield.Top = 0f;
				playfield.Bottom = 2000f;
				playfield.GlassHeight = 500f;

				_physicsEngine = _table.AddComponent<PhysicsEngine>();
				_ctx = (PhysicsEngineContext)ContextField.GetValue(_physicsEngine);

				_ctx.InsideOfs = new InsideOfs(Allocator.Persistent);
				insideOfsCreated = true;

				_ctx.PhysicsEnv = new PhysicsEnv(0, playfield, _physicsEngine.GravityStrength,
					_physicsEngine.KeyboardNudgeMode, _physicsEngine.KeyboardNudgeStrength, 5f,
					false, _physicsEngine.PlumbDamping, _physicsEngine.PlumbThresholdAngle,
					_physicsEngine.KeyboardCabinetDamping);
				_ctx.ElasticityOverVelocityLUTs = new NativeParallelHashMap<int, FixedList512Bytes<float>>(0, Allocator.Persistent);
				_ctx.FrictionOverVelocityLUTs = new NativeParallelHashMap<int, FixedList512Bytes<float>>(0, Allocator.Persistent);

				ref var nonTransformable = ref _ctx.NonTransformableColliderTransforms.Ref;
				nonTransformableCreated = true;
				var colliders = new ColliderReference(ref nonTransformable, Allocator.Temp);
				try {
					var kinematicColliders = new ColliderReference(ref nonTransformable, Allocator.Temp, true);
					try {
						_ctx.Colliders = new NativeColliders(ref colliders, Allocator.Persistent);
						collidersCreated = true;
						_ctx.KinematicColliders = new NativeColliders(ref kinematicColliders, Allocator.Persistent);
						kinematicCollidersCreated = true;
						_ctx.KinematicColliderLookups = kinematicColliders.CreateLookup(Allocator.Persistent);
						kinematicColliderLookupsCreated = true;
						_ctx.KinematicCollidersAtIdentity = new NativeColliders(ref kinematicColliders, Allocator.Persistent);
						kinematicCollidersAtIdentityCreated = true;
					} finally {
						kinematicColliders.Dispose();
					}
				} finally {
					colliders.Dispose();
				}

				_ctx.PlayfieldBounds = playfield.Bounds;
				_ctx.Octree = new NativeOctree<int>(_ctx.PlayfieldBounds, 1024, 10, Allocator.Persistent);
				octreeCreated = true;
				_ctx.KinematicOctree = new NativeOctree<int>(_ctx.PlayfieldBounds, 1024, 10, Allocator.Persistent);
				kinematicOctreeCreated = true;
				_ctx.BallOctree = new NativeOctree<int>(_ctx.PlayfieldBounds, 1024, 10, Allocator.Persistent);
				ballOctreeCreated = true;
				_ctx.PhysicsCycle = new PhysicsCycle(Allocator.Persistent);
				physicsCycleCreated = true;
				_ctx.SimulationNativeResourcesCreated = true;
				_ctxFullyInitialized = true;

				_threading = new PhysicsEngineThreading(
					_physicsEngine,
					_ctx,
					null,
					Array.Empty<IKinematicTransformComponent>(),
					float4x4.identity);
				ThreadingField.SetValue(_physicsEngine, _threading);

				_ctx.IsInitialized = true;
				_nextTimeUsec = 0;
			} catch {
				try {
					if (_ctxFullyInitialized) {
						_ctx.IsInitialized = false;
						_ctx.Dispose();
						_ctxFullyInitialized = false;
					} else {
						DisposePartialContext(
							insideOfsCreated,
							nonTransformableCreated,
							collidersCreated,
							kinematicCollidersCreated,
							kinematicColliderLookupsCreated,
							kinematicCollidersAtIdentityCreated,
							octreeCreated,
							kinematicOctreeCreated,
							ballOctreeCreated,
							physicsCycleCreated);
					}
				} finally {
					if (_table != null) {
						Object.DestroyImmediate(_table);
						_table = null;
					}
					_ctx = null;
					_threading = null;
					_physicsEngine = null;
				}
				throw;
			}
		}

		[TearDown]
		public void TearDown()
		{
			try {
				if (!_cleanupDeferred) {
					if (_threading != null) {
						_threading.TimestampProviderForTests = null;
					}
					if (_ctx != null && _ctxFullyInitialized) {
						lock (_ctx.PhysicsLock) {
							_ctx.IsInitialized = false;
							_ctx.Dispose();
						}
						_ctxFullyInitialized = false;
					}
				}
			} finally {
				if (!_cleanupDeferred && _table != null) {
					Object.DestroyImmediate(_table);
				}
				_table = null;
				_ctx = null;
				_threading = null;
				_physicsEngine = null;
				DrainPendingCleanups();
			}
		}

		[Test]
		public void ThreadedExecuteTickAllocatesZeroBytesAcross2000Ticks()
		{
			_physicsEngine.SetExternalTiming(true);

			var physicsEngine = _physicsEngine;
			var ctx = _ctx;
			var tickTimeUsec = _nextTimeUsec;
			var stopRequested = false;
			long allocatedBytes = -1;
			long busyBefore = 0;
			long updatesBefore = 0;
			long busyAfter = 0;
			long updatesAfter = 0;
			Exception workerException = null;

			var worker = new Thread(() => {
				try {
					for (var i = 0; i < WarmupTicks && !Volatile.Read(ref stopRequested); i++) {
						tickTimeUsec += PhysicsConstants.PhysicsStepTime;
						physicsEngine.ExecuteTick(tickTimeUsec);
					}

					physicsEngine.GetPhysicsBusy(out busyBefore, out updatesBefore);
					var beforeBytes = GC.GetAllocatedBytesForCurrentThread();
					for (var i = 0; i < MeasuredTicks && !Volatile.Read(ref stopRequested); i++) {
						tickTimeUsec += PhysicsConstants.PhysicsStepTime;
						physicsEngine.ExecuteTick(tickTimeUsec);
					}
					allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - beforeBytes;
					physicsEngine.GetPhysicsBusy(out busyAfter, out updatesAfter);
				} catch (Exception ex) {
					workerException = ex;
				}
			}) {
				IsBackground = true,
				Name = "VPE-BusyTimingTest",
			};

			var finishedInTime = false;
			try {
				worker.Start();
				finishedInTime = worker.Join(TimeSpan.FromSeconds(15));
			} finally {
				if (!finishedInTime) {
					Volatile.Write(ref stopRequested, true);
					ctx.IsInitialized = false;
					if (!worker.Join(TimeSpan.FromSeconds(5))) {
						DeferCleanupUntilWorkerExits(worker, _threading, ctx, _table);
					}
				}
			}

			_nextTimeUsec = tickTimeUsec;
			Assert.That(finishedInTime, Is.True, "Worker thread did not finish in time.");
			Assert.That(workerException, Is.Null);
			Assert.That(allocatedBytes, Is.Zero, "ExecuteTick timing instrumentation must not allocate on the simulation thread.");
			Assert.That(updatesAfter - updatesBefore, Is.EqualTo(MeasuredTicks));
			Assert.That(busyAfter - busyBefore, Is.GreaterThanOrEqualTo(0));
		}

		[Test]
		public void SingleThreadedExecutePhysicsUpdateAllocatesZeroBytesAcross2000Ticks()
		{
			_physicsEngine.SetExternalTiming(false);

			for (var i = 0; i < WarmupTicks; i++) {
				_nextTimeUsec += PhysicsConstants.PhysicsStepTime;
				_threading.ExecutePhysicsUpdate(_nextTimeUsec);
			}

			_physicsEngine.GetPhysicsBusy(out var busyBefore, out var updatesBefore);
			var beforeBytes = GC.GetAllocatedBytesForCurrentThread();
			for (var i = 0; i < MeasuredTicks; i++) {
				_nextTimeUsec += PhysicsConstants.PhysicsStepTime;
				_threading.ExecutePhysicsUpdate(_nextTimeUsec);
			}
			var allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - beforeBytes;
			_physicsEngine.GetPhysicsBusy(out var busyAfter, out var updatesAfter);

			Assert.That(allocatedBytes, Is.Zero, "ExecutePhysicsUpdate timing instrumentation must not allocate on the main thread.");
			Assert.That(updatesAfter - updatesBefore, Is.EqualTo(MeasuredTicks));
			Assert.That(busyAfter - busyBefore, Is.GreaterThanOrEqualTo(0));
		}

		[Test]
		public void ThreadedExecuteTickBusyBoundaryCoversEntryToExitAndExcludesLockWait()
		{
			_physicsEngine.SetExternalTiming(true);

			// Warm up once before timing.
			_nextTimeUsec += PhysicsConstants.PhysicsStepTime;
			_physicsEngine.ExecuteTick(_nextTimeUsec);

			var workAdvanceTicks = Stopwatch.Frequency * 5_000L / 1_000_000L;
			var expectedWorkUsec = VpeClock.TicksToUsec(workAdvanceTicks);
			var lockWaitAdvanceTicks = Stopwatch.Frequency * 50L;
			var inTickAdvanceTicks = Stopwatch.Frequency * 3_000L / 1_000_000L;
			var expectedInTickUsec = VpeClock.TicksToUsec(inTickAdvanceTicks);

			var clockTicks = Stopwatch.Frequency * 100L;
			var timestampCalls = 0;
			_threading.TimestampProviderForTests = () => {
				Interlocked.Increment(ref timestampCalls);
				return Volatile.Read(ref clockTicks);
			};

			try {
				// 1. Work inside ExecutePhysicsSimulation is captured exactly from entry to exit.
				var inputActionRan = false;
				lock (_ctx.InputActionsLock) {
					_ctx.InputActions.Enqueue((ref PhysicsState _) => {
						inputActionRan = true;
						Interlocked.Add(ref clockTicks, workAdvanceTicks);
					});
				}

				// Time elapsed before ExecuteTick must not leak into GetPhysicsBusy().
				Interlocked.Add(ref clockTicks, Stopwatch.Frequency);
				_physicsEngine.GetPhysicsBusy(out var busyBeforeWork, out var updatesBeforeWork);
				_nextTimeUsec += PhysicsConstants.PhysicsStepTime;
				_physicsEngine.ExecuteTick(_nextTimeUsec);
				// Time elapsed after ExecuteTick must not leak into GetPhysicsBusy().
				Interlocked.Add(ref clockTicks, Stopwatch.Frequency);
				_physicsEngine.GetPhysicsBusy(out var busyAfterWork, out var updatesAfterWork);

				Assert.That(inputActionRan, Is.True);
				Assert.That(updatesAfterWork - updatesBeforeWork, Is.EqualTo(1));
				Assert.That(Volatile.Read(ref timestampCalls), Is.EqualTo(2));
				Assert.That(busyAfterWork - busyBeforeWork, Is.EqualTo(expectedWorkUsec));

				// 2. Time waiting on PhysicsLock before ExecutePhysicsSimulation entry is excluded.
				Interlocked.Exchange(ref timestampCalls, 0);
				var lockInputActionRan = false;
				lock (_ctx.InputActionsLock) {
					_ctx.InputActions.Enqueue((ref PhysicsState _) => {
						lockInputActionRan = true;
						Interlocked.Add(ref clockTicks, inTickAdvanceTicks);
					});
				}

				var physicsEngine = _physicsEngine;
				var ctx = _ctx;
				var blockedOnLock = false;
				var timestampCallsWhileLocked = -1;
				Exception workerException = null;
				var lockedTickTime = _nextTimeUsec + PhysicsConstants.PhysicsStepTime;
				_nextTimeUsec = lockedTickTime;

				physicsEngine.GetPhysicsBusy(out var busyBeforeLockWait, out var updatesBeforeLockWait);

				var worker = new Thread(() => {
					try {
						physicsEngine.ExecuteTick(lockedTickTime);
					} catch (Exception ex) {
						workerException = ex;
					}
				}) {
					IsBackground = true,
					Name = "VPE-BusyLockWaitTest",
				};

				var finishedInTime = false;
				try {
					lock (ctx.PhysicsLock) {
						worker.Start();
						blockedOnLock = WaitForWorkerBlockedOnPhysicsLock(physicsEngine, worker, TimeSpan.FromSeconds(5));
						if (blockedOnLock) {
							timestampCallsWhileLocked = Volatile.Read(ref timestampCalls);
							Interlocked.Add(ref clockTicks, lockWaitAdvanceTicks);
						}
					}
				} finally {
					finishedInTime = worker.Join(TimeSpan.FromSeconds(15));
					if (!finishedInTime) {
						ctx.IsInitialized = false;
						if (!worker.Join(TimeSpan.FromSeconds(5))) {
							DeferCleanupUntilWorkerExits(worker, _threading, ctx, _table);
						}
					}
				}

				physicsEngine.GetPhysicsBusy(out var busyAfterLockWait, out var updatesAfterLockWait);

				Assert.That(blockedOnLock, Is.True, "Worker thread did not block on PhysicsLock during the hold window.");
				Assert.That(finishedInTime, Is.True, "Worker thread did not finish after PhysicsLock release.");
				Assert.That(workerException, Is.Null);
				Assert.That(lockInputActionRan, Is.True);
				Assert.That(timestampCallsWhileLocked, Is.Zero,
					"Busy start timestamp must not be sampled before PhysicsLock is acquired.");
				Assert.That(Volatile.Read(ref timestampCalls), Is.EqualTo(2));
				Assert.That(updatesAfterLockWait - updatesBeforeLockWait, Is.EqualTo(1));
				Assert.That(busyAfterLockWait - busyBeforeLockWait, Is.EqualTo(expectedInTickUsec),
					"GetPhysicsBusy() must exclude lock wait prior to ExecutePhysicsSimulation entry.");
			} finally {
				if (!_cleanupDeferred) {
					_threading.TimestampProviderForTests = null;
				}
			}
		}

		[Test]
		public void SingleThreadedExecutePhysicsUpdateBusyBoundaryCoversEntryToExit()
		{
			_physicsEngine.SetExternalTiming(false);

			// Warm up once before timing.
			_nextTimeUsec += PhysicsConstants.PhysicsStepTime;
			_threading.ExecutePhysicsUpdate(_nextTimeUsec);

			var inputAdvanceTicks = Stopwatch.Frequency * 5_000L / 1_000_000L;
			var scheduledAdvanceTicks = Stopwatch.Frequency * 4_000L / 1_000_000L;
			var expectedTotalUsec = VpeClock.TicksToUsec(inputAdvanceTicks + scheduledAdvanceTicks);

			var clockTicks = Stopwatch.Frequency * 200L;
			var timestampCalls = 0;
			_threading.TimestampProviderForTests = () => {
				timestampCalls++;
				return clockTicks;
			};

			try {
				var inputActionRan = false;
				var scheduledActionRan = false;

				lock (_ctx.InputActionsLock) {
					_ctx.InputActions.Enqueue((ref PhysicsState _) => {
						inputActionRan = true;
						clockTicks += inputAdvanceTicks;
					});
				}

				var dueAt = _nextTimeUsec;
				lock (_ctx.ScheduledActionsLock) {
					_ctx.ScheduledActions.Add(new PhysicsEngineContext.ScheduledAction(dueAt, () => {
						scheduledActionRan = true;
						clockTicks += scheduledAdvanceTicks;
					}));
				}

				// Time elapsed before and after ExecutePhysicsUpdate must not leak into GetPhysicsBusy().
				clockTicks += Stopwatch.Frequency;
				_physicsEngine.GetPhysicsBusy(out var busyBefore, out var updatesBefore);
				_nextTimeUsec += PhysicsConstants.PhysicsStepTime;
				_threading.ExecutePhysicsUpdate(_nextTimeUsec);
				clockTicks += Stopwatch.Frequency;
				_physicsEngine.GetPhysicsBusy(out var busyAfter, out var updatesAfter);

				Assert.That(inputActionRan, Is.True);
				Assert.That(scheduledActionRan, Is.True);
				Assert.That(timestampCalls, Is.EqualTo(2));
				Assert.That(updatesAfter - updatesBefore, Is.EqualTo(1));
				Assert.That(busyAfter - busyBefore, Is.EqualTo(expectedTotalUsec),
					"GetPhysicsBusy() must include work both before and after PhysicsUpdate.Execute up to ExecutePhysicsUpdate exit.");
			} finally {
				_threading.TimestampProviderForTests = null;
			}
		}

		[Test]
		public void RecordPhysicsBusyTimeClampsNonPositiveAndConvertsWithoutOverflow()
		{
			_physicsEngine.GetPhysicsBusy(out var busy0, out var updates0);
			Assert.That(busy0, Is.Zero);
			Assert.That(updates0, Is.Zero);

			_threading.RecordPhysicsBusyTime(-1_000);
			_physicsEngine.GetPhysicsBusy(out var busy1, out var updates1);
			Assert.That(busy1, Is.Zero);
			Assert.That(updates1, Is.EqualTo(1));

			_threading.RecordPhysicsBusyTime(0);
			_physicsEngine.GetPhysicsBusy(out var busy2, out var updates2);
			Assert.That(busy2, Is.Zero);
			Assert.That(updates2, Is.EqualTo(2));

			var halfSecondTicks = Stopwatch.Frequency / 2;
			_threading.RecordPhysicsBusyTime(halfSecondTicks);
			_physicsEngine.GetPhysicsBusy(out var busy3, out var updates3);
			Assert.That(busy3, Is.EqualTo(VpeClock.TicksToUsec(halfSecondTicks)));
			Assert.That(updates3, Is.EqualTo(3));

			// 1,000,000 seconds would overflow naive (elapsedTicks * 1_000_000L) / Stopwatch.Frequency on 10 MHz+ clocks.
			var oneMillionSecondsTicks = Stopwatch.Frequency * 1_000_000L;
			_threading.RecordPhysicsBusyTime(oneMillionSecondsTicks);
			_physicsEngine.GetPhysicsBusy(out var busy4, out var updates4);
			Assert.That(busy4 - busy3, Is.EqualTo(1_000_000_000_000L));
			Assert.That(updates4, Is.EqualTo(4));
		}

		private void DeferCleanupUntilWorkerExits(Thread worker, PhysicsEngineThreading threading, PhysicsEngineContext ctx, GameObject table)
		{
			_cleanupDeferred = true;
			PendingCleanups.Add(new DeferredCleanup {
				Worker = worker,
				Threading = threading,
				Ctx = ctx,
				Table = table,
			});
			if (!_cleanupHooked) {
				_cleanupHooked = true;
				EditorApplication.update += DrainPendingCleanups;
			}
		}

		private static void DrainPendingCleanups()
		{
			for (var i = PendingCleanups.Count - 1; i >= 0; i--) {
				var entry = PendingCleanups[i];
				if (entry.Worker.IsAlive) {
					continue;
				}
				try {
					if (entry.Threading != null) {
						entry.Threading.TimestampProviderForTests = null;
					}
					if (entry.Ctx != null) {
						lock (entry.Ctx.PhysicsLock) {
							entry.Ctx.IsInitialized = false;
							entry.Ctx.Dispose();
						}
					}
				} finally {
					if (entry.Table != null) {
						Object.DestroyImmediate(entry.Table);
					}
					PendingCleanups.RemoveAt(i);
				}
			}

			if (PendingCleanups.Count == 0 && _cleanupHooked) {
				_cleanupHooked = false;
				EditorApplication.update -= DrainPendingCleanups;
			}
		}

		private void DisposePartialContext(
			bool insideOfsCreated,
			bool nonTransformableCreated,
			bool collidersCreated,
			bool kinematicCollidersCreated,
			bool kinematicColliderLookupsCreated,
			bool kinematicCollidersAtIdentityCreated,
			bool octreeCreated,
			bool kinematicOctreeCreated,
			bool ballOctreeCreated,
			bool physicsCycleCreated)
		{
			if (_ctx == null) {
				return;
			}
			_ctx.IsInitialized = false;
			if (_ctx.OverlappingColliders.IsCreated) {
				_ctx.OverlappingColliders.Dispose();
			}
			if (insideOfsCreated) {
				_ctx.InsideOfs.Dispose();
			}
			if (_ctx.ElasticityOverVelocityLUTs.IsCreated) {
				_ctx.ElasticityOverVelocityLUTs.Dispose();
			}
			if (_ctx.FrictionOverVelocityLUTs.IsCreated) {
				_ctx.FrictionOverVelocityLUTs.Dispose();
			}
			if (collidersCreated) {
				_ctx.Colliders.Dispose();
			}
			if (kinematicCollidersCreated) {
				_ctx.KinematicColliders.Dispose();
			}
			if (kinematicColliderLookupsCreated) {
				using (var enumerator = _ctx.KinematicColliderLookups.GetEnumerator()) {
					while (enumerator.MoveNext()) {
						enumerator.Current.Value.Dispose();
					}
				}
				_ctx.KinematicColliderLookups.Dispose();
			}
			if (kinematicCollidersAtIdentityCreated) {
				_ctx.KinematicCollidersAtIdentity.Dispose();
			}
			if (octreeCreated) {
				_ctx.Octree.Dispose();
			}
			if (kinematicOctreeCreated) {
				_ctx.KinematicOctree.Dispose();
			}
			if (ballOctreeCreated) {
				_ctx.BallOctree.Dispose();
			}
			if (physicsCycleCreated) {
				_ctx.PhysicsCycle.Dispose();
			}
			if (nonTransformableCreated) {
				_ctx.NonTransformableColliderTransforms.Ref.Dispose();
			}
		}

		private static bool WaitForWorkerBlockedOnPhysicsLock(PhysicsEngine physicsEngine, Thread worker, TimeSpan timeout)
		{
			var workerId = worker.ManagedThreadId;
			var deadlineTicks = Stopwatch.GetTimestamp() + (long)(timeout.TotalSeconds * Stopwatch.Frequency);
			while (Stopwatch.GetTimestamp() < deadlineTicks) {
				var markedSimThreadId = (int)SimulationThreadIdField.GetValue(physicsEngine);
				if (markedSimThreadId == workerId && (worker.ThreadState & ThreadState.WaitSleepJoin) != 0) {
					return true;
				}
				Thread.Yield();
			}
			return (int)SimulationThreadIdField.GetValue(physicsEngine) == workerId
				&& (worker.ThreadState & ThreadState.WaitSleepJoin) != 0;
		}

		private sealed class DeferredCleanup
		{
			public Thread Worker;
			public PhysicsEngineThreading Threading;
			public PhysicsEngineContext Ctx;
			public GameObject Table;
		}
	}
}
