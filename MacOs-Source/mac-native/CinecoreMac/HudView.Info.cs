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
        _infoTabs.Clear(); _infoTabHover = -1; _infoRowsMax = 0; _infoTab = "";
    }

    public void OpenInfo()
    {
        _infoData = null;
        ResetCast();
        DismissPreview();
        if (_infoOpen && !Closing) { InvalidateVisual(); return; }
        _infoBounds = default;
        _infoScroll = 0; _infoRowsMax = 0;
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
        _infoTabs.Clear(); _infoTabHover = -1;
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
        int tab = _infoTabs.FindIndex(t => t.Hit.Contains(p));
        if (hover != _infoCloseHover || tab != _infoTabHover) { _infoCloseHover = hover; _infoTabHover = tab; InvalidateVisual(); }
    }

    // Caratteri di CastFont: punti * 96 / 72. Segoe UI Semibold -> Inter SemiBold, Segoe UI -> Inter Regular.
    private static double Pt(double points) => points * 96 / 72;

    /// <summary>Copertina, riga dei dati (anno, generi, voto) e trama del film, se si conoscono.</summary>
    public Func<(string? Poster, string Meta, string? Overview)>? InfoFilmProvider { get; set; }

    // Bitrate del video secondo per secondo fino a adesso (al massimo due minuti), dal piu' vecchio.
    private double[] _infoRates = Array.Empty<double>();
    public void SetInfoRates(double[] kbps)
    {
        _infoRates = kbps;
        if (InfoVisible) InvalidateVisual();
    }

    private static readonly Color InfoInk = Color.FromRgb(250, 251, 252), InfoQuiet = Color.FromArgb(178, 255, 255, 255);

    // Schede (Video, Audio, Renderer, File): si ricorda quella scelta per nome, perche' un film puo' non averle tutte.
    private readonly List<(Rect Hit, string Name)> _infoTabs = new();
    private string _infoTab = "";
    private int _infoTabHover = -1, _infoRowsMax;

    private bool InfoMouseDown(Point p)
    {
        foreach (var (hit, name) in _infoTabs)
        {
            if (!hit.Contains(p)) continue;
            SelectInfoTab(name);
            return true;
        }
        return false;
    }

    public void SelectInfoTab(string name)
    {
        if (_infoTab == name) return;
        _infoTab = name;
        _infoScroll = 0;
        InvalidateVisual();
    }

    /// <summary>
    /// Scheda Info, sorella del Cast: sta in basso sulla vignettatura del video, senza riquadri. A sinistra titolo, dati,
    /// trama e bitrate del video; a destra le schede con le voci tecniche, nome a sinistra e valore a destra.
    /// </summary>
    private void DrawInfoSheet(DrawingContext ctx, double width, double height)
    {
        var data = _infoData ??= InfoProvider?.Invoke();
        double progress = InfoProgress();
        if (progress <= .001) return;
        var film = InfoFilmProvider?.Invoke() ?? (null, "", null);
        var sections = data?.Sections;
        int count = sections?.Count ?? 0;

        // f e' il corpo del testo: quasi fisso, su una finestra grande il pannello non deve crescere con lei.
        double f = Math.Clamp(Math.Min(width * .0085, height * .016), 13, 15), line = Math.Round(f * 1.65);
        double margin = Math.Max(28, width * .045), bottom = Math.Round(height * .94);
        double columnGap = Math.Clamp(width * .08, 48, 200), leftW = Math.Min(560, Math.Floor((width - margin * 2 - columnGap) / 2.15));
        double left = margin, right = width - margin, tabsX = Math.Max(margin + leftW + columnGap, right - 540);

        // Colonna sinistra: si misura prima, l'altezza della scheda dipende dalla piu' alta delle due.
        double titleSize = Math.Clamp(width * .018, 22, 30);
        var title = UiText.Get(data?.Title ?? Title, SemiBold, titleSize, InfoInk, leftW, 2, TextAlignment.Left, TextTrimming.WordEllipsis);
        var parts = film.Meta.Split("    ", StringSplitOptions.RemoveEmptyEntries).ToList();
        string length = data?.Summary ?? "";
        if (length.Length > 0) parts.Insert(parts.Count > 0 && parts[0].Length == 4 && parts[0].All(char.IsAsciiDigit) ? 1 : 0, length);
        string metaText = data == null ? L10n.T("Lettura delle informazioni…") : string.Join("   ·   ", parts);
        var meta = metaText.Length > 0 ? UiText.Get(metaText, Regular, f, InfoQuiet, leftW, 2, TextAlignment.Left, TextTrimming.WordEllipsis) : null;
        double metaGap = Math.Round(f * .6), plotGap = Math.Round(f * .9), rateGap = Math.Round(f * 1.6), rateH = Math.Round(f * 4.4);
        double head = title.Height + (meta != null ? metaGap + meta.Height : 0);

        double tabsH = Math.Round(f * 2.3), rowsGap = Math.Round(f * .8);
        // L'altezza e' quella della scheda con piu' voci: cambiando scheda il pannello non si muove.
        for (int i = 0; i < count; i++) _infoRowsMax = Math.Max(_infoRowsMax, sections![i].Cells.Count);
        double rightH = count > 0 ? tabsH + rowsGap + _infoRowsMax * line : 0;

        double closeH = 34, minTop = _rcTopBar.Bottom + 4, room = bottom - minTop - closeH - Math.Round(f);
        double plotRoom = room - head - plotGap - rateGap - rateH;
        double plotLine = Math.Round(f * 1.65);
        int plotLines = Math.Clamp((int)(plotRoom / plotLine), 0, 3);
        var plot = plotLines > 0 && !string.IsNullOrWhiteSpace(film.Overview)
            ? UiText.Get(film.Overview!, Regular, Math.Round(f * 1.06), Color.FromArgb(218, 255, 255, 255), leftW, plotLines, TextAlignment.Left, TextTrimming.WordEllipsis, plotLine) : null;
        double leftH = head + (plot != null ? plotGap + plot.Height : 0) + rateGap + rateH;
        double bodyH = Math.Min(room, Math.Max(leftH, rightH)), y = Math.Round(bottom - bodyH);

        double top = y - closeH - Math.Round(f);
        _infoBounds = new Rect(0, top, width, height - top);
        double rise = Math.Round((1 - progress) * (Closing ? 40 : 26));
        using var fade = ctx.PushOpacity(progress);
        using var move = ctx.PushTransform(Matrix.CreateTranslation(0, rise));

        // Freccia di chiusura al centro, come nel Cast.
        _infoCloseRect = _infoOpen ? new Rect(Math.Floor((width - 72) / 2), top - 3, 72, 40) : default;
        {
            double cx = Math.Floor(width / 2), cy = top + 17;
            DrawPolyline(ctx, _infoCloseHover ? Colors.White : Color.FromArgb(225, 248, 251, 253), 2.2,
                new Point(cx - 14, cy - 7), new Point(cx, cy + 7), new Point(cx + 14, cy - 7));
        }

        ctx.DrawText(title, new Point(left, y));
        double ly = y + title.Height;
        if (meta != null) { ctx.DrawText(meta, new Point(left, ly + metaGap)); ly += metaGap + meta.Height; }
        if (plot != null) { ctx.DrawText(plot, new Point(left, ly + plotGap)); ly += plotGap + plot.Height; }
        if (_infoRates.Length > 0) DrawInfoRate(ctx, new Rect(left, ly + rateGap, leftW, rateH), f);

        _infoTabs.Clear();
        if (count == 0) return;
        int selected = 0;
        for (int i = 0; i < count; i++) if (sections![i].Title == _infoTab) selected = i;

        // Nomi delle schede: quella scelta e' bianca piena, le altre piu' tenui; sotto, solo il filo che le divide dalle voci.
        double tx = tabsX, tabGap = Math.Round(f * 2.2);
        for (int i = 0; i < count; i++)
        {
            var name = UiText.Get(L10n.T(sections![i].Title), SemiBold, f, i == selected ? Colors.White : Color.FromArgb((byte)(i == _infoTabHover ? 205 : 120), 255, 255, 255));
            ctx.DrawText(name, new Point(tx, y));
            if (_infoOpen) _infoTabs.Add((new Rect(tx - tabGap / 2, y - f * .6, name.Width + tabGap, tabsH + f * .6), sections[i].Title));
            tx += name.Width + tabGap;
        }
        ctx.DrawRectangle(new SolidColorBrush(Color.FromArgb(36, 255, 255, 255)), null, new Rect(tabsX, y + tabsH, right - tabsX, 1));

        var cells = sections![selected].Cells;
        double rowsTop = y + tabsH + rowsGap, viewport = Math.Max(line, bottom - rowsTop), rowsH = cells.Count * line;
        _infoScrollMax = Math.Max(0, rowsH - viewport);
        _infoScroll = Math.Clamp(_infoScroll, 0, _infoScrollMax);
        using (ctx.PushClip(new Rect(tabsX, rowsTop, right - tabsX, viewport)))
        {
            double ry = rowsTop - _infoScroll;
            foreach (var (label, value) in cells)
            {
                var name = UiText.Get(label, Regular, f, InfoQuiet);
                double valueW = Math.Max(40, right - tabsX - name.Width - f * 1.5);
                var text = UiText.Get(value, Regular, f, InfoInk, valueW, 1, TextAlignment.Left, TextTrimming.CharacterEllipsis);
                double ty = Math.Round(ry + (line - name.Height) / 2);
                ctx.DrawText(name, new Point(tabsX, ty));
                ctx.DrawText(text, new Point(right - text.Width, ty));
                ry += line;
            }
        }
        if (_infoScrollMax > 0)
        {
            double thumb = Math.Max(16, viewport * viewport / rowsH);
            ctx.DrawRectangle(new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)), null,
                new Rect(right + 10, rowsTop + (viewport - thumb) * _infoScroll / _infoScrollMax, 3, thumb), 1.5, 1.5);
        }
    }

    /// <summary>Bitrate del video: il valore di adesso e la curva fino a qui, da zero in su, con l'istante attuale a destra.</summary>
    private void DrawInfoRate(DrawingContext ctx, Rect r, double f)
    {
        int seconds = _infoRates.Length - 1;
        string span = seconds >= 115 ? "2 min" : Math.Max(1, seconds) + " s";
        var caption = UiText.Get(seconds < 10 ? L10n.T("Bitrate video") : string.Format(L10n.T("Bitrate video · ultimi {0}"), span), Regular, Math.Round(f * .87), Color.FromArgb(153, 255, 255, 255), r.Width);
        ctx.DrawText(caption, r.TopLeft);
        var value = UiText.Get(InfoBuilder.Kbps((int)Math.Round(_infoRates[^1])), SemiBold, Math.Round(f * 1.15), InfoInk);
        double chartTop = r.Y + caption.Height + f * .6, chartX = r.X + f * 9;
        var chart = new Rect(chartX, chartTop, Math.Max(1, r.Right - chartX), Math.Max(1, r.Bottom - chartTop));
        ctx.DrawText(value, new Point(r.X, Math.Round(chart.Center.Y - value.Height / 2)));
        if (seconds < 10) return; // troppo corta per dire qualcosa

        double max = Math.Max(1, _infoRates.Max() * 1.08), step = chart.Width / seconds;
        var points = _infoRates.Select((v, i) => new Point(chart.X + i * step, chart.Bottom - v / max * chart.Height)).ToArray();
        ctx.DrawRectangle(new SolidColorBrush(Color.FromArgb(36, 255, 255, 255)), null, new Rect(chart.X, chart.Bottom, chart.Width, 1));
        var area = new StreamGeometry();
        using (var g = area.Open())
        {
            g.BeginFigure(chart.BottomLeft, true);
            g.LineTo(points[0]);
            LibraryView.CurveThrough(g, points, .5);
            g.LineTo(chart.BottomRight);
            g.EndFigure(true);
        }
        ctx.DrawGeometry(new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.FromArgb(90, 255, 255, 255), 0), new GradientStop(Color.FromArgb(6, 255, 255, 255), 1) },
        }, null, area);
        var curve = new StreamGeometry();
        using (var g = curve.Open()) { g.BeginFigure(points[0], false); LibraryView.CurveThrough(g, points, .5); g.EndFigure(false); }
        ctx.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(235, 255, 255, 255)), 1.8, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), curve);
    }
}
