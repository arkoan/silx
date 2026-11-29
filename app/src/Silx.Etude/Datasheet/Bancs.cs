using Silx.Core.Circuits;
using Silx.Core.Raw;
using Silx.Core.Simulation;
namespace Silx.Etude.Datasheet;

/// <summary>Outils communs aux bancs de mesure des familles bipolaire, MOSFET et JFET.</summary>
public static class Bancs
{
    public static Circuit Base(string titre, string modele, double tC)
    {
        var c = new Circuit(titre);
        foreach (var l in modele.Split('\n', StringSplitOptions.RemoveEmptyEntries)) c.Directive(l.TrimEnd('\r'));
        c.Directive($".options temp={Fmt.Spice(tC)} tnom={Fmt.Spice(tC)}");
        return c;
    }

    public static async Task<RawFile> ExecuterAsync(NgspiceRunner r, Circuit c, CancellationToken ct) => (await r.RunAsync(c, ct)).Raw;

    /// <summary>Premier croisement de la cible par une grandeur croissante y : interpolation logarithmique entre deux points, renvoie (indice, fraction).</summary>
    public static (int I, double F)? Croisement(double[] y, double cible)
    {
        for (int k = 1; k < y.Length; k++)
        {
            if (!(y[k] >= cible && y[k - 1] < cible)) continue;
            double a = y[k - 1], b = y[k];
            double f = a > 0 && b > 0 ? Math.Log(cible / a) / Math.Log(b / a) : (cible - a) / (b - a);
            return (k - 1, double.IsFinite(f) ? Math.Clamp(f, 0, 1) : 0);
        }
        return null;
    }

    /// <summary>Valeur d'un vecteur au croisement (interpolation logarithmique si les deux valeurs sont positives, linéaire sinon).</summary>
    public static double Interp(double[] v, (int I, double F) c)
    {
        double a = v[c.I], b = v[c.I + 1];
        return a > 0 && b > 0 ? Math.Exp(Math.Log(a) + c.F * (Math.Log(b) - Math.Log(a))) : a + c.F * (b - a);
    }
    public static double InterpLin(double[] v, (int I, double F) c) => v[c.I] + c.F * (v[c.I + 1] - v[c.I]);

    /// <summary>Instant où y passe sous le seuil (y décroissant) à partir de t0 ; NaN s'il n'y passe pas.</summary>
    public static double PassageSous(double[] t, double[] y, double seuil, double t0)
    {
        for (int k = 1; k < y.Length; k++)
            if (t[k] >= t0 && y[k - 1] > seuil && y[k] <= seuil) return t[k - 1] + (t[k] - t[k - 1]) * (y[k - 1] - seuil) / (y[k - 1] - y[k]);
        return double.NaN;
    }
}
