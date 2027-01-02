using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Media;

namespace CinecoreMac;

public sealed partial class HudView
{
    private bool _infoOpen;
    private DateTime _infoOpenStart, _infoCloseStart = DateTime.MinValue;
    private Rect _infoCloseRect;
    private bool _infoCloseHover;
    private Rect _infoBounds;
    private double _infoScroll, _infoScrollMax;
    private const double InfoOpenMs = 460, InfoCloseMs = 300;

    /// <summary>Dati del pannello: titolo, riga di riepilogo e sezioni.</summary>
    public Func<(string Title, string Summary, IReadOnlyList<(string Title, IReadOnlyList<(string Label, string Value)> Cells)> Sections)?>? InfoProvider { get; set; }

    /// <summary>Chiusura chiesta dal pannello stesso (freccia).</summary>
    public event Action? InfoCloseRequested;

    private (string Title, string Summary, IReadOnlyList<(string Title, IReadOnlyList<(string Label, string Value)> Cells)> Sections)? _infoData;

    public bool InfoOpen => _infoOpen;
    private bool Closing => _infoCloseStart != DateTime.MinValue;
    private bool InfoVisible => _infoOpen || Closing;

    private Rect InfoSheetBounds => _infoBounds;

    private void ResetInfo()
    {
        _infoOpen = false; _infoCloseStart = DateTime.MinValue;
        _infoBounds = _infoCloseRect = default; _infoCloseHover = false; _infoScroll = _infoScrollMax = 0;
    }

    public void OpenInfo()
    {
        _infoData = null;
        ResetCast();
        DismissPreview();
        if (_infoOpen && !Closing) { InvalidateVisual(); return; }
        _infoBounds = default;
        _infoScroll = 0;
        _infoOpen = true;
        _infoCloseStart = DateTime.MinValue;
        _infoOpenStart = DateTime.UtcNow;
        Poke();
        InvalidateVisual();
    }

    public void CloseInfo()
    {
        if (!_infoOpen) return;
        _infoOpen = false;
        _infoCloseStart = DateTime.UtcNow;
        _infoCloseRect = default;
        _infoCloseHover = false;
        Poke();
        InvalidateVisual();
    }

    /// <summary>I dati sono cambiati: si ridisegna il pannello.</summary>
    public void InfoChanged()
    {
        _infoData = null;
        if (InfoVisible) InvalidateVisual();
    }

    /// <summary>Animazione in corso (da ridisegnare)?</summary>
    private bool InfoTick()
    {
        var now = DateTime.UtcNow;
        if (Closing)
        {
            if ((now - _infoCloseStart).TotalMilliseconds >= InfoCloseMs) _infoCloseStart = DateTime.MinValue;
            return true;
        }
        return _infoOpen && (now - _infoOpenStart).TotalMilliseconds < InfoOpenMs + 60;
    }

    /// <summary>0 = nascosto, 1 = aperto.</summary>
    private double InfoProgress()
    {
        var now = DateTime.UtcNow;
        if (Closing)
        {
            double t = Math.Clamp((now - _infoCloseStart).TotalMilliseconds / InfoCloseMs, 0, 1);
            return 1 - t * t * (3 - 2 * t);
        }
        double o = Math.Clamp((now - _infoOpenStart).TotalMilliseconds / InfoOpenMs, 0, 1);
        return 1 - Math.Pow(1 - o, 3); // CastEase
    }

    private void InfoMouseMove(Point p)
    {
        bool hover = _infoCloseRect.Contains(p);
        if (hover != _infoCloseHover) { _infoCloseHover = hover; InvalidateVisual(); }
    }

    // Caratteri di CastFont: punti * 96 / 72. Segoe UI Semibold -> Inter SemiBold, Segoe UI -> Inter Regular.
    private static double Pt(double points) => points * 96 / 72;

    /// <summary>Copertina, riga dei dati (anno, durata, generi) e trama del film, se si conoscono.</summary>
    public Func<(string? Poster, string Meta, string? Overview)>? InfoFilmProvider { get; set; }

    // Bitrate del video negli ultimi due minuti: una linea sottile accanto al valore attuale.
    private readonly List<double> _infoRates = new();
    public void InfoRate(double kbps)
    {
        if (kbps <= 0) return;
        _infoRates.Add(kbps);
        if (_infoRates.Count > 120) _infoRates.RemoveAt(0);
    }
    public void ClearInfoRates() => _infoRates.Clear();

    private static readonly Color InfoInk = Color.FromRgb(250, 251, 252), InfoQuiet = Color.FromArgb(190, 255, 255, 255);

    /// <summary>
    /// Scheda Info, sorella del Cast: sta in basso sulla vignettatura del video, senza fasce ne' riquadri. A sinistra la
    /// copertina; a destra titolo, dati e trama del film, poi quattro argomenti: un titolo grande e poche righe sotto.
    /// </summary>
    private void DrawInfoSheet(DrawingContext ctx, double width, double height)
    {
        var data = _infoData ??= InfoProvider?.Invoke();
        double progress = InfoProgress();
        if (progress <= .001) return;
        var film = InfoFilmProvider?.Invoke() ?? (null, "", null);
        var sections = data?.Sections;
        int count = sections?.Count ?? 0;

        double margin = Math.Clamp(width * .045, 28, 72);
        double sheetH = Math.Min(548, Math.Max(1, Math.Floor(height * .62)));
        double top = height - sheetH, bottom = height - Math.Clamp(height * .04, 18, 40);
        _infoBounds = new Rect(0, top, width, sheetH);
        double rise = Math.Round((1 - progress) * (Closing ? 40 : 26));
        using var fade = ctx.PushOpacity(progress);
        using var move = ctx.PushTransform(Matrix.CreateTranslation(0, rise));

        // Freccia di chiusura al centro, come nel Cast.
        double y = top + 28;
        _infoCloseRect = _infoOpen ? new Rect(Math.Floor((width - 72) / 2), top - 6, 72, 40) : default;
        {
            double cx = Math.Floor(width / 2), cy = top + 14;
            DrawPolyline(ctx, _infoCloseHover ? Colors.White : Color.FromArgb(225, 248, 251, 253), 2.2,
                new Point(cx - 14, cy - 7), new Point(cx, cy + 7), new Point(cx + 14, cy - 7));
        }

        double left = margin, right = width - margin;
        double posterH = bottom - y - 12, posterW = Math.Round(posterH / 1.5);
        var poster = film.Poster != null && posterH >= 190 && width >= 760 ? ImageLoader?.Invoke(film.Poster, posterW) : null;
        if (poster != null)
        {
            var frame = new Rect(left, y + 12, posterW, posterH);
            double pw = poster.Size.Width, ph = poster.Size.Height, k = Math.Max(frame.Width / pw, frame.Height / ph);
            using (ctx.PushClip(new RoundedRect(frame, 8)))
            using (ctx.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality }))
                ctx.DrawImage(poster, new Rect((pw - frame.Width / k) / 2, (ph - frame.Height / k) / 2, frame.Width / k, frame.Height / k), frame);
            left = frame.Right + Math.Clamp(width * .028, 24, 44);
        }
        double contentW = right - left;

        var title = UiText.Get(data?.Title ?? Title, SemiBold, height < 560 ? 23 : 30, InfoInk, contentW);
        ctx.DrawText(title, new Point(left, y + 8));
        y += 8 + title.Height + 6;
        // Riga dei dati: prima il film (anno, durata, generi), poi la qualita' in evidenza.
        string summary = data?.Summary ?? "Lettura delle informazioni…";
        double x = left;
        if (film.Meta.Length > 0)
        {
            var meta = UiText.Get(L10n.T(film.Meta), Regular, 15, Color.FromArgb(205, 255, 255, 255), contentW);
            ctx.DrawText(meta, new Point(x, y));
            x += meta.Width + 26;
        }
        if (right - x > 60) ctx.DrawText(UiText.Get(L10n.T(summary), SemiBold, 15, InfoInk, right - x), new Point(x, y));
        y += 30;
        if (!string.IsNullOrWhiteSpace(film.Overview) && bottom - y > 262)
        {
            var plot = UiText.Get(film.Overview!, Regular, 15, Color.FromArgb(205, 255, 255, 255), Math.Min(contentW, 860), 3, TextAlignment.Left, TextTrimming.WordEllipsis);
            ctx.DrawText(plot, new Point(left, y));
            y += plot.Height + 8;
        }
        if (count == 0) return;

        // Quattro argomenti appoggiati in basso: il titolo dice la cosa importante, le righe il resto.
        const double gap = 40, line = 23;
        int columns = Math.Clamp((int)((contentW + gap) / (225 + gap)), 1, count);
        if (count == 4 && columns == 3) columns = 2; // 2 + 2, non 3 + 1
        double columnW = (contentW - gap * (columns - 1)) / columns, body = 0;
        double headSize = columnW >= 270 ? 25 : 21, head = Math.Round(headSize * 1.5) + 4;
        for (int i = 0; i < count; i += columns)
            body += head + sections!.Skip(i).Take(columns).Max(s => s.Cells.Count) * line + (i == 0 ? 0 : 22);
        y += 14;
        double viewport = Math.Max(40, Math.Min(body, bottom - y));
        double gridTop = Math.Max(y, bottom - viewport);
        _infoScrollMax = Math.Max(0, body - viewport);
        _infoScroll = Math.Clamp(_infoScroll, 0, _infoScrollMax);
        var grid = new Rect(left, gridTop, contentW, viewport);
        using (ctx.PushClip(grid.Inflate(new Thickness(2, 0))))
        {
            double rowTop = gridTop - _infoScroll, rowBottom = rowTop;
            for (int i = 0; i < count; i++)
            {
                int column = i % columns;
                if (i > 0 && column == 0) rowTop = rowBottom + 22;
                var (name, cells) = sections![i];
                double cx = left + column * (columnW + gap), cy = rowTop;
                ctx.DrawText(UiText.Get(name, SemiBold, headSize, InfoInk, columnW), new Point(cx, cy));
                cy += head;
                foreach (var (kind, value) in cells)
                {
                    var text = UiText.Get(value, Regular, 15, InfoQuiet, columnW);
                    ctx.DrawText(text, new Point(cx, cy));
                    if (kind == "rate") DrawInfoRate(ctx, new Rect(cx + text.Width + 14, cy + 2, Math.Min(90, columnW - text.Width - 14), 14));
                    cy += line;
                }
                rowBottom = Math.Max(rowBottom, cy);
            }
        }
        if (_infoScrollMax > 0)
        {
            double thumb = Math.Max(16, viewport * viewport / body);
            ctx.DrawRectangle(new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)), null,
                new Rect(right + 10, grid.Top + (viewport - thumb) * _infoScroll / _infoScrollMax, 3, thumb), 1.5, 1.5);
        }
    }

    private void DrawInfoRate(DrawingContext ctx, Rect r)
    {
        if (_infoRates.Count < 4 || r.Width < 30) return;
        double min = _infoRates.Min(), max = Math.Max(min + 1, _infoRates.Max()), step = r.Width / (_infoRates.Count - 1);
        DrawPolyline(ctx, Color.FromArgb(190, 255, 255, 255), 1.4,
            _infoRates.Select((v, i) => new Point(r.X + i * step, r.Bottom - (v - min) / (max - min) * r.Height)).ToArray());
    }
}
