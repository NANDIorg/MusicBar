using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace MusicBar
{
    internal static class PlacementTests
    {
        private static int passed;
        private static void Check(bool success, string name)
        {
            if (!success) throw new Exception(name);
            Console.WriteLine("OK " + name);
            ++passed;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateWindowEx(uint exStyle, string cls, string title,
            uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu,
            IntPtr instance, IntPtr data);
        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr window, IntPtr order, int x, int y,
            int width, int height, uint flags);
        [DllImport("user32.dll")]
        private static extern bool DestroyWindow(IntPtr window);
        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int metric);
        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr context);

        // Simulate the shell clamping the widget to the work area. Only move
        // this process's own hidden window. No real taskbar or input is needed.
        private static void CheckWindowPosition()
        {
            var target = new Rectangle(80, 180, 452, 40);
            var window = CreateWindowEx(0, "STATIC", "", 0x80000000, target.X, target.Y,
                target.Width, target.Height, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (window == IntPtr.Zero) throw new Exception("Cannot create hidden test window");
            try
            {
                Check(Placement.IsAt(window, target), "window starts in the requested slot");
                Check(SetWindowPos(window, IntPtr.Zero, target.X, target.Y - 44, 0, 0, 0x15) &&
                    !Placement.IsAt(window, target), "external shift detected for unchanged target");
                Check(SetWindowPos(window, IntPtr.Zero, target.X, target.Y, 0, 0, 0x15) &&
                    Placement.IsAt(window, target), "window returns to the same slot");
            }
            finally { DestroyWindow(window); }
        }

        private static void Place(IntPtr window, Rectangle bounds, bool show = true)
        {
            // SWP_NOACTIVATE with SWP_SHOWWINDOW or SWP_HIDEWINDOW.
            if (!SetWindowPos(window, IntPtr.Zero, bounds.Left, bounds.Top, bounds.Width,
                bounds.Height, show ? 0x50u : 0x90u) || !Placement.IsAt(window, bounds))
                throw new Exception("Could not place the off-screen test window");
        }

        private static void CheckFullscreen()
        {
            var screen = new Rectangle(-24000, -18000, 360, 220);
            var work = new Rectangle(screen.Left, screen.Top, 360, 188);
            var second = new Rectangle(screen.Right, screen.Top, 360, 220);
            var desktop = new Rectangle(GetSystemMetrics(76), GetSystemMetrics(77),
                GetSystemMetrics(78), GetSystemMetrics(79));
            if (desktop.IntersectsWith(Rectangle.Union(screen, second)))
                throw new Exception("Synthetic displays overlap the real desktop");

            Check(Placement.FullscreenDecision(screen, work, Rectangle.Inflate(screen, -1, -1)) == true,
                "one pixel rounding at display edges");
            Check(Placement.FullscreenDecision(screen, work, Rectangle.Union(screen, second)) == true,
                "fullscreen spanning monitors");
            Check(Placement.IgnoreWindow("WorkerW", 0) && Placement.IgnoreWindow("Progman", 0) &&
                Placement.IgnoreWindow("Shell_TrayWnd", 0) && Placement.IgnoreWindow("Shell_SecondaryTrayWnd", 0),
                "Explorer desktop and taskbars ignored");
            Check(Placement.IgnoreWindow("Overlay", 0x80020) && !Placement.IgnoreWindow("Player", 0x80000),
                "ignore click-through layered overlays");

            // A hidden owner keeps these non-activating popups out of the taskbar.
            Func<IntPtr, IntPtr> create = owner => CreateWindowEx(0, "STATIC", "", 0x80000000,
                screen.Left, screen.Top, screen.Width, screen.Height, owner, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            Action<bool, string> expect = (hidden, scenario) => {
                // Allow DWM to catch up with the most recent resize.
                int stable = 0;
                for (int i = 0; i < 30 && stable < 3; i++)
                {
                    System.Threading.Thread.Sleep(20);
                    stable = Placement.HasFullscreen(screen, work) == hidden ? stable + 1 : 0;
                }
                Check(stable == 3, scenario);
            };
            IntPtr parent = create(IntPtr.Zero);
            if (parent == IntPtr.Zero) throw new Exception("Cannot create test window owner");
            try
            {
                IntPtr video = create(parent), other = create(parent);
                Place(other, second);
                expect(false, "fullscreen on the second display only");
                Place(video, screen);
                expect(true, "fullscreen without focus");
                Place(other, second);
                expect(true, "window on the second display moves to the front");
                Place(other, Rectangle.Inflate(screen, -60, -60));
                expect(true, "small popup over video");
                Place(other, work);
                expect(false, "maximized app covers video on the same display");
                Place(other, second);
                expect(true, "video revealed after moving app to second display");
                Place(video, work);
                expect(false, "exit fullscreen without activating the window");
                Place(video, screen);
                expect(true, "re-enter fullscreen");
                Place(video, screen, false);
                expect(false, "hidden video does not block widget");
                Place(video, screen);
                expect(true, "restored video blocks widget");
                if (!DestroyWindow(video)) throw new Exception("Cannot close test window");
                expect(false, "video closed with second display still occupied");
            }
            finally { DestroyWindow(parent); }
        }

        private static void Main()
        {
            SetProcessDpiAwarenessContext(new IntPtr(-4));
            CheckWindowPosition();
            CheckFullscreen();
            var slot = new Rectangle(900, 1036, 464, 40);
            Check(Placement.OnTaskbarRow(slot, 1032, 1080), "real taskbar button in row");
            Check(!Placement.OnTaskbarRow(slot, 1000, 1038), "menu grazing row is not a button");

            var cache = new Placement.SlotCache();
            var bar = new IntPtr(1);
            Func<IntPtr, Rectangle, bool?> free = delegate { return true; };
            Func<IntPtr, Rectangle, bool?> busy = delegate { return false; };
            Func<IntPtr, Rectangle, bool?> missing = delegate { return null; };
            Check(!cache.IsFree(bar, slot, 0, missing), "unknown slot at startup is not used");
            Check(cache.IsFree(bar, slot, 1500, free), "verified slot is available");
            Check(cache.IsFree(bar, slot, 3000, missing), "transient menu query retains position");
            Check(!cache.IsFree(bar, slot, 3500, busy), "real collision overrides grace period");
            Check(cache.IsFree(bar, slot, 5000, free), "cleared slot becomes available");
            Check(cache.IsFree(bar, slot, 7500, missing), "temporary outage tolerated");
            Check(!cache.IsFree(bar, slot, 8000, missing), "missing data expires without renewal");
            cache.IsFree(bar, slot, 9500, free);
            Check(!cache.IsFree(new IntPtr(2), slot, 9600, missing), "Explorer restart invalidates slot");
            cache.IsFree(bar, slot, 9800, free);
            slot.Offset(-10, 0);
            Check(!cache.IsFree(bar, slot, 9900, missing), "different tray position needs verification");
            cache.IsFree(bar, slot, Int32.MaxValue - 800, free);
            Check(cache.IsFree(bar, slot, Int32.MinValue + 800, missing), "tick count overflow tolerated");
            Console.WriteLine("Passed " + passed + " placement checks.");
        }
    }
}
