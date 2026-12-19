package com.avtl.beam;

// Moving first rules out a hold. Holding first keeps the trigger down while sliding.
final class BeamStick {
    enum Gesture { IDLE, PENDING, STICK, TRIGGER }
    static final int HOLD_MS = 250;
    private final float deadZone, radius;
    private float originX, originY;
    private Gesture gesture = Gesture.IDLE;
    private boolean moved;
    private float x, y;

    BeamStick(float deadZone, float radius) {
        this.deadZone = deadZone;
        this.radius = Math.max(deadZone + 1, radius);
    }

    void begin(float px, float py) {
        originX = px;
        originY = py;
        gesture = Gesture.PENDING;
        moved = false;
        x = y = 0;
    }

    boolean hold() {
        if (gesture != Gesture.PENDING) return false;
        gesture = Gesture.TRIGGER;
        return true;
    }

    void move(float px, float py) {
        if (gesture == Gesture.IDLE) return;
        float dx = px - originX, dy = originY - py;
        float distance = (float)Math.hypot(dx,dy);
        if (distance <= deadZone) {
            x = y = 0;
            return;
        }
        if (gesture == Gesture.PENDING) gesture = Gesture.STICK;
        moved = true;
        float magnitude = Math.min(1,(distance-deadZone)/(radius-deadZone));
        x = dx / distance * magnitude;
        y = dy / distance * magnitude;
    }

    boolean active() { return moved; }
    boolean triggerHeld() { return gesture == Gesture.TRIGGER; }
    float x() { return x; }
    float y() { return y; }

    long sample() {
        // One atomic snapshot: contact flag above signed 16-bit X and Y.
        if (!active()) return 0;
        return (1L << 32) | ((Math.round(x * 32767) & 0xffffL) << 16) | (Math.round(y * 32767) & 0xffffL);
    }

    Gesture end() {
        Gesture previous = gesture;
        gesture = Gesture.IDLE;
        moved = false;
        x = y = 0;
        return previous;
    }
}
