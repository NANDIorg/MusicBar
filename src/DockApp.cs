using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
namespace MusicBar
{
    internal sealed class PhonePicker
    {
        private readonly Window host;
        private readonly ListBox list;
        private readonly FrameworkElement placeholder;
        private readonly TextBlock empty, message;
        private readonly Button open;
        private bool updating, busy, manual, chooseAgain;
        private string error;
        private List<UsbDevice> previous;
        internal UsbDevice Selected { get { return list.SelectedItem as UsbDevice; } }

        internal PhonePicker(Window window)
        {
            host=window;
            list=(ListBox)window.FindName("Devices");
            placeholder=(FrameworkElement)window.FindName("Placeholder");
            empty=(TextBlock)window.FindName("Empty");
            message=(TextBlock)window.FindName("Message");
            open=(Button)window.FindName("Usb");
            list.SelectionChanged+=delegate {
                if(updating) return;
                manual=Selected!=null;
                chooseAgain=false;
                Describe();
            };
        }

        internal static List<UsbDevice> Merge(List<UsbDevice> devices, List<WindowsPhone> windows)
        {
            // Windows can supply a friendlier name, never permission to send commands.
            var result=new List<UsbDevice>(devices);
            foreach(var phone in windows)
            {
                int index=result.FindIndex(d=>!d.NeedsDebug && !string.IsNullOrEmpty(phone.Serial) &&
                    string.Equals(d.Serial,phone.Serial,StringComparison.OrdinalIgnoreCase));
                if(index<0)
                    result.Add(new UsbDevice("",phone.Serial,phone.Model,"windows",0));
                else
                {
                    var d=result[index];
                    string model=phone.Model=="Телефон USB"?d.Model:phone.Model;
                    result[index]=new UsbDevice(d.Id,d.Serial,model,d.State,d.Stamp);
                }
            }
            return result;
        }

        internal void ShowDevices(List<UsbDevice> rows, string issue)
        {
            if(previous!=null && previous.Count==rows.Count && issue==error &&
                previous.Zip(rows,(a,b)=>a.Same(b) && a.Model==b.Model && a.State==b.State).All(x=>x)) return;
            var selected=Selected;
            var next=rows.Find(d=>d.Same(selected));
            if(selected!=null && selected.NeedsDebug && !string.IsNullOrEmpty(selected.Serial))
                next=rows.Find(d=>string.Equals(d.Serial,selected.Serial,StringComparison.OrdinalIgnoreCase));
            if(selected!=null && next==null)
            {
                manual=false;
                chooseAgain=true;
            }
            if(!manual && rows.Count>1) next=null;
            if(!chooseAgain && rows.Count==1) next=rows[0];
            if(rows.Count==0) chooseAgain=false;
            previous=rows;
            error=issue;
            // Leave room for three devices before scrolling.
            host.Height=644-(rows.Count==1 ? 106 : rows.Count==2 ? 53 : rows.Count==0 ? 20 : 0);
            updating=true;
            list.ItemsSource=rows;
            list.SelectedItem=next;
            if(next!=null) list.ScrollIntoView(next);
            updating=false;
            placeholder.Visibility=rows.Count==0 ? Visibility.Visible : Visibility.Collapsed;
            empty.Text="Телефоны не найдены";
            Describe();
        }

        private void Describe()
        {
            UsbDevice d=Selected;
            open.IsEnabled=!busy && d!=null && d.Ready;
            if(busy) return;
            if(!string.IsNullOrEmpty(error)) message.Text=error;
            else if(list.Items.Count==0) message.Text="Разблокируйте телефон и включите «Отладку по USB» в параметрах разработчика. Список обновится автоматически.";
            else if(d==null) message.Text=chooseAgain ?
                "Выбранный телефон отключён. Выберите нужное устройство в списке." :
                "Выберите телефон в списке. Для запуска панели нажмите «Открыть на телефоне».";
            else if(d.NeedsDebug) message.Text="Нет связи по ADB. Включите «Отладку по USB», разблокируйте телефон и переподключите кабель.";
            else if(d.Waiting) message.Text="Разблокируйте телефон и подтвердите запрос на отладку по USB. Разрешайте доступ только своему компьютеру.";
            else if(!d.Ready) message.Text="Телефон пока не отвечает. Разблокируйте его, проверьте кабель и нажмите «Обновить».";
            else message.Text="«Открыть на телефоне» запустит приложение MusicBar. Если оно не установлено, панель откроется в браузере.";
        }

        internal void Connecting(bool value)
        {
            busy=value;
            list.IsEnabled=!busy;
            Describe();
            if(busy) message.Text="Проверяю выбранный телефон и открываю панель…";
        }
    }

    internal sealed class LayoutEditor
    {
        private readonly Window host;
        private readonly DockServer server;
        private readonly FrameworkElement devices, page;
        private readonly TextBlock hint;
        private readonly Button open, save;
        private readonly CheckBox[] switches;
        private readonly Button[] presets;
        private int draft;

        internal LayoutEditor(Window host, DockServer server)
        {
            this.host=host;
            this.server=server;
            devices=(FrameworkElement)host.FindName("DevicesPage");
            page=(FrameworkElement)host.FindName("LayoutPage");
            hint=(TextBlock)host.FindName("LayoutHint");
            open=(Button)host.FindName("Customize");
            save=(Button)host.FindName("SaveLayout");
            presets=((Panel)host.FindName("Presets")).Children.Cast<Button>().ToArray();
            switches=new[]{"MetricsOptions","MusicOptions"}.SelectMany(name=>
                ((Panel)host.FindName(name)).Children.Cast<CheckBox>()).ToArray();
            foreach(var button in presets)
                button.Click+=delegate { Edit(Convert.ToInt32(button.Tag)); };
            foreach(var box in switches)
                box.Click+=delegate {
                    int bit=Convert.ToInt32(box.Tag);
                    Edit(box.IsChecked==true ? draft|bit : draft & ~bit);
                };
            open.Click+=delegate {
                Edit(server.Layout);
                devices.Visibility=Visibility.Collapsed;
                host.MinHeight=528;
                page.Visibility=Visibility.Visible;
                presets[0].Focus();
            };
            ((Button)host.FindName("CancelLayout")).Click+=delegate {Close();};
            save.Click+=delegate {
                if(server.SetLayout(draft)) Close();
                else {
                    hint.Text="Не удалось сохранить настройки. Проверьте доступ к папке приложения.";
                    hint.Foreground=Brushes.LightSalmon;
                }
            };
            host.PreviewKeyDown+=(s,e)=>{
                if(e.Key==System.Windows.Input.Key.Escape && page.Visibility==Visibility.Visible){
                    e.Handled=true;
                    Close();
                }
            };
            host.IsVisibleChanged+=delegate {
                if(!host.IsVisible && page.Visibility==Visibility.Visible) Close();
            };
        }

        private void Edit(int mask)
        {
            draft=mask;
            foreach(var box in switches) {
                int bit=Convert.ToInt32(box.Tag);
                box.IsChecked=(mask & bit)!=0;
                box.IsEnabled=bit<64 || bit>512 || (mask & 32)!=0;
            }
            foreach(var button in presets) {
                bool selected=mask==Convert.ToInt32(button.Tag);
                button.Background=new SolidColorBrush(selected?Color.FromRgb(57,50,33):Color.FromRgb(41,43,52));
                button.Foreground=new SolidColorBrush(selected?Color.FromRgb(255,207,36):Color.FromRgb(229,231,239));
            }
            save.IsEnabled=(mask & 63)!=0;
            hint.Foreground=save.IsEnabled ? Brushes.LightGray : Brushes.LightSalmon;
            hint.Text=save.IsEnabled ? "Эти настройки применяются только к панели в браузере." :
                "Оставьте плеер или хотя бы один показатель.";
        }

        private void Close()
        {
            page.Visibility=Visibility.Collapsed;
            host.MinHeight=0;
            devices.Visibility=Visibility.Visible;
            if(host.IsVisible) open.Focus();
        }
    }

    internal static class DockApp
    {
        internal static Window CreateWindow()
        {
            using(var markup=Assembly.GetExecutingAssembly().GetManifestResourceStream("Dock.xaml"))
                return (Window)XamlReader.Load(markup);
        }
        [STAThread] public static void Main(string[] args)
        {
            bool only, dockOnly, barOnly;
            bool startHidden=Array.IndexOf(args,"--tray")>=0;
            bool openOnce=Array.IndexOf(args,"--open-panel")>=0;
            using(var reopen=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\MusicBar.Dock.Show.33B22E61"))
            using(var singleton = new Mutex(true,@"Local\MusicBar.Unified.33B22E61",out only))
            using(var dockLock = new Mutex(true,@"Local\MusicBar.Dock.33B22E61",out dockOnly))
            using(var widgetLock = new Mutex(true,@"Local\MusicBar.Yandex.96D07231",out barOnly))
            {
                if (!only) {if(!startHidden)reopen.Set();return;}
                if (!dockOnly || !barOnly) {
                    if(!startHidden)MessageBox.Show("Закройте старый виджет и выберите «Выйти» в меню MusicBar Dock в трее. Затем запустите MusicBar ещё раз.","MusicBar");
                    return;
                }
                try
                {
                    var app=new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
                    var w=CreateWindow();
                    app.MainWindow=w;
                    LoginStartup.Upgrade();
                    var options=new DesktopOptions(DesktopOptions.DirectoryPath);
                    var usb=new DockUsb();
                    var gate=new object();
                    var phone=(Button)w.FindName("Usb");
                    var picker=new PhonePicker(w);
                    var refresh=(Button)w.FindName("Refresh");
                    var preview=(Button)w.FindName("Local");
                    var info=(TextBlock)w.FindName("Info");
                    var message=(TextBlock)w.FindName("Message");
                    var timer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(850)};
                    bool closing=false;
                    var server=new DockServer();
                    try
                    {
                      using(var tray=new DockTray(app,w,reopen))
                      using(var desktop=new DesktopControls(w,picker,options,server,tray.Show))
                      {
                        // A maintenance restart must leave the phone alone, without
                        // changing the saved preference for the next Windows logon.
                        if(Array.IndexOf(args,"--skip-phone")>=0) desktop.Startup.Cancel();
                        new LayoutEditor(w,server);
                        ((Button)w.FindName("PhonePages")).Click+=delegate {
                            var editor=new PageEditor(w,server);
                            if(editor.ShowDialog()==true)
                                message.Text="Страницы сохранены на ПК. Приложение на телефоне получит их при подключении по USB.";
                        };
                        List<UsbDevice> adbDevices=new List<UsbDevice>();
                        string adbError="";
                        int ticks=0;
                        Action scan=delegate {
                            if(closing || !w.IsVisible) return;
                            List<WindowsPhone> windows;
                            try {windows=DockWindowsPhones.Scan();}
                            catch(Exception){windows=new List<WindowsPhone>();}
                            picker.ShowDevices(PhonePicker.Merge(adbDevices,windows),adbError);
                            desktop.Refresh();
                            refresh.IsEnabled=true;
                            refresh.Opacity=1;
                        };
                        Func<UsbDevice,bool,Task> activate=async (chosen,openPanel)=>{
                            if(closing || chosen==null || !chosen.Ready)return;
                            picker.Connecting(true);
                            message.Text=openPanel ? "Открываю панель на телефоне…" : "Включаю экран телефона…";
                            string status=await Task.Run(()=>{
                                lock(gate) {
                                    if(closing)return "";
                                    return openPanel ? usb.Connect(chosen,server.Port,server.Key,true) : usb.Wake(chosen);
                                }
                            });
                            if(closing)return;
                            picker.Connecting(false);
                            if(chosen.Same(picker.Selected) && picker.Selected.Ready) message.Text=status;
                        };
                        usb.StartWatch((devices,error)=>{
                            if(w.Dispatcher.HasShutdownStarted) return;
                            w.Dispatcher.BeginInvoke(new Action(async delegate {
                                if(closing)return;
                                adbDevices=devices;
                                adbError=error;
                                scan();
                                var target=desktop.Startup.Take(devices);
                                if(target!=null)await activate(target,options.OpenPanel || openOnce);
                            }));
                        });
                        refresh.Click+=delegate {
                            refresh.IsEnabled=false;
                            refresh.Opacity=.6;
                            usb.Refresh();
                        };
                        Action refreshStatus=delegate {
                            info.Text=(server.HasClient?"Панель открыта":"Ожидание подключения")+"   ·   "+server.Music;
                        };
                        timer.Tick+=delegate {
                            refreshStatus();
                            if(++ticks%3==0) scan();
                        };
                        w.IsVisibleChanged+=delegate {
                            if(!w.IsVisible || closing) {timer.Stop();return;}
                            refreshStatus();
                            scan();
                            timer.Start();
                        };
                        preview.Click+=delegate
                        {
                            try {Process.Start(new ProcessStartInfo(server.Url){UseShellExecute=true});}
                            catch(Exception){message.Text="Не удалось открыть браузер по умолчанию.";}
                        };
                        phone.Click+=async delegate
                        {
                            var chosen=picker.Selected;
                            if(chosen==null || !chosen.Ready) return;
                            desktop.Startup.Cancel();
                            await activate(chosen,true);
                        };
                        if(!startHidden)w.Show();
                        app.Run();
                      }
                    }
                    finally
                    {
                        closing=true;
                        timer.Stop();
                        usb.StopWatch();
                        server.Dispose();
                        lock(gate) usb.Disconnect();
                    }
                }
                catch(Exception e)
                {
                    MessageBox.Show("Не удалось открыть MusicBar. "+e.GetBaseException().Message,"MusicBar",MessageBoxButton.OK,MessageBoxImage.Warning);
                }
                finally {widgetLock.ReleaseMutex();dockLock.ReleaseMutex();singleton.ReleaseMutex();}
            }
        }
    }
}
