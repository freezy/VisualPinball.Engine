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

using Unity.Collections;
using Unity.Mathematics;
using VisualPinball.Engine.Game;
using VisualPinball.Engine.VPT;
using VisualPinball.Unity.Collections;
using static VisualPinball.Unity.UnifiedContactLaw;

namespace VisualPinball.Unity
{
	internal struct UnifiedCup
	{
		internal const float Mm = (float)(0.001 / Length);
		internal const float Hole = 18.932f * Mm;
		private const float Stroke = 17 * Mm;
		internal const float Seat = 10.65f * Mm;
		internal bool Active;
		internal float3 Center;
		internal float2x2 Rotation;
		internal int Carried;
		private float3 _start, _launch;
		private float2 _direction;
		private float _angle, _end, _rate;

		internal UnifiedCup(float3 center, float orientation)
		{
			this = default;
			Active = true;
			Center = center;
			Rotation = float2x2.Rotate(math.radians(orientation));
		}

		internal struct FaceBounds
		{
			internal float3 Low, High;

			internal bool Near(float3 p, float radiusSq) => math.distancesq(p, math.clamp(p, Low, High)) <= radiusSq;
		}

		internal struct Face
		{
			private float3 _a, _b, _c, _ab, _ac;

			internal Face(float3 a, float3 b, float3 c, out FaceBounds bounds)
			{
				_a = a * Mm;
				_b = b * Mm;
				_c = c * Mm;
				_ab = _b - _a;
				_ac = _c - _a;
				bounds = new FaceBounds {
					Low = math.min(_a, math.min(_b, _c)),
					High = math.max(_a, math.max(_b, _c))
				};
			}

			// Closest feature of one sampled triangle, including the open lip
			// and slot edges. The caller merges coincident vertex contacts.
			internal float3 Closest(float3 p)
			{
				var d1 = math.dot(_ab, p - _a);
				var d2 = math.dot(_ac, p - _a);
				if (d1 <= 0 && d2 <= 0) return _a;
				var d3 = math.dot(_ab, p - _b);
				var d4 = math.dot(_ac, p - _b);
				if (d3 >= 0 && d4 <= d3) return _b;
				var vc = d1 * d4 - d3 * d2;
				if (vc <= 0 && d1 >= 0 && d3 <= 0) return _a + _ab * (d1 / (d1 - d3));
				var d5 = math.dot(_ab, p - _c);
				var d6 = math.dot(_ac, p - _c);
				if (d6 >= 0 && d5 <= d6) return _c;
				var vb = d5 * d2 - d1 * d6;
				if (vb <= 0 && d2 >= 0 && d6 <= 0) return _a + _ac * (d2 / (d2 - d6));
				var va = d3 * d6 - d5 * d4;
				if (va <= 0 && d4 >= d3 && d5 >= d6) return _b + (_c - _b) * ((d4 - d3) / (d4 - d3 + d5 - d6));
				return _a + (_ab * vb + _ac * vc) / (va + vb + vc);
			}
		}

		// A disabled cup has a solid floor. Re-seat a scripted or
		// pre-initialization capture when the physical hole is active.
		internal void Park(ref BallState ball, bool enabled)
		{
			ball.Position = Center + new float3(0, 0, ball.Radius - (enabled ? Seat : 0));
		}

		internal void Kick(ref BallState ball, float3 launch)
		{
			// A scripted second kick uses its direct launch velocity while
			// the arm is busy. The first ball still has to be released.
			if (Carried != 0) return;
			var speed = math.length(launch);
			var horizontal = math.length(launch.xy);
			if (horizontal < 1e-5f || speed < 1e-5f) return;
			Carried = ball.Id;
			_start = ball.Position;
			_launch = launch;
			_direction = launch.xy / horizontal;
			_end = math.atan2(horizontal, math.max(0, launch.z));
			_angle = 0;
			_rate = speed / Stroke;
			ball.IsFrozen = ball.OnCupArm = true;
			ball.AngularMomentum = default;
			ball.Velocity = new float3(0, 0, speed);
		}

		internal void Limit(ref float dt)
		{
			if (Carried != 0) dt = math.min(dt, math.min(_end - _angle, 0.025f) / _rate);
		}

		internal void Advance(ref PhysicsState state, ref KickerCollisionState collision, int item,
			ref NativeList<UnifiedBall> bodies, float dt)
		{
			var enabled = !state.DisabledCollisionItems.Contains(item);
			if (!enabled) {
				if (Carried != 0 && state.Balls.TryGetEntryIndex(Carried, out var carriedEntry)) {
					ref var lifting = ref state.Balls.GetValueByEntryIndex(carriedEntry);
					if (lifting.OnCupArm) {
						// The kick was already acknowledged. Finish it directly,
						// above the floor that now covers the hole.
						lifting.IsFrozen = lifting.OnCupArm = false;
						lifting.Position.z = math.max(lifting.Position.z, Center.z + lifting.Radius);
						lifting.Velocity = _launch;
					}
				}
				Carried = 0;
				// Explicitly created balls may be parked for a later scripted
				// kick even though the passive switch and hole are disabled.
				if (state.Balls.TryGetEntryIndex(collision.BallId, out var parked)) {
					ref var seated = ref state.Balls.GetValueByEntryIndex(parked);
					if (!seated.IsFrozen) {
						// Restore support without snapping a rolling ball back to
						// the centre or lowering a ball already above the floor.
						seated.Position.z = math.max(seated.Position.z, Center.z + seated.Radius);
						collision.BallId = 0;
					}
				} else {
					collision.BallId = 0;
				}
			}
			if (Carried != 0) {
				if (!state.Balls.TryGetEntryIndex(Carried, out var entry) || !state.Balls.GetValueByEntryIndex(entry).OnCupArm) {
					Carried = 0;
				} else {
					ref var held = ref state.Balls.GetValueByEntryIndex(entry);
					_angle = math.min(_angle + _rate * dt, _end);
					math.sincos(_angle, out var s, out var c);
					held.Position = _start + Stroke * new float3(_direction * (1 - c), s);
					held.Velocity = Stroke * _rate * new float3(_direction * s, c);
					if (_end - _angle < 1e-6f) {
						held.IsFrozen = held.OnCupArm = false;
						held.Velocity = _launch;
						Carried = 0;
					}
				}
			}
			const float holeSq = Hole * Hole;
			const float enterMargin = 10.15f * Mm;
			const float exitMargin = 7.15f * Mm;
			var hasItemBits = state.InsideOfs.TryGetBits(item, out var itemBits);
			for (var i = 0; i < bodies.Length; i++) {
				ref var ball = ref state.Balls.GetValueByEntryIndex(bodies[i].Entry);
				if (collision.BallId == ball.Id && ball.IsFrozen && !ball.OnCupArm) Park(ref ball, enabled);
				var delta = ball.Position - Center;
				if (!hasItemBits) {
					if (!enabled || !(delta.z >= 0 && delta.z <= ball.Radius - enterMargin && math.lengthsq(delta.xy) < holeSq)) continue;
					if (collision.HasBall || ball.IsFrozen) continue;
					state.InsideOfs.SetInsideOf(item, ball.Id);
					collision.BallId = collision.LastCapturedBallId = ball.Id;
					state.EventQueue.Enqueue(new EventData(EventId.HitEventsHit, item, ball.Id, true));
					hasItemBits = state.InsideOfs.TryGetBits(item, out itemBits);
					continue;
				}
				var was = state.InsideOfs.TryGetBitIndex(ball.Id, out var bit) && itemBits.IsSet(bit);
				var now = enabled && delta.z >= 0 && delta.z <= ball.Radius - (was ? exitMargin : enterMargin) &&
					math.lengthsq(delta.xy) < holeSq;
				if (was == now) continue;
				if (now) {
					if (collision.HasBall || ball.IsFrozen) continue;
					state.InsideOfs.SetInsideOf(item, ball.Id);
					collision.BallId = collision.LastCapturedBallId = ball.Id;
				} else {
					state.InsideOfs.SetOutsideOf(item, ball.Id);
					if (collision.BallId == ball.Id && !ball.IsFrozen) collision.BallId = 0;
				}
				state.EventQueue.Enqueue(new EventData(now ? EventId.HitEventsHit : EventId.HitEventsUnhit, item, ball.Id, true));
				hasItemBits = state.InsideOfs.TryGetBits(item, out itemBits);
			}
		}
	}

	public partial struct PhysicsCycle
	{
		internal bool InCupHole(ref PhysicsState state, float3 p)
		{
			var cups = _unified.Zones.Cups;
			var hasDisabled = !state.DisabledCollisionItems.IsEmpty;
			const float holeSq = UnifiedCup.Hole * UnifiedCup.Hole;
			for (var i = 0; i < cups.Length; i++) {
				var cup = cups[i];
				if (hasDisabled && state.DisabledCollisionItems.Contains(cup.Item)) continue;
				var delta = p - cup.Center;
				if (math.abs(delta.z) < 0.01f && math.lengthsq(delta.xy) < holeSq) return true;
			}
			return false;
		}

		internal int FindCupSweepSlot(float3 local, float reach)
		{
			var sweeps = _unified.Zones.CupSweeps;
			for (var s = 0; s < UnifiedZones.CupSweepSlots; s++) {
				var sw = sweeps[s];
				var reserve = sw.w - reach;
				if (reserve >= 0 && math.distancesq(local, sw.xyz) <= reserve * reserve) return s;
			}
			return -1;
		}

		internal void CollectCups(ref PhysicsState state, in BallState ball, int index, ref float dt)
		{
			var cups = _unified.Zones.Cups;
			var faces = _unified.Zones.Faces;
			var faceBounds = _unified.Zones.FaceBounds;
			var sweeps = _unified.Zones.CupSweeps;
			var counts = _unified.Zones.CupCandidateCounts;
			var candidates = _unified.Zones.CupCandidates;
			var faceCount = faces.Length;
			var hasDisabled = !state.DisabledCollisionItems.IsEmpty;
			var ballSpeed = math.length(ball.Velocity);
			var reachDt = dt;
			var reach = ball.Radius + ballSpeed * reachDt + 0.001f;
			var extent = UnifiedCup.Hole + reach;
			var extentSq = extent * extent;
			const float holeSq = UnifiedCup.Hole * UnifiedCup.Hole;
			for (var j = 0; j < cups.Length; j++) {
				var cup = cups[j];
				if (hasDisabled && state.DisabledCollisionItems.Contains(cup.Item)) continue;
				if (dt != reachDt) {
					reachDt = dt;
					reach = ball.Radius + ballSpeed * reachDt + 0.001f;
					extent = UnifiedCup.Hole + reach;
					extentSq = extent * extent;
				}
				var delta = ball.Position - cup.Center;
				if (delta.z > reach || delta.z < -extent) continue;
				var xySq = math.lengthsq(delta.xy);
				if (xySq > extentSq) continue;
				var item = cup.Item;
				if (xySq < holeSq || delta.z < 0) {
					var rim = new float3(math.normalizesafe(delta.xy, new float2(1, 0)) * UnifiedCup.Hole,
						math.clamp(delta.z, -12.7f * UnifiedCup.Mm, 0));
					CupContact(in ball, index, item, delta - rim, ref dt);
				}
				var local = new float3(math.mul(math.transpose(cup.Rotation), delta.xy), delta.z);
				var reachSq = reach * reach;
				// All cups share the same local mesh. Search an 8-slot sweep cache so
				// multiple balls/cups don't thrash a single global shortlist.
				var hitSlot = FindCupSweepSlot(local, reach);
				if (hitSlot >= 0) {
					var baseIdx = hitSlot * faceCount;
					var count = counts[hitSlot];
					for (var i = 0; i < count; i++) {
						var face = faces[candidates[baseIdx + i]];
						var v = local - face.Closest(local);
						if (math.lengthsq(v) > reachSq) continue;
						CupContact(in ball, index, item, new float3(math.mul(cup.Rotation, v.xy), v.z), ref dt);
					}
				} else {
					var slot = _unified.Zones.CupSweepNext;
					_unified.Zones.CupSweepNext = (slot + 1) & (UnifiedZones.CupSweepSlots - 1);
					var radius = reach + 0.1f + math.min(1, reach - ball.Radius);
					var radiusSq = radius * radius;
					sweeps[slot] = new float4(local, radius);
					var baseIdx = slot * faceCount;
					var count = 0;
					for (var i = 0; i < faceCount; i++) {
						if (!faceBounds[i].Near(local, radiusSq)) continue;
						var v = local - faces[i].Closest(local);
						var dSq = math.lengthsq(v);
						if (dSq > radiusSq) continue;
						candidates[baseIdx + count++] = (byte)i;
						if (dSq <= reachSq) {
							CupContact(in ball, index, item, new float3(math.mul(cup.Rotation, v.xy), v.z), ref dt);
						}
					}
					counts[slot] = count;
				}
			}
		}

		private void CupContact(in BallState ball, int index, int item, float3 v, ref float dt)
		{
			var distance = math.length(v);
			if (distance < 1e-6f) return;
			var n = v / distance;
			var depth = (ball.Radius - distance) * Length;
			var incoming = -math.dot(n, ball.Velocity);
			var gap = (float)(-depth / Length);
			var speed = (float)incoming;
			if (!Near(gap, speed, ref dt)) return;
			if (math.abs(speed) > 0.25f || gap < -0.03f) dt = math.min(dt, 0.0025f);
			if (_unified.Zones.CupLawRadius != ball.Radius) {
				_unified.Zones.CupLawRadius = ball.Radius;
				_unified.Zones.CupLaw = UnifiedContactLaw.Create(ItemType.Primitive, ball.Radius * Length);
			}
			var contact = new UnifiedContact {
				A = index, B = -1, BallId = ball.Id, ColliderId = -2, ItemId = item, Normal = n,
				Depth = depth, IncomingSpeed = incoming, Law = _unified.Zones.CupLaw
			};
			AddContact(ref contact);
		}
	}
}
