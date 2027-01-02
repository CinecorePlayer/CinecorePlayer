using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace CinecoreMac;

/// <summary>
/// Blu-ray protetti con MakeMKV installato: la sua libmmbd64.dll prende il posto di libaacs e libbdplus per libbluray
/// (di mpv, dei LAV Filters e dei menu) e chiede le chiavi a MakeMKV, BD+ compreso. Riserva: libaacs con il KEYDB.cfg.
/// Se MakeMKV non apre il disco (versione scaduta, chiave mancante) libbluray riprova per sempre e il player resta sul
/// caricamento: prima lo si prova in un processo a parte, con un tempo massimo.
/// </summary>
internal static partial class MacDisc
{
    public enum Protection { None, MakeMkv, LibAacs }

    // CINECORE_MAKEMKV_DIR: un'altra cartella (prove).
    private static string? MakeMkvFolder => new[]
        {
            Environment.GetEnvironmentVariable("CINECORE_MAKEMKV_DIR"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "MakeMKV"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "MakeMKV"),
        }.FirstOrDefault(d => !string.IsNullOrEmpty(d) && File.Exists(Path.Combine(d, "libmmbd64.dll")));

    /// <summary>libmmbd64 senza estensione: la aggiunge libbluray.</summary>
    public static string? MakeMkvLibrary => MakeMkvFolder is { } dir ? Path.Combine(dir, "libmmbd64") : null;

    private static readonly object ProtectionLock = new();
    private static readonly HashSet<string> Opened = new(StringComparer.OrdinalIgnoreCase); // dischi che MakeMKV apre in questa sessione
    private static IntPtr _mmbd;

    /// <summary>Perche' l'ultimo disco protetto non si apre (null = nessun motivo noto).</summary>
    public static string? ProtectionFailure { get; private set; }

    /// <summary>Prima che libbluray apra un disco protetto. Mai sul thread dell'interfaccia: MakeMKV impiega qualche secondo.</summary>
    public static Protection PrepareProtection(string root)
    {
        lock (ProtectionLock)
        {
            ProtectionFailure = null;
            bool expired = false;
            string? library = MakeMkvLibrary;
            if (library != null && (Opened.Contains(root) || TryMakeMkv(library, root, out expired)))
            {
                Opened.Add(root);
                // Variabili per mpv e per il VideoHost; la copia caricata qui serve alla libbluray dei menu, che cerca
                // la libreria per nome e non rilegge le variabili.
                SetVariable("LIBAACS_PATH", library); SetVariable("LIBBDPLUS_PATH", library);
                if (_mmbd == IntPtr.Zero) NativeLibrary.TryLoad(library + ".dll", out _mmbd);
                Console.Error.WriteLine("[disco] protezione Blu-ray: MakeMKV");
                return Protection.MakeMkv;
            }
            SetVariable("LIBAACS_PATH", ""); SetVariable("LIBBDPLUS_PATH", "");
            if (_mmbd != IntPtr.Zero) { NativeLibrary.Free(_mmbd); _mmbd = IntPtr.Zero; }
            bool stillLoaded = GetModuleHandle("libmmbd64.dll") != IntPtr.Zero; // un altro disco la sta usando
            if (HasKeyDb && HasLibAacs && !stillLoaded)
            {
                ProtectionFailure = "Disco protetto: nel tuo KEYDB.cfg non c'è la chiave di questo disco"; // vale se poi non si apre
                Console.Error.WriteLine("[disco] protezione Blu-ray: libaacs con KEYDB.cfg");
                return Protection.LibAacs;
            }
            ProtectionFailure = library == null ? "Disco protetto: installa MakeMKV oppure importa il tuo KEYDB.cfg (Impostazioni › Blu-ray protetti)"
                : expired ? "Disco protetto: MakeMKV è scaduto. Aprilo e inserisci una chiave valida, o aggiornalo"
                : "Disco protetto: MakeMKV non riesce ad aprirlo";
            Console.Error.WriteLine("[disco] protezione Blu-ray: nessuna (" + ProtectionFailure + ")");
            return Protection.None;
        }
    }

    private static bool TryMakeMkv(string library, string root, out bool expired)
    {
        expired = false;
        var clock = Stopwatch.StartNew();
        var (exit, output, _) = ProcessLauncher.Run(VideoHostClient.HostExecutable, new[] { "--mmbd-test", library + ".dll", root }, false, 60000, CancellationToken.None, adjustPriority: false);
        Console.Error.WriteLine($"[disco] prova di MakeMKV: {(exit == 0 ? "disco aperto" : Encoding.UTF8.GetString(output).Trim())} in {clock.Elapsed.TotalSeconds:0.0} s");
        if (exit == 0) return true;
        // Versione vecchia o chiave scaduta: lo dice il programma a riga di comando appena gli si chiede un disco.
        string console = Path.Combine(Path.GetDirectoryName(library)!, "makemkvcon64.exe");
        if (File.Exists(console))
        {
            var (_, text, _) = ProcessLauncher.Run(console, new[] { "-r", "--cache=1", "info", "file:" + root.TrimEnd('\\', '/') }, false, 15000, CancellationToken.None, adjustPriority: false);
            expired = Regex.IsMatch(Encoding.UTF8.GetString(text), @"^MSG:(5021|5055|5073),", RegexOptions.Multiline);
        }
        return false;
    }

    // mpv legge le variabili dal runtime C, che non vede quelle impostate da .NET.
    [DllImport("ucrtbase", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)] private static extern int _wputenv_s(string name, string value);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string name);

    private static void SetVariable(string name, string value)
    {
        Environment.SetEnvironmentVariable(name, value.Length == 0 ? null : value);
        try { _wputenv_s(name, value); } catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
    }
}
