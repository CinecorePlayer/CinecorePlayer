using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;

namespace CinecoreMac;

/// <summary>
/// Renderer "MPV (libmpv)" come su Windows (Engines/LibMpvPlaybackEngine.cs), ma nativo: libmpv nel processo,
/// decodifica VideoToolbox, nessun Wine. Disegna in una finestra senza bordi agganciata SOTTO quella del player
/// (finestra figlia di AppKit): l'HUD trasparente resta sopra e la finestra video segue da sola gli spostamenti.
/// Parla lo stesso protocollo del VideoHost (righe "ready", "pos", "tracks", "media"...) tramite <see cref="VideoHostClient"/>.
/// </summary>
internal sealed class MpvEngine : IDisposable
{
    private double _audioDelayMs;
    // ------------------------------------------------------------------ libmpv
    private const string Lib = "libmpv";
    [DllImport(Lib)] private static extern IntPtr mpv_create();
    [DllImport(Lib)] private static extern int mpv_initialize(IntPtr ctx);
    [DllImport(Lib)] private static extern void mpv_terminate_destroy(IntPtr ctx);
    [DllImport(Lib)] private static extern int mpv_set_option_string(IntPtr ctx, byte[] name, byte[] value);
    [DllImport(Lib)] private static extern int mpv_set_property_string(IntPtr ctx, byte[] name, byte[] value);
    [DllImport(Lib)] private static extern int mpv_get_property(IntPtr ctx, byte[] name, int format, out double data);
    [DllImport(Lib, EntryPoint = "mpv_get_property")] private static extern int mpv_get_property_flag(IntPtr ctx, byte[] name, int format, out int data);
    [DllImport(Lib, EntryPoint = "mpv_get_property")] private static extern int mpv_get_property_long(IntPtr ctx, byte[] name, int format, out long data);
    [DllImport(Lib)] private static extern IntPtr mpv_get_property_string(IntPtr ctx, byte[] name);
    [DllImport(Lib)] private static extern void mpv_free(IntPtr data);
    [DllImport(Lib)] private static extern int mpv_command(IntPtr ctx, IntPtr[] args);
    [DllImport(Lib)] private static extern int mpv_command_async(IntPtr ctx, ulong reply, IntPtr[] args);
    [DllImport(Lib)] private static extern IntPtr mpv_wait_event(IntPtr ctx, double timeout);
    [DllImport(Lib)] private static extern void mpv_wakeup(IntPtr ctx);
    [DllImport(Lib)] private static extern IntPtr mpv_error_string(int error);

    private const int FormatFlag = 3, FormatInt64 = 4, FormatDouble = 5;
    /// <summary>Vero dall'apertura in pausa al primo fotogramma pronto; un "pause" del player nel frattempo lo annulla.</summary>
    private volatile bool _holdStart;
    private const int EventShutdown = 1, EventEndFile = 7, EventFileLoaded = 8, EventPlaybackRestart = 21;

    [StructLayout(LayoutKind.Sequential)]
    private struct MpvEvent { public int EventId; public int Error; public ulong ReplyUserdata; public IntPtr Data; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MpvEndFile { public int Reason; public int Error; }

    private static byte[] U(string s) => Encoding.UTF8.GetBytes(s + "\0");

    private static bool _resolverSet;
    private static readonly object ResolverLock = new();

    /// <summary>libmpv nel pacchetto (Contents/Frameworks) o quella di Homebrew.</summary>
    private static string BundledMpvPath => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Frameworks", "libmpv.2.dylib"));

    public static string? LibraryPath()
    {
        foreach (var p in new[] { Environment.GetEnvironmentVariable("CINECORE_LIBMPV"),
                     NativeComponentUpdates.UseBrewMpv ? NativeComponentUpdates.BrewMpv : null, BundledMpvPath,
                     "/opt/homebrew/lib/libmpv.2.dylib", "/usr/local/lib/libmpv.2.dylib" })
            if (!string.IsNullOrEmpty(p) && File.Exists(p)) return p;
        return null;
    }

    public static bool Available => LibraryPath() != null;

    /// <summary>Rubber Band (Automix a tempo): nel pacchetto (Contents/Frameworks) o da Homebrew.</summary>
    public static string? RubberBandPath()
    {
        string bundled = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Frameworks", "librubberband.3.dylib"));
        foreach (var p in new[] { bundled, "/opt/homebrew/lib/librubberband.3.dylib", "/usr/local/lib/librubberband.3.dylib" })
            if (File.Exists(p)) return p;
        return null;
    }

    // ------------------------------------------------------------------ CoreAudio caldo
    private const string AudioToolbox = "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox";
    [StructLayout(LayoutKind.Sequential)]
    private struct AudioComponentDescription { public uint Type, SubType, Manufacturer, Flags, FlagsMask; }
    [DllImport(AudioToolbox)] private static extern IntPtr AudioComponentFindNext(IntPtr component, ref AudioComponentDescription description);
    [DllImport(AudioToolbox)] private static extern int AudioComponentInstanceNew(IntPtr component, out IntPtr instance);
    [DllImport(AudioToolbox)] private static extern int AudioUnitInitialize(IntPtr unit);
    [DllImport(AudioToolbox)] private static extern int AudioUnitUninitialize(IntPtr unit);
    [DllImport(AudioToolbox)] private static extern int AudioComponentInstanceDispose(IntPtr unit);
    private static int _audioWarm;

    /// <summary>
    /// La prima uscita audio aperta nel processo costa 2-4 s (CoreAudio carica dispositivi e componenti): la si apre e
    /// richiude subito all'avvio dell'app, in background, cosi' il primo film non aspetta (poi ~0,2 s).
    /// </summary>
    public static void WarmUpAudio()
    {
        if (Interlocked.Exchange(ref _audioWarm, 1) != 0) return;
        try
        {
            static uint Code(string s) => (uint)(s[0] << 24 | s[1] << 16 | s[2] << 8 | s[3]);
            var description = new AudioComponentDescription { Type = Code("auou"), SubType = Code("def "), Manufacturer = Code("appl") };
            IntPtr component = AudioComponentFindNext(IntPtr.Zero, ref description);
            if (component == IntPtr.Zero || AudioComponentInstanceNew(component, out IntPtr unit) != 0 || unit == IntPtr.Zero) return;
            if (AudioUnitInitialize(unit) == 0) AudioUnitUninitialize(unit);
            AudioComponentInstanceDispose(unit);
        }
        catch { }
    }

    internal static void EnsureResolver()
    {
        lock (ResolverLock)
        {
            if (_resolverSet) return;
            _resolverSet = true;
            // Un solo resolver per assembly: anche Rubber Band (Automix, codice condiviso con DllImport "rubberband.dll").
            NativeLibrary.SetDllImportResolver(typeof(MpvEngine).Assembly, (name, _, _) =>
                name == Lib && LibraryPath() is { } path ? Load(path)
                : name == "rubberband.dll" && RubberBandPath() is { } rb ? NativeLibrary.Load(rb) : IntPtr.Zero);
        }
    }

    [DllImport("libc")] private static extern int setenv(string name, string value, int overwrite);

    /// <summary>
    /// La libmpv del pacchetto disegna con Vulkan sopra MoltenVK (Contents/Frameworks): il caricatore Vulkan va
    /// indirizzato al file di registrazione incluso, altrimenti cerca quello di Homebrew. Environment.Set... non
    /// basta: cambia solo la copia gestita, il caricatore legge l'ambiente del processo (setenv).
    /// </summary>
    private static IntPtr Load(string path)
    {
        if (!NativeLibrary.TryLoad(path, out var loaded))
        {
            if (path != NativeComponentUpdates.BrewMpv || path == BundledMpvPath) return NativeLibrary.Load(path);
            path = BundledMpvPath;
            loaded = NativeLibrary.Load(path);
        }
        string? icd = NativeComponentUpdates.UseBrewVulkan ? NativeComponentUpdates.BrewVulkan : null;
        icd ??= Path.Combine(Path.GetDirectoryName(path)!, "MoltenVK_icd.json");
        if (File.Exists(icd))
        {
            setenv("VK_DRIVER_FILES", icd, 1);
            setenv("VK_ICD_FILENAMES", icd, 1);
        }
        return loaded;
    }

    // ------------------------------------------------------------------ finestra video (AppKit)
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    [DllImport(ObjC)] private static extern IntPtr objc_getClass(string name);
    [DllImport(ObjC)] private static extern IntPtr sel_registerName(string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Msg(IntPtr obj, IntPtr sel);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Msg(IntPtr obj, IntPtr sel, IntPtr a);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Msg(IntPtr obj, IntPtr sel, IntPtr a, long b);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void MsgBool(IntPtr obj, IntPtr sel, [MarshalAs(UnmanagedType.I1)] bool a);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] [return: MarshalAs(UnmanagedType.I1)] private static extern bool MsgBoolValue(IntPtr obj, IntPtr sel);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] [return: MarshalAs(UnmanagedType.I1)] private static extern bool MsgBoolValueSel(IntPtr obj, IntPtr sel, IntPtr a);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void MsgLong(IntPtr obj, IntPtr sel, long a);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void MsgFrame(IntPtr obj, IntPtr sel, Rect rect, [MarshalAs(UnmanagedType.I1)] bool display);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern Rect MsgRect(IntPtr obj, IntPtr sel);
    private static IntPtr S(string n) => sel_registerName(n);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public double X, Y, W, H; }

    /// <summary>La finestra del player: la finestra video le sta attaccata sotto.</summary>
    public static TopLevel? Owner { get; set; }

    private static IntPtr OwnerWindow()
    {
        if (Owner?.TryGetPlatformHandle() is not { } handle) return IntPtr.Zero;
        return handle.HandleDescriptor == "NSWindow" ? handle.Handle : Msg(handle.Handle, S("window"));
    }

    private IntPtr _window, _parent;

    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern ulong MsgULong(IntPtr obj, IntPtr sel);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr MsgIndex(IntPtr obj, IntPtr sel, ulong index);

    // Un avvio puo' sovrapporsi alla chiusura della finestra del film precedente.
    private readonly string _videoWindowTitle = $"Cinecore MPV Video {Guid.NewGuid():N}";

    private IntPtr FindVideoWindow()
    {
        IntPtr windows = Msg(Msg(objc_getClass("NSApplication"), S("sharedApplication")), S("windows"));
        ulong n = MsgULong(windows, S("count"));
        for (ulong i = 0; i < n; i++)
        {
            IntPtr window = MsgIndex(windows, S("objectAtIndex:"), i);
            IntPtr title = Msg(Msg(window, S("title")), S("UTF8String"));
            if (Marshal.PtrToStringUTF8(title) == _videoWindowTitle) return window;
        }
        return IntPtr.Zero;
    }

    /// <summary>
    /// La libmpv di macOS non si incorpora in una vista (--wid): crea una finestra sua, nel nostro processo.
    /// La si "adotta": senza bordi, trasparente al mouse, figlia della finestra del player e sotto di lei.
    /// </summary>
    private bool AdoptWindow()
    {
        if (_window != IntPtr.Zero) return true;
        _parent = OwnerWindow();
        if (_parent == IntPtr.Zero) return false;
        _window = FindVideoWindow();
        if (_window == IntPtr.Zero) return false;
        // Stessa forma della finestra del player (angoli arrotondati di sistema): finestra "titolata" con il contenuto
        // a tutta altezza, barra trasparente e senza pulsanti. Prima era senza bordi, con gli angoli vivi sotto
        // quelli arrotondati del player.
        MsgLong(_window, S("setStyleMask:"), 1 | (1 << 15)); // Titled | FullSizeContentView
        MsgBool(_window, S("setTitlebarAppearsTransparent:"), true);
        MsgLong(_window, S("setTitleVisibility:"), 1); // Hidden
        // Niente linea sotto la barra del titolo (invisibile): all'uscita dallo schermo intero AppKit la ridisegnava
        // e restava una riga orizzontale sopra il video.
        if (MsgBoolValueSel(_window, S("respondsToSelector:"), S("setTitlebarSeparatorStyle:"))) MsgLong(_window, S("setTitlebarSeparatorStyle:"), 1); // None
        for (long b = 0; b <= 2; b++)
        {
            IntPtr button = Msg(_window, S("standardWindowButton:"), (IntPtr)b);
            if (button != IntPtr.Zero) MsgBool(button, S("setHidden:"), true);
        }
        MsgBool(_window, S("setHasShadow:"), false);
        MsgBool(_window, S("setIgnoresMouseEvents:"), true);
        MsgBool(_window, S("setExcludedFromWindowsMenu:"), true);
        MsgLong(_window, S("setCollectionBehavior:"), 1 << 8); // FullScreenAuxiliary
        try { CinecoreUnconstrainWindow(_window); } catch (Exception ex) { Console.Error.WriteLine("[windows] vincolo schermo di mpv: " + ex.Message); }
        Msg(_parent, S("addChildWindow:ordered:"), _window, -1); // NSWindowBelow
        // mpv rende chiave la propria finestra durante la creazione, anche con focus-on=never.
        if (MsgBoolValue(_window, S("isKeyWindow"))) Msg(_parent, S("makeKeyWindow"));
        if (Environment.GetEnvironmentVariable("CINECORE_QA_SCRIPT") != null)
            Console.Error.WriteLine("[windows] finestra MPV agganciata");
        // libmpv mette la sua icona all'app quando crea la finestra: si rimette quella di Cinecore (anche poco dopo,
        // perche' mpv puo' reimpostarla al primo fotogramma).
        MacAppIcon.Restore();
        Avalonia.Threading.DispatcherTimer.RunOnce(MacAppIcon.Restore, TimeSpan.FromSeconds(1));
        Avalonia.Threading.DispatcherTimer.RunOnce(MacAppIcon.Restore, TimeSpan.FromSeconds(4));
        return true;
    }

    /// <summary>La finestra video copre sempre tutta quella del player (anche dopo ridimensionamenti e schermo intero).</summary>
    private bool _wasFullscreen;
    private long _forceOrderUntil;

    public void SyncFrame()
    {
        if (_stopping || !AdoptWindow()) return;
        // AppKit puo' riordinare le finestre figlie alla fine dell'animazione fullscreen, anche se erano state
        // aggiunte con NSWindowBelow. Nello Space fullscreen abbassa il video, lasciando invariato il livello
        // dell'HUD: cambiarlo durante l'animazione puo' annullare l'ingresso nello Space.
        bool fullscreen = Owner is Window owner &&
            (owner.WindowState == WindowState.FullScreen || MacWindowChrome.IsNativeFullscreen(owner));
        // Stesso livello del player: nel PiP e nel mini player sta "sempre sopra", e il video con lui.
        long videoLevel = fullscreen ? -1 : (long)MsgULong(_parent, S("level"));
        if ((long)MsgULong(_window, S("level")) != videoLevel) MsgLong(_window, S("setLevel:"), videoLevel);
        // Cambio finestra/schermo intero: per 2 s il video si rimette sempre subito sotto il player. Prima lo si
        // riordinava solo se era davanti al player: se all'uscita restava dietro ad altre finestre o al desktop,
        // l'HUD trasparente mostrava quelle e la finestra sembrava semitrasparente.
        long tick = Environment.TickCount64;
        if (fullscreen != _wasFullscreen) { _wasFullscreen = fullscreen; _forceOrderUntil = tick + 2000; }

        if (!fullscreen)
        {
            IntPtr application = Msg(objc_getClass("NSApplication"), S("sharedApplication"));
            IntPtr ordered = Msg(application, S("orderedWindows"));
            long videoIndex = Msg(ordered, S("indexOfObjectIdenticalTo:"), _window).ToInt64();
            long parentIndex = Msg(ordered, S("indexOfObjectIdenticalTo:"), _parent).ToInt64();
            bool inFront = videoIndex < parentIndex && parentIndex < (long)MsgULong(ordered, S("count")) && MsgBoolValue(application, S("isActive"));
            if (inFront || tick < _forceOrderUntil)
                Msg(_window, S("orderWindow:relativeTo:"), new IntPtr(-1), (long)MsgULong(_parent, S("windowNumber")));
        }
        FollowParentScreen();
        var frame = MsgRect(_parent, S("frame"));
        var now = MsgRect(_window, S("frame"));
        if (Math.Abs(now.X - frame.X) < .5 && Math.Abs(now.Y - frame.Y) < .5 && Math.Abs(now.W - frame.W) < .5 && Math.Abs(now.H - frame.H) < .5)
        {
            ShowAdopted();
            return;
        }
        // Prima del cambio di misura: il fotogramma vecchio si adatta invece di restare tagliato (vedi MacLiquidGlass.m).
        try { CinecoreVideoLayersResize(_window); } catch (Exception) { }
        MsgFrame(_window, S("setFrame:display:"), frame, true);
        ShowAdopted();
        if (Environment.GetEnvironmentVariable("CINECORE_QA_SCRIPT") != null && _syncLogs++ < 6)
        {
            var after = MsgRect(_window, S("frame"));
            Console.Error.WriteLine($"[windows] mpv da {now.X:0},{now.Y:0} a {frame.X:0},{frame.Y:0} {frame.W:0}x{frame.H:0} -> {after.X:0},{after.Y:0}");
        }
    }
    private int _syncLogs;

    /// <summary>Finestra al suo posto: ora si puo' vedere (era nata trasparente, CinecoreHideNewMpvWindows).</summary>
    private void ShowAdopted()
    {
        if (MsgDoubleValue(_window, S("alphaValue")) < 1) MsgDouble(_window, S("setAlphaValue:"), 1);
    }

    /// <summary>
    /// mpv tiene la sua finestra sullo schermo numero "screen" (indice in NSScreen.screens) e ce la riporta a ogni
    /// spostamento. Quando uno schermo si spegne o si accende gli indici si riordinano: lo stesso numero indica un altro
    /// schermo e il video restava li' mentre il player era altrove (player nero, frequenza dello schermo sbagliato).
    /// Si riallinea "screen"/"fs-screen" allo schermo dove sta davvero il player.
    /// </summary>
    private long _screenFixAt;
    [System.Runtime.InteropServices.DllImport("libCinecoreGlass.dylib")] private static extern int CinecoreUnconstrainWindow(IntPtr window);
    [System.Runtime.InteropServices.DllImport("libCinecoreGlass.dylib")] private static extern int CinecoreHideNewMpvWindows();
    [System.Runtime.InteropServices.DllImport("libCinecoreGlass.dylib")] private static extern int CinecoreVideoLayersResize(IntPtr window);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void MsgDouble(IntPtr obj, IntPtr sel, double a);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern double MsgDoubleValue(IntPtr obj, IntPtr sel);

    private void FollowParentScreen()
    {
        IntPtr parentScreen = Msg(_parent, S("screen"));
        if (parentScreen == IntPtr.Zero) return;
        IntPtr screens = Msg(objc_getClass("NSScreen"), S("screens"));
        long index = Msg(screens, S("indexOfObject:"), parentScreen).ToInt64();
        if (index < 0 || index >= (long)MsgULong(screens, S("count"))) return;
        bool moved = Msg(_window, S("screen")) != parentScreen;
        if (index == _screenIndex && !moved) return;
        long now = Environment.TickCount64;
        if (index == _screenIndex && now - _screenFixAt < 1000) return;
        _screenFixAt = now;
        int target = (int)index;
        _screenIndex = target;
        Console.Error.WriteLine($"[windows] schermo del player cambiato: mpv su schermo {target}");
        if (_work.IsAddingCompleted) return;
        try
        {
            _work.Add(() =>
            {
                string value = target.ToString(CultureInfo.InvariantCulture);
                SetProperty("screen", value);
                SetProperty("fs-screen", value);
            });
        }
        catch (InvalidOperationException) { }
    }

    private void DestroyVideoWindow()
    {
        if (_window == IntPtr.Zero) return;
        try
        {
            // La finestra e' di mpv: la chiude lui alla distruzione. Intanto la stacchiamo e la nascondiamo.
            if (_parent != IntPtr.Zero) Msg(_parent, S("removeChildWindow:"), _window);
            Msg(_window, S("orderOut:"), IntPtr.Zero);
        }
        catch { }
        _window = IntPtr.Zero;
    }

    // ------------------------------------------------------------------ riproduzione
    private IntPtr _ctx;
    private Thread? _events;
    private volatile bool _stopping;
    private volatile string? _webRetry; // indirizzo di YouTube da riaprire se il server lo rifiuta all'inizio
    private int _webRetries;
    private readonly Action<string> _line;
    private readonly Action _exited;
    private Timer? _poll;
    private bool _readySent;

    /// <param name="line">Righe del protocollo del VideoHost (ready, pos, ended, error, tracks, media, stats, info).</param>
    public MpvEngine(Action<string> line, Action exited) { _line = line; _exited = exited; }

    public bool IsRunning => (_ctx != IntPtr.Zero || _starting) && !_stopping;

    // Tutte le chiamate a libmpv su un thread suo: su macOS il vo crea e aggiorna la vista passando dal thread
    // principale (dispatch sincrono), e una chiamata bloccante fatta da li' lo bloccherebbe per sempre.
    private readonly System.Collections.Concurrent.BlockingCollection<Action> _work = new();
    private Thread? _worker;
    private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task Stopped => _stopped.Task;
    private bool _disposing;

    /// <summary>Indirizzo dell'audio separato (video e audio divisi, come su YouTube), aggiunto e scelto all'apertura.</summary>
    public string? ExternalAudio { get; set; }
    private volatile bool _replacing;
    /// <summary>Quale traccia audio del file esterno (ordinale fra le sue tracce audio).</summary>
    public int ExternalAudioOrdinal { get; set; }

#if CINECORE_WINDOWS
    internal double InitialMargin { get; set; }
#endif
    public void Start(string file, double startSeconds = 0, string? outputUid = null)
    {
        EnsureResolver();
        _line("info mpv: avvio");
        // La finestra di mpv nasce invisibile e ausiliaria: la si mostra solo dopo averla messa sotto il player.
        try { CinecoreHideNewMpvWindows(); } catch (Exception ex) { Console.Error.WriteLine("[windows] aggancio mpv: " + ex.Message); }
        _parent = OwnerWindow();
        // mpv apre la sua finestra gia' dove sta il player (punti, origine in alto a sinistra), poi la si adotta.
        string geometry = "";
        if (_parent != IntPtr.Zero)
        {
            var f = MsgRect(_parent, S("frame"));
            var screen = MsgRect(Msg(_parent, S("screen")), S("frame"));
            geometry = string.Create(CultureInfo.InvariantCulture, $"{(int)f.W}x{(int)f.H}+{(int)(f.X - screen.X)}+{(int)(screen.Y + screen.H - f.Y - f.H)}");
            // Lo schermo del player: senza, mpv tiene la sua finestra sullo schermo principale (AppKit la riporta li'
            // a ogni spostamento) e il video finiva su un altro schermo o un'altra scrivania.
            IntPtr screens = Msg(objc_getClass("NSScreen"), S("screens"));
            long index = Msg(screens, S("indexOfObject:"), Msg(_parent, S("screen"))).ToInt64();
            if (index >= 0 && index < (long)MsgULong(screens, S("count"))) _screenIndex = (int)index;
        }
        _worker = new Thread(() =>
        {
            foreach (var job in _work.GetConsumingEnumerable())
            {
                try { job(); } catch (Exception ex) { _line("info mpv: " + ex.Message); }
            }
        }) { IsBackground = true, Name = "mpv commands" };
        _worker.Start();
        _starting = true;
        _work.Add(() =>
        {
            try { Init(file, geometry, startSeconds, outputUid); }
            catch (Exception ex) { _line("error " + ex.Message); }
            finally { _starting = false; }
        });
    }

    private volatile bool _starting;
    private int _screenIndex = -1;
    // Una sola libmpv viva alla volta: la parte macOS di mpv (finestra, app) e' unica per processo, e una nuova
    // apertura mentre la precedente si chiude falliva ("loading failed").
    private static readonly SemaphoreSlim OneAtATime = new(1, 1);
    private bool _holding;
    private Avalonia.Threading.DispatcherTimer? _follow;

    private void Init(string file, string geometry, double startSeconds, string? outputUid)
    {
        if (!OneAtATime.Wait(TimeSpan.FromSeconds(8))) throw new InvalidOperationException("mpv occupato");
        _holding = true;
        if (_stopping) return;
        _ctx = mpv_create();
        if (_ctx == IntPtr.Zero) throw new InvalidOperationException("libmpv non disponibile");
        void Opt(string k, string v) => mpv_set_option_string(_ctx, U(k), U(v));
        if (geometry.Length > 0) Opt("geometry", geometry);
        if (_screenIndex >= 0) { Opt("screen", _screenIndex.ToString(CultureInfo.InvariantCulture)); Opt("fs-screen", _screenIndex.ToString(CultureInfo.InvariantCulture)); }
        Opt("title", _videoWindowTitle);
        // La finestra la comanda il player: niente ridimensionamenti alle dimensioni del video, bordi, trascinamenti.
        Opt("auto-window-resize", "no");
        Opt("keepaspect-window", "no");
        Opt("border", "no");
        Opt("title-bar", "no");
        Opt("window-dragging", "no");
        Opt("focus-on", "never");
        Opt("native-fs", "no");
        Opt("hidpi-window-scale", "yes"); // La geometria iniziale e' espressa in punti AppKit.
        Opt("config", "no");
        Opt("input-default-bindings", "no");
        Opt("input-vo-keyboard", "no");
        Opt("input-cursor", "no");
        Opt("cursor-autohide", "no");
        Opt("osc", "no");
        Opt("osd-level", "0");
        Opt("ytdl", "no");
        Opt("keep-open", "no");
        Opt("idle", "yes");
        Opt("force-window", "yes");
        // Server spento o irraggiungibile: errore dopo 12 s invece di 30 (resta la schermata di caricamento).
        Opt("curl-connect-timeout", "12");
        Opt("network-timeout", "12");
        // Salti su un film di rete: il FFmpeg di mpv riusa la connessione e per farlo si scarica tutto il file fino in
        // fondo (minuti di attesa). Oltre 64 KB si chiede il punto al server. multiple_requests serve: senza, FFmpeg
        // riusa una connessione gia' chiusa e il film finisce di colpo.
        Opt("stream-lavf-o", Environment.GetEnvironmentVariable("CINECORE_MPV_LAVFO") ?? "multiple_requests=1,short_seek_size=65536");
        // Rete piu' lenta del film: si riparte con 3 secondi pronti (con 1 si rifermava subito).
        Opt("cache-pause-wait", "3");
        // Impostazioni › MPV (come Windows, MpvPlaybackSettings): vo, hwdec, scaler, HDR, deband, audio, sottotitoli.
        // Predefiniti: vo=gpu-next, hwdec=videotoolbox, target-colorspace-hint=yes (HDR in EDR), cache 400 MiB/30 s.
        foreach (var (name, value) in ComponentSettings.MpvOptions()) Opt(name, value);
        // Audio › Uscita audio: un dispositivo preciso invece della predefinita di macOS.
        string audioUid = outputUid ?? MacAudioDevices.ConfiguredOutputUid;
        if (audioUid.Length > 0) Opt("audio-device", "coreaudio/" + audioUid);
        Opt("coreaudio-spatial", MacSettings.SpatialMode);
        // DTS:X con i quattro canali alti (libavcodec patchata, mac/build-ffmpeg-dtsx.sh) solo verso lo spazializzatore:
        // verso un ricevitore in PCM il letto 7.1 originale resta com'e'.
        // TrueHD Atmos: gli oggetti resi in 7.1.4 da LibTrueHD (patch truehd-atmos di libmpv), stessa regola.
        _audioUid = audioUid;
        _objectAudio = ObjectAudioFor(audioUid);
        if (_objectAudio) { Opt("ad-lavc-o", "x_heights=1"); Opt("ad-truehd-atmos", "yes"); }
        // Niente slang (come Windows): con slang=it mpv accendeva i sottotitoli italiani completi a ogni film anche con
        // l'audio italiano. E subs-fallback=no: altrimenti mpv accende comunque la traccia marcata "default" (spesso i
        // sottotitoli completi). All'avvio restano solo i forzati nella lingua dell'audio (subs-fallback-forced).
        Opt("alang", AudioTrackPreference.MpvAlang());
        Opt("subs-fallback", "no");
        Opt("terminal", "no");
        // Shader della GPU compilati una volta sola (la prima apertura spendeva ~2,5 s a crearli).
        string shaders = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Caches", "Cinecore", "mpv-shaders");
        try { Directory.CreateDirectory(shaders); Opt("gpu-shader-cache-dir", shaders); } catch { }
        // Bitstream (Preferenza uscita audio › Auto): Dolby e DTS originali al ricevitore. CoreAudio lo fa solo in uscita
        // esclusiva; se il dispositivo non accetta il formato compresso mpv torna da solo al PCM.
        string codecs = MacAudioDevices.Passthrough(audioUid);
        if (codecs.Length > 0)
        {
            Opt("audio-spdif", codecs);
            Opt("ao", "coreaudio_exclusive,coreaudio");
            SpdifCodecs = codecs;
        }
        if (Environment.GetEnvironmentVariable("CINECORE_MPV_AO") is { Length: > 0 } ao) Opt("ao", ao);
        if (Environment.GetEnvironmentVariable("CINECORE_VIDEOHOST_MUTE") == "1") Opt("mute", "yes");
        // Solo per le prove: il registro di mpv su file.
        if (Environment.GetEnvironmentVariable("CINECORE_MPV_LOG") is { Length: > 0 } log) { Opt("log-file", log); Opt("msg-level", "all=v"); }
        if (startSeconds > 0) Opt("start", startSeconds.ToString("0.###", CultureInfo.InvariantCulture));
        // [2026-11-22] Avvio in pausa: mpv prepara uscita video e primo fotogramma, poi parte (EventPlaybackRestart).
        // Partendo subito perdeva 2 fotogrammi nel primo secondo, come madVR senza "delay playback start".
        _holdStart = Environment.GetEnvironmentVariable("CINECORE_MPV_HOLD") != "0";
        if (_holdStart) Opt("pause", "yes");
        // DVD con i menu: una diretta locale prodotta dal navigatore. Niente cache lunga (i menu devono rispondere
        // subito) e formato MPEG-PS dichiarato (l'analisi del formato non aspetta dati che arrivano solo coi pulsanti).
        if (file.Contains("/dvdnav/", StringComparison.Ordinal))
        {
            Opt("cache", "no");
            Opt("demuxer-readahead-secs", "1");
            Opt("demuxer-lavf-format", "mpeg");
            Opt("demuxer-lavf-probesize", "65536");
            Opt("network-timeout", "0");
        }
        // Blu-ray con i menu (MacBlurayNav): la stessa diretta, in MPEG-TS. Il flusso dei pulsanti (IG) e' gia' tolto
        // dal navigatore, cosi' l'analisi finisce appena ha video e audio.
        else if (file.Contains("/bdnav/", StringComparison.Ordinal))
        {
            Opt("cache", "no");
            Opt("demuxer-readahead-secs", "1");
            Opt("demuxer-lavf-format", "mpegts");
            Opt("demuxer-lavf-probesize", "1000000");
            Opt("demuxer-lavf-analyzeduration", "1");
            Opt("network-timeout", "0");
        }
        int init = mpv_initialize(_ctx);
        MacAppIcon.RestoreSoon(); // libmpv mette la sua icona all'app
        if (init < 0) throw new InvalidOperationException("mpv: " + Marshal.PtrToStringUTF8(mpv_error_string(init)));
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            // La finestra video segue quella del player anche durante le animazioni (schermo intero, ridimensionamenti).
            _follow = new Avalonia.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(100), Avalonia.Threading.DispatcherPriority.Background, (_, _) => SyncFrame());
            if (!_stopping) _follow.Start();
        });
        _events = new Thread(EventLoop) { IsBackground = true, Name = "mpv events" };
        _events.Start();
        bool stream = (file.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || file.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) && !file.Contains("/dvdnav/", StringComparison.Ordinal) && !file.Contains("/bdnav/", StringComparison.Ordinal);
        _line("info mpv: apro il file");
        // Blu-ray (MacDisc.MpvUrl): libbluray dal disco o dalla cartella, titolo principale.
        if (file.StartsWith("cinecore-bd:", StringComparison.Ordinal))
        {
            var parts = file["cinecore-bd:".Length..].Split('|', 2);
            MacDisc.PrepareProtection(parts[0]); // MakeMKV o libaacs (protetti), prima che libbluray apra il disco
            SetProperty("bluray-device", parts[0]);
            file = "bd://" + (parts.Length > 1 ? parts[1] : ""); // bd://mpls/N per un titolo scelto
        }
        // YouTube risponde 403 a chi chiede un file grande tutto insieme (soprattutto i 4K): si chiede a pezzi da 10 MB, come yt-dlp.
        if (file.Contains(".googlevideo.com/", StringComparison.OrdinalIgnoreCase))
        {
            SetProperty("curl-max-request-size", "10000000");
            SetProperty("stream-lavf-o", "request_size=10000000");
            _webRetry = file; _webRetries = 4;
        }
        Command("loadfile", stream ? CinecorePlayer2025.Utilities.JellyfinClient.PlaybackUrl(file) : file);
        _poll = new Timer(_ => QueuePoll(), null, 250, 250);
    }

    private void Command(params string[] args) => CommandResult(args);

    private int CommandResult(params string[] args)
    {
        if (_ctx == IntPtr.Zero) return -1;
        var ptrs = new IntPtr[args.Length + 1];
        try
        {
            for (int i = 0; i < args.Length; i++) ptrs[i] = Marshal.StringToCoTaskMemUTF8(args[i]);
            return mpv_command(_ctx, ptrs);
        }
        finally { foreach (var p in ptrs) if (p != IntPtr.Zero) Marshal.FreeCoTaskMem(p); }
    }

    /// <summary>I codec ammessi in passthrough per l’uscita aperta.</summary>
    public string SpdifCodecs { get; private set; } = "";
    private bool _dtsSpdif;

    /// <summary>
    /// Traccia audio in corso DTS semplice: si aggiunge "dts" ad audio-spdif (bitstream); DTS-HD/DTS:X restano decodificati.
    /// Solo dal thread dei comandi o dal ciclo eventi (mai dal thread principale).
    /// </summary>
    private void ApplyDtsPassthrough()
    {
        if (SpdifCodecs.Length == 0 || !MacAudioDevices.CanCarryDts(SpdifCodecs)) return;
        string? codec = Text("current-tracks/audio/codec"), profile = Text("current-tracks/audio/codec-profile");
        if (codec == null) return;
        bool want = MacAudioDevices.IsPlainDts(codec, profile);
        if (want == _dtsSpdif) return;
        _dtsSpdif = want;
        SetProperty("audio-spdif", want ? SpdifCodecs + ",dts" : SpdifCodecs);
        _line($"info mpv: {codec} {profile} -> {(want ? "bitstream DTS" : "PCM")}");
    }
    public string? OutputFormat { get; private set; }
    internal volatile bool ShowStatistics;
    internal volatile string? Statistics;

    private void SetProperty(string name, string value) { if (_ctx != IntPtr.Zero) mpv_set_property_string(_ctx, U(name), U(value)); }

    /// <summary>
    /// DTS:X 7.1.4 e oggetti TrueHD Atmos: solo verso lo spazializzatore (cuffie, altoparlanti del Mac con l'audio spaziale).
    /// Verso un ricevitore o un DAC resta il letto 7.1 originale. Vale per mpv e per l'audio affiancato di madVR / MPC-VR.
    /// </summary>
    public static bool ObjectAudioFor(string uid) => MacSettings.SpatialAudio && MacAudioDevices.IsSpatialOutput(uid);

    private string _audioUid = "";
    private bool _objectAudio;

    /// <summary>
    /// Uscita o audio spaziale cambiati a film avviato: accende o spegne i decoder a oggetti. ad-truehd-atmos ha UPDATE_AD
    /// (patch truehd-atmos): se cambia, mpv ricrea il decoder audio, che rilegge anche ad-lavc-o. Prima restavano quelli
    /// dell'apertura (AirPods collegati a film avviato: niente 7.1.4; staccati: 7.1.4 ridotto verso le casse).
    /// </summary>
    private void ApplyObjectAudio(string uid)
    {
        _audioUid = uid;
        bool want = ObjectAudioFor(uid);
        if (want == _objectAudio) return; // stesso stato: niente decoder ricreato
        _objectAudio = want;
        SetProperty("ad-lavc-o", want ? "x_heights=1" : "");
        SetProperty("ad-truehd-atmos", want ? "yes" : "no");
    }

    private double Double(string name) => _ctx != IntPtr.Zero && mpv_get_property(_ctx, U(name), FormatDouble, out double v) >= 0 ? v : 0;
    private bool Flag(string name) => _ctx != IntPtr.Zero && mpv_get_property_flag(_ctx, U(name), FormatFlag, out int v) >= 0 && v != 0;
    private long Long(string name) => _ctx != IntPtr.Zero && mpv_get_property_long(_ctx, U(name), FormatInt64, out long v) >= 0 ? v : 0;
    private string? Text(string name)
    {
        if (_ctx == IntPtr.Zero) return null;
        IntPtr p = mpv_get_property_string(_ctx, U(name));
        if (p == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUTF8(p); } finally { mpv_free(p); }
    }

    private long _frameSince;
    private int _audioRescue;

    /// <summary>
    /// Il primo fotogramma c'e' ma il film non parte: mpv aspetta un'uscita audio che non si avvia (bitstream rifiutato
    /// dall'uscita digitale, dispositivo scollegato) e aspetterebbe per sempre. Prima si ripiega sul PCM, poi si parte
    /// senza audio. La rete lenta non c'entra: li' il primo fotogramma non e' ancora arrivato.
    /// </summary>
    private void WatchAudioStart()
    {
        try
        {
            if (_audioRescue >= 2 || Long("video-params/w") <= 0 || (Text("aid") ?? "no") == "no") return;
            long now = Environment.TickCount64;
            if (_frameSince == 0) { _frameSince = now; return; }
            if (now - _frameSince < 1500 || _work.IsAddingCompleted) return;
            _frameSince = now;
            bool toPcm = _audioRescue++ == 0 && !string.IsNullOrEmpty(Text("audio-spdif"));
            if (!toPcm) _audioRescue = 2;
            string output = (Text("current-ao") ?? "nessuna") + " " + (Text("audio-out-params/format") ?? "");
            _work.Add(() =>
            {
                if (_readySent || _stopping) return;
                _line("info mpv: audio fermo (" + output.Trim() + "), " + (toPcm ? "passo al PCM" : "parto senza audio"));
                if (toPcm) { SetProperty("audio-spdif", ""); SetProperty("audio-exclusive", "no"); CommandResult("ao-reload"); }
                else SetProperty("aid", "no");
            });
        }
        catch { }
    }

    private int _pollCount, _seekPolls, _stillPolls;
    private double _stillAt = -1;
    private bool _audioFailed;

    /// <summary>L'uscita audio non si e' aperta: mpv ha tolto lui la traccia (il film ne ha, nessuno l'ha spenta).</summary>
    private bool AudioFailed()
    {
        if (_audioFailed) return string.IsNullOrEmpty(Text("current-ao"));
        if (VideoHostClient.Silent || (Text("aid") ?? "no") != "no" || !string.IsNullOrEmpty(Text("current-ao"))) return false;
        for (long i = 0, n = Long("track-list/count"); i < n; i++)
            if (Text($"track-list/{i}/type") == "audio") return _audioFailed = true;
        return false;
    }

    /// <summary>
    /// All'apertura l'app conferma la traccia audio. Con l'uscita guasta era un secondo tentativo inutile che faceva
    /// rileggere il film da capo e lo lasciava fermo sul primo fotogramma. Piu' avanti la scelta dell'utente si rispetta.
    /// </summary>
    private bool AudioJustFailed()
    {
        if (_pollCount > 12 || !AudioFailed()) return false;
        _line("info mpv: uscita audio non disponibile, il film va senza audio");
        return true;
    }

    /// <summary>In riproduzione ma fermo da due secondi, senza rete ne' salti in corso: con l'uscita audio guasta mpv resta
    /// ad aspettarla. Si toglie l'audio e si riparte dallo stesso punto.</summary>
    private void WatchStill(double position, double duration, bool idle)
    {
        if (idle || position != _stillAt || duration > 0 && duration - position < 2) { _stillAt = position; _stillPolls = 0; return; }
        if (++_stillPolls != 8 || !string.IsNullOrEmpty(Text("current-ao")) || Flag("eof-reached")) return;
        _line("info mpv: fermo senza uscita audio, riparto senza audio");
        _audioFailed = true;
        SetProperty("aid", "no");
        Command("seek", position.ToString("0.###", CultureInfo.InvariantCulture), "absolute+exact");
    }
    private bool _waiting;
    private long _reportHwAt;
    private int _pollPending;

    // Una sola lettura pendente, sul thread dei comandi insieme alla distruzione del contesto.
    private void QueuePoll()
    {
        if (_stopping || Interlocked.Exchange(ref _pollPending, 1) != 0) return;
        try
        {
            _work.Add(() =>
            {
                try { Poll(); }
                finally { Volatile.Write(ref _pollPending, 0); }
            });
        }
        catch (InvalidOperationException) { } // coda chiusa durante Stop
    }

    private long _loggedDrops, _dropsLoggedAt = -30000;

    private void Poll()
    {
        if (_stopping) return;
        if (!_readySent) { WatchAudioStart(); return; }
        try
        {
            OutputFormat = Text("audio-out-params/format");
            if (SpdifCodecs.Length > 0 && _pollCount % 2 == 0 && !_work.IsAddingCompleted)
                try { _work.Add(ApplyDtsPassthrough); } catch (InvalidOperationException) { }
            double pos = Double("time-pos"), dur = Double("duration");
            bool paused = Flag("pause");
            _line(string.Create(CultureInfo.InvariantCulture, $"pos {pos:0.000} {dur:0.000} {(paused ? "paused" : "playing")}"));
            // Rete piu' lenta del film: mpv si ferma da solo ad aspettare, qui lo si dice all'app.
            // Anche un salto che aspetta i dati dal server (piu' di mezzo secondo) e' un'attesa di rete.
            _seekPolls = Flag("seeking") && Flag("demuxer-via-network") ? _seekPolls + 1 : 0;
            bool waiting = !paused && (Flag("paused-for-cache") || _seekPolls > 2);
            WatchStill(pos, dur, paused || waiting || _seekPolls > 0);
            if (waiting != _waiting) { _waiting = waiting; _line(waiting ? "buffering 1" : "buffering 0"); }
            if (++_pollCount % 4 == 0)
            {
                if (Flag("demuxer-via-network"))
                    _line(string.Create(CultureInfo.InvariantCulture, $"net {Double("demuxer-cache-duration"):0.0} {Long("cache-speed") * 8 / 1000}"));
                long drops = Long("frame-drop-count");
                string stats = "stats persi=" + drops.ToString(CultureInfo.InvariantCulture);
                // Uso normale: fotogrammi persi nel registro di sessione (al massimo una riga ogni 30 s), con quello che serve
                // a capire perche' (schermo, decodifica, ritardi, risparmio energetico). Prima non restava traccia.
                if (drops < _loggedDrops) _loggedDrops = 0; // nuovo file: mpv riparte da zero
                if (drops > _loggedDrops && Environment.TickCount64 - _dropsLoggedAt > 30000)
                {
                    Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"[mpv] fotogrammi persi {drops} (+{drops - _loggedDrops}) pos={pos:0} schermoHz={Double("display-fps"):0.###} videoFps={Double("container-fps"):0.###} decoderPersi={Long("decoder-frame-drop-count")} ritardati={Long("vo-delayed-frame-count")} hwdec={Text("hwdec-current") ?? "no"} video={Text("video-params/w")}x{Text("video-params/h")} {Text("video-params/gamma")} uscita={Text("osd-dimensions/w")}x{Text("osd-dimensions/h")} risparmio={MacPower.LowPowerMode}"));
                    _loggedDrops = drops; _dropsLoggedAt = Environment.TickCount64;
                }
                if (Environment.GetEnvironmentVariable("CINECORE_QA_SCRIPT") != null)
                {
                    stats += string.Create(CultureInfo.InvariantCulture,
                        $" pos={pos:0.000} sorgenteFps={Double("container-fps"):0.###} videoFps={Double("estimated-vf-fps"):0.###} schermoHz={Double("display-fps"):0.###} decoderPersi={Long("decoder-frame-drop-count")} ritardati={Long("vo-delayed-frame-count")} hwdec={Text("hwdec-current") ?? "no"}");
                    Console.Error.WriteLine("[qa-mpv] " + stats + string.Create(CultureInfo.InvariantCulture,
                        $" audio={OutputFormat} ao={Text("current-ao")} avMs={Double("avsync") * 1000:0.0} audioPts={Double("audio-pts"):0.000}"));
                }
                _line(stats);
                // Bitrate in tempo reale per la scheda Info (anche YouTube e DLNA).
                long vbr = (long)Double("video-bitrate"), abr = (long)Double("audio-bitrate");
                if (vbr > 0 || abr > 0) _line(string.Create(CultureInfo.InvariantCulture, $"media vbr={vbr / 1000};abr={abr / 1000}"));
            }
            if (_reportHwAt != 0 && Environment.TickCount64 >= _reportHwAt)
            {
                _reportHwAt = 0;
                _line("info mpv: decodifica " + (Text("hwdec-current") ?? "no"));
                ReportMedia();
            }
            if (_pollCount != 6) return;
            // VideoToolbox a volte non parte alla prima apertura (sessione rifiutata) e mpv resta in software, con 5-7
            // volte la CPU: un secondo tentativo, una volta sola, poco dopo l'avvio.
            // [2026-11-22] Su Windows il secondo tentativo usa il decoder scelto in Componenti (prima chiedeva videotoolbox,
            // che li' non esiste); se l'utente ha scelto la CPU ("no") non si ritenta.
            if (_pollCount == 6) { ReportTracks(); ReportMedia(); }
            string retryHwdec = OperatingSystem.IsWindows() ? ComponentSettings.MpvHwdec() : "videotoolbox";
            if (retryHwdec != "no" && (Text("hwdec-current") ?? "no") is "no" or ""
                && (Text("video-codec") ?? "").ToLowerInvariant() is var codec && (codec.Contains("hevc") || codec.Contains("h.264") || codec.Contains("av1") || codec.Contains("vp9") || codec.Contains("prores")))
            {
                SetProperty("hwdec", "no");
                SetProperty("hwdec", retryHwdec);
                // Lascia passare pausa, seek e stop mentre il decoder si assesta.
                _reportHwAt = Environment.TickCount64 + 800;
            }
        }
        catch { }
    }

    private void EventLoop()
    {
        IntPtr ctx = _ctx;
        while (!_stopping)
        {
            IntPtr p;
            try { p = mpv_wait_event(ctx, 1); } catch { return; }
            if (p == IntPtr.Zero) continue;
            var ev = Marshal.PtrToStructure<MpvEvent>(p);
            switch (ev.EventId)
            {
                case EventShutdown:
                    if (!_stopping) { _stopping = true; _exited(); }
                    return;
                case EventFileLoaded:
                    _line("info mpv: file aperto");
                    _webRetry = null;
                    ApplyDtsPassthrough();
                    // Audio in un flusso a parte (YouTube): come SetExternalAudioUrl di Windows.
                    if (!string.IsNullOrWhiteSpace(ExternalAudio))
                    {
                        int added = CommandResult("audio-add", ExternalAudio!, "select", "Audio esterno");
                        // YouTube ogni tanto rifiuta (403) un indirizzo appena creato e lo accetta poco dopo: senza riprovare il video restava muto.
                        for (int again = 0; added < 0 && again < 3 && !_stopping && ExternalAudio!.StartsWith("http", StringComparison.OrdinalIgnoreCase); again++)
                        {
                            Thread.Sleep(500);
                            added = CommandResult("audio-add", ExternalAudio!, "select", "Audio esterno");
                        }
                        // Un file con piu' tracce: mpv le aggiunge tutte e attiva la prima, qui si passa a quella scelta.
                        if (added >= 0 && ExternalAudioOrdinal > 0 && ExternalAudioId() is { } aid) SetProperty("aid", aid.ToString(CultureInfo.InvariantCulture));
                        _line($"info mpv: audio separato {(added >= 0 ? "aggiunto" : "non aggiunto: " + Marshal.PtrToStringUTF8(mpv_error_string(added)))}");
                        ReportTracks();
                    }
                    break;
                case EventPlaybackRestart:
                    if (_holdStart) { _holdStart = false; SetProperty("pause", "no"); }
                    // Nuova qualita' partita: anche risoluzione e tracce nuove (prima restava scritta la qualita' di prima).
                    if (_replacing) { _replacing = false; ReportTracks(); ReportMedia(); _line("replaced"); }
                    // Nuovo tratto del disco con i menu (menu -> film): le sue tracce, prima restavano quelle del menu.
                    else if (_navLoaded && _readySent) { _navLoaded = false; ReportTracks(); ReportMedia(); }
                    if (!_readySent)
                    {
                        _readySent = true;
                        _line("ready mpv");
                        ReportTracks();
                        ReportMedia();
                    }
                    break;
                case EventEndFile:
                    var end = ev.Data != IntPtr.Zero ? Marshal.PtrToStructure<MpvEndFile>(ev.Data) : default;
                    if (end.Reason == 0) _line("ended");                       // EOF
                    else if (end.Reason == 4 && _webRetry is { } web && _webRetries > 0 && !_stopping)
                    {
                        // Lo stesso rifiuto sul video, prima che si sia mai aperto.
                        _webRetries--;
                        Thread.Sleep(700);
                        if (!_stopping) { _line("info mpv: riprovo ad aprire il video"); Command("loadfile", web); }
                    }
                    else if (end.Reason == 4) _line("error " + (Marshal.PtrToStringUTF8(mpv_error_string(end.Error)) ?? "apertura non riuscita"));
                    break;
            }
        }
    }

    // Indici come quelli di LAV, unici fra i gruppi: 1xx audio, 2xx sottotitoli (e 299 = "Nessun sottotitolo").
    private const int AudioBase = 100, SubBase = 200, SubOff = 299;

    /// <summary>L'id di mpv della traccia scelta nel file esterno (la prima se l'ordinale non esiste piu').</summary>
    private int? ExternalAudioId()
    {
        if (Text("track-list") is not { } json) return null;
        using var doc = JsonDocument.Parse(json);
        var ids = doc.RootElement.EnumerateArray()
            .Where(t => t.TryGetProperty("type", out var ty) && ty.GetString() == "audio" && t.TryGetProperty("external", out var ex) && ex.GetBoolean())
            .Select(t => t.GetProperty("id").GetInt32()).ToList();
        return ids.Count == 0 ? null : ids[ExternalAudioOrdinal < ids.Count ? ExternalAudioOrdinal : 0];
    }

    private volatile bool _navLoaded;

    private void ReportTracks()
    {
        try
        {
            string? json = Text("track-list");
            if (json == null) { _line("tracks"); return; }
            var parts = new List<string>();
            bool anySub = false, subOn = false;
            int? externalId = string.IsNullOrWhiteSpace(ExternalAudio) ? null : ExternalAudioId();
            foreach (var t in JsonDocument.Parse(json).RootElement.EnumerateArray())
            {
                string type = t.TryGetProperty("type", out var ty) ? ty.GetString() ?? "" : "";
                int id = t.TryGetProperty("id", out var i) ? i.GetInt32() : 0;
                bool selected = t.TryGetProperty("selected", out var se) && se.GetBoolean();
                string title = t.TryGetProperty("title", out var ti) ? ti.GetString() ?? "" : "";
                string lang = t.TryGetProperty("lang", out var la) ? la.GetString() ?? "" : "";
                string codec = t.TryGetProperty("codec", out var co) ? co.GetString() ?? "" : "";
                string name = string.Join(" ", new[] { title, lang.Length > 0 ? $"[{lang}]" : "" }.Where(s => s.Length > 0));
                if (type == "audio")
                {
                    // Del file esterno si mostra solo la traccia scelta, con lo stesso nome negli altri motori.
                    if (externalId != null && t.TryGetProperty("external", out var outside) && outside.GetBoolean())
                    {
                        if (id != externalId) continue;
                        name = "Audio esterno" + (lang.Length > 0 ? $" [{lang}]" : "");
                    }
                    int ch = t.TryGetProperty("demux-channel-count", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt32() : 0;
                    string detail = codec.ToUpperInvariant() + (ch > 0 ? $" {(ch == 6 ? "5.1" : ch == 8 ? "7.1" : ch == 2 ? "2.0" : ch + "ch")}" : "");
                    parts.Add(Entry(AudioBase + id, 1, selected, $"A: {(name.Length > 0 ? name : "Traccia " + id)} ({detail.Trim()})"));
                }
                else if (type == "sub")
                {
                    anySub = true; subOn |= selected;
                    bool forced = t.TryGetProperty("forced", out var f) && f.GetBoolean();
                    bool external = t.TryGetProperty("external", out var ex) && ex.GetBoolean();
                    parts.Add(Entry(SubBase + id, 2, selected, $"S: {(name.Length > 0 ? name : "Traccia " + id)}{(forced ? " [Forced]" : "")}{(external ? " (esterno)" : "")}"));
                }
            }
            if (anySub) parts.Add(Entry(SubOff, 2, !subOn, "No subtitles"));
            _line("tracks " + string.Join('\t', parts));
        }
        catch (Exception ex) { _line("info tracks " + ex.Message); _line("tracks"); }

        static string Entry(int index, int group, bool on, string name) =>
            $"{index}\u001f{group}\u001f{(on ? 1 : 0)}\u001f{name.Replace('\t', ' ').Replace('\u001f', ' ')}";
    }

    private void ReportMedia()
    {
        try
        {
            string hw = Text("hwdec-current") ?? "no";
            string codec = Text("video-codec") ?? "";
            var parts = new List<string>
            {
                "vdec=" + (codec.Length > 0 ? codec : "mpv") + (hw is "no" or "" ? " (software)" : " (" + hw + ")"),
                "vout=mpv (libplacebo)",
                "rver=" + (Text("mpv-version") ?? "mpv"),
            };
            parts.Add("ao=" + (_pollCount >= 6 && AudioFailed() ? "none" : "ok"));
            long w = Long("dwidth"), h = Long("dheight");
            if (w > 0 && h > 0) parts.Add($"voutsize={w}x{h}");
            // Quello che esce davvero (audio-out-params); all'avvio non c'e' ancora e la riga si rimanda poco dopo.
            string source = Long("audio-out-params/samplerate") > 0 ? "audio-out-params" : "audio-params";
            long ch = Long(source + "/channel-count"), rate = Long(source + "/samplerate");
            if (ch > 0) parts.Add("aout=" + ch);
            if (rate > 0) parts.Add("arate=" + rate);
            string fmt = Text(source + "/format") ?? "";
            if (fmt.Length > 0) { parts.Add("afloat=" + (fmt.StartsWith("float", StringComparison.Ordinal) ? "1" : "0")); parts.Add("abits=" + (fmt.Contains("32") || fmt.StartsWith("float") ? "32" : fmt.Contains("24") ? "24" : "16")); }
            _line("media " + string.Join(";", parts));
        }
        catch { }
    }

    /// <summary>Comandi del protocollo del VideoHost tradotti per mpv.</summary>
    public void Send(string command)
    {
        if (!IsRunning) return;
        if (command.StartsWith("rect ", StringComparison.Ordinal)) { SyncFrame(); return; }
        if (!_work.IsAddingCompleted) try { _work.Add(() => Execute(command)); } catch (InvalidOperationException) { }
    }

    private void Execute(string command)
    {
        if (_ctx == IntPtr.Zero || _stopping) return;
        var p = command.Split(' ', 2);
        string arg = p.Length > 1 ? p[1] : "";
        try
        {
            switch (p[0])
            {
                case "play": SetProperty("pause", "no"); break;
                // DVD con i menu (MacDvdNav): nuova generazione del flusso, al posto di quella che c'era.
                case "load": _navLoaded = true; Command("loadfile", arg, "replace"); break;
                case "replace":
                {
                    // Cambio di qualita' di uno stream: lo stesso player carica l'altro indirizzo dal punto in corso
                    // ("replace <secondi> <0|1 in pausa> <indirizzo>"); "replaced" quando riparte.
                    var r = arg.Split(' ', 3);
                    if (r.Length < 3) break;
                    _replacing = true;
                    Command("loadfile", r[2], "replace", "-1", $"start={r[0]},pause={(r[1] == "1" ? "yes" : "no")}");
                    break;
                }
                case "sub-palette": SetProperty("sub-lavc-o", "palette=" + arg); break;
                case "pause": _holdStart = false; SetProperty("pause", "yes"); break;
                case "seek": Command("seek", arg, "absolute+exact"); break;
                case "speed": SetProperty("speed", arg); break;
                case "volume": SetProperty("volume", arg); break;
                case "audio-offset":
                    if (double.TryParse(arg, NumberStyles.Float, CultureInfo.InvariantCulture, out double ms))
                    {
                        SetProperty("audio-delay", (ms / 1000).ToString("0.###", CultureInfo.InvariantCulture));
                        // Un cambio grande lascia in coda l'audio del punto vecchio: il film si fermava o saltava avanti.
                        // Rileggere dallo stesso punto riallinea subito le due code.
                        if (Math.Abs(ms - _audioDelayMs) > 500) Command("seek", "0", "relative+exact");
                        _audioDelayMs = ms;
                    }
                    break;
                case "subtitle":
                    string path = arg.StartsWith("Z:", StringComparison.OrdinalIgnoreCase) ? arg[2..].Replace('\\', '/') : arg;
                    Command("sub-add", path, "select");
                    ReportTracks();
                    break;
                case "subsoff": SetProperty("sid", "no"); ReportTracks(); break;
                case "select":
                    var s = arg.Split(' ');
                    if (int.TryParse(s[0], out int index))
                    {
                        if (index == SubOff) SetProperty("sid", "no");
                        else if (index >= SubBase) SetProperty("sid", (index - SubBase).ToString(CultureInfo.InvariantCulture));
                        else if (index >= AudioBase && !AudioJustFailed()) SetProperty("aid", (index - AudioBase).ToString(CultureInfo.InvariantCulture));
                    }
                    ReportTracks();
                    break;
                case "tracks": ReportTracks(); break;
                case "boost":
                    // Amplificazione oltre il 100% (SetVolumeBoostDb di Windows): volume in dB con un limitatore.
                    if (int.TryParse(arg, out int db))
                    {
                        if (db <= 0) Command("af", "remove", "@cineboost");
                        else { Command("af", "remove", "@cineboost"); Command("af", "add", "@cineboost:lavfi=[volume=" + db + "dB,alimiter=level_in=1:level_out=1:limit=0.97:attack=5:release=60:level=disabled]"); }
                    }
                    break;
                case "audio-output":
                {
                    // Nuovo dispositivo con altri formati passthrough: uscita, codec e dispositivo, poi si riapre solo l'audio.
                    string uid = arg.Trim();
                    string codecs = MacAudioDevices.Passthrough(uid);
                    SpdifCodecs = codecs; _dtsSpdif = false;
                    SetProperty("audio-spdif", codecs);
                    if (Environment.GetEnvironmentVariable("CINECORE_MPV_AO") is not { Length: > 0 })
                        SetProperty("ao", codecs.Length > 0 ? "coreaudio_exclusive,coreaudio" : "coreaudio");
                    SetProperty("audio-device", uid.Length > 0 ? "coreaudio/" + uid : "auto");
                    SetProperty("coreaudio-spatial", MacSettings.SpatialMode);
                    ApplyObjectAudio(uid);
                    Command("ao-reload");
                    _line($"info mpv: uscita audio cambiata al volo ({(codecs.Length > 0 ? "passthrough " + codecs : "PCM")})");
                    break;
                }
                case "spatial":
                    // Audio spaziale acceso o spento dalle Impostazioni: si riapre solo l'uscita audio.
                    SetProperty("coreaudio-spatial", MacSettings.SpatialMode);
                    ApplyObjectAudio(_audioUid);
                    Command("ao-reload");
                    _line("info mpv: audio spaziale " + MacSettings.SpatialMode);
                    break;
                case "audio-device":
                    // Stessi formati passthrough, altra uscita: solo il dispositivo (e i decoder a oggetti se servono).
                    SetProperty("audio-device", arg.Trim().Length > 0 ? "coreaudio/" + arg.Trim() : "auto");
                    ApplyObjectAudio(arg.Trim());
                    break;
                case "prop":
                {
                    // Una proprieta' di mpv cambiata dal vivo (es. Immagine / HDR): "prop nome valore".
                    var kv = arg.Split(' ', 2);
                    if (kv.Length == 2) SetProperty(kv[0], kv[1]);
                    break;
                }
                case "margin":
                    // PiP: il video a sinistra, a destra lo spazio dei comandi.
                    SetProperty("video-margin-ratio-right", arg);
                    break;
                case "scale":
                    // Dimensionamento a schermo intero: video-zoom e' in log2 della scala.
                    if (double.TryParse(arg, NumberStyles.Float, CultureInfo.InvariantCulture, out double scale) && scale > 0)
                        SetProperty("video-zoom", Math.Log2(scale).ToString("0.#####", CultureInfo.InvariantCulture));
                    break;
                case "stretch":
                    // Schermo intero esteso 3D: il fotogramma doppio riempie tutti gli schermi, un occhio per schermo.
                    SetProperty("keepaspect", arg == "1" ? "no" : "yes");
                    break;
                case "stereo":
                {
                    // 3D → 2D (Enable3D di Windows): un occhio solo (meta' sinistra o alta), con le proporzioni dell'occhio.
                    double w = Double("video-params/w"), h = Double("video-params/h");
                    if (arg == "none" || w < 2 || h < 2) { SetProperty("video-crop", ""); SetProperty("video-aspect-override", "-1"); break; }
                    // Formato del fotogramma senza la forzatura precedente (video-aspect-override vale sul fotogramma intero).
                    SetProperty("video-aspect-override", "-1");
                    double par = Double("video-params/par") is > 0 and var pixel ? pixel : 1;
                    double frame = w * par / h;
                    if (arg.StartsWith("both", StringComparison.Ordinal))
                    {
                        // Tutti e due gli occhi per una TV 3D: il fotogramma intero con le proporzioni di un occhio.
                        SetProperty("video-crop", "");
                        double one = arg == "both-sbs" ? (frame >= 2.6 ? frame / 2 : frame) : (frame <= 1.2 ? frame * 2 : frame);
                        SetProperty("video-aspect-override", one.ToString("0.#####", CultureInfo.InvariantCulture));
                        break;
                    }
                    bool sbs = arg == "sbs";
                    int cw = sbs ? (int)(w / 2) & ~1 : (int)w, ch = sbs ? (int)h : (int)(h / 2) & ~1;
                    SetProperty("video-crop", cw + "x" + ch + "+0+0");
                    double eye = sbs ? (frame >= 2.6 ? frame / 2 : frame) : (frame <= 1.2 ? frame * 2 : frame);
                    // L'override riguarda il fotogramma intero: perche' l'occhio ritagliato abbia il formato "eye".
                    SetProperty("video-aspect-override", (eye * (w / cw) / (h / ch)).ToString("0.#####", CultureInfo.InvariantCulture));
                    break;
                }
                case "crop":
                {
                    // Ritaglio (SetCropAspect di Windows): il centro del fotogramma nel formato scelto, 0 = nessuno.
                    double aspect = double.TryParse(arg, NumberStyles.Float, CultureInfo.InvariantCulture, out double a) ? a : 0;
                    double w = Double("video-params/w"), h = Double("video-params/h");
                    if (aspect <= 0 || w < 2 || h < 2) { SetProperty("video-crop", ""); break; }
                    double frame = Double("video-params/aspect") is > 0 and var shown ? shown : w / h;
                    double keepW = aspect > frame ? 1 : aspect / frame, keepH = aspect > frame ? frame / aspect : 1;
                    // Misure e posizione pari: con valori dispari i piani di colore (4:2:0) si spostano.
                    int cw = Math.Max(2, (int)Math.Round(w * keepW) & ~1), ch = Math.Max(2, (int)Math.Round(h * keepH) & ~1);
                    SetProperty("video-crop", cw + "x" + ch + "+" + ((int)((w - cw) / 2) & ~1) + "+" + ((int)((h - ch) / 2) & ~1));
                    break;
                }
                case "shot": Command("screenshot-to-file", arg, "window"); break; // solo per le prove
                case "key":
                    // Le statistiche del renderer (Ctrl+J su madVR): quelle di mpv.
                    if (arg.Equals("ctrl+j", StringComparison.OrdinalIgnoreCase)) Command("script-binding", "stats/display-stats-toggle");
                    break;
            }
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposing) return;
        _disposing = true;
        _stopping = true;
        _follow?.Stop();
        _poll?.Dispose(); _poll = null;
        // La distruzione aspetta la fine del vo, che usa la vista e il thread principale: la si fa sul thread di mpv,
        // e la finestra video si chiude solo dopo, di nuovo sul thread principale. Fino ad allora resta nascosta.
        DestroyVideoWindow();
        if (_worker == null) { _stopped.TrySetResult(); return; }
        try
        {
            _work.Add(() =>
            {
                IntPtr ctx = _ctx;
                _ctx = IntPtr.Zero;
                if (ctx != IntPtr.Zero)
                {
                    try { mpv_wakeup(ctx); } catch { }
                    try { _events?.Join(1500); } catch { }
                    try { mpv_terminate_destroy(ctx); } catch { }
                }
                if (_holding) { _holding = false; OneAtATime.Release(); }
                _stopped.TrySetResult();
            });
        }
        catch (InvalidOperationException) { }
        _work.CompleteAdding();
    }
}
