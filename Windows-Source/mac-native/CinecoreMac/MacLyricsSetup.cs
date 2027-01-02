using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CinecoreMac;

/// <summary>
/// Installazione, con un clic, di cio' che serve a sincronizzare i testi sulla voce: un Python autonomo
/// (python-build-standalone), faster-whisper coi pacchetti fissati per impronta e il modello vocale "small".
/// Nell'app non c'e' niente di tutto questo: si scarica solo a chi lo chiede, in Application Support.
/// Si prepara in "lyrics-python.nuovo" e prende il posto di "lyrics-python" solo a installazione riuscita.
/// </summary>
internal static class MacLyricsSetup
{
#if CINECORE_WINDOWS
    private const string PythonUrl = "https://github.com/astral-sh/python-build-standalone/releases/download/20261215/cpython-3.12.16%2B20261215-x86_64-pc-windows-msvc-install_only_stripped.tar.gz";
    private const string PythonSha256 = "51ce1061f62891598a63d3adefd55d4e6381ac82f2d2dbc7fe352511789831da";
    private const string Requirements = "requirements-win-x64.txt";
#else
    private const string PythonUrl = "https://github.com/astral-sh/python-build-standalone/releases/download/20261215/cpython-3.12.16%2B20261215-aarch64-apple-darwin-install_only_stripped.tar.gz";
    private const string PythonSha256 = "608715a9847420a9928bdf8d2fb8138b85fdd688880a5f957c25513160597255";
    private const string Requirements = "requirements-mac-arm64.txt";
#endif
    private const long ModelBytes = 486L * 1000 * 1000;

    private static CancellationTokenSource? _cancel;
    private static bool _exitHooked;

    public static bool Busy { get; private set; }
    public static int Percent { get; private set; }
    public static string Stage { get; private set; } = "";
    public static string Error { get; private set; } = "";
    /// <summary>Avanzamento o stato cambiato (da un thread qualsiasi).</summary>
    public static event Action? Changed;
    /// <summary>Installazione appena riuscita.</summary>
    public static event Action? Completed;

    private static string Root => Path.Combine(
        global::CinecorePlayer2025.Utilities.AppDataPaths.Get(Environment.SpecialFolder.ApplicationData), "CinecorePlayer2025");
    private static string Target => Path.Combine(Root, "lyrics-python");
    private static string Models => Path.Combine(Root, "LyricsModels");

    /// <summary>Vale anche un ambiente preparato a mano (Homebrew), purche' Python, faster-whisper e modello ci siano.</summary>
    public static bool Installed
    {
        get
        {
            try
            {
#if CINECORE_WINDOWS
                return File.Exists(Path.Combine(Target, "python.exe"))
                    && Directory.Exists(Path.Combine(Target, "Lib", "site-packages", "faster_whisper")) && ModelReady;
#else
                string lib = Path.Combine(Target, "lib");
                return File.Exists(Path.Combine(Target, "bin", "python")) && Directory.Exists(lib)
                    && Directory.GetDirectories(lib, "python3*").Any(d => Directory.Exists(Path.Combine(d, "site-packages", "faster_whisper")))
                    && ModelReady;
#endif
            }
            catch { return false; }
        }
    }

    private static bool ModelReady
    {
        get
        {
            string snapshots = Path.Combine(Models, "hub", "models--Systran--faster-whisper-small", "snapshots");
            return Directory.Exists(snapshots) && Directory.GetDirectories(snapshots).Any(d => File.Exists(Path.Combine(d, "model.bin")));
        }
    }

    public static void Start()
    {
        if (Busy || Installed) return;
        Busy = true; Error = ""; Report(0, "Scarico Python…");
        var cancel = _cancel = new CancellationTokenSource();
        // Uscendo dall'app il download non deve restare in giro.
        if (!_exitHooked) { _exitHooked = true; AppDomain.CurrentDomain.ProcessExit += (_, _) => Cancel(); }
        _ = Task.Run(async () =>
        {
            bool done = false;
            try { await InstallAsync(cancel.Token); done = true; }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Console.Error.WriteLine("sincronizzazione testi, installazione: " + ex.Message);
                Error = cancel.IsCancellationRequested ? "" : "Installazione non riuscita: controlla la connessione e lo spazio libero.";
            }
            Busy = false; Stage = "";
            Changed?.Invoke();
            if (done) Completed?.Invoke();
        });
    }

    public static void Cancel() => _cancel?.Cancel();

    private static void Report(int percent, string stage)
    {
        if (percent == Percent && stage == Stage) return;
        Percent = percent; Stage = stage; Changed?.Invoke();
    }

    private static async Task InstallAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(Root);
        string staging = Target + ".nuovo", work = Path.Combine(Root, "lyrics-python.scarico");
        Delete(staging); Delete(work);
        Directory.CreateDirectory(work);
        try
        {
            string archive = Path.Combine(work, "python.tar.gz");
            await DownloadAsync(PythonUrl, archive, PythonSha256, ct);
#if CINECORE_WINDOWS
            await ExtractAsync(archive, work, ct);
            await MoveAsync(Path.Combine(work, "python"), staging, ct);
            string python = Path.Combine(staging, "python.exe");
#else
            Run("/usr/bin/tar", new[] { "-xzf", archive, "-C", work }, 300_000, ct);
            Directory.Move(Path.Combine(work, "python"), staging);
            string python = Path.Combine(staging, "bin", "python3");
            if (!File.Exists(Path.Combine(staging, "bin", "python"))) File.CreateSymbolicLink(Path.Combine(staging, "bin", "python"), "python3");
#endif

            Report(12, "Installo i componenti…");
            Run(python, new[] { "-I", "-m", "pip", "--isolated", "install", "--quiet", "--disable-pip-version-check", "--no-cache-dir",
                "--require-hashes", "--only-binary=:all:", "-r", Path.Combine(AppContext.BaseDirectory, "LyricsSynchronization", Requirements) }, 900_000, ct);

            Report(40, "Scarico il modello vocale…");
            if (!ModelReady) DownloadModel(python, ct);
            if (!ModelReady) throw new InvalidOperationException("modello vocale incompleto");

            Report(99, "Scarico il modello vocale…");
            Delete(Target);
            await MoveAsync(staging, Target, ct);
        }
        finally { Delete(staging); Delete(work); }
    }

    private static void DownloadModel(string python, CancellationToken ct)
    {
        Directory.CreateDirectory(Models);
        long before = Size(Models);
        using var watch = new Timer(_ =>
        {
            long got = Math.Max(0, Size(Models) - before);
            Report(40 + (int)Math.Min(58, got * 58 / ModelBytes), "Scarico il modello vocale…");
        }, null, 700, 700);
        // Senza "Xet": quel trasferimento restava fermo a zero; quello normale arriva.
#if CINECORE_WINDOWS
        // Il percorso come argomento: niente virgolette da proteggere.
        Run(python, new[] { "-I", "-c", "import os, sys; os.environ.update(HF_HOME=sys.argv[1], HF_HUB_DISABLE_XET='1'); " +
            "from faster_whisper.utils import download_model; download_model('small')", Models }, 3_600_000, ct);
#else
        Run("/usr/bin/env", new[] { "HF_HOME=" + Models, "HF_HUB_DISABLE_XET=1", python, "-I", "-c",
            "from faster_whisper.utils import download_model; download_model('small')" }, 3_600_000, ct);
#endif
    }

#if CINECORE_WINDOWS
    /// <summary>
    /// Voce per voce e non con TarFile.ExtractToDirectory: in questo archivio dopo il nome restano byte di altri nomi, e
    /// .NET li teneva ("python.exe_hon.exe"). Il nome finisce al primo zero.
    /// </summary>
    private static async Task ExtractAsync(string archive, string folder, CancellationToken ct)
    {
        string root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
        await using var packed = File.OpenRead(archive);
        await using var unpacked = new System.IO.Compression.GZipStream(packed, System.IO.Compression.CompressionMode.Decompress);
        await using var reader = new System.Formats.Tar.TarReader(unpacked);
        while (await reader.GetNextEntryAsync(false, ct) is { } entry)
        {
            string path = Path.GetFullPath(Path.Combine(root, entry.Name.Split('\0')[0]));
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("percorso non valido nell'archivio");
            if (entry.EntryType is System.Formats.Tar.TarEntryType.Directory) { Directory.CreateDirectory(path); continue; }
            if (entry.EntryType is not (System.Formats.Tar.TarEntryType.RegularFile or System.Formats.Tar.TarEntryType.V7RegularFile)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using var output = File.Create(path);
            if (entry.DataStream is { } data) await data.CopyToAsync(output, ct);
        }
    }
#endif

    /// <summary>Su Windows l'antivirus puo' tenere aperti per un attimo i file appena scritti: si riprova.</summary>
    private static async Task MoveAsync(string from, string to, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            try { Directory.Move(from, to); return; }
            catch (Exception ex) when (attempt < 20 && Directory.Exists(from) && (ex is IOException or UnauthorizedAccessException)) { await Task.Delay(500, ct); }
        }
    }

    private static async Task DownloadAsync(string url, string file, string sha256, CancellationToken ct)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("CinecorePlayer-Updater");
        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        long total = response.Content.Headers.ContentLength ?? 0, done = 0;
        await using (var input = await response.Content.ReadAsStreamAsync(ct))
        await using (var output = File.Create(file))
        {
            var buffer = new byte[1 << 16];
            int n;
            while ((n = await input.ReadAsync(buffer, ct)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, n), ct);
                done += n;
                if (total > 0) Report((int)(done * 10 / total), "Scarico Python…");
            }
        }
        await using var check = File.OpenRead(file);
        if (!Convert.ToHexString(await SHA256.HashDataAsync(check, ct)).Equals(sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("impronta di Python diversa da quella attesa");
    }

    private static void Run(string exe, string[] args, int timeoutMs, CancellationToken ct)
    {
        var (exit, _, error) = ProcessLauncher.Run(exe, args, false, timeoutMs, ct);
        ct.ThrowIfCancellationRequested();
        if (exit != 0) throw new InvalidOperationException(Path.GetFileName(exe) + ": " + (error.Length > 600 ? error[^600..] : error));
    }

    private static long Size(string folder)
    {
        try { return new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Where(f => f.LinkTarget == null).Sum(f => f.Length); }
        catch { return 0; }
    }

    private static void Delete(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, true); } catch { }
    }
}
