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

// ReSharper disable InconsistentNaming

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using Unity.Burst;
using Unity.Collections;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;
using VisualPinball.Engine.VPT;
using VisualPinball.Unity.Collections;
using Object = UnityEngine.Object;

namespace VisualPinball.Unity.Test
{
	public class RollingSoundTests
	{
		[Test]
		public void VpxResponseMatchesIndependentReferenceAtEveryIntegerSpeed()
		{
			var row = new RollingSoundResponse { MinimumSpeed = 2, GainFactor = .00011f, GainExponent = 3, PitchMode = RollingPitchMode.QuadraticHertz, PitchFactor = 15, SpeedMode = RollingSpeedMode.IntegerHorizontal };
			for (var s = 0; s <= 140; s++) {
				Assert.That(row.Speed(new float3(s + .99f, 0, 70), 900), Is.EqualTo(s));
				Assert.That(row.Gain(s) * .5f * .8f, Is.EqualTo(s < 2 ? 0 : .000044 * s * s * s).Within(.00002));
				Assert.That(row.Pitch(s, 44100), Is.EqualTo(1 + 15.0 * s * s / 44100).Within(.00001));
				row.PitchMode = RollingPitchMode.LinearHertz; row.PitchFactor = 11000f / 59; row.PitchOrigin = 1;
				foreach (var offset in new[] { -4000, -1000 }) { row.PitchOffset = offset; Assert.That(row.Pitch(s, 44100), Is.EqualTo(1 + (offset + (s - 1) * 11000.0 / 59) / 44100).Within(.00001)); }
				row.PitchMode = RollingPitchMode.QuadraticHertz; row.PitchFactor = 15; row.PitchOffset = 0;
			}
		}

		[Test]
		public void TagsUseAssetIdentityAndNeverImplicitlyFallBackToSteel()
		{
			var steel = ScriptableObject.CreateInstance<BallSoundMaterialAsset>(); var ceramic = ScriptableObject.CreateInstance<BallSoundMaterialAsset>();
			var surface = ScriptableObject.CreateInstance<RollingSoundMaterialAsset>();
			try {
				var row = new RollingSoundResponse { BallMaterial = steel }; surface.Responses = new[] { row };
				Assert.That(surface.FindResponse(ceramic), Is.Null); Assert.That(surface.FindResponse(steel), Is.SameAs(row));
				surface.FallbackBallMaterial = steel; Assert.That(surface.FindResponse(ceramic), Is.SameAs(row));
			} finally { Object.DestroyImmediate(surface); Object.DestroyImmediate(steel); Object.DestroyImmediate(ceramic); }
		}

		[TestCase(0f, 0f, 1f, true)]
		[TestCase(1f, 0f, 0f, false)]
		[TestCase(0f, 0f, -1f, false)]
		public void GravitySelectsSupportAndRejectsSideWallsAndCovers(float x, float y, float z, bool support)
			=> Assert.That(RollingPhysics.IsSupport(new float3(x, y, z), new float3(0, 0, -1), 0, 0), Is.EqualTo(support));

		[Test]
		public void SupportRejectsRecedingSeparatedAndNonFiniteContacts()
		{
			Assert.That(RollingPhysics.IsSupport(new float3(0, 0, 1), new float3(0, 0, -1), 0, 1), Is.False);
			Assert.That(RollingPhysics.IsSupport(new float3(0, 0, 1), new float3(0, 0, -1), 30, 0), Is.False);
			Assert.That(RollingPhysics.IsSupport(new float3(float.NaN), new float3(0, 0, -1), 0, 0), Is.False);
		}

		[Test]
		public void ShortCrossingsRemainOrderedAndMissingSupportMutesImmediately()
		{
			using var ring = new RollingTransitionRing(1024, Allocator.Temp);
			var writable = ring;
			var ball = new RollingBallState { BallId = -7, Generation = 3 };
			var candidates = new NativeList<RollingCandidate>(16, Allocator.Temp);
			try {
				foreach (var surface in new[] { 1, 2, 3 }) {
					candidates.Clear(); candidates.Add(new RollingCandidate { Surface = surface, Weight = 1, Speed = 10 });
					RollingPhysics.Reduce(ref ball, ref candidates, surface * .004, ref writable);
				}
				Assert.That(ball.Surface, Is.EqualTo(3));
				Assert.That(ring.Cursors[1], Is.EqualTo(3));
				Assert.That(ring.Entries[1].From, Is.EqualTo(1)); Assert.That(ring.Entries[1].To, Is.EqualTo(2));
				candidates.Clear(); RollingPhysics.Reduce(ref ball, ref candidates, .013, ref writable);
				Assert.That(ball.Surface, Is.Zero); Assert.That(ball.Speed, Is.Zero); Assert.That(ball.ReservedSurface, Is.EqualTo(3));
				candidates.Add(new RollingCandidate { Surface = 3, Weight = 1, Speed = 10 }); RollingPhysics.Reduce(ref ball, ref candidates, .02, ref writable);
				Assert.That(ring.Cursors[1], Is.EqualTo(3), "a short seam must not replay the entry");
				candidates.Clear(); RollingPhysics.Reduce(ref ball, ref candidates, .05, ref writable);
				Assert.That(ball.ReservedSurface, Is.Zero); Assert.That(ring.Cursors[1], Is.EqualTo(4)); Assert.That(ring.Entries[3].Air, Is.True);
			} finally { candidates.Dispose(); }
		}

		[Test]
		public void SilentSupportIsDistinctFromAirAndHistoryCannotRetainAnAbsentWinner()
		{
			using var ring = new RollingTransitionRing(1024, Allocator.Temp); var writable = ring;
			var ball = new RollingBallState { BallId = 1, Surface = 5, ReservedSurface = 5, Supported = true, ReservedSupport = true };
			ball.History.Add(new RollingSample { Surface = 5, Weight = 100, Time = .001 });
			var candidates = new NativeList<RollingCandidate>(16, Allocator.Temp);
			try {
				candidates.Add(new RollingCandidate { Surface = 0, Weight = 1 });
				RollingPhysics.Reduce(ref ball, ref candidates, .002, ref writable);
				Assert.That(ball.ReservedSurface, Is.Zero); Assert.That(ring.Entries[0].From, Is.EqualTo(5)); Assert.That(ring.Entries[0].To, Is.Zero); Assert.That(ring.Entries[0].Air, Is.False);
			} finally { candidates.Dispose(); }
		}

		[Test]
		public void TransitionRingBoundsOverflowAndHonorsSnapshotWatermark()
		{
			using var ring = new RollingTransitionRing(4, Allocator.Temp); var writable = ring;
			for (var i = 0; i < 6; i++) writable.Push(new RollingTransition { BallId = i });
			Assert.That(ring.Cursors[2], Is.EqualTo(2)); var watermark = ring.Cursors[1];
			Assert.That(writable.TryPop(watermark, out var transition), Is.True); Assert.That(transition.BallId, Is.EqualTo(2));
			writable.Push(new RollingTransition { BallId = 6 });
			var ids = new List<int>(); while (writable.TryPop(watermark, out transition)) ids.Add(transition.BallId);
			Assert.That(ids, Is.EqualTo(new[] { 3, 4, 5 })); Assert.That(writable.TryPop(ring.Cursors[1], out transition), Is.True); Assert.That(transition.BallId, Is.EqualTo(6));
		}

		[TestCase(false)]
		[TestCase(true)]
		public void ContactObserverKeepsPhysicsUnchangedAndCaptureClearsSupport(bool frozen)
		{
			using var harness = new PhysicsStateHarness();
			var transforms = new NativeParallelHashMap<int, float4x4>(1, Allocator.Temp);
			var references = new ColliderReference(ref transforms, Allocator.Temp);
			var rolling = new RollingPhysicsState(4, 1024, Allocator.Temp);
			var contacts = new NativeList<ContactBufferElement>(Allocator.Temp);
			var candidates = new NativeList<RollingCandidate>(16, Allocator.Temp);
			var disabled = new NativeParallelHashSet<int>(1, Allocator.Temp);
			try {
				references.Add(new PlaneCollider(new float3(0, 0, 1), 0, new ColliderInfo { ItemId = 99, ItemType = ItemType.Playfield, RollingSurfaceId = 3 }));
				harness.SetStaticColliders(ref references);
				var state = harness.CreateState(); state.Rolling = rolling; state.DisabledCollisionItems = disabled; var playfieldObject = new GameObject("rolling test playfield");
				try { state.Env = new PhysicsEnv(0, playfieldObject.AddComponent<PlayfieldComponent>(), 1).ToStepEnv(); } finally { Object.DestroyImmediate(playfieldObject); }
				var ball = new BallState { Id = 1, Radius = 25, Mass = 1, Position = new float3(0, 0, 25), Velocity = new float3(10, 0, .1f), IsFrozen = frozen, AttachedMagnetId = 17 };
				harness.Balls[1] = ball; rolling.Balls[1] = new RollingBallState { BallId = 1, Generation = 2, Surface = 2, ReservedSurface = 2 };
				var evt = CollisionEventData.None; evt.SetCollider(0, false); evt.IsContact = true; evt.HitNormal = new float3(0, 0, 1);
				contacts.Add(new ContactBufferElement(1, evt) { FrictionVelocity = new float3(10, 0, 0) });
				RollingPhysics.Observe(ref state, ref contacts, ref candidates, .1f, .001);
				Assert.That(harness.Balls[1].Position, Is.EqualTo(ball.Position)); Assert.That(harness.Balls[1].Velocity, Is.EqualTo(ball.Velocity));
				Assert.That(rolling.Balls[1].Surface, Is.EqualTo(frozen ? 0 : 3)); Assert.That(rolling.Balls[1].Speed, Is.EqualTo(frozen ? 0 : 10));
				Assert.That(contacts[0].CollEvent.HitNormal, Is.EqualTo(evt.HitNormal));
			} finally { candidates.Dispose(); rolling.Dispose(); contacts.Dispose(); disabled.Dispose(); references.Dispose(); transforms.Dispose(); }
		}

		[Test]
		public void ColliderHeadersRoundTripTheirAcousticIdentity()
		{
			var info = new ColliderInfo { ItemId = 17, RollingSurfaceId = 25 }; var header = new ColliderHeader(); header.Init(info, ColliderType.Triangle);
			Assert.That(header.ColliderInfo.RollingSurfaceId, Is.EqualTo(25)); var other = header; other.RollingSurfaceId = 26;
			Assert.That(header, Is.Not.EqualTo(other)); Assert.That(header.GetHashCode(), Is.Not.EqualTo(other.GetHashCode()));
		}
		[Test]
		public void RendererOwnsMoreThanThirtyTwoBallsWithoutRestartingLoopsOrResurrectingMute()
		{
			var root = new GameObject("rolling voices"); var context = new PhysicsEngineContext();
			var material = ScriptableObject.CreateInstance<RollingSoundMaterialAsset>(); var tag = ScriptableObject.CreateInstance<BallSoundMaterialAsset>();
			var bank = ScriptableObject.CreateInstance<SoundEffectAsset>(); var clip = AudioClip.Create("steel", 44100, 1, 44100, false);
			var gain = MechanicalSoundGain.Gain;
			try {
				bank.Clips = new[] { clip }; typeof(SoundEffectAsset).GetField("_loop", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).SetValue(bank, true);
				material.Responses = new[] { new RollingSoundResponse { BallMaterial = tag, Loop = bank } };
				var renderer = root.AddComponent<RollingSoundComponent>(); renderer.DefaultBallMaterial = tag; renderer.Prepare(context);
				var surface = new GameObject("surface"); surface.transform.SetParent(root.transform, false); var setting = surface.AddComponent<RollingSoundSurfaceComponent>(); setting.Mode = RollingSurfaceMode.Override; setting.Material = material;
				var surfaceId = RollingSoundComponent.SurfaceId(setting, null);
				for (var i = 0; i < 64; i++) {
					var go = new GameObject("ball"); go.transform.SetParent(root.transform, false); var ball = go.AddComponent<BallComponent>();
					context.BallComponents[ball.Id] = ball; context.RollingGenerations[ball.Id] = 1;
					context.Rolling.Balls[ball.Id] = new RollingBallState { BallId = ball.Id, Generation = 1, Surface = surfaceId, ReservedSurface = surfaceId, Speed = 10, Velocity = new float3(10, 0, 0) };
				}
				renderer.Capture(); renderer.Apply(); Assert.That(renderer.LoopStarts, Is.EqualTo(64));
				MechanicalSoundGain.Gain = 0;
				for (var frame = 0; frame < 20; frame++) { renderer.Capture(); renderer.Apply(); renderer.UpdateVoices(.016f); }
				Assert.That(renderer.LoopStarts, Is.EqualTo(64));
				var sources = root.GetComponentsInChildren<AudioSource>(); Assert.That(sources, Has.Length.EqualTo(64));
				Assert.That(sources.All(source => source.volume == 0), Is.True);
				var first = context.BallComponents.First().Key; renderer.ForgetBall(first); context.BallComponents.Remove(first); context.RollingGenerations.Remove(first); context.Rolling.Balls.Remove(first);
				renderer.Capture(); renderer.Apply(); Assert.That(root.GetComponentsInChildren<AudioSource>(), Has.Length.EqualTo(63));
			} finally { Object.DestroyImmediate(root); context.Rolling.Dispose(); Object.DestroyImmediate(material); Object.DestroyImmediate(tag); Object.DestroyImmediate(bank); Object.DestroyImmediate(clip); MechanicalSoundGain.Gain = gain; }
		}

		[Test]
		public void PooledRollingBankTransitionsAndBoundaryOneShotsAllocateZeroBytesAndZeroSourcesAfterWarmUp()
		{
			var tableRoot = new GameObject("pooled rolling table");
			var root = new GameObject("pooled rolling voices");
			root.transform.SetParent(tableRoot.transform, false);
			var context = new PhysicsEngineContext();
			var wood = ScriptableObject.CreateInstance<RollingSoundMaterialAsset>();
			var ramp = ScriptableObject.CreateInstance<RollingSoundMaterialAsset>();
			var tag = ScriptableObject.CreateInstance<BallSoundMaterialAsset>();
			var woodLoop = ScriptableObject.CreateInstance<SoundEffectAsset>();
			var rampLoop = ScriptableObject.CreateInstance<SoundEffectAsset>();
			var enterBank = ScriptableObject.CreateInstance<SoundEffectAsset>();
			var exitBank = ScriptableObject.CreateInstance<SoundEffectAsset>();
			var clip = AudioClip.Create("rolling pool clip", 44100, 1, 44100, false);
			var gain = MechanicalSoundGain.Gain;
			try {
				MechanicalSoundGain.Gain = 1;
				woodLoop.Clips = new[] { clip };
				rampLoop.Clips = new[] { clip };
				enterBank.Clips = new[] { clip };
				exitBank.Clips = new[] { clip };
				var loopField = typeof(SoundEffectAsset).GetField("_loop", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
				loopField.SetValue(woodLoop, true);
				loopField.SetValue(rampLoop, true);
				loopField.SetValue(enterBank, false);
				loopField.SetValue(exitBank, false);

				wood.name = "WoodRollingSurface";
				ramp.name = "RampRollingSurface";
				wood.VariantMode = RollingVariantMode.FirstFreeSlot;
				wood.SlotPool = null;
				ramp.VariantMode = RollingVariantMode.FirstFreeSlot;
				ramp.SlotPool = null;
				wood.Responses = new[] { new RollingSoundResponse { BallMaterial = tag, Loop = woodLoop, Enter = enterBank, Exit = exitBank, CrossfadeSeconds = 0.05f, TransitionCooldownSeconds = 0f, TransitionMinimumSpeed = 0f } };
				ramp.Responses = new[] { new RollingSoundResponse { BallMaterial = tag, Loop = rampLoop, Enter = enterBank, Exit = exitBank, CrossfadeSeconds = 0.05f, TransitionCooldownSeconds = 0f, TransitionMinimumSpeed = 0f } };

				var pcmRenderer = tableRoot.AddComponent<PcmAudioRenderer>();
				var renderer = root.AddComponent<RollingSoundComponent>();
				renderer.DefaultBallMaterial = tag;
				renderer.Prepare(context);
				Assert.That(renderer.GetPcmRenderer(), Is.SameAs(pcmRenderer));
				renderer.WarmUpPool(40);

				var woodObj = new GameObject("wood"); woodObj.transform.SetParent(root.transform, false);
				var woodSetting = woodObj.AddComponent<RollingSoundSurfaceComponent>(); woodSetting.Mode = RollingSurfaceMode.Override; woodSetting.Material = wood;
				var woodId = RollingSoundComponent.SurfaceId(woodSetting, null);

				var rampObj = new GameObject("ramp"); rampObj.transform.SetParent(root.transform, false);
				var rampSetting = rampObj.AddComponent<RollingSoundSurfaceComponent>(); rampSetting.Mode = RollingSurfaceMode.Override; rampSetting.Material = ramp;
				var rampId = RollingSoundComponent.SurfaceId(rampSetting, null);

				var ballObj = new GameObject("ball"); ballObj.transform.SetParent(root.transform, false);
				var ball = ballObj.AddComponent<BallComponent>();
				context.BallComponents[ball.Id] = ball;
				context.RollingGenerations[ball.Id] = 1;

				// Warm up pools, dictionaries, and one-shot / crossfade paths up to the 32 one-shot cap.
				double simTime = 0.1;
				for (var i = 0; i < 20; i++) {
					var from = (i & 1) == 0 ? woodId : rampId;
					var to = (i & 1) == 0 ? rampId : woodId;
					context.Rolling.Balls[ball.Id] = new RollingBallState { BallId = ball.Id, Generation = 1, Surface = to, ReservedSurface = to, Supported = true, ReservedSupport = true, Speed = 10, Velocity = new float3(10, 0, 0) };
					context.Rolling.Transitions.Push(new RollingTransition { BallId = ball.Id, Generation = 1, From = from, To = to, Speed = 10, Time = simTime });
					simTime += 0.1;
					renderer.Capture();
					renderer.Apply();
					renderer.UpdateVoices(0.1f);
				}
				// Stop active one-shots so their pooled sources return cleanly before measuring steady-state reuse.
				foreach (var source in root.GetComponentsInChildren<AudioSource>()) {
					if (!source.loop) source.Stop();
				}
				renderer.UpdateVoices(0.1f);

				var createdBefore = renderer.TotalCreatedAudioSources;
				var destroyedBefore = renderer.TotalDestroyedAudioSources;
				var loopStartsBefore = renderer.LoopStarts;
				var allocBefore = GC.GetAllocatedBytesForCurrentThread();

				for (var i = 0; i < 40; i++) {
					var from = (i & 1) == 0 ? woodId : rampId;
					var to = (i & 1) == 0 ? rampId : woodId;
					context.Rolling.Balls[ball.Id] = new RollingBallState { BallId = ball.Id, Generation = 1, Surface = to, ReservedSurface = to, Supported = true, ReservedSupport = true, Speed = 10, Velocity = new float3(10, 0, 0) };
					context.Rolling.Transitions.Push(new RollingTransition { BallId = ball.Id, Generation = 1, From = from, To = to, Speed = 10, Time = simTime });
					simTime += 0.1;
					renderer.Capture();
					renderer.Apply();
					renderer.UpdateVoices(0.1f);
				}

				var allocAfter = GC.GetAllocatedBytesForCurrentThread();
				var activeOneShots = root.GetComponentsInChildren<AudioSource>().Count(source => !source.loop);

				Assert.That(allocAfter - allocBefore, Is.Zero, "steady-state rolling bank transitions and boundary one-shots must allocate 0 B after pool warm-up");
				Assert.That(renderer.LoopStarts, Is.GreaterThan(loopStartsBefore), "measured transitions must start new rolling loop sessions");
				Assert.That(activeOneShots, Is.GreaterThan(0), "measured transitions must spawn boundary one-shots");
				Assert.That(renderer.TotalCreatedAudioSources, Is.EqualTo(createdBefore), "0 runtime AddComponent<AudioSource> during steady-state rolling transitions");
				Assert.That(renderer.TotalDestroyedAudioSources, Is.EqualTo(destroyedBefore), "0 runtime Destroy during steady-state rolling transitions");
				Assert.That(renderer.PooledAudioSourceCount, Is.GreaterThan(0), "released rolling voices must return to the pool");
			}
			finally {
				Object.DestroyImmediate(tableRoot);
				context.Rolling.Dispose();
				Object.DestroyImmediate(wood);
				Object.DestroyImmediate(ramp);
				Object.DestroyImmediate(tag);
				Object.DestroyImmediate(woodLoop);
				Object.DestroyImmediate(rampLoop);
				Object.DestroyImmediate(enterBank);
				Object.DestroyImmediate(exitBank);
				Object.DestroyImmediate(clip);
				MechanicalSoundGain.Gain = gain;
			}
		}

		[Test]
		public void ObserveSkipsUnregisteredBallsAndIsolatesReusedCandidateScratch()
		{
			using var fixture = new RollingObserveFixture();
			fixture.References.Add(new PlaneCollider(new float3(0, 0, 1), 0, new ColliderInfo { ItemId = 10, ItemType = ItemType.Playfield, RollingSurfaceId = 3 }));
			fixture.BuildState();

			// First verify an empty Rolling.Balls map skips unregistered balls without hitting GetValueByEntryIndex.
			fixture.Harness.Balls[1] = new BallState { Id = 1, Radius = 25, Mass = 1, Position = new float3(0, 0, 25), Velocity = new float3(12, 0, 0) };
			fixture.Contacts.Add(MakeSupportContact(1, 0, new float3(0, 0, 1), new float3(12, 0, 0)));
			Assert.DoesNotThrow(() => fixture.Observe(.1f, .001));
			Assert.That(fixture.Rolling.Balls.ContainsKey(1), Is.False);
			Assert.That(fixture.Rolling.Transitions.Cursors[1], Is.Zero);

			// Register balls 2 and 3, leaving ball 1 unregistered. Seed stale scratch to verify per-ball Clear().
			fixture.Harness.Balls[2] = new BallState { Id = 2, Radius = 25, Mass = 1, Position = new float3(10, 0, 25), Velocity = new float3(14, 0, 0) };
			fixture.Harness.Balls[3] = new BallState { Id = 3, Radius = 25, Mass = 1, Position = new float3(20, 0, 25), Velocity = new float3(16, 0, 0) };
			fixture.Rolling.RegisterBall(2, 1);
			fixture.Rolling.RegisterBall(3, 1);
			fixture.Contacts.Add(MakeSupportContact(2, 0, new float3(0, 0, 1), new float3(14, 0, 0)));
			fixture.Candidates.Add(new RollingCandidate { Surface = 99, ItemId = 999, Weight = 999f, Speed = 99f });

			fixture.Observe(.1f, .002);

			Assert.That(fixture.Rolling.Balls.ContainsKey(1), Is.False);
			ref var ball2 = ref fixture.RollingBall(2);
			Assert.That(ball2.Supported, Is.True);
			Assert.That(ball2.Surface, Is.EqualTo(3));
			Assert.That(ball2.Speed, Is.EqualTo(14f).Within(.001f));
			ref var ball3 = ref fixture.RollingBall(3);
			Assert.That(ball3.Supported, Is.False);
			Assert.That(ball3.Surface, Is.Zero);
			Assert.That(ball3.Speed, Is.Zero);
			Assert.That(fixture.Rolling.Transitions.Cursors[1], Is.EqualTo(1));
			Assert.That(fixture.Rolling.Transitions.Entries[0].BallId, Is.EqualTo(2));
		}

		[Test]
		public void ObserveAccumulatesSimultaneousMultiSurfaceSupportsAndIgnoresInvalidContacts()
		{
			using var fixture = new RollingObserveFixture();
			fixture.References.Add(new PlaneCollider(new float3(0, 0, 1), 0, new ColliderInfo { ItemId = 10, ItemType = ItemType.Playfield, RollingSurfaceId = 1 }));
			fixture.References.Add(new PlaneCollider(new float3(0, 0, 1), 0, new ColliderInfo { ItemId = 11, ItemType = ItemType.Ramp, RollingSurfaceId = 2 }));
			fixture.References.Add(new PlaneCollider(new float3(0, 0, 1), 0, new ColliderInfo { ItemId = 12, ItemType = ItemType.Ramp, RollingSurfaceId = 2 }));
			fixture.References.Add(new PlaneCollider(new float3(0, 0, 1), 0, new ColliderInfo { ItemId = 13, ItemType = ItemType.Ramp, RollingSurfaceId = 5 }));
			fixture.References.Add(new PlaneCollider(new float3(1, 0, 0), 0, new ColliderInfo { ItemId = 14, ItemType = ItemType.Surface, RollingSurfaceId = 6 }));
			fixture.Disabled.Add(13);
			fixture.BuildState();

			fixture.Harness.Balls[1] = new BallState { Id = 1, Radius = 25, Mass = 1, Position = new float3(0, 0, 25), Velocity = new float3(0, 18, 0) };
			fixture.Rolling.RegisterBall(1, 1);

			var leftRailNormal = math.normalize(new float3(0.5f, 0f, 1f));
			var rightRailNormal = math.normalize(new float3(-0.5f, 0f, 1f));
			var velocity = new float3(0, 18, 0);
			const float step = 0.1f;

			fixture.Contacts.Add(MakeSupportContact(1, 0, new float3(0, 0, 1), velocity));
			fixture.Contacts.Add(MakeSupportContact(1, 0, new float3(0, 0, 1), velocity, isDuplicate: true));
			fixture.Contacts.Add(MakeSupportContact(1, 1, leftRailNormal, velocity));
			fixture.Contacts.Add(MakeSupportContact(1, 2, rightRailNormal, velocity));
			fixture.Contacts.Add(MakeSupportContact(1, 3, new float3(0, 0, 1), velocity));
			fixture.Contacts.Add(MakeSupportContact(1, 4, new float3(1, 0, 0), velocity));

			fixture.Observe(step, .001);

			ref var ballState = ref fixture.RollingBall(1);
			var expectedSurface2Weight = (math.max(0f, -math.dot(fixture.State.Env.Gravity, leftRailNormal))
				+ math.max(0f, -math.dot(fixture.State.Env.Gravity, rightRailNormal))) * step;
			Assert.That(ballState.Supported, Is.True);
			Assert.That(ballState.Surface, Is.EqualTo(2), "two tilted rails of surface 2 must aggregate weight to beat single surface 1");
			Assert.That(ballState.SupportItemId, Is.EqualTo(11));
			Assert.That(ballState.History.Length, Is.EqualTo(2), "duplicate, disabled, and side-wall contacts must be excluded");
			Assert.That(ballState.History[1].Surface, Is.EqualTo(2));
			Assert.That(ballState.History[1].Weight, Is.EqualTo(expectedSurface2Weight).Within(.0001f));
			Assert.That(fixture.Rolling.Transitions.Cursors[1], Is.EqualTo(1));
			Assert.That(fixture.Rolling.Transitions.Entries[0].From, Is.Zero);
			Assert.That(fixture.Rolling.Transitions.Entries[0].To, Is.EqualTo(2));
			Assert.That(fixture.Rolling.Transitions.Entries[0].Air, Is.True);
		}

		[Test]
		public void ObserveTieBreakingPrefersCurrentSurfaceThenLowestSurfaceId()
		{
			using var fixture = new RollingObserveFixture();
			fixture.References.Add(new PlaneCollider(new float3(0, 0, 1), 0, new ColliderInfo { ItemId = 50, ItemType = ItemType.Playfield, RollingSurfaceId = 5 }));
			fixture.References.Add(new PlaneCollider(new float3(0, 0, 1), 0, new ColliderInfo { ItemId = 20, ItemType = ItemType.Playfield, RollingSurfaceId = 2 }));
			fixture.BuildState();

			fixture.Harness.Balls[1] = new BallState { Id = 1, Radius = 25, Mass = 1, Position = new float3(0, 0, 25), Velocity = new float3(10, 0, 0) };
			fixture.Rolling.RegisterBall(1, 1);

			// Initially unsupported: equal weights with surface 5 listed first must still pick lowest surface ID (2).
			fixture.Contacts.Add(MakeSupportContact(1, 0, new float3(0, 0, 1), new float3(10, 0, 0)));
			fixture.Contacts.Add(MakeSupportContact(1, 1, new float3(0, 0, 1), new float3(10, 0, 0)));
			fixture.Observe(.1f, .001);
			Assert.That(fixture.RollingBall(1).Surface, Is.EqualTo(2));

			// Transition decisively onto surface 5.
			fixture.Contacts.Clear();
			fixture.Contacts.Add(MakeSupportContact(1, 0, new float3(0, 0, 1), new float3(10, 0, 0)));
			fixture.Observe(.1f, .002);
			Assert.That(fixture.RollingBall(1).Surface, Is.EqualTo(5));

			// After history expires (> HistorySeconds), a tie with surface 2 listed first must keep current surface (5).
			fixture.Contacts.Clear();
			fixture.Contacts.Add(MakeSupportContact(1, 1, new float3(0, 0, 1), new float3(10, 0, 0)));
			fixture.Contacts.Add(MakeSupportContact(1, 0, new float3(0, 0, 1), new float3(10, 0, 0)));
			fixture.Observe(.1f, .020);
			Assert.That(fixture.RollingBall(1).Surface, Is.EqualTo(5));
		}

		[Test]
		public void ObserveTracksAirArrivalSeamToleranceAndAirDeparture()
		{
			using var fixture = new RollingObserveFixture();
			fixture.References.Add(new PlaneCollider(new float3(0, 0, 1), 0, new ColliderInfo { ItemId = 40, ItemType = ItemType.Playfield, RollingSurfaceId = 4 }));
			fixture.References.Add(new PlaneCollider(new float3(0, 0, 1), 0, new ColliderInfo { ItemId = 70, ItemType = ItemType.Ramp, RollingSurfaceId = 7 }));
			fixture.BuildState();

			fixture.Harness.Balls[1] = new BallState { Id = 1, Radius = 25, Mass = 1, Position = new float3(0, 0, 25), Velocity = new float3(15, 0, 0) };
			fixture.Rolling.RegisterBall(1, 1);

			// Air arrival onto surface 4.
			fixture.Contacts.Add(MakeSupportContact(1, 0, new float3(0, 0, 1), new float3(15, 0, 0)));
			fixture.Observe(.1f, .001);
			Assert.That(fixture.Rolling.Transitions.Cursors[1], Is.EqualTo(1));
			Assert.That(fixture.Rolling.Transitions.Entries[0].From, Is.Zero);
			Assert.That(fixture.Rolling.Transitions.Entries[0].To, Is.EqualTo(4));
			Assert.That(fixture.Rolling.Transitions.Entries[0].Air, Is.True);
			Assert.That(fixture.Rolling.Transitions.Entries[0].Speed, Is.EqualTo(15f).Within(.001f));

			// Brief unsupported gap below SeamSeconds mutes active support without emitting departure.
			fixture.Contacts.Clear();
			fixture.Observe(.1f, .010);
			ref var muted = ref fixture.RollingBall(1);
			Assert.That(muted.Supported, Is.False);
			Assert.That(muted.ReservedSupport, Is.True);
			Assert.That(muted.ReservedSurface, Is.EqualTo(4));
			Assert.That(fixture.Rolling.Transitions.Cursors[1], Is.EqualTo(1));

			// Resuming surface 4 within SeamSeconds bridges seam without re-emitting air arrival.
			fixture.Harness.Balls[1] = new BallState { Id = 1, Radius = 25, Mass = 1, Position = new float3(10, 20, 25), Velocity = new float3(22, 0, 0) };
			fixture.Contacts.Add(MakeSupportContact(1, 0, new float3(0, 0, 1), new float3(22, 0, 0)));
			fixture.Observe(.1f, .015);
			Assert.That(fixture.RollingBall(1).Supported, Is.True);
			Assert.That(fixture.Rolling.Transitions.Cursors[1], Is.EqualTo(1));

			// Prolonged airborne gap >= SeamSeconds emits air departure with last departure speed and position.
			fixture.Contacts.Clear();
			fixture.Observe(.1f, .036);
			ref var departed = ref fixture.RollingBall(1);
			Assert.That(departed.ReservedSupport, Is.False);
			Assert.That(departed.ReservedSurface, Is.Zero);
			Assert.That(departed.History.Length, Is.Zero);
			Assert.That(fixture.Rolling.Transitions.Cursors[1], Is.EqualTo(2));
			Assert.That(fixture.Rolling.Transitions.Entries[1].From, Is.EqualTo(4));
			Assert.That(fixture.Rolling.Transitions.Entries[1].To, Is.Zero);
			Assert.That(fixture.Rolling.Transitions.Entries[1].Air, Is.True);
			Assert.That(fixture.Rolling.Transitions.Entries[1].Speed, Is.EqualTo(22f).Within(.001f));
			Assert.That(fixture.Rolling.Transitions.Entries[1].Position, Is.EqualTo(new float3(10, 20, 25)));

			// Landing on surface 7 emits a fresh air arrival.
			fixture.Contacts.Add(MakeSupportContact(1, 1, new float3(0, 0, 1), new float3(22, 0, 0)));
			fixture.Observe(.1f, .040);
			Assert.That(fixture.Rolling.Transitions.Cursors[1], Is.EqualTo(3));
			Assert.That(fixture.Rolling.Transitions.Entries[2].From, Is.Zero);
			Assert.That(fixture.Rolling.Transitions.Entries[2].To, Is.EqualTo(7));
			Assert.That(fixture.Rolling.Transitions.Entries[2].Air, Is.True);
		}

		[Test]
		public void ObserveHandlesRapidSurfaceTransitionsWithinAndAcrossHistoryWindow()
		{
			using var fixture = new RollingObserveFixture();
			fixture.References.Add(new PlaneCollider(new float3(0, 0, 1), 0, new ColliderInfo { ItemId = 10, ItemType = ItemType.Playfield, RollingSurfaceId = 1 }));
			fixture.References.Add(new PlaneCollider(new float3(0, 0, 1), 0, new ColliderInfo { ItemId = 20, ItemType = ItemType.Ramp, RollingSurfaceId = 2 }));
			fixture.References.Add(new PlaneCollider(new float3(0, 0, 1), 0, new ColliderInfo { ItemId = 30, ItemType = ItemType.Ramp, RollingSurfaceId = 3 }));
			fixture.BuildState();

			// Use Y-only velocity so both vertical and XZ-tilted normals remain strictly tangential (dot == 0 <= ContactVel).
			var velocity = new float3(0, 18, 0);
			fixture.Harness.Balls[1] = new BallState { Id = 1, Radius = 25, Mass = 1, Position = new float3(0, 0, 25), Velocity = velocity };
			fixture.Rolling.RegisterBall(1, 1);

			// Build history on surface 1 across 3 ticks.
			fixture.Contacts.Add(MakeSupportContact(1, 0, new float3(0, 0, 1), velocity));
			fixture.Observe(.1f, .001);
			fixture.Observe(.1f, .002);
			fixture.Observe(.1f, .003);
			Assert.That(fixture.RollingBall(1).Surface, Is.EqualTo(1));

			// Simultaneous surface 1 + surface 2: surface 1's window history holds off surface 2.
			fixture.Contacts.Add(MakeSupportContact(1, 1, new float3(0, 0, 1), velocity));
			fixture.Observe(.1f, .004);
			Assert.That(fixture.RollingBall(1).Surface, Is.EqualTo(1));

			// Rapid switch to surface 2 only, then surface 3 only.
			fixture.Contacts.Clear();
			fixture.Contacts.Add(MakeSupportContact(1, 1, new float3(0, 0, 1), velocity));
			fixture.Observe(.1f, .005);
			Assert.That(fixture.RollingBall(1).Surface, Is.EqualTo(2));

			fixture.Contacts.Clear();
			fixture.Contacts.Add(MakeSupportContact(1, 2, new float3(0, 0, 1), velocity));
			fixture.Observe(.1f, .006);
			Assert.That(fixture.RollingBall(1).Surface, Is.EqualTo(3));

			// Simultaneous surface 3 + surface 1 while surface 1's samples are still inside HistorySeconds: surface 1 reclaims lead.
			fixture.Contacts.Add(MakeSupportContact(1, 0, new float3(0, 0, 1), velocity));
			fixture.Observe(.1f, .007);
			Assert.That(fixture.RollingBall(1).Surface, Is.EqualTo(1));

			// After HistorySeconds expires (>= 0.01s later), surface 1's older samples drop out and a stronger surface 3 wins immediately.
			// Both contacts qualify as tangential supports; without expiry, surface 1's prior history would still outscore surface 3.
			fixture.Contacts.Clear();
			fixture.Contacts.Add(MakeSupportContact(1, 0, math.normalize(new float3(0.6f, 0f, 1f)), velocity));
			fixture.Contacts.Add(MakeSupportContact(1, 2, new float3(0, 0, 1), velocity));
			fixture.Observe(.1f, .018);
			ref var postExpiry = ref fixture.RollingBall(1);
			Assert.That(postExpiry.Surface, Is.EqualTo(3));
			Assert.That(postExpiry.History.Length, Is.EqualTo(2), "expired samples must be purged while both new candidates are recorded");

			Assert.That(fixture.Rolling.Transitions.Cursors[1], Is.EqualTo(5));
			Assert.That(fixture.Rolling.Transitions.Entries[0].From, Is.Zero);
			Assert.That(fixture.Rolling.Transitions.Entries[0].To, Is.EqualTo(1));
			Assert.That(fixture.Rolling.Transitions.Entries[0].Air, Is.True);
			Assert.That(fixture.Rolling.Transitions.Entries[1].From, Is.EqualTo(1));
			Assert.That(fixture.Rolling.Transitions.Entries[1].To, Is.EqualTo(2));
			Assert.That(fixture.Rolling.Transitions.Entries[1].Air, Is.False);
			Assert.That(fixture.Rolling.Transitions.Entries[2].From, Is.EqualTo(2));
			Assert.That(fixture.Rolling.Transitions.Entries[2].To, Is.EqualTo(3));
			Assert.That(fixture.Rolling.Transitions.Entries[2].Air, Is.False);
			Assert.That(fixture.Rolling.Transitions.Entries[3].From, Is.EqualTo(3));
			Assert.That(fixture.Rolling.Transitions.Entries[3].To, Is.EqualTo(1));
			Assert.That(fixture.Rolling.Transitions.Entries[3].Air, Is.False);
			Assert.That(fixture.Rolling.Transitions.Entries[4].From, Is.EqualTo(1));
			Assert.That(fixture.Rolling.Transitions.Entries[4].To, Is.EqualTo(3));
			Assert.That(fixture.Rolling.Transitions.Entries[4].Air, Is.False);
			for (var i = 0; i < 5; i++) {
				Assert.That(fixture.Rolling.Transitions.Entries[i].Sequence, Is.EqualTo(i));
			}
		}

		[Test]
		public void ObserveEnforcesMaxCandidatesCapWhileStillAggregatingExistingSurfaces()
		{
			Assert.That(RollingPhysics.MaxCandidates, Is.EqualTo(new FixedList4096Bytes<RollingCandidate>().Capacity),
				"MaxCandidates must match the original FixedList4096Bytes<RollingCandidate> capacity");

			using var fixture = new RollingObserveFixture(
				contactCapacity: RollingPhysics.MaxCandidates + 4,
				candidateCapacity: RollingPhysics.MaxCandidates);
			var totalSurfaces = RollingPhysics.MaxCandidates + 2;
			for (var s = 1; s <= totalSurfaces; s++) {
				fixture.References.Add(new PlaneCollider(new float3(0, 0, 1), 0, new ColliderInfo { ItemId = 100 + s, ItemType = ItemType.Playfield, RollingSurfaceId = s }));
			}
			fixture.BuildState();

			// Use Y-only velocity so XZ-tilted normals remain strictly tangential (dot == 0 <= ContactVel).
			var velocity = new float3(0, 10, 0);
			fixture.Harness.Balls[1] = new BallState { Id = 1, Radius = 25, Mass = 1, Position = new float3(0, 0, 25), Velocity = velocity };
			fixture.Rolling.RegisterBall(1, 1);

			// Fill all MaxCandidates slots with tilted contacts (lower per-contact weight).
			var tiltedNormal = math.normalize(new float3(0.6f, 0f, 1f));
			for (var i = 0; i < RollingPhysics.MaxCandidates; i++) {
				fixture.Contacts.Add(MakeSupportContact(1, i, tiltedNormal, velocity));
			}
			// Add two overflow surfaces with stronger vertical normals: both must be ignored once full.
			fixture.Contacts.Add(MakeSupportContact(1, RollingPhysics.MaxCandidates, new float3(0, 0, 1), velocity));
			fixture.Contacts.Add(MakeSupportContact(1, RollingPhysics.MaxCandidates + 1, new float3(0, 0, 1), velocity));
			// Add a second contact for already-held surface 2 after the cap is full: must still accumulate weight and win.
			fixture.Contacts.Add(MakeSupportContact(1, 1, tiltedNormal, velocity));

			const float step = 0.1f;
			var initialCapacity = fixture.Candidates.Capacity;
			fixture.Observe(step, .001);

			ref var ballState = ref fixture.RollingBall(1);
			var expectedAggregatedWeight = 2f * math.max(0f, -math.dot(fixture.State.Env.Gravity, tiltedNormal)) * step;
			Assert.That(fixture.Candidates.Length, Is.EqualTo(RollingPhysics.MaxCandidates));
			Assert.That(fixture.Candidates.Capacity, Is.EqualTo(initialCapacity), "preallocated candidate scratch must never grow");
			Assert.That(ballState.Surface, Is.EqualTo(2), "existing candidate must keep aggregating weight while overflow surfaces are ignored");
			Assert.That(ballState.History.Length, Is.EqualTo(RollingPhysics.MaxCandidates));
			Assert.That(ballState.History[1].Surface, Is.EqualTo(2));
			Assert.That(ballState.History[1].Weight, Is.EqualTo(expectedAggregatedWeight).Within(.0001f));
		}

		[Test]
		public void CaptureReadsRollingBallFieldsByRefAcrossSupportedAirborneAndFrozenStates()
		{
			var root = new GameObject("rolling capture ref");
			var context = new PhysicsEngineContext();
			var material = ScriptableObject.CreateInstance<RollingSoundMaterialAsset>();
			var tag = ScriptableObject.CreateInstance<BallSoundMaterialAsset>();
			var bank = ScriptableObject.CreateInstance<SoundEffectAsset>();
			var clip = AudioClip.Create("steel", 44100, 1, 44100, false);
			var gain = MechanicalSoundGain.Gain;
			try {
				MechanicalSoundGain.Gain = 1;
				bank.Clips = new[] { clip };
				typeof(SoundEffectAsset).GetField("_loop", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).SetValue(bank, true);
				material.Responses = new[] { new RollingSoundResponse { BallMaterial = tag, Loop = bank, GainFactor = 1, GainExponent = 0 } };
				var renderer = root.AddComponent<RollingSoundComponent>();
				renderer.DefaultBallMaterial = tag;
				renderer.PlayfieldVolume = 1;
				renderer.Prepare(context);

				var surface = new GameObject("surface");
				surface.transform.SetParent(root.transform, false);
				var setting = surface.AddComponent<RollingSoundSurfaceComponent>();
				setting.Mode = RollingSurfaceMode.Override;
				setting.Material = material;
				var surfaceId = RollingSoundComponent.SurfaceId(setting, null);

				var activeGo = new GameObject("active ball");
				activeGo.transform.SetParent(root.transform, false);
				var activeBall = activeGo.AddComponent<BallComponent>();
				context.BallComponents[activeBall.Id] = activeBall;
				context.RollingGenerations[activeBall.Id] = 1;
				context.Rolling.Balls[activeBall.Id] = new RollingBallState {
					BallId = activeBall.Id, Generation = 1, Surface = surfaceId, ReservedSurface = surfaceId,
					Supported = true, ReservedSupport = true, SupportItemId = 42, Speed = 15,
					Velocity = new float3(15, 0, 0), Position = new float3(10, 20, 25)
				};

				var frozenGo = new GameObject("frozen ball");
				frozenGo.transform.SetParent(root.transform, false);
				var frozenBall = frozenGo.AddComponent<BallComponent>();
				context.BallComponents[frozenBall.Id] = frozenBall;
				context.RollingGenerations[frozenBall.Id] = 1;
				context.Rolling.Balls[frozenBall.Id] = new RollingBallState {
					BallId = frozenBall.Id, Generation = 1, Frozen = true, Surface = 0, ReservedSurface = 0,
					Supported = false, ReservedSupport = false
				};

				var airGo = new GameObject("air ball");
				airGo.transform.SetParent(root.transform, false);
				var airBall = airGo.AddComponent<BallComponent>();
				context.BallComponents[airBall.Id] = airBall;
				context.RollingGenerations[airBall.Id] = 1;
				context.Rolling.Balls[airBall.Id] = new RollingBallState {
					BallId = airBall.Id, Generation = 1, Surface = 0, ReservedSurface = surfaceId,
					Supported = false, ReservedSupport = true, Speed = 0
				};

				renderer.Capture();
				renderer.Apply();
				renderer.UpdateVoices(.05f);

				Assert.That(renderer.LoopStarts, Is.EqualTo(1), "only the supported ball should start a rolling loop");
				var sources = root.GetComponentsInChildren<AudioSource>();
				Assert.That(sources, Has.Length.EqualTo(1));
				Assert.That(sources[0].volume, Is.GreaterThan(0f));

				// Now freeze the active ball in place and confirm Capture() observes Frozen = true by ref.
				var updated = context.Rolling.Balls[activeBall.Id];
				updated.Frozen = true;
				updated.Supported = false;
				updated.ReservedSupport = false;
				updated.Surface = 0;
				updated.ReservedSurface = 0;
				context.Rolling.Balls[activeBall.Id] = updated;

				renderer.Capture();
				renderer.Apply();
				Assert.That(root.GetComponentsInChildren<AudioSource>(), Is.Empty);
			} finally {
				Object.DestroyImmediate(root);
				context.Rolling.Dispose();
				context.OverlappingColliders.Dispose();
				Object.DestroyImmediate(material);
				Object.DestroyImmediate(tag);
				Object.DestroyImmediate(bank);
				Object.DestroyImmediate(clip);
				MechanicalSoundGain.Gain = gain;
			}
		}

		[Test]
		public void RollingSoundComponentRefreshesCachedPcmRendererAcrossAncestorMoves()
		{
			var sharedRoot = new GameObject("Shared Rolling Root");
			var plainBranch = new GameObject("Plain Rolling Branch");
			var tableA = new GameObject("Rolling Table A");
			var tableB = new GameObject("Rolling Table B");
			var subtree = new GameObject("Rolling Subtree");
			var rollingObj = new GameObject("Rolling Sound");
			try {
				var rendererA = tableA.AddComponent<PcmAudioRenderer>();
				var rendererB = tableB.AddComponent<PcmAudioRenderer>();
				subtree.transform.SetParent(tableA.transform, false);
				rollingObj.transform.SetParent(subtree.transform, false);
				var rolling = rollingObj.AddComponent<RollingSoundComponent>();

				Assert.That(rolling.GetPcmRenderer(), Is.SameAs(rendererA));

				subtree.transform.SetParent(tableB.transform, false);
				Assert.That(rolling.GetPcmRenderer(), Is.SameAs(rendererB), "moving ancestor subtree to another renderer root must update cache");

				subtree.transform.SetParent(null, false);
				Assert.That(rolling.GetPcmRenderer(), Is.Null, "detaching ancestor subtree must clear cached renderer");

				subtree.transform.SetParent(tableA.transform, false);
				Assert.That(rolling.GetPcmRenderer(), Is.SameAs(rendererA), "reattaching detached ancestor subtree under a renderer root must resolve it");

				// Prime cache under sharedRoot before same-root moves so tests exercise ancestor fingerprinting directly.
				tableA.transform.SetParent(sharedRoot.transform, false);
				tableB.transform.SetParent(sharedRoot.transform, false);
				plainBranch.transform.SetParent(sharedRoot.transform, false);
				Assert.That(rolling.GetPcmRenderer(), Is.SameAs(rendererA));

				subtree.transform.SetParent(tableB.transform, false);
				Assert.That(rolling.GetPcmRenderer(), Is.SameAs(rendererB), "moving ancestor subtree between sibling renderers under a shared root must update cache");

				subtree.transform.SetParent(plainBranch.transform, false);
				Assert.That(rolling.GetPcmRenderer(), Is.Null, "moving ancestor subtree to a renderer-free branch under the same root must clear cache");

				subtree.transform.SetParent(tableA.transform, false);
				Assert.That(rolling.GetPcmRenderer(), Is.SameAs(rendererA), "moving ancestor subtree from a renderer-free branch to a renderer under the same root must resolve it");

				var outerRenderer = sharedRoot.AddComponent<PcmAudioRenderer>();
				subtree.transform.SetParent(plainBranch.transform, false);
				Assert.That(rolling.GetPcmRenderer(), Is.SameAs(outerRenderer));
				subtree.transform.SetParent(tableB.transform, false);
				Assert.That(rolling.GetPcmRenderer(), Is.SameAs(rendererB), "moving ancestor subtree beneath a nearer nested renderer under the same root must update cache");
			}
			finally {
				Object.DestroyImmediate(rollingObj);
				Object.DestroyImmediate(subtree);
				Object.DestroyImmediate(tableA);
				Object.DestroyImmediate(tableB);
				Object.DestroyImmediate(plainBranch);
				Object.DestroyImmediate(sharedRoot);
			}
		}

		[TestCase(1)]
		[TestCase(4)]
		public unsafe void BenchmarkObserveBurstFiveThousandTicks(int ballCount)
		{
			using var fixture = new RollingObserveFixture(
				ballCapacity: math.max(8, ballCount + 1),
				transitionCapacity: 4096,
				contactCapacity: ballCount * 2,
				candidateCapacity: RollingPhysics.MaxCandidates);
			fixture.References.Add(new PlaneCollider(new float3(0, 0, 1), 0, new ColliderInfo { ItemId = 10, ItemType = ItemType.Playfield, RollingSurfaceId = 1 }));
			fixture.References.Add(new PlaneCollider(new float3(0, 0, 1), 0, new ColliderInfo { ItemId = 20, ItemType = ItemType.Ramp, RollingSurfaceId = 2 }));
			fixture.BuildState();

			var leftNormal = math.normalize(new float3(0.25f, 0f, 1f));
			var rightNormal = math.normalize(new float3(-0.25f, 0f, 1f));
			for (var b = 1; b <= ballCount; b++) {
				// Y-only velocity keeps both XZ-tilted contacts strictly tangential (dot == 0 <= ContactVel).
				var vel = new float3(0, 10 + b, 0);
				fixture.Harness.Balls[b] = new BallState { Id = b, Radius = 25, Mass = 1, Position = new float3(b * 60, 0, 25), Velocity = vel };
				fixture.Rolling.RegisterBall(b, 1);
				fixture.Contacts.Add(MakeSupportContact(b, 0, leftNormal, vel));
				fixture.Contacts.Add(MakeSupportContact(b, 1, rightNormal, vel));
			}

			// Warm up synchronous Burst compilation and verify whether execution actually ran under Burst.
			var time = 0.0;
			var ranUnderBurstFlag = 0;
			fixed (PhysicsState* statePtr = &fixture.State)
			fixed (NativeList<ContactBufferElement>* contactsPtr = &fixture.Contacts)
			fixed (NativeList<RollingCandidate>* candidatesPtr = &fixture.Candidates) {
				RollingObserveBenchmarkBurst.RunObserve(statePtr, contactsPtr, candidatesPtr, 200, time, &ranUnderBurstFlag);
			}
			time += 200 * 0.001;
			if (BurstCompiler.IsEnabled) {
				Assert.That(ranUnderBurstFlag, Is.EqualTo(1), "RunObserve must execute under Burst when Burst compilation is enabled");
			}

			const int ticks = 5000;
			var initialCandidateCapacity = fixture.Candidates.Capacity;
			using var gcProbe = GcAllocProbe.CreateValidated();
			gcProbe.Begin();
			var startTicks = Stopwatch.GetTimestamp();
			fixed (PhysicsState* statePtr = &fixture.State)
			fixed (NativeList<ContactBufferElement>* contactsPtr = &fixture.Contacts)
			fixed (NativeList<RollingCandidate>* candidatesPtr = &fixture.Candidates) {
				RollingObserveBenchmarkBurst.RunObserve(statePtr, contactsPtr, candidatesPtr, ticks, time, &ranUnderBurstFlag);
			}
			var elapsedTicks = Stopwatch.GetTimestamp() - startTicks;
			var gcAllocations = gcProbe.End();

			var elapsedMs = elapsedTicks * 1000.0 / Stopwatch.Frequency;
			var usPerTick = elapsedTicks * 1_000_000.0 / (Stopwatch.Frequency * ticks);
			var mode = ranUnderBurstFlag != 0 ? "Burst" : "Managed";
			TestContext.Progress.WriteLine($"RollingPhysics.Observe [{mode}] ({ballCount} ball(s), {ticks} ticks): {elapsedMs:F3} ms ({usPerTick:F3} us/tick), {gcProbe.Metric}={(gcProbe.HasCounter ? gcAllocations.ToString() : "unavailable")}");

			Assert.That(fixture.Candidates.Capacity, Is.EqualTo(initialCandidateCapacity), "preallocated candidate scratch must not grow during steady observation");
			if (gcProbe.HasCounter) {
				Assert.That(gcAllocations, Is.Zero, $"warmed-up {mode} RollingPhysics.Observe loop must not allocate managed memory ({gcProbe.Metric})");
			}
			for (var b = 1; b <= ballCount; b++) {
				ref var ballState = ref fixture.RollingBall(b);
				Assert.That(ballState.Supported, Is.True);
				Assert.That(ballState.Surface, Is.EqualTo(1));
				Assert.That(ballState.Speed, Is.GreaterThan(0f));
			}
		}

		[TestCase(1)]
		[TestCase(4)]
		public void BenchmarkCaptureFiveThousandTicks(int ballCount)
		{
			var root = new GameObject("rolling capture bench");
			var context = new PhysicsEngineContext();
			try {
				var renderer = root.AddComponent<RollingSoundComponent>();
				renderer.Prepare(context);
				for (var b = 1; b <= ballCount; b++) {
					context.Rolling.Balls[b] = new RollingBallState {
						BallId = b, Generation = 1, Surface = 1, ReservedSurface = 1,
						Supported = true, ReservedSupport = true, SupportItemId = 10,
						Speed = 12 + b, Velocity = new float3(12 + b, 0, 0), Position = new float3(b * 50, 0, 25)
					};
				}

				for (var warmup = 0; warmup < 200; warmup++) {
					renderer.Capture();
				}

				const int ticks = 5000;
				using var gcProbe = GcAllocProbe.CreateValidated();
				gcProbe.Begin();
				var startTicks = Stopwatch.GetTimestamp();
				for (var tick = 0; tick < ticks; tick++) {
					renderer.Capture();
				}
				var elapsedTicks = Stopwatch.GetTimestamp() - startTicks;
				var gcAllocations = gcProbe.End();

				var elapsedMs = elapsedTicks * 1000.0 / Stopwatch.Frequency;
				var usPerCapture = elapsedTicks * 1_000_000.0 / (Stopwatch.Frequency * ticks);
				TestContext.Progress.WriteLine($"RollingSoundComponent.Capture ({ballCount} ball(s), {ticks} calls): {elapsedMs:F3} ms ({usPerCapture:F3} us/call), {gcProbe.Metric}={(gcProbe.HasCounter ? gcAllocations.ToString() : "unavailable")}");

				if (gcProbe.HasCounter) {
					Assert.That(gcAllocations, Is.Zero, $"warmed-up RollingSoundComponent.Capture loop must not allocate managed memory ({gcProbe.Metric})");
				}
				var staged = (System.Collections.IList)typeof(RollingSoundComponent)
					.GetField("_staged", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
					.GetValue(renderer);
				Assert.That(staged.Count, Is.EqualTo(ballCount));
			} finally {
				Object.DestroyImmediate(root);
				context.Rolling.Dispose();
				context.OverlappingColliders.Dispose();
			}
		}

		private sealed class GcAllocProbe : IDisposable
		{
			private ProfilerRecorder _recorder;
			private bool _useRecorder;
			private bool _useManagedCounter;
			private long _managedBefore;
			public bool HasCounter => _useRecorder || _useManagedCounter;
			public string Metric { get; private set; }

			public static GcAllocProbe CreateValidated()
			{
				var probe = new GcAllocProbe { Metric = "GC.Alloc" };
				const ProfilerRecorderOptions options = ProfilerRecorderOptions.CollectOnlyOnCurrentThread;
				var recorder = new ProfilerRecorder("GC.Alloc", 16, options);
				if (recorder.Valid) {
					recorder.Start();
					var dummy = new byte[4096];
					GC.KeepAlive(dummy);
					recorder.Stop();
					if (recorder.Count > 0) {
						recorder.Reset();
						probe._recorder = recorder;
						probe._useRecorder = true;
						probe.Metric = "GC.Alloc samples";
						return probe;
					}
					recorder.Dispose();
				}

				var before = GC.GetAllocatedBytesForCurrentThread();
				var managedDummy = new byte[4096];
				GC.KeepAlive(managedDummy);
				if (GC.GetAllocatedBytesForCurrentThread() - before > 0) {
					probe._useManagedCounter = true;
					probe.Metric = "GC bytes";
				}
				return probe;
			}

			public void Begin()
			{
				if (_useRecorder) {
					_recorder.Start();
				} else if (_useManagedCounter) {
					_managedBefore = GC.GetAllocatedBytesForCurrentThread();
				}
			}

			public long End()
			{
				if (_useRecorder) {
					_recorder.Stop();
					return _recorder.Count;
				}
				if (_useManagedCounter) {
					return GC.GetAllocatedBytesForCurrentThread() - _managedBefore;
				}
				return -1;
			}

			public void Dispose()
			{
				if (_useRecorder && _recorder.Valid) {
					_recorder.Dispose();
				}
				_useRecorder = false;
			}
		}

		[BurstCompile(FloatPrecision.Medium, FloatMode.Fast, CompileSynchronously = true)]
		private static unsafe class RollingObserveBenchmarkBurst
		{
			[BurstCompile(FloatPrecision.Medium, FloatMode.Fast, CompileSynchronously = true)]
			public static void RunObserve(PhysicsState* state, NativeList<ContactBufferElement>* contacts, NativeList<RollingCandidate>* candidates, int ticks, double startTime, int* ranUnderBurst)
			{
				var isBurst = 1;
				MarkManaged(ref isBurst);
				*ranUnderBurst = isBurst;
				var time = startTime;
				for (var tick = 0; tick < ticks; tick++) {
					time += 0.001;
					RollingPhysics.Observe(ref *state, ref *contacts, ref *candidates, .1f, time);
				}
			}

			[BurstDiscard]
			private static void MarkManaged(ref int isBurst) => isBurst = 0;
		}

		/// <summary>
		/// Keeps <see cref="PhysicsState"/> on the managed heap so Mono EditMode tests never nest
		/// multiple ~74 KB state/environment structs on the thread stack.
		/// </summary>
		private sealed class RollingObserveFixture : IDisposable
		{
			internal readonly PhysicsStateHarness Harness;
			internal NativeParallelHashMap<int, float4x4> Transforms;
			internal ColliderReference References;
			internal RollingPhysicsState Rolling;
			internal NativeList<ContactBufferElement> Contacts;
			internal NativeList<RollingCandidate> Candidates;
			internal NativeParallelHashSet<int> Disabled;
			internal PhysicsState State;
			private bool _referencesCreated;

			internal RollingObserveFixture(int ballCapacity = 4, int transitionCapacity = 1024, int contactCapacity = 16, int candidateCapacity = 16)
			{
				try {
					Harness = new PhysicsStateHarness();
					Transforms = new NativeParallelHashMap<int, float4x4>(1, Allocator.Temp);
					References = new ColliderReference(ref Transforms, Allocator.Temp);
					_referencesCreated = true;
					Rolling = new RollingPhysicsState(ballCapacity, transitionCapacity, Allocator.Temp);
					Contacts = new NativeList<ContactBufferElement>(contactCapacity, Allocator.Temp);
					Candidates = new NativeList<RollingCandidate>(candidateCapacity, Allocator.Temp);
					Disabled = new NativeParallelHashSet<int>(1, Allocator.Temp);
				} catch {
					Dispose();
					throw;
				}
			}

			internal void BuildState()
			{
				Harness.SetStaticColliders(ref References);
				AssignState();
				InitEnv(ref State.Env);
				State.Rolling = Rolling;
				State.DisabledCollisionItems = Disabled;
			}

			[MethodImpl(MethodImplOptions.NoInlining)]
			private void AssignState()
			{
				State = Harness.CreateState();
			}

			[MethodImpl(MethodImplOptions.NoInlining)]
			private static void InitEnv(ref PhysicsStepEnv env)
			{
				var playfieldObject = new GameObject("rolling test playfield");
				try {
					env = new PhysicsEnv(0, playfieldObject.AddComponent<PlayfieldComponent>(), 1).ToStepEnv();
				} finally {
					Object.DestroyImmediate(playfieldObject);
				}
			}

			internal void Observe(float step, double time) => RollingPhysics.Observe(ref State, ref Contacts, ref Candidates, step, time);

			internal ref RollingBallState RollingBall(int id)
			{
				if (!Rolling.Balls.TryGetEntryIndex(id, out var entryIndex)) {
					Assert.Fail($"Expected rolling state for ball {id}, but key was missing.");
				}
				return ref Rolling.Balls.GetValueByEntryIndex(entryIndex);
			}

			public void Dispose()
			{
				if (Candidates.IsCreated) Candidates.Dispose();
				if (Rolling.IsCreated) Rolling.Dispose();
				if (Contacts.IsCreated) Contacts.Dispose();
				if (Disabled.IsCreated) Disabled.Dispose();
				if (_referencesCreated) {
					References.Dispose();
					_referencesCreated = false;
				}
				if (Transforms.IsCreated) Transforms.Dispose();
				Harness?.Dispose();
			}
		}

		private static ContactBufferElement MakeSupportContact(int ballId, int colliderId, float3 normal, float3 frictionVelocity, bool isDuplicate = false)
		{
			var evt = CollisionEventData.None;
			evt.SetCollider(colliderId, false);
			evt.IsContact = true;
			evt.HitNormal = normal;
			return new ContactBufferElement(ballId, evt) { FrictionVelocity = frictionVelocity, IsDuplicate = isDuplicate };
		}

	}
}
