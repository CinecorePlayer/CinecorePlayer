using System;
using System.IO;

namespace CinecoreMac;

internal static class NativeDiagnostics
{
    private static System.Threading.Timer? _pulse;
    private static int _pending;
    /// <summary>Che cosa stava facendo l'interfaccia (es. "serie: Nome"): accompagna le attese nel registro.</summary>
    public static volatile string Context = "";

    /// <summary>
    /// Attese del thread dell'interfaccia: nelle prove tutte quelle sopra 100 ms, nell'uso normale solo quelle sopra
    /// 250 ms (finiscono in app-*.log con quello che si stava facendo, per capire i rallentamenti segnalati).
    /// </summary>
    public static void WatchDispatcher()
    {
        if (_pulse != null) return;
        double threshold = double.TryParse(Environment.GetEnvironmentVariable("CINECORE_QA_UI_MS"), out var qaMs) ? qaMs : Environment.GetEnvironmentVariable("CINECORE_QA_SCRIPT") == null ? 250 : 100;
        _pulse = new System.Threading.Timer(_ =>
        {
            if (System.Threading.Interlocked.Exchange(ref _pending, 1) != 0)
            {
                // [NOI, 2026-11-26] Interfaccia ferma da piu' di 4 s (blocco vero, non un rallentamento): una sola volta per
                // blocco si salva lo stato di tutti i thread (sample di macOS) in Library/Logs/Cinecore, per sapere dove.
                long waited = System.Diagnostics.Stopwatch.GetTimestamp() - System.Threading.Volatile.Read(ref _pendingSince);
                if (waited > 4 * System.Diagnostics.Stopwatch.Frequency && System.Threading.Interlocked.Exchange(ref _hangReported, 1) == 0)
                    DumpHang();
                return;
            }
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            System.Threading.Volatile.Write(ref _pendingSince, start);
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                double ms = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (ms > threshold) Console.Error.WriteLine($"[ui] attesa dispatcher {ms:0} ms" + (Context.Length > 0 ? " (" + Context + ")" : ""));
                System.Threading.Volatile.Write(ref _hangReported, 0);
                System.Threading.Volatile.Write(ref _pending, 0);
            }, Avalonia.Threading.DispatcherPriority.Input);
        }, null, 100, threshold < 100 ? 20 : 100);
    }
    private static long _pendingSince;
    private static int _hangReported;

    private static void DumpHang()
    {
        try
        {
            string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Logs", "Cinecore");
            Directory.CreateDirectory(directory);
            string file = Path.Combine(directory, $"blocco-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            Console.Error.WriteLine($"[ui] interfaccia ferma da oltre 4 s" + (Context.Length > 0 ? " (" + Context + ")" : "") + ": stato dei thread in " + file);
            // Non dal thread del timer: sample dura qualche secondo. Shell gia' pronte di ProcessLauncher (niente fork dell'app).
            new System.Threading.Thread(() =>
            {
                try { ProcessLauncher.Run("/usr/bin/sample", new[] { Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture), "3", "-file", file }, false, 30000, System.Threading.CancellationToken.None, adjustPriority: false); }
                catch { }
            }) { IsBackground = true, Name = "hang dump" }.Start();
        }
        catch { }
    }

    public static void Crash(Exception error)
    {
        try
        {
            string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Logs", "Cinecore");
            Directory.CreateDirectory(directory);
            // Solo tipo, parametro e stack: i messaggi possono contenere indirizzi o credenziali.
            string details = DateTimeOffset.Now.ToString("O") + " " + error.GetType().FullName;
            if (error is ArgumentException argument) details += " parameter=" + argument.ParamName;
            details += Environment.NewLine + error.StackTrace + Environment.NewLine;
            File.AppendAllText(Path.Combine(directory, "native-crash.log"), details);
        }
        catch { }
    }
}
