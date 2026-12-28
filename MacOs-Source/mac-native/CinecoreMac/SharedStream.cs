using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CinecoreMac;

/// <summary>
/// Un film di rete scaricato una volta sola per tutti quelli che lo leggono: con madVR e MPC-VR il video lo apre LAV nel
/// VideoHost e l'audio la libmpv dell'app. Due letture dello stesso 4K (60 Mb/s) dal server di casa si toglievano banda a
/// vicenda e il film andava a 7-12 fotogrammi al secondo (24/12/2026: 70 Mb/s con una lettura, 26 l'una con due).
/// Server HTTP sulla sola interfaccia locale (127.0.0.1, gettone casuale), con richieste a intervalli e una scorta in
/// memoria davanti al punto di lettura.
/// </summary>
internal sealed class SharedStream : IDisposable
{
    private const int BlockBytes = 2 * 1024 * 1024;
    private const int CacheBlocks = 200;     // 400 MB: circa 50 s di un 4K a 60 Mb/s
    private const int AheadBlocks = 130;     // scorta davanti al lettore
    private const int KeepBehind = 8;
    private const int MaxFetches = 3;

    private static readonly HttpClient Http = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(5), AutomaticDecompression = DecompressionMethods.None, MaxConnectionsPerServer = 8 })
    { Timeout = Timeout.InfiniteTimeSpan };

    private readonly string _url, _path;
    private readonly long _length;
    private readonly string _type;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _lock = new();
    private readonly Dictionary<long, byte[]> _blocks = new();
    private readonly Dictionary<long, TaskCompletionSource> _waiters = new();
    private readonly List<Fetch> _fetches = new();
    private readonly List<Reader> _readers = new();
    private readonly Stack<byte[]> _free = new();
    private long _downloaded;

    private sealed class Reader { public long Block; }
    private sealed class Fetch
    {
        public long Next, Limit, LastWanted;
        public int Window = 2;
        public readonly CancellationTokenSource Cancel = new();
    }

    public string Url { get; }

    private SharedStream(string url, long length, string type)
    {
        _url = url; _length = length; _type = type;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        _path = "/film/" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        string ext = Path.GetExtension(new Uri(url).AbsolutePath);
        if (ext.Length is < 2 or > 6 || !ext.Skip(1).All(char.IsAsciiLetterOrDigit)) ext = ".mkv";
        _path += ext;
        Url = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}{_path}";
        _ = Task.Run(AcceptLoop);
    }

    /// <summary>Null se il server non da' il file a intervalli (transcodifica, playlist): si resta sull'indirizzo diretto.</summary>
    public static async Task<SharedStream?> OpenAsync(string url)
    {
        if (Environment.GetEnvironmentVariable("CINECORE_SHARED_STREAM") == "0") return null;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Range = new RangeHeaderValue(0, 0);
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.PartialContent || response.Content.Headers.ContentRange?.Length is not > 0) return null;
            string type = response.Content.Headers.ContentType?.MediaType ?? "application/octet-stream";
            if (type.Contains("mpegurl", StringComparison.OrdinalIgnoreCase) || type.Contains("dash", StringComparison.OrdinalIgnoreCase)) return null;
            return new SharedStream(url, response.Content.Headers.ContentRange.Length.Value, type);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or SocketException or UriFormatException)
        {
            Console.Error.WriteLine("[rete] scaricamento condiviso non disponibile: " + ex.GetType().Name);
            return null;
        }
    }

    private async Task AcceptLoop()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
                _ = Task.Run(() => ServeAsync(client));
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
    }

    private async Task ServeAsync(TcpClient client)
    {
        var reader = new Reader { Block = -1 };
        try
        {
            using (client)
            {
                client.NoDelay = true;
                using var net = client.GetStream();
                string? head = await ReadHeadAsync(net).ConfigureAwait(false);
                if (head == null) return;
                string[] lines = head.Split("\r\n");
                string[] first = lines[0].Split(' ');
                if (first.Length < 2 || first[0] is not ("GET" or "HEAD") || first[1] != _path)
                {
                    await net.WriteAsync("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), _stop.Token).ConfigureAwait(false);
                    return;
                }
                long from = 0, to = _length - 1; bool partial = false;
                string? range = lines.FirstOrDefault(l => l.StartsWith("Range:", StringComparison.OrdinalIgnoreCase))?[6..].Trim();
                if (range != null && range.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase) && !range.Contains(','))
                {
                    string[] ends = range[6..].Split('-', 2);
                    if (ends.Length == 2 && long.TryParse(ends[0], NumberStyles.None, CultureInfo.InvariantCulture, out long a))
                    {
                        from = a; partial = true;
                        if (long.TryParse(ends[1], NumberStyles.None, CultureInfo.InvariantCulture, out long b)) to = Math.Min(b, to);
                    }
                    else if (ends.Length == 2 && long.TryParse(ends[1], NumberStyles.None, CultureInfo.InvariantCulture, out long tail)) { from = Math.Max(0, _length - tail); partial = true; }
                }
                if (from > to || from >= _length)
                {
                    await net.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */{_length}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), _stop.Token).ConfigureAwait(false);
                    return;
                }
                string header = $"HTTP/1.1 {(partial ? "206 Partial Content" : "200 OK")}\r\nContent-Type: {_type}\r\nAccept-Ranges: bytes\r\nContent-Length: {to - from + 1}\r\n" +
                    (partial ? $"Content-Range: bytes {from}-{to}/{_length}\r\n" : "") + "Connection: close\r\n\r\n";
                await net.WriteAsync(Encoding.ASCII.GetBytes(header), _stop.Token).ConfigureAwait(false);
                if (first[0] == "HEAD") return;
                lock (_lock) _readers.Add(reader);
                byte[] copy = new byte[256 * 1024];
                while (from <= to)
                {
                    long index = from / BlockBytes; int offset = (int)(from % BlockBytes);
                    int count = (int)Math.Min(Math.Min(copy.Length, BlockBytes - offset), to - from + 1);
                    // Copiato sotto il lucchetto: il blocco puo' essere riusato appena non serve piu'.
                    while (true)
                    {
                        Task wait;
                        lock (_lock)
                        {
                            reader.Block = index;
                            Want(index);
                            if (_blocks.TryGetValue(index, out var data)) { Buffer.BlockCopy(data, offset, copy, 0, count); break; }
                            if (!_waiters.TryGetValue(index, out var waiter)) _waiters[index] = waiter = new(TaskCreationOptions.RunContinuationsAsynchronously);
                            wait = waiter.Task;
                        }
                        await wait.WaitAsync(_stop.Token).ConfigureAwait(false);
                    }
                    await net.WriteAsync(copy.AsMemory(0, count), _stop.Token).ConfigureAwait(false);
                    from += count;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException or HttpRequestException) { }
        finally { lock (_lock) _readers.Remove(reader); }
    }

    private async Task<string?> ReadHeadAsync(NetworkStream net)
    {
        var data = new byte[16384]; int n = 0;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token); timeout.CancelAfter(10000);
        while (n < data.Length)
        {
            int got = await net.ReadAsync(data.AsMemory(n), timeout.Token).ConfigureAwait(false);
            if (got <= 0) return null;
            n += got;
            int end = data.AsSpan(0, n).IndexOf("\r\n\r\n"u8);
            if (end >= 0) return Encoding.ASCII.GetString(data, 0, end);
        }
        return null;
    }

    /// <summary>Un lettore e' al blocco <paramref name="index"/>: allunga lo scaricamento che ci arriva o ne apre uno. Sotto _lock.</summary>
    private void Want(long index)
    {
        long now = Environment.TickCount64;
        Fetch? near = null;
        foreach (var f in _fetches)
            // Gia' passato di qui (blocco in memoria) oppure ci arriva fra poco.
            if (!f.Cancel.IsCancellationRequested && (_blocks.ContainsKey(index) ? index < f.Next && index >= f.Next - CacheBlocks : index >= f.Next && index - f.Next <= 4) && (near == null || f.Next < near.Next)) near = f;
        if (near != null)
        {
            near.LastWanted = now;
            // La scorta cresce leggendo in fila: una puntata all'indice in fondo al file non scarica centinaia di MB.
            if (index + near.Window > near.Limit) { near.Limit = index + near.Window; near.Window = Math.Min(AheadBlocks, near.Window * 2); }
            return;
        }
        if (_blocks.ContainsKey(index)) return;
        if (_fetches.Count >= MaxFetches) _fetches.MinBy(f => f.LastWanted)!.Cancel.Cancel();
        var fetch = new Fetch { Next = index, Limit = index + 2, LastWanted = now };
        _fetches.Add(fetch);
        _ = Task.Run(() => FetchAsync(fetch));
    }

    private async Task FetchAsync(Fetch f)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, f.Cancel.Token);
        var ct = linked.Token;
        int failures = 0;
        try
        {
            while (f.Next * BlockBytes < _length)
            {
                try
                {
                    long start = f.Next * BlockBytes;
                    using var request = new HttpRequestMessage(HttpMethod.Get, _url);
                    request.Headers.Range = new RangeHeaderValue(start, null);
                    using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).WaitAsync(TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
                    if (response.StatusCode != HttpStatusCode.PartialContent) throw new HttpRequestException("stato " + (int)response.StatusCode);
                    using var body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    while (f.Next * BlockBytes < _length)
                    {
                        while (true)
                        {
                            lock (_lock)
                            {
                                if (_blocks.ContainsKey(f.Next)) return; // da qui in poi c'e' gia'
                                long lead = Lead(f);
                                // Dopo un salto nessuno legge piu' qui: finire la scorta vecchia ruberebbe meta' della banda.
                                if (lead < 0 && Environment.TickCount64 - f.LastWanted > 600) return;
                                if (Environment.TickCount64 - f.LastWanted > 30000 && f.Next >= f.Limit) return;
                                if (f.Next < f.Limit && !(lead > 6 && _fetches.Any(o => o != f && Lead(o) is >= 0 and < 3))) break;
                            }
                            await Task.Delay(20, ct).ConfigureAwait(false);
                        }
                        byte[] block; lock (_lock) block = _free.Count > 0 ? _free.Pop() : new byte[BlockBytes];
                        int size = (int)Math.Min(BlockBytes, _length - f.Next * BlockBytes), got = 0;
                        while (got < size)
                        {
                            int n = await body.ReadAsync(block.AsMemory(got, size - got), ct).AsTask().WaitAsync(TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
                            if (n <= 0) throw new IOException("flusso interrotto");
                            got += n;
                        }
                        failures = 0;
                        lock (_lock)
                        {
                            _downloaded += size;
                            _blocks[f.Next] = block;
                            if (_waiters.Remove(f.Next, out var waiter)) waiter.TrySetResult();
                            f.Next++;
                            Evict();
                        }
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or TimeoutException && !ct.IsCancellationRequested)
                {
                    if (++failures > 5) { Console.Error.WriteLine("[rete] scaricamento interrotto: " + ex.Message); throw; }
                    await Task.Delay(200 * failures, ct).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or IOException or TimeoutException)
        {
            if (!ct.IsCancellationRequested)
                lock (_lock)
                    foreach (long key in _waiters.Keys.Where(k => k >= f.Next && k - f.Next <= 4).ToArray())
                        if (_waiters.Remove(key, out var waiter)) waiter.TrySetException(new IOException("server non raggiungibile"));
        }
        finally
        {
            lock (_lock)
            {
                _fetches.Remove(f);
                // Chi aspettava questo scaricamento richiede il suo blocco e ne apre un altro.
                if (!_stop.IsCancellationRequested)
                    foreach (long key in _waiters.Keys.Where(k => k >= f.Next && k - f.Next <= 4).ToArray())
                        if (_waiters.Remove(key, out var waiter)) waiter.TrySetResult();
            }
        }
    }

    /// <summary>Blocchi pronti davanti al lettore piu' vicino, -1 se nessuno legge da qui. Sotto _lock.</summary>
    private long Lead(Fetch f)
    {
        long lead = -1;
        foreach (var r in _readers)
            if (r.Block >= 0 && r.Block <= f.Next && f.Next - r.Block <= CacheBlocks && (lead < 0 || f.Next - r.Block < lead)) lead = f.Next - r.Block;
        return lead;
    }

    /// <summary>Sotto _lock: fuori prima quello che nessun lettore ha vicino, poi il piu' lontano davanti.</summary>
    private void Evict()
    {
        while (_blocks.Count > CacheBlocks)
        {
            long worst = -1, score = -1;
            foreach (long key in _blocks.Keys)
            {
                // Testa e fondo del file (intestazioni, indice dei salti) restano: li rilegge ogni anteprima della barra.
                if (key < 2 || key >= (_length - 1) / BlockBytes - 6) continue;
                long best = long.MaxValue;
                foreach (var r in _readers)
                    if (r.Block >= 0) best = Math.Min(best, key >= r.Block ? key - r.Block : (r.Block - key) * AheadBlocks / KeepBehind);
                if (best > score) { score = best; worst = key; }
            }
            if (worst < 0) return;
            if (_blocks.Remove(worst, out var data) && _free.Count < 8) _free.Push(data);
        }
    }

    public void Dispose()
    {
        if (_stop.IsCancellationRequested) return;
        _stop.Cancel();
        _listener.Stop();
        lock (_lock) { Console.Error.WriteLine($"[rete] scaricamento condiviso chiuso: {_downloaded / 1048576} MB"); _blocks.Clear(); _free.Clear(); }
    }
}
