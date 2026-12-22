using System.IO;

namespace SenseDeck.Services;

/// <summary>A point on a graph: one reading (min = avg = max), or one minute's lowest, average and highest.</summary>
internal readonly record struct Point(DateTime Time, float Min, float Avg, float Max);

/// <summary>
/// The sensors' history. In memory: the last 3,600 readings of every sensor (an hour at one a second). On disk: every minute's lowest,
/// average and highest of the main sensors, one pair of files per day in History\ (yyyy-MM-dd.names = the sensor ids, one a line;
/// yyyy-MM-dd.bin = 16-byte records: minute of the day, sensor's line, min, avg, max). Days past <see cref="Settings.HistoryDays"/>
/// are deleted.
/// </summary>
internal static class History
{
    public const int Capacity = 3600;
    private const int RecordSize = 16;

    private sealed class Agg { public float Min = float.MaxValue, Max = float.MinValue; public double Sum; public int Count; }

    private static readonly object Gate = new();
    private static readonly DateTime[] Times = new DateTime[Capacity];
    private static readonly Dictionary<string, float[]> Rings = [];
    private static int _head, _count;
    private static DateTime _minute;
    private static readonly Dictionary<string, Agg> Minute = [];
    /// <summary>Per day: its sensor ids and their lines.</summary>
    private static readonly Dictionary<DateOnly, (List<string> List, Dictionary<string, int> Index)> Names = [];
    /// <summary>Finished days' points, read once (day, sensor).</summary>
    private static readonly Dictionary<(DateOnly, string), List<Point>> DayCache = [];

    /// <summary>Where the day files go (tests point it elsewhere).</summary>
    public static string Folder { get; set; } = Paths.History;

    /// <summary>Adds a reading (sensors thread).</summary>
    public static void Add(Snapshot s)
    {
        lock (Gate)
        {
            var i = _head;
            Times[i] = s.Time;
            foreach (var ring in Rings.Values) ring[i] = float.NaN;
            foreach (var sensor in s.Sensors)
            {
                if (sensor.Value is not { } v) continue;
                if (!Rings.TryGetValue(sensor.Id, out var ring))
                {
                    ring = new float[Capacity];
                    Array.Fill(ring, float.NaN);
                    Rings[sensor.Id] = ring;
                }
                ring[i] = v;
            }
            _head = (i + 1) % Capacity;
            _count = Math.Min(_count + 1, Capacity);

            var minute = new DateTime(s.Time.Year, s.Time.Month, s.Time.Day, s.Time.Hour, s.Time.Minute, 0);
            if (minute != _minute)
            {
                FlushMinute();
                _minute = minute;
            }
            foreach (var sensor in s.Sensors)
            {
                if (!sensor.Main || sensor.Value is not { } v) continue;
                if (!Minute.TryGetValue(sensor.Id, out var agg)) Minute[sensor.Id] = agg = new Agg();
                agg.Min = Math.Min(agg.Min, v);
                agg.Max = Math.Max(agg.Max, v);
                agg.Sum += v;
                agg.Count++;
            }
        }
    }

    /// <summary>Writes the minute so far (at a new minute, and when SenseDeck exits).</summary>
    public static void Flush()
    {
        lock (Gate) FlushMinute();
    }

    private static void FlushMinute()
    {
        if (Minute.Count == 0 || _minute == default) return;
        try
        {
            var day = DateOnly.FromDateTime(_minute);
            var names = NamesOf(day);
            var added = new List<string>();
            using var data = new MemoryStream();
            using var w = new BinaryWriter(data);
            var minuteOfDay = (ushort)(_minute.Hour * 60 + _minute.Minute);
            foreach (var (id, agg) in Minute)
            {
                if (agg.Count == 0) continue;
                if (!names.Index.TryGetValue(id, out var line))
                {
                    line = names.List.Count;
                    names.List.Add(id);
                    names.Index[id] = line;
                    added.Add(id);
                }
                w.Write(minuteOfDay);
                w.Write((ushort)line);
                w.Write(agg.Min);
                w.Write((float)(agg.Sum / agg.Count));
                w.Write(agg.Max);
            }
            Directory.CreateDirectory(Folder);
            if (added.Count > 0) System.IO.File.AppendAllLines(DayFile(day, ".names"), added);
            using (var f = new FileStream(DayFile(day, ".bin"), FileMode.Append, FileAccess.Write, FileShare.Read))
                data.WriteTo(f);
        }
        catch (Exception e)
        {
            Log.Write(e, "History");
            // a name that didn't reach the disk would shift every later sensor's line: read the names again next time
            Names.Remove(DateOnly.FromDateTime(_minute));
        }
        Minute.Clear();
    }

    private static string DayFile(DateOnly day, string ext) => Path.Combine(Folder, day.ToString("yyyy-MM-dd") + ext);

    private static (List<string> List, Dictionary<string, int> Index) NamesOf(DateOnly day)
    {
        if (Names.TryGetValue(day, out var n)) return n;
        var list = new List<string>();
        try
        {
            var path = DayFile(day, ".names");
            if (System.IO.File.Exists(path)) list.AddRange(System.IO.File.ReadAllLines(path).Where(l => l.Length > 0));
        }
        catch (Exception e) { Log.Write(e, "History names"); }
        var index = new Dictionary<string, int>();
        for (var i = 0; i < list.Count; i++) index.TryAdd(list[i], i);
        n = (list, index);
        Names[day] = n;
        return n;
    }

    /// <summary>The points of these sensors from <paramref name="from"/> on: minutes from disk, then the readings in memory.</summary>
    public static Dictionary<string, List<Point>> Series(IReadOnlyCollection<string> ids, DateTime from, DateTime to)
    {
        lock (Gate)
        {
            var result = ids.Distinct().ToDictionary(id => id, _ => new List<Point>());
            var ringStart = _count == 0 ? to : Times[(_head - _count + Capacity) % Capacity];

            // minutes before the readings in memory start
            if (from < ringStart)
            {
                var today = DateOnly.FromDateTime(DateTime.Now);
                for (var day = DateOnly.FromDateTime(from); day <= DateOnly.FromDateTime(ringStart); day = day.AddDays(1))
                {
                    var wanted = result.Keys.Where(id => day == today || !DayCache.ContainsKey((day, id))).ToList();
                    if (wanted.Count > 0)
                    {
                        var read = ReadDay(day, wanted);
                        if (day != today) foreach (var (id, points) in read) DayCache[(day, id)] = points;
                        foreach (var (id, points) in read) Append(result[id], points, from, ringStart);
                    }
                    foreach (var id in result.Keys.Where(id => day != today && !wanted.Contains(id)))
                        Append(result[id], DayCache[(day, id)], from, ringStart);
                }
            }

            // then every reading kept in memory
            for (var k = 0; k < _count; k++)
            {
                var i = (_head - _count + k + Capacity) % Capacity;
                var t = Times[i];
                if (t < from || t > to) continue;
                foreach (var (id, list) in result)
                    if (Rings.TryGetValue(id, out var ring) && !float.IsNaN(ring[i])) list.Add(new Point(t, ring[i], ring[i], ring[i]));
            }
            return result;
        }
    }

    private static void Append(List<Point> into, List<Point> points, DateTime from, DateTime before)
    {
        foreach (var p in points)
            // a minute that the readings in memory also cover is left to them
            if (p.Time >= from && p.Time.AddMinutes(1) <= before) into.Add(p);
    }

    /// <summary>One day's minutes of these sensors, oldest first.</summary>
    private static Dictionary<string, List<Point>> ReadDay(DateOnly day, List<string> ids)
    {
        var result = ids.ToDictionary(id => id, _ => new List<Point>());
        try
        {
            var path = DayFile(day, ".bin");
            if (!System.IO.File.Exists(path)) return result;
            // the names may have grown since they were read (today's file is still being written)
            Names.Remove(day);
            var names = NamesOf(day);
            var lines = new Dictionary<int, List<Point>>();
            foreach (var id in ids)
                if (names.Index.TryGetValue(id, out var line)) lines[line] = result[id];
            if (lines.Count == 0) return result;
            var bytes = ReadShared(path);
            var start = day.ToDateTime(TimeOnly.MinValue);
            for (var at = 0; at + RecordSize <= bytes.Length; at += RecordSize)
            {
                var line = BitConverter.ToUInt16(bytes, at + 2);
                if (!lines.TryGetValue(line, out var list)) continue;
                var minute = BitConverter.ToUInt16(bytes, at);
                list.Add(new Point(start.AddMinutes(minute), BitConverter.ToSingle(bytes, at + 4), BitConverter.ToSingle(bytes, at + 8), BitConverter.ToSingle(bytes, at + 12)));
            }
            foreach (var list in result.Values) list.Sort((a, b) => a.Time.CompareTo(b.Time));
        }
        catch (Exception e) { Log.Write(e, "History read " + day); }
        return result;
    }

    private static byte[] ReadShared(string path)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var bytes = new byte[f.Length];
        f.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>Deletes the days older than <paramref name="days"/> (0 = keep everything).</summary>
    public static void Prune(int days)
    {
        if (days <= 0) return;
        try
        {
            if (!Directory.Exists(Folder)) return;
            var oldest = DateOnly.FromDateTime(DateTime.Now).AddDays(-days);
            foreach (var path in Directory.EnumerateFiles(Folder))
            {
                var name = Path.GetFileNameWithoutExtension(path);
                if (DateOnly.TryParseExact(name, "yyyy-MM-dd", out var day) && day < oldest) System.IO.File.Delete(path);
            }
            lock (Gate)
            {
                foreach (var key in DayCache.Keys.Where(k => k.Item1 < oldest).ToList()) DayCache.Remove(key);
                foreach (var key in Names.Keys.Where(k => k < oldest).ToList()) Names.Remove(key);
            }
        }
        catch (Exception e) { Log.Write(e, "History prune"); }
    }

    /// <summary>The history's size on disk.</summary>
    public static long Size()
    {
        try { return Directory.Exists(Folder) ? new DirectoryInfo(Folder).EnumerateFiles().Sum(f => f.Length) : 0; }
        catch { return 0; }
    }

    /// <summary>Forgets everything (tests).</summary>
    public static void Clear()
    {
        lock (Gate)
        {
            Rings.Clear();
            _head = _count = 0;
            Minute.Clear();
            _minute = default;
            Names.Clear();
            DayCache.Clear();
        }
    }
}
