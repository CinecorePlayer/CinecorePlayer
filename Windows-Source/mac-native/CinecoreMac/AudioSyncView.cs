using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Media;
using Avalonia.Threading;
using CinecorePlayer2025.Utilities;

namespace CinecoreMac;

/// <summary>
/// Scheda "Sincronizzazione audio" (ShowAudioSynchronization di Windows), per le tracce interne del file:
/// riferimento, traccia da allineare, ritardo (si sente subito; Annulla rimette quello di prima), "Trova il ritardo
/// da solo" (ExternalAudioSynchronization condiviso: confronta musica ed effetti di piu' scene, anche a tratti lungo il
/// film) e Applica, che lo salva per il film. L'analisi continua anche a scheda chiusa e avvisa alla fine.
/// Non ancora sul Mac: traccia audio esterna e conversione di velocita' (caricano un file nel motore video).
/// </summary>
internal sealed partial class AudioSyncView : Control
{
    /// <summary>Lo sfondo è sempre scuro, preso dai colori del film: le scritte restano chiare anche con il tema chiaro.</summary>
    private static readonly Color Ink = Color.FromRgb(240, 242, 246);

    private static readonly FontFamily Inter = new(AppAssets.Root + "Assets/Fonts#Inter");
    private static readonly Typeface Regular = new(Inter), Semibold = new(Inter, FontStyle.Normal, FontWeight.SemiBold);

    /// <summary>Anteprima dal vivo del ritardo (ms gia' calcolati per il punto del film).</summary>
    public Action<int>? PreviewDelay;
    /// <summary>Applica: binding da salvare e traccia da attivare (ordinale fra le tracce audio).</summary>
    public Action<ExternalAudioBinding, int>? Apply;
    /// <summary>Chiusura senza Applica: si rimette il ritardo salvato.</summary>
    public Action? Cancelled;
    /// <summary>Esito di un'analisi finita a scheda chiusa (film, binding proposto, affidabile).</summary>
    public Action<string, ExternalAudioBinding, int, bool, string>? FinishedInBackground;
    public Func<double>? PositionProvider;
    public event Action? Closed;

    private string _video = "";
    /// <summary>Da dove si legge il film: il file stesso o, per i film in rete, l'indirizzo con l'accesso (mai salvato).</summary>
    private string _source = "";
    private bool Readable => _source.StartsWith("http", StringComparison.OrdinalIgnoreCase) || File.Exists(_source);
    private List<string> _tracks = new();
    private int _reference, _target, _initialTarget, _delay;
    private double _duration;
    private double[]? _curveTimes;
    private int[]? _curveOffsets;
    private ExternalAudioBinding _binding = new(null);
    /// <summary>Traccia in un file a parte (doppiaggio, commento...): quella da allineare al posto di una interna.</summary>
    private string? _external;
    /// <summary>Tracce audio di quel file (nomi) e quella scelta; vuoto finche' si leggono.</summary>
    private List<string> _externalTracks = new();
    private int _externalTarget;
    private bool _externalReading;
    private ExternalAudioSynchronization.Result? _proposal;
    private string _status = "";
    private string _typing = "";
    private bool _applied;
    private Point _mouse;
    // [2026-11-22] Ridisegno solo quando il mouse entra o esce da un elemento che reagisce (prima a ogni movimento).
    private readonly HoverZones _zones = new();
    private bool Hot(Rect r) { _zones.Track(r); return r.Contains(_mouse); }
    private readonly List<(Rect Rect, string Kind)> _hits = new();
    private DateTime _openedAt;
    private DispatcherTimer? _jobTimer;

    // L'analisi appartiene al player, non alla scheda: chiudendo la scheda continua.
    private sealed class Job
    {
        public string Video = "";
        public int Reference, Target, ExternalTarget;
        public string? External, ConvertedPath;
        public bool Conversion;
        public readonly CancellationTokenSource Cancel = new();
        public readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
        public ExternalAudioSynchronization.Step Step;
        public ExternalAudioSynchronization.Result? Result;
        public string? Error;
        public bool Done, Cancelled, Consumed;
    }
    private static Job? _job;

    public AudioSyncView() { IsVisible = false; Focusable = true; ClipToBounds = true; }

    public bool IsOpen => IsVisible;

    private bool HasCurve => new ExternalAudioBinding(null, _delay, CurveTimes: _curveTimes, CurveOffsets: _curveOffsets).HasCurve;

    public void Open(string video, IReadOnlyList<string> tracks, int selectedOrdinal, double duration, string? source = null, string? backdrop = null)
    {
        _video = video; _source = source ?? video; _tracks = tracks.ToList(); _duration = duration;
        _binding = ExternalAudioStore.Get(video) ?? new ExternalAudioBinding(null);
        _external = _binding.AudioPath != null && File.Exists(_binding.AudioPath) ? _binding.AudioPath : null;
        if (_binding.AudioPath != null && _external == null) _binding = new ExternalAudioBinding(null);
        _externalTarget = _external != null ? Math.Max(0, _binding.TargetOrdinal ?? 0) : 0;
        _externalTracks = new(); _externalReading = false;
        int last = Math.Max(0, _tracks.Count - 1);
        _target = Math.Clamp((_external == null ? _binding.TargetOrdinal : null) ?? Math.Max(0, selectedOrdinal), 0, last);
        _initialTarget = Math.Clamp(Math.Max(0, selectedOrdinal), 0, last);
        _reference = Math.Clamp(_binding.ReferenceOrdinal, 0, last);
        if (_tracks.Count > 1 && _reference == _target) _reference = (_target + 1) % _tracks.Count;
        _delay = _binding.DelayMs; _curveTimes = _binding.CurveTimes; _curveOffsets = _binding.CurveOffsets;
        _proposal = null; _applied = false; _typing = "";
        _status = !Readable ? "Analisi automatica: solo per i file sul computer. Il ritardo manuale funziona."
            : _tracks.Count < 2 && _external == null ? "Una sola traccia audio: si regola a mano, o scegli un file audio esterno." : "";
        if (_job is { Consumed: false, Cancelled: false } pending && pending.Video == video)
        {
            _reference = Math.Clamp(pending.Reference, 0, last);
            _target = Math.Clamp(pending.Target, 0, last);
            _external = pending.External; _externalTarget = pending.ExternalTarget;
            StartJobTimer();
        }
        if (_external != null) _ = ReadExternalTracksAsync(_external, announce: false);
        _openedAt = DateTime.UtcNow;
        IsVisible = true; Focus();
        StartWaves(backdrop);
        InvalidateVisual();
    }

    public void Close()
    {
        if (!IsVisible) return;
        IsVisible = false;
        StopWaves();
        _jobTimer?.Stop();
        if (!_applied) Cancelled?.Invoke();
        if (_job is { Done: false }) _status = "";
        Closed?.Invoke();
    }

    private bool CanPreviewLive => _external == null ? _target == _initialTarget : _external == _binding.AudioPath && _externalTarget == (_binding.TargetOrdinal ?? 0);

    private void SetDelay(int value)
    {
        _delay = Math.Clamp(value, -600000, 600000);
        if (CanPreviewLive)
            PreviewDelay?.Invoke(new ExternalAudioBinding(null, _delay, CurveTimes: _curveTimes, CurveOffsets: _curveOffsets).DelayAt(PositionProvider?.Invoke() ?? 0));
        InvalidateVisual();
    }

    private void InvalidateProposal()
    {
        _proposal = null; _curveTimes = null; _curveOffsets = null;
        SetDelay(_delay);
    }

    private string StatusNow()
    {
        if (_proposal == null)
            return ExternalAudioStore.Get(_video) is { } saved && saved.DelayMs == _delay && saved.AudioPath == _external && (_external == null || (saved.TargetOrdinal ?? 0) == _externalTarget) ? saved.Status : SyncStatus.Manual;
        if (Math.Abs(_proposal.SpeedRatio - 1) > 1e-6) return SyncStatus.Speed;
        if (!_proposal.Reliable) return _delay == _proposal.CorrectionMs ? SyncStatus.Uncertain : SyncStatus.Manual;
        return _delay == _proposal.CorrectionMs ? SyncStatus.Verified : SyncStatus.Manual;
    }

    private ExternalAudioBinding Pending() => new(_external, _delay, _reference, _external != null ? _externalTarget : _target, StatusNow(),
        _proposal?.Confidence ?? _binding.Confidence, _proposal != null ? DateTime.UtcNow : _binding.CheckedUtc, _curveTimes, _curveOffsets,
        SubtitleNameNormalizer.TryDetectLanguageKey(_external != null ? (_externalTracks.Count > 1 ? _externalTracks.ElementAtOrDefault(_externalTarget) ?? "" : Path.GetFileNameWithoutExtension(_external)) : _tracks.ElementAtOrDefault(_target) ?? ""));

    private void DoApply()
    {
        if (!CommitTyping()) return;
        _applied = true;
        Apply?.Invoke(Pending(), _target);
        Close();
    }

    // ------------------------------------------------------------------ analisi
    private void StartAnalysis()
    {
        if (_job is { Done: false } || _externalReading || !CommitTyping()) return;
        if (!Readable) { _status = "L’analisi automatica richiede file sul computer."; InvalidateVisual(); return; }
        if (_external == null && (_tracks.Count < 2 || _reference == _target)) { _status = "Scegli due tracce diverse."; InvalidateVisual(); return; }
        if (_tracks.Count == 0) { _status = "Il film non ha una traccia audio di riferimento."; InvalidateVisual(); return; }
        try { _job?.Cancel.Cancel(); } catch { }
        var job = new Job { Video = _video, Reference = _reference, Target = _target, External = _external, ExternalTarget = _externalTarget };
        _job = job;
        var progress = new Progress<ExternalAudioSynchronization.Step>(step => job.Step = step);
        string video = _source; int reference = _reference, target = _target; double duration = _duration;
        string? external = _external; int externalTarget = _externalTarget;
        _ = Task.Run(async () =>
        {
            try { job.Result = await ExternalAudioSynchronization.AnalyzeAsync(video, external ?? video, reference, duration, false, progress, job.Cancel.Token, external != null ? externalTarget : target); }
            catch (OperationCanceledException) { job.Cancelled = true; }
            catch (Exception ex) { job.Error = ex.Message; Console.Error.WriteLine("[AUDIOSYNC] " + ex.Message); }
            job.Done = true; job.Clock.Stop();
            Dispatcher.UIThread.Post(() => JobFinished(job));
        });
        StartJobTimer();
    }

    /// <summary>Velocita' diversa (es. 25 contro 23,976): copia della traccia alla velocita' del video, poi nuova analisi.</summary>
    private void StartConversion()
    {
        if (_job is { Done: false } || _proposal is not { SpeedReliable: true } proposal) return;
        if (_external == null && !File.Exists(_source)) { _status = "Film in rete: la copia convertita si può fare solo da un file sul computer."; InvalidateVisual(); return; }
        try { _job?.Cancel.Cancel(); } catch { }
        var job = new Job { Video = _video, Reference = _reference, Target = _target, External = _external, ExternalTarget = _externalTarget, Conversion = true };
        _job = job;
        var progress = new Progress<ExternalAudioSynchronization.Step>(step => job.Step = step);
        string source = _external ?? _source; int ordinal = _external != null ? _externalTarget : _target; double ratio = proposal.SpeedRatio;
        _ = Task.Run(async () =>
        {
            try { job.ConvertedPath = await ExternalAudioSynchronization.ConvertSpeedAsync(source, ordinal, ratio, progress, job.Cancel.Token); }
            catch (OperationCanceledException) { job.Cancelled = true; }
            catch (Exception ex) { job.Error = ex.Message; Console.Error.WriteLine("[AUDIOSYNC] conversione: " + ex.Message); }
            job.Done = true; job.Clock.Stop();
            Dispatcher.UIThread.Post(() => JobFinished(job));
        });
        StartJobTimer();
    }

    private async void ChooseExternal()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top == null) return;
        try
        {
            var files = await top.StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
            {
                Title = "Traccia audio esterna", AllowMultiple = false,
                FileTypeFilter = new[] { new Avalonia.Platform.Storage.FilePickerFileType("Audio") { Patterns = new[] { "*.ac3", "*.eac3", "*.dts", "*.thd", "*.mka", "*.flac", "*.wav", "*.m4a", "*.aac", "*.mp3", "*.opus", "*.ogg", "*.mkv", "*.mp4", "*.mov", "*.m2ts", "*.ts", "*.webm" } } },
            });
            if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
            await SetExternalAsync(path);
        }
        catch (Exception ex) { _status = "File non aperto: " + ex.Message; InvalidateVisual(); }
    }

    private Task SetExternalAsync(string path)
    {
        _external = path; _externalTarget = 0;
        _proposal = null; _curveTimes = null; _curveOffsets = null;
        return ReadExternalTracksAsync(path, announce: true);
    }

    /// <summary>Le tracce audio del file scelto: con piu' di una si sceglie con le frecce, come le tracce del film.</summary>
    private async Task ReadExternalTracksAsync(string path, bool announce)
    {
        _externalTracks = new(); _externalReading = true;
        if (announce) _status = "Lettura delle tracce…";
        InvalidateVisual();
        var tracks = await ExternalAudioTracks.ReadAsync(path);
        if (_external != path) return; // nel frattempo scelto un altro file
        _externalReading = false;
        if (tracks is { Count: 0 })
        {
            _external = null; _externalTarget = 0;
            _status = "Il file scelto non ha tracce audio.";
            InvalidateVisual();
            return;
        }
        _externalTracks = tracks ?? new();
        if (_externalTracks.Count > 0) _externalTarget = Math.Clamp(_externalTarget, 0, _externalTracks.Count - 1);
        if (announce) _status = _externalTracks.Count > 1 ? "Scegli la traccia del file, poi trova il ritardo o regola a mano."
            : "File scelto: premi “Trova il ritardo da solo” o regola a mano.";
        InvalidateVisual();
    }

    private void StartJobTimer()
    {
        _jobTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background, (_, _) => InvalidateVisual());
        _jobTimer.Start();
        InvalidateVisual();
    }

    private static string Minutes(double seconds) => TimeSpan.FromSeconds(Math.Max(0, seconds)).ToString(seconds >= 3600 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture);

    private void JobFinished(Job job)
    {
        if (!ReferenceEquals(job, _job) || job.Cancelled && !IsVisible) return;
        if (!IsVisible || job.Video != _video)
        {
            // Scheda chiusa: l'esito arriva a schermo (e si applica se affidabile e non serve altro).
            if (job.Conversion) { FinishedInBackground?.Invoke(job.Video, new ExternalAudioBinding(null), job.Target, false, job.ConvertedPath != null ? "Traccia convertita: apri Sincronizzazione audio" : "Conversione della traccia non riuscita"); return; }
            if (job.Error != null || job.Result == null) { FinishedInBackground?.Invoke(job.Video, new ExternalAudioBinding(null), job.Target, false, "Analisi audio non riuscita"); return; }
            var r = job.Result;
            job.Consumed = true;
            var binding = new ExternalAudioBinding(job.External, r.CorrectionMs, job.Reference, job.External != null ? job.ExternalTarget : job.Target, SyncStatus.Verified, r.Confidence, DateTime.UtcNow,
                r.Curve?.Select(p => p.Time).ToArray(), r.Curve?.Select(p => p.Ms - r.CorrectionMs).ToArray());
            bool speed = r.SpeedReliable && Math.Abs(r.SpeedRatio - 1) > 1e-6;
            FinishedInBackground?.Invoke(job.Video, binding, job.Target, r.Reliable && !speed,
                speed ? "Analisi audio: velocità diversa, serve una copia convertita"
                : r.Reliable ? (binding.HasCurve ? "Audio allineato: ritardo variabile, seguito durante la visione" : $"Audio allineato: {r.CorrectionMs:+0;-0;0} ms")
                : "Analisi audio: risultato incerto, apri Sincronizzazione audio");
            return;
        }
        _jobTimer?.Stop();
        job.Consumed = true;
        string took = Minutes(job.Clock.Elapsed.TotalSeconds);
        if (job.Cancelled) { _status = "Analisi fermata."; InvalidateVisual(); return; }
        if (job.Conversion)
        {
            if (job.Error != null || job.ConvertedPath == null) { _status = "Conversione non riuscita: " + (job.Error ?? "?"); InvalidateVisual(); return; }
            // La copia convertita diventa la traccia da allineare; un'analisi nuova trova il ritardo rimasto.
            _external = job.ConvertedPath; _externalTarget = 0; _externalTracks = new(); _externalReading = false; // la copia ha una traccia sola
            _proposal = null;
            StartAnalysis();
            return;
        }
        if (job.Error != null || job.Result == null) { _status = "Analisi non riuscita: " + (job.Error ?? "?"); InvalidateVisual(); return; }
        _proposal = job.Result;
        if (_proposal.SpeedReliable && Math.Abs(_proposal.SpeedRatio - 1) > 1e-6)
        {
            string name = ExternalAudioSynchronization.SpeedName(_proposal.SpeedRatio) is { } known ? " (" + known + ")" : "";
            _status = $"Velocità diversa: {Math.Abs(_proposal.SpeedRatio - 1) * 100:0.00}%{name}. Premi “Converti la traccia”.";
            InvalidateVisual();
            return;
        }
        _curveTimes = _proposal.Curve?.Select(p => p.Time).ToArray();
        _curveOffsets = _proposal.Curve?.Select(p => p.Ms - _proposal.CorrectionMs).ToArray();
        _status = _proposal.Reliable ? $"Analisi completata in {took}. Premi Applica." : "Risultato incerto. Controlla il ritardo prima di applicarlo.";
        SetDelay(_proposal.CorrectionMs);
    }

    // ------------------------------------------------------------------ disegno (come la scheda dei sottotitoli)
    private static double P(double pt) => pt * 96 / 72 * 0.92;
    private static IBrush B(Color c) => new SolidColorBrush(c);

    private static void Line(DrawingContext ctx, string text, double pt, Typeface face, Color color, Rect r, TextAlignment align = TextAlignment.Left)
    {
        if (string.IsNullOrEmpty(text) || r.Width < 2) return;
        var ft = UiText.Get(L10n.T(text), face, P(pt), color, r.Width, 1, align, TextTrimming.CharacterEllipsis);
        ctx.DrawText(ft, new Point(r.X, r.Y + (r.Height - ft.Height) / 2));
    }

    private static void Px(DrawingContext ctx, string text, double px, Typeface face, Color color, Rect r, TextAlignment align = TextAlignment.Left)
    {
        if (string.IsNullOrEmpty(text) || r.Width < 2) return;
        var ft = UiText.Get(L10n.T(text), face, px, color, r.Width, 1, align, TextTrimming.CharacterEllipsis);
        ctx.DrawText(ft, new Point(r.X, r.Y + (r.Height - ft.Height) / 2));
    }

    /// <summary>Una traccia: il colore della sua onda, il nome e le frecce per cambiarla.</summary>
    private void Chooser(DrawingContext ctx, Rect r, string label, string text, string key, bool enabled, Color wave, double u)
    {
        double cy = r.Center.Y, x = r.X, arrow = enabled ? 34 * u : 0;
        double lw = Math.Min(r.Width * .5, UiText.Measure(L10n.T(label), Regular, 16 * u) + 2);
        Px(ctx, label, 16 * u, Regular, UiTheme.WithAlpha(Ink, 165), new Rect(x, r.Y, lw, r.Height));
        x += lw + 14 * u;
        double shown = Math.Max(10, Math.Min(r.Right - x - 2 * arrow - 8 * u, UiText.Measure(text, Semibold, 18 * u) + 2));
        Px(ctx, text, 18 * u, Semibold, wave, new Rect(x, r.Y, shown, r.Height));
        if (!enabled) return;
        foreach (var (side, dir) in new[] { (new Rect(x + shown + 8 * u, r.Y, arrow, r.Height), -1), (new Rect(x + shown + 8 * u + arrow, r.Y, arrow, r.Height), 1) })
        {
            double cx = side.Center.X, z = 6 * u;
            var pts = dir > 0 ? new[] { new Point(cx - z / 2, cy - z), new Point(cx + z / 2, cy), new Point(cx - z / 2, cy + z) }
                              : new[] { new Point(cx + z / 2, cy - z), new Point(cx - z / 2, cy), new Point(cx + z / 2, cy + z) };
            ctx.DrawGeometry(null, new Pen(B(UiTheme.WithAlpha(Ink, Hot(side) ? 255 : 160)), Math.Max(1.5, 1.9 * u), lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), new PolylineGeometry(pts, false));
            _hits.Add((side, key + (dir < 0 ? "-prev" : "-next")));
        }
    }

    private void Button(DrawingContext ctx, Rect r, string text, string kind, bool primary = false, bool enabled = true, double px = 14)
    {
        bool hot = enabled && Hot(r);
        Color fill = primary ? Color.FromArgb((byte)(hot ? 228 : 255), 255, 255, 255) : UiTheme.WithAlpha(Ink, hot ? 40 : 24);
        ctx.DrawRectangle(B(enabled ? fill : UiTheme.WithAlpha(Ink, 12)), null, r, r.Height / 2, r.Height / 2);
        Px(ctx, text, px, Semibold, primary && enabled ? Colors.Black : UiTheme.WithAlpha(Ink, enabled ? 255 : 110), r, TextAlignment.Center);
        if (enabled) _hits.Add((r, kind));
    }

    public override void Render(DrawingContext ctx)
    {
        _zones.Begin(_mouse);
        _hits.Clear();
        var page = new Rect(Bounds.Size);
        double t = Math.Clamp((DateTime.UtcNow - _openedAt).TotalMilliseconds / 170, 0, 1);
        if (t < 1) Dispatcher.UIThread.Post(InvalidateVisual, DispatcherPriority.Background);
        using var fade = ctx.PushOpacity(t);
        DrawBackground(ctx, page);
        _hits.Add((page, "sheet"));
        var job = _job is { Consumed: false } j && j.Video == _video ? j : null;
        bool running = job is { Done: false };
        // A tutta pagina, come l'analisi del film: titolo e X in alto, tre colonne di scelte, il grafico, i comandi in basso.
        double u = WizardSheet.Scale(page.Size), m = 64 * u, wide = Math.Max(200, page.Width - 2 * m);
        Color soft = UiTheme.WithAlpha(Ink, 158);
        Px(ctx, "Sincronizzazione audio", 30 * u, Semibold, Ink, new Rect(m, 40 * u, wide - 80 * u, 44 * u));
        var x = WizardSheet.CloseX(page.Size);
        x = new Rect(page.Width - m - x.Width + 8 * u, 40 * u + (44 * u - x.Height) / 2, x.Width, x.Height);
        var cross = new Pen(B(UiTheme.WithAlpha(Ink, Hot(x) ? 255 : 165)), Math.Max(1.5, 1.8 * u), lineCap: PenLineCap.Round);
        double d = 8 * u;
        ctx.DrawLine(cross, x.Center - new Point(d, d), x.Center + new Point(d, d));
        ctx.DrawLine(cross, x.Center + new Point(d, -d), x.Center + new Point(-d, d));
        _hits.Add((x, "cancel"));

        // Sopra le onde la traccia di riferimento, sotto quella da allineare.
        string Name(int i) => i >= 0 && i < _tracks.Count ? _tracks[i] : "—";
        bool choose = !running && _tracks.Count > 1, manyExternal = _external != null && _externalTracks.Count > 1;
        double row = 40 * u, top = 112 * u;
        Chooser(ctx, new Rect(m, top, wide, row), "Riferimento", Name(_reference), "ref", choose, WaveRef, u);
        double buttonsTop = page.Height - 48 * u - 50 * u;
        var area = new Rect(0, top + row + 14 * u, page.Width, Math.Max(60, buttonsTop - 34 * u - row - 14 * u - (top + row + 14 * u)));
        var under = new Rect(m, area.Bottom + 14 * u, wide, row);
        double linkW = 0;
        if (!running)
        {
            string text = _external != null ? "Usa una traccia del film" : "File audio esterno…";
            linkW = UiText.Measure(L10n.T(text), Semibold, 16 * u) + 4;
            var link = new Rect(under.Right - linkW, under.Y, linkW, row);
            Px(ctx, text, 16 * u, Semibold, Hot(link) ? Ink : soft, link);
            _hits.Add((link, _external != null ? "internal" : "external"));
        }
        // Con piu' tracce il selettore mostra la traccia e il nome del file sta nell'etichetta.
        var targetRow = new Rect(m, under.Y, Math.Max(10, wide - linkW - 24 * u), row);
        if (manyExternal) Chooser(ctx, targetRow, L10n.T("Traccia di") + " " + Path.GetFileName(_external), _externalTracks[_externalTarget], "target", !running, WaveTarget, u);
        else Chooser(ctx, targetRow, "Da allineare", _external != null ? Path.GetFileName(_external) : Name(_target), "target", _external == null && choose, WaveTarget, u);
        if (running)
        {
            double fraction = Math.Clamp(job!.Step.Fraction, 0, 1), elapsed = job.Clock.Elapsed.TotalSeconds;
            string left = fraction >= 0.1 && fraction < 1 ? $", circa {Minutes(elapsed * (1 - fraction) / fraction)} rimanenti" : "";
            _status = $"{fraction * 100:0}%{left}";
            double bar = Math.Min(420 * u, wide);
            Px(ctx, job.Step.Text ?? "", 20 * u, Semibold, Ink, new Rect(m, area.Center.Y - 52 * u, wide, 32 * u), TextAlignment.Center);
            var rail = new Rect(page.Center.X - bar / 2, area.Center.Y, bar, Math.Max(3, 5 * u));
            ctx.DrawRectangle(B(UiTheme.WithAlpha(Ink, 45)), null, rail, rail.Height / 2, rail.Height / 2);
            ctx.DrawRectangle(B(Ink), null, rail.WithWidth(Math.Max(rail.Height, bar * fraction)), rail.Height / 2, rail.Height / 2);
            Px(ctx, _status, 15 * u, Regular, soft, new Rect(m, rail.Bottom + 14 * u, wide, 26 * u), TextAlignment.Center);
        }
        else DrawWaves(ctx, area, u);

        // Il ritardo al centro, sotto il punto che si sente (frecce: 10 ms, Maiusc: 100 ms).
        bool variable = HasCurve;
        string value = _typing.Length > 0 ? _typing : (variable ? DelayHere() : _delay).ToString("+0;−0;0", CultureInfo.InvariantCulture);
        double cy = buttonsTop + 25 * u, size = 32 * u, vw = UiText.Measure(value, Semibold, size), uw = UiText.Measure("ms", Regular, 16 * u) + 8 * u, cx = page.Center.X;
        Px(ctx, value, size, Semibold, Ink, new Rect(cx - (vw + uw) / 2, cy - 24 * u, vw + 4, 48 * u));
        Px(ctx, "ms", 16 * u, Regular, soft, new Rect(cx - (vw + uw) / 2 + vw + 8 * u, cy - 15 * u, 40 * u, 40 * u));
        if (_typing.Length > 0) ctx.FillRectangle(B(Ink), new Rect(cx - (vw + uw) / 2, cy + 22 * u, vw, 2));
        if (!running)
            foreach (var (dir, kind) in new[] { (-1, "minus"), (1, "plus") })
            {
                var spot = new Rect(cx + dir * 122 * u - 22 * u, cy - 22 * u, 44 * u, 44 * u);
                var pen = new Pen(B(UiTheme.WithAlpha(Ink, Hot(spot) ? 255 : 165)), Math.Max(1.5, 2 * u), lineCap: PenLineCap.Round);
                ctx.DrawLine(pen, spot.Center - new Point(8 * u, 0), spot.Center + new Point(8 * u, 0));
                if (dir > 0) ctx.DrawLine(pen, spot.Center - new Point(0, 8 * u), spot.Center + new Point(0, 8 * u));
                _hits.Add((spot, kind));
            }

        bool convert = !running && _proposal is { SpeedReliable: true } speedy && Math.Abs(speedy.SpeedRatio - 1) > 1e-6;
        string action = running ? "Ferma" : convert ? "Converti la traccia" : "Trova il ritardo da solo";
        bool can = running || convert || Readable && !_externalReading && (_external != null ? _tracks.Count > 0 : _tracks.Count > 1);
        double applyW = UiText.Measure(L10n.T("Applica"), Semibold, 17 * u) + 60 * u, actionW = UiText.Measure(L10n.T(action), Semibold, 17 * u) + 60 * u;
        var apply = new Rect(m + wide - applyW, buttonsTop, applyW, 50 * u);
        var find = new Rect(apply.X - 14 * u - actionW, buttonsTop, actionW, 50 * u);
        Button(ctx, find, action, running ? "stop" : convert ? "convert" : "analyze", enabled: can, px: 17 * u);
        Button(ctx, apply, "Applica", "apply", primary: true, enabled: !running && !_externalReading, px: 17 * u);
        if (!running)
        {
            string say = _status.Length > 0 ? _status : variable ? "Il ritardo cambia lungo il film: lo segue da solo." : "Trascina l’onda in basso finché i colpi combaciano.";
            Px(ctx, say, 15 * u, Regular, soft, new Rect(m, buttonsTop, Math.Max(1, cx - 150 * u - m), 50 * u));
        }
    }

    // ------------------------------------------------------------------ input
    protected override void OnPointerMoved(PointerEventArgs e) { base.OnPointerMoved(e); var now = e.GetPosition(this); if (_waveDrag) { _mouse = now; MoveWave(now); return; } bool changed = _zones.Changed(now); _mouse = now; if (changed) InvalidateVisual(); }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        e.Handled = true;
        Focus();
        var hit = _hits.LastOrDefault(x => x.Rect.Contains(e.GetPosition(this)));
        int step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 100 : 10;
        switch (hit.Kind)
        {
            case "outside": case "cancel": Close(); break;
            case "apply": DoApply(); break;
            case "analyze": StartAnalysis(); break;
            case "wave": BeginWaveDrag(e.GetPosition(this), e); break;
            case "convert": StartConversion(); break;
            case "external": ChooseExternal(); break;
            case "internal": _external = null; _externalTracks = new(); _externalReading = false; InvalidateProposal(); _status = ""; break;
            case "stop": try { _job?.Cancel.Cancel(); } catch { } break;
            case "minus": CommitTyping(); _curveTimes = null; _curveOffsets = null; SetDelay(_delay - step); break;
            case "plus": CommitTyping(); _curveTimes = null; _curveOffsets = null; SetDelay(_delay + step); break;
            case "ref-prev": _reference = Step(_reference, -1, _target); InvalidateProposal(); break;
            case "ref-next": _reference = Step(_reference, 1, _target); InvalidateProposal(); break;
            case "target-prev" when _external != null: StepExternal(-1); break;
            case "target-next" when _external != null: StepExternal(1); break;
            case "target-prev": _target = Step(_target, -1, _reference); InvalidateProposal(); break;
            case "target-next": _target = Step(_target, 1, _reference); InvalidateProposal(); break;
        }
        InvalidateVisual();
    }

    private void StepExternal(int direction)
    {
        int n = _externalTracks.Count;
        if (n < 2) return;
        _externalTarget = ((_externalTarget + direction) % n + n) % n;
        InvalidateProposal();
    }

    private int Step(int value, int direction, int avoid)
    {
        int n = _tracks.Count;
        if (n == 0) return 0;
        int next = ((value + direction) % n + n) % n;
        if (next == avoid && n > 2) next = ((next + direction) % n + n) % n;
        return next;
    }

    private bool CommitTyping()
    {
        if (_typing.Length == 0) return true;
        string raw = _typing; _typing = "";
        if (raw is "-" or "+") return true;
        if (!int.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int value) || Math.Abs((long)value) > 600000)
        { _status = "Inserisci un ritardo fra −600000 e +600000 ms."; InvalidateVisual(); return false; }
        _curveTimes = null; _curveOffsets = null;
        SetDelay(value);
        return true;
    }

    /// <summary>Esc chiude, Invio applica, frecce ±10 ms (Maiusc ±100), cifre e segno scrivono il ritardo.</summary>
    public void HandleKey(KeyEventArgs e)
    {
        bool running = _job is { Done: false, Consumed: false } j && j.Video == _video;
        int step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 100 : 10;
        switch (e.Key)
        {
            case Key.Escape: if (_typing.Length > 0) _typing = ""; else Close(); break;
            case Key.Enter: if (!running && !_externalReading) DoApply(); break;
            case Key.Up: case Key.Right: if (!running && CommitTyping()) { _curveTimes = null; _curveOffsets = null; SetDelay(_delay + step); } break;
            case Key.Down: case Key.Left: if (!running && CommitTyping()) { _curveTimes = null; _curveOffsets = null; SetDelay(_delay - step); } break;
            case Key.Back: if (_typing.Length > 0) _typing = _typing[..^1]; break;
            case Key.OemMinus: case Key.Subtract: if (!running && _typing.Length == 0) _typing = "-"; break;
            default:
                if (!running && e.Key >= Key.D0 && e.Key <= Key.D9 && _typing.Length < 8) _typing += (char)('0' + (e.Key - Key.D0));
                else if (!running && e.Key >= Key.NumPad0 && e.Key <= Key.NumPad9 && _typing.Length < 8) _typing += (char)('0' + (e.Key - Key.NumPad0));
                else return;
                break;
        }
        e.Handled = true;
        InvalidateVisual();
    }

    internal string QaSummary => $"ext={(_external == null ? "-" : Path.GetFileName(_external))} traccia={_externalTarget + 1}/{_externalTracks.Count} speed={_proposal?.SpeedRatio:0.#####} ref={_reference} target={_target} delay={_delay} curve={HasCurve} status={_status} job={(_job == null ? "-" : _job.Done ? "done" : "running")}";
    internal void TestAnalyze() => StartAnalysis();
    internal void TestExternal(string path) => _ = SetExternalAsync(path);
    internal void TestExternalTrack(int step) => StepExternal(step);
    internal void TestConvert() => StartConversion();
    internal void TestApply() => DoApply();
}
