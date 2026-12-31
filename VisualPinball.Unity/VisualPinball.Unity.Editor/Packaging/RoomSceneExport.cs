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
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace VisualPinball.Unity.Editor
{
	/// <summary>
	/// Exports the VR room of a scene that doesn't have to be open: it's opened beside the open ones for as long as the
	/// export takes. One that is open is exported as it is in the editor, with what isn't saved yet.
	/// </summary>
	public static class RoomSceneExport
	{
		// two at once would close the scene the other one still reads
		private static bool _running;

		/// <summary>Writes the room of the scene at <paramref name="scenePath"/> to <paramref name="path"/> (.vpr).</summary>
		/// <exception cref="InvalidOperationException">The scene has no room or several, or its room has errors.</exception>
		public static async Task WriteAsync(string scenePath, string path, IProgress<ExportProgress> progress = null, CancellationToken cancellationToken = default)
		{
			if (_running) {
				throw new InvalidOperationException("Another VR room is being built from its scene. Try again when it's done.");
			}
			_running = true;
			try {
				await WriteSceneAsync(scenePath, path, progress, cancellationToken);
			} finally {
				_running = false;
			}
		}

		private static async Task WriteSceneAsync(string scenePath, string path, IProgress<ExportProgress> progress, CancellationToken cancellationToken)
		{
			progress?.Report(new ExportProgress(0f, "Opening the scene…"));
			await Task.Yield();
			cancellationToken.ThrowIfCancellationRequested();

			var scene = SceneManager.GetSceneByPath(scenePath);
			var listed = scene.IsValid();
			var open = listed && scene.isLoaded;
			// a room's scene may set lightmaps of its own, which don't leave with it
			var lightmaps = LightmapSettings.lightmaps;
			var lightmapsMode = LightmapSettings.lightmapsMode;
			try {
				if (!open) {
					scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
				}
				var room = FindRoom(scene);
				var getsId = !RoomComponent.IsValidId(room.RoomId);
				progress?.Report(new ExportProgress(0.1f, "Preparing the lighting…"));
				await Task.Yield();
				cancellationToken.ThrowIfCancellationRequested();
				var options = RenderPipelineConverter.Current.PrepareRoomExport(room);
				await PackageWriter.ForRoom(room.gameObject, options).WritePackageAsync(path, progress.Within(0.4f, 1f), cancellationToken);
				// players remember a room by its id, so the next export has to find the one this export gave it
				if (getsId && !open && !EditorSceneManager.SaveScene(scene)) {
					throw new InvalidOperationException($"The room's new id couldn't be saved to '{scenePath}'.");
				}
			} finally {
				if (!open && scene.IsValid()) {
					EditorSceneManager.CloseScene(scene, !listed);
					LightmapSettings.lightmapsMode = lightmapsMode;
					LightmapSettings.lightmaps = lightmaps;
				}
			}
		}

		private static RoomComponent FindRoom(Scene scene)
		{
			var rooms = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<RoomComponent>(false))
				.Where(room => room.gameObject.activeInHierarchy).ToArray();
			return rooms.Length switch {
				1 => rooms[0],
				0 => throw new InvalidOperationException($"The scene '{scene.name}' has no VR room: no active object has a Room component."),
				_ => throw new InvalidOperationException($"The scene '{scene.name}' has {rooms.Length} VR rooms, and a table carries one."),
			};
		}
	}
}
