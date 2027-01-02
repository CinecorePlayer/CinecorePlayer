using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;

namespace CinecoreMac;

/// <summary>
/// Pannello Info aggiornato in riproduzione: ogni secondo bitrate di video e audio (<see cref="LiveBitrate"/>),
/// fotogrammi persi e uscita. Solo a pannello aperto: chiuso, non si legge nulla (niente banda in piu' sui flussi di rete).
/// Video e audio hanno ognuno il suo lettore: su YouTube stanno in due flussi, e il video impiega ~15 s.
/// </summary>
public sealed partial class MainWindow
{
    private DispatcherTimer? _liveInfoTimer;
    /// <summary>Ultima misura per traccia (numero della traccia nel file) e quella dell'audio che sta in un flusso a parte.</summary>
    private Dictionary<int, int> _liveKbps = new();
    private int _liveSeparateAudioKbps, _livePeakKbps, _liveLowKbps;
    private LiveBitrate? _liveMain, _liveAudio;
    private CancellationTokenSource _liveCts = new();

    /// <summary>Il pannello Info chiede i dati: parte il giro di aggiornamento (si ferma da solo a pannello chiuso).</summary>
    private void EnsureLiveInfo()
    {
        // Priorita' normale: in Background, con il video che ridisegna di continuo, il timer non scattava piu'.
        _liveInfoTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Normal, (_, _) => LiveInfoTick());
        if (!_liveInfoTimer.IsEnabled) { _liveInfoTimer.Start(); LiveInfoTick(); }
    }

    /// <summary>File nuovo: le misure di prima non valgono piu'.</summary>
    private void ResetLiveInfo()
    {
        _liveCts.Cancel(); _liveCts = new CancellationTokenSource();
        _liveKbps = new(); _liveSeparateAudioKbps = _livePeakKbps = _liveLowKbps = 0; _liveMain = _liveAudio = null; _hud.SetInfoRates(Array.Empty<double>());
    }

    private void LiveInfoTick()
    {
        if (!_hud.InfoOpen) { _liveInfoTimer?.Stop(); _liveCts.Cancel(); _liveCts = new CancellationTokenSource(); return; }
        if (_closing || _file == null || !_video.IsRunning) return;
        string file = _file;
        var (main, separate, ordinal) = LiveSources(file);
        int video = _probe is { HasVideo: true } probe ? probe.VideoIndex : -1;
        if (_probe == null) return; // prima bisogna sapere qual e' la traccia video
        if (main != _liveMain?.Source) _liveMain = main == null ? null : new LiveBitrate(main, video);
        if (separate != _liveAudio?.Source) { _liveAudio = separate == null ? null : new LiveBitrate(separate, -1); _liveSeparateAudioKbps = 0; }
        if (_liveMain != null) Measure(_liveMain, file, 0);
        if (_liveAudio != null) Measure(_liveAudio, file, ordinal);
    }

    private async void Measure(LiveBitrate reader, string file, int ordinal)
    {
        ShowMeasure(reader, ordinal);
        if (reader.Busy) return;
        var token = _liveCts.Token;
        long session = _video.SessionId;
        try
        {
            bool changed = await reader.AdvanceAsync(_hud.Position, token);
            if (!changed || token.IsCancellationRequested || session != _video.SessionId || file != _file) return;
            ShowMeasure(reader, ordinal);
            RefreshInfoAsync();
        }
        catch (Exception ex) { Console.Error.WriteLine("bitrate: " + ex.Message); }
    }

    /// <summary>Porta nel pannello i valori del punto che si sta guardando. Senza dati (salto appena fatto) resta l'ultimo valore.</summary>
    private void ShowMeasure(LiveBitrate reader, int ordinal)
    {
        double position = _hud.Position;
        var kbps = reader.At(position);
        if (kbps.Count == 0) return;
        if (Environment.GetEnvironmentVariable("CINECORE_QA_SCRIPT") != null)
            Console.Error.WriteLine($"[info] bitrate a {position:0.0} s{(reader == _liveAudio ? " (audio separato)" : "")}: {string.Join(", ", kbps.OrderBy(k => k.Key).Select(k => $"traccia {k.Key} {k.Value} kbps"))}");
        if (reader == _liveAudio) { _liveSeparateAudioKbps = kbps.OrderBy(k => k.Key).Select(k => k.Value).ElementAtOrDefault(Math.Min(ordinal, kbps.Count - 1)); return; }
        if (reader != _liveMain) return;
        _liveKbps = kbps;
        var curve = reader.Curve(position);
        if (curve.Length == 0) return;
        _hud.SetInfoRates(curve);
        _liveLowKbps = (int)Math.Round(curve.Min()); _livePeakKbps = (int)Math.Round(curve.Max());
    }

    /// <summary>
    /// Dove misurare: il file (o il flusso di rete con l'accesso) con tutte le sue tracce; YouTube e l'audio esterno hanno
    /// l'audio in un secondo flusso.
    /// </summary>
    private (string? Main, string? SeparateAudio, int Ordinal) LiveSources(string file)
    {
        if (MacDisc.TryResolve(file, out _)) return (null, null, 0); // dischi e immagini: ffprobe non ci arriva
        string source = IsStream(file) ? CinecorePlayer2025.Utilities.JellyfinClient.WithAccess(file) : file;
        if (WebAudioFor(file) is { } webAudio) return (source, webAudio, 0);
        return _video.ExternalAudio is { Length: > 0 } external ? (source, external, _video.ExternalAudioOrdinal) : (source, null, 0);
    }

    /// <summary>Da dove arriva un flusso di rete, detto in chiaro; vuoto per i file.</summary>
    private string StreamOrigin(string file)
    {
        if (!IsStream(file)) return "";
        if (IsYouTubeVideo) return WebAudioFor(file) != null ? "YouTube, video e audio separati" : "YouTube";
        if (IsWebVideo(file)) return "Pagina web";
        if (CinecorePlayer2025.Utilities.JellyfinClient.TryParseStream(file, out var account, out _, out _))
            return "Server " + account.ServerName;
        string host = Uri.TryCreate(file, UriKind.Absolute, out var uri) ? uri.Host : "";
        return (_dlnaItem != null ? "DLNA " : "") + host;
    }

    /// <summary>Cosa fa il motore all'immagine: solo quello che e' davvero acceso.</summary>
    private string PictureState()
    {
        var parts = new List<string>();
        if (_probe?.Transfer is "smpte2084" or "arib-std-b67")
        {
            string mode = _renderer == "mpcvr" && ComponentSettings.RtxVideoHdr ? "rtx" : MacSettings.Get("hdrUiProfile", "auto");
            parts.Add(L10n.T(mode switch { "passthrough" => "HDR originale", "tonemap" => "HDR convertito in SDR", "lut" => "SDR con 3DLUT", _ => "HDR automatico" }));
        }
        else if (_renderer == "mpcvr" && ComponentSettings.RtxVideoHdr) parts.Add("RTX Video HDR");
        if (_renderer == "madvr" && MacSettings.Get("upscaling", "1") == "1") parts.Add("upscaling madVR");
        else if (_renderer == "mpcvr" && ComponentSettings.RtxSuperResolution > 0) parts.Add("RTX Super Resolution");
        if (_stereo != StereoMode.None) parts.Add("3D → 2D");
        if (_cropAspect > 0) parts.Add(L10n.T("ritaglio") + " " + _cropAspect.ToString("0.##", InfoBuilder.It) + ":1");
        return string.Join(", ", parts);
    }

    private InfoBuilder.Now InfoNow(string file) => new(
        SelectedAudioOrdinal(), WebAudioFor(file) != null ? null : _video.ExternalAudio, _video.BitstreamActive,
        _tracks.Count(t => t.Group == 1), _tracks.Count(t => t.Group == 2 && t.Name != "No subtitles"),
        _tracks.FirstOrDefault(t => t.Group == 1 && t.Selected).Name ?? "",
        new(_liveKbps), _liveSeparateAudioKbps, _liveLowKbps, _livePeakKbps,
        _audioOffsetMs, _volumeBoostFile == file ? _volumeBoostDb : 0, PictureState(), StreamOrigin(file), _netSeconds, _netKbps, LiveSources(file).Main != null, _liveMain?.Estimated == true);

    private double _netSeconds = -1;
    private int _netKbps;
}
