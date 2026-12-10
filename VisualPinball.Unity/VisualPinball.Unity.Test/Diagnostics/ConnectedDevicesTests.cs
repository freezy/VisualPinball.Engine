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
using System.IO;
using System.Linq;
using System.Threading;
using FluentAssertions;
using NUnit.Framework;
using VisualPinball.Plugins;

namespace VisualPinball.Unity.Test
{
	public class ConnectedDevicesTests
	{
		private Func<DeviceList> _reader;

		[SetUp]
		public void KeepReader()
		{
			_reader = ConnectedDevices.Reader;
		}

		[TearDown]
		public void RestoreReader()
		{
			// a reading a test left running ends before the next test asks for one
			ConnectedDevices.Read(10000);
			ConnectedDevices.Reader = _reader;
			ConnectedDevices.Forget();
		}

		#region Ids

		[TestCase(@"USB\VID_0E8F&PID_9207\7&1CC7825A&0&2", 0x0E8F, 0x9207, -1)]
		[TestCase(@"USB\VID_0E8F&PID_9207&MI_02\8&18ABEFE8&0&0002", 0x0E8F, 0x9207, 2)]
		[TestCase(@"usb\vid_0403&pid_6001\a50285bi", 0x0403, 0x6001, -1)]
		[TestCase(@"USB\VID_1209&PID_EAEA&MI_0A\6&2F0C4E9&0&000A", 0x1209, 0xEAEA, 10)]
		public void ShouldReadTheNumbersOfAUsbInstanceId(string id, int vendor, int product, int iface)
		{
			WindowsDeviceTree.TryParseUsbId(id, out var v, out var p, out var i).Should().BeTrue();

			(v, p, i).Should().Be((vendor, product, iface));
		}

		[TestCase(@"USB\ROOT_HUB30\4&1A2B3C&0&0")]
		[TestCase(@"USB\VID_0E8F")]
		[TestCase(@"USB\VID_0E8G&PID_9207\1")]
		[TestCase(@"USB\VID_0E8F&PID_92\1")]
		[TestCase(@"HID\VID_0E8F&PID_9207&MI_02\8&18ABEFE8&0&0000")]
		[TestCase(@"FTDIBUS\VID_0403+PID_6001+A50285BIA\0000")]
		[TestCase("")]
		[TestCase(null)]
		public void ShouldTakeNothingElseForAUsbInstanceId(string id)
		{
			WindowsDeviceTree.TryParseUsbId(id, out var v, out var p, out var i).Should().BeFalse();

			(v, p, i).Should().Be((-1, -1, -1));
		}

		[TestCase(@"HID\VID_046D&PID_C52B&MI_02&COL01\9&2A1B&0&0000", 0x046D, 0xC52B)]
		[TestCase(@"HID\{00001124-0000-1000-8000-00805F9B34FB}_VID&0002054C_PID&05C4\8&1F2E3D4C&0&0000", 0x054C, 0x05C4)]
		[TestCase(@"HID\{00001812-0000-1000-8000-00805F9B34FB}_DEV_VID&02045E_PID&0B13_REV&0509_C83F26A1B2C3\9&1&0&0000", 0x045E, 0x0B13)]
		public void ShouldReadTheIdsOfAHidInstanceId(string id, int vendor, int product)
		{
			WindowsDeviceTree.TryParseHidId(id, out var v, out var p).Should().BeTrue();

			(v, p).Should().Be((vendor, product));
		}

		[Test]
		public void ShouldReadWhatTheHardwareIdsSay()
		{
			var hid = new List<string> { @"HID\VID_0E8F&PID_9207&REV_0100&MI_02", @"HID\VID_0E8F&PID_9207&MI_02", "HID_DEVICE_SYSTEM_GAME", "HID_DEVICE_UP:0001_U:0004", "HID_DEVICE" };
			var usb = new List<string> { @"USB\VID_0E8F&PID_9207&REV_0100", @"USB\VID_0E8F&PID_9207" };

			WindowsDeviceTree.TryParseHidUsage(hid, out var page, out var usage).Should().BeTrue();
			(page, usage).Should().Be((1, 4));
			WindowsDeviceTree.TryParseHidUsage(usb, out _, out _).Should().BeFalse();
			WindowsDeviceTree.Revision(usb).Should().Be(0x0100);
			WindowsDeviceTree.Revision(new List<string> { "HID_DEVICE" }).Should().Be(-1);

			WindowsDeviceTree.UsbClass(new List<string> { @"USB\Class_03&SubClass_01&Prot_01", @"USB\Class_03" }, out var ofDevice).Should().Be(3);
			ofDevice.Should().BeFalse();
			WindowsDeviceTree.UsbClass(new List<string> { @"USB\DevClass_00&SubClass_00&Prot_00", @"USB\COMPOSITE" }, out ofDevice).Should().Be(0);
			ofDevice.Should().BeTrue();
			WindowsDeviceTree.UsbClass(new List<string>(), out _).Should().Be(-1);

			WindowsDeviceTree.Location("Port_#0002.Hub_#0003").Should().Be("hub 3 port 2");
			WindowsDeviceTree.Location("0000.0014.0000.004.000.000.000.000.000").Should().Be("0000.0014.0000.004.000.000.000.000.000");
			WindowsDeviceTree.Location(null).Should().BeNull();
			WindowsDeviceTree.ProblemName(28).Should().Be("code 28 (no driver installed)");
			WindowsDeviceTree.ProblemName(99).Should().Be("code 99");
			// the "Ports" class has the parallel ports too
			WindowsDeviceTree.IsSerialPort("COM5").Should().BeTrue();
			WindowsDeviceTree.IsSerialPort("LPT1").Should().BeFalse();
			WindowsDeviceTree.IsSerialPort(null).Should().BeFalse();
		}

		[Test]
		public void ShouldReadTheCollectionsOfAHidReportDescriptor()
		{
			var descriptor = new byte[] {
				0x05, 0x01, 0x09, 0x04, 0xA1, 0x01,       // generic desktop, joystick, application
				0x09, 0x01, 0xA1, 0x00,                   //   pointer, physical
				0x09, 0x30, 0x09, 0x31, 0x15, 0x00, 0x26, 0xFF, 0x00, 0x75, 0x08, 0x95, 0x02, 0x81, 0x02,
				0xC0, 0xC0,
				0x06, 0x00, 0xFF, 0x09, 0x01, 0xA1, 0x01, // vendor page FF00, usage 1, application
				0x09, 0x02, 0x75, 0x08, 0x95, 0x40, 0x91, 0x02,
				0xC0,
				0x0B, 0x01, 0x00, 0x0C, 0x00, 0xA1, 0x01, // a usage that carries its page: consumer control
				0xC0,
			};

			LinuxSysfsDevices.HidUsages(descriptor).Select(DeviceListFormat.Usage).Should().Equal("0001:0004 joystick", "FF00:0001", "000C:0001 consumer");
			// Pop restores the page Push saved
			LinuxSysfsDevices.HidUsages(new byte[] { 0x05, 0x01, 0xA4, 0x05, 0x0C, 0xB4, 0x09, 0x04, 0xA1, 0x01, 0xC0 }).Select(DeviceListFormat.Usage).Should().Equal("0001:0004 joystick");
			LinuxSysfsDevices.HidUsages(null).Should().BeEmpty();
			// cut off in the middle of an item
			LinuxSysfsDevices.HidUsages(new byte[] { 0x05, 0x01, 0x09, 0x05, 0xA1 }).Should().BeEmpty();
			LinuxSysfsDevices.HidUsages(new byte[] { 0xFE }).Should().BeEmpty();
		}

		#endregion

		#region Lines

		[Test]
		public void ShouldWriteADeviceWithItsInterfacesOnOneLine()
		{
			var list = new DeviceList { Source = "windows device tree", RootHubs = 2 };
			var board = new UsbDevice { Vendor = 0x0E8F, Product = 0x9207, Revision = 0x0100, Name = "PinOne", Composite = true, Location = "hub 3 port 2" };
			board.Self.Driver = "usbccgp";
			var serial = new UsbFunction { Interface = 0, Class = 0x02, Kind = "Ports", Driver = "usbser", Name = "USB Serial Device" };
			serial.Ports.Add("COM5");
			var joystick = new UsbFunction { Interface = 2, Class = 0x03, Kind = "HIDClass", Driver = "HidUsb", Name = "USB Input Device" };
			joystick.AddUsage(1, 4);
			joystick.AddUsage(1, 4);
			board.Functions.Add(joystick);
			board.Functions.Add(serial);
			var noDriver = new UsbDevice { Vendor = 0x1209, Product = 0xEAEA, Revision = 0x0008, Name = "Pinscape Controller", Location = "hub 3 port 4" };
			noDriver.Self.Class = 0xFF;
			noDriver.Self.Problem = WindowsDeviceTree.ProblemName(28);
			list.Usb.Add(noDriver);
			list.Usb.Add(board);
			list.Usb.Add(new UsbDevice { Vendor = 0x05E3, Product = 0x0608, Hub = true });
			list.Usb.Add(new UsbDevice { Vendor = 0x05E3, Product = 0x0608, Hub = true });
			list.Usb.Add(new UsbDevice { Vendor = 0x0BDA, Product = 0x0411, Hub = true });
			list.Ports.Add(new SerialPort { Name = "COM5", Description = "USB Serial Device", Device = board, Function = serial });
			list.Ports.Add(new SerialPort { Name = "COM1", Description = "Communications Port", Bus = "acpi" });
			var controller = new HidDevice { Bus = "bluetooth", Vendor = 0x054C, Product = 0x05C4, Description = "HID-compliant game controller" };
			controller.Collections.AddUsage(1, 5);
			list.Hid.Add(controller);

			var lines = DeviceListFormat.Lines(list).Select(l => l.Key + ": " + l.Value);

			lines.Should().Equal(
				"source: windows device tree",
				"usb: 2 devices, 3 hubs, 2 root hubs",
				"ports: COM1 = acpi \"Communications Port\"; COM5 = usb 0E8F:9207 if 0 \"USB Serial Device\"",
				"usb 0E8F:9207: \"PinOne\", rev 0100, composite, driver usbccgp, at hub 3 port 2; "
					+ "if 0: cdc, Ports, driver usbser, \"USB Serial Device\", port COM5; "
					+ "if 2: hid, HIDClass, driver HidUsb, \"USB Input Device\", usage 0001:0004 joystick",
				"usb 1209:EAEA: \"Pinscape Controller\", rev 0008, vendor, no driver, PROBLEM: code 28 (no driver installed), at hub 3 port 4",
				"usb hubs: 05E3:0608 x2, 0BDA:0411",
				"hid 054C:05C4: bluetooth, \"HID-compliant game controller\", usage 0001:0005 gamepad");
		}

		[Test]
		public void ShouldSayWhyThereIsNoList()
		{
			DeviceListFormat.Lines(new DeviceList { Source = "linux sysfs", Note = "not listed: sysfs has no USB devices folder" })
				.Select(l => l.Key + ": " + l.Value).Should().Equal("source: linux sysfs", "usb: not listed: sysfs has no USB devices folder");
			DeviceListFormat.Lines(new DeviceList()).Select(l => l.Key + ": " + l.Value).Should().Equal("usb: 0 devices, 0 hubs, 0 root hubs", "ports: none");
		}

		[Test]
		public void ShouldGiveTwoDevicesOfOneModelALineEach()
		{
			var list = new DeviceList();
			list.Usb.Add(new UsbDevice { Vendor = 0xFAFA, Product = 0x00F0, Location = "hub 1 port 2" });
			list.Usb.Add(new UsbDevice { Vendor = 0xFAFA, Product = 0x00F0, Location = "hub 1 port 1" });
			list.Usb.Add(new UsbDevice { Vendor = 0xFAFA, Product = 0x00F0, Location = "hub 1 port 3" });

			var lines = DeviceListFormat.Lines(list);

			lines.Select(l => l.Key).Should().Equal("usb", "ports", "usb FAFA:00F0", "usb FAFA:00F0 #2", "usb FAFA:00F0 #3");
			lines.Skip(2).Select(l => l.Value).Should().Equal("no driver, at hub 1 port 1", "no driver, at hub 1 port 2", "no driver, at hub 1 port 3");
		}

		[Test]
		public void ShouldWithholdANameThatReadsLikeItsOwners()
		{
			var personal = new[] { "jane", "JANES-PC", "al" };

			DeviceListFormat.Name("PinOne", personal).Should().Be("\"PinOne\"");
			DeviceListFormat.Name("Jane's Keyboard", null).Should().Be(DeviceListFormat.Withheld);
			DeviceListFormat.Name("Jane's\tKeyboard", null).Should().Be(DeviceListFormat.Withheld);
			DeviceListFormat.Name("Keyboard of Jane\u2019s", null).Should().Be(DeviceListFormat.Withheld);
			DeviceListFormat.Name("JANE Phone", personal).Should().Be(DeviceListFormat.Withheld);
			DeviceListFormat.Name("Camera on janes-pc", personal).Should().Be(DeviceListFormat.Withheld);
			// a name of two letters is in too many words to go by
			DeviceListFormat.Name("Virtual Pinscape", personal).Should().Be("\"Virtual Pinscape\"");
			DeviceListFormat.Name("   ", personal).Should().BeNull();
			DeviceListFormat.Name(null, personal).Should().BeNull();

			var list = new DeviceList();
			list.Usb.Add(new UsbDevice { Vendor = 0x05AC, Product = 0x12A8, Name = "Jane's iPhone", Manufacturer = "Apple Inc." });
			DeviceListFormat.Lines(list, personal).Last().Value.Should().StartWith(DeviceListFormat.Withheld + " by \"Apple Inc.\"").And.NotContain("Jane");
		}

		[Test]
		public void ShouldCountALineAsTheJsonItBecomes()
		{
			DeviceListFormat.Bytes("usb", "abc").Should().Be(3 + 3 + 8);
			// a quote is escaped, and a letter outside ASCII is more than one byte
			DeviceListFormat.Bytes("usb", "\"a\"").Should().Be(3 + 3 + 2 + 8);
			DeviceListFormat.Bytes("usb", "\u0423\u0441\u0442\u0440").Should().Be(3 + 8 + 8);

			var list = new DeviceList();
			for (var i = 0; i < 100; i++) {
				list.Usb.Add(new UsbDevice { Vendor = i, Product = i, Name = new string('\u0423', 40), Location = "hub 1 port " + i });
			}
			var lines = DeviceListFormat.Lines(list);
			lines.Sum(l => DeviceListFormat.Bytes(l.Key, l.Value)).Should().BeLessThan(DeviceListFormat.MaxBytes + 200);
			lines.Last().Key.Should().Be("not listed");
		}

		[Test]
		public void ShouldKeepStringsOnOneShortLine()
		{
			DeviceListFormat.Clean("  USB \t Serial\r\nDevice\0 ").Should().Be("USB Serial Device");
			DeviceListFormat.Clean("say \"hi\"; bye").Should().Be("say 'hi', bye");
			DeviceListFormat.Clean(new string('x', 200)).Should().HaveLength(DeviceListFormat.MaxNameChars).And.EndWith("\u2026");
			DeviceListFormat.Clean(null).Should().BeEmpty();
		}

		[Test]
		public void ShouldStayWithinTheSizeOfAReportSection()
		{
			var list = new DeviceList();
			for (var i = 0; i < 300; i++) {
				var device = new UsbDevice { Vendor = 0x1000 + i, Product = i, Name = new string('n', 100), Manufacturer = new string('m', 100), Composite = true };
				for (var f = 0; f < 12; f++) {
					var function = new UsbFunction { Interface = f, Class = 3, Kind = "HIDClass", Driver = "HidUsb", Name = new string('d', 100) };
					function.AddUsage(1, f);
					device.Functions.Add(function);
				}
				list.Usb.Add(device);
				list.Hid.Add(new HidDevice { Bus = "bluetooth", Vendor = i, Product = i });
				list.Ports.Add(new SerialPort { Name = "COM" + i, Description = new string('p', 100) });
			}

			var lines = DeviceListFormat.Lines(list);

			lines.Count.Should().BeLessOrEqualTo(DeviceListFormat.MaxLines + 1);
			lines.Sum(l => DeviceListFormat.Bytes(l.Key, l.Value)).Should().BeLessThan(DeviceListFormat.MaxBytes + 200);
			lines.All(l => l.Value.Length <= DeviceListFormat.MaxLineChars).Should().BeTrue();
			var ports = lines.Single(l => l.Key == "ports").Value;
			var portsListed = ports.Split(new[] { "; " }, StringSplitOptions.None).Count(p => p.StartsWith("COM", StringComparison.Ordinal));
			portsListed.Should().BeGreaterThan(2);
			ports.Should().EndWith($"; and {300 - portsListed} more");
			lines.Select(l => l.Key).Should().OnlyHaveUniqueItems();
			var usb = lines.Count(l => l.Key.StartsWith("usb ", StringComparison.Ordinal));
			var hid = lines.Count(l => l.Key.StartsWith("hid ", StringComparison.Ordinal));
			usb.Should().BeGreaterThan(5).And.BeLessThan(300);
			lines.Last().Key.Should().Be("not listed");
			lines.Last().Value.Should().StartWith($"{300 - usb} USB devices, {300 - hid} HID devices");
		}

		#endregion

		#region Linux

		[Test]
		public void ShouldReadTheDevicesOfSysfs()
		{
			var files = new FakeSysfs();
			const string usb = "/sys/bus/usb/devices";
			files.Add(usb + "/usb1", ("idVendor", "1d6b"), ("idProduct", "0002"), ("bDeviceClass", "09"));
			// as the kernel lists them next to their devices: read with the device
			files.Add(usb + "/1-2:1.0", ("bInterfaceNumber", "00"));

			const string board = usb + "/1-2";
			files.Add(board, ("idVendor", "0e8f\n"), ("idProduct", "9207\n"), ("bcdDevice", "0100\n"), ("bDeviceClass", "00\n"),
				("product", "PinOne\n"), ("manufacturer", "Clev Soft\n"), ("serial", "SERIAL-OF-JANE\n"));
			files.Add(board + "/1-2:1.0", ("bInterfaceNumber", "00\n"), ("bInterfaceClass", "02\n"), ("uevent", "DEVTYPE=usb_interface\nDRIVER=cdc_acm\nPRODUCT=e8f/9207/100\n"));
			files.Add(board + "/1-2:1.0/tty/ttyACM0", ("dev", "166:0"));
			files.Add(board + "/1-2:1.1", ("bInterfaceNumber", "01\n"), ("bInterfaceClass", "0a\n"), ("uevent", "DRIVER=cdc_acm\n"));
			files.Add(board + "/1-2:1.2", ("bInterfaceNumber", "02\n"), ("bInterfaceClass", "03\n"), ("uevent", "DRIVER=usbhid\n"));
			files.Add(board + "/1-2:1.2/0003:0E8F:9207.0004", ("uevent", "HID_NAME=Clev Soft PinOne\nHID_PHYS=usb-0000:00:14.0-2/input2\nHID_UNIQ=SERIAL-OF-JANE\n"));
			files.Add(board + "/1-2:1.2/0003:0E8F:9207.0004/report_descriptor", new byte[] { 0x05, 0x01, 0x09, 0x04, 0xA1, 0x01, 0xC0 });

			files.Add(usb + "/1-3", ("idVendor", "05e3"), ("idProduct", "0608"), ("bDeviceClass", "09"));
			files.Add(usb + "/1-3/1-3:1.0", ("bInterfaceNumber", "00"), ("bInterfaceClass", "09"), ("uevent", "DRIVER=hub\n"));

			const string converter = usb + "/1-3.1";
			files.Add(converter, ("idVendor", "0403"), ("idProduct", "6001"), ("bcdDevice", "0600"), ("bDeviceClass", "00"),
				("product", "FT232R USB UART"), ("manufacturer", "FTDI"), ("serial", "A50285BI"));
			files.Add(converter + "/1-3.1:1.0", ("bInterfaceNumber", "00"), ("bInterfaceClass", "ff"), ("uevent", "DRIVER=ftdi_sio\n"));
			files.Add(converter + "/1-3.1:1.0/ttyUSB0/tty/ttyUSB0", ("dev", "188:0"));

			const string hid = "/sys/bus/hid/devices";
			files.Add(hid + "/0003:0E8F:9207.0004", ("uevent", "HID_NAME=Clev Soft PinOne\n"));
			files.Add(hid + "/0005:054C:05C4.0007", ("uevent", "HID_NAME=Jane's Controller\nHID_PHYS=5c:f3:70:aa:bb:cc\nHID_UNIQ=a4:53:85:00:11:22\n"));
			files.Add(hid + "/0005:054C:05C4.0007/report_descriptor", new byte[] { 0x05, 0x01, 0x09, 0x05, 0xA1, 0x01, 0xC0 });

			const string tty = "/sys/class/tty";
			files.Add(tty + "/tty0", ("dev", "4:0"));
			files.Add(tty + "/ttyS0", ("type", "4\n"));
			files.Add(tty + "/ttyS0/device", ("uevent", ""));
			files.Add(tty + "/ttyS1", ("type", "0\n"));
			files.Add(tty + "/ttyS1/device", ("uevent", ""));
			files.Add(tty + "/ttyACM0/device", ("uevent", ""));
			files.Add(tty + "/ttyUSB0/device", ("uevent", ""));
			files.Add(tty + "/rfcomm0/device", ("uevent", ""));
			// bound to a link that has no device of its own
			files.Add(tty + "/rfcomm1", ("dev", "216:1"));

			var lines = DeviceListFormat.Lines(LinuxSysfsDevices.Read(files)).Select(l => l.Key + ": " + l.Value).ToList();

			lines.Should().Equal(
				"source: linux sysfs",
				"usb: 2 devices, 1 hub, 1 root hub",
				"ports: rfcomm0 = bluetooth; rfcomm1 = bluetooth; ttyACM0 = usb 0E8F:9207 if 0; ttyS0 = not on usb; ttyUSB0 = usb 0403:6001",
				"usb 0403:6001: \"FT232R USB UART\" by \"FTDI\", rev 0600, vendor, driver ftdi_sio, port ttyUSB0, at bus 1 port 3.1",
				"usb 0E8F:9207: \"PinOne\" by \"Clev Soft\", rev 0100, composite, at bus 1 port 2; "
					+ "if 0: cdc, driver cdc_acm, port ttyACM0; if 1: cdc-data, driver cdc_acm; if 2: hid, driver usbhid, usage 0001:0004 joystick",
				"usb hubs: 05E3:0608",
				"hid 054C:05C4: bluetooth, usage 0001:0005 gamepad");
			string.Join("\n", lines).Should().NotContain("JANE").And.NotContain("Jane").And.NotContain("A50285BI").And.NotContain("a4:53").And.NotContain("5c:f3");
			// what holds a serial number, an address or an owner's name is not even read: a device's "serial", and a
			// HID device's "uevent" with its HID_NAME, HID_PHYS and HID_UNIQ
			files.Read.Should().NotContain(p => p.EndsWith("/serial", StringComparison.Ordinal));
			files.Read.Should().NotContain(p => System.Text.RegularExpressions.Regex.IsMatch(p, @"/[0-9A-F]{4}:[0-9A-F]{4}:[0-9A-F]{4}\.[0-9A-F]{4}/uevent$"));
			files.Read.Should().Contain(p => p.EndsWith("/1-2:1.2/uevent", StringComparison.Ordinal), "an interface's own uevent names its driver");
		}

		[Test]
		public void ShouldSayThatSysfsHasNoUsbFolder()
		{
			var files = new FakeSysfs();
			files.Add("/sys/class/tty/ttyS0", ("type", "4\n"));
			files.Add("/sys/class/tty/ttyS0/device", ("uevent", ""));

			var list = LinuxSysfsDevices.Read(files);

			list.Note.Should().BeNull("the ports on the board are listed without USB");
			DeviceListFormat.Lines(list).Select(l => l.Key + ": " + l.Value).Should().Equal(
				"source: linux sysfs, which has no USB devices folder", "usb: 0 devices, 0 hubs, 0 root hubs", "ports: ttyS0 = not on usb");
		}

		[Test]
		public void ShouldReadFilesAndFolders()
		{
			var path = Path.Combine(Path.GetTempPath(), "vpe-sysfs-" + Guid.NewGuid().ToString("N"));
			try {
				File.WriteAllText(path, "0e8f\n");
				var files = new SysfsFiles();

				files.Text(path.Replace('\\', '/')).Should().Be("0e8f\n");
				files.Bytes(path + ".missing").Should().BeNull();
				files.Entries(path + ".missing").Should().BeEmpty();
				files.Entries(Path.GetDirectoryName(path).Replace('\\', '/')).Should().Contain(e => e.EndsWith("/" + Path.GetFileName(path), StringComparison.Ordinal));

			} finally {
				File.Delete(path);
			}
		}

		/// <summary>Files that are only in memory: sysfs' names have colons, which Windows' file names can't.</summary>
		private sealed class FakeSysfs : SysfsFiles
		{
			private readonly Dictionary<string, byte[]> _content = new Dictionary<string, byte[]>(StringComparer.Ordinal);
			private readonly HashSet<string> _folders = new HashSet<string>(StringComparer.Ordinal);

			/// <summary>The files that were read.</summary>
			public readonly List<string> Read = new List<string>();

			public void Add(string folder, params (string Name, string Value)[] attributes)
			{
				foreach (var attribute in attributes) {
					Add(folder + "/" + attribute.Name, System.Text.Encoding.UTF8.GetBytes(attribute.Value));
				}
			}

			public void Add(string path, byte[] content)
			{
				_content[path] = content;
				for (var slash = path.LastIndexOf('/'); slash > 0; slash = path.LastIndexOf('/', slash - 1)) {
					_folders.Add(path.Substring(0, slash));
				}
			}

			public override string[] Entries(string folder)
			{
				return _content.Keys.Concat(_folders)
					.Where(p => p.StartsWith(folder + "/", StringComparison.Ordinal) && p.IndexOf('/', folder.Length + 1) < 0)
					.Distinct().OrderBy(p => p, StringComparer.Ordinal).ToArray();
			}

			public override bool IsFolder(string path) => _folders.Contains(path);

			public override byte[] Bytes(string path)
			{
				Read.Add(path);
				return _content.TryGetValue(path, out var content) ? content : null;
			}
		}

		[TestCase("0003:0E8F:9207.0004", 3, 0x0E8F, 0x9207)]
		[TestCase("0005:054C:05C4.0007", 5, 0x054C, 0x05C4)]
		public void ShouldReadTheNameOfAHidFolder(string name, int bus, int vendor, int product)
		{
			LinuxSysfsDevices.TryParseHidName(name, out var b, out var v, out var p).Should().BeTrue();

			(b, v, p).Should().Be((bus, vendor, product));
			LinuxSysfsDevices.TryParseHidName("tty", out _, out _, out _).Should().BeFalse();
			LinuxSysfsDevices.TryParseHidName("1-2:1.2", out _, out _, out _).Should().BeFalse();
			LinuxSysfsDevices.TryParseHidName("000Z:0E8F:9207.0004", out _, out _, out _).Should().BeFalse();
		}

		#endregion

		#region Section

		[Test]
		public void ShouldListThisComputersDevices()
		{
			var writer = new DiagnosticsWriter();

			ConnectedDevices.Describe(writer);

			writer.Entries.Select(e => e.Key).Should().OnlyHaveUniqueItems().And.Contain("listed").And.Contain("usb");
			writer.Entries.Sum(e => DeviceListFormat.Bytes(e.Key, e.Value)).Should().BeLessThan(DeviceListFormat.MaxBytes + 300);
			writer.Entries.Count.Should().BeLessOrEqualTo(DeviceListFormat.MaxLines + 2);
		}

		[Test]
		public void ShouldNotWaitForASystemThatDoesNotAnswer()
		{
			using var release = new ManualResetEventSlim(false);
			var readings = 0;
			ConnectedDevices.Forget();
			ConnectedDevices.Reader = () => {
				Interlocked.Increment(ref readings);
				release.Wait(5000);
				return new DeviceList();
			};
			try {
				var watch = System.Diagnostics.Stopwatch.StartNew();

				var list = ConnectedDevices.Read(50, out _, out _, out var timedOut);

				watch.ElapsedMilliseconds.Should().BeLessThan(2000);
				list.Note.Should().Be("not listed: the system did not answer within 50 ms");
				// a second caller waits for the reading that runs, and starts no other
				ConnectedDevices.Read(50).Note.Should().Be("not listed: the system did not answer within 50 ms");
				readings.Should().Be(1);

				// the list that reading gives in the end, like any read after it, is newer than the answer that it did
				// not come in time
				release.Set();
				ConnectedDevices.Read(10000, out _, out _, out var answered).Note.Should().BeNull();
				answered.Should().BeGreaterThan(timedOut);

			} finally {
				release.Set();
				ConnectedDevices.Read(10000);
			}
		}

		[Test]
		public void ShouldNotLetAReadingOfAnEarlierSessionHoldBackThisOnes()
		{
			ConnectedDevices.Reader = () => new DeviceList { Source = "this session" };
			var current = new DiagnosticsWriter();
			ConnectedDevices.Describe(current, VpeLog.SessionId, out var order);
			// a worker of the session before, which reads later
			ConnectedDevices.Reader = () => new DeviceList { Source = "earlier session" };
			var earlier = new DiagnosticsWriter();
			ConnectedDevices.Describe(earlier, "earlier", out var earlierOrder);
			earlierOrder.Should().BeGreaterThan(order);

			ConnectedDevices.Publish(earlier, earlierOrder, "earlier");
			ConnectedDevices.Publish(current, order, VpeLog.SessionId);

			DiagnosticsContext.Get(ConnectedDevices.Section).Entries.Should().Contain(new KeyValuePair<string, string>("source", "this session"));
		}

		[Test]
		public void ShouldGiveTheLastListWhenTheSystemDoesNotAnswer()
		{
			using var release = new ManualResetEventSlim(false);
			var first = new DeviceList { Source = "test" };
			first.Usb.Add(new UsbDevice { Vendor = 0x0E8F, Product = 0x9207 });
			ConnectedDevices.Reader = () => first;
			ConnectedDevices.Read(10000, out _, out var older, out var firstOrder).Should().BeSameAs(first);
			older.Should().BeFalse();
			long timedOutOrder;

			ConnectedDevices.Reader = () => {
				release.Wait(5000);
				return new DeviceList();
			};
			try {
				ConnectedDevices.Read(50, out _, out older, out var order).Should().BeSameAs(first);
				older.Should().BeTrue();
				// numbered as the reading that timed out, just below the list it may still give
				order.Should().BeGreaterThan(firstOrder);
				timedOutOrder = order;

			} finally {
				release.Set();
				ConnectedDevices.Read(10000);
			}

			ConnectedDevices.Read(10000, out _, out older, out var laterOrder);
			older.Should().BeFalse();
			laterOrder.Should().BeGreaterThan(timedOutOrder);

			// a reading that failed is not a list to fall back on, and the last list, given after it, is newer than it
			ConnectedDevices.Reader = () => throw new InvalidOperationException("no");
			ConnectedDevices.Read(10000, out _, out _, out var failedOrder).Note.Should().StartWith("not listed: InvalidOperationException");
			ConnectedDevices.Reader = () => {
				release.Reset();
				release.Wait(5000);
				return new DeviceList();
			};
			try {
				ConnectedDevices.Read(50, out _, out older, out var fallbackOrder).Note.Should().BeNull();
				older.Should().BeTrue();
				fallbackOrder.Should().BeGreaterThan(failedOrder);

			} finally {
				release.Set();
				ConnectedDevices.Read(10000);
			}
		}

		[Test]
		public void ShouldSayThatListingFailed()
		{
			ConnectedDevices.Reader = () => throw new DllNotFoundException("cfgmgr32.dll");

			var writer = new DiagnosticsWriter();
			ConnectedDevices.Describe(writer);

			writer.Entries.Single(e => e.Key == "usb").Value.Should().Be("not listed: DllNotFoundException: cfgmgr32.dll");
		}

		#endregion
	}
}
