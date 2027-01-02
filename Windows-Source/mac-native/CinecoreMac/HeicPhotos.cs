using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace CinecoreMac;

/// <summary>
/// Foto .heic / .heif (iPhone) e .tif su Windows: il sistema le apre solo con l'estensione HEVC a pagamento, quindi la foto si
/// converte una volta in JPEG con l'FFmpeg dell'app e la copia resta in cache. Il file originale non si tocca mai.
/// Quasi tutte sono fatte di riquadri da 512 pixel: si rimettono insieme leggendo la griglia dal file.
/// Sul Mac le apre il sistema e qui non succede niente.
/// </summary>
internal static class HeicPhotos
{
    public static bool Is(string path)
    {
#if CINECORE_WINDOWS
        return Path.GetExtension(path).ToLowerInvariant() is ".heic" or ".heif" or ".tif" or ".tiff";
#else
        return false;
#endif
    }

    /// <summary>Un file che si puo' decodificare: lo stesso, o la copia JPEG di una .heic. Da chiamare in sottofondo.</summary>
    public static string Readable(string path)
    {
        if (!Is(path)) return path;
        return Jobs.GetOrAdd(path, p => new Lazy<string>(() => Convert(p))).Value is { Length: > 0 } copy && File.Exists(copy) ? copy : Forget(path);
    }

    private static readonly ConcurrentDictionary<string, Lazy<string>> Jobs = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim Slots = new(2);

    private static string Forget(string path) { Jobs.TryRemove(path, out _); return path; }

    private static string Convert(string path)
    {
        try
        {
            if (MacTools.Ffmpeg is not { } ffmpeg || MacTools.Ffprobe is not { } ffprobe) return "";
            var info = new FileInfo(path);
            // TIFF: Skia non li legge e la foto restava nera. Copia in PNG, senza perdite.
            bool tiff = Path.GetExtension(path).StartsWith(".tif", StringComparison.OrdinalIgnoreCase);
            string key = System.Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path + "|" + info.Length + "|" + info.LastWriteTimeUtc.Ticks)))[..32];
            string dir = Path.Combine(Path.GetTempPath(), "Cinecore", "heic"), copy = Path.Combine(dir, key + (tiff ? ".png" : ".jpg"));
            if (File.Exists(copy)) return copy;
            Directory.CreateDirectory(dir);
            Slots.Wait();
            try
            {
                string temp = Path.Combine(dir, key + "." + Environment.ProcessId + ".tmp" + Path.GetExtension(copy));
                string? filter = tiff ? null : Grid(Run(ffprobe, "-v", "error", "-show_stream_groups", "-of", "json", path));
                var args = new[] { "-v", "error", "-y", "-i", path }
                    .Concat(filter != null ? new[] { "-filter_complex", filter, "-map", "[foto]" } : new[] { "-map", "0:v:0" })
                    .Concat(new[] { "-frames:v", "1", "-update", "1", "-q:v", "2", temp }).ToArray();
                Run(ffmpeg, args);
                if (!File.Exists(temp) || new FileInfo(temp).Length == 0) return "";
                File.Move(temp, copy, overwrite: true);
                return copy;
            }
            finally { Slots.Release(); }
        }
        catch (Exception ex) { Console.Error.WriteLine("[heic] " + ex.Message); return ""; }
    }

    /// <summary>Il filtro che ricompone la griglia di riquadri (null: foto in un pezzo solo).</summary>
    private static string? Grid(string json)
    {
        using var doc = JsonDocument.Parse(json.Length > 0 ? json : "{}");
        if (!doc.RootElement.TryGetProperty("stream_groups", out var groups)) return null;
        foreach (var group in groups.EnumerateArray())
        {
            if (!group.TryGetProperty("type", out var type) || type.GetString() != "Tile Grid") continue;
            var c = group.GetProperty("components")[0];
            var tiles = c.GetProperty("subcomponents").EnumerateArray()
                .Select(t => (Index: t.GetProperty("stream_index").GetInt32(), X: t.GetProperty("tile_horizontal_offset").GetInt32(), Y: t.GetProperty("tile_vertical_offset").GetInt32())).ToList();
            string crop = $"crop={c.GetProperty("width").GetInt32()}:{c.GetProperty("height").GetInt32()}:{c.GetProperty("horizontal_offset").GetInt32()}:{c.GetProperty("vertical_offset").GetInt32()}:exact=1" + Turn(group);
            string inputs = string.Concat(tiles.Select(t => $"[0:{t.Index}]"));
            return tiles.Count < 2 ? $"{inputs}{crop}[foto]"
                : $"{inputs}xstack=inputs={tiles.Count}:layout={string.Join("|", tiles.Select(t => t.X + "_" + t.Y))},{crop}[foto]";
        }
        return null;
    }

    /// <summary>La foto scattata di lato: la rotazione sta accanto alla griglia.</summary>
    private static string Turn(JsonElement group)
    {
        if (!group.GetRawText().Contains("\"rotation\"", StringComparison.Ordinal)) return "";
        var m = System.Text.RegularExpressions.Regex.Match(group.GetRawText(), "\"rotation\"\\s*:\\s*(-?\\d+)");
        int degrees = m.Success ? ((int.Parse(m.Groups[1].Value) % 360) + 360) % 360 : 0;
        return degrees switch { 90 => ",transpose=2", 180 => ",hflip,vflip", 270 => ",transpose=1", _ => "" };
    }

    private static string Run(string exe, params string[] args)
    {
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string a in args) start.ArgumentList.Add(a);
        using var p = Process.Start(start)!;
        var error = p.StandardError.ReadToEndAsync();
        string output = p.StandardOutput.ReadToEnd();
        if (!p.WaitForExit(30000)) { try { p.Kill(true); } catch { } }
        if (error.Result.Trim() is { Length: > 0 } message) Console.Error.WriteLine("[heic] " + message[..Math.Min(300, message.Length)]);
        return output;
    }
}
