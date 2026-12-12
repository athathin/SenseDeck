using System.Globalization;
using System.Management;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using LibreHardwareMonitor.Hardware;
using LibreHardwareMonitor.Hardware.Storage;
using Microsoft.Win32;

namespace SenseDeck.Services;

internal enum Health { None, Good, Watch, Bad }

internal sealed record InfoLine(string Label, string Value);

/// <summary>One card of the System page: what it is, its details, and for drives and the battery a health verdict.</summary>
internal sealed record InfoCard(string Title, string Glyph, string Subtitle, IReadOnlyList<InfoLine> Lines, Health Health = Health.None,
    string Verdict = "", IReadOnlyList<InfoLine>? Details = null);

/// <summary>The System page: the hardware's details (WMI, the registry, the sensors) and the health of the drives and the battery.</summary>
internal static class SystemInfo
{
    private static CultureInfo C => CultureInfo.CurrentCulture;

    public static async Task<List<InfoCard>> Read(Snapshot s)
    {
        var smart = await Smart().ConfigureAwait(false);
        return await Task.Run(() =>
        {
            var cards = new List<InfoCard>();
            void Try(Func<IEnumerable<InfoCard>> make, string what)
            {
                try { cards.AddRange(make()); }
                catch (Exception e) { Log.Write(e, "System info " + what); }
            }
            Try(() => [Computer()], "computer");
            Try(() => [Processor(s)], "processor");
            Try(() => [Board()], "board");
            Try(() => Graphics(s), "graphics");
            Try(() => Displays(), "displays");
            Try(() => [Memory(s)], "memory");
            Try(() => Drives(s, smart), "drives");
            Try(() => Battery(s), "battery");
            Try(() => Network(), "network");
            return cards;
        }).ConfigureAwait(false);
    }

    /// <summary>The whole page as text (Copy / Save report).</summary>
    public static string Report(IEnumerable<InfoCard> cards)
    {
        var b = new StringBuilder();
        b.AppendLine($"SenseDeck system report, {DateTime.Now:yyyy-MM-dd HH:mm}");
        foreach (var c in cards)
        {
            b.AppendLine();
            b.AppendLine($"== {c.Title}{(c.Subtitle.Length > 0 ? ": " + c.Subtitle : "")} ==");
            if (c.Verdict.Length > 0) b.AppendLine("Health: " + c.Verdict);
            foreach (var l in c.Lines) b.AppendLine($"{l.Label}: {l.Value}");
            if (c.Details is { Count: > 0 })
            {
                b.AppendLine("Details:");
                foreach (var l in c.Details) b.AppendLine($"  {l.Label}: {l.Value}");
            }
        }
        return b.ToString();
    }

    // ---------- WMI ----------

    private static List<ManagementBaseObject> Query(string wql, string scope = @"root\cimv2")
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(scope, wql);
            return searcher.Get().Cast<ManagementBaseObject>().ToList();
        }
        catch (Exception e)
        {
            Log.Write($"WMI {scope} {wql}: {e.Message}");
            return [];
        }
    }

    private static string Str(ManagementBaseObject o, string name)
    {
        try { return (o[name]?.ToString() ?? "").Trim(); }
        catch { return ""; }
    }

    private static long Num(ManagementBaseObject o, string name)
    {
        try { return o[name] is { } v ? Convert.ToInt64(v, CultureInfo.InvariantCulture) : -1; }
        catch { return -1; }
    }

    private static DateTime? When(ManagementBaseObject o, string name)
    {
        try { return o[name] is string s && s.Length > 0 ? ManagementDateTimeConverter.ToDateTime(s) : null; }
        catch { return null; }
    }

    private static string Date(DateTime? d) => d is { } x ? x.ToString("d MMM yyyy", C) : "";

    private static void Add(List<InfoLine> lines, string label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value)) lines.Add(new InfoLine(label, value.Trim()));
    }

    // ---------- the cards ----------

    private static InfoCard Computer()
    {
        var lines = new List<InfoLine>();
        var cs = Query("SELECT Manufacturer, Model FROM Win32_ComputerSystem").FirstOrDefault();
        var bios = Query("SELECT SerialNumber FROM Win32_BIOS").FirstOrDefault();
        var os = Query("SELECT InstallDate, LastBootUpTime FROM Win32_OperatingSystem").FirstOrDefault();
        var maker = cs is null ? "" : Str(cs, "Manufacturer");
        var model = cs is null ? "" : Str(cs, "Model");
        Add(lines, "Maker", maker);
        Add(lines, "Model", model);
        var serial = bios is null ? "" : Str(bios, "SerialNumber");
        if (serial is not ("" or "To be filled by O.E.M." or "Default string" or "System Serial Number"))
            Add(lines, maker.Contains("Dell", StringComparison.OrdinalIgnoreCase) ? "Service tag" : "Serial number", serial);
        Add(lines, "Computer name", Environment.MachineName);
        using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
        {
            var build = key?.GetValue("CurrentBuild") as string ?? "";
            var name = key?.GetValue("ProductName") as string ?? "Windows";
            // Windows 11 still calls itself "Windows 10" here
            if (int.TryParse(build, out var b) && b >= 22000) name = name.Replace("Windows 10", "Windows 11", StringComparison.Ordinal);
            var display = key?.GetValue("DisplayVersion") as string;
            var ubr = key?.GetValue("UBR") is int u ? "." + u : "";
            Add(lines, "Windows", $"{name}{(display is null ? "" : " " + display)} (build {build}{ubr})");
        }
        if (os is not null)
        {
            Add(lines, "Windows installed", Date(When(os, "InstallDate")));
            if (When(os, "LastBootUpTime") is { } boot)
            {
                var up = DateTime.Now - boot;
                Add(lines, "Running since", boot.ToString("d MMM HH:mm", C) + $" ({(up.TotalDays >= 1 ? $"{(int)up.TotalDays} d " : "")}{up.Hours} h {up.Minutes} min)");
            }
        }
        return new InfoCard("Computer", "", $"{maker} {model}".Trim(), lines);
    }

    private static InfoCard Processor(Snapshot s)
    {
        var lines = new List<InfoLine>();
        var cpu = Query("SELECT Name, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed, L2CacheSize, L3CacheSize, SocketDesignation, VirtualizationFirmwareEnabled FROM Win32_Processor").FirstOrDefault();
        var name = cpu is null ? s.Hardware.FirstOrDefault(h => h.Group == Group.Cpu)?.Name ?? "" : Str(cpu, "Name");
        if (cpu is not null)
        {
            var cores = Num(cpu, "NumberOfCores");
            var threads = Num(cpu, "NumberOfLogicalProcessors");
            // hybrid Intel CPUs: the P-core and E-core counts from the sensors' names
            var cpuTemps = s.Sensors.Where(x => x.Group == Group.Cpu && x.Type == SensorType.Temperature).Select(x => x.Name).ToList();
            var p = cpuTemps.Count(n => n.StartsWith("P-Core #", StringComparison.Ordinal) && !n.Contains("Distance", StringComparison.Ordinal));
            var e = cpuTemps.Count(n => n.StartsWith("E-Core #", StringComparison.Ordinal) && !n.Contains("Distance", StringComparison.Ordinal));
            Add(lines, "Cores", $"{cores} ({(p + e == cores ? $"{p} performance + {e} efficiency, " : "")}{threads} threads)");
            var max = Num(cpu, "MaxClockSpeed");
            if (max > 0) Add(lines, "Base speed", (max / 1000.0).ToString("0.00", C) + " GHz");
            var l2 = Num(cpu, "L2CacheSize");
            var l3 = Num(cpu, "L3CacheSize");
            if (l2 > 0 || l3 > 0) Add(lines, "Cache", string.Join(" · ", new[] { l2 > 0 ? "L2 " + Units.Bytes(l2 * 1024) : null, l3 > 0 ? "L3 " + Units.Bytes(l3 * 1024) : null }.Where(x => x is not null)));
            Add(lines, "Socket", Str(cpu, "SocketDesignation"));
            Add(lines, "Virtualization", Str(cpu, "VirtualizationFirmwareEnabled") switch { "True" => "On", "False" => "Off", _ => "" });
        }
        var package = s.Sensors.FirstOrDefault(x => x.Group == Group.Cpu && x.Type == SensorType.Temperature && x.Name == "CPU Package");
        if (package?.Max is { } hot) Add(lines, "Hottest since start", Units.Format(SensorType.Temperature, hot, Store.Current.Fahrenheit));
        return new InfoCard("Processor", "", name, lines);
    }

    private static InfoCard Board()
    {
        var lines = new List<InfoLine>();
        var board = Query("SELECT Manufacturer, Product, Version FROM Win32_BaseBoard").FirstOrDefault();
        var bios = Query("SELECT Manufacturer, SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS").FirstOrDefault();
        var title = board is null ? "" : $"{Str(board, "Manufacturer")} {Str(board, "Product")}".Trim();
        if (board is not null)
        {
            Add(lines, "Maker", Str(board, "Manufacturer"));
            Add(lines, "Model", Str(board, "Product"));
        }
        if (bios is not null)
        {
            Add(lines, "BIOS", $"{Str(bios, "Manufacturer")} {Str(bios, "SMBIOSBIOSVersion")}".Trim());
            Add(lines, "BIOS date", Date(When(bios, "ReleaseDate")));
        }
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State");
            if (key?.GetValue("UEFISecureBootEnabled") is int sb) Add(lines, "Secure Boot", sb == 1 ? "On" : "Off");
        }
        catch { }
        return new InfoCard("Board and BIOS", "", title, lines);
    }

    private static IEnumerable<InfoCard> Graphics(Snapshot s)
    {
        foreach (var g in Query("SELECT Name, DriverVersion, DriverDate, AdapterRAM, CurrentHorizontalResolution, CurrentVerticalResolution, CurrentRefreshRate, VideoProcessor FROM Win32_VideoController"))
        {
            var lines = new List<InfoLine>();
            var name = Str(g, "Name");
            Add(lines, "Driver", Str(g, "DriverVersion"));
            Add(lines, "Driver date", Date(When(g, "DriverDate")));
            // the sensors know the real memory size (WMI stops at 4 GB)
            var hw = s.Hardware.FirstOrDefault(h => h.Group == Group.Gpu && SameName(h.Name, name));
            var total = hw is null ? null : s.Sensors.FirstOrDefault(x => x.HardwareId == hw.Id && x.Name == "GPU Memory Total")?.Value;
            if (total is { } mb) Add(lines, "Memory", Units.Bytes(mb * 1024.0 * 1024));
            else if (Num(g, "AdapterRAM") is > 0 and var ram && !name.Contains("Intel", StringComparison.OrdinalIgnoreCase)) Add(lines, "Memory", Units.Bytes(ram));
            else if (name.Contains("Intel", StringComparison.OrdinalIgnoreCase)) Add(lines, "Memory", "Shared with the system");
            var w = Num(g, "CurrentHorizontalResolution");
            if (w > 0) Add(lines, "Showing", $"{w} × {Num(g, "CurrentVerticalResolution")} at {Num(g, "CurrentRefreshRate")} Hz");
            if (hw is { Asleep: true }) Add(lines, "Now", "Asleep (saving power)");
            yield return new InfoCard("Graphics", "", name, lines);
        }
    }

    private static bool SameName(string a, string b)
    {
        static string Clean(string x) => x.Replace("(R)", "").Replace("(TM)", "").Replace("  ", " ").Trim();
        a = Clean(a);
        b = Clean(b);
        return a.Contains(b, StringComparison.OrdinalIgnoreCase) || b.Contains(a, StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<InfoCard> Displays()
    {
        var sizes = new Dictionary<string, (long W, long H)>();
        foreach (var p in Query("SELECT InstanceName, MaxHorizontalImageSize, MaxVerticalImageSize FROM WmiMonitorBasicDisplayParams", @"root\wmi"))
            sizes[Str(p, "InstanceName")] = (Num(p, "MaxHorizontalImageSize"), Num(p, "MaxVerticalImageSize"));
        foreach (var m in Query("SELECT InstanceName, UserFriendlyName, ManufacturerName, YearOfManufacture FROM WmiMonitorID", @"root\wmi"))
        {
            var lines = new List<InfoLine>();
            var name = Chars(m, "UserFriendlyName");
            var maker = Chars(m, "ManufacturerName");
            Add(lines, "Maker code", maker);
            if (sizes.TryGetValue(Str(m, "InstanceName"), out var size) && size.W > 0 && size.H > 0)
                Add(lines, "Size", (Math.Sqrt(size.W * size.W + size.H * size.H) / 2.54).ToString("0.#", C) + "\"");
            var year = Num(m, "YearOfManufacture");
            if (year > 1990) Add(lines, "Made", year.ToString(C));
            yield return new InfoCard("Display", "", name.Length > 0 ? name : "Built-in display", lines);
        }
    }

    private static string Chars(ManagementBaseObject o, string name)
    {
        try { return o[name] is ushort[] a ? new string(a.TakeWhile(c => c != 0).Select(c => (char)c).ToArray()).Trim() : ""; }
        catch { return ""; }
    }

    private static InfoCard Memory(Snapshot s)
    {
        var lines = new List<InfoLine>();
        var total = Query("SELECT TotalPhysicalMemory FROM Win32_ComputerSystem").FirstOrDefault() is { } cs ? Num(cs, "TotalPhysicalMemory") : 0;
        var modules = Query("SELECT DeviceLocator, Capacity, Manufacturer, PartNumber, Speed, ConfiguredClockSpeed, SMBIOSMemoryType FROM Win32_PhysicalMemory");
        long installed = 0;
        var i = 0;
        foreach (var m in modules)
        {
            i++;
            var cap = Num(m, "Capacity");
            if (cap > 0) installed += cap;
            var kind = Num(m, "SMBIOSMemoryType") switch { 34 => "DDR5", 26 => "DDR4", 24 => "DDR3", 35 => "LPDDR5", 30 => "LPDDR4", _ => "" };
            var speed = Num(m, "Speed");
            var running = Num(m, "ConfiguredClockSpeed");
            var text = string.Join(" · ", new[]
            {
                cap > 0 ? Units.Bytes(cap) : null,
                $"{Str(m, "Manufacturer")} {Str(m, "PartNumber")}".Trim(),
                kind.Length > 0 || speed > 0 ? $"{kind} {(speed > 0 ? speed + " MT/s" : "")}".Trim() + (running > 0 && running != speed ? $" (running at {running})" : "") : null
            }.Where(x => !string.IsNullOrWhiteSpace(x)));
            Add(lines, Str(m, "DeviceLocator") is { Length: > 0 } slot ? slot : $"Stick {i}", text);
        }
        // the RAM's own timings and temperature limits, from the sticks' SPD (sensors)
        foreach (var dimm in s.Hardware.Where(h => h.Group == Group.Memory && h.Id.StartsWith("/memory/dimm", StringComparison.Ordinal)))
        {
            var t = s.Sensors.Where(x => x.HardwareId == dimm.Id && x.Type == SensorType.Timing && x.Value is > 0).ToList();
            string? Get(string prefix) => t.FirstOrDefault(x => x.Name.StartsWith(prefix, StringComparison.Ordinal))?.Value?.ToString("0.##", C);
            var timings = new[] { ("tAA", Get("tAA")), ("tRCD", Get("tRCD")), ("tRP", Get("tRP ")), ("tRAS", Get("tRAS")) }.Where(x => x.Item2 is not null).ToList();
            if (timings.Count > 0) Add(lines, $"Timings #{dimm.Id[^1]}", string.Join(" · ", timings.Select(x => $"{x.Item1} {x.Item2} ns")));
        }
        var title = (installed > 0 ? Units.Bytes(installed) : Units.Bytes(total)) + (modules.Count > 0 ? $" in {modules.Count} stick{(modules.Count == 1 ? "" : "s")}" : "");
        if (total > 0) lines.Insert(0, new InfoLine("Usable", Units.Bytes(total)));
        return new InfoCard("Memory", "", title, lines);
    }

    /// <summary>Every drive's SMART attributes, read on the sensors thread.</summary>
    private static async Task<Dictionary<string, List<InfoLine>>> Smart()
    {
        try
        {
            return await Sensors.Ask(c => c.Hardware.OfType<StorageDevice>().ToDictionary(d => d.Identifier.ToString(), d =>
            {
                var list = new List<InfoLine>();
                try
                {
                    foreach (var a in d.Attributes)
                        list.Add(new InfoLine(a.Id > 0 ? $"{a.Id:X2} {a.Name}" : a.Name, a.Value.ToString("N0", C)));
                }
                catch (Exception e) { Log.Write(e, "SMART " + d.Name); }
                return list;
            })).WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            Log.Write(e, "SMART");
            return [];
        }
    }

    private static IEnumerable<InfoCard> Drives(Snapshot s, Dictionary<string, List<InfoLine>> smart)
    {
        var disks = Query("SELECT DeviceId, FriendlyName, SerialNumber, FirmwareVersion, MediaType, BusType, Size, HealthStatus FROM MSFT_PhysicalDisk", @"root\Microsoft\Windows\Storage");
        var counters = Query("SELECT DeviceId, Wear, PowerOnHours, ReadErrorsUncorrected, WriteErrorsUncorrected, TemperatureMax FROM MSFT_StorageReliabilityCounter", @"root\Microsoft\Windows\Storage")
            .GroupBy(c => Str(c, "DeviceId")).ToDictionary(g => g.Key, g => g.First());
        var seen = new HashSet<string>();
        foreach (var drive in s.Hardware.Where(h => h.Group == Group.Drive))
        {
            var disk = disks.FirstOrDefault(d => SameName(Str(d, "FriendlyName"), drive.Name));
            if (disk is not null) seen.Add(Str(disk, "DeviceId"));
            yield return Drive(s, drive, disk, disk is null ? null : counters.GetValueOrDefault(Str(disk, "DeviceId")), smart.GetValueOrDefault(drive.Id));
        }
        // drives the sensors don't see (virtual disks are left out)
        foreach (var disk in disks.Where(d => !seen.Contains(Str(d, "DeviceId")) && Num(d, "BusType") is not (15 or 14)))
            yield return Drive(s, null, disk, counters.GetValueOrDefault(Str(disk, "DeviceId")), null);
    }

    private static InfoCard Drive(Snapshot s, HardwareView? drive, ManagementBaseObject? disk, ManagementBaseObject? counter, List<InfoLine>? smart)
    {
        var lines = new List<InfoLine>();
        float? Sensor(string name) => drive is null ? null : s.Sensors.FirstOrDefault(x => x.HardwareId == drive.Id && x.Name == name)?.Value;
        var name = drive?.Name ?? (disk is null ? "Drive" : Str(disk, "FriendlyName"));
        if (disk is not null)
        {
            var bus = Num(disk, "BusType") switch { 17 => "NVMe", 11 => "SATA", 7 => "USB", 8 => "RAID", 10 => "SAS", 12 => "SD card", _ => "" };
            var media = Num(disk, "MediaType") switch { 3 => "hard disk", 4 => "SSD", _ => "" };
            Add(lines, "Kind", $"{bus} {media}".Trim());
            if (Num(disk, "Size") is > 0 and var size) Add(lines, "Size", Units.Bytes(size));
            Add(lines, "Serial number", Str(disk, "SerialNumber"));
            Add(lines, "Firmware", Str(disk, "FirmwareVersion"));
        }
        var used = Sensor("Used Space");
        var free = Sensor("Free Space");
        if (used is { } u && free is { } f) Add(lines, "Space", $"{Units.Format(SensorType.Data, f, false)} free ({100 - u:0} %)");
        var life = Sensor("Life");
        var spare = Sensor("Available Spare");
        var spareMin = Sensor("Available Spare Threshold");
        var hours = Sensor("Power On Hours") ?? (counter is null ? null : Num(counter, "PowerOnHours") is > 0 and var h ? h : null);
        var written = Sensor("Data Written");
        if (life is { } l) Add(lines, "Life left", l.ToString("0", C) + " %");
        if (spare is { } sp) Add(lines, "Spare blocks", sp.ToString("0", C) + " %" + (spareMin is { } m ? $" (warns under {m:0} %)" : ""));
        if (written is { } wr) Add(lines, "Written so far", Units.Format(SensorType.Data, wr, false));
        if (hours is { } hr) Add(lines, "Powered on", $"{hr:N0} h (about {hr / 24:N0} days)");
        if (Sensor("Power On Count") is { } count) Add(lines, "Times switched on", count.ToString("N0", C));
        var temp = drive is null ? null : s.Sensors.FirstOrDefault(x => x.HardwareId == drive.Id && x.Type == SensorType.Temperature && !x.Noise);
        if (temp?.Value is { } t) Add(lines, "Temperature", Units.Format(SensorType.Temperature, t, Store.Current.Fahrenheit) + (temp.Max is { } mx ? $" (hottest since start {Units.Format(SensorType.Temperature, mx, Store.Current.Fahrenheit)})" : ""));
        long uncorrected = 0;
        if (counter is not null)
        {
            uncorrected = Math.Max(0, Num(counter, "ReadErrorsUncorrected")) + Math.Max(0, Num(counter, "WriteErrorsUncorrected"));
            if (uncorrected > 0) Add(lines, "Uncorrected errors", uncorrected.ToString("N0", C));
        }
        var mediaErrors = smart?.FirstOrDefault(x => x.Label.Contains("Media Errors", StringComparison.OrdinalIgnoreCase) || x.Label.Contains("Media and Data Integrity", StringComparison.OrdinalIgnoreCase))?.Value;
        var critical = smart?.FirstOrDefault(x => x.Label.Contains("Critical Warning", StringComparison.OrdinalIgnoreCase))?.Value;

        var status = disk is null ? -1 : Num(disk, "HealthStatus");
        var (health, verdict) = DriveVerdict(status, life, spare, spareMin, uncorrected, mediaErrors is { } me && me != "0", critical is { } cw && cw != "0");
        return new InfoCard("Drive", "", name, lines, health, verdict, smart);
    }

    /// <summary>A drive's health in words (pure, tested). <paramref name="status"/> = Windows' HealthStatus (0 healthy, 1 warning, 2 unhealthy).</summary>
    public static (Health, string) DriveVerdict(long status, float? life, float? spare, float? spareMin, long uncorrected, bool mediaErrors, bool critical)
    {
        var lifeText = life is { } l ? $", {l:0} % of its life left" : "";
        if (status == 2 || critical) return (Health.Bad, "Failing: Windows or the drive itself reports a problem. Copy off what matters now.");
        if (life is < 10) return (Health.Bad, $"Nearly worn out{lifeText}. Plan to replace it.");
        if (status == 1 || mediaErrors || uncorrected > 0 || (spare is { } sp && spareMin is { } min && sp <= min))
            return (Health.Watch, "Has reported errors: keep a backup and keep an eye on it" + lifeText + ".");
        if (life is < 30) return (Health.Watch, $"Getting worn{lifeText}.");
        return (Health.Good, "Healthy" + lifeText + ".");
    }

    private static IEnumerable<InfoCard> Battery(Snapshot s)
    {
        foreach (var bat in s.Hardware.Where(h => h.Group == Group.Battery))
        {
            float? Sensor(string name) => s.Sensors.FirstOrDefault(x => x.HardwareId == bat.Id && x.Name == name)?.Value;
            var lines = new List<InfoLine>();
            var designed = Sensor("Designed Capacity");
            var full = Sensor("Fully-Charged Capacity");
            var charge = Sensor("Charge Level");
            var rate = Sensor("Charge/Discharge Rate");
            if (charge is { } c) Add(lines, "Charge", c.ToString("0", C) + " %" + (rate is { } r && Math.Abs(r) > 0.05 ? (r > 0 ? $", charging at {r:0.0} W" : $", using {-r:0.0} W") : ""));
            if (designed is { } d) Add(lines, "Designed to hold", Units.Format(SensorType.Energy, d, false));
            if (full is { } f) Add(lines, "Holds now", Units.Format(SensorType.Energy, f, false));
            var cycles = Query("SELECT CycleCount FROM BatteryCycleCount", @"root\wmi").Select(x => Num(x, "CycleCount")).FirstOrDefault(x => x > 0);
            if (cycles > 0) Add(lines, "Charge cycles", cycles.ToString("N0", C));
            var wmi = Query("SELECT Chemistry FROM Win32_Battery").FirstOrDefault();
            if (wmi is not null)
                Add(lines, "Chemistry", Num(wmi, "Chemistry") switch { 6 => "Lithium-ion", 8 => "Lithium polymer", 5 => "Nickel metal hydride", _ => "" });
            var (health, verdict) = BatteryVerdict(designed, full);
            yield return new InfoCard("Battery", "", bat.Name, lines, health, verdict);
        }
    }

    /// <summary>A battery's health in words, from what it holds now against what it was made to hold (pure, tested).</summary>
    public static (Health, string) BatteryVerdict(float? designed, float? full)
    {
        if (designed is not > 0 || full is not > 0) return (Health.None, "");
        var pct = Math.Min(100, full.Value / designed.Value * 100);
        if (pct >= 80) return (Health.Good, $"Good: holds {pct:0} % of its original charge.");
        if (pct >= 55) return (Health.Watch, $"Worn: holds {pct:0} % of its original charge, so it runs out sooner than when new.");
        return (Health.Bad, $"Worn out: holds only {pct:0} % of its original charge. A new battery would last about {100 / pct:0.#}× as long.");
    }

    private static IEnumerable<InfoCard> Network()
    {
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces()
                     .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)))
        {
            var lines = new List<InfoLine>();
            Add(lines, "Adapter", n.Description);
            var mac = n.GetPhysicalAddress().GetAddressBytes();
            if (mac.Length == 6) Add(lines, "MAC address", string.Join(":", mac.Select(b => b.ToString("X2", CultureInfo.InvariantCulture))));
            if (n.Speed > 0) Add(lines, "Link speed", n.Speed >= 1_000_000_000 ? $"{n.Speed / 1e9:0.#} Gbps" : $"{n.Speed / 1e6:0} Mbps");
            try
            {
                var ips = n.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork).Select(a => a.Address.ToString());
                Add(lines, "IP address", string.Join(", ", ips));
            }
            catch { }
            yield return new InfoCard("Network", n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "" : "", n.Name, lines);
        }
    }
}
