// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Linq;
using UnityEngine;
using VisualPinball.Engine.Game.Engines;

namespace VisualPinball.Unity
{
	public struct InsertLightPackable
	{
		public float Intensity;
		public PackableColor Color;
		public InsertLightBulbPackable[] ExtraBulbs;
		public string[] BulbNames;
		public bool TintWithLamp;
		public float LampTint;
		public float SpillLumens;
		public float SpillRange;
		public int State;
		public string BlinkPattern;
		public int BlinkInterval;
		public float FadeSpeedUp;
		public float FadeSpeedDown;
		public string Lamp;
		public float Output;

		public static byte[] Pack(InsertLightComponent light) => PackageApi.Packer.Pack(new InsertLightPackable {
			Intensity = light.Intensity,
			Color = light.Color,
			Lamp = light.Lamp,
			Output = light.Output,
			State = (int)light.State,
			BlinkPattern = light.BlinkPattern,
			BlinkInterval = light.BlinkInterval,
			FadeSpeedUp = light.FadeSpeedUp,
			FadeSpeedDown = light.FadeSpeedDown,
			ExtraBulbs = light.ExtraBulbs?.Select(bulb => new InsertLightBulbPackable {
				Intensity = bulb?.Intensity ?? 0f,
				Color = bulb != null ? bulb.Color : UnityEngine.Color.white,
			}).ToArray(),
			BulbNames = light.BulbNames,
			TintWithLamp = light.TintWithLamp,
			LampTint = light.LampTint,
			SpillLumens = light.SpillLumens,
			SpillRange = light.SpillRange,
		});

		public static void Unpack(byte[] bytes, InsertLightComponent light)
		{
			var data = PackageApi.Packer.Unpack<InsertLightPackable>(bytes);
			light.Intensity = data.Intensity;
			light.Color = data.Color;
			light.Lamp = data.Lamp ?? "";
			// A package from before the output knew no LED kits: a #44's worth.
			light.Output = data.Output > 0f ? data.Output : 1f;
			light.State = (LampStatus)data.State;
			light.BlinkPattern = data.BlinkPattern ?? "";
			light.BlinkInterval = data.BlinkInterval;
			light.FadeSpeedUp = data.FadeSpeedUp;
			light.FadeSpeedDown = data.FadeSpeedDown;
			light.ExtraBulbs = data.ExtraBulbs?.Select(bulb => new InsertLightComponent.Bulb {
				Intensity = bulb.Intensity,
				Color = bulb.Color,
			}).ToArray() ?? Array.Empty<InsertLightComponent.Bulb>();
			light.BulbNames = data.BulbNames ?? new string[InsertLightComponent.MaxBulbs];
			light.TintWithLamp = data.TintWithLamp;
			light.LampTint = data.LampTint;
			light.SpillLumens = data.SpillLumens;
			light.SpillRange = data.SpillRange;
			if (light.isActiveAndEnabled) {
				light.MarkDirty();
			}
		}

		public static byte[] PackReferences(InsertLightComponent light, PackagedRefs refs)
			=> PackageApi.Packer.Pack(new InsertLightReferencesPackable {
				SpillLightNodeId = refs.GetNodeId(light.SpillLight ? light.SpillLight.transform : null),
			});

		public static void UnpackReferences(byte[] bytes, InsertLightComponent light, PackagedRefs refs)
		{
			var data = PackageApi.Packer.Unpack<InsertLightReferencesPackable>(bytes);
			var node = refs.GetNode(data.SpillLightNodeId);
			// At runtime the spot sits on glTFast's orientation helpers below the node. Missing it
			// leaves the spill as it was exported, lit whatever the lamp does.
			light.SpillLight = VpeLightRestore.FindLight(node);
			if (light.isActiveAndEnabled) {
				light.MarkDirty();
			}
		}
	}

	public struct InsertLightBulbPackable
	{
		public float Intensity;
		public PackableColor Color;
	}

	public struct InsertLightReferencesPackable
	{
		public string SpillLightNodeId;
	}
}
