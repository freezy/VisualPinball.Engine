"""Extract the isolated air-core kernels at 8606d0735. Compile the generated C++17 file with optimizations and pass the path to Resources/UnifiedAir.bytes."""
import sys
from pathlib import Path

lines = Path(sys.argv[1], "src/physics/magnet.cpp").read_text(encoding="utf-8").splitlines()
assert "void Derive" in lines[374] and "static bool AircorePull" in lines[1387]
print("""
#include <cmath>
#include <chrono>
#include <cstdio>
#include <algorithm>
#include <iostream>
#include <mutex>
#include <memory>
#include <vector>
#define PLOGI std::cerr
struct MeshBuffer;
namespace MagnetCore { struct Model; }
namespace MagnetBalls { struct MagnetDrive; }
""")
print(*lines[36:97], *lines[133:409], "}", *lines[1387:1455], sep="\n")
print(r"""
int main(int argc, char** argv) {
	if (argc != 2) return 1;
	Magnet m;
	m.aircore = true;
	Derive(m);
	m.amps = 48 / m.r;
	printf("\nI %.14g tau %.14g bore %.14g out %.14g half %.14g\n", m.amps, m.tau, m.tubeRU, m.housingRU, m.housingHalfU);
	for (double x : {0., .00045, .033}) for (double z : {0., .0154, -.032}) {
		double k, g[3], d[3][3];
		AircorePull(m,x,0,z,.01349375,k,g,d);
		printf("%g %g %.12g %.12g %.12g %.12g\n",x,z,k*g[0],k*g[2],d[0][0],d[2][2]);
	}
	auto f = fopen(argv[1],"wb");
	if (!f || fwrite(m.tab.data(), sizeof(float), m.tab.size(), f) != m.tab.size()) return 2;
	return fclose(f);
}
""")
