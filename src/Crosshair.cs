using System;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;

namespace PulseApp
{
    /// <summary>All lengths are real screen pixels. Even thickness keeps the shape exactly centered.</summary>
    public class CrossSettings
    {
        public string Shape = "Kreuz", Color = "#39FF6A";
        public int Size = 10, Thickness = 2, Gap = 4;
        public bool Outline = true;
        /// <summary>Keep showing after Pulse is closed. Only Pulse itself needs this one.</summary>
        public bool Stay = true;

        public bool UsesSize { get { return Shape != "Punkt"; } }
        public bool UsesGap { get { return Shape != "Punkt" && Shape != "Kreis"; } }

        /// <summary>Window edge length: as small as possible, always even.</summary>
        public int Box { get { return 2 * (Size + Gap + Thickness + 4); } }

        /// <summary>One line of text, handed from Pulse to the crosshair program.</summary>
        public string Pack()
        {
            return string.Join("|", Shape, Color, Num(Size), Num(Thickness), Num(Gap), Outline ? "1" : "0");
        }

        public static CrossSettings Unpack(string s)
        {
            string[] p = s.Split('|');
            if (p.Length != 6 || p[1].Length != 7) throw new FormatException("Crosshair: " + s);
            int.Parse(p[1].Substring(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
            return new CrossSettings
            {
                Shape = p[0], Color = p[1], Outline = p[5] == "1",
                Size = Clamp(int.Parse(p[2], CultureInfo.InvariantCulture), 2, 40),
                Thickness = Clamp(int.Parse(p[3], CultureInfo.InvariantCulture), 2, 10) / 2 * 2,
                Gap = Clamp(int.Parse(p[4], CultureInfo.InvariantCulture), 0, 20)
            };
        }

        static string Num(int v) { return v.ToString(CultureInfo.InvariantCulture); }
        static int Clamp(int v, int min, int max) { return Math.Max(min, Math.Min(max, v)); }

        static string FilePath { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data", "crosshair.xml"); } }

        public static CrossSettings Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return new CrossSettings();
                XElement x = XDocument.Load(FilePath).Root;
                string color = (string)x.Attribute("color");
                if (color.Length == 9) color = "#" + color.Substring(3); // early versions stored the opacity too
                CrossSettings s = Unpack(string.Join("|", (string)x.Attribute("shape"), color, (string)x.Attribute("size"), (string)x.Attribute("thickness"),
                    (string)x.Attribute("gap"), (bool)x.Attribute("outline") ? "1" : "0"));
                s.Stay = (bool?)x.Attribute("stay") ?? true;
                return s;
            }
            catch (Exception) { return new CrossSettings(); } // only looks are stored here, so defaults are fine
        }

        public void Save()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            new XDocument(new XElement("crosshair", new XAttribute("shape", Shape), new XAttribute("color", Color), new XAttribute("outline", Outline),
                new XAttribute("size", Size), new XAttribute("thickness", Thickness), new XAttribute("gap", Gap), new XAttribute("stay", Stay))).Save(FilePath);
        }

        /// <summary>The picture itself, Box x Box, as premultiplied BGRA. Preview and screen use the same one.</summary>
        public int[] Pixels()
        {
            int n = Box, c = n / 2;
            var px = new int[n * n];
            int color = int.Parse(Color.Substring(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
            if (Shape == "Kreis")
            {
                for (int y = 0; y < n; y++)
                    for (int x = 0; x < n; x++)
                    {
                        double dx = x + 0.5 - c, dy = y + 0.5 - c, off = Math.Abs(Math.Sqrt(dx * dx + dy * dy) - Size);
                        double fill = Cover(Thickness / 2.0 - off), dark = Outline ? Cover(Thickness / 2.0 + 1 - off) : 0;
                        double alpha = fill + dark * (1 - fill);
                        px[y * n + x] = (int)Math.Round(alpha * 255) << 24 | Part(color >> 16, fill) << 16 | Part(color >> 8, fill) << 8 | Part(color, fill);
                    }
                return px;
            }
            int t = Thickness / 2, from = t + Gap, to = from + Size; // the gap starts outside the center dot
            for (int pass = Outline ? 0 : 1; pass < 2; pass++)
            {
                int v = pass == 0 ? unchecked((int)0xFF000000) : unchecked((int)0xFF000000) | color, o = pass == 0 ? 1 : 0;
                if (Shape == "Punkt" || Shape == "Kreuz mit Punkt") Rect(px, n, v, -t - o, -t - o, t + o, t + o);
                if (Shape == "Punkt") continue;
                Rect(px, n, v, from - o, -t - o, to + o, t + o);
                Rect(px, n, v, -to - o, -t - o, -from + o, t + o);
                Rect(px, n, v, -t - o, from - o, t + o, to + o);
                if (Shape != "T-Form") Rect(px, n, v, -t - o, -to - o, t + o, -from + o);
            }
            return px;
        }

        static double Cover(double inside) { return Math.Max(0, Math.Min(1, inside + 0.5)); }
        static int Part(int channel, double fill) { return (int)Math.Round((channel & 255) * fill); }
        static void Rect(int[] px, int n, int v, int x1, int y1, int x2, int y2)
        {
            for (int y = y1; y < y2; y++) for (int x = x1; x < x2; x++) px[(y + n / 2) * n + x + n / 2] = v;
        }
    }

    /// <summary>The preview: the real pixels, enlarged.</summary>
    public class CrossView : FrameworkElement
    {
        public CrossSettings Settings = new CrossSettings();
        public double Zoom { get; set; }

        public CrossView() { Zoom = 1; IsHitTestVisible = false; RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor); }

        protected override void OnRender(DrawingContext dc)
        {
            int n = Settings.Box;
            double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX, edge = n * Zoom / dpi;
            var img = BitmapSource.Create(n, n, 96, 96, PixelFormats.Pbgra32, null, Settings.Pixels(), n * 4);
            dc.DrawImage(img, new Rect(Math.Round((ActualWidth - edge) / 2 * dpi) / dpi, Math.Round((ActualHeight - edge) / 2 * dpi) / dpi, edge, edge));
        }
    }
}
