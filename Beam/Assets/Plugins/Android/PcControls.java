package com.avtl.beam;

import android.app.Activity;
import android.app.PictureInPictureParams;
import android.content.pm.PackageManager;
import android.content.res.Configuration;
import android.hardware.input.InputManager;
import android.media.AudioDeviceInfo;
import android.media.AudioManager;
import android.os.Build;
import android.os.SystemClock;
import android.util.AtomicFile;
import android.util.Log;
import android.util.Rational;
import android.view.InputDevice;
import android.view.KeyEvent;
import android.view.MotionEvent;
import android.view.ViewGroup;
import android.widget.FrameLayout;
import android.widget.ImageView;
import android.widget.Toast;

import java.io.DataOutputStream;
import java.io.File;
import java.io.FileOutputStream;
import java.io.IOException;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.security.GeneralSecurityException;
import java.security.MessageDigest;
import java.security.SecureRandom;
import java.security.cert.CertificateException;
import java.security.cert.X509Certificate;
import java.util.Arrays;
import java.util.HashSet;
import java.util.Locale;
import java.util.concurrent.ArrayBlockingQueue;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.ConcurrentLinkedQueue;
import java.util.concurrent.TimeUnit;
import javax.net.ssl.SSLContext;
import javax.net.ssl.SSLParameters;
import javax.net.ssl.SSLSocket;
import javax.net.ssl.TrustManager;
import javax.net.ssl.X509TrustManager;

// Attached only to the phone activity, not the XREAL display.
public final class PcControls extends FrameLayout implements InputManager.InputDeviceListener {
    private static volatile PcControls current;
    private final Activity activity;
    private final InputManager devices;
    private final String host;
    private final String serverId;
    private final InputPairings pairings;
    private volatile File pairedPc;
    private volatile boolean paired;
    private final ConcurrentLinkedQueue<String> actions = new ConcurrentLinkedQueue<>();
    private volatile long stick;
    private volatile int selectedMic;
    private static final String PRESENCE_PROTOCOL = "alvr-beam-input/4";
    private static final String AIR_PROTOCOL = "alvr-beam-input/5";
    private static final String SPATIAL_PROTOCOL = "alvr-beam-input/6";
    private static final String RAY_PROTOCOL = "alvr-beam-input/7";
    private volatile int wearState;
    private final RemotePanel panel;
    final PanelBack back;
    private volatile String status = "Pair PC input";
    private volatile Link link;
    private volatile boolean enabled = true;
    private boolean background, unityBackground;
    private volatile boolean floating, autoFloat;
    private final boolean supportsFloat;
    private ImageView returnIcon;
    private final Runnable syncFloat = this::syncFloating;
    private volatile boolean resetRequired;
    private final ResumePolicy resume = new ResumePolicy();
    private final Runnable retry = this::resumePaired;
    private final Shortcuts shortcuts = new Shortcuts();
    private int buttons;
    private int modifierKeys, padKeys;
    private float dx, dy;
    private int prediction, lastMouse = -1;
    private boolean eager;
    private final MouseBatch.Pulses pulses = new MouseBatch.Pulses();

    private PcControls(Activity activity, String host, String name, String serverId, String tracking,
                       boolean hands, boolean supported, boolean muted, int height, int overlay, int warp, int targets) {
        super(activity);
        this.activity = activity;
        supportsFloat = activity.getPackageManager().hasSystemFeature(PackageManager.FEATURE_PICTURE_IN_PICTURE)
            && activity.getClass().getName().equals("ai.nreal.activitylife.UnityPlayerActivity");
        back = new PanelBack(activity);
        this.host = host;
        this.serverId = serverId;
        devices = activity.getSystemService(InputManager.class);
        pairings = new InputPairings(activity.getNoBackupFilesDir());
        paired = pairings.canResume(serverId);
        android.content.SharedPreferences remote = activity.getSharedPreferences("remote",0);
        prediction = remote.getInt("prediction",MouseBatch.STRONG);
        eager = remote.getBoolean("eager",true);
        panel = new RemotePanel(this, activity, name, tracking, hands, supported, muted, height, overlay, warp, targets);
        addView(panel, new LayoutParams(-1, -1));
        setOnApplyWindowInsetsListener((view, insets) -> {
            if (android.os.Build.VERSION.SDK_INT >= 30) {
                android.graphics.Insets area = insets.getInsets(android.view.WindowInsets.Type.ime()
                    | android.view.WindowInsets.Type.systemBars() | android.view.WindowInsets.Type.displayCutout());
                setPadding(area.left, area.top, area.right, area.bottom);
            }
            return insets;
        });
    }

    public static void open(Activity activity, String host, String name, String serverId, String tracking,
                            boolean hands, boolean supported, boolean muted, int height, int overlay, int warp, int targets) {
        activity.runOnUiThread(() -> {
            if (current != null) current.detach();
            current = new PcControls(activity, host, name, serverId, tracking, hands, supported, muted, height, overlay, warp, targets);
            activity.addContentView(current, new ViewGroup.LayoutParams(-1, -1));
            current.panel.startInput();
            current.panel.drawPage();
            current.syncFloating();
            current.requestApplyInsets();
            current.post(current.retry);
        });
    }

    public static void wearing(int state) {
        PcControls view = current;
        if (view == null || state < 0 || state > 2) return;
        view.wearState = state;
        view.activity.runOnUiThread(() -> {
            if (view.connected() && view.link.presence) view.send(-13,view.wearState);
        });
    }

    public static String pollAction() {
        PcControls view = current;
        return view == null ? null : view.actions.poll();
    }

    public static long readPad() {
        PcControls view = current;
        if (view == null) return 0;
        long session = view.panel.airSession;
        if (session < -1) return session;
        return view.panel.desktopMode() ? -1 : view.stick;
    }

    public static void aim(long session, float x, float y, int ray) {
        PcControls view = current;
        if (view != null) view.post(() -> {
            if (view.airSupported() && view.panel.airSession == session)
                view.panel.aim(x,y,ray);
        });
    }

    public static void volume(int direction) {
        PcControls view = current;
        if (view == null || Math.abs(direction) != 1) return;
        view.activity.runOnUiThread(() -> {
            if (current == view && !view.background)
                view.activity.getSystemService(AudioManager.class).adjustStreamVolume(
                    AudioManager.STREAM_MUSIC, direction, AudioManager.FLAG_SHOW_UI);
        });
    }

    public static int micDevice() {
        PcControls view = current;
        return view == null ? 0 : view.selectedMic;
    }

    public static void microphone(int state) {
        PcControls view = current;
        if (view != null) view.activity.runOnUiThread(() -> {
            if (current == view) view.panel.microphone(state);
        });
    }

    void startMicrophone() {
        if (current != this || background || !activity.hasWindowFocus()) return;
        String permission = android.Manifest.permission.RECORD_AUDIO;
        if (activity.checkSelfPermission(permission) != android.content.pm.PackageManager.PERMISSION_GRANTED) {
            activity.requestPermissions(new String[]{permission}, 712);
            android.widget.Toast.makeText(activity,"After allowing microphone access, tap Mic again to start.",
                android.widget.Toast.LENGTH_LONG).show();
            return;
        }
        for (AudioDeviceInfo device : activity.getSystemService(AudioManager.class).getDevices(AudioManager.GET_DEVICES_INPUTS)) {
            if (device.getType() == AudioDeviceInfo.TYPE_USB_HEADSET) {
                selectedMic = device.getId();
                action("mic");
                return;
            }
        }
        android.widget.Toast.makeText(activity,"No USB headset microphone detected.",android.widget.Toast.LENGTH_LONG).show();
    }

    void stopMicrophone() {
        selectedMic = 0;
        actions.remove("mic");
        action("micOff");
    }

    void setStick(long value) {
        if (value == 0 || (current == this && !background && hasWindowFocus())) stick = value;
    }

    void action(String command) {
        if (current == this && !background) actions.offer(command);
    }

    public static void update(String tracking, String detail, boolean hands, boolean muted, int checks, int frames,
                              int left, int right, int depth, int step, int best, String results) {
        PcControls view = current;
        if (view == null) return;
        view.activity.runOnUiThread(() -> {
            if (current == view) view.panel.update(tracking, detail, hands, muted, checks, frames,
                left, right, depth, step, best, results);
        });
    }

    public static void glasses(int dof, boolean supportsSix, boolean switching, int neckStrength, int brightness, int brightnessCount,
                               int tint, int tintCount, boolean applying, String hint, String message, boolean paced) {
        PcControls view = current;
        if (view != null) view.activity.runOnUiThread(() -> {
            if (current == view && !view.background)
                view.panel.glasses(dof,supportsSix,switching,neckStrength,brightness,brightnessCount,tint,tintCount,applying,hint,message,paced);
        });
    }

    public static void headPrediction(int mode, int limit, int horizon, int turn, int position, int estimates) {
        PcControls view = current;
        if (view != null) view.activity.runOnUiThread(() -> {
            if (current == view && !view.background) view.panel.headPrediction(mode,limit,horizon,turn,position,estimates);
        });
    }

    public static void switchFailed(boolean hands) {
        PcControls view = current;
        if (view != null) view.activity.runOnUiThread(() -> {
            if (current == view) view.panel.switchFailed(hands);
        });
    }

    public static boolean canBackground() {
        PcControls view = current;
        return view != null && (view.floating || view.autoFloat || android.provider.Settings.canDrawOverlays(view.activity));
    }

    public static boolean isFloating() {
        PcControls view = current;
        return view != null && view.floating;
    }

    boolean supportsFloating() { return supportsFloat; }

    private PictureInPictureParams floatParams(boolean automatic) {
        PictureInPictureParams.Builder params = new PictureInPictureParams.Builder()
            .setAspectRatio(new Rational(1,1));
        if (Build.VERSION.SDK_INT >= 31) params.setAutoEnterEnabled(automatic);
        return params.build();
    }

    void floatOnHome(boolean enable) {
        if (!supportsFloat || Build.VERSION.SDK_INT < 31 || enable == autoFloat) return;
        try {
            activity.setPictureInPictureParams(floatParams(enable));
            autoFloat = enable;
        } catch (IllegalStateException | IllegalArgumentException | SecurityException unavailable) {
            autoFloat = false;
        }
    }

    void floatNow() {
        if (!supportsFloat || current != this || !hasWindowFocus() || floating) return;
        boolean entered = false;
        setFloating(true);
        try {
            entered = activity.enterPictureInPictureMode(floatParams(autoFloat));
        } catch (IllegalStateException | IllegalArgumentException | SecurityException unavailable) {
            // The user or device may restrict PiP despite advertising the feature.
        }
        if (!entered) {
            setFloating(false);
            Toast.makeText(activity,"Allow Picture-in-picture for ALVR Beam in Android Settings.",Toast.LENGTH_LONG).show();
        } else postDelayed(syncFloat,500);
    }

    private void syncFloating() {
        if (current == this && supportsFloat)
            setFloating(activity.isInPictureInPictureMode() && getWindowVisibility() == VISIBLE);
    }

    private void setFloating(boolean active) {
        if (floating == active) return;
        floating = active;
        if (active) {
            panel.dismissKeyboard();
            panel.setVisibility(INVISIBLE);
            if (returnIcon == null) {
                returnIcon = new ImageView(activity);
                returnIcon.setBackgroundColor(0xff14151b);
                returnIcon.setImageDrawable(activity.getApplicationInfo().loadIcon(activity.getPackageManager()));
                returnIcon.setScaleType(ImageView.ScaleType.FIT_CENTER);
                returnIcon.setContentDescription("ALVR Beam · Expand to return");
                addView(returnIcon,new LayoutParams(-1,-1));
            }
            returnIcon.setVisibility(VISIBLE);
        } else {
            returnIcon.setVisibility(GONE);
            panel.setVisibility(VISIBLE);
        }
        syncBackground();
    }

    @Override protected void onConfigurationChanged(Configuration config) {
        super.onConfigurationChanged(config);
        post(syncFloat);
    }

    @Override protected void onWindowVisibilityChanged(int visibility) {
        super.onWindowVisibilityChanged(visibility);
        if (current == this) post(syncFloat);
    }

    public static void background(boolean active) {
        PcControls view = current;
        if (view == null) return;
        view.activity.runOnUiThread(() -> {
            if (view != current) return;
            view.unityBackground = active;
            view.syncBackground();
        });
    }

    private void syncBackground() {
        boolean active = unityBackground || floating;
        if (background == active) return;
        background = active;
        if (active) {
            selectedMic = 0;
            stick = 0;
            panel.cancelPad();
            actions.clear();
            stopLink("PC input: Paused");
        } else {
            restartResume();
            panel.drawPage();
        }
    }

    String status() { return status; }
    boolean paired() { return paired; }
    boolean busy() { return link != null && !link.ready; }
    boolean needsReset() { return resetRequired; }
    boolean retrying() { return resume.delay != 0; }
    int prediction() { return prediction; }
    boolean eager() { return eager; }
    boolean motionSupported() { return connected() && link.motion; }
    boolean zoomSupported() { return connected() && link.zoom; }
    boolean airSupported() { return connected() && link.air; }
    boolean raySupported() { return connected() && link.ray; }

    void setPrediction(int value) {
        if (motionSupported()) send(-11,1);
        prediction = value;
        activity.getSharedPreferences("remote",0).edit().putInt("prediction",value).apply();
    }

    void setEager(boolean value) {
        eager = value;
        activity.getSharedPreferences("remote",0).edit().putBoolean("eager",value).apply();
        if (connected()) unbuffer(value);
        if (!value) {
            pulses.reset();
            action("mouseIdle");
        }
    }

    private void unbuffer(boolean active) {
        if (android.os.Build.VERSION.SDK_INT >= 30)
            requestUnbufferedDispatch(active ? InputDevice.SOURCE_CLASS_TRACKBALL
                | InputDevice.SOURCE_CLASS_POSITION | InputDevice.SOURCE_CLASS_POINTER : 0);
    }
    String code() { return link == null ? null : link.code; }
    boolean confirmed() { return link != null && link.consent.getCount() == 0; }

    void confirm(String code) {
        if (link != null && code.equals(link.code)) link.consent.countDown();
    }

    void toggle() {
        cancelResume();
        resetRequired = false;
        enabled = link == null;
        if (enabled) begin(!paired(), true);
        else {
            if (pairedPc != null) rememberPause(pairedPc, true);
            stopLink("PC input: Off");
        }
    }

    private void rememberPause(File record, boolean paused) {
        activity.getSharedPreferences("pc-input", 0).edit()
            .putBoolean(InputPairings.preference(record), paused).apply();
    }

    void resumeNow() {
        if (current != this || !paired() || resetRequired || link != null) return;
        enabled = true;
        cancelResume();
        if (mayResume()) begin(false, true);
        panel.inputChanged();
    }

    public static void close() {
        PcControls view = current;
        current = null;
        if (view != null) view.activity.runOnUiThread(view::detach);
    }

    private void detach() {
        removeCallbacks(syncFloat);
        floatOnHome(false);
        panel.dismissKeyboard();
        stopLink("PC input: Off");
        back.set(null);
        if (getParent() instanceof ViewGroup) ((ViewGroup)getParent()).removeView(this);
    }

    static final class ResumePolicy {
        int delay;

        static boolean allowed(boolean enabled, boolean foreground, boolean paired, boolean resetRequired) {
            return enabled && foreground && paired && !resetRequired;
        }

        int nextDelay() {
            delay = delay == 0 ? 500 : Math.min(8000, delay * 2);
            return delay;
        }

        static boolean identityFailure(Throwable error) {
            for (Throwable t = error; t != null; t = t.getCause())
                if (t instanceof CertificateException || t instanceof javax.net.ssl.SSLPeerUnverifiedException)
                    return true;
            return false;
        }
    }

    private void cancelResume() {
        removeCallbacks(retry);
        resume.delay = 0;
    }

    private void restartResume() {
        cancelResume();
        resumePaired();
    }

    private boolean mayResume() {
        return current == this && link == null && ResumePolicy.allowed(enabled,
            !background && isShown() && hasWindowFocus() && activity.hasWindowFocus(), paired(), resetRequired);
    }

    private void resumePaired() {
        removeCallbacks(retry);
        if (!mayResume()) return;
        begin(false, false);
        panel.inputChanged();
    }

    private void begin(boolean first, boolean explicit) {
        if (current != this || background || link != null || !activity.hasWindowFocus()) return;
        status = first ? "Cancel pairing" : "Connecting...";
        link = new Link(first, explicit);
        link.start();
    }

    private void stopLink(String message) {
        stopLink(message, false);
    }

    private void stopLink(String message, boolean transientFailure) {
        removeCallbacks(retry);
        Link old = link;
        link = null;
        modifierKeys = padKeys = 0;
        shortcuts.clear();
        WinKeyService.update();
        if (old != null) {
            old.interrupt();
            try { old.socket.close(); }
            catch (IOException e) { Log.w("AVTL", "Could not close PC input", e); }
        }
        devices.unregisterInputDeviceListener(this);
        unbuffer(false);
        action("mouseIdle");
        lastMouse = -1;
        pulses.reset();
        if (hasPointerCapture()) releasePointerCapture();
        clearFocus();
        setFocusableInTouchMode(false);
        buttons = 0;
        dx = dy = 0;
        status = message;
        if (transientFailure && mayResume()) {
            // Video can start before the Windows companion sees ALVR's Streaming event.
            postDelayed(retry, resume.nextDelay());
        } else {
            resume.delay = 0;
        }
        if (current == this) panel.inputChanged();
    }

    @Override public void onWindowFocusChanged(boolean focused) {
        super.onWindowFocusChanged(focused);
        syncFloating();
        cancelResume();
        if (focused) {
            post(retry);
            panel.inputChanged();
        } else {
            stopMicrophone();
            panel.cancelPad();
            if (link != null) stopLink("PC input: Paused");
        }
    }

    boolean connected() {
        return current == this && !background && link != null && link.ready && hasWindowFocus();
    }

    static boolean canCapture() {
        PcControls view = current;
        return view != null && view.connected() && view.isShown() && view.activity.hasWindowFocus();
    }

    static final class Shortcuts {
        private final HashSet<Long> held = new HashSet<>();

        static boolean modifier(int key) {
            return key == KeyEvent.KEYCODE_META_LEFT || key == KeyEvent.KEYCODE_META_RIGHT
                || key == KeyEvent.KEYCODE_ALT_LEFT || key == KeyEvent.KEYCODE_ALT_RIGHT;
        }

        boolean take(int device, int key, boolean down, int modifiers) {
            long source = (long)device << 32;
            long id = source | key;
            // A release (or repeat) still belongs to us if Alt or Win lifted first.
            if (!down) return held.remove(id);
            if (held.contains(id)) return true;
            boolean win = (modifiers & KeyEvent.META_META_ON) != 0 &&
                (held.contains(source | KeyEvent.KEYCODE_META_LEFT) || held.contains(source | KeyEvent.KEYCODE_META_RIGHT));
            boolean alt = (modifiers & KeyEvent.META_ALT_ON) != 0 &&
                (held.contains(source | KeyEvent.KEYCODE_ALT_LEFT) || held.contains(source | KeyEvent.KEYCODE_ALT_RIGHT));
            if (!modifier(key) && !win && !alt) return false;
            held.add(id);
            return true;
        }

        void clear() { held.clear(); }
    }

    static boolean forwardShortcut(KeyEvent e) {
        PcControls view = current;
        if (!canCapture() || !keyboardEvent(e)) return false;
        boolean down = e.getAction() == KeyEvent.ACTION_DOWN;
        if (!view.shortcuts.take(e.getDeviceId(), e.getKeyCode(), down, e.getModifiers())) return false;
        view.send(e.getKeyCode(), down ? 1 : 0);
        return true;
    }

    static void releaseShortcuts() {
        PcControls view = current;
        if (view != null) {
            view.shortcuts.clear();
            view.send(-1, 0);
        }
    }

    void sendPadKey(int code, int value) {
        send(code,value,true);
    }

    void send(int code, int value) {
        send(code,value,false);
    }

    private void send(int code, int value, boolean pad) {
        if (!connected()) return;
        // A virtual modifier release must not lift the same key on a paired keyboard.
        if (code == -1) {
            if (padKeys != 0) panel.cancelPad();
            modifierKeys = padKeys = 0;
        }
        for (int i = 0; code > 0 && i < PhoneInput.MODIFIERS.length; i++) {
            if (code != PhoneInput.MODIFIERS[i]) continue;
            int bit = 1 << i;
            if (pad) padKeys = value == 1 ? padKeys | bit : padKeys & ~bit;
            else modifierKeys = value == 1 ? modifierKeys | bit : modifierKeys & ~bit;
            if (((pad ? modifierKeys : padKeys) & bit) != 0) return;
            break;
        }
        if (code == -15 && !link.spatial) {
            code = -2;
            value = (Math.round((value >> 16)/8f) << 16) | (Math.round((short)value/8f) & 0xffff);
        }
        enqueue(MouseBatch.event(code,value));
        if (code == -15 || code == -14 || code == -2) pulse(true);
        if (code == -18) pulse(false);
        if ((code <= -3 && code >= -7) || code == -12) pulse(false);
    }

    private void enqueue(byte[] packet) {
        if (connected() && !link.events.offer(packet))
            stopLink("Retry input\nInput queue full");
    }

    MouseBatch batch(int count, boolean pad, boolean dragging) {
        return new MouseBatch(count, !dragging && motionSupported() ? prediction : 0, pad);
    }

    void move(MouseBatch batch) {
        byte[] packet = batch.finish();
        if (packet == null || !connected()) return;
        enqueue(packet);
        if (batch.moved()) pulse(true);
    }

    private void pulse(boolean movement) {
        if (!eager || !connected()) return;
        String signal = pulses.signal(SystemClock.uptimeMillis(),movement);
        if (signal != null) action(signal);
    }

    private static boolean physical(InputDevice d) {
        return d != null && d.isExternal() && !d.isVirtual();
    }

    static boolean pointerSource(int sources) {
        // Capture can reconfigure a mouse into a relative mouse or touchpad.
        // Test whole source masks: touchscreens share the pointer class bit.
        return (sources & InputDevice.SOURCE_MOUSE) == InputDevice.SOURCE_MOUSE
            || (sources & InputDevice.SOURCE_MOUSE_RELATIVE) == InputDevice.SOURCE_MOUSE_RELATIVE
            || (sources & InputDevice.SOURCE_TOUCHPAD) == InputDevice.SOURCE_TOUCHPAD;
    }

    String peripherals() {
        boolean mouse = false, keyboard = false;
        for (int id : devices.getInputDeviceIds()) {
            InputDevice d = devices.getInputDevice(id);
            if (!physical(d)) continue;
            mouse |= pointerSource(d.getSources());
            keyboard |= d.getKeyboardType() == InputDevice.KEYBOARD_TYPE_ALPHABETIC;
        }
        return keyboard && mouse ? "Keyboard + mouse connected" : keyboard ? "Keyboard connected"
            : mouse ? "Mouse connected" : "None connected · use phone controls";
    }

    private void captureMouse() {
        if (!connected()) return;
        setFocusableInTouchMode(true);
        if (!hasFocus()) requestFocus();
        for (int id : devices.getInputDeviceIds()) {
            InputDevice device = devices.getInputDevice(id);
            if (physical(device) && pointerSource(device.getSources())) {
                if (!hasPointerCapture()) requestPointerCapture();
                return;
            }
        }
        if (hasPointerCapture()) releasePointerCapture();
    }

    @Override public void onInputDeviceAdded(int id) { captureMouse(); panel.devicesChanged(); }
    @Override public void onInputDeviceChanged(int id) { captureMouse(); panel.devicesChanged(); }
    @Override public void onInputDeviceRemoved(int id) {
        buttons = 0;
        releaseShortcuts();
        captureMouse();
        panel.devicesChanged();
    }

    @Override public void onPointerCaptureChange(boolean captured) {
        super.onPointerCaptureChange(captured);
        if (!captured && buttons != 0) {
            buttons = 0;
            send(-1, 0);
        }
    }

    private static boolean keyboardEvent(KeyEvent e) {
        int key = e.getKeyCode();
        if (key == KeyEvent.KEYCODE_VOLUME_UP || key == KeyEvent.KEYCODE_VOLUME_DOWN ||
            key == KeyEvent.KEYCODE_VOLUME_MUTE) return false;
        boolean shortcut = Shortcuts.modifier(key) || key == KeyEvent.KEYCODE_TAB || key == KeyEvent.KEYCODE_ESCAPE;
        return physical(e.getDevice()) && e.isFromSource(InputDevice.SOURCE_KEYBOARD)
            && (shortcut || !e.isSystem()) && key != KeyEvent.KEYCODE_UNKNOWN
            && (e.getAction() == KeyEvent.ACTION_DOWN || e.getAction() == KeyEvent.ACTION_UP);
    }

    @Override public boolean dispatchKeyEvent(KeyEvent e) {
        if (back.key(e)) return true;
        if (!connected() || !keyboardEvent(e)) return super.dispatchKeyEvent(e);
        send(e.getKeyCode(), e.getAction() == KeyEvent.ACTION_DOWN ? 1 : 0);
        return true;
    }

    @Override public boolean dispatchCapturedPointerEvent(MotionEvent e) {
        if (!connected() || !physical(e.getDevice()) || !pointerSource(e.getSource())) return false;
        if (e.getActionMasked() == MotionEvent.ACTION_CANCEL) {
            buttons = 0;
            send(-1, 0);
            return true;
        }
        if (e.getActionMasked() == MotionEvent.ACTION_MOVE || e.getActionMasked() == MotionEvent.ACTION_HOVER_MOVE) {
            if (lastMouse != e.getDeviceId()) {
                if (lastMouse != -1 && motionSupported()) send(-11,1);
                lastMouse = e.getDeviceId();
                dx = dy = 0;
            }
            boolean relative = e.isFromSource(InputDevice.SOURCE_MOUSE_RELATIVE);
            int count = e.getHistorySize();
            MouseBatch moves = batch(count+1,false,buttons != 0 || e.getButtonState() != 0);
            for (int i = 0; i <= count; i++) {
                if (i < count) {
                    dx += relative ? e.getHistoricalX(i) : e.getHistoricalAxisValue(MotionEvent.AXIS_RELATIVE_X, i);
                    dy += relative ? e.getHistoricalY(i) : e.getHistoricalAxisValue(MotionEvent.AXIS_RELATIVE_Y, i);
                } else {
                    dx += relative ? e.getX() : e.getAxisValue(MotionEvent.AXIS_RELATIVE_X);
                    dy += relative ? e.getY() : e.getAxisValue(MotionEvent.AXIS_RELATIVE_Y);
                }
                int x = Math.round(dx), y = Math.round(dy);
                dx -= x;
                dy -= y;
                moves.add(i < count ? e.getHistoricalEventTime(i) : e.getEventTime(),x,y);
            }
            move(moves);
        }
        int next = e.getButtonState();
        for (int bit = 0; bit < 3; bit++) {
            int mask = 1 << bit;
            if (((next ^ buttons) & mask) != 0) send(-5 - bit, (next & mask) == 0 ? 0 : 1);
        }
        buttons = next;
        if (e.getActionMasked() == MotionEvent.ACTION_SCROLL) {
            int vertical = Math.round(e.getAxisValue(MotionEvent.AXIS_VSCROLL) * 120);
            int horizontal = Math.round(e.getAxisValue(MotionEvent.AXIS_HSCROLL) * 120);
            if (vertical != 0) send(-3, vertical);
            if (horizontal != 0) send(-4, horizontal);
        }
        return true;
    }

    private final class Link extends Thread {
        final Socket socket = new Socket();
        final ArrayBlockingQueue<byte[]> events = new ArrayBlockingQueue<>(1024);
        final CountDownLatch consent = new CountDownLatch(1);
        volatile String code;
        final boolean first, explicit;
        volatile boolean ready;
        boolean motion, zoom, presence, air, spatial, ray;

        Link(boolean first, boolean explicit) {
            super("AVTL-PC-input");
            this.first = first;
            this.explicit = explicit;
        }

        private void save(byte[] pin, byte[] secret) throws IOException {
            AtomicFile pairing = new AtomicFile(pairings.target(pin));
            FileOutputStream out = pairing.startWrite();
            try {
                out.write(pin);
                out.write(secret);
                pairing.finishWrite(out);
            } catch (IOException e) {
                pairing.failWrite(out);
                throw e;
            }
        }

        @Override public void run() {
            String failure = "Retry input\nPC input disconnected";
            boolean retryable = false;
            byte[] secret = null;
            try {
                SSLContext tls = SSLContext.getInstance("TLS");
                tls.init(null, new TrustManager[]{new PinnedHost(first ? null : pairings)}, null);
                retryable = !first;
                socket.connect(new InetSocketAddress(host, 9946), 4000);
                socket.setTcpNoDelay(true);
                try (SSLSocket channel = (SSLSocket)tls.getSocketFactory().createSocket(socket, host, 9946, true)) {
                    channel.setSoTimeout(5000);
                    SSLParameters params = channel.getSSLParameters();
                    params.setApplicationProtocols(new String[]{RAY_PROTOCOL,SPATIAL_PROTOCOL,AIR_PROTOCOL,PRESENCE_PROTOCOL,PadGesture.PROTOCOL,MouseBatch.PROTOCOL});
                    channel.setSSLParameters(params);
                    channel.startHandshake();
                    ray = RAY_PROTOCOL.equals(channel.getApplicationProtocol());
                    spatial = ray || SPATIAL_PROTOCOL.equals(channel.getApplicationProtocol());
                    air = spatial || AIR_PROTOCOL.equals(channel.getApplicationProtocol());
                    presence = air || PRESENCE_PROTOCOL.equals(channel.getApplicationProtocol());
                    zoom = presence || PadGesture.PROTOCOL.equals(channel.getApplicationProtocol());
                    motion = zoom || MouseBatch.PROTOCOL.equals(channel.getApplicationProtocol());
                    byte[] certificate = channel.getSession().getPeerCertificates()[0].getEncoded();
                    MessageDigest sha = MessageDigest.getInstance("SHA-256");
                    byte[] pin = sha.digest(certificate);
                    if (!serverId.isEmpty() && !InputPairings.serverId(pin).equals(serverId))
                        throw new CertificateException("Unexpected server ID");
                    File record = pairings.find(pin);
                    if (link != this) return;
                    boolean enrolling = record == null;
                    if (enrolling && !first) throw new CertificateException("Unknown PC");
                    pairedPc = record;
                    if (!enrolling && !explicit && activity.getSharedPreferences("pc-input", 0)
                            .getBoolean(InputPairings.preference(record), false)) {
                        enabled = false;
                        retryable = false;
                        failure = "PC input: Off";
                        return;
                    }
                    secret = enrolling ? new byte[32] : InputPairings.secret(record, pin);
                    if (enrolling) {
                        new SecureRandom().nextBytes(secret);
                        sha.update(certificate);
                        byte[] fingerprint = sha.digest(secret);
                        StringBuilder display = new StringBuilder();
                        for (int i = 0; i < 6; i++) display.append(String.format(Locale.ROOT, "%02X", fingerprint[i]));
                        code = display.toString();
                        post(() -> { if (link == this) panel.inputChanged(); });
                    }
                    DataOutputStream out = new DataOutputStream(channel.getOutputStream());
                    out.writeByte(enrolling ? 1 : 2);
                    out.write(secret);
                    out.flush();
                    if (enrolling) {
                        if (!consent.await(90, TimeUnit.SECONDS) || link != this) {
                            failure = "Pair PC input\nPairing expired";
                            return;
                        }
                        out.writeByte(1);
                        out.flush();
                    }
                    channel.setSoTimeout(enrolling ? 93000 : 5000);
                    int reply = channel.getInputStream().read();
                    if (reply != 1) {
                        retryable = !enrolling && reply == -1;
                        if (reply == 0 && !enrolling && link == this) {
                            new AtomicFile(record).delete();
                            pairedPc = null;
                            paired = false;
                        }
                        failure = reply == 0 ? "Pair PC input\nCheck pairing on ALVR Beam Streamer" : "Retry input\nPC input unavailable";
                        return;
                    }
                    if (link != this) return;
                    if (enrolling || !record.equals(pairings.target(pin))) {
                        save(pin, secret);
                        pairedPc = pairings.target(pin);
                        if (record != null) new AtomicFile(record).delete();
                    }
                    paired = true;
                    if (explicit) rememberPause(pairedPc, false);
                    retryable = true;
                    Arrays.fill(secret, (byte)0);
                    secret = null;
                    ready = true;
                    post(() -> {
                        if (link != this || current != PcControls.this) return;
                        cancelResume();
                        status = "PC input: On";
                        if (presence) send(-13,wearState);
                        devices.registerInputDeviceListener(PcControls.this, null);
                        captureMouse();
                        unbuffer(eager);
                        WinKeyService.update();
                        panel.inputChanged();
                    });
                    int wait = MouseBatch.HEARTBEAT_MS;
                    while (link == this && !isInterrupted()) {
                        byte[] packet = events.poll(wait, TimeUnit.MILLISECONDS);
                        if (link != this) break;
                        // An idle marker reconciles outstanding lead even when
                        // the mouse stops and no further movement events arrive.
                        if (packet == null) packet = MouseBatch.event(wait == MouseBatch.HEARTBEAT_MS ? 0 : -11,0);
                        wait = MouseBatch.nextWait(packet);
                        out.write(packet);
                        out.flush();
                    }
                }
            } catch (InterruptedException e) {
                interrupt();
            } catch (GeneralSecurityException | IOException e) {
                if (link == this) {
                    if (ResumePolicy.identityFailure(e)) {
                        retryable = false;
                        resetRequired = !first;
                        paired = false;
                        pairedPc = null;
                        failure = first ? "Pair PC input\nTLS unavailable" : "PC identity not recognized. Verify this PC before pairing.";
                    } else if (e instanceof GeneralSecurityException) retryable = false;
                    Log.w("AVTL", "PC input unavailable: " + e.getClass().getSimpleName());
                }
            } finally {
                if (secret != null) Arrays.fill(secret, (byte)0);
                ready = false;
                try { socket.close(); }
                catch (IOException e) { Log.w("AVTL", "Input socket close failed", e); }
                String message = failure;
                boolean reconnect = retryable;
                post(() -> { if (link == this) stopLink(message,reconnect); });
            }
        }
    }

    // New certificates require a code on both screens. Resume requires the stored pin.
    static final class PinnedHost implements X509TrustManager {
        final InputPairings trusted;
        PinnedHost(InputPairings trusted) { this.trusted = trusted; }
        public X509Certificate[] getAcceptedIssuers() { return new X509Certificate[0]; }
        public void checkClientTrusted(X509Certificate[] c, String type) throws CertificateException {
            throw new CertificateException("Server only");
        }
        public void checkServerTrusted(X509Certificate[] chain, String type) throws CertificateException {
            if (chain == null || chain.length != 1) throw new CertificateException("Expected one AVTL host certificate");
            chain[0].checkValidity();
            try {
                chain[0].verify(chain[0].getPublicKey());
                if (trusted != null && trusted.find(MessageDigest.getInstance("SHA-256").digest(chain[0].getEncoded())) == null)
                    throw new CertificateException("PC identity changed");
            } catch (GeneralSecurityException | IOException e) { throw new CertificateException(e); }
        }
    }
}
