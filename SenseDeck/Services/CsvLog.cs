using System.Globalization;
using System.IO;
using System.Text;

namespace SenseDeck.Services;

/// <summary>
/// Logging to CSV (when on): every <see cref="Settings.LogSeconds"/> a row of the main sensors (or all of them) in
/// "SenseDeck yyyy-MM-dd.csv" in the chosen folder. A new file starts each day, and when the sensors change (e.g. the GPU woke up:
/// " (2)", " (3)", … so every file has one header).
/// </summary>
internal static class CsvLog
{
    private static DateTime _last = DateTime.MinValue;
    private static string? _file;
    private static List<string> _ids = [];
    private static DateOnly _day;

    /// <summary>The file being written now (null while logging is off).</summary>
    public static string? File => _file;

    /// <summary>Called after every reading (sensors thread).</summary>
    public static void Tick(Snapshot s)
    {
        var settings = Store.Current;
        if (!settings.LogOn)
        {
            _file = null;
            return;
        }
        if (s.Time - _last < TimeSpan.FromSeconds(Math.Max(1, settings.LogSeconds) - 0.2)) return;
        _last = s.Time;
        try
        {
            var hidden = settings.Hidden.ToHashSet();
            var sensors = s.Sensors.Where(x => (settings.LogAll ? !x.Noise : x.Main) && !hidden.Contains(x.Id)).ToList();
            var ids = sensors.Select(x => x.Id).ToList();
            var day = DateOnly.FromDateTime(s.Time);
            if (_file is null || day != _day || !ids.SequenceEqual(_ids) || !Path.GetDirectoryName(_file)!.Equals(settings.LogFolderOrDefault, StringComparison.OrdinalIgnoreCase))
            {
                _day = day;
                _ids = ids;
                _file = Start(settings.LogFolderOrDefault, day, Header(sensors, settings.Fahrenheit));
            }
            var row = new StringBuilder(s.Time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            foreach (var x in sensors)
            {
                row.Append(',');
                if (x.Value is { } v) row.Append(Units.Shown(x.Type, v, settings.Fahrenheit).ToString("0.###", CultureInfo.InvariantCulture));
            }
            row.AppendLine();
            System.IO.File.AppendAllText(_file, row.ToString(), Encoding.UTF8);
        }
        catch (Exception e)
        {
            Log.Write(e, "CSV log");
            _file = null;
        }
    }

    /// <summary>The header line: "Time" and each sensor with its unit.</summary>
    public static string Header(IEnumerable<SensorView> sensors, bool fahrenheit) =>
        "Time," + string.Join(",", sensors.Select(x => Quote($"{x.LongLabel} [{Units.Unit(x.Type, fahrenheit)}]")));

    public static string Quote(string text) => "\"" + text.Replace("\"", "\"\"") + "\"";

    /// <summary>Today's file with this header: the existing one if its header matches, else the next free " (n)".</summary>
    public static string Start(string folder, DateOnly day, string header)
    {
        Directory.CreateDirectory(folder);
        for (var n = 1; ; n++)
        {
            var path = Path.Combine(folder, $"SenseDeck {day:yyyy-MM-dd}{(n == 1 ? "" : $" ({n})")}.csv");
            if (!System.IO.File.Exists(path))
            {
                System.IO.File.WriteAllText(path, header + Environment.NewLine, new UTF8Encoding(true));
                return path;
            }
            using var reader = new StreamReader(path);
            if (reader.ReadLine() == header) return path;
        }
    }
}
