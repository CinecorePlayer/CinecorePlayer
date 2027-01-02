using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace CinecoreMac;

/// <summary>
/// I segni di "Disegna": stile (colore, spessore, opacita', riempimento, tratteggio), selezione, spostamento e disegno.
/// Schermo e file salvato usano lo stesso disegno (Skia), quindi la copia e' identica a quello che si vede.
/// </summary>
internal sealed partial class PhotoEditCanvas
{
    internal enum Tool { Select, Pen, Marker, Eraser, Line, Arrow, Box, Ellipse, Text, Number, Blur, Pixelate, Picker, Filter, Rotate, Undo, Redo, Adjust, Crop }

    private sealed class Mark
    {
        public Tool Kind;
        public List<Point> Points = new();
        public Color Color;
        /// <summary>Spessore del tratto, o grana della sfocatura e dei quadretti, in pixel della foto.</summary>
        public double Width;
        /// <summary>Altezza del testo o raggio del numero, in pixel della foto.</summary>
        public double Size;
        public string Text = "";
        public double Opacity = 1;
        public bool Filled, Dashed;

        public Mark Copy() => new() { Kind = Kind, Points = Points.ToList(), Color = Color, Width = Width, Size = Size, Text = Text, Opacity = Opacity, Filled = Filled, Dashed = Dashed };
        public void Assign(Mark o) { Points = o.Points.ToList(); Color = o.Color; Width = o.Width; Size = o.Size; Text = o.Text; Opacity = o.Opacity; Filled = o.Filled; Dashed = o.Dashed; }
    }

    internal static bool IsZone(Tool t) => t is Tool.Blur or Tool.Pixelate;
    internal static bool IsShape(Tool t) => t is Tool.Box or Tool.Ellipse;
    private static bool IsFreehand(Tool t) => t is Tool.Pen or Tool.Marker;
    private static bool IsStamp(Tool t) => t is Tool.Text or Tool.Number;

    // ------------------------------------------------------------------ stile
    private sealed class Style { public double Amount = 25, Opacity = 100; public bool Filled, Dashed; }
    private readonly Dictionary<Tool, Style> _styles = new()
    {
        [Tool.Marker] = new() { Amount = 62, Opacity = 42 }, [Tool.Arrow] = new() { Amount = 32 },
        [Tool.Text] = new() { Amount = 30 }, [Tool.Number] = new() { Amount = 32, Filled = true },
        [Tool.Blur] = new() { Amount = 50 }, [Tool.Pixelate] = new() { Amount = 50 },
    };
    private Style StyleOf(Tool tool) { if (!_styles.TryGetValue(tool, out var s)) _styles[tool] = s = new Style(); return s; }

    private Mark? _selected;
    /// <summary>Il segno a cui si applicano i comandi di stile: quello che si scrive o quello scelto.</summary>
    private Mark? Target => _typing ?? _selected;
    public bool HasSelection => _selected != null;
    public bool HasMarks => _marks.Count > 0;
    /// <summary>Lo strumento (o il tipo del segno scelto) di cui il pannello mostra lo stile.</summary>
    public Tool StyleKind => Target?.Kind ?? _tool;
    public Color CurrentColor => Target?.Color ?? _color;
    public double Amount => Target is { } m ? AmountOf(m) : StyleOf(_tool).Amount;
    public double InkOpacity => Target is { } m ? Math.Round(m.Opacity * 100) : StyleOf(_tool).Opacity;
    public bool Filled => Target?.Filled ?? StyleOf(_tool).Filled;
    public bool Dashed => Target?.Dashed ?? StyleOf(_tool).Dashed;
    /// <summary>Spessore (o altezza) a schermo, per l'esempio nel pannello.</summary>
    public double ShownAmount
    {
        get
        {
            if (_image == null) return 2;
            double k = ImageRect().Width / _image.Width;
            return (Target is { } m ? IsStamp(m.Kind) ? m.Size : m.Width : Measure(_tool, StyleOf(_tool).Amount)) * k;
        }
    }

    // Da 1-100 alla misura in pixel della foto: fine in basso, larga in alto.
    private (double Min, double Range, double Power) Scale(Tool tool)
    {
        double longSide = Math.Max(_image!.Width, _image.Height), shortSide = Math.Min(_image.Width, _image.Height);
        return tool switch
        {
            Tool.Text => (shortSide * .015, shortSide * .30, 1.5),
            Tool.Number => (shortSide * .010, shortSide * .11, 1.5),
            Tool.Blur or Tool.Pixelate => (longSide * .003, longSide * .05, 1.5),
            _ => (longSide * .0006, longSide * .034, 1.6),
        };
    }
    private double Measure(Tool tool, double amount)
    {
        var (min, range, power) = Scale(tool);
        return min + range * Math.Pow(Math.Clamp(amount, 0, 100) / 100, power);
    }
    private double AmountOf(Mark m)
    {
        var (min, range, power) = Scale(m.Kind);
        double size = IsStamp(m.Kind) ? m.Size : m.Width;
        return Math.Round(Math.Clamp(Math.Pow(Math.Max(0, size - min) / range, 1 / power) * 100, 1, 100));
    }

    private Mark NewMark(Tool kind, Point at)
    {
        var s = StyleOf(kind);
        var mark = new Mark { Kind = kind, Color = _color, Opacity = s.Opacity / 100, Filled = s.Filled, Dashed = s.Dashed };
        if (IsStamp(kind)) mark.Size = Measure(kind, s.Amount); else mark.Width = Measure(kind, s.Amount);
        mark.Points.Add(at);
        return mark;
    }

    private const int StyleEdit = 1000;
    /// <summary>Cambia lo stile del segno scelto (annullabile; un trascinamento del cursore e' un passo solo).</summary>
    private void Restyle(int edit, Action<Mark> change)
    {
        if (_typing != null) { change(_typing); Changed(); return; }
        if (_selected is not { } mark) return;
        var before = mark.Copy();
        change(mark);
        var after = mark.Copy();
        Remember(new Edit(() => mark.Assign(before), () => mark.Assign(after), Slider: StyleEdit + edit));
        Changed();
    }

    public void SetColor(Color color)
    {
        _color = Color.FromRgb(color.R, color.G, color.B);
        if (Target != null) { Restyle(0, m => m.Color = _color); _activeSlider = -1; }
        else Changed();
    }
    public void SetAmount(double value)
    {
        value = Math.Clamp(value, 1, 100);
        var kind = StyleKind;
        StyleOf(kind).Amount = value;
        if (Target == null) { Changed(); return; }
        Restyle(1, m => { if (IsStamp(m.Kind)) m.Size = Measure(m.Kind, value); else m.Width = Measure(m.Kind, value); });
    }
    public void SetOpacity(double value)
    {
        value = Math.Clamp(value, 5, 100);
        StyleOf(StyleKind).Opacity = value;
        if (Target == null) Changed(); else Restyle(2, m => m.Opacity = value / 100);
    }
    public void SetFilled(bool on)
    {
        StyleOf(StyleKind).Filled = on;
        if (Target == null) Changed(); else { Restyle(3, m => m.Filled = on); _activeSlider = -1; }
    }
    public void SetDashed(bool on)
    {
        StyleOf(StyleKind).Dashed = on;
        if (Target == null) Changed(); else { Restyle(4, m => m.Dashed = on); _activeSlider = -1; }
    }

    // ------------------------------------------------------------------ comandi sul segno scelto
    public void DeleteSelected()
    {
        if (_selected is not { } mark) return;
        int index = _marks.IndexOf(mark);
        _selected = null;
        _marks.Remove(mark); Did(mark, erase: true, index);
        Changed();
    }

    public void DuplicateSelected()
    {
        if (_selected is not { } mark || _image == null) return;
        var copy = mark.Copy();
        double shift = Math.Max(_image.Width, _image.Height) * .025;
        for (int i = 0; i < copy.Points.Count; i++) copy.Points[i] += new Vector(shift, shift);
        _marks.Add(copy); Did(copy);
        _selected = copy;
        Changed();
    }

    public void RaiseSelected()
    {
        if (_selected is not { } mark || _marks.IndexOf(mark) is var from && from == _marks.Count - 1) return;
        void Place(int index) { _marks.Remove(mark); _marks.Insert(Math.Min(index, _marks.Count), mark); }
        Remember(new Edit(() => Place(from), () => Place(int.MaxValue)));
        Place(int.MaxValue);
        Changed();
    }

    public void ClearMarks()
    {
        FinishTyping();
        if (_marks.Count == 0) return;
        var all = _marks.ToList();
        _selected = null;
        Remember(new Edit(() => _marks.AddRange(all), () => _marks.Clear()));
        _marks.Clear();
        Changed();
    }

    // ------------------------------------------------------------------ selezione e spostamento
    private Mark? _grabbed, _grabStart;
    private int _grabHandle = -1; // -1 = spostamento
    private Point _grabFrom;

    private Rect MarkBounds(Mark m)
    {
        if (m.Points.Count == 0) return default;
        if (m.Kind == Tool.Number) return new Rect(m.Points[0].X - m.Size, m.Points[0].Y - m.Size, m.Size * 2, m.Size * 2);
        if (m.Kind == Tool.Text)
        {
            using var font = new SKFont(Face, (float)m.Size);
            return new Rect(m.Points[0].X, m.Points[0].Y - m.Size * .6, Math.Max(m.Size * .5, Wide(font, m.Text)), m.Size * 1.2).Inflate(m.Filled ? m.Size * .25 : 0);
        }
        double l = m.Points.Min(p => p.X), t = m.Points.Min(p => p.Y), r = m.Points.Max(p => p.X), b = m.Points.Max(p => p.Y);
        var box = new Rect(l, t, r - l, b - t);
        return IsZone(m.Kind) ? box : box.Inflate(m.Width / 2);
    }

    /// <summary>Le maniglie del segno scelto, in pixel della foto.</summary>
    private Point[] Handles(Mark m)
    {
        if (m.Kind is Tool.Line or Tool.Arrow) return new[] { m.Points[0], m.Points[^1] };
        var b = MarkBounds(m);
        return IsShape(m.Kind) || IsZone(m.Kind) ? new[] { b.TopLeft, b.TopRight, b.BottomLeft, b.BottomRight } : new[] { b.BottomRight };
    }

    private int HandleAt(Point screen)
    {
        if (_selected == null || _image == null) return -1;
        var full = ImageRect(); double k = full.Width / _image.Width;
        var handles = Handles(_selected);
        for (int i = 0; i < handles.Length; i++)
        {
            var p = new Point(full.X + handles[i].X * k, full.Y + handles[i].Y * k);
            if (Math.Abs(p.X - screen.X) <= 11 && Math.Abs(p.Y - screen.Y) <= 11) return i;
        }
        return -1;
    }

    /// <summary>Clic con "Seleziona": prende una maniglia, un segno da spostare, o toglie la scelta.</summary>
    private void SelectPressed(Point screen, bool twice, IPointer pointer)
    {
        int handle = HandleAt(screen);
        if (handle < 0)
        {
            _selected = MarkAt(screen);
            if (twice && _selected is { Kind: Tool.Text } text) { Retype(text); Changed(); return; }
        }
        if (_selected != null)
        {
            _grabbed = _selected; _grabStart = _selected.Copy(); _grabHandle = handle; _grabFrom = ToImage(screen, clamp: false);
            pointer.Capture(this);
        }
        Changed();
    }

    private void Grabbed(Point screen, bool constrain)
    {
        var m = _grabbed!; var s = _grabStart!;
        var at = ToImage(screen, clamp: false);
        var delta = at - _grabFrom;
        if (_grabHandle < 0) { m.Points = s.Points.Select(p => p + delta).ToList(); return; }
        if (m.Kind is Tool.Line or Tool.Arrow)
        {
            var fixedEnd = _grabHandle == 0 ? s.Points[^1] : s.Points[0];
            var end = constrain ? Constrain(m.Kind, fixedEnd, at) : at;
            m.Points = _grabHandle == 0 ? new() { end, fixedEnd } : new() { fixedEnd, end };
        }
        else if (IsShape(m.Kind) || IsZone(m.Kind))
        {
            double l = s.Points.Min(p => p.X), t = s.Points.Min(p => p.Y), r = s.Points.Max(p => p.X), b = s.Points.Max(p => p.Y);
            var opposite = _grabHandle switch { 0 => new Point(r, b), 1 => new Point(l, b), 2 => new Point(r, t), _ => new Point(l, t) };
            m.Points = new() { opposite, constrain ? Constrain(m.Kind, opposite, at) : at };
        }
        else
        {
            var box = MarkBounds(s);
            double was = Math.Max(1, Math.Sqrt(box.Width * box.Width + box.Height * box.Height));
            double k = Math.Clamp(Math.Max((at.X - box.X) / Math.Max(1, box.Width), (at.Y - box.Y) / Math.Max(1, box.Height)), 12 / was, 40);
            if (m.Kind == Tool.Number) m.Size = s.Size * k;
            else if (m.Kind == Tool.Text) { m.Size = s.Size * k; m.Points[0] = new Point(s.Points[0].X, box.Y + m.Size * (m.Filled ? .85 : .6)); }
            else m.Points = s.Points.Select(p => new Point(box.X + (p.X - box.X) * k, box.Y + (p.Y - box.Y) * k)).ToList();
        }
    }

    private void Released()
    {
        var m = _grabbed!; var before = _grabStart!;
        _grabbed = _grabStart = null;
        if (m.Size == before.Size && m.Points.SequenceEqual(before.Points)) { Changed(); return; }
        var after = m.Copy();
        Remember(new Edit(() => m.Assign(before), () => m.Assign(after)));
        Changed();
    }

    /// <summary>Con Maiusc: linee a passi di 45 gradi, riquadri quadrati ed ellissi tonde.</summary>
    private static Point Constrain(Tool kind, Point from, Point to)
    {
        double dx = to.X - from.X, dy = to.Y - from.Y;
        if (kind is Tool.Line or Tool.Arrow)
        {
            double a = Math.Round(Math.Atan2(dy, dx) / (Math.PI / 4)) * (Math.PI / 4), l = Math.Sqrt(dx * dx + dy * dy);
            return new Point(from.X + Math.Cos(a) * l, from.Y + Math.Sin(a) * l);
        }
        if (!IsShape(kind) && !IsZone(kind)) return to;
        double side = Math.Max(Math.Abs(dx), Math.Abs(dy));
        return new Point(from.X + (dx < 0 ? -side : side), from.Y + (dy < 0 ? -side : side));
    }

    // ------------------------------------------------------------------ testo
    private Mark? _typingStart; // il testo com'era, se si sta correggendo uno gia' scritto

    private void Retype(Mark mark) { _selected = null; _typing = mark; _typingStart = mark.Copy(); Focus(); }

    private void FinishTyping()
    {
        if (_typing is not { } mark) return;
        var start = _typingStart;
        _typing = null; _typingStart = null;
        bool empty = mark.Text.Trim().Length == 0;
        if (start == null)
        {
            if (empty) { _marks.Remove(mark); _actions.RemoveAll(a => ReferenceEquals(a.Mark, mark)); }
            return;
        }
        if (empty) { int index = _marks.IndexOf(mark); mark.Assign(start); _marks.Remove(mark); Did(mark, erase: true, index); return; }
        var after = mark.Copy();
        Remember(new Edit(() => mark.Assign(start), () => mark.Assign(after)));
    }

    private void CancelTyping()
    {
        if (_typing is not { } mark) return;
        if (_typingStart is { } start) mark.Assign(start);
        else { _marks.Remove(mark); _actions.RemoveAll(a => ReferenceEquals(a.Mark, mark)); }
        _typing = null; _typingStart = null;
    }

    // ------------------------------------------------------------------ gomma
    private void EraseAt(Point screen)
    {
        if (MarkAt(screen) is not { } hit) return;
        int index = _marks.IndexOf(hit);
        _marks.Remove(hit); Did(hit, erase: true, index);
        Changed();
    }

    /// <summary>Il segno sotto il punto, il piu' in alto.</summary>
    private Mark? MarkAt(Point screen)
    {
        if (_image == null) return null;
        var at = ToImage(screen, clamp: false);
        double tol = 9 / Math.Max(1e-6, ImageRect().Width / _image.Width);
        static double SegDist(Point p, Point a, Point b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y, l = dx * dx + dy * dy;
            double t = l == 0 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / l, 0, 1);
            double x = a.X + t * dx - p.X, y = a.Y + t * dy - p.Y;
            return Math.Sqrt(x * x + y * y);
        }
        for (int i = _marks.Count - 1; i >= 0; i--)
        {
            var m = _marks[i];
            if (m.Points.Count == 0) continue;
            double w = m.Width / 2 + tol;
            bool hit = m.Kind switch
            {
                Tool.Pen or Tool.Marker => Enumerable.Range(1, Math.Max(1, m.Points.Count - 1)).Any(k => SegDist(at, m.Points[Math.Min(k - 1, m.Points.Count - 1)], m.Points[Math.Min(k, m.Points.Count - 1)]) <= w),
                Tool.Line or Tool.Arrow => SegDist(at, m.Points[0], m.Points[^1]) <= w,
                _ => MarkBounds(m).Inflate(tol).Contains(at),
            };
            if (hit) return m;
        }
        return null;
    }

    // ------------------------------------------------------------------ zone: sfoca e pixela
    private bool Live(Mark m) => ReferenceEquals(m, _drawing) || ReferenceEquals(m, _grabbed);
    private string PixelateKey() => string.Join(";", _marks.Where(m => IsZone(m.Kind) && !Live(m) && m.Points.Count >= 2)
        .Select(m => string.Create(CultureInfo.InvariantCulture, $"{(int)m.Kind},{m.Width:0.0},{m.Points[0].X:0},{m.Points[0].Y:0},{m.Points[^1].X:0},{m.Points[^1].Y:0}")));

    private void Pixelate(SKBitmap target, double scale)
    {
        foreach (var m in _marks)
        {
            if (!IsZone(m.Kind) || Live(m) || m.Points.Count < 2) continue;
            var a = m.Points[0]; var b = m.Points[^1];
            var r = SKRectI.Round(new SKRect((float)(Math.Min(a.X, b.X) * scale), (float)(Math.Min(a.Y, b.Y) * scale), (float)(Math.Max(a.X, b.X) * scale), (float)(Math.Max(a.Y, b.Y) * scale)));
            if (!r.IntersectsWith(new SKRectI(0, 0, target.Width, target.Height))) continue;
            r.Intersect(new SKRectI(0, 0, target.Width, target.Height));
            if (r.Width < 2 || r.Height < 2) continue;
            double grain = Math.Max(2, m.Width * scale);
            if (m.Kind == Tool.Blur)
            {
                // Si sfoca anche un bordo attorno alla zona, che poi si scarta: niente margini scuri.
                float sigma = (float)(grain * .6);
                int pad = (int)Math.Ceiling(sigma * 3);
                var wide = new SKRectI(Math.Max(0, r.Left - pad), Math.Max(0, r.Top - pad), Math.Min(target.Width, r.Right + pad), Math.Min(target.Height, r.Bottom + pad));
                using var part = new SKBitmap(wide.Width, wide.Height);
                using (var pc = new SKCanvas(part)) pc.DrawBitmap(target, wide, new SKRect(0, 0, wide.Width, wide.Height));
                using var filter = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp, null, null);
                using var soft = new SKPaint { ImageFilter = filter };
                using var tc = new SKCanvas(target);
                tc.ClipRect(r);
                tc.DrawBitmap(part, wide.Left, wide.Top, soft);
                continue;
            }
            int sw = Math.Max(1, (int)Math.Round(r.Width / grain)), sh = Math.Max(1, (int)Math.Round(r.Height / grain));
            using var small = new SKBitmap(sw, sh);
            using (var sc = new SKCanvas(small))
            using (var sp = new SKPaint { FilterQuality = SKFilterQuality.Medium })
                sc.DrawBitmap(target, r, new SKRect(0, 0, sw, sh), sp);
            using var c = new SKCanvas(target);
            using var p = new SKPaint { FilterQuality = SKFilterQuality.None };
            c.DrawBitmap(small, new SKRect(0, 0, sw, sh), new SKRect(r.Left, r.Top, r.Right, r.Bottom), p);
        }
    }

    // ------------------------------------------------------------------ disegno (schermo e file)
    private static SKTypeface? _face;
    private static SKTypeface Face
    {
        get
        {
            if (_face != null) return _face;
            try { using var s = AssetLoader.Open(new Uri(AppAssets.Root + "Assets/Fonts/Inter-SemiBold.ttf")); _face = SKTypeface.FromStream(s); } catch { }
            return _face ??= SKTypeface.Default;
        }
    }

    private static float Wide(SKFont font, string text) => text.Length == 0 ? 0 : font.MeasureText(Face.GetGlyphs(text));
    private static bool IsLight(Color c) => c.R * .299 + c.G * .587 + c.B * .114 > 140;

    private static void Paint(SKCanvas c, IEnumerable<Mark> marks, float hair)
    {
        foreach (var m in marks)
        {
            if (m.Points.Count == 0 || IsZone(m.Kind)) continue;
            // Ogni segno su un livello suo: con l'opacita' le parti sovrapposte (asta e punta) non si scuriscono.
            bool layer = m.Opacity < .995;
            if (layer) { using var alpha = new SKPaint { Color = SKColors.White.WithAlpha((byte)Math.Round(m.Opacity * 255)) }; c.SaveLayer(alpha); }
            PaintOne(c, m, hair);
            if (layer) c.Restore();
        }
    }

    private static void PaintOne(SKCanvas c, Mark m, float hair)
    {
        var color = new SKColor(m.Color.R, m.Color.G, m.Color.B);
        var contrast = IsLight(m.Color) ? new SKColor(18, 20, 24) : SKColors.White;
        var a = new SKPoint((float)m.Points[0].X, (float)m.Points[0].Y);
        var b = new SKPoint((float)m.Points[^1].X, (float)m.Points[^1].Y);
        using var fill = new SKPaint { Color = color, IsAntialias = true, Style = SKPaintStyle.Fill };
        if (m.Kind == Tool.Text)
        {
            if (m.Text.Length == 0) return;
            float size = (float)Math.Max(4, m.Size), baseline = a.Y + size * .36f;
            using var font = new SKFont(Face, size) { Subpixel = true };
            float width = Wide(font, m.Text);
            if (m.Filled)
            {
                var plate = new SKRect(a.X - size * .35f, a.Y - size * .75f, a.X + width + size * .35f, a.Y + size * .75f);
                c.DrawRoundRect(plate, size * .28f, size * .28f, fill);
                using var on = new SKPaint { Color = contrast, IsAntialias = true };
                c.DrawText(m.Text, a.X, baseline, font, on);
                return;
            }
            using var shade = new SKPaint { Color = (IsLight(m.Color) ? SKColors.Black : SKColors.White).WithAlpha(110), IsAntialias = true, MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, size / 16f) };
            c.DrawText(m.Text, a.X, baseline + size / 26f, font, shade);
            c.DrawText(m.Text, a.X, baseline, font, fill);
            return;
        }
        if (m.Kind == Tool.Number)
        {
            float r = (float)m.Size;
            using var font = new SKFont(Face, r * (m.Text.Length > 1 ? 1f : 1.2f)) { Subpixel = true };
            using var ink = new SKPaint { Color = m.Filled ? contrast : color, IsAntialias = true };
            if (m.Filled) c.DrawCircle(a, r, fill);
            else { using var ring = new SKPaint { Color = color, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = r * .16f }; c.DrawCircle(a, r * .92f, ring); }
            c.DrawText(m.Text, a.X - Wide(font, m.Text) / 2, a.Y + font.Size * .36f, font, ink);
            return;
        }
        if (m.Points.Count < 2) return;
        float w = (float)Math.Max(hair, m.Width);
        bool marker = m.Kind == Tool.Marker;
        bool dot = m.Points.All(p => p == m.Points[0]);
        using var pen = new SKPaint
        {
            Color = color, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = w,
            StrokeCap = marker && !dot ? SKStrokeCap.Butt : SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round,
        };
        if (m.Dashed && !dot) pen.PathEffect = SKPathEffect.CreateDash(marker ? new[] { w * 1.6f, w * .9f } : new[] { w * 2.2f, w * 2.6f }, 0);
        var box = new SKRect(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
        switch (m.Kind)
        {
            case Tool.Pen: case Tool.Marker:
            {
                // Curva morbida per i punti medi: il tratto a mano non e' piu' una spezzata.
                using var path = new SKPath();
                path.MoveTo(a);
                for (int i = 1; i < m.Points.Count - 1; i++)
                {
                    var p = m.Points[i]; var n = m.Points[i + 1];
                    path.QuadTo((float)p.X, (float)p.Y, (float)(p.X + n.X) / 2, (float)(p.Y + n.Y) / 2);
                }
                path.LineTo(b);
                c.DrawPath(path, pen);
                break;
            }
            case Tool.Line: c.DrawLine(a, b, pen); break;
            case Tool.Box: if (m.Filled) c.DrawRect(box, fill); else c.DrawRect(box, pen); break;
            case Tool.Ellipse: if (m.Filled) c.DrawOval(box, fill); else c.DrawOval(box, pen); break;
            case Tool.Arrow:
            {
                float length = SKPoint.Distance(a, b);
                if (length < hair) break;
                float head = Math.Min(length * .6f, w * 4.2f + hair * 5), ux = (b.X - a.X) / length, uy = (b.Y - a.Y) / length, half = head * .46f;
                var neck = new SKPoint(b.X - ux * head, b.Y - uy * head);
                if (length > head) c.DrawLine(a, new SKPoint(neck.X + ux * head * .2f, neck.Y + uy * head * .2f), pen);
                using var tip = new SKPath();
                tip.MoveTo(b); tip.LineTo(neck.X - uy * half, neck.Y + ux * half); tip.LineTo(neck.X + ux * head * .18f, neck.Y + uy * head * .18f); tip.LineTo(neck.X + uy * half, neck.Y - ux * half); tip.Close();
                using var round = new SKPaint { Color = color, IsAntialias = true, Style = SKPaintStyle.StrokeAndFill, StrokeWidth = w * .35f, StrokeJoin = SKStrokeJoin.Round };
                c.DrawPath(tip, round);
                break;
            }
        }
    }

    /// <summary>I segni a schermo, con lo stesso disegno del file (fotografati: il disegno avviene su un altro thread).</summary>
    private sealed class MarksOp : ICustomDrawOperation
    {
        private readonly List<Mark> _marks;
        private readonly Rect _full;
        private readonly float _k;
        public MarksOp(List<Mark> marks, Rect full, double k, Rect clip) { _marks = marks; _full = full; _k = (float)k; Bounds = clip; }
        public Rect Bounds { get; }
        public bool HitTest(Point p) => false;
        public bool Equals(ICustomDrawOperation? other) => false;
        public void Dispose() { }
        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature) return;
            using var lease = feature.Lease();
            var c = lease.SkCanvas;
            int saved = c.Save();
            c.Translate((float)_full.X, (float)_full.Y);
            c.Scale(_k);
            if (lease.CurrentOpacity < .995) { using var alpha = new SKPaint { Color = SKColors.White.WithAlpha((byte)(lease.CurrentOpacity * 255)) }; c.SaveLayer(alpha); }
            Paint(c, _marks, 1 / _k);
            c.RestoreToCount(saved);
        }
    }

    private void RenderMarks(DrawingContext ctx, Rect full, Rect clip)
    {
        if (_marks.Count == 0) return;
        double k = full.Width / _image!.Width;
        var shot = _marks.Where(m => !IsZone(m.Kind)).Select(m => m.Copy()).ToList();
        if (shot.Count > 0) ctx.Custom(new MarksOp(shot, full, k, clip));
    }

    /// <summary>Riquadro e maniglie del segno scelto, zona che si sta tracciando, cursore del testo.</summary>
    private void RenderSelection(DrawingContext ctx, Rect full)
    {
        double k = full.Width / _image!.Width;
        Rect Map(Rect r) => new(full.X + r.X * k, full.Y + r.Y * k, r.Width * k, r.Height * k);
        void Frame(Rect r)
        {
            ctx.DrawRectangle(null, new Pen(B(Color.FromArgb(120, 0, 0, 0)), 3), r, 3, 3);
            ctx.DrawRectangle(null, new Pen(B(Color.FromArgb(235, 255, 255, 255)), 1.2, new DashStyle(new double[] { 4, 3 }, 0)), r, 3, 3);
        }
        foreach (var m in _marks) if (IsZone(m.Kind) && Live(m) && m.Points.Count >= 2) Frame(Map(MarkBounds(m)));
        if (_typing is { } typing)
        {
            using var font = new SKFont(Face, (float)typing.Size);
            double x = full.X + (typing.Points[0].X + Wide(font, typing.Text)) * k + 2, y = full.Y + typing.Points[0].Y * k, h = typing.Size * k * .6;
            Frame(Map(MarkBounds(typing)).Inflate(6));
            ctx.DrawLine(new Pen(Brushes.White, 2), new Point(x, y - h), new Point(x, y + h));
        }
        if (_selected is not { } s || _tool != Tool.Select) return;
        if (s.Kind is not (Tool.Line or Tool.Arrow) && !(IsZone(s.Kind) && Live(s))) Frame(Map(MarkBounds(s)));
        foreach (var p in Handles(s))
            ctx.DrawEllipse(Brushes.White, new Pen(B(Color.FromArgb(150, 0, 0, 0)), 1.2), new Point(full.X + p.X * k, full.Y + p.Y * k), 5.5, 5.5);
    }

    /// <summary>Prove: un segno in frazioni della foto ("Arrow:.1,.2,.5,.6[,testo]").</summary>
    internal void QaMark(string spec)
    {
        if (_image == null) return;
        var parts = spec.Split(':', 2); var v = parts[1].Split(',');
        double N(int i) => double.Parse(v[i], CultureInfo.InvariantCulture);
        var kind = Enum.Parse<Tool>(parts[0], true);
        var m = NewMark(kind, new Point(N(0) * _image.Width, N(1) * _image.Height));
        if (v.Length > 3) m.Points.Add(new Point(N(2) * _image.Width, N(3) * _image.Height));
        if (IsFreehand(kind))
        {
            var (a, b) = (m.Points[0], m.Points[1]); m.Points.Clear();
            for (int i = 0; i <= 24; i++) m.Points.Add(new Point(a.X + (b.X - a.X) * i / 24, a.Y + (b.Y - a.Y) * i / 24 + Math.Sin(i * .8) * _image.Height * .03));
        }
        if (IsStamp(kind)) m.Text = v[^1];
        _marks.Add(m); Did(m); _selected = _tool == Tool.Select ? m : null;
        Changed();
    }
}
