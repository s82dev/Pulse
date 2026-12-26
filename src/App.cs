using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

[assembly: AssemblyTitle("Pulse")]
[assembly: AssemblyProduct("Pulse")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace PulseApp
{
    class GameItem
    {
        public string Path { get; set; }
        public string Name { get { return System.IO.Path.GetFileNameWithoutExtension(Path); } }
    }

    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length >= 3 && args[0] == "--crosshair") return CrossProgram.Run(args[1], args[2] == "show", args.Length > 3 ? args[3] : null);
            return RunUi(args);
        }

        // Kept apart so the crosshair program never loads the user interface libraries.
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int RunUi(string[] args)
        {
            if (args.Length == 2 && args[0] == "--selftest") return SelfTest.Run(args[1]);
            string shots = args.Length == 2 && args[0] == "--shots" ? args[1] : null;
            bool first;
            using (new Mutex(true, "Pulse.SingleInstance", out first))
            {
                if (!first && shots == null)
                {
                    MessageBox.Show("Pulse läuft schon.", "Pulse");
                    return 0;
                }
                if (shots == null) Engine.MoveOldBackup(Engine.DataDir, Environment.MachineName);
                var app = new Application();
                var ui = new Ui(shots);
                app.DispatcherUnhandledException += (s, e) => { if (shots != null) { File.WriteAllText(Path.Combine(shots, "error.txt"), e.Exception.ToString()); return; } ui.Say("Das hat nicht geklappt: " + e.Exception.Message); e.Handled = true; };
                app.Run(ui.Window);
            }
            return 0;
        }
    }

    class Ui
    {
        public readonly Window Window;
        readonly Engine engine = new Engine(Engine.DefaultFile);
        readonly Monitor monitor = new Monitor();
        readonly FocusMode focus = new FocusMode(Path.Combine(Path.GetDirectoryName(Engine.DefaultFile), "focus.on"));
        readonly Wlan wlan = new Wlan(Path.Combine(Path.GetDirectoryName(Engine.DefaultFile), "wlan.on"));
        readonly List<Tweak> tweaks;
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        readonly DispatcherTimer toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        readonly Dictionary<string, FrameworkElement> pages;
        bool reading, background;
        bool? lastMains;

        T Get<T>(string name) where T : class { return (T)Window.FindName(name); }
        TextBlock Text(string name) { return Get<TextBlock>(name); }

        public Ui(string shots)
        {
            client = new CrossClient(shots == null ? null : "-20000,-20000,-18080,-18920");
            tweaks = Tweaks.All(focus, wlan);
            if (shots == null && focus.WantedAtStart) focus.Start();
            if (shots == null && wlan.WantedAtStart) { try { wlan.Start(); } catch (InvalidOperationException) { } } // on a cable today
            using (var r = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("Window.xaml")))
                Window = (Window)XamlReader.Parse(r.ReadToEnd());

            pages = new Dictionary<string, FrameworkElement> {
                { "NavHome", Get<FrameworkElement>("PageHome") }, { "NavTweaks", Get<FrameworkElement>("PageTweaks") },
                { "NavNet", Get<FrameworkElement>("PageNet") }, { "NavGames", Get<FrameworkElement>("PageGames") }, { "NavCross", Get<FrameworkElement>("PageCross") }, { "NavRam", Get<FrameworkElement>("PageRam") } };

            Text("CpuName").Text = Monitor.CpuName();
            Text("CpuInfo").Text = Environment.ProcessorCount + " Threads";
            Get<Run>("Hags").Text = Tweaks.GpuSchedulingState();
            Get<ItemsControl>("TweakList").ItemsSource = tweaks.Where(t => t.Id != "wlan").ToList();
            Get<ItemsControl>("NetList").ItemTemplate = Get<ItemsControl>("TweakList").ItemTemplate;
            Get<ItemsControl>("NetList").ItemsSource = tweaks.Where(t => t.Id == "wlan").ToList();
            Click("NetTest", TestNet);
            Click("OpenDelivery", () => Process.Start("ms-settings:delivery-optimization"));

            foreach (string nav in pages.Keys) { string n = nav; Get<RadioButton>(n).Checked += (s, e) => Show(n); }
            Click("Min", () => Window.WindowState = WindowState.Minimized);
            Click("Max", () => Window.WindowState = Window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized);
            Click("Quit", () => Window.Close());
            Click("Boost", BoostNow);
            Click("ResetAll", ResetAll);
            Click("AddGame", AddGame);
            Click("ReloadRam", LoadRam);
            Click("OpenGraphics", () => Process.Start("ms-settings:display-advancedgraphics"));
            Click("OpenDisplay", () => Process.Start("ms-settings:display-advanced"));
            Click("OpenStartup", () => Process.Start("ms-settings:startupapps"));
            Window.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(ListClick));

            Window.StateChanged += (s, e) =>
            {
                // A borderless maximized window hangs over the screen edge by the resize border.
                Get<Grid>("Root").Margin = new Thickness(Window.WindowState == WindowState.Maximized ? 7 : 0);
                if (Window.WindowState == WindowState.Minimized) { timer.Stop(); monitor.Pause(); }
                else if (!timer.IsEnabled) { timer.Start(); Tick(); }
            };
            // Settings may have been changed in Windows in the meantime.
            Window.Activated += (s, e) => { background = false; timer.Interval = TimeSpan.FromSeconds(1); RefreshTweaks(); };
            // While a game is in front Pulse measures rarely and draws no animations.
            if (shots == null) Window.Deactivated += (s, e) => { background = true; timer.Interval = TimeSpan.FromSeconds(5); };
            Get<RadioButton>(engine.Has("power") ? "ProfileMax" : "ProfileCool").IsChecked = true;
            Get<RadioButton>("ProfileCool").Checked += (s, e) => RefreshTweaks();
            Get<RadioButton>("ProfileMax").Checked += (s, e) => RefreshTweaks();
            Window.Closed += (s, e) => { timer.Stop(); monitor.Pause(); if (shots == null) CloseCross(); focus.Stop(false); wlan.Stop(false); if (crossDirty) Try(cross.Save); };
            toastTimer.Tick += (s, e) => { toastTimer.Stop(); Get<Border>("Toast").Visibility = Visibility.Collapsed; };
            timer.Tick += (s, e) => Tick();

            RefreshTweaks();
            LoadGames();
            InitCross();
            // Only once the UI thread runs, so results of the background reading come back to it.
            Window.Loaded += (s, e) => { timer.Start(); Tick(); };
            if (engine.LoadError != null) Say("Die Sicherungsdatei ist beschädigt. Pulse zeigt nur an und ändert nichts.");
            if (shots != null) TakeShots(shots);
        }

        void Click(string name, Action a) { Get<Button>(name).Click += (s, e) => { e.Handled = true; Try(a); }; }

        void Try(Action a)
        {
            try { a(); }
            catch (Exception ex) { Say(ex.Message); }
        }

        public void Say(string text)
        {
            Text("ToastText").Text = text;
            Get<Border>("Toast").Visibility = Visibility.Visible;
            toastTimer.Stop(); toastTimer.Start();
        }

        void Show(string nav)
        {
            foreach (var p in pages) p.Value.Visibility = p.Key == nav ? Visibility.Visible : Visibility.Collapsed;
            if (nav == "NavRam") { LoadRam(); LoadStartup(); }
            if (nav == "NavTweaks" || nav == "NavNet") RefreshTweaks();
            if (nav == "NavNet") { lastLink = null; ShowNet(); }
        }

        // ---- live values ----

        async void Tick()
        {
            if (reading) return;
            reading = true;
            try
            {
                Sample s = await Task.Run(() => monitor.Read());
                if (!timer.IsEnabled) { monitor.Pause(); return; }
                Get<Gauge>("CpuGauge").MoveTo(s.Cpu, !background);
                Get<Spark>("CpuSpark").Add(s.Cpu);
                Get<Gauge>("RamGauge").MoveTo(s.RamPercent, !background);
                Get<Spark>("RamSpark").Add(s.RamPercent);
                Text("RamName").Text = s.RamTotalGb.ToString("0.0") + " GB nutzbar";
                Text("RamInfo").Text = s.RamUsedGb.ToString("0.0") + " GB belegt";

                var gauge = Get<Gauge>("GpuGauge");
                gauge.Active = s.HasGpu;
                if (s.HasGpu)
                {
                    gauge.MoveTo(s.Gpu, !background);
                    Get<Spark>("GpuSpark").Add(s.Gpu);
                    Text("GpuName").Text = s.GpuName;
                    Text("GpuInfo").Text = s.GpuTemp + " °C, " + s.VramUsedGb.ToString("0.0") + " von " + s.VramTotalGb.ToString("0.0") + " GB VRAM";
                }
                else
                {
                    Get<Spark>("GpuSpark").Clear();
                    if (!s.OnMains) Text("GpuInfo").Text = "Pause im Akkubetrieb";
                    else { Text("GpuName").Text = "Keine NVIDIA-Karte gefunden"; Text("GpuInfo").Text = "Keine Messwerte"; }
                }
                if (pages["NavCross"].Visibility == Visibility.Visible) ShowCrossState();
                if (pages["NavNet"].Visibility == Visibility.Visible) ShowNet();
                Text("PowerText").Text = s.OnMains ? "Netzbetrieb" : "Akkubetrieb";
                if (lastMains != s.OnMains) { lastMains = s.OnMains; RefreshTweaks(); }
            }
            finally { reading = false; }
        }

        // ---- tweaks ----

        void RefreshTweaks()
        {
            foreach (Tweak t in tweaks) t.Refresh(engine);
            Get<Run>("Hertz").Text = Screen.State();
            bool cool = Get<RadioButton>("ProfileCool").IsChecked == true;
            var on = new List<Tweak>(); var off = new List<Tweak>();
            Tweaks.Plan(tweaks, engine, cool, on, off);
            string name = cool ? "Kühl und konstant" : "Maximale Leistung";
            var boost = Get<Button>("Boost");
            boost.IsEnabled = on.Count + off.Count > 0;
            boost.Content = boost.IsEnabled ? "Einschalten" : "Läuft";
            Text("BoostTitle").Text = boost.IsEnabled ? name : name + " ist aktiv";
            string about = cool ? "Weniger Hitze und Lüfter, gleichmäßigere FPS." : "Höchster Takt. Der Laptop wird lauter und wärmer.";
            if (on.Count > 0) about += " Schaltet ein: " + string.Join(", ", on.Select(t => t.Title)) + ".";
            if (off.Count > 0) about += " Schaltet zurück: " + string.Join(", ", off.Select(t => t.Title)) + ".";
            if (!cool && !PowerMode.OnMains) about += " Mit Netzteil kommt noch der Leistungsmodus dazu.";
            Text("BoostText").Text = about;
            Get<Button>("ResetAll").IsEnabled = engine.GroupCount > 0 || tweaks.Any(t => t.Stop != null && t.IsOn);
        }

        void BoostNow()
        {
            var failed = new List<string>();
            var on = new List<Tweak>(); var off = new List<Tweak>();
            Tweaks.Plan(tweaks, engine, Get<RadioButton>("ProfileCool").IsChecked == true, on, off);
            foreach (Tweak t in off)
            {
                try { engine.Revert(t.Id); }
                catch (Exception ex) { failed.Add(t.Title + ": " + ex.Message); }
            }
            foreach (Tweak t in on)
            {
                try { engine.Apply(t.Id, t.Change); }
                catch (Exception ex) { failed.Add(t.Title + ": " + ex.Message); }
            }
            RefreshTweaks();
            Say(failed.Count == 0 ? "Fertig. Starte dein Spiel neu, damit es alles übernimmt." : "Nicht alles hat geklappt. " + string.Join(" ", failed));
        }
        void ResetAll()
        {
            foreach (Tweak t in tweaks.Where(x => x.Stop != null)) t.Stop();
            var problems = engine.RevertAll();
            RefreshTweaks(); LoadGames(); LoadStartup();
            Say(problems.Count == 0 ? "Alles ist wieder so wie vor Pulse." : string.Join(" ", problems));
        }

        void ListClick(object sender, RoutedEventArgs e)
        {
            var b = e.OriginalSource as FrameworkElement;
            string tag = b == null ? null : b.Tag as string;
            if (tag == null) return;
            object item = b.DataContext;
            if (tag == "tweak")
            {
                var t = (Tweak)item;
                Try(() => { if (t.IsOn && t.Stop != null) t.Stop(); else if (t.IsOn) engine.Revert(t.Id); else engine.Apply(t.Id, t.Change); });
                RefreshTweaks();
            }
            else if (tag == "game")
            {
                Try(() => engine.Revert("game:" + ((GameItem)item).Path));
                LoadGames(); RefreshTweaks();
            }
            else if (tag == "startup")
            {
                var s = (StartupItem)item;
                Try(() => Startup.Set(engine, s, !s.IsOn));
                LoadStartup(); RefreshTweaks();
            }
            else if (tag == "close") CloseApp((AppMem)item);
            else if (tag == "shape") { cross.Shape = (string)((RadioButton)b).Content; CrossChanged(); }
            else if (tag == "color") { SetColor(((SolidColorBrush)((RadioButton)b).Background).Color); }
        }

        // ---- network ----

        Link lastLink;
        readonly Stopwatch netClock = new Stopwatch();
        bool netReading, netTesting;

        async void ShowNet()
        {
            if (netReading) return;
            netReading = true;
            try
            {
                Link l = await Task.Run(() => Net.Current());
                if (l == null) { Text("NetKind").Text = "Kein Internet"; Text("NetInfo").Text = "Gerade ist keine Verbindung aktiv."; Text("NetDown").Text = Text("NetUp").Text = "–"; lastLink = null; return; }
                Text("NetKind").Text = l.Wifi ? "WLAN" + (l.Band == "" ? "" : ", " + l.Band) : "LAN oder VPN";
                Text("NetInfo").Text = (l.Signal == null ? "" : "Signal " + l.Signal + " %, ") + "verbunden mit " + l.Mbit.ToString("0") + " Mbit/s";
                double s = netClock.Elapsed.TotalSeconds;
                if (lastLink != null && lastLink.Id == l.Id && s > 0.2)
                {
                    Text("NetDown").Text = Speed((l.Received - lastLink.Received) * 8 / 1e6 / s);
                    Text("NetUp").Text = Speed((l.Sent - lastLink.Sent) * 8 / 1e6 / s);
                }
                lastLink = l; netClock.Restart();
            }
            catch (System.Net.NetworkInformation.NetworkInformationException) { } // the adapter changed just now, the next reading works again
            finally { netReading = false; }
        }

        static string Speed(double mbit) { return Math.Max(0, mbit).ToString(mbit < 10 ? "0.0" : "0"); }
        public static string Ms(double v) { return double.IsNaN(v) ? "–" : v.ToString("0") + " ms"; }

        async void TestNet()
        {
            if (netTesting) return;
            netTesting = true;
            var b = Get<Button>("NetTest");
            b.IsEnabled = false;
            try
            {
                Action<string> step = t => Window.Dispatcher.BeginInvoke(new Action(() => { if (netTesting) Get<ItemsControl>("NetAdvice").ItemsSource = new[] { t + " …" }; }));
                Link l = null;
                NetResult r = await Task.Run(() => { l = Net.Current(); return l == null ? null : Net.Test(l, 6, 250000000, step); });
                netTesting = false;
                if (r == null) { Get<ItemsControl>("NetAdvice").ItemsSource = new[] { "Kein Internet. Verbinde dich zuerst mit WLAN oder LAN." }; return; }
                ShowNetResult(l, r);
            }
            catch (Exception ex) { Say("Der Test hat nicht geklappt: " + ex.Message); Get<ItemsControl>("NetAdvice").ItemsSource = null; }
            finally { netTesting = false; b.IsEnabled = true; }
        }

        void ShowNetResult(Link l, NetResult r)
        {
            Text("NetRouter").Text = Ms(r.RouterMs);
            Text("NetPing").Text = Ms(r.NetMs);
            Text("NetLoaded").Text = Ms(r.LoadedMs);
            Text("NetSpeed").Text = double.IsNaN(r.Down) ? "–" : r.Down.ToString("0") + " Mbit/s";
            Get<ItemsControl>("NetAdvice").ItemsSource = Net.Advice(l, r, focus.On);
        }

        // ---- games ----

        void LoadGames()
        {
            var games = engine.Groups("game:").Select(g => new GameItem { Path = g.Substring(5) }).OrderBy(g => g.Name).ToList();
            Get<ItemsControl>("GameList").ItemsSource = games;
            Text("NoGames").Visibility = games.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void AddGame()
        {
            var d = new OpenFileDialog { Filter = "Spiele (*.exe)|*.exe", Title = "Spiel auswählen" };
            if (d.ShowDialog(Window) != true) return;
            string group = "game:" + d.FileName;
            engine.Apply(group, e => e.SetToken(group, Tweaks.GpuPrefs, d.FileName, "GpuPreference", "2"));
            LoadGames(); RefreshTweaks();
            Say("Gespeichert. Starte das Spiel neu, damit es die starke Grafikkarte nimmt.");
        }

        // ---- crosshair ----

        readonly CrossSettings cross = CrossSettings.Load();
        readonly CrossClient client;
        bool crossDirty;

        void InitCross()
        {
            foreach (RadioButton r in Get<Panel>("CrossShapes").Children) r.IsChecked = (string)r.Content == cross.Shape;
            var hue = Get<Slider>("CrossHue"); var hex = Get<TextBox>("CrossHex");
            hue.ValueChanged += (s, e) => { if (!colorSync) SetColor(FromHue(hue.Value)); };
            hex.LostKeyboardFocus += (s, e) => ReadHex();
            hex.KeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Enter) ReadHex(); };
            SetColor((Color)ColorConverter.ConvertFromString(cross.Color));
            var size = Get<Slider>("CrossSize"); var thick = Get<Slider>("CrossThick"); var gap = Get<Slider>("CrossGap");
            var outline = Get<CheckBox>("CrossOutline");
            size.Value = cross.Size; thick.Value = cross.Thickness; gap.Value = cross.Gap; outline.IsChecked = cross.Outline;
            size.ValueChanged += (s, e) => { cross.Size = (int)size.Value; CrossChanged(); };
            thick.ValueChanged += (s, e) => { cross.Thickness = (int)thick.Value; CrossChanged(); };
            gap.ValueChanged += (s, e) => { cross.Gap = (int)gap.Value; CrossChanged(); };
            outline.Click += (s, e) => { cross.Outline = outline.IsChecked == true; CrossChanged(); };
            Get<CheckBox>("CrossOn").Click += (s, e) => ToggleCross();
            var stay = Get<CheckBox>("CrossStay");
            stay.IsChecked = cross.Stay;
            stay.Click += (s, e) => { cross.Stay = stay.IsChecked == true; crossDirty = true; };
            // It may still be running from last time. Otherwise start it hidden, so the key works right away.
            Window.Loaded += async (s, e) =>
            {
                if (client.State() == 0) Try(() => client.Start(cross, false)); else client.Update(cross);
                for (int i = 0; i < 40 && client.State() == 0; i++) await Task.Delay(100);
                ShowCrossState();
            };
            CrossChanged();
            crossDirty = false;
            ShowCrossState();
        }

        bool colorSync;

        /// <summary>One place for the color, so swatches, slider and text field always agree.</summary>
        void SetColor(Color c)
        {
            c.A = 255;
            cross.Color = "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2");
            colorSync = true;
            try
            {
                foreach (RadioButton r in Get<Panel>("CrossColors").Children) r.IsChecked = ((SolidColorBrush)r.Background).Color == c;
                Get<TextBox>("CrossHex").Text = cross.Color;
                double max = Math.Max(c.R, Math.Max(c.G, c.B)), min = Math.Min(c.R, Math.Min(c.G, c.B)), d = max - min;
                // Greys have no hue, so the slider simply stays where it is.
                if (d > 0)
                {
                    double h = max == c.R ? (c.G - c.B) / d : max == c.G ? 2 + (c.B - c.R) / d : 4 + (c.R - c.G) / d;
                    if (!Get<Slider>("CrossHue").IsMouseCaptureWithin) Get<Slider>("CrossHue").Value = Math.Round((h * 60 + 360) % 360);
                }
            }
            finally { colorSync = false; }
            CrossChanged();
        }

        public static Color FromHue(double h)
        {
            Func<double, byte> f = n => { double k = (n + h / 60) % 6; return (byte)Math.Round(255 * (1 - Math.Max(0, Math.Min(1, Math.Min(k, 4 - k))))); };
            return Color.FromRgb(f(5), f(3), f(1));
        }

        void ReadHex()
        {
            string s = Get<TextBox>("CrossHex").Text.Trim().TrimStart('#');
            int v;
            if (s.Length == 6 && int.TryParse(s, System.Globalization.NumberStyles.AllowHexSpecifier, System.Globalization.CultureInfo.InvariantCulture, out v))
                SetColor(Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v));
            else { Get<TextBox>("CrossHex").Text = cross.Color; Say("So sieht ein Farbcode aus: #39FF6A"); }
        }

        void CrossChanged()
        {
            crossDirty = true; // written once when Pulse closes, not on every slider step
            Get<Slider>("CrossSize").IsEnabled = cross.UsesSize;
            Get<Slider>("CrossGap").IsEnabled = cross.UsesGap;
            var preview = Get<CrossView>("CrossPreview");
            preview.Settings = cross;
            preview.InvalidateVisual();
            client.Update(cross);
        }

        async void ToggleCross()
        {
            bool before = (client.State() & Win.IsVisible) != 0;
            Try(() => client.Toggle(cross));
            // The first start takes a moment, so wait until it answers.
            for (int i = 0; i < 40 && ((client.State() & Win.IsVisible) != 0) == before; i++) await Task.Delay(100);
            ShowCrossState();
        }

        void ShowCrossState()
        {
            int s = client.State();
            bool visible = (s & Win.IsVisible) != 0;
            Get<CheckBox>("CrossOn").IsChecked = visible;
            Text("CrossState").Text = (visible ? "An" : "Aus") + ((s & Win.HotKeyOk) != 0 ? ", umschalten mit Strg+Alt+X" : s != 0 ? ", Strg+Alt+X ist schon belegt" : "");
        }

        void CloseCross()
        {
            bool keep = cross.Stay && (client.State() & Win.IsVisible) != 0;
            if (!keep) client.Quit();
        }
        // ---- memory and startup ----

        async void LoadRam()
        {
            try { Get<ItemsControl>("AppList").ItemsSource = await Task.Run(() => Apps.Top(12)); }
            catch (Exception ex) { Say(ex.Message); }
        }

        void LoadStartup()
        {
            var items = Startup.List();
            Get<ItemsControl>("StartupList").ItemsSource = items;
            Text("NoStartup").Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        async void CloseApp(AppMem a)
        {
            if (!a.Confirm)
            {
                a.Confirm = true; a.Changed();
                await Task.Delay(4000);
                a.Confirm = false; a.Changed();
                return;
            }
            Try(() => Apps.Close(a.ProcessName));
            Say(a.Name + " wird geschlossen. Falls es nach dem Speichern fragt, antworte dort.");
            await Task.Delay(2500);
            LoadRam();
        }

        // ---- development: render every page to a picture without showing a window ----

        void TakeShots(string dir)
        {
            Window.WindowStartupLocation = WindowStartupLocation.Manual;
            Window.Left = -20000; Window.Top = 0;
            Window.ShowActivated = false; Window.ShowInTaskbar = false;
            Window.Loaded += async (s, e) =>
            {
                await Task.Delay(1800);
                // Made-up numbers, so taking pictures does not use up the connection.
                ShowNetResult(new Link { Wifi = true, Channel = 100, Rssi = -64, Mbit = 585 }, new NetResult { RouterMs = 3, NetMs = 13, LoadedMs = 85, Down = 320 });
                foreach (string nav in pages.Keys)
                {
                    Get<RadioButton>(nav).IsChecked = true;
                    await Task.Delay(nav == "NavNet" ? 2600 : 900); // the live speed needs two readings
                    var root = Get<Grid>("Root");
                    var bmp = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    bmp.Render(root);
                    var png = new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(bmp));
                    using (var f = File.Create(Path.Combine(dir, nav + ".png"))) png.Save(f);
                }
                client.Quit();
                Window.Close();
            };
        }
    }

    /// <summary>Checks save and restore on throwaway registry keys, never on real settings.</summary>
    static class SelfTest
    {
        const string Key = @"Software\PulseSelfTest";

        public static int Run(string report)
        {
            var log = new List<string>();
            string file = report + ".backup.xml";
            Action<string, bool> check = (n, ok) => log.Add((ok ? "OK    " : "FEHLER ") + n);
            try
            {
                Registry.CurrentUser.DeleteSubKeyTree(Key, false);
                File.Delete(file);
                using (var k = Registry.CurrentUser.CreateSubKey(Key))
                {
                    k.SetValue("num", 7, RegistryValueKind.DWord);
                    k.SetValue("bin", new byte[] { 2, 0, 9 }, RegistryValueKind.Binary);
                    k.SetValue("tok", "A=1;B=0;", RegistryValueKind.String);
                    k.SetValue("odd", 5L, RegistryValueKind.QWord);
                }
                Func<string, object> val = n => { using (var k = Registry.CurrentUser.OpenSubKey(Key)) return k.GetValue(n); };

                var e = new Engine(file);
                e.Apply("a", x => { x.SetReg("a", Key, "num", 1, RegistryValueKind.DWord); x.SetReg("a", Key, "new", 1, RegistryValueKind.DWord); });
                e.Apply("b", x => x.SetToken("b", Key, "tok", "B", "1"));
                e.Apply("c", x => x.SetReg("c", Key, "bin", new byte[] { 3 }, RegistryValueKind.Binary));
                e.Apply("d", x => x.SetToken("d", Key, @"D:\Spiel ü\game.exe", "GpuPreference", "2"));
                check("Werte gesetzt", (int)val("num") == 1 && (int)val("new") == 1 && Engine.GetToken((string)val("tok"), "B") == "1");
                check("Andere Teile der Zeichenkette bleiben", Engine.GetToken((string)val("tok"), "A") == "1");
                e.Apply("a", x => x.SetReg("a", Key, "num", 99, RegistryValueKind.DWord));

                bool threw = false;
                try { e.Apply("f", x => { x.SetReg("f", Key, "half", 1, RegistryValueKind.DWord); x.SetReg("f", Key, "odd", 1, RegistryValueKind.DWord); }); }
                catch (InvalidOperationException) { threw = true; }
                check("Abbruch mittendrin macht alles rückgängig", threw && val("half") == null && (long)val("odd") == 5 && !e.Has("f"));

                e = new Engine(file); // like a restart of the app
                check("Sicherung übersteht Neustart", e.GroupCount == 4 && e.LoadError == null);
                check("Zurücksetzen ohne Probleme", e.RevertAll().Count == 0 && e.GroupCount == 0);
                check("Zahl ist wieder das Original", (int)val("num") == 7);
                check("Neuer Wert ist wieder weg", val("new") == null && val(@"D:\Spiel ü\game.exe") == null);
                check("Binärwert ist wieder das Original", ((byte[])val("bin")).SequenceEqual(new byte[] { 2, 0, 9 }));
                check("Zeichenkette ist wieder das Original", Engine.GetToken((string)val("tok"), "B") == "0");

                File.WriteAllText(file, "kaputt");
                e = new Engine(file);
                threw = false;
                try { e.Apply("x", x => x.SetReg("x", Key, "num", 3, RegistryValueKind.DWord)); } catch (InvalidOperationException) { threw = true; }
                check("Kaputte Sicherung sperrt Änderungen", threw && (int)val("num") == 7);

                foreach (string n in new[] { "mouse", "sticky", "anim" }) { string was = Spi.Get(n); Spi.Set(n, was, false); check("Windows-Wert " + n + " lesen und schreiben (" + was + ")", Spi.Get(n) == was); }
                string flags = Spi.Get("sticky");
                try { Spi.Set("sticky", (int.Parse(flags) ^ 4).ToString(), false); check("Shift-Popup umschalten", Spi.Get("sticky") != flags); }
                finally { Spi.Set("sticky", flags, false); }
                check("Shift-Popup ist wieder das Original", Spi.Get("sticky") == flags);

                var focus = new FocusMode(report + ".focus");
                using (Process p = Process.Start(new ProcessStartInfo("ping.exe", "-n 30 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true }))
                {
                    try
                    {
                        string was = FocusMode.Describe(p);
                        focus.Slow(p); string slow = FocusMode.Describe(p);
                        focus.Restore(p.Id); string back = FocusMode.Describe(p);
                        check("Bremsen und lösen am Testprozess: " + was + " > " + slow + " > " + back, was != slow && slow == "BelowNormal/11" && back == was);
                    }
                    finally { p.Kill(); }
                }
                Action<string> set = g => e.Apply(g, x => x.SetReg(g, Key, g, 1, RegistryValueKind.DWord));
                File.Delete(file);
                e = new Engine(file);
                set("power"); set("vrr");
                Func<string, bool, Tweak> fake = (id, rec) => new Tweak { Id = id, Recommended = rec, Check = () => Engine.ReadInt(Registry.CurrentUser, Key, id) == 1, Change = x => set(id) };
                var fakes = new List<Tweak> { fake("power", true), fake("vrr", false), fake("dvr2", true), fake("mouse2", false) };
                foreach (Tweak t in fakes) t.Refresh(e);
                var on = new List<Tweak>(); var off = new List<Tweak>();
                Tweaks.Plan(fakes, e, true, on, off);
                check("Kühl: nimmt Leistungsmodus und Bildrate zurück", string.Join(",", off.Select(t => t.Id)) == "power,vrr" && string.Join(",", on.Select(t => t.Id)) == "dvr2");
                foreach (Tweak t in off) e.Revert(t.Id);
                foreach (Tweak t in fakes) t.Refresh(e);
                on.Clear(); off.Clear();
                Tweaks.Plan(fakes, e, false, on, off);
                check("Maximal: schaltet nur Empfohlenes ein", off.Count == 0 && string.Join(",", on.Select(t => t.Id)) == "power,dvr2");
                e.RevertAll();
                string dir = report + ".data";
                Directory.CreateDirectory(dir);
                try
                {
                    File.WriteAllText(Path.Combine(dir, "backup.xml"), "alt"); File.WriteAllText(Path.Combine(dir, "owner.txt"), "PC-A");
                    Engine.MoveOldBackup(dir, "PC-B");
                    check("Fremder PC fasst die Sicherung nicht an", File.Exists(Path.Combine(dir, "backup.xml")) && !Directory.Exists(Path.Combine(dir, "PC-B")));
                    Engine.MoveOldBackup(dir, "PC-A");
                    check("Eigener PC übernimmt die Sicherung", !File.Exists(Path.Combine(dir, "backup.xml")) && File.ReadAllText(Path.Combine(dir, "PC-A", "backup.xml")) == "alt");
                }
                finally { Directory.Delete(dir, true); }
                var client = new CrossClient("-30000,-30000,-28080,-28920");
                try
                {
                    var look = new CrossSettings();
                    client.Start(look, true);
                    for (int i = 0; i < 60 && client.State() == 0; i++) Thread.Sleep(100);
                    string first = client.Describe();
                    check("Crosshair-Programm mittig: " + first, first == "-29060,-29480 40x40 klickdurchlässig ohne-Fokus vorn" && (client.State() & Win.IsVisible) != 0);
                    look.Size = 20; client.Update(look);
                    check("Crosshair ändert sich live", client.Describe().StartsWith("-29070,-29490 60x60"));
                    client.Toggle(look); bool hidden = (client.State() & Win.IsVisible) == 0;
                    client.Toggle(look); check("Crosshair aus und wieder an", hidden && (client.State() & Win.IsVisible) != 0);
                    uint pid; Win.GetWindowThreadProcessId(client.Window, out pid);
                    using (Process p = Process.GetProcessById((int)pid))
                    {
                        TimeSpan cpu = p.TotalProcessorTime; Thread.Sleep(3000); p.Refresh();
                        log.Add("INFO  Crosshair allein: privat " + p.PrivateMemorySize64 / 1048576 + " MB, belegt " + p.WorkingSet64 / 1048576 + " MB, CPU in 3 s: " + (p.TotalProcessorTime - cpu).TotalMilliseconds + " ms, WPF geladen: " + p.Modules.Cast<ProcessModule>().Any(m => m.ModuleName.StartsWith("Presentation", StringComparison.OrdinalIgnoreCase)));
                        client.Quit();
                        check("Crosshair-Programm beendet sich", p.WaitForExit(3000));
                    }
                }
                finally { client.Quit(); }
                foreach (string shape in new[] { "Kreuz", "Kreuz mit Punkt", "T-Form", "Punkt", "Kreis" })
                {
                    var look = new CrossSettings { Shape = shape, Size = 11, Gap = 3, Thickness = 4 };
                    int[] px = CrossSettings.Unpack(look.Pack()).Pixels(); int n = look.Box;
                    bool even = Enumerable.Range(0, n * n).All(i => px[i] == px[i / n * n + n - 1 - i % n] && (shape == "T-Form" || px[i] == px[(n - 1 - i / n) * n + i % n]));
                    check("Form genau mittig: " + shape, even && px.Any(v => v != 0));
                }
                string air = Wlan.Describe();
                if (air == null) log.Add("INFO  Kein WLAN verbunden, WLAN-Test übersprungen");
                else
                {
                    var w = new Wlan(report + ".wlan");
                    w.Start(); string calm = Wlan.Describe(); w.Stop(true);
                    check("WLAN-Suche pausieren und zurück: " + air + " > " + calm + " > " + Wlan.Describe(), calm.StartsWith("0,") && Wlan.Describe() == air);
                }
                check("Ping-Rechnung", Net.Median(new long[] { 9, 1, 5 }) == 5 && Net.Median(new long[] { 1, 3 }) == 2 && Net.Jitter(new long[] { 10, 20, 10 }) == 10 && double.IsNaN(Net.Median(new long[0])));
                var fine = new NetResult { RouterMs = 2, NetMs = 13, LoadedMs = 20, Down = 200 };
                var fast = new Link { Wifi = true, Channel = 100, Rssi = -55, Mbit = 585 };
                check("Tipps: gutes WLAN", Net.Advice(fast, fine, false).Single().StartsWith("Deine Verbindung ist in Ordnung"));
                check("Tipps: 2,4 GHz und schwach", Net.Advice(new Link { Wifi = true, Channel = 6, Rssi = -80, Mbit = 72 }, fine, false).Take(2).All(x => x.Contains("2,4-GHz") || x.Contains("schwach")));
                check("Tipps: Ping steigt beim Laden", Net.Advice(fast, new NetResult { NetMs = 13, LoadedMs = 90, Down = 100 }, false).Single().Contains("13 auf 90"));
                check("Tipps: 100-Mbit-Kabel", Net.Advice(new Link { Mbit = 100 }, fine, false).Single().Contains("Kabel"));
                Link here = Net.Current();
                if (here == null) log.Add("INFO  Offline, Verbindungstest übersprungen");
                else
                {
                    // A short, small download only: enough to prove it works, too little to disturb anyone.
                    NetResult got = Net.Test(here, 2, 6000000, x => { });
                    check("Verbindungstest liefert Werte", got.NetMs > 0 && !double.IsNaN(got.LoadedMs) || got.NetLoss == 100);
                    log.Add("INFO  Netz: " + (here.Wifi ? "WLAN " + here.Band + ", Signal " + here.Signal + " %" : "LAN") + ", Router " + Ui.Ms(got.RouterMs) + ", Internet " + Ui.Ms(got.NetMs) + ", beim Laden " + Ui.Ms(got.LoadedMs) + ", Kurztest " + got.Down.ToString("0") + " Mbit/s");
                }
                check("Farbregler", Ui.FromHue(0) == Color.FromRgb(255, 0, 0) && Ui.FromHue(120) == Color.FromRgb(0, 255, 0) && Ui.FromHue(240) == Color.FromRgb(0, 0, 255) && Ui.FromHue(60) == Color.FromRgb(255, 255, 0));
                log.Add("INFO  Bildschirm: " + Screen.State());
                log.Add("INFO  Leistungsmodus jetzt: " + PowerMode.Get() + ", Netzbetrieb: " + PowerMode.OnMains);
                foreach (Tweak t in Tweaks.All(focus, new Wlan(report + ".wlan"))) { t.Refresh(new Engine(report + ".none.xml")); log.Add("INFO  " + t.Title + ": " + t.State); }
                log.Add("INFO  GPU-Planung: " + Tweaks.GpuSchedulingState());
            }
            catch (Exception ex) { log.Add("FEHLER " + ex); }
            finally { Registry.CurrentUser.DeleteSubKeyTree(Key, false); File.Delete(file); }
            File.WriteAllLines(report, log);
            return log.Any(l => l.StartsWith("FEHLER")) ? 1 : 0;
        }
    }
}
