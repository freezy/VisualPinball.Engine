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
using Unity.Collections;
using Unity.Mathematics;
using VisualPinball.Engine.Game;
using VisualPinball.Engine.VPT;
using VisualPinball.Unity.Collections;

namespace VisualPinball.Unity
{
	// NoneZones::Chord. Invisible zones sense the centre, never the surface
	// of the sphere. They cannot shorten a contact solve or impart a kick.
	internal struct UnifiedZones : IDisposable
	{
		private struct Zone
		{
			internal int Item, First, Count;
			internal float3 Low, High;
			internal float2 Centre;
			internal float Radius;
			internal bool Kicker => Radius > 0;
		}

		private struct Crossing
		{
			internal double Time;
			internal int Ball, Entry, Zone;
			internal bool Inside;
		}

		private NativeParallelHashMap<int, int> _items;
		private NativeList<Zone> _zones;
		private NativeList<float4> _edges;
		private NativeList<float3> _start;
		private NativeList<double> _cuts;
		private NativeList<Crossing> _crossings;
		private NativeList<int2> _projectedInside;
		internal NativeList<int> Cups;
		internal NativeArray<UnifiedCup.Face> Faces;
		internal NativeList<byte> CupCandidates;
		internal float4 CupSweep;

		internal UnifiedZones(Allocator allocator)
		{
			_items = new NativeParallelHashMap<int, int>(16, allocator);
			Cups = new NativeList<int>(2, allocator);
			Faces = default;
			CupCandidates = default;
			CupSweep = default;
			_zones = new NativeList<Zone>(16, allocator);
			_edges = new NativeList<float4>(64, allocator);
			_start = new NativeList<float3>(8, allocator);
			_cuts = new NativeList<double>(8, allocator);
			_crossings = new NativeList<Crossing>(8, allocator);
			_projectedInside = new NativeList<int2>(2, allocator);
		}

		public void Dispose()
		{
			if (!_zones.IsCreated) return;
			_items.Dispose();
			Cups.Dispose();
			if (Faces.IsCreated) Faces.Dispose();
			if (CupCandidates.IsCreated) CupCandidates.Dispose();
			_zones.Dispose();
			_edges.Dispose();
			_start.Dispose();
			_cuts.Dispose();
			_crossings.Dispose();
			_projectedInside.Dispose();
		}

		internal bool Contains(int item) => _items.ContainsKey(item);

		// Called once on the completed static collider set. Line endpoints
		// already contain the authored spline subdivisions and transform.
		internal void Build(ref NativeColliders colliders, ref NativeParallelHashMap<int, KickerState> kickers)
		{
			for (var i = 0; i < colliders.Length; i++) {
				ref var header = ref colliders.GetHeader(i);
				if (!header.IsTransformed) continue;
				var item = header.ItemId;
				if (header.Type == ColliderType.KickerCircle) {
					ref var c = ref colliders.Circle(i);
					if (c.Radius <= 0 || !kickers.TryGetEntryIndex(item, out var entry)) continue;
					ref var k = ref kickers.GetValueByEntryIndex(entry);
					// Keep drain and subway holes in the regular collision pass.
					if (k.Static.FallThrough && !k.Static.PhysicalCup) continue;
					if (!_items.TryAdd(item, _zones.Length)) continue;
					k.UnifiedZone = true;
					if (k.Static.PhysicalCup) {
						if (!Faces.IsCreated) {
							Faces = UnifiedCupMesh.Build();
							CupCandidates = new NativeList<byte>(Faces.Length, Allocator.Persistent);
						}
						k.Cup = new UnifiedCup(new float3(c.Center, c.ZLow), k.Static.Orientation);
						_items[item] = -1;
						Cups.Add(item);
						continue;
					}
					_zones.Add(new Zone {
						Item = item, Centre = c.Center, Radius = c.Radius,
						Low = new float3(c.Center - c.Radius, c.ZLow), High = new float3(c.Center + c.Radius, c.ZHigh)
					});
				} else if (header.ItemType == ItemType.Trigger && header.Type == ColliderType.Line && !_items.ContainsKey(item)) {
					var z = new Zone { Item = item, First = _edges.Length, Low = float.MaxValue, High = float.MinValue };
					for (var j = i; j < colliders.Length; j++) {
						ref var h = ref colliders.GetHeader(j);
						// TriggerColliderGenerator emits the complete perimeter
						// consecutively, immediately after the top triangles.
						if (h.ItemId != item || h.Type != ColliderType.Line) break;
						ref var line = ref colliders.Line(j);
						z.Low = math.min(z.Low, new float3(math.min(line.V1, line.V2), line.ZLow));
						z.High = math.max(z.High, new float3(math.max(line.V1, line.V2), line.ZHigh));
						_edges.Add(new float4(line.V1, line.V2));
						z.Count++;
					}
					if (z.Count < 3) continue;
					_items.Add(item, _zones.Length);
					_zones.Add(z);
				}
			}
		}

		private bool Inside(in Zone z, double3 point)
		{
			if (math.any(point < z.Low) || math.any(point > z.High)) return false;
			if (z.Kicker) return math.distancesq(point.xy, (double2)z.Centre) < (double)z.Radius * z.Radius;
			var inside = false;
			for (var i = z.First; i < z.First + z.Count; i++) {
				double4 e = _edges[i];
				if ((e.y > point.y) != (e.w > point.y) &&
					point.x < e.x + (e.z - e.x) * (point.y - e.y) / (e.w - e.y)) inside = !inside;
			}
			return inside;
		}

		private void Cut(double t)
		{
			if (!(t > 0 && t < 1)) return;
			var i = _cuts.Length;
			_cuts.Add(t);
			while (i > 0 && _cuts[i - 1] > t) {
				_cuts[i] = _cuts[i - 1];
				i--;
			}
			_cuts[i] = t;
		}

		private void Queue(int zone, in UnifiedBall ball, double time, bool inside)
		{
			var crossing = new Crossing { Zone = zone, Entry = ball.Entry, Ball = ball.Id, Inside = inside, Time = time };
			var i = _crossings.Length;
			_crossings.Add(crossing);
			while (i > 0 && _crossings[i - 1].Time > time) {
				_crossings[i] = _crossings[i - 1];
				i--;
			}
			_crossings[i] = crossing;
		}

		private void Chord(int index, in UnifiedBall ball, double3 start, double3 end, bool held)
		{
			ref var z = ref _zones.GetElementAsRef(index);
			var d = end - start;
			_cuts.Clear();
			if (z.Kicker) {
				var q = start.xy - z.Centre;
				var a = math.lengthsq(d.xy);
				var b = math.dot(q, d.xy);
				var disc = b * b - a * (math.lengthsq(q) - (double)z.Radius * z.Radius);
				if (a > 0 && disc > 0) {
					var root = math.sqrt(disc);
					Cut((-b - root) / a);
					Cut((-b + root) / a);
				}
			} else {
				for (var i = z.First; i < z.First + z.Count; i++) {
					double4 edge = _edges[i];
					var r = edge.zw - edge.xy;
					var a = edge.xy - start.xy;
					var det = d.x * r.y - d.y * r.x;
					if (det == 0) continue;
					var u = (a.x * d.y - a.y * d.x) / det;
					if (u >= 0 && u <= 1) Cut((a.x * r.y - a.y * r.x) / det);
				}
			}
			if (d.z != 0) {
				Cut((z.Low.z - start.z) / d.z);
				Cut((z.High.z - start.z) / d.z);
			}
			var from = 0.0;
			for (var j = 0; j <= _cuts.Length; j++) {
				var to = j == _cuts.Length ? 1 : _cuts[j];
				if (to <= from) continue;
				var inside = Inside(in z, start + (0.5 * (from + to)) * d);
				if (inside != held) Queue(index, in ball, from, inside);
				held = inside;
				from = to;
			}
			var final = Inside(in z, end);
			if (held != final) Queue(index, in ball, 1, final);
		}

		// A push-out into a virtual kicker is not a capture. Suppress
		// the synthetic entry until the ball leaves this convex zone.
		internal void Projected(int id, float3 from, float3 to)
		{
			for (var j = 0; j < _zones.Length; j++) {
				ref var z = ref _zones.GetElementAsRef(j);
				if (!z.Kicker || !Inside(in z, to) || Inside(in z, from)) continue;
				_projectedInside.Add(new int2(id, j));
			}
		}

		private void ClearExitedProjections(ref PhysicsState state)
		{
			for (var i = _projectedInside.Length - 1; i >= 0; i--) {
				var p = _projectedInside[i];
				ref var z = ref _zones.GetElementAsRef(p.y);
				if (!state.Balls.TryGetEntryIndex(p.x, out var entry)
					|| !Inside(in z, state.Balls.GetValueByEntryIndex(entry).Position))
					_projectedInside.RemoveAtSwapBack(i);
			}
		}

		internal void Begin(ref PhysicsState state, ref NativeList<UnifiedBall> bodies)
		{
			if (_zones.Length == 0) return;
			if (_projectedInside.Length > 0) ClearExitedProjections(ref state);
			_start.ResizeUninitialized(bodies.Length);
			for (var i = 0; i < bodies.Length; i++) {
				ref var body = ref bodies.GetElementAsRef(i);
				_start[i] = state.Balls.GetValueByEntryIndex(body.Entry).Position;
			}
		}

		internal void Finish(ref PhysicsState state, ref NativeList<UnifiedBall> bodies)
		{
			if (_zones.Length == 0) return;
			_crossings.Clear();
			for (var i = 0; i < bodies.Length; i++) {
				ref var body = ref bodies.GetElementAsRef(i);
				var a = _start[i];
				var b = state.Balls.GetValueByEntryIndex(body.Entry).Position;
				_start[i] = b;
				var lo = math.min(a, b);
				var hi = math.max(a, b);
				// Teleports and externally changed kicker memberships can
				// require an exit even when the entire chord is outside.
				// Read the authoritative sparse bitset, not a second cache.
				if (state.InsideOfs.TryGetBitIndex(body.Id, out var bit)) {
					using var items = state.InsideOfs.OccupiedItems();
					while (items.MoveNext()) {
						if (!items.Current.Value.IsSet(bit) || !_items.TryGetValue(items.Current.Key, out var index) || index < 0) continue;
						ref var zone = ref _zones.GetElementAsRef(index);
						if (zone.Kicker && body.InvMass == 0 || state.DisabledCollisionItems.Contains(zone.Item)) continue;
						if (math.any(hi < zone.Low) || math.any(lo > zone.High)) Queue(index, in body, 0, false);
					}
				}
				for (var j = 0; j < _zones.Length; j++) {
					ref var z = ref _zones.GetElementAsRef(j);
					if (math.any(hi < z.Low) || math.any(lo > z.High)) continue;
					if (z.Kicker && body.InvMass == 0 || state.DisabledCollisionItems.Contains(z.Item)) continue;
					var held = state.InsideOfs.IsInsideOf(z.Item, body.Id);
					if (z.Kicker && !held) {
						for (var k = 0; k < _projectedInside.Length; k++) {
							if (math.all(_projectedInside[k] == new int2(body.Id, j))) {
								held = true;
								break;
							}
						}
					}
					Chord(j, in body, a, b, held);
				}
			}
			for (var i = 0; i < _crossings.Length; i++) {
				var e = _crossings[i];
				if (e.Entry < 0) continue;
				var z = _zones[e.Zone];
				ref var ball = ref state.Balls.GetValueByEntryIndex(e.Entry);
				if (z.Kicker) {
					ref var kicker = ref state.KickerStates.GetValueByRef(z.Item);
					if (e.Inside) {
						if (ball.IsFrozen || kicker.Collision.HasBall) continue;
						Park(ref state, ref ball, ref kicker.Collision, z.Item, new float3(z.Centre, z.Low.z), kicker.Static.FallIn);
						// A capture ends this trajectory. Other balls still own
						// their later crossings, even within the same segment.
						for (var j = i + 1; j < _crossings.Length; j++) {
							ref var later = ref _crossings.GetElementAsRef(j);
							if (later.Ball == ball.Id) later.Entry = -1;
						}
						for (var j = 0; j < bodies.Length; j++) {
							if (bodies[j].Id == ball.Id) _start[j] = ball.Position;
						}
					} else if (kicker.Collision.BallId == ball.Id || !state.InsideOfs.IsInsideOf(z.Item, ball.Id)) continue;
				}
				if (!z.Kicker) SetTriggerMembership(ref state, z.Item, e.Ball, e.Inside);
				else if (!e.Inside) state.InsideOfs.SetOutsideOf(z.Item, e.Ball);
				state.EventQueue.Enqueue(new EventData(e.Inside ? EventId.HitEventsHit : EventId.HitEventsUnhit, z.Item, e.Ball, true));
				if (z.Kicker && e.Inside) ReconcileParkedTriggers(ref state, in ball);
			}
			if (_projectedInside.Length > 0) ClearExitedProjections(ref state);
		}

		private static void SetTriggerMembership(ref PhysicsState state, int item, int ball, bool inside)
		{
			if (inside) state.InsideOfs.SetInsideOf(item, ball);
			else state.InsideOfs.SetOutsideOf(item, ball);

			// Polygon triggers include wires whose scale precludes a physical
			// hinge. Animate on the first entry and the last exit only.
			if (state.InsideOfs.GetInsideCount(item) != (inside ? 1 : 0)) return;
			ref var trigger = ref state.TriggerStates.GetValueByRef(item);
			if (trigger.Wire || trigger.Cap.Ready) return;
			trigger.Animation.HitEvent = inside;
			trigger.Animation.UnHitEvent = !inside;
		}

		private void ReconcileParkedTriggers(ref PhysicsState state, in BallState ball)
		{
			// Parking changes occupancy immediately, without sweeping the
			// discarded flight or the snap to the centre of the kicker.
			for (var i = 0; i < _zones.Length; i++) {
				ref var zone = ref _zones.GetElementAsRef(i);
				if (zone.Kicker || state.DisabledCollisionItems.Contains(zone.Item)) continue;
				var inside = Inside(in zone, ball.Position);
				if (inside == state.InsideOfs.IsInsideOf(zone.Item, ball.Id)) continue;
				SetTriggerMembership(ref state, zone.Item, ball.Id, inside);
				state.EventQueue.Enqueue(new EventData(inside ? EventId.HitEventsHit : EventId.HitEventsUnhit, zone.Item, ball.Id, true));
			}
		}

		internal static void Park(ref PhysicsState state, ref BallState ball, ref KickerCollisionState kicker,
			int item, float3 centre, bool fallIn)
		{
			MagnetPhysics.ReleaseOwnedAttachmentForUnsupportedInteraction(ref state, ref ball, item);
			kicker.BallId = kicker.LastCapturedBallId = ball.Id;
			state.InsideOfs.SetInsideOf(item, ball.Id);
			ball.IsFrozen = true;
			ball.Position = centre + new float3(0, 0, fallIn ? ball.Radius : 2 * ball.Radius);
			ball.Velocity = ball.OldVelocity = ball.AngularMomentum = default;
			ball.CollisionEvent = CollisionEventData.None;
		}
	}
}
