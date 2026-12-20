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
		internal NativeList<UnifiedBall> Balls;
		internal UnifiedNewton Newton;
		internal NativeParallelHashMap<int, UnifiedBandGeometry> Bands;
		internal NativeList<UnifiedFlipper> Flippers;
		internal NativeList<UnifiedSling> Slings;
		internal NativeList<UnifiedContact> Current, Previous;

		internal UnifiedWorkspace(Allocator allocator)
		{
			Newton = new UnifiedNewton(allocator);
			Bands = new NativeParallelHashMap<int, UnifiedBandGeometry>(32, allocator);
			Balls = new NativeList<UnifiedBall>(16, allocator);
			Flippers = new NativeList<UnifiedFlipper>(4, allocator);
			Slings = new NativeList<UnifiedSling>(4, allocator);
			Current = new NativeList<UnifiedContact>(64, allocator);
			Previous = new NativeList<UnifiedContact>(64, allocator);
		}

		public void Dispose()
		{
			Newton.Dispose();
			if (Bands.IsCreated) Bands.Dispose();
			if (Balls.IsCreated) Balls.Dispose();
			if (Flippers.IsCreated) Flippers.Dispose();
			if (Slings.IsCreated) Slings.Dispose();
			if (Current.IsCreated) Current.Dispose();
			if (Previous.IsCreated) Previous.Dispose();
		}
	}

	public partial struct PhysicsCycle
	{
		private UnifiedWorkspace _unified;
		internal NativeParallelHashMap<int, UnifiedBandGeometry> Bands => _unified.Bands;
		internal int UnifiedFailures => _unified.Newton.Failed;
		internal int UnifiedRounds => _unified.Newton.Rounds;
		internal int UnifiedHalvings => _unified.Newton.Halvings;
		internal bool UseUnifiedPhysics => _unified.Balls.IsCreated;

		// Like PhysicsEngine::UnifiedCycle the contact path owns a full clock tick.
		// VPE devices which generate switch, capture or drive events keep their own
		// sweep. A shape is admitted to exactly one of the two candidate lists.
		private void SimulateUnified(ref PhysicsState state, ref NativeParallelHashSet<int> overlaps,
			ref NativeOctree<int> kinematicOctree, float duration, ulong timeUsec)
		{
			var remaining = duration;
			var staticCounts = PhysicsConstants.StaticCnts;
			var time = timeUsec * 1e-6;
			var bodies = _unified.Balls;
			var flippers = _unified.Flippers;
			var slings = _unified.Slings;
			var releasing = false;
			using (var rods = state.PlungerStates.GetEnumerator()) {
				while (rods.MoveNext()) releasing |= UnifiedPlunger.Released(in rods.Current.Value);
			}
			// VPE registers the flipper set once at startup. Avoid Count() on
			// the parallel hash map (it scans all thread-local free lists).
			if (flippers.Length == 0 && !state.FlipperStates.IsEmpty) {
				using var it = state.FlipperStates.GetEnumerator();
				while (it.MoveNext()) flippers.Add(new UnifiedFlipper(it.Current.Key, in it.Current.Value));
			}
			bodies.Clear();
			using (var it = state.Balls.GetEnumerator()) {
				while (it.MoveNext()) {
					ref var ball = ref it.Current.Value;
					// Gravity is integrated in the group. Magnet and cabinet deltas
					// have already been applied by their respective tick owners.
					var gravity = ball.IsFrozen || ball.ManualControl ? float3.zero : state.Env.Gravity;
					bodies.Add(new UnifiedBall(in ball, gravity));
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

			while (remaining > 0) {
				Counters.Iterations++;
				var dt = releasing ? math.min(0.02f, remaining) : remaining;
				for (var i = 0; i < slings.Length; i++) {
					if (slings.GetElementAsRef(i).Active) dt = math.min(dt, 0.02f);
				}
				var stop = -1f;
				ApplySpringHingeTime(ref dt, ref stop, ref state);
				_contacts.Clear();
				_unified.Current.Clear();
				for (var i = 0; i < bodies.Length; i++) {
					ref var body = ref bodies.GetElementAsRef(i);
					ref var ball = ref state.Balls.GetValueByRef(body.Id);
					if (ball.IsFrozen != (body.InvMass == 0)) {
						body = new UnifiedBall(in ball, ball.IsFrozen || ball.ManualControl ? float3.zero : state.Env.Gravity);
					}
					if (ball.IsFrozen) continue;
					body.StartVelocity = body.Velocity = (double3)ball.Velocity * Speed;
					body.StartSpin = body.Spin = (double3)ball.AngularMomentum * (100.0 / ball.Inertia);
					ball.CollisionEvent.ClearCollider(dt);
					PhysicsStaticBroadPhase.FindOverlaps(in state.Octree, in ball, ref overlaps, dt, ref Counters);
					CollectSurfaces(ref state, ref state.Colliders, ref overlaps, ref ball, i, ref dt);
					if (state.KinematicColliders.Length != 0) {
						PhysicsStaticBroadPhase.FindOverlaps(in kinematicOctree, in ball, ref overlaps, dt, ref Counters);
						PhysicsStaticBroadPhase.FindMovingKinematicOverlaps(ref state, in ball, ref overlaps, dt);
						CollectSurfaces(ref state, ref state.KinematicColliders, ref overlaps, ref ball, i, ref dt);
					}
					var sweepTime = dt;
					ApplyStaticTime(ref sweepTime, ref staticCounts, in ball);
					dt = math.min(sweepTime, dt);
					for (var j = 0; j < bodies.Length; j++) {
						ref var candidate = ref bodies.GetElementAsRef(j);
						if (i == j || j < i && candidate.InvMass > 0) continue;
						ref var other = ref state.Balls.GetValueByRef(candidate.Id);
						AddPair(in ball, in other, i, j, ref dt);
					}
				}
				ClampToMechanismStop(ref dt, stop);
				dt = math.min(remaining, dt);
				if (dt > 0 && !StepGroup(ref state, ref dt, releasing)) break;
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
				if (dt > 0) {
					PublishContacts(ref state);
					UpdateSlingSwitches(ref state);
					time += dt * 0.01;
					RollingPhysics.Observe(ref state, ref _contacts, ref _rollingCandidates, dt, time);
					var previous = _unified.Previous;
					_unified.Previous = _unified.Current;
					_unified.Current = previous;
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
			if (releasing) {
				using var rods = state.PlungerStates.GetEnumerator();
				while (rods.MoveNext()) {
					ref var rod = ref rods.Current.Value;
					if (UnifiedPlunger.Released(in rod)) rod.Movement.FireTimer--;
				}
			}
		}

		private bool StepGroup(ref PhysicsState state, ref float dt, bool releasing)
		{
			ref var solver = ref _unified.Newton;
			while (true) {
				PrepareDrives(ref state, dt * 0.01);
				if (solver.Solve(ref _unified.Balls, ref _unified.Current, dt * 0.01)) break;
				if (dt <= 1e-7f) {
					// No progress at the fork's 1 ns floor. Do not publish a
					// partially solved island, or move any body through a stop.
					solver.Failed++;
					_unified.Current.Clear();
					for (var i = 0; i < _unified.Previous.Length; i++) {
						_unified.Previous.GetElementAsRef(i).Used = false;
					}
					return false;
				}
				solver.Halvings++;
				dt = math.max(1e-7f, dt * 0.5f);
			}
			var flippers = _unified.Flippers;
			var slings = _unified.Slings;
			// Only a bat near a ball can shorten the table step. Advance
			// distant coils locally without repeating all broad-phase queries.
			var driveDt = math.min(dt, 0.02f);
			for (var i = 0; i < flippers.Length; i++) {
				ref var drive = ref flippers.GetElementAsRef(i);
				ref var bat = ref state.FlipperStates.GetValueByRef(drive.Id);
				if (!drive.Idle(in bat)) {
					var left = dt - driveDt;
					while (left > 1e-8f) {
						var slice = math.min(left, 0.02f);
						drive.Drive(ref bat, slice * 0.01);
						drive.Advance(ref state, slice);
						left -= slice;
					}
				}
				drive.Drive(ref bat, driveDt * 0.01);
			}
			if (releasing) {
				using var rods = state.PlungerStates.GetEnumerator();
				while (rods.MoveNext()) {
					ref var rod = ref rods.Current.Value;
					if (UnifiedPlunger.Released(in rod)) UnifiedPlunger.Drive(ref rod, state.Env.Gravity, dt * 0.01);
				}
			}
			for (var i = 0; i < slings.Length; i++) slings.GetElementAsRef(i).Drive(dt * 0.01);
			CommitDrives(ref state);
			SetMidpointRates(ref state);
			for (var i = 0; i < slings.Length; i++) slings.GetElementAsRef(i).Advance(dt * 0.01);
			for (var i = 0; i < flippers.Length; i++) flippers.GetElementAsRef(i).Advance(ref state, driveDt);
			AdvanceBodies(ref state, dt);
			FinishGroup(ref state);
			return true;
		}

		private int SlingIndex(int id, bool kinematic)
		{
			for (var i = 0; i < _unified.Slings.Length; i++) {
				ref var plate = ref _unified.Slings.GetElementAsRef(i);
				if (plate.ColliderId == id && plate.Kinematic == kinematic) return i;
			}
			_unified.Slings.Add(new UnifiedSling { ColliderId = id, Kinematic = kinematic });
			return _unified.Slings.Length - 1;
		}

		private void UpdateSlingSwitches(ref PhysicsState state)
		{
			for (var i = 0; i < _unified.Slings.Length; i++) {
				ref var plate = ref _unified.Slings.GetElementAsRef(i);
				ref var colliders = ref (plate.Kinematic ? ref state.KinematicColliders : ref state.Colliders);
				ref var header = ref colliders.GetHeader(plate.ColliderId);
				var disabled = state.GetSurfaceState(plate.ColliderId, ref colliders).Slingshot.IsDisabled;
				if (plate.Switch(plate.Compression, disabled) && header.FireEvents) {
					state.EventQueue.Enqueue(new EventData(EventId.SurfaceEventsSlingshot, header.ItemId, plate.BallId, true));
				}
				plate.Compression = 0;
			}
		}

		private void CollectSurfaces(ref PhysicsState state, ref NativeColliders colliders,
			ref NativeParallelHashSet<int> overlaps, ref BallState ball, int index, ref float dt)
		{
			// An extended plate can reach beyond the resting line's octree bounds.
			for (var i = 0; i < _unified.Slings.Length; i++) {
				ref var plate = ref _unified.Slings.GetElementAsRef(i);
				if (plate.Kinematic == colliders.IsKinematic && plate.Active) overlaps.Add(plate.ColliderId);
			}
			PhysicsStaticNarrowPhase.SortCandidates(ref colliders, ref overlaps, ref _sortedColliders, ref state);
			var deviceCount = 0;
			for (var i = 0; i < _sortedColliders.Length; i++) {
				var id = _sortedColliders[i];
				ref var header = ref colliders.GetHeader(id);
				if (header.ItemType == ItemType.HitTarget && state.IsInactiveDropTarget(ref colliders, id)) continue;
				var rod = header.Type == ColliderType.Plunger && UnifiedPlunger.Released(in state.GetPlungerState(id, ref colliders));
				if (!rod && !UnifiedGeometry.Owns(in header)) {
					_sortedColliders[deviceCount++] = id;
					continue;
				}
				Counters.CountHitTest(header.Type);
				var sample = new UnifiedGeometry();
				var band = default(UnifiedBand);
				if (header.ItemType == ItemType.Rubber && !colliders.IsKinematic && _unified.Bands.TryGetValue(id, out var guide)) {
					var previous = float3.zero;
					for (var j = 0; j < _unified.Previous.Length; j++) {
						ref var last = ref _unified.Previous.GetElementAsRef(j);
						if (last.BallId == ball.Id && last.ColliderId == id && last.Band.Span > 0 && last.LoadImpulse > 0) {
							previous = (float3)last.Normal;
							break;
						}
					}
					if (!guide.Sample(in ball, previous, ref sample, out band)) continue;
				} else if (!sample.Sample(ref colliders, id, ref state, in ball, dt)) continue;
				var contact = new UnifiedContact {
					A = index, B = -1, BallId = ball.Id, ColliderId = id, ItemId = header.ItemId,
					Kinematic = colliders.IsKinematic, Normal = sample.Normal, Bat = sample.Bat,
					Depth = -sample.Gap * Length, Band = band,
				};
				var point = ball.Position - ball.Radius * sample.Normal;
				var velocity = ball.Velocity;
				if (colliders.IsKinematic) {
					var surface = state.GetKinematicVelocityAt(header.ItemId, point);
					velocity -= surface;
					contact.SurfaceVelocity = (double3)surface * Speed;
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
					if (bat.Solenoid.Value || bat.Movement.AngleSpeed != 0 || bat.Movement.Angle != bat.Static.AngleStart) {
						dt = math.min(dt, 0.02f);
					}
					var lever = math.cross(sample.Axis, point - sample.Pivot);
					contact.Lever = (double3)lever * Length;
					contact.Axis = sample.Axis;
					velocity -= lever * bat.Movement.AngleSpeed;
					contact.StartOmega = bat.Movement.AngleSpeed * 100.0;
					var torque = -math.dot(lever, sample.Normal) * (bat.Static.AngleEnd - bat.Static.AngleStart);
					var blocked = torque < 0 && bat.Movement.Angle == bat.Static.AngleStart
						|| torque > 0 && bat.Movement.Angle == bat.Static.AngleEnd;
					if (!blocked) {
						for (var j = 0; j < _unified.Flippers.Length; j++) {
							ref var drive = ref _unified.Flippers.GetElementAsRef(j);
							if (drive.Id == header.ItemId) contact.InverseDriveMass = drive.InverseInertia;
						}
					}
				}
				contact.IncomingSpeed = -math.dot(velocity, sample.Normal);
				var type = sample.BatTop ? ItemType.Primitive : sample.Bat ? ItemType.Flipper : header.ItemType;
				if (type == ItemType.Playfield && header.Type == ColliderType.Line) type = ItemType.Table;
				if (header.Type == ColliderType.LineSlingShot) {
					var slot = SlingIndex(id, colliders.IsKinematic);
					ref var plate = ref _unified.Slings.GetElementAsRef(slot);
					contact.SlingIndex = slot + 1;
					contact.StartLinearSpeed = plate.Velocity;
					contact.BandWeight = sample.BandWeight;
					ref var line = ref colliders.LineSlingShot(id);
					contact.BandSpan = math.distance(line.V1, line.V2) * Length;
					contact.InverseDriveMass = plate.Position > 0 ? UnifiedSling.InverseMass : 0;
					var reach = plate.Position * sample.BandWeight - UnifiedSling.Gap;
					contact.Depth += math.max(0, reach);
					if (reach >= 0) contact.IncomingSpeed += plate.Velocity * sample.BandWeight / Speed;
					type = ItemType.Rubber;
					if (!Near(ref contact, type, ref dt)) continue;
					contact.Depth -= math.max(0, reach);
				} else if (!Near(ref contact, type, ref dt)) {
					continue;
				}
				contact.Law = UnifiedContactLaw.Create(type, sample.EffectiveRadius * Length,
					math.max(0, header.Material.Friction), header.Type == ColliderType.Plane && sample.Normal.z < -0.9f);
				AddContact(ref contact);
			}
			_sortedColliders.ResizeUninitialized(deviceCount);
			if (deviceCount > 0) {
				PhysicsStaticNarrowPhase.TestCandidates(ref colliders, ref ball, ref _sortedColliders, ref _contacts, ref state, ref Counters);
			}
		}

		private void AddPair(in BallState ball, in BallState other, int i, int j, ref float dt)
		{
			Counters.BallTests++;
			var delta = ball.Position - other.Position;
			var velocity = ball.Velocity - (other.IsFrozen ? float3.zero : other.Velocity);
			if (math.any(math.abs(delta) > ball.Radius + other.Radius + 0.001f + math.abs(velocity) * dt)) return;
			var distance = math.length(delta);
			var normal = distance > 1e-6f ? delta / distance : new float3(1, 0, 0);
			var contact = new UnifiedContact {
				A = i, B = j, BallId = ball.Id, OtherId = other.Id, ColliderId = -1,
				Normal = normal, Depth = (ball.Radius + other.Radius - distance) * Length,
				IncomingSpeed = -math.dot(velocity, normal),
			};
			if (!Near(ref contact, ItemType.Ball, ref dt)) return;
			var radius = ball.Radius * other.Radius / (ball.Radius + other.Radius);
			contact.Law = UnifiedContactLaw.Create(ItemType.Ball, radius * Length);
			AddContact(ref contact);
		}

		// Free flight goes to first touch. A fast contact needs shorter intervals
		// than sustained support. Limit the shortest interval to 5 microseconds.
		private static bool Near(ref UnifiedContact contact, ItemType type, ref float dt)
		{
			var gap = (float)(-contact.Depth / Length);
			var speed = (float)contact.IncomingSpeed;
			if (gap > 0.001f) {
				if (speed > 0 && gap <= speed * dt) {
					dt = math.min(dt, math.max(0.0005f, gap / speed));
				}
				return false;
			}
			if (math.abs(speed) > 0.25f || gap < -0.03f) {
				var soft = type == ItemType.Flipper || type == ItemType.Rubber || type == ItemType.Plunger;
				dt = math.min(dt, soft ? 0.01f : type == ItemType.Ball ? 0.00075f : 0.0025f);
			}
			return true;
		}

		private void AddContact(ref UnifiedContact c)
		{
			// Do not count the common edge of adjacent mesh triangles twice.
			for (var j = _unified.Current.Length - 1; j >= 0; j--) {
				ref var other = ref _unified.Current.GetElementAsRef(j);
				if (other.A != c.A) break;
				if (other.B == c.B && other.ItemId == c.ItemId && other.Kinematic == c.Kinematic && c.SlingIndex == other.SlingIndex
					&& math.dot(c.Normal, other.Normal) > 0.9999 && math.abs(c.Depth - other.Depth) < 1e-5) return;
			}
			var match = -1;
			var alignment = 0.95;
			for (var j = 0; j < _unified.Previous.Length; j++) {
				ref var last = ref _unified.Previous.GetElementAsRef(j);
				if (last.BallId != c.BallId || last.OtherId != c.OtherId || last.ItemId != c.ItemId
					|| last.Kinematic != c.Kinematic || last.SlingIndex != c.SlingIndex || last.Used) continue;
				var dot = math.dot(last.Normal, c.Normal);
				if (dot <= alignment) continue;
				match = j;
				if (last.ColliderId == c.ColliderId) break;
				alignment = dot;
			}
			if (match >= 0) {
				ref var previous = ref _unified.Previous.GetElementAsRef(match);
				c.Carry(in previous);
				previous.Used = true;
			}
			c.SetOrigin(match >= 0);
			if (c.Band.Span > 0) {
				var radius = _unified.Balls[c.A].Radius;
				c.Law = UnifiedContactLaw.Ring(radius, c.Band.Radius - radius);
				var old = match >= 0 && c.Continuing ? _unified.Previous[match].Band : default;
				c.Band.Begin(c.Depth, in c.Law, radius, in old);
			}
			_unified.Current.Add(c);
		}

		// Predict the drive rates on copies. The real coils, switches and
		// positions advance once, after the group has accepted the interval.
		private void PrepareDrives(ref PhysicsState state, double h)
		{
			var drives = _unified.Newton.Drives;
			drives.Clear();
			for (var i = 0; i < _unified.Current.Length; i++) {
				ref var c = ref _unified.Current.GetElementAsRef(i);
				c.Drive = -1;
				if (!(c.Bat || c.Rod || c.SlingIndex > 0)) continue;
				if (c.SlingIndex > 0) c.PlatePosition = _unified.Slings.GetElementAsRef(c.SlingIndex - 1).Position;
				if (c.InverseDriveMass == 0 && !c.Rod) continue;
				for (var j = 0; j < drives.Length; j++) {
					ref var existing = ref drives.GetElementAsRef(j);
					if (existing.ItemId == c.ItemId && existing.SlingIndex == c.SlingIndex) {
						c.Drive = j;
						break;
					}
				}
				if (c.Drive >= 0) continue;
				var d = new UnifiedDrive {
					ItemId = c.ItemId, SlingIndex = c.SlingIndex, Owner = c.A, Offset = -1, Bat = c.Bat,
					Start = c.Bat ? c.StartOmega : c.StartLinearSpeed, Reach = 1
				};
				if (c.Bat) {
					var bat = state.FlipperStates.GetValueByRef(c.ItemId);
					for (var k = 0; k < _unified.Flippers.Length; k++) {
						var model = _unified.Flippers[k];
						if (model.Id != c.ItemId) continue;
						model.Drive(ref bat, h);
						d.Mass = 1 / model.InverseInertia;
						d.Free = bat.Movement.AngleSpeed * 100.0;
						d.Reach = math.max(0.001, bat.Static.FlipperRadius * Length);
						break;
					}
				} else if (c.Rod) {
					var rod = state.PlungerStates.GetValueByRef(c.ItemId);
					d.Mass = UnifiedPlunger.Drive(ref rod, state.Env.Gravity, h);
					d.Free = rod.Movement.Speed * Speed;
				} else {
					var plate = _unified.Slings[c.SlingIndex - 1];
					plate.Drive(h);
					d.Mass = 1 / UnifiedSling.InverseMass;
					d.Free = plate.Velocity;
				}
				c.Drive = drives.Length;
				drives.Add(d);
			}
		}

		private void CommitDrives(ref PhysicsState state)
		{
			var drives = _unified.Newton.Drives;
			for (var i = 0; i < drives.Length; i++) {
				ref var d = ref drives.GetElementAsRef(i);
				if (d.Bat) {
					ref var bat = ref state.FlipperStates.GetValueByRef(d.ItemId);
					bat.Movement.AngleSpeed = (float)(d.End * 0.01);
					bat.Movement.AngularMomentum = bat.Movement.AngleSpeed * bat.Static.Inertia;
				} else if (d.SlingIndex > 0) {
					_unified.Slings.GetElementAsRef(d.SlingIndex - 1).Velocity = d.End;
				} else {
					state.PlungerStates.GetValueByRef(d.ItemId).Movement.Speed = (float)(d.End / Speed);
				}
			}
		}

		private void SetMidpointRates(ref PhysicsState state)
		{
			var bodies = _unified.Balls;
			// VPE displacement and orientation integration use midpoint velocities.
			for (var i = 0; i < bodies.Length; i++) {
				ref var body = ref bodies.GetElementAsRef(i);
				ref var ball = ref state.Balls.GetValueByRef(body.Id);
				if (ball.IsFrozen) continue;
				ball.Velocity = (float3)((body.StartVelocity + body.Velocity) * (0.5 / Speed));
				ball.AngularMomentum = (float3)((body.StartSpin + body.Spin) * (ball.Inertia * 0.005));
			}
		}

		private void FinishGroup(ref PhysicsState state)
		{
			for (var i = 0; i < _unified.Balls.Length; i++) {
				ref var body = ref _unified.Balls.GetElementAsRef(i);
				ref var ball = ref state.Balls.GetValueByRef(body.Id);
				if (ball.IsFrozen) continue;
				ball.Velocity = (float3)(body.Velocity / Speed);
				ball.AngularMomentum = (float3)(body.Spin * (ball.Inertia * 0.01));
			}
		}

		private void PublishContacts(ref PhysicsState state)
		{
			for (var i = 0; i < _unified.Current.Length; i++) {
				ref var c = ref _unified.Current.GetElementAsRef(i);
				if (c.LoadImpulse <= 0) continue;
				Counters.Contacts++;
				ref var ball = ref state.Balls.GetValueByRef(c.BallId);
				var normal = (float3)c.Normal;
				var incoming = (float3)(_unified.Balls[c.A].StartVelocity / Speed);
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
				ref var colliders = ref (c.Kinematic ? ref state.KinematicColliders : ref state.Colliders);
				ref var header = ref colliders.GetHeader(c.ColliderId);
				var hit = new CollisionEventData { HitNormal = normal, HitDistance = (float)(-c.Depth / Length), IsContact = true };
				hit.SetCollider(c.ColliderId, c.Kinematic);
				_contacts.Add(new ContactBufferElement(c.BallId, hit));
				if (c.SlingIndex > 0) {
					ref var plate = ref _unified.Slings.GetElementAsRef(c.SlingIndex - 1);
					if (c.Depth * c.BandWeight > plate.Compression) {
						plate.Compression = c.Depth * c.BandWeight;
						plate.BallId = c.BallId;
					}
				}
				if (c.Continuing || speed <= 0) continue;
				if (c.SlingIndex > 0) {
					MagnetPhysics.ReleaseOwnedAttachmentForUnsupportedInteraction(ref state, ref ball, header.ItemId);
				} else if (c.Rod) {
					MagnetPhysics.ReleaseOwnedAttachmentForUnsupportedInteraction(ref state, ref ball, header.ItemId);
					state.GetPlungerState(c.ColliderId, ref colliders).Movement.BallContactCount++;
				} else if (c.Bat) {
					MagnetPhysics.ReleaseOwnedAttachmentForUnsupportedInteraction(ref state, ref ball, header.ItemId);
					ref var bat = ref state.GetFlipperState(c.ColliderId, ref colliders);
					if (speed > 0.25f && state.Env.TimeMsec - bat.Movement.LastHitTime > 250) {
						state.EventQueue.Enqueue(new EventData(EventId.FlipperEventsCollide, header.ItemId, ball.Id, speed));
					}
					bat.Movement.LastHitTime = state.Env.TimeMsec;
				} else if (header.FireEvents && speed >= header.Threshold) {
					if (header.ItemType == ItemType.HitTarget) {
						if (state.HasDropTargetState(c.ColliderId, ref colliders)) {
							state.GetDropTargetState(c.ColliderId, ref colliders).Animation.HitEvent = true;
						} else if (state.HasHitTargetState(c.ColliderId, ref colliders)) {
							state.GetHitTargetState(c.ColliderId, ref colliders).Animation.HitEvent = true;
						}
					}
					Collider.FireHitEvent(ref ball, ref state.EventQueue, in header);
				}
				PhysicsStaticCollision.QueueImpact(in header, in ball, incoming, normal, ball.Position, speed, ref state);
			}
		}
	}
}
