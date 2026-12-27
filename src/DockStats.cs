using System;
using System.IO;
using System.Runtime.InteropServices;

namespace MusicBar
{
    // Sample on one background timer. All properties are nullable so a missing
    // sensor can't be mistaken for a zero reading.
    internal sealed class DockStats : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryStatus
        {
            public uint Length, Load;
            public ulong Total, Available, PageTotal, PageAvailable,
                VirtualTotal, VirtualAvailable, Extended;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Usage { public uint Gpu, Memory; }
        [StructLayout(LayoutKind.Sequential)]
        private struct DeviceMemory { public ulong Total, Free, Used; }

        [DllImport("kernel32.dll")]
        private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
        [DllImport("kernel32.dll")]
        private static extern bool GlobalMemoryStatusEx(ref MemoryStatus memory);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Ansi)]
        private static extern IntPtr GetProcAddress(IntPtr library, string name);
        [DllImport("kernel32.dll")]
        private static extern bool FreeLibrary(IntPtr library);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int Control();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int ByIndex(uint index, out IntPtr device);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int ReadUsage(IntPtr device, out Usage usage);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int ReadTemperature(IntPtr device, uint sensor, out uint degrees);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int ReadMemory(IntPtr device, out DeviceMemory memory);

        private readonly object gate = new object();
        private bool disposed, haveBase, initialized;
        private long previousTotal, previousIdle;
        private DateTime retry;
        private IntPtr library, device;
        private Control shutdown;
        private ReadUsage readUsage;
        private ReadTemperature readTemperature;
        private ReadMemory readMemory;

        internal DockStats() { ReadCpu(); }

        private double? ReadCpu()
        {
            long idle, kernel, user;
            if (!GetSystemTimes(out idle, out kernel, out user)) return null;
            long total = kernel + user; // Windows includes idle time in kernel.
            long elapsed = total - previousTotal;
            long idleDelta = idle - previousIdle;
            bool valid = haveBase && elapsed > 0 && idleDelta >= 0;
            previousTotal = total;
            previousIdle = idle;
            haveBase = true;
            if (!valid) return null;
            return Math.Round(Math.Max(0, 100.0 - 100.0 * idleDelta / elapsed), 1);
        }

        private T Bind<T>(string name) where T : class
        {
            IntPtr address = GetProcAddress(library, name);
            return address == IntPtr.Zero ? null :
                Marshal.GetDelegateForFunctionPointer(address, typeof(T)) as T;
        }

        private bool OpenGpu()
        {
            if (initialized) return true;
            if (DateTime.UtcNow < retry) return false;
            retry = DateTime.UtcNow.AddSeconds(30);
            string[] paths = {
                Path.Combine(Environment.SystemDirectory, "nvml.dll"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    "NVIDIA Corporation", "NVSMI", "nvml.dll")
            };
            foreach (var path in paths)
            {
                if (!Path.IsPathRooted(path) || !File.Exists(path)) continue;
                // Search only the driver's own directory and System32 for dependencies.
                library = LoadLibraryEx(path, IntPtr.Zero, 0x100 | 0x800);
                if (library != IntPtr.Zero) break;
            }
            if (library == IntPtr.Zero) return false;
            var init = Bind<Control>("nvmlInit_v2");
            shutdown = Bind<Control>("nvmlShutdown");
            var byIndex = Bind<ByIndex>("nvmlDeviceGetHandleByIndex_v2");
            if (init == null || shutdown == null || byIndex == null || init() != 0)
            {
                CloseGpu();
                return false;
            }
            initialized = true;
            if (byIndex(0, out device) != 0 || device == IntPtr.Zero)
            {
                CloseGpu();
                return false;
            }
            readUsage = Bind<ReadUsage>("nvmlDeviceGetUtilizationRates");
            readTemperature = Bind<ReadTemperature>("nvmlDeviceGetTemperature");
            readMemory = Bind<ReadMemory>("nvmlDeviceGetMemoryInfo");
            return true;
        }

        private void CloseGpu()
        {
            try { if (initialized && shutdown != null) shutdown(); } catch (Exception) { }
            initialized = false;
            shutdown = null;
            readUsage = null;
            readTemperature = null;
            readMemory = null;
            if (library != IntPtr.Zero) FreeLibrary(library);
            device = library = IntPtr.Zero;
            retry = DateTime.UtcNow.AddSeconds(30);
        }

        internal object Sample()
        {
            lock (gate)
            {
                if (disposed) throw new ObjectDisposedException("DockStats");
                double? cpu = ReadCpu(), ram = null, ramMax = null, gpu = null;
                int? temp = null, vram = null, vramMax = null;
                var m = new MemoryStatus { Length = (uint)Marshal.SizeOf(typeof(MemoryStatus)) };
                if (GlobalMemoryStatusEx(ref m) && m.Total > 0 && m.Total >= m.Available)
                {
                    ram = Math.Round((m.Total - m.Available) / 1073741824d, 2);
                    ramMax = Math.Round(m.Total / 1073741824d, 2);
                }
                try
                {
                    if (OpenGpu())
                    {
                        Usage u;
                        uint c;
                        DeviceMemory memory;
                        if (readUsage != null && readUsage(device, out u) == 0 && u.Gpu <= 100)
                            gpu = u.Gpu;
                        if (readTemperature != null && readTemperature(device, 0, out c) == 0 && c <= 200)
                            temp = (int)c;
                        if (readMemory != null && readMemory(device, out memory) == 0 &&
                            memory.Total > 0 && memory.Used <= memory.Total)
                        {
                            vram = (int)(memory.Used / 1048576UL);
                            vramMax = (int)(memory.Total / 1048576UL);
                        }
                        if (gpu == null && temp == null && vramMax == null) CloseGpu();
                    }
                }
                catch (Exception) { CloseGpu(); }
                return new { cpu, ram, ramMax, gpu, temp, vram, vramMax };
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                CloseGpu();
            }
        }
    }
}
