// SPDX-License-Identifier: MIT
#include <d3d11.h>
#include <wrl/client.h>
#include <memory>

using Microsoft::WRL::ComPtr;

namespace {
struct Writer {
    LONG refs = 1;
    ComPtr<ID3D11Texture2D> source, target;
    ComPtr<ID3D11DeviceContext> context;
    ComPtr<IDXGIKeyedMutex> gate;
    HANDLE ready = nullptr;
    volatile LONG64 *header = nullptr;
    LONG64 generation = 0;

    ~Writer() {
        if (header) UnmapViewOfFile(const_cast<LONG64 *>(header));
        if (ready) CloseHandle(ready);
    }
    void release() { if (!InterlockedDecrement(&refs)) delete this; }
};
struct Frame { Writer *writer; LONG64 stamp; };

void __stdcall publish(int, void *data) {
    std::unique_ptr<Frame> frame(static_cast<Frame *>(data));
    auto w = frame->writer;
    if (w->header[2] == w->generation && w->gate->AcquireSync(0, 0) == S_OK) {
        w->context->CopyResource(w->target.Get(), w->source.Get());
        if (w->gate->ReleaseSync(frame->stamp) == S_OK && w->header[2] == w->generation) {
            InterlockedExchange64(w->header + 2088 / 8, frame->stamp);
            SetEvent(w->ready);
        }
    }
    w->release();
}
}

extern "C" __declspec(dllexport) Writer *beam_writer(ID3D11Texture2D *source, HANDLE handle, LONG64 generation) {
    if (!source || !handle) return nullptr;
    std::unique_ptr<Writer> w(new (std::nothrow) Writer());
    if (!w) return nullptr;
    ComPtr<ID3D11Device> device;
    source->GetDevice(&device);
    if (FAILED(device->OpenSharedResource(handle, IID_PPV_ARGS(&w->target))) ||
        FAILED(w->target.As(&w->gate))) return nullptr;
    D3D11_TEXTURE2D_DESC a{}, b{};
    source->GetDesc(&a);
    w->target->GetDesc(&b);
    if (a.Width != b.Width || a.Height != b.Height || a.SampleDesc.Count != 1 ||
        a.MipLevels != 1 || a.ArraySize != 1 || b.Format != DXGI_FORMAT_R8G8B8A8_UNORM ||
        (a.Format != DXGI_FORMAT_R8G8B8A8_TYPELESS && a.Format != DXGI_FORMAT_R8G8B8A8_UNORM &&
         a.Format != DXGI_FORMAT_R8G8B8A8_UNORM_SRGB)) return nullptr;
    w->ready = OpenEventW(EVENT_MODIFY_STATE, FALSE, L"Local\\ALVRBeam.v1.GpuReady");
    if (!w->ready) return nullptr;
    HANDLE map = OpenFileMappingW(FILE_MAP_WRITE, FALSE, L"Local\\ALVRBeam.v1");
    if (!map) return nullptr;
    w->header = static_cast<LONG64 *>(MapViewOfFile(map, FILE_MAP_WRITE, 0, 0, 4096));
    CloseHandle(map);
    if (!w->header || w->header[2] != generation) return nullptr;
    w->source = source;
    w->generation = generation;
    device->GetImmediateContext(&w->context);
    return w.release();
}

extern "C" __declspec(dllexport) void beam_release(Writer *w) { w->release(); }
extern "C" __declspec(dllexport) auto beam_callback() { return &publish; }
extern "C" __declspec(dllexport) Frame *beam_frame(Writer *w, LONG64 stamp) {
    // Queued render events can outlive the Unity session and its managed mapping.
    auto frame = new (std::nothrow) Frame{w, stamp};
    if (frame) InterlockedIncrement(&w->refs);
    return frame;
}
