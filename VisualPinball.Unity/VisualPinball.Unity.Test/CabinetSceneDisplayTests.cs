// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
// https://github.com/freezy/VisualPinball.Engine
//
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using NUnit.Framework;
using UnityEngine;
using VisualPinball.Plugins;
using Object = UnityEngine.Object;

namespace VisualPinball.Unity.Test
{
	/// <summary>
	/// What a game in a headset shows on its cabinet screens: plug-in surfaces published for the scene land on the screens
	/// of the generic backbox a table without its own gets, and a surface only for the desktop never does.
	/// </summary>
	public class CabinetSceneDisplayTests
	{
		private const string Controller = "game";
		private const long Session = 7;

		private GameObject _tableGo;
		private GenericCabinetParts _parts;
		private PluginResourceRegistry _registry;
		private Texture2D _backglass, _dmd;

		[SetUp]
		public void SetUp()
		{
			_tableGo = new GameObject("table");
			_tableGo.SetActive(false);
			var table = _tableGo.AddComponent<TableComponent>();
			var playfieldGo = new GameObject("playfield");
			playfieldGo.transform.SetParent(_tableGo.transform, false);
			var playfield = playfieldGo.AddComponent<PlayfieldComponent>();
			playfield.Left = 0; playfield.Right = 952; playfield.Top = 0; playfield.Bottom = 2162;
			playfield.RenderSlope = 3.6f;
			_parts = GenericCabinet.Prepare(table);
			_registry = new PluginResourceRegistry(exception => Assert.Fail(exception.ToString()));
			_backglass = new Texture2D(4, 4) { name = "test backglass" };
			_dmd = new Texture2D(4, 1) { name = "test dmd" };
		}

		[TearDown]
		public void TearDown()
		{
			_parts?.Destroy();
			Object.DestroyImmediate(_tableGo);
			Object.DestroyImmediate(_backglass);
			Object.DestroyImmediate(_dmd);
		}

		[Test]
		public void PluginBackglassAndDmdShowOnTheGenericBackbox()
		{
			using var backglass = Publish("b2s", SurfaceRoles.Backglass, new Surface(_backglass, CabinetSurfaceConsumers.Scene | CabinetSurfaceConsumers.ManagedDesktop));
			using var dmd = Publish("dmd", SurfaceRoles.Dmd, new Surface(_dmd, CabinetSurfaceConsumers.Scene));
			using var binder = new CabinetScreenBinder(_tableGo, null, _registry, Controller, Session, new[] { "b2s", "dmd" });

			Assert.That(Shown(_parts.BackglassScreen), Is.SameAs(_backglass));
			Assert.That(Shown(_parts.DmdScreen), Is.SameAs(_dmd), "without a gamelogic engine, no engine DMD claims the screen");
			Assert.That(_parts.DmdScreen.HideRoot.activeSelf, Is.True, "the DMD a plug-in provides shows");
		}

		[Test]
		public void ADmdScreenNothingProvidesIsHidden()
		{
			using var backglass = Publish("b2s", SurfaceRoles.Backglass, new Surface(_backglass, CabinetSurfaceConsumers.Scene));
			using var binder = new CabinetScreenBinder(_tableGo, null, _registry, Controller, Session, new[] { "b2s", "dmd" });

			Assert.That(Shown(_parts.BackglassScreen), Is.SameAs(_backglass));
			Assert.That(Shown(_parts.DmdScreen), Is.Null);
			Assert.That(_parts.DmdScreen.HideRoot.activeSelf, Is.False, "without a gamelogic engine or a plug-in DMD, the DMD is hidden");
		}

		[Test]
		public void ASurfacePublishedAgainForTheSceneShows()
		{
			var desktop = Publish("b2s", SurfaceRoles.Backglass, new Surface(_backglass, CabinetSurfaceConsumers.ManagedDesktop));
			using var binder = new CabinetScreenBinder(_tableGo, null, _registry, Controller, Session, new[] { "b2s" });
			Assert.That(Shown(_parts.BackglassScreen), Is.Null);

			// the plug-in takes its desktop surface back and publishes a new one for the scene
			desktop.Dispose();
			using var scene = Publish("b2s", SurfaceRoles.Backglass, new Surface(_backglass, CabinetSurfaceConsumers.Scene), 2);
			Assert.That(Shown(_parts.BackglassScreen), Is.SameAs(_backglass));
		}

		[Test]
		public void SurfaceOnlyForTheDesktopNeverShowsInTheScene()
		{
			var surface = new Surface(_backglass, CabinetSurfaceConsumers.ManagedDesktop);
			using var backglass = Publish("b2s", SurfaceRoles.Backglass, surface);
			using var binder = new CabinetScreenBinder(_tableGo, null, _registry, Controller, Session, new[] { "b2s" });
			Assert.That(Shown(_parts.BackglassScreen), Is.Null);

			// the plug-in publishes it for the scene too, as it does for a game in a headset
			surface.Consumers = CabinetSurfaceConsumers.Scene;
			_registry.NotifyChanged(Controller + "/surface/b2s/" + SurfaceRoles.Backglass);
			Assert.That(Shown(_parts.BackglassScreen), Is.SameAs(_backglass));
		}

		private IDisposable Publish(string plugin, string role, Surface surface, long instance = 1)
			=> _registry.Publish(new PluginResourceDescriptor(Controller + "/surface/" + plugin + "/" + role, plugin, Controller, role, role, ResourceKind.Surface, Session, instance), surface);

		// the texture the binder put on the screen's material slot, or null
		private static Texture Shown(CabinetScreenComponent screen)
		{
			var renderer = screen.TargetRenderer;
			var block = new MaterialPropertyBlock();
			renderer.GetPropertyBlock(block, screen.MaterialIndex);
			var property = CabinetScreenBinder.TextureProperty(renderer.sharedMaterials[screen.MaterialIndex], screen.TextureProperty);
			return block.isEmpty ? null : block.GetTexture(property);
		}

		private sealed class Surface : IUnityTextureResource, ICabinetSurface
		{
			private readonly Texture _texture;
			public Surface(Texture texture, CabinetSurfaceConsumers consumers) { _texture = texture; Consumers = consumers; }
			public ResourceKind Kind => ResourceKind.Surface;
			public int Width => _texture.width;
			public int Height => _texture.height;
			public string Backend => "unity-render-texture";
			public Texture Texture => _texture;
			public CabinetSurfaceConsumers Consumers { get; set; }
			public bool IsReady => true;
#pragma warning disable 67
			public event Action<Texture> Changed;
#pragma warning restore 67
		}
	}
}
