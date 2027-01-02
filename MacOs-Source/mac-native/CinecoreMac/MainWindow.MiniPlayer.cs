using System;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace CinecoreMac;

/// <summary>
/// Mini player della musica (TogglePipMode di Windows con un brano audio): la finestra diventa piccola, resta sopra
/// le altre app e mostra il brano con la barra compatta. Lo stesso comando la riporta com'era.
/// 28/12/2026: uguale a quello di Windows (Beta 4.1), con il vetro vero di macOS: 420 punti invece di 340, si sposta da
/// qualsiasi punto vuoto, si ridimensiona dai bordi, misura e posizione scelte restano ("miniBounds2"); da schermo
/// intero o ingrandita prima torna in finestra, e all'uscita riprende lo stato di prima.
/// </summary>
public sealed partial class MainWindow
{
    private (PixelPoint Position, double Width, double Height, WindowState State)? _beforeMini;
    private bool _miniPending;

    internal const double WindowMinWidth = 1024, WindowMinHeight = 660;
    private const double MiniDefaultWidth = 514, MiniMinWidth = 422;

    /// <summary>Disposizione orizzontale della Beta 4.3 di Windows: copertina a sinistra, quattro righe a destra.</summary>
    private static double MiniHeightFor(double w) => LibraryView.MiniOnArtHeightFor(w);

    private void ToggleMiniPlayer()
    {
        // Il mini player si stringe e si riapre con la finestra vera, come il PiP: la barra di vetro la segue.
        if (PipMoving) return;
        if (_beforeMini is { } before)
        {
            SaveMiniBounds();
            Topmost = false;
            var size = new Size(Math.Max(WindowMinWidth, before.Width), Math.Max(WindowMinHeight, before.Height));
            _beforeMini = null;
            // Prima il contenuto e poi il movimento: reimpaginare la libreria a meta' corsa si mangiava l'animazione.
            _library.SetMiniPlayer(false);
            MovePipWindow(before.Position, size, () =>
            {
                // Prima la misura della finestra, poi i suoi minimi: i minimi alzati sulla finestra ancora piccola la
                // portavano a 1024x660 per un attimo, e quella finiva salvata come misura della finestra.
                MinWidth = WindowMinWidth; MinHeight = WindowMinHeight;
                ApplyWindowButtonsAlpha();
                if (before.State is WindowState.FullScreen or WindowState.Maximized)
                    DispatcherTimer.RunOnce(() => { if (_beforeMini == null && !_closing && !IsFullscreen) WindowState = before.State; }, TimeSpan.FromMilliseconds(120));
            }, film: false);
            return;
        }
        if (_miniPending) return;
        var state = WindowState;
        if (IsFullscreen) state = WindowState.FullScreen;
        if (state is WindowState.FullScreen or WindowState.Maximized)
        {
            // Una finestra piccola dentro lo Space a tutto schermo non avrebbe senso: si esce e, finita l'animazione di
            // macOS, si entra (prima il primo comando usciva soltanto dallo schermo intero).
            _miniPending = true;
            WindowState = WindowState.Normal;
            EnterMiniWhenWindowed(state, 0);
            return;
        }
        EnterMiniPlayer(state);
    }

    private void EnterMiniWhenWindowed(WindowState state, int tries) => DispatcherTimer.RunOnce(() =>
    {
        bool windowed = WindowState == WindowState.Normal && !MacWindowChrome.IsNativeFullscreen(this);
        if (!windowed && tries < 30 && !_closing) { EnterMiniWhenWindowed(state, tries + 1); return; }
        // La finestra riprende la sua misura un attimo dopo la fine dell'animazione.
        DispatcherTimer.RunOnce(() =>
        {
            _miniPending = false;
            // Nel frattempo e' partito un film o la musica e' finita: niente mini player.
            if (windowed && !_closing && _library.IsVisible && _library.HasMusicBar) EnterMiniPlayer(state);
        }, TimeSpan.FromMilliseconds(250));
    }, TimeSpan.FromMilliseconds(100));

    private void EnterMiniPlayer(WindowState state)
    {
        if (_beforeMini != null) return;
        _beforeMini = (Position, Width, Height, state);
        double w = MiniDefaultWidth, h = MiniHeightFor(w);
        // Nell'angolo in basso a destra della finestra di prima: resta sullo stesso schermo (Position e' in punti).
        var old = Position;
        var pos = new PixelPoint(old.X + (int)Math.Max(0, _beforeMini.Value.Width - w), old.Y + (int)Math.Max(0, _beforeMini.Value.Height - h));
        if (SavedMiniBounds() is { } saved) { pos = saved.Position; w = saved.Width; h = saved.Height; }
        // La misura minima della finestra normale non vale per il mini player.
        MinWidth = MiniMinWidth; MinHeight = 176;
        Topmost = true;
        _pipResizing = false;
        _pipSize = new Size(w, h);
        GuardPipSize();
        MovePipWindow(pos, _pipSize, () =>
        {
            if (_beforeMini == null) return;
            _library.SetMiniPlayer(true);
            ApplyWindowButtonsAlpha();
        }, film: false);
        DispatcherTimer.RunOnce(() => { if (_beforeMini != null) { _library.SetMiniPlayer(true); ApplyWindowButtonsAlpha(); } }, TimeSpan.FromMilliseconds(80));
    }

    /// <summary>La misura e la posizione scelte l'ultima volta, se cadono ancora in uno schermo.</summary>
    private (PixelPoint Position, double Width, double Height)? SavedMiniBounds()
    {
        if (Environment.GetEnvironmentVariable("CINECORE_QA_SCRIPT") != null) return null;
        var parts = MacSettings.Get("miniBounds2", "").Split(';');
        if (parts.Length != 4) return null;
        if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) ||
            !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int y) ||
            !double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double w) ||
            !double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double h)) return null;
        w = Math.Max(MiniMinWidth, w); h = Math.Max(176, h);
        try
        {
            // Deve starci quasi tutto: una striscia in un angolo dello schermo non si ripesca.
            var center = new PixelPoint(x + (int)(w / 2), y + (int)(h / 2));
            if (!Screens.All.Any(s => s.WorkingArea.Contains(center) && s.WorkingArea.Contains(new PixelPoint(center.X, y + 10)))) return null;
        }
        catch { return null; }
        return (new PixelPoint(x, y), w, h);
    }

    private void SaveMiniBounds()
    {
        if (_beforeMini == null || IsFullscreen || Environment.GetEnvironmentVariable("CINECORE_QA_SCRIPT") != null) return;
        if (Width < 100 || Height < 100) return;
        MacSettings.Set("miniBounds2", string.Create(CultureInfo.InvariantCulture, $"{Position.X};{Position.Y};{Math.Round(Width)};{Math.Round(Height)}"));
    }
}
