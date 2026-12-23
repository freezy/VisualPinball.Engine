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
using System.Linq;
using Unity.Mathematics;
using UnityEngine;
using VisualPinball.Engine.VPT.Bumper;
using VisualPinball.Unity.Collections;

namespace VisualPinball.Unity
{
	public class BumperApi : CollidableApi<BumperComponent, BumperColliderComponent, BumperData>,
		IApi, IApiHittable, IApiSwitchDevice, IApiSwitch, IApiCoil, IApiCoilDevice, IApiWireDeviceDest
	{
		/// <summary>
		/// Event emitted when the table is started.
		/// </summary>
		public event EventHandler Init;

		/// <summary>
		/// Event emitted when the ball enters the bumper area.
		/// </summary>
		public event EventHandler<HitEventArgs> Hit;

		/// <summary>
		/// Event emitted when the ball leaves the bumper area.
		/// </summary>
		public event EventHandler<HitEventArgs> UnHit;

		/// <summary>
		/// Event emitted when the trigger is switched on or off.
		/// </summary>
		public event EventHandler<SwitchEventArgs> Switch;

		/// <summary>
		/// Event emitted when the bumper coil is turned on or off.
		/// </summary>
		public event EventHandler<NoIdCoilEventArgs> CoilStatusChanged;

		private int _switchColliderId;
		private bool _unifiedJet;

		public BumperApi(GameObject go, Player player, PhysicsEngine physicsEngine) : base(go, player, physicsEngine)
		{
		}

		#region Wiring

		public bool IsSwitchEnabled => SwitchHandler.IsEnabled;
		// The ball leaves the bumper as soon as it's kicked, too fast for the game logic to see the switch, so the switch
		// closes for the pulse delay instead of while the ball is inside.
		IApiSwitchStatus IApiSwitch.AddSwitchDest(SwitchConfig switchConfig, IApiSwitchStatus switchStatus) => AddSwitchDest(switchConfig.WithPulse(true), switchStatus);
		IApiSwitch IApiSwitchDevice.Switch(string deviceItem) => this;

		IApiCoil IApiCoilDevice.Coil(string deviceItem) => this;
		IApiWireDest IApiWireDeviceDest.Wire(string deviceItem) => this;

		void IApiSwitch.AddWireDest(WireDestConfig wireConfig) => AddWireDest(wireConfig);
		void IApiSwitch.RemoveWireDest(string destId) => RemoveWireDest(destId);
		void IApiCoil.OnCoil(bool enabled)
		{
			if (enabled) {
				var bumperPos = (float3)MainComponent.Position;
				var force = ColliderComponent.Force;
				var switchColliderId = _switchColliderId;
				var physicsMaterialData = ColliderComponent.GetPhysicsMaterialData();
				PhysicsEngine.MutateState((ref PhysicsState state) => {
					ref var bumperState = ref state.BumperStates.GetValueByRef(ItemId);
					if (_unifiedJet) {
						if (!bumperState.Jet.Ready) bumperState.Jet.Build(state.Colliders.Circle(switchColliderId).Radius * UnifiedContactLaw.Length);
						bumperState.Jet.Fire();
						return;
					}
					bumperState.RingAnimation.IsHit = true;

					var idsOfBallsInColl = state.InsideOfs.GetIdsOfBallsInsideItem(ItemId);
					foreach (var ballId in idsOfBallsInColl) {
						if (!state.Balls.ContainsKey(ballId)) {
							continue;
						}

						ref var ballState = ref state.Balls.GetValueByRef(ballId);
						var bumpDirection = ballState.Position - bumperPos;
						bumpDirection.z = 0f;
						bumpDirection = math.normalize(bumpDirection);
						var collEvent = new CollisionEventData {
							HitTime = 0f,
							HitNormal = bumpDirection,
							HitVelocity = new float2(bumpDirection.x, bumpDirection.y) * force,
							HitDistance = 0f,
							HitFlag = false,
							HitOrgNormalVelocity = math.dot(bumpDirection, math.normalize(ballState.Velocity)),
							IsContact = true,
							ColliderId = switchColliderId,
							IsKinematic = false,
							BallId = ballId
						};
						BumperCollider.PushBallAway(ref ballState, in bumperState.Static, ref collEvent, in physicsMaterialData, ref state);
					}
				});
			}
			
			CoilStatusChanged?.Invoke(this, new NoIdCoilEventArgs(enabled));
		}

		// a bumper fires on energize; the PWM magnitude is not meaningful for it
		void IApiCoil.OnCoil(float value) => (this as IApiCoil).OnCoil(value > 0f);

		void IApiWireDest.OnChange(bool enabled) => (this as IApiCoil).OnCoil(enabled);

		internal override void AddWireDest(WireDestConfig wireConfig)
		{
			base.AddWireDest(wireConfig.WithPulse(true));
			UpdateBumperWireState();
		}

		internal override void RemoveWireDest(string destId)
		{
			base.RemoveWireDest(destId);
			UpdateBumperWireState();
		}

		private void UpdateBumperWireState()
		{
			string coilId = MainComponent.AvailableCoils.FirstOrDefault().Id;
			BumperComponent bumperComponent = MainComponent;
			var isSwitchWiredToCoil = HasWireDest(bumperComponent, coilId);
			PhysicsEngine.MutateState((ref PhysicsState state) => {
				ref var bumperState = ref state.BumperStates.GetValueByRef(ItemId);
				bumperState.IsSwitchWiredToCoil = isSwitchWiredToCoil;
			});
		}

		#endregion

		#region Collider Generation

		protected override bool FireHitEvents => ColliderComponent.HitEvent;
		protected override float HitThreshold => ColliderComponent.Threshold;

		protected override void CreateColliders(ref ColliderReference colliders,
			float4x4 translateWithinPlayfieldMatrix, float margin)
		{
			var height = MainComponent.Position.z;
			var switchCollider = new CircleCollider(new float2(0), MainComponent.Radius, height, height + 100f, GetColliderInfo(), ColliderType.Bumper);
			var rigidCollider = new CircleCollider(new float2(0), MainComponent.Radius * 0.5f, height, height + 100f, GetColliderInfo(), ColliderType.Circle);
			_unifiedJet = colliders.Unified && CircleCollider.IsTransformable(translateWithinPlayfieldMatrix);
			_switchColliderId = colliders.Add(switchCollider, translateWithinPlayfieldMatrix);
			colliders.Add(rigidCollider, translateWithinPlayfieldMatrix);
		}

		#endregion

		#region Events

		void IApi.OnInit(BallManager ballManager)
		{
			base.OnInit(ballManager);
			Init?.Invoke(this, EventArgs.Empty);
		}

		void IApi.OnDestroy()
		{
		}

		void IApiHittable.OnHit(int ballId, bool isUnHit)
		{
			ref var insideOfs = ref PhysicsEngine.InsideOfs;
			if (isUnHit) {
				UnHit?.Invoke(this, new HitEventArgs(ballId));
				if (insideOfs.IsEmpty(ItemId)) { // Last ball just left; the switch opens when its pulse ends
					Switch?.Invoke(this, new SwitchEventArgs(false, ballId));
					SwitchHandler.OnPulseDeviceReleased();
				}
			} else {
				Hit?.Invoke(this, new HitEventArgs(ballId));
				if (!_unifiedJet) PhysicsEngine.MutateState((ref PhysicsState state) => {
					ref var bumperState = ref state.BumperStates.GetValueByRef(ItemId);
					bumperState.SkirtAnimation.HitEvent = true;
					bumperState.RingAnimation.IsHit = true;
					if (state.Balls.ContainsKey(ballId)) {
						bumperState.SkirtAnimation.BallPosition = state.Balls.GetValueByRef(ballId).Position;
					}
				});
				Switch?.Invoke(this, new SwitchEventArgs(true, ballId));
				OnSwitch(true);
			}
		}

		#endregion
	}
}
