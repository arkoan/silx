namespace Silx.App;

/// <summary>Passage d'une courbe par un niveau (ou d'une courbe par une autre) : abscisse interpolée, valeur, sens.</summary>
public readonly record struct Passage(double X, double Y, bool Montant);

/// <summary>
/// Points remarquables d'une courbe, pour l'aimant des curseurs (Cmd) : passages par un niveau (0 V, 0 dB, −3 dB…),
/// fronts d'un signal logique, extrema marqués, intersections avec une autre courbe, suivi d'un niveau le long de la courbe.
/// Tout se calcule sur les données complètes (jamais sur la courbe décimée du tracé) ; les passages sont mémorisés
/// par niveau, les extrema se cherchent à la demande grâce à des minima / maxima par blocs.
/// Les seuils (proéminence, tolérance) sont donnés en unités de la courbe : l'appelant les déduit des pixels,
/// ce qui fait suivre l'aimant au zoom.
/// </summary>
public sealed class PointsRemarquables
{
    const int Bloc = 256;
    public double[] X { get; }
    public double[] Y { get; }
    readonly double[] _minBloc, _maxBloc;
    readonly Dictionary<double, Passage[]> _passages = new();

    /// <summary>Signal logique : presque tous les points près de l'un des deux niveaux extrêmes, au moins une transition.</summary>
    public bool Logique { get; }
    public double Bas { get; }
    public double Haut { get; }

    public PointsRemarquables(double[] xs, double[] ys)
    {
        if (xs.Length != ys.Length) throw new ArgumentException("Autant d'abscisses que de valeurs.");
        X = xs; Y = ys;
        int nb = (ys.Length + Bloc - 1) / Bloc;
        _minBloc = new double[nb]; _maxBloc = new double[nb];
        for (int b = 0; b < nb; b++)
        {
            double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
            for (int i = b * Bloc, fin = Math.Min(ys.Length, (b + 1) * Bloc); i < fin; i++) { lo = Math.Min(lo, ys[i]); hi = Math.Max(hi, ys[i]); }
            _minBloc[b] = lo; _maxBloc[b] = hi;
        }
        if (ys.Length < 4) return;
        Bas = _minBloc.Min(); Haut = _maxBloc.Max();
        double ex = Haut - Bas;
        if (!(ex > 1e-9 * Math.Max(1, Math.Abs(Haut)))) return;
        int pres = 0, transitions = 0; bool? hautPrec = null;
        foreach (var y in ys)
        {
            bool bas = y - Bas < 0.15 * ex, haut = Haut - y < 0.15 * ex;
            if (bas || haut) pres++;
            if (bas || haut) { if (hautPrec is { } hp && hp != haut) transitions++; hautPrec = haut; }
        }
        Logique = pres >= 0.9 * ys.Length && transitions >= 1;
    }

    /// <summary>Premier indice dont l'abscisse est ≥ x.</summary>
    public int Indice(double x)
    {
        int i = Array.BinarySearch(X, x);
        return i >= 0 ? i : ~i;
    }

    /// <summary>Dernier indice dont l'abscisse est ≤ x (−1 si aucun).</summary>
    public int Dernier(double x)
    {
        int i = Array.BinarySearch(X, x);
        return i >= 0 ? i : ~i - 1;
    }

    /// <summary>Valeur interpolée (linéaire) en x, bornée aux extrémités.</summary>
    public double ValeurEn(double x)
    {
        if (x <= X[0]) return Y[0];
        if (x >= X[^1]) return Y[^1];
        int i = Indice(x); if (X[i] == x) return Y[i];
        double t = (x - X[i - 1]) / (X[i] - X[i - 1]);
        return Y[i - 1] + t * (Y[i] - Y[i - 1]);
    }

    /// <summary>Tous les passages par le niveau (mémorisés). Un palier exactement au niveau compte pour un passage, en son milieu.</summary>
    public IReadOnlyList<Passage> Passages(double niveau)
    {
        if (_passages.TryGetValue(niveau, out var p)) return p;
        return _passages[niveau] = Croisements(X, i => Y[i] - niveau, i => Y[i]).ToArray();
    }

    /// <summary>Fronts d'un signal logique : passages à mi-excursion (aucun si le signal n'est pas logique).</summary>
    public IReadOnlyList<Passage> Fronts => Logique ? Passages((Bas + Haut) / 2) : [];

    /// <summary>Intersections avec une autre courbe (interpolée sur les abscisses de celle-ci, dans le domaine commun).</summary>
    public Passage[] Intersections(PointsRemarquables autre)
    {
        if (X.Length < 2 || autre.X.Length < 2) return [];
        bool memesX = ReferenceEquals(X, autre.X) || (X.Length == autre.X.Length && X.AsSpan().SequenceEqual(autre.X));
        if (memesX) return Croisements(X, i => Y[i] - autre.Y[i], i => Y[i]).ToArray();
        double lo = Math.Max(X[0], autre.X[0]), hi = Math.Min(X[^1], autre.X[^1]);
        if (!(hi > lo)) return [];
        int i0 = Indice(lo), i1 = Dernier(hi);
        if (i1 <= i0) return [];
        var xs = X[i0..(i1 + 1)];
        var d = new double[xs.Length];
        for (int k = 0; k < xs.Length; k++) d[k] = Y[i0 + k] - autre.ValeurEn(xs[k]);
        return Croisements(xs, k => d[k], k => Y[i0 + k]).ToArray();
    }

    /// <summary>Passages par zéro de f (changements de signe), interpolés ; valeur de la courbe g au point.</summary>
    static IEnumerable<Passage> Croisements(double[] xs, Func<int, double> f, Func<int, double> g)
    {
        int dernier = -1; double sDernier = 0;   // dernier point non nul
        for (int i = 0; i < xs.Length; i++)
        {
            double v = f(i);
            if (v == 0 || double.IsNaN(v)) continue;
            if (dernier >= 0 && Math.Sign(v) != Math.Sign(sDernier))
            {
                double x, y;
                if (dernier == i - 1)
                {
                    double t = sDernier / (sDernier - v);
                    x = xs[dernier] + t * (xs[i] - xs[dernier]); y = g(dernier) + t * (g(i) - g(dernier));
                }
                else { int m = (dernier + i) / 2; x = (xs[dernier + 1] + xs[i - 1]) / 2; y = g(m); }
                yield return new Passage(x, y, v > 0);
            }
            dernier = i; sDernier = v;
        }
    }

    /// <summary>Passages dont l'abscisse est dans [x0, x1].</summary>
    public static IEnumerable<Passage> Entre(IReadOnlyList<Passage> ps, double x0, double x1)
    {
        int lo = 0, hi = ps.Count;
        while (lo < hi) { int m = (lo + hi) / 2; if (ps[m].X < x0) lo = m + 1; else hi = m; }
        for (int i = lo; i < ps.Count && ps[i].X <= x1; i++) yield return ps[i];
    }

    /// <summary>Indice du maximum (ou minimum) de Y sur [i0, i1], via les blocs.</summary>
    int ArgExtremum(int i0, int i1, bool max)
    {
        int best = i0; double bv = Y[i0];
        bool Mieux(double v) => max ? v > bv : v < bv;
        int i = i0;
        while (i <= i1)
        {
            int b = i / Bloc;
            if (i % Bloc == 0 && (b + 1) * Bloc - 1 <= i1)
            {
                if (Mieux(max ? _maxBloc[b] : _minBloc[b]))
                    for (int k = i; k < i + Bloc; k++) if (Mieux(Y[k])) { bv = Y[k]; best = k; }
                i += Bloc;
            }
            else { if (Mieux(Y[i])) { bv = Y[i]; best = i; } i++; }
        }
        return best;
    }

    /// <summary>
    /// Extremum marqué dont l'abscisse est dans [x0, x1] : le plus haut (ou plus bas) point de l'intervalle, retenu
    /// seulement si, de part et d'autre, la courbe s'en écarte d'au moins <paramref name="proeminence"/> avant de le
    /// dépasser (ou atteint le bout des données). Le bruit ne donne rien ; une pente qui sort de l'intervalle mène au sommet
    /// voisin. Un plateau rend son milieu.
    /// </summary>
    public Passage? Extremum(double x0, double x1, bool max, double proeminence)
    {
        if (Y.Length < 3 || x1 < X[0] || x0 > X[^1]) return null;
        int i0 = Indice(x0), i1 = Dernier(x1);
        if (i1 < i0) return null;
        int k = ArgExtremum(i0, i1, max);
        double s = max ? 1 : -1;
        // Sur un bord de l'intervalle, la courbe monte encore au-dehors : on grimpe jusqu'au sommet voisin
        // (spectre à raies espacées, peu de points). L'appelant juge ensuite la distance au pointeur.
        // Les bosses du bruit plus petites que la proéminence ne l'arrêtent pas.
        int Grimper(int depart, int pas)
        {
            int best = depart;
            for (int j = depart + pas; j >= 0 && j < Y.Length; j += pas)
            {
                if (s * (Y[j] - Y[best]) > 0) best = j;
                else if (s * (Y[best] - Y[j]) >= proeminence) break;
            }
            return best;
        }
        // Bord à moins d'une proéminence du maximum trouvé : ce n'est pas un vrai sommet intérieur, on poursuit dehors.
        if (i1 < Y.Length - 1 && s * (Y[k] - Y[i1]) < proeminence && Grimper(i1, 1) is int dr && s * (Y[dr] - Y[k]) > 0) k = dr;
        else if (i0 > 0 && s * (Y[k] - Y[i0]) < proeminence && Grimper(i0, -1) is int ga && s * (Y[ga] - Y[k]) > 0) k = ga;
        double yk = Y[k];
        // Plateau : on prend son milieu.
        int a = k, b = k;
        while (a > 0 && Y[a - 1] == yk) a--;
        while (b < Y.Length - 1 && Y[b + 1] == yk) b++;
        bool Cote(int depart, int pas)
        {
            for (int j = depart; j >= 0 && j < Y.Length; j += pas)
            {
                double d = s * (yk - Y[j]);
                if (d < 0) return false;          // dépassé : pente ou extremum plus loin
                if (d >= proeminence) return true;
            }
            return true;                          // bout des données
        }
        if (!Cote(a - 1, -1) || !Cote(b + 1, 1)) return null;
        int m = (a + b) / 2;   // milieu du plateau
        double xm = a == b ? X[k] : (X[a] + X[b]) / 2;
        return new Passage(xm, Y[m], max);
    }

    /// <summary>
    /// Suivi d'un niveau : en partant du curseur (xCurseur), on longe la courbe de chaque côté jusqu'au premier passage par
    /// le niveau ; un sommet (ou un creux) qui n'atteint pas le niveau arrête la marche, le point y reste. Parmi les deux
    /// côtés, on garde un passage plutôt qu'un sommet, le plus proche du pointeur (xPointeur) en abscisse ; entre deux
    /// sommets, le plus proche du niveau. La tolérance ignore les petites bosses du bruit.
    /// </summary>
    public (double X, double Y, bool Sommet) SuivreNiveau(double xCurseur, double niveau, double xPointeur, double tolerance)
    {
        int n = Y.Length;
        double y0 = ValeurEn(xCurseur);
        if (y0 == niveau) return (xCurseur, y0, false);
        double s = niveau > y0 ? 1 : -1;   // monter ou descendre
        (double X, double Y, bool Sommet) Marche(int pas)
        {
            double prevX = xCurseur, prevY = y0;
            int best = -1; double bestV = s * y0;
            for (int j = pas > 0 ? Indice(xCurseur) : Indice(xCurseur) - 1; j >= 0 && j < n; j += pas)
            {
                if (X[j] == xCurseur) { prevX = X[j]; prevY = Y[j]; continue; }
                double v = Y[j];
                if (s * (v - niveau) >= 0)
                {
                    double t = (niveau - prevY) / (v - prevY);
                    return (prevX + t * (X[j] - prevX), niveau, false);
                }
                if (s * v > bestV) { bestV = s * v; best = j; }
                else if (bestV - s * v > tolerance) break;   // redescend franchement : sommet atteint
                prevX = X[j]; prevY = v;
            }
            return best < 0 ? (xCurseur, y0, true) : (X[best], Y[best], true);
        }
        var g = Marche(-1); var d = Marche(1);
        if (g.Sommet != d.Sommet) return g.Sommet ? d : g;
        if (!g.Sommet) return Math.Abs(g.X - xPointeur) <= Math.Abs(d.X - xPointeur) ? g : d;
        return s * g.Y >= s * d.Y ? g : d;
    }
}
