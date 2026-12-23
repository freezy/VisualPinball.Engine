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
using VisualPinball.Engine.Game;
using static VisualPinball.Unity.UnifiedContactLaw;

namespace VisualPinball.Unity
{
	// BumperGroup::Part. The bottom of the bumper is at the local playfield.
	// Positive ring travel is down. Skirt tilt is a rotation vector about
	// the top centre. The stem follows the tilt without its own inertia.
	internal struct UnifiedBumper
	{
		internal const double RingMass = 0.105, Stroke = 0.010;
		internal const double TiltWeight = 1.874e-6;
		private const double Seat = 0.1 * math.PI / 180;
		private const double Clearance = 0.00318, Pivot = Clearance + 0.00227;
		private const double Radius = 0.03175;
		// Exact squared tilt roots of 0.04489 * (sin(a) + cos(a) - 1) = 0.00079375.
		// _limit = asin(Clearance / _rim) <= 0.919 rad, so |Tilt|^2 is always below SwitchTiltMaxSq.
		private const double SwitchTiltSq = 0.00031834505659949835;
		private const double SwitchTiltMaxSq = 2.4116664367417147;
		// 2.94 * (1.25 * RingMass / stiffness)^0.4 for top (40 MPa) and bottom (200/1.82 GPa) stops.
		private const double StopDurationTop = 0.0030548758357222677;
		private const double StopDurationBottom = 0.00012865720626777943;
		// AE-23-800 coil parameters at bottom (gap = 0) and top (gap = Stroke) stops.
		private const double InductanceBottom = 0.01577, InvInductanceBottom = 1.0 / InductanceBottom;
		private const double ChordBottom = 1.2901794145420211, RateBottom = 3.769 / InductanceBottom;
		private const double InductanceTop = 0.0091342544924720732, InvInductanceTop = 1.0 / InductanceTop;
		private const double ChordTop = 0.3412945358170022, RateTop = 3.769 / InductanceTop;
		private const double SteadyCurrent = 28.0 / 3.769;

		internal struct StopCache
		{
			internal double H;
			private double _uBottom, _eBottom, _uTop, _eTop;
			private bool _hasBottom, _hasTop;

			internal void GetBottom(out double u, out double e)
			{
				if (!_hasBottom) {
					_uBottom = H * RateBottom;
					_eBottom = math.abs(_uBottom) < 1e-5 ? 0 : math.exp(-_uBottom);
					_hasBottom = true;
				}
				u = _uBottom;
				e = _eBottom;
			}

			internal void GetTop(out double u, out double e)
			{
				if (!_hasTop) {
					_uTop = H * RateTop;
					_eTop = math.abs(_uTop) < 1e-5 ? 0 : math.exp(-_uTop);
					_hasTop = true;
				}
				u = _uTop;
				e = _eTop;
			}
		}

		internal struct ProbeHit
		{
			internal double3 Normal;
			internal double Depth, IncomingSpeed;
			internal double CentreX, NormalX, Round, S;
		}

		internal double Drop, Rate, Current;
		internal double2 Tilt;
		private double _pulse, _rim, _limit, _limitSq, _spring, _loss;
		private double _ringAx, _ringSpan, _ringStart;
		private double2 _ringTangent;
		private double _skirtAx, _skirtInnerMin, _skirtSpan, _skirtTaper, _skirtTaperSlope;
		private double2 _skirtTangent;
		private int _owner;
		internal bool Closed;
		private bool _pending;
		internal bool Ready => _rim > 0;
		internal bool Active => _pulse > 0 || Current > 1e-8 || Drop > 0 || Rate != 0;
		internal bool Moving => Active || math.lengthsq(Tilt) > 0;

		internal void Build(double radius)
		{
			var scale = radius / Radius;
			_rim = math.max(0.004, radius - 0.00025);
			_limit = math.asin(Clearance / _rim);
			_limitSq = _limit * _limit;
			_spring = 0.38 / _limit - 0.02 / math.sqrt(_limitSq + Seat * Seat);
			_loss = 1.9 * _rim * _rim;

			_ringAx = 0.0225 * scale;
			var ringDiff = new double2(Radius * scale - _ringAx, 0.0298875 - 0.0221875);
			_ringSpan = math.length(ringDiff);
			_ringTangent = ringDiff / _ringSpan;
			_ringStart = 0.00095 * _ringTangent.x;

			_skirtAx = 0.02245 * scale;
			_skirtInnerMin = 0.019 * scale;
			var skirtDiff = new double2(_rim - _skirtAx, -0.00202);
			_skirtSpan = math.length(skirtDiff);
			_skirtTangent = skirtDiff / _skirtSpan;
			_skirtTaper = 0.00025 / _skirtSpan;
			_skirtTaperSlope = _skirtTaper / math.sqrt(1 - _skirtTaper * _skirtTaper);
		}

		internal void Fire()
		{
			_pending = false;
			if (_pulse <= 0) _pulse = 0.04;
		}

		internal void CycleStart()
		{
			if (_pending) Fire();
		}

		internal void LimitStep(ref float dt)
		{
			if (!Active) return;
			dt = math.min(dt, 0.02f);
			if (_pulse > 1e-9) dt = math.min(dt, (float)(_pulse * 100));
			if (Rate == 0) return;
			var t = (Rate > 0 ? Stroke - Drop : -Drop) / Rate;
			if (t > 1e-9) dt = math.min(dt, (float)(100 * t));
		}

		internal double RingImpulse(double end, double h, double gravity, out double current, out double tangent)
		{
			var dx = 0.5 * h * (Rate + end);
			current = Current;
			var force = UnifiedSling.Coil(Stroke - Drop, math.clamp(dx, -Drop, Stroke - Drop), _pulse > 0, ref current, h);
			tangent = 0.5 * h * (0.5 + 50 * h);
			return h * (force - 1.6 - 100 * (Drop + 0.5 * dx) - RingMass * gravity) - 0.5 * dx;
		}

		internal void AcceptRing(double end, double current, double h, double gravity)
		{
			Drop += 0.5 * h * (Rate + end);
			Rate = end;
			Current = current;
			_pulse -= h;
			if (_pulse < 1e-8) _pulse = 0;
			var top = Drop <= 1e-9 && end < 0;
			var bottom = Drop >= Stroke - 1e-9 && end > 0;
			if (!top && !bottom) return;
			Drop = top ? 0 : Stroke;
			var rebound = (top ? 0.4 : 0.3) * math.abs(end);
			var force = RingImpulse(0, h, gravity, out _, out _) / h;
			var acceleration = (top ? -force : force) / RingMass;
			// A hop shorter than the Hertz impact duration stays on the stop.
			// 2 * rebound < acceleration * C * max(1e-15, rebound)^(-0.2)
			// <=> (2 * rebound)^5 * max(1e-15, rebound) < (acceleration * C)^5.
			if (acceleration > 0) {
				var lhs = 2 * rebound;
				var rhs = acceleration * (top ? StopDurationTop : StopDurationBottom);
				var l2 = lhs * lhs;
				var r2 = rhs * rhs;
				if (l2 * l2 * lhs * math.max(1e-15, rebound) < r2 * r2 * rhs) rebound = 0;
			}
			Rate = top ? rebound : -rebound;
		}

		internal void FreeRing(double h, double gravity)
		{
			var cache = new StopCache { H = h };
			FreeRing(h, gravity, ref cache);
		}

		internal void FreeRing(double h, double gravity, ref StopCache cache)
		{
			var baseForce = -1.6 - 100 * Drop - RingMass * gravity;
			var powered = _pulse > 0;
			if (!powered && Current == 0) {
				if (Rate == 0 && (Drop == 0 && baseForce <= 0 || Drop == Stroke && baseForce >= 0)) {
					AcceptRing(0, 0, h, gravity);
					return;
				}
				var tangent0 = 0.5 * h * (0.5 + 50 * h);
				AcceptRing(((RingMass - tangent0) * Rate + h * baseForce) / (RingMass + tangent0), 0, h, gravity);
				return;
			}
			// Pinned-at-stop fast paths: for u <= 1 (LimitStep caps active jets at h <= 0.2 ms,
			// u <= 0.083), OverLoop's force is bounded by 0.5 * Chord * min/max(I)^2, avoiding
			// per-bumper exp() and the Newton loop while seated at Drop == Stroke or Drop == 0.
			if (Rate == 0) {
				if (Drop == Stroke) {
					if (powered) {
						if (math.abs(Current - SteadyCurrent) <= 1e-13 && 0.5 * ChordBottom * Current * Current + baseForce > 1e-9) {
							_pulse -= h;
							if (_pulse < 1e-8) _pulse = 0;
							return;
						}
						cache.GetBottom(out var u, out var e);
						if (u <= 1) {
							var nextCurrent = math.abs(u) < 1e-5
								? Current + (h * 28 - h * 3.769 * Current) * InvInductanceBottom * (1 - 0.5 * u)
								: SteadyCurrent + (Current - SteadyCurrent) * e;
							var minI = Current >= 0 && nextCurrent >= 0 ? math.min(Current, nextCurrent) : 0;
							if (0.5 * ChordBottom * minI * minI + baseForce > 1e-9) {
								Current = nextCurrent;
								_pulse -= h;
								if (_pulse < 1e-8) _pulse = 0;
								return;
							}
						}
					} else {
						cache.GetBottom(out var u, out var e);
						if (u <= 1) {
							var nextCurrent = math.abs(u) < 1e-5
								? Current - u * Current * (1 - 0.5 * u)
								: Current * e;
							var minI = Current >= 0 && nextCurrent >= 0 ? math.min(Current, nextCurrent) : 0;
							if (0.5 * ChordBottom * minI * minI + baseForce > 1e-9) {
								Current = nextCurrent;
								return;
							}
						}
					}
				} else if (Drop == 0) {
					if (powered) {
						cache.GetTop(out var u, out var e);
						if (u <= 1) {
							var nextCurrent = math.abs(u) < 1e-5
								? Current + (h * 28 - h * 3.769 * Current) * InvInductanceTop * (1 - 0.5 * u)
								: SteadyCurrent + (Current - SteadyCurrent) * e;
							var maxI = math.max(math.abs(Current), math.abs(nextCurrent));
							if (0.5 * ChordTop * maxI * maxI + baseForce < -1e-9) {
								Current = nextCurrent;
								_pulse -= h;
								if (_pulse < 1e-8) _pulse = 0;
								return;
							}
						}
					} else {
						cache.GetTop(out var u, out var e);
						if (u <= 1) {
							var nextCurrent = math.abs(u) < 1e-5
								? Current - u * Current * (1 - 0.5 * u)
								: Current * e;
							var maxI = math.max(math.abs(Current), math.abs(nextCurrent));
							if (0.5 * ChordTop * maxI * maxI + baseForce < -1e-9) {
								Current = nextCurrent;
								return;
							}
						}
					}
				}
			}
			var halfH = 0.5 * h;
			var springDamp = 0.5 + 50 * h;
			var invDenom = 1.0 / (RingMass + halfH * springDamp);
			var from = (Stroke - Drop) * UnifiedSling.InvBobbin + UnifiedSling.Offset;
			var invFrom = 1.0 / from;
			var hBase = h * baseForce;
			var end = Rate;
			for (var i = 0; i < 10; i++) {
				var dx = halfH * (Rate + end);
				var current = Current;
				var force = UnifiedSling.CoilPrepared(from, invFrom, math.clamp(dx, -Drop, Stroke - Drop), powered, ref current, h, 28);
				var impulse = h * force + hBase - dx * springDamp;
				if (Rate == 0 && (Drop == 0 && impulse <= 0 || Drop == Stroke && impulse >= 0)) {
					AcceptRing(0, current, h, gravity);
					return;
				}
				var residual = RingMass * (Rate - end) + impulse;
				if (math.abs(residual) <= 1e-13 || i == 9) {
					AcceptRing(end, current, h, gravity);
					return;
				}
				end += residual * invDenom;
			}
		}

		// Exact radial potential difference divided by the change in squared
		// tilt. Use twice the mean rate as the unknown, so the contact rows
		// have the same midpoint factor as the other drives.
		internal double2 TiltImpulse(double2 end, double h, out double2x2 tangent, bool needTangent = true)
		{
			var step = 0.5 * h * end;
			var next = Tilt + step;
			var a = math.sqrt(math.lengthsq(Tilt) + Seat * Seat);
			var nextSq = math.lengthsq(next);
			var b = math.sqrt(nextSq + Seat * Seat);
			var ab = a + b;
			var inv = needTangent ? 1.0 / (b * ab) : 0;
			var invAB = needTangent ? b * inv : 1.0 / ab;
			var hRim = h * _rim;
			var k = hRim * (0.02 * invAB + 0.5 * _spring);
			var sum = Tilt + next;
			var impulse = k * sum + _loss * step;
			var hitStop = nextSq > _limitSq;
			var beta = 0.0;
			var axis = double2.zero;
			const double stop = 200;
			if (hitStop) {
				beta = math.sqrt(nextSq);
				axis = next / beta;
				impulse += stop * (beta - _limit) * axis;
			}
			if (needTangent) {
				var grad = -hRim * 0.02 * invAB * inv * next;
				var diag = (k + _loss) * double2x2.identity;
				var jac = diag + new double2x2(grad.x * sum, grad.y * sum);
				if (hitStop) {
					var ratio = _limit / beta;
					jac += stop * ((1 - ratio) * double2x2.identity + ratio * new double2x2(axis.x * axis, axis.y * axis));
				}
				tangent = 0.5 * h * jac;
			} else {
				tangent = default;
			}
			return -impulse;
		}

		internal bool NearRimStop => math.lengthsq(Tilt) >= 0.81 * _limitSq;

		internal void AcceptTilt(double2 end, double h)
		{
			Tilt += 0.5 * h * end;
			var betaSq = math.lengthsq(Tilt);
			if (betaSq > _limitSq) Tilt *= _limit / math.sqrt(betaSq);
			else if (betaSq < 1e-18) Tilt = default;
		}

		// Without external contact forces, TiltImpulse is purely radial along Tilt,
		// so the 2D Newton iteration collapses exactly to a 1D radial solve.
		internal void FreeTilt(double h)
		{
			var r0Sq = math.lengthsq(Tilt);
			if (r0Sq == 0) return;
			var r0 = math.sqrt(r0Sq);
			var a = math.sqrt(r0Sq + Seat * Seat);
			var hRim = h * _rim;
			var halfSpring = 0.5 * _spring;
			// Iteration 0 at r1 = r0: b = a, a + b = 2a, avoiding one sqrt and two divisions.
			var invA = 1.0 / a;
			var k0 = hRim * (0.01 * invA + halfSpring);
			var imp0 = 2 * k0 * r0;
			var dImp0 = k0 + _loss - hRim * 0.01 * invA * invA * invA * r0Sq;
			if (r0 > _limit) {
				imp0 += 200 * (r0 - _limit);
				dImp0 += 200;
			}
			var r1 = r0;
			if (imp0 * imp0 >= 1e-32) {
				r1 = r0 - imp0 / dImp0;
				for (var i = 0; i < 5; i++) {
					var b = math.sqrt(r1 * r1 + Seat * Seat);
					var ab = a + b;
					var inv = 1.0 / (b * ab);
					var invAB = b * inv;
					var k = hRim * (0.02 * invAB + halfSpring);
					var sum = r0 + r1;
					var imp = k * sum + _loss * (r1 - r0);
					var dImp = k + _loss - hRim * 0.02 * invAB * inv * r1 * sum;
					var ar1 = math.abs(r1);
					if (ar1 > _limit) {
						imp += 200 * (ar1 - _limit) * (r1 >= 0 ? 1 : -1);
						dImp += 200;
					}
					if (imp * imp < 1e-32) break;
					r1 -= imp / dImp;
				}
			}
			var mag = math.abs(r1);
			if (mag < 1e-9) {
				Tilt = default;
				return;
			}
			if (mag > _limit) r1 = r1 >= 0 ? _limit : -_limit;
			Tilt *= r1 / r0;
		}

		internal void Switch(ref PhysicsState state, int id, int ball, bool wired)
		{
			var tiltSq = math.lengthsq(Tilt);
			var closed = tiltSq >= SwitchTiltSq && tiltSq <= SwitchTiltMaxSq;
			if (Closed == closed) return;
			Closed = closed;
			if (closed) {
				_owner = ball;
				if (wired && _pulse == 0) _pending = true;
				state.InsideOfs.SetInsideOf(id, ball);
			} else if (state.Balls.ContainsKey(_owner)) {
				state.InsideOfs.SetOutsideOf(id, _owner);
			}
			state.EventQueue.Enqueue(new EventData(closed ? EventId.HitEventsHit : EventId.HitEventsUnhit, id, _owner, true));
		}

		// contactbumper.h's surface of revolution. The skirt tapers from
		// its inner lip to a rounded rim. The steel sheet has constant gauge.
		internal void ProbeRing(double3 pos, double3 ballVel, double ballRadius, double radial, double2 dir, out ProbeHit hit)
		{
			var p = new double2(radial, pos.z);
			var a = new double2(_ringAx, 0.0221875 - Drop);
			var along = math.dot(p - a, _ringTangent);
			var s = math.clamp(along, 0, _ringSpan);
			var centre = a + _ringTangent * s;
			var round = _ringStart;
			var dp = p - centre;
			var dist = math.length(dp);
			var n = dist > 1e-19 ? dp / dist : new double2(0, 1);
			var normal = new double3(dir * n.x, n.y);
			hit = new ProbeHit {
				Normal = normal,
				Depth = ballRadius + round - dist,
				IncomingSpeed = -math.dot(ballVel, normal) - Rate * normal.z / Speed,
				CentreX = centre.x,
				NormalX = n.x,
				Round = round,
				S = s
			};
		}

		internal void FinishRing(double ballRadius, in ProbeHit hit, ref UnifiedContact c)
		{
			c.Depth = hit.Depth;
			c.Normal = hit.Normal;
			c.IncomingSpeed = hit.IncomingSpeed;
			c.Ring = true;
			var curvature = 1 / ballRadius + hit.NormalX / math.max(0.0001, hit.CentreX + hit.NormalX * hit.Round);
			if ((hit.S == 0 || hit.S == _ringSpan) && hit.Round > 0) curvature += 1 / hit.Round;
			var effective = 1 / math.max(1 / (50 * ballRadius), curvature);
			c.Law = UnifiedContactLaw.BumperRing(effective);
			c.Axis = new double3(0, 0, -1);
			c.StartLinearSpeed = Rate;
			if (Rate != 0 || Drop > 0 && Drop < Stroke || (Drop == 0 ? c.Normal.z > 0 : c.Normal.z < 0)) c.InverseDriveMass = 1 / RingMass;
		}

		internal void ProbeSkirt(double3 pos, double3 ballVel, double ballRadius, double radial0, double2 dir0, out ProbeHit hit)
		{
			var rel = pos - new double3(0, 0, Pivot);
			var tiltSq = math.lengthsq(Tilt);
			var rotated = tiltSq >= 1e-24;
			double3 local;
			double3 axis = default;
			double sin = 0, cos = 1;
			double radial;
			double2 dir;
			if (rotated) {
				var angle = math.sqrt(tiltSq);
				axis = new double3(Tilt / angle, 0);
				math.sincos(angle, out sin, out cos);
				local = cos * rel - sin * math.cross(axis, rel) + (1 - cos) * math.dot(axis, rel) * axis;
				radial = math.length(local.xy);
				dir = radial > 1e-19 ? local.xy / radial : new double2(1, 0);
			} else {
				local = rel;
				radial = radial0;
				dir = dir0;
			}
			var p = new double2(radial, local.z);
			var pa = new double2(p.x - _skirtAx, p.y);
			var along = math.dot(pa, _skirtTangent);
			var distance = math.abs(pa.x * _skirtTangent.y - pa.y * _skirtTangent.x);
			var s = math.clamp(along + distance * _skirtTaperSlope, 0, _skirtSpan);
			var centre = new double2(_skirtAx, 0) + _skirtTangent * s;
			var round = _skirtTaper * s;
			var dp = p - centre;
			var dist = math.length(dp);
			if (radial < _skirtAx && math.abs(p.y) < dist - round) {
				centre = new double2(math.max(_skirtInnerMin, radial), 0);
				round = 0;
				dp = p - centre;
				dist = math.length(dp);
			}
			var n = dist > 1e-19 ? dp / dist : new double2(0, 1);
			var normal = new double3(dir * n.x, n.y);
			var worldNormal = rotated
				? cos * normal + sin * math.cross(axis, normal) + (1 - cos) * math.dot(axis, normal) * axis
				: normal;
			hit = new ProbeHit {
				Normal = worldNormal,
				Depth = ballRadius + round - dist,
				IncomingSpeed = -math.dot(ballVel, worldNormal),
				CentreX = centre.x,
				NormalX = n.x,
				Round = round,
				S = s
			};
		}

		internal void FinishSkirt(double3 pos, double ballRadius, in ProbeHit hit, ref UnifiedContact c)
		{
			c.Depth = hit.Depth;
			c.Normal = hit.Normal;
			c.IncomingSpeed = hit.IncomingSpeed;
			c.Skirt = true;
			var curvature = 1 / ballRadius + hit.NormalX / math.max(0.0001, hit.CentreX + hit.NormalX * hit.Round);
			if ((hit.S == 0 || hit.S == _skirtSpan) && hit.Round > 0) curvature += 1 / hit.Round;
			var effective = 1 / math.max(1 / (50 * ballRadius), curvature);
			c.Law = UnifiedContactLaw.Create(VisualPinball.Engine.VPT.ItemType.Bumper, effective);
			c.Lever = pos - new double3(0, 0, Pivot) - ballRadius * c.Normal;
			c.InverseDriveMass = 1 / TiltWeight;
		}
	}
}
