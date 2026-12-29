using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace MusicBar
{
    // A single USB/loopback session. No system URL reservations or network shares.
    internal sealed class DockServer : IDisposable
    {
        private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
        private readonly SemaphoreSlim slots = new SemaphoreSlim(12);
        private readonly MediaBridge media = new MediaBridge();
        private readonly LikeBridge likes = new LikeBridge();
        private readonly object commandLock = new object(), stateLock = new object();
        private readonly object layoutLock = new object();
        private readonly string layoutFile;
        private readonly string dashboardFile;
        // Committed layouts are never modified in place.
        private volatile DashboardLayout dashboard;
        // CPU, GPU, temperature, RAM, VRAM, player, cover, controls, like, volume, clock.
        internal const int AllWidgets = 2047;
        private volatile int layout = AllWidgets;
        private readonly Queue<object> samples = new Queue<object>();
        private readonly AutoResetEvent update = new AutoResetEvent(false);
        private readonly byte[] page;
        private volatile bool closed;
        private volatile string music = "Ожидание плеера";
        private int lastClient;
        private int version, artwork;
        private MediaState current = new MediaState();
        private bool? liked;
        private int volume = -1;
        private int revision;
        internal MediaBridge Media {get{return media;}}
        internal LikeBridge Likes {get{return likes;}}
        internal int Port {get; private set;}
        internal string Key {get; private set;}
        internal string Url { get {return "http://127.0.0.1:" + Port + "/#" + Key;} }
        internal string Music {get{return music;}}
        internal int Layout {get{return layout;}}
        internal bool HasClient {get{return lastClient != 0 && unchecked((uint)(Environment.TickCount - lastClient)) < 4500;}}

        internal DockServer(string layoutDirectory = null, bool sample = true)
        {
            if(layoutDirectory == null) {
                string root=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if(root.Length>0) layoutDirectory=Path.Combine(root,"MusicBar");
            }
            if(!String.IsNullOrEmpty(layoutDirectory)) {
                layoutFile=Path.Combine(layoutDirectory,"dock-layout.txt");
                dashboardFile=Path.Combine(layoutDirectory,"pages.json");
                try {
                    var savedPages=new FileInfo(dashboardFile);
                    if(savedPages.Exists && savedPages.Length<=DashboardLayout.MaxBytes){
                        var value=DashboardLayout.Parse(File.ReadAllBytes(dashboardFile));
                        if(value!=null && value.revision>0)dashboard=value;
                    }
                }
                catch(IOException) {}
                catch(UnauthorizedAccessException) {}
                catch(System.Security.SecurityException) {}
                try {
                    int saved;
                    var file=new FileInfo(layoutFile);
                    if(file.Exists && file.Length<=16 && ParseLayout(File.ReadAllText(layoutFile).Trim(),out saved))
                        layout=saved;
                }
                catch(IOException) {}
                catch(UnauthorizedAccessException) {}
                catch(System.Security.SecurityException) {}
            }
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Dock.html"))
            using (var copy = new MemoryStream()) { stream.CopyTo(copy); page = copy.ToArray(); }
            var raw = new byte[24];
            using (var random = RandomNumberGenerator.Create()) random.GetBytes(raw);
            Key = BitConverter.ToString(raw).Replace("-", "").ToLowerInvariant();
            listener.ExclusiveAddressUse = true;
            listener.Start(10);
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Background(Accept);
            if(sample) {
                Background(MetricsLoop);
                Background(MusicLoop);
            }
        }

        private static void Background(ThreadStart run) { new Thread(run){ IsBackground=true }.Start(); }
        public void Dispose()
        {
            lock(layoutLock) closed = true;
            listener.Stop();
            update.Set();
        }

        private static bool ValidLayout(int mask)
        {
            // At least one metric or the player must remain visible.
            return mask>=0 && mask<=AllWidgets && (mask & 63)!=0;
        }

        internal DashboardLayout GetDashboard()
        {
            var value=dashboard;
            return value==null?DashboardLayout.Defaults():value.Copy();
        }

        internal int SaveDashboard(DashboardLayout draft)
        {
            if(draft==null || !draft.Valid())return -2;
            lock(layoutLock) {
                if(closed || dashboardFile==null)return 0;
                if(draft.revision!=(dashboard==null?0:dashboard.revision))return -1;
                if(draft.revision==Int32.MaxValue)return 0;
                var saved=draft.Copy();
                ++saved.revision;
                foreach(var pageInfo in saved.pages)pageInfo.name=pageInfo.name.Trim();
                string dir=Path.GetDirectoryName(dashboardFile);
                string temp=Path.Combine(dir,Path.GetRandomFileName());
                try {
                    var bytes=DashboardLayout.Utf8.GetBytes(new JavaScriptSerializer().Serialize(saved));
                    if(bytes.Length>DashboardLayout.MaxBytes)return -2;
                    Directory.CreateDirectory(dir);
                    try {
                        File.WriteAllBytes(temp,bytes);
                        if(File.Exists(dashboardFile))File.Replace(temp,dashboardFile,null);
                        else File.Move(temp,dashboardFile);
                    }
                    finally { if(File.Exists(temp))File.Delete(temp); }
                    dashboard=saved;
                    return saved.revision;
                }
                catch(IOException) {return 0;}
                catch(UnauthorizedAccessException) {return 0;}
                catch(System.Security.SecurityException) {return 0;}
            }
        }

        private static bool ParseLayout(string text, out int mask)
        {
            mask=0;
            if(text.Length>4) return false;
            foreach(char digit in text) {
                if(digit<'0' || digit>'9') return false;
                mask=mask*10+(digit-'0');
            }
            return ValidLayout(mask);
        }

        internal bool SetLayout(int mask)
        {
            if(!ValidLayout(mask) || layoutFile==null) return false;
            lock(layoutLock)
            {
                if(closed) return false;
                // Commit to disk first so the desktop and phone always see a saved value.
                string directory=Path.GetDirectoryName(layoutFile);
                string temp=Path.Combine(directory,Path.GetRandomFileName());
                try {
                    Directory.CreateDirectory(directory);
                    try {
                        File.WriteAllText(temp,mask.ToString(CultureInfo.InvariantCulture),Encoding.ASCII);
                        if(File.Exists(layoutFile)) File.Replace(temp,layoutFile,null);
                        else File.Move(temp,layoutFile);
                    }
                    finally { if(File.Exists(temp)) File.Delete(temp); }
                    layout=mask;
                    return true;
                }
                catch(IOException) {return false;}
                catch(UnauthorizedAccessException) {return false;}
                catch(System.Security.SecurityException) {return false;}
            }
        }

        private void MetricsLoop()
        {
            using (var metrics = new DockStats())
            while (!closed)
            {
                var elapsed = Stopwatch.StartNew();
                try
                {
                    object item = metrics.Sample();
                    lock (stateLock)
                    {
                        samples.Enqueue(item);
                        if(samples.Count>60) samples.Dequeue();
                    }
                }
                catch (Exception) {}
                Thread.Sleep(Math.Max(50, 1000-(int)elapsed.ElapsedMilliseconds));
            }
        }

        private static bool Same(MediaState a, MediaState b)
        {
            return a.Available==b.Available && a.Title==b.Title && a.Artist==b.Artist && a.Album==b.Album;
        }

        private void MusicLoop()
        {
            while (!closed)
            {
                try
                {
                    int stamp=Volatile.Read(ref revision);
                    var state=media.ReadAsync().GetAwaiter().GetResult();
                    int level=MusicMixer.Read();
                    bool? flag=state.Available && HasClient ? likes.Read(state) : null;
                    lock(stateLock)
                    {
                        if(stamp==revision)
                        {
                            if(!Same(current,state))++version;
                            if(current.Cover!=state.Cover)++artwork;
                            current=state; volume=level; liked=flag;
                            music=!state.Available?"Ожидание плеера":state.Playing?"Играет музыка":"Пауза";
                        }
                    }
                }
                catch (Exception) { lock(stateLock) {liked=null;volume=-1;} }
                update.WaitOne(900);
            }
        }

        private byte[] Snapshot()
        {
            object snapshot;
            lock(stateLock)
            {
                var s=current;
                snapshot=new { layout=Layout, dashboard=dashboard, points=samples.ToArray(), title=s.Title, artist=s.Artist, available=s.Available,
                    playing=s.Playing, prev=s.CanPrevious, next=s.CanNext, toggle=s.CanToggle,
                    track=version, art=s.Cover==null ? 0 : artwork, liked=liked, volume=volume,
                    canReconnectLike=s.Available && !liked.HasValue && likes.CanReconnect };
            }
            return Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(snapshot));
        }

        private bool RunCommand(string action,string target)
        {
            if (!Monitor.TryEnter(commandLock)) return false;
            var watch=Stopwatch.StartNew();
            try
            {
                if (closed) return false;
                MediaState expected;
                bool? previous;
                lock(stateLock) {
                    expected=current; previous=liked;
                    if(target!=version.ToString(CultureInfo.InvariantCulture)) return false;
                }
                if (action.StartsWith("level/",StringComparison.Ordinal))
                {
                    int level;
                    if (!Int32.TryParse(action.Substring(6),NumberStyles.None,CultureInfo.InvariantCulture,out level) ||
                        level<0 || level>100 || !MusicMixer.Set(level)) return false;
                    lock(stateLock) { ++revision; volume=level; }
                    return true;
                }
                if (!expected.Available) return false;
                bool isLike=action=="like" || action=="unlike";
                bool reconnect=action=="reconnect-like";
                if (!isLike && !reconnect && action!="previous" && action!="next" && action!="toggle") return false;
                if(isLike)
                {
                    if(!previous.HasValue) return false;
                    likes.Read(expected);
                    Thread.Sleep(90);
                }
                var now=media.ReadAsync().GetAwaiter().GetResult();
                if (closed || !Same(now,expected) || watch.ElapsedMilliseconds>1500) return false;
                if (reconnect)
                {
                    if (previous.HasValue || !likes.CanReconnect) return false;
                    var result=likes.Reconnect(expected,() => !closed && watch.ElapsedMilliseconds<3900);
                    if (!result.HasValue || closed || !Same(expected,media.ReadAsync().GetAwaiter().GetResult())) return false;
                    lock(stateLock) {
                        if (!Same(current,expected) || target!=version.ToString(CultureInfo.InvariantCulture)) return false;
                        ++revision;
                        liked=result;
                    }
                    return true;
                }
                if (isLike)
                {
                    bool desired=action=="like";
                    bool sent=likes.TrySet(expected,desired,() => !closed && watch.ElapsedMilliseconds<3000);
                    if(!sent) return false;
                    lock(stateLock) {++revision; liked=null;}
                    foreach (int delay in new[]{190,310,550})
                    {
                        Thread.Sleep(delay);
                        if(closed || !Same(expected,media.ReadAsync().GetAwaiter().GetResult())) return false;
                        if(likes.Read(expected)==desired)
                        {
                            lock(stateLock){if(Same(current,expected)){++revision;liked=desired;}}
                            return true;
                        }
                    }
                    return false;
                }
                bool ok=media.SendAsync(action).GetAwaiter().GetResult();
                if(ok) Thread.Sleep(150);
                return ok;
            }
            finally { update.Set(); Monitor.Exit(commandLock); }
        }

        private void Accept()
        {
            while(!closed)
            {
                try {
                    var client=listener.AcceptTcpClient();
                    if (!slots.Wait(0)) {client.Close(); continue;}
                    ThreadPool.QueueUserWorkItem(delegate {
                        try {using(client) Serve(client);}
                        catch(Exception) {}
                        finally {slots.Release();}
                    });
                } catch(Exception) {if(!closed)Thread.Sleep(200);}
            }
        }

        // One request per connection. Only /pages accepts a bounded JSON body.
        private void Serve(TcpClient client)
        {
            client.ReceiveTimeout=2800; client.SendTimeout=3500;
            using(var stream=client.GetStream())
            {
                byte[] header=new byte[12288]; int count=0, end=0;
                var time=Stopwatch.StartNew();
                while (count<header.Length && time.ElapsedMilliseconds<3500)
                {
                    int got=stream.Read(header,count,header.Length-count);
                    if (got==0) return;
                    int start=Math.Max(0,count-3);
                    count+=got;
                    for(int i=start;i<=count-4;++i){
                        if(header[i]==13 && header[i+1]==10 && header[i+2]==13 && header[i+3]==10){
                            end=i+4; break;
                        }
                    }
                    if(end!=0)break;
                }
                if(end==0)return;
                string text=Encoding.ASCII.GetString(header,0,end);
                string[] lines=text.Split(new[]{"\r\n"},StringSplitOptions.None);
                var req=lines[0].Split(' ');
                if(req.Length!=3 || req[2]!="HTTP/1.1")return;
                var fields=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                for(int i=1;i<lines.Length-2;i++){
                    int sep=lines[i].IndexOf(':'); if(sep<=0)return;
                    string name=lines[i].Substring(0,sep).Trim();
                    if(fields.ContainsKey(name))return;
                    fields.Add(name,lines[i].Substring(sep+1).Trim());
                }
                string host, origin, auth, track, size;
                bool pages=req[0]=="POST" && req[1]=="/pages";
                int length=0;
                if (!fields.TryGetValue("Host",out host) || host!="127.0.0.1:"+Port ||
                    (fields.TryGetValue("Origin",out origin) && origin!="http://"+host) ||
                    fields.ContainsKey("Transfer-Encoding") ||
                    (fields.TryGetValue("Content-Length",out size) &&
                        !Int32.TryParse(size,NumberStyles.None,CultureInfo.InvariantCulture,out length)) ||
                    length>DashboardLayout.MaxBytes || count-end>length)
                {Reply(stream,"403 Forbidden");return;}
                // Headers and body can come in separate TCP packets. Consume
                // only the bounded bytes before replying, even on a rejected
                // POST, or Windows can reset the socket before sending the error.
                byte[] body=null;
                if(length>0){
                    body=new byte[length];
                    int offset=count-end;
                    Buffer.BlockCopy(header,end,body,0,offset);
                    while(offset<length){
                        if(time.ElapsedMilliseconds>3500)return;
                        int got=stream.Read(body,offset,length-offset);
                        if(got==0)return;
                        offset+=got;
                    }
                    if(!pages){Reply(stream,"403 Forbidden");return;}
                }
                string path=req[1];
                if(req[0]=="GET" && path=="/"){Reply(stream,"200 OK","text/html; charset=utf-8",page);return;}
                if (!fields.TryGetValue("X-Dock-Key",out auth) || auth!=Key || closed)
                {Reply(stream,"403 Forbidden");return;}
                if(pages){
                    string mime;
                    if(length<2 || !fields.TryGetValue("Content-Type",out mime) ||
                        !mime.Split(';')[0].Trim().Equals("application/json",StringComparison.OrdinalIgnoreCase))
                    {Reply(stream,"400 Bad Request");return;}
                    int result=SaveDashboard(DashboardLayout.Parse(body));
                    if(result>0)Reply(stream,"200 OK","text/plain",Encoding.ASCII.GetBytes(result.ToString(CultureInfo.InvariantCulture)));
                    else Reply(stream,result==-2?"400 Bad Request":result==-1?"409 Conflict":"500 Internal Server Error");
                    return;
                }
                if(req[0]=="GET" && path=="/state"){
                    bool first=!HasClient;
                    lastClient=Environment.TickCount;
                    if(first)update.Set();
                    Reply(stream,"200 OK","application/json; charset=utf-8",Snapshot());return;
                }
                if(req[0]=="POST" && path.StartsWith("/layout/",StringComparison.Ordinal)){
                    int mask;
                    if(!ParseLayout(path.Substring(8),out mask)) {Reply(stream,"400 Bad Request");return;}
                    Reply(stream,SetLayout(mask)?"204 No Content":"500 Internal Server Error");return;
                }
                if(req[0]=="GET" && path=="/cover"){
                    byte[] image; lock(stateLock) image=current.Cover;
                    if(image!=null && image.Length>12)
                    {
                        string kind=(image[0]==255 && image[1]==216)?"image/jpeg":
                            (image[0]==137 && image[1]==80)?"image/png":
                            Encoding.ASCII.GetString(image,8,4)=="WEBP"?"image/webp":null;
                        if(kind!=null){Reply(stream,"200 OK",kind,image);return;}
                    }
                }
                if(req[0]=="POST" && path.StartsWith("/cmd/",StringComparison.Ordinal) &&
                    fields.TryGetValue("X-Dock-Track",out track))
                {
                    Reply(stream,RunCommand(path.Substring(5),track)?"204 No Content":"409 Conflict");return;
                }
                Reply(stream,"404 Not Found");
            }
        }

        private static void Reply(NetworkStream s,string code,string type="text/plain",byte[] bytes=null)
        {
            string response="HTTP/1.1 "+code+"\r\nContent-Type: "+type+
                "\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff"+
                "\r\nContent-Security-Policy: default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline';"+
                " connect-src 'self'; img-src blob: data:; frame-ancestors 'none'; base-uri 'none'; form-action 'none'"+
                "\r\nConnection: close\r\nContent-Length: "+(bytes==null?0:bytes.Length)+"\r\n\r\n";
            byte[] head=Encoding.ASCII.GetBytes(response);s.Write(head,0,head.Length);
            if (bytes!=null) s.Write(bytes,0,bytes.Length);
        }
    }
}
