using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Media;
using CinecorePlayer2025.Audio;

namespace CinecoreMac;

/// <summary>
/// [NOI, 2026-11-24] Parte bassa del mix manuale, con i comandi di "Modifica transizione" di Spotify ma l'aspetto della
/// pagina dei testi: una riga di preset a pillole (le tecniche da DJ in una tendina, "Personalizzato" si accende quando si
/// ritocca a mano) e sei voci su due righe separate da un filo, come le informazioni del brano: Volume, EQ, Filtra,
/// Effetti, Looping e Beatmatching. Il pallino di ogni voce ha il colore della sua linea sul grafico. Le voci si aprono in
/// una tendina; Beatmatching e' un interruttore.
/// </summary>
internal sealed partial class ManualMixView
{
    private static readonly string[] ControlNames = { "Volume", "EQ", "Filtra", "Effetti", "Looping", "Beatmatching" };
    private const int BeatmatchControl = 5, DjControl = 6, BarsControl = 7;
    /// <summary>Primo preset "Tecniche DJ" in <see cref="Presets"/>: quelli dopo stanno nella tendina della pillola.</summary>
    private const int FirstDjPreset = 10;
    /// <summary>Lunghezza del loop sul brano che esce, in battiti (0 = nessun loop, -1 = dimezzamento).</summary>
    private static readonly int[] LoopChoices = { 0, 1, 2, 4, 8, 16, -1 };
    private static readonly string[] LoopNames = { "Nessuno", "Loop di 1 battito", "Loop di 2 battiti", "Loop di 4 battiti", "Loop di 8 battiti", "Loop di 16 battiti", "Dimezzamento del loop" };

    // Ordine delle voci nelle tendine (i numeri sono gli stili di TransitionCurves): i piu' usati in alto, "Nessuna" in fondo.
    private static readonly int[] VolumeOrder = { 1, 2, 0, 4, 6, 7, 3, 8, 9, 5 };
    private static readonly int[] EqOrder = { 0, 4, 1, 2, 5, 6, 7, 8, 3 };
    private static readonly int[] FilterOrder = { 0, 4, 5, 6, 7, 1, 8, 2, 3, 9, 10 };
    private static readonly int[] FxOrder = { 0, 1, 10, 11, 12, 13, 14, 2, 15, 16, 17, 3 };
    /// <summary>Lunghezze proposte dalla tendina delle battute.</summary>
    private static readonly int[] BarChoices = { 1, 2, 4, 8, 16, 32 };
    private static readonly double[] SecondChoices = { 2, 4, 6, 8, 12, 16, 24 };

    /// <summary>Valori della tendina (gli stili) nell'ordine mostrato.</summary>
    private int[] ValuesOf(int control) => control switch
    {
        0 => VolumeOrder, 1 => EqOrder, 2 => FilterOrder, 3 => FxOrder,
        DjControl => Enumerable.Range(0, Presets.Length).ToArray(),
        BarsControl => Enumerable.Range(0, BarBeat is > 0 ? BarChoices.Length : SecondChoices.Length).ToArray(),
        _ => Enumerable.Range(0, LoopChoices.Length).ToArray(),
    };

    /// <summary>Durata di una battuta del brano che esce (null se le battute sono incerte).</summary>
    private double? BarBeat => _from?.Tail is { Reliable: true } t && t.Period > 0 ? t.Period * 4 : null;

    private int _loopBeats;
    private int _openControl = -1;
    private readonly Rect[] _controls = new Rect[6];
    private Rect _customPill, _djPill, _popup, _controlsArea;
    private readonly List<(Rect Bounds, int Index)> _optionHits = new();
    private int _pillLines = 1;

    private const double PillHeight = 32, PillGap = 4, ControlHeight = 50, ControlColumnGap = 36, OptionHeight = 36;

    private static string[] DjNames => Presets.Skip(FirstDjPreset).Select(p => p.Name).ToArray();

    private string[] OptionsOf(int control)
    {
        var names = control switch { 0 => VolumeNames, 1 => EqNames, 2 => FilterNames, 3 => FxNames, DjControl => Presets.Select(p => p.Name).ToArray(), BarsControl => BarNames(), _ => LoopNames };
        return control is >= 0 and <= 3 ? ValuesOf(control).Select(v => names[v]).ToArray() : names;
    }

    private string[] BarNames() => BarBeat is > 0
        ? BarChoices.Select(b => b == 1 ? "1 battuta" : b + " battute").ToArray()
        : SecondChoices.Select(s => s.ToString("0", System.Globalization.CultureInfo.CurrentCulture) + " secondi").ToArray();

    /// <summary>La scelta in corso nella tendina, come posizione nella lista (-1 = Auto, o nessuna voce della lista).</summary>
    private int CurrentOf(int control)
    {
        if (control == DjControl) return ActivePreset();
        if (control == BarsControl)
        {
            var lengths = BarBeat is double bar ? BarChoices.Select(b => b * bar).ToArray() : SecondChoices;
            int best = -1;
            for (int i = 0; i < lengths.Length; i++) if (Math.Abs(lengths[i] - _fade) < .05 * lengths[i]) best = i;
            return best;
        }
        if (_auto) return -1;
        return control switch
        {
            0 => Array.IndexOf(VolumeOrder, _vol), 1 => Array.IndexOf(EqOrder, _eq), 2 => Array.IndexOf(FilterOrder, _filter),
            3 => Array.IndexOf(FxOrder, _fx), _ => Math.Max(0, Array.IndexOf(LoopChoices, _loopBeats)),
        };
    }

    /// <summary>Testo della durata del passaggio sul pulsante delle battute.</summary>
    private string LengthText => _vol == TransitionCurves.VolumeNone && !_auto ? "Nessuna"
        : BarBeat is double bar ? (Math.Max(1, (int)Math.Round(_fade / bar)) is int n && n == 1 ? "1 battuta" : Math.Max(1, (int)Math.Round(_fade / bar)) + " battute")
        : _fade.ToString("0.0", System.Globalization.CultureInfo.CurrentCulture) + " s";

    /// <summary>Rapporto di tempo che porta il brano che entra su quello che esce (null: battute incerte o BPM troppo lontani).</summary>
    private double? MatchRatio => _from?.Tail is { Reliable: true } tail && _to?.Head is { Reliable: true, Bpm: > 0 } head
        ? CinecorePlayer2025.Audio.AutomixPlanner.MatchTempo(tail.Bpm, head.Bpm) : null;

    /// <summary>Acceso se il brano che entra viene davvero portato al tempo dell'altro (non solo se l'opzione e' scelta).</summary>
    private bool BeatmatchOn => _incomingSpeed is double speed ? Math.Abs(speed - 1) > .0005
        : CinecoreAudioSettings.Current.AutomixTempoSync && MatchRatio != null;

    private bool ControlDisabled(int control) => _vol == TransitionCurves.VolumeNone && !_auto && control is > 0 and < DjControl
        || control == BeatmatchControl && MatchRatio == null && _incomingSpeed == null;

    private string ControlValue(int control)
    {
        if (_auto && control is >= 0 and <= 4) return "Auto";
        return control switch
        {
            0 => VolumeNames[Math.Clamp(_vol, 0, VolumeNames.Length - 1)], 1 => EqNames[Math.Clamp(_eq, 0, EqNames.Length - 1)],
            2 => FilterNames[Math.Clamp(_filter, 0, FilterNames.Length - 1)], 3 => FxNames[Math.Clamp(_fx, 0, FxNames.Length - 1)],
            _ => LoopNames[Math.Max(0, Array.IndexOf(LoopChoices, _loopBeats))],
        };
    }

    // ------------------------------------------------------------------ layout

    /// <summary>Le pillole: Personalizzato (-1), le transizioni (0..7) e la tendina delle tecniche DJ (100 + DjControl).</summary>
    private IEnumerable<(string Text, int Index)> PillItems()
    {
        yield return ("Personalizzato", -1);
        for (int i = 0; i < FirstDjPreset; i++) yield return (Presets[i].Name, i);
        yield return (DjPillText, 100 + DjControl);
    }

    private string DjPillText => ActivePreset() is int active and >= 0 ? Presets[active].Name : "Personalizzato";
    private double PillFont => 13.5 * K;
    private double PillTextWidth((string Text, int Index) item) => Measure(item.Text, PillFont, DisplaySemibold) + P(30) + (item.Index >= 100 ? P(18) : 0);

    // [NOI, 2026-11-24] Impaginazione come l'Analisi HDR/SDR: niente pillole e niente griglia fitta. In alto due titoli
    // grandi che sono tendine (lo stile del passaggio e la durata), in basso le sei voci su una riga sola, come i numeri
    // grandi dell'analisi: la scelta in grande, il nome piccolo e spento sotto, con il pallino del colore della sua linea.
    private const double HeaderTitle = 28, ColumnValue = 17, ColumnLabel = 13;

    /// <summary>Altezza della riga delle voci in fondo, con il suo margine.</summary>
    private double BottomHeight(double width) => P(BottomGap) + P(ControlHeight) + P(22);
    // [NOI, 2026-11-25] Stacco ampio dalla riga del brano che entra: le voci erano attaccate alla parte sopra.
    private const double BottomGap = 56;

    private void LayoutBottom(double left, double width, double top)
    {
        _presetHits.Clear();
        _customPill = default;
        double rowsTop = top + P(BottomGap);
        _controlsArea = new Rect(left, rowsTop, width, P(ControlHeight));
        // [NOI, 2026-11-25] Colonne larghe quanto il loro contenuto e lo spazio libero diviso fra loro, come i numeri
        // dell'analisi: la prima sul bordo sinistro, Beatmatching su quello destro (prima sei colonne uguali lasciavano
        // un vuoto grande dopo "Attivo"). Se non ci stanno, il carattere scende un poco e poi si tagliano le piu' lunghe.
        double minGap = P(28), size = ColumnValue * K;
        double[] Widths(double px) => Enumerable.Range(0, 6).Select(i =>
            Math.Max(Measure(L10n.T(ControlNames[i]), ColumnLabel * K, DisplayRegular) + (i == BeatmatchControl ? 0 : P(13)),
                Math.Ceiling(Measure(L10n.T(i == BeatmatchControl ? BeatmatchValue : ControlValue(i)), px, DisplaySemibold)) + P(4) + (i == BeatmatchControl ? 0 : P(22)))).ToArray();
        var widths = Widths(size);
        while (size > 15.5 * K && widths.Sum() + minGap * 5 > width) { size -= .5 * K; widths = Widths(size); }
        _columnValueSize = size;
        double room = width - minGap * 5;
        if (widths.Sum() > room)
        {
            // Ancora troppo larghe: ogni colonna tiene almeno una quota uguale, le lunghe cedono il resto.
            double fair = room / 6, extra = room - widths.Where(w => w <= fair).Sum();
            double longSum = widths.Where(w => w > fair).Sum();
            widths = widths.Select(w => w <= fair ? w : Math.Max(fair, w / longSum * extra)).ToArray();
        }
        double gap = Math.Max(minGap, (width - widths.Sum()) / 5), x = left;
        for (int i = 0; i < 6; i++) { _controls[i] = new Rect(x, rowsTop, widths[i], P(ControlHeight)); x += widths[i] + gap; }
    }

    /// <summary>I due titoli in alto: stile del passaggio (tendina dei preset) e durata (tendina delle battute).</summary>
    private void LayoutHeader(Rect header)
    {
        double size = HeaderTitle * K, h = P(40);
        double styleW = Measure(DjPillText, size, DisplaySemibold) + P(28);
        _djPill = new Rect(header.Left, header.Top, styleW, h);
        _barsChip = new Rect(_djPill.Right + P(22), header.Top, Measure(LengthText, size, DisplaySemibold) + P(28), h);
        double b = P(34);
        _redoButton = new Rect(_help.Left - P(18) - b, _help.Center.Y - b / 2, b, b);
        _undoButton = new Rect(_redoButton.Left - P(4) - b, _redoButton.Top, b, b);
        // Togli mix: solo se la coppia ha un mix salvato, a sinistra di Annulla.
        double removeW = Measure(L10n.T(SavedToggleText), 14 * K, DisplayRegular) + P(12);
        _removeButton = _hasSaved ? new Rect(_undoButton.Left - P(14) - removeW, _undoButton.Top, removeW, b) : default;
    }

    private Rect _removeButton;
    private bool _hasSaved, _savedDisabled;
    private string SavedToggleText => _savedDisabled ? "Attiva mix" : "Disattiva mix";

    /// <summary>Un titolo-tendina: testo grande e freccia piccola, come "Luminosita' nel film" dell'analisi.</summary>
    private void DrawHeaderPicker(DrawingContext ctx, Rect r, string text, bool primary, bool hot, bool open, bool enabled)
    {
        double size = HeaderTitle * K;
        Color ink = !enabled ? A(UiTheme.Text, 80) : open || hot ? Colors.White : primary ? A(UiTheme.Text, 245) : A(UiTheme.Text, 120);
        TextIn(ctx, text, size, DisplaySemibold, ink, new Rect(r.Left, r.Top, r.Width - P(24), r.Height));
        if (enabled) DrawChevronDown(ctx, new Rect(r.Right - P(20), r.Top + P(3), P(14), r.Height), open, ink, P(4));
    }

    private void DrawHeader(DrawingContext ctx)
    {
        bool none = _vol == TransitionCurves.VolumeNone && !_auto;
        DrawHeaderPicker(ctx, _djPill, DjPillText, true, _hover == "djpill", _openControl == DjControl, true);
        DrawHeaderPicker(ctx, _barsChip, LengthText, false, _hover == "bars", _openControl == BarsControl, !none);
        // Sotto, piccolo e spento: i due brani (come il nome del film sotto i titoli dell'analisi).
        string sub = _fromTitle + "  →  " + _toTitle;
        if (_auto && AutoKindText.Length > 0) sub += "   ·   " + L10n.T(AutoKindText);
        TextIn(ctx, sub, 14 * K, DisplayRegular, A(UiTheme.Text, 120), new Rect(_header.Left, _djPill.Bottom + P(2), (_hasSaved ? _removeButton.Left : _undoButton.Left) - P(20) - _header.Left, P(22)));
        if (_hasSaved)
            TextIn(ctx, SavedToggleText, 14 * K, DisplayRegular, A(UiTheme.Text, _hover == "remove" ? 255 : 150), _removeButton, TextAlignment.Center);
        DrawHistoryButton(ctx, _undoButton, false, _undo.Count > 0, _hover == "undo");
        DrawHistoryButton(ctx, _redoButton, true, _redo.Count > 0, _hover == "redo");
    }

    // ------------------------------------------------------------------ disegno

    private void DrawBottom(DrawingContext ctx, double small)
    {
        for (int i = 0; i < 6; i++) DrawControl(ctx, i, K);
        if (_openControl >= 0) DrawPopup(ctx, K);
    }

    /// <summary>Un solo corpo per le sei scelte (quello che fa stare la piu' lunga), cosi' la riga resta uniforme.</summary>
    private double ColumnValueSize(double k) => _columnValueSize > 0 ? _columnValueSize : ColumnValue * k;
    private double _columnValueSize;

    private string BeatmatchValue => MatchRatio == null && _incomingSpeed == null ? "Non disponibile" : BeatmatchOn ? "Attivo" : "Spento";

    /// <summary>
    /// [NOI, 2026-11-25] Una voce in due righe sole: sopra il nome piccolo e spento con il pallino del colore della sua
    /// linea, sotto la scelta con la freccia. La spiegazione della scelta non e' piu' sempre scritta (riempiva la riga di
    /// testo): resta nel suggerimento al passaggio del puntatore.
    /// </summary>
    private void DrawControl(DrawingContext ctx, int i, double k)
    {
        var r = _controls[i];
        bool disabled = ControlDisabled(i), hot = _hover == "ctl" + i && !disabled, open = _openControl == i;
        string lane = i switch { 0 => "vol", 1 => "bass", 2 => "filter", 3 => "echo", 4 => "loop", _ => "" };
        double labelTop = r.Top, labelH = P(18), labelLeft = r.Left;
        if (lane != "")
        {
            ctx.DrawEllipse(B(A(LaneColor(lane), disabled ? 80 : 255)), null, new Point(r.Left + P(3.5), labelTop + labelH / 2), P(3.5), P(3.5));
            labelLeft += P(13);
        }
        TextIn(ctx, ControlNames[i], ColumnLabel * k, DisplayRegular, A(UiTheme.Text, disabled ? 70 : 125), new Rect(labelLeft, labelTop, r.Right - labelLeft, labelH));
        string value = i == BeatmatchControl ? BeatmatchValue : ControlValue(i);
        double size = ColumnValueSize(k), room = r.Width - (i == BeatmatchControl ? 0 : P(22));
        double valueTop = labelTop + labelH + P(4), valueH = P(26);
        TextIn(ctx, value, size, DisplaySemibold, A(UiTheme.Text, disabled ? 90 : hot || open ? 255 : 235), new Rect(r.Left, valueTop, room, valueH));
        if (i != BeatmatchControl && !disabled)
            DrawChevronDown(ctx, new Rect(Math.Min(r.Left + Measure(value, size, DisplaySemibold) + P(4), r.Right - P(16)), valueTop, P(14), valueH),
                open, A(UiTheme.Text, hot || open ? 255 : 110), P(3.5));
    }

    private void DrawChevronDown(DrawingContext ctx, Rect r, bool up, Color ink, double size)
    {
        double cx = r.Center.X, cy = r.Center.Y, s = size, d = up ? -1 : 1;
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(cx - s, cy - s * .5 * d), false);
            c.LineTo(new Point(cx, cy + s * .5 * d));
            c.LineTo(new Point(cx + s, cy - s * .5 * d));
            c.EndFigure(false);
        }
        ctx.DrawGeometry(null, new Pen(B(ink), Math.Max(1.5, 1.8 * K), lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), g);
    }

    private int _popupFor = -1;
    private DateTime _popupAt;

    /// <summary>
    /// [NOI, 2026-11-24] Tendina come i menu della libreria: niente riquadro, la pagina si vela e le voci compaiono come
    /// testo una dopo l'altra (scelta e voce sotto il puntatore in grassetto, le altre attenuate). Salgono sopra la voce
    /// aperta, che resta in chiaro sopra il velo; una lista lunga va su due colonne.
    /// </summary>
    private void DrawPopup(DrawingContext ctx, double k)
    {
        int c = _openControl;
        if (c != _popupFor) { _popupFor = c; _popupAt = DateTime.UtcNow; }
        double ms = (DateTime.UtcNow - _popupAt).TotalMilliseconds;
        var options = OptionsOf(c);
        if (ms < 190 + options.Length * 25) Avalonia.Threading.Dispatcher.UIThread.Post(InvalidateVisual, Avalonia.Threading.DispatcherPriority.Background);
        double veil = Math.Clamp(ms / 190, 0, 1); veil = 1 - (1 - veil) * (1 - veil);
        var page = new Rect(Bounds.Size);
        ctx.FillRectangle(B(Color.FromArgb((byte)(185 * veil), 0, 0, 0)), page);

        var anchor = c == DjControl ? _djPill : c == BarsControl ? _barsChip : _controls[c];
        double font = 15 * k, pad = P(14), helpFont = 12.5 * k;
        // Con le spiegazioni sotto ogni voce la riga e' piu' alta.
        bool helped = c is >= 0 and <= 4;
        double rowH = Math.Round(font * (helped ? 2.85 : 2.05));
        double textW = options.Select((o, j) => Math.Max(Measure(o, font, DisplaySemibold), helped ? Measure(L10n.T(OptionHelp(c, j)), helpFont, DisplayRegular) : 0)).Max();
        // Le voci in basso salgono sopra la loro riga; i due titoli in alto aprono l'elenco sotto di se'.
        bool below = c >= 6;
        double bottom = below ? Bounds.Height - P(16) : anchor.Top - P(14);
        double room = below ? bottom - anchor.Bottom - P(12) : bottom - P(8);
        int cols = options.Length * rowH > room && options.Length > 6 ? 2 : 1;
        int perCol = (int)Math.Ceiling(options.Length / (double)cols);
        double colW = textW + pad * 2 + P(24), w = colW * cols, h = perCol * rowH;
        bool right = false;
        // Testo allineato a quello della voce o del titolo.
        double x = anchor.Left - pad;
        x = Math.Clamp(x, P(8), Math.Max(P(8), Bounds.Width - w - P(8)));
        double y = below ? anchor.Bottom + P(12) : Math.Max(P(8), bottom - h);
        _popup = new Rect(x, y, w, h);
        // Vignettatura dietro le voci: quasi nera vicino, piu' leggera verso i bordi (come il selettore dei colori).
        double reach = Math.Max(w, h) * .95 + P(80);
        var centre = new RelativePoint(_popup.Center, RelativeUnit.Absolute);
        ctx.FillRectangle(new RadialGradientBrush
        {
            Center = centre, GradientOrigin = centre,
            RadiusX = new RelativeScalar(reach, RelativeUnit.Absolute), RadiusY = new RelativeScalar(reach, RelativeUnit.Absolute),
            GradientStops = { new GradientStop(Color.FromArgb((byte)(235 * veil), 0, 0, 0), .45), new GradientStop(Color.FromArgb(0, 0, 0, 0), 1) },
        }, page);
        // La voce aperta resta leggibile sopra il velo.
        if (c < 6) DrawControl(ctx, c, k);
        else DrawHeaderPicker(ctx, anchor, c == DjControl ? DjPillText : LengthText, true, false, true, true);


        _optionHits.Clear();
        int current = CurrentOf(c);
        for (int j = 0; j < options.Length; j++)
        {
            // Dal basso verso l'alto: la voce piu' vicina a quella aperta compare per prima.
            int fromAnchor = below ? j % perCol : perCol - 1 - (j % perCol);
            double t = Math.Clamp((ms - fromAnchor * 25) / 190, 0, 1), eased = 1 - Math.Pow(1 - t, 3);
            var r = new Rect(x + (j / perCol) * colW, y + (j % perCol) * rowH, colW, rowH);
            _optionHits.Add((r, j));
            if (eased <= .01) continue;
            bool strong = j == current || _hover == "opt" + j;
            var face = strong ? DisplaySemibold : DisplayRegular;
            double tw = Measure(options[j], font, face);
            double tx = right && cols == 1 ? r.Right - pad - tw : r.Left + pad;
            double lift = Math.Round(P(10) * (1 - eased));
            if (!helped)
                TextIn(ctx, options[j], font, face, A(Colors.White, (strong ? 255 : 150) * eased), new Rect(tx, r.Top + lift, tw + P(4), r.Height));
            else
            {
                TextIn(ctx, options[j], font, face, A(Colors.White, (strong ? 255 : 165) * eased), new Rect(tx, r.Top + lift + P(4), tw + P(4), r.Height * .5));
                string help = OptionHelp(c, j);
                if (help.Length > 0)
                    TextIn(ctx, help, helpFont, DisplayRegular, A(Colors.White, (strong ? 175 : 105) * eased), new Rect(tx, r.Top + lift + r.Height * .5, r.Width - pad, r.Height * .4));
            }
        }
    }

    // ------------------------------------------------------------------ input

    /// <summary>Hit-test della tendina aperta (null = nessuna tendina aperta).</summary>
    private string? PopupHit(Point p)
    {
        if (_openControl < 0) return null;
        foreach (var (r, j) in _optionHits) if (r.Contains(p)) return "opt" + j;
        if (_popup.Contains(p)) return "popup";
        if (_djPill.Contains(p)) return "djpill";
        if (_barsChip.Contains(p)) return "bars";
        for (int i = 0; i < 6; i++) if (_controls[i].Contains(p)) return "ctl" + i;
        if (_close.Contains(p)) return "close";
        return "popupBg";
    }

    /// <summary>Pillole e voci in basso.</summary>
    private string? BottomHit(Point p)
    {
        foreach (var (r, i) in _presetHits) if (r.Contains(p)) return "preset" + i;
        if (_djPill.Contains(p)) return "djpill";
        if (_customPill.Contains(p)) return "custom";
        for (int i = 0; i < 6; i++) if (_controls[i].Contains(p)) return "ctl" + i;
        return null;
    }

    /// <summary>Clic sui comandi in basso. Vero se e' stato gestito.</summary>
    private bool ControlPressed(string hit)
    {
        if (hit is "popup" or "custom") return true;
        if (hit is "popupBg") { _openControl = -1; InvalidateVisual(); return true; }
        if (hit == "djpill") { _openControl = _openControl == DjControl ? -1 : DjControl; InvalidateVisual(); return true; }
        if (hit == "bars")
        {
            if (!(_vol == TransitionCurves.VolumeNone && !_auto)) _openControl = _openControl == BarsControl ? -1 : BarsControl;
            InvalidateVisual();
            return true;
        }
        if (hit == "remove") { ToggleSaved(); return true; }
        if (hit == "undo") { Undo(); return true; }
        if (hit == "redo") { Redo(); return true; }
        if (hit.StartsWith("opt", StringComparison.Ordinal) && int.TryParse(hit[3..], out int option) && _openControl >= 0)
        {
            int control = _openControl;
            _openControl = -1;
            Choose(control, option);
            return true;
        }
        if (hit.StartsWith("ctl", StringComparison.Ordinal) && int.TryParse(hit[3..], out int ctl) && ctl is >= 0 and < 6)
        {
            if (ControlDisabled(ctl)) return true;
            if (ctl == BeatmatchControl)
            {
                _openControl = -1; _userChanged = true;
                // Spento: il brano che entra resta al suo tempo (1). Acceso: l'aggancio automatico, o il rapporto dei BPM
                // se l'aggancio e' spento nelle impostazioni.
                SetTempo(BeatmatchOn ? 1.0 : CinecoreAudioSettings.Current.AutomixTempoSync ? null : MatchRatio);
                RefinePhaseAsync();
            }
            else _openControl = _openControl == ctl ? -1 : ctl;
            InvalidateVisual();
            return true;
        }
        return false;
    }

    /// <summary>La scelta fatta nella tendina: cambia solo quella voce e toglie le curve disegnate a mano della sua corsia.</summary>
    private void Choose(int control, int option)
    {
        _userChanged = true;
        if (control == DjControl) { ApplyPreset(Math.Clamp(option, 0, Presets.Length - 1)); return; }
        StopPreview();
        if (control == BarsControl)
        {
            // Come trascinare il bordo destro: il passaggio dura quelle battute, l'inizio resta dov'e'.
            double length = BarBeat is double bar ? BarChoices[Math.Clamp(option, 0, BarChoices.Length - 1)] * bar : SecondChoices[Math.Clamp(option, 0, SecondChoices.Length - 1)];
            _fade = Math.Clamp(length, 0.5, MaxFade);
            // Il passaggio deve stare nel brano che esce: se sfora, l'uscita si anticipa (come con il bordo sinistro).
            if (_outAt + _fade > _fromDuration) _outAt = Math.Max(0, _fromDuration - _fade);
            _auto = false;
            FitView();
            RefinePhaseAsync();
            InvalidateVisual();
            return;
        }
        if (_auto) LeaveAuto();
        switch (control)
        {
            case 0: ClearLanes("vol"); _vol = VolumeOrder[Math.Clamp(option, 0, VolumeOrder.Length - 1)]; break;
            case 1: ClearLanes("bass"); _eq = EqOrder[Math.Clamp(option, 0, EqOrder.Length - 1)]; break;
            case 2: ClearLanes("filter"); _filter = FilterOrder[Math.Clamp(option, 0, FilterOrder.Length - 1)]; break;
            case 3: ClearLanes("echo"); _fx = FxOrder[Math.Clamp(option, 0, FxOrder.Length - 1)]; break;
            case 4: _loopBeats = LoopChoices[Math.Clamp(option, 0, LoopChoices.Length - 1)]; break;
        }
        InvalidateVisual();
    }

    private string? ControlTip(string hover)
    {
        if (hover == "djpill") return "Stile del passaggio: i passaggi pronti e le tecniche da DJ. Personalizzato quando ritocchi le voci o le linee";
        if (hover == "bars") return "Durata del passaggio";
        if (hover == "undo") return _undo.Count > 0 ? "Annulla (Ctrl+Z)" : "Niente da annullare";
        if (hover == "redo") return _redo.Count > 0 ? "Ripeti (Ctrl+Y)" : "Niente da ripetere";
        if (hover.StartsWith("ctl", StringComparison.Ordinal) && int.TryParse(hover[3..], out int c) && c is >= 0 and < 6)
        {
            // La spiegazione della scelta in corso (prima sempre scritta sotto la voce) sta qui.
            string now = CurrentHelp(c);
            string tip = c switch
            {
                0 => "Volume: come si incrociano i due brani (la linea bianca)",
                1 => "EQ: quando i bassi passano da un brano all'altro (la linea gialla)",
                2 => "Filtra: passa-alto e passa-basso durante il passaggio (la linea rosa)",
                3 => "Effetti da DJ sul brano che esce: eco (la linea viola), riverbero, brake, spinback…",
                4 => "Looping: il brano che esce ripete i primi battiti del passaggio finché l'altro non è entrato; il dimezzamento lo accorcia verso la fine",
                _ => MatchRatio == null && _incomingSpeed == null
                    ? "Beatmatching: non disponibile, le battute sono incerte o i BPM troppo diversi"
                    : "Beatmatching: porta il brano che entra al tempo di quello che esce. Spento, ognuno resta al suo tempo",
            };
            return now.Length > 0 ? L10n.T(tip) + ". " + L10n.T("Ora") + ": " + L10n.T(now) : tip;
        }
        return null;
    }

    /// <summary>Prove: "open:3" apre la tendina (6 = tecniche DJ), "pick:3:2" sceglie, "toggle" il beatmatching, "close".</summary>
    internal void QaControl(string argument)
    {
        var parts = argument.Split(':');
        _helpOpen = false;
        if (parts[0] == "open") { _openControl = int.Parse(parts[1]); InvalidateVisual(); }
        else if (parts[0] == "pick") { _openControl = -1; BeginEdit(); Choose(int.Parse(parts[1]), int.Parse(parts[2])); EndEdit(); }
        else if (parts[0] == "undo") Undo();
        else if (parts[0] == "redo") Redo();
        else if (parts[0] == "toggle") ControlPressed("ctl" + BeatmatchControl);
        else if (parts[0] == "close") { _openControl = -1; InvalidateVisual(); }
        else if (parts[0] == "hover") { _hover = parts[1]; InvalidateVisual(); }
    }
}
