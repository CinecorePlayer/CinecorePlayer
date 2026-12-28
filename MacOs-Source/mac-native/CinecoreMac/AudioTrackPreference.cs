using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace CinecoreMac;

/// <summary>
/// Tracce all'apertura, uguali per tutti i motori. Prima ognuno faceva a modo suo: MPV con alang (italiano, poi
/// inglese), LAV di madVR / MPC-VR senza lingue preferite (la prima del disco). Provato il 03/12 su un Blu-ray con TrueHD
/// inglese per prima e AC-3 italiano: MPV prendeva l'italiano, MPC-VR il TrueHD inglese.
/// Audio (Impostazioni › Riproduzione › Audio all'apertura): la lingua scelta, poi quella dell'app, poi italiano e inglese;
/// "Originale del disco" = la prima traccia del disco. Fra le tracce della lingua scelta vince la prima del disco.
/// Sottotitoli (… › Sottotitoli all'apertura): con una lingua scelta e l'audio in un'altra lingua si accendono i
/// sottotitoli completi in quella lingua; altrimenti restano solo i forzati, come prima.
/// </summary>
internal static class AudioTrackPreference
{
    public const string AppLanguage = "", OriginalTrack = "orig", ForcedOnly = "";

    /// <summary>Codici ISO 639-1 (delle impostazioni) -> codici a tre lettere delle tracce (anche le varianti B/T).</summary>
    private static readonly Dictionary<string, string[]> Codes = new()
    {
        ["it"] = new[] { "ita", "it" }, ["en"] = new[] { "eng", "en" }, ["fr"] = new[] { "fra", "fre", "fr" },
        ["es"] = new[] { "spa", "es" }, ["de"] = new[] { "deu", "ger", "de" }, ["pt-pt"] = new[] { "por", "pt" },
        ["pt-br"] = new[] { "por", "pt" }, ["nl"] = new[] { "nld", "dut", "nl" }, ["pl"] = new[] { "pol", "pl" },
        ["ru"] = new[] { "rus", "ru" }, ["uk"] = new[] { "ukr", "uk" }, ["ja"] = new[] { "jpn", "ja" },
        ["ko"] = new[] { "kor", "ko" }, ["zh-cn"] = new[] { "zho", "chi", "zh" }, ["ar"] = new[] { "ara", "ar" },
        ["he"] = new[] { "heb", "he" }, ["tr"] = new[] { "tur", "tr" }, ["el"] = new[] { "ell", "gre", "el" },
        ["sv"] = new[] { "swe", "sv" }, ["no"] = new[] { "nor", "nob", "no" }, ["da"] = new[] { "dan", "da" },
        ["fi"] = new[] { "fin", "fi" }, ["cs"] = new[] { "ces", "cze", "cs" }, ["sk"] = new[] { "slk", "slo", "sk" },
        ["hu"] = new[] { "hun", "hu" }, ["ro"] = new[] { "ron", "rum", "ro" }, ["bg"] = new[] { "bul", "bg" },
        ["hr"] = new[] { "hrv", "hr" }, ["sr"] = new[] { "srp", "sr" }, ["sl"] = new[] { "slv", "sl" },
        ["hi"] = new[] { "hin", "hi" }, ["th"] = new[] { "tha", "th" }, ["vi"] = new[] { "vie", "vi" },
        ["id"] = new[] { "ind", "id" },
    };

    public static bool Known(string code) => Codes.ContainsKey(code);

    public static string AudioSetting { get => MacSettings.Get("audioTrackLanguage", AppLanguage); set => MacSettings.Set("audioTrackLanguage", value); }
    public static string SubtitleSetting { get => MacSettings.Get("subtitleTrackLanguage", ForcedOnly); set => MacSettings.Set("subtitleTrackLanguage", value); }

    private static string[] CodesOf(string code) => Codes.TryGetValue(code, out var c) ? c : new[] { code };

    /// <summary>Lingue dell'audio in ordine di preferenza; vuoto con "Originale del disco".</summary>
    public static IReadOnlyList<string[]> Order()
    {
        string chosen = AudioSetting;
        if (chosen == OriginalTrack) return Array.Empty<string[]>();
        return new[] { chosen, L10n.Language, "it", "en" }.Where(c => c.Length > 0).Distinct().Select(CodesOf).ToList();
    }

    /// <summary>Lo stesso ordine per l'opzione alang di mpv (cosi' MPV parte gia' sulla traccia giusta).</summary>
    public static string MpvAlang() => string.Join(",", Order().SelectMany(c => c).Distinct());

    public static string? LanguageKey(string name) =>
        Regex.Match(name, @"\[([a-z]{2,3})\]") is { Success: true } m ? m.Groups[1].Value.ToLowerInvariant() : null;

    // Fuori: la traccia esterna (indice 900) e il nucleo AC-3 del TrueHD che LAV mostra a parte ("[sub]").
    private static List<(int Index, int Group, bool Selected, string Name)> Audio(IEnumerable<(int Index, int Group, bool Selected, string Name)> tracks) =>
        tracks.Where(t => t.Group == 1 && t.Index != 900 && !t.Name.Contains("[sub]", StringComparison.Ordinal)).ToList();

    /// <summary>La traccia audio da scegliere all'apertura, o null se nessuna e' nelle lingue preferite.</summary>
    public static (int Index, int Group, bool Selected, string Name)? Pick(IEnumerable<(int Index, int Group, bool Selected, string Name)> tracks)
    {
        var audio = Audio(tracks);
        if (audio.Count == 0) return null;
        if (AudioSetting == OriginalTrack) return audio[0];
        foreach (var codes in Order())
            foreach (var t in audio)
                if (LanguageKey(t.Name) is { } key && codes.Contains(key)) return t;
        return null;
    }

    /// <summary>
    /// Sottotitoli completi da accendere all'apertura: solo con una lingua scelta, se esistono in quella lingua e se
    /// l'audio non e' gia' in quella lingua.
    /// </summary>
    public static (int Index, int Group, bool Selected, string Name)? PickSubtitle(
        IEnumerable<(int Index, int Group, bool Selected, string Name)> tracks, string? audioLanguage, Func<string, bool> isForced, Func<string, bool> isOff)
    {
        string chosen = SubtitleSetting;
        if (chosen == ForcedOnly) return null;
        string[] codes = CodesOf(chosen);
        if (audioLanguage != null && codes.Contains(audioLanguage)) return null;
        foreach (var t in tracks)
            if (t.Group == 2 && !isOff(t.Name) && !isForced(t.Name) && LanguageKey(t.Name) is { } key && codes.Contains(key)) return t;
        return null;
    }
}
