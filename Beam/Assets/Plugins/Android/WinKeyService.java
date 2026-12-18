package com.avtl.beam;

import android.accessibilityservice.AccessibilityService;
import android.accessibilityservice.AccessibilityServiceInfo;
import android.content.Intent;
import android.view.KeyEvent;
import android.view.accessibility.AccessibilityEvent;

// All callbacks and changes to the filter run on Android's UI thread.
public final class WinKeyService extends AccessibilityService {
    private static WinKeyService instance;
    private static volatile boolean filtering;

    static boolean active() { return filtering; }

    static void update() {
        if (instance == null) return;
        boolean requested = PcControls.canCapture();
        if (requested == filtering) return;
        AccessibilityServiceInfo info = instance.getServiceInfo();
        if (info == null) return;
        if (requested) info.flags |= AccessibilityServiceInfo.FLAG_REQUEST_FILTER_KEY_EVENTS;
        else info.flags &= ~AccessibilityServiceInfo.FLAG_REQUEST_FILTER_KEY_EVENTS;
        instance.setServiceInfo(info);
        filtering = requested;
    }

    @Override protected void onServiceConnected() {
        instance = this;
        update();
    }

    @Override protected boolean onKeyEvent(KeyEvent event) {
        return filtering && PcControls.forwardShortcut(event);
    }

    @Override public boolean onUnbind(Intent intent) {
        if (instance == this) {
            instance = null;
            filtering = false;
            PcControls.releaseShortcuts();
        }
        return super.onUnbind(intent);
    }

    @Override public void onAccessibilityEvent(AccessibilityEvent event) {}
    @Override public void onInterrupt() {}
}
