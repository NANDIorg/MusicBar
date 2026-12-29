using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace MusicBar
{
    internal sealed class DesktopOptions
    {
        private readonly string file;
        internal bool ShowBar { get; private set; }
        internal string WakeId { get; private set; }
        internal bool OpenPanel { get; private set; }

        internal static string DirectoryPath {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"MusicBar"); }
        }

        internal DesktopOptions(string directory)
        {
            file=Path.Combine(directory,"desktop.ini");
            ShowBar=true;
            WakeId="";
            try {
                if (!File.Exists(file) || new FileInfo(file).Length>1024) return;
                string[] lines=File.ReadAllLines(file);
                ShowBar=!lines.Contains("ShowBar=0");
                string line=lines.FirstOrDefault(l=>Regex.IsMatch(l,@"\AWakeId=[0-9A-F]{64}\z"));
                if(line!=null) WakeId=line.Substring(7);
                OpenPanel=WakeId.Length!=0 && lines.Contains("OpenPanel=1");
            }
            catch(IOException) {}
            catch(UnauthorizedAccessException) {}
        }

        // A transport ID changes on every reconnect. Keep only a local digest of
        // the hardware serial and never auto-pick a phone based on its model.
        internal static string PhoneId(string serial)
        {
            if(String.IsNullOrWhiteSpace(serial) || serial=="(no serial number)" ||
               serial.Equals("unknown",StringComparison.OrdinalIgnoreCase)) return "";
            using(var sha=SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(
                    Encoding.UTF8.GetBytes("MusicBar/USB/"+serial.ToUpperInvariant()))).Replace("-","");
        }

        internal bool Save(bool show, string wake, bool open)
        {
            if(wake==null || (wake.Length!=0 && !Regex.IsMatch(wake,@"\A[0-9A-F]{64}\z"))) return false;
            open=open && wake.Length!=0;
            string temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                try {
                    File.WriteAllLines(temp,new[]{"ShowBar="+(show?"1":"0"),"WakeId="+wake,
                        "OpenPanel="+(open?"1":"0")},Encoding.ASCII);
                    if(File.Exists(file)) File.Replace(temp,file,null);
                    else File.Move(temp,file);
                }
                finally { if(File.Exists(temp))File.Delete(temp); }
                ShowBar=show;
                WakeId=wake;
                OpenPanel=open;
                return true;
            }
            catch(IOException) {return false;}
            catch(UnauthorizedAccessException) {return false;}
            catch(System.Security.SecurityException) {return false;}
        }
    }

    // At most one wake per application start, including when ADB becomes
    // ready after Windows logon. Opening the settings window is not a restart.
    internal sealed class StartupPhone
    {
        private string pending;
        private readonly Stopwatch elapsed=Stopwatch.StartNew();
        private readonly int windowMs;
        internal StartupPhone(DesktopOptions options,int windowMs=60000)
        {
            pending=options.WakeId;
            this.windowMs=windowMs;
        }
        internal void Cancel() {pending="";}
        internal UsbDevice Take(List<UsbDevice> devices)
        {
            if(pending.Length==0)return null;
            // A later cable connection must not unlock an unattended phone.
            if(elapsed.ElapsedMilliseconds>=windowMs) {Cancel();return null;}
            var matches=devices.Where(d=>DesktopOptions.PhoneId(d.Serial)==pending).ToList();
            if(matches.Count!=1 || !matches[0].Ready || matches[0].Stamp==0)return null;
            Cancel();
            return matches[0];
        }
    }

    internal static class LoginStartup
    {
        private const string Key=@"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string Name="MusicBar.Yandex";
        private static string PathOnly {get{return "\""+Assembly.GetExecutingAssembly().Location+"\"";}}
        private static string Command {get{return PathOnly+" --tray";}}
        private static string Read()
        {
            using(var key=Registry.CurrentUser.OpenSubKey(Key))
                return key==null?"":Convert.ToString(key.GetValue(Name));
        }
        internal static bool Enabled {
            get {
                try {string value=Read();return value.Equals(Command,StringComparison.OrdinalIgnoreCase) ||
                    value.Equals(PathOnly,StringComparison.OrdinalIgnoreCase);}
                catch(Exception){return false;}
            }
        }
        internal static bool Set(bool enable)
        {
            try {
                using(var key=Registry.CurrentUser.CreateSubKey(Key)){
                    if(enable) key.SetValue(Name,Command);
                    else if(Enabled) key.DeleteValue(Name,false);
                }
                return Enabled==enable;
            }
            catch(Exception){return false;}
        }
        internal static void Upgrade()
        {
            try {if(Read().Equals(PathOnly,StringComparison.OrdinalIgnoreCase)) Set(true);}
            catch(Exception) {}
        }
    }

    internal sealed class DesktopControls : IDisposable
    {
        private readonly CheckBox barSwitch,loginSwitch,wakeSwitch,panelSwitch;
        private readonly TextBlock message, wakeTarget;
        private readonly ListBox devices;
        private readonly PhonePicker picker;
        private readonly DesktopOptions options;
        private readonly DockServer server;
        private readonly Action showSettings;
        internal readonly StartupPhone Startup;
        private PlayerBar bar;
        internal bool HasBar {get{return bar!=null;}}

        internal DesktopControls(Window w, PhonePicker picker, DesktopOptions options,
            DockServer server, Action showSettings)
        {
            this.picker=picker;
            this.options=options;
            this.server=server;
            this.showSettings=showSettings;
            Startup=new StartupPhone(options);
            barSwitch=(CheckBox)w.FindName("BarSwitch");
            loginSwitch=(CheckBox)w.FindName("LoginSwitch");
            wakeSwitch=(CheckBox)w.FindName("WakeSwitch");
            panelSwitch=(CheckBox)w.FindName("PanelSwitch");
            message=(TextBlock)w.FindName("Message");
            wakeTarget=(TextBlock)w.FindName("WakeTarget");
            devices=(ListBox)w.FindName("Devices");
            loginSwitch.IsChecked=LoginStartup.Enabled;
            loginSwitch.Click+=delegate {
                if(!LoginStartup.Set(loginSwitch.IsChecked==true))
                    message.Text="Не удалось изменить запуск вместе с Windows.";
                loginSwitch.IsChecked=LoginStartup.Enabled;
            };
            barSwitch.Click+=delegate {ChangeBar(barSwitch.IsChecked==true);};
            wakeSwitch.Click+=delegate {
                string wake=wakeSwitch.IsChecked==true && picker.Selected!=null ?
                    DesktopOptions.PhoneId(picker.Selected.Serial) : "";
                if(Save(options.ShowBar,wake,options.OpenPanel)) {
                    Startup.Cancel();
                    message.Text=wake=="" ? "Пробуждение выключено." :
                        "При запуске MusicBar включит экран телефона и разблокирует его, если достаточно свайпа.";
                }
                Refresh();
            };
            panelSwitch.Click+=delegate {
                Save(options.ShowBar,options.WakeId,panelSwitch.IsChecked==true);
                Refresh();
            };
            devices.SelectionChanged+=delegate {Refresh();};
            SetBar(options.ShowBar);
            Refresh();
        }

        internal void Refresh()
        {
            barSwitch.IsChecked=options.ShowBar;
            var chosen=picker.Selected;
            bool enabled=options.WakeId.Length!=0;
            var target=enabled ? devices.Items.Cast<UsbDevice>().FirstOrDefault(d=>
                DesktopOptions.PhoneId(d.Serial)==options.WakeId) : chosen;
            wakeTarget.Text=target!=null ? target.Model : enabled ? "Сохранённый телефон" : "Выберите телефон";
            wakeSwitch.IsChecked=enabled;
            wakeSwitch.IsEnabled=enabled || (chosen!=null && chosen.Ready && DesktopOptions.PhoneId(chosen.Serial)!="");
            panelSwitch.IsChecked=options.OpenPanel;
            panelSwitch.IsEnabled=enabled;
            wakeSwitch.ToolTip="При запуске MusicBar включает экран и убирает блокировку свайпом, если нет пароля."+
                (enabled ? "\nОтключите и включите снова, чтобы сменить телефон." : "");
            panelSwitch.ToolTip="Открывать MusicBar после пробуждения. Если приложение не установлено, откроется браузер.";
        }

        private bool Save(bool show,string wake,bool open)
        {
            if(options.Save(show,wake,open))return true;
            message.Text="Не удалось сохранить настройки MusicBar.";
            return false;
        }
        private void ChangeBar(bool visible)
        {
            if(Save(visible,options.WakeId,options.OpenPanel))SetBar(visible);
            else showSettings();
            Refresh();
        }
        private void SetBar(bool visible)
        {
            if(visible && bar==null) {
                bar=new PlayerBar(server,showSettings,delegate {ChangeBar(false);});
                bar.Start();
            }
            else if(!visible && bar!=null) {
                var previous=bar;
                bar=null;
                previous.Window.Close();
            }
        }
        public void Dispose() { SetBar(false); }
    }
}
