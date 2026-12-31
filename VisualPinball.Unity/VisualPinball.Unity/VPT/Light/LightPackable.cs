// Visual Pinball Engine
// Copyright (C) 2023 freezy and VPE Team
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

// ReSharper disable MemberCanBePrivate.Global

using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using UnityEngine;
using VisualPinball.Engine.Game.Engines;
using Object = UnityEngine.Object;

namespace VisualPinball.Unity
{
	public struct LightPackable
	{
		public float BulbSize;
		public LampStatus State;
		public string BlinkPattern;
		public int BlinkInterval;
		public float FadeSpeedUp;
		public float FadeSpeedDown;
		public List<LightSourcePackable> LightSources;

		public static byte[] Pack(LightComponent comp)
		{
			return PackageApi.Packer.Pack(new LightPackable {
				BulbSize = comp.BulbSize,
				State = comp.State,
				BlinkPattern = comp.BlinkPattern,
				BlinkInterval = comp.BlinkInterval,
				FadeSpeedUp = comp.FadeSpeedUp,
				FadeSpeedDown = comp.FadeSpeedDown,
				LightSources = PackLightSources(comp),
			});
		}

		public static void Unpack(byte[] bytes, LightComponent comp)
		{
			var data = PackageApi.Packer.Unpack<LightPackable>(bytes);
			comp.BulbSize = data.BulbSize;
			comp.State = data.State;
			comp.BlinkPattern = data.BlinkPattern;
			comp.BlinkInterval = data.BlinkInterval;
			comp.FadeSpeedUp = data.FadeSpeedUp;
			comp.FadeSpeedDown = data.FadeSpeedDown;
			UnpackLightSources(data.LightSources, comp);
		}

		private static List<LightSourcePackable> PackLightSources(LightComponent comp)
		{
			return comp.GetComponentsInChildren<Light>(true)
				.Select(light => LightSourcePackable.From(comp.transform, light))
				.ToList();
		}

		private static void UnpackLightSources(IReadOnlyList<LightSourcePackable> lightSources, LightComponent comp)
		{
			if (lightSources == null || lightSources.Count == 0) {
				return;
			}

			var lights = comp.GetComponentsInChildren<Light>(true);
			for (var i = 0; i < lightSources.Count; i++) {
				var lightSource = lightSources[i];
				var target = comp.transform.FindByPath(lightSource.Path)?.GetComponent<Light>();
				if (!target && i < lights.Length) {
					target = lights[i];
				}
				if (target) {
					lightSource.Apply(target);
				}
			}
		}
	}

	public struct LightSourcePackable
	{
		/// <summary>
		/// Stable node id. Set in the table-level lights payload (meta/lights.json); takes
		/// precedence over <see cref="Path"/>.
		/// </summary>
		public string NodeId;
		/// <summary>
		/// Component-relative sibling-index path. Used by <see cref="LightPackable"/> for the
		/// light sources within one component (with an index fallback); null in meta/lights.json.
		/// </summary>
		public string Path;
		public bool Enabled;
		public int Type;
		public int Shape;
		public PackableColor Color;
		public float Intensity;
		public float Range;
		public float SpotAngle;
		public float InnerSpotAngle;
		public float CookieSize;
		public PackableFloat2 AreaSize;
		public float BounceIntensity;
		public float ColorTemperature;
		public bool UseColorTemperature;
		public float ShapeRadius;
		public LightShadows Shadows;
		public float ShadowStrength;
		public float ShadowBias;
		public float ShadowNormalBias;
		public float ShadowNearPlane;
		public UnityEngine.Rendering.LightShadowResolution ShadowResolution;
		public int ShadowCustomResolution;
		public float ShadowAngle;
		public int LightUnit;
		public int LightShadowCasterMode;
		public HdrpLightSourcePackable Hdrp;
		/// <summary>
		/// How the light was baked, in meta/lights.json only: <see cref="LightBakeModes.Baked"/> when it
		/// only went into the lightmaps, absent when it lights the scene in real time (mixed lights
		/// count as real time).
		/// </summary>
		[JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
		public string Bake;

		public static LightSourcePackable From(Transform root, Light light, string nodeId = null)
		{
			return new LightSourcePackable {
				NodeId = nodeId,
				Path = nodeId == null ? light.transform.GetPath(root) : null,
				Enabled = light.enabled,
				Type = (int)light.type,
				Shape = light.type switch {
					LightType.Pyramid => 1,
					LightType.Box => 2,
					_ => 0,
				},
				Color = light.color,
				Intensity = light.intensity,
				Range = light.range,
				SpotAngle = light.spotAngle,
				InnerSpotAngle = light.innerSpotAngle,
				CookieSize = light.cookieSize2D.x,
				AreaSize = new PackableFloat2(light.areaSize.x, light.areaSize.y),
				BounceIntensity = light.bounceIntensity,
				ColorTemperature = light.colorTemperature,
				UseColorTemperature = light.useColorTemperature,
				ShapeRadius = light.shapeRadius,
				Shadows = light.shadows,
				ShadowStrength = light.shadowStrength,
				ShadowBias = light.shadowBias,
				ShadowNormalBias = light.shadowNormalBias,
				ShadowNearPlane = light.shadowNearPlane,
				ShadowResolution = light.shadowResolution,
				ShadowCustomResolution = light.shadowCustomResolution,
				ShadowAngle = LightPropertyHelper.GetFloat(light, "shadowAngle", 0f),
				LightUnit = (int)light.lightUnit,
				LightShadowCasterMode = (int)light.lightShadowCasterMode,
				Hdrp = HdrpLightSourcePackable.From(light),
				Bake = nodeId != null ? BakeMode(light) : null,
			};
		}

		private static string BakeMode(Light light)
		{
#if UNITY_EDITOR
			return light.lightmapBakeType == LightmapBakeType.Baked ? LightBakeModes.Baked : null;
#else
			return null;
#endif
		}

		/// <param name="light">The light to apply the profile to.</param>
		/// <param name="room">Whether the light is a room's, which a pipeline may convert differently than a table's.</param>
		public void Apply(Light light, bool room = false)
		{
			var lightType = (LightType)Type;
			if (lightType == LightType.Spot) {
				lightType = Shape switch {
					1 => LightType.Pyramid,
					2 => LightType.Box,
					_ => LightType.Spot,
				};
			}
			light.type = lightType;
			light.color = Color;
			light.range = Range;
			light.spotAngle = SpotAngle;
			light.innerSpotAngle = InnerSpotAngle;
			light.cookieSize2D = new Vector2(CookieSize, CookieSize);
			light.areaSize = new Vector2(AreaSize.X, AreaSize.Y);
			light.bounceIntensity = BounceIntensity;
			light.colorTemperature = ColorTemperature;
			light.useColorTemperature = UseColorTemperature;
			light.shapeRadius = ShapeRadius;
			light.shadows = Shadows;
			light.shadowStrength = ShadowStrength;
			light.shadowBias = ShadowBias;
			light.shadowNormalBias = ShadowNormalBias;
			light.shadowNearPlane = ShadowNearPlane;
			light.shadowResolution = ShadowResolution;
			light.shadowCustomResolution = ShadowCustomResolution;
			LightPropertyHelper.SetFloat(light, "shadowAngle", ShadowAngle);
			light.lightUnit = (UnityEngine.Rendering.LightUnit)LightUnit;
			light.lightShadowCasterMode = (LightShadowCasterMode)LightShadowCasterMode;
			light.intensity = Intensity;
			light.enabled = Enabled;
			Hdrp.Apply(light);
			// Values applied above are HDRP-physical; a non-HDRP pipeline converts them here.
			VpeLightUnitAdjuster.Active?.Invoke(light, room);
		}
	}

	public static class LightBakeModes
	{
		/// <summary>The light is in the lightmaps only; a room's import removes it.</summary>
		public const string Baked = "baked";
	}

	public struct HdrpLightSourcePackable
	{
		public bool HasData;
		public float VolumetricDimmer;
		public int ShadowUpdateMode;
		public int ShadowResolutionLevel;
		public int ShadowResolutionOverride;
		public bool UseShadowResolutionOverride;
		public bool AlwaysDrawDynamicShadows;
		public bool UpdateUponLightMovement;
		public float ShadowTranslationThreshold;
		public float ShadowAngleThreshold;
		public bool RenderShadowOnPlacement;
		public float ShadowDimmer;
		public float NormalBias;
		public float SlopeBias;
		public float LightDimmer;
		public bool AffectDiffuse;
		public bool AffectSpecular;
		public bool AffectsVolumetric;
		public bool IncludeForRayTracing;
		public bool UseRayTracedShadows;
		public bool SemiTransparentShadow;
		public float ShadowNearPlane;
		public bool UseCustomSpotLightShadowCone;
		public float CustomSpotLightShadowCone;

		public static HdrpLightSourcePackable From(Light light)
		{
			var hdrp = GetHdrpLight(light);
			if (!hdrp) {
				return default;
			}
			var data = new HdrpLightSourcePackable {
				HasData = true,
				VolumetricDimmer = GetFloat(hdrp, "volumetricDimmer", 1f),
				LightDimmer = GetFloat(hdrp, "lightDimmer", 1f),
				AffectDiffuse = GetBool(hdrp, "affectDiffuse", true),
				AffectSpecular = GetBool(hdrp, "affectSpecular", true),
				AffectsVolumetric = GetBool(hdrp, "affectsVolumetric", true),
				IncludeForRayTracing = GetBool(hdrp, "includeForRayTracing", true),
				UseRayTracedShadows = GetBool(hdrp, "useRayTracedShadows", false),
				SemiTransparentShadow = GetBool(hdrp, "semiTransparentShadow", false),
				ShadowNearPlane = GetFloat(hdrp, "shadowNearPlane", 0.1f),
				UseCustomSpotLightShadowCone = GetBool(hdrp, "useCustomSpotLightShadowCone", false),
				CustomSpotLightShadowCone = GetFloat(hdrp, "customSpotLightShadowCone", light.innerSpotAngle),
			};
			RenderPipeline.Current.LightConverter.CaptureShadowSettings(light, ref data);
			return data;
		}

		public void Apply(Light light)
		{
			if (!HasData) {
				return;
			}

			var hdrp = GetHdrpLight(light);
			if (!hdrp) {
				return;
			}

			SetFloat(hdrp, "volumetricDimmer", VolumetricDimmer);
			SetFloat(hdrp, "lightDimmer", LightDimmer);
			SetBool(hdrp, "affectDiffuse", AffectDiffuse);
			SetBool(hdrp, "affectSpecular", AffectSpecular);
			SetBool(hdrp, "affectsVolumetric", AffectsVolumetric);
			SetBool(hdrp, "includeForRayTracing", IncludeForRayTracing);
			SetBool(hdrp, "useRayTracedShadows", UseRayTracedShadows);
			SetBool(hdrp, "semiTransparentShadow", SemiTransparentShadow);
			SetFloat(hdrp, "shadowNearPlane", ShadowNearPlane);
			RenderPipeline.Current.LightConverter.RestoreShadowSettings(light, this);
			SetBool(hdrp, "useCustomSpotLightShadowCone", UseCustomSpotLightShadowCone);
			SetFloat(hdrp, "customSpotLightShadowCone", CustomSpotLightShadowCone);
		}

		private static Component GetHdrpLight(Light light)
		{
			return light.GetComponents<Component>()
				.FirstOrDefault(component => component && component.GetType().FullName == "UnityEngine.Rendering.HighDefinition.HDAdditionalLightData");
		}

		private static float GetFloat(Object target, string propertyName, float fallback)
		{
			var property = target.GetType().GetProperty(propertyName);
			return property?.CanRead == true && property.GetValue(target) is float value ? value : fallback;
		}

		private static bool GetBool(Object target, string propertyName, bool fallback)
		{
			var property = target.GetType().GetProperty(propertyName);
			return property?.CanRead == true && property.GetValue(target) is bool value ? value : fallback;
		}

		private static void SetFloat(Object target, string propertyName, float value)
		{
			var property = target.GetType().GetProperty(propertyName);
			if (property?.CanWrite == true) {
				property.SetValue(target, value);
			}
		}

		private static void SetBool(Object target, string propertyName, bool value)
		{
			var property = target.GetType().GetProperty(propertyName);
			if (property?.CanWrite == true) {
				property.SetValue(target, value);
			}
		}
	}

	public static class LightPropertyHelper
	{
		public static float GetFloat(Object target, string propertyName, float fallback)
		{
			var property = target.GetType().GetProperty(propertyName);
			return property?.CanRead == true && property.GetValue(target) is float value ? value : fallback;
		}

		public static void SetFloat(Object target, string propertyName, float value)
		{
			var property = target.GetType().GetProperty(propertyName);
			if (property?.CanWrite == true) {
				property.SetValue(target, value);
			}
		}
	}
}
