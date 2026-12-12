using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LibreHardwareMonitor.Hardware;
using SenseDeck.Services;

namespace SenseDeck;

/// <summary>What one Overview tile shows.</summary>
internal sealed record TileData(string Key, string Glyph, string Title, string Subtitle, string Big, int Level,
    IReadOnlyList<(string Label, string Value)> Lines, string? Spark, double? SparkFloor, double? SparkCeiling, string? Graph);

internal sealed partial class MainWindow
{
    private sealed class Tile
    {
        public required Border Root;
        public required TextBlock Title, Subtitle, Big;
        public required Grid Lines;
        public required Spark Spark;
        public string? Graph;
    }

    private readonly Dictionary<string, Tile> _tiles = [];
    private string _tileKeys = "";

    private UIElement OverviewPage()
    {
        _tiles.Clear();
        _tileKeys = "";
        var wrap = new WrapPanel { Margin = new Thickness(-6, 0, 0, 0) };
        var page = new StackPanel();
        page.Children.Add(wrap);
        var (programsCard, updatePrograms) = ProgramsCard();
        page.Children.Add(programsCard);
        var holder = Scroll(page);
        var look = Programs.Look();
        _leavePage = () => look.Dispose();
        var waiting = Ui.Muted("Reading the sensors…", 14, new Thickness(6, 10, 0, 0));
        wrap.Children.Add(waiting);
        _subtitle.Text = "";
        var reset = Ui.Button(G.Reset, "Reset lowest / highest", Sensors.ResetStats);
        Action(reset);
        _update = s =>
        {
            var tiles = Tiles(s);
            updatePrograms();
            var keys = string.Join("|", tiles.Select(t => t.Key));
            if (keys != _tileKeys)
            {
                _tileKeys = keys;
                _tiles.Clear();
                wrap.Children.Clear();
                foreach (var t in tiles) wrap.Children.Add(MakeTile(t).Root);
            }
            var now = s.Time;
            var sparks = History.Series(tiles.Select(t => t.Spark).OfType<string>().ToList(), now.AddMinutes(-5), now);
            var fahrenheit = Store.Current.Fahrenheit;
            foreach (var t in tiles)
            {
                var tile = _tiles[t.Key];
                tile.Title.Text = t.Title;
                tile.Subtitle.Text = t.Subtitle;
                tile.Big.Text = t.Big;
                tile.Big.Foreground = t.Level switch { 2 => Ui.R("Danger"), 1 => Ui.R("Warn"), _ => Ui.R("Text") };
                tile.Graph = t.Graph;
                FillGrid(tile.Lines, t.Lines, 12.5, wrap: false);
                var type = t.Spark is null ? SensorType.Load : s.Find(t.Spark)?.Type ?? SensorType.Load;
                var values = t.Spark is not null && sparks.TryGetValue(t.Spark, out var pts) ? pts.Select(p => Units.ToChart(type, p.Avg, fahrenheit)).ToList() : [];
                tile.Spark.Set(values, t.Level switch { 2 => Ui.R("Danger"), 1 => Ui.R("Warn"), _ => Ui.R("Accent") }, t.SparkFloor, t.SparkCeiling);
            }
        };
        return holder;
    }

    private Tile MakeTile(TileData t)
    {
        var panel = new DockPanel();
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var glyph = Ui.Glyph(t.Glyph, 16, Ui.R("Accent"));
        glyph.Margin = new Thickness(0, 0, 10, 0);
        DockPanel.SetDock(glyph, Dock.Left);
        head.Children.Add(glyph);
        var title = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(title, Dock.Left);
        head.Children.Add(title);
        var subtitle = new TextBlock { FontSize = 12, Foreground = Ui.R("Muted"), Margin = new Thickness(8, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        head.Children.Add(subtitle);
        DockPanel.SetDock(head, Dock.Top);
        panel.Children.Add(head);

        var spark = new Spark { Height = 38, Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(spark, Dock.Bottom);
        panel.Children.Add(spark);

        var middle = new DockPanel();
        var big = new TextBlock { FontSize = 30, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Top, MinWidth = 92 };
        DockPanel.SetDock(big, Dock.Left);
        middle.Children.Add(big);
        var lines = LineGrid();
        lines.VerticalAlignment = VerticalAlignment.Top;
        lines.Margin = new Thickness(0, 2, 0, 0);
        middle.Children.Add(lines);
        panel.Children.Add(middle);

        var root = Ui.CardBorder(panel, new Thickness(18, 14, 18, 12));
        root.Width = 340;
        root.Height = 188;
        root.Margin = new Thickness(6, 0, 6, 12);
        root.Cursor = Cursors.Hand;
        root.ToolTip = "Show on the Graphs page";
        var tile = new Tile { Root = root, Title = title, Subtitle = subtitle, Big = big, Lines = lines, Spark = spark };
        root.MouseLeftButtonUp += (_, _) => { if (tile.Graph is not null) Go("graphs", tile.Graph); };
        root.MouseEnter += (_, _) => root.Background = Ui.R("Card");
        root.MouseLeave += (_, _) => root.Background = Ui.R("Panel");
        Ui.AutomationName(root, t.Title + " tile");
        _tiles[t.Key] = tile;
        return tile;
    }

    /// <summary>The tiles for this reading: CPU, each GPU, memory, each drive, the battery, the network.</summary>
    private static List<TileData> Tiles(Snapshot s)
    {
        var tiles = new List<TileData>();
        string F(SensorView? x) => x is null ? "" : Units.Format(x, x.Value);
        void Line(List<(string, string)> lines, string label, string value)
        {
            if (value.Length > 0) lines.Add((label, value));
        }

        if (Picks.Cpu(s) is { } cpu)
        {
            // without admin rights the CPU's temperature has no value (and its power reads 0)
            var temp = Picks.CpuTemp(s) is { Value: not null } t ? t : null;
            var load = Picks.CpuLoad(s);
            var big = temp ?? load;
            var lines = new List<(string, string)>();
            if (temp is not null) Line(lines, "Load", F(load));
            if (Picks.CpuPower(s) is { Value: > 0 } power) Line(lines, "Power", F(power));
            Line(lines, "Fastest core", Picks.CpuClock(s) is { } clock ? Units.Format(SensorType.Clock, clock, false) : "");
            if (Slowdowns.Detector.ActiveCpu is { } slow) Line(lines, "Slowing down", slow.Why);
            else if (temp?.Max is { } hot) Line(lines, "Hottest", Units.Format(temp, hot));
            tiles.Add(new TileData("cpu", G.Cpu, "CPU", Naming.ShortHardware(cpu.Name), big is null ? "—" : F(big),
                big is null ? 0 : Picks.Level(big.Type, big.Value), lines, big?.Id, big?.Type == SensorType.Load ? 0 : null, big?.Type == SensorType.Load ? 100 : null, big?.Id));
        }

        foreach (var gpu in Picks.Gpus(s))
        {
            var lines = new List<(string, string)>();
            if (gpu.Asleep)
            {
                lines.Add(("Now", "Asleep, saving power"));
                lines.Add(("", "Read again as soon as"));
                lines.Add(("", "something uses it"));
                tiles.Add(new TileData("gpu" + gpu.Id, G.Gpu, "GPU", Naming.ShortHardware(gpu.Name), "Asleep", 0, lines, Picks.GpuTemp(s, gpu)?.Id, null, null, Picks.GpuTemp(s, gpu)?.Id));
                continue;
            }
            var temp = Picks.GpuTemp(s, gpu);
            var load = Picks.GpuLoad(s, gpu);
            var big = temp ?? load;
            if (temp is not null) Line(lines, "Load", F(load));
            Line(lines, "Power", F(Picks.GpuPower(s, gpu)));
            var used = Picks.GpuMemoryUsed(s, gpu);
            var total = Picks.GpuMemoryTotal(s, gpu);
            Line(lines, "Memory", used?.Value is { } u ? Units.Format(used, u) + (total?.Value is { } t ? " of " + Units.Format(total, t) : "") : "");
            if (Slowdowns.Detector.ActiveGpu is { } slow && !Picks.Integrated(gpu)) Line(lines, "Slowing down", slow.Why);
            else Line(lines, "Clock", F(s.Sensors.FirstOrDefault(x => x.HardwareId == gpu.Id && x.Type == SensorType.Clock && x.Name == "GPU Core")));
            tiles.Add(new TileData("gpu" + gpu.Id, G.Gpu, "GPU", Naming.ShortHardware(gpu.Name), big is null ? "—" : F(big),
                big is null ? 0 : Picks.Level(big.Type, big.Value), lines, big?.Id, big?.Type == SensorType.Load ? 0 : null, big?.Type == SensorType.Load ? 100 : null, big?.Id));
        }

        if (Picks.RamLoad(s) is { } ram)
        {
            var lines = new List<(string, string)>();
            var used = Picks.RamUsed(s);
            var free = Picks.RamFree(s);
            if (used?.Value is { } u && free?.Value is { } f) Line(lines, "Used", $"{Units.Format(SensorType.Data, u, false)} of {Units.Format(SensorType.Data, u + f, false)}");
            Line(lines, "Virtual", F(s.Find("/vram/load/1")));
            Line(lines, "Temperature", F(Picks.RamTemp(s)));
            var total = used?.Value is { } a && free?.Value is { } b ? Units.Format(SensorType.Data, a + b, false) : "";
            tiles.Add(new TileData("ram", G.Memory, "Memory", total, F(ram), Picks.Level(ram.Type, ram.Value), lines, ram.Id, 0, 100, ram.Id));
        }

        foreach (var drive in s.Hardware.Where(h => h.Group == Group.Drive))
        {
            var temp = Picks.DriveTemp(s, drive);
            var activity = Picks.DriveActivity(s, drive);
            var big = temp ?? activity;
            var lines = new List<(string, string)>();
            if (temp is not null) Line(lines, "Activity", F(activity));
            var read = Picks.DriveRead(s, drive);
            var write = Picks.DriveWrite(s, drive);
            if (read?.Value is not null || write?.Value is not null) Line(lines, "Read / write", $"{F(read)} / {F(write)}");
            Line(lines, "Space used", F(Picks.DriveUsed(s, drive)));
            Line(lines, "Life left", F(Picks.DriveLife(s, drive)));
            tiles.Add(new TileData("drive" + drive.Id, G.Drive, "Drive", drive.Name, big is null ? "—" : F(big),
                big is null ? 0 : Picks.Level(big.Type, big.Value), lines, big?.Id, null, null, big?.Id));
        }

        foreach (var bat in s.Hardware.Where(h => h.Group == Group.Battery))
        {
            var charge = Picks.BatteryCharge(s, bat);
            var rate = Picks.BatteryRate(s, bat);
            var lines = new List<(string, string)>();
            Line(lines, "Now", rate?.Value is { } r ? r > 0.05 ? $"Charging at {r:0.0} W" : r < -0.05 ? $"Using {-r:0.0} W" : "Plugged in" : "");
            var designed = Picks.Battery(s, bat, "Designed Capacity");
            var full = Picks.Battery(s, bat, "Fully-Charged Capacity");
            if (designed is > 0 && full is > 0) Line(lines, "Health", $"holds {Math.Min(100, full.Value / designed.Value * 100):0} % of new");
            Line(lines, "Voltage", F(s.Sensors.FirstOrDefault(x => x.HardwareId == bat.Id && x.Type == SensorType.Voltage)));
            tiles.Add(new TileData("battery" + bat.Id, G.Battery, "Battery", bat.Name, charge is null ? "—" : F(charge), 0, lines, charge?.Id, 0, 100, charge?.Id));
        }

        var adapters = s.Hardware.Where(h => h.Group == Group.Network).ToList();
        if (adapters.Count > 0)
        {
            var (down, up) = Picks.Network(s);
            var lines = new List<(string, string)> { ("Upload", Units.Format(SensorType.Throughput, up, false)) };
            var downSensor = s.Sensors.FirstOrDefault(x => x.Group == Group.Network && x.Name == "Download Speed");
            tiles.Add(new TileData("net", G.Network, "Network", string.Join(", ", adapters.Select(a => a.Name)),
                Units.Format(SensorType.Throughput, down, false), 0, lines, adapters.Count == 1 ? downSensor?.Id : null, 0, null, downSensor?.Id));
        }
        return tiles;
    }
}
