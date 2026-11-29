using Silx.Core.Circuits;
using Silx.Core.Simulation;
namespace Silx.Etude.Datasheet;

/// <summary>Conditions du banc de recouvrement inverse (essai « If puis −Ir sur Rl »).</summary>
public sealed record EssaiTrr(double If, double Ir, double? Vr, double Irr, double Rl);

/// <summary>
/// Bancs de mesure d'un modèle de diode, un par grandeur de datasheet. Chaque banc est un petit circuit ngspice standard qui
/// reproduit les conditions du tableau (courant imposé, tension inverse, essai de commutation).
/// </summary>
public static class BancsDiode
{
    const string Nom = "DUT";

    static Circuit Base(string titre, string modele, double tC)
    {
        var c = new Circuit(titre);
        c.Directive(modele);
        c.Directive($".options temp={Fmt.Spice(tC)} tnom={Fmt.Spice(tC)}");
        return c;
    }

    /// <summary>Ligne « .model DUT D(…) » pour les simulations de validation.</summary>
    public static string LigneModele(IEnumerable<ParametreModele> p) =>
        $".model {Nom} D(" + string.Join(" ", p.Select(x => $"{x.Nom}={Fmt.Spice(x.Valeur)}")) + ")";

    public static async Task<double> VfAsync(NgspiceRunner r, string modele, double tC, double i, CancellationToken ct)
    {
        var c = Base("Vf", modele, tC);
        c.I("I1", "0", "a", $"DC {Fmt.Spice(i)}"); c.D("D1", "a", "0", Nom);
        c.Analysis = new OpAnalysis();
        var raw = (await r.RunAsync(c, ct)).Raw;
        return Vec(raw, "a", "v(a)")[0];
    }

    /// <summary>Courant inverse (positif) sous une tension inverse vr.</summary>
    public static async Task<double> IrAsync(NgspiceRunner r, string modele, double tC, double vr, CancellationToken ct)
    {
        var c = Base("Ir", modele, tC);
        c.V("V1", "a", "0", $"DC {Fmt.Spice(vr)}"); c.D("D1", "0", "a", Nom);
        c.Analysis = new OpAnalysis();
        var raw = (await r.RunAsync(c, ct)).Raw;
        return Math.Abs(Vec(raw, "v1#branch", "i(v1)")[0]);
    }

    /// <summary>Capacité de jonction sous une tension inverse vr, à la fréquence f (admittance petit signal : C = Im(Y)/ω).</summary>
    public static async Task<double> CjAsync(NgspiceRunner r, string modele, double tC, double vr, double f, CancellationToken ct)
    {
        var c = Base("Cj", modele, tC);
        c.V("V1", "a", "0", $"DC {Fmt.Spice(vr)} AC 1"); c.D("D1", "0", "a", Nom);
        c.Analysis = new AcAnalysis(AcSweep.Lin, 1, f, f);
        var raw = (await r.RunAsync(c, ct)).Raw;
        return Math.Abs(Imag(raw, "v1#branch", "i(v1)")[0]) / (2 * Math.PI * f);
    }

    /// <summary>Tension inverse (positive) quand on impose le courant de test du claquage.</summary>
    public static async Task<double> VbrAsync(NgspiceRunner r, string modele, double tC, double ibv, CancellationToken ct)
    {
        var c = Base("Vbr", modele, tC);
        c.I("I1", "0", "a", $"DC {Fmt.Spice(ibv)}"); c.D("D1", "0", "a", Nom);   // le courant entre par la cathode : sens inverse
        c.Analysis = new OpAnalysis();
        var raw = (await r.RunAsync(c, ct)).Raw;
        return Math.Abs(Vec(raw, "a", "v(a)")[0]);
    }

    /// <summary>
    /// Temps de recouvrement inverse simulé : le courant direct If est coupé et remplacé par un courant inverse Ir (ou une tension
    /// inverse Vr) à travers Rl ; trr = temps entre le passage du courant par zéro et son retour à Irr. NaN si le courant inverse
    /// n'atteint jamais Irr (essai non concluant).
    /// </summary>
    public static async Task<double> TrrAsync(NgspiceRunner r, string modele, double tC, EssaiTrr e, double vfEstime, double cible, CancellationToken ct)
    {
        double tt = ParametreTt(modele);
        double echelle = Math.Max(Math.Max(cible, tt), 1e-10);
        double edge = echelle / 200, pas = echelle / 200, td = 20 * pas;
        double tstop = td + 8 * tt + 40 * Math.Max(cible, 1e-9);
        double v1 = e.If * e.Rl + vfEstime;
        double v2 = e.Vr is { } vr ? -vr : vfEstime - e.Ir * e.Rl;
        var c = Base("trr", modele, tC);
        c.Directive(".options reltol=1e-4 abstol=1e-12");
        c.V("V1", "in", "0", $"PULSE({Fmt.Spice(v1)} {Fmt.Spice(v2)} {Fmt.Spice(td)} {Fmt.Spice(edge)} {Fmt.Spice(edge)} 1 2)");
        c.R("R1", "in", "a", Fmt.Spice(e.Rl)); c.D("D1", "a", "0", Nom);
        c.Analysis = new TranAnalysis(pas, tstop, 0, pas);
        var raw = (await r.RunAsync(c, ct)).Raw;
        return MesurerTrr(Vec(raw, "time"), Vec(raw, "v(in)", "in"), Vec(raw, "v(a)", "a"), e.Rl, td, e.Irr);
    }

    /// <summary>Vecteur par nom, avec les variantes d'écriture de ngspice (« a », « v(a) », « v1#branch », « i(v1) »).</summary>
    static double[] Vec(Silx.Core.Raw.RawFile raw, params string[] noms)
    {
        foreach (var n in noms) if (raw.Variables.Any(v => string.Equals(v.Name, n, StringComparison.OrdinalIgnoreCase))) return raw.Vector(n);
        return raw.Vector(noms[0]);
    }

    static double[] Imag(Silx.Core.Raw.RawFile raw, params string[] noms)
    {
        foreach (var n in noms) if (raw.Variables.Any(v => string.Equals(v.Name, n, StringComparison.OrdinalIgnoreCase))) return raw.Imaginary(n);
        return raw.Imaginary(noms[0]);
    }

    static double ParametreTt(string modele)
    {
        var m = System.Text.RegularExpressions.Regex.Match(modele, @"Tt=([0-9eE+\-.]+)");
        return m.Success && double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0;
    }

    /// <summary>Premier passage à zéro du courant après td, puis premier retour au-dessus de −Irr après le creux. NaN si non concluant.</summary>
    public static double MesurerTrr(double[] t, double[] vin, double[] va, double rl, double td, double irr)
    {
        int n = t.Length; var i = new double[n];
        for (int k = 0; k < n; k++) i[k] = (vin[k] - va[k]) / rl;
        int k0 = -1;
        for (int k = 1; k < n; k++) if (t[k] >= td && i[k - 1] > 0 && i[k] <= 0) { k0 = k; break; }
        if (k0 < 0) return double.NaN;
        double t0 = t[k0 - 1] + (t[k0] - t[k0 - 1]) * i[k0 - 1] / (i[k0 - 1] - i[k0]);
        bool creux = false;
        for (int k = k0; k < n; k++)
        {
            if (i[k] < -irr) creux = true;
            else if (creux && i[k] >= -irr && i[k - 1] < -irr)
                return t[k - 1] + (t[k] - t[k - 1]) * (-irr - i[k - 1]) / (i[k] - i[k - 1]) - t0;
        }
        return double.NaN;
    }
}
