using Silx.Core.Simulation;
using Silx.Etude;
using Silx.Etude.Datasheet;
using Xunit;
namespace Silx.App.Tests;

/// <summary>Bipolaire : la « datasheet » est fabriquée en simulant un modèle Gummel-Poon de référence (type 2N2222), puis on vérifie qu'on le retrouve.</summary>
public class BipolaireTests
{
    static ParametreModele P(string n, double v) => new(n, v, OrigineParametre.Calibre, "");
    static readonly List<ParametreModele> Ref =
    [
        P("Is", 1.2e-14), P("Bf", 250), P("Ne", 1.5), P("Ise", 3e-14), P("Ikf", 0.3), P("Vaf", 80), P("Br", 4), P("Rb", 8), P("Rc", 0.9),
        P("Cje", 25e-12), P("Vje", 0.75), P("Mje", 0.33), P("Cjc", 8e-12), P("Vjc", 0.75), P("Mjc", 0.33), P("Tf", 0.4e-9), P("Tr", 60e-9),
    ];
    static NgspiceRunner Runner => GenerateurDiode.RunnerParDefaut();
    static string Mod(Polarite pol = Polarite.N) => BancsBjt.LigneModele(Ref, pol);

    static ValeurDatasheet V(string g, double valeur, params (string, double)[] cond)
    {
        var v = new ValeurDatasheet { Grandeur = g, Typ = valeur, Page = 4, Citation = $"{g}" };
        foreach (var (k, x) in cond) v.Conditions[k] = x;
        return v;
    }

    static async Task<FicheDatasheet> FicheReference(Polarite pol = Polarite.N)
    {
        var r = Runner; string m = Mod(pol); var f = new FicheDatasheet { Composant = "T2222", Famille = FamilleComposant.Bipolaire, Polarite = pol, Source = { Document = "essai" } };
        var (_, vbe) = await BancsBjt.HfeAsync(r, m, pol, 25, 1e-3, 5, default);
        f.Valeurs.Add(V("Vbe", vbe, ("Ic", 1e-3), ("Vce", 5)));
        foreach (var ic in new[] { 1e-5, 1e-4, 1e-3, 1e-2, 0.1, 0.5 })
            f.Valeurs.Add(V("hFE", (await BancsBjt.HfeAsync(r, m, pol, 25, ic, 5, default)).Hfe, ("Ic", ic), ("Vce", 5)));
        foreach (var vce in new[] { 3.0, 10, 30 })
            f.Valeurs.Add(V("Ic", await BancsBjt.IcAsync(r, m, pol, 25, vce, 20e-6, default), ("Vce", vce), ("Ib", 20e-6)));
        var (vc, vb) = await BancsBjt.SaturationAsync(r, m, pol, 25, 0.15, 0.015, default);
        f.Valeurs.Add(V("VceSat", vc, ("Ic", 0.15), ("Ib", 0.015))); f.Valeurs.Add(V("VbeSat", vb, ("Ic", 0.15), ("Ib", 0.015)));
        foreach (var vcb in new[] { 0.5, 10.0 }) f.Valeurs.Add(V("Cobo", await BancsBjt.CapaciteAsync(r, m, pol, 25, true, vcb, 1e6, default), ("Vcb", vcb), ("f", 1e6)));
        foreach (var veb in new[] { 0.5, 2.0 }) f.Valeurs.Add(V("Cibo", await BancsBjt.CapaciteAsync(r, m, pol, 25, false, veb, 1e6, default), ("Veb", veb), ("f", 1e6)));
        var (vbf, _) = await BancsBjt.PolarisationAsync(r, m, pol, 25, 0.02, 20, default);
        f.Valeurs.Add(V("fT", await BancsBjt.FtAsync(r, m, pol, 25, vbf, 20, 1e8, default), ("Ic", 0.02), ("Vce", 20), ("f", 1e8)));
        var com = new EssaiCommutation(0.15, 0.015, 0.015, 30);
        var (ts, tf) = await BancsBjt.CommutationAsync(r, m, pol, 25, com, 100e-9, default);
        f.Valeurs.Add(V("ts", ts, ("Ic", 0.15), ("Ib1", 0.015), ("Ib2", 0.015), ("Vcc", 30))); f.Valeurs.Add(V("tf", tf, ("Ic", 0.15), ("Ib1", 0.015), ("Ib2", 0.015), ("Vcc", 30)));
        // contrôle : un point hFE hors calage
        var c = V("hFE", (await BancsBjt.HfeAsync(r, m, pol, 25, 0.03, 5, default)).Hfe, ("Ic", 0.03), ("Vce", 5)); c.Calage = false; f.Valeurs.Add(c);
        return f;
    }

    [Fact]
    public async Task Une_fiche_fabriquee_avec_un_modele_de_reference_redonne_ses_parametres_et_se_valide()
    {
        var f = await FicheReference();
        var m = await GenerateurBjt.GenererAsync(f, Runner);
        double Pm(string n) => m.Parametres.Single(p => p.Nom == n).Valeur;
        Assert.InRange(Pm("Bf") / 250, 0.8, 1.25);
        Assert.InRange(Pm("Vaf") / 80, 0.7, 1.4);
        Assert.InRange(Pm("Cjc") / 8e-12, 0.9, 1.1);
        Assert.InRange(Pm("Cje") / 25e-12, 0.9, 1.1);
        Assert.InRange(Pm("Tf") / 0.4e-9, 0.5, 2);
        Assert.InRange(Pm("Rc") / 0.9, 0.4, 2.5);
        Assert.Contains(".model T2222 NPN(", m.Texte);
        Assert.True(m.Rapport.Statut == StatutModele.Valide, m.Rapport.VersMarkdown());
        Assert.Contains(m.Rapport.Lignes, l => l.Role.StartsWith("contrôle") && l.Verdict == VerdictValidation.Ok);
    }

    [Fact]
    public async Task Un_bipolaire_PNP_se_genere_avec_les_memes_valeurs_absolues()
    {
        var f = await FicheReference(Polarite.P);
        f.Valeurs.RemoveAll(v => v.Est("ts") || v.Est("tf"));
        var m = await GenerateurBjt.GenererAsync(f, Runner);
        Assert.Contains(".model T2222 PNP(", m.Texte);
        Assert.True(m.Rapport.Statut == StatutModele.Valide, m.Rapport.VersMarkdown());
    }

    [Fact]
    public void Un_seul_hFE_donne_un_gain_plat_et_le_signale()
    {
        var f = new FicheDatasheet { Composant = "X", Famille = FamilleComposant.Bipolaire, Valeurs = { V("hFE", 200, ("Ic", 1e-3), ("Vce", 5)), V("Vbe", 0.65, ("Ic", 1e-3), ("Vce", 5)) } };
        var e = ExtracteurBjt.Extraire(f);
        Assert.Contains(e.Notes, n => n.Contains("un seul point"));
        Assert.True(double.IsInfinity(e.Valeur("Ikf")!.Value));
        Assert.Equal(OrigineParametre.Defaut, e.Parametres.Single(p => p.Nom == "Ikf").Origine);
    }

    [Fact]
    public void Les_valeurs_absurdes_d_un_bipolaire_sont_refusees()
    {
        var f = new FicheDatasheet { Composant = "X", Famille = FamilleComposant.Bipolaire, Valeurs = { V("hFE", 200, ("Ic", 1e-3)), V("Cobo", 4, ("Vcb", 10)) } };
        var r = ControleFiche.Verifier(f);
        Assert.Contains(r, x => x.Erreur && x.Message.Contains("Vce"));
        Assert.Contains(r, x => x.Erreur && x.Message.Contains("peu plausible"));
    }
}
