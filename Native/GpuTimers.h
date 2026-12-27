#pragma once
#include <EGL/egl.h>
#include <GLES3/gl3.h>
#include <GLES2/gl2ext.h>
#include <atomic>
#include <cstring>

// Render-thread-only query objects; the Unity thread only reads completed samples.
class GpuTimers {
    EGLContext context = EGL_NO_CONTEXT;
    PFNGLGENQUERIESEXTPROC generate = nullptr;
    PFNGLQUERYCOUNTEREXTPROC stamp = nullptr;
    PFNGLGETQUERYIVEXTPROC get = nullptr;
    PFNGLGETQUERYOBJECTUIVEXTPROC available = nullptr;
    PFNGLGETQUERYOBJECTUI64VEXTPROC result = nullptr;
    struct Stage {
        GLuint ids[2]{};
        bool pending = false;
        unsigned epoch = 0;
        std::atomic<unsigned> us{0};
    } stages[4];
    int active = -1;
    bool supported = false;
    unsigned epoch = 0;
    GLuint64 mask = 0;

    void init(EGLContext current) {
        context = current;
        active = -1;
        supported = false;
        for (auto& s : stages) {
            s.ids[0] = s.ids[1] = 0;
            s.pending = false;
            s.us = 0;
        }
        if (current == EGL_NO_CONTEXT) return;
        auto extensions = reinterpret_cast<const char*>(glGetString(GL_EXTENSIONS));
        if (!extensions || !std::strstr(extensions,"GL_EXT_disjoint_timer_query")) return;
        generate = reinterpret_cast<PFNGLGENQUERIESEXTPROC>(eglGetProcAddress("glGenQueriesEXT"));
        stamp = reinterpret_cast<PFNGLQUERYCOUNTEREXTPROC>(eglGetProcAddress("glQueryCounterEXT"));
        get = reinterpret_cast<PFNGLGETQUERYIVEXTPROC>(eglGetProcAddress("glGetQueryivEXT"));
        available = reinterpret_cast<PFNGLGETQUERYOBJECTUIVEXTPROC>(eglGetProcAddress("glGetQueryObjectuivEXT"));
        result = reinterpret_cast<PFNGLGETQUERYOBJECTUI64VEXTPROC>(eglGetProcAddress("glGetQueryObjectui64vEXT"));
        if (!generate || !stamp || !get || !available || !result) return;
        GLint bits = 0;
        get(GL_TIMESTAMP_EXT, GL_QUERY_COUNTER_BITS_EXT, &bits);
        supported = bits >= 30 && bits <= 64;
        if (supported) mask = ~GLuint64(0) >> (64-bits);
    }

public:
    void start(int index) {
        auto current = eglGetCurrentContext();
        if (current != context) init(current);
        if (!supported) return;
        active = -1;
        GLint disjoint = 0;
        glGetIntegerv(GL_GPU_DISJOINT_EXT,&disjoint);
        if (disjoint) ++epoch;
        auto& s = stages[index];
        if (s.pending) {
            GLuint ready = 0;
            available(s.ids[1],GL_QUERY_RESULT_AVAILABLE_EXT,&ready);
            if (!ready) return;
            GLuint64 a = 0, b = 0;
            result(s.ids[0],GL_QUERY_RESULT_EXT,&a);
            result(s.ids[1],GL_QUERY_RESULT_EXT,&b);
            GLuint64 ns = (b-a)&mask;
            if (s.epoch == epoch && ns && ns < 1000000000)
                s.us = static_cast<unsigned>((ns+999)/1000);
            s.pending = false;
        }
        if (!s.ids[0]) generate(2,s.ids);
        if (!s.ids[0] || !s.ids[1]) return;
        s.epoch = epoch;
        // Adreno can place both timestamps in the same binning pass unless
        // the profiled work is submitted separately. Never wait for completion.
        glFlush();
        stamp(s.ids[0],GL_TIMESTAMP_EXT);
        glFlush();
        active = index;
    }

    void finish(int index) {
        if (active != index || context != eglGetCurrentContext()) return;
        glFlush();
        stamp(stages[index].ids[1],GL_TIMESTAMP_EXT);
        stages[index].pending = true;
        active = -1;
    }

    unsigned take(int index) { return stages[index].us.exchange(0); }
};
