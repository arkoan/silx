using Avalonia.LogicalTree;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Silx.App;
using Xunit;

namespace Silx.App.Tests;

/// <summary>Déphasage entre deux signaux : calcul, tableau des curseurs, bandeau des mesures, Bode ; suppression d'un curseur.</summary>
public class DephasageTests
{
    static (double[] T, double[] V) Sinus(double f, double phiDeg, double duree, int n, double bruit = 0, double h3 = 0, int graine = 1)
    {
        var r = new Random(graine);
        var t = Enumerable.Range(0, n).Select(i => duree * i / (n - 1)).ToArray();
        var v = t.Select(x => Math.Sin(2 * Math.PI * f * x + phiDeg * Math.PI / 180) + h3 * Math.Sin(3 * 2 * Math.PI * f * x) + bruit * (r.NextDouble() - 0.5)).ToArray();
        return (t, v);
    }

    [Fact]
    public void Ramener_et_ecart()
    {
        Assert.Equal(-90, Dephasage.Ramener(270), 9);
        Assert.Equal(180, Dephasage.Ramener(-180), 9);
        Assert.Equal(-90, Dephasage.DepuisEcart(0.25e-3, 1e-3), 9);   // retard d'un quart de période
        Assert.Equal(90, Dephasage.DepuisEcart(-0.25e-3, 1e-3), 9);
    }

    [Fact]
    public void Automatique_sinus_en_retard_de_90_degres_meme_bruite_et_distordu()
    {
        var (t, vr) = Sinus(1000, 0, 10e-3, 20_001);
        var (t2, v) = Sinus(1000, -90, 10e-3, 17_003, bruit: 0.2, h3: 0.3);   // autre grille, bruit et 3e harmonique
        var d = Dephasage.Automatique(t, vr, t2, v);
        Assert.NotNull(d);
        Assert.Equal(-90, d!.Value.Phi, 1.0);
        Assert.Equal(0.25e-3, d.Value.Dt, 0.005e-3);
        Assert.Equal(1e-3, d.Value.T, 1e-7);
        // Fréquence différente : pas de déphasage.
        var (t3, v3) = Sinus(1100, 0, 10e-3, 20_001);
        Assert.Null(Dephasage.Automatique(t, vr, t3, v3));
    }

    static async Task<MainWindow> Ouvrir(bool bode)
    {
        var w = new MainWindow { Width = 1440, Height = 900 }; w.Show();
        if (bode) w.SelectBanc(w.EtudeCourante.Bancs[1]);
        else w.EtudeCourante.Bancs[0].Calque.Components.Single(c => c.Ref == "V1").Value = "SIN(0 1 1000 0)";
        await w.SimulateAsync();
        w.SetModeTest(false);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs(); w.CaptureRenderedFrame();
        return w;
    }

    static Point Ecran(MainWindow w, double x, double y, bool bode)
    {
        Avalonia.Threading.Dispatcher.UIThread.RunJobs(); w.CaptureRenderedFrame();
        var plot = w.PlotControl;
        var px = plot.Plot.GetPixel(new ScottPlot.Coordinates(bode ? Math.Log10(x) : x, y));
        return plot.TranslatePoint(new Point(px.X / plot.DisplayScale, px.Y / plot.DisplayScale), w)!.Value;
    }

    static void Clic(MainWindow w, Point p) { w.MouseDown(p, MouseButton.Left); w.MouseUp(p, MouseButton.Left); Avalonia.Threading.Dispatcher.UIThread.RunJobs(); }

    static void Shot(MainWindow w, string name)
    {
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var frame = w.CaptureRenderedFrame();
        if (Environment.GetEnvironmentVariable("SILX_SHOT_DIR") is { } dir) frame!.Save(Path.Combine(dir, name));
    }

    /// <summary>RC (fc ≈ 159 Hz) attaqué par un sinus 1 kHz : V(OUT) est en retard de atan(1000/159) ≈ 81°.</summary>
    [AvaloniaFact]
    public async Task Sinus_sur_RC_tableau_et_bandeau_donnent_le_dephasage()
    {
        var w = await Ouvrir(false);
        double attendu = -Math.Atan(1000 / 159.15) * 180 / Math.PI;
        // Bandeau : mesure automatique sur V(OUT), référence V(IN).
        var txt = w.BandeauMesures.GetLogicalDescendants().OfType<Avalonia.Controls.TextBlock>().Select(t => t.Text ?? "").Single(t => t.StartsWith("φ/V(IN)"));
        var phi = double.Parse(txt.Split(' ')[1].TrimEnd('°'), System.Globalization.CultureInfo.GetCultureInfo("fr-FR"));
        Assert.Equal(attendu, phi, 1.5);
        // Curseurs : A sur V(IN) (référence, posé d'abord) au passage montant à 8 ms, A sur V(OUT) à son passage montant.
        w.SetCursorMode(true); Clic(w, Ecran(w, 8.25, 1.0, false)); Clic(w, Ecran(w, 8.5, 0.12, false)); w.SetCursorMode(false);
        Assert.Equal(["IN", "OUT"], w.Curseurs.Select(c => c.Noeud));
        w.Curseurs[0].X = 8e-3; w.Curseurs[1].X = 8e-3 - attendu / 360 * 1e-3;
        w.ChoisirReferenceDephasage("IN");
        var ligne = w.LignesTableauCurseurs.Single(l => l.Contains("V(OUT) / V(IN)"));
        Assert.Contains($"{attendu:+0.0;-0.0}°".Replace('.', ','), ligne);
        Shot(w, "97-dephasage-curseurs.png");
        // La référence change par clic : V(OUT) devient la référence, le signe s'inverse.
        w.ChoisirReferenceDephasage("OUT");
        var inverse = w.LignesTableauCurseurs.Single(l => l.Contains("V(IN) / V(OUT)"));
        Assert.Equal(-attendu, double.Parse(inverse.Split(" | ")[2].TrimEnd('°'), System.Globalization.CultureInfo.GetCultureInfo("fr-FR")), 0.5);   // période de V(OUT), à 0,1 % près
    }

    /// <summary>Bode du RC : écart de phase V(OUT) − V(IN) à la fréquence du curseur de référence (≈ −45° à fc).</summary>
    [AvaloniaFact]
    public async Task Bode_ecart_de_phase_entre_courbes()
    {
        var w = await Ouvrir(true);
        w.SetCursorMode(true); Clic(w, Ecran(w, 1000, 0.5, true)); Clic(w, Ecran(w, 3000, -30, true)); w.SetCursorMode(false);
        Assert.Equal(["IN", "OUT"], w.Curseurs.Select(c => c.Noeud));
        w.Curseurs[0].X = 160.8;
        w.ChoisirReferenceDephasage("IN");
        var ligne = w.LignesTableauCurseurs.Single(l => l.Contains("|V(OUT)| / |V(IN)|") || l.Contains("V(OUT) / V(IN)"));
        var dphi = double.Parse(ligne.Split(" | ").Last().TrimEnd('°'), System.Globalization.CultureInfo.GetCultureInfo("fr-FR"));
        Assert.Equal(-45, dphi, 1.5);
    }

    /// <summary>Double-clic sur le point d'un curseur : il disparaît.</summary>
    [AvaloniaFact]
    public async Task Double_clic_sur_le_point_supprime_le_curseur()
    {
        var w = await Ouvrir(false);
        // Curseur posé par la touche A (pas de clic : un clic juste avant compterait dans le double-clic).
        var plot = w.PlotControl;
        w.PoserCurseur('A', w.TranslatePoint(Ecran(w, 3.0, 0.0, false), plot)!.Value);
        var a = Assert.Single(w.Curseurs);
        var y = Math.Sin(2 * Math.PI * a.X * 1e3);
        var p = Ecran(w, a.X * 1e3, y, false);
        w.MouseMove(p);
        w.MouseDown(p, MouseButton.Left); w.MouseUp(p, MouseButton.Left);
        Assert.Single(w.Curseurs);   // un simple clic ne supprime rien
        w.MouseDown(p, MouseButton.Left); w.MouseUp(p, MouseButton.Left);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Empty(w.Curseurs);
    }
}
