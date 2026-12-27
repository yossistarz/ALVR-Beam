#pragma once
#include <cstdint>

struct FrameSequence {
    uint64_t last = 0;
    unsigned rejected = 0;

    // ImageReader holds at most two waiting images. A second dequeue releases
    // the stale image; never publish its pose or consume its depth.
    template<class Read>
    bool acquire(Read read, uint64_t& stamp, void*& image) {
        for (int i = 0; i < 2; ++i) {
            uint64_t next = 0;
            void* buffer = nullptr;
            if (!read(&next, &buffer)) break;
            if (buffer && next > last && next <= INT64_MAX) {
                stamp = last = next;
                image = buffer;
                return true;
            }
            ++rejected;
        }
        return false;
    }
};
