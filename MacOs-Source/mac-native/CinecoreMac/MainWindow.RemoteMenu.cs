using System;
using System.Collections.Generic;
using System.Linq;
using CinecorePlayer2025.Utilities;

namespace CinecoreMac;

/// <summary>
/// Telecomando: i tre puntini sono il menu del player (stesse voci, icone, valori e spunte), e ogni tasto risponde a
/// schermo con il suo simbolo.
/// </summary>
public sealed partial class MainWindow
{
    // Restano fuori le voci che aprono finestre di file sul PC, quelle che il telefono ha gia' (comandi, coda,
    // impostazioni) e l'abbinamento, che dal telefono abbinato non serve.
    private static readonly HashSet<string> RemoteMenuSkip = new(StringComparer.Ordinal)
    {
        "Apri", "Spotlight", "Chiudi Spotlight", "Impostazioni", "Esci", "Coda", "Vai a…", "Mostra info", "Nascondi info",
        "Abbina il telefono", "Il telefono non si collega? Cambia indirizzo", "Apri file di sottotitoli…",
        "Pausa", "Riprendi", "Schermo intero", "Esci da schermo intero", "Chiudi file", "Interrompi la musica",
        "Genius: verifica connessione…",
    };

    private object RemoteMenu() => new { items = RemoteMenuNodes(BuildMenu(), "") };

    private static List<object> RemoteMenuNodes(IEnumerable<MenuEntry> entries, string parent)
    {
        var nodes = new List<object>();
        bool separator = false;
        foreach (var (entry, key) in RemoteMenuKeys(entries, parent))
        {
            if (entry.Separator) { separator = nodes.Count > 0; continue; }
            var children = entry.Children == null ? null : RemoteMenuNodes(entry.Children, key);
            nodes.Add(new
            {
                k = key, t = L10n.T(entry.Text).TrimEnd('…'), v = entry.Value == null ? null : L10n.T(entry.Value),
                i = ContextMenuView.IconFileOf(entry), on = entry.Checked, off = !entry.Enabled, sep = separator,
                // "…" nel testo: la voce apre una scheda sul player.
                pc = entry.Text.EndsWith('…'), n = children,
            });
            separator = false;
        }
        return nodes;
    }

    /// <summary>Ogni voce con la sua chiave: i testi del percorso, piu' un numero quando due voci si chiamano uguali.</summary>
    private static IEnumerable<(MenuEntry Entry, string Key)> RemoteMenuKeys(IEnumerable<MenuEntry> entries, string parent)
    {
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (entry.Separator) { yield return (entry, ""); continue; }
            if (!entry.Visible || entry.Text.Length == 0 || RemoteMenuSkip.Contains(entry.Text)) continue;
            int n = seen[entry.Text] = seen.GetValueOrDefault(entry.Text) + 1;
            yield return (entry, parent + "/" + entry.Text + (n > 1 ? "#" + n : ""));
        }
    }

    /// <summary>Il menu si ricostruisce e si cerca la voce con quella chiave: cosi' vale lo stato di adesso.</summary>
    private void RunRemoteMenu(string key)
    {
        IEnumerable<MenuEntry> level = BuildMenu();
        string parent = "";
        while (true)
        {
            var next = RemoteMenuKeys(level, parent).FirstOrDefault(x => x.Key.Length > 0 && (key == x.Key || key.StartsWith(x.Key + "/", StringComparison.Ordinal)));
            if (next.Entry is not { Enabled: true } entry) return;
            if (key == next.Key) { if (entry.Children == null) entry.Run?.Invoke(); return; }
            if (entry.Children == null) return;
            level = entry.Children; parent = next.Key;
        }
    }

    // ----- risposta a schermo dei tasti -----
    private double _remoteSkipSum;
    private long _remoteSkipAt;

    private void RemoteCommandWithFeedback(string cmd, Dictionary<string, string> q)
    {
        bool film = _file != null && _video.IsRunning && _videoReady && _gatePending == null && _video.ActiveDvdNav is not { InMenu: true };
        bool wasPlaying = _hud.IsPlaying;
        double from = _hud.Position;
        int messages = _osd.LongMessages;
        HandleRemoteCommand(cmd, q);
        // Un avviso da leggere ("il volume lo decide l'amplificatore") vince sul simbolo.
        if (!film || _file == null || _osd.LongMessages != messages) return;
        switch (cmd)
        {
            case "toggle": case "play": case "pause":
                if (_hud.IsPlaying != wasPlaying) _osd.Key(_hud.IsPlaying ? "play" : "pause", ms: 500);
                break;
            case "back10": case "fwd10":
                if (ScanActive) break;
                int side = cmd == "back10" ? -1 : 1;
                long now = Environment.TickCount64;
                // Tocchi ravvicinati si sommano: "−30 s", non tre volte "−10 s".
                if (now - _remoteSkipAt > 1100 || Math.Sign(_remoteSkipSum) != side) _remoteSkipSum = 0;
                _remoteSkipAt = now; _remoteSkipSum += 10 * side;
                _osd.Key(side < 0 ? "skip-back" : "skip-forward", (side < 0 ? "−" : "+") + Math.Abs(_remoteSkipSum) + " s", nudge: side);
                break;
            case "prev": case "next":
                int way = cmd == "prev" ? -1 : 1;
                _osd.Key(way < 0 ? "previous" : "next", ChapterNameAt(_hud.Position, from), nudge: way, ms: 1200);
                break;
            case "chapter":
                _osd.Key("chapters", int.TryParse(q.GetValueOrDefault("id"), out int chapter) ? ChapterLabel(chapter) : "", ms: 1200);
                break;
            case "vol": case "volup": case "voldown": case "mute":
                bool silent = _hud.IsMuted || _hud.Volume <= .001f;
                string level = _hud.IsMuted ? "Audio disattivato" : IsAmplifierActive ? AmplifierDbText(_hud.Volume)
                    : _volumeBoostFile == _file && _volumeBoostDb > 0 ? $"100% +{_volumeBoostDb} dB" : $"{Math.Round(_hud.Volume * 100)}%";
                _osd.Key(silent ? "mute" : _hud.Volume < .5f ? "volume-low" : "volume", level, _hud.IsMuted ? 0 : _hud.Volume, ms: 1000);
                break;
            case "full":
                _osd.Key(IsFullscreen ? "maximize" : "minimize", ms: 500);
                break;
            case "audio_track":
                if (int.TryParse(q.GetValueOrDefault("id"), out int audio)) _osd.Key("audio", TrackLabel(1, audio), ms: 1400);
                break;
            case "subtitle_track":
                if (int.TryParse(q.GetValueOrDefault("id"), out int sub)) _osd.Key("subtitles", sub < 0 ? "Sottotitoli disattivati" : TrackLabel(2, sub), ms: 1400);
                break;
            case "avdelay":
                if (q.ContainsKey("step") || q.ContainsKey("set") || q.ContainsKey("reset"))
                    _osd.Key("sync", _audioOffsetMs == 0 ? "0 ms" : $"{_audioOffsetMs:+0;−0} ms", ms: 1000);
                break;
        }
    }

    private string ChapterLabel(int index)
    {
        var list = RemoteChapters();
        if (index < 0 || index >= list.Count) return "";
        return string.IsNullOrWhiteSpace(list[index].Title) ? $"Capitolo {index + 1}" : list[index].Title;
    }

    /// <summary>Il capitolo in cui si e' arrivati; vuoto se il film non ne ha o se non ci si e' mossi.</summary>
    private string ChapterNameAt(double position, double before)
    {
        if (Math.Abs(position - before) < .01) return "";
        return ChapterLabel(RemoteChapters().FindLastIndex(c => c.Start <= position + .25));
    }

    private string TrackLabel(int group, int index)
    {
        var list = _tracks.Where(t => t.Group == group).ToList();
        int at = list.FindIndex(t => t.Index == index);
        if (at < 0) return "";
        return group == 1 ? SubtitleNameNormalizer.NormalizeAudioTrackName(list[at].Name, at + 1) : SubtitleNameNormalizer.NormalizeSubtitleTrackName(list[at].Name, at + 1);
    }
}
