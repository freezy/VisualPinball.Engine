// C++17, vpinball-unified-physics 8606d0735 src/ on include path.
// Save the axisymmetric drive, rotation series and pair operators as floats.
// The runtime interpolates in double precision in UnifiedMultipoles.
#include <cstdio>
#include <limits>
#include "physics/magnetcore.cpp"
#include "physics/magnetballs.cpp"

int main(int argc, char** argv)
{
	using namespace MagnetBalls;
	if (argc != 2) return 1;
	MagnetCore::Model model;
	MagnetCore::Geometry geometry;
	const double wire = 0.00045;
	const double build = ceil(2000 / floor(0.038 / wire)) * wire;
	const double resistance = 1.72e-8 * 2000 * 2 * (0.0095 + 0.5 * build) / (0.25 * wire * wire * 0.8);
	geometry.windOut = geometry.windIn + build;
	const double amps = 48 / resistance;
	MagnetDrive drive;
	if (!model.Build(geometry, {amps}) || !drive.Build(model)) return 2;
	auto file = fopen(argv[1], "wb");
	if (!file) return 3;
	auto put = [&](double v) {
		float f = (float)v;
		if (fwrite(&f, sizeof(f), 1, file) != 1) exit(4);
	};
	auto grid = [&](const auto& v) { put(v.size()); for (auto e : v) put(e); };
	const auto& l = model.levels[0];
	const auto& bare = l.bare;
	grid(bare.r); grid(bare.z);
	for (double r : bare.r) for (double z : bare.z) {
		double br = 0, bz = 0;
		model.Field(r, z, amps, br, bz);
		put(br); put(bz);
	}
	grid(l.hR);
	for (size_t i = 0; i < l.hR.size(); i++) {
		put(l.R[i] / l.R.front()); put(l.sat[i]);
		for (int n = 1; n <= 9; n++) put(n < l.plugB[i].size() ? l.plugB[i][n] : 0);
	}
	for (auto table : {&drive.bare[0], &drive.plug[0]}) {
		grid(table->x); grid(table->h);
		for (size_t i = 0; i < table->b.size(); i += K5)
			for (int n = 1; n <= 5; n++) for (int m = 0; m <= n; m++)
				put(table->b[i + kidx(n,m)].real());
	}
	Lean lean(8, BALL_R);
	grid(lean.co_); grid(lean.cz_); grid(lean.cp_); grid(lean.cm_);
	grid(lean.ts_);
	for (size_t i = 0; i < lean.tc_.size(); i++) {
		put(lean.tc_[i]); put(lean.ta_[i]); put(lean.tb_[i]);
	}
	for (auto& row : BBData()) {
		put(row.gap);
		for (auto v : row.pts) { put(v.first); put(v.second); }
	}
	auto& p = Ops();
	grid(p.gaps);
	put(p.size);
	for (auto& d : p.data) for (double v : d) put(v);
	if (fclose(file)) return 5;
	printf("%s, field %zu x %zu\n",drive.log.c_str(),bare.r.size(),bare.z.size());
	std::vector<Source> src = {{&drive,amps}};
	for (auto v : std::vector<std::vector<V3>>{
		{{-.014,0,.0135},{.014,0,.0135}}, {{.003,0,.0135},{.031,.003,.0135}},
		{{0,0,.0135},{0,0,.0405}}, {{.018,0,.0135},{-.026,.005,.016}},
		{{0,0,.0135},{.027,0,.0135},{0,.028,.014}}}) {
		Solver solver;
		std::vector<V3> f;
		solver.Evaluate(src,v,f);
		for (auto a : f) printf(" %.11g %.11g %.11g ;",a.x,a.y,a.z);
		puts("");
	}
}
