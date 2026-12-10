---
uid: plungers
title: Plungers
description: VPE supports manual plungers, auto plungers, and ROM-controlled kickback-style plungers.
---

# Plungers

Plungers are physics objects that can launch a ball by moving along their stroke. They are commonly used for manual ball launchers, auto-launchers, and kickback mechanisms such as an outlane ball saver.

## Setup

Add a *Plunger Collider* to the plunger object to make it part of the physics simulation. The plunger can then be wired through the [Coil Manager](xref:coil_manager) or [Wire Manager](xref:wire_manager), depending on whether it is controlled by game logic or player input.

The most important plunger settings for gameplay are:

- *Stroke*: total travel distance of the plunger tip.
- *Park Position*: normalized rest position from `0` to `1`, where `0` is fully forward and `1` is fully retracted.
- *Speed Fire*: release speed used when the plunger fires.
- *Speed Pull*: pull-back speed used when the plunger is pulled back by a coil or input.
- *Mech Plunger*: lets an analog plunger in the player's cabinet drive this plunger. See [Analog Plunger](xref:plunger_input).
- *Auto Plunger*: makes the plunger rest at *Park Position* and fire from full retraction when triggered.

## Coil Modes

The plunger exposes multiple coil items. Pick the one that matches the real mechanism or the original VPX script behavior.

| Coil item | Inspector label | Coil enabled | Coil disabled | Typical use |
| --- | --- | --- | --- | --- |
| `c_pull` | Pull back | Pulls the plunger back | Fires from the current position | Manual launch plunger wired to a button or input |
| `c_autofire` | Auto-fire | Fires the plunger | No action | ROM-controlled auto-launchers where the plunger returns to rest naturally |
| `c_fire_pullback` | Fire and pull back | Fires from full retraction | Pulls the plunger back | Kickbacks that call `Fire` on solenoid on and `PullBack` on solenoid off |

## Manual Launchers

For a normal shooter lane plunger, map player input to `c_pull`. Pressing the input pulls the plunger back, and releasing it fires from the current position. Enable *Mech Plunger* on the shooter lane plunger so that players with an analog plunger can use it. Without an analog plunger connected, a mech plunger behaves like any other plunger.

## Shooter Knob

The plunger object itself doesn't move during the game: its rod is a mesh that stretches along the stroke. A shooter knob that is a model of its own, typically the one on the outside of the cabinet, therefore doesn't follow the plunger by being its child. Link it instead: select the plunger and drag the knob's object into *Knob*. It then moves with the rod, whether the plunger is pulled back by a key, fired by a coil or driven by an analog plunger.

- Place the knob where it sits while the plunger rests. It starts from there and travels as far as the rod does.
- The knob can be anywhere in the table's hierarchy, and it and its parents can be rotated and scaled. Link the part that moves (the rod with its knob), not its housing.
- It moves parallel to the plunger, as the scene is laid out in the editor. At runtime the playfield is tilted by its *Render Slope* and the cabinet isn't; a knob on the cabinet ignores that tilt and keeps sliding along its own shaft.

Two more settings show up once a knob is linked. Most tables can leave them alone:

- *Axis*: if the knob's model isn't parallel to the plunger, set this to the local axis of the knob (*X*, *Y* or *Z*) it should slide along. It still moves towards the player when the plunger is pulled.
- *Travel*: scales the distance. `1` is the rod's travel, and a negative value reverses the direction.

The link is exported with the table if the knob is part of the table and active in its hierarchy when the table is exported. The export switches on the objects that carry a *Cabinet* or *Backbox* component, so a knob in a hidden cabinet is included. Don't use a [Motion Transform](xref:motion_controller) for the knob: it can follow a plunger too, but it starts from the fully pulled position instead of the resting one, and you would have to work out its offset by hand.

## Auto-Launchers

For ROM-controlled launch buttons, enable *Auto Plunger* and map the game logic coil to `c_autofire`. In this mode the plunger rests at *Park Position*. When the coil fires, VPE launches from full retraction, which gives a consistent launch impulse.

If you also enable *Mech Plunger*, a player with an analog plunger can pull it back and let it go to press the *Launch Ball* button: the release holds Launch Ball for 100 ms, so map that button to the launch switch as usual.

## Kickbacks

Some VPX tables implement kickbacks with a plunger object and script the solenoid like this:

```vb
Sub SolKickback(enabled)
	If enabled Then
		Plunger1.Fire
	Else
		Plunger1.PullBack
	End If
End Sub
```

Use `c_fire_pullback` for this pattern. It fires from full retraction when the ROM enables the coil, and pulls the plunger back when the ROM disables the coil again.

VPE also applies the disabled state once when this coil mode is mapped at startup. This mirrors VPX tables that call `PullBack` during table initialization, and ensures a kickback starts clear of the ball path before the ROM has emitted its first coil event.

For kickbacks that should not block the outlane while idle, enable *Auto Plunger* and set *Park Position* to the clear/resting position. This keeps the physics target at the parked position while idle. If the original VPX table uses a small park position such as `0.1666`, start with the same value and tune only if the VPE geometry needs it.

Don't enable *Mech Plunger* on kickbacks. The analog plunger would drive the kickback too, and a pull in the shooter lane would move it.