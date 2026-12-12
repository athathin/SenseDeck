using System.IO;
using System.Text.Json;
using LibreHardwareMonitor.Hardware;

namespace SenseDeck.Services;

/// <summary>Average and highest of one value over a session.</summary>
internal sealed class Stat
{
    public double Sum { get; set; }
    public int Count { get; set; }
    public float Max { get; set; } = float.MinValue;

    public float? Avg => Count == 0 ? null : (float)(Sum / Count);
    public float? Peak => Count == 0 ? null : Max;

    public void Add(float? v)
    {
        if (v is not { } x || float.IsNaN(x)) return;
        Sum += x;
        Count++;
        if (x > Max) Max = x;
    }
}

/// <summary>One time a game was played: when, and how hot and busy the PC was.</summary>
internal sealed class GameSession
{
    public string Game { get; set; } = "";
    public string Exe { get; set; } = "";
    public DateTime Start { get; set; }
    public DateTime End { get; set; }
    public Dictionary<string, Stat> Stats { get; set; } = [];
    public int Slowdowns { get; set; }
    /// <summary>The sensors for the session's graphs (CPU and GPU temperature and load).</summary>
    public List<string> Sensors { get; set; } = [];

    public TimeSpan Length => End - Start;

    public void Add(string key, float? value)
    {
        if (!Stats.TryGetValue(key, out var s)) Stats[key] = s = new Stat();
        s.Add(value);
    }

    public Stat? Of(string key) => Stats.GetValueOrDefault(key);
}

/// <summary>
/// Game sessions (games.json, the last 500): a game = a program running from a game library folder (Steam, Epic, GOG, Xbox, EA,
/// Ubisoft, Riot, or a folder GameDeck knows), or one the user marked. Recorded from 30 s after it starts until 10 s after it ends;
/// sessions under 2 minutes are dropped. While a game runs the sensors are read every second.
/// </summary>
internal static class Games
{
    private static readonly JsonFile<List<GameSession>> File = new("games.json");
    private static readonly TimeSpan StartAfter = TimeSpan.FromSeconds(30), EndAfter = TimeSpan.FromSeconds(10), Shortest = TimeSpan.FromMinutes(2);

    private static string? _candidate;
    private static DateTime _candidateSince, _missingSince;
    private static GameSession? _current;
    private static IDisposable? _look;

    public static GameSession? Current => _current;
    public static event Action? Changed;

    private static readonly string[] LibraryFolders =
    [
        @"\steamapps\common\", @"\epic games\", @"\gog galaxy\games\", @"\gog games\", @"\xboxgames\", @"\riot games\",
        @"\ea games\", @"\origin games\", @"\ubisoft game launcher\games\", @"\ubisoft\ubisoft game launcher\games\", @"\battle.net\games\"
    ];

    /// <summary>Helpers that run from game folders but aren't the game.</summary>
    private static readonly string[] NotGameParts =
    [
        "crashhandler", "crashreport", "crashpad", "launcher", "easyanticheat", "battleye", "beservice", "updater", "update.exe", "setup",
        "redist", "dxsetup", "cefprocess", "cefsubprocess", "webhelper", "unins", "helper", "overlay", "steamservice", "vcredist", "eac_", "bugreport"
    ];

    // ---------- which programs are games ----------

    private static List<(string Dir, string Name)> _gameDeck = [];
    private static DateTime _gameDeckRead;

    /// <summary>The games GameDeck (the user's game library app) knows: name and folder.</summary>
    private static List<(string Dir, string Name)> GameDeckGames()
    {
        if (DateTime.UtcNow - _gameDeckRead < TimeSpan.FromMinutes(10)) return _gameDeck;
        _gameDeckRead = DateTime.UtcNow;
        try
        {
            var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GameDeck", "library.json");
            if (System.IO.File.Exists(file))
            {
                using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(file));
                _gameDeck = doc.RootElement.EnumerateArray()
                    .Select(e => (Dir: e.TryGetProperty("InstallDir", out var d) ? d.GetString() : null, Name: e.TryGetProperty("Name", out var n) ? n.GetString() : null))
                    .Where(x => !string.IsNullOrWhiteSpace(x.Dir) && !string.IsNullOrWhiteSpace(x.Name) && x.Dir!.Length > 8)
                    .Select(x => (Path.TrimEndingDirectorySeparator(x.Dir!).ToLowerInvariant() + "\\", x.Name!))
                    .ToList();
            }
        }
        catch (Exception e) { Log.Write(e, "GameDeck library"); }
        return _gameDeck;
    }

    /// <summary>The game's name when this program is a game, else null (pure apart from the lists given; tested).</summary>
    public static string? GameName(string exe, string? path, string friendly, IReadOnlyCollection<string> userGames, IReadOnlyCollection<string> notGames,
                                   IReadOnlyList<(string Dir, string Name)> gameDeck)
    {
        var e = exe.ToLowerInvariant();
        if (notGames.Contains(e)) return null;
        var p = path?.ToLowerInvariant();
        if (p is not null)
            foreach (var (dir, name) in gameDeck)
                if (p.StartsWith(dir, StringComparison.Ordinal) && (userGames.Contains(e) || !NotGameParts.Any(e.Contains))) return name;
        if (userGames.Contains(e)) return friendly;
        if (p is null || NotGameParts.Any(e.Contains)) return null;
        foreach (var root in LibraryFolders)
        {
            var i = p.IndexOf(root, StringComparison.Ordinal);
            if (i < 0) continue;
            // the game's folder name ("…\steamapps\common\Hades\x64\Hades.exe" → "Hades"), as written on disk
            var rest = path![(i + root.Length)..];
            var folder = rest.Split('\\')[0];
            return folder.Length > 0 && rest.Contains('\\') ? folder : friendly;
        }
        return null;
    }

    // which programs are games, worked out once per program (until the settings or GameDeck's library change)
    private static readonly Dictionary<(string Exe, string? Path), string?> Known = [];
    private static (Settings, List<(string, string)>)? _knownFor;

    /// <summary>The game running now (the busiest, when several), from the programs list.</summary>
    private static (string Exe, string Name)? Running(IReadOnlyList<ProgramUse> programs, Settings settings)
    {
        var deck = GameDeckGames();
        if (_knownFor is not var (forSettings, forDeck) || forSettings != settings || forDeck != deck)
        {
            Known.Clear();
            _knownFor = (settings, deck);
        }
        (string, string)? best = null;
        var bestUse = -1.0;
        foreach (var p in programs)
        {
            if (!Known.TryGetValue((p.Exe, p.Path), out var name))
                Known[(p.Exe, p.Path)] = name = GameName(p.Exe, p.Path, p.Name, settings.GameExes, settings.NotGames, deck);
            if (name is null) continue;
            var use = p.Cpu + p.Gpu;
            if (use > bestUse) { best = (p.Exe.ToLowerInvariant(), name); bestUse = use; }
        }
        return best;
    }

    // ---------- sessions ----------

    /// <summary>A reading (UI thread): starts, adds to and ends sessions.</summary>
    public static void Step(Snapshot s, Settings settings)
    {
        if (!settings.GamesOn)
        {
            if (_current is not null) Finish(s.Time);
            _candidate = null;
            return;
        }
        var running = Running(Programs.Current, settings);
        if (_current is null)
        {
            if (running is not { } r) { _candidate = null; return; }
            if (_candidate != r.Exe) { _candidate = r.Exe; _candidateSince = s.Time; return; }
            if (s.Time - _candidateSince < StartAfter) return;
            _current = new GameSession { Game = r.Name, Exe = r.Exe, Start = _candidateSince, End = s.Time, Sensors = SessionSensors(s) };
            _look = Sensors.Look();
            _missingSince = default;
            Changed?.Invoke();
        }
        var game = _current;
        if (running is { } now && now.Exe == game.Exe) _missingSince = default;
        else if (Programs.Current.Any(p => p.Exe.Equals(game.Exe, StringComparison.OrdinalIgnoreCase))) _missingSince = default;
        else
        {
            if (_missingSince == default) _missingSince = s.Time;
            if (s.Time - _missingSince >= EndAfter) { Finish(_missingSince); return; }
        }
        game.End = s.Time;
        Add(game, s);
    }

    private static List<string> SessionSensors(Snapshot s)
    {
        var ids = new List<string?> { Picks.CpuTemp(s)?.Id, Picks.CpuLoad(s)?.Id };
        if (Picks.Gpus(s).FirstOrDefault() is { } g) { ids.Add(Picks.GpuTemp(s, g)?.Id); ids.Add(Picks.GpuLoad(s, g)?.Id); }
        return ids.OfType<string>().ToList();
    }

    /// <summary>The values a session keeps per reading.</summary>
    public static void Add(GameSession game, Snapshot s)
    {
        game.Add("cpuTemp", Picks.CpuTemp(s)?.Value);
        game.Add("cpuLoad", Picks.CpuLoad(s)?.Value);
        game.Add("cpuClock", Picks.CpuClock(s));
        game.Add("cpuPower", Picks.CpuPower(s)?.Value is > 0 and var cp ? cp : null);
        if ((Picks.DedicatedGpu(s) ?? Picks.Gpus(s).FirstOrDefault()) is { Asleep: false } gpu)
        {
            game.Add("gpuTemp", Picks.GpuTemp(s, gpu)?.Value);
            game.Add("gpuLoad", Picks.GpuLoad(s, gpu)?.Value);
            game.Add("gpuClock", Picks.GpuClock(s, gpu));
            game.Add("gpuPower", Picks.GpuPower(s, gpu)?.Value);
        }
        game.Add("ramLoad", Picks.RamLoad(s)?.Value);
    }

    private static void Finish(DateTime end)
    {
        var game = _current;
        _current = null;
        _candidate = null;
        _look?.Dispose();
        _look = null;
        if (game is null) return;
        game.End = end;
        if (game.Length >= Shortest)
        {
            game.Slowdowns = Slowdowns.Between(game.Start, game.End).Count;
            File.Change(list =>
            {
                list.Add(game);
                if (list.Count > 500) list.RemoveRange(0, list.Count - 500);
            });
        }
        Changed?.Invoke();
    }

    /// <summary>Ends the session going on (SenseDeck exits).</summary>
    public static void Stop()
    {
        if (_current is not null) Finish(DateTime.Now);
    }

    /// <summary>The sessions, newest first (with the one going on).</summary>
    public static List<GameSession> All()
    {
        var list = File.Use(l => l.ToList());
        if (_current is { } c) list.Add(c);
        return list.OrderByDescending(x => x.Start).ToList();
    }

    public static void Delete(GameSession g)
    {
        File.Change(l => l.RemoveAll(x => x.Start == g.Start && x.Exe == g.Exe));
        Changed?.Invoke();
    }
}
