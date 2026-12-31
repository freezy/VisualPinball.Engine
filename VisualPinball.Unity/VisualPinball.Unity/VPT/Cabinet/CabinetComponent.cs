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

using Unity.Mathematics;
using UnityEngine;

namespace VisualPinball.Unity
{
	/// <summary>
	/// Marks the table's cabinet, and says where its lockbar is.
	/// </summary>
	/// <remarks>
	/// Tooling uses it to locate the cabinet: the package screenshot generator hides every GameObject tagged with
	/// this component (remembering and restoring its active state) so the cabinet does not appear in the top-down
	/// playfield screenshots, and the player's cabinet view hides it, which is why it is packaged too.
	///
	/// The lockbar is what places the table in VR (see <see cref="TableReferenceFrame"/>). It's stored in the
	/// cabinet's own space, so it moves with the cabinet, and handed out in the table root's space.
	/// </remarks>
	[AddComponentMenu("Pinball/Cabinet")]
	[DisallowMultipleComponent]
	[PackAs("Cabinet")]
	public class CabinetComponent : MonoBehaviour, IPackable
	{
		#region Data

		[Tooltip("Whether this cabinet says where its lockbar is. Without it, VR estimates the lockbar from the playfield.")]
		public bool HasLockbar;

		[Tooltip("The centre of the lockbar's top, in the cabinet's space, in metres.")]
		public Vector3 LockbarCenter;

		[Tooltip("How wide the lockbar is, in metres.")]
		[Min(0f)]
		public float LockbarWidth = 0.72f;

		[Tooltip("How far the floor is below the lockbar's top, in metres.")]
		[Min(0f)]
		public float LockbarHeight = TableReferenceFrame.DefaultLockbarHeight;

		#endregion

		#region Lockbar

		/// <summary>
		/// The authored lockbar in the space of the given table root, or null when the cabinet doesn't have one
		/// or it isn't valid.
		/// </summary>
		public LockbarReference? GetLockbar(Transform tableRoot)
		{
			if (!HasLockbar) {
				return null;
			}
			var world = transform.TransformPoint(LockbarCenter);
			var center = tableRoot ? tableRoot.InverseTransformPoint(world) : world;
			var lockbar = new LockbarReference(center, LockbarWidth, LockbarHeight, LockbarSource.Authored);
			return lockbar.IsValid ? lockbar : null;
		}

		/// <summary>The authored lockbar in the space of the table this cabinet belongs to.</summary>
		public LockbarReference? GetLockbar() => GetLockbar(TableRoot);

		/// <summary>Sets the lockbar from one in the table root's space.</summary>
		public void SetLockbar(LockbarReference lockbar, Transform tableRoot)
		{
			var world = tableRoot ? tableRoot.TransformPoint(lockbar.Center) : (Vector3)lockbar.Center;
			LockbarCenter = transform.InverseTransformPoint(world);
			LockbarWidth = lockbar.Width;
			LockbarHeight = lockbar.HeightAboveFloor;
			HasLockbar = true;
		}

		/// <summary>The table root this cabinet belongs to.</summary>
		public Transform TableRoot {
			get {
				var table = GetComponentInParent<TableComponent>(true);
				return table ? table.transform : null;
			}
		}

		private void OnDrawGizmosSelected()
		{
			var root = TableRoot;
			var lockbar = GetLockbar(root);
			if (lockbar == null) {
				return;
			}
			var toWorld = root ? (float4x4)root.localToWorldMatrix : float4x4.identity;
			DrawLockbarGizmo(lockbar.Value, toWorld);
		}

		/// <summary>Draws the lockbar as a bar, with a line down to the floor.</summary>
		public static void DrawLockbarGizmo(LockbarReference lockbar, float4x4 tableToWorld)
		{
			var center = (Vector3)math.transform(tableToWorld, lockbar.Center);
			var right = math.mul(tableToWorld, new float4(1f, 0f, 0f, 0f)).xyz;
			right.y = 0f;
			right = math.lengthsq(right) > 1e-8f ? math.normalize(right) : new float3(1f, 0f, 0f);
			var half = (Vector3)(right * lockbar.Width * 0.5f);
			var floor = center + Vector3.down * lockbar.HeightAboveFloor;

			var color = Gizmos.color;
			Gizmos.color = lockbar.IsAuthored ? new Color(1f, 0.6f, 0.1f) : new Color(0.6f, 0.6f, 0.6f);
			Gizmos.DrawLine(center - half, center + half);
			Gizmos.DrawWireCube(center, new Vector3(0.02f, 0.02f, 0.02f));
			Gizmos.DrawLine(center, floor);
			Gizmos.DrawLine(floor - half * 0.25f, floor + half * 0.25f);
			Gizmos.color = color;
		}

		#endregion

		#region Packaging

		public byte[] Pack() => CabinetPackable.Pack(this);

		public byte[] PackReferences(Transform root, PackagedRefs refs, PackagedFiles files) => null;

		public void Unpack(byte[] bytes) => CabinetPackable.Unpack(bytes, this);

		public void UnpackReferences(byte[] bytes, Transform root, PackagedRefs refs, PackagedFiles files) { }

		#endregion
	}

	public struct CabinetPackable
	{
		/// <summary>The lockbar, in the cabinet's space. Absent when the cabinet has none, and in packages from before.</summary>
		public CabinetLockbarPackable? Lockbar;

		public static byte[] Pack(CabinetComponent comp)
		{
			return PackageApi.Packer.Pack(new CabinetPackable {
				Lockbar = comp.HasLockbar
					? new CabinetLockbarPackable {
						Center = comp.LockbarCenter,
						Width = comp.LockbarWidth,
						HeightAboveFloor = comp.LockbarHeight,
					}
					: null,
			});
		}

		public static void Unpack(byte[] bytes, CabinetComponent comp)
		{
			var data = bytes == null || bytes.Length == 0 ? default : PackageApi.Packer.Unpack<CabinetPackable>(bytes);
			comp.HasLockbar = false;
			if (data.Lockbar is { Center: { } packedCenter } lockbar) {
				Vector3 center = packedCenter;
				// a lockbar that can't be used is no lockbar, rather than an authored one the runtime ignores
				if (!float.IsFinite(center.x) || !float.IsFinite(center.y) || !float.IsFinite(center.z)
				    || !float.IsFinite(lockbar.Width) || lockbar.Width <= 0f
				    || !float.IsFinite(lockbar.HeightAboveFloor) || lockbar.HeightAboveFloor <= 0f) {
					return;
				}
				comp.HasLockbar = true;
				comp.LockbarCenter = center;
				comp.LockbarWidth = lockbar.Width;
				comp.LockbarHeight = lockbar.HeightAboveFloor;
			}
		}
	}

	public struct CabinetLockbarPackable
	{
		/// <summary>Null when missing, which makes the lockbar unusable.</summary>
		public PackableFloat3? Center;
		public float Width;
		public float HeightAboveFloor;
	}
}
