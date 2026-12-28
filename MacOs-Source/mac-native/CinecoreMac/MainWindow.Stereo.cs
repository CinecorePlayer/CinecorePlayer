using System;
using System.Threading.Tasks;
using Avalonia.Threading;

namespace CinecoreMac;

/// <summary>
/// Video › 3D (PlayerForm.VideoFeatures.cs di Windows): Auto riconosce SBS e Top/Bottom (nome, metadati, formato),
/// Nativo lascia l'immagine doppia (per TV e proiettori 3D) e resta scelto fra un film e l'altro, come Auto; SBS → 2D e
/// Top/Bottom → 2D mostrano un occhio solo e valgono per il film in corso. "Schermo intero esteso" in MainWindow.ExtendedFullscreen.cs.
/// </summary>
public sealed partial class MainWindow
{
    private StereoMode _stereo;
    /// <summary>→ 2D scelto a mano: solo per questo film (prima spegneva Auto per sempre e il 3D dopo si apriva doppio).</summary>
    private bool _stereoManual;
    /// <summary>Disposizione degli occhi riconosciuta nel film, anche quando si guarda in Nativo.</summary>
    private StereoMode _stereoLayout;
    /// <summary>
    /// Film 3D mostrato con tutti e due gli occhi: il fotogramma intero prende le proporzioni di un occhio, perche' la TV 3D
    /// lo divide a meta' e riallarga le due immagini (un Full-SBS 32:9 con le bande sopra e sotto si vedeva schiacciato).
    /// </summary>
    private StereoMode Native3D => _stereo == StereoMode.None ? _stereoLayout : StereoMode.None;
    /// <summary>L'adattamento qui sopra: acceso di serie, si spegne dal menu 3D (era StretchFillFullscreen, rimasto senza effetto).</summary>
    private static bool StereoFit { get => MacSettings.Get("stereoFit", true); set => MacSettings.Set("stereoFit", value); }
    private bool StereoAutoActive => StereoAuto && !_stereoManual;
    private static bool StereoAuto { get => MacSettings.Get("stereoAuto", true); set => MacSettings.Set("stereoAuto", value); }

    private MenuEntry StereoMenu() => new("3D", "3d")
    {
        Children = new()
        {
            new MenuEntry("Auto (metadati + rilevamento)", null, () => { StereoAuto = true; _stereoManual = false; DetectStereo(announce: true); }) { Checked = StereoAutoActive },
            new MenuEntry("Nativo (immagine doppia)", null, () => SetStereo(StereoMode.None, manual: true, "3D: nativo")) { Checked = !StereoAutoActive && _stereo == StereoMode.None },
            new MenuEntry("Side-by-side → 2D", null, () => SetStereo(StereoMode.Sbs, manual: true, "3D: Side-by-side → 2D")) { Checked = !StereoAutoActive && _stereo == StereoMode.Sbs },
            new MenuEntry("Top/Bottom → 2D", null, () => SetStereo(StereoMode.Tab, manual: true, "3D: Top/Bottom → 2D")) { Checked = !StereoAutoActive && _stereo == StereoMode.Tab },
            MenuEntry.Sep(),
            new MenuEntry("Nativo: adatta Full-SBS e Full-TAB", null, () =>
            {
                StereoFit = !StereoFit; SendStereoOutput();
                _osd.Show(StereoFit ? "3D nativo: formato adattato" : "3D nativo: formato originale", 2000);
            }) { Checked = StereoFit },
            new MenuEntry("Schermo intero esteso (un occhio per schermo)", null, ToggleExtendedFullscreen) { Checked = _extendedFs, Enabled = CanExtendFullscreen || _extendedFs, Value = "Maiusc+F" },
        },
    };

    private void SetStereo(StereoMode mode, bool manual, string? announce)
    {
        if (manual) { _stereoManual = mode != StereoMode.None; if (mode == StereoMode.None) StereoAuto = false; }
        _stereo = mode;
        // Vale con tutti i renderer: madVR compreso (il VideoHost ingrandisce il fotogramma e mostra un occhio).
        SendStereoOutput();
        _sizingFile = null; // il formato dell'immagine e' cambiato
        ApplyImageSizing(animate: true);
        if (announce != null) _osd.Show(announce, 2000);
    }

    /// <summary>All'apertura (con Auto acceso) o dal menu: rilevamento fuori dal thread dell'interfaccia.</summary>
    private void DetectStereo(bool announce)
    {
        if (_file is not { } file || !_video.IsRunning) return;
        int w = _probe?.Width ?? 0, h = _probe?.Height ?? 0;
        _ = Task.Run(() =>
        {
            var (mode, reason) = MacStereo.Detect(file, w, h);
            Dispatcher.UIThread.Post(() =>
            {
                if (_file != file || _stereoManual) return;
                _stereoLayout = mode;
                if (!StereoAuto)
                {
                    if (mode == StereoMode.None) return;
                    Console.Error.WriteLine($"[3D] nativo, occhi {mode} ({reason})");
                    SendStereoOutput(); _sizingFile = null; ApplyImageSizing();
                    return;
                }
                Console.Error.WriteLine($"[3D] auto: {mode} ({reason})");
                // Stesso modo di prima (es. dopo il cambio di renderer): basta ridarlo al motore nuovo.
                if (mode == _stereo && !announce) { if (mode != StereoMode.None || _extendedFs) SendStereoOutput(); return; }
                if (true)
                    SetStereo(mode, manual: false, announce || mode != StereoMode.None
                        ? "3D Auto: " + (mode switch { StereoMode.Sbs => "Side-by-side → 2D", StereoMode.Tab => "Top/Bottom → 2D", _ => "nessun 3D" }) + " (" + reason + ")" : null);
            });
        });
    }
}
