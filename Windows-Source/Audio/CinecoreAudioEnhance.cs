#nullable enable
using System;

namespace CinecorePlayer2025.Audio
{
    // Cinecore Audio Engine · miglioramento del PCM (voce, volume costante, bassi, brillantezza).
    // Implementazione Cinecore, scritta da zero, senza librerie esterne.
    // Tutto in doppia precisione, come il resto della catena; i moduli spenti non costano nulla.

    internal enum EnhanceLevel { Off, Low, Medium, High }

    internal enum BassEnhance { Off, Low, Medium, High, Virtual }

    /// <summary>FFT complessa radix-2 sul posto, tabelle precalcolate per una dimensione.</summary>
    internal sealed class ComplexFft
    {
        private readonly int _n;
        private readonly int[] _rev;
        private readonly double[] _cos, _sin;

        public ComplexFft(int n)
        {
            if (n < 4 || (n & (n - 1)) != 0) throw new ArgumentException("potenza di 2", nameof(n));
            _n = n;
            _rev = new int[n];
            int bits = 0; while ((1 << bits) < n) bits++;
            for (int i = 0; i < n; i++)
            {
                int r = 0;
                for (int b = 0; b < bits; b++) if ((i & (1 << b)) != 0) r |= 1 << (bits - 1 - b);
                _rev[i] = r;
            }
            _cos = new double[n / 2]; _sin = new double[n / 2];
            for (int i = 0; i < n / 2; i++) { _cos[i] = Math.Cos(2 * Math.PI * i / n); _sin[i] = -Math.Sin(2 * Math.PI * i / n); }
        }

        /// <summary>Trasformata diretta (o inversa senza 1/N) di <paramref name="re"/> + i·<paramref name="im"/>.</summary>
        public void Transform(double[] re, double[] im, bool inverse)
        {
            int n = _n;
            for (int i = 0; i < n; i++)
            {
                int j = _rev[i];
                if (j > i) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); }
            }
            double sign = inverse ? -1 : 1;
            for (int size = 2; size <= n; size <<= 1)
            {
                int half = size >> 1, step = n / size;
                for (int start = 0; start < n; start += size)
                {
                    for (int k = 0, t = 0; k < half; k++, t += step)
                    {
                        double wr = _cos[t], wi = _sin[t] * sign;
                        int a = start + k, b = a + half;
                        double xr = re[b] * wr - im[b] * wi, xi = re[b] * wi + im[b] * wr;
                        re[b] = re[a] - xr; im[b] = im[a] - xi;
                        re[a] += xr; im[a] += xi;
                    }
                }
            }
        }
    }

    /// <summary>
    /// Voce in primo piano (dialoghi chiari) per sorgenti stereo. STFT a finestre sovrapposte (radice di Hann, 75%):
    /// per ogni banda si stima la parte comune ai due canali, cioè il centro dove sta la voce
    /// (a = ½·(1 − √(|L−R|² / |L+R|²)): 0,5 se i canali coincidono, 0 se sono opposti),
    /// e la si rinforza solo nella banda del parlato e solo quando c'è voce. Il rilevatore guarda due cose: quanta
    /// energia della banda del parlato sta al centro, e quanto quell'energia pulsa al ritmo delle sillabe (3-8 al
    /// secondo: la voce va e viene di 10-20 dB, un accordo tenuto o un pad no).
    /// I guadagni per banda sono levigati nel tempo per non lasciare il "rumore musicale" tipico dei filtri spettrali.
    /// Latenza: una finestra (~21 ms a 48 kHz).
    /// </summary>
    internal sealed class DialogueEnhancer
    {
        private readonly int _n, _hop;
        private readonly ComplexFft _fft;
        private readonly double[] _window;
        private readonly double[] _inL, _inR, _accL, _accR, _outL, _outR;
        private readonly double[] _re, _im;
        private readonly double[] _weight;   // banda del parlato (0..1) per ogni bin
        private readonly double[] _gain;     // guadagno levigato per bin
        private readonly double[] _energyHistory = new double[40]; // ~210 ms di energia del centro (dB), un valore per passo
        private int _energyPos;
        private int _fill;
        private double _vad;
        private readonly int _speechLo, _speechHi;

        /// <summary>Quanto si alza il centro con la voce piena: 1 = +6 dB sul parlato centrato.</summary>
        public double Amount { get; set; } = 1;

        public static double AmountFor(EnhanceLevel level) => level switch { EnhanceLevel.Low => 0.6, EnhanceLevel.High => 1.8, EnhanceLevel.Off => 0, _ => 1.1 };
        /// <summary>Probabilità di voce attuale (0..1), per gli strumenti.</summary>
        public double VoiceActivity => _vad;
        public int LatencyFrames => _n;

        public DialogueEnhancer(double sampleRate)
        {
            // ~21 ms a qualunque frequenza: 1024 a 44,1/48 kHz, 2048 a 88,2/96, 4096 a 176,4/192.
            int n = 1024;
            while (sampleRate / n > 60 && n < 8192) n <<= 1;
            _n = n; _hop = n / 4;
            _fft = new ComplexFft(n);
            _window = new double[n];
            for (int i = 0; i < n; i++) _window[i] = Math.Sqrt(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / n)); // radice di Hann periodica
            _inL = new double[n]; _inR = new double[n]; _accL = new double[n]; _accR = new double[n];
            _outL = new double[_hop]; _outR = new double[_hop];
            _re = new double[n]; _im = new double[n];
            int bins = n / 2 + 1;
            _weight = new double[bins]; _gain = new double[bins];
            Array.Fill(_energyHistory, -120);
            for (int k = 0; k < bins; k++)
            {
                double f = k * sampleRate / n;
                // Sale da 120 a 300 Hz, piena fino a 3,5 kHz (formanti e consonanti), scende fino a 8 kHz.
                double w = f < 120 ? 0 : f < 300 ? (f - 120) / 180 : f <= 3500 ? 1 : f < 8000 ? (8000 - f) / 4500 : 0;
                _weight[k] = w * w * (3 - 2 * w); // smussata
            }
            _speechLo = (int)Math.Ceiling(250.0 * n / sampleRate);
            _speechHi = Math.Min(bins - 1, (int)(4000.0 * n / sampleRate));
        }

        /// <summary>Un fotogramma stereo sul posto (esce ritardato di <see cref="LatencyFrames"/>).</summary>
        public void Process(ref double l, ref double r)
        {
            int at = _n - _hop + _fill;
            _inL[at] = l; _inR[at] = r;
            l = _outL[_fill]; r = _outR[_fill];
            if (++_fill == _hop) { _fill = 0; RunFrame(); }
        }

        private void RunFrame()
        {
            int n = _n, half = n / 2;
            // Un'unica FFT per due canali reali: z = L + iR.
            for (int i = 0; i < n; i++) { _re[i] = _inL[i] * _window[i]; _im[i] = _inR[i] * _window[i]; }
            _fft.Transform(_re, _im, inverse: false);

            // Energia del centro e totale nella banda del parlato (rilevatore di voce).
            double centerEnergy = 0, totalEnergy = 0;
            for (int k = 0; k <= half; k++)
            {
                int m = (n - k) & (n - 1);
                // Separazione dei due spettri: L = (Z_k + conj Z_{N-k}) / 2, R = (Z_k − conj Z_{N-k}) / 2i.
                double lr = 0.5 * (_re[k] + _re[m]), li = 0.5 * (_im[k] - _im[m]);
                double rr = 0.5 * (_im[k] + _im[m]), ri = -0.5 * (_re[k] - _re[m]);
                double sr = lr + rr, si = li + ri, dr = lr - rr, di = li - ri;
                double sp = sr * sr + si * si, dp = dr * dr + di * di;
                double a = sp > 1e-18 ? Math.Clamp(0.5 * (1 - Math.Sqrt(dp / sp)), 0, 0.5) : 0;
                double cp = a * a * sp;
                if (k >= _speechLo && k <= _speechHi)
                {
                    centerEnergy += cp;
                    totalEnergy += 0.5 * (lr * lr + li * li + rr * rr + ri * ri);
                }
                // Quanto la banda e' dominata dal centro (1 = solo centro, 0 = solo lati).
                double dominance = cp / (cp + 0.25 * dp + 1e-18);
                // Guadagno desiderato del centro; si applica come h·(L+R) su entrambi i canali.
                double target = _weight[k] * dominance * a; // a vale 0,5 per il centro puro
                // Levigatura: sale in fretta (le sillabe), scende piano (niente pompaggio).
                double g = _gain[k];
                _gain[k] = target > g ? g + 0.5 * (target - g) : g + 0.15 * (target - g);
            }

            // Voce: energia del parlato al centro (1 = tutta al centro) per la sua modulazione sillabica, misurata come
            // scarto quadratico dell'energia in dB sugli ultimi ~210 ms. Media lenta per non seguire le singole sillabe.
            double centerRatio = totalEnergy > 1e-18 ? centerEnergy / totalEnergy : 0;
            double energyDb = 10 * Math.Log10(centerEnergy + 1e-12);
            _energyHistory[_energyPos] = Math.Max(energyDb, -100); _energyPos = (_energyPos + 1) % _energyHistory.Length;
            double mean = 0; foreach (double e in _energyHistory) mean += e; mean /= _energyHistory.Length;
            double variance = 0; foreach (double e in _energyHistory) variance += (e - mean) * (e - mean);
            double spread = Math.Sqrt(variance / _energyHistory.Length);
            double modulation = Math.Clamp((spread - 1.5) / 4, 0, 1);
            double vad = Math.Clamp((centerRatio - 0.15) / 0.35, 0, 1) * (0.15 + 0.85 * modulation);
            if (totalEnergy < 1e-9) vad = 0; // silenzio
            _vad = vad > _vad ? _vad + 0.25 * (vad - _vad) : _vad + 0.06 * (vad - _vad);
            // Centro puro (a = ½, banda dominata dal centro): L' = L + h·(L+R) = L·(1 + 2h); con Amount 1 la voce sale di 6 dB.
            double scale = Amount * Math.Max(_vad, 0.06); // un minimo di rinforzo resta anche senza voce netta

            // Z' = Z + h·(1+i)·S, con S = L+R; h reale e simmetrico, quindi lo spettro resta quello di due segnali reali.
            for (int k = 0; k <= half; k++)
            {
                double h = _gain[k] * scale;
                if (h < 1e-6) continue;
                int m = (n - k) & (n - 1);
                double lr = 0.5 * (_re[k] + _re[m]), li = 0.5 * (_im[k] - _im[m]);
                double rr = 0.5 * (_im[k] + _im[m]), ri = -0.5 * (_re[k] - _re[m]);
                double sr = (lr + rr) * h, si = (li + ri) * h;
                // bin k: L += S·h, R += S·h  ->  Z += (sr + i si) + i(sr + i si) = (sr − si) + i(si + sr)
                _re[k] += sr - si; _im[k] += si + sr;
                if (m != k)
                {
                    // bin N−k: Z_{N−k} = conj(L_k) + i·conj(R_k)  ->  += (sr + si) + i(sr − si)
                    _re[m] += sr + si; _im[m] += sr - si;
                }
            }

            _fft.Transform(_re, _im, inverse: true);
            // Sintesi: finestra di nuovo; con radice di Hann al 75% la somma delle finestre vale 2.
            double norm = 1.0 / (n * 2.0);
            for (int i = 0; i < n; i++)
            {
                double w = _window[i] * norm;
                _accL[i] += _re[i] * w; _accR[i] += _im[i] * w;
            }
            Array.Copy(_accL, 0, _outL, 0, _hop); Array.Copy(_accR, 0, _outR, 0, _hop);
            Array.Copy(_accL, _hop, _accL, 0, n - _hop); Array.Clear(_accL, n - _hop, _hop);
            Array.Copy(_accR, _hop, _accR, 0, n - _hop); Array.Clear(_accR, n - _hop, _hop);
            Array.Copy(_inL, _hop, _inL, 0, n - _hop);
            Array.Copy(_inR, _hop, _inR, 0, n - _hop);
        }
    }

    /// <summary>
    /// Volume costante (modalità notte): livellatore a due vie sul livello RMS del programma. Sopra la soglia comprime
    /// (le esplosioni scendono), sotto alza fino a un massimo (i dialoghi sussurrati salgono), ma non il silenzio e il
    /// fruscio sotto il gate. Rivelatore stereo collegato e filtrato sopra 80 Hz, così segue
    /// il programma e non i bassi. I picchi rapidi li ferma il limiter true-peak che segue.
    /// </summary>
    internal sealed class NightMode
    {
        private readonly double _rate;
        private readonly Biquad _hpL, _hpR;
        private double _ms;                 // media dei quadrati (finestra ~30 ms)
        private double _gainDb;
        private readonly double _msCoef, _attack, _release;
        private double _threshold, _ratio, _maxUp, _makeup;
        private const double Gate = -72; // sotto: silenzio e fruscio (i sussurri dei film stanno a -55/-60)

        public double GainDb => _gainDb;

        public NightMode(double sampleRate)
        {
            _rate = sampleRate;
            _hpL = new Biquad(new EqBand(EqBandType.HighPass, 80, 0, 0.71), sampleRate);
            _hpR = new Biquad(new EqBand(EqBandType.HighPass, 80, 0, 0.71), sampleRate);
            _msCoef = Math.Exp(-1 / (sampleRate * 0.030));
            _attack = Math.Exp(-1 / (sampleRate * 0.008));
            _release = Math.Exp(-1 / (sampleRate * 0.450));
            Level = EnhanceLevel.Medium;
        }

        public EnhanceLevel Level
        {
            set
            {
                (_threshold, _ratio, _maxUp, _makeup) = value switch
                {
                    EnhanceLevel.Low => (-24.0, 2.0, 9.0, 2.0),
                    EnhanceLevel.High => (-30.0, 5.0, 22.0, 5.0),
                    _ => (-27.0, 3.0, 15.0, 3.5),
                };
            }
        }

        public void Process(Span<double> frame, int channels)
        {
            double l = frame[0], r = channels > 1 ? frame[1] : l;
            double hl = _hpL.Process(l), hr = _hpR.Process(r);
            double p = Math.Max(hl * hl, hr * hr);
            for (int c = 2; c < channels; c++) p = Math.Max(p, frame[c] * frame[c]); // multicanale: il canale piu' forte
            _ms = p + (_ms - p) * _msCoef;
            double level = 10 * Math.Log10(_ms + 1e-20);
            double target;
            if (level > _threshold) target = -(level - _threshold) * (1 - 1 / _ratio);
            else
            {
                // Sotto la soglia: alza (rapporto inverso), dolcemente spento avvicinandosi al gate.
                double up = Math.Min(_maxUp, (_threshold - level) * 0.85);
                double fade = Math.Clamp((level - Gate) / 10, 0, 1);
                target = up * fade;
            }
            target += _makeup;
            // Scendere in fretta, risalire piano: niente "respiro" sui dialoghi.
            double coef = target < _gainDb ? _attack : _release;
            _gainDb = target + (_gainDb - target) * coef;
            double g = Math.Pow(10, _gainDb / 20);
            for (int c = 0; c < channels; c++) frame[c] *= g;
        }
    }

    /// <summary>
    /// Bassi dinamici: uno shelf sui bassi il cui
    /// guadagno segue quanto ne manca. Si confronta l'energia sotto i 120 Hz con quella fra 200 Hz e 2 kHz: un brano già
    /// pieno di bassi ne riceve poco, uno magro fino al massimo; e quando i bassi sono già vicini al fondo scala il
    /// rinforzo cala, per non spingere il limiter. Un passa-alto a 22 Hz toglie il subsonico che
    /// consumerebbe margine senza sentirsi. Modalità "virtuali": per casse piccole e portatili, armoniche dei bassi
    /// (che l'orecchio ricompone nella fondamentale mancante) invece di energia che il cono non riproduce.
    /// </summary>
    internal sealed class BassEnhancer
    {
        private readonly double _rate;
        private readonly int _channels;
        private readonly Biquad[] _shelf, _subsonic;
        private readonly Biquad _lowBand, _midBandHp, _midBandLp;
        private double _lowMs, _midMs, _peakEnv;
        private readonly double _msCoef, _peakRelease;
        private double _boostDb, _maxDb;
        private int _counter;
        private bool _virtual;
        // Bassi virtuali
        private readonly Biquad _vLp1, _vLp2, _vBp1, _vBp2;
        private double _vEnv;
        private readonly double _vEnvCoef;

        public double BoostDb => _virtual ? 0 : _boostDb;
        public double MaxGainDb => _virtual ? 3 : _maxDb;

        public BassEnhancer(int channels, double sampleRate)
        {
            _rate = sampleRate; _channels = channels;
            _shelf = new Biquad[channels]; _subsonic = new Biquad[channels];
            for (int c = 0; c < channels; c++)
            {
                _shelf[c] = new Biquad(new EqBand(EqBandType.LowShelf, 110, 0, 0.6), sampleRate);
                _subsonic[c] = new Biquad(new EqBand(EqBandType.HighPass, 22, 0, 0.6), sampleRate);
            }
            _lowBand = new Biquad(new EqBand(EqBandType.LowPass, 120, 0, 0.71), sampleRate);
            _midBandHp = new Biquad(new EqBand(EqBandType.HighPass, 200, 0, 0.71), sampleRate);
            _midBandLp = new Biquad(new EqBand(EqBandType.LowPass, 2000, 0, 0.71), sampleRate);
            _msCoef = Math.Exp(-1 / (sampleRate * 0.4));
            _peakRelease = Math.Exp(-1 / (sampleRate * 0.25));
            _vLp1 = new Biquad(new EqBand(EqBandType.LowPass, 110, 0, 0.71), sampleRate);
            _vLp2 = new Biquad(new EqBand(EqBandType.LowPass, 110, 0, 0.71), sampleRate);
            _vBp1 = new Biquad(new EqBand(EqBandType.HighPass, 110, 0, 0.71), sampleRate);
            _vBp2 = new Biquad(new EqBand(EqBandType.LowPass, 450, 0, 0.71), sampleRate);
            _vEnvCoef = Math.Exp(-1 / (sampleRate * 0.05));
            Mode = BassEnhance.Medium;
        }

        public BassEnhance Mode
        {
            set
            {
                _virtual = value == BassEnhance.Virtual;
                _maxDb = value switch { BassEnhance.Low => 5, BassEnhance.High => 12, BassEnhance.Virtual => 0, _ => 8 };
            }
        }

        public void Process(Span<double> frame)
        {
            int ch = _channels;
            double mono = ch > 1 ? 0.5 * (frame[0] + frame[1]) : frame[0];
            if (_virtual) { ProcessVirtual(frame, mono); return; }

            double lo = _lowBand.Process(mono), mid = _midBandLp.Process(_midBandHp.Process(mono));
            _lowMs = lo * lo + (_lowMs - lo * lo) * _msCoef;
            _midMs = mid * mid + (_midMs - mid * mid) * _msCoef;
            double a = Math.Abs(lo);
            _peakEnv = a > _peakEnv ? a : a + (_peakEnv - a) * _peakRelease;

            if (++_counter >= 64)
            {
                _counter = 0;
                double target = 0;
                if (_midMs > 1e-9)
                {
                    // Rapporto bassi/medi in dB: musica "normale" circa 0 dB; sotto -6 il brano e' magro.
                    double balance = 10 * Math.Log10((_lowMs + 1e-12) / _midMs);
                    double lack = Math.Clamp((4 - balance) / 9, 0, 1);
                    target = _maxDb * (0.25 + 0.75 * lack);
                    // Bassi gia' vicini al fondo scala: si rinuncia al rinforzo invece di saturare.
                    double room = 20 * Math.Log10(1 / Math.Max(_peakEnv, 1e-6)) - 1;
                    target = Math.Clamp(Math.Min(target, room), 0, _maxDb);
                }
                _boostDb += (target - _boostDb) * (target < _boostDb ? 0.2 : 0.02);
                var band = new EqBand(EqBandType.LowShelf, 110, _boostDb, 0.6);
                for (int c = 0; c < ch; c++) _shelf[c].Retune(band, _rate);
            }
            for (int c = 0; c < ch; c++) frame[c] = _shelf[c].Process(_subsonic[c].Process(frame[c]));
        }

        private void ProcessVirtual(Span<double> frame, double mono)
        {
            // Basso estratto (24 dB/ottava), normalizzato in ampiezza: le armoniche hanno sempre la stessa forma.
            double b = _vLp2.Process(_vLp1.Process(mono));
            double a = Math.Abs(b);
            _vEnv = a > _vEnv ? a : a + (_vEnv - a) * _vEnvCoef;
            double x = _vEnv > 1e-5 ? b / _vEnv : 0;
            // Pari (raddrizzamento) e dispari (curva morbida): 2ª e 3ª armonica soprattutto.
            double harmonics = 0.6 * (Math.Abs(x) - 0.637) + 0.5 * (Math.Tanh(2.2 * x) - 0.82 * x);
            // Solo la zona 110-450 Hz, dove anche le casse piccole suonano; livello che segue quello del basso originale.
            double h = _vBp2.Process(_vBp1.Process(harmonics)) * _vEnv * 2.0;
            for (int c = 0; c < _channels && c < 2; c++) frame[c] = _subsonic[c].Process(frame[c]) + h;
            for (int c = 2; c < _channels; c++) frame[c] = _subsonic[c].Process(frame[c]);
        }
    }

    /// <summary>
    /// Brillantezza (eccitatore armonico). Si isola la banda 3-8 kHz (presenza: consonanti, piatti, corde), la si
    /// normalizza col suo inviluppo e se ne generano solo la 2ª e la 3ª armonica con i polinomi di Čebyšëv
    /// (T2 = 2x²−1, T3 = 4x³−3x: su un'onda di ampiezza 1 danno esattamente il doppio e il triplo della frequenza).
    /// Armoniche di ordine basso da una banda limitata non superano mai metà della frequenza di campionamento: niente
    /// aliasing, cioè niente "sporco" inarmonico sulla voce. Restano fra 6 e 16 kHz, dove sta l'aria che gli MP3 perdono.
    /// La quantità non è fissa: si misura l'energia sopra 8 kHz del brano e quella delle armoniche, e se ne aggiunge
    /// quanto serve per alzare quella zona sempre dello stesso numero di dB (+2 / +3,5 / +5). Un brano già brillante e
    /// uno volutamente ovattato cambiano nella stessa misura, senza che il secondo diventi un altro brano.
    /// </summary>
    internal sealed class Exciter
    {
        private readonly int _channels;
        private readonly Biquad[] _bandHp1, _bandHp2, _bandLp1, _bandLp2, _postHp1, _postHp2, _postLp;
        private readonly double[] _env, _gen;
        private readonly Biquad _inHp1, _inHp2, _inLp, _genHp1, _genHp2, _genLp; // misura sopra 8 kHz
        private readonly double _attack, _release, _powerCoef;
        private double _inPower, _genPower, _mix;
        private double _targetRatio; // (10^(dB/10) − 1): potenza da aggiungere rispetto a quella che c'e'
        private int _counter;

        public double MaxGainDb => _targetRatio > 0 ? 0.5 : 0;

        public Exciter(int channels, double sampleRate)
        {
            _channels = channels;
            double top = Math.Min(16000, sampleRate * 0.45);
            Biquad One(EqBandType type, double hz) => new(new EqBand(type, Math.Min(hz, sampleRate * 0.45), 0, 0.71), sampleRate);
            Biquad[] Make(EqBandType type, double hz) { var a = new Biquad[channels]; for (int c = 0; c < channels; c++) a[c] = One(type, hz); return a; }
            _bandHp1 = Make(EqBandType.HighPass, 3000); _bandHp2 = Make(EqBandType.HighPass, 3000);
            _bandLp1 = Make(EqBandType.LowPass, 8000); _bandLp2 = Make(EqBandType.LowPass, 8000);
            _postHp1 = Make(EqBandType.HighPass, 6000); _postHp2 = Make(EqBandType.HighPass, 6000);
            _postLp = Make(EqBandType.LowPass, top);
            _inHp1 = One(EqBandType.HighPass, 8000); _inHp2 = One(EqBandType.HighPass, 8000); _inLp = One(EqBandType.LowPass, top);
            _genHp1 = One(EqBandType.HighPass, 8000); _genHp2 = One(EqBandType.HighPass, 8000); _genLp = One(EqBandType.LowPass, top);
            _env = new double[channels]; _gen = new double[channels];
            _attack = Math.Exp(-1 / (sampleRate * 0.0005));
            _release = Math.Exp(-1 / (sampleRate * 0.020));
            _powerCoef = Math.Exp(-1 / (sampleRate * 0.3));
            Level = EnhanceLevel.Medium;
        }

        public EnhanceLevel Level
        {
            set
            {
                double db = value switch { EnhanceLevel.Low => 2.0, EnhanceLevel.High => 5.0, EnhanceLevel.Off => 0, _ => 3.5 };
                _targetRatio = Math.Pow(10, db / 10) - 1;
            }
        }

        public void Process(Span<double> frame)
        {
            double monoIn = 0, monoGen = 0;
            for (int c = 0; c < _channels; c++)
            {
                double x = frame[c];
                double b = _bandLp2[c].Process(_bandLp1[c].Process(_bandHp2[c].Process(_bandHp1[c].Process(x))));
                double a = Math.Abs(b);
                _env[c] = a + (_env[c] - a) * (a > _env[c] ? _attack : _release);
                double env = _env[c], g = 0;
                if (env > 1e-7)
                {
                    double u = Math.Clamp(b / env, -1, 1);
                    double t2 = 2 * u * u - 1, t3 = (4 * u * u - 3) * u;
                    g = env * (0.65 * t2 + 0.35 * t3);
                }
                _gen[c] = _postLp[c].Process(_postHp2[c].Process(_postHp1[c].Process(g)));
                if (c < 2) { monoIn += x; monoGen += _gen[c]; }
            }
            // Energia sopra 8 kHz del brano e delle armoniche (canali sommati: la quantità è la stessa per tutti).
            double hi = _inLp.Process(_inHp2.Process(_inHp1.Process(monoIn)));
            double hg = _genLp.Process(_genHp2.Process(_genHp1.Process(monoGen)));
            _inPower = hi * hi + (_inPower - hi * hi) * _powerCoef;
            _genPower = hg * hg + (_genPower - hg * hg) * _powerCoef;
            if (++_counter >= 32)
            {
                _counter = 0;
                double want = _genPower > 1e-14 ? Math.Sqrt(_targetRatio * _inPower / _genPower) : 0;
                want = Math.Min(want, 3);
                _mix += (want - _mix) * 0.05; // ~30 ms a 48 kHz: segue il brano senza tremolii
            }
            for (int c = 0; c < _channels; c++) frame[c] += _mix * _gen[c];
        }
    }
}
