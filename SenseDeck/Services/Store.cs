using System.IO;
using System.Text.Json;

namespace SenseDeck.Services;

/// <summary>Where SenseDeck keeps its things: %AppData%\SenseDeck (SENSEDECK_DATA moves it, for a test copy).</summary>
internal static class Paths
{
    public static bool TestCopy => Environment.GetEnvironmentVariable("SENSEDECK_DATA") is { Length: > 0 };

    public static string Data
    {
        get
        {
            var dir = Environment.GetEnvironmentVariable("SENSEDECK_DATA") is { Length: > 0 } custom
                ? custom
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SenseDeck");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string Settings => Path.Combine(Data, "settings.json");
    public static string ErrorLog => Path.Combine(Data, "error.log");
    public static string AlertLog => Path.Combine(Data, "alerts.json");

    /// <summary>A minute-by-minute history per day (min, average, max of the main sensors).</summary>
    public static string History => Path.Combine(Data, "History");

    /// <summary>"SenseDeck.exe --quit" and a second start leave these for the running SenseDeck.</summary>
    public static string QuitRequest => Path.Combine(Data, "quit.request");
    public static string ShowRequest => Path.Combine(Data, "show.request");

    public static string DefaultLogFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "SenseDeck logs");
}

/// <summary>error.log in the data folder (kept under 1 MB).</summary>
internal static class Log
{
    private static readonly object Gate = new();

    public static void Write(Exception e, string where) => Write($"{where}: {e}");

    public static void Write(string text)
    {
        try
        {
            lock (Gate)
            {
                var file = Paths.ErrorLog;
                if (File.Exists(file) && new FileInfo(file).Length > 1_000_000) File.Delete(file);
                File.AppendAllText(file, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {text}{Environment.NewLine}");
            }
        }
        catch { }
    }
}

/// <summary>A limit on one sensor: a card (and a sound) when it's crossed for long enough.</summary>
internal sealed class AlertRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Sensor { get; set; } = "";
    /// <summary>The sensor's name when the rule was made (shown while the sensor isn't there, e.g. the GPU sleeping).</summary>
    public string SensorName { get; set; } = "";
    public bool Above { get; set; } = true;
    /// <summary>In the sensor's own unit (temperatures in °C, whatever is shown).</summary>
    public double Limit { get; set; }
    /// <summary>How long it must stay past the limit first.</summary>
    public int Seconds { get; set; } = 10;
    public bool On { get; set; } = true;
}

/// <summary>SenseDeck's settings.</summary>
internal sealed class Settings
{
    /// <summary>Ask Windows for administrator rights at every start (the CPU and RAM sensors need them).</summary>
    public bool AskAdmin { get; set; } = true;
    public double Width { get; set; } = 1180;
    public double Height { get; set; } = 780;
    public bool Maximized { get; set; }

    /// <summary>Closing the window keeps SenseDeck running in the tray (history, alerts, overlay); off = closing exits.</summary>
    public bool CloseToTray { get; set; } = true;
    public bool ToldAboutTray { get; set; }

    /// <summary>Seconds between readings while nobody looks (the window or overlay showing = every second).</summary>
    public int BackgroundSeconds { get; set; } = 2;
    public bool Fahrenheit { get; set; }
    /// <summary>Also list the sensors that are hidden by default (limits, distances to TjMax, timings, …).</summary>
    public bool ShowAllSensors { get; set; }
    /// <summary>A laptop's sleeping NVIDIA/AMD graphics card isn't woken up to be read (it would use power).</summary>
    public bool LetGpuSleep { get; set; } = true;

    /// <summary>The tray icon shows this sensor's value (null = the CPU temperature, "" = the plain icon).</summary>
    public string? TraySensor { get; set; }

    public bool OverlayOn { get; set; }
    public List<string> OverlaySensors { get; set; } = [];
    /// <summary>0 top left, 1 top right, 2 bottom left, 3 bottom right.</summary>
    public int OverlayCorner { get; set; } = 1;
    public double OverlaySize { get; set; } = 13;
    public double OverlayOpacity { get; set; } = 0.8;
    public string OverlayKey { get; set; } = "Ctrl+Alt+O";

    public List<string> GraphSensors { get; set; } = [];
    public int GraphRange { get; set; } = 1;

    public List<AlertRule> Alerts { get; set; } = [];
    public bool AlertsSeeded { get; set; }
    /// <summary>The sensors a first alert was already made for (deleting it won't bring it back).</summary>
    public List<string> SeededAlerts { get; set; } = [];
    public bool AlertSound { get; set; } = true;

    public bool LogOn { get; set; }
    public int LogSeconds { get; set; } = 5;
    public bool LogAll { get; set; }
    public string LogFolder { get; set; } = "";

    public int HistoryDays { get; set; } = 30;

    /// <summary>Windows' power mode to switch to when plugged in / on battery (-1 = leave it; 0 best efficiency, 1 balanced, 2 best performance).</summary>
    public int PowerOnAc { get; set; } = -1;
    public int PowerOnBattery { get; set; } = -1;

    /// <summary>A card when the CPU or GPU slows itself down for a while (too hot, power limit).</summary>
    public bool SlowdownAlerts { get; set; } = true;

    /// <summary>Game sessions are recorded on their own.</summary>
    public bool GamesOn { get; set; } = true;
    /// <summary>Programs (exe names, lower case) the user counts as games, and ones that aren't games after all.</summary>
    public List<string> GameExes { get; set; } = [];
    public List<string> NotGames { get; set; } = [];

    /// <summary>A card when a drive's or the battery's health gets worse, and a weekly summary.</summary>
    public bool HealthWarnings { get; set; } = true;
    public bool WeeklySummary { get; set; } = true;
    public DateTime LastWeekly { get; set; }

    public bool StressCpu { get; set; } = true;
    public bool StressGpu { get; set; }
    public int StressMinutes { get; set; } = 5;

    /// <summary>The user's own names for sensors (by sensor id).</summary>
    public Dictionary<string, string> Names { get; set; } = [];
    /// <summary>Sensors the user hid from the lists.</summary>
    public List<string> Hidden { get; set; } = [];

    public string LogFolderOrDefault => string.IsNullOrWhiteSpace(LogFolder) ? Paths.DefaultLogFolder : LogFolder;
}

internal static class Store
{
    private static readonly object Gate = new();
    private static volatile Settings? _current;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>The settings now (a new object after every change: keep a reference for one consistent read).</summary>
    public static Settings Current
    {
        get
        {
            if (_current is { } s) return s;
            lock (Gate) return _current ??= Load();
        }
    }

    public static event Action? Changed;

    private static Settings Load()
    {
        try
        {
            if (File.Exists(Paths.Settings))
                return DeckUpdates.SafeFile.Load(Paths.Settings, f => JsonSerializer.Deserialize<Settings>(File.ReadAllText(f))) ?? new Settings();
        }
        catch (Exception e) { Log.Write(e, "Settings"); }
        return new Settings();
    }

    /// <summary>Changes the settings and saves them.</summary>
    public static void Update(Action<Settings> change)
    {
        lock (Gate)
        {
            // a copy, so readers on other threads never see a half-made change
            var copy = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(Current, Json), Json) ?? new Settings();
            change(copy);
            try
            {
                var tmp = Paths.Settings + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(copy, Json));
                File.Move(tmp, Paths.Settings, true);
            }
            catch (Exception e) { Log.Write(e, "Save settings"); }
            _current = copy;
        }
        Changed?.Invoke();
    }
}

/// <summary>A JSON file in the data folder, read once and saved whole (atomically) after changes.</summary>
internal sealed class JsonFile<T>(string name) where T : class, new()
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    private readonly object _gate = new();
    private T? _value;

    public string FilePath => Path.Combine(Paths.Data, name);

    /// <summary>Reads or changes the value under the file's lock; changes are saved.</summary>
    public TResult Use<TResult>(Func<T, TResult> work, bool save = false)
    {
        lock (_gate)
        {
            _value ??= Load();
            var result = work(_value);
            if (save) Save();
            return result;
        }
    }

    public void Change(Action<T> change) => Use(v => { change(v); return 0; }, save: true);

    private T Load()
    {
        try
        {
            if (File.Exists(FilePath)) return DeckUpdates.SafeFile.Load(FilePath, f => JsonSerializer.Deserialize<T>(File.ReadAllText(f))) ?? new T();
        }
        catch (Exception e) { Log.Write(e, name); }
        return new T();
    }

    private void Save()
    {
        try
        {
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_value, Json));
            File.Move(tmp, FilePath, true);
        }
        catch (Exception e) { Log.Write(e, "Save " + name); }
    }
}
