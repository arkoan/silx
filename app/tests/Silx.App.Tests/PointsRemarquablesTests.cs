using Silx.App;
using Xunit;

namespace Silx.App.Tests;

/// <summary>Moteur de l'aimant des curseurs : calculs sur les données complètes.</summary>
public class PointsRemarquablesTests
{
    static (double[] X, double[] Y) Sinus(int n, double f, double t1, double bruit = 0, int graine = 1)
    {
        var r = new Random(graine);
        var x = new double[n]; var y = new double[n];
        for (int i = 0; i < n; i++) { x[i] = t1 * i / (n - 1); y[i] = Math.Sin(2 * Math.PI * f * x[i]) + bruit * (r.NextDouble() - 0.5); }
        return (x, y);
    }

    [Fact]
    public void Passages_par_zero_d_un_sinus()
    {
        var (x, y) = Sinus(10_001, 1000, 3e-3);   // 3 périodes
        var p = new PointsRemarquables(x, y);
        var z = p.Passages(0);
        // 0 compte (point exactement nul au départ, pas de signe avant) : passages à 0,5 ; 1 ; 1,5 ; 2 ; 2,5 ms (+ 3 ms en bout ?)
        Assert.Contains(z, q => Math.Abs(q.X - 0.5e-3) < 1e-7 && !q.Montant);
        Assert.Contains(z, q => Math.Abs(q.X - 1e-3) < 1e-7 && q.Montant);
        Assert.InRange(z.Count, 5, 6);
        Assert.False(p.Logique);
        Assert.Equal([1e-3, 2e-3], PointsRemarquables.Entre(z, 0.9e-3, 2.1e-3).Where(q => q.Montant).Select(q => Math.Round(q.X, 7)));
    }

    [Fact]
    public void Extremum_marque_et_pas_sur_une_pente()
    {
        var (x, y) = Sinus(100_001, 1000, 2e-3, bruit: 0.01);
        var p = new PointsRemarquables(x, y);
        // Fenêtre autour de la crête à 0,25 ms (même étroite, la crête est marquée : la courbe redescend plus loin).
        var m = p.Extremum(0.24e-3, 0.26e-3, max: true, proeminence: 0.05);
        Assert.NotNull(m);
        Assert.Equal(0.25e-3, m!.Value.X, 0.02e-3);
        Assert.Equal(1, m.Value.Y, 0.02);
        // En pleine pente (vers 0,5 ms), le maximum de la fenêtre est sur son bord : on grimpe jusqu'à la crête voisine
        // (0,25 ms), que l'appelant écarte si elle est trop loin du pointeur.
        Assert.Equal(0.25e-3, p.Extremum(0.45e-3, 0.55e-3, max: true, proeminence: 0.05)!.Value.X, 0.02e-3);
        // Un bruit plat ne donne rien.
        var plat = new PointsRemarquables(x, x.Select((_, i) => 0.001 * Math.Sin(i * 1.7)).ToArray());
        Assert.Null(plat.Extremum(0.4e-3, 0.6e-3, max: true, proeminence: 0.05));
        var mn = p.Extremum(0.70e-3, 0.80e-3, max: false, proeminence: 0.05);
        Assert.Equal(0.75e-3, mn!.Value.X, 0.02e-3);
    }

    [Fact]
    public void Intersections_de_deux_courbes_meme_grille_et_grilles_differentes()
    {
        var x = Enumerable.Range(0, 1001).Select(i => i / 1000.0).ToArray();
        var a = new PointsRemarquables(x, x.Select(t => t).ToArray());            // rampe
        var b = new PointsRemarquables(x, x.Select(_ => 0.3).ToArray());          // constante
        var i1 = a.Intersections(b);
        Assert.Single(i1); Assert.Equal(0.3, i1[0].X, 1e-9); Assert.Equal(0.3, i1[0].Y, 1e-9);
        var x2 = Enumerable.Range(0, 77).Select(i => i / 76.0).ToArray();
        var c = new PointsRemarquables(x2, x2.Select(t => 1 - t).ToArray());
        var i2 = a.Intersections(c);
        Assert.Single(i2); Assert.Equal(0.5, i2[0].X, 1e-6);
    }

    [Fact]
    public void Fronts_d_un_signal_logique()
    {
        // Horloge 0 / 3,3 V à 1 kHz, fronts de 1 µs, 1 ms de simulation.
        var x = Enumerable.Range(0, 20_001).Select(i => i * 1e-3 / 20_000).ToArray();
        var y = x.Select(t => { double ph = t % 1e-3; return ph < 0.5e-3 ? Math.Min(3.3, ph / 1e-6 * 3.3) : Math.Max(0, 3.3 - (ph - 0.5e-3) / 1e-6 * 3.3); }).ToArray();
        var p = new PointsRemarquables(x, y);
        Assert.True(p.Logique);
        var f = p.Fronts;
        Assert.Contains(f, q => !q.Montant && Math.Abs(q.X - 0.5005e-3) < 1e-7);
        Assert.Contains(f, q => q.Montant && Math.Abs(q.X - 0.5e-6) < 1e-7);
        Assert.Empty(new PointsRemarquables(Sinus(1000, 1000, 1e-3).X, Sinus(1000, 1000, 1e-3).Y).Fronts);
    }

    [Fact]
    public void Suivre_un_niveau_le_long_de_la_courbe()
    {
        var (x, y) = Sinus(10_001, 1000, 2e-3, bruit: 0.002);
        var p = new PointsRemarquables(x, y);
        // Curseur à 0,1 ms (≈ 0,59), on monte le niveau à 0,9 : le point glisse vers la crête, du côté du pointeur.
        var r = p.SuivreNiveau(0.1e-3, 0.9, 0.1e-3, 0.01);
        Assert.False(r.Sommet); Assert.Equal(0.9, r.Y, 1e-9);
        Assert.InRange(r.X, 0.1e-3, 0.25e-3);
        Assert.Equal(Math.Asin(0.9) / (2 * Math.PI * 1000), r.X, 3e-6);
        // Niveau au-dessus de la crête : le point s'arrête sur le sommet.
        var s = p.SuivreNiveau(0.1e-3, 1.5, 0.1e-3, 0.01);
        Assert.True(s.Sommet); Assert.Equal(0.25e-3, s.X, 0.01e-3);
        // Depuis la crête, on redescend à 0 : deux passages, on garde celui du côté du pointeur.
        Assert.Equal(0.5e-3, p.SuivreNiveau(0.25e-3, 0, 0.4e-3, 0.01).X, 0.01e-3);
        Assert.Equal(0, p.SuivreNiveau(0.25e-3, 0, 0.05e-3, 0.01).X, 0.01e-3);
    }

    [Fact]
    public void Un_million_de_points_reste_rapide()
    {
        var (x, y) = Sinus(1_000_000, 1000, 10e-3, bruit: 0.01);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var p = new PointsRemarquables(x, y);
        _ = p.Passages(0);
        for (int k = 0; k < 100; k++) _ = p.Extremum(k * 1e-4, k * 1e-4 + 2e-4, true, 0.05);
        Assert.True(sw.ElapsedMilliseconds < 2000, $"{sw.ElapsedMilliseconds} ms");
    }
}
