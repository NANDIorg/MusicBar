package org.nandiorg.musicbar;

import java.io.ByteArrayInputStream;
import java.io.ByteArrayOutputStream;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.URI;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Paths;

/** Plain JVM checks. No device, network or signing key needed. */
public final class SessionTest {
    private static int count;
    private static void check(boolean condition, String rule) {
        if (!condition) throw new AssertionError(rule);
        ++count;
    }

    static final class MockConnection extends HttpURLConnection {
        final ByteArrayOutputStream sent = new ByteArrayOutputStream();
        final String result;
        String type = "text/plain; charset=utf-8";
        boolean closed;

        MockConnection(int status, String result) throws Exception {
            super(URI.create("http://127.0.0.1:49153/pages").toURL());
            responseCode = status;
            this.result = result;
        }
        @Override public void connect() {}
        @Override public void disconnect() { closed = true; }
        @Override public boolean usingProxy() { return false; }
        @Override public OutputStream getOutputStream() { return sent; }
        @Override public int getResponseCode() { return responseCode; }
        @Override public String getContentType() { return type; }
        @Override public InputStream getInputStream() {
            return new ByteArrayInputStream(result.getBytes(StandardCharsets.UTF_8));
        }
        int bodyLength() { return fixedContentLength; }
    }

    private static void pageTransport(Session session) throws Exception {
        String json = "{\"version\":1,\"revision\":0,\"pages\":[{\"name\":\"Часы\",\"widgets\":[\"clock\"]}]}";
        check(PagePublisher.publish(Session.OFFLINE, json) == 0, "offline saving needs no server");
        check(PagePublisher.publish(session, "") == -2, "empty payload");
        check(PagePublisher.publish(session, "я".repeat(8193)) == -2, "UTF-8 byte limit");
        check(!session.allows(session.base + "pages", "POST", session.key, "0"), "publish only via native bridge");
        byte[] body = json.getBytes(StandardCharsets.UTF_8);
        MockConnection request = new MockConnection(200, "28");
        check(PagePublisher.post(request, session.key, body) == 28, "new page revision");
        check(request.closed && !request.getInstanceFollowRedirects() && !request.getUseCaches(), "restricted connection");
        check(request.getConnectTimeout() + request.getReadTimeout() <= 1000, "save timeout");
        check(request.getRequestMethod().equals("POST") && session.key.equals(request.getRequestProperty("X-Dock-Key"))
            && "application/json".equals(request.getRequestProperty("Content-Type")), "JSON POST headers");
        check(request.bodyLength() == body.length && body.length > json.length()
            && java.util.Arrays.equals(request.sent.toByteArray(), body), "exact UTF-8 content length");
        for (int code : new int[]{302, 400, 403, 409, 500}) {
            int expected = code == 400 ? -2 : code == 409 ? -1 : 0;
            check(PagePublisher.post(new MockConnection(code, "1"), session.key, body) == expected, "response " + code);
        }
        for (String invalid : new String[]{"", "0", "01", "-1", "1.5", "1a", "2147483648"}) {
            check(PagePublisher.post(new MockConnection(200, invalid), session.key, body) == 0, "invalid response");
        }
        MockConnection wrongType = new MockConnection(200, "2");
        wrongType.type = "text/html";
        check(PagePublisher.post(wrongType, session.key, body) == 0, "unknown response format");
    }

    public static void main(String[] args) throws Exception {
        String key = "1234567890abcdefABCDEF121234567890abcdefABCDEF12";
        String base = "http://127.0.0.1:49153/";
        String link = base + "#" + key;
        Session session = Session.parse(link);
        check(session != null && session.base.equals(base) && session.key.equals(key), "handoff");
        check(Session.parse(link.replace("49153", "65535")) != null, "last TCP port");
        for (String invalid : new String[] {
            null, "", base, link + "\n", link + "a", link + "';", link.substring(0, link.length()-1),
            link.replace("http:", "https:"), link.replace("127.0.0.1", "localhost"),
            link.replace("127.0.0.1", "127.0.0.1@outside.invalid"),
            link.replace("127.0.0.1", "0.0.0.0"), link.replace("49153", "0"),
            link.replace("49153", "01"), link.replace("49153", "65536"),
            link.replace("/#", "/state#"), link.replace("/#", "/?q=#"),
            link.replace("/#", "/%23"), link.replace("ABCDEF", "ABCDEG")
        }) check(Session.parse(invalid) == null, "invalid handoff");
        for (String path : new String[] {"state", "cover"}) {
            check(session.allows(base + path, "GET", key, null), "read " + path);
            check(!session.allows(base + path, "POST", key, null), "wrong read method");
        }
        for (String action : new String[] {"toggle","previous","next","like","unlike","reconnect-like","level/0","level/100"}) {
            check(session.allows(base + "cmd/" + action, "POST", key, "12"), "command " + action);
        }
        check(session.allows(base + "layout/2047", "POST", key, null), "desktop layout");
        check(!session.allows(base + "cmd/next", "POST", key, null), "missing track");
        check(!session.allows(base + "cmd/next", "POST", key, "42\r\n"), "invalid track");
        check(!session.allows(base + "cmd/level/101", "POST", key, "1"), "invalid level");
        check(!session.allows(base + "state", "GET", null, null), "missing key");
        check(!session.allows(base + "state", "GET", "wrong key", null), "wrong key");
        for (String url : new String[] {base, base + "state?user=1", base + "state#123", base + "cover/..",
                base + "cmd/next", base.replace("49153", "49154") + "state", "file:///index.html",
                "https://outside.invalid/state", "content://state", base + "other"}) {
            check(!session.allows(url, "GET", key, "1"), "unknown resource");
        }
        check(!Session.OFFLINE.allows(Session.OFFLINE.base + "state", "GET", "", null), "offline");
        pageTransport(session);
        String page = new String(Files.readAllBytes(Paths.get(args[0])), StandardCharsets.UTF_8);
        String online = session.document(page, "aNonce");
        String offline = Session.OFFLINE.document(page, "bNonce");
        check(online.contains("window.MUSICBAR_KEY='" + key + "';") && online.contains("connect-src " + base), "bootstrap");
        check(online.contains("script-src 'nonce-aNonce'") && !online.contains("<script>"), "only trusted scripts");
        check(offline.contains("window.MUSICBAR_KEY='';") && offline.contains("connect-src 'none'"), "offline bootstrap");
        System.out.println("Passed " + count + " Android checks.");
    }
}
