#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace CinecorePlayer2025.Audio;

/// <summary>
/// [NOI, 2026-11-26] Punti di contatto fra i due brani misurati sul suono vero, nel tratto in cui si sovrappongono (richiesta
/// dell'utente: "trovare il maggior numero possibile di contatti per creare un buon mix, se non riesci fade"). Prima il
/// planner si fidava solo dei profili: sul banco di 14 coppie i colpi erano sfasati di mezzo battito in 10 passaggi e il
/// volume aveva buchi fino a -20 dB.
/// Tre misure per candidato: colpi (dove cadono gli attacchi di B rispetto a quelli di A, e di quanto spostare B perche'
/// coincidano), armonia (cromagramma dei due tratti) e volume (buco della somma a potenza costante).
/// </summary>
internal sealed class AutomixContacts
{
    private const int Rate = 11025;
    // Passi esatti in campioni: con 0,005 s "tondi" (55 campioni sono 4,989 ms) l'errore si accumulava sulla distanza
    // dall'inizio del tratto letto (70 ms a 47 s) e la correzione spostava B senza motivo (Ether Disco -> Stringed Disco).
    private const int HopSamples = 55, ChromaHopSamples = 1102;
    private const double Hop = HopSamples / (double)Rate;              // ~5 ms
    private const double ChromaHop = ChromaHopSamples / (double)Rate;  // ~100 ms

    private readonly double _aFrom, _bFrom;
    private readonly float[] _onsetA, _onsetB;       // attacchi (alte + basse) per passo di 5 ms
    private readonly double[][] _chromaA, _chromaB;  // 12 note per passo di 100 ms
    private readonly double[] _energyA, _energyB;    // potenza per passo di 100 ms

    /// <summary>Secondi minimi su cui si confrontano le casse.</summary>
    public const double BeatWindow = 12;

    /// <summary>Voto dei colpi quando uno dei due tratti non ha battito (nessun allineamento da verificare).</summary>
    public const double NeutralBeat = 0.6;

    internal sealed record Result(double LagSeconds, double Beat, double Harmony, double HoleDb, double Score)
    {
        public override string ToString() => FormattableString.Invariant($"colpi {Beat:0.00} (sposta B {LagSeconds * 1000:+0;-0} ms) armonia {Harmony:0.00} buco {HoleDb:0.0} dB -> {Score:0.00}");
    }

    private AutomixContacts(double aFrom, float[] a, double bFrom, float[] b)
    {
        _aFrom = aFrom; _bFrom = bFrom;
        _onsetA = Onsets(a); _onsetB = Onsets(b);
        (_chromaA, _energyA) = Chroma(a);
        (_chromaB, _energyB) = Chroma(b);
    }

    /// <summary>Legge A da <paramref name="aFrom"/> a <paramref name="aTo"/> e B da <paramref name="bFrom"/> a <paramref name="bTo"/> (secondi).</summary>
    public static AutomixContacts? Load(string fromPath, string toPath, double aFrom, double aTo, double bFrom, double bTo)
    {
        try
        {
            var a = Read(fromPath, aFrom, aTo - aFrom);
            var b = Read(toPath, bFrom, bTo - bFrom);
            if (a.Length < Rate * 2 || b.Length < Rate * 2) return null;
            return new AutomixContacts(aFrom, a, bFrom, b);
        }
        catch { return null; }
    }

    private static float[] Read(string path, double from, double seconds)
    {
        using var decoder = new CinecoreAudioDecoder(path, Rate, 1, start: Math.Max(0, from));
        var result = new float[(int)(Math.Max(0, seconds) * Rate)];
        int filled = 0;
        var buffer = new float[8192];
        while (filled < result.Length)
        {
            int got = decoder.Read(buffer, out _);
            if (got <= 0) break;
            int copy = Math.Min(got, result.Length - filled);
            Array.Copy(buffer, 0, result, filled, copy);
            filled += copy;
        }
        return filled == result.Length ? result : result.AsSpan(0, filled).ToArray();
    }

    /// <summary>
    /// Contatti del passaggio A[<paramref name="a0"/>, +<paramref name="length"/>] con B da <paramref name="b0"/> a velocita'
    /// <paramref name="ratio"/>; <paramref name="period"/> = battito di A (s). Il ritardo restituito va SOMMATO a b0.
    /// </summary>
    public Result Measure(double a0, double length, double b0, double ratio, double period)
    {
        // ---- colpi: correlazione degli attacchi sul tempo di A, ritardi entro poco piu' di mezzo battito
        double lagSeconds = 0, beat = 0;
        // Almeno 12 s: su un passaggio breve le casse sono poche e la stima balla.
        // Al centro del passaggio, dove i due brani si sentono insieme (all'inizio B e' spesso un'intro senza cassa).
        double from = length > BeatWindow ? (length - BeatWindow) / 2 : 0;
        double beatA0 = a0 + from, beatB0 = b0 + from * ratio;
        int ia = (int)Math.Round((beatA0 - _aFrom) / Hop), n = (int)(BeatWindow / Hop);
        if (ia >= 0 && period > 0.2 && n > 200)
        {
            var x = new double[n]; var y = new double[n];
            for (int k = 0; k < n; k++)
            {
                int ka = ia + k;
                x[k] = ka < _onsetA.Length ? _onsetA[ka] : 0;
                double tb = (beatB0 - _bFrom) + k * Hop * ratio;
                int kb = (int)Math.Round(tb / Hop);
                y[k] = kb >= 0 && kb < _onsetB.Length ? _onsetB[kb] : 0;
            }
            double mx = x.Average(), my = y.Average();
            for (int k = 0; k < n; k++) { x[k] -= mx; y[k] -= my; }
            double nx = Math.Sqrt(x.Sum(v => v * v)), ny = Math.Sqrt(y.Sum(v => v * v));
            int maxLag = (int)Math.Round(period * 0.55 / Hop);
            // Ritmo di ciascun tratto: autocorrelazione al battito. Se uno dei due non ha un battito (intro senza cassa,
            // pad), l'allineamento dei colpi non conta: voto neutro e nessuno spostamento.
            // Anche ogni 2 e 4 battiti: nell'hip-hop e nel pop lento la cassa non batte su ogni battito (Booty Call, 88 BPM).
            double Rhythm(double[] v, double norm)
            {
                double best = 0;
                foreach (int m in new[] { 1, 2, 4 })
                {
                    int p = (int)Math.Round(m * period / Hop); double s = 0;
                    for (int k = 0; k + p < v.Length; k++) s += v[k] * v[k + p];
                    if (norm > 1e-9) best = Math.Max(best, s / (norm * norm));
                }
                return best;
            }
            if (nx > 1e-9 && ny > 1e-9 && Math.Min(Rhythm(x, nx), Rhythm(y, ny)) < 0.12) { beat = NeutralBeat; nx = 0; }
            if (nx > 1e-9 && ny > 1e-9)
            {
                double C(int lag)
                {
                    double s = 0;
                    for (int k = Math.Max(0, -lag); k < n && k + lag < n; k++) s += x[k] * y[k + lag];
                    return s / (nx * ny);
                }
                double best = double.NegativeInfinity; int bestLag = 0;
                for (int lag = -maxLag; lag <= maxLag; lag++) { double c = C(lag); if (c > best) { best = c; bestLag = lag; } }
                int half = bestLag + (bestLag <= 0 ? 1 : -1) * (int)Math.Round(period * 0.5 / Hop);
                double opposite = C(half);
                // Netto: la correlazione al ritardo giusto alta e ben sopra quella a mezzo battito (il doppio colpo).
                beat = Math.Clamp(best / 0.2, 0, 1) * Math.Clamp((best - Math.Max(0, opposite)) / Math.Max(1e-9, best) * 2, 0, 1);
                // Attacco di B che arriva DOPO quello di A (ritardo positivo): B va fatto partire piu' avanti.
                lagSeconds = bestLag * Hop * ratio;
            }
        }
        // ---- armonia e volume: passi da 100 ms, pesati dove suonano entrambi
        var va = new double[12]; var vb = new double[12];
        var gaps = new List<double>();
        int steps = (int)(length / ChromaHop);
        double preA = Level(_energyA, (a0 - _aFrom) / ChromaHop - 20, 20), postB = Level(_energyB, (b0 - _bFrom + length * ratio) / ChromaHop, 20);
        for (int k = 0; k < steps; k++)
        {
            int ka = (int)Math.Round((a0 - _aFrom) / ChromaHop) + k;
            int kb = (int)Math.Round((b0 - _bFrom + k * ChromaHop * ratio) / ChromaHop);
            if (ka < 0 || ka >= _energyA.Length || kb < 0 || kb >= _energyB.Length) continue;
            double ea = _energyA[ka], eb = _energyB[kb], w = Math.Min(ea, eb);
            for (int c = 0; c < 12; c++) { va[c] += _chromaA[ka][c] * w; vb[c] += _chromaB[kb][c] * w; }
            // Somma a potenza costante (dissolvenza a S): quanto scende rispetto alla retta fra prima e dopo.
            double u = (k + 0.5) / steps, ga = Math.Cos(u * Math.PI / 2), gb = Math.Sin(u * Math.PI / 2);
            double sum = 10 * Math.Log10(ga * ga * ea + gb * gb * eb + 1e-12);
            double line = preA + (postB - preA) * u;
            gaps.Add(line - sum);
        }
        double harmony = Cosine(va, vb);
        double hole = gaps.Count > 0 ? gaps.OrderByDescending(g => g).ElementAt(Math.Min(gaps.Count - 1, gaps.Count / 20)) : 0;
        double harmonyQ = Math.Clamp((harmony + 0.1) / 0.6, 0, 1);
        double holeQ = Math.Clamp(1 - (hole - 3) / 6, 0, 1);
        double score = 0.45 * beat + 0.35 * harmonyQ + 0.2 * holeQ;
        return new Result(lagSeconds, beat, harmony, hole, score);
    }

    private static double Level(double[] energy, double from, int count)
    {
        double sum = 0; int n = 0;
        for (int k = (int)Math.Max(0, from); k < Math.Min(energy.Length, from + count); k++) { sum += energy[k]; n++; }
        return 10 * Math.Log10((n > 0 ? sum / n : 0) + 1e-12);
    }

    private static double Cosine(double[] a, double[] b)
    {
        double ma = a.Average(), mb = b.Average(), dot = 0, na = 0, nb = 0;
        for (int i = 0; i < 12; i++) { dot += (a[i] - ma) * (b[i] - mb); na += (a[i] - ma) * (a[i] - ma); nb += (b[i] - mb) * (b[i] - mb); }
        return na > 0 && nb > 0 ? dot / Math.Sqrt(na * nb) : 0;
    }

    /// <summary>
    /// Attacchi della cassa (20-150 Hz), un valore ogni 5 ms. Solo le basse: con tutte le frequenze charleston e rullante in
    /// levare davano un secondo picco a mezzo battito e la correzione spostava B dalla parte sbagliata (banco 26/11).
    /// </summary>
    private static float[] Onsets(float[] x)
    {
        const int n = 512;
        int hop = HopSamples, frames = Math.Max(0, (x.Length - n) / hop);
        var window = new double[n];
        for (int i = 0; i < n; i++) window[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (n - 1));
        var re = new double[n]; var im = new double[n];
        int low = Math.Max(2, (int)Math.Round(150.0 * n / Rate));
        var prev = new double[low + 1];
        var result = new float[frames];
        for (int f = 0; f < frames; f++)
        {
            for (int i = 0; i < n; i++) { re[i] = x[f * hop + i] * window[i]; im[i] = 0; }
            BeatTracker.Transform(re, im);
            double flux = 0;
            for (int k = 1; k <= low; k++)
            {
                double m = Math.Log(1 + 100 * Math.Sqrt(re[k] * re[k] + im[k] * im[k]));
                if (m > prev[k]) flux += m - prev[k];
                prev[k] = m;
            }
            result[f] = (float)flux;
        }
        return result;
    }

    /// <summary>Cromagramma (80 Hz - 2 kHz) ed energia, un valore ogni 100 ms.</summary>
    private static (double[][] Chroma, double[] Energy) Chroma(float[] x)
    {
        const int n = 2048;
        int hop = ChromaHopSamples, frames = Math.Max(0, (x.Length - n) / hop + 1);
        var window = new double[n];
        for (int i = 0; i < n; i++) window[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (n - 1));
        var pitch = new int[n / 2];
        for (int k = 0; k < n / 2; k++)
        {
            double hz = k * Rate / (double)n;
            pitch[k] = hz < 80 || hz > 2000 ? -1 : ((int)Math.Round(12 * Math.Log2(hz / 440.0)) % 12 + 12) % 12;
        }
        var chroma = new double[frames][]; var energy = new double[frames];
        var re = new double[n]; var im = new double[n];
        for (int f = 0; f < frames; f++)
        {
            double e = 0;
            for (int i = 0; i < n; i++)
            {
                int at = f * hop + i;
                double v = at < x.Length ? x[at] : 0;
                e += v * v; re[i] = v * window[i]; im[i] = 0;
            }
            energy[f] = e / n;
            BeatTracker.Transform(re, im);
            var c = new double[12];
            for (int k = 1; k < n / 2; k++) if (pitch[k] >= 0) c[pitch[k]] += Math.Sqrt(re[k] * re[k] + im[k] * im[k]);
            double max = c.Max();
            if (max > 0) for (int i = 0; i < 12; i++) c[i] /= max;
            chroma[f] = c;
        }
        return (chroma, energy);
    }
}
