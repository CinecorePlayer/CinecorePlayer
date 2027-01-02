using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using CinecorePlayer2025.Utilities;

namespace CinecoreMac;

/// <summary>
/// Foto e Video: scelta di piu' elementi (Ctrl+clic, Maiusc+clic per un intervallo, Ctrl+A) e menu del tasto destro
/// per uno o per tutti quelli scelti: preferiti, copia, apri con, nascondi, Cestino.
/// </summary>
internal sealed partial class LibraryView
{
    private readonly HashSet<string> _picked = new(StringComparer.OrdinalIgnoreCase);
    private string? _pickAnchor;

    /// <summary>Le schede di Foto e Video (anche nei Preferiti), non le locandine di Film e Serie.</summary>
    private bool CanPick(Hit hit) => hit.Item != null && _view == "Collection" && hit.Kind switch
    {
        "photo" => true,
        "poster" => UsesTemporalSections(TemporalCategory) && hit.Item.Category == "Videos",
        _ => false,
    };

    private void TogglePick(LibraryItem item)
    {
        if (!_picked.Remove(item.Path)) _picked.Add(item.Path);
        _pickAnchor = item.Path;
        InvalidateVisual();
    }

    private bool ClearPicks()
    {
        if (_picked.Count == 0) return false;
        _picked.Clear(); _pickAnchor = null;
        InvalidateVisual();
        return true;
    }

    private List<LibraryItem> PickOrder() => TemporalSections(CollectionItems()).SelectMany(s => s.Items).ToList();
    private List<LibraryItem> PickedItems() => PickOrder().Where(i => _picked.Contains(i.Path)).ToList();

    /// <summary>Clic su una scheda con Ctrl o Maiusc, o con una scelta gia' iniziata. Vero se il clic e' stato preso.</summary>
    private bool PickPressed(Point p, KeyModifiers keys)
    {
        if (_menu != null || _signIn != null || SheetOpen || PhotoOpen) return false;
        bool add = keys.HasFlag(PlatformKeys.Command), range = keys.HasFlag(KeyModifiers.Shift);
        if (!add && !range && _picked.Count == 0) return false;
        if (HitAt(p) is not { Item: { } item } hit || !CanPick(hit))
        {
            // Un clic altrove (un punto vuoto, un'altra sezione) lascia la scelta.
            if (_picked.Count > 0 && !add && !range) ClearPicks();
            return false;
        }
        if (range && _pickAnchor != null)
        {
            var order = PickOrder();
            int a = order.FindIndex(i => i.Path == _pickAnchor), b = order.FindIndex(i => i.Path == item.Path);
            if (a >= 0 && b >= 0)
            {
                for (int i = Math.Min(a, b); i <= Math.Max(a, b); i++) _picked.Add(order[i].Path);
                InvalidateVisual();
                return true;
            }
        }
        TogglePick(item);
        return true;
    }

    /// <summary>Esc lascia la scelta, Ctrl+A prende tutto, Canc sposta nel Cestino (con conferma).</summary>
    private bool PickKey(KeyEventArgs e)
    {
        if (_view != "Collection" || _menu != null || SheetOpen || PhotoOpen || _searchBox?.IsFocused == true) return false;
        if (e.Key == Key.Escape) return ClearPicks();
        if (!UsesTemporalSections(TemporalCategory)) return false;
        if (e.Key == Key.A && e.KeyModifiers == PlatformKeys.Command)
        {
            foreach (var item in PickOrder()) _picked.Add(item.Path);
            InvalidateVisual();
            return true;
        }
        if (e.Key != Key.Delete || _picked.Count == 0) return false;
        ConfirmTrash(PickedItems(), new Point(Bounds.Width / 2 - S(160), Bounds.Height * .42));
        return true;
    }

    private void DrawPick(DrawingContext ctx, Rect media, LibraryItem item, double radius)
    {
        if (_picked.Count == 0) return;
        bool on = _picked.Contains(item.Path);
        var centre = new Point(media.Right - S(18), media.Y + S(18));
        double r = S(10);
        if (!on)
        {
            ctx.DrawEllipse(B(Color.FromArgb(90, 0, 0, 0)), new Pen(B(Color.FromArgb(210, 255, 255, 255)), 1.5), centre, r, r);
            return;
        }
        ctx.DrawRectangle(B(Color.FromArgb(46, 255, 255, 255)), new Pen(Brushes.White, 2.5), media.Deflate(1.2), radius, radius);
        ctx.DrawEllipse(Brushes.White, null, centre, r, r);
        var tick = new Pen(B(Color.FromRgb(18, 20, 24)), Math.Max(1.6, S(2)), lineCap: PenLineCap.Round);
        var knee = new Point(centre.X - r * .1, centre.Y + r * .36);
        ctx.DrawLine(tick, new Point(centre.X - r * .46, centre.Y + r * .02), knee);
        ctx.DrawLine(tick, knee, new Point(centre.X + r * .48, centre.Y - r * .34));
    }

    // ------------------------------------------------------------------ menu
    private MenuEntry OpenWithMenu(string path)
    {
        var entry = new MenuEntry("Apri con", "openwith") { Children = new() };
        foreach (var (name, app) in MacFileActions.OpenWithApps(path).Take(12))
            entry.Children.Add(new MenuEntry(name, null, () => MacFileActions.OpenWith(app, path)));
        return entry;
    }

    private void CopyPaths(IEnumerable<string> paths) =>
        _ = TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(string.Join(Environment.NewLine, paths));

    private List<MenuEntry> PhotoMenu(LibraryItem item, Point at)
    {
        bool file = !item.IsNetwork && !item.Path.Contains("://", StringComparison.Ordinal) && File.Exists(item.Path);
        var entries = new List<MenuEntry> { new("Apri", "play", () => OpenPhoto(item)) };
        if (file) entries.Add(new MenuEntry("Modifica", "edit", () => PhotoEditRequested?.Invoke(item.Path)));
        entries.Add(new MenuEntry(Favorites.Contains(item.Path) ? "Rimuovi dai preferiti" : "Aggiungi ai preferiti", "star", () => ToggleFavourite(item.Path)));
        if (file)
        {
            entries.Add(new MenuEntry("Copia", "copy", () => MacFileActions.CopyImage(item.Path)));
            entries.Add(new MenuEntry("Copia percorso", "copy", () => CopyPaths(new[] { item.Path })));
            entries.Add(new MenuEntry("Condividi", "share", () => { if (TopLevel.GetTopLevel(this) is { } top) MacFileActions.Share(top, item.Path, new Rect(at, new Size(1, 1))); }));
            entries.Add(OpenWithMenu(item.Path));
            entries.Add(new MenuEntry("Imposta come sfondo della scrivania", "monitor", () => MacImageInfo.SetDesktopPicture(item.Path)));
            entries.Add(new MenuEntry("Stampa…", "print", () => MacFileActions.Print(item.Path)));
            entries.Add(new MenuEntry("Mostra nel Finder", "folder", () => RevealFile(item.Path)));
        }
        entries.Add(new MenuEntry("Seleziona", null, () => TogglePick(item)));
        entries.Add(new MenuEntry("Nascondi dalla libreria", "hide", () => HideItem(item, false)));
        if (file) entries.Add(new MenuEntry("Sposta nel Cestino", "trash", () => ConfirmTrash(new[] { item }, at)));
        return entries;
    }

    private static string CountOf(IReadOnlyList<LibraryItem> items) =>
        items.Count == 1 ? "“" + Path.GetFileName(items[0].Path) + "”" : items.Count + " " + L10n.T(items.All(i => i.Category == "Photos") ? "foto" : items.All(i => i.Category == "Videos") ? "video" : "elementi");

    private List<MenuEntry> PickedMenu(Point at)
    {
        var items = PickedItems();
        string count = CountOf(items);
        bool allFavourite = items.All(i => Favorites.Contains(i.Path));
        var entries = new List<MenuEntry>
        {
            new((allFavourite ? L10n.T("Rimuovi dai preferiti") : L10n.T("Aggiungi ai preferiti")) + "  " + count, "star", () =>
            {
                foreach (var i in items) if (Favorites.Contains(i.Path) == allFavourite) Favorites.Toggle(i.Path);
                ClearPicks(); Reload();
            }),
            new("Copia percorso", "copy", () => { CopyPaths(items.Select(i => i.Path)); ClearPicks(); }),
        };
        if (items.All(i => i.Category == "Videos")) entries.Insert(1, AddToPlaylistMenu(items.ToArray()));
        entries.Add(new MenuEntry(L10n.T("Nascondi dalla libreria") + "  " + count, "hide", () =>
        {
            foreach (var i in items) HiddenLibraryStore.Hide(new List<string> { i.Path }, i.Title);
            ClearPicks(); Reload();
        }));
        var files = items.Where(i => !i.IsNetwork && File.Exists(i.Path)).ToList();
        if (files.Count > 0) entries.Add(new MenuEntry(L10n.T("Sposta nel Cestino") + "  " + CountOf(files), "trash", () => ConfirmTrash(files, at)));
        entries.Add(new MenuEntry("Annulla selezione", null, () => ClearPicks()));
        return entries;
    }

    /// <summary>Conferma con lo stesso menu di testo, poi il Cestino (da cui si recupera).</summary>
    private void ConfirmTrash(IReadOnlyList<LibraryItem> items, Point at)
    {
        if (items.Count == 0) return;
        // Dopo la chiusura del menu da cui arriva la richiesta.
        DispatcherTimer.RunOnce(() => ShowTextMenu(new List<MenuEntry>
        {
            new(L10n.T("Sposta nel Cestino") + "  " + CountOf(items), "trash", () => TrashItems(items)),
            new("Annulla", null, () => { }),
        }, at), TimeSpan.FromMilliseconds(_menu != null || _menuCloseAt != default ? 200 : 1));
    }

    private void TrashItems(IReadOnlyList<LibraryItem> items)
    {
        ClearPicks();
        var paths = items.Select(i => i.Path).ToList();
        var categories = items.Select(i => i.Category).Distinct().ToList();
        if (_detail != null && paths.Contains(_detail.Path)) CloseDetail();
        _ = Task.Run(async () =>
        {
            int failed = paths.Count(p => !MacFileActions.Trash(p));
            if (failed > 0) Console.Error.WriteLine($"[libreria] Cestino: {failed} file su {paths.Count} non spostati");
            foreach (var category in categories) await LibraryStore.ScanAsync(category);
            Dispatcher.UIThread.Post(Reload);
        });
    }

    internal void TestPick(string spec)
    {
        var order = PickOrder();
        foreach (var n in spec.Split(',')) if (int.TryParse(n, out int i) && i < order.Count) TogglePick(order[i]);
    }
}
