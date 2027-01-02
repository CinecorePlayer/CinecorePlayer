using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace CinecoreMac;

/// <summary>
/// Carosello del visore: una riga sola sempre piena e centrata, con la foto corrente al centro quando ce n'e' per
/// entrambi i lati. Ai capi le frecce passano alla foto precedente e alla successiva; la rotella scorre le miniature.
/// </summary>
internal sealed class PhotoStrip : Control
{
    private const double Tall = 64, Gap = 8, ArrowSpace = 46, FadeEdge = 40;
    public event Action<int>? Picked;
    /// <summary>La miniatura se e' pronta; se no parte la lettura e si ridisegna quando arriva.</summary>
    public Func<LibraryItem, Bitmap?>? Picture;

    private IReadOnlyList<LibraryItem> _items = Array.Empty<LibraryItem>();
    private int _index;
    private double _offset, _target;
    private Point _mouse = new(-1, -1);
    private bool _moving;
    private TimeSpan _lastMove;

    public PhotoStrip() { Height = Tall + 8; ClipToBounds = true; }

    /// <summary>Miniature larghe quanto serve a riempire tutta la riga; quando non ci stanno piu' la riga scorre.</summary>
    private double Thumb => Math.Clamp((Bounds.Width - 32 + Gap) / Math.Max(1, _items.Count) - Gap, 84, 136);
    private double Cell => Thumb + Gap;
    private double Content => Math.Max(0, _items.Count * Cell - Gap);
    private bool Scrolls => Content > Bounds.Width;
    private Rect Row => Scrolls ? new Rect(ArrowSpace, 0, Math.Max(1, Bounds.Width - ArrowSpace * 2), Bounds.Height) : new Rect(Bounds.Size);
    private double Max => Math.Max(0, Content - Row.Width);
    private Rect Left => new(0, 0, ArrowSpace - 6, Bounds.Height);
    private Rect Right => new(Bounds.Width - ArrowSpace + 6, 0, ArrowSpace - 6, Bounds.Height);

    public (int First, int Last) Visible
    {
        get
        {
            int first = (int)Math.Floor((Math.Min(_offset, _target) - Cell) / Cell), last = (int)Math.Ceiling((Math.Max(_offset, _target) + Row.Width + Cell) / Cell);
            return (Math.Clamp(first, 0, Math.Max(0, _items.Count - 1)), Math.Clamp(last, 0, Math.Max(0, _items.Count - 1)));
        }
    }

    public void Show(IReadOnlyList<LibraryItem> items, int index, bool jump)
    {
        _items = items; _index = index;
        Aim(index * Cell + Thumb / 2 - Row.Width / 2, jump);
    }

    private void Aim(double target, bool jump = false)
    {
        _target = Math.Clamp(target, 0, Max);
        if (jump || Bounds.Width < 2) _offset = _target;
        else Move();
        InvalidateVisual();
    }

    private void Move()
    {
        if (_moving || TopLevel.GetTopLevel(this) is not { } top) return;
        _moving = true;
        top.RequestAnimationFrame(at =>
        {
            _moving = false;
            double ms = Math.Clamp((at - _lastMove).TotalMilliseconds, 1, 34); _lastMove = at;
            _offset += (_target - _offset) * (1 - Math.Pow(1 - .22, ms / 16.67));
            if (Math.Abs(_target - _offset) < .5) _offset = _target; else Move();
            InvalidateVisual();
        });
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e) { base.OnSizeChanged(e); Aim(_index * Cell + Thumb / 2 - Row.Width / 2, true); }

    private double X(int i) => Scrolls ? Row.X + i * Cell - _offset : (Bounds.Width - Content) / 2 + i * Cell;

    private int At(Point p)
    {
        if (!Row.Contains(p)) return -1;
        int i = (int)Math.Floor((p.X - X(0)) / Cell);
        return i >= 0 && i < _items.Count && p.X - X(i) <= Thumb ? i : -1;
    }

    public override void Render(DrawingContext ctx)
    {
        ctx.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (_items.Count == 0) return;
        var row = Row;
        using (ctx.PushClip(row))
        using (ctx.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
        {
            var (first, last) = Visible;
            int over = At(_mouse);
            for (int i = first; i <= last; i++)
            {
                var r = new Rect(X(i), (Bounds.Height - Tall) / 2, Thumb, Tall);
                double edge = 1;
                if (Scrolls && _offset > 1) edge = Math.Min(edge, Math.Clamp((r.Right - row.X) / (FadeEdge + Thumb), 0, 1));
                if (Scrolls && _offset < Max - 1) edge = Math.Min(edge, Math.Clamp((row.Right - r.X) / (FadeEdge + Thumb), 0, 1));
                bool current = i == _index;
                using (ctx.PushOpacity(edge * (current ? 1 : i == over ? .95 : .55)))
                {
                    var inner = current ? r.Deflate(4) : r;
                    using (ctx.PushClip(new RoundedRect(inner, 5)))
                    {
                        ctx.FillRectangle(PhotoUi.Tint, inner);
                        if (Picture?.Invoke(_items[i]) is { } bmp && bmp.Size is { Width: > 0, Height: > 0 } size)
                        {
                            double k = Math.Max(inner.Width / size.Width, inner.Height / size.Height), w = inner.Width / k, h = inner.Height / k;
                            ctx.DrawImage(bmp, new Rect((size.Width - w) / 2, (size.Height - h) / 2, w, h), inner);
                        }
                    }
                    if (current) ctx.DrawRectangle(null, new Pen(PhotoUi.Ink, 2), r.Deflate(1), 7, 7);
                }
            }
        }
        if (!Scrolls) return;
        void Chevron(Rect r, int direction, bool enabled)
        {
            bool hot = enabled && r.Contains(_mouse);
            double s = hot ? 7.5 : 6.5, x = r.Center.X + direction * s / 2, y = r.Center.Y;
            var pen = new Pen(new SolidColorBrush(UiTheme.WithAlpha(UiTheme.Text, (byte)(!enabled ? 50 : hot ? 255 : 170))), 2.2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            var geo = new StreamGeometry();
            using (var g = geo.Open()) { g.BeginFigure(new Point(x - direction * s, y - s), false); g.LineTo(new Point(x, y)); g.LineTo(new Point(x - direction * s, y + s)); g.EndFigure(false); }
            ctx.DrawGeometry(null, pen, geo);
        }
        Chevron(Left, -1, _index > 0);
        Chevron(Right, 1, _index < _items.Count - 1);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        _mouse = e.GetPosition(this);
        Cursor = At(_mouse) >= 0 || Scrolls && (Left.Contains(_mouse) || Right.Contains(_mouse)) ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); _mouse = new(-1, -1); InvalidateVisual(); }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var p = e.GetPosition(this);
        if (Scrolls && Left.Contains(p)) { e.Handled = true; if (_index > 0) Picked?.Invoke(_index - 1); }
        else if (Scrolls && Right.Contains(p)) { e.Handled = true; if (_index < _items.Count - 1) Picked?.Invoke(_index + 1); }
        else if (At(p) is >= 0 and var i) { e.Handled = true; Picked?.Invoke(i); }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        e.Handled = true;
        double d = Math.Abs(e.Delta.Y) > Math.Abs(e.Delta.X) ? e.Delta.Y : e.Delta.X;
        Aim(_target - d * Cell * 2);
    }

    internal void QaPage(int direction) { int i = _index + direction; if (i >= 0 && i < _items.Count) Picked?.Invoke(i); }
}
