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
using System.Collections.Generic;
using NLog;
using UnityEngine;
using UnityEngine.Rendering;
using Logger = NLog.Logger;
using Object = UnityEngine.Object;

namespace VisualPinball.Unity
{
	/// <summary>
	/// What <see cref="GenericCabinet.Prepare"/> added to a table. Empty when the table has its own body and backbox.
	/// </summary>
	public sealed class GenericCabinetParts
	{
		/// <summary>The generic body, or null when the table has its own.</summary>
		public GameObject Body;

		/// <summary>The generic backbox, or null when the table has its own.</summary>
		public GameObject Backbox;

		/// <summary>The backglass screen of the generic backbox.</summary>
		public CabinetScreenComponent BackglassScreen;

		/// <summary>The DMD screen of the generic backbox, for a plugin's DMD.</summary>
		public CabinetScreenComponent DmdScreen;

		/// <summary>
		/// The engine's DMD in the generic backbox, when the table has no display with the engine's DMD id. It only
		/// shows once the engine asks for the display.
		/// </summary>
		public DotMatrixDisplayComponent EngineDmd;

		public GenericCabinetSize Size;

		public bool IsEmpty => Body == null && Backbox == null;

		/// <summary>Removes the parts again, with the meshes and materials made for them.</summary>
		public void Destroy()
		{
			DestroyPart(Body);
			DestroyPart(Backbox);
			Body = null;
			Backbox = null;
			BackglassScreen = null;
			DmdScreen = null;
			EngineDmd = null;
		}

		private static void DestroyPart(GameObject part)
		{
			if (part == null) {
				return;
			}
			foreach (var filter in part.GetComponentsInChildren<MeshFilter>(true)) {
				DestroyNow(filter.sharedMesh);
			}
			foreach (var renderer in part.GetComponentsInChildren<Renderer>(true)) {
				foreach (var material in renderer.sharedMaterials) {
					DestroyNow(material);
				}
			}
			DestroyNow(part);
		}

		private static void DestroyNow(Object obj)
		{
			if (obj == null) {
				return;
			}
			if (Application.isPlaying) {
				Object.Destroy(obj);
			} else {
				Object.DestroyImmediate(obj);
			}
		}
	}

	/// <summary>
	/// Gives a table a cabinet when it has none: a generic body and a generic backbox, two independent parts sized
	/// from the playfield and the lockbar. A VR host calls it while preparing the table, before activation.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The parts go under the table root. A table without a <see cref="CabinetComponent"/> gets a body, a table
	/// without a <see cref="BackboxComponent"/> a backbox, so a table that lacks only its backbox never gets a second
	/// body.
	/// </para>
	/// <para>
	/// The generic backbox has <see cref="CabinetScreenComponent"/>s for the backglass and the DMD, which the
	/// cabinet screen binder finds like authored ones. A screen alone shows nothing when the gamelogic engine has a
	/// DMD of its own, so the backbox also gets the engine's display target: a <see cref="DotMatrixDisplayComponent"/>
	/// with the engine's DMD id, unless the table has a display with that id already. The display player only
	/// connects the displays it finds when the table is activated, which is why this runs before.
	/// </para>
	/// </remarks>
	public static class GenericCabinet
	{
		public const string BodyName = "Generic Cabinet";
		public const string BackboxName = "Generic Backbox";

		/// <summary>The DMD id of the engines VPE ships, used when the caller doesn't know the engine's.</summary>
		public const string DefaultDmdId = "dmd0";

		/// <summary>How bright the engine's DMD glows, in nits: as authored cabinets have it.</summary>
		private const float EngineDmdEmission = 40f;

		private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

		private static readonly Color BodyColor = new(0.06f, 0.06f, 0.065f);
		private static readonly Color BackboxColor = new(0.03f, 0.03f, 0.035f);

		/// <summary>
		/// Adds a generic body and backbox to a table that has none.
		/// </summary>
		/// <param name="table">The table, not activated yet.</param>
		/// <param name="engineDmdId">The id the gamelogic engine gives its DMD, or null for <see cref="DefaultDmdId"/>.</param>
		/// <returns>What was added; empty if the table has its own body and backbox, or no playfield to size them from.</returns>
		public static GenericCabinetParts Prepare(TableComponent table, string engineDmdId = null)
		{
			if (!table) {
				throw new ArgumentNullException(nameof(table));
			}
			var parts = new GenericCabinetParts();
			var hasBody = table.GetComponentInChildren<CabinetComponent>(true) != null;
			var hasBackbox = table.GetComponentInChildren<BackboxComponent>(true) != null;
			if (hasBody && hasBackbox) {
				return parts;
			}
			var playfield = table.GetComponentInChildren<PlayfieldComponent>(true);
			if (!playfield) {
				Logger.Warn("Table {Table} has no playfield to size a cabinet from.", table.name);
				return parts;
			}
			if (Application.isPlaying && table.gameObject.activeInHierarchy) {
				Logger.Warn("Table {Table} is already active: its displays were connected without the generic backbox's.", table.name);
			}

			var activated = Application.isPlaying && playfield.PlayfieldApi != null;
			var frame = TableReferenceFrame.FromTable(table, simulateActivation: !activated);
			var scale = UniformScale(table.transform);
			var size = GenericCabinetSize.For(frame, scale);
			parts.Size = size;
			if (!size.IsValid) {
				Logger.Warn("Table {Table} measures {Width} x {Length} m with a lockbar at {Height} m, which makes no cabinet.",
					table.name, frame.PlayfieldWidth, frame.PlayfieldLength, frame.LockbarHeight);
				return parts;
			}

			if (!hasBody) {
				parts.Body = CreatePart(table, BodyName, frame, scale);
				parts.Body.AddComponent<CabinetComponent>();
				AddMesh(parts.Body, GenericCabinetMesh.Body(size), CreateLitMaterial("Generic Cabinet", BodyColor));
			}
			if (!hasBackbox) {
				CreateBackbox(table, frame, size, scale, string.IsNullOrWhiteSpace(engineDmdId) ? DefaultDmdId : engineDmdId.Trim(), parts);
				if (hasBody) {
					FitToBody(table, activated ? null : playfield, frame, size, parts.Backbox);
				}
			}
			Logger.Info("Table {Table} got a generic {Parts} ({Width:0.00} x {Length:0.00} m).", table.name,
				parts.Body != null && parts.Backbox != null ? "cabinet and backbox" : parts.Body != null ? "cabinet" : "backbox",
				size.Width, size.Length);
			return parts;
		}

		/// <summary>
		/// Hides the cabinet's body: the renderers under the table's <see cref="CabinetComponent"/>s, except the
		/// backbox, the screens' target renderers and every display, which stay. For showing another body in its place.
		/// </summary>
		/// <returns>Shows what it hid again when disposed.</returns>
		public static IDisposable HideBody(TableComponent table)
		{
			if (!table) {
				throw new ArgumentNullException(nameof(table));
			}
			var keep = new HashSet<Renderer>();
			foreach (var screen in table.GetComponentsInChildren<CabinetScreenComponent>(true)) {
				var target = screen.TargetRenderer;
				if (target != null) {
					keep.Add(target);
				}
			}
			foreach (var display in table.GetComponentsInChildren<DisplayComponent>(true)) {
				keep.UnionWith(display.GetComponentsInChildren<Renderer>(true));
			}
			// score reels can sit anywhere, apart from the display that turns them
			foreach (var reels in table.GetComponentsInChildren<ScoreReelDisplayComponent>(true)) {
				if (reels.ReelObjects == null) {
					continue;
				}
				foreach (var reel in reels.ReelObjects) {
					if (reel != null) {
						keep.UnionWith(reel.GetComponentsInChildren<Renderer>(true));
					}
				}
			}
			var hidden = new List<Renderer>();
			foreach (var cabinet in table.GetComponentsInChildren<CabinetComponent>(true)) {
				foreach (var renderer in cabinet.GetComponentsInChildren<Renderer>(true)) {
					if (!renderer.enabled || keep.Contains(renderer) || renderer.GetComponentInParent<BackboxComponent>(true) != null) {
						continue;
					}
					renderer.enabled = false;
					hidden.Add(renderer);
				}
			}
			return new BodyVisibility(hidden);
		}

		private sealed class BodyVisibility : IDisposable
		{
			private List<Renderer> _hidden;

			public BodyVisibility(List<Renderer> hidden) => _hidden = hidden;

			public void Dispose()
			{
				if (_hidden == null) {
					return;
				}
				foreach (var renderer in _hidden) {
					if (renderer != null) {
						renderer.enabled = true;
					}
				}
				_hidden = null;
			}
		}

		private static void CreateBackbox(TableComponent table, in TableReferenceFrame frame, in GenericCabinetSize size, float scale,
			string dmdId, GenericCabinetParts parts)
		{
			var backbox = CreatePart(table, BackboxName, frame, scale);
			backbox.AddComponent<BackboxComponent>();
			AddMesh(backbox, GenericCabinetMesh.Backbox(size), CreateLitMaterial("Generic Backbox", BackboxColor));
			parts.Backbox = backbox;

			size.Backglass(out var glassCenter, out var glassSize);
			var glass = CreateChild(backbox, "Backglass", glassCenter);
			AddMesh(glass, GenericCabinetMesh.Screen(glassSize, "Generic Backglass"), CreateScreenMaterial("Generic Backglass"));
			parts.BackglassScreen = glass.AddComponent<CabinetScreenComponent>();
			parts.BackglassScreen.Role = CabinetScreenRole.Backglass;

			size.Dmd(out var dmdCenter, out var dmdSize);
			var dmd = CreateChild(backbox, "DMD", dmdCenter);
			var dmdScreen = CreateChild(dmd, "DMD Screen", Vector3.zero);
			AddMesh(dmdScreen, GenericCabinetMesh.Screen(dmdSize, "Generic DMD"), CreateScreenMaterial("Generic DMD"));
			parts.DmdScreen = dmdScreen.AddComponent<CabinetScreenComponent>();
			parts.DmdScreen.Role = CabinetScreenRole.Dmd;
			// the engine's DMD lives under the hide root, so it stays active while the engine may claim the screen
			parts.DmdScreen.HideRoot = dmd;

			if (HasDisplay(table, dmdId)) {
				return;
			}
			// just in front of the screen; it has no renderer until the engine asks for the display
			var engineDmd = CreateChild(dmd, "Engine DMD", new Vector3(0f, 0f, -GenericCabinetSize.SurfaceOffset));
			parts.EngineDmd = engineDmd.AddComponent<DotMatrixDisplayComponent>();
			parts.EngineDmd.Id = dmdId;
			parts.EngineDmd.Emission = EngineDmdEmission;
			// fitted into the slot, again whenever the engine gives the display another size (a 128x16 DMD is
			// twice as wide for its height as the 4:1 slot)
			var display = parts.EngineDmd;
			var slot = new Vector2(dmdSize.x, dmdSize.y);
			FitDisplay(display, slot);
			display.MeshRegenerated += () => FitDisplay(display, slot);
		}

		/// <summary>Scales a display uniformly so that it fills a slot as far as its aspect lets it.</summary>
		internal static void FitDisplay(DisplayComponent display, Vector2 slot)
		{
			if (!display) {
				return;
			}
			var mesh = display.MeshSize;
			if (mesh.x <= 0f || mesh.y <= 0f) {
				return;
			}
			var scale = Mathf.Min(slot.x / mesh.x, slot.y / mesh.y);
			display.transform.localScale = new Vector3(scale, scale, scale);
		}

		// Only a display the display player will find counts: on a branch that's active up to the table (the table
		// itself may not be active yet). It connects disabled components too. A display under the hide root of a
		// screen other than the DMD's still counts, since whether the binder hides it depends on the plugins: a
		// second display with the same id would take its frames instead.
		private static bool HasDisplay(TableComponent table, string id)
		{
			var screens = table.GetComponentsInChildren<CabinetScreenComponent>(true);
			foreach (var display in table.GetComponentsInChildren<DisplayComponent>(true)) {
				if (display.Id != id || !IsActiveUpTo(display.transform, table.transform)) {
					continue;
				}
				foreach (var screen in screens) {
					if (screen.Role != CabinetScreenRole.Dmd && screen.HideRoot != null && display.transform.IsChildOf(screen.HideRoot.transform)) {
						Logger.Warn("The {Id} display of table {Table} is under the hide root of {Screen}, which hides it when no plugin shows there.",
							id, table.name, screen.name);
						break;
					}
				}
				return true;
			}
			return false;
		}

		private static bool IsActiveUpTo(Transform t, Transform root)
		{
			for (; t != null && t != root; t = t.parent) {
				if (!t.gameObject.activeSelf) {
					return false;
				}
			}
			return true;
		}

		// A part's space is the frame's, moved back to the front of the lockbar: the floor below it, level, z
		// towards the backbox, in metres. It hangs under the table root, but is sized in world space: the size
		// already scales with the table (GenericCabinetSize.For), while the floor stays at the frame's.
		private static GameObject CreatePart(TableComponent table, string name, in TableReferenceFrame frame, float scale)
		{
			var part = new GameObject(name);
			var t = part.transform;
			t.SetParent(table.transform, false);
			t.SetPositionAndRotation((Vector3)frame.ToWorld(new global::Unity.Mathematics.float3(0f, 0f, -GenericCabinetSize.LockbarDepth * 0.5f)),
				frame.Rotation);
			t.localScale = Vector3.one / scale;
			return part;
		}

		// How much bigger the table is than its physical size: the playfield's and lockbar's sizes are measured
		// unscaled. Tables are scaled uniformly; for one that isn't, it's the mean.
		private static float UniformScale(Transform root)
		{
			var s = root.lossyScale;
			var scale = (Mathf.Abs(s.x) + Mathf.Abs(s.y) + Mathf.Abs(s.z)) / 3f;
			return scale > 1e-4f && !float.IsInfinity(scale) ? scale : 1f;
		}

		// A backbox for an authored body sits on its rear end: on the highest point of the body under its
		// footprint, flush with the body's back. Measured from the body's meshes in the frame's space, without
		// displays and screens; a body without any keeps the generic position. A playfield that isn't activated yet takes
		// what is under it along when it tilts, so that is measured where it will be.
		private static void FitToBody(TableComponent table, PlayfieldComponent tilting, in TableReferenceFrame frame, in GenericCabinetSize size, GameObject backbox)
		{
			var screens = new HashSet<Renderer>();
			foreach (var screen in table.GetComponentsInChildren<CabinetScreenComponent>(true)) {
				var target = screen.TargetRenderer;
				if (target != null) {
					screens.Add(target);
				}
			}
			// readable meshes as their triangles in the frame's space, the others as their bounds
			var meshes = new List<(Vector3[] Points, int[] Triangles)>();
			var boxes = new List<(Vector3 Min, Vector3 Max)>();
			var back = float.MinValue;
			var vertices = new List<Vector3>();
			var tilt = tilting
				? (Matrix4x4)TableReferenceFrame.ActivatedPlayfieldToWorld(tilting.transform, tilting.RenderSlope) * tilting.transform.worldToLocalMatrix
				: Matrix4x4.identity;
			foreach (var cabinet in table.GetComponentsInChildren<CabinetComponent>(true)) {
				foreach (var filter in cabinet.GetComponentsInChildren<MeshFilter>(true)) {
					var mesh = filter.sharedMesh;
					if (mesh == null || filter.GetComponentInParent<DisplayComponent>(true) != null
						|| filter.TryGetComponent<Renderer>(out var renderer) && screens.Contains(renderer)
						|| !IsActiveUpTo(filter.transform, table.transform)) {
						continue;
					}
					var toWorld = filter.transform.localToWorldMatrix;
					if (tilting && filter.transform.IsChildOf(tilting.transform)) {
						toWorld = tilt * toWorld;
					}
					if (mesh.isReadable) {
						mesh.GetVertices(vertices);
						var points = new Vector3[vertices.Count];
						for (var i = 0; i < points.Length; i++) {
							points[i] = (Vector3)frame.FromWorld(toWorld.MultiplyPoint3x4(vertices[i]));
							back = Mathf.Max(back, points[i].z);
						}
						meshes.Add((points, mesh.triangles));
					} else {
						FrameBounds(mesh.bounds, toWorld, frame, out var min, out var max);
						boxes.Add((min, max));
						back = Mathf.Max(back, max.z);
					}
				}
			}
			if (back == float.MinValue) {
				return;
			}
			// the highest point under the backbox's footprint: the vertices in it, and where the edges cross
			// its front, which a deck sloping down towards the back is highest at
			// and its sides, so trim beside the backbox doesn't lift it
			var rear = back - size.BackboxDepth;
			var half = size.BackboxWidth * 0.5f;
			bool Under(Vector3 p) => p.z >= rear - 1e-5f && p.x >= -half - 1e-5f && p.x <= half + 1e-5f;
			var top = float.MinValue;
			var polygon = new List<Vector3>(8);
			var clipped = new List<Vector3>(8);
			foreach (var (points, triangles) in meshes) {
				foreach (var p in points) {
					if (Under(p) && p.y > top) {
						top = p.y;
					}
				}
				// each triangle clipped to the footprint (behind its front, between its sides): its highest
				// point there is a corner of what's left
				for (var i = 0; i + 2 < triangles.Length; i += 3) {
					polygon.Clear();
					polygon.Add(points[triangles[i]]);
					polygon.Add(points[triangles[i + 1]]);
					polygon.Add(points[triangles[i + 2]]);
					ClipPolygon(polygon, clipped, p => p.z - rear);
					ClipPolygon(polygon, clipped, p => p.x + half);
					ClipPolygon(polygon, clipped, p => half - p.x);
					foreach (var p in polygon) {
						if (p.y > top) {
							top = p.y;
						}
					}
				}
			}
			// coarser: the whole mesh where it reaches into the footprint
			foreach (var (min, max) in boxes) {
				if (max.z >= rear && max.x >= -half && min.x <= half && max.y > top) {
					top = max.y;
				}
			}
			if (top == float.MinValue) {
				return;
			}
			// the part's origin is LockbarDepth / 2 behind the frame's
			var length = back + GenericCabinetSize.LockbarDepth * 0.5f;
			backbox.transform.position += (Quaternion)frame.Rotation * new Vector3(0f, top - size.BackboxBottom, length - size.Length);
		}

		// Keeps the part of a convex polygon where the distance is not negative (Sutherland-Hodgman).
		private static void ClipPolygon(List<Vector3> polygon, List<Vector3> buffer, Func<Vector3, float> distance)
		{
			buffer.Clear();
			for (var i = 0; i < polygon.Count; i++) {
				var a = polygon[i];
				var b = polygon[(i + 1) % polygon.Count];
				var da = distance(a);
				var db = distance(b);
				if (da >= 0f) {
					buffer.Add(a);
				}
				if (da >= 0f != db >= 0f) {
					buffer.Add(Vector3.Lerp(a, b, da / (da - db)));
				}
			}
			polygon.Clear();
			polygon.AddRange(buffer);
		}

		// A mesh's bounds in the frame's space.
		private static void FrameBounds(Bounds b, Matrix4x4 toWorld, in TableReferenceFrame frame, out Vector3 min, out Vector3 max)
		{
			min = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
			max = new Vector3(float.MinValue, float.MinValue, float.MinValue);
			for (var i = 0; i < 8; i++) {
				var corner = b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
				var p = (Vector3)frame.FromWorld(toWorld.MultiplyPoint3x4(corner));
				min = Vector3.Min(min, p);
				max = Vector3.Max(max, p);
			}
		}

		private static GameObject CreateChild(GameObject parent, string name, Vector3 localPosition)
		{
			var child = new GameObject(name);
			child.transform.SetParent(parent.transform, false);
			child.transform.localPosition = localPosition;
			return child;
		}

		private static void AddMesh(GameObject go, Mesh mesh, Material material)
		{
			go.AddComponent<MeshFilter>().sharedMesh = mesh;
			var renderer = go.AddComponent<MeshRenderer>();
			renderer.sharedMaterial = material;
		}

		private static Material CreateLitMaterial(string name, Color color)
		{
			Material material = null;
			var converter = RenderPipeline.Current?.MaterialConverter;
			if (converter != null) {
				var pbr = new VisualPinball.Engine.VPT.PbrMaterial(new VisualPinball.Engine.VPT.Material(name)) { MaterialType = VisualPinball.Engine.VPT.MaterialType.Standard };
				material = converter.CreateMaterial(pbr, null);
			}
			if (material == null) {
				material = new UnityEngine.Material(Shader.Find("Standard"));
			}
			material.name = name;
			material.color = color;
			return material;
		}

		/// <summary>
		/// Makes the unlit material of a generic screen, set by the render pipeline's package: it has a template that
		/// keeps the unlit shader in a build, which finding the shader by name doesn't.
		/// </summary>
		public static Func<Material> ScreenMaterialSource;

		// unlit where the pipeline has it, so what a plugin shows is as bright as it is; black while it shows nothing
		private static Material CreateScreenMaterial(string name)
		{
			var material = ScreenMaterialSource?.Invoke();
			if (material == null) {
				var hdrp = GraphicsSettings.currentRenderPipeline != null && GraphicsSettings.currentRenderPipeline.GetType().Name.StartsWith("HDRenderPipeline");
				var shader = Shader.Find(hdrp ? "HDRP/Unlit" : "Universal Render Pipeline/Unlit");
				if (shader != null) {
					material = new UnityEngine.Material(shader) { color = Color.white };
				}
			}
			if (material == null) {
				Logger.Warn("No unlit material for the generic screens, they take the scene's light.");
				material = CreateLitMaterial(name, Color.white);
			}
			material.name = name;
			SetBlack(material);
			return material;
		}

		private static void SetBlack(UnityEngine.Material material)
		{
			var property = CabinetScreenBinder.TextureProperty(material, null);
			if (property != null) {
				material.SetTexture(property, Texture2D.blackTexture);
			}
		}
	}
}
