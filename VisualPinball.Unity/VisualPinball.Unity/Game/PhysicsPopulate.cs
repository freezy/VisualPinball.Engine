using System;
using System.Runtime.InteropServices;
using NativeTrees;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;

namespace VisualPinball.Unity
{
	[BurstCompile(FloatPrecision.Medium, FloatMode.Fast, CompileSynchronously = true)]
	internal static class PhysicsPopulate
	{
		[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
		public delegate void PopulateFn(IntPtr colliders, IntPtr octree);

		[BurstCompile]
		public static unsafe void PopulateUnsafe(IntPtr collidersPtr, IntPtr octreePtr)
		{
			ref var colliders = ref UnsafeUtility.AsRef<NativeColliders>(collidersPtr.ToPointer());
			ref var octree = ref UnsafeUtility.AsRef<NativeOctree<int>>(octreePtr.ToPointer());

			for (var i = 0; i < colliders.Length; i++) {
				octree.Insert(i, colliders.GetAabb(i));
			}
		}


		[BurstCompile]
		public static void Populate(ref NativeColliders colliders, ref NativeOctree<int> octree)
		{
			for (var i = 0; i < colliders.Length; i++) {
				octree.Insert(i, colliders.GetAabb(i));
			}
		}

		public static FunctionPointer<PopulateFn> Ptr;

		[BurstCompile]
		internal static void PopulateUnified(ref NativeColliders colliders, ref NativeOctree<int> octree, ref UnifiedZones zones,
			ref NativeParallelHashMap<int, DropTargetState> drops, ref NativeParallelHashMap<int, HitTargetState> targets)
		{
			// Zone crossings are computed along accepted segments. Keeping
			// their polygons in the tree would re-query every edge on impacts.
			for (var i = 0; i < colliders.Length; i++) {
				var id = colliders.GetItemId(i);
				if (zones.Contains(id)) continue;
				var box = colliders.GetAabb(i);
				if (drops.TryGetValue(id, out var target)) box.ZLow -= target.Animation.DropDistance;
				if (targets.TryGetValue(id, out var standup)) standup.Blade.Expand(ref box);
				octree.Insert(i, box);
			}
		}

		public static void Init()
		{
			Ptr = BurstCompiler.CompileFunctionPointer<PopulateFn>(PopulateUnsafe);
		}
	}
}
