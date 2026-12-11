// Visual Pinball Engine. Copyright (C) 2026 freezy and VPE Team.
// SPDX-License-Identifier: MIT
#pragma once

#include <algorithm>
#include <cstdint>
#include <string>

namespace vpe {

// Watches an event-driven WASAPI exclusive stream's actual frame delivery rate against wall time.
// Some USB audio drivers accept a minimum period (e.g. 3 ms / 144 frames) in Initialize() but still
// only fire events on a coarser hardware cadence (e.g. 4 ms or 11 ms), draining audio far too slowly
// and forcing live streams to repeatedly drop frames to catch up. Two consecutive off-pace windows
// signal that the stream should step up to a larger period (or demote to shared mode).
struct ExclusivePace {
	static constexpr int WarmupCallbacks = 4;
	static constexpr double MinWindowSeconds = 0.25;
	static constexpr int BadWindowLimit = 2;
	static constexpr double Tolerance = 0.08;

	enum class Outcome { Pending, Healthy, OffPace };

	int rate = 0;
	std::uint32_t periodFrames = 0;
	int warmup = 0;
	int badWindows = 0;
	double windowStart = 0;
	std::uint64_t windowFrames = 0;
	bool started = false;
	bool disabled = false;

	void Reset(int sampleRate, std::uint32_t bufferFrames)
	{
		rate = sampleRate;
		periodFrames = bufferFrames;
		warmup = WarmupCallbacks;
		badWindows = 0;
		windowStart = 0;
		windowFrames = 0;
		started = false;
		disabled = sampleRate <= 0 || bufferFrames == 0;
	}

	void Disable() { disabled = true; }

	// Records one completed exclusive callback at monotonic time `nowSeconds` delivering `frames` frames.
	// Returns Healthy after each on-pace window, or OffPace once two consecutive windows miss rate by > Tolerance.
	Outcome Observe(double nowSeconds, std::uint32_t frames)
	{
		if (disabled) return Outcome::Pending;
		if (warmup > 0) {
			--warmup;
			return Outcome::Pending;
		}
		if (!started) {
			windowStart = nowSeconds;
			windowFrames = 0;
			started = true;
			return Outcome::Pending;
		}
		windowFrames += frames;
		const double elapsed = nowSeconds - windowStart;
		if (elapsed < 0) {
			windowStart = nowSeconds;
			windowFrames = 0;
			return Outcome::Pending;
		}
		// Ensure at least 16 periods per window so one-period quantization stays under Tolerance even for large buffers.
		const double minWindow = std::max(MinWindowSeconds, 16.0 * periodFrames / rate);
		if (elapsed < minWindow) return Outcome::Pending;
		const double expected = rate * elapsed;
		const double margin = std::max(expected * Tolerance, static_cast<double>(periodFrames) * 1.1);
		const double actual = static_cast<double>(windowFrames);
		const bool offPace = actual < expected - margin || actual > expected + margin;
		windowStart = nowSeconds;
		windowFrames = 0;
		if (offPace) {
			if (++badWindows >= BadWindowLimit) {
				disabled = true;
				return Outcome::OffPace;
			}
			return Outcome::Pending;
		}
		badWindows = 0;
		return Outcome::Healthy;
	}
};

// Monotonic recovery policy for an exclusive WASAPI stream whose driver does not clock the opened period at rate
// or fails to sustain playback. Steps up at most once per endpoint to max(defaultPeriod, 10 ms); a stepped-up
// stream remains pending until it completes its first healthy pacing window. If it fails, stalls before sustaining
// playback, or trips off-pace while pending, demotes to shared mode when allowed or rolls back to the working
// period without looping when demotion is disabled.
struct ExclusiveRecovery {
	static constexpr std::int64_t SafePeriod100ns = 100000; // 10 ms
	static constexpr int UnhealthyTimeoutLimit = 2;

	enum class Action { Keep, ReopenExclusive, DemoteShared };

	bool requestedExclusive = false;
	bool exclusive = false;
	bool demote = false;
	std::int64_t floor100ns = 0;
	bool stepUpPending = false;
	bool stepUpRejected = false;
	bool sustained = false;
	int unhealthyTimeouts = 0;
	std::wstring trackedDevice;

	void Init(bool isExclusive, bool allowDemote)
	{
		requestedExclusive = isExclusive;
		exclusive = isExclusive;
		demote = allowDemote;
		floor100ns = 0;
		stepUpPending = false;
		stepUpRejected = false;
		sustained = false;
		unhealthyTimeouts = 0;
		trackedDevice.clear();
	}

	// Resets endpoint-scoped recovery state as soon as a different endpoint is resolved.
	void OnEndpointResolved(const std::wstring& deviceId)
	{
		if (deviceId != trackedDevice) {
			trackedDevice = deviceId;
			exclusive = requestedExclusive;
			floor100ns = 0;
			stepUpPending = false;
			stepUpRejected = false;
			sustained = false;
			unhealthyTimeouts = 0;
		}
	}

	std::int64_t DurationFor(const std::wstring& deviceId, std::int64_t requested100ns, std::int64_t minimum100ns)
	{
		OnEndpointResolved(deviceId);
		const std::int64_t base = requested100ns > 0 ? requested100ns : minimum100ns;
		return std::max(std::max(base, minimum100ns), floor100ns);
	}

	void OnExclusiveOpened()
	{
		sustained = false;
	}

	void OnExclusiveHealthyWindow()
	{
		sustained = true;
		unhealthyTimeouts = 0;
		stepUpPending = false;
	}

	Action FailPendingStepUp()
	{
		stepUpPending = false;
		unhealthyTimeouts = 0;
		if (demote) {
			exclusive = false;
			return Action::DemoteShared;
		}
		floor100ns = 0;
		stepUpRejected = true;
		return Action::ReopenExclusive;
	}

	Action OnOffPace(std::int64_t actualDuration100ns, std::int64_t defaultPeriod100ns)
	{
		if (!exclusive) return Action::Keep;
		if (stepUpPending) return FailPendingStepUp();
		const std::int64_t fallback = std::max(defaultPeriod100ns, SafePeriod100ns);
		if (!stepUpRejected && actualDuration100ns < fallback && floor100ns < fallback) {
			floor100ns = fallback;
			stepUpPending = true;
			unhealthyTimeouts = 0;
			return Action::ReopenExclusive;
		}
		if (demote) {
			exclusive = false;
			unhealthyTimeouts = 0;
			return Action::DemoteShared;
		}
		return Action::Keep;
	}

	// Called when an open exclusive stream hits WAIT_TIMEOUT.
	// If consecutive opens stall before completing a single healthy window, escalate or roll back instead of looping.
	Action OnExclusiveTimeout(std::int64_t actualDuration100ns, std::int64_t defaultPeriod100ns)
	{
		if (!exclusive || sustained) return Action::Keep;
		if (++unhealthyTimeouts < UnhealthyTimeoutLimit) return Action::Keep;
		unhealthyTimeouts = 0;
		if (stepUpPending) return FailPendingStepUp();
		return OnOffPace(actualDuration100ns, defaultPeriod100ns);
	}

	// Returns true when the caller should retry immediately (demoted to shared or rolled back after a rejected step-up).
	// `attemptedStepUp` is true only when OpenExclusive actually attempted Initialize() with the stepped-up period on the tracked endpoint.
	bool OnExclusiveReopenFailed(bool attemptedStepUp, bool standardDemoteError, bool transientError)
	{
		if (!exclusive) return false;
		if (attemptedStepUp && stepUpPending && !transientError) {
			FailPendingStepUp();
			return true;
		}
		if (demote && standardDemoteError) {
			exclusive = false;
			stepUpPending = false;
			unhealthyTimeouts = 0;
			return true;
		}
		return false;
	}
};

}
