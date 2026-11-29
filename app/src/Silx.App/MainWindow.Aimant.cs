using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Input;
using Silx.Etude;

namespace Silx.App;

/// <summary>Partie d'un curseur saisie à la souris : elle décide du déplacement et des points de l'aimant.</summary>
public enum PartieCurseur { Point, Verticale, Horizontale }

/// <summary>
/// Aimant des curseurs : en glissant un curseur avec Cmd (Ctrl hors macOS), il se cale sur le point remarquable le plus
/// proche, marqué d'un petit cercle. Point saisi : tous les points ; ligne verticale : points temporels (passages à 0,
/// 0 dB / −3 dB / phase −180° en Bode, intersections, fronts logiques) ; ligne horizontale : amplitudes (maxima, minima,
/// intersections, niveau de l'autre curseur). Les points viennent des données complètes (<see cref="PointsRemarquables"/>),
/// les distances se mesurent à l'écran, d'où un aimant qui suit le zoom.
/// </summary>
public partial class MainWindow
{
    /// <summary>Point visé par l'aimant pendant un glisser (null : rien à proximité, ou Cmd relâché).</summary>
    public sealed record CibleAimant(string Noeud, double X, double Y, string Etiquette);

    const double RayonAimant = 12, RayonAimantPoint = 18, ProeminencePx = 4, ToleranceNiveauPx = 2;
    PartieCurseur _partieSaisie, _partieSurvol;
    CibleAimant? _aimant;
    public CibleAimant? Aimant => _aimant;
    public PartieCurseur? PartieSaisie => _dragCursor == null ? null : _partieSaisie;

    readonly ConditionalWeakTable<double[], PointsRemarquables> _pointsMemo = new();
    readonly ConditionalWeakTable<double[], Dictionary<double[], Passage[]>> _intersectionsMemo = new();

    /// <summary>Touche de l'aimant : Cmd sur macOS, Ctrl ailleurs (les deux sont acceptées).</summary>
    static bool ToucheAimant(KeyModifiers m) => m.HasFlag(KeyModifiers.Meta) || m.HasFlag(KeyModifiers.Control);
    static bool EstToucheAimant(Key k) => k is Key.LWin or Key.RWin or Key.LeftCtrl or Key.RightCtrl;

    PointsRemarquables? Points(string noeud)
    {
        if (CourbeAffichee(noeud) is not { } c || c.X.Length < 2) return null;
        return _pointsMemo.GetValue(c.Y, _ => new PointsRemarquables(c.X, c.Y));
    }

    Passage[] IntersectionsAvec(PointsRemarquables a, PointsRemarquables b)
    {
        var d = _intersectionsMemo.GetOrCreateValue(a.Y);
        lock (d) { if (!d.TryGetValue(b.Y, out var r)) d[b.Y] = r = a.Intersections(b); return r; }
    }

    double Sc => _plot.DisplayScale;
    Point Px(string n, double x, double y)
    {
        var p = _plot.Plot.GetPixel(new ScottPlot.Coordinates(XAff(x), y), _plot.Plot.Axes.Bottom, AxeY(n));
        return new(p.X / Sc, p.Y / Sc);
    }
    double YDe(string n, double yPx) => _plot.Plot.GetCoordinates(new ScottPlot.Pixel(0f, (float)(yPx * Sc)), _plot.Plot.Axes.Bottom, AxeY(n)).Y;
    double YParPixel(string n, double yPx) => Math.Abs(YDe(n, yPx + 1) - YDe(n, yPx));
    double XDe(double xPx) => ToData(new Point(xPx, 0)).X;

    /// <summary>Curseur et partie sous le pointeur : le point d'abord (à 8 px), puis la ligne la plus proche (à 6 px).</summary>
    (Curseur C, PartieCurseur P)? SaisieCurseur(Point pos)
    {
        (Curseur, PartieCurseur)? meilleur = null; double md = double.PositiveInfinity;
        foreach (var c in _cursors.Where(c => ActiveSignals.Contains(c.Noeud)))
        {
            if (CurveAt(c.Noeud, c.X) is not { } yc) continue;
            var p = Px(c.Noeud, c.X, yc);
            double dx = Math.Abs(p.X - pos.X), dy = Math.Abs(p.Y - pos.Y);
            if (Math.Sqrt(dx * dx + dy * dy) < 8) return (c, PartieCurseur.Point);
            if (dx < 6 && dx < md) { md = dx; meilleur = (c, PartieCurseur.Verticale); }
            if (dy < 6 && dy < md) { md = dy; meilleur = (c, PartieCurseur.Horizontale); }
        }
        return meilleur;
    }

    static StandardCursorType Pointeur(PartieCurseur p) => p switch
    {
        PartieCurseur.Point => StandardCursorType.SizeAll,
        PartieCurseur.Horizontale => StandardCursorType.SizeNorthSouth,
        _ => StandardCursorType.SizeWestEast,
    };

    /// <summary>Points remarquables de la courbe du curseur dans [x0, x1] (abscisses en unités de la courbe).</summary>
    List<(double X, double Y, string Etiquette, bool Temporel, bool Amplitude)> Candidats(string n, PointsRemarquables pts, double x0, double x1, double yPx)
    {
        var res = new List<(double, double, string, bool, bool)>();
        bool bode = Shown == AnalyseKind.Ac && !VueAnnexe;
        string u = Signaux.Unite(n);
        if (pts.Logique)
            foreach (var f in PointsRemarquables.Entre(pts.Fronts, x0, x1)) res.Add((f.X, f.Y, f.Montant ? "↑ front" : "↓ front", true, false));
        else if (!VueAnnexe)
        {
            var niveaux = bode ? new List<(double, string)> { (0, "0 dB"), (pts.Y[0] - 3, "−3 dB") } : [(0, $"0 {u}")];
            foreach (var (niv, et) in niveaux)
                foreach (var p in PointsRemarquables.Entre(pts.Passages(niv), x0, x1)) res.Add((p.X, p.Y, et, true, false));
            if (bode && _last != null && _last.Resultats.TryGetValue(AnalyseKind.Ac, out var raw) && Signaux.Disponible(raw, n, FusionAffichee))
            {
                var (fs, ph) = PhaseCourbe(n, raw);
                var phase = _pointsMemo.GetValue(ph, _ => new PointsRemarquables(fs, ph));
                foreach (var p in PointsRemarquables.Entre(phase.Passages(-180), x0, x1)) res.Add((p.X, pts.ValeurEn(p.X), "φ −180°", true, false));
            }
        }
        if (!pts.Logique)
        {
            double prom = ProeminencePx * YParPixel(n, yPx);
            // Spectre (FFT, bruit) : un pic est aussi une fréquence remarquable, donc la ligne verticale s'y cale ;
            // les creux entre raies n'ont pas d'intérêt.
            if (VueAnnexe)
            {
                if (pts.Extremum(x0, x1, true, prom) is { } pic) res.Add((pic.X, pic.Y, "pic", true, true));
            }
            else
            {
                if (pts.Extremum(x0, x1, true, prom) is { } mx) res.Add((mx.X, mx.Y, "max", false, true));
                if (pts.Extremum(x0, x1, false, prom) is { } mn) res.Add((mn.X, mn.Y, "min", false, true));
            }
        }
        var axe = AxeY(n);
        foreach (var m in ActiveSignals)
        {
            if (m == n || AxeY(m) != axe || Points(m) is not { } autre) continue;
            foreach (var p in PointsRemarquables.Entre(IntersectionsAvec(pts, autre), x0, x1)) res.Add((p.X, p.Y, $"∩ {NomSignal(m)}", true, true));
        }
        return res;
    }

    /// <summary>Déplace le curseur saisi selon la partie tenue ; avec l'aimant, le cale sur le point remarquable le plus proche.</summary>
    void DeplacerCurseur(Curseur c, Point pos, bool aimant)
    {
        if (Points(c.Noeud) is not { } pts) return;
        double nx; CibleAimant? cible = null;
        if (_partieSaisie == PartieCurseur.Horizontale)
        {
            // Ligne horizontale : on règle un niveau, le point glisse le long de la courbe jusqu'à lui (ou s'arrête au sommet).
            double niveau = YDe(c.Noeud, pos.Y);
            var r = pts.SuivreNiveau(c.X, niveau, ToData(pos).X, ToleranceNiveauPx * YParPixel(c.Noeud, pos.Y));
            nx = r.X;
            if (aimant)
            {
                var pr = Px(c.Noeud, r.X, r.Y);
                double best = RayonAimant;
                foreach (var k in Candidats(c.Noeud, pts, XDe(pr.X - 3 * RayonAimant), XDe(pr.X + 3 * RayonAimant), pos.Y).Where(k => k.Amplitude))
                {
                    double d = Math.Abs(Px(c.Noeud, k.X, k.Y).Y - pos.Y);
                    if (d <= best) { best = d; cible = new(c.Noeud, k.X, k.Y, k.Etiquette); }
                }
                // Niveau d'un autre curseur (même axe) : B à la hauteur de A, pour mesurer une période.
                foreach (var o in _cursors.Where(o => o != c && ActiveSignals.Contains(o.Noeud) && AxeY(o.Noeud) == AxeY(c.Noeud)))
                {
                    if (CurveAt(o.Noeud, o.X) is not { } yo) continue;
                    double d = Math.Abs(Px(c.Noeud, c.X, yo).Y - pos.Y);
                    if (d > best) continue;
                    var ro = pts.SuivreNiveau(c.X, yo, ToData(pos).X, ToleranceNiveauPx * YParPixel(c.Noeud, pos.Y));
                    if (ro.Sommet) continue;
                    best = d; cible = new(c.Noeud, ro.X, yo, o.Noeud == c.Noeud ? $"= niveau {o.Nom}" : $"= niveau {o.Nom} {NomSignal(o.Noeud)}");
                }
            }
        }
        else
        {
            nx = ClampToCurve(c.Noeud, ToData(pos).X);
            if (aimant)
            {
                bool point = _partieSaisie == PartieCurseur.Point;
                double rayon = point ? RayonAimantPoint : RayonAimant, best = rayon;
                foreach (var k in Candidats(c.Noeud, pts, XDe(pos.X - rayon), XDe(pos.X + rayon), pos.Y).Where(k => point || k.Temporel))
                {
                    var pk = Px(c.Noeud, k.X, k.Y);
                    double d = point ? Math.Sqrt(Math.Pow(pk.X - pos.X, 2) + Math.Pow(pk.Y - pos.Y, 2)) : Math.Abs(pk.X - pos.X);
                    if (d <= best) { best = d; cible = new(c.Noeud, k.X, k.Y, k.Etiquette); }
                }
            }
        }
        if (cible != null) nx = cible.X;
        if (nx != c.X || cible != _aimant) { c.X = nx; _aimant = cible; RafraichirCurseurs(); }
    }

    /// <summary>Petit cercle (et étiquette) sur le point visé par l'aimant.</summary>
    void DessinerAimant(ScottPlot.Plot p, Pane pane, Func<double, double> X, Func<string, ScottPlot.Color> ColorOf, Func<ScottPlot.IPlottable, ScottPlot.IPlottable> garder)
    {
        if (_aimant is not { } a || _dragCursor == null || !pane.Signaux.Contains(a.Noeud) || CurveAt(a.Noeud, a.X) is not { } y) return;
        var col = ColorOf(a.Noeud); var ay = AxeY(a.Noeud);
        var cercle = p.Add.Marker(X(a.X), y); cercle.Axes.YAxis = ay; cercle.Shape = ScottPlot.MarkerShape.OpenCircle; cercle.Size = 20; cercle.LineWidth = 2; cercle.Color = col; garder(cercle);
        var t = p.Add.Text(a.Etiquette, X(a.X), y); t.Axes.YAxis = ay; t.LabelFontSize = 10.5f; t.LabelFontColor = col; t.LabelBold = true;
        t.LabelBackgroundColor = p.DataBackground.Color.WithAlpha(0.85); t.LabelPadding = 2;
        // Près du haut ou du bord droit : l'étiquette passe dessous ou à gauche pour rester lisible.
        var lim = p.Axes.GetLimits(p.Axes.Bottom, ay);
        bool haut = y > lim.Bottom + 0.8 * (lim.Top - lim.Bottom), droite = X(a.X) > lim.Left + 0.85 * (lim.Right - lim.Left);
        t.LabelAlignment = (haut, droite) switch { (true, true) => ScottPlot.Alignment.UpperRight, (true, false) => ScottPlot.Alignment.UpperLeft, (false, true) => ScottPlot.Alignment.LowerRight, _ => ScottPlot.Alignment.LowerLeft };
        t.LabelOffsetX = droite ? -10 : 10; t.LabelOffsetY = haut ? 10 : -10;
        garder(t);
    }

    // Déphasage entre courbes : référence choisie (clic dans le tableau des curseurs), sinon la première courbe à curseur,
    // sinon V(IN) si elle est tracée, sinon la première courbe.
    string? _refDephasage;
    public string? ReferenceDephasage => _refDephasage;
    /// <summary>Textes du tableau des curseurs, ligne par ligne (tests).</summary>
    public IEnumerable<string> LignesTableauCurseurs => _readout.Child is Avalonia.Controls.Grid g
        ? g.Children.OfType<Avalonia.Controls.TextBlock>().GroupBy(Avalonia.Controls.Grid.GetRow).Select(r => string.Join(" | ", r.OrderBy(Avalonia.Controls.Grid.GetColumn).Select(t => t.Text)))
        : [];
    public void ChoisirReferenceDephasage(string noeud) { _refDephasage = noeud; RefreshPlot(keepLimits: true); }

    string RefDephasage(IReadOnlyList<string> courbes)
    {
        if (_refDephasage != null && courbes.Contains(_refDephasage)) return _refDephasage;
        if (_cursors.FirstOrDefault(c => courbes.Contains(c.Noeud)) is { } c0) return c0.Noeud;
        return courbes.Contains("IN") ? "IN" : courbes[0];
    }

    /// <summary>Période de la référence : écart A–B s'ils sont tous deux posés dessus, sinon période mesurée (régime établi).</summary>
    double? PeriodeReference(string noeud)
    {
        var mine = _cursors.Where(c => c.Noeud == noeud).ToList();
        if (mine.Count == 2 && Math.Abs(mine[1].X - mine[0].X) > 0) return Math.Abs(mine[1].X - mine[0].X);
        return CourbeAffichee(noeud) is { } c ? Dephasage.Periode(c.X, c.Y) : null;
    }
}
