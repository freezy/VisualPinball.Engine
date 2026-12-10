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
using System.Globalization;
using System.Linq;
using System.Text;

namespace VisualPinball.Unity
{
	/// <summary>
	/// What is plugged into the computer, as the operating system lists it: the USB devices with their
	/// interfaces, the serial ports and the HID devices that are not on USB.
	/// </summary>
	///
	/// <remarks>
	/// It holds nothing that tells one person's device from another's of the same model: no serial
	/// number, no instance or container id, no device path, and no name a device got from its owner.
	/// </remarks>
	internal sealed class DeviceList
	{
		public readonly List<UsbDevice> Usb = new List<UsbDevice>();
		public readonly List<SerialPort> Ports = new List<SerialPort>();
		public readonly List<HidDevice> Hid = new List<HidDevice>();
		public int RootHubs;

		/// <summary>Where the list is from, e.g. "windows device tree".</summary>
		public string Source;

		/// <summary>Why there is no list, or null.</summary>
		public string Note;
	}

	/// <summary>
	/// One USB device. What it has no value for is -1 or null.
	/// </summary>
	internal sealed class UsbDevice
	{
		public int Vendor = -1;
		public int Product = -1;

		/// <summary>The device's release number (bcdDevice), which firmware uses as its version.</summary>
		public int Revision = -1;

		/// <summary>The USB device class; 0 for a device that leaves it to its interfaces.</summary>
		public int Class = -1;

		/// <summary>The product string the device reports.</summary>
		public string Name;

		/// <summary>The manufacturer string the device reports.</summary>
		public string Manufacturer;

		/// <summary>Where it is plugged in, e.g. "hub 3 port 2".</summary>
		public string Location;

		public bool Hub;
		public bool Composite;

		/// <summary>What the device itself is driven as: all of it for a device with one function.</summary>
		public readonly UsbFunction Self = new UsbFunction();

		/// <summary>The functions of a composite device.</summary>
		public readonly List<UsbFunction> Functions = new List<UsbFunction>();

		public string Id => $"{DeviceListFormat.Hex4(Vendor)}:{DeviceListFormat.Hex4(Product)}";
	}

	/// <summary>
	/// One function of a USB device: an interface, or several the system drives as one.
	/// </summary>
	internal sealed class UsbFunction
	{
		/// <summary>The (first) interface number.</summary>
		public int Interface = -1;

		/// <summary>The USB interface class.</summary>
		public int Class = -1;

		/// <summary>The kind of device the system files it under, e.g. "Ports" or "HIDClass" on Windows.</summary>
		public string Kind;

		/// <summary>The driver bound to it; null when none is.</summary>
		public string Driver;

		/// <summary>The driver's description of it, e.g. "USB Serial Device".</summary>
		public string Name;

		/// <summary>Why the system can't use it, or null.</summary>
		public string Problem;

		/// <summary>The serial ports it provides.</summary>
		public readonly List<string> Ports = new List<string>();

		/// <summary>The HID top-level collections it provides, each as usage page &lt;&lt; 16 | usage.</summary>
		public readonly List<int> Usages = new List<int>();

		public void AddUsage(int page, int usage)
		{
			var value = (page & 0xFFFF) << 16 | usage & 0xFFFF;
			if (!Usages.Contains(value)) {
				Usages.Add(value);
			}
		}
	}

	/// <summary>
	/// A serial port, with the USB device behind it when there is one.
	/// </summary>
	internal sealed class SerialPort
	{
		/// <summary>COM3, ttyACM0.</summary>
		public string Name;

		/// <summary>The driver's description of it.</summary>
		public string Description;

		/// <summary>What it is on when not on USB: "acpi", "bluetooth", ...</summary>
		public string Bus;

		public UsbDevice Device;
		public UsbFunction Function;
	}

	/// <summary>
	/// A HID device that is not on USB, such as a Bluetooth controller. Its name is left out: over
	/// Bluetooth that is the name its owner gave it.
	/// </summary>
	internal sealed class HidDevice
	{
		public string Bus;
		public int Vendor = -1;
		public int Product = -1;

		/// <summary>The driver's description, e.g. "HID-compliant game controller"; never the device's own name.</summary>
		public string Description;

		public readonly UsbFunction Collections = new UsbFunction();
	}

	/// <summary>
	/// Writes a <see cref="DeviceList"/> as the lines of a diagnostics section, within a size that fits
	/// an error report.
	/// </summary>
	internal static class DeviceListFormat
	{
		/// <summary>Lines of devices; what does not fit is counted in a last line.</summary>
		public const int MaxLines = 64;

		/// <summary>Bytes of the whole section as JSON: error reporting cuts a section at 8 KiB.</summary>
		public const int MaxBytes = 7000;

		/// <summary>Characters of one device's line.</summary>
		public const int MaxLineChars = 480;

		/// <summary>Characters of a string a device or a driver reports.</summary>
		public const int MaxNameChars = 48;

		public const string Withheld = "<name withheld>";

		/// <param name="personal">Words that make a device's name personal, such as the user's and the
		/// computer's name: a name that contains one is withheld.</param>
		public static List<KeyValuePair<string, string>> Lines(DeviceList list, IReadOnlyList<string> personal = null)
		{
			var lines = new List<KeyValuePair<string, string>>();
			if (!string.IsNullOrEmpty(list.Source)) {
				lines.Add(Line("source", list.Source));
			}
			if (list.Note != null) {
				lines.Add(Line("usb", list.Note));
				return lines;
			}
			var devices = list.Usb.Where(d => !d.Hub)
				.OrderBy(d => d.Vendor).ThenBy(d => d.Product).ThenBy(d => d.Location ?? "", StringComparer.Ordinal).ToList();
			var hubs = list.Usb.Where(d => d.Hub).OrderBy(d => d.Vendor).ThenBy(d => d.Product).ToList();
			lines.Add(Line("usb", $"{Count(devices.Count, "device")}, {Count(hubs.Count, "hub")}, {Count(list.RootHubs, "root hub")}"));
			lines.Add(Line("ports", list.Ports.Count == 0 ? "none" : Ports(list.Ports)));

			var used = lines.Sum(l => Bytes(l.Key, l.Value));
			var keys = new Dictionary<string, int>(StringComparer.Ordinal);
			int skippedUsb = 0, skippedHid = 0;
			foreach (var device in devices) {
				if (!Add(lines, keys, ref used, "usb " + device.Id, Describe(device, personal))) {
					skippedUsb++;
				}
			}
			if (hubs.Count > 0) {
				// by model: which hub a device hangs on is in the device's line
				var models = hubs.GroupBy(h => h.Id).Select(g => g.Count() > 1 ? $"{g.Key} x{g.Count()}" : g.Key);
				if (!Add(lines, keys, ref used, "usb hubs", string.Join(", ", models))) {
					skippedUsb += hubs.Count;
				}
			}
			foreach (var hid in list.Hid.OrderBy(h => h.Bus ?? "", StringComparer.Ordinal).ThenBy(h => h.Vendor).ThenBy(h => h.Product)) {
				if (!Add(lines, keys, ref used, "hid " + (hid.Vendor >= 0 ? $"{Hex4(hid.Vendor)}:{Hex4(hid.Product)}" : hid.Bus ?? "other"), Describe(hid))) {
					skippedHid++;
				}
			}
			if (skippedUsb + skippedHid > 0) {
				lines.Add(Line("not listed", $"{Count(skippedUsb, "USB device")}, {Count(skippedHid, "HID device")}: the list is cut at {MaxLines} lines and {MaxBytes} bytes"));
			}
			return lines;
		}

		private static bool Add(List<KeyValuePair<string, string>> lines, Dictionary<string, int> keys, ref int used, string key, string value)
		{
			// two devices of one model each get a line
			keys.TryGetValue(key, out var seen);
			var unique = seen == 0 ? key : $"{key} #{seen + 1}";
			value = Cut(value, MaxLineChars);
			if (lines.Count >= MaxLines || used + Bytes(unique, value) > MaxBytes) {
				return false;
			}
			keys[key] = seen + 1;
			used += Bytes(unique, value);
			lines.Add(Line(unique, value));
			return true;
		}

		/// <summary>What a line takes as JSON: its text in UTF-8, its quotes and separators, and an escape for each quote and backslash.</summary>
		internal static int Bytes(string key, string value)
		{
			var escapes = 0;
			foreach (var c in value) {
				if (c == '"' || c == '\\') {
					escapes++;
				}
			}
			return Encoding.UTF8.GetByteCount(key) + Encoding.UTF8.GetByteCount(value) + escapes + 8;
		}

		private static string Describe(UsbDevice device, IReadOnlyList<string> personal)
		{
			var parts = new List<string>();
			var name = Name(device.Name, personal);
			var manufacturer = Name(device.Manufacturer, personal);
			if (name != null) {
				parts.Add(manufacturer != null ? $"{name} by {manufacturer}" : name);
			} else if (manufacturer != null) {
				parts.Add("by " + manufacturer);
			}
			if (device.Revision >= 0) {
				parts.Add("rev " + Hex4(device.Revision));
			}
			if (device.Composite) {
				parts.Add("composite");
			} else if (device.Class > 0) {
				parts.Add(ClassName(device.Class));
			}
			parts.AddRange(Describe(device.Self, device.Functions.Count == 0));
			if (!string.IsNullOrEmpty(device.Location)) {
				parts.Add("at " + Clean(device.Location));
			}
			var sb = new StringBuilder(string.Join(", ", parts));
			foreach (var function in device.Functions.OrderBy(f => f.Interface)) {
				sb.Append("; ").Append(function.Interface >= 0 ? $"if {function.Interface}: " : "function: ").Append(string.Join(", ", Describe(function, true)));
			}
			return sb.ToString();
		}

		/// <param name="whole">Whether this is all there is to say about how it is driven, so that
		/// "no driver" is worth saying.</param>
		private static List<string> Describe(UsbFunction function, bool whole)
		{
			var parts = new List<string>();
			if (function.Class > 0) {
				parts.Add(ClassName(function.Class));
			}
			if (!string.IsNullOrEmpty(function.Kind)) {
				parts.Add(Clean(function.Kind));
			}
			if (!string.IsNullOrEmpty(function.Driver)) {
				parts.Add("driver " + Clean(function.Driver));
			} else if (whole) {
				parts.Add("no driver");
			}
			var name = Quote(function.Name);
			if (name != null) {
				parts.Add(name);
			}
			if (function.Usages.Count > 0) {
				parts.Add((function.Usages.Count == 1 ? "usage " : "usages ") + string.Join(" ", function.Usages.Select(Usage)));
			}
			if (function.Ports.Count > 0) {
				parts.Add((function.Ports.Count == 1 ? "port " : "ports ") + string.Join(" ", function.Ports.Select(Clean)));
			}
			if (!string.IsNullOrEmpty(function.Problem)) {
				parts.Add("PROBLEM: " + Clean(function.Problem));
			}
			return parts;
		}

		private static string Describe(HidDevice hid)
		{
			var parts = new List<string>();
			// without ids, the bus is the line's key
			if (!string.IsNullOrEmpty(hid.Bus) && hid.Vendor >= 0) {
				parts.Add(Clean(hid.Bus));
			}
			var description = Quote(hid.Description);
			if (description != null) {
				parts.Add(description);
			}
			if (hid.Collections.Usages.Count > 0) {
				parts.Add((hid.Collections.Usages.Count == 1 ? "usage " : "usages ") + string.Join(" ", hid.Collections.Usages.Select(Usage)));
			}
			if (!string.IsNullOrEmpty(hid.Collections.Problem)) {
				parts.Add("PROBLEM: " + Clean(hid.Collections.Problem));
			}
			return string.Join(", ", parts);
		}

		/// <summary>The ports on one line; the ones it has no room for are counted.</summary>
		private static string Ports(List<SerialPort> ports)
		{
			var sb = new StringBuilder();
			var listed = 0;
			foreach (var port in ports.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)) {
				var text = Port(port);
				// with room for the count of the rest
				if (sb.Length + text.Length + 2 > MaxLineChars - 20) {
					break;
				}
				sb.Append(sb.Length > 0 ? "; " : "").Append(text);
				listed++;
			}
			if (listed < ports.Count) {
				sb.Append(sb.Length > 0 ? "; " : "").Append("and ").Append(ports.Count - listed).Append(" more");
			}
			return sb.ToString();
		}

		private static string Port(SerialPort port)
		{
			var sb = new StringBuilder(Clean(port.Name)).Append(" = ");
			if (port.Device != null) {
				sb.Append("usb ").Append(port.Device.Id);
				if (port.Function != null && port.Function.Interface >= 0) {
					sb.Append(" if ").Append(port.Function.Interface);
				}
			} else {
				sb.Append(string.IsNullOrEmpty(port.Bus) ? "not on usb" : Clean(port.Bus));
			}
			var description = Quote(port.Description);
			if (description != null) {
				sb.Append(' ').Append(description);
			}
			return sb.ToString();
		}

		/// <summary>
		/// A name a device reports, in quotes, or null without one. Withheld when it reads like its
		/// owner named it: with a possessive ("Jane's keyboard") or with one of the personal words.
		/// </summary>
		internal static string Name(string text, IReadOnlyList<string> personal)
		{
			var quoted = Quote(text);
			if (quoted == null) {
				return null;
			}
			// all of it, with its tabs and line breaks as the spaces they are written as
			text = new string(text.Select(c => char.IsWhiteSpace(c) || char.IsControl(c) ? ' ' : c).ToArray()).Trim();
			if (text.IndexOf("'s ", StringComparison.OrdinalIgnoreCase) >= 0 || text.IndexOf("\u2019s ", StringComparison.OrdinalIgnoreCase) >= 0
				|| text.EndsWith("'s", StringComparison.OrdinalIgnoreCase) || text.EndsWith("\u2019s", StringComparison.OrdinalIgnoreCase)) {
				return Withheld;
			}
			if (personal != null) {
				foreach (var word in personal) {
					// short names would match by accident
					if (!string.IsNullOrEmpty(word) && word.Length >= 3 && text.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0) {
						return Withheld;
					}
				}
			}
			return quoted;
		}

		private static string Quote(string text)
		{
			var clean = Clean(text);
			return clean.Length == 0 ? null : "\"" + clean + "\"";
		}

		/// <summary>
		/// One line of printable text of at most <see cref="MaxNameChars"/> characters.
		/// </summary>
		internal static string Clean(string text)
		{
			if (string.IsNullOrEmpty(text)) {
				return "";
			}
			var sb = new StringBuilder(text.Length);
			var space = false;
			foreach (var c in text) {
				if (char.IsWhiteSpace(c) || char.IsControl(c)) {
					space = sb.Length > 0;
					continue;
				}
				if (space) {
					sb.Append(' ');
					space = false;
				}
				// the quotes and separators of a line stay the line's own
				sb.Append(c == '"' ? '\'' : c == ';' ? ',' : c);
			}
			return Cut(sb.ToString(), MaxNameChars);
		}

		private static string Cut(string text, int max) => text.Length <= max ? text : text.Substring(0, max - 1) + "\u2026";

		private static string Count(int count, string what) => count + " " + what + (count == 1 ? "" : "s");

		private static KeyValuePair<string, string> Line(string key, string value) => new KeyValuePair<string, string>(key, value);

		internal static string Hex4(int value) => value < 0 ? "????" : value.ToString("X4", CultureInfo.InvariantCulture);

		internal static string Usage(int value)
		{
			var text = Hex4(value >> 16 & 0xFFFF) + ":" + Hex4(value & 0xFFFF);
			switch (value) {
				case 0x00010002: return text + " mouse";
				case 0x00010004: return text + " joystick";
				case 0x00010005: return text + " gamepad";
				case 0x00010006: return text + " keyboard";
				case 0x00010008: return text + " multi-axis";
				case 0x000C0001: return text + " consumer";
				default: return text;
			}
		}

		internal static string ClassName(int usbClass)
		{
			switch (usbClass) {
				case 0x01: return "audio";
				case 0x02: return "cdc";
				case 0x03: return "hid";
				case 0x06: return "image";
				case 0x07: return "printer";
				case 0x08: return "storage";
				case 0x09: return "hub";
				case 0x0A: return "cdc-data";
				case 0x0B: return "smart-card";
				case 0x0E: return "video";
				case 0xE0: return "wireless";
				case 0xEF: return "misc";
				case 0xFE: return "application";
				case 0xFF: return "vendor";
				default: return "class " + usbClass.ToString("X2", CultureInfo.InvariantCulture);
			}
		}
	}
}
