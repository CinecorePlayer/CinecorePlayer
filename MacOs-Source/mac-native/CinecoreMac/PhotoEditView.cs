using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Tool = CinecoreMac.PhotoEditCanvas.Tool;

namespace CinecoreMac;

/// <summary>Editor non distruttivo con anteprima e pannello di strumenti laterale.</summary>
internal sealed class PhotoEditView : Grid
{
    public event Action<string?>? Closed;

    private enum Tab { Adjust, Filters, Crop, Draw }
    private readonly PhotoEditCanvas _canvas = new();
    private readonly Dictionary<Tab, Button> _tabs = new();
    private readonly Dictionary<Tool, Button> _toolButtons = new();
    private readonly Button _undo, _redo, _save, _compare;
    private readonly TextBlock _dimensions, _strengthValue, _error;
    private readonly Border _before;
    private readonly List<(Color Ink, Button Button, Ellipse Ring)> _swatches = new();
    private Ellipse? _customRing, _customFill;
    private IBrush? _rainbow;
    private readonly PhotoSlider _amount = new() { Minimum = 1, ResetValue = 25 }, _opacity = new() { Minimum = 5, ResetValue = 100 };
    private readonly TextBlock _amountName = PhotoUi.Label("Spessore", 13, FontWeight.Medium, PhotoUi.Ink), _amountValue = PhotoUi.Label("", 12.5, FontWeight.SemiBold, PhotoUi.Soft),
        _opacityValue = PhotoUi.Label("", 12.5, FontWeight.SemiBold, PhotoUi.Soft), _drawHint = PhotoUi.Label("", 12, FontWeight.Normal, PhotoUi.Soft);
    private readonly InkSample _sample = new();
    private Button _filled = null!, _dashed = null!, _duplicate = null!, _raise = null!, _remove = null!, _clear = null!;
    private Control _inkRows = null!, _opacityRow = null!, _amountRow = null!;
    private readonly List<Image> _filterPreviews = new();
    private readonly List<TextBlock> _filterNames = new();
    private readonly List<Border> _filterFrames = new();
    private readonly List<(PhotoSlider Slider, TextBlock Value)> _sliders = new();
    private readonly PhotoSlider _strength = new() { Minimum = 0, ResetValue = 100 };
    private readonly Control _adjustPage, _filterPage, _cropPage, _drawPage;
    private readonly ScrollViewer _filterScroll = new();
    private readonly Grid _prompt;
    private readonly Border _inspector;
    private readonly PhotoUi.Banner _banner = new() { IsHitTestVisible = false };
    private readonly StackPanel _history;
    private Tool _lastDrawTool = Tool.Pen;
    private int _previewJob;
    private string? _previewKey;

    public bool IsOpen => IsVisible;
    /// <summary>"Continua a modificare": la chiusura chiesta e' stata rifiutata.</summary>
    public event Action? CloseRefused;
    public void AskClose() => RequestClose();
    private void RefuseClose() { HidePrompt(); CloseRefused?.Invoke(); }

    public PhotoEditView()
    {
        IsVisible = false; Focusable = true; ClipToBounds = true;
        Background = PhotoUi.Canvas;
        Children.Add(_banner);
        Styles.Add(PhotoUi.Styles());

        var close = PhotoUi.IconButton("arrow-left", "Torna alla foto (Esc)", RequestClose);

        _dimensions = PhotoUi.Label("", 12, FontWeight.Normal, PhotoUi.Soft);
        var title = PhotoUi.Row(close, _dimensions);
        title.HorizontalAlignment = HorizontalAlignment.Left;
        title.Spacing = 14;

        _undo = PhotoUi.IconButton("undo", "Annulla modifica", () => _canvas.Choose(Tool.Undo), 19);
        _redo = PhotoUi.IconButton("redo", "Ripeti modifica", () => _canvas.Choose(Tool.Redo), 19);
        _compare = PhotoUi.ActionButton("contrast", "Confronta", () => Compare(!_canvas.Comparing));
        ToolTip.SetTip(_compare, L10n.T("Mostra o nascondi la foto originale"));
        _save = PhotoUi.ActionButton("image", "Salva copia", _canvas.Save, primary: true);
        _history = PhotoUi.Row(_undo, _redo, PhotoUi.Divider(), _compare);
        _history.Spacing = 8;
        _history.HorizontalAlignment = HorizontalAlignment.Center;
        _history.VerticalAlignment = VerticalAlignment.Bottom;
        _save.HorizontalAlignment = HorizontalAlignment.Right;
        Children.Add(_canvas);
        Children.Add(_history);
        _before = new Border
        {
            Padding = new Thickness(15, 7), CornerRadius = new CornerRadius(14),
            Background = PhotoUi.Surface, IsVisible = false, IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(24, 94, 0, 0), Child = PhotoUi.Label("Originale", 13, FontWeight.SemiBold, PhotoUi.Ink)
        };
        Children.Add(_before);

        var tabs = PhotoUi.Row();
        tabs.Spacing = 8;
        tabs.HorizontalAlignment = HorizontalAlignment.Center;
        foreach (var (tab, label) in new[] { (Tab.Adjust, "Regola"), (Tab.Filters, "Filtri"),
            (Tab.Crop, "Ritaglia"), (Tab.Draw, "Disegna") })
        {
            var b = PhotoUi.TextButton(label, () => ShowTab(tab));
            b.Padding = new Thickness(8, 8);
            _tabs.Add(tab, b);
            tabs.Children.Add(b);
        }
        var bar = new Grid { Height = 64, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(24, 0), Children = { title, tabs, _save } };
        if (OperatingSystem.IsMacOS()) title.Margin = new Thickness(66, 0, 0, 0);
        Children.Add(bar);
        _strengthValue = PhotoUi.Label("", 13, FontWeight.SemiBold, PhotoUi.Ink);
        _strengthValue.HorizontalAlignment = HorizontalAlignment.Right;
        _adjustPage = BuildAdjustPage();
        _filterPage = BuildFilterPage();
        _cropPage = BuildCropPage();
        _drawPage = BuildDrawPage();
        var pages = new Grid { Children = { _adjustPage, _filterPage, _cropPage, _drawPage } };
        _inspector = new Border
        {
            Child = pages, VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 66, 18, 66)
        };
        Children.Add(_inspector);
        _error = PhotoUi.Label("", 14, FontWeight.Medium, PhotoUi.Ink);
        _error.VerticalAlignment = VerticalAlignment.Bottom;
        _error.HorizontalAlignment = HorizontalAlignment.Left;
        _error.Margin = new Thickness(22);
        Children.Add(_error);
        _prompt = BuildPrompt();
        Children.Add(_prompt);

        _canvas.StateChanged += Refresh;
        _canvas.CloseRequested += RequestClose;
        _canvas.PhotoLoaded += () => { PlaceInspector(); _banner.Show(_canvas.Backdrop); if (CurrentTab == Tab.Filters) LoadFilterPreviews(); };
        _canvas.Closed += saved => { _banner.Show(null); ReleasePreviews(); IsVisible = false; Closed?.Invoke(saved); };
    }

    private void Compare(bool on)
    {
        _canvas.Compare(on);
        _before.IsVisible = on;
        _save.IsEnabled = !on && _canvas.HasChanges;
        _compare.Classes.Set("on", on);
        _canvas.IsHitTestVisible = !on;
        _inspector.IsEnabled = !on;
        _undo.IsEnabled = !on && _canvas.CanUndo;
        _redo.IsEnabled = !on && _canvas.CanRedo;
    }

    private static Button ToolButton(string icon, string label, Action click)
    {
        var b = PhotoUi.IconButton(icon, label, click);
        var image = (IconView)b.Content!;
        b.Content = null;
        image.HorizontalAlignment = HorizontalAlignment.Center;
        var name = PhotoUi.Label(label, 12, FontWeight.Medium, PhotoUi.Ink);
        name.HorizontalAlignment = HorizontalAlignment.Center;
        name.ClearValue(TextBlock.ForegroundProperty); // segue il pulsante: acceso se scelto o sotto il puntatore
        b.Foreground = PhotoUi.Muted;
        b.Content = new StackPanel { Spacing = 7, Children = { image, name } };
        b.Margin = new Thickness(2);
        b.Width = double.NaN; b.Height = 62;
        b.HorizontalAlignment = HorizontalAlignment.Stretch;
        return b;
    }

    private static Border Rule() => new() { Height = 1, Background = PhotoUi.Line };

    private static Control Heading(string title, Button? command = null)
    {
        var name = PhotoUi.Label(title, 11.5, FontWeight.SemiBold, PhotoUi.Muted);
        name.Text = name.Text?.ToUpperInvariant();
        var row = new Grid { Height = 36, Children = { name } };
        if (command != null) { command.HorizontalAlignment = HorizontalAlignment.Right; row.Children.Add(command); }
        return row;
    }

    private static ScrollViewer Scroll(Control content) => new()
    {
        Content = content, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
    };

    private static StackPanel Section() => new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(20, 15, 20, 24), Spacing = 10 };

    private Control BuildAdjustPage()
    {
        var body = Section();
        var enhance = PhotoUi.ActionButton("wand-sparkles", "Migliora", _canvas.AutoEnhance);
        var reset = PhotoUi.TextButton("Azzera", _canvas.ResetAdjust);
        ToolTip.SetTip(reset, L10n.T("Azzera regolazioni"));
        var commands = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(reset, 1);
        reset.Margin = new Thickness(8, 0, 0, 0);
        commands.Children.Add(enhance); commands.Children.Add(reset);
        body.Children.Add(PhotoUi.Label("Istogramma", 19, FontWeight.SemiBold, PhotoUi.Ink));
        body.Children.Add(_canvas.Histogram);
        body.Children.Add(commands);
        string section = "";
        for (int i = 0; i < PhotoEditCanvas.Adjustments.Length; i++)
        {
            var (name, group) = PhotoEditCanvas.Adjustments[i];
            if (group != section)
            {
                if (i > 0) body.Children.Add(Rule());
                body.Children.Add(Heading(group));
                section = group;
            }
            int index = i;
            var caption = PhotoUi.Label(name, 13, FontWeight.Medium, PhotoUi.Ink);
            var value = PhotoUi.Label("0", 12.5, FontWeight.SemiBold, PhotoUi.Soft);
            value.HorizontalAlignment = HorizontalAlignment.Right;
            var slider = new PhotoSlider { Track = Gradient(i) };
            slider.BeginEdit += _canvas.BeginAdjustment;
            slider.EndEdit += _canvas.EndAdjustment;
            slider.ValueChanged += v => _canvas.SetAdjust(index, v / 100);
            Avalonia.Automation.AutomationProperties.SetName(slider, L10n.T(name));
            ToolTip.SetTip(slider, L10n.T("Doppio clic per azzerare"));
            _sliders.Add((slider, value));
            var line = new Grid { ColumnDefinitions = new ColumnDefinitions("112,*,42"), MinHeight = 28 };
            Grid.SetColumn(slider, 1); Grid.SetColumn(value, 2);
            line.Children.Add(caption); line.Children.Add(slider); line.Children.Add(value);
            body.Children.Add(line);
        }
        return Scroll(body);
    }

    private static IBrush? Gradient(int index)
    {
        string[] colors = index switch
        {
            7 or 8 => new[] { "#767881", "#C8738C", "#F2AE55", "#86D889", "#56B9E6" },
            9 => new[] { "#538FFF", "#BBBBB9", "#FFB447" },
            10 => new[] { "#60C286", "#B1ADB2", "#EB68B9" },
            _ => Array.Empty<string>()
        };
        if (colors.Length == 0) return null;
        var brush = new LinearGradientBrush { StartPoint = RelativePoint.TopLeft, EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative) };
        for (int i = 0; i < colors.Length; i++) brush.GradientStops.Add(new GradientStop(Color.Parse(colors[i]), i / (double)(colors.Length - 1)));
        return brush;
    }

    private Control BuildFilterPage()
    {
        var grid = new Avalonia.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(14, 8, 14, 16) };
        for (int i = 0; i < PhotoEditCanvas.Filters.Length; i++)
        {
            int index = i;
            var preview = new Image { Stretch = Stretch.UniformToFill };
            var picture = new Border
            {
                Height = 88, CornerRadius = new CornerRadius(5), ClipToBounds = true,
                Child = preview, Background = PhotoUi.Tint
            };
            var frame = new Border
            {
                CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(2),
                Padding = new Thickness(2), BorderBrush = Brushes.Transparent, Child = picture
            };
            var name = PhotoUi.Label(PhotoEditCanvas.Filters[i].Name, 12, FontWeight.Medium, PhotoUi.Soft);
            name.HorizontalAlignment = HorizontalAlignment.Center;
            var tile = new Button
            {
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(14),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(2, 2, 2, 7), Margin = new Thickness(2), Cursor = new Cursor(StandardCursorType.Hand),
                Content = new StackPanel { Spacing = 3, Children = { frame, name } }
            };
            tile.Click += (_, _) => _canvas.SetFilter(index);
            grid.Children.Add(tile);
            _filterPreviews.Add(preview); _filterNames.Add(name); _filterFrames.Add(frame);
        }
        _filterScroll.Content = grid;
        _filterScroll.HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
        _filterScroll.VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto;
        _strength.BeginEdit += _canvas.BeginAdjustment;
        _strength.EndEdit += _canvas.EndAdjustment;
        _strength.ValueChanged += v => _canvas.SetIntensity(v / 100);
        Avalonia.Automation.AutomationProperties.SetName(_strength, L10n.T("Intensità"));
        var top = new StackPanel
        {
            Margin = new Thickness(20, 15, 20, 0), Spacing = 6,
            Children = { new Grid { Children = { PhotoUi.Label("Intensità", 14, FontWeight.SemiBold, PhotoUi.Ink), _strengthValue } }, _strength, Rule() }
        };
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(_filterScroll, 1);
        layout.Children.Add(top); layout.Children.Add(_filterScroll);
        return layout;
    }

    private void ReleasePreviews()
    {
        _previewJob++;
        _previewKey = null;
        foreach (var image in _filterPreviews)
        {
            var old = image.Source as IDisposable;
            image.Source = null;
            old?.Dispose();
        }
    }

    private void LoadFilterPreviews()
    {
        if (_canvas.IsLoading || !IsVisible || _previewKey == _canvas.PreviewKey) return;
        ReleasePreviews();
        _previewKey = _canvas.PreviewKey;
        int job = ++_previewJob;
        for (int i = 0; i < _filterPreviews.Count; i++)
        {
            int index = i;
            Dispatcher.UIThread.Post(() =>
            {
                if (job == _previewJob && IsVisible) _filterPreviews[index].Source = _canvas.FilterPreview(index, 240);
            }, DispatcherPriority.Background);
        }
    }

    private Control BuildCropPage()
    {
        var body = Section();
        body.Children.Add(Heading("Orientamento"));
        var transform = new Avalonia.Controls.Primitives.UniformGrid { Columns = 4 };
        transform.Children.Add(ToolButton("rotate-ccw", "Sinistra", () => _canvas.Rotate(false)));
        transform.Children.Add(ToolButton("rotate-cw", "Destra", () => _canvas.Rotate(true)));
        transform.Children.Add(ToolButton("flip-horizontal-2", "Rifletti", _canvas.Flip));
        transform.Children.Add(ToolButton("flip-vertical", "Capovolgi", _canvas.FlipVertical));
        body.Children.Add(transform);
        body.Children.Add(Rule());
        body.Children.Add(Heading("Proporzioni"));
        var ratios = new Avalonia.Controls.Primitives.UniformGrid { Columns = 3 };
        foreach (var (label, ratio) in new[] { ("1:1", 1d), ("4:3", 4d/3), ("3:2", 1.5), ("16:9", 16d/9), ("4:5", .8), ("9:16", 9d/16) })
        {
            var outline = new Border
            {
                Width = Math.Min(32, 24 * ratio), Height = Math.Min(24, 32 / ratio),
                BorderBrush = PhotoUi.Soft, BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(3),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            var caption = PhotoUi.Label(label, 12, FontWeight.Medium, PhotoUi.Ink);
            caption.HorizontalAlignment = HorizontalAlignment.Center;
            var b = PhotoUi.TextButton(label, () => _canvas.SetCropRatio(ratio));
            b.Padding = new Thickness(4); b.Margin = new Thickness(3);
            b.CornerRadius = new CornerRadius(10);
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.HorizontalContentAlignment = HorizontalAlignment.Center;
            b.VerticalContentAlignment = VerticalAlignment.Center;
            b.Height = 62;
            b.Classes.Add("secondary");
            b.Content = new StackPanel { Spacing = 7, Children = { new Grid { Height = 24, Children = { outline } },
                caption } };
            ratios.Children.Add(b);
        }
        body.Children.Add(ratios);
        var hint = PhotoUi.Label("Scegli un formato o trascina gli angoli della foto per ritagliare liberamente.", 13, FontWeight.Normal, PhotoUi.Soft);
        hint.TextWrapping = TextWrapping.Wrap;
        hint.TextTrimming = TextTrimming.None;
        body.Children.Add(hint);
        var restore = PhotoUi.ActionButton("rotate-ccw", "Ripristina ritaglio", _canvas.ResetCrop);
        restore.Padding = new Thickness(0); restore.HorizontalAlignment = HorizontalAlignment.Left;
        body.Children.Add(restore);
        return Scroll(body);
    }

    private static readonly Tool[] DrawTools =
    {
        Tool.Select, Tool.Pen, Tool.Marker, Tool.Eraser,
        Tool.Line, Tool.Arrow, Tool.Box, Tool.Ellipse,
        Tool.Text, Tool.Number, Tool.Blur, Tool.Pixelate,
    };

    /// <summary>Nome a sinistra, cursore e valore: le stesse tre colonne di "Regola".</summary>
    private static Grid SliderRow(TextBlock name, PhotoSlider slider, TextBlock value)
    {
        value.HorizontalAlignment = HorizontalAlignment.Right;
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("92,*,46"), MinHeight = 28, Children = { name, slider, value } };
        Grid.SetColumn(slider, 1); Grid.SetColumn(value, 2);
        return line;
    }

    /// <summary>Righe di pulsanti tutti larghi uguali, con lo stesso spazio fra loro.</summary>
    private static Grid Equal(double gap, params Control[] controls)
    {
        var grid = new Grid();
        for (int i = 0; i < controls.Length; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            controls[i].Margin = new Thickness(i == 0 ? 0 : gap / 2, 0, i == controls.Length - 1 ? 0 : gap / 2, 0);
            controls[i].HorizontalAlignment = HorizontalAlignment.Stretch;
            Grid.SetColumn(controls[i], i);
            grid.Children.Add(controls[i]);
        }
        return grid;
    }

    private static Button Toggle(string label, Action click)
    {
        var b = PhotoUi.TextButton(label, click);
        b.Classes.Add("secondary");
        b.Foreground = PhotoUi.Muted;
        b.Height = 34; b.Padding = new Thickness(6, 0); b.CornerRadius = new CornerRadius(10);
        b.HorizontalContentAlignment = HorizontalAlignment.Center; b.VerticalContentAlignment = VerticalAlignment.Center;
        return b;
    }

    private Control BuildDrawPage()
    {
        var body = Section();
        body.Spacing = 12;
        for (int row = 0; row < DrawTools.Length / 4; row++)
        {
            var line = new List<Control>();
            foreach (var t in DrawTools.Skip(row * 4).Take(4))
            {
                var tool = t;
                var b = ToolButton(Icon(tool), PhotoEditCanvas.ToolName(tool), () => { _lastDrawTool = tool; _canvas.Choose(tool); });
                b.Height = 60; b.Margin = default;
                _toolButtons[tool] = b;
                line.Add(b);
            }
            body.Children.Add(Equal(6, line.ToArray()));
        }
        body.Children.Add(Rule());

        // Com'e' il tratto, prima di disegnarlo.
        body.Children.Add(_sample);
        foreach (var (slider, name) in new[] { (_amount, "Spessore"), (_opacity, "Opacità") })
        {
            slider.BeginEdit += _canvas.BeginAdjustment;
            slider.EndEdit += _canvas.EndAdjustment;
            Avalonia.Automation.AutomationProperties.SetName(slider, L10n.T(name));
        }
        _amount.ValueChanged += _canvas.SetAmount;
        _opacity.ValueChanged += _canvas.SetOpacity;
        body.Children.Add(_amountRow = SliderRow(_amountName, _amount, _amountValue));
        body.Children.Add(_opacityRow = SliderRow(PhotoUi.Label("Opacità", 13, FontWeight.Medium, PhotoUi.Ink), _opacity, _opacityValue));
        _filled = Toggle("Pieno", () => _canvas.SetFilled(!_canvas.Filled));
        _dashed = Toggle("Tratteggio", () => _canvas.SetDashed(!_canvas.Dashed));
        body.Children.Add(Equal(8, _filled, _dashed));
        body.Children.Add(Rule());

        // Colori: due righe da sette, l'ultima casella di ognuna e' "altro" e contagocce.
        var inks = new List<Control>();
        foreach (var ink in PhotoEditCanvas.Inks)
        {
            var chosen = ink;
            var (b, ring, _) = Swatch(new SolidColorBrush(ink), () => _canvas.SetColor(chosen));
            inks.Add(b);
            _swatches.Add((ink, b, ring));
        }
        _rainbow = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops = { new(Color.FromRgb(255, 80, 80), 0), new(Color.FromRgb(255, 210, 60), .25), new(Color.FromRgb(70, 200, 120), .5), new(Color.FromRgb(70, 140, 255), .75), new(Color.FromRgb(190, 90, 230), 1) },
        };
        (var custom, _customRing, _customFill) = Swatch(_rainbow, () => MacColorPanel.Show(_canvas.CurrentColor, "Colore", c => _canvas.SetColor(c)));
        ToolTip.SetTip(custom, L10n.T("Altri colori…"));
        var picker = PhotoUi.IconButton("pipette", PhotoEditCanvas.ToolName(Tool.Picker), () => _canvas.Choose(Tool.Picker), 18);
        picker.Width = double.NaN; picker.Height = 36;
        _toolButtons[Tool.Picker] = picker;
        inks.Insert(6, custom); inks.Add(picker);
        body.Children.Add(_inkRows = new StackPanel { Spacing = 4, Children = { Equal(0, inks.Take(7).ToArray()), Equal(0, inks.Skip(7).ToArray()) } });
        body.Children.Add(Rule());

        _duplicate = ToolButton("copy", "Duplica", _canvas.DuplicateSelected);
        _raise = ToolButton("bring-front", "Davanti", _canvas.RaiseSelected);
        _remove = ToolButton("trash-2", "Elimina", _canvas.DeleteSelected);
        _clear = ToolButton("x", "Togli tutti", _canvas.ClearMarks);
        foreach (var b in new[] { _duplicate, _raise, _remove, _clear }) b.Height = 60;
        body.Children.Add(Equal(6, _duplicate, _raise, _remove, _clear));
        _drawHint.TextWrapping = TextWrapping.Wrap; _drawHint.TextTrimming = TextTrimming.None; _drawHint.MinHeight = 32;
        body.Children.Add(_drawHint);
        return Scroll(body);
    }

    private static (Button Button, Ellipse Ring, Ellipse Fill) Swatch(IBrush fill, Action click)
    {
        var ring = new Ellipse { Width = 30, Height = 30, Stroke = PhotoUi.Ink, StrokeThickness = 1.6, IsVisible = false };
        var dot = new Ellipse { Width = 22, Height = 22, Fill = fill, Stroke = PhotoUi.Line, StrokeThickness = 1 };
        var b = new Button { Content = new Grid { Children = { ring, dot } }, Cursor = new Cursor(StandardCursorType.Hand) };
        b.Classes.Add("ph"); b.Width = double.NaN; b.Height = 36;
        b.Click += (_, _) => click();
        return (b, ring, dot);
    }

    private static string Icon(Tool tool) => tool switch
    {
        Tool.Select => "pointer", Tool.Pen => "pen-tool", Tool.Marker => "highlighter", Tool.Line => "slash", Tool.Arrow => "move-up-right", Tool.Box => "square",
        Tool.Ellipse => "circle", Tool.Number => "number-one", Tool.Blur => "droplet", Tool.Pixelate => "grid-3x3", Tool.Eraser => "eraser", _ => "type",
    };

    private void RefreshDraw()
    {
        var tool = _canvas.CurrentTool; var kind = _canvas.StyleKind;
        bool styled = kind is not (Tool.Select or Tool.Eraser or Tool.Picker), zone = PhotoEditCanvas.IsZone(kind), inked = styled && !zone;
        _amountName.Text = L10n.T(zone ? "Intensità" : kind is Tool.Text or Tool.Number ? "Grandezza" : "Spessore");
        _amountRow.IsEnabled = styled; _amountRow.Opacity = styled ? 1 : .35;
        _opacityRow.IsEnabled = inked; _opacityRow.Opacity = inked ? 1 : .35;
        _inkRows.IsEnabled = inked || tool is Tool.Select or Tool.Picker; _inkRows.Opacity = _inkRows.IsEnabled ? 1 : .35;
        _amount.Value = _canvas.Amount; _opacity.Value = _canvas.InkOpacity;
        _amountValue.Text = styled ? $"{_amount.Value:0}" : "—"; _opacityValue.Text = inked ? $"{_opacity.Value:0}%" : "—";
        _filled.IsEnabled = PhotoEditCanvas.IsShape(kind) || kind is Tool.Text or Tool.Number;
        _filled.Content = L10n.T(kind == Tool.Text ? "Sfondo" : "Pieno");
        _dashed.IsEnabled = kind is Tool.Pen or Tool.Marker or Tool.Line or Tool.Arrow or Tool.Box or Tool.Ellipse;
        foreach (var b in new[] { _filled, _dashed }) b.Opacity = b.IsEnabled ? 1 : .35;
        _filled.Classes.Set("on", _filled.IsEnabled && _canvas.Filled); _dashed.Classes.Set("on", _dashed.IsEnabled && _canvas.Dashed);
        _duplicate.IsEnabled = _raise.IsEnabled = _remove.IsEnabled = _canvas.HasSelection;
        _clear.IsEnabled = _canvas.HasMarks;
        _sample.Show(kind, _canvas.CurrentColor, _canvas.ShownAmount, _canvas.InkOpacity / 100, _canvas.Filled && _filled.IsEnabled, _canvas.Dashed && _dashed.IsEnabled);
        _drawHint.Text = L10n.T(tool switch
        {
            Tool.Select => _canvas.HasSelection ? "Trascina per spostare, usa le maniglie per ridimensionare. Canc elimina." : "Clicca un segno per spostarlo o cambiarlo. Doppio clic su un testo per riscriverlo.",
            Tool.Pen or Tool.Marker or Tool.Line or Tool.Arrow => "Tieni premuto Maiusc per una linea dritta.",
            Tool.Box => "Tieni premuto Maiusc per un quadrato.", Tool.Ellipse => "Tieni premuto Maiusc per un cerchio.",
            Tool.Text => "Clicca sulla foto e scrivi. Invio conferma.", Tool.Number => "Ogni clic mette il numero successivo.",
            Tool.Blur or Tool.Pixelate => "Trascina sulla zona da coprire.", Tool.Eraser => "Clicca o trascina sui segni da togliere.",
            _ => "Clicca sulla foto per prendere il colore.",
        });
    }

    private void ShowTab(Tab tab)
    {
        if (_canvas.Comparing) Compare(false);
        _canvas.Choose(tab switch { Tab.Adjust => Tool.Adjust, Tab.Filters => Tool.Filter, Tab.Crop => Tool.Crop, _ => _lastDrawTool });
    }

    private Tab CurrentTab => _canvas.CurrentTool switch { Tool.Adjust => Tab.Adjust, Tool.Filter => Tab.Filters, Tool.Crop => Tab.Crop, _ => Tab.Draw };

    private void Refresh()
    {
        PlaceInspector();
        var tool = _canvas.CurrentTool;
        var tab = CurrentTab;
        foreach (var (key, b) in _tabs)
        {
            b.Foreground = key == tab ? PhotoUi.Ink : PhotoUi.Muted;
            b.FontWeight = key == tab ? FontWeight.Bold : FontWeight.Medium;
        }
        _adjustPage.IsVisible = tab == Tab.Adjust;
        _filterPage.IsVisible = tab == Tab.Filters;
        _cropPage.IsVisible = tab == Tab.Crop;
        _drawPage.IsVisible = tab == Tab.Draw;
        _inspector.IsEnabled = !_canvas.Comparing && !_canvas.IsLoading;
        _undo.IsEnabled = !_canvas.Comparing && _canvas.CanUndo;
        _redo.IsEnabled = !_canvas.Comparing && _canvas.CanRedo;
        _compare.IsEnabled = _canvas.HasChanges;
        _save.IsEnabled = _canvas.HasChanges && !_canvas.Comparing;
        _dimensions.Text = _canvas.Dimensions;
        _error.Text = _canvas.Note;
        if (tab == Tab.Adjust)
        {
            for (int i = 0; i < _sliders.Count; i++)
            {
                var (slider, text) = _sliders[i];
                slider.Value = _canvas.GetAdjust(i) * 100;
                text.Text = slider.Value == 0 ? "0" : slider.Value.ToString("+0;-0;0");
                text.Foreground = slider.Value == 0 ? PhotoUi.Muted : PhotoUi.Ink;
            }
        }
        if (tab == Tab.Filters)
        {
            LoadFilterPreviews();
            _strength.IsEnabled = _canvas.CurrentFilter > 0;
            _strength.Value = _canvas.Intensity * 100;
            _strengthValue.Text = _strength.IsEnabled ? $"{_strength.Value:0}%" : "—";
            for (int i = 0; i < _filterFrames.Count; i++)
            {
                bool on = i == _canvas.CurrentFilter;
                _filterFrames[i].BorderBrush = on ? PhotoUi.Ink : Brushes.Transparent;
                _filterNames[i].Foreground = on ? PhotoUi.Ink : PhotoUi.Soft;
            }
        }
        foreach (var (t, b) in _toolButtons) b.Classes.Set("on", t == tool);
        bool preset = false;
        foreach (var (ink, _, ring) in _swatches) { ring.IsVisible = ink == _canvas.CurrentColor; preset |= ring.IsVisible; }
        if (_customRing != null && _customFill != null)
        {
            _customRing.IsVisible = !preset;
            _customFill.Fill = preset ? _rainbow : new SolidColorBrush(_canvas.CurrentColor);
        }
        if (tab == Tab.Draw) RefreshDraw();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        double width = Math.Clamp(e.NewSize.Width * .27, 344, 420);
        _inspector.Width = width;
        _canvas.Margin = new Thickness(12, 57, width + 30, 62);
        _history.Margin = new Thickness(0, 0, 0, 14);
        PlaceInspector();
    }

    /// <summary>I comandi al centro esatto dello spazio fra il bordo destro della foto e quello della finestra.</summary>
    private void PlaceInspector()
    {
        if (Bounds.Width < 10 || !double.IsFinite(_inspector.Width)) return; // non ancora disposta
        double right = _canvas.Margin.Left + _canvas.FittedRight(Math.Max(1, Bounds.Width - _canvas.Margin.Left - _canvas.Margin.Right), Math.Max(1, Bounds.Height - _canvas.Margin.Top - _canvas.Margin.Bottom));
        double gap = Bounds.Width - right;
        _inspector.Margin = new Thickness(0, 66, Math.Max(18, (gap - _inspector.Width) / 2), 66);
    }

    public bool Open(string path)
    {
        if (!_canvas.Open(path)) return false;
        ReleasePreviews();
        IsVisible = true;
        ToolTip.SetTip(_dimensions,_canvas.FileName);
        _lastDrawTool = Tool.Pen;
        _filterScroll.Offset = default;
        Compare(false);
        ShowTab(Tab.Adjust);
        _canvas.Focus();
        return true;
    }

    public void HandleKey(KeyEventArgs e)
    {
        if (_prompt.IsVisible)
        {
            if (e.Key == Key.Escape) RefuseClose();
            else if (e.Key is Key.Enter or Key.Return) { HidePrompt(); _canvas.Save(); }
            else return;
            e.Handled = true;
            return;
        }
        if (_canvas.Comparing)
        {
            if (e.Key == Key.Escape) { Compare(false); e.Handled = true; }
            return;
        }
        _canvas.HandleKey(e);
    }

    // ------------------------------------------------------------------ chiusura: salvare o scartare?
    private void RequestClose()
    {
        if (!_canvas.HasChanges) { _canvas.Cancel(); return; }
        _prompt.IsVisible = true;
        _prompt.Focus();
    }

    private void HidePrompt() { _prompt.IsVisible = false; _canvas.Focus(); }

    private Grid BuildPrompt()
    {
        var title = PhotoUi.Label("Salvare le modifiche?", 22, FontWeight.SemiBold, PhotoUi.Ink);
        var detail = PhotoUi.Label("Viene salvata una copia accanto all’originale, che resta com’è.", 13.5, FontWeight.Normal, PhotoUi.Soft);
        title.HorizontalAlignment = detail.HorizontalAlignment = HorizontalAlignment.Center;
        var discard = PhotoUi.TextButton("Scarta modifiche", () => { HidePrompt(); _canvas.Cancel(); });
        discard.Classes.Add("secondary");
        var save = PhotoUi.TextButton("Salva una copia", () => { HidePrompt(); _canvas.Save(); }, primary: true);
        foreach (var b in new[] { discard, save }) { b.Height = 38; b.MinWidth = 160; b.CornerRadius = new CornerRadius(19); b.HorizontalContentAlignment = HorizontalAlignment.Center; b.VerticalContentAlignment = VerticalAlignment.Center; }
        var keep = PhotoUi.TextButton("Continua a modificare", RefuseClose);
        keep.FontWeight = FontWeight.Normal; keep.HorizontalAlignment = HorizontalAlignment.Center;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0), Children = { discard, save } };
        var column = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Children = { title, detail, buttons, keep } };
        var grid = new Grid
        {
            IsVisible = false, Focusable = true,
            Background = Brushes.Transparent,
        };
        var card = new Border
            {
                Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                CornerRadius = new CornerRadius(18), Padding = new Thickness(34, 30, 34, 22), Child = column
            };
        grid.Children.Add(new MenuShadeBack()); grid.Children.Add(card);
        grid.PointerPressed += (_, e) => { if (ReferenceEquals(e.Source, grid)) { e.Handled = true; RefuseClose(); } };
        return grid;
    }

    internal void QaTool(string tool)
    {
        if (tool == "flip") { _canvas.Flip(); return; }
        if (tool == "auto") { _canvas.AutoEnhance(); return; }
        if (tool == "compare") { Compare(!_canvas.Comparing); return; }
        if (tool == "save") { _canvas.Save(); return; }
        if (tool.StartsWith("look:")) { _canvas.SetFilter(int.Parse(tool[5..])); return; }
        if (tool.StartsWith("intensity:")) { _canvas.SetIntensity(int.Parse(tool[10..]) / 100d); return; }
        if (tool == "square") { _canvas.SetCropRatio(1); return; }
        if (tool == "close") { RequestClose(); return; }
        if (tool.StartsWith("crop:")) { var v = tool[5..].Split(',').Select(x => double.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray(); _canvas.QaCrop(v[0], v[1], v[2], v[3]); return; }
        if (tool.StartsWith("mark:")) { _canvas.QaMark(tool[5..]); return; }
        if (tool.StartsWith("amount:")) { _canvas.SetAmount(int.Parse(tool[7..])); return; }
        if (tool == "fill") { _canvas.SetFilled(!_canvas.Filled); return; }
        if (tool == "dash") { _canvas.SetDashed(!_canvas.Dashed); return; }
        if (tool.StartsWith("adj:")) { _sliders[int.Parse(tool[4..])].Slider.Focus(); return; }
        if (tool == "scroll")
        {
            int n = 0;
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Input, (s, _) =>
            {
                _filterScroll.Offset = new Vector(0, _filterScroll.Offset.Y + 12);
                if (++n >= 120) ((DispatcherTimer)s!).Stop();
            });
            timer.Start();
            return;
        }
        if (Enum.TryParse<Tool>(tool, true, out var t)) _canvas.Choose(t);
    }
}

/// <summary>Esempio del tratto con colore, spessore vero a schermo, opacita' e tratteggio scelti.</summary>
internal sealed class InkSample : Control
{
    private PhotoEditCanvas.Tool _kind; private Color _color; private double _size, _opacity = 1; private bool _filled, _dashed;
    public InkSample() { Height = 56; IsHitTestVisible = false; ClipToBounds = true; }

    public void Show(PhotoEditCanvas.Tool kind, Color color, double size, double opacity, bool filled, bool dashed)
    {
        (_kind, _color, _size, _opacity, _filled, _dashed) = (kind, color, size, opacity, filled, dashed);
        InvalidateVisual();
    }

    public override void Render(DrawingContext ctx)
    {
        var box = new Rect(Bounds.Size);
        if (_kind is PhotoEditCanvas.Tool.Select or PhotoEditCanvas.Tool.Eraser or PhotoEditCanvas.Tool.Picker) return;
        using var clip = ctx.PushClip(new RoundedRect(box, 10));
        double cy = box.Height / 2, w = box.Width;
        if (PhotoEditCanvas.IsZone(_kind))
        {
            // Quadretti della grandezza scelta; per la sfocatura una sfumatura piu' o meno larga.
            double s = Math.Clamp(_size, 3, 40);
            if (_kind == PhotoEditCanvas.Tool.Pixelate)
                for (int i = 0; i * s < w - 48; i++)
                    for (int k = 0; k * s < 32; k++)
                        ctx.FillRectangle(new SolidColorBrush(UiTheme.WithAlpha(UiTheme.Text, 30 + (i * 37 + k * 61) % 110)), new Rect(24 + i * s, 12 + k * s, Math.Min(s, w - 48 - i * s), Math.Min(s, 32 - k * s)));
            else
            {
                double soft = Math.Clamp(s / 40, .04, .48);
                ctx.FillRectangle(new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                    GradientStops = { new(UiTheme.WithAlpha(UiTheme.Text, 20), .5 - soft), new(UiTheme.WithAlpha(UiTheme.Text, 170), .5 + soft) },
                }, new Rect(24, 12, w - 48, 32));
            }
            return;
        }
        var ink = new SolidColorBrush(_color);
        using var fade = ctx.PushOpacity(_opacity);
        if (_kind is PhotoEditCanvas.Tool.Text or PhotoEditCanvas.Tool.Number)
        {
            bool number = _kind == PhotoEditCanvas.Tool.Number;
            var on = new SolidColorBrush(_color.R * .299 + _color.G * .587 + _color.B * .114 > 140 ? Color.FromRgb(18, 20, 24) : Colors.White);
            double size = Math.Clamp(number ? _size * 1.2 : _size, 8, 40);
            var text = new FormattedText(number ? "1" : "Aa", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(PhotoUi.Font, FontStyle.Normal, FontWeight.SemiBold), size, _filled ? on : ink);
            if (number && _filled) ctx.DrawEllipse(ink, null, new Point(w / 2, cy), size * .8, size * .8);
            else if (number) ctx.DrawEllipse(null, new Pen(ink, size * .13), new Point(w / 2, cy), size * .76, size * .76);
            else if (_filled) ctx.DrawRectangle(ink, null, new Rect(w / 2 - text.Width / 2 - size * .35, cy - size * .7, text.Width + size * .7, size * 1.4), size * .28, size * .28);
            ctx.DrawText(text, new Point((w - text.Width) / 2, cy - text.Height / 2));
            return;
        }
        double t = Math.Max(1, _size);
        bool marker = _kind == PhotoEditCanvas.Tool.Marker;
        var pen = new Pen(ink, t, _dashed ? new DashStyle(marker ? new[] { 1.6, .9 } : new[] { 2.2, 2.6 }, 0) : null, marker ? PenLineCap.Flat : PenLineCap.Round, PenLineJoin.Round);
        if (_filled && PhotoEditCanvas.IsShape(_kind))
        {
            var r = new Rect(w / 2 - 40, cy - 16, 80, 32);
            if (_kind == PhotoEditCanvas.Tool.Box) ctx.FillRectangle(ink, r); else ctx.DrawEllipse(ink, null, r.Center, 40, 16);
            return;
        }
        var wave = new StreamGeometry();
        using (var c = wave.Open())
        {
            c.BeginFigure(new Point(28, cy + (marker ? 0 : 6)), false);
            if (_kind is PhotoEditCanvas.Tool.Pen) c.CubicBezierTo(new Point(w * .36, cy - 26), new Point(w * .62, cy + 28), new Point(w - 28, cy - 6));
            else { c.EndFigure(false); c.BeginFigure(new Point(28, cy), false); c.LineTo(new Point(w - 28, cy)); }
            c.EndFigure(false);
        }
        ctx.DrawGeometry(null, pen, wave);
    }
}
