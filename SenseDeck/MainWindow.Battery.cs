using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LibreHardwareMonitor.Hardware;
using SenseDeck.Services;
using Point = SenseDeck.Services.Point;

namespace SenseDeck;

internal sealed partial class MainWindow
{
    private int _batteryRange;

    private UIElement BatteryPage()
    {
        var stack = new StackPanel();
        var s0 = Sensors.Current;
        if (!s0.Hardware.Any(h => h.Group == Group.Battery))
        {
            stack.Children.Add(Ui.Muted("This PC has no battery.", 14, new Thickness(0, 10, 0, 0)));
            return Scroll(stack);
        }

        // now
        var big = new TextBlock { FontSize = 34, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 24, 0), MinWidth = 110 };
        var nowLines = LineGrid();
        var nowRow = new DockPanel();
        DockPanel.SetDock(big, Dock.Left);
        nowRow.Children.Add(big);
        nowRow.Children.Add(nowLines);
        stack.Children.Add(Card("Now", nowRow));

        // charge and rate over time
        var ranges = new[] { ("6 hours", TimeSpan.FromHours(6)), ("24 hours", TimeSpan.FromHours(24)), ("7 days", TimeSpan.FromDays(7)) };
        var chargeChart = new Chart { Height = 180 };
        var rateChart = new Chart { Height = 150 };
        var charts = new StackPanel();
        var choices = Ui.Choices("batrange", ranges.Select(r => r.Item1).ToList(), _batteryRange, i => { _batteryRange = i; Go("battery"); }, "Battery range");
        choices.Margin = new Thickness(0, 0, 0, 8);
        charts.Children.Add(choices);
        charts.Children.Add(Ui.Muted("Charge", 12.5, new Thickness(0, 4, 0, 4)));
        charts.Children.Add(chargeChart);
        charts.Children.Add(Ui.Muted("Charging (up) and using (down), in watts", 12.5, new Thickness(0, 12, 0, 4)));
        charts.Children.Add(rateChart);
        stack.Children.Add(Card("Charge over time", charts));

        // what drains it
        var drain = new StackPanel();
        stack.Children.Add(Card("What used the battery", drain));

        // wear
        var wear = new StackPanel();
        stack.Children.Add(Card("Wear over time", wear));

        FillDrain(drain);
        FillWear(wear);
        var lastCharts = DateTime.MinValue;
        _update = s =>
        {
            if (s.Hardware.FirstOrDefault(h => h.Group == Group.Battery) is not { } bat) return;
            var charge = Picks.BatteryCharge(s, bat);
            var rate = Picks.BatteryRate(s, bat)?.Value;
            big.Text = charge?.Value is { } c ? $"{c:0} %" : "—";
            var lines = new List<(string, string)>();
            lines.Add(("Now", rate is { } r ? r > 0.05 ? $"Charging at {r:0.0} W" : r < -0.05 ? $"Running on battery, using {-r:0.0} W" : "Plugged in, not charging" : "—"));
            if (BatteryLog.TimeLeft(s) is { } left)
                lines.Add((rate > 0 ? "Full in" : "Empty in", left.TotalHours >= 1 ? $"about {(int)left.TotalHours} h {left.Minutes:00} min" : $"about {Math.Max(1, left.Minutes)} min"));
            float? V(string name) => Picks.Battery(s, bat, name);
            if (V("Remaining Capacity") is { } rem) lines.Add(("Holds now", $"{rem / 1000:0.0} Wh"));
            if (V("Designed Capacity") is > 0 and var d && V("Fully-Charged Capacity") is > 0 and var f)
                lines.Add(("Health", $"a full charge is {f / 1000:0.0} Wh, {Math.Min(100, f / d * 100):0} % of the {d / 1000:0.0} Wh it held new"));
            if (V("Voltage") is { } volts) lines.Add(("Voltage", $"{volts:0.00} V"));
            var mode = PowerMode.Current;
            if (mode >= 0) lines.Add(("Power mode", PowerMode.Names[mode]));
            FillGrid(nowLines, lines);

            if (s.Time - lastCharts < TimeSpan.FromSeconds(30)) return;
            lastCharts = s.Time;
            var to = s.Time;
            var from = to - ranges[_batteryRange].Item2;
            var ids = new[] { charge?.Id, Picks.BatteryRate(s, bat)?.Id }.OfType<string>().ToList();
            var data = History.Series(ids, from, to);
            List<Point> Pts(string? id) => id is not null && data.TryGetValue(id, out var p) ? p : [];
            chargeChart.Set("Percent", [new Series("charge", "Charge", Ui.R("Good"), Pts(charge?.Id))], from, to);
            rateChart.Set("Power", [new Series("rate", "Rate", Ui.R("Accent"), Pts(Picks.BatteryRate(s, bat)?.Id))], from, to);
        };
        Action(Ui.Button(G.Refresh, "Refresh", () => Go("battery")));
        return Scroll(stack);
    }

    private static void FillDrain(StackPanel panel)
    {
        var days = BatteryLog.Days();
        var today = DateTime.Now.ToString("yyyy-MM-dd");
        var week = DateTime.Now.AddDays(-6).ToString("yyyy-MM-dd");
        foreach (var (label, list) in new[] { ("Today", days.Where(d => d.Date == today).ToList()), ("The last 7 days", days.Where(d => string.CompareOrdinal(d.Date, week) >= 0).ToList()) })
        {
            var minutes = list.Sum(d => d.OnBatteryMinutes);
            var wh = list.Sum(d => d.UsedWh);
            var head = new TextBlock { FontSize = 13.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, panel.Children.Count == 0 ? 0 : 16, 0, 2) };
            head.Text = label;
            panel.Children.Add(head);
            if (minutes < 1)
            {
                panel.Children.Add(Ui.Muted("Not on battery" + (label == "Today" ? " today." : " in this time."), 12.5));
                continue;
            }
            var avg = minutes > 0 ? wh / (minutes / 60) : 0;
            panel.Children.Add(Ui.Muted($"{HealthWatch.Hours(TimeSpan.FromMinutes(minutes))} on battery, {wh:0.0} Wh used (about {avg:0.0} W on average).", 12.5, new Thickness(0, 0, 0, 8)));
            var shares = BatteryLog.Drain(list).Take(8).ToList();
            if (shares.Count == 0) continue;
            var max = shares[0].Share;
            foreach (var (name, share) in shares)
            {
                var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
                row.Children.Add(new TextBlock { Text = name, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 12, 0) });
                var bar = new Border { Background = Ui.R("Accent"), CornerRadius = new CornerRadius(3), Height = 8, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
                var track = new Grid();
                track.Children.Add(bar);
                track.SizeChanged += (_, e) => bar.Width = Math.Max(2, e.NewSize.Width * share / max);
                Grid.SetColumn(track, 1);
                row.Children.Add(track);
                var pct = new TextBlock { Text = $"{share:0} %", FontSize = 12.5, Foreground = Ui.R("Muted"), HorizontalAlignment = HorizontalAlignment.Right };
                Grid.SetColumn(pct, 2);
                row.Children.Add(pct);
                panel.Children.Add(row);
            }
        }
        panel.Children.Add(Ui.Muted("Shares of the CPU and graphics use while on battery: the closest a program can get to what each one drains (the screen, Wi-Fi and the rest of the laptop use power too).", 12, new Thickness(0, 12, 0, 0)));
    }

    private static void FillWear(StackPanel panel)
    {
        var days = BatteryLog.Days().Where(d => d.Designed > 0 && d.Full > 0 && DateTime.TryParse(d.Date, out _)).ToList();
        if (days.Count == 0)
        {
            panel.Children.Add(Ui.Muted("SenseDeck notes the battery's capacity once a day; this fills in over the coming weeks.", 12.5));
            return;
        }
        var first = days[0];
        var last = days[^1];
        var nowPct = Math.Min(100, last.Full / last.Designed * 100);
        var firstPct = Math.Min(100, first.Full / first.Designed * 100);
        var text = $"A full charge holds {nowPct:0} % of what it did new ({last.Full / 1000:0.0} of {last.Designed / 1000:0.0} Wh).";
        var span = DateTime.Parse(last.Date) - DateTime.Parse(first.Date);
        if (span.TotalDays >= 14)
        {
            var perMonth = (firstPct - nowPct) / span.TotalDays * 30;
            text += perMonth > 0.05
                ? $" Since {DateTime.Parse(first.Date):d MMM yyyy} it lost {firstPct - nowPct:0.0} points, about {perMonth:0.0} a month."
                : $" It has held steady since {DateTime.Parse(first.Date):d MMM yyyy}.";
        }
        else text += $" Tracked since {DateTime.Parse(first.Date):d MMM yyyy}: the trend shows after a couple of weeks.";
        panel.Children.Add(new TextBlock { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        if (days.Count >= 2)
        {
            var chart = new Chart { Height = 150 };
            var points = days.Select(d => { var p = Math.Min(100, d.Full / d.Designed * 100); return new Point(DateTime.Parse(d.Date).AddHours(12), p, p, p); }).ToList();
            chart.Set("Percent", [new Series("wear", "Holds (% of new)", Ui.R("Warn"), points)], DateTime.Parse(first.Date), DateTime.Parse(last.Date).AddDays(1));
            panel.Children.Add(chart);
        }
    }
}
