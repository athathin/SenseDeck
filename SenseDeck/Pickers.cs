using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using SenseDeck.Services;

namespace SenseDeck;

/// <summary>A dialog to tick sensors (graphs, overlay, logs): search, grouped by hardware, the ticked ones kept in their order.</summary>
internal sealed class SensorPicker : Window
{
    private readonly List<string> _picked;
    private readonly StackPanel _list = new();
    private readonly TextBox _search = new();
    private bool _ok;

    private SensorPicker(Window owner, string title, string text, IEnumerable<string> picked, int most)
    {
        _picked = picked.ToList();
        var panel = new StackPanel { Width = 520 };
        panel.Children.Add(Ui.Heading(title));
        if (text.Length > 0) panel.Children.Add(Ui.Muted(text, margin: new Thickness(0, 6, 0, 12)));
        panel.Children.Add(Ui.HintBox(_search, "Search sensors"));
        var scroll = new ScrollViewer { Height = 420, Margin = new Thickness(0, 10, 0, 0), Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        panel.Children.Add(scroll);
        var count = Ui.Muted("", 12.5);
        count.VerticalAlignment = VerticalAlignment.Center;
        var row = new DockPanel { Margin = new Thickness(0, 16, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        var clear = new Button { Content = "Clear", MinWidth = 76, Margin = new Thickness(8, 0, 0, 0) };
        clear.Click += (_, _) => { _picked.Clear(); Fill(count, most); };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 84, Margin = new Thickness(8, 0, 0, 0) };
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 84, Margin = new Thickness(8, 0, 0, 0), Style = Ui.S("AccentButton") };
        ok.Click += (_, _) => { _ok = true; DialogResult = true; };
        buttons.Children.Add(clear);
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        DockPanel.SetDock(buttons, Dock.Right);
        row.Children.Add(buttons);
        row.Children.Add(count);
        panel.Children.Add(row);
        Dialog.Card(this, owner, title, panel);
        _search.TextChanged += (_, _) => Fill(count, most);
        Loaded += (_, _) => { Fill(count, most); _search.Focus(); };
    }

    private void Fill(TextBlock count, int most)
    {
        _list.Children.Clear();
        var s = Sensors.Current;
        var all = Store.Current.ShowAllSensors;
        var words = _search.Text.Trim();
        foreach (var hw in s.Hardware)
        {
            var mine = s.Sensors.Where(x => x.HardwareId == hw.Id && (all || !x.Noise || _picked.Contains(x.Id))
                && (words.Length == 0 || x.Label.Contains(words, StringComparison.CurrentCultureIgnoreCase) || hw.Name.Contains(words, StringComparison.CurrentCultureIgnoreCase))).ToList();
            if (mine.Count == 0) continue;
            var head = Ui.IconText(G.Of(hw.Group), hw.Name, null, 13);
            head.Margin = new Thickness(0, _list.Children.Count == 0 ? 0 : 12, 0, 4);
            _list.Children.Add(head);
            foreach (var x in mine)
            {
                var box = new CheckBox
                {
                    Content = $"{x.Label}   {Units.Format(x, x.Value)}",
                    IsChecked = _picked.Contains(x.Id),
                    Margin = new Thickness(24, 3, 0, 3)
                };
                Ui.AutomationName(box, x.Label);
                var id = x.Id;
                box.Checked += (_, _) =>
                {
                    if (!_picked.Contains(id)) _picked.Add(id);
                    if (most > 0 && _picked.Count > most) { _picked.Remove(id); box.IsChecked = false; }
                    Count(count, most);
                };
                box.Unchecked += (_, _) => { _picked.Remove(id); Count(count, most); };
                _list.Children.Add(box);
            }
        }
        Count(count, most);
    }

    private void Count(TextBlock count, int most) =>
        count.Text = Text.Count(_picked.Count, "sensor", "sensors") + " picked" + (most > 0 ? $" (up to {most})" : "");

    /// <summary>The ticked sensors (in the order they were ticked), or null when cancelled.</summary>
    public static List<string>? Pick(Window owner, string title, string text, IEnumerable<string> picked, int most = 0)
    {
        var d = new SensorPicker(owner, title, text, picked, most);
        return d.ShowDialog() == true && d._ok ? d._picked : null;
    }

    /// <summary>One sensor (the tray icon's): its id, "" for none, null when cancelled.</summary>
    public static string? PickOne(Window owner, string title, string text, string? current)
    {
        var list = Pick(owner, title, text, current is { Length: > 0 } ? [current] : [], 1);
        return list is null ? null : list.FirstOrDefault() ?? "";
    }
}

internal sealed partial class MainWindow
{
    /// <summary>Makes (rule null) or changes an alert rule.</summary>
    private void EditRule(AlertRule? rule, SensorView? sensor = null)
    {
        var snap = Sensors.Current;
        var candidates = snap.Sensors.Where(x => !x.Noise && x.Type is not (LibreHardwareMonitor.Hardware.SensorType.Data or LibreHardwareMonitor.Hardware.SensorType.Factor or LibreHardwareMonitor.Hardware.SensorType.Energy)).ToList();
        sensor ??= rule is null ? Picks.CpuTemp(snap) ?? candidates.FirstOrDefault() : snap.Find(rule.Sensor);
        if (sensor is not null && !candidates.Contains(sensor)) candidates.Insert(0, sensor);
        if (candidates.Count == 0) { Dialog.Tell(this, "No sensors yet", "SenseDeck is still reading the sensors. Try again in a moment."); return; }

        var f = Store.Current.Fahrenheit;
        var panel = new StackPanel();
        panel.Children.Add(Ui.Label("Sensor", 0));
        var combo = new ComboBox { ItemsSource = candidates.Select(x => $"{x.LongLabel}  ({Units.Format(x, x.Value)})").ToList(), SelectedIndex = Math.Max(0, sensor is null ? 0 : candidates.IndexOf(sensor)), MaxDropDownHeight = 360 };
        Ui.AutomationName(combo, "Sensor");
        panel.Children.Add(combo);
        panel.Children.Add(Ui.Label("Alert when it's"));
        var above = rule?.Above ?? true;
        panel.Children.Add(Ui.Choices("dir", ["Above", "Below"], above ? 0 : 1, i => above = i == 0, "Direction"));
        var unit = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), Foreground = Ui.R("Muted") };
        var limit = new TextBox { Width = 110 };
        Ui.AutomationName(limit, "Limit");
        var limitRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        limitRow.Children.Add(limit);
        limitRow.Children.Add(unit);
        panel.Children.Add(limitRow);
        panel.Children.Add(Ui.Label("For at least (seconds)"));
        var seconds = new TextBox { Width = 110, Text = (rule?.Seconds ?? 10).ToString(CultureInfo.CurrentCulture), HorizontalAlignment = HorizontalAlignment.Left };
        Ui.AutomationName(seconds, "Seconds");
        panel.Children.Add(seconds);
        var hint = Ui.Muted("It goes off once, then again only after the value has come back.", 12, new Thickness(0, 10, 0, 0));
        panel.Children.Add(hint);

        void SensorChanged()
        {
            var x = candidates[Math.Max(0, combo.SelectedIndex)];
            unit.Text = Units.Unit(x.Type, f);
            if (rule is null || rule.Sensor != x.Id)
            {
                // a sensible start: a bit above the highest seen so far (temperatures: 90)
                var start = x.Type == LibreHardwareMonitor.Hardware.SensorType.Temperature ? 90 : x.Type is LibreHardwareMonitor.Hardware.SensorType.Load or LibreHardwareMonitor.Hardware.SensorType.Level ? 90 : Math.Ceiling((x.Max ?? 0) * 1.2);
                limit.Text = Units.Shown(x.Type, start, f).ToString("0.##", CultureInfo.CurrentCulture);
            }
            else limit.Text = Units.Shown(x.Type, rule.Limit, f).ToString("0.##", CultureInfo.CurrentCulture);
        }
        combo.SelectionChanged += (_, _) => SensorChanged();
        SensorChanged();

        var w = new Window();
        var outer = new StackPanel { Width = 440 };
        outer.Children.Add(Ui.Heading(rule is null ? "New alert" : "Change alert"));
        outer.Children.Add(new Border { Height = 12 });
        outer.Children.Add(panel);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 84 };
        var save = new Button { Content = rule is null ? "Add" : "Save", IsDefault = true, MinWidth = 84, Margin = new Thickness(8, 0, 0, 0), Style = Ui.S("AccentButton") };
        save.Click += (_, _) =>
        {
            if (!double.TryParse(limit.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var l) && !double.TryParse(limit.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out l))
            {
                hint.Text = "The limit must be a number.";
                hint.Foreground = Ui.R("Danger");
                return;
            }
            if (!int.TryParse(seconds.Text, out var sec) || sec < 0) sec = 0;
            var x = candidates[Math.Max(0, combo.SelectedIndex)];
            var made = rule ?? new AlertRule();
            var id = made.Id;
            Store.Update(st =>
            {
                var target = st.Alerts.FirstOrDefault(r => r.Id == id);
                if (target is null) { target = new AlertRule { Id = id }; st.Alerts.Add(target); }
                target.Sensor = x.Id;
                target.SensorName = x.LongLabel;
                target.Above = above;
                target.Limit = Units.Own(x.Type, l, f);
                target.Seconds = Math.Min(sec, 3600);
                target.On = true;
            });
            Alerts.Reset(id);
            w.DialogResult = true;
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        outer.Children.Add(buttons);
        Dialog.Card(w, this, rule is null ? "New alert" : "Change alert", outer);
        if (w.ShowDialog() == true && _page == "alerts") Go("alerts");
    }
}
