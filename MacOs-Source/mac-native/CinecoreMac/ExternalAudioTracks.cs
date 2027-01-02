using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using CinecorePlayer2025.Utilities;

namespace CinecoreMac;

/// <summary>
/// Tracce audio di un file scelto in Sincronizzazione audio (un MKV puo' averne molte): nomi da mostrare, nell'ordine
/// delle tracce audio del file (lo stesso ordinale usato da analisi, conversione e motori video).
/// </summary>
internal static class ExternalAudioTracks
{
    /// <summary>Vuoto se il file non ha tracce audio, null se non si riesce a leggerlo.</summary>
    public static async Task<List<string>?> ReadAsync(string path)
    {
        if (MacTools.Ffprobe is not { } ffprobe) return null;
        var psi = new ProcessStartInfo(ffprobe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
        foreach (string a in new[] { "-v", "quiet", "-select_streams", "a", "-show_entries", "stream=codec_name,profile,channels:stream_tags=language,title", "-of", "json", path })
            psi.ArgumentList.Add(a);
        try
        {
            using var process = Process.Start(psi);
            if (process == null) return null;
            var output = process.StandardOutput.ReadToEndAsync();
            if (await Task.WhenAny(output, Task.Delay(20000)) != output) { try { process.Kill(true); } catch { } return null; }
            await process.WaitForExitAsync();
            if (process.ExitCode != 0) return null;
            using var doc = JsonDocument.Parse(output.Result);
            if (!doc.RootElement.TryGetProperty("streams", out var streams)) return new();
            return streams.EnumerateArray().Select(Name).ToList();
        }
        catch (Exception ex) { Console.Error.WriteLine("[audio esterno] tracce non lette: " + ex.GetType().Name); return null; }
    }

    private static string Name(JsonElement stream, int index)
    {
        string Tag(string key) => stream.TryGetProperty("tags", out var tags)
            ? tags.EnumerateObject().FirstOrDefault(p => p.Name.Equals(key, StringComparison.OrdinalIgnoreCase)) is { Value.ValueKind: JsonValueKind.String } hit ? hit.Value.GetString() ?? "" : "" : "";
        string Text(string key) => stream.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        int channels = stream.TryGetProperty("channels", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt32() : 0;
        string layout = channels switch { 0 => "", 1 => "mono", 2 => "2.0", 6 => "5.1", 8 => "7.1", _ => channels + " canali" };
        string title = Tag("title").Trim(), language = Tag("language");
        string raw = $"{(language.Length > 0 && language != "und" ? "[" + language + "] " : "")}{Text("codec_name")} {(Text("profile").Contains("DTS", StringComparison.OrdinalIgnoreCase) ? Text("profile") : "")}";
        string name = SubtitleNameNormalizer.NormalizeAudioTrackName(raw, index + 1).Replace(" • ", ", ");
        if (layout.Length > 0) name += " " + layout;
        return $"{index + 1}. {name}" + (title.Length > 0 ? ", " + title : "");
    }
}
