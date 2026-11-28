using ScottPlot;
namespace Silx.App;

/// <summary>
/// Courbe à abscisses croissantes, décimée au moment du rendu (méthode M4) puis tracée en trait lissé.
/// Seule la partie visible est parcourue ; dans chaque demi-colonne de pixels on garde le premier point, le minimum,
/// le maximum et le dernier point, dans leur ordre d'origine, à leurs vraies coordonnées. Le tracé reste une polyligne
/// anticrénelée, identique à l'œil à la courbe complète (pics compris), pour un coût qui dépend de la largeur du
/// graphique et non du nombre de points. SignalXY de ScottPlot, essayé d'abord, dessine des colonnes verticales
/// calées sur les pixels : rapide, mais crénelé tant qu'il y a plusieurs points par pixel.
/// </summary>
public sealed class CourbeDecimee : IPlottable, IHasLine, IHasLegendText
{
    readonly double[] _x, _y;
    readonly double _yMin, _yMax;
    readonly List<Pixel> _pixels = new();

    public CourbeDecimee(double[] xs, double[] ys)
    {
        if (xs.Length != ys.Length || xs.Length < 2) throw new ArgumentException("Courbe : au moins deux points, autant d'abscisses que de valeurs.");
        _x = xs; _y = ys;
        _yMin = ys.Min(); _yMax = ys.Max();
    }

    public int Count => _x.Length;
    public bool IsVisible { get; set; } = true;
    public IAxes Axes { get; set; } = new ScottPlot.Axes();
    public LineStyle LineStyle { get; set; } = new() { Width = 1, AntiAlias = true, StrokeJoin = SkiaSharp.SKStrokeJoin.Round };
    public float LineWidth { get => LineStyle.Width; set => LineStyle.Width = value; }
    public LinePattern LinePattern { get => LineStyle.Pattern; set => LineStyle.Pattern = value; }
    public Color LineColor { get => LineStyle.Color; set => LineStyle.Color = value; }
    public Color Color { get => LineStyle.Color; set => LineStyle.Color = value; }
    public string LegendText { get; set; } = "";
    /// <summary>Points effectivement tracés au dernier rendu (tests, diagnostic).</summary>
    public int PointsTraces { get; private set; }

    public IEnumerable<LegendItem> LegendItems => string.IsNullOrEmpty(LegendText) ? LegendItem.None : LegendItem.Single(this, LegendText, LineStyle);

    public AxisLimits GetAxisLimits() => new(_x[0], _x[^1], _yMin, _yMax);

    public void Render(RenderPack rp)
    {
        _pixels.Clear(); _dernier = -1;
        double xa = Axes.XAxis.Min, xb = Axes.XAxis.Max;
        if (xa > xb) (xa, xb) = (xb, xa);
        // Partie visible, plus un point de chaque côté pour que le trait rejoigne les bords.
        int i0 = Math.Max(0, LowerBound(xa) - 1), i1 = Math.Min(_x.Length - 1, LowerBound(xb));
        if (i1 <= i0) { PointsTraces = 0; return; }
        float largeur = Math.Max(1f, Math.Abs(Axes.GetPixelX(xb) - Axes.GetPixelX(xa)));
        if (i1 - i0 + 1 <= 4 * largeur)
            for (int i = i0; i <= i1; i++) _pixels.Add(new Pixel(Axes.GetPixelX(_x[i]), Axes.GetPixelY(_y[i])));
        else
        {
            const float pas = 0.5f;   // demi-pixel : fin aussi sur les écrans Retina
            int i = i0;
            while (i <= i1)
            {
                float px = Axes.GetPixelX(_x[i]);
                int colonne = (int)Math.Floor(px / pas);
                int debut = i, iMin = i, iMax = i;
                i++;
                while (i <= i1 && (int)Math.Floor(Axes.GetPixelX(_x[i]) / pas) == colonne)
                {
                    if (_y[i] < _y[iMin]) iMin = i;
                    if (_y[i] > _y[iMax]) iMax = i;
                    i++;
                }
                int fin = i - 1;
                Ajouter(debut);
                if (iMin < iMax) { Ajouter(iMin); Ajouter(iMax); } else { Ajouter(iMax); Ajouter(iMin); }
                Ajouter(fin);
            }
        }
        PointsTraces = _pixels.Count;
        Drawing.DrawLines(rp.Canvas, rp.Paint, _pixels, LineStyle);
    }

    int _dernier = -1;
    void Ajouter(int i)
    {
        if (i == _dernier && _pixels.Count > 0) return;
        _dernier = i;
        _pixels.Add(new Pixel(Axes.GetPixelX(_x[i]), Axes.GetPixelY(_y[i])));
    }

    /// <summary>Premier indice dont l'abscisse est ≥ x.</summary>
    int LowerBound(double x)
    {
        int lo = 0, hi = _x.Length;
        while (lo < hi) { int m = (lo + hi) >>> 1; if (_x[m] < x) lo = m + 1; else hi = m; }
        return lo;
    }
}
