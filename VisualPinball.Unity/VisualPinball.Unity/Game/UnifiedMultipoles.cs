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
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using VisualPinball.Unity.Collections;

namespace VisualPinball.Unity
{
	// MagnetBalls::Solver, full-field coefficients as (real, imaginary).
	// The table is independent of pose and of the number of moving balls.
	internal unsafe struct UnifiedMultipoles : IDisposable
	{
		private const double R = 25 * 0.5397e-3, Mu = 4e-7 * math.PI_DBL;
		private const int K = 80, Low = 24, Stride = 7 * K, RotationSize = 968;
		private NativeArray<float> _data;
		private NativeArray<double2> _scratch;
		private NativeArray<double> _flat;
		private NativeList<double2> _work, _warm;
		private NativeList<Body> _previous;
		private NativeList<Frame> _pairs;
		private NativeList<double> _rotation;
		private NativeList<int> _order;
		internal NativeList<Body> Balls;
		private int _field, _axis, _bare, _plug, _co, _cz, _cp, _cm, _series, _terms, _sat, _gaps, _size, _ops;

		internal struct Body
		{
			internal int Index, Parent, Id, Last;
			internal double Radius, Face, Scale;
			internal double3 Position, Field, Moment, Force, Lone, Total;
			internal bool Plug;
		}

		private struct Frame
		{
			internal double3x3 Basis;
			internal double Gap, Weight, Saturation;
			internal int Start, Block;
			internal bool Near;
			internal fixed double Powers[19];
			internal fixed double Phases[34];
		}

		internal void Build(bool iron)
		{
			if (!Balls.IsCreated) Balls = new NativeList<Body>(8, Allocator.Persistent);
			if (!iron || _data.IsCreated) return;
			var bytes = UnityEngine.Resources.Load<UnityEngine.TextAsset>("UnifiedPairs").GetData<float>();
			_data = new NativeArray<float>(bytes, Allocator.Persistent);
			_previous = new NativeList<Body>(2, Allocator.Persistent);
			_warm = new NativeList<double2>(2 * Stride, Allocator.Persistent);
			_work = new NativeList<double2>(2 * Stride, Allocator.Persistent);
			_pairs = new NativeList<Frame>(1, Allocator.Persistent);
			_rotation = new NativeList<double>(RotationSize, Allocator.Persistent);
			_order = new NativeList<int>(8, Allocator.Persistent);
			_field = 0;
			_axis = GridEnd(_field, 2);
			_bare = End(_axis) + 11 * (int)_data[_axis];
			_plug = GridEnd(_bare, 20);
			_co = GridEnd(_plug, 20);
			_cz = End(_co);
			_cp = End(_cz);
			_cm = End(_cp);
			_series = End(_cm);
			_terms = End(_series);
			_sat = _terms + 3 * (int)_data[_terms - 1];
			_gaps = _sat + 75;
			_size = (int)_data[End(_gaps)];
			_ops = End(_gaps) + 1;
			if (_ops + (int)_data[_gaps] * _size != _data.Length) throw new InvalidOperationException("Invalid magnetic pair operators.");
			_scratch = new NativeArray<double2>(9 * K, Allocator.Persistent);
			_pairs.ResizeUninitialized(1);
			_rotation.ResizeUninitialized(RotationSize);
			MakeFrame(0, new double3(0.028, 0, 0));
			_flat = new NativeArray<double>(_rotation.AsArray(), Allocator.Persistent);
		}

		public void Dispose()
		{
			if (Balls.IsCreated) Balls.Dispose();
			if (_scratch.IsCreated) _scratch.Dispose();
			if (_flat.IsCreated) _flat.Dispose();
			if (_data.IsCreated) _data.Dispose();
			if (_previous.IsCreated) _previous.Dispose();
			if (_warm.IsCreated) _warm.Dispose();
			if (_work.IsCreated) _work.Dispose();
			if (_pairs.IsCreated) _pairs.Dispose();
			if (_rotation.IsCreated) _rotation.Dispose();
			if (_order.IsCreated) _order.Dispose();
		}

		private int End(int start) => start + 1 + (int)_data[start];
		private int GridEnd(int start, int channels) => End(End(start)) + channels * (int)_data[start] * (int)_data[End(start)];

		private int Cell(int start, double x, bool log, out double t)
		{
			var lo = 0;
			var hi = (int)_data[start] - 1;
			while (hi > lo + 1) {
				var mid = (lo + hi) >> 1;
				if (_data[start + 1 + mid] < x) lo = mid;
				else hi = mid;
			}
			double a = _data[start + 1 + lo], b = _data[start + 1 + hi];
			t = math.saturate(log ? math.log(math.max(x, a) / a) / math.log(b / a) : (x - a) / (b - a));
			return lo;
		}

		private struct Location
		{
			internal int A, B, Channels;
			internal double U, V;
		}

		private bool Locate(int table, double x, double h, int channels, out Location l)
		{
			l = default;
			var y = End(table);
			if (x > _data[y - 1] || h > _data[End(y) - 1]) return false;
			var i = Cell(table, x, false, out l.U);
			var j = Cell(y, h, channels != 2, out l.V);
			l.Channels = channels;
			l.A = End(y) + channels * (i * (int)_data[y] + j);
			l.B = l.A + channels * (int)_data[y];
			return true;
		}

		private double Read(in Location p, int k)
		{
			var a = p.A + k;
			var b = p.B + k;
			return math.lerp(math.lerp((double)_data[a], _data[b], p.U),
				math.lerp((double)_data[a + p.Channels], _data[b + p.Channels], p.U), p.V);
		}

		internal double3 Field(double3 p)
		{
			var r = math.length(p.xy);
			if (p.z <= 0 || !Locate(_field, r, p.z, 2, out var l)) return 0;
			return new double3(math.normalizesafe(p.xy) * Read(in l, 0), Read(in l, 1));
		}

		private static int Index(int n, int m) => n * (n + 1) - 1 + m;
		private static double Beta(int n) => -199.0 * n / (201 * n + 1);
		private static double2 Mul(double2 a, double2 b) => a.x * b + a.y * new double2(-b.y, b.x);
		private static double2 Conj(double2 a) => new double2(a.x, -a.y);
		private static double2 Phase(double a)
		{
			math.sincos(a, out var s, out var c);
			return new double2(c, s);
		}

		private void Drive(double4 pole, double2* work)
		{
			var plug = -1;
			var gap = (double)_data[End(_axis) - 1];
			for (var i = 0; i < Balls.Length; i++) {
				var d = Balls[i].Position - pole.xyz;
				if (d.z > 0 && d.z - R < gap && math.lengthsq(d.xy) < 0.0095 * 0.0095) {
					plug = i;
					gap = d.z - R;
				}
			}
			var row = End(_axis) + 11 * Cell(_axis, gap, true, out var weight);
			double mix = 0;
			if (plug >= 0) {
				ref var b = ref Balls.GetElementAsRef(plug);
				b.Plug = true;
				b.Face = math.lerp((double)_data[row + 1], _data[row + 12], weight);
				mix = math.saturate(math.exp(math.lerp(math.log((double)_data[row]), math.log((double)_data[row + 11]), weight)));
			}
			var drive = stackalloc double2[99];
			for (var i = 0; i < Balls.Length; i++) {
				var d = Balls[i].Position - pole.xyz;
				if (d.z <= 0) continue;
				var r = math.length(d.xy);
				var zonal = i == plug && r < 0.001;
				var order = zonal ? 8 : 4;
				UnsafeUtility.MemClear(drive, 99 * sizeof(double2));
				if (zonal) {
					for (var n = 1; n <= 9; n++)
						drive[Index(n, 0)].x = pole.w * math.lerp((double)_data[row + 1 + n], _data[row + 12 + n], weight);
				} else {
					if (!Locate(_bare, r, d.z - R, 20, out var bare)) continue;
					var filled = default(Location);
					var blend = mix > 0 && Locate(_plug, r, d.z - R, 20, out filled);
					var phi = math.atan2(d.y, d.x);
					var j = 0;
					for (var n = 1; n <= 5; n++) {
						for (var m = 0; m <= n; m++, j++) {
							var v = Read(in bare, j);
							if (blend) v = math.lerp(v, Read(in filled, j), mix);
							var b = pole.w * v * Phase(-m * phi);
							drive[Index(n, m)] = b;
							if (m > 0) drive[Index(n, -m)] = (m % 2 == 0 ? 1 : -1) * Conj(b);
						}
					}
				}
				var dst = work + i * Stride;
				for (var k = 0; k < order * (order + 2); k++) dst[k] += drive[k];
				// Ladder derivative of the solid harmonics in x, y and z.
				for (var n = 2; n <= order + 1; n++) {
					var ratio = (2.0 * n + 1) / (2 * n - 1);
					for (var m = -n; m <= n; m++) {
						var v = drive[Index(n, m)] / R;
						var k = Index(n - 1, m);
						if (math.abs(m) < n) dst[3 * K + k] += math.sqrt(ratio * (n * n - m * m)) * v;
						if (m <= n - 2) {
							var a = 0.5 * math.sqrt(ratio * (n - m) * (n - m - 1)) * v;
							dst[K + k + 1] += a;
							dst[2 * K + k + 1] += new double2(a.y, -a.x);
						}
						if (m >= 2 - n) {
							var a = -0.5 * math.sqrt(ratio * (n + m) * (n + m - 1)) * v;
							dst[K + k - 1] += a;
							dst[2 * K + k - 1] += new double2(-a.y, a.x);
						}
					}
				}
			}
		}

		private static int Pair(int i, int j) => math.max(i, j) * (math.max(i, j) - 1) / 2 + math.min(i, j);

		private void MakeFrame(int index, double3 d, bool fieldOnly = false)
		{
			ref var frame = ref _pairs.GetElementAsRef(index);
			var length = math.max(1e-10, math.length(d));
			var ct = math.clamp(d.z / length, -1, 1);
			var st = math.sqrt(1 - ct * ct);
			var angle = math.atan2(d.y, d.x);
			math.sincos(angle, out var sn, out var cs);
			frame.Basis = new double3x3(cs * ct, -sn, cs * st, sn * ct, cs, sn * st, -st, 0, ct);
			frame.Gap = length - 2 * R;
			frame.Near = !fieldOnly && frame.Gap < 0.012;
			frame.Start = index * RotationSize;
			frame.Saturation = 1;
			if (frame.Near) frame.Block = _ops + _size * Cell(_gaps, frame.Gap, true, out frame.Weight);
			var order = frame.Near ? 8 : 4;
			var c = math.sqrt(0.5 + 0.5 * ct);
			var s = math.sqrt(0.5 - 0.5 * ct);
			var cp = stackalloc double[19];
			var sp = stackalloc double[19];
			fixed (double* pow = frame.Powers, phase = frame.Phases) {
				pow[0] = cp[0] = sp[0] = 1;
				for (var k = 1; k <= 2 * order + 2; k++) {
					cp[k] = cp[k - 1] * c;
					sp[k] = sp[k - 1] * s;
					pow[k] = pow[k - 1] * R / length;
				}
				for (var m = -order; m <= order; m++) ((double2*)phase)[8 + m] = Phase(-m * angle);
			}
			if (ct == 0 && _flat.IsCreated) {
				frame.Start = -1;
				return;
			}
			var count = frame.Near ? RotationSize : 164;
			for (var k = 0; k < count; k++) {
				var end = (int)_data[_series + k + 2];
				double sum = 0;
				for (var j = (int)_data[_series + k + 1]; j < end; j++) {
					var t = _terms + 3 * j;
					sum += _data[t] * cp[(int)_data[t + 1]] * sp[(int)_data[t + 2]];
				}
				_rotation[frame.Start + k] = sum;
			}
		}

		private void Rotate(ref Frame f, int order, double2* src, double2* dst, bool back)
		{
			var temp = stackalloc double2[17];
			var matrix = f.Start < 0 ? (double*)_flat.GetUnsafeReadOnlyPtr() : (double*)_rotation.GetUnsafeReadOnlyPtr() + f.Start;
			fixed (double* ph = f.Phases) {
				for (var n = 1; n <= order; n++) {
					var w = 2 * n + 1;
					var first = n * n - 1;
					var phases = (double2*)ph + 8 - n;
					for (var j = 0; j < w; j++)
						temp[j] = back ? src[first + j] : Mul(Conj(phases[j]), src[first + j]);
					for (var i = 0; i < w; i++) {
						double2 acc = 0;
						for (var j = 0; j < w; j++) acc += matrix[back ? i * w + j : j * w + i] * temp[j];
						dst[first + i] = back ? Mul(phases[i], acc) : acc;
					}
					matrix += w * w;
				}
			}
		}

		private void Translate(int i, int j, int order, double2* src, double2* sum)
		{
			ref var f = ref _pairs.GetElementAsRef(Pair(i, j));
			var local = (double2*)_scratch.GetUnsafePtr() + 5 * K;
			var result = local + K;
			Rotate(ref f, order, src, local, false);
			fixed (double* powers = f.Powers) {
				for (var n = 1; n <= order; n++) {
					for (var m = -n; m <= n; m++) {
						var row = Index(n, m);
						double2 v = 0;
						for (var l = math.max(1, math.abs(m)); l <= order; l++) {
							var sign = i > j && ((n + l) & 1) != 0 ? -1 : 1;
							var col = Index(l, m);
							v += local[col] * (sign * powers[n + l + 1] * _data[_co + 1 + K * row + col]);
						}
						result[row] = v;
					}
				}
			}
			Rotate(ref f, order, result, local, true);
			for (var k = 0; k < order * (order + 2); k++) sum[k] += local[k];
		}

		private double3 FarForce(ref Frame f, double2* a, double2* b)
		{
			var x = stackalloc double2[Low];
			var y = stackalloc double2[Low];
			Rotate(ref f, 4, a, x, false);
			Rotate(ref f, 4, b, y, false);
			double3 v = 0;
			fixed (double* powers = f.Powers) {
				for (var n = 1; n <= 4; n++) {
					for (var m = -n; m <= n; m++) {
						var row = Index(n, m);
						for (var u = -1; u <= 1; u++) {
							var start = (u == 0 ? _cz : u < 0 ? _cp : _cm) + 1 + K * row;
							for (var l = math.max(1, math.abs(m + u)); l <= 4; l++) {
								var col = Index(l, m + u);
								var t = Mul(Conj(x[row]), y[col]) * ((2 * n + 1) * powers[n + l + 2] * _data[start + col]);
								if (u == 0) v.z += t.x;
								else { v.x += 0.5 * t.x; v.y -= 0.5 * u * t.y; }
							}
						}
					}
				}
			}
			return -Mu * math.mul(f.Basis, v);
		}

		private static double3 External(double2* b, double2* a)
		{
			double3 force = 0;
			for (var n = 1; n <= 8; n++) {
				for (var k = n * n - 1; k < n * (n + 2); k++) {
					var x = a[k] * (2 * n + 1);
					force += new double3(math.dot(b[K + k], x), math.dot(b[2 * K + k], x), math.dot(b[3 * K + k], x));
				}
			}
			return -Mu * R * force;
		}

		private double Factor(int row, double field)
		{
			var i = row + 1;
			while (i < row + 11 && field > _data[i + 2]) i += 2;
			var t = math.log(math.max(1e-6, field) / _data[i]) / math.log((double)_data[i + 2] / _data[i]);
			return math.clamp(math.lerp((double)_data[i + 1], _data[i + 3], t), 0.02, 1);
		}

		private double Saturation(double gap, double field)
		{
			if (gap >= 0.003) return 1;
			gap = math.max(0.0001, gap);
			var row = _sat;
			while (row < _sat + 60 && _data[row + 15] < gap) row += 15;
			var last = row == _sat + 60;
			var end = last ? 0.003 : _data[row + 15];
			var f = math.log(gap / _data[row]) / math.log(end / _data[row]);
			return math.lerp(Factor(row, field), last ? 1 : Factor(row + 15, field), f);
		}

		private static int Width(int m) => 2 * (9 - math.max(math.abs(m), 1));
		private static int Row(int m, int k)
		{
			var first = math.max(math.abs(m), 1);
			var w = 9 - first;
			return k < w ? Index(first + k, m) : K + Index(first + k - w, m);
		}

		// Apply the tabulated response and its three force forms in the
		// pair's axial frame. Blocks are stored consecutively for each m.
		private double3 Correct(ref Frame f, double2* x, double2* result, bool final)
		{
			var low = (float*)_data.GetUnsafeReadOnlyPtr() + f.Block;
			var high = low + _size;
			var w = f.Weight;
			// The four operators reuse the same rows. Gather them once in
			// azimuthal order so the inner product reads consecutive values.
			var packed = (double2*)_scratch.GetUnsafePtr() + 7 * K;
			var offsets = stackalloc int[19];
			offsets[0] = 0;
			var used = 0;
			for (var m = -8; m <= 8; m++) {
				offsets[m + 9] = used;
				for (var k = 0; k < Width(m); k++) packed[used++] = x[Row(m, k)];
			}
			offsets[18] = used;
			double3 force = 0;
			// A real field has b(n,-m) = (-1)^m conjugate(b(n,m)).
			// The two transverse forms swap under conjugation, so each
			// positive m contributes twice to the real force.
			for (var m = -8; m < 0; m++) {
				var skip = Width(m) * (2 * Width(m) + Width(m - 1) + Width(m + 1));
				low += skip;
				high += skip;
			}
			for (var m = 0; m <= 8; m++) {
				var count = Width(m);
				for (var block = 0; block < 4; block++) {
					var u = block < 2 ? 0 : block == 2 ? -1 : 1;
					var width = Width(m + u);
					if (!final && block > 0) {
						low += count * width;
						high += count * width;
						continue;
					}
					double2 sum = 0;
					var input = packed + offsets[m + u + 9];
					for (var r = 0; r < count; r++) {
						double2 row = 0;
						for (var col = 0; col < width; col++)
							row += math.lerp((double)*low++, *high++, w) * input[col];
						if (block == 0) {
							result[Row(m, r)] = row;
							if (m > 0) result[Row(-m, r)] = (m % 2 == 0 ? 1 : -1) * Conj(row);
						} else sum += Mul(Conj(packed[offsets[m + 9] + r]), row);
					}
					if (m != 0) sum *= 2;
					if (block == 1) force.z += sum.x;
					if (block >= 2) { force.x += 0.5 * sum.x; force.y -= 0.5 * u * sum.y; }
				}
			}
			if (final) {
				double key = 0;
				for (var r = 0; r < 16; r++) key += math.lerp((double)low[r], high[r], w) * x[Row(0, r)].x;
				f.Saturation = Saturation(f.Gap, Mu * math.abs(key));
			}
			return -Mu * math.mul(f.Basis, force);
		}

		internal void Reset()
		{
			if (_previous.IsCreated) _previous.Clear();
		}

		// A nearby ball may be just outside the bare-field gate, yet in
		// range of the previously magnetised stack. Omit its own field.
		internal double3 PreviousField(double3 p, int id)
		{
			if (!_previous.IsCreated || _previous.Length == 0) return 0;
			var acc = stackalloc double2[Low];
			UnsafeUtility.MemClear(acc, Low * sizeof(double2));
			for (var j = 0; j < _previous.Length; j++) {
				var d = p - _previous[j].Position;
				if (_previous[j].Id == id || math.length(d) < 1.998 * R) continue;
				MakeFrame(0, d, true);
				Translate(0, 1, 4, _warm.GetUnsafePtr() + j * Stride + 5 * K, acc);
			}
			return Mu * math.sqrt(3 / (4 * math.PI_DBL)) / R * new double3(
				(acc[2].x - acc[0].x) / math.sqrt(2.0), -(acc[2].y + acc[0].y) / math.sqrt(2.0), -acc[1].x);
		}

		private bool Seed(double2* data, in NativeList<double4> poles)
		{
			var cold = false;
			for (var i = 0; i < Balls.Length; i++) {
				ref var b = ref Balls.GetElementAsRef(i);
				b.Last = -1;
				for (var j = 0; j < _previous.Length; j++) {
					if (_previous[j].Id != b.Id) continue;
					b.Last = j;
					break;
				}
				cold |= b.Last < 0;
			}
			for (var i = 0; i < Balls.Length; i++) {
				var last = Balls[i].Last;
				if (last < 0) continue;
				double2 turn = 0;
				if (poles.Length == 1) {
					for (var j = 0; j < Balls.Length; j++) {
						var k = Balls[j].Last;
						if (k < 0 || j != i && !_pairs[Pair(i, j)].Near) continue;
						turn += Mul(_previous[k].Position.xy - poles[0].xy, Conj(Balls[j].Position.xy - poles[0].xy));
					}
				}
				var angle = math.atan2(turn.y, turn.x);
				var start = data + Stride * i;
				var old = _warm.GetUnsafePtr() + Stride * last;
				for (var m = -8; m <= 8; m++) {
					var phase = Phase(m * angle);
					for (var n = math.max(1, math.abs(m)); n <= 8; n++) {
						var k = Index(n, m);
						if (k < Low) start[4 * K + k] = Mul(old[4 * K + k], phase);
						start[5 * K + k] = Mul(old[5 * K + k], phase);
					}
				}
			}
			return cold;
		}

		// Per-ball storage: drive, three derivatives, global solution,
		// corrected solution, and next solution.
		internal void Solve(in NativeList<double4> poles)
		{
			var count = Balls.Length;
			if (count < 2) return;
			_work.ResizeUninitialized(count * Stride);
			var data = _work.GetUnsafePtr();
			UnsafeUtility.MemClear(data, _work.Length * sizeof(double2));
			_pairs.ResizeUninitialized(count * (count - 1) / 2);
			_rotation.ResizeUninitialized(_pairs.Length * RotationSize);
			var near = false;
			for (var j = 0; j < count; j++) {
				ref var body = ref Balls.GetElementAsRef(j);
				body.Face = 1;
				body.Plug = false;
				body.Parent = -2;
				body.Force = 0;
				for (var i = 0; i < j; i++) {
					var idx = Pair(i, j);
					MakeFrame(idx, Balls[i].Position - body.Position);
					near |= _pairs[idx].Near;
				}
			}
			for (var i = 0; i < poles.Length; i++) Drive(poles[i], data);
			for (var i = 0; i < count; i++) {
				var src = data + Stride * i;
				for (var n = 1; n <= 8; n++)
					for (var k = n * n - 1; k < n * (n + 2); k++) src[4 * K + k] = Beta(n) * src[k];
				Balls.GetElementAsRef(i).Lone = External(src, src + 4 * K);
			}
			var cold = Seed(data, in poles);
			var tmp = stackalloc double2[K];
			for (var pass = 0; pass < 3; pass++) {
				double magnitude = 0, delta = 0;
				for (var i = 0; i < count; i++) {
					var src = data + Stride * i;
					UnsafeUtility.MemCpy(tmp, src, Low * sizeof(double2));
					for (var j = 0; j < count; j++)
						if (j != i) Translate(i, j, 4, data + Stride * j + 4 * K, tmp);
					double size = 0, diff = 0;
					for (var n = 1; n <= 4; n++) {
						for (var k = n * n - 1; k < n * (n + 2); k++) {
							var next = Beta(n) * tmp[k];
							size += (2 * n + 1) * math.lengthsq(next);
							diff += (2 * n + 1) * math.lengthsq(next - src[4 * K + k]);
							src[4 * K + k] = next;
						}
					}
					magnitude = math.max(magnitude, size);
					delta = math.max(delta, diff);
				}
				if (!cold && Mu * math.sqrt(magnitude * delta) <= 0.0005) break;
			}
			for (var i = 0; i < count; i++) {
				var src = data + Stride * i;
				if (!near || Balls[i].Last < 0) UnsafeUtility.MemCpy(src + 5 * K, src + 4 * K, K * sizeof(double2));
			}
			if (near) {
				// For a single pair the sum with the other member removed
				// contains only the drive. Both passes are then identical.
				if (count > 2) Feedback(data, false);
				Feedback(data, true);
			}
			for (var i = 0; i < count; i++) {
				var src = data + Stride * i;
				Balls.GetElementAsRef(i).Force += External(src, src + 5 * K);
				for (var j = i + 1; j < count; j++) {
					ref var frame = ref _pairs.GetElementAsRef(Pair(i, j));
					if (frame.Near) continue;
					var force = FarForce(ref frame, src + 5 * K, data + Stride * j + 5 * K);
					Balls.GetElementAsRef(i).Force += force;
					Balls.GetElementAsRef(j).Force -= force;
				}
			}
			ScaleTree();
			_previous.Clear();
			_previous.AddRange(Balls.GetUnsafeReadOnlyPtr(), count);
			var swap = _work;
			_work = _warm;
			_warm = swap;
		}

		private void Feedback(double2* data, bool final)
		{
			var x = (double2*)_scratch.GetUnsafePtr();
			var y = x + 2 * K;
			var tmp = y + 2 * K;
			for (var i = 0; i < Balls.Length; i++) {
				var src = data + Stride * i;
				UnsafeUtility.MemCpy(src + 6 * K, src + 4 * K, K * sizeof(double2));
			}
			for (var i = 0; i < Balls.Length; i++) {
				for (var j = i + 1; j < Balls.Length; j++) {
					ref var frame = ref _pairs.GetElementAsRef(Pair(i, j));
					if (!frame.Near) continue;
					for (var side = 0; side < 2; side++) {
						var slot = side == 0 ? j : i;
						UnsafeUtility.MemCpy(tmp, data + Stride * slot, K * sizeof(double2));
						for (var k = 0; k < Balls.Length; k++) {
							if (k == i || k == j) continue;
							var order = _pairs[Pair(slot, k)].Near ? 8 : 4;
							Translate(slot, k, order, data + Stride * k + 5 * K, tmp);
						}
						Rotate(ref frame, 8, tmp, x + side * K, false);
					}
					var force = Correct(ref frame, x, y, final);
					if (final) {
						Balls.GetElementAsRef(i).Force += force;
						Balls.GetElementAsRef(j).Force -= force;
					}
					for (var side = 0; side < 2; side++) {
						Rotate(ref frame, 8, y + side * K, tmp, true);
						var dst = data + (side == 0 ? j : i) * Stride + 6 * K;
						for (var k = 0; k < K; k++) dst[k] += tmp[k];
					}
				}
			}
			for (var i = 0; i < Balls.Length; i++) {
				var src = data + Stride * i;
				UnsafeUtility.MemCpy(src + 5 * K, src + 6 * K, K * sizeof(double2));
			}
		}

		private void ScaleTree()
		{
			_order.Clear();
			while (_order.Length < Balls.Length) {
				var root = -1;
				for (var j = 0; j < Balls.Length; j++) {
					var b = Balls[j];
					if (b.Parent != -2) continue;
					if (root < 0 || b.Plug && !Balls[root].Plug || b.Plug == Balls[root].Plug
						&& math.lengthsq(b.Lone) > math.lengthsq(Balls[root].Lone)) root = j;
				}
				var first = _order.Length;
				Balls.GetElementAsRef(root).Parent = -1;
				Balls.GetElementAsRef(root).Scale = Balls[root].Face;
				_order.Add(root);
				for (var k = first; k < _order.Length; k++) {
					var i = _order[k];
					for (var j = 0; j < Balls.Length; j++) {
						ref var b = ref Balls.GetElementAsRef(j);
						if (b.Parent != -2) continue;
						ref var frame = ref _pairs.GetElementAsRef(Pair(i, j));
						if (!frame.Near) continue;
						b.Scale = frame.Saturation;
						b.Parent = i;
						_order.Add(j);
					}
				}
			}
			for (var k = Balls.Length - 1; k >= 0; k--) {
				ref var b = ref Balls.GetElementAsRef(_order[k]);
				b.Total = b.Scale * b.Force;
				if (b.Parent >= 0) Balls.GetElementAsRef(b.Parent).Force += b.Force;
			}
			for (var k = 0; k < Balls.Length; k++) {
				ref var b = ref Balls.GetElementAsRef(_order[k]);
				b.Force = b.Total - b.Face * b.Lone;
				if (b.Parent >= 0) Balls.GetElementAsRef(b.Parent).Force -= b.Total;
			}
		}
	}
}
