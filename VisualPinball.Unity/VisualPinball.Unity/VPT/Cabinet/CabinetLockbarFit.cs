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

using System.Collections.Generic;
using Unity.Mathematics;

namespace VisualPinball.Unity
{
	/// <summary>
	/// Estimates where a cabinet's lockbar is from its mesh: the highest part of the cabinet near its front, as
	/// wide as that part is, with the floor at the lowest point of the cabinet.
	/// </summary>
	public static class CabinetLockbarFit
	{
		/// <summary>How deep the front of the cabinet is that holds the lockbar, in metres.</summary>
		public const float FrontDepth = 0.15f;

		/// <summary>How far below the lockbar's top the bar itself reaches, in metres, for measuring its width.</summary>
		public const float BarThickness = 0.04f;

		/// <summary>Below this, the cabinet has no legs modelled, and the floor is estimated instead.</summary>
		public const float MinHeightAboveFloor = 0.5f;

		/// <summary>
		/// Fits the lockbar.
		/// </summary>
		/// <param name="vertices">The cabinet's vertices, in the table root's space, without the backbox.</param>
		/// <param name="forward">The direction along the table, away from the player, in the same space. Only its horizontal part counts.</param>
		/// <returns>The lockbar, authored, or null when there's nothing to fit to.</returns>
		public static LockbarReference? FromVertices(IReadOnlyList<float3> vertices, float3 forward)
		{
			if (vertices == null || vertices.Count == 0) {
				return null;
			}
			forward.y = 0f;
			forward = math.lengthsq(forward) > 1e-8f ? math.normalize(forward) : new float3(0f, 0f, 1f);
			var right = math.cross(new float3(0f, 1f, 0f), forward);

			var front = float.MaxValue;
			var floor = float.MaxValue;
			foreach (var v in vertices) {
				front = math.min(front, math.dot(v, forward));
				floor = math.min(floor, v.y);
			}

			var top = float.MinValue;
			foreach (var v in vertices) {
				if (math.dot(v, forward) <= front + FrontDepth) {
					top = math.max(top, v.y);
				}
			}

			float minRight = float.MaxValue, maxRight = float.MinValue, minAlong = float.MaxValue, maxAlong = float.MinValue;
			foreach (var v in vertices) {
				var along = math.dot(v, forward);
				if (along > front + FrontDepth || v.y < top - BarThickness) {
					continue;
				}
				var across = math.dot(v, right);
				minRight = math.min(minRight, across);
				maxRight = math.max(maxRight, across);
				minAlong = math.min(minAlong, along);
				maxAlong = math.max(maxAlong, along);
			}

			var width = maxRight - minRight;
			var height = top - floor;
			if (height < MinHeightAboveFloor) {
				height = TableReferenceFrame.DefaultLockbarHeight;
			}
			var center = right * ((minRight + maxRight) * 0.5f) + forward * ((minAlong + maxAlong) * 0.5f);
			center.y = top;
			var lockbar = new LockbarReference(center, width, height, LockbarSource.Authored);
			return lockbar.IsValid ? lockbar : null;
		}
	}
}
