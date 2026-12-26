using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace PulseApp
{
    /// <summary>
    /// Talks to the Windows Wi-Fi service. Reads channel and signal only, never the network name, because
    /// Windows treats the name as a location. Quiet mode ends by itself as soon as Pulse closes.
    /// </summary>
    class Wlan
    {
        const int Scan = 2, Streaming = 3, Channel = 8, Rssi = 0x10000102, InfoSize = 532;
        [DllImport("wlanapi.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern uint WlanOpenHandle(uint v, IntPtr r, out uint n, out IntPtr h);
        [DllImport("wlanapi.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern uint WlanCloseHandle(IntPtr h, IntPtr r);
        [DllImport("wlanapi.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern uint WlanEnumInterfaces(IntPtr h, IntPtr r, out IntPtr list);
        [DllImport("wlanapi.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern uint WlanQueryInterface(IntPtr h, ref Guid g, int op, IntPtr r, out int size, out IntPtr data, IntPtr type);
        [DllImport("wlanapi.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern uint WlanSetInterface(IntPtr h, ref Guid g, int op, int size, ref int data, IntPtr r);
        [DllImport("wlanapi.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern void WlanFreeMemory(IntPtr p);

        readonly object gate = new object();
        readonly string flag;
        IntPtr quiet; // Windows keeps the setting exactly as long as this stays open

        public Wlan(string flagFile)
        {
            flag = flagFile;
            NetworkChange.NetworkAddressChanged += (s, e) => { lock (gate) { if (quiet != IntPtr.Zero) Calm(quiet); } };
        }

        public bool On { get { return quiet != IntPtr.Zero; } }
        public bool WantedAtStart { get { return File.Exists(flag); } }

        static IntPtr Open()
        {
            uint n; IntPtr h;
            try { return WlanOpenHandle(2, IntPtr.Zero, out n, out h) == 0 ? h : IntPtr.Zero; }
            catch (DllNotFoundException) { return IntPtr.Zero; }
        }

        static List<Guid> Connected(IntPtr h)
        {
            var found = new List<Guid>();
            IntPtr list;
            if (h == IntPtr.Zero || WlanEnumInterfaces(h, IntPtr.Zero, out list) != 0) return found;
            for (int i = 0; i < Marshal.ReadInt32(list); i++)
            {
                IntPtr p = IntPtr.Add(list, 8 + i * InfoSize);
                if (Marshal.ReadInt32(p, InfoSize - 4) == 1) found.Add((Guid)Marshal.PtrToStructure(p, typeof(Guid)));
            }
            WlanFreeMemory(list);
            return found;
        }

        static int? Query(IntPtr h, Guid g, int op)
        {
            int size; IntPtr d;
            if (WlanQueryInterface(h, ref g, op, IntPtr.Zero, out size, out d, IntPtr.Zero) != 0) return null;
            int v = Marshal.ReadInt32(d);
            WlanFreeMemory(d);
            return v;
        }

        public static bool Read(out int? channel, out int? rssi)
        {
            channel = rssi = null;
            IntPtr h = Open();
            if (h == IntPtr.Zero) return false;
            try
            {
                var all = Connected(h);
                if (all.Count == 0) return false;
                channel = Query(h, all[0], Channel);
                rssi = Query(h, all[0], Rssi);
                return true;
            }
            finally { WlanCloseHandle(h, IntPtr.Zero); }
        }

        static bool Calm(IntPtr h)
        {
            bool ok = false;
            foreach (Guid x in Connected(h))
            {
                Guid g = x;
                int off = 0, on = 1;
                ok |= WlanSetInterface(h, ref g, Scan, 4, ref off, IntPtr.Zero) == 0;
                WlanSetInterface(h, ref g, Streaming, 4, ref on, IntPtr.Zero); // optional, not every card offers it
            }
            return ok;
        }

        public void Start()
        {
            lock (gate)
            {
                if (quiet != IntPtr.Zero) return;
                IntPtr h = Open();
                if (h == IntPtr.Zero || !Calm(h))
                {
                    if (h != IntPtr.Zero) WlanCloseHandle(h, IntPtr.Zero);
                    throw new InvalidOperationException("Deine WLAN-Karte lässt das nicht zu, oder du bist nicht im WLAN.");
                }
                quiet = h;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(flag));
            File.WriteAllText(flag, "an");
        }

        public void Stop(bool forget)
        {
            if (forget) File.Delete(flag);
            lock (gate)
            {
                if (quiet == IntPtr.Zero) return;
                WlanCloseHandle(quiet, IntPtr.Zero);
                quiet = IntPtr.Zero;
            }
        }

        /// <summary>For the test: "scan,streaming" as Windows reports it right now.</summary>
        public static string Describe()
        {
            IntPtr h = Open();
            try { var all = Connected(h); return all.Count == 0 ? null : Query(h, all[0], Scan) + "," + Query(h, all[0], Streaming); }
            finally { if (h != IntPtr.Zero) WlanCloseHandle(h, IntPtr.Zero); }
        }
    }

    class Link
    {
        public string Id;
        public bool Wifi;
        public int? Channel, Rssi;
        public double Mbit;
        public IPAddress Router;
        public long Received, Sent;

        public string Band { get { return Channel == null ? "" : Channel <= 14 ? "2,4 GHz" : "5 oder 6 GHz"; } }
        public int? Signal { get { return Rssi == null ? (int?)null : Math.Max(0, Math.Min(100, 2 * (Rssi.Value + 100))); } }
    }

    class NetResult
    {
        public double RouterMs = double.NaN, RouterJitter, NetMs = double.NaN, NetJitter, NetLoss, LoadedMs = double.NaN, Down = double.NaN;
    }

    static class Net
    {
        const string Target = "1.1.1.1"; // Cloudflare, also used for the download below
        const string Source = "https://speed.cloudflare.com/__down?bytes=50000000";
        [DllImport("iphlpapi.dll")] static extern int GetBestInterface(uint address, out uint index);

        /// <summary>The connection Windows really uses for the internet, or null when offline.</summary>
        public static Link Current()
        {
            uint best;
            if (GetBestInterface(BitConverter.ToUInt32(IPAddress.Parse(Target).GetAddressBytes(), 0), out best) != 0) return null;
            foreach (NetworkInterface n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback || !n.Supports(NetworkInterfaceComponent.IPv4)) continue;
                IPInterfaceProperties p = n.GetIPProperties();
                if (p.GetIPv4Properties() == null || p.GetIPv4Properties().Index != best) continue;
                IPInterfaceStatistics s = n.GetIPStatistics();
                var l = new Link
                {
                    Id = n.Id, Mbit = n.Speed / 1e6, Received = s.BytesReceived, Sent = s.BytesSent, Wifi = n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211,
                    Router = p.GatewayAddresses.Select(g => g.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any))
                };
                if (l.Wifi) Wlan.Read(out l.Channel, out l.Rssi);
                return l;
            }
            return null;
        }

        static List<long> PingMany(string host, int count, Func<bool> goOn, out int lost)
        {
            var times = new List<long>();
            lost = 0;
            using (var p = new Ping())
                for (int i = 0; i < count && goOn(); i++)
                {
                    try
                    {
                        PingReply r = p.Send(host, 1000);
                        if (r.Status == IPStatus.Success) times.Add(r.RoundtripTime); else lost++;
                    }
                    catch (PingException) { lost++; }
                    Thread.Sleep(80);
                }
            return times;
        }

        public static double Median(IEnumerable<long> v)
        {
            var s = v.OrderBy(x => x).ToList();
            return s.Count == 0 ? double.NaN : s.Count % 2 == 1 ? s[s.Count / 2] : (s[s.Count / 2 - 1] + s[s.Count / 2]) / 2.0;
        }

        /// <summary>Average jump from one ping to the next: what you notice as stutter.</summary>
        public static double Jitter(IList<long> v)
        {
            return v.Count < 2 ? 0 : Enumerable.Range(1, v.Count - 1).Average(i => (double)Math.Abs(v[i] - v[i - 1]));
        }

        public static NetResult Test(Link link, double seconds, long maxBytes, Action<string> step)
        {
            var r = new NetResult();
            int lost;
            if (link.Router != null)
            {
                step("Prüfe den Weg zum Router");
                var t = PingMany(link.Router.ToString(), 15, () => true, out lost);
                r.RouterMs = Median(t); r.RouterJitter = Jitter(t); // some routers ignore pings, then this stays empty
            }
            step("Prüfe den Weg ins Internet");
            var n = PingMany(Target, 20, () => true, out lost);
            r.NetMs = Median(n); r.NetJitter = Jitter(n); r.NetLoss = 100.0 * lost / 20;

            step("Messe den Download");
            long total = 0;
            bool done = false;
            var clock = Stopwatch.StartNew();
            ServicePointManager.DefaultConnectionLimit = Math.Max(8, ServicePointManager.DefaultConnectionLimit);
            Func<bool> running = () => !Volatile.Read(ref done) && clock.Elapsed.TotalSeconds < seconds && Interlocked.Read(ref total) < maxBytes;
            var loads = Enumerable.Range(0, 4).Select(i => Task.Factory.StartNew(() =>
            {
                var buffer = new byte[65536];
                try
                {
                    while (running())
                    {
                        var q = (HttpWebRequest)WebRequest.Create(Source);
                        q.UserAgent = "speedtest"; q.Timeout = 4000; q.ReadWriteTimeout = 4000;
                        using (WebResponse a = q.GetResponse())
                        using (Stream s = a.GetResponseStream())
                        {
                            int got;
                            while (running() && (got = s.Read(buffer, 0, buffer.Length)) > 0) Interlocked.Add(ref total, got);
                            q.Abort(); // do not wait for the unread rest
                        }
                    }
                }
                catch (WebException) { }
                catch (IOException) { }
            }, TaskCreationOptions.LongRunning)).ToArray();
            int ignore;
            var pings = Task.Factory.StartNew(() => PingMany(Target, 200, running, out ignore), TaskCreationOptions.LongRunning);

            // The first moments only speed up, so they do not count.
            double warm = Math.Min(1.2, seconds / 3);
            while (running() && clock.Elapsed.TotalSeconds < warm) Thread.Sleep(20);
            long before = Interlocked.Read(ref total); double from = clock.Elapsed.TotalSeconds;
            while (running()) Thread.Sleep(20);
            long after = Interlocked.Read(ref total); double to = clock.Elapsed.TotalSeconds;
            Volatile.Write(ref done, true);
            Task.WaitAll(loads.Concat(new Task[] { pings }).ToArray(), 6000);
            if (after > before && to - from > 0.3) r.Down = (after - before) * 8 / 1e6 / (to - from);
            if (after > 0 && pings.IsCompleted) r.LoadedMs = Median(pings.Result.Skip(5));
            return r;
        }

        /// <summary>Turns numbers into what to do next, most important first.</summary>
        public static List<string> Advice(Link l, NetResult r, bool appsSlowed)
        {
            var a = new List<string>();
            if (double.IsNaN(r.NetMs)) { a.Add("Keine Antwort aus dem Internet. Prüf Router, Kabel oder VPN."); return a; }
            if (r.NetLoss >= 5) a.Add("Es gehen Datenpakete verloren (" + r.NetLoss.ToString("0") + " %). Das macht Lags. Starte den Router neu und teste noch mal.");
            if (l.Wifi && l.Channel != null && l.Channel <= 14) a.Add("Du bist im langsamen 2,4-GHz-WLAN. Nimm das 5-GHz-WLAN deines Routers, das bringt am meisten.");
            if (l.Wifi && l.Rssi != null && l.Rssi < -70) a.Add("Das WLAN-Signal ist schwach. Geh näher an den Router oder stell ihn freier auf.");
            if (l.Wifi && (r.RouterMs > 10 || r.RouterJitter > 8)) a.Add("Schon der Weg zum Router schwankt. Das liegt am WLAN, nicht am Internetanschluss. Ein LAN-Kabel löst das.");
            if (!l.Wifi && l.Mbit > 0 && l.Mbit <= 100) a.Add("Dein LAN läuft nur mit 100 Mbit/s. Meist ist das Kabel schuld, nimm eins mit Cat 5e oder besser.");
            if (r.LoadedMs - r.NetMs > 30) a.Add("Bei Downloads steigt dein Ping von " + r.NetMs.ToString("0") + " auf " + r.LoadedMs.ToString("0") + " ms. Lade nicht beim Zocken, oder begrenze das Tempo in Steam oder Epic.");
            if (double.IsNaN(r.Down)) a.Add("Der Download-Test kam nicht durch. Versuch es gleich noch mal.");
            else if (l.Wifi && l.Mbit > 0 && r.Down > 0.5 * l.Mbit) a.Add("Mehr gibt dein WLAN gerade nicht her. Schneller geht es nur per LAN-Kabel oder näher am Router.");
            if (appsSlowed) a.Add("„Hintergrund-Apps bremsen“ ist an. Für große Downloads mit Epic oder im Browser schalte es kurz aus.");
            if (a.Count == 0) a.Add("Deine Verbindung ist in Ordnung. Laden Spiele trotzdem langsam, liegt es am Server oder am eingestellten Limit in Steam oder Epic.");
            return a;
        }
    }
}
