using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

namespace MusicBar
{
    // GetBounds runs on one worker at a time. Coordinates are physical screen pixels.
    internal static class Placement
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Rect
        {
            public int Left, Top, Right, Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo
        {
            public int Size;
            public Rect Monitor, Work;
            public uint Flags;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string windowClass, string title);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string windowClass, string title);
        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr window, out Rect bounds);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr window);
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);
        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr window, uint fallback);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
        [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
        private static extern int GetFrame(IntPtr window, int attribute, out Rect frame, int size);
        [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
        private static extern int GetCloaked(IntPtr window, int attribute, out int cloaked, int size);

        private static bool IsCloaked(IntPtr window)
        {
            int cloaked;
            return GetCloaked(window, 14, out cloaked, sizeof(int)) == 0 && cloaked != 0;
        }

        private static bool IsFullScreen(IntPtr bar, Rect monitor)
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero || fg == bar || !IsWindowVisible(fg) || IsIconic(fg))
                return false;
            Rect frame;
            if (GetFrame(fg, 9, out frame, Marshal.SizeOf(typeof(Rect))) != 0
                && !GetWindowRect(fg, out frame)) return false;
            if (frame.Left > monitor.Left + 1 || frame.Top > monitor.Top + 1 ||
                frame.Right < monitor.Right - 1 || frame.Bottom < monitor.Bottom - 1)
                return false;
            // Clicking an empty desktop foregrounds a monitor-sized Explorer window.
            var name = new StringBuilder(128);
            GetClassName(fg, name, name.Capacity);
            string cls = name.ToString();
            return cls != "Progman" && cls != "WorkerW" &&
                   cls != "Shell_SecondaryTrayWnd" && !IsCloaked(fg);
        }

        internal static bool IsAt(IntPtr window, Rectangle target)
        {
            Rect actual;
            return GetWindowRect(window, out actual) && actual.Left == target.Left &&
                actual.Top == target.Top && actual.Right == target.Right && actual.Bottom == target.Bottom;
        }

        private static readonly SlotCache slots = new SlotCache();

        // A missing UIA tree during a shell menu transition is not evidence
        // of a collision. Keep only a recently verified slot on the same bar,
        // retrying each tick. A real overlapping button always wins immediately.
        internal sealed class SlotCache
        {
            private IntPtr cachedBar;
            private Rectangle cachedArea;
            private int cachedTick;
            private bool cachedFree;

            internal bool IsFree(IntPtr bar, Rectangle area, int now, Func<IntPtr, Rectangle, bool?> read)
            {
                bool sameSlot = bar == cachedBar && area == cachedArea;
                uint age = unchecked((uint)(now - cachedTick));
                if (sameSlot && age < 1500) return cachedFree;

                bool? free = read(bar, area);
                if (!free.HasValue && sameSlot && cachedFree && age < 3000) return true;
                cachedBar = bar;
                cachedArea = area;
                cachedTick = now;
                cachedFree = free == true;
                return cachedFree;
            }
        }

        internal static bool OnTaskbarRow(Rectangle area, double top, double bottom)
        {
            // Popup bounds may graze the taskbar without being taskbar buttons.
            double middle = (top + bottom) / 2;
            return middle >= area.Top && middle < area.Bottom;
        }

        // On Windows 11 the legacy MSTaskSwWClass rect can end before the last
        // pinned app. Read the actual buttons in one cached UI Automation query.
        private static bool? SpaceFree(IntPtr bar, Rectangle area)
        {
            bool foundButton = false;
            try
            {
                AutomationElement root = AutomationElement.FromHandle(bar);
                var request = new CacheRequest
                {
                    TreeScope = TreeScope.Element,
                    AutomationElementMode = AutomationElementMode.None
                };
                request.Add(AutomationElement.BoundingRectangleProperty);
                request.Add(AutomationElement.IsOffscreenProperty);
                var filter = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button);
                AutomationElementCollection buttons;
                using (request.Activate())
                    buttons = root.FindAll(TreeScope.Descendants, filter);
                foreach (AutomationElement b in buttons)
                {
                    if (b.Cached.IsOffscreen) continue;
                    var rect = b.Cached.BoundingRectangle;
                    if (rect.IsEmpty || rect.Width < 1 || rect.Height < 1 ||
                        !OnTaskbarRow(area, rect.Top, rect.Bottom)) continue;
                    if (rect.Right <= area.Left) foundButton = true;
                    if (rect.Right > area.Left && rect.Left < area.Right) return false;
                }
            }
            catch (Exception)
            {
                return null;
            }
            return foundButton ? (bool?)true : null;
        }

        internal static Rectangle GetBounds()
        {
            var bar = FindWindow("Shell_TrayWnd", null);
            Rect panel;
            if (bar == IntPtr.Zero || !IsWindowVisible(bar) || IsCloaked(bar) ||
                !GetWindowRect(bar, out panel)) return Rectangle.Empty;

            var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
            if (!GetMonitorInfo(MonitorFromWindow(bar, 1), ref info)) return Rectangle.Empty;
            var screen = info.Monitor;
            // Auto-hide moves the whole panel off-screen, leaving a thin strip.
            if (panel.Bottom > screen.Bottom + 2 || panel.Top >= screen.Bottom - 2 ||
                panel.Bottom - panel.Top < 12 || IsFullScreen(bar, screen))
                return Rectangle.Empty;

            uint dpi = GetDpiForWindow(bar);
            double scale = dpi == 0 ? 1.0 : dpi / 96.0;
            int gap = (int)Math.Round(12 * scale);
            int width = Math.Min((int)Math.Round(452 * scale), panel.Right - panel.Left - 2 * gap);
            int height = (int)Math.Round(40 * scale);
            if (width <= 0) return Rectangle.Empty;

            var tray = FindWindowEx(bar, IntPtr.Zero, "TrayNotifyWnd", null);
            Rect notify;
            int right = panel.Right - gap;
            if (tray != IntPtr.Zero && IsWindowVisible(tray) && GetWindowRect(tray, out notify) &&
                notify.Left > panel.Left + width + 2 * gap && notify.Left < panel.Right)
            {
                right = notify.Left - gap;
                int y = panel.Top + (panel.Bottom - panel.Top - height) / 2;
                var slot = new Rectangle(right - width, y, width, height);
                if (y >= panel.Top && slots.IsFree(bar, Rectangle.Inflate(slot, gap / 2, 0),
                    Environment.TickCount, SpaceFree)) return slot;
            }

            return new Rectangle(right - width, panel.Top - height - gap / 2, width, height);
        }
    }
}
