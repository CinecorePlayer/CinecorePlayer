#nullable enable
using System;
using System.IO;
using System.Linq;
using CinecorePlayer2025.Utilities;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace CinecorePlayer2025.Audio;

/// <summary>
/// Voce nei brani per l'Automix su Windows (sul Mac c'e' il classificatore di macOS). YAMNet (Google, Apache 2.0) ascolta il
/// suono; la decisione unisce il suo punteggio di canto e una nostra regressione sui suoi 1024 indizi, tarata su brani con
/// testo sincronizzato e su colonne sonore strumentali. Artisti tenuti fuori dalla taratura: 87-97% dei secondi cantati
/// riconosciuti, 2-7% di falsi sugli strumentali (la stima dal suono ne segnava il 71-84%).
/// </summary>
internal static class WinVoiceDetector
{
    private const int ModelRate = 16000;
    // Canto, coro, yodel, canto liturgico, bambini, sintetico, rap, a bocca chiusa, musica vocale, a cappella.
    private static readonly int[] SingingClasses = { 24, 25, 26, 27, 29, 30, 31, 32, 249, 250 };
    private static readonly Lazy<InferenceSession?> Session = new(Open);
    private static readonly Lazy<float[]> Weights = new(() =>
    {
        byte[] raw = Convert.FromBase64String(WeightData);
        var values = new float[raw.Length / 4];
        Buffer.BlockCopy(raw, 0, values, 0, raw.Length);
        return values;
    });

    public static void Install() => AutomixAnalyzer.ExternalVoice = Detect;

    private static InferenceSession? Open()
    {
        try
        {
            string? file = global::CinecoreMac.WinNative.ThirdParty("yamnet") is { } folder ? Path.Combine(folder, "yamnet.onnx") : null;
            if (!File.Exists(file)) { Dbg.Warn("[AUTOMIX] voce: manca third-parties/yamnet"); return null; }
            using var options = new SessionOptions { IntraOpNumThreads = 2, InterOpNumThreads = 1 };
            options.AddSessionConfigEntry("session.intra_op.allow_spinning", "0"); // niente CPU occupata mentre suona la musica
            return new InferenceSession(file, options);
        }
        catch (Exception ex) { Dbg.Warn("[AUTOMIX] voce: " + ex.Message); return null; }
    }

    /// <summary>Probabilita' di voce (0-100) per secondo, null se il modello non c'e'.</summary>
    private static byte[]? Detect(float[] mono, int rate)
    {
        int seconds = mono.Length / rate;
        if (seconds < 1 || Session.Value is not { } session) return null;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        float[] wave = Resample(mono, rate);
        long resampled = clock.ElapsedMilliseconds;
        using var results = session.Run(new[] { NamedOnnxValue.CreateFromTensor("waveform", new DenseTensor<float>(wave, new[] { wave.Length })) });
        Dbg.Log($"[AUTOMIX] voce: {seconds} s ascoltati in {clock.ElapsedMilliseconds} ms (16 kHz {resampled} ms)", Dbg.LogLevel.Info);
        var scores = (DenseTensor<float>)results.First(r => r.Name == "output_0").AsTensor<float>();
        var hints = (DenseTensor<float>)results.First(r => r.Name == "output_1").AsTensor<float>();
        int frames = scores.Dimensions[0], classes = scores.Dimensions[1], size = hints.Dimensions[1];
        var s = scores.Buffer.Span; var e = hints.Buffer.Span; float[] w = Weights.Value;
        if (w.Length != size + 1) return null;
        var probability = new double[seconds];
        for (int t = 0; t < seconds; t++)
        {
            double singing = 0, own = 0; int n = 0;
            for (int f = Math.Max(0, (int)((t - 0.96) / 0.48)); f < frames && f * 0.48 < t + 1; f++)
            {
                if (f * 0.48 + 0.96 <= t) continue;
                foreach (int c in SingingClasses) singing += s[f * classes + c];
                for (int i = 0; i < size; i++) own += e[f * size + i] * (double)w[i];
                n++;
            }
            if (n == 0) continue;
            double z = 0.5 * Math.Clamp(own / n + w[size], -6, 6) + 0.5 * Math.Log((singing / n + 1e-4) / 0.01);
            probability[t] = 1 / (1 + Math.Exp(-z));
        }
        var result = new byte[seconds];
        for (int t = 0; t < seconds; t++)
        {
            int from = Math.Max(0, t - 1), to = Math.Min(seconds - 1, t + 1);
            double sum = 0; for (int k = from; k <= to; k++) sum += probability[k];
            double energy = 0; for (int i = t * rate; i < (t + 1) * rate; i++) energy += mono[i] * (double)mono[i];
            result[t] = energy / rate < 1e-6 ? (byte)0 : (byte)Math.Round(100 * sum / (to - from + 1)); // silenzio: niente voce
        }
        return result;
    }

    /// <summary>A 16 kHz con un filtro a seno cardinale (16 campioni per lato, taglio a 7,4 kHz).</summary>
    private static float[] Resample(float[] x, int rate)
    {
        if (rate == ModelRate) return x;
        var y = new float[(int)((long)x.Length * ModelRate / rate)];
        double step = rate / (double)ModelRate, cut = 2 * 7400.0 / rate;
        const int Half = 16;
        System.Threading.Tasks.Parallel.For(0, 4, part =>
        {
            for (int i = (int)((long)y.Length * part / 4), end = (int)((long)y.Length * (part + 1) / 4); i < end; i++)
            {
                double at = i * step, sum = 0, norm = 0; int center = (int)at;
                for (int k = Math.Max(0, center - Half + 1); k <= Math.Min(x.Length - 1, center + Half); k++)
                {
                    double d = at - k, a = Math.PI * d * cut;
                    double h = (Math.Abs(a) < 1e-9 ? 1 : Math.Sin(a) / a) * (0.5 + 0.5 * Math.Cos(Math.PI * d / (Half + 1)));
                    sum += x[k] * h; norm += h;
                }
                y[i] = (float)(norm != 0 ? sum / norm : 0);
            }
        });
        return y;
    }

    // Regressione nostra sugli indizi di YAMNet: 1024 pesi e il termine fisso (float32, base64).
    private const string WeightData =
        "rqELveguZT1e+TS/WWfdvvEPbb2bOx47TTPKPCJPIr5sqR29/goBPT+5D7tH13q9atxLvp13crx/K407TWy0vhqvgzsJoFU/H05/vu/Yfb13O06+FXEBPAnY" +
        "97xtLu69LmbaPienPjw+G3g8VyFLu4cLAju50h29gncvPl1WX72/vIo78hjZPtTyvL2t/S+81SBdPotEuTt+PvC8zLamPnqkZz3Uf/s+u0DkOxawMzv7sJ07" +
        "JSGYvvFrYDvQXjQ7kh4lvtx3JLyaZ7c94p/cOqeC/b6A/Xs7btPtOFKPI78QdTo+BmwMvueFHrtw0Hu8q9/mO5NVeb6tJKU9gUZevrPRg74E/Wo/vlKaOi4N" +
        "dLwNWX+74qIlPCDXDj6uK829vcg9vJklDj5zXao7f3c7PoDxRDu7WAE9Ji+9P2qlib2lAhy9u7L0uyzHC77e0aC9qMg4v/4XczsPKr463u6MvH8EAb+Xt3G9" +
        "e3qYu8ISSD8ttW+6eLh3vpfBbbxSlLC9mSOZO9vLZDxxfmQ+1z/EvNn4DTylHo473D8QwAL4xjy8cLq+iTTnPmTfo7zK0Yy+iikYvJkFIrvLoag7H9NHvea3" +
        "HT6lawq/7gNzvsXEszuXut07WniUvactobxBK7Q9ttAeuq+vojuDPYe/k3mJP2wQwL6EEKE7CIhNvjq4pr0ZnfA62GxjPWp4xrz3U+a69MgFvl4keTtzRIi+" +
        "KHUkugxzBrzL3Ic9uzyLO7ABcjwTNKY7TNZYvoLdsbxWW7++oIoBP7hYU76Ss4g+vZZTPkoOg7ykwAU/PXl8vstFUjsC8ua+rDEROq1JOr9yXga+Rnpwvc+G" +
        "Xz7lsLM+sc5nPexRhDtlb5k+fLqwPOwomr7eRxu++kHIu9fyjrxckAc//l5kOt2T6T2MFti+C8hxOxhNT777Iqk7HcwOPP8vET7LDxK8jiwxvoj7CjvGQZg7" +
        "M02+OSb0LT84xXM99QGavRFRXr54xiC+bFl7PpMCtj06HaA9oADvPYktYbz+fMi8X7/Huk4kNr5/eJM+uk57PlQKirspN+G63WGsux0gbDsec1i+4+J7P0aK" +
        "Hr4bpOW96oSEPRlvvL4pD7O7krqVvsMRNz52NZM9u4vkOm41Q72gjTS+ivlTvdMNiLvoeRe+iCp8vubJxj2bnB8+E0/nvKPbYDqCDbw7isfIO5/Rh7y1zcE8" +
        "Q6MHvCah5rz2HqG+qWzGvBJXJL2cQ5I7WNsxPpdyND4/aLa8+fZ5vnrxyjzJE7a8n9qKO6BDubbm3WO+pCsCPoKvhLwqzks+ZpuIPCs17j6R5oe+m8gouqY1" +
        "Frq57ru+e+KgvtFeVL1oiou+mqP4vVfMy7wfoCc8XV0GPqicWDuQGkE6Uj1bvGDlmr7FB1a9f392PXVPLr5EeLi+OUPYvLhMEL80vgo/MbeVvjJ7rT1qpuI9" +
        "Q3CBvF74prwfoJG9hdY7vtI4x71TC+O+oby1OpIupD14XYQ7/Zytv9bDNb6UeF+9CM2oPfzOq7rotjm+nDGhOz7DZTxTRgNAPrgTvhQBFb9I6bO737yxPayS" +
        "Jr+d5v0+S45zu6jMJ78LMOc96jgtPqo1prv5H9i+zbKlPiyC2TuMX6W7+LUHPmNaKrnJ1MM6ph7lPVxQRzpUL/s8LaPUu2LcFz3TQ4U7lzPkPCH0vL1pFOU5" +
        "C+UAPTTd8L6LtY68AsmBvI5XBr1XrPW8GNdOvgK+Fj57c1w+KJSMvRo387xx1Fc8JaI9vAtcDD66Oa66cIpBPJ5cj76JPWU7Dz49OzvcyL5FDNe8XDlZvBXA" +
        "ID+SCXo+2myoOzBrTr5Drls6pSQFPnLdFr2igE09AAAAAMqM0rxfNMI7yGnoPTSm/L2oEZY6XgjfvXnVkj7MpDC+PZGjO4p2LD7AlBG7kYtCvZAdxL638W27" +
        "ZA55Oyyg+TxVuBE+OHsROgiKub7KEyW7YK9MvCE4ib5FyX0/14xvvJhGHj4sHyK+Quw5u52XJjusLgM9Jw6Wu3B7gr2Iatc+hCyRvrZ3Tr1Trhi/tnxuOuZf" +
        "1T3U3KM7LtqzvDgDYL2dCUi+5PALvlrWCDgC4dO+8QtTvoovdT4AAAAAc0BivVv6OD1Csai8IoghvQhIqDtvagg+0JAsOTGHYjsRIwE+J6jst75gYr2Qhv2+" +
        "tcUAvy0T3L4AAAAAwS2juqqyoj4yGSg/PaI+vZGLtz72tyk7CZh5vrrbxT0qVMo+Dzx2O1A4bL2NRS07UgrzOpdiFzwCt7++/qrGviF/nb2r77u9BMOYvGGV" +
        "yL4i7YC8gxCNujoDSb7psNY597oIO6PysjsLSEW+M+7PPkfqeD/ORu48pTMpO9g0Nb+Q71i7gD8MO/7rV7q69Qs8T922Pb69HL7pChu/3vByvfcxszxoOym/" +
        "L/MSP932NTxXTP+8zAL6PYeVpjyMh08+2QAaPkS9zj0fkRM+rPjKOwWSgD1a75e9p/6CvqMHQjuNopc5nrTHuV4cpT4oLfs9d1brvsAEerwLe4A7z4PFvDrW" +
        "9755hvE+0vunvItd0Tzg1RM9W+fSvGXnED315Zq+k7aJup1zFD6FMp+8cBHxvGWiH78qr4I7NaMquhP1Zj43Gve9od0QPdHAbb1dAM++GBWIvWq+fTsKSbQ6" +
        "Jvpevv49WL4S256+uPG4PjvYAz79OYy+WrGbPSlP5j3MPGU+6ZQNvINekT6pNnI5BaPSvP/zljv3Sa87bX0zvoSxQT73/Aw88qCePok2cbznN928xgCKOy//" +
        "ibwkb1w+w2QEPAVoPrw/9gK+8ooJPFlzbr15o9C6bnguvtHVwbxKukE7JVtRvraEqLweZKG+9Xdpuf7BEj0Am5i+5NqLvh6Vfb5uF547dgElvUzPfz7AdYs7" +
        "RFNwvpPnNz9zc3o7MA7bvANYjb3OeNC725dTv0gy2z16VFk7hUcHO6xAmztb3NY7PxJWvjcfgr24rZA9FIm9vXSR+T1oWSg6VO4fPCWCF77aADw+iXxsvunx" +
        "k74fz9g7JFPkPulUtbwDE9a97FwbviV2S76mSCk8PiymvomEij6Cn6W9BrDRPVdJpDsvFrg9Z9s5O1ubCbsmf4u+Ti+yviMhGL1ksEY6yOutvLfUFj8RSA8/" +
        "5gcOvVkpTbyuA8I7tQ0suYJRFbzJD/k76NOTvGBiI7xuxlQ+oOeWvbDEKD73Tte8U7MlPAItlL6nsbE9c17WvgyzuL5Te8A7PCd2PpyLwLvSWcs8i7Xzuu05" +
        "Gr7LBqe9ZxBAvw5MfD7yzQ69mHfGPlWUMjvB6lM7t6RxPhmQgjrHbi+/ZZM7OwIRPr4ADOy+DRH5vmXbUL53nm4/jN8LP2fjOjsLuXm+Ak3bvJM+6L0POp06" +
        "bxgnP4LNe7yCWSg8kOwnvz3A0rwprMK73rIkPCSheL5oU5a+QL+LvyLrOr65ByW9ycwBvivwxTn5IVi5cWMJPkbArT56+Fi/jeO6vB1t0jqSPoq+TYukvgDl" +
        "obvBOds6vUPzvDGqlTs/VQY7csNtPqHurTr4UAW5CmS4O7KsKDweiEq9SlCTPYw4MD5fFSQ7vb3vu1QZnjwKHqa910VVPMjPgr/8uoE+Sd6ZPaXisb0MVP+8" +
        "j7TKO0ZbwrxAmAM/54ffPTcNeT2Vctw9PC00PwkF3bv1Pc0+7w8evhY8Bbxb8rM8L3Mpu+Y+KTrvvKo96fLzvYhGyz710vc9ObCQu6soLznASBg+i/gMvKjx" +
        "dD6HgQ2/KN/rPIZGwD1SO5q9argtux25gDpDmZ4+ZG8HvrvPBrvKt5g79zI0vthPPLn2CqG+1xpJva9VtD6l2lq9CuTEvOS2I72RPFo9x5cevhoEuL5SKTS8" +
        "J0ozPWGxVT5MY9++9YEKP+gZFL1ZqAw+PZY3PnxfkL5nFhO8zxbSvbWGWz4uf447EJ0IPgYveb2+AZU+4ikevcuIMj6Jon07AndyOmbkiTv2qh08Q9o1u4G7" +
        "CzzwX50+j+A0viDhMT1AFCK+twgQv1N5Rj/Gj5c/BhOpveTe/D2XLWY83hM7PlQaczlralW+li9PvKk/YT81qXa+Eqk1vWbrPTu4ZTu5iGEaPD1Hir7VvOW9" +
        "9uGSOzDQXL6K/OY9yXD8PiTtUTuobvu92cGpO+Kl+b3137+8VM9ZPgAAAAAj4cQ60kccvH8Jaj29qgi8zt0Wuyw7CDwcsQy9WonOO7/nxz1ghxo+HAcVP+P1" +
        "tjyyzu69AWtLvEXXWzpd7X87bs3+uY7ywb2hQ2m9Wtm9PECWtjvf9Li+Lz2Fvv59TL7a9cg7C39Lvr09kztua1I6VpZqvd0+VL2srjq9lb5JvFXwh759lX08" +
        "hgVIPcFdf77NKDE+rofSvOOgsjpCzpS8QtOevPk4K7x3w7A7KUw0u7f/F7tNu4I7RbgcvoMowr4Z4bI8HXT9O6k04zt3ICc+p1u7O+wpxTt1iuW/L8opPqUx" +
        "vDx5FgK+IO/EPZ+UPDu2Jdm+Pij/vsz0Fj+jzQQ+qzY/vPT5Fr/1njy8+xILPZnz3LqoPqK+gq+RtRE0Or/ZSKi/38CTvrjLBr50Vmq/smYLv6UVzjy1+uc7" +
        "wV1AvnNkMTsfRy2+iKCGP1uzG77328g9QlVbPsIHXr2NKPc6YvwSO2Q5SD08hgA+sVbhO1hf7rw9j447lYi8u31jmDzUyfq+7bpsu88HTbz3+BG/wy9OPpAb" +
        "zzuEj1I9jJzKvgFNgz8aLu88oJFdOxt/TTzByzC9RALjPR3rI7yCZqI7dBmTOaAsWD8ywtA+pl9HvZ1xCr1vjYc6d/+pu3uZ/rskVZi+Rd+sPqyC/T4SZ/29" +
        "q+KyPfzomjveKShA9nkPvrNQfj2HHYo/69Y+OwSqqzuVl1U7iYBFvcygsj7hDd69b1JpO+pBQr6htxs+njo8Pgcevz68KIw7VD8YP1BSB7ssEly9bAMuPhuV" +
        "Xb67tM47PPq8vXOdIr46/0U+eFiIPqzJnbyA7hk+8OwlPV4apD32ulU+EgZCOzcQuT5kSRw9j1NZv8LwiTvGl0u9CnMzPxyecr4x2tA7t2fAO1yt77yG5ri9" +
        "u+3HOtErXr6ZGak9GFFhP+FJZDv32Aw9B9eKPohAhD4xLbC9HTHwuyJfYr6xOIY7tZ3FPg+IGD1rfbo+UF+ruel6w77MuIy8VZcuO+lpgL5NrsC7QGSPOyRy" +
        "hL49WGA9+RBVPYMmgj6bQKQ9fvfdPUM8B7skx8Y72d+ZOlxNqb3JgkK9ffKQPn2D1D03y+w78P0Evgqrur7oQDC/2cDBPR9N0Dvt9o+/IxlzvmBK+L2BmaG8" +
        "EyudvSn0rD9tVqw9MI+rO6gMuDkU9Qg9oDJzvvquBTz2KxG+dbtTvqt+pTulaQ474eg7PjK5lDuSAE2+h6TGvpSIoT7nFQc+ODPUPk0xRTtfR8+8Y2YqOjsz" +
        "cjsbrvm9bUrTvJSHOj6jSKM7wR/7Pt5cHTzsw2a5ChvDvDUJpD57G7E9Be6GO2BB+j4=";
}
