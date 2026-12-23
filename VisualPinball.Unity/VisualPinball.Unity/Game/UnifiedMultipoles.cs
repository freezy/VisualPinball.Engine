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
		private const int K = 80, Low = 24, Stride = 7 * K, HalfRotation = 488, RotationSize = 2 * HalfRotation, NegativeSkip = 3232;
		private NativeArray<float> _data;
		private NativeArray<double2> _scratch;
		private NativeArray<double> _flat;
		private NativeArray<double> _coPack4, _coPack8, _farPack;
		private NativeArray<int> _seriesEnd;
		private NativeArray<SeriesTerm> _termList;
		private NativeList<double2> _work, _warm, _farBase, _nearTrans;
		private NativeList<int> _nearDeg, _nearHead, _nearEdgeNext, _nearEdgeTo;
		private NativeList<Body> _previous;
		private NativeList<Frame> _pairs;
		private NativeList<double> _rotation;
		private NativeList<int> _order;
		internal NativeList<Body> Balls;
		private int _field, _axis, _bare, _plug, _co, _cz, _cp, _cm, _series, _terms, _sat, _gaps, _size, _ops;

		private struct SeriesTerm
		{
			internal float Coeff;
			internal byte A, B;
		}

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
			// Validate the bake size before reading any of its embedded offsets.
			_data = UnifiedIron.LoadGrid<float>("UnifiedPairs", 609754);
			_previous = new NativeList<Body>(2, Allocator.Persistent);
			_warm = new NativeList<double2>(2 * Stride, Allocator.Persistent);
			_work = new NativeList<double2>(2 * Stride, Allocator.Persistent);
			_farBase = new NativeList<double2>(8 * K, Allocator.Persistent);
			_nearTrans = new NativeList<double2>(16 * K, Allocator.Persistent);
			_nearDeg = new NativeList<int>(8, Allocator.Persistent);
			_nearHead = new NativeList<int>(8, Allocator.Persistent);
			_nearEdgeNext = new NativeList<int>(16, Allocator.Persistent);
			_nearEdgeTo = new NativeList<int>(16, Allocator.Persistent);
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
			// Pack sparse 80x80 translation & far-force operators (m >= 0 real-field half) into contiguous L1-resident tables.
			_coPack4 = new NativeArray<double>(46, Allocator.Persistent);
			var p4 = 0;
			for (var n = 1; n <= 4; n++) {
				for (var m = 0; m <= n; m++) {
					var row = Index(n, m);
					for (var l = math.max(1, m); l <= 4; l++)
						_coPack4[p4++] = _data[_co + 1 + K * row + Index(l, m)];
				}
			}
			_coPack8 = new NativeArray<double>(268, Allocator.Persistent);
			var p8 = 0;
			for (var n = 1; n <= 8; n++) {
				for (var m = 0; m <= n; m++) {
					var row = Index(n, m);
					for (var l = math.max(1, m); l <= 8; l++)
						_coPack8[p8++] = _data[_co + 1 + K * row + Index(l, m)];
				}
			}
			_farPack = new NativeArray<double>(118, Allocator.Persistent);
			var pf = 0;
			for (var n = 1; n <= 4; n++) {
				var scale = 2 * n + 1;
				for (var m = 0; m <= n; m++) {
					var row = Index(n, m);
					for (var u = -1; u <= 1; u++) {
						if (m == 0 && u == -1) continue;
						var start = (u == 0 ? _cz : u < 0 ? _cp : _cm) + 1 + K * row;
						// For u==0: m==0 has weight 1, m>0 doubles via conjugate symmetry.
						// For u!=0: doubling via conjugate symmetry cancels the 0.5 transverse factor (net 1.0).
						var mult = u == 0 ? (m == 0 ? 1.0 : 2.0) : 1.0;
						for (var l = math.max(1, math.abs(m + u)); l <= 4; l++)
							_farPack[pf++] = mult * scale * (double)_data[start + Index(l, m + u)];
					}
				}
			}
			var seriesLen = (int)_data[_series];
			_seriesEnd = new NativeArray<int>(seriesLen, Allocator.Persistent);
			for (var k = 0; k < seriesLen; k++) _seriesEnd[k] = (int)_data[_series + 1 + k];
			var termCount = (int)_data[_terms - 1];
			_termList = new NativeArray<SeriesTerm>(termCount, Allocator.Persistent);
			for (var j = 0; j < termCount; j++) {
				var t = _terms + 3 * j;
				_termList[j] = new SeriesTerm { Coeff = _data[t], A = (byte)(int)_data[t + 1], B = (byte)(int)_data[t + 2] };
			}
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
			if (_coPack4.IsCreated) _coPack4.Dispose();
			if (_coPack8.IsCreated) _coPack8.Dispose();
			if (_farPack.IsCreated) _farPack.Dispose();
			if (_seriesEnd.IsCreated) _seriesEnd.Dispose();
			if (_termList.IsCreated) _termList.Dispose();
			if (_data.IsCreated) _data.Dispose();
			if (_previous.IsCreated) _previous.Dispose();
			if (_warm.IsCreated) _warm.Dispose();
			if (_work.IsCreated) _work.Dispose();
			if (_farBase.IsCreated) _farBase.Dispose();
			if (_nearTrans.IsCreated) _nearTrans.Dispose();
			if (_nearDeg.IsCreated) _nearDeg.Dispose();
			if (_nearHead.IsCreated) _nearHead.Dispose();
			if (_nearEdgeNext.IsCreated) _nearEdgeNext.Dispose();
			if (_nearEdgeTo.IsCreated) _nearEdgeTo.Dispose();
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
			internal double W00, W10, W01, W11;
		}

		private bool Locate(int table, double x, double h, int channels, out Location l)
		{
			l = default;
			var y = End(table);
			if (x > _data[y - 1] || h > _data[End(y) - 1]) return false;
			var i = Cell(table, x, false, out var u);
			var j = Cell(y, h, channels != 2, out var v);
			l.Channels = channels;
			l.A = End(y) + channels * (i * (int)_data[y] + j);
			l.B = l.A + channels * (int)_data[y];
			var u0 = 1 - u;
			var v0 = 1 - v;
			l.W00 = u0 * v0;
			l.W10 = u * v0;
			l.W01 = u0 * v;
			l.W11 = u * v;
			return true;
		}

		private double Read(in Location p, int k)
		{
			var a = p.A + k;
			var b = p.B + k;
			return p.W00 * _data[a] + p.W10 * _data[b] + p.W01 * _data[a + p.Channels] + p.W11 * _data[b + p.Channels];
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
					math.sincos(phi, out var sp, out var cp);
					var step = new double2(cp, -sp);
					var phases = stackalloc double2[6];
					phases[0] = new double2(1, 0);
					for (var m = 1; m <= 5; m++) phases[m] = Mul(phases[m - 1], step);
					var j = 0;
					for (var n = 1; n <= 5; n++) {
						for (var m = 0; m <= n; m++, j++) {
							var v = Read(in bare, j);
							if (blend) v = math.lerp(v, Read(in filled, j), mix);
							var b = pole.w * v * phases[m];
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
				var ph = (double2*)phase;
				var step = new double2(cs, -sn);
				ph[8] = new double2(1, 0);
				for (var m = 1; m <= order; m++) {
					var pm = Mul(ph[8 + m - 1], step);
					ph[8 + m] = pm;
					ph[8 - m] = Conj(pm);
				}
			}
			if (ct == 0 && _flat.IsCreated) {
				frame.Start = -1;
				return;
			}
			var raw = stackalloc double[289];
			var seriesEnd = (int*)_seriesEnd.GetUnsafeReadOnlyPtr();
			var terms = (SeriesTerm*)_termList.GetUnsafeReadOnlyPtr();
			var fwdPtr = (double*)_rotation.GetUnsafePtr() + frame.Start;
			var backPtr = fwdPtr + HalfRotation;
			var sIdx = 0;
			for (var n = 1; n <= order; n++) {
				var w = 2 * n + 1;
				var ww = w * w;
				for (var k = 0; k < ww; k++, sIdx++) {
					var end = seriesEnd[sIdx + 1];
					double sum = 0;
					for (var j = seriesEnd[sIdx]; j < end; j++) {
						var term = terms[j];
						sum += term.Coeff * cp[term.A] * sp[term.B];
					}
					raw[k] = sum;
				}
				for (var im = 0; im <= n; im++) {
					var col = n + im;
					*fwdPtr++ = raw[n * w + col];
					for (var k = 1; k <= n; k++) {
						var sgn = (k & 1) == 0 ? 1.0 : -1.0;
						*fwdPtr++ = raw[(n + k) * w + col] + sgn * raw[(n - k) * w + col];
					}
				}
				for (var im = 1; im <= n; im++) {
					var col = n + im;
					for (var k = 1; k <= n; k++) {
						var sgn = (k & 1) == 0 ? 1.0 : -1.0;
						*fwdPtr++ = raw[(n + k) * w + col] - sgn * raw[(n - k) * w + col];
					}
				}
				for (var im = 0; im <= n; im++) {
					var row = (n + im) * w;
					*backPtr++ = raw[row + n];
					for (var k = 1; k <= n; k++) {
						var sgn = (k & 1) == 0 ? 1.0 : -1.0;
						*backPtr++ = raw[row + n + k] + sgn * raw[row + n - k];
					}
				}
				for (var im = 1; im <= n; im++) {
					var row = (n + im) * w;
					for (var k = 1; k <= n; k++) {
						var sgn = (k & 1) == 0 ? 1.0 : -1.0;
						*backPtr++ = raw[row + n + k] - sgn * raw[row + n - k];
					}
				}
			}
		}

		// Real-field forward rotation: writes m = 0..n (all callers use conjugate symmetry and only read m >= 0).
		private void RotateForward(ref Frame f, int order, double2* src, double2* dst)
		{
			var re = stackalloc double[9];
			var im = stackalloc double[9];
			var mat = f.Start < 0 ? (double*)_flat.GetUnsafeReadOnlyPtr() : (double*)_rotation.GetUnsafeReadOnlyPtr() + f.Start;
			fixed (double* ph = f.Phases) {
				var phases = (double2*)ph + 8;
				for (var n = 1; n <= order; n++) {
					var mid = n * (n + 1) - 1;
					var s = src + mid;
					re[0] = s[0].x;
					for (var k = 1; k <= n; k++) {
						var t = Mul(Conj(phases[k]), s[k]);
						re[k] = t.x;
						im[k] = t.y;
					}
					var d = dst + mid;
					for (var m = 0; m <= n; m++) {
						double acc = 0;
						for (var k = 0; k <= n; k++) acc += (*mat++) * re[k];
						d[m] = new double2(acc, 0);
					}
					for (var m = 1; m <= n; m++) {
						double acc = 0;
						for (var k = 1; k <= n; k++) acc += (*mat++) * im[k];
						d[m].y = acc;
					}
				}
			}
		}

		// Real-field inverse rotation: reads m = 0..n and reconstructs full m = -n..n via conjugate symmetry.
		private void RotateBack(ref Frame f, int order, double2* src, double2* dst)
		{
			var re = stackalloc double[9];
			var im = stackalloc double[9];
			var outRe = stackalloc double[9];
			var mat = (f.Start < 0 ? (double*)_flat.GetUnsafeReadOnlyPtr() : (double*)_rotation.GetUnsafeReadOnlyPtr() + f.Start) + HalfRotation;
			fixed (double* ph = f.Phases) {
				var phases = (double2*)ph + 8;
				for (var n = 1; n <= order; n++) {
					var mid = n * (n + 1) - 1;
					var s = src + mid;
					re[0] = s[0].x;
					for (var k = 1; k <= n; k++) {
						re[k] = s[k].x;
						im[k] = s[k].y;
					}
					for (var m = 0; m <= n; m++) {
						double acc = 0;
						for (var k = 0; k <= n; k++) acc += (*mat++) * re[k];
						outRe[m] = acc;
					}
					var d = dst + mid;
					d[0] = new double2(outRe[0], 0);
					for (var m = 1; m <= n; m++) {
						double acc = 0;
						for (var k = 1; k <= n; k++) acc += (*mat++) * im[k];
						var v = Mul(phases[m], new double2(outRe[m], acc));
						d[m] = v;
						d[-m] = (m & 1) == 0 ? Conj(v) : -Conj(v);
					}
				}
			}
		}

		private void Translate(int i, int j, int order, double2* src, double2* sum)
		{
			ref var f = ref _pairs.GetElementAsRef(Pair(i, j));
			var local = (double2*)_scratch.GetUnsafePtr() + 5 * K;
			var result = local + K;
			RotateForward(ref f, order, src, local);
			var flip = i > j;
			var co = (double*)(order == 4 ? _coPack4.GetUnsafeReadOnlyPtr() : _coPack8.GetUnsafeReadOnlyPtr());
			var p = stackalloc double[9];
			fixed (double* powers = f.Powers) {
				for (var n = 1; n <= order; n++) {
					for (var l = 1; l <= order; l++)
						p[l] = flip && ((n + l) & 1) != 0 ? -powers[n + l + 1] : powers[n + l + 1];
					// m = 0 is purely real.
					double v0 = 0;
					for (var l = 1; l <= order; l++)
						v0 += local[Index(l, 0)].x * (p[l] * (*co++));
					result[Index(n, 0)] = new double2(v0, 0);
					for (var m = 1; m <= n; m++) {
						double2 v = 0;
						for (var l = m; l <= order; l++)
							v += local[Index(l, m)] * (p[l] * (*co++));
						result[Index(n, m)] = v;
					}
				}
			}
			RotateBack(ref f, order, result, local);
			for (var k = 0; k < order * (order + 2); k++) sum[k] += local[k];
		}

		private double3 FarForce(ref Frame f, double2* a, double2* b)
		{
			var x = stackalloc double2[Low];
			var y = stackalloc double2[Low];
			RotateForward(ref f, 4, a, x);
			RotateForward(ref f, 4, b, y);
			double3 v = 0;
			var far = (double*)_farPack.GetUnsafeReadOnlyPtr();
			fixed (double* powers = f.Powers) {
				for (var n = 1; n <= 4; n++) {
					// m = 0: u = 0 (real) and u = +1 (already doubled to include u = -1 via cp(0) == -cm(0)).
					var x0 = x[Index(n, 0)].x;
					for (var l = 1; l <= 4; l++)
						v.z += x0 * y[Index(l, 0)].x * (powers[n + l + 2] * (*far++));
					for (var l = 1; l <= 4; l++) {
						var t = x0 * y[Index(l, 1)] * (powers[n + l + 2] * (*far++));
						v.x += t.x;
						v.y -= t.y;
					}
					for (var m = 1; m <= n; m++) {
						var xr = Conj(x[Index(n, m)]);
						for (var u = -1; u <= 1; u++) {
							for (var l = math.max(1, m + u); l <= 4; l++) {
								var t = Mul(xr, y[Index(l, m + u)]) * (powers[n + l + 2] * (*far++));
								if (u == 0) v.z += t.x;
								else { v.x += t.x; v.y -= u * t.y; }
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
			var low = (float*)_data.GetUnsafeReadOnlyPtr() + f.Block + NegativeSkip;
			var high = low + _size;
			var w = f.Weight;
			// Only m in [0, 8] are read: m = 0 block 2 equals -block 3 and x(-1) = -Conj(x(+1)),
			// so block 2 is conjugate to block 3 and skipped. Result only writes m >= 0 for RotateBack.
			var packed = (double2*)_scratch.GetUnsafePtr() + 7 * K;
			var offsets = stackalloc int[10];
			var used = 0;
			for (var m = 0; m <= 8; m++) {
				offsets[m] = used;
				var countM = Width(m);
				for (var k = 0; k < countM; k++) packed[used++] = x[Row(m, k)];
			}
			offsets[9] = used;
			double3 force = 0;
			// m = 0: purely real input/output for blocks 0 and 1; block 2 skipped and doubled on block 3.
			{
				var x0 = packed;
				for (var r = 0; r < 16; r++) {
					double rowLow = 0, rowHigh = 0;
					for (var col = 0; col < 16; col++) {
						var v = x0[col].x;
						rowLow += (double)low[col] * v;
						rowHigh += (double)high[col] * v;
					}
					low += 16;
					high += 16;
					var idx = r < 8 ? Index(1 + r, 0) : K + Index(1 + r - 8, 0);
					result[idx] = new double2(math.lerp(rowLow, rowHigh, w), 0);
				}
				if (!final) {
					low += 3 * 256;
					high += 3 * 256;
				} else {
					double sum1 = 0;
					for (var r = 0; r < 16; r++) {
						double rowLow = 0, rowHigh = 0;
						for (var col = 0; col < 16; col++) {
							var v = x0[col].x;
							rowLow += (double)low[col] * v;
							rowHigh += (double)high[col] * v;
						}
						low += 16;
						high += 16;
						sum1 += x0[r].x * math.lerp(rowLow, rowHigh, w);
					}
					force.z += sum1;
					// Skip block 2 (u = -1); exact conjugate of block 3 (B2 == -B3).
					low += 256;
					high += 256;
					var x1 = packed + offsets[1];
					double2 sum3 = 0;
					for (var r = 0; r < 16; r++) {
						double2 rowLow = 0, rowHigh = 0;
						for (var col = 0; col < 16; col++) {
							var inp = x1[col];
							rowLow += (double)low[col] * inp;
							rowHigh += (double)high[col] * inp;
						}
						low += 16;
						high += 16;
						sum3 += x0[r].x * math.lerp(rowLow, rowHigh, w);
					}
					force.x += sum3.x;
					force.y -= sum3.y;
				}
			}
			// A real field has b(n,-m) = (-1)^m conjugate(b(n,m)).
			// The two transverse forms swap under conjugation, so each
			// positive m contributes twice to the real force.
			for (var m = 1; m <= 8; m++) {
				var count = Width(m);
				var half = 9 - m;
				var self = packed + offsets[m];
				for (var block = 0; block < 4; block++) {
					var u = block < 2 ? 0 : block == 2 ? -1 : 1;
					var width = Width(m + u);
					if (!final && block > 0) {
						low += count * width;
						high += count * width;
						continue;
					}
					double2 sum = 0;
					var input = packed + offsets[m + u];
					for (var r = 0; r < count; r++) {
						double2 rowLow = 0, rowHigh = 0;
						for (var col = 0; col < width; col++) {
							var inp = input[col];
							rowLow += (double)low[col] * inp;
							rowHigh += (double)high[col] * inp;
						}
						low += width;
						high += width;
						var row = math.lerp(rowLow, rowHigh, w);
						if (block == 0) {
							var idx = r < half ? Index(m + r, m) : K + Index(m + r - half, m);
							result[idx] = row;
						} else sum += Mul(Conj(self[r]), row);
					}
					if (block == 1) force.z += 2 * sum.x;
					if (block >= 2) { force.x += sum.x; force.y -= u * sum.y; }
				}
			}
			if (final) {
				double keyLow = 0, keyHigh = 0;
				for (var r = 0; r < 16; r++) {
					var xr = packed[r].x;
					keyLow += (double)low[r] * xr;
					keyHigh += (double)high[r] * xr;
				}
				f.Saturation = Saturation(f.Gap, Mu * math.abs(math.lerp(keyLow, keyHigh, w)));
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
				if (angle == 0) {
					UnsafeUtility.MemCpy(start + 4 * K, old + 4 * K, Low * sizeof(double2));
					UnsafeUtility.MemCpy(start + 5 * K, old + 5 * K, K * sizeof(double2));
				} else {
					math.sincos(angle, out var sa, out var ca);
					var step = new double2(ca, sa);
					var phases = stackalloc double2[17];
					phases[8] = new double2(1, 0);
					for (var m = 1; m <= 8; m++) {
						var pm = Mul(phases[8 + m - 1], step);
						phases[8 + m] = pm;
						phases[8 - m] = Conj(pm);
					}
					for (var m = -8; m <= 8; m++) {
						var phase = phases[8 + m];
						for (var n = math.max(1, math.abs(m)); n <= 8; n++) {
							var k = Index(n, m);
							if (k < Low) start[4 * K + k] = Mul(old[4 * K + k], phase);
							start[5 * K + k] = Mul(old[5 * K + k], phase);
						}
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
			var count = Balls.Length;
			var x = (double2*)_scratch.GetUnsafePtr();
			var y = x + 2 * K;
			var tmp = y + 2 * K;
			_nearDeg.ResizeUninitialized(count);
			_nearHead.ResizeUninitialized(count);
			for (var i = 0; i < count; i++) {
				var src = data + Stride * i;
				UnsafeUtility.MemCpy(src + 6 * K, src + 4 * K, K * sizeof(double2));
				_nearDeg[i] = 0;
				_nearHead[i] = -1;
			}
			_nearEdgeNext.Clear();
			_nearEdgeTo.Clear();
			for (var i = 0; i < count; i++) {
				for (var j = i + 1; j < count; j++) {
					if (!_pairs[Pair(i, j)].Near) continue;
					_nearDeg[i]++;
					_nearDeg[j]++;
					_nearEdgeTo.Add(j);
					_nearEdgeNext.Add(_nearHead[i]);
					_nearHead[i] = _nearEdgeTo.Length - 1;
					_nearEdgeTo.Add(i);
					_nearEdgeNext.Add(_nearHead[j]);
					_nearHead[j] = _nearEdgeTo.Length - 1;
				}
			}
			// Precompute once per ball with >= 1 near neighbor: drive + all non-near (order-4) translations,
			// and once per directed near edge (slot -> k) with deg[slot] >= 2: its order-8 translation.
			// Reduces Feedback from O(N^3) to O(N^2) with zero subtraction/cancellation.
			_farBase.ResizeUninitialized(count * K);
			var farBase = _farBase.GetUnsafePtr();
			var edgeCount = _nearEdgeTo.Length;
			_nearTrans.ResizeUninitialized(edgeCount * K);
			var nearTrans = _nearTrans.GetUnsafePtr();
			for (var slot = 0; slot < count; slot++) {
				var deg = _nearDeg[slot];
				if (deg == 0) continue;
				var fb = farBase + slot * K;
				UnsafeUtility.MemCpy(fb, data + Stride * slot, K * sizeof(double2));
				for (var k = 0; k < count; k++) {
					if (k == slot || _pairs[Pair(slot, k)].Near) continue;
					Translate(slot, k, 4, data + Stride * k + 5 * K, fb);
				}
				if (deg >= 2) {
					for (var e = _nearHead[slot]; e >= 0; e = _nearEdgeNext[e]) {
						var k = _nearEdgeTo[e];
						var nt = nearTrans + e * K;
						UnsafeUtility.MemClear(nt, K * sizeof(double2));
						Translate(slot, k, 8, data + Stride * k + 5 * K, nt);
					}
				}
			}
			for (var i = 0; i < count; i++) {
				for (var j = i + 1; j < count; j++) {
					ref var frame = ref _pairs.GetElementAsRef(Pair(i, j));
					if (!frame.Near) continue;
					for (var side = 0; side < 2; side++) {
						var slot = side == 0 ? j : i;
						var other = side == 0 ? i : j;
						var fb = farBase + slot * K;
						if (_nearDeg[slot] == 1) {
							RotateForward(ref frame, 8, fb, x + side * K);
						} else {
							UnsafeUtility.MemCpy(tmp, fb, K * sizeof(double2));
							for (var e = _nearHead[slot]; e >= 0; e = _nearEdgeNext[e]) {
								if (_nearEdgeTo[e] == other) continue;
								var nt = nearTrans + e * K;
								for (var k = 0; k < K; k++) tmp[k] += nt[k];
							}
							RotateForward(ref frame, 8, tmp, x + side * K);
						}
					}
					var force = Correct(ref frame, x, y, final);
					if (final) {
						Balls.GetElementAsRef(i).Force += force;
						Balls.GetElementAsRef(j).Force -= force;
					}
					for (var side = 0; side < 2; side++) {
						RotateBack(ref frame, 8, y + side * K, tmp);
						var dst = data + (side == 0 ? j : i) * Stride + 6 * K;
						for (var k = 0; k < K; k++) dst[k] += tmp[k];
					}
				}
			}
			for (var i = 0; i < count; i++) {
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
