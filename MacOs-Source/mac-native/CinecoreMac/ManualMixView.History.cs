using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using CinecorePlayer2025.Audio;

namespace CinecoreMac;

/// <summary>
/// [NOI, 2026-11-24] Annulla / Ripeti del mix manuale (come l'editor di Spotify) e prove con il mouse simulato.
/// Ogni gesto (clic, trascinamento, scelta in una tendina) diventa un passo: lo stato prima del gesto si salva solo se il
/// gesto ha cambiato davvero qualcosa, cosi' i clic "a vuoto" (ascolto, tendine aperte e chiuse) non riempiono la storia.
/// </summary>
internal sealed partial class ManualMixView
{
    private sealed record Snapshot(double OutAt, double InAt, double Fade, int Vol, int Eq, int Filter, int Fx, int Loop,
        double? Speed, bool Auto, Dictionary<string, double[]>? Lanes)
    {
        public string Key => string.Join("|", OutAt.ToString("R", CultureInfo.InvariantCulture), InAt.ToString("R", CultureInfo.InvariantCulture),
            Fade.ToString("R", CultureInfo.InvariantCulture), Vol, Eq, Filter, Fx, Loop, Speed?.ToString("R", CultureInfo.InvariantCulture) ?? "-", Auto,
            Lanes == null ? "-" : string.Join(";", Lanes.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + "=" + string.Join(",", kv.Value.Select(v => v.ToString("R", CultureInfo.InvariantCulture))))));
    }

    private readonly Stack<Snapshot> _undo = new(), _redo = new();
    private Snapshot? _editBase;
    private Rect _undoButton, _redoButton;

    private Snapshot Capture() => new(_outAt, _inAt, _fade, _vol, _eq, _filter, _fx, _loopBeats, _incomingSpeed, _auto, LanesForSave());

    private void Restore(Snapshot s)
    {
        StopPreview();
        _outAt = s.OutAt; _inAt = s.InAt; _fade = s.Fade; _vol = s.Vol; _eq = s.Eq; _filter = s.Filter; _fx = s.Fx;
        _loopBeats = s.Loop; _incomingSpeed = s.Speed; _auto = s.Auto;
        LoadLanes(s.Lanes);
        _openControl = -1; _lanePoint = false;
        _userChanged = true;
        _phaseJob++;
        InvalidateVisual();
    }

    /// <summary>Inizio di un gesto: si ricorda lo stato di partenza.</summary>
    private void BeginEdit() { if (_ready) _editBase ??= Capture(); }

    /// <summary>Fine di un gesto: se lo stato e' cambiato, quello di partenza diventa un passo da annullare.</summary>
    private void EndEdit()
    {
        if (_editBase is not { } before) return;
        _editBase = null;
        if (before.Key == Capture().Key) return;
        _undo.Push(before);
        _redo.Clear();
        while (_undo.Count > 200) { var keep = _undo.Reverse().Skip(1).ToArray(); _undo.Clear(); foreach (var s in keep) _undo.Push(s); }
    }

    private void Undo()
    {
        _editBase = null; // il clic su "Annulla" non e' un gesto da ricordare
        if (_undo.Count == 0) return;
        _redo.Push(Capture());
        Restore(_undo.Pop());
    }

    private void Redo()
    {
        _editBase = null;
        if (_redo.Count == 0) return;
        _undo.Push(Capture());
        Restore(_redo.Pop());
    }

    private void ResetHistory() { _undo.Clear(); _redo.Clear(); _editBase = null; }

    /// <summary>Annulla e Ripeti con le icone Lucide dell'editor delle foto (prima frecce disegnate a mano).</summary>
    private void DrawHistoryButton(DrawingContext ctx, Rect r, bool redo, bool enabled, bool hot)
    {
        var ink = A(UiTheme.Text, !enabled ? 70 : hot ? 255 : 190);
        double side = Math.Round(Math.Min(r.Width, r.Height) * .62);
        var dest = new Rect(Math.Round(r.Center.X - side / 2), Math.Round(r.Center.Y - side / 2), side, side);
        SvgIcon.Get("Icons.Lucide/" + (redo ? "redo" : "undo") + ".svg")?.Draw(ctx, dest, ink);
    }

    // ------------------------------------------------------------------ prove con il mouse simulato

    private readonly Pointer _qaPointer = new(Pointer.GetNextFreeId(), PointerType.Mouse, true);
    private ulong _qaTime = 1;

    /// <summary>
    /// Prove: "down:x:y[:right|:shift]", "move:x:y", "up:x:y", "click:x:y", "drag:x1:y1:x2:y2" (in pixel logici della
    /// scheda). Passano dagli stessi gestori del mouse vero.
    /// </summary>
    internal void QaMouse(string argument)
    {
        var p = argument.Split(':');
        double N(int i) => double.Parse(p[i], CultureInfo.InvariantCulture);
        bool right = p.Contains("right"), shift = p.Contains("shift");
        var mods = shift ? KeyModifiers.Shift : KeyModifiers.None;
        Visual root = this.GetVisualRoot() as Visual ?? this;
        Point Root(Point local) => this.TranslatePoint(local, root) ?? local;
        PointerPointProperties Props(PointerUpdateKind kind, bool pressed) => new(
            (pressed ? right ? RawInputModifiers.RightMouseButton : RawInputModifiers.LeftMouseButton : RawInputModifiers.None) | (shift ? RawInputModifiers.Shift : RawInputModifiers.None), kind);
        void Down(Point at) => OnPointerPressed(new PointerPressedEventArgs(this, _qaPointer, root, Root(at), _qaTime++,
            Props(right ? PointerUpdateKind.RightButtonPressed : PointerUpdateKind.LeftButtonPressed, true), mods));
        void Move(Point at, bool pressed) => OnPointerMoved(new PointerEventArgs(PointerMovedEvent, this, _qaPointer, root, Root(at), _qaTime++,
            Props(PointerUpdateKind.Other, pressed), mods));
        void Up(Point at) => OnPointerReleased(new PointerReleasedEventArgs(this, _qaPointer, root, Root(at), _qaTime++,
            Props(right ? PointerUpdateKind.RightButtonReleased : PointerUpdateKind.LeftButtonReleased, false), mods, right ? MouseButton.Right : MouseButton.Left));
        switch (p[0])
        {
            case "down": Down(new Point(N(1), N(2))); break;
            case "move": Move(new Point(N(1), N(2)), _drag != null); break;
            case "up": Up(new Point(N(1), N(2))); break;
            case "click": { var at = new Point(N(1), N(2)); Move(at, false); Down(at); Up(at); break; }
            case "drag":
            {
                var a = new Point(N(1), N(2)); var b = new Point(N(3), N(4));
                Move(a, false); Down(a);
                for (int i = 1; i <= 12; i++) Move(new Point(a.X + (b.X - a.X) * i / 12, a.Y + (b.Y - a.Y) * i / 12), true);
                Up(b);
                break;
            }
        }
        Console.Error.WriteLine($"[qa] mouse {argument} -> hover={_hover} drag={_drag ?? "-"} undo={_undo.Count} redo={_redo.Count}");
    }

    /// <summary>Prove: posizioni dei comandi, per scrivere i clic.</summary>
    internal string QaRects()
    {
        static string R(Rect r) => string.Create(CultureInfo.InvariantCulture, $"{r.X:0},{r.Y:0},{r.Width:0},{r.Height:0}");
        var parts = new List<string>
        {
            "size=" + R(new Rect(Bounds.Size)), "editor=" + R(_editor), "laneA=" + R(_laneA), "laneB=" + R(_laneB),
            "x0=" + X(0).ToString("0", CultureInfo.InvariantCulture), "x1=" + X(_fade).ToString("0", CultureInfo.InvariantCulture),
            "playMix=" + R(_playMix), "bars=" + R(_barsChip), "undo=" + R(_undoButton), "redo=" + R(_redoButton), "close=" + R(_close),
            "custom=" + R(_customPill), "dj=" + R(_djPill),
        };
        parts.AddRange(_presetHits.Select(h => $"preset{h.Index}=" + R(h.Bounds)));
        parts.AddRange(_controls.Select((r, i) => $"ctl{i}=" + R(r)));
        parts.AddRange(_optionHits.Select(h => $"opt{h.Index}=" + R(h.Bounds)));
        foreach (var lane in VisibleLanes())
            foreach (bool outgoing in new[] { true, false })
            {
                var keep = _editLane; _editLane = lane;
                var pts = LanePointsFor(outgoing, lane).Select(pt => LanePoint(outgoing, pt)).Select(c => string.Create(CultureInfo.InvariantCulture, $"{c.X:0}/{c.Y:0}"));
                parts.Add($"{(outgoing ? "out" : "in")}.{lane}=" + string.Join(" ", pts));
                _editLane = keep;
            }
        return string.Join(" ", parts);
    }
}
