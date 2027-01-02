using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace CinecoreMac;

/// <summary>Traccia audio scelta dall'utente per ogni film: alla riapertura ("Continua" o da capo) torna quella.</summary>
internal static class FilmTrackStore
{
    public sealed class Entry
    {
        public string Name { get; set; } = "";
        public int Ordinal { get; set; }
        public DateTime Updated { get; set; }
    }

    private const int MaxEntries = 3000;
    private static readonly object Gate = new();
    private static Dictionary<string, Entry>? _entries;
    private static string StorePath => Path.Combine(LibraryStore.AppDataDir, "film-audio-track.json");

    private static Dictionary<string, Entry> Entries()
    {
        if (_entries != null) return _entries;
        try
        {
            if (JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(StorePath)) is { } loaded)
                return _entries = new(loaded, StringComparer.OrdinalIgnoreCase);
        }
        catch { }
        return _entries = new(StringComparer.OrdinalIgnoreCase);
    }

    public static void Set(string key, string name, int ordinal)
    {
        lock (Gate)
        {
            var all = Entries();
            all[key] = new Entry { Name = name, Ordinal = ordinal, Updated = DateTime.UtcNow };
            foreach (string old in all.OrderByDescending(p => p.Value.Updated).Skip(MaxEntries).Select(p => p.Key).ToArray()) all.Remove(old);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
                File.WriteAllText(StorePath + ".tmp", JsonSerializer.Serialize(all));
                File.Move(StorePath + ".tmp", StorePath, true);
            }
            catch (Exception ex) { Console.Error.WriteLine("[traccia] scelta non salvata: " + ex.Message); }
        }
    }

    /// <summary>Nome della traccia ricordata per il film, o null.</summary>
    public static string? NameFor(string key) { lock (Gate) return Entries().TryGetValue(key, out var e) ? e.Name : null; }

    /// <summary>Posto della traccia ricordata nell'elenco di adesso: stesso nome nello stesso posto, stesso nome, stesso posto e lingua.</summary>
    public static int Find(string key, IReadOnlyList<string> names, Func<string, string?> language)
    {
        Entry? e;
        lock (Gate) if (!Entries().TryGetValue(key, out e)) return -1;
        if (e.Ordinal >= 0 && e.Ordinal < names.Count && names[e.Ordinal] == e.Name) return e.Ordinal;
        for (int i = 0; i < names.Count; i++) if (names[i] == e.Name) return i;
        // I nomi cambiano fra un motore e l'altro (LAV, mpv): vale il posto se la lingua coincide, poi la lingua.
        string? lang = language(e.Name);
        if (lang == null) return -1;
        if (e.Ordinal >= 0 && e.Ordinal < names.Count && language(names[e.Ordinal]) == lang) return e.Ordinal;
        for (int i = 0; i < names.Count; i++) if (language(names[i]) == lang) return i;
        return -1;
    }
}
