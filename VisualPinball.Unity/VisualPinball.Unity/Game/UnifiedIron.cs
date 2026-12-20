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
	internal struct UnifiedIron : IDisposable
	{
		private const int Radial = 166, Gaps = 62;
		private const double MinGap = 0.0001;
		private const double Amps = 48 / 25.3116049383;
		private const double Tau = 0.191008833 / 25.3116049383;
		private NativeArray<double4> _grid;
		private NativeList<double4> _poles;
		internal bool Active => _poles.IsCreated && _poles.Length > 0;

		internal void Build(ref NativeParallelHashMap<int, MagnetState> magnets)
		{
			using var it = magnets.GetEnumerator();
			while (it.MoveNext()) {
				ref var m = ref it.Current.Value;
				if (m.MagnetType != MagnetType.Playfield || m.Profile != MagnetForceProfile.Physical ||
					m.IsKinematic || m.CoupleToHinge || m.GrabRadius > 0 || m.Strength <= 0) continue;
				if (!_grid.IsCreated) {
					var asset = UnityEngine.Resources.Load<UnityEngine.TextAsset>("UnifiedIron");
					var data = asset.GetData<double4>();
					if (data.Length != Radial * (1 + Gaps)) throw new InvalidOperationException("Invalid playfield magnet grid.");
					_grid = new NativeArray<double4>(data, Allocator.Persistent);
					_poles = new NativeList<double4>(magnets.Count(), Allocator.Persistent);
				}
				m.UnifiedIron = true;
			}
		}

		public void Dispose()
		{
			if (_poles.IsCreated) _poles.Dispose();
			if (_grid.IsCreated) _grid.Dispose();
		}

		internal static void Advance(ref MagnetState m, double seconds)
		{
			var target = m.IsEnabled ? math.saturate(m.CommandedPower) : 0;
			if (target != m.EffectiveCurrent) {
				var current = target + (m.EffectiveCurrent - target) * math.exp(-seconds / Tau);
				m.EffectiveCurrent = target == 0 && current * Amps < 1e-6 ? 0 : (float)current;
			}
			m.EffectiveStrength = m.Strength * m.EffectiveCurrent;
		}

		internal void Begin(ref PhysicsState state)
		{
			if (!_poles.IsCreated) return;
			_poles.Clear();
			using var it = state.MagnetStates.GetEnumerator();
			while (it.MoveNext()) {
				ref var m = ref it.Current.Value;
				if (m.UnifiedIron && m.EffectiveStrength != 0)
					_poles.Add(new double4((double2)m.Position * Length, m.Height * Length, m.EffectiveStrength / 10.0));
			}
		}

		// MagnetCore::Model::Energy, one current level. The radial grid changes
		// spacing at 30 mm. Height is interpolated in log gap, then linearly
		// continued below 0.1 mm so a resting ball still feels the normal load.
		internal double3 Energy(double x, double gap)
		{
			if (x > _grid[Radial - 1].x || gap > _grid[Gaps - 1].y) return default;
			var h = math.max(MinGap, gap);
			var i = math.min(Radial - 2, x <= 0.030 ? (int)(x / 0.0005) : 60 + (int)((x - 0.030) / 0.001));
			var k = math.min(Gaps - 2, (int)(math.log(h / MinGap) * (49 / math.log(300.0))));
			var ix = _grid[i];
			var ih = _grid[k];
			Shapes((x - ix.x) * ix.z, out var u, out var du);
			Shapes(math.log(h / ih.y) * ih.w, out var v, out var dv);
			var scale = new double4(1, 1 / ix.z, 1 / ih.w, 1 / (ix.z * ih.w));
			var e = double4.zero;
			for (var a = 0; a < 2; a++) {
				for (var b = 0; b < 2; b++) {
					var f = _grid[Radial + (i + a) * Gaps + k + b] * scale;
					var row = f.xy * v[b] + f.zw * v[b + 2];
					var slope = f.xy * dv[b] + f.zw * dv[b + 2];
					var w = new double2(u[a], u[a + 2]);
					var dw = new double2(du[a], du[a + 2]);
					e += new double4(math.dot(w, row), math.dot(dw, row), math.dot(w, slope), math.dot(dw, slope));
				}
			}
			var dh = ih.w / h;
			return new double3(e.x + e.z * dh * (gap - h), (e.y + e.w * dh * (gap - h)) * ix.z, e.z * dh);
		}

		private static void Shapes(double t, out double4 shape, out double4 derivative)
		{
			var s = 1 - t;
			shape = new double4((1 + 2 * t) * s * s, (3 - 2 * t) * t * t, t * s * s, -s * t * t);
			derivative = new double4(-6 * s * t, 6 * s * t, s * (1 - 3 * t), t * (3 * t - 2));
		}

		internal void Limit(in BallState ball, ref float dt)
		{
			var p = (double3)ball.Position * Length;
			var reach = math.length(ball.Velocity) * Length * dt;
			for (var i = 0; i < _poles.Length; i++) {
				var d = p - _poles[i].xyz;
				d.z = math.max(0, d.z - ball.Radius * Length);
				if (math.lengthsq(d) < (0.035 + reach) * (0.035 + reach)) dt = math.min(dt, 0.02f);
			}
		}

		internal void Apply(ref PhysicsState state, ref NativeList<UnifiedBall> bodies, double seconds)
		{
			for (var j = 0; j < bodies.Length; j++) {
				ref var body = ref bodies.GetElementAsRef(j);
				if (body.InvMass == 0) continue;
				ref var ball = ref state.Balls.GetValueByEntryIndex(body.Entry);
				var mid = (double3)ball.Position * Length + body.StartVelocity * (0.5 * seconds);
				var force = double3.zero;
				for (var i = 0; i < _poles.Length; i++) {
					var pole = _poles[i];
					var d = mid - pole.xyz;
					if (d.z <= 0) continue;
					var r = math.length(d.xy);
					var field = Energy(r, d.z - body.Radius);
					force -= pole.w * new double3(r > 0 ? d.xy * (field.y / r) : double2.zero, field.z);
				}
				var mass = (7800 * (4 * math.PI / 3)) * body.Radius * body.Radius * body.Radius * math.max(0.001, ball.Mass);
				body.Acceleration = (ball.ManualControl ? float3.zero : state.Env.Gravity)
					+ (float3)(force / (mass * 100 * Speed));
			}
		}
	}
}
