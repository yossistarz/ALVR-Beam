package com.avtl.beam;

import android.view.KeyEvent;

// Phone events share the paired physical-input link. No IME drafts go over the wire.
final class PhoneInput {
    interface Sink { void send(int code, int value); }
    private final Sink sink;
    private String committed = "";
    private int modifiers;
    static final int[] MODIFIERS = {KeyEvent.KEYCODE_CTRL_LEFT, KeyEvent.KEYCODE_SHIFT_LEFT,
        KeyEvent.KEYCODE_ALT_LEFT, KeyEvent.KEYCODE_META_LEFT};

    PhoneInput(Sink sink) { this.sink = sink; }
    void toggle(int index) { modifiers ^= 1 << index; }
    boolean selected(int index) { return (modifiers & (1 << index)) != 0; }
    boolean modified() { return modifiers != 0; }
    void reset() { modifiers = 0; committed = ""; }

    void key(int key) {
        for (int i = 0; i < MODIFIERS.length; i++)
            if (selected(i)) sink.send(MODIFIERS[i], 1);
        sink.send(key, 1);
        sink.send(key, 0);
        for (int i = MODIFIERS.length - 1; i >= 0; i--)
            if (selected(i)) sink.send(MODIFIERS[i], 0);
        modifiers = 0;
    }

    static int shortcut(int c) {
        if (c >= 'a' && c <= 'z') return KeyEvent.KEYCODE_A + c - 'a';
        if (c >= 'A' && c <= 'Z') return KeyEvent.KEYCODE_A + c - 'A';
        if (c >= '0' && c <= '9') return KeyEvent.KEYCODE_0 + c - '0';
        switch (c) {
            case ' ': return KeyEvent.KEYCODE_SPACE;
            case '\n': return KeyEvent.KEYCODE_ENTER;
            case ',': return KeyEvent.KEYCODE_COMMA;
            case '.': return KeyEvent.KEYCODE_PERIOD;
            case '/': return KeyEvent.KEYCODE_SLASH;
            case '-': return KeyEvent.KEYCODE_MINUS;
            case '=': return KeyEvent.KEYCODE_EQUALS;
            default: return KeyEvent.KEYCODE_UNKNOWN;
        }
    }

    void edit(String next, boolean composing) {
        if (composing || committed.equals(next)) return;
        // Corrections may replace a whole word. Compare by scalar, not UTF-16 half.
        int common = 0;
        while (common < committed.length() && common < next.length()
                && committed.codePointAt(common) == next.codePointAt(common))
            common += Character.charCount(next.codePointAt(common));
        int removed = committed.codePointCount(common, committed.length());
        for (int i = 0; i < removed; i++) key(KeyEvent.KEYCODE_DEL);
        for (int i = common; i < next.length();) {
            int c = next.codePointAt(i);
            i += Character.charCount(c);
            if (c == '\n') key(KeyEvent.KEYCODE_ENTER);
            else if (c == '\t') key(KeyEvent.KEYCODE_TAB);
            else if (!Character.isISOControl(c) && (c < 0xd800 || c > 0xdfff)) sink.send(-8, c);
        }
        committed = next;
    }
}
