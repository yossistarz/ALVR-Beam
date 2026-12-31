package com.avtl.beam;

import android.app.Activity;
import android.os.Build;
import android.view.KeyEvent;
import android.window.OnBackInvokedCallback;
import android.window.OnBackInvokedDispatcher;

// UI thread only. Leave Back to the IME, Unity or MyGlasses at the root.
final class PanelBack {
    private final Activity activity;
    private Runnable action, unregister;

    PanelBack(Activity activity) { this.activity = activity; }

    void set(Runnable next) {
        action = next;
        if (next == null) {
            if (unregister != null) unregister.run();
            unregister = null;
        } else if (unregister == null && Build.VERSION.SDK_INT >= 33) {
            unregister = Api33.register(activity, this::invoke);
        }
    }

    private void invoke() {
        if (action != null) action.run();
    }

    boolean key(KeyEvent event) {
        if (event.getKeyCode() != KeyEvent.KEYCODE_BACK || action == null) return false;
        if (event.getAction() == KeyEvent.ACTION_UP && !event.isCanceled()) invoke();
        return true;
    }

    private static final class Api33 {
        static Runnable register(Activity activity, Runnable action) {
            OnBackInvokedDispatcher dispatcher = activity.getOnBackInvokedDispatcher();
            OnBackInvokedCallback callback = action::run;
            dispatcher.registerOnBackInvokedCallback(OnBackInvokedDispatcher.PRIORITY_DEFAULT, callback);
            return () -> dispatcher.unregisterOnBackInvokedCallback(callback);
        }
    }
}
