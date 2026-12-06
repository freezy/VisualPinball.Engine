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
using Unity.Mathematics;

namespace VisualPinball.Unity
{
	/// <summary>Where a <see cref="LockbarReference"/> comes from.</summary>
	public enum LockbarSource
	{
		/// <summary>Guessed from the playfield, see <see cref="TableReferenceFrame.EstimateLockbar"/>.</summary>
		Estimated = 0,
		/// <summary>Set by the table's author on its cabinet.</summary>
		Authored = 1,
	}

	/// <summary>
	/// The physical reference of a table: where its lockbar is and how high above the floor. It's what lines
	/// the virtual table up with the user's real lockbar (or a chair, or the floor) in VR, see
	/// <see cref="TableReferenceFrame"/>.
	/// </summary>
	/// <remarks>
	/// Positions are in the space of the table's root (<see cref="TableComponent"/>), in metres, as they are once
	/// the table is activated: the root never moves, but a cabinet under the playfield tilts with it (see
	/// <see cref="TableReferenceFrame.FromTable"/>).
	/// </remarks>
	[Serializable]
	public struct LockbarReference : IEquatable<LockbarReference>
	{
		/// <summary>The centre of the lockbar's top, in table-root space, in metres.</summary>
		public float3 Center;

		/// <summary>How wide the lockbar is, in metres.</summary>
		public float Width;

		/// <summary>How far the floor is below <see cref="Center"/>, in metres.</summary>
		public float HeightAboveFloor;

		public LockbarSource Source;

		public LockbarReference(float3 center, float width, float heightAboveFloor, LockbarSource source)
		{
			Center = center;
			Width = width;
			HeightAboveFloor = heightAboveFloor;
			Source = source;
		}

		public bool IsAuthored => Source == LockbarSource.Authored;

		/// <summary>The point on the floor below the lockbar's centre, in table-root space.</summary>
		public float3 FloorPoint => new(Center.x, Center.y - HeightAboveFloor, Center.z);

		/// <summary>Whether the values are usable: finite, a positive width and the floor below the bar.</summary>
		public bool IsValid => math.all(math.isfinite(Center)) && math.isfinite(Width) && math.isfinite(HeightAboveFloor)
			&& Width > 0f && HeightAboveFloor > 0f;

		public bool Equals(LockbarReference other) => Center.Equals(other.Center) && Width.Equals(other.Width)
			&& HeightAboveFloor.Equals(other.HeightAboveFloor) && Source == other.Source;

		public override bool Equals(object obj) => obj is LockbarReference other && Equals(other);

		public override int GetHashCode() => HashCode.Combine(Center, Width, HeightAboveFloor, (int)Source);

		public override string ToString() => $"lockbar {Source} at {Center} ({Width:0.000} m wide, {HeightAboveFloor:0.000} m above the floor)";
	}
}
