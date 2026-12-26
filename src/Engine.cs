using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using Microsoft.Win32;

namespace PulseApp
{
    /// <summary>One original value, stored before Pulse changes it.</summary>
    class BackupEntry
    {
        public string Group, Kind, Path, Name, Token, RegKind, Value;
        public bool Existed;
    }

    /// <summary>
    /// The only place in Pulse that changes settings. It writes to HKEY_CURRENT_USER and the
    /// Windows power mode, never to system-wide keys, and always saves the original first.
    /// </summary>
    class Engine
    {
        readonly string file;
        readonly List<BackupEntry> entries = new List<BackupEntry>();
        public string LoadError;

        public Engine(string backupFile)
        {
            file = backupFile;
            try { Load(); }
            catch (Exception ex) { LoadError = ex.Message; }
        }

        /// <summary>Next to Pulse.exe, so nothing is stored on the system drive.</summary>
        public static string DefaultFile
        {
            get { return Path.Combine(DataDir, Environment.MachineName, "backup.xml"); }
        }

        public static string DataDir { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data"); } }

        /// <summary>
        /// Early versions kept one backup for all PCs. It moves to the PC named in owner.txt and to no other,
        /// because restoring it elsewhere would write the wrong values.
        /// </summary>
        public static void MoveOldBackup(string dataDir, string machine)
        {
            string owner = Path.Combine(dataDir, "owner.txt");
            if (!File.Exists(owner) || File.ReadAllText(owner).Trim() != machine) return;
            string target = Path.Combine(dataDir, machine);
            Directory.CreateDirectory(target);
            foreach (string name in new[] { "backup.xml", "focus.on" })
            {
                string from = Path.Combine(dataDir, name), to = Path.Combine(target, name);
                if (File.Exists(from) && !File.Exists(to)) File.Move(from, to);
            }
            File.Delete(owner);
        }

        public bool Has(string group) { return entries.Any(e => e.Group == group); }
        public int GroupCount { get { return entries.Select(e => e.Group).Distinct().Count(); } }
        public List<string> Groups(string prefix)
        {
            return entries.Select(e => e.Group).Where(g => g.StartsWith(prefix, StringComparison.Ordinal)).Distinct().ToList();
        }

        /// <summary>Runs a change; if any part fails, what was already changed is put back.</summary>
        public void Apply(string group, Action<Engine> change)
        {
            if (LoadError != null)
                throw new InvalidOperationException("Die Sicherungsdatei ist nicht lesbar, deshalb ändert Pulse nichts: " + file);
            bool fresh = !Has(group);
            try { change(this); }
            catch
            {
                if (fresh) { try { Revert(group); } catch { } }
                throw;
            }
        }

        public void SetReg(string group, string path, string name, object value, RegistryValueKind kind)
        {
            Remember(ReadReg(group, path, name));
            using (var k = Registry.CurrentUser.CreateSubKey(path)) k.SetValue(name, value, kind);
        }

        /// <summary>Changes one "Key=Value;" part of a string and leaves the other parts alone.</summary>
        public void SetToken(string group, string path, string name, string token, string value)
        {
            string old = GetToken(ReadString(path, name), token);
            Remember(new BackupEntry { Group = group, Kind = "token", Path = path, Name = name, Token = token, Existed = old != null, Value = old ?? "" });
            WriteToken(path, name, token, value);
        }

        public void SetPowerMode(string group, Guid mode)
        {
            Remember(new BackupEntry { Group = group, Kind = "power", Path = "", Name = "", Existed = true, Value = PowerMode.Get().ToString() });
            PowerMode.Set(mode);
        }

        public void SetSpi(string group, string name, string value)
        {
            Remember(new BackupEntry { Group = group, Kind = "spi", Path = "", Name = name, Existed = true, Value = Spi.Get(name) });
            Spi.Set(name, value);
        }

        public void Revert(string group)
        {
            foreach (var e in entries.Where(x => x.Group == group).Reverse().ToList())
            {
                if (e.Kind == "reg") RestoreReg(e);
                else if (e.Kind == "token") WriteToken(e.Path, e.Name, e.Token, e.Existed ? e.Value : null);
                else if (e.Kind == "spi") Spi.Set(e.Name, e.Value);
                else if (e.Kind == "power")
                {
                    // Windows stores this separately for mains and battery, so restore it on the side it was set.
                    if (!PowerMode.OnMains) throw new InvalidOperationException("Schließ das Netzteil an, dann stellt Pulse den Leistungsmodus zurück.");
                    PowerMode.Set(new Guid(e.Value));
                }
                entries.Remove(e);
                Save();
            }
        }

        /// <summary>Reverts everything it can and returns the problems for the rest.</summary>
        public List<string> RevertAll()
        {
            var problems = new List<string>();
            foreach (string g in entries.Select(e => e.Group).Distinct().ToList())
            {
                try { Revert(g); }
                catch (Exception ex) { problems.Add(ex.Message); }
            }
            return problems;
        }

        void Remember(BackupEntry e)
        {
            bool known = entries.Any(x => x.Group == e.Group && x.Kind == e.Kind && x.Path == e.Path && x.Name == e.Name && x.Token == e.Token);
            if (known) return; // keep the true original
            entries.Add(e);
            try { Save(); }
            catch { entries.Remove(e); throw; }
        }

        static BackupEntry ReadReg(string group, string path, string name)
        {
            var e = new BackupEntry { Group = group, Kind = "reg", Path = path, Name = name, Value = "" };
            using (var k = Registry.CurrentUser.OpenSubKey(path))
            {
                object v = k == null ? null : k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (v == null) return e;
                RegistryValueKind kind = k.GetValueKind(name);
                e.Existed = true;
                e.RegKind = kind.ToString();
                if (kind == RegistryValueKind.DWord) e.Value = ((int)v).ToString(CultureInfo.InvariantCulture);
                else if (kind == RegistryValueKind.Binary) e.Value = Convert.ToBase64String((byte[])v);
                else if (kind == RegistryValueKind.String || kind == RegistryValueKind.ExpandString) e.Value = (string)v;
                else throw new InvalidOperationException("Unerwarteter Registry-Typ, Pulse lässt diesen Wert in Ruhe: " + name);
            }
            return e;
        }

        static void RestoreReg(BackupEntry e)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(e.Path))
            {
                if (!e.Existed) { k.DeleteValue(e.Name, false); return; }
                var kind = (RegistryValueKind)Enum.Parse(typeof(RegistryValueKind), e.RegKind);
                object v = e.Value;
                if (kind == RegistryValueKind.DWord) v = int.Parse(e.Value, CultureInfo.InvariantCulture);
                else if (kind == RegistryValueKind.Binary) v = Convert.FromBase64String(e.Value);
                k.SetValue(e.Name, v, kind);
            }
        }

        public static string ReadString(string path, string name)
        {
            using (var k = Registry.CurrentUser.OpenSubKey(path)) return k == null ? null : k.GetValue(name) as string;
        }

        public static int? ReadInt(RegistryKey root, string path, string name)
        {
            using (var k = root.OpenSubKey(path))
            {
                object v = k == null ? null : k.GetValue(name);
                return v is int ? (int?)(int)v : null;
            }
        }

        public static string GetToken(string all, string token)
        {
            foreach (string part in (all ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int i = part.IndexOf('=');
                if (i > 0 && string.Equals(part.Substring(0, i).Trim(), token, StringComparison.OrdinalIgnoreCase)) return part.Substring(i + 1).Trim();
            }
            return null;
        }

        static void WriteToken(string path, string name, string token, string value)
        {
            var parts = (ReadString(path, name) ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(p => !p.TrimStart().StartsWith(token + "=", StringComparison.OrdinalIgnoreCase)).ToList();
            if (value != null) parts.Add(token + "=" + value);
            using (var k = Registry.CurrentUser.CreateSubKey(path))
            {
                if (parts.Count == 0) k.DeleteValue(name, false);
                else k.SetValue(name, string.Join(";", parts) + ";", RegistryValueKind.String);
            }
        }

        void Load()
        {
            if (!File.Exists(file)) return;
            foreach (var x in XDocument.Load(file).Root.Elements("entry"))
                entries.Add(new BackupEntry
                {
                    Group = (string)x.Attribute("group"),
                    Kind = (string)x.Attribute("kind"),
                    Path = (string)x.Attribute("path"),
                    Name = (string)x.Attribute("name"),
                    Token = (string)x.Attribute("token"),
                    RegKind = (string)x.Attribute("regkind"),
                    Existed = (bool)x.Attribute("existed"),
                    Value = (string)x.Attribute("value")
                });
        }

        void Save()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            var doc = new XDocument(new XElement("pulse", entries.Select(e => new XElement("entry",
                new XAttribute("group", e.Group), new XAttribute("kind", e.Kind), new XAttribute("path", e.Path), new XAttribute("name", e.Name),
                e.Token == null ? null : new XAttribute("token", e.Token),
                e.RegKind == null ? null : new XAttribute("regkind", e.RegKind),
                new XAttribute("existed", e.Existed), new XAttribute("value", e.Value)))));
            string tmp = file + ".tmp";
            doc.Save(tmp);
            if (File.Exists(file)) File.Replace(tmp, file, null); else File.Move(tmp, file);
        }
    }

    /// <summary>The "power mode" slider from Windows Settings.</summary>
    static class PowerMode
    {
        public static readonly Guid Best = new Guid("ded574b5-45a0-4f42-8737-46345c09c238");

        [DllImport("powrprof.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern uint PowerGetEffectiveOverlayScheme(out Guid mode);
        [DllImport("powrprof.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern uint PowerSetActiveOverlayScheme(Guid mode);

        [StructLayout(LayoutKind.Sequential)]
        struct PowerStatus { public byte Ac, Flag, Percent, Saver; public int Life, FullLife; }
        [DllImport("kernel32.dll")]
        static extern bool GetSystemPowerStatus(out PowerStatus s);

        public static bool OnMains { get { PowerStatus s; return !GetSystemPowerStatus(out s) || s.Ac != 0; } }

        public static Guid Get()
        {
            Guid g;
            uint r = PowerGetEffectiveOverlayScheme(out g);
            if (r != 0) throw new InvalidOperationException("Windows gibt den Leistungsmodus nicht her (Code " + r + ").");
            return g;
        }

        public static void Set(Guid g)
        {
            uint r = PowerSetActiveOverlayScheme(g);
            if (r != 0) throw new InvalidOperationException("Windows hat den Leistungsmodus nicht angenommen (Code " + r + ").");
        }
    }
}
