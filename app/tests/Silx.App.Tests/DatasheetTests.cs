using Silx.Etude;
using Silx.Etude.Datasheet;
using Xunit;
namespace Silx.App.Tests;

/// <summary>
/// Génération d'un modèle de diode depuis une fiche de datasheet. Les « datasheets » de ces tests sont fabriquées à partir d'un
/// modèle de référence connu (les valeurs viennent de la formule ou de ngspice) : on vérifie qu'on retrouve ses paramètres.
/// </summary>
public class DatasheetTests
{
    const double Is = 2.52e-9, N = 1.752, Rs = 0.568, Cjo = 4e-12, Vj = 0.7, M = 0.4, Tt = 20e-9;

    static ValeurDatasheet Vf(double i, double tC = 25, StatutValeur s = StatutValeur.Saisi, bool calage = true) =>
        new() { Grandeur = "Vf", Typ = ExtracteurDiode.Vf(i, Is, N, Rs, tC), Conditions = { ["If"] = i }, Page = 2, Citation = $"VF {i} A", Statut = s, Calage = calage };

    static ValeurDatasheet Cj(double vr) => new() { Grandeur = "Cj", Typ = ExtracteurDiode.Cj(vr, Cjo, Vj, M), Conditions = { ["Vr"] = vr, ["f"] = 1e6 }, Page = 3 };

    [Fact]
    public void Trois_points_Vf_redonnent_Is_N_et_Rs()
    {
        var f = new FicheDatasheet { Composant = "T1", Valeurs = { Vf(1e-3), Vf(1e-2), Vf(0.1) } };
        var e = ExtracteurDiode.Extraire(f);
        Assert.Equal(N, e.Valeur("N")!.Value, 2);
        Assert.Equal(Rs, e.Valeur("Rs")!.Value, 1);
        Assert.InRange(e.Valeur("Is")!.Value / Is, 0.9, 1.1);
        foreach (var v in f.Valeurs)   // quoi qu'il arrive aux paramètres, le modèle reproduit les points
            Assert.InRange(ExtracteurDiode.Vf(v.Condition("If", 0), e.Valeur("Is")!.Value, e.Valeur("N")!.Value, e.Valeur("Rs")!.Value, 25) / v.Typ!.Value, 0.999, 1.001);
    }

    [Fact]
    public void Deux_points_Vf_fixent_N_par_defaut_et_le_signalent()
    {
        var e = ExtracteurDiode.Extraire(new FicheDatasheet { Composant = "T", Valeurs = { Vf(1e-3), Vf(0.1) } });
        Assert.Equal(ExtracteurDiode.NDefaut, e.Valeur("N"));
        Assert.Equal(OrigineParametre.Defaut, e.Parametres.Single(p => p.Nom == "N").Origine);
        Assert.Contains(e.Notes, n => n.Contains("deux points"));
    }

    [Fact]
    public void Un_seul_point_Vf_est_signale_comme_peu_fiable()
    {
        var e = ExtracteurDiode.Extraire(new FicheDatasheet { Composant = "T", Valeurs = { Vf(0.01) } });
        Assert.Contains(e.Notes, n => n.Contains("un seul point"));
        Assert.Equal(0, e.Valeur("Rs"));
    }

    [Fact]
    public void Capacite_trois_points_redonne_Cjo_Vj_M()
    {
        var f = new FicheDatasheet { Composant = "T", Valeurs = { Vf(1e-3), Vf(1e-2), Vf(0.1), Cj(0), Cj(1), Cj(10) } };
        var e = ExtracteurDiode.Extraire(f);
        Assert.InRange(e.Valeur("Cjo")!.Value / Cjo, 0.98, 1.02);
        Assert.InRange(e.Valeur("M")!.Value, 0.38, 0.42);
        Assert.InRange(e.Valeur("Vj")!.Value, 0.65, 0.75);
    }

    [Fact]
    public void Une_capacite_donne_Cjo_avec_Vj_et_M_par_defaut()
    {
        var e = ExtracteurDiode.Extraire(new FicheDatasheet { Composant = "T", Valeurs = { Vf(0.01), Cj(0) } });
        Assert.Equal(4e-12, e.Valeur("Cjo")!.Value, 15);
        Assert.Equal(OrigineParametre.Defaut, e.Parametres.Single(p => p.Nom == "M").Origine);
    }

    [Fact]
    public void La_fiche_est_controlee_avant_generation()
    {
        var mauvaise = new FicheDatasheet { Composant = "T", Valeurs = {
            new ValeurDatasheet { Grandeur = "Vf", Typ = 715, Conditions = { ["If"] = 0.005 } },        // 715 mV recopiés comme 715
            new ValeurDatasheet { Grandeur = "Cj", Typ = 4, Conditions = { ["Vr"] = 0 } },              // 4 pF recopiés comme 4
            new ValeurDatasheet { Grandeur = "Trr", Typ = 4e-9 },                                       // If manquant
            new ValeurDatasheet { Grandeur = "Bidule", Typ = 1 } } };
        var r = ControleFiche.Verifier(mauvaise);
        Assert.Contains(r, x => x.Erreur && x.Message.Contains("Vf = 715"));
        Assert.Contains(r, x => x.Erreur && x.Message.Contains("Cj = 4"));
        Assert.Contains(r, x => x.Erreur && x.Message.Contains("If"));
        Assert.Contains(r, x => x.Erreur && x.Message.Contains("Bidule"));
        Assert.Throws<ErreurDatasheet>(() => GenerateurDiode.GenererAsync(mauvaise).GetAwaiter().GetResult());
    }

    [Fact]
    public void Valeur_extraite_sans_citation_est_signalee()
    {
        var f = new FicheDatasheet { Composant = "T", Valeurs = { new ValeurDatasheet { Grandeur = "Vf", Typ = 0.7, Conditions = { ["If"] = 0.01 }, Statut = StatutValeur.Extrait } } };
        var r = ControleFiche.Verifier(f);
        Assert.Contains(r, x => !x.Erreur && x.Message.Contains("sans page ni citation"));
        Assert.Contains(r, x => !x.Erreur && x.Message.Contains("non validée"));
    }

    [Fact]
    public void Mesure_du_recouvrement_sur_un_courant_synthetique()
    {
        // Courant : +10 mA jusqu'à t = 10 ns, puis décroît linéairement ; passe à zéro à 12 ns, creux à −10 mA, retour à −1 mA à 21,6 ns.
        double rl = 100; var t = new List<double>(); var i = new List<double>();
        foreach (var (tt, ii) in new[] { (0.0, 0.01), (10e-9, 0.01), (12e-9, 0.0), (14e-9, -0.01), (18e-9, -0.01), (22e-9, 0.0) }) { t.Add(tt); i.Add(ii); }
        var vin = i.Select(x => x * rl).ToArray(); var va = new double[i.Count];
        double trr = BancsDiode.MesurerTrr(t.ToArray(), vin, va, rl, 5e-9, 1e-3);
        Assert.InRange(trr, 9.5e-9, 9.7e-9);   // de 12 ns à 21,6 ns (−1 mA, entre −10 mA à 18 ns et 0 à 22 ns)
    }

    static (FicheDatasheet fiche, Dictionary<string, double> sim) FicheDepuisReference()
    {
        var f = new FicheDatasheet
        {
            Composant = "Ref-1N", Source = new SourceDocument { Document = "reference.pdf", Revision = "A" },
            Valeurs = { Vf(1e-3), Vf(1e-2), Vf(0.1), Cj(0), Cj(4) },
        };
        return (f, new());
    }

    [Fact]
    public async Task Generation_complete_retrouve_le_modele_de_reference_et_se_valide()
    {
        var (f, _) = FicheDepuisReference();
        var runner = GenerateurDiode.RunnerParDefaut();
        // Trr de la datasheet = celui que la diode de référence (Tt = 20 ns) donne dans le banc de la datasheet.
        var essai = new EssaiTrr(0.01, 0.01, null, 0.001, 100);
        var refParams = new List<ParametreModele> { new("Is", Is, 0, ""), new("N", N, 0, ""), new("Rs", Rs, 0, ""), new("Cjo", Cjo, 0, ""), new("Vj", Vj, 0, ""), new("M", M, 0, ""), new("Tt", Tt, 0, "") };
        double trrRef = await BancsDiode.TrrAsync(runner, BancsDiode.LigneModele(refParams), 25, essai, ExtracteurDiode.Vf(0.01, Is, N, Rs, 25), 10e-9, TestContext.Current.CancellationToken);
        Assert.InRange(trrRef, 15e-9, 60e-9);
        f.Valeurs.Add(new ValeurDatasheet { Grandeur = "Trr", Typ = trrRef, Conditions = { ["If"] = 0.01, ["Ir"] = 0.01, ["Irr"] = 0.001, ["Rl"] = 100 }, Page = 4 });
        f.Valeurs.Add(new ValeurDatasheet { Grandeur = "Vbr", Min = 100, Conditions = { ["Ir"] = 1e-4 }, Page = 1 });

        var m = await GenerateurDiode.GenererAsync(f, runner, ct: TestContext.Current.CancellationToken);

        double P(string n) => m.Parametres.Single(p => p.Nom == n).Valeur;
        Assert.InRange(P("Tt") / Tt, 0.9, 1.1);                  // TT retrouvé par calage sur trr
        Assert.InRange(P("Cjo") / Cjo, 0.97, 1.03);
        Assert.Equal(100, P("Bv"));
        Assert.True(m.Rapport.Statut == StatutModele.Valide, m.Rapport.VersMarkdown() + m.Texte);
        Assert.All(m.Rapport.Lignes, l => Assert.Equal(VerdictValidation.Ok, l.Verdict));
        Assert.Equal(f.Valeurs.Count, m.Rapport.Lignes.Count);
        Assert.Contains("NON OFFICIEL", m.Texte);
        Assert.Contains("reference.pdf", m.Texte);
        Assert.Contains("VALIDÉ", m.Rapport.VersMarkdown());

        // Le texte généré s'importe comme n'importe quel modèle de bibliothèque.
        var a = ModelesSpice.Analyser(m.Texte);
        var mi = Assert.Single(a.Modeles);
        Assert.Equal(TypeModele.Diode, mi.Type);
        Assert.Equal("Ref_1N", mi.Nom);
        Assert.Contains("Tt=", mi.Texte);

        // Enregistré dans une bibliothèque : la provenance suit le composant, la fiche est conservée à côté.
        var dossier = Path.Combine(Path.GetTempPath(), "silx-bib-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var bib = BibliothequeComposants.Charger(dossier);
            var d = m.Enregistrer(bib);
            Assert.Equal(TypeModele.Diode, d.Type);
            Assert.Contains("NON OFFICIEL", d.TexteSpice);
            Assert.Contains("reference.pdf", d.Notes);
            Assert.Contains("VALIDÉ", d.Notes);
            Assert.True(File.Exists(Path.Combine(dossier, "Ref_1N.fiche.json")));
            var relue = BibliothequeComposants.Charger(dossier).Definitions.Single(x => x.Nom == "Ref_1N");
            Assert.Contains("NON OFFICIEL", relue.TexteSpice);
        }
        finally { if (Directory.Exists(dossier)) Directory.Delete(dossier, true); }
    }

    [Fact]
    public async Task Une_valeur_de_controle_incoherente_donne_des_ecarts()
    {
        var f = new FicheDatasheet { Composant = "Incoherent", Valeurs = { Vf(1e-3), Vf(1e-2), Vf(0.1), Vf(0.03, calage: false) } };
        f.Valeurs[^1].Typ *= 1.25;     // un point de contrôle faux de 25 %
        var m = await GenerateurDiode.GenererAsync(f, ct: TestContext.Current.CancellationToken);
        Assert.Equal(StatutModele.Ecarts, m.Rapport.Statut);
        var l = m.Rapport.Lignes.Single(x => x.Role.StartsWith("contrôle"));
        Assert.Equal(VerdictValidation.HorsTolerance, l.Verdict);
        Assert.InRange(l.Ecart!.Value, -0.25, -0.15);
        Assert.Contains("HORS TOLÉRANCE", m.Rapport.VersMarkdown());
    }

    [Fact]
    public async Task Une_fuite_inverse_est_comparee_mais_ne_decide_pas_du_statut()
    {
        var f = new FicheDatasheet { Composant = "Fuite", Valeurs = { Vf(1e-3), Vf(1e-2), Vf(0.1), new ValeurDatasheet { Grandeur = "Ir", Max = 25e-9, Conditions = { ["Vr"] = 20 } } } };
        var m = await GenerateurDiode.GenererAsync(f, ct: TestContext.Current.CancellationToken);
        Assert.Equal(StatutModele.Valide, m.Rapport.Statut);
        Assert.Equal(VerdictValidation.Informatif, m.Rapport.Lignes.Single(l => l.Grandeur == "Ir").Verdict);
    }

    [Fact]
    public void La_fiche_fait_l_aller_retour_json()
    {
        var f = new FicheDatasheet { Composant = "X", Source = { Document = "x.pdf", Sha256 = "abc" }, Valeurs = { Vf(0.01) } };
        var g = FicheDatasheet.DepuisJson(f.VersJson());
        Assert.Equal("x.pdf", g.Source.Document); Assert.Equal(0.01, g.Valeurs[0].Condition("If", 0)); Assert.Equal(f.Valeurs[0].Typ, g.Valeurs[0].Typ);
    }
}
