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
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace VisualPinball.Unity
{
	/// <summary>
	/// Checks an untrusted GLB before glTFast decodes it: self-contained (no buffer or image URIs, data URIs
	/// included), and its images, read from their headers, decoded with their mips within a budget. Every image
	/// counts, also those no texture uses, since glTFast decodes them all, and once for each way it's sampled, since
	/// glTFast makes a texture of each.
	/// </summary>
	public static class VpeGlbPreflight
	{
		/// <summary>The JSON chunk at most.</summary>
		public const int MaxJsonBytes = 64 << 20;
		/// <summary>An image's side at most.</summary>
		public const int MaxImageSide = 16384;

		private const uint Magic = 0x46546C67; // glTF
		private const uint JsonChunk = 0x4E4F534A;
		private const uint BinChunk = 0x004E4942;

		/// <summary>
		/// The bytes the GLB's images take decoded as RGBA with their mips. Throws <see cref="InvalidPackageException"/>
		/// when the GLB isn't self-contained, an image isn't PNG, JPEG or KTX2, or they take more than <paramref name="maxBytes"/>.
		/// </summary>
		public static long CheckImages(byte[] glb, long maxBytes, string what)
		{
			if (glb == null || glb.Length < 20 || U32(glb, 0) != Magic || U32(glb, 4) != 2) {
				throw new InvalidPackageException($"The {what}'s scene is no binary glTF 2.0.");
			}
			var jsonLength = U32(glb, 12);
			if (U32(glb, 16) != JsonChunk || jsonLength > MaxJsonBytes || 20L + jsonLength > glb.Length) {
				throw new InvalidPackageException($"The {what}'s scene has no readable JSON chunk.");
			}
			JObject json;
			try {
				json = JObject.Parse(Encoding.UTF8.GetString(glb, 20, (int)jsonLength));
			} catch (Exception e) {
				throw new InvalidPackageException($"The {what}'s scene JSON can't be read: {e.Message}", e);
			}
			long binStart = -1, binLength = 0;
			var next = 20L + ((jsonLength + 3) & ~3u);
			if (next + 8 <= glb.Length && U32(glb, (int)next + 4) == BinChunk) {
				binLength = U32(glb, (int)next);
				binStart = next + 8;
				if (binStart + binLength > glb.Length) {
					throw new InvalidPackageException($"The {what}'s scene has a truncated binary chunk.");
				}
			}

			if (json["buffers"] is JArray buffers) {
				foreach (var buffer in buffers) {
					if (buffer?["uri"] != null) {
						throw new InvalidPackageException($"The {what}'s scene names an outside buffer; a package's scene is self-contained.");
					}
				}
			}
			var views = json["bufferViews"] as JArray;
			long total = 0;
			if (json["images"] is JArray images) {
				var variants = SamplerVariants(json);
				for (var i = 0; i < images.Count; i++) {
					var image = images[i] as JObject;
					if (image == null || image["uri"] != null) {
						throw new InvalidPackageException($"The {what}'s scene image {i} isn't in the GLB; a package's scene is self-contained.");
					}
					var viewIndex = Integer(image["bufferView"], -1);
					var view = views != null && viewIndex >= 0 && viewIndex < views.Count ? views[(int)viewIndex] as JObject : null;
					if (view == null || binStart < 0 || Integer(view["buffer"], -1) != 0) {
						throw new InvalidPackageException($"The {what}'s scene image {i} has no data in the GLB.");
					}
					var offset = Integer(view["byteOffset"], 0);
					var length = Integer(view["byteLength"], -1);
					if (offset < 0 || length <= 0 || offset > binLength || length > binLength - offset) {
						throw new InvalidPackageException($"The {what}'s scene image {i} lies outside the GLB's data.");
					}
					var (width, height) = Dimensions(glb, (int)(binStart + offset), (int)length)
						?? throw new InvalidPackageException($"The {what}'s scene image {i} is no PNG, JPEG or KTX2 image.");
					if (width <= 0 || height <= 0 || width > MaxImageSide || height > MaxImageSide) {
						throw new InvalidPackageException($"The {what}'s scene image {i} is {width}×{height}; images are at most {MaxImageSide} on a side.");
					}
					total += DecodedBytes(width, height, true) * (variants.TryGetValue(i, out var samplers) ? samplers.Count : 1);
					if (total > maxBytes) {
						throw new InvalidPackageException($"The {what}'s images take more than the {maxBytes >> 20} MiB they may, decoded.");
					}
				}
			}
			return total;
		}

		// The samplers each image is used with, by the filter and wrap modes glTFast makes of them: it shares a
		// texture between those that come out the same.
		private static Dictionary<long, HashSet<(FilterMode, TextureWrapMode, TextureWrapMode)>> SamplerVariants(JObject json)
		{
			var variants = new Dictionary<long, HashSet<(FilterMode, TextureWrapMode, TextureWrapMode)>>();
			if (json["textures"] is not JArray textures) {
				return variants;
			}
			var samplers = json["samplers"] as JArray;
			foreach (var texture in textures.OfType<JObject>()) {
				var index = Integer(texture["sampler"], -1);
				var sampler = samplers != null && index >= 0 && index < samplers.Count ? samplers[(int)index] as JObject : null;
				var key = (Filter(sampler), Wrap(sampler?["wrapS"]), Wrap(sampler?["wrapT"]));
				Add(texture["source"], key);
				// KHR_texture_basisu and the like name another image
				if (texture["extensions"] is JObject extensions) {
					foreach (var extension in extensions.Properties()) {
						Add((extension.Value as JObject)?["source"], key);
					}
				}
			}
			return variants;

			void Add(JToken source, (FilterMode, TextureWrapMode, TextureWrapMode) key)
			{
				var image = Integer(source, -1);
				if (image < 0) {
					return;
				}
				if (!variants.TryGetValue(image, out var keys)) {
					variants[image] = keys = new HashSet<(FilterMode, TextureWrapMode, TextureWrapMode)>();
				}
				keys.Add(key);
			}

			static FilterMode Filter(JObject sampler) => Integer(sampler?["minFilter"], -1) switch {
				9987 => FilterMode.Trilinear,
				9728 or 9984 or 9986 => FilterMode.Point,
				_ => Integer(sampler?["magFilter"], -1) == 9728 ? FilterMode.Point : FilterMode.Bilinear,
			};

			static TextureWrapMode Wrap(JToken mode) => Integer(mode, -1) switch {
				33071 => TextureWrapMode.Clamp,
				33648 => TextureWrapMode.Mirror,
				_ => TextureWrapMode.Repeat,
			};
		}

		// an index, offset or length; -1, which none of them can be, for anything that's no integer of a sensible size
		private static long Integer(JToken token, long missing)
		{
			if (token == null) {
				return missing;
			}
			try {
				return token.Type == JTokenType.Integer ? (long)token : -1;
			} catch (OverflowException) {
				return -1;
			}
		}

		/// <summary>What an image takes decoded as RGBA, 8 bits a channel, with or without its mips down to 1×1.</summary>
		internal static long DecodedBytes(int width, int height, bool mips)
		{
			var bytes = (long)width * height * 4;
			while (mips && (width > 1 || height > 1)) {
				width = System.Math.Max(1, width >> 1);
				height = System.Math.Max(1, height >> 1);
				bytes += (long)width * height * 4;
			}
			return bytes;
		}

		/// <summary>An image file's size from its header, or null when it's no PNG, JPEG or KTX2.</summary>
		internal static (int Width, int Height)? Dimensions(byte[] image) => Dimensions(image, 0, image.Length);

		// width and height from the image's header, or null when it's none of the formats glTFast reads
		private static (int Width, int Height)? Dimensions(byte[] b, int start, int length)
		{
			var end = start + length;
			// PNG: signature, then IHDR's width and height, big-endian
			if (length >= 24 && b[start] == 0x89 && b[start + 1] == 0x50 && b[start + 2] == 0x4E && b[start + 3] == 0x47) {
				return ((int)Be32(b, start + 16), (int)Be32(b, start + 20));
			}
			// KTX2: the identifier, then vkFormat, typeSize, pixelWidth, pixelHeight, little-endian
			if (length >= 28 && b[start] == 0xAB && b[start + 1] == 0x4B && b[start + 2] == 0x54 && b[start + 3] == 0x58
				&& b[start + 4] == 0x20 && b[start + 5] == 0x32 && b[start + 6] == 0x30 && b[start + 7] == 0xBB) {
				return ((int)U32(b, start + 20), (int)System.Math.Max(1u, U32(b, start + 24)));
			}
			// JPEG: the first start-of-frame segment
			if (length >= 4 && b[start] == 0xFF && b[start + 1] == 0xD8) {
				var pos = start + 2;
				while (pos + 4 <= end) {
					if (b[pos] != 0xFF) {
						return null;
					}
					var marker = b[pos + 1];
					if (marker == 0xFF) {
						pos++;
						continue;
					}
					if (marker == 0xD8 || marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7)) {
						pos += 2;
						continue;
					}
					var segment = (b[pos + 2] << 8) | b[pos + 3];
					if (marker >= 0xC0 && marker <= 0xCF && marker != 0xC4 && marker != 0xC8 && marker != 0xCC) {
						if (pos + 9 > end) {
							return null;
						}
						return ((b[pos + 7] << 8) | b[pos + 8], (b[pos + 5] << 8) | b[pos + 6]);
					}
					if (segment < 2) {
						return null;
					}
					pos += 2 + segment;
				}
			}
			return null;
		}

		private static uint U32(byte[] b, int i) => (uint)(b[i] | (b[i + 1] << 8) | (b[i + 2] << 16) | (b[i + 3] << 24));

		private static uint Be32(byte[] b, int i) => (uint)((b[i] << 24) | (b[i + 1] << 16) | (b[i + 2] << 8) | b[i + 3]);
	}
}
