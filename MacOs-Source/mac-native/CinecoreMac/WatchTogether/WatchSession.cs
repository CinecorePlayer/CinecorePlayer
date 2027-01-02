using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CinecoreMac.WatchTogether;

internal enum WatchPhase { Preparing, WaitingAnswer, Connecting, Connected, Reconnecting, Failed, Closed }

/// <summary>
/// Guarda insieme, il collegamento: un socket UDP, diretto fra i due computer, senza server in mezzo.
///
/// Come ci si trova attraverso i router di casa ("hole punching"): ognuno chiede a un server STUN pubblico con che
/// indirizzo esce su Internet e lo mette nel suo codice. Quando entrambi hanno il codice dell'altro, si mandano
/// pacchetti a vicenda su tutti gli indirizzi conosciuti: il primo pacchetto in uscita apre la porta nel proprio
/// router, e i pacchetti dell'altro, da quel momento, passano. IPv6 (spesso senza router di mezzo) e la rete di casa
/// (amici nella stessa casa, prove sullo stesso computer) si provano insieme.
///
/// Tutti i pacchetti sono cifrati e firmati (WatchCipher): chi non ha i codici non puo' leggerli ne' falsificarli.
/// Sopra il socket: messaggi "affidabili" (ripetuti finche' l'altro non conferma, per play/pausa/salti) e messaggi
/// semplici (lo stato ogni secondo, che si puo' perdere). Il tempo di andata e ritorno si misura di continuo.
///
/// Eventi su un thread in sottofondo: chi li usa per l'interfaccia li riporta sul thread della UI.
/// </summary>
internal sealed class WatchSession : IDisposable
{
    public event Action<WatchPhase, string>? PhaseChanged;
    public event Action<string>? Message;

    public WatchPhase Phase { get; private set; } = WatchPhase.Preparing;
    public bool IsInviter { get; }
    public string MyCode { get; private set; } = "";
    public WatchCode? Other { get; private set; }
    /// <summary>Andata e ritorno in secondi (media mobile); 0 finche' non si e' misurato.</summary>
    public double Rtt { get; private set; }
    public string Note { get; private set; } = "";
    public IPEndPoint? PeerEndpoint => _peer;
    /// <summary>Solo prove: si ignorano gli indirizzi di casa, per passare per forza da Internet.</summary>
    internal static bool TestPublicOnly;

    private readonly Socket _socket;
    private readonly ECDiffieHellman _key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
    private readonly ulong _sessionId;
    private readonly CancellationTokenSource _stop = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly object _lock = new();
    private WatchCipher? _cipher;
    private IPEndPoint? _peer;
    private List<IPEndPoint> _targets = new();
    private List<IPEndPoint> _guesses = new(); // porte previste per i router che cambiano porta (vedi Start)
    private WatchPortMap? _portMap;
    private double _lastHeard = -1, _punchStarted = -1, _lastStunKeep;
    private readonly List<IPEndPoint> _stunServers = new();
    private readonly Dictionary<string, Action<IPEndPoint>> _stunPending = new();

    // Messaggi affidabili: numero -> (testo, ultimo invio, tentativi)
    private long _nextReliable;
    private readonly Dictionary<long, (byte[] Data, double Sent, int Tries)> _outbox = new();
    private readonly LinkedList<long> _seenOrder = new();
    private readonly HashSet<long> _seen = new();

    private const double PunchFast = 25, PunchSlow = 300; // secondi: fitto all'inizio, poi piu' rado finche' si aspetta
    private const double LostAfter = 12, GiveUpAfter = 120;

    public static string LocalName
    {
        get
        {
            string n = Environment.UserName;
            return n.Length == 0 ? "Amico" : char.ToUpperInvariant(n[0]) + n[1..];
        }
    }

    /// <summary>Riga nel registro dell'app (cartella dei log): serve a capire perche' due case non si collegano.</summary>
    private static void Log(string text) { try { Console.Error.WriteLine("[guarda insieme] " + text); } catch { } }

    private WatchSession(bool inviter, ulong session)
    {
        IsInviter = inviter;
        _sessionId = session;
        try
        {
            _socket = new Socket(AddressFamily.InterNetworkV6, SocketType.Dgram, ProtocolType.Udp) { DualMode = true };
            _socket.Bind(new IPEndPoint(IPAddress.IPv6Any, 0));
        }
        catch
        {
            _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            _socket.Bind(new IPEndPoint(IPAddress.Any, 0));
        }
        // Windows: un "porta non raggiungibile" ricevuto da un indirizzo sbagliato chiuderebbe la ricezione.
        if (OperatingSystem.IsWindows()) try { _socket.IOControl(unchecked((int)0x9800000C), new byte[] { 0 }, null); } catch { }
        _ = Task.Run(ReceiveLoop);
        _ = Task.Run(TimerLoop);
    }

    public int LocalPort => ((IPEndPoint)_socket.LocalEndPoint!).Port;
    private double Now => _clock.Elapsed.TotalSeconds;

    /// <summary>Chi invita: prepara il codice da mandare all'amico.</summary>
    public static async Task<WatchSession> CreateInviteAsync(double filmSeconds, string filmName)
    {
        var s = new WatchSession(true, BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(8)));
        var candidates = await s.GatherAsync();
        s.MyCode = new WatchCode(true, s._key.ExportSubjectPublicKeyInfo(), s._sessionId, candidates, filmSeconds, filmName, LocalName).Encode();
        s.SetPhase(WatchPhase.WaitingAnswer);
        return s;
    }

    /// <summary>Chi riceve l'invito: prepara la risposta e comincia subito a cercare l'altro.</summary>
    public static async Task<WatchSession> AcceptInviteAsync(WatchCode invite, double filmSeconds, string filmName)
    {
        var s = new WatchSession(false, invite.Session);
        var candidates = await s.GatherAsync();
        s.MyCode = new WatchCode(false, s._key.ExportSubjectPublicKeyInfo(), s._sessionId, candidates, filmSeconds, filmName, LocalName).Encode();
        s.Start(invite);
        return s;
    }

    /// <summary>Chi ha invitato incolla la risposta dell'amico. Falso (con il motivo) se non e' la risposta giusta.</summary>
    public bool AcceptAnswer(WatchCode answer, out string error)
    {
        error = "";
        if (answer.IsInvite) { error = "Questo è un invito, non una risposta: serve il codice che ti rimanda il tuo amico"; return false; }
        if (answer.Session != _sessionId) { error = "Questa risposta è per un altro invito: fallo rispondere a quello nuovo"; return false; }
        if (Phase is not WatchPhase.WaitingAnswer) { error = ""; return Phase is WatchPhase.Connecting or WatchPhase.Connected; }
        Start(answer);
        return true;
    }

    private void Start(WatchCode other)
    {
        Other = other;
        var secret = WatchCipher.Agree(_key, other.PublicKey);
        _cipher = new WatchCipher(secret, _sessionId, IsInviter);
        CryptographicOperations.ZeroMemory(secret);
        var targets = other.Candidates.Select(Normalize).Distinct().Where(t => !TestPublicOnly || t.AddressFamily == AddressFamily.InterNetwork && !IsPrivate(t.Address)).ToList();
        var guesses = GuessPorts(targets);
        lock (_lock) { _targets = targets; _guesses = guesses; _punchStarted = Now; }
        Log($"{(IsInviter ? "risposta" : "invito")} di {other.PeerName}: indirizzi {string.Join(", ", targets)}" + (guesses.Count > 0 ? $", piu' {guesses.Count} porte previste" : ""));
        SetPhase(WatchPhase.Connecting);
        Punch();
    }

    // ------------------------------------------------------------------ indirizzi

    private async Task<List<IPEndPoint>> GatherAsync()
    {
        var list = new List<IPEndPoint>();
        int port = LocalPort;
        // STUN: lo stesso socket, due server (se rispondono con porte diverse, il router cambia porta per ogni
        // destinazione e il collegamento diretto con lui e' difficile: lo si dice).
        var found = new List<IPEndPoint>();
        _portMap = new WatchPortMap(port);
        var mapping = _portMap.OpenAsync(TimeSpan.FromSeconds(2.5));
        var tasks = Stun.Servers.Select(server => Task.Run(() => Stun.Resolve(server))).ToArray();
        var servers = (await Task.WhenAll(tasks)).Where(e => e != null).Cast<IPEndPoint>().ToList();
        lock (_lock) _stunServers.AddRange(servers);
        if (servers.Count > 0)
        {
            var done = new TaskCompletionSource();
            foreach (var server in servers)
            {
                var req = Stun.Request(out var tx);
                lock (_lock) _stunPending[Convert.ToHexString(tx)] = ep => { lock (found) { found.Add(ep); if (found.Count >= Math.Min(2, servers.Count)) done.TrySetResult(); } };
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    int delay = attempt * 350;
                    var target = server;
                    _ = Task.Delay(delay).ContinueWith(_ => SendRaw(req, target));
                }
            }
            await Task.WhenAny(done.Task, Task.Delay(1600));
        }
        var mapped = await mapping;
        lock (found)
        {
            foreach (var ep in found.Distinct()) if (!list.Contains(ep)) list.Insert(0, ep);
            if (found.Select(e => e.Port).Distinct().Count() > 1)
                Note = "La tua rete cambia porta a ogni collegamento: il collegamento diretto potrebbe non riuscire";
            else if (found.Count == 0 && mapped == null)
                Note = "Non riesco a vedere il tuo indirizzo su Internet: funzionerà solo se siete nella stessa rete o con IPv6";
            Log($"porta locale {port}, STUN {string.Join(", ", found)} ({servers.Count} server raggiunti)"
                + (found.Select(e => e.Port).Distinct().Count() > 1 ? ", il router cambia porta a ogni destinazione" : ""));
        }
        if (mapped != null)
        {
            // Porta aperta sul router: e' la strada piu' sicura, va per prima. Se l'indirizzo del router non e' quello che
            // vede STUN, c'e' un secondo router dell'operatore (CGNAT) e la porta aperta non basta da sola.
            bool cgnat = IsPrivate(mapped.Address) || found.Count > 0 && !found.Any(f => f.Address.Equals(mapped.Address));
            // Due router in fila: la porta aperta in quello di casa aiuta lo stesso (resta solo quello davanti da
            // attraversare), ma il suo indirizzo e' privato: in fondo alla lista, serve solo a chi sta in quella rete.
            list.Remove(mapped);
            if (cgnat) list.Add(mapped); else list.Insert(0, mapped);
            if (!cgnat && Note.StartsWith("La tua rete cambia porta", StringComparison.Ordinal)) Note = "";
            Log($"porta aperta sul router con {_portMap.Method}: {mapped}" + (cgnat ? " (ma c'e' un altro router dell'operatore davanti)" : ""));
        }
        else Log("il router non apre porte (UPnP e NAT-PMP spenti o assenti)");
        // IPv6 pubblici e indirizzi della rete di casa.
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    var a = ua.Address;
                    if (a.AddressFamily == AddressFamily.InterNetworkV6 && _socket.AddressFamily == AddressFamily.InterNetworkV6)
                    {
                        // Solo indirizzi globali (2000::/3): quelli locali al collegamento non escono di casa.
                        if ((a.GetAddressBytes()[0] & 0xE0) != 0x20) continue;
                        if (list.Count(e => e.AddressFamily == AddressFamily.InterNetworkV6) < 2) list.Add(new IPEndPoint(a, port));
                    }
                    else if (a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))
                    {
                        var b = a.GetAddressBytes();
                        if (b[0] == 169 && b[1] == 254) continue;
                        if (list.Count(e => e.AddressFamily == AddressFamily.InterNetwork) < 4) list.Add(new IPEndPoint(a, port));
                    }
                }
            }
        }
        catch { }
        return list.Distinct().Take(8).ToList();
    }

    private static IPEndPoint Normalize(IPEndPoint ep) =>
        ep.Address.IsIPv4MappedToIPv6 ? new IPEndPoint(ep.Address.MapToIPv4(), ep.Port) : ep;

    // ------------------------------------------------------------------ invio

    private void SendRaw(byte[] data, IPEndPoint to)
    {
        try
        {
            if (_stop.IsCancellationRequested) return;
            if (to.AddressFamily == AddressFamily.InterNetworkV6 && _socket.AddressFamily == AddressFamily.InterNetwork) return;
            var target = _socket.AddressFamily == AddressFamily.InterNetworkV6 && to.AddressFamily == AddressFamily.InterNetwork
                ? new IPEndPoint(to.Address.MapToIPv6(), to.Port) : to;
            _socket.SendTo(data, target);
        }
        catch { } // rete giu', indirizzo irraggiungibile: si riprova al giro dopo
    }

    private void SendPlain(string text)
    {
        if (_cipher == null) return;
        var packet = _cipher.Seal(Encoding.UTF8.GetBytes(text));
        IPEndPoint? peer;
        lock (_lock) peer = _peer;
        if (peer != null) SendRaw(packet, peer);
    }

    /// <summary>Messaggio che puo' perdersi (lo stato di ogni secondo).</summary>
    public void Send(string text) { if (Phase == WatchPhase.Connected) SendPlain("u " + text); }

    /// <summary>Messaggio che arriva di sicuro, una volta sola (play, pausa, salti): ripetuto finche' l'altro conferma.</summary>
    public void SendReliable(string text)
    {
        if (_cipher == null) return;
        long id;
        byte[] data;
        lock (_lock)
        {
            id = ++_nextReliable;
            data = Encoding.UTF8.GetBytes("r " + id.ToString(CultureInfo.InvariantCulture) + " " + text);
            _outbox[id] = (data, Now, 1);
        }
        if (Phase == WatchPhase.Connected) SendSealed(data);
    }

    private void SendSealed(byte[] plain)
    {
        if (_cipher == null) return;
        IPEndPoint? peer;
        lock (_lock) peer = _peer;
        if (peer != null) SendRaw(_cipher.Seal(plain), peer);
    }

    /// <summary>Saluto a tutti gli indirizzi dell'altro: apre la porta nel proprio router e prova ogni strada.</summary>
    private void Punch()
    {
        if (_cipher == null) return;
        List<IPEndPoint> targets;
        lock (_lock) targets = _targets.ToList();
        var hello = Encoding.UTF8.GetBytes("h " + (IsInviter ? "a" : "b"));
        foreach (var t in targets) SendRaw(_cipher.Seal(hello), t);
        List<IPEndPoint> guesses;
        lock (_lock) guesses = Now - _punchStarted < PunchFast ? _guesses.ToList() : new();
        foreach (var g in guesses) SendRaw(_cipher.Seal(hello), g);
    }

    /// <summary>
    /// Router che cambiano porta a ogni destinazione: nel codice ci sono le due porte viste dai due server STUN.
    /// La prossima porta che il router dell'altro usera' verso di noi di solito segue (stesso passo, o la successiva):
    /// se ne provano 24 in avanti. Pochi pacchetti piccoli, solo nei primi secondi.
    /// </summary>
    private static List<IPEndPoint> GuessPorts(List<IPEndPoint> targets)
    {
        var result = new List<IPEndPoint>();
        foreach (var group in targets.Where(t => t.AddressFamily == AddressFamily.InterNetwork && !IsPrivate(t.Address)).GroupBy(t => t.Address))
        {
            var ports = group.Select(t => t.Port).Distinct().OrderBy(p => p).ToList();
            if (ports.Count < 2) continue;
            int step = Math.Clamp(ports[^1] - ports[^2], 1, 64), last = ports[^1];
            for (int k = 1; k <= 24; k++)
            {
                int port = last + k * step;
                if (port is > 1024 and < 65536) result.Add(new IPEndPoint(group.Key, port));
            }
        }
        return result;
    }

    private static bool IsPrivate(IPAddress a)
    {
        var b = a.GetAddressBytes();
        return b[0] == 10 || b[0] == 192 && b[1] == 168 || b[0] == 172 && b[1] >= 16 && b[1] < 32 || b[0] == 100 && b[1] >= 64 && b[1] < 128 || b[0] == 127;
    }

    // ------------------------------------------------------------------ ricezione

    private async Task ReceiveLoop()
    {
        var buffer = new byte[2048];
        EndPoint any = _socket.AddressFamily == AddressFamily.InterNetworkV6 ? new IPEndPoint(IPAddress.IPv6Any, 0) : new IPEndPoint(IPAddress.Any, 0);
        while (!_stop.IsCancellationRequested)
        {
            SocketReceiveFromResult r;
            try { r = await _socket.ReceiveFromAsync(buffer, SocketFlags.None, any, _stop.Token); }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { continue; }
            var from = Normalize((IPEndPoint)r.RemoteEndPoint);
            var data = buffer.AsSpan(0, r.ReceivedBytes);
            try { Handle(data, from); } catch { }
        }
    }

    private void Handle(ReadOnlySpan<byte> data, IPEndPoint from)
    {
        if (Stun.IsStun(data))
        {
            var tx = data.Slice(8, 12);
            Action<IPEndPoint>? done;
            lock (_lock) { string k = Convert.ToHexString(tx); _stunPending.TryGetValue(k, out done); if (done != null) _stunPending.Remove(k); }
            if (done != null && Stun.Parse(data, tx) is { } mapped) done(Normalize(mapped));
            return;
        }
        if (_cipher?.Open(data) is not { } plain) return; // non e' dell'altro (o e' vecchio): si ignora
        var text = Encoding.UTF8.GetString(plain);
        bool first;
        lock (_lock)
        {
            first = _peer == null;
            // L'altro si e' spostato (cambio di rete, il router ha cambiato porta): si segue l'ultimo indirizzo buono.
            if (_peer == null || !_peer.Equals(from)) _peer = from;
            _lastHeard = Now;
        }
        if (first || Phase is WatchPhase.Connecting or WatchPhase.Reconnecting)
        {
            Log($"collegati via {from} dopo {Now - _punchStarted:0.0} s");
            SetPhase(WatchPhase.Connected);
            // Risposta immediata: anche l'altro sa da che parte passare. E i messaggi in attesa partono subito.
            SendPlain("h " + (IsInviter ? "a" : "b"));
            FlushOutbox(force: true);
        }
        switch (text.Length > 0 ? text[0] : ' ')
        {
            case 'h': break;
            case 'p': SendPlain("q" + text[1..]); break;
            case 'q':
                if (double.TryParse(text.AsSpan(2), NumberStyles.Float, CultureInfo.InvariantCulture, out double sent))
                {
                    double rtt = Math.Max(0, Now - sent);
                    Rtt = Rtt <= 0 ? rtt : Rtt * 0.8 + rtt * 0.2;
                }
                break;
            case 'k':
                if (long.TryParse(text.AsSpan(2), NumberStyles.Integer, CultureInfo.InvariantCulture, out long acked))
                    lock (_lock) _outbox.Remove(acked);
                break;
            case 'u': Message?.Invoke(text[2..]); break;
            case 'r':
                int space = text.IndexOf(' ', 2);
                if (space < 0 || !long.TryParse(text.AsSpan(2, space - 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out long id)) break;
                SendPlain("k " + id.ToString(CultureInfo.InvariantCulture));
                bool fresh;
                lock (_lock)
                {
                    fresh = _seen.Add(id);
                    if (fresh) { _seenOrder.AddLast(id); if (_seenOrder.Count > 256) { _seen.Remove(_seenOrder.First!.Value); _seenOrder.RemoveFirst(); } }
                }
                if (fresh) Message?.Invoke(text[(space + 1)..]);
                break;
            case 'x': SetPhase(WatchPhase.Closed, "L'altro ha chiuso Guarda insieme"); break;
        }
    }

    private void FlushOutbox(bool force)
    {
        List<byte[]> due = new();
        lock (_lock)
        {
            foreach (var id in _outbox.Keys.ToList())
            {
                var (data, sent, tries) = _outbox[id];
                if (!force && Now - sent < 0.35) continue;
                if (tries > 60) { _outbox.Remove(id); continue; } // ~20 s senza conferma: e' superato da quelli dopo
                _outbox[id] = (data, Now, tries + 1);
                due.Add(data);
            }
        }
        foreach (var d in due) SendSealed(d);
    }

    // ------------------------------------------------------------------ battito

    private async Task TimerLoop()
    {
        double lastPing = 0, lastKeep = 0, lastPunch = 0;
        while (!_stop.IsCancellationRequested)
        {
            try { await Task.Delay(100, _stop.Token); } catch { return; }
            double now = Now;
            try
            {
                switch (Phase)
                {
                    case WatchPhase.WaitingAnswer:
                        // Si tiene aperta la porta nel router mentre l'amico prepara la risposta.
                        if (now - _lastStunKeep > 15)
                        {
                            _lastStunKeep = now;
                            List<IPEndPoint> servers; lock (_lock) servers = _stunServers.ToList();
                            foreach (var s in servers.Take(1)) SendRaw(Stun.Request(out _), s);
                        }
                        break;
                    case WatchPhase.Connecting:
                    case WatchPhase.Reconnecting:
                        double since = now - Math.Max(_punchStarted, 0);
                        double every = since < PunchFast ? 0.2 : 1.0;
                        if (now - lastPunch >= every) { lastPunch = now; Punch(); }
                        if (since > (Phase == WatchPhase.Connecting ? PunchSlow : GiveUpAfter))
                            SetPhase(WatchPhase.Failed, Phase == WatchPhase.Connecting
                                ? "Non riesco a collegarmi all'altro computer. Controllate di aver incollato i codici giusti; se non basta, le vostre reti non permettono il collegamento diretto"
                                : "Collegamento perso");
                        break;
                    case WatchPhase.Connected:
                        if (now - lastPing >= 1.0) { lastPing = now; SendPlain("p " + now.ToString("0.0000", CultureInfo.InvariantCulture)); }
                        if (now - lastKeep >= 0.35) { lastKeep = now; FlushOutbox(false); }
                        if (_lastHeard > 0 && now - _lastHeard > LostAfter)
                        {
                            lock (_lock) { _punchStarted = now; if (_peer != null && !_targets.Contains(_peer)) _targets.Insert(0, _peer); }
                            SetPhase(WatchPhase.Reconnecting, "Collegamento interrotto, riprovo…");
                        }
                        break;
                }
            }
            catch { }
        }
    }

    private void SetPhase(WatchPhase phase, string note = "")
    {
        if (Phase == phase && note.Length == 0) return;
        if (Phase == WatchPhase.Closed) return;
        Phase = phase;
        if (note.Length > 0) Note = note;
        if (phase is WatchPhase.Failed or WatchPhase.Reconnecting or WatchPhase.Closed) Log(phase + (note.Length > 0 ? ": " + note : ""));
        PhaseChanged?.Invoke(phase, note);
    }

    /// <summary>Chiude avvisando l'altro (tre volte: e' UDP, una puo' perdersi).</summary>
    public void Close()
    {
        if (Phase == WatchPhase.Closed) { Dispose(); return; }
        for (int i = 0; i < 3; i++) SendPlain("x");
        SetPhase(WatchPhase.Closed);
        Dispose();
    }

    public void Dispose()
    {
        if (_stop.IsCancellationRequested) return;
        _stop.Cancel();
        _portMap?.Close();
        try { _socket.Dispose(); } catch { }
        _cipher?.Dispose();
        _key.Dispose();
    }
}
