// Offline only. Build with C++17 and the fork's src directory on the include
// path (vpinball-unified-physics 8606d0735). Run with the path to
// VisualPinball.Unity/VisualPinball.Unity/Resources/UnifiedIron.bytes.
// The runtime reads double4 records, little endian. No native plugin required.
#include <cstdio>
#include <limits>
#include "physics/magnetcore.cpp"

int main(int argc, char** argv)
{
	if (argc != 2) return 1;
	MagnetCore::Model model;
	MagnetCore::Geometry geometry;
	const double wire = 0.00045;
	const double build = ceil(2000 / floor(0.038 / wire)) * wire;
	const double resistance = 1.72e-8 * 2000 * 2 * (0.0095 + 0.5 * build) / (0.25 * wire * wire * 0.8);
	geometry.windOut = geometry.windIn + build;
	if (!model.Build(geometry, {48 / resistance})) return 2;
	const auto& x = model.xg;
	const auto& h = model.hg;
	const auto& level = model.levels.front();
	if (x.size() != 166 || h.size() != 62 || level.V.size() != x.size() * h.size()) return 3;

	auto file = fopen(argv[1], "wb");
	if (!file) return 4;
	auto write = [&](double a, double b, double c, double d) {
		const double row[] = {a, b, c, d};
		return fwrite(row, sizeof(row), 1, file) == 1;
	};
	for (size_t i = 0; i < x.size(); ++i) {
		if (!write(x[i], i < h.size() ? h[i] : 0,
			i + 1 < x.size() ? 1 / (x[i + 1] - x[i]) : 0,
			i + 1 < h.size() ? 1 / log(h[i + 1] / h[i]) : 0)) return 5;
	}
	for (size_t i = 0; i < level.V.size(); ++i) {
		if (!write(level.V[i], level.Vx[i], level.Vs[i], level.Vxs[i])) return 5;
	}
	return fclose(file);
}
