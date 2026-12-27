#include <d3d11.h>
#include <dxgi1_6.h>
#include <d3dkmthk.h>
#pragma comment(lib, "gdi32.lib")
#include <wrl/client.h>
#include <memory>
#include "nvEncodeAPI.h"
#include "DepthCapture.h"

using Microsoft::WRL::ComPtr;

// Return the ordinary DXGI ordinal for FFmpeg and D3D11, in Windows performance order.
extern "C" __declspec(dllexport) int beam_adapter(UINT rank, UINT *vendor, WCHAR *name) {
    ComPtr<IDXGIFactory1> factory;
    ComPtr<IDXGIFactory6> modern;
    if (FAILED(CreateDXGIFactory1(IID_PPV_ARGS(&factory)))) return -1;
    factory.As(&modern);
    ComPtr<IDXGIAdapter1> adapter;
    HRESULT result = modern ? modern->EnumAdapterByGpuPreference(rank, DXGI_GPU_PREFERENCE_HIGH_PERFORMANCE,
        IID_PPV_ARGS(&adapter)) : factory->EnumAdapters1(rank, &adapter);
    if (FAILED(result)) return -1;
    DXGI_ADAPTER_DESC1 desc{};
    if (FAILED(adapter->GetDesc1(&desc)) || (desc.Flags & (DXGI_ADAPTER_FLAG_SOFTWARE | DXGI_ADAPTER_FLAG_REMOTE)))
        return -2;
    // Indirect displays can advertise the physical GPU's name and vendor with a different LUID.
    D3DKMT_OPENADAPTERFROMLUID open{desc.AdapterLuid};
    if (D3DKMTOpenAdapterFromLuid(&open) == 0) {
        D3DKMT_ADAPTERTYPE type{};
        D3DKMT_QUERYADAPTERINFO query{open.hAdapter, KMTQAITYPE_ADAPTERTYPE, &type, sizeof(type)};
        auto status = D3DKMTQueryAdapterInfo(&query);
        D3DKMT_CLOSEADAPTER close{open.hAdapter};
        D3DKMTCloseAdapter(&close);
        if (status == 0 && (!type.RenderSupported || type.SoftwareDevice || type.IndirectDisplayDevice)) return -2;
    }
    for (UINT i = 0; ; ++i) {
        ComPtr<IDXGIAdapter1> item;
        if (FAILED(factory->EnumAdapters1(i, &item))) return -2;
        DXGI_ADAPTER_DESC1 current{};
        if (SUCCEEDED(item->GetDesc1(&current)) &&
            current.AdapterLuid.LowPart == desc.AdapterLuid.LowPart &&
            current.AdapterLuid.HighPart == desc.AdapterLuid.HighPart) {
            *vendor = desc.VendorId;
            wcscpy_s(name, 128, desc.Description);
            return i;
        }
    }
}

namespace {
struct Encoder {
    BeamDepthCapture depth;
    HMODULE library = LoadLibraryExW(L"nvEncodeAPI64.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context;
    ComPtr<ID3D11Texture2D> shared, local;
    ComPtr<IDXGIKeyedMutex> gate;
    NV_ENC_REGISTERED_PTR registered = nullptr;
    NV_ENCODE_API_FUNCTION_LIST api{};
    NV_ENC_INITIALIZE_PARAMS init{};
    NV_ENC_CONFIG config{};
    void *session = nullptr;
    NV_ENC_INPUT_PTR input = nullptr;
    NV_ENC_OUTPUT_PTR output = nullptr;
    unsigned width, height;

    ~Encoder() {
        if (registered) api.nvEncUnregisterResource(session, registered);
        if (output) api.nvEncDestroyBitstreamBuffer(session, output);
        if (input) api.nvEncDestroyInputBuffer(session, input);
        if (session) api.nvEncDestroyEncoder(session);
        if (library) FreeLibrary(library);
    }

    bool open(unsigned w, unsigned h, unsigned fps, unsigned mbps, int ordinal,
              unsigned quality, unsigned aqStrength) {
        if (!library || !w || !h || !fps || w > 3840 || h > 2160) return false;
        static const GUID presets[] = {NV_ENC_PRESET_P1_GUID, NV_ENC_PRESET_P2_GUID,
            NV_ENC_PRESET_P3_GUID, NV_ENC_PRESET_P4_GUID, NV_ENC_PRESET_P5_GUID,
            NV_ENC_PRESET_P6_GUID, NV_ENC_PRESET_P7_GUID};
        if (quality < 1 || quality > 7 || aqStrength > 15) return false;
        width = w;
        height = h;
        auto create = reinterpret_cast<decltype(&NvEncodeAPICreateInstance)>(
            GetProcAddress(library, "NvEncodeAPICreateInstance"));
        api.version = NV_ENCODE_API_FUNCTION_LIST_VER;
        if (!create || create(&api)) return false;
        ComPtr<IDXGIFactory1> factory;
        if (FAILED(CreateDXGIFactory1(IID_PPV_ARGS(&factory)))) return false;
        NV_ENC_OPEN_ENCODE_SESSION_EX_PARAMS open{};
        open.version = NV_ENC_OPEN_ENCODE_SESSION_EX_PARAMS_VER;
        open.apiVersion = NVENCAPI_VERSION;
        open.deviceType = NV_ENC_DEVICE_TYPE_DIRECTX;
        for (UINT i = 0; !session; ++i) {
            if (ordinal >= 0 && i != static_cast<UINT>(ordinal)) {
                if (i > static_cast<UINT>(ordinal)) return false;
                continue;
            }
            ComPtr<IDXGIAdapter1> adapter;
            if (FAILED(factory->EnumAdapters1(i, &adapter))) return false;
            DXGI_ADAPTER_DESC1 desc{};
            if (FAILED(adapter->GetDesc1(&desc)) || desc.VendorId != 0x10de) continue;
            if (FAILED(D3D11CreateDevice(adapter.Get(), D3D_DRIVER_TYPE_UNKNOWN, nullptr, 0,
                nullptr, 0, D3D11_SDK_VERSION, device.ReleaseAndGetAddressOf(), nullptr, nullptr))) continue;
            open.device = device.Get();
            if (api.nvEncOpenEncodeSessionEx(&open, &session)) session = nullptr;
        }

        init.version = NV_ENC_INITIALIZE_PARAMS_VER;
        init.encodeGUID = NV_ENC_CODEC_H264_GUID;
        init.presetGUID = presets[quality-1];
        init.tuningInfo = NV_ENC_TUNING_INFO_ULTRA_LOW_LATENCY;
        init.encodeWidth = init.darWidth = w;
        init.encodeHeight = init.darHeight = h;
        init.frameRateNum = fps;
        init.frameRateDen = 1;
        init.enablePTD = 1;
        NV_ENC_PRESET_CONFIG preset{};
        preset.version = NV_ENC_PRESET_CONFIG_VER;
        preset.presetCfg.version = NV_ENC_CONFIG_VER;
        if (api.nvEncGetEncodePresetConfigEx(session, init.encodeGUID, init.presetGUID,
            init.tuningInfo, &preset)) return false;
        config = preset.presetCfg;
        init.encodeConfig = &config;
        config.frameIntervalP = 1;
        config.gopLength = fps;
        auto &h264 = config.encodeCodecConfig.h264Config;
        h264.idrPeriod = fps;
        h264.repeatSPSPPS = 1;
        h264.outputAUD = 1;
        auto &rc = config.rcParams;
        rc.rateControlMode = NV_ENC_PARAMS_RC_CBR;
        rc.averageBitRate = rc.maxBitRate = mbps * 1000000;
        rc.vbvInitialDelay = rc.vbvBufferSize = rc.averageBitRate / fps;
        rc.enableLookahead = 0;
        rc.zeroReorderDelay = 1;
        rc.enableAQ = aqStrength != 0;
        rc.aqStrength = aqStrength;
        // At black luma a few quantized Cb steps still light up the blue channel.
        // With spatial AQ, spend more of the same H.264 budget preserving chroma.
        if (rc.enableAQ) {
            rc.cbQPIndexOffset = -12;
            rc.crQPIndexOffset = -6;
        }
        if (api.nvEncInitializeEncoder(session, &init)) return false;
        NV_ENC_CREATE_INPUT_BUFFER in{};
        in.version = NV_ENC_CREATE_INPUT_BUFFER_VER;
        in.width = w;
        in.height = h;
        in.bufferFmt = NV_ENC_BUFFER_FORMAT_ABGR;
        if (api.nvEncCreateInputBuffer(session, &in)) return false;
        input = in.inputBuffer;
        NV_ENC_CREATE_BITSTREAM_BUFFER out{};
        out.version = NV_ENC_CREATE_BITSTREAM_BUFFER_VER;
        if (api.nvEncCreateBitstreamBuffer(session, &out)) return false;
        output = out.bitstreamBuffer;
        return true;
    }
};
}

extern "C" __declspec(dllexport) Encoder *beam_open_configured(unsigned width, unsigned height,
        unsigned fps, unsigned mbps, int ordinal, unsigned quality, unsigned aqStrength) {
    std::unique_ptr<Encoder> enc(new (std::nothrow) Encoder());
    return enc && mbps >= 5 && mbps <= 200 && enc->open(width,height,fps,mbps,ordinal,quality,aqStrength)
        ? enc.release() : nullptr;
}

extern "C" __declspec(dllexport) Encoder *beam_open(unsigned width, unsigned height, unsigned fps, unsigned mbps, int ordinal) {
    return beam_open_configured(width,height,fps,mbps,ordinal,1,0);
}

extern "C" __declspec(dllexport) int beam_rate(Encoder *enc, unsigned bps, unsigned fps) {
    if (bps < 5000000 || bps > 200000000 || !fps || fps > 240) return 0;
    NV_ENC_RECONFIGURE_PARAMS change{};
    change.version = NV_ENC_RECONFIGURE_PARAMS_VER;
    auto config = enc->config;
    config.rcParams.averageBitRate = config.rcParams.maxBitRate = bps;
    config.rcParams.vbvInitialDelay = config.rcParams.vbvBufferSize = bps / fps;
    change.reInitEncodeParams = enc->init;
    change.reInitEncodeParams.frameRateNum = fps;
    change.reInitEncodeParams.encodeConfig = &config;
    if (enc->api.nvEncReconfigureEncoder(enc->session, &change)) return 0;
    enc->config = config;
    enc->init.frameRateNum = fps;
    return 1;
}

extern "C" __declspec(dllexport) void beam_close(Encoder *enc) { delete enc; }

extern "C" __declspec(dllexport) HANDLE beam_share(Encoder *enc) {
    D3D11_TEXTURE2D_DESC desc{};
    desc.Width = enc->width;
    desc.Height = enc->height;
    desc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    desc.ArraySize = desc.MipLevels = desc.SampleDesc.Count = 1;
    desc.BindFlags = D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_RENDER_TARGET;
    if (FAILED(enc->device->CreateTexture2D(&desc, nullptr, &enc->local))) return nullptr;
    desc.MiscFlags = D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX;
    ComPtr<IDXGIResource> resource;
    HANDLE handle = nullptr;
    if (FAILED(enc->device->CreateTexture2D(&desc, nullptr, &enc->shared)) ||
        FAILED(enc->shared.As(&enc->gate)) || FAILED(enc->shared.As(&resource)) ||
        FAILED(resource->GetSharedHandle(&handle))) return nullptr;
    enc->device->GetImmediateContext(&enc->context);
    NV_ENC_REGISTER_RESOURCE reg{};
    reg.version = NV_ENC_REGISTER_RESOURCE_VER;
    reg.resourceType = NV_ENC_INPUT_RESOURCE_TYPE_DIRECTX;
    reg.width = enc->width;
    reg.height = enc->height;
    reg.resourceToRegister = enc->local.Get();
    reg.bufferFormat = NV_ENC_BUFFER_FORMAT_ABGR;
    if (enc->api.nvEncRegisterResource(enc->session, &reg)) return nullptr;
    enc->registered = reg.registeredResource;
    return handle;
}

extern "C" __declspec(dllexport) int beam_receive(Encoder *enc, uint64_t stamp) {
    // Key zero belongs to Unity. A nonzero key identifies the exact rendered pose.
    if (!stamp || !enc->registered || enc->gate->AcquireSync(stamp, 2) != S_OK) return 0;
    enc->context->CopyResource(enc->local.Get(), enc->shared.Get());
    return enc->gate->ReleaseSync(0) == S_OK;
}

extern "C" __declspec(dllexport) int beam_capture_depth_v2(Encoder *enc, unsigned width, unsigned height) {
    BeamDepthCapture::Eye eyes[] = {
        {enc->local.Get(),{0,0,.5f,1},{0,0,0,1}},
        {enc->local.Get(),{.5f,0,1,1},{0,0,0,1}}
    };
    if (!enc->depth.capture(enc->device.Get(),enc->context.Get(),eyes,width,height)) return 0;
    // NVENC can finish without flushing D3D11's compute/copy batch. Submit
    // that batch now so the tiny readback runs in parallel with encoding.
    enc->context->Flush();
    return 1;
}

extern "C" __declspec(dllexport) int beam_read_depth(Encoder *enc, uint8_t* dst, int size) {
    return size > 0 && enc->depth.read(enc->context.Get(),dst,static_cast<unsigned>(size),0);
}

static int encode(Encoder *enc, NV_ENC_INPUT_PTR input, unsigned pitch,
                  int idr, unsigned char *packet, unsigned capacity) {
    NV_ENC_PIC_PARAMS pic{};
    pic.version = NV_ENC_PIC_PARAMS_VER;
    pic.inputBuffer = input;
    pic.bufferFmt = NV_ENC_BUFFER_FORMAT_ABGR;
    pic.inputWidth = enc->width;
    pic.inputHeight = enc->height;
    pic.inputPitch = pitch;
    pic.pictureStruct = NV_ENC_PIC_STRUCT_FRAME;
    pic.outputBitstream = enc->output;
    if (idr) pic.encodePicFlags = NV_ENC_PIC_FLAG_FORCEIDR;
    if (enc->api.nvEncEncodePicture(enc->session, &pic)) return -4;
    NV_ENC_LOCK_BITSTREAM out{};
    out.version = NV_ENC_LOCK_BITSTREAM_VER;
    out.outputBitstream = enc->output;
    if (enc->api.nvEncLockBitstream(enc->session, &out)) return -5;
    int length = out.bitstreamSizeInBytes <= capacity ? static_cast<int>(out.bitstreamSizeInBytes) : -6;
    if (length > 0) memcpy(packet, out.bitstreamBufferPtr, length);
    if (enc->api.nvEncUnlockBitstream(enc->session, enc->output)) return -7;
    return length;
}

extern "C" __declspec(dllexport) int beam_encode(Encoder *enc, const unsigned char *rgba,
    unsigned size, int idr, unsigned char *packet, unsigned capacity) {
    if (!rgba && enc->registered) {
        NV_ENC_MAP_INPUT_RESOURCE map{};
        map.version = NV_ENC_MAP_INPUT_RESOURCE_VER;
        map.registeredResource = enc->registered;
        if (enc->api.nvEncMapInputResource(enc->session, &map)) return -8;
        int result = encode(enc, map.mappedResource, 0, idr, packet, capacity);
        if (enc->api.nvEncUnmapInputResource(enc->session, map.mappedResource)) return -9;
        return result;
    }
    const unsigned stride = enc->width * 4;
    if (!rgba || size != stride * enc->height) return -1;
    NV_ENC_LOCK_INPUT_BUFFER in{};
    in.version = NV_ENC_LOCK_INPUT_BUFFER_VER;
    in.inputBuffer = enc->input;
    if (enc->api.nvEncLockInputBuffer(enc->session, &in)) return -2;
    for (unsigned y = 0; y < enc->height; ++y)
        memcpy(static_cast<unsigned char *>(in.bufferDataPtr) + y * in.pitch,
            rgba + (enc->height - y - 1) * stride, stride);
    if (enc->api.nvEncUnlockInputBuffer(enc->session, enc->input)) return -3;
    return encode(enc, enc->input, in.pitch, idr, packet, capacity);
}
