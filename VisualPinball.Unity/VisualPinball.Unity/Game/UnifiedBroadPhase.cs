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
using VisualPinball.Unity.Collections;

namespace VisualPinball.Unity
{
	// Reuse the sorted sweep across ticks until a change in trajectory
	// or a newly firing sling makes that sweep insufficient.
	internal struct UnifiedBroadPhase : IDisposable
	{
		internal struct Candidate
		{
			internal int Id;
			internal float3 Position;
			// Positive: absolute-frame lower bound checked by Far().
			// Negative: target-relative lower bound for drop targets (ignored by Far()).
			internal float Gap;

			// A static distance can decrease by at most the displacement.
			// No square root in the common case of a distant retained surface.
			internal bool Far(float3 position, float reach)
			{
				var spare = Gap - reach;
				return spare > 0 && math.distancesq(position, Position) < spare * spare;
			}
		}

		internal struct Range
		{
			internal int Start, Count, Capacity, Version;
			internal float3 Min, Max;
			internal float Radius;

			internal bool Covers(in BallState ball, float dt)
			{
				var end = ball.Position + dt * ball.Velocity;
				return Radius == ball.Radius && math.all(math.min(ball.Position, end) >= Min & math.max(ball.Position, end) <= Max);
			}
		}

		internal NativeList<Candidate> Candidates;
		private NativeList<Range> _ranges;
		internal NativeParallelHashMap<int, float4x4> StaticInverses, KinematicInverses;
		internal bool KinematicDirty;
		internal int Version;

		internal UnifiedBroadPhase(Allocator allocator)
		{
			Version = 1;
			KinematicDirty = false;
			Candidates = new NativeList<Candidate>(128, allocator);
			_ranges = new NativeList<Range>(32, allocator);
			KinematicInverses = new NativeParallelHashMap<int, float4x4>(16, allocator);
			StaticInverses = new NativeParallelHashMap<int, float4x4>(16, allocator);
		}

		public void Dispose()
		{
			if (!Candidates.IsCreated) return;
			Candidates.Dispose();
			_ranges.Dispose();
			StaticInverses.Dispose();
			KinematicInverses.Dispose();
		}

		internal void Begin(int count)
		{
			if (_ranges.Length != count * 2) {
				Candidates.Clear();
				_ranges.Clear();
				_ranges.Resize(count * 2, NativeArrayOptions.ClearMemory);
			} else {
				// The kinematic tree can change even without a change in ball count.
				for (var i = 1; i < _ranges.Length; i += 2) _ranges.GetElementAsRef(i).Version = 0;
			}
			if (KinematicDirty) {
				KinematicInverses.Clear();
				KinematicDirty = false;
			}
		}

		internal ref Range Query(int index, in BallState ball, float dt, float remaining, in NativeOctree<int> tree,
			ref NativeColliders colliders, ref PhysicsState state, ref NativeParallelHashSet<int> overlaps,
			ref NativeList<int> sorted, ref NativeList<UnifiedSling> slings, ref NativeList<UnifiedContact> previous, ref PhysicsCounters counters)
		{
			var moving = colliders.IsKinematic && !state.KinematicItemsOutOfOctree.IsEmpty;
			ref var range = ref _ranges.GetElementAsRef(2 * index + (colliders.IsKinematic ? 1 : 0));
			if (!moving && range.Version == Version && range.Covers(in ball, dt)) return ref range;

			// Moving-item inflation depends on angular velocity at this ball's
			// current position. Recompute it instead of keeping a stale reach.
			var horizon = moving ? dt : remaining;
			// Predict a short corridor, with a small reserve for acceleration.
			// Covers checks the actual sweep before every reuse. Keep disabled
			// static items too, since switches can enable them between ticks.
			var pad = 0f;
			if (colliders.IsKinematic) {
				PhysicsStaticBroadPhase.FindOverlaps(in tree, in ball, ref overlaps, horizon, ref counters);
			} else {
				horizon *= 4;
				pad = 0.25f;
				var query = ball;
				query.Radius += pad;
				PhysicsStaticBroadPhase.FindOverlaps(in tree, in query, ref overlaps, horizon, ref counters);
			}
			if (moving) PhysicsStaticBroadPhase.FindMovingKinematicOverlaps(ref state, in ball, ref overlaps, horizon);
			for (var i = 0; i < slings.Length; i++) {
				ref var plate = ref slings.GetElementAsRef(i);
				if (plate.Kinematic == colliders.IsKinematic && plate.Active)
					overlaps.Add(plate.Guide > 0 ? plate.Guide - 1 : plate.ColliderId);
			}
			// A stretched cord can follow the ball outside its rest bounds.
			// Re-sample loaded spans until they actually lose contact.
			if (!colliders.IsKinematic) {
				for (var i = 0; i < previous.Length; i++) {
					ref var c = ref previous.GetElementAsRef(i);
					if (c.BallId == ball.Id && c.BandIndex > 0 && c.LoadImpulse > 0 && !c.Kinematic && c.ColliderId >= 0)
						overlaps.Add(c.ColliderId);
				}
			}
			PhysicsStaticNarrowPhase.SortCandidates(ref colliders, ref overlaps, ref sorted, ref state, includeDisabled: !colliders.IsKinematic);
			if (!colliders.IsKinematic) {
				for (var i = 0; i < slings.Length; i++) {
					ref var plate = ref slings.GetElementAsRef(i);
					if (!plate.WallProxy) continue;
					var item = colliders.GetItemId(plate.ColliderId);
					var keep = 0;
					for (var j = 0; j < sorted.Length; j++) {
						if (colliders.GetItemId(sorted[j]) != item) sorted[keep++] = sorted[j];
					}
					sorted.ResizeUninitialized(keep);
				}
			}

			var end = ball.Position + ball.Velocity * horizon;
			// GetSweptAabb includes 0.05 units beyond the ball. Keep 0.01
			// for contact tolerances and roundoff when reusing this range.
			range.Radius = ball.Radius;
			range.Min = math.min(ball.Position, end) - (0.04f + pad);
			range.Max = math.max(ball.Position, end) + (0.04f + pad);
			range.Version = Version;
			range.Count = sorted.Length;
			// Repeated queries for moving items reuse the same slice.
			if (range.Count > range.Capacity) {
				range.Start = Candidates.Length;
				range.Capacity = math.max(range.Count, 2 * range.Capacity);
				Candidates.ResizeUninitialized(range.Start + range.Capacity);
			}
			for (var i = 0; i < range.Count; i++) Candidates[range.Start + i] = new Candidate { Id = sorted[i] };
			return ref range;
		}
	}
}
