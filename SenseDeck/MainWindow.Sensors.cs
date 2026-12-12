using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using SenseDeck.Services;

namespace SenseDeck;

/// <summary>A line of the Sensors list: a hardware heading, or a sensor with its value now, lowest, highest and average.</summary>
internal sealed class SensorRow : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public required string Id { get; init; }
    public bool IsHeader { get; init; }
    public string Glyph { get; init; } = "";
    public FontWeight Weight => IsHeader ? FontWeights.SemiBold : FontWeights.Normal;
    public Thickness Indent => IsHeader ? new Thickness(0, 6, 0, 2) : new Thickness(26, 0, 0, 0);

    private string _name = "", _now = "", _min = "", _max = "", _avg = "";
    private Brush? _nowBrush;

    public string Name { get => _name; set => Set(ref _name, value, nameof(Name)); }
    public string Now { get => _now; set => Set(ref _now, value, nameof(Now)); }
    public string Min { get => _min; set => Set(ref _min, value, nameof(Min)); }
    public string Max { get => _max; set => Set(ref _max, value, nameof(Max)); }
    public string Avg { get => _avg; set => Set(ref _avg, value, nameof(Avg)); }
    public Brush? NowBrush { get => _nowBrush; set { if (!Equals(_nowBrush, value)) { _nowBrush = value; PropertyChanged?.Invoke(this, new(nameof(NowBrush))); } } }

    private void Set(ref string field, string value, string name)
    {
        if (field == value) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

internal sealed partial class MainWindow
{
    private readonly ObservableCollection<SensorRow> _sensorRows = [];
    private string _sensorKey = "";
    private ListView? _sensorList;

    private UIElement SensorsPage()
    {
        _sensorRows.Clear();
        _sensorKey = "";
        var search = new TextBox { Width = 220, VerticalAlignment = VerticalAlignment.Center };
        _actions.Children.Add(Ui.HintBox(search, "Search sensors"));
        Action(Ui.Button(G.Reset, "Reset lowest / highest", Sensors.ResetStats));
        var showAll = Ui.Button(G.Hide, Store.Current.ShowAllSensors ? "Hide extra sensors" : "Show all sensors", () =>
        {
            Store.Update(x => x.ShowAllSensors = !x.ShowAllSensors);
            Go("sensors");
        }, tip: "Limits, distances to TjMax, RAM timings, unused network adapters and the sensors you hid");
        Action(showAll);

        var list = new ListView { Margin = new Thickness(14, 0, 14, 12), ItemsSource = _sensorRows, SelectionMode = SelectionMode.Extended };
        _sensorList = list;
        Ui.AutomationName(list, "Sensors");
        VirtualizingPanel.SetIsVirtualizing(list, true);
        VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        var view = new GridView();
        view.Columns.Add(new GridViewColumn { Header = "Sensor", Width = 380, CellTemplate = NameCell() });
        view.Columns.Add(Column("Now", nameof(SensorRow.Now), 120, true));
        view.Columns.Add(Column("Lowest", nameof(SensorRow.Min), 110));
        view.Columns.Add(Column("Highest", nameof(SensorRow.Max), 110));
        view.Columns.Add(Column("Average", nameof(SensorRow.Avg), 110));
        list.View = view;
        list.ContextMenu = new ContextMenu();
        list.ContextMenuOpening += (_, e) =>
        {
            var rows = list.SelectedItems.OfType<SensorRow>().Where(r => !r.IsHeader).ToList();
            if (rows.Count == 0) { e.Handled = true; return; }
            list.ContextMenu = SensorMenu(rows.Select(r => r.Id).ToList());
        };
        list.MouseDoubleClick += (_, _) =>
        {
            if (list.SelectedItem is SensorRow { IsHeader: false } r) Go("graphs", r.Id);
        };

        var soon = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        soon.Tick += (_, _) => { soon.Stop(); _sensorKey = ""; if (Sensors.Ready) _update?.Invoke(Sensors.Current); };
        search.TextChanged += (_, _) => { soon.Stop(); soon.Start(); };
        _searchBox = search;

        _update = s =>
        {
            var settings = Store.Current;
            var hidden = settings.Hidden.ToHashSet();
            var words = search.Text.Trim();
            var shown = s.Sensors.Where(x => (settings.ShowAllSensors || (!x.Noise && !hidden.Contains(x.Id)))
                && (words.Length == 0 || x.Label.Contains(words, StringComparison.CurrentCultureIgnoreCase) || x.Hardware.Contains(words, StringComparison.CurrentCultureIgnoreCase)
                    || Units.ChartTitle(Units.ChartKind(x.Type)).Contains(words, StringComparison.CurrentCultureIgnoreCase))).ToList();
            var key = string.Join("|", s.Hardware.Select(h => h.Id + h.Asleep)) + "#" + string.Join("|", shown.Select(x => x.Id));
            if (key != _sensorKey)
            {
                _sensorKey = key;
                var selected = list.SelectedItems.OfType<SensorRow>().Select(r => r.Id).ToHashSet();
                _sensorRows.Clear();
                foreach (var hw in s.Hardware)
                {
                    var mine = shown.Where(x => x.HardwareId == hw.Id).ToList();
                    if (mine.Count == 0 && !(hw.Asleep && words.Length == 0)) continue;
                    _sensorRows.Add(new SensorRow { Id = "hw:" + hw.Id, IsHeader = true, Glyph = G.Of(hw.Group), Name = hw.Name + (hw.Asleep ? "  (asleep, saving power)" : "") });
                    foreach (var x in mine) _sensorRows.Add(new SensorRow { Id = x.Id });
                }
                foreach (var r in _sensorRows.Where(r => selected.Contains(r.Id))) list.SelectedItems.Add(r);
                _subtitle.Text = Text.Count(shown.Count, "sensor", "sensors");
            }
            foreach (var row in _sensorRows)
            {
                if (row.IsHeader || s.Find(row.Id) is not { } x) continue;
                row.Name = x.Label;
                row.Now = x.Value is null ? (s.Hardware.FirstOrDefault(h => h.Id == x.HardwareId)?.Asleep == true ? "asleep" : "—") : Units.Format(x, x.Value);
                row.Min = Units.Format(x, x.Min);
                row.Max = Units.Format(x, x.Max);
                row.Avg = Units.Format(x, x.Avg);
                row.NowBrush = Picks.Level(x.Type, x.Value) switch { 2 => Ui.R("Danger"), 1 => Ui.R("Warn"), _ => Ui.R("Text") };
            }
        };
        return list;
    }

    private static GridViewColumn Column(string header, string path, double width, bool strong = false)
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding(path));
        if (strong)
        {
            text.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
            text.SetBinding(TextBlock.ForegroundProperty, new Binding(nameof(SensorRow.NowBrush)));
        }
        else text.SetValue(TextBlock.ForegroundProperty, Ui.R("Muted"));
        return new GridViewColumn { Header = header, Width = width, CellTemplate = new DataTemplate { VisualTree = text } };
    }

    private static DataTemplate NameCell()
    {
        var row = new FrameworkElementFactory(typeof(StackPanel));
        row.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        row.SetBinding(FrameworkElement.MarginProperty, new Binding(nameof(SensorRow.Indent)));
        var glyph = new FrameworkElementFactory(typeof(TextBlock));
        glyph.SetBinding(TextBlock.TextProperty, new Binding(nameof(SensorRow.Glyph)));
        glyph.SetValue(TextBlock.FontFamilyProperty, Ui.Icons);
        glyph.SetValue(TextBlock.ForegroundProperty, Ui.R("Accent"));
        glyph.SetValue(TextBlock.MarginProperty, new Thickness(0, 0, 8, 0));
        glyph.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        row.AppendChild(glyph);
        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty, new Binding(nameof(SensorRow.Name)));
        name.SetBinding(TextBlock.FontWeightProperty, new Binding(nameof(SensorRow.Weight)));
        name.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        row.AppendChild(name);
        return new DataTemplate { VisualTree = row };
    }

    /// <summary>What can be done with sensors (Sensors page, right-click).</summary>
    private ContextMenu SensorMenu(List<string> ids)
    {
        var menu = new ContextMenu();
        var s = Store.Current;
        var first = ids[0];
        var one = ids.Count == 1;
        menu.Items.Add(Ui.Item("Show on the Graphs page", () =>
        {
            Store.Update(x => { foreach (var id in ids) if (!x.GraphSensors.Contains(id)) x.GraphSensors.Add(id); });
            Go("graphs", first);
        }, G.Graphs));
        var inOverlay = ids.All(s.OverlaySensors.Contains);
        menu.Items.Add(Ui.Item(inOverlay ? "Remove from the overlay" : "Add to the overlay", () =>
        {
            Store.Update(x =>
            {
                foreach (var id in ids)
                {
                    if (inOverlay) x.OverlaySensors.Remove(id);
                    else if (!x.OverlaySensors.Contains(id)) x.OverlaySensors.Add(id);
                }
            });
            if (!inOverlay && !App.Current.OverlayShowing) App.Current.SetOverlay(true);
            else App.Current.RefreshOverlay();
        }, G.Overlay));
        if (one)
        {
            menu.Items.Add(Ui.Item("Show in the tray icon", () =>
            {
                Store.Update(x => x.TraySensor = first);
                if (Sensors.Ready) App.Current.UpdateTray(Sensors.Current);
            }, G.Tray));
            menu.Items.Add(Ui.Item("Add an alert…", () => { if (Sensors.Current.Find(first) is { } sensor) EditRule(null, sensor); }, G.Alerts));
            menu.Items.Add(new Separator());
            menu.Items.Add(Ui.Item("Rename…", () =>
            {
                if (Sensors.Current.Find(first) is not { } sensor) return;
                var name = Dialog.Ask(this, "Rename sensor", $"Shown everywhere in SenseDeck instead of \"{Naming.Long(sensor)}\". Empty = its own name.", sensor.Label == sensor.Name ? "" : sensor.Label, "Rename", allowEmpty: true);
                if (name is null) return;
                Store.Update(x => { if (name.Length == 0) x.Names.Remove(first); else x.Names[first] = name; });
                App.Current.RefreshOverlay();
                if (Sensors.Ready) _update?.Invoke(Sensors.Current);
            }, G.Rename));
            menu.Items.Add(Ui.Item("Copy value", () =>
            {
                if (Sensors.Current.Find(first) is { } sensor) Clipboard.SetText($"{sensor.LongLabel}: {Units.Format(sensor, sensor.Value)}");
            }, G.Copy));
        }
        var hidden = ids.All(s.Hidden.Contains);
        menu.Items.Add(Ui.Item(hidden ? "Show again" : "Hide", () =>
        {
            Store.Update(x =>
            {
                foreach (var id in ids)
                {
                    if (hidden) x.Hidden.Remove(id);
                    else if (!x.Hidden.Contains(id)) x.Hidden.Add(id);
                }
            });
            _sensorKey = "";
            if (Sensors.Ready) _update?.Invoke(Sensors.Current);
        }, G.Hide));
        return menu;
    }
}
