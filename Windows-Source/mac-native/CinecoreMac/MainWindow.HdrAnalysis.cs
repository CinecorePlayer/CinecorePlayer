using System;
using System.IO;

namespace CinecoreMac;

/// <summary>
/// Strumenti › Analisi HDR… (ShowHdrAnalysis di Windows): la scheda legge il file con un ffmpeg a parte, quindi il film
/// continua; la timeline della scheda e il clic sul grafico spostano la riproduzione con i comandi normali (Seek).
/// </summary>
public sealed partial class MainWindow
{
    private string? _hdrFile;
    private bool _liveSilent;

    private void WireHdrAnalysis()
    {
        _hdr.MenuRequested += (entries, at) => ShowTextMenu(_hdr, entries, at);
        _hdr.Closed += () =>
        {
            _hdrFile = null; SetFilmSilent(false);
            // Film finito mentre l'analisi era aperta: chiudendola si chiude anche il film, come a fine film normale.
            if (_hdrFilmEnded) { _hdrFilmEnded = false; CloseFile(); return; }
            if (_library.IsVisible) _library.Focus(); else { _hud.Focus(); _hud.Poke(); }
        };
        _hdr.DurationProvider = () => _hud.Duration;
        _hdr.IsPlayingProvider = () => _hud.IsPlaying;
        _hdr.TogglePlay = () =>
        {
            if (!HdrFileIsPlaying()) return;
            // Dopo la fine: play riparte dall'inizio.
            if (_hdrFilmEnded) { _hdrFilmEnded = false; SeekTo(0); _video.Play(); _hud.IsPlaying = true; return; }
            TogglePlay();
        };
        _hdr.Seek = seconds => { if (!HdrFileIsPlaying()) return; _hdrFilmEnded = false; SeekTo(seconds); };
    }

    private bool _hdrFilmEnded;

    /// <summary>Fine del film con l'analisi aperta: fermo sull'ultimo fotogramma, la scheda resta misurabile.</summary>
    private void HoldFilmEndForHdr()
    {
        _hdrFilmEnded = true;
        _hud.IsPlaying = false;
        _video.Pause();
        SeekTo(Math.Max(0, _hud.Duration - 0.25));
    }

    /// <summary>
    /// Analisi HDR/SDR senza audio (richiesta dell'utente): il film riparte dallo stesso punto senza traccia audio e,
    /// alla chiusura, con l'audio. Il volume a zero non bastava: in bitstream il volume del player non conta.
    /// </summary>
    private void SetFilmSilent(bool silent)
    {
        // [NOI, 2026-11-24] Prima prova senza riaprire il film (volume a zero dal vivo): la riapertura teneva il film
        // fermo 5-7 s sulla schermata di caricamento ogni volta che si apriva o chiudeva l'analisi.
        if (silent)
        {
            if (_liveSilent) return;
            if (_video.IsRunning && !VideoHostClient.Silent && _video.SilenceLive(true)) { _liveSilent = true; return; }
        }
        else if (_liveSilent)
        {
            _liveSilent = false;
            _video.SilenceLive(false);
            ApplyVolume();
            if (!VideoHostClient.Silent) return;
        }
        if (VideoHostClient.Silent == silent) return;
        VideoHostClient.Silent = silent;
        if (!_video.IsRunning || _file is not { } file) return;
        double at = _hud.Position;
        bool playing = _hud.IsPlaying;
        StartVideo(file, _titleOverride);
        _resumeOnReady = at > 1 ? at : null;
        _pauseOnAudioReady = !playing;
    }

    private bool HdrFileIsPlaying() => _hdrFile != null && _video.IsRunning && string.Equals(_file, _hdrFile, StringComparison.Ordinal);

    /// <summary>Il film in riproduzione (durante la demo, il film che segue), se e' un file sul Mac.</summary>
    private string? HdrCandidate()
    {
        string? path = _afterDemo?.File ?? _file;
        // Ogni video salvato sul Mac: HDR (PQ, HLG, Dolby Vision) e anche SDR (scala BT.1886 a 100 nit).
        if (path != null && MacDisc.TryResolve(path, out _)) return AnalysableDiscFile(path) != null ? path : null;
        return path != null && !IsStream(path) && (_afterDemo != null ? File.Exists(path) : _probe is { HasVideo: true }) ? path : null;
    }

    /// <summary>Blu-ray in chiaro (cartella o disco): il flusso del film. Cifrati e DVD non si leggono da fuori: null.</summary>
    private static string? AnalysableDiscFile(string path) =>
        MacDisc.TryResolve(path, out var disc) && disc.Kind == DiscKind.Bluray && !MacDisc.IsProtectedBluray(disc)
        ? MacDisc.ProbePath(disc) is { } m2ts && File.Exists(m2ts) ? m2ts : null : null;

    private static bool IsHdrProbe(ProbeData? p) => p is { HasVideo: true } &&
        (p.Transfer is "smpte2084" or "arib-std-b67" || p.DolbyVisionProfile > 0);

    private void OpenHdrAnalysis() => OpenHdrAnalysis(_afterDemo?.File ?? _file, _afterDemo?.Title ?? _hud.Title);

    internal void OpenHdrAnalysis(string? path, string? title)
    {
        string? opened = path;
        if (path != null && AnalysableDiscFile(path) is { } m2ts) path = m2ts;
        if (string.IsNullOrWhiteSpace(path) || IsStream(path) || !File.Exists(path))
        {
#if CINECORE_WINDOWS
            const string Here = "sul PC";
#else
            const string Here = "sul Mac";
#endif
            _osd.Show(path != null && IsStream(path) ? $"Analisi HDR: serve un video salvato {Here} (non in streaming)" : $"Analisi HDR: apri prima un video salvato {Here}", 2600);
            return;
        }
        _hdrFile = opened; // il file aperto nel player (per un disco la cartella, non il flusso analizzato)
        _hud.ResetPanels();
        _hdr.PositionProvider = string.Equals(_file, opened, StringComparison.Ordinal) && _video.IsRunning ? () => HdrFileIsPlaying() ? _hud.Position : 0 : null;
        string? backdrop = null;
        try { backdrop = CinecorePlayer2025.Utilities.MovieMetadataService.GetCachedBackdropPath(opened ?? path); } catch { }
        _hdr.Open(path, string.IsNullOrWhiteSpace(title) ? FileDisplayTitle(path) : title!, backdrop);
        // Dopo l'apertura (la scheda ha gia' il film in riproduzione come sorgente della posizione).
        if (HdrFileIsPlaying()) SetFilmSilent(true);
    }
}
