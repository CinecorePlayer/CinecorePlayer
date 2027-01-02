using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using SkiaSharp;

namespace CinecoreMac;

/// <summary>
/// Anteprima, cronologia e sviluppo alla risoluzione della foto.
/// L'originale non si tocca mai: si salva una copia accanto. A schermo disegna Avalonia, nel file SkiaSharp.
/// </summary>
internal sealed partial class PhotoEditCanvas : Control
{
    // Le matrici dei filtri di Windows (righe = canale d'ingresso), qui in forma Skia (righe = canale d'uscita).
    /// <summary>La prima voce mantiene i colori originali.</summary>
    internal static readonly (string Name, float[]? Gdi)[] Filters =
    {
        ("Originale", null),
        ("Vivace", Look(1.35, 0, 1.08, 0.01)),
        ("Vivace caldo", Look(1.3, 0.05, 1.08, 0.01)),
        ("Vivace freddo", Look(1.3, -0.05, 1.08, 0.01)),
        ("Drammatico", Look(0.8, 0, 1.3, -0.05)),
        ("Drammatico caldo", Look(0.85, 0.06, 1.3, -0.05)),
        ("Drammatico freddo", Look(0.8, -0.06, 1.3, -0.05)),
        ("Mono", Look(0, 0, 1.05, 0)),
        ("Argento", Look(0, 0, 0.85, 0.06)),
        ("Noir", Look(0, 0, 1.55, -0.08)),
        ("Luminoso", Look(1.08, 0.01, 0.96, 0.07)),
        ("Pellicola", Look(0.88, 0.035, 0.9, 0.035)),
        ("Sbiadito", Look(0.7, 0.01, 0.78, 0.08)),
        ("Cinema", Look(1.12, 0.025, 1.2, -0.03)),
        ("Notte", Look(0.8, -0.085, 1.12, -0.04)),
        ("Seppia", Look(0.12, 0.085, 1.02, 0.015)),
        ("Alba", Look(.92, .075, .92, .065)),
        ("Artico", Look(.55, -.065, 1.06, .04)),
        ("Ambra", Look(1.05, .105, 1.16, -.01)),
        ("Pastello", Look(.74, -.012, .79, .115)),
        ("Grafite", Look(.18, -.03, 1.28, -.02)),
        ("Dia", Look(1.46, -.02, 1.18, -.035)),
    };

    /// <summary>
    /// Matrice GDI (righe = canale d'ingresso, traslazione 0..1 nell'ultima riga) da saturazione, calore,
    /// contrasto attorno al grigio medio e luminosita'.
    /// </summary>
    private static float[] Look(double sat, double warm, double contrast, double bright)
    {
        double lr = .2126 * (1 - sat), lg = .7152 * (1 - sat), lb = .0722 * (1 - sat);
        double[,] m = { { lr + sat, lg, lb }, { lr, lg + sat, lb }, { lr, lg, lb + sat } }; // [uscita, ingresso]
        var g = new float[25];
        for (int o = 0; o < 3; o++)
        {
            for (int i = 0; i < 3; i++) g[i * 5 + o] = (float)(m[o, i] * contrast);
            g[20 + o] = (float)(0.5 - 0.5 * contrast + bright + (o == 0 ? warm : o == 2 ? -warm : 0));
        }
        g[18] = 1; g[24] = 1;
        return g;
    }

    /// <summary>Matrice 5x5 di GDI (vettore riga) -> 4x5 di Skia (colonne d'uscita); la traslazione resta in 0..1.</summary>
    private static float[] ToSkia(float[] m, float amount)
    {
        var r = new float[20];
        for (int o = 0; o < 4; o++)
        {
            for (int i = 0; i < 4; i++) r[o * 5 + i] = m[i * 5 + o];
            // In SkiaSharp la traslazione della matrice colore e' in scala 0..1 (non 0..255): moltiplicata per 255
            // saturava tutto e Caldo, Freddo, Contrasto e Luminoso uscivano come colori pieni (anche nelle copie salvate).
            r[o * 5 + 4] = m[4 * 5 + o];
        }
        for (int i = 0; i < r.Length; i++)
        {
            float identity = i % 6 == 0 ? 1f : 0f;
            r[i] = identity + (r[i] - identity) * amount;
        }
        return r;
    }

    internal static readonly Color[] Inks =
    {
        Colors.White, Color.FromRgb(154, 160, 170), Colors.Black, Color.FromRgb(232, 60, 50), Color.FromRgb(245, 130, 40), Color.FromRgb(250, 205, 40),
        Color.FromRgb(140, 205, 70), Color.FromRgb(40, 170, 110), Color.FromRgb(60, 190, 205), Color.FromRgb(50, 128, 235), Color.FromRgb(140, 90, 225), Color.FromRgb(240, 110, 170),
    };
    private static readonly FontFamily Inter = new(AppAssets.Root + "Assets/Fonts#Inter");
    private static readonly Typeface Regular = new(Inter), Semibold = new(Inter, FontStyle.Normal, FontWeight.SemiBold);

    public event Action<string?>? Closed;
    /// <summary>Cambio di stato (strumento, colore, annulla/ripristina, nota): la vista attorno aggiorna i suoi controlli.</summary>
    public event Action? StateChanged;
    public Tool CurrentTool => _tool;
    public int CurrentFilter => _filter;
    public bool CanUndo => _actions.Count > 0;
    public bool CanRedo => _redoActions.Count > 0;
    // La cronologia conserva valori e operazioni, senza duplicare la foto a piena risoluzione.
    private sealed record Edit(Action Undo, Action Redo, Mark? Mark = null, int Slider = -1);
    private readonly List<Edit> _actions = new(), _redoActions = new();
    private int _activeSlider = -1;
    private SKBitmap? _dragPreview;
    private SKBitmap? _filterSource;
    private string? _filterSourceKey;
    public string PreviewKey => $"{_turns}|{_mirrored}|{Crop}|{PixelateKey()}|{string.Join(",", _adjust)}";

    public void BeginAdjustment()
    {
        _activeSlider = -1;
        _dragPreview?.Dispose();
        _dragPreview = _preview != null && Math.Max(_preview.Width, _preview.Height) > 1152
            ? MakePreview(_preview, 1152) : null;
    }

    public void EndAdjustment()
    {
        _activeSlider = -1;
        if (_dragPreview == null) return;
        _dragPreview.Dispose();
        _dragPreview = null;
        InvalidateVisual();
    }
    private void Remember(Edit edit)
    {
        if (edit.Slider >= 0 && _activeSlider == edit.Slider && _actions.Count > 0 && _actions[^1].Slider == edit.Slider)
            _actions[^1] = edit with { Undo = _actions[^1].Undo };
        else _actions.Add(edit);
        _activeSlider = edit.Slider;
        _redoActions.Clear();
    }

    private void Did(Mark mark, bool erase = false, int index = -1)
    {
        void Insert() => _marks.Insert(index < 0 ? _marks.Count : Math.Min(index, _marks.Count), mark);
        void Remove() => _marks.Remove(mark);
        Remember(erase ? new Edit(Insert, Remove, mark) : new Edit(Remove, Insert, mark));
    }

    private void History(bool undo)
    {
        var from = undo ? _actions : _redoActions;
        if (from.Count == 0) return;
        var edit = from[^1]; from.RemoveAt(from.Count - 1);
        _activeSlider = -1;
        if (undo) edit.Undo(); else edit.Redo();
        (undo ? _redoActions : _actions).Add(edit);
        if (_selected != null && !_marks.Contains(_selected)) _selected = null;
    }

    public double Intensity { get; private set; } = 1;
    public void SetIntensity(double intensity)
    {
        intensity = Math.Clamp(intensity, 0, 1);
        double old = Intensity;
        if (old == intensity) return;
        Remember(new Edit(() => Intensity = old, () => Intensity = intensity, Slider: Adjustments.Length));
        Intensity = intensity;
        Changed();
    }

    public bool Comparing { get; private set; }
    public void Compare(bool show)
    {
        if (show == Comparing) return;
        Comparing = show;
        InvalidateVisual();
    }

    public string Dimensions => _image == null ? "" : $"{Math.Round(Crop.Width)} × {Math.Round(Crop.Height)} px";
    public string Note => _note;
    public string FileName => Path.GetFileName(_path);
    public void SetFilter(int filter)
    {
        filter = Math.Clamp(filter, 0, Filters.Length - 1);
        if (_filter == filter) return;
        int old = _filter;
        Remember(new Edit(() => _filter = old, () => _filter = filter));
        _filter = filter;
        Changed();
    }
    public void Cancel() => Close(null);
    /// <summary>Esc o X: la vista chiede se salvare (se c'e' qualcosa da salvare) invece di chiudere subito.</summary>
    public event Action? CloseRequested;
    private int _turns;
    private bool _mirrored;
    /// <summary>Qualcosa da salvare: regolazioni, filtro, ritaglio, rotazione o riflesso, segni.</summary>
    public bool HasChanges => _image != null && (_marks.Count > 0 || Adjusted || (_filter != 0 && Intensity > 0) || Cropped || _turns % 4 != 0 || _mirrored);
    /// <summary>Anteprima piccola della foto con un filtro (per i bottoni dei filtri).</summary>
    public Bitmap? FilterPreview(int filter, int width)
    {
        if (_preview == null || _image == null) return null;
        try
        {
            string key = width + "|" + PreviewKey;
            if (_filterSource == null || _filterSourceKey != key)
            {
                _filterSource?.Dispose();
                _filterSource = null;
                using var small = MakePreview(_preview, width * 2);
                double scale = small.Width / (double)_image.Width;
                Pixelate(small, scale);
                var crop = Crop;
                _filterSource = CropBitmap(small, new Rect(crop.X * scale, crop.Y * scale, crop.Width * scale, crop.Height * scale));
                _filterSourceKey = key;
            }
            using var filtered = Develop(_filterSource, filter, _adjust);
            return ToAvalonia(filtered);
        }
        catch { return null; }
    }
    private void Changed() { InvalidateVisual(); StateChanged?.Invoke(); }

    private string _path = "";
    private SKBitmap? _image;            // la foto, gia' ruotata
    private Bitmap? _original;
    private Bitmap? _shownImage;         // la stessa con il filtro, per lo schermo
    private int _shownFilter = -1;
    private readonly List<Mark> _marks = new();
    private Tool _tool = Tool.Pen, _toolBeforePicker = Tool.Pen;
    private Color _color = Inks[3];
    private int _filter;
    private Mark? _drawing, _typing;
    private Point _mouse = new(-1, -1);
    private string _note = "";

    public PhotoEditCanvas() { Focusable = true; ClipToBounds = true; }

    /// <summary>
    /// Apre subito e decodifica in sottofondo: prima la decodifica a piena risoluzione (e la conversione in PNG per lo
    /// schermo) bloccavano l'interfaccia per secondi. A schermo va una copia alla misura dello schermo.
    /// </summary>
    public bool Open(string path)
    {
        bool heic = HeicPhotos.Is(path);
        if (!heic)
        try { using var probe = SKCodec.Create(path); if (probe == null) return false; }
        catch { return false; }
        _original?.Dispose(); _original = null;
        Backdrop?.Dispose(); Backdrop = null;
        _filterSource?.Dispose(); _filterSource = null;
        EndAdjustment();
        _image?.Dispose(); _image = null; _preview?.Dispose(); _preview = null; _shownImage?.Dispose(); _shownImage = null;
        _activeSlider = -1; Intensity = 1; Comparing = false; _crop = default; _view = default;
        _path = path; _marks.Clear(); _actions.Clear(); _redoActions.Clear(); _drawing = _typing = _selected = _grabbed = _typingStart = null; _filter = 0; _shownFilter = -1; _tool = Tool.Pen; _note = "";
        _adjust = new double[Adjustments.Length]; _shownAdjust = ""; _turns = 0; _mirrored = false;
        _loading = true;
        int job = ++_openJob;
        System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                using var codec = SKCodec.Create(HeicPhotos.Readable(path));
                var decoded = SKBitmap.Decode(codec);
                if (decoded == null) return ((SKBitmap?)null, (SKBitmap?)null);
                var image = Orient(decoded, codec.EncodedOrigin);
                return (image, MakePreview(image));
            }
            catch { return ((SKBitmap?)null, (SKBitmap?)null); }
        }).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            var (image, preview) = t.Result;
            if (job != _openJob) { image?.Dispose(); preview?.Dispose(); return; }
            _loading = false;
            if (image == null) { _note = "Non riesco ad aprire la foto"; Changed(); return; }
            _originalGraph = false;
                _original = preview == null ? null : ToAvalonia(preview);
            _image = image; _preview = preview; _shownFilter = -1; _crop = default; _view = default; _outside = 0;
            // Sfondo dell'editor: la foto rimpicciolita (ingrandita a tutto schermo diventa una sfocatura morbida).
            try
            {
                using var tiny = MakePreview(preview!, 48);
                Backdrop = tiny != null ? ToAvalonia(tiny) : null;
            }
            catch { Backdrop = null; }
            Changed();
            PhotoLoaded?.Invoke();
        }));
        Focus();
        Changed();
        return true;
    }

    /// <summary>La foto e' pronta (le anteprime dei filtri si fanno da qui).</summary>
    public event Action? PhotoLoaded;
    /// <summary>La foto in piccolo, per lo sfondo sfocato dell'editor (sotto il vetro).</summary>
    public Bitmap? Backdrop { get; private set; }
    public bool IsLoading => _loading;
    private bool _loading;
    private int _openJob;
    private SKBitmap? _preview;          // copia alla misura dello schermo, per mostrare e per le anteprime

    private static SKBitmap MakePreview(SKBitmap image, int Max = 2560)
    {
        double k = Math.Min(1, Max / (double)Math.Max(image.Width, image.Height));
        if (k >= 1) return image.Copy();
        return image.Resize(new SKImageInfo(Math.Max(1, (int)(image.Width * k)), Math.Max(1, (int)(image.Height * k))), SKFilterQuality.High) ?? image.Copy();
    }

    // ------------------------------------------------------------------ regolazioni come su iPhone
    /// <summary>Le regolazioni di Foto (iPhone e Mac), nell'ordine e nei gruppi di Foto; valori da -1 a 1.</summary>
    internal static readonly (string Name, string Section)[] Adjustments =
    {
        ("Esposizione", "Luce"), ("Brillantezza", "Luce"), ("Luci", "Luce"), ("Ombre", "Luce"), ("Contrasto", "Luce"), ("Luminosità", "Luce"), ("Punto di nero", "Luce"),
        ("Saturazione", "Colore"), ("Vividezza", "Colore"), ("Calore", "Colore"), ("Tinta", "Colore"),
        ("Nitidezza", "Dettagli"), ("Definizione", "Dettagli"), ("Vignettatura", "Dettagli"),
    };
    private double[] _adjust = new double[Adjustments.Length];
    private string _shownAdjust = "";
    public double GetAdjust(int which) => _adjust[which];
    public void SetAdjust(int which, double value)
    {
        double old = _adjust[which];
        value = Math.Clamp(value, -1, 1);
        if (old == value) return;
        Remember(new Edit(() => _adjust[which] = old, () => _adjust[which] = value, Slider: which));
        _adjust[which] = value;
        Changed();
    }

    private void ReplaceAdjustments(double[] next)
    {
        if (_adjust.SequenceEqual(next)) return;
        var before = _adjust.ToArray();
        Remember(new Edit(() => _adjust = before.ToArray(), () => _adjust = next.ToArray()));
        _adjust = next.ToArray();
        Changed();
    }

    public void ResetAdjust() => ReplaceAdjustments(new double[Adjustments.Length]);
    public bool Adjusted => _adjust.Any(a => Math.Abs(a) > 0.001);

    /// <summary>
    /// "Migliora automaticamente": legge istogramma e saturazione e corregge solo cio' che serve, con misura (una foto
    /// gia' a posto resta quasi uguale). Esposizione verso il grigio medio solo se la foto e' davvero scura o chiara; luci
    /// recuperate in proporzione a quanto e' bruciato; ombre aperte in proporzione a quanto e' chiuso; punto di nero se la
    /// foto e' velata; contrasto se i toni sono compressi; vividezza se i colori sono spenti.
    /// </summary>
    public void AutoEnhance()
    {
        if (_preview == null) return;
        var hist = new int[256];
        int step = Math.Max(1, (int)Math.Sqrt(_preview.Width * (double)_preview.Height / 200_000)), n = 0;
        double satSum = 0;
        for (int y = 0; y < _preview.Height; y += step)
            for (int x = 0; x < _preview.Width; x += step)
            {
                var c = _preview.GetPixel(x, y);
                hist[(int)Math.Clamp(c.Red * .2126 + c.Green * .7152 + c.Blue * .0722, 0, 255)]++; n++;
                int max = Math.Max(c.Red, Math.Max(c.Green, c.Blue)), min = Math.Min(c.Red, Math.Min(c.Green, c.Blue));
                satSum += max == 0 ? 0 : (max - min) / (double)max;
            }
        if (n == 0) return;
        double Percentile(double q) { int acc = 0; for (int i = 0; i < 256; i++) { acc += hist[i]; if (acc >= q * n) return i / 255.0; } return 1; }
        double Fraction(int from, int to) { int acc = 0; for (int i = from; i <= to; i++) acc += hist[i]; return acc / (double)n; }
        double median = Percentile(0.5), p1 = Percentile(0.01), p99 = Percentile(0.99), sat = satSum / n;
        double clipped = Fraction(250, 255), crushed = Fraction(0, 8), dark = Fraction(0, 50);
        var a = new double[Adjustments.Length];
        // Esposizione: solo fuori da 0,32-0,62 di mediana, e a meta' strada (niente foto "piatte" tutte uguali).
        if (median < 0.32 || median > 0.62) a[0] = Math.Clamp(Math.Log2(0.46 / Math.Max(0.03, median)) / 1.2 * 0.6, -0.6, 0.6);
        a[2] = -Math.Clamp(clipped * 6, 0, 0.6);                    // luci bruciate
        a[3] = Math.Clamp(crushed * 5 + Math.Max(0, dark - 0.25), 0, 0.5); // ombre chiuse
        if (p1 > 0.05) a[6] = Math.Clamp((p1 - 0.03) * 3, 0, 0.4);     // velatura: nero sollevato
        double spread = p99 - p1;
        if (spread < 0.75) a[4] = Math.Clamp((0.75 - spread) * 0.8, 0, 0.3); // toni compressi
        if (sat < 0.35) a[8] = Math.Clamp((0.35 - sat) * 1.2, 0, 0.35);     // colori spenti
        a[1] = Math.Clamp(a[3] * 0.4 - a[2] * 0.2, 0, 0.25);                 // un filo di brillantezza dove si e' corretto
        ReplaceAdjustments(a);
    }

    /// <summary>Curva dei toni (uguale sui tre canali): esposizione, brillantezza, luci, ombre, contrasto, luminosita', nero.</summary>
    private static byte[] ToneTable(double[] a)
    {
        var t = new byte[256];
        for (int i = 0; i < 256; i++)
        {
            double x = i / 255.0;
            x *= Math.Pow(2, a[0] * 1.2);
            double shadow = 4 * x * (1 - x) * (1 - x), light = 4 * x * x * (1 - x);
            x += a[1] * (0.35 * shadow - 0.22 * light) + a[3] * 0.45 * shadow + a[2] * 0.45 * light;
            x = Math.Clamp(x, 0, 1);
            if (Math.Abs(a[4]) > 0.001) { double c = 1 + a[4] * 0.8; x = x < 0.5 ? 0.5 * Math.Pow(2 * x, c) : 1 - 0.5 * Math.Pow(2 * (1 - x), c); }
            if (Math.Abs(a[5]) > 0.001) x = Math.Pow(Math.Clamp(x, 0, 1), Math.Pow(2, -a[5] * 0.8));
            double k = a[6] * 0.12;
            x = k >= 0 ? (x - k) / (1 - k) : -k + x * (1 + k);
            t[i] = (byte)Math.Round(Math.Clamp(x, 0, 1) * 255);
        }
        return t;
    }

    /// <summary>Saturazione, vividezza, calore e tinta come matrice colore Skia (4x5, traslazione 0..1).</summary>
    private static float[] ColorMatrix(double[] a)
    {
        double sat = (1 + a[7]) * (1 + a[8] * 0.5), warm = a[9] * 0.08, tint = a[10] * 0.06;
        double lr = .2126 * (1 - sat), lg = .7152 * (1 - sat), lb = .0722 * (1 - sat);
        double[,] m = { { lr + sat, lg, lb }, { lr, lg + sat, lb }, { lr, lg, lb + sat } };
        var r = new float[20];
        for (int o = 0; o < 3; o++) for (int i = 0; i < 3; i++) r[o * 5 + i] = (float)m[o, i];
        r[4] = (float)(warm + tint / 2); r[9] = (float)-tint; r[14] = (float)(-warm + tint / 2);
        r[18] = 1;
        return r;
    }

    /// <summary>
    /// Sviluppo della foto: curva dei toni, colore, filtro, poi nitidezza e definizione (maschere di contrasto a raggio
    /// piccolo e grande) e vignettatura. Uguale a schermo (sulla copia piccola) e nel file (a piena risoluzione).
    /// </summary>
    private static SKBitmap Develop(SKBitmap image, int filter, double[]? a, double intensity = 1)
    {
        var result = new SKBitmap(image.Width, image.Height);
        using var c = new SKCanvas(result);
        using var paint = new SKPaint { FilterQuality = SKFilterQuality.High };
        SKColorFilter? look = Filters[filter].Gdi is { } fm ? SKColorFilter.CreateColorMatrix(ToSkia(fm, (float)intensity)) : null;
        SKColorFilter? tone = null, color = null;
        SKImageFilter? detail = null;
        bool adjusted = a != null && a.Any(v => Math.Abs(v) > 0.001);
        if (adjusted)
        {
            var table = ToneTable(a!);
            var identity = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
            tone = SKColorFilter.CreateTable(identity, table, table, table);
            color = SKColorFilter.CreateColorMatrix(ColorMatrix(a!));
            float w = Math.Max(image.Width, image.Height);
            if (Math.Abs(a![12]) > 0.001)
            {
                using var wide = SKImageFilter.CreateBlur(w / 90f, w / 90f);
                float amount = (float)(a[12] * 0.7);
                detail = SKImageFilter.CreateArithmetic(0, 1 + amount, -amount, 0, true, wide, null);
            }
            var previous = detail;
            if (a[11] > 0.001)
            {
                using var near = SKImageFilter.CreateBlur(Math.Max(0.6f, w / 1800f), Math.Max(0.6f, w / 1800f), detail);
                float amount = (float)(a[11] * 1.6);
                detail = SKImageFilter.CreateArithmetic(0, 1 + amount, -amount, 0, true, near, detail);
            }
            else if (a[11] < -0.001)
                detail = SKImageFilter.CreateBlur((float)(-a[11] * w / 700), (float)(-a[11] * w / 700), detail);
            if (!ReferenceEquals(detail, previous)) previous?.Dispose();
        }
        using var composed = tone != null && color != null ? SKColorFilter.CreateCompose(color, tone) : null;
        var inner = composed ?? tone ?? color;
        using var combined = look != null && inner != null ? SKColorFilter.CreateCompose(look, inner) : null;
        paint.ColorFilter = combined ?? look ?? inner;
        paint.ImageFilter = detail;
        c.DrawBitmap(image, 0, 0, paint);
        if (adjusted && Math.Abs(a![13]) > 0.001)
        {
            float cx = image.Width / 2f, cy = image.Height / 2f, radius = (float)Math.Sqrt(cx * cx + cy * cy);
            byte alpha = (byte)Math.Round(Math.Abs(a[13]) * 200);
            var edge = a[13] > 0 ? new SKColor(0, 0, 0, alpha) : new SKColor(255, 255, 255, alpha);
            using var shader = SKShader.CreateRadialGradient(new SKPoint(cx, cy), radius, new[] { SKColors.Transparent, SKColors.Transparent, edge }, new[] { 0f, 0.45f, 1f }, SKShaderTileMode.Clamp);
            using var shade = new SKPaint { Shader = shader };
            c.DrawRect(0, 0, image.Width, image.Height, shade);
        }
        look?.Dispose(); tone?.Dispose(); color?.Dispose(); detail?.Dispose();
        return result;
    }

    /// <summary>L'orientamento EXIF applicato subito (come RotateFlip di Windows).</summary>
    private static SKBitmap Orient(SKBitmap source, SKEncodedOrigin origin)
    {
        int turns = origin switch { SKEncodedOrigin.BottomRight => 2, SKEncodedOrigin.RightTop => 1, SKEncodedOrigin.LeftBottom => 3, _ => 0 };
        var result = source;
        for (int i = 0; i < turns; i++) { var next = RotateRight(result); if (!ReferenceEquals(result, source)) result.Dispose(); result = next; }
        if (!ReferenceEquals(result, source)) source.Dispose();
        return result;
    }

    private static SKBitmap RotateRight(SKBitmap source, bool right = true)
    {
        var rotated = new SKBitmap(source.Height, source.Width);
        using var c = new SKCanvas(rotated);
        c.Translate(right ? rotated.Width : 0, right ? 0 : rotated.Height);
        c.RotateDegrees(right ? 90 : -90);
        c.DrawBitmap(source, 0, 0);
        return rotated;
    }

    private void Close(string? saved)
    {
        _openJob++;
        _cropAnim?.Stop(); _original?.Dispose(); _original = null;
        Backdrop?.Dispose(); Backdrop = null;
        _filterSource?.Dispose(); _filterSource = null;
        EndAdjustment();
        _shownImage?.Dispose(); _shownImage = null; _image?.Dispose(); _image = null; _preview?.Dispose(); _preview = null;
        Closed?.Invoke(saved);
    }

    // ------------------------------------------------------------------ misure
    private double K => Math.Clamp(Bounds.Height / 900, 1, 1.35);
    private double Px(double v) => Math.Round(v * K);
    private Rect Canvas => new(Px(16), Px(16), Math.Max(1, Bounds.Width - Px(32)), Math.Max(1, Bounds.Height - Px(32)));

    // ------------------------------------------------------------------ ritaglio (in pixel della foto)
    private Rect _crop;
    private int _cropDrag = -1;          // 0..3 angoli, 4 spostamento
    private Point _cropFrom;
    private Rect _cropStart;
    private Rect FullCrop => _image == null ? default : new Rect(0, 0, _image.Width, _image.Height);
    private Rect Crop => _crop.Width > 0 ? _crop : FullCrop;
    public bool Cropped => _image != null && _crop.Width > 0 && _crop != FullCrop;
    private void ApplyCrop(Rect rect)
    {
        _crop = rect;
        _view = default;
        _outside = 0;
        _cropAnim?.Stop();
    }

    private void RecordCrop(Rect before, Rect after)
    {
        if (before != after) Remember(new Edit(() => ApplyCrop(before), () => ApplyCrop(after)));
    }

    public void ResetCrop() => SetCropRatio(0);

    public void SetCropRatio(double ratio)
    {
        if (_image == null) return;
        var full = FullCrop;
        double w = ratio > 0 ? Math.Min(full.Width, full.Height * ratio) : full.Width;
        double h = ratio > 0 ? w / ratio : full.Height;
        var rect = new Rect((full.Width - w) / 2, (full.Height - h) / 2, w, h);
        RecordCrop(Crop, rect);
        ApplyCrop(rect);
        Changed();
    }

    // Ritaglio come su iPhone: mentre si trascina si vede tutta la foto (fuori scurita); lasciati gli angoli, dopo
    // un attimo la vista si allarga sul ritaglio e il resto sparisce, come se la foto fosse diventata quella.
    private Rect _view;                  // parte della foto che riempie il riquadro in Ritaglia (vuota = il ritaglio)
    private double _outside;             // 0 = si vede solo il ritaglio, 1 = tutta la foto con il fuori scurito
    private DateTime _settleAt;
    private FrameTimer? _cropAnim;
    private const double SettleDelaySeconds = 1.0;

    /// <summary>Solo per le prove: ritaglio in frazioni della foto, come se si fossero appena lasciati gli angoli.</summary>
    internal void QaCrop(double l, double t, double r, double b)
    {
        if (_image == null) return;
        if (_view.Width <= 0) _view = Crop;
        _crop = new Rect(l * _image.Width, t * _image.Height, (r - l) * _image.Width, (b - t) * _image.Height);
        _outside = 1; _settleAt = DateTime.UtcNow.AddSeconds(SettleDelaySeconds);
        StartCropAnimation(); Changed();
    }

    private void StartCropAnimation()
    {
        _cropAnim ??= new FrameTimer(TimeSpan.FromMilliseconds(16), Avalonia.Threading.DispatcherPriority.Render, (_, _) => CropAnimTick());
        if (!_cropAnim.IsEnabled) _cropAnim.Start();
    }

    private void CropAnimTick()
    {
        if (_tool != Tool.Crop || _image == null) { _cropAnim?.Stop(); return; }
        if (_cropDrag >= 0) { _outside = Math.Min(1, _outside + 0.2 * _cropAnim!.Steps); InvalidateVisual(); if (_outside >= 1) _cropAnim?.Stop(); return; }
        if (DateTime.UtcNow < _settleAt) return;
        var target = Crop;
        var v = _view.Width > 0 ? _view : target;
        double k = _cropAnim!.Ease(.2);
        v = new Rect(v.X + (target.X - v.X) * k, v.Y + (target.Y - v.Y) * k, v.Width + (target.Width - v.Width) * k, v.Height + (target.Height - v.Height) * k);
        _outside = Math.Max(0, _outside - 0.12 * _cropAnim.Steps);
        double eps = Math.Max(_image.Width, _image.Height) * 0.0015;
        bool done = Math.Abs(v.X - target.X) < eps && Math.Abs(v.Y - target.Y) < eps && Math.Abs(v.Right - target.Right) < eps && Math.Abs(v.Bottom - target.Bottom) < eps;
        _view = done ? default : v;
        if (done && _outside <= 0) _cropAnim?.Stop();
        InvalidateVisual();
    }

    /// <summary>Dove sta tutta la foto sullo schermo: in Ritaglia intera, altrimenti scalata sul ritaglio.</summary>
    private Rect ImageRect()
    {
        // In Ritaglia un po' di margine attorno: gli angoli si possono tirare in fuori.
        var canvas = _tool == Tool.Crop ? Canvas.Deflate(Px(18)) : Canvas;
        var crop = _tool == Tool.Crop && _view.Width > 0 ? _view : Crop;
        double scale = Math.Min(canvas.Width / crop.Width, canvas.Height / crop.Height);
        double vx = canvas.X + (canvas.Width - crop.Width * scale) / 2, vy = canvas.Y + (canvas.Height - crop.Height * scale) / 2;
        return new Rect(vx - crop.X * scale, vy - crop.Y * scale, _image!.Width * scale, _image.Height * scale);
    }

    /// <summary>Dove finisce a destra la foto adattata a un riquadro di questa misura (per centrare i comandi accanto).</summary>
    public double FittedRight(double width, double height)
    {
        if (_image == null) return width;
        var crop = _tool == Tool.Crop && _view.Width > 0 ? _view : Crop;
        double edge = _tool == Tool.Crop ? Px(34) : Px(16);
        double w = Math.Max(1, width - edge * 2), h = Math.Max(1, height - edge * 2);
        return width / 2 + crop.Width * Math.Min(w / crop.Width, h / crop.Height) / 2;
    }

    /// <summary>La parte visibile della foto (il ritaglio) sullo schermo.</summary>
    private Rect Shown()
    {
        var full = ImageRect();
        double k = full.Width / _image!.Width;
        var c = Crop;
        return new Rect(full.X + c.X * k, full.Y + c.Y * k, c.Width * k, c.Height * k);
    }

    private Point ToImage(Point p, bool clamp = true)
    {
        var full = ImageRect();
        if (!clamp) return new Point((p.X - full.X) / full.Width * _image!.Width, (p.Y - full.Y) / full.Height * _image.Height);
        return new Point(Math.Clamp((p.X - full.X) / full.Width, 0, 1) * _image!.Width, Math.Clamp((p.Y - full.Y) / full.Height, 0, 1) * _image.Height);
    }

    /// <summary>Rifletti in orizzontale: foto, copia per lo schermo, segni e ritaglio.</summary>
    public void Flip()
    {
        if (_image == null) return;
        FinishTyping();
        Remember(new Edit(MirrorImage, MirrorImage));
        MirrorImage();
        Changed();
    }

    private void MirrorImage()
    {
        if (_image == null) return;
        FinishTyping();
        static SKBitmap Mirror(SKBitmap source)
        {
            var mirrored = new SKBitmap(source.Width, source.Height);
            using var c = new SKCanvas(mirrored);
            c.Scale(-1, 1, source.Width / 2f, 0);
            c.DrawBitmap(source, 0, 0);
            return mirrored;
        }
        int width = _image.Width;
        var flipped = Mirror(_image); _image.Dispose(); _image = flipped;
        if (_preview != null) { var p = Mirror(_preview); _preview.Dispose(); _preview = p; }
        foreach (var mark in _marks) for (int i = 0; i < mark.Points.Count; i++) mark.Points[i] = new Point(width - mark.Points[i].X, mark.Points[i].Y);
        if (_crop.Width > 0) _crop = new Rect(width - _crop.Right, _crop.Y, _crop.Width, _crop.Height);
        _shownFilter = -1;
        _turns = -_turns; _mirrored = !_mirrored;
        _view = default;
    }

    /// <summary>Capovolge dall'alto in basso: due quarti di giro e il riflesso, un passo solo nella cronologia.</summary>
    public void FlipVertical()
    {
        if (_image == null) return;
        FinishTyping();
        void Turned() { Turn(true); Turn(true); MirrorImage(); }
        Remember(new Edit(Turned, Turned));
        Turned();
        Changed();
    }

    public void Rotate(bool right)
    {
        if (_image == null) return;
        FinishTyping();
        Remember(new Edit(() => Turn(!right), () => Turn(right)));
        Turn(right);
        Changed();
    }

    private void Turn(bool right)
    {
        if (_image == null) return;
        int h = _image.Height, w = _image.Width;
        if (_crop.Width > 0) _crop = right
            ? new Rect(h - _crop.Bottom, _crop.X, _crop.Height, _crop.Width)
            : new Rect(_crop.Y, w - _crop.Right, _crop.Height, _crop.Width);
        var rotated = RotateRight(_image, right);
        _image.Dispose(); _image = rotated; _shownFilter = -1; _turns += right ? 1 : -1;
        if (_preview != null) { var turned = RotateRight(_preview, right); _preview.Dispose(); _preview = turned; }
        foreach (var mark in _marks)
            for (int i = 0; i < mark.Points.Count; i++)
            {
                var p = mark.Points[i];
                mark.Points[i] = right ? new Point(h - p.Y, p.X) : new Point(p.Y, w - p.X);
            }
        _view = default;
    }

    // ------------------------------------------------------------------ azioni
    public void Choose(Tool tool)
    {
        FinishTyping();
        switch (tool)
        {
            case Tool.Undo: History(true); break;
            case Tool.Redo: History(false); break;
            case Tool.Rotate: Rotate(true); return;
            case Tool.Picker: _toolBeforePicker = _tool == Tool.Picker ? _toolBeforePicker : _tool; _tool = Tool.Picker; break;
            default: _tool = tool; break;
        }
        if (_tool is not (Tool.Select or Tool.Picker)) _selected = null;
        if (_tool == Tool.Crop) { _view = default; _outside = 0; }
        Changed();
    }

    /// <summary>La foto con il filtro scelto, per lo schermo (rifatta solo quando cambiano filtro o rotazione).</summary>
    internal PhotoHistogram Histogram { get; } = new();
    private bool _originalGraph;
    private Bitmap? ShownImage()
    {
        if (_preview == null) return null;
        if (!HasChanges && _original != null)
        {
            if (!_originalGraph) Histogram.Read(_original);
            _originalGraph = true;
            return _original;
        }
        var source = _dragPreview ?? _preview;
        string adjustKey = source.Width + "|" + Intensity.ToString(CultureInfo.InvariantCulture) + "|" + string.Join(",", _adjust.Select(a => a.ToString("0.000", CultureInfo.InvariantCulture))) + "|" + PixelateKey();
        if (!_originalGraph && _shownImage != null && _shownFilter == _filter && _shownAdjust == adjustKey) return _shownImage;
        _shownImage?.Dispose();
        using var filtered = Develop(source, _filter, _adjust, Intensity);
        Pixelate(filtered, source.Width / (double)_image!.Width);
        _shownImage = ToAvalonia(filtered);
        _originalGraph = false;
        Histogram.Read(_shownImage);
        _shownFilter = _filter; _shownAdjust = adjustKey;
        return _shownImage;
    }


    /// <summary>Da SkiaSharp ad Avalonia copiando i pixel (niente codifica in PNG).</summary>
    private static Bitmap ToAvalonia(SKBitmap source)
    {
        using var bgra = source.ColorType == SKColorType.Bgra8888 && source.AlphaType == SKAlphaType.Premul ? null : source.Copy(SKColorType.Bgra8888);
        var src = bgra ?? source;
        var bitmap = new WriteableBitmap(new PixelSize(src.Width, src.Height), new Vector(96, 96), Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul);
        using (var fb = bitmap.Lock())
        {
            int rowBytes = src.RowBytes;
            for (int y = 0; y < src.Height; y++)
                unsafe { Buffer.MemoryCopy((byte*)src.GetPixels() + (long)y * rowBytes, (byte*)fb.Address + (long)y * fb.RowBytes, fb.RowBytes, Math.Min(rowBytes, fb.RowBytes)); }
        }
        return bitmap;
    }

    // ------------------------------------------------------------------ interfaccia
    private static IBrush B(Color c) => new SolidColorBrush(c);

    internal static string ToolName(Tool tool) => tool switch
    {
        Tool.Select => "Seleziona", Tool.Pen => "Penna", Tool.Marker => "Evidenzia", Tool.Line => "Linea", Tool.Arrow => "Freccia", Tool.Box => "Riquadro",
        Tool.Ellipse => "Ellisse", Tool.Text => "Testo", Tool.Number => "Numero", Tool.Blur => "Sfoca", Tool.Pixelate => "Pixel", Tool.Eraser => "Gomma",
        Tool.Picker => "Prendi un colore dalla foto", _ => tool.ToString(),
    };

    public override void Render(DrawingContext ctx)
    {
        var page = new Rect(Bounds.Size);
        if (_loading && page.Width >= 50)
        {
            var wait = UiText.Get(L10n.T("Apro la foto…"), Regular, Px(10.5), Color.FromArgb(170, 255, 255, 255));
            ctx.DrawText(wait, new Point((page.Width - wait.Width) / 2, (page.Height - wait.Height) / 2));
            return;
        }
        if (_image == null || page.Width < 50 || page.Height < 50) return;
        if (Comparing && _original != null)
        {
            var size = _original.Size;
            double scale = Math.Min(Canvas.Width / size.Width, Canvas.Height / size.Height);
            ctx.DrawImage(_original, new Rect(size), Canvas.CenterRect(new Rect(size * scale)));
            return;
        }
        var full = ImageRect();
        var shown = Shown();
        bool cropping = _tool == Tool.Crop;
        for (int i = 6; i >= 1; i--) ctx.FillRectangle(B(Color.FromArgb(10, 0, 0, 0)), shown.Inflate(i * Px(3)));
        void DrawPhoto(Rect clip)
        {
            using (ctx.PushClip(clip))
            {
                if (ShownImage() is { } bmp)
                    using (ctx.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
                        ctx.DrawImage(bmp, new Rect(bmp.Size), full);
                RenderMarks(ctx, full, clip);
            }
        }
        // Ritaglia: il fuori dal riquadro si vede (scurito) solo mentre si trascina, poi sfuma e resta il ritaglio.
        if (cropping && _outside > 0.001)
        {
            var outer = full.Intersect(page);
            using (ctx.PushOpacity(_outside))
            {
                DrawPhoto(outer);
                var dim = B(Color.FromArgb(150, 0, 0, 0));
                ctx.FillRectangle(dim, new Rect(outer.X, outer.Y, outer.Width, Math.Max(0, shown.Y - outer.Y)));
                ctx.FillRectangle(dim, new Rect(outer.X, shown.Bottom, outer.Width, Math.Max(0, outer.Bottom - shown.Bottom)));
                ctx.FillRectangle(dim, new Rect(outer.X, shown.Y, Math.Max(0, shown.X - outer.X), shown.Height));
                ctx.FillRectangle(dim, new Rect(shown.Right, shown.Y, Math.Max(0, outer.Right - shown.Right), shown.Height));
            }
        }
        DrawPhoto(shown);
        if (!cropping) { RenderSelection(ctx, full); return; }
        // Bordo, griglia dei terzi e angoli da trascinare.
        var thin = new Pen(B(Color.FromArgb(90, 255, 255, 255)), 1);
        for (int i = 1; i <= 2; i++)
        {
            ctx.DrawLine(thin, new Point(shown.X + shown.Width * i / 3, shown.Y), new Point(shown.X + shown.Width * i / 3, shown.Bottom));
            ctx.DrawLine(thin, new Point(shown.X, shown.Y + shown.Height * i / 3), new Point(shown.Right, shown.Y + shown.Height * i / 3));
        }
        ctx.DrawRectangle(null, new Pen(B(Colors.White), 1.5), shown);
        var corner = new Pen(B(Colors.White), Px(3.2), lineCap: PenLineCap.Square);
        double arm = Math.Min(Px(16), Math.Min(shown.Width, shown.Height) / 3);
        foreach (var (pt, dx, dy) in new[] { (shown.TopLeft, 1, 1), (shown.TopRight, -1, 1), (shown.BottomLeft, 1, -1), (shown.BottomRight, -1, -1) })
        {
            ctx.DrawLine(corner, pt, new Point(pt.X + dx * arm, pt.Y));
            ctx.DrawLine(corner, pt, new Point(pt.X, pt.Y + dy * arm));
        }
    }

    private int CropHandleAt(Point p)
    {
        var shown = Shown();
        double r = Px(18);
        var corners = new[] { shown.TopLeft, shown.TopRight, shown.BottomLeft, shown.BottomRight };
        for (int i = 0; i < 4; i++) if (Math.Abs(p.X - corners[i].X) <= r && Math.Abs(p.Y - corners[i].Y) <= r) return i;
        return shown.Contains(p) ? 4 : -1;
    }

    private void DragCrop(Point p)
    {
        var a = ToImage(_cropFrom); var b = ToImage(p);
        double dx = b.X - a.X, dy = b.Y - a.Y, min = Math.Max(24, Math.Min(_image!.Width, _image.Height) * 0.05);
        var s = _cropStart;
        double l = s.X, t = s.Y, r = s.Right, bo = s.Bottom;
        switch (_cropDrag)
        {
            case 0: l += dx; t += dy; break;
            case 1: r += dx; t += dy; break;
            case 2: l += dx; bo += dy; break;
            case 3: r += dx; bo += dy; break;
            case 4:
                dx = Math.Clamp(dx, -s.X, _image.Width - s.Right); dy = Math.Clamp(dy, -s.Y, _image.Height - s.Bottom);
                l += dx; r += dx; t += dy; bo += dy; break;
        }
        l = Math.Clamp(l, 0, _image.Width); r = Math.Clamp(r, 0, _image.Width); t = Math.Clamp(t, 0, _image.Height); bo = Math.Clamp(bo, 0, _image.Height);
        if (r - l < min) { if (_cropDrag is 0 or 2) l = r - min; else r = l + min; }
        if (bo - t < min) { if (_cropDrag is 0 or 1) t = bo - min; else bo = t + min; }
        _crop = new Rect(l, t, r - l, bo - t);
    }

    // ------------------------------------------------------------------ input
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        e.Handled = true;
        Focus();
        var p = e.GetPosition(this);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || _image == null) return;
        if (_tool == Tool.Crop)
        {
            _cropDrag = CropHandleAt(p);
            if (_cropDrag >= 0)
            {
                // La vista resta ferma durante il trascinamento (i conti degli angoli la usano); il fuori ricompare.
                if (_view.Width <= 0) _view = Crop;
                _cropFrom = p; _cropStart = Crop; e.Pointer.Capture(this);
                StartCropAnimation();
            }
            return;
        }
        if (_tool == Tool.Select) { FinishTyping(); SelectPressed(p, e.ClickCount == 2, e.Pointer); return; }
        if (!Shown().Contains(p)) { FinishTyping(); Changed(); return; }
        var at = ToImage(p);
        if (_tool == Tool.Picker)
        {
            // Il colore si prende dalla foto com'e' nel file (senza il filtro), nel punto cliccato.
            var c = _image.GetPixel(Math.Clamp((int)at.X, 0, _image.Width - 1), Math.Clamp((int)at.Y, 0, _image.Height - 1));
            _tool = _toolBeforePicker;
            SetColor(Color.FromRgb(c.Red, c.Green, c.Blue));
        }
        else if (_tool == Tool.Text)
        {
            bool writing = _typing != null;
            FinishTyping();
            if (MarkAt(p) is { Kind: Tool.Text } written) Retype(written);
            else if (!writing)
            {
                _typing = NewMark(Tool.Text, at);
                _marks.Add(_typing); Did(_typing);
            }
            Changed();
        }
        else if (_tool == Tool.Number)
        {
            // Il numero dopo il piu' alto gia' messo.
            int next = _marks.Where(m => m.Kind == Tool.Number).Select(m => int.TryParse(m.Text, out int n) ? n : 0).DefaultIfEmpty(0).Max() + 1;
            var number = NewMark(Tool.Number, at); number.Text = next.ToString(CultureInfo.InvariantCulture);
            _marks.Add(number); Did(number); Changed();
        }
        else if (_tool == Tool.Eraser) { _erasing = true; e.Pointer.Capture(this); EraseAt(p); }
        else if (_tool is Tool.Pen or Tool.Marker or Tool.Line or Tool.Arrow or Tool.Box or Tool.Ellipse || IsZone(_tool))
        {
            _drawing = NewMark(_tool, at);
            _drawing.Points.Add(at);
            _marks.Add(_drawing); Did(_drawing);
            e.Pointer.Capture(this);
        }
        InvalidateVisual();
    }

    private bool _erasing;

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        _mouse = e.GetPosition(this);
        if (_tool == Tool.Crop && _image != null)
        {
            if (_cropDrag >= 0) DragCrop(_mouse);
            int over = _cropDrag >= 0 ? _cropDrag : CropHandleAt(_mouse);
            Cursor = over switch
            {
                0 or 3 => new Cursor(StandardCursorType.TopLeftCorner), 1 or 2 => new Cursor(StandardCursorType.TopRightCorner),
                4 => new Cursor(StandardCursorType.SizeAll), _ => Cursor.Default,
            };
            // [2026-11-23] Il disegno non dipende dal mouse: si ridisegna solo trascinando il ritaglio.
            if (_cropDrag >= 0) InvalidateVisual();
            return;
        }
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (_grabbed != null && _image != null) { Grabbed(_mouse, shift); InvalidateVisual(); return; }
        if (_erasing && _image != null) { EraseAt(_mouse); return; }
        if (_tool == Tool.Select && _image != null)
        {
            Cursor = HandleAt(_mouse) >= 0 ? new Cursor(StandardCursorType.Hand) : MarkAt(_mouse) != null ? new Cursor(StandardCursorType.SizeAll) : Cursor.Default;
            return;
        }
        if (_drawing != null && _image != null)
        {
            var at = ToImage(_mouse);
            if (IsFreehand(_drawing.Kind) && !shift)
            {
                // Punti troppo vicini: tremolio, non disegno.
                var last = _drawing.Points[^1]; double near = 1.5 * _image.Width / ImageRect().Width;
                if (Math.Abs(last.X - at.X) + Math.Abs(last.Y - at.Y) >= near) _drawing.Points.Add(at);
            }
            else if (IsFreehand(_drawing.Kind)) { var first = _drawing.Points[0]; _drawing.Points = new List<Point> { first, Constrain(Tool.Line, first, at) }; }
            else _drawing.Points[1] = shift ? Constrain(_drawing.Kind, _drawing.Points[0], at) : at;
        }
        else if (_image != null)
            Cursor = Shown().Contains(_mouse) ? new Cursor(_tool == Tool.Text ? StandardCursorType.Ibeam : StandardCursorType.Cross) : Cursor.Default;
        if (_drawing != null) InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_cropDrag >= 0)
        {
            RecordCrop(_cropStart, Crop);
            _cropDrag = -1; e.Pointer.Capture(null);
            _settleAt = DateTime.UtcNow.AddSeconds(SettleDelaySeconds);
            StartCropAnimation();
            Changed(); return;
        }
        if (_grabbed != null) { e.Pointer.Capture(null); Released(); return; }
        if (_erasing) { _erasing = false; e.Pointer.Capture(null); return; }
        if (_drawing == null) return;
        // Un clic senza trascinare lascia un punto con la penna e niente con le forme.
        var a = _drawing.Points[0]; var b = _drawing.Points[1];
        double minSize = IsZone(_drawing.Kind) ? Math.Max(8, Math.Max(_image!.Width, _image.Height) * 0.01) : Math.Min(_drawing.Width, 6 * _image!.Width / ImageRect().Width);
        if (_drawing.Kind is not (Tool.Pen or Tool.Marker) && Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y)) < minSize)
        { _marks.Remove(_drawing); _actions.RemoveAll(x => ReferenceEquals(x.Mark, _drawing)); }
        _drawing = null;
        e.Pointer.Capture(null);
        Changed();
    }

    public void HandleKey(KeyEventArgs e)
    {
        bool cmd = e.KeyModifiers.HasFlag(PlatformKeys.Command);
        if (_typing != null)
        {
            if (e.Key == Key.Enter) { FinishTyping(); Changed(); }
            else if (e.Key == Key.Escape) CancelTyping();
            else if (e.Key == Key.Back) { if (_typing.Text.Length > 0) _typing.Text = _typing.Text[..^1]; }
            else return;
            e.Handled = true; InvalidateVisual();
            return;
        }
        if (_selected != null && e.Key == Key.Escape) { _selected = null; Changed(); }
        else if (_selected != null && e.Key is (Key.Delete or Key.Back)) DeleteSelected();
        else if (_selected != null && cmd && e.Key == Key.D) DuplicateSelected();
        else if (e.Key == Key.Escape) { if (CloseRequested != null) CloseRequested(); else Close(null); }
        else if (cmd && e.Key == Key.Z && e.KeyModifiers.HasFlag(KeyModifiers.Shift)) Choose(Tool.Redo);
        else if (cmd && e.Key == Key.Z) Choose(Tool.Undo);
        else if (cmd && e.Key == Key.Y) Choose(Tool.Redo);
        else if (cmd && e.Key == Key.S) Save();
        else return;
        e.Handled = true;
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (_typing == null || string.IsNullOrEmpty(e.Text)) return;
        foreach (char ch in e.Text) if (!char.IsControl(ch) && _typing.Text.Length < 200) _typing.Text += ch;
        e.Handled = true;
        InvalidateVisual();
    }

    // ------------------------------------------------------------------ salvataggio (SkiaSharp, alla risoluzione della foto)
    public void Save()
    {
        FinishTyping(); _selected = null;
        if (_image == null) return;
        try
        {
            string folder = Path.GetDirectoryName(_path) ?? "", name = Path.GetFileNameWithoutExtension(_path);
            bool png = string.Equals(Path.GetExtension(_path), ".png", StringComparison.OrdinalIgnoreCase);
            string extension = png ? ".png" : ".jpg";
            string target = Path.Combine(folder, name + " (modificata)" + extension);
            for (int n = 2; File.Exists(target); n++) target = Path.Combine(folder, name + " (modificata " + n + ")" + extension);
            using var rendered = RenderFull();
            using var cropped = Cropped ? CropBitmap(rendered, Crop) : null;
            var output = cropped ?? rendered;
            try { Write(output, target, png); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                // Cartella di sola lettura (disco di rete): si salva in Immagini.
                string pictures = global::CinecoreMac.PlatformPaths.Pictures;
                target = Path.Combine(pictures, Path.GetFileName(target));
                for (int n = 2; File.Exists(target); n++) target = Path.Combine(pictures, name + " (modificata " + n + ")" + extension);
                Write(output, target, png);
            }
            Close(target);
        }
        catch (Exception ex) { _note = "Salvataggio non riuscito: " + ex.Message; Changed(); }
    }

    private static SKBitmap CropBitmap(SKBitmap source, Rect r)
    {
        var rect = SKRectI.Round(new SKRect((float)r.X, (float)r.Y, (float)r.Right, (float)r.Bottom));
        rect.Intersect(new SKRectI(0, 0, source.Width, source.Height));
        var result = new SKBitmap(Math.Max(1, rect.Width), Math.Max(1, rect.Height));
        using var c = new SKCanvas(result);
        c.DrawBitmap(source, rect, new SKRect(0, 0, result.Width, result.Height));
        return result;
    }

    private static void Write(SKBitmap image, string path, bool png)
    {
        using var data = image.Encode(png ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg, png ? 100 : 93);
        using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        data.SaveTo(fs);
    }

    /// <summary>Foto, filtro e segni alla risoluzione della foto (Render di Windows, con Skia).</summary>
    private SKBitmap RenderFull()
    {
        var image = _image!;
        var result = Develop(image, _filter, _adjust, Intensity);
        Pixelate(result, 1);
        using var c = new SKCanvas(result);
        Paint(c, _marks, 1);
        return result;
    }
}
