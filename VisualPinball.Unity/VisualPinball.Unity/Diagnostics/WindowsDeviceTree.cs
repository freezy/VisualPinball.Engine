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
using System.Runtime.InteropServices;
using System.Text;

namespace VisualPinball.Unity
{
	/// <summary>
	/// Reads the connected devices from Windows' device tree (the configuration manager), which is
	/// what Device Manager shows "by connection": a serial port or a HID collection is a child of
	/// the USB device that provides it.
	/// </summary>
	///
	/// <remarks>
	/// Nothing is opened and nothing needs elevated rights. Of a device's instance id, only the
	/// vendor, product and interface numbers are read: its last part is the serial number of a
	/// device that has one.
	/// </remarks>
	internal sealed class WindowsDeviceTree
	{
		/// <summary>A device tree has a few hundred nodes; this only stops a walk that does not end.</summary>
		private const int MaxNodes = 20000;
		private const int MaxDepth = 64;

		private readonly DeviceList _list = new DeviceList { Source = "windows device tree" };
		private readonly byte[] _buffer = new byte[8192];
		private readonly StringBuilder _id = new StringBuilder(512);
		private int _nodes;

		public static DeviceList Read()
		{
			var tree = new WindowsDeviceTree();
			if (CM_Locate_DevNodeW(out var root, null, 0) != Success) {
				tree._list.Note = "not listed: the device tree could not be read";
				return tree._list;
			}
			tree.Visit(root, new Context(), 0);
			return tree._list;
		}

		/// <summary>What a node's children hang on.</summary>
		private sealed class Context
		{
			public UsbDevice Usb;
			public UsbFunction Function;
			public string Bus;
			/// <summary>The HID device its HID children are the collections of, when it is not on USB.</summary>
			public HidDevice Hid;
		}

		private void Visit(uint node, Context parent, int depth)
		{
			if (++_nodes > MaxNodes || depth > MaxDepth) {
				return;
			}
			var context = Describe(node, parent);
			if (CM_Get_Child(out var child, node, 0) != Success) {
				return;
			}
			do {
				Visit(child, context, depth + 1);
			} while (CM_Get_Sibling(out child, child, 0) == Success);
		}

		private Context Describe(uint node, Context parent)
		{
			_id.Length = 0;
			_id.EnsureCapacity(512);
			if (CM_Get_Device_IDW(node, _id, (uint)_id.Capacity, 0) != Success) {
				return parent;
			}
			var id = _id.ToString().ToUpperInvariant();
			var slash = id.IndexOf('\\');
			var enumerator = slash > 0 ? id.Substring(0, slash) : id;
			Context context;
			if (enumerator == "USB") {
				context = DescribeUsb(node, id, parent);
			} else if (enumerator == "HID") {
				DescribeHid(node, id, parent);
				context = new Context { Usb = parent.Usb, Function = parent.Function, Bus = parent.Bus };
			} else if (enumerator.StartsWith("BTH", StringComparison.Ordinal)) {
				// what hangs on a Bluetooth radio is not a function of the radio's USB device
				context = new Context { Bus = "bluetooth" };
			} else if (parent.Usb != null || parent.Bus == "bluetooth") {
				// a port of FTDI's bus driver, a disk of a card reader: still the USB device's
				context = new Context { Usb = parent.Usb, Function = parent.Function, Bus = parent.Bus };
			} else {
				context = new Context { Bus = enumerator.ToLowerInvariant() };
			}
			if (String(node, PropertyClass) == "Ports") {
				var name = PortName(node);
				if (IsSerialPort(name)) {
					_list.Ports.Add(new SerialPort {
						Name = name,
						Description = String(node, PropertyDeviceDesc),
						Bus = context.Bus,
						Device = context.Usb,
						Function = context.Usb != null ? context.Function : null,
					});
					if (context.Usb != null) {
						context.Function?.Ports.Add(name);
					}
				}
			}
			return context;
		}

		private Context DescribeUsb(uint node, string id, Context parent)
		{
			if (id.StartsWith("USB\\ROOT_HUB", StringComparison.Ordinal)) {
				_list.RootHubs++;
				return new Context { Bus = "usb" };
			}
			if (!TryParseUsbId(id, out var vendor, out var product, out var iface)) {
				return new Context { Bus = "usb" };
			}
			var compatible = Strings(node, PropertyCompatibleIds);
			if (iface >= 0 && parent.Usb != null && parent.Usb.Vendor == vendor && parent.Usb.Product == product) {
				var function = new UsbFunction {
					Interface = iface,
					Class = UsbClass(compatible, out _),
					Kind = String(node, PropertyClass),
					Driver = String(node, PropertyService),
					Name = String(node, PropertyDeviceDesc),
					Problem = Problem(node),
				};
				parent.Usb.Functions.Add(function);
				return new Context { Usb = parent.Usb, Function = function, Bus = "usb" };
			}
			var device = new UsbDevice {
				Vendor = vendor,
				Product = product,
				Revision = Revision(Strings(node, PropertyHardwareId)),
				Name = BusReportedName(node),
				Location = Location(String(node, PropertyLocationInformation)),
			};
			var usbClass = UsbClass(compatible, out var ofDevice);
			var driver = String(node, PropertyService);
			device.Composite = compatible.Exists(c => c.Equals("USB\\COMPOSITE", StringComparison.OrdinalIgnoreCase));
			device.Hub = usbClass == 0x09 || driver != null && driver.StartsWith("usbhub", StringComparison.OrdinalIgnoreCase);
			device.Self.Interface = iface;
			device.Self.Driver = driver;
			device.Self.Problem = Problem(node);
			if (ofDevice) {
				device.Class = usbClass;
			} else if (!device.Composite) {
				device.Self.Class = usbClass;
			}
			if (!device.Composite && !device.Hub) {
				// of a composite device these only say that it is one
				device.Self.Kind = String(node, PropertyClass);
				device.Self.Name = String(node, PropertyDeviceDesc);
			}
			_list.Usb.Add(device);
			return new Context { Usb = device, Function = device.Self, Bus = "usb" };
		}

		private void DescribeHid(uint node, string id, Context parent)
		{
			UsbFunction collections;
			if (parent.Function != null) {
				collections = parent.Function;
			} else {
				if (parent.Hid == null) {
					parent.Hid = new HidDevice { Bus = parent.Bus, Description = String(node, PropertyDeviceDesc) };
					if (TryParseHidId(id, out var vendor, out var product)) {
						parent.Hid.Vendor = vendor;
						parent.Hid.Product = product;
					}
					_list.Hid.Add(parent.Hid);
				}
				collections = parent.Hid.Collections;
			}
			if (TryParseHidUsage(Strings(node, PropertyHardwareId), out var page, out var usage)) {
				collections.AddUsage(page, usage);
			}
			if (collections.Problem == null) {
				collections.Problem = Problem(node);
			}
		}

		#region Ids

		/// <summary>Whether a port of the "Ports" class is a serial one: the class has the parallel ports (LPT1) too.</summary>
		internal static bool IsSerialPort(string name)
		{
			return !string.IsNullOrEmpty(name) && !name.StartsWith("LPT", StringComparison.OrdinalIgnoreCase);
		}

		/// <summary>
		/// The numbers in the instance id of a USB device ("USB\VID_0E8F&amp;PID_9207\...") or of one
		/// function of a composite device ("USB\VID_0E8F&amp;PID_9207&amp;MI_02\..."); the interface
		/// is -1 for a device.
		/// </summary>
		internal static bool TryParseUsbId(string id, out int vendor, out int product, out int iface)
		{
			vendor = product = iface = -1;
			if (id == null || !id.StartsWith("USB\\VID_", StringComparison.OrdinalIgnoreCase)) {
				return false;
			}
			var end = id.IndexOf('\\', 4);
			var device = end < 0 ? id.Substring(4) : id.Substring(4, end - 4);
			if (!Hex(device, 4, 4, out vendor) || device.Length < 17 || string.Compare(device, 8, "&PID_", 0, 5, StringComparison.OrdinalIgnoreCase) != 0 || !Hex(device, 13, 4, out product)) {
				vendor = product = -1;
				return false;
			}
			var mi = device.IndexOf("&MI_", 17, StringComparison.OrdinalIgnoreCase);
			if (mi >= 0 && !Hex(device, mi + 4, 2, out iface)) {
				iface = -1;
			}
			return true;
		}

		/// <summary>
		/// The vendor and product in the instance id of a HID device: "HID\VID_046D&amp;PID_C52B&amp;MI_02\..."
		/// on USB, "HID\{...}_VID&amp;0002054C_PID&amp;05C4\..." over Bluetooth, where the vendor follows
		/// the registry that assigned it.
		/// </summary>
		internal static bool TryParseHidId(string id, out int vendor, out int product)
		{
			vendor = product = -1;
			if (id == null) {
				return false;
			}
			var end = id.IndexOf('\\', 4);
			var device = end < 0 ? id : id.Substring(0, end);
			var v = device.IndexOf("VID", StringComparison.OrdinalIgnoreCase);
			var p = device.IndexOf("PID", StringComparison.OrdinalIgnoreCase);
			if (v < 0 || p < 0) {
				return false;
			}
			var digits = HexRun(device, v + 4);
			return digits >= 4 && Hex(device, v + 4 + digits - 4, 4, out vendor) && Hex(device, p + 4, 4, out product);
		}

		/// <summary>The usage page and usage of a HID collection, from its hardware id "HID_DEVICE_UP:0001_U:0004".</summary>
		internal static bool TryParseHidUsage(List<string> hardwareIds, out int page, out int usage)
		{
			page = usage = -1;
			foreach (var id in hardwareIds) {
				if (id.StartsWith("HID_DEVICE_UP:", StringComparison.OrdinalIgnoreCase) && id.Length >= 25
					&& Hex(id, 14, 4, out page) && string.Compare(id, 18, "_U:", 0, 3, StringComparison.OrdinalIgnoreCase) == 0 && Hex(id, 21, 4, out usage)) {
					return true;
				}
			}
			page = usage = -1;
			return false;
		}

		/// <summary>The device's release number, from its hardware id "USB\VID_0E8F&amp;PID_9207&amp;REV_0100".</summary>
		internal static int Revision(List<string> hardwareIds)
		{
			foreach (var id in hardwareIds) {
				var at = id.IndexOf("&REV_", StringComparison.OrdinalIgnoreCase);
				if (at >= 0 && Hex(id, at + 5, 4, out var revision)) {
					return revision;
				}
			}
			return -1;
		}

		/// <summary>
		/// The USB class in the compatible ids: "USB\Class_03&amp;SubClass_01&amp;Prot_01" of an interface,
		/// "USB\DevClass_00&amp;SubClass_00&amp;Prot_00" of a device.
		/// </summary>
		internal static int UsbClass(List<string> compatibleIds, out bool ofDevice)
		{
			ofDevice = false;
			foreach (var id in compatibleIds) {
				if (id.StartsWith("USB\\DevClass_", StringComparison.OrdinalIgnoreCase) && Hex(id, 13, 2, out var deviceClass)) {
					ofDevice = true;
					return deviceClass;
				}
				if (id.StartsWith("USB\\Class_", StringComparison.OrdinalIgnoreCase) && Hex(id, 10, 2, out var interfaceClass)) {
					return interfaceClass;
				}
			}
			return -1;
		}

		/// <summary>"Port_#0002.Hub_#0003" as "hub 3 port 2"; anything else as it is.</summary>
		internal static string Location(string information)
		{
			if (string.IsNullOrEmpty(information)) {
				return null;
			}
			const string port = "Port_#", hub = ".Hub_#";
			var dot = information.IndexOf(hub, StringComparison.OrdinalIgnoreCase);
			if (information.StartsWith(port, StringComparison.OrdinalIgnoreCase) && dot > port.Length
				&& int.TryParse(information.Substring(port.Length, dot - port.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var portNumber)
				&& int.TryParse(information.Substring(dot + hub.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var hubNumber)) {
				return $"hub {hubNumber} port {portNumber}";
			}
			return information;
		}

		/// <summary>What Device Manager says about a problem code, for the ones a missing device comes with.</summary>
		internal static string ProblemName(uint code)
		{
			switch (code) {
				case 1: return "code 1 (not configured)";
				case 10: return "code 10 (cannot start)";
				case 18: return "code 18 (drivers need reinstalling)";
				case 22: return "code 22 (disabled)";
				case 24: return "code 24 (not present or not working)";
				case 28: return "code 28 (no driver installed)";
				case 31: return "code 31 (driver could not be loaded)";
				case 39: return "code 39 (driver corrupted or missing)";
				case 43: return "code 43 (device reported a failure)";
				case 52: return "code 52 (driver not signed)";
				default: return "code " + code;
			}
		}

		private static bool Hex(string text, int start, int length, out int value)
		{
			value = -1;
			if (start < 0 || start + length > text.Length) {
				return false;
			}
			for (var i = start; i < start + length; i++) {
				if (!Uri.IsHexDigit(text[i])) {
					return false;
				}
			}
			return int.TryParse(text.Substring(start, length), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
		}

		private static int HexRun(string text, int start)
		{
			var count = 0;
			while (start + count < text.Length && Uri.IsHexDigit(text[start + count])) {
				count++;
			}
			return count;
		}

		#endregion

		#region Properties

		private string String(uint node, uint property)
		{
			var size = (uint)_buffer.Length;
			if (CM_Get_DevNode_Registry_PropertyW(node, property, out _, _buffer, ref size, 0) != Success || size < 2) {
				return null;
			}
			return Terminated(Encoding.Unicode.GetString(_buffer, 0, (int)System.Math.Min(size, (uint)_buffer.Length) & ~1));
		}

		private List<string> Strings(uint node, uint property)
		{
			var result = new List<string>();
			var size = (uint)_buffer.Length;
			if (CM_Get_DevNode_Registry_PropertyW(node, property, out _, _buffer, ref size, 0) != Success || size < 2) {
				return result;
			}
			foreach (var part in Encoding.Unicode.GetString(_buffer, 0, (int)System.Math.Min(size, (uint)_buffer.Length) & ~1).Split('\0')) {
				if (part.Length > 0) {
					result.Add(part);
				}
			}
			return result;
		}

		/// <summary>The product string the device reported to the bus, which the driver's description replaces everywhere else.</summary>
		private string BusReportedName(uint node)
		{
			var key = new PropertyKey { Category = new Guid(0x540b947e, 0x8b40, 0x45bc, 0xa8, 0xa2, 0x6a, 0x0b, 0x89, 0x4c, 0xbd, 0xa2), Id = 4 };
			var size = (uint)_buffer.Length;
			const uint typeString = 0x12;
			if (CM_Get_DevNode_PropertyW(node, ref key, out var type, _buffer, ref size, 0) != Success || type != typeString || size < 2) {
				return null;
			}
			return Terminated(Encoding.Unicode.GetString(_buffer, 0, (int)System.Math.Min(size, (uint)_buffer.Length) & ~1));
		}

		private static string Problem(uint node)
		{
			const uint hasProblem = 0x00000400;
			if (CM_Get_DevNode_Status(out var status, out var problem, node, 0) != Success || (status & hasProblem) == 0) {
				return null;
			}
			return ProblemName(problem);
		}

		/// <summary>The port's name ("COM5"), which the port's driver keeps in the device's registry key.</summary>
		private string PortName(uint node)
		{
			const uint queryValue = 0x0001, openExisting = 1, hardwareKey = 0, regSz = 1;
			if (CM_Open_DevNode_Key(node, queryValue, 0, openExisting, out var key, hardwareKey) != Success) {
				return null;
			}
			try {
				var size = (uint)_buffer.Length;
				if (RegQueryValueExW(key, "PortName", IntPtr.Zero, out var type, _buffer, ref size) != 0 || type != regSz || size < 2) {
					return null;
				}
				return Terminated(Encoding.Unicode.GetString(_buffer, 0, (int)System.Math.Min(size, (uint)_buffer.Length) & ~1));
			} finally {
				RegCloseKey(key);
			}
		}

		private static string Terminated(string text)
		{
			var end = text.IndexOf('\0');
			text = end >= 0 ? text.Substring(0, end) : text;
			return text.Length == 0 ? null : text;
		}

		#endregion

		#region Native

		private const int Success = 0;
		private const uint PropertyDeviceDesc = 0x01;
		private const uint PropertyHardwareId = 0x02;
		private const uint PropertyCompatibleIds = 0x03;
		private const uint PropertyService = 0x05;
		private const uint PropertyClass = 0x08;
		private const uint PropertyLocationInformation = 0x0E;

		[StructLayout(LayoutKind.Sequential)]
		private struct PropertyKey
		{
			public Guid Category;
			public uint Id;
		}

		[DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
		private static extern int CM_Locate_DevNodeW(out uint node, string deviceId, uint flags);

		[DllImport("cfgmgr32.dll")]
		private static extern int CM_Get_Child(out uint child, uint node, uint flags);

		[DllImport("cfgmgr32.dll")]
		private static extern int CM_Get_Sibling(out uint sibling, uint node, uint flags);

		[DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
		private static extern int CM_Get_Device_IDW(uint node, StringBuilder buffer, uint length, uint flags);

		[DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
		private static extern int CM_Get_DevNode_Registry_PropertyW(uint node, uint property, out uint type, byte[] buffer, ref uint length, uint flags);

		[DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
		private static extern int CM_Get_DevNode_PropertyW(uint node, ref PropertyKey key, out uint type, byte[] buffer, ref uint size, uint flags);

		[DllImport("cfgmgr32.dll")]
		private static extern int CM_Get_DevNode_Status(out uint status, out uint problem, uint node, uint flags);

		[DllImport("cfgmgr32.dll")]
		private static extern int CM_Open_DevNode_Key(uint node, uint access, uint hardwareProfile, uint disposition, out IntPtr key, uint flags);

		[DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
		private static extern int RegQueryValueExW(IntPtr key, string name, IntPtr reserved, out uint type, byte[] data, ref uint size);

		[DllImport("advapi32.dll")]
		private static extern int RegCloseKey(IntPtr key);

		#endregion
	}
}
