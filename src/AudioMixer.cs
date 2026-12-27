using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace MusicBar
{
    // Use the app's shared-mode sessions, never the device volume. Resolve them
    // on demand so restarting the app or changing the output needs no reset.
    internal static class MusicMixer
    {
        private static readonly object Sync = new object();

        internal static int Read()
        {
            return Access(null);
        }

        internal static bool Set(int percent)
        {
            return Access(Math.Max(0, Math.Min(100, percent))) >= 0;
        }

        private static int Access(int? target)
        {
            lock (Sync)
            {
                IDeviceEnumerator enumerator = null;
                IDeviceCollection devices = null;
                int result = -1;
                try
                {
                    enumerator = (IDeviceEnumerator)new DeviceEnumerator();
                    enumerator.EnumAudioEndpoints(0, 1, out devices); // eRender, DEVICE_STATE_ACTIVE
                    uint count;
                    devices.GetCount(out count);
                    for (uint i = 0; i < count; i++)
                    {
                        IDevice device = null;
                        object manager = null;
                        ISessionEnumerator sessions = null;
                        try
                        {
                            devices.Item(i, out device);
                            Guid iid = typeof(ISessionManager).GUID;
                            device.Activate(ref iid, 23, IntPtr.Zero, out manager);
                            ((ISessionManager)manager).GetSessionEnumerator(out sessions);
                            int length;
                            sessions.GetCount(out length);
                            for (int j = 0; j < length; j++)
                            {
                                object session = null;
                                try
                                {
                                    sessions.GetSession(j, out session);
                                    var info = (ISessionInfo)session;
                                    int state;
                                    info.GetState(out state);
                                    if (state != 0 && state != 1) continue;
                                    uint pid;
                                    info.GetProcessId(out pid);
                                    if (pid == 0 || !IsMusic(pid)) continue;
                                    var volume = (ISessionVolume)session;
                                    if (target.HasValue)
                                    {
                                        volume.SetMasterVolume(target.Value / 100f, IntPtr.Zero);
                                        if (target.Value > 0) volume.SetMute(false, IntPtr.Zero);
                                        result = target.Value;
                                    }
                                    else
                                    {
                                        bool muted;
                                        float level;
                                        volume.GetMute(out muted);
                                        volume.GetMasterVolume(out level);
                                        if (!(level >= 0 && level <= 1)) continue;
                                        result = muted ? 0 : (int)Math.Round(level * 100f);
                                        if (state == 1) return result; // Prefer a playing session.
                                    }
                                }
                                catch (COMException) { } // A stream can disappear mid-enumeration.
                                finally { Release(session); }
                            }
                        }
                        catch (COMException) { } // Continue on other devices after a disconnect.
                        finally
                        {
                            Release(sessions);
                            Release(manager);
                            Release(device);
                        }
                    }
                    return result;
                }
                catch (Exception) { return -1; }
                finally
                {
                    Release(devices);
                    Release(enumerator);
                }
            }
        }

        private static void Release(object value)
        {
            // Only release the RCW once per acquired object, never its interface casts.
            if (value != null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
        }

        internal static bool IsMusic(uint pid)
        {
            using (var process = OpenProcess(0x1000, false, pid)) // PROCESS_QUERY_LIMITED_INFORMATION
            {
                if (process.IsInvalid) return false;
                var name = new StringBuilder(1024);
                int length = name.Capacity;
                if (!QueryFullProcessImageName(process, 0, name, ref length)) return false;
                string path = name.ToString();
                string exe = Path.GetFileName(path);
                const StringComparison ignoreCase = StringComparison.OrdinalIgnoreCase;
                if (!exe.Equals("Яндекс Музыка.exe", ignoreCase) &&
                    !exe.Equals("YandexMusic.exe", ignoreCase) &&
                    !exe.Equals("Yandex Music.exe", ignoreCase)) return false;
                string dir = Path.GetFileName(Path.GetDirectoryName(path));
                return string.Equals(dir, "YandexMusic", ignoreCase) ||
                    string.Equals(dir, "Yandex Music", ignoreCase) ||
                    string.Equals(dir, "Яндекс Музыка", ignoreCase);
            }
        }

        [DllImport("kernel32.dll")]
        private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(SafeProcessHandle process,
            int flags, StringBuilder path, ref int length);

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class DeviceEnumerator { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDeviceEnumerator
        {
            void EnumAudioEndpoints(int flow, uint mask, out IDeviceCollection devices);
        }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDeviceCollection
        {
            void GetCount(out uint count);
            void Item(uint index, out IDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDevice
        {
            void Activate(ref Guid iid, uint clsCtx, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object manager);
        }

        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISessionManager
        {
            void Reserved1();
            void Reserved2();
            void GetSessionEnumerator(out ISessionEnumerator sessions);
        }

        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISessionEnumerator
        {
            void GetCount(out int count);
            void GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
        }

        [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISessionInfo
        {
            void GetState(out int state);
            void Reserved2(); void Reserved3(); void Reserved4(); void Reserved5(); void Reserved6();
            void Reserved7(); void Reserved8(); void Reserved9(); void Reserved10(); void Reserved11();
            void GetProcessId(out uint pid);
        }

        [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISessionVolume
        {
            void SetMasterVolume(float level, IntPtr context);
            void GetMasterVolume(out float level);
            void SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, IntPtr context);
            void GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
        }
    }
}
