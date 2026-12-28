#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace CinecorePlayer2025.Utilities;

/// <summary>
/// [NOI, 2026-11-24] Titolo e anno di un film dal nome del file, per la libreria e per i file aperti da fuori. Prima si
/// tagliava al primo anno trovato (1917 (2019) diventava "anno 1917, titolo vuoto"), si perdevano sigle e possessivi
/// scritti coi punti (L.A.Confidential, Schindler.s.List) e si rifaceva il maiuscolo di tutto ("The Lord Of The Rings").
/// Regole: l'anno fra parentesi vince; altrimenti l'ultimo anno prima della roba da release (mai la prima parola, che puo'
/// essere il titolo: 1917, 2012, 300); si taglia alla prima parola da release sicura (1080p, x265, BluRay, DTS, ITA...),
/// le parole incerte (3D, Extended, Web, Cam...) solo se seguite da altra roba da release; il maiuscolo si rifa' solo se il
/// nome era tutto minuscolo o tutto maiuscolo.
/// </summary>
internal static class MediaNameCleaner
{
    private static readonly Regex StrongNoise = new(
        @"^(?:\d{3,4}[pi]|\d{3,4}x\d{3,4}|[248]k|uhd|fhd|qhd|uhdr|full-?hd|\d{2}mm|" +
        @"x\.?26[456]|h\.?26[456]|hevc|avc|xvid|divx|av1|vp9|mpeg-?2|1[02]-?bits?|8-?bits?|hdr10(?:\+|plus|p)?|hdr|dolby-?vision|dovi|hlg|sdr|" +
        @"blu-?ray|bdrip|brrip|bd-?remux|bdmux|bdrmux|remux|web-?dl|webdl|webrip|web-?rip|hdtv|pdtv|dvdrip|dvdscr|dvd[59r]?|hdrip|hd-?rip|microhd|" +
        @"telesync|hdts|hdcam|camrip|telecine|screener|dvdscreener|r5|vhsrip|" +
        @"amzn|nf|netflix|dsnp|hmax|atvp|pcok|pmtp|itunes|" +
        @"aac(?:2\.0|5\.1)?|ac-?3|e-?ac-?3|ddp?\+?(?:[257]\.[01])?|dd[257]\.[01]|ddp[257]|dts(?:-?hd|-?x|-?ma|-?es|hdma)?|truehd|atmos|flac|mp3|opus|lpcm|pcm|" +
        @"[257]\.[01]|" +
        @"ita|eng|fre|fra|ger|deu|spa|esp|por|rus|jpn|kor|chi|chs|cht|hin|" +
        @"dual-?audio|dubbed|subbed|subs?ita|subeng|sub-?ita|sub-?eng|softsubs?|hardsubs?|vostfr|vost|vff|truefrench|" +
        @"rerip|unrated|remastered|criterion|open-?matte|" +
        @"h-?sbs|hsbs|half-?sbs|full-?sbs|fullsbs|h-?ou|hou|half-?ou|" +
        @"upscaled?|\d{2,3}fps|yts(?:\.\w+)?|yify|rarbg|eztv|ettv|tgx|" +
        @"\d+kbps|\d+mbps|kbps|mbps)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // Parole che possono stare in un titolo (Step Up 3D, Charlotte's Web, The Real...): da release solo se seguite da altro.
    private static readonly Regex WeakNoise = new(
        @"^(?:3d|sbs|ou|tab|web|hd|sd|ts|tc|cam|scr|bd|dv|ma|vf|multi|dual|sub|subs|dub|ai|real|final|" +
        @"french|german|italian|english|spanish|japanese|chinese|korean|hindi|italiano|inglese|ita-eng|eng-ita|dl|b&w|v\d)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // Note di versione: in coda al titolo non stanno mai bene (Gladiator Extended, Oppenheimer IMAX), si tolgono sempre.
    private static readonly Regex TailNote = new(
        @"^(?:proper|repack|internal|limited|complete|hybrid|nordic|extended|uncut|unrated|restored|remastered|imax|criterion|" +
        @"sample|trailer|teaser|official|ufficiale|fixed|sync|synced|ita|eng|ita-eng|eng-ita|hdr|3d|hsbs|sbs|hd|remaster|roadshow|dl)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex Edition = new(
        @"(?ix)(?:^|\s)(?:the\s+)?(?:director'?s?\s*'?s?\s+cut|directors\s+cut|extended\s+(?:cut|edition|version)|theatrical\s+(?:cut|edition|version)|" +
        @"final\s+cut|special\s+edition|ultimate\s+(?:cut|edition)|collector'?s?\s+edition|criterion\s+(?:collection|edition)|" +
        @"\d{1,2}(?:th|st|nd|rd)\s+anniversary(?:\s+edition)?|anniversary\s+edition|remastered\s+edition|unrated\s+(?:cut|edition)|" +
        @"versione\s+(?:estesa|integrale|cinematografica|restaurata)|edizione\s+(?:speciale|integrale|restaurata)|single[\s-]take|" +
        @"open\s+matte|imax\s+(?:edition|version|enhanced)|version\s+longue|criterion|remastered)(?=\s|$)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly HashSet<string> SmallWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "the", "and", "or", "of", "in", "on", "at", "to", "for", "by", "with", "from", "vs", "nor", "but",
        "di", "del", "della", "dello", "dei", "degli", "delle", "da", "dal", "e", "il", "lo", "la", "le", "gli", "un", "una", "uno",
        "in", "per", "con", "su", "nel", "nella", "al", "alla", "de", "el", "los", "las", "y", "du", "des", "et", "der", "die", "das", "und",
    };

    private const string AccentFrom = "ÀÁÂÃÄÅÇÈÉÊËÌÍÎÏÑÒÓÔÕÖØÙÚÛÜÝàáâãäåçèéêëìíîïñòóôõöøùúûüýÿĀāĂăĄąĆćĈĉĊċČčĎďĐđĒēĔĕĖėĘęĚěĜĝĞğĠġĢģĤĥĦħĨĩĪīĬĭĮįİıĴĵĶķĹĺĻļĽľĿŀŁłŃńŅņŇňŉŌōŎŏŐőŔŕŖŗŘřŚśŜŝŞşŠšŢţŤťŦŧŨũŪūŬŭŮůŰűŲųŴŵŶŷŸŹźŻżŽž";
    private const string AccentTo   = "AAAAAACEEEEIIIINOOOOOOUUUUYaaaaaaceeeeiiiinoooooouuuuyyAaAaAaCcCcCcCcDdDdEeEeEeEeEeGgGgGgGgHhHhIiIiIiIiIiJjKkLlLlLlLlLlNnNnNnnOoOoOoRrRrRrSsSsSsSsTtTtTtUuUuUuUuUuUuWwYyYZzZzZz";

    /// <summary>
    /// [NOI, 2026-11-24] Lettere senza accenti, a tabella: l'app gira con InvariantGlobalization e li' string.Normalize
    /// non scompone le lettere accentate, cosi' "Léon" e "Leon" non combaciavano mai nei confronti dei titoli.
    /// Anche ß, æ, œ diventano ss, ae, oe.
    /// </summary>
    public static string FoldDiacritics(string value)
    {
        if (string.IsNullOrEmpty(value)) return value ?? string.Empty;
        bool ascii = true;
        foreach (char c in value) if (c > 127) { ascii = false; break; }
        if (ascii) return value;
        var sb = new System.Text.StringBuilder(value.Length + 4);
        foreach (char c in value)
        {
            if (c <= 127) { sb.Append(c); continue; }
            int at = AccentFrom.IndexOf(c);
            if (at >= 0) { sb.Append(AccentTo[at]); continue; }
            switch (c)
            {
                case 'ß': sb.Append("ss"); break;
                case 'æ': sb.Append("ae"); break;
                case 'Æ': sb.Append("AE"); break;
                case 'œ': sb.Append("oe"); break;
                case 'Œ': sb.Append("OE"); break;
                case 'þ': sb.Append("th"); break;
                case 'ð': sb.Append('d'); break;
                case '’': case '‘': case '`': case '´': sb.Append('\''); break;
                default:
                    // Segni combinanti (accenti gia' staccati): via.
                    if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
                        sb.Append(c);
                    break;
            }
        }
        return sb.ToString();
    }

    /// <summary>Titolo pulito e anno (se c'e') dal nome del file senza estensione.</summary>
    public static (string Title, int? Year) CleanMovie(string rawName) => CleanMovie(rawName, out _);

    /// <summary>
    /// Come sopra; <paramref name="sure"/> falso quando la pulizia tira a indovinare: niente anno, nessuna parola da
    /// release dove tagliare e un titolo lungo (o un segnaposto). Allora conviene la ricerca per corrispondenza diretta
    /// (<see cref="MatchWindows"/>).
    /// </summary>
    public static (string Title, int? Year) CleanMovie(string rawName, out bool sure)
    {
        sure = true;
        string s = (rawName ?? string.Empty).Trim();
        if (s.Length == 0) { sure = false; return (s, null); }
        int maxYear = DateTime.Now.Year + 1;

        s = s.Replace('–', '-').Replace('—', '-').Replace('【', '[').Replace('】', ']').Replace('「', '[').Replace('」', ']')
             .Replace('（', '(').Replace('）', ')').Replace("&amp;", "&");
        // Copie fatte da Windows o dal browser: "Film - Copia", "Film (1)", "Film copy 2".
        s = Regex.Replace(s, @"(?i)\s*[-_ ]\s*(?:copia|copy|kopie|copie)(?:\s*\(?\d{1,2}\)?)?\s*$", "");
        s = Regex.Replace(s, @"\s*\(\d{1,2}\)\s*$", "");
        // Siti in testa: "www.Sito.org - Film", "Sito.com - Film".
        s = Regex.Replace(s, @"(?i)^\s*www\.[\w-]+(?:\.[\w-]+)*\.[a-z]{2,6}\s*[-_.\s]*", "");
        s = Regex.Replace(s, @"(?i)^\s*[\w-]+\.(?:com|net|org|to|ws|cc|tv|club|xyz|info)\s+-\s+", "");
        s = Regex.Replace(s, @"(?i)^\s*\[\s*(?:www\.)?[\w-]+\.(?:com|net|org|to|ws|cc|tv|club|xyz|info|ag|mx|lt|am|se)\s*\]\s*[-_.\s]*", "");
        // Numerazione delle raccolte: "01 - Il Padrino", "02. Il Padrino Parte II".
        s = Regex.Replace(s, @"^\s*\d{1,3}\s+-\s+(?=\S)|^\s*\d{2,3}\.\s+(?=\p{L})", "");

        // Etichette fra parentesi in testa ([YTS.MX], [SubsPlease]); "(500) Days of Summer" resta.
        string? leadingTag = null;
        while (true)
        {
            var m = Regex.Match(s, @"^\s*[\[\{]([^\]\}]*)[\]\}]\s*[-_.]*\s*");
            if (!m.Success || m.Length >= s.Length) break;
            leadingTag ??= m.Groups[1].Value.Trim();
            s = s.Substring(m.Length);
        }

        // Anno fra parentesi: vince sugli altri; il titolo e' quello che c'e' prima (o dopo, se l'anno e' in testa).
        int? year = null;
        string titlePart = s;
        var bracketYears = Regex.Matches(s, @"[\(\[\{]\s*((?:19|20)\d{2})\s*[\)\]\}]");
        foreach (Match m in bracketYears.Cast<Match>().Reverse())
        {
            int y = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            if (y < 1880 || y > maxYear) continue;
            string before = s.Substring(0, m.Index);
            if (HasLetters(StripBrackets(before)) || Regex.IsMatch(before, @"\d")) { year = y; titlePart = before; break; }
            string after = s.Substring(m.Index + m.Length);
            if (HasLetters(StripBrackets(after))) { year = y; titlePart = after; break; }
        }

        bool dotted = false;
        titlePart = NormalizeSeparators(titlePart, ref dotted);
        // Le altre parentesi: alternativi, qualita', gruppi. "(500)" in testa resta.
        string? keepLead = Regex.Match(titlePart, @"^\(\d{1,4}\)").Success ? Regex.Match(titlePart, @"^\(\d{1,4}\)").Value : null;
        if (keepLead != null) titlePart = titlePart.Substring(keepLead.Length);
        string? firstBracket = Regex.Match(titlePart, @"[\[\(\{]([^\]\)\}]+)[\]\)\}]") is { Success: true } fb ? fb.Groups[1].Value.Trim() : null;
        titlePart = Regex.Replace(titlePart, @"[\[\(\{][^\]\)\}]*[\]\)\}]", " ");
        titlePart = Regex.Replace(titlePart, @"[\[\]\(\)\{\}]", " ");
        if (keepLead != null) titlePart = keepLead + " " + titlePart;

        var tokens = titlePart.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        int tokenCount = tokens.Count;
        int cut = tokens.Count;
        for (int i = 0; i < tokens.Count; i++)
        {
            if (IsStrongNoise(tokens[i])) { cut = i; break; }
            if (i > 0 && (IsWeakNoise(tokens[i]) || TailNote.IsMatch(tokens[i].Trim('-', '.'))) && FollowedByNoise(tokens, i)) { cut = i; break; }
        }
        // Anno senza parentesi: l'ultimo prima del taglio, mai la prima parola.
        if (year == null)
            for (int i = cut - 1; i >= 1; i--)
                if (IsYear(tokens[i], maxYear, out int y)) { year = y; cut = i; break; }
        // Gruppo attaccato col trattino alla roba da release ("x264-GROUP") gia' tagliato; trattino finale tolto.
        tokens = tokens.Take(cut).ToList();
        // Parole incerte in coda senza anno ("Film Extended", "Film ITA-ENG"): via.
        while (tokens.Count > 1 && (year == null && TailNote.IsMatch(tokens[^1].Trim('-', '.')) || tokens[^1] is "-" or "~" or "|" or "@"))
            tokens.RemoveAt(tokens.Count - 1);

        string title = string.Join(' ', tokens);
        // Edizioni: "Director's Cut", "Extended Edition", "Versione estesa"... (non in testa: "Final Cut" e' un titolo).
        var ed = Edition.Match(title);
        if (ed.Success && ed.Index > 0) title = title.Substring(0, ed.Index);
        if (dotted) title = RestoreDots(title);
        title = Regex.Replace(title, @"\s+", " ").Trim(' ', '-', '_', ':', ',', '~', '|', '+');
        // Il punto finale resta solo dopo una sigla o un'abbreviazione (S.W.A.T., Mulholland Dr.).
        if (title.EndsWith('.') && !Regex.IsMatch(title, @"(?:\b\p{L}\.|\b(?:Mr|Mrs|Ms|Dr|St|Jr|Sr|Vs|Vol|Pt)\.)$")) title = title.TrimEnd('.').TrimEnd();
        // Se il nome era solo parentesi ("[REC]") o solo roba da release, si usa la prima parentesi.
        if (!HasLettersOrDigits(title))
        {
            string? fallback = leadingTag ?? firstBracket;
            title = fallback != null && HasLettersOrDigits(fallback) ? (leadingTag != null ? "[" + fallback + "]" : fallback) : Regex.Replace(rawName.Replace('.', ' ').Replace('_', ' '), @"\s+", " ").Trim();
        }
        title = FixCasing(title);
        int words = title.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        sure = !IsPlaceholderName(title) && HasLetters(title) &&
               (year != null || cut < tokenCount || leadingTag != null || words <= 3);
        return (title, year);
    }

    /// <summary>
    /// Pezzi del nome originale da cercare per corrispondenza diretta: ogni sequenza di parole che
    /// parte dalle prime posizioni (un sito, un gruppo o un numero in testa si saltano cosi'), senza parole da release
    /// ai bordi. Anni trovati nel nome a parte, per scegliere fra omonimi.
    /// </summary>
    public static (List<string> Windows, List<int> Years) MatchWindows(string rawName, int maxWindows = 60)
    {
        var (windows, years) = MatchWindowsWithStart(rawName, maxWindows);
        return (windows.Select(w => w.Text).ToList(), years);
    }

    private static readonly Regex SequelMarker = new(@"(?i)^(?:\d{1,2}|ii|iii|iv|vi|vii|viii|ix|parte|part|pt|chapter|capitolo|cap|vol|volume|episodio|episode)$", RegexOptions.Compiled);

    /// <summary>Come <see cref="MatchWindows"/>, con la posizione della prima parola di ogni pezzo.</summary>
    public static (List<(string Text, int Start)> Windows, List<int> Years) MatchWindowsWithStart(string rawName, int maxWindows = 60)
    {
        int maxYear = DateTime.Now.Year + 1;
        var words = Regex.Split(rawName ?? string.Empty, @"[\s._\[\]\(\)\{\}+,;~|]+|(?<=\S)-(?=\S)|\s-\s")
            .Select(w => w.Trim('-', '\'', '"'))
            .Where(w => w.Length > 0)
            .ToList();
        var years = new List<int>();
        // Mai la prima parola: "2001 Odissea nello spazio" non e' un film del 2001.
        for (int i = words.Count > 1 ? 1 : 0; i < words.Count; i++)
            if (IsYear(words[i], maxYear, out int y) && !years.Contains(y)) years.Add(y);
        // Dal primo pezzo da release in poi non c'e' piu' titolo (se non e' la prima parola).
        int end = words.Count;
        for (int i = 1; i < words.Count; i++)
            if (IsStrongNoise(words[i])) { end = i; break; }

        var windows = new List<(string Text, int Length, int Start)>();
        for (int start = 0; start < Math.Min(8, end); start++)
            for (int len = Math.Min(9, end - start); len >= 1; len--)
            {
                var part = words.Skip(start).Take(len).ToList();
                if (IsStrongNoise(part[0]) || IsStrongNoise(part[^1])) continue;
                if (part.All(p => p.All(char.IsDigit))) continue;
                // L'anno in coda resta fuori dal titolo ("Arrival 2016"), in testa no ("2001 Odissea nello spazio").
                if (len > 1 && IsYear(part[^1], maxYear, out _)) continue;
                // Un pezzo che lascia fuori il numero del seguito ("Il Padrino" da "Il Padrino parte 2") darebbe il film sbagliato.
                if (start + len < end && SequelMarker.IsMatch(words[start + len])) continue;
                string text = string.Join(' ', part);
                if (text.Count(char.IsLetterOrDigit) < 3) continue;
                if (windows.Any(w => string.Equals(w.Text, text, StringComparison.OrdinalIgnoreCase))) continue;
                windows.Add((text, len, start));
            }
        // Prima tutto quello che parte dall'inizio, accorciando dalla coda; poi saltando una parola in testa, e cosi' via.
        var ordered = windows.OrderBy(w => w.Start).ThenByDescending(w => w.Length).Select(w => (w.Text, w.Start)).Take(maxWindows).ToList();
        return (ordered, years);
    }

    /// <summary>Il nome e' un segnaposto (movie, video_ts, title_t00, 00001, hash) e va preso dalla cartella.</summary>
    public static bool IsPlaceholderName(string cleanedTitle)
    {
        string t = (cleanedTitle ?? "").Trim();
        if (t.Length == 0) return true;
        return Regex.IsMatch(t, @"(?ix)^(?:movie|film|video|main|feature|main\s*feature|sample|index|title\s*t?\d+|t\d{2}|vts\s*\d+\s*\d+|video\s*ts|bdmv|stream|0\d{1,5}|\d{5,6}|[0-9a-f]{8,}|c\d{4}|mvi\s*\d+|dsc\s*\d+|clip\s*\d+|track\s*\d+|episode\s*\d+|part\s*\d+|cd\s*\d|disc\s*\d|dvd\s*\d?)$");
    }

    private static string NormalizeSeparators(string s, ref bool dotted)
    {
        s = s.Replace('_', ' ');
        // Solo trattini come separatori: "Parasite-2019-1080p" (un trattino solo e' parte del titolo: Spider-Man).
        if (!s.Contains(' ') && !s.Contains('.') && s.Count(c => c == '-') >= 2) s = s.Replace('-', ' ');
        int spaces = s.Count(c => c == ' '), dots = Regex.Matches(s, @"(?<=[\p{L}\p{N}\)\]])\.(?=[\p{L}\p{N}\(\[])").Count;
        // Punti come separatori (Film.Titolo.2019): diventano spazi; i punti dopo un'abbreviazione con spazi (Mr. Fox) restano.
        if (dots >= 1 && dots >= spaces)
        {
            dotted = true;
            // "5.1" e "2.0" (audio) e "H.264" restano interi: servono a riconoscerli come release.
            const char keep = '․';
            s = Regex.Replace(s, @"(?<=(?:^|[^\d.])[257])\.(?=[01](?!\d))", keep.ToString());
            s = Regex.Replace(s, @"(?<=\b[hHxX])\.(?=26[456])", keep.ToString());
            s = s.Replace('.', ' ').Replace(keep, '.');
        }
        else
        {
            // Nome con gli spazi ma la coda coi punti: "Mr. Fox 2009.1080p.BluRay".
            s = Regex.Replace(s, @"(?<=\b(?:19|20)\d{2})\.(?=\S)", " ");
            s = Regex.Replace(s, @"(?i)\.(?=(?:\d{3,4}[pi]|[xh]\.?26[45]|hevc|bluray|blu-ray|web|hdtv|dvdrip|bdrip|brrip|remux|uhd|hdr|ita|eng|ac3|dts|aac|multi)\b)", " ");
        }
        s = Regex.Replace(s, @"(?<=\p{L})\(", " (");
        s = Regex.Replace(s, @"(?<=\S)\+(?=\S)", " ");
        s = Regex.Replace(s, @"\s+-\s*|\s*-\s+", " - ");
        return Regex.Replace(s, @"\s+", " ").Trim();
    }

    /// <summary>Dopo aver tolto i punti: sigle (L A Confidential -> L.A. Confidential) e possessivi (Schindler s List).</summary>
    /// <summary>Sigle, possessivi ed elisioni persi togliendo i punti (per i titoli delle serie e degli episodi).</summary>
    public static string RestoreDottedWords(string s) => RestoreDots(s);

    /// <summary>Maiuscole rifatte solo se il testo e' tutto minuscolo o tutto maiuscolo.</summary>
    public static string SmartCase(string s) => FixCasing(s);

    private static string RestoreDots(string s)
    {
        // Prima le contrazioni (I m, Don t, Ocean s), poi le sigle: "I m" non e' "I.M.".
        s = Regex.Replace(s, @"(?<=\p{L}{2}) s(?= |$)", "'s");
        s = Regex.Replace(s, @"(?<=\b(?:[Dd]on|[Cc]an|[Ww]on|[Ii]sn|[Dd]oesn|[Dd]idn|[Ww]asn|[Aa]ren|[Cc]ouldn|[Ss]houldn|[Ww]ouldn|[Hh]aven|[Aa]in)) t(?= |$)", "'t");
        s = Regex.Replace(s, @"\b([Ii]|[Yy]ou|[Ww]e|[Tt]hey) (ll|re|ve|m|d)(?= |$)", "$1'$2");
        // Elisioni italiane e francesi: "dell Anello", "L Ultimo", "D Artagnan".
        s = Regex.Replace(s, @"(?<![\p{L}'])([Dd]ell|[Nn]ell|[Dd]all|[Ss]ull|[LlDd]) (?=[AEIOUaeiouÀ-ÖØ-öø-ÿHh]\p{L})", "$1'");
        s = Regex.Replace(s, @"(?<![\p{L}\p{N}'])(?:\p{L} )+\p{L}(?![\p{L}\p{N}'])", m =>
        {
            var letters = m.Value.Split(' ');
            return letters.Length >= 2 ? string.Join(".", letters) + "." : m.Value;
        });
        s = Regex.Replace(s, @"(?<=\b(?:Mr|Mrs|Ms|Dr|St|Jr|Sr|Vs|Vol|Pt))(?= |$)", ".");
        s = Regex.Replace(s, @"\.\.(?= |$)", ".");
        return s;
    }

    private static string FixCasing(string title)
    {
        var letters = title.Where(char.IsLetter).ToList();
        if (letters.Count == 0) return title;
        bool allLower = letters.All(char.IsLower), allUpper = letters.All(char.IsUpper);
        int longWords = Regex.Matches(title, @"\p{L}{3,}").Count;
        if (!(allLower || allUpper && longWords >= 2)) return title;
        var words = title.ToLowerInvariant().Split(' ');
        for (int i = 0; i < words.Length; i++)
        {
            string w = words[i];
            if (w.Length == 0) continue;
            bool afterBreak = i == 0 || words[i - 1].EndsWith(':') || words[i - 1] == "-";
            if (Regex.IsMatch(w, @"^(?:i{1,3}|iv|v|vi{1,3}|ix|x|xi{1,2})[:,]?$", RegexOptions.CultureInvariant) && !(w is "i" && !afterBreak && i > 0 && words.Length > 1 && i < words.Length - 1))
            { words[i] = w.ToUpperInvariant(); continue; }
            if (!afterBreak && SmallWords.Contains(w.TrimEnd(':', ','))) continue;
            words[i] = Capitalize(w);
        }
        return string.Join(' ', words);
    }

    private static string Capitalize(string w)
    {
        // "spider-man" -> "Spider-Man", "l.a." -> "L.A.", "o'brien" -> "O'Brien".
        var chars = w.ToCharArray();
        bool start = true;
        for (int i = 0; i < chars.Length; i++)
        {
            if (char.IsLetter(chars[i])) { if (start) chars[i] = char.ToUpperInvariant(chars[i]); start = false; }
            else if (chars[i] is '-' or '.' or '/') start = true;
            else if (chars[i] == '\'' && i == 1) start = true;
        }
        return new string(chars);
    }

    private static bool IsStrongNoise(string token)
    {
        string t = token.Trim('-', '.', ',', '~');
        if (t.Length == 0) return false;
        if (StrongNoise.IsMatch(t)) return true;
        // "x264-GROUP", "DTS-HD.MA", "WEB-DL": la parte prima del trattino.
        int dash = t.IndexOf('-');
        return dash > 0 && StrongNoise.IsMatch(t.Substring(0, dash)) && !Regex.IsMatch(t.Substring(0, dash), @"^\d");
    }

    private static bool IsWeakNoise(string token)
    {
        string t = token.Trim('-', '.', ',', '~');
        return t.Length > 0 && WeakNoise.IsMatch(t);
    }

    private static bool FollowedByNoise(List<string> tokens, int i)
    {
        for (int k = i + 1; k < tokens.Count && k <= i + 3; k++)
        {
            string t = tokens[k];
            if (t is "-" or "~" or "|") continue;
            return IsStrongNoise(t) || IsWeakNoise(t) || TailNote.IsMatch(t.Trim('-', '.'));
        }
        return false;
    }

    private static bool IsYear(string token, int maxYear, out int year)
    {
        year = 0;
        string t = token.Trim('-', '.', ',', '(', ')', '[', ']');
        return t.Length == 4 && int.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out year) && year >= 1880 && year <= maxYear;
    }

    private static string StripBrackets(string s) => Regex.Replace(s, @"[\[\(\{][^\]\)\}]*[\]\)\}]", " ");
    private static bool HasLetters(string s) => s.Any(char.IsLetter);
    private static bool HasLettersOrDigits(string s) => s.Any(char.IsLetterOrDigit);
}
