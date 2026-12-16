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

// ReSharper disable InconsistentNaming
// ReSharper disable CheckNamespace

using System;
using System.Collections.Generic;
using NLog;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;
using Logger = NLog.Logger;

namespace VisualPinball.Unity
{
	[PackAs("DotMatrixDisplay")]
	[AddComponentMenu("Pinball/Display/Dot Matrix Display")]
	public class DotMatrixDisplayComponent : DisplayComponent, IPackable
	{
		public override string Id { get => _id; set => _id = value; }
		public override float AspectRatio {
			get => (float)Width / Height;
			set => Width = (int)(Height * value);
		}

		protected override float MeshWidth => AspectRatio * MeshHeight;
		public override float MeshHeight => 0.4f;
		protected override float MeshDepth => 0.01f;

		[SerializeField] private string _id = "dmd0";
		[SerializeField] private Color _litColor = new Color(1, 0.18f, 0);
		[SerializeField] private Color _unlitColor = new Color(0.2f, 0.2f, 0.2f);
		[SerializeField] private int _width = 128;
		[SerializeField] private int _height = 32;
		[SerializeField] private float _padding = 0.2f;
		[SerializeField] private float _roundness = 0.35f;
		[SerializeField] private float _emission = 100f;

		[NonSerialized] private DisplayFrameFormat _frameFormat = DisplayFrameFormat.Dmd4;
		[NonSerialized] private Color32[] _colorBuffer;

		private readonly Dictionary<DisplayFrameFormat, Dictionary<byte, Color32>> _map = new Dictionary<DisplayFrameFormat, Dictionary<byte, Color32>>();

		private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
		private readonly LogThrottle _frameThrottle = new(3, TimeSpan.FromSeconds(30));
		private static readonly int UnlitColorProp = Shader.PropertyToID("__UnlitColor");
		private static readonly int DimensionsProp = Shader.PropertyToID("__Dimensions");
		private static readonly int PaddingProp = Shader.PropertyToID("__Padding");
		private static readonly int RoundnessProp = Shader.PropertyToID("__Roundness");
		private static readonly int EmissionProp = Shader.PropertyToID("__Emission");

		public int Width
		{
			get => _width;
			set => UpdateDimensions(value, _height);
		}

		public int Height
		{
			get => _height;
			set => UpdateDimensions(_width, value);
		}

		public override Color LitColor
		{
			get => _litColor;
			set {
				_litColor = value;
				UpdatePalette(_frameFormat);
			}
		}

		public override Color UnlitColor
		{
			get => _unlitColor;
			set {
				_unlitColor = value;
				var mr = gameObject.GetComponent<MeshRenderer>();
				if (mr != null) {
					mr.sharedMaterial.SetColor(UnlitColorProp, value);
				}
			}
		}

		public float Padding
		{
			get => _padding;
			set {
				_padding = value;
				var mr = gameObject.GetComponent<MeshRenderer>();
				if (mr != null) {
					mr.sharedMaterial.SetFloat(PaddingProp, value);
				}
			}
		}

		public float Roundness
		{
			get => _roundness;
			set {
				_roundness = value;
				var mr = gameObject.GetComponent<MeshRenderer>();
				if (mr != null) {
					mr.sharedMaterial.SetFloat(RoundnessProp, value);
				}
			}
		}

		public float Emission
		{
			get => _emission;
			set {
				_emission = value;
				var mr = gameObject.GetComponent<MeshRenderer>();
				if (mr != null) {
					mr.sharedMaterial.SetFloat(EmissionProp, value);
				}
			}
		}

		#region Packaging

		public byte[] Pack() => DotMatrixDisplayPackable.Pack(this);

		public byte[] PackReferences(Transform root, PackagedRefs refs, PackagedFiles files) => null;

		public void Unpack(byte[] bytes) => DotMatrixDisplayPackable.Unpack(bytes, this);

		public void UnpackReferences(byte[] data, Transform root, PackagedRefs refs, PackagedFiles files) { }

		#endregion

		public override void UpdateDimensions(int width, int height, bool flipX = false)
		{
			Logger.Debug("Updating dimensions of DMD {DisplayId} to {Width}x{Height}.", _id, width, height);
			_width = width;
			_height = height;
			_colorBuffer = new Color32[width * height];
			_texture = new Texture2D(width, height, TextureFormat.RGB24, false);
			_texture.SetPixels32(_colorBuffer);
			_texture.Apply();

			RegenerateMesh(flipX);

			var mr = gameObject.GetComponent<MeshRenderer>();
			mr.sharedMaterial.SetVector(DimensionsProp, new Vector4(_width, _height));
		}

		public override void UpdateColor(Color color)
		{
			base.UpdateColor(color);
			_map.Clear();
		}

		public override void Clear()
		{
			UpdateFrame(DisplayFrameFormat.Dmd2, new byte[_width * _height]);
		}

		public override void UpdateFrame(DisplayFrameFormat format, byte[] frame)
		{
			VpeProfiler.Begin(ProfileSection.DisplayUpload);
			VpeProfiler.Count(ProfileCounter.DisplayFrames);
			try {
				UploadFrame(format, frame);
			} finally {
				VpeProfiler.End(ProfileSection.DisplayUpload);
			}
		}

		private void UploadFrame(DisplayFrameFormat format, byte[] frame)
		{
			if (_texture == null) {
				if (_frameThrottle.ShouldLog(out var suppressed)) {
					Logger.Warn("Cannot render DMD {DisplayId}, its size is unknown ({Suppressed} suppressed).", _id, suppressed);
				}
				return;
			}

			switch (format) {
				case DisplayFrameFormat.Dmd2:
				case DisplayFrameFormat.Dmd4:
				case DisplayFrameFormat.Dmd8:
					if (!_map.ContainsKey(format)) {
						UpdatePalette(format);
						_frameFormat = format;
					}
					var map = _map[format];
					if (frame.Length == _width * _height) {
						for (var y = 0; y < _height; y++) {
							for (var x = 0; x < _width; x++) {
								var pixel = frame[(_height - y - 1) * _width + x];
								_colorBuffer[y * _width + x] = map.TryGetValue(pixel, out var mapped) ? mapped : (Color32)Color.magenta;
							}
						}
						_texture.SetPixels32(_colorBuffer);
						_texture.Apply();

					} else {
						if (_frameThrottle.ShouldLog(out var suppressed)) {
							Logger.Warn("Cannot render {Bytes} bytes of frame data to DMD {DisplayId} of {Width}x{Height} ({Suppressed} suppressed).", frame.Length, _id, _width, _height, suppressed);
						}
					}
					break;

				case DisplayFrameFormat.Dmd24:
				case DisplayFrameFormat.Video24:
					if (frame.Length == _width * _height * 3) {
						CopyRgb24FrameToTexture(frame, _texture.GetRawTextureData<byte>());
						_texture.Apply();

					} else {
						if (_frameThrottle.ShouldLog(out var suppressed)) {
							Logger.Warn("Cannot render {Bytes} bytes of RGB data to DMD {DisplayId} of {Width}x{Height} ({Suppressed} suppressed).", frame.Length, _id, _width, _height, suppressed);
						}
					}
					break;

				case DisplayFrameFormat.Dmd565:
					if (frame.Length == _width * _height * 2) {
						CopyRgb565Frame(frame, _width, _height, _texture.GetRawTextureData<byte>());
						_texture.Apply();

					} else {
						if (_frameThrottle.ShouldLog(out var suppressed)) {
							Logger.Warn("Cannot render {Bytes} bytes of RGB565 data to DMD {DisplayId} of {Width}x{Height} ({Suppressed} suppressed).", frame.Length, _id, _width, _height, suppressed);
						}
					}
					break;

				case DisplayFrameFormat.Segment:
					if (_frameThrottle.ShouldLog(out var segmentSuppressed)) {
						Logger.Warn("DMD {DisplayId} cannot render segment data, use a segment display component ({Suppressed} suppressed).", _id, segmentSuppressed);
					}
					break;

				default:
					throw new ArgumentOutOfRangeException();
			}
		}

		private void CopyRgb24FrameToTexture(byte[] frame, NativeArray<byte> textureData)
		{
			var rowLength = _width * 3;
			for (var y = 0; y < _height; y++) {
				CopyData(frame, (_height - y - 1) * rowLength, rowLength, textureData, y * rowLength);
			}
		}

		/// <summary>
		/// Expands 5-6-5 dots into the RGB24 texture, bottom row first, each channel's top bits repeated into its low ones so
		/// that full intensity stays 255.
		/// </summary>
		internal static unsafe void CopyRgb565Frame(byte[] frame, int width, int height, NativeArray<byte> textureData)
		{
			if (frame.Length < width * height * 2 || textureData.Length < width * height * 3) {
				throw new ArgumentException($"Frame or texture is too small for {width}x{height} dots.");
			}
			// raw pointers: a video display has a million dots, too many for checked access in every frame
			fixed (byte* framePtr = frame) {
				var texturePtr = (byte*)textureData.GetUnsafePtr();
				for (var y = 0; y < height; y++) {
					var src = framePtr + (height - y - 1) * width * 2;
					var dst = texturePtr + y * width * 3;
					for (var x = 0; x < width; x++, src += 2, dst += 3) {
						var v = src[0] | src[1] << 8;
						int r = v >> 11, g = (v >> 5) & 0x3f, b = v & 0x1f;
						dst[0] = (byte)(r << 3 | r >> 2);
						dst[1] = (byte)(g << 2 | g >> 4);
						dst[2] = (byte)(b << 3 | b >> 2);
					}
				}
			}
		}

		private static unsafe void CopyData<T>(T[] array, int offset, int count, NativeArray<T> dst, int dstOffset = 0) where T : unmanaged
		{
			fixed (T * srcPtr = array) {
				var dstPtr = (T*)dst.GetUnsafePtr();
				UnsafeUtility.MemCpy(dstPtr + dstOffset, srcPtr + offset, sizeof(T) * count);
			}
		}

		protected override Material CreateMaterial()
		{
			var material = Instantiate(RenderPipeline.Current.MaterialConverter.DotMatrixDisplay);
			material.mainTexture = _texture;
			material.SetVector(DimensionsProp, new Vector4(_width, _height));
			material.SetColor(UnlitColorProp, _unlitColor);
			material.SetFloat(PaddingProp, _padding);
			return material;
		}

		private void UpdatePalette(DisplayFrameFormat format)
		{
			if (!_map.ContainsKey(format)) {
				_map[format] = new Dictionary<byte, Color32>();
			} else {
				_map[format].Clear();
			}
			Logger.Debug("Regenerating palette of DMD {DisplayId} for format {Format}.", _id, format);

			var numColors = 0;
			switch (format) {
				case DisplayFrameFormat.Dmd2:
					numColors = 4;
					break;

				case DisplayFrameFormat.Dmd4:
					numColors = 16;
					break;

				case DisplayFrameFormat.Dmd8:
					numColors = 256;
					break;

				case DisplayFrameFormat.Dmd24:
				case DisplayFrameFormat.Video24:
				case DisplayFrameFormat.Dmd565:
					// no palette to handle here
					break;

				default:
					throw new ArgumentOutOfRangeException(nameof(format), format, null);
			}

			for (var i = 0; i < numColors; i++) {
				_map[format].Add((byte)i, Color.Lerp(Color.black, _litColor, i * (1f / (numColors - 1))));
			}
		}
	}
}
