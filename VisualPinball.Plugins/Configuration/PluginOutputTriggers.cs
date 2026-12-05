// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
//
// SPDX-License-Identifier: MIT
// Licensed under MIT. See https://opensource.org/license/mit.

using System;
using System.Collections.Generic;
using System.Linq;

namespace VisualPinball.Plugins
{
	/// <summary>What a toy is, which says what of a <see cref="PluginTriggerRule"/> applies to it.</summary>
	public enum PluginOutputToyKind
	{
		/// <summary>A toy of one output, such as a shaker, a contactor or a single-colour flasher: it has a strength, no colour.</summary>
		Single,
		/// <summary>An RGB toy, which takes three outputs: each trigger lights it in a colour.</summary>
		Rgb,
		/// <summary>An LED strip or matrix: each trigger lights an area of it in a colour, which may move.</summary>
		Area
	}

	/// <summary>What a <see cref="PluginGameOutput"/> is, which the Player groups them by.</summary>
	public enum PluginGameOutputKind
	{
		/// <summary>Something else, such as an event of the table.</summary>
		Other,
		/// <summary>A solenoid or another driven output, such as a motor or a magnet.</summary>
		Coil,
		/// <summary>A lamp or a flasher.</summary>
		Lamp,
		/// <summary>A string of general illumination.</summary>
		Gi,
		/// <summary>A switch.</summary>
		Switch
	}

	/// <summary>How a <see cref="PluginTriggerRule"/> blinks.</summary>
	public enum PluginTriggerBlink
	{
		/// <summary>It doesn't.</summary>
		None,
		/// <summary>For as long as it is on, every <see cref="PluginTriggerRule.BlinkInterval"/>.</summary>
		WhileOn,
		/// <summary><see cref="PluginTriggerRule.BlinkCount"/> times, over <see cref="PluginTriggerRule.Duration"/>.</summary>
		Count
	}

	/// <summary>Where an area that moves goes.</summary>
	public enum PluginTriggerMove
	{
		None,
		Left,
		Right,
		Up,
		Down
	}

	/// <summary>
	/// One trigger of a toy in a game, as <see cref="IPluginOutputTriggerSyntax"/> reads it from a
	/// <see cref="PluginOutput.Trigger"/>: what of the game fires it, and how the toy then turns on. What the Player shows no
	/// control for is kept in <see cref="Kept"/>, as written.
	/// </summary>
	public sealed class PluginTriggerRule
	{
		/// <summary>
		/// What of the game fires it, any of them: <see cref="PluginGameOutput.Trigger"/>s such as <c>S12</c>, or names the
		/// plugin knows. Empty when <see cref="Always"/> or a <see cref="Condition"/> fires it instead.
		/// </summary>
		public List<string> Sources { get; set; } = new List<string>();
		/// <summary>Whether it is on all the time the game runs, instead of fired by <see cref="Sources"/>.</summary>
		public bool Always { get; set; }
		/// <summary>An expression of the game's outputs that fires it while it holds, as written, such as <c>(S1 and not L5)</c>; empty for none.</summary>
		public string Condition { get; set; } = "";
		/// <summary>The colour it lights an RGB toy or an area in, by name or as <c>#RRGGBB</c>; empty for none.</summary>
		public string Color { get; set; } = "";
		/// <summary>For how long it turns the toy on once fired, in milliseconds; 0 for as long as what fires it is on.</summary>
		public int Duration { get; set; }
		/// <summary>How it blinks.</summary>
		public PluginTriggerBlink Blink { get; set; }
		/// <summary>For <see cref="PluginTriggerBlink.WhileOn"/>: the time of one blink, on and off, in milliseconds.</summary>
		public int BlinkInterval { get; set; } = 1000;
		/// <summary>For <see cref="PluginTriggerBlink.Count"/>: how many times it blinks over <see cref="Duration"/>.</summary>
		public int BlinkCount { get; set; }
		/// <summary>How much of a blink it is on, in percent from 1 to 99.</summary>
		public int BlinkOn { get; set; } = 50;
		/// <summary>How long it takes to turn fully on, in milliseconds; 0 at once.</summary>
		public int FadeIn { get; set; }
		/// <summary>How long it takes to turn fully off, in milliseconds; 0 at once.</summary>
		public int FadeOut { get; set; }
		/// <summary>How long it waits after it is fired before it turns on, in milliseconds.</summary>
		public int Delay { get; set; }
		/// <summary>How long it stays on at least, in milliseconds; 0 for the plugin's default.</summary>
		public int MinDuration { get; set; }
		/// <summary>How long it stays on at most, in milliseconds; 0 for no limit.</summary>
		public int MaxDuration { get; set; }
		/// <summary>How much longer it stays on than what fires it, in milliseconds.</summary>
		public int Extend { get; set; }
		/// <summary>For a <see cref="PluginOutputToyKind.Single"/> toy: how strongly it turns on, from 0 to 255.</summary>
		public int Strength { get; set; } = 255;
		/// <summary>Whether it is on while what fires it is off, and off while it is on.</summary>
		public bool Invert { get; set; }
		/// <summary>
		/// Which triggers it draws over: those of a lower layer. Null for its place among the toy's triggers, which the Player
		/// changes by moving it.
		/// </summary>
		public int? Layer { get; set; }
		/// <summary>
		/// Whether it lights an area of an <see cref="PluginOutputToyKind.Area"/> toy, even all of it: such a toy takes only these.
		/// Set by any of the area's values; the Player sets it for a new trigger of such a toy.
		/// </summary>
		public bool Area { get; set; }
		/// <summary>For an <see cref="PluginOutputToyKind.Area"/> toy: the left of the area it lights, in percent of the toy's width.</summary>
		public int AreaLeft { get; set; }
		/// <summary>The top of the area, in percent of the toy's height.</summary>
		public int AreaTop { get; set; }
		/// <summary>The width of the area, in percent.</summary>
		public int AreaWidth { get; set; } = 100;
		/// <summary>The height of the area, in percent.</summary>
		public int AreaHeight { get; set; } = 100;
		/// <summary>Where the area moves while it is on.</summary>
		public PluginTriggerMove Move { get; set; }
		/// <summary>How fast the area moves, in percent of itself per second, from 1 to 100000.</summary>
		public int MoveSpeed { get; set; } = 100;
		/// <summary>What else it says, as written, such as effects the Player has no control for; empty for nothing.</summary>
		public string Kept { get; set; } = "";
		/// <summary>
		/// What the plugin needs to write it again as it was when nothing above changed, such as the text it read it from. Private to
		/// the plugin; the Player copies it with the rest.
		/// </summary>
		public string Original { get; set; } = "";

		/// <summary>Whether it lights an area smaller than the whole toy, or one that moves.</summary>
		public bool HasArea => AreaLeft != 0 || AreaTop != 0 || AreaWidth != 100 || AreaHeight != 100 || Move != PluginTriggerMove.None;

		/// <summary>A copy, to change apart from this one.</summary>
		public PluginTriggerRule Clone()
		{
			var copy = (PluginTriggerRule)MemberwiseClone();
			copy.Sources = new List<string>(Sources);
			return copy;
		}

		/// <summary>
		/// Whether it says the same as another, <see cref="Original"/> aside; names as written, so one only written differently, such
		/// as in other capitals, is not the same.
		/// </summary>
		public bool SameAs(PluginTriggerRule other)
			=> other != null && Sources.SequenceEqual(other.Sources, StringComparer.Ordinal) && Always == other.Always
				&& Condition == other.Condition && string.Equals(Color, other.Color, StringComparison.Ordinal)
				&& Duration == other.Duration && Blink == other.Blink && BlinkInterval == other.BlinkInterval && BlinkCount == other.BlinkCount
				&& BlinkOn == other.BlinkOn && FadeIn == other.FadeIn && FadeOut == other.FadeOut && Delay == other.Delay
				&& MinDuration == other.MinDuration && MaxDuration == other.MaxDuration && Extend == other.Extend && Strength == other.Strength
				&& Invert == other.Invert && Layer == other.Layer && Area == other.Area && AreaLeft == other.AreaLeft && AreaTop == other.AreaTop
				&& AreaWidth == other.AreaWidth && AreaHeight == other.AreaHeight && Move == other.Move && MoveSpeed == other.MoveSpeed
				&& Kept == other.Kept;
	}

	/// <summary>A <see cref="PluginOutput.Trigger"/> as <see cref="IPluginOutputTriggerSyntax.Parse"/> read it.</summary>
	public sealed class PluginTriggerParse
	{
		/// <summary>Its triggers, in order: a later one draws over an earlier one.</summary>
		public IReadOnlyList<PluginTriggerRule> Rules { get; }
		/// <summary>
		/// What of it couldn't be read, such as a part the plugin doesn't know, which the triggers leave out; empty when all of it
		/// was. The Player then offers to edit it as text.
		/// </summary>
		public string Problem { get; }
		/// <summary>Creates what a trigger was read as.</summary>
		/// <param name="rules">Its triggers.</param>
		/// <param name="problem">What couldn't be read, or null.</param>
		public PluginTriggerParse(IReadOnlyList<PluginTriggerRule> rules, string? problem = null)
		{ Rules = rules ?? Array.Empty<PluginTriggerRule>(); Problem = problem ?? ""; }
	}

	/// <summary>A colour a <see cref="PluginTriggerRule"/> can name, as the plugin's configuration defines it.</summary>
	public sealed class PluginNamedColor
	{
		/// <summary>Its name as written in a trigger, such as <c>Dark_orange</c>.</summary>
		public string Name { get; }
		public byte Red { get; }
		public byte Green { get; }
		public byte Blue { get; }
		/// <summary>Creates a named colour.</summary>
		public PluginNamedColor(string name, byte red, byte green, byte blue) { Name = name ?? ""; Red = red; Green = green; Blue = blue; }
	}

	/// <summary>
	/// Implemented, in addition to <see cref="IPluginOutputTriggerEditor"/>, by a provider whose triggers the Player can show as a
	/// list of <see cref="PluginTriggerRule"/>s to edit, instead of as text: it reads a <see cref="PluginOutput.Trigger"/> into
	/// them, and writes them back as the trigger <see cref="IPluginOutputTriggerEditor.SetTriggerAsync"/> takes.
	/// </summary>
	/// <remarks>Both are called on the main thread as the user edits, so they must be quick and touch no files.</remarks>
	public interface IPluginOutputTriggerSyntax
	{
		/// <summary>Reads a trigger into its rules.</summary>
		/// <param name="trigger">A <see cref="PluginOutput.Trigger"/>, or what the user typed; empty for nothing.</param>
		/// <returns>The rules, and what of it couldn't be read.</returns>
		PluginTriggerParse Parse(string trigger);
		/// <summary>
		/// Writes rules as a trigger: those that didn't change as they were read (by their <see cref="PluginTriggerRule.Original"/>),
		/// so what the user didn't touch stays as written.
		/// </summary>
		/// <param name="rules">The rules, in order.</param>
		/// <returns>The trigger; empty for no rules.</returns>
		string Format(IReadOnlyList<PluginTriggerRule> rules);
	}
}
