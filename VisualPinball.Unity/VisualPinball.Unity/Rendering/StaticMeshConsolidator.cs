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
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using NLog;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Splines;
using VisualPinball.Unity.Editor;
using VisualPinball.Unity.Playfield;
using VisualPinball.Unity.Simulation;
using Logger = NLog.Logger;
using Object = UnityEngine.Object;

namespace VisualPinball.Unity
{
	/// <summary>
	/// Explicit eligibility contract for custom <see cref="MonoBehaviour"/> components attached inside
	/// a table hierarchy that do not dynamically look up or mutate arbitrary scene renderers by name.
	/// Every serialized object reference (including nested serialized structs/classes and collections)
	/// held by an implementing component is still scanned and excluded.
	/// </summary>
	public interface IStaticBatchSafeComponent
	{
	}

	/// <summary>
	/// Configuration for <see cref="StaticMeshConsolidator"/>.
	/// </summary>
	public sealed class StaticMeshConsolidationOptions
	{
		/// <summary>Default spatial grid cell size in meters (playfield is ~0.55 m x 1.1 m).</summary>
		public const float DefaultCellSize = 0.35f;

		/// <summary>Default vertex budget per consolidated chunk mesh.</summary>
		public const int DefaultMaxVerticesPerChunk = 131072;

		/// <summary>
		/// Default maximum source world-space bounding-box extent (meters). Larger single parts stay
		/// unmerged so they do not inflate a spatial cell's culling bounds across the table.
		/// </summary>
		public const float DefaultMaxSourceBoundsExtent = 0.75f;

		/// <summary>Spatial grid cell size in scope-local meters for preserving frustum culling accuracy.</summary>
		public float CellSize = DefaultCellSize;

		/// <summary>Maximum vertex count per generated merged mesh chunk.</summary>
		public int MaxVerticesPerChunk = DefaultMaxVerticesPerChunk;

		/// <summary>
		/// Maximum allowed world-space bounding-box dimension for a source renderer to be merged into
		/// a spatial cell. Set to &lt;= 0 to disable the size cap.
		/// </summary>
		public float MaxSourceBoundsExtent = DefaultMaxSourceBoundsExtent;

		/// <summary>
		/// When true, calls <see cref="Mesh.UploadMeshData(bool)"/> with <c>markNoLongerReadable: true</c>
		/// to release CPU copies of merged vertex/index buffers after GPU upload.
		/// </summary>
		public bool MarkNoLongerReadable = true;

		internal HashSet<string> AdditionalReferenceScannedTypeFullNames;
	}

	/// <summary>
	/// Summary telemetry returned by <see cref="StaticMeshConsolidator.Consolidate"/>.
	/// </summary>
	public readonly struct StaticMeshConsolidationResult
	{
		public readonly int TotalRenderersInspected;
		public readonly int EligibleRenderers;
		public readonly int ConsolidatedRenderers;
		public readonly int CreatedChunks;
		public readonly int CreatedMeshes;
		public readonly int SkippedSingletons;
		public readonly int ExcludedNonReadable;
		public readonly int ExcludedNonTriangle;
		public readonly int ExcludedMaterialOrShader;
		public readonly int ExcludedDynamicOrUnsafe;
		public readonly long ElapsedMilliseconds;
		public readonly string AbortReason;

		public StaticMeshConsolidationResult(
			int totalRenderersInspected,
			int eligibleRenderers,
			int consolidatedRenderers,
			int createdChunks,
			int createdMeshes,
			int skippedSingletons,
			int excludedNonReadable,
			int excludedNonTriangle,
			int excludedMaterialOrShader,
			int excludedDynamicOrUnsafe,
			long elapsedMilliseconds,
			string abortReason = null)
		{
			TotalRenderersInspected = totalRenderersInspected;
			EligibleRenderers = eligibleRenderers;
			ConsolidatedRenderers = consolidatedRenderers;
			CreatedChunks = createdChunks;
			CreatedMeshes = createdMeshes;
			SkippedSingletons = skippedSingletons;
			ExcludedNonReadable = excludedNonReadable;
			ExcludedNonTriangle = excludedNonTriangle;
			ExcludedMaterialOrShader = excludedMaterialOrShader;
			ExcludedDynamicOrUnsafe = excludedDynamicOrUnsafe;
			ElapsedMilliseconds = elapsedMilliseconds;
			AbortReason = abortReason;
		}
	}

	/// <summary>
	/// Consolidates provably immutable static <see cref="MeshRenderer"/>s on a fully assembled active
	/// table into spatially chunked, material-, vertex-layout-, and render-state-grouped merged
	/// <see cref="Mesh"/> assets.
	/// </summary>
	/// <remarks>
	/// Unlike <see cref="StaticBatchingUtility.Combine"/>, consolidating into real <see cref="Mesh"/>
	/// assets preserves compatibility with SRP Batcher, HDRP cached shadows, and URP Surface Cache GI
	/// raw mesh buffers while keeping original <see cref="MeshFilter"/> meshes and colliders intact.
	/// </remarks>
	public static class StaticMeshConsolidator
	{
		public const string BatchContainerName = "__VpeStaticBatches";

		private const int UInt16SafeMaxVertexCount = 65534;
		private const int MaxUvChannels = 8;
		private const int MaxReferenceScanDepth = 4;
		private const float MinDeterminant = 1e-12f;
		private const float BoundsOverrideEpsilonSq = 1e-5f;
		private const float ProbeContainEpsilon = 1e-4f;

		private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

		private static readonly int SurfaceTypeId = Shader.PropertyToID("_SurfaceType");
		private static readonly int SurfaceId = Shader.PropertyToID("_Surface");
		private static readonly int NormalMapSpaceId = Shader.PropertyToID("_NormalMapSpace");
		private static readonly int NormalMapOsId = Shader.PropertyToID("_NormalMapOS");
		private static readonly int BentNormalMapOsId = Shader.PropertyToID("_BentNormalMapOS");
		private static readonly int ObjectSpaceUvMappingId = Shader.PropertyToID("_ObjectSpaceUVMapping");
		private static readonly int ObjectSpaceUvMappingEmissiveId = Shader.PropertyToID("_ObjectSpaceUVMappingEmissive");
		private static readonly int DisplacementModeId = Shader.PropertyToID("_DisplacementMode");
		private static readonly int VpeMakeTriplanarId = Shader.PropertyToID("_VpeMakeTriplanar");
		private static readonly int VpeMakeTriplanarWorldSpaceId = Shader.PropertyToID("_VpeMakeTriplanarWorldSpace");
		private static readonly int NormalMapId = Shader.PropertyToID("_NormalMap");

		private static readonly HashSet<Type> AllowedLeafComponentTypes = new() {
			typeof(Transform),
			typeof(MeshFilter),
			typeof(MeshRenderer),
			typeof(MeshCollider),
			typeof(BoxCollider),
			typeof(SphereCollider),
			typeof(CapsuleCollider),
			typeof(PrimitiveComponent),
			typeof(PrimitiveMeshComponent),
			typeof(PrimitiveColliderComponent),
			typeof(SurfaceComponent),
			typeof(SurfaceTopMeshComponent),
			typeof(SurfaceSideMeshComponent),
			typeof(SurfaceColliderComponent),
			typeof(RampComponent),
			typeof(RampFloorMeshComponent),
			typeof(RampWallMeshComponent),
			typeof(RampWireMeshComponent),
			typeof(RampColliderComponent),
			typeof(RubberComponent),
			typeof(RubberMeshComponent),
			typeof(RubberColliderComponent),
			typeof(RubberGuideComponent),
			typeof(MetalWireGuideComponent),
			typeof(MetalWireGuideMeshComponent),
			typeof(MetalWireGuideColliderComponent),
			typeof(RollingSoundSurfaceComponent),
			typeof(AudioSource),
			typeof(SoundComponent),
			typeof(CollisionSoundComponent),
			typeof(HitSoundComponent),
			typeof(SwitchSoundComponent),
			typeof(CoilSoundComponent),
			typeof(FlipperSoundComponent),
			typeof(KickerReleaseSoundComponent),
			typeof(InputActionSoundComponent),
			typeof(PinballEventSoundComponent),
			typeof(CalloutRequester),
			typeof(MusicRequester),
			typeof(CabinetComponent),
			typeof(BackboxComponent),
			typeof(DragPointSplineComponent),
			typeof(GeneratedDragPointSplineComponent),
			typeof(BoundingBoxComponent),
		};

		private static readonly HashSet<Type> AllowedAncestorComponentTypes = new(AllowedLeafComponentTypes) {
			typeof(PlayfieldComponent),
			typeof(PlayfieldColliderComponent),
			typeof(PlayfieldMeshComponent),
			typeof(PhysicsEngine),
			typeof(SimulationThreadComponent),
			typeof(VisualNudgeComponent),
			typeof(CalloutCoordinator),
			typeof(MusicCoordinator),
			typeof(MusicPlayer),
			typeof(RollingSoundComponent),
			typeof(LightGroupComponent),
		};

		// Exact audited built-in VPE and Unity runtime MonoBehaviour types whose external renderer
		// mutations are either handled explicitly above or proven absent.
		private static readonly HashSet<Type> AuditedBuiltInSafeTableMonoBehaviours = new(AllowedAncestorComponentTypes) {
			typeof(TableComponent),
			typeof(Player),
			typeof(PhysicsEngine),
			typeof(SimulationThreadComponent),
			typeof(DefaultGamelogicEngine),
			typeof(RollingSoundComponent),
			typeof(RollingSoundGraphOwner),
			typeof(PcmAudioRenderer),
			typeof(PcmAudioOutput),
			typeof(MusicCoordinator),
			typeof(MusicPlayer),
			typeof(CalloutCoordinator),
			typeof(CalloutRequester),
			typeof(MusicRequester),
			typeof(VisualNudgeComponent),
			typeof(StaticMeshConsolidationOwner),
			typeof(DerivedTextureOwner),
			typeof(BallRollerComponent),
			typeof(BallShotComponent),
			typeof(SplineContainer),
			typeof(DebugShortcutManager),
			typeof(CameraController),
			typeof(CameraTranslateAndOrbit),
			typeof(CameraClipPlane),
			typeof(FramePacingGraph),
			typeof(CabinetProjectionCamera),
			typeof(NativeWindowHost),
			typeof(PlayfieldMeshComponent),
			typeof(LightComponent),
			typeof(LightGroupComponent),
			typeof(InsertComponent),
			typeof(InsertLightComponent),
			typeof(LightInsertMeshComponent),
			typeof(BumperComponent),
			typeof(BumperBaseComponent),
			typeof(BumperCapComponent),
			typeof(BumperColliderComponent),
			typeof(BumperRingAnimationComponent),
			typeof(BumperSkirtAnimationComponent),
			typeof(FlipperComponent),
			typeof(FlipperBaseMeshComponent),
			typeof(FlipperRubberMeshComponent),
			typeof(FlipperColliderComponent),
			typeof(GateComponent),
			typeof(GateBracketComponent),
			typeof(GateColliderComponent),
			typeof(GateLifterComponent),
			typeof(GateWireAnimationComponent),
			typeof(DropTargetComponent),
			typeof(DropTargetBankComponent),
			typeof(DropTargetColliderComponent),
			typeof(DropTargetAnimationComponent),
			typeof(DropTargetAnimationComponentLegacy),
			typeof(HitTargetComponent),
			typeof(HitTargetColliderComponent),
			typeof(HitTargetAnimationComponent),
			typeof(SpinnerComponent),
			typeof(SpinnerColliderComponent),
			typeof(SpinnerBracketColliderComponent),
			typeof(SpinnerLeverAnimationComponent),
			typeof(SpinnerPlateAnimationComponent),
			typeof(KickerComponent),
			typeof(KickerColliderComponent),
			typeof(TriggerComponent),
			typeof(TriggerColliderComponent),
			typeof(TriggerMeshComponent),
			typeof(TriggerAnimationComponent),
			typeof(PlungerComponent),
			typeof(PlungerColliderComponent),
			typeof(PlungerAnimationComponent),
			typeof(PlungerRodMeshComponent),
			typeof(PlungerSpringMeshComponent),
			typeof(PlungerFlatMeshComponent),
			typeof(SlingshotComponent),
			typeof(RubberDeformationRenderer),
			typeof(RubberSlingshotComponent),
			typeof(MotionControllerComponent),
			typeof(MotionTransformComponent),
			typeof(TurntableComponent),
			typeof(BallComponent),
			typeof(TroughComponent),
			typeof(CabinetScreenComponent),
			typeof(DotMatrixDisplayComponent),
			typeof(SegmentDisplayComponent),
			typeof(ScoreReelDisplayComponent),
			typeof(ScoreReelComponent),
			typeof(ScoreMotorComponent),
			typeof(EventRotateComponent),
			typeof(EventTransformComponent),
			typeof(RotatorComponent),
			typeof(CannonRotatorComponent),
			typeof(StepRotatorMechComponent),
			typeof(SpringHingeComponent),
			typeof(SpringHingeColliderComponent),
			typeof(TiltBobComponent),
			typeof(TeleporterComponent),
			typeof(MagnetComponent),
			typeof(SolenoidComponent),
			typeof(WireRailComponent),
			typeof(WireRailSplineComponent),
			typeof(CollisionSwitchComponent),
#if UNITY_EDITOR
			typeof(PhysicsRenderMaskComponent),
#endif
			typeof(SoundComponent),
			typeof(SoundVoiceManager),
			typeof(CoilSoundComponent),
			typeof(CollisionSoundComponent),
			typeof(FlipperSoundComponent),
			typeof(HitSoundComponent),
			typeof(InputActionSoundComponent),
			typeof(KickerReleaseSoundComponent),
			typeof(PinballEventSoundComponent),
			typeof(SwitchSoundComponent),
		};

		// Exact audited companion-package & Unity SRP MonoBehaviour type names (avoids assembly coupling
		// while preventing arbitrary custom subclasses of IGamelogicEngine/IMechHandler/SoundComponent from bypassing checks).
		private static readonly HashSet<string> AuditedExternalSafeMonoBehaviourFullNames = new(StringComparer.Ordinal) {
			"VisualPinball.Engine.PinMAME.PinMameGamelogicEngine",
			"VisualPinball.Engine.PinMAME.PinMameMechComponent",
			"VisualPinball.Engine.DOF.Unity.DofTriggerComponent",
			"VisualPinball.Engine.DMD.Unity.DmdBridgePlayer",
			"VisualPinball.Engine.DMD.Unity.DmdBridgeBootstrapper+DmdBridgeWatcher",
			"VisualPinball.Engine.DMD.Unity.InSceneDmdDestination+InSceneDmdFramePump",
			"VisualPinball.Engine.PinUp.Unity.PinUpPlayerComponent",
			"VisualPinball.Engine.PinUp.Unity.UnitySoundBank",
			"VisualPinball.Engine.PinUp.Unity.Ssf2Voice",
			"VisualPinball.Engine.Kiki.Unity.KikiGamelogicEngine",
			"VisualPinball.Engine.Kiki.Unity.Native.KikiAudioFilter",
			"VisualPinball.Engine.Kiki.Unity.NodeBoards.KikiSpike2StepperMotionControllerComponent",
			"VisualPinball.Engine.Kiki.Unity.NodeBoards.KikiSpike2StepperNodeComponent",
			"VisualPinball.Unity.WebShow.Uwb.UwbWebViewProvider",
			"VisualPinball.Unity.WebShow.Uwb.UwbOffscreenClientManager",
			"VisualPinball.Unity.VisualScripting.VisualScriptingGamelogicEngine",
			"VisualPinball.Unity.VisualScripting.VisualScriptingGamelogicBridge",
			"VisualPinball.Unity.InsertLightManager",
			"VisualPinball.Unity.LightComponent+HierarchyRelay",
			"VisualPinball.Unity.PackagedContentConsentPrompt",
			"VisualPinball.Engine.Mpf.Unity.MpfGamelogicEngine",
			"VisualPinball.Engine.Mpf.Unity.MediaController.ObjectToggle.EnableDuringMode",
			"VisualPinball.Engine.Mpf.Unity.MediaController.ObjectToggle.ToggleOnEvent",
			"VisualPinball.Engine.Mpf.Unity.MediaController.Sound.EventSound",
			"VisualPinball.Engine.Mpf.Unity.MediaController.Sound.ModeSound",
			"UnityEngine.UI.RawImage",
			"UnityEngine.Rendering.Volume",
			"UnityEngine.Rendering.HighDefinition.HDAdditionalLightData",
			"UnityEngine.Rendering.Universal.UniversalAdditionalLightData",
			"UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData",
			"UnityEngine.Rendering.Universal.UniversalAdditionalCameraData",
			"UnityEngine.Rendering.HighDefinition.HDAdditionalReflectionData",
		};

		// Companion-package MonoBehaviours that do not mutate arbitrary scene renderers, but DO hold
		// serialized target Renderer/GameObject references that must be scanned and excluded.
		private static readonly HashSet<string> AuditedExternalReferenceScannedMonoBehaviourFullNames = new(StringComparer.Ordinal) {
			"VisualPinball.Engine.PinUp.Unity.PinUpScreenComponent",
			"VisualPinball.Engine.Kiki.Unity.KikiLcdDisplayComponent",
			"VisualPinball.Unity.WebShow.WebShowComponent",
		};

		private static readonly HashSet<string> AllowedShaderNames = new(StringComparer.Ordinal) {
			"HDRP/Lit",
			"HDRP/Unlit",
			"HDRP/Fabric",
			"Universal Render Pipeline/Lit",
			"Universal Render Pipeline/Simple Lit",
			"Universal Render Pipeline/Unlit",
			"Hidden/VPE/URP/Lit Triplanar",
			"Standard",
			"Standard (Specular setup)",
			"Unlit/Color",
			"Unlit/Texture",
			"Shader Graphs/Metal",
			"Shader Graphs/Rubber",
		};

		private static readonly Dictionary<Type, FieldInfo[]> ReflectedSerializedFieldsCache = new();

		private static readonly HashSet<Type> SafeLeafValueTypes = new() {
			typeof(Vector2),
			typeof(Vector3),
			typeof(Vector4),
			typeof(Vector2Int),
			typeof(Vector3Int),
			typeof(Quaternion),
			typeof(Color),
			typeof(Color32),
			typeof(Bounds),
			typeof(BoundsInt),
			typeof(Rect),
			typeof(RectInt),
			typeof(Matrix4x4),
			typeof(LayerMask),
			typeof(RenderingLayerMask),
			typeof(Hash128),
			typeof(AnimationCurve),
			typeof(Gradient),
			typeof(Keyframe),
			typeof(GradientColorKey),
			typeof(GradientAlphaKey),
			typeof(RangeInt),
			typeof(Plane),
			typeof(Ray),
			typeof(Ray2D),
			typeof(Pose),
			typeof(PropertyName),
			typeof(Guid),
			typeof(DateTime),
			typeof(DateTimeOffset),
			typeof(TimeSpan),
			typeof(Version),
			typeof(Uri),
		};

		/// <summary>
		/// Consolidates all provably immutable static <see cref="MeshRenderer"/>s under an active
		/// <paramref name="tableRoot"/>.
		/// </summary>
		public static StaticMeshConsolidationResult Consolidate(
			GameObject tableRoot,
			StaticMeshConsolidationOptions options = null,
			CancellationToken cancellationToken = default)
		{
			if (!tableRoot || !tableRoot.activeInHierarchy) {
				var reason = !tableRoot ? "null-root" : "inactive-root";
				return new StaticMeshConsolidationResult(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, reason);
			}

			var existingOwner = tableRoot.GetComponent<StaticMeshConsolidationOwner>();
			if (existingOwner != null && existingOwner.IsConsolidated) {
				return existingOwner.LastResult;
			}

			cancellationToken.ThrowIfCancellationRequested();

			options ??= new StaticMeshConsolidationOptions();
			var cellSize = math.max(0.01f, options.CellSize);
			var maxVerticesPerChunk = math.max(3, options.MaxVerticesPerChunk);
			var maxSourceBoundsExtent = options.MaxSourceBoundsExtent;
			var stopwatch = Stopwatch.StartNew();

			var tableTransform = tableRoot.transform;
			var allRenderers = tableRoot.GetComponentsInChildren<MeshRenderer>(true);
			if (allRenderers.Length < 2) {
				stopwatch.Stop();
				const string fewRenderersReason = "fewer-than-2-renderers";
				Logger.Info(
					"StaticMeshConsolidator: skipped '{Table}' (reason={Reason}, total={Total}) in {ElapsedMs} ms.",
					tableRoot.name, fewRenderersReason, allRenderers.Length, stopwatch.ElapsedMilliseconds);
				return new StaticMeshConsolidationResult(allRenderers.Length, 0, 0, 0, 0, 0, 0, 0, 0, 0, stopwatch.ElapsedMilliseconds, fewRenderersReason);
			}

			if (HasWholeTableDynamicBlocker(tableRoot, out var wholeTableBlockerReason)) {
				stopwatch.Stop();
				Logger.Info(
					"StaticMeshConsolidator: skipped '{Table}' (reason={Reason}, total={Total}) in {ElapsedMs} ms.",
					tableRoot.name, wholeTableBlockerReason, allRenderers.Length, stopwatch.ElapsedMilliseconds);
				return new StaticMeshConsolidationResult(allRenderers.Length, 0, 0, 0, 0, 0, 0, 0, 0, allRenderers.Length, stopwatch.ElapsedMilliseconds, wholeTableBlockerReason);
			}

			if (IsClassicUrpForwardPipeline()) {
				stopwatch.Stop();
				const string urpForwardReason = "classic-urp-forward";
				Logger.Info(
					"StaticMeshConsolidator: skipped '{Table}' (reason={Reason}, total={Total}) in {ElapsedMs} ms.",
					tableRoot.name, urpForwardReason, allRenderers.Length, stopwatch.ElapsedMilliseconds);
				return new StaticMeshConsolidationResult(allRenderers.Length, 0, 0, 0, 0, 0, 0, 0, 0, allRenderers.Length, stopwatch.ElapsedMilliseconds, urpForwardReason);
			}

			var exclusions = BuildExclusionContext(tableRoot, options.AdditionalReferenceScannedTypeFullNames, cancellationToken);
			if (exclusions.AbortTableConsolidation) {
				stopwatch.Stop();
				var abortReason = exclusions.AbortReason ?? "exclusion-abort";
				Logger.Info(
					"StaticMeshConsolidator: skipped '{Table}' (reason={Reason}, total={Total}) in {ElapsedMs} ms.",
					tableRoot.name, abortReason, allRenderers.Length, stopwatch.ElapsedMilliseconds);
				return new StaticMeshConsolidationResult(allRenderers.Length, 0, 0, 0, 0, 0, 0, 0, 0, allRenderers.Length, stopwatch.ElapsedMilliseconds, abortReason);
			}

			var visibilityScopes = BuildVisibilityScopeLookup(tableRoot);
			var probeContext = ProbeSamplingContext.Capture();

			var eligibleRenderers = new List<CandidateRenderer>(allRenderers.Length);
			var buckets = new List<List<CandidateSubmesh>>();
			var bucketKeys = new List<BucketKey>();
			var bucketIndexByKey = new Dictionary<BucketKey, int>();
			var componentBuffer = new List<Component>(8);
			var sharedMaterialsBuffer = new List<Material>(4);

			var excludedNonReadable = 0;
			var excludedNonTriangle = 0;
			var excludedMaterialOrShader = 0;
			var excludedDynamicOrUnsafe = 0;
			var invCellSize = 1f / cellSize;

			for (var i = 0; i < allRenderers.Length; i++) {
				if ((i & 63) == 0) {
					cancellationToken.ThrowIfCancellationRequested();
				}

				var renderer = allRenderers[i];
				if (!renderer) {
					continue;
				}

				var status = TryClassifyRenderer(
					renderer,
					tableTransform,
					exclusions,
					visibilityScopes,
					in probeContext,
					invCellSize,
					maxVerticesPerChunk,
					maxSourceBoundsExtent,
					componentBuffer,
					sharedMaterialsBuffer,
					out var candidate);

				switch (status) {
					case ClassifyStatus.Eligible:
						eligibleRenderers.Add(candidate);
						for (var s = 0; s < candidate.Submeshes.Count; s++) {
							var submesh = candidate.Submeshes[s];
							if (!bucketIndexByKey.TryGetValue(submesh.Key, out var bucketIdx)) {
								bucketIdx = buckets.Count;
								bucketIndexByKey.Add(submesh.Key, bucketIdx);
								bucketKeys.Add(submesh.Key);
								buckets.Add(new List<CandidateSubmesh>());
							}
							buckets[bucketIdx].Add(submesh);
							candidate.BucketIndices.Add(bucketIdx);
						}
						break;
					case ClassifyStatus.NonReadable:
						excludedNonReadable++;
						break;
					case ClassifyStatus.NonTriangle:
						excludedNonTriangle++;
						break;
					case ClassifyStatus.MaterialOrShader:
						excludedMaterialOrShader++;
						break;
					default:
						excludedDynamicOrUnsafe++;
						break;
				}
			}

			if (eligibleRenderers.Count < 2) {
				stopwatch.Stop();
				const string fewEligibleReason = "fewer-than-2-eligible";
				Logger.Info(
					"StaticMeshConsolidator: 0 chunks for '{Table}' (reason={Reason}, eligible={Eligible}/{Total}, nonReadable={NonReadable}, " +
					"nonTri={NonTri}, materialSkip={MatSkip}, dynamicSkip={DynSkip}) in {ElapsedMs} ms.",
					tableRoot.name, fewEligibleReason, eligibleRenderers.Count, allRenderers.Length, excludedNonReadable,
					excludedNonTriangle, excludedMaterialOrShader, excludedDynamicOrUnsafe, stopwatch.ElapsedMilliseconds);
				return new StaticMeshConsolidationResult(
					allRenderers.Length,
					eligibleRenderers.Count,
					0,
					0,
					0,
					eligibleRenderers.Count,
					excludedNonReadable,
					excludedNonTriangle,
					excludedMaterialOrShader,
					excludedDynamicOrUnsafe,
					stopwatch.ElapsedMilliseconds,
					fewEligibleReason);
			}

			var plannedChunks = PlanChunksWithWholeRendererGuarantee(
				eligibleRenderers,
				buckets,
				bucketKeys,
				in probeContext,
				maxVerticesPerChunk,
				cancellationToken,
				out var committedRenderers,
				out var skippedSingletons);

			if (plannedChunks.Count == 0 || committedRenderers.Count == 0) {
				stopwatch.Stop();
				const string noChunksReason = "no-mergeable-chunks";
				Logger.Info(
					"StaticMeshConsolidator: 0 chunks for '{Table}' (reason={Reason}, eligible={Eligible}/{Total}, singletons={Singletons}, " +
					"nonReadable={NonReadable}, nonTri={NonTri}, materialSkip={MatSkip}, dynamicSkip={DynSkip}) in {ElapsedMs} ms.",
					tableRoot.name, noChunksReason, eligibleRenderers.Count, allRenderers.Length, skippedSingletons,
					excludedNonReadable, excludedNonTriangle, excludedMaterialOrShader, excludedDynamicOrUnsafe, stopwatch.ElapsedMilliseconds);
				return new StaticMeshConsolidationResult(
					allRenderers.Length,
					eligibleRenderers.Count,
					0,
					0,
					0,
					skippedSingletons,
					excludedNonReadable,
					excludedNonTriangle,
					excludedMaterialOrShader,
					excludedDynamicOrUnsafe,
					stopwatch.ElapsedMilliseconds,
					noChunksReason);
			}

			var ownedMeshes = new List<Mesh>(plannedChunks.Count);
			var ownedContainers = new List<GameObject>();
			var ownedChunkRenderers = new List<MeshRenderer>(plannedChunks.Count);
			var containerByScope = new Dictionary<Transform, Transform>();
			var disabledRenderers = new List<MeshRenderer>(committedRenderers.Count);
			var scratch = new MergeScratchBuffers();

			try {
				for (var c = 0; c < plannedChunks.Count; c++) {
					cancellationToken.ThrowIfCancellationRequested();

					var chunk = plannedChunks[c];
					var mergedMesh = BuildMergedMesh(chunk, c, options.MarkNoLongerReadable, ownedMeshes, scratch);
					if (!mergedMesh) {
						throw new InvalidOperationException($"Failed to build merged mesh chunk {c}.");
					}

					var container = GetOrCreateScopeContainer(chunk.Key.VisibilityScopeRoot, containerByScope, ownedContainers);
					var chunkRenderer = CreateChunkObject(container, chunk.Key, mergedMesh, c);
					ownedChunkRenderers.Add(chunkRenderer);
				}

				cancellationToken.ThrowIfCancellationRequested();

				// Acquire/create owner only at the final commit step so cancelled or failed builds
				// never leave a pending-destroy owner component that a synchronous retry could reuse.
				var owner = existingOwner != null ? existingOwner : tableRoot.AddComponent<StaticMeshConsolidationOwner>();

				for (var i = 0; i < committedRenderers.Count; i++) {
					var renderer = committedRenderers[i].Renderer;
					if (renderer && renderer.enabled) {
						renderer.enabled = false;
						disabledRenderers.Add(renderer);
					}
				}

				stopwatch.Stop();
				var result = new StaticMeshConsolidationResult(
					allRenderers.Length,
					eligibleRenderers.Count,
					disabledRenderers.Count,
					plannedChunks.Count,
					ownedMeshes.Count,
					skippedSingletons,
					excludedNonReadable,
					excludedNonTriangle,
					excludedMaterialOrShader,
					excludedDynamicOrUnsafe,
					stopwatch.ElapsedMilliseconds);

				owner.Register(ownedMeshes, ownedContainers, ownedChunkRenderers, disabledRenderers, result);

				Logger.Info(
					"StaticMeshConsolidator: consolidated {Consolidated}/{Total} renderers into {Chunks} chunks " +
					"(eligible={Eligible}, singletons={Singletons}, nonReadable={NonReadable}, nonTri={NonTri}, " +
					"materialSkip={MatSkip}, dynamicSkip={DynSkip}) in {ElapsedMs} ms.",
					result.ConsolidatedRenderers,
					result.TotalRenderersInspected,
					result.CreatedChunks,
					result.EligibleRenderers,
					result.SkippedSingletons,
					result.ExcludedNonReadable,
					result.ExcludedNonTriangle,
					result.ExcludedMaterialOrShader,
					result.ExcludedDynamicOrUnsafe,
					result.ElapsedMilliseconds);

				return result;
			} catch {
				for (var i = 0; i < ownedChunkRenderers.Count; i++) {
					if (ownedChunkRenderers[i]) {
						ownedChunkRenderers[i].enabled = false;
					}
				}
				for (var i = 0; i < ownedContainers.Count; i++) {
					var container = ownedContainers[i];
					if (!container) {
						continue;
					}
					if (container.activeSelf) {
						container.SetActive(false);
					}
					DestroyUnityObject(container);
				}
				for (var i = 0; i < disabledRenderers.Count; i++) {
					if (disabledRenderers[i]) {
						disabledRenderers[i].enabled = true;
					}
				}
				for (var i = 0; i < ownedMeshes.Count; i++) {
					if (ownedMeshes[i]) {
						DestroyUnityObject(ownedMeshes[i]);
					}
				}
				throw;
			}
		}

		/// <summary>
		/// Evaluates whether a material and its shader are proven safe for static mesh consolidation
		/// (opaque/cutout only, no object-space mapping/normals/displacement, no DisableBatching tag).
		/// </summary>
		public static bool IsMaterialSafeForConsolidation(Material material)
		{
			if (!material) {
				return false;
			}

			var shader = material.shader;
			if (!shader) {
				return false;
			}

			// Transparent / overlay materials depend on per-object back-to-front sorting.
			if (material.renderQueue > (int)RenderQueue.GeometryLast) {
				return false;
			}

			if (material.IsKeywordEnabled("_SURFACE_TYPE_TRANSPARENT")) {
				return false;
			}

			var renderType = material.GetTag("RenderType", false);
			if (string.Equals(renderType, "Transparent", StringComparison.OrdinalIgnoreCase)) {
				return false;
			}

			var disableBatching = material.GetTag("DisableBatching", false);
			if (string.Equals(disableBatching, "True", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(disableBatching, "LODFading", StringComparison.OrdinalIgnoreCase)) {
				return false;
			}

			var shaderName = shader.name;
			if (string.IsNullOrEmpty(shaderName) || !AllowedShaderNames.Contains(shaderName)) {
				return false;
			}

			if (shaderName is "HDRP/Lit" or "HDRP/Fabric" or "HDRP/Unlit") {
				if (HasFloatAtLeast(material, SurfaceTypeId, 0.5f)) {
					return false;
				}
				if (shaderName is "HDRP/Lit" or "HDRP/Fabric") {
					if (HasFloatAtLeast(material, NormalMapSpaceId, 0.5f)) {
						return false;
					}
					if (HasFloatAtLeast(material, ObjectSpaceUvMappingId, 0.5f)) {
						return false;
					}
					if (HasFloatAtLeast(material, ObjectSpaceUvMappingEmissiveId, 0.5f)) {
						return false;
					}
					if (HasFloatAtLeast(material, DisplacementModeId, 0.5f)) {
						return false;
					}
					if (material.IsKeywordEnabled("_NORMALMAP") && !material.IsKeywordEnabled("_NORMALMAP_TANGENT_SPACE")) {
						return false;
					}
					if (material.HasProperty(NormalMapOsId) && material.GetTexture(NormalMapOsId) != null
						&& !material.IsKeywordEnabled("_NORMALMAP_TANGENT_SPACE")) {
						return false;
					}
					if (material.HasProperty(BentNormalMapOsId) && material.GetTexture(BentNormalMapOsId) != null
						&& !material.IsKeywordEnabled("_NORMALMAP_TANGENT_SPACE")) {
						return false;
					}
				}
			} else if (shaderName is "Universal Render Pipeline/Lit"
				or "Universal Render Pipeline/Simple Lit"
				or "Universal Render Pipeline/Unlit"
				or "Hidden/VPE/URP/Lit Triplanar") {
				if (HasFloatAtLeast(material, SurfaceId, 0.5f)) {
					return false;
				}
			} else if (shaderName is "Shader Graphs/Metal" or "Shader Graphs/Rubber") {
				// These ShaderGraphs support an object-space triplanar mode when _VpeMakeTriplanar is on
				// and _VpeMakeTriplanarWorldSpace is off.
				if (HasFloatAtLeast(material, VpeMakeTriplanarId, 0.5f)
					&& !HasFloatAtLeast(material, VpeMakeTriplanarWorldSpaceId, 0.5f)) {
					return false;
				}
			}

			return true;
		}

		private static bool HasFloatAtLeast(Material material, int propertyId, float threshold)
		{
			return material.HasProperty(propertyId) && material.GetFloat(propertyId) >= threshold;
		}

		private static bool IsClassicUrpForwardPipeline()
		{
			// Classic URP Forward (e.g. Mobile_Renderer) enforces a strict per-object additional-light
			// cap (typically 4), including scene spotlights, studio lights added after load, and secondary
			// directional lights. Merging props can push a chunk over that per-object cap and drop lights.
			// HDRP and URP Deferred / Forward+ / Deferred+ do not have this per-object limit.
			var rpAsset = GraphicsSettings.currentRenderPipeline;
			if (rpAsset == null) {
				return false;
			}

			var rpType = rpAsset.GetType();
			if (!IsTypeOrBaseTypeFullName(rpType, "UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset")) {
				return false;
			}

			return IsUrpPipelineAssetClassicForwardOrUnresolved(rpAsset);
		}

		internal static bool IsUrpPipelineAssetClassicForwardOrUnresolved(object rpAsset)
		{
			if (rpAsset == null) {
				return true;
			}

			var rpType = rpAsset.GetType();
			try {
				var lightModeProp = rpType.GetProperty("additionalLightsRenderingMode", BindingFlags.Instance | BindingFlags.Public);
				var lightMode = lightModeProp?.GetValue(rpAsset)?.ToString();
				if (string.Equals(lightMode, "Disabled", StringComparison.Ordinal)) {
					return false;
				}

				// Check the default scriptable renderer.
				var rendererProp = rpType.GetProperty("scriptableRenderer", BindingFlags.Instance | BindingFlags.Public);
				var defaultRenderer = rendererProp?.GetValue(rpAsset);
				if (IsRendererClassicForwardOrUnresolved(defaultRenderer)) {
					return true;
				}

				// Also check every additional renderer configured on the URP asset (which any camera's
				// UniversalAdditionalCameraData can select via renderer index). Fail closed if the
				// renderer data list or GetRenderer(int) is unavailable, or if any configured slot does not
				// resolve to an allowed live renderingModeActual (Deferred / ForwardPlus / DeferredPlus).
				var rendererDataField = FindInstanceField(rpType, "m_RendererDataList");
				if (rendererDataField?.GetValue(rpAsset) is not IList rendererDataList) {
					return true;
				}

				var getRendererMethod = rpType.GetMethod(
					"GetRenderer",
					BindingFlags.Instance | BindingFlags.Public,
					null,
					new[] { typeof(int) },
					null);
				if (getRendererMethod == null) {
					return true;
				}

				for (var i = 0; i < rendererDataList.Count; i++) {
					var data = rendererDataList[i];
					if (data == null) {
						continue;
					}

					var slotRenderer = getRendererMethod.Invoke(rpAsset, new object[] { i });
					if (IsRendererClassicForwardOrUnresolved(slotRenderer)) {
						return true;
					}
				}

				var rendererListField = FindInstanceField(rpType, "m_Renderers");
				if (rendererListField?.GetValue(rpAsset) is IList renderers) {
					for (var i = 0; i < renderers.Count; i++) {
						var r = renderers[i];
						if (r != null && IsRendererClassicForwardOrUnresolved(r)) {
							return true;
						}
					}
				}

				return false;
			} catch {
				// Fail closed on URP if the active renderer mode cannot be determined.
				return true;
			}
		}

		private static bool IsTypeOrBaseTypeFullName(Type type, string fullName)
		{
			for (var t = type; t != null; t = t.BaseType) {
				if (t.FullName == fullName) {
					return true;
				}
			}
			return false;
		}

		private static FieldInfo FindInstanceField(Type type, string fieldName)
		{
			for (var t = type; t != null; t = t.BaseType) {
				var field = t.GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly);
				if (field != null) {
					return field;
				}
			}
			return null;
		}

		private static bool IsRendererClassicForwardOrUnresolved(object scriptableRenderer)
		{
			if (scriptableRenderer == null) {
				return true;
			}

			var modeProp = scriptableRenderer.GetType().GetProperty(
				"renderingModeActual",
				BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
			if (modeProp == null) {
				return true;
			}

			var renderingMode = modeProp.GetValue(scriptableRenderer)?.ToString();
			return !string.Equals(renderingMode, "Deferred", StringComparison.Ordinal)
				&& !string.Equals(renderingMode, "ForwardPlus", StringComparison.Ordinal)
				&& !string.Equals(renderingMode, "DeferredPlus", StringComparison.Ordinal);
		}

		private static bool HasWholeTableDynamicBlocker(GameObject tableRoot, out string reason)
		{
#if UNITY_EDITOR
			if (tableRoot.GetComponentInChildren<PhysicsRenderMaskComponent>(true) != null) {
				reason = "physics-render-mask";
				return true;
			}
#endif

			var rootComponents = tableRoot.GetComponents<Component>();
			for (var i = 0; i < rootComponents.Length; i++) {
				var comp = rootComponents[i];
				if (comp == null) {
					reason = "root-missing-script";
					return true;
				}

				if (comp is Animator or Animation or Rigidbody or ArticulationBody
					or EventRotateComponent or EventTransformComponent or MotionTransformComponent) {
					reason = $"root-dynamic-component:{comp.GetType().FullName}";
					return true;
				}

				if (comp is IKinematicTransformComponent kinematic && kinematic.IsKinematic) {
					reason = $"root-kinematic-component:{comp.GetType().FullName}";
					return true;
				}

				var type = comp.GetType();
#pragma warning disable CS0618
				if (DerivesFromGeneric(type, typeof(AnimationComponent<>))
					|| DerivesFromGeneric(type, typeof(AnimationComponentLegacy<,>))) {
					reason = $"root-animation-component:{type.FullName}";
					return true;
				}
#pragma warning restore CS0618

				if (IsTableAbortingComponentTypeName(type.FullName)) {
					reason = $"root-aborting-component:{type.FullName}";
					return true;
				}
			}

			reason = null;
			return false;
		}

		private static bool IsTableAbortingComponentTypeName(string fullName)
		{
			return fullName is "UnityEngine.Playables.PlayableDirector"
				or "Unity.VisualScripting.ScriptMachine"
				or "Unity.VisualScripting.StateMachine";
		}

		private static ExclusionContext BuildExclusionContext(
			GameObject tableRoot,
			HashSet<string> additionalReferenceScannedTypes,
			CancellationToken cancellationToken)
		{
			var ctx = new ExclusionContext();
			var tableTransform = tableRoot.transform;
			var allComponents = tableRoot.GetComponentsInChildren<Component>(true);

			var playfields = new List<PlayfieldComponent>(1);
			var hasInserts = false;

			for (var i = 0; i < allComponents.Length; i++) {
				if ((i & 255) == 0) {
					cancellationToken.ThrowIfCancellationRequested();
				}

				var comp = allComponents[i];
				if (comp == null) {
					// A missing script anywhere in the table cannot be proven not to mutate renderers.
					ctx.AbortTableConsolidation = true;
					ctx.AbortReason = "missing-script";
					return ctx;
				}

				var type = comp.GetType();
				var fullName = type.FullName;

				// Descendant Timelines or Visual Scripting machines can resolve and mutate any target at runtime.
				if (IsTableAbortingComponentTypeName(fullName)) {
					ctx.AbortTableConsolidation = true;
					ctx.AbortReason = $"table-aborting-component:{fullName}";
					return ctx;
				}

				// Run exact-type audit & opt-in reference scan FIRST for every MonoBehaviour so no subclass
				// of a specialized VPE component (e.g. CabinetScreenComponent, PlayfieldComponent) can bypass it.
				if (comp is MonoBehaviour behaviour && !IsAuditedSafeTableMonoBehaviour(type)) {
					if (behaviour is IStaticBatchSafeComponent
						|| IsAuditedReferenceScannedExternalMonoBehaviour(type, additionalReferenceScannedTypes)) {
						ScanExternalReferences(behaviour, tableTransform, ctx);
						if (ctx.AbortTableConsolidation) {
							ctx.AbortReason ??= $"reference-scan-abort:{fullName}";
							return ctx;
						}
					} else {
						ctx.AbortTableConsolidation = true;
						ctx.AbortReason = $"unrecognized-component:{fullName}";
						return ctx;
					}
				}

				if (comp is LODGroup lodGroup) {
					var lods = lodGroup.GetLODs();
					for (var l = 0; l < lods.Length; l++) {
						var lodRenderers = lods[l].renderers;
						if (lodRenderers == null) {
							continue;
						}
						for (var r = 0; r < lodRenderers.Length; r++) {
							if (lodRenderers[r] != null) {
								ctx.ExcludedRenderers.Add(lodRenderers[r]);
							}
						}
					}
					continue;
				}

				if (comp is PlayfieldComponent pf) {
					playfields.Add(pf);
					ctx.ExcludedRendererGameObjects.Add(pf.gameObject);
					continue;
				}

				if (comp is PlayfieldMeshComponent pmc) {
					ctx.ExcludedRendererGameObjects.Add(pmc.gameObject);
					continue;
				}

				if (comp is IKinematicTransformComponent kinematic && kinematic.IsKinematic) {
					ctx.ExcludedSubtrees.Add(comp.transform);
					if (comp is ICollidableComponent) {
						var mainRenderable = comp.GetComponentInParent<IMainRenderableComponent>();
						if (mainRenderable is Component mainComp && mainComp.transform != tableTransform) {
							ctx.ExcludedSubtrees.Add(mainComp.transform);
						}
					}
				}

				switch (comp) {
					case CabinetScreenComponent screen:
						if (screen.TargetRenderer != null) {
							ctx.ExcludedRenderers.Add(screen.TargetRenderer);
						}
						if (screen.HideRoot != null) {
							ctx.ExcludedSubtrees.Add(screen.HideRoot.transform);
						}
						break;

					case TurntableComponent turntable:
						if (turntable.RotationTarget != null) {
							ctx.ExcludedSubtrees.Add(turntable.RotationTarget);
						}
						break;

					case PlungerComponent plunger:
						if (plunger.Knob != null) {
							ctx.ExcludedSubtrees.Add(plunger.Knob);
						}
						break;

					case SlingshotComponent slingshot:
						if (slingshot.CoilArm != null) {
							ctx.ExcludedSubtrees.Add(slingshot.CoilArm.transform);
						}
						if (slingshot.RubberOn != null) {
							ctx.ExcludedSubtrees.Add(slingshot.RubberOn.transform);
						}
						if (slingshot.RubberOff != null) {
							ctx.ExcludedSubtrees.Add(slingshot.RubberOff.transform);
						}
						break;

					case InsertComponent insert:
						hasInserts = true;
						if (insert.CoverPlayfield != null) {
							ctx.ExcludedRenderers.Add(insert.CoverPlayfield);
						}
						break;

					case TroughComponent trough:
						if (trough.Ball != null) {
							ctx.ExcludedSubtrees.Add(trough.Ball.transform);
						}
						if (trough.BallPrefabs != null) {
							for (var p = 0; p < trough.BallPrefabs.Length; p++) {
								if (trough.BallPrefabs[p] != null) {
									ctx.ExcludedSubtrees.Add(trough.BallPrefabs[p].transform);
								}
							}
						}
						break;
				}
			}

			// Protect every playfield's board renderer so InsertComponent.FindCoverPlayfield()
			// and PlayerLighting.SetTable() continue to find the active original renderer.
			for (var i = 0; i < playfields.Count; i++) {
				ProtectPlayfieldBoardRenderer(playfields[i], hasInserts, ctx);
			}

			return ctx;
		}

		internal static bool IsAuditedSafeExternalMonoBehaviourFullName(string fullName)
		{
			return !string.IsNullOrEmpty(fullName) && AuditedExternalSafeMonoBehaviourFullNames.Contains(fullName);
		}

		internal static bool IsAuditedReferenceScannedExternalMonoBehaviourFullName(string fullName)
		{
			return !string.IsNullOrEmpty(fullName) && AuditedExternalReferenceScannedMonoBehaviourFullNames.Contains(fullName);
		}

		private static bool IsAuditedSafeTableMonoBehaviour(Type type)
		{
			if (AuditedBuiltInSafeTableMonoBehaviours.Contains(type)) {
				return true;
			}
			return IsAuditedSafeExternalMonoBehaviourFullName(type.FullName);
		}

		private static bool IsAuditedReferenceScannedExternalMonoBehaviour(Type type, HashSet<string> additionalTypes)
		{
			var fullName = type.FullName;
			if (string.IsNullOrEmpty(fullName)) {
				return false;
			}
			return AuditedExternalReferenceScannedMonoBehaviourFullNames.Contains(fullName)
				|| (additionalTypes != null && additionalTypes.Contains(fullName));
		}

		private static void ProtectPlayfieldBoardRenderer(PlayfieldComponent playfield, bool hasInserts, ExclusionContext ctx)
		{
			var directRenderer = playfield.GetComponent<MeshRenderer>();
			if (directRenderer != null) {
				ctx.ExcludedRenderers.Add(directRenderer);
			} else {
				// PlayerLighting.SetTable() queries playfield.GetComponentInChildren<Renderer>() (active).
				var firstActiveChild = playfield.GetComponentInChildren<Renderer>(false);
				if (firstActiveChild != null) {
					ctx.ExcludedRenderers.Add(firstActiveChild);
				}
			}

			var playfieldMeshComp = playfield.GetComponentInChildren<PlayfieldMeshComponent>(true);
			if (playfieldMeshComp != null && playfieldMeshComp.TryGetComponent<MeshRenderer>(out var proceduralRenderer)) {
				ctx.ExcludedRenderers.Add(proceduralRenderer);
				// Only skip the fallback board scan if this procedural renderer actually qualifies as
				// an InsertComponent cover source; otherwise FindCoverPlayfield() falls through!
				if (IsInsertCoverSource(proceduralRenderer)) {
					return;
				}
			}

			if (!hasInserts) {
				return;
			}

			// Mirror InsertComponent.FindCoverPlayfield() for BOTH packaged inserts (largest active
			// cover source by world XZ area) and non-packaged inserts (also requiring readable mesh
			// with valid InsertCoverUv mapping).
			MeshRenderer largestPackagedSource = null;
			var largestPackagedArea = 0f;
			MeshRenderer largestUnpackagedSource = null;
			var largestUnpackagedArea = 0f;

			foreach (var candidate in playfield.GetComponentsInChildren<MeshRenderer>(true)) {
				if (!IsInsertCoverSource(candidate) || candidate.GetComponentInParent<InsertComponent>() != null) {
					continue;
				}
				var size = candidate.bounds.size;
				var area = size.x * size.z;
				if (area > largestPackagedArea) {
					largestPackagedArea = area;
					largestPackagedSource = candidate;
				}
				if (area > largestUnpackagedArea
					&& candidate.TryGetComponent<MeshFilter>(out var filter)
					&& filter.sharedMesh != null
					&& filter.sharedMesh.isReadable
					&& InsertCoverUv.TryCreate(filter.sharedMesh, out _)) {
					largestUnpackagedArea = area;
					largestUnpackagedSource = candidate;
				}
			}

			if (largestPackagedSource != null) {
				ctx.ExcludedRenderers.Add(largestPackagedSource);
			}
			if (largestUnpackagedSource != null) {
				ctx.ExcludedRenderers.Add(largestUnpackagedSource);
			}
		}

		private static bool IsInsertCoverSource(MeshRenderer renderer)
		{
			if (!renderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy) {
				return false;
			}
			var material = renderer.sharedMaterial;
			return material != null && material.HasProperty(NormalMapId) && material.GetTexture(NormalMapId) != null;
		}

		private static void ScanExternalReferences(MonoBehaviour behaviour, Transform tableTransform, ExclusionContext ctx)
		{
			var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
			ScanObjectGraph(behaviour, tableTransform, ctx, visited, 0);
		}

		private static void ScanObjectGraph(
			object instance,
			Transform tableTransform,
			ExclusionContext ctx,
			HashSet<object> visited,
			int depth)
		{
			if (instance == null || ctx.AbortTableConsolidation) {
				return;
			}
			if (depth > MaxReferenceScanDepth) {
				// Fail closed if an opted-in script's serialized object graph exceeds the scan depth limit.
				ctx.AbortTableConsolidation = true;
				return;
			}

			var type = instance.GetType();
			if (!type.IsValueType && !visited.Add(instance)) {
				return;
			}

			ScanDeclaredFields(instance, type, tableTransform, ctx, visited, depth);
		}

		private static void ScanDeclaredFields(
			object instance,
			Type type,
			Transform tableTransform,
			ExclusionContext ctx,
			HashSet<object> visited,
			int depth)
		{
			var fields = GetReflectedSerializedFields(type);
			for (var i = 0; i < fields.Length; i++) {
				object value;
				try {
					value = fields[i].GetValue(instance);
				} catch {
					continue;
				}

				if (value == null) {
					continue;
				}

				InspectFieldValue(value, tableTransform, ctx, visited, depth + 1);
				if (ctx.AbortTableConsolidation) {
					return;
				}
			}
		}

		private static void InspectFieldValue(
			object value,
			Transform tableTransform,
			ExclusionContext ctx,
			HashSet<object> visited,
			int depth)
		{
			if (value == null || ctx.AbortTableConsolidation) {
				return;
			}

			if (value is Object unityObj) {
				RecordReferencedObject(unityObj, tableTransform, ctx, visited, depth);
				return;
			}

			if (value is UnityEventBase unityEvent) {
				// Populated Inspector-wired UnityEvents can invoke GameObject.SetActive or mutate targets/arguments.
				if (unityEvent.GetPersistentEventCount() > 0) {
					ctx.AbortTableConsolidation = true;
				}
				return;
			}

			var valueType = value.GetType();
			if (valueType.IsGenericType) {
				var genericDef = valueType.GetGenericTypeDefinition();
				if (genericDef == typeof(ExposedReference<>) || genericDef == typeof(LazyLoadReference<>)) {
					// ExposedReference<T> and LazyLoadReference<T> resolve opaque/indirect UnityEngine.Object targets.
					ctx.AbortTableConsolidation = true;
					return;
				}
			}

			if (depth > MaxReferenceScanDepth) {
				ctx.AbortTableConsolidation = true;
				return;
			}

			if (value is IList list) {
				if (!visited.Add(list)) {
					return;
				}
				for (var j = 0; j < list.Count; j++) {
					InspectFieldValue(list[j], tableTransform, ctx, visited, depth + 1);
					if (ctx.AbortTableConsolidation) {
						return;
					}
				}
				if (!valueType.IsArray && valueType.Assembly != typeof(object).Assembly) {
					ScanDeclaredFields(value, valueType, tableTransform, ctx, visited, depth);
				}
				return;
			}

			if (value is IDictionary dict) {
				if (!visited.Add(dict)) {
					return;
				}
				foreach (DictionaryEntry entry in dict) {
					InspectFieldValue(entry.Key, tableTransform, ctx, visited, depth + 1);
					if (ctx.AbortTableConsolidation) {
						return;
					}
					InspectFieldValue(entry.Value, tableTransform, ctx, visited, depth + 1);
					if (ctx.AbortTableConsolidation) {
						return;
					}
				}
				if (valueType.Assembly != typeof(object).Assembly) {
					ScanDeclaredFields(value, valueType, tableTransform, ctx, visited, depth);
				}
				return;
			}

			if (valueType.IsPrimitive || valueType.IsEnum || valueType == typeof(string) || valueType == typeof(decimal)) {
				return;
			}
			if (SafeLeafValueTypes.Contains(valueType)
				|| (valueType.IsValueType && valueType.Assembly == typeof(float3).Assembly)) {
				return;
			}

			ScanObjectGraph(value, tableTransform, ctx, visited, depth);
		}

		private static void RecordReferencedObject(
			Object unityObj,
			Transform tableTransform,
			ExclusionContext ctx,
			HashSet<object> visited,
			int depth)
		{
			if (!unityObj) {
				return;
			}

			if (unityObj is Component rootCheckComp
				&& rootCheckComp is not (Player or PhysicsEngine or IGamelogicEngine)
				&& rootCheckComp.transform == tableTransform) {
				ctx.AbortTableConsolidation = true;
				return;
			}

			switch (unityObj) {
				case SkinnedMeshRenderer skinnedRenderer:
					if (skinnedRenderer.sharedMesh != null) {
						ctx.ExcludedMeshes.Add(skinnedRenderer.sharedMesh);
					}
					if (skinnedRenderer.transform.IsChildOf(tableTransform)) {
						ctx.ExcludedRenderers.Add(skinnedRenderer);
						ctx.ExcludedSubtrees.Add(skinnedRenderer.transform);
					}
					break;

				case Renderer renderer:
					if (renderer.transform.IsChildOf(tableTransform)) {
						ctx.ExcludedRenderers.Add(renderer);
						ctx.ExcludedSubtrees.Add(renderer.transform);
					}
					break;

				case MeshFilter meshFilter:
					var sharedMesh = meshFilter.sharedMesh;
					if (sharedMesh != null) {
						ctx.ExcludedMeshes.Add(sharedMesh);
					}
					if (meshFilter.transform.IsChildOf(tableTransform)) {
						ctx.ExcludedRendererGameObjects.Add(meshFilter.gameObject);
						ctx.ExcludedSubtrees.Add(meshFilter.transform);
					}
					break;

				case MeshCollider meshCollider:
					var colliderMesh = meshCollider.sharedMesh;
					if (colliderMesh != null) {
						ctx.ExcludedMeshes.Add(colliderMesh);
					}
					if (meshCollider.transform.IsChildOf(tableTransform)) {
						ctx.ExcludedSubtrees.Add(meshCollider.transform);
					}
					break;

				case GameObject go:
					if (go.transform == tableTransform) {
						// Direct GameObject reference to the table root could toggle or traverse arbitrary children.
						ctx.AbortTableConsolidation = true;
					} else if (go.transform.IsChildOf(tableTransform)) {
						ctx.ExcludedSubtrees.Add(go.transform);
					}
					break;

				case Transform tr:
					if (tr == tableTransform) {
						ctx.AbortTableConsolidation = true;
					} else if (tr.IsChildOf(tableTransform)) {
						ctx.ExcludedSubtrees.Add(tr);
					}
					break;

				case Mesh mesh:
					ctx.ExcludedMeshes.Add(mesh);
					break;

				case Material material:
					ctx.ExcludedMaterials.Add(material);
					break;

				case ScriptableObject scriptableObject:
					ScanObjectGraph(scriptableObject, tableTransform, ctx, visited, depth);
					break;

				case Component comp:
					// Engine services do not represent visual subtrees; all other component references
					// (including PlayfieldComponent/TableComponent) protect their subtree or abort.
					if (comp is Player or PhysicsEngine or IGamelogicEngine) {
						return;
					}
					if (comp.transform.IsChildOf(tableTransform)) {
						ctx.ExcludedSubtrees.Add(comp.transform);
					}
					break;
			}
		}

		private static FieldInfo[] GetReflectedSerializedFields(Type type)
		{
			if (ReflectedSerializedFieldsCache.TryGetValue(type, out var cached)) {
				return cached;
			}

			var result = new List<FieldInfo>();
			for (var t = type;
				t != null && t != typeof(MonoBehaviour) && t != typeof(Behaviour) && t != typeof(Component) && t != typeof(ScriptableObject) && t != typeof(Object) && t != typeof(object);
				t = t.BaseType) {
				var fields = t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
				for (var i = 0; i < fields.Length; i++) {
					var field = fields[i];
					if (field.IsDefined(typeof(NonSerializedAttribute), false)) {
						continue;
					}
					if (!field.IsPublic
						&& !field.IsDefined(typeof(SerializeField), false)
						&& !field.IsDefined(typeof(SerializeReference), false)) {
						continue;
					}
					var ft = field.FieldType;
					if (ft.IsPrimitive || ft.IsEnum || ft == typeof(string) || ft == typeof(decimal)) {
						continue;
					}
					result.Add(field);
				}
			}

			var array = result.ToArray();
			ReflectedSerializedFieldsCache[type] = array;
			return array;
		}

		private static VisibilityScopeLookup BuildVisibilityScopeLookup(GameObject tableRoot)
		{
			var scopes = new HashSet<Transform>();
			var tableTransform = tableRoot.transform;
			var playfield = tableRoot.GetComponentInChildren<PlayfieldComponent>(true);
			var playfieldTransform = playfield != null ? playfield.transform : null;

			var cabinets = tableRoot.GetComponentsInChildren<CabinetComponent>(true);
			for (var i = 0; i < cabinets.Length; i++) {
				if (cabinets[i] && cabinets[i].transform != tableTransform) {
					scopes.Add(cabinets[i].transform);
				}
			}
			if (cabinets.Length == 0) {
				var legacyCabinet = tableTransform.Find("Cabinet");
				if (legacyCabinet != null && (playfieldTransform == null || !playfieldTransform.IsChildOf(legacyCabinet))) {
					scopes.Add(legacyCabinet);
				}
			}

			var backboxes = tableRoot.GetComponentsInChildren<BackboxComponent>(true);
			for (var i = 0; i < backboxes.Length; i++) {
				if (backboxes[i] && backboxes[i].transform != tableTransform) {
					scopes.Add(backboxes[i].transform);
				}
			}
			if (backboxes.Length == 0) {
				var legacyBackbox = tableTransform.Find("Backbox");
				if (legacyBackbox != null && (playfieldTransform == null || !playfieldTransform.IsChildOf(legacyBackbox))) {
					scopes.Add(legacyBackbox);
				}
			}

			return new VisibilityScopeLookup(tableTransform, scopes);
		}

		private static ClassifyStatus TryClassifyRenderer(
			MeshRenderer renderer,
			Transform tableTransform,
			ExclusionContext exclusions,
			VisibilityScopeLookup visibilityScopes,
			in ProbeSamplingContext probeContext,
			float invCellSize,
			int maxVerticesPerChunk,
			float maxSourceBoundsExtent,
			List<Component> componentBuffer,
			List<Material> sharedMaterialsBuffer,
			out CandidateRenderer candidate)
		{
			candidate = null;

			if (!renderer.enabled || renderer.forceRenderingOff || !renderer.gameObject.activeInHierarchy) {
				return ClassifyStatus.DynamicOrUnsafe;
			}

			if (renderer.isPartOfStaticBatch || renderer.HasPropertyBlock()) {
				return ClassifyStatus.DynamicOrUnsafe;
			}

			if (renderer.additionalVertexStreams != null) {
				return ClassifyStatus.DynamicOrUnsafe;
			}

#if !UNITY_6000_7_OR_NEWER
			if (renderer.enlightenVertexStream != null) {
				return ClassifyStatus.DynamicOrUnsafe;
			}
			if (renderer.lightmapIndex >= 0 || renderer.realtimeLightmapIndex >= 0) {
				return ClassifyStatus.DynamicOrUnsafe;
			}
#else
			if (renderer.lightmapIndex >= 0) {
				return ClassifyStatus.DynamicOrUnsafe;
			}
#endif

			if (exclusions.ExcludedRenderers.Contains(renderer)
				|| exclusions.ExcludedRendererGameObjects.Contains(renderer.gameObject)) {
				return ClassifyStatus.DynamicOrUnsafe;
			}

			// Verify strict component whitelist on self and every ancestor below tableRoot.
			var current = renderer.transform;
			var isLeaf = true;
			while (current != null && current != tableTransform) {
				if (!current.gameObject.activeSelf) {
					return ClassifyStatus.DynamicOrUnsafe;
				}
				if (exclusions.ExcludedSubtrees.Contains(current)) {
					return ClassifyStatus.DynamicOrUnsafe;
				}

				componentBuffer.Clear();
				current.GetComponents(componentBuffer);
				var allowedSet = isLeaf ? AllowedLeafComponentTypes : AllowedAncestorComponentTypes;

				for (var c = 0; c < componentBuffer.Count; c++) {
					var comp = componentBuffer[c];
					if (comp == null) {
						return ClassifyStatus.DynamicOrUnsafe;
					}

					var compType = comp.GetType();
					if (!allowedSet.Contains(compType)) {
						return ClassifyStatus.DynamicOrUnsafe;
					}

					if (comp is IKinematicTransformComponent kinematic && kinematic.IsKinematic) {
						return ClassifyStatus.DynamicOrUnsafe;
					}
				}

				isLeaf = false;
				current = current.parent;
			}

			if (current != tableTransform) {
				return ClassifyStatus.DynamicOrUnsafe;
			}

			if (!renderer.TryGetComponent<MeshFilter>(out var meshFilter) || !meshFilter.sharedMesh) {
				return ClassifyStatus.DynamicOrUnsafe;
			}

			var mesh = meshFilter.sharedMesh;
			if (exclusions.ExcludedMeshes.Contains(mesh)) {
				return ClassifyStatus.DynamicOrUnsafe;
			}
			if (!mesh.isReadable) {
				return ClassifyStatus.NonReadable;
			}

			if (mesh.vertexCount <= 0 || mesh.subMeshCount <= 0) {
				return ClassifyStatus.DynamicOrUnsafe;
			}

			// Preserve both localBounds overrides and world-space Renderer.bounds overrides.
			var meshBounds = mesh.bounds;
			var rendererLocalBounds = renderer.localBounds;
			if ((rendererLocalBounds.center - meshBounds.center).sqrMagnitude > BoundsOverrideEpsilonSq
				|| (rendererLocalBounds.size - meshBounds.size).sqrMagnitude > BoundsOverrideEpsilonSq) {
				return ClassifyStatus.DynamicOrUnsafe;
			}

			var localToWorld = (float4x4)renderer.transform.localToWorldMatrix;
			var expectedWorldBounds = TransformBounds(in meshBounds, in localToWorld);
			var worldBounds = renderer.bounds;
			if ((worldBounds.center - expectedWorldBounds.center).sqrMagnitude > BoundsOverrideEpsilonSq
				|| (worldBounds.size - expectedWorldBounds.size).sqrMagnitude > BoundsOverrideEpsilonSq) {
				return ClassifyStatus.DynamicOrUnsafe;
			}

			// Skip oversized individual parts so they do not bloat a spatial cell's culling AABB.
			if (maxSourceBoundsExtent > 0f && math.cmax((float3)worldBounds.size) > maxSourceBoundsExtent) {
				return ClassifyStatus.DynamicOrUnsafe;
			}

			// Probe sampling safety: do not merge across differing probe volumes or baked light probes
			// when probeAnchor is null (which samples at each renderer's individual bounds center).
			if (!probeContext.TryResolveProbeSignature(renderer, in worldBounds, out var reflectionProbeSignature)) {
				return ClassifyStatus.DynamicOrUnsafe;
			}

			// Exact vertex layout signature: never synthesize missing normals/tangents or drop 1D UVs.
			if (!VertexLayoutSignature.TryCapture(mesh, out var vertexLayout)) {
				return ClassifyStatus.DynamicOrUnsafe;
			}

			sharedMaterialsBuffer.Clear();
			renderer.GetSharedMaterials(sharedMaterialsBuffer);
			// Unity draws excess material slots as extra passes over the last submesh.
			// Require an exact 1:1 submesh-to-material mapping so no overlay pass is ever dropped.
			if (sharedMaterialsBuffer.Count != mesh.subMeshCount) {
				return ClassifyStatus.MaterialOrShader;
			}

			var scopeRoot = visibilityScopes.Resolve(renderer.transform);
			var localToScope = math.mul((float4x4)scopeRoot.worldToLocalMatrix, localToWorld);
			var linear = new float3x3(localToScope.c0.xyz, localToScope.c1.xyz, localToScope.c2.xyz);
			var det = math.determinant(linear);
			if (!math.isfinite(det) || math.abs(det) < MinDeterminant) {
				return ClassifyStatus.DynamicOrUnsafe;
			}

			var normalMatrix = math.transpose(math.inverse(linear));
			if (!IsFinite(normalMatrix)) {
				return ClassifyStatus.DynamicOrUnsafe;
			}

			var flipWinding = det < 0f;
			var centerInScope = math.transform(localToScope, (float3)meshBounds.center);
			if (!math.all(math.isfinite(centerInScope))) {
				return ClassifyStatus.DynamicOrUnsafe;
			}

			var cell = (int3)math.floor(centerInScope * invCellSize);
			var scopeBounds = TransformBounds(in meshBounds, in localToScope);
			var rendererState = RendererStateSnapshot.Capture(renderer, reflectionProbeSignature);
			var subMeshCount = mesh.subMeshCount;
			var submeshes = new List<CandidateSubmesh>(subMeshCount);
			var candidateRenderer = new CandidateRenderer(renderer, mesh, localToScope, linear, normalMatrix, flipWinding, scopeBounds, vertexLayout, submeshes);

			for (var s = 0; s < subMeshCount; s++) {
				var descriptor = mesh.GetSubMesh(s);
				if (descriptor.indexCount <= 0) {
					continue;
				}
				if (descriptor.topology != MeshTopology.Triangles || descriptor.indexCount % 3 != 0) {
					return ClassifyStatus.NonTriangle;
				}

				var material = sharedMaterialsBuffer[s];
				if (exclusions.ExcludedMaterials.Contains(material)) {
					return ClassifyStatus.DynamicOrUnsafe;
				}
				if (!IsMaterialSafeForConsolidation(material)) {
					return ClassifyStatus.MaterialOrShader;
				}

				var submeshVertexCount = subMeshCount == 1
					? mesh.vertexCount
					: CountSubmeshVertices(mesh, s);
				if (submeshVertexCount <= 0 || submeshVertexCount > maxVerticesPerChunk) {
					return ClassifyStatus.DynamicOrUnsafe;
				}

				var key = new BucketKey(scopeRoot, material, rendererState, vertexLayout, cell);
				submeshes.Add(new CandidateSubmesh(candidateRenderer, s, submeshVertexCount, key));
			}

			if (submeshes.Count == 0) {
				return ClassifyStatus.DynamicOrUnsafe;
			}

			candidate = candidateRenderer;
			return ClassifyStatus.Eligible;
		}

		private static Bounds TransformBounds(in Bounds localBounds, in float4x4 localToWorld)
		{
			var center = (float3)localBounds.center;
			var extents = (float3)localBounds.extents;
			var worldCenter = math.transform(localToWorld, center);
			var worldExtents =
				math.abs(localToWorld.c0.xyz) * extents.x
				+ math.abs(localToWorld.c1.xyz) * extents.y
				+ math.abs(localToWorld.c2.xyz) * extents.z;
			return new Bounds(worldCenter, worldExtents * 2f);
		}

		private static int CountSubmeshVertices(Mesh mesh, int submeshIndex)
		{
			var indices = mesh.GetIndices(submeshIndex, applyBaseVertex: true);
			if (indices == null || indices.Length == 0) {
				return 0;
			}

			var vertexCount = mesh.vertexCount;
			var seen = new HashSet<int>();
			for (var i = 0; i < indices.Length; i++) {
				var idx = indices[i];
				if (idx < 0 || idx >= vertexCount) {
					return -1;
				}
				seen.Add(idx);
			}
			return seen.Count;
		}

		private static List<PlannedChunk> PlanChunksWithWholeRendererGuarantee(
			List<CandidateRenderer> eligibleRenderers,
			List<List<CandidateSubmesh>> buckets,
			List<BucketKey> bucketKeys,
			in ProbeSamplingContext probeContext,
			int maxVerticesPerChunk,
			CancellationToken cancellationToken,
			out List<CandidateRenderer> committedRenderers,
			out int skippedSingletons)
		{
			var activeRenderers = new HashSet<CandidateRenderer>(eligibleRenderers);
			var bucketCount = buckets.Count;
			var activeCounts = new int[bucketCount];
			var singletonQueue = new Queue<int>();

			for (var b = 0; b < bucketCount; b++) {
				activeCounts[b] = buckets[b].Count;
				if (activeCounts[b] == 1) {
					singletonQueue.Enqueue(b);
				}
			}

			// Phase 1: Strictly O(total submeshes) cardinality cascade.
			DrainSingletonCascade(buckets, activeRenderers, activeCounts, singletonQueue, cancellationToken);

			// Phase 2: Single-pass O(total submeshes) chunk packing per bucket.
			// Track each chunk's live member count so later evictions shrink chunks in O(1) without
			// ever rescanning whole buckets (eliminating quadratic worst cases on multi-material chains).
			var allChunks = new List<MutableChunk>();
			var evictQueue = new Queue<CandidateRenderer>();

			for (var b = 0; b < bucketCount; b++) {
				cancellationToken.ThrowIfCancellationRequested();
				if (activeCounts[b] < 2) {
					continue;
				}

				var entries = buckets[b];
				var key = bucketKeys[b];
				var checkChunkProbeBounds = probeContext.NeedsChunkBoundsCheck(key.RendererState);
				var scopeToWorld = checkChunkProbeBounds ? (float4x4)key.VisibilityScopeRoot.localToWorldMatrix : float4x4.identity;

				List<CandidateSubmesh> currentChunk = null;
				var currentVerts = 0;
				var currentScopeBounds = default(Bounds);

				for (var i = 0; i < entries.Count; i++) {
					var entry = entries[i];
					if (!activeRenderers.Contains(entry.Owner)) {
						continue;
					}

					var wouldExceedVerts = currentChunk != null && currentVerts + entry.VertexCount > maxVerticesPerChunk;
					var wouldViolateProbes = false;
					if (!wouldExceedVerts && currentChunk != null && checkChunkProbeBounds) {
						var candidateScopeBounds = currentScopeBounds;
						candidateScopeBounds.Encapsulate(entry.Owner.ScopeBounds);
						// Conservative match to Unity's Renderer.bounds = TransformBounds(mesh.bounds, scopeToWorld).
						var chunkWorldBounds = TransformBounds(in candidateScopeBounds, in scopeToWorld);
						wouldViolateProbes = !probeContext.ChunkMatchesProbeSignature(in chunkWorldBounds, key.RendererState.ReflectionProbeSignature);
					}

					if (wouldExceedVerts || wouldViolateProbes) {
						FinalizeInitialChunk(key, currentChunk, currentVerts, allChunks, evictQueue);
						currentChunk = null;
						currentVerts = 0;
					}

					if (currentChunk == null) {
						currentChunk = new List<CandidateSubmesh>();
						currentScopeBounds = entry.Owner.ScopeBounds;
					} else {
						currentScopeBounds.Encapsulate(entry.Owner.ScopeBounds);
					}

					currentChunk.Add(entry);
					currentVerts += entry.VertexCount;
				}

				if (currentChunk != null) {
					FinalizeInitialChunk(key, currentChunk, currentVerts, allChunks, evictQueue);
				}

				// Immediately drain any evictions produced by this bucket before packing subsequent buckets
				// so evicted renderers do not strand compatible pairs in later buckets.
				if (evictQueue.Count > 0) {
					DrainChunkEvictions(allChunks, activeRenderers, evictQueue, cancellationToken);
				}
			}

			// Final safety drain in case any evictions remain.
			DrainChunkEvictions(allChunks, activeRenderers, evictQueue, cancellationToken);

			// Phase 4: Single-pass O(total submeshes) emission of surviving chunks (>= 2 active submeshes).
			var plannedChunks = new List<PlannedChunk>(allChunks.Count);
			for (var c = 0; c < allChunks.Count; c++) {
				var chunk = allChunks[c];
				if (chunk.LiveCount < 2) {
					continue;
				}
				if (chunk.LiveCount == chunk.Submeshes.Count) {
					plannedChunks.Add(new PlannedChunk(chunk.Key, chunk.Submeshes, chunk.TotalVertices));
				} else {
					var filtered = new List<CandidateSubmesh>(chunk.LiveCount);
					var verts = 0;
					for (var m = 0; m < chunk.Submeshes.Count; m++) {
						var sub = chunk.Submeshes[m];
						if (activeRenderers.Contains(sub.Owner)) {
							filtered.Add(sub);
							verts += sub.VertexCount;
						}
					}
					if (filtered.Count >= 2) {
						plannedChunks.Add(new PlannedChunk(chunk.Key, filtered, verts));
					}
				}
			}

			committedRenderers = new List<CandidateRenderer>(activeRenderers.Count);
			for (var i = 0; i < eligibleRenderers.Count; i++) {
				if (activeRenderers.Contains(eligibleRenderers[i])) {
					committedRenderers.Add(eligibleRenderers[i]);
				}
			}

			skippedSingletons = eligibleRenderers.Count - committedRenderers.Count;
			return plannedChunks;
		}

		private static void DrainChunkEvictions(
			List<MutableChunk> allChunks,
			HashSet<CandidateRenderer> activeRenderers,
			Queue<CandidateRenderer> evictQueue,
			CancellationToken cancellationToken)
		{
			// Strictly O(total submeshes) chunk-shrink cascade: removing a member from an already-packed
			// chunk only shrinks its vertex count and AABB, so vertex and probe invariants stay valid,
			// and each chunk is scanned at most once if its live count drops to 1.
			while (evictQueue.Count > 0) {
				cancellationToken.ThrowIfCancellationRequested();

				var removed = evictQueue.Dequeue();
				if (!activeRenderers.Remove(removed)) {
					continue;
				}

				for (var c = 0; c < removed.AssignedChunkIds.Count; c++) {
					var chunkId = removed.AssignedChunkIds[c];
					var chunk = allChunks[chunkId];
					chunk.LiveCount--;
					if (chunk.LiveCount == 1) {
						for (var m = 0; m < chunk.Submeshes.Count; m++) {
							var survivor = chunk.Submeshes[m].Owner;
							if (activeRenderers.Contains(survivor)) {
								evictQueue.Enqueue(survivor);
								break;
							}
						}
					}
				}
			}
		}

		private static void FinalizeInitialChunk(
			BucketKey key,
			List<CandidateSubmesh> entries,
			int totalVerts,
			List<MutableChunk> allChunks,
			Queue<CandidateRenderer> evictQueue)
		{
			if (entries.Count >= 2) {
				var chunkId = allChunks.Count;
				allChunks.Add(new MutableChunk(key, entries, totalVerts));
				for (var i = 0; i < entries.Count; i++) {
					entries[i].Owner.AssignedChunkIds.Add(chunkId);
				}
			} else if (entries.Count == 1) {
				evictQueue.Enqueue(entries[0].Owner);
			}
		}

		private static void EvictRenderer(
			CandidateRenderer renderer,
			HashSet<CandidateRenderer> activeRenderers,
			int[] activeCounts,
			Queue<int> singletonQueue)
		{
			if (!activeRenderers.Remove(renderer)) {
				return;
			}
			for (var r = 0; r < renderer.BucketIndices.Count; r++) {
				var bucketIdx = renderer.BucketIndices[r];
				activeCounts[bucketIdx]--;
				if (activeCounts[bucketIdx] == 1) {
					singletonQueue.Enqueue(bucketIdx);
				}
			}
		}

		private static void DrainSingletonCascade(
			List<List<CandidateSubmesh>> buckets,
			HashSet<CandidateRenderer> activeRenderers,
			int[] activeCounts,
			Queue<int> singletonQueue,
			CancellationToken cancellationToken)
		{
			while (singletonQueue.Count > 0) {
				cancellationToken.ThrowIfCancellationRequested();

				var b = singletonQueue.Dequeue();
				if (activeCounts[b] != 1) {
					continue;
				}

				var entries = buckets[b];
				for (var i = 0; i < entries.Count; i++) {
					var owner = entries[i].Owner;
					if (activeRenderers.Contains(owner)) {
						EvictRenderer(owner, activeRenderers, activeCounts, singletonQueue);
						break;
					}
				}
			}
		}

		private static Mesh BuildMergedMesh(
			PlannedChunk chunk,
			int chunkIndex,
			bool markNoLongerReadable,
			List<Mesh> ownedMeshes,
			MergeScratchBuffers scratch)
		{
			var items = chunk.Submeshes;
			var layout = chunk.Key.VertexLayout;

			var outPositions = scratch.OutPositions;
			var outNormals = scratch.OutNormals;
			var outTangents = scratch.OutTangents;
			var outColors32 = scratch.OutColors32;
			var outColorsFloat = scratch.OutColorsFloat;
			var outIndices = scratch.OutIndices;

			outPositions.Clear();
			outNormals.Clear();
			outTangents.Clear();
			outColors32.Clear();
			outColorsFloat.Clear();
			outIndices.Clear();

			for (var ch = 0; ch < MaxUvChannels; ch++) {
				scratch.OutUv2[ch].Clear();
				scratch.OutUv3[ch].Clear();
				scratch.OutUv4[ch].Clear();
			}

			// Track immediately upon allocation so any exception during population/upload cannot leak the native Mesh.
			var mergedMesh = new Mesh {
				name = BuildChunkMeshName(chunk.Key.Material, chunkIndex),
			};
			ownedMeshes.Add(mergedMesh);

			var vertexBufferTarget = mergedMesh.vertexBufferTarget;
			var indexBufferTarget = mergedMesh.indexBufferTarget;

			for (var i = 0; i < items.Count; i++) {
				var item = items[i];
				var owner = item.Owner;
				var srcMesh = owner.Mesh;

				vertexBufferTarget |= srcMesh.vertexBufferTarget;
				indexBufferTarget |= srcMesh.indexBufferTarget;

				var srcIndices = srcMesh.GetIndices(item.SubmeshIndex, applyBaseVertex: true);
				if (srcIndices == null || srcIndices.Length == 0) {
					continue;
				}

				scratch.SrcPositions.Clear();
				srcMesh.GetVertices(scratch.SrcPositions);
				var srcVertCount = scratch.SrcPositions.Count;

				if (layout.HasNormals) {
					scratch.SrcNormals.Clear();
					srcMesh.GetNormals(scratch.SrcNormals);
				}

				if (layout.HasTangents) {
					scratch.SrcTangents.Clear();
					srcMesh.GetTangents(scratch.SrcTangents);
				}

				if (layout.ColorMode == VertexColorMode.UNorm8) {
					scratch.SrcColors32.Clear();
					srcMesh.GetColors(scratch.SrcColors32);
				} else if (layout.ColorMode == VertexColorMode.Float) {
					scratch.SrcColorsFloat.Clear();
					srcMesh.GetColors(scratch.SrcColorsFloat);
				}

				for (var ch = 0; ch < MaxUvChannels; ch++) {
					var dim = layout.GetUvDimension(ch);
					if (dim == 2) {
						scratch.SrcUv2[ch].Clear();
						srcMesh.GetUVs(ch, scratch.SrcUv2[ch]);
					} else if (dim == 3) {
						scratch.SrcUv3[ch].Clear();
						srcMesh.GetUVs(ch, scratch.SrcUv3[ch]);
					} else if (dim == 4) {
						scratch.SrcUv4[ch].Clear();
						srcMesh.GetUVs(ch, scratch.SrcUv4[ch]);
					}
				}

				var baseVertex = outPositions.Count;
				var localToScope = owner.LocalToScope;
				var linear = owner.Linear;
				var normalMatrix = owner.NormalMatrix;
				var flipWinding = owner.FlipWinding;

				if (srcMesh.subMeshCount == 1) {
					for (var v = 0; v < srcVertCount; v++) {
						AppendTransformedVertex(v, in localToScope, in linear, in normalMatrix, flipWinding, in layout, scratch);
					}

					for (var t = 0; t + 2 < srcIndices.Length; t += 3) {
						var i0 = srcIndices[t];
						var i1 = srcIndices[t + 1];
						var i2 = srcIndices[t + 2];
						if ((uint)i0 >= (uint)srcVertCount || (uint)i1 >= (uint)srcVertCount || (uint)i2 >= (uint)srcVertCount) {
							continue;
						}
						if (flipWinding) {
							outIndices.Add(baseVertex + i0);
							outIndices.Add(baseVertex + i2);
							outIndices.Add(baseVertex + i1);
						} else {
							outIndices.Add(baseVertex + i0);
							outIndices.Add(baseVertex + i1);
							outIndices.Add(baseVertex + i2);
						}
					}
				} else {
					var remap = scratch.VertexRemap;
					remap.Clear();

					for (var t = 0; t + 2 < srcIndices.Length; t += 3) {
						var s0 = srcIndices[t];
						var s1 = srcIndices[t + 1];
						var s2 = srcIndices[t + 2];
						if ((uint)s0 >= (uint)srcVertCount || (uint)s1 >= (uint)srcVertCount || (uint)s2 >= (uint)srcVertCount) {
							continue;
						}

						var d0 = RemapAndAppendVertex(s0, remap, in localToScope, in linear, in normalMatrix, flipWinding, in layout, scratch);
						var d1 = RemapAndAppendVertex(s1, remap, in localToScope, in linear, in normalMatrix, flipWinding, in layout, scratch);
						var d2 = RemapAndAppendVertex(s2, remap, in localToScope, in linear, in normalMatrix, flipWinding, in layout, scratch);

						if (flipWinding) {
							outIndices.Add(d0);
							outIndices.Add(d2);
							outIndices.Add(d1);
						} else {
							outIndices.Add(d0);
							outIndices.Add(d1);
							outIndices.Add(d2);
						}
					}
				}
			}

			if (vertexBufferTarget != mergedMesh.vertexBufferTarget) {
				mergedMesh.vertexBufferTarget = vertexBufferTarget;
			}
			if (indexBufferTarget != mergedMesh.indexBufferTarget) {
				mergedMesh.indexBufferTarget = indexBufferTarget;
			}

			mergedMesh.indexFormat = outPositions.Count > UInt16SafeMaxVertexCount
				? IndexFormat.UInt32
				: IndexFormat.UInt16;

			mergedMesh.SetVertices(outPositions);
			if (layout.HasNormals) {
				mergedMesh.SetNormals(outNormals);
			}
			if (layout.HasTangents) {
				mergedMesh.SetTangents(outTangents);
			}
			if (layout.ColorMode == VertexColorMode.UNorm8) {
				mergedMesh.SetColors(outColors32);
			} else if (layout.ColorMode == VertexColorMode.Float) {
				mergedMesh.SetColors(outColorsFloat);
			}

			for (var ch = 0; ch < MaxUvChannels; ch++) {
				var dim = layout.GetUvDimension(ch);
				if (dim == 2) {
					mergedMesh.SetUVs(ch, scratch.OutUv2[ch]);
				} else if (dim == 3) {
					mergedMesh.SetUVs(ch, scratch.OutUv3[ch]);
				} else if (dim == 4) {
					mergedMesh.SetUVs(ch, scratch.OutUv4[ch]);
				}
			}

			mergedMesh.SetIndices(outIndices, MeshTopology.Triangles, 0, calculateBounds: true);
			if (markNoLongerReadable) {
				mergedMesh.UploadMeshData(markNoLongerReadable: true);
			}

			return mergedMesh;
		}

		private static int RemapAndAppendVertex(
			int srcIndex,
			Dictionary<int, int> remap,
			in float4x4 localToScope,
			in float3x3 linear,
			in float3x3 normalMatrix,
			bool flipWinding,
			in VertexLayoutSignature layout,
			MergeScratchBuffers scratch)
		{
			if (remap.TryGetValue(srcIndex, out var mappedIndex)) {
				return mappedIndex;
			}

			mappedIndex = scratch.OutPositions.Count;
			remap.Add(srcIndex, mappedIndex);
			AppendTransformedVertex(srcIndex, in localToScope, in linear, in normalMatrix, flipWinding, in layout, scratch);
			return mappedIndex;
		}

		private static void AppendTransformedVertex(
			int srcIndex,
			in float4x4 localToScope,
			in float3x3 linear,
			in float3x3 normalMatrix,
			bool flipWinding,
			in VertexLayoutSignature layout,
			MergeScratchBuffers scratch)
		{
			var pos = math.transform(localToScope, (float3)scratch.SrcPositions[srcIndex]);
			scratch.OutPositions.Add(pos);

			var transformedNormal = new float3(0f, 1f, 0f);
			if (layout.HasNormals) {
				transformedNormal = math.normalizesafe(
					math.mul(normalMatrix, (float3)scratch.SrcNormals[srcIndex]),
					new float3(0f, 1f, 0f));
				scratch.OutNormals.Add(transformedNormal);
			}

			if (layout.HasTangents) {
				var srcTan = (float4)scratch.SrcTangents[srcIndex];
				var tDir = math.mul(linear, srcTan.xyz);
				if (layout.HasNormals) {
					tDir -= transformedNormal * math.dot(transformedNormal, tDir);
				}
				tDir = math.normalizesafe(tDir, PickOrthogonalFallback(transformedNormal));
				var handedness = flipWinding ? -srcTan.w : srcTan.w;
				if (handedness == 0f) {
					handedness = flipWinding ? -1f : 1f;
				}
				scratch.OutTangents.Add(new Vector4(tDir.x, tDir.y, tDir.z, handedness));
			}

			if (layout.ColorMode == VertexColorMode.UNorm8) {
				scratch.OutColors32.Add(scratch.SrcColors32[srcIndex]);
			} else if (layout.ColorMode == VertexColorMode.Float) {
				scratch.OutColorsFloat.Add(scratch.SrcColorsFloat[srcIndex]);
			}

			for (var ch = 0; ch < MaxUvChannels; ch++) {
				var dim = layout.GetUvDimension(ch);
				if (dim == 2) {
					scratch.OutUv2[ch].Add(scratch.SrcUv2[ch][srcIndex]);
				} else if (dim == 3) {
					scratch.OutUv3[ch].Add(scratch.SrcUv3[ch][srcIndex]);
				} else if (dim == 4) {
					scratch.OutUv4[ch].Add(scratch.SrcUv4[ch][srcIndex]);
				}
			}
		}

		private static float3 PickOrthogonalFallback(float3 normal)
		{
			var axis = math.abs(normal.y) < 0.99f ? new float3(0f, 1f, 0f) : new float3(1f, 0f, 0f);
			return math.normalizesafe(math.cross(axis, normal), new float3(1f, 0f, 0f));
		}

		private static Transform GetOrCreateScopeContainer(
			Transform scopeRoot,
			Dictionary<Transform, Transform> containerByScope,
			List<GameObject> ownedContainers)
		{
			if (containerByScope.TryGetValue(scopeRoot, out var existing)) {
				return existing;
			}

			var go = new GameObject(BatchContainerName);
			var tr = go.transform;
			tr.SetParent(scopeRoot, false);
			tr.localPosition = Vector3.zero;
			tr.localRotation = Quaternion.identity;
			tr.localScale = Vector3.one;

			containerByScope.Add(scopeRoot, tr);
			ownedContainers.Add(go);
			return tr;
		}

		private static MeshRenderer CreateChunkObject(Transform container, in BucketKey key, Mesh mergedMesh, int chunkIndex)
		{
			var chunkGo = new GameObject(BuildChunkObjectName(key.Material, chunkIndex)) {
				layer = key.RendererState.Layer,
			};
			var tr = chunkGo.transform;
			tr.SetParent(container, false);
			tr.localPosition = Vector3.zero;
			tr.localRotation = Quaternion.identity;
			tr.localScale = Vector3.one;

			var mf = chunkGo.AddComponent<MeshFilter>();
			mf.sharedMesh = mergedMesh;

			var mr = chunkGo.AddComponent<MeshRenderer>();
			mr.sharedMaterial = key.Material;
			key.RendererState.ApplyTo(mr);
			return mr;
		}

		private static string BuildChunkObjectName(Material material, int chunkIndex)
		{
			var matName = material && !string.IsNullOrWhiteSpace(material.name) ? material.name : "Material";
			return $"StaticBatch_{chunkIndex}_{matName}";
		}

		private static string BuildChunkMeshName(Material material, int chunkIndex)
		{
			var matName = material && !string.IsNullOrWhiteSpace(material.name) ? material.name : "Material";
			return $"VpeStaticBatch_{chunkIndex}_{matName}";
		}

		private static bool IsFinite(in float3x3 m)
		{
			return math.all(math.isfinite(m.c0))
				&& math.all(math.isfinite(m.c1))
				&& math.all(math.isfinite(m.c2));
		}

		private static bool DerivesFromGeneric(Type type, Type genericDefinition)
		{
			for (var t = type; t != null && t != typeof(MonoBehaviour); t = t.BaseType) {
				if (t.IsGenericType && t.GetGenericTypeDefinition() == genericDefinition) {
					return true;
				}
			}
			return false;
		}

		private static void DestroyUnityObject(Object obj)
		{
			if (Application.isPlaying) {
				Object.Destroy(obj);
			} else {
				Object.DestroyImmediate(obj);
			}
		}

		private enum ClassifyStatus
		{
			Eligible,
			NonReadable,
			NonTriangle,
			MaterialOrShader,
			DynamicOrUnsafe,
		}

		private enum VertexColorMode : byte
		{
			None = 0,
			UNorm8 = 1,
			Float = 2,
		}

		private sealed class ReferenceEqualityComparer : IEqualityComparer<object>
		{
			public static readonly ReferenceEqualityComparer Instance = new();
			public new bool Equals(object x, object y) => ReferenceEquals(x, y);
			public int GetHashCode(object obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
		}

		private sealed class ExclusionContext
		{
			public bool AbortTableConsolidation;
			public string AbortReason;
			public readonly HashSet<Transform> ExcludedSubtrees = new();
			public readonly HashSet<Renderer> ExcludedRenderers = new();
			public readonly HashSet<GameObject> ExcludedRendererGameObjects = new();
			public readonly HashSet<Mesh> ExcludedMeshes = new();
			public readonly HashSet<Material> ExcludedMaterials = new();
		}

		private readonly struct ProbeSamplingContext
		{
			private readonly bool _hasBakedLightProbes;
			private readonly ReflectionProbeEntry[] _reflectionProbes;

			private ProbeSamplingContext(bool hasBakedLightProbes, ReflectionProbeEntry[] reflectionProbes)
			{
				_hasBakedLightProbes = hasBakedLightProbes;
				_reflectionProbes = reflectionProbes;
			}

			public static ProbeSamplingContext Capture()
			{
				var lightProbes = LightmapSettings.lightProbes;
				var hasBakedLightProbes = lightProbes != null && lightProbes.count > 0;

#if UNITY_6000_7_OR_NEWER
				var activeProbes = Object.FindObjectsByType<ReflectionProbe>(FindObjectsInactive.Exclude);
#else
				var activeProbes = Object.FindObjectsByType<ReflectionProbe>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
#endif
				var entries = new List<ReflectionProbeEntry>(activeProbes.Length);
				for (var i = 0; i < activeProbes.Length; i++) {
					var probe = activeProbes[i];
					if (!probe || !probe.enabled) {
						continue;
					}
					entries.Add(new ReflectionProbeEntry(UnityObjectId.Get(probe), probe.bounds));
				}
				entries.Sort((a, b) => a.InstanceId.CompareTo(b.InstanceId));
				return new ProbeSamplingContext(hasBakedLightProbes, entries.ToArray());
			}

			public bool NeedsChunkBoundsCheck(in RendererStateSnapshot state)
			{
				return _reflectionProbes.Length > 0
					&& state.ProbeAnchor == null
					&& state.ReflectionProbeUsage != ReflectionProbeUsage.Off;
			}

			public bool TryResolveProbeSignature(MeshRenderer renderer, in Bounds worldBounds, out int reflectionProbeSignature)
			{
				reflectionProbeSignature = 0;

				// Baked LightProbes sample at renderer.bounds.center when probeAnchor is null.
				if (_hasBakedLightProbes
					&& renderer.probeAnchor == null
					&& renderer.lightProbeUsage == LightProbeUsage.BlendProbes) {
					return false;
				}

				if (_reflectionProbes.Length == 0
					|| renderer.probeAnchor != null
					|| renderer.reflectionProbeUsage == ReflectionProbeUsage.Off) {
					return true;
				}

				return TryComputeBoundsProbeSignature(in worldBounds, out reflectionProbeSignature);
			}

			public bool ChunkMatchesProbeSignature(in Bounds chunkWorldBounds, int expectedSignature)
			{
				return TryComputeBoundsProbeSignature(in chunkWorldBounds, out var chunkSignature)
					&& chunkSignature == expectedSignature;
			}

			private bool TryComputeBoundsProbeSignature(in Bounds worldBounds, out int signature)
			{
				signature = 0;
				var hash = new HashCode();
				var min = worldBounds.min;
				var max = worldBounds.max;

				for (var i = 0; i < _reflectionProbes.Length; i++) {
					var probeBounds = _reflectionProbes[i].Bounds;
					if (!probeBounds.Intersects(worldBounds)) {
						continue;
					}

					var pMin = probeBounds.min;
					var pMax = probeBounds.max;
					var fullyInside =
						min.x >= pMin.x - ProbeContainEpsilon && max.x <= pMax.x + ProbeContainEpsilon
						&& min.y >= pMin.y - ProbeContainEpsilon && max.y <= pMax.y + ProbeContainEpsilon
						&& min.z >= pMin.z - ProbeContainEpsilon && max.z <= pMax.z + ProbeContainEpsilon;
					if (!fullyInside) {
						return false;
					}

					hash.Add(_reflectionProbes[i].InstanceId);
				}

				signature = hash.ToHashCode();
				return true;
			}

			private readonly struct ReflectionProbeEntry
			{
				public readonly int InstanceId;
				public readonly Bounds Bounds;

				public ReflectionProbeEntry(int instanceId, Bounds bounds)
				{
					InstanceId = instanceId;
					Bounds = bounds;
				}
			}
		}

		private readonly struct VisibilityScopeLookup
		{
			private readonly Transform _tableRoot;
			private readonly HashSet<Transform> _scopes;

			public VisibilityScopeLookup(Transform tableRoot, HashSet<Transform> scopes)
			{
				_tableRoot = tableRoot;
				_scopes = scopes;
			}

			public Transform Resolve(Transform target)
			{
				if (_scopes.Count == 0) {
					return _tableRoot;
				}

				for (var t = target; t != null && t != _tableRoot; t = t.parent) {
					if (_scopes.Contains(t)) {
						return t;
					}
				}
				return _tableRoot;
			}
		}

		private readonly struct VertexLayoutSignature : IEquatable<VertexLayoutSignature>
		{
			public readonly bool HasNormals;
			public readonly bool HasTangents;
			public readonly VertexColorMode ColorMode;
			private readonly uint _packedUvDims;

			private VertexLayoutSignature(bool hasNormals, bool hasTangents, VertexColorMode colorMode, uint packedUvDims)
			{
				HasNormals = hasNormals;
				HasTangents = hasTangents;
				ColorMode = colorMode;
				_packedUvDims = packedUvDims;
			}

			public static bool TryCapture(Mesh mesh, out VertexLayoutSignature signature)
			{
				var hasNormals = mesh.HasVertexAttribute(VertexAttribute.Normal);
				var hasTangents = mesh.HasVertexAttribute(VertexAttribute.Tangent);

				var colorMode = VertexColorMode.None;
				if (mesh.HasVertexAttribute(VertexAttribute.Color)) {
					var fmt = mesh.GetVertexAttributeFormat(VertexAttribute.Color);
					colorMode = fmt == VertexAttributeFormat.UNorm8 ? VertexColorMode.UNorm8 : VertexColorMode.Float;
				}

				uint packed = 0;
				for (var ch = 0; ch < MaxUvChannels; ch++) {
					var dim = mesh.GetVertexAttributeDimension(VertexAttribute.TexCoord0 + ch);
					if (dim == 0) {
						continue;
					}
					if (dim < 2 || dim > 4) {
						signature = default;
						return false;
					}
					packed |= ((uint)dim & 0xFu) << (ch * 4);
				}

				signature = new VertexLayoutSignature(hasNormals, hasTangents, colorMode, packed);
				return true;
			}

			public int GetUvDimension(int channel) => (int)((_packedUvDims >> (channel * 4)) & 0xFu);

			public bool Equals(VertexLayoutSignature other)
			{
				return HasNormals == other.HasNormals
					&& HasTangents == other.HasTangents
					&& ColorMode == other.ColorMode
					&& _packedUvDims == other._packedUvDims;
			}

			public override bool Equals(object obj) => obj is VertexLayoutSignature other && Equals(other);

			public override int GetHashCode() => HashCode.Combine(HasNormals, HasTangents, (int)ColorMode, _packedUvDims);
		}

		private readonly struct RendererStateSnapshot : IEquatable<RendererStateSnapshot>
		{
			public readonly ShadowCastingMode ShadowCastingMode;
			public readonly bool ReceiveShadows;
			public readonly bool StaticShadowCaster;
			public readonly bool AuthoredStaticShadowCaster;
			public readonly LightProbeUsage LightProbeUsage;
			public readonly GameObject LightProbeProxyVolumeOverride;
			public readonly ReflectionProbeUsage ReflectionProbeUsage;
			public readonly Transform ProbeAnchor;
			public readonly MotionVectorGenerationMode MotionVectorGenerationMode;
			public readonly RayTracingMode RayTracingMode;
			public readonly uint RenderingLayerMask;
			public readonly int Layer;
			public readonly int SortingLayerId;
			public readonly int SortingOrder;
			public readonly bool AllowOcclusionWhenDynamic;
			public readonly int ReflectionProbeSignature;

			private readonly int _probeAnchorId;
			private readonly int _lppvOverrideId;

			private RendererStateSnapshot(
				ShadowCastingMode shadowCastingMode,
				bool receiveShadows,
				bool staticShadowCaster,
				bool authoredStaticShadowCaster,
				LightProbeUsage lightProbeUsage,
				GameObject lightProbeProxyVolumeOverride,
				ReflectionProbeUsage reflectionProbeUsage,
				Transform probeAnchor,
				MotionVectorGenerationMode motionVectorGenerationMode,
				RayTracingMode rayTracingMode,
				uint renderingLayerMask,
				int layer,
				int sortingLayerId,
				int sortingOrder,
				bool allowOcclusionWhenDynamic,
				int reflectionProbeSignature)
			{
				ShadowCastingMode = shadowCastingMode;
				ReceiveShadows = receiveShadows;
				StaticShadowCaster = staticShadowCaster;
				AuthoredStaticShadowCaster = authoredStaticShadowCaster;
				LightProbeUsage = lightProbeUsage;
				LightProbeProxyVolumeOverride = lightProbeProxyVolumeOverride;
				ReflectionProbeUsage = reflectionProbeUsage;
				ProbeAnchor = probeAnchor;
				MotionVectorGenerationMode = motionVectorGenerationMode;
				RayTracingMode = rayTracingMode;
				RenderingLayerMask = renderingLayerMask;
				Layer = layer;
				SortingLayerId = sortingLayerId;
				SortingOrder = sortingOrder;
				AllowOcclusionWhenDynamic = allowOcclusionWhenDynamic;
				ReflectionProbeSignature = reflectionProbeSignature;

				_probeAnchorId = probeAnchor ? UnityObjectId.Get(probeAnchor) : 0;
				_lppvOverrideId = lightProbeProxyVolumeOverride ? UnityObjectId.Get(lightProbeProxyVolumeOverride) : 0;
			}

			public static RendererStateSnapshot Capture(MeshRenderer renderer, int reflectionProbeSignature)
			{
#if !UNITY_6000_7_OR_NEWER
				var allowOcclusionWhenDynamic = renderer.allowOcclusionWhenDynamic;
#else
				const bool allowOcclusionWhenDynamic = true;
#endif
				return new RendererStateSnapshot(
					renderer.shadowCastingMode,
					renderer.receiveShadows,
					renderer.staticShadowCaster,
					VpeMaterialReader.HasAuthoredStaticShadowCaster(renderer),
					renderer.lightProbeUsage,
					renderer.lightProbeProxyVolumeOverride,
					renderer.reflectionProbeUsage,
					renderer.probeAnchor,
					renderer.motionVectorGenerationMode,
					renderer.rayTracingMode,
					renderer.renderingLayerMask,
					renderer.gameObject.layer,
					renderer.sortingLayerID,
					renderer.sortingOrder,
					allowOcclusionWhenDynamic,
					reflectionProbeSignature);
			}

			public void ApplyTo(MeshRenderer target)
			{
				target.shadowCastingMode = ShadowCastingMode;
				target.receiveShadows = ReceiveShadows;
				target.lightProbeUsage = LightProbeUsage;
				target.lightProbeProxyVolumeOverride = LightProbeProxyVolumeOverride;
				target.reflectionProbeUsage = ReflectionProbeUsage;
				target.probeAnchor = ProbeAnchor;
				target.motionVectorGenerationMode = MotionVectorGenerationMode;
				target.rayTracingMode = RayTracingMode;
				target.renderingLayerMask = RenderingLayerMask;
				target.sortingLayerID = SortingLayerId;
				target.sortingOrder = SortingOrder;
#if !UNITY_6000_7_OR_NEWER
				target.allowOcclusionWhenDynamic = AllowOcclusionWhenDynamic;
#endif
				if (AuthoredStaticShadowCaster) {
					VpeMaterialReader.ApplyStaticShadowCaster(target, StaticShadowCaster);
				} else {
					target.staticShadowCaster = StaticShadowCaster;
				}
			}

			public bool Equals(RendererStateSnapshot other)
			{
				return ShadowCastingMode == other.ShadowCastingMode
					&& ReceiveShadows == other.ReceiveShadows
					&& StaticShadowCaster == other.StaticShadowCaster
					&& AuthoredStaticShadowCaster == other.AuthoredStaticShadowCaster
					&& LightProbeUsage == other.LightProbeUsage
					&& _lppvOverrideId == other._lppvOverrideId
					&& ReflectionProbeUsage == other.ReflectionProbeUsage
					&& _probeAnchorId == other._probeAnchorId
					&& MotionVectorGenerationMode == other.MotionVectorGenerationMode
					&& RayTracingMode == other.RayTracingMode
					&& RenderingLayerMask == other.RenderingLayerMask
					&& Layer == other.Layer
					&& SortingLayerId == other.SortingLayerId
					&& SortingOrder == other.SortingOrder
					&& AllowOcclusionWhenDynamic == other.AllowOcclusionWhenDynamic
					&& ReflectionProbeSignature == other.ReflectionProbeSignature;
			}

			public override bool Equals(object obj) => obj is RendererStateSnapshot other && Equals(other);

			public override int GetHashCode()
			{
				var hash = new HashCode();
				hash.Add((int)ShadowCastingMode);
				hash.Add(ReceiveShadows);
				hash.Add(StaticShadowCaster);
				hash.Add(AuthoredStaticShadowCaster);
				hash.Add((int)LightProbeUsage);
				hash.Add(_lppvOverrideId);
				hash.Add((int)ReflectionProbeUsage);
				hash.Add(_probeAnchorId);
				hash.Add((int)MotionVectorGenerationMode);
				hash.Add((int)RayTracingMode);
				hash.Add(RenderingLayerMask);
				hash.Add(Layer);
				hash.Add(SortingLayerId);
				hash.Add(SortingOrder);
				hash.Add(AllowOcclusionWhenDynamic);
				hash.Add(ReflectionProbeSignature);
				return hash.ToHashCode();
			}
		}

		private sealed class MutableChunk
		{
			public readonly BucketKey Key;
			public readonly List<CandidateSubmesh> Submeshes;
			public readonly int TotalVertices;
			public int LiveCount;

			public MutableChunk(BucketKey key, List<CandidateSubmesh> submeshes, int totalVertices)
			{
				Key = key;
				Submeshes = submeshes;
				TotalVertices = totalVertices;
				LiveCount = submeshes.Count;
			}
		}

		private sealed class CandidateRenderer
		{
			public readonly MeshRenderer Renderer;
			public readonly Mesh Mesh;
			public readonly float4x4 LocalToScope;
			public readonly float3x3 Linear;
			public readonly float3x3 NormalMatrix;
			public readonly bool FlipWinding;
			public readonly Bounds ScopeBounds;
			public readonly VertexLayoutSignature VertexLayout;
			public readonly List<CandidateSubmesh> Submeshes;
			public readonly List<int> BucketIndices = new(1);
			public readonly List<int> AssignedChunkIds = new(1);

			public CandidateRenderer(
				MeshRenderer renderer,
				Mesh mesh,
				float4x4 localToScope,
				float3x3 linear,
				float3x3 normalMatrix,
				bool flipWinding,
				Bounds scopeBounds,
				VertexLayoutSignature vertexLayout,
				List<CandidateSubmesh> submeshes)
			{
				Renderer = renderer;
				Mesh = mesh;
				LocalToScope = localToScope;
				Linear = linear;
				NormalMatrix = normalMatrix;
				FlipWinding = flipWinding;
				ScopeBounds = scopeBounds;
				VertexLayout = vertexLayout;
				Submeshes = submeshes;
			}
		}

		private readonly struct CandidateSubmesh
		{
			public readonly CandidateRenderer Owner;
			public readonly int SubmeshIndex;
			public readonly int VertexCount;
			public readonly BucketKey Key;

			public CandidateSubmesh(CandidateRenderer owner, int submeshIndex, int vertexCount, BucketKey key)
			{
				Owner = owner;
				SubmeshIndex = submeshIndex;
				VertexCount = vertexCount;
				Key = key;
			}
		}

		private readonly struct PlannedChunk
		{
			public readonly BucketKey Key;
			public readonly List<CandidateSubmesh> Submeshes;
			public readonly int TotalVertices;

			public PlannedChunk(BucketKey key, List<CandidateSubmesh> submeshes, int totalVertices)
			{
				Key = key;
				Submeshes = submeshes;
				TotalVertices = totalVertices;
			}
		}

		private readonly struct BucketKey : IEquatable<BucketKey>
		{
			public readonly Transform VisibilityScopeRoot;
			public readonly Material Material;
			public readonly RendererStateSnapshot RendererState;
			public readonly VertexLayoutSignature VertexLayout;
			public readonly int3 SpatialCell;

			private readonly int _scopeId;
			private readonly int _materialId;

			public BucketKey(
				Transform visibilityScopeRoot,
				Material material,
				RendererStateSnapshot rendererState,
				VertexLayoutSignature vertexLayout,
				int3 spatialCell)
			{
				VisibilityScopeRoot = visibilityScopeRoot;
				Material = material;
				RendererState = rendererState;
				VertexLayout = vertexLayout;
				SpatialCell = spatialCell;

				_scopeId = visibilityScopeRoot ? UnityObjectId.Get(visibilityScopeRoot) : 0;
				_materialId = material ? UnityObjectId.Get(material) : 0;
			}

			public bool Equals(BucketKey other)
			{
				return _scopeId == other._scopeId
					&& _materialId == other._materialId
					&& RendererState.Equals(other.RendererState)
					&& VertexLayout.Equals(other.VertexLayout)
					&& SpatialCell.x == other.SpatialCell.x
					&& SpatialCell.y == other.SpatialCell.y
					&& SpatialCell.z == other.SpatialCell.z;
			}

			public override bool Equals(object obj) => obj is BucketKey other && Equals(other);

			public override int GetHashCode()
			{
				return HashCode.Combine(
					_scopeId,
					_materialId,
					RendererState,
					VertexLayout,
					SpatialCell.x,
					SpatialCell.y,
					SpatialCell.z);
			}
		}

		private sealed class MergeScratchBuffers
		{
			public readonly List<Vector3> SrcPositions = new();
			public readonly List<Vector3> SrcNormals = new();
			public readonly List<Vector4> SrcTangents = new();
			public readonly List<Color32> SrcColors32 = new();
			public readonly List<Color> SrcColorsFloat = new();
			public readonly List<Vector2>[] SrcUv2 = CreateListArray<Vector2>(MaxUvChannels);
			public readonly List<Vector3>[] SrcUv3 = CreateListArray<Vector3>(MaxUvChannels);
			public readonly List<Vector4>[] SrcUv4 = CreateListArray<Vector4>(MaxUvChannels);

			public readonly List<Vector3> OutPositions = new();
			public readonly List<Vector3> OutNormals = new();
			public readonly List<Vector4> OutTangents = new();
			public readonly List<Color32> OutColors32 = new();
			public readonly List<Color> OutColorsFloat = new();
			public readonly List<int> OutIndices = new();
			public readonly List<Vector2>[] OutUv2 = CreateListArray<Vector2>(MaxUvChannels);
			public readonly List<Vector3>[] OutUv3 = CreateListArray<Vector3>(MaxUvChannels);
			public readonly List<Vector4>[] OutUv4 = CreateListArray<Vector4>(MaxUvChannels);
			public readonly Dictionary<int, int> VertexRemap = new();

			private static List<T>[] CreateListArray<T>(int count)
			{
				var array = new List<T>[count];
				for (var i = 0; i < count; i++) {
					array[i] = new List<T>();
				}
				return array;
			}
		}
	}
}
