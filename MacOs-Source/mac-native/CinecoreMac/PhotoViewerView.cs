using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace CinecoreMac;

/// <summary>Visore con barre fuori dalla foto e presentazione a tutta finestra.</summary>
internal sealed class PhotoViewerView : Grid
{
    public event Action? Closed;
    public event Action<string>? EditRequested;
    public event Action<string>? Deleted;
    /// <summary>Menu di testo dell'app (Altro, conferma del Cestino); il punto e' il bordo destro dell'elenco.</summary>
    public event Action<IReadOnlyList<MenuEntry>, Point>? MenuRequested;

    /// <summary>Tasto destro sulla foto: lo stesso menu, nel punto del clic.</summary>
    public event Action<IReadOnlyList<MenuEntry>, Point>? PointMenuRequested;

    private List<LibraryItem> _items = new();
    private int _index;
    private double _zoom = 1;
    private int _rotation, _exifTurns;
    private bool _flip;
    private Vector _pan;
    private Point? _drag;
    private readonly DispatcherTimer _slideshow, _idle;

    private readonly Panel _stage = new() { ClipToBounds = true, Background = Brushes.Transparent };
    private readonly Image _image = new() { Stretch = Stretch.Uniform, RenderTransformOrigin = RelativePoint.Center };
    private readonly TextBlock _subtitle, _zoomText, _toast;
    private readonly Border _header, _footer, _prevHost, _nextHost, _toastHost, _infoHost;
    private readonly Button _playButton, _shareButton, _moreButton, _favButton, _infoButton, _editButton;
    private readonly PhotoStrip _strip = new();
    private TextBlock _unreadable = null!;
    private readonly Border _playDivider;
    private const double FooterTall = 138, FooterShort = 60;
    private readonly PhotoHistogram _histogram = new();
    private readonly StackPanel _infoRows = new() { Spacing = 17 };
    private readonly Dictionary<string, Bitmap> _cache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Bitmap> _thumbCache = new(StringComparer.Ordinal);
    private int _loadJob, _infoJob;
    private bool _infoOpen, _menuOpen, _immersive;

    public bool IsOpen => IsVisible;
    public string? CurrentPath => _items.Count > 0 ? _items[_index].Path : null;

    private readonly PhotoUi.Banner _banner = new() { IsHitTestVisible = false };
    private readonly HashSet<string> _thumbLoads = new(StringComparer.Ordinal);

    public PhotoViewerView()
    {
        IsVisible = false; Focusable = true; ClipToBounds = true;
        Background = PhotoUi.Canvas;
        Styles.Add(PhotoUi.Styles());
        _stage.Children.Add(_image);
        Children.Add(_banner);
        _unreadable = PhotoUi.Label("Non riesco ad aprire la foto", 15, FontWeight.SemiBold, PhotoUi.Soft);
        _unreadable.HorizontalAlignment = HorizontalAlignment.Center; _unreadable.VerticalAlignment = VerticalAlignment.Center;
        _unreadable.IsVisible = false;
        _stage.Children.Add(_unreadable);
        Children.Add(_stage);

        _subtitle = PhotoUi.Label("", 16, FontWeight.SemiBold, PhotoUi.Ink);
        _subtitle.HorizontalAlignment = HorizontalAlignment.Center;
        _subtitle.VerticalAlignment = VerticalAlignment.Center;
        var back = PhotoUi.IconButton("arrow-left", "Torna alle foto (Esc)", Close);
        _favButton = PhotoUi.IconButton("heart", "Aggiungi ai preferiti (F)", ToggleFavorite, 19);
        _infoButton = PhotoUi.IconButton("info", "Informazioni (I)", ToggleInfo, 19);
        _shareButton = PhotoUi.IconButton("share", "Condividi", Share, 19);
        _moreButton = PhotoUi.IconButton("ellipsis", "Altro", ShowMore);
        _editButton = PhotoUi.ActionButton("sliders-horizontal", "Modifica", Edit, primary: true);
        ToolTip.SetTip(_editButton, L10n.T("Modifica (E)"));
        // In alto: indietro a sinistra, data al centro, azioni sulla foto a destra.
        back.HorizontalAlignment = HorizontalAlignment.Left;
        var actions = PhotoUi.Row(_favButton, _shareButton, _infoButton, _moreButton, _editButton);
        actions.Spacing = 6;
        _editButton.Margin = new Thickness(10, 0, 0, 0);
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        _header = new Border
        {
            Height = 64, VerticalAlignment = VerticalAlignment.Top,
            Padding = new Thickness(OperatingSystem.IsMacOS() ? 88 : 22, 0, 22, 0),
            Child = new Grid { Children = { back, _subtitle, actions } }
        };

        _playButton = PhotoUi.IconButton("play", "Presentazione (Spazio)", ToggleSlideshow, 18);
        _strip.Picked += GoTo;
        _strip.Picture = ThumbFor;
        _strip.VerticalAlignment = VerticalAlignment.Top;
        _zoomText = PhotoUi.Label("100%", 13, FontWeight.SemiBold, PhotoUi.Ink);
        var reset = PhotoUi.TextButton("", ResetView);
        reset.Content = _zoomText; reset.Width = 58; reset.Height = 36;
        reset.HorizontalContentAlignment = HorizontalAlignment.Center; reset.Padding = new Thickness(0);
        ToolTip.SetTip(reset, L10n.T("Adatta alla finestra (0)"));
        // In basso due righe centrate: le miniature da sole e sotto un'unica barra di comandi.
        var tools = PhotoUi.Row(
            PhotoUi.IconButton("rotate-ccw", "Ruota a sinistra (⇧R)", () => Rotate(-1), 18),
            PhotoUi.IconButton("rotate-cw", "Ruota a destra (R)", () => Rotate(1), 18),
            PhotoUi.IconButton("flip-horizontal-2", "Rifletti (H)", Flip, 18),
            PhotoUi.Divider(),
            PhotoUi.IconButton("zoom-out", "Riduci (−)", () => Zoom(1 / 1.25), 18),
            reset,
            PhotoUi.IconButton("zoom-in", "Ingrandisci (+)", () => Zoom(1.25), 18),
            _playDivider = PhotoUi.Divider(),
            _playButton,
            PhotoUi.IconButton("maximize", "Solo foto (Tab)", ToggleImmersive, 18));
        tools.HorizontalAlignment = HorizontalAlignment.Center;
        tools.VerticalAlignment = VerticalAlignment.Bottom;
        tools.Margin = new Thickness(0, 0, 0, 12);
        _footer = new Border
        {
            Height = FooterTall, VerticalAlignment = VerticalAlignment.Bottom,
            Child = new Grid { Children = { _strip, tools } }
        };

        _prevHost = Arrow("chevron-left", "Foto precedente (←)", -1);
        _nextHost = Arrow("chevron-right", "Foto successiva (→)", 1);
        var infoTitle = PhotoUi.Label("Istogramma", 23, FontWeight.SemiBold, PhotoUi.Ink);
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 13, Children = {
            infoTitle, PhotoUi.Label("Luma   ·   0 – 255", 13, FontWeight.Medium, PhotoUi.Soft), _histogram, PhotoUi.Label("Informazioni", 19, FontWeight.SemiBold, PhotoUi.Ink), _infoRows } };
        _infoHost = new Border
        {
            Width = 326, IsVisible = false, HorizontalAlignment = HorizontalAlignment.Left,
            Background = Brushes.Transparent,
            Child = new ScrollViewer { VerticalAlignment = VerticalAlignment.Center, Content = info, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }
        };
        _toast = PhotoUi.Label("", 13, FontWeight.SemiBold, Brushes.White);
        _toastHost = new Border { Child = _toast, Background = PhotoUi.MessageShade() };
        _toastHost.Padding = new Thickness(108, 58);
        _toastHost.HorizontalAlignment = HorizontalAlignment.Center; _toastHost.VerticalAlignment = VerticalAlignment.Bottom;
        _toastHost.Margin = new Thickness(0, 0, 0, 53);
        _toastHost.IsVisible = false; _toastHost.IsHitTestVisible = false;

        Children.Add(_prevHost); Children.Add(_nextHost);
        Children.Add(_header); Children.Add(_footer); Children.Add(_infoHost); Children.Add(_toastHost);
        _slideshow = new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Background, (_, _) =>
        {
            if (_index >= _items.Count - 1) { StopSlideshow(); return; }
            Step(1);
        });
        _idle = new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Background, (_, _) => { if (!_header.IsPointerOver && !_footer.IsPointerOver) SetChrome(false); });
        _slideshow.Stop(); _idle.Stop();
        _stage.SizeChanged += (_, _) => { ApplyTransform(); LoadCurrent(); };
        SizeChanged += (_, _) => LayoutViewer();
    }

    /// <summary>Freccia sopra la foto: solo il segno, con un'ombra morbida dietro che la stacca dalle foto chiare.</summary>
    private Border Arrow(string icon, string tip, int delta)
    {
        var b = PhotoUi.IconButton(icon, tip, () => Step(delta), 30);
        b.Width = b.Height = 64;
        b.Foreground = Brushes.White;
        b.Effect = new DropShadowEffect { BlurRadius = 10, OffsetX = 0, OffsetY = 0, Color = Colors.Black, Opacity = .8 };
        b.HorizontalAlignment = HorizontalAlignment.Center; b.VerticalAlignment = VerticalAlignment.Center;
        return new Border
        {
            Background = Brushes.Transparent, Child = b, Width = 104, Height = 150,
            VerticalAlignment = VerticalAlignment.Center, Opacity = 0, IsHitTestVisible = false,
            HorizontalAlignment = delta < 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right,
            Transitions = new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(150) } }
        };
    }

    private void LayoutViewer()
    {
        double side = _infoOpen ? Math.Clamp(Bounds.Width * .38, 332, 720) : 0;
        bool full = _immersive || _slideshow.IsEnabled;
        _banner.IsVisible = !full;
        _header.Background = _footer.Background = full ? PhotoUi.Canvas : Brushes.Transparent;
        _infoHost.Background = full ? PhotoUi.Canvas : Brushes.Transparent;
        _stage.Margin = full ? new Thickness(0, 0, side, 0) : new Thickness(28, 66, 28 + side, _footer.Height + 14);
        PlaceInfo();
        double middle = full ? 0 : 66 - _footer.Height - 14;
        _prevHost.Margin = new Thickness(full ? 0 : 20, Math.Max(0, middle), 0, Math.Max(0, -middle));
        _nextHost.Margin = new Thickness(0, Math.Max(0, middle), side + (full ? 0 : 20), Math.Max(0, -middle));
        // Data, carosello e comandi: sull'asse della finestra, a tutta larghezza.
        _subtitle.MaxWidth = Math.Clamp(Bounds.Width - 2 * 330, 110, 520);
        _histogram.Height = Math.Clamp(Bounds.Height * .205, 112, 256);
    }

    /// <summary>Istogramma e informazioni al centro esatto dello spazio fra il bordo destro della foto e quello della finestra.</summary>
    private void PlaceInfo()
    {
        if (!_infoOpen || Bounds.Width < 10) return;
        var m = _stage.Margin;
        double w = Math.Max(1, Bounds.Width - m.Left - m.Right), h = Math.Max(1, Bounds.Height - m.Top - m.Bottom), right = m.Left + w;
        if (_image.Source?.Size is { Width: > 0, Height: > 0 } size)
        {
            bool turned = ((_rotation + _exifTurns) & 1) == 1;
            double iw = turned ? size.Height : size.Width, ih = turned ? size.Width : size.Height;
            right = m.Left + (w + iw * Math.Min(w / iw, h / ih)) / 2;
        }
        double gap = Bounds.Width - right, panel = Math.Clamp(gap - 2 * 44, 280, 600);
        _infoHost.Width = panel;
        _infoHost.Margin = new Thickness(Math.Max(0, right + (gap - panel) / 2), m.Top, 0, m.Bottom);
    }

    private void ToggleImmersive()
    {
        if (_slideshow.IsEnabled) StopSlideshow();
        _immersive = !_immersive;
        if (_immersive && _infoOpen) ToggleInfo();
        LayoutViewer();
        SetChrome(!_immersive);
    }

    // ------------------------------------------------------------------ apertura e navigazione
    public void Open(IReadOnlyList<LibraryItem> items, int index)
    {
        _items = items.ToList();
        _index = Math.Clamp(index, 0, Math.Max(0, _items.Count - 1));
        IsVisible = true;
        Opacity = 0;
        Transitions = new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(200) } };
        // Il visore compare insieme alla prima immagine (miniatura o foto), non prima: si vedevano i comandi su un fondo
        // nero e poi la foto di colpo (il "lampeggio" entrando in una foto). Al massimo si aspetta 350 ms.
        _revealPending = true;
        DispatcherTimer.RunOnce(Reveal, TimeSpan.FromMilliseconds(350));
        Focus();
        _immersive = false; _menuOpen = false;
        ShowCurrent();
        if (!_infoOpen && (TopLevel.GetTopLevel(this)?.ClientSize.Width ?? Bounds.Width) >= 1000) ToggleInfo();
        SetChrome(true);
    }

    private bool _revealPending;
    private void Reveal()
    {
        _banner.Show(_image.Source);
        _histogram.Read(_image.Source as Bitmap);
        PlaceInfo();
        if (!_revealPending || !IsVisible) return;
        _revealPending = false;
        Opacity = 1;
    }

    public void Close()
    {
        if (!IsVisible) return;
        StopSlideshow();
        _idle.Stop();
        _infoButton.Classes.Remove("on");
        _infoOpen = false; _infoHost.IsVisible = false;
        IsVisible = false;
        _loadJob++;
        _toastHost.IsVisible = false;
        _banner.Show(null);
        _image.Source = null;
        foreach (var b in _cache.Values) b.Dispose();
        _cache.Clear();
        foreach (var b in _thumbCache.Values) b.Dispose();
        _thumbCache.Clear();
        _stripItems = null;
        Closed?.Invoke();
    }

    private void Step(int delta)
    {
        if (_items.Count == 0) return;
        int next = Math.Clamp(_index + delta, 0, _items.Count - 1);
        if (next == _index) return;
        _index = next;
        ShowCurrent();
    }

    private void GoTo(int index)
    {
        if (index == _index || index < 0 || index >= _items.Count) return;
        _index = index;
        ShowCurrent();
    }

    private void ShowCurrent()
    {
        if (_items.Count == 0) { Close(); return; }
        var item = _items[_index];
        _image.Source = null;
        _banner.Show(null);
        _zoom = 1; _rotation = 0; _flip = false; _pan = default;
        _exifTurns = ExifTurns(item.Path);

        string date = "";
        if (item.SortDateUtc > DateTime.MinValue.AddDays(1))
        {
            // L'app gira senza dati di cultura (InvariantGlobalization): i mesi in italiano si scrivono qui.
            var d = item.SortDateUtc.ToLocalTime();
            string[] months = { "gennaio", "febbraio", "marzo", "aprile", "maggio", "giugno", "luglio", "agosto", "settembre", "ottobre", "novembre", "dicembre" };
            date = $"{d.Day} {L10n.T(months[d.Month - 1])} {d.Year}, {d.Hour:00}:{d.Minute:00}";
        }
        _subtitle.Text = date.Length>0 ? date : L10n.T("Foto");
        _playButton.IsVisible = _items.Count > 1;
        _footer.Height = _items.Count > 1 ? FooterTall : FooterShort;
        LayoutViewer();
        bool local = !item.Path.Contains("://", StringComparison.Ordinal);
        _shareButton.IsEnabled = _moreButton.IsEnabled = _editButton.IsEnabled = local;
        RefreshFavorite();
        RefreshArrows();
        ApplyTransform();
        BuildThumbs();
        LoadCurrent();
        if (_infoOpen) LoadInfo();
    }

    /// <summary>Quarti di giro dall'EXIF (le foto del telefono salvate di lato): letti dall'intestazione, senza decodificare.</summary>
    private static int ExifTurns(string path)
    {
        try
        {
            if (path.Contains("://", StringComparison.Ordinal)) return 0;
            if (HeicPhotos.Is(path)) return 0; // gia' girata nella copia
            using var codec = SkiaSharp.SKCodec.Create(path);
            return codec?.EncodedOrigin switch
            {
                SkiaSharp.SKEncodedOrigin.RightTop => 1, SkiaSharp.SKEncodedOrigin.BottomRight => 2, SkiaSharp.SKEncodedOrigin.LeftBottom => 3, _ => 0,
            };
        }
        catch { return 0; }
    }

    // ------------------------------------------------------------------ immagini (in sottofondo, alla misura dello schermo)
    private void LoadCurrent()
    {
        if (!IsVisible || _items.Count == 0) return;
        var item = _items[_index];
        _unreadable.IsVisible = false;
        double scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 2;
        int width = (int)Math.Clamp(Math.Ceiling(Math.Max(_stage.Bounds.Width, _stage.Bounds.Height) * scaling * Math.Min(_zoom, 2.5) / 256) * 256, 512, 6144);
        string key = item.Path + "|" + width;
        int job = ++_loadJob;
        // Subito la miniatura (se c'e'), poi la foto alla misura giusta.
        if (_cache.TryGetValue(key, out var ready)) { _image.Source = ready; Reveal(); PreloadNeighbours(width); return; }
        if (_thumbCache.TryGetValue(item.ArtPath ?? item.Path, out var thumb)) { _image.Source = thumb; Reveal(); }
        _ = Task.Run(() => Decode(item.Path, width)).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            if (t.Result is not { } bmp)
            {
                // File rovinato: lo si dice (prima restava il nero, o la foto di prima sotto al nome nuovo).
                if (job == _loadJob && IsVisible) { _image.Source = null; _unreadable.IsVisible = true; Reveal(); }
                return;
            }
            if (!IsVisible || job != _loadJob) { bmp.Dispose(); return; }
            // Remember puo' restituire la copia gia' in cache (stessa foto decodificata anche dal precaricamento):
            // si mostra sempre quella, mai una bitmap che e' appena stata liberata.
            var kept = Remember(key, bmp);
            _image.Source = kept;
            Reveal();
            PreloadNeighbours(width);
        }));
    }

    private void PreloadNeighbours(int width)
    {
        int job = _loadJob;
        foreach (int near in new[] { _index + 1, _index - 1 })
        {
            if (near < 0 || near >= _items.Count) continue;
            string path = _items[near].Path, key = path + "|" + width;
            if (_cache.ContainsKey(key)) continue;
            _ = Task.Run(() => Decode(path, width)).ContinueWith(t => Dispatcher.UIThread.Post(() =>
            {
                if (t.Result is { } bmp) { if (IsVisible && job == _loadJob) Remember(key, bmp); else bmp.Dispose(); }
            }));
        }
    }

    private Bitmap Remember(string key, Bitmap bmp)
    {
        // Scorrendo veloce con le frecce la stessa foto arriva due volte (foto corrente + precaricamento dei vicini).
        // Prima si liberava quella vecchia, che poteva essere proprio quella a schermo: crash nel layout (Bitmap.Size).
        if (_cache.TryGetValue(key, out var old))
        {
            if (!ReferenceEquals(old, bmp)) bmp.Dispose();
            return old;
        }
        _cache[key] = bmp;
        // Tre misure grandi al massimo (corrente e vicine): la memoria non cresce scorrendo centinaia di foto.
        while (_cache.Count > 4)
        {
            var drop = _cache.FirstOrDefault(p => !ReferenceEquals(p.Value, _image.Source) && !ReferenceEquals(p.Value, bmp));
            if (drop.Value == null) break;
            _cache.Remove(drop.Key);
            drop.Value.Dispose();
        }
        return bmp;
    }

    private static Bitmap? Decode(string path, int width)
    {
        try
        {
            if (path.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                string? file = NetworkStore.CachedArtAsync(path).GetAwaiter().GetResult();
                if (file == null) return null;
                path = file;
            }
            path = HeicPhotos.Readable(path);
            using var fs = File.OpenRead(path);
            return Bitmap.DecodeToWidth(fs, width, BitmapInterpolationMode.HighQuality);
        }
        catch { return null; }
    }

    // ------------------------------------------------------------------ miniature
    private List<LibraryItem>? _stripItems;
    private int _stripCount;

    private void BuildThumbs()
    {
        _strip.IsVisible = _items.Count > 1;
        bool fresh = !ReferenceEquals(_stripItems, _items) || _stripCount != _items.Count;
        _stripItems = _items; _stripCount = _items.Count;
        _strip.Show(_items, _index, fresh);
    }

    private Bitmap? ThumbFor(LibraryItem item)
    {
        string source = item.ArtPath ?? item.Path;
        if (_thumbCache.TryGetValue(source, out var ready)) return ready;
        if (!_thumbLoads.Add(source)) return null;
        _ = Task.Run(() => Decode(source, 256)).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            if (t.Result is not { } bmp) return; // illeggibile: resta segnata, non si riprova a ogni disegno
            _thumbLoads.Remove(source);
            if (!IsVisible || _thumbCache.ContainsKey(source)) { bmp.Dispose(); return; }
            _thumbCache[source] = bmp;
            if (_thumbCache.Count > 160)
            {
                var (first, last) = _strip.Visible;
                var keep = _items.Skip(first).Take(last - first + 1).Select(i => i.ArtPath ?? i.Path).ToHashSet(StringComparer.Ordinal);
                var drop = _thumbCache.FirstOrDefault(p => !keep.Contains(p.Key) && p.Value != _image.Source && p.Value != _banner.Source);
                if (drop.Value != null) { _thumbCache.Remove(drop.Key); drop.Value.Dispose(); }
            }
            _strip.InvalidateVisual();
        }));
        return null;
    }

    // ------------------------------------------------------------------ zoom, rotazione, spostamento
    private void Zoom(double factor)
    {
        double before = _zoom;
        _zoom = Math.Clamp(_zoom * factor, 1, 8);
        if (_zoom <= 1.001) { _zoom = 1; _pan = default; }
        if (Math.Abs(before - _zoom) > 0.001) { ApplyTransform(); if (_zoom > 1.6) LoadCurrent(); }
    }

    private void Rotate(int direction) { _rotation = ((_rotation + direction) % 4 + 4) % 4; _pan = default; ApplyTransform(); }

    private void Flip() { _flip = !_flip; ApplyTransform(); }

    private void ResetView() { _zoom = 1; _rotation = 0; _flip = false; _pan = default; ApplyTransform(); }

    private void ApplyTransform()
    {
        int turns = (_rotation + _exifTurns) % 4;
        // Di lato la foto si adatta con i lati scambiati: l'immagine si dimensiona al riquadro "girato".
        var box = _stage.Bounds.Size;
        bool quarter = turns % 2 == 1;
        _image.Width = quarter ? box.Height : box.Width;
        _image.Height = quarter ? box.Width : box.Height;
        _image.HorizontalAlignment = HorizontalAlignment.Center; _image.VerticalAlignment = VerticalAlignment.Center;
        _image.Margin = new Thickness(quarter ? (box.Width - box.Height) / 2 : 0, quarter ? (box.Height - box.Width) / 2 : 0, quarter ? (box.Width - box.Height) / 2 : 0, quarter ? (box.Height - box.Width) / 2 : 0);
        _image.RenderTransform = new TransformGroup
        {
            Children = { new ScaleTransform(_flip ? -_zoom : _zoom, _zoom), new RotateTransform(90 * turns), new TranslateTransform(_pan.X, _pan.Y) },
        };
        _zoomText.Text = $"{Math.Round(_zoom * 100)}%";
        _stage.Cursor = _zoom > 1 ? new Cursor(StandardCursorType.SizeAll) : Cursor.Default;
        RefreshArrows();
    }

    private void RefreshArrows()
    {
        bool whole = _zoom <= 1;
        _prevHost.IsVisible = whole && _index > 0;
        _nextHost.IsVisible = whole && _index < _items.Count - 1;
    }

    // ------------------------------------------------------------------ preferiti e informazioni
    private void ToggleFavorite()
    {
        if (_items.Count == 0) return;
        string path = _items[_index].Path;
        Favorites.Toggle(path);
        RefreshFavorite();
        Toast(Favorites.Contains(path) ? "Aggiunta ai preferiti" : "Tolta dai preferiti");
    }

    private void RefreshFavorite()
    {
        bool on = _items.Count > 0 && Favorites.Contains(_items[_index].Path);
        _favButton.Classes.Set("love", on);
        ToolTip.SetTip(_favButton, L10n.T(on ? "Togli dai preferiti (F)" : "Aggiungi ai preferiti (F)"));
    }

    private void ToggleInfo()
    {
        _infoOpen = !_infoOpen;
        _infoHost.IsVisible = _infoOpen;
        LayoutViewer();
        if (_infoOpen) _infoButton.Classes.Add("on"); else _infoButton.Classes.Remove("on");
        if (_infoOpen) LoadInfo();
    }

    private void LoadInfo()
    {
        if (_items.Count == 0) return;
        var item = _items[_index];
        int job = ++_infoJob;
        _infoRows.Children.Clear();
        _infoRows.Children.Add(InfoRow("image", item.Title, Path.GetFileName(item.Path)));
        if (item.Path.Contains("://", StringComparison.Ordinal)) return;
        _ = Task.Run(() => MacImageInfo.Read(item.Path)).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            if (job != _infoJob || t.Result is not { } info) return;
            _infoRows.Children.Clear();
            _infoRows.Children.Add(InfoRow("image", Path.GetFileName(item.Path), MacImageInfo.SizeLine(info)));
            if (MacImageInfo.TakenLine(info) is { } taken) _infoRows.Children.Add(InfoRow("calendar", L10n.T("Scattata il"), taken));
            if (MacImageInfo.CameraLine(info) is { } camera) _infoRows.Children.Add(InfoRow("camera", camera, info.Lens));
            var metrics = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*,*") };
            var count = 0;
            void Metric(string value,string label)
            {
                var cell = new StackPanel { Spacing = 4, Children = {
                    PhotoUi.Label(value,17,FontWeight.SemiBold,PhotoUi.Ink),
                    PhotoUi.Label(label,12,FontWeight.Normal,PhotoUi.Soft) } };
                Grid.SetColumn(cell,count++);
                metrics.Children.Add(cell);
            }
            if (info.FocalLength is > 0) Metric($"{info.FocalLength:0.#}", "mm");
            if (info.FNumber is > 0) Metric($"ƒ/{info.FNumber:0.#}", "Apertura");
            if (info.Exposure is > 0) Metric(info.Exposure >= 1 ? $"{info.Exposure:0.#}" : $"1/{1/info.Exposure:0}", "Tempo (s)");
            if (info.Iso is > 0) Metric($"{info.Iso:0}","ISO");
            if (count>0) _infoRows.Children.Insert(0,metrics);
            if (MacImageInfo.PlaceLine(info) is { } place && info.Latitude is { } lat && info.Longitude is { } lon)
            {
                var row = InfoRow("map-pin", place, L10n.T("Apri in Mappe"));
                row.Cursor = new Cursor(StandardCursorType.Hand);
                row.PointerPressed += (_, e) => { e.Handled = true; MacImageInfo.OpenInMaps(lat, lon); };
                _infoRows.Children.Add(row);
            }
            var folder = InfoRow("folder-open", L10n.T(OperatingSystem.IsWindows() ? "Mostra in Esplora file" : "Mostra nel Finder"), Path.GetDirectoryName(item.Path));
            folder.Cursor = new Cursor(StandardCursorType.Hand);
            folder.PointerPressed += (_, e) => { e.Handled = true; MacFileActions.RevealInFinder(item.Path); };
            _infoRows.Children.Add(folder);
        }));
    }

    private static Control InfoRow(string icon, string title, string? detail)
    {
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var t = PhotoUi.Label(title, 13, FontWeight.SemiBold, PhotoUi.Ink); t.TextWrapping = TextWrapping.Wrap; t.MaxLines = 2;
        text.Children.Add(t);
        if (!string.IsNullOrWhiteSpace(detail)) { var d = PhotoUi.Label(detail!, 12, FontWeight.Normal, PhotoUi.Soft); d.TextWrapping = TextWrapping.Wrap; d.MaxLines = 2; text.Children.Add(d); }
        var glyph = new IconView(icon) { Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 0, 0) };
        var row = new DockPanel { Background = Brushes.Transparent };
        var box = new Border { Width = 30, Child = glyph };
        DockPanel.SetDock(box, Dock.Left);
        row.Children.Add(box);
        row.Children.Add(text);
        return row;
    }

    // ------------------------------------------------------------------ presentazione
    private void ToggleSlideshow()
    {
        if (_slideshow.IsEnabled) { StopSlideshow(); return; }
        if (_items.Count < 2) return;
        if (_infoOpen) ToggleInfo();
        if (_index == _items.Count - 1) GoTo(0);
        _slideshow.Start();
        LayoutViewer();
        ((IconView)_playButton.Content!).Name2 = "pause";
        ToolTip.SetTip(_playButton, L10n.T("Ferma la presentazione (Spazio)"));
        SetChrome(false);
    }

    private void StopSlideshow()
    {
        _slideshow.Stop();
        if (IsVisible) { LayoutViewer(); SetChrome(true); }
        ((IconView)_playButton.Content!).Name2 = "play";
        ToolTip.SetTip(_playButton, L10n.T("Presentazione (Spazio)"));
    }

    // ------------------------------------------------------------------ azioni
    private string? LocalPath()
    {
        if (_items.Count == 0) return null;
        string path = _items[_index].Path;
        if (path.Contains("://", StringComparison.Ordinal) || !File.Exists(path)) { Toast("Disponibile solo per le foto salvate sul computer"); return null; }
        return path;
    }

    private void Edit()
    {
        if (LocalPath() is not { } path) return;
        StopSlideshow();
        EditRequested?.Invoke(path);
    }

    private void Share()
    {
        if (LocalPath() is not { } path || TopLevel.GetTopLevel(this) is not { } top) return;
        StopSlideshow();
        var origin = _shareButton.TranslatePoint(default, top) ?? default;
        MacFileActions.Share(top, path, new Rect(origin, _shareButton.Bounds.Size));
    }

    /// <summary>Altro: il menu di testo dell'app, allineato a destra sopra il pulsante.</summary>
    private void ShowMore() => ShowMore(null);

    private void ShowMore(Point? at)
    {
        if (LocalPath() is not { } path) return;
        StopSlideshow();
        var openWith = new MenuEntry("Apri con") { Children = new() };
        foreach (var (name, app) in MacFileActions.OpenWithApps(path).Take(12))
            openWith.Children.Add(new MenuEntry(name, null, () => MacFileActions.OpenWith(app, path)));
        var entries = new List<MenuEntry>
        {
            new("Copia", "copy", () => Toast(MacFileActions.CopyImage(path) ? "Foto copiata negli appunti" : "Copia non riuscita")),
            new("Imposta come sfondo della scrivania", "monitor", () => Toast(MacImageInfo.SetDesktopPicture(path) ? "Sfondo della scrivania cambiato" : "Non è stato possibile cambiare lo sfondo")),
            new("Stampa…", "printer", () => MacFileActions.Print(path)),
            new(OperatingSystem.IsWindows() ? "Mostra in Esplora file" : "Mostra nel Finder", "folder", () => MacFileActions.RevealInFinder(path)),
        };
        if (openWith.Children.Count > 0) entries.Insert(1, openWith);
        entries.Insert(1, new MenuEntry("Copia percorso", "copy", () => { _ = TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(path); Toast("Percorso copiato"); }));
        entries.Add(new MenuEntry("Nascondi dalla libreria", "eye-off", () => Hide(path)));
        entries.Add(new MenuEntry("Sposta nel Cestino", "trash-2", ConfirmDelete));
        if (at is { } point)
        {
            entries.Insert(0, new MenuEntry(Favorites.Contains(path) ? "Togli dai preferiti" : "Aggiungi ai preferiti", "heart", ToggleFavorite));
            entries.Insert(0, new MenuEntry("Modifica", "sliders-horizontal", Edit));
            _menuOpen = true;
            PointMenuRequested?.Invoke(entries, point);
        }
        else OpenMenu(entries, _moreButton);
    }

    /// <summary>Conferma prima del Cestino, con lo stesso menu di testo.</summary>
    private void ConfirmDelete()
    {
        if (LocalPath() is not { } path) return;
        StopSlideshow();
        OpenMenu(new List<MenuEntry>
        {
            new("Sposta nel Cestino “" + Path.GetFileName(path) + "”", "trash", () => Delete(path)),
            new("Annulla", null, () => { }),
        }, _moreButton);
    }

    private void OpenMenu(List<MenuEntry> entries, Control anchor)
    {
        if (anchor.TranslatePoint(new Point(anchor.Bounds.Width, 0), this) is not { } at) return;
        _menuOpen = true;
        // Comandi in alto: l'elenco scende sotto la capsula; in basso sale sopra (altezza stimata).
        bool top = at.Y < Bounds.Height / 2;
        MenuRequested?.Invoke(entries, new Point(at.X, top ? at.Y + anchor.Bounds.Height + 14 : Math.Max(16, at.Y - 16 - entries.Count * 52)));
    }

    /// <summary>Alla chiusura del menu si possono nascondere di nuovo i controlli.</summary>
    public void MenuClosed() { _menuOpen = false; }

    private void Delete(string path)
    {
        if (!MacFileActions.Trash(path)) { Toast("Non è stato possibile eliminarla"); return; }
        Leave(path, "Foto spostata nel Cestino");
    }

    private void Hide(string path)
    {
        CinecorePlayer2025.Utilities.HiddenLibraryStore.Hide(new List<string> { path }, _items[_index].Title);
        Leave(path, "Foto nascosta dalla libreria");
    }

    /// <summary>La foto esce dalla serie: si passa alla vicina, o si chiude se era l'ultima.</summary>
    private void Leave(string path, string message)
    {
        int index = _items.FindIndex(p => string.Equals(p.Path, path, StringComparison.OrdinalIgnoreCase));
        if (index >= 0) _items.RemoveAt(index);
        Deleted?.Invoke(path);
        if (_items.Count == 0) { Close(); return; }
        _index = Math.Clamp(_index, 0, _items.Count - 1);
        ShowCurrent();
        Toast(message);
    }

    /// <summary>L'editor e' aperto sopra (MainWindow lo segnala quando parte).</summary>
    public void EditorOpened() => _idle.Stop();

    public void PhotoEdited(string? saved)
    {
        if (IsVisible) SetChrome(true);
        Focus();
        if (saved == null || _items.Count == 0) return;
        if (string.Equals(Path.GetDirectoryName(saved), Path.GetDirectoryName(_items[_index].Path), StringComparison.OrdinalIgnoreCase))
        {
            _items.Insert(_index + 1, new LibraryItem { Path = saved, Title = Path.GetFileNameWithoutExtension(saved), Category = "Photos", ArtPath = saved, SortDateUtc = DateTime.UtcNow });
            _index++;
            ShowCurrent();
        }
        Toast("Copia salvata: " + Path.GetFileName(saved));
    }

    private DispatcherTimer? _toastTimer;
    private void Toast(string text)
    {
        _toast.Text = L10n.T(text);
        _toastHost.IsVisible = true;
        _toastTimer?.Stop();
        _toastTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(2400), DispatcherPriority.Background, (_, _) => { _toastHost.IsVisible = false; _toastTimer!.Stop(); });
        _toastTimer.Start();
    }

    // ------------------------------------------------------------------ cornice che si nasconde

    private void SetChrome(bool show)
    {
        _idle.Stop();
        if (show && (_slideshow.IsEnabled || _immersive)) _idle.Start();
        if (!show && (_menuOpen || _infoOpen)) return;
        if (_header.IsVisible == show) return;
        _header.IsVisible = _footer.IsVisible = show;
        Cursor = show ? Cursor.Default : new Cursor(StandardCursorType.None);
        if (!show) { _prevHost.Tag = _nextHost.Tag = false; ShowArrows(); }
    }

    // ------------------------------------------------------------------ mouse e tastiera
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        SetChrome(true);
        if (_drag is { } from && _zoom > 1)
        {
            _pan += p - from; _drag = p;
            ApplyTransform();
            return;
        }
        // Le frecce compaiono vicino ai lati.
        bool overPhoto = !_header.IsPointerOver && !_footer.IsPointerOver && !_infoHost.IsPointerOver;
        double span = Bounds.Width - (_infoOpen ? _infoHost.Width : 0);
        bool left = overPhoto && p.X < span * .2, right = overPhoto && p.X > span * .8 && p.X < span;
        _prevHost.Tag = left; _nextHost.Tag = right;
        ShowArrows();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _prevHost.Tag = _nextHost.Tag = false;
        ShowArrows();
    }

    private void ShowArrows()
    {
        foreach (var h in new[] { _prevHost, _nextHost })
        {
            bool on = h.IsVisible && h.Tag is true;
            h.Opacity = on ? 1 : 0;
            h.IsHitTestVisible = on;
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        if (!e.Handled && e.GetCurrentPoint(this).Properties.IsRightButtonPressed && !_infoHost.IsPointerOver) { e.Handled = true; ShowMore(e.GetPosition(this)); return; }
        if (!_stage.IsPointerOver || e.Handled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.ClickCount == 2) { if (_zoom > 1) ResetView(); else { _zoom = 2; ApplyTransform(); LoadCurrent(); } e.Handled = true; return; }
        if (_zoom > 1) { _drag = e.GetPosition(this); e.Pointer.Capture(this); e.Handled = true; }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_drag != null) { _drag = null; e.Pointer.Capture(null); }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_footer.IsPointerOver || _header.IsPointerOver || _infoHost.IsPointerOver) return;
        Zoom(e.Delta.Y > 0 ? 1.12 : 1 / 1.12);
        e.Handled = true;
    }

    public void HandleKey(KeyEventArgs e)
    {
        SetChrome(true);
        switch (e.Key)
        {
            case Key.Tab: ToggleImmersive(); break;
            case Key.Escape when _slideshow.IsEnabled: StopSlideshow(); break;
            case Key.Escape when _infoOpen: ToggleInfo(); break;
            case Key.Escape when _immersive: ToggleImmersive(); break;
            case Key.Escape when _zoom > 1 || _rotation != 0 || _flip: ResetView(); break;
            case Key.Escape: case Key.Back: Close(); break;
            case Key.Left: Step(-1); break;
            case Key.Right: Step(1); break;
            case Key.Space: ToggleSlideshow(); break;
            case Key.OemPlus: case Key.Add: Zoom(1.25); break;
            case Key.OemMinus: case Key.Subtract: Zoom(1 / 1.25); break;
            case Key.D0: case Key.NumPad0: ResetView(); break;
            case Key.R: Rotate(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1); break;
            case Key.H: Flip(); break;
            case Key.F: ToggleFavorite(); break;
            case Key.I: ToggleInfo(); break;
            case Key.E: Edit(); break;
            case Key.Delete: ConfirmDelete(); break;
            case Key.Home: GoTo(0); break;
            case Key.End: GoTo(_items.Count - 1); break;
            default: return;
        }
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (!e.Handled) HandleKey(e); }

    // ------------------------------------------------------------------ prove
    internal void QaAction(string what)
    {
        switch (what)
        {
            case "immersive": ToggleImmersive(); break;
            case "rotate": Rotate(1); break;
            case "flip": Flip(); break;
            case "info": ToggleInfo(); break;
            case "fav": ToggleFavorite(); break;
            default:
                // "hit:x,y": quale controllo prende il clic in quel punto (prova dei comandi resi quasi invisibili).
                if (what.StartsWith("hit:"))
                {
                    var xy = what[4..].Split(',');
                    var at = new Point(double.Parse(xy[0], System.Globalization.CultureInfo.InvariantCulture), double.Parse(xy[1], System.Globalization.CultureInfo.InvariantCulture));
                    var hit = this.InputHitTest(at) as Visual;
                    var button = hit as Button ?? hit?.FindAncestorOfType<Button>();
                    Console.Error.WriteLine($"[qa] hit {at}: {hit?.GetType().Name ?? "niente"} pulsante={(button != null ? ToolTip.GetTip(button) : "-")}");
                    if (button != null) button.Command?.Execute(null);
                    button?.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                }
                break;
            case "zoom": Zoom(2); break;
            case "next": Step(1); break;
            case "prev": Step(-1); break;
            case "page": _strip.QaPage(1); break;
            case "arrows": _prevHost.Tag = _nextHost.Tag = true; ShowArrows(); break;
            case "edit": Edit(); break;
            case "more": ShowMore(); break;
            case "delete": ConfirmDelete(); break;
            case "hide": SetChrome(false); break;
            case "show": SetChrome(true); break;
        }
    }
}
