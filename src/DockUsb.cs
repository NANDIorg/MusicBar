using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace MusicBar
{
    internal sealed class UsbDevice
    {
        public string Id { get; private set; }
        public string Model { get; private set; }
        public string State { get; private set; }
        public bool Ready { get { return State == "device" && Id.Length > 0; } }
        public bool Waiting { get { return State == "unauthorized" || State == "authorizing"; } }
        public bool NeedsDebug { get { return State == "windows"; } }
        public string Label { get { return Ready ? "Готов" : Waiting ? "Нужно разрешение" :
            NeedsDebug ? "Нужна отладка" : State == "connecting" ? "Подключение" : "Нет связи"; } }
        public string Number { get { return Id.Length == 0 ? "USB" : "USB №" + Id; } }
        internal string Serial { get; private set; }
        internal long Stamp { get; private set; }

        internal UsbDevice(string id, string serial, string model, string state, long stamp)
        {
            Id = id;
            Serial = serial;
            State = state.ToLowerInvariant();
            Stamp = stamp;
            string title = Regex.Replace(model.Trim(), @"^SM_", "SM-").Replace('_',' ');
            Model = title.Length == 0 ? "Телефон Android" : title;
        }

        internal bool Same(UsbDevice other)
        {
            return other != null && Id == other.Id && Serial == other.Serial && Stamp == other.Stamp;
        }
    }

    // The watcher only reads the list. Connect and Disconnect run serially,
    // exclusively in response to actions in the desktop app.
    internal sealed class DockUsb
    {
        private readonly string adb;
        internal DockUsb() : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            @"Android\Sdk\platform-tools\adb.exe")) { }
        internal DockUsb(string adbPath) { adb = adbPath; }
        private UsbDevice active;
        private string endpoint;
        private readonly object watchLock = new object();
        private readonly AutoResetEvent refresh = new AutoResetEvent(false);
        private Process watcher;
        private volatile int watchPid;
        private volatile bool stopping;
        private const string Missing = "Не найден adb.exe в Android SDK. Проверьте установку Platform-Tools.";
        private const string Changed = "Телефон отключён или подключён заново. Выберите его в списке ещё раз.";

        private sealed class Reply
        {
            public bool Ok;
            public string Text = "", Error = "";
        }

        private ProcessStartInfo Command(string arguments)
        {
            var start = new ProcessStartInfo(adb, arguments) {
                WorkingDirectory = Path.GetDirectoryName(adb),
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                RedirectStandardInput = true, StandardOutputEncoding = Encoding.UTF8
            };
            foreach (string key in new[] { "ANDROID_SERIAL", "ADB_SERVER_SOCKET", "ANDROID_ADB_SERVER_ADDRESS",
                                            "ANDROID_ADB_SERVER_PORT", "ADB_TRACE" })
                start.EnvironmentVariables.Remove(key);
            return start;
        }

        // The dashboard URL contains the session key. Send it through stdin so
        // it does not appear on the Windows process command line or in the UI.
        private Reply Run(string arguments, string input = null)
        {
            using (var p = Process.Start(Command(arguments)))
            {
                var stdout = p.StandardOutput.ReadToEndAsync();
                var stderr = p.StandardError.ReadToEndAsync();
                try
                {
                    if (input != null)
                    {
                        byte[] bytes = Encoding.ASCII.GetBytes(input + "\n");
                        p.StandardInput.BaseStream.Write(bytes, 0, bytes.Length);
                    }
                    p.StandardInput.Close();
                    if (!p.WaitForExit(7000) || !Task.WaitAll(new Task[] { stdout, stderr }, 1200))
                        throw new TimeoutException();
                    return new Reply { Ok = p.ExitCode == 0, Text = stdout.Result.Trim(), Error = stderr.Result.Trim() };
                }
                finally
                {
                    // This is the short-lived command client, not the shared ADB server.
                    try { if (!p.HasExited) p.Kill(); } catch { }
                }
            }
        }

        // Transport IDs can be reused after a server restart. Also check the
        // lifetime of the local server. Exclude our persistent track-devices client.
        private long ServerStamp()
        {
            long oldest = 0;
            foreach (Process p in Process.GetProcessesByName("adb"))
            {
                using (p)
                {
                    try
                    {
                        if (p.Id == watchPid) continue;
                        long stamp = p.StartTime.ToUniversalTime().Ticks;
                        if (oldest == 0 || stamp < oldest) oldest = stamp;
                    }
                    catch (Exception) { }
                }
            }
            return oldest;
        }

        private static bool ValidId(string id) { return Regex.IsMatch(id, @"\A[1-9][0-9]{0,17}\z"); }

        // On Windows a USB transport may have no usb: field in this legacy format.
        // Modern SDKs provide a definitive connection_type in the live stream.
        internal List<UsbDevice> Devices()
        {
            var reply = Run("devices -l");
            if (!reply.Ok) throw new IOException("ADB");
            var list = new List<UsbDevice>();
            long stamp = ServerStamp();
            foreach (string row in reply.Text.Split('\n'))
            {
                var match = Regex.Match(row.Trim(), @"^(\(no serial number\)|\S+)\s+(\S+)\s+(.*)$");
                if (!match.Success) continue;
                string serial = match.Groups[1].Value, rest = match.Groups[3].Value;
                if (Regex.IsMatch(serial, @"(?i)^emulator-|:|_adb-tls|_adb\.")) continue;
                string id = Regex.Match(rest, @"(?:^|\s)transport_id:(\S+)").Groups[1].Value;
                if (!ValidId(id)) continue;
                string model = Regex.Match(rest, @"(?:^|\s)model:(\S+)").Groups[1].Value;
                list.Add(new UsbDevice(id,serial,model,match.Groups[2].Value,stamp));
            }
            return list;
        }

        // Each update from track-devices is a complete protobuf text snapshot.
        internal static List<UsbDevice> ParseSnapshot(string frame, long stamp)
        {
            var list = new List<UsbDevice>();
            var fields = new Dictionary<string,string>();
            foreach (string row in frame.Split('\n'))
            {
                string s = row.Trim();
                if (s == "device {") { fields.Clear(); continue; }
                if (s == "}")
                {
                    string id, kind, serial, model, state;
                    if (fields.TryGetValue("connection_type",out kind) && kind == "USB" &&
                        fields.TryGetValue("transport_id",out id) && ValidId(id) &&
                        fields.TryGetValue("serial",out serial) && fields.TryGetValue("state",out state))
                    {
                        fields.TryGetValue("model",out model);
                        list.Add(new UsbDevice(id,serial,model ?? "",state,stamp));
                    }
                    fields.Clear();
                    continue;
                }
                int split = s.IndexOf(':');
                if (split > 0) fields[s.Substring(0,split)] = s.Substring(split+1).Trim().Trim('"');
            }
            return list;
        }

        private static byte[] ReadBytes(Stream source, int length)
        {
            byte[] data = new byte[length];
            for (int pos=0; pos<length;)
            {
                int read = source.Read(data,pos,length-pos);
                if (read == 0) throw new EndOfStreamException();
                pos += read;
            }
            return data;
        }

        internal static string ReadFrame(Stream source)
        {
            string header = Encoding.ASCII.GetString(ReadBytes(source,4));
            int length = int.Parse(header,NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture);
            // The Windows adb client expands LF to CRLF on stdout, but the
            // protocol header counts bytes before translation. Text protobuf
            // escapes embedded CR, so only the added CR bytes must be skipped.
            byte[] data = new byte[length];
            for (int used = 0; used < length;)
            {
                int n = source.Read(data,used,length-used);
                if (n == 0) throw new EndOfStreamException();
                int end = used+n;
                for (int p=used; p<end; p++)
                    if (data[p]!=13) data[used++]=data[p];
            }
            return Encoding.UTF8.GetString(data);
        }

        internal void StartWatch(Action<List<UsbDevice>,string> update)
        {
            var thread = new Thread(() => {
                while (!stopping)
                {
                    if (!File.Exists(adb))
                    {
                        update(new List<UsbDevice>(),Missing);
                        refresh.WaitOne(6000);
                        continue;
                    }
                    try
                    {
                        using (var p = new Process { StartInfo=Command("track-devices --proto-text") })
                        {
                            lock (watchLock)
                            {
                                if (stopping) return;
                                p.Start();
                                watcher = p;
                                watchPid = p.Id;
                            }
                            try
                            {
                                p.StandardInput.Close();
                                p.BeginErrorReadLine();
                                var stream = p.StandardOutput.BaseStream;
                                // Keep the fallback scan usable even if adb stalls.
                                string initial;
                                using (var deadline = new Timer(_ => {
                                    try { if (!p.HasExited) p.Kill(); } catch { }
                                },null,8000,Timeout.Infinite))
                                    initial=ReadFrame(stream);
                                if (!stopping) update(ParseSnapshot(initial,ServerStamp()),"");
                                while (!stopping)
                                {
                                    string frame = ReadFrame(stream);
                                    update(ParseSnapshot(frame,ServerStamp()),"");
                                }
                            }
                            finally
                            {
                                lock (watchLock)
                                {
                                    try { if (!p.HasExited) p.Kill(); } catch { }
                                    watcher = null;
                                    watchPid = 0;
                                }
                            }
                        }
                    }
                    catch (Exception)
                    {
                        if (stopping || refresh.WaitOne(0)) continue;
                        // Older SDKs without the live protocol can still enumerate USB.
                        try { update(Devices(),""); }
                        catch { update(new List<UsbDevice>(),"ADB не отвечает. Проверьте подключение и нажмите «Обновить»."); }
                        refresh.WaitOne(2500);
                    }
                }
            });
            thread.IsBackground = true;
            thread.Start();
        }

        internal void Refresh()
        {
            lock (watchLock)
            {
                refresh.Set();
                try { if (watcher != null && !watcher.HasExited) watcher.Kill(); } catch { }
            }
        }
        internal void StopWatch() { stopping = true; Refresh(); }

        private static bool HasRule(string listing, string socket)
        {
            foreach (string line in listing.Split('\n'))
            {
                var cols = Regex.Split(line.Trim(), @"\s+");
                if ((cols.Length == 2 || cols.Length == 3) &&
                    cols[cols.Length-2] == socket && cols[cols.Length-1] == socket) return true;
            }
            return false;
        }

        private static string Failure(Reply r)
        {
            string text = (r.Text + " " + r.Error).ToLowerInvariant();
            if (text.Contains("unauthorized") || text.Contains("authorizing"))
                return "Разблокируйте телефон и подтвердите запрос на отладку по USB для своего ПК.";
            if (text.Contains("offline")) return "Телефон не отвечает. Переподключите USB-кабель и повторите.";
            return Changed;
        }

        private bool Available(UsbDevice device)
        {
            return device != null && device.Ready && ValidId(device.Id) &&
                Devices().Exists(d => d.Ready && d.Same(device));
        }

        internal string Connect(UsbDevice device, int port, string key)
        {
            if (port < 1 || port > 65535 || key == null || !Regex.IsMatch(key, @"\A[0-9A-Fa-f]{48}\z"))
                return "Перезапустите панель и повторите подключение.";
            if (!File.Exists(adb)) return Missing;
            bool created = false;
            try
            {
                if (!Available(device)) return Changed;
                string target = "-t " + device.Id + " ";
                var state = Run(target+"get-state");
                if (!state.Ok || state.Text != "device") return Failure(state);

                string number = port.ToString(CultureInfo.InvariantCulture);
                string socket = "tcp:" + number;
                if (active != null && (!active.Same(device) || endpoint != socket))
                    Disconnect();

                bool reuse = false;
                if (active != null)
                {
                    var rules = Run(target + "reverse --list");
                    if (!rules.Ok) return Failure(rules);
                    reuse = HasRule(rules.Text, socket);
                    if (!reuse) { active = null; endpoint = null; }
                }
                if (!reuse)
                {
                    if (ServerStamp() != device.Stamp) return Changed;
                    var create = Run(target + "reverse --no-rebind " + socket + " " + socket);
                    if (!create.Ok) return "Не удалось открыть USB-канал. Переподключите телефон или перезапустите панель.";
                    active = device;
                    endpoint = socket;
                    created = true;
                }
                if (!Available(device)) { Disconnect(); return Changed; }
                // Only decimal digits and the validated hexadecimal token are interpolated.
                string url = "http://127.0.0.1:" + number + "/#" + key;
                var open = Run(target + "shell -T sh",
                    "exec am start -a android.intent.action.VIEW -c android.intent.category.BROWSABLE -d '" + url + "'");
                if (!open.Ok || Regex.IsMatch(open.Text + " " + open.Error, @"(?i)error:|exception|unable to resolve"))
                {
                    if (!reuse) Disconnect();
                    return "Не удалось открыть браузер на телефоне. Разблокируйте экран и повторите.";
                }
                return "Ссылка отправлена на " + device.Number + ". Выберите браузер и поверните телефон горизонтально.";
            }
            catch (Exception)
            {
                if (created) Disconnect();
                return "ADB не ответил. Проверьте подключение и повторите.";
            }
        }

        internal void Disconnect()
        {
            if (active == null) return;
            try
            {
                if (active.Stamp == 0 || !Available(active)) return;
                string target = "-t " + active.Id + " reverse ";
                var rules = Run(target + "--list");
                if (rules.Ok && HasRule(rules.Text, endpoint) && ServerStamp() == active.Stamp)
                    Run(target + "--remove " + endpoint);
            }
            catch (Exception) { /* A cable disconnect also removes the reverse rule. */ }
            finally { active = null; endpoint = null; }
        }
    }
}
