using System;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Box = System.Drawing.Rectangle;

[assembly: AssemblyTitle("MusicBar")]
[assembly: AssemblyDescription("Мини-плеер для Яндекс Музыки")]
[assembly: TargetFramework(".NETFramework,Version=v4.8")]

namespace MusicBar
{
    static class Program
    {
        [STAThread]
        public static void Main()
        {
            bool first;
            using (var single = new Mutex(true, @"Local\MusicBar.Yandex.96D07231", out first))
            {
                if (!first) return;
                try
                {
                    var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    var bar = new PlayerBar();
                    bar.Start();
                    app.Run();
                    GC.KeepAlive(bar);
                }
                catch (Exception ex)
                {
                    MessageBox.Show("Не удалось открыть виджет.\n" + ex.GetBaseException().Message,
                        "MusicBar", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                finally { single.ReleaseMutex(); }
            }
        }
    }

    internal sealed class PlayerBar
    {
        private readonly MediaBridge media = new MediaBridge();
        private readonly LikeBridge likes = new LikeBridge();
        private readonly Button like;
        private readonly System.Windows.Shapes.Path heart;
        private MediaState current;
        private bool? liked;
        private volatile int likeVersion;
        private bool checkingLike, changingLike;
        internal readonly Window Window;
        private readonly TextBlock title, artist, percent;
        private readonly Grid details;
        private readonly Border cover;
        private readonly Button prev, next, toggle, speaker;
        private readonly Slider slider;
        private readonly UIElement play, pause, waves, cross;
        private readonly DispatcherTimer timer;
        private readonly ContextMenu menu = new ContextMenu();
        private IntPtr handle;
        private byte[] lastArt;
        private int volume = -1, resumeVolume = 40, volumeVersion, pendingLevel = -1;
        private int ticks, clickVersion;
        private bool moving, polling, sending, writing, syncing, quitting;
        private bool? dark;
        private string detailTip;

        internal PlayerBar()
        {
            using (var xaml = Assembly.GetExecutingAssembly().GetManifestResourceStream("Bar.xaml"))
                Window = (Window)XamlReader.Load(xaml);
            title = Find<TextBlock>("TrackTitle");
            artist = Find<TextBlock>("Artist");
            percent = Find<TextBlock>("Percent");
            details = Find<Grid>("Details");
            cover = Find<Border>("Cover");
            like = Find<Button>("Like");
            heart = Find<System.Windows.Shapes.Path>("Heart");
            prev = Find<Button>("Previous");
            toggle = Find<Button>("Toggle");
            next = Find<Button>("Next");
            speaker = Find<Button>("Speaker");
            slider = Find<Slider>("Level");
            play = Find<UIElement>("PlaySymbol");
            pause = Find<UIElement>("PauseSymbol");
            cross = Find<UIElement>("Cross");
            waves = Find<UIElement>("Waves");

            like.Click += delegate { ChangeLike(); };
            prev.Click += delegate { Command("previous"); };
            toggle.Click += delegate { Command("toggle"); };
            next.Click += delegate { Command("next"); };
            speaker.Click += delegate { Adjust(volume > 0 ? 0 : resumeVolume); };
            slider.ValueChanged += delegate
            {
                if (!syncing && slider.IsEnabled) Adjust((int)Math.Round(slider.Value));
            };
            slider.PreviewMouseLeftButtonDown += (sender, e) =>
            {
                if (!slider.IsEnabled) return;
                slider.CaptureMouse();
                PointLevel(e.GetPosition(slider).X);
                e.Handled = true;
            };
            slider.PreviewMouseMove += (sender, e) =>
            {
                if (slider.IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed)
                {
                    PointLevel(e.GetPosition(slider).X);
                    e.Handled = true;
                }
            };
            slider.PreviewMouseLeftButtonUp += (sender, e) =>
            {
                if (!slider.IsMouseCaptured) return;
                slider.ReleaseMouseCapture();
                e.Handled = true;
            };
            Window.PreviewMouseWheel += (sender, e) =>
            {
                if (volume >= 0 && e.Delta != 0)
                    Adjust(volume + Math.Sign(e.Delta) * 2 * Math.Max(1, Math.Abs(e.Delta / 120)));
                e.Handled = true;
            };
            details.MouseLeftButtonUp += delegate { OpenPlayer(); };
            BuildMenu();
            timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
            timer.Tick += delegate { Tick(); };
            // Explorer may push a topmost window back into the work area when
            // its taskbar menu opens. Recheck immediately, even between ticks.
            Window.LocationChanged += delegate { if (Window.IsVisible && !quitting) Move(); };
            Window.Closing += delegate { quitting = true; ++likeVersion; timer.Stop(); };
            Window.Closed += delegate { Application.Current.Shutdown(); };
            ApplyTheme(SystemDark());
            ShowTrack(new MediaState());
            ShowVolume(-1);
        }

        private T Find<T>(string name) where T : class { return (T)Window.FindName(name); }

        internal void Start()
        {
            handle = new WindowInteropHelper(Window).EnsureHandle();
            int style = GetWindowLong(handle, -20);
            SetWindowLong(handle, -20, (style | 0x08000000 | 0x80) & ~0x40000);
            HwndSource.FromHwnd(handle).AddHook(Filter);
            Tick();
            timer.Start();
        }

        private IntPtr Filter(IntPtr window, int msg, IntPtr wp, IntPtr lp, ref bool handled)
        {
            if (msg == 0x21) // WM_MOUSEACTIVATE: deliver clicks without switching foreground apps.
            {
                handled = true;
                return (IntPtr)3;
            }
            return IntPtr.Zero;
        }

        private void Tick()
        {
            if (quitting) return;
            Move();
            if ((ticks & 1) == 0) Poll();
            if (ticks % 10 == 0) ApplyTheme(SystemDark());
            ticks = (ticks + 1) % 1000;
        }

        private async void Move()
        {
            if (moving) return;
            moving = true;
            try
            {
                Box area = await Task.Run(() => Placement.GetBounds());
                if (quitting) return;
                if (area.IsEmpty)
                {
                    if (Window.IsVisible) Window.Hide();
                    return;
                }
                bool show = !Window.IsVisible;
                if (show)
                {
                    Position(area);
                    Window.Show();
                }
                // The target may be unchanged even after Windows moved us.
                // A context menu can also make WindowFromPoint inconclusive.
                if (show || !Placement.IsAt(handle, area)) Position(area);
                else if (!menu.IsOpen)
                {
                    // Explorer can reclaim the top position after the user clicks the taskbar.
                    var at = WindowFromPoint(new System.Drawing.Point(area.Left + 15, area.Top + area.Height / 2));
                    if (at != handle && GetAncestor(at, 2) == FindWindow("Shell_TrayWnd", null))
                        Position(area);
                }
            }
            catch (Exception) { /* Retry after Explorer or the display layout changes. */ }
            finally { moving = false; }
        }

        private void Position(Box area)
        {
            // Keep our own context menu above the widget while correcting a move.
            SetWindowPos(handle, (IntPtr)(-1), area.Left, area.Top, area.Width, area.Height,
                0x10 | 0x200 | (menu.IsOpen ? 0x4 : 0));
        }

        private async void Poll()
        {
            if (polling || quitting) return;
            polling = true;
            int version = clickVersion;
            try
            {
                var data = await Task.Run(() => media.ReadAsync());
                if (quitting) return;
                if (version == clickVersion) ShowTrack(data);
                if (!writing && !slider.IsMouseCaptured)
                {
                    int stamp = volumeVersion;
                    int current = await Task.Run(() => MusicMixer.Read());
                    if (!quitting && !writing && stamp == volumeVersion && !slider.IsMouseCaptured && volume != current)
                        ShowVolume(current);
                }
            }
            catch (Exception) { /* Reconnect next tick after a session or device change. */ }
            finally { polling = false; }
        }

        internal void ShowTrack(MediaState data)
        {
            if (!SameSelection(current, data))
            {
                ++likeVersion;
                PaintLike(null);
            }
            current = data;
            RefreshLike();
            string a = String.IsNullOrWhiteSpace(data.Title) ? "Яндекс Музыка" : data.Title.Trim();
            string b = String.IsNullOrWhiteSpace(data.Artist)
                ? (data.Available ? "Яндекс Музыка" : "Открыть плеер") : data.Artist.Trim();
            if (title.Text != a) title.Text = a;
            if (artist.Text != b) artist.Text = b;
            string tooltip = data.Available ? a + "\n" + b : "Открыть Яндекс Музыку";
            if (tooltip != detailTip) { details.ToolTip = tooltip; detailTip = tooltip; }
            prev.IsEnabled = data.Available && data.CanPrevious;
            next.IsEnabled = data.Available && data.CanNext;
            toggle.IsEnabled = data.Available && data.CanToggle;
            play.Visibility = data.Playing ? Visibility.Collapsed : Visibility.Visible;
            pause.Visibility = data.Playing ? Visibility.Visible : Visibility.Collapsed;
            string action = data.Playing ? "Пауза" : "Воспроизвести";
            toggle.ToolTip = action;
            AutomationProperties.SetName(toggle, action);
            if (Object.ReferenceEquals(data.Cover, lastArt)) return;
            lastArt = data.Cover;
            cover.Background = null;
            if (lastArt == null) return;
            try
            {
                var image = new BitmapImage();
                using (var buffer = new MemoryStream(lastArt, false))
                {
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.DecodePixelWidth = 80;
                    image.StreamSource = buffer;
                    image.EndInit();
                    image.Freeze();
                }
                var brush = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
                brush.Freeze();
                cover.Background = brush;
            }
            catch (Exception) { /* Keep the fallback icon for invalid album art. */ }
        }

        private static bool SameSelection(MediaState a, MediaState b)
        {
            return a != null && b != null && a.Available == b.Available &&
                a.Title == b.Title && a.Artist == b.Artist && a.Album == b.Album;
        }

        private void PaintLike(bool? value)
        {
            liked = value;
            like.IsEnabled = value.HasValue && !changingLike;
            if (value == true) heart.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "LikedInk");
            else heart.Fill = Brushes.Transparent;
            heart.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, value == true ? "LikedInk" : "Ink");
            string label = !value.HasValue ? "Лайк недоступен. Нажмите на обложку, чтобы открыть плеер" :
                (value.Value ? "Убрать из «Мне нравится»" : "Добавить в «Мне нравится»");
            like.ToolTip = changingLike && value.HasValue ? "Проверяем лайк…" : label;
            AutomationProperties.SetName(like, label);
        }

        // Keep the accessibility call off the playback, volume and UI paths.
        private async void RefreshLike()
        {
            if (checkingLike || changingLike || quitting || current == null || !current.Available) return;
            checkingLike = true;
            var expected = current;
            int rev = likeVersion;
            try
            {
                bool? state = await Task.Run(() => likes.Read(expected));
                if (!quitting && rev == likeVersion && !changingLike && state != liked) PaintLike(state);
            }
            catch (Exception) { if (!quitting && rev == likeVersion) PaintLike(null); }
            finally { checkingLike = false; }
        }

        private async void ChangeLike()
        {
            if (!liked.HasValue || changingLike || sending || quitting || !current.Available) return;
            var expected = current;
            bool desired = !liked.Value;
            int rev = ++likeVersion;
            changingLike = true;
            PaintLike(liked);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            bool? confirmed = null;
            try
            {
                // Allow background UI changes to reach the accessible player
                // before checking its state and the Windows session again.
                await Task.Run(() => likes.Read(expected));
                await Task.Delay(85);
                if (rev != likeVersion || quitting) return;
                var now = await Task.Run(() => media.ReadAsync());
                if (!SameSelection(now, expected) || rev != likeVersion || quitting) return;
                bool sent = await Task.Run(() => likes.TrySet(expected, desired,
                    () => rev == likeVersion && watch.ElapsedMilliseconds < 1400));
                if (rev != likeVersion || quitting) return;
                if (!sent) { Feedback("Не удалось проверить трек. Попробуйте ещё раз"); return; }
                // Retry only reads. A second press would undo the user's choice.
                foreach (int wait in new[] { 170, 300, 600 })
                {
                    await Task.Delay(wait);
                    if (rev != likeVersion || quitting) return;
                    confirmed = await Task.Run(() => likes.Read(expected));
                    if (rev != likeVersion || quitting) return;
                    if (confirmed == desired) break;
                }
                if (confirmed != desired) Feedback("Яндекс Музыка не подтвердила изменение");
                int cooldown = 500 - (int)watch.ElapsedMilliseconds;
                if (cooldown > 0) await Task.Delay(cooldown);
            }
            catch (Exception) { if (rev == likeVersion) Feedback("Не удалось проверить лайк"); }
            finally
            {
                changingLike = false;
                if (!quitting)
                {
                    PaintLike(rev == likeVersion ? confirmed : null);
                    if (rev != likeVersion || !confirmed.HasValue) Poll();
                }
            }
        }

        private async void Command(string action)
        {
            if (sending || quitting) return;
            sending = true;
            ++clickVersion;
            if (action != "toggle") { ++likeVersion; PaintLike(null); }
            try
            {
                bool ok = await Task.Run(() => media.SendAsync(action));
                if (!ok) { Feedback("Команда сейчас недоступна"); return; }
                await Task.Delay(130);
            }
            catch (Exception) { Feedback("Плеер не отвечает"); }
            finally { sending = false; ++clickVersion; Poll(); }
        }

        private async void Feedback(string message)
        {
            if (quitting) return;
            var hint = new ToolTip { Content = message, PlacementTarget = Window, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
            hint.IsOpen = true;
            await Task.Delay(1600);
            hint.IsOpen = false;
        }

        internal void ShowVolume(int value)
        {
            volume = value;
            if (value > 0) resumeVolume = value;
            syncing = true;
            try
            {
                slider.IsEnabled = speaker.IsEnabled = value >= 0;
                slider.Value = Math.Max(0, value);
                percent.Text = value < 0 ? "—" : value + "%";
                waves.Visibility = value == 0 ? Visibility.Collapsed : Visibility.Visible;
                cross.Visibility = value == 0 ? Visibility.Visible : Visibility.Collapsed;
                string text = value == 0 ? "Включить звук" : "Выключить звук";
                speaker.ToolTip = text;
                AutomationProperties.SetName(speaker, text);
            }
            finally { syncing = false; }
        }

        private void PointLevel(double x)
        {
            Adjust((int)Math.Round((x - 6) * 100 / Math.Max(1, slider.ActualWidth - 12)));
        }

        // Coalesce rapid slider drags. A late reading must never overwrite a new gesture.
        private async void Adjust(int value)
        {
            value = Math.Max(0, Math.Min(100, value));
            if (quitting || volume < 0 || volume == value) return;
            ++volumeVersion;
            ShowVolume(value);
            pendingLevel = value;
            if (writing) return;
            writing = true;
            try
            {
                while (!quitting && pendingLevel >= 0)
                {
                    int requested = pendingLevel;
                    pendingLevel = -1;
                    bool ok = await Task.Run(() => MusicMixer.Set(requested));
                    if (!ok && pendingLevel < 0) ShowVolume(-1);
                    await Task.Delay(32);
                }
            }
            catch (Exception) { ShowVolume(-1); }
            finally { writing = false; }
        }

        internal void ApplyTheme(bool useDark)
        {
            if (dark == useDark) return;
            dark = useDark;
            SetBrush("Paper", useDark ? "#2B2C37" : "#F5F8FF");
            SetBrush("Stroke", useDark ? "#21FFFFFF" : "#1C222540");
            SetBrush("Hover", useDark ? "#1CEFF2FF" : "#130E2138");
            SetBrush("Ink", useDark ? "#F5F6FA" : "#191C28");
            SetBrush("Caption", useDark ? "#CBCDDD" : "#555B69");
            SetBrush("Groove", useDark ? "#44FFFFFF" : "#28283345");
        }

        private void SetBrush(string name, string color)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            brush.Freeze();
            Window.Resources[name] = brush;
        }

        private static bool SystemDark()
        {
            try
            {
                return Convert.ToInt32(Registry.GetValue(
                    @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                    "SystemUsesLightTheme", 1)) == 0;
            }
            catch (Exception) { return false; }
        }

        private void OpenPlayer()
        {
            try
            {
                string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Programs", "YandexMusic", "Яндекс Музыка.exe");
                if (!File.Exists(exe)) throw new FileNotFoundException();
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) {
                    WorkingDirectory = Path.GetDirectoryName(exe), UseShellExecute = true
                });
            }
            catch (Exception) { Feedback("Не удалось открыть Яндекс Музыку"); }
        }

        private const string StartupKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string StartupName = "MusicBar.Yandex";
        private static string LaunchCommand { get { return "\"" + Assembly.GetExecutingAssembly().Location + "\""; } }

        private static bool StartsWithWindows()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(StartupKey))
                    return key != null && String.Equals(key.GetValue(StartupName) as string, LaunchCommand, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception) { return false; }
        }

        private void BuildMenu()
        {
            var open = new MenuItem { Header = "Открыть Яндекс Музыку" };
            open.Click += delegate { OpenPlayer(); };
            var startup = new MenuItem { Header = "Запускать вместе с Windows", IsCheckable = true };
            menu.Opened += delegate { startup.IsChecked = StartsWithWindows(); };
            startup.Click += delegate
            {
                try
                {
                    using (var key = Registry.CurrentUser.CreateSubKey(StartupKey))
                    {
                        if (startup.IsChecked) key.SetValue(StartupName, LaunchCommand);
                        else if (StartsWithWindows()) key.DeleteValue(StartupName, false);
                    }
                }
                catch (Exception) { Feedback("Не удалось изменить автозапуск"); }
            };
            var exit = new MenuItem { Header = "Закрыть виджет" };
            exit.Click += delegate { Window.Close(); };
            menu.Items.Add(open);
            menu.Items.Add(startup);
            menu.Items.Add(new Separator());
            menu.Items.Add(exit);
            Window.ContextMenu = menu;
        }

        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int index);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr h, int index, int style);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr order, int x, int y, int w, int height, int flags);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(System.Drawing.Point point);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr h, uint kind);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string cls, string name);
    }
}
