using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using SenseDeck.Services;
using Point = SenseDeck.Services.Point;

namespace SenseDeck;

internal sealed partial class MainWindow
{
    private static readonly (string Label, TimeSpan Span)[] Ranges =
    [
        ("10 min", TimeSpan.FromMinutes(10)),
        ("1 hour", TimeSpan.FromHours(1)),
        ("6 hours", TimeSpan.FromHours(6)),
        ("24 hours", TimeSpan.FromHours(24)),
        ("7 days", TimeSpan.FromDays(7)),
        ("30 days", TimeSpan.FromDays(30))
    ];

    /// <summary>A fixed span to show instead of the live range (a game session, a stress test), with its own sensors.</summary>
    private (DateTime From, DateTime To, string Label, List<string> Sensors)? _graphWindow;

    /// <summary>Opens the Graphs page on a span of time.</summary>
    public void ShowGraphWindow(DateTime from, DateTime to, string label, List<string> sensors)
    {
        _graphWindow = (from, to, label, sensors);
        Go("graphs");
    }

    /// <summary>A sensor's type from its id ("/gpu-nvidia/0/temperature/0"), for sensors not there right now.</summary>
    private static LibreHardwareMonitor.Hardware.SensorType TypeFromId(string id) =>
        id.Split('/') is { Length: >= 3 } parts && Enum.TryParse<LibreHardwareMonitor.Hardware.SensorType>(parts[^2], true, out var t) ? t : LibreHardwareMonitor.Hardware.SensorType.Load;

    private UIElement GraphsPage(string? add)
    {
        var window = _graphWindow;
        if (window is not null) return GraphsWindowPage(window.Value);
        if (add is not null && !Store.Current.GraphSensors.Contains(add)) Store.Update(x => x.GraphSensors.Add(add));
        var rangeIndex = Math.Clamp(Store.Current.GraphRange, 0, Ranges.Length - 1);
        var choices = Ui.Choices("range", Ranges.Select(r => r.Label).ToList(), rangeIndex, i =>
        {
            Store.Update(x => x.GraphRange = i);
            Go("graphs");
        }, "Range");
        choices.VerticalAlignment = VerticalAlignment.Center;
        choices.Margin = new Thickness(0, 6, 4, 0);
        _actions.Children.Add(choices);
        Action(Ui.Button(G.Add, "Sensors…", PickGraphSensors));
        Action(Ui.Button(G.Export, "Export", ExportGraph, tip: "Save what the graphs show as a CSV file"));

        var stack = new StackPanel();
        var page = Scroll(stack);
        var charts = new Dictionary<string, (Chart Chart, WrapPanel Legend)>();
        var lastLong = DateTime.MinValue;
        var span = Ranges[rangeIndex].Span;
        var kinds = "";

        _update = s =>
        {
            // long ranges come from the minute history: once every 30 s is plenty
            if (span > TimeSpan.FromHours(1) && s.Time - lastLong < TimeSpan.FromSeconds(30) && charts.Count > 0) return;
            lastLong = s.Time;
            var ids = Store.Current.GraphSensors.Where(id => s.Find(id) is not null).ToList();
            var sensors = ids.Select(id => (Id: id, View: s.Find(id))).ToList();
            var groups = sensors.GroupBy(x => x.View is { } v ? Units.ChartKind(v.Type) : "Other").ToList();
            var key = string.Join("|", groups.Select(g => g.Key));
            if (key != kinds || charts.Count == 0)
            {
                kinds = key;
                charts.Clear();
                stack.Children.Clear();
                if (groups.Count == 0)
                {
                    stack.Children.Add(Ui.Muted("No sensors chosen yet. Pick some with Sensors…, or double-click one on the Sensors page.", 14, new Thickness(0, 10, 0, 0)));
                    _subtitle.Text = "";
                    return;
                }
                foreach (var g in groups)
                {
                    var chart = new Chart();
                    var legend = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
                    var panel = new StackPanel();
                    panel.Children.Add(Ui.Heading(Units.ChartTitle(g.Key), 15));
                    var holder = new Border { Margin = new Thickness(0, 10, 0, 0), Child = chart };
                    panel.Children.Add(holder);
                    panel.Children.Add(legend);
                    var card = Ui.CardBorder(panel, new Thickness(18, 14, 18, 14));
                    card.Margin = new Thickness(0, 0, 0, 12);
                    stack.Children.Add(card);
                    charts[g.Key] = (chart, legend);
                }
            }
            _subtitle.Text = Ranges[rangeIndex].Label + ", " + Text.Count(ids.Count, "sensor", "sensors");
            var to = s.Time;
            var from = to - span;
            var data = History.Series(ids, from, to);
            var marks = Slowdowns.Between(from, to).Select(x => (x.Start, x.End)).ToList();
            var fahrenheit = Store.Current.Fahrenheit;
            var color = 0;
            foreach (var g in groups)
            {
                var (chart, legend) = charts[g.Key];
                var series = new List<Series>();
                legend.Children.Clear();
                foreach (var (id, view) in g)
                {
                    var brush = Chart.Palette[color++ % Chart.Palette.Length];
                    var type = view?.Type ?? LibreHardwareMonitor.Hardware.SensorType.Load;
                    var points = data.TryGetValue(id, out var raw)
                        ? raw.Select(p => new Point(p.Time, Units.ToChart(type, p.Min, fahrenheit), Units.ToChart(type, p.Avg, fahrenheit), Units.ToChart(type, p.Max, fahrenheit))).ToList()
                        : [];
                    var name = view?.LongLabel ?? id;
                    series.Add(new Series(id, name, brush, points));
                    legend.Children.Add(LegendChip(id, name, brush, view, raw ?? []));
                }
                chart.Marks = marks;
                chart.Set(g.Key, series, from, to);
            }
        };
        return page;
    }

    /// <summary>A legend entry: color, name, now · lowest · average · highest over the range, and a remove button.</summary>
    private UIElement LegendChip(string id, string name, Brush brush, SensorView? view, List<Point> raw)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new Ellipse { Width = 9, Height = 9, Fill = brush, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(new TextBlock { Text = name, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center });
        if (view is not null)
        {
            var parts = new List<string> { "now " + (view.Value is null ? "—" : Units.Format(view, view.Value)) };
            if (raw.Count > 0)
            {
                parts.Add("low " + Units.Format(view, raw.Min(p => p.Min)));
                parts.Add("avg " + Units.Format(view, (float)raw.Average(p => p.Avg)));
                parts.Add("high " + Units.Format(view, raw.Max(p => p.Max)));
            }
            row.Children.Add(new TextBlock { Text = "   " + string.Join(" · ", parts), FontSize = 12, Foreground = Ui.R("Muted"), VerticalAlignment = VerticalAlignment.Center });
        }
        var remove = Ui.IconButton(G.Close, "Remove " + name, () =>
        {
            Store.Update(x => x.GraphSensors.Remove(id));
            Go("graphs");
        }, 10, "Remove from the graphs");
        remove.Width = 26;
        remove.Height = 24;
        remove.Margin = new Thickness(4, 0, 0, 0);
        row.Children.Add(remove);
        return new Border { Background = Ui.R("Card"), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 3, 4, 3), Margin = new Thickness(0, 0, 8, 6), Child = row };
    }

    private void PickGraphSensors()
    {
        var picked = SensorPicker.Pick(this, "Sensors on the graphs", "Pick what to draw. Each kind of unit gets its own graph.", Store.Current.GraphSensors);
        if (picked is null) return;
        Store.Update(x => x.GraphSensors = picked);
        Go("graphs");
    }

    /// <summary>Saves what the graphs show (the chosen range) as CSV: a column per sensor (minute averages for long ranges).</summary>
    private void ExportGraph()
    {
        var s = Sensors.Current;
        var ids = Store.Current.GraphSensors.Where(id => s.Find(id) is not null).ToList();
        if (ids.Count == 0) { Dialog.Tell(this, "Nothing to export", "Pick some sensors for the graphs first."); return; }
        var range = Ranges[Math.Clamp(Store.Current.GraphRange, 0, Ranges.Length - 1)];
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = $"SenseDeck {DateTime.Now:yyyy-MM-dd HHmm} ({range.Label}).csv",
            Filter = "CSV file (*.csv)|*.csv",
            InitialDirectory = Directory.Exists(Store.Current.LogFolderOrDefault) ? Store.Current.LogFolderOrDefault : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var to = DateTime.Now;
            var data = History.Series(ids, to - range.Span, to);
            var f = Store.Current.Fahrenheit;
            var views = ids.Select(id => s.Find(id)!).ToList();
            var b = new StringBuilder(CsvLog.Header(views, f)).AppendLine();
            var times = data.Values.SelectMany(p => p.Select(x => x.Time)).Distinct().Order().ToList();
            var lookup = ids.ToDictionary(id => id, id => data[id].GroupBy(p => p.Time).ToDictionary(g => g.Key, g => g.First().Avg));
            foreach (var t in times)
            {
                b.Append(t.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
                foreach (var v in views)
                {
                    b.Append(',');
                    if (lookup[v.Id].TryGetValue(t, out var value)) b.Append(Units.Shown(v.Type, value, f).ToString("0.###", CultureInfo.InvariantCulture));
                }
                b.AppendLine();
            }
            File.WriteAllText(dialog.FileName, b.ToString(), new UTF8Encoding(true));
            Dialog.Tell(this, "Exported", $"{Text.Count(times.Count, "row", "rows")} saved to {System.IO.Path.GetFileName(dialog.FileName)}.");
        }
        catch (Exception e)
        {
            Log.Write(e, "Export");
            Dialog.Tell(this, "Couldn't export", e.Message);
        }
    }
}

internal sealed partial class MainWindow
{
    /// <summary>The Graphs page on a fixed span (drawn once): its sensors grouped by unit, slowdowns shaded, a way back to live.</summary>
    private UIElement GraphsWindowPage((DateTime From, DateTime To, string Label, List<string> Sensors) w)
    {
        var back = Ui.Button(G.Graphs, "Back to live graphs", () => { _graphWindow = null; Go("graphs"); });
        Action(back);
        _subtitle.Text = w.Label;
        var stack = new StackPanel();
        var s = Sensors.Current;
        var data = History.Series(w.Sensors, w.From, w.To);
        var fahrenheit = Store.Current.Fahrenheit;
        var marks = Slowdowns.Between(w.From, w.To).Select(x => (x.Start, x.End)).ToList();
        var groups = w.Sensors.GroupBy(id => Units.ChartKind(s.Find(id)?.Type ?? TypeFromId(id))).ToList();
        if (data.Values.All(p => p.Count == 0))
            stack.Children.Add(Ui.Muted("There's no history for this time any more (history is kept for " + Store.Current.HistoryDays + " days).", 14, new Thickness(0, 10, 0, 0)));
        var color = 0;
        foreach (var g in groups)
        {
            var chart = new Chart();
            var legend = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            var series = new List<Series>();
            foreach (var id in g)
            {
                var view = s.Find(id);
                var type = view?.Type ?? TypeFromId(id);
                var brush = Chart.Palette[color++ % Chart.Palette.Length];
                var raw = data.GetValueOrDefault(id) ?? [];
                var points = raw.Select(p => new Point(p.Time, Units.ToChart(type, p.Min, fahrenheit), Units.ToChart(type, p.Avg, fahrenheit), Units.ToChart(type, p.Max, fahrenheit))).ToList();
                var name = view?.LongLabel ?? id;
                series.Add(new Series(id, name, brush, points));
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(new Ellipse { Width = 9, Height = 9, Fill = brush, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
                row.Children.Add(new TextBlock { Text = name, FontSize = 12.5 });
                if (raw.Count > 0)
                    row.Children.Add(new TextBlock
                    {
                        Text = $"   low {Units.Format(type, raw.Min(p => p.Min), fahrenheit)} · avg {Units.Format(type, (float)raw.Average(p => p.Avg), fahrenheit)} · high {Units.Format(type, raw.Max(p => p.Max), fahrenheit)}",
                        FontSize = 12, Foreground = Ui.R("Muted")
                    });
                legend.Children.Add(new Border { Background = Ui.R("Card"), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 8, 6), Child = row });
            }
            chart.Marks = marks;
            chart.Set(g.Key, series, w.From, w.To);
            var panel = new StackPanel();
            panel.Children.Add(Ui.Heading(Units.ChartTitle(g.Key), 15));
            panel.Children.Add(new Border { Margin = new Thickness(0, 10, 0, 0), Child = chart });
            panel.Children.Add(legend);
            var card = Ui.CardBorder(panel, new Thickness(18, 14, 18, 14));
            card.Margin = new Thickness(0, 0, 0, 12);
            stack.Children.Add(card);
        }
        if (marks.Count > 0)
            stack.Children.Add(Ui.Muted("Red shading = the CPU or graphics card slowed itself down (too hot or a power limit).", 12, new Thickness(2, 0, 0, 0)));
        return Scroll(stack);
    }
}
