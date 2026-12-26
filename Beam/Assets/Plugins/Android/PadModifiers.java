package com.avtl.beam;

// A tap arms one stroke; held and locked modifiers survive subsequent strokes.
final class PadModifiers {
    private final PhoneInput.Sink keys, mouse;
    private final Runnable changed;
    private int armed, held, locked, used, sent, buttons;
    private boolean pad, zoom, wasActive;

    PadModifiers(PhoneInput.Sink keys, PhoneInput.Sink mouse, Runnable changed) {
        this.keys = keys;
        this.mouse = mouse;
        this.changed = changed;
    }

    boolean selected(int index) { return ((armed | held | sent) & (1 << index)) != 0; }
    boolean locked(int index) { return (locked & (1 << index)) != 0; }

    void press(int index) {
        held |= 1 << index;
        sync();
    }

    void release(int index, boolean tap) {
        int bit = 1 << index;
        if ((held & bit) == 0) return;
        if (tap && locked(index)) locked &= ~bit;
        else if (tap && (used & bit) == 0) armed ^= bit;
        held &= ~bit;
        used &= ~bit;
        sync();
    }

    void lock(int index) {
        int bit = 1 << index;
        if ((held & bit) == 0) return;
        armed &= ~bit;
        locked |= bit;
        release(index,false);
    }

    void pad(boolean active) {
        pad = active;
        sync();
    }

    void zoom(boolean active) {
        if (zoom == active) return;
        zoom = active;
        sync();
    }

    void button(int code, int value) {
        int bit = code == -5 ? 1 : 2;
        if (value == 1) {
            buttons |= bit;
            sync();
        }
        mouse.send(code,value);
        if (value == 0) {
            buttons &= ~bit;
            sync();
        }
    }

    void reset() {
        armed = held = locked = used = buttons = 0;
        pad = zoom = false;
        sync();
    }

    private void sync() {
        boolean active = pad || buttons != 0;
        if (active) used |= held;
        int next = locked | (active ? armed : 0) | (used & held) | (zoom ? 1 : 0);
        if (!active && wasActive) armed = 0;
        wasActive = active;
        int diff = next ^ sent;
        sent = next;
        for (int i = 0; i < PhoneInput.MODIFIERS.length; i++) {
            int bit = 1 << i;
            if ((diff & bit) != 0) keys.send(PhoneInput.MODIFIERS[i],(next & bit) != 0 ? 1 : 0);
        }
        changed.run();
    }
}
