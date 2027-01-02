using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace CinecoreMac.WatchTogether;

/// <summary>
/// Guarda insieme: chiede al router di casa di aprire la porta del collegamento verso Internet. Con la porta aperta
/// l'amico entra anche quando il "bucare" il router da solo non basterebbe (router che cambiano porta a ogni
/// destinazione). Due modi, provati insieme, entrambi protocolli standard dei router:
///   - NAT-PMP (RFC 6886): un pacchetto UDP al router sulla porta 5351 (router Apple, molti Fritz!Box, OpenWrt...);
///   - UPnP IGD: si cerca il router con un annuncio multicast (SSDP), si legge la sua descrizione e gli si chiede
///     AddPortMapping (la maggior parte dei router domestici, se UPnP e' acceso).
/// Se nessuno dei due risponde non succede niente: resta il collegamento normale. Alla chiusura la porta si richiude
/// (e comunque scade da sola dopo un'ora).
/// </summary>
internal sealed class WatchPortMap
{
    public IPEndPoint? Mapped { get; private set; }
    public string Method { get; private set; } = "";

    private readonly int _internalPort;
    private readonly IPAddress[]? _testGateways;
    private readonly Uri? _testLocation;
    private readonly int _pmpPort;
    private IPAddress? _pmpGateway;
    private (Uri Control, string Service, int External)? _upnp;
    private const int Lease = 3600;

    /// <summary>I parametri dopo il primo servono solo alle prove (un finto router sul computer stesso).</summary>
    public WatchPortMap(int internalPort, IPAddress[]? testGateways = null, Uri? testLocation = null, int pmpPort = 5351)
    {
        _internalPort = internalPort; _testGateways = testGateways; _testLocation = testLocation; _pmpPort = pmpPort;
    }

    /// <summary>Prova entrambi; restituisce la porta aperta (indirizzo pubblico del router e porta) o null.</summary>
    public async Task<IPEndPoint?> OpenAsync(TimeSpan timeout)
    {
        var gateways = _testGateways ?? Gateways();
        if (gateways.Length == 0) return null;
        using var cts = new CancellationTokenSource(timeout);
        // Piu' schede di rete (Wi-Fi + cavo, macchine virtuali): si prova ogni router, vince il primo che risponde.
        var pmp = Task.Run(async () =>
        {
            var tries = gateways.Select(g => NatPmpAsync(g, cts.Token)).ToList();
            while (tries.Count > 0) { var t = await Task.WhenAny(tries); tries.Remove(t); if (await t is { } ok) return ok; }
            return (IPEndPoint?)null;
        });
        var upnp = Task.Run(() => UpnpAsync(gateways, cts.Token));
        try
        {
            // Il primo che riesce vince; l'altro si lascia finire (se apre anche lui, si richiude dopo).
            var first = await Task.WhenAny(pmp, upnp);
            var result = await first;
            if (result == null) result = await (first == pmp ? upnp : pmp);
            return result;
        }
        catch { return null; }
    }

    public void Close()
    {
        try
        {
            if (_pmpGateway != null) _ = NatPmpRequest(_pmpGateway, 0, CancellationToken.None, timeoutMs: 600);
            if (_upnp is { } u)
                _ = Soap(u.Control, u.Service, "DeletePortMapping",
                    $"<NewRemoteHost></NewRemoteHost><NewExternalPort>{u.External}</NewExternalPort><NewProtocol>UDP</NewProtocol>", CancellationToken.None);
        }
        catch { }
    }

    private static IPAddress[] Gateways()
    {
        var list = new List<IPAddress>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var g in ni.GetIPProperties().GatewayAddresses)
                    if (g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any) && !list.Contains(g.Address)) list.Add(g.Address);
            }
        }
        catch { }
        return list.ToArray();
    }

    /// <summary>Il proprio indirizzo nella rete del router (quello da dichiarare a UPnP).</summary>
    private static IPAddress? LocalAddressToward(IPAddress gateway)
    {
        try
        {
            using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            s.Connect(new IPEndPoint(gateway, 9)); // nessun pacchetto parte: si sceglie solo la strada
            return ((IPEndPoint)s.LocalEndPoint!).Address;
        }
        catch { return null; }
    }

    // ------------------------------------------------------------------ NAT-PMP

    private async Task<IPEndPoint?> NatPmpAsync(IPAddress gw, CancellationToken ct)
    {
        // Indirizzo pubblico: operazione 0. Risposta: versione 0, 128, esito, tempo, 4 byte di indirizzo.
        var ipReply = await Exchange(gw, _pmpPort, new byte[] { 0, 0 }, 12, ct);
        if (ipReply == null || ipReply[1] != 128 || ipReply[2] != 0 || ipReply[3] != 0) return null;
        var publicIp = new IPAddress(ipReply.AsSpan(8, 4));
        var map = await NatPmpRequest(gw, Lease, ct);
        if (map is not { } external) return null;
        _pmpGateway = gw;
        lock (this) { if (Method.Length == 0) Method = "NAT-PMP"; Mapped ??= new IPEndPoint(publicIp, external); }
        return new IPEndPoint(publicIp, external);
    }

    /// <summary>Operazione 1 (porta UDP): porta interna, porta esterna desiderata (la stessa), durata. 0 = richiudi.</summary>
    private async Task<int?> NatPmpRequest(IPAddress gw, int lifetime, CancellationToken ct, int timeoutMs = 2000)
    {
        var req = new byte[12];
        req[0] = 0; req[1] = 1;
        req[4] = (byte)(_internalPort >> 8); req[5] = (byte)_internalPort;
        int ext = lifetime == 0 ? 0 : _internalPort;
        req[6] = (byte)(ext >> 8); req[7] = (byte)ext;
        req[8] = (byte)(lifetime >> 24); req[9] = (byte)(lifetime >> 16); req[10] = (byte)(lifetime >> 8); req[11] = (byte)lifetime;
        var reply = await Exchange(gw, _pmpPort, req, 16, ct, timeoutMs);
        if (reply == null || reply[1] != 129 || reply[2] != 0 || reply[3] != 0) return null;
        return (reply[10] << 8) | reply[11];
    }

    private static async Task<byte[]?> Exchange(IPAddress gw, int port, byte[] request, int minLength, CancellationToken ct, int timeoutMs = 2000)
    {
        // Porta presa subito: in ascolto prima del primo invio, un socket senza porta da' errore (Windows).
        using var s = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
        var target = new IPEndPoint(gw, port);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeoutMs);
        // RFC: si ripete raddoppiando l'attesa (250, 500, 1000 ms).
        _ = Task.Run(async () =>
        {
            for (int wait = 250; !limit.IsCancellationRequested; wait *= 2)
            {
                try { await s.SendAsync(request, request.Length, target); await Task.Delay(wait, limit.Token); } catch { return; }
            }
        });
        try
        {
            while (true)
            {
                var r = await s.ReceiveAsync(limit.Token);
                if (r.RemoteEndPoint.Address.Equals(gw) && r.Buffer.Length >= minLength) return r.Buffer;
            }
        }
        catch { return null; }
    }

    // ------------------------------------------------------------------ UPnP IGD

    private static readonly string[] Services =
    {
        "urn:schemas-upnp-org:service:WANIPConnection:2",
        "urn:schemas-upnp-org:service:WANIPConnection:1",
        "urn:schemas-upnp-org:service:WANPPPConnection:1",
    };

    private async Task<IPEndPoint?> UpnpAsync(IPAddress[] gateways, CancellationToken ct)
    {
        Uri? location = _testLocation;
        IPAddress? local = null;
        if (location != null) local = IPAddress.Loopback;
        else
        {
            // Un annuncio da ogni scheda che ha un router: risponde quello che parla UPnP.
            var locals = gateways.Select(LocalAddressToward).Where(a => a != null).Cast<IPAddress>().Distinct().ToList();
            var tries = locals.Select(a => DiscoverAsync(a, ct).ContinueWith(t => (Local: a, Uri: t.Result))).ToList();
            while (tries.Count > 0 && location == null)
            {
                var t = await Task.WhenAny(tries); tries.Remove(t);
                var r = await t;
                if (r.Uri != null) { location = r.Uri; local = r.Local; }
            }
        }
        if (location == null || local == null) return null;
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        var xml = XDocument.Parse(await http.GetStringAsync(location, ct));
        XNamespace ns = xml.Root!.Name.Namespace;
        string? baseUrl = xml.Root.Element(ns + "URLBase")?.Value;
        var service = xml.Descendants(ns + "service")
            .Select(s => (Type: s.Element(ns + "serviceType")?.Value ?? "", Control: s.Element(ns + "controlURL")?.Value ?? ""))
            .Where(s => Services.Contains(s.Type) && s.Control.Length > 0)
            .OrderBy(s => Array.IndexOf(Services, s.Type))
            .FirstOrDefault();
        if (service.Type == null || service.Type.Length == 0) return null;
        var control = new Uri(new Uri(string.IsNullOrWhiteSpace(baseUrl) ? location.ToString() : baseUrl), service.Control);

        string? ipXml = await Soap(control, service.Type, "GetExternalIPAddress", "", ct);
        IPAddress? publicIp = null;
        if (ipXml != null && XDocument.Parse(ipXml).Descendants().FirstOrDefault(e => e.Name.LocalName == "NewExternalIPAddress")?.Value is { } ipText)
            IPAddress.TryParse(ipText.Trim(), out publicIp);
        if (publicIp == null) return null;

        // Stessa porta fuori e dentro; se e' gia' presa (o il router vuole durata 0) si prova un'altra.
        foreach (var (external, lease) in new[] { (_internalPort, Lease), (_internalPort, 0), (Random.Shared.Next(20000, 60000), Lease) })
        {
            string args = $"<NewRemoteHost></NewRemoteHost><NewExternalPort>{external}</NewExternalPort><NewProtocol>UDP</NewProtocol>" +
                          $"<NewInternalPort>{_internalPort}</NewInternalPort><NewInternalClient>{local}</NewInternalClient><NewEnabled>1</NewEnabled>" +
                          $"<NewPortMappingDescription>Cinecore Guarda insieme</NewPortMappingDescription><NewLeaseDuration>{lease}</NewLeaseDuration>";
            if (await Soap(control, service.Type, "AddPortMapping", args, ct) != null)
            {
                _upnp = (control, service.Type, external);
                lock (this) { if (Method.Length == 0) Method = "UPnP"; Mapped ??= new IPEndPoint(publicIp, external); }
                return new IPEndPoint(publicIp, external);
            }
        }
        return null;
    }

    /// <summary>Annuncio SSDP: "c'e' un router?". Restituisce l'indirizzo della sua descrizione (LOCATION).</summary>
    private static async Task<Uri?> DiscoverAsync(IPAddress local, CancellationToken ct)
    {
        using var s = new UdpClient(new IPEndPoint(local, 0));
        var group = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900);
        foreach (var st in new[] { "urn:schemas-upnp-org:device:InternetGatewayDevice:1", "urn:schemas-upnp-org:device:InternetGatewayDevice:2", "urn:schemas-upnp-org:service:WANIPConnection:1" })
        {
            var msg = Encoding.ASCII.GetBytes($"M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: {st}\r\n\r\n");
            try { await s.SendAsync(msg, msg.Length, group); } catch { }
        }
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var r = await s.ReceiveAsync(ct);
                string text = Encoding.ASCII.GetString(r.Buffer);
                if (!text.Contains("InternetGatewayDevice", StringComparison.OrdinalIgnoreCase) && !text.Contains("WANIPConnection", StringComparison.OrdinalIgnoreCase) && !text.Contains("WANPPPConnection", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var line in text.Split("\r\n"))
                    if (line.StartsWith("LOCATION:", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(line[9..].Trim(), UriKind.Absolute, out var uri)) return uri;
            }
        }
        catch { }
        return null;
    }

    /// <summary>Chiamata SOAP al router; restituisce la risposta se e' andata bene (HTTP 200), altrimenti null.</summary>
    private static async Task<string?> Soap(Uri control, string service, string action, string args, CancellationToken ct)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            string body = "<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\">" +
                          $"<s:Body><u:{action} xmlns:u=\"{service}\">{args}</u:{action}></s:Body></s:Envelope>";
            using var req = new HttpRequestMessage(HttpMethod.Post, control) { Content = new StringContent(body, Encoding.UTF8, "text/xml") };
            req.Content.Headers.ContentType!.CharSet = "\"utf-8\"";
            req.Headers.TryAddWithoutValidation("SOAPAction", $"\"{service}#{action}\"");
            using var res = await http.SendAsync(req, ct);
            return res.IsSuccessStatusCode ? await res.Content.ReadAsStringAsync(ct) : null;
        }
        catch { return null; }
    }
}
