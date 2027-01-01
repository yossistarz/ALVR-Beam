package com.avtl.beam;

// Only aim samples may move the cursor. Touch owns a gesture until the last lift.
final class AirMouse {
    private enum State { IDLE, TAP, SCROLL, DRAG, RIGHT, MULTI, CANCEL }
    private State state = State.IDLE;
    private final PhoneInput.Sink sink;
    private final PadButton left, right;
    private final float density, slop;
    private final boolean relative;
    private final float speed;
    private float filteredX, filteredY;
    private long previous;
    private float x, y, fingerX, fingerY, remainder;
    private boolean horizontal;
    boolean tracked;
    String status = "";

    AirMouse(PhoneInput.Sink sink, PadButton left, PadButton right, float density, float slop,
             boolean relative, float speed) {
        this.sink = sink;
        this.left = left;
        this.right = right;
        this.density = density;
        this.slop = slop;
        this.relative = relative;
        this.speed = speed;
    }

    void aim(float nextX, float nextY, long now) {
        if (!tracked) {
            tracked = true;
            previous = now;
            filteredX = x = nextX;
            filteredY = y = nextY;
            if (!relative) absolute();
            return;
        }
        // Filter hand tremor more than deliberate sweeps, independently of frame rate.
        double gap = Math.hypot((nextX-filteredX)*160,(nextY-filteredY)*90);
        double tau = 75 - 55*Math.min(1,gap/4);
        float blend = (float)(1-Math.exp(-Math.max(0,now-previous)/tau));
        previous = now;
        filteredX += (nextX-filteredX)*blend;
        filteredY += (nextY-filteredY)*blend;
        float dx = filteredX-x, dy = filteredY-y;
        double degrees = Math.hypot(dx*160,dy*90);
        if (state == State.TAP) {
            if (degrees <= 1.4 || !left.press(now)) return;
            state = State.DRAG;
            status = "Dragging · Lift to drop";
        }
        if ((state != State.IDLE && state != State.DRAG) || left.pending() || right.pending()) {
            if (relative) {
                x = filteredX;
                y = filteredY;
            }
            return;
        }
        if (degrees * Math.max(1,speed) < .10) return;
        if (relative) {
            // A captured AR mouse returns to its anchor after every event.
            // Only send the change in aim, retaining sub-count motion.
            // Protocol 6 measures turns, not pixels. The focused surface owns
            // the projection. A 1/96 degree step is 1/8 of a legacy mouse count.
            int mx = Math.round(dx*160*96*speed), my = Math.round(dy*90*96*speed);
            if (mx == 0 && my == 0) return;
            x += mx/(160*96*speed);
            y += my/(90*96*speed);
            sink.send(-15,(mx << 16) | (my & 0xffff));
        } else {
            x = filteredX;
            y = filteredY;
            absolute();
        }
    }

    private int axis(float position) {
        float offset = (position-.5f)*2;
        // Preserve full edge travel with a lower gain near the centre.
        float gain = speed + Math.max(0,1-speed)*offset*offset;
        return Math.round(Math.max(0,Math.min(1,.5f+.5f*offset*gain))*65535);
    }

    private void absolute() {
        sink.send(-14,(axis(x) << 16) | axis(y));
    }

    void down(float px, float py) {
        left.finishTap();
        right.finishTap();
        fingerX = px;
        fingerY = py;
        remainder = 0;
        state = State.TAP;
    }

    void ready() {
        if (state == State.TAP) status = "Aim the Beam to drag";
    }

    void hold(long now) {
        if (state != State.TAP) return;
        state = State.RIGHT;
        right.tap(now);
        status = "Right click";
    }

    void move(float px, float py) {
        float dx = px-fingerX, dy = py-fingerY;
        if (state == State.TAP) {
            if (Math.hypot(dx,dy) < slop) return;
            horizontal = Math.abs(dx) > Math.abs(dy);
            state = State.SCROLL;
        }
        if (state != State.SCROLL) return;
        remainder += (horizontal ? -dx : dy)*4/density;
        fingerX = px;
        fingerY = py;
        int delta = Math.round(remainder);
        remainder -= delta;
        if (delta == 0) return;
        status = horizontal ? delta > 0 ? "Scroll right" : "Scroll left" : delta > 0 ? "Scroll up" : "Scroll down";
        sink.send(horizontal ? -4 : -3,delta);
    }

    boolean secondFinger() {
        boolean pinch = state == State.TAP || state == State.SCROLL;
        if (state == State.DRAG) left.cancel();
        state = pinch ? State.MULTI : State.CANCEL;
        status = "";
        return pinch;
    }

    void end(boolean released, long now) {
        if (!released) {
            left.cancel();
            right.cancel();
        } else if (state == State.TAP) left.tap(now);
        else if (state == State.DRAG) left.release(now);
        state = State.IDLE;
        status = "";
    }
}
