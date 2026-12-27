using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
[assembly: AssemblyTitle("MusicBar Dock")]
[assembly: AssemblyDescription("Панель мониторинга и музыки для Android по USB")]
[assembly: TargetFramework(".NETFramework,Version=v4.8")]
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
            host.Height=528-(rows.Count==1 ? 106 : rows.Count==2 ? 53 : rows.Count==0 ? 20 : 0);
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
            else if(d.NeedsDebug) message.Text="Windows видит телефон. На нём откройте «Параметры разработчика» и включите «Отладку по USB».";
            else if(d.Waiting) message.Text="Разблокируйте телефон и подтвердите запрос на отладку по USB. Разрешайте доступ только своему компьютеру.";
            else if(!d.Ready) message.Text="Телефон пока не отвечает. Разблокируйте его, проверьте кабель и нажмите «Обновить».";
            else message.Text="Нажмите «Открыть на телефоне» и поверните экран горизонтально. Звук останется на компьютере.";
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
            hint.Text=save.IsEnabled ? "Выбор сохранится для телефона и браузера на этом ПК." :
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
        [STAThread] public static void Main()
        {
            bool only;
            using(var reopen=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\MusicBar.Dock.Show.33B22E61"))
            using(var singleton = new Mutex(true,@"Local\MusicBar.Dock.33B22E61",out only))
            {
                if (!only) {reopen.Set();return;}
                try
                {
                    var app=new Application();
                    var w=CreateWindow();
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
                        new LayoutEditor(w,server);
                        List<UsbDevice> adbDevices=new List<UsbDevice>();
                        string adbError="";
                        int ticks=0;
                        Action scan=delegate {
                            if(closing || !w.IsVisible) return;
                            List<WindowsPhone> windows;
                            try {windows=DockWindowsPhones.Scan();}
                            catch(Exception){windows=new List<WindowsPhone>();}
                            picker.ShowDevices(PhonePicker.Merge(adbDevices,windows),adbError);
                            refresh.IsEnabled=true;
                            refresh.Opacity=1;
                        };
                        usb.StartWatch((devices,error)=>{
                            if(w.Dispatcher.HasShutdownStarted) return;
                            w.Dispatcher.BeginInvoke(new Action(delegate {
                                adbDevices=devices;
                                adbError=error;
                                scan();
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
                            picker.Connecting(true);
                            string status=await Task.Run(()=>{lock(gate){return closing?"":usb.Connect(chosen,server.Port,server.Key);}});
                            if(!closing)
                            {
                                picker.Connecting(false);
                                if(chosen.Same(picker.Selected) && picker.Selected.Ready) message.Text=status;
                            }
                        };
                        using(var tray=new DockTray(app,w,reopen))
                            app.Run(w);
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
                    MessageBox.Show("Не удалось открыть панель. "+e.GetBaseException().Message,"MusicBar Dock",MessageBoxButton.OK,MessageBoxImage.Warning);
                }
                finally {singleton.ReleaseMutex();}
            }
        }
    }
}
