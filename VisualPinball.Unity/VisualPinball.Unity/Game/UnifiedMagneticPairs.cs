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

using Unity.Collections;
using Unity.Mathematics;
using VisualPinball.Unity.Collections;
using static VisualPinball.Unity.UnifiedContactLaw;

namespace VisualPinball.Unity
{
	internal partial struct UnifiedIron
	{
		private UnifiedMultipoles _pairs;
		private const double Gate = 0.000665;

		// Hold the interaction for one physics tick, including any retried
		// Newton steps. Work in stable ball ID order for the sequential solve.
		internal void Interact(ref PhysicsState state, ref NativeList<UnifiedBall> bodies)
		{
			if (!Active || bodies.Length < 2) {
				_pairs.Reset();
				return;
			}
			ref var balls = ref _pairs.Balls;
			balls.Clear();
			// The multipole coefficients are baked for 25-unit balls. Use
			// the radius-aware dipole model for the whole interacting set
			// if any participating ball has a different size.
			var useDipoles = _airOn;
			for (var i = 0; i < bodies.Length; i++) {
				ref var body = ref bodies.GetElementAsRef(i);
				if (body.InvMass == 0) continue;
				ref var ball = ref state.Balls.GetValueByEntryIndex(body.Entry);
				if (ball.ManualControl) continue;
				var p = (double3)ball.Position * Length;
				double3 field = 0;
				for (var j = 0; _poles.IsCreated && j < _poles.Length; j++) {
					var pole = _poles[j];
					field += pole.w * _pairs.Field(p - pole.xyz);
				}
				if (_airOn) {
					for (var j = 0; j < Coils.Length; j++) {
						Coils[j].Pull(in AirGrid, p, body.Radius, false, out _, out var b);
						field += b;
					}
				}

				if (ball.Radius != 25 && math.lengthsq(field) >= Gate * Gate) useDipoles = true;
				balls.Add(new UnifiedMultipoles.Body { Id = body.Id, Index = i, Position = p, Radius = body.Radius, Field = field });
			}
			if (!useDipoles) {
				var added = true;
				while (added) {
					added = false;
					for (var i = 0; i < balls.Length; i++) {
						ref var a = ref balls.GetElementAsRef(i);
						if (a.Radius != 25 * Length || math.lengthsq(a.Field) >= Gate * Gate) continue;
						for (var j = 0; j < balls.Length; j++) {
							var b = balls[j];
							if (math.lengthsq(b.Field) < Gate * Gate || math.distance(a.Position, b.Position) > 2 * a.Radius + b.Radius) continue;
							var total = a.Field + _pairs.PreviousField(a.Position, a.Id);
							if (math.lengthsq(total) >= Gate * Gate) {
								a.Field = total;
								added = true;
							}
							break;
						}
					}
				}
			}
			for (var i = balls.Length - 1; i >= 0; i--)
				if (math.lengthsq(balls[i].Field) < Gate * Gate) balls.RemoveAt(i);
			if (balls.Length < 2) {
				_pairs.Reset();
				return;
			}
			if (useDipoles) {
				_pairs.Reset();
				Dipoles(ref balls);
			}
			else _pairs.Solve(in _poles);
			for (var i = 0; i < balls.Length; i++) {
				var b = balls[i];
				ref var body = ref bodies.GetElementAsRef(b.Index);
				var mass = state.Balls.GetValueByEntryIndex(body.Entry).Mass;
				var kg = 7800 * Volume(body.Radius) * math.max(0.001, mass);
				body.Acceleration += (float3)(b.Force / (100 * Speed * kg));
			}
		}

		private static double Volume(double radius) => 4 * math.PI_DBL / 3 * radius * radius * radius;

		private static double3 Induced(double3 field, double radius)
		{
			var b = math.length(field);
			return b <= 1e-12 ? 0 : field * (math.min(3 / (4e-7 * math.PI_DBL), 1.35e6 / b) * Volume(radius));
		}

		// Air-core and mixed sets use the fork's three sequential dipole
		// sweeps. Clamp separation during elastic overlap and transfer each
		// pair force once with opposite signs, including unequal radii.
		internal static void Dipoles(ref NativeList<UnifiedMultipoles.Body> balls)
		{
			for (var i = 0; i < balls.Length; i++) {
				ref var b = ref balls.GetElementAsRef(i);
				b.Moment = Induced(b.Field, b.Radius);
				b.Force = 0;
			}
			for (var pass = 0; pass < 3; pass++) {
				for (var i = 0; i < balls.Length; i++) {
					ref var a = ref balls.GetElementAsRef(i);
					var field = a.Field;
					for (var j = 0; j < balls.Length; j++) {
						if (i == j) continue;
						var b = balls[j];
						var d = a.Position - b.Position;
						var inv = 1 / math.max(a.Radius + b.Radius, math.length(d));
						var n = d * inv;
						field += (3 * math.dot(b.Moment, n) * n - b.Moment) * (1e-7 * inv * inv * inv);
					}
					a.Moment = Induced(field, a.Radius);
				}
			}
			for (var i = 0; i < balls.Length; i++) {
				ref var a = ref balls.GetElementAsRef(i);
				for (var j = i + 1; j < balls.Length; j++) {
					ref var b = ref balls.GetElementAsRef(j);
					var d = b.Position - a.Position;
					var length = math.length(d);
					if (length < 1e-9) continue;
					var n = d / length;
					var r = math.max(a.Radius + b.Radius, length);
					var x = math.dot(a.Moment, n);
					var y = math.dot(b.Moment, n);
					var force = (3e-7 / (r * r * r * r)) * (x * b.Moment + y * a.Moment
						+ (math.dot(a.Moment, b.Moment) - 5 * x * y) * n);
					a.Force -= force;
					b.Force += force;
				}
			}
		}
	}
}
