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

namespace VisualPinball.Unity.Editor
{
	/// <summary>
	/// One progress update from a package export: a stage-weighted completion fraction in [0,1] and a
	/// short human-readable label. Reported through <c>IProgress&lt;ExportProgress&gt;</c>; the writer
	/// may report from worker threads, so a <c>Progress&lt;T&gt;</c> handler marshals these back to the
	/// main thread for UI.
	/// </summary>
	public readonly struct ExportProgress
	{
		public ExportProgress(float fraction, string message)
		{
			Fraction = fraction;
			Message = message;
		}

		/// <summary>Completion fraction in [0,1], weighted across export stages.</summary>
		public float Fraction { get; }

		/// <summary>Short label for the current stage (e.g. "Loading textures (12/200)…").</summary>
		public string Message { get; }
	}

	internal static class ExportProgressExtensions
	{
		/// <summary>
		/// The progress of an export that is a part of another: its fraction goes from <paramref name="start"/> to
		/// <paramref name="end"/> of the whole, and its messages start with <paramref name="prefix"/>.
		/// </summary>
		public static IProgress<ExportProgress> Within(this IProgress<ExportProgress> progress, float start, float end, string prefix = "")
			=> progress == null ? null : new Part(progress, start, end, prefix);

		// passes a report on at once, where Progress<T> would post it a second time
		private sealed class Part : IProgress<ExportProgress>
		{
			private readonly IProgress<ExportProgress> _whole;
			private readonly float _start, _end;
			private readonly string _prefix;

			public Part(IProgress<ExportProgress> whole, float start, float end, string prefix)
			{
				_whole = whole;
				_start = start;
				_end = end;
				_prefix = prefix;
			}

			public void Report(ExportProgress value)
				=> _whole.Report(new ExportProgress(_start + (_end - _start) * value.Fraction, _prefix + value.Message));
		}
	}
}
