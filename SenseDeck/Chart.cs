using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using SenseDeck.Services;
using Point = SenseDeck.Services.Point;

namespace SenseDeck;

/// <summary>A line on a chart: its name, color and points (already in the chart's unit).</summary>
internal sealed record Series(string Id, string Name, Brush Brush, IReadOnlyList<Point> Points);

/// <summary>
/// A time chart of one kind of unit (temperatures, loads, power, …): grid and labels, a line per sensor, gaps where nothing was read,
/// and the values under the mouse (with a minute's lowest and highest). The lowest-to-highest bands were left out: overlapping, with a
/// single spiky minute drawn as a big triangle, they made the lines hard to read.
/// </summary>
internal sealed class Chart : FrameworkElement
{
    public static readonly Brush[] Palette =
    [
        Frozen(0x7C, 0x5C, 0xFF), Frozen(0x3D, 0xD6, 0x8C), Frozen(0xF5, 0xA5, 0x24), Frozen(0x4C, 0xC2, 0xFF),
        Frozen(0xFF, 0x6B, 0x9A), Frozen(0xE5, 0xE1, 0x5C), Frozen(0xA0, 0xE7, 0xE5), Frozen(0xFF, 0x8A, 0x4C)
    ];

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private const double Left = 64, Right = 12, Top = 10, Bottom = 24;
    private static readonly Typeface Face = new("Segoe UI");

    private IReadOnlyList<Series> _series = [];
    private string _kind = "";
    private DateTime _from, _to;
    private double? _hoverX;

    /// <summary>Spans shaded red (slowdowns), drawn under the lines.</summary>
    public IReadOnlyList<(DateTime From, DateTime To)> Marks { get; set; } = [];

    public Chart()
    {
        Height = 220;
        MouseMove += (_, e) => { _hoverX = e.GetPosition(this).X; InvalidateVisual(); };
        MouseLeave += (_, _) => { _hoverX = null; InvalidateVisual(); };
        Cursor = Cursors.Cross;
    }

    public void Set(string kind, IReadOnlyList<Series> series, DateTime from, DateTime to)
    {
        _kind = kind;
        // a chart with minute history shows every line by the minute: the readings of the last hour (one a second, spiky)
        // next to the minutes' averages looked like two different graphs
        _series = series.Any(x => x.Points.Any(IsMinute)) ? series.Select(x => x with { Points = ByMinute(x.Points) }).ToList() : series;
        _from = from;
        _to = to;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));   // so the mouse is seen everywhere
        var plot = new Rect(Left, Top, Math.Max(10, w - Left - Right), Math.Max(10, h - Top - Bottom));
        var muted = Ui.R("Muted");
        var line = new Pen(Ui.R("Line"), 1);
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var fahrenheit = Store.Current.Fahrenheit;

        // the value range: loads always 0–100, others around their data
        var all = _series.SelectMany(s => s.Points).ToList();
        double lo, hi;
        if (_kind == "Percent") { lo = 0; hi = 100; }
        else if (all.Count == 0) { lo = 0; hi = 1; }
        else
        {
            lo = all.Min(p => p.Min);
            hi = all.Max(p => p.Max);
            if (_kind is "Power" or "Throughput" or "Data" or "Fan" or "Clock") lo = Math.Min(0, lo);
            if (hi - lo < 1e-6) { hi += 1; lo -= 1; }
        }
        var step = Nice((hi - lo) / 4);
        lo = Math.Floor(lo / step) * step;
        hi = Math.Ceiling(hi / step) * step;
        if (hi <= lo) hi = lo + step;
        double Y(double v) => plot.Bottom - (v - lo) / (hi - lo) * plot.Height;
        var span = Math.Max(1, (_to - _from).TotalSeconds);
        double X(DateTime t) => plot.Left + (t - _from).TotalSeconds / span * plot.Width;

        for (var v = lo; v <= hi + step / 2; v += step)
        {
            var y = Math.Round(Y(v)) + 0.5;
            dc.DrawLine(line, new System.Windows.Point(plot.Left, y), new System.Windows.Point(plot.Right, y));
            var text = Text(Units.Axis(_kind, v, fahrenheit), 11, muted, dpi);
            dc.DrawText(text, new System.Windows.Point(plot.Left - 8 - text.Width, y - text.Height / 2));
        }
        // time labels
        var ticks = TimeTicks(_from, _to, Math.Max(2, (int)(plot.Width / 110)));
        foreach (var t in ticks)
        {
            var x = X(t);
            if (x < plot.Left || x > plot.Right) continue;
            var text = Text(t.ToString(span > 2 * 86400 ? "d MMM" : "HH:mm", CultureInfo.CurrentCulture), 11, muted, dpi);
            dc.DrawText(text, new System.Windows.Point(Math.Clamp(x - text.Width / 2, plot.Left, plot.Right - text.Width), plot.Bottom + 5));
        }

        dc.PushClip(new RectangleGeometry(plot));
        if (Marks.Count > 0)
        {
            var shade = Ui.R("Danger").Clone();
            shade.Opacity = 0.13;
            shade.Freeze();
            var strip = Ui.R("Danger").Clone();
            strip.Opacity = 0.7;
            strip.Freeze();
            foreach (var (mFrom, mTo) in Marks)
            {
                var x1 = Math.Max(plot.Left, X(mFrom));
                var x2 = Math.Min(plot.Right, Math.Max(X(mTo), x1 + 2));
                if (x2 <= plot.Left || x1 >= plot.Right) continue;
                dc.DrawRectangle(shade, null, new Rect(x1, plot.Top, x2 - x1, plot.Height));
                dc.DrawRectangle(strip, null, new Rect(x1, plot.Top, x2 - x1, 3));
            }
        }
        var columns = Math.Max(1, (int)plot.Width);
        foreach (var s in _series)
        {
            if (s.Points.Count == 0) continue;
            var buckets = Bucket(s.Points, _from, span, columns);
            // the gap that breaks a line (nothing was read: SenseDeck or the PC was off): over 2.5 times the usual distance
            // between points (by the minute: a minute missing still joins, two don't), never under 10 s, at least 2 columns
            var typical = Typical(s.Points);
            var gapColumns = Math.Max(2, Math.Max(typical * 2.5, 10) / span * columns);
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                var started = false;
                var lastColumn = -100;
                for (var c = 0; c < columns; c++)
                {
                    if (buckets[c] is not { } b) continue;
                    var p = new System.Windows.Point(plot.Left + (c + 0.5) * plot.Width / columns, Y(b.Avg));
                    if (!started || c - lastColumn > gapColumns) { g.BeginFigure(p, false, false); started = true; }
                    else g.LineTo(p, true, false);
                    lastColumn = c;
                }
            }
            geometry.Freeze();
            dc.DrawGeometry(null, new Pen(s.Brush, 1.6) { LineJoin = PenLineJoin.Round }, geometry);
        }
        dc.Pop();

        // the values under the mouse
        if (_hoverX is { } hx && hx >= plot.Left && hx <= plot.Right && _series.Count > 0)
        {
            dc.DrawLine(new Pen(muted, 1) { DashStyle = DashStyles.Dash }, new System.Windows.Point(hx, plot.Top), new System.Windows.Point(hx, plot.Bottom));
            var at = _from.AddSeconds((hx - plot.Left) / plot.Width * span);
            var lines = new List<(Brush, string)> { (Ui.R("Text"), at.ToString(span > 86400 ? "d MMM HH:mm" : "HH:mm:ss", CultureInfo.CurrentCulture)) };
            var near = TimeSpan.FromSeconds(Math.Max(Typical(_series.SelectMany(s => s.Points).ToList()) * 2, span / plot.Width * 3));
            foreach (var s in _series)
            {
                var p = Nearest(s.Points, at);
                if (p is null || (p.Value.Time - at).Duration() > near) continue;
                lines.Add((s.Brush, $"{s.Name}: {Units.Axis(_kind, p.Value.Avg, fahrenheit)}" +
                    (p.Value.Max - p.Value.Min > 1e-6 ? $"  ({Units.Axis(_kind, p.Value.Min, fahrenheit)} – {Units.Axis(_kind, p.Value.Max, fahrenheit)})" : "")));
            }
            var texts = lines.Select(l => Text(l.Item2, 12, l.Item1, dpi)).ToList();
            var boxW = texts.Max(t => t.Width) + 20;
            var boxH = texts.Sum(t => t.Height) + 12;
            var bx = hx + 12 + boxW > plot.Right ? hx - 12 - boxW : hx + 12;
            var box = new Rect(Math.Max(0, bx), plot.Top + 4, boxW, boxH);
            dc.DrawRoundedRectangle(Ui.R("Panel"), new Pen(Ui.R("Line"), 1), box, 6, 6);
            var ty = box.Top + 6;
            foreach (var t in texts)
            {
                dc.DrawText(t, new System.Windows.Point(box.Left + 10, ty));
                ty += t.Height;
            }
        }
    }

    /// <summary>A minute from the history on disk (its time is the minute's start exactly; a reading never is).</summary>
    private static bool IsMinute(Point p) => p.Time.Ticks % TimeSpan.TicksPerMinute == 0;

    /// <summary>The points as one per minute (lowest, average, highest), each at the middle of its minute (pure).</summary>
    public static IReadOnlyList<Point> ByMinute(IReadOnlyList<Point> points)
    {
        var result = new List<Point>();
        var i = 0;
        while (i < points.Count)
        {
            var minute = points[i].Time.Ticks / TimeSpan.TicksPerMinute;
            float min = points[i].Min, max = points[i].Max;
            double sum = 0;
            var n = 0;
            for (; i < points.Count && points[i].Time.Ticks / TimeSpan.TicksPerMinute == minute; i++)
            {
                min = Math.Min(min, points[i].Min);
                max = Math.Max(max, points[i].Max);
                sum += points[i].Avg;
                n++;
            }
            result.Add(new Point(new DateTime(minute * TimeSpan.TicksPerMinute + TimeSpan.TicksPerMinute / 2, points[0].Time.Kind), min, (float)(sum / n), max));
        }
        return result;
    }

    /// <summary>The points per pixel column: lowest, average, highest (pure).</summary>
    public static Point?[] Bucket(IReadOnlyList<Point> points, DateTime from, double span, int columns)
    {
        var result = new Point?[columns];
        var sums = new double[columns];
        var counts = new int[columns];
        var mins = new float[columns];
        var maxs = new float[columns];
        foreach (var p in points)
        {
            var c = (int)((p.Time - from).TotalSeconds / span * columns);
            if (c < 0 || c >= columns) continue;
            if (counts[c] == 0) { mins[c] = p.Min; maxs[c] = p.Max; }
            else { mins[c] = Math.Min(mins[c], p.Min); maxs[c] = Math.Max(maxs[c], p.Max); }
            sums[c] += p.Avg;
            counts[c]++;
        }
        for (var c = 0; c < columns; c++)
            if (counts[c] > 0) result[c] = new Point(from.AddSeconds((c + 0.5) * span / columns), mins[c], (float)(sums[c] / counts[c]), maxs[c]);
        return result;
    }

    /// <summary>The usual time between points (the median), in seconds.</summary>
    private static double Typical(IReadOnlyList<Point> points)
    {
        if (points.Count < 2) return 60;
        var gaps = new List<double>(points.Count);
        for (var i = 1; i < points.Count; i++) gaps.Add((points[i].Time - points[i - 1].Time).TotalSeconds);
        gaps.Sort();
        return Math.Max(1, gaps[gaps.Count / 2]);
    }

    private static Point? Nearest(IReadOnlyList<Point> points, DateTime at)
    {
        if (points.Count == 0) return null;
        int lo = 0, hi = points.Count - 1;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (points[mid].Time < at) lo = mid + 1;
            else hi = mid;
        }
        var best = points[lo];
        if (lo > 0 && (points[lo - 1].Time - at).Duration() < (best.Time - at).Duration()) best = points[lo - 1];
        return best;
    }

    /// <summary>A round step: 1, 2, 2.5 or 5 times a power of ten.</summary>
    public static double Nice(double raw)
    {
        if (raw <= 0 || double.IsNaN(raw)) return 1;
        var p = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        var f = raw / p;
        return (f <= 1 ? 1 : f <= 2 ? 2 : f <= 2.5 ? 2.5 : f <= 5 ? 5 : 10) * p;
    }

    /// <summary>Round times between from and to for the labels.</summary>
    private static List<DateTime> TimeTicks(DateTime from, DateTime to, int most)
    {
        var span = (to - from).TotalMinutes;
        double[] steps = [1, 2, 5, 10, 15, 30, 60, 120, 180, 360, 720, 1440, 2880, 10080];
        var step = steps.FirstOrDefault(s => span / s <= most, 10080);
        var first = new DateTime(from.Ticks - from.Ticks % TimeSpan.FromMinutes(Math.Min(step, 1440)).Ticks);
        if (step >= 1440) first = from.Date;
        var list = new List<DateTime>();
        for (var t = first; t <= to; t = t.AddMinutes(step)) if (t >= from) list.Add(t);
        return list;
    }

    private static FormattedText Text(string s, double size, Brush brush, double dpi) =>
        new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, size, brush, dpi);
}

/// <summary>A small line of the last few minutes (Overview tiles).</summary>
internal sealed class Spark : FrameworkElement
{
    private IReadOnlyList<float> _values = [];
    private Brush _brush = Brushes.White;
    private double? _floor, _ceiling;

    public void Set(IReadOnlyList<float> values, Brush brush, double? floor = null, double? ceiling = null)
    {
        _values = values;
        _brush = brush;
        _floor = floor;
        _ceiling = ceiling;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_values.Count < 2) return;
        var w = ActualWidth;
        var h = ActualHeight;
        var lo = _floor ?? _values.Min();
        var hi = _ceiling ?? _values.Max();
        if (hi - lo < 1e-6) { hi = lo + 1; }
        var pad = (hi - lo) * 0.1;
        if (_floor is null) lo -= pad;
        if (_ceiling is null) hi += pad;
        double X(int i) => i * w / (_values.Count - 1);
        double Y(float v) => h - (v - lo) / (hi - lo) * h;
        var line = new StreamGeometry();
        var area = new StreamGeometry();
        using (var g = line.Open())
        {
            g.BeginFigure(new System.Windows.Point(0, Y(_values[0])), false, false);
            for (var i = 1; i < _values.Count; i++) g.LineTo(new System.Windows.Point(X(i), Y(_values[i])), true, true);
        }
        using (var g = area.Open())
        {
            g.BeginFigure(new System.Windows.Point(0, h), true, true);
            for (var i = 0; i < _values.Count; i++) g.LineTo(new System.Windows.Point(X(i), Y(_values[i])), false, true);
            g.LineTo(new System.Windows.Point(w, h), false, false);
        }
        line.Freeze();
        area.Freeze();
        var fill = _brush.Clone();
        fill.Opacity = 0.14;
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h)));
        dc.DrawGeometry(fill, null, area);
        dc.DrawGeometry(null, new Pen(_brush, 1.5) { LineJoin = PenLineJoin.Round }, line);
        dc.Pop();
    }
}
