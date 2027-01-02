using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace CinecoreMac;

/// <summary>
/// Le due misure della scheda video che servono a GpuCalibration su Windows (sul Mac: Metal e IOKit), uguali per NVIDIA,
/// AMD e Intel: la prova di velocita' (nel processo di madVR, GpuBench.cs) e quanto e' occupata durante un film.
/// </summary>
internal static class WinGpu
{
    /// <summary>Miliardi di letture al secondo; 0 se la prova non riesce.</summary>
    public static double Bench(double seconds)
    {
        var (exit, output, _) = ProcessLauncher.Run(VideoHostClient.HostExecutable, new[] { "--gpu-bench", seconds.ToString(CultureInfo.InvariantCulture) },
            false, 8000, CancellationToken.None, adjustPriority: false);
        string text = Encoding.UTF8.GetString(output).Trim();
        if (exit == 0 && double.TryParse(text.Split('|')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double value)) return value;
        Console.Error.WriteLine("[calibrazione] prova GPU non riuscita: " + text);
        return 0;
    }

    private static double _last; private static long _lastAt = -1; private static int _reading;

    /// <summary>
    /// Quota della potenza piena usata adesso (0-1), null se non si sa. La percentuale di Windows da sola inganna: con poco
    /// lavoro la scheda abbassa la frequenza (RTX 3080, madVR: Basso 43% a 465 MHz, Ultra 49% a 1642). Qui e' percentuale
    /// per frequenza; se il driver non dice la frequenza vale la percentuale, che e' la stima prudente. La lettura si fa in
    /// sottofondo: torna l'ultima.
    /// </summary>
    public static double? Usage()
    {
        if (Interlocked.Exchange(ref _reading, 1) == 0)
            _ = Task.Run(() =>
            {
                try { if (Read() is double v) { _last = v; Volatile.Write(ref _lastAt, Environment.TickCount64); } }
                catch (Exception ex) { Console.Error.WriteLine("[calibrazione] uso della GPU non letto: " + ex.Message); }
                finally { Volatile.Write(ref _reading, 0); }
            });
        long at = Volatile.Read(ref _lastAt);
        return at >= 0 && Environment.TickCount64 - at < 3000 ? _last : null;
    }

    private static IntPtr _query, _counter;
    private static readonly Regex Luid = new(@"luid_0x([0-9A-Fa-f]+)_0x([0-9A-Fa-f]+)_phys_(\d+)_eng_(\d+)_", RegexOptions.Compiled);

    private static double? Read()
    {
        if (_query == IntPtr.Zero)
        {
            if (PdhOpenQuery(null, IntPtr.Zero, out _query) != 0) return null;
            if (PdhAddEnglishCounter(_query, @"\GPU Engine(*engtype_3D)\Utilization Percentage", IntPtr.Zero, out _counter) != 0) return null;
            PdhCollectQueryData(_query);
            return null; // la prima lettura serve solo da inizio
        }
        if (PdhCollectQueryData(_query) != 0) return null;
        uint size = 0;
        PdhGetFormattedCounterArray(_counter, 0x200 /* PDH_FMT_DOUBLE */, ref size, out _, IntPtr.Zero);
        if (size == 0) return null;
        IntPtr buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArray(_counter, 0x200, ref size, out uint count, buffer) != 0) return null;
            // Un valore per programma: si sommano per scheda e motore. La scheda e' quella che lavora di piu' (madVR).
            var sums = new Dictionary<(uint High, uint Low, uint Engine), double>();
            int step = Marshal.SizeOf<CounterItem>();
            for (int i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<CounterItem>(buffer + i * step);
                if (item.Status is not (0 or 1) || Luid.Match(Marshal.PtrToStringUni(item.Name) ?? "") is not { Success: true } m) continue;
                var key = (Convert.ToUInt32(m.Groups[1].Value, 16), Convert.ToUInt32(m.Groups[2].Value, 16), uint.Parse(m.Groups[4].Value));
                sums[key] = sums.GetValueOrDefault(key) + item.Value;
            }
            if (sums.Count == 0) return null;
            var top = sums.MaxBy(s => s.Value);
            return Math.Clamp(top.Value / 100 * (ClockShare(top.Key.High, top.Key.Low, top.Key.Engine) ?? 1), 0, 1);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    /// <summary>Frequenza di adesso rispetto alla massima (come la scheda Prestazioni di Windows), null se il driver non la dice.</summary>
    private static double? ClockShare(uint high, uint low, uint engine)
    {
        var open = new OpenAdapter { Low = low, High = (int)high };
        if (D3DKMTOpenAdapterFromLuid(ref open) != 0) return null;
        int size = Marshal.SizeOf<NodePerf>();
        IntPtr data = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(new NodePerf { Node = engine }, data, false);
            var query = new QueryAdapter { Adapter = open.Adapter, Type = 61 /* KMTQAITYPE_NODEPERFDATA */, Data = data, Size = (uint)size };
            if (D3DKMTQueryAdapterInfo(ref query) != 0) return null;
            var perf = Marshal.PtrToStructure<NodePerf>(data);
            return perf.Frequency > 0 && perf.Max > 0 ? Math.Min(1, perf.Frequency / (double)perf.Max) : null;
        }
        finally { Marshal.FreeHGlobal(data); D3DKMTCloseAdapter(ref open.Adapter); }
    }

    /// <summary>Per le prove: legge per qualche secondo e scrive i valori.</summary>
    internal static void Report() => Task.Run(() =>
    {
        for (int i = 0; i < 4; i++) { if (Read() is double v) Console.Error.WriteLine($"[calibrazione] uso reale {v * 100:0.0}%"); Thread.Sleep(1000); }
    });

    [StructLayout(LayoutKind.Sequential)] private struct CounterItem { public IntPtr Name; public uint Status; public double Value; }
    [StructLayout(LayoutKind.Sequential)] private struct OpenAdapter { public uint Low; public int High; public uint Adapter; }
    [StructLayout(LayoutKind.Sequential)] private struct QueryAdapter { public uint Adapter; public int Type; public IntPtr Data; public uint Size; }
    [StructLayout(LayoutKind.Sequential)] private struct NodePerf
    {
        public uint Node, Physical; public ulong Frequency, Max, MaxOverclock; public uint Voltage, VoltageMax, VoltageMaxOverclock; public ulong Transitions;
    }
    [DllImport("gdi32")] private static extern int D3DKMTOpenAdapterFromLuid(ref OpenAdapter open);
    [DllImport("gdi32")] private static extern int D3DKMTQueryAdapterInfo(ref QueryAdapter query);
    [DllImport("gdi32")] private static extern int D3DKMTCloseAdapter(ref uint adapter);
    [DllImport("pdh", CharSet = CharSet.Unicode)] private static extern uint PdhOpenQuery(string? source, IntPtr user, out IntPtr query);
    [DllImport("pdh", CharSet = CharSet.Unicode, EntryPoint = "PdhAddEnglishCounterW")] private static extern uint PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh")] private static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh", EntryPoint = "PdhGetFormattedCounterArrayW")] private static extern uint PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint size, out uint count, IntPtr items);
}
