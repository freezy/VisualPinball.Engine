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

using Unity.Mathematics;
using VisualPinball.Unity.Collections;
using static VisualPinball.Unity.UnifiedContactLaw;

namespace VisualPinball.Unity
{
	public partial struct PhysicsCycle
	{
		// A local version of the fork's push-out. Project inverse-mass
		// weighted displacements against the gathered contact planes. Only
		// a failed step also needs a velocity correction. No trial impulses,
		// heat, events or elastic energy are carried into the next search.
		private void ProjectContacts(ref PhysicsState state, float dt)
		{
			var bodies = _unified.Balls;
			var contacts = _unified.Current;
			// The simulation thread has no Unity temporary allocator. Reset the
			// workspace on every projection, including repeated placement passes.
			var shift = _unified.ProjectionShifts;
			shift.ResizeUninitialized(bodies.Length);
			for (var i = 0; i < bodies.Length; i++) {
				shift[i] = default;
				ref var b = ref bodies.GetElementAsRef(i);
				if (dt > 0) {
					// Union always points to a smaller index, so the parent's
					// recovery flag is already final in this forward pass.
					b.NeedsProjection = bodies.GetElementAsRef(b.Parent).NeedsProjection;
					if (!b.NeedsProjection) continue;
				}
				b.LastAcceleration = b.LastSpinAcceleration = default;
				if (dt == 0) continue;
				b.Velocity = b.StartVelocity + (double3)b.Acceleration * (Speed * dt);
				b.Spin = b.StartSpin;
			}
			for (var pass = 0; pass < 12; pass++) {
				var changed = false;
				for (var i = 0; i < contacts.Length; i++) {
					ref var c = ref contacts.GetElementAsRef(i);
					var pair = c.B >= 0;
					ref var a = ref bodies.GetElementAsRef(c.A);
					if (dt > 0 && !a.NeedsProjection) continue;
					if (dt > 0 && pass == 0) {
						c.Patch = default;
						c.LoadImpulse = 0;
						if (c.BandIndex > 0) _unified.Newton.Bands.GetElementAsRef(c.BandIndex - 1).DiscardTrial();
						// Lever already includes the cross product with the axis.
						// Forced hinges already include their rate in SurfaceVelocity.
						if (c.Drive >= 0) {
							var rate = _unified.Newton.Drives.GetElementAsRef(c.Drive).Start;
							if (c.Rotating) c.SurfaceVelocity += c.Lever * rate;
							else if (c.Linear) c.SurfaceVelocity += c.Axis * rate;
						}
					}
					ref var b = ref bodies.GetElementAsRef(pair ? c.B : c.A);
					var inverse = a.InvMass + (pair ? b.InvMass : 0);
					if (inverse <= 0) continue;
					// Resolve placements without releasing the compression
					// of already loaded contacts, including moving supports.
					var depth = dt > 0 ? c.GeometricDepth : c.PlacementDepth;
					var d = depth - math.dot(c.Normal, shift[c.A] - (pair ? shift[c.B] : double3.zero));
					if (d > 1e-8) {
						var dx = c.Normal * (d / inverse);
						shift[c.A] += dx * a.InvMass;
						if (pair) shift[c.B] -= dx * b.InvMass;
						changed = true;
					}
					if (dt == 0) continue;
					var speed = math.dot(c.Normal, a.Velocity - (pair ? b.Velocity : c.SurfaceVelocity));
					if (speed >= -1e-8) continue;
					var magnitude = -speed / inverse;
					c.LoadImpulse += magnitude;
					var impulse = c.Normal * magnitude;
					a.Velocity += impulse * a.InvMass;
					if (pair) b.Velocity -= impulse * b.InvMass;
					changed = true;
				}
				if (!changed) break;
			}
			for (var i = 0; i < bodies.Length; i++) {
				ref var b = ref bodies.GetElementAsRef(i);
				if (b.InvMass == 0 || dt > 0 && !b.NeedsProjection) continue;
				ref var ball = ref state.Balls.GetValueByEntryIndex(b.Entry);
				ball.Position += (float3)(shift[i] / Length);
			}
		}
	}
}
