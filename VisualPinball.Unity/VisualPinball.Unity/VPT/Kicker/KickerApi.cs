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
using System.Collections.Generic;
using System.Linq;
using NLog;
using Unity.Mathematics;
using UnityEngine;
using VisualPinball.Engine.Game;
using VisualPinball.Engine.VPT.Kicker;
using VisualPinball.Unity.Collections;
using Logger = NLog.Logger;

namespace VisualPinball.Unity
{
	public class KickerApi : CollidableApi<KickerComponent, KickerColliderComponent, KickerData>,
		IApi, IApiHittable, IApiSwitch, IApiSwitchDevice, IApiCoilDevice, IApiWireDeviceDest
	{
		private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

		/// <summary>
		/// Event emitted when the table is started.
		/// </summary>
		public event EventHandler Init;
		public event EventHandler<KickerReleaseEventArgs> Kicked;
		private string[] _coilIds;
		internal void OnKicked(int ballId, int coilIndex) => Kicked?.Invoke(this,
			new KickerReleaseEventArgs(ballId, (uint)coilIndex < (uint)_coilIds.Length ? _coilIds[coilIndex] : null));
		internal void KickFromCoil(KickerCoil coil) => KickXYZ(coil.Angle, coil.Speed, coil.Inclination, 0, 0, 0, Array.IndexOf(_coilIds, coil.Id));

		/// <summary>
		/// Event emitted when the ball moves into the kicker.
		/// </summary>
		public event EventHandler<HitEventArgs> Hit;

		/// <summary>
		/// Event emitted when the ball leaves the kicker.
		/// </summary>
		public event EventHandler<HitEventArgs> UnHit;

		/// <summary>
		/// Event emitted when the trigger is switched on or off.
		/// </summary>
		public event EventHandler<SwitchEventArgs> Switch;

		internal float3 Position => MainComponent.Position;

		public KickerDeviceCoil KickerCoil => _coils.Values.FirstOrDefault();

		private readonly Dictionary<string, KickerDeviceCoil> _coils = new Dictionary<string, KickerDeviceCoil>();
		private readonly Transform _ballParent;
		private readonly Transform _playfieldTransform;
		private Transform _capturedBallTransform;

		public KickerApi(GameObject go, Player player, PhysicsEngine physicsEngine) : base(go, player, physicsEngine)
		{
			_coilIds = MainComponent.Coils.Select(c => c.Id).ToArray();
			foreach (var coil in MainComponent.Coils) {
				_coils[coil.Id] = new KickerDeviceCoil(player, coil, this);
			}

			var pf = MainComponent.ResolvePlayfield();
			_playfieldTransform = pf ? pf.transform : null;
			_ballParent = _playfieldTransform ? _playfieldTransform : go.transform;
		}

		void IApi.OnInit(BallManager ballManager)
		{
			base.OnInit(ballManager);
			Init?.Invoke(this, EventArgs.Empty);
		}

		void IApi.OnDestroy()
		{
		}

		public void CreateBall(GameObject ballPrefab = null, float radius = 25f, float mass = 1f)
		{
			CreateCapturedBall(ballPrefab, radius, mass);
		}

		public void CreateSizedBallWithMass(float radius, float mass)
		{
			CreateCapturedBall(null, radius, mass);
		}

		/// <summary>
		/// Creates a ball in this kicker and captures it right away, like VP's
		/// <c>CreateSizedBallWithMass</c> does, so that the next kick launches it from the
		/// kicker's capture position.
		/// </summary>
		private void CreateCapturedBall(GameObject ballPrefab, float radius, float mass)
		{
			var ballId = BallManager.CreateBall(MainComponent, radius, mass, ballPrefab);
			var kickerId = ItemId;
			var kickerName = MainComponent.name; // resolved here, the callback runs on the simulation thread

			// where the ball was spawned and what the kicker's transforms say right now. A created
			// ball that leaves from the wrong height is otherwise impossible to diagnose afterwards.
			var creation = MainComponent.GetBallCreationPosition();
			if (Logger.IsDebugEnabled) {
				Logger.Debug($"Kicker \"{kickerName}\": created ball {ballId} at ({creation.X:F1}, {creation.Y:F1}, {creation.Z:F1}), " +
				             $"kicker local {MainComponent.Position:F1}, in playfield {MainComponent.PositionInPlayfield:F1}, world {MainComponent.transform.position:F4}.");
			}

			PhysicsEngine.MutateState((ref PhysicsState state) => {
				if (!state.Balls.ContainsKey(ballId)) {
					Logger.Warn($"Kicker \"{kickerName}\": ball {ballId} was created but is unknown to the physics state, it cannot be captured.");
					return;
				}
				if (!state.KickerStates.ContainsKey(kickerId)) {
					Logger.Warn($"Kicker \"{kickerName}\": no kicker state, ball {ballId} stays where it was created.");
					return;
				}

				ref var ball = ref state.Balls.GetValueByRef(ballId);
				ref var kickerState = ref state.KickerStates.GetValueByRef(kickerId);
				if (kickerState.Collision.HasBall &&
				    !state.Balls.ContainsKey(kickerState.Collision.BallId)) {
					kickerState.Collision.BallId = 0;
				}

				if (kickerState.UnifiedZone && !kickerState.Collision.HasBall) {
					if (kickerState.Cup.Active) {
						if (state.DisabledCollisionItems.Contains(kickerId)) {
						UnifiedZones.Park(ref state, ref ball, ref kickerState.Collision, kickerId, kickerState.Cup.Center, fallIn: true);
						state.InsideOfs.SetOutsideOf(kickerId, ballId);
						return;
					}
						ball.Position = kickerState.Cup.Center + new float3(0, 0, ball.Radius - UnifiedCup.Seat);
						ball.IsFrozen = false;
						ball.Velocity = ball.OldVelocity = ball.AngularMomentum = default;
						kickerState.Collision.BallId = kickerState.Collision.LastCapturedBallId = ballId;
						state.InsideOfs.SetInsideOf(kickerId, ballId);
						return;
					}
					UnifiedZones.Park(ref state, ref ball, ref kickerState.Collision, kickerId,
						new float3(kickerState.Static.Center, kickerState.Static.ZLow), kickerState.Static.FallIn);
					return;
				}
				var events = state.EventQueue;
				ball.CollisionEvent.HitFlag = true; // HACK: avoid capture leaving kicker
				var collEvent = ball.CollisionEvent;
				KickerCollider.Collide(new float3(kickerState.Static.Center, kickerState.Static.ZLow),
					ref ball, ref events, ref state.InsideOfs, ref kickerState.Collision,
					in kickerState.Static, in kickerState.CollisionMesh, in collEvent, kickerId, true);

				// A created ball is meant to sit captured in this kicker. If it does not, the next
				// kick launches whatever the kicker holds from wherever it is, so say so.
				if (!kickerState.Static.FallThrough && kickerState.Collision.BallId != ballId) {
					Logger.Warn($"Kicker \"{kickerName}\": created ball {ballId} was not captured, the kicker holds ball {kickerState.Collision.BallId}. The new ball is at {ball.Position}.");
				} else {
					if (Logger.IsDebugEnabled) {
						Logger.Debug($"Kicker \"{kickerName}\": ball {ballId} captured at {ball.Position}, kicker center {kickerState.Static.Center}, z {kickerState.Static.ZLow}.");
					}
				}
			});
		}

		public void Kick(float angle, float speed, float inclination = 0)
		{
			KickXYZ(angle, speed, inclination, 0, 0, 0);
		}

		/// <summary>
		/// Queues the ball to be destroyed at the next cycle.
		/// </summary>
		///
		/// <remarks>
		/// If there is not ball in the kicker, this does nothing.
		/// </remarks>
		public void DestroyBall()
		{
			if (PhysicsEngine.TryGetKickerBallId(ItemId, out var ballId)) {
				BallManager.DestroyBall(ballId);
			}
		}

		/// <summary>
		/// Checks whether the kicker contains a ball.
		/// </summary>
		/// <returns>True if there is a ball in the kicker, false otherwise.</returns>
		public bool HasBall()
		{
			return PhysicsEngine.TryGetKickerBallId(ItemId, out _);
		}

		internal ref BallState GetBallData()
		{
			ref var kickerState = ref PhysicsEngine.KickerState(ItemId);
			return ref PhysicsEngine.BallState(kickerState.Collision.BallId);
		}

		internal int BallId {
			get {
				return PhysicsEngine.TryGetKickerBallId(ItemId, out var ballId) ? ballId : 0;
			}
		}

		#region Wiring

		public bool IsSwitchEnabled => SwitchHandler.IsEnabled;

		IApiSwitch IApiSwitchDevice.Switch(string deviceItem) => this;
		IApiCoil IApiCoilDevice.Coil(string deviceItem) => Coil(deviceItem);

		IApiWireDest IApiWireDeviceDest.Wire(string deviceItem) => Coil(deviceItem);

		public IApiCoil Coil() => _coils.Values.FirstOrDefault();

		private IApiCoil Coil(string deviceItem)
		{
			if (_coils.ContainsKey(deviceItem)) {
				return _coils[deviceItem];
			}

			throw new ArgumentException($"Unknown coil \"{deviceItem}\". Valid names are [ {string.Join(", ", _coils.Select(item => $"\"{item.Key}\""))} ].");
		}

		#endregion

		private void KickXYZ(float angle, float speed, float inclination, float x, float y, float z, int coilIndex = -1)
		{
			// Captured balls are parented to the kicker so moving kickers carry them along. Once the
			// ball is released, movement snapshots contain playfield-local coordinates again and must
			// not be applied while the transform is still parented to the kicker.
			RestoreCapturedBallParent();

			// Resolve Unity-owned data before the mutation is queued. With external timing enabled,
			// the callback runs on the simulation thread and must only touch physics state.
			var kickerId = ItemId;
			var globalDifficulty = TableComponent.GlobalDifficulty;
			var rotQuaternion = GetKickRotation();

			PhysicsEngine.MutateState((ref PhysicsState state) => {
				if (!state.KickerStates.ContainsKey(kickerId)) {
					return;
				}

				ref var kickerState = ref state.KickerStates.GetValueByRef(kickerId);
				var ballId = kickerState.Collision.BallId;
				if (ballId == 0) {
					return;
				}
				if (!state.Balls.ContainsKey(ballId)) {
					kickerState.Collision.BallId = 0;
					return;
				}

				var angleRad = math.radians(angle); // yaw angle, zero is along -Y axis

				// if < 0 use global value
				var scatterAngle = kickerState.Static.Scatter < 0.0f ? 0.0f : math.radians(kickerState.Static.Scatter);
				scatterAngle *= globalDifficulty; // apply difficulty weighting

				if (scatterAngle > 1.0e-5f) { // ignore near zero angles
					var scatter = state.Env.Random.NextFloat(-1f, 1f); // -1.0f..1.0f
					scatter *= (1.0f - scatter * scatter) * 2.59808f * scatterAngle; // shape quadratic distribution and scale
					angleRad += scatter;
				}

				// update ball data
				ref var ballData = ref state.Balls.GetValueByRef(ballId);
				var useArm = kickerState.Cup.Active && !state.DisabledCollisionItems.Contains(kickerId);
				// An enable and a scripted kick can arrive in the same tick.
				if (kickerState.Cup.Active && ballData.IsFrozen) kickerState.Cup.Park(ref ballData, useArm);
				ballData.Position = new float3(
					ballData.Position.x + x,
					ballData.Position.y + y,
					ballData.Position.z + z
				);
				var velocity = GetKickVelocity(angleRad, speed, inclination);

				// rotate with kicker parent
				ballData.Velocity = math.mul(rotQuaternion, velocity);

				ballData.IsFrozen = false;
				ballData.AngularMomentum = float3.zero;
				if (useArm) {
					kickerState.Cup.Kick(ref ballData, ballData.Velocity);
				}

				// update collision event
				ref var collEvent = ref ballData.CollisionEvent;
				collEvent.HitDistance = 0.0f;
				collEvent.HitTime = -1.0f;
				collEvent.HitNormal = float3.zero;
				collEvent.ClearHitVelocity();
				collEvent.HitFlag = false;
				collEvent.IsContact = false;

				// update kicker status
				kickerState.Collision.BallId = 0;
				state.EventQueue.Enqueue(new EventData(EventId.KickerEventsKicked, kickerId, ballId, 0f, coilIndex));
			});
		}

		/// <summary>
		/// Computes the kicker's rotation relative to the playfield in VPX space using the playfield's
		/// current transform so playfield tilt applied after construction never leaves a stale matrix.
		/// </summary>
		internal quaternion GetKickRotation()
		{
			var worldToPlayfieldMatrix = _playfieldTransform ? _playfieldTransform.worldToLocalMatrix : Matrix4x4.identity;
			var m = Physics.GetLocalToPlayfieldMatrixInVpx(MainComponent.transform.localToWorldMatrix, worldToPlayfieldMatrix);
			var rotMatrix = new float3x3(
				math.normalize(m.c0.xyz),
				math.normalize(m.c1.xyz),
				math.normalize(m.c2.xyz)
			);
			return new quaternion(rotMatrix);
		}

		/// <summary>
		/// Computes the unrotated kick velocity in VPX space. Kept separate so the editor preview and
		/// runtime use the same angle and inclination conventions.
		/// </summary>
		public static float3 GetKickVelocity(float angleRad, float speed, float inclination)
		{
			// Radians or degrees? If greater than PI/2, assume degrees for VPX compatibility.
			if (math.abs(inclination) > math.PIHALF) {
				inclination = math.radians(inclination);
			}

			var speedZ = math.sin(inclination) * speed;
			if (speedZ > 0.0f) {
				speed *= math.cos(inclination);
			}

			return new float3(
				math.sin(angleRad) * speed,
				-math.cos(angleRad) * speed,
				speedZ
			);
		}

		IApiSwitchStatus IApiSwitch.AddSwitchDest(SwitchConfig switchConfig, IApiSwitchStatus switchStatus) => AddSwitchDest(switchConfig.WithPulse(false), switchStatus);
		void IApiSwitch.AddWireDest(WireDestConfig wireConfig) => AddWireDest(wireConfig.WithPulse(false));
		void IApiSwitch.RemoveWireDest(string destId) => RemoveWireDest(destId);

		#region Collider Generation

		protected override void CreateColliders(ref ColliderReference colliders, float4x4 translateWithinPlayfieldMatrix, float margin)
		{
			// reduce the hit circle radius because only the inner circle of the kicker should start a hit event
			var radius = MainComponent.UnscaledRadius * (ColliderComponent.LegacyMode ? ColliderComponent.FallThrough ? 0.75f : 0.6f : 1f);

			colliders.Add(new CircleCollider(float2.zero, radius, 0,
				ColliderComponent.HitHeight, GetColliderInfo(), ColliderType.KickerCircle), translateWithinPlayfieldMatrix);
		}

		#endregion

		#region Events

		void IApiHittable.OnHit(int ballId, bool isUnHit)
		{
			if (!PhysicsEngine.TryGetBall(ballId, out var ballComponent)) {
				// Hit events are drained on the main thread after the simulation thread has queued them.
				// Another callback in the same batch can destroy the ball first (for example, a trough
				// entry trigger followed by an overlapping kicker). Ignore that stale hit, but still
				// release the switch for a stale unhit so it cannot remain latched.
				if (isUnHit) {
					UnHit?.Invoke(this, new HitEventArgs(ballId));
					Switch?.Invoke(this, new SwitchEventArgs(false, ballId));
					OnSwitch(false);
				}
				return;
			}
			var ballTransform = ballComponent.transform;
			if (isUnHit) {
				UnHit?.Invoke(this, new HitEventArgs(ballId));
				Switch?.Invoke(this, new SwitchEventArgs(false, ballId));
				OnSwitch(false);
				ballTransform.SetParent(_ballParent, true);
				if (_capturedBallTransform == ballTransform) {
					_capturedBallTransform = null;
				}

			} else {
				Hit?.Invoke(this, new HitEventArgs(ballId));
				Switch?.Invoke(this, new SwitchEventArgs(true, ballId));
				OnSwitch(true);
				// A physical cup closes its switch while the ball still rolls.
				// Only parked balls move into the kicker's local frame.
				if (PhysicsEngine.TryGetEventBallState(ballId, out var ballState) && ballState.HasFixedTransform) {
					ballComponent.Move(ballState); // do the last update, since frozen balls don't get updated
					ballTransform.SetParent(MainComponent.transform, true);
					_capturedBallTransform = ballTransform;
				}
			}
		}

		private void RestoreCapturedBallParent()
		{
			// The cached transform is normally populated by OnHit. The child lookup also covers the
			// narrow case where a coil callback reaches the main thread before the hit callback does.
			if (!_capturedBallTransform) {
				var capturedBall = MainComponent.GetComponentInChildren<BallComponent>();
				_capturedBallTransform = capturedBall ? capturedBall.transform : null;
			}

			if (_capturedBallTransform) {
				_capturedBallTransform.SetParent(_ballParent, true);
				_capturedBallTransform = null;
			}
		}

		#endregion
	}

	public class KickerDeviceCoil : DeviceCoil
	{
		public readonly KickerCoil Coil;
		private readonly KickerApi _kickerApi;

		public KickerDeviceCoil(Player player, KickerCoil coil, KickerApi api) : base(player)
		{
			Coil = coil;
			_kickerApi = api;
			OnEnable = Kick;
		}

		private void Kick() => _kickerApi.KickFromCoil(Coil);

	}
}
