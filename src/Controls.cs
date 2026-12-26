using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace PulseApp
{
    static class Paint
    {
        public static Brush Solid(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }
        public static Pen Line(string hex, double width)
        {
            var p = new Pen(Solid(hex), width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            p.Freeze();
            return p;
        }
    }

    /// <summary>Rev counter from 0 to 100 with a red zone at the top end.</summary>
    public class Gauge : FrameworkElement
    {
        const double Start = 135, Sweep = 270, RedFrom = 85;
        static readonly Pen Track = Paint.Line("#262B2F", 10), Fill = Paint.Line("#FF7A1A", 10), FillRed = Paint.Line("#FF4438", 10);
        static readonly Pen Tick = Paint.Line("#5A636A", 1.5), TickRed = Paint.Line("#FF4438", 2);
        static readonly Brush Ink = Paint.Solid("#F2F0EB"), Muted = Paint.Solid("#99A1A7");
        static readonly Typeface Face = new Typeface("Bahnschrift, Segoe UI");

        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register("Value", typeof(double), typeof(Gauge),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty ActiveProperty = DependencyProperty.Register("Active", typeof(bool), typeof(Gauge),
            new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

        public double Value { get { return (double)GetValue(ValueProperty); } set { SetValue(ValueProperty, value); } }
        public bool Active { get { return (bool)GetValue(ActiveProperty); } set { SetValue(ActiveProperty, value); } }

        public void MoveTo(double v, bool animate)
        {
            if (!animate || !SystemParameters.ClientAreaAnimation) { BeginAnimation(ValueProperty, null); Value = v; return; }
            var a = new DoubleAnimation(v, TimeSpan.FromMilliseconds(450)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            Timeline.SetDesiredFrameRate(a, 30);
            BeginAnimation(ValueProperty, a);
        }

        static Point On(Point c, double r, double percent)
        {
            double a = (Start + Sweep * percent / 100) * Math.PI / 180;
            return new Point(c.X + r * Math.Cos(a), c.Y + r * Math.Sin(a));
        }

        static void Arc(DrawingContext dc, Pen pen, Point c, double r, double from, double to)
        {
            if (to - from < 0.3) return;
            var g = new StreamGeometry();
            using (var x = g.Open())
            {
                x.BeginFigure(On(c, r, from), false, false);
                x.ArcTo(On(c, r, to), new Size(r, r), 0, Sweep * (to - from) / 100 > 180, SweepDirection.Clockwise, true, false);
            }
            g.Freeze();
            dc.DrawGeometry(null, pen, g);
        }

        protected override void OnRender(DrawingContext dc)
        {
            // The dial is open at the bottom, so its drawn height is about 0.86 of its width.
            double r = Math.Min(ActualWidth / 2, ActualHeight / 1.72) - 10;
            if (r < 30) return;
            var c = new Point(ActualWidth / 2, ActualHeight / 2 + r * 0.14);
            double v = Math.Max(0, Math.Min(100, Value));

            Arc(dc, Track, c, r, 0, 100);
            if (Active) Arc(dc, v >= RedFrom ? FillRed : Fill, c, r, 0, v);
            for (int i = 0; i <= 20; i++)
            {
                double at = i * 5;
                dc.DrawLine(at >= RedFrom ? TickRed : Tick, On(c, r - 13, at), On(c, r - (i % 2 == 0 ? 22 : 17), at));
            }
            Text(dc, Active ? Math.Round(v).ToString("0") : "–", r * 0.62, Active ? Ink : Muted, c.X, c.Y - r * 0.04);
            if (Active) Text(dc, "%", r * 0.2, Muted, c.X, c.Y + r * 0.42);
        }

        void Text(DrawingContext dc, string s, double size, Brush b, double x, double y)
        {
            var t = new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(t, new Point(x - t.Width / 2, y - t.Height / 2));
        }
    }

    /// <summary>The last 60 seconds as a line, always scaled 0 to 100.</summary>
    public class Spark : FrameworkElement
    {
        const int Max = 60;
        static readonly Pen Base = Paint.Line("#2A2F33", 1), Stroke = Paint.Line("#FF7A1A", 1.8);
        static readonly Brush Under = Paint.Solid("#22FF7A1A");
        readonly List<double> values = new List<double>();

        public void Add(double v)
        {
            values.Add(v);
            if (values.Count > Max) values.RemoveAt(0);
            InvalidateVisual();
        }
        public void Clear() { values.Clear(); InvalidateVisual(); }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight - 2;
            if (w < 10 || h < 10) return;
            dc.DrawLine(Base, new Point(0, h), new Point(w, h));
            if (values.Count < 2) return;
            double step = w / (Max - 1), x0 = w - step * (values.Count - 1);
            Func<int, Point> at = i => new Point(x0 + step * i, h - (h - 2) * values[i] / 100);
            var line = new StreamGeometry(); var area = new StreamGeometry();
            using (var l = line.Open())
            using (var a = area.Open())
            {
                l.BeginFigure(at(0), false, false);
                a.BeginFigure(new Point(x0, h), true, true);
                a.LineTo(at(0), false, false);
                for (int i = 1; i < values.Count; i++) { l.LineTo(at(i), true, true); a.LineTo(at(i), false, false); }
                a.LineTo(new Point(w, h), false, false);
            }
            line.Freeze(); area.Freeze();
            dc.DrawGeometry(Under, null, area);
            dc.DrawGeometry(null, Stroke, line);
        }
    }
}
