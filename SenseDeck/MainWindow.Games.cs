using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using LibreHardwareMonitor.Hardware;
using SenseDeck.Services;

namespace SenseDeck;

internal sealed partial class MainWindow
{
    private UIElement GamesPage()
    {
        var stack = new StackPanel();
        Action(Ui.Button(G.Add, "Count a program as a game…", AddGameProgram));
        var settings = Store.Current;
        if (!settings.GamesOn)
            stack.Children.Add(Banner("Recording game sessions is off (Settings › Games)."));

        var now = new StackPanel();
        var nowCard = Card("Playing now", now);
        nowCard.Visibility = Visibility.Collapsed;
        stack.Children.Add(nowCard);

        var sessions = Games.All().Where(g => g != Games.Current).ToList();
        _subtitle.Text = sessions.Count == 0 ? "" : Text.Count(sessions.Count, "session", "sessions");

        if (sessions.Count == 0 && Games.Current is null)
            stack.Children.Add(Ui.Muted("No games played yet since SenseDeck 0.2. A session is recorded on its own when a game runs for over 2 minutes: " +
                "anything started from a Steam, Epic, GOG, Xbox, EA, Ubisoft or Riot games folder, a game in GameDeck's library, or a program you count as a game.",
                13.5, new Thickness(0, 10, 0, 12)));

        // per game, the last 30 days
        var month = sessions.Where(g => g.Start >= DateTime.Now.AddDays(-30)).GroupBy(g => g.Game).OrderByDescending(g => g.Sum(x => x.Length.Ticks)).ToList();
        if (month.Count > 0)
        {
            var grid = new Grid();
            string[] heads = ["Game", "Sessions", "Played", "CPU avg / peak", "GPU avg / peak"];
            foreach (var _ in heads) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = grid.ColumnDefinitions.Count == 0 ? new GridLength(2, GridUnitType.Star) : new GridLength(1, GridUnitType.Star) });
            void Cell(int row, int col, string text, bool head = false)
            {
                var t = new TextBlock { Text = text, FontSize = 12.5, Foreground = head ? Ui.R("Muted") : Ui.R("Text"), Margin = new Thickness(0, 3, 12, 3), TextTrimming = TextTrimming.CharacterEllipsis };
                Grid.SetRow(t, row);
                Grid.SetColumn(t, col);
                grid.Children.Add(t);
            }
            grid.RowDefinitions.Add(new RowDefinition());
            for (var i = 0; i < heads.Length; i++) Cell(0, i, heads[i], true);
            var r = 1;
            foreach (var g in month)
            {
                grid.RowDefinitions.Add(new RowDefinition());
                Cell(r, 0, g.Key);
                Cell(r, 1, g.Count().ToString(CultureInfo.CurrentCulture));
                Cell(r, 2, HealthWatch.Hours(TimeSpan.FromTicks(g.Sum(x => x.Length.Ticks))));
                Cell(r, 3, AvgPeak(g, "cpuTemp"));
                Cell(r, 4, AvgPeak(g, "gpuTemp"));
                r++;
            }
            stack.Children.Add(Card("The last 30 days", grid));
        }

        if (sessions.Count > 0)
        {
            stack.Children.Add(Section("Sessions"));
            foreach (var g in sessions.Take(100)) stack.Children.Add(SessionRow(g));
        }

        // what counts as a game
        var marked = settings.GameExes.Concat(settings.NotGames).ToList();
        if (marked.Count > 0)
        {
            var list = new StackPanel();
            foreach (var exe in settings.GameExes) list.Children.Add(MarkedRow(exe, true));
            foreach (var exe in settings.NotGames) list.Children.Add(MarkedRow(exe, false));
            stack.Children.Add(Card("Your choices", list));
        }

        _update = s =>
        {
            if (Games.Current is not { } c) { nowCard.Visibility = Visibility.Collapsed; return; }
            nowCard.Visibility = Visibility.Visible;
            now.Children.Clear();
            now.Children.Add(new TextBlock { Text = c.Game, FontSize = 18, FontWeight = FontWeights.SemiBold });
            now.Children.Add(Ui.Muted($"Since {c.Start:HH:mm} ({HealthWatch.Hours(c.Length)}) · {c.Exe}", 12.5, new Thickness(0, 2, 0, 8)));
            now.Children.Add(new TextBlock { Text = Summary(c), FontSize = 13, TextWrapping = TextWrapping.Wrap });
        };
        _leavePage = () => Games.Changed -= Refresh;
        Games.Changed += Refresh;
        return Scroll(stack);

        void Refresh() => Dispatcher.BeginInvoke(() => { if (_page == "games" && IsVisible) Go("games"); });
    }

    private static string AvgPeak(IEnumerable<GameSession> sessions, string key)
    {
        var stats = sessions.Select(x => x.Of(key)).OfType<Stat>().Where(x => x.Count > 0).ToList();
        if (stats.Count == 0) return "—";
        var f = Store.Current.Fahrenheit;
        var avg = (float)(stats.Sum(x => x.Sum) / stats.Sum(x => x.Count));
        return $"{Units.Format(SensorType.Temperature, avg, f)} / {Units.Format(SensorType.Temperature, stats.Max(x => x.Max), f)}";
    }

    /// <summary>A session's numbers in one line.</summary>
    private static string Summary(GameSession g)
    {
        var f = Store.Current.Fahrenheit;
        var parts = new List<string>();
        string T(float v) => Units.Format(SensorType.Temperature, v, f);
        if (g.Of("cpuTemp") is { Avg: { } ca, Peak: { } cp }) parts.Add($"CPU {T(ca)} average, {T(cp)} peak");
        if (g.Of("gpuTemp") is { Avg: { } ga, Peak: { } gp }) parts.Add($"GPU {T(ga)} average, {T(gp)} peak");
        if (g.Of("cpuLoad")?.Avg is { } cl) parts.Add($"CPU load {cl:0} %");
        if (g.Of("gpuLoad")?.Avg is { } gl) parts.Add($"GPU load {gl:0} %");
        if (g.Of("cpuClock")?.Avg is { } cc) parts.Add($"CPU clock {cc / 1000:0.00} GHz");
        if (g.Of("gpuClock")?.Avg is { } gc) parts.Add($"GPU clock {gc:0} MHz");
        if (g.Of("cpuPower")?.Avg is { } cw) parts.Add($"CPU {cw:0} W");
        if (g.Of("gpuPower")?.Avg is { } gw) parts.Add($"GPU {gw:0} W");
        if (g.Of("ramLoad")?.Peak is { } rp) parts.Add($"RAM up to {rp:0} %");
        var slow = g == Games.Current ? Slowdowns.Between(g.Start, DateTime.Now).Count : g.Slowdowns;
        parts.Add(slow == 0 ? "no slowdowns" : Text.Count(slow, "slowdown", "slowdowns"));
        return string.Join(" · ", parts);
    }

    private Border SessionRow(GameSession g)
    {
        var dock = new DockPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        var graphs = Ui.Button(G.Graphs, "Graphs", () =>
            ShowGraphWindow(g.Start, g.End, $"{g.Game}, {g.Start:d MMM HH:mm}–{g.End:HH:mm}", g.Sensors));
        Ui.AutomationName(graphs, $"Graphs of {g.Game} at {g.Start:HH:mm}");
        buttons.Children.Add(graphs);
        var delete = Ui.IconButton(G.Delete, "Delete this session", () =>
        {
            if (Dialog.Confirm(this, "Delete this session?", $"{g.Game} on {g.Start:d MMM yyyy, HH:mm}.", "Delete")) Games.Delete(g);
        }, 14, "Delete");
        delete.Margin = new Thickness(6, 0, 0, 0);
        buttons.Children.Add(delete);
        DockPanel.SetDock(buttons, Dock.Right);
        dock.Children.Add(buttons);
        var words = new StackPanel();
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(new TextBlock { Text = g.Game, FontSize = 14, FontWeight = FontWeights.SemiBold });
        head.Children.Add(new TextBlock { Text = $"   {g.Start:ddd d MMM, HH:mm}–{g.End:HH:mm} ({HealthWatch.Hours(g.Length)})", FontSize = 12.5, Foreground = Ui.R("Muted"), VerticalAlignment = VerticalAlignment.Center });
        words.Children.Add(head);
        words.Children.Add(new TextBlock { Text = Summary(g), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 12, 0) });
        dock.Children.Add(words);
        var card = Ui.CardBorder(dock, new Thickness(16, 12, 12, 12));
        card.Margin = new Thickness(0, 0, 0, 8);
        return card;
    }

    private UIElement MarkedRow(string exe, bool game)
    {
        var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
        var remove = Ui.Button(G.Close, "Forget", () =>
        {
            Store.Update(x => { x.GameExes.Remove(exe); x.NotGames.Remove(exe); });
            Go("games");
        });
        DockPanel.SetDock(remove, Dock.Right);
        row.Children.Add(remove);
        row.Children.Add(new TextBlock { Text = $"{exe}: {(game ? "a game" : "not a game")}", FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
        return row;
    }

    /// <summary>Picks a running program to count as a game (or, if it's taken for one, as not a game).</summary>
    private void AddGameProgram()
    {
        var programs = Programs.Current.Where(p => p.Path is not null && !p.Path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(p => p.Cpu + p.Gpu).ThenBy(p => p.Name).ToList();
        var list = new ListBox { Height = 320, Margin = new Thickness(0, 10, 0, 0) };
        foreach (var p in programs) list.Items.Add(new ListBoxItem { Content = $"{p.Name}  ({p.Exe})", Tag = p });
        var choice = 0;
        var kind = Ui.Choices("gamekind", ["It's a game", "It's not a game"], 0, i => choice = i, "Kind");
        kind.Margin = new Thickness(0, 10, 0, 0);
        var panel = new StackPanel();
        panel.Children.Add(Ui.Muted("Pick a program that's running now. Games are found on their own from the usual game folders; use this for one that isn't, or for a program that was taken for a game.", 12.5));
        panel.Children.Add(list);
        panel.Children.Add(kind);
        if (!Dialog.Offer(this, "Count a program as a game", "", "Save", "Cancel", panel) || list.SelectedItem is not ListBoxItem { Tag: ProgramUse picked }) return;
        var exe = picked.Exe.ToLowerInvariant();
        Store.Update(x =>
        {
            x.GameExes.Remove(exe);
            x.NotGames.Remove(exe);
            (choice == 0 ? x.GameExes : x.NotGames).Add(exe);
        });
        Go("games");
    }
}
