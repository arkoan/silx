namespace Silx.Etude.Datasheet;

/// <summary>Minimisation de Nelder-Mead, déterministe (point de départ et pas fixés par l'appelant). Les bornes sont gérées par l'objectif.</summary>
public static class Optimiseur
{
    public static (double[] X, double F) NelderMead(Func<double[], double> f, double[] x0, double[] pas, int maxIter = 4000, double tol = 1e-14)
    {
        int n = x0.Length;
        var pts = new double[n + 1][]; var val = new double[n + 1];
        pts[0] = (double[])x0.Clone();
        for (int i = 0; i < n; i++) { pts[i + 1] = (double[])x0.Clone(); pts[i + 1][i] += pas[i]; }
        for (int i = 0; i <= n; i++) val[i] = f(pts[i]);
        for (int it = 0; it < maxIter; it++)
        {
            var ordre = Enumerable.Range(0, n + 1).OrderBy(i => val[i]).ToArray();
            pts = ordre.Select(i => pts[i]).ToArray(); val = ordre.Select(i => val[i]).ToArray();
            if (Math.Abs(val[n] - val[0]) <= tol * (1 + Math.Abs(val[0])) && it > 50) break;
            var c = new double[n];
            for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) c[j] += pts[i][j] / n;
            double[] P(double k) => Enumerable.Range(0, n).Select(j => c[j] + k * (pts[n][j] - c[j])).ToArray();
            var r = P(-1); double fr = f(r);
            if (fr < val[0]) { var e = P(-2); double fe = f(e); if (fe < fr) { pts[n] = e; val[n] = fe; } else { pts[n] = r; val[n] = fr; } }
            else if (fr < val[n - 1]) { pts[n] = r; val[n] = fr; }
            else
            {
                var k = fr < val[n] ? P(-0.5) : P(0.5); double fk = f(k);
                if (fk < Math.Min(fr, val[n])) { pts[n] = k; val[n] = fk; }
                else for (int i = 1; i <= n; i++) { for (int j = 0; j < n; j++) pts[i][j] = pts[0][j] + 0.5 * (pts[i][j] - pts[0][j]); val[i] = f(pts[i]); }
            }
        }
        int b = Array.IndexOf(val, val.Min());
        return (pts[b], val[b]);
    }
}
