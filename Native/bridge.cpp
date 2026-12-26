#include "alvr.h"
#include <EGL/egl.h>
#include <EGL/eglext.h>
#include <GLES3/gl3.h>
#include <GLES2/gl2ext.h>
#include <android/hardware_buffer.h>
#include <android/log.h>
#include <chrono>
#include <cmath>
#include <cstring>
#include <mutex>
#include <vector>

namespace {
std::mutex frameLock;
bool decoding;
void* pending;
uint64_t timestamp;
uint64_t burstAgeNs;
GLuint destination;
int generation, width, height;
bool failed;
bool rejectedPose;
GLuint program;
EGLContext context;
bool releaseFences;

GLuint compile(GLenum type, const char* source) {
    GLuint shader = glCreateShader(type);
    glShaderSource(shader, 1, &source, nullptr);
    glCompileShader(shader);
    GLint ok;
    glGetShaderiv(shader, GL_COMPILE_STATUS, &ok);
    if (!ok) {
        char log[1024]{};
        glGetShaderInfoLog(shader, sizeof(log), nullptr, log);
        __android_log_print(ANDROID_LOG_ERROR, "AVTL", "Shader: %s", log);
        glDeleteShader(shader);
        return 0;
    }
    return shader;
}

GLuint copyProgram() {
    const auto vertex = compile(GL_VERTEX_SHADER, R"(#version 300 es
        out vec2 uv;
        void main() {
            vec2 p = vec2((gl_VertexID << 1) & 2, gl_VertexID & 2);
            uv = vec2(p.x, 1.0 - p.y);
            gl_Position = vec4(p * 2.0 - 1.0, 0.0, 1.0);
        })");
    const auto fragment = compile(GL_FRAGMENT_SHADER, R"(#version 300 es
        #extension GL_OES_EGL_image_external_essl3 : require
        precision highp float;
        uniform samplerExternalOES video;
        in vec2 uv;
        out vec4 color;
        void main() { color = vec4(texture(video, uv).rgb, 1.0); })");
    auto id = glCreateProgram();
    if (vertex) glAttachShader(id, vertex);
    if (fragment) glAttachShader(id, fragment);
    glLinkProgram(id);
    glDeleteShader(vertex);
    glDeleteShader(fragment);
    GLint linked;
    glGetProgramiv(id, GL_LINK_STATUS, &linked);
    if (!linked || !vertex || !fragment) {
        glDeleteProgram(id);
        return 0;
    }
    return id;
}

// Return the decoder image with the copy's completion fence, not just a CPU reference.
// ImageReader then prevents the codec from reusing the pixels while GLES samples them.
bool releaseAfterCopy(EGLDisplay display) {
    static auto create = reinterpret_cast<PFNEGLCREATESYNCKHRPROC>(eglGetProcAddress("eglCreateSyncKHR"));
    static auto destroy = reinterpret_cast<PFNEGLDESTROYSYNCKHRPROC>(eglGetProcAddress("eglDestroySyncKHR"));
    static auto duplicate = reinterpret_cast<PFNEGLDUPNATIVEFENCEFDANDROIDPROC>(eglGetProcAddress("eglDupNativeFenceFDANDROID"));
    if (!create || !destroy || !duplicate) return false;
    const EGLint attributes[] = {EGL_NONE};
    auto sync = create(display, EGL_SYNC_NATIVE_FENCE_ANDROID, attributes);
    if (sync == EGL_NO_SYNC_KHR) return false;
    glFlush();
    int fd = duplicate(display, sync);
    destroy(display, sync);
    return fd >= 0 && avtl_release_frame(timestamp, fd);
}

// Run only on Unity's GLES thread. Decoder buffers expire on the next dequeue;
// copy to an ordinary persistent texture so both eyes can reuse a skipped frame.
bool copyFrame() {
    static auto clientBuffer = reinterpret_cast<PFNEGLGETNATIVECLIENTBUFFERANDROIDPROC>(eglGetProcAddress("eglGetNativeClientBufferANDROID"));
    static auto createImage = reinterpret_cast<PFNEGLCREATEIMAGEKHRPROC>(eglGetProcAddress("eglCreateImageKHR"));
    static auto destroyImage = reinterpret_cast<PFNEGLDESTROYIMAGEKHRPROC>(eglGetProcAddress("eglDestroyImageKHR"));
    static auto bindImage = reinterpret_cast<PFNGLEGLIMAGETARGETTEXTURE2DOESPROC>(eglGetProcAddress("glEGLImageTargetTexture2DOES"));
    if (!clientBuffer || !createImage || !destroyImage || !bindImage) return false;
    auto display = eglGetCurrentDisplay();
    if (display == EGL_NO_DISPLAY) return false;
    if (context != eglGetCurrentContext() || !program) {
        context = eglGetCurrentContext();
        const char* extensions = eglQueryString(display, EGL_EXTENSIONS);
        releaseFences = extensions && std::strstr(extensions, "EGL_ANDROID_native_fence_sync");
        program = copyProgram();
        if (!program) return false;
    }
    auto buffer = clientBuffer(static_cast<AHardwareBuffer*>(pending));
    const EGLint attrs[] = { EGL_IMAGE_PRESERVED_KHR, EGL_TRUE, EGL_NONE };
    auto image = createImage(display, EGL_NO_CONTEXT, EGL_NATIVE_BUFFER_ANDROID, buffer, attrs);
    if (image == EGL_NO_IMAGE_KHR) return false;

    GLint oldFbo, oldUnit, oldProgram, oldTexture, oldSampler, viewport[4];
    GLboolean mask[4];
    glGetIntegerv(GL_DRAW_FRAMEBUFFER_BINDING, &oldFbo);
    glGetIntegerv(GL_CURRENT_PROGRAM, &oldProgram);
    glGetIntegerv(GL_ACTIVE_TEXTURE, &oldUnit);
    glGetIntegerv(GL_VIEWPORT, viewport);
    glGetBooleanv(GL_COLOR_WRITEMASK, mask);
    glActiveTexture(GL_TEXTURE0);
    glGetIntegerv(GL_TEXTURE_BINDING_EXTERNAL_OES, &oldTexture);
    glGetIntegerv(GL_SAMPLER_BINDING, &oldSampler);
    glBindSampler(0, 0);
    const GLenum caps[] = { GL_BLEND, GL_SCISSOR_TEST, GL_CULL_FACE, GL_DEPTH_TEST, GL_STENCIL_TEST, GL_RASTERIZER_DISCARD };
    GLboolean enabled[sizeof(caps) / sizeof(*caps)];
    for (size_t i = 0; i < sizeof(enabled); ++i) {
        enabled[i] = glIsEnabled(caps[i]);
        if (enabled[i]) glDisable(caps[i]);
    }
    GLuint texture, fbo;
    glGenTextures(1, &texture);
    glBindTexture(GL_TEXTURE_EXTERNAL_OES, texture);
    glTexParameteri(GL_TEXTURE_EXTERNAL_OES, GL_TEXTURE_MIN_FILTER, GL_LINEAR);
    glTexParameteri(GL_TEXTURE_EXTERNAL_OES, GL_TEXTURE_MAG_FILTER, GL_LINEAR);
    bindImage(GL_TEXTURE_EXTERNAL_OES, image);
    glGenFramebuffers(1, &fbo);
    glBindFramebuffer(GL_DRAW_FRAMEBUFFER, fbo);
    glFramebufferTexture2D(GL_DRAW_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, GL_TEXTURE_2D, destination, 0);
    bool ok = glCheckFramebufferStatus(GL_DRAW_FRAMEBUFFER) == GL_FRAMEBUFFER_COMPLETE;
    if (ok) {
        glViewport(0, 0, width, height);
        glColorMask(true, true, true, true);
        glUseProgram(program);
        glDrawArrays(GL_TRIANGLES, 0, 3);
        if (releaseFences && !releaseAfterCopy(display)) {
            releaseFences = false;
            __android_log_print(ANDROID_LOG_WARN, "AVTL", "Using synchronous decoder image release");
        }
        if (!releaseFences) glFinish();
        ok = glGetError() == GL_NO_ERROR;
    }
    glUseProgram(oldProgram);
    glBindFramebuffer(GL_DRAW_FRAMEBUFFER, oldFbo);
    glBindTexture(GL_TEXTURE_EXTERNAL_OES, oldTexture);
    glBindSampler(0, oldSampler);
    glActiveTexture(oldUnit);
    glViewport(viewport[0], viewport[1], viewport[2], viewport[3]);
    glColorMask(mask[0], mask[1], mask[2], mask[3]);
    for (size_t i = 0; i < sizeof(enabled); ++i) {
        if (enabled[i]) glEnable(caps[i]);
    }
    glDeleteFramebuffers(1, &fbo);
    glDeleteTextures(1, &texture);
    destroyImage(display, image);
    return ok;
}

void render(int ticket) {
    std::lock_guard<std::mutex> guard(frameLock);
    if (!pending || generation != ticket) return;
    failed = !copyFrame();
    if (!failed) alvr_report_submit(timestamp, 0);
    pending = nullptr;
}
}

extern "C" {
void avtl_init(void* vm, void* activity, int w, int h, float hz) {
    burstAgeNs = hz > 0 ? static_cast<uint64_t>(1.5e9 / hz) : 0;
    alvr_initialize_android_context(vm, activity);
    alvr_initialize_logging();
    AlvrClientCapabilities caps{};
    caps.default_view_width = w;
    caps.default_view_height = h;
    caps.refresh_rates = &hz;
    caps.refresh_rates_count = 1;
    caps.encoder_high_profile = true;
    caps.preferred_encoding_gamma = 1;
    alvr_initialize(caps);
}

void avtl_stop_decoder() {
    std::lock_guard<std::mutex> guard(frameLock);
    pending = nullptr;
    failed = false;
    rejectedPose = false;
    if (decoding) alvr_destroy_decoder();
    decoding = false;
}

int avtl_poll(int* w, int* h) {
    AlvrEvent e{};
    while (alvr_poll_event(&e)) {
        switch (e.tag) {
        case ALVR_EVENT_HUD_MESSAGE_UPDATED: return 1;
        case ALVR_EVENT_STREAMING_STARTED:
            if (e.STREAMING_STARTED.enable_foveated_encoding || e.STREAMING_STARTED.enable_hdr) return -1;
            {
                // ALVR maps a source menu click onto the emulated Touch system button.
                const uint64_t inputs[] = {
                    alvr_path_string_to_id("/user/hand/left/input/trigger/value"),
                    alvr_path_string_to_id("/user/hand/right/input/trigger/value"),
                    alvr_path_string_to_id("/user/hand/right/input/thumbstick/x"),
                    alvr_path_string_to_id("/user/hand/right/input/thumbstick/y"),
                    // ALVR's automatic mapping enables the touch binding with the click path.
                    alvr_path_string_to_id("/user/hand/right/input/thumbstick/click"),
                    alvr_path_string_to_id("/user/hand/right/input/thumbstick/touch"),
                    alvr_path_string_to_id("/user/hand/left/input/menu/click")
                };
                alvr_send_custom_interaction_profile(alvr_path_string_to_id("/user/hand/left"),
                    inputs, sizeof(inputs) / sizeof(*inputs));
            }
            *w = width = e.STREAMING_STARTED.view_width * 2;
            *h = height = e.STREAMING_STARTED.view_height;
            return 2;
        case ALVR_EVENT_STREAMING_STOPPED: return 3;
        case ALVR_EVENT_DECODER_CONFIG:
            if (!decoding) {
                std::vector<uint8_t> bytes(alvr_get_decoder_config(nullptr));
                if (bytes.empty()) return -2;
                alvr_get_decoder_config(reinterpret_cast<char*>(bytes.data()));
                AlvrDecoderConfig cfg{};
                cfg.codec = e.DECODER_CONFIG.codec;
                // The Beam's Qualcomm decoder can reject the transition from ALVR's
                // placeholder 512x1024 format to the side-by-side size on the first frame.
                AlvrMediacodecOption options[] = {
                    {"width", ALVR_MEDIACODEC_PROP_TYPE_INT32, {}},
                    {"height", ALVR_MEDIACODEC_PROP_TYPE_INT32, {}},
                    {"low-latency", ALVR_MEDIACODEC_PROP_TYPE_INT32, {}},
                    {"vendor.qti-ext-dec-low-latency.enable", ALVR_MEDIACODEC_PROP_TYPE_INT32, {}}
                };
                options[0].value.int32 = width;
                options[1].value.int32 = height;
                options[2].value.int32 = options[3].value.int32 = 1;
                cfg.options = options;
                cfg.options_count = sizeof(options) / sizeof(*options);
                cfg.max_buffering_frames = 2;
                cfg.buffering_history_weight = 0;
                cfg.config_buffer = bytes.data();
                cfg.config_buffer_size = bytes.size();
                alvr_create_decoder(cfg);
                decoding = true;
            }
            break;
        default: break;
        }
    }
    return 0;
}

void avtl_trigger(int hand, int pressed) {
    static const uint64_t triggers[] = {
        alvr_path_string_to_id("/user/hand/left/input/trigger/value"),
        alvr_path_string_to_id("/user/hand/right/input/trigger/value")
    };
    AlvrButtonValue button{};
    button.tag = ALVR_BUTTON_VALUE_SCALAR;
    button.scalar = pressed ? 1.0f : 0.0f;
    alvr_send_button(triggers[hand == 1], button);
}

void avtl_stick(float x, float y, int touched) {
    static const auto axisX = alvr_path_string_to_id("/user/hand/right/input/thumbstick/x");
    static const auto axisY = alvr_path_string_to_id("/user/hand/right/input/thumbstick/y");
    static const auto touch = alvr_path_string_to_id("/user/hand/right/input/thumbstick/touch");
    AlvrButtonValue value{};
    value.tag = ALVR_BUTTON_VALUE_SCALAR;
    value.scalar = x;
    alvr_send_button(axisX, value);
    value.scalar = y;
    alvr_send_button(axisY, value);
    value.tag = ALVR_BUTTON_VALUE_BINARY;
    value.binary = touched != 0;
    alvr_send_button(touch, value);
}

void avtl_dashboard(int pressed) {
    static const auto menu = alvr_path_string_to_id("/user/hand/left/input/menu/click");
    AlvrButtonValue button{};
    button.tag = ALVR_BUTTON_VALUE_BINARY;
    button.binary = pressed != 0;
    alvr_send_button(menu, button);
}

void avtl_track(const AlvrPose* pose, const float* velocity, const float* angular,
                const AlvrPose* leftAim, const AlvrPose* rightAim, const AlvrPose* left, const AlvrPose* right) {
    static const auto headId = alvr_path_string_to_id("/user/head");
    static const auto leftId = alvr_path_string_to_id("/user/hand/left");
    static const auto rightId = alvr_path_string_to_id("/user/hand/right");
    AlvrDeviceMotion motions[3]{};
    int count = 1;
    motions[0].device_id = headId;
    motions[0].pose = *pose;
    for (int i = 0; i < 3; ++i) {
        motions[0].linear_velocity[i] = velocity[i];
        motions[0].angular_velocity[i] = angular[i];
    }
    if (leftAim) {
        motions[count].device_id = leftId;
        motions[count++].pose = *leftAim;
    }
    if (rightAim) {
        motions[count].device_id = rightId;
        motions[count++].pose = *rightAim;
    }
    const AlvrPose* hands[] = {left, right};
    using namespace std::chrono;
    auto ns = duration_cast<nanoseconds>(steady_clock::now().time_since_epoch()).count();
    alvr_send_tracking(ns, motions, count, hands, nullptr);
}

static int acquire(void* texture, AlvrViewParams* views, uint64_t maxAgeNs) {
    std::unique_lock<std::mutex> guard(frameLock, std::try_to_lock);
    if (!guard.owns_lock()) return 0;
    if (pending || !decoding) return 0;
    if (failed) return -1;
    if (!avtl_get_frame_bounded(&timestamp, &pending, maxAgeNs)) return 0;
    AlvrViewParams next[2]{};
    alvr_report_compositor_start(timestamp, next);
    for (const auto& view : next) {
        const auto& q = view.pose.orientation;
        const float norm = q.x*q.x + q.y*q.y + q.z*q.z + q.w*q.w;
        const auto& f = view.fov;
        if (!(std::abs(norm - 1.0f) < .05f && f.left < 0 && f.right > 0 &&
              f.down < 0 && f.up > 0 && f.left > -1.57f && f.right < 1.57f &&
              f.down > -1.57f && f.up < 1.57f)) {
            if (!rejectedPose) __android_log_print(ANDROID_LOG_WARN, "AVTL", "Rejected invalid stereo metadata");
            rejectedPose = true;
            pending = nullptr;
            return 0;
        }
    }
    rejectedPose = false;
    views[0] = next[0];
    views[1] = next[1];
    destination = static_cast<GLuint>(reinterpret_cast<uintptr_t>(texture));
    return ++generation;
}

int avtl_acquire(void* texture, AlvrViewParams* views) {
    return acquire(texture, views, burstAgeNs);
}

int avtl_try_acquire(void* texture, AlvrViewParams* views) {
    return acquire(texture, views, 0);
}

void (*avtl_renderer())(int) { return render; }
}
