using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace CinecoreMac;

/// <summary>Dati del file letti da FFmpeg (ffprobe per macOS).</summary>
public sealed class ProbeData
{
    public string Format = "";
    public double Duration;
    public long SizeBytes;
    public int OverallKbps;
    public bool HasVideo;
    public string VideoCodec = "", VideoProfile = "", PixFmt = "", Primaries = "", Transfer = "", ColorSpace = "", ColorRange = "";
    /// <summary>Capitoli del contenitore: inizio in secondi e titolo (puo' essere vuoto).</summary>
    public List<(double Start, string Title)> Chapters = new();
    public int Width, Height, VideoBits, DolbyVisionProfile, VideoKbps;
    public double Fps;
    /// <summary>Proporzioni a schermo: pixel non quadrati (DVD, anamorfici) e video girati di 90 gradi compresi. 0 = ignote.</summary>
    public double DisplayAspect;
    public string AudioCodec = "", AudioProfile = "", AudioLayout = "";
    public int AudioChannels, AudioRate, AudioKbps;
    /// <summary>Tutte le tracce audio, nell'ordine del file: la scheda Info descrive quella che si sta ascoltando.</summary>
    public List<AudioStream> AudioStreams = new();
    public sealed record AudioStream(string Codec, string Profile, string Layout, int Channels, int Rate, int Kbps, int Index, int Bits, string Language);
    public int VideoIndex, VideoLevel, DolbyVisionLevel, DolbyVisionCompat, SubtitleCount;
    public double Aspect;
    public bool Interlaced;
    // Dal primo fotogramma (ReadHdrAsync): schermo di masterizzazione e luminosita' dichiarata, in nit. 0 = non c'e'.
    public double MasterPeak, MasterFloor;
    public int MaxCll, MaxFall;
    public bool Hdr10Plus;
}

/// <summary>Dati di riproduzione dal VideoHost (riga "media" e statistiche).</summary>
public sealed class RuntimeInfo
{
    public string Renderer = "", RendererVersion = "", VideoDecoder = "", VideoOut = "";
    public int OutWidth, OutHeight, AudioOutChannels, AudioOutRate, AudioOutBits;
    /// <summary>Bitrate in tempo reale (kbps) dal motore: mpv o LAV Splitter. 0 = non noto.</summary>
    public int VideoKbpsNow, AudioKbpsNow;
    public bool AudioOutFloat;
    /// <summary>Il motore ha una traccia audio ma nessuna uscita aperta.</summary>
    public bool NoAudioOut;
    public int Dropped = -1;

    public void ParseMedia(string line)
    {
        foreach (var kv in line.Split(';'))
        {
            int eq = kv.IndexOf('=');
            if (eq <= 0) continue;
            string k = kv[..eq], v = kv[(eq + 1)..];
            switch (k)
            {
                case "vdec": VideoDecoder = v; break;
                case "vout": VideoOut = v; break;
                case "voutsize":
                    var wh = v.Split('x');
                    if (wh.Length == 2) { int.TryParse(wh[0], out OutWidth); int.TryParse(wh[1], out OutHeight); }
                    break;
                case "aout": int.TryParse(v, out AudioOutChannels); break;
                case "arate": int.TryParse(v, out AudioOutRate); break;
                case "abits": int.TryParse(v, out AudioOutBits); break;
                case "afloat": AudioOutFloat = v == "1"; break;
                case "rver": RendererVersion = v; break;
                case "vbr": int.TryParse(v, out VideoKbpsNow); break;
                case "abr": int.TryParse(v, out AudioKbpsNow); break;
                case "ao": NoAudioOut = v == "none"; break;
            }
        }
    }
}

public static class MediaProbe
{
    public static async Task<ProbeData?> RunAsync(string file)
    {
        try
        {
            if (MacTools.Ffprobe is not { } exe) return null;
            string output = Path.Combine(Path.GetTempPath(), $"cinecore-probe-{Environment.ProcessId}-{Guid.NewGuid():N}.json");
            // ProcessLauncher, non Process.Start: il fork dell'app (con mpv e il motore audio dentro) fermava per un attimo
            // la riproduzione e i grafici della musica, che chiedono le informazioni del brano all'apertura.
            var args = new[] { "-v", "quiet", "-print_format", "json", "-show_format", "-show_streams", "-show_chapters", "-o", output, file };
            var (exit, _, _) = await Task.Run(() => CinecoreMac.ProcessLauncher.Run(exe, args, false, 30000, System.Threading.CancellationToken.None));
            if (exit == -1 && !File.Exists(output)) { Console.Error.WriteLine("ffprobe: tempo scaduto o non avviato"); return null; }
            if (!File.Exists(output)) { Console.Error.WriteLine($"ffprobe: nessun risultato (uscita {exit})"); return null; }
            string json = await File.ReadAllTextAsync(output);
            try { File.Delete(output); } catch { }
            return Parse(json);
        }
        catch (Exception ex) { Console.Error.WriteLine("ffprobe: " + ex.Message); return null; }
    }

    /// <summary>Metadati HDR del primo fotogramma: masterizzazione, MaxCLL/MaxFALL, HDR10+. Solo per i video HDR10.</summary>
    public static async Task<bool> ReadHdrAsync(string file, ProbeData p)
    {
        if (p.Transfer != "smpte2084" || MacTools.Ffprobe is not { } exe) return false;
        try
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            foreach (var a in new[] { "-v", "quiet", "-print_format", "json", "-select_streams", "v:0", "-read_intervals", "%+#1", "-show_frames", file }) psi.ArgumentList.Add(a);
            using var proc = Process.Start(psi);
            if (proc == null) return false;
            using var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(20));
            string json;
            try { json = await proc.StandardOutput.ReadToEndAsync(timeout.Token); await proc.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { try { proc.Kill(); } catch { } return false; }
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("frames", out var frames) || frames.GetArrayLength() == 0 || !frames[0].TryGetProperty("side_data_list", out var side)) return false;
            foreach (var sd in side.EnumerateArray())
            {
                string type = Str(sd, "side_data_type");
                if (type.StartsWith("Mastering display", StringComparison.OrdinalIgnoreCase)) { p.MasterPeak = Rate(Str(sd, "max_luminance")); p.MasterFloor = Rate(Str(sd, "min_luminance")); }
                else if (type.StartsWith("Content light", StringComparison.OrdinalIgnoreCase)) { p.MaxCll = Int(sd, "max_content"); p.MaxFall = Int(sd, "max_average"); }
                else if (type.Contains("2094-40", StringComparison.Ordinal)) p.Hdr10Plus = true;
            }
            return true;
        }
        catch (Exception ex) { Console.Error.WriteLine("ffprobe hdr: " + ex.Message); return false; }
    }

    private static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    private static int Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) ? v.ValueKind == JsonValueKind.Number ? v.GetInt32() : int.TryParse(v.GetString(), out int n) ? n : 0 : 0;
    private static double Dbl(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && double.TryParse(v.ValueKind == JsonValueKind.Number ? v.GetRawText() : v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : 0;

    private static double Rate(string r)
    {
        var p = r.Split('/');
        if (p.Length == 2 && double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double a) && double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double b) && b > 0) return a / b;
        return 0;
    }

    /// <summary>Media dichiarata dal contenitore (statistiche MKV "BPS"), altrimenti il bit_rate del flusso.</summary>
    private static int StreamKbps(JsonElement s)
    {
        if (s.TryGetProperty("tags", out var tags))
            foreach (var t in tags.EnumerateObject())
                if ((t.Name.Equals("BPS", StringComparison.OrdinalIgnoreCase) || t.Name.StartsWith("BPS-", StringComparison.OrdinalIgnoreCase))
                    && long.TryParse(t.Value.GetString(), out long bps) && bps > 0) return (int)(bps / 1000);
        double br = Dbl(s, "bit_rate");
        return br > 0 ? (int)(br / 1000) : 0;
    }

    private static ProbeData? Parse(string json)
    {
        // Sotto Wine possono arrivare righe di log prima del JSON (MoltenVK): si parte dalla prima graffa a inizio riga.
        int start = json.StartsWith('{') ? 0 : json.IndexOf("\n{", StringComparison.Ordinal) + 1;
        if (start < 0 || start >= json.Length) return null;
        json = json[start..];
        if (string.IsNullOrWhiteSpace(json)) return null;
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var r = new ProbeData();
        if (root.TryGetProperty("format", out var f))
        {
            r.Format = Str(f, "format_name");
            r.Duration = Dbl(f, "duration");
            r.SizeBytes = (long)Dbl(f, "size");
            r.OverallKbps = (int)(Dbl(f, "bit_rate") / 1000);
        }
        if (root.TryGetProperty("chapters", out var chapters) && chapters.ValueKind == JsonValueKind.Array)
            foreach (var c in chapters.EnumerateArray())
                r.Chapters.Add((Dbl(c, "start_time"), c.TryGetProperty("tags", out var ct) ? Str(ct, "title") : ""));
        if (!root.TryGetProperty("streams", out var streams)) return r;
        JsonElement? video = null, audio = null, firstAudio = null;
        foreach (var s in streams.EnumerateArray())
        {
            string type = Str(s, "codec_type");
            bool attached = s.TryGetProperty("disposition", out var d) && Int(d, "attached_pic") == 1;
            bool isDefault = s.TryGetProperty("disposition", out var d2) && Int(d2, "default") == 1;
            if (type == "video" && !attached && video == null) video = s;
            if (type == "audio")
                r.AudioStreams.Add(new(Str(s, "codec_name"), Str(s, "profile"), Str(s, "channel_layout"), Int(s, "channels"), Int(s, "sample_rate"), StreamKbps(s), Int(s, "index"),
                    Int(s, "bits_per_raw_sample") is > 0 and var bits ? bits : Int(s, "bits_per_sample"), s.TryGetProperty("tags", out var at) ? Str(at, "language") : ""));
            if (type == "subtitle") r.SubtitleCount++;
            if (type == "audio") { firstAudio ??= s; if (isDefault && audio == null) audio = s; }
        }
        audio ??= firstAudio;
        if (video is { } v)
        {
            r.HasVideo = true;
            r.VideoCodec = Str(v, "codec_name"); r.VideoProfile = Str(v, "profile");
            r.Width = Int(v, "width"); r.Height = Int(v, "height");
            if (r.Width > 0 && r.Height > 0)
            {
                var sar = Str(v, "sample_aspect_ratio").Split(':');
                double pixel = sar.Length == 2 && double.TryParse(sar[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double sn)
                    && double.TryParse(sar[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double sd) && sn > 0 && sd > 0 ? sn / sd : 1;
                r.DisplayAspect = r.Width * pixel / r.Height;
                if (v.TryGetProperty("side_data_list", out var sides) && sides.ValueKind == JsonValueKind.Array)
                    foreach (var data in sides.EnumerateArray())
                        if (data.TryGetProperty("rotation", out var turn) && turn.TryGetDouble(out double degrees) && Math.Abs(Math.Round(degrees / 90)) % 2 == 1)
                        { r.DisplayAspect = 1 / r.DisplayAspect; break; }
            }
            r.PixFmt = Str(v, "pix_fmt");
            r.Primaries = Str(v, "color_primaries"); r.Transfer = Str(v, "color_transfer");
            r.ColorSpace = Str(v, "color_space"); r.ColorRange = Str(v, "color_range");
            r.Fps = Rate(Str(v, "avg_frame_rate")) is > 0 and var avg ? avg : Rate(Str(v, "r_frame_rate"));
            int raw = Int(v, "bits_per_raw_sample");
            r.VideoBits = raw > 0 ? raw : Regex.Match(r.PixFmt, @"p(\d{2})") is { Success: true } m ? int.Parse(m.Groups[1].Value) : r.PixFmt.Length > 0 ? 8 : 0;
            r.VideoKbps = StreamKbps(v);
            r.VideoIndex = Int(v, "index"); r.VideoLevel = Int(v, "level");
            r.Interlaced = Str(v, "field_order") is "tt" or "bb" or "tb" or "bt";
            r.Aspect = Str(v, "display_aspect_ratio").Split(':') is { Length: 2 } dar && double.TryParse(dar[0], out double dw) && double.TryParse(dar[1], out double dh) && dw > 0 && dh > 0
                ? dw / dh : r.Height > 0 ? (double)r.Width / r.Height : 0;
            if (v.TryGetProperty("side_data_list", out var side))
                foreach (var sd in side.EnumerateArray())
                    if (Str(sd, "side_data_type").Contains("DOVI", StringComparison.OrdinalIgnoreCase)) 
                    { r.DolbyVisionProfile = Math.Max(1, Int(sd, "dv_profile")); r.DolbyVisionLevel = Int(sd, "dv_level"); r.DolbyVisionCompat = Int(sd, "dv_bl_signal_compatibility_id"); }
        }
        if (audio is { } a)
        {
            r.AudioCodec = Str(a, "codec_name"); r.AudioProfile = Str(a, "profile");
            r.AudioChannels = Int(a, "channels"); r.AudioLayout = Str(a, "channel_layout");
            r.AudioRate = Int(a, "sample_rate");
            r.AudioKbps = StreamKbps(a);
        }
        return r;
    }
}

/// <summary>
/// Contenuto della scheda Info: quattro argomenti (video, audio, riproduzione, file), ognuno con un titolo che dice la
/// cosa importante e poche righe che si leggono da sole. Si scrive solo quello che si sa: niente valori dedotti.
/// </summary>
public static class InfoBuilder
{
    // Formato italiano senza dati di cultura (l'app gira in modalita' globalizzazione invariante).
    internal static readonly NumberFormatInfo It = new() { NumberDecimalSeparator = ",", NumberGroupSeparator = ".", NumberGroupSizes = new[] { 3 } };

    /// <summary>
    /// Lo stato di adesso: traccia audio (-1 non si sa), audio esterno, bitstream, bitrate misurati per traccia, ritardo,
    /// volume oltre il 100%, cosa fa il motore all'immagine, e per la rete provenienza, scorta e velocita'.
    /// </summary>
    public sealed record Now(int Ordinal, string? External, bool Bitstream, int AudioTracks, int SubtitleTracks, string TrackName,
        Dictionary<int, int> Live, int LiveSeparateAudio, int LiveLow, int LivePeak,
        int DelayMs, int BoostDb, string Picture, string Stream, double BufferSeconds, int NetKbps, bool CanMeasure, bool Estimated);

    public static (string Title, string Summary, IReadOnlyList<(string Title, IReadOnlyList<(string Label, string Value)> Cells)> Sections)
        Build(string title, string? file, ProbeData? p, RuntimeInfo rt, double durationSec, (double X, double Y) windowCenter, Now now)
    {
        p ??= new ProbeData();
        static string Join(params string[] parts) => string.Join(" · ", parts.Where(x => !string.IsNullOrWhiteSpace(x)));
        bool mpv = rt.Renderer.StartsWith("mpv", StringComparison.OrdinalIgnoreCase);
        var sections = new List<(string, IReadOnlyList<(string, string)>)>();
        // Una scheda per argomento; le voci senza valore non si mostrano.
        void Add(string tab, params (string Label, string Value)[] rows) =>
            sections.Add((tab, rows.Where(x => !string.IsNullOrWhiteSpace(x.Value)).Select(x => (L10n.T(x.Label), x.Value)).ToList()));
        // Misura dal vivo: finche' non arriva resta il trattino, cosi' le voci sotto non si spostano.
        string Live(int kbps) => now.Estimated ? "" : kbps > 0 ? Kbps(kbps) : now.CanMeasure ? "—" : "";
        string Average(int kbps, bool about = false) => kbps > 0 ? (about ? L10n.T("Circa") + " " : "") + Kbps(kbps) : "";

        // Bitrate: quello dichiarato; altrimenti il totale meno le tracce audio, detto "circa".
        double duration = p.Duration > 1 ? p.Duration : durationSec;
        bool web = file != null && (file.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || file.StartsWith("https://", StringComparison.OrdinalIgnoreCase));
        long size = p.SizeBytes > 0 ? p.SizeBytes : file != null && File.Exists(file) ? new FileInfo(file).Length : 0;
        // Una playlist HLS "pesa" pochi kB: dimensione e bitrate complessivo sarebbero 0 MB e 2 kbps. Meglio niente.
        bool playlist = p.Format.Contains("hls", StringComparison.OrdinalIgnoreCase);
        if (playlist || (web && size < 1024 * 1024)) size = 0;
        int total = playlist ? 0 : p.OverallKbps > 0 ? p.OverallKbps : size > 0 && duration > 1 ? (int)Math.Round(size * 8.0 / 1000.0 / duration) : 0;
        if (total < 16) total = 0;
        int liveVideo = p.HasVideo ? now.Live.GetValueOrDefault(p.VideoIndex) : 0;
        int videoAvg = p.VideoKbps;
        bool about = false;
        // MP4 a pezzi: il bitrate dichiarato puo' essere quello del solo primo pezzo. Se il totale lo smentisce, si calcola.
        if (total > 0 && videoAvg > 0 && p.AudioStreams.All(a => a.Kbps > 0) && videoAvg < (total - p.AudioStreams.Sum(a => a.Kbps)) * 6 / 10) videoAvg = 0;
        if (videoAvg <= 0 && total > 0)
        {
            // Una traccia che non dichiara il suo bitrate si conta con quello misurato; senza nessuno dei due non si stima.
            var known = p.AudioStreams.Select(a => a.Kbps > 0 ? a.Kbps : now.Live.GetValueOrDefault(a.Index)).ToList();
            if (known.All(k => k > 0)) { videoAvg = Math.Max(0, total - known.Sum()); about = videoAvg > 0; }
        }

        // HLS: si legge solo l'inizio del flusso, quindi e' una stima della media e non il valore di adesso.
        if (now.Estimated && videoAvg <= 0 && liveVideo > 0) { videoAvg = liveVideo; about = true; }

        // --- video
        if (p.HasVideo)
        {
            string range = p.DolbyVisionProfile > 0 ? "Dolby Vision" : p.Hdr10Plus ? "HDR10+" : p.Transfer switch { "smpte2084" => "HDR10", "arib-std-b67" => "HLG", _ => "SDR" };
            string gamut = p.Primaries switch { "bt2020" => "BT.2020", "bt709" => "BT.709", "smpte432" => "P3", "smpte170m" or "bt470bg" => "BT.601", _ => "" };
            string chroma = p.PixFmt.Contains("444") || p.PixFmt.StartsWith("gbr", StringComparison.Ordinal) ? "4:4:4" : p.PixFmt.Contains("422") ? "4:2:2" : p.PixFmt.Contains("420") || p.PixFmt.StartsWith("p010", StringComparison.Ordinal) || p.PixFmt == "nv12" ? "4:2:0" : "";
            string full = p.ColorRange == "pc" ? L10n.T("livelli completi") : "";
            string level = p.VideoLevel <= 0 ? "" : p.VideoCodec == "hevc" ? (p.VideoLevel / 30.0).ToString("0.0", CultureInfo.InvariantCulture)
                : p.VideoCodec == "h264" ? (p.VideoLevel / 10.0).ToString("0.0", CultureInfo.InvariantCulture) : p.VideoCodec == "av1" ? $"{2 + (p.VideoLevel >> 2)}.{p.VideoLevel & 3}" : "";
            string profile = p.VideoProfile is "" or "unknown" ? "" : " " + p.VideoProfile;
            string dv = p.DolbyVisionProfile <= 0 ? "" : L10n.T("profilo") + " " + p.DolbyVisionProfile + (p.DolbyVisionProfile is 8 or 10 && p.DolbyVisionCompat > 0 ? "." + p.DolbyVisionCompat : "")
                + (p.DolbyVisionLevel > 0 ? " · " + L10n.T("livello") + " " + p.DolbyVisionLevel : "");
            string light = p.MaxCll > 0 ? p.MaxCll.ToString("N0", It) + (p.MaxFall > 0 ? " / " + p.MaxFall.ToString("N0", It) : "") + " nit" : "";
            Add("Video",
                ("Risoluzione", Join(p.Width > 0 ? $"{p.Width} × {p.Height}" : "", p.Aspect > 0 ? p.Aspect.ToString("0.00", It) + ":1" : "")),
                ("Codec", Join(VideoCodecName(p.VideoCodec) + profile, level.Length > 0 ? L10n.T("livello") + " " + level : "")),
                ("Formato", Join(p.VideoBits > 0 ? p.VideoBits + " bit" : "", chroma)),
                ("Frequenza", p.Fps > 0 ? p.Fps.ToString("0.###", It) + " fps" + (p.Interlaced ? " " + L10n.T("interlacciato") : "") : ""),
                ("Colore", Join(range, gamut, full)),
                ("Dolby Vision", dv),
                ("Masterizzato a", p.MasterPeak > 0 ? p.MasterPeak.ToString("N0", It) + " nit" : ""),
                (p.MaxFall > 0 ? "MaxCLL / MaxFALL" : "MaxCLL", light),
                ("Bitrate medio", Average(videoAvg, about)),
                ("Minimo e massimo", now.LiveLow > 0 ? Kbps(now.LiveLow) + " – " + Kbps(now.LivePeak) : Live(0)));
        }

        // --- audio: la traccia che si sente, non la prima del file
        string outRate = rt.AudioOutRate > 0 ? "PCM " + (rt.AudioOutRate / 1000.0).ToString("0.#", It) + " kHz" : "";
        string output = rt.NoAudioOut ? L10n.T("L’uscita audio non risponde") : now.Bitstream ? "Bitstream"
            : outRate.Length > 0 ? Join(outRate, rt.AudioOutBits > 0 ? rt.AudioOutBits + " bit" : "",
                rt.AudioOutChannels > 0 ? PrettyChannels(rt.AudioOutChannels, "") : "") : "";
        string delay = now.DelayMs.ToString("+0;−0;0", It) + " ms", boost = now.BoostDb != 0 ? "+" + now.BoostDb + " dB" : "";
        if (now.External is { Length: > 0 } external)
            Add("Audio", ("Audio esterno", external.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? L10n.T("Streaming di rete") : Path.GetFileName(external)),
                ("Bitrate attuale", Live(now.LiveSeparateAudio)), ("Uscita", output), ("Dispositivo", MacSystem.DefaultOutputDeviceName()), ("Ritardo", delay), ("Volume", boost));
        else if (p.AudioCodec.Length > 0)
        {
            var track = now.Ordinal >= 0 && now.Ordinal < p.AudioStreams.Count ? p.AudioStreams[now.Ordinal]
                : p.AudioStreams.FirstOrDefault() ?? new ProbeData.AudioStream(p.AudioCodec, p.AudioProfile, p.AudioLayout, p.AudioChannels, p.AudioRate, p.AudioKbps, -1, 0, "");
            int live = now.LiveSeparateAudio > 0 ? now.LiveSeparateAudio : now.Live.GetValueOrDefault(track.Index);
            var others = p.AudioStreams.Where(a => a != track).Select(a => a.Kbps > 0 ? a.Kbps : now.Live.GetValueOrDefault(a.Index)).Where(k => k > 0).ToList();
            string language = track.Language is "" or "und" ? "" : L10n.T(CinecorePlayer2025.Utilities.SubtitleNameNormalizer.TryDetectLanguageLabel(track.Language) ?? track.Language);
            Add("Audio",
                ("Traccia", Join(language, p.AudioStreams.Count > 1 && now.Ordinal >= 0 ? (now.Ordinal + 1) + " " + L10n.T("di") + " " + p.AudioStreams.Count : "")),
                ("Codec", AudioCodecName(track.Codec, track.Profile)),
                ("Canali", track.Channels > 0 ? PrettyChannels(track.Channels, track.Layout) : ""),
                ("Campionamento", Join(track.Rate > 0 ? (track.Rate / 1000.0).ToString("0.#", It) + " kHz" : "", track.Bits > 0 ? track.Bits + " bit" : "")),
                ("Bitrate attuale", Live(live)), ("Bitrate medio", track.Kbps > 0 ? Average(track.Kbps) : now.Estimated ? Average(live, true) : ""),
                ("Altre tracce", others.Count is > 0 and <= 3 ? Join(others.Select(Kbps).ToArray()) : others.Count > 3 ? Kbps(others.Sum()) + " " + L10n.T("in tutto") : ""),
                ("Uscita", output), ("Dispositivo", MacSystem.DefaultOutputDeviceName()), ("Ritardo", delay), ("Volume", boost));
        }

        // --- riproduzione
        string engine = rt.Renderer.StartsWith("madvr", StringComparison.OrdinalIgnoreCase) ? "madVR"
            : rt.Renderer.StartsWith("mpcvr", StringComparison.OrdinalIgnoreCase) ? "MPC Video Renderer" : mpv ? "MPV" : rt.Renderer;
        // mpv dice "mpv v0.41.0-690-g1ac687d79": basta il numero.
        string version = Regex.Match(rt.RendererVersion, @"\d+(\.\d+)+").Value;
        string[] screen = MacSystem.DisplayMode(windowCenter.X, windowCenter.Y).Split(" · ");
        if (p.HasVideo && engine.Length > 0)
            Add("Renderer",
                ("Motore", version.Length > 0 ? engine + " " + version : engine),
                ("Decodifica", Decoding(rt.VideoDecoder)),
                ("Segnale al renderer", rt.VideoOut.Length > 0 && !rt.VideoOut.StartsWith("mpv", StringComparison.OrdinalIgnoreCase) ? Join(rt.VideoOut, rt.OutWidth > 0 && (rt.OutWidth != p.Width || rt.OutHeight != p.Height) ? $"{rt.OutWidth} × {rt.OutHeight}" : "") : ""),
                ("Immagine", now.Picture.Length > 0 ? char.ToUpperInvariant(now.Picture[0]) + now.Picture[1..] : ""),
                ("Schermo", screen[0].Replace("×", " × ")),
                ("Frequenza", screen.ElementAtOrDefault(1) ?? ""),
                ("Fotogrammi persi", rt.Dropped < 0 ? "" : rt.Dropped.ToString("N0", It)));

        // --- file o flusso di rete
        string ext = file != null && !web ? Path.GetExtension(file).TrimStart('.').ToUpperInvariant() : "";
        string container = web ? WebContainer(p)
            : ext switch { "MKV" => "Matroska", "MP4" or "M4V" => "MP4", "TS" or "M2TS" => "MPEG-TS", "" => "", _ => ext };
        double gb = size / 1024d / 1024d / 1024d;
        string sizeText = size <= 0 ? "" : gb >= 1 ? gb.ToString("0.0#", It) + " GB" : (size / 1024d / 1024d).ToString("0", It) + " MB";
        string origin = now.Stream.Length > 0 ? L10n.T(now.Stream) : file != null ? L10n.T(Origin(file)) : "";
        // Il totale si dice solo se c'e' anche il video: con il solo audio sembrava il bitrate del film.
        int liveAll = p.HasVideo && !now.Live.ContainsKey(p.VideoIndex) ? 0 : now.Live.Values.Sum() + (now.External == null ? now.LiveSeparateAudio : 0);
        static string Count(int n) => n > 0 ? n.ToString(It) : "";
        Add("File",
            ("Contenitore", container),
            ("Dimensioni", sizeText),
            ("Origine", origin),
            ("Bitrate attuale", Live(liveAll)),
            ("Bitrate medio", Average(total)),
            ("Scorta", now.BufferSeconds >= 0 ? now.BufferSeconds.ToString("0", It) + " s" : ""),
            ("Velocità di rete", now.BufferSeconds >= 0 && now.NetKbps > 0 ? Kbps(now.NetKbps) : ""),
            ("Capitoli", Count(p.Chapters.Count)),
            ("Tracce audio", Count(Math.Max(p.AudioStreams.Count, now.AudioTracks))),
            ("Sottotitoli", Count(Math.Max(p.SubtitleCount, now.SubtitleTracks))));

        string length = !(duration > 1) ? "" : duration >= 3600 ? $"{(int)(duration / 3600)} h {(int)(duration % 3600 / 60):00} min" : $"{(int)(duration / 60)} min {(int)(duration % 60):00} s";
        return (title, length, sections);
    }

    /// <summary>
    /// Chi decodifica il video. LAV dice "dxva2n", "d3d11 cb direct", "avcodec"; mpv "h264 (d3d11va)" o "(software)".
    /// Prima ogni decodifica hardware di mpv diversa da VideoToolbox risultava "software".
    /// </summary>
    private static string Decoding(string decoder)
    {
        string d = decoder.ToLowerInvariant();
        if (d.Length == 0 || d == "inactive") return "";
        if (d.Contains("software") || d.Contains("avcodec")) return L10n.T("Processore");
        string api = d.Contains("videotoolbox") ? "VideoToolbox" : d.Contains("d3d11") ? "D3D11" : d.Contains("d3d12") ? "D3D12" : d.Contains("dxva2") ? "DXVA2"
            : d.Contains("nvdec") ? "NVDEC" : d.Contains("cuvid") ? "NVIDIA CUVID" : d.Contains("vulkan") ? "Vulkan" : d.Contains("quicksync") || d.Contains("qsv") ? "Quick Sync" : "";
        return api.Length > 0 ? L10n.T("Scheda video") + " · " + api : "";
    }

    private static string WebContainer(ProbeData p)
    {
        string format = p.Format.ToLowerInvariant();
        // ffprobe chiama "matroska,webm" tutti e due: e' WebM solo con i suoi codec.
        if (format.Contains("matroska") || format.Contains("webm"))
            return p.VideoCodec is "vp8" or "vp9" or "av1" or "" && p.AudioCodec is "opus" or "vorbis" or "" ? "WebM" : "Matroska";
        return format.Contains("hls") ? "HLS" : format.Contains("dash") ? "DASH" : format.Contains("mp4") ? "MP4"
            : format.Contains("mpegts") ? "MPEG-TS" : p.Format.ToUpperInvariant();
    }

    internal static string Kbps(int kbps) => kbps >= 1000 ? (kbps / 1000d).ToString("0.0", It) + " Mbps" : kbps.ToString("0", It) + " kbps";

    private static string PrettyChannels(int ch, string layout) => Regex.Match(layout, @"^\d\.\d(\.\d)?") is { Success: true } m ? m.Value : ch switch { 1 => "1.0", 2 => "2.0", 3 => "2.1", 4 => "4.0", 5 => "4.1", 6 => "5.1", 7 => "6.1", 8 => "7.1", _ => $"{ch}ch" };

    private static string VideoCodecName(string c) => c switch
    {
        "" => "", "hevc" => "HEVC", "h264" => "H.264", "vp9" => "VP9", "av1" => "AV1", "mpeg2video" => "MPEG-2", "vc1" => "VC-1", "mpeg4" => "MPEG-4",
        _ => c.ToUpperInvariant(),
    };

    private static string AudioCodecName(string c, string profile) => c switch
    {
        "" => "",
        "truehd" => profile.Contains("Atmos", StringComparison.OrdinalIgnoreCase) ? "Dolby TrueHD Atmos" : "Dolby TrueHD",
        "eac3" => profile.Contains("Atmos", StringComparison.OrdinalIgnoreCase) ? "Dolby Digital Plus Atmos" : "Dolby Digital Plus",
        "ac3" => "Dolby Digital",
        "dts" => profile.Length > 0 && profile != "DTS" ? profile : "DTS",
        "aac" => "AAC", "flac" => "FLAC", "opus" => "Opus", "vorbis" => "Vorbis", "mp3" => "MP3", "alac" => "ALAC",
        _ when c.StartsWith("pcm", StringComparison.Ordinal) => "PCM",
        _ => c.ToUpperInvariant(),
    };

    /// <summary>Come DescribeOrigin: il tipo di disco da cui arriva il file (sul Mac il volume).</summary>
    private static string Origin(string path)
    {
        if (Uri.TryCreate(path, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https") return "Streaming di rete";
        try
        {
            string full = Path.GetFullPath(path);
            var drive = DriveInfo.GetDrives().Where(d => full.StartsWith(d.Name, PathText.Comparison)).OrderByDescending(d => d.Name.Length).FirstOrDefault();
#if CINECORE_WINDOWS
            string name = drive == null ? "" : drive.Name.TrimEnd('\\');
#else
            string name = drive == null || drive.Name == "/" ? "Macintosh HD" : Path.GetFileName(drive.Name.TrimEnd('/'));
#endif
            return drive?.DriveType switch
            {
                DriveType.Network => "Unità di rete " + name,
                DriveType.CDRom => "Disco ottico " + name,
                DriveType.Removable => "Unità rimovibile " + name,
                _ => "File locale",
            };
        }
        catch { return ""; }
    }
}

/// <summary>Schermo e uscita audio del Mac (CoreGraphics, CoreAudio).</summary>
internal static class MacSystem
{
    private const string CG = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const string CA = "/System/Library/Frameworks/CoreAudio.framework/CoreAudio";
    private const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    [StructLayout(LayoutKind.Sequential)] private struct CGPoint { public double X, Y; }
#if CINECORE_WINDOWS
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public short SpecVersion, DriverVersion, Size, DriverExtra;
        public int Fields, X, Y, Orientation, FixedOutput;
        public short Color, Duplex, YResolution, TTOption, Collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FormName;
        public short LogPixels;
        public int Bits, Width, Height, DisplayFlags, Frequency;
        public int IcmMethod, IcmIntent, MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
    }
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettings(string device, int mode, ref DevMode devMode);
#endif
    [DllImport(CG)] private static extern int CGGetDisplaysWithPoint(CGPoint point, uint max, uint[] displays, out uint count);
    [DllImport(CG)] private static extern uint CGMainDisplayID();
    [DllImport(CG)] private static extern IntPtr CGDisplayCopyDisplayMode(uint display);
    [DllImport(CG)] private static extern void CGDisplayModeRelease(IntPtr mode);
    [DllImport(CG)] private static extern nuint CGDisplayModeGetPixelWidth(IntPtr mode);
    [DllImport(CG)] private static extern nuint CGDisplayModeGetPixelHeight(IntPtr mode);
    [DllImport(CG)] private static extern double CGDisplayModeGetRefreshRate(IntPtr mode);

    /// <summary>"2940×1912 · 60 Hz" come DescribeCurrentDisplayMode (lo schermo sotto la finestra).</summary>
    public static string DisplayMode(double x, double y)
    {
#if CINECORE_WINDOWS
        try
        {
            uint display = MacDisplayRate.DisplayAt(x, y);
            if (MacDisplayRate.DeviceName(display) is not { } device) return "";
            var mode = new DevMode { Size = (short)Marshal.SizeOf<DevMode>() };
            if (!EnumDisplaySettings(device, -1 /* ENUM_CURRENT_SETTINGS */, ref mode)) return "";
            double hz = MacDisplayRate.CurrentHz(display);
            if (hz <= 0) hz = mode.Frequency;
            if (Math.Abs(hz - Math.Round(hz)) < 0.004) hz = Math.Round(hz); // 164,999: e' 165
            return $"{mode.Width}×{mode.Height} · {hz.ToString("0.###", InfoBuilder.It)} Hz";
        }
        catch { return ""; }
#endif
        try
        {
            var ids = new uint[1];
            uint display = CGGetDisplaysWithPoint(new CGPoint { X = x, Y = y }, 1, ids, out uint n) == 0 && n > 0 ? ids[0] : CGMainDisplayID();
            IntPtr mode = CGDisplayCopyDisplayMode(display);
            if (mode == IntPtr.Zero) return "";
            try
            {
                double hz = CGDisplayModeGetRefreshRate(mode);
                // I pannelli ProMotion/Liquid Retina dichiarano 0: la frequenza fissa e' 60 Hz.
                if (hz <= 0) hz = 60;
                return $"{CGDisplayModeGetPixelWidth(mode)}×{CGDisplayModeGetPixelHeight(mode)} · {hz.ToString("0.###", InfoBuilder.It)} Hz";
            }
            finally { CGDisplayModeRelease(mode); }
        }
        catch { return ""; }
    }

    [StructLayout(LayoutKind.Sequential)] private struct PropertyAddress { public uint Selector, Scope, Element; }
    [DllImport(CA)] private static extern int AudioObjectGetPropertyData(uint id, ref PropertyAddress address, uint qualifierSize, IntPtr qualifier, ref uint size, out uint data);
    [DllImport(CA, EntryPoint = "AudioObjectGetPropertyData")] private static extern int AudioObjectGetPropertyDataPtr(uint id, ref PropertyAddress address, uint qualifierSize, IntPtr qualifier, ref uint size, out IntPtr data);
    [DllImport(CF)] private static extern long CFStringGetLength(IntPtr s);
    [DllImport(CF)] private static extern bool CFStringGetCString(IntPtr s, byte[] buffer, long size, uint encoding);
    [DllImport(CF)] private static extern void CFRelease(IntPtr p);

    private static uint FourCC(string s) => (uint)(s[0] << 24 | s[1] << 16 | s[2] << 8 | s[3]);

    /// <summary>
    /// Il dispositivo su cui suona l'audio: il VideoHost usa DirectSound di Wine, che va sull'uscita predefinita di macOS.
    /// Testo come su Windows ("DirectSound: nome"), che la scheda riduce al solo nome.
    /// </summary>
    public static string DefaultOutputDeviceName()
    {
#if CINECORE_WINDOWS
        string uid = MacAudioDevices.ConfiguredOutputUid;
        var output = MacAudioDevices.Outputs().Find(d => uid.Length > 0 ? d.Uid == uid : d.IsDefault);
        return output?.Name ?? "";
#endif
        try
        {
            var addr = new PropertyAddress { Selector = FourCC("dOut"), Scope = FourCC("glob"), Element = 0 };
            uint size = 4;
            if (AudioObjectGetPropertyData(1, ref addr, 0, IntPtr.Zero, ref size, out uint device) != 0 || device == 0) return "";
            var nameAddr = new PropertyAddress { Selector = FourCC("lnam"), Scope = FourCC("glob"), Element = 0 };
            size = (uint)IntPtr.Size;
            if (AudioObjectGetPropertyDataPtr(device, ref nameAddr, 0, IntPtr.Zero, ref size, out IntPtr cf) != 0 || cf == IntPtr.Zero) return "";
            try
            {
                var buf = new byte[1024];
                return CFStringGetCString(cf, buf, buf.Length, 0x08000100) ? System.Text.Encoding.UTF8.GetString(buf, 0, Array.IndexOf(buf, (byte)0) is var z and >= 0 ? z : buf.Length) : "";
            }
            finally { CFRelease(cf); }
        }
        catch { return ""; }
    }
}
