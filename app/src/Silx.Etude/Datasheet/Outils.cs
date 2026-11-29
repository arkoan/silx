using System.Text;
using Silx.Core.Raw;
namespace Silx.Etude.Datasheet;

public enum EtatCalage { Trouve, Plancher, Plafond, NonConcluant }

/// <summary>Outils partagés par les générateurs de modèles : recherche d'un paramètre par dichotomie, ajustement de jonction, lecture des résultats ngspice.</summary>
public static class Calage
{
    /// <summary>
    /// Cherche x dans [bas, haut] tel que g(x) = 0, g étant monotone (écart relatif moyen entre le simulé et la datasheet).
    /// Plancher : g(bas) a déjà dépassé la cible (le modèle ne peut pas descendre plus bas) ; Plafond : g(haut) ne l'atteint pas.
    /// Recherche logarithmique si bas &gt; 0, linéaire sinon.
    /// </summary>
    public static async Task<(double X, EtatCalage Etat)> DichotomieAsync(Func<double, Task<double>> g, double bas, double haut, bool croissante, double tolerance = 0.003, int maxIter = 40)
    {
        double s(double v) => croissante ? v : -v;
        double gb = await g(bas);
        if (double.IsNaN(gb)) return (bas, EtatCalage.NonConcluant);
        if (s(gb) >= 0) return (bas, EtatCalage.Plancher);
        double gh = await g(haut);
        if (double.IsNaN(gh)) gh = croissante ? 1 : -1;   // essai non concluant à la borne haute (ex. le phénomène dure plus que la simulation) : la cible est supposée en deçà
        if (s(gh) <= 0) return (haut, EtatCalage.Plafond);
        double lo = bas, hi = haut;
        for (int i = 0; i < maxIter; i++)
        {
            double mid = lo > 0 ? Math.Sqrt(lo * hi) : (lo + hi) / 2;
            if (lo == 0 && i == 0) mid = hi / 1000;
            double gm = await g(mid);
            if (double.IsNaN(gm)) { hi = mid; continue; }
            if (Math.Abs(gm) <= tolerance) return (mid, EtatCalage.Trouve);
            if (s(gm) < 0) lo = mid; else hi = mid;
        }
        return (lo > 0 ? Math.Sqrt(lo * hi) : (lo + hi) / 2, EtatCalage.Trouve);
    }

    /// <summary>Ajuste (Cjo, Vj, M) d'une jonction à partir de points (tension inverse, capacité). Mêmes règles que la diode : 1 point, 2 points, 3 points ou plus.</summary>
    public static (double Cjo, double Vj, double M, string Note, bool VjMDefaut, bool MCalibre) Jonction(IReadOnlyList<(double Vr, double C)> points, double vjDef, double mDef)
    {
        var pts = points.OrderBy(p => p.Vr).GroupBy(p => p.Vr).Select(g => g.First()).ToList();
        if (pts.Count == 1)
            return (pts[0].C * Math.Pow(1 + pts[0].Vr / vjDef, mDef), vjDef, mDef, "un seul point : Vj et M par défaut", true, false);
        if (pts.Count == 2)
        {
            var (a, b) = (pts[0], pts[1]);
            double m = Math.Log(a.C / b.C) / Math.Log((1 + b.Vr / vjDef) / (1 + a.Vr / vjDef));
            string n = "deux points : Vj par défaut, M calé";
            if (!double.IsFinite(m) || m < 0.1 || m > 1.0) { m = Math.Clamp(double.IsFinite(m) ? m : mDef, 0.1, 1.0); n += " (M ramené dans [0,1 ; 1])"; }
            return (a.C * Math.Pow(1 + a.Vr / vjDef, m), vjDef, m, n, true, true);
        }
        double Obj(double[] x)
        {
            double lc = x[0], vj = x[1], m = x[2], pen = 0;
            if (vj < 0.2) { pen += (0.2 - vj) * 1e3; vj = 0.2; } if (vj > 1.5) { pen += (vj - 1.5) * 1e3; vj = 1.5; }
            if (m < 0.1) { pen += (0.1 - m) * 1e3; m = 0.1; } if (m > 1.0) { pen += (m - 1.0) * 1e3; m = 1.0; }
            return pen + pts.Sum(q => { double e = Math.Log(Math.Exp(lc) / Math.Pow(1 + q.Vr / vj, m) / q.C); return e * e; });
        }
        var (best, _) = Optimiseur.NelderMead(Obj, [Math.Log(pts[0].C * 1.2), vjDef, mDef], [0.3, 0.2, 0.1]);
        (best, _) = Optimiseur.NelderMead(Obj, best, [0.05, 0.05, 0.03]);
        return (Math.Exp(best[0]), Math.Clamp(best[1], 0.2, 1.5), Math.Clamp(best[2], 0.1, 1.0), "trois points ou plus : Cjo, Vj et M calés", false, true);
    }

    public static double Cj(double vr, double cjo, double vj, double m) => cjo / Math.Pow(1 + vr / vj, m);
}

/// <summary>Lecture des résultats ngspice avec les variantes d'écriture des noms (« a », « v(a) », « v1#branch », « i(v1) »).</summary>
public static class Sim
{
    public static double[] Vec(RawFile raw, params string[] noms)
    {
        foreach (var n in noms) if (raw.Variables.Any(v => string.Equals(v.Name, n, StringComparison.OrdinalIgnoreCase))) return raw.Vector(n);
        return raw.Vector(noms[0]);
    }
    public static double[] Imag(RawFile raw, params string[] noms)
    {
        foreach (var n in noms) if (raw.Variables.Any(v => string.Equals(v.Name, n, StringComparison.OrdinalIgnoreCase))) return raw.Imaginary(n);
        return raw.Imaginary(noms[0]);
    }
    public static double[] Mag(RawFile raw, params string[] noms)
    {
        var re = Vec(raw, noms); var im = Imag(raw, noms);
        return re.Select((r, i) => Math.Sqrt(r * r + im[i] * im[i])).ToArray();
    }
    /// <summary>Courant d'une source de tension (« V2 ») : ngspice l'écrit « v2#branch » ou « i(v2) ».</summary>
    public static double[] Branche(RawFile raw, string source) => Vec(raw, source.ToLowerInvariant() + "#branch", $"i({source.ToLowerInvariant()})");
    public static string Ligne(IEnumerable<ParametreModele> p) => string.Join(" ", p.Where(x => double.IsFinite(x.Valeur)).Select(x => $"{x.Nom}={Fmt.Spice(x.Valeur)}"));
}

public sealed record MesureSim(double Valeur, double Tolerance, bool Informatif = false, string? Commentaire = null);

/// <summary>Validation partagée : chaque valeur de la fiche est simulée par la famille (fonction fournie) puis comparée.</summary>
public static class ValidationGenerique
{
    public static async Task<RapportValidation> ValiderAsync(FicheDatasheet fiche, IReadOnlyList<ParametreModele> p, IList<string> notes, string descriptionModele,
        Func<ValeurDatasheet, Task<MesureSim?>> mesurer)
    {
        var lignes = new List<LigneValidation>();
        foreach (var v in fiche.Toutes.Where(x => x.EnValidation))
        {
            var def = Catalogue.Trouver(fiche.Famille, v.Grandeur)!;
            double? cible = v.Retenue;
            string role = (v.Calage ? "calage" : "contrôle") + (v.LueSurFigure ? " figure" : "");
            string plage = v.Min != null && v.Max != null ? $"{Fmt.Si(v.Min.Value)}…{Fmt.Si(v.Max.Value)}" : "";
            string refer = $"{(v.Page is { } pg ? $"p.{pg}" : "")}{(v.Statut == StatutValeur.Saisi ? "" : $" {v.Statut.ToString().ToLowerInvariant()}")}".Trim();
            double sim = double.NaN; double t = 0; string? com = null; bool info = def.Informatif;
            try
            {
                var m = await mesurer(v);
                if (m == null) { info = true; com = "non simulé par ce gabarit"; }
                else { sim = m.Valeur; t = m.Tolerance; info |= m.Informatif; com = m.Commentaire; }
            }
            catch (Exception ex) when (ex is Silx.Core.Simulation.NgspiceException or KeyNotFoundException or InvalidOperationException)
            { com = "simulation impossible : " + ex.Message.Split('\n')[0]; sim = double.NaN; }
            if (v.LueSurFigure) t = Math.Max(t, 2 * (v.Incertitude ?? 0.08));
            double? ecart = double.IsNaN(sim) || cible == null || cible == 0 ? null : (sim - cible.Value) / cible.Value;
            var verdict = info && !double.IsNaN(sim) ? VerdictValidation.Informatif : info ? VerdictValidation.Informatif : double.IsNaN(sim) ? VerdictValidation.Impossible : Math.Abs(ecart ?? 1) <= t ? VerdictValidation.Ok : VerdictValidation.HorsTolerance;
            if (!info && double.IsNaN(sim)) verdict = VerdictValidation.Impossible;
            lignes.Add(new LigneValidation(def.Nom, v.ConditionsTexte(), refer, cible, double.IsNaN(sim) ? null : sim, ecart, t, verdict, role + (cible != null ? $" ({v.Retenue_Libelle})" : ""), com, def.Unite, plage.Length > 0 ? plage : null));
        }
        var non = p.Where(x => x.Origine == OrigineParametre.Defaut).Select(x => x.Nom).ToList();
        if (!lignes.Any(l => l.Role.StartsWith("contrôle")))
            notes.Add("Aucune valeur de contrôle : les écarts ci-dessus ne portent que sur les points qui ont servi au calage, ils ne prouvent pas que le modèle est juste ailleurs.");
        notes.Add($"Simulé avec ngspice à {Fmt.Si(fiche.TemperatureC)} °C ({descriptionModele}).");
        bool ok = lignes.Where(l => l.Verdict != VerdictValidation.Informatif).All(l => l.Verdict == VerdictValidation.Ok) && lignes.Any(l => l.Verdict == VerdictValidation.Ok);
        return new RapportValidation(ok ? StatutModele.Valide : StatutModele.Ecarts, lignes, non, notes.ToList());
    }
}

/// <summary>Texte de modèle partagé : en-tête de provenance puis ligne(s) du modèle.</summary>
public static class TexteModele
{
    public static string Entete(FicheDatasheet f, string nom, string typeLibelle, IReadOnlyList<ParametreModele> p, RapportValidation r, string version)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"* {nom} — modèle de {typeLibelle} généré par Silx à partir d'une datasheet, NON OFFICIEL");
        sb.AppendLine($"* Source : {f.Source.Document}{(f.Source.Revision != null ? $" rév. {f.Source.Revision}" : "")}{(f.Source.Sha256 != null ? $" (sha256 {f.Source.Sha256[..Math.Min(12, f.Source.Sha256.Length)]}…)" : "")}{(f.Variante != null ? $", variante {f.Variante}" : "")}");
        sb.AppendLine($"* Gabarit {version}, calé à {Fmt.Si(f.TemperatureC)} °C, généré le {DateTime.UtcNow:yyyy-MM-dd}. Validation : {(r.Statut == StatutModele.Valide ? "validé" : "ÉCARTS")} ({r.Resume}).");
        foreach (var x in p)
            sb.AppendLine($"* {x.Nom} = {(double.IsFinite(x.Valeur) ? Fmt.Spice(x.Valeur) : "∞")} : {(x.Origine == OrigineParametre.Defaut ? "défaut — " : "calibré — ")}{x.Detail}");
        return sb.ToString();
    }

    public static string Origine(ValeurDatasheet v) =>
        $"{v.Grandeur}{(v.Conditions.Count > 0 ? " (" + v.ConditionsTexte() + ")" : "")} ({v.Retenue_Libelle}{(v.LueSurFigure ? ", figure" : "")}{(v.Page is { } pg ? $", p.{pg}" : "")})";
}
