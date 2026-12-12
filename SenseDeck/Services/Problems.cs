using System.Diagnostics.Eventing.Reader;
using System.Management;
using System.Text.RegularExpressions;

namespace SenseDeck.Services;

internal enum ProblemKind { Crash, BlueScreen, Hardware, Graphics, Drive, Slowdown }

/// <summary>One problem Windows wrote in its System log.</summary>
internal sealed record Problem(DateTime Time, ProblemKind Kind, bool Serious, string Title, string Detail, int EventId, string Source);

/// <summary>
/// Hardware trouble from Windows' System event log: unexpected restarts and power loss (Kernel-Power 41, EventLog 6008), blue
/// screens (BugCheck 1001), hardware errors the CPU or PCIe reported (WHEA-Logger), the graphics driver resetting (Display 4101),
/// drive errors (disk, stornvme, storahci, Ntfs 55) and the firmware limiting the CPU's speed (Kernel-Processor-Power 37).
/// </summary>
internal static partial class Problems
{
    private const string Query =
        "*[System[(" +
        "(Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41) or " +
        "(Provider[@Name='EventLog'] and EventID=6008) or " +
        "(Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting'] and EventID=1001) or " +
        "Provider[@Name='Microsoft-Windows-WHEA-Logger'] or " +
        "(Provider[@Name='Display'] and EventID=4101) or " +
        "(Provider[@Name='disk'] and (EventID=7 or EventID=11 or EventID=51 or EventID=52 or EventID=153 or EventID=154)) or " +
        "(Provider[@Name='stornvme'] and (EventID=11 or EventID=129)) or " +
        "(Provider[@Name='storahci'] and (EventID=11 or EventID=129)) or " +
        "(Provider[@Name='Ntfs'] and EventID=55) or " +
        "(Provider[@Name='Microsoft-Windows-Kernel-Processor-Power'] and EventID=37)" +
        ") and TimeCreated[timediff(@SystemTime) <= {0}]]]";

    /// <summary>The problems of the last <paramref name="days"/> days, newest first (at most 2,000 read).</summary>
    public static List<Problem> Read(int days)
    {
        var list = new List<Problem>();
        try
        {
            var disks = DiskNames();
            var query = new EventLogQuery("System", PathType.LogName, string.Format(Query, (long)TimeSpan.FromDays(days).TotalMilliseconds))
            {
                ReverseDirection = true
            };
            using var reader = new EventLogReader(query);
            for (var e = reader.ReadEvent(); e is not null && list.Count < 2000; e = reader.ReadEvent())
            {
                using (e)
                {
                    string message;
                    try { message = e.FormatDescription() ?? ""; }
                    catch (EventLogException) { message = ""; }
                    if (Describe(e.ProviderName, e.Id, e.Level ?? 4, message, disks) is { } p)
                        list.Add(p with { Time = e.TimeCreated ?? DateTime.MinValue });
                }
            }
        }
        catch (Exception e) { Log.Write(e, "Event log"); }
        return Merge(list);
    }

    /// <summary>What an event means, in words (pure, tested). Null for events that aren't worth showing.</summary>
    public static Problem? Describe(string provider, int id, byte level, string message, IReadOnlyDictionary<int, string>? disks = null)
    {
        var first = message.Split('\n')[0].Trim();
        switch (provider)
        {
            case "Microsoft-Windows-Kernel-Power" when id == 41:
                return new Problem(default, ProblemKind.Crash, true, "Restarted without shutting down",
                    "The PC froze, crashed or lost power (on a laptop: the battery ran out or the power button was held).", id, provider);
            case "EventLog" when id == 6008:
                return new Problem(default, ProblemKind.Crash, true, "Unexpected shutdown", first, id, provider);
            case "Microsoft-Windows-WER-SystemErrorReporting":
                var code = BugCheckCode().Match(message) is { Success: true } m ? m.Groups[1].Value : "";
                return new Problem(default, ProblemKind.BlueScreen, true, "Blue screen" + (code.Length > 0 ? " (stop code " + code + ")" : ""),
                    BugCheckName(code) ?? "Windows stopped with an error and restarted.", id, provider);
            case "Microsoft-Windows-WHEA-Logger":
                var fatal = level <= 2;
                var part = message.Contains("PCI Express", StringComparison.OrdinalIgnoreCase) ? "a PCIe device"
                    : message.Contains("Processor", StringComparison.OrdinalIgnoreCase) || message.Contains("Machine Check", StringComparison.OrdinalIgnoreCase) ? "the CPU"
                    : message.Contains("Memory", StringComparison.OrdinalIgnoreCase) ? "the memory" : "the hardware";
                return new Problem(default, ProblemKind.Hardware, fatal, fatal ? $"Hardware error from {part}" : $"Corrected hardware error from {part}",
                    fatal ? "A hardware error Windows couldn't recover from." : "Fixed on the fly, so harmless now and then; many of them point to a failing or overclocked part.", id, provider);
            case "Display" when id == 4101:
                return new Problem(default, ProblemKind.Graphics, true, "Graphics driver reset",
                    "The graphics driver stopped responding and recovered (the screen went black for a moment). Often heat, an overclock or the driver.", id, provider);
            case "disk" or "stornvme" or "storahci" or "Ntfs":
                var disk = DiskNumber().Match(message) is { Success: true } d && int.TryParse(d.Groups[1].Value, out var n) ? n : -1;
                var which = disk < 0 ? "a drive" : disks?.GetValueOrDefault(disk) is { } model ? $"disk {disk} ({model} today)" : $"disk {disk}";
                var (title, detail) = (provider, id) switch
                {
                    ("Ntfs", _) => ($"File system damage on {which}", "Windows found damaged files or folders. Run a check of the drive (chkdsk)."),
                    (_, 7) => ($"Bad block on {which}", "A spot on the drive couldn't be read or written."),
                    (_, 51) => ($"Read or write error on {which}", "Often a USB drive pulled out while in use, or a loose cable; on an internal drive, a warning sign."),
                    (_, 153 or 154) => ($"Drive retried a read or write on {which}", "The drive answered slowly and Windows tried again."),
                    (_, 129) => ($"Drive stopped answering ({which})", "The drive's controller was reset."),
                    _ => ($"Drive controller error on {which}", "Often a USB drive or hub; on an internal drive, a warning sign.")
                };
                return new Problem(default, ProblemKind.Drive, level <= 2, title, detail, id, provider);
            case "Microsoft-Windows-Kernel-Processor-Power" when id == 37:
                return new Problem(default, ProblemKind.Slowdown, false, "CPU speed limited by the firmware",
                    "The PC's firmware held the CPU below full speed for a while (heat or power limits).", id, provider);
        }
        return null;
    }

    /// <summary>Kernel-Power 41 and EventLog 6008 usually describe the same restart: one is kept (pure, tested).</summary>
    public static List<Problem> Merge(List<Problem> list)
    {
        var crashes = list.Where(p => p.EventId == 41 && p.Kind == ProblemKind.Crash).Select(p => p.Time).ToList();
        return list.Where(p => !(p.EventId == 6008 && crashes.Any(t => (t - p.Time).Duration() < TimeSpan.FromMinutes(10))))
            .OrderByDescending(p => p.Time).ToList();
    }

    private static Dictionary<int, string> DiskNames()
    {
        var result = new Dictionary<int, string>();
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Index, Model FROM Win32_DiskDrive");
            foreach (var o in searcher.Get())
                using (o)
                    if (o["Index"] is uint i) result[(int)i] = (o["Model"] as string ?? "").Trim();
        }
        catch (Exception e) { Log.Write(e, "Disk names"); }
        return result;
    }

    private static string? BugCheckName(string code) => code.ToLowerInvariant().TrimStart('0', 'x') switch
    {
        "a" => "IRQL_NOT_LESS_OR_EQUAL: usually a driver.",
        "1a" => "MEMORY_MANAGEMENT: often the RAM or a driver.",
        "3b" => "SYSTEM_SERVICE_EXCEPTION: usually a driver.",
        "50" => "PAGE_FAULT_IN_NONPAGED_AREA: a driver or the RAM.",
        "7e" or "1000007e" => "SYSTEM_THREAD_EXCEPTION_NOT_HANDLED: usually a driver.",
        "9f" => "DRIVER_POWER_STATE_FAILURE: a driver failed at sleep or wake.",
        "d1" => "DRIVER_IRQL_NOT_LESS_OR_EQUAL: a driver.",
        "ef" => "CRITICAL_PROCESS_DIED: a vital Windows process ended.",
        "116" => "VIDEO_TDR_FAILURE: the graphics card or its driver.",
        "117" => "VIDEO_TDR_TIMEOUT_DETECTED: the graphics card or its driver.",
        "124" => "WHEA_UNCORRECTABLE_ERROR: a hardware error (CPU, RAM, heat or overclock).",
        "133" => "DPC_WATCHDOG_VIOLATION: a driver or a drive's firmware.",
        "139" => "KERNEL_SECURITY_CHECK_FAILURE: a driver or the RAM.",
        "13a" => "KERNEL_MODE_HEAP_CORRUPTION: a driver.",
        "1e" => "KMODE_EXCEPTION_NOT_HANDLED: usually a driver.",
        "7a" => "KERNEL_DATA_INPAGE_ERROR: the drive or its cable.",
        "f4" => "CRITICAL_OBJECT_TERMINATION: often the drive.",
        "19" => "BAD_POOL_HEADER: a driver or the RAM.",
        _ => null
    };

    [GeneratedRegex(@"bugcheck was:\s*(0x[0-9a-fA-F]+)", RegexOptions.IgnoreCase)]
    private static partial Regex BugCheckCode();

    [GeneratedRegex(@"\\Device\\Harddisk(\d+)\\", RegexOptions.IgnoreCase)]
    private static partial Regex DiskNumber();
}
