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
using System.Buffers.Binary;
using System.IO;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace VisualPinball.Unity
{
	/// <summary>The block-compressed formats a package's generated lighting is stored in.</summary>
	public enum VpeDdsFormat
	{
		/// <summary>BC6H, unsigned half floats, RGB: skies, reflection probes, colour lightmaps. Always linear.</summary>
		Bc6h,
		/// <summary>BC7, RGBA, linear: directional lightmaps, whose alpha the shader divides by.</summary>
		Bc7,
		/// <summary>BC7, RGBA, sRGB.</summary>
		Bc7Srgb,
	}

	/// <summary>
	/// A DDS file (the DX10 header variant) with a BC6H or BC7 2D texture or cubemap and its mips, as the room
	/// exporter writes generated lighting: GPU-ready, so the player uploads it without decoding or encoding.
	/// </summary>
	///
	/// <remarks>
	/// The pixel data is face by face, each with its mips from the largest down, as DDS stores it, which is also
	/// how <see cref="Texture2D.LoadRawTextureData(byte[])"/> takes a 2D texture's mip chain.
	/// </remarks>
	public sealed class VpeDdsImage
	{
		public const int MaxSize = 16384;
		public const int MaxMips = 15;
		/// <summary>
		/// The most pixel data one file may hold unless the reader allows less: a 2048² cubemap with all its mips is
		/// 32 MiB as BC6H, a 4096² lightmap 21 MiB. Checked from the header, before anything is allocated.
		/// </summary>
		public const long MaxDataBytes = 64L << 20;

		private const uint Magic = 0x20534444; // "DDS "
		private const int HeaderSize = 124;
		private const int Dx10HeaderSize = 20;
		/// <summary>Where the pixel data starts in a file: magic, header and DX10 header.</summary>
		public const int DataOffset = 4 + HeaderSize + Dx10HeaderSize;
		private const int PixelFormatSize = 32;

		private const uint FourCcDx10 = 0x30315844; // "DX10"
		private const uint DdsdCaps = 0x1, DdsdHeight = 0x2, DdsdWidth = 0x4, DdsdPixelFormat = 0x1000, DdsdMipMapCount = 0x20000, DdsdLinearSize = 0x80000;
		private const uint DdpfFourCc = 0x4;
		private const uint DdsCapsComplex = 0x8, DdsCapsTexture = 0x1000, DdsCapsMipMap = 0x400000;
		private const uint DdsCaps2Cubemap = 0x200, DdsCaps2AllFaces = 0xFC00;
		private const uint DxgiBc6hUf16 = 95, DxgiBc6hSf16 = 96, DxgiBc7Unorm = 98, DxgiBc7UnormSrgb = 99;
		private const uint D3d10ResourceDimensionTexture2D = 3;
		private const uint MiscTextureCube = 0x4;

		public int Width { get; private set; }
		public int Height { get; private set; }
		public int MipCount { get; private set; }
		/// <summary>1 for a 2D texture, 6 for a cubemap.</summary>
		public int Faces { get; private set; }
		public VpeDdsFormat Format { get; private set; }
		public bool IsCubemap => Faces == 6;

		/// <summary>The pixel data, without any header.</summary>
		public byte[] Data { get; private set; }

		public VpeDdsImage(VpeDdsFormat format, int width, int height, int mipCount, int faces, byte[] data)
		{
			Validate(format, width, height, mipCount, faces);
			var expected = DataLength(width, height, mipCount, faces);
			if (data == null || data.LongLength != expected) {
				throw new InvalidDataException($"The DDS data is {data?.LongLength ?? 0} bytes, {expected} expected.");
			}
			Format = format;
			Width = width;
			Height = height;
			MipCount = mipCount;
			Faces = faces;
			Data = data;
		}

		/// <summary>How many bytes one mip of a block-compressed texture takes (both formats use 16-byte 4×4 blocks).</summary>
		public static long MipLength(int width, int height) => (long)System.Math.Max(1, (width + 3) / 4) * System.Math.Max(1, (height + 3) / 4) * 16;

		/// <summary>How many bytes a face's whole mip chain takes.</summary>
		public static long ChainLength(int width, int height, int mipCount)
		{
			long length = 0;
			for (var mip = 0; mip < mipCount; mip++) {
				length += MipLength(System.Math.Max(1, width >> mip), System.Math.Max(1, height >> mip));
			}
			return length;
		}

		public static long DataLength(int width, int height, int mipCount, int faces) => ChainLength(width, height, mipCount) * faces;

		/// <summary>The most mips a texture of this size has: down to 1×1.</summary>
		public static int FullMipCount(int width, int height)
		{
			var count = 1;
			var size = System.Math.Max(width, height);
			while (size > 1) {
				size >>= 1;
				count++;
			}
			return count;
		}

		/// <summary>Where a face's mip starts in <see cref="Data"/>.</summary>
		public long Offset(int face, int mip)
		{
			var offset = ChainLength(Width, Height, MipCount) * face;
			return offset + ChainLength(Width, Height, mip);
		}

		public GraphicsFormat GraphicsFormat => ToGraphicsFormat(Format);

		public static GraphicsFormat ToGraphicsFormat(VpeDdsFormat format) => format switch {
			VpeDdsFormat.Bc6h => GraphicsFormat.RGB_BC6H_UFloat,
			VpeDdsFormat.Bc7 => GraphicsFormat.RGBA_BC7_UNorm,
			_ => GraphicsFormat.RGBA_BC7_SRGB,
		};

		/// <summary>Whether this GPU can sample the format.</summary>
		public static bool IsSupported(VpeDdsFormat format) => SystemInfo.IsFormatSupported(ToGraphicsFormat(format), GraphicsFormatUsage.Sample);

		#region Reading

		/// <summary>
		/// Reads a DDS file. Throws <see cref="InvalidDataException"/> for anything but what the format allows, and
		/// for more than <paramref name="maxDataBytes"/> of pixels.
		/// </summary>
		public static VpeDdsImage Parse(byte[] bytes, long maxDataBytes = MaxDataBytes)
		{
			if (bytes == null || bytes.Length < DataOffset) {
				throw new InvalidDataException("This is no DDS file: it is too short.");
			}
			var layout = ParseHeader(bytes.AsSpan(0, DataOffset), bytes.LongLength, maxDataBytes);
			var data = new byte[layout.Length];
			Buffer.BlockCopy(bytes, DataOffset, data, 0, data.Length);
			return new VpeDdsImage(layout.Format, layout.Width, layout.Height, layout.MipCount, layout.Faces, data);
		}

		/// <summary>
		/// Reads a DDS file of <paramref name="fileLength"/> bytes from a stream, such as a package entry's. The
		/// header is checked against the length and <paramref name="maxDataBytes"/> before the pixels are allocated,
		/// and they are read straight into the image's buffer.
		/// </summary>
		public static VpeDdsImage Parse(Stream stream, long fileLength, long maxDataBytes = MaxDataBytes)
		{
			if (stream == null) {
				throw new ArgumentNullException(nameof(stream));
			}
			if (fileLength < DataOffset) {
				throw new InvalidDataException("This is no DDS file: it is too short.");
			}
			var header = new byte[DataOffset];
			ReadExactly(stream, header);
			var layout = ParseHeader(header, fileLength, maxDataBytes);
			var data = new byte[layout.Length];
			ReadExactly(stream, data);
			if (stream.ReadByte() >= 0) {
				throw new InvalidDataException("The DDS file is longer than its header says.");
			}
			return new VpeDdsImage(layout.Format, layout.Width, layout.Height, layout.MipCount, layout.Faces, data);
		}

		private readonly struct Layout
		{
			public readonly VpeDdsFormat Format;
			public readonly int Width, Height, MipCount, Faces;
			public readonly long Length;

			public Layout(VpeDdsFormat format, int width, int height, int mipCount, int faces, long length)
			{
				Format = format; Width = width; Height = height; MipCount = mipCount; Faces = faces; Length = length;
			}
		}

		private static Layout ParseHeader(ReadOnlySpan<byte> span, long fileLength, long maxDataBytes)
		{
			if (U32(span, 0) != Magic || U32(span, 4) != HeaderSize) {
				throw new InvalidDataException("This is no DDS file.");
			}
			var flags = U32(span, 8);
			if ((flags & (DdsdHeight | DdsdWidth)) != (DdsdHeight | DdsdWidth)) {
				throw new InvalidDataException("The DDS header has no size.");
			}
			var height = (int)System.Math.Min(U32(span, 12), int.MaxValue);
			var width = (int)System.Math.Min(U32(span, 16), int.MaxValue);
			var mipCount = (flags & DdsdMipMapCount) != 0 ? (int)System.Math.Min(U32(span, 28), int.MaxValue) : 1;
			if (mipCount == 0) {
				mipCount = 1;
			}
			// the pixel format at 76: its size, flags and fourCC
			if (U32(span, 76) != PixelFormatSize) {
				throw new InvalidDataException("The DDS pixel format is malformed.");
			}
			if ((U32(span, 80) & DdpfFourCc) == 0 || U32(span, 84) != FourCcDx10) {
				throw new InvalidDataException("Only DDS files with the DX10 header are read.");
			}
			var caps2 = U32(span, 112);
			var dxgi = U32(span, 128);
			var dimension = U32(span, 132);
			var misc = U32(span, 136);
			var arraySize = U32(span, 140);

			VpeDdsFormat format;
			switch (dxgi) {
				case DxgiBc6hUf16: format = VpeDdsFormat.Bc6h; break;
				case DxgiBc7Unorm: format = VpeDdsFormat.Bc7; break;
				case DxgiBc7UnormSrgb: format = VpeDdsFormat.Bc7Srgb; break;
				case DxgiBc6hSf16: throw new InvalidDataException("Signed BC6H isn't supported, only unsigned.");
				default: throw new InvalidDataException($"The DDS format {dxgi} isn't supported, only BC6H and BC7.");
			}
			if (dimension != D3d10ResourceDimensionTexture2D) {
				throw new InvalidDataException("Only 2D textures and cubemaps are read.");
			}
			if (arraySize != 1) {
				throw new InvalidDataException("Texture arrays aren't supported.");
			}
			var cube = (misc & MiscTextureCube) != 0;
			// both headers must say the same: a cubemap with all six faces, or no cubemap
			if (cube ? (caps2 & (DdsCaps2Cubemap | DdsCaps2AllFaces)) != (DdsCaps2Cubemap | DdsCaps2AllFaces) : (caps2 & (DdsCaps2Cubemap | DdsCaps2AllFaces)) != 0) {
				throw new InvalidDataException("The DDS headers disagree on whether this is a cubemap with all six faces.");
			}
			var faces = cube ? 6 : 1;
			Validate(format, width, height, mipCount, faces);
			var length = DataLength(width, height, mipCount, faces);
			if (length > maxDataBytes) {
				throw new InvalidDataException($"The DDS file holds {length} bytes of pixels, more than the {maxDataBytes} allowed.");
			}
			if (fileLength - DataOffset != length) {
				throw new InvalidDataException($"The DDS file has {fileLength - DataOffset} bytes of pixels, its header says {length}.");
			}
			return new Layout(format, width, height, mipCount, faces, length);
		}

		private static void ReadExactly(Stream stream, byte[] buffer)
		{
			var read = 0;
			while (read < buffer.Length) {
				var count = stream.Read(buffer, read, buffer.Length - read);
				if (count <= 0) {
					throw new InvalidDataException("The DDS file is shorter than its header says.");
				}
				read += count;
			}
		}

		private static void Validate(VpeDdsFormat format, int width, int height, int mipCount, int faces)
		{
			if (width < 1 || height < 1 || width > MaxSize || height > MaxSize) {
				throw new InvalidDataException($"A {width}×{height} texture is out of range.");
			}
			if (faces != 1 && faces != 6) {
				throw new InvalidDataException("A texture has one face, or six for a cubemap.");
			}
			if (faces == 6 && width != height) {
				throw new InvalidDataException("A cubemap's faces must be square.");
			}
			// Direct3D creates block-compressed textures only in whole blocks
			if (width % 4 != 0 || height % 4 != 0) {
				throw new InvalidDataException($"A block-compressed texture's size is a multiple of 4, not {width}×{height}.");
			}
			if (mipCount < 1 || mipCount > MaxMips || mipCount > FullMipCount(width, height)) {
				throw new InvalidDataException($"{mipCount} mips don't fit a {width}×{height} texture.");
			}
			if (!Enum.IsDefined(typeof(VpeDdsFormat), format)) {
				throw new InvalidDataException("Unknown format.");
			}
		}

		private static uint U32(ReadOnlySpan<byte> span, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(offset, 4));

		#endregion

		#region Writing

		/// <summary>The image as a DDS file with the DX10 header.</summary>
		public byte[] ToBytes()
		{
			var bytes = new byte[DataOffset + Data.LongLength];
			var span = bytes.AsSpan();
			var flags = DdsdCaps | DdsdHeight | DdsdWidth | DdsdPixelFormat | DdsdLinearSize | (MipCount > 1 ? DdsdMipMapCount : 0);
			W32(span, 0, Magic);
			W32(span, 4, HeaderSize);
			W32(span, 8, flags);
			W32(span, 12, (uint)Height);
			W32(span, 16, (uint)Width);
			W32(span, 20, (uint)MipLength(Width, Height)); // pitch or linear size: the top mip's bytes
			W32(span, 24, 0); // depth
			W32(span, 28, (uint)MipCount);
			// reserved1[11] stays zero, then the pixel format at 76
			W32(span, 76, 32);
			W32(span, 80, DdpfFourCc);
			W32(span, 84, FourCcDx10);
			W32(span, 108, DdsCapsTexture | (MipCount > 1 || IsCubemap ? DdsCapsComplex : 0) | (MipCount > 1 ? DdsCapsMipMap : 0));
			W32(span, 112, IsCubemap ? DdsCaps2Cubemap | DdsCaps2AllFaces : 0);
			W32(span, 128, Format switch {
				VpeDdsFormat.Bc6h => DxgiBc6hUf16,
				VpeDdsFormat.Bc7 => DxgiBc7Unorm,
				_ => DxgiBc7UnormSrgb,
			});
			W32(span, 132, D3d10ResourceDimensionTexture2D);
			W32(span, 136, IsCubemap ? MiscTextureCube : 0);
			W32(span, 140, 1);
			W32(span, 144, 0); // alpha mode unknown
			Buffer.BlockCopy(Data, 0, bytes, DataOffset, Data.Length);
			return bytes;
		}

		private static void W32(Span<byte> span, int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(offset, 4), value);

		#endregion

		#region Upload

		/// <summary>
		/// Uploads a 2D image and returns the texture, which is no longer readable and owned by the caller.
		/// Main thread.
		/// </summary>
		public Texture2D CreateTexture2D(string name = null)
		{
			if (IsCubemap) {
				throw new InvalidOperationException("This DDS image is a cubemap.");
			}
			EnsureSupported();
			var texture = new Texture2D(Width, Height, GraphicsFormat, MipCount, TextureCreationFlags.DontInitializePixels | (MipCount > 1 ? TextureCreationFlags.MipChain : 0)) {
				name = name ?? "DDS",
				wrapMode = TextureWrapMode.Clamp,
				filterMode = MipCount > 1 ? FilterMode.Trilinear : FilterMode.Bilinear,
			};
			try {
				// one face's mip chain is exactly the layout the texture takes its raw data in
				texture.LoadRawTextureData(Data);
				texture.Apply(false, true);
			} catch {
				Destroy(texture);
				throw;
			}
			return texture;
		}

		/// <summary>
		/// Uploads a cubemap face by face and mip by mip and returns it, no longer readable and owned by the caller.
		/// Main thread.
		/// </summary>
		public Cubemap CreateCubemap(string name = null)
		{
			if (!IsCubemap) {
				throw new InvalidOperationException("This DDS image is no cubemap.");
			}
			EnsureSupported();
			var cube = new Cubemap(Width, GraphicsFormat, TextureCreationFlags.DontInitializePixels | (MipCount > 1 ? TextureCreationFlags.MipChain : 0), MipCount) {
				name = name ?? "DDS",
				wrapMode = TextureWrapMode.Clamp,
				filterMode = MipCount > 1 ? FilterMode.Trilinear : FilterMode.Bilinear,
			};
			try {
				for (var face = 0; face < 6; face++) {
					for (var mip = 0; mip < MipCount; mip++) {
						cube.SetPixelData(Data, mip, (CubemapFace)face, (int)Offset(face, mip));
					}
				}
				cube.Apply(false, true);
			} catch {
				Destroy(cube);
				throw;
			}
			return cube;
		}

		private void EnsureSupported()
		{
			if (!IsSupported(Format)) {
				throw new NotSupportedException($"This GPU can't sample {Format} textures.");
			}
		}

		private static void Destroy(UnityEngine.Object obj)
		{
			if (Application.isPlaying) {
				UnityEngine.Object.Destroy(obj);
			} else {
				UnityEngine.Object.DestroyImmediate(obj);
			}
		}

		#endregion
	}
}
