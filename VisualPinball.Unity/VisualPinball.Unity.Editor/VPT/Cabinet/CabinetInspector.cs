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
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace VisualPinball.Unity.Editor
{
	[CustomEditor(typeof(CabinetComponent))]
	public class CabinetInspector : UnityEditor.Editor
	{
		public override void OnInspectorGUI()
		{
			var cabinet = (CabinetComponent)target;
			serializedObject.Update();

			var hasLockbar = serializedObject.FindProperty(nameof(CabinetComponent.HasLockbar));
			EditorGUILayout.PropertyField(hasLockbar, new GUIContent("Lockbar"));
			using (new EditorGUI.DisabledScope(!hasLockbar.boolValue)) {
				EditorGUI.indentLevel++;
				EditorGUILayout.PropertyField(serializedObject.FindProperty(nameof(CabinetComponent.LockbarCenter)), new GUIContent("Center"));
				EditorGUILayout.PropertyField(serializedObject.FindProperty(nameof(CabinetComponent.LockbarWidth)), new GUIContent("Width"));
				EditorGUILayout.PropertyField(serializedObject.FindProperty(nameof(CabinetComponent.LockbarHeight)), new GUIContent("Height Above Floor"));
				EditorGUI.indentLevel--;
			}
			serializedObject.ApplyModifiedProperties();

			if (GUILayout.Button("Fit from cabinet mesh")) {
				FitFromMesh(cabinet);
			}

			if (!hasLockbar.boolValue) {
				EditorGUILayout.HelpBox("Without a lockbar, VR estimates it from the playfield's front edge.", MessageType.Info);
			}
		}

		private void OnSceneGUI()
		{
			var cabinet = (CabinetComponent)target;
			if (!cabinet.HasLockbar) {
				return;
			}
			var world = cabinet.transform.TransformPoint(cabinet.LockbarCenter);
			EditorGUI.BeginChangeCheck();
			var moved = Handles.PositionHandle(world, cabinet.transform.rotation);
			if (EditorGUI.EndChangeCheck()) {
				Undo.RecordObject(cabinet, "Move lockbar");
				cabinet.LockbarCenter = cabinet.transform.InverseTransformPoint(moved);
				PrefabUtility.RecordPrefabInstancePropertyModifications(cabinet);
				EditorUtility.SetDirty(cabinet);
			}
		}

		private static void FitFromMesh(CabinetComponent cabinet)
		{
			var tableRoot = cabinet.TableRoot;
			var worldToTable = tableRoot ? (float4x4)tableRoot.worldToLocalMatrix : float4x4.identity;
			var vertices = new List<float3>();
			foreach (var filter in cabinet.GetComponentsInChildren<MeshFilter>(true)) {
				// the backbox isn't part of the cabinet's body
				if (filter.GetComponentInParent<BackboxComponent>(true) || !filter.sharedMesh) {
					continue;
				}
				Vector3[] meshVertices;
				try {
					meshVertices = filter.sharedMesh.vertices;
				} catch (Exception e) {
					Debug.LogWarning($"Can't read the vertices of {filter.name}: {e.Message}");
					continue;
				}
				var toTable = math.mul(worldToTable, (float4x4)filter.transform.localToWorldMatrix);
				foreach (var v in meshVertices) {
					vertices.Add(math.transform(toTable, v));
				}
			}

			var forward = new float3(0f, 0f, 1f);
			var table = tableRoot ? tableRoot.GetComponent<TableComponent>() : null;
			var playfield = table ? table.GetComponentInChildren<PlayfieldComponent>(true) : null;
			if (playfield) {
				var playfieldToTable = math.mul(worldToTable, (float4x4)playfield.transform.localToWorldMatrix);
				forward = TableReferenceFrame.PlayfieldHeading(float4x4.identity, playfieldToTable, playfield.Left, playfield.Right, playfield.Top, playfield.Bottom);
			}

			var lockbar = CabinetLockbarFit.FromVertices(vertices, forward);
			if (lockbar == null) {
				EditorUtility.DisplayDialog("Fit from cabinet mesh", "The cabinet has no mesh to fit the lockbar to.", "OK");
				return;
			}
			Undo.RecordObject(cabinet, "Fit lockbar from cabinet mesh");
			cabinet.SetLockbar(lockbar.Value, tableRoot);
			PrefabUtility.RecordPrefabInstancePropertyModifications(cabinet);
			EditorUtility.SetDirty(cabinet);
		}
	}
}
