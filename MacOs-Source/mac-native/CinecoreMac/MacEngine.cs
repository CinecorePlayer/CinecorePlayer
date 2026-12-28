using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;

namespace CinecoreMac;

/// <summary>
/// Il "motore Windows" (madVR, MPC Video Renderer, LAV Filters, XySubFilter sotto Wine ARM64), come i componenti
/// dell'installer di Windows.
///
/// Dentro l'app (Contents/Resources/Engine, mac/build-engine-overlay.sh; impronte SHA-256 in engine-manifest.json):
///   - Wine alleggerito (wine.tar.xz, mac/build-wine-slim.py): MetalSharp Wine 6.0 ARM64 con le nostre patch e solo i
///     file che servono al VideoHost, 0,4 GB invece di 1,5 e niente piu' 1,4 GB da scaricare (26/12/2026);
///   - quartz.dll, le impostazioni di madVR/LAV/MPC-VR/XySubFilter, il ponte VideoToolbox.
/// La grafica Direct3D la fa CineMT, accanto a VideoHost.exe (Contents/Resources/VideoHost).
/// Dai siti degli autori, al primo avvio: madVR (madshi.net), MPC Video Renderer, LAV Filters e XySubFilter (GitHub).
/// Il prefisso di Windows lo crea Wine stesso (wineboot) su questo Mac; poi si registrano i filtri.
/// Tutto in ~/Library/Application Support/Cinecore/engine.
///
/// In sviluppo (cartella del progetto con dist/mac/runtime) si usano le copie del progetto.
/// </summary>
internal static class MacEngine
{
    public sealed record Runtime(string Name, string Version, string Archive, string Sha256, long Size);
    public sealed record Component(string Name, string Version, string Url, string Sha256, long Size, List<ComponentFile> Files);
    public sealed record ComponentFile(string Zip, string Path, string Sha256, long Size);
    public sealed record OverlayFile(string Path, string Sha256, long Size);
    public sealed record Manifest(string Version, Runtime Runtime, List<Component> Components, List<OverlayFile> Overlay,
        List<string> Register, long InstalledSize);

    private const string WineAppName = "Cinecore-Wine.app";
    private static readonly HttpClient Http = CreateClient();
    private static CancellationTokenSource? _cts;

    public static event Action? Changed;

    /// <summary>Cartella del motore installato.</summary>
    public static string Dir => Path.Combine(global::CinecorePlayer2025.Utilities.AppDataPaths.Get(Environment.SpecialFolder.LocalApplicationData), "Cinecore", "engine");

    private static string DevRuntime => Path.Combine(VideoHostClient.RepoRoot, "dist", "mac", "runtime");
    /// <summary>Cartella del progetto con il runtime accanto: si usano quelle copie (sviluppo).</summary>
    public static bool Dev => Environment.GetEnvironmentVariable("CINECORE_ENGINE_DEV") != "0" &&
        File.Exists(Path.Combine(DevRuntime, WineAppName, "Contents", "MacOS", "wine"));

    public static string WineApp => Dev ? Path.Combine(DevRuntime, WineAppName) : Path.Combine(Dir, WineAppName);
    public static string Prefix => Dev ? Path.Combine(DevRuntime, "prefix") : Path.Combine(Dir, "prefix");
    public static string VtBridge => Dev ? Path.Combine(DevRuntime, "CinecoreVideoToolbox.dll") : Path.Combine(Dir, "CinecoreVideoToolbox.dll");
    public static string VideoHostExe
    {
        get
        {
            string bundled = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Resources", "VideoHost", "VideoHost.exe"));
            if (File.Exists(bundled)) return bundled;
            // Fuori dal pacchetto (prove dal progetto, anche con il motore installato): la copia del progetto.
            string project = Path.Combine(VideoHostClient.RepoRoot, "dist", "mac-native", "videohost-current", "VideoHost.exe");
            return Dev || File.Exists(project) ? project : Path.Combine(Dir, "videohost", "VideoHost.exe");
        }
    }

    /// <summary>I pezzi nostri del motore: nell'app, oppure (prove dal progetto) in dist/engine-pack/overlay.</summary>
    private static string OverlayDir
    {
        get
        {
            // Prove: CINECORE_ENGINE_OVERLAY = la cartella Engine di un pacchetto costruito.
            if (Environment.GetEnvironmentVariable("CINECORE_ENGINE_OVERLAY") is { Length: > 0 } forced) return forced;
            string bundled = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Resources", "Engine"));
            return Directory.Exists(bundled) ? bundled : Path.Combine(VideoHostClient.RepoRoot, "dist", "engine-pack", "overlay");
        }
    }

    private static string OverlaySource(string path) => Path.Combine(OverlayDir, path);

    private static string FirstStartFlag => Path.Combine(Dir, "first-start");
    /// <summary>Il motore non ha ancora mostrato un fotogramma su questo Mac (prima apertura lenta).</summary>
    public static bool FirstStart => !Dev && File.Exists(FirstStartFlag);
    public static void FirstFrameShown() { if (FirstStart) try { File.Delete(FirstStartFlag); } catch (IOException) { } }

    public static bool Installed => File.Exists(Path.Combine(WineApp, "Contents", "MacOS", "wine")) && File.Exists(VideoHostExe) && Directory.Exists(Prefix);
    public static string? InstalledVersion => Dev ? "sviluppo" : File.Exists(Path.Combine(Dir, "engine-version.txt")) ? File.ReadAllText(Path.Combine(Dir, "engine-version.txt")).Trim() : null;

    private static bool Sha(string s) => Regex.IsMatch(s, "^[0-9a-f]{64}$");
    private static bool SafePath(string p) => p.Length > 0 && !p.StartsWith('/') && !p.Contains("..", StringComparison.Ordinal);

    /// <summary>Solo siti degli autori, in https, e solo percorsi dentro il motore.</summary>
    private static bool Valid(Manifest m) =>
        Regex.IsMatch(m.Runtime.Archive ?? "", @"^[\w.\-]+\.tar\.xz$") && Sha(m.Runtime.Sha256) &&
        m.Components.TrueForAll(c => Uri.TryCreate(c.Url, UriKind.Absolute, out var u) && u.Scheme == "https" &&
            (u.Host is "www.madshi.net" or "madshi.net" || (u.Host == "github.com" && u.AbsolutePath.Contains("/releases/download/", StringComparison.Ordinal))) &&
            Sha(c.Sha256) && c.Files.Count > 0 &&
            c.Files.TrueForAll(f => f.Path.StartsWith("drive_c/Cinecore/", StringComparison.Ordinal) && SafePath(f.Path) && Sha(f.Sha256))) &&
        m.Overlay.TrueForAll(o => SafePath(o.Path) && Sha(o.Sha256)) &&
        m.Register.TrueForAll(p => p.StartsWith("drive_c/Cinecore/", StringComparison.Ordinal) && SafePath(p));

    private static Manifest? _manifest;
    private static bool _manifestRead;
    public static Manifest? Available
    {
        get
        {
            if (_manifestRead) return _manifest;
            _manifestRead = true;
            foreach (string path in new[] { Path.Combine(OverlayDir, "engine-manifest.json"), Path.Combine(VideoHostClient.RepoRoot, "mac", "engine-manifest.json") })
                try
                {
                    if (!File.Exists(path)) continue;
                    var m = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                    if (m?.Runtime != null && m.Components != null && m.Overlay != null && m.Register != null && Valid(m)) { _manifest = m; break; }
                    Console.Error.WriteLine("[motore] manifesto non valido: " + path);
                }
                catch (Exception ex) when (ex is IOException or JsonException) { }
            return _manifest;
        }
    }

    /// <summary>Si puo' installare (c'e' un manifesto per questa versione dell'app e non e' gia' installato quello).</summary>
    /// <summary>CineMT e' compilato per macOS 15 o successivo: prima, i film usano mpv.</summary>
    public static bool Supported => OperatingSystem.IsMacOSVersionAtLeast(15);
    public static bool CanInstall => !Dev && Supported && Available is { } m && InstalledVersion != m.Version;
    public static bool Busy => _cts != null;
    public static string State { get; private set; } = "";
    public static double Progress { get; private set; }

    public static string SizeLabel(long bytes) => (bytes / 1e9).ToString(bytes >= 10e9 ? "0" : "0.0", System.Globalization.CultureInfo.CurrentCulture) + " GB";

    /// <summary>Riga delle Impostazioni.</summary>
    public static string Status =>
        Busy ? State
        : Dev ? "Installato e pronto: madVR, MPC Video Renderer e LAV."
        : Installed && !CanInstall ? $"Installato (versione {InstalledVersion}). Usa {SizeLabel(Available?.InstalledSize ?? 0)} sul disco."
        : Available is { } m ? (Installed ? $"Disponibile la versione {m.Version}. " : "") + $"Da scaricare dai siti ufficiali: {SizeLabel(DownloadSize(m))} ({SizeLabel(m.InstalledSize)} installato). Senza, i film usano mpv."
        : "Non disponibile per questa versione: i film usano mpv.";

    private static long DownloadSize(Manifest m)
    {
        long size = 0;
        foreach (var c in m.Components) size += c.Size;
        return size;
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.None }) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("CinecorePlayer-Updater");
        return client;
    }

    private static void Report(string state, double progress)
    {
        State = state; Progress = progress;
        Dispatcher.UIThread.Post(() => Changed?.Invoke());
    }

    public static void Cancel() => _cts?.Cancel();

    /// <summary>Scarica, verifica e installa il motore in sottofondo (lo stato arriva con <see cref="Changed"/>).</summary>
    public static void StartInstall()
    {
        if (Busy || Available is not { } m || Dev) return;
        var cts = _cts = new CancellationTokenSource();
        Report("Preparazione…", 0);
        _ = Task.Run(async () =>
        {
            string? error = null;
            try { await InstallAsync(m, cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { error = "Scaricamento annullato."; }
            catch (Exception ex) { error = "Non riuscito: " + ex.Message; Console.Error.WriteLine("[motore] " + ex); }
            finally
            {
                _cts = null;
                Report(error ?? "", error == null ? 1 : 0);
                if (error != null) Dispatcher.UIThread.Post(() => { State = error; Changed?.Invoke(); });
            }
        });
    }

    private static async Task InstallAsync(Manifest m, CancellationToken ct)
    {
        string root = Path.GetDirectoryName(Dir)!;
        Directory.CreateDirectory(root);
        // Wine, come Windows, non regge percorsi oltre ~240 caratteri per le sue DLL: wineboot fallisce e il prefisso resta
        // vuoto. Di serie (~/Library/Application Support/Cinecore/engine) sono circa 120.
        // Misurato il 20/11: cartella delle DLL di 223 caratteri ok, di 244 wineboot fallisce.
        if (Path.Combine(root, "engine-new", WineAppName, "Contents", "lib", "wine", "aarch64-windows").Length > 225)
            throw new IOException("la cartella del motore ha un percorso troppo lungo per Wine: " + root);
        // Spazio: archivi + installato, con margine.
        long free = new DriveInfo(root).AvailableFreeSpace;
        long need = DownloadSize(m) + m.InstalledSize + (1L << 30);
        if (free < need) throw new IOException($"spazio insufficiente: servono {SizeLabel(need)}, liberi {SizeLabel(free)}");

        // I pezzi nostri prima di tutto: se mancano o sono diversi dal manifesto non si scarica nulla.
        string wineArchive = OverlaySource(m.Runtime.Archive);
        if (!File.Exists(wineArchive) || await Sha256Async(wineArchive, ct) != m.Runtime.Sha256) throw new InvalidDataException("pezzo del motore mancante o diverso: " + m.Runtime.Archive);
        foreach (var o in m.Overlay)
        {
            string file = OverlaySource(o.Path);
            if (!File.Exists(file) || await Sha256Async(file, ct) != o.Sha256) throw new InvalidDataException("pezzo del motore mancante o diverso: " + o.Path);
        }

        string work = Path.Combine(root, "engine-download");
        Directory.CreateDirectory(work);
        long total = DownloadSize(m), done = 0;

        // 1. I filtri, dai siti degli autori.
        var archives = new Dictionary<Component, string>();
        foreach (var c in m.Components)
        {
            archives[c] = await FetchAsync(c.Name + " " + c.Version, c.Url, c.Sha256, c.Size, work, done, total, ct).ConfigureAwait(false);
            done += c.Size;
        }

        string staging = Path.Combine(root, "engine-new");
        if (Directory.Exists(staging)) Directory.Delete(staging, true);
        Directory.CreateDirectory(staging);

        // 2. Wine alleggerito dal pacchetto dell'app (gia' firmato: tar conserva firme e collegamenti).
        Report("Preparo Wine…", 0.82);
        string wineApp = Path.Combine(staging, WineAppName);
        Directory.CreateDirectory(wineApp);
        Run("/usr/bin/tar", new[] { "-xf", wineArchive, "-C", wineApp }, 5 * 60_000, ct, "estrazione di Wine");
        if (!File.Exists(Path.Combine(wineApp, "Contents", "MacOS", "wine"))) throw new InvalidDataException("archivio di Wine diverso dal previsto");
        Run("/usr/bin/codesign", new[] { "--verify", "--deep", wineApp }, 120_000, ct, "controllo della firma di Wine");
        string prefix = Path.Combine(staging, "prefix");
        foreach (var o in m.Overlay)
        {
            if (o.Path.StartsWith("prefix/", StringComparison.Ordinal) || o.Path.EndsWith(".reg", StringComparison.Ordinal)) continue;
            CopyChecked(OverlaySource(o.Path), Path.Combine(staging, o.Path), o.Sha256);
        }

        // 3. Il prefisso di Windows lo crea Wine (niente Mono ne' Gecko: al VideoHost non servono).
        Report("Creo il prefisso di Windows…", 0.88);
        Wine(wineApp, prefix, ct, "wineboot", "-i");
        WaitWineServer(wineApp, prefix, ct);
        // Cartelle dell'utente (Scrivania, Documenti…) collegate al Mac: vuote, come nel motore provato.
        string users = Path.Combine(prefix, "drive_c", "users");
        if (Directory.Exists(users))
            foreach (string user in Directory.GetDirectories(users))
                foreach (string entry in Directory.GetFileSystemEntries(user))
                    if (new FileInfo(entry).LinkTarget != null) { File.Delete(entry); Directory.CreateDirectory(entry); }

        // 4. Filtri dagli archivi ufficiali e pezzi nostri del prefisso (quartz.dll, impostazioni di madVR).
        Report("Installo madVR, MPC Video Renderer, LAV e XySubFilter…", 0.93);
        foreach (var c in m.Components) PlaceComponent(c, archives[c], prefix);
        foreach (var o in m.Overlay)
            if (o.Path.StartsWith("prefix/", StringComparison.Ordinal))
                CopyChecked(OverlaySource(o.Path), Path.Combine(staging, o.Path), o.Sha256);

        // 5. Registrazione dei filtri e impostazioni (come nel motore provato).
        Report("Registro i filtri…", 0.96);
        foreach (string filter in m.Register)
            Wine(wineApp, prefix, ct, "regsvr32", "/s", "C:\\" + filter["drive_c/".Length..].Replace('/', '\\'));
        foreach (var o in m.Overlay)
            if (o.Path.EndsWith(".reg", StringComparison.Ordinal))
                Wine(wineApp, prefix, ct, "regedit", "/S", "Z:" + OverlaySource(o.Path).Replace('/', '\\'));
        WaitWineServer(wineApp, prefix, ct);
        // Le DLL che wineboot ha copiato nel prefisso, se identiche a quelle di Wine: un file solo sul disco.
        Console.Error.WriteLine($"[motore] prefisso: {SizeLabel(EngineSlim.LinkPrefixDlls(wineApp, prefix))} in collegamenti");
        File.WriteAllText(Path.Combine(staging, "engine-version.txt"), m.Version + "\n");

        // 6. Al posto del vecchio solo a lavoro finito. Il prefisso nato in engine-new: i percorsi diventano quelli finali.
        Report("Completo l'installazione…", 0.98);
        VideoHostClient.StopWine();
        RetargetPrefix(prefix, staging, Dir);
        if (Directory.Exists(Dir)) Directory.Move(Dir, Dir + ".old-" + DateTime.Now.ToString("yyyyMMddHHmmss"));
        Directory.Move(staging, Dir);
        try { Directory.Delete(work, true); } catch { }
        foreach (string old in Directory.GetDirectories(root, "engine.old-*")) try { Directory.Delete(old, true); } catch { }
        // Il primo film prepara anche gli shader di madVR: piu' tempo prima di dichiarare l'apertura fallita.
        File.WriteAllText(FirstStartFlag, DateTime.UtcNow.ToString("o"));
        Console.Error.WriteLine("[motore] installato " + m.Version + " in " + Dir);
    }

    /// <summary>Un archivio dal sito ufficiale, verificato con l'impronta del manifesto (ripreso se gia' scaricato e integro).</summary>
    private static async Task<string> FetchAsync(string label, string url, string sha256, long size, string work, long done, long total, CancellationToken ct)
    {
        string file = Path.Combine(work, sha256 + Path.GetExtension(new Uri(url).AbsolutePath));
        if (File.Exists(file) && await Sha256Async(file, ct) == sha256) return file;
        // Prove: CINECORE_ENGINE_SOURCE = cartella con gli archivi gia' scaricati (stesso nome del file nell'indirizzo);
        // l'impronta si controlla lo stesso.
        string? local = Environment.GetEnvironmentVariable("CINECORE_ENGINE_SOURCE") is { Length: > 0 } dir ? Path.Combine(dir, Path.GetFileName(new Uri(url).AbsolutePath)) : null;
        if (local != null && File.Exists(local))
        {
            Report($"Copio {label}…", done / (double)total * 0.8);
            File.Copy(local, file + ".tmp", overwrite: true);
        }
        else
        {
            Report($"Scarico {label} dal sito ufficiale…", done / (double)total * 0.8);
            using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var output = File.Create(file + ".tmp");
            var buffer = new byte[1 << 20]; long got = 0; int read;
            while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                got += read;
                if (got > size + (1 << 20)) throw new InvalidDataException(label + ": archivio piu' grande del previsto");
                if ((got & ((16L << 20) - 1)) < read)
                    Report($"Scarico {label}: {SizeLabel(done + got)} di {SizeLabel(total)}", (done + got) / (double)total * 0.8);
            }
        }
        if (await Sha256Async(file + ".tmp", ct) != sha256)
        {
            File.Delete(file + ".tmp");
            // L'autore ha pubblicato un archivio diverso allo stesso indirizzo: non si installa un file non verificato.
            throw new InvalidDataException($"{label}: l'archivio sul sito ufficiale e' cambiato (impronta diversa), serve un aggiornamento di Cinecore");
        }
        File.Move(file + ".tmp", file, overwrite: true);
        return file;
    }

    /// <summary>I file dell'archivio ufficiale al loro posto nel prefisso, ognuno con la sua impronta.</summary>
    private static void PlaceComponent(Component c, string archive, string prefix)
    {
        using var zip = System.IO.Compression.ZipFile.OpenRead(archive);
        foreach (var f in c.Files)
        {
            var entry = zip.GetEntry(f.Zip) ?? throw new InvalidDataException($"{c.Name}: manca {f.Zip} nell'archivio");
            string target = Inside(prefix, f.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using (var input = entry.Open())
            using (var output = File.Create(target))
                input.CopyTo(output);
            if (FileSha(target) != f.Sha256) throw new InvalidDataException($"{c.Name}: {f.Zip} diverso dal previsto");
        }
        Console.Error.WriteLine($"[motore] {c.Name} {c.Version}: {c.Files.Count} file dal sito ufficiale");
    }

    private static void CopyChecked(string source, string target, string sha256)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(source, target, overwrite: true);
        if (FileSha(target) != sha256) throw new InvalidDataException("pezzo del motore diverso dal previsto: " + Path.GetFileName(target));
    }

    private static string Inside(string root, string relative)
    {
        string full = Path.GetFullPath(Path.Combine(root, relative));
        if (!full.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar, StringComparison.Ordinal)) throw new InvalidDataException("percorso non valido: " + relative);
        return full;
    }

    private static void Run(string exe, IEnumerable<string> args, int timeoutMs, CancellationToken ct, string what)
    {
        var (exit, _, stderr) = ProcessLauncher.Run(exe, args, true, timeoutMs, ct);
        if (exit != 0) throw new IOException($"{what} non riuscita: {stderr.Trim()}");
    }

    /// <summary>
    /// Un comando di Wine sul prefisso nuovo (senza Mono ne' Gecko, messaggi spenti). Non in sottofondo (taskpolicy -b): i
    /// servizi di Wine non si chiudevano piu' e l'attesa del wineserver durava tutti i 5 minuti (26/12/2026; cosi' 11 s).
    /// </summary>
    private static void Wine(string wineApp, string prefix, CancellationToken ct, params string[] args)
    {
        var all = new List<string> { "WINEPREFIX=" + prefix, "WINEDEBUG=-all", "WINEDLLOVERRIDES=mscoree,mshtml=", Path.Combine(wineApp, "Contents", "MacOS", "wine") };
        all.AddRange(args);
        var (exit, _, stderr) = ProcessLauncher.Run("/usr/bin/env", all, false, 10 * 60_000, ct);
        if (exit != 0) throw new IOException($"wine {args[0]} non riuscito ({exit}): {stderr.Trim()[..Math.Min(300, stderr.Trim().Length)]}");
    }

    private static void WaitWineServer(string wineApp, string prefix, CancellationToken ct) =>
        ProcessLauncher.Run("/usr/bin/env", new[] { "WINEPREFIX=" + prefix, Path.Combine(wineApp, "Contents", "MacOS", "wineserver"), "-w" }, false, 5 * 60_000, ct);

    /// <summary>Il prefisso nasce in engine-new: dove il registro nomina quella cartella si mette quella finale.</summary>
    private static void RetargetPrefix(string prefix, string from, string to)
    {
        string winFrom = ("Z:" + from.Replace('/', '\\')).Replace("\\", "\\\\"), winTo = ("Z:" + to.Replace('/', '\\')).Replace("\\", "\\\\");
        foreach (string name in new[] { "system.reg", "user.reg", "userdef.reg" })
        {
            string file = Path.Combine(prefix, name);
            if (!File.Exists(file)) continue;
            string text = File.ReadAllText(file, Encoding.Latin1);
            string updated = text.Replace(winFrom, winTo).Replace(from, to);
            if (!ReferenceEquals(text, updated) && text != updated) File.WriteAllText(file, updated, Encoding.Latin1);
        }
    }

    private static string FileSha(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static async Task<string> Sha256Async(string file, CancellationToken ct)
    {
        await using var stream = File.OpenRead(file);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false)).ToLowerInvariant();
    }
}
