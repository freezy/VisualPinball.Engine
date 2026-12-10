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

#region ReSharper
// ReSharper disable InconsistentNaming
#endregion

using System;
using System.Collections.Generic;
using NLog;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using VisualPinball.Engine.Game.Engines;
using VisualPinball.Engine.Math;
using VisualPinball.Engine.VPT;
using VisualPinball.Engine.VPT.Plunger;
using VisualPinball.Engine.VPT.Table;
using Logger = NLog.Logger;

namespace VisualPinball.Unity
{
	/// <summary>The line a plunger's <see cref="PlungerComponent.Knob"/> moves along.</summary>
	public enum PlungerKnobAxis
	{
		Plunger,
		X,
		Y,
		Z,
		// Append new values only; packaged enum values are serialized numerically.
	}

	[SelectionBase]
	[PackAs("Plunger")]
	[AddComponentMenu("Pinball/Game Item/Plunger")]
	public class PlungerComponent : MainRenderableComponent<PlungerData>, ICoilDeviceComponent, IAnimationValueEmitter<float>, IPackable
	{
		#region Data

		public Vector3 Position {
			get => transform.localPosition.TranslateToVpx();
			set => transform.localPosition = value.TranslateToWorld();
		}
		public float Width = 25f;
		public float Height = 20f;

		#endregion

		public InputActionReference analogPlungerAction;

		[Tooltip("An object that moves with the plunger, such as the shooter knob on the outside of the cabinet. Place it where it sits while the plunger rests: from there it travels as far as the rod does.")]
		public Transform Knob;

		[Tooltip("The line the knob moves along. Plunger: parallel to the plunger, as the scene is laid out in the editor. X, Y, Z: along that local axis of the knob, for a knob whose model isn't parallel to the plunger.")]
		public PlungerKnobAxis KnobAxis;

		[Tooltip("How far the knob moves. 1 moves it as far as the plunger's rod, 0.5 half as far, and a negative value the other way.")]
		public float KnobTravel = 1f;

		#region Packaging

		public byte[] Pack() => PlungerPackable.Pack(this);

		public byte[] PackReferences(Transform root, PackagedRefs refs, PackagedFiles files) => PlungerReferencesPackable.Pack(this, refs);

		public void Unpack(byte[] bytes) => PlungerPackable.Unpack(bytes, this);

		public void UnpackReferences(byte[] data, Transform root, PackagedRefs refs, PackagedFiles files) => PlungerReferencesPackable.Unpack(data, this, refs);

		#endregion

		#region Overrides and Constants

		public override ItemType ItemType => ItemType.Plunger;
		public override string ItemName => "Plunger";

		public override PlungerData InstantiateData() => new PlungerData();

		public override bool HasProceduralMesh => true;

		protected override Type MeshComponentType { get; } = typeof(MeshComponent<PlungerData, PlungerComponent>);
		protected override Type ColliderComponentType { get; } = typeof(ColliderComponent<PlungerData, PlungerComponent>);

		public const string PullCoilId = "c_pull";
		public const string FireCoilId = "c_autofire";
		public const string FireAndPullBackCoilId = "c_fire_pullback";
		#endregion

		#region Runtime

		public PlungerApi PlungerApi { get; private set; }

		private void Awake()
		{
			var player = GetComponentInParent<Player>();
			var physicsEngine = GetComponentInParent<PhysicsEngine>();
			PlungerApi = new PlungerApi(gameObject, player, physicsEngine);

			player.Register(PlungerApi, this, analogPlungerAction);
			if (GetComponent<PlungerColliderComponent>()) {
				RegisterPhysics(physicsEngine);
			}
		}

		#endregion

		#region Wiring

		public IEnumerable<GamelogicEngineCoil> AvailableCoils => new[] {
			new GamelogicEngineCoil(PullCoilId) { Description = "Pull back" },
			new GamelogicEngineCoil(FireCoilId) { Description = "Auto-fire" },
			new GamelogicEngineCoil(FireAndPullBackCoilId) { Description = "Fire and pull back" },
		};

		IApiCoil ICoilDeviceComponent.CoilDevice(string deviceId) => ((IApiCoilDevice)PlungerApi).Coil(deviceId);

		IEnumerable<GamelogicEngineCoil> IDeviceComponent<GamelogicEngineCoil>.AvailableDeviceItems => AvailableCoils;
		IEnumerable<IGamelogicEngineDeviceItem> IWireableComponent.AvailableWireDestinations => AvailableCoils;
		IEnumerable<IGamelogicEngineDeviceItem> IDeviceComponent<IGamelogicEngineDeviceItem>.AvailableDeviceItems => AvailableCoils;

		#endregion

		#region Transformation

		public override void UpdateTransforms()
		{
			base.UpdateTransforms();

			GetComponent<PlungerRodMeshComponent>()?.CalculateBoundingBox();
			GetComponent<PlungerSpringMeshComponent>()?.CalculateBoundingBox();
		}

		#endregion

		#region Conversion

		public override IEnumerable<MonoBehaviour> SetData(PlungerData data)
		{
			var updatedComponents = new List<MonoBehaviour> { this };

			// geometry and position
			Position = new Vector3(data.Center.X, data.Center.Y, data.ZAdjust);
			Width = data.Width;
			Height = data.Height;

			// collider data
			var collComponent = GetComponent<PlungerColliderComponent>();
			if (collComponent) {
				collComponent.Stroke = data.Stroke;
				collComponent.SpeedPull = data.SpeedPull;
				collComponent.SpeedFire = data.SpeedFire;
				collComponent.MechStrength = data.MechStrength;
				collComponent.ParkPosition = data.ParkPosition;
				collComponent.ScatterVelocity = data.ScatterVelocity;
				collComponent.MomentumXfer = data.MomentumXfer;
				collComponent.IsMechPlunger = data.IsMechPlunger;
				collComponent.IsAutoPlunger = data.AutoPlunger;

				updatedComponents.Add(collComponent);
			}

			// rod mesh
			var rodMesh = GetComponentInChildren<PlungerRodMeshComponent>(true);
			if (rodMesh) {
				rodMesh.TipShape = data.TipShape;
				rodMesh.RodDiam = data.RodDiam;
				rodMesh.RingGap = data.RingGap;
				rodMesh.RingDiam = data.RingDiam;
				rodMesh.RingWidth = data.RingWidth;
				rodMesh.gameObject.SetActive(data.IsVisible);

				updatedComponents.Add(collComponent);
			}

			// spring mesh
			var springMesh = GetComponentInChildren<PlungerSpringMeshComponent>(true);
			if (springMesh) {
				springMesh.SpringDiam = data.SpringDiam;
				springMesh.SpringGauge = data.SpringGauge;
				springMesh.SpringLoops = data.SpringLoops;
				springMesh.SpringEndLoops = data.SpringEndLoops;
				springMesh.gameObject.SetActive(data.IsVisible);

				if (data.Type != PlungerType.PlungerTypeCustom) {
					springMesh.gameObject.SetActive(false);
				}

				updatedComponents.Add(collComponent);
			}

			return updatedComponents;
		}

		public override IEnumerable<MonoBehaviour> SetReferencedData(PlungerData data, Table table, IMaterialProvider materialProvider, ITextureProvider textureProvider, Dictionary<string, IMainComponent> components)
		{
			// surface
			ParentToSurface(data.Surface, data.Center, components);

			// rod mesh
			var rodMesh = GetComponentInChildren<PlungerRodMeshComponent>(true);
			if (rodMesh) {
				rodMesh.CreateMesh(data, table, textureProvider, materialProvider);
				rodMesh.CalculateBoundingBox();
			}

			// spring mesh
			var springMesh = GetComponentInChildren<PlungerSpringMeshComponent>(true);
			if (springMesh && data.Type == PlungerType.PlungerTypeCustom) {
				springMesh.CreateMesh(data, table, textureProvider, materialProvider);
				springMesh.CalculateBoundingBox();
			}

			return Array.Empty<MonoBehaviour>();
		}

		public override PlungerData CopyDataTo(PlungerData data, string[] materialNames, string[] textureNames, bool forExport)
		{
			// name, geometry and position
			data.Name = name;
			data.Center = new Vertex2D(Position.x, Position.y);
			data.Width = Width;
			data.Height = Height;
			data.ZAdjust = Position.z;

			// collider data
			var collComponent = GetComponent<PlungerColliderComponent>();
			if (collComponent) {
				data.Stroke = collComponent.Stroke;
				data.SpeedPull = collComponent.SpeedPull;
				data.SpeedFire = collComponent.SpeedFire;
				data.MechStrength = collComponent.MechStrength;
				data.ParkPosition = collComponent.ParkPosition;
				data.ScatterVelocity = collComponent.ScatterVelocity;
				data.MomentumXfer = collComponent.MomentumXfer;
				data.IsMechPlunger = collComponent.IsMechPlunger;
				data.AutoPlunger = collComponent.IsAutoPlunger;
			}

			// rod mesh
			var rodMesh = GetComponentInChildren<PlungerRodMeshComponent>(true);
			if (rodMesh) {
				data.TipShape = rodMesh.TipShape;
				data.RodDiam = rodMesh.RodDiam;
				data.RingGap = rodMesh.RingGap;
				data.RingDiam = rodMesh.RingDiam;
				data.RingWidth = rodMesh.RingWidth;
			}

			// spring mesh
			var springMesh = GetComponentInChildren<PlungerSpringMeshComponent>(true);
			if (springMesh) {
				data.SpringDiam = springMesh.SpringDiam;
				data.SpringGauge = springMesh.SpringGauge;
				data.SpringLoops = springMesh.SpringLoops;
				data.SpringEndLoops = springMesh.SpringEndLoops;
			}

			// type
			var hasSpringMesh = springMesh && springMesh.isActiveAndEnabled;
			var hasRodMesh = rodMesh && rodMesh.isActiveAndEnabled;
			data.IsVisible = hasRodMesh;
			data.Type = hasSpringMesh && hasRodMesh ? PlungerType.PlungerTypeCustom : PlungerType.PlungerTypeModern;

			return data;
		}

		public override void CopyFromObject(GameObject go)
		{
			// primitives don't have any special params.
		}

		#endregion

		#region State

		internal PlungerState CreateState()
		{
			var collComponent = GetComponent<PlungerColliderComponent>();
			if (!collComponent) {
				// without collider, the plunger is only a dead mesh.
				return default;
			}

			var frameTop = -collComponent.Stroke;
			var frameBottom = 0;
			var frameLen = frameBottom - frameTop;
			var restPos = collComponent.ParkPosition;
			var position = frameTop + restPos * frameLen;

			return new PlungerState(
				new PlungerStaticState {
					MomentumXfer = collComponent.MomentumXfer,
					ScatterVelocity = collComponent.ScatterVelocity,
					FrameStart = frameBottom,
					FrameEnd = frameTop,
					FrameLen = frameLen,
					RestPosition = restPos,
					IsAutoPlunger = collComponent.IsAutoPlunger,
					IsMechPlunger = collComponent.IsMechPlunger,
					SpeedFire = collComponent.SpeedFire,
					NumFrames = (int)(collComponent.Stroke * (float)(PlungerMeshGenerator.PlungerFrameCount / 80.0f)) + 1, // 25 frames per 80 units travel
				},
				new PlungerMovementState {
					FireBounce = 0f,
					Position = position,
					RetractMotion = false,
					ReverseImpulse = 0f,
					Speed = 0f,
					TravelLimit = frameTop,
					FireSpeed = 0f,
					FireTimer = 0
				},
				new PlungerVelocityState {
					PullForce = 0f,
					InitialSpeed = 0f,
					AutoFireTimer = 0,
					AddRetractMotion = false,
					RetractWaitLoop = 0,
					MechStrength = collComponent.MechStrength
				},
				new PlungerAnimationState {
					Position = collComponent.ParkPosition
				}
			);
		}

		#endregion

		#region IAnimationValueEmitter

		public event Action<float> OnAnimationValueChanged;
		private float _lastPosition;

		public void UpdateAnimationValue(float value)
		{
			var moved = math.abs(_lastPosition - value) > 0.0001f;
			if (moved) {
				_lastPosition = value;
				OnAnimationValueChanged?.Invoke(value);
			}
			// the knob is where the rod is, also when its link or its settings change while the rod stands still
			if (moved || _linkedKnob != Knob || _knob && (_knobAxis != KnobAxis || _knobTravel != KnobTravel)) {
				MoveKnob(_lastPosition);
			}
		}

		#endregion

		#region Knob

		private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

		private Transform _linkedKnob;
		private Transform _knob;
		private Vector3 _knobRestPosition;
		private PlungerKnobAxis _knobAxis;
		private float _knobTravel;
		private PlungerStaticState _knobStroke;
		private PlayfieldComponent _playfield;

		/// <summary>
		/// How far the rod's tip is from where it rests, in VPX units and positive when pulled back, for an animation
		/// value as the physics publishes it. This is how the rod's blend shape reads the value, so what follows it
		/// moves in the rod's steps.
		/// </summary>
		internal static float RodTravel(float animationValue, in PlungerStaticState state)
		{
			if (state.NumFrames <= 1) {
				// a stroke this short has a single frame: the rod doesn't move
				return 0f;
			}
			var rest = new PlungerAnimationState();
			var atRest = new PlungerMovementState { Position = state.FrameEnd + state.RestPosition * state.FrameLen };
			PlungerAnimation.Update(ref rest, in atRest, in state);
			// the blend shape spans NumFrames frames, of which the last one the physics reaches is the full stroke
			return (rest.Position - animationValue) * state.FrameLen * state.NumFrames / (state.NumFrames - 1);
		}

		/// <summary>
		/// Moves the linked knob to where the rod is, from where it was placed in the scene, which is where it sits
		/// while the plunger rests.
		/// </summary>
		private void MoveKnob(float value)
		{
			if (_linkedKnob != Knob) {
				// a knob that isn't linked anymore goes back to where it rests
				if (_knob) {
					_knob.localPosition = _knobRestPosition;
				}
				_linkedKnob = Knob;
				_knob = Knob;
				if (_knob && transform.IsChildOf(_knob)) {
					Logger.Warn("The knob of plunger {Name} is the plunger itself or one of its parents, which would move the plunger. It stays where it is.", name);
					_knob = null;
				}
				if (_knob) {
					_knobRestPosition = _knob.localPosition;
					_knobStroke = CreateState().Static;
					_playfield = GetComponentInParent<PlayfieldComponent>();
				}
			}
			if (!_knob) {
				return;
			}
			_knobAxis = KnobAxis;
			_knobTravel = KnobTravel;

			// VPX's y axis points at the player, which is the plunger's local -z
			var pull = transform.TransformVector(Vector3.back);
			if (_playfield && !_knob.IsChildOf(_playfield.transform)) {
				// At runtime the playfield is tilted by its render slope, and what stands next to it, like the cabinet,
				// isn't. A knob out there moves the way the scene is laid out in the editor, along its own shaft.
				var playfield = _playfield.transform;
				pull = Matrix4x4.TRS(Vector3.zero, _playfield.AuthoredLocalRotation, playfield.localScale)
					.MultiplyVector(playfield.InverseTransformVector(pull));
				if (playfield.parent) {
					pull = playfield.parent.TransformVector(pull);
				}
			}
			if (KnobAxis != PlungerKnobAxis.Plunger) {
				// with its parents' scale, which can skew the axis the knob's mesh is drawn along
				var axis = _knob.TransformVector(KnobAxis switch {
					PlungerKnobAxis.X => Vector3.right,
					PlungerKnobAxis.Y => Vector3.up,
					_ => Vector3.forward,
				}).normalized;
				// whichever way the axis points, pulling the plunger moves the knob towards the player
				pull = axis * (Vector3.Dot(axis, pull) < 0f ? -pull.magnitude : pull.magnitude);
			}

			var offset = pull * (Physics.ScaleToWorld(RodTravel(value, in _knobStroke)) * KnobTravel);
			if (_knob.parent) {
				offset = _knob.parent.InverseTransformVector(offset);
			}
			if (math.all(math.isfinite((float3)offset))) {
				_knob.localPosition = _knobRestPosition + offset;
			}
		}

		#endregion

		public void UpdateParkPosition(float pos)
		{
			foreach (var skinnedMeshRenderer in GetComponentsInChildren<SkinnedMeshRenderer>()) {
				skinnedMeshRenderer.SetBlendShapeWeight(0, pos);
			}
		}
	}
}
