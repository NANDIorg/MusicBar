package org.nandiorg.musicbar;

import android.util.JsonReader;
import android.util.JsonToken;

import java.io.IOException;
import java.io.StringReader;
import java.util.Arrays;
import java.util.HashSet;
import java.util.Set;

/** Validate the wire format independently of the phone's richer local preferences. */
final class PageJson {
    private static final Set<String> WIDGETS = new HashSet<>(Arrays.asList(
        "player", "cpu", "gpu", "memory", "clock", "track", "controls", "volume", "temp", "cover"));

    static boolean valid(String json) {
        try (JsonReader in = new JsonReader(new StringReader(json))) {
            Set<String> fields = new HashSet<>(Arrays.asList("version", "revision", "pages"));
            in.beginObject();
            while (in.hasNext()) {
                String field = in.nextName();
                if (!fields.remove(field)) return false;
                if (field.equals("pages")) {
                    int count = 0;
                    in.beginArray();
                    while (in.hasNext()) if (++count > 12 || !page(in)) return false;
                    in.endArray();
                    if (count == 0) return false;
                } else {
                    if (in.peek() != JsonToken.NUMBER) return false;
                    String digits = in.nextString();
                    if (!digits.matches("0|[1-9][0-9]{0,9}")) return false;
                    int number = Integer.parseInt(digits);
                    if (field.equals("version") && number != 1) return false;
                }
            }
            in.endObject();
            return fields.isEmpty() && in.peek() == JsonToken.END_DOCUMENT;
        } catch (IOException | RuntimeException e) {
            return false;
        }
    }

    private static boolean page(JsonReader in) throws IOException {
        boolean named = false;
        Set<String> widgets = new HashSet<>();
        in.beginObject();
        while (in.hasNext()) {
            String field = in.nextName();
            if (field.equals("name") && !named && in.peek() == JsonToken.STRING) {
                String name = in.nextString();
                if (name.length() > 24 || name.trim().isEmpty()) return false;
                for (int i = 0; i < name.length(); i++) {
                    if (Character.isISOControl(name.charAt(i))) return false;
                }
                named = true;
            } else if (field.equals("widgets") && widgets.isEmpty()) {
                in.beginArray();
                while (in.hasNext()) {
                    if (in.peek() != JsonToken.STRING) return false;
                    String id = in.nextString();
                    if (!WIDGETS.contains(id) || !widgets.add(id)) return false;
                }
                in.endArray();
                if (widgets.isEmpty()) return false;
            } else return false;
        }
        in.endObject();
        return named && !widgets.isEmpty();
    }
}
