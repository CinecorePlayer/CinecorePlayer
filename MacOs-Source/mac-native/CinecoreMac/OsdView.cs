using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace CinecoreMac;

/// <summary>
/// Risposte a schermo, senza riquadri: solo bianco su un'ombra morbida, come la rotellina dell'attesa.
///  - Show: una riga di testo in alto (messaggi del player);
///  - Key: un simbolo grande al centro con il valore sotto, per i tasti del telecomando (pausa, salti, volume…). Premendo
///    piu' volte cambia solo il valore, senza ripartire da capo.
/// </summary>
internal sealed class OsdView : Control
{
    private static readonly FontFamily Inter = new("avares://CinecoreMac/Assets/Fonts#Inter");
    private static readonly Typeface Semibold = new(Inter, FontStyle.Normal, FontWeight.SemiBold);
    private const double EnterMs = 200, ExitMs = 260;

    /// <summary>Un messaggio con i suoi tempi: quello in alto e quello al centro vivono separati.</summary>
    private sealed class Card
    {
        public string Text = "";
        public string? Icon;
        public double Level = -1; // 0..1: barra sottile sotto il simbolo (volume)
        public int Nudge;         // -1/+1: il simbolo arriva dal lato del salto
        public double ShowMs, ExitAt = -1, PulseAt = -1000;
        public readonly Stopwatch Clock = new();
        public bool Active;

        public double Now => Clock.Elapsed.TotalMilliseconds;
        public double Alpha
        {
            get
            {
                double enter = Math.Clamp(Now / EnterMs, 0, 1), exit = ExitAt < 0 ? 0 : Math.Clamp((Now - ExitAt) / ExitMs, 0, 1);
                return enter * (2 - enter) * (1 - exit * exit);
            }
        }
        public bool Moving => Now < EnterMs + 20 || ExitAt >= 0 || Now - PulseAt < 220;
        public void Step()
        {
            if (!Active) return;
            if (ExitAt < 0 && Now >= EnterMs + ShowMs) ExitAt = Now;
            if (ExitAt >= 0 && Now - ExitAt >= ExitMs) { Active = false; Clock.Reset(); }
        }
    }

    private readonly Card _message = new(), _key = new();
    private readonly FrameTimer _frames;

    public OsdView()
    {
        IsHitTestVisible = false;
        IsVisible = false;
        _frames = new FrameTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) => Step());
        _frames.Stop(); // parte con Show
    }

    /// <summary>Quanti avvisi da leggere (almeno 2 s) sono passati: chi ha chiesto un simbolo sa se lasciarli in vista.</summary>
    public int LongMessages { get; private set; }

    public void Show(string text, int ms = 2500, string? icon = null)
    {
        if (ms >= 2000) LongMessages++;
        // Lo stesso posto non si ripete due volte: il messaggio prende il posto del simbolo al centro.
        if (_key.Active && _key.ExitAt < 0) _key.ExitAt = _key.Now;
        Start(_message, ms);
        _message.Text = text; _message.Icon = icon;
    }

    /// <summary>Tasto del telecomando: simbolo (nome delle icone del menu), valore, eventuale livello 0..1.</summary>
    public void Key(string icon, string text = "", double level = -1, int nudge = 0, int ms = 800)
    {
        if (_message.Active && _message.ExitAt < 0) _message.ExitAt = _message.Now;
        Start(_key, ms);
        _key.Icon = icon; _key.Text = text; _key.Level = level; _key.Nudge = nudge;
    }

    private void Start(Card card, int ms)
    {
        if (card.Active && card.ExitAt < 0 && card.Now > EnterMs)
        {
            // Gia' in vista: resta dov'e', un piccolo colpo dice che il tasto e' arrivato.
            card.PulseAt = card.Now; card.ShowMs = card.Now - EnterMs + ms;
        }
        else if (!card.Active || card.ExitAt >= 0) { card.Clock.Restart(); card.ExitAt = -1; card.PulseAt = -1000; card.ShowMs = ms; }
        else card.ShowMs = ms;
        card.Active = true;
        IsVisible = true;
        _frames.Start();
        InvalidateVisual();
    }

    public void Hide() { IsVisible = false; _frames.Stop(); }

    private void Step()
    {
        bool moving = _message.Active && _message.Moving || _key.Active && _key.Moving;
        _message.Step(); _key.Step();
        if (!_message.Active && !_key.Active) { IsVisible = false; _frames.Stop(); return; }
        if (moving || _message.Active && _message.Moving || _key.Active && _key.Moving) InvalidateVisual();
    }

    /// <summary>L'ombra sotto le scritte: una macchia scura che si perde nel film, senza bordi.</summary>
    internal static void DrawShade(DrawingContext ctx, Size size, Point centre, double radius, double alpha, double stretch = 1)
    {
        if (alpha <= .003) return;
        byte A(double k) => (byte)Math.Clamp(255 * alpha * k, 0, 255);
        var brush = new RadialGradientBrush
        {
            GradientStops =
            {
                new GradientStop(Color.FromArgb(A(.62), 0, 0, 0), 0), new GradientStop(Color.FromArgb(A(.52), 0, 0, 0), .28),
                new GradientStop(Color.FromArgb(A(.27), 0, 0, 0), .56), new GradientStop(Color.FromArgb(A(.08), 0, 0, 0), .8),
                new GradientStop(Color.FromArgb(0, 0, 0, 0), 1),
            },
        };
        using (ctx.PushClip(new Rect(size)))
            ctx.FillRectangle(brush, new Rect(centre.X - radius * stretch, centre.Y - radius, radius * 2 * stretch, radius * 2));
    }

    public override void Render(DrawingContext ctx)
    {
        double w = Bounds.Width, h = Bounds.Height;
        if (w < 10 || h < 10) return;
        // Come Windows: misure in pixel scalate su 1080 righe, qui riportate in punti.
        double scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        double k = Math.Clamp(h * scaling / 1080, .85, 3.2) / scaling;
        if (_message.Active) DrawMessage(ctx, w, h, k);
        if (_key.Active) DrawKey(ctx, w, h, k);
    }

    private void DrawMessage(DrawingContext ctx, double w, double h, double k)
    {
        double alpha = _message.Alpha;
        var text = UiText.Get(L10n.T(_message.Text), Semibold, 19 * k, Colors.White, Math.Max(40, w - 160 * k), 2, TextAlignment.Center);
        var icon = _message.Icon != null ? SvgIcon.Get(_message.Icon) : null;
        double iconSize = icon != null ? Math.Round(24 * k) : 0, gap = icon != null ? 14 * k : 0;
        double width = iconSize + gap + text.Width, y = Math.Round(h * .1 - (1 - alpha) * 10 * k);
        double radius = Math.Max(92 * k, text.Height * 2.6);
        DrawShade(ctx, new Size(w, h), new Point(w / 2, y), radius, alpha * 1.25, Math.Max(1.6, (width / 2 + 130 * k) / radius));
        using var fade = ctx.PushOpacity(alpha);
        double x = Math.Round((w - width) / 2);
        icon?.Draw(ctx, new Rect(x, y - iconSize / 2, iconSize, iconSize), Colors.White);
        // Il testo e' centrato nella sua larghezza massima: si riporta sul suo inizio vero.
        ctx.DrawText(UiText.Get(L10n.T(_message.Text), Semibold, 19 * k, Colors.White, Math.Ceiling(text.Width) + 2, 2, TextAlignment.Center), new Point(x + iconSize + gap, y - text.Height / 2));
    }

    /// <summary>I comandi hanno gli stessi disegni della barra del player, il resto quelli del menu.</summary>
    private static SvgIcon? KeyIcon(string key) =>
        key is "play" or "pause" or "previous" or "next" or "skip-back" or "skip-forward" or "mute" or "volume" or "volume-low" or "maximize"
            ? SvgIcon.Get(key) : ContextMenuView.NamedIcon(key);

    private void DrawKey(DrawingContext ctx, double w, double h, double k)
    {
        double alpha = _key.Alpha, enter = Math.Clamp(_key.Now / EnterMs, 0, 1), ease = 1 - Math.Pow(1 - enter, 3);
        double pulse = Math.Clamp((_key.Now - _key.PulseAt) / 220, 0, 1);
        double scale = (.88 + .12 * ease) * (1 + .07 * Math.Sin(Math.PI * pulse));
        var centre = new Point(Math.Round(w / 2), Math.Round(h / 2));
        DrawShade(ctx, new Size(w, h), centre, Math.Min(w, h) * .36, alpha);
        using var fade = ctx.PushOpacity(alpha);
        bool below = _key.Text.Length > 0 || _key.Level >= 0;
        double size = 72 * k, iconY = centre.Y - (below ? 26 * k : 0);
        double slide = _key.Nudge * ((ease - 1) * 26 + Math.Sin(Math.PI * pulse) * 7) * k;
        using (ctx.PushTransform(Matrix.CreateTranslation(-centre.X, -iconY) * Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(centre.X + slide, iconY)))
            KeyIcon(_key.Icon ?? "")?.Draw(ctx, new Rect(centre.X - size / 2, iconY - size / 2, size, size), Colors.White);
        double y = iconY + size / 2 + 16 * k;
        if (_key.Level >= 0)
        {
            double bar = 190 * k, thick = Math.Max(3, 4 * k);
            var track = new Rect(centre.X - bar / 2, y, bar, thick);
            ctx.DrawRectangle(new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)), null, track, thick / 2, thick / 2);
            double fill = bar * Math.Clamp(_key.Level, 0, 1);
            if (fill >= thick) ctx.DrawRectangle(Brushes.White, null, track.WithWidth(fill), thick / 2, thick / 2);
            y += thick + 14 * k;
        }
        if (_key.Text.Length > 0)
        {
            var text = UiText.Get(L10n.T(_key.Text), Semibold, 24 * k, Colors.White, Math.Min(w - 80 * k, 760 * k), 1, TextAlignment.Center);
            ctx.DrawText(text, new Point(centre.X - Math.Min(w - 80 * k, 760 * k) / 2, y));
        }
    }
}
