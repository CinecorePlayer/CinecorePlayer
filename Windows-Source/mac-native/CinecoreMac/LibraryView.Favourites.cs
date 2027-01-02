using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Media;

namespace CinecoreMac;

// [NOI, 2026-11-26] Preferiti con le sottocategorie, come la griglia della Musica: "Film ⌄" in alto a sinistra apre
// Film, Serie TV, Album, Brani, Video, Foto. Un album intero si salva come "album:<chiave>" nello stesso favorites.json
// dei percorsi; da fuori si aggiunge col menu del tasto destro (locandine e album), niente stelle sulle copertine.
internal sealed partial class LibraryView
{
    private const int FavMovies = 0, FavSeries = 1, FavAlbums = 2, FavTracks = 3, FavVideos = 4, FavPhotos = 5;
    private static readonly string[] FavouriteTabs = { "Film", "Serie TV", "Album", "Brani", "Video", "Foto" };
    private static readonly string[] FavouriteCategories = { "Movies", "TV Series", "Music", "Videos", "Photos" };
    private int _favTab;

    private static string AlbumFavouriteKey(Album album) => "album:" + album.Key;

    /// <summary>Titoli preferiti, piu' tutta la musica: gli album si raggruppano sulla libreria intera (stesse chiavi).</summary>
    private static List<LibraryItem> FavouriteItems(IEnumerable<LibraryItem> source) =>
        source.Where(i => i.Category == "Music" || i.Category is "Movies" or "TV Series" or "Videos" or "Photos" && Favorites.Contains(i.Path)).ToList();

    private List<LibraryItem> FavouriteTabItems(int tab)
    {
        switch (tab)
        {
            case FavAlbums:
            {
                var albums = LibraryAlbums().Where(a => Favorites.Contains(AlbumFavouriteKey(a)));
                return albums.SelectMany(a => a.Tracks).ToList();
            }
            case FavTracks: return _items.Where(i => i.Category == "Music" && Favorites.Contains(i.Path)).ToList();
            default:
            {
                string category = tab switch { FavSeries => "TV Series", FavVideos => "Videos", FavPhotos => "Photos", _ => "Movies" };
                return _items.Where(i => i.Category == category && Favorites.Contains(i.Path)).ToList();
            }
        }
    }

    private bool FavouriteTabHasItems(int tab) => tab switch
    {
        FavAlbums => LibraryAlbums().Any(a => Favorites.Contains(AlbumFavouriteKey(a))),
        FavTracks => _items.Any(i => i.Category == "Music" && Favorites.Contains(i.Path)),
        _ => FavouriteTabItems(tab).Count > 0,
    };

    /// <summary>La sezione aperta resta finche' ha qualcosa; altrimenti la prima che ne ha.</summary>
    private void PickFavouriteTab()
    {
        if (FavouriteTabHasItems(_favTab)) return;
        for (int tab = 0; tab < FavouriteTabs.Length; tab++)
            if (FavouriteTabHasItems(tab)) { _favTab = tab; return; }
    }

    private double DrawFavouritesHeader(DrawingContext ctx, Rect content, double top)
    {
        string label = FavouriteTabs[_favTab];
        double pt = Math.Max(12, 17 * _s), tw = Measure(label, pt, DisplaySemibold);
        var kind = new Rect(content.X, top, tw + S(30), S(40));
        Color ink = A(Text, Hover(kind) ? 255 : 230);
        TextAt(ctx, label, pt, DisplaySemibold, ink, new Rect(kind.X, kind.Y, tw + 2, kind.Height));
        Chevron(ctx, kind.X + tw + S(16), kind.Center.Y + S(1), S(5), ink, Math.Max(1.4, S(1.8)));
        _hits.Add(new Hit(kind, "fav-kind"));
        return top + S(52);
    }

    private void OpenFavouritesKindMenu()
    {
        var hit = _hits.LastOrDefault(h => h.Kind == "fav-kind");
        if (hit == null) return;
        var entries = FavouriteTabs.Select((label, i) => new MenuEntry(label, null, () =>
        {
            BeginPageTransition(); _favTab = i; _scroll = _scrollTarget = 0; InvalidateVisual();
        }) { Checked = i == _favTab, Visible = i == _favTab || FavouriteTabHasItems(i) }).ToList<MenuEntry>();
        ShowTextMenu(entries, new Point(hit.Bounds.X, hit.Bounds.Bottom + S(6)));
    }

    private void ToggleFavourite(string key)
    {
        bool added = !Favorites.Contains(key);
        Favorites.Toggle(key);
        Toast?.Invoke(added ? "Aggiunto ai preferiti" : "Tolto dai preferiti");
        if (_category == "Favourites" && _view == "Collection") Reload();
        InvalidateVisual();
    }

    private MenuEntry AlbumFavouriteEntry(Album album)
    {
        string key = AlbumFavouriteKey(album);
        return new MenuEntry(Favorites.Contains(key) ? "Rimuovi dai preferiti" : "Aggiungi ai preferiti", "star", () => ToggleFavourite(key));
    }
}
