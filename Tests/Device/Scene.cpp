// A bounded OpenVR scene for an idle SteamVR session. No game, mouse emulation,
// desktop capture or simulated SteamVR input: events must come from the client.
#define NOMINMAX
#include <windows.h>
#include <d3d11_1.h>
#include <wrl/client.h>
#include <openvr.h>
#include <cmath>
#include <cstdio>
#include <cstring>
#include <fstream>
#include <stdexcept>
#include <vector>

using Microsoft::WRL::ComPtr;
using namespace vr;

static void check(bool ok, const char* why) {
    if (!ok)
        throw std::runtime_error(why);
}

static IVRSystem* start(EVRApplicationType type) {
    EVRInitError e;
    auto system = VR_Init(&e, type);
    check(e == VRInitError_None, VR_GetVRInitErrorAsEnglishDescription(e));
    return system;
}

struct Point {
    float x, y, z;
};

static Point local(const HmdMatrix34_t& frame, const HmdMatrix34_t& pose, float z) {
    Point p{};
    for (int row = 0; row < 3; ++row) {
        float v = pose.m[row][3] + z * pose.m[row][2] - frame.m[row][3];
        p.x += v * frame.m[row][0];
        p.y += v * frame.m[row][1];
        p.z += v * frame.m[row][2];
    }
    return p;
}

static HmdMatrix34_t compose(const HmdMatrix34_t& a, const HmdMatrix34_t& b) {
    HmdMatrix34_t out{};
    for (int i = 0; i < 3; ++i)
        for (int j = 0; j < 4; ++j) {
            if (j == 3)
                out.m[i][j] = a.m[i][3];
            for (int k = 0; k < 3; ++k)
                out.m[i][j] += a.m[i][k] * b.m[k][j];
        }
    return out;
}

// Replay the production client's grip coordinates through the local SteamVR
// render model. The expected intersections come from the test camera, not ALVR.
static void verifyRays(const char* filename) {
    std::ifstream input(filename);
    check(input.good(), "Missing Unity grip replay");
    int count = 0, side, low;
    float x, y;
    while (input >> side >> low >> x >> y) {
        HmdMatrix34_t grip{};
        for (auto& row : grip.m)
            for (auto& v : row)
                check(bool(input >> v), "Incomplete grip matrix");
        for (auto& row : grip.m)
            row[3] -= .11f * row[2];
        // In OpenVR camera space +Z is behind both eyes. Reject a center-line
        // ray that passes the hit test but puts the Touch model in the picture.
        if (low)
            check(grip.m[1][3] + .20f < .25f * (grip.m[2][3] - .20f), "Low grip in view");
        else
            check(grip.m[2][3] > .20f, "Virtual controller intersects the viewing plane");
        VRControllerState_t state{};
        RenderModel_ControllerMode_State_t mode{};
        RenderModel_ComponentState_t part{};
        const auto name = side ? "oculus_quest2_controller_right" : "oculus_quest2_controller_left";
        check(VRRenderModels()->GetComponentState(name, "tip", &state, &mode, &part), "Missing OpenVR tip");
        auto tip = compose(grip, part.mTrackingToComponentLocal);
        if (low)
            check(std::abs(tip.m[0][3] - .12f) < .001f && std::abs(tip.m[1][3] + .36f) < .001f &&
                  std::abs(tip.m[2][3] + .16f) < .001f, "Low tip moved with aim");
        for (float depth : {.6f, 1.f, 2.f, 4.f}) {
            float t = (depth + tip.m[2][3]) / tip.m[2][2];
            // The low ray converges with the eye ray at 2 m, not at the viewer.
            float f = (depth - .16f) / (2.f - .16f);
            float dx = tip.m[0][3] - t * tip.m[0][2] - (low ? .12f + f * (2*x - .12f) : x * depth);
            float dy = tip.m[1][3] - t * tip.m[1][2] - (low ? -.36f + f * (2*y + .36f) : y * depth);
            if (!(t > 0 && std::hypot(dx, dy) < .005f)) {
                fprintf(stderr, "ray %d depth %.2f missed by %.3f, %.3f m\n", count, depth, dx, dy);
                throw std::runtime_error("Projected ray missed the target");
            }
        }
        ++count;
    }
    check(count == 10 && input.eof(), "Incomplete ray replay");
    printf("OpenVR: %d ray intersections passed at 0.6, 1, 2 and 4 m\n", count * 4);
}

struct Target {
    bool held = false;
    bool downInside = false;
    unsigned hits = 0, misses = 0;
    float x = 99, y = 99;
    bool valid = false;

    void sample(IVRSystem* system, const TrackedDevicePose_t* poses, const HmdMatrix34_t& head, int hand) {
        valid = false;
        auto id = system->GetTrackedDeviceIndexForControllerRole(hand ? TrackedControllerRole_RightHand
                                                                      : TrackedControllerRole_LeftHand);
        VRControllerState_t state{};
        if (id >= k_unMaxTrackedDeviceCount || !poses[id].bPoseIsValid ||
            !system->GetControllerState(id, &state, sizeof(state))) {
            held = downInside = false;
            return;
        }
        char model[256]{};
        system->GetStringTrackedDeviceProperty(id, Prop_RenderModelName_String, model, sizeof(model));
        RenderModel_ControllerMode_State_t mode{};
        RenderModel_ComponentState_t part{};
        if (!VRRenderModels()->GetComponentState(model, "tip", &state, &mode, &part))
            return;
        auto tip = compose(poses[id].mDeviceToAbsoluteTracking, part.mTrackingToComponentLocal);
        auto p = local(head, tip, 0);
        auto q = local(head, tip, -1);
        if (q.z >= p.z - .01f)
            return;
        float t = (-2.f - p.z) / (q.z - p.z);
        x = p.x + (q.x - p.x) * t;
        y = p.y + (q.y - p.y) * t;
        valid = t > 0;
        const bool inside = valid && std::abs(x) <= .09f && std::abs(y) <= .09f;
        bool pressed = (state.ulButtonPressed & ButtonMaskFromId(k_EButton_SteamVR_Trigger)) != 0;
        if (!held && pressed)
            downInside = inside;
        if (held && !pressed) {
            if (downInside && inside)
                ++hits;
            else
                ++misses;
        }
        held = pressed;
    }
};

struct Fixture {
    static constexpr int width = 1024, height = 576;
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext1> context;
    ComPtr<ID3D11Texture2D> textures[2];
    ComPtr<ID3D11RenderTargetView> views[2];
    IVRSystem* system;
    Target targets[2];
    VROverlayHandle_t overlay = 0, thumbnail = 0;
    unsigned overlayHits = 0, overlayMisses = 0, motionEvents = 0;
    float mouseX = -1, mouseY = -1;
    bool mouseDown = false;

    void reportDevices(const TrackedDevicePose_t* poses) {
        unsigned hands = 0, grips = 0;
        for (uint32_t id = 1; id < k_unMaxTrackedDeviceCount; ++id) {
            if (!poses[id].bPoseIsValid || !poses[id].bDeviceIsConnected)
                continue;
            char type[128]{};
            system->GetStringTrackedDeviceProperty(id, Prop_ControllerType_String, type, sizeof(type));
            if (strstr(type, "svl_hand_interaction"))
                ++hands;
            if (strstr(type, "oculus_touch"))
                ++grips;
        }
        printf(",\"hands\":%u,\"grips\":%u", hands, grips);
    }

    explicit Fixture(IVRSystem* vr) : system(vr) {
        int adapterIndex = -1;
        system->GetDXGIOutputInfo(&adapterIndex);
        ComPtr<IDXGIFactory1> factory;
        ComPtr<IDXGIAdapter1> adapter;
        check(SUCCEEDED(CreateDXGIFactory1(IID_PPV_ARGS(&factory))) && adapterIndex >= 0 &&
                  SUCCEEDED(factory->EnumAdapters1(adapterIndex, &adapter)),
              "SteamVR graphics adapter unavailable");
        ComPtr<ID3D11DeviceContext> ctx;
        check(SUCCEEDED(D3D11CreateDevice(adapter.Get(), D3D_DRIVER_TYPE_UNKNOWN, nullptr, 0, nullptr, 0,
                                          D3D11_SDK_VERSION, &device, nullptr, &ctx)) &&
                  SUCCEEDED(ctx.As(&context)),
              "D3D11 setup failed");
        D3D11_TEXTURE2D_DESC desc{};
        desc.Width = width;
        desc.Height = height;
        desc.MipLevels = desc.ArraySize = desc.SampleDesc.Count = 1;
        desc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
        desc.BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;
        for (int i = 0; i < 2; ++i)
            check(SUCCEEDED(device->CreateTexture2D(&desc, nullptr, &textures[i])) &&
                      SUCCEEDED(device->CreateRenderTargetView(textures[i].Get(), nullptr, &views[i])),
                  "Eye texture failed");
    }

    void draw(int index, int tick) {
        auto eye = static_cast<EVREye>(index);
        float l, r, top, bottom;
        system->GetProjectionRaw(eye, &l, &r, &top, &bottom);
        auto offset = system->GetEyeToHeadTransform(eye);
        auto x = [&](float point) { return LONG(width * ((point - offset.m[0][3]) * .5f - l) / (r - l)); };
        auto y = [&](float point) {
            return LONG(height * (-(point - offset.m[1][3]) * .5f - top) / (bottom - top));
        };
        // Stable, distinct backgrounds and a slowly moving timing marker. No flashing test stimulus.
        const float base[] = {index ? .52f : .16f, .40f, index ? .16f : .52f, 1};
        const float target[] = {targets[1].hits ? .22f : .8f, .83f, .83f, 1};
        const float ink[] = {.05f, .11f, .15f, 1};
        auto view = views[index].Get();
        context->ClearRenderTargetView(view, base);
        D3D11_RECT box{x(-.09f), y(.09f), x(.09f), y(-.09f)};
        D3D11_RECT cross[] = {{x(0) - 2, box.top, x(0) + 2, box.bottom},
                              {box.left, y(0) - 2, box.right, y(0) + 2}};
        LONG marker = 280 + tick % 440;
        D3D11_RECT stripe{marker, 150, marker + 32, 178};
        context->ClearView(view, target, &box, 1);
        context->ClearView(view, ink, cross, 2);
        context->ClearView(view, target, &stripe, 1);
        for (const auto& t : targets) {
            if (!t.valid || std::abs(t.x) > 1 || std::abs(t.y) > .6f)
                continue;
            D3D11_RECT cursor{x(t.x) - 5, y(t.y) - 5, x(t.x) + 5, y(t.y) + 5};
            context->ClearView(view, ink, &cursor, 1);
        }
        Texture_t texture{textures[index].Get(), TextureType_DirectX, ColorSpace_Gamma};
        auto e = VRCompositor()->Submit(eye, &texture);
        check(e == VRCompositorError_None, "Compositor refused eye texture");
    }

    void dashboard() {
        const char* key = "avtl.test.target";
        if (!overlay) {
            check(VROverlay()->CreateDashboardOverlay(key, "AVTL input test", &overlay, &thumbnail) ==
                      VROverlayError_None,
                  "Cannot create test-only dashboard");
            std::vector<unsigned> pixels(640 * 400, 0xff593a14);
            for (int y = 140; y < 260; ++y)
                for (int x = 260; x < 380; ++x)
                    pixels[y * 640 + x] = 0xffe0e0e0;
            HmdVector2_t scale{{640, 400}};
            check(VROverlay()->SetOverlayRaw(overlay, pixels.data(), 640, 400, 4) == VROverlayError_None &&
                      VROverlay()->SetOverlayMouseScale(overlay, &scale) == VROverlayError_None &&
                      VROverlay()->SetOverlayInputMethod(overlay, VROverlayInputMethod_Mouse) ==
                          VROverlayError_None,
                  "Cannot configure test target");
        }
        VROverlay()->ShowDashboard(key);
    }

    void run() {
        auto startTime = GetTickCount64();
        auto next = startTime;
        int frames = 0;
        TrackedDevicePose_t poses[k_unMaxTrackedDeviceCount]{};
        while (GetTickCount64() - startTime < 180000) {
            VREvent_t event{};
            while (system->PollNextEvent(&event, sizeof(event))) {
                if (event.eventType == VREvent_Quit) {
                    system->AcknowledgeQuit_Exiting();
                    return;
                }
            }
            DWORD bytes = 0;
            if (!PeekNamedPipe(GetStdHandle(STD_INPUT_HANDLE), nullptr, 0, nullptr, &bytes, nullptr))
                break;
            if (bytes) {
                char command;
                DWORD read;
                if (!ReadFile(GetStdHandle(STD_INPUT_HANDLE), &command, 1, &read, nullptr) || command == 'q')
                    break;
                if (command == 'd')
                    dashboard();
            }
            auto e = VRCompositor()->WaitGetPoses(poses, k_unMaxTrackedDeviceCount, nullptr, 0);
            check(e == VRCompositorError_None, "SteamVR pose acquisition failed");
            if (!poses[0].bPoseIsValid)
                continue;
            for (int i = 0; i < 2; ++i)
                targets[i].sample(system, poses, poses[0].mDeviceToAbsoluteTracking, i);
            for (int i = 0; i < 2; ++i)
                draw(i, frames);
            context->Flush();
            ++frames;
            while (overlay && VROverlay()->PollNextOverlayEvent(overlay, &event, sizeof(event))) {
                if (event.eventType == VREvent_FocusLeave) {
                    mouseX = mouseY = -1;
                    mouseDown = false;
                }
                if (event.eventType != VREvent_MouseMove && event.eventType != VREvent_MouseButtonDown &&
                    event.eventType != VREvent_MouseButtonUp)
                    continue;
                if (event.eventType == VREvent_MouseMove)
                    ++motionEvents;
                else if (event.data.mouse.button != VRMouseButton_Left)
                    continue;
                mouseX = event.data.mouse.x;
                mouseY = event.data.mouse.y;
                bool inside = std::abs(mouseX - 320) <= 60 && std::abs(mouseY - 200) <= 60;
                if (event.eventType == VREvent_MouseButtonDown)
                    mouseDown = inside;
                if (event.eventType == VREvent_MouseButtonUp) {
                    if (mouseDown && inside)
                        ++overlayHits;
                    else
                        ++overlayMisses;
                    mouseDown = false;
                }
            }
            if (GetTickCount64() < next)
                continue;
            check(VRApplications()->GetCurrentSceneProcessId() == GetCurrentProcessId(),
                  "Test scene lost focus");
            next = GetTickCount64() + 50;
            printf("{\"frames\":%d,\"dashboard\":%d,\"testPanel\":%d,\"mouse\":[%.2f,%.2f],\"clicks\":%u,"
                   "\"misses\":%u",
                   frames, VROverlay()->IsDashboardVisible(),
                   overlay && VROverlay()->IsActiveDashboardOverlay(overlay), mouseX, mouseY, overlayHits,
                   overlayMisses);
            for (int i = 0; i < 2; ++i) {
                auto& t = targets[i];
                printf(",\"%s\":{\"valid\":%d,\"x\":%.4f,\"y\":%.4f,\"held\":%d,\"hits\":%u,\"misses\":%u}",
                       i ? "right" : "left", t.valid, t.x, t.y, t.held, t.hits, t.misses);
            }
            printf(",\"moves\":%u", motionEvents);
            reportDevices(poses);
            puts("}");
            fflush(stdout);
        }
    }
    ~Fixture() {
        if (overlay)
            VROverlay()->DestroyOverlay(overlay);
        if (thumbnail)
            VROverlay()->DestroyOverlay(thumbnail);
    }
};

int main(int argc, char** argv) {
    try {
        start(VRApplication_Background);
        if (argc == 3 && !strcmp(argv[1], "--check-rays")) {
            verifyRays(argv[2]);
            VR_Shutdown();
            return 0;
        }
        check(VRApplications()->GetCurrentSceneProcessId() == 0, "Close the current VR scene first");
        VR_Shutdown();
        Fixture(start(VRApplication_Scene)).run();
        VR_Shutdown();
        return 0;
    } catch (const std::exception& e) {
        fprintf(stderr, "%s\n", e.what());
        VR_Shutdown();
        return 1;
    }
}
