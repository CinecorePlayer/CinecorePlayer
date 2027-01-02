using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CinecorePlayer2025.Utilities;

namespace CinecoreMac;

/// <summary>
/// Analisi HDR (HdrAnalysisForm di Windows, vista nello stile della musica a schermo intero):
/// - in alto due scelte a discesa: il grafico e la modalita' (tempo reale / film intero), a destra Esporta e la X;
/// - in tempo reale a sinistra il fotogramma misurato, a destra lo strumento (forma d'onda, cromaticita',
///   vettorscopio, falsi colori, ultimo minuto); sul film intero la luminosita' lungo il film, la distribuzione e i colori;
/// - sotto i numeri grandi e la timeline del film in riproduzione.
/// Le misure vengono da HdrAnalyzer (ffmpeg a parte): la riproduzione non viene toccata.
/// </summary>
internal sealed class HdrAnalysisView : Control
{
    private const int SampleCount = 480;
    // Bianco di riferimento: 203 nit in HDR (ITU-R BT.2408), 100 nit in SDR (il bianco pieno del master).
    private double ReferenceWhite => _result is { IsHdr: false } ? HdrAnalyzer.SdrReferenceWhite : 203;
    private static readonly double[] NitTicks = { 1, 10, 100, 1000, 10000 };
    private static readonly double[] AxisTops = { 100, 200, 400, 1000, 2000, 4000, 10000 };
    private static readonly FontFamily Inter = new(AppAssets.Root + "Assets/Fonts#Inter");
    private static readonly Typeface Regular = new(Inter), Semibold = new(Inter, FontStyle.Normal, FontWeight.SemiBold);

    public event Action? Closed;
    public event Action<IReadOnlyList<MenuEntry>, Point>? MenuRequested;
    /// <summary>Posizione del film in riproduzione (null: il file analizzato non e' quello in riproduzione).</summary>
    public Func<double>? PositionProvider;
    public Func<double>? DurationProvider;
    public Func<bool>? IsPlayingProvider;
    public Action? TogglePlay;
    public Action<double>? Seek;

    private string _path = "", _title = "";
    private HdrAnalyzer.Result? _result;
    private bool _running;
    /// <summary>Analisi del film completo ferma: si e' nella scheda in tempo reale.</summary>
    private volatile bool _holdFull;
    private double _liveLastCostMs;
    private double _progress;
    private CancellationTokenSource? _cts;
    private bool _liveView;
    private int _liveChart, _filmChart;
    private DateTime _openedAt;
    private Point _mouse = new(-1, -1);
    private bool _exporting;
    private string? _exportNote;
    private DateTime _exportNoteAt;
    // Fondo: lo stesso dei grafici della musica, con i colori del film.
    private WriteableBitmap? _back, _backPrevious;
    private bool _tintFinal;
    private long _tintAt;
    private bool _dragging;
    private double _dragSeconds = double.NaN;

    // Tempo reale.
    private HdrAnalyzer.LiveMeter? _live;
    private HdrAnalyzer.FrameStats? _liveStats;
    // Il fotogramma dopo si chiede al decoder mentre questo si misura: _liveBusy copre solo il decoder,
    // _liveMeasuring le misure partite (al massimo una in corso e una in attesa).
    private bool _liveBusy;
    private int _liveMeasuring;
    // La posizione arriva dal riproduttore a scatti (~4 al secondo): fra uno e l'altro si stima con l'orologio.
    private double _posValue = double.NaN;
    private long _posStamp;
    private double _liveRequested = double.NaN;
    private bool _liveRequestedExact;
    // [NOI, 2026-11-24] Partono da un'ora vera: con DateTime.MinValue, AddMilliseconds(-15) lanciava un'eccezione a ogni
    // scatto del timer e con un ritmo scelto (24 fps...) il tempo reale restava per sempre su "In attesa del fotogramma".
    private DateTime _liveLastStart = DateTime.UtcNow, _liveDue = DateTime.UtcNow;
    private long _tickPaint;
    private float _liveHoldPeak;
    private readonly List<(DateTime Stamp, float Peak, float Average)> _history = new();
    private DispatcherTimer? _timer;
    // Misure al secondo in tempo reale scelte dall'utente (0 = automatico: secondo quanto costa la misura).
    private int _liveFps = int.TryParse(MacSettings.Get("hdrLiveFps", "0"), out int savedFps) ? Math.Clamp(savedFps, 0, 24) : 0;
    private static readonly int[] FpsChoices = { 0, 1, 2, 5, 10, 24 };
    private static string FpsShort(int fps) => fps == 0 ? "Auto fps" : fps + " fps";
    private static string FpsLabel(int fps) => fps == 0 ? "Automatico (secondo il carico)" : fps == 1 ? "1 fotogramma al secondo" : fps + " fotogrammi al secondo";
    private TimeSpan TickInterval => TimeSpan.FromMilliseconds(_liveFps > 0 ? Math.Clamp(1000.0 / _liveFps / 3, 10, 200) : 200);
    internal void TestLiveFps(int fps) => SetLiveFps(fps);
    private void SetLiveFps(int fps)
    {
        _liveFps = fps; MacSettings.Set("hdrLiveFps", fps.ToString(CultureInfo.InvariantCulture));
        if (_timer != null) _timer.Interval = TickInterval;
        _liveRequested = double.NaN;
        InvalidateVisual();
    }
    // Letto dai thread dell'analisi (le proprieta' di Avalonia vanno lette solo dal thread dell'interfaccia).
    private volatile bool _playingNow;
    private WriteableBitmap? _waveBitmap, _paradeBitmap, _chromaBitmap, _vectorBitmap, _pictureBitmap, _viewBitmap;
    private Rect _pictureSource, _viewSource;
    private readonly int[] _wavePixels = new int[HdrAnalyzer.ScopeData.WaveColumns * HdrAnalyzer.ScopeData.WaveLevels];
    private readonly int[] _paradePixels = new int[3 * HdrAnalyzer.ScopeData.WaveColumns * HdrAnalyzer.ScopeData.WaveLevels];
    private readonly int[] _chromaPixels = new int[HdrAnalyzer.ScopeData.ChromaSize * HdrAnalyzer.ScopeData.ChromaSize];
    private readonly int[] _vectorPixels = new int[HdrAnalyzer.ScopeData.VectorSize * HdrAnalyzer.ScopeData.VectorSize];
    private readonly byte[] _waveTone = new byte[4096];
    private int _waveToneSamples = -1;
    private static int[]? _chromaColors, _vectorColors;

    // Disposizione (calcolata a ogni disegno).
    private Rect _vChartPicker, _vModePicker, _vFpsPicker, _vClose, _vExport, _vVideo, _vChart, _vPlot, _vNumbers, _vTimeline, _vPlay, _vTimeRow, _vFilmPlot;

    public HdrAnalysisView() { IsVisible = false; Focusable = true; ClipToBounds = true; }

    public bool IsOpen => IsVisible;
    public HdrAnalyzer.Result? Result => _result;
    public HdrAnalyzer.FrameStats? LiveStats => _liveStats;
    public bool Running => _running;
    public bool LiveView => _liveView;
    internal string QaLive => $"vista={_liveView} meter={_live != null} occupato={_liveBusy} misure={_liveMeasuring} posizione={PositionProvider != null} timer={_timer?.IsEnabled} richiesta={_liveRequested:0.00}";

    public void Open(string path, string title, string? backdropPath)
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        _path = path; _title = string.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(path) : title;
        _result = null; _running = true; _progress = 0; _exportNote = null;
        _live?.Dispose(); _live = null; _liveStats = null; _liveBusy = false; _liveMeasuring = 0; _liveRequested = double.NaN; _liveHoldPeak = 0; _history.Clear();
        _viewBitmap = _waveBitmap = _paradeBitmap = _chromaBitmap = _vectorBitmap = _pictureBitmap = null;
        _liveView = PositionProvider != null;
        _holdFull = _liveView;
        _openedAt = DateTime.UtcNow;
        _back = _backPrevious = null; _tintFinal = false;
        _ = Task.Run(() =>
        {
            float[]? seed = null;
            try { if (backdropPath != null && File.Exists(backdropPath)) seed = LibraryView.ReadSeed(backdropPath, 48); } catch { }
            if (seed != null) Dispatcher.UIThread.Post(() => { if (_cts == cts) SetTint(seed); });
        });
        IsVisible = true; Focus();
        InvalidateVisual();
        // Priorita' normale: in Background, con la scheda che si ridisegna di continuo, scattava una volta su sei e "24 fps"
        // davano ~16 misure al secondo. Il lavoro del timer e' leggero (le misure vanno in sottofondo).
        _timer ??= new DispatcherTimer(TickInterval, DispatcherPriority.Normal, (_, _) => Tick());
        _timer.Start();
        _playingNow = Playing();
        HdrAnalyzer.IsPlaybackRunning = () => _playingNow;
        _ = Task.Run(() =>
        {
            try
            {
                var declared = HdrAnalyzer.ReadDeclared(path);
                Dispatcher.UIThread.Post(() =>
                {
                    if (_cts != cts) return;
                    _result ??= declared;
                    if (!declared.BaseLayerNotMeasurable && declared.Error == null && PositionProvider != null)
                        _live = new HdrAnalyzer.LiveMeter(path, declared);
                    InvalidateVisual();
                });
                if (declared.Error != null || declared.BaseLayerNotMeasurable)
                {
                    Dispatcher.UIThread.Post(() => { if (_cts == cts) { _result = declared; _running = false; InvalidateVisual(); } });
                    return;
                }
                var cached = HdrAnalyzer.TryLoadCached(path, SampleCount, channels: true);
                if (cached != null)
                {
                    Dispatcher.UIThread.Post(() => { if (_cts == cts) { _result = cached; _running = false; InvalidateVisual(); } });
                    return;
                }
                // Il film completo si misura solo nella sua scheda: in tempo reale resta in pausa (Held).
                var final = HdrAnalyzer.Analyze(path, SampleCount, (p, partial) => Dispatcher.UIThread.Post(() =>
                {
                    if (_cts != cts) return;
                    _progress = p; _result = partial; InvalidateVisual();
                }), cts.Token, () => _holdFull);
                Dispatcher.UIThread.Post(() => { if (_cts == cts) { _result = final; _running = false; _progress = 1; InvalidateVisual(); } });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Console.Error.WriteLine("[HDR] " + ex.Message);
                Dispatcher.UIThread.Post(() => { if (_cts == cts) { _running = false; InvalidateVisual(); } });
            }
        });
    }

    public void Close()
    {
        if (!IsVisible) return;
        _cts?.Cancel();
        _timer?.Stop();
        _playingNow = false;
        // Il decoder degli strumenti si chiude dopo l'ultima misura gia' partita (Dispose aspetta il suo lucchetto).
        var live = _live; _live = null; _liveStats = null;
        if (live != null) _ = Task.Run(live.Dispose);
        IsVisible = false;
        Closed?.Invoke();
    }

    public void SetChart(int index)
    {
        if (_liveView) _liveChart = Math.Clamp(index, 0, LiveCharts.Length - 1); else _filmChart = Math.Clamp(index, 0, FilmCharts.Length - 1);
        if (_liveView) RenderScopes();
        InvalidateVisual();
    }

    public void SetMode(bool live)
    {
        if (live && PositionProvider == null) return;
        _liveView = live;
        _holdFull = live;
        if (live) { _liveRequested = double.NaN; RenderScopes(); }
        InvalidateVisual();
    }

    /// <summary>Lo sfondo dei grafici della musica (stessa funzione), con i colori del film al posto della copertina.</summary>
    private void SetTint(float[] seed)
    {
        _tintFinal = true;
        double aspect = Bounds.Height > 0 ? Bounds.Width / Bounds.Height : 16 / 9.0;
        var cts = _cts;
        _ = Task.Run(() =>
        {
            var built = LibraryView.BuildMusicBackground(seed, 48, aspect);
            Dispatcher.UIThread.Post(() => { if (_cts != cts) { built.Dispose(); return; } _backPrevious = _back; _back = built; _tintAt = Environment.TickCount64; InvalidateVisual(); });
        });
    }

    private void DrawBackground(DrawingContext ctx, Rect page)
    {
        double t = _exporting ? 1 : Math.Clamp((Environment.TickCount64 - _tintAt) / 600.0, 0, 1);
        ctx.FillRectangle(B(Color.FromRgb(18, 20, 26)), page);
        using (ctx.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
        {
            if (_backPrevious != null && t < 1) ctx.DrawImage(_backPrevious, new Rect(_backPrevious.Size), page);
            if (_back != null) using (ctx.PushOpacity(t)) ctx.DrawImage(_back, new Rect(_back.Size), page);
        }
        ctx.FillRectangle(new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.FromArgb(0, 0, 0, 0), 0), new GradientStop(Color.FromArgb(72, 0, 0, 0), 1) },
        }, new Rect(0, page.Height * .62, page.Width, page.Height * .38));
        if (t < 1) Dispatcher.UIThread.Post(InvalidateVisual, DispatcherPriority.Background);
    }

    /// <summary>I colori del fotogramma misurato, ridotti come fa ReadSeed con una copertina.</summary>
    private static float[]? SeedFrom(HdrAnalyzer.ScopeData data)
    {
        const int side = 48;
        int w = data.PictureWidth, x0 = (int)data.PictureActiveX, y0 = (int)data.PictureActiveY, aw = (int)data.PictureActiveWidth, ah = (int)data.PictureActiveHeight;
        if (w <= 0 || aw < 2 || ah < 2 || data.Picture.Length != w * data.PictureHeight * 4) return null;
        var seed = new float[side * side * 3]; double sum = 0;
        for (int y = 0; y < side; y++)
            for (int x = 0; x < side; x++)
            {
                int o = (Math.Clamp(y0 + y * ah / side, 0, data.PictureHeight - 1) * w + Math.Clamp(x0 + x * aw / side, 0, w - 1)) * 4, d = (y * side + x) * 3;
                for (int c = 0; c < 3; c++) sum += seed[d + c] = data.Picture[o + 2 - c] / 255f;
            }
        if (sum / seed.Length <= .02) return null; // un fotogramma nero non ha colori da dare
        // Un fotogramma solo, spesso buio, non e' una copertina: luce media portata a quella di una copertina e colori
        // raccolti verso la tinta media, altrimenti restava una macchia accesa sul nero.
        var mean = new double[3];
        for (int i = 0; i < seed.Length; i++) mean[i % 3] += seed[i] * 3.0 / seed.Length;
        double light = Math.Max(.01, .2126 * mean[0] + .7152 * mean[1] + .0722 * mean[2]), k = .30 / light, grey = .30;
        for (int i = 0; i < seed.Length; i++)
        {
            double tint = grey + (mean[i % 3] * k - grey) * .7, own = Math.Min(.8, seed[i] * k);
            seed[i] = (float)Math.Clamp(tint * .8 + own * .2, 0, 1);
        }
        return seed;
    }

    // ------------------------------------------------------------------ tempo reale

    private double Duration()
    {
        double d = 0;
        try { d = DurationProvider?.Invoke() ?? 0; } catch { }
        if (!(d > 0)) d = _result?.Duration ?? 0;
        return d;
    }

    private double Now()
    {
        if (!double.IsNaN(_dragSeconds)) return _dragSeconds;
        double p;
        try { p = PositionProvider?.Invoke() ?? 0; } catch { return 0; }
        long ts = System.Diagnostics.Stopwatch.GetTimestamp();
        if (p != _posValue || !_playingNow) { _posValue = p; _posStamp = ts; return p; }
        // Stessa posizione di prima con il film che scorre: avanza con l'orologio, mai oltre un secondo.
        return p + Math.Min(1, System.Diagnostics.Stopwatch.GetElapsedTime(_posStamp, ts).TotalSeconds);
    }

    private bool Playing() { try { return IsPlayingProvider?.Invoke() ?? false; } catch { return false; } }

    private void Tick()
    {
        if (!IsVisible) { _timer?.Stop(); _playingNow = false; return; }
        _playingNow = Playing();
        // Timeline e linea della posizione: al massimo 30 volte al secondo (il timer scatta piu' spesso ai ritmi alti).
        if (PositionProvider != null && Environment.TickCount64 - _tickPaint >= 33) { _tickPaint = Environment.TickCount64; InvalidateVisual(); }
        if (!_liveView || _live == null) return;
        if (_liveBusy || _liveMeasuring >= 2) return;
        double now = Now();
        bool playing = Playing() && double.IsNaN(_dragSeconds);
        // In pausa il fotogramma esatto, una volta; in riproduzione il fotogramma chiave (automatico) o quello esatto
        // al ritmo scelto dall'utente.
        bool exact = !playing || _liveFps > 0;
        double step = _liveFps > 0 ? 0.5 / _liveFps : 0.3;
        // Con un ritmo scelto e il film che scorre decide solo la cadenza (sotto): la posizione stimata si corregge a
        // scatti e questo controllo saltava una misura su cinque.
        bool cadence = playing && _liveFps > 0;
        if (!cadence && !double.IsNaN(_liveRequested) && Math.Abs(now - _liveRequested) < (playing ? step : 0.04) && _liveRequestedExact == exact) return;
        // Automatico: la misura dopo non prima del doppio di quanto e' costata l'ultima (4K HEVC decodificato in
        // software mentre il film scorre: a ritmo fisso le misure si accodavano e pesavano sulla riproduzione).
        // Con un ritmo scelto, una misura ogni 1/fps secondi (mai due insieme: _liveBusy).
        double gap = _liveFps > 0 ? 1000.0 / _liveFps : Math.Max(_liveLastCostMs < 150 ? 250 : 700, _liveLastCostMs * 2);
        // Con un ritmo scelto le misure partono su una cadenza fissa (il ritardo del timer non si somma a ogni misura:
        // prima a "24 fps" se ne facevano ~18).
        var utcNow = DateTime.UtcNow;
        // Il timer scatta a passi di ~15 ms: si parte anche con meno di un passo d'anticipo (la cadenza resta sull'ora
        // ideale, l'anticipo non si somma).
        if (playing && _liveFps > 0 && utcNow < _liveDue.AddMilliseconds(-15)) return;
        if (playing && _liveFps == 0 && (utcNow - _liveLastStart).TotalMilliseconds < gap) return;
        _liveDue = utcNow - _liveDue > TimeSpan.FromMilliseconds(gap) ? utcNow.AddMilliseconds(gap) : _liveDue.AddMilliseconds(gap);
        _liveBusy = true; _liveMeasuring++; _liveRequested = now; _liveRequestedExact = exact; _liveLastStart = DateTime.UtcNow;
        var live = _live;
        var token = _cts?.Token ?? CancellationToken.None;
        _ = Task.Run(() =>
        {
            HdrAnalyzer.FrameStats? stats = null;
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            HdrAnalyzer.Grab? grab = null;
            try { grab = live.Fetch(now, exact, token); } catch { }
            double grabMs = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            // Il decoder e' libero: la scheda puo' chiedere il fotogramma dopo mentre questo si misura.
            Dispatcher.UIThread.Post(() => { _liveBusy = false; if (_liveFps > 0 && live == _live) Tick(); }); // in ritardo: subito la misura dopo, senza aspettare il timer
            try { if (grab != null) stats = live.Analyze(grab); } catch { }
            _liveLastCostMs = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (QaFrames) Console.Error.WriteLine($"[hdr dal vivo] {now:0.00} s esatto={exact} in riproduzione={playing}: {(stats != null ? "ok" : "niente")} in {_liveLastCostMs:0} ms (decoder {grabMs:0})");
            Dispatcher.UIThread.Post(() =>
            {
                _liveMeasuring = Math.Max(0, _liveMeasuring - 1);
                if (live != _live || stats == null) { if (live != _live) _ = Task.Run(live.Dispose); return; }
                // Una misura piu' vecchia arrivata dopo una piu' nuova non torna indietro.
                if (_liveStats != null && playing && stats.Time < _liveStats.Time && _liveStats.Time - stats.Time < 2) return;
                _liveStats = stats;
                _liveHoldPeak = Math.Max(_liveHoldPeak, stats.PeakNits);
                if (playing)
                {
                    _history.Add((DateTime.UtcNow, stats.PeakNits, stats.AverageNits));
                    _history.RemoveAll(h => (DateTime.UtcNow - h.Stamp).TotalSeconds > 62);
                }
                RenderScopes();
                InvalidateVisual();
            });
        });
    }

    private void RenderScopes()
    {
        var live = _live;
        if (live == null || _liveStats == null) return;
        var data = live.Scopes;
        lock (data)
        {
            RenderView(data);
            if (!_tintFinal && !_exporting && SeedFrom(data) is { } seed) SetTint(seed);
            switch (_liveChart)
            {
                case 0: RenderWave(data); break;
                case 1: RenderWave(data); RenderParade(data); break;
                case 2: RenderChroma(data); break;
                case 3: RenderVector(data); break;
                case 4: RenderPicture(data); break;
            }
            if (_exporting) { RenderWave(data); RenderParade(data); RenderChroma(data); RenderVector(data); RenderPicture(data); }
        }
    }

    private static void Write(ref WriteableBitmap? bitmap, int width, int height, ReadOnlySpan<byte> bgra)
    {
        if (bitmap == null || bitmap.PixelSize.Width != width || bitmap.PixelSize.Height != height)
            bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        using var fb = bitmap.Lock();
        int row = width * 4;
        unsafe
        {
            for (int y = 0; y < height; y++)
                bgra.Slice(y * row, row).CopyTo(new Span<byte>((byte*)fb.Address + (long)y * fb.RowBytes, row));
        }
    }

    private static void Write(ref WriteableBitmap? bitmap, int width, int height, int[] argb) =>
        Write(ref bitmap, width, height, MemoryMarshal.AsBytes(argb.AsSpan()));

    private void RenderView(HdrAnalyzer.ScopeData data)
    {
        if (data.PictureWidth <= 0 || data.Picture.Length != data.PictureWidth * data.PictureHeight * 4) return;
        Write(ref _viewBitmap, data.PictureWidth, data.PictureHeight, data.Picture);
        _viewSource = new Rect(data.PictureActiveX, data.PictureActiveY, Math.Max(1, data.PictureActiveWidth), Math.Max(1, data.PictureActiveHeight));
    }

    private void RenderPicture(HdrAnalyzer.ScopeData data)
    {
        if (data.PictureWidth <= 0 || data.FalseColor.Length != data.PictureWidth * data.PictureHeight * 4) return;
        Write(ref _pictureBitmap, data.PictureWidth, data.PictureHeight, data.FalseColor);
        _pictureSource = new Rect(data.PictureActiveX, data.PictureActiveY, Math.Max(1, data.PictureActiveWidth), Math.Max(1, data.PictureActiveHeight));
    }

    // Un punto della forma d'onda: il canale si accende sul fondo scuro, l'opacita' e' la quantita'.
    private static int WavePixel(int r, int g, int b)
    {
        int a = Math.Max(r, Math.Max(g, b));
        if (a <= 0) return 0;
        return (a << 24) | ((r * 255 / a) << 16) | ((g * 255 / a) << 8) | (b * 255 / a);
    }

    private static int Blend(int color, double amount) => ((int)Math.Clamp(amount * 255, 0, 255) << 24) | (color & 0xFFFFFF);

    private void RenderWave(HdrAnalyzer.ScopeData data)
    {
        const int columns = HdrAnalyzer.ScopeData.WaveColumns, levels = HdrAnalyzer.ScopeData.WaveLevels;
        if (_waveToneSamples != data.SamplesPerColumn)
        {
            // Intensita': radice del numero di pixel, cosi' si vedono sia le zone piene sia le poche alte luci.
            _waveToneSamples = data.SamplesPerColumn;
            double gain = 20.0 / Math.Max(1, data.SamplesPerColumn);
            for (int i = 0; i < _waveTone.Length; i++) _waveTone[i] = (byte)(255 * Math.Min(1, Math.Sqrt(i * gain)));
        }
        for (int column = 0; column < columns; column++)
        {
            int source = column * levels;
            for (int level = 0; level < levels; level++, source++)
                _wavePixels[(levels - 1 - level) * columns + column] = WavePixel(_waveTone[Math.Min(4095, data.WaveR[source])], _waveTone[Math.Min(4095, data.WaveG[source])], _waveTone[Math.Min(4095, data.WaveB[source])]);
        }
        Write(ref _waveBitmap, columns, levels, _wavePixels);
    }

    // Parade RGB (come negli strumenti di correzione colore): gli stessi conteggi della forma d'onda, un canale per
    // riquadro. Mostra le dominanti (un canale piu' alto sui grigi) e il canale che satura per primo nelle alte luci.
    private static readonly int[] ParadeInk = { 0xEE7670, 0x74D394, 0x7AA2F7 };

    private void RenderParade(HdrAnalyzer.ScopeData data)
    {
        const int columns = HdrAnalyzer.ScopeData.WaveColumns, levels = HdrAnalyzer.ScopeData.WaveLevels;
        var channels = new[] { data.WaveR, data.WaveG, data.WaveB };
        for (int c = 0; c < 3; c++)
        {
            int[] counts = channels[c];
            int ink = ParadeInk[c];
            for (int column = 0; column < columns; column++)
            {
                int source = column * levels;
                for (int level = 0; level < levels; level++, source++)
                {
                    int a = _waveTone[Math.Min(4095, counts[source])];
                    _paradePixels[(levels - 1 - level) * columns * 3 + c * columns + column] = a == 0 ? 0 : (a << 24) | ink;
                }
            }
        }
        Write(ref _paradeBitmap, columns * 3, levels, _paradePixels);
    }

    private static int[] ChromaColors()
    {
        if (_chromaColors != null) return _chromaColors;
        const int n = HdrAnalyzer.ScopeData.ChromaSize;
        var colors = new int[n * n];
        for (int cy = 0; cy < n; cy++)
            for (int cx = 0; cx < n; cx++)
            {
                double x = (cx + .5) / n * HdrAnalyzer.ScopeData.ChromaMaxX, y = Math.Max(1e-4, (cy + .5) / n * HdrAnalyzer.ScopeData.ChromaMaxY);
                double bigX = x / y, bigZ = (1 - x - y) / y;
                double r = 3.2406 * bigX - 1.5372 - 0.4986 * bigZ, g = -0.9689 * bigX + 1.8758 + 0.0415 * bigZ, b = 0.0557 * bigX - 0.2040 + 1.0570 * bigZ;
                r = Math.Max(0, r); g = Math.Max(0, g); b = Math.Max(0, b);
                double max = Math.Max(1e-6, Math.Max(r, Math.Max(g, b)));
                int Channel(double v) => (int)(255 * Math.Pow(0.18 + 0.82 * v / max, 1 / 2.2));
                colors[(n - 1 - cy) * n + cx] = (Channel(r) << 16) | (Channel(g) << 8) | Channel(b);
            }
        return _chromaColors = colors;
    }

    private static int[] VectorColors()
    {
        if (_vectorColors != null) return _vectorColors;
        const int n = HdrAnalyzer.ScopeData.VectorSize;
        const double kr = 0.2627, kb = 0.0593, kg = 1 - kr - kb, range = HdrAnalyzer.ScopeData.VectorRange;
        var colors = new int[n * n];
        for (int vy = 0; vy < n; vy++)
            for (int vx = 0; vx < n; vx++)
            {
                double cb = ((vx + .5) / n * 2 - 1) * range, cr = (1 - (vy + .5) / n * 2) * range;
                double length = Math.Max(1e-6, Math.Sqrt(cb * cb + cr * cr)), scale = Math.Min(1, length / range * 2.2) * 0.33 / length;
                cb *= scale; cr *= scale;
                double luma = 0.62, r = luma + cr * 2 * (1 - kr), b = luma + cb * 2 * (1 - kb), g = (luma - kr * r - kb * b) / kg;
                int Channel(double v) => (int)(255 * Math.Clamp(v, 0, 1));
                colors[vy * n + vx] = (Channel(r) << 16) | (Channel(g) << 8) | Channel(b);
            }
        return _vectorColors = colors;
    }

    private void RenderChroma(HdrAnalyzer.ScopeData data)
    {
        const int n = HdrAnalyzer.ScopeData.ChromaSize;
        int[] colors = ChromaColors();
        double gain = 400.0 / Math.Max(1, data.ChromaPixels);
        for (int cy = 0; cy < n; cy++)
            for (int cx = 0; cx < n; cx++)
            {
                int count = data.Chroma[cy * n + cx], target = (n - 1 - cy) * n + cx;
                _chromaPixels[target] = count == 0 ? 0 : Blend(colors[target], Math.Min(1, Math.Pow(count * gain, 0.4)));
            }
        Write(ref _chromaBitmap, n, n, _chromaPixels);
    }

    private void RenderVector(HdrAnalyzer.ScopeData data)
    {
        const int n = HdrAnalyzer.ScopeData.VectorSize;
        int[] colors = VectorColors();
        double gain = 300.0 / Math.Max(1, data.Pixels);
        for (int i = 0; i < data.Vector.Length; i++)
            _vectorPixels[i] = data.Vector[i] == 0 ? 0 : Blend(colors[i], Math.Min(1, Math.Pow(data.Vector[i] * gain, 0.4)));
        Write(ref _vectorBitmap, n, n, _vectorPixels);
    }

    // ------------------------------------------------------------------ testo e numeri

    private static string[] LiveCharts => new[] { "Forma d'onda", "Parade RGB", "Cromaticità", "Vettorscopio", "Falsi colori", "Ultimo minuto" };
    private static string[] FilmCharts => new[] { "Luminosità nel film", "Distribuzione", "Canali RGB", "Colori" };

    private double U(double v) => v * Math.Max(0.7, Bounds.Height / 1080);
    private static IBrush B(Color c) => new SolidColorBrush(c);
    private static Color Ink(int alpha) => Color.FromArgb((byte)Math.Clamp(alpha, 0, 255), 255, 255, 255);
    private double _alpha = 1;
    private int A(int v) => (int)Math.Round(v * _alpha);

    private CachedText Text(string text, double px, Typeface face, Color color, double maxWidth = double.PositiveInfinity) =>
        UiText.Get(L10n.T(text), face, Math.Max(1, px), color, maxWidth);

    private double PickerPx => Math.Max(16, U(30));
    private double BigPx => Math.Max(18, U(40));
    private double MediumPx => Math.Max(13, U(24));
    private double SmallPx => Math.Max(11, U(17));
    private double MetricPx => Math.Min(U(40), Bounds.Width * .027);
    private double ValuePx => Math.Max(16, U(34));
    private double LabelPx => Math.Max(11, U(19));
    private double LineH(double px) => Math.Round(px * 1.25);

    private void Say(DrawingContext ctx, string text, double px, Typeface face, int alpha, double x, double y)
    {
        if (string.IsNullOrEmpty(text)) return;
        ctx.DrawText(Text(text, px, face, Ink(alpha)), new Point(x, y));
    }

    private void SayIn(DrawingContext ctx, string text, double px, Typeface face, int alpha, Rect r)
    {
        if (string.IsNullOrEmpty(text) || r.Width < 2) return;
        var ft = Text(text, px, face, Ink(alpha), r.Width);
        ctx.DrawText(ft, r.TopLeft);
    }

    private double Measure(string text, double px, Typeface face) => Text(text, px, face, Colors.White).WidthIncludingTrailingWhitespace;

    private static string Nits(double value) =>
        value >= 100 ? value.ToString("N0", CultureInfo.CurrentCulture)
        : value >= 10 ? value.ToString("0", CultureInfo.CurrentCulture)
        : value >= 1 ? value.ToString("0.#", CultureInfo.CurrentCulture)
        : value.ToString("0.###", CultureInfo.CurrentCulture);

    private static string Clock(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Floor(Math.Max(0, seconds)));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }

    private static string Share(double value) =>
        value <= 0 ? "0%" : value < 0.0005 ? "<" + 0.1.ToString(CultureInfo.CurrentCulture) + "%"
        : value >= 0.9995 ? "100%"
        : (value * 100).ToString(value < 0.1 || value > 0.9 ? "0.#" : "0", CultureInfo.CurrentCulture) + "%";

    private double BlackFloor => _result?.MasteringMinNits is double min && min > 0 ? min : 0.005;
    private string Black(double nits) => nits < 0.001 ? "< " + 0.001.ToString("0.###", CultureInfo.CurrentCulture) : Nits(nits);

    // Gamma dinamica del contenuto: sotto 0,005 nit (o il nero di mastering) il nero non distingue piu' nulla.
    private double DynamicRangeStops(double peak, double black) => peak > 0 ? Math.Log2(peak / Math.Max(Math.Max(0.005, BlackFloor), black)) : 0;

    private double AxisTopNits()
    {
        if (_result is { IsHdr: false }) return HdrAnalyzer.SdrReferenceWhite; // l'SDR non puo' andare oltre
        double need = Math.Max(_result?.MeasuredPeakNits ?? 0, _result?.DeclaredMaxCll ?? 0) * 1.04;
        return AxisTops.FirstOrDefault(top => top >= need, 10000);
    }

    private double LiveTopNits()
    {
        if (_result is { IsHdr: false }) return HdrAnalyzer.SdrReferenceWhite;
        double need = Math.Max(Math.Max(_result?.MeasuredPeakNits ?? 0, _result?.DeclaredMaxCll ?? 0), _liveHoldPeak) * 1.04;
        return need <= 0 ? 1000 : AxisTops.FirstOrDefault(top => top >= need, 10000);
    }

    private static double YOf(Rect plot, double nits, double topPq) =>
        plot.Bottom - Math.Round(Math.Clamp(HdrAnalyzer.NitsToPq(nits) / topPq, 0, 1) * plot.Height);

    private static IEnumerable<string> FormatTags(HdrAnalyzer.Result result)
    {
        yield return !result.IsHdr ? "SDR" : result.Transfer == "HLG" ? "HLG" : "HDR10";
        if (result.DolbyVisionProfile is int profile)
            yield return "Dolby Vision " + profile + (result.DolbyVisionCompatibility is int compat and > 0 ? "." + compat : "");
        if (result.Hdr10Plus) yield return "HDR10+";
        if (result.Primaries.Length > 0) yield return result.Primaries;
        if (result.BitDepth > 0) yield return result.BitDepth + " bit";
        if (result.Width > 0) yield return result.Width + "×" + result.Height;
    }

    private static string FormatLine(HdrAnalyzer.Result result) => string.Join("   ", FormatTags(result));

    private static readonly (float X, float Y)[] SpectralLocus =
    {
        (.1741f, .0050f), (.1733f, .0048f), (.1714f, .0051f), (.1644f, .0109f), (.1566f, .0177f), (.1440f, .0297f), (.1241f, .0578f), (.0913f, .1327f),
        (.0687f, .2007f), (.0454f, .2950f), (.0235f, .4127f), (.0082f, .5384f), (.0039f, .6548f), (.0139f, .7502f), (.0389f, .8120f), (.0743f, .8338f),
        (.1142f, .8262f), (.1547f, .8059f), (.1929f, .7816f), (.2296f, .7543f), (.2658f, .7243f), (.3016f, .6923f), (.3373f, .6589f), (.3731f, .6245f),
        (.4087f, .5896f), (.4441f, .5547f), (.4788f, .5202f), (.5125f, .4866f), (.5448f, .4544f), (.5752f, .4242f), (.6029f, .3965f), (.6270f, .3725f),
        (.6658f, .3340f), (.6915f, .3083f), (.7079f, .2920f), (.7190f, .2809f), (.7260f, .2740f), (.7300f, .2700f), (.7334f, .2666f), (.7347f, .2653f)
    };

    private static readonly (string Name, (float X, float Y)[] Points)[] GamutTriangles =
    {
        ("Rec.709", new[] { (.640f, .330f), (.300f, .600f), (.150f, .060f) }),
        ("P3", new[] { (.680f, .320f), (.265f, .690f), (.150f, .060f) }),
        ("BT.2020", new[] { (.708f, .292f), (.170f, .797f), (.131f, .046f) })
    };

    private static readonly Color[] GamutColors = { Color.FromRgb(205, 210, 216), Color.FromRgb(226, 150, 60), Color.FromRgb(80, 150, 245) };

    // ------------------------------------------------------------------ disposizione

    private bool CanPick => _result is { Error: null, BaseLayerNotMeasurable: false };
    private bool CanExport => CanPick && (_liveView || !_running) && (_result!.Samples.Count > 0 || _liveStats != null);

    private double LegendH => LineH(SmallPx) + U(24);
    private double BandsH => LineH(SmallPx) + U(26);

    private void LayoutView()
    {
        double w = Bounds.Width, h = Bounds.Height, m = U(64), top = U(40);
        string chart = _liveView ? LiveCharts[_liveChart] : FilmCharts[_filmChart];
        string mode = _liveView ? "Tempo reale" : "Film intero";
        double chevron = U(30), pickerH = LineH(PickerPx) + U(6);
        _vChartPicker = new Rect(m, top, Measure(chart, PickerPx, Semibold) + chevron, pickerH);
        _vModePicker = new Rect(_vChartPicker.Right + U(34), top, Measure(mode, PickerPx, Semibold) + chevron, pickerH);
        // Terzo menu, accanto a Tempo reale: quante misure al secondo (solo in tempo reale, con il film in riproduzione).
        _vFpsPicker = _liveView && PositionProvider != null && !_exporting
            ? new Rect(_vModePicker.Right + U(34), top, Measure(FpsShort(_liveFps), PickerPx, Semibold) + chevron, pickerH)
            : default;
        double box = U(40);
        _vClose = new Rect(w - m - box + U(8), top + (pickerH - box) / 2, box, box);
        double ew = Measure("Esporta", LabelPx, Regular) + U(4);
        _vExport = CanExport ? new Rect(_vClose.Left - U(30) - ew, top + (pickerH - LineH(LabelPx)) / 2, ew, LineH(LabelPx)) : default;

        bool timeline = PositionProvider != null && !_exporting;
        _vTimeRow = timeline ? new Rect(m, h - U(78), w - m * 2, U(40)) : new Rect(m, h - U(20), w - m * 2, 0);
        _vPlay = new Rect(m - U(8), _vTimeRow.Top, U(40), U(40));
        double timeW = Measure("00:00:00", SmallPx, Regular) + U(10);
        _vTimeline = new Rect(new Point(_vPlay.Right + U(14) + timeW + U(18), _vTimeRow.Top), new Point(_vTimeRow.Right - timeW - U(18), _vTimeRow.Bottom));
        // Una griglia sola per tutte le schede: menu e titolo in alto, grafici in mezzo, valori in colonne uguali sotto.
        double numbersH = LineH(SmallPx) + U(7) + LineH(MetricPx);
        _vNumbers = new Rect(m, _vTimeRow.Top - U(timeline ? 58 : 30) - numbersH, w - m * 2, numbersH);
        double contentTop = top + pickerH + U(10) + LineH(SmallPx) + U(50);
        double contentBottom = _vNumbers.Top - U(52), gap = U(64);
        double available = Math.Max(U(120), contentBottom - contentTop);
        if (!_liveView)
        {
            _vVideo = default;
            _vChart = new Rect(m, contentTop, w - m * 2, available);
            return;
        }

        // Due colonne uguali. Legenda e asse temporale restano fuori dall'altezza del fotogramma.
        double column = Math.Max(1, (w - m * 2 - gap) / 2);
        double above = _liveChart is 1 or 2 or 5 ? LegendH : 0;
        double below = _liveChart switch { 4 => BandsH, 5 => U(30), _ => 0 };
        double aspect = _viewBitmap != null ? _viewSource.Width / Math.Max(1, _viewSource.Height) : 16 / 9.0;
        double videoH = Math.Min(column / Math.Max(.01, aspect), available - above - below);
        double videoW = videoH * aspect;
        double plotH = _liveChart is 2 or 3 ? Math.Min(column, available - above - below) : videoH;
        double y = contentTop + (available - above - plotH - below) / 2;
        _vChart = new Rect(m + column + gap, y, column, above + plotH + below);
        _vVideo = new Rect(m + (column - videoW) / 2, y + above + (plotH - videoH) / 2, videoW, videoH);
    }

    // ------------------------------------------------------------------ disegno

    private static readonly bool QaFrames = Environment.GetEnvironmentVariable("CINECORE_QA_FRAMES") == "1";
    private long _qaFrameCount, _qaFrameReport = Environment.TickCount64; private double _qaFrameMs, _qaFrameMax;

    public override void Render(DrawingContext ctx)
    {
        if (!QaFrames) { RenderCore(ctx); return; }
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        RenderCore(ctx);
        double ms = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        _qaFrameCount++; _qaFrameMs += ms; _qaFrameMax = Math.Max(_qaFrameMax, ms);
        if (Environment.TickCount64 - _qaFrameReport >= 2000)
        {
            Console.Error.WriteLine($"[qa-frame] hdr {_qaFrameCount / 2.0:0} disegni/s, medio {_qaFrameMs / Math.Max(1, _qaFrameCount):0.0} ms, max {_qaFrameMax:0.0} ms, analisi {(_running ? "in corso" : "ferma")}, ultima misura dal vivo {_liveLastCostMs:0} ms, pause memoria {GC.GetTotalPauseDuration().TotalMilliseconds:0} ms gen2 {GC.CollectionCount(2)}");
            _qaFrameReport = Environment.TickCount64; _qaFrameCount = 0; _qaFrameMs = 0; _qaFrameMax = 0;
        }
    }

    private void RenderCore(DrawingContext ctx)
    {
        var page = new Rect(Bounds.Size);
        double t = Math.Clamp((DateTime.UtcNow - _openedAt).TotalMilliseconds / 260, 0, 1);
        if (t < 1 && !_exporting) Dispatcher.UIThread.Post(InvalidateVisual, DispatcherPriority.Background);
        using var fade = ctx.PushOpacity(_exporting ? 1 : 1 - Math.Pow(1 - t, 3));
        DrawBackground(ctx, page);
        _alpha = 1;
        LayoutView();
        var result = _result;

        string chart = _liveView ? LiveCharts[_liveChart] : FilmCharts[_filmChart];
        string mode = _liveView ? "Tempo reale" : "Film intero";
        if (CanPick)
        {
            DrawPicker(ctx, _vChartPicker, chart, A(_vChartPicker.Contains(_mouse) ? 255 : 245), !_exporting);
            if (PositionProvider != null && !_exporting) DrawPicker(ctx, _vModePicker, mode, A(_vModePicker.Contains(_mouse) ? 235 : 140), true);
            if (_vFpsPicker.Width > 0) DrawPicker(ctx, _vFpsPicker, FpsShort(_liveFps), A(_vFpsPicker.Contains(_mouse) ? 235 : 140), true);
            else Say(ctx, mode, PickerPx, Semibold, A(140), _vModePicker.Left, _vModePicker.Top);
        }
        else Say(ctx, "Analisi HDR", PickerPx, Semibold, A(245), _vChartPicker.Left, _vChartPicker.Top);
        if (!_exporting)
        {
            bool closeHot = _vClose.Contains(_mouse);
            var c = _vClose.Center; double d = Math.Max(6, _vClose.Width * 0.21);
            var pen = new Pen(B(Ink(A(closeHot ? 255 : 170))), Math.Max(1.6, U(2.4)), lineCap: PenLineCap.Round);
            ctx.DrawLine(pen, new Point(c.X - d, c.Y - d), new Point(c.X + d, c.Y + d));
            ctx.DrawLine(pen, new Point(c.X + d, c.Y - d), new Point(c.X - d, c.Y + d));
            if (_vExport.Width > 0) Say(ctx, "Esporta", LabelPx, Regular, A(_vExport.Contains(_mouse) ? 255 : 150), _vExport.Left, _vExport.Top);
        }
        string sub = _title + (result != null ? "   ·   " + FormatLine(result) : "   ·   Leggo il file…");
        SayIn(ctx, sub, SmallPx, Regular, A(165), new Rect(_vChartPicker.Left, _vChartPicker.Bottom + U(10), Bounds.Width - _vChartPicker.Left - U(64), LineH(SmallPx) + 4));

        // Niente barra di avanzamento sotto i menu (l'utente: "non serve a niente"): l'analisi del film intero
        // si vede nel suo grafico ("Analizzo il film…").
        if (false && _running && result is { Error: null } && !_exporting)
        {
            var track = new Rect(_vChartPicker.Left, _vChartPicker.Bottom + U(44), U(220), Math.Max(2, U(3)));
            ctx.FillRectangle(B(Ink(A(40))), track);
            ctx.FillRectangle(B(Ink(A(220))), new Rect(track.X, track.Y, track.Width * Math.Clamp(_progress, 0, 1), track.Height));
            string state = _holdFull ? "Analisi del film in pausa · {0}% · riprende nella scheda del film" : "Analisi del film {0}%";
            Say(ctx, string.Format(CultureInfo.CurrentCulture, state, (int)Math.Round(_progress * 100)), SmallPx, Regular, A(130), track.Right + U(14), track.Top - LineH(SmallPx) / 2);
        }

        if (result != null && (result.Error != null || result.BaseLayerNotMeasurable))
        {
            string message = result.Error != null ? "Non sono riuscito a leggere i fotogrammi di questo file."
                : "Dolby Vision profilo 5: l'immagine di base non è HDR10 e i nit non si possono misurare da qui.";
            DrawWaiting(ctx, new Rect(Bounds.Size), message);
            return;
        }

        if (_liveView) DrawVideo(ctx);
        DrawChartPanel(ctx, result);
        DrawNumbers(ctx, result);
        if (PositionProvider != null && !_exporting) DrawTimeline(ctx);
        if (_exportNote != null && (DateTime.UtcNow - _exportNoteAt).TotalSeconds < 8 && !_exporting)
            Say(ctx, _exportNote, SmallPx, Regular, A(150), _vChartPicker.Left, Bounds.Height - U(30));
    }

    private void DrawPicker(DrawingContext ctx, Rect r, string text, int alpha, bool chevron)
    {
        Say(ctx, text, PickerPx, Semibold, alpha, r.Left, r.Top);
        if (!chevron) return;
        double cx = r.Right - U(12), cy = r.Top + LineH(PickerPx) / 2 + U(2), z = Math.Max(4, U(7));
        var pen = new Pen(B(Ink(alpha)), Math.Max(1.6, U(2.4)), lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(new Point(cx - z, cy - z / 2), false);
            g.LineTo(new Point(cx, cy + z / 2));
            g.LineTo(new Point(cx + z, cy - z / 2));
            g.EndFigure(false);
        }
        ctx.DrawGeometry(null, pen, geo);
    }

    private void DrawImage(DrawingContext ctx, IImage image, Rect source, Rect target)
    {
        using (ctx.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
            ctx.DrawImage(image, source, target);
    }

    private double _shownProgress;

    /// <summary>Attesa: testo al centro dell'area e, se si sa quanto manca, percentuale e barra sottile sotto.</summary>
    private void DrawWaiting(DrawingContext ctx, Rect area, string text, double? progress = null)
    {
        double px = progress == null ? LabelPx : ValuePx;
        double tw = Measure(text, px, progress == null ? Regular : Semibold), y = area.Center.Y - LineH(px) / 2;
        if (progress is not { } p) { _shownProgress = 0; Say(ctx, text, px, Regular, A(165), area.Center.X - tw / 2, y); return; }
        p = Math.Clamp(p, 0, 1);
        _shownProgress = p < _shownProgress ? p : _shownProgress + (p - _shownProgress) * .12;
        if (p - _shownProgress > .001) Dispatcher.UIThread.Post(InvalidateVisual, DispatcherPriority.Background);
        double width = Math.Min(U(420), area.Width), bar = Math.Max(3, U(5));
        y -= U(34);
        Say(ctx, text, px, Semibold, A(250), area.Center.X - tw / 2, y);
        var rail = new Rect(area.Center.X - width / 2, y + LineH(px) + U(24), width, bar);
        ctx.DrawRectangle(B(Ink(A(45))), null, rail, bar / 2, bar / 2);
        ctx.DrawRectangle(B(Ink(A(240))), null, new Rect(rail.X, rail.Y, Math.Max(bar, width * _shownProgress), bar), bar / 2, bar / 2);
        string percent = (int)Math.Round(_shownProgress * 100) + "%";
        Say(ctx, percent, SmallPx, Regular, A(165), area.Center.X - Measure(percent, SmallPx, Regular) / 2, rail.Bottom + U(16));
    }

    private void DrawVideo(DrawingContext ctx)
    {
        var r = _vVideo;
        using (ctx.PushClip(new RoundedRect(r, U(12))))
        {
            if (_viewBitmap != null) DrawImage(ctx, _viewBitmap, _viewSource, r);
            else DrawWaiting(ctx, r, "In attesa del fotogramma…");
        }
    }

    /// <summary>Legenda sopra il grafico (media piena, picco tenue, spazi colore) e, a destra, il valore sotto il puntatore.</summary>
    private void DrawLegendRow(DrawingContext ctx, (string Label, int Kind)[] items, string? detail = null)
    {
        double x = _vChart.Left, y = _vChart.Top;
        foreach (var (text, kind) in items)
        {
            var color = kind >= 10 ? GamutColors[kind - 10] : Ink(A(kind == 0 ? 245 : 120));
            double bar = Math.Max(2, U(3));
            ctx.DrawRectangle(B(color), null, new Rect(x, Math.Round(y + LineH(SmallPx) * .5 - bar / 2), U(22), bar), bar / 2, bar / 2);
            x += U(32);
            Say(ctx, text, SmallPx, Regular, A(185), x, y);
            x += Measure(text, SmallPx, Regular) + U(30);
        }
        if (detail != null)
        {
            double width = Math.Max(0, _vChart.Right - x);
            double px = Math.Min(SmallPx, SmallPx * width / Math.Max(1, Measure(detail, SmallPx, Regular)));
            if (px >= 10)
                Say(ctx, detail, px, Regular, A(230), _vChart.Right - Measure(detail, px, Regular), y);
            else
                SayIn(ctx, detail, 10, Regular, A(230), new Rect(_vChart.Left, y + LineH(SmallPx), _vChart.Width, U(24)));
        }
        _vPlot = new Rect(new Point(_vChart.Left, y + LegendH), new Point(_vChart.Right, Math.Max(y + LegendH + U(20), _vChart.Bottom)));
    }

    private static Pen Dashed(Color color, double thickness) => new(B(color), thickness, new DashStyle(new double[] { 4, 3 }, 0));

    private void DrawRightScale(DrawingContext ctx, Rect plot, double top, double topPq, double labelsLeft)
    {
        var guide = Dashed(Ink(A(36)), 1);
        foreach (double tick in NitTicks.Where(t => t < top).Append(top))
        {
            double y = YOf(plot, tick, topPq);
            if (tick < top && y - plot.Top < U(18)) continue;
            ctx.DrawLine(guide, new Point(plot.Left, y), new Point(plot.Right, y));
            Say(ctx, Nits(tick) + (tick == top ? " nit" : ""), SmallPx, Regular, A(130), labelsLeft, y - LineH(SmallPx) / 2);
        }
    }

    private void DrawChartPanel(DrawingContext ctx, HdrAnalyzer.Result? result)
    {
        double gutter = U(96);
        if (_liveView)
        {
            var live = _liveStats;
            if (live == null)
            {
                DrawWaiting(ctx, _vChart, _live == null ? "Preparo gli strumenti…" : "Misuro il fotogramma…");
                return;
            }
            double top = LiveTopNits(), topPq = HdrAnalyzer.NitsToPq(top);
            _vPlot = _vChart;
            switch (_liveChart)
            {
                case 0:
                {
                    var plot = new Rect(new Point(_vPlot.Left, _vPlot.Top), new Point(_vPlot.Right - gutter, _vPlot.Bottom));
                    if (_waveBitmap != null)
                    {
                        double shown = topPq * HdrAnalyzer.ScopeData.WaveLevels;
                        DrawImage(ctx, _waveBitmap, new Rect(0, HdrAnalyzer.ScopeData.WaveLevels - shown, HdrAnalyzer.ScopeData.WaveColumns, shown), plot);
                    }
                    DrawRightScale(ctx, plot, top, topPq, plot.Right + U(14));
                    break;
                }
                case 1:
                {
                    var plot = new Rect(new Point(_vPlot.Left, _vPlot.Top + LegendH), new Point(_vPlot.Right - gutter, _vPlot.Bottom));
                    double gap = U(34), each = (plot.Width - gap * 2) / 3;
                    double shown = topPq * HdrAnalyzer.ScopeData.WaveLevels;
                    for (int c = 0; c < 3; c++)
                    {
                        var part = new Rect(plot.Left + c * (each + gap), plot.Top, each, plot.Height);
                        ctx.DrawLine(new Pen(B(Ink(A(40))), 1), part.BottomLeft, part.BottomRight);
                        if (_paradeBitmap != null)
                            DrawImage(ctx, _paradeBitmap, new Rect(c * HdrAnalyzer.ScopeData.WaveColumns, HdrAnalyzer.ScopeData.WaveLevels - shown, HdrAnalyzer.ScopeData.WaveColumns, shown), part);
                        DrawChannelName(ctx, c, part.Center.X - Measure(ChannelNames[c], LabelPx, Semibold) / 2, _vPlot.Top);
                    }
                    DrawRightScale(ctx, plot, top, topPq, plot.Right + U(14));
                    break;
                }
                case 2:
                {
                    DrawLegendRow(ctx, new[] { ("Rec.709", 10), ("P3", 11), ("BT.2020", 12) });
                    DrawChromaPlot(ctx, ChromaArea(_vPlot), _chromaBitmap);
                    break;
                }
                case 3:
                {
                    double d = Math.Min(_vPlot.Width, _vPlot.Height) - U(40);
                    DrawVectorPlot(ctx, new Rect(_vPlot.Left + (_vPlot.Width - d) / 2, _vPlot.Top + U(20), d, d));
                    break;
                }
                case 4:
                    DrawFalseColorPlot(ctx, _vPlot);
                    break;
                default:
                {
                    DrawLegendRow(ctx, new[] { ("media", 0), ("picco", 1) });
                    var plot = new Rect(new Point(_vPlot.Left, _vPlot.Top), new Point(_vPlot.Right - gutter, _vPlot.Bottom - U(30)));
                    DrawRightScale(ctx, plot, top, topPq, plot.Right + U(14));
                    Say(ctx, "60 s fa", SmallPx, Regular, A(130), plot.Left, plot.Bottom + U(8));
                    Say(ctx, "ora", SmallPx, Regular, A(130), plot.Right - Measure("ora", SmallPx, Regular), plot.Bottom + U(8));
                    if (_history.Count >= 2)
                    {
                        var stamp = _history[^1].Stamp;
                        var peak = new List<Point>(); var average = new List<Point>();
                        foreach (var entry in _history)
                        {
                            double age = (stamp - entry.Stamp).TotalSeconds;
                            if (age > 60) continue;
                            double x = plot.Right - age / 60 * plot.Width;
                            peak.Add(new Point(x, YOf(plot, entry.Peak, topPq)));
                            average.Add(new Point(x, YOf(plot, entry.Average, topPq)));
                        }
                        DrawSoftCurve(ctx, plot, peak.ToArray(), White, false);
                        DrawSoftCurve(ctx, plot, average.ToArray(), White, true);
                    }
                    else SayIn(ctx, "Avvia il film: qui scorre l'ultimo minuto.", SmallPx, Regular, A(120), new Rect(plot.Left, plot.Top + plot.Height / 2 - U(10), plot.Width, U(24)));
                    break;
                }
            }
            return;
        }

        // I grafici compaiono finiti: riempiendosi a pezzi cambiavano scala e valori a ogni passo.
        if (result == null || result.Samples.Count == 0 || _running && !_exporting)
        {
            DrawWaiting(ctx, new Rect(64, 0, Math.Max(1, Bounds.Width - 128), Bounds.Height), "Analizzo il film", _running ? _progress : null);
            return;
        }
        switch (_filmChart)
        {
            case 0: DrawFilmTime(ctx, result, gutter); break;
            case 1: DrawFilmHistogram(ctx, result); break;
            case 2: DrawFilmChannels(ctx, result); break;
            default: DrawFilmColours(ctx, result); break;
        }
    }

    private const int White = -1;

    private static int Nearest(IReadOnlyList<HdrAnalyzer.Sample> samples, double seconds)
    {
        int nearest = 0;
        for (int i = 1; i < samples.Count; i++) if (Math.Abs(samples[i].Time - seconds) < Math.Abs(samples[nearest].Time - seconds)) nearest = i;
        return nearest;
    }

    /// <summary>Un valore per fotogramma ridotto a una curva morbida di ~110 punti: i campioni grezzi facevano un pettine.</summary>
    private static Point[] FilmCurve(HdrAnalyzer.Result result, Rect plot, double topPq, Func<HdrAnalyzer.Sample, double> nits)
    {
        var samples = result.Samples;
        int group = Math.Max(1, samples.Count / 110);
        double duration = Math.Max(1, result.Duration);
        var points = new List<Point>();
        for (int i = 0; i < samples.Count; i += group)
        {
            double sum = 0, time = 0; int n = 0;
            for (int k = Math.Max(0, i - group); k < Math.Min(samples.Count, i + group * 2); k++) { sum += HdrAnalyzer.NitsToPq(nits(samples[k])); time += samples[k].Time; n++; }
            points.Add(new Point(plot.Left + time / n / duration * plot.Width, plot.Bottom - Math.Clamp(sum / n / topPq, 0, 1) * plot.Height));
        }
        // La media di gruppo cade dentro i bordi: la curva arriva comunque da un capo all'altro del film.
        if (points.Count > 1) { points.Insert(0, new Point(plot.Left, points[0].Y)); points.Add(new Point(plot.Right, points[^1].Y)); }
        return points.ToArray();
    }

    /// <summary>Dove sta il film e, sotto il puntatore, il momento indicato.</summary>
    private void DrawFilmMarks(DrawingContext ctx, Rect plot, double duration, HdrAnalyzer.Sample? hover)
    {
        double now = PositionProvider != null ? Now() : 0;
        if (now > 0 && now <= duration && !_exporting)
        {
            double x = plot.Left + now / duration * plot.Width;
            ctx.DrawLine(new Pen(B(UiTheme.WithAlpha(UiTheme.Accent, (byte)A(230))), Math.Max(1.5, U(2))), new Point(x, plot.Top), new Point(x, plot.Bottom));
        }
        if (hover is { } sample)
        {
            double x = plot.Left + sample.Time / duration * plot.Width;
            ctx.DrawLine(new Pen(B(Ink(A(130))), 1), new Point(x, plot.Top), new Point(x, plot.Bottom));
        }
    }

    private HdrAnalyzer.Sample? HoverSample(HdrAnalyzer.Result result, Rect plot, double duration) =>
        plot.Contains(_mouse) && !_exporting && result.Samples.Count > 0 ? result.Samples[Nearest(result.Samples, (_mouse.X - plot.Left) / plot.Width * duration)] : null;

    private void DrawFilmTime(DrawingContext ctx, HdrAnalyzer.Result result, double gutter)
    {
        double duration = Math.Max(1, result.Duration);
        var plot = new Rect(new Point(_vChart.Left, _vChart.Top + LegendH), new Point(_vChart.Right - gutter, _vChart.Bottom - LineH(SmallPx) - U(10)));
        _vFilmPlot = plot;
        var hover = HoverSample(result, plot, duration);
        DrawLegendRow(ctx, new[] { ("media", 0), ("picco", 1) }, hover is { } s
            ? $"{Clock(s.Time)}    {L10n.T("Media")} {Nits(s.AverageNits)} nit    {L10n.T("Picco")} {Nits(s.PeakNits)} nit" : null);
        double top = AxisTopNits(), topPq = HdrAnalyzer.NitsToPq(top);
        DrawRightScale(ctx, plot, top, topPq, plot.Right + U(14));
        DrawTimeAxis(ctx, plot, duration);
        DrawSoftCurve(ctx, plot, FilmCurve(result, plot, topPq, x => x.PeakNits), White, false);
        DrawSoftCurve(ctx, plot, FilmCurve(result, plot, topPq, x => x.AverageNits), White, true);
        DrawFilmMarks(ctx, plot, duration, hover);
    }

    private void DrawTimeAxis(DrawingContext ctx, Rect plot, double duration)
    {
        double step = duration > 5400 ? 1800 : duration > 2400 ? 900 : duration > 600 ? 300 : duration > 120 ? 60 : 10;
        for (double t = 0; t < duration - step * .3; t += step)
        {
            string text = Clock(t);
            double x = plot.Left + t / duration * plot.Width, tw = Measure(text, SmallPx, Regular);
            Say(ctx, text, SmallPx, Regular, A(130), Math.Clamp(x - tw / 2, plot.Left, plot.Right - tw), plot.Bottom + U(8));
        }
    }

    private Color ChannelInk(int c, int alpha) => c == White ? Ink(A(alpha)) :
        Color.FromArgb((byte)Math.Clamp(A(alpha), 0, 255), (byte)(ParadeInk[c] >> 16), (byte)(ParadeInk[c] >> 8), (byte)ParadeInk[c]);

    private static readonly string[] ChannelLetters = { "R", "G", "B" };

    /// <summary>Curva morbida come nei grafici della musica, con l'area che sfuma verso il basso.</summary>
    private void DrawSoftCurve(DrawingContext ctx, Rect plot, Point[] points, int channel, bool area)
    {
        if (points.Length < 2) return;
        StreamGeometry Shape(bool closed)
        {
            var geo = new StreamGeometry();
            using var g = geo.Open();
            g.BeginFigure(closed ? new Point(points[0].X, plot.Bottom) : points[0], closed);
            if (closed) g.LineTo(points[0]);
            LibraryView.CurveThrough(g, points, 0.4);
            if (closed) g.LineTo(new Point(points[^1].X, plot.Bottom));
            g.EndFigure(closed);
            return geo;
        }
        using (ctx.PushClip(new Rect(plot.Left, plot.Top - 2, plot.Width, plot.Height + 2)))
        {
            if (area)
            {
                var fill = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, plot.Top, RelativeUnit.Absolute), EndPoint = new RelativePoint(0, plot.Bottom, RelativeUnit.Absolute),
                    GradientStops = { new GradientStop(ChannelInk(channel, 120), 0), new GradientStop(ChannelInk(channel, 6), 1) }
                };
                ctx.DrawGeometry(fill, null, Shape(true));
            }
            ctx.DrawGeometry(null, new Pen(B(ChannelInk(channel, area ? 240 : 105)), area ? Math.Max(1.5, U(2.2)) : Math.Max(1, U(1.4)), lineJoin: PenLineJoin.Round), Shape(false));
        }
    }

    /// <summary>I tre canali sul film intero: una fascia ciascuno sulla stessa scala.</summary>
    private void DrawFilmChannels(DrawingContext ctx, HdrAnalyzer.Result result)
    {
        _vFilmPlot = default;
        if (result.Channels is not { } channels) return;
        double duration = Math.Max(1, result.Duration), top = AxisTops.FirstOrDefault(v => v >= channels.PeakNits.Max() * 0.995, 10000), topPq = HdrAnalyzer.NitsToPq(top);
        double scaleW = U(96), gap = U(34), axisH = LineH(SmallPx) + U(10);
        var time = new Rect(new Point(_vChart.Left, _vChart.Top + LegendH), new Point(_vChart.Right - scaleW, _vChart.Bottom - axisH));
        double laneH = Math.Max(U(30), (time.Height - gap * 2) / 3);
        _vFilmPlot = time;
        var hover = HoverSample(result, time, duration);
        string? detail = null;
        if (hover is { } s)
            detail = Clock(s.Time) + "    " + string.Join("    ", Enumerable.Range(0, 3).Select(c =>
                $"{ChannelLetters[c]}  {Nits(s.ChannelAverage(c))} / {Nits(s.Channel(c))} nit"));
        DrawLegendRow(ctx, new[] { ("media", 0), ("picco", 1) }, detail);
        for (int c = 0; c < 3; c++)
        {
            int channel = c;
            var lane = new Rect(time.Left, time.Top + c * (laneH + gap), time.Width, laneH);
            ctx.DrawLine(new Pen(B(Ink(A(40))), 1), lane.BottomLeft, lane.BottomRight);
            ctx.DrawLine(Dashed(Ink(A(36)), 1), lane.TopLeft, lane.TopRight);
            Say(ctx, Nits(top) + " nit", SmallPx, Regular, A(140), lane.Right + U(14), lane.Top - LineH(SmallPx) / 2);
            DrawSoftCurve(ctx, lane, FilmCurve(result, lane, topPq, s => s.Channel(channel)), c, false);
            DrawSoftCurve(ctx, lane, FilmCurve(result, lane, topPq, s => s.ChannelAverage(channel)), c, true);
            DrawChannelName(ctx, c, lane.Left, lane.Top + U(6));
        }
        DrawTimeAxis(ctx, time, duration);
        DrawFilmMarks(ctx, time, duration, hover);
    }

    private static readonly string[] ChannelNames = { "Rosso", "Verde", "Blu" };

    private void DrawChannelName(DrawingContext ctx, int c, double x, double y) =>
        ctx.DrawText(Text(ChannelNames[c], LabelPx, Semibold, ChannelInk(c, 255)), new Point(x, y));

    /// <summary>Valore sopra, etichetta sotto. Il bordo destro delle cifre resta fermo.</summary>
    // La griglia dipende solo dalla finestra e dalle metriche della scheda.
    // Una cifra ha sempre lo stesso passo, anche con le cifre proporzionali di Inter.
    private void DrawCell(DrawingContext ctx, Rect cell, string label, string value, string unit, int channel)
    {
        double width = cell.Width * .90, cx = cell.Center.X;
        double labelPx = Math.Min(SmallPx, SmallPx * width / Math.Max(1, Measure(label, SmallPx, Regular)));
        var caption = Text(label, labelPx, Regular, channel == White ? Ink(A(165)) : ChannelInk(channel, 255));
        double bottom = cell.Top + LineH(MetricPx);
        ctx.DrawText(caption, new Point(cx - caption.Width / 2, bottom + U(7)));

        if (value.EndsWith('%')) { unit = "%"; value = value[..^1]; }
        // Dimensionamento sul formato massimo, mai sul campione corrente.
        // 5,4 em coprono anche il nero sotto soglia e il tempo del picco.
        double px = Math.Min(MetricPx, width / 5.4);
        double unitPx = Math.Min(SmallPx, px * .54);
        double gap = px * .16;
        double Step(char ch) => char.IsDigit(ch) ? px * .66 : Measure(ch.ToString(), px, Semibold);
        double right = cx;
        if (unit.Length == 0)
            right += value.Sum(Step) / 2;
        else
        {
            double anchor = label == "Nero" ? 1.45 : unit == "nit" ? 1.03 : .76;
            right += Math.Min(px * anchor, width / 2 - gap - Measure(unit, unitPx, Regular));
            Say(ctx, unit, unitPx, Regular, A(165), right + gap, bottom - LineH(unitPx) - px * .08);
        }

        using var clip = ctx.PushClip(cell);
        for (int i = value.Length - 1; i >= 0; i--)
        {
            double step = Step(value[i]);
            var glyph = Text(value[i].ToString(), px, Semibold, Ink(A(250)));
            ctx.DrawText(glyph, new Point(right - (step + glyph.Width) / 2, bottom - LineH(px)));
            right -= step;
        }
    }

    private static double ShareBetween(HdrAnalyzer.Result result, double from, double to)
    {
        var h = result.Histogram; double a = HdrAnalyzer.NitsToPq(from) * h.Length, b = to >= 10000 ? h.Length : HdrAnalyzer.NitsToPq(to) * h.Length, sum = 0;
        for (int i = 0; i < h.Length; i++) sum += h[i] * Math.Max(0, Math.Min(b, i + 1) - Math.Max(a, i));
        return sum;
    }

    private void DrawFilmHistogram(DrawingContext ctx, HdrAnalyzer.Result result)
    {
        var histogram = result.Histogram;
        int bins = histogram.Length;
        double top = AxisTopNits(), topPq = HdrAnalyzer.NitsToPq(top);
        var plot = new Rect(new Point(_vChart.Left, _vChart.Top + LegendH), new Point(_vChart.Right, _vChart.Bottom - LineH(SmallPx) - U(10)));
        double barWidth = plot.Width / (topPq * bins);
        _hoverBin = plot.Contains(_mouse) && !_exporting ? Math.Clamp((int)((_mouse.X - plot.Left) / barWidth), 0, bins - 1) : -1;
        string? detail = _hoverBin < 0 ? null :
            $"{Nits(HdrAnalyzer.PqToNits((double)_hoverBin / bins))}–{Nits(HdrAnalyzer.PqToNits((_hoverBin + 1.0) / bins))} nit    {Share(histogram[_hoverBin])}";
        DrawLegendRow(ctx, new[] { ("quantità di immagine a ogni luminosità", 0) }, detail);
        ctx.DrawLine(new Pen(B(Ink(A(50))), 1), plot.BottomLeft, plot.BottomRight);
        foreach (double tick in NitTicks.Where(t => t < top).Append(top))
        {
            double x = plot.Left + HdrAnalyzer.NitsToPq(tick) / topPq * plot.Width;
            string text = Nits(tick) + (tick == top ? " nit" : "");
            double tw = Measure(text, SmallPx, Regular);
            if (tick < top && x + tw / 2 > plot.Right - U(80)) continue;
            if (tick < top) ctx.DrawLine(Dashed(Ink(A(30)), 1), new Point(x, plot.Top), new Point(x, plot.Bottom));
            Say(ctx, text, SmallPx, Regular, A(140), Math.Clamp(x - tw / 2, plot.Left, plot.Right - tw), plot.Bottom + U(8));
        }
        int shown = Math.Min(bins, (int)Math.Ceiling(topPq * bins));
        var soft = new double[shown];
        for (int i = 0; i < shown; i++) soft[i] = Math.Sqrt((histogram[Math.Max(0, i - 1)] + 2 * histogram[i] + histogram[Math.Min(bins - 1, i + 1)]) / 4);
        double max = shown > 0 ? soft.Max() : 0;
        if (max <= 0) return;
        var line = new Point[shown];
        for (int i = 0; i < shown; i++) line[i] = new Point(plot.Left + i / (double)Math.Max(1, shown - 1) * plot.Width, plot.Bottom - soft[i] / max * plot.Height);
        DrawSoftCurve(ctx, plot, line, White, true);
        if (_hoverBin >= 0) ctx.DrawLine(new Pen(B(Ink(A(130))), 1), new Point(_mouse.X, plot.Top), new Point(_mouse.X, plot.Bottom));
    }

    private void DrawFilmColours(DrawingContext ctx, HdrAnalyzer.Result result)
    {
        if (!result.GamutMeasured)
        {
            DrawWaiting(ctx, _vChart, "Gamut non misurato per questo formato");
            return;
        }
        RenderFilmChroma(result.ChromaMap);
        DrawLegendRow(ctx, new[] { ("Rec.709", 10), ("P3", 11), ("BT.2020", 12) });
        DrawChromaPlot(ctx, ChromaArea(_vPlot), _filmChromaBitmap);
    }

    /// <summary>Il diagramma CIE piu' grande che sta nell'area, al centro.</summary>
    private static Rect ChromaArea(Rect area)
    {
        double ratio = HdrAnalyzer.ScopeData.ChromaMaxX / HdrAnalyzer.ScopeData.ChromaMaxY;
        double height = Math.Min(area.Height, area.Width / ratio), width = Math.Round(height * ratio);
        return new Rect(area.Left + (area.Width - width) / 2, area.Top, width, height);
    }

    private byte[]? _filmChromaMap;
    private WriteableBitmap? _filmChromaBitmap;

    /// <summary>I colori di tutto il film, nello stesso disegno della Cromaticita' dal vivo.</summary>
    private void RenderFilmChroma(byte[]? map)
    {
        if (map == _filmChromaMap) return;
        _filmChromaMap = map;
        const int n = HdrAnalyzer.ScopeData.ChromaSize;
        if (map == null || map.Length != n * n) { _filmChromaBitmap = null; return; }
        int[] colors = ChromaColors(), pixels = new int[n * n];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                int target = (n - 1 - y) * n + x;
                pixels[target] = Blend(colors[target], map[y * n + x] / 255.0);
            }
        Write(ref _filmChromaBitmap, n, n, pixels);
    }

    private void DrawChromaPlot(DrawingContext ctx, Rect plot, WriteableBitmap? cloud)
    {
        if (cloud != null) DrawImage(ctx, cloud, new Rect(cloud.Size), plot);
        Point At((float X, float Y) p) => new(plot.Left + p.X / HdrAnalyzer.ScopeData.ChromaMaxX * plot.Width, plot.Bottom - p.Y / HdrAnalyzer.ScopeData.ChromaMaxY * plot.Height);
        StreamGeometry Closed(IEnumerable<(float, float)> pts)
        {
            var list = pts.Select(At).ToList();
            var geo = new StreamGeometry();
            using var g = geo.Open();
            g.BeginFigure(list[0], false);
            foreach (var p in list.Skip(1)) g.LineTo(p);
            g.EndFigure(true);
            return geo;
        }
        ctx.DrawGeometry(null, new Pen(B(Ink(A(110))), Math.Max(1, U(1.2)), lineJoin: PenLineJoin.Round), Closed(SpectralLocus));
        for (int i = 0; i < GamutTriangles.Length; i++)
        {
            var c = GamutColors[i];
            ctx.DrawGeometry(null, new Pen(B(Color.FromArgb((byte)A(i == 0 ? 170 : 230), c.R, c.G, c.B)), Math.Max(1.2, U(i == 2 ? 2 : 1.6)), lineJoin: PenLineJoin.Round), Closed(GamutTriangles[i].Points));
        }
        ctx.DrawEllipse(null, new Pen(B(Ink(A(230))), Math.Max(1, U(1.4))), At((.3127f, .3290f)), U(4), U(4));
    }

    private void DrawVectorPlot(DrawingContext ctx, Rect circle)
    {
        var center = circle.Center;
        double radius = circle.Width / 2;
        if (_vectorBitmap != null)
            using (ctx.PushGeometryClip(new EllipseGeometry(circle)))
                DrawImage(ctx, _vectorBitmap, new Rect(_vectorBitmap.Size), circle);
        var line = new Pen(B(Ink(A(34))), 1);
        ctx.DrawEllipse(null, new Pen(B(Ink(A(90))), Math.Max(1, U(1.2))), center, radius, radius);
        ctx.DrawEllipse(null, line, center, radius / 2, radius / 2);
        ctx.DrawLine(line, new Point(center.X - radius, center.Y), new Point(center.X + radius, center.Y));
        ctx.DrawLine(line, new Point(center.X, center.Y - radius), new Point(center.X, center.Y + radius));
        const double kr = 0.2627, kb = 0.0593, kg = 1 - kr - kb;
        foreach (var (name, r, gg, b) in new[] { ("R", 1.0, 0.0, 0.0), ("Y", 1.0, 1.0, 0.0), ("G", 0.0, 1.0, 0.0), ("C", 0.0, 1.0, 1.0), ("B", 0.0, 0.0, 1.0), ("M", 1.0, 0.0, 1.0) })
        {
            double luma = kr * r + kg * gg + kb * b, cb = (b - luma) / (2 * (1 - kb)), cr = (r - luma) / (2 * (1 - kr));
            double length = Math.Max(1e-6, Math.Sqrt(cb * cb + cr * cr));
            double dx = cb / length, dy = -cr / length, tw = Measure(name, SmallPx, Regular);
            Say(ctx, name, SmallPx, Regular, A(150), center.X + dx * (radius + U(18)) - tw / 2, center.Y + dy * (radius + U(18)) - LineH(SmallPx) / 2);
        }
    }

    private void DrawFalseColorPlot(DrawingContext ctx, Rect area)
    {
        var bands = HdrAnalyzer.FalseColorBands;
        double legendH = BandsH;
        var picture = new Rect(area.Left, area.Top, area.Width, Math.Max(10, area.Height - legendH));
        if (_pictureBitmap != null)
        {
            double aspect = _pictureSource.Width / Math.Max(1, _pictureSource.Height);
            double w = picture.Width, h = w / aspect;
            if (h > picture.Height) { h = picture.Height; w = h * aspect; }
            var target = new Rect(picture.Left + (picture.Width - w) / 2, picture.Top + (picture.Height - h) / 2, w, h);
            using (ctx.PushClip(new RoundedRect(target, U(10)))) DrawImage(ctx, _pictureBitmap, _pictureSource, target);
        }
        double x = area.Left, y = area.Bottom - LineH(SmallPx);
        for (int i = 1; i < bands.Length; i++)
        {
            string text = Nits(bands[i].FromNits);
            double tw = Measure(text, SmallPx, Regular);
            uint argb = bands[i].Argb;
            ctx.FillRectangle(B(Color.FromArgb((byte)A(255), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb)), new Rect(x, y + LineH(SmallPx) * .45 - U(2), U(16), Math.Max(3, U(5))));
            Say(ctx, text, SmallPx, Regular, A(150), x + U(22), y);
            x += U(22) + tw + U(22);
            if (x > area.Right - U(60)) break;
        }
    }

    private int _hoverBin = -1;

    // Il puntatore aggiorna la legenda, lasciando visibili le misure dell'intero film.
    private void DrawNumbers(DrawingContext ctx, HdrAnalyzer.Result? result)
    {
        if (!_liveView && _running && !_exporting) return;
        var numbers = new List<(string Label, string Value, string Unit, int Channel)>();
        void Add(string label, string value, string unit = "", int channel = White) => numbers.Add((label, value, unit, channel));
        void Channels(Func<int, double> peak, Func<int, double> average, HdrAnalyzer.ChannelStats? limit)
        {
            for (int c = 0; c < 3; c++) Add("Picco " + ChannelLetters[c], Nits(peak(c)), "nit", c);
            for (int c = 0; c < 3; c++) Add("Media " + ChannelLetters[c], Nits(average(c)), "nit", c);
            if (limit?.LimitNits != null) for (int c = 0; c < 3; c++) Add("Al limite " + ChannelLetters[c], Share(limit.Clipped[c]), "", c);
        }
        string Stops(double peak, double black) => DynamicRangeStops(peak, black).ToString("0.0", CultureInfo.CurrentCulture);
        if (_liveView)
        {
            if (_liveStats is not { } live) return;
            if (_liveChart == 1) { if (live.Channels is { } now) Channels(c => now.PeakNits[c], c => now.AverageNits[c], now); }
            else
            {
                Add("Picco", Nits(live.PeakNits), "nit");
                Add("Media", Nits(live.AverageNits), "nit");
                Add("Mediana", Nits(live.MedianNits), "nit");
                Add("Nero", Black(live.BlackNits), "nit");
                Add("Gamma dinamica", Stops(live.PeakNits, live.BlackNits), "stop");
                if (live.GamutMeasured || _result?.Primaries == "BT.2020")
                    Add("Oltre Rec.709", live.GamutMeasured ? Share(1 - live.GamutRec709) : "—");
                if (_result?.DeclaredMaxCll is int cll) Add("MaxCLL", Nits(cll), "nit");
            }
        }
        else if (result != null && result.Samples.Count > 0)
        {
            switch (_filmChart)
            {
                case 0:
                    Add("Picco", Nits(result.MeasuredPeakNits), "nit");
                    Add("Media", Nits(result.OverallAverageNits), "nit");
                    Add("Mediana", Nits(result.MedianNits), "nit");
                    Add("Nero", Black(result.BlackNits), "nit");
                    Add("Gamma dinamica", Stops(result.MeasuredPeakNits, result.BlackNits), "stop");
                    Add("Minuto del picco", Clock(result.MeasuredPeakTime));
                    if (result.DeclaredMaxCll is int cll) Add("MaxCLL", Nits(cll), "nit");
                    break;
                case 1:
                    Add("0–1 nit", Share(ShareBetween(result, 0, 1)));
                    Add("1–10 nit", Share(ShareBetween(result, 1, 10)));
                    Add("10–100 nit", Share(ShareBetween(result, 10, 100)));
                    if (result.IsHdr) { Add("100–1000 nit", Share(ShareBetween(result, 100, 1000))); Add("Oltre 1000 nit", Share(ShareBetween(result, 1000, 10000))); }
                    break;
                case 2 when result.Channels is { } channels:
                    Channels(c => channels.PeakNits[c], c => channels.AverageNits[c], channels);
                    break;
                case 3 when result.GamutMeasured:
                    Add("Rec.709", Share(result.GamutRec709)); Add("P3", Share(result.GamutP3)); Add("BT.2020", Share(result.GamutRec2020));
                    break;
            }
        }
        if (numbers.Count == 0) return;
        double column = _vNumbers.Width / numbers.Count, left = _vNumbers.Left;
        for (int i = 0; i < numbers.Count; i++)
            DrawCell(ctx, new Rect(left + i * column, _vNumbers.Top, column, _vNumbers.Height), numbers[i].Label, numbers[i].Value, numbers[i].Unit, numbers[i].Channel);
    }

    private void DrawTimeline(DrawingContext ctx)
    {
        double duration = Duration();
        if (duration <= 0) return;
        double now = Math.Clamp(Now(), 0, duration);
        // Play / pausa.
        var c = _vPlay.Center;
        bool hotPlay = _vPlay.Contains(_mouse);
        var ink = B(Ink(A(hotPlay ? 255 : 210)));
        double s = U(9);
        if (Playing())
        {
            ctx.FillRectangle(ink, new Rect(c.X - s * .8, c.Y - s, s * .55, s * 2), (float)U(1.5));
            ctx.FillRectangle(ink, new Rect(c.X + s * .25, c.Y - s, s * .55, s * 2), (float)U(1.5));
        }
        else
        {
            var geo = new StreamGeometry();
            using (var g = geo.Open()) { g.BeginFigure(new Point(c.X - s * .7, c.Y - s), true); g.LineTo(new Point(c.X + s, c.Y)); g.LineTo(new Point(c.X - s * .7, c.Y + s)); g.EndFigure(true); }
            ctx.DrawGeometry(ink, null, geo);
        }
        double mid = _vTimeRow.Top + _vTimeRow.Height / 2;
        string left = Clock(now), right = Clock(duration);
        Say(ctx, left, SmallPx, Regular, A(170), _vPlay.Right + U(14), mid - LineH(SmallPx) / 2);
        Say(ctx, right, SmallPx, Regular, A(170), _vTimeline.Right + U(18), mid - LineH(SmallPx) / 2);
        bool hot = _vTimeline.Inflate(new Thickness(0, U(6))).Contains(_mouse) || _dragging;
        double thick = hot ? Math.Max(4, U(6)) : Math.Max(2, U(3));
        var track = new Rect(_vTimeline.Left, mid - thick / 2, _vTimeline.Width, thick);
        ctx.FillRectangle(B(Ink(A(45))), track, (float)(thick / 2));
        double fillW = track.Width * now / duration;
        ctx.FillRectangle(hot ? B(UiTheme.WithAlpha(UiTheme.Accent, (byte)A(255))) : B(Ink(A(230))), new Rect(track.X, track.Y, fillW, thick), (float)(thick / 2));
        if (hot) ctx.DrawEllipse(B(Ink(A(255))), null, new Point(track.X + fillW, mid), U(8), U(8));
    }

    // ------------------------------------------------------------------ input

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        _mouse = e.GetPosition(this);
        if (_dragging) { _dragSeconds = SecondsAt(_mouse.X); }
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); _mouse = new Point(-1, -1); InvalidateVisual(); }

    private double SecondsAt(double x) => Math.Clamp((x - _vTimeline.Left) / Math.Max(1, _vTimeline.Width), 0, 1) * Duration();

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var p = e.GetPosition(this);
        _mouse = p;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        e.Handled = true;
        if (_vClose.Contains(p)) { Close(); return; }
        if (_vExport.Width > 0 && _vExport.Inflate(U(6)).Contains(p)) { Export(); return; }
        if (CanPick && _vChartPicker.Contains(p))
        {
            var names = _liveView ? LiveCharts : FilmCharts;
            int current = _liveView ? _liveChart : _filmChart;
            var entries = names.Select((n, i) => (MenuEntry)new MenuEntry(n, null, () => SetChart(i)) { Checked = i == current }).ToList();
            MenuRequested?.Invoke(entries, new Point(_vChartPicker.Left, _vChartPicker.Bottom + U(6)));
            return;
        }
        if (CanPick && _vFpsPicker.Width > 0 && _vFpsPicker.Contains(p))
        {
            var entries = FpsChoices.Select(fps => (MenuEntry)new MenuEntry(FpsLabel(fps), null, () => SetLiveFps(fps)) { Checked = _liveFps == fps }).ToList();
            MenuRequested?.Invoke(entries, new Point(_vFpsPicker.Left, _vFpsPicker.Bottom + U(6)));
            return;
        }
        if (CanPick && PositionProvider != null && _vModePicker.Contains(p))
        {
            var entries = new List<MenuEntry>
            {
                new("Tempo reale", null, () => SetMode(true)) { Checked = _liveView },
                new("Film intero", null, () => SetMode(false)) { Checked = !_liveView },
            };
            MenuRequested?.Invoke(entries, new Point(_vModePicker.Left, _vModePicker.Bottom + U(6)));
            return;
        }
        if (PositionProvider != null && _vPlay.Contains(p)) { TogglePlay?.Invoke(); InvalidateVisual(); return; }
        if (PositionProvider != null && _vTimeline.Inflate(new Thickness(0, U(10))).Contains(p))
        {
            _dragging = true; _dragSeconds = SecondsAt(p.X);
            e.Pointer.Capture(this);
            InvalidateVisual();
            return;
        }
        // Clic sul grafico del film intero: si va a quel punto del film.
        if (!_liveView && (_filmChart is 0 or 2) && PositionProvider != null && !_running && _vFilmPlot.Contains(p) && _result is { Duration: > 0 } r)
            Seek?.Invoke((p.X - _vFilmPlot.Left) / _vFilmPlot.Width * r.Duration);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_dragging) return;
        _dragging = false;
        double target = _dragSeconds;
        _dragSeconds = double.NaN;
        e.Pointer.Capture(null);
        if (!double.IsNaN(target)) Seek?.Invoke(target);
        _liveRequested = double.NaN;
        InvalidateVisual();
    }

    public void HandleKey(KeyEventArgs e)
    {
        e.Handled = true;
        switch (e.Key)
        {
            case Key.Escape: Close(); break;
            case Key.Space: TogglePlay?.Invoke(); break;
            case Key.Tab: if (PositionProvider != null && CanPick) SetMode(!_liveView); break;
            case Key.Left: case Key.Right:
                if (PositionProvider != null) Seek?.Invoke(Math.Max(0, Now() + (e.Key == Key.Left ? -5 : 5)));
                else if (CanPick) SetChart(((_liveView ? _liveChart : _filmChart) + (e.Key == Key.Left ? -1 : 1) + (_liveView ? LiveCharts.Length : FilmCharts.Length)) % (_liveView ? LiveCharts.Length : FilmCharts.Length));
                break;
            case Key.Up: case Key.Down:
                if (CanPick)
                {
                    int n = _liveView ? LiveCharts.Length : FilmCharts.Length;
                    SetChart(((_liveView ? _liveChart : _filmChart) + (e.Key == Key.Up ? -1 : 1) + n) % n);
                }
                break;
            default: e.Handled = false; break;
        }
    }

    // ------------------------------------------------------------------ esportazione

    private static string SafeFileName(string text)
    {
        foreach (char c in Path.GetInvalidFileNameChars()) text = text.Replace(c, ' ');
        return text.Replace(':', ' ').Trim();
    }

    private async void Export()
    {
        var result = _result;
        if (result == null || !CanExport) return;
        var top = TopLevel.GetTopLevel(this);
        if (top == null) return;
        try
        {
            var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Esporta l'analisi HDR",
                SuggestedFileName = SafeFileName(_title) + " - analisi HDR",
                DefaultExtension = "html",
                ShowOverwritePrompt = true,
                FileTypeChoices = new[]
                {
                    new FilePickerFileType("Rapporto con grafici") { Patterns = new[] { "*.html" } },
                    new FilePickerFileType("Immagine della vista") { Patterns = new[] { "*.png" } },
                    new FilePickerFileType("Campioni") { Patterns = new[] { "*.csv" } },
                    new FilePickerFileType("Tutte le misure") { Patterns = new[] { "*.json" } },
                }
            });
            if (file?.TryGetLocalPath() is not { } path) return;
            ExportTo(path);
        }
        catch (Exception ex)
        {
            _exportNote = "Non sono riuscito a salvare il file: " + ex.Message;
            _exportNoteAt = DateTime.UtcNow;
            InvalidateVisual();
        }
    }

    /// <summary>Scrive l'esportazione nel formato dell'estensione (html, png, csv, json).</summary>
    public void ExportTo(string path)
    {
        var result = _result;
        if (result == null) return;
        try
        {
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".png": File.WriteAllBytes(path, CapturePng(_liveView, _liveView ? _liveChart : _filmChart)); break;
                case ".csv": File.WriteAllText(path, BuildCsv(result), new UTF8Encoding(true)); break;
                case ".json": File.WriteAllText(path, BuildJson(result), new UTF8Encoding(false)); break;
                default: File.WriteAllText(path, BuildHtml(result), new UTF8Encoding(false)); break;
            }
            _exportNote = "Salvato in " + path;
        }
        catch (Exception ex) { _exportNote = "Non sono riuscito a salvare il file: " + ex.Message; }
        _exportNoteAt = DateTime.UtcNow;
        InvalidateVisual();
    }

    /// <summary>La vista disegnata in un'immagine (senza menu, X e timeline), alla densita' dello schermo.</summary>
    private byte[] CapturePng(bool live, int chart)
    {
        bool view = _liveView; int liveChart = _liveChart, filmChart = _filmChart;
        _exporting = true; _liveView = live;
        if (live) _liveChart = chart; else _filmChart = chart;
        if (live) RenderScopes();
        try
        {
            double scale = Math.Max(1, TopLevel.GetTopLevel(this)?.RenderScaling ?? 2);
            var size = new PixelSize((int)Math.Ceiling(Bounds.Width * scale), (int)Math.Ceiling(Bounds.Height * scale));
            using var rtb = new RenderTargetBitmap(size, new Vector(96, 96));
            using (var ctx = rtb.CreateDrawingContext())
            using (ctx.PushTransform(Matrix.CreateScale(scale, scale)))
                Render(ctx);
            using var ms = new MemoryStream();
            rtb.Save(ms);
            return ms.ToArray();
        }
        finally
        {
            _exporting = false; _liveView = view; _liveChart = liveChart; _filmChart = filmChart;
            if (_liveView) RenderScopes();
        }
    }

    private static string Number(double value, string format = "0.####") => value.ToString(format, CultureInfo.InvariantCulture);

    private static string BuildCsv(HdrAnalyzer.Result result)
    {
        var text = new StringBuilder("time_s,time,peak_nits,average_nits,red_peak_nits,green_peak_nits,blue_peak_nits\r\n");
        foreach (var sample in result.Samples)
            text.Append(Number(sample.Time, "0.###")).Append(',').Append(Clock(sample.Time)).Append(',')
                .Append(Number(sample.PeakNits, "0.##")).Append(',').Append(Number(sample.AverageNits, "0.###"))
                .Append(',').Append(Number(sample.RedNits, "0.##")).Append(',').Append(Number(sample.GreenNits, "0.##")).Append(',').Append(Number(sample.BlueNits, "0.##")).Append("\r\n");
        return text.ToString();
    }

    private string BuildJson(HdrAnalyzer.Result result)
    {
        result = result.Snapshot(); result.ChromaMap = null; // serve solo al disegno
        var export = new Dictionary<string, object?>
        {
            ["title"] = _title,
            ["file"] = Path.GetFileName(_path),
            ["exported"] = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
            ["analysisComplete"] = !_running,
            ["film"] = result,
            ["currentFrame"] = _liveStats
        };
        return JsonSerializer.Serialize(export, new JsonSerializerOptions { WriteIndented = true });
    }

    private string BuildHtml(HdrAnalyzer.Result result)
    {
        static string E(string text) => WebUtility.HtmlEncode(text);
        static string Png(byte[] png) => "data:image/png;base64," + Convert.ToBase64String(png);
        string none = "—";
        var html = new StringBuilder();
        html.Append("<!doctype html><html lang=\"it\"><head><meta charset=\"utf-8\"><title>").Append(E("Analisi HDR – " + _title)).Append("</title><style>")
            .Append("body{font-family:-apple-system,system-ui,sans-serif;background:#0b1118;color:#e8ecf0;margin:32px auto;max-width:1220px;padding:0 20px}")
            .Append("h1{font-size:24px;margin:0 0 4px}h2{font-size:15px;margin:34px 0 10px}p.sub{color:#93a0ae;margin:0 0 6px}")
            .Append("table{border-collapse:collapse;font-size:13px}td,th{padding:5px 22px 5px 0;text-align:left;border-bottom:1px solid #1b2530}th{color:#93a0ae;font-weight:600}")
            .Append("td.n{text-align:right;font-variant-numeric:tabular-nums}img{max-width:100%;border-radius:12px;display:block}")
            .Append("details{margin-top:8px}summary{cursor:pointer;color:#93a0ae}.grid{display:grid;grid-template-columns:1fr 1fr;gap:0 48px}</style></head><body>");
        html.Append("<h1>Analisi HDR</h1><p class=\"sub\">").Append(E(_title)).Append("</p><p class=\"sub\">")
            .Append(E(Path.GetFileName(_path))).Append(" · ").Append(E(FormatLine(result))).Append("</p><p class=\"sub\">")
            .Append(E(DateTime.Now.ToString("g", CultureInfo.CurrentCulture)))
            .Append(_running ? E(" · " + string.Format(CultureInfo.CurrentCulture, "analisi ancora in corso ({0}%)", (int)Math.Round(_progress * 100))) : "").Append("</p>");

        void Table(string heading, IEnumerable<(string Name, string Value)> rows)
        {
            html.Append("<div><h2>").Append(E(heading)).Append("</h2><table>");
            foreach (var (name, value) in rows) html.Append("<tr><th>").Append(E(name)).Append("</th><td>").Append(E(value)).Append("</td></tr>");
            html.Append("</table></div>");
        }

        html.Append("<div class=\"grid\">");
        Table("Dichiarato dal file", new[]
        {
            ("MaxCLL", result.DeclaredMaxCll is int cll ? Nits(cll) + " nit" : none),
            ("MaxFALL", result.DeclaredMaxFall is int fall ? Nits(fall) + " nit" : none),
            ("Schermo di mastering, massimo", result.MasteringMaxNits is double max ? Nits(max) + " nit" : none),
            ("Schermo di mastering, nero", result.MasteringMinNits is double min ? min.ToString("0.####", CultureInfo.CurrentCulture) + " nit" : none),
            ("Dolby Vision", result.DolbyVisionProfile is int profile ? "profilo " + profile + (result.DolbyVisionCompatibility is int compat and > 0 ? "." + compat : "") : none),
            ("HDR10+", result.Hdr10Plus ? "sì" : "no"),
            ("Immagine", result.Width + "×" + result.Height + (result.BitDepth > 0 ? ", " + result.BitDepth + " bit" : "") + (result.Primaries.Length > 0 ? ", " + result.Primaries : "")),
            ("Durata", Clock(result.Duration))
        });
        if (result.Samples.Count > 0)
            Table(string.Format(CultureInfo.CurrentCulture, "Misurato sul film ({0} fotogrammi)", result.Samples.Count), new[]
            {
                ("Picco (99,99° percentile)", Nits(result.MeasuredPeakNits) + " nit, a " + Clock(result.MeasuredPeakTime)),
                ("Massimo assoluto", Nits(result.MeasuredMaxNits) + " nit, a " + Clock(result.MeasuredMaxTime)),
                ("Picco tipico di un fotogramma", Nits(result.MedianPeakNits) + " nit"),
                ("Media più alta di un fotogramma", Nits(result.MeasuredMaxAverageNits) + " nit"),
                ("Media dell'intero film", Nits(result.OverallAverageNits) + " nit"),
                ("Luminanza media (Y)", Nits(result.LuminanceAverageNits) + " nit"),
                ("Mediana / 90° / 99° percentile", Nits(result.MedianNits) + " / " + Nits(result.P90Nits) + " / " + Nits(result.P99Nits) + " nit"),
                ("Nero (0,1° percentile)", Black(result.BlackNits) + " nit"),
                ("Gamma dinamica", DynamicRangeStops(result.MeasuredPeakNits, result.BlackNits).ToString("0.0", CultureInfo.CurrentCulture) + " stop"),
                ("Sopra 100 / 400 / 1000 nit", Share(result.ShareAbove100) + " / " + Share(result.ShareAbove400) + " / " + Share(result.ShareAbove1000)),
                ("Colori: Rec.709 / P3 / BT.2020", result.GamutMeasured ? Share(result.GamutRec709) + " / " + Share(result.GamutP3) + " / " + Share(result.GamutRec2020) : none),
                ("Picco di R / G / B", result.Channels is { } rgb ? string.Join(" / ", rgb.PeakNits.Select(n => Nits(n))) + " nit" : none),
                ("Media di R / G / B", result.Channels is { } mean ? string.Join(" / ", mean.AverageNits.Select(n => Nits(n))) + " nit" : none),
                ("R / G / B al limite", result.Channels is { LimitNits: double limit } clip ? string.Join(" / ", clip.Clipped.Select(Share)) + " (" + Nits(limit) + " nit)" : none),
                ("Area attiva", result.ActiveWidth > 0 ? result.ActiveWidth + "×" + result.ActiveHeight + " (" + (result.ActiveWidth / (double)Math.Max(1, result.ActiveHeight)).ToString("0.00", CultureInfo.CurrentCulture) + ":1)" : none)
            });
        html.Append("</div>");

        if (result.Samples.Count > 0)
            for (int chart = 0; chart < FilmCharts.Length; chart++)
                html.Append("<h2>").Append(E(FilmCharts[chart])).Append("</h2><img alt=\"\" src=\"").Append(Png(CapturePng(false, chart))).Append("\">");
        if (_liveStats is { } live && _live != null)
            for (int chart = 0; chart < LiveCharts.Length - 1; chart++)
                html.Append("<h2>").Append(E(LiveCharts[chart] + " · fotogramma a " + Clock(live.Time))).Append("</h2><img alt=\"\" src=\"").Append(Png(CapturePng(true, chart))).Append("\">");

        if (result.Samples.Count > 0)
        {
            html.Append("<h2>Campioni</h2><details><summary>").Append(E(string.Format(CultureInfo.CurrentCulture, "{0} fotogrammi: tempo, picco e media", result.Samples.Count)))
                .Append("</summary><table><tr><th>Tempo</th><th>Picco (nit)</th><th>Media (nit)</th></tr>");
            foreach (var sample in result.Samples)
                html.Append("<tr><td>").Append(Clock(sample.Time)).Append("</td><td class=\"n\">").Append(E(Nits(sample.PeakNits))).Append("</td><td class=\"n\">")
                    .Append(E(Nits(sample.AverageNits))).Append("</td></tr>");
            html.Append("</table></details>");
            html.Append("<h2>Distribuzione della luminosità</h2><details><summary>Quanta parte dell'immagine cade in ogni fascia</summary><table><tr><th>nit</th><th>%</th></tr>");
            for (int i = 0; i < result.Histogram.Length; i++)
            {
                if (result.Histogram[i] <= 0) continue;
                double from = HdrAnalyzer.PqToNits(i / (double)result.Histogram.Length), to = HdrAnalyzer.PqToNits((i + 1) / (double)result.Histogram.Length);
                html.Append("<tr><td>").Append(E(Nits(from) + " – " + Nits(to))).Append("</td><td class=\"n\">")
                    .Append((result.Histogram[i] * 100).ToString("0.0000", CultureInfo.CurrentCulture)).Append("</td></tr>");
            }
            html.Append("</table></details>");
        }
        html.Append("</body></html>");
        return html.ToString();
    }
}
