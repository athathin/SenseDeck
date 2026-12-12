using System.Globalization;
using LibreHardwareMonitor.Hardware;

namespace SenseDeck.Services;

/// <summary>What a piece of hardware is, for grouping, ordering and icons.</summary>
public enum Group { Cpu, Gpu, Memory, Drive, Battery, Network, Board, Other }

/// <summary>One piece of hardware as last read. <see cref="Asleep"/> = a laptop's graphics card left sleeping (not read).</summary>
internal sealed record HardwareView(string Id, string Name, Group Group, bool Asleep);

/// <summary>
/// One sensor as last read, with its lowest, highest and average since SenseDeck started (or the last reset).
/// <see cref="Noise"/> = hidden unless "show all sensors" (limits, distances to TjMax, timings, …); <see cref="Main"/> = kept in the
/// long-term history and the default log (not every core's clock and load).
/// </summary>
internal sealed record SensorView(
    string Id, string HardwareId, string Hardware, Group Group, string Name, SensorType Type,
    float? Value, float? Min, float? Max, float? Avg, bool Noise, bool Main)
{
    /// <summary>The user's name for it, else its own.</summary>
    public string Label => Store.Current.Names.TryGetValue(Id, out var n) && n.Length > 0 ? n : Name;

    /// <summary>"CPU Package" / "GPU Core" stay, others get their hardware's short name in front ("Micron 2450 · Temperature").</summary>
    public string LongLabel => Store.Current.Names.TryGetValue(Id, out var n) && n.Length > 0 ? n : Naming.Long(this);
}

/// <summary>A snapshot of all hardware and sensors, made once per reading.</summary>
internal sealed record Snapshot(DateTime Time, IReadOnlyList<HardwareView> Hardware, IReadOnlyList<SensorView> Sensors)
{
    public static readonly Snapshot Empty = new(DateTime.MinValue, [], []);

    private Dictionary<string, SensorView>? _byId;

    public SensorView? Find(string? id)
    {
        if (id is null) return null;
        _byId ??= Sensors.GroupBy(s => s.Id).ToDictionary(g => g.Key, g => g.First());
        return _byId.GetValueOrDefault(id);
    }
}

/// <summary>Short names for sensors outside the window (overlay, tray, alerts, logs).</summary>
internal static class Naming
{
    public static string Short(Group g) => g switch
    {
        Group.Cpu => "CPU",
        Group.Gpu => "GPU",
        Group.Memory => "RAM",
        Group.Drive => "Drive",
        Group.Battery => "Battery",
        Group.Network => "Network",
        Group.Board => "Board",
        _ => ""
    };

    /// <summary>The sensor's name, with its hardware in front when the name alone wouldn't say whose it is.</summary>
    public static string Long(SensorView s)
    {
        var first = s.Name.Split(' ', 2)[0];
        if (first is "CPU" or "GPU" && s.Group is Group.Cpu or Group.Gpu) return s.Name;
        if (s.Group == Group.Memory && s.Name.StartsWith("Memory", StringComparison.Ordinal))
            return (s.HardwareId == "/vram" ? "Virtual " : "RAM ") + s.Name[6..].TrimStart() switch { "" => "load", var rest => rest.ToLowerInvariant() };
        if (s.Group == Group.Memory && s.Name.StartsWith("DIMM", StringComparison.Ordinal)) return "RAM " + s.Name;
        if (s.Group == Group.Battery) return "Battery · " + s.Name;
        return ShortHardware(s.Hardware) + " · " + s.Name;
    }

    /// <summary>"12th Gen Intel Core i7-12700H" â†’ "i7-12700H", "NVIDIA GeForce RTX 3060 Laptop GPU" â†’ "RTX 3060 Laptop GPU".</summary>
    public static string ShortHardware(string name)
    {
        foreach (var cut in new[] { "NVIDIA GeForce ", "AMD Radeon ", "Intel(R) ", "12th Gen Intel Core ", "13th Gen Intel Core ", "14th Gen Intel Core ", "Intel Core ", "AMD Ryzen " })
            if (name.StartsWith(cut, StringComparison.OrdinalIgnoreCase)) return (cut.StartsWith("AMD Ryzen", StringComparison.Ordinal) ? "Ryzen " : "") + name[cut.Length..];
        return name;
    }
}

/// <summary>Values in words: units, °C/°F, sizes and speeds.</summary>
internal static class Units
{
    private static CultureInfo C => CultureInfo.CurrentCulture;

    /// <summary>The unit after a converted value ("°C", "%", "W", …).</summary>
    public static string Unit(SensorType t, bool fahrenheit) => t switch
    {
        SensorType.Temperature => fahrenheit ? "°F" : "°C",
        SensorType.Load or SensorType.Level or SensorType.Control or SensorType.Humidity => "%",
        SensorType.Power => "W",
        SensorType.Voltage => "V",
        SensorType.Current => "A",
        SensorType.Clock => "MHz",
        SensorType.Frequency => "Hz",
        SensorType.Fan => "RPM",
        SensorType.Flow => "L/h",
        SensorType.Data => "GB",
        SensorType.SmallData => "MB",
        SensorType.Throughput => "B/s",
        SensorType.Energy => "mWh",
        SensorType.Noise => "dBA",
        SensorType.Timing => "ns",
        SensorType.TimeSpan => "s",
        SensorType.Conductivity => "µS/cm",
        _ => ""
    };

    /// <summary>A temperature in the shown unit (others unchanged).</summary>
    public static double Shown(SensorType t, double v, bool fahrenheit) => t == SensorType.Temperature && fahrenheit ? v * 9 / 5 + 32 : v;

    /// <summary>Back from the shown unit to the sensor's own (°F â†’ °C).</summary>
    public static double Own(SensorType t, double v, bool fahrenheit) => t == SensorType.Temperature && fahrenheit ? (v - 32) * 5 / 9 : v;

    public static string Format(SensorView s, float? v) => Format(s.Type, v, Store.Current.Fahrenheit, s.Name);

    /// <summary>"59 °C", "22 %", "4.08 GHz", "12.0 GB", "3.1 MB/s", "2,249 h"; "" when there's no value.</summary>
    public static string Format(SensorType t, float? value, bool fahrenheit, string name = "")
    {
        if (value is not { } raw || float.IsNaN(raw) || float.IsInfinity(raw)) return "";
        double v = raw;
        switch (t)
        {
            case SensorType.Temperature:
                return Shown(t, v, fahrenheit).ToString(Math.Abs(v) < 10 && v != Math.Floor(v) ? "0.#" : "0", C) + (fahrenheit ? " °F" : " °C");
            case SensorType.Load or SensorType.Level or SensorType.Control or SensorType.Humidity:
                return v.ToString(v is > 0 and < 10 ? "0.#" : "0", C) + " %";
            case SensorType.Power:
                return v.ToString(v < 10 ? "0.00" : v < 100 ? "0.0" : "0", C) + " W";
            case SensorType.Voltage:
                return v.ToString("0.000", C) + " V";
            case SensorType.Current:
                return v.ToString("0.00", C) + " A";
            case SensorType.Clock:
                return v >= 1000 ? (v / 1000).ToString("0.00", C) + " GHz" : v.ToString("0", C) + " MHz";
            case SensorType.Frequency:
                return v.ToString("0.#", C) + " Hz";
            case SensorType.Fan:
                return v.ToString("N0", C) + " RPM";
            case SensorType.Flow:
                return v.ToString("0.#", C) + " L/h";
            case SensorType.Data:
                return Bytes(v * 1024 * 1024 * 1024);
            case SensorType.SmallData:
                return Bytes(v * 1024 * 1024);
            case SensorType.Throughput:
                return Bytes(v) + "/s";
            case SensorType.Energy:
                return v >= 10000 ? (v / 1000).ToString("0.0", C) + " Wh" : v.ToString("N0", C) + " mWh";
            case SensorType.Noise:
                return v.ToString("0", C) + " dBA";
            case SensorType.Timing:
                return v.ToString("0.###", C) + " ns";
            case SensorType.TimeSpan:
                return TimeSpan.FromSeconds(v) is var span && span.TotalHours >= 1 ? $"{(int)span.TotalHours} h {span.Minutes} min" : $"{span.Minutes} min {span.Seconds} s";
            case SensorType.Factor:
                return v.ToString(v == Math.Floor(v) ? "N0" : "0.###", C) + (name.Contains("Hours", StringComparison.OrdinalIgnoreCase) ? " h" : "");
            default:
                return v.ToString("0.##", C);
        }
    }

    /// <summary>"512 bytes", "14.2 KB", "3.4 MB", "1.25 GB", "21.8 TB".</summary>
    public static string Bytes(double bytes)
    {
        if (bytes < 1024) return bytes.ToString("0", C) + " B";
        string[] units = ["KB", "MB", "GB", "TB", "PB"];
        var v = bytes;
        var i = -1;
        do { v /= 1024; i++; } while (v >= 1024 && i < units.Length - 1);
        return v.ToString(v >= 100 ? "0" : v >= 10 ? "0.#" : "0.##", C) + " " + units[i];
    }

    /// <summary>How the graphs group sensors: one chart per kind of unit.</summary>
    public static string ChartKind(SensorType t) => t switch
    {
        SensorType.Load or SensorType.Level or SensorType.Control or SensorType.Humidity => "Percent",
        SensorType.Data or SensorType.SmallData => "Data",
        _ => t.ToString()
    };

    public static string ChartTitle(string kind) => kind switch
    {
        "Percent" => "Load and levels",
        "Temperature" => "Temperatures",
        "Power" => "Power",
        "Clock" => "Clocks",
        "Throughput" => "Speeds",
        "Data" => "Amounts",
        "Voltage" => "Voltages",
        "Fan" => "Fans",
        _ => kind
    };

    /// <summary>For a chart of SmallData and Data together: everything in GB.</summary>
    public static float ToChart(SensorType t, float v, bool fahrenheit) => t switch
    {
        SensorType.SmallData => v / 1024,
        SensorType.Temperature when fahrenheit => v * 9 / 5 + 32,
        _ => v
    };

    /// <summary>A chart axis value in words (the chart's kind decides the unit).</summary>
    public static string Axis(string kind, double v, bool fahrenheit) => kind switch
    {
        "Percent" => v.ToString("0.#", C) + " %",
        "Temperature" => v.ToString("0.#", C) + (fahrenheit ? " °F" : " °C"),
        "Power" => v.ToString(v < 10 ? "0.#" : "0", C) + " W",
        "Clock" => v >= 1000 ? (v / 1000).ToString("0.#", C) + " GHz" : v.ToString("0", C) + " MHz",
        "Throughput" => Bytes(v) + "/s",
        "Data" => Bytes(v * 1024 * 1024 * 1024),
        "Voltage" => v.ToString("0.00", C) + " V",
        "Fan" => v.ToString("N0", C) + " RPM",
        _ => v.ToString("0.##", C)
    };
}

/// <summary>Counts in words.</summary>
internal static class Text
{
    /// <summary>"1 sensor", "12 sensors".</summary>
    public static string Count(int n, string one, string many) => n == 1 ? "1 " + one : $"{n:N0} {many}";
}
