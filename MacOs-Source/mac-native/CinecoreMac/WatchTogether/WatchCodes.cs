using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace CinecoreMac.WatchTogether;

/// <summary>
/// Guarda insieme: i due codici che gli amici si scambiano (WhatsApp, mail...). Nessun server: il codice contiene
/// tutto quello che serve per collegarsi direttamente.
///   - la chiave pubblica (P-256) per concordare la cifratura;
///   - un numero di sessione casuale;
///   - gli indirizzi a cui si e' raggiungibili (pubblico IPv4 scoperto con STUN, indirizzi IPv6, rete di casa);
///   - durata e nome del film, per avvisare se i due file non sono lo stesso film.
/// Scritto come "CC1" + base64 per URL: si copia e incolla senza spazi ne' caratteri strani.
/// </summary>
internal sealed record WatchCode(bool IsInvite, byte[] PublicKey, ulong Session, IReadOnlyList<IPEndPoint> Candidates, double FilmSeconds, string FilmName, string PeerName)
{
    private const string Prefix = "CC1";
    private const byte Version = 1;

    public string Encode()
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(Version);
        w.Write((byte)(IsInvite ? 1 : 2));
        w.Write((byte)PublicKey.Length); w.Write(PublicKey);
        w.Write(Session);
        w.Write((byte)Math.Min(Candidates.Count, 8));
        for (int i = 0; i < Candidates.Count && i < 8; i++)
        {
            var bytes = Candidates[i].Address.GetAddressBytes();
            w.Write((byte)bytes.Length); w.Write(bytes); w.Write((ushort)Candidates[i].Port);
        }
        w.Write((uint)Math.Clamp(Math.Round(FilmSeconds * 10), 0, uint.MaxValue));
        WriteShort(w, FilmName, 48);
        WriteShort(w, PeerName, 24);
        // Controllo: un codice tagliato a meta' dal copia e incolla si riconosce subito.
        w.Flush();
        var body = ms.ToArray();
        var check = SHA256.HashData(body).AsSpan(0, 4).ToArray();
        return Prefix + Base64Url(Combine(body, check));
    }

    public static WatchCode? TryDecode(string? text, out string error)
    {
        error = "";
        string t = (text ?? "").Trim();
        // Chi lo incolla da una chat puo' portarsi dietro spazi, a capo e virgolette.
        var sb = new StringBuilder(t.Length);
        foreach (char c in t) if (char.IsLetterOrDigit(c) || c is '-' or '_') sb.Append(c);
        t = sb.ToString();
        int start = t.IndexOf(Prefix, StringComparison.Ordinal);
        if (start < 0) { error = "Questo non è un codice di Guarda insieme"; return null; }
        t = t[(start + Prefix.Length)..];
        byte[] all;
        try { all = FromBase64Url(t); } catch { error = "Il codice è rovinato: copialo di nuovo per intero"; return null; }
        if (all.Length < 20) { error = "Il codice è incompleto: copialo di nuovo per intero"; return null; }
        var body = all.AsSpan(0, all.Length - 4).ToArray();
        if (!SHA256.HashData(body).AsSpan(0, 4).SequenceEqual(all.AsSpan(all.Length - 4))) { error = "Il codice è incompleto: copialo di nuovo per intero"; return null; }
        try
        {
            using var r = new BinaryReader(new MemoryStream(body));
            if (r.ReadByte() != Version) { error = "Il codice viene da una versione diversa di Cinecore: aggiornate tutti e due"; return null; }
            bool invite = r.ReadByte() == 1;
            var key = r.ReadBytes(r.ReadByte());
            ulong session = r.ReadUInt64();
            int n = r.ReadByte();
            var list = new List<IPEndPoint>();
            for (int i = 0; i < n; i++)
            {
                var addr = r.ReadBytes(r.ReadByte());
                int port = r.ReadUInt16();
                if (addr.Length is 4 or 16 && port > 0) list.Add(new IPEndPoint(new IPAddress(addr), port));
            }
            double film = r.ReadUInt32() / 10.0;
            string name = ReadShort(r), peer = ReadShort(r);
            return new WatchCode(invite, key, session, list, film, name, peer);
        }
        catch { error = "Il codice è rovinato: copialo di nuovo per intero"; return null; }
    }

    private static void WriteShort(BinaryWriter w, string s, int max)
    {
        var b = Encoding.UTF8.GetBytes(s ?? "");
        int len = Math.Min(b.Length, max);
        // Mai a meta' di un carattere UTF-8.
        while (len > 0 && len < b.Length && (b[len] & 0xC0) == 0x80) len--;
        w.Write((byte)len); w.Write(b, 0, len);
    }

    private static string ReadShort(BinaryReader r) => Encoding.UTF8.GetString(r.ReadBytes(r.ReadByte()));

    private static byte[] Combine(byte[] a, byte[] b) { var c = new byte[a.Length + b.Length]; a.CopyTo(c, 0); b.CopyTo(c, a.Length); return c; }

    private static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] FromBase64Url(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        s += (s.Length % 4) switch { 2 => "==", 3 => "=", _ => "" };
        return Convert.FromBase64String(s);
    }
}

/// <summary>
/// Cifratura dei pacchetti: AES-256 in modalita' contatore + HMAC-SHA256 (cifra e poi firma), solo con quello che c'e'
/// in .NET su ogni sistema. Le chiavi (una per verso) vengono dall'accordo ECDH fra le due chiavi dei codici.
/// Ogni pacchetto porta il suo numero: un pacchetto vecchio o ripetuto viene scartato.
/// </summary>
internal sealed class WatchCipher : IDisposable
{
    private const int TagSize = 16;
    private readonly Aes _sendAes, _recvAes;
    private readonly byte[] _sendMac, _recvMac;
    private ulong _sendCounter;
    private ulong _recvHighest;
    private ulong _recvWindow; // bit i = pacchetto (highest - i) gia' visto

    public WatchCipher(byte[] secret, ulong session, bool inviter)
    {
        byte[] Key(string label) => HKDF.Expand(HashAlgorithmName.SHA256, secret, 32,
            Encoding.ASCII.GetBytes("cinecore-watch " + label + " " + session.ToString("x16")));
        var (encA, macA, encB, macB) = (Key("enc a"), Key("mac a"), Key("enc b"), Key("mac b"));
        _sendAes = Aes.Create(); _recvAes = Aes.Create();
        _sendAes.Key = inviter ? encA : encB; _recvAes.Key = inviter ? encB : encA;
        _sendMac = inviter ? macA : macB; _recvMac = inviter ? macB : macA;
        _sendCounter = (ulong)RandomNumberGenerator.GetInt32(1, 1 << 20); // mai zero
    }

    /// <summary>Segreto condiviso dalle due chiavi pubbliche (la propria privata e quella dell'altro).</summary>
    public static byte[] Agree(ECDiffieHellman mine, byte[] otherPublic)
    {
        using var other = ECDiffieHellman.Create();
        other.ImportSubjectPublicKeyInfo(otherPublic, out _);
        return mine.DeriveKeyFromHash(other.PublicKey, HashAlgorithmName.SHA256);
    }

    public byte[] Seal(byte[] plain)
    {
        ulong n;
        lock (_sendAes) n = ++_sendCounter;
        var packet = new byte[1 + 8 + plain.Length + TagSize];
        packet[0] = 0xC7;
        BitConverter.TryWriteBytes(packet.AsSpan(1, 8), n);
        Ctr(_sendAes, n, plain, packet.AsSpan(9, plain.Length));
        var tag = HMACSHA256.HashData(_sendMac, packet.AsSpan(0, 9 + plain.Length));
        tag.AsSpan(0, TagSize).CopyTo(packet.AsSpan(9 + plain.Length));
        return packet;
    }

    public byte[]? Open(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < 1 + 8 + TagSize || packet[0] != 0xC7) return null;
        int len = packet.Length - 9 - TagSize;
        var tag = HMACSHA256.HashData(_recvMac, packet[..(9 + len)]);
        if (!CryptographicOperations.FixedTimeEquals(tag.AsSpan(0, TagSize), packet.Slice(9 + len, TagSize))) return null;
        ulong n = BitConverter.ToUInt64(packet.Slice(1, 8));
        lock (_recvAes)
        {
            if (n > _recvHighest)
            {
                ulong shift = n - _recvHighest;
                _recvWindow = shift >= 64 ? 1 : (_recvWindow << (int)shift) | 1;
                _recvHighest = n;
            }
            else
            {
                ulong back = _recvHighest - n;
                if (back >= 64 || (_recvWindow & (1UL << (int)back)) != 0) return null; // vecchio o ripetuto
                _recvWindow |= 1UL << (int)back;
            }
        }
        var plain = new byte[len];
        Ctr(_recvAes, n, packet.Slice(9, len), plain);
        return plain;
    }

    // Modalita' contatore: blocco = numero del pacchetto (8 byte) + indice del blocco (8 byte), cifrato e messo in XOR.
    private static void Ctr(Aes aes, ulong packet, ReadOnlySpan<byte> input, Span<byte> output)
    {
        int blocks = (input.Length + 15) / 16;
        var counter = new byte[blocks * 16];
        for (int b = 0; b < blocks; b++)
        {
            BitConverter.TryWriteBytes(counter.AsSpan(b * 16, 8), packet);
            BitConverter.TryWriteBytes(counter.AsSpan(b * 16 + 8, 8), (ulong)b);
        }
        byte[] stream;
        lock (aes) stream = aes.EncryptEcb(counter, PaddingMode.None);
        for (int i = 0; i < input.Length; i++) output[i] = (byte)(input[i] ^ stream[i]);
    }

    public void Dispose() { _sendAes.Dispose(); _recvAes.Dispose(); }
}

/// <summary>
/// STUN (RFC 5389), solo la richiesta "Binding": si chiede a un server pubblico da che indirizzo e porta ci vede
/// arrivare. E' l'indirizzo pubblico del router, quello che l'amico deve usare. Si usa lo stesso socket del
/// collegamento, cosi' il router tiene aperta proprio quella porta.
/// </summary>
internal static class Stun
{
    public static readonly string[] Servers = { "stun.l.google.com:19302", "stun1.l.google.com:19302", "stun.cloudflare.com:3478" };
    private const uint Magic = 0x2112A442;

    public static byte[] Request(out byte[] transaction)
    {
        transaction = RandomNumberGenerator.GetBytes(12);
        var p = new byte[20];
        p[0] = 0x00; p[1] = 0x01;           // Binding Request
        p[2] = 0; p[3] = 0;                 // nessun attributo
        p[4] = 0x21; p[5] = 0x12; p[6] = 0xA4; p[7] = 0x42;
        transaction.CopyTo(p, 8);
        return p;
    }

    public static bool IsStun(ReadOnlySpan<byte> p) =>
        p.Length >= 20 && (p[0] & 0xC0) == 0 && p[4] == 0x21 && p[5] == 0x12 && p[6] == 0xA4 && p[7] == 0x42;

    /// <summary>Indirizzo pubblico dalla risposta (XOR-MAPPED-ADDRESS, o MAPPED-ADDRESS dei server vecchi).</summary>
    public static IPEndPoint? Parse(ReadOnlySpan<byte> p, ReadOnlySpan<byte> transaction)
    {
        if (!IsStun(p) || p[0] != 0x01 || p[1] != 0x01) return null; // Binding Success Response
        if (!p.Slice(8, 12).SequenceEqual(transaction)) return null;
        int len = (p[2] << 8) | p[3];
        int pos = 20, end = Math.Min(p.Length, 20 + len);
        IPEndPoint? plain = null;
        while (pos + 4 <= end)
        {
            int type = (p[pos] << 8) | p[pos + 1], alen = (p[pos + 2] << 8) | p[pos + 3];
            var v = p.Slice(pos + 4, Math.Min(alen, end - pos - 4));
            if (v.Length >= 8 && (type == 0x0020 || type == 0x0001))
            {
                bool xor = type == 0x0020;
                int family = v[1];
                int port = (v[2] << 8) | v[3];
                if (xor) port ^= (int)(Magic >> 16);
                byte[]? addr = null;
                if (family == 1 && v.Length >= 8)
                {
                    addr = v.Slice(4, 4).ToArray();
                    if (xor) for (int i = 0; i < 4; i++) addr[i] ^= (byte)(Magic >> (24 - 8 * i));
                }
                else if (family == 2 && v.Length >= 20)
                {
                    addr = v.Slice(4, 16).ToArray();
                    if (xor)
                    {
                        for (int i = 0; i < 4; i++) addr[i] ^= (byte)(Magic >> (24 - 8 * i));
                        for (int i = 0; i < 12; i++) addr[4 + i] ^= transaction[i];
                    }
                }
                if (addr != null)
                {
                    var ep = new IPEndPoint(new IPAddress(addr), port);
                    if (xor) return ep;
                    plain ??= ep;
                }
            }
            pos += 4 + ((alen + 3) & ~3);
        }
        return plain;
    }

    public static IPEndPoint? Resolve(string server)
    {
        try
        {
            var parts = server.Split(':');
            var addrs = Dns.GetHostAddresses(parts[0]);
            foreach (var a in addrs) if (a.AddressFamily == AddressFamily.InterNetwork) return new IPEndPoint(a, int.Parse(parts[1]));
        }
        catch { }
        return null;
    }
}
