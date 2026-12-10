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
using System.IO;
using System.Linq;

namespace VisualPinball.Unity
{
	/// <summary>
	/// Reads the connected devices from Linux' sysfs, which every user may read: the USB devices and
	/// their interfaces under <c>bus/usb/devices</c>, with the serial ports and HID devices each
	/// interface provides in its folder.
	/// </summary>
	///
	/// <remarks>
	/// A device's <c>serial</c> attribute is never read, and neither is a HID device's <c>uevent</c>,
	/// which has its name (over Bluetooth, the name its owner gave it), its serial number and its
	/// address: a HID device is listed by the ids in its folder's name and by its report descriptor.
	/// </remarks>
	internal sealed class LinuxSysfsDevices
	{
		private const int UsbBus = 0x0003;

		private readonly SysfsFiles _files;
		private readonly DeviceList _list = new DeviceList { Source = "linux sysfs" };
		/// <summary>The serial ports a USB interface provides, which are not listed again as ports of their own.</summary>
		private readonly HashSet<string> _claimed = new HashSet<string>(StringComparer.Ordinal);

		private LinuxSysfsDevices(SysfsFiles files)
		{
			_files = files;
		}

		/// <param name="files">The files of sysfs; tests pass ones that only look like it.</param>
		/// <param name="root">Where sysfs is mounted.</param>
		public static DeviceList Read(SysfsFiles files = null, string root = "/sys")
		{
			return new LinuxSysfsDevices(files ?? new SysfsFiles()).Read(root);
		}

		private DeviceList Read(string root)
		{
			var usb = root + "/bus/usb/devices";
			if (!_files.IsFolder(usb)) {
				// USB turned off, as with usbcore.nousb: the serial ports on the board and the other HID devices are still there
				_list.Source = "linux sysfs, which has no USB devices folder";
				ReadOtherHid(root + "/bus/hid/devices");
				ReadOtherPorts(root + "/class/tty");
				return _list;
			}
			foreach (var path in _files.Entries(usb)) {
				var name = Name(path);
				// "1-2:1.0" is an interface, read with its device
				if (name.IndexOf(':') >= 0) {
					continue;
				}
				if (name.StartsWith("usb", StringComparison.Ordinal)) {
					_list.RootHubs++;
					continue;
				}
				_list.Usb.Add(ReadDevice(path, name));
			}
			ReadOtherHid(root + "/bus/hid/devices");
			ReadOtherPorts(root + "/class/tty");
			return _list;
		}

		private UsbDevice ReadDevice(string path, string name)
		{
			var device = new UsbDevice {
				Vendor = Hex(Attribute(path, "idVendor")),
				Product = Hex(Attribute(path, "idProduct")),
				Revision = Hex(Attribute(path, "bcdDevice")),
				Class = Hex(Attribute(path, "bDeviceClass")),
				Name = Attribute(path, "product"),
				Manufacturer = Attribute(path, "manufacturer"),
				Location = Location(name),
			};
			device.Hub = device.Class == 0x09;
			var functions = new List<UsbFunction>();
			foreach (var folder in _files.Entries(path).Where(e => Name(e).StartsWith(name + ":", StringComparison.Ordinal))) {
				var function = new UsbFunction {
					Interface = Hex(Attribute(folder, "bInterfaceNumber")),
					Class = Hex(Attribute(folder, "bInterfaceClass")),
					Driver = Uevent(folder, "DRIVER"),
				};
				foreach (var port in Ports(folder)) {
					function.Ports.Add(port);
					_claimed.Add(port);
					_list.Ports.Add(new SerialPort { Name = port, Device = device, Function = function });
				}
				foreach (var hid in _files.Entries(folder).Where(e => TryParseHidName(Name(e), out _, out _, out _))) {
					foreach (var usage in HidUsages(_files.Bytes(hid + "/report_descriptor"))) {
						function.AddUsage(usage >> 16, usage & 0xFFFF);
					}
				}
				functions.Add(function);
			}
			if (functions.Count == 1) {
				// a device with one interface is that function: one line says it all
				var only = functions[0];
				device.Self.Class = only.Class;
				device.Self.Driver = only.Driver;
				device.Self.Ports.AddRange(only.Ports);
				device.Self.Usages.AddRange(only.Usages);
				foreach (var port in _list.Ports.Where(p => p.Function == only)) {
					port.Function = device.Self;
				}
			} else {
				device.Composite = functions.Count > 1 && !device.Hub;
				device.Functions.AddRange(functions);
			}
			return device;
		}

		/// <summary>The serial ports of an interface: "tty/ttyACM0" of a CDC one, "ttyUSB0" of a converter's.</summary>
		private IEnumerable<string> Ports(string folder)
		{
			var tty = folder + "/tty";
			if (_files.IsFolder(tty)) {
				foreach (var port in _files.Entries(tty)) {
					yield return Name(port);
				}
			}
			foreach (var entry in _files.Entries(folder)) {
				var name = Name(entry);
				if (name.StartsWith("ttyUSB", StringComparison.Ordinal)) {
					yield return name;
				}
			}
		}

		/// <summary>The HID devices on another bus than USB, by their ids and usages only.</summary>
		private void ReadOtherHid(string folder)
		{
			if (!_files.IsFolder(folder)) {
				return;
			}
			foreach (var path in _files.Entries(folder)) {
				if (!TryParseHidName(Name(path), out var bus, out var vendor, out var product) || bus == UsbBus) {
					continue;
				}
				var hid = new HidDevice { Bus = BusName(bus), Vendor = vendor, Product = product };
				foreach (var usage in HidUsages(_files.Bytes(path + "/report_descriptor"))) {
					hid.Collections.AddUsage(usage >> 16, usage & 0xFFFF);
				}
				_list.Hid.Add(hid);
			}
		}

		/// <summary>The serial ports no USB device provides: the ones on the board, Bluetooth links.</summary>
		private void ReadOtherPorts(string folder)
		{
			if (!_files.IsFolder(folder)) {
				return;
			}
			foreach (var path in _files.Entries(folder)) {
				var name = Name(path);
				// consoles and pseudo terminals have no device behind them; a Bluetooth port may have none either, it is
				// listed while it is bound
				var bluetooth = name.StartsWith("rfcomm", StringComparison.Ordinal);
				if (_claimed.Contains(name) || !bluetooth && !_files.IsFolder(path + "/device")) {
					continue;
				}
				if (name.StartsWith("ttyS", StringComparison.Ordinal)) {
					// the kernel lists every port it could have; "type" is 0 for one that is not there
					var type = Attribute(path, "type");
					if (type == null || type == "0") {
						continue;
					}
				}
				var onUsb = name.StartsWith("ttyUSB", StringComparison.Ordinal) || name.StartsWith("ttyACM", StringComparison.Ordinal);
				_list.Ports.Add(new SerialPort { Name = name, Bus = onUsb ? "usb" : bluetooth ? "bluetooth" : "not on usb" });
			}
		}

		/// <summary>The name of a HID device's folder: bus, vendor and product in hexadecimal, "0003:0E8F:9207.0004".</summary>
		internal static bool TryParseHidName(string name, out int bus, out int vendor, out int product)
		{
			bus = vendor = product = -1;
			if (name == null || name.Length < 15 || name[4] != ':' || name[9] != ':' || name[14] != '.') {
				return false;
			}
			bus = Hex(name.Substring(0, 4));
			vendor = Hex(name.Substring(5, 4));
			product = Hex(name.Substring(10, 4));
			return bus >= 0 && vendor >= 0 && product >= 0;
		}

		/// <summary>
		/// The top-level collections of a HID report descriptor, each as usage page &lt;&lt; 16 | usage:
		/// what Windows lists as the device's collections, and what tells a joystick from a keyboard.
		/// </summary>
		internal static List<int> HidUsages(byte[] descriptor)
		{
			var result = new List<int>();
			if (descriptor == null) {
				return result;
			}
			int page = 0, usage = 0, depth = 0;
			var hasUsage = false;
			// what Push saves of the global items and Pop restores: of them, only the usage page matters here
			var pages = new Stack<int>();
			for (var i = 0; i < descriptor.Length;) {
				var prefix = descriptor[i];
				if (prefix == 0xFE) {
					// a long item: its size is in the next byte
					if (i + 1 >= descriptor.Length) {
						break;
					}
					i += 3 + descriptor[i + 1];
					continue;
				}
				var size = (prefix & 0x03) == 3 ? 4 : prefix & 0x03;
				if (i + 1 + size > descriptor.Length) {
					break;
				}
				var data = 0;
				for (var b = 0; b < size; b++) {
					data |= descriptor[i + 1 + b] << (8 * b);
				}
				switch (prefix & 0xFC) {
					case 0x04: // usage page
						page = data & 0xFFFF;
						break;
					case 0xA4: // push
						pages.Push(page);
						break;
					case 0xB4: // pop
						if (pages.Count > 0) {
							page = pages.Pop();
						}
						break;
					case 0x08: // usage; four bytes carry their page
						// only the first of a collection's usages names it
						if (!hasUsage) {
							usage = size == 4 ? data : page << 16 | data & 0xFFFF;
							hasUsage = true;
						}
						break;
					case 0xA0: // collection
						if (depth == 0 && hasUsage && !result.Contains(usage)) {
							result.Add(usage);
						}
						depth++;
						hasUsage = false;
						break;
					case 0xC0: // end collection
						depth = System.Math.Max(0, depth - 1);
						hasUsage = false;
						break;
					default:
						// a main item ends the usages that came before it
						if ((prefix & 0x0C) == 0) {
							hasUsage = false;
						}
						break;
				}
				i += 1 + size;
			}
			return result;
		}

		/// <summary>"1-2.4" as "bus 1 port 2.4".</summary>
		internal static string Location(string name)
		{
			var dash = name.IndexOf('-');
			return dash > 0 && dash < name.Length - 1 ? $"bus {name.Substring(0, dash)} port {name.Substring(dash + 1)}" : name;
		}

		private static string BusName(int bus)
		{
			switch (bus) {
				case 0x0005: return "bluetooth";
				case 0x0018: return "i2c";
				case 0x001C: return "spi";
				case 0x0006: return "virtual";
				default: return "bus " + bus.ToString("X4", CultureInfo.InvariantCulture);
			}
		}

		private static string Name(string path) => path.Substring(path.LastIndexOf('/') + 1);

		private string Attribute(string folder, string name)
		{
			var text = _files.Text(folder + "/" + name)?.Trim();
			return string.IsNullOrEmpty(text) ? null : text;
		}

		/// <summary>A value of the folder's "uevent" file, which names the driver without following a link.</summary>
		private string Uevent(string folder, string key)
		{
			var text = Attribute(folder, "uevent");
			if (text == null) {
				return null;
			}
			foreach (var line in text.Split('\n')) {
				if (line.StartsWith(key + "=", StringComparison.Ordinal)) {
					var value = line.Substring(key.Length + 1).Trim();
					return value.Length == 0 ? null : value;
				}
			}
			return null;
		}

		private static int Hex(string text)
		{
			return text != null && int.TryParse(text.Trim(), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value) ? value : -1;
		}
	}

	/// <summary>
	/// The files of sysfs, with "/" between the parts of a path. What can't be read is not there.
	/// </summary>
	internal class SysfsFiles
	{
		private const int MaxBytes = 65536;

		/// <summary>The paths of what is in a folder, sorted; links to folders included.</summary>
		public virtual string[] Entries(string folder)
		{
			try {
				var entries = Directory.GetFileSystemEntries(folder).Select(e => folder + "/" + Path.GetFileName(e)).ToArray();
				Array.Sort(entries, StringComparer.Ordinal);
				return entries;
			} catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) {
				return Array.Empty<string>();
			}
		}

		public virtual bool IsFolder(string path) => Directory.Exists(path);

		public virtual string Text(string path)
		{
			var bytes = Bytes(path);
			return bytes == null ? null : System.Text.Encoding.UTF8.GetString(bytes);
		}

		/// <summary>A file's bytes, read to its end: sysfs gives an attribute's largest size as its length.</summary>
		public virtual byte[] Bytes(string path)
		{
			try {
				if (!File.Exists(path)) {
					return null;
				}
				using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
				using (var memory = new MemoryStream()) {
					var buffer = new byte[4096];
					int read;
					while (memory.Length < MaxBytes && (read = stream.Read(buffer, 0, buffer.Length)) > 0) {
						memory.Write(buffer, 0, read);
					}
					return memory.ToArray();
				}
			} catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) {
				return null;
			}
		}
	}
}
