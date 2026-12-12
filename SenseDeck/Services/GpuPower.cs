using System.Runtime.InteropServices;

namespace SenseDeck.Services;

/// <summary>
/// Whether a laptop's graphics card is asleep, asked of Windows (the device's power state) without waking it. Reading an NVIDIA or AMD
/// card through its driver wakes it (an RTX 3060 Laptop GPU then uses ~30 W more), so a sleeping one is left alone.
/// </summary>
internal static class GpuPower
{
    private static readonly Guid DisplayClass = new("4d36e968-e325-11ce-bfc1-08002be10318");
    private static List<string>? _devices;

    /// <summary>The display adapters' device ids (read once).</summary>
    private static List<string> Devices => _devices ??= ReadDevices();

    /// <summary>True when every graphics device of this vendor ("VEN_10DE" NVIDIA, "VEN_1002" AMD) is in D3 (asleep).</summary>
    public static bool Asleep(string vendor)
    {
        var any = false;
        foreach (var id in Devices)
        {
            if (!id.Contains(vendor, StringComparison.OrdinalIgnoreCase)) continue;
            any = true;
            if (State(id) != 4) return false;   // PowerDeviceD3
        }
        return any;
    }

    /// <summary>A device's most recent power state: 1 = D0 (on) … 4 = D3 (asleep); &lt;= 0 when it can't be read.</summary>
    public static int State(string id)
    {
        try
        {
            if (CM_Locate_DevNodeW(out var node, id, 0) != 0) return -1;
            var key = new DevPropKey { Fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Pid = 32 };   // DEVPKEY_Device_PowerData
            var buffer = new byte[64];
            var size = buffer.Length;
            if (CM_Get_DevNode_PropertyW(node, ref key, out _, buffer, ref size, 0) != 0 || size < 8) return -2;
            return BitConverter.ToInt32(buffer, 4);   // CM_POWER_DATA.PD_MostRecentPowerState
        }
        catch { return -3; }
    }

    private static List<string> ReadDevices()
    {
        var list = new List<string>();
        try
        {
            var guid = DisplayClass;
            var set = SetupDiGetClassDevsW(ref guid, null, IntPtr.Zero, 0x2);   // DIGCF_PRESENT
            if (set == new IntPtr(-1)) return list;
            try
            {
                var info = new SpDevInfoData { Size = Marshal.SizeOf<SpDevInfoData>() };
                var buffer = new char[512];
                for (uint i = 0; SetupDiEnumDeviceInfo(set, i, ref info); i++)
                    if (SetupDiGetDeviceInstanceIdW(set, ref info, buffer, buffer.Length, out var length))
                        list.Add(new string(buffer, 0, Math.Max(0, length - 1)));
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
        }
        catch (Exception e) { Log.Write(e, "Display devices"); }
        return list;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DevPropKey { public Guid Fmtid; public uint Pid; }

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDevInfoData { public int Size; public Guid ClassGuid; public uint DevInst; public IntPtr Reserved; }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNodeW(out uint node, string id, int flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_DevNode_PropertyW(uint node, ref DevPropKey key, out uint type, byte[] buffer, ref int size, int flags);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, string? enumerator, IntPtr parent, int flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref SpDevInfoData data);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInstanceIdW(IntPtr set, ref SpDevInfoData data, char[] id, int size, out int required);

    [DllImport("setupapi.dll")]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
}
