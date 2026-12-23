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

using System;
using Unity.Collections;
using Unity.Mathematics;
using VisualPinball.Unity.Collections;
using static VisualPinball.Unity.UnifiedContactLaw;

namespace VisualPinball.Unity
{
	// The default steel-core playfield magnet. The grid is a bake of the
	// axisymmetric field, independent of table pose and coil drive.
	internal partial struct UnifiedIron : IDisposable
	{
		private const int Radial = 166, Gaps = 62;
		private const double MinGap = 0.0001;
		private const double InvMinGap = 1.0 / MinGap;
		private const double LogMinGap = -9.210340371976182; // math.log(MinGap)
		private const double LogGapScale = 8.590790447869159; // 49.0 / math.log(300.0)
		private const double Amps = 48 / 25.3116049383;
		private const double Tau = 0.191008833 / 25.3116049383;
		private NativeArray<double4> _grid;
		private NativeArray<double> _logGaps;
		private double _maxRadial, _maxRadialSq, _maxGap;
		private NativeList<double4> _poles;
		private NativeList<Source> _sources;
		internal NativeList<UnifiedAir> Coils;
		internal NativeArray<float> AirGrid;
		private bool _airOn;
		internal bool Active => _airOn || _poles.IsCreated && _poles.Length > 0;

		internal static NativeArray<T> LoadGrid<T>(string name, int count) where T : unmanaged
		{
			var asset = UnityEngine.Resources.Load<UnityEngine.TextAsset>(name);
			if (!asset) throw new InvalidOperationException($"Missing magnetic data in Resources/{name}.bytes.");
			var data = asset.GetData<T>();
			if (data.Length != count) throw new InvalidOperationException($"Invalid magnetic data in Resources/{name}.bytes.");
			return new NativeArray<T>(data, Allocator.Persistent);
		}

		internal void Build(ref NativeParallelHashMap<int, MagnetState> magnets)
		{
			using var it = magnets.GetEnumerator();
			while (it.MoveNext()) {
				ref var m = ref it.Current.Value;
				if (m.MagnetType != MagnetType.Playfield || m.IsKinematic || m.CoupleToHinge || m.GrabRadius > 0) continue;
				if (m.IsAirCore) {
					_pairs.Build(false);
					if (!AirGrid.IsCreated) {
						AirGrid = LoadGrid<float>("UnifiedAir", UnifiedAir.Size * UnifiedAir.Size * UnifiedAir.Channels);
						Coils = new NativeList<UnifiedAir>(magnets.Count(), Allocator.Persistent);
						if (!_sources.IsCreated) _sources = new NativeList<Source>(8, Allocator.Persistent);
					}
					m.PreparedProfile = m.Profile;
					continue;
				}
				if (m.Profile != MagnetForceProfile.Physical || m.Strength <= 0) continue;
				_pairs.Build(true);
				if (!_grid.IsCreated) {
					_grid = LoadGrid<double4>("UnifiedIron", Radial * (1 + Gaps));
					_maxRadial = _grid[Radial - 1].x;
					_maxRadialSq = _maxRadial * _maxRadial;
					_maxGap = _grid[Gaps - 1].y;
					_logGaps = new NativeArray<double>(Gaps, Allocator.Persistent);
					for (var k = 0; k < Gaps; k++) _logGaps[k] = math.log(_grid[k].y);
					if (!_sources.IsCreated) _sources = new NativeList<Source>(8, Allocator.Persistent);
					_poles = new NativeList<double4>(magnets.Count(), Allocator.Persistent);
				}
				m.PreparedProfile = m.Profile;
			}
		}

		public void Dispose()
		{
			if (_poles.IsCreated) _poles.Dispose();
			_pairs.Dispose();
			if (_sources.IsCreated) _sources.Dispose();
			if (_logGaps.IsCreated) _logGaps.Dispose();
			if (_grid.IsCreated) _grid.Dispose();
			if (Coils.IsCreated) Coils.Dispose();
			if (AirGrid.IsCreated) AirGrid.Dispose();
		}

		internal static void Advance(ref MagnetState m, double seconds)
		{
			var target = m.IsEnabled ? math.saturate(m.CommandedPower) : 0;
			if (target != m.EffectiveCurrent) {
				var current = target + (m.EffectiveCurrent - target) * math.exp(-seconds / (m.IsAirCore ? UnifiedAir.Tau : Tau));
				m.EffectiveCurrent = target == 0 && current * (m.IsAirCore ? UnifiedAir.Amps : Amps) < 1e-6 ? 0 : (float)current;
			}
			m.EffectiveStrength = m.Strength * m.EffectiveCurrent;
		}

		internal void Begin(ref PhysicsState state)
		{
			if (!_sources.IsCreated) return;
			_airOn = false;
			if (Coils.IsCreated) Coils.Clear();
			if (_poles.IsCreated) _poles.Clear();
			using var it = state.MagnetStates.GetEnumerator();
			while (it.MoveNext()) {
				ref var m = ref it.Current.Value;
				if (!m.UnifiedIron) continue;
				if (m.IsAirCore) {
					_airOn |= m.EffectiveStrength != 0;
					Coils.Add(new UnifiedAir {
						Centre = new double3(m.Position, m.Height) * Length,
						Axis = math.normalizesafe((double3)m.CoilAxis, new double3(0, 0, 1)),
						Current = UnifiedAir.Amps * m.EffectiveStrength / 10, Item = it.Current.Key,
						Stop = m.Profile == MagnetForceProfile.AirCoreWithStop
					});
				} else if (m.EffectiveStrength != 0)
					_poles.Add(new double4((double2)m.Position * Length, m.Height * Length, math.abs(m.EffectiveStrength) / 10.0));
			}
		}

		// MagnetCore::Model::Energy, one current level. The radial grid changes
		// spacing at 30 mm. Height is interpolated in log gap, then linearly
		// continued below 0.1 mm so a resting ball still feels the normal load.
		internal double3 Energy(double x, double gap) => Energy(x, gap, false, out _);

		// Scalar energy only (for Prepare and Gonzalez end-point), skipping all
		// derivative and curvature basis evaluations.
		private double EnergyValue(double x, double gap)
		{
			if (x > _maxRadial || gap > _maxGap) return 0;
			var i = math.min(Radial - 2, x <= 0.030 ? (int)(x * 2000.0) : 60 + (int)((x - 0.030) * 1000.0));
			var ix = _grid[i];
			Shapes0((x - ix.x) * ix.z, out var u);
			var invZ = 1.0 / ix.z;
			if (gap <= MinGap) {
				var a0 = _grid[Radial + i * Gaps];
				var a1 = _grid[Radial + (i + 1) * Gaps];
				var weight = new double4(1, 1, invZ, invZ);
				var baseRow = new double4(a0.x, a1.x, a0.y, a1.y) * weight;
				var slopeRow = new double4(a0.z, a1.z, a0.w, a1.w) * weight * InvMinGap;
				return math.dot(u, baseRow + (gap - MinGap) * slopeRow);
			}
			var logH = math.log(gap);
			var k = math.clamp((int)((logH - LogMinGap) * LogGapScale), 0, Gaps - 2);
			var ih = _grid[k];
			Shapes0((logH - _logGaps[k]) * ih.w, out var v);
			var invW = 1.0 / ih.w;
			var scale = new double4(1, invZ, invW, invZ * invW);
			double ex = 0;
			for (var a = 0; a < 2; a++) {
				var w = new double2(u[a], u[a + 2]);
				var rowBase = Radial + (i + a) * Gaps + k;
				for (var b = 0; b < 2; b++) {
					var f = _grid[rowBase + b] * scale;
					ex += math.dot(w, f.xy * v[b] + f.zw * v[b + 2]);
				}
			}
			return ex;
		}

		// Second derivatives are (radial, mixed, vertical) in SI units.
		private double3 Energy(double x, double gap, bool curvature, out double3 second)
		{
			second = default;
			if (x > _maxRadial || gap > _maxGap) return default;
			var i = math.min(Radial - 2, x <= 0.030 ? (int)(x * 2000.0) : 60 + (int)((x - 0.030) * 1000.0));
			var ix = _grid[i];
			double4 u, du, ddu = default;
			if (curvature) Shapes2((x - ix.x) * ix.z, out u, out du, out ddu);
			else Shapes1((x - ix.x) * ix.z, out u, out du);
			var invZ = 1.0 / ix.z;
			// A rolling ball normally stays below the first gap row. Here
			// v = 0 and the log-height derivatives reduce to one cubic.
			if (gap <= MinGap) {
				var a0 = _grid[Radial + i * Gaps];
				var a1 = _grid[Radial + (i + 1) * Gaps];
				var weight = new double4(1, 1, invZ, invZ);
				var baseRow = new double4(a0.x, a1.x, a0.y, a1.y) * weight;
				var slopeRow = new double4(a0.z, a1.z, a0.w, a1.w) * weight * InvMinGap;
				if (curvature) {
					second.x = math.dot(ddu, baseRow) * ix.z * ix.z;
					second.y = math.dot(du, slopeRow) * ix.z;
				}
				var rowAtGap = baseRow + (gap - MinGap) * slopeRow;
				return new double3(math.dot(u, rowAtGap), math.dot(du, rowAtGap) * ix.z, math.dot(u, slopeRow));
			}
			var logH = math.log(gap);
			var k = math.clamp((int)((logH - LogMinGap) * LogGapScale), 0, Gaps - 2);
			var ih = _grid[k];
			double4 v, dv, ddv = default;
			if (curvature) Shapes2((logH - _logGaps[k]) * ih.w, out v, out dv, out ddv);
			else Shapes1((logH - _logGaps[k]) * ih.w, out v, out dv);
			var invW = 1.0 / ih.w;
			var scale = new double4(1, invZ, invW, invZ * invW);
			var e = double4.zero;
			for (var a = 0; a < 2; a++) {
				var w = new double2(u[a], u[a + 2]);
				var dw = new double2(du[a], du[a + 2]);
				var rowBase = Radial + (i + a) * Gaps + k;
				for (var b = 0; b < 2; b++) {
					var f = _grid[rowBase + b] * scale;
					var row = f.xy * v[b] + f.zw * v[b + 2];
					var slope = f.xy * dv[b] + f.zw * dv[b + 2];
					if (curvature) {
						second.x += ddu[a] * row.x + ddu[a + 2] * row.y;
						second.z += math.dot(w, f.xy * ddv[b] + f.zw * ddv[b + 2]);
					}
					e += new double4(math.dot(w, row), math.dot(dw, row), math.dot(w, slope), math.dot(dw, slope));
				}
			}
			var dh = ih.w / gap;
			if (curvature) {
				second.x *= ix.z * ix.z;
				second.y = e.w * ix.z * dh;
				second.z = (second.z * ih.w - e.z) * dh / gap;
			}
			return new double3(e.x, e.y * ix.z, e.z * dh);
		}

		private static void Shapes0(double t, out double4 shape)
		{
			var s = 1 - t;
			shape = new double4((1 + 2 * t) * s * s, (3 - 2 * t) * t * t, t * s * s, -s * t * t);
		}

		private static void Shapes1(double t, out double4 shape, out double4 derivative)
		{
			var s = 1 - t;
			shape = new double4((1 + 2 * t) * s * s, (3 - 2 * t) * t * t, t * s * s, -s * t * t);
			derivative = new double4(-6 * s * t, 6 * s * t, s * (1 - 3 * t), t * (3 * t - 2));
		}

		private static void Shapes2(double t, out double4 shape, out double4 derivative, out double4 second)
		{
			var s = 1 - t;
			second = new double4(12 * t - 6, 6 - 12 * t, 6 * t - 4, 6 * t - 2);
			shape = new double4((1 + 2 * t) * s * s, (3 - 2 * t) * t * t, t * s * s, -s * t * t);
			derivative = new double4(-6 * s * t, 6 * s * t, s * (1 - 3 * t), t * (3 * t - 2));
		}

		internal void Limit(in BallState ball, ref float dt)
		{
			var p = (double3)ball.Position * Length;
			var reach = math.length(ball.Velocity) * Length * dt;
			if (_airOn) {
				for (var i = 0; i < Coils.Length; i++) {
					var range = 0.05 + reach;
					if (Coils[i].Current != 0 && math.lengthsq(p - Coils[i].Centre) < range * range) dt = math.min(dt, 0.02f);
				}
			}
			for (var i = 0; _poles.IsCreated && i < _poles.Length; i++) {
				var d = p - _poles[i].xyz;
				d.z = math.max(0, d.z - ball.Radius * Length);
				if (math.lengthsq(d) < (0.035 + reach) * (0.035 + reach)) dt = math.min(dt, 0.02f);
			}
		}

		private struct Source
		{
			internal double3 Position;
			internal double Initial, Scale;
			internal bool Iron, Air;
		}

		internal void Prepare(ref PhysicsState state, ref NativeList<UnifiedBall> bodies, double seconds)
		{
			_sources.ResizeUninitialized(bodies.Length);
			for (var j = 0; j < bodies.Length; j++) {
				ref var body = ref bodies.GetElementAsRef(j);
				ref var ball = ref state.Balls.GetValueByEntryIndex(body.Entry);
				ref var source = ref _sources.GetElementAsRef(j);
				source = default;
				if (body.InvMass == 0 || ball.ManualControl) continue;
				source.Position = (double3)ball.Position * Length;
				var reach = seconds * math.length(body.StartVelocity) + 0.001;
				if (_airOn) {
					for (var i = 0; i < Coils.Length; i++) {
						var range = UnifiedAir.Reach + reach;
						if (Coils[i].Current != 0 && math.lengthsq(source.Position - Coils[i].Centre) < range * range) source.Air = true;
					}
				}
				for (var i = 0; _poles.IsCreated && i < _poles.Length; i++) {
					var d = source.Position - _poles[i].xyz;
					var range = _maxRadial + reach;
					if (d.z - body.Radius > _maxGap + reach || math.lengthsq(d.xy) > range * range) continue;
					source.Iron = true;
					source.Initial = AtValue(source.Position, body.Radius);
					break;
				}
				if (source.Iron || source.Air) {
					var steel = (7800 * (4 * math.PI / 3)) * body.Radius * body.Radius * body.Radius;
					source.Scale = 1 / (body.InvMass * steel * math.max(0.001, ball.Mass));
				}
			}
		}

		internal bool Affects(int i) => Active && _sources[i].Scale != 0;

		private double AtValue(double3 p, double radius)
		{
			double value = 0;
			for (var i = 0; _poles.IsCreated && i < _poles.Length; i++) {
				var pole = _poles[i];
				var d = p - pole.xyz;
				var rSq = math.lengthsq(d.xy);
				var gap = math.max(0, d.z) - radius;
				if (rSq > _maxRadialSq || gap > _maxGap) continue;
				value += pole.w * EnergyValue(math.sqrt(rSq), gap);
			}
			return value;
		}

		private double At(double3 p, double radius, bool curvature, out double3 gradient, out double3x3 hessian)
		{
			double value = 0;
			gradient = default;
			hessian = default;
			for (var i = 0; _poles.IsCreated && i < _poles.Length; i++) {
				var pole = _poles[i];
				var d = p - pole.xyz;
				var rSq = math.lengthsq(d.xy);
				var gap = math.max(0, d.z) - radius;
				if (rSq > _maxRadialSq || gap > _maxGap) continue;
				var r = math.sqrt(rSq);
				var e = Energy(r, gap, curvature, out var second);
				var n = r > 1e-12 ? d.xy / r : double2.zero;
				value += pole.w * e.x;
				gradient += pole.w * new double3(n * e.y, d.z > 0 ? e.z : 0);
				if (!curvature) continue;
				var across = r > 1e-9 ? e.y / r : second.x;
				var radial = (second.x - across) * n;
				var cross = d.z > 0 ? second.y * n : double2.zero;
				hessian += new double3x3(
					across + radial.x * n.x, radial.x * n.y, cross.x,
					radial.x * n.y, across + radial.y * n.y, cross.y,
					cross.x, cross.y, d.z > 0 ? second.z : 0) * pole.w;
			}
			return value;
		}

		// GroupStep::Gonzalez. Correct only the component parallel to the
		// displacement so impulse work and the change in field energy agree.
		internal double3 Gradient(int index, double radius, double3 delta, bool jacobian, out double3x3 hessian)
		{
			var source = _sources[index];
			double3 g = 0;
			hessian = default;
			if (source.Iron) g = SteelGradient(in source, radius, delta, jacobian, out hessian);
			if (source.Air) {
				var mid = source.Position + 0.5 * delta;
				for (var i = 0; i < Coils.Length; i++) {
					g -= Coils[i].Pull(in AirGrid, mid, radius, jacobian, out var slope, out _);
					if (jacobian) hessian -= slope;
				}
			}
			if (jacobian) hessian *= source.Scale;
			return g * source.Scale;
		}

		private double3 SteelGradient(in Source source, double radius, double3 delta, bool jacobian, out double3x3 hessian)
		{
			var end = AtValue(source.Position + delta, radius);
			At(source.Position + delta * 0.5, radius, jacobian, out var g, out hessian);
			var residual = end - source.Initial - math.dot(g, delta);
			var sq = math.lengthsq(delta);
			if (sq > 1e-26 && math.abs(residual) > 3.56e-15 * math.abs(end) + 1e-15 * math.length(g))
				g += delta * (residual / sq);
			return g;
		}
	}
}
