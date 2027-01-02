#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace CinecorePlayer2025.Audio;

/// <summary>
/// [NOI, 2026-11-24] Ordine della coda per il mix, come lo farebbe un DJ: ogni coppia (fine di A, inizio di B) ha un costo
/// che dice quanto bene l'automix sa passare dall'uno all'altro, e si cerca il percorso piu' economico su tutta la coda
/// (non solo il brano piu' vicino ogni volta). Prima si ordinavano solo i brani col battito, per BPM medio, e tutti gli
/// altri (ambient, orchestrali: meta' di una libreria di colonne sonore) finivano ammucchiati in fondo.
/// </summary>
internal static partial class AutomixPlanner
{
    /// <summary>
    /// [NOI, 2026-11-25] Velocita' che porta B al tempo di A (null se troppo lontani), contando anche meta' e doppio tempo
    /// (140 e 70 BPM hanno gli stessi colpi). Lo usano il planner, il mix manuale e il motore: una sola regola.
    /// </summary>
    internal static double? MatchTempo(double bpmA, double bpmB, double tolerance = 0.06)
    {
        if (!(bpmA > 0) || !(bpmB > 0)) return null;
        foreach (double octave in new[] { 1.0, 2.0, 0.5 })
        {
            double ratio = bpmA / bpmB / octave;
            if (Math.Abs(ratio - 1) <= tolerance) return ratio;
        }
        return null;
    }

    /// <summary>
    /// Costo del passaggio da A a B (0 = ideale, ~3 = pessimo). Usa le stesse misure del planner: candidati a tempo, tonalita',
    /// note in comune (croma medio della coda di A e della testa di B), livello, carattere (percussioni o note) e battito.
    /// </summary>
    internal static double TransitionCost(TrackMixProfile a, TrackMixProfile b, AutomixPreferences s)
    {
        var rules = AutomixRuleSet.Default;
        double endAt = a.End > 0 ? Math.Min(a.Duration, a.End) : a.Duration;
        double position = Math.Max(0, endAt - 70), s0 = s.AutomixTrimSilence ? Math.Max(0, b.LeadIn) : 0;
        double cost = 0;
        bool beatA = a.Tail.Reliable && a.TailConfidence >= 1.8, beatB = b.Head.Reliable && b.HeadConfidence >= 1.8;

        // 1. Passaggio a tempo possibile (e sicuro: voci che non si scontrano, tonalita' non in conflitto).
        double matched = 0;
        if (beatA && beatB && double.IsFinite(endAt) && b.Duration > 8 && endAt > position + 1)
        {
            try
            {
                var exits = ExitCues(a, endAt, position);
                var entries = EntryCues(b, s0);
                var candidates = BarCandidates(a, b, endAt, position, s0, endAt, b.Duration, s.AutomixMode == "dj", s,
                    exits.OrderByDescending(c => c.Strength).FirstOrDefault(), exits, entries.OrderByDescending(c => c.Strength).FirstOrDefault(), entries, rules);
                var safe = candidates.Where(c => c.Vocal >= 0.45 && !(c.Key < 0.5 && c.Bars >= 4)).ToList();
                if (safe.Count > 0)
                {
                    double best = safe.Max(c => c.Score);
                    int bars = safe.Max(c => c.Bars);
                    matched = Math.Clamp((best - 2.4) / 1.2, 0, 1) * 0.5 + (bars >= 8 ? 0.5 : bars >= 4 ? 0.3 : 0.1);
                }
            }
            catch { }
        }
        cost += 1.2 - matched;   // 0,2 (a tempo, lungo e pulito) .. 1,2 (nessun passaggio a tempo)

        // 2. Armonia: Camelot se le tonalita' sono sicure, altrimenti le note in comune.
        int keyA = a.KeyConfidence >= 0.55 ? a.Key : -1, keyB = b.KeyConfidence >= 0.55 ? b.Key : -1;
        double chroma = ChromaSimilarity(a.TailMusic, b.HeadMusic);
        if (keyA >= 0 && keyB >= 0)
            cost += AutomixRules.CamelotTier(keyA, keyB) switch { 0 => 0, 1 => 0.15, 2 => 0.3, 3 => 0.45, _ => 0.7 };
        else if (double.IsFinite(chroma))
            cost += Math.Clamp((0.9 - chroma) / 0.3, 0, 1) * 0.5;
        else cost += 0.25;

        // 3. Livello: la fine di A e l'inizio di B (corpo del brano entro 6 dB = nessun salto).
        double la = MeanLevel(a, endAt - 12, endAt - 1), lb = MeanLevel(b, s0, s0 + 12);
        if (double.IsFinite(la) && double.IsFinite(lb)) cost += Math.Min(0.6, Math.Abs(la - lb) / 6 * 0.3);
        if (double.IsFinite(a.BodyDb) && double.IsFinite(b.BodyDb)) cost += Math.Min(0.4, Math.Abs(a.BodyDb - b.BodyDb) / 8 * 0.2);

        // 4. Carattere: percussioni e note della coda di A contro la testa di B (un pezzo ritmato dopo un notturno salta).
        var (pa, ta) = Texture(a.TailMusic); var (pb, tb) = Texture(b.HeadMusic);
        if (double.IsFinite(pa) && double.IsFinite(pb)) cost += Math.Min(0.6, Math.Abs(pa - pb) * 1.5);
        if (double.IsFinite(ta) && double.IsFinite(tb)) cost += Math.Min(0.3, Math.Abs(ta - tb) * 0.8);

        // 5. Battito: uno si' e uno no si fa (Incrocio, Dissolvenza) ma costa un po'; due tempi lontani costano in proporzione.
        if (beatA != beatB) cost += 0.3;
        else if (beatA && matched == 0 && a.TailBpm > 0 && b.HeadBpm > 0)
        {
            double r = b.HeadBpm / a.TailBpm;
            double off = new[] { 1.0, 2.0, 0.5 }.Min(m => Math.Abs(Math.Log(r / m)));
            cost += Math.Min(0.5, off / 0.15 * 0.5);
        }
        return cost;
    }

    private static (double Percussion, double Tonal) Texture(MusicalMap? map)
    {
        if (map == null || map.Frames.Length == 0) return (double.NaN, double.NaN);
        return (map.Frames.Average(f => f.Percussion), map.Frames.Average(f => f.Tonal));
    }

    /// <summary>Coseno fra i croma medi (12 note) della coda di A e della testa di B; NaN se mancano.</summary>
    private static double ChromaSimilarity(MusicalMap? tail, MusicalMap? head)
    {
        static double[]? Mean(MusicalMap? m)
        {
            if (m == null || m.Frames.Length == 0) return null;
            var sum = new double[12]; int n = 0;
            foreach (var f in m.Frames)
            {
                if (f.Chroma is not { Length: 12 } c) continue;
                for (int i = 0; i < 12; i++) sum[i] += c[i];
                n++;
            }
            return n > 0 ? sum : null;
        }
        var x = Mean(tail); var y = Mean(head);
        if (x == null || y == null) return double.NaN;
        double dot = 0, nx = 0, ny = 0;
        for (int i = 0; i < 12; i++) { dot += x[i] * y[i]; nx += x[i] * x[i]; ny += y[i] * y[i]; }
        return nx > 0 && ny > 0 ? dot / Math.Sqrt(nx * ny) : double.NaN;
    }

    /// <summary>
    /// Ordine dei brani (indici di <paramref name="tracks"/>) a partire da <paramref name="start"/> (il brano in corso, puo'
    /// mancare): percorso goloso e poi migliorato spostando brani e rovesciando tratti finche' il costo totale scende.
    /// I brani senza profilo restano in fondo, nell'ordine dato.
    /// </summary>
    internal static List<int> OrderForMixing(TrackMixProfile? start, IReadOnlyList<TrackMixProfile?> tracks, AutomixPreferences s,
        Action<string>? log = null)
    {
        var known = Enumerable.Range(0, tracks.Count).Where(i => tracks[i] != null).ToList();
        var unknown = Enumerable.Range(0, tracks.Count).Where(i => tracks[i] == null).ToList();
        int n = known.Count;
        if (n < 2) return known.Concat(unknown).ToList();
        // Nodo 0 = brano in corso (fisso in testa), 1..n = brani da ordinare.
        var cost = new double[n + 1, n + 1];
        for (int i = 0; i <= n; i++)
            for (int j = 1; j <= n; j++)
            {
                if (i == j) continue;
                var from = i == 0 ? start : tracks[known[i - 1]];
                cost[i, j] = from == null ? 0 : TransitionCost(from, tracks[known[j - 1]]!, s);
            }
        double PathCost(List<int> p) { double c = cost[0, p[0]]; for (int k = 1; k < p.Count; k++) c += cost[p[k - 1], p[k]]; return c; }

        // Goloso dal brano in corso.
        var path = new List<int>();
        var left = Enumerable.Range(1, n).ToHashSet();
        int at = 0;
        while (left.Count > 0)
        {
            int next = left.OrderBy(j => cost[at, j]).First();
            path.Add(next); left.Remove(next); at = next;
        }
        double original = PathCost(Enumerable.Range(1, n).ToList()), greedy = PathCost(path), total = greedy;
        // Miglioramento: sposta un brano (o un tratto di 2-3) altrove, oppure rovescia un tratto; costi non simmetrici, si
        // ricalcola il percorso intero (n <= 80: pochi millisecondi).
        for (int round = 0; round < 40; round++)
        {
            bool improved = false;
            for (int len = 1; len <= 3; len++)
                for (int i = 0; i + len <= path.Count; i++)
                {
                    var block = path.GetRange(i, len);
                    var rest = path.Take(i).Concat(path.Skip(i + len)).ToList();
                    for (int k = 0; k <= rest.Count; k++)
                    {
                        if (k == i) continue;
                        var trial = rest.Take(k).Concat(block).Concat(rest.Skip(k)).ToList();
                        double c = PathCost(trial);
                        if (c < total - 1e-9) { path = trial; total = c; improved = true; break; }
                    }
                }
            for (int i = 0; i < path.Count - 1; i++)
                for (int j = i + 1; j < path.Count; j++)
                {
                    var trial = path.ToList(); trial.Reverse(i, j - i + 1);
                    double c = PathCost(trial);
                    if (c < total - 1e-9) { path = trial; total = c; improved = true; }
                }
            if (!improved) break;
        }
        log?.Invoke(FormattableString.Invariant($"[automix] ordine: {n} brani, costo medio per passaggio {original / n:0.00} (coda) -> {greedy / n:0.00} (goloso) -> {total / n:0.00}"));
        return path.Select(p => known[p - 1]).Concat(unknown).ToList();
    }
}
