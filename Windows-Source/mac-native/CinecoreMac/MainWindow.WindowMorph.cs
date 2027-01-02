#if CINECORE_WINDOWS
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace CinecoreMac;

/// <summary>
/// Entrata e uscita animate da PiP e mini player (Windows, 2026-11-21), con la stessa tecnica dello schermo intero:
/// si fotografa lo schermo, la foto della finestra vola fino al posto nuovo (rimpicciolendo o allargandosi) mentre
/// sotto le finestre vere cambiano, nascoste a DWM (cloak); quando la foto arriva le finestre vere ricompaiono e la
/// foto sfuma. Prima il passaggio era di colpo (la finestra spariva e l'altra compariva altrove).
/// </summary>
public sealed partial class MainWindow
{
    private bool _morphing, _morphHideVideo;
    private readonly List<IntPtr> _morphCloaked = new();

    /// <summary>Le finestre aperte durante il cambio (il PiP) nascono nascoste: si mostrano a fine animazione.</summary>
    private void MorphCloakEarly(Window window)
    {
        if (!_morphing) return;
        IntPtr h = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (h != IntPtr.Zero && Cloak(h, true)) _morphCloaked.Add(h);
    }

    private static bool Cloak(IntPtr h, bool on)
    {
        int v = on ? 1 : 0;
        return WinNative.DwmSetWindowAttribute(h, 13 /* DWMWA_CLOAK */, ref v, 4) == 0;
    }

    private PixelRect PlayerRect()
    {
        IntPtr h = WinNative.Handle(this);
        var r = WinNative.VisibleRect(h);
        return new PixelRect(r.Left, r.Top, Math.Max(1, r.Width), Math.Max(1, r.Height));
    }

    private double PlayerCorner => WindowState == WindowState.Normal ? 8 : 0;

    /// <param name="from">Dove sta ora la finestra (pixel dello schermo).</param>
    /// <param name="change">Il cambio vero (PiP, mini player), fatto sotto la foto.</param>
    /// <param name="to">Dove sara' la finestra dopo il cambio.</param>
    /// <param name="target">L'aspetto d'arrivo (la finestra nuova in un'immagine), se c'e'.</param>
    private async Task MorphAsync(PixelRect from, double cornerFrom, Func<Task> change, Func<PixelRect?> to, double cornerTo,
        Func<Bitmap?>? target = null, Func<(Bitmap Frame, PixelRect At)?>? video = null, bool hideVideo = false,
        Action<FsZoomOverlay>? setup = null, double mixFrom = .35, double mixTo = .85, Func<(Bitmap Frame, PixelRect Film)?>? film = null)
    {
        if (_morphing || _fsFading || Environment.GetEnvironmentVariable("CINECORE_NO_MORPH") == "1") { await change(); return; }
        IntPtr main = WinNative.Handle(this);
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (main == IntPtr.Zero || screen == null) { await change(); return; }
        var m = screen.Bounds;
        var monitor = new PixelRect(m.X, m.Y, m.Width, m.Height);
        if (!monitor.Contains(from.Center)) { await change(); return; }
        if (_menu.IsOpen || _menu.HasGhost) { _menu.CloseNow(); await WaitFrames(2); }
        // Il film si fotografa dalla sua finestra: dallo schermo si portava dietro i pezzi delle finestre che gli stanno sopra.
        var picture = film?.Invoke();
        var shot = picture?.Frame ?? ScreenShot.Capture(monitor);
        if (shot == null) { await change(); return; }
        _morphing = true;
        _morphCloaked.Clear();
        Window? host = null;
        try
        {
            var zoom = new FsZoomOverlay { IsHitTestVisible = false };
            setup?.Invoke(zoom);
            zoom.Film = picture != null;
            // Una foto intera ha gia' dentro la barra del titolo: lo scarto vale solo per il film ritagliato.
            bool cut = picture is { } pic && pic.Film.Size != pic.Frame.PixelSize;
            if (cut) zoom.InsetFrom = zoom.InsetTo = FilmInset();
            zoom.Start(shot, monitor, picture?.Film ?? Relative(from, monitor), from, from, false, cornerFrom, cornerTo);
            host = await ShowZoomHost(zoom, monitor, screen.Scaling);
            // Il player sotto la foto si nasconde: cambia misura o si riduce a icona senza farsi vedere.
            if (Cloak(main, true)) _morphCloaked.Add(main);
            // La finestra del video non segue il cloak del player: con MPV (nostra) la si nasconde, con madVR (VideoHost)
            // aspetta fuori schermo. Senza, saltava subito al posto finale mentre la foto era ancora per strada.
            if (hideVideo && _video.IsRunning && _videoReady)
            {
                if (Engine == "mpv") { if (MpvEngine.CurrentWindow is var mw && mw != IntPtr.Zero && Cloak(mw, true)) _morphCloaked.Add(mw); }
                else { _morphHideVideo = true; SyncVideoRect(); }
            }
            await change();
            await WaitFrames(3);
            // Windows assesta la finestra in piu' passi (cornice, misura, posizione): si vola verso la misura definitiva.
            // Prima l'animazione puntava a una misura di passaggio, piu' larga, e alla fine tornava indietro.
            var arrive = to();
            var settle = System.Diagnostics.Stopwatch.StartNew();
            for (int same = 0; same < 3 && settle.ElapsedMilliseconds < 400;)
            {
                await WaitFrames(1);
                var now = to();
                same = Equals(now, arrive) ? same + 1 : 0;
                if (same == 0) Console.Error.WriteLine($"[animazione finestra] misura {arrive} -> {now}");
                arrive = now;
            }
            if (arrive is not { } dest || dest.Width < 8 || dest.Height < 8) return;
            if (picture != null) zoom.InsetTo = FilmInset();
            zoom.Retarget(dest);
            if (_morphHideVideo) SyncVideoRectNow(); // fuori schermo, ma gia' alla misura d'arrivo
            if (video?.Invoke() is { } v) zoom.SetVideo(v.Frame, v.At);
            if (target?.Invoke() is { } image) zoom.SetTarget(image, mixFrom, mixTo);
            await Animate(zoom, host);
            if (_morphHideVideo)
            {
                _morphHideVideo = false;
                SyncVideoRectNow(); SyncVideoWindows();
                await WaitVideoPresented(main);
            }
            // Le finestre vere tornano visibili sotto la foto ferma, poi la foto sfuma.
            foreach (var h in _morphCloaked) Cloak(h, false);
            _morphCloaked.Clear();
            // Un attimo perche' Windows componga la finestra vera: sfumando subito, a meta' dissolvenza la luce calava.
            await Task.Delay(60);
            await NextFrame(host); await NextFrame(host);
            await FadeOut(zoom, host, 130);
        }
        catch (Exception ex) { Console.Error.WriteLine("[animazione finestra] " + ex.Message); }
        finally
        {
            if (_morphHideVideo) { _morphHideVideo = false; SyncVideoRectNow(); SyncVideoWindows(); }
            foreach (var h in _morphCloaked) Cloak(h, false);
            _morphCloaked.Clear();
            if (host != null) { (host.Content as FsZoomOverlay)?.Stop(); host.Close(); }
            _morphing = false;
        }
    }

    /// <summary>Il rettangolo del video subito, senza l'attesa che evita le misure intermedie.</summary>
    private void SyncVideoRectNow()
    {
        _pendingVideoRect = VideoRect(); _pendingVideoRectSince = 0;
        SyncVideoRect();
    }

    /// <summary>Con la finestra normale il film sta al centro dell'area sotto la barra del titolo.</summary>
    private int FilmInset() => _beforePip != null || WindowState == WindowState.FullScreen ? 0 : Math.Max(0, PlayerRect().Height - ClientRectOf(this).Height);

    /// <summary>Il fotogramma a schermo e, dentro, la parte occupata dal film (senza le bande nere della finestra).</summary>
    private (Bitmap Frame, PixelRect Film)? CaptureFilm()
    {
        IntPtr h = VideoWindowHandle();
        if (h == IntPtr.Zero || !WinNative.GetWindowRect(h, out var r) || !ScreenShot.WindowHasImage(h)) return null;
        int w = r.Right - r.Left, height = r.Bottom - r.Top;
        if (ScreenShot.CaptureWindow(h, w, height, new PixelRect(0, 0, w, height), raw: true) is not WriteableBitmap frame) return null;
        var whole = new PixelRect(0, 0, w, height);
        double aspect = _probe is { Width: > 0, Height: > 0 } p ? p.Width / (double)p.Height : 0;
        if (aspect <= 0) return (ScreenShot.Fixed(frame), whole);
        int fw = w, fh = (int)Math.Round(w / aspect);
        int inset = FilmInset();
        if (fh > height - inset) { fh = height - inset; fw = (int)Math.Round(fh * aspect); }
        var film = new PixelRect((w - fw) / 2, inset + (height - inset - fh) / 2, Math.Max(1, fw), Math.Max(1, fh));
        // Solo se fuori da li' e' davvero nero: con un DVD anamorfico o l'immagine allargata il conto non torna.
        bool clean = true;
        using (var fb = frame.Lock())
        unsafe
        {
            for (int y = 0; y < height && clean; y += 6)
                for (int x = 0; x < w; x += 6)
                {
                    if (x >= film.X - 3 && x < film.Right + 3 && y >= film.Y - 3 && y < film.Bottom + 3) { x = film.Right; continue; }
                    uint c = ((uint*)((byte*)fb.Address + (long)y * fb.RowBytes))[x];
                    if ((c & 0xFF) > 24 || ((c >> 8) & 0xFF) > 24 || ((c >> 16) & 0xFF) > 24) { Console.Error.WriteLine($"[pip] fuori dal film non e' nero: {x},{y} {c:X} {whole} {film}"); clean = false; break; }
                }
        }
        if (Environment.GetEnvironmentVariable("CINECORE_QA_SCRIPT") is { Length: > 0 }) Console.Error.WriteLine($"[pip] foto {whole} film {film} finestra {PlayerRect()}");
        return (ScreenShot.Fixed(frame), clean ? film : whole);
    }

    /// <summary>Il contenuto di una finestra in un'immagine (aspetto d'arrivo dell'animazione).</summary>
    private static Bitmap? RenderWindow(TopLevel top)
    {
        try
        {
            double s = top.RenderScaling > 0 ? top.RenderScaling : 1;
            var size = new PixelSize((int)Math.Round(top.ClientSize.Width * s), (int)Math.Round(top.ClientSize.Height * s));
            if (size.Width <= 0 || size.Height <= 0) return null;
            var bitmap = new RenderTargetBitmap(size, new Vector(96 * s, 96 * s));
            bitmap.Render(top);
            // Immagine fissa, che la scheda video tiene: disegnarla a ogni fotogramma del volo non costa nulla.
            int stride = size.Width * 4;
            IntPtr pixels = System.Runtime.InteropServices.Marshal.AllocHGlobal(stride * size.Height);
            try
            {
                bitmap.CopyPixels(new PixelRect(size), pixels, stride * size.Height, stride);
                var still = new Bitmap(bitmap.Format ?? Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul, pixels, size, bitmap.Dpi, stride);
                bitmap.Dispose();
                return still;
            }
            finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(pixels); }
        }
        catch { return null; }
    }

    /// <summary>
    /// Il player com'e' sullo schermo: il contenuto al suo posto dentro la finestra, sotto la barra del titolo. Con il solo
    /// contenuto l'immagine veniva stirata su tutta la finestra e, finito il volo, tornava indietro di qualche pixel.
    /// </summary>
    private Bitmap? RenderPlayerFramed()
    {
        var content = RenderWindow(this);
        if (content == null) return null;
        PixelRect outer = PlayerRect(), inner = ClientRectOf(this);
        var at = new Rect(inner.X - outer.X, inner.Y - outer.Y, inner.Width, inner.Height);
        if (at.Position == default && inner.Size == outer.Size) return content;
        var framed = new RenderTargetBitmap(outer.Size);
        using (var dc = framed.CreateDrawingContext())
        {
            dc.FillRectangle(new SolidColorBrush(MacWindowChrome.WindowsAppsDark() ? Color.FromRgb(32, 32, 32) : Color.FromRgb(243, 243, 243)), new Rect(0, 0, outer.Width, Math.Max(0, at.Y)));
            dc.DrawImage(content, new Rect(content.Size), at);
        }
        content.Dispose();
        return framed;
    }

    private PixelRect ClientRectOf(TopLevel top)
    {
        var c = WinNative.ClientScreenRect(WinNative.Handle(top));
        return new PixelRect(c.Left, c.Top, Math.Max(1, c.Width), Math.Max(1, c.Height));
    }

    // ------------------------------------------------------------------ mini player

    private async void ToggleMiniPlayerAnimated()
    {
        bool leaving = _beforeMini != null;
        if (!leaving && !_library.HasMusicBar) return; // senza un brano dentro ci finirebbe la libreria schiacciata
        if (!leaving) await _library.PrepareMiniAsync();
        if (leaving != (_beforeMini != null)) return;
        var from = PlayerRect();
        var back = _beforeMini?.State ?? WindowState.Normal;
        double corner = leaving ? 8 : PlayerCorner;
        await MorphAsync(from, corner, async () =>
        {
            if (leaving) { ToggleMiniPlayer(); if (back == WindowState.FullScreen) await Task.Delay(200); }
            else
            {
                var state = WindowState;
                if (state != WindowState.Normal) { WindowState = WindowState.Normal; await WaitFrames(2); }
                EnterMiniPlayer(state);
            }
        }, () => PlayerRect(), leaving ? (back == WindowState.Normal ? 8 : 0) : 8, RenderPlayerFramed,
        // [NOI, 2026-11-24] Proporzioni tenute (niente foto stirata da larga a stretta e viceversa), la schermata
        // d'arrivo che prende il posto della foto gia' nella prima meta' del volo e, sotto il mini player trasparente,
        // il suo colore invece del nero.
        setup: zoom =>
        {
            zoom.KeepAspect = true;
            if (!leaving) zoom.TargetBackground = new SolidColorBrush(UiTheme.IsLight ? Color.FromRgb(246, 247, 249) : Color.FromRgb(24, 27, 33));
        }, mixFrom: .08, mixTo: .55);
    }
}
#endif
