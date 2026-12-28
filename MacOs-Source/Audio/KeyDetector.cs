#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace CinecorePlayer2025.Audio
{
    /// <summary>
    /// Tonalita' di un brano: cromagramma (energia per nota, 65 Hz - 2 kHz) confrontato con i profili di
    /// Krumhansl-Kessler delle 24 tonalita'. Basta per il missaggio armonico (ruota di Camelot): due brani in
    /// tonalita' vicine si sovrappongono senza stonare.
    /// </summary>
    internal static class KeyDetector
    {
        // [NOI, 2026-11-25] Rifatto per avere tonalita' sicure (prima "tonalita' incerta" su quasi tutto il pop/rock):
        // picchi dello spettro invece di tutte le righe (la batteria non sporca piu' le note), accordatura stimata dal
        // brano, ogni picco conta anche per le fondamentali di cui puo' essere armonico (come l'HPCP), due profili di
        // tonalita' insieme (Krumhansl-Kessler e Temperley). La sicurezza non e' piu' una formula sullo scarto fra le
        // prime due: e' quanto i pezzi di ~8 s del brano, letti uno per uno, danno la stessa tonalita'.
        private const int Fft = 8192, Hop = 4096;
        private static readonly double[] Major = { 6.35, 2.23, 3.48, 2.33, 4.38, 4.09, 2.52, 5.19, 2.39, 3.66, 2.29, 2.88 };
        private static readonly double[] Minor = { 6.33, 2.68, 3.52, 5.38, 2.60, 3.53, 2.54, 4.75, 3.98, 2.69, 3.34, 3.17 };
        private static readonly double[] TemperleyMajor = { 0.748, 0.060, 0.488, 0.082, 0.670, 0.460, 0.096, 0.715, 0.104, 0.366, 0.057, 0.400 };
        private static readonly double[] TemperleyMinor = { 0.712, 0.084, 0.474, 0.618, 0.049, 0.460, 0.105, 0.747, 0.404, 0.067, 0.133, 0.330 };
        private static readonly string[] Names = { "C", "C#", "D", "Eb", "E", "F", "F#", "G", "Ab", "A", "Bb", "B" };
        private const double MinHz = 80, MaxHz = 5000, SegmentSeconds = 8;
        private static readonly double[] HarmonicWeight = { 1, 0.6, 0.36, 0.22 };

        /// <summary>
        /// Rilevatore esterno (sul Mac libKeyFinder di Mixxx, vedi MacKeyFinder): tonalita' del brano e dei suoi pezzi da
        /// 15 s, stessa numerazione (-1 = silenzio). Null o fallito: si usa il rilevatore qui sotto.
        /// </summary>
        public static Func<float[], int, (int Key, int[] Segments)?>? External { get; set; }

        /// <summary>Tonalita' (0-11 maggiori da Do, 12-23 minori da Do) e sicurezza (0-1), o (-1, 0).</summary>
        public static (int Key, double Confidence) Detect(IReadOnlyList<float> samples, int rate)
        {
            if (rate <= 0 || samples.Count < Fft * 4) return (-1, 0);
            if (External is { } external)
            {
                (int Key, int[] Segments)? found = null;
                try { found = external(samples as float[] ?? samples.ToArray(), rate); } catch { }
                if (found is { } result)
                {
                    if (result.Key < 0) return (-1, 0);
                    // libKeyFinder legge il brano intero (i pezzi brevi sono per natura piu' ballerini): la sua tonalita' e'
                    // sicura, e la stabilita' fra i pezzi dice quanto. Stessa tonalita' 1, relativa 0,75, vicina sulla ruota 0,5.
                    double same = 0; int pieces = 0;
                    foreach (int k in result.Segments)
                    {
                        if (k < 0) continue;
                        pieces++;
                        if (k == result.Key) same += 1;
                        else if (Relative(k) == result.Key) same += 0.75;
                        else if (Compatibility(k, result.Key) == 2) same += 0.5;
                    }
                    double stability = pieces > 0 ? same / pieces : 1;
                    return (result.Key, Math.Round(0.55 + 0.45 * stability, 2));
                }
            }
            var window = new double[Fft];
            for (int i = 0; i < Fft; i++) window[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (Fft - 1));
            int lo = Math.Max(2, (int)(MinHz * Fft / rate)), hi = Math.Min(Fft / 2 - 2, (int)(MaxHz * Fft / rate));
            var re = new double[Fft]; var im = new double[Fft]; var mag = new double[Fft / 2];
            // Primo giro: i picchi di ogni finestra (frequenza, peso). Il secondo li conta dopo aver stimato l'accordatura.
            var frames = new List<(double Hz, double W)[]>();
            double tuneRe = 0, tuneIm = 0;
            for (int offset = 0; offset + Fft <= samples.Count; offset += Hop)
            {
                for (int i = 0; i < Fft; i++) { re[i] = samples[offset + i] * window[i]; im[i] = 0; }
                BeatTracker.Transform(re, im);
                double max = 0;
                for (int k = lo - 1; k <= hi + 1; k++) { mag[k] = Math.Sqrt(re[k] * re[k] + im[k] * im[k]); if (mag[k] > max) max = mag[k]; }
                if (max < 1e-4) { frames.Add(Array.Empty<(double, double)>()); continue; } // silenzio
                var peaks = new List<(double, double)>();
                double floor = max * 0.01; // 40 dB sotto il picco piu' forte della finestra
                for (int k = lo; k <= hi; k++)
                {
                    double m = mag[k];
                    if (m < floor || m <= mag[k - 1] || m < mag[k + 1]) continue;
                    // Posizione fine del picco (parabola sui logaritmi).
                    double a = Math.Log(mag[k - 1] + 1e-12), b = Math.Log(m + 1e-12), c = Math.Log(mag[k + 1] + 1e-12);
                    double den = a - 2 * b + c, shift = den < 0 ? Math.Clamp(0.5 * (a - c) / den, -0.5, 0.5) : 0;
                    double hz = (k + shift) * rate / (double)Fft;
                    // Peso compresso: le note piano contano, una nota forte non schiaccia le altre.
                    double w = Math.Log(1 + 100 * m / max);
                    peaks.Add((hz, w));
                    double cents = 1200 * Math.Log2(hz / 440.0);
                    double phase = 2 * Math.PI * cents / 100;
                    tuneRe += w * Math.Cos(phase); tuneIm += w * Math.Sin(phase);
                }
                frames.Add(peaks.ToArray());
            }
            if (frames.Count < 4) return (-1, 0);
            // Accordatura del brano (scarto dal La 440 in centesimi, -50..50).
            double tuning = Math.Atan2(tuneIm, tuneRe) / (2 * Math.PI) * 100;
            double reference = 440 * Math.Pow(2, tuning / 1200);

            int perSegment = Math.Max(4, (int)Math.Round(SegmentSeconds * rate / Hop));
            var total = new double[12];
            var segments = new List<double[]>();
            var segment = new double[12]; int inSegment = 0, voiced = 0;
            var frame = new double[12];
            foreach (var peaks in frames)
            {
                Array.Clear(frame);
                foreach (var (hz, w) in peaks)
                    for (int h = 0; h < HarmonicWeight.Length; h++)
                    {
                        double f0 = hz / (h + 1);
                        if (f0 < MinHz / 2) break;
                        double semis = 12 * Math.Log2(f0 / reference) + 69;
                        double nearest = Math.Round(semis), d = semis - nearest;
                        if (Math.Abs(d) > 0.5) continue;
                        double cos = Math.Cos(Math.PI * d); // 1 al centro della nota, 0 a mezzo semitono
                        frame[((int)nearest % 12 + 12) % 12] += w * HarmonicWeight[h] * cos * cos;
                    }
                double peak = frame.Max();
                if (peak > 0)
                {
                    // Ogni finestra pesa uguale: i passaggi forti non decidono da soli la tonalita'.
                    for (int pc = 0; pc < 12; pc++) { double v = frame[pc] / peak; segment[pc] += v; total[pc] += v; }
                    voiced++;
                }
                if (++inSegment == perSegment) { segments.Add(segment); segment = new double[12]; inSegment = 0; }
            }
            if (inSegment > perSegment / 2) segments.Add(segment);
            if (voiced < 4) return (-1, 0);

            var (bestKey, best, rival) = Best(total);
            if (bestKey < 0 || best < 0.3) return (-1, 0);
            // Sicurezza: quanti pezzi del brano confermano la tonalita' (la relativa, stesse note, vale mezzo).
            double agree = 0, counted = 0;
            foreach (var seg in segments)
            {
                if (seg.Sum() <= 0) continue;
                var (k, r, _) = Best(seg);
                if (k < 0) continue;
                counted++;
                if (k == bestKey) agree += 1;
                else if (Relative(k) == bestKey) agree += 0.5;
            }
            double agreement = counted > 0 ? agree / counted : 0;
            if (Environment.GetEnvironmentVariable("CINECORE_KEY_DEBUG") == "1")
            {
                double sum = total.Sum();
                Console.Error.WriteLine($"[key] accordatura {tuning:0} cent, croma " + string.Join(" ", Enumerable.Range(0, 12).Select(i => Names[i] + "=" + (total[i] / sum * 100).ToString("0"))));
                Console.Error.WriteLine("[key] pezzi " + string.Join(" ", segments.Where(x => x.Sum() > 0).Select(x => Name(Best(x).Key))) + $" | {Name(bestKey)} {best:0.00} rivale {rival:0.00} accordo {agreement:0.00}");
            }
            // Lo scarto dalla migliore tonalita' con note diverse (la relativa non conta come rivale).
            double margin = Math.Clamp((best - rival) / 0.25, 0, 1);
            double confidence = Math.Clamp(0.65 * agreement + 0.35 * margin, 0, 1);
            return (bestKey, Math.Round(confidence, 2));
        }

        private static int Relative(int key) => key < 12 ? (key + 9) % 12 + 12 : (key % 12 + 3) % 12;

        private static (int Key, double Score, double Rival) Best(double[] chroma)
        {
            var score = new double[24];
            int bestKey = -1; double best = double.NegativeInfinity;
            for (int key = 0; key < 24; key++)
            {
                int tonic = key % 12;
                score[key] = key < 12
                    ? (Correlation(chroma, Major, tonic) + Correlation(chroma, TemperleyMajor, tonic)) / 2
                    : (Correlation(chroma, Minor, tonic) + Correlation(chroma, TemperleyMinor, tonic)) / 2;
                if (score[key] > best) { best = score[key]; bestKey = key; }
            }
            double rival = double.NegativeInfinity;
            for (int key = 0; key < 24; key++)
                if (key != bestKey && key != Relative(bestKey)) rival = Math.Max(rival, score[key]);
            return (bestKey, best, rival);
        }

        private static double Correlation(double[] chroma, double[] profile, int tonic)
        {
            double meanC = 0, meanP = 0;
            for (int i = 0; i < 12; i++) { meanC += chroma[i]; meanP += profile[i]; }
            meanC /= 12; meanP /= 12;
            double num = 0, dc = 0, dp = 0;
            for (int i = 0; i < 12; i++)
            {
                double c = chroma[(i + tonic) % 12] - meanC, p = profile[i] - meanP;
                num += c * p; dc += c * c; dp += p * p;
            }
            return dc > 0 && dp > 0 ? num / Math.Sqrt(dc * dp) : 0;
        }

        /// <summary>Numero della ruota di Camelot (1-12) e lettera (A minore, B maggiore).</summary>
        public static (int Number, char Letter) Camelot(int key)
        {
            int major = key < 12 ? key : (key % 12 + 3) % 12; // il relativo maggiore ha lo stesso numero
            return ((major * 7 % 12 + 7) % 12 + 1, key < 12 ? 'B' : 'A');
        }

        public static string CamelotText(int key) { if (key < 0) return ""; var (n, l) = Camelot(key); return n + l.ToString(); }

        public static string Name(int key) => key < 0 ? "" : Names[key % 12] + (key < 12 ? "" : "m");

        /// <summary>Quanto stanno bene insieme due tonalita': 2 uguale o adiacente sulla ruota, 1 accettabile, 0 stonano.</summary>
        public static int Compatibility(int a, int b)
        {
            if (a < 0 || b < 0) return 1;
            var (na, la) = Camelot(a); var (nb, lb) = Camelot(b);
            int step = Math.Min((na - nb + 12) % 12, (nb - na + 12) % 12);
            if (la == lb && step <= 1) return 2;
            if (la != lb && step == 0) return 2;          // relativa maggiore/minore
            if (la == lb && step == 2) return 1;          // due passi: ancora accettabile in un passaggio breve
            return 0;
        }
    }
}
