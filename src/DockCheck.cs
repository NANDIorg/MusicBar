using System;
using System.Threading;
using System.Net;
using System.IO;
using System.Text;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace MusicBar {
 internal static class DockCheck {
    static void Check(bool state,string msg) {
       if(!state)throw new Exception(msg);
       Console.WriteLine("OK "+msg);
    }
    static byte[] Get(DockServer server,string path,bool includeKey=true,int code=200,bool post=false) {
        var u = new Uri("http://127.0.0.1:"+server.Port+path);
        var req=(HttpWebRequest)WebRequest.Create(u);
        req.Proxy=null;
        if(includeKey)req.Headers.Add("X-Dock-Key",server.Key);
        if(post){
            req.Method="POST"; req.ContentLength=0;
            if(path.StartsWith("/cmd/"))req.Headers.Add("X-Dock-Track","-1");
        }
        req.Timeout=5000;
        HttpWebResponse resp;
        try {resp=(HttpWebResponse)req.GetResponse();}catch(WebException e){resp=(HttpWebResponse)e.Response;if(resp==null)throw;}
        using(resp){
            Check((int)resp.StatusCode==code,path+" "+(int)resp.StatusCode);
            using (var buffer=new MemoryStream()){resp.GetResponseStream().CopyTo(buffer);return buffer.ToArray();}
        }
    }
    static int ReadLayout(DockServer server) {
        string json=Encoding.UTF8.GetString(Get(server,"/state"));
        return (int)new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(json)["layout"];
    }
    static void LayoutCheck(string directory) {
        string file=Path.Combine(directory,"dock-layout.txt");
        using(var server=new DockServer(directory,sample:false)) {
            Check(ReadLayout(server)==2047 && !File.Exists(file),"default dashboard needs no settings file");
            Get(server,"/layout/1",false,403,true);
            Get(server,"/layout/1",true,404);
            foreach(string value in new[]{"","0","64","1024","2048","-1","1.5","other"})
                Get(server,"/layout/"+value,true,400,true);
            Check(!server.SetLayout(0) && !server.SetLayout(2049) && !server.SetLayout(1984) &&
                server.Layout==2047 && !File.Exists(file),"invalid layouts change nothing");
            Get(server,"/layout/4",true,204,true);
            Check(server.Layout==4 && File.ReadAllText(file)=="4","temperature alone, posted without a track");
            Check(server.SetLayout(32) && ReadLayout(server)==32,"desktop change visible to phone");
            using(File.Open(file,FileMode.Open,FileAccess.Read,FileShare.None)) {
                Get(server,"/layout/3",true,500,true);
                Check(server.Layout==32,"write failure keeps current layout");
            }
            Check(File.ReadAllText(file)=="32" && Directory.GetFiles(directory).Length==1,
                "write failure leaves only the original file");
        }
        using(var server=new DockServer(directory,sample:false)) {
            Check(ReadLayout(server)==32,"layout survives restart");
            bool saved=false;
            var other=new Thread(new ThreadStart(delegate {saved=server.SetLayout(1);}));
            other.Start();
            Get(server,"/layout/2",true,204,true);
            other.Join();
            Check(saved && (server.Layout==1 || server.Layout==2) && File.ReadAllText(file)==server.Layout.ToString(),
                "concurrent phone and desktop writes agree with disk");
        }
        File.WriteAllText(file,"broken");
        using(var server=new DockServer(directory,sample:false)) {
            Check(server.Layout==2047 && server.SetLayout(2047) && File.ReadAllText(file)=="2047",
                "corrupt layout falls back to all widgets and can be repaired");
        }
    }
    static void EditorCheck(Window w, DockServer server) {
        new LayoutEditor(w,server);
        Action<string> click=name=>((Button)w.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var save=(Button)w.FindName("SaveLayout");
        var page=(Grid)w.FindName("LayoutPage");
        var boxes=((Panel)w.FindName("MusicOptions")).Children;
        var metrics=((Panel)w.FindName("MetricsOptions")).Children;
        click("Customize");
        Check(page.Visibility==Visibility.Visible && boxes.Count==5 && metrics.Count==6,"eleven display switches");
        Render(w,"dock-settings.png");
        click("ShowMusic");
        Check(((CheckBox)boxes[1]).IsEnabled && ((CheckBox)metrics[0]).IsChecked==false,"music only");
        var player=(CheckBox)boxes[0];
        player.IsChecked=false;
        player.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        Check(!save.IsEnabled && !((CheckBox)boxes[1]).IsEnabled,"empty dashboard disabled");
        click("CancelLayout");
        Check(page.Visibility==Visibility.Collapsed && server.Layout==2047,"cancel discards draft");
        click("Customize");
        click("ShowMetrics");
        click("SaveLayout");
        Check(ReadLayout(server)==1055,"desktop preset reaches connected browser");
        Get(server,"/layout/4",true,204,true);
        click("Customize");
        Check(((CheckBox)metrics[2]).IsChecked==true && ((CheckBox)metrics[1]).IsChecked==false &&
            player.IsChecked==false,"desktop editor reads phone selection");
        click("ShowAll");
        click("SaveLayout");
        Check(server.Layout==DockServer.AllWidgets,"display defaults restored");
    }
    static void Render(Window w, string filename) {
        var g=(FrameworkElement)w.Content;
        int width=(int)w.Width-16, height=(int)w.Height-39;
        g.Measure(new Size(width,height));g.Arrange(new Rect(0,0,width,height));g.UpdateLayout();
        var r=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        r.Render(g);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(r));
        using(var f=File.Create(filename))png.Save(f);
    }
    static void PickerCheck(Window w, bool live) {
        string frame="device {\n  serial: \"TEST\"\n  state: DEVICE\n  connection_type: USB\n  transport_id: 3\n}\n";
        using(var stream=new MemoryStream(Encoding.ASCII.GetBytes(frame.Length.ToString("X4")+frame.Replace("\n","\r\n")+"0000")))
            Check(DockUsb.ReadFrame(stream)==frame && DockUsb.ReadFrame(stream)=="","Windows ADB CRLF preserves frame boundaries");
        var picker=new PhonePicker(w);
        var info=(TextBlock)w.FindName("Info");
        var list=(ListBox)w.FindName("Devices");
        var open=(Button)w.FindName("Usb");
        info.Text="Ожидание подключения   ·   Играет музыка";
        var a=new UsbDevice("4","TEST-A","SM-A556E","device",55);
        var b=new UsbDevice("7","TEST-B","Pixel_7a","device",55);
        var c=new UsbDevice("9","TEST-C","","unauthorized",55);
        var wp=new List<WindowsPhone>{new WindowsPhone{Model="S25 Ultra",Serial="test-c"}};
        picker.ShowDevices(new List<UsbDevice>(),"");
        Check(!open.IsEnabled && picker.Selected==null,"no phone disables open");
        Render(w,"dock-empty.png");
        picker.ShowDevices(PhonePicker.Merge(new List<UsbDevice>(),wp),"");
        Check(!open.IsEnabled && picker.Selected.NeedsDebug,"Windows-only device is visible without ADB");
        Render(w,"dock-windows.png");
        picker.ShowDevices(PhonePicker.Merge(new List<UsbDevice>{c},wp),"");
        Check(list.Items.Count==1 && picker.Selected.Waiting && !open.IsEnabled,"matched waiting phone, no duplicate");
        var ready=new UsbDevice("9","TEST-C","SM_S938B","DEVICE",55);
        picker.ShowDevices(PhonePicker.Merge(new List<UsbDevice>{ready},wp),"");
        Check(open.IsEnabled && picker.Selected.Same(ready),"permission enables open");
        picker.ShowDevices(PhonePicker.Merge(new List<UsbDevice>{a,b,c},wp),"");
        Check(picker.Selected==null && !open.IsEnabled,"multiple devices require explicit choice");
        list.SelectedIndex=1;
        Check(open.IsEnabled && picker.Selected.Same(b),"second row chosen");
        Render(w,"dock-window.png");
        picker.ShowDevices(new List<UsbDevice>{b,a},"");
        Check(picker.Selected.Same(b),"selection survives sorting");
        picker.ShowDevices(new List<UsbDevice>{a},"");
        Check(picker.Selected==null && !open.IsEnabled,"unplug does not select a different phone");
        picker.ShowDevices(new List<UsbDevice>(),"");
        if(!live) return;
        var usb=new DockUsb();
        var got=new ManualResetEvent(false);
        List<UsbDevice> current=null;
        string problem="";
        try {
            usb.StartWatch((rows,error)=>{current=rows;problem=error;got.Set();});
            Check(got.WaitOne(12000) && problem=="","real adb watcher snapshot");
            var windows=DockWindowsPhones.Scan();
            var merged=PhonePicker.Merge(current,windows);
            var direct=usb.Devices();
            Console.WriteLine("Live ADB stream={0} list={1} MTP={2} merged={3}",current.Count,direct.Count,windows.Count,merged.Count);
            foreach(var d in merged)Console.WriteLine("USB row {0} status {1}",d.Number,d.State);
            Check(current.Count==direct.Count,"USB count matches current adb list");
            foreach(var d in current)Check(direct.Exists(x=>x.Same(d)),"transport matches current server");
            picker.ShowDevices(merged,problem);
            Render(w,"dock-live.png");
            got.Reset();usb.Refresh();
            Check(got.WaitOne(10000) && problem=="","real adb watcher refreshed");
        } finally {usb.StopWatch();}
    }
    [STAThread] public static int Main(string[] args){
      string directory=Path.GetFullPath(Path.Combine("test-profile","layout-"+Guid.NewGuid().ToString("N")));
      try{
        LayoutCheck(directory);
        if(Array.IndexOf(args,"--layout-only")>=0)return 0;
        var app=new Application();
        var w=DockApp.CreateWindow();
        PickerCheck(w,Array.IndexOf(args,"--usb")>=0);
        using(var server=new DockServer(directory)){
            EditorCheck(w,server);
            Check(server.Key.Length==48 && server.Port>0,"local session");
            string page=Encoding.UTF8.GetString(Get(server,"/",false));
            Check(!page.Contains(server.Key)&&page.Contains("MusicBar"),"page loaded without key");
            Get(server,"/state",false,403);
            Get(server,"/state");
            // Use an unnamed event so this check cannot wake a live Dock instance.
            string session=server.Url;
            w.ShowActivated=false;
            w.ShowInTaskbar=false;
            w.Opacity=0;
            using(var reopen=new EventWaitHandle(false,EventResetMode.AutoReset))
            using(var tray=new DockTray(app,w,reopen)){
                w.Show();
                w.Close();
                Check(!w.IsVisible && app.ShutdownMode==ShutdownMode.OnExplicitShutdown,"close to tray");
                Thread.Sleep(3400);
                Get(server,"/state");
                Check(server.Url==session && server.HasClient,"same server and credentials while hidden");
                tray.Show();
                Check(w.IsVisible && server.Url==session,"restore existing session");
                w.Close();
            }
            var data=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(Encoding.UTF8.GetString(Get(server,"/state")));
            var points=(System.Collections.ArrayList)data["points"];
            Check(points.Count>=2,"metrics stream");
            var p=(Dictionary<string,object>)points[points.Count-1];
            Console.WriteLine("CPU={0} RAM={1} GPU={2} Temp={3} VRAM={4}",p["cpu"],p["ram"],p["gpu"],p["temp"],p["vram"]);
            Console.WriteLine("Music={0} Like status available={1} Volume available={2}",data["available"],data["liked"]!=null,(int)data["volume"]>=0);
            if((int)data["art"]!=0) Check(Get(server,"/cover").Length>24,"album art");
            Get(server,"/cmd/no-action",true,409,true);
            Check(server.HasClient,"active client indicator");
            if(args.Length>=1 && File.Exists(args[0])){
              var psi=new System.Diagnostics.ProcessStartInfo(args[0],
                "--headless --disable-gpu --disable-background-networking --no-first-run --disable-extensions --user-data-dir=\""+Path.GetFullPath("test-profile")+"\" --window-size=780,360 --virtual-time-budget=1400 --dump-dom "+server.Url);
              psi.UseShellExecute=false;psi.CreateNoWindow=true;psi.RedirectStandardOutput=true;psi.RedirectStandardError=true;
              psi.StandardOutputEncoding=Encoding.UTF8;
              using(var process=System.Diagnostics.Process.Start(psi)){
                 var pageTask=process.StandardOutput.ReadToEndAsync();
                 var diagnostics=process.StandardError.ReadToEndAsync();
                 if(!process.WaitForExit(13000)){process.Kill();throw new Exception("Test browser timed out");}
                 string dom=pageTask.Result;
                 Check(dom.Contains("id=\"status\">ПК подключён</span>"),"browser receives metrics");
                 Check(dom.Contains("src=\"blob:http://127.0.0.1:") || (int)data["art"]==0,"cover rendered");
                 Check(!dom.Contains(server.Key),"no key displayed");
                 diagnostics.Wait();
              }
            }
        }
        Console.WriteLine("OK stopped");return 0;
      }catch(Exception e){Console.WriteLine(e);return 1;}
      finally {
        try {
            if(Directory.Exists(directory)) {
                File.Delete(Path.Combine(directory,"dock-layout.txt"));
                Directory.Delete(directory);
            }
        } catch(IOException) {} catch(UnauthorizedAccessException) {}
      }
    }
 }
}
