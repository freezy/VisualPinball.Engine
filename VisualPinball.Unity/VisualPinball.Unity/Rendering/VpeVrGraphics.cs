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

namespace VisualPinball.Unity
{
	/// <summary>How a headset trades picture for frame rate.</summary>
	public enum VpeVrProfile
	{
		/// <summary>MSAA 2×, small hard shadows, no ambient occlusion.</summary>
		Performance = 0,
		/// <summary>MSAA 4× and the lights' own shadows, no ambient occlusion.</summary>
		Balanced = 1,
		/// <summary>As balanced, with ambient occlusion.</summary>
		Quality = 2,
	}

	/// <summary>How a headset's picture is anti-aliased.</summary>
	public enum VpeVrAntiAliasing
	{
		/// <summary>Multisampling, which needs forward rendering. Sharp, and steady under head motion.</summary>
		Msaa = 0,
		/// <summary>Temporal anti-aliasing, where the pipeline renders deferred.</summary>
		Taa = 1,
	}

	/// <summary>What a VR session renders with, apart from the desktop's graphics settings.</summary>
	public struct VpeVrGraphicsSettings
	{
		public int Profile; // VpeVrProfile
		public int AntiAliasing; // VpeVrAntiAliasing
		/// <summary>
		/// The share of the eye resolution the runtime recommends, from <see cref="VpeVrGraphics.MinResolutionScale"/> to
		/// <see cref="VpeVrGraphics.MaxResolutionScale"/>.
		/// </summary>
		public float ResolutionScale;

		public static VpeVrGraphicsSettings Default => new() {
			Profile = (int)VpeVrProfile.Balanced,
			AntiAliasing = (int)VpeVrAntiAliasing.Msaa,
			ResolutionScale = 1f,
		};
	}

	/// <summary>
	/// The graphics of a VR session: a profile applied on top of the <c>VR</c> quality level, separate from the
	/// desktop's settings, so a session never changes the monitor's.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The host selects the <c>VR</c> quality level, sets <see cref="VpeGraphics.TargetCamera"/> and
	/// <see cref="VpeGraphics.XrActive"/>, and calls <see cref="Apply"/>, again whenever the user changes a VR setting or
	/// a table loads. When the session ends, it calls <see cref="Leave"/> and applies its desktop settings again.
	/// </para>
	/// <para>
	/// The eye resolution is the host's to set, at a point where the runtime allows it, since the engine's packages
	/// don't reference the XR module: <c>XRSettings.eyeTextureResolutionScale = VpeVrGraphics.EyeTextureResolutionScale</c>.
	/// Where the pipeline scales a headset's resolution itself (URP's render scale), that's 1 and the applier sets it.
	/// </para>
	/// <para>
	/// Left out in VR, whatever the settings say: screen-space reflections and global illumination, ray tracing,
	/// upscalers, motion blur, depth of field, the balls' reflections and automatic exposure, which renders at
	/// <see cref="ReferenceExposureEv100"/> instead. While a profile applies, it's what the appliers render with, even
	/// when the host applies desktop settings in between.
	/// </para>
	/// <para>
	/// The render pipeline asset of the <c>VR</c> quality level has to allow what the profiles switch between: in
	/// HDRP, lit shader mode "Both", MSAA, and neither ray tracing nor water, which rule MSAA out.
	/// </para>
	/// </remarks>
	public static class VpeVrGraphics
	{
		public const float MinResolutionScale = 0.7f;
		public const float MaxResolutionScale = 2f;

		/// <summary>
		/// The exposure the tables' look is calibrated for (a physical camera at EV100 7.155 with a perfect lens). A
		/// headset renders at it, whatever its camera's physical properties or a volume's automatic exposure.
		/// </summary>
		public const float ReferenceExposureEv100 = 7.155f;

		/// <summary>Whether a VR profile applies: between <see cref="Apply"/> and <see cref="Leave"/>.</summary>
		public static bool Active { get; private set; }

		/// <summary>The settings <see cref="Apply"/> took last, made valid.</summary>
		public static VpeVrGraphicsSettings Current { get; private set; } = VpeVrGraphicsSettings.Default;

		/// <summary>Raised after <see cref="Apply"/> and <see cref="Leave"/>: the eye resolution may have changed.</summary>
		public static event Action Changed;

		/// <summary>
		/// What the host sets the eye textures' resolution scale to: the scale the user chose, 1 outside a VR session
		/// or where the pipeline scales the resolution itself.
		/// </summary>
		public static float EyeTextureResolutionScale => Active && !PipelineScalesResolution ? Current.ResolutionScale : 1f;

		/// <summary>
		/// Whether the pipeline's applier renders a headset at <see cref="VpeVrGraphicsSettings.ResolutionScale"/>
		/// itself, set next to it. URP takes a headset's resolution from its asset's render scale.
		/// </summary>
		public static bool PipelineScalesResolution;

		/// <summary>
		/// Whether the pipeline keeps a headset's MSAA and resolution scale for the whole VR session, set next to its
		/// applier: URP makes the eye render targets again when they change, which D3D12 doesn't survive in a running XR
		/// session. A change waits for the next VR session then (<see cref="EyeTargetChangePending"/>).
		/// </summary>
		public static bool PipelineFixesEyeTargets;

		/// <summary>
		/// The graphics memory the pipeline's targets take for each pixel of an eye, roughly and with MSAA 4×, set next
		/// to its applier.
		/// </summary>
		public static int EyeBytesPerPixel = 100;

		/// <summary>The most pixels an eye can have before the pipeline can't make one of its buffers, set next to its applier.</summary>
		public static long MaxEyePixels = long.MaxValue;

		/// <summary>
		/// The highest resolution scale that renders here, as a share like <see cref="VpeVrGraphicsSettings.ResolutionScale"/>.
		/// The host sets it once it knows the headset, to <see cref="MaxResolutionScaleFor"/>; settings above it come down to it.
		/// </summary>
		public static float ResolutionScaleLimit = MaxResolutionScale;

		/// <summary>
		/// The highest scale this graphics card and pipeline render eyes of a recommended size at. Beyond it, the
		/// pipeline can't make its targets, fails on every frame and leaks what it did make until the system runs out
		/// of memory.
		/// </summary>
		public static float MaxResolutionScaleFor(int eyeWidth, int eyeHeight)
			=> MaxResolutionScaleFor(eyeWidth, eyeHeight, MaxEyePixels, EyeBytesPerPixel, UnityEngine.SystemInfo.graphicsMemorySize, UnityEngine.SystemInfo.maxTextureSize);

		internal static float MaxResolutionScaleFor(int eyeWidth, int eyeHeight, long maxEyePixels, int eyeBytesPerPixel, int graphicsMemoryMb, int maxTextureSize)
		{
			if (eyeWidth <= 0 || eyeHeight <= 0) {
				return MaxResolutionScale;
			}
			var pixels = (double)eyeWidth * eyeHeight;
			var limit = (double)MaxResolutionScale;
			if (graphicsMemoryMb > 0 && eyeBytesPerPixel > 0) {
				// what the runtime recommends always stays available
				var available = graphicsMemoryMb * 1048576.0 * EyeMemoryShare;
				limit = global::System.Math.Min(limit, global::System.Math.Max(1.0, global::System.Math.Sqrt(available / (2.0 * eyeBytesPerPixel) / pixels)));
			}
			if (maxEyePixels > 0) {
				limit = global::System.Math.Min(limit, global::System.Math.Sqrt(maxEyePixels / pixels));
			}
			if (maxTextureSize > 0) {
				// a depth pyramid has half as many rows again
				limit = global::System.Math.Min(limit, maxTextureSize / (1.5 * global::System.Math.Max(eyeWidth, eyeHeight)));
			}
			return (float)limit;
		}

		// the share of the graphics memory the eyes' targets may take: the rest is the table's, the desktop's and the runtime's
		private const double EyeMemoryShare = 0.55;

		/// <summary>The profile the VR session began with.</summary>
		public static VpeVrGraphicsSettings SessionStart { get; private set; } = VpeVrGraphicsSettings.Default;

		/// <summary>
		/// Raised by <see cref="BeginSession"/>: a pipeline that fixes the eye targets puts the session's MSAA and
		/// resolution scale where it renders a headset from, before the XR display's first frame.
		/// </summary>
		public static event Action SessionStarting;

		// BeginSession latched the session's profile: the first Apply keeps it
		private static bool _sessionBegun;

		/// <summary>
		/// An XR display is about to start (a VR start or a reconnect's new loader): its eye targets are made with these
		/// settings, which the session keeps where the pipeline fixes them.
		/// </summary>
		public static void BeginSession(VpeVrGraphicsSettings settings)
		{
			SessionStart = Sanitize(settings);
			_sessionBegun = true;
			SessionStarting?.Invoke();
		}

		/// <summary>The MSAA samples the session's eye targets have.</summary>
		public static int SessionMsaaSamples => PipelineFixesEyeTargets ? MsaaSamplesOf(SessionStart) : MsaaSamples;

		/// <summary>The resolution scale the session's eye targets have.</summary>
		public static float SessionResolutionScale => PipelineFixesEyeTargets ? SessionStart.ResolutionScale : Current.ResolutionScale;

		/// <summary>Whether the profile's MSAA or resolution scale changed in this session and waits for the next one.</summary>
		public static bool EyeTargetChangePending => Active && PipelineFixesEyeTargets
			&& (MsaaSamplesOf(Current) != MsaaSamplesOf(SessionStart) || Current.ResolutionScale != SessionStart.ResolutionScale);

		// The anti-aliasing stays the session's while the eye targets do: a change to MSAA would end the temporal
		// one without getting its samples before the next session.
		private static VpeVrGraphicsSettings InSession(VpeVrGraphicsSettings settings)
		{
			if (PipelineFixesEyeTargets) {
				settings.AntiAliasing = SessionStart.AntiAliasing;
			}
			return settings;
		}

		/// <summary>How many samples MSAA takes, 1 when the profile anti-aliases temporally.</summary>
		public static int MsaaSamples => MsaaSamplesOf(Current);

		public static int MsaaSamplesOf(in VpeVrGraphicsSettings settings)
		{
			if ((VpeVrAntiAliasing)settings.AntiAliasing == VpeVrAntiAliasing.Taa) {
				return 1;
			}
			return (VpeVrProfile)settings.Profile == VpeVrProfile.Performance ? 2 : 4;
		}

		[UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
		private static void Reset()
		{
			Active = false;
			Current = VpeVrGraphicsSettings.Default;
			SessionStart = VpeVrGraphicsSettings.Default;
			ResolutionScaleLimit = MaxResolutionScale;
			_sessionBegun = false;
		}

		/// <summary>Applies a VR profile to <see cref="VpeGraphics.TargetCamera"/>.</summary>
		public static void Apply(VpeVrGraphicsSettings settings)
		{
			Current = Sanitize(settings);
			if (!Active && !_sessionBegun) {
				// a session begins without BeginSession: its eye targets are made with this
				SessionStart = Current;
			}
			_sessionBegun = false;
			Active = true;
			VpeGraphics.Apply(ToGraphicsSettings(InSession(Current)));
			Changed?.Invoke();
		}

		/// <summary>
		/// Ends the VR profile. The host applies its desktop settings (and depth of field) again afterwards.
		/// </summary>
		public static void Leave()
		{
			_sessionBegun = false;
			ResolutionScaleLimit = MaxResolutionScale;
			if (!Active) {
				return;
			}
			Active = false;
			Changed?.Invoke();
		}

		/// <summary>The settings with each value in its range, and the resolution scale within <see cref="ResolutionScaleLimit"/>.</summary>
		public static VpeVrGraphicsSettings Sanitize(VpeVrGraphicsSettings settings)
		{
			if (settings.Profile < (int)VpeVrProfile.Performance || settings.Profile > (int)VpeVrProfile.Quality) {
				settings.Profile = (int)VpeVrProfile.Balanced;
			}
			if (settings.AntiAliasing != (int)VpeVrAntiAliasing.Taa) {
				settings.AntiAliasing = (int)VpeVrAntiAliasing.Msaa;
			}
			var scale = settings.ResolutionScale;
			settings.ResolutionScale = float.IsNaN(scale) || scale <= 0f ? 1f : global::System.Math.Min(global::System.Math.Max(scale, MinResolutionScale), MaxResolutionScale);
			settings.ResolutionScale = global::System.Math.Min(settings.ResolutionScale, ResolutionScaleLimit);
			return settings;
		}

		/// <summary>The graphics settings a VR profile comes to, for the pipeline's applier.</summary>
		public static VpeGraphicsSettings ToGraphicsSettings(in VpeVrGraphicsSettings vr)
		{
			var profile = (VpeVrProfile)vr.Profile;
			return Restrict(new VpeGraphicsSettings {
				// MSAA is the pipeline's, set apart from the post anti-aliasing. It only smooths the meshes' outlines: SMAA
				// takes the steps out of thin reflections and cut-out artwork
				AntiAliasing = (int)((VpeVrAntiAliasing)vr.AntiAliasing == VpeVrAntiAliasing.Taa ? VpeAntiAliasing.Taa
					: profile == VpeVrProfile.Performance ? VpeAntiAliasing.None : VpeAntiAliasing.Smaa),
				AmbientOcclusion = profile == VpeVrProfile.Quality,
				Bloom = true,
				Shadows = (int)(profile == VpeVrProfile.Performance ? VpeShadows.Low : VpeShadows.High),
				ReflectionQuality = (int)VpeReflectionQuality.Low,
			});
		}

		/// <summary>
		/// Leaves out of graphics settings what a headset doesn't render: what works on one eye only, smears under
		/// head motion or costs too much at its frame rate.
		/// </summary>
		public static VpeGraphicsSettings Restrict(VpeGraphicsSettings settings)
		{
			settings.ScreenSpaceReflections = false;
			settings.ScreenSpaceGlobalIllumination = false;
			settings.RayTracedGlobalIllumination = false;
			settings.RayTracedReflections = false;
			settings.RayTracedRecursiveRendering = false;
			settings.RayTracedShadows = false;
			settings.Upscaler = (int)VpeUpscaler.Off;
			settings.MotionBlur = (int)VpeMotionBlur.Off;
			// they read one eye only
			settings.BallReflections = false;
			return settings;
		}

		/// <summary>Whether the appliers render a camera as a headset's: in a VR session, or the camera renders in stereo.</summary>
		public static bool AppliesTo(UnityEngine.Camera camera) => Active || VpeGraphics.IsXrCamera(camera);

		/// <summary>
		/// What an applier renders a camera with, given the settings it was asked for: the profile while one applies,
		/// the settings without what a headset doesn't render for any other stereo camera, else the settings.
		/// </summary>
		public static VpeGraphicsSettings ForCamera(VpeGraphicsSettings requested, UnityEngine.Camera camera)
			=> Effective(requested, Active, VpeGraphics.IsXrCamera(camera), InSession(Current));

		public static VpeGraphicsSettings Effective(VpeGraphicsSettings requested, bool active, bool stereo, in VpeVrGraphicsSettings profile)
		{
			if (active) {
				return ToGraphicsSettings(profile);
			}
			return stereo ? Restrict(requested) : requested;
		}
	}
}
