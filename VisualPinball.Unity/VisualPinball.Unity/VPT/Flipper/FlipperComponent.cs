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
using NLog;
using Unity.Mathematics;
using UnityEngine;
using VisualPinball.Engine.Game.Engines;
using VisualPinball.Engine.Math;
using VisualPinball.Engine.VPT;
using VisualPinball.Engine.VPT.Flipper;
using VisualPinball.Engine.VPT.Table;
using Color = UnityEngine.Color;
using Logger = NLog.Logger;

#if UNITY_EDITOR
using UnityEditor;
#endif

namespace VisualPinball.Unity
{
	[SelectionBase]
	[PackAs("Flipper")]
	[AddComponentMenu("Pinball/Game Item/Flipper")]
	[HelpURL("https://docs.visualpinball.org/creators-guide/manual/mechanisms/flippers.html")]
	public class FlipperComponent : MainRenderableComponent<FlipperData>,
		IFlipperData, ISwitchDeviceComponent, ICoilDeviceComponent, IAnimationValueEmitter<float>,
		IPackable
	{
		private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

		#region Data

		public Vector3 Position {
			get => transform.localPosition.TranslateToVpx();
			set => transform.localPosition = value.TranslateToWorld();
		}

		public float PosX => Position.x;
		public float PosY => Position.y;

		public float StartAngle {
			get => transform.localEulerAngles.y > 180 ? transform.localEulerAngles.y - 360 : transform.localEulerAngles.y;
			set => transform.SetLocalYRotation(math.radians(value));
		}

		[Range(-180f, 180f)]
		[Tooltip("Angle of the flipper in end position (flipped)")]
		public float EndAngle = 70.0f;

		// todo implement
		[Tooltip("This does nothing yet!")]
		public bool IsEnabled = true;

		[Tooltip("If set, the flipper relies on two coils, the power coil and the hold coil. Only enable if your gamelogic engine supports it (PinMAME abstracts dual-would flippers).")]
		public bool IsDualWound;

		[Range(0, 100f)]
		[Tooltip("Height of the flipper plastic.")]
		public float _height = 50.0f;
		public float Height => _height;

		[Range(0, 50f)]
		[Tooltip("Radius of the flipper's larger end.")]
		public float _baseRadius = 21.5f;
		public float BaseRadius => _baseRadius;

		[Range(0, 50f)]
		[Tooltip("Radius of the flipper's smaller end.")]
		public float _endRadius = 13.0f;
		public float EndRadius => _endRadius;

		[Min(0)]
		[Tooltip("It's not clear what TF this does. Relict from VPX.")]
		public float FlipperRadiusMin;

		[Range(10f, 250f)]
		[Tooltip("The length of the flipper")]
		public float FlipperRadiusMax = 130.0f;
		public float FlipperRadius => FlipperRadiusMax;

		[Range(0f, 50f)]
		[Tooltip("Thickness of the rubber")]
		public float _rubberThickness = 7.0f;
		public float RubberThickness => _rubberThickness;

		[Range(0f, 50f)]
		[Tooltip("Vertical position of the rubber")]
		public float _rubberHeight = 19.0f;
		public float RubberHeight => _rubberHeight;

		[Range(0, 100f)]
		[Tooltip("Vertical size of the rubber")]
		public float _rubberWidth = 24.0f;
		public float RubberWidth => _rubberWidth;

		[HideInInspector]
		public bool InstantiateAsPrefab;

		#endregion

		#region Packaging

		public byte[] Pack() => FlipperPackable.Pack(this);

		public byte[] PackReferences(Transform root, PackagedRefs refs, PackagedFiles files) => Array.Empty<byte>();

		public void Unpack(byte[] bytes) => FlipperPackable.Unpack(bytes, this);

		public void UnpackReferences(byte[] data, Transform root, PackagedRefs refs, PackagedFiles files) { }

		#endregion

		#region Overrides and Constants

		public override ItemType ItemType => ItemType.Flipper;
		public override string ItemName => "Flipper";

		public override FlipperData InstantiateData() => new FlipperData();

		public override bool HasProceduralMesh => !InstantiateAsPrefab;

		protected override Type MeshComponentType { get; } = typeof(MeshComponent<FlipperData, FlipperComponent>);
		protected override Type ColliderComponentType { get; } = typeof(ColliderComponent<FlipperData, FlipperComponent>);

		public const string MainCoilItem = "main_coil";
		public const string HoldCoilItem = "hold_coil";
		public const string EosSwitchItem = "eos_switch";

		#endregion

		#region Wiring

		public IEnumerable<GamelogicEngineSwitch> AvailableSwitches => new[] {
			new GamelogicEngineSwitch(EosSwitchItem) {
				Description = "EOS Switch",
				IsPulseSwitch = false,
			}
		};

		public SwitchDefault SwitchDefault => SwitchDefault.Configurable;

		public IEnumerable<GamelogicEngineCoil> AvailableCoils => IsDualWound
			? new[] {
				new GamelogicEngineCoil(MainCoilItem) { Description = "Main Coil" },
				new GamelogicEngineCoil(HoldCoilItem) { Description = "Hold Coil" },
			}
			: new[] { new GamelogicEngineCoil(MainCoilItem) };

		IApiCoil ICoilDeviceComponent.CoilDevice(string deviceId) => ((IApiCoilDevice)FlipperApi).Coil(deviceId);

		IEnumerable<GamelogicEngineCoil> IDeviceComponent<GamelogicEngineCoil>.AvailableDeviceItems => AvailableCoils;
		IEnumerable<GamelogicEngineSwitch> IDeviceComponent<GamelogicEngineSwitch>.AvailableDeviceItems => AvailableSwitches;
		IEnumerable<IGamelogicEngineDeviceItem> IWireableComponent.AvailableWireDestinations => AvailableCoils;
		IEnumerable<IGamelogicEngineDeviceItem> IDeviceComponent<IGamelogicEngineDeviceItem>.AvailableDeviceItems => AvailableCoils;

		#endregion

		#region Transformation

		/// <summary>
		/// Returns the local-to-world matrix of the flipper, but without the rotation around the Y-axis.
		/// </summary>
		public float4x4 LocalToWorldPhysicsMatrix
		{
			get
			{
				var t = transform;
				var m = t.localToWorldMatrix;
				var r = t.localRotation.eulerAngles;
				return math.mul(m, math.inverse(float4x4.RotateY(math.radians(r.y))));
			}
		}

		private FlipperApi _flipperApi;

		#endregion

		#region Conversion

		public override IEnumerable<MonoBehaviour> SetData(FlipperData data)
		{
			var updatedComponents = new List<MonoBehaviour> { this };

			// transforms
			Position = new Vector3(data.Center.X, data.Center.Y, 0);
			transform.localEulerAngles = Vector3.zero;
			StartAngle = data.StartAngle > 180f ? data.StartAngle - 360f : data.StartAngle;

			// geometry
			_height = data.Height;
			_baseRadius = data.BaseRadius;
			_endRadius = data.EndRadius;
			EndAngle = data.EndAngle > 180f ? data.EndAngle - 360f : data.EndAngle;
			FlipperRadiusMin = data.FlipperRadiusMin;
			FlipperRadiusMax = data.FlipperRadiusMax;
			_rubberThickness = data.RubberThickness;
			_rubberHeight = data.RubberHeight;
			_rubberWidth = data.RubberWidth;

			// states
			IsEnabled = data.IsEnabled;
			IsDualWound = data.IsDualWound;

			// collider data
			var colliderComponent = gameObject.GetComponent<FlipperColliderComponent>();
			if (colliderComponent) {
				colliderComponent.Mass = data.Mass;
				colliderComponent.Strength = data.Strength;
				colliderComponent.Elasticity = data.Elasticity;
				colliderComponent.ElasticityFalloff = data.ElasticityFalloff;
				colliderComponent.Friction = data.Friction;
				colliderComponent.Return = data.Return;
				colliderComponent.RampUp = data.RampUp;
				colliderComponent.TorqueDamping = data.TorqueDamping;
				colliderComponent.TorqueDampingAngle = data.TorqueDampingAngle;
				colliderComponent.Scatter = data.Scatter;
				updatedComponents.Add(colliderComponent);
			}

			return updatedComponents;
		}

		public override IEnumerable<MonoBehaviour> SetReferencedData(FlipperData data, Table table, IMaterialProvider materialProvider, ITextureProvider textureProvider, Dictionary<string, IMainComponent> components)
		{
			// surface
			ParentToSurface(data.Surface, data.Center, components);

			UpdateTransforms();

			// children mesh creation and visibility
			var baseMesh = GetComponentInChildren<FlipperBaseMeshComponent>();
			if (baseMesh) {
				baseMesh.CreateMesh(data, table, textureProvider, materialProvider);
				baseMesh.gameObject.SetActive(data.IsVisible);
			}

			var rubberMesh = GetComponentInChildren<FlipperRubberMeshComponent>();
			if (rubberMesh) {
				rubberMesh.CreateMesh(data, table, textureProvider, materialProvider);
				rubberMesh.gameObject.SetActive(data.IsVisible);
			}

			return Array.Empty<MonoBehaviour>();
		}

		public override FlipperData CopyDataTo(FlipperData data, string[] materialNames, string[] textureNames, bool forExport)
		{
			// name and transforms
			data.Name = name;
			data.Center = new Vertex2D(Position.x, Position.y);
			data.StartAngle = StartAngle;

			// geometry
			data.Height = _height;
			data.BaseRadius = _baseRadius;
			data.EndRadius = _endRadius;
			data.EndAngle = EndAngle;
			data.FlipperRadiusMin = FlipperRadiusMin;
			data.FlipperRadiusMax = FlipperRadiusMax;
			data.RubberThickness = _rubberThickness;
			data.RubberHeight = _rubberHeight;
			data.RubberWidth = _rubberWidth;

			// states
			data.IsEnabled = IsEnabled;
			data.IsDualWound = IsDualWound;

			// children visibility
			var baseMesh = GetComponentInChildren<FlipperBaseMeshComponent>();
			data.IsVisible = baseMesh && baseMesh.gameObject.activeInHierarchy;

			// collider data
			var colliderComponent = gameObject.GetComponent<FlipperColliderComponent>();
			if (colliderComponent) {
				data.Mass = colliderComponent.Mass;
				data.Strength = colliderComponent.Strength;
				data.Elasticity = colliderComponent.Elasticity;
				data.ElasticityFalloff = colliderComponent.ElasticityFalloff;
				data.Friction = colliderComponent.Friction;
				data.Return = colliderComponent.Return;
				data.RampUp = colliderComponent.RampUp;
				data.TorqueDamping = colliderComponent.TorqueDamping;
				data.TorqueDampingAngle = colliderComponent.TorqueDampingAngle;
				data.Scatter = colliderComponent.Scatter;
			}

			return data;
		}

		public override void CopyFromObject(GameObject go)
		{
			// main component
			var srcMainComp = go.GetComponent<FlipperComponent>();
			if (srcMainComp) {
				StartAngle = srcMainComp.StartAngle;
				EndAngle = srcMainComp.EndAngle;
				IsDualWound = srcMainComp.IsDualWound;
			}
		}

		#endregion

		#region Editor Tooling

#if UNITY_EDITOR

		protected void OnDrawGizmosSelected()
		{
			const int height = 0;
			var poly = GetEnclosingPolygon(height: height);
			if (poly == null) {
				return;
			}

			Gizmos.matrix = Matrix4x4.identity;
			Handles.matrix = Matrix4x4.identity;

			// Draw enclosing polygon
			Gizmos.color = Color.cyan;
			if (IsLeft) {
				Gizmos.color = new Color(Gizmos.color.g, Gizmos.color.b, Gizmos.color.r, Gizmos.color.a);
			}
			for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++) {
				var a0 = transform.TransformPoint(poly[j].TranslateToWorld());
				var b0 = transform.TransformPoint(poly[i].TranslateToWorld());
				Gizmos.DrawLine(a0, b0);
			}

			// Draw arc arrow
			List<Vector3> arrow = new List<Vector3>();
			float start = -90F;
			float end = -90F + EndAngle - StartAngle;
			if (IsLeft) {
				(start, end) = (end, start);
			}
			AddPolyArc(arrow, Vector3.zero, FlipperRadiusMax - 20F, start, end, height: height);
			if (arrow.Count == 0) {
				return;
			}
			for (int i = 1, j = 0; i < arrow.Count; j = i++) {
				Gizmos.DrawLine(transform.TransformPoint(arrow[j].TranslateToWorld()), transform.TransformPoint(arrow[i].TranslateToWorld()));
			}

			if (start == end) {
				return;
			}
			var last = IsLeft ? arrow[0] : arrow[arrow.Count - 1];
			var tmpA = IsLeft ? start + 90F + 3F : end + 90F - 3F;
			var a = Quaternion.Euler(0, 0, tmpA) * new Vector3(0, -FlipperRadiusMax + 15F, height);
			var b = Quaternion.Euler(0, 0, tmpA) * new Vector3(0F, -FlipperRadiusMax + 25F, height);
			Gizmos.DrawLine(transform.TransformPoint(last.TranslateToWorld()), transform.TransformPoint(a.TranslateToWorld()));
			Gizmos.DrawLine(transform.TransformPoint(last.TranslateToWorld()), transform.TransformPoint(b.TranslateToWorld()));
			Gizmos.color = Color.white;
		}

#endif

		#endregion

		#region Flipper Correction

		private bool IsLeft => EndAngle < StartAngle;

		//! Add a circle arc on a given polygon (used for enclosing poygon)
		public static void AddPolyArc(List<Vector3> poly, Vector3 center, float radius, float angleFrom, float angleTo, float stepSize = 1F, float height = 0f)
		{
			angleFrom %= 360;
			angleTo %= 360;

			angleFrom = angleFrom < 0 ? angleFrom + 360 : angleFrom;
			angleTo = angleTo < 0 ? angleTo + 360 : angleTo;
			angleFrom *= Mathf.PI / 180F;
			angleTo *= Mathf.PI / 180F;
			float angleDiffRad = angleTo - angleFrom;
			if (angleDiffRad < 0)
				angleDiffRad += Mathf.PI * 2;

			float arcLength = Mathf.Abs(angleDiffRad) * radius;
			int num = Mathf.CeilToInt(arcLength / Mathf.Abs(stepSize));
			if (num <= 0) {
				return;
			}
			float stepA = angleDiffRad / num;
			if (stepSize < 0) {
				stepA = -stepA;
			}

			float a = angleFrom;
			for (int i = 0; i <= num; i++) {
				poly.Add(new Vector3(center.x + Mathf.Cos(a) * radius, center.y + Mathf.Sin(a) * radius, height));
				a += stepA;
			}
		}

		public List<Vector3> GetEnclosingPolygon(float margin = 0.0F, float stepSize = 5F, float height = 0f)
		{
			var swing = EndAngle - StartAngle;
			swing = Mathf.Abs(swing);

			List<Vector3> ret = new List<Vector3>(); // TODO: caching

			float baseRadius = _baseRadius + margin;
			float tipRadius = _endRadius + margin;
			Vector3 baseLocalPos = Vector3.zero;
			float length = FlipperRadiusMax;
			Vector3 tipLocalPos = Vector3.up * -length;

			if (swing < 180F) {
				AddPolyArc(ret, baseLocalPos, baseRadius, swing, 180F, stepSize, height);
			} else {
				if (IsLeft) {
					ret.Add(Quaternion.Euler(0, 0, swing) * new Vector3(baseRadius, 0F, 0F));
				} else {
					ret.Add(new Vector3(-baseRadius, 0F, 0F));
				}
			}
			AddPolyArc(ret, tipLocalPos, tipRadius, 180F, 270F, stepSize, height);
			AddPolyArc(ret, baseLocalPos, length + tipRadius, 270F, 270F + swing, stepSize, height);
			Vector3 swingTipLocalPos = baseLocalPos + Quaternion.Euler(0, 0, swing) * new Vector3(0, -length, 0);
			AddPolyArc(ret, swingTipLocalPos, tipRadius, 270F + swing, swing, stepSize, height);

			if (IsLeft) { // left
				var rot = Quaternion.Euler(0, 0, -swing);
				for (int i = 0; i < ret.Count; i++) {
					ret[i] = rot * ret[i];
				}
			}

			return ret;
		}

		#endregion

		#region Runtime

		public FlipperApi FlipperApi { get; private set; }
		public event Action<float> OnAnimationValueChanged;

		private float _lastRotationAngle;

		private void Awake()
		{
			var player = GetComponentInParent<Player>();
			var physicsEngine = GetComponentInParent<PhysicsEngine>();
			FlipperApi = new FlipperApi(gameObject, player, physicsEngine);

			player.Register(FlipperApi, this);
			RegisterPhysics(physicsEngine);
		}

		private void Start()
		{
			_flipperApi = GetComponentInParent<Player>().TableApi.Flipper(this);
		}

		public void UpdateAnimationValue(float value) => UpdateAnimationValue(value, 0, 0);

		internal void UpdateAnimationValue(float value, sbyte poweredDirection, long snapshotUsec)
		{
			if (HasAngleChanged(_lastRotationAngle, value)) {
				var poweredStroke = (value - _lastRotationAngle) * poweredDirection > 0;
				_lastRotationAngle = value;
				transform.SetLocalYRotation(value);
				if (poweredStroke) InputLatencyTracker.RecordFlipperVisualMovement(poweredDirection < 0, snapshotUsec);
				OnAnimationValueChanged?.Invoke(value);
			}
		}

		#endregion

		#region State

		internal FlipperState CreateState()
		{
			var colliderComponent = gameObject.GetComponent<FlipperColliderComponent>();
			if (colliderComponent) {

				// vpx physics
				var staticData = GetStaticData(colliderComponent);
				var unified = GetComponentInParent<PhysicsEngine>(true)?.UseUnifiedPhysics == true;
				var state = new FlipperState(
					staticData,
					GetMovementData(staticData),
					GetVelocityData(staticData),
					GetHitData(),
					unified ? default : GetFlipperTricksData(colliderComponent, staticData),
					new SolenoidState { Value = false }
				);

				// flipper correction (nFozzy) assumes a static playfield-aligned flipper
				if (!unified && colliderComponent.FlipperCorrection) {
					if (colliderComponent.IsKinematic) {
						Logger.Warn("Flipper \"{Name}\" is kinematic; skipping flipper correction trigger.", name);
					} else {
						SetupFlipperCorrection(colliderComponent);
					}
				}

				return state;
			}
			return default;
		}

		internal FlipperTricksData GetFlipperTricksData(FlipperColliderComponent colliderComponent, FlipperStaticData staticData)
		{
			return new FlipperTricksData {
				UseFlipperTricksPhysics = colliderComponent.useFlipperTricksPhysics,
				SOSRampUp = colliderComponent.SOSRampUp,
				SOSEM = colliderComponent.SOSEM,
				EOSReturn = colliderComponent.EOSReturn,
				EOSTNew = colliderComponent.EOSTNew,
				EOSANew = colliderComponent.EOSANew,
				EOSRampup = colliderComponent.EOSRampup,
				Overshoot = math.radians(colliderComponent.Overshoot),
				AngleEnd = staticData.AngleEnd,
				TorqueDamping = staticData.TorqueDamping,
				TorqueDampingAngle = staticData.TorqueDampingAngle,
				RampUpSpeed = staticData.RampUpSpeed,

				UseFlipperLiveCatch = colliderComponent.useFlipperLiveCatch,
				LiveCatchDistanceMin = colliderComponent.LiveCatchDistanceMin, // vp units from base
				LiveCatchDistanceMax = colliderComponent.LiveCatchDistanceMax, // vp units from base
				LiveCatchMinimalBallSpeed = colliderComponent.LiveCatchMinimalBallSpeed,
				LiveCatchPerfectTime = colliderComponent.LiveCatchPerfectTime,
				LiveCatchFullTime = colliderComponent.LiveCatchFullTime,
				LiveCatchInaccurateBounceSpeedMultiplier = colliderComponent.LiveCatchInaccurateBounceSpeedMultiplier,
				LiveCatchMinimalBounceSpeedMultiplier = colliderComponent.LiveCatchMinmalBounceSpeedMultiplier,
				LiveCatchBaseDampenDistance = colliderComponent.LiveCatchBaseDampenDistance,
				LiveCatchBaseDampen = colliderComponent.LiveCatchBaseDampen,

				//initialize
				OriginalAngleEnd = staticData.AngleEnd,
				OriginalRampUpSpeed = staticData.RampUpSpeed,
				OriginalTorqueDamping = staticData.TorqueDamping,
				OriginalTorqueDampingAngle = staticData.TorqueDampingAngle
			};
		}

		internal FlipperStaticData GetStaticData(FlipperColliderComponent colliderComponent)
		{
			float flipperRadius;
			if (FlipperRadiusMin > 0 && FlipperRadiusMax > FlipperRadiusMin) {
				flipperRadius = FlipperRadiusMax - (FlipperRadiusMax - FlipperRadiusMin) /* m_ptable->m_globalDifficulty*/;
				flipperRadius = math.max(flipperRadius, _baseRadius - _endRadius + 0.05f);

			} else {
				flipperRadius = FlipperRadiusMax;
			}

			var endRadius = math.max(_endRadius, 0.01f); // radius of flipper end
			flipperRadius = math.max(flipperRadius, 0.01f); // radius of flipper arc, center-to-center radius
			var angleStart = math.radians(StartAngle);
			var angleEnd = math.radians(EndAngle);

			if (angleEnd == angleStart) {
				// otherwise hangs forever in collisions/updates
				angleEnd += 0.0001f;
			}

			// The moment of inertia uses the real flipper shape, the rod approximation
			// (mass * flipperRadius^2 / 3) only rescales the coil torque, so the flipper
			// still swings like tables were tuned on. Ball impacts do change: they now see
			// the shape's inertia.
			var inertiaShape = InertiaShape(math.max(_baseRadius, 0.01f), endRadius, flipperRadius);
			var torqueScale = 3f * inertiaShape / (flipperRadius * flipperRadius);
			if (!math.isfinite(inertiaShape) || inertiaShape <= 0f) {
				// one circle inside the other has no tangent faces: keep the rod
				inertiaShape = (float)(1.0 / 3.0) * (flipperRadius * flipperRadius);
				torqueScale = 1f;
			}

			return new FlipperStaticData {
				Inertia = colliderComponent.Mass * inertiaShape,
				TorqueScale = torqueScale,
				AngleStart = angleStart,
				AngleEnd = angleEnd,
				Strength = colliderComponent.Strength,
				ReturnRatio = colliderComponent.Return,
				TorqueDamping = colliderComponent.TorqueDamping,
				TorqueDampingAngle = colliderComponent.TorqueDampingAngle,
				RampUpSpeed = colliderComponent.RampUp,

				EndRadius = endRadius,
				FlipperRadius = flipperRadius
			};
		}

		/// <summary>
		/// Shape factor k^2 of the flipper's moment of inertia about its base circle's
		/// center (I = mass * k^2). The flipper is the convex hull of the base and end
		/// circles, an isosceles trapezoid plus two circular segments, with a uniform area
		/// density. Each section's polar second moment about the rotation axis is summed
		/// and divided by the total area.
		/// </summary>
		/// <remarks>Ported from Visual Pinball's FlipperMoverObject::UpdateInertia.</remarks>
		internal static float InertiaShape(float baseRadius, float endRadius, float flipperRadius)
		{
			var ratio = (baseRadius - endRadius) / flipperRadius;

			var fa = math.asin(ratio); // face-to-centerline angle (center to center)
			var sinFa = ratio;
			var cosFa = math.sqrt(1.0f - ratio * ratio);

			var twoFa = fa + fa;
			var eTheta = math.PI - twoFa; // end segment central angle (minor)
			var bTheta = math.PI + twoFa; // base segment central angle (major)
			var sin2Fa = math.sin(twoFa);
			var sinE = sin2Fa;            // sin(pi - 2fa)
			var sinB = -sin2Fa;           // sin(pi + 2fa)
			var cosFa2 = cosFa * cosFa;   // sin^2(theta/2) for both segments

			// Trapezoid: parallel sides b (base end) and a (flipper end), height ht
			//   chord b at x = baseRadius * sinFa, width 2 * baseRadius * cosFa
			//   chord a at x = flipperRadius + endRadius * sinFa, width 2 * endRadius * cosFa
			var a = endRadius * (2.0f * cosFa);
			var b = baseRadius * (2.0f * cosFa);
			var ht = flipperRadius - sinFa * (baseRadius - endRadius); // = flipperRadius * cos^2(fa)
			var areaT = 0.5f * ht * (a + b);
			var inertiaTc = ht * (16.0f * (ht * ht) * (a * b) + 4.0f * (ht * ht) * (a * a + b * b)
			                      + 3.0f * (a * a) * (a * a) + 6.0f * (a * a) * (b * b)
			                      + 6.0f * (a * b) * (a * a + b * b) + 3.0f * (b * b) * (b * b))
			                / (144.0f * (a + b));
			var xcT = baseRadius * sinFa + ht * (2.0f * a + b) / (3.0f * (a + b));
			var inertiaT = inertiaTc + areaT * xcT * xcT;

			// Base segment (major): chord at x = baseRadius * sinFa, the segment wraps the back.
			// The polar moment formula gives it about the base circle's center, the rotation axis.
			var areaB = 0.5f * (baseRadius * baseRadius) * (bTheta - sinB);
			var inertiaB = 0.25f * (baseRadius * baseRadius) * (baseRadius * baseRadius)
			               * (bTheta - sinB + (float)(2.0 / 3.0) * sinB * cosFa2);

			// End segment (minor): chord at x = flipperRadius + endRadius * sinFa, the segment on the
			// far side. Translated from the end circle's center, through the segment's centroid,
			// out to the rotation axis.
			var areaE = 0.5f * (endRadius * endRadius) * (eTheta - sinE);
			var inertiaELocal = 0.25f * (endRadius * endRadius) * (endRadius * endRadius)
			                    * (eTheta - sinE + (float)(2.0 / 3.0) * sinE * cosFa2);
			var dE = (float)(4.0 / 3.0) * endRadius * cosFa * cosFa2 / (eTheta - sinE);
			var inertiaE = inertiaELocal + areaE * ((flipperRadius + dE) * (flipperRadius + dE) - dE * dE);

			return (inertiaT + inertiaB + inertiaE) / (areaT + areaB + areaE);
		}

		internal FlipperMovementState GetMovementData(FlipperStaticData d)
		{
			// store flipper base rotation without starting angle
			var baseRotation = math.normalize(math.mul(
				math.normalize(transform.rotation),
				quaternion.EulerXYZ(0, 0, -d.AngleStart)
			));
			return new FlipperMovementState {
				Angle = d.AngleStart,
				AngleSpeed = 0f,
				AngularMomentum = 0f,
				EnableRotateEvent = 0,
			};
		}

		internal static FlipperVelocityData GetVelocityData(FlipperStaticData d)
		{
			return new FlipperVelocityData {
				AngularAcceleration = 0f,
				ContactTorque = 0f,
				CurrentTorque = 0f,
				Direction = d.AngleEnd >= d.AngleStart,
				IsInContact = false
			};
		}

		internal FlipperHitData GetHitData()
		{
			var ratio = (math.max(_baseRadius, 0.01f) - math.max(_endRadius, 0.01f)) / math.max(FlipperRadiusMax, 0.01f);
			var zeroAngNorm = new float2(
				math.sqrt(1.0f - ratio * ratio), // F2 Norm, used in Green's transform, in FPM time search  // =  sinf(faceNormOffset)
				-ratio                              // F1 norm, change sign of x component, i.e -zeroAngNorm.x // = -cosf(faceNormOffset)
			);

			return new FlipperHitData {
				ZeroAngNorm = zeroAngNorm,
				HitMomentBit = true,
				LastHitFace = false,
			};
		}

		private void SetupFlipperCorrection(FlipperColliderComponent colliderComponent)
		{
			var fc = colliderComponent.FlipperCorrection;
			var ta = GetComponentInParent<TableComponent>();

			if (!ta) {
				throw new InvalidOperationException("Cannot create correction trigger for flipper outside of the table hierarchy.");
			}

			// create new gameobject with the correct components, the gameobject will handle itself after that.
			var go = new GameObject {
				name = $"{name} (Flipper Correction)",
			};
			go.transform.SetParent(gameObject.transform.parent, false);
			var triggerComponent = go.AddComponent<TriggerComponent>();
			var triggerCollider = go.AddComponent<TriggerColliderComponent>();
			colliderComponent.TriggerItemId = UnityObjectId.Get(go);

			triggerCollider.ForFlipper = this;
			triggerCollider.TimeThresholdMs = fc.TimeThresholdMs;

			var localPos = transform.localPosition.TranslateToVpx();
			triggerComponent.Position = new Vector2(localPos.x, localPos.y);

			var poly = GetEnclosingPolygon(23, 12);
			var dragPoints = new DragPointData[poly.Count];
			triggerCollider.HitHeight = 150F; // nFozzy's recommendation, but I think 50 should be ok

			// this was taken from the 2021 code when we had the playfield transformed to vpx world:
			// p = ta.transform.InverseTransformPoint(transform.TransformPoint(poly[i]))
			// this is basically (ta.transform.worldToLocalMatrix * transform.localToWorldMatrix)
			// but I couldn't get this transformation correctly from our current transforms.
			// using Matrix4x4.Rotate(quaternion.Euler(new float3(0, 0, -StartAngle))) and transforming
			// to localPos was close, but not close enough.
			//
			// var flipperToPlayfield = new Matrix4x4(
			// 	new Vector4(-0.50754f, 0.86163f, 0, 0),
			// 	new Vector4(-0.86163f, -0.50754f, 0, 0),
			// 	new Vector4(0, 0, 1f, 0),
			// 	new Vector4(278.21380f, 1803.27200f, 0, 1f)
			// );

			// UPDATE: just rotating the points by the start angle seems to work fine.
			var flipperToPlayfield = Matrix4x4.Rotate(Quaternion.Euler(0, 0,  StartAngle));

			for (var i = 0; i < poly.Count; i++) {
				// Poly points are expressed in flipper's frame: rotate to get it to the correct position.
				var p = flipperToPlayfield.MultiplyPoint3x4(poly[i]);
				dragPoints[poly.Count - i - 1] = new DragPointData(p.x, p.y);
			}
			triggerComponent.DragPoints = dragPoints;

			// create polarities and velocities curves
			var polarities = new float2[fc.PolaritiesCurveSlicingCount + 1];
			if (fc.Polarities != null && fc.Polarities.length > 0) {
				Discretize(fc.Polarities, polarities);

			} else {
				for (var i = 0; i < fc.PolaritiesCurveSlicingCount + 1; i++) {
					polarities[i] = new float2(i / (float)fc.PolaritiesCurveSlicingCount, 0);
				}
			}
			triggerCollider.FlipperPolarities = polarities;

			var velocities = new float2[fc.VelocitiesCurveSlicingCount + 1];
			if (fc.Velocities != null && fc.Velocities.length > 0) {
				Discretize(fc.Velocities, velocities);

			} else {
				for (var i = 0; i < fc.VelocitiesCurveSlicingCount + 1; i++) {
					velocities[i] = new float2(i / (float)fc.VelocitiesCurveSlicingCount, 1f);
				}
			}
			triggerCollider.FlipperVelocities = velocities;

			// need to explicitly register, since awake was called before the components were added.
			var player = GetComponentInParent<Player>();
			var physicsEngine = GetComponentInParent<PhysicsEngine>();
			triggerComponent.TriggerApi = new TriggerApi(triggerComponent.gameObject, player, physicsEngine);
			player.Register(triggerComponent.TriggerApi, triggerComponent);
			physicsEngine.Register(triggerComponent);
		}

		internal static void Discretize(AnimationCurve curve, IList<float2> outArray)
		{
			if (outArray.Count == 0 || curve.length == 0) {
				return;
			}
			var start = curve[0].time;
			var end = curve[curve.length - 1].time;
			if (outArray.Count == 1) {
				outArray[0] = new float2(start, curve.Evaluate(start));
				return;
			}
			var lastIndex = outArray.Count - 1;
			for (var i = 0; i < lastIndex; i++) {
				var t = math.lerp(start, end, i / (float)lastIndex);
				outArray[i] = new float2(t, curve.Evaluate(t));
			}
			outArray[lastIndex] = new float2(end, curve.Evaluate(end));
		}

		#endregion


	}
}
