using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace MusicBar
{
    internal static class PickerTests
    {
        static readonly string root=AppDomain.CurrentDomain.BaseDirectory;
        // Always refer to the mock compiled in this folder. Never search PATH.
        static readonly string mock=Path.Combine(root,"adb.exe");
        static readonly string key=new string('b',48);
        const int port=55331;
        const string first="TEST_USB1       device product:a55x model:SM-A556E device:a55x transport_id:5";
        const string second="TEST_USB2       device usb:1-1 product:lynx model:Pixel_7a device:lynx transport_id:27";
        const string third="TEST_USB3       device product:lynx model:Pixel_7a device:lynx transport_id:50";
        const string pending="TEST_USB4       unauthorized transport_id:68";
        const string offline="TEST_USB5       offline transport_id:87";
        const string emulator="emulator-5554   device product:sdk_phone model:Emulated device:sdk transport_id:93";
        const string network="192.0.2.1:5555 device product:phone model:TestWiFi device:wireless transport_id:94";
        const string mdns="adb-TEST_WIFI-abc._adb-tls-connect._tcp device model:TestWiFi transport_id:95";
        const string foreign="UsbFfs tcp:3333 tcp:3333\r\n";
        const string portConflict="UsbFfs tcp:55331 tcp:65500\r\n";
        static int count;

        static string Read(string name){return File.Exists(name+".txt")?File.ReadAllText(name+".txt"):"";}
        static void Set(string name,string body){File.WriteAllText(name+".txt",body);}
        static void Devices(params string[] data){File.WriteAllLines("devices.txt",data);}
        static void Expect(bool ok,string name)
        {
            string unexpected=Read("invalid");
            if(!ok||unexpected.Length>0)throw new Exception(name+"\n"+unexpected+"\nActions:\n"+Read("events")+"\nCalls:\n"+Read("calls"));
            Console.WriteLine("OK "+name);++count;
        }
        static void Clear(){Set("events","");Set("calls","");}
        static string[] Events(){return File.ReadAllLines("events.txt");}

        static string DeviceFrame(string serial,string id,string state,string kind,string model)
        {
            return "device {\n  serial: \""+serial+"\"\n  state: "+state+"\n  connection_type: "+kind+
                "\n  transport_id: "+id+"\n  model: \""+model+"\"\n}\n";
        }

        static byte[] Frame(string value)
        {
            byte[] data=Encoding.UTF8.GetBytes(value);
            return Encoding.ASCII.GetBytes(data.Length.ToString("X4")).Concat(data).ToArray();
        }

        static void Watch(UsbDevice secondDevice)
        {
            string phone=DeviceFrame("TEST_USB2","27","DEVICE","USB","Pixel_7a");
            string pendingPhone=DeviceFrame("TEST_USB4","68","UNAUTHORIZED","USB","Пример");
            string ignored=DeviceFrame("192.0.2.1:5555","94","DEVICE","SOCKET","WiFi")+
                DeviceFrame("emulator-5554","93","DEVICE","LOCAL","VM")+
                DeviceFrame("BAD_ID","0","DEVICE","USB","NoId")+
                DeviceFrame("BAD_TEXT","27x","DEVICE","USB","Bad");
            var parsed=DockUsb.ParseSnapshot(ignored+phone+pendingPhone,secondDevice.Stamp);
            Expect(parsed.Count==2 && parsed[0].Same(secondDevice) && parsed[1].Waiting &&
                parsed[1].Model=="Пример","USB snapshot matches legacy identity and excludes other connections");
            Expect(!DockUsb.ParseSnapshot(phone,secondDevice.Stamp+1).Single().Same(secondDevice),
                "server restart invalidates old snapshot identity");
            bool truncated=false;
            try { DockUsb.ReadFrame(new MemoryStream(Encoding.ASCII.GetBytes("0010xx"))); }
            catch(EndOfStreamException){truncated=true;}
            Expect(truncated,"truncated frame rejected");

            var panels=new BlockingCollection<List<UsbDevice>>();
            var usb=new DockUsb(mock);
            File.WriteAllBytes("snapshots.bin",Frame("").Concat(Frame(ignored+pendingPhone))
                .Concat(Frame(phone)).Concat(Frame("")).ToArray());
            try
            {
                usb.StartWatch((snapshot,error)=>panels.Add(String.IsNullOrEmpty(error)?snapshot:null));
                List<UsbDevice> list;
                Expect(panels.TryTake(out list,4000) && list!=null && list.Count==0,"live empty frame");
                Expect(panels.TryTake(out list,4000) && list!=null && list.Count==1 && list[0].Waiting &&
                    list[0].Model=="Пример","live unauthorized phone, UTF-8 byte length");
                Expect(panels.TryTake(out list,4000) && list!=null && list.Count==1 && list[0].Ready &&
                    list[0].Same(secondDevice),"live new phone appears");
                Expect(panels.TryTake(out list,4000) && list!=null && list.Count==0,"unplug clears live list");
                File.WriteAllBytes("snapshots.bin",new byte[0]);
                usb.Refresh();
                Expect(panels.TryTake(out list,4000) && list!=null && list.Count==5 &&
                    list.Any(d=>d.Same(secondDevice)),"refresh falls back when --proto-text is unsupported");
            }
            finally { usb.StopWatch(); }
            Expect(Events().Length==0,"watching never opens a browser or modifies mappings");
        }

        static void TestWake(DockUsb usb, UsbDevice a, UsbDevice b, UsbDevice no, UsbDevice off)
        {
            Clear();
            Set("wake","ok");
            Set("guard","hidden");
            usb.Wake(null);usb.Wake(no);usb.Wake(off);
            usb.Wake(new UsbDevice(b.Id,b.Serial,b.Model,"device",b.Stamp+1));
            usb.Wake(new UsbDevice(b.Id,"WRONG_PHONE",b.Model,"device",b.Stamp));
            usb.Wake(new UsbDevice("27x",b.Serial,b.Model,"device",b.Stamp));
            usb.Connect(no,port,key,true);usb.Connect(off,port,key,true);
            usb.Connect(a,port,"bad",true);
            Expect(Events().Length==0,"missing, offline, unauthorized, stale or invalid selection cannot wake a phone");
            string status=usb.Wake(b);
            Expect(Events().SequenceEqual(new[]{"wake 27"}) && !status.Contains(key) &&
                File.ReadAllLines("calls.txt").All(s=>s=="devices -l"||s=="-t 27 shell input keyevent KEYCODE_WAKEUP"||
                    s=="-t 27 shell dumpsys window policy"),
                "wake targets only the selected USB transport without launching or toggling power");
            foreach(var guard in new[]{"secure","ambiguous","missing","partial","conflict","unknown","error"})
            {
                Clear();
                Set("guard",guard);
                status=usb.Wake(a);
                Expect(Events().SequenceEqual(new[]{"wake 5"}) && status.Contains("разблокируйте") &&
                    !status.Contains("DO_NOT_LOG"),"wake only for "+guard+" keyguard state");
            }
            foreach(var guard in new[]{"refused","stays"})
            {
                Clear();
                Set("guard",guard);
                status=usb.Wake(a);
                Expect(Events().SequenceEqual(new[]{"wake 5","dismiss 5"}) && status.Contains("разблокируйте"),
                    "dismiss not assumed successful when "+guard);
            }
            Clear();
            Set("guard","swipe");
            status=usb.Wake(a);
            Expect(Events().SequenceEqual(new[]{"wake 5","dismiss 5"}) && status.Contains("готов") &&
                File.ReadAllLines("calls.txt").Count(s=>s=="-t 5 shell dumpsys window policy")==2,
                "successful A55 wake confirms keyguard actually disappeared");
            Clear();
            Set("guard","replacement");
            usb.Wake(a);
            Expect(Events().SequenceEqual(new[]{"wake 5"}),"phone replaced after keyguard check is never dismissed");
            Devices(first,second,third,pending,offline,emulator,network,mdns);
            Set("guard","swipe");
            Clear();
            usb.Connect(a,port,key,true);
            Expect(Events().SequenceEqual(new[]{"create 5","wake 5","dismiss 5","open 5"}),"A55 wakes before browser launch");
            Clear();
            Set("guard","secure");
            usb.Connect(a,port,key,true);
            Expect(Events().SequenceEqual(new[]{"wake 5","open 5"}),"secure keyguard left alone when sending panel link");
            Clear();
            Set("wake","unsupported");
            status=usb.Connect(a,port,key,true);
            Expect(Events().SequenceEqual(new[]{"wake 5","open 5"}) && status.Contains("вручную"),
                "unsupported wake still opens the panel on the selected device");
            Clear();
            Set("wake","denied");
            status=usb.Connect(a,port,key,true);
            Expect(Events().SequenceEqual(new[]{"wake 5","open 5"}) && status.Contains("вручную"),
                "wake permission failure with zero exit code still launches the browser");
            Clear();
            Set("wake","replaced");
            usb.Connect(a,port,key,true);
            Expect(Events().SequenceEqual(new[]{"wake 5"}),"replacement during wake does not receive session URL or cleanup");
            Set("rules-5",foreign);
            Devices(first,second,third,pending,offline,emulator,network,mdns);
            Set("wake","ok");
            Clear();
        }

        static void TestAndroidApp(DockUsb usb, UsbDevice a, UsbDevice b)
        {
            Clear();
            Set("app-5","installed");
            Set("guard","swipe");
            string status=usb.Connect(a,port,key,true);
            Expect(Events().SequenceEqual(new[]{"create 5","wake 5","dismiss 5","app 5"}) &&
                Read("calls").Contains("-t 5 shell pm path --user current org.nandiorg.musicbar") &&
                !status.Contains(key) && status.Contains("MusicBar") && !status.Contains("браузер"),
                "selected A55 opens the installed app via stdin after wake and swipe-only dismissal");
            Clear();
            Set("app-5","running");
            status=usb.Connect(a,port,key);
            Expect(Events().SequenceEqual(new[]{"app 5"}) && status.Contains("MusicBar") && !status.Contains(key),
                "delivery to the running app reuses the tunnel without also launching the browser");
            Clear();
            status=usb.Connect(b,port,key);
            Expect(Events().SequenceEqual(new[]{"remove 5","create 27","open 27"}) &&
                Read("calls").Contains("-t 27 shell pm path --user current org.nandiorg.musicbar") &&
                status.Contains("браузер") && !status.Contains(key),
                "app presence is checked on each selected phone");
            usb.Disconnect();
            foreach(var mode in new[]{"unsupported","unknown","missing-activity","denied","failed"})
            {
                Clear();
                Set("app-5",mode);
                status=usb.Connect(a,port,key);
                var expected=mode=="unsupported"||mode=="unknown" ? new[]{"create 5","open 5"} :
                    new[]{"create 5","app 5","open 5"};
                Expect(Events().SequenceEqual(expected) && status.Contains("браузер") && !status.Contains(key),
                    "browser fallback with private session key on "+mode);
                usb.Disconnect();
            }
            Clear();
            Set("badbrowser","on");
            status=usb.Connect(a,port,key);
            Expect(Events().SequenceEqual(new[]{"create 5","app 5","failed 5","remove 5"}) &&
                Read("rules-5")==foreign && !status.Contains(key),"both launches failed, remove only our new reverse");
            Set("badbrowser","off");
            foreach(var mode in new[]{"replace-probe","replace-launch"})
            {
                Clear();
                Set("app-5",mode);
                status=usb.Connect(a,port,key);
                var expected=mode=="replace-probe" ? new[]{"create 5"} : new[]{"create 5","app 5"};
                Expect(Events().SequenceEqual(expected) && status.Contains("отключён") && !status.Contains(key),
                    "replacement receives neither session key nor cleanup on "+mode);
                Set("rules-5",foreign);
                Devices(first,second,third,pending,offline,emulator,network,mdns);
            }
            Set("app-5","absent");
            Clear();
        }

        static void Run()
        {
            Set("invalid","");Clear();
            Set("rules-5",foreign);Set("rules-27",foreign);Set("rules-50",foreign);
            Set("app-5","absent");Set("app-27","absent");Set("app-50","absent");
            Set("badbrowser","off");
            var usb=new DockUsb(mock);
            Devices();
            Expect(usb.Devices().Count==0,"empty device list");
            Devices(first,second,third,pending,offline,emulator,network,mdns);
            var all=usb.Devices();
            Console.WriteLine(String.Join(", ",all.Select(d=>d.Id+" "+d.Model+" "+d.State)));
            Expect(all.Count==5 && all.All(d=>new[]{"5","27","50","68","87"}.Contains(d.Id)),"only USB devices including Windows rows");
            var a=all.Single(d=>d.Id=="5");
            var b=all.Single(d=>d.Id=="27");
            var c=all.Single(d=>d.Id=="50");
            Expect(a.Ready && b.Ready && c.Ready && b.Model==c.Model && b.Id!=c.Id,"identical names, separate transport IDs");
            var no=all.Single(d=>d.Id=="68");var off=all.Single(d=>d.Id=="87");
            Expect(!no.Ready && !off.Ready && no.State=="unauthorized" && off.State=="offline","unauthorized/offline visible but unavailable");
            Watch(b);
            TestWake(usb,a,b,no,off);
            TestAndroidApp(usb,a,b);
            usb.Connect(b,port,"bad");
            usb.Connect(b,65536,key);
            Expect(Events().Length==0,"invalid port or key never opens a channel");
            usb.Connect(no,port,key);usb.Connect(off,port,key);
            Expect(Events().Length==0,"unavailable devices never open a panel");
            Clear();
            string status=usb.Connect(b,port,key);
            Console.WriteLine("Initial connect: "+status);
            Expect(!status.Contains(key) && Events().SequenceEqual(new[]{"create 27","open 27"}),"select the second phone, URL via stdin");
            Expect(File.ReadAllLines("calls.txt").All(s=>s=="devices -l"||s.StartsWith("-t 27 ")),"no commands to other phones");
            Clear();
            usb.Connect(b,port,key);
            Expect(Events().SequenceEqual(new[]{"open 27"}),"reconnect reuses own reverse");
            Clear();
            usb.Connect(c,port,key);
            var changes=Events();
            Expect(changes.Length==3 && changes.Contains("remove 27") && changes.Contains("create 50")
                && changes.Last()=="open 50" && Read("rules-27")==foreign,"switch to identical model releases only old mapping");
            Clear();
            usb.Disconnect();usb.Disconnect();
            Expect(Events().SequenceEqual(new[]{"remove 50"}) && Read("rules-50")==foreign,"idempotent disconnect preserves unrelated rules");
            Clear();
            Devices(first,third,second.Replace("transport_id:27","transport_id:22"));
            usb.Connect(b,port,key);
            Expect(Events().Length==0,"reconnected phone with new transport ID must be reselected");
            Devices(first,third,second.Replace("TEST_USB2","TEST_SPARE"));
            usb.Connect(b,port,key);
            Expect(Events().Length==0,"reused transport ID does not target a replacement phone");
            Devices(first,third);
            usb.Connect(b,port,key);
            Expect(Events().Length==0,"unplugged phone never falls back to another one");
            Devices(first,second.Replace("device usb:1-1","offline usb:1-1"),third);
            usb.Connect(b,port,key);
            Expect(Events().Length==0,"previously ready phone became offline");
            Devices(first,second,third);
            Set("rules-5",foreign+portConflict);
            usb.Connect(a,port,key);usb.Disconnect();
            Expect(Events().Length==0 && Read("rules-5")==foreign+portConflict,"existing foreign port conflict left intact");
            Set("rules-5",foreign);
            Set("badbrowser","on");
            usb.Connect(a,port,key);usb.Disconnect();
            Set("badbrowser","off");
            Expect(Events().SequenceEqual(new[]{"create 5","failed 5","remove 5"}) && Read("rules-5")==foreign,
                "failed browser launch cleans only its own mapping");
            Clear();
            usb.Connect(b,port,key);
            Devices(first,third,second.Replace("TEST_USB2","TEST_SPARE"));
            Clear();
            usb.Disconnect();
            Expect(Events().Length==0,"disconnect does not remove a replacement phone's reverse");
            Console.WriteLine("Passed "+count+" USB picker checks.");
        }

        static int Main()
        {
            Directory.SetCurrentDirectory(root);
            var spec=new ProcessStartInfo(mock,"--offline-picker-server"){
                WorkingDirectory=root, UseShellExecute=false, CreateNoWindow=true,
                RedirectStandardInput=true,RedirectStandardOutput=true
            };
            using (var server=Process.Start(spec))
            {
                try
                {
                    if(server.StandardOutput.ReadLine()!="mock ready")throw new Exception("Test helper failed");
                    Run();return 0;
                }
                catch(Exception e){Console.Error.WriteLine(e);return 1;}
                finally {server.StandardInput.Close();server.WaitForExit(2000);}
            }
        }
    }
}
