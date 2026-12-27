#pragma once
#include <d3d11.h>
#include <d3dcompiler.h>
#include <wrl/client.h>
#include <cmath>
#include <cstdint>
#include <cstring>

#pragma comment(lib, "d3dcompiler.lib")

// One small readback per stereo frame. Direct packs inverse depth in alpha;
// OpenVR supplies a hardware depth texture and an independent projection per eye.
class BeamDepthCapture {
    template<class T> using Ptr = Microsoft::WRL::ComPtr<T>;
    Ptr<ID3D11ComputeShader> shader;
    Ptr<ID3D11Buffer> parameters, result, staging;
    Ptr<ID3D11UnorderedAccessView> uav;
    bool attempted = false, pending = false;
    unsigned capacity = 0, bytes = 0;

    bool init(ID3D11Device* device) {
        attempted = true;
        static const char code[] = R"(
            Texture2D<float4> leftEye : register(t0);
            Texture2D<float4> rightEye : register(t1);
            RWBuffer<uint> grid : register(u0);
            cbuffer Config : register(b0) { float4 bounds[2]; float4 projection[2]; uint4 outputSize; }
            uint code(uint eye, float2 uv, uint2 size) {
                uv = lerp(bounds[eye].xy, bounds[eye].zw, uv);
                int3 p = int3(min(uv * size, size-1), 0);
                float4 sampleValue = eye == 0 ? leftEye.Load(p) : rightEye.Load(p);
                float4 m = projection[eye];
                uint value = 0;
                if (m.w == 1) value = (uint)round(sampleValue.a * 255);
                else if (sampleValue.r > 0 && sampleValue.r < 1) {
                    // Invert clip.z / clip.w for a perspective projection (w = +/-z).
                    float invZ = abs((sampleValue.r*m.z - m.x)/m.y);
                    if (invZ >= 1.0/32 && invZ <= 4) value = (uint)round(64*invZ);
                }
                return min(value,254u);
            }
            [numthreads(8, 8, 1)]
            void main(uint3 tid : SV_DispatchThreadID) {
                uint2 dims = outputSize.xy;
                if (tid.x >= 2*dims.x || tid.y >= dims.y) return;
                uint eye = tid.x >= dims.x ? 1 : 0;
                uint w,h;
                if (eye == 0) leftEye.GetDimensions(w,h);
                else rightEye.GetDimensions(w,h);
                uint2 size = uint2(w,h);
                float2 origin = float2(tid.x-eye*dims.x, tid.y);
                uint value;
                if (all(abs(bounds[eye].zw-bounds[eye].xy)*size <= dims)) {
                    value = code(eye,(origin+.5)/dims,size);
                } else {
                    // Preserve narrow foreground features instead of sampling a
                    // single (possibly empty) pixel in each reduction footprint.
                    value = max(max(code(eye,(origin+float2(.25,.25))/dims,size),
                                    code(eye,(origin+float2(.75,.25))/dims,size)),
                                max(code(eye,(origin+float2(.25,.75))/dims,size),
                                    code(eye,(origin+float2(.75,.75))/dims,size)));
                }
                grid[tid.y * (2*dims.x) + tid.x] = value;
            })";
        Ptr<ID3DBlob> blob;
        if (FAILED(D3DCompile(code,sizeof(code)-1,nullptr,nullptr,nullptr,"main","cs_5_0",
                              D3DCOMPILE_OPTIMIZATION_LEVEL3,0,&blob,nullptr)) ||
            FAILED(device->CreateComputeShader(blob->GetBufferPointer(),blob->GetBufferSize(),nullptr,&shader)))
            return false;
        D3D11_BUFFER_DESC b{};
        b.ByteWidth = 80;
        b.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
        return SUCCEEDED(device->CreateBuffer(&b,nullptr,&parameters));
    }

    bool reserve(ID3D11Device* device, unsigned count) {
        if (count <= capacity) return true;
        capacity = 0;
        staging.Reset(); uav.Reset(); result.Reset();
        D3D11_BUFFER_DESC b{};
        b.ByteWidth = (count + 3u) & ~3u;
        b.BindFlags = D3D11_BIND_UNORDERED_ACCESS;
        if (FAILED(device->CreateBuffer(&b,nullptr,&result))) return false;
        D3D11_UNORDERED_ACCESS_VIEW_DESC desc{};
        desc.Format = DXGI_FORMAT_R8_UINT;
        desc.ViewDimension = D3D11_UAV_DIMENSION_BUFFER;
        desc.Buffer.NumElements = b.ByteWidth;
        if (FAILED(device->CreateUnorderedAccessView(result.Get(),&desc,&uav))) return false;
        b.BindFlags = 0;
        b.Usage = D3D11_USAGE_STAGING;
        b.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        if (FAILED(device->CreateBuffer(&b,nullptr,&staging))) return false;
        capacity = b.ByteWidth;
        return true;
    }

public:
    struct Eye {
        ID3D11Texture2D* texture;
        float bounds[4];
        float projection[4];
    };

    bool capture(ID3D11Device* device, ID3D11DeviceContext* ctx, const Eye (&eyes)[2],
                 unsigned width, unsigned height) {
        pending = false;
        if (!width || !height || width > 1920 || height > 2160) return false;
        bytes = width*height*2;
        if ((!attempted && !init(device)) || !parameters || !reserve(device,bytes)) return false;
        Ptr<ID3D11ShaderResourceView> views[2];
        struct { float bounds[2][4], projection[2][4]; UINT size[4]; } config{};
        config.size[0] = width;
        config.size[1] = height;
        for (unsigned i = 0; i < 2; ++i) {
            const auto& e = eyes[i];
            if (!e.texture) return false;
            D3D11_TEXTURE2D_DESC d{};
            e.texture->GetDesc(&d);
            if (d.SampleDesc.Count != 1 || d.ArraySize != 1 || !(d.BindFlags & D3D11_BIND_SHADER_RESOURCE))
                return false;
            for (int j = 0; j < 4; ++j) {
                if (!(e.bounds[j] >= 0 && e.bounds[j] <= 1) || !std::isfinite(e.projection[j])) return false;
                config.bounds[i][j] = e.bounds[j];
                config.projection[i][j] = e.projection[j];
            }
            if (e.bounds[0] == e.bounds[2] || e.bounds[1] == e.bounds[3]) return false;
            D3D11_SHADER_RESOURCE_VIEW_DESC srv{};
            srv.ViewDimension = D3D11_SRV_DIMENSION_TEXTURE2D;
            srv.Texture2D.MipLevels = 1;
            if (e.projection[3] == 1) {
                if (d.Format != DXGI_FORMAT_R8G8B8A8_UNORM) return false;
                srv.Format = d.Format;
            } else {
                if (std::abs(e.projection[1]) < 1e-7f || std::abs(std::abs(e.projection[2])-1) > .001f ||
                    e.projection[3] != 0) return false;
                switch (d.Format) {
                case DXGI_FORMAT_R32_TYPELESS: case DXGI_FORMAT_R32_FLOAT: srv.Format = DXGI_FORMAT_R32_FLOAT; break;
                case DXGI_FORMAT_R24G8_TYPELESS: srv.Format = DXGI_FORMAT_R24_UNORM_X8_TYPELESS; break;
                case DXGI_FORMAT_R32G8X24_TYPELESS: srv.Format = DXGI_FORMAT_R32_FLOAT_X8X24_TYPELESS; break;
                case DXGI_FORMAT_R16_TYPELESS: srv.Format = DXGI_FORMAT_R16_UNORM; break;
                default: return false;
                }
            }
            if (FAILED(device->CreateShaderResourceView(e.texture,&srv,&views[i]))) return false;
        }
        // These are the encoder's own D3D11 contexts, never Unity's immediate context.
        ctx->UpdateSubresource(parameters.Get(),0,nullptr,&config,0,0);
        ID3D11ShaderResourceView* resources[] = {views[0].Get(),views[1].Get()};
        ctx->CSSetShader(shader.Get(),nullptr,0);
        ctx->CSSetConstantBuffers(0,1,parameters.GetAddressOf());
        ctx->CSSetShaderResources(0,2,resources);
        ctx->CSSetUnorderedAccessViews(0,1,uav.GetAddressOf(),nullptr);
        ctx->Dispatch((2*width+7)/8,(height+7)/8,1);
        resources[0] = resources[1] = nullptr;
        ID3D11UnorderedAccessView* empty = nullptr;
        ID3D11Buffer* none = nullptr;
        ctx->CSSetShaderResources(0,2,resources);
        ctx->CSSetUnorderedAccessViews(0,1,&empty,nullptr);
        ctx->CSSetConstantBuffers(0,1,&none);
        ctx->CSSetShader(nullptr,nullptr,0);
        ctx->CopyResource(staging.Get(),result.Get());
        pending = true;
        return true;
    }

    bool read(ID3D11DeviceContext* ctx, uint8_t* dst, unsigned size, UINT flags) {
        if (!pending || !dst || size != bytes) return false;
        pending = false;
        D3D11_MAPPED_SUBRESOURCE mapped{};
        if (FAILED(ctx->Map(staging.Get(),0,D3D11_MAP_READ,flags,&mapped))) return false;
        std::memcpy(dst,mapped.pData,bytes);
        ctx->Unmap(staging.Get(),0);
        return true;
    }
};
