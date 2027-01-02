using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace CinecoreMac;

/// <summary>
/// Quanto regge QUESTO Mac, per il preset Automatico di madVR (RenderAuto). Conta il comportamento, non il modello:
/// - punto di partenza: una prova Metal di 0,25 s (mac/MacGpuBench.m) prima del film, solo le prime volte e a piena
///   potenza; vale il risultato migliore, cosi' una GPU occupata da altro non abbassa la stima per sempre. Per il
///   risparmio energetico si parte dalla stessa potenza, con il budget di quello stato (RenderAuto): una prova fatta li'
///   dipende troppo da cosa gira in sottofondo;
/// - poi i film: ogni secondo uso della GPU e fotogrammi persi, riassunti ogni 20 s. Un film che scorre pulito con la GPU
///   libera a meta' dimostra che il Mac regge di piu' e il limite sale; uno che perde fotogrammi, subito o dopo mezz'ora
///   quando un Mac senza ventola si scalda, lo abbassa. Dopo 30 minuti di campioni su
///   almeno 3 film, con l'ultimo pulito, il valore diventa definitivo (gpu-samples.json).
/// Su Windows (2027-01-02) la stessa cosa: la prova e' Direct3D 11 e l'uso della scheda e' corretto per la frequenza (WinGpu).
/// </summary>
internal static class GpuCalibration
{
#if CINECORE_WINDOWS
    private static double CinecoreGpuBench(double seconds) => WinGpu.Bench(seconds);
    /// <summary>La scheda su cui sono misurati i costi di RenderAuto su Windows (RTX 3080). Le altre si misurano da sole.</summary>
    private const double Reference = 302;
#else
    [DllImport("libCinecoreGlass.dylib")] private static extern double CinecoreGpuBench(double seconds);

    /// <summary>MacBook Air M4 (GPU 10 core) a piena potenza: il Mac su cui sono misurati i costi di RenderAuto.</summary>
    private const double Reference = 52.3;
#endif
    private const int Version = 1, Samples = 3, KeepRuns = 60, KeepDays = 60;
    // CINECORE_QA_WINDOW: finestre piu' corte (prove).
    private static readonly int WindowSeconds = int.TryParse(Environment.GetEnvironmentVariable("CINECORE_QA_WINDOW"), out int qa) ? qa : 20;
    private static Task? _running;
    private static string State(bool lowPower) => lowPower ? "low" : "full";
    private static string Identity => $"{Version}/{MacHardware.Chip}/{MacHardware.GpuCores}";

    /// <summary>Potenza della GPU dalla prova, 1 = Mac delle misure. 0 = mai misurata.</summary>
    public static double Score =>
        // CINECORE_QA_GPU=0.4: finge un Mac piu' lento o piu' veloce (prove).
        double.TryParse(Environment.GetEnvironmentVariable("CINECORE_QA_GPU"), NumberStyles.Float, CultureInfo.InvariantCulture, out double forced)
            ? forced : Saved.Best;

    private static (double Best, int Count) Saved
    {
        get
        {
            var p = MacSettings.Get("gpuBench", "").Split('|');
            return p.Length == 3 && p[0] == Identity && double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double best)
                && int.TryParse(p[2], out int count) ? (best, count) : (0, 0);
        }
    }

    /// <summary>
    /// Prova la GPU se serve, una volta per sessione. Un secondo avvio mentre la prova gira aspetta la stessa: altrimenti il
    /// motore partiva e falsava la misura.
    /// </summary>
    public static Task MeasureAsync() => RenderAuto.ReducedPower || MacPower.ThermalState > 0 || Saved.Count >= Samples ? Task.CompletedTask : _running ??= RunAsync();

    private static async Task RunAsync()
    {
        double value = 0;
        try { value = await Task.Run(() => CinecoreGpuBench(0.25)) / Reference; }
        catch (Exception ex) { Console.Error.WriteLine("[calibrazione] prova GPU non disponibile: " + ex.Message); } // il film parte lo stesso
        if (RenderAuto.ReducedPower) return;
        // Anche un tentativo fallito conta: dopo tre non si fa piu' aspettare ogni film (resta la stima dal modello).
        var (best, count) = Saved;
        best = Math.Max(best, value > 0 ? value : 0); count++;
        MacSettings.Set("gpuBench", string.Create(CultureInfo.InvariantCulture, $"{Identity}|{best:0.0000}|{count}"));
        Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"[calibrazione] GPU {value:0.000} (migliore {best:0.000}, prova {count} di {Samples})"));
    }

    // ---------------------------------------------------------------- comportamento durante i film

    /// <summary>Una visione: carico in unita' del Mac delle misure (costo del livello / budget a potenza 1).</summary>
    internal sealed class Run
    {
        public string Gpu { get; set; } = "";
        public string Film { get; set; } = "";       // solo un'impronta
        public DateTime Day { get; set; }
        public bool LowPower { get; set; }
        public bool Downscale { get; set; }          // riduzione e ingrandimento hanno costi stimati diversi: non si mescolano
        public double Load { get; set; }
        public int Windows { get; set; }
        public int BadWindows { get; set; }
        /// <summary>Uso della GPU (0-1), media delle finestre senza fotogrammi persi.</summary>
        public double Usage { get; set; }
        public bool Failed { get; set; }
    }

    /// <summary>Calibrazione finita per uno stato: da qui il valore non cambia piu'.</summary>
    internal sealed class Final
    {
        public string Gpu { get; set; } = "";
        public bool LowPower { get; set; }
        public bool Downscale { get; set; }
        public double Power { get; set; }
        public DateTime Day { get; set; }
    }

    internal sealed class Store { public List<Final> Finals { get; set; } = new(); public List<Run> Runs { get; set; } = new(); }

    // Periodo variabile: finche' non ci sono 30 minuti di campioni su almeno 3 film.
    private const int FinalFilms = 3;
    private static int FinalWindows => WindowSeconds < 20 ? 18 : 90; // finestre corte: solo nelle prove

    private static string RunsPath => Path.Combine(LibraryStore.AppDataDir, "gpu-samples.json");
    private static Store? _store;
    private static Store Data
    {
        get
        {
            if (_store != null) return _store;
            try { _store = File.Exists(RunsPath) ? JsonSerializer.Deserialize<Store>(File.ReadAllText(RunsPath)) : null; }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
            _store ??= new();
            _store.Finals.RemoveAll(f => f.Gpu != Identity); // dati passati da un altro Mac
            _store.Runs.RemoveAll(r => r.Gpu != Identity || (DateTime.UtcNow - r.Day).TotalDays > KeepDays);
            return _store;
        }
    }
    private static List<Run> Runs => Data.Runs;

    private static Final? Definitive(bool lowPower, bool downscale) => Data.Finals.FirstOrDefault(f => f.LowPower == lowPower && f.Downscale == downscale);

    /// <summary>Campioni a sufficienza e l'ultimo film scorre pulito: il valore diventa definitivo.</summary>
    private static void TryFinish(Run last)
    {
        if (last.Failed || last.BadWindows > 0 || Definitive(last.LowPower, last.Downscale) != null) return;
        var known = Runs.Where(r => r.LowPower == last.LowPower && r.Downscale == last.Downscale).ToList();
        if (known.Sum(r => r.Windows) < FinalWindows || known.Select(r => r.Film).Distinct().Count() < FinalFilms) return;
        double power = Estimate(last.LowPower, last.Downscale, RenderAuto.StartingPower);
        if (!(power > 0)) return;
        Data.Finals.Add(new Final { Gpu = Identity, LowPower = last.LowPower, Downscale = last.Downscale, Power = power, Day = DateTime.UtcNow });
        Runs.RemoveAll(r => r.LowPower == last.LowPower && r.Downscale == last.Downscale);
        _run = null;
        Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"[calibrazione] definitiva: {State(last.LowPower)}, {(last.Downscale ? "riduzione" : "ingrandimento")}, potenza {power:0.00}"));
    }

    private static void SaveRuns()
    {
        try
        {
            Directory.CreateDirectory(LibraryStore.AppDataDir);
            File.WriteAllText(RunsPath + ".tmp", JsonSerializer.Serialize(Data));
            File.Move(RunsPath + ".tmp", RunsPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.Error.WriteLine("[calibrazione] campioni non salvati: " + ex.Message); }
    }

    private static Run? _run;
    private static readonly List<double> UsageWindow = new();
    private static int _windowStartDrops, _seconds;
    private static double _sessionLow = double.MaxValue, _sessionFull = double.MaxValue;

    /// <summary>Comincia una visione con Automatico. Il file si scrive solo dopo il primo minuto buono.</summary>
    public static void Begin(string film, bool lowPower, bool downscale, double load) => _run = new Run
    {
        Gpu = Identity, Day = DateTime.UtcNow, LowPower = lowPower, Downscale = downscale, Load = load,
        Film = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(film)))[..12],
    };

    /// <summary>Riproduzione ferma, salto o avvio: la finestra in corso non vale.</summary>
    public static void Interrupt() { UsageWindow.Clear(); _seconds = 0; }

    /// <summary>Un campione al secondo: fotogrammi persi finora e uso della GPU.</summary>
    public static void Sample(int dropped)
    {
        if (_run is not { } run || Definitive(run.LowPower, run.Downscale) != null) return;
        if (_seconds == 0) { _windowStartDrops = dropped; UsageWindow.Clear(); }
        else if (GpuUsage() is double usage) UsageWindow.Add(usage);
        if (++_seconds <= WindowSeconds) return;
        _seconds = 0;
        run.Windows++;
        if (dropped - _windowStartDrops > WindowSeconds / 2) run.BadWindows++;
        else if (UsageWindow.Count > 0)
        {
            UsageWindow.Sort();
            double high = UsageWindow[(int)(UsageWindow.Count * 0.8)]; // quasi il punto piu' alto, senza il singolo picco
            int good = run.Windows - run.BadWindows;
            run.Usage += (high - run.Usage) / good;
        }
        if (run.Windows == 3) Runs.Add(run);
        if (run.Windows >= 3 && run.Windows % 3 == 0)
        {
            Trim(); TryFinish(run); SaveRuns();
            Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"[calibrazione] {run.Windows} finestre, {run.BadWindows} con fotogrammi persi, GPU {run.Usage * 100:0}%, carico {run.Load:0.00}"));
        }
    }

    /// <summary>Il livello di adesso non regge: limite subito per la sessione; se il Mac non e' caldo, anche nei campioni.</summary>
    public static void Overloaded(bool lowPower, double limit)
    {
        if (lowPower) _sessionLow = Math.Min(_sessionLow, limit); else _sessionFull = Math.Min(_sessionFull, limit);
    }

    /// <summary>Il limite della sessione, da rimettere com'era se non c'e' niente di piu' leggero a cui scendere.</summary>
    public static double SessionLimit(bool lowPower) => lowPower ? _sessionLow : _sessionFull;

    public static void RestoreLimit(bool lowPower, double limit) { if (lowPower) _sessionLow = limit; else _sessionFull = limit; }

    public static void MarkFailed()
    {
        if (_run is not { } run) return;
        run.Failed = true;
        if (!Runs.Contains(run)) Runs.Add(run);
        // Un valore definitivo troppo alto si corregge: due film diversi che non reggono lo abbassano, come durante la calibrazione.
        if (Definitive(run.LowPower, run.Downscale) is { } final)
        {
            var failed = Runs.Where(r => r.Failed && r.LowPower == run.LowPower && r.Downscale == run.Downscale && r.Load > 0)
                .GroupBy(r => r.Film).Select(g => g.Min(r => r.Load)).OrderBy(l => l).ToList();
            if (failed.Count >= 2) final.Power = Math.Min(final.Power, failed[1] * 0.97);
        }
        Trim(); SaveRuns();
        _run = null;
    }

    private static void Trim() { if (Runs.Count > KeepRuns) Runs.RemoveRange(0, Runs.Count - KeepRuns); }

    /// <summary>
    /// Potenza da usare per scegliere il livello: la prova GPU corretta da quello che i film hanno dimostrato.
    /// 0 = nessun dato (prova non riuscita e nessun film).
    /// </summary>
    public static double Power(bool lowPower, bool downscale, double score) =>
        // Il limite della sessione resta anche a calibrazione finita: protegge da un imprevisto senza cambiare il valore.
        Math.Min(Definitive(lowPower, downscale)?.Power ?? Estimate(lowPower, downscale, score), lowPower ? _sessionLow : _sessionFull);

    private static double Estimate(bool lowPower, bool downscale, double score)
    {
        var known = Runs.Where(r => r.LowPower == lowPower && r.Downscale == downscale && r.Load > 0).ToList();
        // Limite in alto: due film diversi che non hanno retto (uno solo puo' essere colpa di un'altra app).
        var failed = known.Where(r => r.Failed || r.BadWindows * 4 >= r.Windows).GroupBy(r => r.Film).Select(g => g.Min(r => r.Load)).OrderBy(l => l).ToList();
        double ceiling = failed.Count >= 2 ? failed[1] * 0.97 : double.MaxValue;
        // Quanto ha dimostrato di reggere: carico / uso della GPU, con un margine. E' una stima prudente: con poco lavoro la
        // GPU gira a frequenza piu' bassa e sembra piu' occupata di quanto sarebbe al massimo. Si sale di un gradino a film.
        double proven = known.Where(r => !r.Failed && r.Windows >= 3 && r.BadWindows == 0 && r.Usage > 0)
            .Select(r => Math.Min(r.Load / Math.Max(0.25, r.Usage) * 0.8, r.Load * 1.4)).DefaultIfEmpty(0).Max();
        double power = Math.Max(score, score > 0 ? Math.Min(proven, score * 4) : proven);
        return Math.Min(power, ceiling);
    }

    // ---------------------------------------------------------------- uso della GPU

#if CINECORE_WINDOWS
    private static double? GpuUsage() => WinGpu.Usage();
}
#else
    private const string IOKit = "/System/Library/Frameworks/IOKit.framework/IOKit";
    private const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    [DllImport(IOKit)] private static extern IntPtr IOServiceMatching(string name);
    [DllImport(IOKit)] private static extern uint IOServiceGetMatchingService(uint mainPort, IntPtr matching);
    [DllImport(IOKit)] private static extern IntPtr IORegistryEntryCreateCFProperty(uint entry, IntPtr key, IntPtr allocator, uint options);
    [DllImport(CF)] private static extern IntPtr CFStringCreateWithCString(IntPtr allocator, string text, uint encoding);
    [DllImport(CF)] private static extern IntPtr CFDictionaryGetValue(IntPtr dictionary, IntPtr key);
    [DllImport(CF)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool CFNumberGetValue(IntPtr number, int type, out long value);
    [DllImport(CF)] private static extern void CFRelease(IntPtr obj);
    private static uint _gpu;
    private static IntPtr _statsKey, _usageKey;

    /// <summary>"Device Utilization %" del driver della GPU, come Monitoraggio Attivita': nessun permesso, nessun processo.</summary>
    private static double? GpuUsage()
    {
        if (_gpu == 0)
        {
            _gpu = IOServiceGetMatchingService(0, IOServiceMatching("AGXAccelerator"));
            if (_gpu == 0) return null;
            _statsKey = CFStringCreateWithCString(IntPtr.Zero, "PerformanceStatistics", 0x08000100);
            _usageKey = CFStringCreateWithCString(IntPtr.Zero, "Device Utilization %", 0x08000100);
        }
        IntPtr stats = IORegistryEntryCreateCFProperty(_gpu, _statsKey, IntPtr.Zero, 0);
        if (stats == IntPtr.Zero) return null;
        try
        {
            IntPtr value = CFDictionaryGetValue(stats, _usageKey);
            return value != IntPtr.Zero && CFNumberGetValue(value, 4, out long percent) ? Math.Clamp(percent / 100.0, 0, 1) : null;
        }
        finally { CFRelease(stats); }
    }
}
#endif
