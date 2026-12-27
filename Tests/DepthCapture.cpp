#define NOMINMAX
#include "../Native/DepthCapture.h"
#include "../Native/DepthFill.h"
#include "../Native/FrameSequence.h"
#include <array>
#include <cassert>
#include <cstdio>
#include <vector>

using Microsoft::WRL::ComPtr;

#ifdef BEAM_NVENC
extern "C" {
void* beam_open(unsigned,unsigned,unsigned,unsigned,int);
HANDLE beam_share(void*);
int beam_receive(void*,uint64_t);
int beam_capture_depth_v2(void*,unsigned,unsigned);
int beam_encode(void*,const unsigned char*,unsigned,int,unsigned char*,unsigned);
int beam_read_depth(void*,uint8_t*,int);
void beam_close(void*);
}

static void nvenc() {
    ComPtr<IDXGIFactory1> factory;
    assert(SUCCEEDED(CreateDXGIFactory1(IID_PPV_ARGS(&factory))));
    ComPtr<IDXGIAdapter1> gpu;
    void* encoder = nullptr;
    for (UINT i=0; SUCCEEDED(factory->EnumAdapters1(i,gpu.ReleaseAndGetAddressOf())); i++) {
        encoder = beam_open(3840,1088,60,30,i);
        if (encoder) break;
    }
    assert(encoder);
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> ctx;
    assert(SUCCEEDED(D3D11CreateDevice(gpu.Get(),D3D_DRIVER_TYPE_UNKNOWN,nullptr,0,nullptr,0,
        D3D11_SDK_VERSION,&device,nullptr,&ctx)));
    ComPtr<ID3D11Texture2D> shared;
    assert(SUCCEEDED(device->OpenSharedResource(beam_share(encoder),IID_PPV_ARGS(&shared))));
    ComPtr<IDXGIKeyedMutex> gate;
    ComPtr<ID3D11RenderTargetView> target;
    assert(SUCCEEDED(shared.As(&gate)));
    assert(SUCCEEDED(device->CreateRenderTargetView(shared.Get(),nullptr,&target)));
    std::vector<uint8_t> packet(4*1024*1024);
    std::vector<uint8_t> grid;
    int matched = 0;
    for (int frame=1;frame<=60;frame++) {
        const int expected = 32 + frame;
        const float color[] = {.3f,.4f,.6f,expected/255.f};
        assert(gate->AcquireSync(0,1000)==S_OK);
        ctx->ClearRenderTargetView(target.Get(),color);
        assert(gate->ReleaseSync(frame)==S_OK);
        assert(beam_receive(encoder,frame));
        unsigned percent = frame <= 15 ? 50 : frame <= 30 ? 100 : frame <= 45 ? 37 : 5;
        unsigned w = (1920*percent+99)/100, h = (1088*percent+99)/100;
        grid.resize(2*w*h);
        assert(beam_capture_depth_v2(encoder,w,h));
        assert(beam_encode(encoder,nullptr,0,frame==1,packet.data(),static_cast<unsigned>(packet.size()))>0);
        if (beam_read_depth(encoder,grid.data(),static_cast<int>(grid.size()))) {
            for (auto v : grid) assert(v==expected);
            matched++;
        }
    }
    beam_close(encoder);
    printf("NVENC: %d/60 depth grids matched the exact encoded frame\n",matched);
    assert(matched==60);
}
#endif

int main() {
    uint8_t focus[18]{};
    focus[4] = 254;
    assert(focusDistance(focus,3,3)==0);
    focus[2] = focus[7] = focus[11] = 32;
    assert(focusDistance(focus,3,3)==2.f);
    focus[0] = focus[1] = focus[10] = focus[13] = 64;
    assert(focusDistance(focus,3,3)==1.f);

    FrameSequence sequence;
    uint64_t stamps[] = {100, 102, 101, 103, 103, 99, 104};
    size_t index = 0;
    auto read = [&](uint64_t* stamp, void** image) {
        if (index == std::size(stamps)) return false;
        *stamp = stamps[index];
        *image = &stamps[index++];
        return true;
    };
    uint64_t shown = 0;
    void* image = nullptr;
    for (auto expected : {100u, 102u, 103u}) {
        assert(sequence.acquire(read,shown,image));
        assert(shown == expected && *static_cast<uint64_t*>(image) == shown);
    }
    assert(!sequence.acquire(read,shown,image) && shown == 103 && image == &stamps[3]);
    assert(sequence.acquire(read,shown,image) && shown == 104 && sequence.rejected == 3);
    assert(!sequence.acquire(read,shown,image) && shown == 104);
    sequence = {};
    index = 0;
    assert(sequence.acquire(read,shown,image) && shown == 100);

    const uint8_t raw[] = {0,0,0,64, 0,0,0,0, 0,0,0,32, 0,0,72,0};
    uint8_t filled[sizeof(raw)]{};
    fillDepthNeighbours(raw,filled,4,2);
    assert(filled[2]==64 && filled[3]==64 && filled[7]==0);
    assert(filled[1]==0 && filled[4]==0 && filled[6]==72);
    assert(filled[11]==32 && filled[13]==72 && filled[15]==72);
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> ctx;
    assert(SUCCEEDED(D3D11CreateDevice(nullptr,D3D_DRIVER_TYPE_WARP,nullptr,0,nullptr,0,
        D3D11_SDK_VERSION,&device,nullptr,&ctx)));
    auto texture = [&](DXGI_FORMAT format,const void* values) {
        D3D11_TEXTURE2D_DESC d{};
        d.Width = 4;
        d.Height = 2;
        d.Format = format;
        d.SampleDesc.Count = d.ArraySize = d.MipLevels = 1;
        d.BindFlags = D3D11_BIND_SHADER_RESOURCE;
        if (format == DXGI_FORMAT_R32_TYPELESS) d.BindFlags |= D3D11_BIND_DEPTH_STENCIL;
        D3D11_SUBRESOURCE_DATA data{values,16,0};
        ComPtr<ID3D11Texture2D> t;
        assert(SUCCEEDED(device->CreateTexture2D(&d,&data,&t)));
        return t;
    };
    BeamDepthCapture capture;
    std::array<uint8_t,8> grid{};
    const uint32_t alpha[] = {0x40000000,0x40000000,0x20000000,0x20000000,
                              0x10000000,0x10000000,0x08000000,0x08000000};
    auto color = texture(DXGI_FORMAT_R8G8B8A8_UNORM,alpha);
    BeamDepthCapture::Eye direct[] = {
        {color.Get(),{0,0,.5f,1},{0,0,0,1}}, {color.Get(),{.5f,0,1,1},{0,0,0,1}}
    };
    auto sample = [&](const BeamDepthCapture::Eye (&eyes)[2]) {
        assert(capture.capture(device.Get(),ctx.Get(),eyes,2,2));
        assert(capture.read(ctx.Get(),grid.data(),8,0));
        assert(!capture.read(ctx.Get(),grid.data(),8,0));
    };
    sample(direct);
    assert(grid[1]==64 && grid[2]==32 && grid[4]==16 && grid.back()==8);
    const uint32_t thin[] = {0x40000000,0,0,0,0,0,0,0x20000000};
    auto edge = texture(DXGI_FORMAT_R8G8B8A8_UNORM,thin);
    direct[0].texture = direct[1].texture = edge.Get();
    assert(capture.capture(device.Get(),ctx.Get(),direct,1,1));
    assert(capture.read(ctx.Get(),grid.data(),2,0));
    assert(grid[0]==64 && grid[1]==32);
    sample(direct);
    assert(grid[0]==64 && grid[1]==0 && grid[6]==0 && grid[7]==32);
    // Infinite far plane, near=.1. Standard right-handed and reversed Z,
    // split viewports, with a vertical flip on the right.
    const float depth[] = {.9f,.9f,.1f,.1f,.95f,.95f,.025f,.025f};
    auto z = texture(DXGI_FORMAT_R32_TYPELESS,depth);
    BeamDepthCapture::Eye steam[] = {
        {z.Get(),{0,0,.5f,1},{-1,-.1f,-1,0}}, {z.Get(),{.5f,1,1,0},{0,.1f,-1,0}}
    };
    sample(steam);
    assert(grid[1]==64 && grid[2]==16 && grid[4]==32 && grid.back()==64);
    steam[1].projection[1]=0;
    assert(!capture.capture(device.Get(),ctx.Get(),steam,2,2));
    assert(!capture.read(ctx.Get(),grid.data(),8,0));
    steam[1].texture=nullptr;
    assert(!capture.capture(device.Get(),ctx.Get(),steam,2,2));
    puts("Direct alpha, OpenVR projections, eye bounds, stale and missing depth passed");
#ifdef BEAM_NVENC
    nvenc();
#endif
}
