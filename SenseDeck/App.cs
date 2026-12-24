using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using SenseDeck.Services;
using Forms = System.Windows.Forms;

using DeckUpdates;

// it can run as administrator: Windows' DLLs are never looked for next to the exe
[assembly: System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]

namespace SenseDeck;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (Admin.Harden(args)) return 0;
        Updater.Init("SenseDeck", Paths.Data, args, enabled: Environment.GetEnvironmentVariable("SENSEDECK_DATA") is not { Length: > 0 });

        if (args.Contains("--quit", StringComparer.OrdinalIgnoreCase)) { QuitRunning(); return 0; }

        // one SenseDeck per Windows user and data folder; a second start only brings the first one's window up. A SenseDeck running
        // as administrator owns a mutex this (not elevated) start isn't allowed to open: that also means "already running".
        var name = @"Local\SenseDeck-Running" + (Environment.GetEnvironmentVariable("SENSEDECK_DATA") is { Length: > 0 } data
            ? "-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(data.ToLowerInvariant())))[..12]
            : "");
        var mutex = Claim(name);
        // "--wait": started by "Restart as administrator", while the old SenseDeck is still closing
        for (var i = 0; mutex is null && i < 40 && args.Contains("--wait"); i++)
        {
            Thread.Sleep(250);
            mutex = Claim(name);
        }
        if (mutex is null)
        {
            RequestShow();
            return 0;
        }
        // CPU and RAM sensors need admin rights: ask Windows (a UAC prompt) unless that's turned off (Settings › System), it's a test copy or the user already said No
        if (!Sensors.IsAdmin && !Paths.TestCopy && Store.Current.AskAdmin && !args.Contains("--limited", StringComparer.OrdinalIgnoreCase))
        {
            mutex.ReleaseMutex();
            mutex.Dispose();
            if (Elevate(args)) return 0;
            mutex = Claim(name);
            if (mutex is null) { RequestShow(); return 0; }
        }
        try
        {
            new App(startHidden: args.Contains("--tray", StringComparer.OrdinalIgnoreCase)).Run();
        }
        finally
        {
            mutex.ReleaseMutex();
            mutex.Dispose();
        }
        return 0;
    }

    /// <summary>The single-instance mutex, or null when another SenseDeck holds it.</summary>
    private static Mutex? Claim(string name)
    {
        Mutex m;
        try { m = new Mutex(false, name); }
        catch (UnauthorizedAccessException) { return null; }
        try
        {
            if (m.WaitOne(0)) return m;
        }
        catch (AbandonedMutexException) { return m; }   // the last SenseDeck ended without letting go: it's ours now
        m.Dispose();
        return null;
    }

    private static void RequestShow()
    {
        try { File.WriteAllText(Paths.ShowRequest, DateTime.UtcNow.ToString("O")); }
        catch (Exception e) { Log.Write(e, "Show request"); }
    }

    /// <summary>"SenseDeck.exe --quit": asks the running SenseDeck to exit and waits up to 15 s for it to be gone.</summary>
    private static void QuitRunning()
    {
        var me = Environment.ProcessId;
        bool Running() => Process.GetProcessesByName("SenseDeck").Any(p => p.Id != me);
        if (!Running()) return;
        File.WriteAllText(Paths.QuitRequest, DateTime.UtcNow.ToString("O"));
        var until = DateTime.UtcNow.AddSeconds(15);
        while (Running() && DateTime.UtcNow < until) Thread.Sleep(200);
        try { File.Delete(Paths.QuitRequest); } catch { }
    }

    /// <summary>Starts SenseDeck again as administrator; false when the user said No (or it failed).</summary>
    public static bool Elevate(IEnumerable<string> args)
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, string.Join(" ", args.Where(a => a != "--limited").Select(a => "\"" + a + "\"")))
            {
                UseShellExecute = true,
                Verb = "runas"
            });
            return true;
        }
        catch (Win32Exception e)
        {
            if (e.NativeErrorCode != 1223) Log.Write(e, "Elevate");
            return false;
        }
    }
}

/// <summary>
/// SenseDeck: the PC's temperatures, loads, clocks, power and health, offline. A normal window that keeps running in the tray: the tray
/// icon shows a live temperature, alerts pop up when a limit is crossed, the overlay floats over other windows, history and logs go on.
/// </summary>
internal sealed class App(bool startHidden) : Application
{
    public static string VersionText =>
        Assembly.GetExecutingAssembly().GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.0.0";

    public new static App Current => (App)Application.Current;

    public static bool Limited => !Sensors.IsAdmin;

    private Forms.NotifyIcon? _tray;
    private Forms.ToolStripMenuItem? _overlayItem, _logItem;
    private readonly List<Forms.ToolStripMenuItem> _modeItems = [];
    private MainWindow? _window;
    private OverlayWindow? _overlay;
    private IDisposable? _windowLook, _overlayLook;
    private Hotkey? _hotkey;
    private FileSystemWatcher? _requests;
    private bool _exiting;
    private int _pending;
    private IntPtr _trayHandle;
    private string _trayKey = "";
    private DateOnly _pruned;
    private int _seedCheck;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/SenseDeck;component/Theme.xaml") });
        // a new version installs first (and restarts as it); otherwise the start goes on
        Updater.Start(this, e.Args, quiet: startHidden, then: Begin);
    }

    private void Begin()
    {
        Ui.DarkTextMenus();
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Write(args.Exception, "UI");
            args.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, args) => { Log.Write(args.Exception, "Task"); args.SetObserved(); };
        SessionEnding += (_, _) => { History.Flush(); Games.Stop(); BatteryLog.Save(); };

        // history and the CSV log on the sensors thread; everything else on the UI thread, never more than one reading queued
        Sensors.Updated += s =>
        {
            History.Add(s);
            CsvLog.Tick(s);
            if (Interlocked.Exchange(ref _pending, 1) == 0)
                Dispatcher.BeginInvoke(() => { Interlocked.Exchange(ref _pending, 0); OnReading(s); }, DispatcherPriority.Background);
        };
        Sensors.Start();
        Programs.Updated += BatteryLog.Programs;
        Programs.Start();
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerSource;
        if (Store.Current.LastWeekly == default) Store.Update(x => x.LastWeekly = DateTime.Now);
        _started = DateTime.Now;

        if (Sensors.IsAdmin && !Paths.TestCopy) _ = Task.Run(Services.Startup.Refresh);
        SettingsKit.Rights = new("The CPU's temperatures, clocks and power and the RAM's temperatures can only be read as administrator.",
            () => Store.Current.AskAdmin, on => Store.Update(x => x.AskAdmin = on), RestartAsAdmin);
        SettingsKit.BeforeUninstall = () => { if (Services.Startup.IsOn) Services.Startup.Set(false); };

        CreateTray();
        ApplyPowerMode();
        _hotkey = new Hotkey(ToggleOverlay);
        _hotkey.Set(Store.Current.OverlayKey);
        WatchRequests();
        if (!startHidden) ShowWindow();
        Updater.AfterStart(() => _window, quit: Quit);
        if (Store.Current.OverlayOn) SetOverlay(true);
    }

    private DateTime _started;
    private bool _weeklyBusy;
    private readonly HashSet<DateTime> _slowCarded = [];
    private readonly Dictionary<string, DateTime> _slowCardAt = [];

    /// <summary>The newer parts after every reading: battery, slowdowns, games, the stress test, health.</summary>
    private void Extras(Snapshot s, Settings settings)
    {
        BatteryLog.Step(s);
        Slowdowns.Step(s, BatteryLog.Discharging);
        if (settings.SlowdownAlerts)
            foreach (var a in new[] { Slowdowns.Detector.ActiveCpu, Slowdowns.Detector.ActiveGpu })
            {
                if (a is null || a.Length < TimeSpan.FromSeconds(30) || !_slowCarded.Add(a.Start)) continue;
                if (_slowCardAt.TryGetValue(a.Part, out var last) && DateTime.Now - last < TimeSpan.FromHours(1)) continue;
                if (Stress.Now != Stress.Phase.Idle) continue;   // expected during a stress test
                _slowCardAt[a.Part] = DateTime.Now;
                var part = a.Part == "CPU" ? "The CPU" : "The graphics card";
                var temp = a.PeakTemp > 0 ? Units.Format(LibreHardwareMonitor.Hardware.SensorType.Temperature, a.PeakTemp, settings.Fahrenheit) : null;
                var text = a.Reason == "hot"
                    ? $"It reached its temperature limit{(temp is null ? "" : " (" + temp + ")")} and is running slower to cool down. Since {a.Start:HH:mm}."
                    : $"A power limit{(a.Reason == "battery" ? " on battery" : "")} is holding it under full speed while it's busy. Since {a.Start:HH:mm}.";
                var sensor = a.Part == "CPU" ? Picks.CpuTemp(s)?.Id : Picks.Gpus(s).FirstOrDefault() is { } g ? Picks.GpuTemp(s, g)?.Id : null;
                AlertWindow.Notice("slow-" + a.Part, $"{part} is slowing down ({a.Why})", text, G.Speed, "Warn", () => ShowPage("graphs", sensor));
            }
        Games.Step(s, settings);
        Stress.Step(s);

        // health, once a day (from 2 minutes after start: the drives' SMART needs the sensors running)
        if (DateTime.Now - _started > TimeSpan.FromMinutes(2)) _ = CheckHealth(s, settings);
        if (!_weeklyBusy && HealthWatch.WeeklyDue(settings, DateTime.Now) && DateTime.Now - _started > TimeSpan.FromMinutes(3)) _ = Weekly(s);
    }

    private async Task CheckHealth(Snapshot s, Settings settings)
    {
        try
        {
            var warnings = await HealthWatch.Check(s);
            if (!settings.HealthWarnings) return;
            foreach (var w in warnings)
                AlertWindow.Notice("health-" + w.Key, w.Title, w.Text, G.Drive, w.Serious ? "Danger" : "Warn", () => ShowPage("system"));
        }
        catch (Exception e) { Log.Write(e, "Health check"); }
    }

    private async Task Weekly(Snapshot s)
    {
        _weeklyBusy = true;
        try
        {
            var now = DateTime.Now;
            Store.Update(x => x.LastWeekly = now);
            var week = await HealthWatch.Summarize(s, now.AddDays(-7), now);
            AlertWindow.Notice("weekly", "Your PC's week", HealthWatch.CardText(week, Store.Current.Fahrenheit), G.Week, "Accent", () => ShowPage("system"), sound: false);
        }
        catch (Exception e) { Log.Write(e, "Weekly summary"); }
        finally { _weeklyBusy = false; }
    }

    // ---------- power mode ----------

    private void OnPowerSource(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.StatusChange) Dispatcher.BeginInvoke(ApplyPowerMode);
    }

    /// <summary>Switches to the mode chosen for the power source in use (if one is chosen and it differs).</summary>
    public void ApplyPowerMode()
    {
        var wanted = PowerMode.Wanted(Store.Current, PowerMode.PluggedIn);
        if (wanted >= 0 && PowerMode.Current != wanted) PowerMode.Set(wanted);
        PowerModeChanged();
    }

    /// <summary>The mode changed: the tray menu's ticks follow.</summary>
    public void PowerModeChanged()
    {
        var now = PowerMode.Current;
        for (var i = 0; i < _modeItems.Count; i++) _modeItems[i].Checked = i == now;
    }

    /// <summary>After every reading: first-run defaults, alerts, the tray icon, the overlay, the window.</summary>
    private void OnReading(Snapshot s)
    {
        if (_exiting) return;
        var settings = Store.Current;
        // the first alerts, also for hardware that shows up later (drives need admin rights; a GPU may sleep at first)
        if (s.Sensors.Count > 0 && (!settings.AlertsSeeded || ++_seedCheck % 30 == 0)
            && Alerts.Defaults(s).Where(r => !settings.SeededAlerts.Contains(r.Sensor)).ToList() is var rules
            && (rules.Count > 0 || !settings.AlertsSeeded))
        {
            var overlay = Picks.DefaultOverlay(s);
            var graph = Picks.DefaultGraph(s);
            Store.Update(x =>
            {
                x.AlertsSeeded = true;
                x.Alerts.AddRange(rules);
                x.SeededAlerts.AddRange(rules.Select(r => r.Sensor));
                if (x.OverlaySensors.Count == 0) x.OverlaySensors = overlay;
                if (x.GraphSensors.Count == 0) x.GraphSensors = graph;
            });
        }
        foreach (var (rule, sensor, step) in Alerts.Check(s))
        {
            var value = Units.Format(sensor, sensor.Value);
            var name = sensor.LongLabel;
            if (step == AlertStep.Fire)
            {
                var title = name + (rule.Above ? (sensor.Type == LibreHardwareMonitor.Hardware.SensorType.Temperature ? " is hot" : " is high") : " is low");
                var text = $"{value} — {Alerts.Condition(rule, sensor.Type)}";
                Alerts.Add(new AlertEvent(s.Time, rule.Id, sensor.Id, title, text, false));
                AlertWindow.Show(rule.Id, title, text, sensor.Id);
            }
            else
            {
                Alerts.Add(new AlertEvent(s.Time, rule.Id, sensor.Id, name + " is back to normal", value, true));
                AlertWindow.Cleared(rule.Id);
            }
        }
        Extras(s, settings);
        UpdateTray(s);
        _overlay?.Show(s);
        if (_window is { IsVisible: true }) _window.OnReading(s);

        var today = DateOnly.FromDateTime(s.Time);
        if (_pruned != today)
        {
            _pruned = today;
            var days = settings.HistoryDays;
            Task.Run(() => History.Prune(days));
        }
    }

    // ---------- the window ----------

    public void ShowWindow()
    {
        if (_exiting) return;
        if (_window is null)
        {
            _window = new MainWindow();
            _window.Closing += (_, args) =>
            {
                if (_exiting) return;
                if (!Store.Current.CloseToTray)
                {
                    // let this close finish, then exit
                    Dispatcher.BeginInvoke(Quit);
                    return;
                }
                // the window really closes (its memory is freed); SenseDeck stays in the tray and makes a new one when opened
                Dispatcher.BeginInvoke(() => { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); }, DispatcherPriority.ApplicationIdle);
                if (!Store.Current.ToldAboutTray)
                {
                    Store.Update(x => x.ToldAboutTray = true);
                    _tray?.ShowBalloonTip(4000, "SenseDeck is still running",
                        "It keeps watching the sensors from the tray (history, alerts, overlay). Right-click the icon to exit.", Forms.ToolTipIcon.None);
                }
            };
            _window.IsVisibleChanged += (_, _) =>
            {
                _windowLook?.Dispose();
                _windowLook = _window?.IsVisible == true ? Sensors.Look() : null;
            };
            _window.Closed += (_, _) =>
            {
                _windowLook?.Dispose();
                _windowLook = null;
                _window = null;
            };
        }
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    /// <summary>Opens the window on a page ("overview", "sensors", "graphs", "alerts", "system", "settings").</summary>
    public void ShowPage(string page, string? sensor = null)
    {
        ShowWindow();
        _window?.Go(page, sensor);
    }

    // ---------- the overlay ----------

    public bool OverlayShowing => _overlay is not null;

    public void ToggleOverlay() => SetOverlay(_overlay is null);

    public void SetOverlay(bool on)
    {
        if (on && _overlay is null)
        {
            _overlay = new OverlayWindow();
            _overlayLook = Sensors.Look();
            if (Sensors.Ready) _overlay.Show(Sensors.Current);
        }
        else if (!on && _overlay is not null)
        {
            _overlay.Close();
            _overlay = null;
            _overlayLook?.Dispose();
            _overlayLook = null;
        }
        if (Store.Current.OverlayOn != on) Store.Update(x => x.OverlayOn = on);
        if (_overlayItem is not null) _overlayItem.Checked = on;
        _window?.OverlayChanged();
    }

    /// <summary>The overlay's look or sensors changed: draw it again.</summary>
    public void RefreshOverlay()
    {
        if (_overlay is null) return;
        _overlay.Rebuild();
        if (Sensors.Ready) _overlay.Show(Sensors.Current);
    }

    public bool SetOverlayKey(string name)
    {
        Store.Update(x => x.OverlayKey = name);
        return _hotkey?.Set(name) ?? false;
    }

    // ---------- the tray ----------

    private void CreateTray()
    {
        var menu = new Forms.ContextMenuStrip();
        TrayMenu.Style(menu);
        menu.Items.Add(TrayMenu.Item("Open SenseDeck", TrayMenu.OpenGlyph, (_, _) => ShowWindow()));
        _overlayItem = TrayMenu.Item("Show the overlay", TrayMenu.OverlayGlyph, (_, _) => ToggleOverlay(), Store.Current.OverlayOn);
        menu.Items.Add(_overlayItem);
        _logItem = TrayMenu.Item("Log to CSV", TrayMenu.LogGlyph, (_, _) => SetLogging(!Store.Current.LogOn), Store.Current.LogOn);
        menu.Items.Add(_logItem);
        menu.Items.Add(TrayMenu.Item("Reset lowest / highest", TrayMenu.ResetGlyph, (_, _) => Sensors.ResetStats()));
        menu.Items.Add(TrayMenu.Separator());
        string[] modeGlyphs = [G.Battery, G.Speed, G.Power];
        for (var i = 0; i < PowerMode.Names.Length; i++)
        {
            var mode = i;
            var item = TrayMenu.Item(PowerMode.Names[i], modeGlyphs[i], (_, _) => { PowerMode.Set(mode); PowerModeChanged(); });
            _modeItems.Add(item);
            menu.Items.Add(item);
        }
        menu.Opening += (_, _) => PowerModeChanged();
        menu.Items.Add(TrayMenu.Separator());
        menu.Items.Add(TrayMenu.Item("Exit", TrayMenu.ExitGlyph, (_, _) => Quit()));
        TrayMenu.Fit(menu);
        _tray = new Forms.NotifyIcon
        {
            Icon = PlainIcon(),
            Text = "SenseDeck",
            ContextMenuStrip = menu,
            Visible = true
        };
        _tray.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left) ShowWindow();
        };
        _tray.BalloonTipClicked += (_, _) => ShowWindow();
    }

    private System.Drawing.Icon PlainIcon()
    {
        var stream = GetResourceStream(new Uri("pack://application:,,,/Assets/icon.ico"))!.Stream;
        return new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize);
    }

    public void SetLogging(bool on)
    {
        Store.Update(x => x.LogOn = on);
        if (_logItem is not null) _logItem.Checked = on;
        _window?.LoggingChanged();
    }

    /// <summary>The tray icon (a live value when chosen) and its tooltip (CPU, GPU, RAM at a glance).</summary>
    public void UpdateTray(Snapshot s)
    {
        if (_tray is null) return;
        var settings = Store.Current;
        var sensor = settings.TraySensor switch
        {
            null => Picks.CpuTemp(s) is { Value: not null } temp ? temp : Picks.CpuLoad(s),
            "" => null,
            var id => s.Find(id)
        };
        var text = sensor?.Value is { } v ? TrayIcon.Short(sensor.Type, v, settings.Fahrenheit) : "";
        var level = sensor is null ? 0 : Picks.Level(sensor.Type, sensor.Value);
        var key = text + "|" + level;
        if (key != _trayKey)
        {
            _trayKey = key;
            var old = _trayHandle;
            if (text.Length > 0)
            {
                var (icon, handle) = TrayIcon.Render(text, level, Forms.SystemInformation.SmallIconSize.Width);
                _tray.Icon = icon;
                _trayHandle = handle;
            }
            else
            {
                _tray.Icon = PlainIcon();
                _trayHandle = IntPtr.Zero;
            }
            if (old != IntPtr.Zero) Native.DestroyIcon(old);
        }

        var lines = new List<string> { "SenseDeck" };
        string Line(string name, SensorView? temp, SensorView? load) =>
            name + " " + string.Join(" · ", new[] { temp is null ? null : Units.Format(temp, temp.Value), load is null ? null : Units.Format(load, load.Value) }.Where(x => !string.IsNullOrEmpty(x)));
        if (Picks.Cpu(s) is not null) lines.Add(Line("CPU", Picks.CpuTemp(s), Picks.CpuLoad(s)));
        if (Picks.Gpus(s).FirstOrDefault() is { } g)
            lines.Add(g.Asleep ? "GPU asleep" : Line("GPU", Picks.GpuTemp(s, g), Picks.GpuLoad(s, g)));
        if (Picks.RamLoad(s) is { } ram) lines.Add("RAM " + Units.Format(ram, ram.Value));
        if (s.Hardware.FirstOrDefault(h => h.Group == Group.Battery) is { } bat && Picks.BatteryCharge(s, bat) is { } charge)
            lines.Add("Battery " + Units.Format(charge, charge.Value));
        var tip = string.Join("\n", lines.Where(l => l.Trim().Length > 4));
        _tray.Text = tip.Length > 127 ? tip[..126] + "…" : tip;
    }

    /// <summary>A second start leaves show.request, "--quit" leaves quit.request.</summary>
    private void WatchRequests()
    {
        try
        {
            try { File.Delete(Paths.QuitRequest); } catch { }
            try { File.Delete(Paths.ShowRequest); } catch { }
            _requests = new FileSystemWatcher(Paths.Data, "*.request") { EnableRaisingEvents = true };
            void Seen(object _, FileSystemEventArgs e) => Dispatcher.BeginInvoke(() =>
            {
                if (_exiting) return;
                if (string.Equals(e.FullPath, Paths.QuitRequest, StringComparison.OrdinalIgnoreCase)) Quit();
                else if (string.Equals(e.FullPath, Paths.ShowRequest, StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(Paths.ShowRequest); } catch { }
                    ShowWindow();
                }
            });
            _requests.Created += Seen;
            _requests.Changed += Seen;
        }
        catch (Exception e) { Log.Write(e, "Request watcher"); }
    }

    /// <summary>Starts again as administrator (the user is asked), then this one exits.</summary>
    public void RestartAsAdmin()
    {
        if (Paths.TestCopy) return;   // (it would come back as the real one)
        // the new one waits ("--wait") until this one has let go of the single-instance mutex
        if (!Program.Elevate(["--wait"])) return;
        Quit();
    }

    public void Quit()
    {
        if (_tray is null) return;
        _exiting = true;
        Cleanup();
        _window?.Close();
        Shutdown();
    }

    private void Cleanup()
    {
        _hotkey?.Dispose();
        _hotkey = null;
        _requests?.Dispose();
        _overlay?.Close();
        _overlay = null;
        Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerSource;
        Stress.Abort();
        Games.Stop();
        BatteryLog.Save();
        Programs.Stop();
        AlertWindow.CloseAll();
        Sensors.Stop();
        History.Flush();
        if (_tray is not null)
        {
            _tray.Visible = false;
            _tray.Dispose();
            _tray = null;
        }
    }

    /// <summary>Gives a window Windows' dark title bar.</summary>
    public static void DarkTitleBar(Window window) =>
        window.SourceInitialized += (_, _) => Native.DarkTitleBar(new System.Windows.Interop.WindowInteropHelper(window).Handle);
}
