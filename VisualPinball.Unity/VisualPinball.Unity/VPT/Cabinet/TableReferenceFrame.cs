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
using UnityEngine;

namespace VisualPinball.Unity
{
	/// <summary>
	/// The table's physical frame F, in world space: its origin is the floor point below the lockbar's centre,
	/// +Y is up and +Z runs along the table, from the lockbar towards the backbox. It is level: the heading is
	/// the playfield's long axis projected onto the horizontal, so the playfield's render slope never tilts it.
	/// </summary>
	/// <remarks>
	/// The world is metric (see <see cref="Physics.ScaleInv"/>). Compute F after the table is activated, because
	/// <see cref="PlayfieldComponent"/> rotates the playfield around the world origin in <c>Awake</c>, or pass a
	/// playfield matrix that went through <see cref="ActivatedPlayfieldToWorld"/>. A table without an authored
	/// <see cref="LockbarReference"/> gets an estimated one (<see cref="EstimateLockbar"/>).
	/// </remarks>
	public readonly struct TableReferenceFrame
	{
		/// <summary>How high above the floor an estimated lockbar is, in metres.</summary>
		public const float DefaultLockbarHeight = 0.93f;

		/// <summary>How far an estimated lockbar's centre is in front of the playfield's front edge, horizontally, in metres.</summary>
		public const float EstimatedLockbarFrontMargin = 0.05f;

		/// <summary>How far an estimated lockbar's top is above the playfield's front edge, in metres.</summary>
		public const float EstimatedLockbarRise = 0.08f;

		/// <summary>How far an estimated lockbar reaches past the playfield on each side, in metres.</summary>
		public const float EstimatedLockbarSideMargin = 0.095f;

		/// <summary>The floor point below the lockbar's centre, in world space.</summary>
		public readonly float3 Origin;

		/// <summary>The frame's orientation in world space, a rotation around the vertical only.</summary>
		public readonly quaternion Rotation;

		/// <summary>The lockbar's centre in world space.</summary>
		public readonly float3 LockbarCenter;

		/// <summary>The lockbar the frame was built from, authored or estimated, in table-root space.</summary>
		public readonly LockbarReference Lockbar;

		/// <summary>The playfield's physical width, in metres.</summary>
		public readonly float PlayfieldWidth;

		/// <summary>The playfield's physical length, in metres.</summary>
		public readonly float PlayfieldLength;

		private TableReferenceFrame(float3 origin, quaternion rotation, float3 lockbarCenter, LockbarReference lockbar, float playfieldWidth, float playfieldLength)
		{
			Origin = origin;
			Rotation = rotation;
			LockbarCenter = lockbarCenter;
			Lockbar = lockbar;
			PlayfieldWidth = playfieldWidth;
			PlayfieldLength = playfieldLength;
		}

		/// <summary>Whether the lockbar was guessed rather than authored.</summary>
		public bool IsEstimated => Lockbar.Source == LockbarSource.Estimated;

		/// <summary>How high the lockbar is above the floor, in metres.</summary>
		public float LockbarHeight => Lockbar.HeightAboveFloor;

		/// <summary>How wide the lockbar is, in metres.</summary>
		public float LockbarWidth => Lockbar.Width;

		/// <summary>+Z of the frame in world space: along the table, away from the player. Always horizontal.</summary>
		public float3 Forward => math.mul(Rotation, new float3(0f, 0f, 1f));

		/// <summary>+X of the frame in world space: to the player's right. Always horizontal.</summary>
		public float3 Right => math.mul(Rotation, new float3(1f, 0f, 0f));

		/// <summary>+Y of the frame in world space: up.</summary>
		public float3 Up => new(0f, 1f, 0f);

		/// <summary>The frame's heading around the vertical, in degrees (0 when it looks along world +Z).</summary>
		public float HeadingDegrees => HeadingOf(Forward);

		/// <summary>From the frame's space to world space.</summary>
		public float4x4 LocalToWorld => float4x4.TRS(Origin, Rotation, new float3(1f));

		/// <summary>From world space to the frame's space.</summary>
		public float4x4 WorldToLocal => math.inverse(LocalToWorld);

		/// <summary>A point in the frame's space, in world space.</summary>
		public float3 ToWorld(float3 framePoint) => Origin + math.mul(Rotation, framePoint);

		/// <summary>A world point in the frame's space.</summary>
		public float3 FromWorld(float3 worldPoint) => math.mul(math.conjugate(Rotation), worldPoint - Origin);

		/// <summary>A world direction in the frame's space.</summary>
		public float3 DirectionFromWorld(float3 worldDirection) => math.mul(math.conjugate(Rotation), worldDirection);

		public override string ToString() => $"table frame at {Origin}, heading {HeadingDegrees:0.0}°, {Lockbar}";

		#region Computation

		/// <summary>
		/// Builds the frame.
		/// </summary>
		/// <param name="tableToWorld">The table root's local-to-world matrix.</param>
		/// <param name="playfieldToWorld">The playfield's local-to-world matrix, after activation (see <see cref="ActivatedPlayfieldToWorld"/>).</param>
		/// <param name="left">The playfield's left edge, in VPX units (<see cref="PlayfieldComponent.Left"/>).</param>
		/// <param name="right">The playfield's right edge, in VPX units.</param>
		/// <param name="top">The playfield's back edge, in VPX units.</param>
		/// <param name="bottom">The playfield's front edge, in VPX units.</param>
		/// <param name="authored">The table's own lockbar reference, if it has one. Ignored when it's not valid.</param>
		public static TableReferenceFrame Compute(float4x4 tableToWorld, float4x4 playfieldToWorld,
			float left, float right, float top, float bottom, LockbarReference? authored = null)
		{
			var heading = PlayfieldHeading(tableToWorld, playfieldToWorld, left, right, top, bottom);
			var lockbar = authored is { IsValid: true } a
				? new LockbarReference(a.Center, a.Width, a.HeightAboveFloor, LockbarSource.Authored)
				: EstimateLockbar(tableToWorld, playfieldToWorld, left, right, top, bottom);

			var lockbarCenter = math.transform(tableToWorld, lockbar.Center);
			var origin = lockbarCenter - new float3(0f, lockbar.HeightAboveFloor, 0f);
			var rotation = quaternion.LookRotation(heading, new float3(0f, 1f, 0f));
			return new TableReferenceFrame(origin, rotation, lockbarCenter, lockbar,
				PlayfieldSize(right, left), PlayfieldSize(bottom, top));
		}

		/// <summary>
		/// The direction from the playfield's front edge to its back edge, projected onto the horizontal and
		/// normalized. Falls back to the table root's forward, then world +Z, if the playfield is vertical.
		/// </summary>
		public static float3 PlayfieldHeading(float4x4 tableToWorld, float4x4 playfieldToWorld, float left, float right, float top, float bottom)
		{
			var vpxToWorld = math.mul(playfieldToWorld, Physics.VpxToWorld);
			var centerX = (left + right) * 0.5f;
			var front = math.transform(vpxToWorld, new float3(centerX, bottom, 0f));
			var back = math.transform(vpxToWorld, new float3(centerX, top, 0f));
			if (TryHorizontal(back - front, out var heading)) {
				return heading;
			}
			if (TryHorizontal(math.mul(tableToWorld, new float4(0f, 0f, 1f, 0f)).xyz, out heading)) {
				return heading;
			}
			return new float3(0f, 0f, 1f);
		}

		/// <summary>
		/// Guesses the lockbar of a table that doesn't say where it is: centred in front of the playfield's front
		/// edge, a little above it, a bit wider than the playfield, and <see cref="DefaultLockbarHeight"/> above
		/// the floor.
		/// </summary>
		/// <returns>The estimate, in table-root space.</returns>
		public static LockbarReference EstimateLockbar(float4x4 tableToWorld, float4x4 playfieldToWorld, float left, float right, float top, float bottom)
		{
			var heading = PlayfieldHeading(tableToWorld, playfieldToWorld, left, right, top, bottom);
			var vpxToWorld = math.mul(playfieldToWorld, Physics.VpxToWorld);
			var frontEdge = math.transform(vpxToWorld, new float3((left + right) * 0.5f, bottom, 0f));
			var lockbarWorld = frontEdge - heading * EstimatedLockbarFrontMargin + new float3(0f, EstimatedLockbarRise, 0f);
			var lockbarTable = math.transform(math.inverse(tableToWorld), lockbarWorld);
			var width = PlayfieldSize(right, left) + 2f * EstimatedLockbarSideMargin;
			return new LockbarReference(lockbarTable, width, DefaultLockbarHeight, LockbarSource.Estimated);
		}

		/// <summary>
		/// The playfield's local-to-world matrix as it will be once the table is activated:
		/// <see cref="PlayfieldComponent"/> rotates it around the world origin by its render slope in <c>Awake</c>.
		/// </summary>
		public static float4x4 ActivatedPlayfieldToWorld(float4x4 playfieldToWorld, float renderSlope)
		{
			var tilt = float4x4.RotateX(math.radians(-renderSlope));
			return math.mul(tilt, playfieldToWorld);
		}

		/// <summary>The heading of a horizontal direction around the vertical, in degrees, 0 along world +Z, clockwise seen from above.</summary>
		public static float HeadingOf(float3 direction) => math.degrees(math.atan2(direction.x, direction.z));

		private static bool TryHorizontal(float3 direction, out float3 horizontal)
		{
			direction.y = 0f;
			var length = math.length(direction);
			if (length < 1e-6f || !math.isfinite(length)) {
				horizontal = default;
				return false;
			}
			horizontal = direction / length;
			return true;
		}

		private static float PlayfieldSize(float max, float min) => math.abs(max - min) * Physics.ScaleInv;

		#endregion

		#region Unity

		/// <summary>
		/// Builds the frame of a table in the scene.
		/// </summary>
		/// <param name="table">The table.</param>
		/// <param name="authored">The table's lockbar reference, or null to take its cabinet's (<see cref="CabinetComponent"/>), or estimate it if it has none.</param>
		/// <param name="simulateActivation">
		/// Whether the table isn't activated yet, so the playfield's render slope has to be applied here. Leave it
		/// off for a running table, whose playfield is already tilted.
		/// </param>
		/// <exception cref="ArgumentException">The table has no playfield.</exception>
		public static TableReferenceFrame FromTable(TableComponent table, LockbarReference? authored = null, bool simulateActivation = false)
		{
			if (!table) {
				throw new ArgumentNullException(nameof(table));
			}
			var playfield = table.GetComponentInChildren<PlayfieldComponent>(true);
			if (!playfield) {
				throw new ArgumentException($"Table {table.name} has no playfield.", nameof(table));
			}
			if (authored == null) {
				var cabinet = table.GetComponentInChildren<CabinetComponent>(true);
				if (cabinet) {
					authored = cabinet.GetLockbar(table.transform);
				}
			}
			float4x4 playfieldToWorld = playfield.transform.localToWorldMatrix;
			if (simulateActivation) {
				playfieldToWorld = ActivatedPlayfieldToWorld(playfieldToWorld, playfield.RenderSlope);
			}
			return Compute(table.transform.localToWorldMatrix, playfieldToWorld,
				playfield.Left, playfield.Right, playfield.Top, playfield.Bottom, authored);
		}

		#endregion
	}
}
