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
using NLog;
using Logger = NLog.Logger;

namespace VisualPinball.Unity
{
	/// <summary>
	/// Lets the host hold a table's gameplay after activation: while held, <see cref="Player"/> doesn't
	/// initialize the game items or start the gamelogic engine, the physics doesn't step and the simulation
	/// thread doesn't start. The table is there and renders, it just doesn't play yet. A VR host uses it to
	/// measure the table and place the user before the game starts.
	/// </summary>
	/// <remarks>
	/// The gate is open unless the host holds it, so a table plays exactly as before. Hold it before the table
	/// is activated (the player's <c>Start</c> passes through it), and call <see cref="Permit"/> when the game
	/// may start. Main thread only.
	/// </remarks>
	public sealed class GameplayStartGate
	{
		private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

		private bool _held;
		private bool _wasHeld;
		private bool _passed;
		private bool _released;
		private bool _openPending;
		private Action _playerStart;

		/// <summary>Whether gameplay may start, or has started.</summary>
		public bool IsOpen => !_held;

		/// <summary>Whether the host held gameplay at some point, so it starts later than the table was activated.</summary>
		public bool WasHeld => _wasHeld;

		/// <summary>Whether the table's gameplay has started, i.e. went through the gate.</summary>
		public bool HasPassed => _passed;

		/// <summary>
		/// Whether the simulation may run: the gate was never held, or it opened and the player started its
		/// gameplay (initialized the game and started the gamelogic engine).
		/// </summary>
		public bool IsReleased => !_wasHeld || _released;

		/// <summary>
		/// Raised on the main thread once a held gate opened and the player started its gameplay: on
		/// <see cref="Permit"/> if the table's <c>Start</c> already ran, or when it runs otherwise. Not raised for
		/// a gate that was never held. A subscriber that throws doesn't keep the others from running.
		/// </summary>
		public event Action Opened;

		/// <summary>
		/// Holds gameplay until <see cref="Permit"/>. Only works before the table's gameplay started, i.e.
		/// before the table is activated.
		/// </summary>
		/// <returns>False if gameplay already started, and nothing is held.</returns>
		public bool Hold()
		{
			if (_passed) {
				Logger.Warn("Gameplay already started, it can't be held anymore.");
				return false;
			}
			_held = true;
			_wasHeld = true;
			return true;
		}

		/// <summary>
		/// Lets gameplay start: the player initializes the game and starts the gamelogic engine, then the
		/// simulation starts. If the table's <c>Start</c> didn't run yet, they start then, as with an open
		/// gate. Does nothing if the gate is open.
		/// </summary>
		public void Permit()
		{
			if (!_held) {
				return;
			}
			_held = false;

			var playerStart = _playerStart;
			if (playerStart == null) {
				// the table's Start didn't run yet, and the simulation waits for it
				_openPending = true;
				return;
			}
			// the player first, so the game is initialized before the simulation thread runs it
			_playerStart = null;
			try {
				playerStart();
			} catch (Exception e) {
				Logger.Error(e, "Starting gameplay failed.");
			}
			Release();
		}

		private void Release()
		{
			_released = true;
			var opened = Opened;
			if (opened == null) {
				return;
			}
			foreach (var listener in opened.GetInvocationList()) {
				try {
					((Action)listener)();
				} catch (Exception e) {
					Logger.Error(e, "A gameplay start listener failed.");
				}
			}
		}

		/// <summary>
		/// Called by the player from <c>Start</c>: runs its gameplay start now if the gate is open, or when it
		/// opens.
		/// </summary>
		internal void Pass(Action startGameplay)
		{
			if (_held) {
				_playerStart = () => {
					_passed = true;
					startGameplay();
				};
				return;
			}
			_passed = true;
			if (!_openPending) {
				startGameplay();
				return;
			}
			_openPending = false;
			try {
				startGameplay();
			} finally {
				Release();
			}
		}

		/// <summary>Drops a pending start, when the player goes away while held.</summary>
		internal void Abandon()
		{
			_playerStart = null;
			_openPending = false;
		}
	}
}
