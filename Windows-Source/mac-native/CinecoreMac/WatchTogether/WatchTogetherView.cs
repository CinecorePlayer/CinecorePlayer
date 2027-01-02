using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;

namespace CinecoreMac.WatchTogether;

/// <summary>
/// Menu del tasto destro › Guarda insieme…: la scheda per collegarsi con un amico lontano. Due codici e basta:
/// chi invita manda il suo, l'amico lo incolla e rimanda la risposta, chi invita la incolla. Da li' play, pausa e
/// salti valgono per tutti e due (WatchSync). La scheda si puo' chiudere: il collegamento resta.
/// </summary>
internal sealed class WatchTogetherView : Control
{
    private enum Step { Start, Preparing, InviteShow, JoinPaste, JoinShow, Connected, Failed }

    public event Action? Closed;
    /// <summary>Sessione appena creata (prima ancora di collegarsi): MainWindow ci aggancia la sincronia.</summary>
    public event Action<WatchSession>? SessionReady;

    public WatchSession? Session { get; private set; }

    private readonly TextBox _box;
    private Step _step = Step.Start;
    private string _note = "", _error = "";
    private double _filmSeconds;
    private string _filmName = "";
    private bool _copied, _endedByOther;
    private Rect _next, _back, _close, _codeRect, _boxRect;
    private Point _mouse;
    private readonly HoverZones _zones = new();
    private bool Hot(Rect r) { _zones.Track(r); return r.Contains(_mouse); }
    private DateTime _openedAt, _stepAt;
    private double _u = 1;
    private Rect _column;
    private double _top;
    private DispatcherTimer? _dots;

    public WatchTogetherView()
    {
        IsVisible = false; Focusable = true; ClipToBounds = true;
        _box = new TextBox { Watermark = "CC1…" };
        WizardSheet.StyleBox(_box);
        _box.GotFocus += (_, _) => InvalidateVisual();
        _box.LostFocus += (_, _) => InvalidateVisual();
        _box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; Submit(); }
            else if (e.Key == Key.Escape) { e.Handled = true; Close(); }
        };
        _box.TextChanged += (_, _) => { if (_error.Length > 0) { _error = ""; InvalidateVisual(); } };
        VisualChildren.Add(_box);
        LogicalChildren.Add(_box);
    }

    public bool IsOpen => IsVisible;
    public bool IsConnected => Session?.Phase is WatchPhase.Connected or WatchPhase.Reconnecting;

    public void Open(double filmSeconds, string filmName)
    {
        _filmSeconds = filmSeconds; _filmName = filmName;
        if (Session == null || Session.Phase is WatchPhase.Closed) Go(Step.Start);
        else if (Session.Phase is WatchPhase.Failed) Go(Step.Failed);
        _box.Foreground = new SolidColorBrush(UiTheme.Text); _box.CaretBrush = new SolidColorBrush(UiTheme.Text);
        _box.Resources["TextControlPlaceholderForeground"] = new SolidColorBrush(UiTheme.WithAlpha(UiTheme.Text, 90));
        _box.Resources["TextControlPlaceholderForegroundFocused"] = new SolidColorBrush(UiTheme.WithAlpha(UiTheme.Text, 90));
        _box.SelectionBrush = new SolidColorBrush(UiTheme.WithAlpha(UiTheme.Text, 70));
        _openedAt = DateTime.UtcNow;
        IsVisible = true;
        _dots ??= new DispatcherTimer(TimeSpan.FromMilliseconds(450), DispatcherPriority.Background, (_, _) => { if (IsVisible && Waiting) InvalidateVisual(); });
        _dots.Start();
        InvalidateMeasure(); InvalidateVisual();
        Dispatcher.UIThread.Post(() => { if (_box.IsVisible) _box.Focus(); else Focus(); }, DispatcherPriority.Input);
    }

    public void Close()
    {
        if (!IsVisible) return;
        IsVisible = false;
        _dots?.Stop();
        Closed?.Invoke();
    }

    private bool Waiting => _step is Step.Preparing or Step.JoinShow || _step == Step.InviteShow && Session?.Phase == WatchPhase.Connecting;

    private void Go(Step step)
    {
        _step = step; _error = ""; _copied = false; _stepAt = DateTime.UtcNow;
        if (step != Step.Failed) _endedByOther = false;
        bool box = step is Step.InviteShow or Step.JoinPaste;
        _box.IsVisible = box;
        _box.IsReadOnly = false;
        if (box) { _box.Text = ""; Dispatcher.UIThread.Post(() => _box.Focus(), DispatcherPriority.Input); }
        if (step == Step.JoinPaste) _ = PrefillFromClipboard();
        InvalidateMeasure(); InvalidateVisual();
    }

    /// <summary>Chi ha appena copiato l'invito da WhatsApp lo trova gia' incollato.</summary>
    private async Task PrefillFromClipboard()
    {
        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clip && await clip.GetTextAsync() is { } text
                && WatchCode.TryDecode(text, out _) is { IsInvite: true } && _step == Step.JoinPaste && string.IsNullOrEmpty(_box.Text))
                _box.Text = text.Trim();
        }
        catch { }
    }

    /// <summary>Chiude il collegamento (Scollega, o la finestra che si chiude).</summary>
    public void EndSession()
    {
        var s = Session;
        Session = null;
        s?.Close();
        if (_step is not Step.Start) Go(Step.Start);
    }

    private void Attach(WatchSession s)
    {
        Session = s;
        s.PhaseChanged += (phase, note) => Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(Session, s)) return;
            if (phase == WatchPhase.Connected && _step is Step.InviteShow or Step.JoinShow or Step.Preparing) Go(Step.Connected);
            else if (phase == WatchPhase.Failed) { _note = note; Go(Step.Failed); }
            else if (phase == WatchPhase.Closed) { Session = null; _note = note; _endedByOther = note.Length > 0; Go(note.Length > 0 ? Step.Failed : Step.Start); }
            InvalidateVisual();
        });
        SessionReady?.Invoke(s);
    }

    private async void StartInvite()
    {
        EndSession();
        Go(Step.Preparing);
        try
        {
            var s = await WatchSession.CreateInviteAsync(_filmSeconds, _filmName);
            if (_step != Step.Preparing) { s.Dispose(); return; }
            Attach(s);
            _note = s.Note;
            Go(Step.InviteShow);
            await Copy();
        }
        catch (Exception ex) { _note = L10n.T("Non riesco a usare la rete: ") + ex.Message; Go(Step.Failed); }
    }

    private async void Submit()
    {
        switch (_step)
        {
            case Step.InviteShow when Session != null:
                if (WatchCode.TryDecode(_box.Text, out var err) is not { } answer) { _error = err; InvalidateVisual(); return; }
                if (!Session.AcceptAnswer(answer, out err)) { _error = err; InvalidateVisual(); return; }
                _box.IsReadOnly = true;
                InvalidateVisual();
                break;
            case Step.JoinPaste:
                if (WatchCode.TryDecode(_box.Text, out var e2) is not { } invite) { _error = e2; InvalidateVisual(); return; }
                if (!invite.IsInvite) { _error = "Questa è una risposta: qui serve l'invito che ti ha mandato il tuo amico"; InvalidateVisual(); return; }
                EndSession();
                Go(Step.Preparing);
                try
                {
                    var s = await WatchSession.AcceptInviteAsync(invite, _filmSeconds, _filmName);
                    if (_step != Step.Preparing) { s.Dispose(); return; }
                    Attach(s);
                    _note = s.Note;
                    // Puo' essersi gia' collegato mentre si preparava (stessa casa): niente passo intermedio.
                    Go(s.Phase == WatchPhase.Connected ? Step.Connected : Step.JoinShow);
                    if (_step == Step.JoinShow) await Copy();
                }
                catch (Exception ex) { _note = L10n.T("Non riesco a usare la rete: ") + ex.Message; Go(Step.Failed); }
                break;
        }
    }

    private async Task Copy()
    {
        if (Session == null) return;
        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clip) { await clip.SetTextAsync(Session.MyCode); _copied = true; InvalidateVisual(); }
        }
        catch { }
    }

    private string OtherName => Session?.Other?.PeerName is { Length: > 0 } n ? n : "il tuo amico";

    /// <summary>Avviso se i due film non durano uguale (piu' di 5 secondi di differenza: un altro montaggio o un altro film).</summary>
    private string FilmWarning()
    {
        if (Session?.Other is not { } o || o.FilmSeconds <= 0 || _filmSeconds <= 0 || Math.Abs(o.FilmSeconds - _filmSeconds) <= 5) return "";
        return L10n.T("Attenzione: il film dell'altro dura " + WatchSync.Clock(o.FilmSeconds) + ", il tuo " + WatchSync.Clock(_filmSeconds) + ". Forse è un'altra versione: la sincronia può sbagliare.");
    }

    // ------------------------------------------------------------------ disegno

    private (string Title, string Body, string? Next, string? Back) Texts()
    {
        string dots = new('.', 1 + (int)((DateTime.UtcNow - _stepAt).TotalMilliseconds / 450) % 3);
        return _step switch
        {
            Step.Start => ("Guarda insieme",
                "Guardate lo stesso film insieme, ognuno sul suo computer, anche da lontano. Serve che tutti e due abbiate il film: passano solo play, pausa e salti.",
                "Invita un amico", "Ho ricevuto un invito"),
            Step.Preparing => (L10n.T("Preparo il collegamento") + dots, "Cerco il tuo indirizzo su Internet.", null, null),
            Step.InviteShow when Session?.Phase == WatchPhase.Connecting => (L10n.T("Mi collego a " + OtherName) + dots,
                "Di solito bastano pochi secondi. Se non succede niente, controllate che anche l'altro abbia la scheda aperta.", null, null),
            Step.InviteShow => ("Manda l'invito al tuo amico",
                "L'ho già copiato: incollalo su WhatsApp o dove vuoi. Lui ti rimanderà un codice di risposta: incollalo qui sotto.", "Collega", null),
            Step.JoinPaste => ("Incolla l'invito", "Il codice che ti ha mandato il tuo amico (comincia con CC1).", "Continua", "Indietro"),
            Step.JoinShow => ("Rimanda questo codice a " + OtherName,
                L10n.T("L'ho già copiato: mandalo come risposta. Appena lo incolla vi collegate") + dots, null, null),
            Step.Connected => ("Collegati con " + OtherName,
                "Play, pausa e salti valgono per tutti e due. Puoi chiudere questa scheda: il collegamento resta finché non scolleghi.", "Chiudi", "Scollega"),
            Step.Failed when _endedByOther => ("Collegamento chiuso", _note, "Ricomincia", null),
            _ => ("Collegamento non riuscito", _note.Length > 0 ? _note : "Riprovate con codici nuovi.", "Riprova", null),
        };
    }

    private void LayoutRects(Size size)
    {
        if (size.Width < 200 || size.Height < 200) size = new Size(Math.Max(size.Width, 640), Math.Max(size.Height, 480));
        _u = WizardSheet.Scale(size);
        _column = WizardSheet.Column(size);
        _close = WizardSheet.Cancel(size);
        _top = _column.Y + 230 * _u;
        bool showCode = _step is Step.InviteShow or Step.JoinShow;
        double y = _top;
        _codeRect = showCode ? new Rect(_column.X, y, _column.Width, 110 * _u) : default;
        if (showCode) y = _codeRect.Bottom + (_step == Step.InviteShow ? 64 : 28) * _u;
        _boxRect = _step is Step.InviteShow or Step.JoinPaste ? new Rect(_column.X, y, _column.Width, 64 * _u) : default;
        if (_boxRect.Width > 0) y = _boxRect.Bottom + 48 * _u;
        var (_, _, next, back) = Texts();
        (_next, _back) = next == null ? (default, default) : WizardSheet.Buttons(_column, y, _u, next, back);
        if (_step == Step.InviteShow && Session?.Phase == WatchPhase.Connecting) _next = default;
        _box.FontSize = 18 * _u;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        _box.Measure(new Size(Math.Max(1, _boxRect.Width), Math.Max(1, _boxRect.Height)));
        return availableSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        LayoutRects(finalSize);
        _box.Arrange(_boxRect.Width > 0 ? WizardSheet.BoxIn(_boxRect, 18 * _u * 1.6, _u) : default);
        return finalSize;
    }

    public override void Render(DrawingContext ctx)
    {
        _zones.Begin(_mouse);
        LayoutRects(Bounds.Size);
        double t = Math.Clamp((DateTime.UtcNow - _openedAt).TotalMilliseconds / 380, 0, 1), e = 1 - Math.Pow(1 - t, 3);
        if (t < 1) Dispatcher.UIThread.Post(InvalidateVisual, DispatcherPriority.Background);
        byte alpha = (byte)Math.Round(255 * e);
        double slide = Math.Round(26 * _u * (1 - e));
        WizardSheet.DrawVeil(ctx, new Rect(Bounds.Size), e);
        WizardSheet.DrawCancel(ctx, _close, Hot(_close), _u);
        var (title, body, next, back) = Texts();
        int steps = _step is Step.InviteShow or Step.JoinPaste or Step.JoinShow ? 2 : 1;
        int step = _step == Step.JoinShow ? 1 : 0;
        WizardSheet.DrawHeader(ctx, _column, _u, step, steps, title, body, alpha, slide);

        if (_codeRect.Width > 0 && Session != null)
        {
            // Il codice: un clic lo ricopia.
            bool hot = Hot(_codeRect);
            WizardSheet.DrawUnderline(ctx, _codeRect, hot, false, alpha, _u);
            string shown = Breakable(Session.MyCode);
            var ft = WizardSheet.Text(shown, 15 * _u, WizardSheet.Regular, WizardSheet.Soft(alpha), _codeRect.Width - 2 * WizardSheet.FieldInset(_u), 4);
            ctx.DrawText(ft, new Point(_codeRect.X + WizardSheet.FieldInset(_u), _codeRect.Y + (_codeRect.Height - ft.Height) / 2));
            string label = _copied ? "Copiato ✓  (clic per copiarlo di nuovo)" : "Clic per copiare";
            var lt = WizardSheet.Text(label, 14 * _u, WizardSheet.Semibold, WizardSheet.Soft(alpha), _codeRect.Width);
            ctx.DrawText(lt, new Point(_codeRect.X, _codeRect.Bottom + 8 * _u));
        }
        if (_boxRect.Width > 0)
        {
            if (_step == Step.InviteShow)
            {
                var lt = WizardSheet.Text("Codice di risposta", 15 * _u, WizardSheet.Semibold, WizardSheet.Ink(alpha), _boxRect.Width);
                ctx.DrawText(lt, new Point(_boxRect.X, _boxRect.Y - lt.Height - 10 * _u));
            }
            WizardSheet.DrawUnderline(ctx, _boxRect, _box.IsFocused, _error.Length > 0, alpha, _u);
            WizardSheet.DrawError(ctx, _boxRect, _error, _u);
        }
        if (_next.Width > 0 && next != null) WizardSheet.DrawNext(ctx, _next, next, Hot(_next), true, alpha, _u);
        if (_back.Width > 0 && back != null) WizardSheet.DrawBack(ctx, _back, back, Hot(_back), alpha, _u);

        // Righe sotto: avvisi (rete difficile, film diversi) e, a collegamento fatto, la qualita' della linea.
        double y = Math.Max(_next.Bottom, Math.Max(_boxRect.Bottom + 30 * _u, _codeRect.Bottom + 30 * _u)) + 28 * _u;
        if (y < _top) y = _top;
        string extra = _step switch
        {
            Step.Connected => FilmWarning() is { Length: > 0 } w ? w : Session?.Phase == WatchPhase.Reconnecting ? "Collegamento interrotto, riprovo…" : Line(),
            Step.InviteShow or Step.JoinShow => _note,
            _ => "",
        };
        if (extra.Length > 0)
        {
            var ft = WizardSheet.Text(extra, 16 * _u, WizardSheet.Regular, WizardSheet.Soft(alpha), _column.Width, 3);
            ctx.DrawText(ft, new Point(_column.X, y));
        }
    }

    private string Line()
    {
        if (Session == null) return "";
        double ms = Session.Rtt * 1000;
        return ms <= 0 ? "" : "Ritardo della linea: " + Math.Round(ms / 2).ToString("0") + " ms";
    }

    /// <summary>Il codice e' una parola sola lunghissima: si permette di andare a capo ovunque (solo nel disegno).</summary>
    private static string Breakable(string code)
    {
        var sb = new System.Text.StringBuilder(code.Length + code.Length / 6);
        for (int i = 0; i < code.Length; i++) { sb.Append(code[i]); if (i % 6 == 5) sb.Append('​'); }
        return sb.ToString();
    }

    protected override void OnPointerMoved(PointerEventArgs e) { base.OnPointerMoved(e); var now = e.GetPosition(this); bool changed = _zones.Changed(now); _mouse = now; if (changed) InvalidateVisual(); }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var p = e.GetPosition(this);
        e.Handled = true;
        if (_close.Contains(p)) { Close(); return; }
        if (_codeRect.Contains(p)) { _ = Copy(); return; }
        if (_boxRect.Contains(p)) { _box.Focus(); return; }
        if (_next.Contains(p)) Primary();
        else if (_back.Contains(p)) Secondary();
    }

    private void Primary()
    {
        switch (_step)
        {
            case Step.Start: StartInvite(); break;
            case Step.InviteShow: case Step.JoinPaste: Submit(); break;
            case Step.Connected: Close(); break;
            case Step.Failed: EndSession(); _note = ""; Go(Step.Start); break;
        }
    }

    private void Secondary()
    {
        switch (_step)
        {
            case Step.Start: Go(Step.JoinPaste); break;
            case Step.JoinPaste: Go(Step.Start); break;
            case Step.Connected: EndSession(); _note = ""; Go(Step.Start); break;
        }
    }

    public void HandleKey(KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Close(); e.Handled = true; }
        else if (e.Key == Key.Enter) { Primary(); e.Handled = true; }
    }

    /// <summary>Prove automatiche (QA): i passi senza mouse.</summary>
    public void TestPrimary() => Primary();
    public void TestSecondary() => Secondary();
    public void TestType(string text) { _box.Text = text; }
    public string TestStep => _step.ToString();
}
