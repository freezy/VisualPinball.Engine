// Visual Pinball Engine. Copyright (C) 2026 freezy and VPE Team.
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using NUnit.Framework;
using UnityEngine;
using VisualPinball.Plugins;

namespace VisualPinball.Unity.Test
{
	public class PcmAudioTests
	{
		[Test]
		public void ProfileDistinguishesLiveOutputFromHandleHistory()
		{
			var metrics = new float[NativePcmSession.OutputMetricCount];
			metrics[6] = 7;
			metrics[12] = 31.5f;
			var device = new PcmAudioRenderer.ProfileOutput(PcmOutputMode.Shared, false, true, metrics);
			Assert.That(device.ToString(), Is.EqualTo($"output=Shared handleGlitches=7 handleMaxWakeGapMs={31.5f:F2}"));

			// A failed read leaves the previous device's measurements in the buffer.
			var failed = new PcmAudioRenderer.ProfileOutput(PcmOutputMode.Shared, false, false, metrics);
			var unity = new PcmAudioRenderer.ProfileOutput(null, false, true, metrics);
			var reconnecting = new PcmAudioRenderer.ProfileOutput(PcmOutputMode.Exclusive, true, true, metrics);
			Assert.That(failed.ToString(), Is.EqualTo("output=Shared handleGlitches=n/a handleMaxWakeGapMs=n/a"));
			Assert.That(unity.ToString(), Is.EqualTo("output=Unity handleGlitches=n/a handleMaxWakeGapMs=n/a"));
			Assert.That(reconnecting.ToString(), Is.EqualTo("output=Reconnecting handleGlitches=n/a handleMaxWakeGapMs=n/a"));
		}

		private static NativePcmSession Session()
		{
			try { return new NativePcmSession(); }
			catch (DllNotFoundException) { Assert.Ignore("Build the desktop VpePcm native library to run interop tests."); return null; }
		}
		[Test]
		public void AutomaticRoutesRespectComponentRolesAndPreserveUnknownIds()
		{
			var effect = ScriptableObject.CreateInstance<SoundEffectAsset>();
			var music = ScriptableObject.CreateInstance<MusicAsset>();
			var callout = ScriptableObject.CreateInstance<CalloutAsset>();
			try {
				Assert.That(SoundBuses.Resolve(music), Is.EqualTo(SoundBuses.Music));
				Assert.That(SoundBuses.Resolve(callout), Is.EqualTo(SoundBuses.Callouts));
				Assert.That(SoundBuses.Resolve(effect, SoundBuses.Rolling), Is.EqualTo(SoundBuses.Rolling));
				effect.BusId = "newer.route";
				Assert.That(SoundBuses.Resolve(effect, SoundBuses.Rolling), Is.EqualTo(SoundBuses.Rolling));
				Assert.That(effect.BusId, Is.EqualTo("newer.route"));
				effect.BusId = SoundBuses.Synthetic;
				Assert.That(SoundBuses.Resolve(effect, SoundBuses.Rolling), Is.EqualTo(SoundBuses.Synthetic));
			} finally { UnityEngine.Object.DestroyImmediate(effect); UnityEngine.Object.DestroyImmediate(music); UnityEngine.Object.DestroyImmediate(callout); }
		}
		[Test]
		public void ListenerPanFollowsTheSidewaysDirectionAndTheSpatialBlend()
		{
			Assert.That(PcmAudioRenderer.ListenerPan(new Vector3(1, 0, 0), 0, 1), Is.EqualTo(1).Within(1e-5f));
			Assert.That(PcmAudioRenderer.ListenerPan(new Vector3(-1, 0, 1), 0, 1), Is.EqualTo(-Mathf.Sqrt(.5f)).Within(1e-5f));
			Assert.That(PcmAudioRenderer.ListenerPan(new Vector3(0, 0, 2), 0, 1), Is.Zero.Within(1e-5f), "straight ahead is the middle");
			Assert.That(PcmAudioRenderer.ListenerPan(new Vector3(1, 0, 0), -1, .5f), Is.Zero.Within(1e-5f), "half 2D, half 3D");
			Assert.That(PcmAudioRenderer.ListenerPan(Vector3.zero, .25f, 1), Is.Zero.Within(1e-5f), "at the listener: no direction");
			Assert.That(PcmAudioRenderer.ListenerPan(new Vector3(1, 0, 0), 1, 1), Is.EqualTo(1).Within(1e-5f));
		}
		[Test]
		public void MechanicalSoundsPanFromTheListenerOnlyWhenAskedTo()
		{
			var mixer = new GameObject("mixer").AddComponent<PcmAudioRenderer>();
			var head = new GameObject("head").AddComponent<AudioListener>();
			var voice = new GameObject("voice").AddComponent<AudioSource>();
			try {
				voice.spatialBlend = 1; voice.panStereo = .3f;
				voice.transform.position = new Vector3(0, 0, 1); // ahead of the head
				head.transform.rotation = Quaternion.Euler(0, 90, 0); // the head turned right: the voice is on its left
				PcmAudioRenderer.ListenerOverride = head;
				PcmAudioRenderer.MechanicalPanFromListener = false;
				Assert.That(mixer.Pan(voice, 0), Is.EqualTo(.3f).Within(1e-5f), "without a playfield, the monitor's pan keeps the source's");
				PcmAudioRenderer.MechanicalPanFromListener = true;
				Assert.That(mixer.Pan(voice, 0), Is.EqualTo(-1).Within(1e-4f));
				Assert.That(mixer.Pan(voice, 1), Is.EqualTo(-1).Within(1e-4f));
				Assert.That(mixer.Pan(voice, SoundBuses.Index(SoundBuses.Music)), Is.EqualTo(.3f).Within(1e-5f), "other buses keep their own pan");
				head.transform.rotation = Quaternion.identity;
				Assert.That(mixer.Pan(voice, 0), Is.Zero.Within(1e-4f));
			} finally {
				PcmAudioRenderer.ListenerOverride = null;
				PcmAudioRenderer.MechanicalPanFromListener = false;
				UnityEngine.Object.DestroyImmediate(voice.gameObject); UnityEngine.Object.DestroyImmediate(head.gameObject); UnityEngine.Object.DestroyImmediate(mixer.gameObject);
			}
		}
		[Test]
		public void RomTakeoverCopiesRawDataAppliesGainOnceAndReleasesPlayback()
		{
			using var session = Session();
			using var source = new GainControlledAudioResourceSource { PlaybackGain = .5f };
			var bytes = new byte[64];
			for (int i = 1; i < bytes.Length; i += 2) bytes[i] = 64;
			using (var input = new PcmRomInput(session, source)) {
				Assert.That(source.PublishForPlayback(new PluginPcmFrame(bytes, PcmEncoding.Int16LittleEndian, 48000, 1, 32, 1)), Is.True);
				Array.Clear(bytes, 0, bytes.Length);
				var output = new float[16]; session.Render(output, 2, 48000, false);
				foreach (var value in output) Assert.That(value, Is.EqualTo(.25f).Within(.00001f));
				source.PlaybackGain = 0;
				source.Publish(new PluginPcmFrame(bytes, PcmEncoding.Int16LittleEndian, 48000, 1, 32, 2));
				session.Render(output, 2, 48000, false);
				foreach (var value in output) Assert.That(value, Is.Zero, "mute also silences samples queued before the gain change");
			}
			Assert.That(source.PlaybackReplaced, Is.False);
		}
		[Test]
		public void RomOwnershipConflictAndFormatChangeFailWithoutDuplicatePlayback()
		{
			using var session = Session();
			using var source = new GainControlledAudioResourceSource();
			using (var legacy = new AudioResourceSource()) Assert.Throws<InvalidOperationException>(() => new PcmRomInput(session, legacy), "unknown gain must preserve legacy playback, including saved mute");
			using (source.AcquirePlayback("external")) {
				Assert.Throws<InvalidOperationException>(() => new PcmRomInput(session, source));
				Assert.That(source.HasSubscribers, Is.False, "failed takeover must release its subscription");
			}
			using (var input = new PcmRomInput(session, source)) {
				source.Publish(new PluginPcmFrame(new byte[32], PcmEncoding.Int16LittleEndian, 48000, 1, 16, 1));
				source.Publish(new PluginPcmFrame(new byte[64], PcmEncoding.Int16LittleEndian, 48000, 2, 16, 2));
				Assert.That(input.Fault, Does.Contain("format"));
			}
			Assert.That(source.PlaybackReplaced, Is.False);
		}
		[Test]
		public void LegacyMetadataKeepsAutomaticRouting()
		{
			var data = PackageApi.Packer.Unpack<SoundAssetMetaPackable>(PackageApi.Packer.Pack(new { ClipRefs = Array.Empty<string>(), InstanceId = 7 }));
			Assert.That(data.RoutingVersion, Is.Zero);
			Assert.That(string.IsNullOrEmpty(data.BusId), Is.True);
		}
		[Test]
		public void ADeviceThatIsntThereDoesNotOpen()
		{
			var none = PcmAudioRenderer.CanOpenOutputAsync(null);
			var missing = PcmAudioRenderer.CanOpenOutputAsync("{0.0.0.00000000}.{vpe-test-missing-device}");
			Assert.That(none.Wait(10000) && missing.Wait(10000), Is.True, "tried in time");
			Assert.That(none.Result, Is.False);
			Assert.That(missing.Result, Is.False);
		}
	}
}
