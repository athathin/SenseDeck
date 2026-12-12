using System.Numerics;
using LibreHardwareMonitor.Hardware;

namespace SenseDeck.Services;

/// <summary>What one stress test found.</summary>
internal sealed class StressResult
{
    public DateTime Start { get; set; }
    public DateTime End { get; set; }
    public bool Cpu { get; set; }
    public bool Gpu { get; set; }
    public string GpuName { get; set; } = "";
    public int Minutes { get; set; }
    /// <summary>"done", "stopped" (by the user), "safety" (stopped: too hot or battery low).</summary>
    public string Outcome { get; set; } = "done";
    public string? Note { get; set; }

    public float? IdleCpuTemp { get; set; }
    public float? PeakCpuTemp { get; set; }
    public float? PeakGpuTemp { get; set; }
    /// <summary>The CPU's fastest-core clock (MHz) in the first 20 s and in the last minute.</summary>
    public float? CpuClockStart { get; set; }
    public float? CpuClockEnd { get; set; }
    public float? GpuClockStart { get; set; }
    public float? GpuClockEnd { get; set; }
    public float? PeakCpuPower { get; set; }
    public float? PeakGpuPower { get; set; }
    public float? AvgCpuPowerEnd { get; set; }
    public int Slowdowns { get; set; }
    /// <summary>Seconds until the CPU was back within 5 °C of its idle temperature (null = not within 5 minutes).</summary>
    public double? CoolSeconds { get; set; }
    /// <summary>How long the cool-down was watched (seconds).</summary>
    public double CoolWatched { get; set; }

    /// <summary>How far the clock fell from the start to the end, in percent (positive = dropped).</summary>
    public static float? Drop(float? start, float? end) => start is > 0 && end is { } e ? (start.Value - e) / start.Value * 100 : null;
}

/// <summary>
/// The stress test: all CPU threads busy with vector math (lowest priority, so the PC stays usable) and/or the graphics card busy
/// with a compute shader (<see cref="GpuLoad"/>), for some minutes; then it watches the cool-down for up to 5 minutes. Stops by
/// itself when the CPU or GPU passes 100 °C for 5 s, or the battery falls under 15 %.
/// </summary>
internal static class Stress
{
    public enum Phase { Idle, Running, Cooling }

    private static readonly JsonFile<List<StressResult>> File = new("stress.json");
    private static readonly List<Thread> Workers = [];
    private static volatile bool _stopWorkers;
    private static GpuLoad? _gpu;
    private static IDisposable? _look;
    private static readonly List<(DateTime T, float? CpuClock, float? GpuClock, float? CpuPower)> Samples = [];
    private static DateTime _hotSince;

    public static Phase Now { get; private set; }
    public static StressResult? Run { get; private set; }
    public static DateTime CoolStart { get; private set; }
    public static event Action? Changed;

    public static string? GpuError => _gpu?.Error;

    public static void Start(bool cpu, bool gpu, int minutes, Snapshot s)
    {
        if (Now != Phase.Idle || (!cpu && !gpu)) return;
        Run = new StressResult
        {
            Start = DateTime.Now, Cpu = cpu, Gpu = gpu, Minutes = minutes,
            IdleCpuTemp = IdleTemp(s)
        };
        Samples.Clear();
        _hotSince = default;
        CoolStart = default;
        _look = Sensors.Look();
        if (cpu) StartCpu();
        if (gpu)
        {
            _gpu = new GpuLoad();
            _gpu.Start();
            Run.GpuName = _gpu.Adapter ?? "";
            if (_gpu.Error is { } error) Run.Note = "The graphics card couldn't be loaded: " + error;
        }
        Now = Phase.Running;
        Changed?.Invoke();
    }

    /// <summary>The CPU's temperature at rest: the average of the last minute before the test.</summary>
    private static float? IdleTemp(Snapshot s)
    {
        if (Picks.CpuTemp(s) is not { } t) return null;
        var points = History.Series([t.Id], s.Time.AddMinutes(-1), s.Time).GetValueOrDefault(t.Id);
        return points is { Count: > 0 } ? (float)points.Average(p => p.Avg) : t.Value;
    }

    private static void StartCpu()
    {
        _stopWorkers = false;
        for (var i = 0; i < Environment.ProcessorCount; i++)
        {
            var seed = i;
            var t = new Thread(() => Burn(seed)) { IsBackground = true, Priority = ThreadPriority.Lowest, Name = "SenseDeck CPU stress" };
            Workers.Add(t);
            t.Start();
        }
    }

    /// <summary>Vector multiply-adds, as wide as the CPU does them (AVX2: 8 floats at a time), until told to stop.</summary>
    private static void Burn(int seed)
    {
        var a = new Vector<float>(1.0001f + seed * 1e-6f);
        var b = new Vector<float>(0.9999f);
        var c = new Vector<float>(0.5f);
        var x0 = new Vector<float>(seed);
        Vector<float> x1 = x0 + c, x2 = x0 + b, x3 = x0 + a, x4 = x0 - c, x5 = x0 - b, x6 = x0 * c, x7 = x0 * b;
        while (!_stopWorkers)
        {
            for (var i = 0; i < 1_000_000; i++)
            {
                x0 = x0 * a + c; x1 = x1 * b + c; x2 = x2 * a - c; x3 = x3 * b - c;
                x4 = x4 * a + b; x5 = x5 * b + a; x6 = x6 * a - b; x7 = x7 * b - a;
            }
            // keep the numbers finite so the work stays the same
            x0 = Vector.Min(Vector.Max(x0, -c), c); x1 = Vector.Min(Vector.Max(x1, -c), c); x2 = Vector.Min(Vector.Max(x2, -c), c); x3 = Vector.Min(Vector.Max(x3, -c), c);
            x4 = Vector.Min(Vector.Max(x4, -c), c); x5 = Vector.Min(Vector.Max(x5, -c), c); x6 = Vector.Min(Vector.Max(x6, -c), c); x7 = Vector.Min(Vector.Max(x7, -c), c);
        }
        GC.KeepAlive(x0 + x1 + x2 + x3 + x4 + x5 + x6 + x7);
    }

    private static void StopLoad()
    {
        _stopWorkers = true;
        foreach (var t in Workers) t.Join(2000);
        Workers.Clear();
        _gpu?.Dispose();
    }

    /// <summary>The user stops it (or SenseDeck exits).</summary>
    public static void Stop()
    {
        if (Now == Phase.Running) EndLoad("stopped");
        else if (Now == Phase.Cooling) Finish();
    }

    /// <summary>A reading (UI thread): the test's numbers, its end, the cool-down.</summary>
    public static void Step(Snapshot s)
    {
        if (Run is not { } r || Now == Phase.Idle) return;
        var cpuTemp = Picks.CpuTemp(s)?.Value;
        var gpu = Picks.AwakeDedicatedGpu(s);
        var gpuTemp = gpu is null ? null : Picks.GpuTemp(s, gpu)?.Value;
        if (Now == Phase.Running)
        {
            if (cpuTemp > (r.PeakCpuTemp ?? float.MinValue)) r.PeakCpuTemp = cpuTemp;
            if (gpuTemp > (r.PeakGpuTemp ?? float.MinValue)) r.PeakGpuTemp = gpuTemp;
            var cpuPower = Picks.CpuPower(s)?.Value is > 0 and var cp ? cp : (float?)null;
            var gpuPower = gpu is null ? null : Picks.GpuPower(s, gpu)?.Value;
            if (cpuPower > (r.PeakCpuPower ?? float.MinValue)) r.PeakCpuPower = cpuPower;
            if (gpuPower > (r.PeakGpuPower ?? float.MinValue)) r.PeakGpuPower = gpuPower;
            var gpuClock = gpu is null ? null : Picks.GpuClock(s, gpu);
            Samples.Add((s.Time, Picks.CpuClock(s), gpuClock, cpuPower));

            // safety: too hot for 5 s, or the battery nearly empty
            if (cpuTemp >= 100 || gpuTemp >= 100)
            {
                if (_hotSince == default) _hotSince = s.Time;
                if (s.Time - _hotSince > TimeSpan.FromSeconds(5)) { r.Note = "Stopped early: it passed 100 °C."; EndLoad("safety"); return; }
            }
            else _hotSince = default;
            if (BatteryLog.Discharging && s.Hardware.FirstOrDefault(h => h.Group == Group.Battery) is { } bat && Picks.BatteryCharge(s, bat)?.Value < 15)
            {
                r.Note = "Stopped early: the battery fell under 15 %.";
                EndLoad("safety");
                return;
            }
            if (DateTime.Now - r.Start >= TimeSpan.FromMinutes(r.Minutes)) EndLoad("done");
        }
        else if (Now == Phase.Cooling)
        {
            var cooled = r.IdleCpuTemp is { } idle && cpuTemp is { } t && t <= idle + 5;
            if (cooled) r.CoolSeconds = (DateTime.Now - CoolStart).TotalSeconds;
            if (cooled || DateTime.Now - CoolStart > TimeSpan.FromMinutes(5)) Finish();
        }
    }

    private static void EndLoad(string outcome)
    {
        StopLoad();
        if (Run is not { } r) return;
        r.Outcome = outcome;
        r.End = DateTime.Now;
        // clocks: the first 20 s against the last minute
        var start = Samples.Where(x => x.T - Samples[0].T <= TimeSpan.FromSeconds(20)).ToList();
        var end = Samples.Where(x => Samples[^1].T - x.T <= TimeSpan.FromMinutes(1)).ToList();
        if (Samples.Count > 0)
        {
            r.CpuClockStart = Avg(start.Select(x => x.CpuClock));
            r.CpuClockEnd = Avg(end.Select(x => x.CpuClock));
            r.GpuClockStart = Avg(start.Select(x => x.GpuClock));
            r.GpuClockEnd = Avg(end.Select(x => x.GpuClock));
            r.AvgCpuPowerEnd = Avg(end.Select(x => x.CpuPower));
        }
        r.Slowdowns = Slowdowns.Between(r.Start, r.End).Count;
        Now = Phase.Cooling;
        CoolStart = DateTime.Now;
        Changed?.Invoke();
    }

    private static float? Avg(IEnumerable<float?> values)
    {
        var list = values.OfType<float>().Where(v => v > 0).ToList();
        return list.Count == 0 ? null : list.Average();
    }

    private static void Finish()
    {
        if (Run is { } r)
        {
            if (r.End == default) r.End = DateTime.Now;
            if (CoolStart != default) r.CoolWatched = (DateTime.Now - CoolStart).TotalSeconds;
            File.Change(list =>
            {
                list.Add(r);
                if (list.Count > 100) list.RemoveRange(0, list.Count - 100);
            });
        }
        Now = Phase.Idle;
        _look?.Dispose();
        _look = null;
        _gpu = null;
        Changed?.Invoke();
    }

    /// <summary>Stops everything at once (SenseDeck exits): the result so far is kept.</summary>
    public static void Abort()
    {
        if (Now == Phase.Running) EndLoad("stopped");
        if (Now == Phase.Cooling) Finish();
    }

    public static List<StressResult> Results() => File.Use(l => l.OrderByDescending(x => x.Start).ToList());

    public static void Delete(StressResult r)
    {
        File.Change(l => l.RemoveAll(x => x.Start == r.Start));
        Changed?.Invoke();
    }
}
