using Avalonia.Headless.XUnit;
using Silx.Etude;
using Silx.Etude.Datasheet;
using Xunit;
namespace Silx.App.Tests;

/// <summary>Lecture de courbes sur une figure : conversion pixels → valeurs (axes linéaires et logarithmiques), fenêtre, intégration à la fiche et au modèle.</summary>
public class NumerisationTests
{
    // Figure fictive : x = Ic de 10 µA (pixel 100) à 1 A (pixel 600), log ; y = hFE de 0 (pixel 500) à 300 (pixel 50), linéaire.
    static readonly Numeriseur N = new(new(100, 1e-5), new(600, 1), new(500, 0), new(50, 300), logX: true);
    static double PixX(double ic) => 100 + 500 * Math.Log10(ic / 1e-5) / 5;
    static double PixY(double h) => 500 - 450 * h / 300;

    [Fact]
    public void Les_pixels_sont_convertis_avec_des_axes_lineaires_et_logarithmiques()
    {
        Assert.Equal(1e-3, N.VersX(300), 12);            // 2 décades sur 5
        Assert.Equal(150, N.VersY(275), 9);              // milieu de l'axe y
        Assert.Equal(1e-5, N.VersX(100), 15);
        var p = N.Point(PixX(0.01), PixY(200));
        Assert.Equal(0.01, p.X, 9); Assert.Equal(200, p.Y, 6);
    }

    [Fact]
    public void Des_reperes_incoherents_sont_refuses()
    {
        Assert.Throws<ErreurDatasheet>(() => new Numeriseur(new(100, 1), new(102, 10), new(0, 0), new(100, 1)));            // repères trop proches
        Assert.Throws<ErreurDatasheet>(() => new Numeriseur(new(100, 0), new(600, 1), new(0, 0), new(100, 1), logX: true)); // log avec zéro
        Assert.Throws<ErreurDatasheet>(() => new Numeriseur(new(100, 5), new(600, 5), new(0, 0), new(100, 1)));             // même valeur
    }

    [Fact]
    public void Une_courbe_numerisee_devient_des_valeurs_lues_sur_figure_avec_une_validation_limitee()
    {
        var pts = new[] { 1e-5, 3e-5, 1e-4, 3e-4, 1e-3, 3e-3, 0.01, 0.03, 0.1, 0.3 }.Select(i => (PixX(i), PixY(150)));
        var c = N.Courbe("hFE", "Ic", pts, "Fig. 3", 4, new() { ["Vce"] = 5 });
        Assert.Equal(10, c.Points.Count);
        Assert.True(c.AbscisseLog);
        var v = c.Aplatir().ToList();
        Assert.Equal(10, v.Count);
        Assert.Equal(CourbeDatasheet.PointsValides, v.Count(x => x.EnValidation));
        Assert.All(v, x => { Assert.True(x.LueSurFigure); Assert.Equal(5, x.Condition("Vce", 0)); Assert.InRange(x.Typ!.Value, 149.9, 150.1); });
    }

    [AvaloniaFact]
    public async Task Une_courbe_hFE_lue_dans_la_fenetre_se_retrouve_dans_le_modele_genere()
    {
        var w = new MainWindow { Width = 1440, Height = 900 }; w.Show();
        var f = w.OuvrirModeleDatasheet();
        f.ChoisirFamille(FamilleComposant.Bipolaire, Polarite.N);
        f.NommerComposant("UI-Q", "uiq.pdf");
        double Hfe(double ic) => ExtracteurBjt.Hfe(ic, 5, 1e-14, 250, 0.3, 3e-14, 1.5, 80, 25).Hfe;
        f.Remplir("Vbe", "Ic=1m Vce=5", null, ExtracteurBjt.Hfe(1e-3, 5, 1e-14, 250, 0.3, 3e-14, 1.5, 80, 25).Vbe.ToString("G6", System.Globalization.CultureInfo.InvariantCulture), null, "3");

        // Figure fictive hFE(Ic) : y de 0 (pixel 500) à 300 (pixel 50), x log de 10 µA (100) à 1 A (600).
        var n = f.OuvrirNumerisation();
        n.Configurer("hFE", "Ic", "Vce=5", logX: true, figure: "Fig. 3", page: "4");
        n.PoserRepere(FenetreNumerisation.Mode.X1, 100, "10u"); n.PoserRepere(FenetreNumerisation.Mode.X2, 600, "1");
        n.PoserRepere(FenetreNumerisation.Mode.Y1, 500, "0"); n.PoserRepere(FenetreNumerisation.Mode.Y2, 50, "300");
        n.ChoisirMode(FenetreNumerisation.Mode.Points);
        foreach (var ic in new[] { 1e-5, 1e-4, 1e-3, 1e-2, 0.1, 0.5 }) n.Cliquer(PixX(ic), PixY(Hfe(ic)));
        Assert.Equal(6, n.Points.Count);
        Assert.Contains("hFE", n.Table.Text);
        Assert.True(n.AjouterBouton.IsEnabled);
        n.AjouterALaFiche();
        Assert.Single(f.Courbes);
        Assert.Empty(n.Points);
        n.Close();

        await f.GenererAsync();
        Assert.NotNull(f.Resultat);
        Assert.Equal(FamilleComposant.Bipolaire, f.Resultat!.Fiche.Famille);
        Assert.Contains(".model UI_Q NPN(", f.Resultat.Texte);
        Assert.InRange(f.Resultat.Parametres.Single(p => p.Nom == "Bf").Valeur, 180, 330);   // la lecture des pixels (±1 px) rend la valeur approximative
        Assert.Contains(f.Resultat.Remarques, r => r.Message.Contains("lue sur figure"));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        f.EnregistrerModele();
        Assert.Contains(w.Bibliotheque.Definitions, d => d.Nom == "UI_Q" && d.Type == TypeModele.Npn);
        Assert.Equal("Bipolaire NPN", MainWindow.Categorie(w.Bibliotheque.Definitions.Single(d => d.Nom == "UI_Q")));
    }

    [AvaloniaFact]
    public void La_fenetre_refuse_une_courbe_sans_reperes_ou_avec_un_seul_point()
    {
        var n = new FenetreNumerisation(FamilleComposant.Bipolaire, _ => Assert.Fail("ne doit rien ajouter"));
        n.Show();
        n.Configurer("hFE", "Ic");
        n.AjouterALaFiche();
        Assert.Contains("repères", n.Etat.Text);
        n.PoserRepere(FenetreNumerisation.Mode.X1, 100, "1m"); n.PoserRepere(FenetreNumerisation.Mode.X2, 400, "100m");
        n.PoserRepere(FenetreNumerisation.Mode.Y1, 400, "0"); n.PoserRepere(FenetreNumerisation.Mode.Y2, 100, "300");
        n.ChoisirMode(FenetreNumerisation.Mode.Points); n.Cliquer(200, 200);
        n.AjouterALaFiche();
        Assert.Contains("deux points", n.Etat.Text);
    }

    [AvaloniaFact]
    public async Task Les_familles_MOSFET_et_JFET_se_generent_depuis_la_fenetre()
    {
        var w = new MainWindow { Width = 1440, Height = 900 }; w.Show();
        var f = w.OuvrirModeleDatasheet();
        f.ChoisirFamille(FamilleComposant.Jfet, Polarite.N);
        f.NommerComposant("UI-J", "uij.pdf");
        f.Remplir("Idss", "Vds=15", null, "5m", null, "2");
        f.Remplir("Vgsoff", "Vds=15 Id=10n", null, "2.2", null, "2");
        f.Remplir("gos", "Vds=15", null, "20u", null, "2");
        await f.GenererAsync();
        Assert.NotNull(f.Resultat);
        Assert.Contains("NJF", f.Resultat!.Texte);
        f.EnregistrerModele();
        Assert.Contains(w.Bibliotheque.Definitions, d => d.Nom == "UI_J" && d.Type == TypeModele.Njf);
        Assert.Equal("JFET", MainWindow.Categorie(w.Bibliotheque.Definitions.Single(d => d.Nom == "UI_J")));

        var g = w.OuvrirModeleDatasheet();
        g.ChoisirFamille(FamilleComposant.Mosfet, Polarite.N);
        g.NommerComposant("UI-M", "uim.pdf");
        g.Remplir("Vth", "Id=250u", null, "2.5", null, "2");
        g.Remplir("gfs", "Vds=10 Id=5", null, "6", null, "2");
        g.Remplir("Rds", "Vgs=10 Id=5", null, "0.05", null, "2");
        await g.GenererAsync();
        Assert.NotNull(g.Resultat);
        g.EnregistrerModele();
        Assert.Contains(w.Bibliotheque.Definitions, d => d.Nom == "UI_M" && d.Type == TypeModele.SousCircuit);
        Assert.Equal("MOSFET canal N", MainWindow.Categorie(w.Bibliotheque.Definitions.Single(d => d.Nom == "UI_M")));
    }
}
