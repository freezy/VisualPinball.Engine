// Visual Pinball Engine. Copyright (C) 2026 freezy and VPE Team.
// SPDX-License-Identifier: MIT

// Low-latency device output for the central PCM graph. On Windows, an event-driven WASAPI shared-mode
// stream renders the graph on its own MMCSS thread and keeps only one engine period plus a small margin
// queued, instead of going through Unity's mixer ring and FMOD's own WASAPI buffer. Other platforms
// report no output, so the managed side keeps Unity's carrier.
//
// One output renders the graph, on the default device or a chosen one. More outputs on other devices each play
// a tap of the graph (the zones routed to that device) on their own clock. An output whose zones use more than
// the first stereo pair opens the device with all of its channels.

#include "PcmRenderer.h"
#include "ExclusivePace.h"
#include <algorithm>
#include <array>
#include <atomic>
#include <cstring>
#include <vector>

namespace {
enum Metric { State, Callbacks, PeriodMs, BufferMs, QueuedMs, MarginMs, Glitches, Reopens, LastError, Rate, FirstUnderrunS, LastUnderrunS, MaxWakeGapMs, MetricCount };
[[maybe_unused]] std::atomic<unsigned> lastCreateError{0}; // HRESULT of the last create that failed to open a device
}

#if defined(_WIN32)
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <mmdeviceapi.h>
#include <audioclient.h>
#include <avrt.h>
#include <ksmedia.h>
#include <string>
#include <thread>

namespace {
template <typename T> void Release(T*& value) { if (value) { value->Release(); value = nullptr; } }

enum class Sample { Float32, Int32, Int24, Int16 };

struct Stream {
	IAudioClient* client = nullptr;
	IAudioRenderClient* render = nullptr;
	std::wstring device;
	UINT32 bufferFrames = 0, periodFrames = 0;
	REFERENCE_TIME defaultPeriod = 0, actualDuration = 0;
	WORD channels = 2;
	DWORD channelMask = SPEAKER_FRONT_LEFT | SPEAKER_FRONT_RIGHT;
	Sample sample = Sample::Float32; // exclusive streams use the device's own format
	std::vector<float> convert;
	void Close() {
		if (client) client->Stop();
		Release(render); Release(client); device.clear(); bufferFrames = periodFrames = 0; defaultPeriod = actualDuration = 0;
	}
};

WAVEFORMATEXTENSIBLE Format(int rate, WORD container, WORD valid, bool floating, WORD channels, DWORD mask)
{
	WAVEFORMATEXTENSIBLE format{};
	format.Format.wFormatTag = WAVE_FORMAT_EXTENSIBLE;
	format.Format.nChannels = channels;
	format.Format.nSamplesPerSec = static_cast<DWORD>(rate);
	format.Format.wBitsPerSample = container;
	format.Format.nBlockAlign = static_cast<WORD>(channels * container / 8);
	format.Format.nAvgBytesPerSec = static_cast<DWORD>(rate) * format.Format.nBlockAlign;
	format.Format.cbSize = sizeof(WAVEFORMATEXTENSIBLE) - sizeof(WAVEFORMATEX);
	format.Samples.wValidBitsPerSample = valid;
	format.dwChannelMask = mask;
	format.SubFormat = floating ? KSDATAFORMAT_SUBTYPE_IEEE_FLOAT : KSDATAFORMAT_SUBTYPE_PCM;
	return format;
}

void Convert(const float* from, BYTE* to, size_t samples, Sample sample)
{
	for (size_t i = 0; i < samples; ++i) {
		const float value = std::clamp(from[i], -1.f, 1.f);
		switch (sample) {
			case Sample::Int32: reinterpret_cast<int*>(to)[i] = static_cast<int>(value * 2147483647.0); break;
			case Sample::Int24: { const int v = static_cast<int>(value * 8388607); to[3 * i] = static_cast<BYTE>(v); to[3 * i + 1] = static_cast<BYTE>(v >> 8); to[3 * i + 2] = static_cast<BYTE>(v >> 16); break; }
			case Sample::Int16: reinterpret_cast<short*>(to)[i] = static_cast<short>(value * 32767); break;
			default: break;
		}
	}
}

struct Output {
	void* context = nullptr;
	int rate = 0;
	int tap = -1; // -1 renders the graph; 0..3 plays that tap of it and never renders
	std::wstring wanted; // endpoint id, or empty to play on the default device and follow it
	vpe::ExclusiveRecovery recovery{}; // render thread only: exclusive/demotion/step-up state
	UINT32 requestedFrames = 0; // exclusive period in frames, 0 for the device's minimum
	vpe::ExclusivePace pace{}; // render thread only: detects under- or over-clocked exclusive periods
	std::atomic<int> activeExclusive{2}; // 1 while playing exclusively, 0 while shared, 2 while no endpoint is open
	std::atomic<int> paused{0};
	std::atomic<int> opened{0}; // 1 when the first device open succeeded, -1 when it failed
	std::atomic<unsigned> error{0}; // last failing HRESULT, exact (the float metric rounds it)
	std::array<std::atomic<float>, MetricCount> metrics{};
	HANDLE stop = nullptr, ready = nullptr;
	std::thread thread;
	UINT32 margin = 0; // render thread only: frames kept queued beyond one engine period
	LARGE_INTEGER frequency{}, started{}, lastWake{};
	double Seconds(const LARGE_INTEGER& from, const LARGE_INTEGER& to) const { return double(to.QuadPart - from.QuadPart) / frequency.QuadPart; }
	int warmup = 0; // render thread only: callbacks left before underruns count (the engine drains the prefill on start)
	int settle = 0; // render thread only: callbacks left before underruns widen the margin (new streams underrun while the engine settles)

	void Set(Metric metric, float value) { metrics[metric].store(value, std::memory_order_relaxed); }
	void Add(Metric metric) { metrics[metric].store(metrics[metric].load(std::memory_order_relaxed) + 1, std::memory_order_relaxed); }
	float Ms(UINT32 frames) const { return 1000.f * frames / rate; }

	void Render(float* data, int frames, int channels)
	{
		if (tap < 0) VpePcmRender(context, data, frames, channels, rate, paused.load(std::memory_order_relaxed));
		else VpePcmTapRender(context, tap, data, frames, channels);
	}

	static bool IsDeviceLostError(HRESULT hr)
	{
		return hr == AUDCLNT_E_DEVICE_INVALIDATED || hr == AUDCLNT_E_RESOURCES_INVALIDATED || hr == AUDCLNT_E_SERVICE_NOT_RUNNING || hr == AUDCLNT_E_ENDPOINT_CREATE_FAILED;
	}

	HRESULT Fill(Stream& stream, UINT32 frames)
	{
		if (frames == 0) return S_OK;
		BYTE* data = nullptr;
		HRESULT hr = stream.render->GetBuffer(frames, &data);
		if (FAILED(hr)) return hr;
		if (stream.sample == Sample::Float32) {
			Render(reinterpret_cast<float*>(data), static_cast<int>(frames), stream.channels);
		} else {
			stream.convert.resize(static_cast<size_t>(frames) * stream.channels);
			Render(stream.convert.data(), static_cast<int>(frames), stream.channels);
			Convert(stream.convert.data(), data, stream.convert.size(), stream.sample);
		}
		hr = stream.render->ReleaseBuffer(frames, 0);
		if (SUCCEEDED(hr)) Add(Callbacks);
		return hr;
	}

	HRESULT Open(IMMDeviceEnumerator* enumerator, HANDLE wake, Stream& stream, bool& attemptedStepUp)
	{
		attemptedStepUp = false;
		IMMDevice* device = nullptr;
		HRESULT hr = wanted.empty() ? enumerator->GetDefaultAudioEndpoint(eRender, eConsole, &device) : enumerator->GetDevice(wanted.c_str(), &device);
		if (SUCCEEDED(hr)) {
			LPWSTR id = nullptr;
			if (SUCCEEDED(device->GetId(&id))) { stream.device = id; CoTaskMemFree(id); }
			recovery.OnEndpointResolved(stream.device);
			hr = device->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, reinterpret_cast<void**>(&stream.client));
		}
		stream.channels = 2; stream.channelMask = SPEAKER_FRONT_LEFT | SPEAKER_FRONT_RIGHT;
		if (SUCCEEDED(hr) && VpePcmOutputChannels(context, tap) > 2) {
			// Zones beyond the first pair need the device's own layout: a stereo stream would be spread over its
			// speakers by Windows. A device with fewer channels keeps the stereo stream, and those zones play on it.
			WAVEFORMATEX* mix = nullptr;
			if (SUCCEEDED(stream.client->GetMixFormat(&mix)) && mix) {
				if (mix->nChannels > 2 && mix->nChannels <= 16) {
					stream.channels = mix->nChannels;
					stream.channelMask = mix->wFormatTag == WAVE_FORMAT_EXTENSIBLE && mix->cbSize >= 22 ? reinterpret_cast<WAVEFORMATEXTENSIBLE*>(mix)->dwChannelMask : 0;
					if (!stream.channelMask) stream.channelMask = (1u << mix->nChannels) - 1;
				}
				CoTaskMemFree(mix);
			}
		}
		if (tap >= 0) VpePcmTapAttach(context, tap, 1); // start at the newest audio, also after a lost device
		if (recovery.exclusive) {
			if (SUCCEEDED(hr)) hr = OpenExclusive(device, wake, stream, attemptedStepUp);
			if (device) device->Release();
			if (FAILED(hr)) { stream.Close(); Set(LastError, static_cast<float>(static_cast<unsigned>(hr))); error.store(static_cast<unsigned>(hr)); return hr; }
			recovery.OnExclusiveOpened();
			activeExclusive.store(1, std::memory_order_release);
			Set(PeriodMs, Ms(stream.periodFrames)); Set(BufferMs, Ms(stream.bufferFrames)); Set(QueuedMs, Ms(stream.bufferFrames)); Set(MarginMs, 0);
			return hr;
		}
		if (device) device->Release();
		// Float at the graph's rate; Windows converts to the engine's mix format when they differ.
		auto format = Format(rate, 32, 32, true, stream.channels, stream.channelMask);
		stream.sample = Sample::Float32;
		REFERENCE_TIME period = 0, minimum = 0;
		if (SUCCEEDED(hr)) hr = stream.client->GetDevicePeriod(&period, &minimum);
		if (SUCCEEDED(hr)) hr = stream.client->Initialize(AUDCLNT_SHAREMODE_SHARED,
			AUDCLNT_STREAMFLAGS_EVENTCALLBACK | AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY | AUDCLNT_STREAMFLAGS_NOPERSIST,
			0, 0, &format.Format, nullptr);
		if (SUCCEEDED(hr)) hr = stream.client->SetEventHandle(wake);
		if (SUCCEEDED(hr)) hr = stream.client->GetBufferSize(&stream.bufferFrames);
		if (SUCCEEDED(hr)) hr = stream.client->GetService(__uuidof(IAudioRenderClient), reinterpret_cast<void**>(&stream.render));
		if (SUCCEEDED(hr)) {
			stream.periodFrames = static_cast<UINT32>((period * rate + 9999999) / 10000000);
			// 3 ms beyond the period absorbs wake-up jitter; underruns widen it (see Run).
			margin = std::min(static_cast<UINT32>(rate * 3 / 1000), stream.bufferFrames > stream.periodFrames ? stream.bufferFrames - stream.periodFrames : 0);
			hr = Fill(stream, std::min(stream.bufferFrames, stream.periodFrames + margin));
			warmup = 4; settle = stream.periodFrames ? static_cast<int>(2 * rate / stream.periodFrames) : 0; lastWake.QuadPart = 0;
			if (SUCCEEDED(hr)) hr = stream.client->Start();
		}
		if (FAILED(hr)) { stream.Close(); Set(LastError, static_cast<float>(static_cast<unsigned>(hr))); error.store(static_cast<unsigned>(hr)); return hr; }
		activeExclusive.store(0, std::memory_order_release);
		Set(PeriodMs, Ms(stream.periodFrames)); Set(BufferMs, Ms(stream.bufferFrames)); Set(MarginMs, Ms(margin));
		return hr;
	}

	// Exclusive mode: the device's own format at the graph's rate, one period per buffer, no Windows mixing.
	HRESULT OpenExclusive(IMMDevice* device, HANDLE wake, Stream& stream, bool& attemptedStepUp)
	{
		struct Candidate { WORD container, valid; bool floating; Sample sample; };
		const Candidate candidates[] = { { 32, 32, true, Sample::Float32 }, { 32, 24, false, Sample::Int32 }, { 32, 32, false, Sample::Int32 }, { 24, 24, false, Sample::Int24 }, { 16, 16, false, Sample::Int16 } };
		WAVEFORMATEXTENSIBLE format{};
		bool found = false;
		for (const auto& candidate : candidates) {
			format = Format(rate, candidate.container, candidate.valid, candidate.floating, stream.channels, stream.channelMask);
			const HRESULT supported = stream.client->IsFormatSupported(AUDCLNT_SHAREMODE_EXCLUSIVE, &format.Format, nullptr);
			if (supported == S_OK) { stream.sample = candidate.sample; found = true; break; }
			// a device that went away is no verdict on its formats: the caller retries instead of giving up on exclusive
			if (IsDeviceLostError(supported)) return supported;
		}
		if (!found) return AUDCLNT_E_UNSUPPORTED_FORMAT;
		REFERENCE_TIME period = 0, minimum = 0;
		HRESULT hr = stream.client->GetDevicePeriod(&period, &minimum);
		if (FAILED(hr)) return hr;
		const REFERENCE_TIME requested = requestedFrames ? static_cast<REFERENCE_TIME>(10000000.0 * requestedFrames / rate + .5) : 0;
		REFERENCE_TIME duration = recovery.DurationFor(stream.device, requested, minimum);
		attemptedStepUp = recovery.stepUpPending && recovery.floor100ns > 0 && duration == recovery.floor100ns;
		hr = stream.client->Initialize(AUDCLNT_SHAREMODE_EXCLUSIVE, AUDCLNT_STREAMFLAGS_EVENTCALLBACK | AUDCLNT_STREAMFLAGS_NOPERSIST, duration, duration, &format.Format, nullptr);
		if (hr == AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED) {
			// The driver wants a period that is a whole number of its own blocks: retry with the aligned size.
			UINT32 aligned = 0;
			hr = stream.client->GetBufferSize(&aligned);
			if (SUCCEEDED(hr) && aligned > 0) {
				Release(stream.client);
				hr = device->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, reinterpret_cast<void**>(&stream.client));
				duration = static_cast<REFERENCE_TIME>(10000000.0 * aligned / rate + .5);
				if (SUCCEEDED(hr)) hr = stream.client->Initialize(AUDCLNT_SHAREMODE_EXCLUSIVE, AUDCLNT_STREAMFLAGS_EVENTCALLBACK | AUDCLNT_STREAMFLAGS_NOPERSIST, duration, duration, &format.Format, nullptr);
			} else if (SUCCEEDED(hr)) {
				hr = AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED;
			}
		}
		if (SUCCEEDED(hr)) hr = stream.client->SetEventHandle(wake);
		if (SUCCEEDED(hr)) hr = stream.client->GetBufferSize(&stream.bufferFrames);
		if (SUCCEEDED(hr)) hr = stream.client->GetService(__uuidof(IAudioRenderClient), reinterpret_cast<void**>(&stream.render));
		if (SUCCEEDED(hr)) {
			stream.periodFrames = stream.bufferFrames;
			stream.defaultPeriod = period;
			stream.actualDuration = static_cast<REFERENCE_TIME>(10000000.0 * stream.bufferFrames / rate + .5);
			pace.Reset(rate, stream.bufferFrames);
			hr = Fill(stream, stream.bufferFrames);
			warmup = 0; settle = 0; lastWake.QuadPart = 0;
			if (SUCCEEDED(hr)) hr = stream.client->Start();
		}
		return hr;
	}

	static bool DefaultChanged(IMMDeviceEnumerator* enumerator, const std::wstring& current)
	{
		IMMDevice* device = nullptr;
		if (FAILED(enumerator->GetDefaultAudioEndpoint(eRender, eConsole, &device))) return true;
		LPWSTR id = nullptr; bool changed = true;
		if (SUCCEEDED(device->GetId(&id))) { changed = current != id; CoTaskMemFree(id); }
		device->Release();
		return changed;
	}

	void Run()
	{
		QueryPerformanceFrequency(&frequency); QueryPerformanceCounter(&started);
		const HRESULT com = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
		DWORD task = 0;
		HANDLE mmcss = AvSetMmThreadCharacteristicsW(L"Pro Audio", &task);
		HANDLE wake = CreateEventW(nullptr, FALSE, FALSE, nullptr);
		IMMDeviceEnumerator* enumerator = nullptr;
		HRESULT hr = wake ? CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_ALL, IID_PPV_ARGS(&enumerator)) : E_FAIL;
		Stream stream;
		bool attemptedStepUp = false;
		if (SUCCEEDED(hr)) hr = Open(enumerator, wake, stream, attemptedStepUp);
		// An output that plays a tap exists without its device too: it waits for it here, like after losing it, so
		// nobody has to open it again when the device is plugged in. The rendering output has to open, or the caller
		// renders the graph another way.
		const bool waits = tap >= 0 && enumerator != nullptr;
		if (FAILED(hr) && waits) Set(State, 2);
		opened.store(SUCCEEDED(hr) || waits ? 1 : -1, std::memory_order_release);
		SetEvent(ready);
		std::vector<float> scratch(static_cast<size_t>(rate / 100) * 2);
		auto close = [&] { activeExclusive.store(2, std::memory_order_release); stream.Close(); if (tap >= 0) VpePcmTapAttach(context, tap, 0); }; // a tap without a device is silent
		ULONGLONG nextDeviceCheck = GetTickCount64() + 1000, nextRetry = 0;
		bool running = SUCCEEDED(hr) || waits;
		while (running) {
			const ULONGLONG now = GetTickCount64();
			if (!stream.client) {
				if (now >= nextRetry) {
					bool reopenedStepUp = false;
					const HRESULT reopened = Open(enumerator, wake, stream, reopenedStepUp);
					if (SUCCEEDED(reopened)) Add(Reopens);
					else {
						const bool standardDemote = reopened == AUDCLNT_E_UNSUPPORTED_FORMAT || reopened == AUDCLNT_E_EXCLUSIVE_MODE_NOT_ALLOWED || reopened == AUDCLNT_E_DEVICE_IN_USE;
						const bool transient = IsDeviceLostError(reopened);
						if (transient) recovery.OnDeviceLost();
						if (!recovery.OnExclusiveReopenFailed(reopenedStepUp, standardDemote, transient)) nextRetry = now + 500;
					}
				}
				if (!stream.client) {
					// No device: keep the graph's clock running so one-shots finish and the ROM stream drains.
					Set(State, 2);
					if (tap >= 0) VpePcmTapAttach(context, tap, 0);
					if (WaitForSingleObject(stop, 10) == WAIT_OBJECT_0) break;
					if (tap < 0) VpePcmRender(context, scratch.data(), rate / 100, 2, rate, paused.load(std::memory_order_relaxed));
					continue;
				}
			}
			Set(State, 1);
			HANDLE handles[] = { stop, wake };
			const DWORD waitMs = recovery.exclusive ? std::max<DWORD>(200, static_cast<DWORD>(stream.actualDuration / 10000) * 3 + 50) : 200;
			const DWORD signaled = WaitForMultipleObjects(2, handles, FALSE, waitMs);
			if (signaled == WAIT_OBJECT_0) break;
			if (signaled == WAIT_TIMEOUT && recovery.exclusive) {
				recovery.OnExclusiveTimeout(stream.actualDuration, stream.defaultPeriod);
			}
			UINT32 padding = 0;
			hr = signaled == WAIT_TIMEOUT ? AUDCLNT_E_DEVICE_INVALIDATED : recovery.exclusive ? S_OK : stream.client->GetCurrentPadding(&padding);
			if (SUCCEEDED(hr) && recovery.exclusive) {
				// Each event hands over the whole period-sized buffer.
				LARGE_INTEGER wokeAt; QueryPerformanceCounter(&wokeAt);
				if (lastWake.QuadPart) metrics[MaxWakeGapMs].store(std::max(metrics[MaxWakeGapMs].load(std::memory_order_relaxed), float(1000 * Seconds(lastWake, wokeAt))), std::memory_order_relaxed);
				lastWake = wokeAt;
				const HRESULT fillHr = Fill(stream, stream.bufferFrames);
				if (IsDeviceLostError(fillHr)) {
					hr = fillHr;
				} else {
					const auto outcome = pace.Observe(Seconds(started, wokeAt), SUCCEEDED(fillHr) ? stream.bufferFrames : 0);
					if (outcome == vpe::ExclusivePace::Outcome::Healthy) {
						recovery.OnExclusiveHealthyWindow();
					} else if (outcome == vpe::ExclusivePace::Outcome::OffPace) {
						// Some drivers accept a small period in Initialize() but clock it on a coarser hardware cadence.
						// Step up once to at least the device's default period (or 10 ms), then demote to shared if allowed.
						if (recovery.OnOffPace(stream.actualDuration, stream.defaultPeriod) != vpe::ExclusiveRecovery::Action::Keep) {
							close(); nextRetry = 0;
							continue;
						}
					}
				}
			} else if (SUCCEEDED(hr)) {
				LARGE_INTEGER wokeAt; QueryPerformanceCounter(&wokeAt);
				if (lastWake.QuadPart && warmup == 0) metrics[MaxWakeGapMs].store(std::max(metrics[MaxWakeGapMs].load(std::memory_order_relaxed), float(1000 * Seconds(lastWake, wokeAt))), std::memory_order_relaxed);
				lastWake = wokeAt;
				if (settle > 0) --settle;
				if (warmup > 0) --warmup;
				else if (padding == 0) {
					// The engine drained everything we queued: count it and, once the stream settled, keep a little more queued from now on.
					Add(Glitches);
					if (metrics[FirstUnderrunS].load(std::memory_order_relaxed) == 0) Set(FirstUnderrunS, float(Seconds(started, wokeAt)));
					Set(LastUnderrunS, float(Seconds(started, wokeAt)));
					if (settle == 0) {
						const UINT32 room = stream.bufferFrames > stream.periodFrames ? stream.bufferFrames - stream.periodFrames : 0;
						margin = std::min(margin + static_cast<UINT32>(rate / 1000), room);
						Set(MarginMs, Ms(margin));
					}
				}
				const UINT32 target = std::min(stream.bufferFrames, stream.periodFrames + margin);
				const UINT32 frames = target > padding ? target - padding : 0;
				const HRESULT fillHr = Fill(stream, frames);
				if (IsDeviceLostError(fillHr)) hr = fillHr;
				else if (SUCCEEDED(fillHr)) Set(QueuedMs, Ms(padding + frames));
			}
			if (FAILED(hr) || (wanted.empty() && now >= nextDeviceCheck && DefaultChanged(enumerator, stream.device))) {
				// Device lost or the user picked another default output: follow it like Unity does.
				if (FAILED(hr)) {
					if (signaled != WAIT_TIMEOUT) recovery.OnDeviceLost();
					Set(LastError, static_cast<float>(static_cast<unsigned>(hr)));
				}
				error.store(static_cast<unsigned>(hr));
				close(); nextRetry = 0;
			}
			if (now >= nextDeviceCheck) nextDeviceCheck = now + 1000;
		}
		close();
		Release(enumerator);
		if (wake) CloseHandle(wake);
		if (mmcss) AvRevertMmThreadCharacteristics(mmcss);
		if (SUCCEEDED(com)) CoUninitialize();
		Set(State, 0);
	}
};
}

void* VpePcmOutputCreate(void* context, int rate, int paused) { return VpePcmOutputCreateEx(context, rate, paused, 0, 0); }

namespace {
void* Create(void* context, int rate, int paused, int mode, int bufferFrames, const char* deviceId, int tap, bool demote);
}
void* VpePcmOutputCreateEx(void* context, int rate, int paused, int mode, int bufferFrames) { return Create(context, rate, paused, mode, bufferFrames, nullptr, -1, false); }
void* VpePcmOutputOpen(void* context, int rate, int paused, int mode, int bufferFrames, const char* deviceId, int tap) { return Create(context, rate, paused, mode, bufferFrames, deviceId, tap, true); }

namespace {
void* Create(void* context, int rate, int paused, int mode, int bufferFrames, const char* deviceId, int tap, bool demote)
{
	if (!context || rate < 8000 || rate > 192000 || mode < 0 || mode > 1 || bufferFrames < 0 || bufferFrames > 8192 || tap < -1 || tap > 3) return nullptr;
	// A tap is sized for the periods of a shared stream; an exclusive one may ask for more at once than it holds.
	if (tap >= 0 && mode != 0) return nullptr;
	auto* output = new (std::nothrow) Output();
	if (!output) return nullptr;
	output->context = context; output->rate = rate; output->paused.store(paused ? 1 : 0); // before the prefill renders
	output->tap = tap;
	if (deviceId && *deviceId) {
		const int length = MultiByteToWideChar(CP_UTF8, 0, deviceId, -1, nullptr, 0);
		if (length <= 1) { delete output; return nullptr; }
		output->wanted.resize(static_cast<size_t>(length) - 1);
		MultiByteToWideChar(CP_UTF8, 0, deviceId, -1, output->wanted.data(), length);
	}
	output->recovery.Init(mode == 1, demote); output->activeExclusive.store(2, std::memory_order_relaxed);
	output->requestedFrames = static_cast<UINT32>(bufferFrames);
	for (auto& metric : output->metrics) metric.store(0);
	output->Set(Rate, static_cast<float>(rate));
	output->stop = CreateEventW(nullptr, TRUE, FALSE, nullptr);
	output->ready = CreateEventW(nullptr, TRUE, FALSE, nullptr);
	if (output->stop && output->ready) {
		try { output->thread = std::thread([output] { output->Run(); }); } catch (...) {}
	}
	if (output->thread.joinable()) WaitForSingleObject(output->ready, 5000);
	if (output->opened.load(std::memory_order_acquire) != 1) {
		lastCreateError.store(output->error.load() ? output->error.load() : static_cast<unsigned>(E_FAIL));
		VpePcmOutputDestroy(output); return nullptr;
	}
	return output;
}

}

void VpePcmOutputDestroy(void* handle)
{
	auto* output = static_cast<Output*>(handle);
	if (!output) return;
	if (output->stop) SetEvent(output->stop);
	if (output->thread.joinable()) output->thread.join();
	if (output->stop) CloseHandle(output->stop);
	if (output->ready) CloseHandle(output->ready);
	delete output;
}

unsigned VpePcmOutputLastError() { return lastCreateError.load(); }

void VpePcmOutputSetPaused(void* handle, int paused)
{
	if (handle) static_cast<Output*>(handle)->paused.store(paused ? 1 : 0, std::memory_order_relaxed);
}

int VpePcmOutputMetrics(void* handle, float* values, int count)
{
	if (!handle || !values || count != MetricCount) return 0;
	for (int i = 0; i < count; ++i) values[i] = static_cast<Output*>(handle)->metrics[i].load(std::memory_order_relaxed);
	return 1;
}

int VpePcmOutputIsExclusive(void* handle)
{
	return handle ? static_cast<Output*>(handle)->activeExclusive.load(std::memory_order_acquire) : -1;
}

namespace {
// PKEY_Device_FriendlyName and PKEY_AudioEngine_DeviceFormat, spelled out so no extra header defines them here.
const PROPERTYKEY FriendlyName = { { 0xa45c254e, 0xdf1c, 0x4efd, { 0x80, 0x20, 0x67, 0xd1, 0x46, 0xa8, 0x50, 0xe0 } }, 14 };
const PROPERTYKEY DeviceFormat = { { 0xf19f064d, 0x082c, 0x4e27, { 0xbc, 0x73, 0x68, 0x82, 0xa1, 0xbb, 0x8e, 0x4c } }, 0 };

std::string Utf8(const wchar_t* text)
{
	if (!text) return {};
	const int length = WideCharToMultiByte(CP_UTF8, 0, text, -1, nullptr, 0, nullptr, nullptr);
	if (length <= 1) return {};
	std::string value(static_cast<size_t>(length) - 1, '\0');
	WideCharToMultiByte(CP_UTF8, 0, text, -1, value.data(), length, nullptr, nullptr);
	for (auto& character : value) if (character == '\t' || character == '\n' || character == '\r') character = ' ';
	return value;
}
std::string Id(IMMDevice* device)
{
	LPWSTR id = nullptr; std::string value;
	if (device && SUCCEEDED(device->GetId(&id))) { value = Utf8(id); CoTaskMemFree(id); }
	return value;
}
}

int VpePcmDeviceList(char* buffer, int length)
{
	// The caller's thread may already use COM in another mode: then it is initialized, and not ours to release.
	const HRESULT com = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
	std::string list;
	IMMDeviceEnumerator* enumerator = nullptr;
	if (SUCCEEDED(CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_ALL, IID_PPV_ARGS(&enumerator)))) {
		std::string standard;
		IMMDevice* device = nullptr;
		if (SUCCEEDED(enumerator->GetDefaultAudioEndpoint(eRender, eConsole, &device))) { standard = Id(device); Release(device); }
		IMMDeviceCollection* devices = nullptr;
		UINT count = 0;
		if (SUCCEEDED(enumerator->EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE, &devices)) && SUCCEEDED(devices->GetCount(&count))) {
			for (UINT i = 0; i < count; ++i) {
				if (FAILED(devices->Item(i, &device))) continue;
				const auto id = Id(device);
				std::string name = id; int channels = 2;
				IPropertyStore* store = nullptr;
				if (SUCCEEDED(device->OpenPropertyStore(STGM_READ, &store))) {
					PROPVARIANT value; PropVariantInit(&value);
					if (SUCCEEDED(store->GetValue(FriendlyName, &value)) && value.vt == VT_LPWSTR) name = Utf8(value.pwszVal);
					PropVariantClear(&value);
					if (SUCCEEDED(store->GetValue(DeviceFormat, &value)) && value.vt == VT_BLOB && value.blob.cbSize >= sizeof(WAVEFORMATEX))
						channels = reinterpret_cast<const WAVEFORMATEX*>(value.blob.pBlobData)->nChannels;
					PropVariantClear(&value);
					Release(store);
				}
				Release(device);
				if (!id.empty()) list += id + '\t' + name + '\t' + std::to_string(channels) + '\t' + (id == standard ? '1' : '0') + '\n';
			}
		}
		Release(devices);
		Release(enumerator);
	}
	if (SUCCEEDED(com)) CoUninitialize();
	const int needed = static_cast<int>(list.size()) + 1;
	if (buffer && length >= needed) std::memcpy(buffer, list.c_str(), static_cast<size_t>(needed));
	return needed;
}

#else

void* VpePcmOutputCreate(void*, int, int) { return nullptr; }
void* VpePcmOutputCreateEx(void*, int, int, int, int) { return nullptr; }
void* VpePcmOutputOpen(void*, int, int, int, int, const char*, int) { return nullptr; }
int VpePcmDeviceList(char*, int) { return 0; }
void VpePcmOutputDestroy(void*) {}
void VpePcmOutputSetPaused(void*, int) {}
unsigned VpePcmOutputLastError() { return 0; }
int VpePcmOutputMetrics(void*, float*, int) { return 0; }
int VpePcmOutputIsExclusive(void*) { return -1; }

#endif
