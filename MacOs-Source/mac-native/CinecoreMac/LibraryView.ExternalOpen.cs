using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CinecoreMac;

// File aperti dal Finder ("Apri con", doppio clic, trascinati sull'icona) che non sono video (PlayerForm.ExternalOpen di
// Windows): la musica suona dentro la libreria, in Musica; le foto si aprono nel visualizzatore, in Foto.
internal sealed partial class LibraryView
{
    /// <summary>Brani dal Finder: la libreria va in Musica e li suona in coda (quelli gia' in libreria con i loro dati).</summary>
    public void PlayExternalMusic(IReadOnlyList<string> paths)
    {
        var indexed = LibraryStore.Items("Music").ToDictionary(i => i.Path, StringComparer.Ordinal);
        var tracks = paths.Where(File.Exists)
            .Select(p => indexed.TryGetValue(p, out var item) && item.MusicTags?.ReadFromFile == true
                ? item : LibraryStore.ReadMusicItem(p)).ToList();
        if (tracks.Count == 0) return;
        CloseSheetsForExternal();
        Navigate("Music");
        PlayQueue(tracks, 0);
    }

    /// <summary>Si lascia quello che c'era davanti alla pagina: menu, schede, playlist.</summary>
    private void CloseSheetsForExternal()
    {
        if (_menu != null) CloseMenu();
        if (_detail != null) CloseDetail();
        if (_seriesName != null) CloseSeries();
        if (_album != null) CloseAlbum();
        _playlistOpen = null;
    }

    /// <summary>Foto dal Finder: Foto, con il visualizzatore sulla prima (le altre scelte insieme le segue con le frecce).</summary>
    public void OpenExternalPhotos(IReadOnlyList<string> paths)
    {
        // [NOI, 2026-11-24] Una foto sola aperta da Esplora file: anche le altre foto della sua cartella, nell'ordine di
        // Esplora file (per nome, con i numeri in ordine naturale), cosi' le frecce vanno alla precedente e alla successiva.
        string start = paths.Count > 0 ? paths[0] : "";
        if (paths.Count == 1 && File.Exists(start))
        {
            try
            {
                var siblings = Directory.EnumerateFiles(Path.GetDirectoryName(Path.GetFullPath(start)) ?? "")
                    .Where(f => LibraryStore.IsPhotoPath(f) && (File.GetAttributes(f) & (FileAttributes.Hidden | FileAttributes.System)) == 0)
                    .OrderBy(f => Path.GetFileName(f), NaturalNameComparer.Instance).ToList();
                if (siblings.Count > 1) paths = siblings;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        var photos = paths.Where(File.Exists).Select(p => _items.FirstOrDefault(i => i.Path == p) ?? new LibraryItem
        {
            Path = p, Title = Path.GetFileNameWithoutExtension(p), Category = "Photos", ArtPath = p, SortDateUtc = File.GetLastWriteTimeUtc(p),
        }).ToList();
        if (photos.Count == 0) return;
        // Si lascia quello che c'era davanti (schede, menu, musica a schermo intero) e si va in Foto.
        CloseSheetsForExternal();
        if (MusicFullscreenOpen) CloseMusicFullscreen();
        Navigate("Photos");
        int index = Math.Max(0, photos.FindIndex(i => string.Equals(Path.GetFullPath(i.Path), SafeFullPath(start), StringComparison.OrdinalIgnoreCase)));
        // Lo stesso visualizzatore della sezione Foto (miniature, zoom, modifica, menu): prima da fuori si apriva quello
        // vecchio disegnato nella libreria e mancavano pezzi dei comandi.
        if (PhotoViewerRequested != null)
        {
            Console.Error.WriteLine($"[foto] aperte da fuori: {photos.Count} foto, si parte dalla {index + 1}");
            if (_searchBox?.IsFocused == true) SetSearchOpen(false);
            PhotoViewerRequested(photos, index);
            return;
        }
        _photoList = photos; _photoIndex = index; _photoOpenedAt = DateTime.UtcNow;
        Console.Error.WriteLine($"[foto] aperte da fuori: {photos.Count} foto, si parte dalla {index + 1}: " + string.Join(", ", photos.Select(i => Path.GetFileName(i.Path))));
        // Lo stesso visualizzatore delle foto della libreria (capsula di comandi, miniature, frecce): prima si apriva
        // quello vecchio, senza comandi.
        if (PhotoViewerRequested != null) { PhotoViewerRequested(photos, index); InvalidateVisual(); return; }
        _photoList = photos; _photoIndex = index; _photoOpenedAt = DateTime.UtcNow;
        _frames.Start();
        InvalidateVisual();
    }

    /// <summary>CD audio: le tracce come un album (titoli, artista e copertina da MusicBrainz se ci sono).</summary>
    public void PlayAudioCd(MacAudioCd.Disc disc)
    {
        var tracks = disc.Tracks.Select(t => new LibraryItem
        {
            Path = t.Path, Category = "Music", PlaybackCategory = "Musica", Title = t.Title,
            ArtistName = t.Artist.Length > 0 ? t.Artist : null, AlbumArtist = disc.Artist.Length > 0 ? disc.Artist : null,
            AlbumTitle = disc.Album, TrackNumber = t.Number, ArtPath = disc.Cover,
            DurationMinutes = t.Seconds > 0 ? t.Seconds / 60 : null,
            Year = int.TryParse(disc.Year, out int y) ? y : null,
        }).ToList();
        if (tracks.Count == 0) return;
        Navigate("Music");
        PlayQueue(tracks, 0);
    }

}

internal sealed partial class LibraryView
{
    /// <summary>Solo per le prove: apre il menu dell'ordinamento.</summary>
    public void TestOpenSortMenu() => OpenSortMenu();

    private static string SafeFullPath(string path) { try { return Path.GetFullPath(path); } catch { return path; } }

    /// <summary>Ordine dei nomi come Esplora file: "IMG_2" prima di "IMG_10".</summary>
    private sealed class NaturalNameComparer : IComparer<string>
    {
        public static readonly NaturalNameComparer Instance = new();
        public int Compare(string? x, string? y)
        {
            x ??= ""; y ??= "";
            int i = 0, j = 0;
            while (i < x.Length && j < y.Length)
            {
                if (char.IsDigit(x[i]) && char.IsDigit(y[j]))
                {
                    int si = i, sj = j;
                    while (i < x.Length && char.IsDigit(x[i])) i++;
                    while (j < y.Length && char.IsDigit(y[j])) j++;
                    string a = x[si..i].TrimStart('0'), b = y[sj..j].TrimStart('0');
                    int c = a.Length != b.Length ? a.Length.CompareTo(b.Length) : string.CompareOrdinal(a, b);
                    if (c != 0) return c;
                    continue;
                }
                int d = char.ToUpperInvariant(x[i]).CompareTo(char.ToUpperInvariant(y[j]));
                if (d != 0) return d;
                i++; j++;
            }
            return (x.Length - i).CompareTo(y.Length - j);
        }
    }
}
