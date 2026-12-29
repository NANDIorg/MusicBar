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
using System.Windows.Automation;
using System.Windows.Automation.Provider;
namespace MusicBar {
 internal static class DockCheck {
    static void Check(bool state,string msg) {
       if(!state)throw new Exception(msg);
       Console.WriteLine("OK "+msg);
    }
    static byte[] Get(DockServer server,string path,bool includeKey=true,int code=200,bool post=false,
        string body=null,string mediaType="application/json") {
        var u = new Uri("http://127.0.0.1:"+server.Port+path);
        var req=(HttpWebRequest)WebRequest.Create(u);
        req.Proxy=null;
        if(includeKey)req.Headers.Add("X-Dock-Key",server.Key);
        if(post){
            req.Method="POST"; req.ContentLength=0;
            if(path.StartsWith("/cmd/"))req.Headers.Add("X-Dock-Track","-1");
            if(body!=null) {
                var bytes=Encoding.UTF8.GetBytes(body);
                req.ServicePoint.Expect100Continue=false;
                req.ContentType=mediaType;
                req.ContentLength=bytes.Length;
                using(var output=req.GetRequestStream())output.Write(bytes,0,bytes.Length);
            }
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
    static void DashboardCheck(string directory) {
        string file=Path.Combine(directory,"pages.json");
        var json=new JavaScriptSerializer();
        using(var s=new DockServer(directory,false)) {
            var fresh=s.GetDashboard();
            Check(fresh.pages.Count==4 && fresh.revision==0 && !File.Exists(file) &&
                Encoding.UTF8.GetString(Get(s,"/state")).Contains("\"dashboard\":null"),"first connection can import Android pages");
            fresh.pages[0].name="Первый экран";
            string input=json.Serialize(fresh);
            Get(s,"/pages",false,403,true,input);
            Get(s,"/pages",true,404);
            Get(s,"/pages",true,400,true,input,"text/html");
            Get(s,"/cmd/like",true,403,true,input);
            foreach(var bad in new []{"{}","{","null",input.Replace("player","unknown"),
                input.Replace("\"cpu\"","\"cpu\",\"cpu\""),input.Replace("Первый экран","   "),
                input.Replace("\"revision\":0","\"revision\":-2"),input.Replace("\"version\":1","\"version\":\"1\""),
                input.Replace("\"pages\":","\"active\":0,\"pages\":")})
                Get(s,"/pages",true,400,true,bad);
            Check(!File.Exists(file),"malformed input does not save a layout");
            Check(Encoding.ASCII.GetString(Get(s,"/pages",true,200,true,input))=="1","phone sends full dashboard to desktop");
            Get(s,"/pages",true,409,true,input);
            var draft=s.GetDashboard();
            Check(draft.revision==1 && draft.pages[0].name=="Первый экран","first phone revision");
            draft.pages[0].widgets.RemoveAt(0);
            Check(s.GetDashboard().pages[0].widgets.Count==4,"an unsaved edit cannot change the active page");
            draft.pages.Reverse();
            Check(s.SaveDashboard(draft)==2 && s.SaveDashboard(draft)==-1,"reject stale desktop edits");
            draft.pages.Clear();
            var state=json.Deserialize<Dictionary<string,object>>(Encoding.UTF8.GetString(Get(s,"/state")));
            var shared=json.Deserialize<DashboardLayout>(json.Serialize(state["dashboard"]));
            Check(shared.revision==2 && shared.pages[0].widgets[0]=="clock" && shared.pages[3].widgets.Count==3,
                "phone receives desktop order and widgets");
            using(File.Open(file,FileMode.Open,FileAccess.Read,FileShare.None)) {
                Check(s.SaveDashboard(shared)==0 && s.GetDashboard().revision==2,"failed dashboard save is atomic");
            }
        }
        using(var s=new DockServer(directory,false)) {
            Check(s.GetDashboard().revision==2 && s.GetDashboard().pages[3].name=="Первый экран",
                "dashboard survives restart");
            var a=s.GetDashboard();
            a.pages[0].widgets.Clear();
            Check(s.SaveDashboard(a)==-2,"require at least one widget");
            a=s.GetDashboard();
            while(a.pages.Count<=12)a.pages.Add(a.pages[0]);
            Check(s.SaveDashboard(a)==-2,"page limit enforced");
        }
        File.WriteAllText(file,"broken");
        using(var s=new DockServer(directory,false))Check(s.GetDashboard().revision==0,"bad file permits a new import");
        File.Delete(file);
    }
    static void OptionsCheck(string directory) {
        string file=Path.Combine(directory,"desktop.ini");
        var defaults=new DesktopOptions(directory);
        Check(defaults.ShowBar && defaults.WakeId=="" && !defaults.OpenPanel && !File.Exists(file),
            "new installation only shows the player");
        var phone=new UsbDevice("2","TEST-A","Galaxy A55 5G","device",111);
        var other=new UsbDevice("3","TEST-B",phone.Model,"device",111);
        string id=DesktopOptions.PhoneId(phone.Serial);
        Check(id.Length==64 && id==DesktopOptions.PhoneId("test-a") &&
            DesktopOptions.PhoneId("unknown")=="" && DesktopOptions.PhoneId("(no serial number)")=="" &&
            DesktopOptions.PhoneId("")=="","persistent device identity requires a real serial");
        Check(defaults.Save(false,id,true) && !File.ReadAllText(file).Contains(phone.Serial),
            "only a digest is stored for the selected phone");
        var restored=new DesktopOptions(directory);
        Check(!restored.ShowBar && restored.WakeId==id && restored.OpenPanel,"desktop switches survive restart");
        var start=new StartupPhone(restored);
        Check(start.Take(new List<UsbDevice>{other})==null &&
            start.Take(new List<UsbDevice>{new UsbDevice("1",phone.Serial,phone.Model,"unauthorized",12)})==null &&
            start.Take(new List<UsbDevice>{new UsbDevice("1",phone.Serial,phone.Model,"device",0)})==null &&
            start.Take(new List<UsbDevice>{phone,phone})==null,"skip wrong, untrusted, stale or ambiguous phones");
        Check(start.Take(new List<UsbDevice>{other,phone})==phone &&
            start.Take(new List<UsbDevice>{phone})==null,"wake the saved USB phone exactly once");
        var canceled=new StartupPhone(restored);
        canceled.Cancel();
        Check(canceled.Take(new List<UsbDevice>{phone})==null,"manual activation cancels automatic wake");
        Check(new StartupPhone(restored,0).Take(new List<UsbDevice>{phone})==null,
            "a later cable connection cannot unlock a phone");
        Check(!restored.Save(true,"bad",true) && restored.WakeId==id,"bad identity cannot replace saved phone");
        Check(restored.Save(false,"",true) && !new DesktopOptions(directory).OpenPanel,
            "forgetting the phone also disables the browser");
        File.WriteAllText(file,"WakeId=bad\r\nOpenPanel=1");
        var broken=new DesktopOptions(directory);
        Check(broken.WakeId=="" && !broken.OpenPanel,"invalid preference cannot wake a phone");
        File.Delete(file);
    }
    static void PageEditorCheck(DockServer server) {
        var editor=new PageEditor(null,server);
        var view=(FrameworkElement)editor.Content;
        var pages=(ListBox)view.FindName("Pages");
        var list=(ListBox)view.FindName("Widgets");
        var name=(TextBox)view.FindName("PageName");
        var palette=(Panel)view.FindName("Palette");
        Action<Button> click=b=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Action<string> press=id=>click((Button)view.FindName(id));
        Check(pages.Items.Count==4 && list.Items.Count==4 && palette.Children.Count==10,"desktop page editor and widget catalog");
        Render(editor,"phone-pages.png");
        press("NewPage");
        Check(pages.Items.Count==5 && list.Items.Count==0,"start an empty page");
        name.Text="Тест";
        click((Button)palette.Children[0]);
        click((Button)palette.Children[1]);
        click((Button)palette.Children[1]);
        Check(list.Items.Count==2,"no duplicate widgets");
        press("WidgetUp");
        Check(list.SelectedIndex==0,"move widget up");
        press("PageUp");
        Check(pages.SelectedIndex==3 && name.Text=="Тест","move and rename page");
        press("DeleteWidget");
        Check(list.Items.Count==1,"remove widget");
        press("DeletePage");
        Check(pages.Items.Count==4,"remove page");
        name.Text="Не сохранять";
        editor.Close();
        Check(server.GetDashboard().pages[3].name=="Часы","cancel editor discards draft");
    }
    static void DesktopCheck(string directory,DockServer server) {
        var w=DockApp.CreateWindow();
        var picker=new PhonePicker(w);
        var options=new DesktopOptions(directory);
        string session=server.Url;
        Check(options.Save(false,"",false),"prepare local desktop settings");
        using(var controls=new DesktopControls(w,picker,options,server,delegate {})) {
            Func<string,CheckBox> box=name=>(CheckBox)w.FindName(name);
            Action<string,bool> click=(name,value)=>{
                var button=box(name);
                button.IsChecked=value;
                button.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            };
            Check(!controls.HasBar && !box("WakeSwitch").IsEnabled && !box("PanelSwitch").IsEnabled,
                "dock works without player or phone");
            var phone=new UsbDevice("1","TEST-A","Galaxy A55 5G","device",55);
            var phones=new List<UsbDevice>{phone};
            picker.ShowDevices(phones,"");
            Check(box("WakeSwitch").IsEnabled && !box("PanelSwitch").IsEnabled,"choose a USB phone before wake");
            click("WakeSwitch",true);
            Check(options.WakeId==DesktopOptions.PhoneId(phone.Serial) && !options.OpenPanel &&
                box("PanelSwitch").IsEnabled,"automatic browser is opt-in");
            click("BarSwitch",true);
            Check(controls.HasBar && new DesktopOptions(directory).ShowBar,"show player while running");
            box("LoginSwitch").IsChecked=true; // No click, never write the actual Run key in tests.
            ((TextBlock)w.FindName("Info")).Text="Ожидание подключения   ·   Играет музыка";
            Render(w,"dock-combined.png");
            click("BarSwitch",false);
            Check(!controls.HasBar && !new DesktopOptions(directory).ShowBar && server.Url==session,
                "hiding the player keeps the dashboard session");
            click("PanelSwitch",true);
            Check(new DesktopOptions(directory).OpenPanel,"explicit opening preference survives restart");
            picker.ShowDevices(new List<UsbDevice>(),"");
            click("WakeSwitch",false);
            Check(!box("PanelSwitch").IsEnabled && options.WakeId=="" && !options.OpenPanel,
                "forget an unplugged phone");
            click("BarSwitch",true);
            Check(controls.HasBar && server.Url==session,"player can be shown again without restarting");
        }
        w.Close();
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
        var background=new DrawingVisual();
        using(var dc=background.RenderOpen())dc.DrawRectangle(w.Background,null,new Rect(0,0,width,height));
        r.Render(background);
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
    private sealed class TestHeart : System.Windows.Forms.AccessibleObject, IRawElementProviderSimple, IToggleProvider {
        internal int presses;
        internal bool enabled=true;
        internal string caption="Нравится";
        internal ToggleState current=ToggleState.Off;
        public override System.Drawing.Rectangle Bounds { get {return new System.Drawing.Rectangle(-32000,-32000,48,48);} }
        public override System.Windows.Forms.AccessibleStates State { get {
            return System.Windows.Forms.AccessibleStates.Offscreen |
                (presses%2==1 ? System.Windows.Forms.AccessibleStates.Pressed : 0);
        } }
        public ProviderOptions ProviderOptions { get {return ProviderOptions.ServerSideProvider;} }
        public IRawElementProviderSimple HostRawElementProvider { get {return null;} }
        public object GetPatternProvider(int id) {return id==TogglePattern.Pattern.Id ? this : null;}
        public object GetPropertyValue(int id) {
            if(id==AutomationElement.NameProperty.Id)return caption;
            if(id==AutomationElement.IsEnabledProperty.Id)return enabled;
            if(id==AutomationElement.ControlTypeProperty.Id)return ControlType.Button.Id;
            return null;
        }
        public ToggleState ToggleState {get {return current;}}
        public void Toggle() {presses++;current=current==ToggleState.Off?ToggleState.On:ToggleState.Off;}
    }

    static void BackgroundLikeCheck() {
        var heart=new TestHeart();
        Func<IToggleProvider> locate=()=>LikeAction.MatchToggle(heart,heart,()=>heart);
        Check(locate()!=null && heart.presses==0,"offscreen provider lookup is read-only");
        heart.current=ToggleState.Indeterminate;
        Check(locate()==null,"mixed toggle unavailable");
        heart.current=ToggleState.On;
        Check(locate()==null,"inconsistent provider and MSAA states blocked");
        heart.current=ToggleState.Off;
        heart.enabled=false;
        Check(locate()==null,"disabled toggle blocked");
        heart.enabled=true;
        heart.caption="Не нравится";
        Check(locate()==null,"wrong button blocked");
        heart.caption="Нравится";
        Check(LikeAction.MatchToggle(heart,heart,()=>null)==null,"track changed before toggle");
        locate().Toggle();
        Check(locate()!=null && heart.presses==1 && heart.current==ToggleState.On,"one offscreen toggle");
        locate().Toggle();
        Check(heart.presses==2 && heart.current==ToggleState.Off,"offscreen unlike");
        foreach(var type in new[]{typeof(LikeBridge),typeof(LikeAction)}) {
            foreach(var method in type.GetMethods(System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)) {
                var import=(System.Runtime.InteropServices.DllImportAttribute)Attribute.GetCustomAttribute(
                    method,typeof(System.Runtime.InteropServices.DllImportAttribute));
                if(import==null || !import.Value.Equals("user32.dll",StringComparison.OrdinalIgnoreCase))continue;
                if(!new List<string>{"EnumWindows","IsIconic","IsWindowVisible","GetClassName","GetWindowThreadProcessId"}
                    .Contains(import.EntryPoint))throw new Exception("Unexpected window API in like code: "+import.EntryPoint);
            }
        }
        Check(true,"like and reconnect only query window state");
    }
    [STAThread] public static int Main(string[] args){
      string directory=Path.GetFullPath(Path.Combine("test-profile","layout-"+Guid.NewGuid().ToString("N")));
      try{
        BackgroundLikeCheck();
        LayoutCheck(directory);
        DashboardCheck(directory);
        OptionsCheck(directory);
        if(Array.IndexOf(args,"--layout-only")>=0)return 0;
        var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
        var w=DockApp.CreateWindow();
        PickerCheck(w,Array.IndexOf(args,"--usb")>=0);
        using(var server=new DockServer(directory)){
            PageEditorCheck(server);
            DesktopCheck(directory,server);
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
            Get(server,"/cmd/reconnect-like",false,403,true);
            Get(server,"/cmd/reconnect-like",true,409,true);
            Check(data.ContainsKey("canReconnectLike") && (!(bool)data["canReconnectLike"] ||
                ((bool)data["available"] && data["liked"]==null)),"reconnect requires an unavailable heart");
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
                File.Delete(Path.Combine(directory,"desktop.ini"));
                File.Delete(Path.Combine(directory,"pages.json"));
                Directory.Delete(directory);
            }
        } catch(IOException) {} catch(UnauthorizedAccessException) {}
      }
    }
 }
}
