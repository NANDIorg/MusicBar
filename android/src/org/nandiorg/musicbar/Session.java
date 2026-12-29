package org.nandiorg.musicbar;

import java.util.regex.Matcher;
import java.util.regex.Pattern;

/** An explicit handoff selects the USB port, never the document to display. */
final class Session {
    private static final Pattern HANDOFF = Pattern.compile(
        "http://127\\.0\\.0\\.1:([1-9][0-9]{0,4})/#([0-9a-fA-F]{48})");
    private static final Pattern COMMAND = Pattern.compile(
        "cmd/(?:toggle|previous|next|like|unlike|reconnect-like|level/(?:[0-9]{1,2}|100))");
    static final Session OFFLINE = new Session("8080", "");

    final String base;
    final String key;

    private Session(String port, String key) {
        this.base = "http://127.0.0.1:" + port + "/";
        this.key = key;
    }

    static Session parse(String data) {
        if (data == null || data.length() > 80) return null;
        Matcher m = HANDOFF.matcher(data);
        if (!m.matches() || Integer.parseInt(m.group(1)) > 65535) return null;
        return new Session(m.group(1), m.group(2));
    }

    boolean allows(String url, String method, String token, String track) {
        if (key.isEmpty() || !key.equals(token) || !url.startsWith(base)) return false;
        String path = url.substring(base.length());
        if ("GET".equals(method)) return path.equals("state") || path.equals("cover");
        if (!"POST".equals(method)) return false;
        if (path.matches("layout/[1-9][0-9]{0,3}")) return true;
        return COMMAND.matcher(path).matches() && track != null && track.matches("-?[0-9]{1,10}");
    }

    String document(String source, String nonce) {
        int head = source.indexOf("<head>");
        if (head < 0 || !source.contains("<script>")) throw new IllegalStateException("Incomplete dashboard");
        int pos = head + "<head>".length();
        String policy = "default-src 'none'; script-src 'nonce-" + nonce + "'; style-src 'unsafe-inline'; "
            + "img-src blob: data:; connect-src " + (key.isEmpty() ? "'none'" : base)
            + "; base-uri 'none'; form-action 'none'; frame-src 'none'; worker-src 'none'";
        String script = "<script nonce=\"" + nonce + "\">";
        // The only data from the intent interpolated here are a numeric port and 48 hex digits.
        return source.substring(0, pos)
            + "<meta http-equiv=\"Content-Security-Policy\" content=\"" + policy + "\">"
            + "<meta name=\"referrer\" content=\"no-referrer\">"
            + script + "window.MUSICBAR_KEY='" + key + "';</script>"
            + source.substring(pos).replace("<script>", script);
    }
}
