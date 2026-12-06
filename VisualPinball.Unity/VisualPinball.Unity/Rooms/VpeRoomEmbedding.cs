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
using System.IO;
using System.Threading;

namespace VisualPinball.Unity
{
	/// <summary>
	/// Puts an exported room into a table package: its <c>room/</c> subtree as it is, nothing encoded again,
	/// so the room the table carries is the one that was exported (its integrity entries come out the same).
	/// </summary>
	public static class VpeRoomEmbedding
	{
		/// <summary>
		/// Copies the <c>room/</c> subtree of <paramref name="roomPath"/> into <paramref name="target"/> and returns
		/// its descriptor. The room is checked first, as a player would read it. Throws <see cref="InvalidPackageException"/>.
		/// </summary>
		public static VpeRoomDescriptor Embed(string roomPath, IPackageStorage target, CancellationToken cancellationToken = default)
		{
			if (string.IsNullOrWhiteSpace(roomPath) || !File.Exists(roomPath)) {
				throw new InvalidPackageException($"The room to embed, '{roomPath}', doesn't exist.");
			}
			var descriptor = RuntimeRoomReader.ReadDescriptor(roomPath, cancellationToken);
			using var source = PackageApi.StorageManager.OpenStorage(roomPath, cancellationToken);
			var manifest = VpePackageManifestIo.TryRead(source);
			if (manifest == null || VpePackageKinds.Of(manifest) != VpePackageKinds.Room) {
				throw new InvalidPackageException($"'{Path.GetFileName(roomPath)}' isn't a room package (.vpr).");
			}
			// what a player would refuse to load isn't carried either: the same size checks as a load
			RuntimeRoomReader.CheckEntries(source, VpePackageKinds.RoomFolder);
			Copy(source.GetFolder(VpePackageKinds.RoomFolder), target.AddFolder(VpePackageKinds.RoomFolder), cancellationToken);
			return descriptor;
		}

		private static void Copy(IPackageFolder from, IPackageFolder to, CancellationToken cancellationToken)
		{
			from.VisitFiles(file => {
				cancellationToken.ThrowIfCancellationRequested();
				to.AddFile(file.Name).SetData(file.GetData(), IsCompressed(file.Name) ? PackageCompression.Stored : PackageCompression.Default);
			});
			from.VisitFolders(folder => Copy(folder, to.AddFolder(folder.Name), cancellationToken));
		}

		// what deflate wouldn't shrink: stored, like the table's own scene and textures
		private static bool IsCompressed(string name)
		{
			var extension = Path.GetExtension(name);
			return extension.Equals(".glb", StringComparison.OrdinalIgnoreCase)
				|| extension.Equals(".dds", StringComparison.OrdinalIgnoreCase)
				|| extension.Equals(".png", StringComparison.OrdinalIgnoreCase)
				|| extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
				|| extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
				|| extension.Equals(".ogg", StringComparison.OrdinalIgnoreCase)
				|| extension.Equals(".mp3", StringComparison.OrdinalIgnoreCase);
		}
	}
}
