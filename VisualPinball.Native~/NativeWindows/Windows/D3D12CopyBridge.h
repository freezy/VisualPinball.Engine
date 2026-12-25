// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
//
// SPDX-License-Identifier: MIT
// Licensed under MIT. See https://opensource.org/license/mit.

#pragma once
#include <Windows.h>
#include <d3d12.h>
#include <dxgi1_4.h>
#include <dcomp.h>
#include <wrl/client.h>
#include "IUnityGraphicsD3D12.h"
#include <array>
#include <memory>
#include <mutex>
#include <vector>

namespace vpnw
{
	inline constexpr char PresentationShaderSource[] = R"(
cbuffer Parameters : register(b0) { float flipY; float3 padding; };
struct Vertex { float4 position : SV_Position; float2 uv : TEXCOORD0; };
Vertex VertexMain(uint id : SV_VertexID) {
	Vertex result;
	result.uv = float2((id << 1) & 2, id & 2);
	result.position = float4(result.uv * float2(2, -2) + float2(-1, 1), 0, 1);
	return result;
}
Texture2D scene : register(t0);
SamplerState sceneSampler : register(s0);
float4 PixelMain(Vertex input) : SV_Target {
	float2 uv = input.uv;
	if (flipY != 0) uv.y = 1 - uv.y;
	return scene.Sample(sceneSampler, uv);
})";

	inline constexpr UINT64 UnsignaledFence = UINT64_MAX;

	// A source and its private GPU snapshot. Copies are submitted through Unity's state tracker.
	// The snapshot is then sampled directly by native D3D12 on the same queue after Unity flushes its workers.
	struct D3D12CopySource
	{
		Microsoft::WRL::ComPtr<ID3D12Resource> source;
		Microsoft::WRL::ComPtr<ID3D12Resource> snapshot;
		Microsoft::WRL::ComPtr<ID3D12DescriptorHeap> srvHeap;
		struct CommandSlot
		{
			Microsoft::WRL::ComPtr<ID3D12CommandAllocator> allocator;
			Microsoft::WRL::ComPtr<ID3D12GraphicsCommandList> commands;
			UINT64 fence = 0;
		};
		std::array<CommandSlot, 3> slots;
		UINT64 lastUnityFence = 0;
		UINT64 lastPresentFence = 0;
		UINT64 unsignaledEpoch = 0;
		UINT width = 0, height = 0;
		DXGI_FORMAT format = DXGI_FORMAT_UNKNOWN;
		DXGI_FORMAT resolveFormat = DXGI_FORMAT_UNKNOWN;
		bool copied = false;
		UnityGraphicsD3D12ResourceState unityState{};
		std::shared_ptr<D3D12CopySource> nextRetired;
	};

	struct D3D12SurfacePresentation
	{
		static constexpr UINT BufferCount = 2;
		static constexpr UINT SlotCount = 3;

		struct CommandSlot
		{
			Microsoft::WRL::ComPtr<ID3D12CommandAllocator> allocator;
			Microsoft::WRL::ComPtr<ID3D12GraphicsCommandList> commands;
			UINT64 fence = 0;
		};

		Microsoft::WRL::ComPtr<IDXGISwapChain3> swapChain;
		Microsoft::WRL::ComPtr<IDCompositionDevice> composition;
		Microsoft::WRL::ComPtr<IDCompositionTarget> compositionTarget;
		Microsoft::WRL::ComPtr<IDCompositionVisual> visual;
		Microsoft::WRL::ComPtr<ID3D12DescriptorHeap> rtvHeap;
		UINT rtvStride = 0;
		std::array<Microsoft::WRL::ComPtr<ID3D12Resource>, BufferCount> backBuffers;
		std::array<UINT64, BufferCount> bufferFences{};
		std::array<CommandSlot, SlotCount> slots;
		UINT width = 0, height = 0;
		UINT lastRenderedIndex = 0;
		UINT64 lastFence = 0;
		std::shared_ptr<D3D12SurfacePresentation> nextRetired;

		void DetachComposition();
		void Release();
	};

	struct D3D12RetiredBatch
	{
		Microsoft::WRL::ComPtr<ID3D12Device> device;
		Microsoft::WRL::ComPtr<IUnknown> queueIdentity;
		Microsoft::WRL::ComPtr<ID3D12Fence> unityFence;
		Microsoft::WRL::ComPtr<ID3D12Fence> presentFence;
		UINT64 nextFenceValue = 0;
		Microsoft::WRL::ComPtr<ID3D12RootSignature> rootSignature;
		Microsoft::WRL::ComPtr<ID3D12PipelineState> pipelineState;
		std::shared_ptr<D3D12CopySource> sourcesHead;
		std::shared_ptr<D3D12SurfacePresentation> presentationsHead;
		std::shared_ptr<D3D12RetiredBatch> nextBatch;
	};

	enum class D3D12PresentOutcome
	{
		Skipped,
		Rendered,
		Presented
	};

	class D3D12CopyBridge
	{
		IUnityGraphicsD3D12v7* _unity = nullptr;
		Microsoft::WRL::ComPtr<ID3D12Device> _device;
		Microsoft::WRL::ComPtr<IUnknown> _presentQueueIdentity;
		Microsoft::WRL::ComPtr<ID3D12Fence> _unityFence;
		Microsoft::WRL::ComPtr<ID3D12Fence> _presentFence;
		UINT64 _presentFenceValue = 0;
		UINT64 _maxUnityFence = 0;
		UINT64 _unsignaledEpoch = 0;
		UINT64 _recoveredEpoch = 0;
		UINT64 _recoveredFenceValue = 0;
		Microsoft::WRL::ComPtr<ID3D12RootSignature> _rootSignature;
		Microsoft::WRL::ComPtr<ID3D12PipelineState> _pipelineState;
		std::mutex _retiredMutex;
		std::shared_ptr<D3D12CopySource> _retiredSourcesHead;
		std::shared_ptr<D3D12SurfacePresentation> _retiredPresentationsHead;
		std::shared_ptr<D3D12RetiredBatch> _shutdownBatch;
		static std::shared_ptr<D3D12RetiredBatch>* RetiredBatchesHeadPtr() noexcept;
		void EnsureRetiredBatchesHead();
		static void ValidateFormatSupport(ID3D12Device* device, DXGI_FORMAT viewFormat, bool multisampled);
		void Prepare(D3D12CopySource& source);
		void CreateBackBuffers(D3D12SurfacePresentation& presentation);
		bool EnsurePresentation(std::shared_ptr<D3D12SurfacePresentation>& presentation, ID3D12CommandQueue* queue, HWND window, UINT width, UINT height);
		void StampUnsignaledRetired(UINT64 signalValue);
		void RecoverUnsignaledBatches(ID3D12CommandQueue* queue);
		bool WaitForFence(ID3D12Fence* fence, UINT64 target) const;
		void SpawnBatchReaper(const std::shared_ptr<D3D12RetiredBatch>& batch);
		void CollectRetiredBatches();
	public:
		void SetUnity(IUnityGraphicsD3D12v7* unity) { _unity = unity; }
		bool Supported() const { return _unity != nullptr; }
		bool DeviceReady() const { return _device != nullptr; }
		bool PresentationReady() const { return _pipelineState != nullptr; }
		bool DeviceHealthy() const;
		bool DeviceRemoved() const;
		ID3D12Device* Device() const { return _device.Get(); }
		void InitializeDevice(); // Render thread: no direct queue access.
		void InitializePresentation(); // Submission thread only.
		std::shared_ptr<D3D12CopySource> Source(void* nativeTexture);
		bool RecordCopy(D3D12CopySource& source);
		D3D12PresentOutcome Render(std::shared_ptr<D3D12SurfacePresentation>& presentation, HWND window,
			D3D12CopySource& source, UINT width, UINT height, bool flipY, bool present, HRESULT& lastResult);
		ID3D12CommandQueue* Queue() { return _unity ? _unity->GetCommandQueue() : nullptr; } // Submission-thread event only.
		bool UnityCompleted(UINT64 value) const;
		bool PresentCompleted(UINT64 value) const;
		void Retire(std::shared_ptr<D3D12CopySource> source);
		void RetirePresentation(std::shared_ptr<D3D12SurfacePresentation> presentation);
		int PendingResourceCount();
		int PendingPresentationCount();
		void Collect(bool allowQueueAccess = false); // Rendering/submission thread only.
		void Shutdown();
	};
}
