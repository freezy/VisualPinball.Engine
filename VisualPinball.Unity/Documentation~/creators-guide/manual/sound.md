---
uid: sound
title: Sound
description:
  VPE provides pinball specific sound features on top of Unity's built in audio
  functions.
---

# Sound

Unity, the game engine VPE is built on top of, provides many useful audio features out of the box. It can import and play several common audio file formats, it supports directional audio and surround sound and provides mixing and mastering functionality. For a comprehensive overview, refer to the [Unity documentation](https://docs.unity3d.com/6000.5/Documentation/Manual/Audio.html). On top of this built-in functionality, VPE provides some features specific to pinball.

## Preparing Sound Files

Before you can use a sound file in your VPE table, you must import it into Unity. This can be as simple as adding a file of a supported type (.aif, .wav, .mp3, .ogg) to your project folder, but there are a few things you should consider:

### Encoding

No matter what format your file is on disk and no matter what settings you chose when exporting it, Unity will transcode and compress your audio file differently depending on the platform it runs on. This means you should prioritize audio quality over small file size when creating your files. The standard practice among Unity developers is to use uncompressed .wav files to avoid double compression and achieve the highest possible quality on any platform.

### Channels

Use a single channel (mono audio) for any spatial sounds. For example, do not export the sound effect for your plunger with a louder right channel just because the plunger is on the right side of your playfield. Unity can dynamically change the volume per channel depending on the locations of the listener and the audio source. If you already have mechanical sound effects in stereo format, you can mix them down to mono in Unity's import settings. For anything that would come out of the speakers in a real pinball machine, such as music and callouts, you can use stereo sounds if you want.

### Loudness

All your sound files should have a subjectively similar loudness relative to each other so you don't have to mess around with volume sliders in Unity just to equalize the volume. Any volume mixing you do in Unity should be done to make certain sounds louder than others, not the other way around. The overall loudness of your table should also be consistent with other VPE tables and other software in general so that players don't have to fiddle around with their volume controls every time they open your table.

Unity does not have the ability to normalize the loudness of your audio files, but the free audio editing software [Audacity](https://www.audacityteam.org/) does:

1. Import your file(s) into Audacity
2. Press `Ctrl + A` to select all
3. In the toolbar at the top, select _Effect -> Volume and Compression -> Loudness Normalization..._
4. Do not change the default settings (-23 LUFS) and click 'Apply'
5. Press `Ctrl + Shift + E` to export

## Sound Assets

After importing your a sound file into Unity, you get an [Audio Clip](https://docs.unity3d.com/6000.5/Documentation/Manual/class-AudioClip.html). You could create an [Audio Source](https://docs.unity3d.com/6000.5/Documentation/Manual/class-AudioSource.html) in your scene and play this clip directly, but VPE allows you to construct different types of sound assets out of one or multiple of these audio clips to produce variation and customize how the sound is played with pinball in mind. VPE differentiates between **sound effects**, **music** and **callouts**.

To create a sound asset, navigate to the folder where you want to create it in your Unity project panel, right click, select _Create -> Pinball -> Sound_ and choose the type of sound asset you want to create. All sound asset types have the following properties:

<img src="common-sound-asset-options.png"  alt="Common sound asset options" width="367" class="img-fluid float-end" style="margin-left: 15px; margin-bottom: 10px">

- **Description**: You can enter any text here. This field is only for diplay. Use it to describe the sound, when it should be used, how it was recorded, or just leave it blank.
- **Clips**: A list of audio clips that may be selected for playback. For frequently played sounds, such as that of a bumper, you should provide multiple samples here.
- **Clip Selection Method**: How VPE decides which clip to choose each time the sound is played.
  - Round Robin: The clips will be played first to last in a fixed order.
  - Random: Clips are selected at random.
- **Audio Mixer Group**: The audio mixer group whose effects and settings will be applied to the sound asset when played. VPE comes with a default audio mixer group for each type of sound asset. This enables the VPE player application to provide global volume settings to end users across all tables. The default audio mixer is also responsible for reducing the volume of sound effects and music whenever a callout plays. Your table will lose these benefits if you use your own audio mixer groups.

### Sound Effects

Sound effects are the most common type of sound asset. You should generally choose this type for any sounds other than callouts and music. In addition to those described above, sound effect assets have the following properties:

<img src="sound-effect-asset-options.png"  alt="Common sound asset options" width="367" class="img-fluid float-end" style="margin-left: 15px; margin-bottom: 10px">

- **Type**: In a real pinball machine, would this sound come from a mechanism (Mechanical) or from the speakers (Synthetic)? When a mechanical sound effect is played, VPE uses Unity's spatial audio system to position it in the scene according to the object that triggered it.
- **Loop**: Causes the sound to loop until it is stopped according to table logic. When enabled, additional options for fading in and out are available.
- **Volume Range** and **Pitch Range**: Two sliders with two control knobs each that indicate a range within which volume and pitch will be randomized each time the sound is played. This is a cheap way to produce variation if only one audio clip is available, but it will not sound as good as multiple samples.
- **Cooldown**: If the sound effect is triggered again before the specified number of seconds passes, it will not be played. This is to prevent sound effects from playing twice at the same time, for example when the ball hits two drop targets at once.

### Callouts

Callouts are short voice lines that are typically triggered when the player does something special, like starting multiball. The reason for the distinction between callouts and sound effects is that callouts tend to be much more significant to the player than other sounds. As such, their playback is managed by a table-wide _Callout Coordinator_ component at the root of the table hierarchy that ensures callouts are played one at a time. When triggering a callout, you can select a priority. Whenever a callout is triggered while another is playing, it will be placed in a queue to be played later. New callouts will 'cut in line' in front of any lower priority callouts already in the queue. Callouts also have their own audio mixer group that lowers the volume of sound effects and music whenever a callout is played. (This is called "ducking" in audio technician lingo.)

### Music

Like callouts, music is played indirectly through requests to a table-wide _Music Coordinator_ at the root of the table hierarchy. This ensures your table never plays multiple tracks at once, so you don't have to worry about that in your game logic. Requests to the music coordinator are made with a priority. If multiple requests are active at the same time, the one with the highest priority will play. If multiple requests have the same priority, the most recent one is played. If a new track starts while another is playing, the music coordinator will cross-fade between them according to the _Fade Duration_ setting on the music coordinator component. Music assets always loop: When an audio clip from a music asset finishes, the next clip is chosen according to the clip selection method specified in the asset. This allows you to build playlists using music assets.

## Playback

<img src="editor-coil-sound.png"  alt="Coil Sound Component on a bumper" width="367" class="img-fluid float-end" style="margin-left: 15px; margin-bottom: 10px">

Regardless of which game logic engine you use, VPE provides a few Unity components to trigger the playback of sound assets. _Hit Sound_, _Coil Sound_ and _Switch Sound_ are intended to trigger mechanical sound effects when the ball hits something, a coil is energized, or a switch is closed, respectively. You can add these components to any game objects that have another component to supply the appropriate events. For example, a bumper component supplies all three, because bumpers can get hit and have both a coil and a switch. If the coil or switch that should trigger the sound is part of a device with other coils or switches, you must select it in the drop-down menu on the sound component. You can have as many sound components on one object as you want. If you expect a sound to be triggered in quick succession, you may be interested in the _Multi Play Mode_ setting. It specifies what to do when the sound is still playing when it is triggered again. These are the options:

- **Play In Parallel**: Keep playing the previous sound and start another one at the same time.
- **Do Not Play**: Keep playing the previous sound and don't start another one.
- **Fade Out Previous**: Fade out the previous sound while starting a new one. If the sound is not a looping sound or its fade out time is zero, this is the same as _Stop Previous_.
- **Stop Previous**: Immediately stop the previous sound and start a new one.

Any sound that would come out of the speakers in a real pinball machine should be driven by your game logic engine, but there is technically nothing stopping you from triggering music or a callout when a switch is closed, for example. Additionally, VPE provides the _Music Requester_ and _Callout Requester_ components for testing purposes. These components will trigger callouts and music as soon as they are enabled and cancel the request when they are disabled. To get some music playing as quickly as possible, simply add a music requester component to an enabled object in your table hierarchy and assign a reference to the music asset you want to play.


## Collision sounds

For sounds triggered by a flipper, coil, switch, or other device, see [Mechanical sounds](mechanisms/mechanical-sounds.md).

Add **Collision Sound** to the same GameObject as a physical item and its collider, then assign a **Collision Sound Asset**. Use the **Ball Collision** source on the table root for ball-to-ball impacts. Collider impacts are independent of switch and scoring hit events. Resting contacts, receding candidates and captures do not trigger them.

A collision profile contains its clips and rules. Each matching rule selects one random clip by index, applies an optional per-choice gain, and scales volume by the selected metric. Multiple matching rules play together, allowing a hard target impact to include a playfield bounce. Planar speed uses the solver velocity after impact; planar volume uses the square of its integer speed, matching VP scripts. Vertical metrics use the incoming vertical velocity so landings retain their drop energy. Speed uses the relative normal impact speed, including flipper motion and ball-to-ball approach. Pitch From Speed adds 20 Hz per integer unit of planar velocity, converted to a playback ratio for the chosen clip.

Retrigger Msec is tracked separately for each item and ball, or each unordered ball pair. It suppresses adjacent collision facets without muting another ball. The profile's ordinary sound-bank cooldown is bypassed for collision voices so intentional layers can play together. Upward Surface Only restricts a landing profile to upward-facing impacts from a falling ball. The source stays at the captured impact position. Component volume remains the table's overall level; reusable profiles can keep their normalized response.

Collision voices require a non-looping profile; the inspector reports looping assignments and the runtime rejects them. Moving kinematic surfaces use their relative normal speed at the contact point, while the captured position, normal and ball velocities remain in playfield space.

Impacts retain VPX callback eligibility: they must exceed the contact cutoff and meet the item's hit threshold even when scoring hit events are disabled. Flipper impacts retain VPX's 250 ms per-flipper callback debounce and exclude contacts reported as a simple Hit instead of Collide. The per-ball profile retrigger clock applies after these solver eligibility checks.

Profiles, rule parameters, component source and gain, and every referenced clip are included in the .vpe package and restored by the runtime importer. Collision sounds do not implement rolling audio.


## Player processing

Opening the pause menu fades game audio to silence over approximately 100 ms before pausing playback. Continuing resumes from silence and fades back up over 100 ms. Sound previews remain available while paused. The transition is temporary: it preserves saved volume and processing settings and resets when leaving the table.

In the Player, open **Settings → Audio → Effects**. The controls preview live. **Apply** in the fixed footer saves them for the game; **Revert** restores saved settings. Unapplied edits stay available when you return to the game or switch editing scope, and the footer identifies them as unsaved. A failed Apply preserves the draft and reports the failure instead of discarding it. **All tables** and **This table** at the top right select which sound preferences you are editing. The scope note names the table and explains inheritance. **Use settings from All tables** removes its override. Volume and playback controls inside the separately labelled global section continue to apply to every table.

**Original** disables processing. **Desktop room** and **Headphones** add subtle ambience to mechanical sounds; **Night** reduces the gap between quiet sounds and loud hits. Adjusting a setting changes the preset to **Custom** and clears its highlight. EQ, compression, room ambience and peak protection each have their own switch; inactive controls are hidden. Each clearly labelled **Advanced** section expands only that effect's detailed controls. Individual sound groups can be selected separately in the advanced group selector.

**Play flipper** auditions an actual recording through the selected sound settings, including while the game stays paused. **Play original** auditions the same recording with effects temporarily bypassed; it does not change saved settings. Both previews are bounded to three seconds, and leaving settings stops them. Playback details include output and gain-reduction meters. The sample-peak limiter retains approximately 1 ms of lookahead; device buffering is additional.

These preferences belong to the Player, are never packaged in a table, and need neither an asset-library dependency nor a new table export. The Player includes the preview recording with its source credit and asset-library license. Authored custom mixer routes, unsupported clips and externally owned ROM playback keep their existing route. Where the native mixer can't start, the Player plays through Unity without these effects. SSF and surround calibration are separate from this stereo release.

### Outputs

On Windows, the **Output mode** under **Settings → Audio → Output** is **Exclusive** unless you choose otherwise: the Player takes the device for itself alone, so other apps can't play on it meanwhile. If an audio driver accepts a small exclusive buffer period that it cannot clock at the stream's sample rate, the Player automatically steps up to the greater of 10 ms and the device's default period and falls back to **Normal** (shared) output if exclusive playback still cannot keep pace. Choose **Normal** to share the device with other apps, or **ASIO** to play through your audio interface's own driver, which has by far the least delay.

The same page chooses the device the Player plays on and, for a device with more than two channels, the pair of channels. **More outputs** has four outputs, A to D, each a card with a switch: other channels of the same device (a 7.1 sound card, an ASIO interface with several outputs), or another device. Select a card to choose its device and channels. Once an output is on, **Where each sound plays** sends each kind of sound to the main output or to one of them, and **Test** plays a short noise there, left then right. The kinds are mechanical sounds, ball rolling and game sound. Game sound is everything the cabinet speakers of the real machine play: the stream of the game's ROM or emulated sound board, and music, speech and effects a table or a plugin plays besides it. A cabinet can play the game sound on the backbox speakers and the mechanical sounds on the cabinet's speakers or exciters this way.

Mechanical sounds and ball rolling each have a **Surround** switch, which plays them on two pairs of speakers or exciters: **Front** is the output near the player, **Back** the one near the backbox. Every sound then comes from where it is on the playfield, left to right and front to back. The two pairs need two different outputs, for example the rear and side channels of a 7.1 card.

Every output has its own processing and limiter. The main output has the least delay. Other channels of the main device play in time with it; another device plays 30 to 50 ms later, because the two devices run on their own clocks. Keep the sounds that have to be on time, like the flippers, on the main output. When a device isn't connected, its sounds play on the main output.
