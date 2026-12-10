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

// ReSharper disable AssignmentInConditionalExpression

using UnityEditor;
using UnityEngine;
using VisualPinball.Engine.VPT.Plunger;

namespace VisualPinball.Unity.Editor
{
	[CustomEditor(typeof(PlungerComponent)), CanEditMultipleObjects]
	public class PlungerInspector : MainInspector<PlungerData, PlungerComponent>
	{
		private SerializedProperty _widthProperty;
		private SerializedProperty _heightProperty;
		private SerializedProperty _knobProperty;
		private SerializedProperty _knobAxisProperty;
		private SerializedProperty _knobTravelProperty;

		protected override void OnEnable()
		{
			base.OnEnable();

			_widthProperty = serializedObject.FindProperty(nameof(PlungerComponent.Width));
			_heightProperty = serializedObject.FindProperty(nameof(PlungerComponent.Height));
			_knobProperty = serializedObject.FindProperty(nameof(PlungerComponent.Knob));
			_knobAxisProperty = serializedObject.FindProperty(nameof(PlungerComponent.KnobAxis));
			_knobTravelProperty = serializedObject.FindProperty(nameof(PlungerComponent.KnobTravel));
		}

		public override void OnInspectorGUI()
		{
			if (HasErrors()) {
				return;
			}

			BeginEditing();

			OnPreInspectorGUI();

			// position
			EditorGUI.BeginChangeCheck();
			var newPos = EditorGUILayout.Vector3Field(new GUIContent("Position", "The position of the plunger on the playfield."), MainComponent.Position);
			if (EditorGUI.EndChangeCheck()) {
				Undo.RecordObject(MainComponent.transform, "Change Plunger Position");
				MainComponent.Position = newPos;
			}

			PropertyField(_widthProperty, rebuildMesh: true);
			PropertyField(_heightProperty, rebuildMesh: true);

			PropertyField(_knobProperty);
			if (_knobProperty.hasMultipleDifferentValues || _knobProperty.objectReferenceValue) {
				// how the knob moves only matters once there is one
				EditorGUI.indentLevel++;
				PropertyField(_knobAxisProperty, "Axis");
				PropertyField(_knobTravelProperty, "Travel");
				EditorGUI.indentLevel--;
				if (_knobProperty.objectReferenceValue is Transform knob) {
					var table = MainComponent.GetComponentInParent<TableComponent>(true);
					if (MainComponent.transform.IsChildOf(knob)) {
						EditorGUILayout.HelpBox("The knob can't be the plunger itself or one of its parents: moving it would move the plunger.", MessageType.Warning);
					} else if (table && !knob.IsChildOf(table.transform)) {
						EditorGUILayout.HelpBox("The knob isn't part of this table, so it isn't exported with it.", MessageType.Warning);
					}
				}
			}

			base.OnInspectorGUI();

			EndEditing();
		}
	}
}
