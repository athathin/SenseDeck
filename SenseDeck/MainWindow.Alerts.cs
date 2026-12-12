using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SenseDeck.Services;

namespace SenseDeck;

internal sealed partial class MainWindow
{
    private UIElement AlertsPage()
    {
        Action(Ui.Button(G.Info, "Test card", AlertWindow.Test, tip: "Shows what an alert looks like"));
        Action(Ui.Button(G.Add, "New alert", () => EditRule(null), "AccentButton"));

        var stack = new StackPanel();
        var s = Store.Current;
        var snap = Sensors.Current;
        _subtitle.Text = Text.Count(s.Alerts.Count(r => r.On), "alert on", "alerts on");

        var rules = new StackPanel();
        var lines = new List<(AlertRule Rule, TextBlock Line)>();
        void Lines(Snapshot now)
        {
            foreach (var (rule, line) in lines)
            {
                var sensor = now.Find(rule.Sensor);
                var value = sensor is null ? "" : sensor.Value is null ? " · now: not read" : " · now " + Units.Format(sensor, sensor.Value);
                var condition = sensor is null ? (rule.Above ? "above " : "below ") + rule.Limit.ToString("0.##", CultureInfo.CurrentCulture) : Alerts.Condition(rule, sensor.Type);
                var fired = Alerts.IsFired(rule.Id);
                line.Text = condition + value + (fired ? " · going off now" : "");
                line.Foreground = fired ? Ui.R("Danger") : Ui.R("Muted");
            }
        }
        if (s.Alerts.Count == 0) rules.Children.Add(Ui.Muted("No alerts yet. Add one with New alert, or right-click a sensor on the Sensors page.", 13));
        foreach (var rule in s.Alerts)
        {
            var sensor = snap.Find(rule.Sensor);
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            var id = rule.Id;
            var on = Ui.Switch("", rule.On, v => Store.Update(x => { if (x.Alerts.FirstOrDefault(r => r.Id == id) is { } r) r.On = v; }));
            Ui.AutomationName(on, "On: " + (sensor?.LongLabel ?? rule.SensorName));
            on.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(on, Dock.Left);
            row.Children.Add(on);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            buttons.Children.Add(Ui.IconButton(G.Edit, "Change", () => EditRule(rule)));
            buttons.Children.Add(Ui.IconButton(G.Delete, "Delete", () =>
            {
                Store.Update(x => x.Alerts.RemoveAll(r => r.Id == id));
                Alerts.Reset(id);
                Go("alerts");
            }));
            DockPanel.SetDock(buttons, Dock.Right);
            row.Children.Add(buttons);
            var words = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(new TextBlock { Text = sensor?.LongLabel ?? rule.SensorName + " (not found now)", FontSize = 13.5, FontWeight = FontWeights.SemiBold });
            var line = Ui.Muted("", 12.5);
            lines.Add((rule, line));
            words.Children.Add(line);
            row.Children.Add(words);
            rules.Children.Add(row);
        }
        var soundRow = Ui.Switch("Play a sound", s.AlertSound, v => Store.Update(x => x.AlertSound = v));
        soundRow.Margin = new Thickness(0, 14, 0, 0);
        rules.Children.Add(soundRow);
        stack.Children.Add(Ui.Card("Limits", "A card pops up in the corner when a sensor stays past its limit, also while the window is closed (SenseDeck in the tray).", rules));

        var recent = new StackPanel();
        void FillRecent()
        {
            recent.Children.Clear();
            if (Alerts.Recent.Count == 0) recent.Children.Add(Ui.Muted("Nothing yet.", 13));
            foreach (var e in Alerts.Recent.Take(60))
            {
                var r = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                var when = new TextBlock { Text = e.Time.ToString(e.Time.Date == DateTime.Today ? "HH:mm" : "d MMM HH:mm", CultureInfo.CurrentCulture), Width = 92, Foreground = Ui.R("Muted"), FontSize = 12.5 };
                DockPanel.SetDock(when, Dock.Left);
                r.Children.Add(when);
                var glyph = Ui.Glyph(e.Cleared ? G.Check : G.Alerts, 12, e.Cleared ? Ui.R("Good") : Ui.R("Danger"));
                glyph.Margin = new Thickness(0, 0, 10, 0);
                DockPanel.SetDock(glyph, Dock.Left);
                r.Children.Add(glyph);
                r.Children.Add(new TextBlock { Text = $"{e.Title}  ·  {e.Text}", FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis });
                recent.Children.Add(r);
            }
        }
        FillRecent();
        var clear = Ui.Button(G.Delete, "Clear", () => { Alerts.ClearRecent(); FillRecent(); });
        clear.HorizontalAlignment = HorizontalAlignment.Left;
        clear.Margin = new Thickness(0, 12, 0, 0);
        var recentPanel = new StackPanel();
        recentPanel.Children.Add(recent);
        recentPanel.Children.Add(clear);
        stack.Children.Add(Ui.Card("Recent alerts", "", recentPanel));

        // slowdowns
        var slowPanel = new StackPanel();
        void FillSlow()
        {
            slowPanel.Children.Clear();
            var list = Slowdowns.All();
            if (list.Count == 0) slowPanel.Children.Add(Ui.Muted("None seen yet.", 13));
            var f = Store.Current.Fahrenheit;
            foreach (var x in list.Take(60))
            {
                var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.Children.Add(new TextBlock { Text = x.Start.ToString("d MMM, HH:mm:ss"), FontSize = 12.5, Foreground = Ui.R("Muted") });
                var going = x == Slowdowns.Detector.ActiveCpu || x == Slowdowns.Detector.ActiveGpu;
                var clock = x.Part == "CPU" ? $"{x.LowClock / 1000:0.00} GHz" : $"{x.LowClock:0} MHz";
                var detail = $"{x.Part} slowed down: {x.Why}, for {(going ? "now " : "")}{Length(x.Length)}" +
                    (x.PeakTemp > 0 ? $" · up to {Units.Format(LibreHardwareMonitor.Hardware.SensorType.Temperature, x.PeakTemp, f)}" : "") +
                    (x.LowClock > 0 ? $" · clock down to {clock}" : "");
                var text = new TextBlock { Text = detail, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Foreground = going ? Ui.R("Warn") : Ui.R("Text") };
                Grid.SetColumn(text, 1);
                row.Children.Add(text);
                slowPanel.Children.Add(row);
            }
        }
        static string Length(TimeSpan t) => t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} min {t.Seconds} s" : $"{Math.Max(1, (int)t.TotalSeconds)} s";
        FillSlow();
        var slowHolder = new StackPanel();
        var slowSwitch = Ui.Switch("A card when one lasts over 30 seconds", Store.Current.SlowdownAlerts, on => Store.Update(x => x.SlowdownAlerts = on));
        slowSwitch.Margin = new Thickness(0, 0, 0, 12);
        slowHolder.Children.Add(slowSwitch);
        slowHolder.Children.Add(slowPanel);
        stack.Children.Add(Ui.Card("Slowdowns",
            "When the CPU or graphics card holds itself back: at its temperature limit (too hot), or under a power limit while busy. Also shaded red on the graphs.", slowHolder));
        void SlowChanged() => Dispatcher.BeginInvoke(() => { if (_page == "alerts") FillSlow(); });
        Slowdowns.Changed += SlowChanged;

        // the "now" values and "going off" marks follow the readings; new alerts show up in the list
        Lines(snap);
        _update = Lines;
        void Changed() => Dispatcher.BeginInvoke(() => { if (_page == "alerts") FillRecent(); });
        Alerts.RecentChanged += Changed;
        _leavePage = () => { Alerts.RecentChanged -= Changed; Slowdowns.Changed -= SlowChanged; };
        return Scroll(stack);
    }
}
