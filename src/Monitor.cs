using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace PulseApp
{
    class Sample
    {
        public double Cpu, RamPercent, RamUsedGb, RamTotalGb;
        public bool HasGpu, OnMains;
        public double Gpu, VramUsedGb, VramTotalGb;
        public int GpuTemp;
        public string GpuName;
    }

    /// <summary>Reads live load with plain Windows calls and NVIDIA's own library. No driver, no admin rights.</summary>
    class Monitor
    {
        [DllImport("kernel32.dll")]
        static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

        [StructLayout(LayoutKind.Sequential)]
        struct MemStatus
        {
            public uint Length, Load;
            public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirt, AvailVirt, AvailExt;
        }
        [DllImport("kernel32.dll")]
        static extern bool GlobalMemoryStatusEx(ref MemStatus m);

        const string Nvml = "nvml.dll";
        [StructLayout(LayoutKind.Sequential)] struct Util { public uint Gpu, Mem; }
        [StructLayout(LayoutKind.Sequential)] struct Vram { public ulong Total, Free, Used; }
        [DllImport(Nvml), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlInit_v2();
        [DllImport(Nvml), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlShutdown();
        [DllImport(Nvml), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetHandleByIndex_v2(uint i, out IntPtr d);
        [DllImport(Nvml), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetUtilizationRates(IntPtr d, out Util u);
        [DllImport(Nvml), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetTemperature(IntPtr d, int sensor, out uint t);
        [DllImport(Nvml), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetMemoryInfo(IntPtr d, out Vram m);
        [DllImport(Nvml, CharSet = CharSet.Ansi), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetName(IntPtr d, StringBuilder s, uint len);

        readonly object gate = new object();
        long lastIdle, lastTotal;
        bool gpuOpen, gpuMissing;
        IntPtr gpu;
        string gpuName;

        public static string CpuName()
        {
            using (var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
            {
                string n = k == null ? null : k.GetValue("ProcessorNameString") as string;
                if (n == null) return "Prozessor";
                int cut = n.IndexOf(" with ", StringComparison.Ordinal);
                return (cut > 0 ? n.Substring(0, cut) : n).Trim();
            }
        }

        public Sample Read()
        {
            lock (gate)
            {
                var s = new Sample { OnMains = PowerMode.OnMains };
                long idle, kernel, user;
                if (GetSystemTimes(out idle, out kernel, out user))
                {
                    long total = kernel + user; // kernel time already contains idle time
                    if (lastTotal != 0 && total > lastTotal)
                        s.Cpu = Math.Max(0, Math.Min(100, 100.0 * (1 - (double)(idle - lastIdle) / (total - lastTotal))));
                    lastIdle = idle; lastTotal = total;
                }
                var m = new MemStatus { Length = (uint)Marshal.SizeOf(typeof(MemStatus)) };
                if (GlobalMemoryStatusEx(ref m))
                {
                    s.RamPercent = m.Load;
                    s.RamTotalGb = m.TotalPhys / 1073741824.0;
                    s.RamUsedGb = (m.TotalPhys - m.AvailPhys) / 1073741824.0;
                }
                // Asking a laptop GPU for its load keeps it awake, so on battery it is left to sleep.
                if (s.OnMains) ReadGpu(s); else CloseGpu();
                return s;
            }
        }

        void ReadGpu(Sample s)
        {
            if (gpuMissing) return;
            try
            {
                if (!gpuOpen)
                {
                    if (nvmlInit_v2() != 0) { gpuMissing = true; return; }
                    gpuOpen = true;
                    if (nvmlDeviceGetHandleByIndex_v2(0, out gpu) != 0) { CloseGpu(); gpuMissing = true; return; }
                    var name = new StringBuilder(96);
                    gpuName = nvmlDeviceGetName(gpu, name, 96) == 0 ? name.ToString().Replace("NVIDIA ", "").Replace(" GPU", "") : "NVIDIA-Grafik";
                }
                Util u; uint t; Vram v;
                if (nvmlDeviceGetUtilizationRates(gpu, out u) != 0) return;
                s.HasGpu = true;
                s.Gpu = u.Gpu;
                s.GpuName = gpuName;
                if (nvmlDeviceGetTemperature(gpu, 0, out t) == 0) s.GpuTemp = (int)t;
                if (nvmlDeviceGetMemoryInfo(gpu, out v) == 0) { s.VramUsedGb = v.Used / 1073741824.0; s.VramTotalGb = v.Total / 1073741824.0; }
            }
            catch (DllNotFoundException) { gpuMissing = true; }
            catch (EntryPointNotFoundException) { gpuMissing = true; }
        }

        void CloseGpu()
        {
            if (gpuOpen) { nvmlShutdown(); gpuOpen = false; }
        }

        /// <summary>Lets the GPU sleep while Pulse is minimized.</summary>
        public void Pause() { lock (gate) { CloseGpu(); lastTotal = 0; } }
    }

    class AppMem : Vm
    {
        public string Name { get; set; }
        public string ProcessName;
        public double Mb;
        public double Share { get; set; }
        public int Count;
        public bool CanClose { get; set; }
        public bool Confirm;
        public string Size { get { return Mb >= 1000 ? (Mb / 1024).ToString("0.0") + " GB" : Mb.ToString("0") + " MB"; } }
        public string Detail { get { return Count == 1 ? "1 Prozess" : Count + " Prozesse"; } }
        public string CloseText { get { return Confirm ? "Wirklich?" : "Schließen"; } }
    }

    static class Apps
    {
        static readonly HashSet<string> Protected = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "explorer", "dwm", "csrss", "winlogon", "sihost", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost",
            "TextInputHost", "ApplicationFrameHost", "SystemSettings", "Taskmgr", "LockApp", "ctfmon", "SecurityHealthSystray"
        };

        public static List<AppMem> Top(int count)
        {
            Process me = Process.GetCurrentProcess();
            Process[] all = Process.GetProcesses();
            try
            {
                var list = new List<AppMem>();
                foreach (var g in all.Where(p => p.Id > 4 && p.SessionId == me.SessionId && p.Id != me.Id).GroupBy(p => p.ProcessName))
                {
                    long bytes = 0; bool window = false;
                    foreach (Process p in g)
                    {
                        try { bytes += p.WorkingSet64; window |= p.MainWindowHandle != IntPtr.Zero; }
                        catch (InvalidOperationException) { } // ended meanwhile
                    }
                    list.Add(new AppMem { ProcessName = g.Key, Name = g.Key, Mb = bytes / 1048576.0, Count = g.Count(), CanClose = window && !Protected.Contains(g.Key) });
                }
                var top = list.OrderByDescending(a => a.Mb).Take(count).ToList();
                double max = top.Count == 0 ? 1 : top[0].Mb;
                foreach (AppMem a in top)
                {
                    a.Share = 100 * a.Mb / max;
                    a.Name = Friendly(all.First(p => p.ProcessName == a.ProcessName));
                }
                return top;
            }
            finally { foreach (Process p in all) p.Dispose(); me.Dispose(); }
        }

        static string Friendly(Process p)
        {
            try
            {
                string d = p.MainModule.FileVersionInfo.FileDescription;
                return string.IsNullOrWhiteSpace(d) ? p.ProcessName : d.Trim();
            }
            catch (Exception) { return p.ProcessName; } // protected process: plain name is fine
        }

        /// <summary>Same as clicking the X: the app may still ask to save. Nothing is killed.</summary>
        public static void Close(string processName)
        {
            foreach (Process p in Process.GetProcessesByName(processName))
                using (p)
                {
                    try { if (p.MainWindowHandle != IntPtr.Zero) p.CloseMainWindow(); }
                    catch (InvalidOperationException) { }
                }
        }
    }

    class StartupItem : Vm
    {
        public string Name { get; set; }
        public string Label { get { return Name.StartsWith("MicrosoftEdgeAutoLaunch", StringComparison.Ordinal) ? "Microsoft Edge" : Name; } }
        public string Command { get; set; }
        public bool IsOn { get; set; }
        public string State { get { return IsOn ? "Startet mit" : "Startet nicht mit"; } }
    }

    static class Startup
    {
        const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

        public static List<StartupItem> List()
        {
            var items = new List<StartupItem>();
            using (var run = Registry.CurrentUser.OpenSubKey(Run))
            using (var ok = Registry.CurrentUser.OpenSubKey(Approved))
            {
                if (run == null) return items;
                foreach (string n in run.GetValueNames().Where(x => x.Length > 0).OrderBy(x => x))
                {
                    byte[] flag = ok == null ? null : ok.GetValue(n) as byte[];
                    items.Add(new StartupItem { Name = n, Command = Convert.ToString(run.GetValue(n)), IsOn = flag == null || flag.Length == 0 || (flag[0] & 1) == 0 });
                }
            }
            return items;
        }

        /// <summary>Uses the same switch as Task Manager; the entry itself stays.</summary>
        public static void Set(Engine e, StartupItem item, bool on)
        {
            var data = new byte[12];
            data[0] = (byte)(on ? 2 : 3);
            if (!on) BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(data, 4);
            string group = "startup:" + item.Name;
            e.Apply(group, x => x.SetReg(group, Approved, item.Name, data, RegistryValueKind.Binary));
        }
    }
}
