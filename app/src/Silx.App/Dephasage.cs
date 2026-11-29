using System.Numerics;
namespace Silx.App;

/// <summary>
/// Déphasage entre deux signaux. Convention oscilloscope et Bode : φ négatif = signal en retard sur la référence,
/// ramené dans ]−180° ; 180°]. Manuel : à partir d'un écart de temps entre curseurs et d'une période.
/// Automatique : projection des deux signaux sur la fondamentale de la référence, sur un nombre entier de périodes
/// (la seconde moitié de la simulation, pour laisser passer le régime transitoire), insensible au bruit et à la distorsion.
/// </summary>
public static class Dephasage
{
    /// <summary>Angle ramené dans ]−180° ; 180°].</summary>
    public static double Ramener(double deg)
    {
        double r = deg % 360;
        if (r <= -180) r += 360; else if (r > 180) r -= 360;
        return r;
    }

    /// <summary>φ (degrés) d'un signal décalé de dt (positif : en retard) sur une période T.</summary>
    public static double DepuisEcart(double dt, double periode) => Ramener(-360 * dt / periode);

    /// <summary>Instants des passages montants par la valeur moyenne (interpolés).</summary>
    public static List<double> MonteesParLaMoyenne(double[] t, double[] v)
    {
        var res = new List<double>();
        if (t.Length < 3) return res;
        double aire = 0;
        for (int i = 1; i < t.Length; i++) aire += 0.5 * (v[i] + v[i - 1]) * (t[i] - t[i - 1]);
        double moy = aire / Math.Max(t[^1] - t[0], 1e-30);
        // Hystérésis de ±10 % de l'excursion : le bruit autour de la moyenne ne compte pas pour des passages.
        double h = 0.1 * (v.Max() - v.Min());
        if (!(h > 0)) return res;
        bool haut = v[0] > moy; double dernier = double.NaN;
        for (int i = 1; i < t.Length; i++)
        {
            if (v[i - 1] < moy && v[i] >= moy) dernier = t[i - 1] + (moy - v[i - 1]) / (v[i] - v[i - 1]) * (t[i] - t[i - 1]);
            if (!haut && v[i] >= moy + h) { haut = true; if (!double.IsNaN(dernier)) res.Add(dernier); }
            else if (haut && v[i] <= moy - h) haut = false;
        }
        return res;
    }

    /// <summary>Période d'un signal périodique (moyenne des dernières périodes complètes), null s'il en a moins de deux.</summary>
    public static double? Periode(double[] t, double[] v)
    {
        var m = MonteesParLaMoyenne(t, v);
        if (m.Count < 3) return null;
        // Seconde moitié des montées : le régime établi.
        int i0 = m.Count / 2 >= 2 && m.Count - m.Count / 2 >= 3 ? m.Count / 2 : 0;
        return (m[^1] - m[i0]) / (m.Count - 1 - i0);
    }

    /// <summary>Composante complexe à la fréquence f, intégrée (trapèzes) sur [t0, t1].</summary>
    static Complex Projection(double[] t, double[] v, double f, double t0, double t1)
    {
        Complex s = 0; double w = 2 * Math.PI * f;
        int i = Array.BinarySearch(t, t0); i = i >= 0 ? i : Math.Max(0, ~i - 1);
        for (; i < t.Length - 1 && t[i] < t1; i++)
        {
            double a = Math.Max(t[i], t0), b = Math.Min(t[i + 1], t1);
            if (b <= a) continue;
            double va = Interp(t, v, i, a), vb = Interp(t, v, i, b);
            s += 0.5 * (b - a) * (va * Complex.FromPolarCoordinates(1, -w * a) + vb * Complex.FromPolarCoordinates(1, -w * b));
        }
        return s;
    }
    static double Interp(double[] t, double[] v, int i, double x) => t[i + 1] == t[i] ? v[i] : v[i] + (x - t[i]) / (t[i + 1] - t[i]) * (v[i + 1] - v[i]);

    /// <summary>
    /// Déphasage automatique de v sur la référence (mêmes instants ou non) : φ en degrés, Δt correspondant (positif : retard),
    /// période T de la référence. Null si la référence n'est pas périodique, si v n'a pas de fondamentale à cette fréquence
    /// ou si sa propre fréquence en diffère de plus de 1 %.
    /// </summary>
    public static (double Phi, double Dt, double T)? Automatique(double[] tRef, double[] vRef, double[] t, double[] v)
    {
        if (Periode(tRef, vRef) is not { } T || !(T > 0)) return null;
        if (Periode(t, v) is { } Tv && Math.Abs(Tv - T) > 0.01 * T) return null;
        double fin = Math.Min(tRef[^1], t[^1]), debut = Math.Max(tRef[0], t[0]);
        int n = (int)Math.Floor((fin - debut) / T / 2);   // seconde moitié, nombre entier de périodes
        if (n < 1) { n = (int)Math.Floor((fin - debut) / T); if (n < 1) return null; }
        double t0 = fin - n * T;
        var cr = Projection(tRef, vRef, 1 / T, t0, fin);
        var cv = Projection(t, v, 1 / T, t0, fin);
        double ampRef = 2 * cr.Magnitude / (n * T), ampV = 2 * cv.Magnitude / (n * T);
        double crete = Math.Max(Math.Abs(v.Max()), Math.Abs(v.Min()));
        if (!(ampRef > 0) || !(ampV > 1e-3 * Math.Max(crete, 1e-12))) return null;
        double phi = Ramener((cv.Phase - cr.Phase) * 180 / Math.PI);
        return (phi, -phi / 360 * T, T);
    }
}
