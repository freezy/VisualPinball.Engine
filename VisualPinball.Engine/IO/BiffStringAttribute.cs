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
using VisualPinball.Engine.VPT.Table;

namespace VisualPinball.Engine.IO
{
	public class BiffStringAttribute : BiffAttribute
	{
		/// <summary>
		/// Wide strings have a zero byte between each character.
		/// </summary>
		public bool IsWideString;

		/// <summary>
		/// If true, parse length from preceding int32 (like wide strings,
		/// but don't interpret string as wide string).
		/// </summary>
		public bool HasExplicitLength;

		public BiffStringAttribute(string name) : base(name) { }

		public override void Parse<TItem>(TItem obj, BinaryReader reader, int len)
		{
			ParseValue(obj, reader, len, ReadString);
		}

		public override void Write<TItem>(TItem obj, BinaryWriter writer, HashWriter hashWriter)
		{
			WriteValue<TItem, string>(obj, writer, WriteString, hashWriter, len => LengthAfterTag ? 0 : len);
		}

		private string ReadString(BinaryReader reader, int len)
		{
			byte[] bytes;
			if (IsWideString) {
				var wideLen = reader.ReadInt32();
				bytes = reader.ReadBytes(wideLen).Where((x, i) => i % 2 == 0).ToArray();
			} else {
				if (HasExplicitLength) {
					var explicitLength = reader.ReadInt32();
					bytes = reader.ReadBytes(explicitLength).ToArray();
				} else {
					bytes = LengthAfterTag ? reader.ReadBytes(len) : reader.ReadBytes(len).Skip(4).ToArray();
				}
			}
			return DecodeLatin1(bytes);
		}

		private void WriteString(BinaryWriter writer, string value)
		{
			var bytes = EncodeLatin1(value);
			if (IsWideString) {
				bytes = bytes.SelectMany(b => new byte[] {b, 0x0}).ToArray();
			}
			writer.Write(bytes.Length);
			writer.Write(bytes);
		}

		private static string DecodeLatin1(byte[] bytes)
		{
			if (bytes.Length == 0) {
				return string.Empty;
			}
			return string.Create(bytes.Length, bytes, (chars, src) => {
				for (var i = 0; i < src.Length; i++) {
					chars[i] = (char)src[i];
				}
			});
		}

		private static byte[] EncodeLatin1(string value)
		{
			if (string.IsNullOrEmpty(value)) {
				return Array.Empty<byte>();
			}
			var bytes = new byte[value.Length];
			for (var i = 0; i < value.Length; i++) {
				bytes[i] = EncodeLatin1Char(value[i]);
			}
			return bytes;
		}

		// Preserves Mono/.NET ISO-8859-1 (code page 28591) best-fit fallback mappings without calling Encoding.GetEncoding.
		private static byte EncodeLatin1Char(char c)
		{
			if (c <= 0xFF) {
				return (byte)c;
			}
			if (c >= 0xFF01 && c <= 0xFF5E) {
				return (byte)(c - 0xFEE0);
			}
			return c switch {
				'\u0100' or '\u0102' or '\u0104' or '\u01CD' or '\u01DE' => (byte)'A',
				'\u0101' or '\u0103' or '\u0105' or '\u01CE' or '\u01DF' => (byte)'a',
				'\u0180' => (byte)'b',
				'\u0106' or '\u0108' or '\u010A' or '\u010C' => (byte)'C',
				'\u0107' or '\u0109' or '\u010B' or '\u010D' => (byte)'c',
				'\u010E' or '\u0110' or '\u0189' => (byte)'D',
				'\u010F' or '\u0111' => (byte)'d',
				'\u0112' or '\u0114' or '\u0116' or '\u0118' or '\u011A' => (byte)'E',
				'\u0113' or '\u0115' or '\u0117' or '\u0119' or '\u011B' => (byte)'e',
				'\u0191' => (byte)'F',
				'\u0192' => (byte)'f',
				'\u011C' or '\u011E' or '\u0120' or '\u0122' or '\u01E4' or '\u01E6' => (byte)'G',
				'\u011D' or '\u011F' or '\u0121' or '\u0123' or '\u01E5' or '\u01E7' or '\u0261' => (byte)'g',
				'\u0124' or '\u0126' => (byte)'H',
				'\u0125' or '\u0127' => (byte)'h',
				'\u0128' or '\u012A' or '\u012C' or '\u012E' or '\u0130' or '\u0197' or '\u01CF' => (byte)'I',
				'\u0129' or '\u012B' or '\u012D' or '\u012F' or '\u0131' or '\u01D0' => (byte)'i',
				'\u0134' => (byte)'J',
				'\u0135' or '\u01F0' => (byte)'j',
				'\u0136' or '\u01E8' => (byte)'K',
				'\u0137' or '\u01E9' => (byte)'k',
				'\u0139' or '\u013B' or '\u013D' or '\u0141' => (byte)'L',
				'\u013A' or '\u013C' or '\u013E' or '\u0142' or '\u019A' => (byte)'l',
				'\u0143' or '\u0145' or '\u0147' => (byte)'N',
				'\u0144' or '\u0146' or '\u0148' => (byte)'n',
				'\u014C' or '\u014E' or '\u0150' or '\u0152' or '\u019F' or '\u01A0' or '\u01D1' or '\u01EA' or '\u01EC' => (byte)'O',
				'\u014D' or '\u014F' or '\u0151' or '\u0153' or '\u01A1' or '\u01D2' or '\u01EB' or '\u01ED' => (byte)'o',
				'\u0154' or '\u0156' or '\u0158' => (byte)'R',
				'\u0155' or '\u0157' or '\u0159' => (byte)'r',
				'\u015A' or '\u015C' or '\u015E' or '\u0160' => (byte)'S',
				'\u015B' or '\u015D' or '\u015F' or '\u0161' => (byte)'s',
				'\u0162' or '\u0164' or '\u0166' or '\u01AE' or '\u2122' => (byte)'T',
				'\u0163' or '\u0165' or '\u0167' or '\u01AB' => (byte)'t',
				'\u0168' or '\u016A' or '\u016C' or '\u016E' or '\u0170' or '\u0172' or '\u01AF' or '\u01D3' or '\u01D5' or '\u01D7' or '\u01D9' or '\u01DB' => (byte)'U',
				'\u0169' or '\u016B' or '\u016D' or '\u016F' or '\u0171' or '\u0173' or '\u01B0' or '\u01D4' or '\u01D6' or '\u01D8' or '\u01DA' or '\u01DC' => (byte)'u',
				'\u0174' => (byte)'W',
				'\u0175' => (byte)'w',
				'\u0176' or '\u0178' => (byte)'Y',
				'\u0177' => (byte)'y',
				'\u0179' or '\u017B' or '\u017D' => (byte)'Z',
				'\u017A' or '\u017C' or '\u017E' or '\u01B6' => (byte)'z',
				'\u2000' or '\u2001' or '\u2002' or '\u2003' or '\u2004' or '\u2005' or '\u2006' => (byte)' ',
				'\u02BA' or '\u030E' or '\u201C' or '\u201D' or '\u201E' => (byte)'"',
				'\u02B9' or '\u02BC' or '\u02C8' or '\u2018' or '\u2019' or '\u2032' => (byte)'\'',
				'\u201A' => (byte)',',
				'\u2010' or '\u2011' or '\u2013' or '\u2014' => (byte)'-',
				'\u2022' or '\u2026' => (byte)'.',
				'\u2039' => (byte)'<',
				'\u203A' => (byte)'>',
				'\u02C4' or '\u02C6' or '\u0302' => (byte)'^',
				'\u02CD' or '\u0331' or '\u0332' => (byte)'_',
				'\u02CB' or '\u0300' or '\u2035' => (byte)'`',
				'\u02DC' or '\u0303' => (byte)'~',
				_ => (byte)'?'
			};
		}
	}
}
