using System;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Threading;

namespace CinecoreMac;

/// <summary>
/// Il timer delle animazioni: si usa come DispatcherTimer, ma i passi brevi (fino a 20 ms) seguono i fotogrammi dello
/// schermo. Con un timer da 16 ms su un monitor a 165 Hz un passo durava due fotogrammi e il successivo tre: il movimento
/// sembrava a scatti anche se il programma non perdeva un colpo.
/// </summary>
internal sealed class FrameTimer
{
    /// <summary>La finestra che da' il ritmo (il player).</summary>
    public static TopLevel? Host;

    private readonly EventHandler _tick;
    // Fa da riserva: a finestra ridotta a icona i fotogrammi non arrivano e un'animazione resterebbe a meta'.
    private readonly DispatcherTimer _timer;
    private TimeSpan _interval;
    private bool _enabled, _pending;
    private long _last = -1;

    public FrameTimer(TimeSpan interval, DispatcherPriority priority, EventHandler tick)
    {
        _interval = interval; _tick = tick;
        _timer = new DispatcherTimer(priority);
        _timer.Tick += (_, _) => OnTimer();
        Start();
    }

    private bool Paced => _interval.TotalMilliseconds <= 20 && Host is { IsVisible: true };

    public bool IsEnabled => _enabled;

    public TimeSpan Interval
    {
        get => _interval;
        set { if (_interval == value) return; _interval = value; if (_enabled) Arm(); }
    }

    /// <summary>Quanti passi da 1/60 di secondo vale questo giro (1 a 60 Hz, circa 0,36 a 165 Hz).</summary>
    public double Steps { get; private set; } = 1;

    /// <summary>La quota <paramref name="k"/> di un avvicinamento pensata per 60 passi al secondo, per la durata vera del passo.</summary>
    public double Ease(double k) => 1 - Math.Pow(1 - k, Steps);

    public void Start()
    {
        if (_enabled) return;
        _enabled = true; _last = -1;
        Arm();
    }

    public void Stop() { _enabled = false; _timer.Stop(); }

    private void Arm()
    {
        _timer.Stop();
        _timer.Interval = Paced ? TimeSpan.FromMilliseconds(120) : _interval;
        _timer.Start();
        if (Paced) Request();
    }

    private void Request()
    {
        if (_pending || Host is not { } host) return;
        _pending = true;
        host.RequestAnimationFrame(_ =>
        {
            _pending = false;
            if (!_enabled || !Paced) return;
            Fire();
            if (_enabled && Paced) Request();
        });
    }

    private void OnTimer()
    {
        if (!_enabled) return;
        if (Paced && _last >= 0 && Stopwatch.GetElapsedTime(_last).TotalMilliseconds < 100) return;
        Fire();
        if (_enabled && Paced) Request();
    }

    private void Fire()
    {
        long now = Stopwatch.GetTimestamp();
        double ms = _last < 0 ? 1000 / 60.0 : Stopwatch.GetElapsedTime(_last, now).TotalMilliseconds;
        _last = now;
        Steps = Math.Clamp(ms / (1000 / 60.0), .05, 4);
        if (Stats) Count(ms);
        _tick(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------------ misure per le prove (CINECORE_QA_FRAMES=1)
    private static readonly bool Stats = Environment.GetEnvironmentVariable("CINECORE_QA_FRAMES") == "1";
    private static int _n, _late; private static double _sum, _max; private static long _since;
    private static void Count(double ms)
    {
        if (ms > 200) return;
        _n++; _sum += ms; _max = Math.Max(_max, ms); if (ms > 20) _late++;
        if (Stopwatch.GetElapsedTime(_since).TotalMilliseconds < 1000) return;
        Console.Error.WriteLine($"[fotogrammi] {_n}, medio {_sum / _n:0.0} ms, peggiore {_max:0.0} ms, oltre 20 ms: {_late}");
        _n = _late = 0; _sum = _max = 0; _since = Stopwatch.GetTimestamp();
    }
}
