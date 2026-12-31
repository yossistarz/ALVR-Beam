package com.avtl.beam;

import android.view.InputDevice;
import android.view.KeyEvent;
import java.nio.ByteBuffer;
import java.util.ArrayList;
import java.util.List;

public final class PointerSources {
    private static void checkTwoFingers() {
        List<String> events = new ArrayList<>();
        PhoneInput.Sink sink = (code,value) -> events.add(code+":"+value);
        PadGesture gesture = new PadGesture(sink,2,8,1,null);
        for (int lifted = 0; lifted < 2; lifted++) {
            gesture.begin(100,100,200,100,lifted == 0);
            gesture.move(102,101,198,102);
            gesture.lift(lifted,101,102,199,100);
            if (!gesture.rightTap(lifted == 0 ? 200 : 100,101,145) ||
                gesture.rightTap(100,101,145) || !events.isEmpty())
                throw new AssertionError("Two-finger tap should right-click once in either lift order");
        }
        gesture.begin(100,100,200,100,true);
        gesture.lift(1,100,100,200,100);
        gesture.remaining(120,100);
        if (gesture.rightTap(100,100,180)) throw new AssertionError("Moved finger caused a right click");
        gesture.begin(100,100,200,100,true);
        gesture.lift(1,100,100,200,100);
        if (gesture.rightTap(100,100,450)) throw new AssertionError("Long hold caused a right click");
        gesture.begin(100,100,200,100,true);
        gesture.move(98,101,202,101);
        if (!events.isEmpty()) throw new AssertionError("Contact jitter caused input");
        gesture.move(100,110,225,110);
        gesture.move(100,180,225,180);
        gesture.move(110,150,190,150);
        gesture.lift(1,110,150,190,150);
        if (gesture.rightTap(110,150,175)) throw new AssertionError("Pinch also right-clicked");
        gesture.end();
        gesture.move(90,100,210,100);
        if (!events.equals(List.of("-12:12500","-12:8000","-12:0")))
            throw new AssertionError("Pinch must preserve its direction, ignore pan and release once");
        events.clear();
        gesture.begin(100,100,100,200,true);
        gesture.move(100,112,100,212);
        gesture.move(100,120,100,250);
        gesture.lift(0,100,120,100,250);
        if (gesture.rightTap(100,250,170)) throw new AssertionError("Scroll also right-clicked");
        if (!events.equals(List.of("-3:24","-3:46")))
            throw new AssertionError("Two-finger scroll changed to zoom mid-stroke");
        events.clear();
        gesture.begin(100,100,100,200,true);
        gesture.move(100,125,100,175);
        gesture.end();
        if (!events.equals(List.of("-12:5000","-12:0")))
            throw new AssertionError("Vertical pinch-in was not detected");
        events.clear();
        gesture.begin(100,100,200,100,false);
        gesture.move(70,110,230,110);
        gesture.end();
        if (!events.equals(List.of("-3:20")))
            throw new AssertionError("Older companion received unsupported pinch input");
        events.clear();
        gesture.begin(100,100,200,100,true);
        gesture.move(85,102,185,102);
        gesture.move(95,120,195,120);
        gesture.end();
        if (!events.equals(List.of("-4:30","-4:-20")))
            throw new AssertionError("Horizontal scrolling must reverse naturally without leaking vertical motion");
        events.clear();
        gesture = new PadGesture(sink,2,8,2,null);
        gesture.begin(100,100,200,100,true);
        gesture.move(95,100,205,100);
        gesture.end();
        if (!events.equals(List.of("-12:12100","-12:0")))
            throw new AssertionError("Native zoom sensitivity was not applied");
    }

    private static void checkPadModifiers() {
        List<String> events = new ArrayList<>();
        PhoneInput.Sink sink = (code,value) -> events.add(code+":"+value);
        PadModifiers keys = new PadModifiers(sink,sink,() -> {});
        keys.press(1);
        keys.release(1,true);
        if (!keys.selected(1) || !events.isEmpty()) throw new AssertionError("A tap should arm Shift locally");
        keys.pad(true);
        keys.button(-5,1);
        keys.pad(false);
        keys.button(-5,0);
        keys.button(-6,1);
        keys.button(-6,0);
        if (keys.selected(1) || !events.equals(List.of("59:1","-5:1","-5:0","59:0","-6:1","-6:0")))
            throw new AssertionError("Shift should span only the first click including its timed release");
        events.clear();
        keys.press(0);
        keys.pad(true);
        var gesture = new PadGesture(sink,2,8,1,keys);
        gesture.begin(100,100,500,100,true);
        gesture.move(95,100,505,100);
        gesture.move(94,100,506,100);
        gesture.move(100,100,500,100);
        gesture.end();
        keys.pad(false);
        keys.button(-5,1);
        keys.button(-5,0);
        keys.release(0,true);
        if (!events.equals(List.of("113:1","-3:6","-3:7","-3:-13","-5:1","-5:0","113:0")))
            throw new AssertionError("Fine zoom must use fractional wheel deltas without releasing held Ctrl");
        events.clear();
        keys.pad(true);
        gesture.begin(100,100,500,100,true);
        gesture.move(95,100,505,100);
        gesture.end();
        keys.pad(false);
        if (!events.equals(List.of("113:1","-3:6","113:0")))
            throw new AssertionError("Unmodified fine zoom must bracket only the pinch with Ctrl");
        events.clear();
        keys.press(2);
        keys.release(2,true);
        keys.press(3);
        keys.pad(true);
        keys.reset();
        keys.release(3,true);
        if (!events.equals(List.of("57:1","117:1","57:0","117:0")) || keys.selected(2) || keys.selected(3))
            throw new AssertionError("Cancelling the touchpad left an active modifier");
    }

    private static void checkModifierLocks() {
        List<String> events = new ArrayList<>();
        PhoneInput.Sink sink = (code,value) -> events.add(code+":"+value);
        PadModifiers keys = new PadModifiers(sink,sink,() -> {});
        keys.press(0);
        keys.release(0,true);
        keys.press(0);
        keys.lock(0);
        keys.press(1);
        keys.release(1,true);
        keys.pad(true);
        keys.zoom(true);
        keys.zoom(false);
        keys.pad(false);
        keys.button(-5,1);
        keys.button(-5,0);
        if (!keys.locked(0) || keys.selected(1) ||
            !events.equals(List.of("113:1","59:1","59:0","-5:1","-5:0")))
            throw new AssertionError("A temporary Shift, pinch or click released locked Ctrl");
        keys.press(2);
        keys.lock(2);
        keys.press(2);
        keys.lock(2);
        keys.press(0);
        keys.release(0,false);
        if (!keys.locked(0) || !keys.locked(2) || events.size() != 6)
            throw new AssertionError("Repeat swipe or cancelled press changed an existing lock");
        keys.press(0);
        keys.release(0,true);
        if (keys.selected(0) || !keys.locked(2) || !events.get(6).equals("113:0"))
            throw new AssertionError("Unlock must clear only the tapped modifier");
        keys.press(3);
        keys.lock(3);
        keys.reset();
        keys.reset();
        keys.lock(3);
        if (keys.selected(2) || keys.selected(3) || !events.subList(7,events.size()).equals(
            List.of("117:1","57:0","117:0")))
            throw new AssertionError("Reset must release each lock once and ignore stale swipes");
    }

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

    private static void checkPairings() throws java.io.IOException {
        java.nio.file.Path dir = java.nio.file.Files.createTempDirectory("beam-pairings");
        InputPairings pairs = new InputPairings(dir.toFile());
        byte[] a = new byte[32], b = new byte[32], unknown = new byte[32];
        b[0] = (byte)0xf2;
        unknown[0] = 1;
        java.io.File legacy = dir.resolve("avtl-input-192.0.2.7").toFile();
        java.io.File other = pairs.target(b);
        try {
            java.nio.file.Files.write(legacy.toPath(), ByteBuffer.allocate(64).put(a).put((byte)4).array());
            java.nio.file.Files.write(other.toPath(), ByteBuffer.allocate(64).put(b).put((byte)5).array());
            if (!pairs.canResume(InputPairings.serverId(a)) || !pairs.canResume(InputPairings.serverId(b)) ||
                pairs.canResume(InputPairings.serverId(unknown)) || pairs.find(unknown) != null ||
                InputPairings.secret(pairs.find(a), a)[0] != 4 || InputPairings.secret(pairs.find(b), b)[0] != 5)
                throw new AssertionError("PC selection must use the pinned certificate, not the network address");
            java.nio.file.Files.write(other.toPath(), new byte[64]);
            if (pairs.find(b) != null || !legacy.equals(pairs.find(a)))
                throw new AssertionError("A filename cannot establish trust or displace another PC");
            if (!pairs.forget(InputPairings.serverId(a)) || legacy.exists() || !other.exists())
                throw new AssertionError("Removing a legacy PC must keep unrelated records");
        } finally {
            java.nio.file.Files.deleteIfExists(legacy.toPath());
            java.nio.file.Files.deleteIfExists(other.toPath());
            java.nio.file.Files.delete(dir);
        }
    }

    public static void main(String[] args) throws Exception {
        if (args.length == 3 && args[0].equals("menu")) {
            PcMenu menu = new PcMenu(new java.io.File(args[1]), "127.0.0.1", Integer.parseInt(args[2]), "");
            try {
                long until = System.nanoTime() + java.util.concurrent.TimeUnit.SECONDS.toNanos(10);
                boolean authenticated = false, chosen = false;
                while (System.nanoTime() < until) {
                    String event = menu.poll();
                    if (event == null) { Thread.sleep(10); continue; }
                    if (event.startsWith("@")) authenticated = true;
                    else if (event.startsWith("#") || event.startsWith("!"))
                        throw new AssertionError("Expected certificate-pinned menu resume");
                    else if (authenticated && event.contains("\"pc\":\"Office\"")) {
                        if (chosen && event.contains("\"start\":1")) return;
                        if (!chosen && event.contains("\"direct\":true")) {
                            menu.choose(1);
                            chosen = true;
                        }
                    }
                }
                throw new AssertionError("No mode selection response");
            } finally { menu.close(); menu.join(1500); }
        }
        java.net.InetAddress local = java.net.InetAddress.getByName("127.0.0.1");
        try (var channel = java.nio.channels.DatagramChannel.open();
             var listener = new java.net.DatagramSocket(0, local)) {
            channel.configureBlocking(false);
            if (WifiDiscovery.bindWifi(channel.socket(), local, socket -> {
                throw new java.net.SocketException("Network selection denied");
            })) throw new AssertionError("Explicit network binding did not fail");
            listener.setSoTimeout(1000);
            channel.send(ByteBuffer.wrap(new byte[]{1}), listener.getLocalSocketAddress());
            var packet = new java.net.DatagramPacket(new byte[1], 1);
            listener.receive(packet);
            if (!local.equals(packet.getAddress()) || packet.getPort() != channel.socket().getLocalPort())
                throw new AssertionError("Discovery did not retain the local socket after VPN denial");
        }
        byte[] pin = java.security.MessageDigest.getInstance("SHA-256").digest(new byte[]{1,2,3});
        if (!InputPairings.serverId(pin).equals("19c6197e2140b9d034fb20b9ac7bb753"))
            throw new AssertionError("Server ID differs from the Windows discovery response");
        if (!WifiDiscovery.broadcast(java.net.InetAddress.getByName("192.168.4.9"), 23)
                .equals(java.net.InetAddress.getByName("192.168.5.255")) ||
            WifiDiscovery.broadcast(java.net.InetAddress.getByName("100.97.1.20"), 24) != null ||
            WifiDiscovery.broadcast(java.net.InetAddress.getByName("192.168.4.9"), 32) != null ||
            WifiDiscovery.broadcast(java.net.InetAddress.getByName("2001:db8::1"), 64) != null)
            throw new AssertionError("Discovery must only use eligible IPv4 subnet broadcasts");
        checkPairings();
        if (RemotePanel.startMode(1,false) != 0 || RemotePanel.startMode(1,true) != 1 ||
            RemotePanel.startMode(-1,true) != 2 || RemotePanel.startMode(99,false) != 2 ||
            RemotePanel.startMode(3,false) != 3 || RemotePanel.startMode(2,false) != 2)
            throw new AssertionError("Remote startup selection did not respect available modes");
        checkTwoFingers();
        checkPadModifiers();
        checkModifierLocks();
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
        sent.clear();
        phone.toggle(0);
        phone.key(KeyEvent.KEYCODE_DPAD_LEFT);
        phone.key(KeyEvent.KEYCODE_DPAD_RIGHT);
        if (!sent.equals(List.of("113:1","21:1","21:0","113:0","22:1","22:0")))
            throw new AssertionError("Ctrl+Left must release before the next arrow");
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
