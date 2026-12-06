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

using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

namespace VisualPinball.Unity
{
	/// <summary>
	/// The size of a generic cabinet, in metres, in its own space: x to the right, y up from the floor, z from the
	/// front of the lockbar towards the backbox.
	/// </summary>
	public struct GenericCabinetSize
	{
		/// <summary>Outer width of the body.</summary>
		public float Width;
		/// <summary>Length of the body, from the front of the lockbar to its back.</summary>
		public float Length;
		/// <summary>Height of the top of the lockbar above the floor.</summary>
		public float LockbarHeight;
		/// <summary>How much higher the body's walls are at the back than at the front.</summary>
		public float BackRise;
		/// <summary>Height of the body's underside above the floor; legs go down from there.</summary>
		public float BodyBottom;
		public float BackboxWidth;
		public float BackboxHeight;
		public float BackboxDepth;

		public const float LockbarThickness = 0.03f;
		public const float LockbarDepth = 0.07f;
		public const float LegSize = 0.06f;
		/// <summary>Thickness of the body's walls and bottom.</summary>
		public const float WallThickness = 0.02f;

		/// <summary>Room between the playfield's back edge and the backbox, which stands behind it.</summary>
		public const float BackboxGap = 0.02f;

		/// <summary>Height of the top of the body's walls at the front, under the lockbar.</summary>
		public float TopFront => LockbarHeight - LockbarThickness;

		/// <summary>Height of the top of the body's walls at the back, where the backbox stands.</summary>
		public float TopBack => TopFront + BackRise;

		/// <summary>Whether the size makes a cabinet at all.</summary>
		public bool IsValid => Width > 0.1f && Length > 0.2f && LockbarHeight > 0.2f && BodyBottom >= 0f && BodyBottom < TopFront
			&& BackboxWidth > 0.1f && BackboxHeight > 0.1f && BackboxDepth > 0.05f && BackboxDepth < Length;

		/// <summary>
		/// A cabinet around a playfield: as wide as the lockbar, long enough for the playfield and the backbox
		/// behind it, with the proportions of a standard cabinet.
		/// </summary>
		/// <param name="playfieldWidth">Playfield width, in metres.</param>
		/// <param name="playfieldLength">Playfield length, in metres.</param>
		/// <param name="lockbarWidth">Lockbar width, in metres.</param>
		/// <param name="lockbarHeight">Height of the top of the lockbar above the floor, in metres.</param>
		public static GenericCabinetSize For(float playfieldWidth, float playfieldLength, float lockbarWidth, float lockbarHeight)
		{
			const float backboxDepth = 0.28f;
			var width = math.max(lockbarWidth, playfieldWidth + 2f * TableReferenceFrame.EstimatedLockbarSideMargin);
			var length = LockbarDepth * 0.5f + TableReferenceFrame.EstimatedLockbarFrontMargin + playfieldLength + BackboxGap + backboxDepth;
			return new GenericCabinetSize {
				Width = width,
				Length = length,
				LockbarHeight = lockbarHeight,
				// the playfield's own slope, about 6.5 degrees
				BackRise = playfieldLength * 0.11f,
				BodyBottom = math.max(0f, lockbarHeight - 0.4f),
				BackboxWidth = width,
				BackboxHeight = 0.78f * width / 0.72f,
				BackboxDepth = backboxDepth,
			};
		}

		/// <summary>
		/// The cabinet around the playfield of a table's reference frame, for a table scaled by <paramref name="scale"/>:
		/// the playfield and the lockbar grow with it, while the lockbar's height above the floor is the frame's.
		/// </summary>
		public static GenericCabinetSize For(in TableReferenceFrame frame, float scale = 1f)
			=> For(frame.PlayfieldWidth * scale, frame.PlayfieldLength * scale, frame.LockbarWidth * scale, frame.LockbarHeight);

		/// <summary>Height of the backbox's underside: where the walls are at its front, which go on into it.</summary>
		public float BackboxBottom => TopFront + BackRise * BackboxFront / Length;

		/// <summary>Z of the backbox's front face.</summary>
		public float BackboxFront => Length - BackboxDepth;

		/// <summary>Where the backglass is: the centre of its surface on the backbox's front, and its size.</summary>
		public void Backglass(out Vector3 center, out Vector2 size)
		{
			var margin = 0.04f * BackboxWidth / 0.72f;
			var speakerPanel = 0.24f * BackboxHeight / 0.78f;
			size = new Vector2(BackboxWidth - 2f * margin, BackboxHeight - speakerPanel - 2f * margin);
			center = new Vector3(0f, BackboxBottom + speakerPanel + margin + size.y * 0.5f, BackboxFront - SurfaceOffset);
		}

		/// <summary>Where the DMD is: the centre of its surface in the backbox's speaker panel, and its size (4:1).</summary>
		public void Dmd(out Vector3 center, out Vector2 size)
		{
			var speakerPanel = 0.24f * BackboxHeight / 0.78f;
			var width = 0.36f * BackboxWidth / 0.72f;
			size = new Vector2(width, width / 4f);
			center = new Vector3(0f, BackboxBottom + speakerPanel * 0.5f, BackboxFront - SurfaceOffset);
		}

		/// <summary>How far in front of the backbox the screens float, so they don't fight its faces.</summary>
		public const float SurfaceOffset = 0.002f;
	}

	/// <summary>
	/// Builds the meshes of a generic cabinet from its size: the body (box, lockbar, legs), the backbox, and the
	/// flat screens on it. Usable anywhere a cabinet has to be drawn, e.g. for a table that has none, a fitted body
	/// or a preview.
	/// </summary>
	public static class GenericCabinetMesh
	{
		/// <summary>
		/// The body: open at the top, where the playfield lies, with walls rising towards the back, the lockbar on
		/// the front wall and four legs.
		/// </summary>
		public static Mesh Body(in GenericCabinetSize size)
		{
			var builder = new Builder();
			var hw = size.Width * 0.5f;
			var t = GenericCabinetSize.WallThickness;
			var bottom = size.BodyBottom;
			var length = size.Length;
			var topFront = size.TopFront;
			var backRise = size.BackRise;
			float Top(float z) => topFront + backRise * z / length;
			// the floor of the body
			builder.Box(new Vector3(-hw, bottom, 0f), new Vector3(hw, bottom + t, length));
			// the side walls, their tops rising towards the back
			foreach (var x in new[] { -hw, hw - t }) {
				builder.Box(
					new Vector3(x, bottom, 0f), new Vector3(x + t, bottom, 0f),
					new Vector3(x, size.TopFront, 0f), new Vector3(x + t, size.TopFront, 0f),
					new Vector3(x, bottom, length), new Vector3(x + t, bottom, length),
					new Vector3(x, size.TopBack, length), new Vector3(x + t, size.TopBack, length));
			}
			// the front and back walls between them
			builder.Box(new Vector3(-hw + t, bottom, 0f), new Vector3(hw - t, size.TopFront, t));
			builder.Box(new Vector3(-hw + t, bottom, length - t), new Vector3(hw - t, Top(length - t), length));
			// the lockbar on the front wall
			builder.Box(new Vector3(-hw, size.TopFront, 0f), new Vector3(hw, size.LockbarHeight, GenericCabinetSize.LockbarDepth));
			// the legs, at the corners
			var leg = GenericCabinetSize.LegSize;
			foreach (var x in new[] { -hw, hw - leg }) {
				foreach (var z in new[] { 0f, size.Length - leg }) {
					builder.Box(new Vector3(x, 0f, z), new Vector3(x + leg, size.BodyBottom, z + leg));
				}
			}
			return builder.ToMesh("Generic Cabinet Body");
		}

		/// <summary>The backbox, a box standing on the back of the body, its front facing the player.</summary>
		public static Mesh Backbox(in GenericCabinetSize size)
		{
			var builder = new Builder();
			var hw = size.BackboxWidth * 0.5f;
			builder.Box(new Vector3(-hw, size.BackboxBottom, size.BackboxFront), new Vector3(hw, size.BackboxBottom + size.BackboxHeight, size.Length));
			return builder.ToMesh("Generic Backbox");
		}

		/// <summary>A flat screen facing -z (towards the player), centred on the origin, UVs from 0 to 1.</summary>
		public static Mesh Screen(Vector2 size, string name = "Generic Screen")
		{
			var hw = size.x * 0.5f;
			var hh = size.y * 0.5f;
			var mesh = new Mesh {
				name = name,
				vertices = new[] { new Vector3(-hw, -hh, 0f), new Vector3(-hw, hh, 0f), new Vector3(hw, hh, 0f), new Vector3(hw, -hh, 0f) },
				normals = new[] { Vector3.back, Vector3.back, Vector3.back, Vector3.back },
				uv = new[] { new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f) },
				triangles = new[] { 0, 1, 2, 0, 2, 3 },
			};
			mesh.RecalculateBounds();
			mesh.RecalculateTangents();
			return mesh;
		}

		private sealed class Builder
		{
			private readonly List<Vector3> _vertices = new();
			private readonly List<Vector3> _normals = new();
			private readonly List<Vector2> _uvs = new();
			private readonly List<int> _triangles = new();

			public void Box(Vector3 min, Vector3 max)
			{
				Box(new Vector3(min.x, min.y, min.z), new Vector3(max.x, min.y, min.z),
					new Vector3(min.x, max.y, min.z), new Vector3(max.x, max.y, min.z),
					new Vector3(min.x, min.y, max.z), new Vector3(max.x, min.y, max.z),
					new Vector3(min.x, max.y, max.z), new Vector3(max.x, max.y, max.z));
			}

			// corners: bit 0 is +x, bit 1 is +y, bit 2 is +z
			public void Box(Vector3 c0, Vector3 c1, Vector3 c2, Vector3 c3, Vector3 c4, Vector3 c5, Vector3 c6, Vector3 c7)
			{
				var c = new[] { c0, c1, c2, c3, c4, c5, c6, c7 };
				var center = Vector3.zero;
				foreach (var corner in c) {
					center += corner;
				}
				center /= 8f;
				Face(c, center, 0, 2, 6, 4); // -x
				Face(c, center, 1, 5, 7, 3); // +x
				Face(c, center, 0, 4, 5, 1); // -y
				Face(c, center, 2, 3, 7, 6); // +y
				Face(c, center, 0, 1, 3, 2); // -z
				Face(c, center, 4, 6, 7, 5); // +z
			}

			private void Face(Vector3[] c, Vector3 center, int a, int b, int d, int e)
			{
				var quad = new[] { c[a], c[b], c[d], c[e] };
				var normal = Vector3.Cross(quad[1] - quad[0], quad[2] - quad[0]).normalized;
				var faceCenter = (quad[0] + quad[1] + quad[2] + quad[3]) * 0.25f;
				// wound clockwise as seen from outside (Unity's front faces), where the cross product points outwards
				if (Vector3.Dot(normal, faceCenter - center) < 0f) {
					System.Array.Reverse(quad);
					normal = -normal;
				}
				var start = _vertices.Count;
				for (var i = 0; i < 4; i++) {
					_vertices.Add(quad[i]);
					_normals.Add(normal);
				}
				_uvs.Add(new Vector2(0f, 0f));
				_uvs.Add(new Vector2(0f, 1f));
				_uvs.Add(new Vector2(1f, 1f));
				_uvs.Add(new Vector2(1f, 0f));
				_triangles.Add(start);
				_triangles.Add(start + 1);
				_triangles.Add(start + 2);
				_triangles.Add(start);
				_triangles.Add(start + 2);
				_triangles.Add(start + 3);
			}

			public Mesh ToMesh(string name)
			{
				var mesh = new Mesh { name = name };
				mesh.SetVertices(_vertices);
				mesh.SetNormals(_normals);
				mesh.SetUVs(0, _uvs);
				mesh.SetTriangles(_triangles, 0);
				mesh.RecalculateBounds();
				mesh.RecalculateTangents();
				return mesh;
			}
		}
	}
}
