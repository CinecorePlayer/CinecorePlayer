#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace CinecorePlayer2025.Utilities
{
    /// <summary>
    /// [NOI, 2026-11-24] Rete di sicurezza della normalizzazione dei nomi (richiesta dell'utente): quando la pulizia del
    /// nome tira a indovinare o la ricerca normale non trova niente, si cercano su TMDb pezzi del nome originale
    /// (MediaNameCleaner.MatchWindows) finche' un risultato ha un titolo, o titolo originale, identico a uno dei pezzi.
    /// Solo corrispondenze dirette: niente somiglianze, cosi' non si sbaglia film.
    /// </summary>
    internal static partial class MovieMetadataService
    {
        private static readonly ConcurrentDictionary<string, (DateTime At, string? Title, int? Year)> DirectMatchMemo =
            new(StringComparer.OrdinalIgnoreCase);

        private const int DirectMatchMaxQueries = 14;
        private static readonly bool DirectMatchDebug = Environment.GetEnvironmentVariable("CINECORE_NAMES_DEBUG") == "1";

        /// <summary>Vero se la pulizia del nome di questo file e' incerta (vedi MediaNameCleaner.CleanMovie).</summary>
        internal static bool IsUncertainMovieName(string filePath)
        {
            try
            {
                MediaNameCleaner.CleanMovie(Path.GetFileNameWithoutExtension(filePath) ?? string.Empty, out bool sure);
                return !sure;
            }
            catch { return false; }
        }

        /// <summary>
        /// Titolo (nella lingua dell'app) e anno del film il cui titolo coincide con un pezzo del nome del file o della
        /// sua cartella; falso se nessun risultato coincide.
        /// </summary>
        internal static bool TryDirectMetadataMatch(string filePath, CancellationToken ct, out string title, out int? year)
        {
            title = string.Empty;
            year = null;
            if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(TmdbApiKey) ||
                TmdbApiKey.StartsWith("INSERISCI_", StringComparison.OrdinalIgnoreCase))
                return false;

            string raw = Path.GetFileNameWithoutExtension(filePath) ?? string.Empty;
            string? folder = null;
            try { folder = Path.GetFileName(Path.GetDirectoryName(filePath)); } catch { }
            string key = raw + "|" + folder + "|" + PreferredTmdbLanguage();
            if (DirectMatchMemo.TryGetValue(key, out var memo) && DateTime.UtcNow - memo.At < TimeSpan.FromHours(6))
            {
                if (memo.Title == null) return false;
                title = memo.Title; year = memo.Year;
                return true;
            }

            var (windows, years) = MediaNameCleaner.MatchWindowsWithStart(raw);
            // Ricerche: i pezzi del file in ordine; il pezzo piu' lungo della cartella subito dopo i primi due (o per
            // primo, se il nome del file e' un segnaposto come "movie").
            var searches = windows.Select(w => w.Text).ToList();
            if (!string.IsNullOrWhiteSpace(folder) && !IsGenericLibraryFolderName(folder!) && !IsDriveLikeFolderName(folder!))
            {
                var (folderWindows, folderYears) = MediaNameCleaner.MatchWindowsWithStart(folder!, 20);
                foreach (var w in folderWindows)
                    if (!windows.Any(x => string.Equals(x.Text, w.Text, StringComparison.OrdinalIgnoreCase))) windows.Add(w);
                foreach (var y in folderYears)
                    if (!years.Contains(y)) years.Add(y);
                if (folderWindows.Count > 0)
                {
                    bool placeholder = MediaNameCleaner.IsPlaceholderName(MediaNameCleaner.CleanMovie(raw).Title);
                    searches.Remove(folderWindows[0].Text);
                    searches.Insert(placeholder ? 0 : Math.Min(2, searches.Count), folderWindows[0].Text);
                }
            }
            if (windows.Count == 0) return false;

            // Ogni pezzo si confronta "schiacciato" (senza accenti, spazi e punteggiatura): "Leon The Professional"
            // coincide con "Leon: The Professional". Vince il pezzo piu' lungo che coincide.
            var collapsed = windows.Select(w => DirectKey(w.Text)).ToList();
            string cleanWhole = DirectKey(MediaNameCleaner.CleanMovie(raw).Title);

            (DirectMatchHit Hit, string Language, int Length)? best = null;
            string preferred = PreferredTmdbLanguage();
            var languages = string.Equals(preferred, "en-US", StringComparison.OrdinalIgnoreCase)
                ? new[] { preferred } : new[] { preferred, "en-US" };
            int longest = collapsed.Max(x => x.Length);

            foreach (string language in languages)
            {
                int queries = 0;
                foreach (var window in searches.Select(text => (Text: text, Start: 0)))
                {
                    if (queries >= DirectMatchMaxQueries) break;
                    ct.ThrowIfCancellationRequested();
                    // Un pezzo non piu' lungo della corrispondenza gia' trovata non puo' migliorarla.
                    if (best is { } b && DirectKey(window.Text).Length <= b.Length) continue;
                    queries++;
                    var hits = DirectMatchSearch(window.Text, language, ct);
                    if (DirectMatchDebug)
                        Console.Error.WriteLine($"[nomi] {language} \"{window.Text}\": " + string.Join(" | ", hits.Take(6).Select(h => $"{h.Title} / {h.OriginalTitle} ({h.Year}, {h.Votes})")));
                    foreach (var hit in hits)
                    {
                        string hitTitle = DirectKey(hit.Title ?? "");
                        string hitOriginal = DirectKey(hit.OriginalTitle ?? "");
                        for (int i = 0; i < collapsed.Count; i++)
                        {
                            string c = collapsed[i];
                            if (c.Length < 3 || (c != hitTitle && c != hitOriginal)) continue;
                            // Una parola sola: solo all'inizio del nome, e solo un film conosciuto o il nome intero
                            // ("Babylon Berlin xyz" non deve diventare "Babylon" per caso).
                            // In seconda posizione ("guarda Inception streaming") solo un film molto conosciuto.
                            if (!windows[i].Text.Contains(' ') &&
                                (c.Length < 5 || windows[i].Start > 1 ||
                                 (windows[i].Start == 0 && c != cleanWhole && hit.Votes < 300) ||
                                 (windows[i].Start == 1 && (c.Length < 6 || hit.Votes < 1000))))
                                continue;
                            // Con un anno nel nome, un omonimo d'altri anni non vale (un anno dentro al titolo non conta).
                            var hints = years.Where(y => !windows[i].Text.Contains(y.ToString(System.Globalization.CultureInfo.InvariantCulture))).ToList();
                            if (hints.Count > 0 && hit.Year is int hy && !hints.Any(y => Math.Abs(y - hy) <= 1)) continue;
                            bool better = best == null || c.Length > best.Value.Length ||
                                          (c.Length == best.Value.Length && hit.Votes > best.Value.Hit.Votes);
                            if (better) best = (hit, language, c.Length);
                        }
                    }
                    if (best is { } done && done.Length >= longest) break;
                }
                if (best is { } full && full.Length >= longest) break;
            }

            if (best is { } found && found.Hit.LocalizedTitle(found.Language, preferred, ct) is { Length: > 0 } localizedTitle)
            {
                title = localizedTitle; year = found.Hit.Year;
                DirectMatchMemo[key] = (DateTime.UtcNow, title, year);
                return true;
            }
            DirectMatchMemo[key] = (DateTime.UtcNow, null, null);
            return false;
        }

        private static readonly System.Text.RegularExpressions.Regex RomanWord =
            new(@"\b(ii|iii|iv|v|vi|vii|viii|ix|x)\b", System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>Chiave di confronto: senza accenti, spazi e punteggiatura, coi numeri romani in cifre ("Parte II" = "parte 2").</summary>
        private static string DirectKey(string value)
        {
            string spaced = NormalizeTitleForComparisonString(value ?? string.Empty);
            spaced = RomanWord.Replace(spaced, m => m.Value switch
            {
                "ii" => "2", "iii" => "3", "iv" => "4", "v" => "5", "vi" => "6", "vii" => "7", "viii" => "8", "ix" => "9", _ => "10",
            });
            return System.Text.RegularExpressions.Regex.Replace(spaced, @"[^\p{L}\p{N}]+", string.Empty);
        }

        private sealed class DirectMatchHit
        {
            public int Id;
            public string? Title, OriginalTitle;
            public int? Year;
            public int Votes;

            /// <summary>Il titolo nella lingua dell'app (trovato in inglese: si chiede quello tradotto).</summary>
            public string LocalizedTitle(string language, string preferred, CancellationToken ct)
            {
                string fallback = Title ?? OriginalTitle ?? string.Empty;
                if (Id <= 0 || string.Equals(language, preferred, StringComparison.OrdinalIgnoreCase)) return fallback;
                try
                {
                    using var detail = GetTmdbResponse($"https://api.themoviedb.org/3/movie/{Id}?api_key={TmdbApiKey}&language={preferred}", ct);
                    if (detail.IsSuccessStatusCode)
                    {
                        using var d = JsonDocument.Parse(detail.Content.ReadAsStringAsync().GetAwaiter().GetResult());
                        if (d.RootElement.TryGetProperty("title", out var t) && t.GetString() is { Length: > 0 } localized)
                            return localized;
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch { }
                return fallback;
            }
        }

        private static List<DirectMatchHit> DirectMatchSearch(string query, string language, CancellationToken ct)
        {
            var hits = new List<DirectMatchHit>();
            try
            {
                string url = $"https://api.themoviedb.org/3/search/movie?api_key={TmdbApiKey}&language={language}&query={Uri.EscapeDataString(query)}";
                using var resp = GetTmdbResponse(url, ct);
                if (!resp.IsSuccessStatusCode) return hits;
                using var doc = JsonDocument.Parse(resp.Content.ReadAsStringAsync().GetAwaiter().GetResult());
                if (!doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array) return hits;
                foreach (var r in results.EnumerateArray().Take(20))
                {
                    var hit = new DirectMatchHit
                    {
                        Title = ReadJsonString(r, "title"),
                        OriginalTitle = ReadJsonString(r, "original_title"),
                        Year = ReadYearFromDate(r, "release_date"),
                    };
                    if (r.TryGetProperty("vote_count", out var votes) && votes.ValueKind == JsonValueKind.Number) votes.TryGetInt32(out hit.Votes);
                    if (r.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number) id.TryGetInt32(out hit.Id);
                    hits.Add(hit);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { }
            return hits;
        }
    }
}
