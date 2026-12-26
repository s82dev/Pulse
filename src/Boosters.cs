using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace PulseApp
{
    /// <summary>Settings Windows only takes over at once through its own function, as short texts so they can be backed up.</summary>
    static class Spi
    {
        [StructLayout(LayoutKind.Sequential)] struct Pair { public int Size, Value; }
        [DllImport("user32.dll", SetLastError = true)] static extern bool SystemParametersInfo(uint action, uint p, int[] v, uint save);
        [DllImport("user32.dll", SetLastError = true)] static extern bool SystemParametersInfo(uint action, uint p, ref Pair v, uint save);
        [DllImport("user32.dll", SetLastError = true)] static extern bool SystemParametersInfo(uint action, uint p, out int v, uint save);
        [DllImport("user32.dll", SetLastError = true)] static extern bool SystemParametersInfo(uint action, uint p, IntPtr v, uint save);

        public static string Get(string name)
        {
            if (name == "mouse")
            {
                var m = new int[3];
                Check(SystemParametersInfo(0x03, 0, m, 0));
                return string.Join(",", m);
            }
            var p = new Pair { Size = 8 };
            if (name == "sticky") { Check(SystemParametersInfo(0x3A, 8, ref p, 0)); return Num(p.Value); }
            if (name == "anim")
            {
                int client;
                Check(SystemParametersInfo(0x48, 8, ref p, 0));
                Check(SystemParametersInfo(0x1042, 0, out client, 0));
                return Num(p.Value) + "," + Num(client);
            }
            throw new ArgumentException(name);
        }

        /// <param name="keep">True stores it for the next sign-in too; false lasts for this session only.</param>
        public static void Set(string name, string value, bool keep = true)
        {
            int[] v = value.Split(',').Select(x => int.Parse(x, CultureInfo.InvariantCulture)).ToArray();
            uint save = keep ? 3u : 0u;
            var p = new Pair { Size = 8, Value = v[0] };
            if (name == "mouse") Check(SystemParametersInfo(0x04, 0, v, save));
            else if (name == "sticky") Check(SystemParametersInfo(0x3B, 8, ref p, save));
            else if (name == "anim")
            {
                Check(SystemParametersInfo(0x49, 8, ref p, save));
                Check(SystemParametersInfo(0x1043, 0, new IntPtr(v[1]), save));
            }
            else throw new ArgumentException(name);
        }

        static string Num(int v) { return v.ToString(CultureInfo.InvariantCulture); }
        static void Check(bool ok) { if (!ok) throw new InvalidOperationException("Windows hat die Einstellung nicht angenommen (Code " + Marshal.GetLastWin32Error() + ")."); }
    }

    /// <summary>
    /// Puts known background apps into the same efficiency mode Task Manager offers. The game itself and
    /// the app in front are never touched. Everything is undone when it is switched off or Pulse closes.
    /// </summary>
    class FocusMode
    {
        public const string AppNames = "Edge, Chrome, Firefox, Brave, Opera, Steam, Epic, OneDrive, Dropbox und Google Drive";
        static readonly HashSet<string> Targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "msedge", "chrome", "firefox", "brave", "opera", "steamwebhelper", "EpicGamesLauncher", "EpicWebHelper", "OneDrive", "Dropbox", "GoogleDriveFS"
        };

        [StructLayout(LayoutKind.Sequential)] struct Throttle { public uint Version, Control, State; }
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetProcessInformation(IntPtr h, int what, ref Throttle t, int size);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetProcessInformation(IntPtr h, int what, ref Throttle t, int size);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

        class Original { public DateTime Start; public string Name; public ProcessPriorityClass Priority; public Throttle Throttle; public bool HasThrottle; }

        readonly Dictionary<int, Original> changed = new Dictionary<int, Original>();
        readonly object gate = new object();
        readonly string flag;
        System.Threading.Timer timer;

        delegate void FrontChanged(IntPtr hook, uint what, IntPtr h, int obj, int child, uint thread, uint time);
        [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, FrontChanged call, uint pid, uint thread, uint flags);
        [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
        FrontChanged onFront; // kept in a field so it is not collected while Windows still calls it
        IntPtr hook;

        public FocusMode(string flagFile) { flag = flagFile; }
        public bool On { get { return timer != null; } }
        public bool WantedAtStart { get { return File.Exists(flag); } }

        public void Start()
        {
            if (timer != null) return;
            Directory.CreateDirectory(Path.GetDirectoryName(flag));
            File.WriteAllText(flag, "an");
            // Windows reports when another app comes to the front. The slow timer only catches newly started apps.
            timer = new System.Threading.Timer(x => Pass(), null, 0, 30000);
            onFront = (a, b, c, d, e, f, g) => Task.Run(() => Pass());
            hook = SetWinEventHook(3, 3, IntPtr.Zero, onFront, 0, 0, 0);
        }

        public void Stop(bool forget)
        {
            if (forget) File.Delete(flag);
            if (timer == null) return;
            if (hook != IntPtr.Zero) { UnhookWinEvent(hook); hook = IntPtr.Zero; }
            lock (gate)
            {
                timer.Dispose(); timer = null;
                foreach (int id in changed.Keys.ToList()) Restore(id);
            }
        }

        void Pass()
        {
            System.Threading.Monitor.Enter(gate);
            try
            {
                if (timer == null) return;
                uint front;
                GetWindowThreadProcessId(GetForegroundWindow(), out front);
                Process[] all = Process.GetProcesses();
                try
                {
                    string frontName = all.Where(p => p.Id == front).Select(p => p.ProcessName).FirstOrDefault();
                    var alive = new HashSet<int>(all.Select(p => p.Id));
                    foreach (int id in changed.Keys.Where(k => !alive.Contains(k)).ToList()) changed.Remove(id);
                    foreach (Process p in all.Where(x => Targets.Contains(x.ProcessName)))
                    {
                        if (p.ProcessName == frontName) Restore(p.Id);
                        else if (!changed.ContainsKey(p.Id)) Slow(p);
                    }
                }
                finally { foreach (Process p in all) p.Dispose(); }
            }
            catch (Exception) { } // a process may vanish at any moment; the next pass starts clean
            finally { System.Threading.Monitor.Exit(gate); }
        }

        public bool Slow(Process p)
        {
            try
            {
                var o = new Original { Start = p.StartTime, Name = p.ProcessName, Priority = p.PriorityClass, Throttle = new Throttle { Version = 1 } };
                // Browsers already slow down some of their own processes. Leave those alone.
                if (o.Priority != ProcessPriorityClass.Normal && o.Priority != ProcessPriorityClass.AboveNormal) return false;
                o.HasThrottle = GetProcessInformation(p.Handle, 4, ref o.Throttle, 12);
                changed[p.Id] = o;
                p.PriorityClass = ProcessPriorityClass.BelowNormal;
                var t = new Throttle { Version = 1, Control = 1, State = 1 };
                SetProcessInformation(p.Handle, 4, ref t, 12);
                return true;
            }
            catch (Exception) { return false; } // no access: skip it
        }

        public void Restore(int id)
        {
            Original o;
            if (!changed.TryGetValue(id, out o)) return;
            changed.Remove(id);
            try
            {
                using (Process p = Process.GetProcessById(id))
                {
                    if (p.StartTime != o.Start || p.ProcessName != o.Name) return; // the number now belongs to another process
                    p.PriorityClass = o.Priority;
                    var t = o.HasThrottle ? o.Throttle : new Throttle { Version = 1 };
                    SetProcessInformation(p.Handle, 4, ref t, 12);
                }
            }
            catch (Exception) { } // already closed
        }

        public static string Describe(Process p)
        {
            p.Refresh();
            var t = new Throttle { Version = 1 };
            bool ok = GetProcessInformation(p.Handle, 4, ref t, 12);
            return p.PriorityClass + "/" + (ok ? t.Control + "" + t.State : "?");
        }
    }

    /// <summary>Reads the refresh rate of the main screen. Changing it stays with Windows, which can undo a black screen.</summary>
    static class Screen
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct Mode
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
            public short SpecVersion, DriverVersion, Size, DriverExtra;
            public int Fields, X, Y, Orientation, FixedOutput;
            public short Color, Duplex, YRes, TTOption, Collate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Form;
            public short LogPixels;
            public int Bits, Width, Height, Flags, Hz, Icm1, Icm2, Icm3, Icm4, Icm5, Icm6, PanW, PanH;
        }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettings(string device, int i, ref Mode m);

        public static bool Rates(out int now, out int max)
        {
            var c = new Mode { Size = (short)Marshal.SizeOf(typeof(Mode)) };
            now = max = 0;
            if (!EnumDisplaySettings(null, -1, ref c)) return false;
            now = max = c.Hz;
            var m = new Mode { Size = c.Size };
            for (int i = 0; EnumDisplaySettings(null, i, ref m); i++)
                if (m.Width == c.Width && m.Height == c.Height && m.Hz > max) max = m.Hz;
            return now > 1;
        }

        public static string State()
        {
            int now, max;
            if (!Rates(out now, out max)) return "unbekannt";
            // 59 and 60 Hz are the same thing for Windows.
            return max - now > 1 ? now + " Hz, möglich sind " + max + " Hz" : now + " Hz, das Maximum";
        }
    }
}
