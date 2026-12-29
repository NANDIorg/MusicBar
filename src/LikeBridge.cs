using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Accessibility;

namespace MusicBar
{
    // The Windows media session has no "like" operation. Use only the named
    // toggle in the desktop player's accessible control group. No key injection.
    internal sealed class LikeBridge
    {
        private readonly object gate = new object();
        private IntPtr window;
        private uint owner;
        private IAccessible panel;
        private int lastSearch;
        private bool searched;
        private IntPtr minimized;
        private uint minimizedOwner;
        private volatile bool canReconnect;
        internal bool CanReconnect { get { return canReconnect; } }

        [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"),
            InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IServiceProvider
        {
            [PreserveSig] int QueryService(ref Guid service, ref Guid iid, out IntPtr value);
        }

        [DllImport("oleacc.dll")]
        private static extern int AccessibleObjectFromWindow(IntPtr wnd, int id, ref Guid iid,
            [MarshalAs(UnmanagedType.Interface)] out IAccessible root);
        [DllImport("oleacc.dll")]
        private static extern int AccessibleChildren(IAccessible parent, int first, int count,
            [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex=2)] object[] items, out int fetched);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr wnd, out uint pid);
        [DllImport("user32.dll", CharSet=CharSet.Unicode)]
        private static extern int GetClassName(IntPtr wnd, StringBuilder cls, int size);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindow proc, IntPtr param);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        private delegate bool EnumWindow(IntPtr wnd, IntPtr param);

        private static string Name(IAccessible a)
        {
            return (a.get_accName(0) ?? "").Replace('\u00A0', ' ').Trim();
        }

        private static int Role(IAccessible a) { return Convert.ToInt32(a.get_accRole(0)); }

        // Request the Chromium accessibility interface. The first call can
        // precede the document becoming available. A later poll will retry.
        private static IAccessible Root(IntPtr hwnd)
        {
            var service = typeof(IAccessible).GUID;
            IAccessible root;
            if (AccessibleObjectFromWindow(hwnd, -4, ref service, out root) != 0 || root == null) return null;
            var provider = root as IServiceProvider;
            if (provider != null)
            {
                var ia2 = new Guid("E89F726E-C4F4-4C19-BB19-B647D7FA8478");
                IntPtr value;
                if (provider.QueryService(ref service, ref ia2, out value) == 0 && value != IntPtr.Zero)
                    Marshal.Release(value);
            }
            root.get_accName(0);
            root.get_accState(0);
            return root;
        }

        private static List<IAccessible> Children(IAccessible parent)
        {
            var nodes = new List<IAccessible>();
            int count = parent.accChildCount;
            if (count < 1 || count > 100) return nodes;
            object[] items = new object[count];
            int fetched;
            if (AccessibleChildren(parent, 0, count, items, out fetched) < 0) return nodes;
            for (int i = 0; i < fetched; ++i)
            {
                var child = items[i] as IAccessible;
                if (child == null && items[i] is int)
                    child = parent.get_accChild(items[i]) as IAccessible;
                if (child != null) nodes.Add(child);
            }
            return nodes;
        }

        private static bool IsPlayer(IAccessible a)
        {
            return Role(a) == 16 && Name(a) == "Плеер";
        }

        // Search containers from the end of the document (where playback
        // controls live), skipping library rows, links and unrelated buttons.
        private static IAccessible FindPanel(IAccessible node, int depth, ref int remaining)
        {
            if (node == null || depth > 30 || --remaining < 0) return null;
            var children = Children(node);
            foreach (var child in children)
                if (IsPlayer(child)) return node;
            for (int i = children.Count - 1; i >= 0 && remaining > 0; --i)
            {
                var child = children[i];
                int role = Role(child);
                if (role == 30 || role == 33 || role == 34 || role == 40 || role == 41 || role == 43) continue;
                var found = FindPanel(child, depth + 1, ref remaining);
                if (found != null) return found;
            }
            return null;
        }

        private bool CurrentWindow()
        {
            uint id;
            return window != IntPtr.Zero && GetWindowThreadProcessId(window, out id) != 0 && id == owner;
        }

        private void Discover(MediaState expected)
        {
            if (searched && unchecked((uint)(Environment.TickCount - lastSearch)) < 850) return;
            searched = true;
            lastSearch = Environment.TickCount;
            canReconnect = false;
            minimized = IntPtr.Zero;
            int sleeping = 0;
            var candidates = new List<IntPtr>();
            EnumWindows(delegate(IntPtr h, IntPtr unused)
            {
                var cls = new StringBuilder(80);
                GetClassName(h, cls, cls.Capacity);
                uint pid;
                if (cls.ToString() == "Chrome_WidgetWin_1" && GetWindowThreadProcessId(h, out pid) != 0
                    && MusicMixer.IsMusic(pid)) candidates.Add(h);
                return true;
            }, IntPtr.Zero);
            foreach (var h in candidates)
            {
                try
                {
                    uint pid;
                    if (GetWindowThreadProcessId(h, out pid) == 0 || !MusicMixer.IsMusic(pid)) continue;
                    var root = Root(h);
                    int remaining = 360;
                    var found = FindPanel(root, 0, ref remaining);
                    if (found == null)
                    {
                        // Minimized Chromium can expose an empty document until
                        // first paint. Never restore any window just by polling.
                        if (root != null && IsWindowVisible(h) && IsIconic(h))
                        {
                            ++sleeping;
                            minimized = h;
                            minimizedOwner = pid;
                        }
                        continue;
                    }
                    if (Match(found, expected) == null) continue;
                    window = h;
                    owner = pid;
                    panel = found;
                    return;
                }
                catch (Exception) { /* Another window may have closed while enumerating. */ }
            }
            canReconnect = sleeping == 1;
        }

        private static bool SamePlayer(IntPtr h, uint pid)
        {
            uint actual;
            return h != IntPtr.Zero && GetWindowThreadProcessId(h, out actual) != 0 &&
                actual == pid && MusicMixer.IsMusic(pid) && IsWindowVisible(h);
        }

        // Called only by the explicit reconnect action, never by Read or TrySet.
        // Refresh the accessibility tree without clicking the heart or taking focus.
        internal bool? Reconnect(MediaState expected, Func<bool> stillCurrent)
        {
            lock (gate)
            {
                if (!canReconnect || !stillCurrent() || expected == null || !expected.Available ||
                    String.IsNullOrWhiteSpace(expected.Title) || String.IsNullOrWhiteSpace(expected.Artist)) return null;
                IntPtr h = minimized;
                uint pid = minimizedOwner;
                searched = false;
                var existing = Read(expected);
                if (existing.HasValue) return existing;
                if (!canReconnect || minimized != h || minimizedOwner != pid ||
                    !SamePlayer(h, pid) || !IsIconic(h) || !stillCurrent()) return null;
                LikeAction.RequestPlayer(h, pid);
                foreach (int delay in new[] { 105, 235, 410 })
                {
                    Thread.Sleep(delay);
                    if (!stillCurrent() || !SamePlayer(h, pid)) return null;
                    searched = false;
                    var result = Read(expected);
                    if (result.HasValue) return result;
                }
                return null;
            }
        }

        private static string Key(string value)
        {
            return Regex.Replace((value ?? "").Normalize().Trim(), @"\s+", " ").ToLowerInvariant();
        }

        private sealed class Controls
        {
            internal IAccessible Heart;
            internal int Likes, Previous, Next;
            internal readonly List<string> Titles = new List<string>();
            internal readonly List<string> Artists = new List<string>();
        }

        // Collect only controls in the player. Artist links are siblings of
        // the player in this client, whereas the title link is inside it.
        private static void Collect(IAccessible node, bool inPlayer, Controls controls, int depth, ref int limit)
        {
            if (depth > 14 || --limit < 0) throw new InvalidOperationException();
            int role = Role(node);
            if (role == 43)
            {
                if (!inPlayer) return;
                string name = Name(node);
                if (name == "Нравится") { ++controls.Likes; controls.Heart = node; }
                if (name == "Предыдущая песня") ++controls.Previous;
                if (name == "Следующая песня") ++controls.Next;
                return;
            }
            if (role == 41 || role == 42)
            {
                var key = Key(Name(node));
                if (key.Length != 0)
                {
                    if (inPlayer) controls.Titles.Add(key);
                    else controls.Artists.Add(key);
                }
                return;
            }
            if (role == 40 || role == 33 || role == 34) return;
            foreach (var c in Children(node)) Collect(c, inPlayer, controls, depth+1, ref limit);
        }

        internal static bool ArtistMatches(List<string> names, string expected)
        {
            string artist = Key(expected);
            if (artist.Length == 0) return false;
            if (names.Contains(artist)) return true;
            // Multiple artist names are separate accessible labels. Compare
            // complete labels, never an arbitrary substring (e.g. "A" in "AB").
            var parts = Regex.Split(artist, @"\s*[,;]\s*|\s+(?:&|feat\.?|ft\.?)\s+");
            if (parts.Length < 2) return false;
            foreach (string part in parts)
                if (part.Length == 0 || !names.Contains(part)) return false;
            return true;
        }

        // The Windows session can omit a parenthesized credit that the
        // desktop player appends to the title. Do not equate different
        // editions, remixes or arbitrary title prefixes.
        internal static bool TitleMatches(string label, string expected)
        {
            string title = Key(expected);
            if (title.Length == 0) return false;
            if (label == title) return true;
            if (!label.StartsWith(title + " (", StringComparison.Ordinal)) return false;
            return Regex.IsMatch(label.Substring(title.Length),
                @"\A \((?:feat\.?|ft\.?|featuring|prod\.? by) [^()]+\)\z");
        }

        // Ask the accessibility provider to refresh its hit-test data, even
        // when Chromium has not painted a background window recently. Never
        // use the coordinates or the result of this query to dispatch a click.
        private static void RequestUpdate(IAccessible container, IAccessible heart)
        {
            try
            {
                int x, y, w, h;
                heart.accLocation(out x, out y, out w, out h, 0);
                if (w > 0 && h > 0) container.accHitTest(x + w/2, y + h/2);
            }
            catch (Exception) { /* The tree may be updating. */ }
        }

        private static IAccessible Match(IAccessible container, MediaState expected)
        {
            var c = new Controls();
            int groups = 0, limit = 160;
            foreach (var child in Children(container))
            {
                bool player = IsPlayer(child);
                if (player) ++groups;
                Collect(child, player, c, 0, ref limit);
            }
            if (groups != 1 || c.Likes != 1 || c.Previous != 1 || c.Next != 1) return null;
            RequestUpdate(container, c.Heart);
            // The compact player puts artist text immediately before the title,
            // with a trailing dash, instead of exposing separate artist links.
            int title = c.Titles.FindIndex(t => TitleMatches(t, expected.Title));
            if (title < 0) return null;
            if (!ArtistMatches(c.Artists, expected.Artist))
            {
                if (title == 0) return null;
                string prefix = String.Join(" ", c.Titles.GetRange(0, title));
                if (!prefix.EndsWith(" —") && !prefix.EndsWith(" –")) return null;
                string names = Regex.Replace(prefix.Substring(0, prefix.Length-2).Trim(), @"\s*,\s*", ", ");
                if (names != Regex.Replace(Key(expected.Artist), @"\s*,\s*", ", ")) return null;
            }
            return c.Heart;
        }

        internal static bool? Decode(int flags)
        {
            // Unavailable, mixed, invisible, readonly. Offscreen is allowed for
            // a minimized window. FOCUSED (0x4) is unrelated to the like flag.
            if ((flags & (1 | 0x20 | 0x8000 | 0x40)) != 0) return null;
            return (flags & (8 | 16)) != 0;
        }

        private bool? Access(MediaState expected, bool? desired, Func<bool> stillCurrent)
        {
            if (expected == null || !expected.Available || String.IsNullOrWhiteSpace(expected.Title)
                || String.IsNullOrWhiteSpace(expected.Artist)) return null;
            lock (gate)
            {
                try
                {
                    if (!CurrentWindow()) panel = null;
                    if (panel == null) Discover(expected);
                    if (panel == null) return null;
                    IAccessible heart = Match(panel, expected);
                    if (heart == null) { panel = null; return null; }
                    var state = heart.get_accState(0);
                    if (state == null || !CurrentWindow() || Name(heart) != "Нравится") return null;
                    bool? value = Decode(Convert.ToInt32(state));
                    if (!value.HasValue || !desired.HasValue) return value;
                    // Set-only semantics. A concurrent change in Yandex Music
                    // must never be undone by a stale click or retry.
                    if (!MusicMixer.IsMusic(owner) || !stillCurrent()) return null;
                    if (value.Value != desired.Value)
                    {
                        bool invoked = LikeAction.Apply(window, owner, delegate {
                            if (!CurrentWindow() || !stillCurrent()) return null;
                            var fresh = Match(panel, expected);
                            if (fresh == null || Name(fresh) != "Нравится") return null;
                            var flags = fresh.get_accState(0);
                            return flags != null && Decode(Convert.ToInt32(flags)) == value && stillCurrent()
                                ? fresh : null;
                        }, delegate {
                            var fresh = Match(panel, expected);
                            return fresh != null && Decode(Convert.ToInt32(fresh.get_accState(0))) == desired;
                        });
                        if (!invoked) return null;
                    }
                    return desired.Value;
                }
                catch (Exception) { panel = null; return null; }
            }
        }

        internal bool? Read(MediaState expected) { return Access(expected, null, null); }
        internal bool TrySet(MediaState expected, bool desired, Func<bool> stillCurrent)
        {
            return Access(expected, desired, stillCurrent).HasValue;
        }
    }
}
