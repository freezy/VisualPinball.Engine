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

// ReSharper disable InconsistentNaming

using NLog;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using Logger = NLog.Logger;

namespace VisualPinball.Unity
{
	[PackAs("DropTargetVisualAnimation")]
	[AddComponentMenu("Pinball/Animation/Drop Target Animation")]
	public class DropTargetAnimationComponent : AnimationComponent<bool>, IPackable
	{
		private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

		#region Data

		[Range(-180f, 180f)]
		[Tooltip("How far the drop target rotates back, when hit.")]
		public float RotationAngle = 2f;

		[Range(-180f, 180f)]
		[Tooltip("Duration of the rotation, in seconds.")]
		public float RotationDuration = 0.1f;

		[Tooltip("Animation curve of the rotation. Must rotate back and forth.")]
		public AnimationCurve RotationAnimationCurve = new(
			new Keyframe(0f, 0),
			new Keyframe(0.5f, 1),
			new Keyframe(1f, 0)
		);

		[Tooltip("The length the target drops, in VPX units.")]
		public float DropDistance = 52.0f;

		[Tooltip("Time in seconds after the hit for the drop target to drop.")]
		public float DropDelay = 0.1f;

		[Tooltip("Duration of the drop, in seconds.")]
		public float DropDuration = 0.3f;

		[Tooltip("Animation curve of the drop animation.")]
		public AnimationCurve DropAnimationCurve = AnimationCurve.EaseInOut(0, 0, 1f, 1);

		[Tooltip("Duration of the pull-up, in seconds.")]
		public float PullUpDuration = 0.5f;

		[Tooltip("Animation curve of the drop animation.")]
		public AnimationCurve PullUpAnimationCurve = AnimationCurve.EaseInOut(0, 0, 1f, 1);

		private float _startPos;
		private bool _isAnimating;
		private bool _isRotating;
		private bool _isDropping;
		private bool _isResetting;
		private bool _dropScheduled;
		private float _rotationElapsed;
		private float _dropElapsed;
		private float _resetStartY;
		private float _resetElapsed;
		private float _dropDistanceWorld;

		private Keyboard _keyboard;
		private IGamelogicEngine _gle;

		#endregion

		private void Start()
		{
			_startPos = transform.localPosition.y;
			_dropDistanceWorld = Physics.ScaleToWorld(DropDistance);
		}

		protected override void OnAnimationValueChanged(bool value)
		{
			if (value) {
				OnHit();
			} else {
				OnReset();
			}
		}

		private void OnHit()
		{
			if (_isAnimating) {
				return;
			}

			_isAnimating = true;
			_isRotating = true;
			_rotationElapsed = 0f;
			_dropScheduled = false;
			if (DropDelay == 0f) {
				StartDropAnimation();
			}
		}

		private void OnReset()
		{
			if (_isResetting) {
				return;
			}

			if (_isRotating) {
				transform.SetLocalXRotation(0f);
			}

			_isAnimating = true;
			_isResetting = true;
			_resetStartY = transform.localPosition.y;
			_resetElapsed = 0f;
			_isRotating = false;
			_isDropping = false;
			_dropScheduled = false;
		}

		private void Update()
		{
			if (_isRotating) {
				UpdateRotation();
			}

			if (_isDropping) {
				UpdateDrop();
			}

			if (_isResetting) {
				UpdateReset();
			}
		}

		private void UpdateRotation()
		{
			if (RotationDuration <= 0f) {
				transform.SetLocalXRotation(0f);
				_isRotating = false;
				return;
			}

			_rotationElapsed += Time.deltaTime;
			if (!_dropScheduled && DropDelay != 0f && _rotationElapsed >= DropDelay) {
				StartDropAnimation();
			}

			if (_rotationElapsed < RotationDuration) {
				var f = RotationAnimationCurve.Evaluate(_rotationElapsed / RotationDuration);
				transform.SetLocalXRotation(math.radians(f * RotationAngle));
				return;
			}

			// snap back to the start
			transform.SetLocalXRotation(0f);
			_isRotating = false;
		}

		private void StartDropAnimation()
		{
			if (_dropScheduled) {
				return;
			}

			_dropScheduled = true;
			_isDropping = true;
			_dropElapsed = 0f;
		}

		private void UpdateDrop()
		{
			if (DropDuration <= 0f) {
				SetLocalY(_startPos - _dropDistanceWorld);
				_isDropping = false;
				_isAnimating = false;
				return;
			}

			_dropElapsed += Time.deltaTime;
			if (_dropElapsed < DropDuration) {
				var f = DropAnimationCurve.Evaluate(_dropElapsed / DropDuration);
				SetLocalY(_startPos - f * _dropDistanceWorld);
				return;
			}

			// finally, snap to the curve's final value
			SetLocalY(_startPos - _dropDistanceWorld);
			_isDropping = false;
			_isAnimating = false;
		}

		private void UpdateReset()
		{
			if (PullUpDuration <= 0f) {
				SetLocalY(_startPos);
				_isResetting = false;
				_isAnimating = false;
				return;
			}

			_resetElapsed += Time.deltaTime;
			if (_resetElapsed < PullUpDuration) {
				var f = PullUpAnimationCurve.Evaluate(_resetElapsed / PullUpDuration);
				SetLocalY(math.lerp(_resetStartY, _startPos, f));
				return;
			}

			// finally, snap to the curve's final value
			SetLocalY(_startPos);
			_isResetting = false;
			_isAnimating = false;
		}

		private void SetLocalY(float y)
		{
			var pos = transform.localPosition;
			pos.y = y;
			transform.localPosition = pos;
		}

		#region Packaging

		public byte[] Pack() => DropTargetVisualAnimationPackable.Pack(this);

		public byte[] PackReferences(Transform root, PackagedRefs refs, PackagedFiles files)
			=> DropTargetVisualAnimationReferencesPackable.Pack(this, refs);

		public void Unpack(byte[] bytes) => DropTargetVisualAnimationPackable.Unpack(bytes, this);

		public void UnpackReferences(byte[] data, Transform root, PackagedRefs refs, PackagedFiles files)
			=> DropTargetVisualAnimationReferencesPackable.Unpack(data, this, refs);

		#endregion

	}
}
