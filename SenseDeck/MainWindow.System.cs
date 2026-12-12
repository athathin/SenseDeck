using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using SenseDeck.Services;

namespace SenseDeck;

internal sealed partial class MainWindow
{
    private List<InfoCard> _info = [];

    private UIElement SystemPage()
    {
        var stack = new StackPanel();
        stack.Children.Add(Ui.Muted("Reading the hardware…", 14, new Thickness(0, 10, 0, 0)));
        Action(Ui.Button(G.Copy, "Copy", () =>
        {
            if (_info.Count > 0) Clipboard.SetText(SystemInfo.Report(_info));
        }, tip: "Copy everything on this page as text"));
        Action(Ui.Button(G.Save, "Save report", SaveReport));
        Action(Ui.Button(G.Refresh, "Refresh", () => Go("system")));
        _ = Load(stack);
        return Scroll(stack);
    }

    private async Task Load(StackPanel stack)
    {
        // the first reading has to be there (drive and battery sensors)
        for (var i = 0; i < 50 && !Sensors.Ready; i++) await Task.Delay(200);
        List<InfoCard> cards;
        try { cards = await SystemInfo.Read(Sensors.Current); }
        catch (Exception e)
        {
            Log.Write(e, "System page");
            cards = [];
        }
        if (_page != "system") return;
        _info = cards;
        stack.Children.Clear();
        var health = cards.Where(c => c.Health != Health.None).ToList();
        if (health.Count > 0)
        {
            stack.Children.Add(Section("Health"));
            foreach (var c in health) stack.Children.Add(InfoCardView(c));
            var worst = health.Max(c => c.Health);
            _subtitle.Text = worst switch
            {
                Health.Bad => "something needs attention",
                Health.Watch => "something to keep an eye on",
                _ => "all healthy"
            };
        }
        var problems = new StackPanel();
        stack.Children.Add(Section("Problems Windows recorded (last 90 days)"));
        stack.Children.Add(Card(problems));
        var week = new StackPanel();
        stack.Children.Add(Section("The last 7 days"));
        stack.Children.Add(Card(week));
        _ = LoadProblems(problems);
        _ = LoadWeek(week);
        stack.Children.Add(Section("Hardware"));
        var wrap = new WrapPanel { Margin = new Thickness(-6, 0, 0, 0) };
        foreach (var c in cards.Where(c => c.Health == Health.None))
        {
            var view = InfoCardView(c);
            view.Width = 420;
            view.Margin = new Thickness(6, 0, 6, 12);
            wrap.Children.Add(view);
        }
        stack.Children.Add(wrap);
    }

    private static Border InfoCardView(InfoCard c)
    {
        var panel = new StackPanel();
        var head = new DockPanel();
        var glyph = Ui.Glyph(c.Glyph, 16, Ui.R("Accent"));
        glyph.Margin = new Thickness(0, 0, 10, 0);
        DockPanel.SetDock(glyph, Dock.Left);
        head.Children.Add(glyph);
        var title = new TextBlock { Text = c.Title, FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(title, Dock.Left);
        head.Children.Add(title);
        head.Children.Add(new TextBlock { Text = c.Subtitle, FontSize = 13, Foreground = Ui.R("Muted"), Margin = new Thickness(10, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        panel.Children.Add(head);

        if (c.Verdict.Length > 0)
        {
            var color = c.Health switch { Health.Bad => Ui.R("Danger"), Health.Watch => Ui.R("Warn"), _ => Ui.R("Good") };
            var verdict = new DockPanel { Margin = new Thickness(0, 12, 0, 2) };
            var dot = new Ellipse { Width = 10, Height = 10, Fill = color, Margin = new Thickness(2, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(dot, Dock.Left);
            verdict.Children.Add(dot);
            verdict.Children.Add(new TextBlock { Text = c.Verdict, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = color, TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(verdict);
        }

        panel.Children.Add(Lines(c.Lines, new Thickness(0, 12, 0, 0)));
        if (c.Details is { Count: > 0 } details)
        {
            var more = Lines(details, new Thickness(0, 8, 0, 0));
            more.Visibility = Visibility.Collapsed;
            var toggle = Ui.Button(G.Info, "SMART details", () => { });
            toggle.HorizontalAlignment = HorizontalAlignment.Left;
            toggle.Margin = new Thickness(0, 12, 0, 0);
            toggle.Click += (_, _) => more.Visibility = more.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            panel.Children.Add(toggle);
            panel.Children.Add(more);
        }
        var card = Ui.CardBorder(panel, new Thickness(18, 14, 18, 16));
        card.Margin = new Thickness(0, 0, 0, 12);
        return card;
    }

    private static Grid Lines(IReadOnlyList<InfoLine> lines, Thickness margin)
    {
        var grid = new Grid { Margin = margin };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < lines.Count; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition());
            var label = new TextBlock { Text = lines[i].Label, FontSize = 12.5, Foreground = Ui.R("Muted"), Margin = new Thickness(0, 2, 12, 2), TextWrapping = TextWrapping.Wrap };
            var value = new TextBox { Text = lines[i].Value, FontSize = 12.5, Style = Ui.S("SelectableText"), Margin = new Thickness(0, 2, 0, 2), TextWrapping = TextWrapping.Wrap };
            Grid.SetRow(label, i);
            Grid.SetRow(value, i);
            Grid.SetColumn(value, 1);
            grid.Children.Add(label);
            grid.Children.Add(value);
        }
        return grid;
    }

    private void SaveReport()
    {
        if (_info.Count == 0) return;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = $"SenseDeck report {DateTime.Now:yyyy-MM-dd}.txt",
            Filter = "Text file (*.txt)|*.txt",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };
        if (dialog.ShowDialog(this) != true) return;
        try { File.WriteAllText(dialog.FileName, SystemInfo.Report(_info)); }
        catch (Exception e) { Dialog.Tell(this, "Couldn't save", e.Message); }
    }
}

internal sealed partial class MainWindow
{
    private async Task LoadProblems(StackPanel panel)
    {
        panel.Children.Add(Ui.Muted("Reading Windows' event log…", 12.5));
        var list = await Task.Run(() => Problems.Read(90));
        if (_page != "system") return;
        panel.Children.Clear();
        if (list.Count == 0)
        {
            var ok = new DockPanel();
            var dot = new Ellipse { Width = 10, Height = 10, Fill = Ui.R("Good"), Margin = new Thickness(2, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            ok.Children.Add(dot);
            ok.Children.Add(new TextBlock { Text = "None: no crashes, blue screens, hardware errors, graphics resets or drive errors.", FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Ui.R("Good") });
            panel.Children.Add(ok);
            return;
        }
        string Count(ProblemKind k, string one, string many) => list.Count(p => p.Kind == k) is var n and > 0 ? Text.Count(n, one, many) : "";
        var counts = new[]
        {
            Count(ProblemKind.Crash, "unexpected restart", "unexpected restarts"), Count(ProblemKind.BlueScreen, "blue screen", "blue screens"),
            Count(ProblemKind.Hardware, "hardware error", "hardware errors"), Count(ProblemKind.Graphics, "graphics driver reset", "graphics driver resets"),
            Count(ProblemKind.Drive, "drive error", "drive errors"), Count(ProblemKind.Slowdown, "firmware speed limit", "firmware speed limits")
        }.Where(x => x.Length > 0);
        var serious = list.Any(p => p.Serious && p.Kind is ProblemKind.BlueScreen or ProblemKind.Hardware);
        var head = new TextBlock { Text = string.Join(" · ", counts), FontSize = 13.5, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
            Foreground = serious ? Ui.R("Danger") : Ui.R("Warn") };
        panel.Children.Add(head);
        panel.Children.Add(Ui.Muted("Drive errors on USB sticks and card readers are common (pulled out while in use) and can be ignored; on the main drive they're a warning sign. Disk numbers can change as USB drives come and go.", 12, new Thickness(0, 4, 0, 10)));
        var rows = new StackPanel();
        // the same problem many times in a row is one line ("×14")
        var grouped = new List<(Problem P, int N, DateTime First)>();
        foreach (var p in list)
        {
            if (grouped.Count > 0 && grouped[^1].P.Title == p.Title && (grouped[^1].First - p.Time).TotalDays < 1)
                grouped[^1] = (grouped[^1].P, grouped[^1].N + 1, p.Time);
            else grouped.Add((p, 1, p.Time));
        }
        foreach (var (p, n, first) in grouped)
        {
            var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(new TextBlock { Text = p.Time.ToString("d MMM yyyy, HH:mm"), FontSize = 12.5, Foreground = Ui.R("Muted") });
            var words = new StackPanel();
            words.Children.Add(new TextBlock { Text = p.Title + (n > 1 ? $"  ×{n} (since {first:HH:mm})" : ""), FontSize = 12.5, FontWeight = FontWeights.SemiBold,
                Foreground = p.Serious ? Ui.R("Text") : Ui.R("Muted"), TextWrapping = TextWrapping.Wrap });
            words.Children.Add(new TextBlock { Text = p.Detail, FontSize = 12, Foreground = Ui.R("Muted"), TextWrapping = TextWrapping.Wrap });
            Grid.SetColumn(words, 1);
            row.Children.Add(words);
            rows.Children.Add(row);
        }
        const int shown = 8;
        for (var i = shown; i < rows.Children.Count; i++) rows.Children[i].Visibility = Visibility.Collapsed;
        panel.Children.Add(rows);
        if (rows.Children.Count > shown)
        {
            var more = Ui.Button(G.Info, $"Show all {rows.Children.Count}", () => { });
            more.HorizontalAlignment = HorizontalAlignment.Left;
            more.Margin = new Thickness(0, 8, 0, 0);
            more.Click += (_, _) =>
            {
                for (var i = shown; i < rows.Children.Count; i++) rows.Children[i].Visibility = Visibility.Visible;
                more.Visibility = Visibility.Collapsed;
            };
            panel.Children.Add(more);
        }
    }

    private async Task LoadWeek(StackPanel panel)
    {
        panel.Children.Add(Ui.Muted("Adding up the week…", 12.5));
        var now = DateTime.Now;
        HealthWatch.Week w;
        try { w = await HealthWatch.Summarize(Sensors.Current, now.AddDays(-7), now); }
        catch (Exception e) { Log.Write(e, "Week"); return; }
        if (_page != "system") return;
        panel.Children.Clear();
        panel.Children.Add(WeekGrid(w));
        panel.Children.Add(Ui.Muted(Store.Current.WeeklySummary ? "A card with this summary pops up once a week (Settings › Health)." : "The weekly card is off (Settings › Health).", 12, new Thickness(0, 8, 0, 0)));
    }

    /// <summary>The week's numbers as label / value rows.</summary>
    private static Grid WeekGrid(HealthWatch.Week w)
    {
        var f = Store.Current.Fahrenheit;
        string T(float? v) => v is { } x ? Units.Format(LibreHardwareMonitor.Hardware.SensorType.Temperature, x, f) : "—";
        var lines = new List<(string, string)>();
        if (w.CpuPeak is not null) lines.Add(("CPU", $"highest {T(w.CpuPeak)}, average {T(w.CpuAvg)}"));
        if (w.GpuPeak is not null) lines.Add(("Graphics card", $"highest {T(w.GpuPeak)}"));
        lines.Add(("Slowdowns", w.Slowdowns == 0 ? "none" : $"{Text.Count(w.Slowdowns, "time", "times")}, {HealthWatch.Hours(w.SlowTime)} in all"));
        lines.Add(("Alerts", w.Alerts == 0 ? "none" : Text.Count(w.Alerts, "alert", "alerts")));
        lines.Add(("Windows' log", w.Problems == 0 ? "no problems" : Text.Count(w.Problems, "problem", "problems") + (w.Crashes > 0 ? $" ({Text.Count(w.Crashes, "crash or restart", "crashes or restarts")})" : "")));
        if (w.Sessions > 0) lines.Add(("Games", $"{HealthWatch.Hours(w.Played)} in {Text.Count(w.Sessions, "session", "sessions")}"));
        foreach (var d in w.Drives) lines.Add(("Drive", d));
        if (w.Battery is { } b) lines.Add(("Battery", b));
        var grid = LineGrid(150);
        FillGrid(grid, lines);
        return grid;
    }
}
