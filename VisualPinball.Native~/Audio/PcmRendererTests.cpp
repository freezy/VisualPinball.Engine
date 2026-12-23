// Visual Pinball Engine. Copyright (C) 2026 freezy and VPE Team.
// SPDX-License-Identifier: MIT
#include "PcmRenderer.h"
#include "ExclusivePace.h"
#include <algorithm>
#include <atomic>
#include <array>
#include <chrono>
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <limits>
#include <string>
#include <thread>
#include <vector>
namespace {
int checks = 0;
void Check(bool value, const char* message) { ++checks; if (!value) { std::fprintf(stderr,"FAIL: %s\n",message); std::exit(1); } }
bool Near(float a,float b) { return std::abs(a-b)<.00001f; }
struct Session { void* c=VpePcmCreate(); ~Session(){VpePcmDestroy(c);} };
}
int main(int argc, char** argv) {
	for (int rate : {22050,44100,48000,96000}) {
		Session s; std::array<float,8> clip{{.1f,.2f,.3f,.4f,.5f,.6f,.7f,.8f}};
		int bank=VpePcmRegisterClip(s.c,clip.data(),4,2,rate);
		auto id=VpePcmPlay(s.c,bank,3,1,1,0,0);
		std::array<float,8> output{};
		Check(VpePcmRender(s.c,output.data(),4,2,rate,0)==1,"stereo render");
		for(int i=0;i<8;++i)Check(Near(output[i],clip[i]),"centered stereo preserves every sample and channel");
		Check(!VpePcmActive(s.c,id),"one-shot completes at exact end");
		id=VpePcmPlay(s.c,bank,3,1,1,0,1);
		VpePcmRender(s.c,output.data(),4,2,rate,1);
		for(float v:output)Check(v==0,"global pause is silent");
		VpePcmRender(s.c,output.data(),4,2,rate,0);
		Check(Near(output[0],clip[0]),"global pause preserves cursor");
		VpePcmStop(s.c,id); Check(!VpePcmActive(s.c,id),"stop visible before next block");
		VpePcmRender(s.c,output.data(),4,2,rate,0); for(float v:output)Check(v==0,"stop silences looping voice");
	}
	{
		Session s; std::array<float,4> mono{{1,1,1,1}}; int clip=VpePcmRegisterClip(s.c,mono.data(),4,1,48000);
		VpePcmSetBusGain(s.c,1,.5f); auto id=VpePcmPlay(s.c,clip,1,.5f,1,-1,1);
		std::array<float,2048> output{}; VpePcmRender(s.c,output.data(),1024,2,48000,0);
		Check(Near(output[0],.25f) && output[1]==0,"voice and bus gain applied once, hard-left mono");
		VpePcmUpdate(s.c,id,.5f,1,1,0); VpePcmRender(s.c,output.data(),1024,2,48000,0);
		Check(Near(output[2047],.25f) && output[2046]==0,"moving pan reaches target without restarting loop");
		VpePcmUpdate(s.c,id,.5f,1,1,1); VpePcmRender(s.c,output.data(),1024,2,48000,0);
		for(float v:output)Check(v==0,"individual voice pause");
		VpePcmUpdate(s.c,id,.5f,1,1,0); VpePcmRender(s.c,output.data(),1024,2,48000,0);
		Check(Near(output[2047],.25f),"individual resume");
		Check(!VpePcmPlay(s.c,clip,0,std::numeric_limits<float>::quiet_NaN(),1,0,0),"reject invalid controls");
	}
	{
		Session s; std::array<float,8> ramp{{0,0,1,1,2,2,3,3}}; int clip=VpePcmRegisterClip(s.c,ramp.data(),4,2,24000);
		VpePcmPlay(s.c,clip,0,1,1,0,0); std::array<float,16> out{}; VpePcmRender(s.c,out.data(),8,2,48000,0);
		Check(Near(out[2],.5f) && Near(out[10],2.5f),"sample-rate conversion preserves fractional phase");
	}
	{
		Session s; std::array<float,4> data{{.25f,.5f,.75f,1}};
		std::array<float,2> preroll{}; VpePcmRender(s.c,preroll.data(),1,2,48000,0);
		VpePcmSetStreamGain(s.c,0); Check(VpePcmStreamPush(s.c,data.data(),2,2,48000,1,1)==2,"borrowed stereo copied"); data.fill(9);
		std::array<float,2> out{}; VpePcmRender(s.c,out.data(),1,2,48000,0);
		Check(out[0]==0 && out[1]==0,"initial integration mute applies to first block");
	}
	{
		Session s; std::array<std::int16_t,8> mono{{16384,16384,16384,16384,16384,16384,16384,16384}};
		VpePcmStreamPush(s.c,mono.data(),8,1,24000,0,1); mono.fill(0);
		std::array<float,16> out{}; VpePcmRender(s.c,out.data(),8,2,48000,0);
		for(float v:out)Check(Near(v,.5f),"PCM16 mono copied, duplicated and resampled");
		VpePcmFlushStream(s.c); VpePcmRender(s.c,out.data(),8,2,48000,0);
		for(float v:out)Check(v==0,"flush discards stale ROM samples");
	}
	{
		Session s; std::array<float,2> data{{.25f,.5f}}; int clip=VpePcmRegisterClip(s.c,data.data(),1,2,48000);
		VpePcmPlay(s.c,clip,5,1,1,0,1); VpePcmPlay(s.c,clip,5,1,1,0,1);
		std::array<float,4> out{}; VpePcmRender(s.c,out.data(),2,2,48000,0); std::array<float,12> meters{}; VpePcmMetrics(s.c,meters.data(),12);
		Check(Near(out[1],1) && Near(meters[5],1),"bus meter measures summed voices");
		std::uint64_t stale=0;
		for(int i=0;i<6000;++i) { auto id=VpePcmPlay(s.c,clip,0,1,1,0,0); if(i==0)stale=id; VpePcmRender(s.c,out.data(),2,2,48000,0); }
		Check(!VpePcmActive(s.c,stale),"generations prevent stale handle reuse");
	}
	{
		Session s; std::array<float,2> data{{1,1}}; int clip=VpePcmRegisterClip(s.c,data.data(),1,2,48000);
		auto id=VpePcmPlay(s.c,clip,0,1,1,0,1);
		for(int i=0;i<5000;++i) VpePcmUpdate(s.c,id,1,1,0,0);
		VpePcmStop(s.c,id); std::array<float,4> out{}; VpePcmRender(s.c,out.data(),2,2,48000,0);
		for(float v:out)Check(v==0,"stop cannot be lost to a full control queue");
	}
	{
		Session s; std::vector<float> data(16000,.1f); int clip=VpePcmRegisterClip(s.c,data.data(),8000,2,48000);
		auto id=VpePcmPlay(s.c,clip,0,1,1,0,1); std::vector<float> out(24000);
		VpePcmRender(s.c,out.data(),12000,2,48000,0);
		Check(Near(VpePcmPosition(s.c,id),4000.f/48000),"large blocks preserve loop cursor for output-change fallback");
		VpePcmRender(s.c,out.data(),1000,2,48000,1);
		Check(Near(VpePcmPosition(s.c,id),4000.f/48000),"global pause preserves fallback position");
		Check(!VpePcmRender(s.c,out.data(),100,17,48000,0) && !VpePcmRender(s.c,out.data(),100,1,48000,0),"outputs have 2 to 16 channels");
		for(int i=0;i<1700;++i)Check(out[i]==0,"unsupported channels are silent");
	}
	{
		Session s; std::vector<float> data(16384,.125f); std::array<float,2048> out{}, meters{};
		Check(VpePcmStreamPush(s.c,data.data(),8192,2,48000,1,1)==8192,"bounded stream accepts its full capacity");
		Check(!VpePcmStreamPush(s.c,data.data(),1024,2,48000,1,2),"overflow rejects the complete incoming block");
		VpePcmRender(s.c,out.data(),1024,2,48000,0);
		Check(out[0]==0,"overflow flushes stale backlog");
		VpePcmStreamPush(s.c,data.data(),1024,2,48000,1,4);VpePcmRender(s.c,out.data(),1024,2,48000,0);
		Check(out[0]==0,"sequence gap discards stale audio");
		VpePcmMetrics(s.c,meters.data(),12);Check(meters[8]==1 && meters[9]==1,"overflow and discontinuity diagnostics");
	}
	{
		Session s; std::array<float,256> data{}; data.fill(.1f); int clip=VpePcmRegisterClip(s.c,data.data(),128,2,48000);
		std::atomic<bool> done{false}, finite{true};
		std::thread audio([&]{std::array<float,512> out{};while(!done.load()){VpePcmRender(s.c,out.data(),256,2,48000,0);for(float v:out)if(!std::isfinite(v))finite.store(false);}});
		for(int i=1;i<=10000;++i) {
			auto id=VpePcmPlay(s.c,clip,i%7,.5f,1,0,1);VpePcmUpdate(s.c,id,.25f,1,.5f,0);VpePcmStop(s.c,id);
			VpePcmStreamPush(s.c,data.data(),128,2,48000,1,i);
		}
		done.store(true);audio.join();Check(finite.load(),"concurrent controls, producer and render stay finite");
	}
	{
		Session s; std::array<float, 512> data{};
		for (int i = 0; i < 256; ++i) { data[i*2] = .2f; data[i*2+1] = .1f; }
		int clip = VpePcmRegisterClip(s.c, data.data(), 256, 2, 24000);
		auto gameVoice = VpePcmPlay(s.c, clip, 0, 1, 1, 0, 1);
		Check(!VpePcmPreviewClip(s.c, -1, 0), "preview rejects unknown clips");
		Check(!VpePcmPreviewClip(s.c, clip, 7), "preview rejects unknown buses");
		Check(VpePcmPreviewClip(s.c, clip, 1) == 1, "recorded preview starts");
		std::array<float, 1024> output{};
		VpePcmRender(s.c, output.data(), 512, 2, 48000, 1);
		Check(Near(output[0], .106f) && Near(output[1], .053f), "paused preview resamples the recording and preserves stereo");
		Check(Near(VpePcmPosition(s.c, gameVoice), 0), "preview never advances paused game voices");
		std::array<float, 12> meters{}; VpePcmMetrics(s.c, meters.data(), 12);
		Check(Near(meters[1], .106f) && meters[0] == 0, "preview reaches only its selected sound group");
		VpePcmPreview(s.c, 0, 0); VpePcmRender(s.c, output.data(), 512, 2, 48000, 1);
		Check(std::all_of(output.begin(), output.end(), [](float value) { return value == 0; }), "stop cancels recorded preview without unpausing the game");
		VpePcmPreviewClip(s.c, clip, 0);
		for (int i = 0; i < 284; ++i) VpePcmRender(s.c, output.data(), 512, 2, 48000, 1);
		Check(std::all_of(output.begin(), output.end(), [](float value) { return value == 0; }), "recorded preview ends within three seconds");
		VpePcmPreviewClip(s.c, clip, 0); VpePcmRender(s.c, output.data(), 512, 2, 48000, 1);
		VpePcmRender(s.c, output.data(), 512, 2, 24000, 1);
		Check(std::all_of(output.begin(), output.end(), [](float value) { return value == 0; }), "device sample-rate changes cancel preview safely");
	}
	{
		Session s; std::array<float,12> meters{};
		std::vector<int> ids; for (int i = 0; i < 7; ++i) ids.push_back(VpePcmStreamOpen(s.c, 5));
		Check(ids.front() == 1 && ids.back() == 7, "seven extra streams besides the ROM stream");
		Check(VpePcmStreamOpen(s.c, 5) == -1, "stream slots are bounded");
		Check(VpePcmStreamOpen(s.c, 9) == -1, "invalid bus refused");
		for (int id : ids) VpePcmStreamClose(s.c, id);
		VpePcmStreamClose(s.c, 0); { std::array<float, 6> rom{}; Check(VpePcmStreamMetrics(s.c, 0, rom.data(), 6) == 1, "the ROM stream cannot be closed"); }
		Check(VpePcmStreamOpen(s.c, 5) == -1, "a closed slot is not reused before the renderer let go of it");
		{ std::array<float, 2> idle{}; VpePcmRender(s.c, idle.data(), 1, 2, 48000, 0); }
		const int id = VpePcmStreamOpen(s.c, 5);
		Check(id == 1, "closed slots are reused once the renderer saw them closed");
		std::vector<float> block(480 * 2, .25f);
		VpePcmStreamPushTo(s.c, id, block.data(), 480, 2, 48000, 1, 1);
		std::array<float, 256 * 2> out{};
		VpePcmRender(s.c, out.data(), 256, 2, 48000, 0);
		Check(out[0] == 0, "an opened stream waits for its jitter buffer (both sides' largest blocks plus a quarter)");
		VpePcmStreamPushTo(s.c, id, block.data(), 480, 2, 48000, 1, 2);
		VpePcmRender(s.c, out.data(), 256, 2, 48000, 0);
		Check(Near(out[0], .25f) && Near(out[511], .25f), "a filled jitter buffer plays");
		VpePcmMetrics(s.c, meters.data(), 12); Check(Near(meters[5], .25f) && meters[2] == 0, "an opened stream mixes into its own bus");
		std::array<float, 6> m{};
		for (int i = 0; i < 4; ++i) VpePcmRender(s.c, out.data(), 256, 2, 48000, 0);
		VpePcmStreamMetrics(s.c, id, m.data(), 6); Check(m[2] >= 1, "running dry counts an underflow");
		VpePcmStreamPushTo(s.c, id, block.data(), 480, 2, 48000, 1, 3);
		VpePcmRender(s.c, out.data(), 256, 2, 48000, 0);
		Check(out[0] == 0, "after an underflow the jitter buffer refills before playing again");
		VpePcmStreamSetBuffer(s.c, id, 0); VpePcmRender(s.c, out.data(), 256, 2, 48000, 0);
		Check(Near(out[0], .25f), "a zero buffer plays as soon as data arrives");
		VpePcmStreamSetBuffer(s.c, id, 128);
		for (int i = 0; i < 12; ++i) VpePcmStreamPushTo(s.c, id, block.data(), 480, 2, 48000, 1, 4 + i);
		VpePcmRender(s.c, out.data(), 256, 2, 48000, 0);
		VpePcmStreamMetrics(s.c, id, m.data(), 6); Check(m[5] == 1 && m[0] <= 128, "a producer far ahead is pulled back to the buffer target");
		std::array<float, 2> rom{{.5f, .5f}}; VpePcmStreamPush(s.c, rom.data(), 1, 2, 48000, 1, 1);
		VpePcmStreamPush(s.c, rom.data(), 1, 2, 48000, 1, 2);
		VpePcmStreamPushTo(s.c, id, block.data(), 480, 2, 48000, 1, 16);
		VpePcmRender(s.c, out.data(), 1, 2, 48000, 0);
		Check(Near(out[0], .75f), "the ROM stream and an opened stream mix together");
		VpePcmStreamClose(s.c, id); VpePcmRender(s.c, out.data(), 256, 2, 48000, 0);
		Check(Near(out[2], 0) || out[2] == 0, "a closed stream stops");
		Check(VpePcmStreamPushTo(s.c, id, block.data(), 480, 2, 48000, 1, 17) == 0, "pushing to a closed stream is refused");
		Check(VpePcmStreamMetrics(s.c, 0, m.data(), 6) == 1 && m[1] == 0, "the ROM stream keeps playing as soon as data arrives");
		Check(VpePcmStreamSetBuffer(s.c, 0, -2) == 1 && VpePcmStreamMetrics(s.c, 0, m.data(), 6) == 1, "adaptive buffer accepted");
		Check(m[2] == 0 ? m[1] == 0 : m[1] > 0, "adaptive buffer adds latency only after an underflow");
	}
	{
		// A producer running 0.1% fast against the device clock for a minute: drift compensation holds the queue.
		Session s; const int id = VpePcmStreamOpen(s.c, 5); VpePcmStreamSetBuffer(s.c, id, 960);
		std::vector<float> block(480 * 2, .1f); std::array<float, 480 * 2> out{}; std::array<float, 6> m{};
		double produced = 0; long long sequence = 0;
		for (int period = 0; period < 6000; ++period) {
			for (produced += 480 * 1.001; produced >= 480; produced -= 480) VpePcmStreamPushTo(s.c, id, block.data(), 480, 2, 48000, 1, ++sequence);
			VpePcmRender(s.c, out.data(), 480, 2, 48000, 0);
		}
		VpePcmStreamMetrics(s.c, id, m.data(), 6);
		Check(m[5] == 0 && m[3] == 0 && m[0] < 960 * 2.5, "drift compensation keeps a fast producer without drops or overflows");
		Check(m[2] <= 1, "drift compensation keeps a fast producer without underflows after the start");
	}
	{
		Session s; const int id = VpePcmStreamOpen(s.c, 5); VpePcmStreamSetBuffer(s.c, id, 960);
		std::vector<float> block(480 * 2, .1f); std::array<float, 480 * 2> out{}; std::array<float, 6> m{};
		double produced = 0; long long sequence = 0;
		for (int period = 0; period < 6000; ++period) {
			for (produced += 480 * .999; produced >= 480; produced -= 480) VpePcmStreamPushTo(s.c, id, block.data(), 480, 2, 48000, 1, ++sequence);
			VpePcmRender(s.c, out.data(), 480, 2, 48000, 0);
		}
		VpePcmStreamMetrics(s.c, id, m.data(), 6);
		Check(m[2] <= 1 && m[5] == 0, "drift compensation keeps a slow producer from running dry");
	}
	{
		// A bursty producer starts with less than one output period. Starting
		// immediately would splice a silent tail onto the first audible block.
		Session s; VpePcmStreamSetBuffer(s.c, 0, -2); VpePcmEnableStream(s.c, 1);
		std::array<float, 384 * 2> block{}; block.fill(.25f);
		std::array<float, 512 * 2> out{}; std::array<float, 6> m{};
		for (int i = 1; i <= 3; ++i) {
			VpePcmStreamPush(s.c, block.data(), 384, 2, 44100, 1, i);
			VpePcmRender(s.c, out.data(), 512, 2, 48000, 0);
			VpePcmStreamMetrics(s.c, 0, m.data(), 6);
			Check(m[2] == 0, "short startup bursts are buffered before the ROM stream runs dry");
			Check(Near(out[0], out.back()), "the first output period is never partially silent");
		}
		Check(Near(out[0], .25f), "the initial burst starts once the adaptive buffer is full");
	}
	{
		Session s; VpePcmStreamSetBuffer(s.c, 0, -2); VpePcmEnableStream(s.c, 1);
		std::array<float, 128 * 2> block{}; block.fill(.25f);
		std::array<float, 512 * 2> out{};
		VpePcmStreamPush(s.c, block.data(), 128, 2, 44100, 1, 1);
		VpePcmRender(s.c, out.data(), 512, 2, 48000, 0);
		VpePcmRender(s.c, out.data(), 512, 2, 48000, 0);
		Check(Near(out[0], .25f), "a short isolated sound is not held indefinitely");
	}
	{
		Session s; VpePcmStreamSetBuffer(s.c, 0, -2); VpePcmEnableStream(s.c, 1);
		std::array<float, 800 * 2> block{}; block.fill(.25f);
		std::array<float, 512 * 2> out{};
		VpePcmStreamPush(s.c, block.data(), 800, 2, 48000, 1, 1);
		VpePcmRender(s.c, out.data(), 512, 2, 48000, 0);
		Check(Near(out[0], .25f) && Near(out.back(), .25f), "full ROM blocks still start on the first callback");
	}
	{
		// The ROM stream with PinMAME's shape: 800-frame blocks every 16.7 ms, 480-frame pulls, and a 4000-frame catch-up
		// burst at start. The adaptive buffer must bound the queue instead of carrying the burst as latency.
		Session s; VpePcmStreamSetBuffer(s.c, 0, -2); VpePcmEnableStream(s.c, 1);
		std::vector<float> block(800 * 2, .1f); std::array<float, 480 * 2> out{}; std::array<float, 6> m{};
		long long sequence = 0; double due = 0;
		for (int i = 0; i < 5; ++i) VpePcmStreamPush(s.c, block.data(), 800, 2, 48000, 1, ++sequence);
		float largest = 0;
		for (int period = 0; period < 3000; ++period) {
			for (due += 480; due >= 800; due -= 800) VpePcmStreamPush(s.c, block.data(), 800, 2, 48000, 1, ++sequence);
			VpePcmRender(s.c, out.data(), 480, 2, 48000, 0);
			VpePcmStreamMetrics(s.c, 0, m.data(), 6);
			if (period > 300) largest = std::max(largest, m[0]);
		}
		Check(m[3] == 0, "the ROM stream's catch-up burst does not overflow");
		Check(largest <= m[1] * 2 + 256 + 800, "the ROM stream's queue stays bounded after a burst");
		Check(m[1] > 0 && m[1] <= 1700, "the ROM stream is steered to a block-sized buffer");
	}
	{
		Check(VpePcmOutputCreate(nullptr, 48000, 0) == nullptr, "device output needs a graph");
		Session s; Check(VpePcmOutputCreate(s.c, 1000, 0) == nullptr, "device output rejects invalid rates");
		Check(VpePcmOutputMetrics(nullptr, nullptr, 13) == 0, "metrics of a missing output are refused");
		VpePcmOutputDestroy(nullptr); VpePcmOutputSetPaused(nullptr, 1);
		// Needs a real playback device, so it only runs when asked to (--live-output).
		if (argc > 1 && std::string(argv[1]) == "--live-output") {
			std::array<float, 960> tick{}; tick[0] = .001f; int clip = VpePcmRegisterClip(s.c, tick.data(), 960, 1, 48000);
			void* output = VpePcmOutputCreate(s.c, 48000, 0);
			Check(output != nullptr, "live device output opens the default endpoint");
			auto id = VpePcmPlay(s.c, clip, 0, 1, 1, 0, 0);
			std::this_thread::sleep_for(std::chrono::milliseconds(300));
			std::array<float, 13> metrics{}; Check(VpePcmOutputMetrics(output, metrics.data(), 13) == 1, "live metrics");
			std::printf("live output: state %.0f, callbacks %.0f, period %.2f ms, buffer %.2f ms, queued %.2f ms, margin %.2f ms, underruns %.0f, max wake gap %.2f ms\n",
				metrics[0], metrics[1], metrics[2], metrics[3], metrics[4], metrics[5], metrics[6], metrics[12]);
			Check(metrics[0] == 1 && metrics[1] > 10, "live output keeps rendering");
			Check(!VpePcmActive(s.c, id), "live output advances one-shot voices");
			VpePcmOutputDestroy(output);
		}
	}
	for (int rate : {44100, 48000, 96000}) {
		Session s; const std::array<float, 2> constant{{.4f, .2f}};
		int clip = VpePcmRegisterClip(s.c, constant.data(), 1, 2, rate);
		VpePcmPlay(s.c, clip, 0, 1, 1, 0, 1);
		std::array<float, 2> sample{};
		VpePcmRender(s.c, sample.data(), 1, 2, rate, 0);
		Check(VpePcmSetTransitionGain(s.c, 0, 100) == 1, "master fade accepts a bounded duration");
		float previous = sample[0]; bool smooth = true, stereo = true;
		for (int i = 0; i < rate/10; ++i) {
			VpePcmRender(s.c, sample.data(), 1, 2, rate, 0);
			smooth = smooth && sample[0] <= previous && previous - sample[0] < .001f;
			stereo = stereo && Near(sample[0], sample[1] * 2); previous = sample[0];
		}
		Check(smooth && sample[0] == 0, "master reaches silence smoothly in exactly 100 ms");
		Check(stereo, "master fade preserves the stereo image");
		VpePcmRender(s.c, sample.data(), 1, 2, rate, 1);
		Check(sample[0] == 0, "the hard pause remains silent after fading");
		VpePcmSetTransitionGain(s.c, 1, 100); previous = 0; smooth = true;
		for (int i = 0; i < rate/10; ++i) {
			VpePcmRender(s.c, sample.data(), 1, 2, rate, 0);
			smooth = smooth && sample[0] >= previous && sample[0] - previous < .001f; previous = sample[0];
		}
		Check(smooth && Near(sample[0], .4f), "resume fades smoothly back to the authored level");
		VpePcmSetTransitionGain(s.c, 0, 100);
		std::vector<float> half(rate/20*2); VpePcmRender(s.c, half.data(), rate/20, 2, rate, 0);
		Check(Near(half.back(), .1f), "the fade duration is independent of callback block size");
		VpePcmSetTransitionGain(s.c, 1, 100); VpePcmRender(s.c, sample.data(), 1, 2, rate, 0);
		Check(sample[0] > .19f && sample[0] < .21f, "a reversed transition starts at the current envelope value");
		Check(!VpePcmSetTransitionGain(s.c, std::numeric_limits<float>::quiet_NaN(), 100) && !VpePcmSetTransitionGain(s.c, 1, -1), "invalid transition controls are rejected");
		VpePcmSetTransitionGain(s.c, 1, 0); VpePcmRender(s.c, sample.data(), 1, 2, rate, 0);
		Check(Near(sample[0], .4f), "teardown can reset the transient gain immediately");
	}
	{
		Session s; std::array<float, 2> recording{{.2f, .1f}};
		int clip = VpePcmRegisterClip(s.c, recording.data(), 1, 2, 48000);
		VpePcmSetTransitionGain(s.c, 0, 0); VpePcmPreviewClip(s.c, clip, 0);
		std::array<float, 2> sample{}; VpePcmRender(s.c, sample.data(), 1, 2, 48000, 1);
		Check(Near(sample[0], .106f), "settings preview bypasses the paused game's master envelope");
	}
	for (float level : {.5f, 0.f}) {
		Session s; std::array<float, 2> recording{{.2f, .1f}};
		int clip = VpePcmRegisterClip(s.c, recording.data(), 1, 2, 48000);
		VpePcmSetTransitionGain(s.c, 0, 0); VpePcmPreviewClip(s.c, clip, 0);
		Check(VpePcmSetMasterGain(s.c, level, 0) == 1, "the master level accepts a gain");
		std::array<float, 2> sample{}; VpePcmRender(s.c, sample.data(), 1, 2, 48000, 1);
		Check(Near(sample[0], .106f * level) && Near(sample[1], sample[0] / 2), "a settings preview follows the master level while the game is paused");
		Check(!VpePcmSetMasterGain(s.c, std::numeric_limits<float>::quiet_NaN(), 0) && !VpePcmSetMasterGain(s.c, 1.5f, 0) && !VpePcmSetMasterGain(s.c, -.1f, 0)
			&& !VpePcmSetMasterGain(nullptr, 1, 0), "invalid master levels are rejected");
	}
	{
		Session s; const std::array<float, 2> constant{{.4f, .2f}};
		int clip = VpePcmRegisterClip(s.c, constant.data(), 1, 2, 48000);
		VpePcmPlay(s.c, clip, 0, 1, 1, 0, 1);
		std::array<float, 2> sample{}; VpePcmRender(s.c, sample.data(), 1, 2, 48000, 0);
		Check(Near(sample[0], .4f), "the master level starts at unity");
		VpePcmSetMasterGain(s.c, 1, 0); VpePcmRender(s.c, sample.data(), 1, 2, 48000, 0);
		VpePcmSetMasterGain(s.c, .5f, 0);
		std::vector<float> block(480*2); VpePcmRender(s.c, block.data(), 480, 2, 48000, 0);
		bool smooth = true; float previous = .4f;
		for (int f = 0; f < 480; ++f) { smooth = smooth && block[f*2] <= previous && previous - block[f*2] < .001f; previous = block[f*2]; }
		Check(smooth && Near(block[479*2], .2f) && Near(block[479*2+1], .1f), "the master level ramps over one block and keeps the stereo image");
		VpePcmSetTransitionGain(s.c, .5f, 0); VpePcmRender(s.c, sample.data(), 1, 2, 48000, 0);
		Check(Near(sample[0], .1f), "the master level multiplies the transition envelope");
	}
	{
		Session s; const std::array<float, 2> constant{{.4f, .2f}};
		int clip = VpePcmRegisterClip(s.c, constant.data(), 1, 2, 48000);
		VpePcmPlay(s.c, clip, 0, 1, 1, 0, 1);
		// The output may have rendered before the saved level arrives: that first level still applies at once.
		std::array<float, 2> sample{}; VpePcmRender(s.c, sample.data(), 1, 2, 48000, 0);
		VpePcmSetMasterGain(s.c, 0, 0);
		std::vector<float> block(480*2, 1.f); VpePcmRender(s.c, block.data(), 480, 2, 48000, 0);
		bool silent = true; for (float value : block) silent = silent && value == 0;
		Check(silent, "a session's first master level applies without a fade, so a saved mute never leaks");
	}
	{
		Session s; const std::array<float, 2> constant{{.4f, .2f}};
		int clip = VpePcmRegisterClip(s.c, constant.data(), 1, 2, 48000);
		VpePcmPlay(s.c, clip, 0, 1, 1, 0, 1);
		// Switching to the mixer's own device output: the level the listener applied until then holds from its first block.
		VpePcmSetMasterGain(s.c, 1, 0);
		std::array<float, 2> sample{}; VpePcmRender(s.c, sample.data(), 1, 2, 48000, 0);
		VpePcmSetMasterGain(s.c, 0, 1);
		std::vector<float> block(480*2, 1.f); VpePcmRender(s.c, block.data(), 480, 2, 48000, 0);
		bool silent = true; for (float value : block) silent = silent && value == 0;
		Check(silent, "an immediate master level applies without a fade");
		VpePcmSetMasterGain(s.c, 1, 0); VpePcmRender(s.c, block.data(), 480, 2, 48000, 0);
		Check(block[0] < .001f && Near(block[479*2], .4f), "a later master level ramps again");
	}
	{
		Session s; const std::array<float, 2> constant{{.4f, .2f}};
		int clip = VpePcmRegisterClip(s.c, constant.data(), 1, 2, 48000);
		VpePcmPlay(s.c, clip, 0, 1, 1, 0, 1);
		std::array<float, 2> sample{}; VpePcmRender(s.c, sample.data(), 1, 2, 48000, 0);
		VpePcmSetTransitionGain(s.c, 0, 100);
		std::vector<float> block(4800*2); VpePcmRender(s.c, block.data(), 2400, 2, 48000, 0);
		const float halfway = block[2399*2];
		// The output device switches to 96 kHz halfway: 50 ms remain, now 4800 frames.
		VpePcmRender(s.c, block.data(), 4799, 2, 96000, 0);
		Check(Near(halfway, .2f) && std::abs(block[0] - halfway) < .001f, "a rate change mid-fade keeps the envelope continuous");
		Check(block[4798*2] > 0, "a rate change mid-fade doesn't shorten the remaining fade");
		VpePcmRender(s.c, sample.data(), 1, 2, 96000, 0);
		Check(sample[0] == 0, "a rate change mid-fade reaches the target after the remaining time");
	}
	{
		// Output routing: buses play in zones, zones on stereo pairs of the rendering output.
		Session s; const std::array<float, 2> a{{.4f, .2f}}, b{{.1f, .3f}};
		const int clipA = VpePcmRegisterClip(s.c, a.data(), 1, 2, 48000), clipB = VpePcmRegisterClip(s.c, b.data(), 1, 2, 48000);
		VpePcmPlay(s.c, clipA, 0, 1, 1, 0, 1); VpePcmPlay(s.c, clipB, 2, 1, 1, 0, 1);
		Check(VpePcmRoutingAbi() == 1, "routing extension");
		const int busZone[7] = {0, 0, 1, 1, 1, 0, 0}, zonePair[5] = {0, 2, 0, 0}, none[5] = {0, 0, 0, 0};
		Check(VpePcmSetRouting(s.c, busZone, zonePair, none, nullptr) == 1, "routing accepted");
		Check(VpePcmOutputChannels(s.c, -1) == 6 && VpePcmOutputChannels(s.c, 0) == 2, "an output needs the channels of its furthest pair");
		std::array<float, 8 * 4> wide{}; Check(VpePcmRender(s.c, wide.data(), 4, 8, 48000, 0) == 1, "eight-channel render");
		for (int f = 0; f < 4; ++f) {
			const float* frame = wide.data() + f * 8;
			Check(Near(frame[0], .4f) && Near(frame[1], .2f) && Near(frame[4], .1f) && Near(frame[5], .3f), "each zone plays on its own pair");
			Check(frame[2] == 0 && frame[3] == 0 && frame[6] == 0 && frame[7] == 0, "pairs without a zone stay silent");
		}
		std::array<float, 4 * 4> quad{}; VpePcmRender(s.c, quad.data(), 4, 4, 48000, 0);
		Check(Near(quad[0], .5f) && Near(quad[1], .5f) && quad[2] == 0, "a pair the output doesn't have plays on the first one");
		std::array<float, 12> meters{}; VpePcmMetrics(s.c, meters.data(), 12);
		Check(Near(meters[0], .4f) && Near(meters[2], .3f), "bus meters are independent of the routing");
		const int badZone[7] = {0, 0, 5, 0, 0, 0, 0}, badPair[5] = {0, 8, 0, 0}, badTap[5] = {0, 5, 0, 0};
		Check(!VpePcmSetRouting(s.c, badZone, zonePair, none, nullptr) && !VpePcmSetRouting(s.c, busZone, badPair, none, nullptr) && !VpePcmSetRouting(s.c, busZone, zonePair, badTap, nullptr)
			&& !VpePcmSetRouting(s.c, nullptr, zonePair, none, nullptr), "invalid routing is refused");
		VpePcmRender(s.c, wide.data(), 4, 8, 48000, 0);
		Check(Near(wide[4], .1f), "a refused routing leaves the last one in place");
		// With the DSP graph, every zone has its own chain; a dry chain passes the zone unchanged after its delay.
		Check(VpePcmPrepareDsp(s.c, 48000) == 1, "DSP prepared");
		std::vector<float> block(1024 * 8); VpePcmRender(s.c, block.data(), 1024, 8, 48000, 0);
		const float* last = block.data() + 1023 * 8;
		Check(Near(last[0], .4f) && Near(last[1], .2f) && Near(last[4], .1f) && Near(last[5], .3f) && last[2] == 0, "zones keep their pairs through the processing chains");
	}
	{
		// A zone on another device: the renderer feeds a tap, that device's thread pulls it.
		Session s; const std::array<float, 2> a{{.4f, .2f}}, b{{.1f, .3f}};
		const int clipA = VpePcmRegisterClip(s.c, a.data(), 1, 2, 48000), clipB = VpePcmRegisterClip(s.c, b.data(), 1, 2, 48000);
		VpePcmPlay(s.c, clipA, 0, 1, 1, 0, 1); VpePcmPlay(s.c, clipB, 2, 1, 1, 0, 1);
		const int busZone[7] = {0, 0, 1, 0, 0, 0, 0}, zonePair[5] = {0, 1, 0, 0}, zoneTap[5] = {0, 1, 0, 0};
		VpePcmSetRouting(s.c, busZone, zonePair, zoneTap, nullptr);
		Check(VpePcmOutputChannels(s.c, -1) == 2 && VpePcmOutputChannels(s.c, 0) == 4 && VpePcmOutputChannels(s.c, 1) == 2, "a tap's device needs the channels of the tap's zones");
		std::array<float, 480 * 2> out{}; std::array<float, 480 * 4> other{}; std::array<float, 5> m{};
		VpePcmRender(s.c, out.data(), 480, 2, 48000, 0);
		Check(Near(out[0], .4f) && Near(out[1], .2f), "a tapped zone leaves the rendering output");
		Check(VpePcmTapRender(s.c, 0, other.data(), 480, 4) == 1 && other[2] == 0, "a tap nobody attached to carries nothing");
		Check(VpePcmTapMetrics(s.c, 0, m.data(), 5) == 1 && m[0] == 0, "an unattached tap queues nothing");
		Check(VpePcmTapAttach(s.c, 0, 1) == 1 && !VpePcmTapAttach(s.c, 4, 1), "tap attach");
		VpePcmRender(s.c, out.data(), 480, 2, 48000, 0); VpePcmTapRender(s.c, 0, other.data(), 480, 4);
		Check(other[2] == 0, "a tap waits for its jitter buffer");
		for (int i = 0; i < 4; ++i) VpePcmRender(s.c, out.data(), 480, 2, 48000, 0);
		VpePcmTapRender(s.c, 0, other.data(), 480, 4);
		Check(Near(other[2], .1f) && Near(other[3], .3f) && Near(other[479 * 4 + 2], .1f) && other[0] == 0 && other[1] == 0, "a tap plays its zone on the zone's pair");
		std::array<float, 480 * 2> narrow{}; VpePcmRender(s.c, out.data(), 480, 2, 48000, 0); VpePcmTapRender(s.c, 0, narrow.data(), 480, 2);
		Check(Near(narrow[0], .1f) && Near(narrow[1], .3f), "a stereo device plays the tap's zone on its only pair");
		for (int i = 0; i < 8; ++i) VpePcmTapRender(s.c, 0, other.data(), 480, 4);
		VpePcmTapMetrics(s.c, 0, m.data(), 5); Check(m[2] >= 1, "a tap running dry counts an underflow");
		for (int i = 0; i < 40; ++i) VpePcmRender(s.c, out.data(), 480, 2, 48000, 0);
		VpePcmTapMetrics(s.c, 0, m.data(), 5); Check(m[3] >= 1 && m[0] <= 8192, "a stalled reader drops blocks instead of growing the queue");
		VpePcmTapRender(s.c, 0, other.data(), 480, 4); VpePcmTapRender(s.c, 0, other.data(), 480, 4);
		VpePcmTapMetrics(s.c, 0, m.data(), 5); Check(m[4] >= 1 && m[0] <= m[1] * 2 + 256, "a reader far behind skips to the newest audio");
		VpePcmTapAttach(s.c, 0, 0); VpePcmRender(s.c, out.data(), 480, 2, 48000, 0);
		const int back[7] = {0, 0, 0, 0, 0, 0, 0}, none[5] = {0, 0, 0, 0};
		VpePcmSetRouting(s.c, back, none, none, nullptr); VpePcmRender(s.c, out.data(), 480, 2, 48000, 0);
		Check(Near(out[0], .5f) && Near(out[1], .5f), "routing a bus back plays it on the rendering output again");
	}
	{
		// Four speakers: a mechanical voice fades between the pair near the player and the pair near the backbox.
		Session s; const std::array<float, 1> one{{1.f}};
		const int clip = VpePcmRegisterClip(s.c, one.data(), 1, 1, 48000);
		const int busZone[7] = {0, 0, 0, 0, 0, 0, 0}, zonePair[5] = {0, 1, 0, 0}, none[5] = {0, 0, 0, 0};
		VpePcmSetRouting(s.c, busZone, zonePair, none, nullptr);
		Check(VpePcmSetSurround(s.c, 0, 1, 1) == 1 && VpePcmSetSurround(s.c, 1, 1, 1) == 1 && !VpePcmSetSurround(s.c, 0, 1, 5) && !VpePcmSetSurround(s.c, 2, 1, 1) && !VpePcmSetSurround(nullptr, 0, 1, 1), "surround setting");
		Check(VpePcmOutputChannels(s.c, -1) == 4, "the back pair counts as channels of its output");
		const auto front = VpePcmPlayAt(s.c, clip, 0, 1, 1, -1, 0, 1);
		std::array<float, 4> q{}; VpePcmRender(s.c, q.data(), 1, 4, 48000, 0);
		Check(Near(q[0], 1) && q[1] == 0 && q[2] == 0 && q[3] == 0, "a voice at the player's end plays on the front pair only");
		VpePcmStop(s.c, front); VpePcmRender(s.c, q.data(), 1, 4, 48000, 0);
		const auto back = VpePcmPlayAt(s.c, clip, 1, 1, 1, 1, 1, 1);
		VpePcmRender(s.c, q.data(), 1, 4, 48000, 0);
		Check(q[0] == 0 && q[1] == 0 && q[2] == 0 && Near(q[3], 1), "a rolling voice at the backbox plays on the back pair only");
		std::array<float, 12> meters{}; VpePcmMetrics(s.c, meters.data(), 12);
		Check(Near(meters[1], 1), "a split bus meters both of its pairs");
		Check(VpePcmUpdateAt(s.c, back, 1, 1, 0, .5f, 0) == 1, "depth update");
		std::vector<float> block(480 * 4); VpePcmRender(s.c, block.data(), 480, 4, 48000, 0);
		const float* last = block.data() + 479 * 4;
		Check(Near(last[0], .5f) && Near(last[1], .5f) && Near(last[2], .5f) && Near(last[3], .5f), "the middle of the playfield plays on all four with constant power");
		Check(block[4 + 3] < 1 && block[4 + 3] > .5f && block[4] > 0 && block[4] < .5f, "moving over the playfield ramps without a jump");
		Check(!VpePcmPlayAt(s.c, clip, 0, 1, 1, 0, 1.5f, 0) && !VpePcmUpdateAt(s.c, back, 1, 1, 0, -.1f, 0), "depth outside the playfield is refused");
		VpePcmStop(s.c, back); VpePcmRender(s.c, q.data(), 1, 4, 48000, 0);
		const auto music = VpePcmPlayAt(s.c, clip, 3, 1, 1, 0, 1, 1); VpePcmRender(s.c, q.data(), 1, 4, 48000, 0);
		Check(q[0] > .7f && q[2] == 0, "other buses stay in their zone whatever their depth");
		VpePcmStop(s.c, music); VpePcmRender(s.c, q.data(), 1, 4, 48000, 0);
		VpePcmPlay(s.c, clip, 0, 1, 1, 0, 1); VpePcmRender(s.c, q.data(), 1, 4, 48000, 0);
		Check(Near(q[0], .5f) && Near(q[2], .5f), "a voice without a depth plays in the middle");
		VpePcmSetRouting(s.c, busZone, zonePair, none, nullptr); VpePcmRender(s.c, block.data(), 480, 4, 48000, 0);
		Check(Near(block[479 * 4 + 2], .5f), "new routing keeps the surround setting");
		VpePcmSetSurround(s.c, 0, 1, 0); VpePcmRender(s.c, block.data(), 480, 4, 48000, 0);
		Check(Near(block[479 * 4], std::sqrt(.5f)) && block[479 * 4 + 2] == 0, "front and back on the same output play as one pair");
		VpePcmSetSurround(s.c, 0, 0, 1); VpePcmRender(s.c, block.data(), 480, 4, 48000, 0);
		Check(Near(block[479 * 4], std::sqrt(.5f)) && block[479 * 4 + 2] == 0, "without surround the depth doesn't matter");
		// The back pair on another device, with the processing chains: a tap carries it.
		const int zoneTap[5] = {0, 1, 0, 0};
		VpePcmSetRouting(s.c, busZone, zonePair, zoneTap, nullptr); VpePcmSetSurround(s.c, 0, 1, 1); VpePcmTapAttach(s.c, 0, 1);
		{
			// A reserved zone keeps its channels on its output while its buses play elsewhere, and only rolling splits here.
			const int reserved[5] = {0, 0, 1, 0, 0}, pairs[5] = {0, 1, 3, 0, 0};
			VpePcmSetRouting(s.c, busZone, pairs, none, reserved);
			Check(VpePcmOutputChannels(s.c, -1) == 8, "a reserved zone counts as channels of its output");
			VpePcmSetRouting(s.c, busZone, pairs, none, nullptr);
			Check(VpePcmOutputChannels(s.c, -1) == 4, "an unreserved zone without buses doesn't");
			VpePcmSetRouting(s.c, busZone, zonePair, zoneTap, nullptr);
		}
		Check(VpePcmPrepareDsp(s.c, 48000) == 1 && VpePcmOutputChannels(s.c, -1) == 2 && VpePcmOutputChannels(s.c, 0) == 4, "back pair on a tap");
		std::array<float, 480 * 2> out{}; std::array<float, 480 * 4> other{};
		for (int i = 0; i < 6; ++i) VpePcmRender(s.c, out.data(), 480, 2, 48000, 0);
		VpePcmTapRender(s.c, 0, other.data(), 480, 4);
		Check(Near(out[959], .5f) && Near(other[479 * 4 + 2], .5f) && Near(other[479 * 4 + 3], .5f) && other[479 * 4] == 0, "the back pair plays through its own chain on the other device");
		VpePcmPreview(s.c, 7, 1);
		bool heard = false, quiet = true;
		for (int i = 0; i < 100; ++i) {
			VpePcmRender(s.c, out.data(), 480, 2, 48000, 1); VpePcmTapRender(s.c, 0, other.data(), 480, 4);
			for (float value : other) heard = heard || value != 0;
			if (i > 0) for (float value : out) quiet = quiet && value == 0; // the first paused block still holds the limiter's 1 ms of delay
		}
		Check(heard && quiet, "the back pair's test noise plays on the back pair only");
	}
	for (double drift : {1.001, .999}) {
		// Two devices whose clocks differ by 0.1% for a minute: the tap's drift compensation holds the queue.
		Session s; const std::array<float, 2> b{{.1f, .3f}};
		VpePcmPlay(s.c, VpePcmRegisterClip(s.c, b.data(), 1, 2, 48000), 2, 1, 1, 0, 1);
		const int busZone[7] = {0, 0, 1, 0, 0, 0, 0}, zonePair[5] = {0, 0, 0, 0}, zoneTap[5] = {0, 1, 0, 0};
		VpePcmSetRouting(s.c, busZone, zonePair, zoneTap, nullptr); VpePcmTapAttach(s.c, 0, 1);
		std::array<float, 480 * 2> out{}, other{}; std::array<float, 5> m{};
		double due = 0; bool steady = true;
		for (int period = 0; period < 6000; ++period) {
			for (due += drift; due >= 1; due -= 1) VpePcmRender(s.c, out.data(), 480, 2, 48000, 0);
			VpePcmTapRender(s.c, 0, other.data(), 480, 2);
			if (period > 100) steady = steady && Near(other[0], .1f) && Near(other[959], .3f);
		}
		VpePcmTapMetrics(s.c, 0, m.data(), 5);
		Check(m[2] == 0 && m[3] == 0 && m[4] == 0, "tap drift compensation runs without underflows, overflows or drops");
		Check(steady, "tap drift compensation never interrupts the signal");
	}
	{
		Check(VpePcmOutputOpen(nullptr, 48000, 0, 0, 0, nullptr, -1) == nullptr, "an output on a device needs a graph");
		Session s; Check(VpePcmOutputOpen(s.c, 48000, 0, 0, 0, nullptr, 4) == nullptr, "an output plays tap 0 to 3 or renders");
		Check(VpePcmOutputOpen(s.c, 48000, 0, 1, 8192, nullptr, 0) == nullptr, "a tap output is shared mode only");
		// Needs real playback devices: --live-routing [part of a second device's name] [its pair] [seconds] [part of the
		// rendering device's name, which then plays a higher tone on that pair too]. Without a name it lists them.
		if (argc > 1 && std::string(argv[1]) == "--live-routing") {
			std::vector<char> list(static_cast<size_t>(VpePcmDeviceList(nullptr, 0)));
			Check(!list.empty() && VpePcmDeviceList(list.data(), static_cast<int>(list.size())) == static_cast<int>(list.size()), "device list");
			std::printf("playback devices (id, name, channels, default):\n%s", list.data());
			std::string second, main;
			for (std::string rest = list.data(); argc > 2 && !rest.empty();) {
				const auto end = rest.find('\n'); const auto line = rest.substr(0, end); rest = end == std::string::npos ? "" : rest.substr(end + 1);
				if (line.find(argv[2]) != std::string::npos) second = line.substr(0, line.find('\t'));
				if (argc > 5 && line.find(argv[5]) != std::string::npos) main = line.substr(0, line.find('\t'));
			}
			if (!second.empty()) {
				std::vector<float> tone(48000 * 2); for (int i = 0; i < 48000; ++i) tone[i * 2] = tone[i * 2 + 1] = .05f * std::sin(i * 6.2831853f * 440 / 48000);
				const int clip = VpePcmRegisterClip(s.c, tone.data(), 48000, 2, 48000);
				const int pair = argc > 3 ? std::atoi(argv[3]) : 0;
				const int busZone[7] = {0, 0, 1, 0, 0, 0, 0}, zonePair[5] = {main.empty() ? 0 : pair, pair, 0, 0}, zoneTap[5] = {0, 1, 0, 0};
				VpePcmSetRouting(s.c, busZone, zonePair, zoneTap, nullptr);
				void* first = VpePcmOutputOpen(s.c, 48000, 0, 0, 0, main.empty() ? nullptr : main.c_str(), -1);
				if (!main.empty()) VpePcmPlay(s.c, clip, 0, 1, 1.5f, 0, 1);
				void* other = VpePcmOutputOpen(s.c, 48000, 0, 0, 0, second.c_str(), 0);
				Check(first != nullptr && other != nullptr, "live outputs open on two devices");
				VpePcmPlay(s.c, clip, 2, 1, 1, 0, 1);
				// New streams underrun while the Windows engine settles: judge the tap after that.
				std::array<float, 13> a{}, b{}; std::array<float, 5> t{}, settled{};
				std::this_thread::sleep_for(std::chrono::seconds(2)); VpePcmTapMetrics(s.c, 0, settled.data(), 5);
				std::this_thread::sleep_for(std::chrono::seconds(argc > 4 ? std::atoi(argv[4]) : 3));
				VpePcmOutputMetrics(first, a.data(), 13); VpePcmOutputMetrics(other, b.data(), 13); VpePcmTapMetrics(s.c, 0, t.data(), 5);
				std::printf("rendering output: state %.0f, callbacks %.0f, period %.2f ms, underruns %.0f\n", a[0], a[1], a[2], a[6]);
				std::printf("second output:    state %.0f, callbacks %.0f, period %.2f ms, queued %.2f ms, underruns %.0f\n", b[0], b[1], b[2], b[4], b[6]);
				std::printf("tap: queued %.0f frames (%.1f ms), steered to %.0f, underflows %.0f, overflows %.0f, drops %.0f\n", t[0], t[0] / 48, t[1], t[2], t[3], t[4]);
				Check(a[0] == 1 && b[0] == 1 && b[1] > 10, "both live outputs keep playing");
				Check(t[2] == settled[2] && t[3] == settled[3] && t[4] == settled[4], "the live tap holds its buffer once the streams settled");
				VpePcmOutputDestroy(other); VpePcmOutputDestroy(first);
			}
		}
	}
	{
		using Outcome = vpe::ExclusivePace::Outcome;
		// Healthy 3 ms (144f @ 48 kHz) exclusive stream stays on pace.
		vpe::ExclusivePace pace{}; pace.Reset(48000, 144);
		bool tripped = false, healthy = false;
		for (int i = 0; i < 700; ++i) {
			const auto o = pace.Observe(i * 0.003, 144);
			tripped = tripped || o == Outcome::OffPace;
			healthy = healthy || o == Outcome::Healthy;
		}
		Check(!tripped && healthy, "healthy 3 ms exclusive stream stays on pace and reports healthy windows");

		// Healthy 10 ms (480f @ 48 kHz) stream with alternating 8 ms / 12 ms USB jitter stays on pace.
		pace.Reset(48000, 480); tripped = false; double t = 0;
		for (int i = 0; i < 200; ++i) { t += (i % 2 == 0) ? 0.008 : 0.012; tripped = tripped || pace.Observe(t, 480) == Outcome::OffPace; }
		Check(!tripped, "10 ms exclusive stream with 8/12 ms wake jitter stays on pace");

		// Under-clocked 3 ms (144f) buffer waking every 4 ms (36 kHz instead of 48 kHz) trips after two windows.
		pace.Reset(48000, 144); int trips = 0; double trippedAt = 0;
		for (int i = 0; i < 250; ++i) {
			if (pace.Observe(i * 0.004, 144) == Outcome::OffPace) { ++trips; trippedAt = i * 0.004; }
		}
		Check(trips == 1 && trippedAt >= 0.45 && trippedAt <= 0.7, "under-clocked exclusive stream trips once after two windows");

		// Over-clocked exclusive stream (2x speed) trips once after two windows.
		pace.Reset(48000, 144); trips = 0;
		for (int i = 0; i < 500; ++i) if (pace.Observe(i * 0.0015, 144) == Outcome::OffPace) ++trips;
		Check(trips == 1, "over-clocked exclusive stream trips once after two windows");

		// A single transient OS stall inside one window does not trip when the next window recovers.
		pace.Reset(48000, 144); tripped = false; t = 0;
		for (int i = 0; i < 400; ++i) {
			t += (i == 40) ? 0.080 : 0.003;
			tripped = tripped || pace.Observe(t, 144) == Outcome::OffPace;
		}
		Check(!tripped, "single transient wake stall does not trip exclusive pace watchdog");

		// Large buffer (4096f @ 48 kHz, 85.3 ms) scales window to >= 16 periods and stays on pace when healthy.
		pace.Reset(48000, 4096); tripped = false;
		for (int i = 0; i < 60; ++i) tripped = tripped || pace.Observe(i * (4096.0 / 48000.0), 4096) == Outcome::OffPace;
		Check(!tripped, "large exclusive buffer stays on pace");

		// Large buffer (4096f @ 48 kHz) waking every 110 ms (~37.2 kHz) is still caught by the scaled window.
		pace.Reset(48000, 4096); trips = 0;
		for (int i = 0; i < 50; ++i) if (pace.Observe(i * 0.110, 4096) == Outcome::OffPace) ++trips;
		Check(trips == 1, "large under-clocked exclusive buffer trips after two scaled windows");

		// A bad window followed by a good window clears the streak so a later single bad window does not trip.
		pace.Reset(48000, 144); tripped = false; t = 0;
		for (int i = 0; i < 5; ++i) { t += 0.003; tripped = tripped || pace.Observe(t, 144) == Outcome::OffPace; } // warmup + start
		for (int i = 0; i < 70; ++i) { t += 0.004; tripped = tripped || pace.Observe(t, 144) == Outcome::OffPace; } // bad window (~0.28s)
		for (int i = 0; i < 95; ++i) { t += 0.003; tripped = tripped || pace.Observe(t, 144) == Outcome::OffPace; } // good window (~0.285s)
		for (int i = 0; i < 70; ++i) { t += 0.004; tripped = tripped || pace.Observe(t, 144) == Outcome::OffPace; } // single bad window again
		Check(!tripped, "good window clears off-pace streak in bad-good-bad sequence");

		// Recovery policy: 3 ms -> 10 ms -> shared when demotion is allowed.
		vpe::ExclusiveRecovery rec{}; rec.Init(true, true);
		Check(rec.DurationFor(L"devA", 0, 30000) == 30000, "initial exclusive duration uses device minimum");
		rec.OnExclusiveOpened(); rec.OnExclusiveHealthyWindow();
		Check(rec.OnOffPace(30000, 100000) == vpe::ExclusiveRecovery::Action::ReopenExclusive, "first off-pace steps up to default period");
		Check(rec.DurationFor(L"devA", 0, 30000) == 100000, "stepped-up open requests default period");
		rec.OnExclusiveOpened(); rec.OnExclusiveHealthyWindow();
		Check(rec.OnOffPace(100000, 100000) == vpe::ExclusiveRecovery::Action::DemoteShared && !rec.exclusive, "second off-pace at default period demotes to shared");

		// Recovery policy: rejected step-up with demotion disabled restores working period and stops retrying step-up.
		rec.Init(true, false);
		Check(rec.DurationFor(L"devA", 0, 30000) == 30000, "non-demoting starts at minimum");
		rec.OnExclusiveOpened(); rec.OnExclusiveHealthyWindow();
		Check(rec.OnOffPace(30000, 100000) == vpe::ExclusiveRecovery::Action::ReopenExclusive, "non-demoting attempts step-up once");
		Check(rec.DurationFor(L"devA", 0, 30000) == 100000, "step-up requests 10 ms");
		Check(rec.OnExclusiveReopenFailed(true, false, false) && rec.exclusive, "rejected step-up keeps exclusive and requests immediate rollback");
		Check(rec.DurationFor(L"devA", 0, 30000) == 30000, "rollback restores previous working period");
		rec.OnExclusiveOpened(); rec.OnExclusiveHealthyWindow();
		Check(rec.OnOffPace(30000, 100000) == vpe::ExclusiveRecovery::Action::Keep, "rejected step-up is not retried on the same device");

		// Recovery policy: endpoint loss (unresolved E_NOTFOUND) or transient resource invalidation must not demote to shared.
		rec.Init(true, true);
		Check(rec.DurationFor(L"devA", 0, 30000) == 30000, "starts on devA");
		rec.OnExclusiveOpened(); rec.OnExclusiveHealthyWindow();
		Check(rec.OnOffPace(30000, 100000) == vpe::ExclusiveRecovery::Action::ReopenExclusive, "steps up on devA");
		Check(!rec.OnExclusiveReopenFailed(false, false, false) && rec.exclusive, "unresolved endpoint loss keeps exclusive mode");
		Check(!rec.OnExclusiveReopenFailed(true, false, true) && rec.exclusive, "transient resource invalidation during step-up keeps exclusive mode");
		Check(rec.DurationFor(L"devA", 0, 30000) == 100000, "returning devA retains stepped-up floor");

		// Recovery policy: endpoint replacement before Initialize resets old pending step-up so early non-demote failures don't demote new device.
		rec.OnEndpointResolved(L"devB");
		Check(!rec.stepUpPending && rec.floor100ns == 0 && rec.exclusive, "resolving replacement endpoint clears prior pending step-up and floor");
		Check(!rec.OnExclusiveReopenFailed(false, false, false) && rec.exclusive, "early failure on replacement endpoint before Initialize keeps exclusive mode");
		Check(rec.DurationFor(L"devB", 0, 30000) == 30000, "replacement endpoint opens at its own minimum");

		// Recovery policy: stepped-up stream that stalls before completing a healthy window (even after 1 wake) demotes or rolls back.
		rec.Init(true, true);
		rec.DurationFor(L"devA", 0, 30000); rec.OnExclusiveOpened(); rec.OnExclusiveHealthyWindow();
		Check(rec.OnOffPace(30000, 100000) == vpe::ExclusiveRecovery::Action::ReopenExclusive, "steps up before startup-stall test");
		rec.DurationFor(L"devA", 0, 30000); rec.OnExclusiveOpened();
		pace.Reset(48000, 480); Check(pace.Observe(0.010, 480) == Outcome::Pending, "single startup callback does not complete a healthy window");
		Check(rec.OnExclusiveTimeout(100000, 100000) == vpe::ExclusiveRecovery::Action::Keep && rec.exclusive, "first stall before sustained playback retries once");
		rec.OnExclusiveOpened();
		pace.Reset(48000, 480); Check(pace.Observe(0.010, 480) == Outcome::Pending, "second single startup callback still pending");
		Check(rec.OnExclusiveTimeout(100000, 100000) == vpe::ExclusiveRecovery::Action::DemoteShared && !rec.exclusive, "second consecutive startup stall demotes to shared");

		// Recovery policy: exclusive-only stepped-up stream where events arrive but Fill() always fails (0 frames) rolls back on OffPace.
		rec.Init(true, false);
		rec.DurationFor(L"devA", 0, 30000); rec.OnExclusiveOpened(); rec.OnExclusiveHealthyWindow();
		Check(rec.OnOffPace(30000, 100000) == vpe::ExclusiveRecovery::Action::ReopenExclusive, "non-demoting steps up before zero-fill test");
		rec.DurationFor(L"devA", 0, 30000); rec.OnExclusiveOpened();
		pace.Reset(48000, 480); trips = 0;
		for (int i = 0; i < 80; ++i) if (pace.Observe(i * 0.010, 0) == Outcome::OffPace) ++trips;
		Check(trips == 1, "zero delivered frames trips OffPace");
		Check(rec.OnOffPace(100000, 100000) == vpe::ExclusiveRecovery::Action::ReopenExclusive && rec.exclusive && rec.stepUpRejected, "non-demoting OffPace while pending rolls back");
		Check(rec.DurationFor(L"devA", 0, 30000) == 30000, "zero-fill rollback restores previous working period");

		// Recovery policy: demotion on old default device does not lock a newly switched default device into shared mode.
		rec.Init(true, true);
		rec.DurationFor(L"old", 0, 30000); rec.OnExclusiveOpened(); rec.OnExclusiveHealthyWindow();
		Check(rec.OnOffPace(30000, 100000) == vpe::ExclusiveRecovery::Action::ReopenExclusive, "steps up on old device");
		rec.OnExclusiveOpened(); rec.OnExclusiveTimeout(100000, 100000);
		rec.OnExclusiveOpened(); Check(rec.OnExclusiveTimeout(100000, 100000) == vpe::ExclusiveRecovery::Action::DemoteShared && !rec.exclusive, "old device demotes to shared");
		rec.OnEndpointResolved(L"replacement");
		Check(rec.exclusive && rec.floor100ns == 0 && !rec.stepUpPending, "switching to replacement default restores exclusive attempt");
		Check(rec.DurationFor(L"replacement", 0, 30000) == 30000, "replacement default starts at its own minimum");

		// Recovery policy: recurring timeouts after a single healthy window escalate instead of reopening forever.
		rec.Init(true, true);
		rec.DurationFor(L"devA", 0, 30000); rec.OnExclusiveOpened(); rec.OnExclusiveHealthyWindow();
		Check(rec.OnExclusiveTimeout(30000, 100000) == vpe::ExclusiveRecovery::Action::Keep && rec.exclusive, "first timeout after one healthy window retries once");
		rec.OnExclusiveOpened(); rec.OnExclusiveHealthyWindow();
		Check(rec.OnExclusiveTimeout(30000, 100000) == vpe::ExclusiveRecovery::Action::ReopenExclusive && rec.floor100ns == 100000, "second recurring timeout after brief healthy window steps up");

		// Recovery policy: sustained uninterrupted playback clears stall history so a later isolated timeout retries.
		rec.Init(true, true);
		rec.DurationFor(L"devA", 0, 100000); rec.OnExclusiveOpened();
		Check(rec.OnExclusiveTimeout(100000, 100000) == vpe::ExclusiveRecovery::Action::Keep && rec.exclusive, "isolated timeout retries");
		rec.OnExclusiveOpened();
		for (int i = 0; i < vpe::ExclusiveRecovery::HealthyWindowsToClearStall; ++i) rec.OnExclusiveHealthyWindow();
		Check(rec.OnExclusiveTimeout(100000, 100000) == vpe::ExclusiveRecovery::Action::Keep && rec.exclusive, "timeout after sustained uninterrupted playback retries again instead of demoting");

		// Recovery policy: actual device loss clears timeout streak so a single timeout after returning does not demote.
		rec.Init(true, true);
		rec.DurationFor(L"devA", 0, 100000); rec.OnExclusiveOpened();
		Check(rec.OnExclusiveTimeout(100000, 100000) == vpe::ExclusiveRecovery::Action::Keep && rec.exclusive, "first timeout before device loss retries");
		rec.OnExclusiveOpened(); rec.OnDeviceLost();
		rec.OnExclusiveOpened();
		Check(rec.OnExclusiveTimeout(100000, 100000) == vpe::ExclusiveRecovery::Action::Keep && rec.exclusive, "timeout after intervening device loss does not immediately demote");

		Check(VpePcmOutputIsExclusive(nullptr) == -1, "null output handle reports -1 exclusive state");
	}
	std::printf("Passed %d PCM renderer checks\n",checks);
}
