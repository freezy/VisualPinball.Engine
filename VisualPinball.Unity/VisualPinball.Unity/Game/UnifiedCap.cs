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
		private double _invMass, _k, _preloadOverMass;
		internal bool Ready => BodyMass > 0;
		internal bool Moving, Coupled;
		internal double EndRate;
		private int _owner;
		private bool _closed;
		private FixedList128Bytes<float3> _profile;
		// Full double-precision 1 / max(1e-20, |b - a|^2) per profile step i = 1..Length-1.
		private FixedList64Bytes<double> _invLenSq;

		internal struct ProbeHit
		{
			internal double3 Normal;
			internal double Depth, IncomingSpeed;
			internal double CentreX, NormalX, Round;
			internal bool AtCap;
		}

		internal void Build(double radius, bool star)
		{
			BodyMass = star ? 0.0025 : 0.001;
			_invMass = 1 / BodyMass;
			_k = Spring * _invMass;
			_preloadOverMass = 0.1 * _invMass;
			_profile.Clear();
			if (!star) {
				var r = math.min(radius, Corner);
				Add(0, Travel - r, r);
				Add(radius - r, Travel - r, r);
				Add(radius - r, Travel - 0.00397 + r, r);
			} else {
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

			_invLenSq.Clear();
			for (var i = 1; i < _profile.Length; i++) {
				double3 a = _profile[i - 1], b = _profile[i];
				_invLenSq.Add(a.z != b.z ? 0 : 1.0 / math.max(1e-20, math.lengthsq(b.xy - a.xy)));
			}
		}

		private void Add(double radius, double height, double round)
			=> _profile.Add((float3)new double3(radius, height, round));

		internal void ProbeGeometry(in CircleCollider circle, in BallState ball, out ProbeHit hit)
		{
			var pos = (double3)(ball.Position - new float3(circle.Center, circle.ZLow)) * Length;
			var rho = math.length(pos.xy);
			var p = new double2(rho, pos.z + Sink);
			var gap = double.PositiveInfinity;
			var bestDiff = new double2(0, 1);
			var bestDist = 0.0;
			var bestCentreX = 0.0;
			var bestRound = 0.0;
			var bestAtCap = false;
			for (var i = 1; i < _profile.Length; i++) {
				var invLenSq = _invLenSq[i - 1];
				if (invLenSq == 0) continue;
				double3 a = _profile[i - 1], b = _profile[i];
				var run = b.xy - a.xy;
				var t = math.saturate(math.dot(p - a.xy, run) * invLenSq);
				var centre = a.xy + t * run;
				var diff = p - centre;
				var dist = math.length(diff);
				var distance = dist - a.z;
				if (distance >= gap) continue;
				gap = distance;
				bestDiff = diff;
				bestDist = dist;
				bestCentreX = centre.x;
				bestRound = a.z;
				bestAtCap = t == 0 && i > 1 || t == 1;
			}
			var normal = bestDist > 1e-19 ? bestDiff / bestDist : new double2(0, 1);
			var dir = rho > 1e-19 ? pos.xy / rho : double2.zero;
			var n = new double3(normal.x * dir, normal.y);
			var r = ball.Radius * Length;
			hit = new ProbeHit {
				Normal = n,
				Depth = r - gap,
				IncomingSpeed = -math.dot((double3)ball.Velocity, n) - Rate * n.z / Speed,
				CentreX = bestCentreX,
				NormalX = normal.x,
				Round = bestRound,
				AtCap = bestAtCap
			};
		}

		internal void FinishProbe(double ballRadiusSi, in ProbeHit hit, ref UnifiedContact c)
		{
			var surfaceRadius = hit.CentreX + hit.Round * hit.NormalX;
			var curvature = surfaceRadius > 0.0001 ? hit.NormalX / surfaceRadius : 0;
			if (hit.AtCap) curvature += 1 / math.max(0.0002, hit.Round);
			c.Cap = true;
			c.Axis = new double3(0, 0, -1);
			c.Normal = hit.Normal;
			c.Depth = hit.Depth;
			c.StartLinearSpeed = Rate;
			c.InverseDriveMass = _invMass;
			c.IncomingSpeed = hit.IncomingSpeed;
			c.Law = UnifiedContactLaw.Create(VisualPinball.Engine.VPT.ItemType.Primitive,
				1 / math.max(1 / (50 * ballRadiusSi), 1 / ballRadiusSi + curvature));
		}

		internal void Accept(in UnifiedDrive d, int ball)
		{
			if (!_closed) _owner = ball;
			EndRate = d.End;
			Coupled = true;
		}

		internal void Advance(ref PhysicsState state, int id, ref TriggerMovementState movement, double h, double gravity)
		{
			var next = EndRate;
			if (!Coupled) {
				next = Rate + h * (gravity - _preloadOverMass - _k * (Sink + 0.5 * h * Rate)) / (1 + 0.25 * h * h * _k);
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
