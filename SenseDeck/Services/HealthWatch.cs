using LibreHardwareMonitor.Hardware;
using LibreHardwareMonitor.Hardware.Storage;

namespace SenseDeck.Services;

/// <summary>A drive's health numbers on one day.</summary>
internal sealed class DriveHealth
{
    public string Name { get; set; } = "";
    public float? Life { get; set; }
    public long MediaErrors { get; set; }
    public long CriticalWarning { get; set; }
    public long Reallocated { get; set; }
    public long Pending { get; set; }
}

internal sealed class HealthDay
{
    public string Date { get; set; } = "";
    public List<DriveHealth> Drives { get; set; } = [];
    /// <summary>The battery's full charge as a percentage of new.</summary>
    public float? Battery { get; set; }
}

internal sealed class HealthData
{
    public List<HealthDay> Days { get; set; } = [];
}

/// <summary>A change worth a card.</summary>
internal sealed record HealthWarning(string Key, string Title, string Text, bool Serious);

/// <summary>
/// Health over time (health.json): once a day the drives' life left and error counts (SMART) and the battery's capacity are kept;
/// a card when one gets worse (life left past a 5 % step, new media errors or reallocated sectors, a critical warning, the battery
/// past 50/40/30/20 % of new). And once a week a summary of the PC's week.
/// </summary>
internal static class HealthWatch
{
    private static readonly JsonFile<HealthData> File = new("health.json");
    private static DateTime _lastCheck;
    private static bool _busy;

    /// <summary>Records today's numbers if not done yet (UI thread; the SMART part on the sensors thread). Returns the warnings.</summary>
    public static async Task<List<HealthWarning>> Check(Snapshot s)
    {
        var today = DateTime.Now.ToString("yyyy-MM-dd");
        if (_busy || DateTime.Now - _lastCheck < TimeSpan.FromMinutes(30)) return [];
        // done today, unless today's record has no drives and they're visible now (SenseDeck restarted as administrator)
        var drivesNow = s.Hardware.Any(h => h.Group == Group.Drive);
        if (File.Use(d => d.Days.LastOrDefault() is { } last && last.Date == today && (last.Drives.Count > 0 || !drivesNow))) { _lastCheck = DateTime.Now; return []; }
        _busy = true;
        try
        {
            _lastCheck = DateTime.Now;
            var day = new HealthDay { Date = today, Drives = await Drives(s), Battery = Battery(s) };
            if (day.Drives.Count == 0 && day.Battery is null) return [];
            File.Change(d => d.Days.RemoveAll(x => x.Date == today));
            var before = File.Use(d => d.Days.LastOrDefault());
            File.Change(d =>
            {
                d.Days.Add(day);
                if (d.Days.Count > 800) d.Days.RemoveRange(0, d.Days.Count - 800);
            });
            return before is null ? [] : Compare(before, day);
        }
        finally { _busy = false; }
    }

    private static float? Battery(Snapshot s)
    {
        if (s.Hardware.FirstOrDefault(h => h.Group == Group.Battery) is not { } bat) return null;
        var designed = Picks.Battery(s, bat, "Designed Capacity");
        var full = Picks.Battery(s, bat, "Fully-Charged Capacity");
        return designed is > 0 && full is > 0 ? Math.Min(100, full.Value / designed.Value * 100) : null;
    }

    private static async Task<List<DriveHealth>> Drives(Snapshot s)
    {
        Dictionary<string, Dictionary<string, double>> smart;
        try
        {
            smart = await Sensors.Ask(c => c.Hardware.OfType<StorageDevice>().ToDictionary(d => d.Identifier.ToString(), d =>
            {
                var values = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    foreach (var a in d.Attributes) values[a.Id > 0 ? $"{a.Id:X2} {a.Name}" : a.Name] = a.Value;
                }
                catch (Exception e) { Log.Write(e, "SMART " + d.Name); }
                return values;
            })).WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (Exception e)
        {
            Log.Write(e, "Health SMART");
            smart = [];
        }
        var list = new List<DriveHealth>();
        foreach (var drive in s.Hardware.Where(h => h.Group == Group.Drive))
        {
            var health = FromSmart(smart.GetValueOrDefault(drive.Id) ?? []);
            health.Name = drive.Name;
            health.Life = s.Sensors.FirstOrDefault(x => x.HardwareId == drive.Id && x.Name == "Life")?.Value;
            list.Add(health);
        }
        return list;
    }

    /// <summary>What got worse from one day's numbers to the next (pure, tested).</summary>
    /// <summary>
    /// The SMART values that matter, from "id name" → value (pure, tested). Looked up by name: NVMe drives number their
    /// health log in order, so their 05 is "Percentage Used" (wear), not SATA's 05 "Reallocated Sectors Count".
    /// </summary>
    public static DriveHealth FromSmart(IReadOnlyDictionary<string, double> values)
    {
        long V(Func<string, bool> match) => values.FirstOrDefault(x => match(x.Key)).Value is var v and > 0 ? (long)v : 0;
        bool Has(string key, string id, string word) =>
            key.StartsWith(id + " ", StringComparison.OrdinalIgnoreCase) && key.Contains(word, StringComparison.OrdinalIgnoreCase);
        return new DriveHealth
        {
            MediaErrors = V(k => k.Contains("Media Errors", StringComparison.OrdinalIgnoreCase) || k.Contains("Media and Data Integrity", StringComparison.OrdinalIgnoreCase)),
            CriticalWarning = V(k => k.Contains("Critical Warning", StringComparison.OrdinalIgnoreCase)),
            Reallocated = V(k => Has(k, "05", "Realloc")),
            Pending = V(k => Has(k, "C5", "Pending"))
        };
    }

    public static List<HealthWarning> Compare(HealthDay before, HealthDay now)
    {
        var list = new List<HealthWarning>();
        foreach (var d in now.Drives)
        {
            if (before.Drives.FirstOrDefault(x => x.Name == d.Name) is not { } b) continue;
            if (d.Life is { } life && b.Life is { } old && Math.Floor(life / 5) < Math.Floor(old / 5))
                list.Add(new HealthWarning("life:" + d.Name, $"{d.Name}: {life:0} % life left",
                    life < 10 ? "It's nearly worn out. Plan to replace it, and keep a backup." : $"Down from {old:0} %. Drives wear as they're written to; this is a heads-up, not a problem.", life < 10));
            if (d.MediaErrors > b.MediaErrors)
                list.Add(new HealthWarning("media:" + d.Name, $"{d.Name} reported new errors",
                    $"Media errors went from {b.MediaErrors:N0} to {d.MediaErrors:N0}: data couldn't be read or written cleanly. Keep a backup.", true));
            if (d.CriticalWarning != 0 && b.CriticalWarning == 0)
                list.Add(new HealthWarning("critical:" + d.Name, $"{d.Name} raised a critical warning",
                    "The drive itself says something's wrong (worn out, too hot or read-only). Copy off what matters now.", true));
            if (d.Reallocated > b.Reallocated || d.Pending > b.Pending)
                list.Add(new HealthWarning("sectors:" + d.Name, $"{d.Name} has more bad sectors",
                    $"Reallocated {b.Reallocated:N0} → {d.Reallocated:N0}, waiting {b.Pending:N0} → {d.Pending:N0}. A growing number is a sign it's failing: keep a backup.", true));
        }
        if (now.Battery is { } bat && before.Battery is { } oldBat)
            foreach (var step in new[] { 50f, 40f, 30f, 20f })
                if (bat < step && oldBat >= step)
                {
                    list.Add(new HealthWarning("battery", $"Battery holds under {step:0} % of new",
                        $"A full charge now holds {bat:0} % of what it did new (it was {oldBat:0} %). " + (bat < 30 ? "A replacement would make a big difference." : "It's wearing out."), bat < 30));
                    break;
                }
        return list;
    }

    /// <summary>The first and last day kept for a drive (life left then and now).</summary>
    public static (HealthDay? First, HealthDay? Last) Range(DateTime since) => File.Use(d =>
    {
        var days = d.Days.Where(x => DateTime.TryParse(x.Date, out var t) && t >= since.Date).ToList();
        return (days.FirstOrDefault(), days.LastOrDefault());
    });

    // ---------- the weekly summary ----------

    /// <summary>The week in numbers.</summary>
    internal sealed record Week(DateTime From, DateTime To, float? CpuPeak, float? CpuAvg, float? GpuPeak, int Slowdowns, TimeSpan SlowTime,
        int Alerts, int Problems, int Crashes, TimeSpan Played, int Sessions, List<string> Drives, string? Battery);

    /// <summary>The summary is due: on/after Monday, a week since the last one (and not before SenseDeck has run a week's worth).</summary>
    public static bool WeeklyDue(Settings s, DateTime now)
    {
        if (!s.WeeklySummary) return false;
        if (s.LastWeekly == default) return false;   // the first week starts counting now
        return now - s.LastWeekly >= TimeSpan.FromDays(7) || (now.DayOfWeek == DayOfWeek.Monday && now.Date > s.LastWeekly.Date && now - s.LastWeekly >= TimeSpan.FromDays(5));
    }

    /// <summary>Works the week out (history, slowdowns, alerts, event log, games, health); slow parts off the UI thread.</summary>
    public static async Task<Week> Summarize(Snapshot s, DateTime from, DateTime to)
    {
        var cpu = Picks.CpuTemp(s)?.Id;
        var gpu = Picks.DedicatedGpu(s) is { } g ? Picks.GpuTemp(s, g)?.Id : null;
        var ids = new[] { cpu, gpu }.OfType<string>().ToList();
        var data = await Task.Run(() => History.Series(ids, from, to));
        var cpuPoints = cpu is null ? null : data.GetValueOrDefault(cpu);
        var gpuPoints = gpu is null ? null : data.GetValueOrDefault(gpu);
        var slow = Slowdowns.Between(from, to);
        var alerts = Alerts.Recent.Count(a => !a.Cleared && a.Time >= from && a.Time <= to);
        var problems = await Task.Run(() => Problems.Read(8).Where(p => p.Time >= from && p.Time <= to).ToList());
        var games = Games.All().Where(x => x.Start >= from && x.Start <= to).ToList();
        var (first, last) = Range(from);
        var drives = new List<string>();
        if (last is not null)
            foreach (var d in last.Drives.Where(x => x.Life is not null))
            {
                var was = first?.Drives.FirstOrDefault(x => x.Name == d.Name)?.Life;
                drives.Add($"{d.Name}: {d.Life:0} % life left" + (was is { } w && w - d.Life >= 1 ? $" (was {w:0} %)" : ""));
            }
        string? battery = null;
        if (last?.Battery is { } b) battery = $"holds {b:0} % of new" + (first?.Battery is { } fb && fb - b >= 1 ? $" (was {fb:0} %)" : "");
        return new Week(from, to,
            cpuPoints is { Count: > 0 } ? cpuPoints.Max(p => p.Max) : null,
            cpuPoints is { Count: > 0 } ? (float)cpuPoints.Average(p => p.Avg) : null,
            gpuPoints is { Count: > 0 } ? gpuPoints.Max(p => p.Max) : null,
            slow.Count, TimeSpan.FromSeconds(slow.Sum(x => x.Length.TotalSeconds)),
            alerts, problems.Count(p => p.Serious), problems.Count(p => p.Kind is ProblemKind.Crash or ProblemKind.BlueScreen),
            TimeSpan.FromSeconds(games.Sum(x => x.Length.TotalSeconds)), games.Count, drives, battery);
    }

    /// <summary>The summary's short text for the card.</summary>
    public static string CardText(Week w, bool fahrenheit)
    {
        var parts = new List<string>();
        if (w.CpuPeak is { } c) parts.Add($"CPU up to {Units.Format(SensorType.Temperature, c, fahrenheit)}");
        if (w.GpuPeak is { } g) parts.Add($"GPU up to {Units.Format(SensorType.Temperature, g, fahrenheit)}");
        parts.Add(w.Slowdowns == 0 ? "no slowdowns" : Text.Count(w.Slowdowns, "slowdown", "slowdowns"));
        parts.Add(w.Problems == 0 ? "no problems in Windows' log" : Text.Count(w.Problems, "problem", "problems") + " in Windows' log");
        if (w.Sessions > 0) parts.Add($"{Hours(w.Played)} of games");
        return string.Join(" · ", parts) + ".";
    }

    public static string Hours(TimeSpan t) => t.TotalHours >= 1 ? $"{t.TotalHours:0.#} h" : $"{Math.Max(1, (int)t.TotalMinutes)} min";
}
