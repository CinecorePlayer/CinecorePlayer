using System;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;

namespace CinecoreMac;

// Alla prima canzone con un testo senza tempi, se manca cio' che serve a sincronizzarlo: avviso sul velo, come le altre
// domande dell'app (titolo, testo e scelte, la prima in evidenza). L'installazione e' quella di Impostazioni.
internal sealed partial class LibraryView
{
    private bool _lyricsPrompt, _lyricsOffered, _lyricsSetupHooked;
    private int _lyricsPromptSelected;

    private void HookLyricsSetup()
    {
        if (_lyricsSetupHooked) return;
        _lyricsSetupHooked = true;
        MacLyricsSetup.Changed += () => Dispatcher.UIThread.Post(() => { if (_lyricsPrompt) InvalidateVisual(); });
        MacLyricsSetup.Completed += () => Dispatcher.UIThread.Post(() =>
        {
            // Il riconoscitore cerca Python quando nasce: ne serve uno nuovo, e il brano in corso si rilegge.
            lock (LyricsServiceLock) { _lyricsService?.Dispose(); _lyricsService = null; }
            _ = LyricsService; // subito: RequestLyricSync qui sotto non fa nulla finche' il servizio non c'e'
            _lyricsPrompt = false;
            if (MusicBarVisible)
            {
                _lyricsFor = "";
                LoadMusicLyricsIfNeeded();
                if (_musicView == 4) RequestLyricSync();
            }
            InvalidateVisual();
        });
    }

    private void OfferLyricsSetup()
    {
        if (_lyricsOffered || _miniPlayer || !MusicBarVisible || MacSettings.Get("lyricsSetupPrompt", "") == "never") return;
        if (MacLyricsSetup.Installed || MacLyricsSetup.Busy) return;
        HookLyricsSetup();
        _lyricsOffered = true; _lyricsPrompt = true; _lyricsPromptSelected = 0;
        InvalidateVisual();
    }

    private (string Key, string Text)[] LyricsChoices() =>
        MacLyricsSetup.Busy ? new[] { ("background", "Continua in sottofondo"), ("cancel", "Annulla") }
        : MacLyricsSetup.Error.Length > 0 ? new[] { ("install", "Riprova"), ("later", "Chiudi") }
        : new[] { ("install", "Installa"), ("later", "Non ora"), ("never", "Non mostrare più") };

    private void DrawLyricsPrompt(DrawingContext ctx, Rect page)
    {
        if (!_lyricsPrompt || _miniPlayer) return;
        MenuShade.Draw(ctx, page);
        // Con l'avviso aperto il resto della pagina non risponde.
        _hitFloor = _hits.Count;
        double u = Math.Max(.9, _s), width = Math.Min(620 * u, page.Width - 48), x = Math.Round((page.Width - width) / 2), y = Math.Round(page.Height / 2 - 96 * u);
        var title = UiText.Get(L10n.T("Testi a tempo di musica"), WizardSheet.Semibold, 24 * u, Colors.White, width, 2, TextAlignment.Center);
        ctx.DrawText(title, new Point(x, y));
        y += title.Height + 14 * u;
        string body = MacLyricsSetup.Busy ? L10n.T(MacLyricsSetup.Stage) + "  " + MacLyricsSetup.Percent + "%"
            : L10n.T(MacLyricsSetup.Error.Length > 0 ? MacLyricsSetup.Error
                : "Per sincronizzare questo testo sulla voce serve un componente da scaricare una volta sola (circa 600 MB).");
        var text = UiText.Get(body, WizardSheet.Regular, 15 * u, Color.FromArgb(205, 255, 255, 255), width, 4, TextAlignment.Center);
        ctx.DrawText(text, new Point(x, y));
        y += Math.Max(text.Height, 38 * u) + 30 * u;

        var choices = LyricsChoices();
        _lyricsPromptSelected = Math.Clamp(_lyricsPromptSelected, 0, choices.Length - 1);
        double gap = 22 * u, height = 38 * u, total = gap * (choices.Length - 1);
        var widths = new double[choices.Length];
        for (int i = 0; i < choices.Length; i++) total += widths[i] = Math.Ceiling(UiText.Measure(L10n.T(choices[i].Text), WizardSheet.Semibold, 14 * u) + 36 * u);
        double bx = Math.Round((page.Width - total) / 2);
        for (int i = 0; i < choices.Length; i++)
        {
            var rc = new Rect(bx, y, widths[i], height);
            bool selected = i == _lyricsPromptSelected, hot = rc.Contains(_mouse);
            if (selected)
                ctx.DrawRectangle(new SolidColorBrush(Color.FromArgb(58, 255, 255, 255)),
                    new Pen(new SolidColorBrush(Color.FromArgb(210, 255, 255, 255)), 1), rc, height / 2, height / 2);
            var label = UiText.Get(L10n.T(choices[i].Text), selected || hot ? WizardSheet.Semibold : WizardSheet.Regular, 14 * u,
                Color.FromArgb((byte)(hot || selected ? 255 : 170), 255, 255, 255), rc.Width, 1, TextAlignment.Center);
            ctx.DrawText(label, new Point(rc.X, rc.Center.Y - label.Height / 2));
            _hits.Add(new Hit(rc, "lyrics-setup", choices[i].Key));
            bx += widths[i] + gap;
        }
    }

    private void ChooseLyricsSetup(string key)
    {
        switch (key)
        {
            case "install": MacLyricsSetup.Start(); _lyricsPromptSelected = 0; break;
            case "cancel": MacLyricsSetup.Cancel(); _lyricsPrompt = false; break;
            case "never": MacSettings.Set("lyricsSetupPrompt", "never"); _lyricsPrompt = false; break;
            default: _lyricsPrompt = false; break;
        }
        InvalidateVisual();
    }

    private bool LyricsPromptPressed(Point p)
    {
        if (!_lyricsPrompt || _miniPlayer) return false;
        if (HitAt(p) is { Kind: "lyrics-setup" } hit) ChooseLyricsSetup(hit.Key);
        return true;
    }

    private bool LyricsPromptKey(Key key)
    {
        if (!_lyricsPrompt || _miniPlayer) return false;
        var choices = LyricsChoices();
        switch (key)
        {
            case Key.Escape: _lyricsPrompt = false; break;
            case Key.Left: _lyricsPromptSelected = Math.Max(0, _lyricsPromptSelected - 1); break;
            case Key.Right: _lyricsPromptSelected = Math.Min(choices.Length - 1, _lyricsPromptSelected + 1); break;
            case Key.Enter: ChooseLyricsSetup(choices[Math.Clamp(_lyricsPromptSelected, 0, choices.Length - 1)].Key); break;
            default: return false;
        }
        InvalidateVisual();
        return true;
    }

    /// <summary>Prove (QA): sceglie una voce dell'avviso; restituisce lo stato.</summary>
    internal string TestLyricsPrompt(string choice)
    {
        if (choice.Length > 0 && _lyricsPrompt) ChooseLyricsSetup(choice);
        return $"avviso={_lyricsPrompt} installato={MacLyricsSetup.Installed} occupato={MacLyricsSetup.Busy} {MacLyricsSetup.Percent}% {MacLyricsSetup.Stage} {MacLyricsSetup.Error} righe={_lyricLines.Count}";
    }
}
