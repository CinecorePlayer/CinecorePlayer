using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace CinecoreMac;

/// <summary>Cursore a valore assoluto. Confronta il valore con il punto neutro indicato dalla tacca.</summary>
internal sealed class PhotoSlider : Control
{
    private double _value;
    private bool _dragging;
    public double Minimum { get; init; } = -100;
    public double ResetValue { get; init; }
    public IBrush? Track { get; init; }
    public event Action<double>? ValueChanged;
    public event Action? BeginEdit;
    public event Action? EndEdit;

    public PhotoSlider()
    {
        Height = 22;
        Cursor = new Cursor(StandardCursorType.Hand);
        Focusable = true;
    }

    public double Value
    {
        get => _value;
        set
        {
            value = Math.Clamp(Math.Round(value), Minimum, 100);
            if (value == _value) return;
            _value = value;
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext ctx)
    {
        double w = Bounds.Width - 16, y = Bounds.Height / 2;
        if (w < 4) return;
        double X(double v) => 8 + w * (v - Minimum) / (100 - Minimum);
        double x = X(Value), zero = X(0);
        ctx.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        ctx.FillRectangle(Track ?? new SolidColorBrush(UiTheme.WithAlpha(UiTheme.Muted, 90)), new Rect(8, y - 2, w, 4), 2);
        if (Track == null && Value != 0)
            ctx.FillRectangle(PhotoUi.AccentBrush, new Rect(Math.Min(zero, x), y - 2, Math.Abs(zero - x), 4), 2);
        if (Minimum < 0) ctx.DrawLine(new Pen(PhotoUi.Soft), new Point(zero, y - 4), new Point(zero, y + 4));
        double r = _dragging || IsPointerOver || IsFocused ? 6.5 : 5;
        ctx.DrawEllipse(Brushes.White, new Pen(IsFocused ? PhotoUi.AccentBrush : PhotoUi.Canvas, 1.5), new Point(x, y), r, r);
    }

    private void SetValue(double v)
    {
        var before = Value;
        Value = v;
        if (before != Value) ValueChanged?.Invoke(Value);
    }

    private double FromPointer(PointerEventArgs e) =>
        Minimum + (e.GetPosition(this).X - 8) * (100 - Minimum) / Math.Max(1, Bounds.Width - 16);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        Focus(); BeginEdit?.Invoke();
        if (e.ClickCount == 2) { SetValue(ResetValue); EndEdit?.Invoke(); }
        else { _dragging = true; e.Pointer.Capture(this); SetValue(FromPointer(e)); }
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (_dragging) { SetValue(FromPointer(e)); e.Handled = true; }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false; EndEdit?.Invoke(); e.Pointer.Capture(null); InvalidateVisual(); e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_dragging) EndEdit?.Invoke();
        _dragging = false; InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        double step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 10 : 1;
        switch (e.Key)
        {
            case Key.Left: SetValue(Value - step); break;
            case Key.Right: SetValue(Value + step); break;
            case Key.Home: SetValue(Minimum); break;
            case Key.End: SetValue(100); break;
            case Key.Enter: SetValue(ResetValue); break;
            default: base.OnKeyDown(e); return;
        }
        e.Handled = true;
    }

    protected override void OnPointerEntered(PointerEventArgs e) { base.OnPointerEntered(e); InvalidateVisual(); }
    protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); InvalidateVisual(); }
}
