using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace CinecoreMac;

/// <summary>
/// Preset dei renderer, scelti all'apertura di ogni film prima di avviare il motore, e dal menu del tasto destro
/// (Video › Preset):
/// - Automatico: sceglie il player (RenderAuto: renderer, Mac, risparmio energetico, film). Predefinito.
/// - Personalizzato: le automazioni dell'utente (Impostazioni › Componenti › Preset); se nessuna vale, Impostazioni.
/// - Disattiva preset: valgono sempre e solo le Impostazioni (resta anche ai prossimi avvii).
/// - Un preset preciso: solo finche' l'app resta aperta.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>"auto", "custom", "" = Impostazioni normali, altrimenti l'id del preset scelto dal menu.</summary>
    private string _presetMode = MacSettings.Get("presetMode", "auto") switch { "custom" => "custom", "off" => "", _ => "auto" };
    private string? _announcedPresetId;
    /// <summary>Cosa ha scelto Automatico per il film in corso (per il menu).</summary>
    private string? _autoPresetName;
    private RenderAuto.Choice? _autoChoice;
    private Func<RenderAuto.Choice?>? _autoCompute;
    private bool _autoLowPower;

#if !CINECORE_WINDOWS
    [DllImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
    private static extern int CGDisplayIsBuiltin(uint display);
#endif

    /// <summary>Preset per il film che sta per partire con questo motore (null = Impostazioni normali).</summary>
    private async Task<RenderPresets.Preset?> ChoosePresetAsync(string file, string renderer)
    {
        _autoPresetName = null; _autoChoice = null; _autoCompute = null;
        if (_presetMode == "") return null;
        if (_presetMode != "auto" && _presetMode != "custom")
            return ManualPreset(renderer);
        if (_presetMode == "custom" && !RenderPresets.HasRules(renderer)) return null;
        ProbeData? probe = _probedFile == file ? _probe : null;
        // Le condizioni sul film (risoluzione, HDR, fotogrammi) aspettano la lettura del file, al massimo 2 secondi.
        bool needsSource = _presetMode == "auto" || RenderPresets.NeedsSource(renderer);
        if (probe == null && needsSource && _probedFile == file && _probeTask is { } task)
        {
            if (await Task.WhenAny(task, Task.Delay(2000)) == task) probe = task.Result;
        }
        bool? hdr = probe is { HasVideo: true } ? probe.Transfer is "smpte2084" or "arib-std-b67" || probe.DolbyVisionProfile > 0 : null;
        bool? internalScreen = null;
        try
        {
#if CINECORE_WINDOWS
            // Windows: tecnologia d'uscita dello schermo (interno / eDP) da DisplayConfig.
            internalScreen = WinDisplayKind.IsInternalAt(Position.X + (int)(ClientSize.Width * RenderScaling / 2), Position.Y + (int)(ClientSize.Height * RenderScaling / 2));
#else
            uint display = MacDisplayRate.DisplayAt(Position.X + ClientSize.Width / 2, Position.Y + ClientSize.Height / 2);
            if (display != 0) internalScreen = CGDisplayIsBuiltin(display) != 0;
#endif
        }
        catch (Exception) { }
        var context = new RenderPresets.Context(probe?.Width ?? 0, probe?.Height ?? 0, hdr, probe?.Fps ?? 0,
            MacPower.LowPowerMode, MacPower.OnBattery, internalScreen);
        if (_presetMode == "custom") return RenderPresets.Match(renderer, context);
        // Automatico: sempre per lo schermo intero, in pixel veri. Il livello si sceglie una volta all'apertura: calcolato
        // sulla finestra non reggeva piu' passando a schermo intero.
        double width = ClientSize.Width * RenderScaling, height = ClientSize.Height * RenderScaling;
        if (Screens.ScreenFromWindow(this) is { } screen) { width = Math.Max(width, screen.Bounds.Width); height = Math.Max(height, screen.Bounds.Height); }
        RenderAuto.Choice? Compute() => RenderAuto.Choose(renderer, context, probe, width, height);
        if (renderer == "madvr") await GpuCalibration.MeasureAsync(); // solo le prime volte
        var choice = Compute();
        if (choice == null) return null;
        _autoChoice = choice; _autoCompute = Compute; _autoLowPower = RenderAuto.ReducedPower;
        if (renderer == "madvr") GpuCalibration.Begin(file, _autoLowPower, choice.Downscale, RenderAuto.Load(choice, _autoLowPower, MacPower.ThermalState));
        Console.Error.WriteLine("[preset] automatico: " + choice.Preset.Name + " (" + renderer + ") - " + choice.Reason);
        _autoPresetName = choice.Preset.Name;
        return choice.Preset;
    }

    /// <summary>
    /// Automatico su madVR: il livello scelto perde fotogrammi. Passa al primo piu' leggero e riparte dallo stesso punto.
    /// False se non c'e' niente di piu' leggero (allora si propone un altro motore).
    /// </summary>
    private bool LowerAutoPreset()
    {
        if (_presetMode != "auto" || _renderer != "madvr" || _file is not { } file || _autoChoice is not { Budget: > 0 } current || _autoCompute is not { } compute) return false;
        double limit = RenderAuto.Load(current, _autoLowPower, MacPower.ThermalState) * 0.97;
        double before = GpuCalibration.SessionLimit(_autoLowPower);
        for (int i = 0; i < 16; i++, limit *= 0.88)
        {
            GpuCalibration.Overloaded(_autoLowPower, limit);
            if (compute() is not { } next || SameValues(next.Preset, current.Preset)) continue;
            // Col Mac gia' caldo, l'analisi HDR aperta o l'alimentazione cambiata vale solo per adesso: non si salva.
            if (MacPower.ThermalState == 0 && !_hdr.IsOpen && RenderAuto.ReducedPower == _autoLowPower) GpuCalibration.MarkFailed();
            Console.Error.WriteLine($"[preset] automatico: {current.Preset.Name} perde fotogrammi, passo a {next.Preset.Name}");
            _announcedPresetId = null;
            SetRenderer(_renderer, restart: true);
            return true;
        }
        // Gia' al livello piu' leggero: i tentativi non devono restare, altrimenti a ogni secondo il limite scendeva ancora
        // e tutti i film dopo partivano al minimo.
        GpuCalibration.RestoreLimit(_autoLowPower, before);
        return false;
    }

    private static bool SameValues(RenderPresets.Preset a, RenderPresets.Preset b) =>
        a.Values.Count == b.Values.Count && a.Values.All(v => b.Values.TryGetValue(v.Key, out var other) && other == v.Value);

    /// <summary>Applica il preset per il motore e lo annuncia quando cambia.</summary>
    private void ApplyPreset(RenderPresets.Preset? preset)
    {
        ComponentSettings.ActivePreset = preset;
        if (preset?.Id != _announcedPresetId)
        {
            _announcedPresetId = preset?.Id;
            if (preset != null) _osd.Show((_presetMode == "auto" ? "Automatico: " : "Preset: ") + preset.Name, 2200);
        }
        Console.Error.WriteLine("[preset] " + (preset == null ? "nessuno" : preset.Name + " (" + preset.Renderer + ")"));
    }

    /// <summary>
    /// Preset scelto a mano: cambiando motore vale lo stesso livello dell'altro motore (madvr-ultra -> mpcvr-ultra).
    /// Un preset dell'utente esiste solo per il suo motore: sugli altri valgono le Impostazioni.
    /// </summary>
    private RenderPresets.Preset? ManualPreset(string renderer)
    {
        if (RenderPresets.Find(_presetMode) is not { } manual) return null;
        if (manual.Renderer == renderer) return manual;
        return manual.Id.StartsWith(manual.Renderer + "-", StringComparison.Ordinal)
            ? RenderPresets.Find(renderer + manual.Id[manual.Renderer.Length..]) : null;
    }

    private MenuEntry BuildPresetMenu(bool hasEngine)
    {
        string engine = _renderer;
        var presets = RenderPresets.All.Where(p => p.Renderer == engine).ToList();
        var root = new MenuEntry("Preset", "sliders-horizontal") { Children = new() };
        // Accanto ad Automatico, in grigio, il livello scelto per il film in corso.
        root.Children.Add(new MenuEntry("Automatico", "level-auto", () => ChoosePreset("auto"))
            { Checked = _presetMode == "auto", Value = _presetMode == "auto" && hasEngine ? _autoPresetName : null });
        root.Children.Add(new MenuEntry("Personalizzato", "square-pen", () => ChoosePreset("custom"))
            { Checked = _presetMode == "custom", Value = _presetMode == "custom" && hasEngine ? ComponentSettings.ActivePreset?.Name ?? "Impostazioni" : null });
        root.Children.Add(new MenuEntry("Disattiva preset", "power", () => ChoosePreset("")) { Checked = _presetMode == "" });
        if (presets.Count > 0) root.Children.Add(MenuEntry.Sep());
        string? manualId = _presetMode is "auto" or "custom" or "" ? null : ManualPreset(engine)?.Id;
        foreach (var preset in presets)
        {
            string id = preset.Id;
            root.Children.Add(new MenuEntry(preset.Name, PresetIcon(preset), () => ChoosePreset(id)) { Checked = manualId == id });
        }
        root.Children.Add(MenuEntry.Sep());
        root.Children.Add(new MenuEntry("Gestisci preset…", "settings", () => OpenSettings("Preset")));
        return root;
    }

    /// <summary>
    /// Icona della voce: tacche che crescono con il livello (Basso 1 … Ultra 4), disco per "DVD e bassa qualità",
    /// cursori per i preset creati dall'utente.
    /// </summary>
    private static string PresetIcon(RenderPresets.Preset preset)
    {
        string id = preset.Id;
        if (id.EndsWith("-low", StringComparison.Ordinal)) return "level-low";
        if (id.EndsWith("-medium", StringComparison.Ordinal)) return "level-medium";
        if (id.EndsWith("-high", StringComparison.Ordinal)) return "level-high";
        if (id.EndsWith("-ultra", StringComparison.Ordinal)) return "level-ultra";
        if (id.EndsWith("-dvd", StringComparison.Ordinal)) return "disc";
        return "sliders-horizontal";
    }

    private void ChoosePreset(string mode)
    {
        _presetMode = mode;
        // Automatico, Personalizzato e Disattiva restano anche ai prossimi avvii dell'app; un preset preciso solo per questa volta.
        if (mode is "auto" or "custom" or "") MacSettings.Set("presetMode", mode == "" ? "off" : mode);
        string text = mode switch
        {
            "auto" => "Preset automatico", "custom" => "Preset personalizzati", "" => "Preset disattivati: valgono le Impostazioni",
            _ => "Preset: " + (RenderPresets.Find(mode)?.Name ?? ""),
        };
        _announcedPresetId = "-";
        _osd.Show(text, 2000);
        // Il motore riparte dallo stesso punto con le voci del preset (come al cambio di renderer).
        if (_file != null && _video.IsRunning) { _announcedPresetId = null; SetRenderer(_renderer, restart: true); }
    }
}
