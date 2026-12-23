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
// ReSharper disable CompareOfFloatsByEqualityOperator
// ReSharper disable ClassNeverInstantiated.Global
// ReSharper disable MemberCanBePrivate.Global
// ReSharper disable InconsistentNaming
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NLog;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using VisualPinball.Engine.Game;
using VisualPinball.Engine.Game.Engines;
using VisualPinball.Engine.Math;
using VisualPinball.Engine.VPT;
using VisualPinball.Engine.VPT.Kicker;
using VisualPinball.Engine.VPT.Table;
using Logger = NLog.Logger;

#if UNITY_EDITOR
using UnityEditor;
#endif

namespace VisualPinball.Unity
{
	[SelectionBase]
	[PackAs("Kicker")]
	[AddComponentMenu("Pinball/Game Item/Kicker")]
	public class KickerComponent : MainRenderableComponent<KickerData>,
		ICoilDeviceComponent, ITriggerComponent, IBallCreationPosition,
		IRotatableComponent, ISerializationCallbackReceiver, IPackable
	{
		private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

		#region Data

		public Vector3 Position {
			get => transform.localPosition.TranslateToVpx();
			set => transform.localPosition = value.TranslateToWorld();
		}

		/// <summary>
		/// The kicker's position in the playfield's VPX space, resolved through the whole parent chain.
		/// </summary>
		///
		/// <remarks>
		/// <see cref="Position"/> is relative to the immediate parent, which only equals the playfield
		/// for a kicker parented directly to it. Kickers are routinely grouped under sub-assemblies that
		/// carry their own rotation or offset, so anything handing a position to something parented to
		/// the playfield - a created ball, a gizmo drawn in playfield space - has to resolve it here.
		/// Collider generation already does the equivalent via the local-to-playfield matrix.
		/// </remarks>
		internal PlayfieldComponent ResolvePlayfield()
		{
			var playfield = GetComponentInParent<PlayfieldComponent>(true);
			if (!playfield) {
				var player = GetComponentInParent<Player>(true);
				if (player) {
					playfield = player.GetComponentInChildren<PlayfieldComponent>(true);
				}
			}
			return playfield;
		}

		public Vector3 PositionInPlayfield {
			get {
				var playfield = ResolvePlayfield();
				return playfield
					? ((Vector3)playfield.transform.InverseTransformPoint(transform.position)).TranslateToVpx()
					: Position;
			}
		}

		public float Radius {
			get {
				var scale = transform.localScale;
				if (math.abs(scale.x - scale.y) < Collider.Tolerance && math.abs(scale.x - scale.z) < Collider.Tolerance && math.abs(scale.y - scale.z) < Collider.Tolerance) {
					return scale.x * 25f;
				}
				return _radius;
			}
			set {
				_radius = value;
				var s = value / 25f;
				transform.localScale = new Vector3(s, s, s);
			}
		}

		/// <summary>
		/// Radius of the kicker's untransformed collider mesh. The full transform hierarchy is applied
		/// when the collider is registered, so the local scale represented by <see cref="Radius"/> must
		/// not be applied a second time here.
		/// </summary>
		internal float UnscaledRadius {
			get {
				var scaleX = math.abs(transform.localScale.x);
				return scaleX > Collider.Tolerance ? math.abs(Radius) / scaleX : math.abs(Radius);
			}
		}

		private float _radius = 25f;

		[Tooltip("R-Rotation of the kicker")]
		public float Orientation;

		public List<KickerCoil> Coils = new() {
			new KickerCoil { Name = "Default Coil" }
		};

		[HideInInspector] public int KickerType;
		[HideInInspector] public string MeshName;

		#endregion

		#region Overrides and Constants

		public override ItemType ItemType => ItemType.Kicker;
		public override string ItemName => "Kicker";

		public override KickerData InstantiateData() => new KickerData();

		public override bool HasProceduralMesh => false;

		protected override Type MeshComponentType { get; } = typeof(MeshComponent<KickerData, KickerComponent>);
		protected override Type ColliderComponentType { get; } = typeof(ColliderComponent<KickerData, KickerComponent>);

		public Vector2 Center => Position;

		public const string SwitchItem = "kicker_switch";

		#endregion

		#region Wiring

		public IEnumerable<GamelogicEngineSwitch> AvailableSwitches => new[] {
			new GamelogicEngineSwitch(SwitchItem),
		};

		public SwitchDefault SwitchDefault => SwitchDefault.Configurable;

		public IEnumerable<GamelogicEngineCoil> AvailableCoils => Coils.Select(c => new GamelogicEngineCoil(c.Id) { Description = c.Name });
		IApiCoil ICoilDeviceComponent.CoilDevice(string deviceId) => ((IApiCoilDevice)KickerApi).Coil(deviceId);

		IEnumerable<GamelogicEngineCoil> IDeviceComponent<GamelogicEngineCoil>.AvailableDeviceItems => AvailableCoils;
		IEnumerable<GamelogicEngineSwitch> IDeviceComponent<GamelogicEngineSwitch>.AvailableDeviceItems => AvailableSwitches;
		IEnumerable<IGamelogicEngineDeviceItem> IWireableComponent.AvailableWireDestinations => AvailableCoils;
		IEnumerable<IGamelogicEngineDeviceItem> IDeviceComponent<IGamelogicEngineDeviceItem>.AvailableDeviceItems => AvailableCoils;

		#endregion

		#region Transformation

		private float _originalRotationZ;
		private float _originalKickerAngle;

		public float RotateZ {
			set {
				Orientation = _originalRotationZ + value;
				KickerApi.KickerCoil.Coil.Angle = _originalKickerAngle + value;
			}
		}

		public float2 RotatedPosition {
			get => new(Position.x, Position.y);
			set {
				// keep the height: a kicker rotated by a mech must not drop to playfield level
				Position = new Vector3(value.x, value.y, Position.z);
				UpdateTransforms();
			}
		}

		#endregion

		#region Packaging

		public byte[] Pack() => KickerPackable.Pack(this);

		public byte[] PackReferences(Transform root, PackagedRefs refs, PackagedFiles files) => Array.Empty<byte>();

		public void Unpack(byte[] bytes) => KickerPackable.Unpack(bytes, this);

		public void UnpackReferences(byte[] data, Transform root, PackagedRefs refs, PackagedFiles files) { }

		#endregion

		#region Conversion

		public override IEnumerable<MonoBehaviour> SetData(KickerData data)
		{
			var updatedComponents = new List<MonoBehaviour> { this };

			// transforms
			Position = data.Center.ToUnityVector2();
			Orientation = data.Orientation > 180f ? data.Orientation - 360f : data.Orientation;
			Radius = data.Radius;
			KickerType = data.KickerType;

			#if UNITY_EDITOR
			var mf = GetComponent<MeshFilter>();
			if (mf) {
				MeshName = Path.GetFileNameWithoutExtension(AssetDatabase.GetAssetPath(mf.sharedMesh));
			}
			#endif

			// collider data
			var colliderComponent = gameObject.GetComponent<KickerColliderComponent>();
			if (colliderComponent) {
				colliderComponent.enabled = data.IsEnabled;

				colliderComponent.Scatter = data.Scatter;
				colliderComponent.HitAccuracy = data.HitAccuracy;
				colliderComponent.HitHeight = data.HitHeight;
				colliderComponent.FallThrough = data.FallThrough;
				colliderComponent.LegacyMode = data.LegacyMode;

				updatedComponents.Add(colliderComponent);
			}

			return updatedComponents;
		}

		public override IEnumerable<MonoBehaviour> SetReferencedData(KickerData data, Table table, IMaterialProvider materialProvider, ITextureProvider textureProvider, Dictionary<string, IMainComponent> components)
		{
			// surface
			ParentToSurface(data.Surface, data.Center, components);

			return Array.Empty<MonoBehaviour>();
		}

		public override KickerData CopyDataTo(KickerData data, string[] materialNames, string[] textureNames,
			bool forExport)
		{
			// name and transforms
			data.Name = name;
			data.Center = new Vertex2D(Position.x, Position.y);
			data.Orientation = Orientation;
			data.Radius = Radius;

			data.KickerType = KickerType;

			// todo visibility is set by the type

			var colliderComponent = gameObject.GetComponent<KickerColliderComponent>();
			if (colliderComponent) {
				data.IsEnabled = colliderComponent.enabled;
				data.Scatter = colliderComponent.Scatter;
				data.HitAccuracy = colliderComponent.HitAccuracy;
				data.HitHeight = colliderComponent.HitHeight;
				data.FallThrough = colliderComponent.FallThrough;
				data.LegacyMode = colliderComponent.LegacyMode;

			} else {
				data.IsEnabled = false;
			}

			return data;
		}

		public override void CopyFromObject(GameObject go)
		{
			// main component
			var srcComp = go.GetComponent<KickerComponent>();
			if (srcComp) {
				Coils = srcComp.Coils;
			}

			// collider component
			var collComp = GetComponent<KickerColliderComponent>();
			var srcCollComp = go.GetComponent<KickerColliderComponent>();
			if (srcCollComp && collComp) {
				collComp.Scatter = srcCollComp.Scatter;
				collComp.HitAccuracy = srcCollComp.HitAccuracy;
				collComp.HitHeight = srcCollComp.HitHeight;
				collComp.FallThrough = srcCollComp.FallThrough;
				collComp.LegacyMode = srcCollComp.LegacyMode;
				collComp.PhysicalCup = srcCollComp.PhysicalCup;
			}
		}

		#endregion

		#region State

		internal KickerState CreateState()
		{
			// The capture position and the hit mesh live in playfield space, like the colliders.
			// A kicker grouped under an offset parent would otherwise hold its ball somewhere else
			// than where its collider is.
			var position = PositionInPlayfield;

			// collision
			var colliderComponent = GetComponent<KickerColliderComponent>();
			var staticData = colliderComponent
				? new KickerStaticState {
					Center = new float2(position.x, position.y),
					FallIn = colliderComponent.FallIn,
					FallThrough = colliderComponent.FallThrough,
					HitAccuracy = colliderComponent.HitAccuracy,
					Scatter = colliderComponent.Scatter,
					LegacyMode = colliderComponent.LegacyMode,
					PhysicalCup = colliderComponent.PhysicalCup,
					Orientation = Orientation,
					ZLow = position.z
				} : default;

			var meshData = colliderComponent.LegacyMode
				? new ColliderMeshData(Array.Empty<Vertex3DNoTex2>(), 0, float3.zero, Allocator.Persistent)
				: new ColliderMeshData(KickerHitMesh.Vertices, Radius, position, Allocator.Persistent);

			if (Logger.IsDebugEnabled) {
				Logger.Debug($"Kicker \"{name}\": capture center ({position.x:F1}, {position.y:F1}), z {position.z:F1}, local {Position:F1}.");
			}

			return new KickerState(
				staticData,
				new KickerCollisionState(),
				meshData
			);
		}

		#endregion

		#region Serialization

		public void OnBeforeSerialize()
		{
			#if UNITY_EDITOR

			if (DomainReloadGuard.IsReloading) {
				return;
			}

			// don't generate ids for prefabs, otherwise they'll show up in the instances.
			if (EditorUtility.IsPersistent(this) && PrefabUtility.IsPartOfPrefabAsset(this)) {
				return;
			}
			var coilIds = new HashSet<string>();
			foreach (var coil in Coils) {
				if (!coil.HasId || coilIds.Contains(coil.Id)) {
					coil.GenerateId();
				}
				coilIds.Add(coil.Id);
			}
			#endif
		}

		public void OnAfterDeserialize()
		{
		}

		#endregion

		#region Runtime

		public KickerApi KickerApi { get; private set; }

		private void Awake()
		{
			_originalRotationZ = Orientation;

			var player = GetComponentInParent<Player>();
			var physicsEngine = GetComponentInParent<PhysicsEngine>();
			KickerApi = new KickerApi(gameObject, player, physicsEngine);

			player.Register(KickerApi, this);
			if (GetComponent<KickerColliderComponent>()) {
				RegisterPhysics(physicsEngine);
			}
		}

		private void Start()
		{
			if (KickerApi?.KickerCoil != null) {
				_originalKickerAngle = KickerApi.KickerCoil.Coil.Angle;
			}
		}

		#endregion

		#region IBallCreationPosition

		// The ball is parented to the playfield, so its spawn point has to be expressed in playfield
		// space - not relative to whatever the kicker happens to be grouped under. Like VP, the ball
		// spawns at the kicker's own height: a kicker sunk below the playfield (a modelled trough
		// exit) creates its ball down there, where the capture puts it anyway.
		public Vertex3D GetBallCreationPosition()
		{
			var position = PositionInPlayfield;
			return new Vertex3D(position.x, position.y, position.z);
		}

		public Vertex3D GetBallCreationVelocity() => new Vertex3D(0.1f, 0, 0);

		#endregion

	}

	[Serializable]
	public class KickerCoil
	{
		public string Name;
		[SerializeField, HideInInspector]
		public string Id;
		public float Speed = 3f;
		public float Angle = 90f;
		public float Inclination;

		internal bool HasId => !string.IsNullOrEmpty(Id);
		internal void GenerateId() => Id = $"coil_{Guid.NewGuid().ToString().Substring(0, 8)}";
	}
}
