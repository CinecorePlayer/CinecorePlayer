using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;

namespace CinecoreMac;

/// <summary>
/// Controlli di Foto e colori condivisi con la libreria.
/// </summary>
internal static class PhotoUi
{
    public static readonly FontFamily Font = new(AppAssets.Root + "Assets/Fonts#Inter");
    public static readonly SolidColorBrush Ink = new(), Soft = new(), Muted = new(), Canvas = new(), Surface = new(),
        Line = new(), Tint = new(), AccentBrush = new(), Primary = new(), PrimaryHover = new(), OnPrimary = new(), Hover = new(), Pressed = new(), Chosen = new();

    static PhotoUi()
    {
        UpdateTheme();
        UiTheme.Changed += UpdateTheme;
    }

    private static void UpdateTheme()
    {
        Ink.Color = UiTheme.Text;
        Soft.Color = UiTheme.SubtleText;
        Muted.Color = UiTheme.Muted;
        Canvas.Color = UiTheme.Panel;
        Surface.Color = UiTheme.Nav;
        Tint.Color = UiTheme.WithAlpha(UiTheme.Text, 22);
        Line.Color = UiTheme.WithAlpha(UiTheme.Muted, 28);
        AccentBrush.Color = UiTheme.Text; // niente blu: attivo e passaggio nel colore del testo
        Hover.Color = UiTheme.WithAlpha(UiTheme.Text, 30);
        Pressed.Color = UiTheme.WithAlpha(UiTheme.Text, 54);
        Chosen.Color = UiTheme.WithAlpha(UiTheme.Text, 42);
        Primary.Color = UiTheme.PrimaryFill(false);
        PrimaryHover.Color = UiTheme.PrimaryFill(true);
        OnPrimary.Color = UiTheme.OnPrimary;
    }

    internal sealed class Banner : Control
    {
        public IImage? Source { get; private set; }
        private Avalonia.Media.Imaging.Bitmap? ambient;

        public void Show(IImage? image)
        {
            Source = image;
            ambient?.Dispose(); ambient = null;
            if (image is Avalonia.Media.Imaging.WriteableBitmap writable)
            {
                using var buffer = writable.Lock();
                using var copy = new Avalonia.Media.Imaging.Bitmap(buffer.Format,Avalonia.Platform.AlphaFormat.Premul,buffer.Address,buffer.Size,buffer.Dpi,buffer.RowBytes);
                ambient = copy.CreateScaledBitmap(new PixelSize(9,6),Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality);
            }
            else if (image is Avalonia.Media.Imaging.Bitmap bmp)
                ambient = bmp.CreateScaledBitmap(new PixelSize(9,6),Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality);
            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            if (Source == null) return;
            var bounds = new Rect(Bounds.Size);
            if (ambient != null)
                context.DrawImage(ambient, new Rect(ambient.Size), bounds);
            else SettingsView.DrawBanner(context, bounds, Source);
            context.FillRectangle(new SolidColorBrush(UiTheme.WithAlpha(UiTheme.Panel, 182)), bounds);
        }
    }
    /// <summary>Solo per i messaggi brevi sopra la foto.</summary>
    internal static IBrush MessageShade() => new RadialGradientBrush
    {
        GradientStops = {
            new GradientStop(Color.FromArgb(202,5,7,10),0),
            new GradientStop(Color.FromArgb(156,5,7,10),.5),
            new GradientStop(Color.FromArgb(0,5,7,10),1)
        }
    };
    public static readonly IBrush CapsuleFill = new SolidColorBrush(Color.FromArgb(214, 28, 30, 36));
    public static readonly IBrush CapsuleEdge = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255));
    public static StackPanel Row(params Control[] controls)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        foreach (var control in controls) row.Children.Add(control);
        return row;
    }

    public static Button ActionButton(string icon, string label, Action click, bool primary = false)
    {
        var button = TextButton(label, click, primary);
        var row = Row(new IconView(icon) { Width = 17, Height = 17 },
            new TextBlock { Text = L10n.T(label), VerticalAlignment = VerticalAlignment.Center });
        row.Spacing = 8;
        button.Content = row;
        button.Height = 34;
        button.VerticalContentAlignment = VerticalAlignment.Center;
        button.HorizontalContentAlignment = HorizontalAlignment.Center;
        button.CornerRadius = new CornerRadius(17);
        button.Padding = new Thickness(15, 0);
        if (!primary) button.Classes.Add("secondary");
        return button;
    }

    public static Color Mix(Color a, Color b, double t) => Color.FromArgb(a.A, (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    /// <summary>Stili dei controlli delle foto: si aggiungono una volta allo stile della vista.</summary>
    public static Styles Styles()
    {
        // Nessun riquadro dietro alle icone: passaggio e scelta si leggono solo dal colore.
        IBrush hover = Brushes.Transparent, pressed = Brushes.Transparent, on = Brushes.Transparent;
        static Selector Presenter(Selector s) => s.Template().OfType<ContentPresenter>().Name("PART_ContentPresenter");
        var styles = new Styles
        {
            // Pulsante a icona come nel resto dell'app: niente fondo, al passaggio l'icona diventa piu' chiara.
            new Style(x => x.OfType<Button>().Class("ph"))
            {
                Setters =
                {
                    new Setter(TemplatedControl.BackgroundProperty, Brushes.Transparent),
                    new Setter(TemplatedControl.ForegroundProperty, Soft),
                    new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(0)),
                    new Setter(TemplatedControl.PaddingProperty, new Thickness(0)),
                    new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(10)),
                    new Setter(Layoutable.WidthProperty, 40.0),
                    new Setter(Layoutable.HeightProperty, 36.0),
                    new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Center),
                    new Setter(ContentControl.VerticalContentAlignmentProperty, VerticalAlignment.Center),
                },
            },
            new Style(x => Presenter(x.OfType<Button>().Class("ph").Class(":pointerover"))) { Setters = { new Setter(ContentPresenter.BackgroundProperty, hover), new Setter(ContentPresenter.ForegroundProperty, AccentBrush) } },
            new Style(x => Presenter(x.OfType<Button>().Class("ph").Class(":pressed"))) { Setters = { new Setter(ContentPresenter.BackgroundProperty, pressed), new Setter(ContentPresenter.ForegroundProperty, Ink) } },
            new Style(x => Presenter(x.OfType<Button>().Class("ph").Class("on"))) { Setters = { new Setter(ContentPresenter.BackgroundProperty, on), new Setter(ContentPresenter.ForegroundProperty, AccentBrush) } },
            new Style(x => Presenter(x.OfType<Button>().Class("ph").Class("love"))) { Setters = { new Setter(ContentPresenter.ForegroundProperty, new SolidColorBrush(Color.FromRgb(255, 94, 120))) } },
            new Style(x => x.OfType<Button>().Class("ph").Class(":disabled")) { Setters = { new Setter(Visual.OpacityProperty, 0.35) } },
            // X di chiusura: come tutte le X dell'app, niente fondo; al passaggio solo piu' bianca.
            new Style(x => x.OfType<Button>().Class("phX"))
            {
                Setters =
                {
                    new Setter(TemplatedControl.BackgroundProperty, Brushes.Transparent),
                    new Setter(TemplatedControl.ForegroundProperty, Soft),
                    new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(0)),
                    new Setter(TemplatedControl.PaddingProperty, new Thickness(0)),
                    new Setter(Layoutable.WidthProperty, 40.0),
                    new Setter(Layoutable.HeightProperty, 40.0),
                    new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Center),
                    new Setter(ContentControl.VerticalContentAlignmentProperty, VerticalAlignment.Center),
                },
            },
            new Style(x => Presenter(x.OfType<Button>().Class("phX").Class(":pointerover"))) { Setters = { new Setter(ContentPresenter.BackgroundProperty, Brushes.Transparent), new Setter(ContentPresenter.ForegroundProperty, Ink) } },
            new Style(x => Presenter(x.OfType<Button>().Class("phX").Class(":pressed"))) { Setters = { new Setter(ContentPresenter.BackgroundProperty, Brushes.Transparent), new Setter(ContentPresenter.ForegroundProperty, Ink) } },
            new Style(x => Presenter(x.OfType<Button>().Class("ph").Class(":disabled"))) { Setters = { new Setter(ContentPresenter.BackgroundProperty, Brushes.Transparent) } },
            // Pulsante di testo (Annulla) e pulsante pieno (Salva copia), arrotondati come quelli di macOS.
            new Style(x => x.OfType<Button>().Class("phText"))
            {
                Setters =
                {
                    new Setter(TemplatedControl.BackgroundProperty, Brushes.Transparent),
                    new Setter(TemplatedControl.ForegroundProperty, Soft),
                    new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(0)),
                    new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(17)),
                    new Setter(TemplatedControl.PaddingProperty, new Thickness(16, 7)),
                    new Setter(TemplatedControl.FontFamilyProperty, Font),
                    new Setter(TemplatedControl.FontSizeProperty, 13.0),
                    new Setter(TemplatedControl.FontWeightProperty, FontWeight.SemiBold),
                },
            },
            new Style(x => Presenter(x.OfType<Button>().Class("phText").Class(":pointerover"))) { Setters = { new Setter(ContentPresenter.BackgroundProperty, Brushes.Transparent), new Setter(ContentPresenter.ForegroundProperty, AccentBrush) } },
            new Style(x => Presenter(x.OfType<Button>().Class("phText").Class(":pressed"))) { Setters = { new Setter(ContentPresenter.BackgroundProperty, Brushes.Transparent), new Setter(ContentPresenter.ForegroundProperty, Ink) } },
            // Pulsante secondario (Annulla accanto a Fine): fondo tenue fisso, al passaggio appena piu' chiaro.
            new Style(x => x.OfType<Button>().Class("phText").Class("secondary")) { Setters = { new Setter(TemplatedControl.BackgroundProperty, Brushes.Transparent) } },
            new Style(x => Presenter(x.OfType<Button>().Class("phText").Class("secondary").Class(":pointerover"))) { Setters = { new Setter(ContentPresenter.BackgroundProperty, Brushes.Transparent), new Setter(ContentPresenter.ForegroundProperty, Ink) } },
            new Style(x => Presenter(x.OfType<Button>().Class("phText").Class("secondary").Class(":disabled"))) { Setters = { new Setter(ContentPresenter.BackgroundProperty, Brushes.Transparent) } },
            // Scheda scelta (Regola, Filtri…): pillola chiara come il controllo a segmenti di Foto.
            new Style(x => Presenter(x.OfType<Button>().Class("phText").Class("on"))) { Setters = { new Setter(ContentPresenter.BackgroundProperty, Brushes.Transparent), new Setter(ContentPresenter.ForegroundProperty, Ink) } },
            // Pulsante principale (Fine, Modifica) come nel resto dell'app: bianco con testo nero, mai l'accento.
            new Style(x => x.OfType<Button>().Class("phText").Class("primary")) { Setters = { new Setter(TemplatedControl.BackgroundProperty, Primary), new Setter(TemplatedControl.ForegroundProperty, OnPrimary) } },
            new Style(x => Presenter(x.OfType<Button>().Class("phText").Class("primary").Class(":pointerover"))) { Setters = { new Setter(ContentPresenter.BackgroundProperty, PrimaryHover), new Setter(ContentPresenter.ForegroundProperty, OnPrimary) } },
            new Style(x => Presenter(x.OfType<Button>().Class("phText").Class("primary").Class(":pressed"))) { Setters = { new Setter(ContentPresenter.BackgroundProperty, new SolidColorBrush(Color.FromRgb(200, 203, 208))), new Setter(ContentPresenter.ForegroundProperty, OnPrimary) } },
            // Spenti: i colori del tema, attenuati. Senza, il tema di sistema li scriveva in bianco anche sul chiaro.
            new Style(x => Presenter(x.OfType<Button>().Class("ph").Class(":disabled"))) { Setters = { new Setter(ContentPresenter.ForegroundProperty, Soft) } },
            new Style(x => x.OfType<Button>().Class("phText").Class(":disabled")) { Setters = { new Setter(Visual.OpacityProperty, 0.4) } },
            new Style(x => Presenter(x.OfType<Button>().Class("phText").Class("secondary").Class(":disabled"))) { Setters = { new Setter(ContentPresenter.ForegroundProperty, Soft) } },
            new Style(x => Presenter(x.OfType<Button>().Class("phText").Class("primary").Class(":disabled"))) { Setters = { new Setter(ContentPresenter.BackgroundProperty, Primary), new Setter(ContentPresenter.ForegroundProperty, OnPrimary) } },
            // Suggerimenti scuri e compatti.
            new Style(x => x.OfType<ToolTip>())
            {
                Setters =
                {
                    new Setter(TemplatedControl.BackgroundProperty, new SolidColorBrush(Color.FromArgb(236, 24, 26, 32))),
                    new Setter(TemplatedControl.ForegroundProperty, Ink),
                    new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(0)),
                    new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(7)),
                    new Setter(TemplatedControl.FontFamilyProperty, Font),
                    new Setter(TemplatedControl.FontSizeProperty, 12.0),
                    new Setter(TemplatedControl.PaddingProperty, new Thickness(9, 5)),
                },
            },
        };
        return styles;
    }

    /// <summary>Pulsante con un'icona Lucide e il suggerimento.</summary>
    public static Button IconButton(string icon, string tip, Action click, double size = 20)
    {
        var button = new Button { Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand), Content = new IconView(icon) { Width = size, Height = size } };
        button.Classes.Add("ph");
        ToolTip.SetTip(button, L10n.T(tip));
        button.Click += (_, _) => click();
        return button;
    }

    public static Button TextButton(string text, Action click, bool primary = false)
    {
        var button = new Button { Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand), Content = L10n.T(text) };
        button.Classes.Add("phText");
        if (primary) button.Classes.Add("primary");
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>Capsula scura che galleggia sulla foto (barre degli strumenti).</summary>
    public static Border Capsule(Control child, double radius = 22) => new GlassCapsule
    {
        Background = CapsuleFill,
        BorderBrush = CapsuleEdge,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(radius),
        Padding = new Thickness(6),
        Child = child,
        BoxShadow = new BoxShadows(new BoxShadow { OffsetY = 6, Blur = 24, Color = Color.FromArgb(90, 0, 0, 0) }),
    };

    public static TextBlock Label(string text, double size, FontWeight weight, IBrush brush) => new()
    {
        Text = L10n.T(text), FontFamily = Font, FontSize = size, FontWeight = weight, Foreground = brush,
        TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>Separatore verticale sottile fra gruppi di pulsanti.</summary>
    public static Border Divider() => new() { Width = 1, Height = 20, Margin = new Thickness(6, 0), Background = Line, VerticalAlignment = VerticalAlignment.Center };
}

/// <summary>Un'icona Lucide (Assets/Icons.Lucide) nel colore del testo del pulsante che la contiene.</summary>
internal sealed class IconView : Control
{
    private string _name;
    public IconView(string name) { _name = name; IsHitTestVisible = false; }
    public string Name2 { get => _name; set { _name = value; InvalidateVisual(); } }
    private ContentPresenter? _presenter;

    // Il colore viene dal pulsante (passaggio, pressione, scelta): quando cambia l'icona va ridisegnata, altrimenti
    // le X fuori dal vetro restavano ferme al passaggio del mouse.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _presenter = this.FindAncestorOfType<ContentPresenter>();
        if (_presenter != null) _presenter.PropertyChanged += PresenterChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_presenter != null) _presenter.PropertyChanged -= PresenterChanged;
        _presenter = null;
    }

    private void PresenterChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == ContentPresenter.ForegroundProperty) InvalidateVisual();
    }

    public override void Render(DrawingContext ctx)
    {
        var color = (this.FindAncestorOfType<ContentPresenter>()?.Foreground as ISolidColorBrush)?.Color ?? Colors.White;
        var r = new Rect(Bounds.Size);
        if (SvgIcon.Get("Icons.Lucide/" + _name + ".svg") is { } icon) icon.Draw(ctx, r, color);
        else WinSymbol.Draw(ctx, r, _name, color);
    }
}
