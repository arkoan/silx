using Silx.Core.Simulation;
using Silx.Etude;
using Silx.Etude.Datasheet;
using Xunit;
namespace Silx.App.Tests;

/// <summary>MOSFET et JFET : fiches fabriquées en simulant un modèle de référence, puis on vérifie qu'on le retrouve.</summary>
public class MosfetJfetTests
{
    static ParametreModele P(string n, double v) => new(n, v, OrigineParametre.Calibre, "");
    static NgspiceRunner Runner => GenerateurDiode.RunnerParDefaut();
    static ValeurDatasheet V(string g, double valeur, params (string, double)[] cond)
    {
        var v = new ValeurDatasheet { Grandeur = g, Typ = valeur, Page = 5, Citation = g };
        foreach (var (k, x) in cond) v.Conditions[k] = x;
        return v;
    }

    // ---- MOSFET de puissance de référence (type IRF540 simplifié) ----
    static readonly List<ParametreModele> RefM =
    [
        P("Vto", 3.0), P("Kp", 12), P("Lambda", 0.02), P("Rd", 0.03), P("Cgs", 900e-12), P("Cgd", 90e-12),
        P("D_Is", 2e-12), P("D_N", 1.1), P("D_Rs", 0.02), P("D_Cjo", 800e-12), P("D_Vj", 0.7), P("D_M", 0.5),
    ];

    static async Task<FicheDatasheet> FicheMos(Polarite pol = Polarite.N)
    {
        var r = Runner; string m = BancsMosfet.Modele(RefM, pol);
        var f = new FicheDatasheet { Composant = "TMOS", Famille = FamilleComposant.Mosfet, Polarite = pol, Source = { Document = "essai" } };
        f.Valeurs.Add(V("Vth", await BancsMosfet.VthAsync(r, m, pol, 25, 250e-6, default), ("Id", 250e-6)));
        f.Valeurs.Add(V("Rds", await BancsMosfet.RdsAsync(r, m, pol, 25, 10, 20, default), ("Vgs", 10), ("Id", 20)));
        var (g, _) = await BancsMosfet.TransconductanceAsync(r, m, pol, 25, 15, 10, default);
        f.Valeurs.Add(V("gfs", g, ("Vds", 15), ("Id", 10)));
        foreach (var (vgs, vds) in new[] { (5.0, 5.0), (5.0, 20.0), (6.0, 10.0) })
            f.Valeurs.Add(V("Id", await BancsMosfet.IdAsync(r, m, pol, 25, vgs, vds, default), ("Vgs", vgs), ("Vds", vds)));
        f.Valeurs.Add(V("Ciss", await BancsMosfet.CapaciteAsync(r, m, pol, 25, "Ciss", 25, 1e6, default), ("Vds", 25), ("f", 1e6)));
        foreach (var vds in new[] { 1.0, 25, 100 })
            f.Valeurs.Add(V("Coss", await BancsMosfet.CapaciteAsync(r, m, pol, 25, "Coss", vds, 1e6, default), ("Vds", vds), ("f", 1e6)));
        f.Valeurs.Add(V("Crss", await BancsMosfet.CapaciteAsync(r, m, pol, 25, "Crss", 25, 1e6, default), ("Vds", 25), ("f", 1e6)));
        foreach (var i in new[] { 1.0, 10 })
            f.Valeurs.Add(V("Vsd", await BancsMosfet.VsdAsync(r, m, pol, 25, i, default), ("Is", i)));
        // contrôle : un second Rds à un autre courant
        var c = V("Rds", await BancsMosfet.RdsAsync(r, m, pol, 25, 10, 5, default), ("Vgs", 10), ("Id", 5)); c.Calage = false; f.Valeurs.Add(c);
        return f;
    }

    [Fact]
    public async Task Un_MOSFET_de_puissance_retrouve_son_seuil_son_gain_et_sa_resistance()
    {
        var f = await FicheMos();
        var m = await GenerateurMosfet.GenererAsync(f, Runner);
        double Pm(string n) => m.Parametres.Single(p => p.Nom == n).Valeur;
        Assert.InRange(Pm("Vto"), 2.8, 3.2);
        Assert.InRange(Pm("Kp") / 12, 0.8, 1.25);
        Assert.InRange(Pm("Rd") / 0.03, 0.6, 1.6);
        Assert.InRange(Pm("Lambda"), 0.012, 0.03);
        Assert.InRange(Pm("D_Cjo") / 800e-12, 0.7, 1.4);
        Assert.Contains(".subckt TMOS d g s", m.Texte);
        Assert.True(m.Rapport.Statut == StatutModele.Valide, m.Rapport.VersMarkdown());
        Assert.Contains(m.Rapport.Lignes, l => l.Grandeur == "Rds" && l.Role.StartsWith("contrôle") && l.Verdict == VerdictValidation.Ok);
    }

    [Fact]
    public async Task Le_MOSFET_genere_devient_un_composant_MOSFET_de_la_bibliotheque()
    {
        var f = await FicheMos();
        var m = await GenerateurMosfet.GenererAsync(f, Runner);
        var d = m.VersDefinition();
        Assert.Contains("MOSFET", d.Description);
        Assert.Equal(TypeModele.SousCircuit, d.Type); Assert.Equal(3, d.BrochesModele.Count); Assert.Equal(3, d.Symbole.Broches.Count); Assert.NotNull(d.Symbole);
        Assert.Contains("canal N", Catalogue.Libelle(FamilleComposant.Mosfet, Polarite.N));
    }

    [Fact]
    public async Task Un_MOSFET_canal_P_se_genere_avec_des_valeurs_absolues()
    {
        var f = await FicheMos(Polarite.P);
        var m = await GenerateurMosfet.GenererAsync(f, Runner);
        Assert.Contains("PMOS", m.Texte);
        Assert.True(m.Rapport.Statut == StatutModele.Valide, m.Rapport.VersMarkdown());
    }

    [Fact]
    public void Vth_seul_ne_suffit_pas_pour_un_MOSFET()
    {
        var f = new FicheDatasheet { Composant = "X", Famille = FamilleComposant.Mosfet, Valeurs = { V("Vth", 2) } };
        Assert.Contains(ControleFiche.Verifier(f), r => r.Erreur && r.Message.Contains("Vth seul"));
    }

    // ---- JFET de référence (type 2N5486 simplifié) ----
    static readonly List<ParametreModele> RefJ =
    [ P("Vto", 3.0), P("Beta", 1.2e-3), P("Lambda", 0.01), P("Rd", 0), P("Rs", 0), P("Cgs", 6e-12), P("Cgd", 3e-12), P("Pb", 1) ];

    static async Task<FicheDatasheet> FicheJ(Polarite pol = Polarite.N)
    {
        var r = Runner; string m = BancsJfet.LigneModele(RefJ, pol);
        var f = new FicheDatasheet { Composant = "TJFET", Famille = FamilleComposant.Jfet, Polarite = pol, Source = { Document = "essai" } };
        f.Valeurs.Add(V("Idss", await BancsJfet.IdAsync(r, m, pol, 25, 0, 15, default), ("Vds", 15)));
        f.Valeurs.Add(V("Vgsoff", await BancsJfet.VgsOffAsync(r, m, pol, 25, 15, 1e-8, default), ("Vds", 15), ("Id", 1e-8)));
        f.Valeurs.Add(V("gos", await BancsJfet.ConductanceAsync(r, m, pol, 25, false, 15, default), ("Vds", 15)));
        f.Valeurs.Add(V("Ciss", await BancsJfet.CapaciteAsync(r, m, pol, 25, true, 15, 10, 1e6, default), ("Vds", 15), ("Vgs", 10), ("f", 1e6)));
        f.Valeurs.Add(V("Crss", await BancsJfet.CapaciteAsync(r, m, pol, 25, false, 15, 10, 1e6, default), ("Vds", 15), ("Vgs", 10), ("f", 1e6)));
        var g = V("gfs", await BancsJfet.ConductanceAsync(r, m, pol, 25, true, 15, default), ("Vds", 15)); g.Calage = false; f.Valeurs.Add(g);   // contrôle
        var c = V("Id", await BancsJfet.IdAsync(r, m, pol, 25, 1.5, 15, default), ("Vgs", 1.5), ("Vds", 15)); c.Calage = false; f.Valeurs.Add(c);
        return f;
    }

    [Fact]
    public async Task Un_JFET_retrouve_Vto_Beta_et_Lambda_et_se_valide()
    {
        var f = await FicheJ();
        var m = await GenerateurJfet.GenererAsync(f, Runner);
        double Pm(string n) => m.Parametres.Single(p => p.Nom == n).Valeur;
        Assert.InRange(Pm("Vto"), 2.9, 3.1);
        Assert.InRange(Pm("Beta") / 1.2e-3, 0.9, 1.1);
        Assert.InRange(Pm("Lambda"), 0.007, 0.013);
        Assert.Contains(".model TJFET NJF(Vto=-", m.Texte);
        Assert.True(m.Rapport.Statut == StatutModele.Valide, m.Rapport.VersMarkdown());
        Assert.Contains(m.Rapport.Lignes, l => l.Grandeur == "gfs" && l.Role.StartsWith("contrôle") && l.Verdict == VerdictValidation.Ok);
    }

    [Fact]
    public async Task Un_JFET_canal_P_se_genere_avec_les_memes_valeurs_absolues()
    {
        var f = await FicheJ(Polarite.P);
        var m = await GenerateurJfet.GenererAsync(f, Runner);
        Assert.Contains(".model TJFET PJF(Vto=-", m.Texte);
        Assert.True(m.Rapport.Statut == StatutModele.Valide, m.Rapport.VersMarkdown());
    }
}
