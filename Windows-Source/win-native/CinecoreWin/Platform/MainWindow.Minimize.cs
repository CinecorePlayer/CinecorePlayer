using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace CinecoreMac;

/// <summary>
/// Riduzione a icona e ripresa durante un film. Il video sta in una finestra a parte che Windows non anima insieme al
/// player: volava una cornice vuota mentre il film spariva o ricompariva gia' a grandezza piena. Per il tempo del volo il
/// player tiene dentro di se' l'ultimo fotogramma, e la finestra del video si fa vedere quando il volo e' finito.
/// </summary>
public sealed partial class MainWindow
{
    private sealed class FilmStill : Control
    {
        private Bitmap? _frame;
        private Rect _at;
        public bool Drawn { get; private set; }
        public FilmStill() { IsVisible = false; IsHitTestVisible = false; }
        public void Show(Bitmap? frame, Rect at) { _frame?.Dispose(); _frame = frame; _at = at; Drawn = false; Opacity = 1; IsVisible = true; InvalidateVisual(); }
        public void Clear() { IsVisible = false; Opacity = 1; _frame?.Dispose(); _frame = null; }
        public override void Render(DrawingContext ctx)
        {
            Drawn = true;
            ctx.FillRectangle(Brushes.Black, new Rect(Bounds.Size));
            if (_frame is { } f) ctx.DrawImage(f, new Rect(0, 0, f.PixelSize.Width, f.PixelSize.Height), _at);
        }
    }

    private readonly FilmStill _filmStill = new();
    private bool _minimizing;
    private int _restoreTurn;
    private const int WindowsFlight = 280; // durata dell'animazione di Windows

    private bool FilmUnderWindow => !_closing && _video.IsRunning && _videoReady && _file != null && _probe?.HasVideo != false;

    /// <summary>Vero se ci pensa il player: prima il fotogramma dentro la finestra, poi la riduzione.</summary>
    internal bool MinimizeWithFilm(IntPtr hwnd)
    {
        if (_minimizing) return true;
        if (!FilmUnderWindow || _morphing || _fsFading || WinNative.IsIconic(hwnd)) return false;
        _minimizing = true;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                if (HoldFilmFrame(hwnd))
                {
                    // Disegnato e arrivato a schermo: riducendo prima, volava ancora la cornice vuota.
                    for (int i = 0; i < 20 && !_filmStill.Drawn; i++) await NextFrame();
                    await WaitFrames(2);
                    await Task.Delay(40);
                }
            }
            catch (Exception ex) { Console.Error.WriteLine("[riduzione] " + ex.Message); }
            finally
            {
                _minimizing = false;
                WinNative.ShowWindow(hwnd, 6 /* SW_MINIMIZE */);
            }
        }, DispatcherPriority.Send);
        return true;
    }

    private bool HoldFilmFrame(IntPtr hwnd)
    {
        IntPtr video = VideoWindowHandle();
        if (video == IntPtr.Zero || !WinNative.GetWindowRect(video, out var r) || !ScreenShot.WindowHasImage(video)) return false;
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        if (w < 2 || h < 2 || ScreenShot.CaptureWindow(video, w, h, new PixelRect(0, 0, w, h), raw: true) is not WriteableBitmap frame) return false;
        var client = WinNative.ClientScreenRect(hwnd);
        double s = RenderScaling > 0 ? RenderScaling : 1;
        _filmStill.Show(ScreenShot.Fixed(frame), new Rect((r.Left - client.Left) / s, (r.Top - client.Top) / s, w / s, h / s));
        return true;
    }

    /// <summary>Dal messaggio di misura: la finestra e' stata ridotta (anche da Windows, senza passare di qui) o ripresa.</summary>
    private void FilmWindowSized(bool minimized)
    {
        if (minimized)
        {
            _restoreTurn++;
            WinVideoStack.HiddenUntil = long.MaxValue;
            return;
        }
        if (WinVideoStack.HiddenUntil != long.MaxValue) return;
        WinVideoStack.HiddenUntil = FilmUnderWindow ? Environment.TickCount64 + WindowsFlight : 0;
        _ = ShowFilmAgain(++_restoreTurn);
    }

    private async Task ShowFilmAgain(int turn)
    {
        while (Environment.TickCount64 < WinVideoStack.HiddenUntil && turn == _restoreTurn) await Task.Delay(10);
        if (turn != _restoreTurn) return;
        WinVideoStack.HiddenUntil = 0;
        SyncVideoWindows();
        if (!_filmStill.IsVisible) return;
        for (int i = 0; i < 40 && turn == _restoreTurn && FilmUnderWindow; i++)
        {
            await Task.Delay(15);
            if (VideoWindowHandle() is var v && v != IntPtr.Zero && WinNative.IsWindowVisible(v)) break;
        }
        // Il motore presenta un fotogramma nuovo; sotto la foto ferma non si vede nulla.
        await Task.Delay(90);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (turn == _restoreTurn && clock.ElapsedMilliseconds < 140) { _filmStill.Opacity = 1 - clock.ElapsedMilliseconds / 140.0; await NextFrame(); }
        if (turn == _restoreTurn) _filmStill.Clear();
    }
}
