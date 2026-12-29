package org.nandiorg.musicbar;

import java.net.Proxy;
import java.net.URL;
import java.net.URLConnection;
import java.net.URLStreamHandler;

/** Run with the Android SDK JsonReader sources on the class path, without an emulator. */
public final class PageJsonTest {
    private static int checks;
    private static volatile int opened;
    private static volatile SessionTest.MockConnection connection;

    private static void check(boolean ok, String label) {
        if (!ok) throw new AssertionError(label);
        ++checks;
    }

    public static void main(String[] args) throws Exception {
        String basic = "{\"name\":\"Часы\",\"widgets\":[\"clock\"]}";
        String head = "{\"version\":1,\"revision\":0,\"pages\":[";
        String doc = head + basic + "]}";
        Session session = Session.parse("http://127.0.0.1:49153/#" + "abcd".repeat(12));
        URL.setURLStreamHandlerFactory(protocol -> !"http".equals(protocol) ? null : new URLStreamHandler() {
            @Override protected URLConnection openConnection(URL url) { throw new AssertionError("proxy"); }
            @Override protected URLConnection openConnection(URL url, Proxy proxy) {
                if (proxy != Proxy.NO_PROXY || !url.toString().equals(session.base + "pages"))
                    throw new AssertionError("Unexpected destination");
                ++opened;
                return connection;
            }
        });
        for (String invalid : new String[] {
            "null", "[]", "{}", doc + "{}", doc + " rubbish", doc.substring(0, doc.length()-1),
            doc.replace("\"version\":1,", ""), doc.replace("\"version\":1", "\"version\":2"),
            doc.replace("\"revision\":0,", ""), doc.replace(":0,", ":-1,"), doc.replace(":0,", ":\"0\","),
            doc.replace(":0,", ":0.5,"), doc.replace(":0,", ":2147483648,"), doc.replace(":0,", ":0,\"active\":0,"),
            doc.replace(":0,", ":0,\"revision\":0,"), doc.replace(":0,", ":0,\"extra\":false,"),
            head + "]}", head + "null]}", head + "[],{}]}", head + (basic + ",").repeat(12) + basic + "]}",
            doc.replace("\"Часы\"", "true"), doc.replace("Часы", "  "), doc.replace("Часы", "a".repeat(25)),
            doc.replace("Часы", "A\\nB"), doc.replace(basic, "{\"widgets\":[\"clock\"]}"),
            doc.replace(basic, "{\"name\":\"A\"}"), doc.replace("\"widgets\"", "\"active\":1,\"widgets\""),
            doc.replace("[\"clock\"]", "[]"), doc.replace("[\"clock\"]", "[false]"),
            doc.replace("[\"clock\"]", "\"clock\""), doc.replace("clock", "other"),
            doc.replace("[\"clock\"]", "[\"clock\",\"clock\"]"),
            doc + " ".repeat(16384)
        }) {
            check(PagePublisher.publish(session, invalid) == -2, "invalid payload " + checks);
        }
        check(opened == 0, "invalid layouts never sent");
        connection = new SessionTest.MockConnection(200, "7");
        check(PagePublisher.publish(session, doc) == 7 && opened == 1, "fixed pages route");
        check(session.key.equals(connection.getRequestProperty("X-Dock-Key")), "credential from session");
        check(PageJson.valid(head + (basic + ",").repeat(11) + basic + "]}"), "twelve pages, repeated names");
        check(PageJson.valid(doc.replace("Часы", "x".repeat(24))), "24 code units");
        check(PageJson.valid(doc.replace(":0,", ":2147483647,")), "valid revision");
        check(PageJson.valid("{\"pages\":[{\"widgets\":[\"clock\",\"cpu\"],\"name\":\"A\"}],\"revision\":9,\"version\":1}"),
            "field order independent");
        check(PageJson.valid(doc.replace("clock", "clock\",\"player\",\"cpu\",\"gpu\",\"memory\",\"track\",\"controls\",\"volume\",\"temp\",\"cover")),
            "all supported widget IDs");
        int size = doc.getBytes(java.nio.charset.StandardCharsets.UTF_8).length;
        check(PageJson.valid(doc + " ".repeat(16384 - size)), "payload boundary");
        System.out.println("Passed " + checks + " Android layout publication checks.");
    }
}
