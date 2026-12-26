using System;
using System.Collections.Generic;
using System.ComponentModel;
using Microsoft.Win32;

namespace PulseApp
{
    class Vm : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        public void Changed() { var h = PropertyChanged; if (h != null) h(this, new PropertyChangedEventArgs(null)); }
    }

    class Tweak : Vm
    {
        public string Id { get; set; }
        public string Area { get; set; }
        public string Title { get; set; }
        public string Desc { get; set; }
        public string Effect { get; set; }
        public bool Recommended;
        public bool MainsOnly;
        public Func<bool> Check;
        public Action<Engine> Change;
        /// <summary>Set for boosters that only run while Pulse is open and so need no backup.</summary>
        public Action Stop;

        public bool IsOn { get; private set; }
        public bool CanToggle { get; private set; }
        public string State { get; private set; }

        public void Refresh(Engine engine)
        {
            bool mine = engine.Has(Id);
            try
            {
                IsOn = Check();
                CanToggle = !IsOn || mine || Stop != null;
                State = !IsOn ? "Aus" : Stop != null ? "An, solange Pulse läuft" : mine ? "An, von Pulse" : "War schon an";
                if (MainsOnly && !PowerMode.OnMains) { CanToggle = false; State = "Nur am Netzteil"; }
            }
            catch (Exception)
            {
                IsOn = false; CanToggle = false; State = "Hier nicht verfügbar";
            }
            Changed();
        }
    }

    static class Tweaks
    {
        /// <summary>
        /// What the boost button still has to do. The cool profile leaves out the power mode and takes back
        /// what Pulse itself switched on and what costs heat or can hold the frame rate back.
        /// </summary>
        public static void Plan(IEnumerable<Tweak> all, Engine engine, bool cool, List<Tweak> on, List<Tweak> off)
        {
            foreach (Tweak t in all)
            {
                bool hot = t.Id == "power" || t.Id == "vrr";
                if (cool && hot) { if (t.IsOn && t.CanToggle && engine.Has(t.Id)) off.Add(t); }
                else if (t.Recommended && !t.IsOn && t.CanToggle) on.Add(t);
            }
        }

        const string GameBar = @"Software\Microsoft\GameBar";
        const string Dvr = @"Software\Microsoft\Windows\CurrentVersion\GameDVR";
        const string GameStore = @"System\GameConfigStore";
        const string Personalize = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        public const string GpuPrefs = @"Software\Microsoft\DirectX\UserGpuPreferences";
        const string DxGlobal = "DirectXUserGlobalSettings";

        public static List<Tweak> All(FocusMode focus, Wlan wlan)
        {
            RegistryKey cu = Registry.CurrentUser;
            return new List<Tweak>
            {
                new Tweak {
                    Id = "power", Area = "CPU", Title = "Leistungsmodus: Beste Leistung", Recommended = true, MainsOnly = true,
                    Desc = "Prozessor taktet schneller hoch und bleibt länger oben. Der Laptop wird dabei lauter und wärmer.",
                    Effect = "Spürbar",
                    Check = () => PowerMode.Get() == PowerMode.Best,
                    Change = e => e.SetPowerMode("power", PowerMode.Best) },
                new Tweak {
                    Id = "gamemode", Area = "CPU", Title = "Windows-Spielmodus", Recommended = true,
                    Desc = "Windows gibt dem Spiel Vorrang und hält Updates zurück, solange du spielst.",
                    Effect = "Klein",
                    Check = () => (Engine.ReadInt(cu, GameBar, "AutoGameModeEnabled") ?? 1) == 1,
                    Change = e => e.SetReg("gamemode", GameBar, "AutoGameModeEnabled", 1, RegistryValueKind.DWord) },
                new Tweak {
                    Id = "focus", Area = "CPU", Title = "Hintergrund-Apps bremsen", Recommended = true,
                    Desc = "Dein Spiel bekommt Vorrang vor " + FocusMode.AppNames + ". Holst du eine davon nach vorn, läuft sie wieder normal.",
                    Effect = "Spürbar, wenn die CPU voll ist",
                    Check = () => focus.On,
                    Change = e => focus.Start(),
                    Stop = () => focus.Stop(true) },
                new Tweak {
                    Id = "wlan", Area = "WLAN", Title = "WLAN-Suche pausieren", Recommended = true,
                    Desc = "Windows sucht nebenbei nach anderen WLANs, das kann kurze Lags machen. Lass das aus, wenn du mit dem Laptop durchs Haus läufst und mehrere Router hast.",
                    Effect = "Weniger Lag-Spitzen",
                    Check = () => { int? c, s; if (!wlan.On && !Wlan.Read(out c, out s)) throw new InvalidOperationException(); return wlan.On; },
                    Change = e => wlan.Start(),
                    Stop = () => wlan.Stop(true) },
                new Tweak {
                    Id = "dvr", Area = "GPU", Title = "Xbox-Aufnahme abschalten", Recommended = true,
                    Desc = "Schaltet Clips und Hintergrundaufnahme der Game Bar ab. Lass das aus, wenn du damit aufnimmst.",
                    Effect = "Spürbar, falls Aufnahme lief",
                    Check = () => Engine.ReadInt(cu, Dvr, "AppCaptureEnabled") == 0 && Engine.ReadInt(cu, GameStore, "GameDVR_Enabled") == 0,
                    Change = e => {
                        e.SetReg("dvr", Dvr, "AppCaptureEnabled", 0, RegistryValueKind.DWord);
                        e.SetReg("dvr", GameStore, "GameDVR_Enabled", 0, RegistryValueKind.DWord); } },
                new Tweak {
                    Id = "windowed", Area = "GPU", Title = "Optimierung für Fenster-Spiele", Recommended = true,
                    Desc = "Weniger Verzögerung bei DirectX-10- und -11-Spielen im Fenster oder randlosen Vollbild.",
                    Effect = "Spürbar im Fenstermodus",
                    Check = () => Engine.GetToken(Engine.ReadString(GpuPrefs, DxGlobal), "SwapEffectUpgradeEnable") == "1",
                    Change = e => e.SetToken("windowed", GpuPrefs, DxGlobal, "SwapEffectUpgradeEnable", "1") },
                new Tweak {
                    Id = "vrr", Area = "GPU", Title = "Variable Bildrate", Recommended = false,
                    Desc = "Das Bild reißt weniger. Kann aber die FPS begrenzen: Schalte es aus, wenn sie schwanken oder niedriger sind als vorher.",
                    Effect = "Ruhigeres Bild, evtl. weniger FPS",
                    Check = () => Engine.GetToken(Engine.ReadString(GpuPrefs, DxGlobal), "VRROptimizeEnable") == "1",
                    Change = e => e.SetToken("vrr", GpuPrefs, DxGlobal, "VRROptimizeEnable", "1") },
                new Tweak {
                    Id = "mouse", Area = "Maus", Title = "Mausbeschleunigung abschalten", Recommended = false,
                    Desc = "Gleiche Handbewegung, gleiche Strecke. Gut zum Zielen, fühlt sich am Anfang aber ungewohnt an.",
                    Effect = "Genaueres Zielen",
                    Check = () => Spi.Get("mouse").EndsWith(",0", StringComparison.Ordinal),
                    Change = e => e.SetSpi("mouse", "mouse", "0,0,0") },
                new Tweak {
                    Id = "sticky", Area = "Taste", Title = "Shift-Popup abschalten", Recommended = false,
                    Desc = "Fünfmal Shift wirft dich nicht mehr mit der Einrastfunktion aus dem Spiel.",
                    Effect = "Keine Unterbrechung",
                    Check = () => (int.Parse(Spi.Get("sticky")) & 4) == 0,
                    Change = e => e.SetSpi("sticky", "sticky", (int.Parse(Spi.Get("sticky")) & ~4).ToString()) },
                new Tweak {
                    Id = "anim", Area = "Optik", Title = "Windows-Animationen abschalten", Recommended = false,
                    Desc = "Fenster und Menüs springen sofort auf. Im Spiel selbst ändert das nichts.",
                    Effect = "Windows wirkt schneller",
                    Check = () => Spi.Get("anim") == "0,0",
                    Change = e => e.SetSpi("anim", "anim", "0,0") },
                new Tweak {
                    Id = "transparency", Area = "Optik", Title = "Transparenz-Effekte abschalten", Recommended = false,
                    Desc = "Taskleiste und Startmenü ohne Milchglas. Reine Geschmackssache, beim Boost nicht dabei.",
                    Effect = "Sehr klein",
                    Check = () => Engine.ReadInt(cu, Personalize, "EnableTransparency") == 0,
                    Change = e => e.SetReg("transparency", Personalize, "EnableTransparency", 0, RegistryValueKind.DWord) }
            };
        }

        /// <summary>Read only: changing this needs admin rights, so Pulse leaves it to Windows Settings.</summary>
        public static string GpuSchedulingState()
        {
            int? v = Engine.ReadInt(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode");
            return v == 2 ? "Ist an" : v == 1 ? "Ist aus" : "Status unbekannt";
        }
    }
}
