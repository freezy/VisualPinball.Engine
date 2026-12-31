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
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.Rendering;
using UnityEngine.Splines;
using UnityEngine.TestTools;
using VisualPinball.Unity.Playfield;
using VisualPinball.Unity.Simulation;
using Object = UnityEngine.Object;

namespace VisualPinball.Unity.Test
{
	public class StaticMeshConsolidatorTests
	{
		private readonly List<Object> _cleanup = new();

		private T Track<T>(T obj) where T : Object
		{
			if (obj != null) {
				_cleanup.Add(obj);
			}
			return obj;
		}

		[TearDown]
		public void TearDown()
		{
			CleanupTrackedObjects();
		}

		[UnityTearDown]
		public IEnumerator LeavePlayModeAfterEachTest()
		{
			if (Application.isPlaying) {
				CleanupTrackedObjects();
				yield return new ExitPlayMode();
			}
		}

		private void CleanupTrackedObjects()
		{
			for (var i = _cleanup.Count - 1; i >= 0; i--) {
				var obj = _cleanup[i];
				if (obj != null) {
					Object.DestroyImmediate(obj);
				}
			}
			_cleanup.Clear();
		}

		private static Shader FindSafeOpaqueShader()
		{
			var candidates = new[] {
				"HDRP/Lit",
				"Universal Render Pipeline/Lit",
				"Standard",
				"Unlit/Color",
			};
			for (var i = 0; i < candidates.Length; i++) {
				var shader = Shader.Find(candidates[i]);
				if (shader != null) {
					return shader;
				}
			}
			Assert.Fail("Could not locate any supported opaque test shader.");
			return null;
		}

		private Material CreateSafeMaterial(string name)
		{
			var mat = Track(new Material(FindSafeOpaqueShader()) { name = name });
			mat.renderQueue = (int)RenderQueue.Geometry;
			return mat;
		}

		private Mesh CreateQuadMesh(
			string name = "TestQuad",
			float size = 0.05f,
			bool includeNormals = true,
			bool includeTangents = true,
			bool includeColors32 = false,
			bool includeFloatColors = false,
			bool includeUv0 = true,
			bool includeUv1 = false,
			bool includeUv2ThreeD = false)
		{
			var mesh = Track(new Mesh { name = name });
			mesh.vertices = new[] {
				new Vector3(0f, 0f, 0f),
				new Vector3(0f, size, 0f),
				new Vector3(size, size, 0f),
				new Vector3(size, 0f, 0f),
			};
			if (includeNormals) {
				mesh.normals = new[] {
					new Vector3(0f, 0f, -1f),
					new Vector3(0f, 0f, -1f),
					new Vector3(0f, 0f, -1f),
					new Vector3(0f, 0f, -1f),
				};
			}
			if (includeTangents) {
				mesh.tangents = new[] {
					new Vector4(1f, 0f, 0f, 1f),
					new Vector4(1f, 0f, 0f, 1f),
					new Vector4(1f, 0f, 0f, 1f),
					new Vector4(1f, 0f, 0f, 1f),
				};
			}
			if (includeFloatColors) {
				mesh.SetColors(new List<Color> {
					new(1.5f, 0.25f, 0.125f, 1f),
					new(0.25f, 1.25f, 0.5f, 1f),
					new(0.1f, 0.2f, 2.0f, 1f),
					new(0.5f, 0.5f, 0.5f, 1f),
				});
			} else if (includeColors32) {
				mesh.colors32 = new[] {
					new Color32(255, 0, 0, 255),
					new Color32(0, 255, 0, 255),
					new Color32(0, 0, 255, 255),
					new Color32(128, 128, 128, 255),
				};
			}
			if (includeUv0) {
				mesh.SetUVs(0, new List<Vector2> {
					new(0f, 0f),
					new(0f, 1f),
					new(1f, 1f),
					new(1f, 0f),
				});
			}
			if (includeUv1) {
				mesh.SetUVs(1, new List<Vector2> {
					new(0.1f, 0.2f),
					new(0.1f, 0.8f),
					new(0.9f, 0.8f),
					new(0.9f, 0.2f),
				});
			}
			if (includeUv2ThreeD) {
				mesh.SetUVs(2, new List<Vector3> {
					new(1f, 2f, 3f),
					new(4f, 5f, 6f),
					new(7f, 8f, 9f),
					new(10f, 11f, 12f),
				});
			}
			mesh.SetIndices(new[] { 0, 1, 2, 0, 2, 3 }, MeshTopology.Triangles, 0, calculateBounds: true);
			return mesh;
		}

		private Mesh CreateObliqueTriangleMesh(string name)
		{
			// Slanted triangle in 3D so non-uniform scale (2, 0.5, 3) yields a clearly distinct
			// inverse-transpose normal vs forward-transformed normal.
			var v0 = new Vector3(0f, 0f, 0f);
			var v1 = new Vector3(0.04f, 0.04f, 0f);
			var v2 = new Vector3(0.04f, 0f, 0.04f);
			var normal = Vector3.Cross(v1 - v0, v2 - v0).normalized;
			var tangentDir = (v1 - v0).normalized;

			var mesh = Track(new Mesh { name = name });
			mesh.vertices = new[] { v0, v1, v2 };
			mesh.normals = new[] { normal, normal, normal };
			mesh.tangents = new[] {
				new Vector4(tangentDir.x, tangentDir.y, tangentDir.z, 1f),
				new Vector4(tangentDir.x, tangentDir.y, tangentDir.z, 1f),
				new Vector4(tangentDir.x, tangentDir.y, tangentDir.z, 1f),
			};
			mesh.colors32 = new[] {
				new Color32(255, 0, 0, 255),
				new Color32(0, 255, 0, 255),
				new Color32(0, 0, 255, 255),
			};
			mesh.SetUVs(0, new List<Vector2> { new(0f, 0f), new(1f, 0f), new(0f, 1f) });
			mesh.SetUVs(1, new List<Vector2> { new(0.1f, 0.2f), new(0.8f, 0.2f), new(0.1f, 0.9f) });
			mesh.SetUVs(2, new List<Vector3> { new(1f, 2f, 3f), new(4f, 5f, 6f), new(7f, 8f, 9f) });
			mesh.SetIndices(new[] { 0, 1, 2 }, MeshTopology.Triangles, 0, calculateBounds: true);
			return mesh;
		}

		private Mesh CreateGridMesh(string name, int vertexCount)
		{
			var mesh = Track(new Mesh { name = name });
			if (vertexCount > 65534) {
				mesh.indexFormat = IndexFormat.UInt32;
			}
			var verts = new Vector3[vertexCount];
			var normals = new Vector3[vertexCount];
			for (var i = 0; i < vertexCount; i++) {
				verts[i] = new Vector3((i % 100) * 0.001f, 0f, (i / 100) * 0.001f);
				normals[i] = Vector3.up;
			}
			var triCount = math.max(1, vertexCount - 2);
			var indices = new int[triCount * 3];
			for (var t = 0; t < triCount; t++) {
				indices[t * 3] = 0;
				indices[t * 3 + 1] = t + 1;
				indices[t * 3 + 2] = t + 2;
			}
			mesh.vertices = verts;
			mesh.normals = normals;
			mesh.SetIndices(indices, MeshTopology.Triangles, 0, calculateBounds: true);
			return mesh;
		}

		private GameObject CreateTableRoot(string name = "TestTable")
		{
			var root = Track(new GameObject(name));
			root.AddComponent<TableComponent>();
			return root;
		}

		private static MeshRenderer AddStaticChild(
			Transform parent,
			string name,
			Mesh mesh,
			Material material,
			Vector3 localPos = default,
			Quaternion? localRot = null,
			Vector3? localScale = null)
		{
			var go = new GameObject(name);
			go.transform.SetParent(parent, false);
			go.transform.localPosition = localPos;
			go.transform.localRotation = localRot ?? Quaternion.identity;
			go.transform.localScale = localScale ?? Vector3.one;
			var mf = go.AddComponent<MeshFilter>();
			mf.sharedMesh = mesh;
			var mr = go.AddComponent<MeshRenderer>();
			mr.sharedMaterial = material;
			return mr;
		}

		[Serializable]
		private sealed class NestedTargetHolder
		{
			public Object GenericObjectTarget;
		}

		private sealed class SafeReferencedTargetScript : MonoBehaviour, IStaticBatchSafeComponent
		{
			public GameObject ReferencedTarget;
			[SerializeField] private MeshRenderer _referencedRenderer;
			[SerializeField] private NestedTargetHolder _nested = new();

			public void SetRenderer(MeshRenderer renderer) => _referencedRenderer = renderer;
			public void SetNestedTarget(Object target) => _nested.GenericObjectTarget = target;
		}

		private sealed class UncontractedCustomScript : MonoBehaviour
		{
		}

		private sealed class ExternalTargetScreenStub : MonoBehaviour
		{
			[SerializeField] private Renderer _surfaceRenderer;

			public void SetSurfaceRenderer(Renderer renderer) => _surfaceRenderer = renderer;
		}

		private sealed class CustomSoundSubclass : SoundComponent
		{
		}

		private sealed class CustomCabinetScreenSubclass : CabinetScreenComponent
		{
		}

		private interface IManagedTargetRef
		{
		}

		[Serializable]
		private sealed class ManagedTargetRef : IManagedTargetRef
		{
			public MeshRenderer TargetRenderer;
		}

		private sealed class SerializeRefAndCyclicListScript : MonoBehaviour, IStaticBatchSafeComponent
		{
			[SerializeReference] private IManagedTargetRef _managedRef;
			public List<object> SelfReferentialList = new();

			public void Configure(MeshRenderer renderer)
			{
				_managedRef = new ManagedTargetRef { TargetRenderer = renderer };
				SelfReferentialList.Add(SelfReferentialList);
			}
		}

		[Serializable]
		private sealed class DeepNode
		{
			public DeepNode Child;
		}

		private sealed class DeepGraphScript : MonoBehaviour, IStaticBatchSafeComponent
		{
			public DeepNode Root;
		}

		private sealed class MeshAndUnityEventScript : MonoBehaviour, IStaticBatchSafeComponent
		{
			public Mesh ReferencedMesh;
			public MeshFilter ReferencedMeshFilter;
			public MeshCollider ReferencedMeshCollider;
			public Renderer ReferencedRenderer;
			public MeshSettingsAsset SettingsAsset;
			public UnityEvent OnTriggered = new();
		}

		private sealed class MeshSettingsAsset : ScriptableObject
		{
			public Mesh TargetMesh;
		}

		private sealed class ExposedRefScript : MonoBehaviour, IStaticBatchSafeComponent
		{
			public ExposedReference<GameObject> DynamicTarget;
		}

		private sealed class LazyLoadRefScript : MonoBehaviour, IStaticBatchSafeComponent
		{
			public LazyLoadReference<Mesh> LazyMesh;
		}

		[Serializable]
		private sealed class MeshLookupDictionary : SerializableDictionary<string, GameObject>
		{
			[SerializeField] private Mesh _fallbackMesh;

			public void SetFallbackMesh(Mesh mesh) => _fallbackMesh = mesh;
		}

		private sealed class DictionaryHolderScript : MonoBehaviour, IStaticBatchSafeComponent
		{
			public MeshLookupDictionary Targets = new();
		}

		private sealed class MockUrpRenderer
		{
			public string renderingModeActual { get; set; }
		}

		private sealed class MockUrpRendererData
		{
			public string renderingMode { get; set; }
		}

		private class MockUrpAsset
		{
			public string additionalLightsRenderingMode { get; set; } = "PerPixel";
			public object scriptableRenderer { get; set; }
			private readonly object[] m_RendererDataList;
			private readonly object[] m_Renderers;
			private readonly Func<int, object> _getRenderer;

			public MockUrpAsset(object defaultRenderer, object[] dataList, object[] renderers, Func<int, object> getRenderer)
			{
				scriptableRenderer = defaultRenderer;
				m_RendererDataList = dataList;
				m_Renderers = renderers;
				_getRenderer = getRenderer;
			}

			public object GetRenderer(int index) => _getRenderer != null ? _getRenderer(index) : null;
		}

		private sealed class DerivedMockUrpAsset : MockUrpAsset
		{
			public DerivedMockUrpAsset(object defaultRenderer, object[] dataList, object[] renderers, Func<int, object> getRenderer)
				: base(defaultRenderer, dataList, renderers, getRenderer)
			{
			}
		}

		private sealed class MockUrpAssetWithoutDataList
		{
			public string additionalLightsRenderingMode { get; set; } = "PerPixel";
			public object scriptableRenderer { get; set; }
		}

		[Test]
		public void StrictStaticClassifier_ExcludesDynamicAnimatedLightAndReferencedRenderers_MergesProvenStaticOnes()
		{
			var table = CreateTableRoot();
			var playfieldGo = new GameObject("Playfield");
			playfieldGo.transform.SetParent(table.transform, false);
			playfieldGo.AddComponent<PlayfieldComponent>();

			var mat = CreateSafeMaterial("SharedMetal");
			var mesh = CreateQuadMesh();

			// Playfield board renderer must stay untouched for InsertComponent / PlayerLighting.
			playfieldGo.AddComponent<MeshFilter>().sharedMesh = mesh;
			var playfieldBoardMr = playfieldGo.AddComponent<MeshRenderer>();
			playfieldBoardMr.sharedMaterial = mat;

			// Proven-immutable static renderers (should merge):
			var staticPlain1 = AddStaticChild(playfieldGo.transform, "StaticPlain1", mesh, mat, new Vector3(0.01f, 0f, 0.01f));
			var staticPlain2 = AddStaticChild(playfieldGo.transform, "StaticPlain2", mesh, mat, new Vector3(0.02f, 0f, 0.01f));

			var staticPrimGo = new GameObject("StaticPrimitive");
			staticPrimGo.transform.SetParent(playfieldGo.transform, false);
			staticPrimGo.transform.localPosition = new Vector3(0.03f, 0f, 0.01f);
			staticPrimGo.AddComponent<PrimitiveComponent>();
			staticPrimGo.AddComponent<PrimitiveColliderComponent>();
			staticPrimGo.AddComponent<MeshFilter>().sharedMesh = mesh;
			var staticPrimMr = staticPrimGo.AddComponent<MeshRenderer>();
			staticPrimMr.sharedMaterial = mat;

			var staticRubberGo = new GameObject("StaticRubber");
			staticRubberGo.transform.SetParent(playfieldGo.transform, false);
			staticRubberGo.transform.localPosition = new Vector3(0.04f, 0f, 0.01f);
			staticRubberGo.AddComponent<RubberComponent>();
			staticRubberGo.AddComponent<MeshFilter>().sharedMesh = mesh;
			var staticRubberMr = staticRubberGo.AddComponent<MeshRenderer>();
			staticRubberMr.sharedMaterial = mat;

			// Dynamic / unsafe renderers (MUST NOT merge):
			var animatedGo = new GameObject("AnimatedChild");
			animatedGo.transform.SetParent(playfieldGo.transform, false);
			animatedGo.AddComponent<Animator>();
			var animatedMr = AddStaticChild(animatedGo.transform, "AnimatedMesh", mesh, mat, new Vector3(0.05f, 0f, 0.01f));

			var motionGo = new GameObject("MotionFollower");
			motionGo.transform.SetParent(playfieldGo.transform, false);
			motionGo.AddComponent<MotionTransformComponent>();
			var motionMr = AddStaticChild(motionGo.transform, "MotionMesh", mesh, mat, new Vector3(0.06f, 0f, 0.01f));

			var kinematicPrimGo = new GameObject("KinematicPrimitive");
			kinematicPrimGo.transform.SetParent(playfieldGo.transform, false);
			kinematicPrimGo.transform.localPosition = new Vector3(0.07f, 0f, 0.01f);
			kinematicPrimGo.AddComponent<PrimitiveComponent>();
			var kinematicCollider = kinematicPrimGo.AddComponent<PrimitiveColliderComponent>();
			kinematicCollider._isKinematic = true;
			kinematicPrimGo.AddComponent<MeshFilter>().sharedMesh = mesh;
			var kinematicMr = kinematicPrimGo.AddComponent<MeshRenderer>();
			kinematicMr.sharedMaterial = mat;

			var lightGo = new GameObject("LampNode");
			lightGo.transform.SetParent(playfieldGo.transform, false);
			lightGo.AddComponent<LightComponent>();
			var lightChildMr = AddStaticChild(lightGo.transform, "FauxBulb", mesh, mat, new Vector3(0.08f, 0f, 0.01f));

			var insertGo = new GameObject("InsertNode");
			insertGo.transform.SetParent(playfieldGo.transform, false);
			insertGo.AddComponent<InsertComponent>();
			insertGo.AddComponent<InsertLightComponent>();
			insertGo.GetComponent<MeshFilter>().sharedMesh = mesh;
			var insertMr = insertGo.GetComponent<MeshRenderer>();
			insertMr.sharedMaterial = mat;

			var flipperGo = new GameObject("FlipperNode");
			flipperGo.transform.SetParent(playfieldGo.transform, false);
			flipperGo.AddComponent<FlipperComponent>();
			var flipperMr = AddStaticChild(flipperGo.transform, "FlipperMesh", mesh, mat, new Vector3(0.09f, 0f, 0.01f));

			var bumperGo = new GameObject("BumperNode");
			bumperGo.transform.SetParent(playfieldGo.transform, false);
			bumperGo.AddComponent<BumperComponent>();
			var bumperMr = AddStaticChild(bumperGo.transform, "BumperCap", mesh, mat, new Vector3(0.10f, 0f, 0.01f));

			var deformableRubberGo = new GameObject("DeformableRubber");
			deformableRubberGo.transform.SetParent(playfieldGo.transform, false);
			deformableRubberGo.AddComponent<RubberComponent>();
			deformableRubberGo.AddComponent<RubberDeformationRenderer>();
			deformableRubberGo.AddComponent<MeshFilter>().sharedMesh = mesh;
			var deformableRubberMr = deformableRubberGo.AddComponent<MeshRenderer>();
			deformableRubberMr.sharedMaterial = mat;

			var slingshotArmMr = AddStaticChild(playfieldGo.transform, "SlingshotArm", mesh, mat, new Vector3(0.11f, 0f, 0.01f));
			var slingshotGo = new GameObject("SlingshotNode");
			slingshotGo.transform.SetParent(playfieldGo.transform, false);
			var slingshot = slingshotGo.AddComponent<SlingshotComponent>();
			slingshot.CoilArm = slingshotArmMr.gameObject;
			var slingshotMr = AddStaticChild(slingshotGo.transform, "SlingshotMesh", mesh, mat, new Vector3(0.12f, 0f, 0.01f));

			var dropTargetGo = new GameObject("DropTargetNode");
			dropTargetGo.transform.SetParent(playfieldGo.transform, false);
			dropTargetGo.AddComponent<DropTargetComponent>();
			var dropTargetMr = AddStaticChild(dropTargetGo.transform, "DropTargetMesh", mesh, mat, new Vector3(0.13f, 0f, 0.01f));

			var dmdGo = new GameObject("DmdNode");
			dmdGo.transform.SetParent(playfieldGo.transform, false);
			dmdGo.AddComponent<DotMatrixDisplayComponent>();
			dmdGo.AddComponent<MeshFilter>().sharedMesh = mesh;
			var dmdMr = dmdGo.AddComponent<MeshRenderer>();
			dmdMr.sharedMaterial = mat;

			var cabinetScreenTargetMr = AddStaticChild(playfieldGo.transform, "ScreenTarget", mesh, mat, new Vector3(0.14f, 0f, 0.01f));
			var cabinetScreenHideMr = AddStaticChild(playfieldGo.transform, "ScreenHideRoot", mesh, mat, new Vector3(0.15f, 0f, 0.01f));
			var cabinetScreenGo = new GameObject("CabinetScreen");
			cabinetScreenGo.transform.SetParent(playfieldGo.transform, false);
			var cabinetScreen = cabinetScreenGo.AddComponent<CabinetScreenComponent>();
			cabinetScreen.Target = cabinetScreenTargetMr;
			cabinetScreen.HideRoot = cabinetScreenHideMr.gameObject;

			var mpbMr = AddStaticChild(playfieldGo.transform, "MpbMesh", mesh, mat, new Vector3(0.16f, 0f, 0.01f));
			var mpb = new MaterialPropertyBlock();
			mpb.SetFloat("_TestProp", 1f);
			mpbMr.SetPropertyBlock(mpb);

			var scriptReferencedGoMr = AddStaticChild(playfieldGo.transform, "ScriptRefGo", mesh, mat, new Vector3(0.17f, 0f, 0.01f));
			var scriptReferencedRendererMr = AddStaticChild(playfieldGo.transform, "ScriptRefRenderer", mesh, mat, new Vector3(0.18f, 0f, 0.01f));
			var scriptReferencedNestedMr = AddStaticChild(playfieldGo.transform, "ScriptRefNested", mesh, mat, new Vector3(0.185f, 0f, 0.01f));
			var safeScriptHolder = new GameObject("SafeScriptHolder");
			safeScriptHolder.transform.SetParent(table.transform, false);
			var safeScript = safeScriptHolder.AddComponent<SafeReferencedTargetScript>();
			safeScript.ReferencedTarget = scriptReferencedGoMr.gameObject;
			safeScript.SetRenderer(scriptReferencedRendererMr);
			safeScript.SetNestedTarget(scriptReferencedNestedMr);

			var turntableDiscMr = AddStaticChild(playfieldGo.transform, "TurntableDisc", mesh, mat, new Vector3(0.19f, 0f, 0.01f));
			var turntableGo = new GameObject("TurntableNode");
			turntableGo.transform.SetParent(playfieldGo.transform, false);
			turntableGo.AddComponent<TurntableComponent>().RotationTarget = turntableDiscMr.transform;

			var disableBatchingMat = CreateSafeMaterial("ObjectSpaceMaterial");
			disableBatchingMat.SetOverrideTag("DisableBatching", "True");
			var disableBatchingMr1 = AddStaticChild(playfieldGo.transform, "ObjSpace1", mesh, disableBatchingMat, new Vector3(0.20f, 0f, 0.01f));
			var disableBatchingMr2 = AddStaticChild(playfieldGo.transform, "ObjSpace2", mesh, disableBatchingMat, new Vector3(0.21f, 0f, 0.01f));

			var transparentMat = CreateSafeMaterial("TransparentMaterial");
			transparentMat.renderQueue = (int)RenderQueue.Transparent;
			transparentMat.SetOverrideTag("RenderType", "Transparent");
			var transparentMr1 = AddStaticChild(playfieldGo.transform, "Trans1", mesh, transparentMat, new Vector3(0.22f, 0f, 0.01f));
			var transparentMr2 = AddStaticChild(playfieldGo.transform, "Trans2", mesh, transparentMat, new Vector3(0.23f, 0f, 0.01f));

			var result = StaticMeshConsolidator.Consolidate(table, new StaticMeshConsolidationOptions {
				CellSize = 1f,
				MarkNoLongerReadable = false,
			});

			Assert.That(result.ConsolidatedRenderers, Is.EqualTo(4), "Only the 4 proven-static renderers should merge.");
			Assert.That(result.CreatedChunks, Is.EqualTo(1));

			Assert.That(staticPlain1.enabled, Is.False);
			Assert.That(staticPlain2.enabled, Is.False);
			Assert.That(staticPrimMr.enabled, Is.False);
			Assert.That(staticRubberMr.enabled, Is.False);

			Assert.That(animatedMr.enabled, Is.True);
			Assert.That(motionMr.enabled, Is.True);
			Assert.That(kinematicMr.enabled, Is.True);
			Assert.That(lightChildMr.enabled, Is.True);
			Assert.That(insertMr.enabled, Is.True);
			Assert.That(flipperMr.enabled, Is.True);
			Assert.That(bumperMr.enabled, Is.True);
			Assert.That(deformableRubberMr.enabled, Is.True);
			Assert.That(slingshotArmMr.enabled, Is.True);
			Assert.That(slingshotMr.enabled, Is.True);
			Assert.That(dropTargetMr.enabled, Is.True);
			Assert.That(dmdMr.enabled, Is.True);
			Assert.That(cabinetScreenTargetMr.enabled, Is.True);
			Assert.That(cabinetScreenHideMr.enabled, Is.True);
			Assert.That(mpbMr.enabled, Is.True);
			Assert.That(scriptReferencedGoMr.enabled, Is.True);
			Assert.That(scriptReferencedRendererMr.enabled, Is.True);
			Assert.That(scriptReferencedNestedMr.enabled, Is.True);
			Assert.That(turntableDiscMr.enabled, Is.True);
			Assert.That(disableBatchingMr1.enabled, Is.True);
			Assert.That(disableBatchingMr2.enabled, Is.True);
			Assert.That(transparentMr1.enabled, Is.True);
			Assert.That(transparentMr2.enabled, Is.True);
			Assert.That(playfieldBoardMr.enabled, Is.True);
		}

		[Test]
		public void UnknownDescendantScriptWithoutContract_AbortsTableConsolidation()
		{
			var table = CreateTableRoot();
			var mat = CreateSafeMaterial("SharedMat");
			var mesh = CreateQuadMesh();

			var r1 = AddStaticChild(table.transform, "Static1", mesh, mat, new Vector3(0.01f, 0f, 0f));
			var r2 = AddStaticChild(table.transform, "Static2", mesh, mat, new Vector3(0.02f, 0f, 0f));

			var scriptGo = new GameObject("ArbitraryUserScript");
			scriptGo.transform.SetParent(table.transform, false);
			scriptGo.AddComponent<UncontractedCustomScript>();

			var result = StaticMeshConsolidator.Consolidate(table, new StaticMeshConsolidationOptions {
				CellSize = 1f,
				MarkNoLongerReadable = false,
			});

			Assert.That(result.ConsolidatedRenderers, Is.EqualTo(0));
			Assert.That(result.CreatedChunks, Is.EqualTo(0));
			Assert.That(result.AbortReason, Is.EqualTo($"unrecognized-component:{typeof(UncontractedCustomScript).FullName}"));
			Assert.That(r1.enabled, Is.True);
			Assert.That(r2.enabled, Is.True);
		}

		[Test]
		public void PackagedPlayfieldHierarchy_WithPlayfieldMeshCoordinatorsAudioAndLightGroup_ConsolidatesStaticChildrenOnly()
		{
			var table = CreateTableRoot("PackagedHierarchyTable");
			table.AddComponent<RollingSoundGraphOwner>();
			var mat = CreateSafeMaterial("SharedMat");
			var mesh = CreateQuadMesh();

			// Realistic packaged Playfield node carrying PlayfieldMesh, simulation, audio coordinators,
			// and its own board MeshRenderer (which must remain excluded while static children merge).
			var playfieldGo = new GameObject("Playfield");
			playfieldGo.transform.SetParent(table.transform, false);
			playfieldGo.AddComponent<PlayfieldComponent>();
			playfieldGo.AddComponent<PlayfieldColliderComponent>();
			playfieldGo.AddComponent<PlayfieldMeshComponent>();
			playfieldGo.AddComponent<PhysicsEngine>();
			playfieldGo.AddComponent<SimulationThreadComponent>();
			playfieldGo.AddComponent<CalloutCoordinator>();
			playfieldGo.AddComponent<MusicCoordinator>();
			playfieldGo.AddComponent<CollisionSoundComponent>();
			playfieldGo.AddComponent<RollingSoundSurfaceComponent>();
			playfieldGo.AddComponent<MeshFilter>().sharedMesh = mesh;
			var playfieldBoardMr = playfieldGo.AddComponent<MeshRenderer>();
			playfieldBoardMr.sharedMaterial = mat;

			// Leaf static meshes with pure audio components attached directly (common on walls/posts/ramps).
			var audioLeaf1 = AddStaticChild(playfieldGo.transform, "PostWithSound1", mesh, mat, new Vector3(0.01f, 0f, 0f));
			audioLeaf1.gameObject.AddComponent<CollisionSoundComponent>();
			audioLeaf1.gameObject.AddComponent<AudioSource>();
			var audioLeaf2 = AddStaticChild(playfieldGo.transform, "PostWithSound2", mesh, mat, new Vector3(0.02f, 0f, 0f));
			audioLeaf2.gameObject.AddComponent<HitSoundComponent>();

			// LightGroup folder containing both static fixture meshes and a dynamic LightComponent child.
			var lightGroupGo = new GameObject("LightGroupFolder");
			lightGroupGo.transform.SetParent(playfieldGo.transform, false);
			lightGroupGo.AddComponent<LightGroupComponent>();
			var fixture1 = AddStaticChild(lightGroupGo.transform, "StaticFixture1", mesh, mat, new Vector3(0.03f, 0f, 0f));
			var fixture2 = AddStaticChild(lightGroupGo.transform, "StaticFixture2", mesh, mat, new Vector3(0.04f, 0f, 0f));
			var dynamicLightGo = new GameObject("DynamicLamp");
			dynamicLightGo.transform.SetParent(lightGroupGo.transform, false);
			dynamicLightGo.AddComponent<LightComponent>();
			var dynamicLightMr = AddStaticChild(dynamicLightGo.transform, "LampBulb", mesh, mat, new Vector3(0.05f, 0f, 0f));

			var result = StaticMeshConsolidator.Consolidate(table, new StaticMeshConsolidationOptions {
				CellSize = 1f,
				MarkNoLongerReadable = false,
			});

			Assert.That(result.AbortReason, Is.Null);
			Assert.That(result.ConsolidatedRenderers, Is.EqualTo(4), "All 4 static child renderers must consolidate despite PlayfieldMesh/audio/LightGroup ancestors.");
			Assert.That(result.CreatedChunks, Is.EqualTo(1));
			Assert.That(audioLeaf1.enabled || audioLeaf2.enabled || fixture1.enabled || fixture2.enabled, Is.False);
			Assert.That(playfieldBoardMr.enabled, Is.True, "Playfield board renderer must stay excluded.");
			Assert.That(dynamicLightMr.enabled, Is.True, "Dynamic LightComponent child inside LightGroup must stay excluded.");
		}

		[Test]
		public void AuditedExternalPluginAllowlists_CoverRuntimePluginsAndReferenceScanTargetRenderers()
		{
			Assert.That(StaticMeshConsolidator.IsAuditedSafeExternalMonoBehaviourFullName("VisualPinball.Engine.DMD.Unity.DmdBridgePlayer"), Is.True);
			Assert.That(StaticMeshConsolidator.IsAuditedSafeExternalMonoBehaviourFullName("VisualPinball.Engine.DMD.Unity.InSceneDmdDestination+InSceneDmdFramePump"), Is.True);
			Assert.That(StaticMeshConsolidator.IsAuditedSafeExternalMonoBehaviourFullName("VisualPinball.Engine.PinUp.Unity.PinUpPlayerComponent"), Is.True);
			Assert.That(StaticMeshConsolidator.IsAuditedSafeExternalMonoBehaviourFullName("VisualPinball.Engine.PinUp.Unity.UnitySoundBank"), Is.True);
			Assert.That(StaticMeshConsolidator.IsAuditedSafeExternalMonoBehaviourFullName("UnityEngine.UI.RawImage"), Is.True);
			Assert.That(StaticMeshConsolidator.IsAuditedSafeExternalMonoBehaviourFullName("VisualPinball.Engine.Kiki.Unity.KikiGamelogicEngine"), Is.True);

			// Companion components that hold serialized Renderer references must NOT be blindly safe;
			// they must route through the reference scanner so their target renderers stay excluded.
			Assert.That(StaticMeshConsolidator.IsAuditedSafeExternalMonoBehaviourFullName("VisualPinball.Engine.PinUp.Unity.PinUpScreenComponent"), Is.False);
			Assert.That(StaticMeshConsolidator.IsAuditedReferenceScannedExternalMonoBehaviourFullName("VisualPinball.Engine.PinUp.Unity.PinUpScreenComponent"), Is.True);
			Assert.That(StaticMeshConsolidator.IsAuditedSafeExternalMonoBehaviourFullName("VisualPinball.Engine.Kiki.Unity.KikiLcdDisplayComponent"), Is.False);
			Assert.That(StaticMeshConsolidator.IsAuditedReferenceScannedExternalMonoBehaviourFullName("VisualPinball.Engine.Kiki.Unity.KikiLcdDisplayComponent"), Is.True);
			Assert.That(StaticMeshConsolidator.IsAuditedSafeExternalMonoBehaviourFullName("VisualPinball.Unity.WebShow.WebShowComponent"), Is.False);
			Assert.That(StaticMeshConsolidator.IsAuditedReferenceScannedExternalMonoBehaviourFullName("VisualPinball.Unity.WebShow.WebShowComponent"), Is.True);

			// Behavioral check: an external screen component NOT implementing IStaticBatchSafeComponent
			// must exclude its serialized target renderer while allowing unrelated static renderers to merge.
			var table = CreateTableRoot("ExternalRefScanTable");
			var mat = CreateSafeMaterial("SharedMat");
			var mesh = CreateQuadMesh();
			var boundScreenMr = AddStaticChild(table.transform, "BoundScreenMesh", mesh, mat, new Vector3(0.01f, 0f, 0f));
			var clean1 = AddStaticChild(table.transform, "Clean1", mesh, mat, new Vector3(0.02f, 0f, 0f));
			var clean2 = AddStaticChild(table.transform, "Clean2", mesh, mat, new Vector3(0.03f, 0f, 0f));

			var pluginGo = new GameObject("ExternalPluginScreen");
			pluginGo.transform.SetParent(table.transform, false);
			pluginGo.AddComponent<ExternalTargetScreenStub>().SetSurfaceRenderer(boundScreenMr);

			var blocked = StaticMeshConsolidator.Consolidate(table, new StaticMeshConsolidationOptions {
				CellSize = 1f,
				MarkNoLongerReadable = false,
			});
			Assert.That(blocked.ConsolidatedRenderers, Is.EqualTo(0));
			Assert.That(blocked.AbortReason, Is.EqualTo($"unrecognized-component:{typeof(ExternalTargetScreenStub).FullName}"));

			var scanned = StaticMeshConsolidator.Consolidate(table, new StaticMeshConsolidationOptions {
				CellSize = 1f,
				MarkNoLongerReadable = false,
				AdditionalReferenceScannedTypeFullNames = new HashSet<string>(StringComparer.Ordinal) {
					typeof(ExternalTargetScreenStub).FullName,
				},
			});
			Assert.That(scanned.AbortReason, Is.Null);
			Assert.That(scanned.ConsolidatedRenderers, Is.EqualTo(2));
			Assert.That(scanned.CreatedChunks, Is.EqualTo(1));
			Assert.That(boundScreenMr.enabled, Is.True, "Bound external screen target renderer must remain excluded.");
			Assert.That(clean1.enabled || clean2.enabled, Is.False, "Unrelated static pair must consolidate.");

			// Zero-chunk and inactive AbortReasons are consistently populated.
			var inactiveTable = CreateTableRoot("InactiveReasonTable");
			inactiveTable.SetActive(false);
			Assert.That(StaticMeshConsolidator.Consolidate(inactiveTable).AbortReason, Is.EqualTo("inactive-root"));

			var singleRendererTable = CreateTableRoot("SingleRendererTable");
			AddStaticChild(singleRendererTable.transform, "OnlyOne", mesh, mat);
			Assert.That(StaticMeshConsolidator.Consolidate(singleRendererTable).AbortReason, Is.EqualTo("fewer-than-2-renderers"));

			var allSingletonsTable = CreateTableRoot("AllSingletonsTable");
			AddStaticChild(allSingletonsTable.transform, "MatA", mesh, mat, new Vector3(0.01f, 0f, 0f));
			AddStaticChild(allSingletonsTable.transform, "MatB", mesh, CreateSafeMaterial("SecondMat"), new Vector3(0.02f, 0f, 0f));
			var singletonResult = StaticMeshConsolidator.Consolidate(allSingletonsTable, new StaticMeshConsolidationOptions {
				CellSize = 1f,
				MarkNoLongerReadable = false,
			});
			Assert.That(singletonResult.CreatedChunks, Is.EqualTo(0));
			Assert.That(singletonResult.AbortReason, Is.EqualTo("no-mergeable-chunks"));
		}

		[Test]
		public void StandalonePlayerRuntimeComponents_DoNotAbortConsolidation_WhileCustomSoundSubclassDoes()
		{
			var table = CreateTableRoot();
			// Standalone Player runtime components attached during launch/import/activation:
			table.AddComponent<PcmAudioRenderer>();
			table.AddComponent<BallRollerComponent>();
			var splineChild = new GameObject("SplineHelper");
			splineChild.transform.SetParent(table.transform, false);
			splineChild.AddComponent<SplineContainer>();
			var audioOutChild = new GameObject("AudioOut");
			audioOutChild.transform.SetParent(table.transform, false);
			audioOutChild.AddComponent<PcmAudioOutput>();

			var mat = CreateSafeMaterial("SharedMat");
			var mesh = CreateQuadMesh();
			var r1 = AddStaticChild(table.transform, "Static1", mesh, mat, new Vector3(0.01f, 0f, 0f));
			var r2 = AddStaticChild(table.transform, "Static2", mesh, mat, new Vector3(0.02f, 0f, 0f));

			var result = StaticMeshConsolidator.Consolidate(table, new StaticMeshConsolidationOptions {
				CellSize = 1f,
				MarkNoLongerReadable = false,
			});

			Assert.That(result.ConsolidatedRenderers, Is.EqualTo(2));
			Assert.That(result.CreatedChunks, Is.EqualTo(1));
			Assert.That(r1.enabled || r2.enabled, Is.False);

			// Unaudited custom subclass of SoundComponent must NOT bypass the opt-in contract.
			var table2 = CreateTableRoot("CustomSoundTable");
			var s1 = AddStaticChild(table2.transform, "Static1", mesh, mat, new Vector3(0.01f, 0f, 0f));
			var s2 = AddStaticChild(table2.transform, "Static2", mesh, mat, new Vector3(0.02f, 0f, 0f));
			var customSoundGo = new GameObject("CustomSound");
			customSoundGo.transform.SetParent(table2.transform, false);
			customSoundGo.AddComponent<CustomSoundSubclass>();

			var blocked = StaticMeshConsolidator.Consolidate(table2, new StaticMeshConsolidationOptions {
				CellSize = 1f,
				MarkNoLongerReadable = false,
			});
			Assert.That(blocked.ConsolidatedRenderers, Is.EqualTo(0));
			Assert.That(s1.enabled && s2.enabled, Is.True);
		}

		[Test]
		public void ChunkSpanningSmallReflectionProbe_AndWorldBoundsOverride_AndTransparentKeyword_AreRejected()
		{
			var table = CreateTableRoot();
			var mat = CreateSafeMaterial("SharedMat");
			var mesh = CreateQuadMesh("TinyQuad", size: 0.02f);

			// Rotate table root 45 deg around Y so scope-local AABB vs world-space AABB differs on diagonals.
			table.transform.rotation = Quaternion.Euler(0f, 45f, 0f);

			// Unaffected clean static pair far from the probe: proves consolidation actually ran and did not abort.
			var clean1 = AddStaticChild(table.transform, "CleanFar1", mesh, mat, new Vector3(3.01f, 0f, 0f));
			var clean2 = AddStaticChild(table.transform, "CleanFar2", mesh, mat, new Vector3(3.03f, 0f, 0f));

			// Two meshes on opposite ends of a scope-local diagonal whose rotated scope-to-world AABB
			// expands across a small reflection probe offset along +Z, even though the naive world-space
			// union of the two sources does NOT intersect the probe.
			var smallProbeGo = Track(new GameObject("SmallCenterProbe"));
			smallProbeGo.transform.position = table.transform.TransformPoint(new Vector3(0.50f, 0.01f, 0.50f)) + Vector3.forward * 0.10f;
			var smallProbe = smallProbeGo.AddComponent<ReflectionProbe>();
			smallProbe.size = new Vector3(0.10f, 0.10f, 0.10f);

			var leftOfProbe = AddStaticChild(table.transform, "LeftOfProbe", mesh, mat, new Vector3(0.30f, 0f, 0.30f));
			var rightOfProbe = AddStaticChild(table.transform, "RightOfProbe", mesh, mat, new Vector3(0.70f, 0f, 0.70f));

			// Assert fixture precondition: probe lies outside the naive world-space source union,
			// but inside the transformed scope-local chunk AABB.
			var oldWorldUnion = leftOfProbe.bounds;
			oldWorldUnion.Encapsulate(rightOfProbe.bounds);
			Assert.That(smallProbe.bounds.Intersects(oldWorldUnion), Is.False,
				"Fixture precondition: probe must not intersect naive world-space union of the two sources.");

			var scopeMin = new Vector3(0.29f, -0.01f, 0.30f);
			var scopeMax = new Vector3(0.71f, 0.01f, 0.70f);
			var scopeCenter = (scopeMin + scopeMax) * 0.5f;
			var scopeExtents = (scopeMax - scopeMin) * 0.5f;
			var m = table.transform.localToWorldMatrix;
			var worldExtents = new Vector3(
				math.abs(m.m00) * scopeExtents.x + math.abs(m.m01) * scopeExtents.y + math.abs(m.m02) * scopeExtents.z,
				math.abs(m.m10) * scopeExtents.x + math.abs(m.m11) * scopeExtents.y + math.abs(m.m12) * scopeExtents.z,
				math.abs(m.m20) * scopeExtents.x + math.abs(m.m21) * scopeExtents.y + math.abs(m.m22) * scopeExtents.z);
			var rotatedChunkWorldBounds = new Bounds(m.MultiplyPoint3x4(scopeCenter), worldExtents * 2f);
			Assert.That(smallProbe.bounds.Intersects(rotatedChunkWorldBounds), Is.True,
				"Fixture precondition: probe must intersect the rotated scope-local chunk AABB transformed to world space.");

			// World bounds override (without modifying localBounds) must be excluded.
			var worldBoundsOverride1 = AddStaticChild(table.transform, "WorldBounds1", mesh, mat, new Vector3(0.05f, 0f, 0f));
			var worldBoundsOverride2 = AddStaticChild(table.transform, "WorldBounds2", mesh, mat, new Vector3(0.06f, 0f, 0f));
			worldBoundsOverride1.bounds = new Bounds(new Vector3(0.05f, 0f, 0f), new Vector3(0.3f, 0.3f, 0.3f));
			worldBoundsOverride2.bounds = new Bounds(new Vector3(0.06f, 0f, 0f), new Vector3(0.3f, 0.3f, 0.3f));

			// Material with _SURFACE_TYPE_TRANSPARENT keyword enabled must be rejected even if queue is Geometry.
			var kwTransMat = CreateSafeMaterial("KeywordTransparent");
			kwTransMat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
			Assert.That(StaticMeshConsolidator.IsMaterialSafeForConsolidation(kwTransMat), Is.False);
			var kwTrans1 = AddStaticChild(table.transform, "KwTrans1", mesh, kwTransMat, new Vector3(0.10f, 0f, 0f));
			var kwTrans2 = AddStaticChild(table.transform, "KwTrans2", mesh, kwTransMat, new Vector3(0.11f, 0f, 0f));

			var result = StaticMeshConsolidator.Consolidate(table, new StaticMeshConsolidationOptions {
				CellSize = 1f,
				MarkNoLongerReadable = false,
			});

			Assert.That(result.ConsolidatedRenderers, Is.EqualTo(2), "Unaffected static pair must consolidate while rejected cases stay enabled.");
			Assert.That(result.CreatedChunks, Is.EqualTo(1));
			Assert.That(clean1.enabled || clean2.enabled, Is.False);
			Assert.That(leftOfProbe.enabled && rightOfProbe.enabled, Is.True);
			Assert.That(worldBoundsOverride1.enabled && worldBoundsOverride2.enabled, Is.True);
			Assert.That(kwTrans1.enabled && kwTrans2.enabled, Is.True);
		}

		[Test]
		public void UnauditedSubclassOfSpecializedComponent_AbortsTableConsolidation()
		{
			var mat = CreateSafeMaterial("SharedMat");
			var mesh = CreateQuadMesh();
			var subTable = CreateTableRoot("SubclassTable");
			var sub1 = AddStaticChild(subTable.transform, "S1", mesh, mat, new Vector3(0.01f, 0f, 0f));
			var sub2 = AddStaticChild(subTable.transform, "S2", mesh, mat, new Vector3(0.02f, 0f, 0f));
			var subCompGo = new GameObject("CustomScreen");
			subCompGo.transform.SetParent(subTable.transform, false);
			subCompGo.AddComponent<CustomCabinetScreenSubclass>();

			var subResult = StaticMeshConsolidator.Consolidate(subTable, new StaticMeshConsolidationOptions { CellSize = 1f, MarkNoLongerReadable = false });
			Assert.That(subResult.ConsolidatedRenderers, Is.EqualTo(0));
			Assert.That(sub1.enabled && sub2.enabled, Is.True);
		}

		[Test]
		public void OptInScript_SerializeReferenceAndCyclicList_ExcludesTargetWithoutOverflow()
		{
			var mat = CreateSafeMaterial("SharedMat");
			var mesh = CreateQuadMesh();
			var refTable = CreateTableRoot("SerializeRefTable");
			var clean1 = AddStaticChild(refTable.transform, "Clean1", mesh, mat, new Vector3(0.01f, 0f, 0f));
			var clean2 = AddStaticChild(refTable.transform, "Clean2", mesh, mat, new Vector3(0.02f, 0f, 0f));
			var managedTarget = AddStaticChild(refTable.transform, "ManagedTarget", mesh, mat, new Vector3(0.03f, 0f, 0f));
			var holderGo = new GameObject("ManagedRefHolder");
			holderGo.transform.SetParent(refTable.transform, false);
			holderGo.AddComponent<SerializeRefAndCyclicListScript>().Configure(managedTarget);

			var refResult = StaticMeshConsolidator.Consolidate(refTable, new StaticMeshConsolidationOptions { CellSize = 1f, MarkNoLongerReadable = false });
			Assert.That(refResult.ConsolidatedRenderers, Is.EqualTo(2));
			Assert.That(clean1.enabled || clean2.enabled, Is.False);
			Assert.That(managedTarget.enabled, Is.True);
		}

		[Test]
		public void OptInScript_ExcessiveGraphDepth_FailsClosed()
		{
			var mat = CreateSafeMaterial("SharedMat");
			var mesh = CreateQuadMesh();
			var deepTable = CreateTableRoot("DeepGraphTable");
			var d1 = AddStaticChild(deepTable.transform, "D1", mesh, mat, new Vector3(0.01f, 0f, 0f));
			var d2 = AddStaticChild(deepTable.transform, "D2", mesh, mat, new Vector3(0.02f, 0f, 0f));
			var deepGo = new GameObject("DeepHolder");
			deepGo.transform.SetParent(deepTable.transform, false);
			var deepScript = deepGo.AddComponent<DeepGraphScript>();
			var cur = new DeepNode();
			deepScript.Root = cur;
			for (var i = 0; i < 6; i++) {
				cur.Child = new DeepNode();
				cur = cur.Child;
			}

			var deepResult = StaticMeshConsolidator.Consolidate(deepTable, new StaticMeshConsolidationOptions { CellSize = 1f, MarkNoLongerReadable = false });
			Assert.That(deepResult.ConsolidatedRenderers, Is.EqualTo(0));
			Assert.That(d1.enabled && d2.enabled, Is.True);
		}

		[Test]
		public void OptInScript_DirectMeshExternalFilterColliderAndScriptableObject_ExcludeSharedMeshes()
		{
			var mat = CreateSafeMaterial("SharedMat");
			var table = CreateTableRoot("SharedMeshAliasTable");
			var directMesh = CreateQuadMesh("DirectMesh");
			var filterSharedMesh = CreateQuadMesh("FilterSharedMesh");
			var colliderSharedMesh = CreateQuadMesh("ColliderSharedMesh");
			var assetSharedMesh = CreateQuadMesh("AssetSharedMesh");
			var otherMesh = CreateQuadMesh("OtherStaticMesh");

			var externalGo = Track(new GameObject("ExternalMeshHosts"));
			var externalFilter = externalGo.AddComponent<MeshFilter>();
			externalFilter.sharedMesh = filterSharedMesh;
			var externalCollider = externalGo.AddComponent<MeshCollider>();
			externalCollider.sharedMesh = colliderSharedMesh;
			var settingsAsset = Track(ScriptableObject.CreateInstance<MeshSettingsAsset>());
			settingsAsset.TargetMesh = assetSharedMesh;

			var dm1 = AddStaticChild(table.transform, "Dm1", directMesh, mat, new Vector3(0.01f, 0f, 0f));
			var dm2 = AddStaticChild(table.transform, "Dm2", directMesh, mat, new Vector3(0.02f, 0f, 0f));
			var mf1 = AddStaticChild(table.transform, "Mf1", filterSharedMesh, mat, new Vector3(0.03f, 0f, 0f));
			var mf2 = AddStaticChild(table.transform, "Mf2", filterSharedMesh, mat, new Vector3(0.04f, 0f, 0f));
			var mc1 = AddStaticChild(table.transform, "Mc1", colliderSharedMesh, mat, new Vector3(0.05f, 0f, 0f));
			var mc2 = AddStaticChild(table.transform, "Mc2", colliderSharedMesh, mat, new Vector3(0.06f, 0f, 0f));
			var so1 = AddStaticChild(table.transform, "So1", assetSharedMesh, mat, new Vector3(0.07f, 0f, 0f));
			var so2 = AddStaticChild(table.transform, "So2", assetSharedMesh, mat, new Vector3(0.08f, 0f, 0f));
			var ok1 = AddStaticChild(table.transform, "Ok1", otherMesh, mat, new Vector3(0.09f, 0f, 0f));
			var ok2 = AddStaticChild(table.transform, "Ok2", otherMesh, mat, new Vector3(0.10f, 0f, 0f));

			var holder = new GameObject("MeshAliasHolder");
			holder.transform.SetParent(table.transform, false);
			var script = holder.AddComponent<MeshAndUnityEventScript>();
			script.ReferencedMesh = directMesh;
			script.ReferencedMeshFilter = externalFilter;
			script.ReferencedMeshCollider = externalCollider;
			script.SettingsAsset = settingsAsset;

			var result = StaticMeshConsolidator.Consolidate(table, new StaticMeshConsolidationOptions { CellSize = 1f, MarkNoLongerReadable = false });
			Assert.That(result.ConsolidatedRenderers, Is.EqualTo(2));
			Assert.That(dm1.enabled && dm2.enabled, Is.True, "Direct Mesh reference siblings must stay excluded.");
			Assert.That(mf1.enabled && mf2.enabled, Is.True, "External MeshFilter.sharedMesh siblings must stay excluded.");
			Assert.That(mc1.enabled && mc2.enabled, Is.True, "External MeshCollider.sharedMesh siblings must stay excluded.");
			Assert.That(so1.enabled && so2.enabled, Is.True, "ScriptableObject-referenced Mesh siblings must stay excluded.");
			Assert.That(ok1.enabled || ok2.enabled, Is.False);
		}

		[Test]
		public void OptInScript_DictionaryEntriesAndDeclaredFields_AreBothScanned()
		{
			var mat = CreateSafeMaterial("SharedMat");
			var fallbackMesh = CreateQuadMesh("DictFallbackMesh");
			var otherMesh = CreateQuadMesh("DictOtherMesh");
			var table = CreateTableRoot("DictionaryTable");

			var entryTarget = AddStaticChild(table.transform, "EntryTarget", otherMesh, mat, new Vector3(0.01f, 0f, 0f));
			var fb1 = AddStaticChild(table.transform, "Fb1", fallbackMesh, mat, new Vector3(0.02f, 0f, 0f));
			var fb2 = AddStaticChild(table.transform, "Fb2", fallbackMesh, mat, new Vector3(0.03f, 0f, 0f));
			var ok1 = AddStaticChild(table.transform, "Ok1", otherMesh, mat, new Vector3(0.04f, 0f, 0f));
			var ok2 = AddStaticChild(table.transform, "Ok2", otherMesh, mat, new Vector3(0.05f, 0f, 0f));

			var holder = new GameObject("DictHolder");
			holder.transform.SetParent(table.transform, false);
			var script = holder.AddComponent<DictionaryHolderScript>();
			script.Targets["door"] = entryTarget.gameObject;
			script.Targets.SetFallbackMesh(fallbackMesh);

			var result = StaticMeshConsolidator.Consolidate(table, new StaticMeshConsolidationOptions { CellSize = 1f, MarkNoLongerReadable = false });
			Assert.That(result.ConsolidatedRenderers, Is.EqualTo(2));
			Assert.That(entryTarget.enabled, Is.True, "Dictionary value target must stay excluded.");
			Assert.That(fb1.enabled && fb2.enabled, Is.True, "Serialized field declared on dictionary subclass must stay excluded.");
			Assert.That(ok1.enabled || ok2.enabled, Is.False);
		}

		[Test]
		public void OptInScript_PopulatedUnityEvent_AbortsConsolidation()
		{
			var mat = CreateSafeMaterial("SharedMat");
			var mesh = CreateQuadMesh();
			var eventTable = CreateTableRoot("UnityEventTable");
			var ev1 = AddStaticChild(eventTable.transform, "Ev1", mesh, mat, new Vector3(0.01f, 0f, 0f));
			var ev2 = AddStaticChild(eventTable.transform, "Ev2", mesh, mat, new Vector3(0.02f, 0f, 0f));
			var eventHolder = new GameObject("EventHolder");
			eventHolder.transform.SetParent(eventTable.transform, false);
			var eventScript = eventHolder.AddComponent<MeshAndUnityEventScript>();
			UnityEditor.Events.UnityEventTools.AddBoolPersistentListener(eventScript.OnTriggered, ev1.gameObject.SetActive, false);

			var eventResult = StaticMeshConsolidator.Consolidate(eventTable, new StaticMeshConsolidationOptions { CellSize = 1f, MarkNoLongerReadable = false });
			Assert.That(eventResult.ConsolidatedRenderers, Is.EqualTo(0));
			Assert.That(ev1.enabled && ev2.enabled, Is.True);
		}

		[Test]
		public void OptInScript_ExposedReference_FailsClosed()
		{
			var mat = CreateSafeMaterial("SharedMat");
			var mesh = CreateQuadMesh();
			var exposedTable = CreateTableRoot("ExposedRefTable");
			var ex1 = AddStaticChild(exposedTable.transform, "Ex1", mesh, mat, new Vector3(0.01f, 0f, 0f));
			var ex2 = AddStaticChild(exposedTable.transform, "Ex2", mesh, mat, new Vector3(0.02f, 0f, 0f));
			var exposedHolder = new GameObject("ExposedHolder");
			exposedHolder.transform.SetParent(exposedTable.transform, false);
			exposedHolder.AddComponent<ExposedRefScript>().DynamicTarget = new ExposedReference<GameObject> { defaultValue = ex1.gameObject };

			var exposedResult = StaticMeshConsolidator.Consolidate(exposedTable, new StaticMeshConsolidationOptions { CellSize = 1f, MarkNoLongerReadable = false });
			Assert.That(exposedResult.ConsolidatedRenderers, Is.EqualTo(0));
			Assert.That(ex1.enabled && ex2.enabled, Is.True);
		}

		[Test]
		public void OptInScript_LazyLoadReference_FailsClosed()
		{
			var mat = CreateSafeMaterial("SharedMat");
			var mesh = CreateQuadMesh();
			var persistentMesh = Object.Instantiate(mesh);
			persistentMesh.name = "PersistentLazyTestMesh";
			var assetPath = UnityEditor.AssetDatabase.GenerateUniqueAssetPath("Assets/StaticMeshConsolidatorLazyTestMesh.asset");
			UnityEditor.AssetDatabase.CreateAsset(persistentMesh, assetPath);
			try {
				var lazyTable = CreateTableRoot("LazyLoadRefTable");
				var lz1 = AddStaticChild(lazyTable.transform, "Lz1", mesh, mat, new Vector3(0.01f, 0f, 0f));
				var lz2 = AddStaticChild(lazyTable.transform, "Lz2", mesh, mat, new Vector3(0.02f, 0f, 0f));
				var lazyHolder = new GameObject("LazyHolder");
				lazyHolder.transform.SetParent(lazyTable.transform, false);
				lazyHolder.AddComponent<LazyLoadRefScript>().LazyMesh = new LazyLoadReference<Mesh>(persistentMesh);

				var lazyResult = StaticMeshConsolidator.Consolidate(lazyTable, new StaticMeshConsolidationOptions { CellSize = 1f, MarkNoLongerReadable = false });
				Assert.That(lazyResult.ConsolidatedRenderers, Is.EqualTo(0));
				Assert.That(lz1.enabled && lz2.enabled, Is.True);
			} finally {
				UnityEditor.AssetDatabase.DeleteAsset(assetPath);
			}
		}

		[Test]
		public void OptInScript_RootRendererReference_AbortsConsolidation()
		{
			var mat = CreateSafeMaterial("SharedMat");
			var mesh = CreateQuadMesh();
			var rootRefTable = CreateTableRoot("RootRendererRefTable");
			rootRefTable.AddComponent<MeshFilter>().sharedMesh = mesh;
			var rootRenderer = rootRefTable.AddComponent<MeshRenderer>();
			rootRenderer.sharedMaterial = mat;
			var rr1 = AddStaticChild(rootRefTable.transform, "Rr1", mesh, mat, new Vector3(0.01f, 0f, 0f));
			var rr2 = AddStaticChild(rootRefTable.transform, "Rr2", mesh, mat, new Vector3(0.02f, 0f, 0f));
			var rootRefHolder = new GameObject("RootRefHolder");
			rootRefHolder.transform.SetParent(rootRefTable.transform, false);
			rootRefHolder.AddComponent<MeshAndUnityEventScript>().ReferencedRenderer = rootRenderer;

			var rootRefResult = StaticMeshConsolidator.Consolidate(rootRefTable, new StaticMeshConsolidationOptions { CellSize = 1f, MarkNoLongerReadable = false });
			Assert.That(rootRefResult.ConsolidatedRenderers, Is.EqualTo(0));
			Assert.That(rr1.enabled && rr2.enabled, Is.True);
		}

		[Test]
		public void UrpForwardPipelineGuard_RequiresResolvedDeferredOrClusteredModeOnEverySlot()
		{
			var deferred = new MockUrpRenderer { renderingModeActual = "Deferred" };
			var forwardPlus = new MockUrpRenderer { renderingModeActual = "ForwardPlus" };
			var deferredPlus = new MockUrpRenderer { renderingModeActual = "DeferredPlus" };
			var forward = new MockUrpRenderer { renderingModeActual = "Forward" };
			var unknown = new MockUrpRenderer { renderingModeActual = "ExperimentalCustom" };
			var dataDeferred = new MockUrpRendererData { renderingMode = "Deferred" };

			// All configured slots resolve to allowed live modes -> allowed (returns false = NOT classic Forward).
			var allSafe = new MockUrpAsset(
				deferred,
				new object[] { dataDeferred, dataDeferred, dataDeferred },
				new object[] { deferred, forwardPlus, deferredPlus },
				i => i == 0 ? deferred : i == 1 ? forwardPlus : deferredPlus);
			Assert.That(StaticMeshConsolidator.IsUrpPipelineAssetClassicForwardOrUnresolved(allSafe), Is.False);

			// Derived URP asset subclass finds private base-class fields and resolves slots cleanly.
			var derivedSafe = new DerivedMockUrpAsset(
				deferred,
				new object[] { dataDeferred },
				new object[] { deferred },
				_ => deferred);
			Assert.That(StaticMeshConsolidator.IsUrpPipelineAssetClassicForwardOrUnresolved(derivedSafe), Is.False);

			// Additional lights disabled -> allowed regardless of renderer mode.
			var lightsDisabled = new MockUrpAsset(
				forward,
				new object[] { dataDeferred },
				new object[] { forward },
				_ => forward) {
				additionalLightsRenderingMode = "Disabled",
			};
			Assert.That(StaticMeshConsolidator.IsUrpPipelineAssetClassicForwardOrUnresolved(lightsDisabled), Is.False);

			// Override slot resolves to Forward via GetRenderer(i) even when cached m_Renderers looks safe -> rejected.
			var forwardOverride = new MockUrpAsset(
				deferred,
				new object[] { dataDeferred, dataDeferred },
				new object[] { deferred, deferred },
				i => i == 0 ? deferred : forward);
			Assert.That(StaticMeshConsolidator.IsUrpPipelineAssetClassicForwardOrUnresolved(forwardOverride), Is.True);

			// Configured Deferred slot whose GetRenderer(i) returns null -> fail closed (returns true).
			var unresolvedSlot = new MockUrpAsset(
				deferred,
				new object[] { dataDeferred, dataDeferred },
				new object[] { deferred, deferred },
				i => i == 0 ? deferred : null);
			Assert.That(StaticMeshConsolidator.IsUrpPipelineAssetClassicForwardOrUnresolved(unresolvedSlot), Is.True);

			// Unknown enum value on live GetRenderer(i) even when cached m_Renderers looks safe -> fail closed.
			var unknownMode = new MockUrpAsset(
				deferred,
				new object[] { dataDeferred, dataDeferred },
				new object[] { deferred, deferred },
				i => i == 0 ? deferred : unknown);
			Assert.That(StaticMeshConsolidator.IsUrpPipelineAssetClassicForwardOrUnresolved(unknownMode), Is.True);

			// Missing m_RendererDataList -> fail closed (returns true).
			var missingDataList = new MockUrpAssetWithoutDataList { scriptableRenderer = deferred };
			Assert.That(StaticMeshConsolidator.IsUrpPipelineAssetClassicForwardOrUnresolved(missingDataList), Is.True);
		}

		[Test]
		public void MultiSubmeshVertexBudgetSplit_RecoversValidPairsAndExercisesChunkShrinkCascade()
		{
			var table = CreateTableRoot("ChainTable");
			var mat0 = CreateSafeMaterial("Mat0");
			var mat1 = CreateSafeMaterial("Mat1");
			var matCascade = CreateSafeMaterial("MatCascade");

			// Two-submesh mesh: 3 verts per submesh (6 total).
			var twoSubMesh = Track(new Mesh { name = "TwoSub" });
			twoSubMesh.vertices = new[] {
				new Vector3(0f, 0f, 0f), new Vector3(0f, 0.02f, 0f), new Vector3(0.02f, 0f, 0f),
				new Vector3(0.03f, 0f, 0f), new Vector3(0.03f, 0.02f, 0f), new Vector3(0.05f, 0f, 0f),
			};
			twoSubMesh.subMeshCount = 2;
			twoSubMesh.SetIndices(new[] { 0, 1, 2 }, MeshTopology.Triangles, 0, calculateBounds: false);
			twoSubMesh.SetIndices(new[] { 3, 4, 5 }, MeshTopology.Triangles, 1, calculateBounds: true);

			var singleTriMesh = Track(new Mesh { name = "SingleTri" });
			singleTriMesh.vertices = new[] {
				new Vector3(0f, 0f, 0f), new Vector3(0f, 0.02f, 0f), new Vector3(0.02f, 0f, 0f),
			};
			singleTriMesh.SetIndices(new[] { 0, 1, 2 }, MeshTopology.Triangles, 0, calculateBounds: true);

			// Scenario A (immediate eviction recovery):
			// Bucket mat0 has [S, T, A] (cap=6 -> [S, T] packed, A evicted immediately!)
			// Bucket mat1 has [A, B, C] (with A already evicted, [B, C] packs cleanly instead of stranding C!)
			var s = AddStaticChild(table.transform, "S", singleTriMesh, mat0, new Vector3(0.01f, 0f, 0f));
			var t = AddStaticChild(table.transform, "T", singleTriMesh, mat0, new Vector3(0.02f, 0f, 0f));
			var a = AddStaticChild(table.transform, "A", twoSubMesh, mat0, new Vector3(0.03f, 0f, 0f));
			a.sharedMaterials = new[] { mat0, mat1 };
			var b = AddStaticChild(table.transform, "B", singleTriMesh, mat1, new Vector3(0.04f, 0f, 0f));
			var c = AddStaticChild(table.transform, "C", singleTriMesh, mat1, new Vector3(0.05f, 0f, 0f));

			// Scenario B (chunk-shrink cascade on already-packed chunk):
			// Create Y, U, V, X in that order so bucket matCascade is created first (on Y) and receives [Y, X]
			// as a 2-member chunk, while later bucket matSplit receives [U, V, X] (cap=6 -> [U, V] packed,
			// X evicted -> shrinks [Y, X] chunk to liveCount 1 -> cascade-evicts Y!).
			var matSplit = CreateSafeMaterial("MatSplit");
			var y = AddStaticChild(table.transform, "Y", singleTriMesh, matCascade, new Vector3(0.06f, 0f, 0f));
			var u = AddStaticChild(table.transform, "U", singleTriMesh, matSplit, new Vector3(0.07f, 0f, 0f));
			var v = AddStaticChild(table.transform, "V", singleTriMesh, matSplit, new Vector3(0.08f, 0f, 0f));
			var x = AddStaticChild(table.transform, "X", twoSubMesh, matCascade, new Vector3(0.09f, 0f, 0f));
			x.sharedMaterials = new[] { matCascade, matSplit };

			var result = StaticMeshConsolidator.Consolidate(table, new StaticMeshConsolidationOptions {
				CellSize = 2f,
				MaxVerticesPerChunk = 6,
				MarkNoLongerReadable = false,
			});

			// [S, T], [B, C], and [U, V] all consolidate (6 renderers -> 3 chunks); A, X, and Y stay enabled!
			Assert.That(result.ConsolidatedRenderers, Is.EqualTo(6));
			Assert.That(result.CreatedChunks, Is.EqualTo(3));
			Assert.That(result.SkippedSingletons, Is.EqualTo(3));
			Assert.That(s.enabled || t.enabled || b.enabled || c.enabled || u.enabled || v.enabled, Is.False);
			Assert.That(a.enabled, Is.True, "A was evicted by mat0 split and must stay enabled.");
			Assert.That(x.enabled, Is.True, "X was evicted by matSplit split and must stay enabled.");
			Assert.That(y.enabled, Is.True, "Y's chunk [X,Y] shrank to 1 when X was evicted and must cascade-evict Y.");
		}

		[Test]
		public void ExtraMaterialSlotsOverridesLodAndProbeBoundaries_AreExcludedSafely()
		{
			var table = CreateTableRoot();
			var mat = CreateSafeMaterial("BaseMat");
			var overlayMat = CreateSafeMaterial("OverlayMat");
			var mesh = CreateQuadMesh("SmallQuad", size: 0.04f);

			// Two clean static renderers (should merge).
			var clean1 = AddStaticChild(table.transform, "Clean1", mesh, mat, new Vector3(0.05f, 0f, 0.05f));
			var clean2 = AddStaticChild(table.transform, "Clean2", mesh, mat, new Vector3(0.10f, 0f, 0.05f));

			// Extra material slot on single-submesh renderer (Unity draws extra pass over last submesh -> must exclude).
			var extraSlot1 = AddStaticChild(table.transform, "ExtraSlot1", mesh, mat, new Vector3(0.12f, 0f, 0.05f));
			extraSlot1.sharedMaterials = new[] { mat, overlayMat };
			var extraSlot2 = AddStaticChild(table.transform, "ExtraSlot2", mesh, mat, new Vector3(0.14f, 0f, 0.05f));
			extraSlot2.sharedMaterials = new[] { mat, overlayMat };

			// Additional vertex streams override -> must exclude.
			var streamMesh = CreateQuadMesh("StreamOverride", size: 0.04f);
			var streamMr1 = AddStaticChild(table.transform, "Stream1", mesh, mat, new Vector3(0.15f, 0f, 0.05f));
			var streamMr2 = AddStaticChild(table.transform, "Stream2", mesh, mat, new Vector3(0.16f, 0f, 0.05f));
			streamMr1.additionalVertexStreams = streamMesh;
			streamMr2.additionalVertexStreams = streamMesh;

			// Authored localBounds override -> must exclude.
			var boundsMr1 = AddStaticChild(table.transform, "CustomBounds1", mesh, mat, new Vector3(0.17f, 0f, 0.05f));
			var boundsMr2 = AddStaticChild(table.transform, "CustomBounds2", mesh, mat, new Vector3(0.18f, 0f, 0.05f));
			boundsMr1.localBounds = new Bounds(Vector3.zero, new Vector3(0.2f, 0.2f, 0.2f));
			boundsMr2.localBounds = new Bounds(Vector3.zero, new Vector3(0.2f, 0.2f, 0.2f));

			// LODGroup membership referencing a sibling renderer (not necessarily a child of LODGroup) -> must exclude.
			var lodMember1 = AddStaticChild(table.transform, "LodMember1", mesh, mat, new Vector3(0.19f, 0f, 0.05f));
			var lodMember2 = AddStaticChild(table.transform, "LodMember2", mesh, mat, new Vector3(0.20f, 0f, 0.05f));
			var lodHolder = new GameObject("LodHolder");
			lodHolder.transform.SetParent(table.transform, false);
			var lodGroup = lodHolder.AddComponent<LODGroup>();
			lodGroup.SetLODs(new[] { new LOD(0.1f, new Renderer[] { lodMember1, lodMember2 }) });

			// Oversized source exceeding MaxSourceBoundsExtent -> must stay unmerged.
			var giantMesh = CreateQuadMesh("GiantQuad", size: 1.5f);
			var giant1 = AddStaticChild(table.transform, "Giant1", giantMesh, mat, new Vector3(0.05f, 0f, 0.05f));
			var giant2 = AddStaticChild(table.transform, "Giant2", giantMesh, mat, new Vector3(0.06f, 0f, 0.05f));

			// Reflection probe boundary straddling -> must exclude straddler; different probe boxes must not merge.
			var probeGo = Track(new GameObject("TestReflectionProbe"));
			probeGo.transform.position = new Vector3(5f, 0f, 0f);
			var probe = probeGo.AddComponent<ReflectionProbe>();
			probe.size = new Vector3(2f, 2f, 2f); // X in [4, 6]
			var straddler1 = AddStaticChild(table.transform, "ProbeStraddler1", mesh, mat, new Vector3(3.98f, 0f, 0f));
			var straddler2 = AddStaticChild(table.transform, "ProbeStraddler2", mesh, mat, new Vector3(3.99f, 0f, 0f));

			var result = StaticMeshConsolidator.Consolidate(table, new StaticMeshConsolidationOptions {
				CellSize = 0.5f,
				MaxSourceBoundsExtent = 0.75f,
				MarkNoLongerReadable = false,
			});

			Assert.That(result.ConsolidatedRenderers, Is.EqualTo(2));
			Assert.That(clean1.enabled, Is.False);
			Assert.That(clean2.enabled, Is.False);
			Assert.That(extraSlot1.enabled && extraSlot2.enabled, Is.True);
			Assert.That(streamMr1.enabled && streamMr2.enabled, Is.True);
			Assert.That(boundsMr1.enabled && boundsMr2.enabled, Is.True);
			Assert.That(lodMember1.enabled && lodMember2.enabled, Is.True);
			Assert.That(giant1.enabled && giant2.enabled, Is.True);
			Assert.That(straddler1.enabled && straddler2.enabled, Is.True);
		}

		[Test]
		public void SpatialChunkingAndRenderStateBucketing_SeparatesDistinctStatesAndCells_UsesUInt32Over65535()
		{
			var table = CreateTableRoot();
			var matA = CreateSafeMaterial("MatA");
			var matB = CreateSafeMaterial("MatB");
			var quad = CreateQuadMesh();

			// Bucket 1: cell (0,0,0), matA, Shadows On
			var a1 = AddStaticChild(table.transform, "A1", quad, matA, new Vector3(0.05f, 0f, 0.05f));
			var a2 = AddStaticChild(table.transform, "A2", quad, matA, new Vector3(0.10f, 0f, 0.05f));

			// Bucket 2: cell (2,0,0), matA, Shadows On (different spatial cell)
			var aFar1 = AddStaticChild(table.transform, "AFar1", quad, matA, new Vector3(0.80f, 0f, 0.05f));
			var aFar2 = AddStaticChild(table.transform, "AFar2", quad, matA, new Vector3(0.85f, 0f, 0.05f));

			// Bucket 3: cell (0,0,0), matA, ShadowCastingMode.Off
			var noShadow1 = AddStaticChild(table.transform, "NoShadow1", quad, matA, new Vector3(0.06f, 0f, 0.06f));
			var noShadow2 = AddStaticChild(table.transform, "NoShadow2", quad, matA, new Vector3(0.07f, 0f, 0.06f));
			noShadow1.shadowCastingMode = ShadowCastingMode.Off;
			noShadow2.shadowCastingMode = ShadowCastingMode.Off;

			// Bucket 4: cell (0,0,0), matA, receiveShadows = false
			var noRecv1 = AddStaticChild(table.transform, "NoRecv1", quad, matA, new Vector3(0.08f, 0f, 0.06f));
			var noRecv2 = AddStaticChild(table.transform, "NoRecv2", quad, matA, new Vector3(0.09f, 0f, 0.06f));
			noRecv1.receiveShadows = false;
			noRecv2.receiveShadows = false;

			// Bucket 5: cell (0,0,0), matA, different layer & renderingLayerMask
			var layer1 = AddStaticChild(table.transform, "Layer1", quad, matA, new Vector3(0.05f, 0f, 0.08f));
			var layer2 = AddStaticChild(table.transform, "Layer2", quad, matA, new Vector3(0.06f, 0f, 0.08f));
			layer1.gameObject.layer = 5;
			layer2.gameObject.layer = 5;
			layer1.renderingLayerMask = 2u;
			layer2.renderingLayerMask = 2u;

			// Bucket 6: cell (0,0,0), matA, different lightProbeProxyVolumeOverride & probe usage
			var lppvGo = Track(new GameObject("LppvOverride"));
			var probe1 = AddStaticChild(table.transform, "Probe1", quad, matA, new Vector3(0.05f, 0f, 0.09f));
			var probe2 = AddStaticChild(table.transform, "Probe2", quad, matA, new Vector3(0.06f, 0f, 0.09f));
			probe1.lightProbeUsage = LightProbeUsage.UseProxyVolume;
			probe2.lightProbeUsage = LightProbeUsage.UseProxyVolume;
			probe1.lightProbeProxyVolumeOverride = lppvGo;
			probe2.lightProbeProxyVolumeOverride = lppvGo;
			probe1.reflectionProbeUsage = ReflectionProbeUsage.Off;
			probe2.reflectionProbeUsage = ReflectionProbeUsage.Off;

			// Bucket 7: CabinetComponent visibility scope
			var cabinetGo = new GameObject("Cabinet");
			cabinetGo.transform.SetParent(table.transform, false);
			cabinetGo.AddComponent<CabinetComponent>();
			var cab1 = AddStaticChild(cabinetGo.transform, "Cab1", quad, matA, new Vector3(0.05f, 0f, 0.05f));
			var cab2 = AddStaticChild(cabinetGo.transform, "Cab2", quad, matA, new Vector3(0.06f, 0f, 0.05f));

			// Bucket 8: >65,535 vertices -> must use IndexFormat.UInt32
			var largeMesh = CreateGridMesh("LargeGrid", 35000);
			var big1 = AddStaticChild(table.transform, "Big1", largeMesh, matB, new Vector3(0.05f, 0f, 0.05f));
			var big2 = AddStaticChild(table.transform, "Big2", largeMesh, matB, new Vector3(0.06f, 0f, 0.05f));

			var result = StaticMeshConsolidator.Consolidate(table, new StaticMeshConsolidationOptions {
				CellSize = 0.35f,
				MaxVerticesPerChunk = 100000,
				MarkNoLongerReadable = false,
			});

			Assert.That(result.ConsolidatedRenderers, Is.EqualTo(16));
			Assert.That(result.CreatedChunks, Is.EqualTo(8));

			var owner = table.GetComponent<StaticMeshConsolidationOwner>();
			Assert.That(owner, Is.Not.Null);
			Assert.That(owner.OwnedMeshes.Count, Is.EqualTo(8));

			var uint32Count = 0;
			var uint16Count = 0;
			for (var i = 0; i < owner.OwnedMeshes.Count; i++) {
				var m = owner.OwnedMeshes[i];
				if (m.vertexCount > 65534) {
					Assert.That(m.indexFormat, Is.EqualTo(IndexFormat.UInt32));
					Assert.That(m.vertexCount, Is.EqualTo(70000));
					uint32Count++;
				} else {
					Assert.That(m.indexFormat, Is.EqualTo(IndexFormat.UInt16));
					uint16Count++;
				}
			}
			Assert.That(uint32Count, Is.EqualTo(1));
			Assert.That(uint16Count, Is.EqualTo(7));

			var cabinetBatchContainer = cabinetGo.transform.Find(StaticMeshConsolidator.BatchContainerName);
			Assert.That(cabinetBatchContainer, Is.Not.Null);
			Assert.That(cabinetBatchContainer.GetComponentsInChildren<MeshRenderer>(true).Length, Is.EqualTo(1));
			Assert.That(cab1.enabled || cab2.enabled, Is.False);

			var foundLayer5Chunk = false;
			var foundNoShadowChunk = false;
			var foundNoRecvChunk = false;
			var foundLppvChunk = false;
			foreach (var r in table.GetComponentsInChildren<MeshRenderer>(true)) {
				if (!r.enabled || r.transform.parent == null || r.transform.parent.name != StaticMeshConsolidator.BatchContainerName) {
					continue;
				}
				if (r.gameObject.layer == 5 && r.renderingLayerMask == 2u) {
					foundLayer5Chunk = true;
				}
				if (r.shadowCastingMode == ShadowCastingMode.Off) {
					foundNoShadowChunk = true;
				}
				if (!r.receiveShadows) {
					foundNoRecvChunk = true;
				}
				if (r.lightProbeUsage == LightProbeUsage.UseProxyVolume
					&& r.lightProbeProxyVolumeOverride == lppvGo
					&& r.reflectionProbeUsage == ReflectionProbeUsage.Off) {
					foundLppvChunk = true;
				}
			}

			Assert.That(foundLayer5Chunk, Is.True);
			Assert.That(foundNoShadowChunk, Is.True);
			Assert.That(foundNoRecvChunk, Is.True);
			Assert.That(foundLppvChunk, Is.True);
			Assert.That(a1.enabled || a2.enabled || aFar1.enabled || aFar2.enabled || big1.enabled || big2.enabled, Is.False);
		}

		[Test]
		public void GeometryAndTransformFidelity_NonUniformAndMirroredTransformsPreserveWindingNormalsTangentsAndAttributes()
		{
			var table = CreateTableRoot();
			var mat = CreateSafeMaterial("SharedLit");

			// Both meshes share the same oblique triangle vertex layout (normals, tangents, colors32, UV0, UV1, 3D UV2)
			// and both centers land squarely inside spatial cell (0, 0, 0) at CellSize = 2m.
			var triA = CreateObliqueTriangleMesh("TriA");
			var triB = CreateObliqueTriangleMesh("TriB");

			var rotA = Quaternion.Euler(25f, 40f, -15f);
			var scaleA = new Vector3(2f, 0.5f, 3f);
			var posA = new Vector3(0.40f, 0.30f, 0.40f);

			var scaleB = new Vector3(-2f, 1f, 3f); // negative determinant!
			var posB = new Vector3(0.80f, 0.30f, 0.40f);

			AddStaticChild(table.transform, "PartA", triA, mat, posA, rotA, scaleA);
			AddStaticChild(table.transform, "PartB_Mirrored", triB, mat, posB, Quaternion.identity, scaleB);

			var result = StaticMeshConsolidator.Consolidate(table, new StaticMeshConsolidationOptions {
				CellSize = 2f,
				MaxSourceBoundsExtent = 2f,
				MarkNoLongerReadable = false,
			});

			Assert.That(result.ConsolidatedRenderers, Is.EqualTo(2));
			Assert.That(result.CreatedChunks, Is.EqualTo(1));

			var merged = table.GetComponent<StaticMeshConsolidationOwner>().OwnedMeshes[0];
			Assert.That(merged.vertexCount, Is.EqualTo(6));

			var verts = merged.vertices;
			var normals = merged.normals;
			var tangents = merged.tangents;
			var colors = merged.colors32;
			var indices = merged.GetIndices(0);
			var uv0 = new List<Vector2>();
			var uv1 = new List<Vector2>();
			var uv2 = new List<Vector3>();
			merged.GetUVs(0, uv0);
			merged.GetUVs(1, uv1);
			merged.GetUVs(2, uv2);

			// Verify Part A (vertices 0..2): non-uniform scale oblique normal MUST match inverse-transpose
			// (orthogonal to transformed edges; forward linear transform would NOT be orthogonal).
			var matA = Matrix4x4.TRS(posA, rotA, scaleA);
			var expectedA0 = matA.MultiplyPoint3x4(triA.vertices[0]);
			var expectedA1 = matA.MultiplyPoint3x4(triA.vertices[1]);
			var expectedA2 = matA.MultiplyPoint3x4(triA.vertices[2]);
			Assert.That(Vector3.Distance(verts[0], expectedA0), Is.LessThan(1e-5f));
			Assert.That(Vector3.Distance(verts[1], expectedA1), Is.LessThan(1e-5f));
			Assert.That(Vector3.Distance(verts[2], expectedA2), Is.LessThan(1e-5f));

			var edgeA1 = (verts[1] - verts[0]).normalized;
			var edgeA2 = (verts[2] - verts[0]).normalized;
			var naiveForwardNormalA = matA.MultiplyVector(triA.normals[0]).normalized;
			Assert.That(math.abs(Vector3.Dot(naiveForwardNormalA, edgeA1)), Is.GreaterThan(0.1f),
				"Fixture sanity: forward transform must disagree with true normal under non-uniform scale.");
			Assert.That(math.abs(Vector3.Dot(normals[0], edgeA1)), Is.LessThan(1e-4f));
			Assert.That(math.abs(Vector3.Dot(normals[0], edgeA2)), Is.LessThan(1e-4f));
			Assert.That(tangents[0].w, Is.EqualTo(1f).Within(1e-4f));
			Assert.That(math.abs(Vector3.Dot(normals[0], new Vector3(tangents[0].x, tangents[0].y, tangents[0].z))), Is.LessThan(1e-4f));

			// Verify preserved attributes (Color32, UV0, UV1, 3D UV2).
			Assert.That(colors[0], Is.EqualTo(new Color32(255, 0, 0, 255)));
			Assert.That(uv0[1], Is.EqualTo(new Vector2(1f, 0f)));
			Assert.That(uv1[0], Is.EqualTo(new Vector2(0.1f, 0.2f)));
			Assert.That(uv2[1], Is.EqualTo(new Vector3(4f, 5f, 6f)));

			// Verify Part B (vertices 3..5, mirrored scale (-2, 1, 3)):
			// Geometric triangle winding MUST flip so Cross(e1, e2) agrees with outward inverse-transpose normal.
			var aTriNormal = Vector3.Cross(verts[indices[1]] - verts[indices[0]], verts[indices[2]] - verts[indices[0]]).normalized;
			var bTriNormal = Vector3.Cross(verts[indices[4]] - verts[indices[3]], verts[indices[5]] - verts[indices[3]]).normalized;
			Assert.That(Vector3.Dot(aTriNormal, normals[indices[0]]), Is.GreaterThan(0.99f));
			Assert.That(Vector3.Dot(bTriNormal, normals[indices[3]]), Is.GreaterThan(0.99f),
				"Mirrored triangle winding must flip to match outward vertex normal.");

			// Tangent handedness w MUST flip from +1 to -1 for negative-determinant mirrored mesh.
			Assert.That(tangents[3].w, Is.EqualTo(-1f).Within(1e-4f));
			Assert.That(math.abs(Vector3.Dot(normals[3], new Vector3(tangents[3].x, tangents[3].y, tangents[3].z))), Is.LessThan(1e-4f));
		}

		[Test]
		public void VertexLayoutIntegrity_SplitsTangentlessMeshesAndPreservesFloatColors()
		{
			var table = CreateTableRoot();
			var mat = CreateSafeMaterial("SharedLit");

			var withTangents = CreateQuadMesh("WithTangents", includeTangents: true);
			var withoutTangents = CreateQuadMesh("WithoutTangents", includeTangents: false);
			var floatColorMesh = CreateQuadMesh("FloatColors", includeTangents: false, includeFloatColors: true);

			AddStaticChild(table.transform, "Tan1", withTangents, mat, new Vector3(0.01f, 0f, 0f));
			AddStaticChild(table.transform, "Tan2", withTangents, mat, new Vector3(0.02f, 0f, 0f));
			AddStaticChild(table.transform, "NoTan1", withoutTangents, mat, new Vector3(0.03f, 0f, 0f));
			AddStaticChild(table.transform, "NoTan2", withoutTangents, mat, new Vector3(0.04f, 0f, 0f));
			AddStaticChild(table.transform, "FloatCol1", floatColorMesh, mat, new Vector3(0.05f, 0f, 0f));
			AddStaticChild(table.transform, "FloatCol2", floatColorMesh, mat, new Vector3(0.06f, 0f, 0f));

			var result = StaticMeshConsolidator.Consolidate(table, new StaticMeshConsolidationOptions {
				CellSize = 1f,
				MarkNoLongerReadable = false,
			});

			Assert.That(result.ConsolidatedRenderers, Is.EqualTo(6));
			Assert.That(result.CreatedChunks, Is.EqualTo(3), "Distinct vertex layouts must not synthesize tangents or quantize float colors.");

			var owner = table.GetComponent<StaticMeshConsolidationOwner>();
			var sawWithTangents = false;
			var sawWithoutTangents = false;
			var sawHdrFloatColor = false;
			for (var i = 0; i < owner.OwnedMeshes.Count; i++) {
				var m = owner.OwnedMeshes[i];
				if (m.HasVertexAttribute(VertexAttribute.Color)) {
					var colors = new List<Color>();
					m.GetColors(colors);
					Assert.That(colors[0].r, Is.EqualTo(1.5f).Within(1e-4f), "HDR float color must not be quantized to Color32.");
					sawHdrFloatColor = true;
				} else if (m.HasVertexAttribute(VertexAttribute.Tangent)) {
					sawWithTangents = true;
				} else {
					sawWithoutTangents = true;
				}
			}

			Assert.That(sawWithTangents, Is.True);
			Assert.That(sawWithoutTangents, Is.True);
			Assert.That(sawHdrFloatColor, Is.True);
		}

		[Test]
		public void NonReadableNonTriangleAndDegenerateMeshes_SkippedGracefullyWithoutExceptions()
		{
			var table = CreateTableRoot();
			var mat = CreateSafeMaterial("SafeMat");

			var readableMesh = CreateQuadMesh("Readable");
			var nonReadableMesh = CreateQuadMesh("NonReadable");
			nonReadableMesh.UploadMeshData(markNoLongerReadable: true);
			Assert.That(nonReadableMesh.isReadable, Is.False);

			var lineMesh = Track(new Mesh { name = "Lines" });
			lineMesh.vertices = new[] { Vector3.zero, Vector3.right * 0.05f };
			lineMesh.SetIndices(new[] { 0, 1 }, MeshTopology.Lines, 0, calculateBounds: true);

			var valid1 = AddStaticChild(table.transform, "Valid1", readableMesh, mat, new Vector3(0.01f, 0f, 0f));
			var valid2 = AddStaticChild(table.transform, "Valid2", readableMesh, mat, new Vector3(0.02f, 0f, 0f));
			var unreadable1 = AddStaticChild(table.transform, "Unreadable1", nonReadableMesh, mat, new Vector3(0.03f, 0f, 0f));
			var unreadable2 = AddStaticChild(table.transform, "Unreadable2", nonReadableMesh, mat, new Vector3(0.04f, 0f, 0f));
			var lines1 = AddStaticChild(table.transform, "Lines1", lineMesh, mat, new Vector3(0.05f, 0f, 0f));
			var lines2 = AddStaticChild(table.transform, "Lines2", lineMesh, mat, new Vector3(0.06f, 0f, 0f));
			var degenerate = AddStaticChild(table.transform, "ZeroScale", readableMesh, mat, new Vector3(0.07f, 0f, 0f),
				Quaternion.identity, new Vector3(0f, 1f, 1f));

			var result = StaticMeshConsolidator.Consolidate(table, new StaticMeshConsolidationOptions {
				CellSize = 1f,
				MarkNoLongerReadable = false,
			});

			Assert.That(result.ConsolidatedRenderers, Is.EqualTo(2));
			Assert.That(result.ExcludedNonReadable, Is.EqualTo(2));
			Assert.That(result.ExcludedNonTriangle, Is.EqualTo(2));
			Assert.That(valid1.enabled, Is.False);
			Assert.That(valid2.enabled, Is.False);
			Assert.That(unreadable1.enabled, Is.True);
			Assert.That(unreadable2.enabled, Is.True);
			Assert.That(lines1.enabled, Is.True);
			Assert.That(lines2.enabled, Is.True);
			Assert.That(degenerate.enabled, Is.True);
		}

		[Test]
		public void MultiSubmeshWholeRendererGuarantee_NeverDropsOrDoubleRendersSubmeshes()
		{
			var table = CreateTableRoot();
			var matA = CreateSafeMaterial("MatA");
			var matB = CreateSafeMaterial("MatB");
			var matUnique = CreateSafeMaterial("MatUnique");

			var multiMesh = Track(new Mesh { name = "TwoSubmesh" });
			multiMesh.vertices = new[] {
				new Vector3(0f, 0f, 0f), new Vector3(0f, 0.04f, 0f), new Vector3(0.04f, 0f, 0f),
				new Vector3(0.08f, 0f, 0f), new Vector3(0.08f, 0.04f, 0f), new Vector3(0.12f, 0f, 0f),
			};
			multiMesh.subMeshCount = 2;
			multiMesh.SetIndices(new[] { 0, 1, 2 }, MeshTopology.Triangles, 0, calculateBounds: false);
			multiMesh.SetIndices(new[] { 3, 4, 5 }, MeshTopology.Triangles, 1, calculateBounds: true);

			var pair1 = AddStaticChild(table.transform, "Pair1", multiMesh, matA, new Vector3(0.01f, 0f, 0f));
			pair1.sharedMaterials = new[] { matA, matB };
			var pair2 = AddStaticChild(table.transform, "Pair2", multiMesh, matA, new Vector3(0.02f, 0f, 0f));
			pair2.sharedMaterials = new[] { matA, matB };

			var partialSingleton = AddStaticChild(table.transform, "PartialSingleton", multiMesh, matA, new Vector3(0.03f, 0f, 0f));
			partialSingleton.sharedMaterials = new[] { matA, matUnique };

			var result = StaticMeshConsolidator.Consolidate(table, new StaticMeshConsolidationOptions {
				CellSize = 2f,
				MarkNoLongerReadable = false,
			});

			Assert.That(result.ConsolidatedRenderers, Is.EqualTo(2));
			Assert.That(result.CreatedChunks, Is.EqualTo(2));
			Assert.That(result.SkippedSingletons, Is.EqualTo(1));
			Assert.That(pair1.enabled, Is.False);
			Assert.That(pair2.enabled, Is.False);
			Assert.That(partialSingleton.enabled, Is.True);

			var owner = table.GetComponent<StaticMeshConsolidationOwner>();
			Assert.That(owner.OwnedMeshes[0].vertexCount, Is.EqualTo(6));
			Assert.That(owner.OwnedMeshes[1].vertexCount, Is.EqualTo(6));
		}

		[Test]
		public void LifecycleZeroLeakTeardown_DirectOwnerDestroy_InactiveRootAndCancellation()
		{
			// 1. Inactive table root must be skipped safely so an owner is never left without OnDestroy.
			var inactiveTable = CreateTableRoot("InactiveTable");
			var mat = CreateSafeMaterial("SharedMat");
			var mesh = CreateQuadMesh();
			mesh.vertexBufferTarget |= GraphicsBuffer.Target.Raw;
			mesh.indexBufferTarget |= GraphicsBuffer.Target.Raw;
			AddStaticChild(inactiveTable.transform, "Inactive1", mesh, mat, new Vector3(0.01f, 0f, 0f));
			AddStaticChild(inactiveTable.transform, "Inactive2", mesh, mat, new Vector3(0.02f, 0f, 0f));
			inactiveTable.SetActive(false);

			var inactiveResult = StaticMeshConsolidator.Consolidate(inactiveTable);
			Assert.That(inactiveResult.CreatedMeshes, Is.EqualTo(0));
			Assert.That(inactiveTable.GetComponent<StaticMeshConsolidationOwner>(), Is.Null);

			// 2. Active table: preserves Raw buffer target & MarkNoLongerReadable.
			var table = CreateTableRoot("ActiveTable");
			var r1 = AddStaticChild(table.transform, "Static1", mesh, mat, new Vector3(0.01f, 0f, 0f));
			var r2 = AddStaticChild(table.transform, "Static2", mesh, mat, new Vector3(0.02f, 0f, 0f));

			// Pre-cancelled token throws cleanly with zero side effects or leaked meshes.
			using (var cts = new CancellationTokenSource()) {
				cts.Cancel();
				Assert.Throws<OperationCanceledException>(() =>
					StaticMeshConsolidator.Consolidate(table, new StaticMeshConsolidationOptions { CellSize = 1f }, cts.Token));
				Assert.That(table.GetComponent<StaticMeshConsolidationOwner>(), Is.Null);
				Assert.That(r1.enabled && r2.enabled, Is.True);
			}

			var result = StaticMeshConsolidator.Consolidate(table, new StaticMeshConsolidationOptions {
				CellSize = 1f,
				MarkNoLongerReadable = true,
			});

			Assert.That(result.CreatedMeshes, Is.EqualTo(1));
			var owner = table.GetComponent<StaticMeshConsolidationOwner>();
			Assert.That(owner, Is.Not.Null);
			var createdMesh = owner.OwnedMeshes[0];
			Assert.That(createdMesh != null, Is.True);
			Assert.That(createdMesh.isReadable, Is.False);
			Assert.That((createdMesh.vertexBufferTarget & GraphicsBuffer.Target.Raw) != 0, Is.True);
			Assert.That((createdMesh.indexBufferTarget & GraphicsBuffer.Target.Raw) != 0, Is.True);

			// 3. Same-frame RestoreAndDispose + immediate reconsolidation must not pick up old chunks.
			owner.RestoreAndDispose();
			Assert.That(createdMesh == null, Is.True);
			Assert.That(r1.enabled && r2.enabled, Is.True);
			Assert.That(owner.IsConsolidated, Is.False);

			var reconsolidated = StaticMeshConsolidator.Consolidate(table, new StaticMeshConsolidationOptions {
				CellSize = 1f,
				MarkNoLongerReadable = false,
			});
			Assert.That(reconsolidated.ConsolidatedRenderers, Is.EqualTo(2));
			Assert.That(reconsolidated.CreatedChunks, Is.EqualTo(1));
			var secondMesh = owner.OwnedMeshes[0];

			// 4. Destroying ONLY the owner component restores source renderers and destroys chunks & meshes.
			Object.DestroyImmediate(owner);
			Assert.That(secondMesh == null, Is.True);
			Assert.That(r1.enabled && r2.enabled, Is.True);
			Assert.That(table.transform.Find(StaticMeshConsolidator.BatchContainerName), Is.Null);

			// 5. Re-consolidate and destroy entire table root: OnDestroy leaks 0 meshes.
			StaticMeshConsolidator.Consolidate(table, new StaticMeshConsolidationOptions {
				CellSize = 1f,
				MarkNoLongerReadable = false,
			});
			var thirdMesh = table.GetComponent<StaticMeshConsolidationOwner>().OwnedMeshes[0];
			Assert.That(thirdMesh != null, Is.True);

			Object.DestroyImmediate(table);
			Assert.That(thirdMesh == null, Is.True, "Destroying the table root must destroy every owned merged Mesh (0 leaks).");
		}

		[Test]
		public void DirectOwnerDestroy_WithHiddenVisibilityScope_SynchronouslyRemovesHiddenContainerAndRestoresSources()
		{
			var table = CreateTableRoot("HiddenScopeOwnerDestroyTable");
			var mat = CreateSafeMaterial("SharedMat");
			var mesh = CreateQuadMesh();

			var cabinetGo = new GameObject("CabinetScope");
			cabinetGo.transform.SetParent(table.transform, false);
			cabinetGo.AddComponent<CabinetComponent>();
			var c1 = AddStaticChild(cabinetGo.transform, "Cab1", mesh, mat, new Vector3(0.01f, 0f, 0f));
			var c2 = AddStaticChild(cabinetGo.transform, "Cab2", mesh, mat, new Vector3(0.02f, 0f, 0f));

			var result = StaticMeshConsolidator.Consolidate(table, new StaticMeshConsolidationOptions {
				CellSize = 1f,
				MarkNoLongerReadable = false,
			});
			Assert.That(result.CreatedChunks, Is.EqualTo(1));
			var owner = table.GetComponent<StaticMeshConsolidationOwner>();
			var chunkMesh = owner.OwnedMeshes[0];
			var hiddenContainer = cabinetGo.transform.Find(StaticMeshConsolidator.BatchContainerName)?.gameObject;
			Assert.That(hiddenContainer, Is.Not.Null);

			// Hide the cabinet scope (e.g. Cabinet View) before destroying only the owner component.
			cabinetGo.SetActive(false);
			Object.DestroyImmediate(owner);

			Assert.That(chunkMesh == null, Is.True);
			Assert.That(hiddenContainer == null, Is.True, "Hidden scope container must be destroyed synchronously when owner is removed.");
			Assert.That(c1.enabled && c2.enabled, Is.True);
		}

		[Test]
		public void TableDeactivatedAfterConsolidation_DestroyImmediateReleasesAllOwnedMeshesCleanly()
		{
			var table = CreateTableRoot("DeactivatedDestroyTable");
			var mat = CreateSafeMaterial("SharedMat");
			var mesh = CreateQuadMesh();
			AddStaticChild(table.transform, "S1", mesh, mat, new Vector3(0.01f, 0f, 0f));
			AddStaticChild(table.transform, "S2", mesh, mat, new Vector3(0.02f, 0f, 0f));

			var result = StaticMeshConsolidator.Consolidate(table, new StaticMeshConsolidationOptions {
				CellSize = 1f,
				MarkNoLongerReadable = false,
			});
			Assert.That(result.CreatedMeshes, Is.EqualTo(1));
			var ownedMesh = table.GetComponent<StaticMeshConsolidationOwner>().OwnedMeshes[0];

			table.SetActive(false);
			Object.DestroyImmediate(table);

			Assert.That(ownedMesh == null, Is.True, "Destroying a deactivated consolidated table must still release owned meshes with zero errors.");
		}

		[Test]
		public void TableDestroy_WithReparentedSourceAndContainer_RestoresSurvivingSourceAndDestroysOrphanContainer()
		{
			var table = CreateTableRoot("ReparentedTeardownTable");
			var externalHost = Track(new GameObject("ExternalInactiveHost"));
			externalHost.SetActive(false);

			var mat = CreateSafeMaterial("SharedMat");
			var mesh = CreateQuadMesh();
			var r1 = AddStaticChild(table.transform, "S1", mesh, mat, new Vector3(0.01f, 0f, 0f));
			var r2 = AddStaticChild(table.transform, "S2", mesh, mat, new Vector3(0.02f, 0f, 0f));

			var result = StaticMeshConsolidator.Consolidate(table, new StaticMeshConsolidationOptions {
				CellSize = 1f,
				MarkNoLongerReadable = false,
			});
			Assert.That(result.CreatedChunks, Is.EqualTo(1));
			var owner = table.GetComponent<StaticMeshConsolidationOwner>();
			var ownedMesh = owner.OwnedMeshes[0];
			var container = table.transform.Find(StaticMeshConsolidator.BatchContainerName)?.gameObject;
			Assert.That(container, Is.Not.Null);

			// Move one source renderer and the batch container outside the table before destroying the table.
			r1.transform.SetParent(externalHost.transform, false);
			container.transform.SetParent(externalHost.transform, false);
			Track(r1.gameObject);

			Object.DestroyImmediate(table);

			Assert.That(ownedMesh == null, Is.True);
			Assert.That(container == null, Is.True, "Container moved outside the table must still be destroyed when table owner is destroyed.");
			Assert.That(r1 != null && r1.enabled, Is.True, "Surviving source renderer moved outside the table must be re-enabled.");
		}

		[UnityTest]
		public IEnumerator PlayMode_RestoreAndSameFrameReconsolidation_RestoresImmediatelyAndDestroysOldAssetsNextFrame()
		{
			Assert.That(Application.isPlaying, Is.False);
			yield return new EnterPlayMode();
			Assert.That(Application.isPlaying, Is.True);

			try {
				var table = Track(new GameObject("PlayModeRestoreTable"));
				var mat = CreateSafeMaterial("PlayModeSharedMat");
				var mesh = CreateQuadMesh("PlayModeQuad");
				var r1 = AddStaticChild(table.transform, "Static1", mesh, mat, new Vector3(0.01f, 0f, 0f));
				var r2 = AddStaticChild(table.transform, "Static2", mesh, mat, new Vector3(0.02f, 0f, 0f));

				var first = StaticMeshConsolidator.Consolidate(table, new StaticMeshConsolidationOptions {
					CellSize = 1f,
					MarkNoLongerReadable = false,
				});
				Assert.That(first.ConsolidatedRenderers, Is.EqualTo(2));
				Assert.That(first.CreatedChunks, Is.EqualTo(1));

				var owner = table.GetComponent<StaticMeshConsolidationOwner>();
				Assert.That(owner, Is.Not.Null);
				var firstMesh = owner.OwnedMeshes[0];
				var firstContainer = owner.OwnedContainers[0];
				var firstChunkRenderer = firstContainer.GetComponentInChildren<MeshRenderer>(true);
				Assert.That(firstMesh != null && firstContainer != null && firstChunkRenderer != null, Is.True);
				Assert.That(r1.enabled || r2.enabled, Is.False);
				Assert.That(firstContainer.activeSelf && firstChunkRenderer.enabled, Is.True);

				// RestoreAndDispose in PlayMode must synchronously restore sources and deactivate old chunks,
				// while deferring Mesh and container destruction until end of frame.
				owner.RestoreAndDispose();
				Assert.That(owner.IsConsolidated, Is.False);
				Assert.That(r1.enabled && r2.enabled, Is.True, "Sources must be re-enabled immediately on the same frame.");
				Assert.That(firstContainer.activeSelf, Is.False, "Old chunk container must be deactivated immediately to prevent same-frame double-rendering.");
				Assert.That(firstChunkRenderer.enabled, Is.False, "Old chunk renderer must be disabled immediately.");
				Assert.That(firstMesh != null && firstContainer != null, Is.True, "PlayMode Destroy is deferred until end of frame.");

				// Same-frame reconsolidation must ignore the pending-destroy container and create fresh assets.
				var second = StaticMeshConsolidator.Consolidate(table, new StaticMeshConsolidationOptions {
					CellSize = 1f,
					MarkNoLongerReadable = false,
				});
				Assert.That(second.ConsolidatedRenderers, Is.EqualTo(2));
				Assert.That(second.CreatedChunks, Is.EqualTo(1));
				Assert.That(r1.enabled || r2.enabled, Is.False);

				var secondMesh = owner.OwnedMeshes[0];
				var secondContainer = owner.OwnedContainers[0];
				Assert.That(secondMesh != null && secondMesh != firstMesh, Is.True);
				Assert.That(secondContainer != null && secondContainer != firstContainer, Is.True);
				Assert.That(secondContainer.activeInHierarchy, Is.True);

				yield return null;

				Assert.That(firstMesh == null, Is.True, "Old merged Mesh must be destroyed after the frame completes.");
				Assert.That(firstContainer == null, Is.True, "Old chunk container must be destroyed after the frame completes.");
				Assert.That(secondMesh != null, Is.True, "Reconsolidated Mesh must remain alive.");
				Assert.That(secondContainer != null && secondContainer.activeInHierarchy, Is.True, "Reconsolidated container must remain active.");
			} finally {
				CleanupTrackedObjects();
			}

			yield return new ExitPlayMode();
			Assert.That(Application.isPlaying, Is.False);
		}

		[UnityTest]
		public IEnumerator PlayMode_DirectOwnerDestroy_RestoresRenderersImmediatelyOnDestroyAndCleansUpAssetsNextFrame()
		{
			Assert.That(Application.isPlaying, Is.False);
			yield return new EnterPlayMode();
			Assert.That(Application.isPlaying, Is.True);

			try {
				var table = Track(new GameObject("PlayModeOwnerDestroyTable"));
				var mat = CreateSafeMaterial("PlayModeSharedMat");
				var mesh = CreateQuadMesh("PlayModeQuad");
				var r1 = AddStaticChild(table.transform, "Static1", mesh, mat, new Vector3(0.01f, 0f, 0f));
				var r2 = AddStaticChild(table.transform, "Static2", mesh, mat, new Vector3(0.02f, 0f, 0f));

				var cabinetGo = new GameObject("CabinetScope");
				cabinetGo.transform.SetParent(table.transform, false);
				cabinetGo.AddComponent<CabinetComponent>();
				var c1 = AddStaticChild(cabinetGo.transform, "Cab1", mesh, mat, new Vector3(0.03f, 0f, 0f));
				var c2 = AddStaticChild(cabinetGo.transform, "Cab2", mesh, mat, new Vector3(0.04f, 0f, 0f));

				var result = StaticMeshConsolidator.Consolidate(table, new StaticMeshConsolidationOptions {
					CellSize = 1f,
					MarkNoLongerReadable = false,
				});
				Assert.That(result.CreatedChunks, Is.EqualTo(2));
				Assert.That(r1.enabled || r2.enabled || c1.enabled || c2.enabled, Is.False,
					"All four consolidated source renderers must be disabled before owner destruction.");

				var owner = table.GetComponent<StaticMeshConsolidationOwner>();
				var rootMesh = owner.OwnedMeshes[0];
				var cabMesh = owner.OwnedMeshes[1];
				var rootContainer = table.transform.Find(StaticMeshConsolidator.BatchContainerName)?.gameObject;
				var cabContainer = cabinetGo.transform.Find(StaticMeshConsolidator.BatchContainerName)?.gameObject;
				var rootChunkRenderer = rootContainer != null ? rootContainer.GetComponentInChildren<MeshRenderer>(true) : null;
				var cabChunkRenderer = cabContainer != null ? cabContainer.GetComponentInChildren<MeshRenderer>(true) : null;
				Assert.That(rootContainer != null && cabContainer != null && rootChunkRenderer != null && cabChunkRenderer != null, Is.True);

				// Hide the cabinet scope before destroying only the owner component via PlayMode Destroy().
				cabinetGo.SetActive(false);
				Object.Destroy(owner);

				// First frame: Unity executes deferred Destroy(owner) -> owner.OnDestroy() runs.
				yield return null;

				Assert.That(owner == null, Is.True);
				Assert.That(r1.enabled && r2.enabled, Is.True, "Root source renderers must be restored as soon as owner OnDestroy runs.");
				Assert.That(c1.enabled && c2.enabled, Is.True, "Hidden cabinet source renderers must be restored as soon as owner OnDestroy runs.");
				if (rootContainer != null) {
					Assert.That(rootContainer.activeSelf, Is.False, "Root batch container must be deactivated immediately when owner OnDestroy runs.");
				}
				if (rootChunkRenderer != null) {
					Assert.That(rootChunkRenderer.enabled, Is.False);
				}
				if (cabContainer != null) {
					Assert.That(cabContainer.activeSelf, Is.False, "Hidden scope container must be deactivated immediately when owner OnDestroy runs.");
				}
				if (cabChunkRenderer != null) {
					Assert.That(cabChunkRenderer.enabled, Is.False);
				}

				// Second frame: deferred Destroy(container) and Destroy(mesh) queued from inside OnDestroy complete.
				yield return null;

				Assert.That(rootMesh == null && cabMesh == null, Is.True, "All owned merged Meshes must be destroyed after the next frame.");
				Assert.That(rootContainer == null && cabContainer == null, Is.True, "All owned chunk containers must be destroyed after the next frame.");
				Assert.That(table.transform.Find(StaticMeshConsolidator.BatchContainerName), Is.Null);
				Assert.That(cabinetGo.transform.Find(StaticMeshConsolidator.BatchContainerName), Is.Null);
			} finally {
				CleanupTrackedObjects();
			}

			yield return new ExitPlayMode();
			Assert.That(Application.isPlaying, Is.False);
		}

		[UnityTest]
		public IEnumerator PlayMode_UnloadInactiveTable_DestroysOwnedMeshesAndContainersAfterNextFrame()
		{
			Assert.That(Application.isPlaying, Is.False);
			yield return new EnterPlayMode();
			Assert.That(Application.isPlaying, Is.True);

			try {
				var table = Track(new GameObject("PlayModeInactiveUnloadTable"));
				var mat = CreateSafeMaterial("PlayModeSharedMat");
				var mesh = CreateQuadMesh("PlayModeQuad");
				var r1 = AddStaticChild(table.transform, "Static1", mesh, mat, new Vector3(0.01f, 0f, 0f));
				var r2 = AddStaticChild(table.transform, "Static2", mesh, mat, new Vector3(0.02f, 0f, 0f));

				var result = StaticMeshConsolidator.Consolidate(table, new StaticMeshConsolidationOptions {
					CellSize = 1f,
					MarkNoLongerReadable = false,
				});
				Assert.That(result.CreatedChunks, Is.EqualTo(1));

				var owner = table.GetComponent<StaticMeshConsolidationOwner>();
				var ownedMesh = owner.OwnedMeshes[0];
				var container = owner.OwnedContainers[0];
				Assert.That(r1.enabled || r2.enabled, Is.False);
				Assert.That(ownedMesh != null && container != null, Is.True);

				// Deactivate the table before unloading via PlayMode Destroy(table).
				table.SetActive(false);
				Object.Destroy(table);

				// First frame: table and child container are destroyed and owner.OnDestroy() queues Destroy(ownedMesh).
				yield return null;
				Assert.That(table == null && container == null, Is.True);

				// Second frame: deferred Destroy(ownedMesh) queued inside OnDestroy completes.
				yield return null;
				Assert.That(ownedMesh == null, Is.True, "Owned merged Mesh must be destroyed with zero leaks after unloading an inactive table in PlayMode.");
			} finally {
				CleanupTrackedObjects();
			}

			yield return new ExitPlayMode();
			Assert.That(Application.isPlaying, Is.False);
		}

		[Test]
		public void RendererCountReduction_FiveHundredStaticRenderersAcrossFiveMaterialsReduceByOverNinetyPercent()
		{
			var table = CreateTableRoot();
			var playfield = new GameObject("Playfield");
			playfield.transform.SetParent(table.transform, false);
			playfield.AddComponent<PlayfieldComponent>();

			var materials = new Material[5];
			for (var i = 0; i < materials.Length; i++) {
				materials[i] = CreateSafeMaterial($"TableMat_{i}");
			}

			var quad = CreateQuadMesh();
			const int totalStatic = 500;
			for (var i = 0; i < totalStatic; i++) {
				var x = (i % 20) * 0.025f;
				var z = (i / 20) * 0.04f;
				AddStaticChild(playfield.transform, $"Post_{i}", quad, materials[i % materials.Length], new Vector3(x, 0.01f, z));
			}

			var result = StaticMeshConsolidator.Consolidate(table, new StaticMeshConsolidationOptions {
				CellSize = 0.35f,
				MarkNoLongerReadable = false,
			});

			// First active child under PlayfieldComponent without a direct board renderer is protected
			// for PlayerLighting.SetTable(); the remaining 499 static renderers consolidate cleanly.
			Assert.That(result.TotalRenderersInspected, Is.EqualTo(totalStatic));
			Assert.That(result.ConsolidatedRenderers, Is.GreaterThanOrEqualTo(totalStatic - 1));

			var activeRenderersAfter = 0;
			foreach (var mr in table.GetComponentsInChildren<MeshRenderer>(true)) {
				if (mr.enabled) {
					activeRenderersAfter++;
				}
			}

			Assert.That(activeRenderersAfter, Is.LessThan(totalStatic * 0.1f),
				$"Expected >90% renderer reduction from {totalStatic}, got {activeRenderersAfter} active renderers.");
		}

		[Test]
		public void LightComponentHierarchyRelay_AndSoundVoiceManager_DoNotAbortTableConsolidation()
		{
			var table = CreateTableRoot();
			var mat = CreateSafeMaterial("SafeMat");
			var quad = CreateQuadMesh();

			var r1 = AddStaticChild(table.transform, "StaticA", quad, mat, Vector3.zero);
			var r2 = AddStaticChild(table.transform, "StaticB", quad, mat, new Vector3(0.05f, 0f, 0f));

			var lampGo = new GameObject("Lamp");
			lampGo.transform.SetParent(table.transform, false);
			lampGo.AddComponent<LightComponent>();
			var bulb = AddStaticChild(lampGo.transform, "FauxBulb", quad, mat, new Vector3(0.1f, 0f, 0f));

			var relayType = typeof(LightComponent).GetNestedType("HierarchyRelay", BindingFlags.NonPublic);
			Assert.That(relayType, Is.Not.Null, "Expected private LightComponent.HierarchyRelay nested type.");
			bulb.gameObject.AddComponent(relayType);

			// Also verify an orphaned relay outside LightComponent stays excluded without aborting the table.
			var detached = AddStaticChild(table.transform, "DetachedRelayMesh", quad, mat, new Vector3(0.15f, 0f, 0f));
			detached.gameObject.AddComponent(relayType);

			var voiceHost = new GameObject("SoundVoices");
			voiceHost.transform.SetParent(table.transform, false);
			voiceHost.AddComponent<SoundVoiceManager>();

			var result = StaticMeshConsolidator.Consolidate(table, new StaticMeshConsolidationOptions {
				CellSize = 1f,
				MarkNoLongerReadable = false,
			});

			Assert.That(result.AbortReason, Is.Null.Or.Empty);
			Assert.That(result.CreatedChunks, Is.EqualTo(1));
			Assert.That(result.ConsolidatedRenderers, Is.EqualTo(2));
			Assert.That(r1.enabled, Is.False);
			Assert.That(r2.enabled, Is.False);
			Assert.That(bulb.enabled, Is.True, "LightComponent child renderer with HierarchyRelay must remain excluded.");
			Assert.That(detached.enabled, Is.True, "Renderer carrying HierarchyRelay must remain excluded even outside LightComponent.");
		}
		[Test]
		public void OwnerOfDerivedTextures_DoesNotAbortTableConsolidation()
		{
			var table = CreateTableRoot();
			var mat = CreateSafeMaterial("SafeMat");
			var quad = CreateQuadMesh();
			AddStaticChild(table.transform, "StaticA", quad, mat, Vector3.zero);
			AddStaticChild(table.transform, "StaticB", quad, mat, new Vector3(0.05f, 0f, 0f));
			// what RuntimePackageReader puts on a table whose materials needed repacked textures
			DerivedTextureOwner.Attach(table, new List<Object> { new Texture2D(2, 2) });

			var result = StaticMeshConsolidator.Consolidate(table, new StaticMeshConsolidationOptions {
				CellSize = 1f,
				MarkNoLongerReadable = false,
			});

			Assert.That(result.AbortReason, Is.Null.Or.Empty);
			Assert.That(result.ConsolidatedRenderers, Is.EqualTo(2));
		}
	}
}
