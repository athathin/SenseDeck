using LibreHardwareMonitor.Hardware;

namespace SenseDeck.Services;

/// <summary>The few sensors that say the most about each piece of hardware (Overview tiles, tray, defaults).</summary>
internal static class Picks
{
    private static SensorView? Of(Snapshot s, string hardwareId, SensorType type, params string[] names)
    {
        foreach (var n in names)
            if (s.Sensors.FirstOrDefault(x => x.HardwareId == hardwareId && x.Type == type && x.Name == n) is { } hit) return hit;
        return null;
    }

    public static HardwareView? Cpu(Snapshot s) => s.Hardware.FirstOrDefault(h => h.Group == Group.Cpu);

    /// <summary>The CPU's temperature: Intel's package, AMD's Tctl/Tdie, else the hottest core.</summary>
    public static SensorView? CpuTemp(Snapshot s) => Cpu(s) is { } c
        ? Of(s, c.Id, SensorType.Temperature, "CPU Package", "Core (Tctl/Tdie)", "Core (Tctl)", "Core Max", "Core Average", "CPU Cores")
        : null;

    public static SensorView? CpuLoad(Snapshot s) => Cpu(s) is { } c ? Of(s, c.Id, SensorType.Load, "CPU Total") : null;

    public static SensorView? CpuPower(Snapshot s) => Cpu(s) is { } c ? Of(s, c.Id, SensorType.Power, "CPU Package", "Package") : null;

    /// <summary>The fastest core's clock right now.</summary>
    public static float? CpuClock(Snapshot s) => Cpu(s) is { } c
        ? s.Sensors.Where(x => x.HardwareId == c.Id && x.Type == SensorType.Clock && x.Name != "Bus Speed" && x.Value is > 0).Select(x => x.Value).Max()
        : null;

    /// <summary>The graphics cards, the dedicated ones first.</summary>
    public static IEnumerable<HardwareView> Gpus(Snapshot s) =>
        s.Hardware.Where(h => h.Group == Group.Gpu).OrderBy(h => Integrated(h) ? 1 : 0);

    public static bool Integrated(HardwareView g) => g.Id.StartsWith("/gpu-intel", StringComparison.Ordinal);

    /// <summary>The NVIDIA or AMD card (a laptop's dedicated one), else null.</summary>
    public static HardwareView? DedicatedGpu(Snapshot s) => Gpus(s).FirstOrDefault(g => !Integrated(g));

    public static HardwareView? AwakeDedicatedGpu(Snapshot s) => DedicatedGpu(s) is { Asleep: false } g ? g : null;

    public static float? GpuClock(Snapshot s, HardwareView g) =>
        s.Sensors.FirstOrDefault(x => x.HardwareId == g.Id && x.Type == SensorType.Clock && x.Name == "GPU Core")?.Value;

    public static SensorView? GpuTemp(Snapshot s, HardwareView g) => Of(s, g.Id, SensorType.Temperature, "GPU Core", "GPU Hot Spot");

    public static SensorView? GpuLoad(Snapshot s, HardwareView g) => Of(s, g.Id, SensorType.Load, "GPU Core", "D3D 3D", "GPU");

    public static SensorView? GpuPower(Snapshot s, HardwareView g) => Of(s, g.Id, SensorType.Power, "GPU Package", "GPU Power", "GPU Core");

    public static SensorView? GpuMemoryUsed(Snapshot s, HardwareView g) => Of(s, g.Id, SensorType.SmallData, "GPU Memory Used", "D3D Dedicated Memory Used");

    public static SensorView? GpuMemoryTotal(Snapshot s, HardwareView g) => Of(s, g.Id, SensorType.SmallData, "GPU Memory Total");

    public static SensorView? RamLoad(Snapshot s) => s.Find("/ram/load/0");
    public static SensorView? RamUsed(Snapshot s) => s.Find("/ram/data/0");
    public static SensorView? RamFree(Snapshot s) => s.Find("/ram/data/1");

    /// <summary>The RAM sticks' hottest temperature.</summary>
    public static SensorView? RamTemp(Snapshot s) => s.Sensors
        .Where(x => x.Group == Group.Memory && x.Type == SensorType.Temperature && !x.Noise && x.Value is not null)
        .MaxBy(x => x.Value);

    public static SensorView? DriveTemp(Snapshot s, HardwareView d) =>
        s.Sensors.FirstOrDefault(x => x.HardwareId == d.Id && x.Type == SensorType.Temperature && !x.Noise);

    public static SensorView? DriveActivity(Snapshot s, HardwareView d) => Of(s, d.Id, SensorType.Load, "Total Activity");
    public static SensorView? DriveUsed(Snapshot s, HardwareView d) => Of(s, d.Id, SensorType.Load, "Used Space");
    public static SensorView? DriveRead(Snapshot s, HardwareView d) => Of(s, d.Id, SensorType.Throughput, "Read Rate");
    public static SensorView? DriveWrite(Snapshot s, HardwareView d) => Of(s, d.Id, SensorType.Throughput, "Write Rate");
    public static SensorView? DriveLife(Snapshot s, HardwareView d) => Of(s, d.Id, SensorType.Level, "Life");

    /// <summary>A battery sensor by name ("Designed Capacity", "Fully-Charged Capacity", "Remaining Capacity", "Voltage").</summary>
    public static float? Battery(Snapshot s, HardwareView b, string name) => s.Sensors.FirstOrDefault(x => x.HardwareId == b.Id && x.Name == name)?.Value;

    public static SensorView? BatteryCharge(Snapshot s, HardwareView b) => Of(s, b.Id, SensorType.Level, "Charge Level");
    public static SensorView? BatteryRate(Snapshot s, HardwareView b) => Of(s, b.Id, SensorType.Power, "Charge/Discharge Rate");
    public static SensorView? BatteryWear(Snapshot s, HardwareView b) => Of(s, b.Id, SensorType.Level, "Degradation Level");

    /// <summary>Download and upload speed over all connected adapters (bytes a second).</summary>
    public static (float Down, float Up) Network(Snapshot s) =>
        (s.Sensors.Where(x => x.Group == Group.Network && x.Name == "Download Speed").Sum(x => x.Value ?? 0),
         s.Sensors.Where(x => x.Group == Group.Network && x.Name == "Upload Speed").Sum(x => x.Value ?? 0));

    /// <summary>What the overlay shows at first: CPU temperature and load, the main GPU's, RAM load.</summary>
    public static List<string> DefaultOverlay(Snapshot s)
    {
        var ids = new List<string?> { CpuTemp(s)?.Id, CpuLoad(s)?.Id };
        if (Gpus(s).FirstOrDefault() is { } g) { ids.Add(GpuTemp(s, g)?.Id); ids.Add(GpuLoad(s, g)?.Id); }
        ids.Add(RamLoad(s)?.Id);
        return ids.OfType<string>().ToList();
    }

    /// <summary>What the graphs show at first: CPU and main GPU temperature and load.</summary>
    public static List<string> DefaultGraph(Snapshot s)
    {
        var ids = new List<string?> { CpuTemp(s)?.Id, CpuLoad(s)?.Id, CpuPower(s)?.Id };
        if (Gpus(s).FirstOrDefault() is { } g) { ids.Add(GpuTemp(s, g)?.Id); ids.Add(GpuLoad(s, g)?.Id); ids.Add(GpuPower(s, g)?.Id); }
        return ids.OfType<string>().ToList();
    }

    /// <summary>How worrying a value is: 0 fine, 1 warm / busy, 2 hot / full.</summary>
    public static int Level(SensorType t, float? v) => (t, v) switch
    {
        (_, null) => 0,
        (SensorType.Temperature, >= 90) => 2,
        (SensorType.Temperature, >= 80) => 1,
        (SensorType.Load, >= 95) => 2,
        (SensorType.Load, >= 85) => 1,
        _ => 0
    };
}
