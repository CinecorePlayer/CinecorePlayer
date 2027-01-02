using Avalonia;
using Avalonia.Media;

namespace CinecoreMac;

/// <summary>
/// Il velo dietro menu, tendine e domande, uguale in tutta l'app: un colore solo e uniforme su tutta la pagina, com'e'
/// sempre stato nei menu della libreria e delle Impostazioni (mai una macchia tonda dietro le voci).
/// </summary>
internal static class MenuShade
{
    /// <param name="eased">Entrata, da 0 a 1.</param>
    /// <param name="themed">Vero per i menu col testo del tema (velo chiaro nel tema chiaro); falso sopra video e foto.</param>
    public static void Draw(DrawingContext ctx, Rect page, double eased = 1, bool themed = false)
    {
        if (eased <= .003) return;
        bool light = themed && UiTheme.IsLight;
        ctx.FillRectangle(new SolidColorBrush(UiTheme.WithAlpha(themed ? UiTheme.Panel : Color.FromRgb(8, 9, 12), (light ? 224 : 210) * eased)), page);
    }
}

/// <summary>Lo stesso velo come sfondo di un pannello fatto di controlli (domande delle Foto).</summary>
internal sealed class MenuShadeBack : Avalonia.Controls.Control
{
    public MenuShadeBack() => IsHitTestVisible = false;
    public override void Render(DrawingContext ctx) => MenuShade.Draw(ctx, new Rect(Bounds.Size));
}
