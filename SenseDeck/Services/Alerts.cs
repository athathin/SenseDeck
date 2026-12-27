using System.IO;
using System.Text.Json;
using LibreHardwareMonitor.Hardware;

namespace SenseDeck.Services;

internal enum AlertStep { None, Fire, Clear }

/// <summary>Where a rule stands: past its limit since when, and whether it has already gone off (it goes off again only after clearing).</summary>
internal sealed class AlertState
{
    public DateTime? Since;
    public bool Fired;
}

/// <summary>A rule went off or cleared (kept in alerts.json, the newest 200).</summary>
internal sealed record AlertEvent(DateTime Time, string Rule, string Sensor, string Title, string Text, bool Cleared);

/// <summary>When a rule goes off (pure, tested).</summary>
internal static class AlertMath
{
    /// <summary>How far back past the limit a value must come before the rule clears (no flapping right at the limit).</summary>
    public static double Margin(double limit) => Math.Max(1, Math.Abs(limit) * 0.03);

    public static AlertStep Step(AlertRule rule, AlertState state, float? value, DateTime now)
    {
        if (!rule.On)
        {
            state.Since = null;
            state.Fired = false;
            return AlertStep.None;
        }
        if (value is not { } v) return AlertStep.None;   // not read now (a sleeping GPU): nothing changes
        var past = rule.Above ? v > rule.Limit : v < rule.Limit;
        if (past)
        {
            state.Since ??= now;
            if (!state.Fired && now - state.Since.Value >= TimeSpan.FromSeconds(Math.Max(0, rule.Seconds)))
            {
                state.Fired = true;
                return AlertStep.Fire;
            }
            return AlertStep.None;
        }
        state.Since = null;
        if (state.Fired)
        {
            var back = rule.Above ? v <= rule.Limit - Margin(rule.Limit) : v >= rule.Limit + Margin(rule.Limit);
            if (back)
            {
                state.Fired = false;
                return AlertStep.Clear;
            }
        }
        return AlertStep.None;
    }
}

/// <summary>The alert rules at work: checked after every reading (on the UI thread), with the recent alerts list.</summary>
internal static class Alerts
{
    private static readonly Dictionary<string, AlertState> States = [];
    private static List<AlertEvent>? _recent;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public static event Action? RecentChanged;

    /// <summary>What happened in this reading: rules going off or clearing.</summary>
    public static List<(AlertRule Rule, SensorView Sensor, AlertStep Step)> Check(Snapshot s)
    {
        var happened = new List<(AlertRule, SensorView, AlertStep)>();
        foreach (var rule in Store.Current.Alerts)
        {
            if (s.Find(rule.Sensor) is not { } sensor) continue;
            if (!States.TryGetValue(rule.Id, out var state)) States[rule.Id] = state = new AlertState();
            var step = AlertMath.Step(rule, state, sensor.Value, s.Time);
            if (step != AlertStep.None) happened.Add((rule, sensor, step));
        }
        return happened;
    }

    /// <summary>Forgets a rule's state (after it was edited).</summary>
    public static void Reset(string ruleId) => States.Remove(ruleId);

    public static bool IsFired(string ruleId) => States.TryGetValue(ruleId, out var s) && s.Fired;

    /// <summary>"above 95 °C for 10 s".</summary>
    public static string Condition(AlertRule rule, SensorType type)
    {
        var f = Store.Current.Fahrenheit;
        var limit = Units.Format(type, (float)rule.Limit, f);
        var time = rule.Seconds <= 0 ? "" : rule.Seconds < 60 ? $" for {rule.Seconds} s" : $" for {rule.Seconds / 60} min";
        return (rule.Above ? "above " : "below ") + limit + time;
    }

    /// <summary>The newest first.</summary>
    public static IReadOnlyList<AlertEvent> Recent
    {
        get
        {
            if (_recent is null)
            {
                try
                {
                    _recent = File.Exists(Paths.AlertLog) ? DeckUpdates.SafeFile.Load(Paths.AlertLog, f => JsonSerializer.Deserialize<List<AlertEvent>>(File.ReadAllText(f))) ?? [] : [];
                }
                catch (Exception e) { Log.Write(e, "Alert log"); _recent = []; }
            }
            return _recent;
        }
    }

    public static void Add(AlertEvent e)
    {
        var list = Recent.ToList();
        list.Insert(0, e);
        if (list.Count > 200) list.RemoveRange(200, list.Count - 200);
        Save(list);
    }

    public static void ClearRecent() => Save([]);

    private static void Save(List<AlertEvent> list)
    {
        _recent = list;
        try
        {
            var tmp = Paths.AlertLog + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(list, Json));
            File.Move(tmp, Paths.AlertLog, true);
        }
        catch (Exception e) { Log.Write(e, "Alert log"); }
        RecentChanged?.Invoke();
    }

    /// <summary>
    /// The first rules, made once from what this PC has: CPU above 95 °C, a dedicated GPU above 87 °C, each drive near its own warning
    /// temperature (else 70 °C), RAM over 90 % for half a minute.
    /// </summary>
    public static List<AlertRule> Defaults(Snapshot s)
    {
        var rules = new List<AlertRule>();
        void Add(SensorView? sensor, bool above, double limit, int seconds)
        {
            if (sensor is null || rules.Any(r => r.Sensor == sensor.Id)) return;
            rules.Add(new AlertRule { Sensor = sensor.Id, SensorName = sensor.LongLabel, Above = above, Limit = limit, Seconds = seconds });
        }
        var temps = s.Sensors.Where(x => x.Type == SensorType.Temperature && !x.Noise).ToList();
        Add(temps.FirstOrDefault(x => x.Group == Group.Cpu && x.Name == "CPU Package") ?? temps.FirstOrDefault(x => x.Group == Group.Cpu && x.Name.StartsWith("Core (Tctl", StringComparison.Ordinal))
            ?? temps.FirstOrDefault(x => x.Group == Group.Cpu && x.Name == "Core Max"), true, 95, 10);
        foreach (var gpu in s.Hardware.Where(h => h.Group == Group.Gpu && (h.Id.StartsWith("/gpu-nvidia", StringComparison.Ordinal) || h.Id.StartsWith("/gpu-amd", StringComparison.Ordinal))))
            Add(temps.FirstOrDefault(x => x.HardwareId == gpu.Id && x.Name == "GPU Core"), true, 87, 10);
        foreach (var drive in s.Hardware.Where(h => h.Group == Group.Drive))
        {
            var warn = s.Sensors.FirstOrDefault(x => x.HardwareId == drive.Id && x.Name == "Warning Temperature")?.Value;
            Add(temps.FirstOrDefault(x => x.HardwareId == drive.Id), true, warn is > 40 and < 100 ? warn.Value - 2 : 70, 30);
        }
        Add(s.Find("/ram/load/0"), true, 90, 30);
        return rules;
    }
}
