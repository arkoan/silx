using Silx.Core.Circuits;
using Silx.Core.Simulation;
namespace Silx.Etude.Datasheet;

/// <summary>Bancs de mesure d'un JFET (valeurs absolues, N comme P).</summary>
public static class BancsJfet
{
    const string Nom = "DUT";
    static double S(Polarite p) => p == Polarite.N ? 1 : -1;
    public static string LigneModele(IEnumerable<ParametreModele> p, Polarite pol) => $".model {Nom} {(pol == Polarite.N ? "NJF" : "PJF")}(" + Sim.Ligne(p.Where(x => x.Nom != "Vp")
        .Select(x => x.Nom == "Vto" ? x with { Valeur = -x.Valeur } : x)) + ")";

    static Circuit Cir(string t, string modele, double tC, double s, double vds, string vg, string vdAc = "")
    {
        var c = Bancs.Base(t, modele, tC);
        c.V("VG", "g", "0", vg); c.V("VD", "d", "0", $"DC {Fmt.Spice(s * vds)} {vdAc}"); c.Add(new("J1", ["d", "g", "0"], Nom));
        return c;
    }

    public static async Task<double> IdAsync(NgspiceRunner r, string modele, Polarite pol, double tC, double vgs, double vds, CancellationToken ct)
    {
        double s = S(pol); var c = Cir("Id", modele, tC, s, vds, $"DC {Fmt.Spice(-s * vgs)}");
        c.Analysis = new OpAnalysis();
        return Math.Abs(Sim.Branche(await Bancs.ExecuterAsync(r, c, ct), "VD")[0]);
    }

    /// <summary>Tension de pincement : |Vgs| pour lequel Id tombe à id (balayage jusqu'à 40 V).</summary>
    public static async Task<double> VgsOffAsync(NgspiceRunner r, string modele, Polarite pol, double tC, double vds, double id, CancellationToken ct)
    {
        double s = S(pol); var c = Cir("Vgsoff", modele, tC, s, vds, "DC 0");
        c.Analysis = new DcAnalysis("VG", 0, -s * 40, -s * 0.01);
        var raw = await Bancs.ExecuterAsync(r, c, ct);
        var idv = Sim.Branche(raw, "VD").Select(Math.Abs).ToArray(); var vg = Sim.Vec(raw, "v(g)", "g").Select(Math.Abs).ToArray();
        return Bancs.PassageSous(vg, idv, id, 0);
    }

    /// <summary>Admittance de transfert (gfs) ou de sortie (gos) à Vgs = 0, à 1 kHz.</summary>
    public static async Task<double> ConductanceAsync(NgspiceRunner r, string modele, Polarite pol, double tC, bool transfert, double vds, CancellationToken ct)
    {
        double s = S(pol); var c = Cir(transfert ? "gfs" : "gos", modele, tC, s, vds, transfert ? "DC 0 AC 1" : "DC 0 AC 0", transfert ? "AC 0" : "AC 1");
        c.Analysis = new AcAnalysis(AcSweep.Lin, 1, 1e3, 1e3);
        return Sim.Mag(await Bancs.ExecuterAsync(r, c, ct), "vd#branch", "i(vd)")[0];
    }

    public static async Task<double> CapaciteAsync(NgspiceRunner r, string modele, Polarite pol, double tC, bool ciss, double vds, double vgs, double f, CancellationToken ct)
    {
        double s = S(pol); var c = Cir(ciss ? "Ciss" : "Crss", modele, tC, s, vds, $"DC {Fmt.Spice(-s * vgs)} {(ciss ? "AC 1" : "AC 0")}", ciss ? "AC 0" : "AC 1");
        c.Analysis = new AcAnalysis(AcSweep.Lin, 1, f, f);
        return Math.Abs(Sim.Imag(await Bancs.ExecuterAsync(r, c, ct), "vg#branch", "i(vg)")[0]) / (2 * Math.PI * f);
    }
}

/// <summary>JFET (modèle de Shichman-Hodges) : Idss, pincement (Vgs(off), gfs ou courbe Id(Vgs)), Lambda (gos), capacités de jonction Ciss/Crss.</summary>
public static class GenerateurJfet
{
    public const string VersionGabarit = "jfet v1 (Shichman-Hodges)";
    public const double IdOffDefaut = 1e-8, PbDef = 1.0;

    public static ExtractionDiode Extraire(FicheDatasheet f)
    {
        var p = new List<ParametreModele>(); var notes = new List<string>();
        var T = f.Toutes.Where(v => v.Calage && v.Retenue != null).ToList();
        string Ref(ValeurDatasheet v) => TexteModele.Origine(v);
        var idss = T.First(v => v.Est("Idss")); double i0 = idss.Retenue!.Value, vdsI = idss.Condition("Vds", 10);
        var gos = T.FirstOrDefault(v => v.Est("gos")); var gfs = T.FirstOrDefault(v => v.Est("gfs")); var off = T.FirstOrDefault(v => v.Est("Vgsoff"));
        double lambda = 0;
        if (gos != null) { lambda = Math.Max(0, gos.Retenue!.Value / (i0 - gos.Retenue!.Value * vdsI)); p.Add(new("Lambda", lambda, OrigineParametre.Calibre, Ref(gos) + " (λ = gos / (Idss − gos·Vds))")); }
        else { p.Add(new("Lambda", 0, OrigineParametre.Defaut, "0 : aucune conductance de sortie gos")); notes.Add("gos : absent, Lambda = 0 (résistance de sortie infinie)."); }
        double corr = 1 + lambda * vdsI;

        // Pincement |Vp| : courbe Id(Vgs) (régression de √Id) > Vgs(off) > gfs.
        double vp = double.NaN; string srcVp = "";
        var curve = T.Where(v => v.Est("Id") && v.A("Vgs") && v.A("Vds")).Select(v => (X: v.Condition("Vgs", 0), Y: Math.Sqrt(v.Retenue!.Value / (1 + lambda * v.Condition("Vds", vdsI))), S: v)).ToList();
        curve.Add((0, Math.Sqrt(i0 / corr), idss));
        curve = curve.GroupBy(x => Math.Round(x.X, 4)).Select(g => g.First()).ToList();
        if (curve.Count >= 3)
        {
            double mx = curve.Average(c => c.X), my = curve.Average(c => c.Y);
            double a = curve.Sum(c => (c.X - mx) * (c.Y - my)) / curve.Sum(c => (c.X - mx) * (c.X - mx)), b = my - a * mx;
            if (a < 0 && -b / a > 0.05) { vp = -b / a; srcVp = string.Join(" ; ", curve.Select(c => Ref(c.S))); notes.Add($"Vto : intercept de √Id en fonction de |Vgs| sur {curve.Count} points (courbe + Idss)."); }
        }
        if (double.IsNaN(vp) && off != null)
        {
            double idt = off.Condition("Id", IdOffDefaut); if (!off.A("Id")) notes.Add($"Vgs(off) : courant de test non précisé, {Fmt.Si(IdOffDefaut)}A supposé.");
            vp = off.Retenue!.Value; double beta = i0 / (vp * vp * corr);
            for (int i = 0; i < 6; i++) { vp = off.Retenue!.Value - Math.Sqrt(idt / (i0 / (vp * vp * corr))); vp = Math.Max(vp, 0.02); }
            srcVp = Ref(off);
        }
        if (double.IsNaN(vp) && gfs != null) { vp = 2 * i0 / (gfs.Retenue!.Value * (1 + 0)); srcVp = Ref(gfs) + " (Vp = 2·Idss / gfs)"; notes.Add("Vto déduit de gfs (Vp = 2·Idss/gfs) : approximation de la loi quadratique."); }
        double betaV = i0 / (vp * vp * corr);
        p.Add(new("Vto", vp, OrigineParametre.Calibre, srcVp));    // valeur absolue ; la ligne .model porte −Vp (convention SPICE pour NJF comme pour PJF)
        p.Add(new("Beta", betaV, OrigineParametre.Calibre, Ref(idss) + $", Beta = Idss / (Vp²·(1+λ·Vds))"));
        p.Add(new("Rd", 0, OrigineParametre.Defaut, "0 (aucune donnée)")); p.Add(new("Rs", 0, OrigineParametre.Defaut, "0 (aucune donnée)"));

        // Capacités : Cgd0 d'après Crss, Cgs0 d'après Ciss − Cgd (M = 0,5 fixe en SPICE, Pb = 1).
        var crss = T.FirstOrDefault(v => v.Est("Crss")); var ciss = T.FirstOrDefault(v => v.Est("Ciss"));
        double cgd0 = 0, cgs0 = 0;
        if (crss != null)
        {
            double vr = crss.Condition("Vgs", 0) + crss.Condition("Vds", 0);
            cgd0 = crss.Retenue!.Value * Math.Sqrt(1 + vr / PbDef); p.Add(new("Cgd", cgd0, OrigineParametre.Calibre, Ref(crss)));
        }
        else { p.Add(new("Cgd", 0, OrigineParametre.Defaut, "0 : aucune capacité Crss")); notes.Add("Crss : absent, Cgd = 0."); }
        if (ciss != null)
        {
            double vg = ciss.Condition("Vgs", 0), vd = ciss.Condition("Vds", 0);
            double cgdAt = cgd0 / Math.Sqrt(1 + (vg + vd) / PbDef);
            cgs0 = Math.Max(ciss.Retenue!.Value - cgdAt, 0.1 * ciss.Retenue!.Value) * Math.Sqrt(1 + vg / PbDef);
            p.Add(new("Cgs", cgs0, OrigineParametre.Calibre, Ref(ciss) + " − Cgd"));
        }
        else { p.Add(new("Cgs", 0, OrigineParametre.Defaut, "0 : aucune capacité Ciss")); notes.Add("Ciss : absent, Cgs = 0."); }
        p.Add(new("Pb", PbDef, OrigineParametre.Defaut, "défaut SPICE (1 V)"));
        return new ExtractionDiode(p, notes, f.TemperatureC);
    }

    public static async Task<ModeleGenere> GenererAsync(FicheDatasheet fiche, NgspiceRunner? runner = null, CancellationToken ct = default)
    {
        runner ??= GenerateurDiode.RunnerParDefaut();
        var remarques = ControleFiche.Verifier(fiche);
        if (remarques.Any(r => r.Erreur)) throw new ErreurDatasheet(string.Join("\n", remarques.Where(r => r.Erreur).Select(r => "• " + r.Message)));
        var ext = Extraire(fiche);
        var ordre = new[] { "Vto", "Beta", "Lambda", "Rd", "Rs", "Cgs", "Cgd", "Pb" };
        var p = ext.Parametres.OrderBy(x => Array.IndexOf(ordre, x.Nom)).ToList(); var notes = ext.Notes.ToList();
        var rapport = await ValiderAsync(fiche, p, notes, runner, ct);
        string nom = GenerateurDiode.NomModele(fiche.Composant);
        string texte = TexteModele.Entete(fiche, nom, Catalogue.Libelle(fiche.Famille, fiche.Polarite).ToLowerInvariant(), p, rapport, VersionGabarit)
            + BancsJfet.LigneModele(p, fiche.Polarite).Replace(".model DUT", ".model " + nom) + "\n";
        return new ModeleGenere(nom, texte, p, rapport, fiche, remarques);
    }

    public static Task<RapportValidation> ValiderAsync(FicheDatasheet fiche, IReadOnlyList<ParametreModele> p, IList<string> notes, NgspiceRunner runner, CancellationToken ct)
    {
        string modele = BancsJfet.LigneModele(p, fiche.Polarite); double tC = fiche.TemperatureC; var pol = fiche.Polarite;
        return ValidationGenerique.ValiderAsync(fiche, p, notes, "JFET Shichman-Hodges : loi quadratique, pas d'effet de température calibré", async v =>
        {
            double C(string n, double d) => v.Condition(n, d);
            switch (v.Grandeur.ToLowerInvariant())
            {
                case "idss": return new(await BancsJfet.IdAsync(runner, modele, pol, tC, 0, C("Vds", 10), ct), 0.08);
                case "vgsoff": return new(await BancsJfet.VgsOffAsync(runner, modele, pol, tC, C("Vds", 10), C("Id", IdOffDefaut), ct), 0.1);
                case "gfs": return new(await BancsJfet.ConductanceAsync(runner, modele, pol, tC, true, C("Vds", 10), ct), 0.15);
                case "gos": return new(await BancsJfet.ConductanceAsync(runner, modele, pol, tC, false, C("Vds", 10), ct), 0.2);
                case "id": return new(await BancsJfet.IdAsync(runner, modele, pol, tC, C("Vgs", 0), C("Vds", 10), ct), 0.15);
                case "ciss": return new(await BancsJfet.CapaciteAsync(runner, modele, pol, tC, true, C("Vds", 0), C("Vgs", 0), C("f", 1e6), ct), 0.15);
                case "crss": return new(await BancsJfet.CapaciteAsync(runner, modele, pol, tC, false, C("Vds", 0), C("Vgs", 0), C("f", 1e6), ct), 0.15);
            }
            return null;
        });
    }
}
