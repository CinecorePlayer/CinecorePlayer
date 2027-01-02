using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;

namespace CinecoreMac;

/// <summary>
/// Picture in Picture del film (Beta 4.3 di Windows, rifatto sulle finestre del Mac): la stessa finestra del player
/// rimpicciolita, sempre sopra le altre, senza seconda decodifica. mpv segue come finestra figlia; con madVR / MPC-VR la
/// finestra di Wine si sposta con il comando "rect" e sale allo stesso livello con "topmost".
/// </summary>
public sealed partial class MainWindow
{
    private VideoPipControls _pipOverlay = null!;
    private (PixelPoint Pos, Size Size, WindowState State)? _beforePip;
    private (PixelPoint Pos, Size Size)? _pipBounds;
    private bool _pipPending;
    private FrameTimer? _pipMotion;
    private Action? _pipMotionEnd;
    private bool PipMoving => _pipMotionEnd != null;

    /// <summary>
    /// La finestra passa da una misura all'altra in un quarto di secondo, al ritmo dello schermo; il film la segue a ogni
    /// passo. <paramref name="done"/> gira una volta sola, anche se il movimento viene interrotto.
    /// </summary>
    private void MovePipWindow(PixelPoint toPos, Size toSize, Action done, bool film = true)
    {
        FinishPipMotion();
        if (film && Engine != "mpv" && _video.IsRunning && _videoReady) { FlyPipFrame(toPos, toSize, done); return; }
        var fromPos = Position; var fromSize = ClientSize;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        _pipMotionEnd = () => { Width = toSize.Width; Height = toSize.Height; Position = toPos; done(); SyncVideoRect(); };
        _pipMotion = new FrameTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) =>
        {
            double t = Math.Min(1, clock.Elapsed.TotalMilliseconds / 260);
            if (t >= 1 || _closing) { FinishPipMotion(); return; }
            double k = 1 - Math.Pow(1 - t, 3); // parte decisa, arriva morbida
            Width = fromSize.Width + (toSize.Width - fromSize.Width) * k;
            Height = fromSize.Height + (toSize.Height - fromSize.Height) * k;
            Position = new PixelPoint((int)Math.Round(fromPos.X + (toPos.X - fromPos.X) * k), (int)Math.Round(fromPos.Y + (toPos.Y - fromPos.Y) * k));
            SyncVideoRect();
        });
    }

    private void FinishPipMotion()
    {
        if (_pipMotionEnd is not { } end) return;
        _pipMotionEnd = null;
        _pipMotion?.Stop(); _pipMotion = null;
        end();
    }

    private void ToggleVideoPip()
    {
        if (PipMoving) return;
        if (_beforePip != null) { ExitVideoPip(animate: true); return; }
        if (_video.IsRunning && (!_videoReady || _loading.IsVisible)) { _osd.Show("Attendi il primo fotogramma", 1400); return; }
        if (_pipPending || _beforeMini != null || _miniPending || _file == null || !_video.IsRunning ||
            _probe?.HasVideo == false || _library.IsVisible || _fsTransition || !_hud.IsVisible) return;
        if (IsFullscreen || WindowState == WindowState.Maximized)
        {
            // Prima si esce dallo schermo intero, e si entra quando macOS ha finito l'animazione.
            var state = IsFullscreen ? WindowState.FullScreen : WindowState.Maximized;
            _pipPending = true;
            if (state == WindowState.FullScreen) ToggleFullscreen(); else WindowState = WindowState.Normal;
            EnterPipWhenWindowed(state, 0);
            return;
        }
        EnterVideoPip(WindowState.Normal);
    }

    private void EnterPipWhenWindowed(WindowState state, int tries) => DispatcherTimer.RunOnce(() =>
    {
        bool windowed = !IsFullscreen && WindowState == WindowState.Normal && !MacWindowChrome.IsNativeFullscreen(this) && !_fsTransition;
        if (!windowed && tries < 40 && !_closing) { EnterPipWhenWindowed(state, tries + 1); return; }
        _pipPending = false;
        if (windowed && !_closing && _videoReady && _file != null && _video.IsRunning && !_library.IsVisible) EnterVideoPip(state);
    }, TimeSpan.FromMilliseconds(tries == 0 ? 400 : 100));

    private bool _pipSizeGuarded, _pipResizing;
    private Size _pipSize;

    /// <summary>
    /// Trascinando il PiP da uno schermo all'altro macOS gli ridava di colpo una misura grande (quella di prima, o quasi).
    /// Un ridimensionamento a mano passa per le misure intermedie: il salto secco si annulla.
    /// </summary>
    private void GuardPipSize()
    {
        if (_pipSizeGuarded) return;
        _pipSizeGuarded = true;
        SizeChanged += (_, e) =>
        {
            if (_beforePip == null && _beforeMini == null || PipMoving) return;
            // macOS segna il salto come ridimensionamento dell'utente (inLiveResize): lo distingue solo la grandezza.
            bool jump = Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 200 || Math.Abs(e.NewSize.Height - e.PreviousSize.Height) > 150;
            if (_pipResizing || !jump) { _pipSize = e.NewSize; return; }
            Dispatcher.UIThread.Post(() => { if ((_beforePip != null || _beforeMini != null) && !PipMoving) { Width = _pipSize.Width; Height = _pipSize.Height; SyncVideoRect(); } });
        };
    }

    private void EnterVideoPip(WindowState state)
    {
        GuardPipSize();
        _beforePip = (Position, ClientSize, state);
        _pauseScreen.Hide();
        _hud.ResetPanels();
        _timelinePreview?.Dismiss();
        _hud.Opacity = 0;
        _hud.IsHitTestVisible = false;
        _pipOverlay.IsVisible = true;
        HideStatsForPip(true);
        MinWidth = 300; MinHeight = 170;
        // Lasciato su un altro schermo, ci torna: conta dove stava il suo centro, non dove sta ora il player.
        var screen = (_pipBounds is { } last ? Screens.ScreenFromPoint(new PixelPoint(last.Pos.X + (int)last.Size.Width / 2, last.Pos.Y + (int)last.Size.Height / 2)) : null)
            ?? Screens.ScreenFromWindow(this);
        var area = screen?.WorkingArea ?? new PixelRect(Position, new PixelSize(1000, 700));
        // Sul Mac posizione e area dello schermo sono in punti, come la misura della finestra.
        double w = Math.Min(_pipBounds?.Size.Width ?? 480, area.Width);
        double h = Math.Min(_pipBounds?.Size.Height ?? 270, area.Height);
        int x = area.Right - (int)w, y = area.Bottom - (int)h;
        var target = new PixelPoint(Math.Clamp(_pipBounds?.Pos.X ?? x - 28, area.X, Math.Max(x, area.X)),
            Math.Clamp(_pipBounds?.Pos.Y ?? y - 28, area.Y, Math.Max(y, area.Y)));
        Topmost = true;
        SetVideoTopmost(true);
        ApplyWindowButtonsAlpha();
        _pipResizing = false;
        _pipSize = new Size(w, h);
        MovePipWindow(target, _pipSize, () =>
        {
            if (_beforePip == null) return;
            _pipOverlay.Start();
            _pipOverlay.Focus();
        });
    }

    /// <summary>madVR / MPC-VR stanno in un altro processo: il livello "sempre sopra" lo deve chiedere il VideoHost.</summary>
    private void SetVideoTopmost(bool on)
    {
        if (Engine != "mpv" && _video.IsRunning) _video.Send("topmost " + (on ? "1" : "0"));
        _nextStackCheck = 0; _videoNeedsOrder = Engine != "mpv";
    }

    /// <summary>Le statistiche di madVR e MPC-VR hanno caratteri fissi: nel riquadro piccolo coprivano il film.</summary>
    private void HideStatsForPip(bool hide)
    {
        if (Engine != "mpv" && _video.IsRunning) _video.Send("pipstats " + (hide ? "1" : "0"));
    }

    private void ExitVideoPip(bool animate = false)
    {
        FinishPipMotion();
        if (_beforePip is not { } prev) return;
        HideStatsForPip(false);
        _pipOverlay.Stop();
        _pipOverlay.IsVisible = false;
        if (WindowState == WindowState.Normal) _pipBounds = (Position, ClientSize);
        Topmost = false;
        SetVideoTopmost(false);
        _beforePip = null;
        void Restored()
        {
            // Prima la misura, poi i minimi della finestra normale (come per il mini player).
            Width = Math.Max(prev.Size.Width, WindowMinWidth);
            Height = Math.Max(prev.Size.Height, WindowMinHeight);
            Position = prev.Pos;
            MinWidth = WindowMinWidth; MinHeight = WindowMinHeight;
            ApplyWindowButtonsAlpha();
            _hud.Opacity = 1;
            _hud.IsHitTestVisible = true;
            _hud.Poke();
            _hud.Focus();
            if (prev.State != WindowState.Normal && !_closing && !_library.IsVisible && _file != null)
                DispatcherTimer.RunOnce(() =>
                {
                    if (_beforePip != null || _closing || IsFullscreen) return;
                    if (prev.State == WindowState.FullScreen) ToggleFullscreen(); else WindowState = prev.State;
                }, TimeSpan.FromMilliseconds(150));
        }
        if (animate && !_closing) MovePipWindow(prev.Pos, new Size(Math.Max(prev.Size.Width, WindowMinWidth), Math.Max(prev.Size.Height, WindowMinHeight)), Restored);
        else Restored();
    }

    // Il motore resta dietro la stessa finestra, senza una seconda decodifica.
    private sealed class VideoPipControls : Control
    {
        private readonly MainWindow host;
        private readonly DispatcherTimer timer;
        private long until;
        private bool shown;
        private IPointer? seeking;
        private double preview;
        private bool volumeDrag;
        // Come un player in piccolo: uscita e chiusura in alto a destra, riproduzione al centro, in basso tempo, barra e
        // volume sulla stessa riga e con gli stessi margini. Disegno e clic usano questi riquadri.
        private const double Edge = 18, Hit = 36;
        private double StepX => Math.Clamp(Bounds.Width * .17, 58, 92);
        private double RowY => Bounds.Height - 26;
        private double TimeW => host._hud.Duration >= 3600 ? 52 : 38;
        // Volume: solo l'icona; passandoci sopra il cursore si apre in verticale e la riga di tempo e barra resta ferma.
        private double VolumeHeight => Math.Clamp(Bounds.Height - 190, 44, 84);
        private double VolumeBottom => MuteBox.Top - 8;
        private Rect VolumeBox => new(MuteBox.Center.X - 14, VolumeBottom - VolumeHeight - 8, 28, VolumeHeight + 16);
        private bool volumeOpen;
        private long volumeAt = -1000;
        private double VolumeExpand
        {
            get
            {
                double t = Math.Clamp((Environment.TickCount64 - volumeAt) / 160.0, 0, 1), e = 1 - Math.Pow(1 - t, 3);
                return volumeOpen ? e : 1 - e;
            }
        }
        private bool VolumeReady => VolumeExpand > .5;
        private void HoverVolume(Point p)
        {
            var zone = (volumeOpen ? MuteBox.Union(VolumeBox) : MuteBox).Inflate(new Thickness(8, 8));
            bool open = shown && zone.Contains(p) || seeking != null && volumeDrag;
            if (open == volumeOpen) return;
            double now = VolumeExpand;
            volumeOpen = open;
            volumeAt = Environment.TickCount64 - (long)(160 * (open ? 1 - Math.Cbrt(1 - now) : 1 - Math.Cbrt(now)));
            AnimateVolume();
        }
        internal void TestVolume() { Wake(); _at = MuteBox.Center; HoverVolume(_at); }
        private void AnimateVolume()
        {
            InvalidateVisual();
            if (Environment.TickCount64 - volumeAt < 190) TopLevel.GetTopLevel(this)?.RequestAnimationFrame(_ => AnimateVolume());
        }
        private Rect Box(double x, double y, double size = Hit) => new(x - size / 2, y - size / 2, size, size);
        private Rect CloseBox => Box(Bounds.Width - Edge - 8, Edge + 8);
        private Rect PipBox => Box(Bounds.Width - Edge - 8 - Hit, Edge + 8);
        private Rect PlayBox => Box(Bounds.Width / 2, Bounds.Height / 2, 56);
        private Rect BackBox => Box(Bounds.Width / 2 - StepX, Bounds.Height / 2, 48);
        private Rect ForwardBox => Box(Bounds.Width / 2 + StepX, Bounds.Height / 2, 48);
        private Rect MuteBox => Box(Bounds.Width - Edge - 8, RowY, 30);
        private double SeekLeft => Edge + TimeW + 10;
        private double SeekRight => MuteBox.Left - 8 - TimeW - 10;
        private void Scrub(Point p)
        {
            if (volumeDrag) host.SetFilmVolume((float)Math.Clamp((VolumeBottom-p.Y)/VolumeHeight,0,1));
            else preview = Math.Clamp((p.X-SeekLeft)/Math.Max(1,SeekRight-SeekLeft),0,1);
            Wake();
        }
        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            if (seeking != e.Pointer) return;
            Scrub(e.GetPosition(this));
            bool seek = !volumeDrag;
            seeking = null;
            e.Pointer.Capture(null);
            HoverVolume(e.GetPosition(this));
            if (seek) host.SeekTo(host._hud.Duration*preview);
            e.Handled = true;
        }
        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            seeking = null;
            base.OnPointerCaptureLost(e);
        }
        public VideoPipControls(MainWindow owner)
        {
            host = owner;
            IsVisible = false;
            timer = new DispatcherTimer(TimeSpan.FromMilliseconds(125), DispatcherPriority.Background, (_,_) =>
            {
                if (host._closing) { Stop(); return; }
                // Il video che riparte (preset piu' leggero, cambio di motore) non e' un film chiuso: si aspetta il caricamento.
                if (!host._video.IsRunning && !host._loading.IsVisible || host._library.IsVisible || host._settings.IsOpen || host._hdr.IsOpen ||
                    host.WindowState is WindowState.Maximized || host.IsFullscreen) { host.ExitVideoPip(); return; }
                host.SyncVideoRect();
                if (shown) { shown = seeking != null || Environment.TickCount64 < until; InvalidateVisual(); }
            });
            timer.Stop();
        }
        public void Start() { Wake(); timer.Start(); }
        public void Conceal() { shown = false; until = 0; InvalidateVisual(); }
        public void Stop() { timer.Stop(); seeking?.Capture(null); seeking=null; }
        private void Wake() { until = Environment.TickCount64+2400; shown = true; InvalidateVisual(); }
        protected override void OnPointerMoved(PointerEventArgs e) { base.OnPointerMoved(e); _at = e.GetPosition(this); if (seeking == e.Pointer) Scrub(_at); else Wake(); HoverVolume(_at); }
        protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); _at = new(-1, -1); HoverVolume(_at); }
        private Point _at = new(-1, -1);
        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            var p = e.GetPosition(this);
            double w = Bounds.Width, h = Bounds.Height;
            bool visible = shown;
            Wake();
            if (p.X < 6 || p.X > w-6 || p.Y < 6 || p.Y > h-6)
            {
                var edge = p.X < 16 ? p.Y < 16 ? WindowEdge.NorthWest : p.Y > h-16 ? WindowEdge.SouthWest : WindowEdge.West :
                    p.X > w-16 ? p.Y < 16 ? WindowEdge.NorthEast : p.Y > h-16 ? WindowEdge.SouthEast : WindowEdge.East :
                    p.Y < 6 ? WindowEdge.North : WindowEdge.South;
                host._pipResizing = true; host.BeginResizeDrag(edge,e);
            }
            else if (visible && CloseBox.Contains(p)) host.CloseFile();
            else if (visible && PipBox.Contains(p)) host.ExitVideoPip(animate: true);
            else if (visible && PlayBox.Contains(p)) host.TogglePlay();
            else if (visible && BackBox.Contains(p)) host.SeekTo(Math.Max(0, host._hud.Position - 10));
            else if (visible && ForwardBox.Contains(p)) host.SeekTo(host._hud.Position + 10);
            else if (visible && MuteBox.Contains(p)) host.ToggleFilmMute();
            else if (visible && VolumeReady && VolumeBox.Contains(p))
            { volumeDrag=true; seeking=e.Pointer; e.Pointer.Capture(this); Scrub(p); }
            else if (visible && Math.Abs(p.Y-RowY)<=14 && host._hud.Duration>0 && p.X>=SeekLeft-6 && p.X<=SeekRight+6)
            { volumeDrag=false; seeking=e.Pointer; e.Pointer.Capture(this); Scrub(p); }
            else if (e.ClickCount == 2) host.ExitVideoPip(animate: true);
            else { host._pipResizing = false; host.BeginMoveDrag(e); }
        }
        public override void Render(DrawingContext dc)
        {
            double w = Bounds.Width, h = Bounds.Height;
            if (w<80 || h<80) return;
            dc.FillRectangle(new SolidColorBrush(Color.FromArgb(1,0,0,0)),new Rect(Bounds.Size));
            if (!shown) return;
            var vignette=Vignette.Get(Vignette.Kind.Normal,new PixelSize(640,360),InvalidateVisual);
            if(vignette!=null) dc.DrawImage(vignette,new Rect(Bounds.Size));
            // Ombra dietro i tre tasti al centro e fascia scura in basso, sotto tempo e barra.
            OsdView.DrawShade(dc, Bounds.Size, new Point(w / 2, h / 2), 74, .8, (StepX + 70) / 74);
            dc.FillRectangle(new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.FromArgb(0, 0, 0, 0), 0), new GradientStop(Color.FromArgb(170, 0, 0, 0), 1) },
            }, new Rect(0, h - 84, w, 84));
            // Al passaggio il tasto diventa pieno e cresce appena; a riposo e' piu' tenue.
            bool Hot(Rect box) => box.Contains(_at);
            Color Ink(Rect box) => Color.FromArgb((byte)(Hot(box) ? 255 : 175), 255, 255, 255);
            void Icon(Rect box, string name, double size) { if (Hot(box)) size *= 1.16; WinSymbol.Draw(dc, new Rect(box.Center.X - size / 2, box.Center.Y - size / 2, size, size), name, Ink(box)); }
            void Step(Rect box, string text)
            {
                var label = UiText.Get(text, Typeface.Default, Hot(box) ? 18.5 : 16, Ink(box));
                dc.DrawText(label, new Point(box.Center.X - label.WidthIncludingTrailingWhitespace / 2, box.Center.Y - label.Height / 2));
            }
            Icon(PipBox, "pip", 19);
            var x = CloseBox; double arm = Hot(x) ? 7 : 6; var cross = new Pen(new SolidColorBrush(Ink(x)), 1.8, lineCap: PenLineCap.Round);
            dc.DrawLine(cross, x.Center + new Vector(-arm, -arm), x.Center + new Vector(arm, arm));
            dc.DrawLine(cross, x.Center + new Vector(arm, -arm), x.Center + new Vector(-arm, arm));
            Step(BackBox, "−10"); Step(ForwardBox, "+10");
            Icon(PlayBox, host._hud.IsPlaying ? "pause" : "play", 32);

            double duration = host._hud.Duration, f = duration > 0 ? Math.Clamp(host._hud.ShownPosition / duration, 0, 1) : 0;
            if (seeking != null && !volumeDrag) f = preview;
            void Stamp(double sec, double left, bool right)
            {
                var t = TimeSpan.FromSeconds(Math.Max(0, Math.Floor(sec)));
                var time = UiText.Get(t.ToString(duration >= 3600 ? @"h\:mm\:ss" : @"m\:ss"), Typeface.Default, 12, Colors.White);
                dc.DrawText(time, new Point(right ? left + TimeW - time.Width : left, RowY - time.Height / 2));
            }
            Stamp(seeking != null && !volumeDrag ? f * duration : host._hud.ShownPosition, Edge, false);
            Stamp(duration, SeekRight + 10, true);
            void Track(double left, double right, double at)
            {
                double head = left + (right - left) * at;
                bool hot = seeking != null && !volumeDrag || Math.Abs(_at.Y - RowY) <= 14 && _at.X >= left - 6 && _at.X <= right + 6;
                double thick = hot ? 5 : 3;
                dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(85, 255, 255, 255)), thick, lineCap: PenLineCap.Round), new Point(left, RowY), new Point(right, RowY));
                dc.DrawLine(new Pen(Brushes.White, thick, lineCap: PenLineCap.Round), new Point(left, RowY), new Point(head, RowY));
                dc.DrawEllipse(Brushes.White, null, new Point(head, RowY), hot ? 6 : 4, hot ? 6 : 4);
            }
            if (SeekRight > SeekLeft + 10) Track(SeekLeft, SeekRight, f);
            Icon(MuteBox, host._hud.IsMuted ? "mute" : "volume", 18);
            double volume = VolumeExpand;
            if (volume > .01)
                using (dc.PushOpacity(volume))
                {
                    double vx = MuteBox.Center.X, bottom = VolumeBottom, top = bottom - VolumeHeight * volume;
                    double head = bottom - (bottom - top) * (host._hud.IsMuted ? 0 : Math.Clamp(host._hud.Volume, 0, 1));
                    OsdView.DrawShade(dc, Bounds.Size, new Point(vx, (top + bottom) / 2), VolumeHeight * .75, .7, .5);
                    dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(85, 255, 255, 255)), 3, lineCap: PenLineCap.Round), new Point(vx, bottom), new Point(vx, top));
                    dc.DrawLine(new Pen(Brushes.White, 3, lineCap: PenLineCap.Round), new Point(vx, bottom), new Point(vx, head));
                    dc.DrawEllipse(Brushes.White, null, new Point(vx, head), 4, 4);
                }
        }
    }
}
