// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
// https://github.com/freezy/VisualPinball.Engine
//
// SPDX-License-Identifier: GPL-3.0-or-later

using NUnit.Framework;

namespace VisualPinball.Unity.Test
{
	public class VpeVrGraphicsTests
	{
		[Test]
		public void ProfilesTradePictureForFrameRate()
		{
			var performance = VpeVrGraphics.ToGraphicsSettings(Vr(VpeVrProfile.Performance));
			var balanced = VpeVrGraphics.ToGraphicsSettings(Vr(VpeVrProfile.Balanced));
			var quality = VpeVrGraphics.ToGraphicsSettings(Vr(VpeVrProfile.Quality));

			Assert.That(performance.Shadows, Is.EqualTo((int)VpeShadows.Low));
			Assert.That(balanced.Shadows, Is.EqualTo((int)VpeShadows.High));
			Assert.That(performance.AmbientOcclusion || balanced.AmbientOcclusion, Is.False);
			Assert.That(quality.AmbientOcclusion, Is.True);
			Assert.That(VpeVrGraphics.MsaaSamplesOf(Vr(VpeVrProfile.Performance)), Is.EqualTo(2));
			Assert.That(VpeVrGraphics.MsaaSamplesOf(Vr(VpeVrProfile.Balanced)), Is.EqualTo(4));
			Assert.That(VpeVrGraphics.MsaaSamplesOf(Vr(VpeVrProfile.Quality)), Is.EqualTo(4));
		}

		[Test]
		public void MsaaOrTaa()
		{
			var msaa = Vr(VpeVrProfile.Balanced);
			var taa = Vr(VpeVrProfile.Balanced, VpeVrAntiAliasing.Taa);

			Assert.That(VpeVrGraphics.ToGraphicsSettings(msaa).AntiAliasing, Is.EqualTo((int)VpeAntiAliasing.Smaa), "what MSAA leaves: reflections and cut-outs");
			Assert.That(VpeVrGraphics.ToGraphicsSettings(Vr(VpeVrProfile.Performance)).AntiAliasing, Is.EqualTo((int)VpeAntiAliasing.None), "the cheapest");
			Assert.That(VpeVrGraphics.ToGraphicsSettings(taa).AntiAliasing, Is.EqualTo((int)VpeAntiAliasing.Taa));
			Assert.That(VpeVrGraphics.MsaaSamplesOf(taa), Is.EqualTo(1));
		}

		[Test]
		public void HeadsetsLeaveOutWhatTheyDoNotRender()
		{
			var desktop = new VpeGraphicsSettings {
				AntiAliasing = (int)VpeAntiAliasing.Smaa,
				ScreenSpaceReflections = true,
				ScreenSpaceGlobalIllumination = true,
				RayTracedGlobalIllumination = true,
				RayTracedReflections = true,
				RayTracedRecursiveRendering = true,
				RayTracedShadows = true,
				Upscaler = (int)VpeUpscaler.Dlss,
				MotionBlur = (int)VpeMotionBlur.High,
				BallReflections = true,
				AmbientOcclusion = true,
				Bloom = true,
				Shadows = (int)VpeShadows.High,
			};

			var vr = VpeVrGraphics.Restrict(desktop);

			Assert.That(vr.ScreenSpaceReflections || vr.ScreenSpaceGlobalIllumination || vr.RayTracedGlobalIllumination
				|| vr.RayTracedReflections || vr.RayTracedRecursiveRendering || vr.RayTracedShadows || vr.BallReflections, Is.False);
			Assert.That(vr.Upscaler, Is.EqualTo((int)VpeUpscaler.Off));
			Assert.That(vr.MotionBlur, Is.EqualTo((int)VpeMotionBlur.Off));
			Assert.That(vr.AmbientOcclusion && vr.Bloom, Is.True, "what works in stereo stays");
			Assert.That(vr.Shadows, Is.EqualTo((int)VpeShadows.High));
			Assert.That(vr.AntiAliasing, Is.EqualTo((int)VpeAntiAliasing.Smaa));
		}

		[Test]
		public void TheGraphicsCardsTimeIsInMilliseconds()
		{
			Assert.That(PerformanceMonitor.GpuMilliseconds(15201.7, true), Is.EqualTo(15.2017).Within(1e-6), "microseconds");
			Assert.That(PerformanceMonitor.GpuMilliseconds(15.2, true), Is.EqualTo(15.2));
			Assert.That(PerformanceMonitor.GpuMilliseconds(1500, false), Is.EqualTo(1500), "a frame that really took that long");
		}

		[Test]
		public void ATablePlayedInVrHasMipmapsAndOthersWhatWasPackaged()
		{
			var texture = new VpeTexture { Id = "art", GenerateMipMaps = false };
			var xrActive = VpeGraphics.XrActive;
			try {
				VpeGraphics.XrActive = true;
				Assert.That(VpeTextureSources.ToPlayedPayload(texture).GenerateMipMaps, Is.True);
				VpeGraphics.XrActive = false;
				Assert.That(VpeTextureSources.ToPlayedPayload(texture).GenerateMipMaps, Is.False);
				Assert.That(VpeTextureSources.ToPlayedPayload(new VpeTexture { Id = "art", GenerateMipMaps = true }).GenerateMipMaps, Is.True);
			} finally {
				VpeGraphics.XrActive = xrActive;
			}
			Assert.That(VpeTextureSources.ToPayload(texture).GenerateMipMaps, Is.False);
			Assert.That(VpeTextureSources.ToPayloads(new[] { texture })[0].GenerateMipMaps, Is.False);
		}

		[Test]
		public void SettingsAreMadeValid()
		{
			var odd = VpeVrGraphics.Sanitize(new VpeVrGraphicsSettings { Profile = 9, AntiAliasing = 5, ResolutionScale = 3f });
			Assert.That(odd.Profile, Is.EqualTo((int)VpeVrProfile.Balanced));
			Assert.That(odd.AntiAliasing, Is.EqualTo((int)VpeVrAntiAliasing.Msaa));
			Assert.That(odd.ResolutionScale, Is.EqualTo(VpeVrGraphics.MaxResolutionScale));

			Assert.That(VpeVrGraphics.Sanitize(new VpeVrGraphicsSettings { ResolutionScale = 0.2f }).ResolutionScale, Is.EqualTo(VpeVrGraphics.MinResolutionScale));
			Assert.That(VpeVrGraphics.Sanitize(new VpeVrGraphicsSettings { ResolutionScale = float.NaN }).ResolutionScale, Is.EqualTo(1f));
			Assert.That(VpeVrGraphics.Sanitize(default).ResolutionScale, Is.EqualTo(1f), "unset is the runtime's recommendation");
		}

		[Test]
		public void TheScaleStopsWhereTheGraphicsCardDoes()
		{
			// a 3152x3088 headset, HDRP's light list of at most 2 GB, a 24 GB card: twice the size brought the system down
			const long hdrpPixels = (2L << 30) / 65536 * 1024;
			var big = VpeVrGraphics.MaxResolutionScaleFor(3152, 3088, hdrpPixels, 230, 24564, 16384);
			Assert.That(big, Is.InRange(1.7f, 1.85f));

			Assert.That(VpeVrGraphics.MaxResolutionScaleFor(3152, 3088, hdrpPixels, 230, 8192, 16384), Is.InRange(1f, 1.1f), "less memory, less of it");
			Assert.That(VpeVrGraphics.MaxResolutionScaleFor(3152, 3088, hdrpPixels, 230, 4096, 16384), Is.EqualTo(1f), "what the runtime recommends stays");
			Assert.That(VpeVrGraphics.MaxResolutionScaleFor(8000, 8000, hdrpPixels, 230, 24564, 16384), Is.LessThan(1f), "but not where a buffer can't be made");
			Assert.That(VpeVrGraphics.MaxResolutionScaleFor(1440, 1600, hdrpPixels, 230, 24564, 16384), Is.EqualTo(VpeVrGraphics.MaxResolutionScale));
			Assert.That(VpeVrGraphics.MaxResolutionScaleFor(0, 0, hdrpPixels, 230, 24564, 16384), Is.EqualTo(VpeVrGraphics.MaxResolutionScale), "no headset known");

			try {
				VpeVrGraphics.ResolutionScaleLimit = big;
				Assert.That(VpeVrGraphics.Sanitize(new VpeVrGraphicsSettings { ResolutionScale = 2f }).ResolutionScale, Is.EqualTo(big));
				Assert.That(VpeVrGraphics.Sanitize(new VpeVrGraphicsSettings { ResolutionScale = 1.2f }).ResolutionScale, Is.EqualTo(1.2f));
			} finally {
				VpeVrGraphics.ResolutionScaleLimit = VpeVrGraphics.MaxResolutionScale;
			}
		}

		[Test]
		public void TheProfileOutlastsDesktopSettings()
		{
			var desktop = new VpeGraphicsSettings {
				AntiAliasing = (int)VpeAntiAliasing.Smaa,
				AmbientOcclusion = true,
				Upscaler = (int)VpeUpscaler.Fsr2,
				Shadows = (int)VpeShadows.High,
			};
			var performance = Vr(VpeVrProfile.Performance);

			var inSession = VpeVrGraphics.Effective(desktop, true, true, performance);
			Assert.That(inSession.AntiAliasing, Is.EqualTo((int)VpeAntiAliasing.None), "the profile's MSAA, not the desktop's SMAA");
			Assert.That(inSession.AmbientOcclusion, Is.False);
			Assert.That(inSession.Upscaler, Is.EqualTo((int)VpeUpscaler.Off));
			Assert.That(inSession.Shadows, Is.EqualTo((int)VpeShadows.Low));

			var otherStereo = VpeVrGraphics.Effective(desktop, false, true, performance);
			Assert.That(otherStereo.AntiAliasing, Is.EqualTo((int)VpeAntiAliasing.Smaa));
			Assert.That(otherStereo.Upscaler, Is.EqualTo((int)VpeUpscaler.Off));

			var monitor = VpeVrGraphics.Effective(desktop, false, false, performance);
			Assert.That(monitor.Upscaler, Is.EqualTo((int)VpeUpscaler.Fsr2), "the monitor's settings stay as they are");
			Assert.That(monitor.AmbientOcclusion, Is.True);
		}

		[Test]
		public void FixedEyeTargetsKeepTheSessionsAntiAliasing()
		{
			var fixes = VpeVrGraphics.PipelineFixesEyeTargets;
			try {
				VpeVrGraphics.PipelineFixesEyeTargets = true;
				VpeVrGraphics.BeginSession(Vr(VpeVrProfile.Balanced, VpeVrAntiAliasing.Taa));
				VpeVrGraphics.Apply(Vr(VpeVrProfile.Balanced));
				Assert.That(VpeVrGraphics.ForCamera(default, null).AntiAliasing, Is.EqualTo((int)VpeAntiAliasing.Taa), "MSAA only comes with the next session");
				Assert.That(VpeVrGraphics.EyeTargetChangePending, Is.True);
				VpeVrGraphics.PipelineFixesEyeTargets = false;
				Assert.That(VpeVrGraphics.ForCamera(default, null).AntiAliasing, Is.EqualTo((int)VpeAntiAliasing.Smaa), "elsewhere it's there at once");
			} finally {
				VpeVrGraphics.PipelineFixesEyeTargets = fixes;
				VpeVrGraphics.Leave();
			}
		}

		[Test]
		public void NothingAppliesOutsideASession()
		{
			Assert.That(VpeVrGraphics.Active, Is.False);
			Assert.That(VpeVrGraphics.EyeTextureResolutionScale, Is.EqualTo(1f));
			Assert.That(VpeVrGraphics.AppliesTo(null), Is.EqualTo(VpeGraphics.XrActive));
		}

		private static VpeVrGraphicsSettings Vr(VpeVrProfile profile, VpeVrAntiAliasing aa = VpeVrAntiAliasing.Msaa)
			=> new() { Profile = (int)profile, AntiAliasing = (int)aa, ResolutionScale = 1f };
	}
}
