package org.nandiorg.musicbar;

import android.webkit.WebResourceRequest;
import android.webkit.WebResourceResponse;
import android.webkit.WebView;
import android.webkit.WebViewClient;

import java.io.ByteArrayInputStream;
import java.io.FilterInputStream;
import java.io.IOException;
import java.io.InputStream;
import java.net.HttpURLConnection;
import java.net.Proxy;
import java.net.URI;
import java.nio.charset.StandardCharsets;
import java.util.Collections;
import java.util.Map;

/** All requests from the bundled UI are either fulfilled here or blocked. */
final class UsbClient extends WebViewClient {
    private final Session session;
    private final byte[] document;
    UsbClient(Session session, String html) {
        this.session = session;
        this.document = html.getBytes(StandardCharsets.UTF_8);
    }

    @Override public boolean shouldOverrideUrlLoading(WebView view, WebResourceRequest request) {
        return true;
    }

    private static String header(WebResourceRequest request, String name) {
        for (Map.Entry<String, String> entry : request.getRequestHeaders().entrySet()) {
            if (name.equalsIgnoreCase(entry.getKey())) return entry.getValue();
        }
        return null;
    }

    @Override public WebResourceResponse shouldInterceptRequest(WebView view, WebResourceRequest request) {
        String url = request.getUrl().toString();
        String method = request.getMethod();
        // Serve the embedded page directly. Some WebViews also intercept
        // loadDataWithBaseURL's synthetic data: request as a main navigation.
        if (request.isForMainFrame() && !request.isRedirect() && "GET".equals(method)
                && url.equals(session.base + "panel")) {
            return new WebResourceResponse("text/html", "UTF-8", 200, "OK",
                Collections.singletonMap("Cache-Control", "no-store"), new ByteArrayInputStream(document));
        }
        String track = header(request, "X-Dock-Track");
        if (request.isForMainFrame() || request.isRedirect()
                || !session.allows(url, method, header(request, "X-Dock-Key"), track)) {
            return empty(403);
        }
        // WebView checks only the first URL of a redirect chain. Handle the tiny
        // loopback API ourselves so a redirect can never receive a session key.
        HttpURLConnection conn = null;
        try {
            conn = (HttpURLConnection) URI.create(url).toURL().openConnection(Proxy.NO_PROXY);
            conn.setInstanceFollowRedirects(false);
            conn.setUseCaches(false);
            conn.setConnectTimeout(1800);
            conn.setReadTimeout(4500);
            conn.setRequestMethod(method);
            conn.setRequestProperty("X-Dock-Key", session.key);
            if ("POST".equals(method)) {
                if (url.startsWith(session.base + "cmd/")) conn.setRequestProperty("X-Dock-Track", track);
                conn.setDoOutput(true);
                conn.setFixedLengthStreamingMode(0);
                conn.getOutputStream().close();
            }
            int status = conn.getResponseCode();
            if (status != 200) return empty(status == 204 || (status >= 400 && status <= 599) ? status : 502);
            String mime = conn.getContentType();
            if (mime == null) return empty(502);
            mime = mime.split(";", 2)[0].trim();
            boolean state = url.equals(session.base + "state");
            if (!(state ? mime.equals("application/json") : mime.matches("image/(jpeg|webp|png)"))) return empty(502);
            final HttpURLConnection owner = conn;
            InputStream body = new FilterInputStream(owner.getInputStream()) {
                @Override public void close() throws IOException {
                    try { super.close(); } finally { owner.disconnect(); }
                }
            };
            WebResourceResponse result = new WebResourceResponse(mime, state ? "UTF-8" : null, 200, "OK",
                Collections.singletonMap("Cache-Control", "no-store"), body);
            conn = null; // WebView owns body and closes it when finished.
            return result;
        } catch (IOException | RuntimeException e) {
            return empty(503);
        } finally {
            if (conn != null) conn.disconnect();
        }
    }

    private static WebResourceResponse empty(int code) {
        return new WebResourceResponse("text/plain", "UTF-8", code, code == 204 ? "No Content" : "Unavailable",
            Collections.singletonMap("Cache-Control", "no-store"), new ByteArrayInputStream(new byte[0]));
    }
}
