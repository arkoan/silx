namespace Silx.Etude.Datasheet;

/// <summary>Repère sur un axe : position en pixels de l'image et valeur qu'elle représente.</summary>
public sealed record RepereAxe(double Pixel, double Valeur);

/// <summary>
/// Numérisation assistée d'une courbe d'une figure : l'utilisateur donne deux repères par axe (position en pixels et valeur
/// lue sur la graduation, axe linéaire ou logarithmique) puis clique des points de la courbe ; le numériseur convertit les pixels
/// en valeurs. Calcul déterministe, indépendant de l'interface (qui fournit l'image et les clics).
/// </summary>
public sealed class Numeriseur
{
    public RepereAxe X1 { get; }
    public RepereAxe X2 { get; }
    public RepereAxe Y1 { get; }
    public RepereAxe Y2 { get; }
    public bool LogX { get; }
    public bool LogY { get; }

    public Numeriseur(RepereAxe x1, RepereAxe x2, RepereAxe y1, RepereAxe y2, bool logX = false, bool logY = false)
    {
        Verifier(x1, x2, logX, "X"); Verifier(y1, y2, logY, "Y");
        (X1, X2, Y1, Y2, LogX, LogY) = (x1, x2, y1, y2, logX, logY);
    }

    static void Verifier(RepereAxe a, RepereAxe b, bool log, string axe)
    {
        if (Math.Abs(a.Pixel - b.Pixel) < 5) throw new ErreurDatasheet($"Axe {axe} : les deux repères sont trop proches dans l'image (placez-les loin l'un de l'autre).");
        if (a.Valeur == b.Valeur) throw new ErreurDatasheet($"Axe {axe} : les deux repères ont la même valeur.");
        if (log && (a.Valeur <= 0 || b.Valeur <= 0)) throw new ErreurDatasheet($"Axe {axe} logarithmique : les valeurs des repères doivent être positives.");
    }

    static double Convertir(RepereAxe a, RepereAxe b, double pixel, bool log)
    {
        double t = (pixel - a.Pixel) / (b.Pixel - a.Pixel);
        return log ? Math.Exp(Math.Log(a.Valeur) + t * (Math.Log(b.Valeur) - Math.Log(a.Valeur))) : a.Valeur + t * (b.Valeur - a.Valeur);
    }

    public double VersX(double pixelX) => Convertir(X1, X2, pixelX, LogX);
    public double VersY(double pixelY) => Convertir(Y1, Y2, pixelY, LogY);
    public PointXY Point(double pixelX, double pixelY) => new(VersX(pixelX), VersY(pixelY));

    /// <summary>Courbe de la fiche à partir de points cliqués (pixels). Les points sont triés par abscisse.</summary>
    public CourbeDatasheet Courbe(string grandeur, string abscisse, IEnumerable<(double X, double Y)> pixels, string? figure = null, int? page = null,
        Dictionary<string, double>? conditions = null, double incertitude = 0.08)
    {
        var c = new CourbeDatasheet
        {
            Grandeur = grandeur, Abscisse = abscisse, Figure = figure, Page = page, AbscisseLog = LogX, Incertitude = incertitude,
            Points = pixels.Select(p => Point(p.X, p.Y)).OrderBy(p => p.X).ToList(),
        };
        if (conditions != null) foreach (var k in conditions) c.Conditions[k.Key] = k.Value;
        return c;
    }
}
