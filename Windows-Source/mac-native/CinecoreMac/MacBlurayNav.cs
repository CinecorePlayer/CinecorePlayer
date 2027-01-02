using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace CinecoreMac;

/// <summary>
/// Blu-ray con i menu HDMV (quelli con i pulsanti nel flusso IG), con la navigazione di libbluray: il disco si "suona"
/// come un lettore da tavolo (avvio, avvertenze, menu, film) e ne esce un flusso MPEG-TS che il server locale
/// (MacDiscStream) passa a MPV. Come MacDvdNav:
/// - i tempi si riscrivono perche' crescano sempre dentro una "generazione" (una playlist suonata);
/// - i pulsanti li disegna l'app (DvdMenuView) dal piano IG che libbluray compone; il flusso IG si toglie dal TS;
/// - ogni salto voluto (pulsante, menu, ricerca, capitolo) apre una nuova generazione e MPV la ricarica subito;
/// - con madVR / MPC-VR i menu restano su MPV e il film passa al motore scelto (TitleSet = playlist del film).
/// I menu BD-J (Java) non ci sono: quei dischi si aprono dritti sul film (MacDisc). AACS e BD+ con le stesse librerie
/// di MPV (MacDisc.PrepareProtection). Provato sul disco di prova di CinecoreBluRayTest (scripts/make_menu_disc.py).
/// </summary>
internal sealed unsafe class MacBlurayNav : IDiscNav, IDisposable
{
    // ---------------------------------------------------------------- libbluray
    [StructLayout(LayoutKind.Sequential)] private struct BdEvent { public uint Event, Param; }
    [StructLayout(LayoutKind.Sequential)] private struct BdOverlay { public long Pts; public byte Plane, Cmd, PaletteUpdate; public ushort X, Y, W, H; public byte* Palette; public ushort* Img; }
    [StructLayout(LayoutKind.Sequential)]
    private struct DiscInfo
    {
        public byte BlurayDetected; public IntPtr DiscName, UdfVolumeId; public fixed byte DiscId[20];
        public byte NoMenuSupport, FirstPlaySupported, TopMenuSupported; public uint NumTitles; public IntPtr Titles, FirstPlay, TopMenu;
        public uint NumHdmvTitles, NumBdjTitles, NumUnsupportedTitles;
        public byte BdjDetected, BdjSupported, LibjvmDetected, BdjHandled; public fixed byte BdjOrgId[9]; public fixed byte BdjDiscId[33];
        public byte VideoFormat, FrameRate, Content3D, InitialOutputMode; public fixed byte ProviderData[32];
        public byte AacsDetected, LibaacsDetected, AacsHandled; public int AacsErrorCode, AacsMkbv;
        public byte BdplusDetected, LibbdplusDetected, BdplusHandled;
    }
    [StructLayout(LayoutKind.Sequential)] private struct BdTitle { public IntPtr Name; public byte Interactive, Accessible, Hidden, Bdj; public uint IdRef; }
    [StructLayout(LayoutKind.Sequential)]
    private struct TitleInfo { public uint Idx, Playlist; public ulong Duration; public uint ClipCount; public byte AngleCount; public uint ChapterCount, MarkCount; public IntPtr Clips, Chapters, Marks; }
    [StructLayout(LayoutKind.Sequential)] private struct ChapterInfo
    {
        public uint Idx; public ulong Start, Duration, Offset; public uint ClipRef;
#if !CINECORE_WINDOWS
        public IntPtr Name;
#endif
    }

    // BLURAY_CLIP_INFO e BLURAY_STREAM_INFO cambiano fra le versioni: la libbluray 1.2.0 dei LAV Filters ha un campo in
    // piu' in testa alla clip (conteggi e puntatori spostati), voci dei flussi di 12 byte e capitoli senza nome.
#if CINECORE_WINDOWS
    private const int ClipAudioCount = 13, ClipPgCount = 14, ClipIgCount = 15, ClipAudioStreams = 32, ClipPgStreams = 40, StreamSize = 12;
#else
    private const int ClipAudioCount = 9, ClipPgCount = 10, ClipIgCount = 11, ClipAudioStreams = 24, ClipPgStreams = 32, StreamSize = 16;
#endif
    private const int ClipSize = 104;

    private static IntPtr _lib;
    private static delegate* unmanaged[Cdecl]<byte*, byte*, IntPtr> _open;
    private static delegate* unmanaged[Cdecl]<IntPtr, void> _close;
    private static delegate* unmanaged[Cdecl]<IntPtr, DiscInfo*> _discInfo;
    private static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, delegate* unmanaged[Cdecl]<IntPtr, BdOverlay*, void>, void> _registerOverlay;
    private static delegate* unmanaged[Cdecl]<IntPtr, uint, uint, int> _setting;
    private static delegate* unmanaged[Cdecl]<IntPtr, uint, byte*, int> _settingStr;
    private static delegate* unmanaged[Cdecl]<IntPtr, int> _play, _skipStill;
    private static delegate* unmanaged[Cdecl]<IntPtr, byte*, int, BdEvent*, int> _readExt;
    private static delegate* unmanaged[Cdecl]<IntPtr, BdEvent*, int> _getEvent;
    private static delegate* unmanaged[Cdecl]<IntPtr, long, uint, int> _userInput;
    private static delegate* unmanaged[Cdecl]<IntPtr, long, ushort, ushort, int> _mouseSelect;
    private static delegate* unmanaged[Cdecl]<IntPtr, long, int> _menuCall;
    private static delegate* unmanaged[Cdecl]<IntPtr, long, void> _setScr;
    private static delegate* unmanaged[Cdecl]<IntPtr, ulong> _tellTime;
    private static delegate* unmanaged[Cdecl]<IntPtr, ulong, long> _seekTime;
    private static delegate* unmanaged[Cdecl]<IntPtr, uint, long> _seekChapter;
    private static delegate* unmanaged[Cdecl]<IntPtr, uint, uint, TitleInfo*> _playlistInfo;
    private static delegate* unmanaged[Cdecl]<TitleInfo*, void> _freeTitleInfo;
    private static readonly object LoadLock = new();

    private const uint EvError = 1, EvEncrypted = 3, EvTitle = 5, EvPlaylist = 6, EvPlayItem = 7, EvChapter = 8, EvEndOfTitle = 10,
        EvAudioStream = 11, EvDiscontinuity = 23, EvSeek = 24, EvStill = 25, EvStillTime = 26, EvIdle = 28, EvPopup = 29, EvMenu = 30;
    private const uint VkPopup = 11, VkUp = 12, VkDown = 13, VkLeft = 14, VkRight = 15, VkEnter = 16, VkMouseActivate = 17;
    private const uint SettingAudioLang = 16, SettingPgLang = 17, SettingMenuLang = 18, SettingCountry = 19, SettingRegion = 20;
    private const byte PlaneIg = 1;
    private const byte OvInit = 0, OvClose = 1, OvClear = 2, OvDraw = 3, OvWipe = 4, OvHide = 5, OvFlush = 6;

    private static string? LibraryPath()
    {
#if CINECORE_WINDOWS
        // La libbluray dei LAV Filters, gia' usata da madVR / MPC-VR: le chiavi (libaacs, MakeMKV) le cerca come loro.
        foreach (var folder in new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles })
        {
            string dll = Path.Combine(Environment.GetFolderPath(folder), "LAV Filters", "x64", "libbluray.dll");
            if (File.Exists(dll)) return dll;
        }
        return null;
#else
        foreach (string p in new[] {
            Path.Combine(AppContext.BaseDirectory, "..", "Frameworks", "libbluray.4.dylib"),
            "/opt/homebrew/opt/libbluray/lib/libbluray.4.dylib", "/usr/local/opt/libbluray/lib/libbluray.4.dylib" })
            if (File.Exists(p)) return Path.GetFullPath(p);
        return null;
#endif
    }

    public static bool Available => LibraryPath() != null;

    /// <summary>Menu dei Blu-ray (Impostazioni › Riproduzione): spenti, il disco parte dritto sul film come prima.</summary>
    public static bool Enabled { get => MacSettings.Get("blurayMenus", true); set => MacSettings.Set("blurayMenus", value); }

    private static bool Load()
    {
        lock (LoadLock)
        {
            if (_lib != IntPtr.Zero) return true;
            if (LibraryPath() is not { } path) return false;
            IntPtr lib = NativeLibrary.Load(path);
            IntPtr F(string name) => NativeLibrary.GetExport(lib, name);
            _open = (delegate* unmanaged[Cdecl]<byte*, byte*, IntPtr>)F("bd_open");
            _close = (delegate* unmanaged[Cdecl]<IntPtr, void>)F("bd_close");
            _discInfo = (delegate* unmanaged[Cdecl]<IntPtr, DiscInfo*>)F("bd_get_disc_info");
            _registerOverlay = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, delegate* unmanaged[Cdecl]<IntPtr, BdOverlay*, void>, void>)F("bd_register_overlay_proc");
            _setting = (delegate* unmanaged[Cdecl]<IntPtr, uint, uint, int>)F("bd_set_player_setting");
            _settingStr = (delegate* unmanaged[Cdecl]<IntPtr, uint, byte*, int>)F("bd_set_player_setting_str");
            _play = (delegate* unmanaged[Cdecl]<IntPtr, int>)F("bd_play");
            _skipStill = (delegate* unmanaged[Cdecl]<IntPtr, int>)F("bd_read_skip_still");
            _readExt = (delegate* unmanaged[Cdecl]<IntPtr, byte*, int, BdEvent*, int>)F("bd_read_ext");
            _getEvent = (delegate* unmanaged[Cdecl]<IntPtr, BdEvent*, int>)F("bd_get_event");
            _userInput = (delegate* unmanaged[Cdecl]<IntPtr, long, uint, int>)F("bd_user_input");
            _mouseSelect = (delegate* unmanaged[Cdecl]<IntPtr, long, ushort, ushort, int>)F("bd_mouse_select");
            _menuCall = (delegate* unmanaged[Cdecl]<IntPtr, long, int>)F("bd_menu_call");
            _setScr = (delegate* unmanaged[Cdecl]<IntPtr, long, void>)F("bd_set_scr");
            _tellTime = (delegate* unmanaged[Cdecl]<IntPtr, ulong>)F("bd_tell_time");
            _seekTime = (delegate* unmanaged[Cdecl]<IntPtr, ulong, long>)F("bd_seek_time");
            _seekChapter = (delegate* unmanaged[Cdecl]<IntPtr, uint, long>)F("bd_seek_chapter");
            _playlistInfo = (delegate* unmanaged[Cdecl]<IntPtr, uint, uint, TitleInfo*>)F("bd_get_playlist_info");
            _freeTitleInfo = (delegate* unmanaged[Cdecl]<TitleInfo*, void>)F("bd_free_title_info");
            _lib = lib;
            return true;
        }
    }

    // ---------------------------------------------------------------- sessioni
    private static readonly Dictionary<string, MacBlurayNav> Sessions = new(StringComparer.Ordinal);

    /// <summary>
    /// La sessione del disco, o null se il disco non ha menu HDMV (solo BD-J, nessun menu) o non si decifra: allora si
    /// apre dritto sul film come prima.
    /// </summary>
    public static MacBlurayNav? For(string root)
    {
        lock (Sessions)
        {
            foreach (var s in Sessions.Values) if (s.Root == root && !s._disposed) return s;
            if (!Load()) return null;
            for (int attempt = 0; attempt < 2; attempt++)
            {
#if !CINECORE_WINDOWS
                if (Directory.Exists(Path.Combine(root, "AACS"))) MacDisc.PrepareProtection(root);
#endif
                IntPtr bd;
                byte[] p = System.Text.Encoding.UTF8.GetBytes(root + "\0");
                fixed (byte* pp = p) bd = _open(pp, null);
                if (bd == IntPtr.Zero) { Console.Error.WriteLine("[bd-menu] libbluray non apre " + root); return null; }
                DiscInfo* info = _discInfo(bd);
                if (info->AacsDetected != 0 && info->AacsHandled == 0 || info->BdplusDetected != 0 && info->BdplusHandled == 0)
                {
                    _close(bd);
#if !CINECORE_WINDOWS
                    // MakeMKV non l'ha aperto: un secondo tentativo con libaacs e il KEYDB.cfg (come MPV).
                    if (attempt == 0 && MacDisc.FallBackFromMakeMkv(root)) continue;
#endif
                    Console.Error.WriteLine("[bd-menu] disco protetto non decifrato: si apre senza menu");
                    return null;
                }
                string? why = Unsupported(info) ?? (HasInteractiveMenu(bd, root) ? null : "nessun pulsante sul disco (menu IG)");
                if (why != null) { _close(bd); Console.Error.WriteLine("[bd-menu] " + why + ": si apre dritto sul film"); return null; }
                var session = new MacBlurayNav(root, bd);
                Sessions[session._token] = session;
                Console.Error.WriteLine($"[bd-menu] navigatore aperto ({info->NumHdmvTitles} titoli HDMV{(info->AacsDetected != 0 ? ", AACS" : "")})");
                return session;
            }
            return null;
        }
    }

    private static string? Unsupported(DiscInfo* info)
    {
        if (info->BlurayDetected == 0) return "non e' un Blu-ray";
        if (info->NoMenuSupport != 0) return "il disco non si puo' suonare con i menu";
        if (info->FirstPlaySupported == 0 && info->TopMenuSupported == 0) return "nessun menu sul disco";
        // Avvio o menu principale in BD-J (Java): libbluray qui non ha la macchina Java.
        if (info->FirstPlay != IntPtr.Zero && ((BdTitle*)info->FirstPlay)->Bdj != 0) return "menu BD-J (Java) non supportati";
        if (info->TopMenu != IntPtr.Zero && ((BdTitle*)info->TopMenu)->Bdj != 0) return "menu BD-J (Java) non supportati";
        if (info->NumHdmvTitles == 0) return "nessun titolo HDMV";
        return null;
    }

    /// <summary>
    /// Almeno una playlist con un flusso IG (i pulsanti): i dischi senza (fatti con tsMuxeR, rip) hanno solo un
    /// "menu" che fa partire il film, e la lettura diretta e' piu' solida del navigatore.
    /// </summary>
    private static bool HasInteractiveMenu(IntPtr bd, string root)
    {
        string dir = Path.Combine(root, "BDMV", "PLAYLIST");
        if (!Directory.Exists(dir)) return false;
        foreach (string file in Directory.EnumerateFiles(dir, "*.mpls"))
        {
            if (!uint.TryParse(Path.GetFileNameWithoutExtension(file), out uint n)) continue;
            TitleInfo* ti = _playlistInfo(bd, n, 0);
            if (ti == null) continue;
            bool ig = false;
            for (int i = 0; i < ti->ClipCount && !ig; i++) ig = ((byte*)ti->Clips)[i * ClipSize + ClipIgCount] > 0;
            _freeTitleInfo(ti);
            if (ig) return true;
        }
        return false;
    }

    public static MacBlurayNav? ByToken(string token) { lock (Sessions) return Sessions.TryGetValue(token, out var s) ? s : null; }

    public static void CloseAll(string? root = null)
    {
        List<MacBlurayNav> closing = new();
        lock (Sessions)
            foreach (var key in new List<string>(Sessions.Keys))
                if (root == null || Sessions[key].Root == root) { closing.Add(Sessions[key]); Sessions.Remove(key); }
        foreach (var s in closing) s.Dispose();
    }

    // ---------------------------------------------------------------- stato
    public string Root { get; }
    public bool IsBluray => true;
    private readonly string _token = Guid.NewGuid().ToString("N");
    private IntPtr _bd;
    private GCHandle _self;
    private readonly object _navLock = new();
    private readonly Thread _producer;
    private volatile bool _disposed;
    private readonly AutoResetEvent _wake = new(false);

    public event Action<string>? Restart;
    public event Action? Changed;

    private sealed class Generation { public int Id; public long Written, ReadMax; public bool Done, Abandoned; }
    private const int RingSize = 188 * 180 * 1024, Ahead = 188 * 64 * 1024;   // ~33 MB, ~12 MB avanti
    private readonly byte[] _ring = new byte[RingSize];
    private readonly object _dataLock = new();
    private Generation _gen = new() { Id = 1 };

    private const long StartPts = 90000, Wrap = 1L << 33, Frame = 3754;
    private long _offset, _lastMaxMapped = -1;
    private bool _resync = true;
    private double _resyncTitleTime;
    private readonly List<byte[]> _held = new();
    private readonly List<(double Mapped, double Title)> _segments = new();

    public bool InMenu { get; private set; } = true;
    private bool _menuActive, _popup;
    public int Title { get; private set; }
    /// <summary>Capitolo al punto mostrato dal motore (libbluray segnala solo i segni attraversati in lettura).</summary>
    public int Chapter
    {
        get
        {
            var chapters = _chapters;
            if (InMenu || chapters.Count == 0) return 0;
            double t = TitleTime(_enginePosition);
            int n = 1;
            for (int i = 1; i < chapters.Count; i++) if (chapters[i] <= t + 0.5) n = i + 1;
            return n;
        }
    }
    public double Duration { get; private set; }
    public int Playlist { get; private set; } = -1;
    public bool Wide => true;
    public int FrameWidth { get; private set; } = 1920;
    public int FrameHeight { get; private set; } = 1080;
    public int Buttons { get; private set; }
    public int SelectedButton => Buttons > 0 ? 1 : 0;
    public bool InFeature => !_menuActive && !_popup && Duration >= 300;
    public int TitleSet => Playlist;
    public double GenerationStartTitle { get; private set; }
    public double CurrentTitleTime { get { lock (_navLock) return _bd == IntPtr.Zero ? 0 : _tellTime(_bd) / 90000.0; } }
    public int ClutVersion => 0;
    public string SubtitlePalette() => "";
    private List<double> _chapters = new();

    public string Url => $"http://127.0.0.1:{MacDiscStream.Port}/bdnav/{_token}/{_gen.Id}.ts";

    private MacBlurayNav(string root, IntPtr bd)
    {
        Root = root; _bd = bd;
        // Lingue del lettore: audio e sottotitoli come le Impostazioni, menu nella lingua dell'app; zona B (Europa).
        string Iso3(string code) => code switch { "it" => "ita", "en" => "eng", "es" => "spa", "fr" => "fra", "de" => "deu", "ja" => "jpn", _ => "eng" };
        string audio = AudioTrackPreference.AudioSetting is { Length: > 0 } a && a != AudioTrackPreference.OriginalTrack ? a : L10n.Language;
        string subs = AudioTrackPreference.SubtitleSetting is { Length: > 0 } s ? s : L10n.Language;
        void Str(uint key, string value) { byte[] b = System.Text.Encoding.ASCII.GetBytes(value + "\0"); fixed (byte* bp = b) _settingStr(bd, key, bp); }
        Str(SettingAudioLang, Iso3(audio)); Str(SettingPgLang, Iso3(subs)); Str(SettingMenuLang, Iso3(L10n.Language)); Str(SettingCountry, "it");
        _setting(bd, SettingRegion, 2);
        _self = GCHandle.Alloc(this);
        _registerOverlay(bd, GCHandle.ToIntPtr(_self), &OnOverlay);
        MacDiscStream.EnsureStarted();
        if (_play(bd) == 0) Console.Error.WriteLine("[bd-menu] bd_play non riuscito");
        _producer = new Thread(Produce) { IsBackground = true, Name = "bd navigatore" };
        _producer.Start();
    }

    // ---------------------------------------------------------------- produzione del flusso
    private DateTime _lastInput = DateTime.MinValue, _stillUntil = DateTime.MaxValue, _lastKeepAlive;
    private bool _still, _stillFlushed;
    private int _quiet;

    private void Produce()
    {
        var buf = new byte[6144 * 16];
        var events = new List<BdEvent>();
        while (!_disposed)
        {
            int n;
            Generation gen;
            bool changed = false;
            events.Clear();
            byte[]? data = null;
            lock (_navLock)
            {
                if (_bd == IntPtr.Zero) return;
                if (_still && DateTime.UtcNow >= _stillUntil) { _still = false; _stillUntil = DateTime.MaxValue; _skipStill(_bd); }
                BdEvent ev;
                fixed (byte* b = buf) n = _readExt(_bd, b, buf.Length, &ev);
                while (ev.Event != 0) { events.Add(ev); if (_getEvent(_bd, &ev) == 0) break; }
                gen = _gen;
                if (n > 0) { _still = false; _stillFlushed = false; _quiet = 0; data = Process(buf, n); }
            }
            // Fuori dal lucchetto: con l'anello pieno si aspetta il motore, e intanto i tasti del menu rispondono.
            if (data is { Length: > 0 }) Append(gen, data);
            if (events.Count > 0)
                lock (_navLock)
                {
                    if (_bd == IntPtr.Zero) return;
                    foreach (var e in events) changed |= Handle(e, ref gen);
                }
            if (changed) Changed?.Invoke();
            if (n < 0)
            {
                Console.Error.WriteLine("[bd-menu] errore di lettura: fine del disco");
                lock (_dataLock) { gen.Done = true; Monitor.PulseAll(_dataLock); }
                _wake.WaitOne(1000);
                continue;
            }
            if (n == 0)
            {
                // Fermo immagine, attesa del disco o fine: il flusso resta vivo, il motore mostra l'ultimo fotogramma.
                if (_still && !_stillFlushed) { _stillFlushed = true; Append(gen, EndOfSequence()); }
                if (DateTime.UtcNow - _lastKeepAlive > TimeSpan.FromSeconds(1) && gen.Written > 0) { _lastKeepAlive = DateTime.UtcNow; Append(gen, NullPacket()); }
                if (events.Count == 0 && !_still && ++_quiet > 300)
                {
                    // Nessun dato e nessun evento per ~10 s: il disco si e' fermato.
                    lock (_dataLock) { gen.Done = true; Monitor.PulseAll(_dataLock); }
                    _quiet = 0;
                }
                _wake.WaitOne(30);
            }
        }
    }

    private bool Handle(BdEvent e, ref Generation gen)
    {
        switch (e.Event)
        {
            case EvTitle:
                Title = e.Param == 0xFFFF ? 0 : (int)e.Param;
                return true;
            case EvPlaylist:
            {
                Playlist = (int)e.Param;
                ReadPlaylist();
                // Un pulsante o un menu appena scelti: il motore lascia subito quello che aveva. Altrimenti (fine
                // naturale di una playlist) finisce quello che ha e passa al nuovo indirizzo.
                bool jump = DateTime.UtcNow - _lastInput < TimeSpan.FromSeconds(4);
                if (jump) _lastInput = DateTime.MinValue;
                NextGeneration(restart: jump, done: !jump);
                gen = _gen;
                return true;
            }
            case EvPlayItem: case EvDiscontinuity:
                MarkResync();
                return false;
            case EvSeek:
                if (DateTime.UtcNow - _lastInput < TimeSpan.FromSeconds(4)) { _lastInput = DateTime.MinValue; NextGeneration(restart: true, done: false); gen = _gen; }
                else MarkResync();
                return false;
            case EvChapter: return true;
            case EvMenu: _menuActive = e.Param == 1; UpdateMenuState(); return true;
            case EvPopup: _popup = e.Param == 1; UpdateMenuState(); return true;
            case EvStill: if (e.Param == 1) { _still = true; _stillUntil = DateTime.MaxValue; } else _still = false; return false;
            case EvStillTime:
                if (!_still) { _still = true; _stillUntil = e.Param == 0 ? DateTime.MaxValue : DateTime.UtcNow.AddSeconds(e.Param); }
                return false;
            case EvError: case EvEncrypted:
                Console.Error.WriteLine($"[bd-menu] {(e.Event == EvEncrypted ? "disco protetto non decifrato" : "errore del disco")} ({e.Param})");
                lock (_dataLock) { _gen.Done = true; Monitor.PulseAll(_dataLock); }
                return true;
            case EvAudioStream: AudioStream = (int)e.Param; return false;
            case EvEndOfTitle: case EvIdle: default: return false;
        }
    }

    public int AudioStream { get; private set; }

    private void UpdateMenuState() => InMenu = _menuActive;

    private void ReadPlaylist()
    {
        TitleInfo* ti = _playlistInfo(_bd, (uint)Playlist, 0);
        var list = new List<double>();
        if (ti != null)
        {
            Duration = ti->Duration / 90000.0;
            _languages = Languages(ti);
            Console.Error.WriteLine($"[bd-menu] playlist {Playlist}: {Duration:0} s, {ti->ChapterCount} capitoli, lingue {string.Join(' ', _languages.Select(l => $"{l.Key:X}={l.Value}"))}");
            for (int i = 0; i < ti->ChapterCount; i++) list.Add(((ChapterInfo*)ti->Chapters)[i].Start / 90000.0);
            _freeTitleInfo(ti);
        }
        else Duration = 0;
        _chapters = list;
    }

    private void MarkResync()
    {
        _resync = true;
        _resyncTitleTime = _tellTime(_bd) / 90000.0;
    }

    // ---------------------------------------------------------------- pacchetti
    private const int VideoPid = 0x1011, PmtPid = 0x0100;

    /// <summary>Unita' da 6144 byte (32 pacchetti da 192): tolti 4 byte di tempo d'arrivo, IG e riscritti i tempi.</summary>
    private byte[] Process(byte[] buf, int n)
    {
        var output = new MemoryStream(n);
        for (int i = 0; i + 192 <= n; i += 192)
        {
            int p = i + 4;
            if (buf[p] != 0x47) continue;
            int pid = (buf[p + 1] & 0x1F) << 8 | buf[p + 2];
            if (pid is >= 0x1400 and <= 0x141F or 0x1FFF) continue;   // menu IG (li disegna l'app) e riempitivo
            var packet = new byte[188];
            Buffer.BlockCopy(buf, p, packet, 0, 188);
            if (pid == PmtPid)
            {
                foreach (var pmt in PmtPackets(packet)) { if (_resync) _held.Add(pmt); else output.Write(pmt); }
                continue;
            }
            if (_resync)
            {
                // Dopo un salto i pacchetti si tengono finche' arriva il primo video con il suo tempo.
                _held.Add(packet);
                if ((pid == VideoPid && PesPts(packet) >= 0) || _held.Count > 4000)
                {
                    FinishResync();
                    foreach (var h in _held) output.Write(h);
                    _held.Clear();
                }
                continue;
            }
            Rewrite(packet);
            output.Write(packet);
        }
        return output.ToArray();
    }

    /// <summary>Tempi del nuovo tratto: il primo PTS dopo il salto continua da dove era arrivato il flusso.</summary>
    private void FinishResync()
    {
        long first = long.MaxValue;
        foreach (var h in _held) { long pts = PesPts(h); if (pts >= 0 && pts < first) first = pts; }
        if (first == long.MaxValue) first = 0;
        long next = _lastMaxMapped < 0 ? StartPts : _lastMaxMapped + Frame;
        _offset = Mod(next - first);
        _resync = false;
        lock (_segments)
        {
            if (_segments.Count == 0) GenerationStartTitle = _resyncTitleTime;
            _segments.Add(((next - StartPts) / 90000.0, _resyncTitleTime));
        }
        // I pacchetti tenuti da parte si riscrivono con il nuovo scostamento; Process li aggiunge subito dopo.
        foreach (var h in _held) Rewrite(h);
    }

    private static long PesPts(byte[] t)
    {
        if ((t[1] & 0x40) == 0) return -1;
        int at = 4;
        if ((t[3] & 0x20) != 0) at += 1 + t[4];
        if ((t[3] & 0x10) == 0 || at + 14 > 188) return -1;
        if (t[at] != 0 || t[at + 1] != 0 || t[at + 2] != 1) return -1;
        int id = t[at + 3];
        if (id is 0xBE or 0xBF || (t[at + 6] & 0xC0) != 0x80 || (t[at + 7] & 0x80) == 0) return -1;
        return ReadTs(t, at + 9);
    }

    private void Rewrite(byte[] t)
    {
        int at = 4;
        if ((t[3] & 0x20) != 0)
        {
            int alen = t[4];
            if (alen >= 7 && (t[5] & 0x10) != 0)
            {
                long b = ((long)t[6] << 25) | ((long)t[7] << 17) | ((long)t[8] << 9) | ((long)t[9] << 1) | ((long)t[10] >> 7);
                long nb = Mod(b + _offset);
                t[6] = (byte)(nb >> 25); t[7] = (byte)(nb >> 17); t[8] = (byte)(nb >> 9); t[9] = (byte)(nb >> 1);
                t[10] = (byte)(((nb & 1) << 7) | (t[10] & 0x7F));
            }
            at += 1 + alen;
        }
        if ((t[1] & 0x40) == 0 || (t[3] & 0x10) == 0 || at + 14 > 188) return;
        if (t[at] != 0 || t[at + 1] != 0 || t[at + 2] != 1) return;
        int id = t[at + 3];
        if (id is 0xBE or 0xBF || (t[at + 6] & 0xC0) != 0x80) return;
        int flags = t[at + 7] >> 6;
        if ((flags & 2) != 0)
        {
            long pts = Mod(ReadTs(t, at + 9) + _offset);
            WriteTs(t, at + 9, pts);
            if (pts > _lastMaxMapped && pts - Math.Max(_lastMaxMapped, 0) < 90000L * 60) _lastMaxMapped = pts;
            else if (_lastMaxMapped < 0) _lastMaxMapped = pts;
        }
        if (flags == 3 && at + 19 <= 188) WriteTs(t, at + 14, Mod(ReadTs(t, at + 14) + _offset));
    }

    /// <summary>
    /// Il PMT senza i flussi IG (0x91: MPV non aspetta dati che non arriveranno) e con le lingue di audio e sottotitoli
    /// prese dalla playlist (descrittore ISO 639): il flusso letto da libbluray non le porta, e senza le lingue la
    /// scelta delle Impostazioni (audio e sottotitoli all'apertura) non si potrebbe fare.
    /// </summary>
    private List<byte>? _pmtSection;
    private int _pmtNeeded;
    private byte _pmtCounter;

    /// <summary>Pacchetti del PMT: la sezione si ricompone (sui dischi con tante tracce occupa piu' pacchetti) e si riscrive.</summary>
    private List<byte[]> PmtPackets(byte[] t)
    {
        var none = new List<byte[]>();
        int at = 4;
        if ((t[3] & 0x20) != 0) at += 1 + t[4];
        if ((t[3] & 0x10) == 0 || at >= 188) return none;
        if ((t[1] & 0x40) != 0)
        {
            at += 1 + t[at];                              // pointer field
            if (at + 3 > 188 || t[at] != 0x02) { _pmtSection = null; return none; }
            _pmtSection = new List<byte>();
            _pmtNeeded = 3 + ((t[at + 1] & 0x0F) << 8 | t[at + 2]);
        }
        if (_pmtSection == null) return none;
        _pmtSection.AddRange(new ArraySegment<byte>(t, at, Math.Min(188 - at, _pmtNeeded - _pmtSection.Count)));
        if (_pmtSection.Count < _pmtNeeded) return none;
        byte[] section = RewritePmt(_pmtSection.ToArray());
        _pmtSection = null;
        var packets = new List<byte[]>();
        for (int pos = 0, first = 1; pos < section.Length; first = 0)
        {
            var o = new byte[188];
            Array.Fill(o, (byte)0xFF);
            o[0] = 0x47; o[1] = (byte)((first == 1 ? 0x40 : 0) | (PmtPid >> 8)); o[2] = PmtPid & 0xFF;
            o[3] = (byte)(0x10 | (_pmtCounter++ & 0x0F));
            int w = 4;
            if (first == 1) o[w++] = 0;
            int n = Math.Min(188 - w, section.Length - pos);
            Buffer.BlockCopy(section, pos, o, w, n);
            pos += n;
            packets.Add(o);
        }
        return packets;
    }

    /// <summary>
    /// Il PMT senza i flussi IG (0x91: MPV non aspetta dati che non arriveranno) e con le lingue di audio e sottotitoli
    /// prese dalla playlist (descrittore ISO 639): il flusso letto da libbluray non le porta, e senza le lingue la
    /// scelta delle Impostazioni (audio e sottotitoli all'apertura) non si potrebbe fare.
    /// </summary>
    private byte[] RewritePmt(byte[] t)
    {
        int end = t.Length - 4;                           // prima del CRC
        if (end < 12) return t;
        int infoLength = (t[10] & 0x0F) << 8 | t[11];
        int start = 12 + infoLength;
        var langs = _languages;
        var body = new List<byte>(t.Length + 64);
        for (int pos = start; pos + 5 <= end;)
        {
            int esInfo = (t[pos + 3] & 0x0F) << 8 | t[pos + 4];
            int entry = Math.Min(5 + esInfo, end - pos);
            if (t[pos] != 0x91)
            {
                var bytes = new List<byte>(new ArraySegment<byte>(t, pos, entry));
                bool hasLang = false;
                for (int d = pos + 5; d + 2 <= pos + entry; d += 2 + t[d + 1]) hasLang |= t[d] == 0x0A;
                if (!hasLang && langs.TryGetValue((t[pos + 1] & 0x1F) << 8 | t[pos + 2], out string? lang))
                {
                    int info = esInfo + 6;
                    bytes[3] = (byte)((bytes[3] & 0xF0) | (info >> 8)); bytes[4] = (byte)info;
                    bytes.AddRange(new byte[] { 0x0A, 4, (byte)lang[0], (byte)lang[1], (byte)lang[2], 0 });
                }
                body.AddRange(bytes);
            }
            pos += entry;
        }
        var o = new byte[start + body.Count + 4];
        Buffer.BlockCopy(t, 0, o, 0, start);
        body.CopyTo(o, start);
        int sectionLength = o.Length - 3;
        if (sectionLength > 1021) return t;
        o[1] = (byte)((o[1] & 0xF0) | (sectionLength >> 8)); o[2] = (byte)sectionLength;
        uint crc = Crc32(o, 0, o.Length - 4);
        o[^4] = (byte)(crc >> 24); o[^3] = (byte)(crc >> 16); o[^2] = (byte)(crc >> 8); o[^1] = (byte)crc;
        return o;
    }

    /// <summary>PID -> lingua (3 lettere) di audio e sottotitoli del primo spezzone della playlist.</summary>
    private Dictionary<int, string> _languages = new();

    private static Dictionary<int, string> Languages(TitleInfo* ti)
    {
        var map = new Dictionary<int, string>();
        if (ti->ClipCount == 0 || ti->Clips == IntPtr.Zero) return map;
        byte* clip = (byte*)ti->Clips;                    // prima clip
        void Add(byte count, IntPtr streams)
        {
            for (int i = 0; i < count && streams != IntPtr.Zero; i++)
            {
                byte* si = (byte*)streams + i * StreamSize;           // BLURAY_STREAM_INFO: lingua a 4, PID a 8
                string lang = new(new[] { (char)si[4], (char)si[5], (char)si[6] });
                if (lang.All(char.IsAsciiLetterLower)) map[*(ushort*)(si + 8)] = lang;
            }
        }
        Add(clip[ClipAudioCount], *(IntPtr*)(clip + ClipAudioStreams));
        Add(clip[ClipPgCount], *(IntPtr*)(clip + ClipPgStreams));
        return map;
    }

    private static uint Crc32(byte[] data, int offset, int length)
    {
        uint crc = 0xFFFFFFFF;
        for (int i = offset; i < offset + length; i++)
        {
            crc ^= (uint)data[i] << 24;
            for (int b = 0; b < 8; b++) crc = (crc & 0x80000000) != 0 ? (crc << 1) ^ 0x04C11DB7 : crc << 1;
        }
        return crc;
    }

    private static byte[] NullPacket()
    {
        var t = new byte[188];
        t[0] = 0x47; t[1] = 0x1F; t[2] = 0xFF; t[3] = 0x10;
        for (int i = 4; i < 188; i++) t[i] = 0xFF;
        return t;
    }

    private byte _eosCounter;
    /// <summary>Fine sequenza H.264 nel video: il decodificatore mostra subito l'ultimo fotogramma del fermo immagine.</summary>
    private byte[] EndOfSequence()
    {
        var t = new byte[188];
        t[0] = 0x47; t[1] = 0x40 | (VideoPid >> 8); t[2] = VideoPid & 0xFF;
        byte[] pes = { 0, 0, 1, 0xE0, 0, 0, 0x80, 0, 0, 0, 0, 0, 1, 0x0A };
        int stuffing = 184 - pes.Length;
        t[3] = (byte)(0x30 | (_eosCounter++ & 0x0F));
        t[4] = (byte)(stuffing - 1);
        if (stuffing > 1) { t[5] = 0; for (int i = 6; i < 4 + stuffing; i++) t[i] = 0xFF; }
        Buffer.BlockCopy(pes, 0, t, 4 + stuffing, pes.Length);
        return t;
    }

    private static long Mod(long v) => ((v % Wrap) + Wrap) % Wrap;

    private static long ReadTs(byte[] b, int i) =>
        ((long)((b[i] >> 1) & 7) << 30) | ((long)b[i + 1] << 22) | ((long)(b[i + 2] >> 1) << 15) | ((long)b[i + 3] << 7) | (long)(b[i + 4] >> 1);

    private static void WriteTs(byte[] b, int i, long v)
    {
        b[i] = (byte)((b[i] & 0xF0) | ((v >> 29) & 0x0E) | 1);
        b[i + 1] = (byte)(v >> 22);
        b[i + 2] = (byte)(((v >> 14) & 0xFE) | 1);
        b[i + 3] = (byte)(v >> 7);
        b[i + 4] = (byte)(((v << 1) & 0xFE) | 1);
    }

    // ---------------------------------------------------------------- anello del flusso
    private void Append(Generation gen, byte[] data)
    {
        lock (_dataLock)
        {
            while (!gen.Abandoned && !_disposed && gen.Written - gen.ReadMax > Ahead) Monitor.Wait(_dataLock, 250);
            if (gen.Abandoned || _disposed || gen != _gen) return;
            int at = (int)(gen.Written % RingSize);
            int first = Math.Min(data.Length, RingSize - at);
            Buffer.BlockCopy(data, 0, _ring, at, first);
            if (first < data.Length) Buffer.BlockCopy(data, first, _ring, 0, data.Length - first);
            gen.Written += data.Length;
            Monitor.PulseAll(_dataLock);
        }
    }

    /// <summary>Nuova generazione: restart = il motore ricarica subito; done = quella vecchia si chiude dopo averla letta.</summary>
    private void NextGeneration(bool restart, bool done = true)
    {
        string url;
        lock (_dataLock)
        {
            var old = _gen;
            if (old.Written == 0 && !restart) return;    // niente ancora letto: si continua nella stessa
            if (restart) old.Abandoned = true; else old.Done = true;
            _gen = new Generation { Id = old.Id + 1 };
            Monitor.PulseAll(_dataLock);
            url = Url;
        }
        lock (_segments) { _segments.Clear(); GenerationStartTitle = -1; }
        _lastMaxMapped = -1;
        _held.Clear();
        MarkResync();
        lock (_ovLock)
        {
            // L'ultimo disegno resta valido (il nuovo flusso riparte da zero), gli altri non servono piu'.
            var last = _snapshots.Count > 0 ? _snapshots[^1] : default;
            _snapshots.Clear();
            if (last.Overlay != null) _snapshots.Add((double.NegativeInfinity, last.Overlay));
        }
        _wake.Set();
        Console.Error.WriteLine($"[bd-menu] flusso {(restart ? "ricaricato" : "continua")}: generazione {_gen.Id} (playlist {Playlist}{(InMenu ? ", menu" : "")})");
        if (restart) Restart?.Invoke(url);
    }

    public int CurrentGeneration { get { lock (_dataLock) return _gen.Id; } }

    public void Serve(HttpListenerContext context, int genId)
    {
        var response = context.Response;
        Generation? gen;
        lock (_dataLock) gen = _gen.Id == genId ? _gen : null;
        if (gen == null) { response.StatusCode = 404; response.Close(); return; }
        response.ContentType = "video/MP2T";
        response.SendChunked = true;
        if (context.Request.HttpMethod == "HEAD") { response.Close(); return; }
        long pos = 0;
        string? range = context.Request.Headers["Range"];
        if (range != null && range.StartsWith("bytes=", StringComparison.Ordinal) && long.TryParse(range[6..].Split('-')[0], out long from)) pos = from;
        var chunk = new byte[64 * 1024];
        try
        {
            while (!_disposed)
            {
                int n;
                lock (_dataLock)
                {
                    while (pos >= gen.Written && !gen.Done && !gen.Abandoned && !_disposed) Monitor.Wait(_dataLock, 500);
                    if (pos >= gen.Written) break;
                    if (pos < gen.Written - RingSize + Ahead) pos = gen.Written - RingSize + Ahead;
                    int at = (int)(pos % RingSize);
                    n = (int)Math.Min(Math.Min(gen.Written - pos, chunk.Length), RingSize - at);
                    Buffer.BlockCopy(_ring, at, chunk, 0, n);
                    if (pos + n > gen.ReadMax) gen.ReadMax = pos + n;
                    Monitor.PulseAll(_dataLock);
                }
                response.OutputStream.Write(chunk, 0, n);
                pos += n;
            }
        }
        catch { /* il motore ha chiuso la connessione */ }
        finally { try { response.Close(); } catch { } }
    }

    // ---------------------------------------------------------------- tempi per l'app
    public double TitleTime(double enginePosition)
    {
        lock (_segments)
            for (int i = _segments.Count - 1; i >= 0; i--)
                if (_segments[i].Mapped <= enginePosition + 0.001)
                    return Math.Max(0, _segments[i].Title + (enginePosition - _segments[i].Mapped));
        return 0;
    }

    public List<double> Chapters() => new(_chapters);

    public double EnginePosition
    {
        get => _enginePosition;
        set
        {
            _enginePosition = value;
            int buttons = (_menuActive || _popup) && OverlayAt(value) != null ? 1 : 0;
            if (buttons != Buttons) { Buttons = buttons; Changed?.Invoke(); }
            lock (_navLock) if (_bd != IntPtr.Zero && !_resync) _setScr(_bd, DiscPts(value));
        }
    }
    private double _enginePosition;

    /// <summary>Tempo del disco (90 kHz) per la posizione del motore nel flusso.</summary>
    private long DiscPts(double enginePosition) => Mod(StartPts + (long)(enginePosition * 90000) - _offset);

    // ---------------------------------------------------------------- comandi
    private bool Input(uint key)
    {
        int r;
        lock (_navLock)
        {
            if (_bd == IntPtr.Zero) return false;
            _lastInput = DateTime.UtcNow;
            r = _userInput(_bd, DiscPts(_enginePosition), key);
        }
        _wake.Set();
        Changed?.Invoke();
        return r > 0;
    }

    public void Move(string direction) => Input(direction switch { "up" => VkUp, "down" => VkDown, "left" => VkLeft, _ => VkRight });
    public void Activate() => Input(VkEnter);

    public bool Hover(int x, int y)
    {
        if (Buttons == 0) return false;
        lock (_navLock) if (_bd != IntPtr.Zero) _mouseSelect(_bd, DiscPts(_enginePosition), (ushort)x, (ushort)y);
        Changed?.Invoke();
        return true;
    }

    public bool Click(int x, int y)
    {
        if (Buttons == 0) return false;
        lock (_navLock) if (_bd != IntPtr.Zero) _mouseSelect(_bd, DiscPts(_enginePosition), (ushort)x, (ushort)y);
        return Input(VkMouseActivate);
    }

    /// <summary>MenuRoot = menu principale del disco, MenuTitle = menu pop-up; gli altri menu dei DVD non ci sono.</summary>
    public bool Menu(int menu)
    {
        if (menu == MacDvdNav.MenuTitle) return Input(VkPopup);
        if (menu != MacDvdNav.MenuRoot) return false;
        int r;
        lock (_navLock)
        {
            if (_bd == IntPtr.Zero) return false;
            _lastInput = DateTime.UtcNow;
            r = _menuCall(_bd, DiscPts(_enginePosition));
            // Il menu arriva con la lettura (evento MENU), ma chi chiama decide subito il motore: niente piu' film.
            if (r > 0) { _menuActive = true; UpdateMenuState(); }
        }
        _wake.Set();
        return r > 0;
    }

    public bool GoUp() => false;

    public void Seek(double seconds)
    {
        lock (_navLock)
        {
            if (_bd == IntPtr.Zero || InMenu) return;
            if (_seekTime(_bd, (ulong)(Math.Max(0, seconds) * 90000)) < 0) return;
            NextGeneration(restart: true, done: false);
        }
        Changed?.Invoke();
    }

    public bool PlayTitleAt(int title, double seconds) => false;

    public void PlayChapter(int chapter)
    {
        lock (_navLock)
        {
            if (_bd == IntPtr.Zero || InMenu) return;
            if (_seekChapter(_bd, (uint)Math.Max(0, chapter - 1)) < 0) return;
            NextGeneration(restart: true, done: false);
        }
        Changed?.Invoke();
    }

    // ---------------------------------------------------------------- piano IG (pulsanti)
    private readonly object _ovLock = new();
    private uint[] _canvas = new uint[1920 * 1080];
    private int _cw = 1920, _ch = 1080;
    private (int X0, int Y0, int X1, int Y1) _dirty = (int.MaxValue, int.MaxValue, -1, -1);
    private readonly List<(double Time, MacDvdNav.Overlay? Overlay)> _snapshots = new();
    private readonly uint[] _palette = new uint[256];

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void OnOverlay(IntPtr handle, BdOverlay* ov)
    {
        try { if (GCHandle.FromIntPtr(handle).Target is MacBlurayNav nav) nav.Overlay(ov); }
        catch (Exception ex) { Console.Error.WriteLine("[bd-menu] disegno: " + ex.Message); }
    }

    private void Overlay(BdOverlay* ov)
    {
        if (ov == null) { Snapshot(double.NegativeInfinity, empty: true); return; }
        if (ov->Plane != PlaneIg) return;
        switch (ov->Cmd)
        {
            case OvInit:
                _cw = Math.Max(1, (int)ov->W); _ch = Math.Max(1, (int)ov->H);
                FrameWidth = _cw; FrameHeight = _ch;
                _canvas = new uint[_cw * _ch];
                _dirty = (int.MaxValue, int.MaxValue, -1, -1);
                break;
            case OvClose:
                Array.Clear(_canvas);
                _dirty = (int.MaxValue, int.MaxValue, -1, -1);
                Snapshot(double.NegativeInfinity, empty: true);
                break;
            case OvClear:
                Array.Clear(_canvas);
                _dirty = (int.MaxValue, int.MaxValue, -1, -1);
                break;
            case OvWipe:
                for (int y = ov->Y; y < Math.Min(_ch, ov->Y + ov->H); y++)
                    Array.Clear(_canvas, y * _cw + ov->X, Math.Max(0, Math.Min(ov->W, _cw - ov->X)));
                break;
            case OvDraw:
                if (ov->Img == null || ov->Palette == null) break;
                for (int i = 0; i < 256; i++) _palette[i] = Premultiplied(ov->Palette + i * 4);
                ushort* r = ov->Img;
                for (int y = 0; y < ov->H; y++)
                {
                    int x = 0;
                    while (x < ov->W)
                    {
                        int len = r[0], color = r[1];
                        r += 2;
                        if (len == 0) break;
                        int py = ov->Y + y;
                        for (int k = 0; k < len && x < ov->W; k++, x++)
                        {
                            int px = ov->X + x;
                            if (px < _cw && py < _ch) _canvas[py * _cw + px] = _palette[color];
                        }
                    }
                    // Fine riga: l'elemento (0, 0) che chiude la riga, se c'e'.
                    if (x >= ov->W && r[0] == 0 && r[1] == 0) r += 2;
                }
                _dirty = (Math.Min(_dirty.X0, ov->X), Math.Min(_dirty.Y0, ov->Y), Math.Max(_dirty.X1, ov->X + ov->W), Math.Max(_dirty.Y1, ov->Y + ov->H));
                break;
            case OvHide:
                Snapshot(double.NegativeInfinity, empty: true);
                break;
            case OvFlush:
                // Disegni nati dalla lettura: quando il motore arriva al loro tempo; da un tasto: subito.
                bool fromInput = DateTime.UtcNow - _lastInput < TimeSpan.FromSeconds(1);
                double time = fromInput || _resync || ov->Pts <= 0 ? double.NegativeInfinity : (Mod(ov->Pts + _offset) - StartPts) / 90000.0;
                Snapshot(time, empty: false);
                break;
        }
    }

    private static uint Premultiplied(byte* e)
    {
        // Y Cr Cb T, BT.709 (i menu dei Blu-ray sono in alta definizione).
        double y = 1.164 * (e[0] - 16), cr = e[1] - 128, cb = e[2] - 128;
        int r = (int)Math.Clamp(y + 1.793 * cr, 0, 255), g = (int)Math.Clamp(y - 0.213 * cb - 0.533 * cr, 0, 255), b = (int)Math.Clamp(y + 2.112 * cb, 0, 255);
        int a = e[3];
        return (uint)(a << 24 | (r * a / 255) << 16 | (g * a / 255) << 8 | (b * a / 255));
    }

    private void Snapshot(double time, bool empty)
    {
        MacDvdNav.Overlay? overlay = null;
        var d = _dirty;
        if (!empty && d.X1 > d.X0 && d.Y1 > d.Y0)
        {
            int x0 = Math.Max(0, d.X0), y0 = Math.Max(0, d.Y0), x1 = Math.Min(_cw, d.X1), y1 = Math.Min(_ch, d.Y1);
            int w = x1 - x0, h = y1 - y0;
            var bgra = new byte[w * h * 4];
            bool any = false;
            fixed (byte* o = bgra)
            {
                uint* px = (uint*)o;
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        uint c = _canvas[(y0 + y) * _cw + x0 + x];
                        px[y * w + x] = c;
                        any |= c != 0;
                    }
            }
            if (any) overlay = new MacDvdNav.Overlay(bgra, x0, y0, w, h, _cw, _ch, true);
        }
        lock (_ovLock)
        {
            if (double.IsNegativeInfinity(time)) _snapshots.Clear();
            _snapshots.Add((time, overlay));
            if (_snapshots.Count > 16) _snapshots.RemoveAt(0);
        }
        Changed?.Invoke();
    }

    public MacDvdNav.Overlay? OverlayAt(double enginePosition)
    {
        lock (_ovLock)
            for (int i = _snapshots.Count - 1; i >= 0; i--)
                if (_snapshots[i].Time <= enginePosition + 0.1) return _snapshots[i].Overlay;
        return null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _wake.Set();
        lock (_dataLock) Monitor.PulseAll(_dataLock);
        _producer.Join(2000);
        lock (_navLock) { if (_bd != IntPtr.Zero) { _close(_bd); _bd = IntPtr.Zero; } }
        if (_self.IsAllocated) _self.Free();
    }
}
