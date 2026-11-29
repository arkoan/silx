using Silx.Core.Simulation;
namespace Silx.Etude.Datasheet;

/// <summary>MOSFET (signal ou puissance, canal N ou P) : extraction → calage de la résistance externe sur Rds(on) → sous-circuit → validation par simulation.</summary>
public static class GenerateurMosfet
{
    public const string VersionGabarit = "mosfet v1 (niveau 1 + Rd + Cgs/Cgd + diode de corps)";

    static void Remplace(List<ParametreModele> p, string nom, double v, OrigineParametre o, string detail)
    {
        int i = p.FindIndex(x => x.Nom == nom); var n = new ParametreModele(nom, v, o, detail);
        if (i >= 0) p[i] = n; else p.Add(n);
    }

    public static async Task<ModeleGenere> GenererAsync(FicheDatasheet fiche, NgspiceRunner? runner = null, CancellationToken ct = default)
    {
        runner ??= GenerateurDiode.RunnerParDefaut();
        var remarques = ControleFiche.Verifier(fiche);
        if (remarques.Any(r => r.Erreur)) throw new ErreurDatasheet(string.Join("\n", remarques.Where(r => r.Erreur).Select(r => "• " + r.Message)));
        var ext = ExtracteurMosfet.Extraire(fiche);
        var p = ext.Parametres.ToList(); var notes = ext.Notes.ToList();
        double tC = fiche.TemperatureC; var pol = fiche.Polarite;
        string M() => BancsMosfet.Modele(p, pol);
        var T = fiche.Toutes.Where(v => v.Calage && v.Retenue != null).ToList();

        // Rds(on) : on cale d'abord la résistance externe Rd ; si le canal seul dépasse déjà Rds, on augmente Kp (au détriment de gfs/Id).
        var rds = T.FirstOrDefault(v => v.Est("Rds") && v.A("Vgs") && v.A("Id"));
        if (rds != null)
        {
            double vgs = rds.Condition("Vgs", 10), id = rds.Condition("Id", 1), cible = rds.Retenue!.Value;
            async Task<double> GRd(double rd) { Remplace(p, "Rd", rd, OrigineParametre.Calibre, ""); return await BancsMosfet.RdsAsync(runner, M(), pol, tC, vgs, id, ct) / cible - 1; }
            Remplace(p, "Rd", 0, OrigineParametre.Defaut, "");
            double r0 = await BancsMosfet.RdsAsync(runner, M(), pol, tC, vgs, id, ct);
            string src = TexteModele.Origine(rds);
            if (double.IsNaN(r0) || r0 >= cible)
            {
                var kp0 = p.First(x => x.Nom == "Kp");
                async Task<double> GKp(double k) { Remplace(p, "Kp", k, OrigineParametre.Calibre, ""); return await BancsMosfet.RdsAsync(runner, M(), pol, tC, vgs, id, ct) / cible - 1; }
                var (k, et) = await Calage.DichotomieAsync(GKp, kp0.Valeur, kp0.Valeur * 2000, false, 0.004, 30);
                Remplace(p, "Kp", k, OrigineParametre.Calibre, $"relevé pour atteindre Rds(on) = {src} (le gain tiré de gfs / Id(Vgs) donnait un canal trop résistant)");
                Remplace(p, "Rd", 0, OrigineParametre.Defaut, "0 : le canal seul donne déjà Rds(on)");
                notes.Add($"Rds(on) : avec le gain tiré de gfs/Id(Vgs), le canal seul donnait {Fmt.Si(r0)}Ω (cible {Fmt.Si(cible)}Ω) : Kp relevé de {Fmt.Si(kp0.Valeur)} à {Fmt.Si(k)} A/V². Rds(on) est respecté, pas la transconductance : à vérifier.");
            }
            else
            {
                var (rd, et) = await Calage.DichotomieAsync(GRd, 1e-5, 100, true, 0.004, 30);
                Remplace(p, "Rd", rd, OrigineParametre.Calibre, $"résistance externe de drain calée sur Rds(on) = {src}");
            }
        }
        else notes.Add("Rds(on) : absent de la fiche, aucune résistance externe : la résistance à l'état passant vient du canal seul.");

        var ordre = new[] { "Vto", "Kp", "Lambda", "Rd", "Cgs", "Cgd", "D_Is", "D_N", "D_Rs", "D_Cjo", "D_Vj", "D_M" };
        p = p.OrderBy(x => Array.IndexOf(ordre, x.Nom)).ToList();
        var crssRef = T.Where(v => v.Est("Crss") && v.A("Vds")).OrderByDescending(v => v.Condition("Vds", 0)).FirstOrDefault();
        var rapport = await ValiderAsync(fiche, p, notes, runner, crssRef, ct);
        string nom = GenerateurDiode.NomModele(fiche.Composant);
        string texte = TexteModele.Entete(fiche, nom, Catalogue.Libelle(fiche.Famille, pol).ToLowerInvariant(), p, rapport, VersionGabarit) + BancsMosfet.Modele(p, pol).Replace(".subckt DUT", ".subckt " + nom);
        return new ModeleGenere(nom, texte, p, rapport, fiche, remarques);
    }

    public static Task<RapportValidation> ValiderAsync(FicheDatasheet fiche, IReadOnlyList<ParametreModele> p, IList<string> notes, NgspiceRunner runner, ValeurDatasheet? crssRef, CancellationToken ct)
    {
        string modele = BancsMosfet.Modele(p, fiche.Polarite); double tC = fiche.TemperatureC; var pol = fiche.Polarite;
        return ValidationGenerique.ValiderAsync(fiche, p, notes, "MOS niveau 1 : pas de saturation de vitesse, capacités Cgs/Cgd fixes, température non calibrée", async v =>
        {
            double C(string n, double d) => v.Condition(n, d);
            switch (v.Grandeur.ToLowerInvariant())
            {
                case "vth": return new(await BancsMosfet.VthAsync(runner, modele, pol, tC, C("Id", ExtracteurMosfet.IdSeuilDefaut), ct), 0.06);
                case "rds": return new(await BancsMosfet.RdsAsync(runner, modele, pol, tC, C("Vgs", 10), C("Id", 1), ct), 0.15);
                case "gfs": return new((await BancsMosfet.TransconductanceAsync(runner, modele, pol, tC, C("Vds", 10), C("Id", 1), ct)).Gfs, 0.2);
                case "id": return new(await BancsMosfet.IdAsync(runner, modele, pol, tC, C("Vgs", 0), C("Vds", 10), ct), 0.2);
                case "ciss": return new(await BancsMosfet.CapaciteAsync(runner, modele, pol, tC, "Ciss", C("Vds", 25), C("f", 1e6), ct), 0.15);
                case "coss": return new(await BancsMosfet.CapaciteAsync(runner, modele, pol, tC, "Coss", C("Vds", 25), C("f", 1e6), ct), 0.15);
                case "crss":
                    return new(await BancsMosfet.CapaciteAsync(runner, modele, pol, tC, "Crss", C("Vds", 25), C("f", 1e6), ct), 0.2,
                        crssRef != null && !ReferenceEquals(v, crssRef), crssRef != null && !ReferenceEquals(v, crssRef) ? "Cgd fixe : seul le point de plus haute tension a servi au calage" : null);
                case "vsd": return new(await BancsMosfet.VsdAsync(runner, modele, pol, tC, C("Is", 1), ct), 0.06);
            }
            return null;
        });
    }
}
