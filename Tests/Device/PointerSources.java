package com.avtl.beam;

import android.view.InputDevice;
import android.view.KeyEvent;
import java.util.ArrayList;
import java.util.List;

public final class PointerSources {
    public static void main(String[] args) {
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
        for (int win : new int[]{KeyEvent.KEYCODE_META_LEFT, KeyEvent.KEYCODE_META_RIGHT}) {
            if (keys.take(1, KeyEvent.KEYCODE_E, true, false) ||
                    keys.take(1, KeyEvent.KEYCODE_TAB, true, true))
                throw new AssertionError("Unrelated keys must go to the focused window");
            if (!keys.take(1, win, true, true) || keys.take(2, KeyEvent.KEYCODE_E, true, true) ||
                    !keys.take(1, KeyEvent.KEYCODE_E, true, true) || !keys.take(1, win, false, false) ||
                    !keys.take(1, KeyEvent.KEYCODE_E, false, false) ||
                    keys.take(1, KeyEvent.KEYCODE_E, false, false))
                throw new AssertionError("Win+E must stay paired on one keyboard even when Win lifts first");
            keys.take(1, win, true, true);
            keys.clear();
            if (keys.take(1, KeyEvent.KEYCODE_TAB, true, true) || keys.take(1, win, false, false))
                throw new AssertionError("Win state survived a session reset");
        }
    }
}
