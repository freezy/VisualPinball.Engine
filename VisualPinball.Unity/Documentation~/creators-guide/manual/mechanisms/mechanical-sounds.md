# Mechanical sounds

Sound banks are reusable SoundEffectAsset assets containing clips and playback variation. Assign generic mechanism sounds on library prefabs and keep table-specific sound banks and ROM mappings in the table project. Mechanical master gain is applied once by the playback service.

- Coil Sound plays on coil commands, including attempts with no ball. Use this for actuators whose physical noise occurs regardless of occupancy.
- Switch Sound plays on switch transitions or pulses. Repeated close pulses remain audible. For a trough exit, use the physical exit kicker switch opening rather than the trough coil command.
- Hit Sound can play bumper activation sounds.
- Kicker Release Sound plays only after a captured ball has actually been released. An optional coil ID filters multi-coil kickers. Direct API kicks have no originating coil ID.
- Pinball Event Sound selects one named event from a unique emitter on the same object. It starts on a false-to-true predicate transition and stops immediately when false. A finite sample finishing does not rearm the predicate.
- For a motion controller, select `Moving` on Pinball Event Sound, set the comparison to greater than 0.5 and use a looping motor bank. The controller sends 1 when it starts traveling and 0 when it stops. This lets the sound stop at the end of travel even if the coil stays energized.
- To play a brake when travel ends, add another Pinball Event Sound for `Moving` with a comparison of less than 0.5 and a one-shot bank. Connecting to an idle controller leaves the brake silent. Only loops resume from the current state when a listener connects.
- Flipper Sound layers Attack and Up on a full actuation, chooses Reflip near the end position, and plays Down on release after sufficient travel. Angles are captured when physical actuation changes and delivered with physics events on the main thread. Collision history adjusts actuator gain; this component does not play rubber collision sounds. Native dual-wound hold behavior retains the existing physics limitations.
- Input Action Sound observes canonical cabinet input action edges, including native polling. It does not dispatch game controls. Use a separate emitter per action and position it on the cabinet.
- Solenoid supplies a passive mapped coil destination, for example a knocker. Attach Coil Sound and use Stop Previous if repeated commands should restart its sound.

Cooldown belongs to each sound component and bank, so two mechanisms can share a bank without silencing each other. Set zero cooldown when every repeated pulse should play. Four flipper banks, source predicates, thresholds and device IDs survive table packaging.

Use Collision Sound on collidable objects, including wire rails, magnets and spring hinges, to play impacts independently of coil commands. Use one Ball Collision source on the table for ball-to-ball contacts. Set up Rolling Sound on the playfield and assign Rolling Sound Surface materials to the playfield and ramp colliders. Audio filters and bus effects are also independent of these mechanism triggers.
