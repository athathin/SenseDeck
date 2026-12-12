using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace SenseDeck.Services;

/// <summary>
/// Puts the graphics card under full load for the stress test: a compute shader (compiled by Windows' own d3dcompiler_47.dll)
/// dispatched over and over through Direct3D 11 on the chosen card (the dedicated one first). Each batch is sized to take about
/// 40 ms, well under Windows' 2-second limit for a GPU job. The COM calls go through the interfaces' function tables (no wrapper
/// library); a failure just means no GPU load (<see cref="Error"/> says why).
/// </summary>
internal sealed unsafe class GpuLoad : IDisposable
{
    private const string Shader = """
        RWStructuredBuffer<float> o : register(u0);
        [numthreads(256, 1, 1)]
        void main(uint3 id : SV_DispatchThreadID)
        {
            float a = id.x * 0.000013 + 0.1, b = 0.99991, c = 0.50013;
            [loop] for (int i = 0; i < 2048; i++)
            {
                a = mad(a, b, c); b = mad(b, c, -a) * 0.5 + 0.5; c = mad(c, a, b) * 0.25 + 0.25;
                a = frac(a); b = frac(b); c = frac(c);
            }
            o[id.x & 65535] = a + b + c;
        }
        """;

    private Thread? _thread;
    private volatile bool _stop;

    /// <summary>The card used ("NVIDIA GeForce RTX 3060 Laptop GPU"), once started.</summary>
    public string? Adapter { get; private set; }
    public string? Error { get; private set; }

    public void Start()
    {
        if (_thread is not null) return;
        _stop = false;
        var ready = new ManualResetEventSlim();
        _thread = new Thread(() => Run(ready)) { IsBackground = true, Name = "SenseDeck GPU stress" };
        _thread.Start();
        ready.Wait(TimeSpan.FromSeconds(10));
    }

    public void Dispose()
    {
        _stop = true;
        _thread?.Join(5000);
        _thread = null;
    }

    // ---------- Direct3D 11 ----------

    [DllImport("dxgi.dll")] private static extern int CreateDXGIFactory1(in Guid riid, out IntPtr factory);
    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, IntPtr levels, uint levelCount,
                                                uint sdk, out IntPtr device, out int level, out IntPtr context);
    [DllImport("d3dcompiler_47.dll", CharSet = CharSet.Ansi)]
    private static extern int D3DCompile(byte[] src, IntPtr size, string? name, IntPtr defines, IntPtr include, string entry, string target,
                                         uint flags1, uint flags2, out IntPtr code, out IntPtr errors);

    private static readonly Guid IidFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");

    private static void** V(IntPtr p) => *(void***)p;
    private static uint Release(IntPtr p) => p == IntPtr.Zero ? 0 : ((delegate* unmanaged[Stdcall]<IntPtr, uint>)V(p)[2])(p);

    private void Run(ManualResetEventSlim ready)
    {
        IntPtr factory = 0, adapter = 0, device = 0, context = 0, blob = 0, errors = 0, shader = 0, buffer = 0, uav = 0, query = 0;
        try
        {
            Check(CreateDXGIFactory1(IidFactory1, out factory), "DXGI");
            // the dedicated card (NVIDIA 0x10DE, AMD 0x1002) if there is one, else the first hardware card
            var cards = new List<(IntPtr Ptr, string Name, uint Vendor)>();
            var desc = stackalloc byte[320];
            for (uint i = 0; ; i++)
            {
                IntPtr a;
                if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)V(factory)[12])(factory, i, &a) != 0) break;   // EnumAdapters1
                ((delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)V(a)[10])(a, desc);   // GetDesc1 (DXGI_ADAPTER_DESC1)
                if ((*(uint*)(desc + 304) & 2) != 0) { Release(a); continue; }   // software adapter
                cards.Add((a, new string((char*)desc).Trim(), *(uint*)(desc + 256)));
            }
            var chosen = cards.FirstOrDefault(c => c.Vendor is 0x10DE or 0x1002);
            if (chosen.Ptr == 0 && cards.Count > 0) chosen = cards[0];
            foreach (var c in cards.Where(c => c.Ptr != chosen.Ptr)) Release(c.Ptr);
            var pick = chosen.Ptr;
            var pickName = chosen.Name;
            if (pick == 0) throw new InvalidOperationException("No graphics card found.");
            adapter = pick;
            Adapter = pickName;

            Check(D3D11CreateDevice(adapter, 0, 0, 0, 0, 0, 7, out device, out var level, out context), "Direct3D 11");
            if (level < 0xb000) throw new InvalidOperationException("The graphics card doesn't support compute shaders (Direct3D 11).");

            var src = Encoding.ASCII.GetBytes(Shader);
            if (D3DCompile(src, (IntPtr)src.Length, "stress", 0, 0, "main", "cs_5_0", 1 << 15, 0, out blob, out errors) != 0)
            {
                var message = errors == 0 ? "" : Marshal.PtrToStringAnsi((IntPtr)((delegate* unmanaged[Stdcall]<IntPtr, void*>)V(errors)[3])(errors)) ?? "";
                throw new InvalidOperationException("The shader didn't compile: " + message);
            }
            var code = ((delegate* unmanaged[Stdcall]<IntPtr, void*>)V(blob)[3])(blob);
            var codeSize = ((delegate* unmanaged[Stdcall]<IntPtr, nuint>)V(blob)[4])(blob);
            Check(((delegate* unmanaged[Stdcall]<IntPtr, void*, nuint, IntPtr, IntPtr*, int>)V(device)[18])(device, code, codeSize, 0, &shader), "CreateComputeShader");

            // D3D11_BUFFER_DESC: 64K floats, default usage, unordered access, structured (stride 4)
            var bufferDesc = stackalloc uint[] { 65536 * 4, 0, 0x80, 0, 0x40, 4 };
            Check(((delegate* unmanaged[Stdcall]<IntPtr, uint*, void*, IntPtr*, int>)V(device)[3])(device, bufferDesc, null, &buffer), "CreateBuffer");
            Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void*, IntPtr*, int>)V(device)[8])(device, buffer, null, &uav), "CreateUnorderedAccessView");
            var queryDesc = stackalloc uint[] { 0, 0 };   // D3D11_QUERY_EVENT
            Check(((delegate* unmanaged[Stdcall]<IntPtr, uint*, IntPtr*, int>)V(device)[24])(device, queryDesc, &query), "CreateQuery");

            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void*, uint, void>)V(context)[69])(context, shader, null, 0);   // CSSetShader
            var views = stackalloc IntPtr[] { uav };
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, uint*, void>)V(context)[68])(context, 0, 1, views, null);   // CSSetUnorderedAccessViews
            ready.Set();

            uint groups = 32;
            var watch = new Stopwatch();
            while (!_stop)
            {
                watch.Restart();
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint, void>)V(context)[41])(context, groups, 1, 1);   // Dispatch
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)V(context)[28])(context, query);                     // End
                ((delegate* unmanaged[Stdcall]<IntPtr, void>)V(context)[111])(context);                                    // Flush
                // GetData: 0 = done, 1 = still working
                while (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void*, uint, uint, int>)V(context)[29])(context, query, null, 0, 0) == 1)
                {
                    if (_stop) break;
                    Thread.Sleep(1);
                }
                var ms = watch.Elapsed.TotalMilliseconds;
                // about 40 ms a batch: busy all the time, never close to Windows' 2-second timeout
                if (ms < 25 && groups < 1 << 20) groups *= 2;
                else if (ms > 80 && groups > 1) groups = Math.Max(1, (uint)(groups * 40 / ms));
            }
        }
        catch (Exception e)
        {
            Error = e.Message;
            Log.Write(e, "GPU stress");
        }
        finally
        {
            ready.Set();
            if (context != 0) ((delegate* unmanaged[Stdcall]<IntPtr, void>)V(context)[110])(context);   // ClearState
            foreach (var p in new[] { query, uav, buffer, shader, blob, errors, context, device, adapter, factory }) Release(p);
        }
    }

    private static void Check(int hr, string what)
    {
        if (hr < 0) throw new InvalidOperationException($"{what} failed (0x{hr:X8}).");
    }
}
