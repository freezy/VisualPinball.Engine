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

using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace VisualPinball.Unity.Test
{
	public class LightRestoreTests
	{
		private GameObject _root;
		private Dictionary<string, Transform> _nodes;

		[SetUp]
		public void Setup()
		{
			_root = new GameObject("Room");
			_nodes = new Dictionary<string, Transform>();
		}

		[TearDown]
		public void Teardown()
		{
			Object.DestroyImmediate(_root);
		}

		[Test]
		public void CreatesTheLightANodeLacks()
		{
			var node = Node("area", _root.transform);
			Restore(false, Profile("area", LightType.Rectangle, 0.5f));

			var light = node.GetComponent<Light>();
			Assert.That(light, Is.Not.Null);
			Assert.That(light.type, Is.EqualTo(LightType.Rectangle));
			Assert.That(light.range, Is.EqualTo(0.5f).Within(1e-4f));
			Assert.That(light.enabled, Is.True);
		}

		[Test]
		public void BindsBelowTheOrientationHelpers()
		{
			var node = Node("spot", _root.transform);
			var helper = Helper("spot_Orientation", node);
			var inner = Helper("spot_Orientation_Orientation", helper);
			var light = inner.gameObject.AddComponent<Light>();
			light.type = LightType.Point;

			Restore(false, Profile("spot", LightType.Spot, 0.25f));

			Assert.That(light.type, Is.EqualTo(LightType.Spot));
			Assert.That(light.range, Is.EqualTo(0.25f).Within(1e-4f));
			Assert.That(node.GetComponent<Light>(), Is.Null, "no second light on the node");
		}

		[Test]
		public void SkipsAnAuthoredChildNamedLikeTheHelper()
		{
			var node = Node("spot", _root.transform);
			// the export's helper comes first, an authored child of the same name with a light of its own
			// after it, and the import's helper last
			var exported = Helper("spot_Orientation", node);
			var authored = new GameObject("spot_Orientation").transform;
			authored.SetParent(node, false);
			authored.localPosition = new Vector3(0f, 0.1f, 0f);
			var authoredLight = authored.gameObject.AddComponent<Light>();
			authoredLight.range = 7f;
			var imported = Helper("spot_Orientation_Orientation", exported);
			var light = imported.gameObject.AddComponent<Light>();

			Restore(false, Profile("spot", LightType.Spot, 0.25f));

			Assert.That(light.range, Is.EqualTo(0.25f).Within(1e-4f));
			Assert.That(authoredLight.range, Is.EqualTo(7f));
		}

		[Test]
		public void RoomsBindByNodeIdOnly()
		{
			var light = Node("lamp", _root.transform).gameObject.AddComponent<Light>();
			light.range = 3f;
			var unnamed = Profile(null, LightType.Spot, 0.5f);
			unnamed.Bake = LightBakeModes.Baked;

			Restore(true, unnamed);
			Assert.That(light != null, Is.True, "a room never removes a light by its index");
			Assert.That(light.range, Is.EqualTo(3f));

			Restore(false, unnamed);
			Assert.That(light.range, Is.EqualTo(0.5f).Within(1e-4f), "a table falls back to the index");
		}

		[Test]
		public void NeverTakesAnotherNodesLight()
		{
			var other = Node("other", _root.transform);
			var otherLight = other.gameObject.AddComponent<Light>();
			otherLight.type = LightType.Point;
			otherLight.range = 3f;
			// A light on a child of the node it names belongs to the child's own entry.
			var parent = Node("parent", _root.transform);
			var child = Node("child", parent);
			var childLight = child.gameObject.AddComponent<Light>();
			childLight.range = 4f;

			Restore(false, Profile("missing", LightType.Spot, 0.1f), Profile("parent", LightType.Spot, 0.2f));

			Assert.That(otherLight.type, Is.EqualTo(LightType.Point));
			Assert.That(otherLight.range, Is.EqualTo(3f));
			Assert.That(childLight.range, Is.EqualTo(4f));
			Assert.That(parent.GetComponent<Light>(), Is.Not.Null, "the parent's own light is created");
		}

		[Test]
		public void RemovesBakedLightsOnlyWhenAsked()
		{
			var keep = Node("keep", _root.transform).gameObject.AddComponent<Light>();
			var baked = Profile("keep", LightType.Point, 1f);
			baked.Bake = LightBakeModes.Baked;
			Restore(false, baked);
			Assert.That(keep != null, Is.True, "tables keep them");

			Restore(true, baked);
			Assert.That(keep == null, Is.True, "rooms remove them");

			Node("absent", _root.transform);
			var absent = Profile("absent", LightType.Point, 1f);
			absent.Bake = LightBakeModes.Baked;
			Restore(true, absent);
			Assert.That(_nodes["absent"].GetComponent<Light>(), Is.Null, "a baked light isn't created");
		}

		[Test]
		public void BakeModeIsLeftOutOfTheJsonWhenRealtime()
		{
			var json = System.Text.Encoding.UTF8.GetString(PackageApi.Packer.Pack(Profile("n", LightType.Point, 1f)));
			Assert.That(json, Does.Not.Contain("bake"));
			var baked = Profile("n", LightType.Point, 1f);
			baked.Bake = LightBakeModes.Baked;
			var read = PackageApi.Packer.Unpack<LightSourcePackable>(PackageApi.Packer.Pack(baked));
			Assert.That(read.Bake, Is.EqualTo(LightBakeModes.Baked));
		}

		// glTFast's helper: on its parent's origin, half a turn about Y
		private static Transform Helper(string name, Transform parent)
		{
			var helper = new GameObject(name).transform;
			helper.SetParent(parent, false);
			helper.localRotation = Quaternion.Euler(0f, 180f, 0f);
			return helper;
		}

		private Transform Node(string id, Transform parent)
		{
			var node = new GameObject(id).transform;
			node.SetParent(parent, false);
			_nodes[id] = node;
			return node;
		}

		private void Restore(bool room, params LightSourcePackable[] profiles)
		{
			var payload = new VpeLightsPayload { Version = VpeLightsPayload.CurrentVersion, Lights = new List<LightSourcePackable>(profiles) };
			VpeLightRestore.RestoreLightProfiles(_root, payload, id => id == null ? null : _nodes.GetValueOrDefault(id), room);
		}

		private static LightSourcePackable Profile(string nodeId, LightType type, float range) => new() {
			NodeId = nodeId,
			Enabled = true,
			Type = (int)type,
			Color = Color.white,
			Intensity = 100f,
			Range = range,
			SpotAngle = 60f,
			InnerSpotAngle = 30f,
			AreaSize = new PackableFloat2(0.5f, 0.5f),
			LightUnit = (int)UnityEngine.Rendering.LightUnit.Lumen,
		};
	}
}
