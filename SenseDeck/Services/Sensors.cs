using System.Collections.Concurrent;
using System.Net.NetworkInformation;
using System.Security.Principal;
using LibreHardwareMonitor.Hardware;
using Microsoft.Win32;

namespace SenseDeck.Services;

/// <summary>Which sensors are hidden by default and which are kept in the long-term history (pure, tested).</summary>
internal static class SensorRules
{
    public static Group GroupOf(HardwareType t) => t switch
    {
        HardwareType.Cpu => Group.Cpu,
        HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => Group.Gpu,
        HardwareType.Memory => Group.Memory,
        HardwareType.Storage => Group.Drive,
        HardwareType.Battery => Group.Battery,
        HardwareType.Network => Group.Network,
        HardwareType.Motherboard or HardwareType.SuperIO or HardwareType.EmbeddedController => Group.Board,
        _ => Group.Other
    };

    private static readonly string[] NoiseWords =
    [
        "Distance to TjMax", "Sensor Resolution", "Limit", "Warning Temperature", "Critical Temperature", "Spare Threshold"
    ];

    /// <summary>Hidden unless "show all sensors": limits and thresholds, distances to TjMax, RAM timings, the iGPU's unnamed engines.</summary>
    public static bool Noise(Group g, SensorType t, string name, bool defaultHidden) =>
        defaultHidden
        || t == SensorType.Timing
        || NoiseWords.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase))
        || (g == Group.Gpu && name == "D3D")
        || (g == Group.Memory && t == SensorType.Data && name == "Capacity");

    /// <summary>
    /// Kept in the long-term history and the default log: not noise, not every core's or thread's own reading (the CPU's totals are),
    /// not things that hardly change (amounts read/written, power-on counts, designed capacity).
    /// </summary>
    public static bool Main(Group g, SensorType t, string name, bool noise)
    {
        if (noise) return false;
        if (g == Group.Cpu && name.Contains('#')) return false;
        if (t is SensorType.Factor or SensorType.Energy && g != Group.Battery) return false;
        if (g == Group.Drive && t == SensorType.Data) return false;
        if (g == Group.Network && t == SensorType.Data) return false;
        if (g == Group.Battery && name.Contains("Capacity", StringComparison.Ordinal) && !name.StartsWith("Remaining", StringComparison.Ordinal)) return false;
        if (g == Group.Gpu && t == SensorType.Load && name.StartsWith("D3D ", StringComparison.Ordinal) && name != "D3D 3D") return false;
        return true;
    }

    /// <summary>The order sensors are listed in within their hardware.</summary>
    public static int Rank(SensorType t) => t switch
    {
        SensorType.Temperature => 0,
        SensorType.Load => 1,
        SensorType.Power => 2,
        SensorType.Clock => 3,
        SensorType.Fan => 4,
        SensorType.Control => 5,
        SensorType.Level => 6,
        SensorType.Throughput => 7,
        SensorType.SmallData => 8,
        SensorType.Data => 9,
        SensorType.Voltage => 10,
        SensorType.Current => 11,
        SensorType.Energy => 12,
        _ => 20
    };
}

/// <summary>
/// The sensors, through LibreHardwareMonitor, on a thread of its own. Reads every second while someone looks (<see cref="Look"/>: the
/// window or the overlay), otherwise every <see cref="Settings.BackgroundSeconds"/>. Each reading becomes a <see cref="Snapshot"/>
/// with min / max / average since the start (or <see cref="ResetStats"/>). A laptop's sleeping graphics card isn't read (it would wake);
/// the NVIDIA/AMD card is read on its own thread so its slow driver calls never hold up the rest.
/// </summary>
internal static class Sensors
{
    private sealed class Stat { public float Min = float.MaxValue, Max = float.MinValue; public double Sum; public int Count; }

    private static readonly AutoResetEvent Wake = new(false);
    private static readonly AutoResetEvent GpuWake = new(false);
    private static readonly ConcurrentQueue<Action<Computer>> Jobs = new();
    private static readonly Dictionary<string, Stat> Stats = [];
    private static Thread? _thread, _gpuThread;
    private static volatile bool _stop, _reset;
    private static int _lookers;
    private static volatile Snapshot _current = Snapshot.Empty;
    private static readonly HashSet<IHardware> SleepingGpus = [];
    private static readonly object SleepGate = new();
    private static List<IHardware> _slowGpus = [];

    public static bool IsAdmin { get; } = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    /// <summary>The PawnIO driver (CPU and RAM sensors go through it) is installed.</summary>
    public static bool HasDriver
    {
        get
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO");
                return key is not null;
            }
            catch { return false; }
        }
    }

    public static Snapshot Current => _current;

    /// <summary>False until the first reading (opening the sensors takes a few seconds).</summary>
    public static bool Ready { get; private set; }

    /// <summary>Raised on the sensors thread after every reading.</summary>
    public static event Action<Snapshot>? Updated;

    public static void Start()
    {
        if (_thread is not null) return;
        _thread = new Thread(Run) { IsBackground = true, Name = "SenseDeck sensors", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public static void Stop()
    {
        _stop = true;
        Wake.Set();
        GpuWake.Set();
        _thread?.Join(5000);
    }

    /// <summary>Readings every second until the returned object is disposed (the window or overlay showing).</summary>
    public static IDisposable Look()
    {
        Interlocked.Increment(ref _lookers);
        Wake.Set();
        return new Looker();
    }

    private sealed class Looker : IDisposable
    {
        private int _done;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0) Interlocked.Decrement(ref _lookers);
        }
    }

    /// <summary>Lowest, highest and average start again from the next reading.</summary>
    public static void ResetStats()
    {
        _reset = true;
        Wake.Set();
    }

    /// <summary>Runs something with the open sensors on their own thread (e.g. a drive's SMART attributes).</summary>
    public static Task<T> Ask<T>(Func<Computer, T> job)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Jobs.Enqueue(c =>
        {
            try { done.SetResult(job(c)); }
            catch (Exception e) { done.SetException(e); }
        });
        Wake.Set();
        return done.Task;
    }

    private static void Run()
    {
        Computer? computer = null;
        try
        {
            computer = new Computer
            {
                IsCpuEnabled = true,
                IsGpuEnabled = true,
                IsMotherboardEnabled = true,
                IsStorageEnabled = true,
                IsMemoryEnabled = true,
                IsBatteryEnabled = true,
                IsNetworkEnabled = true,
                // fan / RGB controllers (USB) are left to their own apps (Prism drives the Lian Li hub)
                IsControllerEnabled = false,
                IsPsuEnabled = false
            };
            computer.Open();
            _slowGpus = computer.Hardware.Where(h => h.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd).ToList();
            if (_slowGpus.Count > 0)
            {
                _gpuThread = new Thread(GpuLoop) { IsBackground = true, Name = "SenseDeck GPU" };
                _gpuThread.Start();
            }

            var upNames = UpAdapters();
            var namesRead = DateTime.UtcNow;
            while (!_stop)
            {
                var started = DateTime.UtcNow;
                while (Jobs.TryDequeue(out var job)) job(computer);
                if (started - namesRead > TimeSpan.FromSeconds(30)) { upNames = UpAdapters(); namesRead = started; }

                foreach (var hw in computer.Hardware)
                {
                    if (_slowGpus.Contains(hw)) continue;
                    if (hw.HardwareType == HardwareType.Network && !upNames.Contains(hw.Name) && !Store.Current.ShowAllSensors) continue;
                    try
                    {
                        hw.Update();
                        foreach (var sub in hw.SubHardware) sub.Update();
                    }
                    catch (Exception e) { Log.Write(e, "Update " + hw.Name); }
                }
                GpuWake.Set();

                var snapshot = Build(computer, upNames);
                _current = snapshot;
                Ready = true;
                try { Updated?.Invoke(snapshot); }
                catch (Exception e) { Log.Write(e, "Sensors updated"); }

                var every = Volatile.Read(ref _lookers) > 0 ? TimeSpan.FromSeconds(1) : TimeSpan.FromSeconds(Math.Clamp(Store.Current.BackgroundSeconds, 1, 60));
                var wait = every - (DateTime.UtcNow - started);
                if (wait > TimeSpan.Zero) Wake.WaitOne(wait);
            }
        }
        catch (Exception e)
        {
            Log.Write(e, "Sensors");
            Ready = true;
        }
        finally
        {
            _stop = true;
            GpuWake.Set();
            _gpuThread?.Join(3000);
            try { computer?.Close(); } catch { }
        }
    }

    /// <summary>The NVIDIA/AMD card: read after each round, unless it's asleep and should stay so.</summary>
    private static void GpuLoop()
    {
        while (!_stop)
        {
            GpuWake.WaitOne();
            if (_stop) return;
            foreach (var gpu in _slowGpus)
            {
                var vendor = gpu.HardwareType == HardwareType.GpuNvidia ? "VEN_10DE" : "VEN_1002";
                var asleep = Store.Current.LetGpuSleep && GpuPower.Asleep(vendor);
                lock (SleepGate)
                {
                    if (asleep) SleepingGpus.Add(gpu);
                    else SleepingGpus.Remove(gpu);
                }
                if (asleep) continue;
                try { gpu.Update(); }
                catch (Exception e) { Log.Write(e, "Update " + gpu.Name); }
            }
        }
    }

    /// <summary>The names of the network adapters that are connected (the many filter-driver copies and unused ones are left out).</summary>
    private static HashSet<string> UpAdapters()
    {
        try
        {
            var names = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
                .Select(n => n.Name).ToList();
            // "Wi-Fi-Native WiFi Filter Driver-0000" and the like are an adapter's filter drivers, not adapters
            return names.Where(n => !names.Any(m => m != n && n.StartsWith(m + "-", StringComparison.OrdinalIgnoreCase))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch { return []; }
    }

    private static Snapshot Build(Computer computer, HashSet<string> upNames)
    {
        var showAll = Store.Current.ShowAllSensors;
        if (_reset) { Stats.Clear(); _reset = false; }
        var hardware = new List<HardwareView>();
        var sensors = new List<SensorView>();
        foreach (var hw in computer.Hardware.OrderBy(h => SensorRules.GroupOf(h.HardwareType)))
        {
            var group = SensorRules.GroupOf(hw.HardwareType);
            if (group == Group.Network && !upNames.Contains(hw.Name) && !showAll) continue;
            bool asleep;
            lock (SleepGate) asleep = SleepingGpus.Contains(hw);
            var all = new List<ISensor>();
            try
            {
                all.AddRange(hw.Sensors);
                foreach (var sub in hw.SubHardware) all.AddRange(sub.Sensors);
            }
            catch (InvalidOperationException) { continue; }   // its sensor list changed while being read (the GPU thread): next time
            // a board without any sensors of its own (most laptops) isn't worth a heading
            if (all.Count == 0 && !asleep) continue;
            var hwId = hw.Identifier.ToString();
            hardware.Add(new HardwareView(hwId, hw.Name, group, asleep));
            foreach (var s in all.OrderBy(s => SensorRules.Rank(s.SensorType)).ThenBy(s => s.Index))
            {
                // LibreHardwareMonitor keeps every value of the last day per sensor by default (hundreds of MB): SenseDeck has its own history
                if (s.ValuesTimeWindow != TimeSpan.Zero) { s.ValuesTimeWindow = TimeSpan.Zero; s.ClearValues(); }
                var id = s.Identifier.ToString();
                float? value = asleep ? null : s.Value is { } v && float.IsFinite(v) ? v : null;
                if (!Stats.TryGetValue(id, out var stat)) Stats[id] = stat = new Stat();
                if (value is { } x)
                {
                    stat.Min = Math.Min(stat.Min, x);
                    stat.Max = Math.Max(stat.Max, x);
                    stat.Sum += x;
                    stat.Count++;
                }
                var noise = SensorRules.Noise(group, s.SensorType, s.Name, s.IsDefaultHidden);
                sensors.Add(new SensorView(id, hwId, hw.Name, group, s.Name, s.SensorType, value,
                    stat.Count > 0 ? stat.Min : null, stat.Count > 0 ? stat.Max : null, stat.Count > 0 ? (float)(stat.Sum / stat.Count) : null,
                    noise, SensorRules.Main(group, s.SensorType, s.Name, noise)));
            }
        }
        return new Snapshot(DateTime.Now, hardware, sensors);
    }
}
