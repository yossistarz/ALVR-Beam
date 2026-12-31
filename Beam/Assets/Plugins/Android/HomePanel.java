package com.avtl.beam;

import android.app.Activity;
import android.graphics.Color;
import android.view.View;
import android.view.ViewGroup;
import android.webkit.JavascriptInterface;
import android.webkit.WebResourceError;
import android.webkit.WebResourceRequest;
import android.webkit.WebSettings;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import java.io.BufferedReader;
import java.io.IOException;
import java.io.InputStreamReader;
import java.nio.charset.StandardCharsets;
import java.util.UUID;
import java.util.concurrent.ArrayBlockingQueue;

// One local page per visit to the start screen. Never load content from a PC.
public final class HomePanel {
    private final Activity activity;
    private final PanelBack back;
    private final ArrayBlockingQueue<String> actions = new ArrayBlockingQueue<>(32);
    private WebView web;
    private volatile boolean closed;

    public HomePanel(Activity activity) {
        this.activity = activity;
        back = new PanelBack(activity);
        activity.runOnUiThread(this::attach);
    }

    private String asset(String file) throws IOException {
        try (BufferedReader reader = new BufferedReader(new InputStreamReader(
                activity.getAssets().open("Panels/" + file), StandardCharsets.UTF_8))) {
            StringBuilder text = new StringBuilder();
            char[] buffer = new char[4096];
            int count;
            while ((count = reader.read(buffer)) != -1) text.append(buffer,0,count);
            return text.toString();
        }
    }

    // Bundle the same resources as WebView2, without requesting even a virtual network URL.
    private String document() throws IOException {
        String nonce = UUID.randomUUID().toString();
        String html = asset("index.html").replace("'self'", "'nonce-" + nonce + "'");
        for (String file : new String[]{"manage.css","computers.css","coordinator.css","suggestions.css","native.css"})
            html = html.replace("<link rel=\"stylesheet\" href=\"" + file + "\">",
                "<style nonce=\"" + nonce + "\">" + asset(file) + "</style>");
        for (String file : new String[]{"computers.js","views.js","coordinator.js","native.js"}) {
            String tag = "<script defer src=\"" + file + "\"></script>";
            html = html.replace(tag,"").replace("</body>",
                "<script nonce=\"" + nonce + "\">" + asset(file) + "</script></body>");
        }
        return html;
    }

    private void attach() {
        if (closed || activity.isFinishing()) return;
        try {
            web = new WebView(activity);
            web.setBackgroundColor(Color.rgb(22,23,30));
            web.setImportantForAutofill(View.IMPORTANT_FOR_AUTOFILL_NO_EXCLUDE_DESCENDANTS);
            WebSettings settings = web.getSettings();
            settings.setAllowFileAccess(false);
            settings.setAllowContentAccess(false);
            settings.setBlockNetworkLoads(true);
            settings.setJavaScriptEnabled(true);
            settings.setTextZoom(100);
            web.setWebViewClient(new WebViewClient() {
                @Override public boolean shouldOverrideUrlLoading(WebView view, WebResourceRequest request) {
                    return true;
                }
                @Override public void onReceivedError(WebView view, WebResourceRequest request, WebResourceError error) {
                    if (request.isForMainFrame()) actions.offer("{\"action\":\"failed\",\"value\":\""+error.getErrorCode()+"\"}");
                }
            });
            web.addJavascriptInterface(new Bridge(), "BeamPanel");
            web.setOnKeyListener((view,key,event) -> back.key(event));
            web.setFocusableInTouchMode(true);
            if (android.os.Build.VERSION.SDK_INT >= 30) web.setOnApplyWindowInsetsListener((v,insets) -> {
                android.graphics.Insets safe = insets.getInsets(android.view.WindowInsets.Type.systemBars()
                    | android.view.WindowInsets.Type.displayCutout() | android.view.WindowInsets.Type.ime());
                v.setPadding(safe.left,safe.top,safe.right,safe.bottom);
                return insets;
            });
            activity.addContentView(web, new ViewGroup.LayoutParams(-1,-1));
            web.requestFocus();
            web.requestApplyInsets();
            web.loadDataWithBaseURL("https://beam.invalid/",document(),"text/html","UTF-8",null);
        } catch (RuntimeException | IOException e) {
            actions.offer("{\"action\":\"failed\",\"value\":\""+e.getClass().getSimpleName()+"\"}");
        }
    }

    private final class Bridge {
        @JavascriptInterface public void setBackEnabled(boolean enabled) {
            activity.runOnUiThread(() -> {
                if (!closed) back.set(enabled ? HomePanel.this::navigateBack : null);
            });
        }

        @JavascriptInterface public void post(String message) {
            if (!closed && message != null && message.length() <= 1024) actions.offer(message);
        }
    }

    private void navigateBack() {
        if (!closed && web != null) web.evaluateJavascript("navigateBack()",null);
    }

    public String poll() { return actions.poll(); }

    public void update(String json) {
        activity.runOnUiThread(() -> {
            if (!closed && web != null) web.evaluateJavascript("receive(" + json + ")",null);
        });
    }

    public void close() {
        closed = true;
        activity.runOnUiThread(() -> {
            back.set(null);
            if (web == null) return;
            web.removeJavascriptInterface("BeamPanel");
            if (web.getParent() instanceof ViewGroup) ((ViewGroup)web.getParent()).removeView(web);
            web.destroy();
            web = null;
        });
    }
}
