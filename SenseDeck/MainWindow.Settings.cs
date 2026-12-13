using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using SenseDeck.Services;
using K = DeckUpdates.SettingsKit;

namespace SenseDeck;

internal sealed partial class MainWindow
{
    /// <summary>The settings window (the same in every Deck app).</summary>
    public void ShowSettings() => K.Show(this, null,
        new DeckUpdates.SettingsSection("General", "\uE713", GeneralSettings),
        new DeckUpdates.SettingsSection("Sensors", "\uE9D9", SensorSettings),
        new DeckUpdates.SettingsSection("Power", "\uE945", PowerSettings),
        new DeckUpdates.SettingsSection("Games and health", "\uE7FC", GamesSettings),
        new DeckUpdates.SettingsSection("Overlay", "\uE7F4", OverlaySettings),
        new DeckUpdates.SettingsSection("Logging", "\uE9F9", LogSettings));

    private UIElement GeneralSettings()
    {
        var s = Store.Current;
        var stack = new StackPanel();

        // running
        var running = new StackPanel();
        var startup = new CheckBox { Content = "Start with Windows, in the tray", Style = Ui.S("Switch"), IsEnabled = false };
        Ui.AutomationName(startup, "Start with Windows");
        running.Children.Add(startup);
        if (App.Limited) running.Children.Add(Ui.Muted("Needs SenseDeck running as administrator (it starts with the highest rights, so there's no UAC prompt at every start).", 12, new Thickness(0, 4, 0, 0)));
        else
            _ = Task.Run(() => Services.Startup.IsOn).ContinueWith(t => Dispatcher.Invoke(() =>
            {
                // the state first, then the handlers (so showing it doesn't change it)
                startup.IsChecked = t.Result;
                startup.IsEnabled = !Paths.TestCopy;
                void Changed(bool on)
                {
                    var error = Services.Startup.Set(on, Environment.ProcessPath!);
                    if (error is not null) Dialog.Tell(K.Open ?? this, "Couldn't change it", error);
                }
                startup.Checked += (_, _) => Changed(true);
                startup.Unchecked += (_, _) => Changed(false);
            }));
        var tray = Ui.Switch("Closing the window keeps SenseDeck running in the tray", s.CloseToTray, on => Store.Update(x => x.CloseToTray = on));
        tray.Margin = new Thickness(0, 10, 0, 0);
        running.Children.Add(tray);
        stack.Children.Add(K.Card("Running", "In the tray SenseDeck keeps the history, the alerts, the overlay and the log going.", running));

        // about
        var about = new StackPanel();
        about.Children.Add(Ui.Muted($"SenseDeck {App.VersionText} · offline, nothing leaves this PC", 13));
        about.Children.Add(Ui.Muted("Sensors: LibreHardwareMonitor " + (typeof(LibreHardwareMonitor.Hardware.Computer).Assembly.GetName().Version?.ToString(3) ?? ""), 13, new Thickness(0, 4, 0, 0)));
        about.Children.Add(Ui.Muted("PawnIO driver: " + (Sensors.HasDriver ? "installed" : "not installed (CPU and RAM sensors need it; pawnio.eu)"), 13, new Thickness(0, 4, 0, 0)));
        about.Children.Add(Ui.Muted("Running as administrator: " + (App.Limited ? "no" : "yes"), 13, new Thickness(0, 4, 0, 0)));
        stack.Children.Add(K.Card("About", "", about));
        return stack;
    }

    private UIElement SensorSettings()
    {
        var s = Store.Current;
        var stack = new StackPanel();

        // readings
        var readings = new StackPanel();
        readings.Children.Add(Ui.Label("Read the sensors in the background every", 0));
        int[] every = [1, 2, 5, 10];
        readings.Children.Add(Ui.Choices("every", every.Select(e => e + " s").ToList(), Math.Max(0, Array.IndexOf(every, s.BackgroundSeconds)), i => Store.Update(x => x.BackgroundSeconds = every[i]), "Background"));
        readings.Children.Add(Ui.Muted("While the window or the overlay shows, it's every second.", 12, new Thickness(0, 0, 0, 0)));
        readings.Children.Add(Ui.Label("Temperatures in"));
        readings.Children.Add(Ui.Choices("unit", ["°C", "°F"], s.Fahrenheit ? 1 : 0, i =>
        {
            Store.Update(x => x.Fahrenheit = i == 1);
            App.Current.RefreshOverlay();
        }, "Unit"));
        var sleep = Ui.Switch("Let the graphics card sleep", s.LetGpuSleep, on => Store.Update(x => x.LetGpuSleep = on));
        sleep.Margin = new Thickness(0, 12, 0, 0);
        readings.Children.Add(sleep);
        readings.Children.Add(Ui.Muted("On a laptop the NVIDIA or AMD card sleeps when nothing uses it. Reading it would wake it and cost battery (about 30 W on this kind of card), so a sleeping card shows as asleep.", 12, new Thickness(0, 4, 0, 0)));
        stack.Children.Add(K.Card("Readings", "", readings));

        // tray icon
        var trayPanel = new StackPanel();
        var traySensor = s.TraySensor switch { null => "the CPU temperature", "" => "SenseDeck's own icon (no value)", var id => Sensors.Current.Find(id)?.LongLabel ?? id };
        trayPanel.Children.Add(Ui.Muted("Shows: " + traySensor, 13, new Thickness(0, 0, 0, 10)));
        var trayButtons = new WrapPanel();
        trayButtons.Children.Add(Ui.Button(G.Tray, "Pick a sensor…", () =>
        {
            var picked = SensorPicker.PickOne(K.Open ?? this, "Tray icon", "The tray icon shows this sensor's value. Orange when warm or busy, red when hot or full.", Store.Current.TraySensor);
            if (picked is null) return;
            Store.Update(x => x.TraySensor = picked.Length == 0 ? "" : picked);
            if (Sensors.Ready) App.Current.UpdateTray(Sensors.Current);
            K.Refresh();
        }));
        var cpu = Ui.Button(G.Cpu, "CPU temperature", () =>
        {
            Store.Update(x => x.TraySensor = null);
            if (Sensors.Ready) App.Current.UpdateTray(Sensors.Current);
            K.Refresh();
        });
        cpu.Margin = new Thickness(8, 0, 0, 0);
        trayButtons.Children.Add(cpu);
        var plain = Ui.Button(G.Close, "No value", () =>
        {
            Store.Update(x => x.TraySensor = "");
            if (Sensors.Ready) App.Current.UpdateTray(Sensors.Current);
            K.Refresh();
        });
        plain.Margin = new Thickness(8, 0, 0, 0);
        trayButtons.Children.Add(plain);
        trayPanel.Children.Add(trayButtons);
        stack.Children.Add(K.Card("Tray icon", "Hover the icon for CPU, GPU, RAM and battery at a glance.", trayPanel));

        return stack;
    }

    private UIElement PowerSettings()
    {
        var s = Store.Current;
        var stack = new StackPanel();

        // power mode
        var power = new StackPanel();
        var mode = PowerMode.Current;
        power.Children.Add(Ui.Muted("Now: " + (mode >= 0 ? PowerMode.Names[mode] : "not known") + (PowerMode.PluggedIn ? ", plugged in" : ", on battery"), 13, new Thickness(0, 0, 0, 4)));
        power.Children.Add(Ui.Choices("modenow", PowerMode.Names, mode, i =>
        {
            if (!PowerMode.Set(i)) Dialog.Tell(K.Open ?? this, "Couldn't change it", "Windows didn't take the power mode. It only works on the Balanced power plan.");
            App.Current.PowerModeChanged();
            K.Refresh();
        }, "Power mode now"));
        string[] auto = ["Leave it", .. PowerMode.Names];
        power.Children.Add(Ui.Label("When plugged in, switch to"));
        power.Children.Add(Ui.Choices("modeac", auto, s.PowerOnAc + 1, i => { Store.Update(x => x.PowerOnAc = i - 1); App.Current.ApplyPowerMode(); }, "When plugged in"));
        power.Children.Add(Ui.Label("On battery, switch to"));
        power.Children.Add(Ui.Choices("modedc", auto, s.PowerOnBattery + 1, i => { Store.Update(x => x.PowerOnBattery = i - 1); App.Current.ApplyPowerMode(); }, "On battery"));
        power.Children.Add(Ui.Muted("Switched at the moment the charger goes in or out (and when SenseDeck starts). Also in the tray icon's menu." +
            (PowerMode.OnBalancedPlan ? "" : " The power plan in use isn't Balanced, so Windows may ignore these modes."), 12, new Thickness(0, 6, 0, 0)));
        stack.Children.Add(K.Card("Power mode", "Windows' own modes, as in Settings › System › Power.", power));

        return stack;
    }

    private UIElement GamesSettings()
    {
        var s = Store.Current;
        var stack = new StackPanel();

        // games
        var games = new StackPanel();
        games.Children.Add(Ui.Switch("Record game sessions", s.GamesOn, on => Store.Update(x => x.GamesOn = on)));
        games.Children.Add(Ui.Muted("A game = a program from a Steam, Epic, GOG, Xbox, EA, Ubisoft or Riot games folder, a game in GameDeck's library, or one you count as a game (Games page). While one runs the sensors are read every second.", 12, new Thickness(0, 4, 0, 0)));
        stack.Children.Add(K.Card("Games", "", games));

        // health
        var health = new StackPanel();
        health.Children.Add(Ui.Switch("A card when a drive or the battery gets worse", s.HealthWarnings, on => Store.Update(x => x.HealthWarnings = on)));
        health.Children.Add(Ui.Muted("Checked once a day: a drive's life left passing a 5 % step, new errors or bad sectors, a critical warning; the battery passing 50, 40, 30 or 20 % of new.", 12, new Thickness(0, 4, 0, 10)));
        health.Children.Add(Ui.Switch("A summary of the week, once a week", s.WeeklySummary, on => Store.Update(x => x.WeeklySummary = on)));
        health.Children.Add(Ui.Muted("Temperatures, slowdowns, alerts, problems in Windows' log, games, drive and battery health. Also on the System and health page.", 12, new Thickness(0, 4, 0, 0)));
        stack.Children.Add(K.Card("Health", "", health));

        return stack;
    }

    private UIElement OverlaySettings()
    {
        var s = Store.Current;
        var stack = new StackPanel();

        // overlay
        var overlay = new StackPanel();
        overlay.Children.Add(Ui.Switch("Show the overlay", App.Current.OverlayShowing, on => App.Current.SetOverlay(on)));
        var pick = Ui.Button(G.Sensors, $"Sensors… ({s.OverlaySensors.Count})", () =>
        {
            var picked = SensorPicker.Pick(K.Open ?? this, "Overlay", "Shown in the overlay, in this order (the order you tick them).", Store.Current.OverlaySensors, 12);
            if (picked is null) return;
            Store.Update(x => x.OverlaySensors = picked);
            App.Current.RefreshOverlay();
            K.Refresh();
        });
        pick.HorizontalAlignment = HorizontalAlignment.Left;
        pick.Margin = new Thickness(0, 12, 0, 0);
        overlay.Children.Add(pick);
        overlay.Children.Add(Ui.Label("Corner"));
        overlay.Children.Add(Ui.Choices("corner", ["Top left", "Top right", "Bottom left", "Bottom right"], Math.Clamp(s.OverlayCorner, 0, 3), i =>
        {
            Store.Update(x => x.OverlayCorner = i);
            App.Current.RefreshOverlay();
        }, "Corner"));
        overlay.Children.Add(Ui.Label("Size"));
        double[] sizes = [11, 13, 16, 20];
        overlay.Children.Add(Ui.Choices("size", ["Small", "Medium", "Large", "Huge"], Math.Max(0, Array.IndexOf(sizes, s.OverlaySize)), i =>
        {
            Store.Update(x => x.OverlaySize = sizes[i]);
            App.Current.RefreshOverlay();
        }, "Size"));
        overlay.Children.Add(Ui.Label("Background"));
        double[] opacities = [0.4, 0.6, 0.8, 1];
        overlay.Children.Add(Ui.Choices("opacity", ["40 %", "60 %", "80 %", "Solid"], Math.Max(0, Array.IndexOf(opacities, s.OverlayOpacity)), i =>
        {
            Store.Update(x => x.OverlayOpacity = opacities[i]);
            App.Current.RefreshOverlay();
        }, "Background"));
        overlay.Children.Add(Ui.Label("Show or hide it from anywhere with"));
        var keys = Hotkey.Choices.Select(c => c.Name).ToList();
        var keyNote = Ui.Muted("", 12);
        overlay.Children.Add(Ui.Choices("key", keys, Math.Max(0, keys.IndexOf(s.OverlayKey)), i =>
        {
            keyNote.Text = App.Current.SetOverlayKey(keys[i]) ? "" : keys[i] + " is taken by another app: pick another.";
        }, "Hotkey"));
        overlay.Children.Add(keyNote);
        stack.Children.Add(K.Card("Overlay", "A small box over every window (games too, in windowed or borderless mode; not in exclusive full screen). Clicks go through it.", overlay));

        return stack;
    }

    private UIElement LogSettings()
    {
        var s = Store.Current;
        var stack = new StackPanel();

        // logging
        var log = new StackPanel();
        log.Children.Add(Ui.Switch("Log to CSV files", s.LogOn, on => App.Current.SetLogging(on)));
        log.Children.Add(Ui.Label("A row every"));
        int[] logEvery = [1, 5, 10, 30, 60];
        log.Children.Add(Ui.Choices("logevery", logEvery.Select(e => e + " s").ToList(), Math.Max(0, Array.IndexOf(logEvery, s.LogSeconds)), i => Store.Update(x => x.LogSeconds = logEvery[i]), "Log every"));
        log.Children.Add(Ui.Label("With"));
        log.Children.Add(Ui.Choices("logwhat", ["The main sensors", "Every sensor"], s.LogAll ? 1 : 0, i => Store.Update(x => x.LogAll = i == 1), "Log what"));
        log.Children.Add(Ui.Label("In"));
        var folder = new DockPanel();
        var folderButtons = new StackPanel { Orientation = Orientation.Horizontal };
        folderButtons.Children.Add(Ui.Button(G.Folder, "Change…", () =>
        {
            var d = new Microsoft.Win32.OpenFolderDialog { InitialDirectory = Store.Current.LogFolderOrDefault };
            if (d.ShowDialog(K.Open ?? this) != true) return;
            Store.Update(x => x.LogFolder = d.FolderName);
            K.Refresh();
        }));
        var open = Ui.Button(G.Folder, "Open", () => OpenFolder(Store.Current.LogFolderOrDefault));
        open.Margin = new Thickness(8, 0, 0, 0);
        folderButtons.Children.Add(open);
        DockPanel.SetDock(folderButtons, Dock.Right);
        folder.Children.Add(folderButtons);
        folder.Children.Add(new TextBlock { Text = s.LogFolderOrDefault, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 12, 0) });
        log.Children.Add(folder);
        stack.Children.Add(K.Card("Logging", "One file a day (\"SenseDeck 2026-12-11.csv\"), opens in Excel. A new file starts when the sensors change.", log));

        // history
        var history = new StackPanel();
        int[] days = [7, 30, 90, 365];
        history.Children.Add(Ui.Label("Keep the minute-by-minute history for", 0));
        history.Children.Add(Ui.Choices("days", ["7 days", "30 days", "90 days", "A year"], Math.Max(0, Array.IndexOf(days, s.HistoryDays)), i =>
        {
            Store.Update(x => x.HistoryDays = days[i]);
            Task.Run(() => History.Prune(days[i]));
        }, "Keep"));
        history.Children.Add(Ui.Muted($"It takes {Units.Bytes(History.Size())} now (about 1 MB a day).", 12, new Thickness(0, 0, 0, 10)));
        var dataFolder = Ui.Button(G.Folder, "Open SenseDeck's folder", () => OpenFolder(Paths.Data));
        dataFolder.HorizontalAlignment = HorizontalAlignment.Left;
        history.Children.Add(dataFolder);
        stack.Children.Add(K.Card("History", "The Graphs page's longer ranges come from it.", history));

        return stack;
    }

    private static void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + path + "\"") { UseShellExecute = true });
        }
        catch (Exception e) { Log.Write(e, "Open folder"); }
    }
}
