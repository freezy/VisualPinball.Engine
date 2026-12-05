// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
// SPDX-License-Identifier: MIT

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace VisualPinball.Plugins.Test
{
	[TestFixture]
	public sealed class SetupSettingsTests
	{
		private string _directory = null!;
		[SetUp] public void SetUp() => _directory = Path.Combine(Path.GetTempPath(), "vpe-setup-tests", Guid.NewGuid().ToString("N"));
		[TearDown] public void TearDown() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
		private PluginHost Host(TestFactory factory) => new PluginHost(new[] { factory }, new PluginConfigurationStore(_directory), new OwnerScheduler(), new PluginCapabilities(), new PluginResourceRegistry(), "windows");
		[Test]
		public void RequiredSettingsCanBeSavedOneAtATimeWithoutLosingOtherValues()
		{
			var factory = new TestFactory("setup") { Schema = new PluginSettingsSchema(1, new PluginSettingsGroup("Setup", "",
				new PluginField("first", "First", SettingKind.Text) { Default = "", Validate = value => string.IsNullOrEmpty(value?.ToString()) ? "Choose first" : null },
				new PluginField("second", "Second", SettingKind.Text) { Default = "", Validate = value => string.IsNullOrEmpty(value?.ToString()) ? "Choose second" : null })) };
			var host = Host(factory);
			var save = host.CommitSettingAsync(factory, "first", new JValue("one")); PluginHostTests.Run(host, save);
			Assert.That(save.Result.Success, Is.True, save.Result.Message);
			Assert.That(factory.Schema.Validate(host.Configuration.Effective(factory.Descriptor, factory.Schema)).Count, Is.EqualTo(1));
			save = host.CommitSettingAsync(factory, "second", new JValue("two")); PluginHostTests.Run(host, save);
			Assert.That(save.Result.Success, Is.True); var saved = host.Configuration.Effective(factory.Descriptor, factory.Schema);
			Assert.That(saved.String("first"), Is.EqualTo("one")); Assert.That(factory.Schema.Validate(saved), Is.Empty);
		}
		[Test]
		public void GameSetupWritesOnlyThatGameAndChecksDynamicChoices()
		{
			var provider = new Provider();
			var factory = new TestFactory("setup") { SettingsProvider = provider, Schema = new PluginSettingsSchema(1, new PluginSettingsGroup("Setup", "",
				new PluginField("image", "Image", SettingKind.Choice) { Scope = ConfigurationScope.GameOnly, Provider = "images", Default = "" })) };
			var host = Host(factory); var game = new GameIdentity("test", "game"); var package = new PluginPackageReference("selected.vpe", "Selected");
			var save = host.CommitSettingAsync(factory, "image", new JValue("gone"), game, package); PluginHostTests.Run(host, save);
			Assert.That(save.Result.Success, Is.False); Assert.That(provider.Package, Is.SameAs(package));
			save = host.CommitSettingAsync(factory, "image", new JValue("available"), game, package); PluginHostTests.Run(host, save);
			Assert.That(save.Result.Success, Is.True); Assert.That(host.Configuration.Effective(factory.Descriptor, factory.Schema, game).String("image"), Is.EqualTo("available"));
			Assert.That(host.Configuration.Read(factory.Descriptor, factory.Schema).Values, Is.Empty);
			Assert.Throws<ArgumentException>(() => host.CommitSettingAsync(factory, "image", new JValue("available")));
		}
		[Test]
		public void ActionProgressReachesTheCallerWithoutSavingDrafts()
		{
			var provider = new Provider(); var factory = new TestFactory("setup") { SettingsProvider = provider };
			var host = Host(factory); using var session = new PluginSettingsSession(factory, host.Configuration, "windows");
			var progress = new ProgressSink(); var run = session.RunActionAsync("prepare", default, progress); PluginHostTests.Run(host, run);
			Assert.That(run.Result.Success, Is.True); Assert.That(progress.Last.Fraction, Is.EqualTo(.5)); Assert.That(progress.Last.Message, Is.EqualTo("Preparing files"));
			Assert.That(Directory.Exists(_directory), Is.False);
		}
		[Test]
		public void AttachedActionsMustNameAnotherFieldOfTheirGroup()
		{
			PluginSettingsSchema Schema(PluginField attached) => new PluginSettingsSchema(1,
				new PluginSettingsGroup("Import", "", new PluginField("zip", "Zip", SettingKind.File) { Default = "" }, attached),
				new PluginSettingsGroup("Other", "", new PluginField("folder", "Folder", SettingKind.Folder) { Default = "" }));
			Assert.DoesNotThrow(() => Schema(new PluginField("import", "Import", SettingKind.Action) { Provider = "import", AttachTo = "zip" }));
			Assert.Throws<ArgumentException>(() => Schema(new PluginField("import", "Import", SettingKind.Action) { Provider = "import", AttachTo = "folder" }));
			Assert.Throws<ArgumentException>(() => Schema(new PluginField("import", "Import", SettingKind.Action) { Provider = "import", AttachTo = "import" }));
			Assert.Throws<ArgumentException>(() => Schema(new PluginField("name", "Name", SettingKind.Text) { Default = "", AttachTo = "zip" }));
		}
		[Test]
		public void AWizardAsksForTextFileOrFolderFieldsOfTheSchema()
		{
			PluginSettingsSchema Schema(PluginField opener) => new PluginSettingsSchema(1,
				new PluginSettingsGroup("Import", "", opener, new PluginField("zip", "Zip", SettingKind.File) { Default = "" }),
				new PluginSettingsGroup("Other", "", new PluginField("key", "Key", SettingKind.Text) { Default = "", Secret = true },
					new PluginField("on", "On", SettingKind.Boolean) { Default = false }));
			PluginField Opener(PluginWizardChoice choice) => new PluginField("import", "Import", SettingKind.Action) { Wizard = new PluginWizard("Import", null, choice) };
			Assert.DoesNotThrow(() => Schema(Opener(new PluginWizardChoice("By zip", "", "zip", "import-zip"))));
			Assert.DoesNotThrow(() => Schema(Opener(new PluginWizardChoice("By key", "", "key", "download"))), "any group");
			Assert.Throws<ArgumentException>(() => Schema(Opener(new PluginWizardChoice("By nothing", "", "missing", "import"))));
			Assert.Throws<ArgumentException>(() => Schema(Opener(new PluginWizardChoice("By toggle", "", "on", "import"))));
			Assert.Throws<ArgumentException>(() => Schema(new PluginField("import", "Import", SettingKind.Text) { Default = "",
				Wizard = new PluginWizard("Import", null, new PluginWizardChoice("By zip", "", "zip", "import-zip")) }), "only an action opens one");
			Assert.Throws<ArgumentException>(() => new PluginWizard("Import", null));
			// a record's fields are values of the record: none opens a wizard
			Assert.That(Assert.Throws<ArgumentException>(() => new PluginSettingsSchema(1, new PluginSettingsGroup("Import", "", new PluginField("zip", "Zip", SettingKind.File) { Default = "" },
				new PluginField("sources", "Sources", SettingKind.Composite) { Children = new[] { Opener(new PluginWizardChoice("By zip", "", "zip", "import-zip")) } }))).Message,
				Does.Contain("top-level action can open a wizard"));
			// the field is set wherever the action runs: a game's page can't take a global-only one
			Assert.Throws<ArgumentException>(() => Schema(new PluginField("import", "Import", SettingKind.Action) { Scope = ConfigurationScope.GlobalAndGame,
				Wizard = new PluginWizard("Import", null, new PluginWizardChoice("By zip", "", "zip", "import-zip")) }));
		}
		[Test]
		public void FileFiltersTakeExtensionsWithOrWithoutTheirPattern()
		{
			var zip = new PluginFileFilter("Zip files", "*.zip", ".7z");
			Assert.That(zip.Extensions, Is.EqualTo(new[] { "zip", "7z" }));
			Assert.That((zip.Matches("a.ZIP"), zip.Matches("a.7z"), zip.Matches("zip"), zip.AllFiles), Is.EqualTo((true, true, false, false)));
			var all = new PluginFileFilter("All files", "*");
			Assert.That((all.AllFiles, all.Matches("Cabinet.xml")), Is.EqualTo((true, true)));
			Assert.Throws<ArgumentException>(() => new PluginFileFilter("None"));
		}
		[Test]
		public void SavedTakesTheDraftValueAsTheStoredOne()
		{
			var factory = new TestFactory("setup") { SettingsProvider = new Provider(), Schema = new PluginSettingsSchema(1, new PluginSettingsGroup("Setup", "",
				new PluginField("zip", "Zip", SettingKind.File) { Default = "" }, new PluginField("name", "Name", SettingKind.Text) { Default = "" })) };
			var host = Host(factory); using var session = new PluginSettingsSession(factory, host.Configuration, "windows");
			session.Set("zip", "a.zip"); session.Set("name", "edited");
			session.Saved("zip", "a.zip");
			Assert.That(session.HasEdits("zip"), Is.False); Assert.That(session.Draft.String("zip"), Is.EqualTo("a.zip"));
			Assert.That(session.HasEdits("name"), Is.True, "the other edits stay pending");
			session.Set("zip", "b.zip");
			session.Saved("zip", "a.zip");
			Assert.That(session.HasEdits("zip"), Is.True, "an edit made while the value was saved stays pending");
		}
		[Test]
		public void InfoFieldsAreTopLevelOnlyAndResetLeavesThemOut()
		{
			Assert.Throws<ArgumentException>(() => new PluginSettingsSchema(1, new PluginSettingsGroup("Ports", "",
				new PluginField("ports", "Ports", SettingKind.Collection) { Default = new JArray(), Children = new[] { new PluginField("state", "State", SettingKind.Info) } })));
			Assert.Throws<ArgumentException>(() => new PluginSettingsSchema(1, new PluginSettingsGroup("Ports", "",
				new PluginField("ports", "Ports", SettingKind.Collection) { Default = new JArray(), Children = new[] {
					new PluginField("port", "Port", SettingKind.Text) { Default = "" },
					new PluginField("test", "Test", SettingKind.Action) { Provider = "test", AttachTo = "port" } } })));
			var factory = new TestFactory("setup") { SettingsProvider = new Provider(), Schema = new PluginSettingsSchema(1, new PluginSettingsGroup("Setup", "",
				new PluginField("active", "Active", SettingKind.Info) { Provider = "active" },
				new PluginField("name", "Name", SettingKind.Text) { Default = "" })) };
			var host = Host(factory); using var session = new PluginSettingsSession(factory, host.Configuration, "windows");
			session.Reset();
			Assert.That(session.HasEdits("name"), Is.True); Assert.That(session.HasEdits("active"), Is.False);
		}
		[Test]
		public void InfoFieldsComeFromTheProviderAndAreNeverStored()
		{
			var provider = new Provider();
			var factory = new TestFactory("setup") { SettingsProvider = provider, Schema = new PluginSettingsSchema(1, new PluginSettingsGroup("Setup", "",
				new PluginField("active", "Active", SettingKind.Info) { Provider = "active" },
				new PluginField("name", "Name", SettingKind.Text) { Default = "" })) };
			var host = Host(factory); using var session = new PluginSettingsSession(factory, host.Configuration, "windows");
			var info = session.DescribeAsync("active", default); PluginHostTests.Run(host, info);
			Assert.That(info.Result.Summary, Is.EqualTo("active")); Assert.That(info.Result.Tone, Is.EqualTo(PluginInfoTone.Good));
			Assert.That(info.Result.Lines[0].Value, Is.EqualTo("1")); Assert.That(info.Result.UnavailableActions, Is.EqualTo(new[] { "undo" }));
			Assert.That(factory.Schema.Validate(host.Configuration.Effective(factory.Descriptor, factory.Schema)), Is.Empty);
			Assert.Throws<ArgumentException>(() => host.CommitSettingAsync(factory, "active", new JValue("x")));
			var plain = new TestFactory("plain") { SettingsProvider = new PlainProvider() };
			using var plainSession = new PluginSettingsSession(plain, Host(plain).Configuration, "windows");
			var plainInfo = plainSession.DescribeAsync("active", default).Result;
			Assert.That(plainInfo.Summary, Is.Empty); Assert.That(plainInfo.UnavailableActions, Is.Empty);
		}
		[Test]
		public void OutputMapsComeFromTheProviderAndAreNeverStored()
		{
			Assert.Throws<ArgumentException>(() => new PluginSettingsSchema(1, new PluginSettingsGroup("Ports", "",
				new PluginField("ports", "Ports", SettingKind.Collection) { Default = new JArray(), Children = new[] { new PluginField("map", "Map", SettingKind.Outputs) } })));
			var provider = new Provider();
			var factory = new TestFactory("setup") { SettingsProvider = provider, Schema = new PluginSettingsSchema(1, new PluginSettingsGroup("Setup", "",
				new PluginField("outputs", "Outputs", SettingKind.Outputs) { Provider = "ports" },
				new PluginField("name", "Name", SettingKind.Text) { Default = "" })) };
			Assert.That(factory.Schema.Fields.First(field => field.Id == "outputs").StoresValue, Is.False);
			var host = Host(factory); using var session = new PluginSettingsSession(factory, host.Configuration, "windows");
			var map = session.DescribeOutputsAsync("ports", default); PluginHostTests.Run(host, map);
			Assert.That(map.Result.Boards.Single().Title, Is.EqualTo("ports"));
			Assert.That(map.Result.Boards[0].Outputs.Select(output => output.Channel), Is.EqualTo(new[] { PluginOutputChannel.None, PluginOutputChannel.Red }));
			var test = session.TestOutputAsync("ports", "2", default); PluginHostTests.Run(host, test);
			Assert.That(test.Result.Success, Is.True); Assert.That(provider.Tested, Is.EqualTo("ports:2"));
			Assert.That(provider.Leases, Is.Null, "without the host's capabilities, the provider gets none");
			// the host's capabilities reach the provider, as they were when the session got them
			var capabilities = new PluginCapabilities(); var leases = new PluginOutputLeases();
			using (capabilities.Publish("vpe.outputs.v1", leases)) {
				session.Capabilities = capabilities;
				using (capabilities.Publish("vpe.later.v1", new object())) {
					test = session.TestOutputAsync("ports", "1", default); PluginHostTests.Run(host, test);
					Assert.That(provider.Leases, Is.SameAs(leases));
					Assert.That(provider.Later, Is.False, "a snapshot, safe to read on a worker thread");
				}
			}
			var assign = session.AssignOutputAsync("ports", "1", "shaker", default); PluginHostTests.Run(host, assign);
			Assert.That(assign.Result.Success, Is.True); Assert.That(provider.Assigned, Is.EqualTo("ports:1=shaker"));
			assign = session.AssignOutputAsync("ports", "2", null, default); PluginHostTests.Run(host, assign);
			Assert.That(provider.Assigned, Is.EqualTo("ports:2=nothing"));
			var add = session.AddToyAsync("ports", "2", "  Gear motor ", false, default); PluginHostTests.Run(host, add);
			Assert.That(add.Result.Success, Is.True); Assert.That(provider.Added, Is.EqualTo("ports:2+Gear motor"), "without the spaces around it");
			Assert.That(session.AddToyAsync("ports", "2", " ", false, default).Result.Success, Is.False, "a toy needs a name");
			add = session.AddToyAsync("ports", "4", "Flasher", true, default); PluginHostTests.Run(host, add);
			Assert.That(provider.Added, Is.EqualTo("ports:4+Flasher (RGB)"), "an RGB toy");
			var shape = session.SetToyRgbAsync("ports", "4", false, default); PluginHostTests.Run(host, shape);
			Assert.That(provider.Shaped, Is.EqualTo("ports:4 single"), "an RGB toy made one of one output");
			Assert.That(session.CanTestColors, Is.True);
			var colour = session.TestOutputColorAsync("ports", "2", 255, 128, 0, default); PluginHostTests.Run(host, colour);
			Assert.That(provider.Tested, Is.EqualTo("ports:2#FF8000"));
			Assert.That(session.HasEdits("outputs"), Is.False, "an assignment takes effect without the draft");
			var global = session.SetOutputTriggerAsync("ports", "1", "S28", default);
			Assert.That(global.Result.Success, Is.False, "a trigger is for a game"); Assert.That(provider.Triggered, Is.Null);
			using (var gameSession = new PluginSettingsSession(factory, host.Configuration, "windows", new GameIdentity("pinmame", "t2_l8"))) {
				var trigger = gameSession.SetOutputTriggerAsync("ports", "1", "  S28 Blink ", default); PluginHostTests.Run(host, trigger);
				Assert.That(trigger.Result.Success, Is.True); Assert.That(provider.Triggered, Is.EqualTo("ports:1=S28 Blink@t2_l8"), "without the spaces around it, for the game");
				trigger = gameSession.SetOutputTriggerAsync("ports", "1", null, default); PluginHostTests.Run(host, trigger);
				Assert.That(provider.Triggered, Is.EqualTo("ports:1=configuration@t2_l8"));
				trigger = gameSession.SetOutputTriggerAsync("ports", "1", " ", default); PluginHostTests.Run(host, trigger);
				Assert.That(provider.Triggered, Is.EqualTo("ports:1=@t2_l8"), "nothing fires it in this game");
				Assert.That(gameSession.HasEdits("outputs"), Is.False, "a trigger takes effect without the draft");
			}
			Assert.That(session.CanRestoreOutputs, Is.True);
			var snapshot = session.SnapshotOutputsAsync("ports", default); PluginHostTests.Run(host, snapshot);
			Assert.That(snapshot.Result, Is.EqualTo("ports@kept"));
			var restore = session.RestoreOutputsAsync("ports", snapshot.Result!, default); PluginHostTests.Run(host, restore);
			Assert.That(restore.Result.Success, Is.True); Assert.That(provider.Restored, Is.EqualTo("ports<ports@kept"));
			Assert.That(session.HasEdits("outputs"), Is.False, "putting outputs back takes effect without the draft");
			Assert.Throws<ArgumentException>(() => host.CommitSettingAsync(factory, "outputs", new JValue("x")));
			session.Reset(); Assert.That(session.HasEdits("outputs"), Is.False);
			var plain = new TestFactory("plain") { SettingsProvider = new PlainProvider() };
			using var plainSession = new PluginSettingsSession(plain, Host(plain).Configuration, "windows");
			Assert.That(plainSession.DescribeOutputsAsync("ports", default).Result.Boards, Is.Empty);
			Assert.That(plainSession.TestOutputAsync("ports", "1", default).Result.Success, Is.False);
			Assert.That(plainSession.AssignOutputAsync("ports", "1", null, default).Result.Success, Is.False);
			Assert.That(plainSession.AddToyAsync("ports", "1", "Shaker", false, default).Result.Success, Is.False);
			Assert.That(plainSession.SetToyRgbAsync("ports", "1", true, default).Result.Success, Is.False);
			Assert.That(plainSession.CanTestColors, Is.False);
			Assert.That(plainSession.TestOutputColorAsync("ports", "1", 255, 0, 0, default).Result.Success, Is.False);
			using (var plainGame = new PluginSettingsSession(plain, Host(plain).Configuration, "windows", new GameIdentity("pinmame", "t2_l8")))
				Assert.That(plainGame.SetOutputTriggerAsync("ports", "1", "S28", default).Result.Success, Is.False);
			Assert.That(plainSession.CanRestoreOutputs, Is.False);
			Assert.That(plainSession.SnapshotOutputsAsync("ports", default).Result, Is.Null);
			Assert.That(plainSession.RestoreOutputsAsync("ports", "ports@kept", default).Result.Success, Is.False);
			var twice = new PluginOutputBoard("twice", "", new[] { new PluginOutput("1", 1, ""), new PluginOutput("1", 1, "") });
			Assert.Throws<ArgumentException>(() => new PluginOutputMap(new[] { twice }), "a test could not tell the outputs apart");
			var toys = new PluginOutputBoard("toys", "", new[] { new PluginOutput("1", 1, "Shaker") { Toy = "shaker" } }) {
				Toys = new[] { new PluginOutputToy("shaker", "Shaker"), new PluginOutputToy("shaker", "Shaker 2") } };
			Assert.Throws<ArgumentException>(() => new PluginOutputMap(new[] { toys }), "an assignment could not tell the toys apart");
			var empty = new PluginOutputBoard("empty", "", new[] { new PluginOutput("1", 1, "") }) { Toys = new[] { new PluginOutputToy("", "Shaker") } };
			Assert.Throws<ArgumentException>(() => new PluginOutputMap(new[] { empty }), "an empty toy is an output that drives none");
			var unlisted = new PluginOutputBoard("unlisted", "", new[] { new PluginOutput("1", 1, "Shaker") { Toy = "shaker" } });
			Assert.Throws<ArgumentException>(() => new PluginOutputMap(new[] { unlisted }), "an output drives a toy its board doesn't list");
		}
		private sealed class PlainProvider : IPluginSettingsProvider
		{
			public Task<PluginChoiceCatalog> DiscoverAsync(string provider, PluginChoiceRequest request, CancellationToken cancellation)
				=> Task.FromResult(new PluginChoiceCatalog("empty", Array.Empty<PluginChoice>()));
			public IReadOnlyList<PluginValidationIssue> Validate(PluginChoiceRequest request) => Array.Empty<PluginValidationIssue>();
			public Task<PluginActionResult> RunActionAsync(string action, PluginChoiceRequest request, CancellationToken cancellation)
				=> Task.FromResult(new PluginActionResult(false, "No actions"));
		}
		private sealed class ProgressSink : IProgress<PluginActionProgress>
		{ internal PluginActionProgress Last; public void Report(PluginActionProgress value) => Last = value; }
		private sealed class Provider : IPluginSettingsProvider, IPluginSettingsInfoProvider, IPluginOutputMapProvider, IPluginOutputAssigner,
			IPluginOutputTriggerEditor, IPluginOutputSnapshots, IPluginOutputColorTester
		{
			internal string? Restored;
			public Task<string> SnapshotOutputsAsync(string provider, PluginChoiceRequest request, CancellationToken cancellation)
				=> Task.FromResult(provider + "@kept");
			public Task<PluginActionResult> RestoreOutputsAsync(string provider, string snapshot, PluginChoiceRequest request, CancellationToken cancellation)
			{ Restored = provider + "<" + snapshot; return Task.FromResult(new PluginActionResult(true, "Restored")); }
			internal string? Triggered;
			public Task<PluginActionResult> SetTriggerAsync(string provider, string output, string? trigger, PluginChoiceRequest request, CancellationToken cancellation)
			{ Triggered = $"{provider}:{output}={trigger ?? "configuration"}@{request.Game?.Key}"; return Task.FromResult(new PluginActionResult(true, "Set")); }
			internal string? Tested;
			internal string? Assigned;
			internal string? Added;
			public Task<PluginActionResult> AssignOutputAsync(string provider, string output, string? toy, PluginChoiceRequest request, CancellationToken cancellation)
			{ Assigned = $"{provider}:{output}={toy ?? "nothing"}"; return Task.FromResult(new PluginActionResult(true, "Assigned")); }
			public Task<PluginActionResult> AddToyAsync(string provider, string output, string name, bool rgb, PluginChoiceRequest request, CancellationToken cancellation)
			{ Added = $"{provider}:{output}+{name}{(rgb ? " (RGB)" : "")}"; return Task.FromResult(new PluginActionResult(true, "Added")); }
			internal string? Shaped;
			public Task<PluginActionResult> SetToyRgbAsync(string provider, string output, bool rgb, PluginChoiceRequest request, CancellationToken cancellation)
			{ Shaped = $"{provider}:{output} {(rgb ? "RGB" : "single")}"; return Task.FromResult(new PluginActionResult(true, "Shaped")); }
			public Task<PluginActionResult> TestOutputColorAsync(string provider, string output, byte red, byte green, byte blue, PluginChoiceRequest request,
				CancellationToken cancellation)
			{ Tested = $"{provider}:{output}#{red:X2}{green:X2}{blue:X2}"; return Task.FromResult(new PluginActionResult(true, "Lit")); }
			internal PluginOutputLeases? Leases;
			internal bool Later;
			public Task<PluginOutputMap> DescribeOutputsAsync(string provider, PluginChoiceRequest request, CancellationToken cancellation)
				=> Task.FromResult(new PluginOutputMap(new[] { new PluginOutputBoard(provider, "", new[] {
					new PluginOutput("1", 1, "Knocker"), new PluginOutput("2", 2, "Flasher", PluginOutputChannel.Red) }) }));
			public Task<PluginActionResult> TestOutputAsync(string provider, string output, PluginChoiceRequest request, CancellationToken cancellation)
			{
				Tested = provider + ":" + output;
				Leases = request.Capabilities?.Find<PluginOutputLeases>("vpe.outputs.v1");
				Later = request.Capabilities?.Find<object>("vpe.later.v1") != null;
				return Task.FromResult(new PluginActionResult(true, "Pulsed"));
			}
			public Task<PluginInfo> DescribeAsync(string provider, PluginChoiceRequest request, CancellationToken cancellation)
				=> Task.FromResult(new PluginInfo(provider, PluginInfoTone.Good, new[] { new KeyValuePair<string, string>("Count", "1") }, new[] { "undo" }));
			internal PluginPackageReference? Package;
			public Task<PluginChoiceCatalog> DiscoverAsync(string provider, PluginChoiceRequest request, CancellationToken cancellation)
			{ Package = request.Package; return Task.FromResult(new PluginChoiceCatalog("one", new[] { new PluginChoice("available", "Available") })); }
			public IReadOnlyList<PluginValidationIssue> Validate(PluginChoiceRequest request) => Array.Empty<PluginValidationIssue>();
			public Task<PluginActionResult> RunActionAsync(string action, PluginChoiceRequest request, CancellationToken cancellation)
			{ request.Progress?.Report(new PluginActionProgress(.5, "Preparing files")); return Task.FromResult(new PluginActionResult(true, "Ready")); }
		}
	}
}
