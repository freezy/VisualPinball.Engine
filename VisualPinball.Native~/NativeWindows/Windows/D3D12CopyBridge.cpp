// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
//
// SPDX-License-Identifier: MIT
// Licensed under MIT. See https://opensource.org/license/mit.

#include "D3D12CopyBridge.h"
#include <d3dcompiler.h>
#include <algorithm>
#include <new>
#include <sstream>
#include <stdexcept>

using Microsoft::WRL::ComPtr;

namespace vpnw
{
	namespace
	{
		void Check12(HRESULT result, const char* operation)
		{
			if (FAILED(result)) {
				std::ostringstream message;
				message << operation << " failed (HRESULT 0x" << std::hex << static_cast<UINT>(result) << ").";
				throw std::runtime_error(message.str());
			}
		}

		// Maps supported DXGI color formats to a concrete shader-sampleable 2D SRV format.
		// Explicitly allowlists standard single-plane color formats (including UNORM/SNORM/FLOAT/
		// sRGB/typeless) so packed video formats (e.g. AYUV), depth/stencil, integer, and unmapped
		// typeless formats are rejected before CreateShaderResourceView is ever invoked.
		DXGI_FORMAT TypedFormat(DXGI_FORMAT format)
		{
			switch (format) {
				case DXGI_FORMAT_R8G8B8A8_UNORM:
				case DXGI_FORMAT_R8G8B8A8_TYPELESS:
				case DXGI_FORMAT_R8G8B8A8_UNORM_SRGB: return DXGI_FORMAT_R8G8B8A8_UNORM;
				case DXGI_FORMAT_R8G8B8A8_SNORM: return DXGI_FORMAT_R8G8B8A8_SNORM;
				case DXGI_FORMAT_B8G8R8A8_UNORM:
				case DXGI_FORMAT_B8G8R8A8_TYPELESS:
				case DXGI_FORMAT_B8G8R8A8_UNORM_SRGB: return DXGI_FORMAT_B8G8R8A8_UNORM;
				case DXGI_FORMAT_B8G8R8X8_UNORM:
				case DXGI_FORMAT_B8G8R8X8_TYPELESS:
				case DXGI_FORMAT_B8G8R8X8_UNORM_SRGB: return DXGI_FORMAT_B8G8R8X8_UNORM;
				case DXGI_FORMAT_R10G10B10A2_UNORM:
				case DXGI_FORMAT_R10G10B10A2_TYPELESS: return DXGI_FORMAT_R10G10B10A2_UNORM;
				case DXGI_FORMAT_R11G11B10_FLOAT: return DXGI_FORMAT_R11G11B10_FLOAT;
				case DXGI_FORMAT_R9G9B9E5_SHAREDEXP: return DXGI_FORMAT_R9G9B9E5_SHAREDEXP;
				case DXGI_FORMAT_R16G16B16A16_FLOAT:
				case DXGI_FORMAT_R16G16B16A16_TYPELESS: return DXGI_FORMAT_R16G16B16A16_FLOAT;
				case DXGI_FORMAT_R16G16B16A16_UNORM: return DXGI_FORMAT_R16G16B16A16_UNORM;
				case DXGI_FORMAT_R16G16B16A16_SNORM: return DXGI_FORMAT_R16G16B16A16_SNORM;
				case DXGI_FORMAT_R32G32B32A32_FLOAT:
				case DXGI_FORMAT_R32G32B32A32_TYPELESS: return DXGI_FORMAT_R32G32B32A32_FLOAT;
				case DXGI_FORMAT_B5G6R5_UNORM: return DXGI_FORMAT_B5G6R5_UNORM;
				case DXGI_FORMAT_B5G5R5A1_UNORM: return DXGI_FORMAT_B5G5R5A1_UNORM;
				case DXGI_FORMAT_B4G4R4A4_UNORM: return DXGI_FORMAT_B4G4R4A4_UNORM;
				case DXGI_FORMAT_R8_UNORM:
				case DXGI_FORMAT_R8_TYPELESS: return DXGI_FORMAT_R8_UNORM;
				case DXGI_FORMAT_R8_SNORM: return DXGI_FORMAT_R8_SNORM;
				case DXGI_FORMAT_A8_UNORM: return DXGI_FORMAT_A8_UNORM;
				case DXGI_FORMAT_R8G8_UNORM:
				case DXGI_FORMAT_R8G8_TYPELESS: return DXGI_FORMAT_R8G8_UNORM;
				case DXGI_FORMAT_R8G8_SNORM: return DXGI_FORMAT_R8G8_SNORM;
				case DXGI_FORMAT_R16_UNORM:
				case DXGI_FORMAT_R16_TYPELESS: return DXGI_FORMAT_R16_UNORM;
				case DXGI_FORMAT_R16_SNORM: return DXGI_FORMAT_R16_SNORM;
				case DXGI_FORMAT_R16_FLOAT: return DXGI_FORMAT_R16_FLOAT;
				case DXGI_FORMAT_R16G16_UNORM: return DXGI_FORMAT_R16G16_UNORM;
				case DXGI_FORMAT_R16G16_SNORM: return DXGI_FORMAT_R16G16_SNORM;
				case DXGI_FORMAT_R16G16_FLOAT:
				case DXGI_FORMAT_R16G16_TYPELESS: return DXGI_FORMAT_R16G16_FLOAT;
				case DXGI_FORMAT_R32_FLOAT:
				case DXGI_FORMAT_R32_TYPELESS: return DXGI_FORMAT_R32_FLOAT;
				case DXGI_FORMAT_R32G32_FLOAT:
				case DXGI_FORMAT_R32G32_TYPELESS: return DXGI_FORMAT_R32G32_FLOAT;
				default: return DXGI_FORMAT_UNKNOWN;
			}
		}

		// For MSAA typed sRGB sources, ResolveSubresource requires a compatible destination format.
		DXGI_FORMAT SnapshotFormat(DXGI_FORMAT sourceFormat, DXGI_FORMAT viewFormat, bool multisampled)
		{
			if (multisampled) {
				switch (sourceFormat) {
					case DXGI_FORMAT_R8G8B8A8_UNORM_SRGB: return DXGI_FORMAT_R8G8B8A8_TYPELESS;
					case DXGI_FORMAT_B8G8R8A8_UNORM_SRGB: return DXGI_FORMAT_B8G8R8A8_TYPELESS;
					case DXGI_FORMAT_B8G8R8X8_UNORM_SRGB: return DXGI_FORMAT_B8G8R8X8_TYPELESS;
					default: break;
				}
			}
			return viewFormat;
		}

		bool FenceDone(ID3D12Fence* fence, UINT64 value)
		{
			if (value == 0) return true;
			if (value == UnsignaledFence || !fence) return false;
			const UINT64 completed = fence->GetCompletedValue();
			return completed != UINT64_MAX && completed >= value;
		}

		bool SourceDone(ID3D12Fence* unityFence, ID3D12Fence* presentFence, const D3D12CopySource& source)
		{
			return FenceDone(unityFence, source.lastUnityFence) &&
				FenceDone(presentFence, source.lastPresentFence);
		}

		bool PresentationDone(ID3D12Fence* presentFence, const D3D12SurfacePresentation& presentation)
		{
			return FenceDone(presentFence, presentation.lastFence);
		}

		bool BatchDeviceRemoved(const D3D12RetiredBatch& batch)
		{
			return (batch.device && FAILED(batch.device->GetDeviceRemovedReason())) ||
				(batch.unityFence && batch.unityFence->GetCompletedValue() == UINT64_MAX) ||
				(batch.presentFence && batch.presentFence->GetCompletedValue() == UINT64_MAX);
		}

		ComPtr<IUnknown> QueueIdentity(ID3D12CommandQueue* queue)
		{
			ComPtr<IUnknown> identity;
			if (queue) queue->QueryInterface(IID_PPV_ARGS(&identity));
			return identity;
		}

		template<class Node, class Predicate, class OnRelease>
		void DrainRetiredList(std::shared_ptr<Node>& head, Predicate shouldRelease, OnRelease onRelease)
		{
			std::shared_ptr<Node>* cursor = &head;
			while (*cursor) {
				if (shouldRelease(**cursor)) {
					auto victim = std::move(*cursor);
					*cursor = std::move(victim->nextRetired);
					onRelease(*victim);
				}
				else {
					cursor = &((*cursor)->nextRetired);
				}
			}
		}

		template<class Node>
		std::size_t CountRetiredList(const std::shared_ptr<Node>& head)
		{
			std::size_t count = 0;
			for (const auto* node = head.get(); node; node = node->nextRetired.get()) ++count;
			return count;
		}

		void DrainBatchItems(D3D12RetiredBatch& batch, bool removed)
		{
			DrainRetiredList(batch.sourcesHead,
				[&](const D3D12CopySource& src) { return removed || SourceDone(batch.unityFence.Get(), batch.presentFence.Get(), src); },
				[](D3D12CopySource&) {});
			DrainRetiredList(batch.presentationsHead,
				[&](const D3D12SurfacePresentation& pres) { return removed || PresentationDone(batch.presentFence.Get(), pres); },
				[](D3D12SurfacePresentation& pres) { pres.Release(); });
		}

		D3D12_RESOURCE_BARRIER Barrier(ID3D12Resource* resource, D3D12_RESOURCE_STATES before, D3D12_RESOURCE_STATES after)
		{
			D3D12_RESOURCE_BARRIER barrier{};
			barrier.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
			barrier.Transition.pResource = resource;
			barrier.Transition.Subresource = D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES;
			barrier.Transition.StateBefore = before;
			barrier.Transition.StateAfter = after;
			return barrier;
		}
	}

	void D3D12SurfacePresentation::DetachComposition()
	{
		if (compositionTarget) compositionTarget->SetRoot(nullptr);
		if (visual) visual->SetContent(nullptr);
		if (composition) composition->Commit();
		// Release CPU-side DirectComposition target/visual immediately so a replacement
		// presentation on the same HWND does not fail with DCOMPOSITION_ERROR_WINDOW_ALREADY_COMPOSED
		// while the old D3D12 swapchain and backbuffers wait for their GPU fence.
		visual.Reset();
		compositionTarget.Reset();
		composition.Reset();
	}

	void D3D12SurfacePresentation::Release()
	{
		DetachComposition();
		visual.Reset();
		compositionTarget.Reset();
		composition.Reset();
		for (auto& buffer : backBuffers) buffer.Reset();
		rtvHeap.Reset();
		for (auto& slot : slots) {
			slot.commands.Reset();
			slot.allocator.Reset();
			slot.fence = 0;
		}
		swapChain.Reset();
		bufferFences.fill(0);
		width = height = 0;
	}

	bool D3D12CopyBridge::DeviceRemoved() const
	{
		if (!_device) return false;
		if (FAILED(_device->GetDeviceRemovedReason())) return true;
		if (_unityFence && _unityFence->GetCompletedValue() == UINT64_MAX) return true;
		if (_presentFence && _presentFence->GetCompletedValue() == UINT64_MAX) return true;
		return false;
	}

	bool D3D12CopyBridge::DeviceHealthy() const
	{
		if (!_device || !_unity) return false;
		return !DeviceRemoved();
	}

	void D3D12CopyBridge::InitializeDevice()
	{
		if (_device) return;
		if (!_unity || !_unity->GetDevice()) throw std::runtime_error("Unity D3D12 v7 device is unavailable.");
		// Preallocate the timeout batch and initialize the retired-batch list head before
		// accepting any GPU work so Shutdown() can transfer ownership without allocating.
		EnsureRetiredBatchesHead();
		if (!_shutdownBatch) _shutdownBatch = std::make_shared<D3D12RetiredBatch>();
		_device = _unity->GetDevice();
		_unityFence = _unity->GetFrameFence();
	}

	void D3D12CopyBridge::InitializePresentation()
	{
		if (_pipelineState) return;
		InitializeDevice();
		if (!DeviceHealthy()) throw std::runtime_error("Unity D3D12 device has been removed.");
		if (!_unity->GetCommandQueue()) throw std::runtime_error("D3D12 presentation must execute in the configured submission-thread event.");

		if (!_presentFence) {
			Check12(_device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&_presentFence)), "Create D3D12 presentation fence");
			_presentFenceValue = 0;
		}

		D3D12_DESCRIPTOR_RANGE srvRange{};
		srvRange.RangeType = D3D12_DESCRIPTOR_RANGE_TYPE_SRV;
		srvRange.NumDescriptors = 1;
		srvRange.BaseShaderRegister = 0;
		srvRange.RegisterSpace = 0;
		srvRange.OffsetInDescriptorsFromTableStart = D3D12_DESCRIPTOR_RANGE_OFFSET_APPEND;

		D3D12_ROOT_PARAMETER parameters[2]{};
		parameters[0].ParameterType = D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS;
		parameters[0].Constants.ShaderRegister = 0;
		parameters[0].Constants.RegisterSpace = 0;
		parameters[0].Constants.Num32BitValues = 4;
		parameters[0].ShaderVisibility = D3D12_SHADER_VISIBILITY_PIXEL;

		parameters[1].ParameterType = D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE;
		parameters[1].DescriptorTable.NumDescriptorRanges = 1;
		parameters[1].DescriptorTable.pDescriptorRanges = &srvRange;
		parameters[1].ShaderVisibility = D3D12_SHADER_VISIBILITY_PIXEL;

		D3D12_STATIC_SAMPLER_DESC sampler{};
		sampler.Filter = D3D12_FILTER_MIN_MAG_MIP_LINEAR;
		sampler.AddressU = D3D12_TEXTURE_ADDRESS_MODE_CLAMP;
		sampler.AddressV = D3D12_TEXTURE_ADDRESS_MODE_CLAMP;
		sampler.AddressW = D3D12_TEXTURE_ADDRESS_MODE_CLAMP;
		sampler.ComparisonFunc = D3D12_COMPARISON_FUNC_NEVER;
		sampler.MaxLOD = D3D12_FLOAT32_MAX;
		sampler.ShaderRegister = 0;
		sampler.RegisterSpace = 0;
		sampler.ShaderVisibility = D3D12_SHADER_VISIBILITY_PIXEL;

		D3D12_ROOT_SIGNATURE_DESC signatureDesc{};
		signatureDesc.NumParameters = 2;
		signatureDesc.pParameters = parameters;
		signatureDesc.NumStaticSamplers = 1;
		signatureDesc.pStaticSamplers = &sampler;
		signatureDesc.Flags = D3D12_ROOT_SIGNATURE_FLAG_DENY_HULL_SHADER_ROOT_ACCESS |
			D3D12_ROOT_SIGNATURE_FLAG_DENY_DOMAIN_SHADER_ROOT_ACCESS |
			D3D12_ROOT_SIGNATURE_FLAG_DENY_GEOMETRY_SHADER_ROOT_ACCESS;

		ComPtr<ID3DBlob> serialized, errors;
		ComPtr<ID3D12RootSignature> rootSignature;
		Check12(D3D12SerializeRootSignature(&signatureDesc, D3D_ROOT_SIGNATURE_VERSION_1, &serialized, &errors), "Serialize D3D12 presentation root signature");
		Check12(_device->CreateRootSignature(0, serialized->GetBufferPointer(), serialized->GetBufferSize(), IID_PPV_ARGS(&rootSignature)), "Create D3D12 presentation root signature");

		ComPtr<ID3DBlob> vertex, pixel;
		Check12(D3DCompile(PresentationShaderSource, sizeof(PresentationShaderSource) - 1, "VisualPinballNativeWindowD3D12", nullptr, nullptr,
			"VertexMain", "vs_5_0", D3DCOMPILE_OPTIMIZATION_LEVEL3, 0, &vertex, &errors), "Compile D3D12 vertex shader");
		Check12(D3DCompile(PresentationShaderSource, sizeof(PresentationShaderSource) - 1, "VisualPinballNativeWindowD3D12", nullptr, nullptr,
			"PixelMain", "ps_5_0", D3DCOMPILE_OPTIMIZATION_LEVEL3, 0, &pixel, &errors), "Compile D3D12 pixel shader");

		D3D12_GRAPHICS_PIPELINE_STATE_DESC pso{};
		pso.pRootSignature = rootSignature.Get();
		pso.VS = { vertex->GetBufferPointer(), vertex->GetBufferSize() };
		pso.PS = { pixel->GetBufferPointer(), pixel->GetBufferSize() };
		pso.BlendState.AlphaToCoverageEnable = FALSE;
		pso.BlendState.IndependentBlendEnable = FALSE;
		pso.BlendState.RenderTarget[0].BlendEnable = FALSE;
		pso.BlendState.RenderTarget[0].LogicOpEnable = FALSE;
		pso.BlendState.RenderTarget[0].RenderTargetWriteMask = D3D12_COLOR_WRITE_ENABLE_ALL;
		pso.SampleMask = UINT_MAX;
		pso.RasterizerState.FillMode = D3D12_FILL_MODE_SOLID;
		pso.RasterizerState.CullMode = D3D12_CULL_MODE_NONE;
		pso.RasterizerState.DepthClipEnable = TRUE;
		pso.DepthStencilState.DepthEnable = FALSE;
		pso.DepthStencilState.StencilEnable = FALSE;
		pso.PrimitiveTopologyType = D3D12_PRIMITIVE_TOPOLOGY_TYPE_TRIANGLE;
		pso.NumRenderTargets = 1;
		pso.RTVFormats[0] = DXGI_FORMAT_B8G8R8A8_UNORM;
		pso.SampleDesc.Count = 1;
		ComPtr<ID3D12PipelineState> pipelineState;
		Check12(_device->CreateGraphicsPipelineState(&pso, IID_PPV_ARGS(&pipelineState)), "Create D3D12 presentation pipeline state");
		_rootSignature = std::move(rootSignature);
		_pipelineState = std::move(pipelineState);
	}

	namespace
	{
		std::shared_ptr<D3D12RetiredBatch>* GlobalRetiredBatchesHead = nullptr;
	}

	std::shared_ptr<D3D12RetiredBatch>* D3D12CopyBridge::RetiredBatchesHeadPtr() noexcept
	{
		return GlobalRetiredBatchesHead;
	}

	void D3D12CopyBridge::EnsureRetiredBatchesHead()
	{
		std::lock_guard<std::mutex> lock(_retiredMutex);
		// Heap-allocated intrusive list head so in-flight GPU resources are never prematurely
		// released during DLL_PROCESS_DETACH; allocated only during D3D12 initialization.
		if (!GlobalRetiredBatchesHead) {
			GlobalRetiredBatchesHead = new std::shared_ptr<D3D12RetiredBatch>();
		}
	}

	void D3D12CopyBridge::ValidateFormatSupport(ID3D12Device* device, DXGI_FORMAT viewFormat, bool multisampled)
	{
		if (viewFormat == DXGI_FORMAT_UNKNOWN) {
			throw std::invalid_argument("Unsupported D3D12 source texture format for presentation.");
		}
		if (!device) return;
		D3D12_FEATURE_DATA_FORMAT_INFO info{ viewFormat, 0 };
		Check12(device->CheckFeatureSupport(D3D12_FEATURE_FORMAT_INFO, &info, sizeof(info)), "Check D3D12 source format plane count");
		if (info.PlaneCount != 1) {
			throw std::invalid_argument("Multi-plane D3D12 source texture formats are not supported for presentation.");
		}
		D3D12_FEATURE_DATA_FORMAT_SUPPORT support{ viewFormat, D3D12_FORMAT_SUPPORT1_NONE, D3D12_FORMAT_SUPPORT2_NONE };
		Check12(device->CheckFeatureSupport(D3D12_FEATURE_FORMAT_SUPPORT, &support, sizeof(support)), "Check D3D12 source format support");
		const UINT required = D3D12_FORMAT_SUPPORT1_TEXTURE2D | D3D12_FORMAT_SUPPORT1_SHADER_SAMPLE |
			(multisampled ? D3D12_FORMAT_SUPPORT1_MULTISAMPLE_RESOLVE : 0u);
		if ((support.Support1 & required) != required) {
			throw std::invalid_argument("D3D12 device cannot sample the source texture format.");
		}
	}

	std::shared_ptr<D3D12CopySource> D3D12CopyBridge::Source(void* nativeTexture)
	{
		if (!nativeTexture) return nullptr;
		auto result = std::make_shared<D3D12CopySource>();
		Check12(static_cast<IUnknown*>(nativeTexture)->QueryInterface(IID_PPV_ARGS(&result->source)), "Acquire Unity D3D12 texture");
		const auto description = result->source->GetDesc();
		if (description.Dimension != D3D12_RESOURCE_DIMENSION_TEXTURE2D || description.DepthOrArraySize != 1 ||
			description.Width > 16384 || description.Height > 16384)
			throw std::invalid_argument("D3D12 output requires a single 2D texture no larger than 16384 pixels.");
		ComPtr<ID3D12Device> owner;
		Check12(result->source->GetDevice(IID_PPV_ARGS(&owner)), "Read Unity texture device");
		const DXGI_FORMAT viewFormat = TypedFormat(description.Format);
		ValidateFormatSupport(owner.Get(), viewFormat, description.SampleDesc.Count > 1);
		result->width = static_cast<UINT>(description.Width);
		result->height = description.Height;
		result->format = description.Format;
		return result;
	}

	void D3D12CopyBridge::Prepare(D3D12CopySource& source)
	{
		if (source.snapshot) return;
		ComPtr<ID3D12Device> owner;
		Check12(source.source->GetDevice(IID_PPV_ARGS(&owner)), "Read Unity texture device");
		if (owner.Get() != _device.Get()) throw std::invalid_argument("Texture belongs to a different D3D12 device.");
		auto description = source.source->GetDesc();
		const bool multisampled = description.SampleDesc.Count > 1;
		const DXGI_FORMAT viewFormat = TypedFormat(description.Format);
		ValidateFormatSupport(_device.Get(), viewFormat, multisampled);
		const DXGI_FORMAT snapshotFormat = SnapshotFormat(description.Format, viewFormat, multisampled);
		source.resolveFormat = snapshotFormat != viewFormat ? description.Format : viewFormat;
		description.Alignment = 0;
		description.SampleDesc.Count = 1;
		description.SampleDesc.Quality = 0;
		description.MipLevels = 1;
		description.Flags = D3D12_RESOURCE_FLAG_NONE;
		// Compatible format-family copies retain the stored bytes. A typed UNORM snapshot
		// avoids illegal UNORM views on typed sRGB resources, including Unity ARGB32 targets.
		description.Format = snapshotFormat;
		D3D12_HEAP_PROPERTIES heap{};
		heap.Type = D3D12_HEAP_TYPE_DEFAULT;
		heap.CreationNodeMask = 1;
		heap.VisibleNodeMask = 1;
		Check12(_device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &description,
			D3D12_RESOURCE_STATE_COMMON, nullptr, IID_PPV_ARGS(&source.snapshot)), "Create private GPU window snapshot");

		D3D12_DESCRIPTOR_HEAP_DESC srvHeapDesc{};
		srvHeapDesc.Type = D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV;
		srvHeapDesc.NumDescriptors = 1;
		srvHeapDesc.Flags = D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE;
		Check12(_device->CreateDescriptorHeap(&srvHeapDesc, IID_PPV_ARGS(&source.srvHeap)), "Create snapshot SRV heap");

		D3D12_SHADER_RESOURCE_VIEW_DESC srvDesc{};
		srvDesc.Format = viewFormat;
		srvDesc.ViewDimension = D3D12_SRV_DIMENSION_TEXTURE2D;
		srvDesc.Shader4ComponentMapping = D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING;
		srvDesc.Texture2D.MipLevels = 1;
		_device->CreateShaderResourceView(source.snapshot.Get(), &srvDesc, source.srvHeap->GetCPUDescriptorHandleForHeapStart());

		std::array<D3D12CopySource::CommandSlot, 3> slots;
		for (auto& slot : slots) {
			Check12(_device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&slot.allocator)), "Create GPU copy allocator");
			Check12(_device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, slot.allocator.Get(), nullptr, IID_PPV_ARGS(&slot.commands)), "Create GPU copy command list");
			Check12(slot.commands->Close(), "Close initial copy command list");
		}
		source.slots = std::move(slots);
		source.unityState.resource = source.source.Get();
		source.unityState.expected = source.unityState.current = multisampled
			? D3D12_RESOURCE_STATE_RESOLVE_SOURCE : D3D12_RESOURCE_STATE_COPY_SOURCE;
	}

	bool D3D12CopyBridge::RecordCopy(D3D12CopySource& source)
	{
		InitializeDevice();
		if (!DeviceHealthy()) return false;
		if (!_unityFence) _unityFence = _unity->GetFrameFence();
		if (!_unityFence) return false;
		try { Prepare(source); }
		catch (...) { source.snapshot.Reset(); source.srvHeap.Reset(); throw; }
		const UINT64 completed = _unityFence->GetCompletedValue();
		if (completed == UINT64_MAX) return false;
		D3D12CopySource::CommandSlot* available = nullptr;
		for (auto& slot : source.slots) if (slot.fence <= completed) { available = &slot; break; }
		if (!available) return false; // Never block Unity waiting for a busy copy allocator.
		Check12(available->allocator->Reset(), "Reset GPU copy allocator");
		Check12(available->commands->Reset(available->allocator.Get(), nullptr), "Reset GPU copy command list");
		const bool multisampled = source.source->GetDesc().SampleDesc.Count > 1;
		const auto destinationState = multisampled ? D3D12_RESOURCE_STATE_RESOLVE_DEST : D3D12_RESOURCE_STATE_COPY_DEST;
		auto before = Barrier(source.snapshot.Get(), D3D12_RESOURCE_STATE_COMMON, destinationState);
		available->commands->ResourceBarrier(1, &before);
		if (multisampled) {
			available->commands->ResolveSubresource(source.snapshot.Get(), 0, source.source.Get(), 0, source.resolveFormat);
		}
		else {
			D3D12_TEXTURE_COPY_LOCATION destination{}, input{};
			destination.pResource = source.snapshot.Get();
			destination.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
			input.pResource = source.source.Get();
			input.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
			available->commands->CopyTextureRegion(&destination, 0, 0, 0, &input, nullptr);
		}
		auto after = Barrier(source.snapshot.Get(), destinationState, D3D12_RESOURCE_STATE_COMMON);
		available->commands->ResourceBarrier(1, &after);
		Check12(available->commands->Close(), "Close GPU copy command list");
		// Source state declaration is immutable after preparation; queued Unity workers may still read it.
		// Unity orders this after preceding compositor work and inserts/tracks the source barriers.
		available->fence = _unity->ExecuteCommandList(available->commands.Get(), 1, &source.unityState);
		source.lastUnityFence = (std::max)(source.lastUnityFence, available->fence);
		_maxUnityFence = (std::max)(_maxUnityFence, available->fence);
		source.copied = true;
		return true;
	}

	void D3D12CopyBridge::CreateBackBuffers(D3D12SurfacePresentation& presentation)
	{
		D3D12_CPU_DESCRIPTOR_HANDLE handle = presentation.rtvHeap->GetCPUDescriptorHandleForHeapStart();
		for (UINT index = 0; index < D3D12SurfacePresentation::BufferCount; ++index) {
			Check12(presentation.swapChain->GetBuffer(index, IID_PPV_ARGS(&presentation.backBuffers[index])), "Get D3D12 composition backbuffer");
			_device->CreateRenderTargetView(presentation.backBuffers[index].Get(), nullptr, handle);
			handle.ptr += presentation.rtvStride;
			presentation.bufferFences[index] = 0;
		}
	}

	bool D3D12CopyBridge::EnsurePresentation(std::shared_ptr<D3D12SurfacePresentation>& presentation, ID3D12CommandQueue* queue, HWND window, UINT width, UINT height)
	{
		if (!presentation) {
			if (!queue) throw std::runtime_error("D3D12 presentation queue is unavailable.");
			auto created = std::make_shared<D3D12SurfacePresentation>();
			ComPtr<IDXGIFactory2> factory;
			Check12(CreateDXGIFactory2(0, IID_PPV_ARGS(&factory)), "Create DXGI factory");
			DXGI_SWAP_CHAIN_DESC1 description{};
			description.Width = width;
			description.Height = height;
			description.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
			description.SampleDesc.Count = 1;
			description.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
			description.BufferCount = D3D12SurfacePresentation::BufferCount;
			description.Scaling = DXGI_SCALING_STRETCH;
			description.SwapEffect = DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL;
			description.AlphaMode = DXGI_ALPHA_MODE_PREMULTIPLIED;
			ComPtr<IDXGISwapChain1> swap1;
			Check12(factory->CreateSwapChainForComposition(queue, &description, nullptr, &swap1), "Create D3D12 composition swapchain");
			Check12(swap1.As(&created->swapChain), "Query IDXGISwapChain3");
			// Pass nullptr for D3D12: DirectComposition binds directly to the D3D12 queue swapchain without D3D11On12.
			Check12(DCompositionCreateDevice(nullptr, IID_PPV_ARGS(&created->composition)), "Create DirectComposition device");
			Check12(created->composition->CreateTargetForHwnd(window, TRUE, &created->compositionTarget), "Create composition window target");
			Check12(created->composition->CreateVisual(&created->visual), "Create composition visual");
			Check12(created->visual->SetContent(created->swapChain.Get()), "Attach composition swapchain");
			Check12(created->compositionTarget->SetRoot(created->visual.Get()), "Attach composition root");
			Check12(created->composition->Commit(), "Commit window composition");

			D3D12_DESCRIPTOR_HEAP_DESC rtvDesc{};
			rtvDesc.Type = D3D12_DESCRIPTOR_HEAP_TYPE_RTV;
			rtvDesc.NumDescriptors = D3D12SurfacePresentation::BufferCount;
			rtvDesc.Flags = D3D12_DESCRIPTOR_HEAP_FLAG_NONE;
			Check12(_device->CreateDescriptorHeap(&rtvDesc, IID_PPV_ARGS(&created->rtvHeap)), "Create composition RTV heap");
			created->rtvStride = _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_RTV);
			CreateBackBuffers(*created);

			for (auto& slot : created->slots) {
				Check12(_device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&slot.allocator)), "Create D3D12 present allocator");
				Check12(_device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, slot.allocator.Get(), nullptr, IID_PPV_ARGS(&slot.commands)), "Create D3D12 present command list");
				Check12(slot.commands->Close(), "Close initial D3D12 present command list");
			}
			created->width = width;
			created->height = height;
			presentation = std::move(created);
		}
		else if (presentation->width != width || presentation->height != height) {
			if (!PresentCompleted(presentation->lastFence)) return false;
			for (auto& buffer : presentation->backBuffers) buffer.Reset();
			Check12(presentation->swapChain->ResizeBuffers(D3D12SurfacePresentation::BufferCount, width, height, DXGI_FORMAT_B8G8R8A8_UNORM, 0), "Resize D3D12 composition swapchain");
			CreateBackBuffers(*presentation);
			presentation->width = width;
			presentation->height = height;
		}
		return true;
	}

	void D3D12CopyBridge::StampUnsignaledRetired(UINT64 signalValue)
	{
		std::lock_guard<std::mutex> lock(_retiredMutex);
		_recoveredEpoch = _unsignaledEpoch;
		_recoveredFenceValue = signalValue;
		for (auto* src = _retiredSourcesHead.get(); src; src = src->nextRetired.get()) {
			if (src->lastPresentFence == UnsignaledFence) src->lastPresentFence = signalValue;
		}
		for (auto* pres = _retiredPresentationsHead.get(); pres; pres = pres->nextRetired.get()) {
			if (pres->lastFence == UnsignaledFence) pres->lastFence = signalValue;
		}
	}

	void D3D12CopyBridge::RecoverUnsignaledBatches(ID3D12CommandQueue* queue)
	{
		if (!queue || !_device) return;
		const auto currentQueueId = QueueIdentity(queue);
		if (!currentQueueId) return;
		std::vector<std::shared_ptr<D3D12RetiredBatch>> candidates;
		{
			std::lock_guard<std::mutex> lock(_retiredMutex);
			auto* head = RetiredBatchesHeadPtr();
			for (auto batch = head ? *head : nullptr; batch; batch = batch->nextBatch) {
				// Only signal on the exact same COM command queue that received the original draw/Present.
				if (batch->device.Get() != _device.Get() || !batch->presentFence ||
					batch->queueIdentity.Get() != currentQueueId.Get()) {
					continue;
				}
				bool hasUnsignaled = false;
				for (const auto* src = batch->sourcesHead.get(); src; src = src->nextRetired.get()) {
					if (src->lastPresentFence == UnsignaledFence) { hasUnsignaled = true; break; }
				}
				if (!hasUnsignaled) {
					for (const auto* pres = batch->presentationsHead.get(); pres; pres = pres->nextRetired.get()) {
						if (pres->lastFence == UnsignaledFence) { hasUnsignaled = true; break; }
					}
				}
				if (hasUnsignaled) candidates.push_back(batch);
			}
		}
		for (auto& batch : candidates) {
			const UINT64 recoveryValue = batch->nextFenceValue + 1;
			if (SUCCEEDED(queue->Signal(batch->presentFence.Get(), recoveryValue))) {
				{
					std::lock_guard<std::mutex> lock(_retiredMutex);
					batch->nextFenceValue = recoveryValue;
					for (auto* src = batch->sourcesHead.get(); src; src = src->nextRetired.get()) {
						if (src->lastPresentFence == UnsignaledFence) src->lastPresentFence = recoveryValue;
					}
					for (auto* pres = batch->presentationsHead.get(); pres; pres = pres->nextRetired.get()) {
						if (pres->lastFence == UnsignaledFence) pres->lastFence = recoveryValue;
					}
				}
				SpawnBatchReaper(batch);
			}
		}
	}

	D3D12PresentOutcome D3D12CopyBridge::Render(std::shared_ptr<D3D12SurfacePresentation>& presentation, HWND window,
		D3D12CopySource& source, UINT width, UINT height, bool flipY, bool present, HRESULT& lastResult)
	{
		if (!source.copied || !source.snapshot || !source.srvHeap) return D3D12PresentOutcome::Skipped;
		InitializePresentation();
		if (!DeviceHealthy()) return D3D12PresentOutcome::Skipped;
		ID3D12CommandQueue* queue = Queue();
		if (!queue) return D3D12PresentOutcome::Skipped;
		const auto currentQueueId = QueueIdentity(queue);
		if (!currentQueueId) return D3D12PresentOutcome::Skipped;
		// Bind the active presentation fence generation to one COM command queue so a replacement
		// queue can never advance _presentFence ahead of gated work on the original queue.
		if (_presentQueueIdentity && currentQueueId.Get() != _presentQueueIdentity.Get()) {
			return D3D12PresentOutcome::Skipped;
		}
		if (!_presentQueueIdentity) _presentQueueIdentity = currentQueueId;
		if (!EnsurePresentation(presentation, queue, window, width, height)) return D3D12PresentOutcome::Skipped;

		D3D12SurfacePresentation::CommandSlot* available = nullptr;
		for (auto& slot : presentation->slots) {
			if (PresentCompleted(slot.fence)) { available = &slot; break; }
		}
		if (!available) return D3D12PresentOutcome::Skipped;

		const UINT index = presentation->swapChain->GetCurrentBackBufferIndex();
		if (index >= D3D12SurfacePresentation::BufferCount || !PresentCompleted(presentation->bufferFences[index])) {
			return D3D12PresentOutcome::Skipped;
		}

		ID3D12Resource* backBuffer = presentation->backBuffers[index].Get();
		Check12(available->allocator->Reset(), "Reset D3D12 present allocator");
		Check12(available->commands->Reset(available->allocator.Get(), _pipelineState.Get()), "Reset D3D12 present command list");

		D3D12_RESOURCE_BARRIER beginBarriers[2] = {
			Barrier(source.snapshot.Get(), D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE),
			Barrier(backBuffer, D3D12_RESOURCE_STATE_PRESENT, D3D12_RESOURCE_STATE_RENDER_TARGET)
		};
		available->commands->ResourceBarrier(2, beginBarriers);

		available->commands->SetGraphicsRootSignature(_rootSignature.Get());
		ID3D12DescriptorHeap* heaps[] = { source.srvHeap.Get() };
		available->commands->SetDescriptorHeaps(1, heaps);
		const float parameters[4] = { flipY ? 1.f : 0.f, 0.f, 0.f, 0.f };
		available->commands->SetGraphicsRoot32BitConstants(0, 4, parameters, 0);
		available->commands->SetGraphicsRootDescriptorTable(1, source.srvHeap->GetGPUDescriptorHandleForHeapStart());

		const D3D12_VIEWPORT viewport{ 0.f, 0.f, static_cast<float>(presentation->width), static_cast<float>(presentation->height), 0.f, 1.f };
		const D3D12_RECT scissor{ 0, 0, static_cast<LONG>(presentation->width), static_cast<LONG>(presentation->height) };
		available->commands->RSSetViewports(1, &viewport);
		available->commands->RSSetScissorRects(1, &scissor);

		D3D12_CPU_DESCRIPTOR_HANDLE rtvHandle = presentation->rtvHeap->GetCPUDescriptorHandleForHeapStart();
		rtvHandle.ptr += static_cast<SIZE_T>(index) * presentation->rtvStride;
		available->commands->OMSetRenderTargets(1, &rtvHandle, FALSE, nullptr);
		available->commands->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
		available->commands->DrawInstanced(3, 1, 0, 0);

		D3D12_RESOURCE_BARRIER endBarriers[2] = {
			Barrier(backBuffer, D3D12_RESOURCE_STATE_RENDER_TARGET, D3D12_RESOURCE_STATE_PRESENT),
			Barrier(source.snapshot.Get(), D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE, D3D12_RESOURCE_STATE_COMMON)
		};
		available->commands->ResourceBarrier(2, endBarriers);
		Check12(available->commands->Close(), "Close D3D12 present command list");

		ID3D12CommandList* lists[] = { available->commands.Get() };
		queue->ExecuteCommandLists(1, lists);
		// Mark all referenced GPU resources as in-flight before Present and Signal so a failed
		// Signal never leaves them tracked by stale, already-completed fence values.
		available->fence = UnsignaledFence;
		presentation->bufferFences[index] = UnsignaledFence;
		presentation->lastFence = UnsignaledFence;
		presentation->lastRenderedIndex = index;
		source.lastPresentFence = UnsignaledFence;

		HRESULT presentHr = S_OK;
		if (present) {
			// Never stall Unity's submission thread waiting for a desktop display's refresh rate.
			presentHr = presentation->swapChain->Present(0, DXGI_PRESENT_DO_NOT_WAIT);
			lastResult = presentHr;
		}

		// Signal AFTER Present so swapchain resize, backbuffer reuse, and teardown fences cover
		// both the submitted draw and the DXGI present queued on the same D3D12 command queue.
		const UINT64 signalValue = _presentFenceValue + 1;
		const HRESULT signalHr = queue->Signal(_presentFence.Get(), signalValue);
		if (SUCCEEDED(signalHr)) {
			_presentFenceValue = signalValue;
			available->fence = signalValue;
			presentation->bufferFences[index] = signalValue;
			presentation->lastFence = signalValue;
			source.lastPresentFence = signalValue;
			source.unsignaledEpoch = 0;
			StampUnsignaledRetired(signalValue);
			RecoverUnsignaledBatches(queue);
		}
		else {
			// Record an unsignaled epoch so attached sources (e.g. on a window that is hidden
			// before recovery) also inherit the recovery fence when they are later retired.
			{
				std::lock_guard<std::mutex> lock(_retiredMutex);
				source.unsignaledEpoch = ++_unsignaledEpoch;
			}
			Check12(signalHr, "Signal D3D12 presentation fence");
		}

		if (!present) return D3D12PresentOutcome::Rendered;
		if (presentHr == DXGI_ERROR_WAS_STILL_DRAWING || presentHr == DXGI_STATUS_OCCLUDED) {
			return D3D12PresentOutcome::Skipped;
		}
		Check12(presentHr, "Present D3D12 composition swapchain");
		return D3D12PresentOutcome::Presented;
	}

	bool D3D12CopyBridge::UnityCompleted(UINT64 value) const
	{
		return FenceDone(_unityFence.Get(), value);
	}

	bool D3D12CopyBridge::PresentCompleted(UINT64 value) const
	{
		return FenceDone(_presentFence.Get(), value);
	}

	void D3D12CopyBridge::Retire(std::shared_ptr<D3D12CopySource> source)
	{
		if (!source) return;
		std::lock_guard<std::mutex> lock(_retiredMutex);
		if (source->lastPresentFence == UnsignaledFence && source->unsignaledEpoch != 0 &&
			source->unsignaledEpoch <= _recoveredEpoch) {
			source->lastPresentFence = _recoveredFenceValue;
		}
		// Intrusive link: allocation-free so retirement can never throw and drop the last owner.
		source->nextRetired = std::move(_retiredSourcesHead);
		_retiredSourcesHead = std::move(source);
	}

	void D3D12CopyBridge::RetirePresentation(std::shared_ptr<D3D12SurfacePresentation> presentation)
	{
		if (!presentation) return;
		presentation->DetachComposition();
		std::lock_guard<std::mutex> lock(_retiredMutex);
		// Intrusive link: allocation-free so retirement can never throw and drop the last owner.
		presentation->nextRetired = std::move(_retiredPresentationsHead);
		_retiredPresentationsHead = std::move(presentation);
	}

	void D3D12CopyBridge::SpawnBatchReaper(const std::shared_ptr<D3D12RetiredBatch>& batch)
	{
		if (!batch) return;
		// Only reap batches whose pending items all have concrete fence markers.
		// Unity's IUnityGraphicsD3D12v7 contract forbids accessing the command queue outside the
		// configured PresentEventId callback, so an unsignaled submission cannot be re-signaled
		// during Shutdown() or from a background reaper. If no subsequent same-queue PresentEventId
		// recovers it before unload, retaining the batch until device removal or process exit is
		// intentional so GPU-referenced resources are never released prematurely.
		UINT64 targetPresent = 0, targetUnity = 0;
		{
			std::lock_guard<std::mutex> lock(_retiredMutex);
			for (const auto* src = batch->sourcesHead.get(); src; src = src->nextRetired.get()) {
				if (src->lastPresentFence == UnsignaledFence || src->lastUnityFence == UnsignaledFence) return;
				targetUnity = (std::max)(targetUnity, src->lastUnityFence);
				targetPresent = (std::max)(targetPresent, src->lastPresentFence);
			}
			for (const auto* pres = batch->presentationsHead.get(); pres; pres = pres->nextRetired.get()) {
				if (pres->lastFence == UnsignaledFence) return;
				targetPresent = (std::max)(targetPresent, pres->lastFence);
			}
		}

		struct ReaperContext
		{
			D3D12CopyBridge* bridge;
			HMODULE module;
			bool releaseModule;
			std::shared_ptr<D3D12RetiredBatch> batch;
			UINT64 targetPresent;
			UINT64 targetUnity;
		};

		auto context = std::unique_ptr<ReaperContext>(
			new (std::nothrow) ReaperContext{ this, nullptr, false, batch, targetPresent, targetUnity });
		if (!context) return;
		HMODULE pinnedModule = nullptr;
		if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS,
			reinterpret_cast<LPCWSTR>(&D3D12CopyBridge::RetiredBatchesHeadPtr), &pinnedModule)) {
			return;
		}
		const bool isExecutable = pinnedModule == GetModuleHandleW(nullptr);
		context->module = pinnedModule;
		context->releaseModule = !isExecutable;
		HANDLE thread = CreateThread(nullptr, 0, [](LPVOID parameter) -> DWORD {
			std::unique_ptr<ReaperContext> ctx(static_cast<ReaperContext*>(parameter));
			auto waitBatchFence = [&](ID3D12Fence* fence, UINT64 target) {
				if (!fence || target == 0) return;
				HANDLE eventHandle = CreateEventW(nullptr, FALSE, FALSE, nullptr);
				if (eventHandle) {
					const bool armed = SUCCEEDED(fence->SetEventOnCompletion(target, eventHandle));
					for (;;) {
						if (BatchDeviceRemoved(*ctx->batch) || FenceDone(fence, target)) break;
						if (armed) WaitForSingleObject(eventHandle, 100);
						else Sleep(100);
					}
					CloseHandle(eventHandle);
				}
				else {
					while (!BatchDeviceRemoved(*ctx->batch) && !FenceDone(fence, target)) Sleep(100);
				}
			};
			waitBatchFence(ctx->batch->presentFence.Get(), ctx->targetPresent);
			waitBatchFence(ctx->batch->unityFence.Get(), ctx->targetUnity);

			{
				std::lock_guard<std::mutex> lock(ctx->bridge->_retiredMutex);
				const bool removed = BatchDeviceRemoved(*ctx->batch);
				DrainBatchItems(*ctx->batch, removed);
				if (!ctx->batch->sourcesHead && !ctx->batch->presentationsHead) {
					if (auto* head = RetiredBatchesHeadPtr()) {
						std::shared_ptr<D3D12RetiredBatch>* cursor = head;
						while (*cursor) {
							if (*cursor == ctx->batch) {
								auto victim = std::move(*cursor);
								*cursor = std::move(victim->nextBatch);
								break;
							}
							cursor = &((*cursor)->nextBatch);
						}
					}
				}
			}

			const HMODULE mod = ctx->module;
			const bool releaseMod = ctx->releaseModule;
			ctx.reset();
			if (releaseMod) FreeLibraryAndExitThread(mod, 0);
			return 0;
		}, context.get(), 0, nullptr);
		if (!thread) {
			if (!isExecutable) FreeLibrary(pinnedModule);
			return;
		}
		context.release();
		CloseHandle(thread);
	}

	void D3D12CopyBridge::CollectRetiredBatches()
	{
		std::lock_guard<std::mutex> lock(_retiredMutex);
		auto* head = RetiredBatchesHeadPtr();
		if (!head) return;
		std::shared_ptr<D3D12RetiredBatch>* cursor = head;
		while (*cursor) {
			auto& batch = **cursor;
			DrainBatchItems(batch, BatchDeviceRemoved(batch));
			if (!batch.sourcesHead && !batch.presentationsHead) {
				auto victim = std::move(*cursor);
				*cursor = std::move(victim->nextBatch);
			}
			else {
				cursor = &((*cursor)->nextBatch);
			}
		}
	}

	void D3D12CopyBridge::Collect(bool allowQueueAccess)
	{
		if (allowQueueAccess && DeviceHealthy()) {
			if (ID3D12CommandQueue* queue = Queue()) {
				const auto currentQueueId = QueueIdentity(queue);
				if (_presentFence && (!_presentQueueIdentity || (currentQueueId && currentQueueId.Get() == _presentQueueIdentity.Get()))) {
					bool hasUnsignaled = false;
					{
						std::lock_guard<std::mutex> lock(_retiredMutex);
						hasUnsignaled = _recoveredEpoch < _unsignaledEpoch;
						if (!hasUnsignaled) {
							for (const auto* src = _retiredSourcesHead.get(); src; src = src->nextRetired.get()) {
								if (src->lastPresentFence == UnsignaledFence) { hasUnsignaled = true; break; }
							}
						}
						if (!hasUnsignaled) {
							for (const auto* pres = _retiredPresentationsHead.get(); pres; pres = pres->nextRetired.get()) {
								if (pres->lastFence == UnsignaledFence) { hasUnsignaled = true; break; }
							}
						}
					}
					if (hasUnsignaled) {
						const UINT64 signalValue = _presentFenceValue + 1;
						if (SUCCEEDED(queue->Signal(_presentFence.Get(), signalValue))) {
							_presentFenceValue = signalValue;
							StampUnsignaledRetired(signalValue);
						}
					}
				}
				RecoverUnsignaledBatches(queue);
			}
		}

		const bool removed = DeviceRemoved();
		if (removed || DeviceHealthy()) {
			std::lock_guard<std::mutex> lock(_retiredMutex);
			DrainRetiredList(_retiredSourcesHead,
				[&](const D3D12CopySource& src) { return removed || SourceDone(_unityFence.Get(), _presentFence.Get(), src); },
				[](D3D12CopySource&) {});
			DrainRetiredList(_retiredPresentationsHead,
				[&](const D3D12SurfacePresentation& pres) { return removed || PresentationDone(_presentFence.Get(), pres); },
				[](D3D12SurfacePresentation& pres) { pres.Release(); });
		}

		CollectRetiredBatches();
	}

	int D3D12CopyBridge::PendingResourceCount()
	{
		std::lock_guard<std::mutex> lock(_retiredMutex);
		std::size_t count = CountRetiredList(_retiredSourcesHead) + CountRetiredList(_retiredPresentationsHead);
		if (const auto* head = RetiredBatchesHeadPtr()) {
			for (const auto* batch = head->get(); batch; batch = batch->nextBatch.get()) {
				count += CountRetiredList(batch->sourcesHead) + CountRetiredList(batch->presentationsHead);
			}
		}
		return static_cast<int>(count);
	}

	int D3D12CopyBridge::PendingPresentationCount()
	{
		std::lock_guard<std::mutex> lock(_retiredMutex);
		std::size_t count = CountRetiredList(_retiredPresentationsHead);
		if (const auto* head = RetiredBatchesHeadPtr()) {
			for (const auto* batch = head->get(); batch; batch = batch->nextBatch.get()) {
				count += CountRetiredList(batch->presentationsHead);
			}
		}
		return static_cast<int>(count);
	}

	bool D3D12CopyBridge::WaitForFence(ID3D12Fence* fence, UINT64 target) const
	{
		if (!fence || target == 0 || target == UnsignaledFence) return target == 0;
		UINT64 completed = fence->GetCompletedValue();
		if (completed == UINT64_MAX || completed >= target) return true;
		if (DeviceRemoved()) return true;
		HANDLE eventHandle = CreateEventW(nullptr, FALSE, FALSE, nullptr);
		if (!eventHandle) return DeviceRemoved();
		bool done = false;
		if (SUCCEEDED(fence->SetEventOnCompletion(target, eventHandle))) {
			// Poll in 100ms slices up to 2 seconds so device removal is observed promptly.
			for (int slice = 0; slice < 20; ++slice) {
				const DWORD wait = WaitForSingleObject(eventHandle, 100);
				completed = fence->GetCompletedValue();
				if (completed == UINT64_MAX || completed >= target || DeviceRemoved()) {
					done = true;
					break;
				}
				if (wait == WAIT_OBJECT_0) {
					done = true;
					break;
				}
			}
		}
		CloseHandle(eventHandle);
		return done || DeviceRemoved();
	}

	void D3D12CopyBridge::Shutdown()
	{
		UINT64 maxPresentFence = _presentFenceValue;
		UINT64 maxUnityFence = _maxUnityFence;
		{
			std::lock_guard<std::mutex> lock(_retiredMutex);
			for (const auto* src = _retiredSourcesHead.get(); src; src = src->nextRetired.get()) {
				if (src->lastUnityFence != UnsignaledFence) maxUnityFence = (std::max)(maxUnityFence, src->lastUnityFence);
				if (src->lastPresentFence != UnsignaledFence) maxPresentFence = (std::max)(maxPresentFence, src->lastPresentFence);
			}
			for (const auto* pres = _retiredPresentationsHead.get(); pres; pres = pres->nextRetired.get()) {
				if (pres->lastFence != UnsignaledFence) maxPresentFence = (std::max)(maxPresentFence, pres->lastFence);
			}
		}

		// Never call Unity's GetCommandQueue() from Shutdown(); only wait on already-created fences.
		if (DeviceHealthy()) {
			WaitForFence(_presentFence.Get(), maxPresentFence);
			WaitForFence(_unityFence.Get(), maxUnityFence);
		}

		const bool removed = DeviceRemoved();
		std::shared_ptr<D3D12RetiredBatch> timedOutBatch;
		{
			std::lock_guard<std::mutex> lock(_retiredMutex);
			DrainRetiredList(_retiredSourcesHead,
				[&](const D3D12CopySource& src) { return removed || SourceDone(_unityFence.Get(), _presentFence.Get(), src); },
				[](D3D12CopySource&) {});
			DrainRetiredList(_retiredPresentationsHead,
				[&](const D3D12SurfacePresentation& pres) { return removed || PresentationDone(_presentFence.Get(), pres); },
				[](D3D12SurfacePresentation& pres) { pres.Release(); });
			if ((_retiredSourcesHead || _retiredPresentationsHead) && _shutdownBatch) {
				if (auto* head = RetiredBatchesHeadPtr()) {
					// Allocation-free handoff into the preallocated batch and intrusive global list
					// so Shutdown() can never throw out of UnityPluginUnload() and leak or drop owners.
					timedOutBatch = std::move(_shutdownBatch);
					timedOutBatch->device = _device;
					timedOutBatch->queueIdentity = _presentQueueIdentity;
					timedOutBatch->unityFence = _unityFence;
					timedOutBatch->presentFence = _presentFence;
					timedOutBatch->nextFenceValue = _presentFenceValue;
					timedOutBatch->rootSignature = _rootSignature;
					timedOutBatch->pipelineState = _pipelineState;
					timedOutBatch->sourcesHead.swap(_retiredSourcesHead);
					timedOutBatch->presentationsHead.swap(_retiredPresentationsHead);
					timedOutBatch->nextBatch = std::move(*head);
					*head = timedOutBatch;
				}
			}
		}

		_shutdownBatch.reset();
		_pipelineState.Reset();
		_rootSignature.Reset();
		_presentFence.Reset();
		_unityFence.Reset();
		_presentQueueIdentity.Reset();
		_presentFenceValue = 0;
		_maxUnityFence = 0;
		{
			std::lock_guard<std::mutex> lock(_retiredMutex);
			_unsignaledEpoch = 0;
			_recoveredEpoch = 0;
			_recoveredFenceValue = 0;
		}
		_device.Reset();
		CollectRetiredBatches();
		if (timedOutBatch) SpawnBatchReaper(timedOutBatch);
	}
}
