// Visual Pinball Engine
// Copyright (C) 2023 freezy and VPE Team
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

using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;
using Unity.Profiling;

namespace VisualPinball.Unity
{
	internal struct BallBroadPhaseBounds
	{
		public int BallId;
		public float3 Min;
		public float3 Max;
		public float PrefixMaxX;
	}

	public static class PhysicsDynamicBroadPhase
	{
		/// <summary>
		/// Up to this many active (non-frozen) balls, broad-phase overlap tests scan
		/// the compact swept-AABB array directly in L1 cache. Beyond this threshold,
		/// <see cref="Prepare"/> sorts by <c>Min.x</c> with prefix-max bounds so
		/// <see cref="FindOverlaps"/> prunes via 1D sweep-and-prune.
		/// </summary>
		internal const int DirectLoopMaxBalls = 32;

		private static readonly ProfilerMarker PerfMarkerDynamicBroadPhase = new("DynamicBroadPhase");

		/// <summary>
		/// Returns true if at least two non-frozen balls exist in <paramref name="balls"/>.
		/// </summary>
		internal static bool HasMultipleActiveBalls(ref NativeParallelHashMap<int, BallState> balls)
		{
			if (balls.IsEmpty) {
				return false;
			}
			var activeCount = 0;
			using var enumerator = balls.GetEnumerator();
			while (enumerator.MoveNext()) {
				if (!enumerator.Current.Value.IsFrozen) {
					activeCount++;
					if (activeCount > 1) {
						return true;
					}
				}
			}
			return false;
		}

		/// <summary>
		/// Collects the current swept AABBs of all active (non-frozen) balls over
		/// <paramref name="dTime"/> into <paramref name="ballBounds"/>.
		/// </summary>
		/// <remarks>
		/// Computed fresh per inner cycle iteration, so balls accelerated mid-tick
		/// always expose up-to-date swept bounds without octree refit heuristics.
		/// </remarks>
		internal static void Prepare(ref NativeParallelHashMap<int, BallState> balls, float dTime,
			ref NativeList<BallBroadPhaseBounds> ballBounds)
		{
			ballBounds.Clear();
			if (balls.IsEmpty) {
				return;
			}

			using (var enumerator = balls.GetEnumerator()) {
				while (enumerator.MoveNext()) {
					ref var ball = ref enumerator.Current.Value;
					if (ball.IsFrozen) {
						continue;
					}
					if (!TryGetFiniteSweptBounds(in ball, dTime, out var min, out var max)) {
						continue;
					}
					ballBounds.Add(new BallBroadPhaseBounds {
						BallId = ball.Id,
						Min = min,
						Max = max,
						PrefixMaxX = max.x
					});
				}
			}

			if (ballBounds.Length > DirectLoopMaxBalls) {
				ballBounds.Sort(new BallBoundsMinXComparer());
				var maxX = float.NegativeInfinity;
				for (var i = 0; i < ballBounds.Length; i++) {
					var entry = ballBounds[i];
					if (entry.Max.x > maxX) {
						maxX = entry.Max.x;
					}
					entry.PrefixMaxX = maxX;
					ballBounds[i] = entry;
				}
			}
		}

		/// <summary>
		/// Finds all active balls in <paramref name="ballBounds"/> (excluding
		/// <paramref name="ball"/> itself) whose swept bounds overlap
		/// <paramref name="ball"/>'s swept bounds over <paramref name="dTime"/>,
		/// emitted in deterministic ascending <see cref="BallState.Id"/> order.
		/// </summary>
		internal static void FindOverlaps(in NativeList<BallBroadPhaseBounds> ballBounds, in BallState ball,
			float dTime, ref NativeList<int> overlappingBalls)
		{
			overlappingBalls.Clear();
			var count = ballBounds.Length;
			if (count == 0) {
				return;
			}

			if (!TryGetFiniteSweptBounds(in ball, dTime, out var queryMin, out var queryMax)) {
				return;
			}

			PerfMarkerDynamicBroadPhase.Begin();
			if (count <= DirectLoopMaxBalls) {
				for (var i = 0; i < count; i++) {
					var entry = ballBounds[i];
					if (entry.BallId != ball.Id
					    && math.all(entry.Max >= queryMin)
					    && math.all(queryMax >= entry.Min)) {
						overlappingBalls.Add(entry.BallId);
					}
				}
			} else {
				// PrefixMaxX is monotonically non-decreasing: find the first index
				// whose PrefixMaxX >= queryMin.x, then stop once Min.x > queryMax.x.
				var lo = 0;
				var hi = count;
				while (lo < hi) {
					var mid = lo + ((hi - lo) >> 1);
					if (ballBounds[mid].PrefixMaxX < queryMin.x) {
						lo = mid + 1;
					} else {
						hi = mid;
					}
				}
				for (var i = lo; i < count; i++) {
					var entry = ballBounds[i];
					if (entry.Min.x > queryMax.x) {
						break;
					}
					if (entry.BallId != ball.Id
					    && math.all(entry.Max >= queryMin)
					    && math.all(queryMax >= entry.Min)) {
						overlappingBalls.Add(entry.BallId);
					}
				}
			}

			// Canonicalize candidate order by BallId so equal-time hits and contact
			// discovery are identical between direct scan and sweep-and-prune paths.
			if (overlappingBalls.Length > 1) {
				if (overlappingBalls.Length <= DirectLoopMaxBalls) {
					SortAscending(ref overlappingBalls);
				} else {
					overlappingBalls.Sort();
				}
			}
			PerfMarkerDynamicBroadPhase.End();
		}

		private static bool TryGetFiniteSweptBounds(in BallState ball, float dTime, out float3 min, out float3 max)
		{
			if (!math.isfinite(dTime)
			    || !math.isfinite(ball.Radius)
			    || !math.all(math.isfinite(ball.Position))
			    || !math.all(math.isfinite(ball.Velocity))) {
				min = default;
				max = default;
				return false;
			}

			var swept = ball.GetSweptAabb(dTime);
			min = new float3(swept.Left, swept.Top, swept.ZLow);
			max = new float3(swept.Right, swept.Bottom, swept.ZHigh);
			return math.all(math.isfinite(min)) && math.all(math.isfinite(max));
		}

		internal static void SortAscending(ref NativeList<int> list)
		{
			for (var i = 1; i < list.Length; i++) {
				var value = list[i];
				var j = i - 1;
				while (j >= 0 && list[j] > value) {
					list[j + 1] = list[j];
					j--;
				}
				list[j + 1] = value;
			}
		}

		private struct BallBoundsMinXComparer : IComparer<BallBroadPhaseBounds>
		{
			public int Compare(BallBroadPhaseBounds x, BallBroadPhaseBounds y)
			{
				var cmp = x.Min.x.CompareTo(y.Min.x);
				return cmp != 0 ? cmp : x.BallId.CompareTo(y.BallId);
			}
		}
	}
}
