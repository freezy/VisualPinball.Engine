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
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.InputSystem;
using VisualPinball.Engine.Common;
using VisualPinball.Unity.Editor;
using Object = UnityEngine.Object;
using VisualPinball.Unity.Simulation;

namespace VisualPinball.Unity.Test
{
	public class MechanicalSoundTests
	{
		[Test]
		public void RegisteredSolenoidAcceptsWireChangesAndPublishesCoilStatus() {
			var obj = new GameObject("Wired solenoid test");
			obj.SetActive(false);
			try {
				var player = obj.AddComponent<Player>();
				var component = obj.AddComponent<SolenoidComponent>();
				player.Register(new SolenoidApi(null), component);
				var wireDevice = player.WireDevice(component);
				Assert.That(wireDevice, Is.Not.Null, "registration must expose the advertised wire destination");
				var coil = (DeviceCoil)player.Coil(component, SolenoidComponent.CoilItem);
				var states = new List<bool>();
				coil.CoilStatusChanged += (_, e) => states.Add(e.IsEnergized);
				var wire = wireDevice.Wire(SolenoidComponent.CoilItem);
				Assert.That(wire, Is.SameAs(coil));
				wire.OnChange(true);
				wire.OnChange(false);
				Assert.That(states, Is.EqualTo(new[] { true, false }), "coil sounds must see wire transitions");
				Assert.That(coil.IsEnabled, Is.False);
			}
			finally { Object.DestroyImmediate(obj); }
		}

		[Test]
		public void InputSoundInspectorFallbackDoesNotLeaveInputAssetsAlive() {
			var read = typeof(InputActionSoundInspector).GetMethod("GetActionNames", BindingFlags.Static | BindingFlags.NonPublic);
			var before = Resources.FindObjectsOfTypeAll<InputActionAsset>().Length;
			for (var i = 0; i < 10; i++) {
				var choices = (string[])read.Invoke(null, new object[] { null });
				Assert.That(choices, Does.Contain(InputConstants.ActionStartGame));
				Assert.That(Resources.FindObjectsOfTypeAll<InputActionAsset>(), Has.Length.EqualTo(before));
			}
		}

		[Test]
		public void InputSoundInspectorPreservesSharedBindingsAndCanonicalizesChoices() {
			var asset = ScriptableObject.CreateInstance<InputActionAsset>();
			try {
				var map = asset.AddActionMap(InputConstants.MapCabinetSwitches);
				map.AddAction(InputConstants.ActionCoinDoorBack);
				map.AddAction(InputConstants.ActionCoinDoorCancel);
				var read = typeof(InputActionSoundInspector).GetMethod("GetActionNames", BindingFlags.Static | BindingFlags.NonPublic);
				var choices = (string[])read.Invoke(null, new object[] { asset });
				Assert.That(choices, Is.EqualTo(new[] { InputConstants.ActionCoinDoorCancel }));
				Assert.That(asset != null, Is.True, "resource-owned bindings must not be destroyed");
				Assert.That(map.actions, Has.Count.EqualTo(2));
			}
			finally { Object.DestroyImmediate(asset); }
		}

		[Test]
		public void NativeInputObserversWorkWithoutGamelogicAndDoNotRepeatHeldPresses() {
			var obj = new GameObject("Input observer test");
			obj.SetActive(false);
			using (var simulation = new SimulationThread(obj.AddComponent<PhysicsEngine>(), null, null)) {
				try {
					var observed = new List<bool>();
					simulation.MainThreadInputObserver = (action, pressed) =>
					{
						if (action == VisualPinball.Engine.Common.InputConstants.ActionInsertCoin1)
							observed.Add(pressed);
					};
					foreach (var value in new[] { 1f, 1f, 0f, 1f })
						simulation.EnqueueInputEvent(new NativeInputApi.InputEvent
						{
							EventType = (int)NativeInputApi.InputEventType.Action,
							Action = (int)NativeInputApi.InputAction.CoinInsert1,
							Value = value
						});
					Invoke(simulation, "ProcessInputEvents");
					simulation.FlushMainThreadInputDispatch();
					Assert.That(observed, Is.EqualTo(new[] { true, false, true }));
					observed.Clear();
					simulation.EnqueueInputEvent(new NativeInputApi.InputEvent
					{
						EventType = (int)NativeInputApi.InputEventType.Action,
						Action = (int)NativeInputApi.InputAction.CoinInsert1,
						Value = 0
					});
					Invoke(simulation, "ProcessInputEvents");
					simulation.ResetInputNotifications(false);
					simulation.FlushMainThreadInputDispatch();
					Assert.That(observed, Is.EqualTo(new[] { false }), "backend changes rearm without replaying queued presses");
				}
				finally { Object.DestroyImmediate(obj); }
			}
		}

		[TestCase(MultiPlayMode.PlayInParallel)]
		[TestCase(MultiPlayMode.DoNotPlay)]
		[TestCase(MultiPlayMode.StopPrevious)]
		[TestCase(MultiPlayMode.FadeOutPrevious)]
		public void FlipperAttackAndUpRemainIndependentLayers(MultiPlayMode mode) {
			var obj = new GameObject("Layered flipper sound");
			var attack = ScriptableObject.CreateInstance<SoundEffectAsset>();
			var up = ScriptableObject.CreateInstance<SoundEffectAsset>();
			var clip = AudioClip.Create("Flipper test", 44100, 1, 44100, false);
			try {
				attack.Clips = new[] { clip };
				up.Clips = new[] { clip };
				var sound = obj.AddComponent<MechanicalSoundTestFlipper>();
				sound.MultiPlayMode = mode;
				sound.PlayLayers(attack, up);
				Assert.That(obj.GetComponents<AudioSource>(), Is.Empty, "mechanical sounds must use pooled voices instead of adding AudioSource components to the emitter");
				Assert.That(sound.ActiveVoiceCount, Is.EqualTo(2));
				Assert.That(sound.GetActiveAudioSource(0).isPlaying, Is.True);
				Assert.That(sound.GetActiveAudioSource(1).isPlaying, Is.True);
			}
			finally {
				Object.DestroyImmediate(obj);
				Object.DestroyImmediate(attack);
				Object.DestroyImmediate(up);
				Object.DestroyImmediate(clip);
			}
		}

		[Test]
		public void CooldownsBelongToOwnerAndBankAndSurvivePlaybackInstances() {
			var first = ScriptableObject.CreateInstance<SoundEffectAsset>();
			var second = ScriptableObject.CreateInstance<SoundEffectAsset>();
			try {
				var a = new SoundPlaybackContext();
				var b = new SoundPlaybackContext();
				Assert.That(a.TryStart(first, 1, .02f), Is.True);
				Assert.That(a.TryStart(first, 1.001f, .02f), Is.False);
				Assert.That(b.TryStart(first, 1.001f, .02f), Is.True);
				Assert.That(a.TryStart(second, 1.001f, .02f), Is.True);
				Assert.That(a.TryStart(first, 1.021f, .02f), Is.True);
				Assert.That(a.TryStart(first, 1.021f, 0), Is.True, "zero cooldown preserves repeated pulses");
				Assert.That(a.TryStart(first, 0, .02f), Is.True, "a reset clock must not suppress the next game");
			}
			finally { Object.DestroyImmediate(first); Object.DestroyImmediate(second); }
		}

		[TestCase(50, 70, false)]
		[TestCase(50.001f, 70, true)]
		[TestCase(-50, -70, false)]
		[TestCase(-50.001f, -70, true)]
		[TestCase(95, 70, true)]
		[TestCase(-95, -70, true)]
		public void ReflipThresholdIsStrictAndSymmetric(float angle, float end, bool expected) {
			Assert.That(FlipperSoundComponent.IsReflip(angle, 0, end, 20), Is.EqualTo(expected));
		}

		[TestCase(115, 120, false)]
		[TestCase(114.999f, 120, true)]
		[TestCase(-115, -120, false)]
		[TestCase(-114.999f, -120, true)]
		[TestCase(126, 120, false)]
		[TestCase(-126, -120, false)]
		public void ReleaseThresholdIsStrictAndSymmetric(float angle, float start, bool expected) {
			Assert.That(FlipperSoundComponent.HasReleaseTravel(angle, start, 0, 5), Is.EqualTo(expected));
		}

		[Test]
		public void NewSoundConfigurationUsesDerivedPackingThroughInterface() {
			var obj = new GameObject("Sounds");
			try {
				var motor = obj.AddComponent<PinballEventSoundComponent>();
				motor.EventName = "Mech Speed";
				motor.Threshold = 3;
				motor.Comparison = SoundEventComparison.LessThan;
				motor.Volume = .4f;
				var bytes = ((IPackable)motor).Pack();
				motor.EventName = "";
				motor.Threshold = 0;
				motor.Volume = 1;
				((IPackable)motor).Unpack(bytes);
				Assert.That(motor.EventName, Is.EqualTo("Mech Speed"));
				Assert.That(motor.Threshold, Is.EqualTo(3));
				Assert.That(motor.Comparison, Is.EqualTo(SoundEventComparison.LessThan));
				Assert.That(motor.Volume, Is.EqualTo(.4f));
				var flipper = obj.AddComponent<FlipperSoundComponent>();
				flipper.ReflipDegrees = 17;
				flipper.AttackGain = new Vector2(.2f, .7f);
				flipper.MultiPlayMode = MultiPlayMode.StopPrevious;
				bytes = ((IPackable)flipper).Pack();
				flipper.ReflipDegrees = 0;
				flipper.AttackGain = Vector2.zero;
				((IPackable)flipper).Unpack(bytes);
				Assert.That(flipper.ReflipDegrees, Is.EqualTo(17));
				Assert.That(flipper.AttackGain, Is.EqualTo(new Vector2(.2f, .7f)));
				Assert.That(flipper.MultiPlayMode, Is.EqualTo(MultiPlayMode.StopPrevious));
			}
			finally { Object.DestroyImmediate(obj); }
		}

		[UnityTest]
		public IEnumerator MotorLoopRestartsInsideBankCooldown() => MotorRestartInsideBankCooldown(true, MultiPlayMode.PlayInParallel);

		[UnityTest]
		public IEnumerator MotorLoopRestartsWithDoNotPlay() => MotorRestartInsideBankCooldown(true, MultiPlayMode.DoNotPlay);

		[UnityTest]
		public IEnumerator MotorLoopRestartsWithStopPrevious() => MotorRestartInsideBankCooldown(true, MultiPlayMode.StopPrevious);

		[UnityTest]
		public IEnumerator MotorLoopRestartsWithFadeOutPrevious() => MotorRestartInsideBankCooldown(true, MultiPlayMode.FadeOutPrevious);

		[UnityTest]
		public IEnumerator MotorOneShotKeepsBankCooldown() => MotorRestartInsideBankCooldown(false, MultiPlayMode.PlayInParallel);

		private IEnumerator MotorRestartInsideBankCooldown(bool loop, MultiPlayMode mode) {
			var obj = new GameObject("Motor loop cooldown test");
			var asset = ScriptableObject.CreateInstance<SoundEffectAsset>();
			var clip = AudioClip.Create("Motor test", 44100, 1, 44100, false);
			try {
				asset.Clips = new[] { clip };
				typeof(SoundEffectAsset).GetField("_loop", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(asset, loop);
				typeof(SoundEffectAsset).GetField("_cooldown", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(asset, .2f);
				var emitter = obj.AddComponent<MechanicalSoundTestEmitter>();
				var sound = obj.AddComponent<PinballEventSoundComponent>();
				sound.SoundAsset = asset;
				sound.MultiPlayMode = mode;
				sound.EventName = "Mech Speed";
				Invoke(sound, "OnEnableAfterAfterAwake");
				emitter.Emit(1);
				Assert.That(sound.IsPlayingOrRequestingSound(), Is.True, "initial sound must start");
				var firstSource = sound.GetActiveAudioSource(0);
				Assert.That(firstSource, Is.Not.Null);
				Assert.That(firstSource.isPlaying, Is.True);
				emitter.Emit(0);
				Assert.That(firstSource.isPlaying, Is.False, "the old pooled voice must stop immediately");
				Assert.That(firstSource.enabled, Is.False, "the old pooled voice must be returned to the pool");
				emitter.Emit(1);
				yield return null;
				Assert.That(sound.IsPlayingOrRequestingSound(), Is.EqualTo(loop), "loops resume without another predicate transition; one-shot cooldown remains enforced");
				Assert.That(sound.ActiveVoiceCount, Is.EqualTo(loop ? 1 : 0));
				if (loop) Assert.That(sound.GetActiveAudioSource(0).isPlaying, Is.True);
				emitter.Emit(2);
				Assert.That(sound.ActiveVoiceCount, Is.EqualTo(loop ? 1 : 0), "a held true predicate must not restart playback");
				var activeSource = sound.GetActiveAudioSource(0);
				emitter.Emit(0);
				yield return null;
				if (activeSource != null) {
					Assert.That(activeSource.isPlaying, Is.False, "the final stop must stop its pooled voice");
					Assert.That(activeSource.enabled, Is.False, "the final stop must return its voice to the pool");
				}
				Assert.That(sound.ActiveVoiceCount, Is.Zero);
				Assert.That(sound.IsPlayingOrRequestingSound(), Is.False);
			}
			finally {
				Object.DestroyImmediate(obj);
				Object.DestroyImmediate(asset);
				Object.DestroyImmediate(clip);
			}
		}

		[Test]
		public void LoopCooldownStillDebouncesStartsWithoutAStop() {
			var obj = new GameObject("Uninterrupted loop cooldown test");
			var asset = ScriptableObject.CreateInstance<SoundEffectAsset>();
			var clip = AudioClip.Create("Loop test", 44100, 1, 44100, false);
			try {
				asset.Clips = new[] { clip };
				typeof(SoundEffectAsset).GetField("_loop", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(asset, true);
				typeof(SoundEffectAsset).GetField("_cooldown", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(asset, .2f);
				var sound = obj.AddComponent<MechanicalSoundTestPlayer>();
				sound.SoundAsset = asset;
				sound.Play();
				sound.Play();
				Assert.That(sound.ActiveVoiceCount, Is.EqualTo(1), "without a stop, loop starts must still respect bank cooldown");
			}
			finally {
				Object.DestroyImmediate(obj);
				Object.DestroyImmediate(asset);
				Object.DestroyImmediate(clip);
			}
		}

		[TestCase(false, 0)]
		[TestCase(true, 1)]
		public void LateMotorSubscriberOnlyResumesLoops(bool loop, int initialStarts)
		{
			var obj = new GameObject("Motor subscription");
			var asset = ScriptableObject.CreateInstance<SoundEffectAsset>();
			try {
				SetPrivateField(asset, "_loop", loop);
				obj.AddComponent<MotionControllerComponent>();
				var api = new MotionControllerApi(obj);
				var sound = obj.AddComponent<MechanicalSoundTestListener>();
				sound.SoundAsset = asset;
				sound.EventName = MotionControllerComponent.MovingEvent;
				sound.Comparison = SoundEventComparison.LessThan;
				sound.Threshold = 0.5f;
				Invoke(sound, "OnEnableAfterAfterAwake");
				Assert.That(sound.Starts, Is.EqualTo(initialStarts), "initial rest is not a stop transition");
				api.MoveTo(0.5f);
				api.SnapTo(0);
				Assert.That(sound.Starts, Is.EqualTo(initialStarts + 1), "a real stop must play");
				Invoke(sound, "OnDisable");
				Invoke(sound, "OnEnableAfterAfterAwake");
				Assert.That(sound.Starts, Is.EqualTo(2 * initialStarts + 1));
			} finally {
				Object.DestroyImmediate(obj);
				Object.DestroyImmediate(asset);
			}
		}

		[Test]
		public void MotorBindsUniquelyAndKeepsPredicateActiveAfterFinitePlayback() {
			var obj = new GameObject("Motor");
			try {
				var emitter = obj.AddComponent<MechanicalSoundTestEmitter>();
				var sound = obj.AddComponent<MechanicalSoundTestListener>();
				sound.EventName = "Mech Speed";
				Invoke(sound, "OnEnableAfterAfterAwake");
				foreach (var speed in new[] { 0f, 1f, 2f, 0f, -1f, 1f })
					emitter.Emit(speed);
				Assert.That(sound.Starts, Is.EqualTo(2));
				emitter.Emit(3);
				Assert.That(sound.Starts, Is.EqualTo(2), "completion of a finite sample does not rearm the predicate");
				Invoke(sound, "OnDisable");
				emitter.Emit(0);
				emitter.Emit(1);
				Assert.That(sound.Starts, Is.EqualTo(2), "disabled listeners must unsubscribe");
				Invoke(sound, "OnEnableAfterAfterAwake");
				emitter.Emit(1);
				Assert.That(sound.Starts, Is.EqualTo(3));
				Invoke(sound, "OnDisable");
			}
			finally { Object.DestroyImmediate(obj); }
		}

		[Test]
		public void PooledMechanicalAndPositionalHitsAllocateZeroBytesAndZeroSourcesAfterWarmUp()
		{
			var obj = new GameObject("Pooled hit allocation test");
			var asset = ScriptableObject.CreateInstance<SoundEffectAsset>();
			var clip = AudioClip.Create("Pooled hit clip", 44100, 1, 44100, false);
			try {
				asset.Clips = new[] { clip };
				SetPrivateField(asset, "_type", SoundEffectType.Mechanical);
				SetPrivateField(asset, "_cooldown", 0f);
				var sound = obj.AddComponent<MechanicalSoundTestPlayer>();
				sound.SoundAsset = asset;
				sound.MultiPlayMode = MultiPlayMode.PlayInParallel;
				Invoke(sound, "OnEnableAfterAfterAwake");

				var manager = sound.GetOrCreateVoiceManager();
				manager.WarmUp(220);

				// Warm up internal dictionaries, lists, and voice pool across 200 overlapping hits.
				var warmupImpact = new SoundEffectPlayback {
					Clip = clip,
					Position = new Vector3(1f, 2f, 3f),
					Pitch = 1.1f,
					BypassCooldown = true,
				};
				for (var i = 0; i < 100; i++) {
					sound.Play();
					sound.PlayImpact(asset, 0.8f, warmupImpact);
				}
				manager.Tick(0.016f);
				sound.StopAll(false);
				Assert.That(sound.ActiveVoiceCount, Is.Zero);
				Assert.That(manager.ActiveVoiceCount, Is.Zero);

				var createdBefore = manager.TotalCreatedAudioSources;
				var destroyedBefore = manager.TotalDestroyedAudioSources;
				var allocBeforeHits = GC.GetAllocatedBytesForCurrentThread();

				for (var i = 0; i < 100; i++) {
					sound.Play();
					sound.PlayImpact(asset, 0.8f, new SoundEffectPlayback {
						Clip = clip,
						Position = new Vector3(i * 0.01f, 0.5f, -i * 0.02f),
						Pitch = 1f,
						BypassCooldown = true,
					});
				}

				var allocAfterHits = GC.GetAllocatedBytesForCurrentThread();
				var activeAfterHits = manager.ActiveVoiceCount;
				var allocBeforeTick = GC.GetAllocatedBytesForCurrentThread();
				for (var frame = 0; frame < 10; frame++) {
					manager.Tick(0.016f);
				}
				var allocAfterTick = GC.GetAllocatedBytesForCurrentThread();
				var activeBeforeStop = manager.ActiveVoiceCount;
				var allocBeforeStop = GC.GetAllocatedBytesForCurrentThread();
				sound.StopAll(false);
				var allocAfterStop = GC.GetAllocatedBytesForCurrentThread();

				Assert.That(activeAfterHits, Is.EqualTo(200), "all 200 overlapping hits must be active simultaneously");
				Assert.That(activeBeforeStop, Is.EqualTo(200), "all 200 overlapping hits must still be active before StopAll");
				Assert.That(sound.ActiveVoiceCount, Is.Zero);
				Assert.That(manager.ActiveVoiceCount, Is.Zero);
				Assert.That(allocAfterHits - allocBeforeHits, Is.Zero, "200 overlapping mechanical + positional hits must allocate 0 B after warm-up");
				Assert.That(allocAfterTick - allocBeforeTick, Is.Zero, "SoundVoiceManager.Tick must allocate 0 B per frame");
				Assert.That(allocAfterStop - allocBeforeStop, Is.Zero, "Stopping 200 pooled voices must allocate 0 B");
				Assert.That(manager.TotalCreatedAudioSources, Is.EqualTo(createdBefore), "0 runtime AddComponent<AudioSource> after pool warm-up");
				Assert.That(manager.TotalDestroyedAudioSources, Is.EqualTo(destroyedBefore), "0 runtime Destroy after pool warm-up");
				Assert.That(obj.GetComponents<AudioSource>(), Is.Empty);

				// Also verify MechanicalSoundGain register/update/unregister allocates 0 B in steady state on pooled sources.
				var oldGain = MechanicalSoundGain.Gain;
				MechanicalSoundGain.Gain = 0.75f;
				try {
					var pooledSources = new AudioSource[200];
					for (var i = 0; i < 200; i++) {
						sound.Play();
						pooledSources[i] = sound.GetActiveAudioSource(i);
					}
					for (var i = 0; i < 200; i++) {
						MechanicalSoundGain.Register(pooledSources[i]);
						MechanicalSoundGain.SetAuthoredLevel(pooledSources[i], 0.5f);
						MechanicalSoundGain.Unregister(pooledSources[i]);
					}
					var gainAllocBefore = GC.GetAllocatedBytesForCurrentThread();
					for (var i = 0; i < 200; i++) {
						MechanicalSoundGain.Register(pooledSources[i]);
						MechanicalSoundGain.SetAuthoredLevel(pooledSources[i], 0.5f);
						MechanicalSoundGain.Unregister(pooledSources[i]);
					}
					var gainAllocAfter = GC.GetAllocatedBytesForCurrentThread();
					Assert.That(gainAllocAfter - gainAllocBefore, Is.Zero, "MechanicalSoundGain steady-state register/set/unregister on pooled sources must allocate 0 B");
					sound.StopAll(false);
				}
				finally {
					MechanicalSoundGain.Gain = oldGain;
				}

				// Verify non-positional voice follows owner transform while positional impact stays fixed.
				obj.transform.position = new Vector3(1f, 0f, 2f);
				sound.Play();
				var impactPos = new Vector3(5f, 1f, -3f);
				sound.PlayImpact(asset, 1f, new SoundEffectPlayback {
					Clip = clip,
					Position = impactPos,
					Pitch = 1f,
					BypassCooldown = true,
				});
				var followSource = sound.GetActiveAudioSource(0);
				var impactSource = sound.GetActiveAudioSource(1);
				Assert.That(followSource.transform.position, Is.EqualTo(new Vector3(1f, 0f, 2f)));
				Assert.That(impactSource.transform.position, Is.EqualTo(impactPos));
				Assert.That(followSource.spatialBlend, Is.EqualTo(1f));
				Assert.That(impactSource.spatialBlend, Is.EqualTo(1f));

				obj.transform.position = new Vector3(4f, 0.5f, 6f);
				manager.SyncFollowPositions();
				Assert.That(followSource.transform.position, Is.EqualTo(new Vector3(4f, 0.5f, 6f)));
				Assert.That(impactSource.transform.position, Is.EqualTo(impactPos));
			}
			finally {
				Object.DestroyImmediate(obj);
				Object.DestroyImmediate(asset);
				Object.DestroyImmediate(clip);
			}
		}

		[Test]
		public void MultiPlayModesPreserveAllFourOverlapPolicies()
		{
			var obj = new GameObject("MultiPlayMode test");
			var asset = ScriptableObject.CreateInstance<SoundEffectAsset>();
			var clipA = AudioClip.Create("MultiPlayMode clip A", 44100, 1, 44100, false);
			var clipB = AudioClip.Create("MultiPlayMode clip B", 44100, 1, 44100, false);
			try {
				asset.Clips = new[] { clipA, clipB };
				SetPrivateField(asset, "_loop", true);
				SetPrivateField(asset, "_cooldown", 0f);
				SetPrivateField(asset, "_fadeOutTime", 0.5f);
				var sound = obj.AddComponent<MechanicalSoundTestPlayer>();
				sound.SoundAsset = asset;
				var manager = sound.GetOrCreateVoiceManager();

				// PlayInParallel
				sound.MultiPlayMode = MultiPlayMode.PlayInParallel;
				sound.Play();
				sound.Play();
				Assert.That(sound.ActiveVoiceCount, Is.EqualTo(2));
				sound.StopAll(false);

				// DoNotPlay
				sound.MultiPlayMode = MultiPlayMode.DoNotPlay;
				sound.Play();
				var firstHandle = sound.GetActiveVoiceHandle(0);
				var first = sound.GetActiveAudioSource(0);
				sound.Play();
				Assert.That(sound.ActiveVoiceCount, Is.EqualTo(1));
				Assert.That(sound.GetActiveVoiceHandle(0), Is.EqualTo(firstHandle));
				Assert.That(sound.GetActiveAudioSource(0), Is.SameAs(first));
				sound.StopAll(false);

				// StopPrevious
				sound.MultiPlayMode = MultiPlayMode.StopPrevious;
				sound.Play();
				var previousHandle = sound.GetActiveVoiceHandle(0);
				var previousSource = sound.GetActiveAudioSource(0);
				var previousClip = previousSource.clip;
				sound.Play();
				Assert.That(manager.IsVoiceActive(previousHandle), Is.False, "previous voice handle must be invalidated immediately");
				Assert.That(sound.ActiveVoiceCount, Is.EqualTo(1));
				var replacementSource = sound.GetActiveAudioSource(0);
				Assert.That(replacementSource, Is.SameAs(previousSource), "stopped pooled AudioSource should be reused immediately");
				Assert.That(replacementSource.isPlaying, Is.True);
				Assert.That(replacementSource.clip, Is.Not.SameAs(previousClip), "replacement voice must play the newly selected clip");
				sound.StopAll(false);

				// FadeOutPrevious
				sound.MultiPlayMode = MultiPlayMode.FadeOutPrevious;
				sound.Play();
				var fadingHandle = sound.GetActiveVoiceHandle(0);
				var fading = sound.GetActiveAudioSource(0);
				sound.Play();
				Assert.That(sound.ActiveVoiceCount, Is.EqualTo(2), "previous voice must remain active while fading out");
				manager.Tick(0.25f);
				Assert.That(fading.volume, Is.EqualTo(0.5f).Within(0.01f));
				// Another FadeOutPrevious trigger must not reset the already-fading voice's fade-out progress.
				sound.Play();
				manager.Tick(0.26f);
				Assert.That(manager.IsVoiceActive(fadingHandle), Is.False, "already-fading voice must finish on its original fade schedule");
				Assert.That(fading.enabled, Is.False);
				sound.StopAll(false);
				Assert.That(sound.ActiveVoiceCount, Is.Zero);
			}
			finally {
				Object.DestroyImmediate(obj);
				Object.DestroyImmediate(asset);
				Object.DestroyImmediate(clipA);
				Object.DestroyImmediate(clipB);
			}
		}

		[Test]
		public void LoopFadePauseMutePitchAndUnloadSemanticsArePreserved()
		{
			var obj = new GameObject("Fade pause mute unload test");
			var asset = ScriptableObject.CreateInstance<SoundEffectAsset>();
			var clip = AudioClip.Create("Fade clip", 44100, 1, 44100, false);
			var oldListenerPause = AudioListener.pause;
			try {
				asset.Clips = new[] { clip };
				SetPrivateField(asset, "_loop", true);
				SetPrivateField(asset, "_cooldown", 0f);
				SetPrivateField(asset, "_fadeInTime", 1f);
				SetPrivateField(asset, "_fadeOutTime", 0.5f);
				SetPrivateField(asset, "_pitchRange", new Vector2(0.8f, 1.2f));
				SetPrivateField(asset, "_quadraticPitchVariation", true);

				var sound = obj.AddComponent<MechanicalSoundTestPlayer>();
				sound.SoundAsset = asset;
				sound.Volume = 0.8f;
				var manager = sound.GetOrCreateVoiceManager();

				sound.Play();
				var source = sound.GetActiveAudioSource(0);
				Assert.That(source, Is.Not.Null);
				Assert.That(source.volume, Is.EqualTo(0f).Within(0.0001f), "fading loop must start silent");
				Assert.That(source.pitch, Is.InRange(0.8f, 1.2f));

				// Advance halfway through fade-in.
				manager.Tick(0.5f);
				Assert.That(source.volume, Is.EqualTo(0.4f).Within(0.01f));

				// Pausing via AudioListener.pause with zero scaled deltaTime keeps voice alive and holds fade.
				AudioListener.pause = true;
				manager.Tick(0f);
				Assert.That(sound.ActiveVoiceCount, Is.EqualTo(1));
				Assert.That(source.volume, Is.EqualTo(0.4f).Within(0.01f));
				AudioListener.pause = false;

				// Pausing via SoundPlayback.Pause keeps the voice alive (not evicted by HasStopped) while scaled deltaTime advances fade.
				SoundPlayback.Pause(source);
				manager.Tick(0.25f);
				Assert.That(sound.ActiveVoiceCount, Is.EqualTo(1));
				Assert.That(source.volume, Is.EqualTo(0.6f).Within(0.01f));
				SoundPlayback.UnPause(source);

				// Finish fade-in.
				manager.Tick(0.25f);
				Assert.That(source.volume, Is.EqualTo(0.8f).Within(0.01f));

				// Explicit pitch multiplier on impact playback.
				SetPrivateField(asset, "_pitchRange", new Vector2(1f, 1f));
				SetPrivateField(asset, "_quadraticPitchVariation", false);
				sound.PlayImpact(asset, 0.5f, new SoundEffectPlayback {
					Clip = clip,
					Position = Vector3.zero,
					Pitch = 1.5f,
					BypassCooldown = true,
				});
				var pitchedSource = sound.GetActiveAudioSource(1);
				Assert.That(pitchedSource.pitch, Is.EqualTo(1.5f).Within(0.0001f));

				// Mute via AudioSource.mute does not kill the voice prematurely.
				source.mute = true;
				manager.Tick(0.016f);
				Assert.That(sound.ActiveVoiceCount, Is.EqualTo(2));

				// Disabling only the SoundComponent allows looping voices to fade out;
				// subsequently deactivating the emitter GameObject must silence the fading voice on the next tick.
				// (In EditMode, Unity does not auto-dispatch OnDisable/OnDestroy on non-ExecuteAlways MonoBehaviours.)
				sound.enabled = false;
				Invoke(sound, "OnDisable");
				Assert.That(sound.ActiveVoiceCount, Is.EqualTo(2), "disabling component alone should allow fade-out");
				obj.SetActive(false);
				manager.Tick(0.016f);
				Assert.That(sound.ActiveVoiceCount, Is.EqualTo(1), "deactivating emitter after disabling component must release attached follow voice while leaving positional impact independent");
				obj.SetActive(true);
				sound.enabled = true;
				sound.StopAll(false);

				// Deactivating the emitter GameObject while component is enabled must silence pooled voices immediately.
				sound.Play();
				Assert.That(sound.ActiveVoiceCount, Is.EqualTo(1));
				obj.SetActive(false);
				Invoke(sound, "OnDisable");
				Assert.That(sound.ActiveVoiceCount, Is.Zero, "deactivating emitter GameObject must stop voices immediately");
				obj.SetActive(true);

				// Start voice + fade-out, then destroy owner (table unload) -> must release immediately with cleared refs.
				sound.Play();
				var unloadSource = sound.GetActiveAudioSource(0);
				sound.StopAll(true);
				Assert.That(sound.ActiveVoiceCount, Is.EqualTo(1));
				Invoke(sound, "OnDestroy");
				Object.DestroyImmediate(obj);
				obj = null;
				Assert.That(manager.ActiveVoiceCount, Is.Zero, "destroying sound owner must immediately release active and fading voices");
				Assert.That(unloadSource.enabled, Is.False);
				Assert.That(unloadSource.clip, Is.Null);
				Assert.That(unloadSource.outputAudioMixerGroup, Is.Null);

				// Scene unload (manager destruction) must cleanly stop and release active voices.
				obj = new GameObject("Scene unload test");
				var sceneSound = obj.AddComponent<MechanicalSoundTestPlayer>();
				sceneSound.SoundAsset = asset;
				sceneSound.Play();
				Assert.That(sceneSound.IsPlayingOrRequestingSound(), Is.True);
				SoundVoiceManager.ShutdownAll();
				Assert.That(sceneSound.IsPlayingOrRequestingSound(), Is.False);
			}
			finally {
				AudioListener.pause = oldListenerPause;
				if (obj != null) Object.DestroyImmediate(obj);
				Object.DestroyImmediate(asset);
				Object.DestroyImmediate(clip);
			}
		}

		[Test]
		public void SoundComponentCachesPcmRendererAcrossHierarchyAndDisabledRendererRemoval()
		{
			var tableA = new GameObject("Table A");
			var tableB = new GameObject("Table B");
			var disabledHolder = new GameObject("Disabled Renderer Holder");
			var child = new GameObject("Bumper Sound");
			var asset = ScriptableObject.CreateInstance<SoundEffectAsset>();
			var clip = AudioClip.Create("PCM hierarchy test clip", 4410, 1, 44100, false);
			try {
				clip.SetData(new float[4410], 0);
				asset.Clips = new[] { clip };
				SetPrivateField(asset, "_type", SoundEffectType.Mechanical);
				SetPrivateField(asset, "_cooldown", 0f);

				var rendererA = tableA.AddComponent<PcmAudioRenderer>();
				var rendererB = tableB.AddComponent<PcmAudioRenderer>();
				child.transform.SetParent(tableA.transform, false);
				var sound = child.AddComponent<MechanicalSoundTestPlayer>();
				sound.SoundAsset = asset;
				sound.MultiPlayMode = MultiPlayMode.StopPrevious;
				Invoke(sound, "OnEnableAfterAfterAwake");

				Assert.That(sound.GetPcmRenderer(), Is.SameAs(rendererA));

				// Hierarchy change invalidates cached renderer.
				child.transform.SetParent(tableB.transform, false);
				Assert.That(sound.GetPcmRenderer(), Is.SameAs(rendererB));

				// Destroying a disabled child renderer beneath an ancestor renderer must invalidate the cache.
				disabledHolder.transform.SetParent(tableB.transform, false);
				var disabledChildRenderer = disabledHolder.AddComponent<PcmAudioRenderer>();
				disabledChildRenderer.enabled = false;
				child.transform.SetParent(disabledHolder.transform, false);
				Assert.That(sound.GetPcmRenderer(), Is.SameAs(disabledChildRenderer));
				Object.DestroyImmediate(disabledChildRenderer);
				Assert.That(sound.GetPcmRenderer(), Is.SameAs(rendererB), "destroying a disabled nearest renderer must refresh cache to ancestor");

				// Moving an ancestor subtree between renderer roots (while sound's immediate parent stays unchanged)
				// must refresh the cached renderer immediately, including detaching to null and reattaching.
				disabledHolder.transform.SetParent(tableA.transform, false);
				Assert.That(sound.GetPcmRenderer(), Is.SameAs(rendererA), "moving ancestor subtree to another renderer root must update cache");
				disabledHolder.transform.SetParent(null, false);
				Assert.That(sound.GetPcmRenderer(), Is.Null, "detaching ancestor subtree from renderer root must clear cache");
				disabledHolder.transform.SetParent(tableB.transform, false);
				Assert.That(sound.GetPcmRenderer(), Is.SameAs(rendererB), "reattaching detached ancestor subtree under a renderer root must resolve it");

				// Moving an ancestor subtree under a shared scene root (sibling renderers, renderer-free branch
				// to renderer branch, and outer renderer to nearer nested renderer) must also refresh.
				var sharedRoot = new GameObject("Shared Root");
				var plainBranch = new GameObject("Plain Branch");
				try {
					tableA.transform.SetParent(sharedRoot.transform, false);
					tableB.transform.SetParent(sharedRoot.transform, false);
					plainBranch.transform.SetParent(sharedRoot.transform, false);
					Assert.That(sound.GetPcmRenderer(), Is.SameAs(rendererB));

					disabledHolder.transform.SetParent(tableA.transform, false);
					Assert.That(sound.GetPcmRenderer(), Is.SameAs(rendererA), "moving ancestor subtree between sibling renderers under a shared root must update cache");

					disabledHolder.transform.SetParent(plainBranch.transform, false);
					Assert.That(sound.GetPcmRenderer(), Is.Null, "moving ancestor subtree to a renderer-free branch under the same root must clear cache");

					disabledHolder.transform.SetParent(tableB.transform, false);
					Assert.That(sound.GetPcmRenderer(), Is.SameAs(rendererB), "moving ancestor subtree from a renderer-free branch to a renderer under the same root must resolve it");

					var outerRenderer = sharedRoot.AddComponent<PcmAudioRenderer>();
					disabledHolder.transform.SetParent(plainBranch.transform, false);
					Assert.That(sound.GetPcmRenderer(), Is.SameAs(outerRenderer));
					disabledHolder.transform.SetParent(tableB.transform, false);
					Assert.That(sound.GetPcmRenderer(), Is.SameAs(rendererB), "moving ancestor subtree beneath a nearer nested renderer under the same root must update cache");
				}
				finally {
					tableA.transform.SetParent(null, false);
					tableB.transform.SetParent(null, false);
					Object.DestroyImmediate(plainBranch);
					Object.DestroyImmediate(sharedRoot);
				}

				// Renderer not ready -> falls back to Unity Reference playback.
				Assert.That(rendererB.IsReady, Is.False);
				sound.Play();
				var refSource = sound.GetActiveAudioSource(0);
				Assert.That(refSource, Is.Not.Null);
				Assert.That(SoundPlayback.IsCentralVoice(refSource), Is.False);
				Assert.That(refSource.isPlaying, Is.True);
				sound.StopAll(false);
			}
			finally {
				Object.DestroyImmediate(child);
				Object.DestroyImmediate(disabledHolder);
				Object.DestroyImmediate(tableA);
				Object.DestroyImmediate(tableB);
				Object.DestroyImmediate(asset);
				Object.DestroyImmediate(clip);
			}
		}

		[Test]
		public void CentralPcmRoutingSynchronizeZeroAllocationAndReadinessFallback()
		{
			NativePcmSession session;
			try {
				session = new NativePcmSession();
			} catch (DllNotFoundException) {
				Assert.Ignore("Build the desktop VpePcm native library to run central PCM pooling tests.");
				return;
			}

			var table = new GameObject("Central PCM Table");
			var child = new GameObject("Central PCM Bumper");
			var asset = ScriptableObject.CreateInstance<SoundEffectAsset>();
			var clip = AudioClip.Create("Central PCM clip", 4410, 1, 44100, false);
			try {
				var samples = new float[4410];
				for (var i = 0; i < samples.Length; i++) {
					samples[i] = 0.25f;
				}
				clip.SetData(samples, 0);
				asset.Clips = new[] { clip };
				asset.BusId = "future.unknown.bus";
				// SoundEffectAsset.cs.meta binds a default AudioMixerGroup in the Editor, which intentionally
				// forces Reference playback in PcmAudioRenderer.TryClip; clear it to test central PCM routing.
				SetPrivateField(asset, "_audioMixerGroup", null);
				SetPrivateField(asset, "_type", SoundEffectType.Mechanical);
				SetPrivateField(asset, "_cooldown", 0f);

				var renderer = table.AddComponent<PcmAudioRenderer>();
				child.transform.SetParent(table.transform, false);
				var sound = child.AddComponent<MechanicalSoundTestPlayer>();
				sound.SoundAsset = asset;
				sound.MultiPlayMode = MultiPlayMode.StopPrevious;
				Invoke(sound, "OnEnableAfterAfterAwake");

				var rendered = new float[64];
				session.Render(rendered, 2, 44100, false);
				SetPrivateField(renderer, "_session", session);
				session = null;
				Assert.That(renderer.IsReady, Is.True);

				var manager = sound.GetOrCreateVoiceManager();
				manager.WarmUp(8);

				// First play uploads clip naturally via TryClip, logs unknown bus once, and starts central PCM voice.
				sound.Play();
				var pcmSource = sound.GetActiveAudioSource(0);
				Assert.That(pcmSource, Is.Not.Null);
				Assert.That(
					SoundPlayback.IsCentralVoice(pcmSource),
					Is.True,
					$"ready PcmAudioRenderer must route pooled voice to central PCM (cached={sound.GetPcmRenderer() == renderer}, ready={renderer.IsReady}, bypassed={renderer.BypassedVoices}, mixer={pcmSource.outputAudioMixerGroup}, loadState={clip.loadState}, sourceActive={pcmSource.isActiveAndEnabled})"
				);
				Assert.That(SoundPlayback.IsPlaying(pcmSource), Is.True);
				Assert.That(pcmSource.isPlaying, Is.False, "central PCM voice must never also play through Unity");
				SoundPlayback.Synchronize(renderer);
				manager.Tick(0.016f);
				sound.StopAll(false);

				// Steady-state central PCM play + Synchronize + Tick + Stop (including repeated unknown BusId) must allocate 0 B.
				var allocBefore = GC.GetAllocatedBytesForCurrentThread();
				for (var i = 0; i < 20; i++) {
					sound.Play();
					SoundPlayback.Synchronize(renderer);
					manager.Tick(0.016f);
					sound.StopAll(false);
				}
				var allocAfter = GC.GetAllocatedBytesForCurrentThread();
				Assert.That(allocAfter - allocBefore, Is.Zero, "steady-state central PCM play/Synchronize/Tick/stop must allocate 0 B");

				// Readiness toggle back to not-ready -> falls back cleanly to Unity Reference.
				renderer.StopRouting();
				Assert.That(renderer.IsReady, Is.False);
				sound.Play();
				var fallbackSource = sound.GetActiveAudioSource(0);
				Assert.That(SoundPlayback.IsCentralVoice(fallbackSource), Is.False, "stopped PcmAudioRenderer must fall back to Unity Reference");
				Assert.That(fallbackSource.isPlaying, Is.True);
				sound.StopAll(false);
			}
			finally {
				session?.Dispose();
				Object.DestroyImmediate(child);
				Object.DestroyImmediate(table);
				Object.DestroyImmediate(asset);
				Object.DestroyImmediate(clip);
			}
		}

		private static void SetPrivateField(object target, string name, object value)
		{
			for (var type = target.GetType(); type != null; type = type.BaseType) {
				var field = type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
				if (field != null) {
					field.SetValue(target, value);
					return;
				}
			}
			throw new MissingFieldException(target.GetType().Name, name);
		}

		private static void Invoke(object target, string name) {
			for (var type = target.GetType(); type != null; type = type.BaseType) {
				var method = type.GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
				if (method != null) {
					method.Invoke(target, null);
					return;
				}
			}
			throw new MissingMethodException(name);
		}
	}

	public class MechanicalSoundTestEmitter : MonoBehaviour, IPinballEventEmitter
	{
		public PinballEvent[] Events => new[] { new PinballEvent("Mech Speed", PinballEventUnit.None) };
		public event EventHandler<PinballEventArgs> OnPinballEvent;
		public void Emit(float value) => OnPinballEvent?.Invoke(this, new PinballEventArgs("Mech Speed", value, PinballEventUnit.None));
	}

	public class MechanicalSoundTestListener : PinballEventSoundComponent
	{
		public int Starts;
		protected override void StartSound(SoundAsset asset, float gain = 1f) => Starts++;
	}

	public class MechanicalSoundTestPlayer : SoundComponent
	{
		public void Play() => StartSound();
		public void PlayImpact(SoundEffectAsset asset, float gain, SoundEffectPlayback playback) => StartImpactSound(asset, gain, playback);
		public void StopAll(bool allowFade) => StopAllSounds(allowFade);
	}

	public class MechanicalSoundTestFlipper : FlipperSoundComponent
	{
		public void PlayLayers(SoundEffectAsset attack, SoundEffectAsset up) {
			StartSound(attack);
			StartSound(up);
		}
	}
}
