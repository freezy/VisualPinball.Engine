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
			internal float2 Centre;
			internal double RadiusSq;
			internal bool Kicker => RadiusSq > 0;
		}

		private struct ZoneBounds
		{
			internal float3 Low, High;
		}

		private struct OccupiedZone
		{
			internal int Zone;
			internal BitField64 Bits;
		}

		private struct Crossing
		{
			internal double Time;
			internal int Ball, Entry, Zone;
			internal bool Inside;
		}

		internal struct CupInfo
		{
			internal int Item, Entry;
			internal float3 Center;
			internal float2x2 Rotation;
		}

		internal const int CupSweepSlots = 8;

		private NativeParallelHashMap<int, int> _items;
		private NativeList<Zone> _zones;
		private NativeList<ZoneBounds> _bounds;
		private NativeList<float4> _edges;
		private NativeList<float3> _start;
		private NativeList<double> _cuts;
		private NativeList<Crossing> _crossings;
		private NativeList<int2> _projectedInside;
		private NativeList<OccupiedZone> _occupied;
		private float3 _boundsLow, _boundsHigh;
		internal NativeList<CupInfo> Cups;
		internal NativeArray<UnifiedCup.Face> Faces;
		internal NativeArray<UnifiedCup.FaceBounds> FaceBounds;
		internal NativeArray<float4> CupSweeps;
		internal NativeArray<int> CupCandidateCounts;
		internal NativeArray<byte> CupCandidates;
		internal int CupSweepNext;
		internal float CupLawRadius;
		internal UnifiedContactLaw CupLaw;

		internal UnifiedZones(Allocator allocator)
		{
			_items = new NativeParallelHashMap<int, int>(16, allocator);
			Cups = new NativeList<CupInfo>(2, allocator);
			Faces = default;
			FaceBounds = default;
			CupSweeps = default;
			CupCandidateCounts = default;
			CupCandidates = default;
			CupSweepNext = 0;
			CupLawRadius = -1f;
			CupLaw = default;
			_zones = new NativeList<Zone>(16, allocator);
			_bounds = new NativeList<ZoneBounds>(16, allocator);
			_edges = new NativeList<float4>(64, allocator);
			_start = new NativeList<float3>(8, allocator);
			_cuts = new NativeList<double>(8, allocator);
			_crossings = new NativeList<Crossing>(8, allocator);
			_projectedInside = new NativeList<int2>(2, allocator);
			_occupied = new NativeList<OccupiedZone>(8, allocator);
			_boundsLow = float.MaxValue;
			_boundsHigh = float.MinValue;
		}

		public void Dispose()
		{
			if (!_zones.IsCreated) return;
			_items.Dispose();
			Cups.Dispose();
			if (Faces.IsCreated) Faces.Dispose();
			if (FaceBounds.IsCreated) FaceBounds.Dispose();
			if (CupSweeps.IsCreated) CupSweeps.Dispose();
			if (CupCandidateCounts.IsCreated) CupCandidateCounts.Dispose();
			if (CupCandidates.IsCreated) CupCandidates.Dispose();
			_zones.Dispose();
			_bounds.Dispose();
			_edges.Dispose();
			_start.Dispose();
			_cuts.Dispose();
			_crossings.Dispose();
			_projectedInside.Dispose();
			_occupied.Dispose();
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
							UnifiedCupMesh.Build(out Faces, out FaceBounds);
							CupSweeps = new NativeArray<float4>(CupSweepSlots, Allocator.Persistent);
							CupCandidateCounts = new NativeArray<int>(CupSweepSlots, Allocator.Persistent);
							CupCandidates = new NativeArray<byte>(CupSweepSlots * Faces.Length, Allocator.Persistent);
						}
						k.Cup = new UnifiedCup(new float3(c.Center, c.ZLow), k.Static.Orientation);
						_items[item] = -1;
						Cups.Add(new CupInfo {
							Item = item,
							Entry = entry,
							Center = k.Cup.Center,
							Rotation = k.Cup.Rotation
						});
						continue;
					}
					var low = new float3(c.Center - c.Radius, c.ZLow);
					var high = new float3(c.Center + c.Radius, c.ZHigh);
					_boundsLow = math.min(_boundsLow, low);
					_boundsHigh = math.max(_boundsHigh, high);
					_zones.Add(new Zone {
						Item = item, Centre = c.Center, RadiusSq = (double)c.Radius * c.Radius
					});
					_bounds.Add(new ZoneBounds { Low = low, High = high });
				} else if (header.ItemType == ItemType.Trigger && header.Type == ColliderType.Line && !_items.ContainsKey(item)) {
					var z = new Zone { Item = item, First = _edges.Length };
					var low = new float3(float.MaxValue);
					var high = new float3(float.MinValue);
					for (var j = i; j < colliders.Length; j++) {
						ref var h = ref colliders.GetHeader(j);
						// TriggerColliderGenerator emits the complete perimeter
						// consecutively, immediately after the top triangles.
						if (h.ItemId != item || h.Type != ColliderType.Line) break;
						ref var line = ref colliders.Line(j);
						low = math.min(low, new float3(math.min(line.V1, line.V2), line.ZLow));
						high = math.max(high, new float3(math.max(line.V1, line.V2), line.ZHigh));
						_edges.Add(new float4(line.V1, line.V2));
						z.Count++;
					}
					if (z.Count < 3) continue;
					_boundsLow = math.min(_boundsLow, low);
					_boundsHigh = math.max(_boundsHigh, high);
					_items.Add(item, _zones.Length);
					_zones.Add(z);
					_bounds.Add(new ZoneBounds { Low = low, High = high });
				}
			}
		}

		private bool Inside(in Zone z, in ZoneBounds bounds, double3 point)
		{
			if (math.any(point < bounds.Low) || math.any(point > bounds.High)) return false;
			if (z.Kicker) return math.distancesq(point.xy, (double2)z.Centre) < z.RadiusSq;
			var inside = false;
			var px = point.x;
			var py = point.y;
			var end = z.First + z.Count;
			for (var i = z.First; i < end; i++) {
				double4 e = _edges[i];
				if ((e.y > py) != (e.w > py) &&
					px < e.x + (e.z - e.x) * (py - e.y) / (e.w - e.y)) inside = !inside;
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

		private void Chord(int index, in UnifiedBall ball, float3 startF, float3 endF, float3 lo, float3 hi, bool held)
		{
			ref var z = ref _zones.GetElementAsRef(index);
			ref var bounds = ref _bounds.GetElementAsRef(index);
			double3 start = startF;
			double3 end = endF;
			var d = end - start;
			if (d.x == 0 && d.y == 0 && d.z == 0) {
				var stationaryInside = Inside(in z, in bounds, end);
				if (stationaryInside != held) Queue(index, in ball, 0, stationaryInside);
				return;
			}
			_cuts.Clear();
			if (z.Kicker) {
				var q = start.xy - z.Centre;
				var a = math.lengthsq(d.xy);
				var b = math.dot(q, d.xy);
				var disc = b * b - a * (math.lengthsq(q) - z.RadiusSq);
				if (a > 0 && disc > 0) {
					var root = math.sqrt(disc);
					Cut((-b - root) / a);
					Cut((-b + root) / a);
				}
			} else if (d.x != 0 || d.y != 0) {
				var loXY = lo.xy;
				var hiXY = hi.xy;
				var edgeEnd = z.First + z.Count;
				for (var i = z.First; i < edgeEnd; i++) {
					var ef = _edges[i];
					var v1 = ef.xy;
					var v2 = ef.zw;
					if (math.any(hiXY < math.min(v1, v2)) || math.any(loXY > math.max(v1, v2))) continue;
					double4 edge = ef;
					var r = edge.zw - edge.xy;
					var a = edge.xy - start.xy;
					var det = d.x * r.y - d.y * r.x;
					if (det == 0) continue;
					var u = (a.x * d.y - a.y * d.x) / det;
					if (u >= 0 && u <= 1) Cut((a.x * r.y - a.y * r.x) / det);
				}
			}
			if (d.z != 0) {
				double lowZ = bounds.Low.z, highZ = bounds.High.z;
				if (lowZ >= lo.z && lowZ <= hi.z) Cut((lowZ - start.z) / d.z);
				if (highZ >= lo.z && highZ <= hi.z) Cut((highZ - start.z) / d.z);
			}
			if (_cuts.Length == 0) {
				var mid = Inside(in z, in bounds, start + 0.5 * d);
				if (mid != held) Queue(index, in ball, 0, mid);
				var endInside = Inside(in z, in bounds, end);
				if (mid != endInside) Queue(index, in ball, 1, endInside);
				return;
			}
			var from = 0.0;
			for (var j = 0; j <= _cuts.Length; j++) {
				var to = j == _cuts.Length ? 1 : _cuts[j];
				if (to <= from) continue;
				var inside = Inside(in z, in bounds, start + (0.5 * (from + to)) * d);
				if (inside != held) Queue(index, in ball, from, inside);
				held = inside;
				from = to;
			}
			var final = Inside(in z, in bounds, end);
			if (held != final) Queue(index, in ball, 1, final);
		}

		// A push-out into a virtual kicker is not a capture. Suppress
		// the synthetic entry until the ball leaves this convex zone.
		internal void Projected(int id, float3 from, float3 to)
		{
			for (var j = 0; j < _zones.Length; j++) {
				ref var z = ref _zones.GetElementAsRef(j);
				if (!z.Kicker) continue;
				ref var zb = ref _bounds.GetElementAsRef(j);
				if (!Inside(in z, in zb, to) || Inside(in z, in zb, from)) continue;
				_projectedInside.Add(new int2(id, j));
			}
		}

		private void ClearExitedProjections(ref PhysicsState state)
		{
			for (var i = _projectedInside.Length - 1; i >= 0; i--) {
				var p = _projectedInside[i];
				ref var z = ref _zones.GetElementAsRef(p.y);
				ref var zb = ref _bounds.GetElementAsRef(p.y);
				if (!state.Balls.TryGetEntryIndex(p.x, out var entry)
					|| !Inside(in z, in zb, state.Balls.GetValueByEntryIndex(entry).Position))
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
			var hasDisabled = !state.DisabledCollisionItems.IsEmpty;
			_occupied.Clear();
			if (state.InsideOfs.HasOccupiedItems) {
				using var items = state.InsideOfs.OccupiedItems();
				while (items.MoveNext()) {
					var item = items.Current.Key;
					if (!_items.TryGetValue(item, out var index) || index < 0) continue;
					if (hasDisabled && state.DisabledCollisionItems.Contains(item)) continue;
					_occupied.Add(new OccupiedZone { Zone = index, Bits = items.Current.Value });
				}
			}
			var useMask = _zones.Length <= 64;
			var hasOccupied = _occupied.Length > 0;
			var zoneCount = _zones.Length;
			for (var i = 0; i < bodies.Length; i++) {
				ref var body = ref bodies.GetElementAsRef(i);
				var a = _start[i];
				var b = state.Balls.GetValueByEntryIndex(body.Entry).Position;
				_start[i] = b;
				var lo = math.min(a, b);
				var hi = math.max(a, b);
				var hasBit = false;
				var bit = 0;
				ulong insideMask = 0;
				// Teleports and externally changed kicker memberships can
				// require an exit even when the entire chord is outside.
				// Read the authoritative sparse bitset, not a second cache.
				if (hasOccupied && state.InsideOfs.TryGetBitIndex(body.Id, out bit)) {
					hasBit = true;
					for (var k = 0; k < _occupied.Length; k++) {
						var occ = _occupied[k];
						if (!occ.Bits.IsSet(bit)) continue;
						var index = occ.Zone;
						if (useMask) insideMask |= 1UL << index;
						ref var zone = ref _zones.GetElementAsRef(index);
						if (zone.Kicker && body.InvMass == 0) continue;
						ref var zb = ref _bounds.GetElementAsRef(index);
						if (math.any(hi < zb.Low) || math.any(lo > zb.High)) Queue(index, in body, 0, false);
					}
				}
				if (math.any(hi < _boundsLow) || math.any(lo > _boundsHigh)) continue;
				for (var j = 0; j < zoneCount; j++) {
					ref var zb = ref _bounds.GetElementAsRef(j);
					if (math.any(hi < zb.Low) || math.any(lo > zb.High)) continue;
					ref var z = ref _zones.GetElementAsRef(j);
					if (z.Kicker && body.InvMass == 0 || (hasDisabled && state.DisabledCollisionItems.Contains(z.Item))) continue;
					var held = hasBit && (useMask ? (insideMask & (1UL << j)) != 0 : state.InsideOfs.IsInsideOfBit(z.Item, bit));
					if (z.Kicker && !held && _projectedInside.Length > 0) {
						for (var k = 0; k < _projectedInside.Length; k++) {
							if (math.all(_projectedInside[k] == new int2(body.Id, j))) {
								held = true;
								break;
							}
						}
					}
					Chord(j, in body, a, b, lo, hi, held);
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
						Park(ref state, ref ball, ref kicker.Collision, z.Item, new float3(z.Centre, _bounds[e.Zone].Low.z), kicker.Static.FallIn);
						// A capture ends this trajectory. Other balls still own
						// their later crossings, even within the same segment.
						for (var j = i + 1; j < _crossings.Length; j++) {
							ref var later = ref _crossings.GetElementAsRef(j);
							if (later.Ball == ball.Id) later.Entry = -1;
						}
						for (var j = 0; j < bodies.Length; j++) {
							if (bodies[j].Id == ball.Id) _start[j] = ball.Position;
						}
					} else if (kicker.Collision.BallId == ball.Id || !state.InsideOfs.IsInsideOfReadOnly(z.Item, ball.Id)) continue;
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
				var inside = Inside(in zone, in _bounds.GetElementAsRef(i), ball.Position);
				if (inside == state.InsideOfs.IsInsideOfReadOnly(zone.Item, ball.Id)) continue;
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
