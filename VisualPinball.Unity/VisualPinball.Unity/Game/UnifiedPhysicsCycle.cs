// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program. If not, see <https://www.gnu.org/licenses/>.

using System;
using NativeTrees;
using Unity.Collections;
using Unity.Mathematics;
using Unity.Profiling;
using VisualPinball.Engine.Common;
using VisualPinball.Engine.Game;
using VisualPinball.Engine.VPT;
using VisualPinball.Unity.Collections;
using static VisualPinball.Unity.UnifiedContactLaw;

namespace VisualPinball.Unity
{
	// Scratch is owned by the same physics context as the octree. An ordinary table
	// never creates these lists. The two buffers swap roles at the end of a step.
	internal struct UnifiedWorkspace : IDisposable
	{
		internal struct Guess
		{
			internal int Id;
			internal float3 Position;
			internal double3 Acceleration, Angular;
		}
		internal struct BallSweep
		{
			internal float3 Min, Max, Pos, Vel;
			internal float Radius;
			internal int Id;
		}
		internal NativeList<Guess> Guesses;
		internal NativeList<UnifiedBall> Balls;
		internal NativeList<BallSweep> Sweeps;
		internal NativeList<double3> ProjectionShifts;
		internal NativeList<double4> RecoveryWalls;
		internal NativeList<int> RollingOwners;
		internal NativeList<UnifiedBandSegment> BandSegments;
		internal NativeList<UnifiedBand> PreviousBands;
		internal UnifiedNewton Newton;
		internal UnifiedDriveSettings Drives;
		internal UnifiedBroadPhase BroadPhase;
		internal NativeParallelHashMap<int, UnifiedBandGeometry> Bands;
		internal NativeList<UnifiedFlipper> Flippers;
		internal NativeList<UnifiedSling> Slings;
		internal NativeParallelHashMap<int, UnifiedWire> Wires;
		// Stores (itemId, wireEntryIndex); Wires is populated once during collider bake and never mutated at runtime.
		internal NativeList<int2> MovingWires;
		internal NativeList<int> MovingCaps;
		internal NativeList<int2> MovingJets;
		internal NativeList<int2> Discs;
		internal NativeList<int2> RaisedDiscs;
		internal NativeList<int2> Gates;
		internal NativeList<int2> Spinners;
		internal NativeList<int2> ReleasingRods;
		internal UnifiedPlunger.BoreCache PlungerBore;
		internal float HingeLawRadius;
		internal UnifiedContactLaw HingeLaw;
		internal float TurntableLawRadius;
		internal UnifiedContactLaw TurntableLaw;
		internal float CoilLawRadius;
		internal UnifiedContactLaw CoilLaw;
		internal NativeList<int2> MovingDrops;
		internal NativeList<int> LoadedBlades;
		internal UnifiedZones Zones;
		internal NativeList<UnifiedContact> Mesh;
		internal NativeList<byte> MeshRims;
		internal UnifiedDents Dents;
		internal NativeList<UnifiedContact> Current, Previous;
		internal bool HasDrives;

		internal UnifiedWorkspace(Allocator allocator)
		{
			Newton = new UnifiedNewton(allocator);
			Drives = UnifiedDriveSettings.Default;
			MeshRims = new NativeList<byte>(allocator);
			Mesh = new NativeList<UnifiedContact>(8, allocator);
			Dents = new UnifiedDents(allocator);
			Guesses = new NativeList<Guess>(16, allocator);
			BroadPhase = new UnifiedBroadPhase(allocator);
			Bands = new NativeParallelHashMap<int, UnifiedBandGeometry>(32, allocator);
			BandSegments = new NativeList<UnifiedBandSegment>(64, allocator);
			PreviousBands = new NativeList<UnifiedBand>(4, allocator);
			Balls = new NativeList<UnifiedBall>(16, allocator);
			Sweeps = new NativeList<BallSweep>(16, allocator);
			ProjectionShifts = new NativeList<double3>(16, allocator);
			RecoveryWalls = new NativeList<double4>(4, allocator);
			RollingOwners = new NativeList<int>(32, allocator);
			Flippers = new NativeList<UnifiedFlipper>(4, allocator);
			Slings = new NativeList<UnifiedSling>(4, allocator);
			Wires = new NativeParallelHashMap<int, UnifiedWire>(4, allocator);
			MovingWires = new NativeList<int2>(4, allocator);
			MovingJets = new NativeList<int2>(4, allocator);
			Discs = new NativeList<int2>(2, allocator);
			RaisedDiscs = new NativeList<int2>(2, allocator);
			Gates = new NativeList<int2>(4, allocator);
			Spinners = new NativeList<int2>(4, allocator);
			ReleasingRods = new NativeList<int2>(2, allocator);
			PlungerBore = default;
			HingeLawRadius = 0;
			HingeLaw = default;
			TurntableLawRadius = 0;
			TurntableLaw = default;
			CoilLawRadius = 0;
			CoilLaw = default;
			MovingCaps = new NativeList<int>(4, allocator);
			MovingDrops = new NativeList<int2>(4, allocator);
			LoadedBlades = new NativeList<int>(4, allocator);
			Zones = new UnifiedZones(allocator);
			Current = new NativeList<UnifiedContact>(64, allocator);
			Previous = new NativeList<UnifiedContact>(64, allocator);
			HasDrives = false;
		}

		public void Dispose()
		{
			Newton.Dispose();
			if (MeshRims.IsCreated) MeshRims.Dispose();
			if (Mesh.IsCreated) Mesh.Dispose();
			Dents.Dispose();
			if (Guesses.IsCreated) Guesses.Dispose();
			BroadPhase.Dispose();
			if (BandSegments.IsCreated) BandSegments.Dispose();
			if (PreviousBands.IsCreated) PreviousBands.Dispose();
			if (Bands.IsCreated) Bands.Dispose();
			if (Balls.IsCreated) Balls.Dispose();
			if (Sweeps.IsCreated) Sweeps.Dispose();
			if (ProjectionShifts.IsCreated) ProjectionShifts.Dispose();
			if (RecoveryWalls.IsCreated) RecoveryWalls.Dispose();
			if (RollingOwners.IsCreated) RollingOwners.Dispose();
			if (Flippers.IsCreated) Flippers.Dispose();
			if (Slings.IsCreated) Slings.Dispose();
			if (Wires.IsCreated) Wires.Dispose();
			if (MovingWires.IsCreated) MovingWires.Dispose();
			if (MovingJets.IsCreated) MovingJets.Dispose();
			if (Discs.IsCreated) Discs.Dispose();
			if (RaisedDiscs.IsCreated) RaisedDiscs.Dispose();
			if (Gates.IsCreated) Gates.Dispose();
			if (Spinners.IsCreated) Spinners.Dispose();
			if (ReleasingRods.IsCreated) ReleasingRods.Dispose();
			if (MovingCaps.IsCreated) MovingCaps.Dispose();
			if (MovingDrops.IsCreated) MovingDrops.Dispose();
			if (LoadedBlades.IsCreated) LoadedBlades.Dispose();
			Zones.Dispose();
			if (Current.IsCreated) Current.Dispose();
			if (Previous.IsCreated) Previous.Dispose();
		}
	}

	public partial struct PhysicsCycle
	{
		private static readonly ProfilerMarker PerfMarkerUnifiedSimulate = new("Unified.Simulate");
		private static readonly ProfilerMarker PerfMarkerUnifiedCollect = new("Unified.CollectSurfaces");
		private static readonly ProfilerMarker PerfMarkerUnifiedBroadPhase = new("Unified.BroadPhase");
		private static readonly ProfilerMarker PerfMarkerUnifiedNewton = new("Unified.Newton.Solve");
		private static readonly ProfilerMarker PerfMarkerUnifiedFlipperAdvance = new("Unified.Flipper.Advance");
		private static readonly ProfilerMarker PerfMarkerUnifiedPlungerDrive = new("Unified.Plunger.Drive");
		private static readonly ProfilerMarker PerfMarkerUnifiedBandRoute = new("Unified.Band.Route");
		private static readonly ProfilerMarker PerfMarkerUnifiedBandSample = new("Unified.Band.Sample");
		private static readonly ProfilerMarker PerfMarkerUnifiedSlingFree = new("Unified.Sling.Free");
		private static readonly ProfilerMarker PerfMarkerUnifiedBumperCollect = new("Unified.Bumper.Collect");
		private static readonly ProfilerMarker PerfMarkerUnifiedBumperAdvance = new("Unified.Bumper.Advance");
		private static readonly ProfilerMarker PerfMarkerUnifiedHingeCollect = new("Unified.Hinge.Collect");
		private static readonly ProfilerMarker PerfMarkerUnifiedHingeAdvance = new("Unified.Hinge.Advance");
		private static readonly ProfilerMarker PerfMarkerUnifiedDiscCollect = new("Unified.Disc.Collect");
		private static readonly ProfilerMarker PerfMarkerUnifiedDiscFree = new("Unified.Disc.Free");
		private static readonly ProfilerMarker PerfMarkerUnifiedWireCollect = new("Unified.Wire.Collect");
		private static readonly ProfilerMarker PerfMarkerUnifiedWireAdvance = new("Unified.Wire.Advance");
		private static readonly ProfilerMarker PerfMarkerUnifiedCapCollect = new("Unified.Cap.Collect");
		private static readonly ProfilerMarker PerfMarkerUnifiedCapAdvance = new("Unified.Cap.Advance");
		private static readonly ProfilerMarker PerfMarkerUnifiedZonesBegin = new("Unified.Zones.Begin");
		private static readonly ProfilerMarker PerfMarkerUnifiedZonesFinish = new("Unified.Zones.Finish");
		private static readonly ProfilerMarker PerfMarkerUnifiedCupCollect = new("Unified.Cup.Collect");
		private static readonly ProfilerMarker PerfMarkerUnifiedCupAdvance = new("Unified.Cup.Advance");
		private static readonly ProfilerMarker PerfMarkerUnifiedDropBegin = new("Unified.Drop.Begin");
		private static readonly ProfilerMarker PerfMarkerUnifiedDropAdvance = new("Unified.Drop.Advance");
		private static readonly ProfilerMarker PerfMarkerUnifiedIronBegin = new("Unified.Iron.Begin");
		private static readonly ProfilerMarker PerfMarkerUnifiedIronInteract = new("Unified.Iron.Interact");
		private static readonly ProfilerMarker PerfMarkerUnifiedIronPrepare = new("Unified.Iron.Prepare");
		private static readonly ProfilerMarker PerfMarkerUnifiedAirCollect = new("Unified.Air.Collect");
		private static readonly ProfilerMarker PerfMarkerUnifiedPublish = new("Unified.PublishContacts");

		private UnifiedWorkspace _unified;
		internal NativeParallelHashMap<int, UnifiedBandGeometry> Bands => _unified.Bands;
		internal NativeParallelHashMap<int, UnifiedWire> Wires => _unified.Wires;
		internal NativeList<UnifiedContact> Contacts => _unified.Current;
		internal void InvalidateBroadPhaseForTest() => _unified.BroadPhase.Version++;
		internal void ResetCupTest(int ballId)
		{
			_unified.Current.Clear();
			_unified.Previous.Clear();
			_unified.Balls.Clear();
			_unified.Balls.Add(new UnifiedBall { Id = ballId, Entry = 0, InvMass = 1, PrevStart = 0, PrevEnd = 0 });
		}
		internal void AddContactForTest(ref UnifiedContact c) => AddContact(ref c);
		internal void BeginDrops(ref PhysicsState state, uint timeMsec)
		{
			using (PerfMarkerUnifiedDropBegin.Auto()) {
				UnifiedDrop.Begin(ref state, ref _unified.MovingDrops, timeMsec);
			}
		}

		internal void BuildZones(ref NativeColliders colliders, ref NativeParallelHashMap<int, KickerState> kickers)
		{
			_unified.Zones.Build(ref colliders, ref kickers);
			BuildMesh(ref colliders);
		}
		internal void BuildMagnets(ref NativeParallelHashMap<int, MagnetState> magnets) => _unified.Newton.Iron.Build(ref magnets);
		internal UnifiedIron Iron => _unified.Newton.Iron;
		internal void PopulateUnified(ref NativeColliders colliders, ref NativeOctree<int> octree,
			ref NativeParallelHashMap<int, DropTargetState> drops, ref NativeParallelHashMap<int, HitTargetState> targets)
			=> PhysicsPopulate.PopulateUnified(ref colliders, ref octree, ref _unified.Zones, ref drops, ref targets);
		internal NativeList<UnifiedBandSegment> BandSegments => _unified.BandSegments;
		internal int UnifiedFailures => _unified.Newton.Failed;
		internal int UnifiedRounds => _unified.Newton.Rounds;
		internal int UnifiedHalvings => _unified.Newton.Halvings;
		internal bool UseUnifiedPhysics => _unified.Balls.IsCreated;

		internal void SetUnifiedDrives(UnifiedDriveSettings settings)
		{
			settings.FlipperVoltage = math.clamp(settings.FlipperVoltage, 5, 60);
			settings.FlipperCoilOffset = math.clamp(settings.FlipperCoilOffset, 0.05, 2);
			settings.FlipperReturnMs = math.clamp(settings.FlipperReturnMs, 25, 120);
			settings.FlipperRestStiffness = math.clamp(settings.FlipperRestStiffness, 5, 150);
			settings.FlipperRestDamping = math.clamp(settings.FlipperRestDamping, 0.1f, 1.5f);
			settings.FlipperLinkPlay = math.clamp(settings.FlipperLinkPlay, 0, 10);
			settings.FlipperLinkStiffness = math.clamp(settings.FlipperLinkStiffness, 5, 600);
			settings.FlipperLinkDamping = math.clamp(settings.FlipperLinkDamping, 0, 1.5);
			settings.FlipperRubberModulus = math.clamp(settings.FlipperRubberModulus, 0.5, 15);
			settings.FlipperRubberDamping = math.clamp(settings.FlipperRubberDamping, 0, 1);
			settings.LauncherEnergy = math.clamp(settings.LauncherEnergy, 0.1f, 5);
			settings.SlingVoltage = math.clamp(settings.SlingVoltage, 5, 60);
			_unified.Drives = settings;
		}

		// Like PhysicsEngine::UnifiedCycle the contact path owns a full clock tick.
		// Static sensors use the completed chord. Remaining VPE devices
		// retain their own sweep alongside the mechanical contact search.
		private void SimulateUnified(ref PhysicsState state, ref NativeParallelHashSet<int> overlaps,
			ref NativeOctree<int> kinematicOctree, float duration, ulong timeUsec)
		{
			using var _ = PerfMarkerUnifiedSimulate.Auto();
			var remaining = duration;
			var staticCounts = PhysicsConstants.StaticCnts;
			var time = timeUsec * 1e-6;
			var bodies = _unified.Balls;
			var flippers = _unified.Flippers;
			var slings = _unified.Slings;
			UpdateSlingSwitches(ref state);
			// Device maps stay structurally stable for the whole tick.
			_unified.MovingJets.Clear();
			if (!state.BumperStates.IsEmpty) {
				using var jets = state.BumperStates.GetEnumerator();
				while (jets.MoveNext()) {
					ref var jet = ref jets.Current.Value.Jet;
					jet.CycleStart();
					var id = jets.Current.Key;
					if ((jet.Moving || jet.Closed) && state.BumperStates.TryGetEntryIndex(id, out var entry))
						_unified.MovingJets.Add(new int2(id, entry));
				}
			}
			_unified.Discs.Clear();
			_unified.RaisedDiscs.Clear();
			if (!state.TurntableStates.IsEmpty) {
				using var discs = state.TurntableStates.GetEnumerator();
				while (discs.MoveNext()) {
					var id = discs.Current.Key;
					ref var tt = ref discs.Current.Value;
					if (tt.Radius > 0 && state.TurntableStates.TryGetEntryIndex(id, out var entry)) {
						var pair = new int2(id, entry);
						_unified.Discs.Add(pair);
						if (tt.Height >= 0.01f) _unified.RaisedDiscs.Add(pair);
					}
				}
			}
			_unified.Gates.Clear();
			if (!state.GateStates.IsEmpty) {
				using var gates = state.GateStates.GetEnumerator();
				while (gates.MoveNext()) {
					var id = gates.Current.Key;
					if (state.GateStates.TryGetEntryIndex(id, out var entry))
						_unified.Gates.Add(new int2(id, entry));
				}
			}
			_unified.Spinners.Clear();
			if (!state.SpinnerStates.IsEmpty) {
				using var spinners = state.SpinnerStates.GetEnumerator();
				while (spinners.MoveNext()) {
					var id = spinners.Current.Key;
					if (state.SpinnerStates.TryGetEntryIndex(id, out var entry))
						_unified.Spinners.Add(new int2(id, entry));
				}
			}
			// Plunger release state and map structure stay fixed during a tick.
			_unified.ReleasingRods.Clear();
			if (!state.PlungerStates.IsEmpty) {
				using var rods = state.PlungerStates.GetEnumerator();
				while (rods.MoveNext()) {
					if (UnifiedPlunger.Released(in rods.Current.Value)
						&& state.PlungerStates.TryGetEntryIndex(rods.Current.Key, out var entry)) {
						_unified.ReleasingRods.Add(new int2(rods.Current.Key, entry));
					}
				}
			}
			var releasing = _unified.ReleasingRods.Length > 0;
			if (releasing) _unified.PlungerBore.Update(state.Env.Gravity);
			// VPE registers the flipper set once at startup. Avoid Count() on
			// the parallel hash map (it scans all thread-local free lists).
			if (flippers.Length == 0 && !state.FlipperStates.IsEmpty) {
				using var it = state.FlipperStates.GetEnumerator();
				while (it.MoveNext()) flippers.Add(new UnifiedFlipper(it.Current.Key, in it.Current.Value, in _unified.Drives));
			}
			bodies.Clear();
			_rollingCandidates.Clear();
			_unified.RollingOwners.Clear();
			using (var it = state.Balls.GetEnumerator()) {
				while (it.MoveNext()) {
					ref var ball = ref it.Current.Value;
					// Gravity is integrated in the group. Magnet and cabinet deltas
					// have already been applied by their respective tick owners.
					var gravity = ball.IsFrozen || ball.ManualControl ? float3.zero : state.Env.Gravity;
					state.Balls.TryGetEntryIndex(ball.Id, out var entry);
					bodies.Add(new UnifiedBall(in ball, gravity) { Entry = entry });
				}
			}
			// Give equal-time contacts stable ids independent of hash-map iteration.
			for (var i = 1; i < bodies.Length; i++) {
				var b = bodies[i];
				var j = i;
				while (j > 0 && bodies[j - 1].Id > b.Id) {
					bodies[j] = bodies[j - 1];
					j--;
				}
				bodies[j] = b;
			}
			IndexPrevious(ref bodies);

			// The sorted slot is stable while the same balls are on the table.
			// A launch, teleport or changed ball set must not inherit a guess.
			var guesses = _unified.Guesses;
			if (guesses.Length == bodies.Length) {
				for (var i = 0; i < bodies.Length; i++) {
					ref var body = ref bodies.GetElementAsRef(i);
					ref var guess = ref guesses.GetElementAsRef(i);
					if (body.Id != guess.Id || body.InvMass == 0
						|| math.any(guess.Position != state.Balls.GetValueByEntryIndex(body.Entry).Position)) continue;
					body.LastAcceleration = guess.Acceleration;
					body.LastSpinAcceleration = guess.Angular;
				}
			}
			using (PerfMarkerUnifiedZonesBegin.Auto()) {
				_unified.Zones.Begin(ref state, ref bodies);
			}
			using (PerfMarkerUnifiedIronBegin.Auto()) {
				_unified.Newton.Iron.Begin(ref state);
			}
			using (PerfMarkerUnifiedIronInteract.Auto()) {
				_unified.Newton.Iron.Interact(ref state, ref bodies);
			}
			var lastStep = duration;
			var placements = 0;
			_unified.BroadPhase.Begin(bodies.Length);
			while (remaining > 0) {
				Counters.Iterations++;
				var dt = releasing ? math.min(0.02f, remaining) : remaining;
				if (_unified.MovingDrops.Length > 0) UnifiedDrop.Limit(ref state, ref _unified.MovingDrops, ref dt);
				var cups = _unified.Zones.Cups;
				for (var i = 0; i < cups.Length; i++) {
					var cupInfo = cups[i];
					ref var cup = ref state.KickerStates.GetValueByEntryIndex(cupInfo.Entry).Cup;
					if (cup.Carried == 0 || state.DisabledCollisionItems.Contains(cupInfo.Item)) continue;
					cup.Limit(ref dt);
					for (var j = 0; j < bodies.Length; j++) {
						ref var held = ref bodies.GetElementAsRef(j);
						if (held.Id == cup.Carried) held.StartVelocity = (double3)state.Balls.GetValueByEntryIndex(held.Entry).Velocity * Speed;
					}
				}
				if (_unified.MovingWires.Length > 0 || _unified.MovingCaps.Length > 0) dt = math.min(dt, 0.02f);
				if (releasing) {
					for (var i = 0; i < _unified.ReleasingRods.Length; i++) {
						ref var rod = ref state.PlungerStates.GetValueByEntryIndex(_unified.ReleasingRods[i].y);
						UnifiedPlunger.LimitStep(in rod, ref dt);
					}
				}
				for (var j = 0; j < _unified.MovingJets.Length; j++)
					state.BumperStates.GetValueByEntryIndex(_unified.MovingJets[j].y).Jet.LimitStep(ref dt);
				var devices = false;
				var searchCounts = staticCounts;
				var overlap = false;
				var stop = -1f;
				ApplySpringHingeTime(ref dt, ref stop, ref state);
				_contacts.Clear();
				_unified.Current.Clear();
				_unified.HasDrives = false;
				_unified.Newton.Bands.Clear();
				using (PerfMarkerUnifiedCollect.Auto()) {
					var hasFrozen = false;
					var sweeps = _unified.Sweeps;
					sweeps.ResizeUninitialized(bodies.Length);
					var sweepDt = dt;
					var hasCoils = _unified.Newton.Iron.Coils.IsCreated && _unified.Newton.Iron.Coils.Length > 0;
					var hasKinematic = state.KinematicColliders.Length != 0;
					var hasDiscs = _unified.RaisedDiscs.Length > 0;
					var hasCups = cups.Length > 0;
					var ironActive = _unified.Newton.Iron.Active;
					for (var i = 0; i < bodies.Length; i++) {
						ref var body = ref bodies.GetElementAsRef(i);
						ref var ball = ref state.Balls.GetValueByEntryIndex(body.Entry);
						if (ball.IsFrozen != (body.InvMass == 0)) {
							body = new UnifiedBall(in ball, ball.IsFrozen || ball.ManualControl ? float3.zero : state.Env.Gravity) {
								Entry = body.Entry, Rotation = body.Rotation, PrevStart = body.PrevStart, PrevEnd = body.PrevEnd
							};
						}
						var pos = ball.Position;
						var vel = ball.IsFrozen ? (float3)(body.StartVelocity / Speed) : ball.Velocity;
						var rad = ball.Radius;
						var disp = vel * sweepDt;
						var pad = rad + 0.0005f;
						sweeps[i] = new UnifiedWorkspace.BallSweep {
							Min = pos + math.min(0f, disp) - pad,
							Max = pos + math.max(0f, disp) + pad,
							Pos = pos, Vel = vel, Radius = rad, Id = body.Id
						};
						if (ball.IsFrozen) {
							hasFrozen = true;
							continue;
						}
						body.NeedsProjection = false;
						body.StartVelocity = body.Velocity = (double3)vel * Speed;
						body.StartSpin = body.Spin = (double3)ball.AngularMomentum * (100.0 / ball.Inertia);
					}
					for (var i = 0; i < bodies.Length; i++) {
						ref var body = ref bodies.GetElementAsRef(i);
						if (body.InvMass == 0) continue;
						ref var ball = ref state.Balls.GetValueByEntryIndex(body.Entry);
						if (ironActive) _unified.Newton.Iron.Limit(in ball, ref dt);
						if (hasCoils) {
							using (PerfMarkerUnifiedAirCollect.Auto()) {
								CollectCoils(in ball, i, ref dt);
							}
						}
						ball.CollisionEvent.ClearCollider(dt);
						var ballDevices = CollectSurfaces(ref state, ref state.Colliders, in state.Octree, ref overlaps, ref ball, i, remaining, ref dt);
						if (hasKinematic) {
							ballDevices |= CollectSurfaces(ref state, ref state.KinematicColliders, in kinematicOctree, ref overlaps, ref ball, i, remaining, ref dt);
						}
						if (hasDiscs) CollectRaisedDiscs(ref state, in ball, i, ref dt);
						if (hasCups) {
							using (PerfMarkerUnifiedCupCollect.Auto()) {
								CollectCups(ref state, in ball, i, ref dt);
							}
						}
						if (ballDevices) {
							devices = true;
							var sweepTime = dt;
							ApplyStaticTime(ref sweepTime, ref searchCounts, in ball);
							dt = math.min(sweepTime, dt);
						}
						ref var si = ref sweeps.GetElementAsRef(i);
						var jStart = hasFrozen ? 0 : i + 1;
						for (var j = jStart; j < bodies.Length; j++) {
							if (hasFrozen && (i == j || j < i && bodies.GetElementAsRef(j).InvMass > 0)) continue;
							ref var sj = ref sweeps.GetElementAsRef(j);
							Counters.BallTests++;
							if (math.any(si.Min > sj.Max | si.Max < sj.Min)) continue;
							AddPair(in si, in sj, i, j, ref dt, ref overlap);
						}
					}
				}
				if (remaining == duration && placements < 8
					&& (overlap || placements > 0 || state.KinematicColliders.Length > 0)
					&& PreparePlacement(placements > 0)) {
					// A spawn or teleport can place several balls on top of
					// each other. Re-query at the corrected centres before the
					// first solve. The placement itself is not a switch sweep.
					placements++;
					ProjectContacts(ref state, 0);
					using (PerfMarkerUnifiedZonesBegin.Auto()) {
						_unified.Zones.Begin(ref state, ref bodies);
					}
					for (var i = 0; i < _unified.Previous.Length; i++) _unified.Previous.GetElementAsRef(i).Used = false;
					continue;
				}
				staticCounts = searchCounts;
				ClampToMechanismStop(ref dt, stop);
				dt = math.min(remaining, dt);
				if (dt > 0) StepGroup(ref state, ref dt, releasing, ref devices, ref staticCounts, ref overlaps, in kinematicOctree);
				if (devices) {
					PruneContactsAfterHitTime(ref _contacts, dt);
					// Only the swept device candidates remain in CollisionEvent.
					using (var it = state.Balls.GetEnumerator()) {
						while (it.MoveNext()) {
							PhysicsStaticCollision.Collide(dt, ref it.Current.Value, ref state);
						}
					}
					PrepareContacts(ref state);
					for (var i = 0; i < _contacts.Length; i++) {
						ref var contact = ref _contacts.GetElementAsRef(i);
						ref var ball = ref state.Balls.GetValueByRef(contact.BallId);
						if (contact.IsDuplicate || ball.IsFrozen) continue;
						ref var colliders = ref (contact.CollEvent.IsKinematic ? ref state.KinematicColliders : ref state.Colliders);
						ContactPhysics.Update(ref contact, ref ball, ref state, ref colliders, dt);
					}
				}
				if (dt > 0) {
					lastStep = dt;
					for (var i = 0; i < slings.Length; i++) slings.GetElementAsRef(i).Compression = 0;
					PublishContacts(ref state, dt * 0.01);
					time += dt * 0.01;
					RollingPhysics.Observe(ref state, ref _contacts, ref _rollingCandidates, dt, time,
						_unified.RollingOwners, finish: remaining - dt < 1e-8f);
					var previous = _unified.Previous;
					_unified.Previous = _unified.Current;
					_unified.Current = previous;
					IndexPrevious(ref bodies);
					var bands = _unified.PreviousBands;
					_unified.PreviousBands = _unified.Newton.Bands;
					_unified.Newton.Bands = bands;
				} else {
					// A switch changed without advancing time. The next search
					// must still be able to carry every existing contact patch.
					for (var i = 0; i < _unified.Previous.Length; i++) {
						_unified.Previous.GetElementAsRef(i).Used = false;
					}
				}
				remaining -= dt;
				if (remaining < 1e-8f) break;
			}
			// Spin still changes at contact frequency. Only the visual basis
			// needs updating once per tick, using the integrated angular motion.
			// Last rates alone converge faster during full-tick rolling.
			// Only transfer acceleration when a contact split the tick.
			guesses.ResizeUninitialized(lastStep < duration ? bodies.Length : 0);
			for (var i = 0; i < bodies.Length; i++) {
				ref var body = ref bodies.GetElementAsRef(i);
				ref var ball = ref state.Balls.GetValueByEntryIndex(body.Entry);
				if (guesses.Length != 0) {
					guesses[i] = new UnifiedWorkspace.Guess {
						Id = body.Id, Position = ball.Position, Acceleration = body.LastAcceleration, Angular = body.LastSpinAcceleration
					};
				}
				if (math.any(body.Rotation != 0)) {
					BallDisplacementPhysics.UpdateOrientation(ref ball, body.Rotation, 1);
				}
			}
			if (releasing) {
				for (var i = 0; i < _unified.ReleasingRods.Length; i++) {
					ref var rod = ref state.PlungerStates.GetValueByEntryIndex(_unified.ReleasingRods[i].y);
					rod.Movement.FireTimer--;
				}
			}
		}

		// A failed group can move a ball outside the original candidate set.
		// Probe the proposed centre before querying devices. Only constrain
		// motion into a wall, so an existing overlap can still be relieved.
		private void LimitRecovery(ref PhysicsState state, ref NativeColliders colliders, in NativeOctree<int> tree,
			ref NativeParallelHashSet<int> overlaps, int index, in BallState trial, float3 shift, ref float fraction, bool velocityOnly)
		{
			ref var cache = ref _unified.BroadPhase;
			var range = cache.Query(index, in trial, 0, 0, in tree, ref colliders, ref state, ref overlaps,
				ref _sortedColliders, ref _unified.Slings, ref _unified.Previous, ref Counters);
			_sortedColliders.Clear();
			ref var inverses = ref (colliders.IsKinematic ? ref cache.KinematicInverses : ref cache.StaticInverses);
			for (var j = 0; j < range.Count; j++) {
				var id = cache.Candidates[range.Start + j].Id;
				ref var header = ref colliders.GetHeader(id);
				if (!UnifiedGeometry.Owns(in header) || state.DisabledCollisionItems.Contains(header.ItemId)) continue;
				if (header.ItemType == ItemType.Rubber || header.Type == ColliderType.Flipper
					|| header.ItemType == ItemType.HitTarget || state.HasDropTargetState(id, ref colliders)) continue;
				if (colliders.IsKinematic && !header.IsTransformed) cache.KinematicDirty = true;
				var sample = new UnifiedGeometry();
				if (!sample.Sample(ref colliders, id, in header, ref state, in trial, 0, ref inverses)
					|| sample.Gap > 0.001f) continue;
				var closing = -math.dot(shift, sample.Normal);
				if (!velocityOnly && closing <= 1e-6f) continue;
				var point = trial.Position - trial.Radius * sample.Normal;
				if (header.ItemType == ItemType.Playfield && sample.Normal.z > 0.99999f && _unified.Zones.Cups.Length > 0
					&& InCupHole(ref state, point - sample.Gap * sample.Normal)) continue;
				if (!velocityOnly) {
					fraction = math.min(fraction, math.max(0, 1 + sample.Gap / closing));
					continue;
				}
				var surface = colliders.IsKinematic ? state.GetKinematicVelocityAt(header.ItemId, point) : float3.zero;
				var normal = math.normalize((double3)sample.Normal);
				_unified.RecoveryWalls.Add(new double4(normal, math.dot((double3)surface * Speed, normal)));
			}
		}

		// Successive projections onto non-orthogonal walls can undo an
		// earlier correction. Iterate only the active planes and bound
		// the work for incompatible moving surfaces.
		internal static double3 ResolveWallVelocity(double3 velocity, in NativeList<double4> walls)
		{
			for (var pass = 0; pass < 32; pass++) {
				var changed = false;
				for (var j = 0; j < walls.Length; j++) {
					var plane = walls[j];
					var inward = plane.w - math.dot(velocity, plane.xyz);
					if (inward <= 1e-9) continue;
					velocity += inward * plane.xyz;
					changed = true;
				}
				if (!changed || walls.Length < 2) break;
			}
			return velocity;
		}

		// Use the same centre velocity as AdvanceBalls, including the
		// motion of a ball carried by a cup.
		private static double3 RecoveryVelocity(in UnifiedBall ball) => ball.InvMass == 0 ? ball.StartVelocity
			: ball.NeedsProjection ? ball.Velocity : 0.5 * (ball.StartVelocity + ball.Velocity);

		// Wall clipping and per-ball radius caps can shorten one end
		// of a contact chain. Propagate that limit back through the
		// touching balls without extending any wall-checked shift.
		private void LimitTouchingPairs()
		{
			var shifts = _unified.ProjectionShifts;
			for (var pass = 1; pass < shifts.Length; pass++) {
				var changed = false;
				for (var i = 0; i < _unified.Current.Length; i++) {
					ref var c = ref _unified.Current.GetElementAsRef(i);
					if (c.B < 0 || !_unified.Balls[c.A].NeedsProjection) continue;
					var a = -math.dot(shifts[c.A], c.Normal);
					var b = math.dot(shifts[c.B], c.Normal);
					var gap = math.max(0, -c.GeometricDepth);
					if (a + b <= gap + 1e-10) continue;
					var inward = math.max(0, a) + math.max(0, b);
					var factor = math.saturate((gap - math.min(0, a) - math.min(0, b)) / inward);
					if (a > 0) shifts[c.A] *= factor;
					if (b > 0) shifts[c.B] *= factor;
					changed = true;
				}
				if (!changed) break;
			}
		}

		// A correction and the subsequent travel are separate segments.
		// Sweep relative motion so two simultaneous corrections cannot
		// pass through each other. Existing pairs already have solver rows.
		private float RecoveryPairLimit(ref PhysicsState state, bool correcting, float limit)
		{
			var bodies = _unified.Balls;
			var shifts = _unified.ProjectionShifts;
			for (var i = 0; i < bodies.Length; i++) {
				ref var a = ref bodies.GetElementAsRef(i);
				if (!a.NeedsProjection || a.InvMass == 0) continue;
				ref var ball = ref state.Balls.GetValueByEntryIndex(a.Entry);
				for (var j = 0; j < bodies.Length; j++) {
					ref var b = ref bodies.GetElementAsRef(j);
					if (i == j || j < i && b.NeedsProjection && b.InvMass > 0) continue;
					ref var other = ref state.Balls.GetValueByEntryIndex(b.Entry);
					var radius = (double)ball.Radius + other.Radius;
					var delta = (double3)ball.Position - other.Position;
					if (math.lengthsq(delta) <= (radius + 0.001) * (radius + 0.001)) continue;
					var travel = (shifts[i] - shifts[j]) / Length;
					if (!correcting) {
						// Test the actual float positions CommitRecovery will publish.
						// A sub-ulp shift must never cause a zero-time retry.
						var pa = ball.Position + (float3)(shifts[i] / Length);
						var pb = other.Position + (float3)(shifts[j] / Length);
						delta = (double3)pa - pb;
						// A new touching pair needs a fresh solve before time advances.
						if (math.lengthsq(delta) <= (radius + 0.001) * (radius + 0.001)) return 0;
						travel = (RecoveryVelocity(in a) - RecoveryVelocity(in b)) / Speed;
					}
					var approach = -math.dot(delta, travel);
					if (approach <= 0) continue;
					var gap = math.lengthsq(delta) - radius * radius;
					var discriminant = approach * approach - math.lengthsq(travel) * gap;
					if (discriminant < 0) continue;
					limit = math.min(limit, (float)(gap / (approach + math.sqrt(discriminant))));
				}
			}
			return limit;
		}

		private float SweepRecovery(ref PhysicsState state, float dt, ref bool devices, ref float staticCounts,
			ref NativeParallelHashSet<int> overlaps, in NativeOctree<int> kinematicOctree)
		{
			// First clip all shifts against the table, then stop at the
			// earliest new pair. Only accepted centres can affect velocity.
			for (var i = 0; i < _unified.Balls.Length; i++) {
				ref var body = ref _unified.Balls.GetElementAsRef(i);
				if (!body.NeedsProjection || body.InvMass == 0) continue;
				ref var correction = ref _unified.ProjectionShifts.GetElementAsRef(i);
				var shift = (float3)(correction / Length);
				if (math.lengthsq(shift) <= 1e-12f) continue;
				var trial = state.Balls.GetValueByEntryIndex(body.Entry);
				trial.Position += shift;
				var fraction = 1f;
				LimitRecovery(ref state, ref state.Colliders, in state.Octree, ref overlaps, i, in trial, shift, ref fraction, false);
				if (state.KinematicColliders.Length != 0)
					LimitRecovery(ref state, ref state.KinematicColliders, in kinematicOctree, ref overlaps, i, in trial, shift, ref fraction, false);
				correction *= fraction;
			}
			LimitTouchingPairs();
			var scale = RecoveryPairLimit(ref state, true, 1);
			var earliest = dt;
			for (var i = 0; i < _unified.Balls.Length; i++) {
				ref var body = ref _unified.Balls.GetElementAsRef(i);
				if (!body.NeedsProjection || body.InvMass == 0) continue;
				ref var ball = ref state.Balls.GetValueByEntryIndex(body.Entry);
				for (var j = _contacts.Length - 1; j >= 0; j--) {
					if (_contacts[j].BallId == ball.Id) _contacts.RemoveAt(j);
				}
				var trial = ball;
				ref var correction = ref _unified.ProjectionShifts.GetElementAsRef(i);
				correction *= scale;
				var shift = (float3)(correction / Length);
				// Even a completely blocked shift can leave velocity into a wall.
				trial.Position += shift;
				_unified.RecoveryWalls.Clear();
				var fraction = 1f;
				LimitRecovery(ref state, ref state.Colliders, in state.Octree, ref overlaps, i, in trial, shift, ref fraction, true);
				if (state.KinematicColliders.Length != 0)
					LimitRecovery(ref state, ref state.KinematicColliders, in kinematicOctree, ref overlaps, i, in trial, shift, ref fraction, true);
				body.Velocity = ResolveWallVelocity(body.Velocity, in _unified.RecoveryWalls);
				trial.Velocity = (float3)(body.Velocity / Speed);
				trial.CollisionEvent.ClearCollider(dt);
				var horizon = dt;
				devices |= CollectSurfaces(ref state, ref state.Colliders, in state.Octree, ref overlaps, ref trial, i, dt, ref horizon, true);
				if (state.KinematicColliders.Length != 0)
					devices |= CollectSurfaces(ref state, ref state.KinematicColliders, in kinematicOctree, ref overlaps, ref trial, i, dt, ref horizon, true);
				ball.CollisionEvent = trial.CollisionEvent;
				var deviceTime = horizon;
				ApplyStaticTime(ref deviceTime, ref staticCounts, in trial);
				earliest = math.min(earliest, math.min(horizon, deviceTime));
			}
			return RecoveryPairLimit(ref state, false, earliest);
		}

		private void StepGroup(ref PhysicsState state, ref float dt, bool releasing, ref bool devices, ref float staticCounts,
			ref NativeParallelHashSet<int> overlaps, in NativeOctree<int> kinematicOctree)
		{
			var requested = dt;
			var recovering = false;
			ref var solver = ref _unified.Newton;
			if (solver.Bands.Length > 0) {
				using (PerfMarkerUnifiedBandRoute.Auto()) {
					solver.RouteBands(ref _unified.Balls, ref _unified.Current, ref _unified.PreviousBands,
						ref _unified.Slings, ref _unified.BandSegments);
				}
			}
			if (solver.Iron.Active) {
				using (PerfMarkerUnifiedIronPrepare.Auto()) {
					solver.Iron.Prepare(ref state, ref _unified.Balls, dt * 0.01);
				}
			}
			while (true) {
				PrepareDrives(ref state, dt * 0.01);
				bool solved;
				using (PerfMarkerUnifiedNewton.Auto()) {
					solved = solver.Solve(ref _unified.Balls, ref _unified.Current, dt * 0.01);
				}
				if (solved) {
					if (!recovering) break;
					ProjectContacts(ref state, dt, true);
					// A projected centre may now reach a device earlier. Retry all
					// independent groups before committing any ball or drive motion.
					// Discard the short-hit charge with a rejected sweep. The
					// replacement sweep (including an immediate hit) pays once.
					var trialCounts = staticCounts;
					var hit = SweepRecovery(ref state, dt, ref devices, ref trialCounts, ref overlaps, in kinematicOctree);
					if (hit >= dt) {
						staticCounts = trialCounts;
						break;
					}
					requested = dt = hit;
					if (dt > 0) continue;
					// Resolve immediate hits without applying a full step of gravity.
					ProjectContacts(ref state, 0, true);
					SweepRecovery(ref state, 0, ref devices, ref staticCounts, ref overlaps, in kinematicOctree);
					break;
				}
				if (dt <= 1e-7f) {
					// The contact graph stays fixed during retries. Exclude only the
					// rejected group and let all others choose a safe common step.
					if ((solver.Failed++ & 1023) == 0)
						UnityEngine.Debug.LogWarning("Unified physics reached the minimum step. Projecting the rejected contact group.");
					_unified.Balls.GetElementAsRef(solver.FailedRoot).NeedsProjection = true;
					recovering = true;
					dt = requested;
					continue;
				}
				solver.Halvings++;
				dt = math.max(1e-7f, dt * 0.5f);
			}
			if (recovering) {
				CommitRecovery(ref state);
				if (dt == 0) return;
				// Skipped groups have no solved drive rows. Only those drives
				// advance unloaded. No contact uses its row after projection.
				for (var i = solver.Drives.Length - 1; i >= 0; i--) {
					if (solver.Drives.GetElementAsRef(i).Offset < 0) solver.Drives.RemoveAtSwapBack(i);
				}
			}
			var flippers = _unified.Flippers;
			var slings = _unified.Slings;
			// Only a bat near a ball can shorten the table step. Advance
			// distant coils locally without repeating all broad-phase queries.
			if (flippers.Length > 0) {
				using (PerfMarkerUnifiedFlipperAdvance.Auto()) {
					for (var i = 0; i < flippers.Length; i++) {
						ref var drive = ref flippers.GetElementAsRef(i);
						if (!Predicted(drive.Id, 0)) drive.Advance(ref state, dt * 0.01);
					}
				}
			}
			if (releasing) {
				using (PerfMarkerUnifiedPlungerDrive.Auto()) {
					for (var i = 0; i < _unified.ReleasingRods.Length; i++) {
						var entry = _unified.ReleasingRods[i];
						if (!Predicted(entry.x, 0)) {
							ref var rod = ref state.PlungerStates.GetValueByEntryIndex(entry.y);
							UnifiedPlunger.Drive(ref rod, dt * 0.01, _unified.Drives.LauncherEnergy,
								in _unified.PlungerBore);
						}
					}
				}
			}
			if (slings.Length > 0) {
				using (PerfMarkerUnifiedSlingFree.Auto()) {
					for (var i = 0; i < slings.Length; i++) {
						ref var plate = ref slings.GetElementAsRef(i);
						if (!plate.Active || Predicted(0, i + 1)) continue;
						plate.FreeSpan(dt * 0.01, (int)math.ceil(dt * 50));
					}
				}
			}
			if (_unified.Discs.Length > 0) {
				using (PerfMarkerUnifiedDiscFree.Auto()) {
					var hasDrivePredictions = _unified.Newton.Drives.Length > 0;
					for (var j = 0; j < _unified.Discs.Length; j++) {
						var disc = _unified.Discs[j];
						ref var table = ref state.TurntableStates.GetValueByEntryIndex(disc.y);
						if (!hasDrivePredictions || !Predicted(disc.x, 0)) UnifiedDisc.Free(ref table, dt * 0.01);
					}
				}
			}
			CommitDrives(ref state, dt * 0.01);
			if (_unified.MovingJets.Length > 0) {
				using (PerfMarkerUnifiedBumperAdvance.Auto()) {
					AdvanceBumpers(ref state, dt * 0.01);
				}
			}
			AdvanceBalls(ref state, dt);
			// Commit crossings along each accepted segment before endpoint
			// switches. A rebound can put both tick endpoints outside.
			using (PerfMarkerUnifiedZonesFinish.Auto()) {
				_unified.Zones.Finish(ref state, ref _unified.Balls);
			}
			var cups = _unified.Zones.Cups;
			if (cups.Length > 0) {
				using (PerfMarkerUnifiedCupAdvance.Auto()) {
					for (var i = 0; i < cups.Length; i++) {
						var cupInfo = cups[i];
						ref var k = ref state.KickerStates.GetValueByEntryIndex(cupInfo.Entry);
						k.Cup.Advance(ref state, ref k.Collision, cupInfo.Item, ref _unified.Balls, dt);
					}
				}
			}
			if (_unified.MovingDrops.Length > 0) {
				using (PerfMarkerUnifiedDropAdvance.Auto()) {
					UnifiedDrop.Advance(ref state, ref _unified.MovingDrops, dt);
				}
			}
			if (_unified.MovingCaps.Length > 0) {
				using (PerfMarkerUnifiedCapAdvance.Auto()) {
					var capGravity = -state.Env.Gravity.z * Speed / 0.01;
					var capH = dt * 0.01;
					for (var i = _unified.MovingCaps.Length - 1; i >= 0; i--) {
						var item = _unified.MovingCaps[i];
						ref var trigger = ref state.TriggerStates.GetValueByRef(item);
						trigger.Cap.Advance(ref state, item, ref trigger.Movement, capH, capGravity);
						if (trigger.Cap.Sink == 0 && trigger.Cap.Rate == 0) {
							trigger.Cap.Moving = false;
							_unified.MovingCaps.RemoveAtSwapBack(i);
						}
					}
				}
			}
			if (_unified.MovingWires.Length > 0) {
				using (PerfMarkerUnifiedWireAdvance.Auto()) {
					var g = (double3)state.Env.Gravity * (Speed / 0.01);
					for (var i = _unified.MovingWires.Length - 1; i >= 0; i--) {
						var entry = _unified.MovingWires[i];
						ref var wire = ref _unified.Wires.GetValueByEntryIndex(entry.y);
						wire.Advance(ref state, entry.x, dt, g);
						if (wire.Angle == 0 && wire.Rate == 0) {
							wire.Moving = false;
							_unified.MovingWires.RemoveAtSwapBack(i);
						}
					}
				}
			}
			if (_unified.Gates.Length > 0 || _unified.Spinners.Length > 0) {
				using (PerfMarkerUnifiedHingeAdvance.Auto()) {
					AdvanceHinges(ref state, dt);
				}
			}
			AdvanceMechanisms(ref state, dt);
		}

		// Bind after all static colliders have been built. A wall may have
		// several sling edges. Only the nearest one supplies this switch.
		internal bool BindSling(ref NativeColliders colliders, int rubberId, int wallId, int element, float coordinate,
			float clearance, float travel, double pulse)
		{
			if (travel <= 0 || clearance < 0 || clearance >= travel) return false;
			var guide = -1;
			foreach (var pair in _unified.Bands) {
				if (pair.Value.ElementIndex == element && colliders.GetItemId(pair.Key) == rubberId) {
					guide = pair.Key;
					break;
				}
			}
			if (guide < 0) return false;
			ref var geometry = ref _unified.Bands.GetValueByRef(guide);
			if (!geometry.MakePlate(ref _unified.BandSegments, coordinate, out var plate, out var point)) return false;
			var wall = -1;
			var best = float.MaxValue;
			for (var id = 0; id < colliders.Length; id++) {
				ref var header = ref colliders.GetHeader(id);
				if (header.ItemId != wallId || header.Type != ColliderType.LineSlingShot || !header.IsTransformed) continue;
				ref var line = ref colliders.LineSlingShot(id);
				var axis = line.V2 - line.V1;
				var t = math.saturate(math.dot(point.xy - line.V1, axis) / math.max(1e-12f, math.lengthsq(axis)));
				var d = math.distancesq(point.xy, line.V1 + axis * t);
				if (d >= best) continue;
				wall = id;
				best = d;
			}
			if (wall < 0 || SlingIndex(wall, false, false) >= 0) return false;
			plate.ColliderId = wall;
			plate.WallProxy = FittedWall(ref colliders, wall, (float)(plate.Radius / Length));
			plate.Guide = guide + 1;
			plate.RubberId = rubberId;
			if (!plate.FitTravel(clearance * Length, travel * Length)) return false;
			plate.Voltage = _unified.Drives.SlingVoltage;
			plate.Pulse = math.max(0, pulse);
			_unified.Slings.Add(plate);
			geometry.Sling = _unified.Slings.Length;
			return true;
		}

		// The authoring tool fits a thin rectangle over the span. Its top
		// wire and end caps would hit the ball before the cord compresses.
		// Preserve other geometry on a larger, hand-authored surface.
		private static bool FittedWall(ref NativeColliders colliders, int wall, float radius)
		{
			ref var face = ref colliders.LineSlingShot(wall);
			var item = colliders.GetItemId(wall);
			var count = 0;
			for (var i = 0; i < colliders.Length; i++) {
				if (i == wall || colliders.GetItemId(i) != item) continue;
				var type = colliders.GetHeader(i).Type;
				if (type == ColliderType.LineSlingShot) return false;
				if (type != ColliderType.Line) continue;
				ref var edge = ref colliders.Line(i);
				if (math.abs(math.dot(edge.V1 - face.V1, face.Normal)) > 3 * radius ||
					math.abs(math.dot(edge.V2 - face.V1, face.Normal)) > 3 * radius) return false;
				count++;
			}
			return count == 3;
		}

		private int SlingIndex(int id, bool kinematic, bool create)
		{
			for (var i = 0; i < _unified.Slings.Length; i++) {
				ref var plate = ref _unified.Slings.GetElementAsRef(i);
				if (plate.ColliderId == id && plate.Kinematic == kinematic) return i;
			}
			if (!create) return -1;
			_unified.Slings.Add(new UnifiedSling { ColliderId = id, Kinematic = kinematic });
			return _unified.Slings.Length - 1;
		}

		internal bool SetSlingActuator(int rubberId, bool energized)
		{
			for (var i = 0; i < _unified.Slings.Length; i++) {
				ref var plate = ref _unified.Slings.GetElementAsRef(i);
				if (plate.Guide == 0 || plate.RubberId != rubberId) continue;
				plate.Actuator = energized;
				return true;
			}
			return false;
		}

		private void UpdateSlingSwitches(ref PhysicsState state)
		{
			for (var i = 0; i < _unified.Slings.Length; i++) {
				ref var plate = ref _unified.Slings.GetElementAsRef(i);
				if (plate.Guide == 0 && !plate.Active && plate.Compression == 0 && !plate.Closed) continue;
				ref var colliders = ref (plate.Kinematic ? ref state.KinematicColliders : ref state.Colliders);
				ref var header = ref colliders.GetHeader(plate.ColliderId);
				ref var control = ref state.GetSurfaceState(plate.ColliderId, ref colliders).Slingshot;
				var disabled = control.IsDisabled || state.DisabledCollisionItems.Contains(header.ItemId);
				var active = plate.Active;
				plate.Command = plate.Guide > 0 && !disabled && plate.Actuator;
				if (plate.Switch(plate.Compression, disabled)) {
					if (header.FireEvents || plate.Guide > 0) {
						state.EventQueue.Enqueue(new EventData(EventId.SurfaceEventsSlingshot, header.ItemId, plate.BallId, true));
					}
				}
				if (!active && plate.Active) _unified.BroadPhase.Version++;
				plate.Compression = 0;
			}
		}

		private bool CollectSurfaces(ref PhysicsState state, ref NativeColliders colliders, in NativeOctree<int> tree,
			ref NativeParallelHashSet<int> overlaps, ref BallState ball, int index, float remaining, ref float dt, bool recoverySweep = false)
		{
			ref var cache = ref _unified.BroadPhase;
			int rangeStart, rangeCount;
			using (PerfMarkerUnifiedBroadPhase.Auto()) {
				ref var range = ref cache.Query(index, in ball, dt, remaining, in tree, ref colliders, ref state, ref overlaps,
					ref _sortedColliders, ref _unified.Slings, ref _unified.Previous, ref Counters);
				rangeStart = range.Start;
				rangeCount = range.Count;
			}
			_sortedColliders.Clear();
			var reach = math.length(ball.Velocity) * dt + 0.001f;
			var hasDisabled = !colliders.IsKinematic && !state.DisabledCollisionItems.IsEmpty;
			var hasDrops = !state.DropTargetStates.IsEmpty;
			var lastDropItem = int.MinValue;
			var lastDropFound = false;
			var lastDropSolid = false;
			var lastDropOffsetZ = 0f;
			var lastDropSpeedZ = 0f;
			var lastDropReach = reach;
			for (var i = 0; i < rangeCount; i++) {
				ref var candidate = ref cache.Candidates.GetElementAsRef(rangeStart + i);
				if (candidate.Far(ball.Position, reach)) continue;
				var id = candidate.Id;
				ref var header = ref colliders.GetHeader(id);
				if (hasDisabled && state.DisabledCollisionItems.Contains(header.ItemId)) continue;
				var targetOffset = float3.zero;
				var targetSpeed = float3.zero;
				// The back mesh is a primitive so it follows the drop without scoring a hit.
				var drop = false;
				var dropReach = reach;
				if (hasDrops && (header.ItemType == ItemType.HitTarget || header.ItemType == ItemType.Primitive)) {
					if (header.ItemId != lastDropItem) {
						lastDropItem = header.ItemId;
						if (state.DropTargetStates.TryGetEntryIndex(header.ItemId, out var dropEntry)) {
							lastDropFound = true;
							lastDropSolid = UnifiedDrop.Sample(in state.DropTargetStates.GetValueByEntryIndex(dropEntry), out lastDropOffsetZ, out lastDropSpeedZ);
							lastDropReach = lastDropSpeedZ == 0
								? reach
								: math.length(ball.Velocity - new float3(0, 0, lastDropSpeedZ)) * dt + 0.001f;
						} else {
							lastDropFound = false;
						}
					}
					if (lastDropFound) {
						if (!lastDropSolid) continue;
						drop = true;
						targetOffset.z = lastDropOffsetZ;
						targetSpeed.z = lastDropSpeedZ;
						dropReach = lastDropReach;
						if (candidate.Gap < 0) {
							var spare = -candidate.Gap - dropReach;
							if (spare > 0 && math.distancesq(ball.Position - targetOffset, candidate.Position) < spare * spare) continue;
						}
					}
				}
				var blade = default(UnifiedBlade);
				if (!drop && !colliders.IsKinematic && header.ItemType == ItemType.HitTarget && state.HasHitTargetState(id, ref colliders)) {
					blade = state.GetHitTargetState(id, ref colliders).Blade;
					targetOffset = blade.Axis * (float)(blade.Position / Length);
				}
				if (header.ItemType == ItemType.Trigger && header.Type == ColliderType.TriggerCircle && header.IsTransformed && !colliders.IsKinematic) {
					ref var trigger = ref state.GetTriggerState(id, ref colliders);
					if (trigger.Static.Shape == TriggerShape.TriggerButton || trigger.Static.Shape == TriggerShape.TriggerStar) {
						using (PerfMarkerUnifiedCapCollect.Auto()) {
							ref var circle = ref colliders.Circle(id);
							if (circle.Radius <= 0) continue;
							if (!trigger.Cap.Ready) trigger.Cap.Build(circle.Radius * Length, trigger.Static.Shape == TriggerShape.TriggerStar);
							trigger.Cap.ProbeGeometry(in circle, in ball, out var capHit);
							var gap = (float)(-capHit.Depth / Length);
							var speed = (float)capHit.IncomingSpeed;
							if (Near(gap, speed, ref dt)) {
								// Matches Near(ref contact, ItemType.Primitive, ref dt) dt clamp.
								if (math.abs(speed) > 0.25f || gap < -0.03f) dt = math.min(dt, 0.0025f);
								if (!recoverySweep) {
									var c = new UnifiedContact { A = index, B = -1, BallId = ball.Id, ColliderId = id, ItemId = header.ItemId };
									trigger.Cap.FinishProbe(ball.Radius * Length, in capHit, ref c);
									AddContact(ref c);
								}
							}
						}
						continue;
					}
				}
				if (header.ItemType == ItemType.Trigger && header.Type == ColliderType.Line3D && !colliders.IsKinematic
					&& _unified.Wires.TryGetEntryIndex(header.ItemId, out var wireIndex)) {
					using (PerfMarkerUnifiedWireCollect.Auto()) {
						ref var wire = ref _unified.Wires.GetValueByEntryIndex(wireIndex);
						if (wire.ProbeGeometry(in ball, ref dt, out var hit) && !recoverySweep) {
							var c = new UnifiedContact { A = index, B = -1, BallId = ball.Id, ColliderId = id, ItemId = header.ItemId };
							wire.FinishProbe(ball.Radius * Length, in hit, ref c);
							AddContact(ref c);
						}
					}
					continue;
				}
				if (!colliders.IsKinematic && header.IsTransformed && (header.Type == ColliderType.Spinner || header.Type == ColliderType.Gate)) {
					CollectHinge(ref state, ref colliders, in ball, index, id, header.ItemId, header.Type == ColliderType.Spinner, ref dt, recoverySweep);
					continue;
				}
				if (header.Type == ColliderType.Bumper && header.IsTransformed && !colliders.IsKinematic) {
					CollectBumper(ref state, in colliders.Circle(id), in ball, index, id, header.ItemId, ref dt, recoverySweep);
					continue;
				}
				var rod = header.Type == ColliderType.Plunger && UnifiedPlunger.Released(in state.GetPlungerState(id, ref colliders));
				if (!rod && !UnifiedGeometry.Owns(in header)) {
					_sortedColliders.Add(id);
					continue;
				}
				Counters.CountHitTest(header.Type);
				if (rod && state.GetPlungerState(id, ref colliders).Static.IsAutoPlunger) {
					CollectFork(ref state, ref colliders, in ball, index, id, header.ItemId, ref dt, recoverySweep);
					continue;
				}
				var sample = new UnifiedGeometry();
				var band = default(UnifiedBand);
				if (header.ItemType == ItemType.Rubber && !colliders.IsKinematic && _unified.Bands.TryGetEntryIndex(id, out var entry)) {
					ref var guide = ref _unified.Bands.GetValueByEntryIndex(entry);
					var previous = float3.zero;
					ref var prevBody = ref _unified.Balls.GetElementAsRef(index);
					for (var j = prevBody.PrevStart; j < prevBody.PrevEnd; j++) {
						ref var last = ref _unified.Previous.GetElementAsRef(j);
						if (last.ColliderId == id && last.BandIndex > 0 && last.LoadImpulse > 0) {
							previous = (float3)last.Normal;
							break;
						}
					}
					bool sampled;
					using (PerfMarkerUnifiedBandSample.Auto()) {
						sampled = guide.Sample(ref _unified.BandSegments, in ball, previous, ref sample, out band);
					}
					if (!sampled) continue;
				} else {
					if (colliders.IsKinematic && !header.IsTransformed) cache.KinematicDirty = true;
					ref var inverses = ref (colliders.IsKinematic ? ref cache.KinematicInverses : ref cache.StaticInverses);
					if (!sample.Sample(ref colliders, id, in header, ref state, in ball, dt, ref inverses, targetOffset, targetSpeed,
						!colliders.IsKinematic && header.Type == ColliderType.Triangle && id < _unified.MeshRims.Length ? _unified.MeshRims[id] : (byte)0)) {
						// A rejected arrival or edge test can still supply a lower
						// bound from the supporting plane of a static face (or relative
						// frame of a drop target, stored negated so Candidate.Far ignores it).
						if (!drop && !blade.Ready && !colliders.IsKinematic && header.IsTransformed && sample.Gap > reach
							&& (header.Type == ColliderType.Line || header.Type == ColliderType.Triangle)) {
							candidate.Position = ball.Position;
							candidate.Gap = sample.Gap;
						} else if (drop && !colliders.IsKinematic && header.IsTransformed && sample.Gap > dropReach
							&& (header.Type == ColliderType.Line || header.Type == ColliderType.Triangle || header.Type == ColliderType.Line3D)) {
							candidate.Position = ball.Position - targetOffset;
							candidate.Gap = -sample.Gap;
						}
						continue;
					}
				}
				if (!recoverySweep && !blade.Ready && !colliders.IsKinematic && !rod && !sample.Bat && band.Sling == 0 && header.Type != ColliderType.LineSlingShot) {
					if (drop) {
						if (header.IsTransformed && sample.Gap > dropReach) {
							candidate.Position = ball.Position - targetOffset;
							candidate.Gap = -sample.Gap;
							continue;
						}
						if (!Near(sample.Gap, -math.dot(ball.Velocity - targetSpeed, sample.Normal), ref dt)) continue;
					} else {
						// Don't use a radial bound on a deformable span or a
						// non-rigid local transform.
						if (band.Span == 0 && header.IsTransformed && sample.Gap > reach) {
							candidate.Position = ball.Position;
							candidate.Gap = sample.Gap;
							continue;
						}
						if (!Near(sample.Gap, -math.dot(ball.Velocity, sample.Normal), ref dt)) continue;
					}
				}
				var contact = new UnifiedContact {
					A = index, B = -1, BallId = ball.Id, ColliderId = id, ItemId = header.ItemId,
					Kinematic = colliders.IsKinematic, Normal = sample.Normal, Bat = sample.Bat, BatBase = sample.BatBase,
					Depth = -sample.Gap * Length,
				};
				var point = ball.Position - ball.Radius * sample.Normal;
				if (header.ItemType == ItemType.Playfield && sample.Normal.z > 0.99999f && _unified.Zones.Cups.Length > 0
					&& InCupHole(ref state, point - sample.Gap * sample.Normal)) continue;
				var velocity = ball.Velocity - targetSpeed;
				if (blade.Ready) {
					contact.Blade = true;
					contact.Axis = blade.Axis;
				}
				contact.SurfaceVelocity = (double3)targetSpeed * Speed;
				if (colliders.IsKinematic) {
					var surface = state.GetKinematicVelocityAt(header.ItemId, point);
					velocity -= surface;
					contact.SurfaceVelocity += (double3)surface * Speed;
				}
				if (rod) {
					var speed = state.GetPlungerState(id, ref colliders).Movement.Speed;
					contact.Rod = true;
					contact.Axis = sample.Axis;
					contact.StartLinearSpeed = speed * Speed;
					velocity -= sample.Axis * speed;
				}
				if (sample.Bat) {
					ref var bat = ref state.GetFlipperState(id, ref colliders);
					// Even a powered held bat can settle slightly short of EOS.
					// Keep local coil integration, but only shorten the table step
					// when there is motion or a ball can reach the settling bat.
					var limit = bat.Solenoid.Value ? bat.Static.AngleEnd : bat.Static.AngleStart;
					var nearEnd = math.abs(bat.Movement.Angle - limit) < 0.005f
						&& math.abs(bat.Movement.AngleSpeed) < 0.005f && sample.Gap > reach + 0.02f * bat.Static.FlipperRadius;
					if (!nearEnd && (bat.Movement.AngleSpeed != 0 || bat.Movement.Angle != limit)) {
						dt = math.min(dt, 0.02f);
					}
					var lever = math.cross(sample.Axis, point - sample.Pivot);
					contact.Lever = (double3)lever * Length;
					contact.Axis = sample.Axis;
					velocity -= lever * bat.Movement.AngleSpeed;
					contact.StartOmega = bat.Movement.AngleSpeed * 100.0;
					if (sample.Gap <= 0.001f) {
						dt = math.min(dt, 0.02f);
						for (var j = 0; j < _unified.Flippers.Length; j++) {
							ref var drive = ref _unified.Flippers.GetElementAsRef(j);
							if (drive.Id == header.ItemId) {
								contact.InverseDriveMass = drive.InverseInertia;
								break;
							}
						}
					}
				}
				contact.IncomingSpeed = -math.dot(velocity, sample.Normal);
				if (recoverySweep) {
					// Split at first touch using the same relative motion as the
					// regular search. Only that next solve may register a hit.
					if (sample.Gap > 0.001f && sample.Gap < contact.IncomingSpeed * dt)
						dt = (float)(sample.Gap / contact.IncomingSpeed);
					continue;
				}
				if (band.Sling > 0) {
					CollectPlate(ref contact, ref band, band.Sling - 1, ref dt);
					continue;
				}
				var type = sample.BatTop ? ItemType.Primitive : sample.Bat ? ItemType.Flipper : header.ItemType;
				if (type == ItemType.Playfield && header.Type == ColliderType.Line) type = ItemType.Table;
				if (header.Type == ColliderType.LineSlingShot) {
					var slot = SlingIndex(id, colliders.IsKinematic, false);
					if (slot < 0) {
						if (!Near(sample.Gap, (float)contact.IncomingSpeed, ref dt)) continue;
						slot = SlingIndex(id, colliders.IsKinematic, true);
					}
					ref var plate = ref _unified.Slings.GetElementAsRef(slot);
					if (plate.Guide > 0) continue;
					if (plate.Span == 0) {
						ref var line = ref colliders.LineSlingShot(id);
						var span = math.distance(line.V1, line.V2) * Length;
						if (span < 0.001) continue;
						// A standalone wall defines the outside edge of the rubber.
						// Without a guide, use the nominal ring section and tension.
						plate.Configure(span, 0.5 * span, 6 * Length, new double2(20 * Length), 47.5);
						plate.Voltage = _unified.Drives.SlingVoltage;
					}
					var r = ball.Radius * Length + plate.Radius;
					band = new UnifiedBand {
						Span = plate.Span, Station = sample.Station * plate.Span, Radius = r, StartSlice = r,
						Tension = plate.Tension, EA = plate.EA, HalfSqrtEAOverT = plate.HalfSqrtEAOverT,
						Posts = plate.Posts, Tangent = sample.Axis,
						Up = math.cross((double3)sample.Axis, contact.Normal)
					};
					CollectPlate(ref contact, ref band, slot, ref dt);
					continue;
				} else if (!Near(ref contact, type, ref dt)) {
					continue;
				}
				if (sample.Normal.z > 0.99999f && _unified.Discs.Length > 0 && !sample.Bat && !rod && band.Span == 0) {
					var face = ball.Position - (ball.Radius + sample.Gap) * sample.Normal;
					for (var j = 0; j < _unified.Discs.Length; j++) {
						var disc = _unified.Discs[j];
						ref var table = ref state.TurntableStates.GetValueByEntryIndex(disc.y);
						if (!UnifiedDisc.OnFace(in table, face)) continue;
						if (_unified.TurntableLawRadius != ball.Radius) {
							_unified.TurntableLawRadius = ball.Radius;
							_unified.TurntableLaw = UnifiedContactLaw.Turntable(ball.Radius * Length);
						}
						UnifiedDisc.Attach(in table, disc.x, face, in _unified.TurntableLaw, ref contact);
						break;
					}
				}
				if (band.Span > 0) {
					_unified.Newton.Bands.Add(band);
					contact.BandIndex = _unified.Newton.Bands.Length;
				}
				if (!drop && !colliders.IsKinematic && header.IsTransformed && header.ItemType != ItemType.HitTarget
					&& header.ItemType != ItemType.Rubber && !contact.Disc && (header.Type == ColliderType.Triangle
						|| header.Type == ColliderType.Line3D || header.Type == ColliderType.Point)) {
					_unified.Mesh.Add(contact);
					continue;
				}
				if (!PrepareContact(ref contact, out var carriedLaw)) continue;
				if (!carriedLaw && !contact.Disc && contact.BandIndex == 0) {
					contact.Law = UnifiedContactLaw.Create(type, sample.EffectiveRadius * Length,
						math.max(0, header.Material.Friction), header.Type == ColliderType.Plane && sample.Normal.z < -0.9f,
						header.Material.UseUnifiedFriction, _unified.Drives.FlipperRubberModulus, _unified.Drives.FlipperRubberDamping);
				}
				CommitContact(ref contact);
			}
			if (_unified.Mesh.Length > 0) FlushMesh(ref colliders, in ball);
			if (_sortedColliders.Length > 0) {
				PhysicsStaticNarrowPhase.TestCandidates(ref colliders, ref ball, ref _sortedColliders, ref _contacts, ref state, ref Counters);
			}
			return _sortedColliders.Length > 0;
		}

		private void CollectPlate(ref UnifiedContact c, ref UnifiedBand band, int slot, ref float dt)
		{
			ref var plate = ref _unified.Slings.GetElementAsRef(slot);
			if (plate.Active && -c.Depth < 0.02 + math.max(c.IncomingSpeed, 0) * dt * Length) dt = math.min(dt, 0.02f);
			var lift = plate.Lift(plate.Angle, out var lever);
			var tile = math.clamp(band.Station, plate.Corners.x, plate.Corners.y);
			var dx = band.Station - tile;
			var y = band.StartSlice - c.Depth - lift + plate.Edge;
			var distance = math.sqrt(dx * dx + y * y);
			var across = distance - plate.Edge;
			var size = math.sqrt(across * across + band.Height * band.Height);
			var gap = size - band.Radius;
			var speed = c.IncomingSpeed + plate.Rate * lever / Speed;
			// A lifted span can meet a ball beyond the original line.
			if (!Near((float)((-c.Depth - math.max(0, lift)) / Length), (float)math.max(c.IncomingSpeed, speed), ref dt)) return;
			dt = math.min(dt, 0.01f);
			c.SlingIndex = slot + 1;
			c.InverseDriveMass = plate.Active ? 1 / plate.Inertia : 0;
			var face = c;
			c.BandIndex = _unified.Newton.Bands.Length + 1;
			_unified.Newton.Bands.Add(band);
			AddContact(ref c);

			// CordFixed::PlateTube, a rubber-backed face with round corners.
			if (!Near((float)(gap / Length), (float)speed, ref dt)) return;
			face.Plate = true;
			face.Axis = c.Normal * lever;
			face.Depth = -gap;
			face.StartLinearSpeed = plate.Rate;
			face.IncomingSpeed = speed;
			var direction = math.normalizesafe(c.Normal * y + band.Tangent * dx, c.Normal);
			face.Normal = math.normalizesafe(direction * across + band.Up * band.Height, c.Normal);
			var radius = band.Radius - plate.Radius;
			face.Law = UnifiedContactLaw.Ring(radius, plate.Radius);
			AddContact(ref face);
		}

		private void CollectRaisedDiscs(ref PhysicsState state, in BallState ball, int index, ref float dt)
		{
			using var marker = PerfMarkerUnifiedDiscCollect.Auto();
			for (var j = 0; j < _unified.RaisedDiscs.Length; j++) {
				var disc = _unified.RaisedDiscs[j];
				ref var table = ref state.TurntableStates.GetValueByEntryIndex(disc.y);
				var id = disc.x;
				var onFace = false;
				for (var i = _unified.Current.Length - 1; i >= 0; i--) {
					ref var other = ref _unified.Current.GetElementAsRef(i);
					if (other.A != index) break;
					if (other.Disc && other.ItemId == id) {
						onFace = true;
						break;
					}
				}
				if (onFace) continue;
				if (!UnifiedDisc.ProbeGeometry(in table, in ball, dt, out var hit)) continue;
				var surfaceVelocity = double3.zero;
				var incoming = hit.IncomingSpeed;
				if (table.IsKinematic) {
					surfaceVelocity = (double3)state.GetKinematicVelocityAt(id, ball.Position) * Speed;
					incoming += math.dot(surfaceVelocity, hit.Normal) / Speed;
				}
				var gap = (float)(-hit.Depth / Length);
				var speed = (float)incoming;
				if (!Near(gap, speed, ref dt)) continue;
				if (math.abs(speed) > 0.25f || gap < -0.03f) dt = math.min(dt, 0.0025f);
				UnifiedContactLaw law;
				if (hit.RimBlend) {
					law = UnifiedContactLaw.Turntable(UnifiedDisc.RimEffectiveRadius(hit.EffectiveRadius, hit.Normal));
				} else {
					if (_unified.TurntableLawRadius != ball.Radius) {
						_unified.TurntableLawRadius = ball.Radius;
						_unified.TurntableLaw = UnifiedContactLaw.Turntable(ball.Radius * Length);
					}
					law = _unified.TurntableLaw;
				}
				var c = new UnifiedContact {
					A = index, B = -1, BallId = ball.Id, ColliderId = -1,
					Normal = hit.Normal, Depth = hit.Depth, IncomingSpeed = incoming,
					SurfaceVelocity = surfaceVelocity
				};
				UnifiedDisc.Attach(in table, id, hit.Point, in law, ref c);
				AddContact(ref c);
			}
		}

		private void CollectBumper(ref PhysicsState state, in CircleCollider circle, in BallState ball,
			int index, int id, int item, ref float dt, bool recoverySweep)
		{
			using var marker = PerfMarkerUnifiedBumperCollect.Auto();
			Counters.CountHitTest(ColliderType.Bumper);
			ref var jet = ref state.BumperStates.GetValueByRef(item).Jet;
			if (!jet.Ready) jet.Build(circle.Radius * Length);
			var pos = (double3)(ball.Position - new float3(circle.Center, circle.ZLow)) * Length;
			var ballVel = (double3)ball.Velocity;
			var ballRadius = ball.Radius * Length;
			var radial = math.length(pos.xy);
			var dir = radial > 1e-19 ? pos.xy / radial : new double2(1, 0);

			jet.ProbeRing(pos, ballVel, ballRadius, radial, dir, out var ringHit);
			if (Near((float)(-ringHit.Depth / Length), (float)ringHit.IncomingSpeed, ref dt) && !recoverySweep) {
				var ringContact = new UnifiedContact { A = index, B = -1, BallId = ball.Id, ColliderId = id, ItemId = item };
				jet.FinishRing(ballRadius, in ringHit, ref ringContact);
				dt = math.min(dt, 0.00075f);
				AddContact(ref ringContact);
			}

			jet.ProbeSkirt(pos, ballVel, ballRadius, radial, dir, out var skirtHit);
			if (Near((float)(-skirtHit.Depth / Length), (float)skirtHit.IncomingSpeed, ref dt) && !recoverySweep) {
				var skirtContact = new UnifiedContact { A = index, B = -1, BallId = ball.Id, ColliderId = id, ItemId = item };
				jet.FinishSkirt(pos, ballRadius, in skirtHit, ref skirtContact);
				dt = math.min(dt, jet.NearRimStop ? 0.00075f : 0.0025f);
				AddContact(ref skirtContact);
			}
		}

		private bool HasMovingJet(int id)
		{
			for (var i = 0; i < _unified.MovingJets.Length; i++)
				if (_unified.MovingJets[i].x == id) return true;
			return false;
		}

		private void AdvanceBumpers(ref PhysicsState state, double h)
		{
			var gravity = state.Env.Gravity.z * (Speed / 0.01);
			var driveCount = _unified.Newton.Drives.Length;
			var stopCache = new UnifiedBumper.StopCache { H = h };
			for (var j = 0; j < _unified.MovingJets.Length; j++) {
				var jetEntry = _unified.MovingJets[j];
				var id = jetEntry.x;
				ref var bumper = ref state.BumperStates.GetValueByEntryIndex(jetEntry.y);
				ref var jet = ref bumper.Jet;
				if (!jet.Moving && !jet.Closed) continue;
				var owner = 0;
				var skirt = false;
				var ring = false;
				for (var i = 0; i < driveCount; i++) {
					ref var d = ref _unified.Newton.Drives.GetElementAsRef(i);
					if (d.ItemId != id) continue;
					if (d.Skirt) {
						skirt = true;
						owner = _unified.Balls.GetElementAsRef(d.Owner).Id;
					} else ring = true;
				}
				if (!ring && jet.Active) jet.FreeRing(h, gravity, ref stopCache);
				if (!skirt && math.lengthsq(jet.Tilt) > 0) jet.FreeTilt(h);
				jet.Switch(ref state, id, owner, bumper.IsSwitchWiredToCoil);
			}
		}

		private void AdvanceHinges(ref PhysicsState state, float dt)
		{
			var g = (double3)state.Env.Gravity * (Speed / 0.01);
			for (var i = 0; i < _unified.Gates.Length; i++) {
				var gateEntry = _unified.Gates[i];
				ref var gateState = ref state.GateStates.GetValueByEntryIndex(gateEntry.y);
				if (gateState.Hinge.Ready && !gateState.Movement.IsLifting && !gateState.Movement.ForcedMove) {
					ref var m = ref gateState.Movement;
					gateState.Hinge.Advance(ref state, gateEntry.x, ref m.Angle, ref m.AngleSpeed,
						gateState.Static.TwoWay ? -gateState.Static.AngleMax : gateState.Static.AngleMin,
						gateState.Static.AngleMax, dt, g, gateState.Static.TwoWay);
				} else {
					GateDisplacementPhysics.UpdateDisplacement(gateEntry.x, ref gateState.Movement, in gateState.Static,
						dt, ref state.EventQueue);
				}
			}
			for (var i = 0; i < _unified.Spinners.Length; i++) {
				var spinnerEntry = _unified.Spinners[i];
				ref var spinnerState = ref state.SpinnerStates.GetValueByEntryIndex(spinnerEntry.y);
				if (spinnerState.Hinge.Ready) {
					ref var m = ref spinnerState.Movement;
					spinnerState.Hinge.Advance(ref state, spinnerEntry.x, ref m.Angle, ref m.AngleSpeed,
						spinnerState.Static.AngleMin, spinnerState.Static.AngleMax, dt, g);
				} else {
					SpinnerDisplacementPhysics.UpdateDisplacement(spinnerEntry.x, ref spinnerState.Movement, in spinnerState.Static,
						dt, ref state.EventQueue);
				}
			}
		}

		private void CollectHinge(ref PhysicsState state, ref NativeColliders colliders, in BallState ball,
			int index, int id, int item, bool spinner, ref float dt, bool recoverySweep)
		{
			using var marker = PerfMarkerUnifiedHingeCollect.Auto();
			Counters.CountHitTest(spinner ? ColliderType.Spinner : ColliderType.Gate);
			ref var line = ref (spinner ? ref colliders.Spinner(id).LineSeg0 : ref colliders.Gate(id).LineSeg0);
			float angle, rate, min, max;
			var forced = false;
			if (spinner) {
				ref var part = ref state.SpinnerStates.GetValueByRef(item);
				angle = part.Movement.Angle;
				rate = part.Movement.AngleSpeed;
				min = part.Static.AngleMin;
				max = part.Static.AngleMax;
				CollectHingeSides(ref part.Hinge, in line, in ball, index, id, item, true, angle, rate, min, max, false, recoverySweep, ref dt);
			} else {
				ref var part = ref state.GateStates.GetValueByRef(item);
				angle = part.Movement.Angle;
				rate = part.Movement.AngleSpeed;
				min = part.Static.TwoWay ? -part.Static.AngleMax : part.Static.AngleMin;
				max = part.Static.AngleMax;
				forced = part.Movement.ForcedMove || part.Movement.IsLifting;
				CollectHingeSides(ref part.Hinge, in line, in ball, index, id, item, false, angle, rate, min, max, forced, recoverySweep, ref dt);
			}
		}

		private void CollectHingeSides(ref UnifiedHinge hinge, in LineCollider line, in BallState ball,
			int index, int id, int item, bool spinner, float angle, float rate, float min, float max, bool forced, bool recoverySweep, ref float dt)
		{
			if (!hinge.Ready) {
				var axis = line.V2 - line.V1;
				var width = math.length(axis);
				if (width < 0.001f) return;
				// The stock one-way blocking line runs from V2 to V1.
				if (!spinner) axis = -axis;
				hinge.Build(spinner, new float3(axis / width, 0), width * Length, (line.ZHigh - line.ZLow) * Length);
			}
			if (rate != 0) dt = math.min(dt, 0.02f / math.abs(rate));
			hinge.PrepareSample(in line, angle, ball.Position, out var pivot, out var delta, out var down, out var uv);
			var hingeAxis = hinge.Axis;
			// The W can touch both sides of one ball simultaneously.
			for (var side = spinner ? 1 : -1; side <= 1; side += 2) {
				hinge.SamplePrepared(delta, down, uv, ball.Radius, side, out var gap, out var normal);
				var lever = math.cross(hingeAxis, delta - ball.Radius * normal);
				var speed = -math.dot(ball.Velocity - rate * lever, normal);
				if (!Near(gap, speed, ref dt)) continue;
				if (math.abs(speed) > 0.25f || gap < -0.03f) dt = math.min(dt, 0.0025f);
				if (recoverySweep) continue;
				var torque = -math.dot(lever, normal);
				var blocked = min == max ? !spinner : (angle <= min && torque < 0 && rate <= 0 || angle >= max && torque > 0 && rate >= 0);
				if (_unified.HingeLawRadius != ball.Radius) {
					_unified.HingeLawRadius = ball.Radius;
					_unified.HingeLaw = UnifiedContactLaw.Hinge(ball.Radius * Length);
				}
				var c = new UnifiedContact {
					A = index, B = -1, BallId = ball.Id, ColliderId = id, ItemId = item, Hinge = true, Spinner = spinner,
					Normal = normal, Axis = hingeAxis, Lever = (double3)lever * Length,
					StartOmega = rate * 100.0, Depth = -gap * Length, IncomingSpeed = speed,
					InverseDriveMass = blocked || forced ? 0 : 1 / hinge.Inertia,
					Law = _unified.HingeLaw
				};
				if (forced) c.SurfaceVelocity = (double3)lever * (rate * Speed);
				AddContact(ref c);
			}
		}

		// Both tines share a carriage. Use the nominal 25 U ball to locate
		// the fork in the cradle, independent of the incoming ball's size.
		private void CollectFork(ref PhysicsState state, ref NativeColliders colliders, in BallState ball,
			int index, int id, int itemId, ref float dt, bool recoverySweep)
		{
			var face = colliders.Plunger(id).LineSegEnd;
			var transform = colliders.IsTransformed(id) ? float4x4.identity : state.GetNonTransformableColliderMatrix(id, ref colliders);
			var axis = math.normalizesafe(math.rotate(transform, new float3(0, 1, 0)));
			var speed = state.GetPlungerState(id, ref colliders).Movement.Speed;
			var centre = new float3(0.5f * (face.V1.x + face.V2.x), face.V1.y - 25, face.ZLow + 25);
			const float radius = (float)(0.001 / Length);
			const float x = 10 * radius;
			const float z = 18 * radius - 25;
			var y = math.sqrt(25 * 25 - x * x - z * z);
			for (var side = -1; side <= 1; side += 2) {
				var p = centre + new float3(side * x, y, z) * (1 + radius / 25);
				var offset = ball.Position - math.transform(transform, p);
				var normal = math.normalizesafe(offset, -axis);
				var contact = new UnifiedContact {
					A = index, B = -1, BallId = ball.Id, ColliderId = id, ItemId = itemId, Kinematic = colliders.IsKinematic,
					Normal = normal, Rod = true, Axis = axis, StartLinearSpeed = speed * Speed,
					Depth = (ball.Radius + radius - math.length(offset)) * Length,
					IncomingSpeed = -math.dot(ball.Velocity - speed * axis, normal)
				};
				if (!Near(ref contact, ItemType.Primitive, ref dt) || recoverySweep) continue;
				contact.Law = UnifiedContactLaw.Fork(Length * ball.Radius * radius / (ball.Radius + radius));
				AddContact(ref contact);
			}
		}

		private void AddPair(in UnifiedWorkspace.BallSweep ball, in UnifiedWorkspace.BallSweep other, int i, int j, ref float dt, ref bool overlap)
		{
			var delta = ball.Pos - other.Pos;
			var velocity = ball.Vel - other.Vel;
			var sumR = ball.Radius + other.Radius;
			if (math.any(math.abs(delta) > sumR + 0.001f + math.abs(velocity) * dt)) return;
			var distance = math.length(delta);
			var normal = distance > 1e-6f ? delta / distance : new float3(1, 0, 0);
			var contact = new UnifiedContact {
				A = i, B = j, BallId = ball.Id, OtherId = other.Id, ColliderId = -1,
				Normal = normal, Depth = (sumR - distance) * Length,
				IncomingSpeed = -math.dot(velocity, normal),
			};
			if (!Near(ref contact, ItemType.Ball, ref dt)) return;
			if (!PrepareContact(ref contact, out var carriedLaw)) return;
			if (!carriedLaw) {
				var radius = ball.Radius * other.Radius / sumR;
				contact.Law = UnifiedContactLaw.Create(ItemType.Ball, radius * Length);
			}
			CommitContact(ref contact);
			if (!contact.Continuing && contact.GeometricDepth > 1e-6) overlap = true;
		}

		// Free flight goes to first touch. A fast contact needs shorter intervals
		// than sustained support. Limit the shortest interval to 5 microseconds.
		private static bool Near(float gap, float speed, ref float dt)
		{
			if (gap <= 0.001f) return true;
			if (speed > 0 && gap <= speed * dt) dt = math.min(dt, math.max(0.0005f, gap / speed));
			return false;
		}

		private bool Near(ref UnifiedContact contact, ItemType type, ref float dt)
		{
			var gap = (float)(-contact.Depth / Length);
			var speed = (float)contact.IncomingSpeed;
			if (!Near(gap, speed, ref dt)) return false;
			if (contact.Blade) {
				dt = math.min(dt, 0.05f);
				return true;
			}
			var soft = type == ItemType.Flipper || type == ItemType.Rubber || type == ItemType.Plunger;
			if (math.abs(speed) > 0.25f || gap < -0.03f && !(soft && gap >= -0.25f && math.abs(speed) <= 0.002f && Settled(in contact))) {
				dt = math.min(dt, soft ? 0.01f : type == ItemType.Ball ? 0.00075f : 0.0025f);
			}
			return true;
		}

		private void IndexPrevious(ref NativeList<UnifiedBall> bodies)
		{
			var prev = _unified.Previous;
			var p = 0;
			for (var i = 0; i < bodies.Length; i++) {
				ref var b = ref bodies.GetElementAsRef(i);
				while (p < prev.Length && prev.GetElementAsRef(p).BallId < b.Id) p++;
				var start = p;
				while (p < prev.Length && prev.GetElementAsRef(p).BallId == b.Id) p++;
				b.PrevStart = start;
				b.PrevEnd = p;
			}
		}

		// A single low speed can also mean the turning point of an impact.
		// Require quiet, loaded support in the preceding accepted step too.
		private bool Settled(in UnifiedContact contact)
		{
			ref var body = ref _unified.Balls.GetElementAsRef(contact.A);
			for (var i = body.PrevStart; i < body.PrevEnd; i++) {
				ref var last = ref _unified.Previous.GetElementAsRef(i);
				if (last.ColliderId == contact.ColliderId && last.Kinematic == contact.Kinematic
					&& last.LoadImpulse > 0 && math.abs(last.IncomingSpeed) <= 0.002 && math.dot(last.Normal, contact.Normal) > 0.9999) return true;
			}
			return false;
		}

		private bool PrepareContact(ref UnifiedContact c, out bool carriedLaw)
		{
			carriedLaw = false;
			// Do not count the common edge of adjacent mesh triangles twice.
			for (var j = _unified.Current.Length - 1; j >= 0; j--) {
				ref var other = ref _unified.Current.GetElementAsRef(j);
				if (other.A != c.A) break;
				if (other.B == c.B && other.Plate == c.Plate && other.Ring == c.Ring && other.Skirt == c.Skirt && other.ItemId == c.ItemId && other.Kinematic == c.Kinematic && c.SlingIndex == other.SlingIndex
					&& (c.MeshGradient == 0 || other.MeshGradient == 0) && math.dot(c.Normal, other.Normal) > 0.9999 && math.abs(c.Depth - other.Depth) < 1e-5) return false;
			}
			ref var body = ref _unified.Balls.GetElementAsRef(c.A);
			var match = -1;
			var alignment = 0.95;
			for (var j = body.PrevStart; j < body.PrevEnd; j++) {
				ref var last = ref _unified.Previous.GetElementAsRef(j);
				if (last.OtherId != c.OtherId || last.ItemId != c.ItemId
					|| last.Plate != c.Plate || last.Ring != c.Ring || last.Skirt != c.Skirt || last.Kinematic != c.Kinematic || last.SlingIndex != c.SlingIndex || last.Used) continue;
				var dot = math.dot(last.Normal, c.Normal);
				if (dot <= alignment) continue;
				match = j;
				if (last.ColliderId == c.ColliderId) break;
				alignment = dot;
			}
			if (match >= 0) {
				ref var previous = ref _unified.Previous.GetElementAsRef(match);
				carriedLaw = c.Carry(in previous);
				previous.Used = true;
			}
			c.SetOrigin(match >= 0);
			if (c.BandIndex > 0) {
				ref var band = ref _unified.Newton.Bands.GetElementAsRef(c.BandIndex - 1);
				var r = body.Radius;
				c.Law = UnifiedContactLaw.Ring(r, band.Radius - r);
				var old = match >= 0 && c.Continuing ? _unified.Previous.GetElementAsRef(match).BandIndex : 0;
				band.PreviousIndex = old;
			}
			return true;
		}

		private void CommitContact(ref UnifiedContact c)
		{
			c.Drive = -1;
			if (c.Rotating || c.Linear || c.Skirt || c.SlingIndex > 0) _unified.HasDrives = true;
			_unified.Current.Add(c);
		}

		private void AddContact(ref UnifiedContact c)
		{
			if (PrepareContact(ref c, out _)) CommitContact(ref c);
		}

		// Predict the drive rates on copies. The real coils, switches and
		// positions advance once, after the group has accepted the interval.
		private void PrepareDrives(ref PhysicsState state, double h)
		{
			var drives = _unified.Newton.Drives;
			drives.Clear();
			if (!_unified.HasDrives) return;
			for (var i = 0; i < _unified.Current.Length; i++) {
				ref var c = ref _unified.Current.GetElementAsRef(i);
				c.Drive = -1;
				if (!(c.Rotating || c.Linear || c.Skirt || c.SlingIndex > 0)) continue;
				if (c.InverseDriveMass == 0 && !c.Rod && !c.Blade) continue;
				for (var j = 0; j < drives.Length; j++) {
					ref var existing = ref drives.GetElementAsRef(j);
					if (existing.ItemId == c.ItemId && existing.Skirt == c.Skirt && existing.SlingIndex == c.SlingIndex) {
						c.Drive = j;
						break;
					}
				}
				if (c.Drive >= 0) continue;
				c.Drive = drives.Length;
				drives.ResizeUninitialized(c.Drive + 1);
				ref var d = ref drives.GetElementAsRef(c.Drive);
				d = default;
				d.ItemId = c.ItemId;
				d.SlingIndex = c.SlingIndex;
				d.Owner = c.A;
				d.Offset = -1;
				d.Start = c.Rotating ? c.StartOmega : c.StartLinearSpeed;
				d.Reach = 1;
				if (c.Blade) {
					ref var blade = ref state.HitTargetStates.GetValueByRef(c.ItemId).Blade;
					d.Kind = DriveKind.Blade;
					d.Mass = Mass; // Newton row scaling only. The blade has no inertia.
					d.Angle = blade.Position;
					d.Free = 2 * blade.Rate;
				} else if (c.Cap) {
					ref var cap = ref state.TriggerStates.GetValueByRef(c.ItemId).Cap;
					d.Kind = DriveKind.Cap;
					d.Angle = cap.Sink;
					d.Mass = cap.BodyMass;
					d.Free = d.Start;
					d.Gravity.z = state.Env.Gravity.z * (Speed / 0.01);
				} else if (c.Disc) {
					d.Kind = DriveKind.Disc;
					d.Model.Disc = state.TurntableStates.GetValueByRef(c.ItemId).Disc;
					d.Mass = d.Model.Disc.Inertia;
					d.Free = d.Start;
					d.Reach = d.Model.Disc.Radius;
				} else if (c.Ring || c.Skirt) {
					d.Kind = DriveKind.Jet;
					d.Model.Jet = state.BumperStates.GetValueByRef(c.ItemId).Jet;
					d.Skirt = c.Skirt;
					d.Mass = c.Skirt ? UnifiedBumper.TiltWeight : UnifiedBumper.RingMass;
					d.Reach = c.Skirt ? 0.04489 : 1;
					d.Free = d.Start;
					d.Gravity.z = state.Env.Gravity.z * (Speed / 0.01);
				} else if (c.Hinge) {
					d.Kind = DriveKind.Hinge;
					if (c.Wire) {
						ref var part = ref _unified.Wires.GetValueByRef(c.ItemId);
						d.Model.Hinge = part.Hinge;
						d.Angle = part.Angle;
					} else if (c.Spinner) {
						ref var part = ref state.SpinnerStates.GetValueByRef(c.ItemId);
						d.Model.Hinge = part.Hinge;
						d.Angle = part.Movement.Angle;
					} else {
						ref var part = ref state.GateStates.GetValueByRef(c.ItemId);
						d.Model.Hinge = part.Hinge;
						d.Angle = part.Movement.Angle;
					}
					d.Free = d.Start;
					d.Mass = d.Model.Hinge.Inertia;
					d.Reach = math.max(0.001, math.length(c.Lever));
					d.Gravity = (double3)state.Env.Gravity * (Speed / 0.01);
				} else if (c.Bat) {
					d.Kind = DriveKind.Bat;
					var bat = state.FlipperStates.GetValueByRef(c.ItemId);
					for (var k = 0; k < _unified.Flippers.Length; k++) {
						ref var model = ref _unified.Flippers.GetElementAsRef(k);
						if (model.Id != c.ItemId) continue;
						d.BatIndex = k;
						d.Model.BatPrediction = model;
						d.Model.BatPrediction.Begin(in bat);
						d.Mass = 1 / d.Model.BatPrediction.InverseInertia;
						d.Start = d.Free = d.Model.BatPrediction.WorldRate;
						d.Reach = math.max(0.001, bat.Static.FlipperRadius * Length);
						break;
					}
				} else if (c.Rod) {
					var rod = state.PlungerStates.GetValueByRef(c.ItemId);
					d.Kind = DriveKind.Rod;
					d.Model.Rod = new UnifiedPlunger.Step(in rod, state.Env.Gravity, _unified.Drives.LauncherEnergy,
						in _unified.PlungerBore);
					d.Mass = d.Model.Rod.Mass;
					d.Free = d.Start;
				} else {
					d.Kind = DriveKind.Plate;
					d.Model.PlatePrediction = _unified.Slings[c.SlingIndex - 1];
					d.Mass = d.Model.PlatePrediction.Inertia;
					d.Reach = UnifiedSling.Arm;
					d.Start = d.Free = d.Model.PlatePrediction.Rate;
				}
			}
		}

		private bool Predicted(int itemId, int sling)
		{
			var drives = _unified.Newton.Drives;
			for (var i = 0; i < drives.Length; i++) {
				ref var d = ref drives.GetElementAsRef(i);
				if (d.SlingIndex == sling && (sling != 0 || d.ItemId == itemId)) return true;
			}
			return false;
		}

		private void CommitDrives(ref PhysicsState state, double h)
		{
			var drives = _unified.Newton.Drives;
			for (var i = 0; i < _unified.LoadedBlades.Length; i++) {
				var item = _unified.LoadedBlades[i];
				if (Predicted(item, 0)) continue;
				ref var blade = ref state.HitTargetStates.GetValueByRef(item).Blade;
				blade.Position = blade.Rate = 0;
			}
			_unified.LoadedBlades.Clear();
			for (var i = 0; i < drives.Length; i++) {
				ref var d = ref drives.GetElementAsRef(i);
				if (d.Blade) {
					state.HitTargetStates.GetValueByRef(d.ItemId).Blade.Accept(d.End, h);
					_unified.LoadedBlades.Add(d.ItemId);
				} else if (d.Cap) {
					ref var cap = ref state.TriggerStates.GetValueByRef(d.ItemId).Cap;
					cap.Accept(in d, _unified.Balls[d.Owner].Id);
					if (!cap.Moving) {
						cap.Moving = true;
						_unified.MovingCaps.Add(d.ItemId);
					}
				} else if (d.Kind == DriveKind.Disc) {
					UnifiedDisc.Accept(ref state.TurntableStates.GetValueByRef(d.ItemId), d.End, in d.Bearing, h);
				} else if (d.Kind == DriveKind.Jet) {
					ref var jet = ref state.BumperStates.GetValueByRef(d.ItemId).Jet;
					if (d.Skirt) jet.AcceptTilt(new double2(d.End, d.TiltY), h);
					else jet.AcceptRing(d.End, d.Current, h, d.Gravity.z);
					if (!HasMovingJet(d.ItemId) && state.BumperStates.TryGetEntryIndex(d.ItemId, out var entry))
						_unified.MovingJets.Add(new int2(d.ItemId, entry));
				} else if (d.Kind == DriveKind.Hinge) {
					if (d.Model.Hinge.SwitchWire) {
						if (_unified.Wires.TryGetEntryIndex(d.ItemId, out var wireEntry)) {
							ref var wire = ref _unified.Wires.GetValueByEntryIndex(wireEntry);
							wire.Hinge.Accept(in d);
							wire.Press(_unified.Balls[d.Owner].Id);
							if (!wire.Moving) {
								wire.Moving = true;
								_unified.MovingWires.Add(new int2(d.ItemId, wireEntry));
							}
						}
					} else if (d.Model.Hinge.Spinner) state.SpinnerStates.GetValueByRef(d.ItemId).Hinge.Accept(in d);
					else state.GateStates.GetValueByRef(d.ItemId).Hinge.Accept(in d);
				} else if (d.Bat) {
					d.Model.BatPrediction.Accept(in d.BatTrial, ref state);
					_unified.Flippers[d.BatIndex] = d.Model.BatPrediction;
				} else if (d.SlingIndex > 0) {
					d.Model.PlatePrediction.Accept(in d.PlateTrial, h);
					_unified.Slings[d.SlingIndex - 1] = d.Model.PlatePrediction;
				} else {
					ref var movement = ref state.PlungerStates.GetValueByRef(d.ItemId).Movement;
					movement.StartSpeed = movement.Speed;
					movement.Bore = d.Model.Rod.Accepted;
					movement.Speed = (float)(d.End / Speed);
				}
			}
		}

		private void AdvanceBalls(ref PhysicsState state, float dt)
		{
			for (var i = 0; i < _unified.Balls.Length; i++) {
				ref var body = ref _unified.Balls.GetElementAsRef(i);
				if (body.InvMass == 0) continue;
				ref var ball = ref state.Balls.GetValueByEntryIndex(body.Entry);
				// Recovery applies an impulse at the start of the step. Keep
				// the unmodified incoming velocity for first-touch events.
				var start = body.NeedsProjection ? body.Velocity : body.StartVelocity;
				var ds = (float3)((start + body.Velocity) * (0.5 / Speed)) * dt;
				ball.Position += ds;
				ball.EventSqrDistance += math.lengthsq(ds);
				body.Rotation += (float3)((body.StartSpin + body.Spin) * (0.005 * dt));
				ball.Velocity = (float3)(body.Velocity / Speed);
				ball.AngularMomentum = (float3)(body.Spin * (ball.Inertia * 0.01));
			}
		}

		// A frame pose update can advance a supporting face into a resting
		// ball. Project that displacement before Newton can turn it into
		// elastic energy. Preserve the compression from the actual impact.
		private bool PreparePlacement(bool recheck)
		{
			var needed = false;
			for (var i = 0; i < _unified.Current.Length; i++) {
				ref var c = ref _unified.Current.GetElementAsRef(i);
				if (c.Kinematic) {
					c.PlacementDepth = c.GeometricDepth - c.KinematicEndDepth;
				} else if (c.B >= 0) {
					c.PlacementDepth = c.Continuing ? 0 : c.GeometricDepth;
					if (recheck && c.PlacementDepth > 1e-6) RedirectBlockedPlacement(ref c);
				} else if (recheck && !c.Continuing) {
					// A displacement can reach a wall outside the first search.
					// Undo only the penetration introduced by that displacement.
					var into = -math.dot(c.Normal, _unified.ProjectionShifts[c.A]);
					c.PlacementDepth = math.min(c.GeometricDepth, math.max(0, into));
				}
				needed |= c.PlacementDepth > 1e-6;
			}
			return needed;
		}

		private void PublishContacts(ref PhysicsState state, double h)
		{
			using var _ = PerfMarkerUnifiedPublish.Auto();
			for (var i = 0; i < _unified.Current.Length; i++) {
				ref var c = ref _unified.Current.GetElementAsRef(i);
				ref var body = ref _unified.Balls.GetElementAsRef(c.A);
				if (c.Kinematic) {
					var displacement = body.NeedsProjection
						? _unified.ProjectionShifts[c.A] + h * body.Velocity
						: h * 0.5 * (body.StartVelocity + body.Velocity);
					c.KinematicEndDepth = math.max(0, c.GeometricDepth - math.dot(displacement - h * c.SurfaceVelocity, c.Normal));
				}
				if (c.LoadImpulse <= 0) continue;
				Counters.Contacts++;
				ref var ball = ref state.Balls.GetValueByEntryIndex(body.Entry);
				var normal = (float3)c.Normal;
				var incoming = (float3)(body.StartVelocity / Speed);
				var speed = (float)c.IncomingSpeed;
				if (c.B >= 0) {
					if (!c.Continuing && speed > 0.25f) {
						state.EventQueue.Enqueue(new EventData(new BallImpact {
							Kind = BallImpactKind.BallCollision, BallId = ball.Id, OtherBallId = c.OtherId, TimeMsec = state.Env.TimeMsec,
							Position = ball.Position, Normal = normal, IncomingVelocity = incoming, Velocity = ball.Velocity, Speed = speed
						}));
					}
					continue;
				}
				if (c.ColliderId <= -2) {
					// Air-core housing and stop contacts have no mesh header.
					if ((c.ColliderId == -3 || c.ColliderId == -4) && !c.Continuing
						&& state.MagnetStates.GetValueByRef(c.ItemId).FireImpactEvents) {
						var coil = new ColliderHeader { ItemId = c.ItemId, FireImpactEvents = true };
						PhysicsStaticCollision.QueueImpact(in coil, in ball, incoming, normal, ball.Position, speed, ref state);
					}
					continue;
				}
				if (c.Disc) {
					MagnetPhysics.ReleaseOwnedAttachmentForUnsupportedInteraction(ref state, ref ball, c.ItemId);
					// Flush and raised discs both support the ball on the rotating
					// face. Keep the backing mesh only for collision events.
					if (state.Rolling.IsCreated && state.Rolling.Balls.ContainsKey(ball.Id)
						&& RollingPhysics.IsSupport(normal, state.Env.Gravity, (float)(-c.Depth / Length), (float)-c.IncomingSpeed)) {
						ref var table = ref state.TurntableStates.GetValueByRef(c.ItemId);
						var velocity = ball.Velocity - (float3)((c.SurfaceVelocity + c.Lever * table.Disc.Rate) / Speed);
						// Explicit silence is an override, even though its surface ID is zero.
						var surface = table.RollingSurfaceId;
						if (!table.OverridesRollingSurface && c.ColliderId >= 0) {
							ref var backing = ref (c.Kinematic ? ref state.KinematicColliders : ref state.Colliders);
							surface = backing.GetHeader(c.ColliderId).RollingSurfaceId;
						}
						RollingPhysics.RecordSupport(ref _rollingCandidates, _unified.RollingOwners, ball.Id, c.ItemId,
							surface, velocity, normal, state.Env.Gravity, (float)(h * 100));
					}
					if (c.ColliderId < 0) continue;
				}
				ref var colliders = ref (c.Kinematic ? ref state.KinematicColliders : ref state.Colliders);
				ref var header = ref colliders.GetHeader(c.ColliderId);
				var hit = new CollisionEventData { HitNormal = normal, HitDistance = (float)(-c.Depth / Length), IsContact = true };
				hit.SetCollider(c.ColliderId, c.Kinematic);
				if (!c.Disc) _contacts.Add(new ContactBufferElement(c.BallId, hit) { FrictionVelocity = incoming });
				if (c.SlingIndex > 0 && !c.Plate) {
					// CycleBegin samples the last accepted position. Using the
					// start of this substep can delay the pulse by a full tick.
					ref var plate = ref _unified.Slings.GetElementAsRef(c.SlingIndex - 1);
					ref var band = ref _unified.Newton.Bands.GetElementAsRef(c.BandIndex - 1);
					var d = h * (0.5 * (body.StartVelocity + body.Velocity) - c.SurfaceVelocity);
					var compression = c.Depth - math.dot(d, c.Normal)
						+ band.Slice(band.Height + math.dot(d, band.Up)) - band.StartSlice;
					if (compression > plate.Compression) {
						plate.Compression = compression;
						plate.BallId = c.BallId;
					}
				}
				if (c.Cap || c.Continuing || speed <= 0) continue;
				if (c.SlingIndex > 0) {
					MagnetPhysics.ReleaseOwnedAttachmentForUnsupportedInteraction(ref state, ref ball, header.ItemId);
				} else if (header.ItemType == ItemType.Bumper) {
					// Only the stem switch generates hit and unhit events.
					if (c.Ring) MagnetPhysics.ReleaseOwnedAttachmentForUnsupportedInteraction(ref state, ref ball, header.ItemId);
				} else if (c.Hinge) {
					if (!c.Wire && !c.Spinner && c.InverseDriveMass > 0) Collider.FireHitEvent(ref ball, ref state.EventQueue, in header);
				} else if (c.Rod) {
					// Both tines can make first contact at once. Count a single
					// launch for the ball even though both impulses are solved.
					if (i > 0) {
						ref var last = ref _unified.Current.GetElementAsRef(i - 1);
						if (last.Rod && last.A == c.A && last.ItemId == c.ItemId && last.LoadImpulse > 0
							&& (last.Continuing || last.IncomingSpeed > 0)) continue;
					}
					MagnetPhysics.ReleaseOwnedAttachmentForUnsupportedInteraction(ref state, ref ball, header.ItemId);
					state.GetPlungerState(c.ColliderId, ref colliders).Movement.BallContactCount++;
				} else if (c.Bat) {
					MagnetPhysics.ReleaseOwnedAttachmentForUnsupportedInteraction(ref state, ref ball, header.ItemId);
					ref var bat = ref state.GetFlipperState(c.ColliderId, ref colliders);
					if (speed > 0.25f && state.Env.TimeMsec - bat.Movement.LastHitTime > 250) {
						state.EventQueue.Enqueue(c.BatBase
							? new EventData(EventId.HitEventsHit, header.ItemId, ball.Id, true)
							: new EventData(EventId.FlipperEventsCollide, header.ItemId, ball.Id, speed));
					}
					bat.Movement.LastHitTime = state.Env.TimeMsec;
				} else if (header.FireEvents && speed >= header.Threshold) {
					if (header.ItemType == ItemType.HitTarget) {
						if (!state.DropTargetStates.IsEmpty && state.DropTargetStates.TryGetEntryIndex(header.ItemId, out var dropEntry)) {
							ref var a = ref state.DropTargetStates.GetValueByEntryIndex(dropEntry).Animation;
							UnifiedDrop.Hit(ref a, header.ItemId, dropEntry, ref _unified.MovingDrops);
						} else if (!state.HitTargetStates.IsEmpty && state.HitTargetStates.TryGetEntryIndex(header.ItemId, out var hitEntry)) {
							state.HitTargetStates.GetValueByEntryIndex(hitEntry).Animation.HitEvent = true;
						}
					}
					Collider.FireHitEvent(ref ball, ref state.EventQueue, in header);
				}
				PhysicsStaticCollision.QueueImpact(in header, in ball, incoming, normal, ball.Position, speed, ref state);
			}
		}
	}
}
