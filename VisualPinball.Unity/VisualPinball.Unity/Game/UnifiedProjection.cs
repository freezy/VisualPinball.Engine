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
		private const double MaxShiftFraction = 0.75;

		// A coincident pair has no separation axis. If the initial
		// choice traps the free ball against a wall, slide it along
		// that wall rather than alternating between opposing planes.
		private void RedirectBlockedPlacement(ref UnifiedContact pair)
		{
			ref var a = ref _unified.Balls.GetElementAsRef(pair.A);
			ref var b = ref _unified.Balls.GetElementAsRef(pair.B);
			if (b.InvMass != 0) return;
			for (var i = 0; i < _unified.Current.Length; i++) {
				ref var wall = ref _unified.Current.GetElementAsRef(i);
				if (wall.B >= 0 || wall.A != pair.A || math.dot(wall.Normal, pair.Normal) > -0.99999) continue;
				var tangent = math.cross(new double3(0, 0, 1), wall.Normal);
				pair.Normal = math.normalizesafe(tangent, new double3(1, 0, 0));
				// Reserve the normal correction before spending the rest
				// of this query's displacement on the tangent.
				var limit = a.Radius * MaxShiftFraction;
				var depth = math.max(0, wall.GeometricDepth);
				pair.PlacementDepth = math.sqrt(math.max(0, limit * limit - depth * depth));
				break;
			}
		}

		// A local version of the fork's push-out. Project inverse-mass
		// weighted displacements against the gathered contact planes. Only
		// a failed step also needs a velocity correction. No trial impulses,
		// heat, events or elastic energy are carried into the next search.
		private void ProjectContacts(ref PhysicsState state, float dt, bool recovery = false)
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
				if (recovery) {
					// Union always points to a smaller index, so the parent's
					// recovery flag is already final in this forward pass.
					b.NeedsProjection = bodies.GetElementAsRef(b.Parent).NeedsProjection;
					if (!b.NeedsProjection) continue;
				}
				b.LastAcceleration = b.LastSpinAcceleration = default;
				if (!recovery) continue;
				b.Velocity = b.StartVelocity + (double3)b.Acceleration * (Speed * dt);
				b.Spin = b.StartSpin;
			}
			for (var pass = 0; pass < 12; pass++) {
				var changed = false;
				for (var i = 0; i < contacts.Length; i++) {
					ref var c = ref contacts.GetElementAsRef(i);
					var pair = c.B >= 0;
					ref var a = ref bodies.GetElementAsRef(c.A);
					if (recovery && !a.NeedsProjection) continue;
					if (recovery && pass == 0) {
						c.Patch = default;
						c.LoadImpulse = 0;
						if (c.BandIndex > 0) _unified.Newton.Bands.GetElementAsRef(c.BandIndex - 1).DiscardTrial();
					}
					ref var b = ref bodies.GetElementAsRef(pair ? c.B : c.A);
					var inverse = a.InvMass + (pair ? b.InvMass : 0);
					if (inverse <= 0) continue;
					// Resolve placements without releasing the compression
					// of already loaded contacts, including moving supports.
					var depth = recovery ? c.GeometricDepth : c.PlacementDepth;
					var d = depth - math.dot(c.Normal, shift[c.A] - (pair ? shift[c.B] : double3.zero));
					if (d > 1e-8) {
						var dx = c.Normal * (d / inverse);
						shift[c.A] += dx * a.InvMass;
						if (pair) shift[c.B] -= dx * b.InvMass;
						changed = true;
					}
					if (!recovery) continue;
					// Repeated recovery trials must not accumulate the drive velocity.
					var surface = pair ? b.Velocity : c.SurfaceVelocity;
					if (c.Drive >= 0) {
						var rate = _unified.Newton.Drives.GetElementAsRef(c.Drive).Start;
						if (c.Rotating) surface += c.Lever * rate;
						else if (c.Linear) surface += c.Axis * rate;
					}
					var speed = math.dot(c.Normal, a.Velocity - surface);
					if (speed >= -1e-8) continue;
					var magnitude = -speed / inverse;
					// A speculative contact can constrain velocity across a
					// positive gap. It cannot register a target hit or carry load.
					if (depth >= 0) c.LoadImpulse += magnitude;
					var impulse = c.Normal * magnitude;
					a.Velocity += impulse * a.InvMass;
					if (pair) b.Velocity -= impulse * b.InvMass;
					changed = true;
				}
				if (!changed) break;
			}
			for (var i = 0; i < bodies.Length; i++) {
				ref var b = ref bodies.GetElementAsRef(i);
				if (b.InvMass == 0 || recovery && !b.NeedsProjection) continue;

				// Stop short of one radius per query so a previously unseen
				// one-sided face is sampled before the centre can cross it.
				var limit = b.Radius * MaxShiftFraction;
				var correction = shift[i];
				if (math.lengthsq(correction) > limit * limit) {
					correction = limit * math.normalize(correction);
					shift[i] = correction;
				}
				if (!recovery) CommitShift(ref state.Balls.GetValueByEntryIndex(b.Entry), correction);
			}
		}

		private void CommitShift(ref BallState ball, double3 shift)
		{
			var from = ball.Position;
			ball.Position += (float3)(shift / Length);
			_unified.Zones.Projected(ball.Id, from, ball.Position);
		}

		private void CommitRecovery(ref PhysicsState state)
		{
			for (var i = 0; i < _unified.Balls.Length; i++) {
				ref var b = ref _unified.Balls.GetElementAsRef(i);
				if (!b.NeedsProjection || b.InvMass == 0) continue;
				ref var ball = ref state.Balls.GetValueByEntryIndex(b.Entry);
				CommitShift(ref ball, _unified.ProjectionShifts[i]);
				ball.Velocity = (float3)(b.Velocity / Speed);
			}
			// The push-out itself is not travel through a switch or cup.
			_unified.Zones.Begin(ref state, ref _unified.Balls);
		}
	}
}
