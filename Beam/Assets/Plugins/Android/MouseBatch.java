package com.avtl.beam;

import java.nio.ByteBuffer;

// One TLS write per Android event, even when it carries several older samples.
final class MouseBatch {
    static final String PROTOCOL = "alvr-beam-input/2";
    static final int STRONG = 4;
    static final int HEARTBEAT_MS = 400;
    private final ByteBuffer packet;
    private int x, y;

    MouseBatch(int count, int strength, boolean pad) {
        packet = strength > 0 && count <= 64 ? ByteBuffer.allocate(8 + count * 8) : null;
        if (packet != null) packet.putInt(-10).putInt((pad ? 1 << 24 : 0) | (strength << 16) | count);
    }

    void add(long timestamp, int dx, int dy) {
        x += dx;
        y += dy;
        if (packet != null) packet.putInt((int)timestamp).putShort((short)dx).putShort((short)dy);
    }

    boolean moved() { return x != 0 || y != 0; }

    static final class Pulses {
        private long lastMove = -1, next;

        String signal(long now, boolean movement) {
            boolean start = movement && (lastMove < 0 || now - lastMove >= 200);
            if (movement) lastMove = now;
            if (!start && now < next) return null;
            next = now + 50;
            return start ? "mouseStart" : "mouseActive";
        }

        void reset() { lastMove = -1; next = 0; }
    }

    byte[] finish() {
        if (packet != null) return packet.array();
        return x == 0 && y == 0 ? null : event(-2,(x << 16) | (y & 0xffff));
    }

    static byte[] event(int code, int value) {
        return ByteBuffer.allocate(8).putInt(code).putInt(value).array();
    }

    static int nextWait(byte[] packet) {
        // Only history packets exceed eight bytes; byte 5 is prediction strength.
        if (packet.length == 8) return HEARTBEAT_MS;
        return packet[5] == 1 ? 52 : 24;
    }
}
