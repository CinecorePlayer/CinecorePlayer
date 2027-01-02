using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace CinecoreMac;

/// <summary>
/// Mini player della musica senza cornice (Windows, 2026-11-21): niente barra del titolo, quindi la finestra si
/// sposta trascinando un punto vuoto e si ridimensiona dai bordi e dagli angoli. Sul Mac la finestra tiene la sua
/// cornice e qui non succede niente (<see cref="MiniChromeless"/> resta falso).
/// </summary>
internal sealed partial class LibraryView
{
    /// <summary>Vero su Windows: il mini player non ha la cornice di sistema.</summary>
    public static bool MiniChromeless;
    private const double MiniEdge = 7;

    /// <summary>C'e' un brano nella barra della musica (se no il mini player non ha niente da mostrare).</summary>
    public bool HasMusicBar => MusicBarVisible;
    private Rect _miniRowBox;

    /// <summary>La finestra ha davvero il vetro di Windows dietro (acrilico).</summary>
    private bool MiniAcrylic => MiniChromeless && _miniPlayer && TopLevel.GetTopLevel(this)?.ActualTransparencyLevel is { } level
        && (level == WindowTransparencyLevel.AcrylicBlur || level == WindowTransparencyLevel.Blur || level == WindowTransparencyLevel.Mica);

    /// <summary>
    /// Fondo del mini player su Windows: una velatura sopra il vetro vero (o un fondo pieno se il vetro non c'e'), il
    /// filo del bordo e il riquadro con gli angoli tondi attorno all'ultima fila di icone.
    /// </summary>
    // ------------------------------------------------------------------ mini player su Windows (2026-11-24)
    private Rect _miniCover;
    internal static double MiniOnArtHeightFor(double w) => Math.Clamp(Math.Round(w*.38),180,240);

    private void LayoutMiniOnArt(Rect page)
    {
        double w=page.Width,h=page.Height;
        double side=Math.Min(h-32,Math.Min(w*.34,w-302));
        side=Math.Max(54,side);
        _barArt=_miniCover=new Rect(16,(h-side)/2,side,side);
        double x=_miniCover.Right+20, right=w-18, mid=(x+right)/2;
        double spread=Math.Min(1.38,Math.Max(1,(h-20)/160));
        double y=h/2-61*spread;
        _barTitle=new Rect(x,y-10,Math.Max(50,right-x-68),22);
        _barArtist=new Rect(x,y+12,Math.Max(50,right-x-68),18);
        _barTargets["favorite"]=new Rect(right-64,y-6,32,32);
        _barTargets["more"]=new Rect(right-32,y-6,32,32);
        y=h/2-12*spread;
        _barTargets["seek"]=new Rect(x+42,y-10,right-x-84,20);
        _barElapsed=new Rect(x,y-9,40,18);
        _barEnd=new Rect(right-40,y-9,40,18);
        y=h/2+24*spread;
        double step=Math.Min(64,(right-x-34)/4);
        int i=0;
        foreach(string key in new[]{"shuffle","previous","play","next","repeat"})
            _barTargets[key]=new Rect(mid+(i++-2)*step-18,y-18,36,36);
        y=h/2+61*spread;
        // Stessi bordi della timeline: altoparlante a sinistra, volume che riempie lo spazio, poi stop e uscita dal PiP
        // alla stessa distanza fra loro. Prima il volume si fermava a meta' e le due icone restavano staccate in fondo.
        double first=right-24-40;
        _barTargets["mute"]=new Rect(x-6,y-15,30,30);
        _barTargets["volume"]=new Rect(x+42,y-12,Math.Max(40,first-12-(x+42)),24);
        _barTargets["stop"]=new Rect(first,y-15,30,30);
        _barTargets["pip"]=new Rect(right-24,y-15,30,30);
        _miniRowBox=default;
        _volumeCollapsed=false;
    }

    private void DrawMiniOnArtSurface(DrawingContext ctx)
    {
        var page = _barCard;
        ctx.FillRectangle(new SolidColorBrush(Color.FromRgb(18, 20, 25)), page);
        var track = _queueIndex >= 0 && _queueIndex < _queue.Count ? _queue[_queueIndex] : null;
        if (_fsBackground != null) ctx.DrawImage(_fsBackground, new Rect(_fsBackground.Size), page);
        ctx.FillRectangle(B(Color.FromArgb(78,0,0,0)),page);
        if (track != null)
        {
            ctx.DrawRectangle(null, null, new RoundedRect(_miniCover, 12), new BoxShadows(new BoxShadow { Blur = 34, OffsetY = 12, Color = Color.FromArgb(140, 0, 0, 0) }));
            using (ctx.PushGeometryClip(new RectangleGeometry(_miniCover, 12, 12)))
            {
                if (track.ArtPath is { Length: > 0 } art2 && Image(art2, _miniCover.Width * 2) is { } cover) DrawCover(ctx, cover, _miniCover);
                else DrawMusicPlaceholder(ctx, _miniCover);
            }
            ctx.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)), 1), _miniCover.Deflate(.5), 12, 12);
        }
    }

    private void DrawMiniWindowsSurface(DrawingContext ctx)
    {
        if (MiniChromeless) { DrawMiniOnArtSurface(ctx); return; }
        bool light = UiTheme.IsLight;
        var r = _barCard;
        double rad = CardRadius;
        // [NOI, 2026-11-24] Velatura piu' fitta: con 105/255 sopra un desktop chiaro il vetro scuro diventava un grigio
        // piatto. Cosi' resta vetro (lo sfondo sfocato si intravede) ma col colore del tema.
        var veil = MiniAcrylic
            ? (light ? Color.FromArgb(170, 248, 249, 251) : Color.FromArgb(212, 26, 28, 33))
            : (light ? Color.FromRgb(246, 247, 249) : Color.FromRgb(24, 27, 33));
        ctx.DrawRectangle(new SolidColorBrush(veil), new Pen(new SolidColorBrush(light ? Color.FromArgb(40, 255, 255, 255) : Color.FromArgb(22, 255, 255, 255)), 1), r.Deflate(.5), rad, rad);
        if (_miniRowBox.Width > 0)
            ctx.DrawRectangle(new SolidColorBrush(light ? Color.FromArgb(16, 0, 0, 0) : Color.FromArgb(20, 255, 255, 255)),
                new Pen(new SolidColorBrush(light ? Color.FromArgb(24, 0, 0, 0) : Color.FromArgb(28, 255, 255, 255)), 1), _miniRowBox.Deflate(.5), 12, 12);
    }

    public event Action<PointerPressedEventArgs>? MiniDragRequested;
    public event Action<PointerPressedEventArgs, WindowEdge>? MiniResizeRequested;

    private WindowEdge? MiniEdgeAt(Point p)
    {
        if (!MiniChromeless || !_miniPlayer) return null;
        double w = Bounds.Width, h = Bounds.Height;
        bool l = p.X < MiniEdge, r = p.X > w - MiniEdge, t = p.Y < MiniEdge, b = p.Y > h - MiniEdge;
        return (l, r, t, b) switch
        {
            (true, _, true, _) => WindowEdge.NorthWest,
            (_, true, true, _) => WindowEdge.NorthEast,
            (true, _, _, true) => WindowEdge.SouthWest,
            (_, true, _, true) => WindowEdge.SouthEast,
            (true, _, _, _) => WindowEdge.West,
            (_, true, _, _) => WindowEdge.East,
            (_, _, true, _) => WindowEdge.North,
            (_, _, _, true) => WindowEdge.South,
            _ => null,
        };
    }

    /// <summary>Bordo: si ridimensiona. Ritorna vero se il clic e' stato preso.</summary>
    private bool MiniEdgePressed(Point p, PointerPressedEventArgs e)
    {
        if (MiniEdgeAt(p) is not { } edge) return false;
        MiniResizeRequested?.Invoke(e, edge);
        return true;
    }

    /// <summary>Punto vuoto del mini player (non un tasto, non la timeline): si sposta la finestra.</summary>
    private bool MiniDragPressed(Point p, PointerPressedEventArgs e)
    {
        if (!MiniChromeless || !_miniPlayer || BarTargetAt(p) != "") return false;
        MiniDragRequested?.Invoke(e);
        return true;
    }

    /// <summary>Il cursore dei bordi (frecce di ridimensionamento).</summary>
    private void MiniEdgeCursor(Point p)
    {
        if (MiniEdgeAt(p) is not { } edge) return;
        Cursor = new Cursor(edge switch
        {
            WindowEdge.NorthWest => StandardCursorType.TopLeftCorner,
            WindowEdge.NorthEast => StandardCursorType.TopRightCorner,
            WindowEdge.SouthWest => StandardCursorType.BottomLeftCorner,
            WindowEdge.SouthEast => StandardCursorType.BottomRightCorner,
            WindowEdge.West or WindowEdge.East => StandardCursorType.SizeWestEast,
            _ => StandardCursorType.SizeNorthSouth,
        });
    }
}
