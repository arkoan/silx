using System.Text;
using Silx.Core.Simulation;
namespace Silx.Etude.Datasheet;

/// <summary>
/// Chaîne complète pour un bipolaire : contrôle de la fiche → extraction analytique (Is, Bf, Ikf, Ise, Vaf, jonctions) → calage par
/// simulation (Is, Rc, Rb, Tf, Tr) → texte du .model → validation par simulation de chaque valeur de la fiche.
/// </summary>
public static class GenerateurBjt
{
    public const string VersionGabarit = "bipolaire v1 (Gummel-Poon)";

    static List<ParametreModele> Remplace(List<ParametreModele> p, string nom, double v, OrigineParametre o, string detail)
    {
        int i = p.FindIndex(x => x.Nom == nom);
        var n = new ParametreModele(nom, v, o, detail);
        if (i >= 0) p[i] = n; else p.Add(n);
        return p;
    }

    public static async Task<ModeleGenere> GenererAsync(FicheDatasheet fiche, NgspiceRunner? runner = null, CancellationToken ct = default)
    {
        runner ??= GenerateurDiode.RunnerParDefaut();
        var remarques = ControleFiche.Verifier(fiche);
        if (remarques.Any(r => r.Erreur)) throw new ErreurDatasheet(string.Join("\n", remarques.Where(r => r.Erreur).Select(r => "• " + r.Message)));
        var ext = ExtracteurBjt.Extraire(fiche);
        var p = ext.Parametres.ToList(); var notes = ext.Notes.ToList();
        double tC = fiche.TemperatureC, vt = ExtracteurDiode.Vt(tC); var pol = fiche.Polarite;
        string M() => BancsBjt.LigneModele(p, pol);
        var T = fiche.Toutes.Where(v => v.Calage && v.Retenue != null).ToList();
        string Rr(ValeurDatasheet v) => TexteModele.Origine(v);

        // 1. Is : on recale sur la tension Vbe simulée au plus faible courant (une ou deux itérations, convergence en ln Is).
        var vbe0 = T.Where(v => v.Est("Vbe") && v.A("Ic")).OrderBy(v => v.Condition("Ic", 0)).FirstOrDefault();
        if (vbe0 != null)
        {
            for (int it = 0; it < 3; it++)
            {
                var (_, vs) = await BancsBjt.HfeAsync(runner, M(), pol, tC, vbe0.Condition("Ic", 0), vbe0.Condition("Vce", 5), ct);
                if (double.IsNaN(vs)) { notes.Add("Vbe : le courant de la fiche n'est pas atteint dans le banc simulé ; Is non affiné."); break; }
                double err = vs - vbe0.Retenue!.Value;
                var cur = p.First(x => x.Nom == "Is");
                Remplace(p, "Is", cur.Valeur * Math.Exp(-err / vt), OrigineParametre.Calibre, cur.Detail);
                if (Math.Abs(err) < 0.0005) break;
            }
        }

        // 2. Rc sur Vce(sat), Rb sur Vbe(sat) : résistances ohmiques, monotones.
        var sat = T.Where(v => v.Est("VceSat") && v.A("Ic") && v.A("Ib")).Take(3).ToList();
        var satbe = T.Where(v => v.Est("VbeSat") && v.A("Ic") && v.A("Ib")).Take(3).ToList();
        async Task<double> ErreurVce(double rc)
        {
            double s = 0; Remplace(p, "Rc", rc, OrigineParametre.Calibre, "");
            foreach (var v in sat) { var (vc, _) = await BancsBjt.SaturationAsync(runner, M(), pol, tC, v.Condition("Ic", 0), v.Condition("Ib", 0), ct); s += vc / v.Retenue!.Value - 1; }
            return double.IsNaN(s) ? double.NaN : s / sat.Count;
        }
        async Task<double> ErreurVbe(double rb)
        {
            double s = 0; Remplace(p, "Rb", rb, OrigineParametre.Calibre, "");
            foreach (var v in satbe) { var (_, vb) = await BancsBjt.SaturationAsync(runner, M(), pol, tC, v.Condition("Ic", 0), v.Condition("Ib", 0), ct); s += vb / v.Retenue!.Value - 1; }
            return double.IsNaN(s) ? double.NaN : s / satbe.Count;
        }
        Remplace(p, "Rb", 0, OrigineParametre.Defaut, "0 : aucune tension Vbe(sat) dans la fiche"); Remplace(p, "Rc", 0, OrigineParametre.Defaut, "0 : aucune tension Vce(sat) dans la fiche");
        if (satbe.Count > 0)
        {
            var (rb, et) = await Calage.DichotomieAsync(ErreurVbe, 1e-3, 500, true, 0.004, 25);
            if (et == EtatCalage.Plancher) { rb = 0; notes.Add("Vbe(sat) : la valeur simulée dépasse déjà celle de la fiche avec Rb ≈ 0 : Rb = 0."); }
            else if (et == EtatCalage.Plafond) notes.Add("Vbe(sat) : même avec Rb = 500 Ω la valeur de la fiche n'est pas atteinte : valeur limite conservée.");
            Remplace(p, "Rb", rb, OrigineParametre.Calibre, $"calé sur Vbe(sat) = {string.Join(" ; ", satbe.Select(Rr))}");
        }
        if (sat.Count > 0)
        {
            var (rc, et) = await Calage.DichotomieAsync(ErreurVce, 1e-3, 50, true, 0.004, 25);
            if (et == EtatCalage.Plancher) { rc = 0; notes.Add("Vce(sat) : la valeur simulée dépasse déjà celle de la fiche avec Rc ≈ 0 (gain inverse Br ou gain direct trop faibles) : Rc = 0."); }
            else if (et == EtatCalage.Plafond) notes.Add("Vce(sat) : même avec Rc = 50 Ω la valeur de la fiche n'est pas atteinte.");
            Remplace(p, "Rc", rc, OrigineParametre.Calibre, $"calé sur Vce(sat) = {string.Join(" ; ", sat.Select(Rr))}");
        }

        // 3. Tf sur fT (ou, à défaut, sur tf) ; 4. Tr sur ts.
        var ft = T.FirstOrDefault(v => v.Est("fT") && v.A("Ic"));
        var tfv = T.FirstOrDefault(v => v.Est("tf") && v.A("Ic") && v.A("Ib1"));
        var tsv = T.FirstOrDefault(v => v.Est("ts") && v.A("Ic") && v.A("Ib1"));
        static EssaiCommutation Essai(ValeurDatasheet v) => new(v.Condition("Ic", 0), v.Condition("Ib1", 0), v.Condition("Ib2", v.Condition("Ib1", 0)), v.Condition("Vcc", 10));
        Remplace(p, "Tf", 0, OrigineParametre.Defaut, "0 : ni fT ni tf dans la fiche (la bande passante n'est limitée que par les capacités de jonction)");
        Remplace(p, "Tr", 0, OrigineParametre.Defaut, "0 : aucun temps de stockage ts dans la fiche (pas de stockage de charge en saturation)");
        double echelleCom = Math.Max(Math.Max(tsv?.Retenue ?? 0, tfv?.Retenue ?? 0), 2e-9);
        if (ft != null)
        {
            double ic = ft.Condition("Ic", 0), vce = ft.Condition("Vce", 5), f = ft.Condition("f", 1e8), cible = ft.Retenue!.Value;
            var (vbe, _) = await BancsBjt.PolarisationAsync(runner, M(), pol, tC, ic, vce, ct);
            if (double.IsNaN(vbe)) notes.Add("fT : le courant de la fiche n'est pas atteint dans le banc simulé : Tf non calé.");
            else
            {
                async Task<double> G(double tf) { Remplace(p, "Tf", tf, OrigineParametre.Calibre, ""); return await BancsBjt.FtAsync(runner, M(), pol, tC, vbe, vce, f, ct) / cible - 1; }
                var (tf, et) = await Calage.DichotomieAsync(G, 1e-13, 1e-6, false, 0.004, 30);
                if (et == EtatCalage.Plancher) { tf = 0; notes.Add($"fT : avec Tf = 0 les capacités de jonction limitent déjà fT sous {Fmt.Si(cible)}Hz : Tf = 0, vérifier Cobo/Cibo."); }
                Remplace(p, "Tf", tf, OrigineParametre.Calibre, $"calé sur fT = {Rr(ft)}, mesuré à {Fmt.Si(f)}Hz (|h21|·f)");
            }
        }
        else if (tfv != null)
        {
            var e = Essai(tfv); double cible = tfv.Retenue!.Value;
            async Task<double> G(double tf) { Remplace(p, "Tf", tf, OrigineParametre.Calibre, ""); return (await BancsBjt.CommutationAsync(runner, M(), pol, tC, e, echelleCom, ct)).Tf / cible - 1; }
            var (tf, et) = await Calage.DichotomieAsync(G, 1e-13, 1e-6, true, 0.004, 30);
            if (et == EtatCalage.Plancher) { tf = 0; notes.Add("tf : avec Tf = 0 le temps de descente simulé dépasse déjà celui de la fiche : Tf = 0."); }
            Remplace(p, "Tf", tf, OrigineParametre.Calibre, $"calé sur tf = {Rr(tfv)}");
        }
        if (tsv != null)
        {
            var e = Essai(tsv); double cible = tsv.Retenue!.Value;
            if (tsv.Condition("Vcc", -1) < 0) notes.Add($"ts : pas de Vcc dans la fiche : essai simulé sous {Fmt.Si(e.Vcc)}V (hypothèse).");
            if (tsv.Condition("Ib2", -1) < 0) notes.Add("ts : pas de Ib2 dans la fiche : Ib2 = Ib1 (hypothèse).");
            async Task<double> G(double tr) { Remplace(p, "Tr", tr, OrigineParametre.Calibre, ""); return (await BancsBjt.CommutationAsync(runner, M(), pol, tC, e, echelleCom, ct)).Ts / cible - 1; }
            var (tr, et) = await Calage.DichotomieAsync(G, 1e-12, 30 * cible, true, 0.004, 30);
            if (et == EtatCalage.Plancher) { tr = 0; notes.Add("ts : avec Tr ≈ 0 le temps de stockage simulé dépasse déjà celui de la fiche : Tr = 0."); }
            else if (et == EtatCalage.Plafond) notes.Add("ts : même avec un Tr très grand le temps de stockage de la fiche n'est pas atteint (Br, Ib2 ?).");
            Remplace(p, "Tr", tr, OrigineParametre.Calibre, $"calé sur ts = {Rr(tsv)}");
        }

        var ordre = new[] { "Is", "Bf", "Ne", "Ise", "Ikf", "Vaf", "Br", "Rb", "Rc", "Cje", "Vje", "Mje", "Cjc", "Vjc", "Mjc", "Tf", "Tr" };
        p = p.OrderBy(x => Array.IndexOf(ordre, x.Nom)).ToList();
        var rapport = await ValiderAsync(fiche, p, notes, runner, ct);
        string nom = GenerateurDiode.NomModele(fiche.Composant);
        string texte = TexteModele.Entete(fiche, nom, Catalogue.Libelle(fiche.Famille, pol).ToLowerInvariant(), p, rapport, VersionGabarit)
            + $".model {nom} {(pol == Polarite.N ? "NPN" : "PNP")}(" + Sim.Ligne(p) + ")\n";
        return new ModeleGenere(nom, texte, p, rapport, fiche, remarques);
    }

    public static Task<RapportValidation> ValiderAsync(FicheDatasheet fiche, IReadOnlyList<ParametreModele> p, IList<string> notes, NgspiceRunner runner, CancellationToken ct)
    {
        string modele = BancsBjt.LigneModele(p, fiche.Polarite); double tC = fiche.TemperatureC; var pol = fiche.Polarite;
        double echelleCom = Math.Max(fiche.Toutes.Where(v => v.Est("ts") || v.Est("tf")).Select(v => v.Retenue ?? 0).DefaultIfEmpty(0).Max(), 2e-9);
        return ValidationGenerique.ValiderAsync(fiche, p, notes, "Gummel-Poon : effets de température, claquage et Re non calibrés", async v =>
        {
            double Condition(string n, double d) => v.Condition(n, d);
            switch (v.Grandeur.ToLowerInvariant())
            {
                case "hfe": return new((await BancsBjt.HfeAsync(runner, modele, pol, tC, Condition("Ic", 0), Condition("Vce", 5), ct)).Hfe, 0.15);
                case "vbe": return new((await BancsBjt.HfeAsync(runner, modele, pol, tC, Condition("Ic", 0), Condition("Vce", 5), ct)).Vbe, 0.04);
                case "vcesat": return new((await BancsBjt.SaturationAsync(runner, modele, pol, tC, Condition("Ic", 0), Condition("Ib", 0), ct)).VceSat, 0.15);
                case "vbesat": return new((await BancsBjt.SaturationAsync(runner, modele, pol, tC, Condition("Ic", 0), Condition("Ib", 0), ct)).VbeSat, 0.06);
                case "ic": return new(await BancsBjt.IcAsync(runner, modele, pol, tC, Condition("Vce", 5), Condition("Ib", 0), ct), 0.15);
                case "cobo": return new(await BancsBjt.CapaciteAsync(runner, modele, pol, tC, true, Condition("Vcb", 0), Condition("f", 1e6), ct), 0.15);
                case "cibo": return new(await BancsBjt.CapaciteAsync(runner, modele, pol, tC, false, Condition("Veb", 0), Condition("f", 1e6), ct), 0.15);
                case "ft":
                    {
                        var (vbe, _) = await BancsBjt.PolarisationAsync(runner, modele, pol, tC, Condition("Ic", 0), Condition("Vce", 5), ct);
                        return double.IsNaN(vbe) ? new(double.NaN, 0.15, false, "courant non atteint") : new(await BancsBjt.FtAsync(runner, modele, pol, tC, vbe, Condition("Vce", 5), Condition("f", 1e8), ct), 0.15);
                    }
                case "ts": case "tf":
                    {
                        var e = new EssaiCommutation(Condition("Ic", 0), Condition("Ib1", 0), Condition("Ib2", Condition("Ib1", 0)), Condition("Vcc", 10));
                        var (ts, tf) = await BancsBjt.CommutationAsync(runner, modele, pol, tC, e, echelleCom, ct);
                        double val = v.Est("ts") ? ts : tf;
                        return new(val, 0.25, false, double.IsNaN(val) ? "essai non concluant" : null);
                    }
            }
            return null;
        });
    }
}
