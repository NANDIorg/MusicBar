package org.nandiorg.musicbar;

import android.annotation.SuppressLint;
import android.app.Activity;
import android.content.Intent;
import android.content.SharedPreferences;
import android.graphics.Color;
import android.os.Build;
import android.os.Bundle;
import android.util.Base64;
import android.view.View;
import android.view.ViewGroup;
import android.view.WindowInsets;
import android.view.WindowInsetsController;
import android.webkit.CookieManager;
import android.webkit.JavascriptInterface;
import android.webkit.WebSettings;
import android.webkit.WebView;
import android.window.OnBackInvokedDispatcher;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.nio.charset.StandardCharsets;
import java.security.SecureRandom;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;
import org.json.JSONTokener;

public final class MainActivity extends Activity {
    private SharedPreferences prefs;
    private WebView panel;
    private String source;
    private Session current;

    @Override protected void onCreate(Bundle saved) {
        super.onCreate(saved);
        prefs = getSharedPreferences("musicbar", MODE_PRIVATE);
        source = readAsset();
        if (Build.VERSION.SDK_INT >= 33) {
            getOnBackInvokedDispatcher().registerOnBackInvokedCallback(
                OnBackInvokedDispatcher.PRIORITY_DEFAULT, this::back);
        }
        open(getIntent());
    }

    @Override protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        open(intent);
    }

    private void open(Intent intent) {
        String raw = intent.getDataString();
        Session next;
        if (raw == null || (intent.getFlags() & Intent.FLAG_ACTIVITY_LAUNCHED_FROM_HISTORY) != 0) {
            next = Session.parse(prefs.getString("session", ""));
            if (next == null) next = Session.OFFLINE;
        } else {
            next = Session.parse(raw);
            if (next == null) {
                if (panel == null) finish();
                return;
            }
            prefs.edit().putString("session", raw).apply();
        }
        setIntent(new Intent(this, MainActivity.class));
        if (current != null && current.base.equals(next.base) && current.key.equals(next.key)) return;
        releasePanel();
        current = next;
        byte[] nonce = new byte[18];
        new SecureRandom().nextBytes(nonce);
        String html = next.document(source, Base64.encodeToString(nonce, Base64.NO_WRAP));
        panel = createPanel(next, html);
        setContentView(panel);
        panel.loadUrl(next.base + "panel");
    }

    private String readAsset() {
        try (InputStream in = getAssets().open("index.html")) {
            byte[] buf = new byte[8192];
            ByteArrayOutputStream out = new ByteArrayOutputStream();
            int n;
            while ((n = in.read(buf)) != -1) out.write(buf, 0, n);
            return new String(out.toByteArray(), StandardCharsets.UTF_8);
        } catch (IOException e) {
            throw new IllegalStateException("MusicBar dashboard missing from APK", e);
        }
    }

    @SuppressLint("SetJavaScriptEnabled")
    @SuppressWarnings("deprecation")
    private WebView createPanel(Session session, String html) {
        WebView.setWebContentsDebuggingEnabled(false);
        WebView view = new WebView(this);
        view.setBackgroundColor(Color.rgb(16, 17, 22));
        view.setSaveEnabled(false);
        view.setSaveFromParentEnabled(false);
        view.setImportantForAutofill(View.IMPORTANT_FOR_AUTOFILL_NO_EXCLUDE_DESCENDANTS);
        view.setOverScrollMode(View.OVER_SCROLL_NEVER);
        view.setHorizontalScrollBarEnabled(false);
        view.setVerticalScrollBarEnabled(false);
        view.setKeepScreenOn(true);
        view.setOnLongClickListener(v -> true);
        view.setDownloadListener((url, agent, disposition, mime, size) -> {});
        CookieManager.getInstance().setAcceptCookie(false);
        WebSettings settings = view.getSettings();
        settings.setAllowFileAccess(false);
        settings.setAllowContentAccess(false);
        settings.setAllowFileAccessFromFileURLs(false);
        settings.setAllowUniversalAccessFromFileURLs(false);
        settings.setCacheMode(WebSettings.LOAD_NO_CACHE);
        settings.setMixedContentMode(WebSettings.MIXED_CONTENT_NEVER_ALLOW);
        settings.setJavaScriptCanOpenWindowsAutomatically(false);
        settings.setSupportMultipleWindows(false);
        settings.setSupportZoom(false);
        settings.setTextZoom(100);
        settings.setJavaScriptEnabled(true);
        view.setWebViewClient(new UsbClient(session, html));
        view.addJavascriptInterface(new Layout(prefs, session), "MusicBarApp");
        return view;
    }

    /** A particular panel may only publish layout data to its own desktop session. */
    public static final class Layout {
        private final SharedPreferences prefs;
        private final Session session;
        Layout(SharedPreferences prefs, Session session) {
            this.prefs = prefs;
            this.session = session;
        }
        @JavascriptInterface public String getLayout() { return prefs.getString("layout", ""); }
        @JavascriptInterface public int publishLayout(String json) {
            return PagePublisher.publish(session, json);
        }
        @JavascriptInterface public boolean saveLayout(String json) {
            if (json == null || json.length() > 65536) return false;
            try {
                JSONTokener parser = new JSONTokener(json);
                Object value = parser.nextValue();
                if (!(value instanceof JSONObject || value instanceof JSONArray) || parser.nextClean() != 0) return false;
                prefs.edit().putString("layout", json).apply();
                return true;
            } catch (JSONException e) {
                return false;
            }
        }
    }

    @Override public void onWindowFocusChanged(boolean focused) {
        super.onWindowFocusChanged(focused);
        if (focused) immersive();
    }

    @SuppressWarnings("deprecation")
    private void immersive() {
        if (Build.VERSION.SDK_INT >= 30) {
            getWindow().setDecorFitsSystemWindows(false);
            WindowInsetsController c = getWindow().getInsetsController();
            if (c != null) {
                c.setSystemBarsBehavior(WindowInsetsController.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE);
                c.hide(WindowInsets.Type.systemBars());
            }
        } else {
            getWindow().getDecorView().setSystemUiVisibility(
                View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY | View.SYSTEM_UI_FLAG_FULLSCREEN
                | View.SYSTEM_UI_FLAG_HIDE_NAVIGATION | View.SYSTEM_UI_FLAG_LAYOUT_STABLE
                | View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN | View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION);
        }
    }

    @Override protected void onResume() {
        super.onResume();
        if (panel != null) {
            panel.setKeepScreenOn(true);
            panel.onResume();
            immersive();
        }
    }

    @Override protected void onPause() {
        if (panel != null) {
            panel.setKeepScreenOn(false);
            panel.onPause();
        }
        super.onPause();
    }

    @Override @SuppressWarnings("deprecation") public void onBackPressed() { back(); }
    private void back() {
        WebView active = panel;
        if (active == null) return;
        active.evaluateJavascript("typeof window.dismissEditor==='function' && window.dismissEditor()", result -> {
            if (active == panel && !"true".equals(result)) moveTaskToBack(true);
        });
    }

    private void releasePanel() {
        if (panel == null) return;
        if (panel.getParent() instanceof ViewGroup) ((ViewGroup) panel.getParent()).removeView(panel);
        panel.stopLoading();
        panel.removeJavascriptInterface("MusicBarApp");
        panel.destroy();
        panel = null;
    }

    @Override protected void onDestroy() {
        releasePanel();
        super.onDestroy();
    }
}
