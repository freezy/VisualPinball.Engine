# Changelog

*This documents all notable changes to the Visual Pinball Engine and its dependent projects.*

## Unreleased

Built with Unity 6.5

### Added

- Guided slingshots now correct the outgoing kick angle by default in standard physics. Tune the angles and positions on each Rubber Slingshot. Re-export tables for items schema 12.

- Motion controllers expose a Moving event for motor sound loops. Wire rails, magnets and spring hinges can now emit collision sounds.

- Table authors can tune flipper linkage play, stiffness and damping, lower stop stiffness and damping, and rubber modulus and damping in Unified Drives. Re-export tables with this version before playing.
- Mesh contacts retain their clipped area when the coupled contact solve stalls, preventing excessive rebound at rail edges.
- Balls stretching the same guided rubber span now share the cord tension in unified physics.
- Unified physics couples swinging gate wires, spinner plates, bumper skirts, powered rings and motorized turntables to ball impacts.
- Table authors can enable experimental unified physics on the Physics Engine component. The table package saves this choice. A coupled Newton solver models simultaneous ball and surface contacts, rubber grip, flipper coils and mechanical plunger release. Static guided rubbers use their baked post wraps and free spans to compute tension, deflection and rebound.

- A plunger can move a shooter knob along with its rod: link the knob's object, typically the one on the outside of the cabinet, in the plunger's *Knob* field. It follows the keyboard, coils and an analog plunger, and is exported with the table.
- VR graphics for render pipelines: `VpeVrGraphics` applies a Performance, Balanced or Quality profile on top of the `VR` quality level, separately from the desktop's graphics settings, and `VpeGraphics.TargetCamera` points the HDRP and URP appliers at the headset camera. Headsets render at the reference exposure, with MSAA or TAA, and without screen-space reflections and global illumination, ray tracing, upscalers, motion blur and depth of field.

- Primary and secondary table authors can each carry a list of roles with titles and optional descriptions, included in `.vpe` exports and ancestry credits.

- Experimental Player video settings for NVIDIA Reflex on Windows/DX12, a one-frame render queue, and late flipper sampling. Each can be switched independently for latency comparisons.

- The Player's Nudge settings list connected analog devices, with independent switches, live axis plots, U-HID-G axis mapping, and shared cabinet weight.

- Plugin helpers resolve table-local media directories by controller namespace and game ID, with case-insensitive matching for VPX folder layouts.

- Windows Open Pinball Device support for Pinscape Pico with named nudge axes, firmware scale presets and preassigned cabinet buttons. The updated NativeInput library is required for OPD discovery.

- Shared Pinscape joystick nudge setup and sampled rest calibration in the editor and Player, with explicit velocity presets, device-axis selection, editable SI scales, and sensor state reset on disconnect.

- Closed shared cabinet output roles with independent LCD/HD game display routing and preserved custom scene bindings.

- Cabinet output content rotation, mirroring, and explicit-load inset composition with asymmetric GPU validation.

- Shared cabinet display configuration contracts, deterministic surface ranking, and an owned SDR output-copy target with GPU and native-window validation probes, preparing centralized Player display routing.

- Extensible shared plugin settings sections for paths and multiple mixer channels, with canonical plugin-owned values and provider validation for global edits.

- Smooth 100 ms master fades when opening and closing the Player pause menu, with rapid-toggle cancellation and independent sound previews.

- Player-owned stereo DSP with per-bus/output parametric EQ, linked soft-knee compression, a shared Signalsmith FDN room return, and final linked sample-peak limiting. Sound settings offer Reference, Desktop Room, Headphones and Night presets, live preview/Apply/Cancel, per-table overrides, meters and bounded preset copy/paste. Listening preferences stay outside `.vpe` tables; physical SSF remains a separate milestone.

- An opt-in central stereo PCM renderer with semantic sound buses, persistent player trims, packaged sound-bank routing, bounded native voice/stream transport and gain-aware PinMAME playback takeover. Reference remains the default.

- An isolated native audio-routing developer probe for stereo preservation, eight-channel generator transport and the proposed cabinet/backbox path, with offline fixtures and standalone Unity callback diagnostics. The documented stereo spatializer input selects a central PCM renderer candidate; production audio processing and physical SSF validation remain pending.

- Material-driven rolling audio with separate ball sound tags, support-contact tracking, speed-dependent gain and pitch, optional material boundary sounds and packaged response graphs. Missing ball/surface pairs remain silent unless a fallback is assigned explicitly.

- Collision sound profiles for velocity-dependent sample selection, gain, pitch and layers, with captured solver impacts, spatial playback, independent multiball retriggering and packaged samples. Moving kinematic surfaces use relative impact speed, and collision components reject looping profiles.

- Mechanical sound components for flipper attacks/reflips/releases, named mechanism events, successful kicker releases, cabinet input and passive solenoids, with per-owner sound cooldowns and packaged sound-bank references. Named-event loops resume immediately when their mechanism becomes active again. Passive solenoids also support direct wire destinations.

- Guided rubbers: a rubber wraps the slots of the Rubber Guides on its posts, is created around the selected guides, and refits itself whenever a guide moves or a slot changes, with a roundness for its free spans and a rest length ([Documentation](https://docs.visualpinball.org/creators-guide/manual/mechanisms/rubbers.html)).
- Rubber slingshots: a slingshot on one free span of a guided rubber, added from the rubber's scene handles or a wizard, with a generated slingshot wall that kicks the ball and closes the switch, a self-wired or game-logic-driven coil, an arm swung by a Motion Controller set up in one click, and a deformation renderer that pushes the cord out with the arm ([Documentation](https://docs.visualpinball.org/creators-guide/manual/mechanisms/slingshots.html)).
- Insert presets: lamp presets (incandescent and LED, with bulb colour, fade times and an output factor), color presets (tint, cavity, lamp emission and the cover's tint and haze) and look presets (Clear Plastic, Colored Plastic), each owning its values. Materials link to a preset and follow it, and the fields a linked color preset owns are locked in the material.
- Every insert shape in the library is a prefab variant that owns its bake. A library insert whose geometry changes is forked into the project with *Edit in project*, for that insert alone or for every insert of the same prefab, material and shape in the scene, keeping the library's cover material.
- A stippled insert pattern: a grid of bumps over the raised floor, set by their spacing, size and height.
- A Mirror option for the flash insert shape.
- The hybrid insert material's Clarity, Cavity Color, Cavity Spread and Cavity Contrast: a clear insert shows the lamp board under it, lit by room light, lamp or no lamp.
- Room Return for clear inserts: room light that comes in through the top, reflects in the grooves and leaves through the top again, followed through the groove, normalised by the sky's brightness and lit by whatever lights the insert. Room Blur and Room Return Exposure soften and scale it.
- Flecks on the hybrid insert material: the nicks along a moulded rib's ridges, dashes that glint with the lights, with a Fleck Size.
- Mottle clouds the unlit insert plastic, blotches lighter and darker than the rest, set by Mottle Amount and Mottle Size.
- Surface grain is drawn in the hybrid insert material instead of baked, as fine at any zoom.
- Insert bakes write the optical maps at a fraction of the normal map's size, cut seams along creases steeper than 15 degrees for sharp facets, go down to 256 pixels, and fall back to Blender's packer when UVPackMaster crashes.
- Packaged inserts keep their GLB meshes, shader materials, lamps and cover depth, with their authoring data in an editor sidecar.
- Toolbox buttons and thumbnail camera presets for inserts and wire rails.
- Assets dropped on the playfield go into or beside the selected object, depending on whether it is a prefab, with a label saying where.
- Light groups pick which lamp of a multi-bulb light they drive, in a reorderable list.
- Lamp Manager has a table lighting row: the kind of bulb the whole table is lit by, and a table-wide insert brightness packed with the table as the player's default.
- Device pickers accept a GameObject dropped on them; an insert dropped into a light group, for example, takes its Insert Light.
- Asset Browser: copy and paste of asset metadata, and previews lit and exposed like a table instead of Unity's default preview.
- Material variation tiles in the Asset Browser can be dragged onto the playfield, previewing and placing the prefab with the displayed material combination.
- Search boxes in Switch, Coil and Lamp Manager filter rows by ID or description, ignoring case. Manager toolbars scroll horizontally with the mouse wheel when their controls exceed the window width, without a visible scrollbar.
- Prefabs dragged from the Asset Browser or Project window preview under the cursor on the playfield and drop at their mounting height, with prefab links and Undo preserved. Playfields need no Unity collider for placement.
- Custom insert outlines from a flat, closed wire or filled mesh, with Inspector validation, shared corner rounding, extrusion, channels, holes, all patterns, and normal/optical baking. Custom source meshes are preserved in the editor sidecar when packaging and restored for editing; the player uses the finished GLB mesh.
- A flash insert's engraved line: a thin trough a little way in from the raised middle's edge, in the starburst's place, chosen under Pattern with its inset, width, depth and rounding. The trough is geometry for the bake alone: while a bake fits, the middle's triangles give way to a plain flat island carrying the maps, the middle's chart having kept its projection through the bake so any triangulation of it carries the map. A geometry change makes the bake stale, and until the next bake the insert's renderer is off and the geometry to be baked is drawn in the scene instead, a yellow see-through body under its wireframe the way a collider preview is drawn, so the line can be tuned without a bake for every step.
- The insert's spill light is a wide spot under the insert pointing up, cheaper than the point light above it that earlier inserts got and aimed; an insert that still has a point light offers to turn it round.
- The hybrid insert material takes up to four virtual bulbs, for a banana with its bulbs in a row: each with a position, a level and a colour of its own, the radius shared, every bulb adding its own halo in its own colour, and each bulb a lamp of its own in Lamp Manager, picked in the Element column by the name the Insert Light gives it, RGB channels included. Every lit bulb lights the body by the inverse square of its distance over the Lamp Spread, bulbs that are off taking nothing away, and Tint With Lamp follows the nearest lit bulb, on the body and the cover alike.
- Insert material templates: the look of an insert's hybrid material and clear cover, everything but the baked maps and the virtual lamps, saved as an asset and put on other inserts from the insert's Material Template section. Clear and Colored ship with the HDRP package; the look of any insert can be saved as another.
- The insert light has the Light's State, Blink Pattern, Blink Interval and fade speeds: the status it starts the game in, how it blinks and how fast it fades when the game drives it; and the insert components carry an insert icon of their own, in the inspector and in Lamp Manager.
- A Start for the rings insert pattern: how far out from the centre the rings begin, leaving a flat disc in the middle.
- A Stipple Offset that moves the grid of stipples across the surface, and a negative stipple height that sinks the stipples into it.
- A Whole Only toggle for the stippled insert pattern: off builds every stipple the surface reaches and cuts it off at the outline, instead of only those that fit on it whole.
- A Roundness setting for the ribbed and rings insert patterns, rolling their ridges and grooves over from sharp creases towards a moulded wave, in the mesh and its normals.
- A gem insert pattern: a flat table with rows of triangular facets zigzagging out from it to the edge, set by the centre, the number of sides, the table's size, the row length, how evenly the facets meet the edge and the height, under Pattern beside the other reliefs.
- A rings insert pattern: concentric ridges and grooves round a centre across the raised floor, set by the centre, the ridge-to-ridge width and the height, under Pattern beside the starburst and the ribs; the bake tells the hybrid material, so the facet variation follows the rings.
- A ribbed insert pattern: parallel ridges and grooves across the raised floor, set by the direction they run, the ridge-to-ridge width and the height, in the starburst's place under Pattern; the bake tells the hybrid material which it found, so the facet variation follows the ribs.
- The hybrid insert material's mottle and grain are three-dimensional noise, the same on any slope: laid over the floor with a share of the height, they were sheared into streaks along one slope of every starburst ridge. The bake's cavity glow is blurred wider, taking out the plateaus the light bouncing between steep pleats left on each facet.
- The insert cover is the top of a slab of plastic as deep as the insert: HDRP's planar refraction bends the view into it by an index of refraction, so the ribs are seen a third nearer than they lie and the top reads as a surface, and the light takes the cover's tint over a tint depth on its way up, deeper the longer its path, so a coloured insert is coloured plastic rather than a lit tray under a pane. The insert writes the slab's thickness into the cover for its own depth.
- The hybrid insert material keeps the bulb in view from every angle: a starburst facet steep enough to trap the view ray inside the plastic, or to throw it out sideways, hands the ray to the straight path instead of losing the bulb, as a narrow-spoked starburst did when seen along its length.
- The hybrid insert material has Lamp Spread: how far from the virtual lamp the lit look reaches before it has fallen to half, so raising Max Brightness brightens the bulb region without flooding the whole body.
- Insert Light has Tint With Lamp: the hue and saturation of the clear cover's haze and of the body turn towards the lamp's while the lamp is lit, in proportion to its intensity and never their brightness, so a coloured lamp is not milked by a grey cover and a lamp that is off leaves both their own colour.
- An insert keeps the material it is given: a bake goes into the material the insert wears when that carries the bake's maps, such as a copy made for another colour, or into a copy of it otherwise, and never puts an older material back. The cover is whatever the renderer's second slot holds. The hybrid material's baked maps and starburst are editable, to be put back after another material's properties were copied over them.
- An arrow insert shape: an arrowhead on two feet with a notch cut up into its base, set by the notch's depth and width and the tilt of the feet, with fillets at the tip, the notch, the inner corners and the feet; it covers the scooped arrow, the arrowhead with a hollow base and the chevron, and fills its width and height exactly.
- A bullet insert shape: a flat base, straight sides up to the shoulders, and flanks that lean in as tangents to a round tip, with fillets on the shoulders and the base corners; the width and height are exact.
- A flash insert shape, the lightning bolt: width, height, tip width, notch depth and step height, with fillets of their own on the tips, the spikes and the notches; it fills its width and height exactly.
- A diamond insert shape, with its own fillets on the side points and on the top and bottom, and a shear that leans it over; the fillets and the shear leave the width and height exactly as set.
- A banana insert shape: a band bent round a circle of a given diameter, with rounded ends, set by its thickness, angle and vertex counts, with a button that centres the starburst on the circle; every option of the other shapes works on it.
- A circle insert shape, drawn as a regular polygon of a chosen diameter and vertex count, with every option of the other shapes.
- The insert's channel is optional: without it the floor is the outline itself, straight down, flat or with the starburst; holes and the bottom bevel need a channel. Depth is now the floor's own depth, with the channel sunk below it.
- The insert's starburst can be switched off, keeping the raised floor flat, and its holes are listed one per line.
- The Insert and Insert Light inspectors are grouped into sections with a tooltip on every control, controls that would do nothing greyed out, and a top view of the insert's outline, raised floor, starburst and holes.
- Insert bakes record the insert they were made for, so a duplicated insert, wherever it ends up, bakes into a folder of its own instead of over the original's.
- Inserts whose bake lives in a read-only package have their bake options locked, with Fork to Project copying the bake into the project as a material variant that keeps following the package's tuning and baking there from then on.
- Insert Light is directly selectable in Lamp Manager and light groups, with ROM on/off, fading, RGB channels, wire events and editor previews driving both the lens and spill light.

- Fine surface grain in the insert normal bake, with adjustable strength and size in VPX units; optical bulb normals and the clear cover remain independent.

- Optional clear insert cover in a second material slot, using any assigned material or automatically detecting and aligning the playfield's normal map across insert position, rotation and scale changes.
- Hybrid insert materials expose Min Brightness for a darker, adjustable unlit body while the bulb and spill remain off at zero intensity.
- Optional hybrid insert optics bake: neutral cavity illumination and sharp optical normals for the HDRP virtual lamp shader, with face contrast, stable optical variation, independent runtime RGB/fading, and insert brightness controls linked to a real spill light.
- Trough ball queues are prefab-aware: one prefab per slot, drained balls return as their own prefab, and the ball manager scales relative to the prefab's radius ([#578](https://github.com/freezy/VisualPinball.Engine/pull/578)).
- Simulation trace: a per-tick, per-frame and lock ring buffer written to `Logs/SimulationTrace`, switched on the Simulation Thread component or with `-simulation-trace` ([#577](https://github.com/freezy/VisualPinball.Engine/pull/577)).
- Portable content bundles in `.vpe` packages: hash-addressed directory trees with a verified extraction cache, path-traversal protection and per-content user consent ([#574](https://github.com/freezy/VisualPinball.Engine/pull/574)).
- Cylindrical surface magnets with configurable damping and a hit switch.
- Pinball 2000 video output: a 24-bit video frame format rendered through the display texture path with overlay blending ([#573](https://github.com/freezy/VisualPinball.Engine/pull/573)).
- Motion Controller: a generic coil-driven motion with position switches, arbitrary position targets and an edit-mode preview, with Motion Transform followers ([Documentation](https://docs.visualpinball.org/creators-guide/manual/mechanisms/motion-controllers.html)).
- Gate and spinner colliders take a single offset instead of Z-Low, Distance and Z-Position, and the playfield's backside collider can be replaced.
- Drag points are Unity Splines: VPX drag points convert losslessly to Bezier knots, edited with Unity's spline tools, with double-click to add or remove knots ([#567](https://github.com/freezy/VisualPinball.Engine/pull/567)).
- Collider meshes get Read/Write enabled automatically, with an error when they can't be.
- Magnets: attract, repel, grab, hold and eject, with a force profile matching VPX's `cvpmMagnet` or a physical one with coil rise and decay, spatial magnets mounted on mechanisms that carry the ball in 3D, and PWM strength from the ROM ([#561](https://github.com/freezy/VisualPinball.Engine/pull/561), [Documentation](https://docs.visualpinball.org/creators-guide/manual/mechanisms/magnets.html)).
- Turntables: a spinning disc with motor and direction coils and VPX-compatible tangential force ([#561](https://github.com/freezy/VisualPinball.Engine/pull/561)).
- Coils carry a normalized strength for PWM-driven devices.
- Cabinet nudging: keyboard nudge with damping, an analog cabinet sensor model with a Kalman filter, and render-only table motion ([#560](https://github.com/freezy/VisualPinball.Engine/pull/560), [Documentation](https://docs.visualpinball.org/creators-guide/manual/nudging.html)).
- Plumb-bob tilt simulation driven by cabinet acceleration, and a Tilt Bob component that is either simulated or a real mapped switch ([Documentation](https://docs.visualpinball.org/creators-guide/manual/mechanisms/tilt-bobs.html)).
- KL25Z and Pinscape accelerometer calibration in the Simulation Thread inspector, with live axis graphs and mount orientation.
- Moving kinematic colliders pass their velocity and friction to the ball, and step their pose per physics tick so fast movers don't tunnel through it ([#559](https://github.com/freezy/VisualPinball.Engine/pull/559)).
- A `vpe.insert` material type in packages, and packaged audio clips load at runtime.
- Display hook for external DMD output: an external package such as DMD Extensions can own a display and drive real, virtual or colorized DMDs from the gamelogic engine's frames ([#558](https://github.com/freezy/VisualPinball.Engine/pull/558)).
- Package screenshots of the table, cabinet and backbox with lamps on and off, with Cabinet and Backbox marker components.
- Runtime loading of `.vpe` packages, asynchronous with progress, for the player app ([#557](https://github.com/freezy/VisualPinball.Engine/pull/557)).
- Packages store lossless source textures and the player cooks them on first load (BC7 on the GPU, optional zstd cache), so a large table loads in about a second after its first start ([#557](https://github.com/freezy/VisualPinball.Engine/pull/557)).
- The `.vpe` format is glTF-based, with a `manifest.json`, stable node IDs and a versioned specification ([Documentation](https://docs.visualpinball.org/developer-guide/packaging/index.html)).
- Asynchronous, cancelable package export, compression options and materials-only import ([#557](https://github.com/freezy/VisualPinball.Engine/pull/557)).
- Simulation thread: physics at 1 kHz and gamelogic timing run on a thread of their own, with triple-buffered shared state ([#552](https://github.com/freezy/VisualPinball.Engine/pull/552), [Documentation](https://docs.visualpinball.org/developer-guide/threading-model.html)).
- Native input polling, independent of the frame rate and fed straight to the simulation thread, for lower flipper latency ([#552](https://github.com/freezy/VisualPinball.Engine/pull/552)).
- PinMAME runs in step with the simulation thread: switches are forwarded from it, its time fence follows the simulation clock, and coils that support it, such as flippers and gate lifters, are dispatched straight into physics ([#552](https://github.com/freezy/VisualPinball.Engine/pull/552)).
- Frame pacing overlay with FPS, CPU busy time, the physics loop and input latency.
- Plunger "fire and pull back" mode for kickbacks ([Documentation](https://docs.visualpinball.org/creators-guide/manual/mechanisms/plungers.html)).
- Physics render mask, showing only the components that take part in physics ([#554](https://github.com/freezy/VisualPinball.Engine/pull/554)).
- VPX import options: dump the table script, render bumpers as colliders, skip images and sounds, import only collidables, and use one material for all objects ([#554](https://github.com/freezy/VisualPinball.Engine/pull/554)).
- Developer guide: setup, the threading model, packaging, and designs for accelerometer input, B2S and DOF integration ([Documentation](https://docs.visualpinball.org/developer-guide/index.html)).
- Asset and package reference locator tools ([#550](https://github.com/freezy/VisualPinball.Engine/pull/550)).
- Spinner mass, and lever animation offsets for spinners and gates.
- Event Rotate and Event Translate components, moving or rotating an object on device events from bumpers, flippers, kickers, troughs and others.
- Switch Animation component for rollover and trigger wires, and a new drop target animation component ([#546](https://github.com/freezy/VisualPinball.Engine/pull/546)).
- Asset Browser: material defaults, combination rules, decal variations, grouping, moving assets between libraries and a clean-up tool for wrongly linked assets; thumbnails are WebP.
- Debug Shot component: click and drag to shoot the nearest ball, Space to repeat, Ctrl for a new ball; and a debug keyboard shortcut manager.
- Runtime camera controller with smoothing, target lock and ball lock.
- Asset library style guide ([#530](https://github.com/freezy/VisualPinball.Engine/pull/530), [Documentation](https://docs.visualpinball.org/creators-guide/editor/asset-library-styleguide.html)).
- Music and callout sound assets, coordinated by a music coordinator (a priority stack with cross-fades) and a callout coordinator (a priority queue with a minimum pause), a default audio mixer that ducks music and effects during callouts, and multi-play modes for re-triggered sounds (thanks @arthurkehrwald, [#521](https://github.com/freezy/VisualPinball.Engine/pull/521), [Documentation](https://docs.visualpinball.org/creators-guide/manual/sound.html)).
- One import menu for both `.vpx` and `.vpe` files ([#526](https://github.com/freezy/VisualPinball.Engine/pull/526)).
- Drop target banks support inactive targets, and drop and hit targets support front and back colliders.
- The `.vpe` package format: a single file with JSON payloads and GLB collider meshes, packing every component, mechanism, display and sound with its references and mappings ([#515](https://github.com/freezy/VisualPinball.Engine/pull/515)).
- Spring-hinge bash toys with a finite-inertia analytic box collider, reciprocal Spatial magnet holds, packaged player reconstruction, editor setup/handles, and a Play Mode qualification sample.
- Motion Transform input ranges for animating a follower during only part of its source travel.
- Wire Rail component with native spline authoring, fixtures (rings, rungs, cradles, stands, hairpins, and elbows), and an inferred ball-channel collider ([Documentation](https://docs.visualpinball.org/creators-guide/editor/wire-rails/index.html)).
- Free transformation ([#500](https://github.com/freezy/VisualPinball.Engine/pull/500))
- Kinematic collisions ([#460](https://github.com/freezy/VisualPinball.Engine/pull/460))
- Flipper tricks by nFozzy ([#436](https://github.com/freezy/VisualPinball.Engine/pull/436))
- Asset Library now has thumbnails.
- Documentation for score reels.
- Score Motor Component ([#435](https://github.com/freezy/VisualPinball.Engine/pull/435), [Documentation](https://docs.visualpinball.org/creators-guide/manual/mechanisms/score-motors.html)).
- Scale support for rubbers.
- Slingarm coil arms can now be any game objects, not just primitives ([#432](https://github.com/freezy/VisualPinball.Engine/pull/432)).
- Gate Lifter Component ([#418](https://github.com/freezy/VisualPinball.Engine/pull/418), [Documentation](https://docs.visualpinball.org/creators-guide/manual/mechanisms/lifting-gates.html)).
- Asset Browser ([#412](https://github.com/freezy/VisualPinball.Engine/pull/412))
- Trigger meshes can now be easily scaled ([#374](https://github.com/freezy/VisualPinball.Engine/pull/374))
- We got a new game item called *Metal Wire Guide* (thanks @Cupiii, [#366](https://github.com/freezy/VisualPinball.Engine/pull/366))
- A *Collision Switch* component ([#344](https://github.com/freezy/VisualPinball.Engine/pull/344), [Documentation](https://docs.visualpinball.org/creators-guide/manual/mechanisms/collision-switches.html)).
- A *Rotator* component ([#337](https://github.com/freezy/VisualPinball.Engine/pull/337), [Documentation](https://docs.visualpinball.org/creators-guide/manual/mechanisms/rotators.html)).
- A *Teleporter* component ([#336](https://github.com/freezy/VisualPinball.Engine/pull/336), [Documentation](https://docs.visualpinball.org/creators-guide/manual/mechanisms/teleporters.html)).
- A *Drop Target Bank* component ([#333](https://github.com/freezy/VisualPinball.Engine/pull/333), [Documentation](https://docs.visualpinball.org/creators-guide/manual/mechanisms/drop-target-banks.html)).
- Editor: Enable manual trigger for coils, switches, lamps and wires during gameplay ([#332](https://github.com/freezy/VisualPinball.Engine/pull/332))
- Support for dynamic wires, also known as *Fast Flip* ([#330](https://github.com/freezy/VisualPinball.Engine/pull/330), [Documentation](https://docs.visualpinball.org/creators-guide/editor/wire-manager.html#dynamic)).
- Component for light groups, allowing easy grouping of GI lamps. ([#330](https://github.com/freezy/VisualPinball.Engine/pull/330) [Documentation](https://docs.visualpinball.org/creators-guide/manual/mechanisms/light-groups.html)).
- Slingshot component ([#329](https://github.com/freezy/VisualPinball.Engine/pull/329), [Documentation](https://docs.visualpinball.org/creators-guide/manual/mechanisms/slingshots.html)).
- Create insert meshes ([#320](https://github.com/freezy/VisualPinball.Engine/pull/320)).
- Full support for custom playfield meshes.
- Remove Hybrid Renderer ([#316](https://github.com/freezy/VisualPinball.Engine/pull/316)).
- Create and use Unity assets when importing ([#320](https://github.com/freezy/VisualPinball.Engine/pull/302)).
- Native support for nFozzy flipper physics ([#305](https://github.com/freezy/VisualPinball.Engine/pull/305)).
- Automated camera clipping ([#304](https://github.com/freezy/VisualPinball.Engine/pull/304/files)).
- DMD and segment display support ([Documentation](https://docs.visualpinball.org/creators-guide/manual/displays.html)).
- Plugin: Mission Pinball Framework ([Documentation](https://docs.visualpinball.org/plugins/mpf/index.html)).
- Gamelogic Engine: Support for hardware rules ([#293](https://github.com/freezy/VisualPinball.Engine/pull/293)).
- Support for Extended ASCII strings ([#291](https://github.com/freezy/VisualPinball.Engine/pull/291)).
- Support for Elasticity Falloff in walls (added in VP 10.7) ([#291](https://github.com/freezy/VisualPinball.Engine/pull/291)).
- Support for table notes (added in VP 10.7) ([#291](https://github.com/freezy/VisualPinball.Engine/pull/291)).
- Slow motion during gameplay ([#288](https://github.com/freezy/VisualPinball.Engine/pull/288)).
- [Lamp Manager](https://docs.visualpinball.org/creators-guide/editor/lamp-manager.html) ([#282](https://github.com/freezy/VisualPinball.Engine/pull/282)).
- The VPE core is now also available on [NuGet](https://www.nuget.org/packages/VisualPinball.Engine/).
- VPE is now packaged and published on every merge!
- Native trough component ([#229](https://github.com/freezy/VisualPinball.Engine/pull/229), [#248](https://github.com/freezy/VisualPinball.Engine/pull/248), [#256](https://github.com/freezy/VisualPinball.Engine/pull/256), [Documentation](https://docs.visualpinball.org/creators-guide/manual/mechanisms/troughs.html)).

### Changed

- Experimental unified physics reuses collision searches across substeps, precomputes curved rubber segments and reduces solver work for rolling balls and simultaneous impacts. Settled contacts and held flippers can advance without forcing the entire table to take short steps.
- Unified flippers now model linkage slack, overshoot and rest pad rebound. Released plungers include sleeve friction and steel stops. Automatic plungers launch with a two-pronged steel fork.

- Table versions accept an optional `v` prefix and prerelease/build suffixes, such as `v1.0.0-alpha1+build.1`. Removed the inspector's patch version bump button.
- The items schema version of `.vpe` packages goes up with every breaking change. The player refuses a table with a version outside the range it loads and says what changed, instead of loading it half-working; during alpha and beta such tables are exported again rather than migrated. A package also records the oldest items schema a player needs to load it, so an older player keeps loading tables from newer builds unless they changed something it would load wrongly.
- Opening a `.vpe` package checks its structure but no longer hashes its whole payload, which held up the first load after each export for tens of seconds. The editor's "Verify VPE package…" menu still runs the full check.
- Upgraded from Unity 2022.3 to Unity 6, and later to Unity 6.5 with HDRP 17. New dependencies: Unity Splines and NativeTrees.
- Hybrid optics are on by default for newly lit inserts, and RGB-mapped lamps are treated as game-driven LEDs.
- The VPE editor menus and the insert shaders are under *Pinball* instead of *Visual Pinball* ([#520](https://github.com/freezy/VisualPinball.Engine/pull/520)).
- `IGamelogicEngine.Init` is asynchronous, so engines such as MPF connect without blocking (thanks @arthurkehrwald, [#504](https://github.com/freezy/VisualPinball.Engine/pull/504)).
- `IApiCoil.OnCoil` takes a float strength instead of a bool.
- Sound assets have a type (synthetic or mechanical), only effects can be spatial, and spam protection moved from the component to the asset ([#521](https://github.com/freezy/VisualPinball.Engine/pull/521)).
- Animations are published through generic value emitters, with the animation code in per-item animation components ([#546](https://github.com/freezy/VisualPinball.Engine/pull/546)).
- Flipper tricks follow the current nFozzy and rothbauerw implementations.
- Surfaces collide with their render mesh, keeping the side mesh for slingshot colliders.
- Kinematic octree rebuilds are Burst-compiled, and moving kinematic items are kept out of the octree ([#577](https://github.com/freezy/VisualPinball.Engine/pull/577)).
- The broad phase queries with the ball's swept bounds instead of the full physics step, cutting the worst tick's hit tests by an order of magnitude ([#577](https://github.com/freezy/VisualPinball.Engine/pull/577)).
- The UPM package is signed before publishing.
- Renamed Actuator and Actuator Transform to Motion Controller and Motion Transform in components, APIs, editor menus, and documentation; packages keep their identifiers and coil mappings.
- Removed DOTS in favor of Jobs with Burst ([#459](https://github.com/freezy/VisualPinball.Engine/pull/459))
- All geometry is now in world space.
- Removed internal ID in gamelogic engine API ([#408](https://github.com/freezy/VisualPinball.Engine/pull/408))
- When importing, meshes are now saved as easily editable `.fbx` files instead of Unity's internal format ([#387](https://github.com/freezy/VisualPinball.Engine/pull/387)).
- Revised rubber mesh generation ([#384](https://github.com/freezy/VisualPinball.Engine/pull/384)).
- APIs for RGB lamps and Visual Scripting ([#382](https://github.com/freezy/VisualPinball.Engine/pull/382)).
- Playfield is now rotated to the correct angle during gameplay ([#370](https://github.com/freezy/VisualPinball.Engine/pull/370)).
- Decouple light components from transformation override ([#350](https://github.com/freezy/VisualPinball.Engine/pull/350)).
- Refactored drag points. They are nicely separated and typed now.
- Collider debug view is now much faster and intuitive. It's also activated per default when there is no visible mesh.
- Drop and hit targets are now different components.
- Kicker is now a coil device with different coils for different angles/forces.
- Ground truth of data is now the scene, not the imported data anymore ([#302](https://github.com/freezy/VisualPinball.Engine/pull/302)).
- Plunger is now a coil device, meaning it can both be pulled back and fired through different inputs.
- Move render pipelines into separate repos ([#259](https://github.com/freezy/VisualPinball.Engine/pull/259)).
- Put game-, mesh-, collision- animation data into separate components ([#227](https://github.com/freezy/VisualPinball.Engine/pull/227), [Documentation](https://docs.visualpinball.org/creators-guide/editor/unity-components.html)).

### Removed

- NuGet packages of the core are no longer published.
- The `[MovedFrom]` mappings from the old Actuator and wire rail fixture names; existing tables have been migrated.
- The legacy VPX table patcher and its import option, including `IPatcher`, `PatcherManager`, the render-pipeline material-adapter APIs, and the `applyPatch` import parameters.

### Fixed

- The simulation polls input and coil outputs between short clock corrections after a stall. Unified physics also spends less time calculating coupled contacts on dense meshes.
- Adaptive ROM audio buffers short startup bursts to avoid a partially silent first output period.

- Moving platforms in unified physics can lift resting balls together without launching them or pushing them through closed gates.
- A motor at rest no longer plays its stop sound when the table loads or a sound component is re-enabled. Looping sounds still resume when their condition is active.
- Rolling sounds follow the ball when the Player is on an ancestor of the playfield.

- Unified physics now keeps the ball supported across flat mesh seams where several short edges meet one long edge. It also detects contacts more consistently near the ends of wire segments.

- Fixed a Player crash when unified physics tried to resolve overlapping contacts on the simulation thread.

- Table export now keeps collider meshes separate when two components have the same shortened Unity ID. This prevents a duplicate-key error during export.

- Windows WASAPI exclusive audio output monitors actual hardware callback pacing and automatically steps up to the greater of 10 ms and the device's default period (or falls back to shared output) when a driver accepts a smaller exclusive period than it can clock at the stream's sample rate, preventing live ROM audio drops and stuttering on USB audio interfaces.

- Table loading continues when an unrelated assembly has missing dependencies, and the Player logs the assembly that could not be fully loaded.

- GPU diagnostics include the graphics rendering-thread mode.

- Table exports preserve authored light and renderer shadows. This changes the items, materials and lights schemas. Re-export tables for this build.

- Packaged switch mappings retain the selected device when several devices share one object.

- Cabinet accelerometers that only report changes now move the ball on their first nudge, even before a neutral report arrives.

- Preserve custom playfield collider meshes without an enabled renderer when exporting tables, and load hidden collision meshes without UVs, so authored openings remain functional in the Player.

- The flipper collider gizmo follows the bat's rotation in edit mode so its shape can be compared with the visible mesh.
- A ball held by a moving kicker keeps its height above the kicker, instead of being pulled down to the kicker's base, and balls only passing over it are left alone.
- Devices assigned in the coil, lamp, switch and wire managers survive a recompile or entering play mode, instead of being dropped until the scene is reloaded.
- The mapping pickers show the parent's name next to devices that share a name, like the lamp of every bumper, so they can be told apart and searched.

- Rolling loops retain their playback position when returning to a surface during a crossfade, and authored fade durations apply equally to quiet and loud sounds.

- Packaged tables preserve the drop target's visual animation, its emitter and animation curves, and event-driven rotations such as the Terminator 2 cannon.
- Insert Light fades advance once per frame instead of once per lamp event.
- Packages saved before lamp mappings stored their device's type keep their lamp links.
- A light's extra bulbs stay off until driven, instead of lighting the unused bulbs of other inserts sharing the material.
- Native input goes through the table's Switch Manager key mappings, and hardware-rule wires such as P-ROC flipper rules work under native input.
- Populate no longer adds lamp rows for flasher coils, and updates existing rows to the lamp type the gamelogic engine reports.
- RGB multi-channel lamps are composed per device instead of each channel overwriting the light.
- The player keeps starting when an item fails to initialize.
- Balls created by a kicker spawn at its height and are captured, instead of being launched from playfield level ([#579](https://github.com/freezy/VisualPinball.Engine/pull/579)).
- After a stall the simulation thread caught up every missed tick, so balls raced as if the playfield were steeper; catch-up is capped at 100 ms and resuming from pause doesn't replay the pause ([#577](https://github.com/freezy/VisualPinball.Engine/pull/577)).
- Balls no longer sink into the floor under covers embedded in them from above.
- Slowly touching free balls exchange momentum, and ball stacks keep their support. Slow wall touches, reversed walls and triggers, and embedded playfield contacts are handled consistently with Visual Pinball's recent physics fixes.
- Collider bounds: the flipper's backside, kicker and trigger sphere caps, plunger height and degenerate mesh triangles ([#577](https://github.com/freezy/VisualPinball.Engine/pull/577)).
- Spinner collision speed and direction.
- Transformed colliders: Line3D hit normals, point collider bounds, LineZ endpoints, scale from the basis, and the ball radius in scaled collider space ([#562](https://github.com/freezy/VisualPinball.Engine/pull/562)).
- Input is dropped while the player is paused or unfocused.
- Dot-matrix and segment display shaders, DMD colours, and RGB24 frames rendered upside down ([#548](https://github.com/freezy/VisualPinball.Engine/pull/548), [#549](https://github.com/freezy/VisualPinball.Engine/pull/549), [#558](https://github.com/freezy/VisualPinball.Engine/pull/558)).
- Lamp Manager batch activation, and the faux bulb is hidden when the light is off.
- Asset Browser: replacing an object re-points references to it, applied variation materials survive a reload, and each variation is listed once.
- VPX import: ramp and surface UVs when centring the pivot, randomly missing elements, and textures in the screenshot slot of old files ([#526](https://github.com/freezy/VisualPinball.Engine/pull/526)).
- Bumpers apply their impulse in the physics loop, and their coil events and sounds work again (thanks @arthurkehrwald, [#491](https://github.com/freezy/VisualPinball.Engine/pull/491), [#528](https://github.com/freezy/VisualPinball.Engine/pull/528)).
- Rubber meshes under transformation ([#516](https://github.com/freezy/VisualPinball.Engine/pull/516)).
- Exception when a ball drained while parented to a kicker ([#517](https://github.com/freezy/VisualPinball.Engine/pull/517)).
- Hardware rules are flagged as such (thanks @arthurkehrwald, [#502](https://github.com/freezy/VisualPinball.Engine/pull/502)).
- Burst crash with `NativeParallelHashMap.GetKeyArray()`.
- Multi-bulb inserts spill light from every active bulb, adding their intensities and mixing their colours in linear space.
- Destroying an insert releases its generated mesh without destroying imported or shared meshes.
- Insert rebakes write their texture maps to the resolved location of local packages.
- Applying an insert color preset preserves its material family instead of selecting another insert's baked maps and bulb positions.
- Insert Light components mapped in Lamp Manager never lit from the ROM in a project that enters play mode without a scene reload: the component executes always, so its Awake had run in edit mode only and a later script reload dropped that registration. The lamp player now takes any mapped device that missed its Awake, and the component registers on enable as well.
- Insert rebakes correctly restore the generator UV layout when Blender produces folded UVs, preventing false fallback success followed by overlapping-texel errors.

- Hybrid inserts expose normalized Intensity and Color on the component, driven by ROM lamps at runtime, with unrestricted Max Brightness on the material and matching environmental spill.

- Insert geometry edits rebuild tangent data to prevent HDRP blackouts, keep the current material visible, and show a rebake warning.
- Disappearing objects due to wrong bounding box ([#441](https://github.com/freezy/VisualPinball.Engine/pull/441)).
- Default table import ([#434](https://github.com/freezy/VisualPinball.Engine/pull/434))
- Remaining ball spinning issue should now be solved ([#397](https://github.com/freezy/VisualPinball.Engine/pull/397)).
- Physics error when the ball would stop rotate ([#393](https://github.com/freezy/VisualPinball.Engine/pull/393)).
- Finally, ball rotation is rendered correctly ([#386](https://github.com/freezy/VisualPinball.Engine/pull/386)).
- Ball stuttering when rolling over dropped target ([#375](https://github.com/freezy/VisualPinball.Engine/pull/375)).
- Plunger disappearing due to too small bounding box.
- Fixed switch status when multiple mappings point to the same ID ([#347](https://github.com/freezy/VisualPinball.Engine/pull/347)).
- Lighting setup. It's now usable ([#330](https://github.com/freezy/VisualPinball.Engine/pull/330)).
- Ball passing through collider plane and disappearing.
- Alpha channel of color values is now correctly written ([#291](https://github.com/freezy/VisualPinball.Engine/pull/291)).
- Layer names are correctly computed when importing a 10.6 file ([#291](https://github.com/freezy/VisualPinball.Engine/pull/291)).
- Clear texture and material references that don't exist before writing (VP 10.7 behavior) ([#291](https://github.com/freezy/VisualPinball.Engine/pull/291)).
- Bug in writing animation vertices which caused VP to hang when re-reading the file ([#291](https://github.com/freezy/VisualPinball.Engine/pull/291)).
- A few bugs in drag point gizmos ([#246](https://github.com/freezy/VisualPinball.Engine/pull/246)).
