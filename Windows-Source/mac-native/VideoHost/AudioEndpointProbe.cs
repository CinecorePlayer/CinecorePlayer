using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace CinecoreVideoHost;

/// <summary>
/// Prova l'uscita audio predefinita prima di affidarla a MPC Audio Renderer. Con un'uscita che Windows elenca ma non
/// riesce ad aprire (scheda USB scollegata a meta', S/PDIF senza segnale) il suo collegamento restava fermo 41 secondi
/// e il film non partiva: qui si aspetta poco e, se non risponde, si usa il renderer audio normale.
/// </summary>
internal static class AudioEndpointProbe
{
    private const int LimitMs = 2500;

    /// <summary>False se l'uscita predefinita non si apre o non risponde in tempo. In dubbio (API assente) true.</summary>
    public static bool DefaultOutputOpens()
    {
        var clock = Stopwatch.StartNew();
        // Su un thread a parte: se Windows resta fermo, quel thread si abbandona (il processo vive quanto il film).
        var probe = Task.Run(Open);
        if (!probe.Wait(LimitMs)) { Out.Line($"info uscita audio predefinita: nessuna risposta in {LimitMs} ms"); return false; }
        if (probe.Result < 0) Out.Line($"info uscita audio predefinita: non si apre (0x{probe.Result:X8}, {clock.ElapsedMilliseconds} ms)");
        return probe.Result >= 0;
    }

    private static int Open()
    {
        object? enumerator = null; IMMDevice? device = null; IAudioClient? client = null; IntPtr format = IntPtr.Zero;
        try
        {
            enumerator = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"), true)!);
            int hr = ((IMMDeviceEnumerator)enumerator!).GetDefaultAudioEndpoint(0, 0, out device);
            if (hr < 0) return hr;
            var iid = typeof(IAudioClient).GUID;
            hr = device.Activate(ref iid, 23, IntPtr.Zero, out object opened);
            if (hr < 0) return hr;
            client = (IAudioClient)opened;
            hr = client.GetMixFormat(out format);
            if (hr < 0) return hr;
            hr = client.Initialize(0, 0, 500000, 0, format, IntPtr.Zero);
            // 0x8889000A: un altro programma la usa in esclusiva. L'uscita funziona, decide il renderer.
            return hr == unchecked((int)0x8889000A) ? 0 : hr;
        }
        catch { return 0; }
        finally
        {
            if (format != IntPtr.Zero) Marshal.FreeCoTaskMem(format);
            if (client != null) Marshal.ReleaseComObject(client);
            if (device != null) Marshal.ReleaseComObject(device);
            if (enumerator != null) Marshal.ReleaseComObject(enumerator);
        }
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object opened);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, int flags, long buffer, long period, IntPtr format, IntPtr session);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint frames);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
    }
}
