using System;

namespace CinecoreMac;

/// <summary>
/// Misura e posizione della finestra normale che stanno davvero nello schermo. Posizione e area utile in pixel, misura in
/// punti (area client: la barra del titolo va contata a parte). Una finestra grande quanto tutta l'area utile non e' una
/// scelta: era la misura dello schermo intero finita per sbaglio fra quelle ricordate; si torna all'88% centrato.
/// </summary>
internal static class WindowFit
{
    public const double DefaultShare = 0.88, TitleBar = 32;

    public static (int X, int Y, double W, double H) Fit(int x, int y, double w, double h,
        int areaX, int areaY, int areaW, int areaH, double scale, double minW, double minH)
    {
        scale = Math.Max(.5, scale);
        double maxW = areaW / scale, maxH = areaH / scale - TitleBar;
        bool center = false;
        if (!(w > 0) || !(h > 0) || (w >= maxW * .985 && h >= maxH * .985))
        {
            w = Math.Round(maxW * DefaultShare); h = Math.Round(maxH * DefaultShare);
            center = true;
        }
        w = Math.Min(Math.Max(w, minW), maxW); h = Math.Min(Math.Max(h, minH), maxH);
        int pw = (int)Math.Ceiling(w * scale), ph = (int)Math.Ceiling((h + TitleBar) * scale);
        if (center) { x = areaX + (areaW - pw) / 2; y = areaY + (areaH - ph) / 2; }
        x = Math.Max(areaX, Math.Min(x, areaX + areaW - pw));
        y = Math.Max(areaY, Math.Min(y, areaY + areaH - ph));
        return (x, y, w, h);
    }
}
