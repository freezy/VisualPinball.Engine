# Visual Pinball Physics

*How physics work in Visual Pinball.*

## Experimental unified physics

Select **Use Unified Physics** on the table's **Physics Engine** component before starting play. The default is off. The setting is saved in the scene and the exported table. It applies to the whole table in both simulation modes. Restart play to change it.

The implementation ports the contact and drive laws from `vpinball-unified-physics` at `8606d0735` to C# and Burst. The mesh solver also incorporates the shared edge tests and seam handling from `090d83b50` and in-place contact processing from `a28e251d6`. The same VPE clock, collider collections, input, event queues and rendering serve both modes. Only opted-in tables allocate the persistent ball, flipper and contact buffers.

The **Unified Drives** foldout on the Physics Engine sets the supply for all flippers (28 V by default), their nominal unloaded spring return time (60 ms), automatic launcher energy (1 J over a nominal 27 mm stroke) and slingshot supply (28 V). These are startup settings. A flipper supply change affects both power and hold windings. Slingshot supply applies to guided and standalone slings and leaves bumper coils unchanged. Measure actual bat travel under load and ball speed in the shooter lane when tuning a table.

**Flipper Coil Offset** controls the shape of the power winding's inductance curve. Its default is 0.2 bobbin lengths. A larger value shifts more of the pull toward the start of the stroke. Use flipper voltage to match launch speed and check the time to reach mid-stroke under load when adjusting the offset.

On the Playfield component, **Cross Slope** models cabinet leveling independently of the difficulty slopes. It defaults to zero in both physics modes. Positive angles roll the ball to the right. It rotates gravity about the downfield axis while preserving its magnitude and the rendered angle.

On a primitive collider or wire rail, enable **Unified Friction** to set the sliding coefficient for that surface. The default plastic coefficient is 0.30. Tune ramp entrances, bends and returns separately when they use different materials. Check the time to the crest and the return through the inlane before increasing flipper power. The override leaves the stock physics material unchanged.

- Ball motion and contact use SI units internally. A default ball weighs 80 g. The solver integrates gravity, ball pairs and simultaneous surface contacts with elastic compression, viscous loss and persistent shear, twist and rolling resistance. Each material comes from the fork's default rows. The playfield uses its authored friction. Ordinary solid geometry uses plastic unless identified as a playfield, glass, table boundary or rubber.
- Flippers keep their authored geometry and nominal throw. The bat and coil plunger move independently while the link has free play. The plunger can stop before the bat, allowing it to overshoot and rebound. The linkage catches on return and the bat compresses a damped rest pad. The two sides use the same drive constants. Stock strength, ramp-up, return, live catch and exit correction settings do not tune this mode.
- A regular plunger release uses the main and outer springs, moving rod mass and rounded rubber tip. The sleeve holds or slides according to side load and the previous step's friction state. Both steel stops use speed-dependent restitution. Automatic launchers have two steel tines sharing an 80 g carriage. By default the drive applies a constant force equivalent to 1 J over 27 mm until the forward stop. A shorter authored distance from the park position to the front of the frame limits the stroke. Keyboard and sensor input remain with VPE.
- Static guided rubbers with a valid baked path automatically use that path in place of the collision mesh. The section diameter comes from Thickness. The loop length determines a standard ring size targeting 35 to 60 N of tension. Supported arcs and runs shorter than 20 mm act as backed rubber. On longer free spans the ball stretches the cord, changing the tangency at each post. Longitudinal grip and twisting of the section use separate springs in series with the contact patch. Spline rubbers and kinematic rubbers keep their mesh geometry.
- Balls on the same free span share one taut path, tension and damping. Each contact retains its own grip and twist. A slingshot line drives a finite plate through a crank and connecting rod. The switch samples compression once per millisecond. The winding, return spring, stops, cord and ball exchange forces during the stroke. A standalone wall uses a 25.4 mm plate, 4.7625 mm rest clearance, 47.5 N tension and a 100 ms pulse. A quick rebound can escape before the plate arrives.
- On a guided rubber, a Rubber Slingshot component can bind its span to a static slingshot wall. The arm contact coordinate, clearance, travel and self-wired pulse duration come from the component. With Self Wired off, the actuator coil controls the drive. The fitted wall supplies switch events and its thin collision box is removed from the unified search. On a larger wall only the corresponding sling edge is replaced. The motion controller still drives the visuals.
- Static gates and spinners exchange momentum with the ball through a swinging wire or plate. Gravity and bearing friction act on the shaft. A one-way gate blocks reverse travel at its lower stop. A spinner closes its switch near the top of each turn. Forced gate movements stay under VPE control.
- Static round bumpers use a tilting skirt and a 105 g steel ring. The stem closes the switch after 0.794 mm of travel. A wired switch starts a 40 ms coil pulse on the next tick. Scripts can also fire the coil. The authored radius scales the profiles. Ring and skirt animation follow the simulated positions. The rim stop uses a stiff radial constraint and projection at full tilt.
- A turntable drives the supporting surface inside its radius. Raised discs have a separate plate and rim. The motor uses Max Speed times Visual Speed Factor in degrees per second, with a scale of 4 if the visual factor is zero. Max Speed divided by Spin Up or Spin Down sets the times to reach 95% speed or coast to 5%. A zero Spin Up disables the drive. The motor feels ball loads through the same shaft. Height Range no longer applies.
- Static wire triggers A through D use the fixed-size steel wire profiles. The switch closes at 3 mm of travel and reopens below 2.5 mm. The pivot, blade, stops, and bending of the wire affect ball motion. A single closest wire segment supplies the contact patch. The renderer follows the vertical peak displacement.
- Static Button and Star triggers have a rounded cap on a leaf spring. The button weighs 1 g and the star weighs 2.5 g. Both close at 2.38125 mm and travel 3.175 mm to sit flush with the surface. Their radius comes from the trigger collider.
- Static invisible triggers sense the ball centre crossing their polygon and height range. A single tick can report both entry and exit in time order. Static virtual kickers use the centre crossing of the authored cylinder and park a ball at the centre, with zero velocity and spin, until kicked. Fall Through kickers retain VPE's hole behavior unless Physical Cup is selected. The VPE coil API still supplies the release velocity.
- Select **Physical Cup (Unified)** on a static playfield kicker to use the System 7 collision cup. A circular opening replaces support from the playfield plane. The sampled cup and gravity hold the ball. Its switch closes 10.15 mm below the surface and opens at 7.15 mm. The 17 mm lifting arm carries the ball until the tangent reaches the commanded inclination. Use the existing table geometry for the visible opening and cup. This option does not cut arbitrary host meshes or change the render mesh.
- Static Physical playfield magnets with positive Strength and no grab use the fork's default 48 V steel-core magnet. Strength 10 gives the reference pull. The power command controls the winding current, with a 7.55 ms time constant. Radius and Height Range still set sensor membership. The field uses the baked standard ball and pole geometry in `Resources/UnifiedIron.bytes`, generated by `Tools~/BakeUnifiedIron.cpp`. Each Newton iteration includes the field gradient and curvature. A correction along the ball's displacement equates the work to the change in magnetic energy.
- On a static Playfield magnet select **Air Core** for a through bore or **Air Core With Stop** for an end stop. Enable unified physics. A moving magnet or a table with unified physics off uses the standard Physical profile and logs a warning. Place the centre of the winding at the transform origin and point local Y along the bore toward the stop. At strength 10 and full power, the 2000-turn coil draws 1.334 A at 48 V. The unpowered bore, housing and stop still collide. The field grid in `Resources/UnifiedAir.bytes` comes from `Tools~/BakeUnifiedAir.py`.
- Two or more balls in an energized field interact once per physics tick. Steel cores use an order-four multipole expansion with an order-eight correction for surface gaps below 12 mm. `Tools~/BakeUnifiedPairs.cpp` generates the drive and pair operators for the standard ball. A ball below 0.665 mT can still participate if the field of its neighbours brings it above the threshold. An active air-core coil selects three sweeps of induced dipoles for the whole set.
- Static triangle meshes clip the Hertz patch against intersecting edges and share deformation between pressed surfaces. Coplanar triangles in one item share a contact. At load time the solver marks internal seams, including a long triangle edge matched by a chain of shorter edges on the opposite side. This keeps the pressure patch intact even when only one face is sampled. A gap or fold still bounds the patch. Boundary lines and points remain available when no face supports the ball. The solver holds the local depth gradient over each substep. Vertices with multiple cuts use numerical chord integration.
- Static stand-up targets use a 0.020 inch steel blade with a 1.625 inch free length. All balls on the target share one massless slide. Its spring and the plastic face both store energy. The spring uses midpoint work in the contact solve. The existing VPE hit animation drives the renderer.
- Drop targets stay solid while falling and rising. The collider follows the authored vertical stroke at the animation speed. While down or waiting for the raise delay they cannot hit a ball. The switch changes only when an accepted step reaches the end of the stroke.
- Kinematic triggers and kickers, spring hinges, and other magnet configurations still use VPE device behavior.

The Burst solver builds independent systems for connected groups of contacts. Each moving ball contributes three linear and three angular rates. Contacts sharing a moving bat, plate or rod use the same extra rate. A Newton iteration solves the momentum equations with a pivoted linear solve. Contact history is kept separately from trial states. If a step fails, the solver retries a shorter interval before publishing any motion or events. An isolated ball moving normally to a horizontal face uses the scalar form of the same equation. For short steps on that face, the solver can also solve two tangential rates and twist separately. It returns to the full system if this fails to converge. Scratch buffers grow to the largest group encountered and are reused.

New overlapping ball pairs separate before the first step. A held ball stays in place. If the solver still cannot advance at a 1 ns interval, the cycle discards the trial and projects the gathered contacts without restitution for the swept interval. The drives advance unloaded for that interval. Because the simulation thread cannot use Unity's temporary allocator, initial separation and recovery share a persistent buffer of per-ball position corrections. The cycle clears the corrections before each projection. The first recovery and every 1024th subsequent recovery log a warning.

Each ball reuses sorted static collision candidates across ticks while its radius is unchanged and its sweep stays inside the queried bounds. A rebound outside those bounds or a newly firing sling triggers a fresh query. The solver checks whether each item is enabled at the time of contact. Kinematic ranges expire each tick. Moving items outside the kinematic octree are checked on every substep. Ball spin and rolling support weights update on each accepted step. The rendered orientation and rolling sound history update once per tick.

The port is experimental. A bat in contact contributes one angular rate and, while the coil plunger is free, an additional linear rate. The solver uses the same equations locally for an unloaded bat. Friction transitions limit a Newton correction to the first crossing of the grip limit or reversal of slip. Only an accepted step saves the contact mode.

Intermediate posts from other guide arcs can limit a span's deflection. A ball that the cord clears carries no grip. Curved spans use distance along the sampled centreline and project stops onto its chord. The route uses ball intersections with the plate face and rounded ends. For two simultaneous pinches, the inner intersections can share a straight run along the face. For competing obstacles, the solver searches a graph of visible tangents, arcs and intersections. Each intersection transfers the cord tension to both surfaces. A trial with no feasible path uses the ordered tangent chain. The fork's INI overrides and optional part definitions are not read.

EditMode `UnifiedPhysicsTests` includes reference results from the fork's `Group::Step` and `CordFixed::Part` with `bandPath` enabled. Tests cover simultaneous contacts, spin, three balls in line, standard ring sizing, free span rebound, off-centre lift and grip. For timings start the editor with `--burst-force-sync-compilation` to exclude managed fallback while jobs compile. Run `MeasureUnifiedWorkloads` to compare median microseconds per simulated millisecond across seven timed batches after warmup. The fixtures measure physics ticks and exclude table setup and rendering. `PhysicsComparisonTests` runs matching workloads with both settings. `UnifiedMeshTests`, `UnifiedMagneticPairTests` and `UnifiedCordGraphTests` compare local calculations to independent C++ fixtures.

The following sections describe the default solver.

## Static Collisions

In terms of physics, all objects but balls are static. This section describes
how collisions between the ball(s) and the static objects are handled. To
simplify, ball-ball collisions are ignored here and explained in the next
section.

### Initialization

When the runtime boots, a [KD-Tree](https://en.wikipedia.org/wiki/K-d_tree)
is created based on the game items. The KD-Tree consist of *Hit Objects*, which
are usually primitive shapes such as points, lines, circles or lines. A game 
item can produce hundreds of Hit Objects depending on its complexity.

The goal of the KD-Tree is to rapidly discard Hit Objects that are out of range
for the ball to be hit (broad phase), in order to concentrate on calculating
an exact hit time for those who are (narrow phase).

Once the KD-Tree is set up, it doesn't change anymore for the rest of the game.
That doesn't mean that nothing moves (which is obviously not the case), it just
means that the bounding boxes of the Hit Objects don't change and thus the tree
structure remains the same.

### Gameplay

Let's look at what happens during a frame. We're in the render loop, and we get
a delta time since the last frame (typically 16.6 milliseconds). The physics 
loop runs at 1kHz (or 1000 cycles per second), so now, the physics loop 
simulates in one-millisecond steps what happened since the last frame.

#### 1. Process Inputs

First, key presses are processed. For example, if the flipper button was 
pressed, the flipper's solenoid state would be set to `on`.

#### 2. Update Velocities

Secondly, velocities of the movable Hit Objects are updated.

There are four different types of movable game elements: The plunger, gates,
flippers, and spinners (technically, the ball is a movable as well). These
game elements have special Hit Objects that are dependent on the game item's
movement when being hit. 

So updating velocities means that whatever movement these objects are in (or if
movement just started due to a key press), they are updated for the current
frame.

#### 3. Simulate Cycle

Lastly, and this is the main part of the physics engine, Visual Pinball enters
another loop which does the following:

1. Calculate the next collision time for each ball
2. Update displacements of all movables
3. Collide the balls 
4. Handle ball contacts

This loop is repeated until no more balls are hit. For example, if in the 1000
microseconds of the physics step, a flipper is hit at 700 microseconds, these
four phases are repeated for time at 700 microseconds, to obtain more precise
results (although below 5 microseconds is ignored).

It's also worth noting that if a flipper collides with its stop (meaning it 
just finished moving), the loop starts with that time directly (optimization,
I guess?).

So let's look at each of those four phases individually.

##### 3.1 Calculate Next Collision

What happens here is that for each ball, the KD-Tree is used to check if the
ball's [AABB](https://en.wikipedia.org/wiki/Minimum_bounding_box#Axis-aligned_minimum_bounding_box)
overlaps with the AABB of a Hit Object. If that's the case, the hit time is
calculated. The Hit Object with the smallest hit time wins.

But that's just the hit, meaning the ball touched something with some minimal
velocity. If the ball is within a certain distance of a Hit Object, it is 
considered a *contact*. These contacts get stored while calculating the hit
time of all the Hit Objects.

Both matches are stored as *Collision Events*. The next "hit" gets a Collision
Event linked to the ball, while the "contact" gets a Collision Event saved
globally so it can be handled in phase 4 (the ball is also linked to the
Collision Event, which in the case of the hit is redundant, because here the
event links already to the ball). 

##### 3.2 Update Displacements

This phase only concerns the movable game items. For example, if the Hit Object
of a gate was hit in (the previous cycle's) phase 4, the plate would have
received a new velocity. This phase calculates the new rotation angle of the 
plate.

It also emits events to the scripting engine.

##### 3.3 Collide the balls

For each ball that has an assigned Hit Object it collides with, the collision 
is now resolved. This is specific to each Hit Object and its physical 
properties such as elasticity and scatter. 

The result is each ball getting a new position and velocity.

##### 3.4 Handle ball contacts

Lastly, the recorded contacts from phase 1 are handled. This includes applying
gravity and friction based on the normals of the contact to each ball.

## Dynamic Collision

The only dynamic collision in Visual Pinball is collision between balls. For
this, another KD-Tree is re-created on each physics cycle. Then, during phase
3.1, balls are not only checked against static objects, but also against other
balls.

# VPE Physics

While VPE uses the same formulas and heuristics to resolve collisions and simulate 
behavior as VPX, we've made some changes to make it more flexible. Here's a quick
overview.

- **Kinematic Objects**: In VPX, as described above, the only objects that can be 
  freely transformed within the physics world are the balls, all other objects are
  static. In VPE, you can mark any object as kinematic, which means it can be moved
  freely at runtime.
- **Unrestricted Transformations**: In VPX, every type of object has its limitations
  how it can be transformed. For example a flipper must always be parallel to the
  playfield. In VPE, you can rotate, move and scale objects freely.
- **World Space**: VPX defines its own way of measuring units. It defines a unit as
  50th of the diameter of a ball (1 VP unit = 0.02125" = 0.53975mm). VPE uses real 
  world units (meters) and converts them to VP units at runtime for the physics
  simulation only. This means we get the advantages of real world units, but can still
  rely on the heuristics of the physics engine that has been tuned over the years.

> [!NOTE]  
> In VPE, we don't use the term *Hit Object*. We call them *Colliders*.

## Unrestricted Transformations

The key to transforming objects lies in how their transformations are stored. In
VPX, due to its restrictions, transformations are generally stored as separate
values. In Unity (and game engines in general), transformations are stored as 
matrices. Instead of converting between the transformations that the physics 
engine understands and the transformation matrix — and thereby restricting the 
editor's transformation tools to those limitations — we decided to rely exclusively
on the transformation matrix. This approach allows complete freedom in transforming
objects.

It also enables VPE to support parenting objects to others, allowing 
transformations of parent objects without disrupting the physics simulation.

So, how can the VPX physics code handle arbitrary transformations? The solution is a 
simple trick: rather than transforming the colliders, we transform the balls: To 
resolve a collision between a ball and a collider that is transformed in a 
non-supported way, we temporarily move the ball into the collider's local space, 
resolve the collision, and then return the ball to the playfield space.

### Collider Data

Our colliders don't and won't know about our transformation matrices, i.e. the
data used to calculate the simulation is still the same as in VPX. So, we need to
get this data from the transformation matrices into the colliders. The chosen
approach is the following:

- Each collider gets a `Transform(float4x4)` method that transforms the collider
  in the playfield space. Transforming means updating the collider's position, 
  rotation, and scale, whatever is supported. That's the data the VPX physics code 
  uses.
- This comes with restrictions as mentioned above. For example, a Line collider, 
  by definition, is aligned parallel and orthogonally to the playfield. In this case 
  we'd transform its two points and retrieve their new xy position. This works for 
  translate and scale, but rotating around anything else than the z-axis would still
  result in a rectangle parallel and orthogonal to the playfield, which wouldn't be 
  desired.
- But more on that problem later. What's important is that for transformations 
  *supported by the VPX physics code*, we have a method that allows to transform each collider, based on a matrix.
- Additionally, colliders are always instantiated without any transformation. That means by default, they are placed at the origin and have no rotation or scale.
- Finally, each collider gets a `TransformAABBs(float4x4)` method that only transforms
  the collider's axis-aligned bounding boxes.
  
So, with all of the above, we do the following when the game starts:

1. We retrieve the overall world-to-local matrix of an item.
2. Using the playfield's world-to-local matrix, we calculate the playfield-to-local matrix
   of the item.
3. We check which kind of transformation the VPX physics code supports for the type of
   collider and compare it to the transformation of playfield-to-local matrix.
   - If all transformations are supported, we simply transform the collider with the item's
     transformation matrix.
   - If not, we check whether this collider might be replaceable by another type of collider
     that supports the transformation. For example, a line collider can be replaced by two 
     triangle colliders, which then are 100% transformable.
   - If neither of the above is possible, we fall back to ball transformation trick,
     which is to transform the ball during collision resolution. Note that the AABBs of the
     object still need to be transformed, so the broad phase can correctly sort out the 
     items that are out of range.

This relatively simple approach gives us an incredible amount of flexibility. We now have a
true 3D physics engine that can handle any kind of transformation, including parenting, while
still being able to rely on the heuristics of the VPX physics code that has been tuned over 
the years.

### Code Changes

Let's dive into the code. We'll need three more methods for each collider:

1. `IsTransformable(float4x4)`: This method checks whether the collider can be transformed
   with the given matrix, i.e. if the physics code supports the transformation natively.
2. `Transform(float4x4)`: This method transforms the collider in VPX space.
3. `TransformAABBs(float4x4)`: This method transforms the collider's axis-aligned bounding boxes.

In our `ColliderReference` class, we'll add a `float4x4` to each `Add()` method. This method goes
through the three use cases described above.
   - Using `IsTransformable(float4x4)`, it'll determine whether the collider can be transformed
     natively and uses `Transform(float4x4)` if that's the case.
   - Otherwise, it'll check whether the collider can be replaced by another collider, converts it
     and transforms the converted collider(s) instead.
   - Otherwise, it only transforms its AABBs and marks the collider as non-transformable by
     setting the `IsTransformed` of the collider to `false`. It also stores the transformation 
     matrix so it can be used during runtime for the ball transformation trick.

> [!NOTE]  
> For already fully transformable items like primitives, the above checks are not necessary, and we
> transform the collider with its AABBs directly without checking the actual transformation.



## Coordinate Systems

Give the above, we'll be transforming between multiple coordinate systems, or *spaces*:

- **World Space**: This is the space in which the game objects are defined. It's also the
  space in which you should model your assets.
- **Playfield Space**  (or VPX space): This is the space in which the physics engine operates.
- **Local Space**: This is the space of the collider. For elements that are transformed in a way
  not supported by the physics engine, we'll move the ball into this space to resolve the collision.

## Kinematic Objects

Kinematic objects need to be enabled manually.

> [!NOTE]  
> Maybe, in the future, we could leverage Unity's "static" flag for this.
