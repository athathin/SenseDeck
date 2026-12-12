using System.Windows;
using System.Windows.Controls;
using LibreHardwareMonitor.Hardware;
using SenseDeck.Services;
using Point = SenseDeck.Services.Point;

namespace SenseDeck;

internal sealed partial class MainWindow
{
    private static readonly int[] StressMinutes = [1, 5, 10, 15, 30];

    private UIElement StressPage()
    {
        var stack = new StackPanel();
        var s0 = Sensors.Current;
        var settings = Store.Current;
        var dgpu = Picks.Gpus(s0).FirstOrDefault();

        // set up / live
        var live = new StackPanel();
        var liveCard = Card(Stress.Now == Stress.Phase.Idle ? "Run a test" : "Running", live);
        stack.Children.Add(liveCard);

        if (Stress.Now == Stress.Phase.Idle)
        {
            var cpu = Ui.Switch($"CPU: all {Environment.ProcessorCount} threads", settings.StressCpu, on => Store.Update(x => x.StressCpu = on));
            var gpu = Ui.Switch(dgpu is null ? "Graphics card" : "Graphics card: " + Naming.ShortHardware(dgpu.Name), settings.StressGpu, on => Store.Update(x => x.StressGpu = on));
            gpu.Margin = new Thickness(0, 8, 0, 0);
            live.Children.Add(cpu);
            live.Children.Add(gpu);
            live.Children.Add(Ui.Label("For"));
            live.Children.Add(Ui.Choices("stressmin", StressMinutes.Select(m => m + " min").ToList(), Math.Max(0, Array.IndexOf(StressMinutes, settings.StressMinutes)),
                i => Store.Update(x => x.StressMinutes = StressMinutes[i]), "Duration"));
            live.Children.Add(Ui.Muted("It records the highest temperatures, how far the clocks drop as it heats up, the power, any slowdowns, and how long it takes to cool down afterwards. " +
                "Run it plugged in. It stops by itself past 100 °C or under 15 % battery. Compare runs to check the cooling, e.g. before and after cleaning the fans.", 12, new Thickness(0, 10, 0, 12)));
            var start = Ui.Button(G.Stress, "Start the test", () =>
            {
                var st = Store.Current;
                if (!st.StressCpu && !st.StressGpu) { Dialog.Tell(this, "Nothing to test", "Turn on the CPU, the graphics card or both."); return; }
                if (App.Limited && st.StressCpu && !Dialog.Confirm(this, "CPU temperatures can't be read",
                    "SenseDeck isn't running as administrator, so the test can't see the CPU's temperatures or clocks. Run it anyway?", "Run anyway")) return;
                Stress.Start(st.StressCpu, st.StressGpu, st.StressMinutes, Sensors.Current);
                Go("stress");
            }, "AccentButton");
            start.HorizontalAlignment = HorizontalAlignment.Left;
            live.Children.Add(start);
        }
        else
        {
            var phase = new TextBlock { FontSize = 16, FontWeight = FontWeights.SemiBold };
            var lines = LineGrid();
            lines.Margin = new Thickness(0, 10, 0, 10);
            var chart = new Chart { Height = 190 };
            var stop = Ui.Button(G.Close, Stress.Now == Stress.Phase.Running ? "Stop the test" : "Stop watching the cool-down", () => { Stress.Stop(); Go("stress"); });
            stop.HorizontalAlignment = HorizontalAlignment.Left;
            live.Children.Add(phase);
            live.Children.Add(lines);
            live.Children.Add(chart);
            stop.Margin = new Thickness(0, 12, 0, 0);
            live.Children.Add(stop);
            var lastChart = DateTime.MinValue;
            _update = s =>
            {
                if (Stress.Run is not { } r || Stress.Now == Stress.Phase.Idle) { Go("stress"); return; }
                var elapsed = DateTime.Now - r.Start;
                phase.Text = Stress.Now == Stress.Phase.Running
                    ? $"Under load: {Clock(elapsed)} of {r.Minutes} min"
                    : $"Cooling down: {Clock(DateTime.Now - Stress.CoolStart)}" + (r.IdleCpuTemp is { } idle ? $" (waiting for {Units.Format(SensorType.Temperature, idle + 5, Store.Current.Fahrenheit)})" : "");
                var f = Store.Current.Fahrenheit;
                string T(float? v) => v is { } x ? Units.Format(SensorType.Temperature, x, f) : "—";
                var rows = new List<(string, string)>();
                if (r.Cpu || Stress.Now == Stress.Phase.Cooling)
                {
                    var clock = Picks.CpuClock(s);
                    rows.Add(("CPU", $"{T(Picks.CpuTemp(s)?.Value)} (highest {T(r.PeakCpuTemp)}) · load {Picks.CpuLoad(s)?.Value:0} %" +
                        (clock is { } c ? $" · {c / 1000:0.00} GHz" : "") + (Picks.CpuPower(s)?.Value is > 0 and var w ? $" · {w:0} W" : "")));
                }
                if (r.Gpu && Picks.DedicatedGpu(s) is { } g)
                {
                    var clock = Picks.GpuClock(s, g);
                    rows.Add(("Graphics", g.Asleep ? "asleep" : $"{T(Picks.GpuTemp(s, g)?.Value)} (highest {T(r.PeakGpuTemp)}) · load {Picks.GpuLoad(s, g)?.Value:0} %" +
                        (clock is { } c ? $" · {c:0} MHz" : "") + (Picks.GpuPower(s, g)?.Value is { } w ? $" · {w:0} W" : "")));
                }
                if (Stress.GpuError is { } error) rows.Add(("Graphics", "couldn't be loaded: " + error));
                if (Slowdowns.Between(r.Start, DateTime.Now) is { Count: > 0 } slow) rows.Add(("Slowdowns", string.Join(", ", slow.Select(x => $"{x.Part} {x.Why}").Distinct())));
                FillGrid(lines, rows);

                if (s.Time - lastChart < TimeSpan.FromSeconds(2)) return;
                lastChart = s.Time;
                var ids = new List<string?> { Picks.CpuTemp(s)?.Id };
                if (Picks.DedicatedGpu(s) is { } gg) ids.Add(Picks.GpuTemp(s, gg)?.Id);
                var real = ids.OfType<string>().ToList();
                var from = r.Start.AddSeconds(-30);
                var to = DateTime.Now.AddSeconds(5) < from.AddMinutes(r.Minutes + 2) ? from.AddMinutes(r.Minutes + 2) : DateTime.Now.AddSeconds(5);
                var data = History.Series(real, from, DateTime.Now);
                var series = real.Select((id, i) => new Series(id, s.Find(id)?.LongLabel ?? id, Chart.Palette[i],
                    (data.GetValueOrDefault(id) ?? []).Select(p => new Point(p.Time, Units.ToChart(SensorType.Temperature, p.Min, f), Units.ToChart(SensorType.Temperature, p.Avg, f), Units.ToChart(SensorType.Temperature, p.Max, f))).ToList())).ToList();
                chart.Marks = Slowdowns.Between(from, DateTime.Now).Select(x => (x.Start, x.End)).ToList();
                chart.Set(Units.ChartKind(SensorType.Temperature), series, from, to);
            };
        }

        // results
        var results = Stress.Results();
        if (results.Count > 0)
        {
            stack.Children.Add(Section("Results"));
            for (var i = 0; i < results.Count; i++)
            {
                var previous = results.Skip(i + 1).FirstOrDefault(x => x.Cpu == results[i].Cpu && x.Gpu == results[i].Gpu);
                stack.Children.Add(ResultRow(results[i], previous));
            }
        }
        _leavePage = () => Stress.Changed -= Changed;
        Stress.Changed += Changed;
        return Scroll(stack);

        void Changed() => Dispatcher.BeginInvoke(() => { if (_page == "stress" && IsVisible) Go("stress"); });
    }

    private static string Clock(TimeSpan t) => $"{(int)t.TotalMinutes}:{t.Seconds:00}";

    private Border ResultRow(StressResult r, StressResult? previous)
    {
        var f = Store.Current.Fahrenheit;
        string T(float? v) => v is { } x ? Units.Format(SensorType.Temperature, x, f) : "—";
        var what = r.Cpu && r.Gpu ? "CPU and graphics" : r.Cpu ? "CPU" : "Graphics";
        var outcome = r.Outcome switch { "stopped" => " · stopped early", "safety" => " · stopped for safety", _ => "" };
        var dock = new DockPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        var sensors = new List<string?> { Picks.CpuTemp(Sensors.Current)?.Id, Picks.CpuPower(Sensors.Current)?.Id };
        if (Picks.DedicatedGpu(Sensors.Current) is { } gpu)
            sensors.AddRange([Picks.GpuTemp(Sensors.Current, gpu)?.Id, Picks.GpuPower(Sensors.Current, gpu)?.Id]);
        var end = r.End.AddSeconds(r.CoolSeconds ?? 300);
        buttons.Children.Add(Ui.Button(G.Graphs, "Graphs", () => ShowGraphWindow(r.Start.AddMinutes(-1), end, $"Stress test, {r.Start:d MMM HH:mm}", sensors.OfType<string>().ToList())));
        var delete = Ui.IconButton(G.Delete, "Delete this result", () => { Stress.Delete(r); Go("stress"); }, 14, "Delete");
        delete.Margin = new Thickness(6, 0, 0, 0);
        buttons.Children.Add(delete);
        DockPanel.SetDock(buttons, Dock.Right);
        dock.Children.Add(buttons);

        var words = new StackPanel();
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(new TextBlock { Text = $"{what}, {(int)Math.Round((r.End - r.Start).TotalMinutes)} min", FontSize = 14, FontWeight = FontWeights.SemiBold });
        head.Children.Add(new TextBlock { Text = $"   {r.Start:ddd d MMM yyyy, HH:mm}{outcome}", FontSize = 12.5, Foreground = Ui.R("Muted"), VerticalAlignment = VerticalAlignment.Center });
        words.Children.Add(head);
        var lines = new List<(string, string)>();
        if (r.Cpu)
        {
            var drop = StressResult.Drop(r.CpuClockStart, r.CpuClockEnd);
            var text = r.PeakCpuTemp is null && r.CpuClockStart is null
                ? "loaded, but its temperatures and clocks couldn't be read (SenseDeck wasn't running as administrator)"
                : $"highest {T(r.PeakCpuTemp)}" + (r.IdleCpuTemp is { } idle ? $" (from {T(idle)} at rest)" : "");
            if (r.CpuClockStart is { } cs && r.CpuClockEnd is { } ce) text += $" · clock {cs / 1000:0.00} → {ce / 1000:0.00} GHz" + (drop is > 1 ? $" (−{drop:0} %)" : " (held)");
            if (r.PeakCpuPower is { } pw) text += $" · up to {pw:0} W" + (r.AvgCpuPowerEnd is { } pe ? $", {pe:0} W at the end" : "");
            lines.Add(("CPU", text));
        }
        if (r.Gpu)
        {
            var drop = StressResult.Drop(r.GpuClockStart, r.GpuClockEnd);
            var text = $"highest {T(r.PeakGpuTemp)}";
            if (r.GpuClockStart is { } gs && r.GpuClockEnd is { } ge) text += $" · clock {gs:0} → {ge:0} MHz" + (drop is > 1 ? $" (−{drop:0} %)" : " (held)");
            if (r.PeakGpuPower is { } gw) text += $" · up to {gw:0} W";
            if (r.GpuName.Length > 0) text += $" · {Naming.ShortHardware(r.GpuName)}";
            lines.Add(("Graphics", text));
        }
        lines.Add(("Slowdowns", r.Slowdowns == 0 ? "none" : Text.Count(r.Slowdowns, "slowdown", "slowdowns") + " (it held itself back)"));
        lines.Add(("Cool-down", r.CoolSeconds is { } cool ? $"back near its resting temperature in {Clock(TimeSpan.FromSeconds(cool))}"
            : r.IdleCpuTemp is null ? "not measured (the CPU's temperature couldn't be read)"
            : r.CoolWatched < 295 ? "not measured (stopped watching early)"
            : "it didn't settle within 5 minutes"));
        if (previous is not null && r.PeakCpuTemp is { } p1 && previous.PeakCpuTemp is { } p0 && r.Cpu)
        {
            var d = p1 - p0;
            lines.Add(("Against the last", Math.Abs(d) < 1 ? $"the same peak as on {previous.Start:d MMM}" : $"{(d < 0 ? "" : "+")}{(f ? d * 1.8f : d):0} {(f ? "°F" : "°C")} peak against {previous.Start:d MMM}" + (d < 0 ? " (cooler)" : " (hotter)")));
        }
        if (r.Note is { } note) lines.Add(("Note", note));
        var grid = LineGrid();
        grid.Margin = new Thickness(0, 6, 12, 0);
        FillGrid(grid, lines);
        words.Children.Add(grid);
        dock.Children.Add(words);
        var card = Ui.CardBorder(dock, new Thickness(16, 12, 12, 12));
        card.Margin = new Thickness(0, 0, 0, 8);
        return card;
    }
}
