using System;
using System.Globalization;

namespace CinecoreMac.WatchTogether;

/// <summary>Quello che serve del player: lo legge e lo comanda WatchSync (sempre sul thread della UI).</summary>
internal interface IWatchPlayer
{
    bool HasFilm { get; }
    double Position { get; }
    bool Playing { get; }
    void Play();
    void Pause();
    void Seek(double seconds);
    /// <summary>Velocita' (1 = normale) per recuperare piccoli scarti senza salti; falso se il motore non la sa cambiare.</summary>
    bool SetSpeed(double speed);
}

/// <summary>
/// Guarda insieme, la sincronia. Ognuno ha il suo film sul computer: passano solo i comandi.
///
///  - Chiunque mette in pausa, fa ripartire o salta: lo si scopre guardando il player (vale per tastiera, mouse,
///    telecomando, capitoli...) e lo si manda all'altro, che fa lo stesso. Vince l'ultimo che ha toccato.
///  - Chi ha invitato fa da orologio: manda la sua posizione ogni secondo e l'amico la insegue. Scarti piccoli
///    (oltre ~0,1 s) si recuperano accelerando o rallentando del 2-5%, che non si sente; scarti grandi (oltre 2 s,
///    per esempio un caricamento lento) con un salto.
///  - Il ritardo di rete si misura di continuo e si mette in conto: chi riceve "e' a 10:00" sa che ormai e' a 10:00
///    piu' mezzo giro di rete.
/// </summary>
internal sealed class WatchSync
{
    public event Action<string>? Notice;    // messaggio breve per lo schermo ("Marco ha messo in pausa")
    public event Action<string>? Outgoing;  // da mandare all'altro come messaggio affidabile
    public event Action<string>? OutgoingState; // da mandare come messaggio semplice (stato di ogni secondo)

    private readonly IWatchPlayer _player;
    private readonly bool _leader;
    private readonly string _otherName;
    private Func<double> _oneWay = () => 0;

    private double _lastPos = double.NaN, _lastTick;
    private bool _lastPlaying;
    private double _quietUntil;       // dopo un comando arrivato dall'altro: i cambi del player non sono nostri
    private double _lastAction;       // ultimo play/pausa/salto (nostro o suo): la correzione aspetta un attimo
    private double _lastStateSent;
    private double _speed = 1;
    private bool _speedWorks = true;
    // Quanto il motore resta indietro dopo un salto in riproduzione (ripartenza, primo fotogramma): si impara e si salta
    // avanti di altrettanto. Parte da 0,15 s; si misura 3 s dopo ogni salto.
    private double _seekLead = 0.15, _leadCheckAt = -1;

    // Ultimo stato del capo: posizione stimata nel momento in cui e' arrivato.
    private double _leaderPos = double.NaN, _leaderAt;
    private bool _leaderPlaying;
    private double _mismatchSince = -1;

    public double LastDrift { get; private set; }
    public double Speed => _speed;

    public WatchSync(IWatchPlayer player, bool leader, string otherName)
    {
        _player = player; _leader = leader; _otherName = otherName.Length > 0 ? otherName : "L'amico";
    }

    /// <summary>Mezzo giro di rete in secondi (dalla misura del collegamento).</summary>
    public Func<double> OneWay { set => _oneWay = value; }

    private static string F(double v) => v.ToString("0.000", CultureInfo.InvariantCulture);

    /// <summary>Appena collegati: il capo dice dove si e', l'amico si allinea.</summary>
    public void Connected(double now)
    {
        _lastAction = now;
        if (_leader && _player.HasFilm) Outgoing?.Invoke($"act sync {F(_player.Position)} {(_player.Playing ? 1 : 0)}");
    }

    /// <summary>Ogni ~250 ms, sul thread della UI.</summary>
    public void Tick(double now)
    {
        if (!_player.HasFilm) { _lastPos = double.NaN; return; }
        double pos = _player.Position;
        bool playing = _player.Playing;
        if (!double.IsNaN(_lastPos) && now >= _quietUntil)
        {
            double dt = now - _lastTick;
            double expected = _lastPos + (_lastPlaying ? dt * _speed : 0);
            bool jumped = Math.Abs(pos - expected) > 1.6 + dt;
            if (playing != _lastPlaying && !jumped)
            {
                _lastAction = now;
                Outgoing?.Invoke($"act {(playing ? "play" : "pause")} {F(pos)} {(playing ? 1 : 0)}");
            }
            else if (jumped)
            {
                _lastAction = now;
                Outgoing?.Invoke($"act seek {F(pos)} {(playing ? 1 : 0)}");
            }
        }
        _lastPos = pos; _lastPlaying = playing; _lastTick = now;

        if (now - _lastStateSent >= 1.0)
        {
            _lastStateSent = now;
            OutgoingState?.Invoke($"state {F(pos)} {(playing ? 1 : 0)}");
        }
        if (!_leader) Follow(now, pos, playing);
    }

    private void Follow(double now, double pos, bool playing)
    {
        if (double.IsNaN(_leaderPos) || now - _leaderAt > 4 || now < _quietUntil || now - _lastAction < 2.5) { SetSpeed(1); return; }
        double target = _leaderPos + (_leaderPlaying ? now - _leaderAt : 0);
        // Play/pausa diversi per piu' di 3 secondi (un comando perso, un caricamento): si segue il capo.
        if (playing != _leaderPlaying)
        {
            if (_mismatchSince < 0) _mismatchSince = now;
            if (now - _mismatchSince > 3) { Apply(now, _leaderPlaying, target); _mismatchSince = -1; }
            SetSpeed(1);
            return;
        }
        _mismatchSince = -1;
        double drift = pos - target;
        LastDrift = drift;
        if (_leadCheckAt > 0 && now >= _leadCheckAt && playing)
        {
            _leadCheckAt = -1;
            if (Math.Abs(drift) < 1.5) _seekLead = Math.Clamp(_seekLead - drift * 0.8, 0, 1.5);
        }
        if (!playing)
        {
            if (Math.Abs(drift) > 1.0) Apply(now, false, target);
            return;
        }
        if (Math.Abs(drift) > 2.0 || !_speedWorks && Math.Abs(drift) > 0.5)
        {
            // Il motore impiega un attimo a ripartire dopo il salto: si salta avanti di quanto si e' imparato.
            Apply(now, true, target + _seekLead);
            return;
        }
        if (Math.Abs(drift) < 0.04) SetSpeed(1);
        else if (Math.Abs(drift) > 0.10 || _speed != 1)
            SetSpeed(1 - Math.Clamp(drift * 0.12, -0.05, 0.05)); // davanti: piu' piano; dietro: piu' svelto
    }

    private void SetSpeed(double s)
    {
        s = Math.Round(s, 3);
        if (s == _speed || !_speedWorks) return;
        if (_player.SetSpeed(s)) _speed = s;
        else { _speedWorks = false; _speed = 1; }
    }

    /// <summary>Messaggio dall'altro (testo gia' decifrato), sul thread della UI.</summary>
    public void Receive(string text, double now)
    {
        var p = text.Split(' ');
        var inv = CultureInfo.InvariantCulture;
        if (p.Length >= 3 && p[0] == "state" && double.TryParse(p[1], NumberStyles.Float, inv, out double sp))
        {
            if (!_leader)
            {
                _leaderPlaying = p[2] == "1";
                _leaderPos = sp + (_leaderPlaying ? _oneWay() : 0);
                _leaderAt = now;
            }
            return;
        }
        if (p.Length >= 4 && p[0] == "act" && double.TryParse(p[2], NumberStyles.Float, inv, out double ap))
        {
            bool playing = p[3] == "1";
            double target = ap + (playing ? _oneWay() : 0);
            _lastAction = now;
            if (!_leader) { _leaderPos = target; _leaderPlaying = playing; _leaderAt = now; }
            if (!_player.HasFilm) return;
            Apply(now, playing, target + (playing && !_leader ? _seekLead : 0), force: p[1] == "seek" || p[1] == "sync");
            Notice?.Invoke(p[1] switch
            {
                "play" => _otherName + " ha fatto ripartire",
                "pause" => _otherName + " ha messo in pausa",
                "seek" => _otherName + " è andato a " + Clock(target),
                _ => "Siete allineati",
            });
        }
    }

    private void Apply(double now, bool playing, double target, bool force = false)
    {
        SetSpeed(1);
        if (force || Math.Abs(_player.Position - target) > 0.3)
        {
            _player.Seek(Math.Max(0, target));
            if (playing && !_leader) _leadCheckAt = now + 3;
        }
        if (playing && !_player.Playing) _player.Play();
        else if (!playing && _player.Playing) _player.Pause();
        // I cambi che seguono sono nostri solo in apparenza: non si rimandano indietro.
        _quietUntil = now + 1.5;
        _lastPos = double.NaN;
    }

    public void Stop() { _speedWorks = true; if (_speed != 1) _player.SetSpeed(1); _speed = 1; }

    public static string Clock(double s)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, Math.Floor(s)));
        return ts.TotalHours >= 1 ? $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}" : $"{ts.Minutes}:{ts.Seconds:00}";
    }
}
