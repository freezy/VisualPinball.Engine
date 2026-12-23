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
using VisualPinball.Engine.Game;
using static VisualPinball.Unity.UnifiedContactLaw;

namespace VisualPinball.Unity
{
	// ButtonCap::Part. The cap slides down a straight guide. At full
	// travel its top is flush with the playfield.
	internal struct UnifiedCap
	{
		internal const double Travel = 0.003175, Spring = 0.05 / Travel;
		private const double Close = 0.00238125, Corner = 0.00079375;
		internal double Sink, Rate, BodyMass;
		internal bool Ready => BodyMass > 0;
		internal bool Moving, Coupled;
		internal double EndRate;
		private int _owner;
		private bool _closed;
		private FixedList128Bytes<float3> _profile;

		internal void Build(double radius, bool star)
		{
			BodyMass = star ? 0.0025 : 0.001;
			_profile.Clear();
			if (!star) {
				var r = math.min(radius, Corner);
				Add(0, Travel - r, r);
				Add(radius - r, Travel - r, r);
				Add(radius - r, Travel - 0.00397 + r, r);
				return;
			}

			// StarOutline and StarRounding. Store both ends of each rounded
			// run when its radius changes, so projection stays piecewise linear.
			var points = new FixedList128Bytes<double2> {
				new(0, 0.292), new(0.19, 0.292), new(0.47, 0.256),
				new(0.79, 0.177), new(0.97, 0.105), new(0.97, -0.037)
			};
			var normals = new FixedList128Bytes<double2>();
			var lengths = new FixedList64Bytes<double>();
			var turns = new FixedList64Bytes<double> { 0 };
			for (var i = 0; i < 6; i++) {
				points[i] *= new double2(radius, Travel / 0.292);
				if (i == 0) continue;
				var d = points[i] - points[i - 1];
				lengths.Add(math.length(d));
				var n = math.normalize(new double2(-d.y, d.x));
				if (i > 1) {
					var prev = normals[i - 2];
					turns.Add(math.length(n - prev) / math.length(n + prev));
				}
				normals.Add(n);
			}
			var kink = math.min(0.0002, math.min(lengths[0] / turns[1], lengths[3] / turns[3]));
			for (var i = 1; i <= 2; i++) kink = math.min(kink, lengths[i] / (turns[i] + turns[i + 1]));
			var corner = math.min(Corner, math.min((lengths[3] - kink * turns[3]) / turns[4], lengths[4] / (turns[4] + 1)));
			Add(0, Travel - kink, kink);
			for (var i = 1; i <= 4; i++) {
				var a = normals[i - 1];
				var b = normals[i];
				var r = i == 4 ? corner : kink;
				var p = points[i] - r * (a + b) / (1 + math.dot(a, b));
				if (i == 4) {
					var q = p + (r - kink) * a;
					Add(q.x, q.y, kink);
				}
				Add(p.x, p.y, r);
			}
			Add(points[5].x - corner, points[5].y + corner, corner);
		}

		private void Add(double radius, double height, double round)
			=> _profile.Add((float3)new double3(radius, height, round));

		internal void Probe(in CircleCollider circle, in BallState ball, ref UnifiedContact c)
		{
			var pos = (double3)(ball.Position - new float3(circle.Center, circle.ZLow)) * Length;
			var rho = math.length(pos.xy);
			var p = new double2(rho, pos.z + Sink);
			var gap = double.PositiveInfinity;
			var normal = new double2(0, 1);
			var curvature = 0.0;
			for (var i = 1; i < _profile.Length; i++) {
				double3 a = _profile[i - 1], b = _profile[i];
				if (a.z != b.z) continue;
				var run = b.xy - a.xy;
				var t = math.saturate(math.dot(p - a.xy, run) / math.max(1e-20, math.lengthsq(run)));
				var centre = a.xy + t * run;
				var distance = math.distance(p, centre) - a.z;
				if (distance >= gap) continue;
				gap = distance;
				normal = math.normalizesafe(p - centre, new double2(0, 1));
				var surfaceRadius = centre.x + a.z * normal.x;
				curvature = surfaceRadius > 0.0001 ? normal.x / surfaceRadius : 0;
				if (t == 0 && i > 1 || t == 1) curvature += 1 / math.max(0.0002, a.z);
			}
			var r = ball.Radius * Length;
			var n = new double3(normal.x * math.normalizesafe(pos.xy), normal.y);
			c.Cap = true;
			c.Axis = new double3(0, 0, -1);
			c.Normal = n;
			c.Depth = r - gap;
			c.StartLinearSpeed = Rate;
			c.InverseDriveMass = 1 / BodyMass;
			c.IncomingSpeed = -math.dot((double3)ball.Velocity - Rate / Speed * c.Axis, n);
			c.Law = UnifiedContactLaw.Create(VisualPinball.Engine.VPT.ItemType.Primitive, 1 / math.max(1 / (50 * r), 1 / r + curvature));
		}

		internal void Accept(in UnifiedDrive d, int ball)
		{
			if (!_closed) _owner = ball;
			EndRate = d.End;
			Coupled = true;
		}

		internal void Advance(ref PhysicsState state, int id, ref TriggerMovementState movement, double h)
		{
			var gravity = -state.Env.Gravity.z * Speed / 0.01;
			var next = EndRate;
			if (!Coupled) {
				var k = Spring / BodyMass;
				next = Rate + h * (gravity - 0.1 / BodyMass - k * (Sink + 0.5 * h * Rate)) / (1 + 0.25 * h * h * k);
			}
			Coupled = false;
			var end = Sink + 0.5 * h * (Rate + next);
			if (end < 0 || end > Travel) {
				var stop = end < 0 ? 0 : Travel;
				var a = (next - Rate) / h;
				var impact = math.sqrt(math.max(0, Rate * Rate + 2 * (stop - Sink) * a));
				next = (end < 0 ? 0.2 : -0.2) * impact;
				if (2 * math.abs(next) <= 0.0002 * math.abs(a)) next = 0;
				end = stop;
			}
			Sink = end;
			Rate = next;
			movement.HeightOffset = -(float)(end / Length);
			var closed = Sink >= Close;
			if (closed == _closed) return;
			_closed = closed;
			if (state.Balls.ContainsKey(_owner)) {
				if (closed) state.InsideOfs.SetInsideOf(id, _owner);
				else state.InsideOfs.SetOutsideOf(id, _owner);
			}
			state.EventQueue.Enqueue(new EventData(closed ? EventId.HitEventsHit : EventId.HitEventsUnhit, id, _owner, true));
		}
	}
}
