package com.avtl.beam;

import android.accessibilityservice.AccessibilityServiceInfo;
import android.app.Activity;
import android.content.ActivityNotFoundException;
import android.content.Intent;
import android.content.SharedPreferences;
import android.graphics.Canvas;
import android.graphics.ColorFilter;
import android.graphics.Paint;
import android.graphics.Path;
import android.graphics.PixelFormat;
import android.graphics.Typeface;
import android.graphics.drawable.Drawable;
import android.graphics.drawable.GradientDrawable;
import android.graphics.drawable.RippleDrawable;
import android.net.Uri;
import android.os.SystemClock;
import android.provider.Settings;
import android.view.Gravity;
import android.view.HapticFeedbackConstants;
import android.view.KeyEvent;
import android.view.MotionEvent;
import android.view.View;
import android.view.ViewConfiguration;
import android.view.accessibility.AccessibilityManager;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.SeekBar;
import android.widget.TextView;
import android.widget.Toast;

final class RemotePanel extends LinearLayout {
    private static final int WHITE = 0xfffafafe, GRAY = 0xffb8bbc7, TILE = 0xff272932;
    private static final int ORANGE = 0xffff8156, GREEN = 0xff66deb2, NIGHT = 0xff14151b;
    private static final String[] MODES = {"Beam","Hands","Touchpad","Keyboard"};
    private static final String[] TARGETS = {"Show","Hide"};
    private static final String[] AIM = {"XREAL native","Ergonomic","Head assisted"};
    private static final String[] DEPTH = {"1 m","1.5 m","2 m","3 m"};
    private final int[] aim = new int[2];
    private int side, depth = 2, step = -1, best = -1;
    private String results = "";
    private static final String[] PREDICTION = {"Off","Measure only","Light","Balanced","Strong"};
    private static final String[] ZOOM = {"Native","Fine Ctrl + wheel"};
    private static final String[] GAIN = {"0.5×","1×","1.5×","2×","3×"};
    private static final float[] ZOOM_GAIN = {.5f,1f,1.5f,2f,3f};
    private static final String[] MODIFIER_NAMES = {"Ctrl","Shift","Alt","Win"};
    private int zoom, gain;
    private static final String[] HEIGHT = {"Low","Eye"}, OVERLAY = {"Auto","Show","Hide"},
        WARP = {"Rotation","2 m","Off","Depth","XREAL plane"};
    private final PcControls pc;
    private final Activity activity;
    private final SharedPreferences settings;
    private final String name;
    private final boolean supported;
    private final float scale;
    private final TextView[] modifiers = new TextView[4];
    private String tracking, detail = "", page, returnPage;
    private boolean hands, muted;
    private volatile int mode, pending = -1;
    private int height, overlay, warp, targets;
    private int microphoneState, startup;
    private TextView microphoneButton;
    private TextView deviceLabel, trackingLabel, detailLabel, sound, resumeButton, gear, responseLabel;
    private String responseDetail = "Freshest frame at movement start";
    private PhoneKeyboard keyboard;
    private RemotePad pad;
    private LinearLayout quickList;
    private int headMode = 3, adaptiveMode = 3, headLimit;
    private String leadText = "";
    private TextView leadLabel;

    RemotePanel(PcControls pc, Activity activity, String name, String tracking,
                boolean hands, boolean supported, boolean muted, int height, int overlay, int warp, int targets) {
        super(activity);
        this.pc = pc;
        this.activity = activity;
        this.name = name;
        this.tracking = tracking;
        this.hands = hands;
        this.supported = supported;
        this.muted = muted;
        this.height = height;
        this.overlay = overlay;
        this.targets = targets;
        this.warp = warp;
        scale = getResources().getDisplayMetrics().density;
        settings = activity.getSharedPreferences("remote",0);
        startup = startMode(settings.getInt("startMode",2),supported);
        mode = startup;
        zoom = Math.max(0,Math.min(ZOOM.length-1,settings.getInt("pinchMode",0)));
        gain = Math.max(0,Math.min(GAIN.length-1,settings.getInt("pinchGain",1)));
        page = settings.getBoolean("setup",false) ? "remote" : "setup";
        setOrientation(VERTICAL);
        setClickable(true);
        setBackgroundColor(NIGHT);
        setPadding(dp(16),dp(14),dp(16),dp(14));
    }

    static int startMode(int preference, boolean supportsHands) {
        if (preference == 1 && !supportsHands) return 0;
        return preference >= 0 && preference < MODES.length ? preference : 2;
    }

    void startInput() {
        if (mode < 2 && hands != (mode == 1)) pc.action(mode == 1 ? "hands" : "beam");
    }

    void microphone(int state) {
        microphoneState = state;
        if (microphoneButton == null) return;
        boolean live = state == 3;
        int color = live ? GREEN : state == 4 ? ORANGE : WHITE;
        String label = state == 3 ? "Mic on" : state == 2 ? "Starting…" : state == 4 ? "Retry mic" : "Mic off";
        microphoneButton.setText(label);
        microphoneButton.setTextColor(color);
        microphoneButton.setSelected(live);
        microphoneButton.setContentDescription(live ? "Microphone on. Tap to mute" :
            state == 2 ? "Starting microphone. Tap to cancel" :
            state == 4 ? "Microphone unavailable. Tap to retry" : "Microphone off. Tap to enable");
        microphoneButton.setCompoundDrawables(null,glyph(live ? 11 : 12,color),null,null);
    }

    private void updateSpeaker() {
        if (sound == null) return;
        int color = muted ? WHITE : GREEN;
        sound.setText(muted ? "Speaker off" : "Speaker on");
        sound.setTextColor(color);
        sound.setSelected(!muted);
        sound.setContentDescription(muted ? "Speaker off. Tap to unmute" : "Speaker on. Tap to mute");
        sound.setCompoundDrawables(null,glyph(muted ? 13 : 8,color),null,null);
    }

    private void toggleMicrophone() {
        if (microphoneState == 0) {
            Toast.makeText(activity,"Enable Headset microphone in ALVR Audio, install VB-CABLE and reconnect.",
                Toast.LENGTH_LONG).show();
        } else if (microphoneState == 2 || microphoneState == 3) {
            pc.stopMicrophone();
        } else {
            pc.startMicrophone();
        }
    }

    private int dp(int n) { return Math.round(n * scale); }

    static GradientDrawable round(int color, int radius, float scale) {
        GradientDrawable shape = new GradientDrawable();
        shape.setColor(color);
        shape.setCornerRadius(scale * radius);
        shape.setStroke(1,0x18ffffff);
        return shape;
    }

    private void surface(View v, int color, int radius) {
        v.setBackground(new RippleDrawable(android.content.res.ColorStateList.valueOf(0x29ffffff),
            round(color,radius,scale),null));
    }

    private <T extends View> T add(LinearLayout parent, T view, int size, int gap) {
        boolean row = parent.getOrientation() == HORIZONTAL;
        int pixels = size < 0 ? LayoutParams.WRAP_CONTENT : dp(size);
        LayoutParams p = new LayoutParams(row ? pixels : -1, row ? -1 : pixels, size == 0 ? 1 : 0);
        if (row) p.leftMargin = dp(gap);
        else p.topMargin = dp(gap);
        parent.addView(view,p);
        return view;
    }

    private LinearLayout line(LinearLayout parent, int size, int gap) {
        LinearLayout bar = add(parent,new LinearLayout(activity),size,gap);
        bar.setGravity(Gravity.CENTER_VERTICAL);
        return bar;
    }

    private TextView text(LinearLayout parent, String label, int size, int color, int height, int gap) {
        TextView v = add(parent,new TextView(activity),height,gap);
        v.setText(label);
        v.setTextSize(size);
        v.setTextColor(color);
        v.setGravity(Gravity.CENTER_VERTICAL | Gravity.START);
        v.setIncludeFontPadding(false);
        return v;
    }

    private TextView button(LinearLayout parent, String title, int height, int gap, Runnable click) {
        TextView v = text(parent,title,14,WHITE,height,gap);
        v.setGravity(Gravity.CENTER);
        v.setTypeface(Typeface.DEFAULT_BOLD);
        surface(v,TILE,14);
        v.setOnClickListener(view -> click.run());
        return v;
    }

    private void primary(String title, Runnable click) {
        TextView v = button(this,title,52,14,click);
        surface(v,0xffff703e,16);
        v.setTextColor(0xff231407);
    }

    private LinearLayout scroll() {
        ScrollView scroll = add(this,new ScrollView(activity),0,0);
        LinearLayout content = new LinearLayout(activity);
        content.setOrientation(VERTICAL);
        content.setPadding(0,0,0,dp(12));
        scroll.addView(content,new ScrollView.LayoutParams(-1,-2));
        return content;
    }

    private TextView row(LinearLayout parent, String title, String detail, String state, boolean on, Runnable click) {
        LinearLayout bar = line(parent,68,6);
        surface(bar,TILE,15);
        bar.setPadding(dp(14),0,dp(12),0);
        LinearLayout labels = add(bar,new LinearLayout(activity),0,0);
        labels.setOrientation(VERTICAL);
        labels.setGravity(Gravity.CENTER_VERTICAL);
        text(labels,title,15,WHITE,-1,0).setTypeface(Typeface.DEFAULT_BOLD);
        TextView subtitle = text(labels,detail,12,GRAY,-1,3);
        text(bar,state+"  ›",13,on ? GREEN : ORANGE,-1,6);
        bar.setOnClickListener(v -> click.run());
        return subtitle;
    }

    private void go(String target) {
        page = target;
        drawPage();
    }

    void update(String tracking, String detail, boolean hands, boolean muted, int checks, int frames,
                int left, int right, int depth, int step, int best, String results) {
        boolean changed = aim[0] != left || aim[1] != right || this.depth != depth;
        boolean progress = this.step != step || !this.results.equals(results);
        aim[0] = left;
        aim[1] = right;
        this.depth = depth;
        this.step = step;
        this.best = best;
        this.results = results;
        this.tracking = tracking;
        this.detail = detail;
        this.muted = muted;
        if (trackingLabel != null) trackingLabel.setText(tracking);
        if (detailLabel != null && (mode < 2 || page.equals("calibrating"))) detailLabel.setText(detail);
        updateSpeaker();
        if (checks > 0) {
            responseDetail = frames+"/"+checks+" pre-render reads found a frame";
            if (responseLabel != null && pc.eager()) responseLabel.setText(responseDetail);
        }
        if (page.equals("calibrating") && step < 0 && progress) {
            page = "settings";
            changed = true;
        }
        if (this.hands != hands) {
            this.hands = hands;
            if (mode < 2) mode = hands ? 1 : 0;
            drawPage();
        } else if ((changed && page.equals("settings")) || (progress && page.equals("calibrating"))) {
            drawPage();
        }
    }

    void devicesChanged() {
        if (deviceLabel != null) deviceLabel.setText(pc.peripherals());
    }

    void switchFailed(boolean active) {
        if (page.equals("calibrating")) page = "settings";
        hands = active;
        if (!desktopMode()) mode = active ? 1 : 0;
        drawPage();
        Toast.makeText(activity,"XREAL could not switch input mode.",Toast.LENGTH_LONG).show();
    }

    void inputChanged() {
        if (page.equals("remote") && mode < 2 && resumeButton != null) {
            updateResume();
            return;
        }
        if (pc.connected() && page.equals("pair")) {
            page = returnPage;
            if (pending >= 0) mode = pending;
            pending = -1;
        }
        drawPage();
    }

    boolean desktopMode() { return mode >= 2 || pending >= 2; }

    void dismissKeyboard() {
        if (keyboard == null) return;
        keyboard.dismiss();
        keyboard = null;
    }

    void cancelPad() {
        if (pad != null) pad.cancel();
    }

    // Register the same non-destructive exit used by the visible Back, Done or Cancel button.
    private Runnable back(Runnable action) {
        pc.back.set(action);
        return action;
    }

    void drawPage() {
        dismissKeyboard();
        cancelPad();
        leadLabel = null;
        pad = null;
        deviceLabel = trackingLabel = detailLabel = sound = resumeButton = gear = responseLabel = null;
        microphoneButton = null;
        removeAllViews();
        switch (page) {
            case "remote": pc.back.set(null); remote(); break;
            case "quick":
                title("Quick settings");
                trackingLabel = text(this,tracking,14,GRAY,-1,6);
                quickList = scroll();
                text(quickList,"Reading glasses controls…",15,GRAY,-1,20);
                primary("Done",back(() -> {
                    pc.action("quickClose");
                    quickList = null;
                    go("remote");
                }));
                pc.action("quickOpen");
                break;
            case "settings": case "setup": settingsPage(); break;
            case "pair": pairPage(); break;
            case "prediction": predictionPage(); break;
            case "zoom": zoomPage(); break;
            case "access": case "glasses": case "bluetooth": permissionPage(); break;
            case "end":
                title("End stream?");
                text(this,"Return to the PC menu. Your PC input pairing and display preferences will be remembered.",15,GRAY,0,12);
                primary("End stream",() -> pc.action("end"));
                button(this,"Cancel",48,10,back(() -> go("remote")));
                break;
            case "height": choices("Pointer height",HEIGHT,height); break;
            case "startup": choices("Start on",MODES,startup); break;
            case "overlay": choices("Local overlay",OVERLAY,overlay); break;
            case "targets": choices("Target visibility",TARGETS,targets); break;
            case "aim": aimPage(); break;
            case "calibrating": calibrationPage(); break;
            case "depth": choices("Hand dot depth",DEPTH,depth); break;
            case "warp": choices("Stabilization",WARP,warp); break;
        }
    }

    private void title(String label) {
        text(this,label,26,WHITE,-1,8).setTypeface(Typeface.DEFAULT_BOLD);
    }

    private static String lead(int horizon, int percent, boolean estimated) {
        return Math.round(horizon*percent/100f)+" ms"+(percent == 0 ? "" : estimated ? " (pose)" : " (sensor)");
    }

    void headPrediction(int mode, int limit, int horizon, int turn, int position, int estimates) {
        if (!page.equals("quick")) return;
        headMode = mode;
        headLimit = limit;
        if (mode >= 2) adaptiveMode = mode;
        leadText = "ALVR: "+horizon+" ms\nTurn: "+lead(horizon,turn,(estimates & 1) != 0)+
            (position < 0 ? "" : "\nMove: "+lead(horizon,position,(estimates & 2) != 0));
        if (leadLabel != null && !leadText.contentEquals(leadLabel.getText())) leadLabel.setText(leadText);
    }

    private void predictionOptions(String[] labels, int first, boolean busy) {
        LinearLayout options = line(quickList,48,8);
        for (int i = 0; i < labels.length; i++) {
            int choice = first + i;
            boolean active = first == 0 && choice == 2 ? headMode >= 2 : headMode == choice;
            TextView option = button(options,labels[i],0,i == 0 ? 0 : 5,
                () -> pc.action("quickPrediction"+(first == 0 && choice == 2 ? adaptiveMode : choice)));
            option.setEnabled(!active && !busy);
            option.setSelected(active);
            if (active) {
                option.setTextColor(ORANGE);
                surface(option,0xff462820,14);
            }
            if (busy) option.setAlpha(.45f);
        }
    }

    void glasses(int dof, boolean supportsSix, boolean switching, int neckStrength, int brightness, int brightnessCount,
                 int tint, int tintCount, boolean applying, String hint, String message, boolean paced) {
        if (!page.equals("quick")) return;
        quickList.removeAllViews();
        boolean busy = switching || applying;
        text(quickList,"HEAD TRACKING",12,GRAY,-1,22);
        LinearLayout choices = line(quickList,54,8);
        for (int option : new int[]{3,6}) {
            boolean active = dof == option;
            boolean supported = option == 3 || supportsSix;
            TextView choice = button(choices,option+"DoF"+(active ? "   ✓" : ""),0,option == 3 ? 0 : 8,
                () -> pc.action("quick"+option));
            choice.setEnabled(supported && !busy && !active);
            choice.setSelected(active);
            if (active) {
                choice.setTextColor(ORANGE);
                surface(choice,0xff462820,14);
            }
            if (!supported || busy) choice.setAlpha(.45f);
        }
        text(quickList,hint,13,GRAY,-1,8);
        text(quickList,"VIDEO FRAME TIMING",12,GRAY,-1,20);
        LinearLayout timing = line(quickList,48,8);
        for (int mode = 0; mode < 2; mode++) {
            boolean smooth = mode == 1;
            boolean active = smooth == paced;
            TextView option = button(timing,smooth ? "Paced" : "Original",0,smooth ? 8 : 0,
                () -> pc.action(smooth ? "quickPacing1" : "quickPacing0"));
            option.setSelected(active);
            option.setEnabled(!active && !busy);
            if (active) {
                option.setTextColor(ORANGE);
                surface(option,0xff462820,14);
            }
            if (busy) option.setAlpha(.45f);
        }
        text(quickList,paced ? "Choose a frame just before each XR render." :
            "Use the first available frame and retry before rendering.",13,GRAY,-1,8);
        text(quickList,"HEAD PREDICTION",12,GRAY,-1,20);
        predictionOptions(new String[]{"Off","Original","Adaptive"},0,busy);
        if (headMode >= 2) {
            text(quickList,"Maximum lead",14,WHITE,-1,12);
            LinearLayout limits = line(quickList,48,8);
            for (int ms : new int[]{0,15,30,45}) {
                TextView option = button(limits,ms == 0 ? "Auto" : ms+" ms",0,ms == 0 ? 0 : 5,
                    () -> pc.action("quickLead"+ms));
                option.setEnabled(!busy && headLimit != ms);
                option.setSelected(headLimit == ms);
                if (headLimit == ms) {
                    option.setTextColor(ORANGE);
                    surface(option,0xff462820,14);
                }
            }
            text(quickList,"Braking strength",14,WHITE,-1,12);
            predictionOptions(new String[]{"Gentle","Balanced","Strong"},2,busy);
        }
        text(quickList,headMode == 0 ? "No extra head prediction. XREAL tracking stays on." :
            headMode == 1 ? "Original ALVR prediction without braking." :
            "Reduces prediction as you slow down. Strong cuts the lead sooner.",13,GRAY,-1,8);
        leadLabel = text(quickList,leadText,13,GREEN,-1,6);
        if (dof == 3) {
            text(quickList,"NECK COMPENSATION",12,GRAY,-1,20);
            LinearLayout levels = line(quickList,48,8);
            for (int i = 0; i <= 4; i++) {
                int value = i;
                TextView level = button(levels,i == 0 ? "Off" : (i*25)+"%",0,i == 0 ? 0 : 4,
                    () -> pc.action("quickNeck"+value));
                level.setEnabled(!busy && i != neckStrength);
                level.setSelected(i == neckStrength);
                if (i == neckStrength) {
                    level.setTextColor(ORANGE);
                    surface(level,0xff462820,12);
                }
            }
            text(quickList,"Estimates movement as you turn your head. Leaning still requires 6DoF.",13,GRAY,-1,8);
        }
        level("Glasses brightness","quickLight:",brightness,brightnessCount,busy);
        level("Electrochromic dimming","quickTint:",tint,tintCount,busy);
        if (applying) text(quickList,"Checking the new level…",13,GRAY,-1,16);
        if (!message.isEmpty()) text(quickList,message,14,ORANGE,-1,16);
        button(quickList,"Refresh glasses",46,20,() -> pc.action("quickOpen")).setEnabled(!busy);
    }

    private void level(String name, String action, int value, int count, boolean busy) {
        LinearLayout label = line(quickList,32,22);
        text(label,name,16,WHITE,0,0).setTypeface(Typeface.DEFAULT_BOLD);
        if (count < 2 || value < 0 || value >= count) {
            text(quickList,"Unavailable in XREAL. Use the glasses controls if supported.",13,GRAY,-1,4);
            return;
        }
        TextView number = text(label,(value+1)+" / "+count,14,ORANGE,-1,6);
        LinearLayout bar = line(quickList,48,6);
        TextView minus = button(bar,"−",48,0,() -> pc.action(action+(value-1)));
        SeekBar slider = add(bar,new SeekBar(activity),0,4);
        TextView plus = button(bar,"+",48,4,() -> pc.action(action+(value+1)));
        minus.setContentDescription("Decrease "+name);
        plus.setContentDescription("Increase "+name);
        minus.setEnabled(!busy && value > 0);
        plus.setEnabled(!busy && value < count-1);
        minus.setAlpha(minus.isEnabled() ? 1 : .4f);
        plus.setAlpha(plus.isEnabled() ? 1 : .4f);
        slider.setContentDescription(name);
        slider.setMax(count-1);
        slider.setProgress(value);
        slider.setEnabled(!busy);
        slider.setProgressTintList(android.content.res.ColorStateList.valueOf(ORANGE));
        slider.setThumbTintList(android.content.res.ColorStateList.valueOf(ORANGE));
        slider.setOnSeekBarChangeListener(new SeekBar.OnSeekBarChangeListener() {
            boolean dragging;
            public void onStartTrackingTouch(SeekBar view) { dragging = true; }
            public void onProgressChanged(SeekBar view, int next, boolean user) {
                number.setText((next+1)+" / "+count);
                if (user && !dragging && next != value) pc.action(action+next);
            }
            public void onStopTrackingTouch(SeekBar view) {
                dragging = false;
                if (view.getProgress() != value) pc.action(action+view.getProgress());
            }
        });
    }

    private boolean accessibility() {
        AccessibilityManager manager = activity.getSystemService(AccessibilityManager.class);
        for (AccessibilityServiceInfo service : manager.getEnabledAccessibilityServiceList(
                AccessibilityServiceInfo.FEEDBACK_ALL_MASK)) {
            if (WinKeyService.class.getName().equals(service.getResolveInfo().serviceInfo.name)) return true;
        }
        return false;
    }

    private void settingsPage() {
        boolean first = page.equals("setup");
        title(first ? "Set up your remote" : "Settings");
        if (first) text(this,"Streaming is ready. These extras are optional and can be changed anytime.",14,GRAY,-1,10);
        LinearLayout list = scroll();
        text(list,"PC CONTROL",12,GRAY,-1,22);
        if (!first) row(list,"Start on","Next connection",MODES[startup],true,() -> go("startup"));
        String state = pc.connected() ? "On" : pc.busy() ? "Connecting" : pc.needsReset() ? "Reset" :
            pc.paired() ? "Resume" : "Pair";
        row(list,"Keyboard & mouse","Send input to "+name,state,pc.connected(),() -> pair(-1));
        deviceLabel = row(list,"Bluetooth devices",pc.peripherals(),"Manage",false,() -> permission("bluetooth"));
        if (!first) {
            row(list,"Pinch zoom","Touchpad · "+GAIN[gain],ZOOM[zoom],false,() -> go("zoom"));
            row(list,"Mouse prediction","Experimental · mouse and touchpad",
                pc.connected() && !pc.motionSupported() ? "Update PC" : PREDICTION[pc.prediction()],
                pc.motionSupported() && pc.prediction() > 0,() -> go("prediction"));
            responseLabel = row(list,"Fast response",pc.eager() ? responseDetail : "Freshest frame at movement start",
                pc.eager() ? "On" : "Off",pc.eager(),
                () -> { pc.setEager(!pc.eager()); drawPage(); });
        }
        if (first) text(list,"No accessories? Pair PC input to use the phone keyboard and touchpad.",13,GRAY,-1,10);
        text(list,"ANDROID PERMISSIONS",12,GRAY,-1,22);
        text(list,"Glasses microphone · sends live audio to this PC while enabled. Off on disconnect or focus loss.",13,GRAY,-1,8);
        microphoneButton = button(list,"Mic off",62,6,this::toggleMicrophone);
        microphone(microphoneState);
        boolean glasses = Settings.canDrawOverlays(activity), win = accessibility();
        row(list,"Keep glasses on","Display over other apps",glasses ? "On" : "Set up",glasses,() -> permission("glasses"));
        row(list,"Win & Alt shortcuts","Accessibility",win ? "On" : "Set up",win,() -> permission("access"));
        if (!first) {
            text(list,"GLASSES",12,GRAY,-1,22);
            row(list,"Pointer height","Beam controller",HEIGHT[height],false,() -> go("height"));
            row(list,"Local overlay","Dots and hand outlines",OVERLAY[overlay],false,() -> go("overlay"));
            row(list,"Target visibility","Beam and hand dots",TARGETS[targets],false,() -> go("targets"));
            if (supported) {
                row(list,"Left hand aim","Choose or calibrate",AIM[aim[0]],false,() -> { side = 0; go("aim"); });
                row(list,"Right hand aim","Choose or calibrate",AIM[aim[1]],false,() -> { side = 1; go("aim"); });
                row(list,"Hand dot depth","Estimated distance to panel",DEPTH[depth],false,() -> go("depth"));
            }
            row(list,"Stabilization","Reprojection mode",WARP[warp],false,() -> go("warp"));
        }
        primary(first ? "Open remote" : "Back to remote",back(() -> {
            settings.edit().putBoolean("setup",true).apply();
            go("remote");
        }));
    }

    private void aimPage() {
        title(side == 0 ? "Left hand aim" : "Right hand aim");
        LinearLayout list = scroll();
        text(list,"Choose a method or aim at nine targets in the glasses to compare all three.",15,GRAY,-1,16);
        String[] descriptions = {"Use XREAL's pointer when available","Blend arm and wrist direction",
            "Steer with head and hand · no eye tracking"};
        for (int i = 0; i < AIM.length; i++) {
            int method = i;
            row(list,AIM[i],descriptions[i],aim[side] == i ? "Selected" : "",aim[side] == i,() -> {
                pc.action("aim"+side+method);
                aim[side] = method;
                go("settings");
            });
        }
        button(list,"Reset this hand",46,16,() -> {
            pc.action("resetAim"+side);
            aim[side] = 0;
            go("settings");
        });
        text(list,"Calibration temporarily replaces the stream view. Open your hand, point naturally at each ring and pinch. Release between targets. No pinches go to the PC.",14,GRAY,-1,16);
        primary("Calibrate "+(side == 0 ? "left" : "right")+" hand",() -> {
            mode = 1;
            step = -1;
            best = -1;
            results = "";
            pc.action("calibrate"+side);
            go("calibrating");
        });
        button(this,"Back",48,10,back(() -> go("settings")));
    }

    private void calibrationPage() {
        title(side == 0 ? "Left hand calibration" : "Right hand calibration");
        LinearLayout list = scroll();
        if (results.isEmpty()) {
            text(list,"Point at each ring in the glasses and pinch. Open your hand between targets.",16,GRAY,-1,20);
            text(list,step < 0 ? "Starting..." : step+" / 9 targets sampled",20,GREEN,-1,24);
            detailLabel = text(list,detail,15,WHITE,-1,14);
        } else {
            text(list,results,15,WHITE,-1,18);
            text(list,"Error estimates how well the correction fits unseen targets. Save applies only the recommended method to this hand.",13,GRAY,-1,8);
            if (best >= 0) primary("Save "+AIM[best],() -> {
                pc.action("saveAim");
                aim[side] = best;
                go("remote");
            });
        }
        button(this,"Cancel",48,10,back(() -> { pc.action("cancelAim"); go("settings"); }));
    }

    private void zoomPage() {
        title("Pinch zoom");
        LinearLayout list = scroll();
        text(list,"Use one setting for all PC apps. If zoom jumps in large steps, try Fine Ctrl + wheel.",14,GRAY,-1,14);
        for (int i = 0; i < ZOOM.length; i++) {
            int value = i;
            row(list,ZOOM[i],i == 0 ? "Windows touchpad gesture" : "Small wheel steps during pinch",
                zoom == i ? "Selected" : "",zoom == i,() -> {
                    zoom = value;
                    settings.edit().putInt("pinchMode",value).apply();
                    drawPage();
                });
        }
        text(list,"SENSITIVITY",12,GRAY,-1,20);
        LinearLayout levels = line(list,48,10);
        for (int i = 0; i < GAIN.length; i++) {
            int value = i;
            TextView level = button(levels,GAIN[i],0,i == 0 ? 0 : 4,() -> {
                gain = value;
                settings.edit().putInt("pinchGain",value).apply();
                drawPage();
            });
            if (i == gain) level.setTextColor(ORANGE);
        }
        if (zoom == 0 && pc.connected() && !pc.zoomSupported())
            text(list,"Update ALVR Beam Streamer for Native zoom or choose Fine Ctrl + wheel.",14,ORANGE,-1,12);
        primary("Done",back(() -> go("settings")));
    }

    private void predictionPage() {
        title("Mouse prediction");
        LinearLayout list = scroll();
        text(list,"Measure only compares predictions against real movements without moving the pointer ahead. See results in the PC companion.",14,GRAY,-1,16);
        text(list,"Light, Balanced and Strong can move the real PC pointer ahead by up to 8, 16 or 24 ms. Overshoot is possible. Prediction stops for clicks and drags.",14,GRAY,-1,12);
        if (pc.connected() && !pc.motionSupported())
            text(list,"Update ALVR Beam Streamer to use prediction. Input is currently unmodified.",14,ORANGE,-1,12);
        for (int i = 0; i < PREDICTION.length; i++) {
            int value = i;
            boolean selected = pc.prediction() == i;
            TextView option = button(list,PREDICTION[i]+(selected ? "   ✓" : ""),49,8,() -> {
                pc.setPrediction(value);
                go("settings");
            });
            if (selected) option.setTextColor(ORANGE);
        }
        button(this,"Back",48,10,back(() -> go("settings")));
    }

    private void choices(String title, String[] options, int selected) {
        title(title);
        LinearLayout list = scroll();
        if (page.equals("warp"))
            text(list,"Depth warps each surface separately. XREAL plane asks the glasses to stabilize one distance at the centre of your view, without local position warping. Both use rotation without position tracking.",14,GRAY,-1,12);
        for (int i = 0; i < options.length; i++) {
            int value = i;
            TextView choice = button(list,options[i]+(selected == i ? "   ✓" : ""),54,10,() -> {
                if (page.equals("startup")) {
                    startup = value;
                    settings.edit().putInt("startMode",value).apply();
                } else pc.action(page+value);
                if (page.equals("height")) height = value;
                if (page.equals("overlay")) overlay = value;
                if (page.equals("targets")) targets = value;
                if (page.equals("depth")) depth = value;
                if (page.equals("warp")) warp = value;
                go("settings");
            });
            if (selected == i) choice.setTextColor(ORANGE);
            if (page.equals("startup") && i == 1 && !supported) {
                choice.setEnabled(false);
                choice.setAlpha(.35f);
            }
        }
        button(this,"Back",48,10,back(() -> go("settings")));
    }

    private void permission(String target) {
        returnPage = page;
        go(target);
    }

    private void permissionPage() {
        boolean win = page.equals("access"), bt = page.equals("bluetooth");
        title(bt ? "Bluetooth devices" : win ? "Win & Alt shortcuts" : "Keep glasses on");
        LinearLayout list = scroll();
        String message = bt ? "Put the keyboard or mouse in pairing mode. In Bluetooth settings, choose Pair new device, then select it. Return here when done."
            : win ? "Choose ALVR Beam - Win & Alt shortcuts in Android Accessibility. This allows the service to observe key events. Win, Alt+Tab, Alt+Shift+Tab and Alt+Esc go to your PC only while the paired stream is in focus. It does not read the screen or save keystrokes."
            : "Allow ALVR Beam to display over other apps so your glasses can keep streaming while you use the phone. PC input pauses when you leave ALVR Beam.";
        text(list,message,16,GRAY,-1,24);
        boolean on = win ? accessibility() : !bt && Settings.canDrawOverlays(activity);
        TextView state = text(list,bt ? pc.peripherals() : on ? "Enabled" : "Not enabled",15,on ? GREEN : ORANGE,-1,22);
        if (bt) deviceLabel = state;
        primary(bt ? "Open Bluetooth" : win ? "Open Accessibility" : "Open display permission",() -> {
            Intent intent = new Intent(bt ? Settings.ACTION_BLUETOOTH_SETTINGS :
                win ? Settings.ACTION_ACCESSIBILITY_SETTINGS : Settings.ACTION_MANAGE_OVERLAY_PERMISSION);
            if (!win && !bt) intent.setData(Uri.parse("package:"+activity.getPackageName()));
            try { activity.startActivity(intent); }
            catch (ActivityNotFoundException | SecurityException e) {
                Toast.makeText(activity,"Open this permission manually in Android Settings.",Toast.LENGTH_LONG).show();
            }
        });
        button(this,"Done",48,10,back(() -> go(returnPage)));
    }

    private void pair(int next) {
        returnPage = page;
        pending = next;
        page = "pair";
        if (!pc.busy() && !pc.connected() && !pc.needsReset()) {
            if (!pc.paired()) pc.toggle();
            else if (next >= 2) pc.resumeNow();
        }
        drawPage();
    }

    private void pairPage() {
        boolean on = pc.connected();
        title(on ? "Keyboard & mouse" : pc.paired() ? "Resume PC input" : "Pair PC input");
        LinearLayout list = scroll();
        text(list,name,18,WHITE,-1,22);
        String code = pc.code();
        if (on) {
            text(list,"Paired. Physical devices and phone controls work while this stream is in focus. To revoke input, select this Beam in the Streamer's Devices list.",15,GRAY,-1,16);
            primary("Pause PC input",() -> { pc.toggle(); go(returnPage); });
        } else if (pc.busy()) {
            if (code == null) text(list,"Connecting to ALVR Beam Streamer...",15,GRAY,-1,16);
            else {
                text(list,"Check that this code matches ALVR Beam Streamer. Confirm on both devices.",15,GRAY,-1,16);
                TextView digits = text(list,code.substring(0,4)+" "+code.substring(4,8)+" "+code.substring(8),24,WHITE,72,24);
                digits.setTypeface(Typeface.MONOSPACE,Typeface.BOLD);
                digits.setGravity(Gravity.CENTER);
                digits.setBackground(round(0xff090a0e,14,scale));
                if (pc.confirmed()) text(list,"Beam confirmed. Choose Allow on the PC.",15,GREEN,-1,18);
                else primary("Codes match",() -> { pc.confirm(code); drawPage(); });
            }
        } else {
            text(list,pc.status().replace('\n',' '),15,GRAY,-1,16);
            if (!pc.paired()) text(list,"Open ALVR Beam Streamer on this PC and compare both codes. Your other PC pairings will be kept.",14,GRAY,-1,16);
            primary(pc.needsReset() ? "Pair this PC" : pc.paired() ? "Resume PC input" : "Pair again",
                () -> { pc.toggle(); drawPage(); });
        }
        button(this,on ? "Done" : "Cancel",48,10,back(() -> {
            if (pc.busy()) pc.toggle();
            pending = -1;
            go(returnPage);
        }));
    }

    private void select(int next) {
        if (next == 2 && mode == 2 && pc.connected()) return;
        if (keyboard != null) keyboard.finishTyping();
        if (next >= 2 && !pc.connected()) { pair(next); return; }
        if (next < 2 && hands != (next == 1)) pc.action(next == 1 ? "hands" : "beam");
        mode = next;
        drawPage();
    }

    private void updateResume() {
        boolean missing = !pc.connected() || !accessibility() || !Settings.canDrawOverlays(activity);
        gear.setCompoundDrawables(null,glyph(4,missing ? ORANGE : WHITE),null,null);
        resumeButton.setVisibility(!pc.connected() && (pc.paired() || pc.needsReset()) ? VISIBLE : GONE);
        resumeButton.setEnabled(!pc.busy());
        resumeButton.setText(pc.needsReset() ? "Review PC pairing" : pc.busy() ?
            "Connecting keyboard & mouse..." : pc.retrying() ? "Reconnecting input · Retry now" :
            "Resume keyboard & mouse");
    }

    private void remote() {
        LinearLayout bar = line(this,48,0);
        LinearLayout label = add(bar,new LinearLayout(activity),0,0);
        label.setOrientation(VERTICAL);
        label.setGravity(Gravity.CENTER_VERTICAL);
        TextView host = text(label,"●  "+name,17,WHITE,-1,0);
        host.setSingleLine();
        host.setTypeface(Typeface.DEFAULT_BOLD);
        trackingLabel = text(label,tracking,12,GRAY,-1,3);
        trackingLabel.setSingleLine();
        trackingLabel.setEllipsize(android.text.TextUtils.TruncateAt.MIDDLE);
        TextView quickSettings = button(bar,"",48,5,() -> {
            if (keyboard != null) keyboard.finishTyping();
            go("quick");
        });
        quickSettings.setPadding(0,dp(12),0,0);
        quickSettings.setContentDescription("Quick settings");
        quickSettings.setCompoundDrawables(null,glyph(10,WHITE),null,null);
        gear = button(bar,"",48,6,() -> go("settings"));
        gear.setPadding(0,dp(12),0,0);
        gear.setContentDescription("Settings");
        TextView end = button(bar,"",48,8,() -> go("end"));
        end.setCompoundDrawables(null,glyph(5,0xffff9483),null,null);
        end.setPadding(0,dp(12),0,0);
        end.setContentDescription("End stream");
        resumeButton = button(this,"",46,10,() -> {
            if (pc.needsReset()) pair(-1);
            else pc.resumeNow();
        });
        resumeButton.setTextColor(ORANGE);
        updateResume();
        LinearLayout tabs = line(this,72,16);
        tabs.setBackground(round(0xff0c0d12,18,scale));
        tabs.setPadding(dp(4),dp(4),dp(4),dp(4));
        for (int i = 0; i < MODES.length; i++) {
            int id = i, color = mode == i ? ORANGE : GRAY;
            TextView tab = button(tabs,MODES[i],0,0,() -> select(id));
            tab.setTextSize(12);
            tab.setTextColor(color);
            tab.setCompoundDrawablePadding(dp(4));
            tab.setCompoundDrawables(null,glyph(i,color),null,null);
            surface(tab,mode == i ? 0xff39251f : 0x00000000,14);
            tab.setSelected(i == mode);
            if (i == 1 && !supported) { tab.setEnabled(false); tab.setAlpha(.35f); }
        }
        if (desktopMode() && !pc.connected()) {
            text(this,"PC input paused. VR controls stay off until you choose Beam or Hands.",16,GRAY,0,18);
            if (!pc.busy()) primary("Keyboard & mouse",() -> pair(mode));
            return;
        }
        if (mode == 3) {
            keyboardPage();
            return;
        }
        String padHint = zoom == 1 || pc.zoomSupported() ?
            "Hold to drag  ·  Pinch to zoom  "+GAIN[gain] : "Hold to drag  ·  Update PC for zoom";
        detailLabel = text(this,mode == 2 ? padHint : detail,13,GRAY,32,5);
        detailLabel.setGravity(Gravity.CENTER);
        pad = add(this,new RemotePad(pc,mode,ZOOM_GAIN[gain],zoom == 1,this::updatePadModifiers),0,4);
        if (mode == 0) {
            TextView beam = button(this,"Center Beam",50,8,() -> pc.action("centerBeam"));
            beam.setTextColor(ORANGE);
        } else if (mode == 2) {
            TextView hint = text(this,"Swipe down to lock · Tap the locked key to release",12,GRAY,22,6);
            hint.setGravity(Gravity.CENTER);
            LinearLayout strip = line(this,46,4);
            for (int i = 0; i < modifiers.length; i++) padModifier(strip,i,pad.modifiers);
            updatePadModifiers();
            LinearLayout clicks = line(this,54,8);
            mouseButton(clicks,"Left click",0,pad.left);
            mouseButton(clicks,"Right click",10,pad.right);
        }
        LinearLayout quick = line(this,66,16);
        TextView center = quickButton(quick,"Recenter",() -> pc.action("center"));
        center.setContentDescription("Recenter View");
        TextView steam = quickButton(quick,"SteamVR",() -> pc.action("steam"));
        if (desktopMode()) { steam.setEnabled(false); steam.setAlpha(.35f); }
        sound = quickButton(quick,"",() -> pc.action("mute"));
        microphoneButton = quickButton(quick,"",this::toggleMicrophone);
        updateSpeaker();
        microphone(microphoneState);
        center.setCompoundDrawables(null,glyph(6,WHITE),null,null);
        steam.setCompoundDrawables(null,glyph(7,WHITE),null,null);
    }

    private TextView quickButton(LinearLayout row, String title, Runnable click) {
        TextView view = button(row,title,0,row.getChildCount() == 0 ? 0 : 8,click);
        view.setPadding(dp(2),dp(10),dp(2),dp(9));
        view.setCompoundDrawablePadding(dp(5));
        view.setMaxLines(1);
        view.setAutoSizeTextTypeUniformWithConfiguration(9,12,1,android.util.TypedValue.COMPLEX_UNIT_SP);
        return view;
    }

    private void padModifier(LinearLayout row, int index, PadModifiers keys) {
        TextView key = button(row,MODIFIER_NAMES[index],0,index == 0 ? 0 : 6,() -> {
            keys.press(index);
            keys.release(index,true);
        });
        modifiers[index] = key;
        key.setTextColor(GRAY);
        key.setCompoundDrawablePadding(dp(2));
        key.setOnTouchListener(new View.OnTouchListener() {
            final int slop = ViewConfiguration.get(activity).getScaledTouchSlop();
            float x, y;
            boolean moved;

            @Override public boolean onTouch(View view, MotionEvent event) {
                switch (event.getActionMasked()) {
                    case MotionEvent.ACTION_DOWN:
                        x = event.getX();
                        y = event.getY();
                        moved = false;
                        keys.press(index);
                        break;
                    case MotionEvent.ACTION_MOVE:
                        if (Math.hypot(event.getX()-x,event.getY()-y) > slop) moved = true;
                        break;
                    case MotionEvent.ACTION_UP:
                        float dx = event.getX()-x, dy = event.getY()-y;
                        boolean locked = keys.locked(index);
                        if (dy >= dp(24) && dy > Math.abs(dx)) keys.lock(index);
                        else keys.release(index,!moved && Math.hypot(dx,dy) <= slop &&
                            event.getEventTime()-event.getDownTime() < ViewConfiguration.getLongPressTimeout());
                        if (locked != keys.locked(index))
                            view.performHapticFeedback(HapticFeedbackConstants.VIRTUAL_KEY);
                        break;
                    case MotionEvent.ACTION_POINTER_DOWN:
                    case MotionEvent.ACTION_CANCEL:
                        keys.release(index,false);
                        break;
                }
                return true;
            }
        });
    }

    private void updatePadModifiers() {
        if (pad == null || mode != 2) return;
        for (int i = 0; i < modifiers.length; i++) {
            TextView key = modifiers[i];
            boolean active = pad.modifiers.selected(i), locked = pad.modifiers.locked(i);
            if (key == null || (key.isSelected() == active && key.isActivated() == locked)) continue;
            key.setSelected(active);
            key.setActivated(locked);
            key.setTextColor(locked ? GREEN : active ? ORANGE : GRAY);
            key.setCompoundDrawables(locked ? glyph(9,GREEN) : null,null,null,null);
            key.setContentDescription(MODIFIER_NAMES[i]+(locked ? ", locked, tap to unlock" : active ? ", active" : ""));
            surface(key,locked ? 0xff173b32 : active ? 0xff462820 : TILE,12);
        }
    }

    private void mouseButton(LinearLayout row, String title, int gap, PadButton input) {
        // Keep click activation for keyboard/accessibility, but touch needs both edges.
        TextView key = button(row,title,0,gap,() -> input.tap(SystemClock.uptimeMillis()));
        key.setOnTouchListener((view,event) -> {
            switch (event.getActionMasked()) {
                case MotionEvent.ACTION_DOWN:
                    view.setPressed(input.press(SystemClock.uptimeMillis()));
                    break;
                case MotionEvent.ACTION_UP:
                case MotionEvent.ACTION_CANCEL:
                    if (view.isPressed()) {
                        if (event.getActionMasked() == MotionEvent.ACTION_CANCEL) input.cancel();
                        else input.release(SystemClock.uptimeMillis());
                        view.setPressed(false);
                    }
                    break;
            }
            return true;
        });
    }

    private void keyboardPage() {
        LinearLayout bar = line(this,44,10);
        int[] codes = {KeyEvent.KEYCODE_DPAD_LEFT,KeyEvent.KEYCODE_DPAD_UP,
            KeyEvent.KEYCODE_DPAD_DOWN,KeyEvent.KEYCODE_DPAD_RIGHT};
        String[] arrows = {"←","↑","↓","→"};
        String[] labels = {"Left arrow","Up arrow","Down arrow","Right arrow"};
        for (int i = 0; i < codes.length; i++) {
            int code = codes[i];
            TextView arrow = button(bar,arrows[i],0,i == 0 ? 0 : 4,() -> keyboard.special(code));
            arrow.setContentDescription(labels[i]);
            arrow.setTextSize(20);
        }
        button(bar,"Done",76,8,() -> select(2));
        keyboard = add(this,new PhoneKeyboard(pc,this::updateModifiers),0,10);
        keyboard.setBackground(round(0xff22242d,16,scale));
        keyboard.setPadding(dp(14),dp(12),dp(14),dp(12));
        text(this,"Tap a modifier, then a key. Hold Win for Start.",12,GRAY,-1,8);
        LinearLayout strip = line(this,48,10);
        String[] keys = {"Esc","Tab",MODIFIER_NAMES[0],MODIFIER_NAMES[1],MODIFIER_NAMES[2],MODIFIER_NAMES[3],"Enter"};
        for (int i = 0; i < keys.length; i++) {
            int index = i;
            TextView key = button(strip,keys[i],0,i == 0 ? 0 : 3,() -> {
                if (index == 0) keyboard.special(KeyEvent.KEYCODE_ESCAPE);
                else if (index == 1) keyboard.special(KeyEvent.KEYCODE_TAB);
                else if (index == 6) keyboard.special(KeyEvent.KEYCODE_ENTER);
                else keyboard.modifier(index-2);
            });
            key.setTextSize(12);
            if (i >= 2 && i <= 5) modifiers[i-2] = key;
            if (i == 5) key.setOnLongClickListener(v -> {
                keyboard.special(KeyEvent.KEYCODE_META_LEFT);
                return true;
            });
        }
        keyboard.show();
    }

    private void updateModifiers() {
        for (int i = 0; i < modifiers.length; i++) {
            boolean active = keyboard.input.selected(i);
            modifiers[i].setSelected(active);
            modifiers[i].setTextColor(active ? ORANGE : WHITE);
            surface(modifiers[i],active ? 0xff462820 : TILE,12);
        }
    }

    private Drawable glyph(int id, int color) {
        Drawable d = new Drawable() {
            @Override public void draw(Canvas canvas) {
                canvas.save();
                canvas.translate(getBounds().exactCenterX(),getBounds().exactCenterY());
                canvas.scale(scale,scale);
                symbol(canvas,id,color);
                canvas.restore();
            }
            @Override public void setAlpha(int alpha) {}
            @Override public void setColorFilter(ColorFilter filter) {}
            @Override @SuppressWarnings("deprecation") public int getOpacity() { return PixelFormat.TRANSLUCENT; }
        };
        int size = dp(id == 9 ? 17 : 24);
        d.setBounds(0,0,size,size);
        return d;
    }

    static void symbol(Canvas canvas, int id, int color) {
        Paint p = new Paint(Paint.ANTI_ALIAS_FLAG);
        p.setColor(color);
        p.setStyle(Paint.Style.STROKE);
        p.setStrokeJoin(Paint.Join.ROUND);
        p.setStrokeCap(Paint.Cap.ROUND);
        p.setStrokeWidth(1.65f);
        if (id == 0) {
            Path path = new Path();
            path.moveTo(-7,-9); path.lineTo(8,1); path.lineTo(1,2); path.lineTo(-2,9); path.close();
            canvas.drawPath(path,p);
        } else if (id == 1) {
            Path path = new Path();
            path.moveTo(-5,1); path.lineTo(-5,-6); path.quadTo(-3.5f,-10,-2,-6); path.lineTo(-2,-1);
            path.lineTo(-2,-9); path.quadTo(0,-12,1,-9); path.lineTo(1,-1);
            path.lineTo(1,-7); path.quadTo(3,-10,4,-7); path.lineTo(4,0);
            path.lineTo(4,-4); path.quadTo(7,-7,7,-3); path.lineTo(7,4);
            path.quadTo(4,14,-5,7); path.lineTo(-10,0); path.quadTo(-9,-3,-5,1);
            canvas.drawPath(path,p);
        } else if (id == 4) {
            canvas.drawCircle(0,0,3,p);
            canvas.drawCircle(0,0,8,p);
            for (int i=0; i<8; i++) {
                canvas.drawLine(0,8,0,10,p);
                canvas.rotate(45);
            }
        } else if (id == 5) {
            canvas.drawArc(-8,-8,8,8,-52,284,false,p);
            canvas.drawLine(0,-10,0,0,p);
        } else if (id == 6) {
            canvas.drawCircle(0,0,7,p);
            for (int i=0; i<4; i++) {
                canvas.drawLine(0,4,0,10,p);
                canvas.rotate(90);
            }
        } else if (id == 7) {
            canvas.drawCircle(4,-4,5,p);
            canvas.drawCircle(4,-4,2,p);
            canvas.drawCircle(-4,5,3.5f,p);
            canvas.drawLines(new float[]{-10,2,-4,5, -5,1,-1,-5, -1,7,7,0},p);
        } else if (id == 8 || id == 13) {
            Path path = new Path();
            path.moveTo(-9,-3); path.lineTo(-5,-3); path.lineTo(0,-7); path.lineTo(0,7);
            path.lineTo(-5,3); path.lineTo(-9,3); path.close();
            canvas.drawPath(path,p);
            if (id == 8) {
                canvas.drawArc(-5,-5,5,5,-45,90,false,p);
                canvas.drawArc(-9,-9,9,9,-45,90,false,p);
            } else {
                canvas.drawLines(new float[]{4,-3,10,3, 4,3,10,-3},p);
            }
        } else if (id == 9) {
            canvas.drawRoundRect(-6,-1,6,7,2,2,p);
            canvas.drawArc(-4,-7,4,1,180,180,false,p);
            canvas.drawLines(new float[]{-4,-3,-4,-1, 4,-3,4,-1, 0,2,0,4},p);
        } else if (id == 10) {
            for (int y = -7; y <= 7; y += 7) {
                int x = y == 0 ? 4 : -4;
                canvas.drawLine(-9,y,x-2,y,p);
                canvas.drawCircle(x,y,2,p);
                canvas.drawLine(x+2,y,9,y,p);
            }
        } else if (id == 11 || id == 12) {
            canvas.drawRoundRect(-3.5f,-10,3.5f,3,3.5f,3.5f,p);
            canvas.drawArc(-7,-7,7,7,0,180,false,p);
            canvas.drawLines(new float[]{0,7,0,10, -3,10,3,10},p);
            if (id == 12) {
                p.setColor(TILE);
                p.setStrokeWidth(4.5f);
                canvas.drawLine(-9,-9,9,9,p);
                p.setColor(color);
                p.setStrokeWidth(1.8f);
                canvas.drawLine(-9,-9,9,9,p);
            }
        } else {
            canvas.drawRoundRect(-10,-7,10,7,2,2,p);
            if (id == 2) {
                canvas.drawLine(-10,2,10,2,p);
                canvas.drawLine(0,2,0,7,p);
            } else {
                for (int x=-6; x<=6; x+=3) {
                    canvas.drawPoint(x,-3,p);
                    canvas.drawPoint(x,0,p);
                }
                canvas.drawLine(-4,4,4,4,p);
            }
        }
    }
}
