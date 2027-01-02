#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace CinecorePlayer2025.Utilities
{
    /// <summary>
    /// [NOI, 2027-01-01] Dice se un nome e' davvero un artista. Nelle etichette dei file finiscono anche programmi ("BD3D2MK3D
    /// 1.35") e cartelle: se Deezer, Apple Music e MusicBrainz non lo conoscono non compare fra gli artisti (i brani restano in Album e
    /// Brani). Un elenco di collaboratori ("A, B, C") che nessuno conosce come artista va sotto il primo, se esiste. Senza rete, o se un servizio non risponde, il nome resta: si toglie solo con almeno due "no" certi.
    /// </summary>
    internal static class MusicArtistDirectory
    {
        /// <summary>As: l'artista principale sotto cui elencarlo, quando il nome intero e' un elenco di collaboratori.</summary>
        private sealed record Entry(bool Found, DateTime CheckedUtc, string? As = null);

        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
        private static readonly ConcurrentDictionary<string, Entry> Known = Load();
        private static readonly ConcurrentDictionary<string, DateTime> RetryAfter = new(StringComparer.Ordinal);
        private static readonly ConcurrentQueue<(string Key, string Name)> Waiting = new();
        private static readonly ConcurrentDictionary<string, byte> Queued = new(StringComparer.Ordinal);
        private static readonly System.Threading.SemaphoreSlim Workers = new(4, 4);
        private static readonly object SaveGate = new();

        /// <summary>Un nome e' stato verificato: gli elenchi si ridisegnano.</summary>
        public static event Action? Changed;

        private static string StorePath => Path.Combine(AppDataPaths.Get(Environment.SpecialFolder.ApplicationData), "CinecorePlayer2025", "music-artists-checked.json");

        /// <summary>Il nome con cui elencarlo; null solo se i servizi non lo conoscono. I nomi nuovi si verificano in sottofondo.</summary>
        public static string? ListedName(string name)
        {
            string key = MusicTextIdentity.ArtistKey(name);
            if (key.Length == 0) return name;
            bool known = Known.TryGetValue(key, out var entry);
            // Un "no" si ricontrolla ogni tanto: l'artista puo' essere stato aggiunto dopo.
            if (!known || !entry!.Found && DateTime.UtcNow - entry.CheckedUtc > TimeSpan.FromDays(30)) Enqueue(key, name);
            return !known ? name : entry!.Found ? entry.As ?? name : null;
        }

        private static void Enqueue(string key, string name)
        {
            if (RetryAfter.TryGetValue(key, out var after) && DateTime.UtcNow < after || !Queued.TryAdd(key, 0)) return;
            Waiting.Enqueue((key, name));
            _ = Task.Run(WorkAsync);
        }

        // Una chiamata per nome in coda, quattro alla volta: chi aspetta MusicBrainz non ferma gli altri.
        private static async Task WorkAsync()
        {
            await Workers.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!Waiting.TryDequeue(out var item)) return;
                Entry? entry = null;
                try { entry = await CheckAsync(item.Name).ConfigureAwait(false); } catch { }
                if (entry != null)
                {
                    Known[item.Key] = entry;
                    if (!entry.Found) Dbg.Log("[ARTISTI] sconosciuto ai servizi, non elencato: " + item.Name, Dbg.LogLevel.Info);
                    Save();
                    try { Changed?.Invoke(); } catch { }
                }
                else RetryAfter[item.Key] = DateTime.UtcNow.AddMinutes(2);
                Queued.TryRemove(item.Key, out _);
                await Task.Delay(150).ConfigureAwait(false);
            }
            finally { Workers.Release(); }
        }

        /// <summary>Null se non si sa (servizi che non rispondono).</summary>
        private static async Task<Entry?> CheckAsync(string artist)
        {
            bool? deezer = await DeezerAsync(artist).ConfigureAwait(false);
            if (deezer == true) return new Entry(true, DateTime.UtcNow);
            // "A, B & C", "A feat. B": i brani vanno sotto il primo, se esiste.
            var parts = Regex.Split(artist, @"\s*(?:,|;|/|&|\bfeat\.?|\bft\.?|\bfeaturing\b|\bwith\b|\bx\b)\s*", RegexOptions.IgnoreCase).Where(p => p.Trim().Length > 1).ToArray();
            string? main = parts.Length > 1 ? parts[0].Trim() : null;
            bool? mainDeezer = main == null ? false : await DeezerAsync(main).ConfigureAwait(false);
            if (deezer == false && mainDeezer == true) return new Entry(true, DateTime.UtcNow, main);
            bool? apple = await AppleAsync(artist).ConfigureAwait(false);
            if (apple == true) return new Entry(true, DateTime.UtcNow);
            bool? mainApple = main == null ? false : await AppleAsync(main).ConfigureAwait(false);
            if (deezer == false && apple == false && mainApple == true) return new Entry(true, DateTime.UtcNow, main);
            // MusicBrainz per ultimo: una richiesta al secondo, in coda con la ricerca delle foto, e spesso occupato. Decide
            // solo se dice di si' o se manca uno degli altri due pareri.
            bool? brainz = await MusicBrainzAsync(artist).ConfigureAwait(false);
            if (brainz == true) return new Entry(true, DateTime.UtcNow);
            bool whole = No(deezer, apple, brainz), first = main == null || No(mainDeezer, mainApple, null);
            return whole && first ? new Entry(false, DateTime.UtcNow) : null;
        }

        private static bool No(params bool?[] answers) => answers.Count(a => a == false) >= 2;

        private static async Task<bool?> AppleAsync(string artist)
        {
            try
            {
                using var doc = JsonDocument.Parse(await Http.GetStringAsync("https://itunes.apple.com/search?entity=musicArtist&limit=25&country=IT&term=" + Uri.EscapeDataString(artist)).ConfigureAwait(false));
                if (!doc.RootElement.TryGetProperty("results", out var list) || list.ValueKind != JsonValueKind.Array) return null;
                string key = MusicTextIdentity.ArtistKey(artist);
                return list.EnumerateArray().Any(a => Same(a, "artistName", key));
            }
            catch { return null; }
        }

        private static bool Same(JsonElement item, string property, string key) =>
            item.TryGetProperty(property, out var name) && name.ValueKind == JsonValueKind.String && MusicTextIdentity.ArtistKey(name.GetString()) == key;

        private static async Task<bool?> DeezerAsync(string artist)
        {
            try
            {
                // Si invia solo il nome dell'artista, come per le foto.
                using var doc = JsonDocument.Parse(await Http.GetStringAsync("https://api.deezer.com/search/artist?limit=25&q=" + Uri.EscapeDataString(artist)).ConfigureAwait(false));
                // Limite di richieste superato: risponde 200 con "error" al posto dei dati.
                if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return null;
                string key = MusicTextIdentity.ArtistKey(artist);
                // Le schede vuote (nessun album) nascono da etichette sbagliate come le nostre.
                return data.EnumerateArray().Any(a => Same(a, "name", key) && (!a.TryGetProperty("nb_album", out var n) || !n.TryGetInt32(out int albums) || albums > 0));
            }
            catch { return null; }
        }

        private static async Task<bool?> MusicBrainzAsync(string artist)
        {
            try
            {
                string? json = null;
                // Spesso risponde "server occupato" (503): qualche altro tentativo, a distanza.
                for (int attempt = 0; attempt < 2 && json == null; attempt++)
                {
                    if (attempt > 0) await Task.Delay(attempt * 2500).ConfigureAwait(false);
                    json = await MusicArtistArtworkService.MusicBrainzSearchAsync(artist).ConfigureAwait(false);
                }
                if (json == null) return null;
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("artists", out var list) || list.ValueKind != JsonValueKind.Array) return null;
                string key = MusicTextIdentity.ArtistKey(artist);
                return list.EnumerateArray().Any(a => Same(a, "name", key) ||
                    a.TryGetProperty("aliases", out var aliases) && aliases.ValueKind == JsonValueKind.Array && aliases.EnumerateArray().Any(x => Same(x, "name", key)));
            }
            catch { return null; }
        }

        private static ConcurrentDictionary<string, Entry> Load()
        {
            try
            {
                if (JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(StorePath)) is { } saved)
                    return new(saved.Where(p => p.Value != null), StringComparer.Ordinal);
            }
            catch { }
            return new(StringComparer.Ordinal);
        }

        private static void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
                lock (SaveGate)
                {
                    string temp = StorePath + ".tmp";
                    File.WriteAllText(temp, JsonSerializer.Serialize(new Dictionary<string, Entry>(Known)));
                    File.Move(temp, StorePath, overwrite: true);
                }
            }
            catch (Exception ex) { Dbg.Warn("[ARTISTI] " + ex.Message); }
        }
    }
}
