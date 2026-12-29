package org.nandiorg.musicbar;

import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.Proxy;
import java.net.URI;
import java.nio.charset.StandardCharsets;
import java.util.concurrent.ExecutionException;
import java.util.concurrent.FutureTask;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.TimeoutException;

/** One synchronous bridge call per explicit save. The caller can still save locally offline. */
final class PagePublisher {
    private static final int MAX_BYTES = 16384;

    static int publish(Session session, String json) {
        if (session.key.isEmpty()) return 0;
        if (json == null || json.isEmpty() || json.length() > MAX_BYTES) return -2;
        byte[] body = json.getBytes(StandardCharsets.UTF_8);
        if (body.length > MAX_BYTES || !PageJson.valid(json)) return -2;

        // A trickling response can outlive a per-read timeout. Bound the total
        // wait on the JavaScript bridge as well, without blocking the UI thread.
        FutureTask<Integer> result = new FutureTask<>(() -> {
            HttpURLConnection conn = (HttpURLConnection) URI.create(session.base + "pages")
                .toURL().openConnection(Proxy.NO_PROXY);
            return post(conn, session.key, body);
        });
        Thread worker = new Thread(result, "MusicBar-Pages");
        worker.setDaemon(true);
        worker.start();
        try {
            return result.get(1000, TimeUnit.MILLISECONDS);
        } catch (InterruptedException interrupted) {
            Thread.currentThread().interrupt();
            return 0;
        } catch (ExecutionException | TimeoutException e) {
            return 0;
        } finally {
            result.cancel(true);
        }
    }

    static int post(HttpURLConnection conn, String key, byte[] body) {
        try {
            conn.setInstanceFollowRedirects(false);
            conn.setUseCaches(false);
            conn.setConnectTimeout(300);
            conn.setReadTimeout(650);
            conn.setRequestMethod("POST");
            conn.setRequestProperty("X-Dock-Key", key);
            conn.setRequestProperty("Content-Type", "application/json");
            conn.setDoOutput(true);
            conn.setFixedLengthStreamingMode(body.length);
            try (OutputStream out = conn.getOutputStream()) {
                if (Thread.currentThread().isInterrupted()) return 0;
                out.write(body);
            }
            int status = conn.getResponseCode();
            if (status == 409) return -1;
            if (status == 400) return -2;
            if (status != 200) return 0;
            String type = conn.getContentType();
            if (type == null || !"text/plain".equalsIgnoreCase(type.split(";", 2)[0].trim())) return 0;
            try (InputStream input = conn.getInputStream()) {
                long revision = 0;
                for (int c; (c = input.read()) != -1;) {
                    if (c < '0' || c > '9' || (revision == 0 && c == '0')) return 0;
                    revision = revision * 10 + c - '0';
                    if (revision > Integer.MAX_VALUE) return 0;
                }
                return (int) revision;
            }
        } catch (IOException | RuntimeException e) {
            return 0;
        } finally {
            conn.disconnect();
        }
    }
}
