using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace SenseDeck.Services;

/// <summary>
/// Windows' power mode (Settings › System › Power: best power efficiency, balanced, best performance). These are "overlays" on the
/// Balanced power plan, set through powrprof (the same calls Settings uses). Windows keeps the mode per power source: setting it
/// changes the mode of the source in use now.
/// </summary>
internal static class PowerMode
{
    public static readonly string[] Names = ["Best power efficiency", "Balanced", "Best performance"];

    private static readonly Guid[] Overlays =
    [
        new("961cc777-2547-4f9d-8174-7d86181b8a7a"),
        Guid.Empty,
        new("ded574b5-45a0-4f42-8737-46345c09c238")
    ];

    private static readonly Guid BalancedPlan = new("381b4222-f694-41f0-9685-ff5bb260df2e");

    [DllImport("powrprof.dll")] private static extern uint PowerGetEffectiveOverlayScheme(out Guid overlay);
    [DllImport("powrprof.dll")] private static extern uint PowerSetActiveOverlayScheme(Guid overlay);
    [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr mem);

    /// <summary>The mode now (0–2), or -1 when Windows doesn't say (or it's something else).</summary>
    public static int Current
    {
        get
        {
            try { return PowerGetEffectiveOverlayScheme(out var g) == 0 ? Of(g) : -1; }
            catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException) { return -1; }
        }
    }

    /// <summary>Index of an overlay GUID (pure, tested); the old "better performance" slider position counts as balanced.</summary>
    public static int Of(Guid g) =>
        Array.IndexOf(Overlays, g) is var i and >= 0 ? i : g == new Guid("3af9b8d9-7c97-431d-ad78-34a8bfea439f") ? 1 : -1;

    public static bool Set(int mode)
    {
        if (mode is < 0 or > 2) return false;
        try
        {
            var r = PowerSetActiveOverlayScheme(Overlays[mode]);
            if (r != 0) Log.Write($"Power mode: PowerSetActiveOverlayScheme returned {r}");
            return r == 0;
        }
        catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException)
        {
            Log.Write(e, "Power mode");
            return false;
        }
    }

    /// <summary>The modes only work on the Balanced power plan (a maker's own plan or "High performance" ignores them).</summary>
    public static bool OnBalancedPlan
    {
        get
        {
            try
            {
                if (PowerGetActiveScheme(IntPtr.Zero, out var p) != 0) return true;
                var g = Marshal.PtrToStructure<Guid>(p);
                LocalFree(p);
                return g == BalancedPlan;
            }
            catch { return true; }
        }
    }

    public static bool PluggedIn => Forms.SystemInformation.PowerStatus.PowerLineStatus != Forms.PowerLineStatus.Offline;

    /// <summary>The mode wanted for a power source (-1 = leave it alone).</summary>
    public static int Wanted(Settings s, bool pluggedIn) => pluggedIn ? s.PowerOnAc : s.PowerOnBattery;
}
