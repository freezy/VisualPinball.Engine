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

using System;
using Unity.Mathematics;
using UnityEngine;

namespace VisualPinball.Unity
{
	[ExecuteAlways]
	public class CameraClipPlane : MonoBehaviour
	{

		[NonSerialized]
		private Camera _camera;

		//Stores the table bounds.
		private Bounds _tableBounds;
		private Vector3 _previousCameraPosition = Vector3.zero;
		private bool _stale;

		/// <summary>
		/// Stops every clip plane writer from touching any camera, e.g. while a VR host owns the camera's near and
		/// far planes. The cameras keep the planes they have.
		/// </summary>
		public static bool Suspended { get; set; }

		[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
		private static void ResetSuspended() => Suspended = false;

		private void OnEnable()
		{
			SetClipPlanes(0.001f, 9f);
			// for the table again, also where the camera was when it was disabled
			_stale = true;
		}

		private void Awake()
		{
			RetrieveCameraComponent();
		}

		private void Update()
		{
			if(_camera == null)
			{
				RetrieveCameraComponent();
			}

			if(_camera != null)
			{
				// nothing is written while suspended or in stereo: the planes are brought up to date once that ends,
				// even if the camera doesn't move then
				if(Suspended || _camera.stereoEnabled)
				{
					_stale = true;
					return;
				}
				if(_stale || _previousCameraPosition != _camera.transform.position)
				{
					// without a table yet they stay out of date, also when the camera doesn't move until there is one
					_stale = !UpdateClipPlanes();
					_previousCameraPosition = _camera.transform.position;
				}
			}
		}

		/// <summary>
		/// Updates the camera clipping planes based on the table bounds.
		/// </summary>
		/// <returns>Whether the planes were set.</returns>
		private bool UpdateClipPlanes()
		{

			//Early out if no table is selected.
			if(!TableSelector.Instance.HasSelectedTable)
			{
				return false;
			}

			//Early out if we don't have a camera to work on.
			if(_camera == null)
			{
				return false;
			}

			//Get selected table reference.
			var table = TableSelector.Instance.SelectedTable;

			if(Application.isPlaying)
			{
				_tableBounds = table._tableBounds;  //When playing at runtime, get the stored table bounds value instead of calculating.
			}
			else
			{
				_tableBounds = table.GetTableBounds();  //When in editor, calculate the bounds in case things have changed.
			}

			var trans = _camera.transform;

			var cameraPos = trans.position; // camera position.
			var sphereExtent = _tableBounds.extents.magnitude; //sphere radius of the bounds.
			float cameraToCenter = Vector3.Distance(cameraPos, _tableBounds.center);
			var nearPlane = math.max(cameraPos.magnitude - sphereExtent, 0.001f); //Assign initial near plane used when camera is not in the sphere.
			var farPlane = math.max(1f, nearPlane + sphereExtent * 2f); //initial far bounds

			if(cameraToCenter < sphereExtent)
			{
				nearPlane = 0.01f; //camera is in the bounds so drop the near plane to very low.
				farPlane = math.max(0.01f, sphereExtent + Vector3.Distance(cameraPos, _tableBounds.center)); //set far plane to delta between camera and furthest bound.

			}

			SetClipPlanes(nearPlane, farPlane);
			return true;
		}

		/// <summary>
		/// Gets the currently active or attached camera component.
		/// </summary>
		private void RetrieveCameraComponent()
		{
			_camera = GetComponent<Camera>(); //Get the camera component we are attached to if present.

			if(_camera == null)
			{
				_camera = UnityEngine.Camera.current;  //Get the current active camera if not on the camera component.
			}

		}

		/// <summary>
		/// Sets the camera clipping planes based on manually derived values.
		/// </summary>
		/// <param name="near">The near clip plane value</param>
		/// <param name="far">The far clip plane value</param>
		/// <returns>False when no camera could be found.</returns>
		private void SetClipPlanes(float near, float far)
		{
			// a headset's camera has its own planes
			if(_camera == null || Suspended || _camera.stereoEnabled)
			{
				return;
			}

			_camera.nearClipPlane = math.max(0.001f, near);
			_camera.farClipPlane = math.max(0.01f, far);
		}
	}
}
