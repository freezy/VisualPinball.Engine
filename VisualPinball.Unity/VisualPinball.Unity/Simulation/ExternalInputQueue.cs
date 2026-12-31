// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
// https://github.com/freezy/VisualPinball.Engine
//
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Threading;

namespace VisualPinball.Unity.Simulation
{
	/// <summary>
	/// Gameplay input from sources other than the native poller, such as VR controllers: their own queue, since
	/// <see cref="InputEventBuffer"/> has a single producer. The simulation thread drains it every tick.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Each source holds an action on its own: an action is down while the physical input or any source holds
	/// it, so a controller letting go of a flipper doesn't release it while the keyboard still holds it. A source
	/// is a number from 0 to <see cref="MaxSources"/> - 1 that the caller picks, e.g. one per controller.
	/// </para>
	/// <para>
	/// Like the native input, presses are dropped while the game is paused or not running, and releases always
	/// go through, so nothing stays held from before the pause.
	/// </para>
	/// <para>
	/// The merge with the physical input needs the native input polling (<see cref="NativeInputManager.IsPolling"/>),
	/// which the simulation thread reads. Without it the keyboard goes through the Input System on the main thread
	/// and dispatches its switches on its own, so a source and the keyboard holding the same action don't merge.
	/// </para>
	/// <para><b>Thread:</b> Any thread submits, the simulation thread drains.</para>
	/// </remarks>
	public sealed class ExternalInputQueue
	{
		/// <summary>How many sources can hold actions at once.</summary>
		public const int MaxSources = 32;

		private const int MaxPending = 1024;

		internal readonly struct Event
		{
			/// <summary>The action, or -1 to release everything the source holds.</summary>
			public readonly int Action;
			public readonly int Source;
			public readonly bool Pressed;

			public Event(int source, int action, bool pressed)
			{
				Source = source;
				Action = action;
				Pressed = pressed;
			}

			public bool ReleasesAll => Action < 0;
		}

		private readonly object _lock = new();
		private readonly Queue<Event> _events = new(64);
		private bool _acceptsPresses;
		private long _dropped;
		private object _reader;
		// Once the queue is full, what comes after it only keeps the last state per source and action: per
		// action, a bit per source that has one, and a bit per source whether it's pressed. Nothing goes into
		// the queue again until that's drained, so nothing newer overtakes it.
		private uint[] _overflowPending = new uint[64];
		private uint[] _overflowPressed = new uint[64];
		private bool _hasOverflow;

		/// <summary>
		/// Presses and releases that were merged away because the queue was full: it then keeps the last state
		/// per source and action, so a quick tap can get lost, but nothing stays held that was let go of.
		/// </summary>
		public long DroppedCount => Interlocked.Read(ref _dropped);

		/// <summary>
		/// Whether presses are taken: while the simulation runs and isn't paused. Set by the simulation thread.
		/// </summary>
		internal bool AcceptsPresses {
			get {
				lock (_lock) {
					return _acceptsPresses;
				}
			}
			set {
				lock (_lock) {
					_acceptsPresses = value;
				}
			}
		}

		/// <summary>
		/// Presses or releases an action for a source.
		/// </summary>
		/// <param name="source">The source, from 0 to <see cref="MaxSources"/> - 1.</param>
		/// <param name="action">The action. <see cref="NativeInputApi.InputAction.PlungerAnalog"/> is an axis and
		/// can't be pressed: use the plunger sensor system's virtual axis for it.</param>
		/// <param name="pressed">True to hold the action, false to let go of it.</param>
		/// <returns>False if the press was dropped because the game is paused or not running. Releases are never dropped.</returns>
		public bool Submit(int source, NativeInputApi.InputAction action, bool pressed)
		{
			if ((uint)source >= MaxSources) {
				throw new ArgumentOutOfRangeException(nameof(source), source, $"Sources go from 0 to {MaxSources - 1}.");
			}
			if (action < 0 || action == NativeInputApi.InputAction.PlungerAnalog) {
				throw new ArgumentOutOfRangeException(nameof(action), action, "Not a button action.");
			}
			lock (_lock) {
				// checked under the lock, so a press can't slip in after the game paused
				if (pressed && !_acceptsPresses) {
					return false;
				}
				return Enqueue(new Event(source, (int)action, pressed));
			}
		}

		/// <summary>
		/// Lets go of everything a source holds, e.g. when a controller disconnects or its gameplay input is
		/// switched off.
		/// </summary>
		public void ReleaseSource(int source)
		{
			if ((uint)source >= MaxSources) {
				throw new ArgumentOutOfRangeException(nameof(source), source, $"Sources go from 0 to {MaxSources - 1}.");
			}
			lock (_lock) {
				Enqueue(new Event(source, -1, false));
			}
		}

		/// <summary>Makes <paramref name="reader"/> the only one that gets events, from the next one on.</summary>
		internal void Attach(object reader)
		{
			lock (_lock) {
				_reader = reader;
			}
		}

		/// <summary>Takes the queue from <paramref name="reader"/>, unless another one has it by now.</summary>
		internal void Detach(object reader)
		{
			lock (_lock) {
				if (_reader == reader) {
					_reader = null;
				}
			}
		}

		/// <summary>
		/// The next event, for the attached reader only: one that was replaced can't take what is submitted for its
		/// successor. What came after the queue was full comes after the queued events, as the last state per source
		/// and action.
		/// </summary>
		internal bool TryDequeue(object reader, out Event evt)
		{
			lock (_lock) {
				if (_reader != reader) {
					evt = default;
					return false;
				}
				if (_events.Count > 0) {
					evt = _events.Dequeue();
					return true;
				}
				if (_hasOverflow) {
					for (var action = 0; action < _overflowPending.Length; action++) {
						var sources = _overflowPending[action];
						if (sources == 0) {
							continue;
						}
						var source = 0;
						while ((sources & (1u << source)) == 0) {
							source++;
						}
						var bit = 1u << source;
						_overflowPending[action] = sources & ~bit;
						evt = new Event(source, action, (_overflowPressed[action] & bit) != 0);
						return true;
					}
					_hasOverflow = false;
				}
				evt = default;
				return false;
			}
		}

		/// <summary>Drops whatever is pending, when a new simulation starts without the old one's holds.</summary>
		internal void Clear()
		{
			lock (_lock) {
				_events.Clear();
				Array.Clear(_overflowPending, 0, _overflowPending.Length);
				Array.Clear(_overflowPressed, 0, _overflowPressed.Length);
				_hasOverflow = false;
			}
		}

		// under the lock
		private bool Enqueue(in Event evt)
		{
			if (!_hasOverflow && _events.Count < MaxPending) {
				_events.Enqueue(evt);
				return true;
			}
			// Full: from here on, the last state per source and action, so a release is never lost and nothing
			// newer runs before what's queued. Letting go of everything covers every action.
			var bit = 1u << evt.Source;
			var first = evt.ReleasesAll ? 0 : evt.Action;
			var last = evt.ReleasesAll ? _overflowPending.Length - 1 : evt.Action;
			if (last >= _overflowPending.Length) {
				Array.Resize(ref _overflowPending, last + 1);
				Array.Resize(ref _overflowPressed, last + 1);
			}
			for (var action = first; action <= last; action++) {
				if (!evt.ReleasesAll && (_overflowPending[action] & bit) != 0) {
					Interlocked.Increment(ref _dropped);
				}
				_overflowPending[action] |= bit;
				_overflowPressed[action] = evt.Pressed ? _overflowPressed[action] | bit : _overflowPressed[action] & ~bit;
			}
			_hasOverflow = true;
			return true;
		}
	}

	/// <summary>
	/// Which sources hold each action, as the simulation thread sees it after draining the
	/// <see cref="ExternalInputQueue"/>.
	/// </summary>
	/// <remarks><b>Thread:</b> Simulation thread only.</remarks>
	internal sealed class ExternalInputHolds
	{
		private readonly uint[] _holds;

		public ExternalInputHolds(int actionCount)
		{
			_holds = new uint[actionCount];
		}

		public int ActionCount => _holds.Length;

		/// <summary>Whether any source holds the action.</summary>
		public bool IsHeld(int action) => (uint)action < (uint)_holds.Length && _holds[action] != 0;

		/// <summary>Sets whether a source holds an action.</summary>
		/// <returns>Whether any source holding it changed.</returns>
		public bool Set(int source, int action, bool pressed)
		{
			if ((uint)action >= (uint)_holds.Length || (uint)source >= ExternalInputQueue.MaxSources) {
				return false;
			}
			var before = _holds[action] != 0;
			var bit = 1u << source;
			_holds[action] = pressed ? _holds[action] | bit : _holds[action] & ~bit;
			return before != (_holds[action] != 0);
		}

		/// <summary>Whether the source holds the action.</summary>
		public bool Holds(int source, int action)
			=> (uint)action < (uint)_holds.Length && (uint)source < ExternalInputQueue.MaxSources && (_holds[action] & (1u << source)) != 0;

		public void Clear() => Array.Clear(_holds, 0, _holds.Length);
	}
}
