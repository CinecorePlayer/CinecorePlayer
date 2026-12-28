using System;
using System.Linq;
using CinecorePlayer2025.Audio;

namespace CinecoreMac;

/// <summary>
/// [NOI, 2026-11-24] Ogni scelta del mix manuale spiegata in poche parole, sempre visibile (sotto la voce in basso e sotto
/// ogni riga delle tendine). Prima le spiegazioni stavano nei riquadri al passaggio del puntatore, tolti su richiesta
/// dell'utente; senza, "Scambio dei bassi centrale" non diceva niente a chi non fa il DJ. Indici = stili di TransitionCurves.
/// </summary>
internal sealed partial class ManualMixView
{
    private static readonly string[] VolumeHelp =
    {
        "entrambi pieni, poi il primo esce", "uno sale mentre l'altro scende", "incrocio a velocità costante",
        "lento all'inizio e alla fine", "cambio netto a metà", "il nuovo parte quando l'altro finisce",
        "il nuovo entra di colpo, il vecchio sfuma", "il nuovo sale, il vecchio si ferma di colpo",
        "il nuovo arriva subito, il vecchio resta a lungo", "il nuovo sale piano, il vecchio va via presto",
    };
    private static readonly string[] EqHelp =
    {
        "i bassi seguono il volume", "i bassi passano al nuovo a metà", "i bassi passano al nuovo alla fine",
        "bassi, medi e alti si scambiano uno alla volta", "i bassi passano al nuovo subito", "il vecchio perde i bassi in fretta",
        "il vecchio perde i bassi piano piano", "i bassi si incrociano dolcemente", "i bassi del vecchio spariscono entro metà",
    };
    private static readonly string[] FilterHelp =
    {
        "suono pieno", "il nuovo entra ovattato, il vecchio si fa sottile", "entrambi sottili durante il passaggio",
        "entrambi ovattati durante il passaggio", "il vecchio si fa sottile mentre esce", "il vecchio si fa ovattato mentre esce",
        "il nuovo entra sottile e si riempie", "il nuovo entra ovattato e si apre", "il nuovo entra sottile, il vecchio si chiude",
        "il vecchio si assottiglia a metà", "un fruscio che sale sul finale",
    };
    private static readonly string[] FxHelp =
    {
        "nessun effetto", "il vecchio lascia una scia di eco", "il vecchio si scioglie in un riverbero", "il vecchio ripete una battuta",
        "ripetizioni sempre più fitte", "il vecchio rallenta fino a fermarsi", "il vecchio gira all'indietro, come un vinile",
        "il vecchio si spezza a ritmo", "un suono che sale verso il nuovo", "la tensione sale, poi il nuovo esplode",
        "eco da metà, poi stop netto", "eco da metà che si spegne", "eco sul finale, poi stop netto", "eco sul finale che si spegne",
        "ripetizioni da metà, poi stop netto", "riverbero nel mezzo del passaggio", "riverbero, poi stop netto", "riverbero che si spegne",
    };

    private static string LoopHelp(int beats) => beats switch
    {
        0 => "il brano che esce suona normale",
        -1 => "il loop si accorcia sempre di più",
        _ => "ripete un pezzo mentre entra l'altro",
    };

    /// <summary>Spiegazione di uno stile (valore, non posizione nella tendina) di una voce, "" se non c'e'.</summary>
    private static string HelpFor(int control, int value)
    {
        string[]? list = control switch { 0 => VolumeHelp, 1 => EqHelp, 2 => FilterHelp, 3 => FxHelp, _ => null };
        if (control == 4) return LoopHelp(value);
        return list != null && value >= 0 && value < list.Length ? list[value] : "";
    }

    /// <summary>La spiegazione della scelta in corso, sotto la voce in basso.</summary>
    private string CurrentHelp(int control)
    {
        if (control == BeatmatchControl)
            return MatchRatio == null && _incomingSpeed == null ? "tempi troppo diversi" : BeatmatchOn ? (OctaveRelation is { } rel ? rel : "il nuovo va al tempo del vecchio") : "ognuno al suo tempo";
        if (ControlDisabled(control)) return "";
        if (_auto && control is >= 0 and <= 4) return AutoHelp(control) ?? "scelto dall'automix";
        return control switch
        {
            0 => HelpFor(0, _vol), 1 => HelpFor(1, _eq), 2 => HelpFor(2, _filter), 3 => HelpFor(3, _fx), 4 => HelpFor(4, _loopBeats), _ => "",
        };
    }

    /// <summary>La spiegazione di una riga della tendina (posizione nella lista).</summary>
    private string OptionHelp(int control, int option)
    {
        if (control is >= 0 and <= 3) { var values = ValuesOf(control); return option >= 0 && option < values.Length ? HelpFor(control, values[option]) : ""; }
        if (control == 4) return option >= 0 && option < LoopChoices.Length ? LoopHelp(LoopChoices[option]) : "";
        return "";
    }

    /// <summary>
    /// [NOI, 2026-11-24] In Auto, cosa ha scelto davvero l'automix per questa voce, letto dalle sue curve (prima tutte le
    /// voci dicevano soltanto "scelto dall'automix").
    /// </summary>
    private string? AutoHelp(int control)
    {
        if (_autoPlan?.Curves is not { } c) return null;
        var o = c.Out; var n = c.In;
        static double Max(AutomationCurve curve) { double m = double.MinValue; for (int i = 0; i <= 20; i++) m = Math.Max(m, curve.ValueAt(i / 20.0)); return m; }
        static double Min(AutomationCurve curve) { double m = double.MaxValue; for (int i = 0; i <= 20; i++) m = Math.Min(m, curve.ValueAt(i / 20.0)); return m; }
        switch (control)
        {
            case 0:
            {
                double o50 = o.Volume.ValueAt(0.5), i50 = n.Volume.ValueAt(0.5);
                if (o50 > 0.9 && i50 > 0.9) return VolumeHelp[0];
                if (o.Volume.ValueAt(0.45) > 0.8 && o.Volume.ValueAt(0.56) < 0.1) return VolumeHelp[4];
                return VolumeHelp[1];
            }
            case 1:
            {
                if (o.LowDb.IsEmpty) return EqHelp[0];
                double at = -1;
                for (int i = 0; i <= 40; i++) if (o.LowDb.ValueAt(i / 40.0) <= -15) { at = i / 40.0; break; }
                return at < 0 ? EqHelp[0] : at < 0.3 ? EqHelp[4] : at < 0.7 ? EqHelp[1] : EqHelp[2];
            }
            case 2:
            {
                bool outThin = !o.HighPassHz.IsEmpty && Max(o.HighPassHz) > 300, outDull = !o.LowPassHz.IsEmpty && Min(o.LowPassHz) is > 0 and < 3000;
                bool inThin = !n.HighPassHz.IsEmpty && n.HighPassHz.ValueAt(0) > 300, inDull = !n.LowPassHz.IsEmpty && n.LowPassHz.ValueAt(0) is > 0 and < 3000;
                if (inDull && outThin) return FilterHelp[1];
                if (inThin && outDull) return FilterHelp[8];
                if (outThin) return FilterHelp[4];
                if (outDull) return FilterHelp[5];
                if (inThin) return FilterHelp[6];
                if (inDull) return FilterHelp[7];
                return FilterHelp[0];
            }
            case 3:
            {
                if (o.BrakeAt >= 0) return FxHelp[5];
                if (o.SpinAt >= 0) return FxHelp[6];
                if (!o.LoopDivision.IsEmpty && Min(o.LoopDivision) < 0.99) return FxHelp[4];
                if (o.UsesRiser || n.UsesRiser) return FxHelp[8];
                if (o.UsesGate) return FxHelp[7];
                if (o.UsesEcho && Max(o.EchoSend) > 0.05) return FxHelp[1];
                if (o.UsesReverb && Max(o.ReverbSend) > 0.05) return FxHelp[2];
                return FxHelp[0];
            }
            case 4:
                if (o.UsesLoop && Max(o.LoopOn) > 0.5) return "ripete un pezzo del vecchio mentre entra il nuovo";
                if (n.UsesLoop && Max(n.LoopOn) > 0.5) return "ripete l'inizio del nuovo finché l'altro finisce";
                return LoopHelp(0);
        }
        return null;
    }

    /// <summary>[NOI, 2026-11-25] Brani a meta' o doppio tempo: un colpo del nuovo ogni due del vecchio, o il contrario.</summary>
    private string? OctaveRelation => _from?.Tail is { Reliable: true, Bpm: > 0 } t && _to?.Head is { Reliable: true, Bpm: > 0 } h
        ? (t.Bpm / h.Bpm > 1.5 ? "il nuovo va a mezzo tempo del vecchio" : t.Bpm / h.Bpm < 0.67 ? "il nuovo va a doppio tempo del vecchio" : null) : null;
}
