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

// ReSharper disable EventNeverSubscribedTo.Global

using System;
using Unity.Mathematics;
using UnityEngine;
using VisualPinball.Engine.Game;
using VisualPinball.Engine.VPT.Flipper;
using VisualPinball.Unity.Collections;

namespace VisualPinball.Unity
{
	/// <summary>
	/// The scripting API of the flipper.
	/// </summary>
	[Api]
	public class FlipperApi : CollidableApi<FlipperComponent, FlipperColliderComponent, FlipperData>,
		IApi, IApiHittable, IApiRotatable, IApiCollidable, IApiSwitchDevice, IApiSwitch, IApiCoilDevice, IApiWireDeviceDest
	{
		/// <summary>
		/// Event emitted when the table is started.
		/// </summary>
		public event EventHandler Init;
		public event EventHandler<FlipperActuationEventArgs> Actuated;

		internal void OnActuated(float angle, bool energized) =>
			Actuated?.Invoke(this, new FlipperActuationEventArgs(angle, energized));
		/// <summary>
		/// Event emitted when the flipper was touched by the ball, but did
		/// not collide.
		/// </summary>
		public event EventHandler<HitEventArgs> Hit;

		/// <summary>
		/// Event emitted when the flipper collided with the ball.
		/// </summary>
		public event EventHandler<CollideEventArgs> Collide;

		/// <summary>
		/// Event emitted when the flipper comes to rest, i.e. moves back to
		/// the resting position.
		/// </summary>
		public event EventHandler<RotationEventArgs> LimitBos;

		/// <summary>
		/// Event emitted when the flipper reaches its end position.
		/// </summary>
		public event EventHandler<RotationEventArgs> LimitEos;

		/// <summary>
		/// Event emitted when the trigger is switched on or off.
		/// </summary>
		public event EventHandler<SwitchEventArgs> Switch;

		// todo
		public event EventHandler Timer;

		public int ColliderId { get; private set; }
		public float RestAngle { get; private set; }
		public float EndAngle { get; private set; }

		private bool _isEos;

		internal FlipperApi(GameObject go, Player player, PhysicsEngine physicsEngine) : base(go, player, physicsEngine)
		{
			RestAngle = MainComponent.StartAngle;
			EndAngle = MainComponent.EndAngle;
			_mainCoil = new DeviceCoil(Player, OnMainCoilEnabled, OnMainCoilDisabled, OnMainCoilEnabledSimThread, OnMainCoilDisabledSimThread);
			_holdCoil = new DeviceCoil(Player, OnHoldCoilEnabled, OnHoldCoilDisabled, OnHoldCoilEnabledSimThread, OnHoldCoilDisabledSimThread);
		}

		void IApi.OnInit(BallManager ballManager)
		{
			base.OnInit(ballManager);
			Init?.Invoke(this, EventArgs.Empty);
		}

		void IApi.OnDestroy()
		{
		}

		/// <summary>
		/// Enables the flipper's solenoid, making the flipper to start moving
		/// to its end position.
		/// </summary>
		public void RotateToEnd()
		{
			PhysicsEngine.MutateState((ref PhysicsState state) => {
				ref var flipperState = ref state.FlipperStates.GetValueByRef(ItemId);
				flipperState.Movement.EnableRotateEvent = 1;
				flipperState.Movement.StartRotateToEndTime = state.Env.TimeMsec;
				flipperState.Movement.AngleAtRotateToEnd = flipperState.Movement.Angle;
				if (!flipperState.Solenoid.Value) state.EventQueue.Enqueue(new EventData(
					EventId.FlipperEventsActuated, ItemId, 0, flipperState.Movement.Angle, 1));
				flipperState.Solenoid.Value = true;
			});
		}

		/// <summary>
		/// Disables the flipper's solenoid, making the flipper rotate back to
		/// its resting position.
		/// </summary>
		public void RotateToStart()
		{
			PhysicsEngine.MutateState((ref PhysicsState state) => {
				ref var flipperState = ref state.FlipperStates.GetValueByRef(ItemId);
				flipperState.Movement.EnableRotateEvent = -1;
				if (flipperState.Solenoid.Value) state.EventQueue.Enqueue(new EventData(
					EventId.FlipperEventsActuated, ItemId, 0, flipperState.Movement.Angle, 0));
				flipperState.Solenoid.Value = false;
			});
		}

		internal ref FlipperState State => ref PhysicsEngine.FlipperState(ItemId);

		internal float StartAngle
		{
			set {
				RestAngle = math.degrees(value);
				PhysicsEngine.MutateState((ref PhysicsState state) => {
					ref var flipperState = ref state.FlipperStates.GetValueByRef(ItemId);
					flipperState.Static.AngleStart = value;
				});
			}
		}

		#region Coil Handling

		private DeviceCoil _mainCoil;
		private DeviceCoil _holdCoil;

		IApiCoil IApiCoilDevice.Coil(string deviceItem) => Coil(deviceItem);
		IApiWireDest IApiWireDeviceDest.Wire(string deviceItem) => Coil(deviceItem);

		private IApiCoil Coil(string deviceItem) {
			return deviceItem switch {
				FlipperComponent.MainCoilItem => _mainCoil,
				FlipperComponent.HoldCoilItem => _holdCoil,
				_ => throw new ArgumentException($"Unknown flipper coil \"{deviceItem}\". Valid names are: [ \"{FlipperComponent.MainCoilItem}\", \"{FlipperComponent.HoldCoilItem}\" ].")
			};
		}

		private void OnMainCoilEnabled() => OnCoil(true, false);
		private void OnMainCoilDisabled() => OnCoil(false, false);
		private void OnHoldCoilEnabled() => OnCoil(true, true);
		private void OnHoldCoilDisabled() => OnCoil(false, true);

		// Simulation-thread coil callbacks: only set the solenoid flag and
		// enable-rotate-event, matching vpinball's SetSolenoidState pattern.
		// The flipper correction timestamps (StartRotateToEndTime, AngleAtRotateToEnd)
		// are NOT set here because they depend on PhysicsEngine.TimeMsec which is
		// only meaningful inside a physics tick. The physics loop will read
		// Solenoid.Value in UpdateVelocities and handle movement from there.
		private void OnMainCoilEnabledSimThread() => OnCoilSimThread(true, false);
		private void OnMainCoilDisabledSimThread() => OnCoilSimThread(false, false);
		private void OnHoldCoilEnabledSimThread() => OnCoilSimThread(true, true);
		private void OnHoldCoilDisabledSimThread() => OnCoilSimThread(false, true);

		private void OnCoilSimThread(bool enabled, bool isHoldCoil)
		{
			if (MainComponent.IsDualWound) {
				OnDualWoundCoilSimThread(enabled, isHoldCoil);
			} else {
				OnSingleWoundCoilSimThread(enabled);
			}
		}

		private void OnSingleWoundCoilSimThread(bool enabled)
		{
			ref var state = ref PhysicsEngine.FlipperState(ItemId);
			state.Movement.EnableRotateEvent = enabled ? (sbyte)1 : (sbyte)-1;
			if (state.Solenoid.Value != enabled) QueueActuation(state.Movement.Angle, enabled);
			state.Solenoid.Value = enabled;
		}

		private void OnDualWoundCoilSimThread(bool enabled, bool isHoldCoil)
		{
			ref var state = ref PhysicsEngine.FlipperState(ItemId);
			if (enabled) {
				if (!isHoldCoil) {
					state.Movement.EnableRotateEvent = 1;
					if (!state.Solenoid.Value) QueueActuation(state.Movement.Angle, true);
					state.Solenoid.Value = true;
				}
			} else {
				if (!isHoldCoil) {
					state.Movement.EnableRotateEvent = -1;
					if (state.Solenoid.Value) QueueActuation(state.Movement.Angle, false);
					state.Solenoid.Value = false;
				}
				// Note: dual-wound hold coil release with EOS handling requires
				// switch events which are main-thread only. The sim-thread path
				// handles the common single-wound and main-coil cases.
			}
		}

		private void QueueActuation(float angle, bool energized)
		{
			// NativeQueue must not be written while Unity drains it. Preserve the edge's
			// angle, then enqueue inside the next locked physics tick.
			PhysicsEngine.Schedule((ref PhysicsState state) => state.EventQueue.Enqueue(
				new EventData(EventId.FlipperEventsActuated, ItemId, 0, angle, energized ? 1 : 0)));
		}

		private void OnCoil(bool enabled, bool isHoldCoil)
		{
			if (MainComponent.IsDualWound) {
				OnDualWoundCoil(enabled, isHoldCoil);
			} else {
				OnSingleWoundCoil(enabled);
			}
		}

		private void OnSingleWoundCoil(bool enabled)
		{
			if (enabled) {
				RotateToEnd();
			} else {
				RotateToStart();
			}
		}

		private void OnDualWoundCoil(bool enabled, bool isHoldCoil)
		{
			if (enabled) {
				if (!isHoldCoil) {
					RotateToEnd();
				}

			} else {
				if (_isEos && isHoldCoil) {
					_isEos = false;
					Switch?.Invoke(this, new SwitchEventArgs(false));
					OnSwitch(false);
					RotateToStart();
				}

				if (!_isEos && !isHoldCoil) {
					RotateToStart();
				}
			}
		}

		#endregion

		#region Wiring

		public bool IsSwitchEnabled => SwitchHandler.IsEnabled;
		IApiSwitchStatus IApiSwitch.AddSwitchDest(SwitchConfig switchConfig, IApiSwitchStatus switchStatus) => AddSwitchDest(switchConfig, switchStatus);
		void IApiSwitch.AddWireDest(WireDestConfig wireConfig) => AddWireDest(wireConfig);
		void IApiSwitch.RemoveWireDest(string destId) => RemoveWireDest(destId);

		IApiSwitch IApiSwitchDevice.Switch(string deviceItem) => this;

		#endregion

		#region Events

		void IApiHittable.OnHit(int ballId, bool _)
		{
			Hit?.Invoke(this, new HitEventArgs(ballId));
		}

		void IApiRotatable.OnRotate(float speed, bool direction)
		{
			if (direction) {
				_isEos = true;
				LimitEos?.Invoke(this, new RotationEventArgs { AngleSpeed = speed });
				Switch?.Invoke(this, new SwitchEventArgs(true));
				OnSwitch(true);

			} else {
				LimitBos?.Invoke(this, new RotationEventArgs { AngleSpeed = speed });
			}
		}

		void IApiCollidable.OnCollide(int ballId, float hit)
		{
			Collide?.Invoke(this, new CollideEventArgs { FlipperHit = hit });
		}

		#endregion

		#region Collider Generation

		protected override void CreateColliders(ref ColliderReference colliders, float4x4 translateWithinPlayfieldMatrix, float margin)
		{
			// check which side we are at
			var multiplicator = 0.0f;
			var unified = PhysicsEngine != null && PhysicsEngine.UseUnifiedPhysics;
			if (!unified && ColliderComponent.useFlipperTricksPhysics) {
				multiplicator = MainComponent.StartAngle > MainComponent.EndAngle ? -1f : 1f; // usually: -1f = left flipper
			}

			// and add ColliderComponent.Overshoot to the endangle so that the bounding box is correctly calculated
			ColliderId = colliders.Add(
				new FlipperCollider(
					MainComponent.Height,
					MainComponent.FlipperRadiusMax,
					MainComponent.BaseRadius,
					MainComponent.EndRadius,
					MainComponent.StartAngle,
					MainComponent.EndAngle + ColliderComponent.Overshoot * multiplicator,
					GetColliderInfo(), unified
				),
				translateWithinPlayfieldMatrix
			);
			if (!unified && ColliderComponent.FlipperCorrection != null && !ColliderComponent.IsKinematic && PhysicsEngine != null) {
				ref var correctionTriggerState = ref PhysicsEngine.TriggerState(ColliderComponent.TriggerItemId);
				correctionTriggerState.FlipperCorrection.FlipperColliderId = ColliderId;
			}

		}

		#endregion
	}


	/// <summary>
	/// Event data when the ball collides with the flipper.
	/// </summary>
	public struct CollideEventArgs
	{
		/// <summary>
		/// The relative normal velocity with which the flipper was hit.
		/// </summary>
		public float FlipperHit;
	}
}
