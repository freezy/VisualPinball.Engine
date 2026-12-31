// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
//
// SPDX-License-Identifier: MIT
// Licensed under MIT. See https://opensource.org/license/mit.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace VisualPinball.Plugins
{
	/// <summary>
	/// The type of a <see cref="PluginField"/>: which JSON value it stores, how <see cref="PluginSettingsSchema.Validate"/> checks it, and
	/// which editor the Player shows for it.
	/// </summary>
	/// <remarks>
	/// <see cref="Status"/>, <see cref="Action"/>, <see cref="Preview"/>, <see cref="Info"/> and <see cref="Outputs"/> store nothing: they
	/// are never validated or saved.
	/// </remarks>
	public enum SettingKind
	{
		/// <summary>A JSON <c>true</c> or <c>false</c>, shown as a toggle.</summary>
		Boolean,
		/// <summary>
		/// A JSON integer, shown as a number box or, with <see cref="PluginFieldPresentation.Slider"/>, a slider. Checked against
		/// <see cref="PluginField.Minimum"/> and <see cref="PluginField.Maximum"/>.
		/// </summary>
		Integer,
		/// <summary>
		/// A JSON number (integer or floating point), shown like <see cref="Integer"/> and checked against the same bounds. NaN and
		/// infinity are rejected.
		/// </summary>
		Number,
		/// <summary>A JSON string, shown as a text box.</summary>
		Text,
		/// <summary>A directory path stored as a JSON string, shown as a text box with a folder picker.</summary>
		Folder,
		/// <summary>A file path stored as a JSON string, shown as a text box with a file picker.</summary>
		File,
		/// <summary>
		/// The <see cref="PluginChoice.Id"/> of one item from the catalog named by <see cref="PluginField.Provider"/>, stored as a JSON
		/// string. The Player asks <see cref="IPluginSettingsProvider.DiscoverAsync"/> for the catalog, shows up to five choices as buttons
		/// and more as a dropdown, and refuses to apply a selection that the catalog marks unavailable or, when the catalog is
		/// <see cref="PluginChoiceCatalog.IsComplete"/>, no longer lists.
		/// </summary>
		Choice,
		/// <summary>
		/// A color stored as a JSON string, such as <c>#ff8000</c> as used by the DMD plugin. Only checked to be text; the Player edits it
		/// as text.
		/// </summary>
		Color,
		/// <summary>
		/// A JSON object with numeric <c>x</c>, <c>y</c>, <c>width</c> and <c>height</c>, where width and height are positive. The B2S
		/// plugin uses it for the DMD area on a backglass.
		/// </summary>
		Rectangle,
		/// <summary>
		/// A JSON array. With <see cref="PluginField.Children"/>, each item is a record (JSON object) of those fields, validated like a
		/// <see cref="Composite"/>; without children, the Player edits the items as text. The B2S plugin uses it for its list of
		/// backglass folders.
		/// </summary>
		Collection,
		/// <summary>Read-only text showing the plugin's current runtime status message. Stores nothing.</summary>
		Status,
		/// <summary>
		/// A button that runs <see cref="IPluginSettingsProvider.RunActionAsync"/> with <see cref="PluginField.Provider"/> as the action
		/// name, such as PinUP's "Find installed media libraries". Stores nothing; the action may return values for the draft.
		/// </summary>
		Action,
		/// <summary>A JSON object whose properties are the <see cref="PluginField.Children"/> fields, edited and validated as one record.</summary>
		Composite,
		/// <summary>
		/// A JSON array of window placements, each an object with a unique <c>screen</c> identifier (string or integer) and integer
		/// <c>x</c>, <c>y</c>, <c>width</c> and <c>height</c> in desktop pixels (sizes from 1 to 16384). The Player shows a placement
		/// editor that opens a window per screen; the screen identifiers are checked against the catalog named by
		/// <see cref="PluginField.Provider"/>. PinUP and B2S use it for their output windows.
		/// </summary>
		ScreenLayout,
		/// <summary>
		/// A live preview area. The Player opens it from the plugin's Unity preview provider with <see cref="PluginField.Provider"/> as the
		/// preview name, such as PinUP's pack preview. Stores nothing.
		/// </summary>
		Preview,
		/// <summary>
		/// Read-only information the plugin works out while its settings page is shown, such as which configuration is active or which
		/// devices are connected. The Player asks <see cref="IPluginSettingsInfoProvider.DescribeAsync"/> with
		/// <see cref="PluginField.Provider"/> as the name each time it draws the page, so the block also shows what an action just
		/// changed. Stores nothing. Only for top-level fields, not inside composite or collection records.
		/// </summary>
		Info,
		/// <summary>
		/// The outputs a plugin drives, such as the ports of the boards in a cabinet: the Player shows each board's outputs as a grid,
		/// with what is wired to each and a button that tests it. It asks <see cref="IPluginOutputMapProvider.DescribeOutputsAsync"/>
		/// with <see cref="PluginField.Provider"/> as the name each time it draws the page, and
		/// <see cref="IPluginOutputMapProvider.TestOutputAsync"/> when a test button is pressed. Stores nothing. Only for top-level
		/// fields, not inside composite or collection records.
		/// </summary>
		Outputs
	}

	/// <summary>
	/// One setting a plugin declares: its stored key, its type, how the Player presents it, where it can be configured and when a
	/// change takes effect.
	/// </summary>
	/// <remarks>
	/// Fields are declared once, in the plugin factory's <see cref="IPlayerPluginFactory.Schema"/>. The Player builds the plugin's
	/// settings page from them, the store saves their values under <see cref="Id"/>, and the plugin reads the effective values from
	/// <see cref="PluginGameContext.Settings"/> when a game is prepared. Set the optional properties in an object initializer and do
	/// not change a field after the schema is handed to the host.
	/// <example>
	/// Fields from the B2S plugin: a game-only choice, a folder list, and two integers that share a row and only show for one mode:
	/// <code>
	/// new PluginField("Backglass", "Backglass", SettingKind.Choice) {
	///     Default = "auto", Scope = ConfigurationScope.GameOnly, Provider = "backglasses"
	/// },
	/// new PluginField("Folders", "Backglass folders", SettingKind.Collection) {
	///     Default = new JArray(), FullWidth = true,
	///     Children = new[] { new PluginField("Path", "Folder", SettingKind.Folder) { Default = "" } }
	/// },
	/// new PluginField("FadeOn", "Fade in (ms)", SettingKind.Integer) {
	///     Default = 20, Minimum = 0, Maximum = 1000, Row = "fade", VisibleWhen = "LampResponse", VisibleValue = "smooth"
	/// },
	/// new PluginField("FadeOff", "Fade out (ms)", SettingKind.Integer) {
	///     Default = 40, Minimum = 0, Maximum = 1000, Row = "fade", VisibleWhen = "LampResponse", VisibleValue = "smooth"
	/// },
	/// </code>
	/// </example>
	/// </remarks>
	public sealed class PluginField
	{
		/// <summary>
		/// The key the value is stored under. Unique among a schema's top-level fields, or among the <see cref="Children"/> of one field.
		/// Keep it stable: renaming it loses saved values unless a <see cref="PluginSettingsSchema.Migrations"/> step moves them.
		/// </summary>
		public string Id { get; }
		/// <summary>The name shown next to the editor; for an <see cref="SettingKind.Action"/> field, the button text.</summary>
		public string Label { get; }
		/// <summary>The value type and editor of the field.</summary>
		public SettingKind Kind { get; }
		/// <summary>Help text shown below the editor. Empty (the default) shows none.</summary>
		public string Description { get; set; } = "";
		/// <summary>Places the label above the editor for long values; ordinary fields render inline.</summary>
		/// <remarks>
		/// Collection, composite, screen layout and preview fields always use the full width. Paths are a typical use, such as PinUP's
		/// <c>PUPVideos</c> library folder.
		/// </remarks>
		public bool FullWidth { get; set; }
		/// <summary>
		/// For a <see cref="SettingKind.Text"/> field, also inside a composite or collection, or a collection of text: the Player shows what it holds as dots, for a key or a token that
		/// shouldn't show on a screen or in a screenshot. The value is stored like any other text.
		/// </summary>
		public bool Secret { get; set; }
		/// <summary>
		/// The field only makes sense in front of a desktop monitor, such as a window placement or a file picker that opens a
		/// native dialog. The Player hides it while it presents in VR. Off by default.
		/// </summary>
		public bool DesktopOnly { get; set; }
		/// <summary>The label of the button that adds an item to a <see cref="SettingKind.Collection"/>, such as <c>Add a controller</c>; <c>Add item</c> when empty.</summary>
		public string AddLabel { get; set; } = "";
		/// <summary>Optional previous setting in guided launch setup. Enables changing an earlier choice when setup resumes at this field.</summary>
		public string SetupPrevious { get; set; } = "";
		/// <summary>For an Action field, runs it without another confirmation when a launch check requires it during guided setup.</summary>
		/// <remarks>Defaults to false. Normal settings pages still require pressing the action button. A failed action waits for an explicit retry.</remarks>
		public bool SetupAutoRun { get; set; }
		/// <summary>Consecutive fields with the same non-empty hint share a row. The Player owns their sizing and appearance.</summary>
		/// <remarks>The B2S plugin puts its fade-in and fade-out times on one row with <c>Row = "fade"</c>.</remarks>
		public string Row { get; set; } = "";
		/// <summary>
		/// For a <see cref="SettingKind.Action"/> field, the <see cref="Id"/> of another field in the same group whose row shows the
		/// button, after its editor; the action then gets no row of its own, and its result is shown under that row. Empty (the default)
		/// gives the action its own row. The target must not be an action itself. The button is disabled while the target has nothing
		/// to act on: an empty text, file or folder, an empty list, or a choice without an available item picked; on an
		/// <see cref="SettingKind.Info"/> field, while <see cref="PluginInfo.UnavailableActions"/> names it.
		/// </summary>
		/// <remarks>
		/// An import button belongs next to the file it imports, and a clear button next to what it clears:
		/// <code>
		/// new PluginField("ImportZip", "Config Tool zip", SettingKind.File) { Default = "" },
		/// new PluginField("Import", "Import", SettingKind.Action) { Provider = "import-zip", AttachTo = "ImportZip" },
		/// </code>
		/// </remarks>
		public string AttachTo { get; set; } = "";
		/// <summary>
		/// For an <see cref="SettingKind.Action"/> field: a dialog its button opens instead of running <see cref="Provider"/>, for a
		/// one-time task the page shouldn't show all the time, such as importing a configuration in one of several ways. The user picks
		/// a way, gives what it needs and runs it there. The fields the ways ask for aren't shown on the page. Null for a plain action.
		/// </summary>
		public PluginWizard? Wizard { get; set; }
		/// <summary>
		/// For a <see cref="SettingKind.File"/> field: the kinds of files Browse offers, the first one selected, such as zip files
		/// and then all files. Empty for any file.
		/// </summary>
		public IReadOnlyList<PluginFileFilter> FileFilters { get; set; } = Array.Empty<PluginFileFilter>();
		/// <summary>
		/// The editor style for <see cref="SettingKind.Integer"/> and <see cref="SettingKind.Number"/> fields. Defaults to a number box.
		/// </summary>
		public PluginFieldPresentation Presentation { get; set; }
		/// <summary>
		/// Unit text appended to the value shown by a <see cref="PluginFieldPresentation.Slider"/>, such as <c>%</c>. Empty by default.
		/// Put units of other fields in the <see cref="Label"/>.
		/// </summary>
		public string Unit { get; set; } = "";
		/// <summary>Opt-in appearance on a shared Player page; storage still belongs to this plugin.</summary>
		/// <remarks>Null (the default) shows the field only on the plugin's own page. See <see cref="PluginGlobalSetting"/>.</remarks>
		public PluginGlobalSetting? GlobalSetting { get; set; }
		/// <summary>
		/// Where the field can be set: only globally (the default), only per game, or globally with optional per-game overrides. The store
		/// ignores a value saved in a layer the scope does not allow.
		/// </summary>
		public ConfigurationScope Scope { get; set; } = ConfigurationScope.GlobalOnly;
		/// <summary>
		/// When an applied edit reaches the plugin. Defaults to <see cref="ConfigurationChange.NextGame"/>: the edit is saved and the
		/// plugin sees it in <see cref="PluginGameContext.Settings"/> when the next game is prepared. With
		/// <see cref="ConfigurationChange.Live"/>, when the plugin is running the game the edit applies to, the host first passes the new
		/// values to it through <see cref="IPluginSynchronousReconfiguration"/> or <see cref="IPluginReconfiguration"/> and only saves them
		/// if that succeeds.
		/// </summary>
		public ConfigurationChange Change { get; set; } = ConfigurationChange.NextGame;
		/// <summary>
		/// The value used when nothing is saved, in the JSON shape of <see cref="Kind"/>. Null means no default: the value is absent and
		/// the typed <see cref="PluginSettingsSnapshot"/> accessors return their fallback. Defaults of <see cref="Children"/> fill missing
		/// properties inside composite and collection records.
		/// </summary>
		public JToken? Default { get; set; }
		/// <summary>
		/// Inclusive lower bound for <see cref="SettingKind.Integer"/> and <see cref="SettingKind.Number"/> values, or null for none. Also
		/// the low end of a slider.
		/// </summary>
		public double? Minimum { get; set; }
		/// <summary>
		/// Inclusive upper bound for <see cref="SettingKind.Integer"/> and <see cref="SettingKind.Number"/> values, or null for none. Also
		/// the high end of a slider.
		/// </summary>
		public double? Maximum { get; set; }
		/// <summary>
		/// The name the Player passes to the plugin's providers for this field: the catalog name for
		/// <see cref="IPluginSettingsProvider.DiscoverAsync"/> (<see cref="SettingKind.Choice"/> and <see cref="SettingKind.ScreenLayout"/>;
		/// for <see cref="SettingKind.Text"/>, a suggestion: while the field has no value, the box shows the catalog's first item's
		/// <see cref="PluginChoice.Id"/>, and under it that item's description, or the catalog's empty message without one; an emptied
		/// box removes the value),
		/// the action name for <see cref="IPluginSettingsProvider.RunActionAsync"/> (<see cref="SettingKind.Action"/>), the preview name
		/// (<see cref="SettingKind.Preview"/>), or the information name for <see cref="IPluginSettingsInfoProvider.DescribeAsync"/>
		/// (<see cref="SettingKind.Info"/>). Empty for other kinds. The names are private to the plugin, such as PinUP's
		/// <c>packs</c> and <c>presets</c> catalogs.
		/// </summary>
		public string Provider { get; set; } = "";
		/// <summary>
		/// For <see cref="SettingKind.Choice"/> fields, lets the user pick any number of the catalog's items instead of exactly one. The
		/// Player shows every item as a button that toggles on and off, and the value is a JSON array of <see cref="PluginChoice.Id"/>s,
		/// empty when none is picked. Read it with <see cref="PluginSettingsSnapshot.Strings"/>. Not supported inside composite or
		/// collection records. False by default.
		/// </summary>
		/// <remarks>
		/// The B2S plugin lets the user show the backglass in a window, on the table's backglass, or both:
		/// <code>
		/// new PluginField("Output", "Output", SettingKind.Choice) { Provider = "outputs", Multiple = true, Default = new JArray("native") }
		/// </code>
		/// </remarks>
		public bool Multiple { get; set; }
		/// <summary>
		/// The <see cref="Id"/> of another field that controls whether this one is shown and validated; empty (the default) always shows
		/// it. Inside a composite or collection record it names a sibling in the same record. A hidden field keeps its saved value.
		/// See <see cref="Visible"/>.
		/// </summary>
		public string VisibleWhen { get; set; } = "";
		/// <summary>
		/// The value <see cref="VisibleWhen"/> must hold for this field to show, compared with <see cref="JToken.DeepEquals(JToken, JToken)"/>.
		/// Null (the default) means <c>true</c>, which suits a boolean toggle.
		/// </summary>
		public JToken? VisibleValue { get; set; }
		/// <summary>
		/// The fields of one record, for <see cref="SettingKind.Composite"/> and <see cref="SettingKind.Collection"/> fields. Empty by
		/// default. Inside records the Player uses plain editors (no sliders, screen layouts or previews), and <see cref="Scope"/>,
		/// <see cref="Change"/> and <see cref="GlobalSetting"/> only apply to top-level fields.
		/// </summary>
		public IReadOnlyList<PluginField> Children { get; set; } = Array.Empty<PluginField>();
		/// <summary>
		/// Optional extra check of this field's value. It receives the raw value (null when absent) and returns an error message to show,
		/// or null when the value is valid. When it returns a message, the built-in checks for <see cref="Kind"/> are skipped.
		/// </summary>
		/// <remarks>
		/// It runs during every <see cref="PluginSettingsSchema.Validate"/>, including on the Player's main thread, so keep it fast and
		/// free of side effects. Checks that need other fields or the file system belong in <see cref="IPluginSettingsProvider.Validate"/>.
		/// <example>
		/// <code>
		/// new PluginField("Name", "Name", SettingKind.Text) {
		///     Validate = value =&gt; value?.ToString().Length &gt; 32 ? "Use at most 32 characters." : null
		/// }
		/// </code>
		/// </example>
		/// </remarks>
		public Func<JToken?, string?>? Validate { get; set; }
		/// <summary>Creates a field. Set the optional properties with an object initializer.</summary>
		/// <param name="id">The stable storage key; see <see cref="Id"/>.</param>
		/// <param name="label">The name shown to the user.</param>
		/// <param name="kind">The value type and editor.</param>
		public PluginField(string id, string label, SettingKind kind) { Id = id; Label = label; Kind = kind; }
		/// <summary>
		/// Whether the field is shown and validated under the given values: true when <see cref="VisibleWhen"/> is empty or the controlling
		/// field's value equals <see cref="VisibleValue"/> (or <c>true</c>). A controlling field without a value hides the field.
		/// </summary>
		/// <param name="snapshot">The values to test, normally the effective settings or, inside a record, that record's values.</param>
		/// <summary>
		/// Whether the field holds a setting: false for <see cref="SettingKind.Status"/>, <see cref="SettingKind.Action"/>,
		/// <see cref="SettingKind.Preview"/>, <see cref="SettingKind.Info"/> and <see cref="SettingKind.Outputs"/>, which are never
		/// validated, saved or reset.
		/// </summary>
		public bool StoresValue => Kind != SettingKind.Status && Kind != SettingKind.Action && Kind != SettingKind.Preview && Kind != SettingKind.Info && Kind != SettingKind.Outputs;
		public bool Visible(PluginSettingsSnapshot snapshot) => VisibleWhen.Length == 0 || JToken.DeepEquals(snapshot.Value(VisibleWhen), VisibleValue ?? new JValue(true));
	}

	/// <summary>A titled section of a plugin's settings page that groups related fields.</summary>
	/// <remarks>
	/// Groups only affect presentation; field IDs must be unique across all groups of a schema. The Player hides a group when none of
	/// its fields is visible in the scope being edited, for example a group of global-only fields while a game is selected.
	/// </remarks>
	public sealed class PluginSettingsGroup
	{
		/// <summary>The section heading.</summary>
		public string Title { get; }
		/// <summary>Help text shown below the heading, or empty for none.</summary>
		public string Description { get; }
		/// <summary>The fields in display order.</summary>
		public IReadOnlyList<PluginField> Fields { get; }
		/// <summary>Creates a group.</summary>
		/// <param name="title">The section heading.</param>
		/// <param name="description">Help text below the heading; pass an empty string for none.</param>
		/// <param name="fields">The fields in display order. The array is used as is, not copied.</param>
		public PluginSettingsGroup(string title, string description, params PluginField[] fields) { Title = title; Description = description; Fields = fields; }
	}

	/// <summary>A problem found in a settings value, reported to the user before settings are applied or a game starts.</summary>
	/// <remarks>
	/// Returned by <see cref="PluginSettingsSchema.Validate"/> and <see cref="IPluginSettingsProvider.Validate"/>. When the user applies
	/// settings, issues block saving and are shown as <c>field: message</c>; when the host prepares a game, issues keep the plugin from
	/// starting for that game.
	/// </remarks>
	public readonly struct PluginValidationIssue
	{
		/// <summary>
		/// The <see cref="PluginField.Id"/> of the offending field. Choice checks inside records use a path such as
		/// <c>AnimationSlowdowns[0].Animation</c>.
		/// </summary>
		public string Field { get; }
		/// <summary>A short message for the user that says what to fix.</summary>
		public string Message { get; }
		/// <summary>Creates an issue.</summary>
		/// <param name="field">The ID of the offending field.</param>
		/// <param name="message">The message shown to the user.</param>
		public PluginValidationIssue(string field, string message) { Field = field; Message = message; }
	}

	/// <summary>
	/// The complete description of a plugin's settings: its fields, grouped for the settings page, and the version of their stored
	/// layout.
	/// </summary>
	/// <remarks>
	/// Every plugin factory exposes one schema as <see cref="IPlayerPluginFactory.Schema"/>. The Player builds the plugin's settings
	/// page from it, <see cref="PluginConfigurationStore"/> uses it to resolve defaults and scopes and to upgrade old files, and the host
	/// validates the effective values with it before the plugin starts a game. Build it once, typically in a static method of the
	/// factory, and do not change it afterwards.
	/// <para>
	/// When the stored layout changes (a field is renamed, split or changes its JSON shape), increase <see cref="Version"/> and add a
	/// <see cref="Migrations"/> step from the previous version. Adding a field with a default needs no new version.
	/// </para>
	/// <example>
	/// A small schema, as the PinMAME integration declares it:
	/// <code>
	/// public PluginSettingsSchema Schema { get; } = new PluginSettingsSchema(1,
	///     new PluginSettingsGroup("ROM audio", "Controls PinMAME playback without changing ROM settings.",
	///         new PluginField("Volume", "Volume", SettingKind.Integer) {
	///             Default = 100, Minimum = 0, Maximum = 100, Unit = "%", Change = ConfigurationChange.Live,
	///             Presentation = PluginFieldPresentation.Slider,
	///             GlobalSetting = new PluginGlobalSetting(PluginGlobalSections.VolumeMixer) { Order = 20 }
	///         }));
	/// </code>
	/// </example>
	/// </remarks>
	public sealed class PluginSettingsSchema
	{
		/// <summary>The version of the stored layout, 1 or higher. Saved with every settings file and used to pick migrations.</summary>
		public int Version { get; }
		/// <summary>The groups of the settings page, in display order.</summary>
		public IReadOnlyList<PluginSettingsGroup> Groups { get; }
		/// <summary>Each entry upgrades a detached values tree from its key to the next version.</summary>
		/// <remarks>
		/// The entry for key <c>n</c> turns values saved by version <c>n</c> into values for version <c>n + 1</c>. It may modify and
		/// return the tree it receives, which is a copy, and must not return null. Upgrades happen when settings are read; the upgraded
		/// values are only written back when the user next saves. Empty by default.
		/// <example>
		/// Renaming a field in version 2:
		/// <code>
		/// Migrations = new Dictionary&lt;int, Func&lt;JObject, JObject&gt;&gt; {
		///     [1] = values =&gt; { values["new"] = values["old"]; values.Remove("old"); return values; }
		/// }
		/// </code>
		/// </example>
		/// </remarks>
		public IReadOnlyDictionary<int, Func<JObject, JObject>> Migrations { get; set; } = new Dictionary<int, Func<JObject, JObject>>();
		/// <summary>All top-level fields of all groups, in display order. Children of composite and collection fields are not included.</summary>
		public IEnumerable<PluginField> Fields => Groups.SelectMany(group => group.Fields);
		/// <summary>Creates a schema.</summary>
		/// <param name="version">The version of the stored layout; start at 1.</param>
		/// <param name="groups">The groups of the settings page, in display order. The array is used as is, not copied.</param>
		/// <exception cref="ArgumentOutOfRangeException"><paramref name="version"/> is less than 1.</exception>
		/// <exception cref="ArgumentException">
		/// Two top-level fields share an <see cref="PluginField.Id"/>, a composite or collection record has an
		/// <see cref="SettingKind.Info"/> field or a field with <see cref="PluginField.AttachTo"/> or a <see cref="PluginField.Wizard"/>, or a top-level
		/// <see cref="PluginField.AttachTo"/> is set on a field that is not an action or names no other non-action field of the same
		/// group, or a <see cref="PluginField.Wizard"/> is on a field that is not an action or asks for no text, file or folder field,
		/// or for one not editable everywhere the action is.
		/// </exception>
		public PluginSettingsSchema(int version, params PluginSettingsGroup[] groups)
		{
			if (version < 1) throw new ArgumentOutOfRangeException(nameof(version));
			Version = version;
			Groups = groups;
			var seen = new HashSet<string>(StringComparer.Ordinal);
			foreach (var field in Fields) if (!seen.Add(field.Id)) throw new ArgumentException("Duplicate plugin field " + field.Id + ".");
			foreach (var field in Fields) CheckRecordFields(field.Children);
			foreach (var group in Groups) foreach (var field in group.Fields) {
				if (field.AttachTo.Length == 0) continue;
				if (field.Kind != SettingKind.Action) throw new ArgumentException("Only an action can be attached to another field: " + field.Id + ".");
				if (!group.Fields.Any(target => target.Id == field.AttachTo && target.Kind != SettingKind.Action))
					throw new ArgumentException("Plugin field " + field.Id + " is attached to " + field.AttachTo + ", which is no other field of its group.");
			}
			foreach (var field in Fields) {
				if (field.Wizard == null) continue;
				if (field.Kind != SettingKind.Action) throw new ArgumentException("Only an action can open a wizard: " + field.Id + ".");
				foreach (var choice in field.Wizard.Choices) {
					var asked = Fields.FirstOrDefault(target => target.Id == choice.FieldId);
					if (asked == null || (asked.Kind != SettingKind.Text && asked.Kind != SettingKind.File && asked.Kind != SettingKind.Folder))
						throw new ArgumentException("The wizard of " + field.Id + " asks for " + choice.FieldId + ", which is no text, file or folder field of the schema.");
					// the value goes into the draft of the page the action is on, so it is editable wherever the action is
					if (asked.Scope != ConfigurationScope.GlobalAndGame && asked.Scope != field.Scope)
						throw new ArgumentException("The wizard of " + field.Id + " asks for " + choice.FieldId + ", which is not editable everywhere the action is.");
				}
			}
		}
		// A record's fields are values of the record, each in a row of its own: information has no value to keep there, and an
		// action is not attached to another field.
		private static void CheckRecordFields(IReadOnlyList<PluginField> children)
		{
			foreach (var child in children) {
				if (child.Kind == SettingKind.Info) throw new ArgumentException("Information can only be a top-level field: " + child.Id + ".");
				if (child.Kind == SettingKind.Outputs) throw new ArgumentException("Outputs can only be a top-level field: " + child.Id + ".");
				if (child.AttachTo.Length > 0) throw new ArgumentException("Only a top-level action can be attached to another field: " + child.Id + ".");
				if (child.Wizard != null) throw new ArgumentException("Only a top-level action can open a wizard: " + child.Id + ".");
				CheckRecordFields(child.Children);
			}
		}
		/// <summary>
		/// Brings values saved by an older version up to <see cref="Version"/> by running each <see cref="Migrations"/> step in turn.
		/// </summary>
		/// <remarks>
		/// The input snapshot is not modified. Values from the current version are returned as a copy. Values from a newer version are
		/// returned unchanged with their newer <see cref="PluginSettingsSnapshot.SchemaVersion"/>; the store then refuses to overwrite
		/// them and the host refuses to start the plugin with them.
		/// </remarks>
		/// <param name="snapshot">The saved values and the version they were written with.</param>
		/// <returns>A new snapshot.</returns>
		/// <exception cref="InvalidOperationException">A step needed for the upgrade is missing or returned null.</exception>
		public PluginSettingsSnapshot Upgrade(PluginSettingsSnapshot snapshot)
		{
			var values = (JObject)snapshot.Values.DeepClone();
			for (int version = snapshot.SchemaVersion; version < Version; version++) {
				if (!Migrations.TryGetValue(version, out var migrate)) throw new InvalidOperationException("No configuration migration from version " + version + ".");
				values = migrate(values) ?? throw new InvalidOperationException("Configuration migration returned no values.");
			}
			return new PluginSettingsSnapshot(Math.Max(snapshot.SchemaVersion, Version), values);
		}
		/// <summary>
		/// Returns the default values: every field's <see cref="PluginField.Default"/>, plus a record of child defaults for each
		/// <see cref="SettingKind.Composite"/> field. Fields without a default are absent.
		/// </summary>
		/// <returns>A new snapshot at <see cref="Version"/>.</returns>
		public PluginSettingsSnapshot Defaults()
		{
			var values = new JObject();
			foreach (var field in Fields) if (field.Default != null) values[field.Id] = field.Default.DeepClone();
			FillRecordDefaults(Fields, values);
			return new PluginSettingsSnapshot(Version, values);
		}
		internal static void FillRecordDefaults(IEnumerable<PluginField> fields, JObject values)
		{
			foreach (var field in fields) {
				if (values[field.Id] == null && field.Default != null) values[field.Id] = field.Default.DeepClone();
				if (field.Kind == SettingKind.Composite) {
					if (values[field.Id] == null) values[field.Id] = new JObject();
					if (values[field.Id] is JObject record) FillRecordDefaults(field.Children, record);
				} else if (field.Kind == SettingKind.Collection && field.Children.Count > 0 && values[field.Id] is JArray records) {
					foreach (var item in records.OfType<JObject>()) FillRecordDefaults(field.Children, item);
				}
			}
		}
		/// <summary>
		/// Checks values against the declared fields and returns every problem found.
		/// </summary>
		/// <remarks>
		/// Only visible fields are checked (see <see cref="PluginField.Visible"/>), and <see cref="SettingKind.Status"/>,
		/// <see cref="SettingKind.Action"/>, <see cref="SettingKind.Preview"/> and <see cref="SettingKind.Info"/> fields are skipped. For each field, its
		/// <see cref="PluginField.Validate"/> runs first; if it reports nothing and a value is present, the value is checked against
		/// <see cref="PluginField.Kind"/> and, for numbers, <see cref="PluginField.Minimum"/> and <see cref="PluginField.Maximum"/>. An
		/// absent value is valid. Records of composite and collection fields are checked against their <see cref="PluginField.Children"/>,
		/// and their problems are reported as one issue on the parent field.
		/// <para>
		/// Pass effective values (defaults and layers resolved), as the host does before a game starts and the settings session does on
		/// apply. Plugin-specific checks of choices, files and combinations of fields belong in
		/// <see cref="IPluginSettingsProvider.Validate"/>, which callers run in addition.
		/// </para>
		/// </remarks>
		/// <param name="snapshot">The values to check.</param>
		/// <returns>The issues found; empty when the values are valid.</returns>
		public IReadOnlyList<PluginValidationIssue> Validate(PluginSettingsSnapshot snapshot)
		{
			var issues = new List<PluginValidationIssue>();
			foreach (var field in Fields) {
				if (!field.Visible(snapshot) || !field.StoresValue) continue;
				var value = snapshot.Value(field.Id);
				string? error = field.Validate?.Invoke(value);
				if (error == null && value != null) {
					if (field.Kind == SettingKind.Boolean && value.Type != JTokenType.Boolean) error = "Choose on or off.";
					if (field.Kind == SettingKind.Integer && value.Type != JTokenType.Integer) error = "Enter a whole number.";
					if (field.Kind == SettingKind.Number || field.Kind == SettingKind.Integer) {
						if (value.Type != JTokenType.Float && value.Type != JTokenType.Integer) error = "Enter a number.";
						else {
							double number = value.Value<double>();
							if (double.IsNaN(number) || double.IsInfinity(number) || field.Minimum.HasValue && number < field.Minimum || field.Maximum.HasValue && number > field.Maximum)
								error = "Value is outside the supported range.";
						}
					}
					if (field.Kind == SettingKind.Collection && value.Type != JTokenType.Array) error = "Expected a list.";
					if (field.Kind == SettingKind.Composite && !(value is JObject)) error = "Expected a settings record.";
					if (field.Children.Count > 0 && error == null) {
						var nested = new PluginSettingsSchema(Version, new PluginSettingsGroup(field.Label, "", field.Children.ToArray()));
						if (field.Kind == SettingKind.Composite && value is JObject record) {
							var failures = nested.Validate(new PluginSettingsSnapshot(Version, record));
							if (failures.Count > 0) error = string.Join("; ", failures.Select(issue => issue.Field + ": " + issue.Message));
						}
						if (field.Kind == SettingKind.Collection && value is JArray records) foreach (var item in records) {
							if (!(item is JObject row)) { error = "Expected a list of settings records."; break; }
							var failures = nested.Validate(new PluginSettingsSnapshot(Version, row));
							if (failures.Count > 0) { error = string.Join("; ", failures.Select(issue => issue.Field + ": " + issue.Message)); break; }
							}
						}
					if (field.Kind == SettingKind.ScreenLayout) error = ScreenLayoutError(value);
					if ((field.Kind == SettingKind.Text || field.Kind == SettingKind.File || field.Kind == SettingKind.Folder || field.Kind == SettingKind.Choice && !field.Multiple || field.Kind == SettingKind.Color) && value.Type != JTokenType.String) error = "Expected text.";
					if (field.Kind == SettingKind.Choice && field.Multiple && (!(value is JArray picked) || picked.Any(item => item.Type != JTokenType.String))) error = "Expected a list of choices.";
					if (field.Kind == SettingKind.Rectangle) {
						if (!(value is JObject rectangle)) error = "Expected a rectangle.";
						else foreach (string dimension in new[] { "x", "y", "width", "height" }) {
							var coordinate = rectangle[dimension];
							if (coordinate == null || coordinate.Type != JTokenType.Integer && coordinate.Type != JTokenType.Float || !double.IsFinite(coordinate.Value<double>()) || (dimension == "width" || dimension == "height") && coordinate.Value<double>() <= 0) error = "Enter valid coordinates and positive dimensions.";
						}
					}
				}
				if (error != null) issues.Add(new PluginValidationIssue(field.Id, error));
			}
			return issues;
		}
		private static string? ScreenLayoutError(JToken value)
		{
			if (!(value is JArray screens)) return "Expected a screen layout.";
			var ids = new HashSet<string>(StringComparer.Ordinal);
			foreach (var item in screens) {
				if (!(item is JObject screen) || screen["screen"] == null || screen["screen"]!.Type != JTokenType.String && screen["screen"]!.Type != JTokenType.Integer || string.IsNullOrWhiteSpace(screen["screen"]!.ToString()) || !ids.Add(screen["screen"]!.ToString())) return "Each screen needs a unique identifier.";
				foreach (string axis in new[] { "x", "y", "width", "height" }) {
					var number = screen[axis];
					if (number?.Type != JTokenType.Integer || !int.TryParse(number.ToString(), out int coordinate) || (axis == "width" || axis == "height") && (coordinate < 1 || coordinate > 16384)) return "Use integer coordinates and dimensions from 1 to 16384 pixels.";
				}
			}
			return null;
		}
	}

	/// <summary>
	/// A set of settings values keyed by <see cref="PluginField.Id"/>, together with the schema version they follow.
	/// </summary>
	/// <remarks>
	/// Snapshots are what plugins read their configuration from: <see cref="PluginGameContext.Settings"/> holds the effective values for
	/// the game being prepared, and <see cref="IPluginSynchronousReconfiguration"/> and <see cref="IPluginReconfiguration"/> receive
	/// new ones for live changes. The same type also carries a single stored layer, a draft on the settings page, or the values an
	/// action returns. Read values with the typed accessors, which never throw and return the fallback when the value is absent or of
	/// another JSON type.
	/// <para>
	/// A snapshot is a mutable JSON tree and is not thread-safe. Treat snapshots you are handed as read-only and use
	/// <see cref="Copy"/> before changing one.
	/// </para>
	/// <example>
	/// Reading settings in a plugin, with keys from PinUP's schema:
	/// <code>
	/// public override Task PrepareGameAsync(PluginGameContext game, CancellationToken cancellation)
	/// {
	///     string root = game.Settings.String("VideosRoot");
	///     int volume = game.Settings.Integer("Volume", 100);
	///     bool hardware = game.Settings.Boolean("HardwareDecoding", true);
	///     ...
	/// }
	/// </code>
	/// </example>
	/// </remarks>
	public sealed class PluginSettingsSnapshot
	{
		/// <summary>The <see cref="PluginSettingsSchema.Version"/> the values follow.</summary>
		public int SchemaVersion { get; }
		/// <summary>
		/// The values as a JSON object, one property per field ID. This is the live tree, not a copy. Values the current schema does not
		/// know may be present.
		/// </summary>
		public JObject Values { get; }
		/// <summary>Creates a snapshot.</summary>
		/// <param name="schemaVersion">The schema version the values follow.</param>
		/// <param name="values">The values, used as is (not copied); null starts empty.</param>
		public PluginSettingsSnapshot(int schemaVersion, JObject? values = null) { SchemaVersion = schemaVersion; Values = values ?? new JObject(); }
		/// <summary>
		/// Returns the raw value of a field, or null when it is absent. The token is part of <see cref="Values"/>; do not modify it.
		/// </summary>
		/// <param name="id">The field ID.</param>
		public JToken? Value(string id) => Values[id];
		/// <summary>Returns a field's value if it is a JSON string, otherwise <paramref name="fallback"/>.</summary>
		/// <param name="id">The field ID.</param>
		/// <param name="fallback">The value to return when the field is absent or not a string.</param>
		public string String(string id, string fallback = "") => Value(id)?.Type == JTokenType.String ? Value(id)!.Value<string>() ?? fallback : fallback;
		/// <summary>Returns a field's value if it is a JSON boolean, otherwise <paramref name="fallback"/>.</summary>
		/// <param name="id">The field ID.</param>
		/// <param name="fallback">The value to return when the field is absent or not a boolean.</param>
		public bool Boolean(string id, bool fallback = false) => Value(id)?.Type == JTokenType.Boolean ? Value(id)!.Value<bool>() : fallback;
		/// <summary>
		/// Returns the strings of a field whose value is a JSON array, such as the choice IDs of a <see cref="PluginField.Multiple"/>
		/// choice; other items are skipped. Empty when the field is absent or not an array.
		/// </summary>
		/// <param name="id">The field ID.</param>
		public IReadOnlyList<string> Strings(string id) => Value(id) is JArray items
			? items.Where(item => item.Type == JTokenType.String).Select(item => item.Value<string>() ?? "").ToArray()
			: Array.Empty<string>();
		/// <summary>
		/// Returns a field's value if it is a JSON integer that fits in an <see cref="int"/>, otherwise <paramref name="fallback"/>.
		/// Floating-point values are not converted.
		/// </summary>
		/// <param name="id">The field ID.</param>
		/// <param name="fallback">The value to return when the field is absent, not an integer or out of range.</param>
		public int Integer(string id, int fallback = 0) => Value(id)?.Type == JTokenType.Integer && int.TryParse(Value(id)!.ToString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int number) ? number : fallback;
		/// <summary>Returns a field's value if it is a JSON integer or floating-point number, otherwise <paramref name="fallback"/>.</summary>
		/// <param name="id">The field ID.</param>
		/// <param name="fallback">The value to return when the field is absent or not a number.</param>
		public double Number(string id, double fallback = 0) => Value(id)?.Type == JTokenType.Integer || Value(id)?.Type == JTokenType.Float ? Value(id)!.Value<double>() : fallback;
		/// <summary>Returns a deep copy that can be changed without affecting this snapshot.</summary>
		public PluginSettingsSnapshot Copy() => new PluginSettingsSnapshot(SchemaVersion, (JObject)Values.DeepClone());
		/// <summary>
		/// Stores a copy of <paramref name="value"/> for a field, or removes the field when <paramref name="value"/> is null. In a game
		/// layer, removing a field means it inherits the global value; in a global layer, the default.
		/// </summary>
		/// <param name="id">The field ID.</param>
		/// <param name="value">The new value, or null to remove it.</param>
		public void Set(string id, JToken? value) { if (value == null) Values.Remove(id); else Values[id] = value.DeepClone(); }
		/// <summary>
		/// Combines layers into a new snapshot: a copy of <paramref name="defaults"/>, with each top-level value of each layer replacing
		/// the one before it. Values are replaced whole, not merged property by property.
		/// </summary>
		/// <param name="defaults">The base values; its <see cref="SchemaVersion"/> becomes the result's.</param>
		/// <param name="layers">The layers to apply in order, such as the global values and then a game's overrides.</param>
		/// <returns>A new snapshot; the inputs are not modified.</returns>
		public static PluginSettingsSnapshot Merge(PluginSettingsSnapshot defaults, params PluginSettingsSnapshot[] layers)
		{
			var merged = defaults.Copy();
			foreach (var layer in layers) foreach (var value in layer.Values.Properties()) merged.Values[value.Name] = value.Value.DeepClone();
			return merged;
		}
	}

	/// <summary>One item a <see cref="SettingKind.Choice"/> field can select, returned in a <see cref="PluginChoiceCatalog"/>.</summary>
	/// <remarks>
	/// Only the <see cref="Id"/> is saved, so it must stay stable while labels may change. PinUP lists one choice per pack folder, B2S
	/// one per <c>.directb2s</c> file it found, and <see cref="PluginResourceChoices.Displays"/> one per display of the running game.
	/// </remarks>
	public sealed class PluginChoice
	{
		/// <summary>The value stored in the field when this item is selected.</summary>
		public string Id { get; }
		/// <summary>The text shown in the picker. When several choices share a label, the Player appends their IDs.</summary>
		public string Label { get; }
		/// <summary>Optional longer text, shown as a tooltip.</summary>
		public string Description { get; }
		/// <summary>
		/// False for an item that exists but cannot be used now. The Player does not offer unavailable items, and applying settings that
		/// select one fails with <see cref="UnavailableReason"/>.
		/// </summary>
		public bool Available { get; }
		/// <summary>Why the item cannot be used, shown to the user when a saved selection points to it. Empty for available items.</summary>
		public string UnavailableReason { get; }
		/// <summary>Creates a choice.</summary>
		/// <param name="id">The stable value to store.</param>
		/// <param name="label">The text shown in the picker.</param>
		/// <param name="description">Optional tooltip text.</param>
		/// <param name="available">False when the item cannot be selected now.</param>
		/// <param name="unavailableReason">Why it cannot be selected, when <paramref name="available"/> is false.</param>
		public PluginChoice(string id, string label, string description = "", bool available = true, string unavailableReason = "")
		{ Id = id; Label = label; Description = description; Available = available; UnavailableReason = unavailableReason; }
	}

	/// <summary>The table package a game-scoped request is about, for catalogs that look next to it.</summary>
	/// <remarks>
	/// The B2S plugin, for example, looks for a <c>.directb2s</c> file next to the package and named after the table file or its
	/// folder, and compares the title with file names.
	/// </remarks>
	public sealed class PluginPackageReference
	{
		/// <summary>Full path of the table package.</summary>
		public string Path { get; }
		/// <summary>The table's display title, or empty when unknown.</summary>
		public string Title { get; }
		/// <summary>Creates a reference. Null arguments become empty strings.</summary>
		/// <param name="path">Full path of the table package.</param>
		/// <param name="title">The table's display title.</param>
		public PluginPackageReference(string path, string title) { Path = path ?? ""; Title = title ?? ""; }
	}

	/// <summary>
	/// The context passed to an <see cref="IPluginSettingsProvider"/>: which game and table are being configured, the settings to
	/// work with, the platform and the resources that are currently published.
	/// </summary>
	/// <remarks>
	/// The settings session builds a request for every catalog lookup, action and validation; the host builds one to validate a
	/// plugin's settings before a game starts. Providers only read it.
	/// </remarks>
	public sealed class PluginChoiceRequest
	{
		/// <summary>The game being configured, or null when global settings are edited.</summary>
		public GameIdentity? Game { get; }
		/// <summary>The selected table package, when the request concerns one; null for global settings.</summary>
		public PluginPackageReference? Package { get; set; }
		/// <summary>Optional progress sink for a user-requested action. Report from any thread; the caller owns dispatch.</summary>
		public IProgress<PluginActionProgress>? Progress { get; set; }
		/// <summary>
		/// The effective settings to work with, including unsaved edits from the settings page. Use these, not the saved values, so that
		/// catalogs follow what the user just changed (for example PinUP lists the packs of the library folder in the draft).
		/// </summary>
		public PluginSettingsSnapshot Settings { get; }
		/// <summary>The platform ID: <c>windows</c>, <c>macos</c> or <c>linux</c> in the Player.</summary>
		public string Platform { get; }
		/// <summary>
		/// The resources published in the plugin resource registry at the time of the request, such as the displays of a running game.
		/// Filled for catalog lookups and the check made when settings are applied; empty for actions, for validation and when nothing
		/// runs. Never null.
		/// </summary>
		public IReadOnlyList<PluginResourceDescriptor> Resources { get; }
		/// <summary>
		/// A snapshot of what the host publishes to every plugin (<see cref="PluginCapabilities.Snapshot"/>), such as the Player's
		/// output leases, so a settings page can work with the devices before a game ran. Safe to read on any thread. Filled by
		/// the host and by the settings session when the host gave it one; null otherwise.
		/// </summary>
		public PluginCapabilities? Capabilities { get; set; }
		/// <summary>
		/// For an action: the user agreed to the question the action asked before (<see cref="PluginActionResult.Ask"/>), so it goes
		/// ahead. False the first time.
		/// </summary>
		public bool Confirmed { get; set; }
		/// <summary>Creates a request.</summary>
		/// <param name="game">The game being configured, or null for global settings.</param>
		/// <param name="settings">The effective settings to work with.</param>
		/// <param name="platform">The platform ID.</param>
		/// <param name="resources">The currently published resources, or null for none.</param>
		public PluginChoiceRequest(GameIdentity? game, PluginSettingsSnapshot settings, string platform, IReadOnlyList<PluginResourceDescriptor>? resources = null)
		{ Game = game; Settings = settings; Platform = platform; Resources = resources ?? Array.Empty<PluginResourceDescriptor>(); }
	}

	/// <summary>The items a <see cref="SettingKind.Choice"/> or <see cref="SettingKind.ScreenLayout"/> field can select right now.</summary>
	/// <remarks>
	/// Returned by <see cref="IPluginSettingsProvider.DiscoverAsync"/>. The Player fills the picker from it, and the settings session
	/// checks each saved selection against it before applying settings.
	/// </remarks>
	public sealed class PluginChoiceCatalog
	{
		/// <summary>
		/// An opaque string that changes when the list changes. Providers in this codebase join the choice IDs with <c>|</c>. The host does
		/// not interpret it.
		/// </summary>
		public string Revision { get; }
		/// <summary>The items in display order, including unavailable ones.</summary>
		public IReadOnlyList<PluginChoice> Choices { get; }
		/// <summary>Explains how to get choices when none are available; shown instead of an empty selector.</summary>
		public string EmptyMessage { get; set; } = "";
		/// <summary>Optional guidance when selectable items exist, replacing empty-source instructions during launch setup.</summary>
		public string AvailableMessage { get; set; } = "";
		/// <summary>Explains a saved choice absent from an incomplete catalog, if the default offline-source message does not apply.</summary>
		public string MissingSelectionMessage { get; set; } = "";
		/// <summary>Optional HTTPS page where the user can obtain the items this catalog requires.</summary>
		public string SourceUrl { get; set; } = "";
		/// <summary>Label for the optional source-page button.</summary>
		public string SourceLabel { get; set; } = "Open download page";
		/// <summary>False when a runtime-only catalog cannot be inspected while its game is stopped.</summary>
		/// <remarks>
		/// A saved selection missing from an incomplete catalog is kept and not reported as an error. <see cref="PluginResourceChoices.Displays"/>
		/// returns an incomplete catalog when the game's controller is not running, because its displays are unknown then.
		/// </remarks>
		public bool IsComplete { get; }
		/// <summary>Creates a catalog.</summary>
		/// <param name="revision">An opaque string that identifies this version of the list.</param>
		/// <param name="choices">The items in display order.</param>
		/// <param name="isComplete">False when the list may lack items that exist only while the game runs.</param>
		public PluginChoiceCatalog(string revision, IReadOnlyList<PluginChoice> choices, bool isComplete = true) { Revision = revision; Choices = choices; IsComplete = isComplete; }
		/// <summary>Returns the first item with the given ID, or null when the catalog has none.</summary>
		/// <param name="id">The <see cref="PluginChoice.Id"/> to look for.</param>
		public PluginChoice? Find(string id) => Choices.FirstOrDefault(choice => choice.Id == id);
	}

	/// <summary>Progress of a settings action, with a fraction from zero to one and a user-facing message.</summary>
	public readonly struct PluginActionProgress
	{
		public double Fraction { get; }
		public string Message { get; }
		public PluginActionProgress(double fraction, string message) { Fraction = fraction; Message = message; }
	}

	/// <summary>The outcome of a settings action, a reconfiguration or a settings commit.</summary>
	/// <remarks>
	/// Plugins return it from <see cref="IPluginSettingsProvider.RunActionAsync"/>, <see cref="IPluginReconfiguration.ApplyAsync"/> and
	/// <see cref="IPluginSynchronousReconfiguration.Apply"/>. The host and the settings session return it when they save settings.
	/// </remarks>
	public readonly struct PluginActionResult
	{
		/// <summary>Whether the operation succeeded. A failed reconfiguration must leave the plugin as it was.</summary>
		public bool Success { get; }
		/// <summary>A short message for the user, shown on the settings page in both cases.</summary>
		public string Message { get; }
		/// <summary>
		/// For an action: values to put into the settings draft when <see cref="Success"/> is true, or null for none. Only fields
		/// editable in the current scope are taken, and the user still has to apply them. Ignored in other results.
		/// </summary>
		public PluginSettingsSnapshot? Changes { get; }
		/// <summary>
		/// For an action: the question the Player asks before the action does anything, such as whether an import may replace what is
		/// there; null when it ran. The action did nothing. When the user confirms, the Player runs it again with
		/// <see cref="PluginChoiceRequest.Confirmed"/> set; otherwise it shows nothing. Create it with <see cref="Ask"/>.
		/// </summary>
		public PluginConfirmation? Confirmation { get; }
		/// <summary>
		/// For an action: a longer text the Player shows in a dialog, such as a report, besides <see cref="Message"/> under the row;
		/// null for none.
		/// </summary>
		public PluginDetails? Details { get; }
		/// <summary>Creates a result.</summary>
		/// <param name="success">Whether the operation succeeded.</param>
		/// <param name="message">A short message for the user.</param>
		/// <param name="changes">For an action, values to put into the draft; otherwise null.</param>
		public PluginActionResult(bool success, string message, PluginSettingsSnapshot? changes = null) : this(success, message, changes, null, null) { }
		/// <summary>The result of an action that shows a text in a dialog.</summary>
		/// <param name="success">Whether the action succeeded.</param>
		/// <param name="message">A short message for the user, under the row; may be empty.</param>
		/// <param name="details">The text to show in a dialog.</param>
		public static PluginActionResult WithDetails(bool success, string message, PluginDetails details) => new PluginActionResult(success, message, null, null, details);
		private PluginActionResult(bool success, string message, PluginSettingsSnapshot? changes, PluginConfirmation? confirmation, PluginDetails? details)
		{ Success = success; Message = message; Changes = changes; Confirmation = confirmation; Details = details; }
		/// <summary>
		/// The result of an action that needs the user's go first, and did nothing: the Player asks, and runs the action again with
		/// <see cref="PluginChoiceRequest.Confirmed"/> when the user agrees.
		/// </summary>
		/// <param name="confirmation">The question.</param>
		/// <example>
		/// <code>
		/// if (store.Active != null &amp;&amp; !request.Confirmed)
		///     return PluginActionResult.Ask(new PluginConfirmation("Replace your configuration?", "Importing replaces the one imported on 2 December.", "Replace"));
		/// </code>
		/// </example>
		public static PluginActionResult Ask(PluginConfirmation confirmation) => new PluginActionResult(false, "", null, confirmation, null);
	}

	/// <summary>
	/// The dialog of an action field with several ways of doing one thing (<see cref="PluginField.Wizard"/>). It starts with the ways;
	/// Next asks for what the picked one needs, and its button runs it. A question the action asks (<see cref="PluginActionResult.Ask"/>)
	/// shows in the dialog; it closes once the action succeeded, and the result shows in the action's row.
	/// </summary>
	/// <example>
	/// <code>
	/// new PluginField("Import", "Import…", SettingKind.Action) { Wizard = new PluginWizard("Import a configuration", null,
	///     new PluginWizardChoice("By zip file", "The zip you downloaded.", "ImportZip", "import-zip")) },
	/// new PluginField("ImportZip", "Zip file", SettingKind.File) { Default = "" },
	/// </code>
	/// </example>
	public sealed class PluginWizard
	{
		/// <summary>Creates the dialog.</summary>
		/// <param name="title">The dialog's title.</param>
		/// <param name="description">What the dialog is for, under the title; null for none.</param>
		/// <param name="choices">The ways, at least one, in order.</param>
		public PluginWizard(string title, string? description, params PluginWizardChoice[] choices)
		{
			Title = title ?? throw new ArgumentNullException(nameof(title));
			Description = description;
			Choices = choices ?? throw new ArgumentNullException(nameof(choices));
			if (choices.Length == 0) throw new ArgumentException("A wizard needs a choice.", nameof(choices));
		}
		/// <summary>The dialog's title.</summary>
		public string Title { get; }
		/// <summary>What the dialog is for, under the title; null for none.</summary>
		public string? Description { get; }
		/// <summary>The ways, in order.</summary>
		public IReadOnlyList<PluginWizardChoice> Choices { get; }
	}

	/// <summary>A kind of file a <see cref="SettingKind.File"/> field's Browse offers (<see cref="PluginField.FileFilters"/>).</summary>
	public sealed class PluginFileFilter
	{
		/// <summary>Creates a kind of file.</summary>
		/// <param name="name">Its name in the file dialog, such as "Zip files".</param>
		/// <param name="extensions">Its extensions without the dot, such as <c>zip</c>; <c>*</c> for all files.</param>
		public PluginFileFilter(string name, params string[] extensions)
		{
			Name = name ?? throw new ArgumentNullException(nameof(name));
			Extensions = (extensions ?? throw new ArgumentNullException(nameof(extensions))).Select(extension => extension.TrimStart('*', '.')).ToArray();
			if (Extensions.Count == 0) throw new ArgumentException("A file filter needs an extension.", nameof(extensions));
		}
		/// <summary>Its name in the file dialog.</summary>
		public string Name { get; }
		/// <summary>Its extensions without the dot; an empty one for all files.</summary>
		public IReadOnlyList<string> Extensions { get; }
		/// <summary>Whether it takes every file.</summary>
		public bool AllFiles => Extensions.Any(extension => extension.Length == 0);
		/// <summary>Whether it takes the given file.</summary>
		public bool Matches(string path) => AllFiles || Extensions.Any(extension => (path ?? "").EndsWith("." + extension, StringComparison.OrdinalIgnoreCase));
	}

	/// <summary>One way of a <see cref="PluginWizard"/>: the value it asks for, and the action it runs with it.</summary>
	public sealed class PluginWizardChoice
	{
		/// <summary>Creates a way.</summary>
		/// <param name="label">Its name in the list, such as "By zip file".</param>
		/// <param name="description">What it is, under the name, and on its step.</param>
		/// <param name="fieldId">
		/// The top-level <see cref="SettingKind.Text"/>, <see cref="SettingKind.File"/> or <see cref="SettingKind.Folder"/> field it asks
		/// for. The page doesn't show it; the dialog saves it once the action succeeded, so it is there the next time.
		/// </param>
		/// <param name="action">The <see cref="PluginField.Provider"/> of the action it runs with the value.</param>
		/// <param name="runLabel">Its button, such as "Import".</param>
		public PluginWizardChoice(string label, string description, string fieldId, string action, string runLabel = "Import")
		{
			Label = label ?? throw new ArgumentNullException(nameof(label));
			Description = description ?? "";
			FieldId = fieldId ?? throw new ArgumentNullException(nameof(fieldId));
			Action = action ?? throw new ArgumentNullException(nameof(action));
			RunLabel = runLabel ?? "Import";
		}
		/// <summary>Its name in the list.</summary>
		public string Label { get; }
		/// <summary>What it is, under the name, and on its step.</summary>
		public string Description { get; }
		/// <summary>The field it asks for.</summary>
		public string FieldId { get; }
		/// <summary>The provider of the action it runs.</summary>
		public string Action { get; }
		/// <summary>Its button.</summary>
		public string RunLabel { get; }
	}

	/// <summary>The question a settings action asks before it does something that can't be taken back. See <see cref="PluginActionResult.Ask"/>.</summary>
	public sealed class PluginConfirmation
	{
		/// <summary>The question, such as "Replace your configuration?".</summary>
		public string Title { get; }
		/// <summary>What happens, and what is lost, in a sentence or two.</summary>
		public string Message { get; }
		/// <summary>The label of the button that goes ahead, such as "Replace"; the other one cancels.</summary>
		public string ConfirmLabel { get; }
		/// <summary>Creates a question.</summary>
		/// <param name="title">The question.</param>
		/// <param name="message">What happens.</param>
		/// <param name="confirmLabel">The label of the button that goes ahead.</param>
		public PluginConfirmation(string title, string message, string confirmLabel)
		{
			Title = title ?? "";
			Message = message ?? "";
			ConfirmLabel = string.IsNullOrWhiteSpace(confirmLabel) ? "Continue" : confirmLabel;
		}
	}

	/// <summary>A text an action shows in a dialog, such as an import report. See <see cref="PluginActionResult.Details"/>.</summary>
	public sealed class PluginDetails
	{
		/// <summary>The dialog's title, such as "Import report".</summary>
		public string Title { get; }
		/// <summary>The text, in lines; the Player wraps long ones and scrolls.</summary>
		public string Text { get; }
		/// <summary>Creates a text for a dialog.</summary>
		/// <param name="title">The dialog's title.</param>
		/// <param name="text">The text.</param>
		public PluginDetails(string title, string text)
		{
			Title = title ?? "";
			Text = text ?? "";
		}
	}

	/// <summary>
	/// Implemented by plugins whose settings need dynamic content: catalogs for choice fields, buttons that run actions, and checks
	/// that the schema alone cannot express.
	/// </summary>
	/// <remarks>
	/// A factory returns it from <see cref="IPlayerPluginFactory.SettingsProvider"/>, or null when the schema is enough (PinMAME's
	/// factory returns null). The PinUP and B2S factories implement it themselves and return <c>this</c>. Fields name what they need
	/// through <see cref="PluginField.Provider"/>; for example PinUP's <c>Pack</c> field asks for the <c>packs</c> catalog, which lists
	/// the pack folders of the configured library.
	/// <para>
	/// The provider is used while no plugin instance exists, so it must not rely on runtime state other than what the request carries.
	/// Calls can arrive on the main thread or on a worker thread: do not touch Unity objects, and move file system work off the
	/// calling thread, as PinUP does with <c>Task.Run</c>.
	/// </para>
	/// <example>
	/// <code>
	/// public Task&lt;PluginChoiceCatalog&gt; DiscoverAsync(string provider, PluginChoiceRequest request, CancellationToken cancellation)
	///     =&gt; Task.Run(() =&gt; {
	///         var choices = new List&lt;PluginChoice&gt; { new PluginChoice("auto", "Automatic") };
	///         string root = request.Settings.String("Library");
	///         if (provider == "items" &amp;&amp; Directory.Exists(root))
	///             foreach (string name in Directory.EnumerateDirectories(root).Select(Path.GetFileName))
	///                 choices.Add(new PluginChoice(name, name));
	///         return new PluginChoiceCatalog(string.Join("|", choices.Select(choice =&gt; choice.Id)), choices);
	///     }, cancellation);
	///
	/// public Task&lt;PluginActionResult&gt; RunActionAsync(string action, PluginChoiceRequest request, CancellationToken cancellation)
	///     =&gt; Task.FromResult(new PluginActionResult(false, "Unknown action."));
	///
	/// public IReadOnlyList&lt;PluginValidationIssue&gt; Validate(PluginChoiceRequest request)
	///     =&gt; Directory.Exists(request.Settings.String("Library")) ? Array.Empty&lt;PluginValidationIssue&gt;()
	///         : new[] { new PluginValidationIssue("Library", "This folder does not exist.") };
	/// </code>
	/// </example>
	/// </remarks>
	public interface IPluginSettingsProvider
	{
		/// <summary>
		/// Lists the items for a <see cref="SettingKind.Choice"/> or <see cref="SettingKind.ScreenLayout"/> field. Called when the settings
		/// page shows the field, and again when settings are applied to check the saved selections.
		/// </summary>
		/// <param name="provider">The field's <see cref="PluginField.Provider"/>.</param>
		/// <param name="request">The game, table, draft settings and published resources to list items for.</param>
		/// <param name="cancellation">
		/// Cancelled when the page is refreshed or closed or the apply is cancelled; stop work and throw
		/// <see cref="OperationCanceledException"/>.
		/// </param>
		/// <returns>The catalog; mark it incomplete when items may exist that cannot be seen now.</returns>
		Task<PluginChoiceCatalog> DiscoverAsync(string provider, PluginChoiceRequest request, CancellationToken cancellation);
		/// <summary>
		/// Runs the action of a <see cref="SettingKind.Action"/> field when the user presses its button, such as PinUP locating an
		/// installed LibVLC or B2S rescanning its folders.
		/// </summary>
		/// <param name="action">The field's <see cref="PluginField.Provider"/>.</param>
		/// <param name="request">The game, table and draft settings; <see cref="PluginChoiceRequest.Resources"/> is empty.</param>
		/// <param name="cancellation">Cancelled when the page is refreshed or closed.</param>
		/// <returns>
		/// The result to show; on success, <see cref="PluginActionResult.Changes"/> may carry values for the draft, which the user then
		/// applies.
		/// </returns>
		Task<PluginActionResult> RunActionAsync(string action, PluginChoiceRequest request, CancellationToken cancellation);
		/// <summary>
		/// Checks settings beyond what the schema checks, such as folders that must exist or fields that depend on each other. Called
		/// with the effective settings when the user applies them and when the host prepares a game; issues block saving and keep the
		/// plugin from starting that game. In the Player it runs synchronously on the main thread, so keep it fast.
		/// </summary>
		/// <param name="request">The game, table and effective settings to check.</param>
		/// <returns>The issues found; empty when the settings are valid.</returns>
		IReadOnlyList<PluginValidationIssue> Validate(PluginChoiceRequest request);
	}

	/// <summary>How the Player marks a <see cref="PluginInfo"/>.</summary>
	public enum PluginInfoTone
	{
		/// <summary>Plain information.</summary>
		Neutral,
		/// <summary>Everything is in place, such as an active configuration without warnings.</summary>
		Good,
		/// <summary>Works, but needs attention, such as an import with warnings.</summary>
		Warning,
		/// <summary>Does not work until the user acts, such as no configuration at all.</summary>
		Problem
	}

	/// <summary>What an <see cref="SettingKind.Info"/> field shows: a headline, its tone and label/value lines.</summary>
	public sealed class PluginInfo
	{
		/// <summary>The headline, such as the active configuration and when it was imported.</summary>
		public string Summary { get; }
		/// <summary>How the Player marks the headline.</summary>
		public PluginInfoTone Tone { get; }
		/// <summary>The details as label/value pairs, in order; may be empty.</summary>
		public IReadOnlyList<KeyValuePair<string, string>> Lines { get; }
		/// <summary>
		/// The ids of the actions attached to the field (<see cref="PluginField.AttachTo"/>) that have nothing to act on in this
		/// state, such as clearing without a configuration. The Player shows their buttons disabled; other ids are ignored.
		/// </summary>
		public IReadOnlyCollection<string> UnavailableActions { get; }
		/// <summary>
		/// The ids of other top-level fields of the same group that have nothing to offer in this state, such as settings for
		/// controllers the configuration does not have. The Player hides them, with the actions attached to them. The ids of actions
		/// attached to this field hide their buttons, for ones that make no sense in this state at all; other ids are ignored.
		/// </summary>
		public IReadOnlyCollection<string> HiddenFields { get; set; } = Array.Empty<string>();
		/// <summary>
		/// Things the information is about, such as the connected boards, each shown as a card of its own between the headline and the
		/// <see cref="Lines"/>; may be empty.
		/// </summary>
		public IReadOnlyList<PluginInfoCard> Cards { get; set; } = Array.Empty<PluginInfoCard>();
		/// <summary>Creates the information of an <see cref="SettingKind.Info"/> field.</summary>
		/// <param name="summary">The headline.</param>
		/// <param name="tone">How the headline is marked.</param>
		/// <param name="lines">The label/value lines, or null for none.</param>
		/// <param name="unavailableActions">The ids of the attached actions that have nothing to act on, or null for none.</param>
		public PluginInfo(string summary, PluginInfoTone tone = PluginInfoTone.Neutral, IReadOnlyList<KeyValuePair<string, string>>? lines = null, IReadOnlyCollection<string>? unavailableActions = null)
		{
			Summary = summary ?? "";
			Tone = tone;
			Lines = lines ?? Array.Empty<KeyValuePair<string, string>>();
			UnavailableActions = unavailableActions ?? Array.Empty<string>();
		}
	}

	/// <summary>One thing a <see cref="PluginInfo"/> is about, such as a connected board, shown as a card.</summary>
	public sealed class PluginInfoCard
	{
		/// <summary>What it is, such as "Pinscape Pico".</summary>
		public string Title { get; }
		/// <summary>A second line under the title, such as the name the device gives itself; may be empty.</summary>
		public string Subtitle { get; }
		/// <summary>The one fact to see at a glance, shown as a badge, such as "Device 20"; may be empty.</summary>
		public string Badge { get; }
		/// <summary>The details as label/value pairs, in order; may be empty.</summary>
		public IReadOnlyList<KeyValuePair<string, string>> Lines { get; }
		/// <summary>Something the user may have to do about it, shown as a warning, such as a driver to install; may be empty.</summary>
		public string Note { get; }
		/// <summary>
		/// Its state in one line, under the title with a dot in the colour of <see cref="StatusTone"/>, such as whether the plugin uses
		/// the board; may be empty.
		/// </summary>
		public string Status { get; set; } = "";
		/// <summary>How the Player marks the <see cref="Status"/>.</summary>
		public PluginInfoTone StatusTone { get; set; } = PluginInfoTone.Neutral;
		/// <summary>Creates a card.</summary>
		/// <param name="title">What it is.</param>
		/// <param name="subtitle">The line under the title, or null for none.</param>
		/// <param name="badge">The fact to see at a glance, or null for none.</param>
		/// <param name="lines">The label/value lines, or null for none.</param>
		/// <param name="note">What the user may have to do, or null for nothing.</param>
		public PluginInfoCard(string title, string? subtitle = null, string? badge = null, IReadOnlyList<KeyValuePair<string, string>>? lines = null, string? note = null)
		{
			Title = title ?? "";
			Subtitle = subtitle ?? "";
			Badge = badge ?? "";
			Lines = lines ?? Array.Empty<KeyValuePair<string, string>>();
			Note = note ?? "";
		}
	}

	/// <summary>
	/// Implemented, in addition to <see cref="IPluginSettingsProvider"/>, by a settings provider whose schema has
	/// <see cref="SettingKind.Info"/> fields.
	/// </summary>
	/// <remarks>
	/// The same rules as for <see cref="IPluginSettingsProvider"/> apply: no plugin instance may exist, calls can come from any thread,
	/// and file system work belongs off the calling thread. The Player asks again each time it draws the page, after every action
	/// among others, so keep it quick: cache what is slow to find, such as connected devices, and refresh it in an action.
	/// </remarks>
	public interface IPluginSettingsInfoProvider
	{
		/// <summary>Works out what an <see cref="SettingKind.Info"/> field shows.</summary>
		/// <param name="provider">The field's <see cref="PluginField.Provider"/>.</param>
		/// <param name="request">The game, table, draft settings and published resources.</param>
		/// <param name="cancellation">Cancelled when the page is redrawn or closed; stop work and throw <see cref="OperationCanceledException"/>.</param>
		/// <returns>The information to show.</returns>
		Task<PluginInfo> DescribeAsync(string provider, PluginChoiceRequest request, CancellationToken cancellation);
	}

	/// <summary>The colour an output drives of an RGB toy, which takes three outputs in a row.</summary>
	public enum PluginOutputChannel
	{
		/// <summary>An output of its own, such as a solenoid or a single-colour light, or nothing.</summary>
		None,
		Red,
		Green,
		Blue
	}

	/// <summary>One output of a <see cref="PluginOutputBoard"/>, such as a port of a LedWiz.</summary>
	public sealed class PluginOutput
	{
		/// <summary>
		/// What <see cref="IPluginOutputMapProvider.TestOutputAsync"/> gets to test this output, unique in its map. Private to the plugin.
		/// </summary>
		public string Id { get; }
		/// <summary>The output's number on its board, as the board counts them (usually from 1).</summary>
		public int Number { get; }
		/// <summary>
		/// What is wired to it, such as <c>Flipper Left</c>, or empty when nothing is. Of an RGB toy, the first output names the toy
		/// and the other two may leave it empty.
		/// </summary>
		public string Label { get; }
		/// <summary>The colour it drives of an RGB toy, or <see cref="PluginOutputChannel.None"/>.</summary>
		public PluginOutputChannel Channel { get; }
		/// <summary>
		/// A short remark the Player shows with the output, such as that what is wired to it was moved here from another output;
		/// empty for none.
		/// </summary>
		public string Note { get; set; } = "";
		/// <summary>
		/// The <see cref="PluginOutputToy.Id"/> of the toy of its board's <see cref="PluginOutputBoard.Toys"/> it drives, on all
		/// three outputs of an RGB toy; empty for none, or when the board lists no toys.
		/// </summary>
		public string Toy { get; set; } = "";
		/// <summary>
		/// For a game: what makes the output fire in it, as the plugin writes it, such as <c>S28 Blink</c> for while solenoid 28
		/// is on; empty when nothing does, and outside a game. Of an RGB toy, its first output has it.
		/// </summary>
		public string Trigger { get; set; } = "";
		/// <summary>Whether <see cref="Trigger"/> is the user's own for the game instead of the configuration's.</summary>
		public bool TriggerChanged { get; set; }
		/// <summary>For a game: what the configuration says fires it, as <see cref="Trigger"/> has it; empty for nothing.</summary>
		public string ConfiguredTrigger { get; set; } = "";
		/// <summary>
		/// What the toy it drives is, which says what of a <see cref="PluginTriggerRule"/> applies to it: of one output, an RGB toy
		/// (as its <see cref="Channel"/> says), or an LED strip or matrix.
		/// </summary>
		public PluginOutputToyKind ToyKind { get; set; }
		/// <summary>Of an <see cref="PluginOutputToyKind.Area"/> toy: how many lights it has across, or 0 when not known.</summary>
		public int ToyColumns { get; set; }
		/// <summary>Of an <see cref="PluginOutputToyKind.Area"/> toy: how many lights it has down, or 0 when not known.</summary>
		public int ToyRows { get; set; }
		/// <summary>Creates an output.</summary>
		/// <param name="id">What the test gets; see <see cref="Id"/>.</param>
		/// <param name="number">The number on its board.</param>
		/// <param name="label">What is wired to it; null or empty for nothing.</param>
		/// <param name="channel">The colour it drives of an RGB toy.</param>
		public PluginOutput(string id, int number, string label, PluginOutputChannel channel = PluginOutputChannel.None)
		{ Id = id ?? ""; Number = number; Label = label ?? ""; Channel = channel; }
	}

	/// <summary>
	/// A toy an output of a <see cref="PluginOutputBoard"/> can be given through <see cref="IPluginOutputAssigner"/>, such as a
	/// shaker or a flasher the configuration names, whether an output drives it or not.
	/// </summary>
	public sealed class PluginOutputToy
	{
		/// <summary>What <see cref="IPluginOutputAssigner.AssignOutputAsync"/> gets to give an output this toy, unique in its board. Private to the plugin.</summary>
		public string Id { get; }
		/// <summary>Its name, such as <c>Shaker</c>.</summary>
		public string Label { get; }
		/// <summary>Whether it is an RGB toy, which takes three outputs in a row: its red, green and blue.</summary>
		public bool Rgb { get; }
		/// <summary>
		/// Whether the user can make it an RGB toy or a toy of one output, through <see cref="IPluginOutputAssigner.SetToyRgbAsync"/>,
		/// such as a toy the user added; a configuration's toys are as it has them.
		/// </summary>
		public bool RgbChangeable { get; set; }
		/// <summary>Creates a toy.</summary>
		/// <param name="id">What the assignment gets; see <see cref="Id"/>.</param>
		/// <param name="label">Its name.</param>
		/// <param name="rgb">Whether it takes three outputs, red, green and blue.</param>
		public PluginOutputToy(string id, string label, bool rgb = false) { Id = id ?? ""; Label = label ?? ""; Rgb = rgb; }
	}

	/// <summary>
	/// Something of a game that can make an output fire, offered to pick when changing its <see cref="PluginOutput.Trigger"/>,
	/// such as solenoid 28, the shaker.
	/// </summary>
	public sealed class PluginGameOutput
	{
		/// <summary>The trigger as the plugin writes it, such as <c>S28</c>; unique in its map.</summary>
		public string Trigger { get; }
		/// <summary>What the game calls it, such as <c>Shaker</c>; may be empty.</summary>
		public string Label { get; }
		/// <summary>Creates a game output.</summary>
		/// <param name="trigger">The trigger, such as <c>S28</c>.</param>
		/// <param name="label">What the game calls it, or null for nothing.</param>
		public PluginGameOutput(string trigger, string label) { Trigger = trigger ?? ""; Label = label ?? ""; }
		/// <summary>What it is, for the Player to group it.</summary>
		public PluginGameOutputKind Kind { get; set; }
		/// <summary>Whether the configuration fires any toy with it in this game: one the user likely wants.</summary>
		public bool Configured { get; set; }
		/// <summary>Whether the game has it, for one the configuration uses that the game doesn't list; true when not known.</summary>
		public bool Present { get; set; } = true;
		/// <summary>
		/// Whether the game lists it, named or not; false for one only the configuration uses. Where the game lists others of the
		/// same kind, such as its coils, the Player takes one of that kind it doesn't list as missing from the game.
		/// </summary>
		public bool Listed { get; set; } = true;
	}

	/// <summary>A board of a <see cref="PluginOutputMap"/> and its outputs.</summary>
	public sealed class PluginOutputBoard
	{
		/// <summary>The board's name, such as <c>LedWiz 1</c>.</summary>
		public string Title { get; }
		/// <summary>Where it is set up or how it is connected, such as the file that configures it; may be empty.</summary>
		public string Detail { get; }
		/// <summary>The outputs in board order.</summary>
		public IReadOnlyList<PluginOutput> Outputs { get; }
		/// <summary>
		/// The toys its outputs can be given through <see cref="IPluginOutputAssigner"/>, those no output drives included; empty
		/// when what its outputs drive can't be chosen. Each output names its own in <see cref="PluginOutput.Toy"/>.
		/// </summary>
		public IReadOnlyList<PluginOutputToy> Toys { get; set; } = Array.Empty<PluginOutputToy>();
		/// <summary>
		/// Whether an output can be given a toy the board doesn't list yet, by a name the user types, through
		/// <see cref="IPluginOutputAssigner.AddToyAsync"/>; such as a gear motor added to the cabinet that no configuration names.
		/// </summary>
		public bool AcceptsNewToys { get; set; }
		/// <summary>Creates a board.</summary>
		/// <param name="title">The board's name.</param>
		/// <param name="detail">Where it is set up or how it is connected, or null for nothing.</param>
		/// <param name="outputs">The outputs in board order.</param>
		public PluginOutputBoard(string title, string detail, IReadOnlyList<PluginOutput> outputs)
		{ Title = title ?? ""; Detail = detail ?? ""; Outputs = outputs ?? Array.Empty<PluginOutput>(); }
	}

	/// <summary>What an <see cref="SettingKind.Outputs"/> field shows: the boards, and whether their outputs can be tested now.</summary>
	public sealed class PluginOutputMap
	{
		/// <summary>The boards in display order; may be empty.</summary>
		public IReadOnlyList<PluginOutputBoard> Boards { get; }
		/// <summary>Shown instead of the grid when there are no boards, such as how to get a configuration that names them.</summary>
		public string EmptyMessage { get; }
		/// <summary>
		/// Why no output can be tested now, such as a game that holds the boards; empty when they can. The Player shows it above the
		/// grid and turns the test buttons off.
		/// </summary>
		public string TestUnavailableReason { get; }
		/// <summary>
		/// For a game: whether the user can change what makes an output fire in it, through <see cref="IPluginOutputTriggerEditor"/>.
		/// The outputs say what does in <see cref="PluginOutput.Trigger"/>.
		/// </summary>
		public bool TriggersEditable { get; set; }
		/// <summary>
		/// For a game whose <see cref="TriggersEditable"/>: what of the game can make an output fire, such as its solenoids and
		/// lamps by name, for the user to pick from instead of typing a trigger; may be empty.
		/// </summary>
		public IReadOnlyList<PluginGameOutput> GameOutputs { get; set; } = Array.Empty<PluginGameOutput>();
		/// <summary>The colours a <see cref="PluginTriggerRule.Color"/> can name, as the configuration defines them; may be empty.</summary>
		public IReadOnlyList<PluginNamedColor> Colors { get; set; } = Array.Empty<PluginNamedColor>();
		/// <summary>Creates the map of an <see cref="SettingKind.Outputs"/> field.</summary>
		/// <param name="boards">The boards in display order.</param>
		/// <param name="emptyMessage">Shown when there are no boards.</param>
		/// <param name="testUnavailableReason">Why nothing can be tested now, or null when it can.</param>
		/// <exception cref="ArgumentException">
		/// Two outputs have the same <see cref="PluginOutput.Id"/>, so a test could not tell them apart; a toy has an empty
		/// <see cref="PluginOutputToy.Id"/>, or two toys of a board have the same; or an output drives a toy its board doesn't list.
		/// </exception>
		public PluginOutputMap(IReadOnlyList<PluginOutputBoard> boards, string emptyMessage = "", string testUnavailableReason = "")
		{
			Boards = boards ?? Array.Empty<PluginOutputBoard>(); EmptyMessage = emptyMessage ?? ""; TestUnavailableReason = testUnavailableReason ?? "";
			var ids = new HashSet<string>(StringComparer.Ordinal);
			foreach (var board in Boards) {
				var toys = new HashSet<string>(StringComparer.Ordinal);
				foreach (var toy in board.Toys ?? Array.Empty<PluginOutputToy>()) {
					// an empty toy is an output that drives none
					if (toy.Id.Length == 0) throw new ArgumentException($"A toy of {board.Title} has no id.", nameof(boards));
					if (!toys.Add(toy.Id)) throw new ArgumentException($"Toy {toy.Id} of {board.Title} is listed more than once.", nameof(boards));
				}
				foreach (var output in board.Outputs) {
					if (!ids.Add(output.Id)) throw new ArgumentException($"Output {output.Id} is in the map more than once.", nameof(boards));
					if (!string.IsNullOrEmpty(output.Toy) && !toys.Contains(output.Toy))
						throw new ArgumentException($"Output {output.Id} drives toy {output.Toy}, which {board.Title} doesn't list.", nameof(boards));
				}
			}
		}
	}

	/// <summary>
	/// Implemented, in addition to <see cref="IPluginSettingsProvider"/>, by a settings provider whose schema has
	/// <see cref="SettingKind.Outputs"/> fields.
	/// </summary>
	/// <remarks>
	/// The same rules as for <see cref="IPluginSettingsProvider"/> apply: no plugin instance may exist, calls can come from any thread,
	/// and file system or hardware work belongs off the calling thread. The Player runs one test at a time per plugin.
	/// </remarks>
	public interface IPluginOutputMapProvider
	{
		/// <summary>Lists the boards and outputs an <see cref="SettingKind.Outputs"/> field shows.</summary>
		/// <param name="provider">The field's <see cref="PluginField.Provider"/>.</param>
		/// <param name="request">The game, table, draft settings and published resources.</param>
		/// <param name="cancellation">Cancelled when the page is redrawn or closed; stop work and throw <see cref="OperationCanceledException"/>.</param>
		/// <returns>The map to show.</returns>
		Task<PluginOutputMap> DescribeOutputsAsync(string provider, PluginChoiceRequest request, CancellationToken cancellation);
		/// <summary>
		/// Tests one output, such as turning it on for a moment, and says how it went. Returns when the test is over, so the Player can
		/// show the output as tested until then.
		/// </summary>
		/// <param name="provider">The field's <see cref="PluginField.Provider"/>.</param>
		/// <param name="output">The <see cref="PluginOutput.Id"/> of the output.</param>
		/// <param name="request">The game, table and draft settings; <see cref="PluginChoiceRequest.Resources"/> is empty.</param>
		/// <param name="cancellation">Cancelled when the page is closed; leave the output off and throw <see cref="OperationCanceledException"/>.</param>
		/// <returns>The result to show; <see cref="PluginActionResult.Changes"/> is ignored.</returns>
		Task<PluginActionResult> TestOutputAsync(string provider, string output, PluginChoiceRequest request, CancellationToken cancellation);
	}

	/// <summary>
	/// Implemented, in addition to <see cref="IPluginOutputMapProvider"/>, by a provider whose boards list the toys their outputs
	/// can be given (<see cref="PluginOutputBoard.Toys"/>): the user picks what an output drives, such as the shaker on output 14,
	/// or that it drives nothing. This is also how the outputs follow cabling that differs from the configuration, such as a
	/// knocker the configuration puts on output 16 but that is cabled to output 14: giving output 14 the knocker moves what it
	/// drove to output 16.
	/// </summary>
	/// <remarks>
	/// Like a test, an assignment takes effect at once, without the settings page's Apply: the plugin keeps it itself, and the
	/// Player draws the map again afterwards. The same threading rules as for <see cref="IPluginOutputMapProvider"/> apply.
	/// Each call is one change: a call that fails or is cancelled leaves the outputs and the toys as they were, so the user
	/// can try again. The Player waits for a call to finish before it makes the next.
	/// </remarks>
	public interface IPluginOutputAssigner
	{
		/// <summary>
		/// Gives an output a toy of its board, or nothing. What the output drove before moves to where the toy was, so nothing is
		/// lost, or drives nothing when the toy was on no output. An RGB toy takes the output and the next two.
		/// </summary>
		/// <param name="provider">The field's <see cref="PluginField.Provider"/>.</param>
		/// <param name="output">The <see cref="PluginOutput.Id"/> of the output.</param>
		/// <param name="toy">The <see cref="PluginOutputToy.Id"/> of the toy, or null for nothing.</param>
		/// <param name="request">The game, table and draft settings; <see cref="PluginChoiceRequest.Resources"/> is empty.</param>
		/// <param name="cancellation">Cancelled when the page is closed.</param>
		/// <returns>The result to show; <see cref="PluginActionResult.Changes"/> is ignored.</returns>
		Task<PluginActionResult> AssignOutputAsync(string provider, string output, string? toy, PluginChoiceRequest request, CancellationToken cancellation);
		/// <summary>
		/// Gives an output a new toy of the name the user typed, on a board that <see cref="PluginOutputBoard.AcceptsNewToys"/>,
		/// or an RGB toy on it and the next two; what they drove before then drives nothing. The board lists the toy from then on.
		/// </summary>
		/// <param name="provider">The field's <see cref="PluginField.Provider"/>.</param>
		/// <param name="output">The <see cref="PluginOutput.Id"/> of the output.</param>
		/// <param name="name">The toy's name, not empty.</param>
		/// <param name="rgb">Whether it is an RGB toy: its red on the output, its green and blue on the next two.</param>
		/// <param name="request">The game, table and draft settings; <see cref="PluginChoiceRequest.Resources"/> is empty.</param>
		/// <param name="cancellation">Cancelled when the page is closed.</param>
		/// <returns>The result to show; <see cref="PluginActionResult.Changes"/> is ignored.</returns>
		Task<PluginActionResult> AddToyAsync(string provider, string output, string name, bool rgb, PluginChoiceRequest request, CancellationToken cancellation);
		/// <summary>
		/// Makes the toy an output drives, one whose <see cref="PluginOutputToy.RgbChangeable"/>, an RGB toy on the output and the
		/// next two, or a toy of the output alone; the outputs it no longer takes then drive nothing. The plugin refuses when the
		/// next two outputs drive another toy.
		/// </summary>
		/// <param name="provider">The field's <see cref="PluginField.Provider"/>.</param>
		/// <param name="output">The <see cref="PluginOutput.Id"/> of an output that drives the toy, its first for an RGB toy.</param>
		/// <param name="rgb">Whether it is to be an RGB toy.</param>
		/// <param name="request">The game, table and draft settings; <see cref="PluginChoiceRequest.Resources"/> is empty.</param>
		/// <param name="cancellation">Cancelled when the page is closed.</param>
		/// <returns>The result to show; <see cref="PluginActionResult.Changes"/> is ignored.</returns>
		Task<PluginActionResult> SetToyRgbAsync(string provider, string output, bool rgb, PluginChoiceRequest request, CancellationToken cancellation);
	}

	/// <summary>
	/// Implemented, in addition to <see cref="IPluginOutputAssigner"/>, by a provider that can say what an output drives without
	/// moving anything: for a configuration that names the toy on an output wrongly while its cabling is right. What drives the
	/// output and what fires it stay as they are; only the name, and the outputs an RGB toy takes, change.
	/// </summary>
	public interface IPluginOutputDescriber
	{
		/// <summary>
		/// Names the toy an output drives: a toy of one output, or an RGB toy on it and the next two; or no toy. The outputs keep
		/// what drives them.
		/// </summary>
		/// <param name="provider">The field's <see cref="PluginField.Provider"/>.</param>
		/// <param name="output">The <see cref="PluginOutput.Id"/> of the output.</param>
		/// <param name="name">The toy's name, or empty for no toy.</param>
		/// <param name="rgb">Whether it is an RGB toy: its red on the output, its green and blue on the next two.</param>
		/// <param name="request">The game, table and draft settings; <see cref="PluginChoiceRequest.Resources"/> is empty.</param>
		/// <param name="cancellation">Cancelled when the page is closed.</param>
		/// <returns>The result to show; <see cref="PluginActionResult.Changes"/> is ignored.</returns>
		Task<PluginActionResult> DescribeOutputAsync(string provider, string output, string name, bool rgb, PluginChoiceRequest request, CancellationToken cancellation);
	}

	/// <summary>
	/// Implemented, in addition to <see cref="IPluginOutputMapProvider"/>, by a provider whose map lets the user change, for one
	/// game, what makes an output fire (<see cref="PluginOutputMap.TriggersEditable"/>), such as the shaker on a solenoid the
	/// configuration doesn't use for it.
	/// </summary>
	/// <remarks>
	/// Like an assignment, a change takes effect at once, without the settings page's Apply, and only for the game of the request:
	/// the plugin keeps it itself, also when the configuration is imported again. A call that fails or is cancelled changes
	/// nothing. The same threading rules as for <see cref="IPluginOutputMapProvider"/> apply.
	/// </remarks>
	public interface IPluginOutputTriggerEditor
	{
		/// <summary>Sets what makes an output fire in the request's game, or gives it back to the configuration.</summary>
		/// <param name="provider">The field's <see cref="PluginField.Provider"/>.</param>
		/// <param name="output">The <see cref="PluginOutput.Id"/> of the output.</param>
		/// <param name="trigger">
		/// The trigger as the user typed or picked it, such as a <see cref="PluginGameOutput.Trigger"/>; empty for nothing to fire it
		/// in this game; null for what the configuration says.
		/// </param>
		/// <param name="request">The game, table and draft settings; <see cref="PluginChoiceRequest.Resources"/> is empty.</param>
		/// <param name="cancellation">Cancelled when the page is closed.</param>
		/// <returns>The result to show; <see cref="PluginActionResult.Changes"/> is ignored.</returns>
		Task<PluginActionResult> SetTriggerAsync(string provider, string output, string? trigger, PluginChoiceRequest request, CancellationToken cancellation);
	}

	/// <summary>
	/// Implemented, in addition to <see cref="IPluginOutputAssigner"/> or <see cref="IPluginOutputTriggerEditor"/>, by a provider
	/// that can put its outputs back as they were: the Player keeps them as the panel that changes an output opens, and its
	/// Cancel undoes what the user changed there.
	/// </summary>
	/// <remarks>
	/// The same threading rules as for <see cref="IPluginOutputMapProvider"/> apply. The Player waits for a call to finish before it
	/// makes the next.
	/// </remarks>
	public interface IPluginOutputSnapshots
	{
		/// <summary>
		/// Keeps what a field's outputs are now: what they drive, what they and their toys are called and grouped as, and, for a
		/// game, what fires them; whatever <see cref="IPluginOutputAssigner"/>, <see cref="IPluginOutputDescriber"/> and
		/// <see cref="IPluginOutputTriggerEditor"/> change for that field, so Cancel undoes a rename too.
		/// </summary>
		/// <param name="provider">The field's <see cref="PluginField.Provider"/>.</param>
		/// <param name="request">The game, table and draft settings; <see cref="PluginChoiceRequest.Resources"/> is empty.</param>
		/// <param name="cancellation">Cancelled when the page is closed.</param>
		/// <returns>The outputs as they are, in a form only the plugin reads; throws when they can't be read.</returns>
		Task<string> SnapshotOutputsAsync(string provider, PluginChoiceRequest request, CancellationToken cancellation);
		/// <summary>
		/// Puts a field's outputs back as <see cref="SnapshotOutputsAsync"/> kept them. A call that fails or is cancelled changes
		/// nothing.
		/// </summary>
		/// <param name="provider">The field's <see cref="PluginField.Provider"/>.</param>
		/// <param name="snapshot">What <see cref="SnapshotOutputsAsync"/> returned for the same provider.</param>
		/// <param name="request">The game, table and draft settings; <see cref="PluginChoiceRequest.Resources"/> is empty.</param>
		/// <param name="cancellation">Cancelled when the page is closed.</param>
		/// <returns>The result to show; <see cref="PluginActionResult.Changes"/> is ignored.</returns>
		Task<PluginActionResult> RestoreOutputsAsync(string provider, string snapshot, PluginChoiceRequest request, CancellationToken cancellation);
	}

	/// <summary>
	/// Implemented, in addition to <see cref="IPluginOutputMapProvider"/>, by a provider that can test an RGB toy in a colour the
	/// user picks, instead of only turning an output on.
	/// </summary>
	/// <remarks>The same rules as for <see cref="IPluginOutputMapProvider.TestOutputAsync"/> apply: one test at a time per plugin.</remarks>
	public interface IPluginOutputColorTester
	{
		/// <summary>
		/// Lights the RGB toy an output drives in a colour for a moment, and says how it went. Returns when the test is over.
		/// </summary>
		/// <param name="provider">The field's <see cref="PluginField.Provider"/>.</param>
		/// <param name="output">The <see cref="PluginOutput.Id"/> of any of the toy's three outputs.</param>
		/// <param name="red">The red, 0 to 255.</param>
		/// <param name="green">The green, 0 to 255.</param>
		/// <param name="blue">The blue, 0 to 255.</param>
		/// <param name="request">The game, table and draft settings; <see cref="PluginChoiceRequest.Resources"/> is empty.</param>
		/// <param name="cancellation">Cancelled when the page is closed; leave the toy off and throw <see cref="OperationCanceledException"/>.</param>
		/// <returns>The result to show; <see cref="PluginActionResult.Changes"/> is ignored.</returns>
		Task<PluginActionResult> TestOutputColorAsync(string provider, string output, byte red, byte green, byte blue, PluginChoiceRequest request,
			CancellationToken cancellation);
	}
}
