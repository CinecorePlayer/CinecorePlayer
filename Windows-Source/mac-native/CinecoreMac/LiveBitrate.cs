using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CinecoreMac;

/// <summary>
/// Bitrate in tempo reale, come il PacketRateSampler della 0.3.6: ffprobe legge i pacchetti di un flusso nei due
/// secondi che seguono la posizione di riproduzione e ne somma le dimensioni. Vale per i file, per YouTube (video e
/// audio sono due indirizzi separati) e per i flussi di rete (DLNA, Jellyfin). Si misura solo a pannello Info aperto.
/// </summary>
internal static class LiveBitrate
{
    public const double WindowSeconds = 2.0;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>
    /// kbps di ogni traccia di <paramref name="source"/> (chiave: numero della traccia nel file) fra
    /// <paramref name="position"/> e due secondi dopo, in una lettura sola. Vuoto se non si puo' misurare (flusso non
    /// ricercabile, errore, tempo scaduto).
    /// </summary>
    public static async Task<Dictionary<int, int>> SampleAsync(string source, double position, CancellationToken ct)
    {
        var none = new Dictionary<int, int>();
        if (MacTools.Ffprobe is not { } exe || string.IsNullOrEmpty(source)) return none;
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        double from = Math.Max(0, position);
        // Un po' di margine oltre la finestra: i pacchetti arrivano in ordine di decodifica, non di presentazione.
        // HLS non si sposta: chiedere la posizione voleva dire scaricare tutto dall'inizio fin li'. Bastano i primi secondi.
        bool hls = source.Contains(".m3u8", StringComparison.OrdinalIgnoreCase) || source.Contains("hls_playlist", StringComparison.OrdinalIgnoreCase)
            || source.Contains("/manifest/hls", StringComparison.OrdinalIgnoreCase);
        // Fine assoluta, non una durata: su WebM ffprobe atterra sul punto di ricerca precedente (anche 10 s prima) e
        // "+3" contava da li', senza arrivare alla finestra voluta.
        string interval = hls ? "%+" + (WindowSeconds + 1).ToString("0.###", Inv)
            : from.ToString("0.###", Inv) + "%" + (from + WindowSeconds + 1).ToString("0.###", Inv);
        foreach (string arg in new[]
        {
            "-v", "error", "-read_intervals", interval,
            "-show_entries", "format=start_time:packet=stream_index,pts_time,size", "-of", "csv", source,
        })
            psi.ArgumentList.Add(arg);
        try
        {
            using var proc = Process.Start(psi);
            if (proc == null) return none;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            // In rete (YouTube 4K) il solo salto alla posizione costa ~15 s: la misura arriva piu' di rado, ma arriva.
            bool network = source.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || source.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            timeout.CancelAfter(TimeSpan.FromSeconds(network ? 30 : 10));
            var errors = proc.StandardError.ReadToEndAsync(timeout.Token); // svuotato, se no ffprobe si blocca
            string output;
            try
            {
                output = await proc.StandardOutput.ReadToEndAsync(timeout.Token);
                await proc.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(); } catch { }
                return none;
            }
            _ = errors;
            return Kbps(output, from);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return none;
        }
    }

    /// <summary>Somma i pacchetti presentati nella finestra; le posizioni dell'app partono da zero, quelle del file da start_time.</summary>
    internal static Dictionary<int, int> Kbps(string csv, double from)
    {
        double start = 0;
        var streams = new Dictionary<int, List<(double Pts, long Size)>>();
        foreach (string raw in csv.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var cells = raw.Split(',');
            if (cells[0] == "format" && cells.Length >= 2 && double.TryParse(cells[1], NumberStyles.Float, Inv, out double s)) start = s;
            else if (cells[0] == "packet" && cells.Length >= 4 && int.TryParse(cells[1], out int index)
                && double.TryParse(cells[2], NumberStyles.Float, Inv, out double pts)
                && long.TryParse(cells[3], NumberStyles.Integer, Inv, out long size))
            {
                if (!streams.TryGetValue(index, out var list)) streams[index] = list = new();
                list.Add((pts, size));
            }
        }
        var result = new Dictionary<int, int>();
        foreach (var (index, packets) in streams)
        {
            double lo = from + start;
            var inside = packets.Where(p => p.Pts >= lo && p.Pts < lo + WindowSeconds).ToList();
            // HLS (YouTube, alcuni server): ffprobe non salta alla posizione e legge dall'inizio della playlist. Si
            // misurano i primi due secondi letti: pacchetti veri dello stesso flusso, non la media dichiarata.
            if (inside.Count < 3 && packets.Count >= 3)
            {
                double first = packets.Min(p => p.Pts);
                inside = packets.Where(p => p.Pts < first + WindowSeconds).ToList();
            }
            // Troppo pochi pacchetti (fine del file, sottotitoli): nessun numero piuttosto che uno sbagliato.
            if (inside.Count >= 3) result[index] = (int)Math.Round(inside.Sum(p => p.Size) * 8.0 / 1000.0 / WindowSeconds);
        }
        return result;
    }
}
