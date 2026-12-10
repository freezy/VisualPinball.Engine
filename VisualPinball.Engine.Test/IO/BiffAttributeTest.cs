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

using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using NUnit.Framework;
using VisualPinball.Engine.IO;
using VisualPinball.Engine.Math;
using VisualPinball.Engine.VPT;
using VisualPinball.Engine.VPT.Table;

namespace VisualPinball.Engine.Test.IO
{
	public class BiffAttributeTest
	{
		[Test]
		public void ShouldNotUseCountAndIndex()
		{
			GetAttributes<BiffAttribute>(typeof(BiffAttribute), (memberType, member, biffDataType, attr) =>
			{
				if (attr.Count > -1 && attr.Index > -1) {
					throw new Exception($"Must use either Count or Index but not both at {biffDataType.FullName}.{member.Name} ({attr.Name}).");
				}
			});
		}

		[Test]
		public void ShouldBeAppliedToStrings()
		{
			GetAttributes<BiffStringAttribute>(typeof(BiffStringAttribute), (memberType, member, biffDataType, attr) =>
			{
				if (memberType != typeof(string) && memberType != typeof(string[])) {
					throw new Exception($"BiffString of {biffDataType.FullName}.{member.Name} ({attr.Name}) must be either string or string[], but is {memberType.Name}.");
				}
			});
		}

		[Test]
		public void ShouldBeAppliedToIntegers()
		{
			GetAttributes<BiffIntAttribute>(typeof(BiffIntAttribute), (memberType, member, biffDataType, attr) => {
				if (memberType != typeof(int) && memberType != typeof(int[]) && memberType != typeof(uint) && memberType != typeof(uint[])) {
					throw new Exception($"BiffInt of {biffDataType.FullName}.{member.Name} ({attr.Name}) must be either (u)int or (u)int[], but is {memberType.Name}.");
				}
			});
		}

		[Test]
		public void ShouldBeAppliedToFloats()
		{
			GetAttributes<BiffFloatAttribute>(typeof(BiffFloatAttribute), (memberType, member, biffDataType, attr) =>
			{
				if (!attr.AsInt) {
					if (memberType != typeof(float) && memberType != typeof(float[])) {
						throw new Exception($"BiffFloat of {biffDataType.FullName}.{member.Name} ({attr.Name}) must be either float or float[], but is {memberType.Name}.");
					}
				} else {
					if (memberType != typeof(int) && memberType != typeof(int[])) {
						throw new Exception($"BiffFloat of {biffDataType.FullName}.{member.Name} ({attr.Name}) is marked to be int or int[], but is {memberType.Name}.");
					}
				}
			});
		}

		[Test]
		public void ShouldBeAppliedToBooleans()
		{
			GetAttributes<BiffBoolAttribute>(typeof(BiffBoolAttribute), (memberType, member, biffDataType, attr) =>
			{
				if (memberType != typeof(bool) && memberType != typeof(bool[])) {
					throw new Exception($"BiffBool of {biffDataType.FullName}.{member.Name} ({attr.Name}) must be either bool or bool[], but is {memberType.Name}.");
				}
			});
		}

		[Test]
		public void ShouldBeAppliedToColors()
		{
			GetAttributes<BiffColorAttribute>(typeof(BiffColorAttribute), (memberType, member, biffDataType, attr) =>
			{
				if (memberType != typeof(Color) && memberType != typeof(Color[])) {
					throw new Exception($"BiffColor of {biffDataType.FullName}.{member.Name} ({attr.Name}) must be either Color or Color[], but is {memberType.Name}.");
				}
			});
		}

		[Test]
		public void ShouldBeAppliedToVertices()
		{
			GetAttributes<BiffVertexAttribute>(typeof(BiffVertexAttribute), (memberType, member, biffDataType, attr) =>
			{
				if (memberType != typeof(Vertex2D) && memberType != typeof(Vertex3D)) {
					throw new Exception($"BiffVertex of {biffDataType.FullName}.{member.Name} ({attr.Name}) must be either Vertex2D or Vertex3D, but is {memberType.Name}.");
				}
			});
		}

		[Test]
		public void ShouldBeAppliedToTextureBinary()
		{
			GetAttributes<BiffBinaryAttribute>(typeof(BiffBinaryAttribute), (memberType, member, biffDataType, attr) =>
			{
				if (memberType != typeof(BinaryData)) {
					throw new Exception($"BiffBinary of {biffDataType.FullName}.{member.Name} ({attr.Name}) must be of type BinaryData, but is {memberType.Name}.");
				}
			});
		}

		[Test]
		public void ShouldBeAppliedToTextureBits()
		{
			GetAttributes<BiffBitsAttribute>(typeof(BiffBitsAttribute), (memberType, member, biffDataType, attr) =>
			{
				if (memberType != typeof(Bitmap)) {
					throw new Exception($"BiffBits of {biffDataType.FullName}.{member.Name} ({attr.Name}) must be of type Bitmap, but is {memberType.Name}.");
				}
			});
		}

		[Test]
		public void ShouldEncodeAndDecodeAllLatin1Bytes()
		{
			var expectedBytes = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
			var input = new string(expectedBytes.Select(b => (char)b).ToArray());

			var narrow = WriteBiffString(input, isWide: false);
			Assert.That(narrow.RecordLength, Is.EqualTo(4 + 4 + expectedBytes.Length));
			Assert.That(narrow.PayloadLength, Is.EqualTo(expectedBytes.Length));
			Assert.That(narrow.Payload, Is.EqualTo(expectedBytes));
			Assert.That(ReadBiffString(narrow.RecordData, isWide: false), Is.EqualTo(input));

			var wide = WriteBiffString(input, isWide: true);
			var expectedWide = expectedBytes.SelectMany(b => new byte[] { b, 0x00 }).ToArray();
			Assert.That(wide.RecordLength, Is.EqualTo(4 + 4 + expectedWide.Length));
			Assert.That(wide.PayloadLength, Is.EqualTo(expectedWide.Length));
			Assert.That(wide.Payload, Is.EqualTo(expectedWide));
			Assert.That(ReadBiffString(wide.RecordData, isWide: true), Is.EqualTo(input));
		}

		[Test]
		public void ShouldPreserveIso88591BestFitMappings()
		{
			const string input = "\u0152\u0141\u0100\u0153\u0142\u0101\u0110\u0111\u0131\u0192\u2018\u2019\u201C\u201D\u2013\u2014\u2026\u2122\u2039\u203A\uFF01\uFF21\uFF10\uFF5E\u20AC\u03A9\u4E2D\U0001F3B1";
			var expected = Encoding.ASCII.GetBytes("OLAolaDdif''\"\"--.T<>!A0~?????");

			var narrow = WriteBiffString(input, isWide: false);
			Assert.That(narrow.PayloadLength, Is.EqualTo(expected.Length));
			Assert.That(narrow.Payload, Is.EqualTo(expected));
			Assert.That(ReadBiffString(narrow.RecordData, isWide: false), Is.EqualTo("OLAolaDdif''\"\"--.T<>!A0~?????"));

			var wide = WriteBiffString(input, isWide: true);
			Assert.That(wide.PayloadLength, Is.EqualTo(expected.Length * 2));
			Assert.That(ReadBiffString(wide.RecordData, isWide: true), Is.EqualTo("OLAolaDdif''\"\"--.T<>!A0~?????"));
		}

		[Test]
		public void ShouldHandleNullEmptyAndStringRecordLengths()
		{
			var nullHolder = new TestBiffStringData { Value = null };
			var attr = CreateStringAttribute(nameof(TestBiffStringData.Value), isWide: false);
			using (var ms = new MemoryStream())
			using (var writer = new BinaryWriter(ms)) {
				attr.Write(nullHolder, writer, null);
				Assert.That(ms.Length, Is.EqualTo(0));
			}

			var nullArrayHolder = new TestBiffStringData { Values = new string[] { null } };
			var arrayAttr = CreateStringAttribute(nameof(TestBiffStringData.Values), isWide: false);
			using (var ms = new MemoryStream())
			using (var writer = new BinaryWriter(ms)) {
				arrayAttr.Write(nullArrayHolder, writer, null);
				var raw = ms.ToArray();
				Assert.That(BitConverter.ToInt32(raw, 0), Is.EqualTo(8));
				Assert.That(BitConverter.ToInt32(raw, 8), Is.EqualTo(0));
			}

			var emptyNarrow = WriteBiffString(string.Empty, isWide: false);
			Assert.That(emptyNarrow.RecordLength, Is.EqualTo(8));
			Assert.That(emptyNarrow.PayloadLength, Is.EqualTo(0));
			Assert.That(emptyNarrow.Payload, Is.Empty);
			Assert.That(ReadBiffString(emptyNarrow.RecordData, isWide: false), Is.EqualTo(string.Empty));

			var emptyWide = WriteBiffString(string.Empty, isWide: true);
			Assert.That(emptyWide.RecordLength, Is.EqualTo(8));
			Assert.That(emptyWide.PayloadLength, Is.EqualTo(0));
			Assert.That(emptyWide.Payload, Is.Empty);
			Assert.That(ReadBiffString(emptyWide.RecordData, isWide: true), Is.EqualTo(string.Empty));

			var lengthAfterTag = WriteBiffString("VPE", isWide: false, lengthAfterTag: true);
			Assert.That(lengthAfterTag.RecordLength, Is.EqualTo(4));
			Assert.That(lengthAfterTag.PayloadLength, Is.EqualTo(3));
			Assert.That(lengthAfterTag.Payload, Is.EqualTo(new byte[] { (byte)'V', (byte)'P', (byte)'E' }));
			Assert.That(ReadBiffString(lengthAfterTag.Payload, isWide: false, lengthAfterTag: true), Is.EqualTo("VPE"));
			Assert.That(ReadBiffString(lengthAfterTag.RecordData, isWide: false, hasExplicitLength: true), Is.EqualTo("VPE"));
		}

		private sealed class TestBiffStringData : BiffData
		{
			public string Value;
			public string[] Values;

			public TestBiffStringData() : base(string.Empty) { }
			public override void Write(BinaryWriter writer, HashWriter hashWriter) { }
		}

		private static BiffStringAttribute CreateStringAttribute(string fieldName, bool isWide, bool lengthAfterTag = false, bool hasExplicitLength = false)
		{
			return new BiffStringAttribute("TEST") {
				Field = typeof(TestBiffStringData).GetField(fieldName),
				IsWideString = isWide,
				LengthAfterTag = lengthAfterTag,
				HasExplicitLength = hasExplicitLength
			};
		}

		private static (int RecordLength, int PayloadLength, byte[] Payload, byte[] RecordData) WriteBiffString(string value, bool isWide, bool lengthAfterTag = false)
		{
			var data = new TestBiffStringData { Value = value };
			var attr = CreateStringAttribute(nameof(TestBiffStringData.Value), isWide, lengthAfterTag);
			using var ms = new MemoryStream();
			using var writer = new BinaryWriter(ms);
			attr.Write(data, writer, null);
			var raw = ms.ToArray();
			var recordLength = BitConverter.ToInt32(raw, 0);
			var payloadLength = BitConverter.ToInt32(raw, 8);
			var payload = raw.Skip(12).ToArray();
			var recordData = raw.Skip(8).ToArray();
			return (recordLength, payloadLength, payload, recordData);
		}

		private static string ReadBiffString(byte[] recordData, bool isWide, bool lengthAfterTag = false, bool hasExplicitLength = false)
		{
			var data = new TestBiffStringData();
			var attr = CreateStringAttribute(nameof(TestBiffStringData.Value), isWide, lengthAfterTag: lengthAfterTag, hasExplicitLength: hasExplicitLength);
			using var ms = new MemoryStream(recordData);
			using var reader = new BinaryReader(ms);
			attr.Parse(data, reader, recordData.Length);
			return data.Value;
		}

		private static void GetAttributes<T>(Type attributeType, Action<Type, MemberInfo, Type, T> assert) where T: BiffAttribute
		{
			var biffDataTypes = AppDomain.CurrentDomain
				.GetAssemblies()
				.First(a => a.GetName().Name == "VisualPinball.Engine")
				.GetTypes()
				.Where(t => t.IsSubclassOf(typeof(BiffData)))
				.ToArray();

			foreach (var biffDataType in biffDataTypes) {
				var members = biffDataType.GetMembers()
					.Where(member => member.MemberType == MemberTypes.Field || member.MemberType == MemberTypes.Property);

				foreach (var member in members) {
					var attrs = Attribute
						.GetCustomAttributes(member, attributeType)
						.Select(a => a as BiffAttribute)
						.Where(a => a != null);

					foreach (var attr in attrs) {
						Type memberType = null;
						switch (member) {
							case FieldInfo field:
								memberType = field.FieldType;
								break;
							case PropertyInfo property:
								memberType = property.PropertyType;
								break;
						}

						if (memberType == null) {
							throw new Exception("Member type is null, that shouldn't happen because we filter by fields and properties.");
						}

						assert(memberType, member, biffDataType, attr as T);
					}
				}
			}
		}
	}
}
