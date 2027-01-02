using System;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace CinecoreMac;

/// <summary>
/// Il volo del PiP con madVR e MPC-VR, come in Windows (FsZoomOverlay): la loro finestra sta in un altro processo e non
/// regge un cambio di misura a ogni fotogramma (restava grande fino alla fine e poi scattava). Vola quindi il fotogramma
/// del film, dato dal VideoHost con il comando "frame", mentre player e video cambiano misura senza farsi vedere.
/// </summary>
public sealed partial class MainWindow
{
    private bool _pipFlying;

    private void FlyPipFrame(PixelPoint toPos, Size toSize, Action done)
    {
        var fromPos = Position; var fromSize = ClientSize;
        string path = Path.Combine(Path.GetTempPath(), $"cinecore-pip-{Environment.ProcessId}.bmp");
        var flyers = new System.Collections.Generic.List<PipFlyer>();
        DispatcherTimer? wait = null;
        bool hidden = false;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try { File.Delete(path); } catch (IOException) { }

        _pipMotionEnd = () =>
        {
            wait?.Stop();
            Width = toSize.Width; Height = toSize.Height; Position = toPos;
            done();
            _pipFlying = false;
            if (_video.IsRunning && _videoReady)
            {
                var r = VideoRect();
                _video.SetRect(r.X, r.Y, r.Width, r.Height);
                _lastRect = _pendingVideoRect = r;
                _videoNeedsOrder = true; _nextStackCheck = 0;
            }
            try { File.Delete(path); } catch (IOException) { }
            if (flyers.Count == 0) return;
            // Il video ha un attimo per ridisegnarsi al suo posto, sotto l'immagine; poi questa se ne va.
            DispatcherTimer.RunOnce(() =>
            {
                if (hidden) MacWindowChrome.SetWindowAlpha(this, 1);
                DispatcherTimer.RunOnce(() => flyers.ForEach(f => f.Close()), TimeSpan.FromMilliseconds(50));
            }, TimeSpan.FromMilliseconds(_closing ? 0 : 90));
        };

        void Take()
        {
            // macOS non lascia una finestra a cavallo di due schermi: se partenza e arrivo stanno su schermi diversi,
            // l'immagine vola insieme in una finestra per ciascuno.
            static PixelRect Box(PixelPoint p, Size s) => new(p, new PixelSize((int)s.Width, (int)s.Height));
            PixelRect start = Box(fromPos, fromSize), end = Box(toPos, toSize);
            foreach (var screen in Screens.All)
            {
                if (!screen.Bounds.Intersects(start) && !screen.Bounds.Intersects(end)) continue;
                Bitmap frame;
                try { frame = new Bitmap(path); }
                catch (Exception) { break; }
                flyers.Add(new PipFlyer(screen.WorkingArea, frame));
            }
            if (flyers.Count == 0) { FinishPipMotion(); return; }
            Rect from = new(fromPos.X, fromPos.Y, fromSize.Width, fromSize.Height), to = new(toPos.X, toPos.Y, toSize.Width, toSize.Height);
            flyers.ForEach(f => { f.MoveTo(from); f.Show(); });
            // Due fotogrammi perche' l'immagine sia a schermo prima di togliere quello che ha sotto.
            DispatcherTimer.RunOnce(() =>
            {
                if (_pipMotionEnd == null) return;
                MacWindowChrome.SetWindowAlpha(this, 0); hidden = true;
                Width = toSize.Width; Height = toSize.Height; Position = toPos;
                double scale = WineScale();
                // Fuori dallo schermo: il renderer si ridimensiona li' e al termine viene solo spostato.
                // In basso e non di lato: resta sullo schermo di arrivo, senza un cambio di schermo in piu'.
                _video.SetRect((int)Math.Round(toPos.X * scale), (int)Math.Round(toPos.Y * scale) + 20000,
                    (int)Math.Round(toSize.Width * scale), (int)Math.Round(toSize.Height * scale));
                var flight = System.Diagnostics.Stopwatch.StartNew();
                _pipMotion = new FrameTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) =>
                {
                    double t = Math.Min(1, flight.Elapsed.TotalMilliseconds / 300);
                    double k = 1 - Math.Pow(1 - t, 3);
                    var at = new Rect(from.X + (to.X - from.X) * k, from.Y + (to.Y - from.Y) * k,
                        from.Width + (to.Width - from.Width) * k, from.Height + (to.Height - from.Height) * k);
                    flyers.ForEach(f => f.MoveTo(at));
                    if (t >= 1 || _closing) FinishPipMotion();
                });
            }, TimeSpan.FromMilliseconds(40));
        }

        _pipFlying = true;
        _video.Send("frame " + VideoHostClient.ToWinePath(path));
        wait = new DispatcherTimer(TimeSpan.FromMilliseconds(15), DispatcherPriority.Normal, (_, _) =>
        {
            if (File.Exists(path)) { wait!.Stop(); Take(); }
            // Senza fotogramma (motore che non lo da'): si passa alla misura nuova senza volo.
            else if (clock.ElapsedMilliseconds > 1200 || _closing) FinishPipMotion();
        });
        wait.Start();
    }

    private sealed class PipFlyer : Window
    {
        private readonly Surface _surface;
        private readonly PixelPoint _origin;

        public PipFlyer(PixelRect area, Bitmap frame)
        {
            SystemDecorations = SystemDecorations.None;
            TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
            Background = Brushes.Transparent;
            ShowInTaskbar = false; ShowActivated = false; CanResize = false; Topmost = true;
            IsHitTestVisible = false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = area.Position; Width = area.Width; Height = area.Height;
            _origin = area.Position;
            Content = _surface = new Surface(frame);
            Opened += (_, _) => { Position = area.Position; MacWindowChrome.SetWindowShadow(this, false); };
            Closed += (_, _) => frame.Dispose();
        }

        /// <summary>Il riquadro in punti dello spazio dei due schermi.</summary>
        public void MoveTo(Rect at) { _surface.At = at.Translate(new Vector(-_origin.X, -_origin.Y)); _surface.InvalidateVisual(); }

        private sealed class Surface(Bitmap frame) : Control
        {
            public Rect At;

            public override void Render(DrawingContext ctx)
            {
                using var _ = ctx.PushClip(new RoundedRect(At, 10));
                ctx.FillRectangle(Brushes.Black, At);
                var size = frame.Size;
                double k = Math.Min(At.Width / size.Width, At.Height / size.Height);
                var fit = new Rect(At.X + (At.Width - size.Width * k) / 2, At.Y + (At.Height - size.Height * k) / 2, size.Width * k, size.Height * k);
                ctx.DrawImage(frame, new Rect(size), fit);
            }
        }
    }
}
