package com.avtl.beam;

import java.util.function.IntConsumer;

// A frame-polled app can miss a down/up pair sent in the same frame.
final class PadButton {
    interface Scheduler { void after(Runnable task, long delayMs); }
    private static final int MIN_PRESS_MS = 80;
    private final IntConsumer send;
    private final Scheduler scheduler;
    private long earliestUp;
    private boolean held, pending;
    private int stroke;

    PadButton(IntConsumer send, Scheduler scheduler) {
        this.send = send;
        this.scheduler = scheduler;
    }

    boolean held() { return held; }
    boolean pending() { return pending; }

    boolean press(long now) {
        if (held) return false;
        finishTap();
        stroke++;
        held = true;
        earliestUp = now + MIN_PRESS_MS;
        send.accept(1);
        return true;
    }

    void release(long now) {
        if (!held) return;
        held = false;
        pending = true;
        if (now >= earliestUp) finishTap();
        else {
            int id = stroke;
            scheduler.after(() -> {
                if (id == stroke) finishTap();
            },earliestUp-now);
        }
    }

    void tap(long now) {
        if (press(now)) release(now);
    }

    void finishTap() {
        if (!pending) return;
        pending = false;
        send.accept(0);
    }

    void cancel() {
        if (!held && !pending) return;
        held = pending = false;
        send.accept(0);
    }
}
