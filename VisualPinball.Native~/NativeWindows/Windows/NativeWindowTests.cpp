// Visual Pinball Engine
// Copyright (C) 2026 freezy and VPE Team
//
// SPDX-License-Identifier: MIT
// Licensed under MIT. See https://opensource.org/license/mit.

// Standalone integration checks against the same production source, with a small Unity-interface fixture.
// Owns temporary output windows and GPU devices only; it does not alter display settings.
#include "VisualPinballNativeWindows.cpp"
#include "D3D12CopyBridge.cpp"
#include <iostream>

using namespace vpnw;

namespace Test
{
	UnityGfxRenderer renderer = kUnityGfxRendererD3D11;
	ComPtr<ID3D11Device> device11;
	ComPtr<ID3D12Device> device12;
	ComPtr<ID3D12CommandQueue> queue12;
	ComPtr<ID3D12Fence> fence12;
	UINT64 nextFence = 1;
	std::vector<ComPtr<ID3D12CommandAllocator>> transitionAllocators;
	std::vector<ComPtr<ID3D12GraphicsCommandList>> transitionLists;
	std::vector<ID3D12CommandList*> deferredLists;
	std::unordered_map<ID3D12Resource*, D3D12_RESOURCE_STATES> states;
	bool deferQueueSubmission = false;
	bool allowQueueAccess = true;
	ID3D12CommandQueue* queueOverride = nullptr;

	struct FailingSignalQueue final : ID3D12CommandQueue
	{
		ID3D12CommandQueue* inner = nullptr;
		bool failNextSignal = false;
		HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppvObject) override { return inner->QueryInterface(riid, ppvObject); }
		ULONG STDMETHODCALLTYPE AddRef() override { return 1; }
		ULONG STDMETHODCALLTYPE Release() override { return 1; }
		HRESULT STDMETHODCALLTYPE GetPrivateData(REFGUID guid, UINT* pDataSize, void* pData) override { return inner->GetPrivateData(guid, pDataSize, pData); }
		HRESULT STDMETHODCALLTYPE SetPrivateData(REFGUID guid, UINT DataSize, const void* pData) override { return inner->SetPrivateData(guid, DataSize, pData); }
		HRESULT STDMETHODCALLTYPE SetPrivateDataInterface(REFGUID guid, const IUnknown* pData) override { return inner->SetPrivateDataInterface(guid, pData); }
		HRESULT STDMETHODCALLTYPE SetName(LPCWSTR Name) override { return inner->SetName(Name); }
		HRESULT STDMETHODCALLTYPE GetDevice(REFIID riid, void** ppvDevice) override { return inner->GetDevice(riid, ppvDevice); }
		void STDMETHODCALLTYPE UpdateTileMappings(ID3D12Resource* a, UINT b, const D3D12_TILED_RESOURCE_COORDINATE* c, const D3D12_TILE_REGION_SIZE* d, ID3D12Heap* e, UINT f, const D3D12_TILE_RANGE_FLAGS* g, const UINT* h, const UINT* i, D3D12_TILE_MAPPING_FLAGS j) override { inner->UpdateTileMappings(a, b, c, d, e, f, g, h, i, j); }
		void STDMETHODCALLTYPE CopyTileMappings(ID3D12Resource* a, const D3D12_TILED_RESOURCE_COORDINATE* b, ID3D12Resource* c, const D3D12_TILED_RESOURCE_COORDINATE* d, const D3D12_TILE_REGION_SIZE* e, D3D12_TILE_MAPPING_FLAGS f) override { inner->CopyTileMappings(a, b, c, d, e, f); }
		void STDMETHODCALLTYPE ExecuteCommandLists(UINT NumCommandLists, ID3D12CommandList* const* ppCommandLists) override { inner->ExecuteCommandLists(NumCommandLists, ppCommandLists); }
		void STDMETHODCALLTYPE SetMarker(UINT Metadata, const void* pData, UINT Size) override { inner->SetMarker(Metadata, pData, Size); }
		void STDMETHODCALLTYPE BeginEvent(UINT Metadata, const void* pData, UINT Size) override { inner->BeginEvent(Metadata, pData, Size); }
		void STDMETHODCALLTYPE EndEvent() override { inner->EndEvent(); }
		HRESULT STDMETHODCALLTYPE Signal(ID3D12Fence* pFence, UINT64 Value) override
		{
			if (failNextSignal) { failNextSignal = false; return E_OUTOFMEMORY; }
			return inner->Signal(pFence, Value);
		}
		HRESULT STDMETHODCALLTYPE Wait(ID3D12Fence* pFence, UINT64 Value) override { return inner->Wait(pFence, Value); }
		HRESULT STDMETHODCALLTYPE GetTimestampFrequency(UINT64* pFrequency) override { return inner->GetTimestampFrequency(pFrequency); }
		HRESULT STDMETHODCALLTYPE GetClockCalibration(UINT64* pGpuTimestamp, UINT64* pCpuTimestamp) override { return inner->GetClockCalibration(pGpuTimestamp, pCpuTimestamp); }
		D3D12_COMMAND_QUEUE_DESC STDMETHODCALLTYPE GetDesc() override { return inner->GetDesc(); }
	};

	UnityGfxRenderer UNITY_INTERFACE_API GetRenderer() { return renderer; }
	void UNITY_INTERFACE_API Register(IUnityGraphicsDeviceEventCallback) {}
	void UNITY_INTERFACE_API Unregister(IUnityGraphicsDeviceEventCallback) {}
	int UNITY_INTERFACE_API Reserve(int) { return 10000; }
	ID3D11Device* UNITY_INTERFACE_API Device11() { return device11.Get(); }
	ID3D12Device* UNITY_INTERFACE_API Device12() { return device12.Get(); }
	ID3D12CommandQueue* UNITY_INTERFACE_API Queue12() { return allowQueueAccess ? (queueOverride ? queueOverride : queue12.Get()) : nullptr; }
	ID3D12Fence* UNITY_INTERFACE_API Fence12() { return fence12.Get(); }
	UINT64 UNITY_INTERFACE_API NextFence() { return nextFence; }
	void UNITY_INTERFACE_API Configure(int, const UnityD3D12PluginEventConfig*) {}
	UINT64 UNITY_INTERFACE_API Execute(ID3D12GraphicsCommandList* commands, int count, UnityGraphicsD3D12ResourceState* requested)
	{
		ComPtr<ID3D12CommandAllocator> allocator;
		ComPtr<ID3D12GraphicsCommandList> preparation;
		Check12(device12->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&allocator)), "Create fixture state allocator");
		Check12(device12->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, allocator.Get(), nullptr, IID_PPV_ARGS(&preparation)), "Create fixture state command list");
		for (int index = 0; index < count; index++) {
			auto& state = requested[index];
			if (states[state.resource] != state.expected) {
				auto barrier = Barrier(state.resource, states[state.resource], state.expected);
				preparation->ResourceBarrier(1, &barrier);
			}
			states[state.resource] = state.current;
		}
		Check12(preparation->Close(), "Close fixture preparation");
		transitionAllocators.push_back(allocator); transitionLists.push_back(preparation);
		if (deferQueueSubmission) {
			deferredLists.push_back(preparation.Get());
			deferredLists.push_back(commands);
		}
		else {
			ID3D12CommandList* lists[] = {preparation.Get(), commands};
			queue12->ExecuteCommandLists(2, lists);
		}
		return nextFence;
	}
	void FlushDeferred12()
	{
		if (!deferredLists.empty()) {
			queue12->ExecuteCommandLists(static_cast<UINT>(deferredLists.size()), deferredLists.data());
			deferredLists.clear();
		}
	}
	IUnityGraphics graphics{};
	IUnityGraphicsD3D11 graphics11{};
	IUnityGraphicsD3D12v7 graphics12{};
	IUnityInterface* UNITY_INTERFACE_API Interface(UnityInterfaceGUID guid)
	{
		auto matches = [guid](UnityInterfaceGUID candidate) { return guid.m_GUIDHigh == candidate.m_GUIDHigh && guid.m_GUIDLow == candidate.m_GUIDLow; };
		if (matches(GetUnityInterfaceGUID<IUnityGraphics>())) return &graphics;
		if (renderer == kUnityGfxRendererD3D11 && matches(GetUnityInterfaceGUID<IUnityGraphicsD3D11>())) return &graphics11;
		if (renderer == kUnityGfxRendererD3D12 && matches(GetUnityInterfaceGUID<IUnityGraphicsD3D12v7>())) return &graphics12;
		return nullptr;
	}
	void Assert(bool condition, const char* description)
	{
		if (!condition) throw std::runtime_error(std::string(description) + ": " + LastError);
	}
	void Wait12()
	{
		Check12(queue12->Signal(fence12.Get(), nextFence), "Signal fixture frame fence");
		HANDLE completed = CreateEventW(nullptr, FALSE, FALSE, nullptr);
		Check12(fence12->SetEventOnCompletion(nextFence++, completed), "Wait for fixture GPU work");
		Assert(WaitForSingleObject(completed, 10000) == WAIT_OBJECT_0, "GPU fixture completion");
		CloseHandle(completed);
		transitionAllocators.clear(); transitionLists.clear();
	}
	ComPtr<ID3D11Texture2D> Texture11(DXGI_FORMAT format = DXGI_FORMAT_B8G8R8A8_UNORM, bool corners = false)
	{
		const std::uint32_t pixels[4] = {corners ? 0xffff0000u : 0x80008000u, corners ? 0xff00ff00u : 0x80008000u, corners ? 0xff0000ffu : 0x80008000u, corners ? 0xffffff00u : 0x80008000u};
		D3D11_TEXTURE2D_DESC description{};
		description.Width = description.Height = 2; description.ArraySize = description.MipLevels = 1;
		description.Format = format; description.SampleDesc.Count = 1;
		description.Usage = D3D11_USAGE_IMMUTABLE; description.BindFlags = D3D11_BIND_SHADER_RESOURCE;
		D3D11_SUBRESOURCE_DATA data{pixels, 8, 0};
		ComPtr<ID3D11Texture2D> texture;
		Check(device11->CreateTexture2D(&description, &data, &texture), "Create fixture RGBA texture");
		return texture;
	}
	ComPtr<ID3D12Resource> Texture12(DXGI_FORMAT format = DXGI_FORMAT_B8G8R8A8_UNORM, bool corners = false)
	{
		D3D12_RESOURCE_DESC description{};
		description.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D; description.Width = description.Height = 2;
		description.DepthOrArraySize = description.MipLevels = 1;
		description.Format = format; description.SampleDesc.Count = 1;
		D3D12_HEAP_PROPERTIES heap{}; heap.Type = D3D12_HEAP_TYPE_DEFAULT;
		ComPtr<ID3D12Resource> texture;
		Check12(device12->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &description,
			D3D12_RESOURCE_STATE_COPY_DEST, nullptr, IID_PPV_ARGS(&texture)), "Create D3D12 fixture texture");
		D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint{}; UINT64 bytes;
		device12->GetCopyableFootprints(&description, 0, 1, 0, &footprint, nullptr, nullptr, &bytes);
		D3D12_RESOURCE_DESC uploadDescription{};
		uploadDescription.Dimension = D3D12_RESOURCE_DIMENSION_BUFFER; uploadDescription.Width = bytes;
		uploadDescription.Height = uploadDescription.DepthOrArraySize = uploadDescription.MipLevels = 1;
		uploadDescription.SampleDesc.Count = 1; uploadDescription.Layout = D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
		heap.Type = D3D12_HEAP_TYPE_UPLOAD;
		ComPtr<ID3D12Resource> upload;
		Check12(device12->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &uploadDescription,
			D3D12_RESOURCE_STATE_GENERIC_READ, nullptr, IID_PPV_ARGS(&upload)), "Create fixture upload");
		void* pointer; Check12(upload->Map(0, nullptr, &pointer), "Map fixture upload");
		const std::uint32_t pixels[4] = {0xffff0000u, 0xff00ff00u, 0xff0000ffu, 0xffffff00u};
		for (UINT y = 0; y < 2; y++) for (UINT x = 0; x < 2; x++)
			*reinterpret_cast<std::uint32_t*>(static_cast<char*>(pointer) + y * footprint.Footprint.RowPitch + x * 4) = corners ? pixels[y * 2 + x] : 0x80008000;
		upload->Unmap(0, nullptr);
		ComPtr<ID3D12CommandAllocator> allocator; ComPtr<ID3D12GraphicsCommandList> commands;
		Check12(device12->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&allocator)), "Create fixture upload allocator");
		Check12(device12->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, allocator.Get(), nullptr, IID_PPV_ARGS(&commands)), "Create fixture upload commands");
		D3D12_TEXTURE_COPY_LOCATION output{}, input{};
		output.pResource = texture.Get(); input.pResource = upload.Get(); input.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
		input.PlacedFootprint = footprint;
		commands->CopyTextureRegion(&output, 0, 0, 0, &input, nullptr);
		Check12(commands->Close(), "Close fixture upload");
		ID3D12CommandList* list = commands.Get(); queue12->ExecuteCommandLists(1, &list);
		states[texture.Get()] = D3D12_RESOURCE_STATE_COPY_DEST;
		Wait12();
		return texture;
	}
	void Frame()
	{
		RenderEvent(VPNW_GetDrawEventId());
		RenderEvent(VPNW_GetPresentEventId());
		if (renderer == kUnityGfxRendererD3D12) Wait12();
	}
	void NestedWindowWork(HWND ownWindow, int id)
	{
		std::promise<void> entered;
		auto started = entered.get_future();
		std::atomic<bool> finish{false};
		auto nested = std::async(std::launch::async, [&] {
			GetWindowThread()->Invoke([&] {
				entered.set_value();
				while (!finish.load()) {
					MSG message{};
					if (GetMessageW(&message, nullptr, 0, 0) > 0) DispatchMessageW(&message);
				}
			});
		});
		started.get();
		auto queued = std::async(std::launch::async, [=] { return VPNW_SetZOrder(id, 1); });
		const bool responsive = queued.wait_for(std::chrono::seconds(2)) == std::future_status::ready;
		finish.store(true); PostMessageW(ownWindow, WM_NULL, 0, 0);
		nested.get();
		Assert(responsive && queued.get() != 0, "Window work completes inside a nested modal message loop");
	}
	void CheckPresentedPixels(int id, bool corners = false, bool flipped = false)
	{
		// One-off fixture readback proves GPU shader/color/alpha output. Production never reads pixels.
		auto surface = Require(id);
		RenderSurface(surface, false);
		if (renderer == kUnityGfxRendererD3D12) {
			Wait12();
			Assert(surface->presentation12 != nullptr, "D3D12 presentation initialized for pixel readback");
			auto& backBuffer = surface->presentation12->backBuffers[surface->presentation12->lastRenderedIndex];
			const auto description = backBuffer->GetDesc();
			D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint{};
			UINT64 totalBytes = 0;
			device12->GetCopyableFootprints(&description, 0, 1, 0, &footprint, nullptr, nullptr, &totalBytes);
			D3D12_HEAP_PROPERTIES heap{}; heap.Type = D3D12_HEAP_TYPE_READBACK;
			D3D12_RESOURCE_DESC readbackDesc{};
			readbackDesc.Dimension = D3D12_RESOURCE_DIMENSION_BUFFER;
			readbackDesc.Width = totalBytes;
			readbackDesc.Height = readbackDesc.DepthOrArraySize = readbackDesc.MipLevels = 1;
			readbackDesc.SampleDesc.Count = 1;
			readbackDesc.Layout = D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
			ComPtr<ID3D12Resource> readback;
			Check12(device12->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &readbackDesc,
				D3D12_RESOURCE_STATE_COPY_DEST, nullptr, IID_PPV_ARGS(&readback)), "Create D3D12 test-only pixel readback");
			ComPtr<ID3D12CommandAllocator> allocator;
			ComPtr<ID3D12GraphicsCommandList> commands;
			Check12(device12->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&allocator)), "Create D3D12 readback allocator");
			Check12(device12->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, allocator.Get(), nullptr, IID_PPV_ARGS(&commands)), "Create D3D12 readback command list");
			auto toCopy = Barrier(backBuffer.Get(), D3D12_RESOURCE_STATE_PRESENT, D3D12_RESOURCE_STATE_COPY_SOURCE);
			commands->ResourceBarrier(1, &toCopy);
			D3D12_TEXTURE_COPY_LOCATION dst{}, src{};
			dst.pResource = readback.Get(); dst.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT; dst.PlacedFootprint = footprint;
			src.pResource = backBuffer.Get(); src.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
			commands->CopyTextureRegion(&dst, 0, 0, 0, &src, nullptr);
			auto toPresent = Barrier(backBuffer.Get(), D3D12_RESOURCE_STATE_COPY_SOURCE, D3D12_RESOURCE_STATE_PRESENT);
			commands->ResourceBarrier(1, &toPresent);
			Check12(commands->Close(), "Close D3D12 readback command list");
			ID3D12CommandList* list = commands.Get();
			queue12->ExecuteCommandLists(1, &list);
			Wait12();
			void* mapped = nullptr;
			Check12(readback->Map(0, nullptr, &mapped), "Map D3D12 test-only pixel readback");
			const auto pixel = *reinterpret_cast<const std::uint32_t*>(static_cast<const char*>(mapped) +
				(description.Height / 2) * footprint.Footprint.RowPitch + (static_cast<UINT>(description.Width) / 2) * 4);
			bool correct = pixel == 0x80008000;
			if (corners) {
				const std::uint32_t expected[4] = {0xffff0000u, 0xff00ff00u, 0xff0000ffu, 0xffffff00u};
				correct = true;
				for (UINT y = 0; y < 2; y++) for (UINT x = 0; x < 2; x++) {
					const auto observed = *reinterpret_cast<const std::uint32_t*>(static_cast<const char*>(mapped) +
						(y ? description.Height - 8 : 8) * footprint.Footprint.RowPitch + (x ? static_cast<UINT>(description.Width) - 8 : 8) * 4);
					correct &= observed == expected[(flipped ? 1 - y : y) * 2 + x];
				}
			}
			readback->Unmap(0, nullptr);
			Assert(correct, corners ? "Native output preserves four-corner orientation and explicit vertical flip" : "GPU output retains exact stored SDR green128/alpha128 premultiplied bytes");
			return;
		}
		ComPtr<ID3D11Resource> rendered;
		surface->targetView->GetResource(&rendered);
		ComPtr<ID3D11Texture2D> texture;
		Check(rendered.As(&texture), "Read fixture backbuffer type");
		D3D11_TEXTURE2D_DESC description{}; texture->GetDesc(&description);
		description.Usage = D3D11_USAGE_STAGING; description.BindFlags = 0;
		description.CPUAccessFlags = D3D11_CPU_ACCESS_READ; description.MiscFlags = 0;
		ComPtr<ID3D11Texture2D> staging;
		Check(Device->CreateTexture2D(&description, nullptr, &staging), "Create test-only pixel readback");
		Context->CopyResource(staging.Get(), rendered.Get());
		D3D11_MAPPED_SUBRESOURCE mapped{};
		Check(Context->Map(staging.Get(), 0, D3D11_MAP_READ, 0, &mapped), "Map test-only pixel readback");
		const auto pixel = *reinterpret_cast<const std::uint32_t*>(static_cast<const char*>(mapped.pData) +
			(description.Height / 2) * mapped.RowPitch + (description.Width / 2) * 4);
		bool correct = pixel == 0x80008000;
		if (corners) {
			const std::uint32_t expected[4] = {0xffff0000u, 0xff00ff00u, 0xff0000ffu, 0xffffff00u};
			correct = true;
			for (UINT y = 0; y < 2; y++) for (UINT x = 0; x < 2; x++) {
				const auto observed = *reinterpret_cast<const std::uint32_t*>(static_cast<const char*>(mapped.pData) +
					(y ? description.Height - 8 : 8) * mapped.RowPitch + (x ? description.Width - 8 : 8) * 4);
				correct &= observed == expected[(flipped ? 1 - y : y) * 2 + x];
			}
		}
		Context->Unmap(staging.Get(), 0);
		Assert(correct, corners ? "Native output preserves four-corner orientation and explicit vertical flip" : "GPU output retains exact stored SDR green128/alpha128 premultiplied bytes");
	}
	void Roundtrip(IUnityInterfaces& interfaces, IUnknown* texture)
	{
		UnityPluginLoad(&interfaces);
		const int id = VPNW_CreateWindow(-160, -96, 320, 240);
		Assert(id != 0, "Create borderless window");
		Assert(VPNW_ConfigureWindow(id, -160, -96, 320, 240, 0, 1) != 0, "Configure signed desktop rectangle");
		VPNW_Diagnostics diagnostics{}; diagnostics.structBytes = sizeof(diagnostics);
		Assert(VPNW_GetDiagnostics(id, &diagnostics) != 0, "Read hidden window diagnostics");
		Assert(diagnostics.left == -160 && diagnostics.top == -96 && diagnostics.windowWidth == 320 && diagnostics.windowHeight == 240,
			"Exact physical signed window rectangle");
		std::cout << "hidden dpi=" << diagnostics.dpi << " visible=" << diagnostics.visible << " topmost=" << diagnostics.topmost << "\n";
		Assert(diagnostics.dpi >= 96 && diagnostics.visible == 0, "DPI/visibility/z-order");
		Assert(VPNW_SetPlacementMode(id, 1) != 0, "Enable native placement interaction");
		const HWND ownWindow = Require(id)->window.load();
		GetWindowThread()->Invoke([&] {
			RECT bounds{}; GetWindowRect(ownWindow, &bounds);
			Assert(SendMessageW(ownWindow, WM_NCHITTEST, 0, MAKELPARAM((bounds.left + bounds.right) / 2, (bounds.top + bounds.bottom) / 2)) == HTCAPTION, "Drag the placement window body");
			Assert(SendMessageW(ownWindow, WM_NCHITTEST, 0, MAKELPARAM(bounds.left + 2, bounds.top + 2)) == HTTOPLEFT, "Resize the placement window corner");
		});
		Assert(VPNW_SetPlacementMode(id, 0) != 0, "Disable placement during normal playback");
		Assert(VPNW_SetTexture(id, texture, 0) != 0, "Retain GPU source texture");
		Assert(VPNW_ConfigureWindow(id, 20, 20, 64, 64, 1, 0) != 0, "Show temporary own output window");
		Assert(VPNW_SetPlacementMode(id, 1) && VPNW_SetPlacementMode(id, 0) && IsWindowVisible(ownWindow), "Placement toggles preserve visible window style");
		NestedWindowWork(ownWindow, id);
		Assert(VPNW_SetZOrder(id, 2) != 0 && VPNW_GetDiagnostics(id, &diagnostics) != 0 && diagnostics.topmost == 1, "Topmost visible output");
		Assert(VPNW_ConfigureWindow(id, 20, 20, 64, 64, 1, 0) != 0 && VPNW_GetDiagnostics(id, &diagnostics) != 0 && diagnostics.topmost == 0,
			"Configure clears a topmost state set through z-order");
		Assert(VPNW_SetZOrder(id, 2) != 0 && VPNW_GetDiagnostics(id, &diagnostics) != 0 && diagnostics.topmost == 1, "Topmost visible output again");
		Assert(VPNW_SetZOrder(id, 3) != 0 && VPNW_GetDiagnostics(id, &diagnostics) != 0 && diagnostics.topmost == 0, "Clear topmost visible output");
		Assert(VPNW_SetZOrder(id, 0) != 0 && VPNW_SetZOrder(id, 1) != 0, "Send back and bring front");
		for (int attempt = 0; attempt < 20; attempt++) {
			Frame();
			Assert(VPNW_GetDiagnostics(id, &diagnostics) != 0, "Read nonblocking presentation attempt");
			if (diagnostics.presentedFrames > 0) break;
			Sleep(10); // A busy DWM may reject an initial DO_NOT_WAIT present; bounded fixture retry only.
		}
		Assert(VPNW_GetDiagnostics(id, &diagnostics) != 0, "Read presented output diagnostics");
		std::cout << "presentation renderer=" << diagnostics.graphicsRenderer << " ready=" << diagnostics.deviceReady <<
			" visible=" << diagnostics.visible << " source=" << diagnostics.sourceWidth << 'x' << diagnostics.sourceHeight <<
			" presents=" << diagnostics.presentedFrames << " skips=" << diagnostics.skippedFrames << " hr=" << diagnostics.lastResult << "\n";
		Assert((diagnostics.presentedFrames > 0 || diagnostics.lastResult == DXGI_STATUS_OCCLUDED) &&
			diagnostics.sourceWidth == 2 && diagnostics.sourceHeight == 2, "GPU texture presented or desktop explicitly occluded");
		Assert(diagnostics.premultipliedAlpha == 1 && diagnostics.lastResult >= 0, "DirectComposition premultiplied-alpha output");
		CheckPresentedPixels(id);
		Assert(VPNW_ConfigureWindow(id, 20, 20, 96, 48, 1, 0) != 0, "Resize own output");
		Frame(); Frame();
		Assert(VPNW_GetDiagnostics(id, &diagnostics) != 0 && diagnostics.windowWidth == 96 && diagnostics.windowHeight == 48, "Resize presentation path");
		const auto before = diagnostics.presentedFrames;
		Assert(VPNW_SetTexture(id, nullptr, 0) != 0, "Detach source");
		Frame();
		Assert(VPNW_GetDiagnostics(id, &diagnostics) != 0 && diagnostics.presentedFrames == before, "No texture means no presentation");
		Assert(VPNW_DestroyWindow(id) != 0 && VPNW_DestroyWindow(id) != 0, "Idempotent destruction");
		Frame(); // Queued events can outlive the surface; no recycled ID/pointer is dereferenced.
		if (renderer == kUnityGfxRendererD3D12) {
			const int pending = VPNW_CreateWindow(20, 20, 32, 32);
			Assert(pending != 0 && VPNW_SetTexture(pending, texture, 0) != 0 &&
				VPNW_ConfigureWindow(pending, 20, 20, 32, 32, 1, 0) != 0, "Create pending-frame destruction fixture");
			RenderEvent(VPNW_GetDrawEventId()); RenderEvent(VPNW_GetPresentEventId());
			Assert(VPNW_SetTexture(pending, nullptr, 0) != 0 && VPNW_DestroyWindow(pending) != 0, "Detach and destroy before GPU frame fence");
			Assert(CopyBridge.PendingPresentationCount() > 0, "Detached presentation resources retained until fence");
			Assert(VPNW_GetPendingResourceCount() >= 2, "Pending source and presentation resource diagnostics");
			Wait12(); Frame();
			Assert(CopyBridge.PendingPresentationCount() == 0, "Completed presentation resources collected");
			Assert(VPNW_GetPendingResourceCount() == 0, "Cleanup events drain pending resource diagnostics");
		}
		UnityPluginUnload();
		std::cout << "Passed native backend " << static_cast<int>(renderer) << " roundtrip/pixel output; presents=" << before << ".\n";
	}
	void Orientation(IUnityInterfaces& interfaces, IUnknown* texture)
	{
		UnityPluginLoad(&interfaces);
		const int id = VPNW_CreateWindow(20, 20, 64, 64);
		Assert(id != 0 && VPNW_ConfigureWindow(id, 20, 20, 64, 64, 1, 0), "Create orientation fixture");
		for (int flip : {0, 1}) {
			Assert(VPNW_SetTexture(id, texture, flip) != 0, "Set corner texture");
			Frame(); CheckPresentedPixels(id, true, flip != 0);
		}
		VPNW_DestroyWindow(id); Frame(); UnityPluginUnload();
		std::cout << "Passed four-corner orientation for backend " << static_cast<int>(renderer) << ".\n";
	}
	void PipelinedSwapAndResize(IUnityInterfaces& interfaces)
	{
		UnityPluginLoad(&interfaces);
		auto first = Texture12(DXGI_FORMAT_R8G8B8A8_TYPELESS, false);
		auto second = Texture12(DXGI_FORMAT_B8G8R8A8_UNORM_SRGB, true);
		// Verify unsupported/non-sampleable formats (including optional packed video AYUV when
		// supported by the adapter) are rejected, while filterable typed formats (like
		// R8G8B8A8_SNORM) remain accepted.
		{
			D3D12_HEAP_PROPERTIES heap{}; heap.Type = D3D12_HEAP_TYPE_DEFAULT;
			int probedUnsupported = 0;
			for (DXGI_FORMAT badFormat : { DXGI_FORMAT_R8G8B8A8_UINT, DXGI_FORMAT_R24G8_TYPELESS, DXGI_FORMAT_AYUV }) {
				D3D12_FEATURE_DATA_FORMAT_SUPPORT support{ badFormat, D3D12_FORMAT_SUPPORT1_NONE, D3D12_FORMAT_SUPPORT2_NONE };
				if (FAILED(device12->CheckFeatureSupport(D3D12_FEATURE_FORMAT_SUPPORT, &support, sizeof(support))) ||
					(support.Support1 & D3D12_FORMAT_SUPPORT1_TEXTURE2D) == 0) {
					continue;
				}
				D3D12_RESOURCE_DESC badDesc{};
				badDesc.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
				badDesc.Width = badDesc.Height = 2;
				badDesc.DepthOrArraySize = badDesc.MipLevels = 1;
				badDesc.Format = badFormat;
				badDesc.SampleDesc.Count = 1;
				ComPtr<ID3D12Resource> badTexture;
				Check12(device12->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &badDesc,
					D3D12_RESOURCE_STATE_COMMON, nullptr, IID_PPV_ARGS(&badTexture)), "Create unsupported format fixture");
				const int probe = VPNW_CreateWindow(20, 20, 32, 32);
				Assert(probe != 0 && VPNW_SetTexture(probe, badTexture.Get(), 0) == 0, "Reject non-sampleable D3D12 format");
				Assert(VPNW_DestroyWindow(probe) != 0, "Destroy probe window");
				++probedUnsupported;
			}
			Assert(probedUnsupported >= 2, "Adapter exercised mandatory non-sampleable format rejection probes");
			D3D12_RESOURCE_DESC snormDesc{};
			snormDesc.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
			snormDesc.Width = snormDesc.Height = 2;
			snormDesc.DepthOrArraySize = snormDesc.MipLevels = 1;
			snormDesc.Format = DXGI_FORMAT_R8G8B8A8_SNORM;
			snormDesc.SampleDesc.Count = 1;
			ComPtr<ID3D12Resource> snormTexture;
			Check12(device12->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &snormDesc,
				D3D12_RESOURCE_STATE_COMMON, nullptr, IID_PPV_ARGS(&snormTexture)), "Create SNORM format fixture");
			const int snormProbe = VPNW_CreateWindow(20, 20, 32, 32);
			Assert(snormProbe != 0 && VPNW_SetTexture(snormProbe, snormTexture.Get(), 0) != 0, "Accept filterable typed SNORM D3D12 format");
			Assert(VPNW_DestroyWindow(snormProbe) != 0, "Destroy SNORM probe window");
		}

		// Verify 4x MSAA typed sRGB resolve preserves stored SDR bytes (0x80008000).
		{
			D3D12_RESOURCE_DESC msaaDesc{};
			msaaDesc.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
			msaaDesc.Width = msaaDesc.Height = 4;
			msaaDesc.DepthOrArraySize = msaaDesc.MipLevels = 1;
			msaaDesc.Format = DXGI_FORMAT_B8G8R8A8_UNORM_SRGB;
			msaaDesc.SampleDesc.Count = 4;
			msaaDesc.Flags = D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
			D3D12_HEAP_PROPERTIES heap{}; heap.Type = D3D12_HEAP_TYPE_DEFAULT;
			const float clearColor[4] = { 0.0f, 0.2158605f, 0.0f, 128.0f / 255.0f };
			D3D12_CLEAR_VALUE clearValue{};
			clearValue.Format = DXGI_FORMAT_B8G8R8A8_UNORM_SRGB;
			memcpy(clearValue.Color, clearColor, sizeof(clearColor));
			ComPtr<ID3D12Resource> msaaTexture;
			Check12(device12->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &msaaDesc,
				D3D12_RESOURCE_STATE_RENDER_TARGET, &clearValue, IID_PPV_ARGS(&msaaTexture)), "Create MSAA sRGB fixture texture");
			D3D12_DESCRIPTOR_HEAP_DESC rtvHeapDesc{};
			rtvHeapDesc.Type = D3D12_DESCRIPTOR_HEAP_TYPE_RTV;
			rtvHeapDesc.NumDescriptors = 1;
			ComPtr<ID3D12DescriptorHeap> rtvHeap;
			Check12(device12->CreateDescriptorHeap(&rtvHeapDesc, IID_PPV_ARGS(&rtvHeap)), "Create MSAA fixture RTV heap");
			device12->CreateRenderTargetView(msaaTexture.Get(), nullptr, rtvHeap->GetCPUDescriptorHandleForHeapStart());
			ComPtr<ID3D12CommandAllocator> allocator;
			ComPtr<ID3D12GraphicsCommandList> commands;
			Check12(device12->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&allocator)), "Create MSAA clear allocator");
			Check12(device12->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, allocator.Get(), nullptr, IID_PPV_ARGS(&commands)), "Create MSAA clear commands");
			commands->ClearRenderTargetView(rtvHeap->GetCPUDescriptorHandleForHeapStart(), clearColor, 0, nullptr);
			Check12(commands->Close(), "Close MSAA clear commands");
			ID3D12CommandList* list = commands.Get();
			queue12->ExecuteCommandLists(1, &list);
			states[msaaTexture.Get()] = D3D12_RESOURCE_STATE_RENDER_TARGET;
			Wait12();

			const int msaaId = VPNW_CreateWindow(20, 20, 64, 64);
			Assert(msaaId != 0 && VPNW_SetTexture(msaaId, msaaTexture.Get(), 0) != 0 &&
				VPNW_ConfigureWindow(msaaId, 20, 20, 64, 64, 1, 0) != 0, "Create MSAA sRGB window");
			Frame();
			CheckPresentedPixels(msaaId);
			Assert(VPNW_DestroyWindow(msaaId) != 0, "Destroy MSAA sRGB window");
			Frame();
		}

		const int id = VPNW_CreateWindow(20, 20, 128, 72);
		Assert(id != 0 && VPNW_SetTexture(id, first.Get(), 0) != 0 &&
			VPNW_ConfigureWindow(id, 20, 20, 128, 72, 1, 0) != 0, "Create pipelined D3D12 fixture");

		// Exercise Unity's split-thread contract: DrawEvent runs without queue access and defers
		// command list submission until the submission thread flushes before PresentEvent.
		deferQueueSubmission = true;
		for (int frame = 0; frame < 30; ++frame) {
			if (frame == 10) Assert(VPNW_SetTexture(id, second.Get(), 1) != 0, "Swap texture mid-flight");
			if (frame == 20) Assert(VPNW_ConfigureWindow(id, 20, 20, 192, 96, 1, 0) != 0, "Resize window mid-flight");
			allowQueueAccess = false;
			RenderEvent(VPNW_GetDrawEventId());
			allowQueueAccess = true;
			FlushDeferred12();
			Check12(queue12->Signal(fence12.Get(), nextFence++), "Signal pipelined draw fence");
			RenderEvent(VPNW_GetPresentEventId());
			Check12(queue12->Signal(fence12.Get(), nextFence++), "Signal pipelined present fence");
		}
		deferQueueSubmission = false;
		Wait12();
		Frame(); // Guarantee a post-resize frame is rendered even if pipelined frames skipped resize while busy.

		VPNW_Diagnostics diagnostics{}; diagnostics.structBytes = sizeof(diagnostics);
		Assert(VPNW_GetDiagnostics(id, &diagnostics) != 0 &&
			(diagnostics.presentedFrames > 0 || diagnostics.lastResult == DXGI_STATUS_OCCLUDED) &&
			diagnostics.lastResult >= 0 &&
			diagnostics.windowWidth == 192 && diagnostics.windowHeight == 96, "Pipelined frames presented or occluded and resized");
		{
			auto surface = Require(id);
			Assert(surface->presentation12 != nullptr && surface->presentation12->backBuffers[0] != nullptr, "Pipelined backbuffer allocated");
			const auto backDesc = surface->presentation12->backBuffers[0]->GetDesc();
			Assert(backDesc.Width == 192 && backDesc.Height == 96, "Swapchain backbuffer resized to 192x96");
		}
		// Verify pixels come from the replacement four-corner texture with flipY=1 at the resized dimensions.
		CheckPresentedPixels(id, true, true);

		// Gated teardown test 1: block the GPU queue behind a fence released 150ms later,
		// proving UnityPluginUnload() genuinely waits for both fences before returning.
		{
			ComPtr<ID3D12Fence> gateFence;
			Check12(device12->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&gateFence)), "Create teardown gate fence");
			Check12(queue12->Wait(gateFence.Get(), 1), "Gate D3D12 queue for teardown wait test");
			RenderEvent(VPNW_GetDrawEventId());
			const UINT64 gatedUnityFence = nextFence++;
			Check12(queue12->Signal(fence12.Get(), gatedUnityFence), "Signal gated teardown frame fence");
			RenderEvent(VPNW_GetPresentEventId());
			Assert(fence12->GetCompletedValue() < gatedUnityFence, "Gated work is still in flight before unload");
			std::atomic<bool> gateOpened{ false };
			std::thread releaser([gateFence, &gateOpened] {
				Sleep(150);
				gateOpened.store(true);
				gateFence->Signal(1);
			});
			UnityPluginUnload();
			const bool waitedForGate = gateOpened.load();
			const UINT64 completedAtReturn = fence12->GetCompletedValue();
			releaser.join();
			Assert(waitedForGate && completedAtReturn >= gatedUnityFence, "Unload waited for the GPU gate and fences before returning");
			Assert(VPNW_GetPendingResourceCount() == 0, "Gated teardown drains all in-flight D3D12 resources");
			Wait12();
		}

		// Gated teardown test 2: copy-only path (no PresentEvent) verifies Unity frame fence wait independently.
		{
			UnityPluginLoad(&interfaces);
			const int copyOnlyId = VPNW_CreateWindow(20, 20, 64, 64);
			Assert(copyOnlyId != 0 && VPNW_SetTexture(copyOnlyId, first.Get(), 0) != 0 &&
				VPNW_ConfigureWindow(copyOnlyId, 20, 20, 64, 64, 1, 0) != 0, "Create copy-only teardown fixture");
			ComPtr<ID3D12Fence> copyGate;
			Check12(device12->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&copyGate)), "Create copy-only gate fence");
			Check12(queue12->Wait(copyGate.Get(), 1), "Gate D3D12 queue for copy-only teardown test");
			RenderEvent(VPNW_GetDrawEventId());
			const UINT64 gatedCopyFence = nextFence++;
			Check12(queue12->Signal(fence12.Get(), gatedCopyFence), "Signal copy-only frame fence");
			Assert(fence12->GetCompletedValue() < gatedCopyFence, "Copy-only work is still in flight before unload");
			std::atomic<bool> copyGateOpened{ false };
			std::thread releaser([copyGate, &copyGateOpened] {
				Sleep(150);
				copyGateOpened.store(true);
				copyGate->Signal(1);
			});
			UnityPluginUnload();
			const bool waitedForCopyGate = copyGateOpened.load();
			const UINT64 completedAtReturn = fence12->GetCompletedValue();
			releaser.join();
			Assert(waitedForCopyGate && completedAtReturn >= gatedCopyFence, "Unload waited for Unity copy fence independently");
			Assert(VPNW_GetPendingResourceCount() == 0, "Copy-only gated teardown drains all D3D12 resources");
			Wait12();
		}

		// Injected Signal() failure test 1: verify failed queue->Signal() retains submitted draw/Present
		// resources even when the earlier Unity copy fence has already completed, and drains only after
		// a later post-Present signal completes on the queue.
		{
			UnityPluginLoad(&interfaces);
			const int failId = VPNW_CreateWindow(20, 20, 64, 64);
			Assert(failId != 0 && VPNW_SetTexture(failId, first.Get(), 0) != 0 &&
				VPNW_ConfigureWindow(failId, 20, 20, 64, 64, 1, 0) != 0, "Create failed-signal fixture");
			Frame();

			// Complete the copy fence BEFORE gating and failing the presentation Signal() so any
			// regression that frees presentation work on the copy fence is immediately caught.
			RenderEvent(VPNW_GetDrawEventId());
			Wait12();

			ComPtr<ID3D12Fence> signalGate;
			Check12(device12->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&signalGate)), "Create failed-signal gate fence");
			Check12(queue12->Wait(signalGate.Get(), 1), "Gate D3D12 queue before failed-signal present");

			FailingSignalQueue failingQueue{};
			failingQueue.inner = queue12.Get();
			failingQueue.failNextSignal = true;
			queueOverride = &failingQueue;
			RenderEvent(VPNW_GetPresentEventId());
			queueOverride = nullptr;
			Assert(!failingQueue.failNextSignal, "Injected queue->Signal() failure was consumed");

			Assert(VPNW_SetTexture(failId, nullptr, 0) != 0, "Detach source after failed presentation signal");
			CopyBridge.Collect(false);
			Assert(VPNW_GetPendingResourceCount() >= 2, "Failed signal retains presentation and source after completed copy fence");

			// Verify a DIFFERENT direct queue on the same device WITHOUT reset cannot submit/signal
			// against the active _presentFence and satisfy a concrete fence queued on the original queue.
			{
				// First enqueue a concrete, successfully-signaled presentation on the gated original queue.
				const int gatedNormalId = VPNW_CreateWindow(20, 20, 64, 64);
				Assert(gatedNormalId != 0 && VPNW_SetTexture(gatedNormalId, first.Get(), 0) != 0 &&
					VPNW_ConfigureWindow(gatedNormalId, 20, 20, 64, 64, 1, 0) != 0, "Create concrete-fenced gated window");
				RenderEvent(VPNW_GetDrawEventId());
				Check12(queue12->Signal(fence12.Get(), nextFence++), "Signal gated normal copy fence");
				RenderEvent(VPNW_GetPresentEventId());
				UINT64 gatedConcreteFence = 0;
				{
					auto gatedSurface = Require(gatedNormalId);
					Assert(gatedSurface->presentation12 != nullptr, "Gated normal presentation created on original queue");
					gatedConcreteFence = gatedSurface->presentation12->lastFence;
					Assert(gatedConcreteFence != 0 && gatedConcreteFence != UnsignaledFence, "Concrete presentation fence recorded on original queue");
				}
				Assert(VPNW_DestroyWindow(gatedNormalId) != 0, "Retire concrete-fenced gated window");

				// Now switch to an alternate direct queue on the same device WITHOUT reset.
				D3D12_COMMAND_QUEUE_DESC altDesc{}; altDesc.Type = D3D12_COMMAND_LIST_TYPE_DIRECT;
				ComPtr<ID3D12CommandQueue> altQueue;
				Check12(device12->CreateCommandQueue(&altDesc, IID_PPV_ARGS(&altQueue)), "Create alternate active D3D12 queue");
				const int activeOtherId = VPNW_CreateWindow(20, 20, 64, 64);
				Assert(activeOtherId != 0 && VPNW_SetTexture(activeOtherId, first.Get(), 0) != 0 &&
					VPNW_ConfigureWindow(activeOtherId, 20, 20, 64, 64, 1, 0) != 0, "Create second active window");
				RenderEvent(VPNW_GetDrawEventId());
				queueOverride = altQueue.Get();
				RenderEvent(VPNW_GetPresentEventId());
				queueOverride = nullptr;
				ComPtr<ID3D12Fence> altFence;
				Check12(device12->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&altFence)), "Create alternate queue fence");
				Check12(altQueue->Signal(altFence.Get(), 1), "Signal alternate queue idle");
				HANDLE doneEvent = CreateEventW(nullptr, FALSE, FALSE, nullptr);
				Check12(altFence->SetEventOnCompletion(1, doneEvent), "Wait for alternate queue idle");
				Assert(WaitForSingleObject(doneEvent, 5000) == WAIT_OBJECT_0, "Alternate queue completes independently");
				CloseHandle(doneEvent);
				CopyBridge.Collect(false);
				{
					auto otherSurface = Require(activeOtherId);
					Assert(otherSurface->presentation12 == nullptr, "Alternate queue submitted no presentation work against active fence");
				}
				Assert(!CopyBridge.PresentCompleted(gatedConcreteFence), "Alternate queue must not advance active _presentFence past gated original queue");
				Assert(VPNW_GetPendingResourceCount() >= 4, "Both unsignaled and concrete-fenced gated resources stay retained");
				Assert(VPNW_DestroyWindow(activeOtherId) != 0, "Destroy second active window");
			}

			// A later submission-thread Collect(true) enqueues a recovery signal strictly after the draw/Present.
			RenderEvent(VPNW_GetPresentEventId());
			Assert(VPNW_GetPendingResourceCount() >= 2, "Recovery signal still respects the gated GPU queue");

			Check12(signalGate->Signal(1), "Release failed-signal gate fence");
			Wait12();
			CopyBridge.Collect(false);
			Assert(VPNW_GetPendingResourceCount() == 0, "Post-Present recovery signal drains failed-signal resources once GPU completes");
			Assert(VPNW_DestroyWindow(failId) != 0, "Destroy failed-signal window");
			UnityPluginUnload();
		}

		// Injected Signal() failure test 1b: window is hidden BEFORE recovery so source stays attached
		// until unload; proves attached sources inherit the recovery fence instead of stranding at unload.
		{
			UnityPluginLoad(&interfaces);
			const int hiddenId = VPNW_CreateWindow(20, 20, 64, 64);
			Assert(hiddenId != 0 && VPNW_SetTexture(hiddenId, first.Get(), 0) != 0 &&
				VPNW_ConfigureWindow(hiddenId, 20, 20, 64, 64, 1, 0) != 0, "Create hidden-recovery fixture");
			Frame();
			RenderEvent(VPNW_GetDrawEventId());
			Wait12();

			FailingSignalQueue failingQueue{};
			failingQueue.inner = queue12.Get();
			failingQueue.failNextSignal = true;
			queueOverride = &failingQueue;
			RenderEvent(VPNW_GetPresentEventId());
			queueOverride = nullptr;
			Assert(!failingQueue.failNextSignal, "Injected queue->Signal() failure before hide was consumed");

			// Hide window while source12 is still attached with UnsignaledFence, then run recovery PresentEvent.
			Assert(VPNW_ConfigureWindow(hiddenId, 20, 20, 64, 64, 0, 0) != 0, "Hide window before recovery");
			RenderEvent(VPNW_GetPresentEventId());
			Wait12();
			// Unload retires the still-attached source; it must inherit the recovery fence and drain cleanly.
			UnityPluginUnload();
			Assert(VPNW_GetPendingResourceCount() == 0, "Hidden attached source inherits recovery fence and drains at unload");
		}

		// Injected Signal() failure test 2: failure followed by device reset BEFORE any recovery event.
		// Proves the old batch recovers across a new _presentFence generation and the same HWND can
		// immediately create a replacement DirectComposition target without WINDOW_ALREADY_COMPOSED.
		{
			UnityPluginLoad(&interfaces);
			const int resetId = VPNW_CreateWindow(20, 20, 64, 64);
			Assert(resetId != 0 && VPNW_SetTexture(resetId, first.Get(), 0) != 0 &&
				VPNW_ConfigureWindow(resetId, 20, 20, 64, 64, 1, 0) != 0, "Create failed-signal reset fixture");
			Frame();

			RenderEvent(VPNW_GetDrawEventId());
			Wait12();

			ComPtr<ID3D12Fence> resetGate;
			Check12(device12->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&resetGate)), "Create reset-recovery gate fence");
			Check12(queue12->Wait(resetGate.Get(), 1), "Gate D3D12 queue before failed-signal reset");

			FailingSignalQueue failingQueue{};
			failingQueue.inner = queue12.Get();
			failingQueue.failNextSignal = true;
			queueOverride = &failingQueue;
			RenderEvent(VPNW_GetPresentEventId());
			queueOverride = nullptr;
			Assert(!failingQueue.failNextSignal, "Injected queue->Signal() failure before reset was consumed");

			// Reset device before any recovery PresentEvent occurs.
			GraphicsEvent(kUnityGfxDeviceEventBeforeReset);
			Assert(VPNW_GetPendingResourceCount() >= 2, "Device reset preserves unsignaled batch instead of freeing early");
			GraphicsEvent(kUnityGfxDeviceEventAfterReset);

			// First verify a DIFFERENT direct queue on the same device cannot prematurely release
			// the old queue's unsignaled batch while the original queue is still gated.
			D3D12_COMMAND_QUEUE_DESC secondQueueDesc{}; secondQueueDesc.Type = D3D12_COMMAND_LIST_TYPE_DIRECT;
			ComPtr<ID3D12CommandQueue> secondQueue;
			Check12(device12->CreateCommandQueue(&secondQueueDesc, IID_PPV_ARGS(&secondQueue)), "Create second D3D12 direct queue");
			queueOverride = secondQueue.Get();
			RenderEvent(VPNW_GetPresentEventId());
			queueOverride = nullptr;
			// Flush secondQueue to idle while original queue12 is still gated behind resetGate.
			{
				ComPtr<ID3D12Fence> secondFence;
				Check12(device12->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&secondFence)), "Create second queue fence");
				Check12(secondQueue->Signal(secondFence.Get(), 1), "Signal second queue idle");
				HANDLE doneEvent = CreateEventW(nullptr, FALSE, FALSE, nullptr);
				Check12(secondFence->SetEventOnCompletion(1, doneEvent), "Wait for second queue idle");
				Assert(WaitForSingleObject(doneEvent, 5000) == WAIT_OBJECT_0, "Second queue completes independently");
				CloseHandle(doneEvent);
			}
			CopyBridge.Collect(false);
			Assert(VPNW_GetPendingResourceCount() >= 2, "Different queue on same device must not release original queue's gated batch");

			// Re-attach texture to the SAME HWND on the original queue and verify replacement
			// DirectComposition target creation succeeds and recovery orders after the original queue.
			Assert(VPNW_SetTexture(resetId, first.Get(), 0) != 0, "Re-attach texture to same HWND after reset");
			RenderEvent(VPNW_GetDrawEventId());
			Check12(queue12->Signal(fence12.Get(), nextFence++), "Signal post-reset copy fence");
			RenderEvent(VPNW_GetPresentEventId());
			Assert(VPNW_GetPendingResourceCount() >= 2, "Post-reset recovery signal still respects the gated GPU queue");

			Check12(resetGate->Signal(1), "Release reset-recovery gate fence");
			Wait12();
			for (int attempt = 0; attempt < 40 && VPNW_GetPendingResourceCount() != 0; ++attempt) {
				CopyBridge.Collect(false);
				if (VPNW_GetPendingResourceCount() != 0) Sleep(25);
			}
			Assert(VPNW_GetPendingResourceCount() == 0, "Post-reset recovery drains old unsignaled batch to zero");
			CheckPresentedPixels(resetId);
			Assert(VPNW_DestroyWindow(resetId) != 0, "Destroy reset-recovery window");
			Frame();
			UnityPluginUnload();
		}

		// Gated teardown test 3: keep the GPU gate closed past Shutdown()'s wait timeout,
		// proving still-in-flight resources stay alive and the async reaper drains them once the gate opens.
		{
			UnityPluginLoad(&interfaces);
			const int gatedId = VPNW_CreateWindow(20, 20, 64, 64);
			Assert(gatedId != 0 && VPNW_SetTexture(gatedId, first.Get(), 0) != 0 &&
				VPNW_ConfigureWindow(gatedId, 20, 20, 64, 64, 1, 0) != 0, "Create timeout teardown fixture");
			Frame();
			ComPtr<ID3D12Fence> timeoutGate;
			Check12(device12->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&timeoutGate)), "Create timeout gate fence");
			Check12(queue12->Wait(timeoutGate.Get(), 1), "Gate D3D12 queue for shutdown timeout test");
			RenderEvent(VPNW_GetDrawEventId());
			Check12(queue12->Signal(fence12.Get(), nextFence++), "Signal gated timeout frame fence");
			RenderEvent(VPNW_GetPresentEventId());
			UnityPluginUnload();
			Assert(VPNW_GetPendingResourceCount() >= 2, "Timed-out unload retains in-flight resources instead of freeing early");
			Check12(timeoutGate->Signal(1), "Release timeout gate fence");
			Wait12();
			for (int attempt = 0; attempt < 40 && VPNW_GetPendingResourceCount() != 0; ++attempt) Sleep(50);
			Assert(VPNW_GetPendingResourceCount() == 0, "Async batch reaper drains retained resources automatically after unload");
		}
		std::cout << "Passed pipelined D3D12 swap/resize/MSAA-sRGB/failed-signal/gated-teardown; presents=" << diagnostics.presentedFrames << " skips=" << diagnostics.skippedFrames << ".\n";
	}
}

int main()
{
	try {
		Test::graphics.GetRenderer = Test::GetRenderer; Test::graphics.RegisterDeviceEventCallback = Test::Register;
		Test::graphics.UnregisterDeviceEventCallback = Test::Unregister; Test::graphics.ReserveEventIDRange = Test::Reserve;
		Test::graphics11.GetDevice = Test::Device11;
		Test::graphics12.GetDevice = Test::Device12; Test::graphics12.GetCommandQueue = Test::Queue12;
		Test::graphics12.GetFrameFence = Test::Fence12; Test::graphics12.GetNextFrameFenceValue = Test::NextFence;
		Test::graphics12.ExecuteCommandList = Test::Execute; Test::graphics12.ConfigureEvent = Test::Configure;
		IUnityInterfaces interfaces{}; interfaces.GetInterface = Test::Interface;
		const std::uint32_t capabilities = VPNW_CapabilityWindows | VPNW_CapabilityPlacement | VPNW_CapabilityTopmost | VPNW_CapabilityTransparency;
		Test::Assert(VPNW_GetCapabilities() == capabilities, "Windows reports window, placement, topmost and transparency capabilities");
		VPNW_Pump(); // No-op on Windows; must be safe to call before any window exists.
		Check(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT,
			nullptr, 0, D3D11_SDK_VERSION, &Test::device11, nullptr, nullptr), "Create D3D11 test device");
		auto texture11 = Test::Texture11();
		Test::Roundtrip(interfaces, texture11.Get());
		auto corners11 = Test::Texture11(DXGI_FORMAT_B8G8R8A8_UNORM, true);
		Test::Orientation(interfaces, corners11.Get());
		for (auto format : {DXGI_FORMAT_R8G8B8A8_TYPELESS, DXGI_FORMAT_B8G8R8A8_TYPELESS, DXGI_FORMAT_R8G8B8A8_UNORM_SRGB, DXGI_FORMAT_B8G8R8A8_UNORM_SRGB}) {
			std::cout << "D3D11 source format=" << static_cast<int>(format) << "\n";
			auto typedFixture = Test::Texture11(format);
			Test::Roundtrip(interfaces, typedFixture.Get());
		}
		Test::renderer = kUnityGfxRendererD3D12;
		Check12(D3D12CreateDevice(nullptr, D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&Test::device12)), "Create D3D12 test device");
		D3D12_COMMAND_QUEUE_DESC queue{}; queue.Type = D3D12_COMMAND_LIST_TYPE_DIRECT;
		Check12(Test::device12->CreateCommandQueue(&queue, IID_PPV_ARGS(&Test::queue12)), "Create D3D12 test queue");
		Check12(Test::device12->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&Test::fence12)), "Create D3D12 test fence");
		if (GetEnvironmentVariableW(L"VPE_TEST_REFLEX", nullptr, 0) > 0) {
			UnityPluginLoad(&interfaces);
			Test::Assert(VPNW_ReflexSleep() == 1, "Reflex waits for a Unity device");
			VPNW_ReflexInitEvent()(0);
			const auto status = VPNW_ReflexSleep();
			std::cout << "Reflex DX12 frame-start status=" << status << std::endl;
			Test::Assert(status == 0, "NVAPI accepts Reflex and frame-start sleep");
			Test::Assert(VPNW_ReflexStop() == 0, "NVAPI disables Reflex");
			Test::Assert(VPNW_ReflexSleep() == 0, "NVAPI re-enables Reflex");
			UnityPluginUnload();
			Test::Assert(VPNW_ReflexSleep() == 1, "Reflex releases the Unity device at shutdown");
		}
		auto texture12 = Test::Texture12();
		Test::Roundtrip(interfaces, texture12.Get());
		auto corners12 = Test::Texture12(DXGI_FORMAT_B8G8R8A8_UNORM, true);
		Test::Orientation(interfaces, corners12.Get());
		for (auto format : {DXGI_FORMAT_R8G8B8A8_TYPELESS, DXGI_FORMAT_B8G8R8A8_TYPELESS, DXGI_FORMAT_R8G8B8A8_UNORM_SRGB, DXGI_FORMAT_B8G8R8A8_UNORM_SRGB}) {
			std::cout << "D3D12 source format=" << static_cast<int>(format) << "\n";
			auto typedFixture = Test::Texture12(format);
			Test::Roundtrip(interfaces, typedFixture.Get());
		}
		Test::PipelinedSwapAndResize(interfaces);
		return 0;
	}
	catch (const std::exception& error) {
		std::cerr << error.what() << "\n";
		VPNW_DestroyAll();
		UnityPluginUnload();
		return 1;
	}
}
