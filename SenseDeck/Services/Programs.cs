using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace SenseDeck.Services;

/// <summary>One program (all its processes together) and what it uses right now.</summary>
internal sealed record ProgramUse(string Exe, string Name, string? Path, int Processes, double Cpu, long Memory, double Gpu);

/// <summary>
/// What's using the PC: every program's CPU (share of the whole CPU), memory (private working set, like Task Manager) and graphics
/// use (the busiest GPU engine, like Task Manager). One NtQuerySystemInformation call for all processes (no handles opened) and
/// Windows' "GPU Engine" counters. Read every 5 s, every 2 s while someone looks (<see cref="Look"/>).
/// </summary>
internal static class Programs
{
    private static Thread? _thread;
    private static volatile bool _stop;
    private static int _looking;
    private static readonly AutoResetEvent Wake = new(false);

    /// <summary>The last reading, busiest first by CPU.</summary>
    public static volatile IReadOnlyList<ProgramUse> Current = [];
    public static DateTime Time { get; private set; }

    /// <summary>After every reading (on the reading thread).</summary>
    public static event Action<IReadOnlyList<ProgramUse>, double>? Updated;

    public static void Start()
    {
        if (_thread is not null) return;
        _stop = false;
        _thread = new Thread(Run) { IsBackground = true, Name = "SenseDeck programs", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    public static void Stop()
    {
        _stop = true;
        Wake.Set();
        _thread?.Join(2000);
        _thread = null;
    }

    public static IDisposable Look()
    {
        Interlocked.Increment(ref _looking);
        Wake.Set();
        return new Token();
    }

    private sealed class Token : IDisposable
    {
        private int _done;
        public void Dispose() { if (Interlocked.Exchange(ref _done, 1) == 0) Interlocked.Decrement(ref _looking); }
    }

    private static void Run()
    {
        using var gpu = new Pdh(@"\GPU Engine(*)\Utilization Percentage");
        var last = new Dictionary<(int Pid, long Created), long>();
        var lastTime = Stopwatch.GetTimestamp();
        var cores = Environment.ProcessorCount;
        while (!_stop)
        {
            try
            {
                var raw = ReadProcesses();
                // graphics use only matters to someone looking or to the battery's "what used it" (its counters are the costly part)
                var gpuUse = _looking > 0 || BatteryLog.Discharging ? GpuByProcess(gpu) : [];
                var now = Stopwatch.GetTimestamp();
                var seconds = Math.Max(0.001, (now - lastTime) / (double)Stopwatch.Frequency);
                lastTime = now;
                var next = new Dictionary<(int, long), long>(raw.Count);
                var groups = new Dictionary<string, (int Count, double Cpu, long Memory, double Gpu, int Pid)>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in raw)
                {
                    if (p.Pid == 0) continue;   // the idle "process" isn't a program
                    var key = (p.Pid, p.Created);
                    next[key] = p.Time;
                    var cpu = last.TryGetValue(key, out var before) ? (p.Time - before) / 1e7 / seconds / cores * 100 : 0;
                    var g = gpuUse.GetValueOrDefault(p.Pid);
                    var name = p.Image.Length == 0 ? "System" : p.Image;
                    groups[name] = groups.TryGetValue(name, out var x)
                        ? (x.Count + 1, x.Cpu + cpu, x.Memory + p.PrivateWs, Math.Max(x.Gpu, g), x.Pid)
                        : (1, cpu, p.PrivateWs, g, p.Pid);
                }
                var first = last.Count == 0;   // CPU use needs two readings
                last = next;
                if (!first)
                {
                    var list = groups
                        .Select(x => { var path = PathOf(x.Value.Pid, x.Key); return new ProgramUse(x.Key, FriendlyName(x.Key, path), path, x.Value.Count, Math.Min(100, x.Value.Cpu), x.Value.Memory, Math.Min(100, x.Value.Gpu)); })
                        .OrderByDescending(p => p.Cpu).ToList();
                    Current = list;
                    Time = DateTime.Now;
                    Updated?.Invoke(list, seconds);
                }
            }
            catch (Exception e) { Log.Write(e, "Programs"); }
            Wake.WaitOne(Current.Count == 0 ? 1000 : _looking > 0 ? 2000 : 5000);
        }
    }

    // ---------- all processes in one call ----------

    private readonly record struct Raw(int Pid, long Created, long Time, long PrivateWs, string Image);

    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(int infoClass, IntPtr buffer, int length, out int returned);

    // kept between readings (only the programs thread uses it)
    private static IntPtr _buffer;
    private static int _bufferSize;

    private static List<Raw> ReadProcesses()
    {
        var list = new List<Raw>(400);
        while (true)
        {
            if (_buffer == IntPtr.Zero)
            {
                _bufferSize = Math.Max(_bufferSize, 1 << 20);
                _buffer = Marshal.AllocHGlobal(_bufferSize);
            }
            var status = NtQuerySystemInformation(5, _buffer, _bufferSize, out var needed);   // SystemProcessInformation
            if (status == unchecked((int)0xC0000004))   // too small: a bigger one
            {
                Marshal.FreeHGlobal(_buffer);
                _buffer = IntPtr.Zero;
                _bufferSize = Math.Max(_bufferSize * 2, needed + 65536);
                continue;
            }
            if (status != 0) return list;
            for (var p = _buffer; ; )
            {
                // SYSTEM_PROCESS_INFORMATION (x64)
                var nameLength = (ushort)Marshal.ReadInt16(p, 56);
                var nameBuffer = Marshal.ReadIntPtr(p, 64);
                list.Add(new Raw(
                    Pid: (int)Marshal.ReadIntPtr(p, 80),
                    Created: Marshal.ReadInt64(p, 32),
                    Time: Marshal.ReadInt64(p, 40) + Marshal.ReadInt64(p, 48),   // user + kernel
                    PrivateWs: Marshal.ReadInt64(p, 8),
                    Image: nameBuffer == IntPtr.Zero ? "" : Marshal.PtrToStringUni(nameBuffer, nameLength / 2)));
                var next = Marshal.ReadInt32(p, 0);
                if (next == 0) break;
                p += next;
            }
            return list;
        }
    }

    // ---------- names and paths ----------

    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string?> Paths_ = new(StringComparer.OrdinalIgnoreCase);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(int access, bool inherit, int pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, char[] name, ref int size);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    /// <summary>The program's file (asked once per exe name; null for protected and system processes).</summary>
    private static string? PathOf(int pid, string exe)
    {
        lock (Paths_)
            if (Paths_.TryGetValue(exe, out var known)) return known;
        string? path = null;
        var h = OpenProcess(0x1000, false, pid);   // PROCESS_QUERY_LIMITED_INFORMATION
        if (h != IntPtr.Zero)
        {
            var chars = new char[1024];
            var size = chars.Length;
            if (QueryFullProcessImageName(h, 0, chars, ref size)) path = new string(chars, 0, size);
            CloseHandle(h);
        }
        lock (Paths_) Paths_[exe] = path;
        return path;
    }

    /// <summary>The program's own name (its file description, "Google Chrome"), else the exe name without ".exe".</summary>
    private static string FriendlyName(string exe, string? path)
    {
        lock (Names)
            if (Names.TryGetValue(exe, out var known)) return known;
        var name = System.IO.Path.GetFileNameWithoutExtension(exe);
        if (path is not null)
        {
            try
            {
                var description = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim();
                if (!string.IsNullOrEmpty(description) && description.Length <= 48) name = description;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FileNotFoundException) { }
        }
        if (path is null && exe.Length > 0 && !exe.Contains('.')) name = exe;   // "System", "Registry", "Memory Compression"
        lock (Names) Names[exe] = name;
        return name;
    }

    // ---------- graphics use per process ----------

    /// <summary>Per process, the busiest GPU engine type (summed over that type's engines), as Task Manager shows it.</summary>
    private static Dictionary<int, double> GpuByProcess(Pdh counter)
    {
        var perType = new Dictionary<(int, string), double>();
        foreach (var (instance, value) in counter.ReadAll(floor: 0.01))
            if (ParseInstance(instance) is { } key) perType[key] = perType.GetValueOrDefault(key) + value;
        var result = new Dictionary<int, double>();
        foreach (var ((pid, _), value) in perType) result[pid] = Math.Max(result.GetValueOrDefault(pid), value);
        return result;
    }

    /// <summary>"pid_1234_luid_0x0_0x1A2B_phys_0_eng_0_engtype_3D" → (1234, "3D") (pure, tested).</summary>
    public static (int Pid, string Type)? ParseInstance(string? name)
    {
        if (name is null || !name.StartsWith("pid_", StringComparison.Ordinal)) return null;
        var end = name.IndexOf('_', 4);
        if (end < 0 || !int.TryParse(name.AsSpan(4, end - 4), out var pid)) return null;
        var type = name.LastIndexOf("engtype_", StringComparison.Ordinal) is var t and >= 0 ? name[(t + 8)..] : "";
        return (pid, type);
    }
}
