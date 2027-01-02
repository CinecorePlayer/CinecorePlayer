using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CinecoreMac;

/// <summary>
/// Bitrate vero di un flusso intorno al punto che si sta guardando. ffprobe legge i pacchetti a tratti che si toccano,
/// senza buchi ne' doppioni; il valore in un istante e' una media pesata dei secondi vicini, cosi' un fotogramma chiave
/// che entra o esce non fa saltare il numero. Si legge solo a pannello Info aperto.
/// </summary>
internal sealed class LiveBitrate
{
    /// <summary>Quanto passato si tiene, in secondi: e' anche la lunghezza del grafico.</summary>
    public const double History = 120;
    // Mezza larghezza della media pesata (un triangolo) e mezza finestra dell'audio.
    private const double Half = 4, AudioHalf = 5;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private readonly string _source;
    private readonly int _video;       // numero della traccia video, -1 se il flusso e' solo audio
    private readonly bool _network, _backfill;
    private readonly Dictionary<int, List<(double Time, long Size)>> _packets = new();
    private double _from, _to;         // tratto letto, in secondi di film
    private double _start;             // da dove contano i tempi del file (i TS spesso non partono da zero)
    private double _readSeconds = 1;   // quanto e' durata l'ultima lettura: in rete il salto puo' costare 15 s
    private bool _any, _ended;

    public string Source => _source;
    /// <summary>HLS: ffprobe non si sposta e legge dall'inizio. Il valore e' una stima del flusso, non del punto.</summary>
    public bool Estimated { get; }
    /// <summary>I due minuti prima ci sono (o non si leggono): il grafico si puo' mostrare.</summary>
    public bool HistoryReady { get; private set; }
    public bool Busy { get; private set; }

    public LiveBitrate(string source, int video)
    {
        _source = source; _video = video;
        _network = source.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || source.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        Estimated = source.Contains(".m3u8", StringComparison.OrdinalIgnoreCase) || source.Contains("hls_playlist", StringComparison.OrdinalIgnoreCase)
            || source.Contains("/manifest/hls", StringComparison.OrdinalIgnoreCase);
        // Il passato si legge solo dai dischi del computer: in rete sarebbero centinaia di MB tolti al film.
        _backfill = !_network && video >= 0 && OnFixedDisk(source);
        HistoryReady = !_backfill;
    }

    private static bool OnFixedDisk(string path)
    {
        try { return !path.StartsWith(@"\\", StringComparison.Ordinal) && new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).DriveType == DriveType.Fixed; }
        catch { return false; }
    }

    /// <summary>Legge quello che manca per <paramref name="position"/>. Vero se sono arrivati dati nuovi.</summary>
    public async Task<bool> AdvanceAsync(double position, CancellationToken ct)
    {
        if (Busy || (Estimated && _any)) return false;
        Busy = true;
        try
        {
            if (Estimated) return await ReadAsync(0, 12, null, ct);
            if (_any && (position < _from || position > _to + (_ended ? 3 : .5)))
            {
                // Salto fuori dal tratto letto: si riparte da li'.
                _packets.Clear(); _any = _ended = false; HistoryReady = !_backfill;
            }
            bool changed = false;
            double lead = Half + 1 + Math.Min(25, _readSeconds * 1.5);
            if (!_any)
            {
                double at = Math.Max(0, position - 1);
                _from = _to = at;
                changed = await ReadAsync(at, position + lead + 8, null, ct);
            }
            else if (!_ended && _to < position + lead) changed = await ReadAsync(_to, position + lead + 8, null, ct);
            if (_any && !HistoryReady)
            {
                double back = Math.Max(0, position - History - Half);
                if (back < _from) changed |= await ReadAsync(back, _from, _video, ct);
                HistoryReady = true;
            }
            Trim(position - History - Half - 30);
            return changed;
        }
        finally { Busy = false; }
    }

    private void Trim(double before)
    {
        if (before <= _from) return;
        foreach (var list in _packets.Values) list.RemoveAll(p => p.Time < before);
        _from = before;
    }

    private async Task<bool> ReadAsync(double from, double to, int? only, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        var read = await RunAsync(from, to, only, ct);
        // I tempi del file non partono da zero: la prima lettura era nel punto sbagliato, si rifa' in quello giusto.
        if (read is { } first && !Estimated && Math.Abs(first.Start - _start) > .5)
        {
            _start = first.Start;
            read = await RunAsync(from, to, only, ct);
        }
        if (read is not { } data || ct.IsCancellationRequested) return false;
        _readSeconds = clock.Elapsed.TotalSeconds;
        _start = data.Start;
        bool past = _any && to <= _from;
        int added = 0;
        double last = from;
        foreach (var (index, time, size) in data.Packets)
        {
            double t = time - _start;
            if (Estimated ? t >= to : t < from || t >= to) continue;
            if (!_packets.TryGetValue(index, out var list)) _packets[index] = list = new();
            list.Add((t, size)); added++;
            last = Math.Max(last, t);
        }
        foreach (var list in _packets.Values) list.Sort((a, b) => a.Time.CompareTo(b.Time));
        if (added == 0) { if (_any && !past) _ended = true; return false; }
        if (past) _from = from;
        else
        {
            if (!_any) _from = from;
            // Meno del richiesto: il film finisce li'.
            _ended = !Estimated && last < to - 1.5;
            _to = _ended || Estimated ? last : to;
        }
        _any = true;
        return true;
    }

    private async Task<(double Start, List<(int Index, double Time, long Size)> Packets)?> RunAsync(double from, double to, int? only, CancellationToken ct)
    {
        if (MacTools.Ffprobe is not { } exe || string.IsNullOrEmpty(_source)) return null;
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        // Un secondo in piu' alla fine: i pacchetti arrivano in ordine di decodifica, non di presentazione. La fine e'
        // assoluta: su WebM ffprobe atterra anche 10 s prima e una durata conterebbe da li'.
        string interval = Estimated ? "%+" + to.ToString("0.###", Inv)
            : (from + _start).ToString("0.###", Inv) + "%" + (to + _start + 1).ToString("0.###", Inv);
        foreach (string arg in new[] { "-v", "error", "-read_intervals", interval }) psi.ArgumentList.Add(arg);
        if (only is { } stream) { psi.ArgumentList.Add("-select_streams"); psi.ArgumentList.Add(stream.ToString(Inv)); }
        foreach (string arg in new[] { "-show_entries", "format=start_time:packet=stream_index,pts_time,dts_time,size", "-of", "csv", _source }) psi.ArgumentList.Add(arg);
        try
        {
            using var proc = Process.Start(psi);
            if (proc == null) return null;
            try { proc.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(_network ? 45 : 30));
            try
            {
                var errors = proc.StandardError.ReadToEndAsync(timeout.Token); // svuotato, se no ffprobe si blocca
                string output = await proc.StandardOutput.ReadToEndAsync(timeout.Token);
                await proc.WaitForExitAsync(timeout.Token);
                _ = errors;
                return await Task.Run(() => Parse(output));
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(); } catch { }
                return null;
            }
        }
        catch { return null; }
    }

    private static (double, List<(int, double, long)>) Parse(string csv)
    {
        double start = 0;
        var packets = new List<(int, double, long)>();
        foreach (string raw in csv.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var cells = raw.Split(',');
            if (cells[0] == "format" && cells.Length >= 2 && double.TryParse(cells[1], NumberStyles.Float, Inv, out double s)) start = s;
            else if (cells[0] == "packet" && cells.Length >= 5 && int.TryParse(cells[1], out int index)
                && (double.TryParse(cells[2], NumberStyles.Float, Inv, out double time) || double.TryParse(cells[3], NumberStyles.Float, Inv, out time))
                && long.TryParse(cells[4], NumberStyles.Integer, Inv, out long size))
                packets.Add((index, time, size));
        }
        return (start, packets);
    }

    /// <summary>kbps di ogni traccia audio e video a <paramref name="position"/> (chiave: numero della traccia nel file).</summary>
    public Dictionary<int, int> At(double position)
    {
        var result = new Dictionary<int, int>();
        foreach (var (index, list) in _packets)
        {
            double kbps = Estimated ? Between(list, double.MinValue, double.MaxValue)
                : index == _video ? Weighted(list, position) : Between(list, position - AudioHalf, position + AudioHalf);
            if (kbps > 0) result[index] = (int)Math.Round(kbps);
        }
        return result;
    }

    /// <summary>Il bitrate del video secondo per secondo fino a <paramref name="position"/>, dal piu' vecchio.</summary>
    public double[] Curve(double position)
    {
        if (Estimated || !_any || !HistoryReady || position > _to + 1 || !_packets.TryGetValue(_video, out var list)) return Array.Empty<double>();
        int seconds = (int)Math.Clamp(position - _from, 0, History);
        var curve = new double[seconds + 1];
        for (int i = 0; i <= seconds; i++) curve[i] = Weighted(list, position - seconds + i);
        return curve;
    }

    // Da un pacchetto all'altro, senza contare l'ultimo: una traccia a 640 kbps costanti da' 640, non 635 o 645.
    private static double Between(List<(double Time, long Size)> list, double lo, double hi)
    {
        int a = Find(list, lo), b = Find(list, hi) - 1;
        if (b - a < 20) return 0; // sottotitoli, copertine allegate, coda del film
        double span = list[b].Time - list[a].Time;
        long bytes = 0;
        for (int i = a; i < b; i++) bytes += list[i].Size;
        return span > .2 ? bytes * 8 / 1000.0 / span : 0;
    }

    private double Weighted(List<(double Time, long Size)> list, double at)
    {
        double lo = Math.Max(_from, at - Half), hi = Math.Min(_to, at + Half);
        if (hi - lo < 1) return 0;
        double sum = 0;
        for (int i = Find(list, lo); i < list.Count && list[i].Time < hi; i++) sum += list[i].Size * (Half - Math.Abs(list[i].Time - at));
        // Area del triangolo nel tratto letto: ai bordi la media resta giusta.
        double Area(double x) { double d = Math.Clamp(x - at, -Half, Half); return Half * d - Math.Sign(d) * d * d / 2; }
        double area = Area(hi) - Area(lo);
        return area > .5 ? sum * 8 / 1000.0 / area : 0;
    }

    private static int Find(List<(double Time, long Size)> list, double time)
    {
        int a = 0, b = list.Count;
        while (a < b) { int m = (a + b) / 2; if (list[m].Time < time) a = m + 1; else b = m; }
        return a;
    }
}
