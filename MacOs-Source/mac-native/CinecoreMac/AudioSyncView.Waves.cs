using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CinecorePlayer2025.Utilities;
using Cinecore.AudioVideoSync;

namespace CinecoreMac;

/// <summary>
/// Le due tracce come onde, una sotto l'altra, attorno al punto del film che si sta guardando: quella di riferimento e
/// quella da allineare, che si trascina finche' i colpi combaciano. Scorrono con il film; lo sfondo e' quello della musica
/// con i colori del film.
/// </summary>
internal sealed partial class AudioSyncView
{
    private static readonly Color WaveRef = Color.FromRgb(236, 238, 242), WaveTarget = Color.FromRgb(255, 170, 72);
    private const double Visible = 14, Rate = 50, Chunk = 120;

    /// <summary>Livelli (50 al secondo) di un tratto di traccia, dal suo tempo <see cref="Start"/>.</summary>
    private sealed class Wave
    {
        public string Key = "";
        public double Start = -1e9, Length;
        public float[] Levels = Array.Empty<float>();
        public bool Loading;
        public double FailedAt = -1e9;
    }
    private readonly Wave _refWave = new(), _targetWave = new();
    private CancellationTokenSource _waveCancel = new();

    public Func<bool>? Playing;
    private FrameTimer? _waveTimer;
    private double _shownAt = -1;
    private long _shownStamp;
    private WriteableBitmap? _back;
    private bool _waveDrag;
    private double _dragX;
    private int _dragDelay;
    private Rect _laneTarget;
    private double _pxPerSecond = 1;

    private void StartWaves(string? backdrop)
    {
        _waveCancel.Cancel(); _waveCancel = new();
        foreach (var wave in new[] { _refWave, _targetWave }) { wave.Key = ""; wave.Levels = Array.Empty<float>(); wave.Start = -1e9; wave.Loading = false; wave.FailedAt = -1e9; }
        _shownAt = -1; _waveDrag = false;
        var ct = _waveCancel.Token;
        double aspect = Bounds.Height > 0 ? Bounds.Width / Bounds.Height : 16 / 9.0;
        _ = Task.Run(() =>
        {
            float[]? seed = null;
            try { if (backdrop != null && File.Exists(backdrop)) seed = LibraryView.ReadSeed(backdrop, 48); } catch { }
            var built = LibraryView.BuildMusicBackground(seed, 48, aspect);
            Dispatcher.UIThread.Post(() => { if (ct.IsCancellationRequested) { built.Dispose(); return; } _back?.Dispose(); _back = built; InvalidateVisual(); });
        });
        _waveTimer ??= new FrameTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) => WaveTick());
        _waveTimer.Start();
    }

    private void StopWaves() { _waveTimer?.Stop(); _waveCancel.Cancel(); _waveDrag = false; }

    /// <summary>La posizione del film arriva a scatti: fra uno e l'altro avanza con l'orologio.</summary>
    private void WaveTick()
    {
        if (!IsVisible) { _waveTimer?.Stop(); return; }
        double now = PositionProvider?.Invoke() ?? 0;
        long stamp = Stopwatch.GetTimestamp();
        double passed = _shownStamp == 0 ? 0 : Math.Min(.1, Stopwatch.GetElapsedTime(_shownStamp, stamp).TotalSeconds);
        _shownStamp = stamp;
        bool playing = Playing?.Invoke() ?? false;
        double before = _shownAt;
        if (_shownAt < 0 || Math.Abs(now - _shownAt) > 1.5) _shownAt = now;
        else _shownAt += (playing ? passed : 0) + (now - _shownAt) * (1 - Math.Exp(-passed * 2));
        if (_waveDrag || Math.Abs(_shownAt - before) > 1e-4) InvalidateVisual();
    }

    private int DelayHere() => new ExternalAudioBinding(null, _delay, CurveTimes: _curveTimes, CurveOffsets: _curveOffsets).DelayAt(Math.Max(0, _shownAt));

    private void DrawBackground(DrawingContext ctx, Rect page)
    {
        ctx.FillRectangle(B(Color.FromRgb(18, 20, 26)), page);
        if (_back is { } back)
            using (ctx.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
                ctx.DrawImage(back, new Rect(back.Size), page);
    }

    private void DrawWaves(DrawingContext ctx, Rect area, double u)
    {
        double at = Math.Max(0, _shownAt), half = Visible / 2, delay = DelayHere() / 1000.0;
        _pxPerSecond = area.Width / Visible;
        double gap = 18 * u, lane = (area.Height - gap) / 2;
        var first = new Rect(area.X, area.Y, area.Width, lane);
        _laneTarget = new Rect(area.X, first.Bottom + gap, area.Width, lane);
        string target = _external ?? _source; int ordinal = _external != null ? _externalTarget : _target;
        Ensure(_refWave, _source, _reference, at - half, at + half);
        Ensure(_targetWave, target, ordinal, at - delay - half, at - delay + half);
        DrawWave(ctx, first, _refWave, at, WaveRef, u);
        DrawWave(ctx, _laneTarget, _targetWave, at - delay, WaveTarget, u);
        // Il punto che si sente adesso, lungo le due onde.
        double cx = Math.Round(area.Center.X) + .5;
        ctx.DrawLine(new Pen(B(Color.FromArgb(150, 255, 255, 255)), Math.Max(1, 1.4 * u)), new Point(cx, area.Y), new Point(cx, area.Bottom));
        _zones.Track(_laneTarget);
        if (_job is not { Done: false }) _hits.Add((_laneTarget, "wave"));
    }

    private static void DrawWave(DrawingContext ctx, Rect lane, Wave wave, double centre, Color color, double u)
    {
        double mid = lane.Center.Y, tall = lane.Height / 2;
        ctx.FillRectangle(new SolidColorBrush(Color.FromArgb(38, color.R, color.G, color.B)), new Rect(lane.X, mid - .5, lane.Width, 1));
        var levels = wave.Levels;
        if (levels.Length < 4) return;
        // Un punto per livello, sempre negli stessi istanti: scorrendo, la forma non tremola.
        double step = lane.Width / Visible / Rate;
        int from = (int)Math.Floor((centre - Visible / 2 - wave.Start) * Rate) - 1, to = (int)Math.Ceiling((centre + Visible / 2 - wave.Start) * Rate) + 1;
        from = Math.Max(0, from); to = Math.Min(levels.Length - 1, to);
        if (to - from < 2) return;
        double X(int i) => lane.Center.X + (wave.Start + i / Rate - centre) * lane.Width / Visible;
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(new Point(X(from), mid), true);
            for (int i = from; i <= to; i++) g.LineTo(new Point(X(i), mid - Math.Max(.6, levels[i] * tall)));
            for (int i = to; i >= from; i--) g.LineTo(new Point(X(i), mid + Math.Max(.6, levels[i] * tall)));
            g.EndFigure(true);
        }
        IBrush Fade(byte alpha) => new LinearGradientBrush
        {
            StartPoint = new RelativePoint(lane.X, 0, RelativeUnit.Absolute), EndPoint = new RelativePoint(lane.Right, 0, RelativeUnit.Absolute),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 0), new GradientStop(Color.FromArgb(alpha, color.R, color.G, color.B), .12),
                new GradientStop(Color.FromArgb(alpha, color.R, color.G, color.B), .88), new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 1)
            }
        };
        using (ctx.PushClip(lane)) ctx.DrawGeometry(Fade(225), null, geo);
    }

    /// <summary>Tiene pronto il tratto che si vede, con un po' di margine; un tratto nuovo si legge in disparte.</summary>
    private void Ensure(Wave wave, string path, int ordinal, double from, double to)
    {
        if (!Readable || path.Length == 0) return;
        string key = path + "|" + ordinal;
        if (wave.Key != key) { wave.Key = key; wave.Levels = Array.Empty<float>(); wave.Start = -1e9; wave.Loading = false; wave.FailedAt = -1e9; }
        bool covered = from >= wave.Start - .1 && Math.Min(to + 10, Math.Max(to, _duration)) <= wave.Start + wave.Length || Math.Max(0, from) >= wave.Start - .1 && to + 10 <= wave.Start + wave.Length;
        if (covered || wave.Loading || Environment.TickCount64 - wave.FailedAt < 4000 || _waveDrag && wave.Levels.Length > 0 && to > wave.Start && from < wave.Start + wave.Length) return;
        wave.Loading = true;
        double start = Math.Max(0, from - Chunk / 4);
        var ct = _waveCancel.Token;
        _ = Task.Run(async () =>
        {
            float[]? levels = null;
            try { levels = await ReadLevels(path, ordinal, start, Chunk, ct); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Console.Error.WriteLine("[AUDIOSYNC] onda non letta: " + ex.GetType().Name); }
            Dispatcher.UIThread.Post(() =>
            {
                if (ct.IsCancellationRequested || wave.Key != key) return;
                wave.Loading = false;
                if (levels == null) { wave.FailedAt = Environment.TickCount64; return; }
                wave.Levels = levels; wave.Start = start; wave.Length = Chunk;
                InvalidateVisual();
            });
        });
    }

    private static async Task<float[]> ReadLevels(string path, int ordinal, double start, double seconds, CancellationToken ct)
    {
        const int sample = 8000, block = (int)(sample / Rate);
        var info = new ProcessStartInfo { FileName = ExternalToolLocator.FindFfmpeg(null), UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
        foreach (string argument in new[]
        {
            "-hide_banner", "-loglevel", "quiet", "-nostdin", "-ss", start.ToString("0.###", CultureInfo.InvariantCulture), "-i", path, "-map", $"0:a:{ordinal}", "-vn", "-sn", "-dn",
            "-t", seconds.ToString("0.###", CultureInfo.InvariantCulture), "-ac", "1", "-af", "aresample=async=1:first_pts=0", "-ar", sample.ToString(CultureInfo.InvariantCulture), "-f", "s16le", "pipe:1"
        }) info.ArgumentList.Add(argument);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("FFmpeg");
        using var stop = ct.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch { } });
        using var bytes = new MemoryStream();
        await process.StandardOutput.BaseStream.CopyToAsync(bytes, ct);
        await process.WaitForExitAsync(ct);
        byte[] raw = bytes.GetBuffer();
        int count = (int)(bytes.Length / 2 / block);
        var levels = new float[count];
        for (int i = 0; i < count; i++)
        {
            double sum = 0;
            for (int k = 0; k < block; k++) { double v = BitConverter.ToInt16(raw, (i * block + k) * 2) / 32768.0; sum += v * v; }
            levels[i] = (float)Math.Sqrt(sum / block);
        }
        // Le due tracce possono avere volumi diversi: ognuna sulla propria scala, con i passaggi piano ancora visibili.
        var sorted = (float[])levels.Clone(); Array.Sort(sorted);
        float top = Math.Max(1e-4f, count > 0 ? sorted[(int)((count - 1) * .985)] : 1);
        for (int i = 0; i < count; i++) levels[i] = (float)Math.Min(1, Math.Pow(levels[i] / top, .8) * .92);
        return levels;
    }

    private bool BeginWaveDrag(Point at, PointerPressedEventArgs e)
    {
        if (_job is { Done: false }) return false;
        CommitTyping();
        _waveDrag = true; _dragX = at.X; _dragDelay = DelayHere();
        _curveTimes = null; _curveOffsets = null; _proposal = null; _delay = _dragDelay; _status = "";
        e.Pointer.Capture(this);
        return true;
    }

    /// <summary>Solo per le prove: trascina l'onda di tanti pixel, in piu' passi.</summary>
    public async void TestDrag(double pixels)
    {
        _waveDrag = true; _dragX = 0; _dragDelay = DelayHere(); _curveTimes = null; _curveOffsets = null; _proposal = null; _status = "";
        for (int i = 1; i <= 30; i++) { MoveWave(new Point(pixels * i / 30, 0)); await Task.Delay(16); }
        _waveDrag = false; SetDelay(_delay);
    }

    private void MoveWave(Point at)
    {
        // Passi di 10 ms, come le frecce; il suono si sposta quando si lascia.
        _delay = Math.Clamp((int)Math.Round((_dragDelay + (at.X - _dragX) / _pxPerSecond * 1000) / 10) * 10, -600000, 600000);
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_waveDrag) return;
        _waveDrag = false;
        e.Pointer.Capture(null);
        SetDelay(_delay);
    }
}
