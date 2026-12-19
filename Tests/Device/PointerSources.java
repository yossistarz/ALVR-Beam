package com.avtl.beam;

import android.view.InputDevice;
import android.view.KeyEvent;
import java.nio.ByteBuffer;
import java.util.ArrayList;
import java.util.List;

public final class PointerSources {
    private static void checkPadClicks() {
        List<Integer> edges = new ArrayList<>();
        List<Long> due = new ArrayList<>();
        List<Runnable> timers = new ArrayList<>();
        PadButton button = new PadButton(edges::add,(task,delay) -> {
            due.add(delay);
            timers.add(task);
        });
        button.tap(100);
        if (!edges.equals(List.of(1)) || !due.equals(List.of(80L)))
            throw new AssertionError("A touchpad tap must span multiple Windows polling frames");
        timers.remove(0).run();
        if (!edges.equals(List.of(1,0))) throw new AssertionError("Tap did not release");

        edges.clear();
        button.press(300);
        if (!button.held() || !edges.equals(List.of(1)))
            throw new AssertionError("Dedicated button must press before finger lift");
        button.finishTap();
        button.tap(450);
        if (!button.held() || !edges.equals(List.of(1)))
            throw new AssertionError("Movement or a second contact interrupted a held button");
        button.release(1100);
        if (!edges.equals(List.of(1,0)) || !timers.isEmpty())
            throw new AssertionError("Long hold should release immediately on lift");

        edges.clear();
        button.press(1200);
        button.release(1220);
        if (!edges.equals(List.of(1)) || due.get(1) != 60)
            throw new AssertionError("Short button press should extend only the missing time");
        button.tap(1240);
        timers.remove(0).run();
        if (!edges.equals(List.of(1,0,1)))
            throw new AssertionError("An old release interrupted the next click");
        button.finishTap();
        button.press(1280);
        button.cancel();
        button.cancel();
        timers.remove(0).run();
        if (button.held() || !edges.equals(List.of(1,0,1,0,1,0)))
            throw new AssertionError("Cancellation or a new move left a mouse button stuck");
    }

    private static void checkStick() {
        BeamStick stick = new BeamStick(8,72);
        stick.begin(120,300);
        stick.move(124,297);
        if (stick.sample() != 0 || stick.end() != BeamStick.Gesture.PENDING)
            throw new AssertionError("Tap jitter turned into a stick movement");
        stick.begin(120,300);
        if (!stick.hold() || !stick.triggerHeld() || stick.sample() != 0)
            throw new AssertionError("Stationary hold must press only the trigger");
        stick.move(120,260);
        if (stick.sample() != 0x100004000L || !stick.triggerHeld() || stick.hold())
            throw new AssertionError("Hold then slide must keep the original trigger and move the stick");
        stick.move(120,300);
        if (stick.sample() != 1L << 32 || !stick.triggerHeld())
            throw new AssertionError("Returning to the origin released the trigger");
        stick.move(48,300);
        if (stick.x() != -1 || stick.end() != BeamStick.Gesture.TRIGGER ||
            stick.triggerHeld() || stick.sample() != 0 || stick.end() != BeamStick.Gesture.IDLE)
            throw new AssertionError("Ending a combined gesture must release both controls exactly once");
        stick.begin(120,300);
        stick.move(120,260);
        if (stick.hold() || stick.sample() != 0x100004000L)
            throw new AssertionError("Upward slide should be half stick up without a trigger");
        stick.move(20,400);
        if (Math.abs(stick.x()+.7071) > .001 || Math.abs(stick.y()+.7071) > .001 ||
            (short)(stick.sample() >> 16) >= 0 || (short)stick.sample() >= 0)
            throw new AssertionError("Diagonal stick motion must stay inside the signed unit circle");
        stick.move(120,300);
        if (stick.sample() != 1L << 32 || stick.hold() || stick.end() != BeamStick.Gesture.STICK ||
            stick.sample() != 0 || stick.end() != BeamStick.Gesture.IDLE)
            throw new AssertionError("Returning to center or cancelling a slide produced a click");
    }

    public static void main(String[] args) {
        checkPadClicks();
        checkStick();
        MouseBatch.Pulses pulses = new MouseBatch.Pulses();
        if (!"mouseActive".equals(pulses.signal(0,false)) ||
                !"mouseStart".equals(pulses.signal(3,true)) || pulses.signal(10,true) != null ||
                !"mouseActive".equals(pulses.signal(55,true)) ||
                !"mouseActive".equals(pulses.signal(254,true)) ||
                !"mouseStart".equals(pulses.signal(454,true)))
            throw new AssertionError("Only movement after idle should trigger the fresh-frame window");
        pulses.reset();
        if (!"mouseStart".equals(pulses.signal(455,true)))
            throw new AssertionError("Reconnect must not inherit a running stroke");
        MouseBatch still = new MouseBatch(1,4,false);
        still.add(2,0,0);
        if (still.moved()) throw new AssertionError("Zero-delta report incorrectly started a stroke");

        for (int mode = 0; mode <= 4; mode++) {
            MouseBatch batch = new MouseBatch(2,mode,false);
            batch.add(0xfffffffeL,-2,3);
            batch.add(0x100000002L,5,-8);
            ByteBuffer bytes = ByteBuffer.wrap(batch.finish());
            if (mode == 0) {
                if (bytes.getInt() != -2 || bytes.getShort() != 3 || bytes.getShort() != -5)
                    throw new AssertionError("Legacy relative motion changed");
            } else if (bytes.getInt() != -10 || bytes.getInt() != ((mode << 16) | 2) ||
                    bytes.getInt() != -2 || bytes.getShort() != -2 || bytes.getShort() != 3 ||
                    bytes.getInt() != 2 || bytes.getShort() != 5 || bytes.getShort() != -8)
                throw new AssertionError("Lost timing, direction or strength in mouse history");
            if (bytes.hasRemaining()) throw new AssertionError("Unexpected input packet length");
        }

        PcControls.ResumePolicy resume = new PcControls.ResumePolicy();
        if (!PcControls.ResumePolicy.allowed(true,true,true,false)
                || PcControls.ResumePolicy.allowed(false,true,true,false)
                || PcControls.ResumePolicy.allowed(true,false,true,false)
                || PcControls.ResumePolicy.allowed(true,true,false,false)
                || PcControls.ResumePolicy.allowed(true,true,true,true))
            throw new AssertionError("Resume must respect pause, foreground, pairing and identity");
        for (int delay : new int[]{500,1000,2000,4000,8000,8000})
            if (resume.nextDelay() != delay) throw new AssertionError("Unbounded reconnect rate");
        javax.net.ssl.SSLHandshakeException closed = new javax.net.ssl.SSLHandshakeException("Peer closed");
        if (PcControls.ResumePolicy.identityFailure(closed))
            throw new AssertionError("Early disconnect is not a changed PC identity");
        closed.initCause(new java.security.cert.CertificateException("Identity mismatch"));
        if (!PcControls.ResumePolicy.identityFailure(closed))
            throw new AssertionError("Do not keep retrying a PC with a different identity");

        ArrayList<String> sent = new ArrayList<>();
        PhoneInput phone = new PhoneInput((code,value) -> sent.add(code+":"+value));
        phone.edit("draft",true);
        phone.edit("\u05e9\ud83d\ude00",false);
        phone.edit("\u05e9\ud83d\ude00",false);
        phone.edit("\u05e9\ud83d\ude01",false);
        if (!sent.equals(List.of("-8:1513","-8:128512","67:1","67:0","-8:128513")))
            throw new AssertionError("IME composition or supplementary character replacement failed");
        sent.clear();
        phone.toggle(0);
        phone.toggle(1);
        phone.key(KeyEvent.KEYCODE_ESCAPE);
        phone.key(KeyEvent.KEYCODE_TAB);
        if (!sent.equals(List.of("113:1","59:1","111:1","111:0","59:0","113:0","61:1","61:0")))
            throw new AssertionError("Ctrl+Shift+Esc must release before Tab");
        int keyboard = InputDevice.SOURCE_KEYBOARD | InputDevice.SOURCE_DPAD;
        for (int source : new int[] {InputDevice.SOURCE_MOUSE, InputDevice.SOURCE_MOUSE_RELATIVE,
                InputDevice.SOURCE_TOUCHPAD}) {
            if (!PcControls.pointerSource(source) || !PcControls.pointerSource(keyboard | source))
                throw new AssertionError("Lost pointer during capture: " + source);
        }
        if (PcControls.pointerSource(keyboard | InputDevice.SOURCE_STYLUS | InputDevice.SOURCE_TOUCHSCREEN))
            throw new AssertionError("Local touch must not become remote mouse input");

        PcControls.Shortcuts keys = new PcControls.Shortcuts();
        int meta = KeyEvent.META_META_ON;
        for (int win : new int[]{KeyEvent.KEYCODE_META_LEFT, KeyEvent.KEYCODE_META_RIGHT}) {
            if (keys.take(1, KeyEvent.KEYCODE_E, true, 0) ||
                    keys.take(1, KeyEvent.KEYCODE_TAB, true, meta))
                throw new AssertionError("Unrelated keys must go to the focused window");
            if (!keys.take(1, win, true, meta) || keys.take(2, KeyEvent.KEYCODE_E, true, meta) ||
                    !keys.take(1, KeyEvent.KEYCODE_E, true, meta) || !keys.take(1, win, false, 0) ||
                    !keys.take(1, KeyEvent.KEYCODE_E, false, 0) ||
                    keys.take(1, KeyEvent.KEYCODE_E, false, 0))
                throw new AssertionError("Win+E must stay paired on one keyboard even when Win lifts first");
            keys.take(1, win, true, meta);
            keys.clear();
            if (keys.take(1, KeyEvent.KEYCODE_TAB, true, meta) || keys.take(1, win, false, 0))
                throw new AssertionError("Win state survived a session reset");
        }

        int alt = KeyEvent.META_ALT_ON, reverse = alt | KeyEvent.META_SHIFT_ON;
        for (int key : new int[]{KeyEvent.KEYCODE_ALT_LEFT, KeyEvent.KEYCODE_ALT_RIGHT}) {
            if (keys.take(1, KeyEvent.KEYCODE_TAB, true, 0) || !keys.take(1, key, true, alt) ||
                    keys.take(2, KeyEvent.KEYCODE_TAB, true, alt) ||
                    !keys.take(1, KeyEvent.KEYCODE_TAB, true, alt) ||
                    !keys.take(1, KeyEvent.KEYCODE_TAB, false, alt))
                throw new AssertionError("Alt+Tab must be captured only for the keyboard holding Alt");
            if (!keys.take(1, KeyEvent.KEYCODE_SHIFT_LEFT, true, reverse) ||
                    !keys.take(1, KeyEvent.KEYCODE_TAB, true, reverse) ||
                    !keys.take(1, KeyEvent.KEYCODE_TAB, true, reverse) ||
                    !keys.take(1, key, false, KeyEvent.META_SHIFT_ON) ||
                    !keys.take(1, KeyEvent.KEYCODE_TAB, false, KeyEvent.META_SHIFT_ON) ||
                    !keys.take(1, KeyEvent.KEYCODE_SHIFT_LEFT, false, 0))
                throw new AssertionError("Reverse switching lost a repeat or release");
            if (keys.take(1, KeyEvent.KEYCODE_ESCAPE, true, 0) ||
                    !keys.take(1, key, true, alt) || !keys.take(1, KeyEvent.KEYCODE_ESCAPE, true, alt))
                throw new AssertionError("Only capture Escape with a held shortcut modifier");
            keys.clear();
            if (keys.take(1, KeyEvent.KEYCODE_ESCAPE, false, 0) || keys.take(1, KeyEvent.KEYCODE_TAB, true, alt))
                throw new AssertionError("Alt state survived losing focus");
        }
    }
}
