using LibreHardwareMonitor.Hardware;

namespace SenseDeck.Services;

/// <summary>A time the CPU or GPU held itself back.</summary>
internal sealed class Slowdown
{
    public string Part { get; set; } = "CPU";
    /// <summary>"hot" (at its temperature limit), "power" (held under full speed by a power limit), "battery" (the same, on battery).</summary>
    public string Reason { get; set; } = "hot";
    public DateTime Start { get; set; }
    public DateTime End { get; set; }
    public float PeakTemp { get; set; }
    /// <summary>MHz; 0 = not known.</summary>
    public float LowClock { get; set; }

    public TimeSpan Length => End - Start;

    public string Why => Reason switch
    {
        "hot" => "too hot",
        "battery" => "power limit on battery",
        _ => "power limit"
    };
}

/// <summary>What the detector looks at, from one reading.</summary>
internal readonly record struct SlowInputs(
    float? CpuTemp, float CpuTjMax, float? CpuLoad, float? CpuClock, double? PerfLimit, bool OnBattery,
    float? GpuTemp, float GpuLimit, float? GpuLoad, float? GpuClock);

/// <summary>
/// Throttling, worked out from the readings (LibreHardwareMonitor doesn't report it): the CPU's hottest core within 3 °C of its
/// TjMax while busy = too hot; Windows' "% Performance Limit" under 95 % while busy = held back by a power limit; the GPU at its
/// temperature target (87 °C for NVIDIA laptop chips) while busy = too hot. Starts after 3 s, ends after 5 s without.
/// </summary>
internal sealed class SlowdownDetector
{
    private static readonly TimeSpan StartAfter = TimeSpan.FromSeconds(3), EndAfter = TimeSpan.FromSeconds(5);

    private sealed class Part
    {
        public DateTime? Since, ClearSince;
        public Slowdown? Active;
    }

    private readonly Part _cpu = new(), _gpu = new();

    public Slowdown? ActiveCpu => _cpu.Active;
    public Slowdown? ActiveGpu => _gpu.Active;

    /// <summary>Feeds one reading; returns the slowdowns that just ended (pure, tested).</summary>
    public List<Slowdown> Step(DateTime t, SlowInputs x, out List<Slowdown> started)
    {
        started = [];
        var ended = new List<Slowdown>();
        var cpuBusy = x.CpuLoad is >= 15;
        string? cpuReason = null;
        if (x.CpuTemp is { } ct && ct >= x.CpuTjMax - 3 && cpuBusy) cpuReason = "hot";
        else if (x.PerfLimit is < 95 && x.CpuLoad is >= 40) cpuReason = x.OnBattery ? "battery" : "power";
        Track(_cpu, "CPU", t, cpuReason, x.CpuTemp, x.CpuClock, started, ended);

        string? gpuReason = x.GpuTemp is { } gt && gt >= x.GpuLimit && x.GpuLoad is >= 30 ? "hot" : null;
        Track(_gpu, "GPU", t, gpuReason, x.GpuTemp, x.GpuClock, started, ended);
        return ended;
    }

    private static void Track(Part p, string name, DateTime t, string? reason, float? temp, float? clock, List<Slowdown> started, List<Slowdown> ended)
    {
        if (reason is not null)
        {
            p.ClearSince = null;
            p.Since ??= t;
            if (p.Active is null && t - p.Since >= StartAfter)
            {
                p.Active = new Slowdown { Part = name, Reason = reason, Start = p.Since.Value, End = t, PeakTemp = temp ?? 0, LowClock = clock ?? 0 };
                started.Add(p.Active);
            }
            if (p.Active is { } a)
            {
                a.End = t;
                if (temp > a.PeakTemp) a.PeakTemp = temp.Value;
                if (clock is > 0 && (a.LowClock == 0 || clock < a.LowClock)) a.LowClock = clock.Value;
                if (reason == "hot") a.Reason = "hot";   // heat is the reason that matters most
            }
        }
        else
        {
            p.Since = null;
            if (p.Active is null) return;
            p.ClearSince ??= t;
            if (t - p.ClearSince >= EndAfter)
            {
                ended.Add(p.Active);
                p.Active = null;
                p.ClearSince = null;
            }
        }
    }

    /// <summary>The inputs from a reading (and Windows' performance limit).</summary>
    public static SlowInputs Inputs(Snapshot s, double? perfLimit, bool onBattery)
    {
        var cpu = Picks.Cpu(s);
        float? cpuTemp = null;
        var tj = 100f;
        if (cpu is not null)
        {
            var temps = s.Sensors.Where(x => x.HardwareId == cpu.Id && x.Type == SensorType.Temperature && x.Value is not null).ToList();
            // TjMax = a core's temperature + its distance to TjMax
            foreach (var d in temps.Where(x => x.Name.EndsWith(" Distance to TjMax", StringComparison.Ordinal)))
                if (temps.FirstOrDefault(x => x.Name == d.Name[..^" Distance to TjMax".Length]) is { Value: { } core })
                {
                    tj = core + d.Value!.Value;
                    break;
                }
            cpuTemp = temps.FirstOrDefault(x => x.Name == "Core Max")?.Value
                      ?? temps.Where(x => x.Name.StartsWith("CPU Core #", StringComparison.Ordinal) && !x.Noise).Max(x => x.Value)
                      ?? Picks.CpuTemp(s)?.Value;
        }
        var gpu = Picks.AwakeDedicatedGpu(s);
        return new SlowInputs(cpuTemp, tj, Picks.CpuLoad(s)?.Value, Picks.CpuClock(s), perfLimit, onBattery,
            gpu is null ? null : Picks.GpuTemp(s, gpu)?.Value, 87,
            gpu is null ? null : Picks.GpuLoad(s, gpu)?.Value,
            gpu is null ? null : Picks.GpuClock(s, gpu));
    }
}

/// <summary>The slowdowns seen (slowdowns.json, the last 90 days) and the detector SenseDeck runs.</summary>
internal static class Slowdowns
{
    private static readonly JsonFile<List<Slowdown>> File = new("slowdowns.json");
    public static readonly SlowdownDetector Detector = new();
    /// <summary>Windows' "% Performance Limit" (100 = not held back); read on the UI thread only.</summary>
    private static readonly Pdh Limit = new(@"\Processor Information(_Total)\% Performance Limit");

    public static event Action? Changed;

    /// <summary>One reading (UI thread): what started (for the cards) and ended (saved).</summary>
    public static List<Slowdown> Step(Snapshot s, bool onBattery)
    {
        var ended = Detector.Step(s.Time, SlowdownDetector.Inputs(s, Limit.Read(), onBattery), out var started);
        if (ended.Count > 0)
        {
            File.Change(list =>
            {
                list.AddRange(ended);
                var cut = DateTime.Now.AddDays(-90);
                list.RemoveAll(x => x.End < cut);
            });
            Changed?.Invoke();
        }
        if (started.Count > 0) Changed?.Invoke();
        return started;
    }

    /// <summary>Saved slowdowns plus the ones going on now, newest first.</summary>
    public static List<Slowdown> All()
    {
        var list = File.Use(l => l.ToList());
        if (Detector.ActiveCpu is { } c) list.Add(c);
        if (Detector.ActiveGpu is { } g) list.Add(g);
        return list.OrderByDescending(x => x.Start).ToList();
    }

    /// <summary>The slowdowns (saved and going on) that overlap a span of time.</summary>
    public static List<Slowdown> Between(DateTime from, DateTime to)
    {
        bool In(Slowdown x) => x.End >= from && x.Start <= to;
        var list = File.Use(l => l.Where(In).ToList());
        foreach (var a in new[] { Detector.ActiveCpu, Detector.ActiveGpu })
            if (a is not null && In(a)) list.Add(a);
        return list;
    }
}
