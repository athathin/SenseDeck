using System.Runtime.InteropServices;

namespace SenseDeck.Services;

/// <summary>
/// One Windows performance counter (pdh.dll), by its English path. Rates need two reads: the first <see cref="Read"/> or
/// <see cref="ReadAll"/> after opening gives nothing. Not thread-safe: use one per thread.
/// </summary>
internal sealed class Pdh : IDisposable
{
    private const uint FormatDouble = 0x200, NoCap100 = 0x8000;

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhOpenQuery(string? source, IntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")] private static extern int PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")] private static extern int PdhGetFormattedCounterValue(IntPtr counter, uint format, IntPtr type, out Value value);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint size, out uint count, IntPtr items);
    [DllImport("pdh.dll")] private static extern int PdhCloseQuery(IntPtr query);

    /// <summary>PDH_FMT_COUNTERVALUE: status, then (8-byte aligned) the double.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Value { public uint Status; public double Double; }

    private IntPtr _query, _counter;
    private readonly bool _ok;
    private IntPtr _buffer;
    private int _bufferSize;

    public Pdh(string path)
    {
        _ok = PdhOpenQuery(null, IntPtr.Zero, out _query) == 0 && PdhAddEnglishCounter(_query, path, IntPtr.Zero, out _counter) == 0;
        if (_ok) PdhCollectQueryData(_query);
    }

    /// <summary>The counter's value now (one instance), or null.</summary>
    public double? Read()
    {
        if (!_ok || PdhCollectQueryData(_query) != 0) return null;
        return PdhGetFormattedCounterValue(_counter, FormatDouble, IntPtr.Zero, out var v) == 0 && v.Status == 0 ? v.Double : null;
    }

    /// <summary>Every instance's value now (a "(*)" path), skipping instances under <paramref name="floor"/>.</summary>
    public List<(string Instance, double Value)> ReadAll(double floor = double.MinValue)
    {
        var result = new List<(string, double)>();
        if (!_ok || PdhCollectQueryData(_query) != 0) return result;
        uint size = 0;
        PdhGetFormattedCounterArray(_counter, FormatDouble | NoCap100, ref size, out _, IntPtr.Zero);
        if (size == 0) return result;
        if (size > _bufferSize)
        {
            if (_buffer != IntPtr.Zero) Marshal.FreeHGlobal(_buffer);
            _bufferSize = (int)size + 16384;   // room for a few more instances next time
            _buffer = Marshal.AllocHGlobal(_bufferSize);
        }
        size = (uint)_bufferSize;
        if (PdhGetFormattedCounterArray(_counter, FormatDouble | NoCap100, ref size, out var count, _buffer) != 0) return result;
        for (var i = 0; i < count; i++)
        {
            var item = _buffer + i * 24;   // PDH_FMT_COUNTERVALUE_ITEM: name pointer, status (+ pad), double
            if (Marshal.ReadInt32(item, 8) != 0) continue;
            var value = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, 16));
            if (value < floor) continue;
            result.Add((Marshal.PtrToStringUni(Marshal.ReadIntPtr(item)) ?? "", value));
        }
        return result;
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero) PdhCloseQuery(_query);
        _query = IntPtr.Zero;
        if (_buffer != IntPtr.Zero) Marshal.FreeHGlobal(_buffer);
        _buffer = IntPtr.Zero;
    }
}
