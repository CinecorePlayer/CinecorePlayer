using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;

namespace CinecoreMac;

public sealed partial class MainWindow
{
    private VideoPipControls _pipOverlay = null!;
    private (PixelPoint Pos, Size Size, WindowState State, bool Top, SystemDecorations Chrome)? _beforePip;
    private (PixelPoint Pos, Size Size)? _pipBounds;
    private bool _pipPending;
    private IntPtr _pipVideo;
    private IntPtr PipWindow()
    {
        if (_video.PipSurface != IntPtr.Zero) return _video.PipSurface;
        int pid = _video.ProcessId;
        if (pid <= 0) return IntPtr.Zero;
        if (_pipVideo != IntPtr.Zero && WinNative.GetWindowThreadProcessId(_pipVideo, out var owner) != 0 && owner == pid) return _pipVideo;
        return _pipVideo = WinNative.TopWindowOf(pid, "Cinecore Video");
    }

    // Segue le coordinate fisiche del client anche nel ciclo modale di spostamento di Windows.
    private void FollowPip()
    {
        if (_closing || !_videoReady || _beforePip == null || _morphHideVideo) return;
        var main = WinNative.Handle(this);
        if (main == IntPtr.Zero || WinNative.IsIconic(main)) return;
        var video = PipWindow();
        if (video == IntPtr.Zero) return;
        var r = WinNative.ClientScreenRect(main);
        if (r.Width < 1 || r.Height < 1) return;
        if (WinNative.GetWindowRect(video,out var now) && now.Left==r.Left && now.Top==r.Top &&
            now.Width==r.Width && now.Height==r.Height && WinVideoStack.IsDirectlyBelow(this,video)) return;
        uint flags = WinNative.SWP_NOACTIVATE | WinNative.SWP_NOOWNERZORDER;
        if (_video.PipSurface == IntPtr.Zero) flags |= WinNative.SWP_ASYNCWINDOWPOS;
        WinNative.SetWindowPos(video,main,r.Left,r.Top,r.Width,r.Height,flags);
    }


    /// <summary>Le statistiche di madVR, MPC-VR e mpv hanno caratteri fissi: nel riquadro piccolo coprivano il film.</summary>
    private bool _pipHidStats;
    private void HideStatsForPip(bool hide)
    {
        if (Engine != "mpv") { if (_video.IsRunning) _video.Send("pipstats " + (hide ? "1" : "0")); return; }
        if (hide && _mpvStatsPanel.IsVisible) { _pipHidStats = true; ShowMpvStats(false); }
        else if (!hide && _pipHidStats) { _pipHidStats = false; if (_video.IsRunning) ShowMpvStats(true); }
    }

    /// <summary>L'area occupata dalla finestra del video, come in VideoRect: con la finestra normale comprende la barra del titolo.</summary>
    private PixelRect FilmArea() => _beforePip != null || WindowState == WindowState.FullScreen ? ClientRectOf(this) : PlayerRect();

    private async void LeaveVideoPipAnimated()
    {
        if (_beforePip is not { } prev || _morphing || _pipPending) return;
        _pipPending = true;
        try
        {
            _pipOverlay.Conceal();
            await WaitFrames(2);
            await MorphAsync(FilmArea(), 0, async () =>
            {
                ExitVideoPip();
                if (prev.State != WindowState.Normal) await Task.Delay(200);
            }, () => FilmArea(), 0, hideVideo: true, setup: zoom => zoom.KeepAspect = true, film: CaptureFilm);
        }
        finally { _pipPending = false; }
    }

    private async void ToggleVideoPip()
    {
        if (_beforePip != null) { LeaveVideoPipAnimated(); return; }
        if (_video.IsRunning && (!_videoReady || _loading.IsVisible))
        {
            _osd.Show("Attendi il primo fotogramma", 1400);
            return;
        }
        if (_pipPending || _morphing || _beforeMini != null || _file == null || !_video.IsRunning ||
            _probe?.HasVideo == false || _library.IsVisible || _fsTransition || !_hud.IsVisible) return;
        var state = WindowState;
        void Enter()
        {
            if (_closing || !_videoReady || _file == null || !_video.IsRunning || _library.IsVisible || WindowState != WindowState.Normal) return;
            _beforePip = (Position, ClientSize, state, Topmost, SystemDecorations);
            _pauseScreen.Hide();
            _hud.ResetPanels();
            _timelinePreview?.Dismiss();
            _hud.Opacity = 0;
            _pipOverlay.IsVisible = true;
            MinWidth = 300; MinHeight = 170;
            SystemDecorations = SystemDecorations.None;
            var area = Screens.ScreenFromWindow(this)?.WorkingArea ?? new PixelRect(Position, new PixelSize(1000,700));
            double scale = RenderScaling;
            Width = Math.Min(_pipBounds?.Size.Width ?? 480, area.Width / scale);
            Height = Math.Min(_pipBounds?.Size.Height ?? 270, area.Height / scale);
            int x = area.Right - (int)(Width * scale), y = area.Bottom - (int)(Height * scale);
            Position = new PixelPoint(Math.Clamp(_pipBounds?.Pos.X ?? x-28, area.X, Math.Max(x,area.X)),
                Math.Clamp(_pipBounds?.Pos.Y ?? y-28, area.Y, Math.Max(y,area.Y)));
            Topmost = true;
            _pipOverlay.Start();
            ApplyWindowButtonsAlpha();
        }
        // Come il mini player della musica: la foto del film vola nell'angolo mentre sotto la finestra cambia davvero.
        _pipPending = true;
        try
        {
            _hud.Opacity = 0; // i comandi non volano insieme al film
            HideStatsForPip(true);
            await Task.Delay(90); // un fotogramma nuovo del motore, gia' senza statistiche (madVR ne ha mezzo secondo in coda: li' restano nel volo)
            await MorphAsync(FilmArea(), 0, async () =>
            {
                if (state != WindowState.Normal) { WindowState = WindowState.Normal; await Task.Delay(250); }
                Enter();
            }, () => FilmArea(), 0, hideVideo: true, setup: zoom => zoom.KeepAspect = true, film: CaptureFilm);
            if (_beforePip == null) { _hud.Opacity = 1; HideStatsForPip(false); }
            else { FollowPip(); _pipOverlay.Start(); }
        }
        finally { _pipPending = false; }
    }

    private void ExitVideoPip()
    {
        if (_beforePip is not { } prev) return;
        HideStatsForPip(false);
        _pipOverlay.Stop();
        _pipOverlay.IsVisible = false;
        _hud.Opacity = 1;
        if (WindowState == WindowState.Normal) _pipBounds = (Position, ClientSize);
        Topmost = prev.Top;
        WindowState = WindowState.Normal;
        SystemDecorations = prev.Chrome;
        Width = Math.Max(prev.Size.Width, WindowMinWidth);
        Height = Math.Max(prev.Size.Height, WindowMinHeight);
        Position = prev.Pos;
        MinWidth = WindowMinWidth; MinHeight = WindowMinHeight;
        _beforePip = null;
        if (prev.State != WindowState.Normal) WindowState = prev.State;
        ApplyWindowButtonsAlpha();
        _hud.Poke();
        _hud.Focus();
    }

    // Il renderer rimane sotto lo stesso HWND, senza una seconda decodifica.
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
                if (!host._video.IsRunning || host._library.IsVisible || host._settings.IsOpen || host._hdr.IsOpen ||
                    host.WindowState is WindowState.Maximized or WindowState.FullScreen) { host.ExitVideoPip(); return; }
                host.FollowPip();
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
                host.BeginResizeDrag(edge,e);
            }
            else if (visible && CloseBox.Contains(p)) host.CloseFile();
            else if (visible && PipBox.Contains(p)) host.LeaveVideoPipAnimated();
            else if (visible && PlayBox.Contains(p)) host.TogglePlay();
            else if (visible && BackBox.Contains(p)) host.SeekTo(Math.Max(0, host._hud.Position - 10));
            else if (visible && ForwardBox.Contains(p)) host.SeekTo(host._hud.Position + 10);
            else if (visible && MuteBox.Contains(p)) host.ToggleFilmMute();
            else if (visible && VolumeReady && VolumeBox.Contains(p))
            { volumeDrag=true; seeking=e.Pointer; e.Pointer.Capture(this); Scrub(p); }
            else if (visible && Math.Abs(p.Y-RowY)<=14 && host._hud.Duration>0 && p.X>=SeekLeft-6 && p.X<=SeekRight+6)
            { volumeDrag=false; seeking=e.Pointer; e.Pointer.Capture(this); Scrub(p); }
            else if (e.ClickCount == 2) host.LeaveVideoPipAnimated();
            else { host.BeginMoveDrag(e); host.FollowPip(); }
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
