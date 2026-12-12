using LibreHardwareMonitor.Hardware;

namespace SenseDeck.Services;

/// <summary>One day of the battery: its capacity that day, time and energy on battery, and which programs were busy meanwhile.</summary>
internal sealed class BatteryDay
{
    public string Date { get; set; } = "";
    /// <summary>mWh: what a full charge holds, and held when new.</summary>
    public float Full { get; set; }
    public float Designed { get; set; }
    public double OnBatteryMinutes { get; set; }
    public double UsedWh { get; set; }
    /// <summary>Per program (exe): CPU and graphics use while on battery (percent × seconds).</summary>
    public Dictionary<string, double> Apps { get; set; } = [];
    public Dictionary<string, string> Names { get; set; } = [];
}

internal sealed class BatteryData
{
    public List<BatteryDay> Days { get; set; } = [];
}

/// <summary>
/// The battery over time (battery.json): its capacity per day (wear over months), time and Wh on battery, and the programs that
/// used the CPU and graphics card while on battery (the best estimate of what drains it: Windows doesn't say per program).
/// </summary>
internal static class BatteryLog
{
    private static readonly JsonFile<BatteryData> File = new("battery.json");
    private static readonly Queue<(DateTime Time, float Watts)> Recent = new();
    private static DateTime _lastReading, _lastSave;
    private static volatile bool _discharging;

    /// <summary>True while the PC runs on its battery (from the last reading).</summary>
    public static bool Discharging => _discharging;

    private static string Today => DateTime.Now.ToString("yyyy-MM-dd");

    private static BatteryDay Day(BatteryData d)
    {
        var today = Today;
        if (d.Days.LastOrDefault() is { } last && last.Date == today) return last;
        var day = new BatteryDay { Date = today };
        d.Days.Add(day);
        if (d.Days.Count > 800) d.Days.RemoveRange(0, d.Days.Count - 800);
        return day;
    }

    /// <summary>A reading (UI thread): capacity of the day, time and energy on battery, the rate for the time left.</summary>
    public static void Step(Snapshot s)
    {
        if (s.Hardware.FirstOrDefault(h => h.Group == Group.Battery) is not { } bat) { _discharging = false; return; }
        var rate = Picks.BatteryRate(s, bat)?.Value;
        var full = Picks.Battery(s, bat, "Fully-Charged Capacity");
        var designed = Picks.Battery(s, bat, "Designed Capacity");
        _discharging = rate is < -0.05f || (!PowerMode.PluggedIn && rate is null);
        var seconds = _lastReading == default ? 0 : Math.Clamp((s.Time - _lastReading).TotalSeconds, 0, 15);
        _lastReading = s.Time;
        if (rate is { } r)
        {
            Recent.Enqueue((s.Time, r));
            while (Recent.Count > 0 && s.Time - Recent.Peek().Time > TimeSpan.FromMinutes(5)) Recent.Dequeue();
        }
        var save = s.Time - _lastSave > TimeSpan.FromMinutes(1);
        File.Use(d =>
        {
            var day = Day(d);
            if (full is > 0) day.Full = full.Value;
            if (designed is > 0) day.Designed = designed.Value;
            if (_discharging && rate is { } w)
            {
                day.OnBatteryMinutes += seconds / 60;
                day.UsedWh += -w * seconds / 3600;
            }
            return 0;
        }, save);
        if (save) _lastSave = s.Time;
    }

    /// <summary>The programs' use since the last reading (programs thread), counted only on battery.</summary>
    public static void Programs(IReadOnlyList<ProgramUse> list, double seconds)
    {
        if (!_discharging) return;
        File.Use(d =>
        {
            var day = Day(d);
            foreach (var p in list)
            {
                var use = (p.Cpu + p.Gpu) * seconds;
                if (use <= 0) continue;
                day.Apps[p.Exe] = day.Apps.GetValueOrDefault(p.Exe) + use;
                day.Names[p.Exe] = p.Name;
            }
            return 0;
        });
    }

    public static void Save() => File.Change(_ => { });

    /// <summary>
    /// Time to empty (discharging) or to full (charging), from the average rate of the last 5 minutes (pure, tested).
    /// Null when the rate is too small to say.
    /// </summary>
    public static TimeSpan? TimeLeft(float remainingMWh, float fullMWh, IEnumerable<float> recentWatts)
    {
        var rates = recentWatts.ToList();
        if (rates.Count == 0) return null;
        var avg = rates.Average();
        if (avg < -0.3) return TimeSpan.FromHours(remainingMWh / 1000 / -avg);
        if (avg > 0.3 && fullMWh > remainingMWh) return TimeSpan.FromHours((fullMWh - remainingMWh) / 1000 / avg);
        return null;
    }

    public static TimeSpan? TimeLeft(Snapshot s)
    {
        if (s.Hardware.FirstOrDefault(h => h.Group == Group.Battery) is not { } bat) return null;
        if (Picks.Battery(s, bat, "Remaining Capacity") is not { } remaining || Picks.Battery(s, bat, "Fully-Charged Capacity") is not { } full) return null;
        var now = Picks.BatteryRate(s, bat)?.Value ?? 0;
        // only the rates in the current direction (a plug-in a minute ago doesn't count)
        var rates = Recent.Select(r => r.Watts).Where(w => Math.Sign(w) == Math.Sign(now)).ToList();
        return TimeLeft(remaining, full, rates);
    }

    /// <summary>The days kept, oldest first.</summary>
    public static List<BatteryDay> Days() => File.Use(d => d.Days.Select(Copy).ToList());

    private static BatteryDay Copy(BatteryDay x) => new()
    {
        Date = x.Date, Full = x.Full, Designed = x.Designed, OnBatteryMinutes = x.OnBatteryMinutes, UsedWh = x.UsedWh,
        Apps = new(x.Apps), Names = new(x.Names)
    };

    /// <summary>The programs' shares of the use on battery over some days, biggest first (pure, tested).</summary>
    public static List<(string Name, double Share)> Drain(IEnumerable<BatteryDay> days)
    {
        var sum = new Dictionary<string, double>();
        var names = new Dictionary<string, string>();
        foreach (var d in days)
            foreach (var (exe, use) in d.Apps)
            {
                sum[exe] = sum.GetValueOrDefault(exe) + use;
                if (d.Names.TryGetValue(exe, out var n)) names[exe] = n;
            }
        var total = sum.Values.Sum();
        if (total <= 0) return [];
        return sum.OrderByDescending(x => x.Value).Select(x => (names.GetValueOrDefault(x.Key) ?? x.Key, x.Value / total * 100)).ToList();
    }
}
