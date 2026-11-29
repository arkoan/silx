using Silx.Core.Circuits;
using Silx.Core.Simulation;
namespace Silx.Etude.Datasheet;

/// <summary>
/// Gabarit MOSFET : sous-circuit à trois broches (d, g, s) construit autour d'un MOS niveau 1 (loi quadratique), avec résistance de drain
/// externe, capacités Cgs et Cgd fixes et diode de corps (dont la capacité de jonction donne Coss). Paramètres de la diode : préfixe « D_ ».
/// </summary>
public static class GabaritMosfet
{
    public static string Sousc(string nom, IEnumerable<ParametreModele> p, Polarite pol)
    {
        var l = p.ToList();
        double V(string n, double d = 0) => l.FirstOrDefault(x => x.Nom == n)?.Valeur ?? d;
        bool n = pol == Polarite.N;
        string canal = $"Level=1 Vto={Fmt.Spice(n ? V("Vto") : -V("Vto"))} Kp={Fmt.Spice(V("Kp"))} Lambda={Fmt.Spice(V("Lambda"))}";
        string diode = string.Join(" ", l.Where(x => x.Nom.StartsWith("D_") && double.IsFinite(x.Valeur)).Select(x => $"{x.Nom[2..]}={Fmt.Spice(x.Valeur)}"));
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("* d=DRAIN g=GATE s=SOURCE");
        sb.AppendLine($".subckt {nom} d g s");
        sb.AppendLine($"Rd d d1 {Fmt.Spice(Math.Max(V("Rd"), 1e-6))}");
        sb.AppendLine($"M1 d1 g s s CANAL W=1 L=1");
        if (V("Cgs") > 0) sb.AppendLine($"Cgs g s {Fmt.Spice(V("Cgs"))}");
        if (V("Cgd") > 0) sb.AppendLine($"Cgd g d {Fmt.Spice(V("Cgd"))}");
        sb.AppendLine(n ? "Dc s d DCORPS" : "Dc d s DCORPS");
        sb.AppendLine($".model CANAL {(n ? "NMOS" : "PMOS")}({canal})");
        sb.AppendLine($".model DCORPS D({diode})");
        sb.AppendLine(".ends");
        return sb.ToString();
    }
}

public static class BancsMosfet
{
    const string Nom = "DUT";
    static double S(Polarite p) => p == Polarite.N ? 1 : -1;
    public static string Modele(IEnumerable<ParametreModele> p, Polarite pol) => GabaritMosfet.Sousc(Nom, p, pol);

    /// <summary>Tension de seuil : grille et drain reliés, courant de drain imposé.</summary>
    public static async Task<double> VthAsync(NgspiceRunner r, string modele, Polarite pol, double tC, double id, CancellationToken ct)
    {
        double s = S(pol); var c = Bancs.Base("Vth", modele, tC);
        c.I("I1", "0", "dg", $"DC {Fmt.Spice(s * id)}"); c.Add(new("X1", ["dg", "dg", "0"], Nom));
        c.Analysis = new OpAnalysis();
        return Math.Abs(Sim.Vec(await Bancs.ExecuterAsync(r, c, ct), "v(dg)", "dg")[0]);
    }

    /// <summary>Résistance à l'état passant : Vgs fixé, courant de drain imposé, Rds = Vds / Id.</summary>
    public static async Task<double> RdsAsync(NgspiceRunner r, string modele, Polarite pol, double tC, double vgs, double id, CancellationToken ct)
    {
        double s = S(pol); var c = Bancs.Base("Rds", modele, tC);
        c.V("VG", "g", "0", $"DC {Fmt.Spice(s * vgs)}"); c.I("I1", "0", "d", $"DC {Fmt.Spice(s * id)}"); c.Add(new("X1", ["d", "g", "0"], Nom));
        c.Analysis = new OpAnalysis();
        return Math.Abs(Sim.Vec(await Bancs.ExecuterAsync(r, c, ct), "v(d)", "d")[0]) / id;
    }

    public static async Task<double> IdAsync(NgspiceRunner r, string modele, Polarite pol, double tC, double vgs, double vds, CancellationToken ct)
    {
        double s = S(pol); var c = Bancs.Base("Id", modele, tC);
        c.V("VG", "g", "0", $"DC {Fmt.Spice(s * vgs)}"); c.V("VD", "d", "0", $"DC {Fmt.Spice(s * vds)}"); c.Add(new("X1", ["d", "g", "0"], Nom));
        c.Analysis = new OpAnalysis();
        return Math.Abs(Sim.Branche(await Bancs.ExecuterAsync(r, c, ct), "VD")[0]);
    }

    /// <summary>Transconductance gm = dId/dVgs au courant id (Vds fixé) : balayage de Vgs jusqu'à 20 V, interpolation au courant demandé. Renvoie aussi le Vgs trouvé.</summary>
    public static async Task<(double Gfs, double Vgs)> TransconductanceAsync(NgspiceRunner r, string modele, Polarite pol, double tC, double vds, double id, CancellationToken ct)
    {
        double s = S(pol); var c = Bancs.Base("gfs", modele, tC);
        c.V("VG", "g", "0", "DC 0"); c.V("VD", "d", "0", $"DC {Fmt.Spice(s * vds)}"); c.Add(new("X1", ["d", "g", "0"], Nom));
        c.Analysis = new DcAnalysis("VG", 0, s * 20, s * 0.005);
        var raw = await Bancs.ExecuterAsync(r, c, ct);
        var idv = Sim.Branche(raw, "VD").Select(Math.Abs).ToArray(); var vg = Sim.Vec(raw, "v(g)", "g").Select(Math.Abs).ToArray();
        if (Bancs.Croisement(idv, id) is not { } cr) return (double.NaN, double.NaN);
        int k = Math.Min(cr.I + 1, idv.Length - 2);
        return ((idv[k + 1] - idv[k - 1]) / (vg[k + 1] - vg[k - 1]), Bancs.InterpLin(vg, cr));
    }

    /// <summary>Capacités à vide : Ciss (drain en alternatif à la masse), Coss (grille en alternatif à la masse), Crss (courant de grille quand le drain est excité).</summary>
    public static async Task<double> CapaciteAsync(NgspiceRunner r, string modele, Polarite pol, double tC, string quoi, double vds, double f, CancellationToken ct)
    {
        double s = S(pol); var c = Bancs.Base(quoi, modele, tC);
        bool ciss = quoi == "Ciss";
        c.V("VG", "g", "0", ciss ? "DC 0 AC 1" : "DC 0 AC 0"); c.V("VD", "d", "0", $"DC {Fmt.Spice(s * vds)} {(ciss ? "AC 0" : "AC 1")}"); c.Add(new("X1", ["d", "g", "0"], Nom));
        c.Analysis = new AcAnalysis(AcSweep.Lin, 1, f, f);
        var raw = await Bancs.ExecuterAsync(r, c, ct);
        var i = quoi == "Coss" ? Sim.Imag(raw, "vd#branch", "i(vd)") : Sim.Imag(raw, "vg#branch", "i(vg)");
        return Math.Abs(i[0]) / (2 * Math.PI * f);
    }

    /// <summary>Tension directe de la diode de corps : courant imposé de la source vers le drain, grille au potentiel du drain.</summary>
    public static async Task<double> VsdAsync(NgspiceRunner r, string modele, Polarite pol, double tC, double i, CancellationToken ct)
    {
        double s = S(pol); var c = Bancs.Base("Vsd", modele, tC);
        c.I("I1", "0", "s", $"DC {Fmt.Spice(s * i)}"); c.Add(new("X1", ["0", "0", "s"], Nom));
        c.Analysis = new OpAnalysis();
        return Math.Abs(Sim.Vec(await Bancs.ExecuterAsync(r, c, ct), "v(s)", "s")[0]);
    }
}
