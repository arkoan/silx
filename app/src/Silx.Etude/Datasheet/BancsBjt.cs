using Silx.Core.Circuits;
using Silx.Core.Simulation;
namespace Silx.Etude.Datasheet;

/// <summary>Conditions de l'essai de commutation (charge résistive, courant de base +Ib1 puis −Ib2).</summary>
public sealed record EssaiCommutation(double Ic, double Ib1, double Ib2, double Vcc);

/// <summary>Bancs de mesure d'un bipolaire (un par grandeur de datasheet). Les valeurs renvoyées sont des valeurs absolues, pour NPN comme pour PNP.</summary>
public static class BancsBjt
{
    const string Nom = "DUT";
    static double S(Polarite p) => p == Polarite.N ? 1 : -1;

    public static string LigneModele(IEnumerable<ParametreModele> p, Polarite pol) =>
        $".model {Nom} {(pol == Polarite.N ? "NPN" : "PNP")}(" + Sim.Ligne(p) + ")";

    /// <summary>Balayage de Vbe à Vce fixé : renvoie Vbe et Ib quand le courant collecteur atteint ic. NaN si Ic n'est jamais atteint (jusqu'à 1,8 V).</summary>
    public static async Task<(double Vbe, double Ib)> PolarisationAsync(NgspiceRunner r, string modele, Polarite pol, double tC, double ic, double vce, CancellationToken ct)
    {
        double s = S(pol);
        var c = Bancs.Base("hFE", modele, tC);
        c.V("VC", "c", "0", $"DC {Fmt.Spice(s * vce)}"); c.V("VB", "b", "0", "DC 0");
        c.Add(new("Q1", ["c", "b", "0"], Nom));
        c.Analysis = new DcAnalysis("VB", s * 0.2, s * 1.8, s * 0.004);
        var raw = await Bancs.ExecuterAsync(r, c, ct);
        var icv = Sim.Branche(raw, "VC").Select(Math.Abs).ToArray(); var ibv = Sim.Branche(raw, "VB").Select(Math.Abs).ToArray(); var vb = Sim.Vec(raw, "v(b)", "b").Select(Math.Abs).ToArray();
        if (Bancs.Croisement(icv, ic) is not { } cr) return (double.NaN, double.NaN);
        return (Bancs.InterpLin(vb, cr), Bancs.Interp(ibv, cr));
    }

    /// <summary>Gain en courant continu hFE = Ic / Ib et Vbe à (Ic, Vce).</summary>
    public static async Task<(double Hfe, double Vbe)> HfeAsync(NgspiceRunner r, string modele, Polarite pol, double tC, double ic, double vce, CancellationToken ct)
    {
        var (vbe, ib) = await PolarisationAsync(r, modele, pol, tC, ic, vce, ct);
        return (ic / ib, vbe);
    }

    /// <summary>Saturation : Ic et Ib imposés (Ic &lt; hFE·Ib) ; renvoie Vce(sat) et Vbe(sat).</summary>
    public static async Task<(double VceSat, double VbeSat)> SaturationAsync(NgspiceRunner r, string modele, Polarite pol, double tC, double ic, double ib, CancellationToken ct)
    {
        double s = S(pol);
        var c = Bancs.Base("sat", modele, tC);
        c.I("IB", "0", "b", $"DC {Fmt.Spice(s * ib)}"); c.I("IC", "0", "c", $"DC {Fmt.Spice(s * ic)}");
        c.Add(new("Q1", ["c", "b", "0"], Nom));
        c.Analysis = new OpAnalysis();
        var raw = await Bancs.ExecuterAsync(r, c, ct);
        return (Math.Abs(Sim.Vec(raw, "v(c)", "c")[0]), Math.Abs(Sim.Vec(raw, "v(b)", "b")[0]));
    }

    /// <summary>Caractéristique de sortie : Ic à Vce fixé et Ib imposé.</summary>
    public static async Task<double> IcAsync(NgspiceRunner r, string modele, Polarite pol, double tC, double vce, double ib, CancellationToken ct)
    {
        double s = S(pol);
        var c = Bancs.Base("Ic(Vce)", modele, tC);
        c.V("VC", "c", "0", $"DC {Fmt.Spice(s * vce)}"); c.I("IB", "0", "b", $"DC {Fmt.Spice(s * ib)}");
        c.Add(new("Q1", ["c", "b", "0"], Nom));
        c.Analysis = new OpAnalysis();
        return Math.Abs(Sim.Branche(await Bancs.ExecuterAsync(r, c, ct), "VC")[0]);
    }

    /// <summary>Capacité d'une jonction polarisée en inverse, l'autre borne en l'air : Cobo (collecteur-base, émetteur ouvert) ou Cibo (émetteur-base, collecteur ouvert).</summary>
    public static async Task<double> CapaciteAsync(NgspiceRunner r, string modele, Polarite pol, double tC, bool collecteur, double vr, double f, CancellationToken ct)
    {
        double s = S(pol);
        var c = Bancs.Base(collecteur ? "Cobo" : "Cibo", modele, tC);
        // Collecteur-base : base à la masse, collecteur à +Vcb (NPN) ; émetteur-base : base à la masse, émetteur à +Veb. L'autre électrode est reliée à la masse par 1 GΩ.
        string cc = collecteur ? "x" : "o", ee = collecteur ? "o" : "x";
        c.V("V1", "x", "0", $"DC {Fmt.Spice(s * vr)} AC 1"); c.R("RO", "o", "0", "1e9");
        c.Add(new("Q1", [cc, "0", ee], Nom));
        c.Analysis = new AcAnalysis(AcSweep.Lin, 1, f, f);
        return Math.Abs(Sim.Imag(await Bancs.ExecuterAsync(r, c, ct), "v1#branch", "i(v1)")[0]) / (2 * Math.PI * f);
    }

    /// <summary>Fréquence de transition fT = f · |h21| à la polarisation donnée (Vbe fixé), collecteur en court-circuit alternatif.</summary>
    public static async Task<double> FtAsync(NgspiceRunner r, string modele, Polarite pol, double tC, double vbe, double vce, double f, CancellationToken ct)
    {
        double s = S(pol);
        var c = Bancs.Base("fT", modele, tC);
        c.V("VC", "c", "0", $"DC {Fmt.Spice(s * vce)} AC 0"); c.V("VB", "b", "0", $"DC {Fmt.Spice(s * vbe)} AC 1");
        c.Add(new("Q1", ["c", "b", "0"], Nom));
        c.Analysis = new AcAnalysis(AcSweep.Lin, 1, f, f);
        var raw = await Bancs.ExecuterAsync(r, c, ct);
        return f * Sim.Mag(raw, "vc#branch", "i(vc)")[0] / Sim.Mag(raw, "vb#branch", "i(vb)")[0];
    }

    /// <summary>
    /// Commutation sur charge résistive Rl = (Vcc − 0,2)/Ic : le transistor est saturé par Ib1 puis le courant de base passe à −Ib2.
    /// ts = temps entre le début du front de courant de base et la chute de Ic à 90 % de sa valeur ; tf = temps de 90 % à 10 %.
    /// </summary>
    public static async Task<(double Ts, double Tf)> CommutationAsync(NgspiceRunner r, string modele, Polarite pol, double tC, EssaiCommutation e, double echelle, CancellationToken ct)
    {
        double s = S(pol), rl = Math.Max(1e-3, (e.Vcc - 0.2) / e.Ic);
        double pas = echelle / 100, td = 20 * pas, edge = pas / 2, tstop = td + 30 * echelle;
        var c = Bancs.Base("commutation", modele, tC);
        c.Directive(".options reltol=1e-4 abstol=1e-12");
        c.V("VCC", "vcc", "0", $"DC {Fmt.Spice(s * e.Vcc)}"); c.R("RL", "vcc", "c", Fmt.Spice(rl));
        c.I("IB", "0", "b", $"PULSE({Fmt.Spice(s * e.Ib1)} {Fmt.Spice(-s * e.Ib2)} {Fmt.Spice(td)} {Fmt.Spice(edge)} {Fmt.Spice(edge)} 1 2)");
        c.Add(new("Q1", ["c", "b", "0"], Nom));
        c.Analysis = new TranAnalysis(pas, tstop, 0, pas);
        var raw = await Bancs.ExecuterAsync(r, c, ct);
        var t = Sim.Vec(raw, "time"); var vc = Sim.Vec(raw, "v(c)", "c");
        var ic = vc.Select(v => (e.Vcc - s * v) / rl).ToArray(); double i0 = ic[0];
        double t90 = Bancs.PassageSous(t, ic, 0.9 * i0, td), t10 = Bancs.PassageSous(t, ic, 0.1 * i0, td);
        return (t90 - td, t10 - t90);
    }
}
