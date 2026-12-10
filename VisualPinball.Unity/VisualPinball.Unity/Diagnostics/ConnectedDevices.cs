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
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using NLog;
using UnityEngine;
using VisualPinball.Plugins;
using Logger = NLog.Logger;

namespace VisualPinball.Unity
{
	/// <summary>
	/// The "Devices" section of the diagnostics: the USB devices connected to the computer, with the
	/// serial ports and HID collections they provide, so a report about a board, a controller or a
	/// display adapter that isn't found shows whether the system sees it, as what, and with which
	/// driver.
	/// </summary>
	///
	/// <remarks>
	/// <para>The list is read on a worker thread when a session starts and when a table starts
	/// loading, and again, as of that moment, when a report is built (it is a source registered
	/// with <see cref="DiagnosticsContext.Register"/>). Reading takes some ten milliseconds. A
	/// caller waits at most <see cref="TimeoutMs"/>, gets the last list that was read when the
	/// system doesn't answer in that time, and is never failed.</para>
	///
	/// <para>What is written per USB device: vendor and product id, the product string the device
	/// reports (and on Linux its manufacturer string), its release number, USB class, the driver
	/// bound to it, the driver's description, where it is plugged in, a problem the system reports,
	/// and per interface the same plus HID usages and serial port names. Never written: serial
	/// numbers, instance, container and path ids, the names of Bluetooth devices, and a product
	/// string that reads like its owner named the device.</para>
	///
	/// <para>Windows reads its device tree, Linux sysfs. On macOS nothing is listed.</para>
	/// </remarks>
	public static class ConnectedDevices
	{
		/// <summary>The section's name in the diagnostics.</summary>
		public const string Section = DiagnosticsContext.Devices;

		/// <summary>How long a caller waits for the system's answer, in milliseconds.</summary>
		public const int TimeoutMs = 2000;

		private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
		private static readonly object Lock = new object();
		private static readonly Source DiagnosticsSource = new Source();
		private static readonly string[] Personal = PersonalWords();
		private static Task<DeviceList> _reading;
		// Readings are numbered as they start, and what comes of one is ordered by that, whatever the clock says: the
		// list a reading gives is newer than the answer that it did not come in time, and older than the next reading's.
		private static long _readingOrder;
		private static DeviceList _last;
		private static DateTime _lastAt;
		private static long _lastOrder;
		private static long _describedOrder;
		/// <summary>The session <see cref="_describedOrder"/> is of: a reading of an earlier one says nothing about this one's.</summary>
		private static string _describedSession;
		private static SynchronizationContext _mainThread;
		private static volatile bool _started;

		/// <summary>Reads the devices; tests replace it.</summary>
		internal static Func<DeviceList> Reader = ReadSystem;

		[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
		private static void OnSubsystemRegistration()
		{
			_mainThread = SynchronizationContext.Current;
			_started = true;
			DiagnosticsContext.Register(DiagnosticsSource);
			VpeLog.SessionStarted -= RefreshInBackground;
			VpeLog.SessionStarted += RefreshInBackground;
			// logging may have started the session, and cleared the sections, before this ran
			if (DiagnosticsContext.Get(DiagnosticsContext.System) != null) {
				RefreshInBackground();
			}
		}

		/// <summary>
		/// Writes the devices connected now. Any thread. Waits for the system at most
		/// <see cref="TimeoutMs"/> and never throws: what went wrong is the section's content then.
		/// </summary>
		public static void Describe(DiagnosticsWriter writer) => Describe(writer, VpeLog.SessionId, out _);

		/// <param name="order">The number of the reading the list that was written is of.</param>
		/// <param name="session">The session the section is for.</param>
		internal static void Describe(DiagnosticsWriter writer, string session, out long order)
		{
			var watch = Stopwatch.StartNew();
			var list = Read(TimeoutMs, out var readAt, out var older, out order);
			lock (Lock) {
				// a reading of an earlier session, which it will not be published in, leaves this one's alone
				if (session == VpeLog.SessionId) {
					if (session != _describedSession) {
						_describedSession = session;
						_describedOrder = order;
					} else if (order > _describedOrder) {
						_describedOrder = order;
					}
				}
			}
			var at = readAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "Z";
			writer.Add("listed", older ? $"{at}; not read again: the system did not answer within {TimeoutMs} ms" : $"{at} in {watch.ElapsedMilliseconds} ms");
			foreach (var line in DeviceListFormat.Lines(list, Personal)) {
				writer.Add(line.Key, line.Value);
			}
		}

		/// <summary>
		/// Reads the devices on a worker thread and publishes the section when it has them, on the
		/// main thread. Returns at once. Does nothing before the player or play mode has started:
		/// nothing reports from the editor's edit mode.
		/// </summary>
		public static void RefreshInBackground()
		{
			if (!_started) {
				return;
			}
			var mainThread = _mainThread;
			// the editor begins a session per play session, and its sections are not the last one's
			var session = VpeLog.SessionId;
			Task.Run(() => {
				var writer = new DiagnosticsWriter();
				Describe(writer, session, out var order);
				if (mainThread != null) {
					mainThread.Post(_ => Publish(writer, order, session), null);
				} else {
					Publish(writer, order, session);
				}
			});
		}

		internal static void Publish(DiagnosticsWriter writer, long order, string session)
		{
			try {
				if (session != VpeLog.SessionId) {
					return;
				}
				lock (Lock) {
					// a report that was built meanwhile has a list of a later reading: this one would put the older back
					if (session == _describedSession && order < _describedOrder) {
						return;
					}
				}
				DiagnosticsContext.Set(Section, writer);
			} catch (Exception e) {
				// diagnostics must never get in the way of what they describe
				Logger.Error(e, "Cannot publish the connected devices.");
			}
		}

		internal static DeviceList Read(int timeoutMs) => Read(timeoutMs, out _, out _, out _);

		internal static DeviceList Read(int timeoutMs, out DateTime readAt, out bool older) => Read(timeoutMs, out readAt, out older, out _);

		/// <summary>Forgets the last list that was read; for tests.</summary>
		internal static void Forget()
		{
			lock (Lock) {
				_last = null;
			}
		}

		/// <summary>
		/// The devices, or a list that says why there is none. One reading runs at a time: a caller
		/// that comes while one runs waits for that one. When the system doesn't answer in time, the
		/// caller gets the last list that was read, if there is one.
		/// </summary>
		/// <param name="readAt">When the list was read.</param>
		/// <param name="older">Whether it is the last list, not one read now.</param>
		/// <param name="order">The number of the reading the list is of: higher is newer. The last list, given for a reading
		/// that timed out, is numbered just below that reading: above every reading that ended before, a failed one
		/// included, and below the list the reading may still give; or as itself, if it is that reading's list.</param>
		internal static DeviceList Read(int timeoutMs, out DateTime readAt, out bool older, out long order)
		{
			readAt = DateTime.UtcNow;
			older = false;
			Task<DeviceList> reading;
			lock (Lock) {
				if (_reading == null || _reading.IsCompleted) {
					var reader = Reader;
					var number = ++_readingOrder;
					_reading = Task.Run(() => ReadSafely(reader, number));
				}
				reading = _reading;
				order = _readingOrder * 2;
			}
			try {
				if (reading.Wait(timeoutMs)) {
					return reading.Result;
				}
			} catch (Exception e) {
				return Failed(e);
			}
			Logger.Warn("The system did not list its devices within {Timeout} ms.", timeoutMs);
			// below the list this reading may still give
			order--;
			lock (Lock) {
				if (_last != null) {
					readAt = _lastAt;
					older = true;
					// the reading may have ended meanwhile, and its list is newer than the one before it
					if (_lastOrder > order) {
						order = _lastOrder;
					}
					return _last;
				}
			}
			return new DeviceList { Note = $"not listed: the system did not answer within {timeoutMs} ms" };
		}

		private static DeviceList ReadSafely(Func<DeviceList> reader, long order)
		{
			try {
				var list = reader() ?? new DeviceList { Note = "not listed" };
				if (list.Note == null) {
					lock (Lock) {
						_last = list;
						_lastAt = DateTime.UtcNow;
						_lastOrder = order * 2;
					}
				}
				return list;
			} catch (Exception e) {
				return Failed(e);
			}
		}

		private static DeviceList Failed(Exception e)
		{
			e = e is AggregateException aggregate && aggregate.InnerException != null ? aggregate.InnerException : e;
			Logger.Warn(e, "Cannot list the connected devices.");
			return new DeviceList { Note = $"not listed: {e.GetType().Name}: {DeviceListFormat.Clean(e.Message)}" };
		}

		private static DeviceList ReadSystem()
		{
			if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
				return WindowsDeviceTree.Read();
			}
			if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) {
				return LinuxSysfsDevices.Read();
			}
			return new DeviceList { Note = "not listed on this operating system" };
		}

		/// <summary>The words that make a device's name its owner's: a product string with one is withheld.</summary>
		private static string[] PersonalWords()
		{
			try {
				return new[] { Environment.UserName, Environment.MachineName };
			} catch (Exception) {
				return Array.Empty<string>();
			}
		}

		private sealed class Source : IDiagnosticsSource
		{
			public string DiagnosticsSection => Section;

			public void Describe(DiagnosticsWriter writer) => ConnectedDevices.Describe(writer);
		}
	}
}
