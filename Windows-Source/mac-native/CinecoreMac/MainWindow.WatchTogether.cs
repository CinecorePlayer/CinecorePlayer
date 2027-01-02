using System;
using System.Diagnostics;
using System.IO;
using Avalonia.Threading;
using CinecoreMac.WatchTogether;

namespace CinecoreMac;

/// <summary>
/// [NOI, 2026-11-26] Guarda insieme: due amici lontani guardano lo stesso film, ognuno dal suo file, collegati
/// direttamente (WatchSession) e tenuti allineati (WatchSync). Qui solo l'aggancio al player.
/// </summary>
public sealed partial class MainWindow
{
    private readonly WatchTogetherView _watch = new();
    private WatchSync? _watchSync;
    private WatchSession? _watchSyncSession;
    private DispatcherTimer? _watchTimer;
    private static readonly Stopwatch WatchClock = Stopwatch.StartNew();
    private static double WatchNow => WatchClock.Elapsed.TotalSeconds;
    private double _lastPosAt;

    /// <summary>Il player visto dalla sincronia: la posizione e lo stato sono quelli della barra.</summary>
    private sealed class WatchPlayer : IWatchPlayer
    {
        private readonly MainWindow _w;
        public WatchPlayer(MainWindow w) => _w = w;
        public bool HasFilm => _w._video.IsRunning && _w._file != null && _w._video.ActiveDvdNav is not { InMenu: true };
        // Il motore manda la posizione 4 volte al secondo: in mezzo la si stima, se no lo scarto misurato ballerebbe di 0,25 s.
        public double Position
        {
            get
            {
                double p = _w._hud.Position;
                if (_w._hud.IsPlaying && p == _w._lastKnownPos) p += Math.Clamp(WatchNow - _w._lastPosAt, 0, 0.3);
                return p;
            }
        }
        public bool Playing => _w._hud.IsPlaying;
        public void Play()
        {
            if (_w.ScanActive) _w.StopScan();
            if (_w._hud.IsPlaying) return;
            _w._video.Play(); _w._hud.IsPlaying = true; _w.UpdatePauseScreen();
        }
        public void Pause()
        {
            if (!_w._hud.IsPlaying) return;
            _w._video.Pause(); _w._hud.IsPlaying = false; _w.UpdatePauseScreen();
        }
        public void Seek(double seconds) => _w.SeekTo(seconds);
        public bool SetSpeed(double speed) => _w._video.SetSpeed(speed);
    }

    private void InitWatchTogether()
    {
        _watch.Closed += () => { if (_library.IsVisible) _library.Focus(); else _hud.Focus(); };
        _watch.SessionReady += AttachWatchSession;
    }

    private void OpenWatchTogether()
    {
        string name = _titleOverride is { Length: > 0 } t ? t : _file != null ? Path.GetFileNameWithoutExtension(_file) : "";
        _watch.Open(_hud.Duration, name);
    }

    private MenuEntry WatchTogetherMenuEntry(bool enabled)
    {
        bool on = _watch.IsConnected;
        return new MenuEntry("Guarda insieme…", "link", OpenWatchTogether) { Enabled = enabled || on, Checked = on };
    }

    private void AttachWatchSession(WatchSession session)
    {
        session.PhaseChanged += (phase, note) => Dispatcher.UIThread.Post(() => OnWatchPhase(session, phase, note));
        session.Message += text => Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(_watchSyncSession, session)) _watchSync?.Receive(text, WatchNow);
        });
    }

    private void OnWatchPhase(WatchSession session, WatchPhase phase, string note)
    {
        if (_closing) return;
        string other = session.Other?.PeerName is { Length: > 0 } n ? n : "l'amico";
        switch (phase)
        {
            case WatchPhase.Connected:
                if (!ReferenceEquals(_watchSyncSession, session))
                {
                    StopWatchSync();
                    var sync = new WatchSync(new WatchPlayer(this), session.IsInviter, other) { OneWay = () => session.Rtt / 2 };
                    sync.Outgoing += session.SendReliable;
                    sync.OutgoingState += session.Send;
                    sync.Notice += text => _osd.Show(text, 2200);
                    _watchSync = sync; _watchSyncSession = session;
                    _watchTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => _watchSync?.Tick(WatchNow));
                    _watchTimer.Start();
                    sync.Connected(WatchNow);
                    _osd.Show("Guarda insieme: collegati con " + other, 3000);
                }
                else _osd.Show("Guarda insieme: di nuovo collegati", 2200);
                break;
            case WatchPhase.Reconnecting:
                _osd.Show("Guarda insieme: collegamento interrotto, riprovo…", 3000);
                break;
            case WatchPhase.Failed:
            case WatchPhase.Closed:
                if (ReferenceEquals(_watchSyncSession, session))
                {
                    StopWatchSync();
                    _osd.Show(note.Length > 0 ? note : "Guarda insieme: scollegati", 3000);
                }
                break;
        }
    }

    private void StopWatchSync()
    {
        _watchTimer?.Stop();
        _watchSync?.Stop();
        _watchSync = null; _watchSyncSession = null;
    }

    /// <summary>Alla chiusura della finestra: si avvisa l'amico.</summary>
    private void CloseWatchTogether()
    {
        StopWatchSync();
        _watch.EndSession();
    }

    // ------------------------------------------------------------------ prove automatiche (CINECORE_QA_SCRIPT)
    // Due istanze sullo stesso computer si scambiano i codici attraverso dei file, come farebbero due amici in chat.

    private void QaWatch(string action, string argument)
    {
        void WaitFor(Func<bool> ready, Action then, int tries = 200)
        {
            if (ready()) { then(); return; }
            if (tries <= 0) { Console.Error.WriteLine("[qa] watch: tempo scaduto (" + action + ")"); return; }
            DispatcherTimer.RunOnce(() => WaitFor(ready, then, tries - 1), TimeSpan.FromMilliseconds(100));
        }
        switch (action)
        {
            case "watch-invite":
                OpenWatchTogether(); _watch.TestPrimary();
                WaitFor(() => _watch.Session is { MyCode.Length: > 0 }, () =>
                {
                    File.WriteAllText(argument, _watch.Session!.MyCode);
                    Console.Error.WriteLine($"[qa] watch invito scritto ({_watch.Session.MyCode.Length} caratteri) passo={_watch.TestStep}");
                });
                break;
            case "watch-join":
                OpenWatchTogether(); _watch.TestSecondary();
                WaitFor(() => File.Exists(argument), () =>
                {
                    _watch.TestType(File.ReadAllText(argument)); _watch.TestPrimary();
                    WaitFor(() => _watch.Session is { MyCode.Length: > 0 }, () =>
                    {
                        File.WriteAllText(argument + ".risposta", _watch.Session!.MyCode);
                        Console.Error.WriteLine($"[qa] watch risposta scritta passo={_watch.TestStep}");
                    });
                }, 600);
                break;
            case "watch-answer":
                WaitFor(() => File.Exists(argument), () => { _watch.TestType(File.ReadAllText(argument)); _watch.TestPrimary(); Console.Error.WriteLine($"[qa] watch risposta incollata passo={_watch.TestStep}"); }, 600);
                break;
            case "watch-state":
                var s = _watch.Session;
                Console.Error.WriteLine(System.FormattableString.Invariant(
                    $"[qa] watch fase={s?.Phase.ToString() ?? "-"} passo={_watch.TestStep} via={s?.PeerEndpoint} rtt={(s?.Rtt ?? 0) * 1000:0.0}ms pos={_hud.Position:0.000} play={_hud.IsPlaying} scarto={_watchSync?.LastDrift ?? 0:0.000} velocita={_watchSync?.Speed ?? 1:0.000} ora={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}"));
                break;
            case "watch-close": _watch.EndSession(); break;
            case "watch-shot": OpenWatchTogether(); break;
        }
    }
}
