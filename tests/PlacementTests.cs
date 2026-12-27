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

        private static void Main()
        {
            CheckWindowPosition();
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
