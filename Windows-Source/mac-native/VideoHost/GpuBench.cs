using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace CinecoreVideoHost;

/// <summary>
/// "--gpu-bench": velocita' vera della scheda video per il preset Automatico di madVR su Windows (GpuCalibration.cs), come
/// MacGpuBench.m sul Mac: 64 letture per pixel pesate da una curva, a 16 bit in virgola mobile. Sta nel processo di madVR
/// cosi' gira sulla stessa scheda (portatili con due schede). Conta il lavoro piu' veloce, misurato dalla GPU: un'altra
/// app puo' solo rallentare, e all'inizio la scheda sta ancora salendo di frequenza.
/// </summary>
internal static class GpuBench
{
    private const string Shader = @"
Texture2D<float4> src : register(t0); RWTexture2D<float4> dst : register(u0);
[numthreads(16,16,1)] void main(uint3 id : SV_DispatchThreadID) {
  float2 p = float2(id.xy) * 1.37 + 0.31, base = floor(p), f = p - base; float4 sum = 0; float total = 0;
  [unroll] for (int y = -3; y <= 4; y++) [unroll] for (int x = -3; x <= 4; x++) {
    float d = length(float2(x, y) - f);
    float w = d < 3.24 ? sin(d * 3.1 + 0.01) * cos(d * 0.97) / (d + 0.01) : 0;
    sum += src.Load(int3(min(int2(base) + int2(x, y), int2(1279, 719)), 0)) * w; total += w; }
  dst[id.xy] = sum / max(abs(total), 0.001); }";

    [DllImport("d3dcompiler_47.dll")] private static extern int D3DCompile(byte[] source, nint length, IntPtr name, IntPtr defines, IntPtr include,
        [MarshalAs(UnmanagedType.LPStr)] string entry, [MarshalAs(UnmanagedType.LPStr)] string target, uint flags1, uint flags2, out IntPtr code, IntPtr errors);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate IntPtr BlobPointer(IntPtr blob);

    /// <summary>Stampa "miliardi di letture al secondo|scheda"; codice 0 se riesce.</summary>
    public static int Run(double seconds)
    {
        try
        {
            D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.None, null!, out ID3D11Device? device, out ID3D11DeviceContext? context).CheckError();
            using var _ = device!; using var __ = context!;
            using var dxgi = device!.QueryInterface<IDXGIDevice>(); using var adapter = dxgi.GetAdapter();
            byte[] source = Encoding.ASCII.GetBytes(Shader);
            Marshal.ThrowExceptionForHR(D3DCompile(source, source.Length, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, "main", "cs_5_0", 1 << 15, 0, out IntPtr blob, IntPtr.Zero));
            IntPtr table = Marshal.ReadIntPtr(blob);
            IntPtr code = Marshal.GetDelegateForFunctionPointer<BlobPointer>(Marshal.ReadIntPtr(table, 3 * IntPtr.Size))(blob);
            byte[] bytes = new byte[(int)Marshal.GetDelegateForFunctionPointer<BlobPointer>(Marshal.ReadIntPtr(table, 4 * IntPtr.Size))(blob)];
            Marshal.Copy(code, bytes, 0, bytes.Length); Marshal.Release(blob);
            using var shader = device.CreateComputeShader(bytes);
            const int W = 1280, H = 720, Passes = 6;
            var about = new Texture2DDescription(Format.R16G16B16A16_Float, W, H, 1, 1, BindFlags.ShaderResource | BindFlags.UnorderedAccess);
            using var a = device.CreateTexture2D(about); using var b = device.CreateTexture2D(about);
            using var readA = device.CreateShaderResourceView(a); using var readB = device.CreateShaderResourceView(b);
            using var writeA = device.CreateUnorderedAccessView(a); using var writeB = device.CreateUnorderedAccessView(b);
            using var span = device.CreateQuery(new QueryDescription(QueryType.TimestampDisjoint));
            using var from = device.CreateQuery(new QueryDescription(QueryType.Timestamp));
            using var to = device.CreateQuery(new QueryDescription(QueryType.Timestamp));
            context!.CSSetShader(shader);
            double best = 0; int jobs = 0;
            var clock = Stopwatch.StartNew();
            // Una scheda lenta fa pochi giri nel tempo previsto: si va avanti finche' sono almeno quattro (al massimo 4 s),
            // altrimenti proprio le schede che ne hanno piu' bisogno restavano senza misura.
            while (clock.Elapsed.TotalSeconds < Math.Clamp(seconds, 0.1, 2) || (jobs < 4 && clock.Elapsed.TotalSeconds < 4))
            {
                context.Begin(span); context.End(from);
                for (int i = 0; i < Passes; i++)
                {
                    context.CSSetUnorderedAccessView(0, null); context.CSSetShaderResource(0, null);
                    context.CSSetShaderResource(0, (i & 1) == 0 ? readA : readB); context.CSSetUnorderedAccessView(0, (i & 1) == 0 ? writeB : writeA);
                    context.Dispatch(W / 16, H / 16, 1);
                }
                context.End(to); context.End(span); context.Flush();
                QueryDataTimestampDisjoint info; ulong start, end;
                while (!context.GetData(span, AsyncGetDataFlags.None, out info)) { if (clock.Elapsed.TotalSeconds > 5) return 2; System.Threading.Thread.Yield(); }
                if (!context.GetData(from, AsyncGetDataFlags.None, out start) || !context.GetData(to, AsyncGetDataFlags.None, out end)) continue;
                if (info.Disjoint || end <= start) continue;
                best = Math.Max(best, Passes * (double)W * H * 64 / ((end - start) / (double)info.Frequency) / 1e9); jobs++;
            }
            if (jobs == 0) return 2;
            Console.WriteLine(best.ToString("0.00", CultureInfo.InvariantCulture) + "|" + adapter.Description.Description.TrimEnd('\0'));
            return 0;
        }
        catch (Exception ex) { Console.WriteLine("errore " + ex.GetType().Name + ": " + ex.Message); return 3; }
    }
}
