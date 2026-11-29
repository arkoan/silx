namespace Silx.Etude.Datasheet;

public enum OrigineParametre { Calibre, Defaut }

/// <summary>Un paramètre du .model, avec d'où il vient (calé sur quelles valeurs, ou valeur par défaut du gabarit).</summary>
public sealed record ParametreModele(string Nom, double Valeur, OrigineParametre Origine, string Detail);

public sealed record ExtractionDiode(IReadOnlyList<ParametreModele> Parametres, IReadOnlyList<string> Notes, double TemperatureC)
{
    public double? Valeur(string nom) => Parametres.FirstOrDefault(p => p.Nom.Equals(nom, StringComparison.OrdinalIgnoreCase))?.Valeur;
}

/// <summary>
/// Extraction déterministe des paramètres d'un .model D à partir des valeurs d'une fiche (Vf, Cj, Vbr). Aucun calcul par une IA :
/// formules de Shockley et de capacité de jonction, ajustement de Nelder-Mead à départ fixé. Le temps de recouvrement (TT) se cale
/// par simulation, voir <see cref="GenerateurDiode"/>.
/// </summary>
public static class ExtracteurDiode
{
    /// <summary>N par défaut quand les valeurs ne permettent pas de le déterminer (hypothèse : diode de signal au silicium).</summary>
    public const double NDefaut = 1.5, VjDefaut = 0.7, MDefaut = 0.5;

    public static double Vt(double tC) => 8.617333262e-5 * (tC + 273.15);

    /// <summary>Tension directe du modèle (Shockley + résistance série) au courant i.</summary>
    public static double Vf(double i, double is_, double n, double rs, double tC) => n * Vt(tC) * Math.Log(i / is_ + 1) + i * rs;

    public static double Cj(double vr, double cjo, double vj, double m) => cjo / Math.Pow(1 + vr / vj, m);

    public static ExtractionDiode Extraire(FicheDatasheet f)
    {
        var p = new List<ParametreModele>(); var notes = new List<string>();
        double tC = f.TemperatureC;
        ExtraireVf(f, tC, p, notes);
        ExtraireCj(f, p, notes);
        ExtraireClaquage(f, p, notes);
        return new ExtractionDiode(p, notes, tC);
    }

    static string Ref(ValeurDatasheet v) => $"{v.Grandeur}{(v.A("If") ? $" à {Fmt.Si(v.Condition("If", 0))}A" : v.A("Vr") ? $" à {Fmt.Si(v.Condition("Vr", 0))}V" : "")} ({v.Retenue_Libelle}{(v.Page is { } pg ? $", p.{pg}" : "")})";

    static void ExtraireVf(FicheDatasheet f, double tC, List<ParametreModele> p, List<string> notes)
    {
        var pts = f.Valeurs.Where(v => v.Grandeur.Equals(GrandeurDiode.Vf, StringComparison.OrdinalIgnoreCase) && v.Calage && v.Retenue != null && v.A("If"))
            .Select(v => (I: v.Condition("If", 0), V: v.Retenue!.Value, Src: v)).OrderBy(x => x.I).ToList();
        // Deux valeurs au même courant : on garde la première.
        pts = pts.GroupBy(x => x.I).Select(g => g.First()).ToList();
        string src = string.Join(" ; ", pts.Select(x => Ref(x.Src)));
        double vt = Vt(tC);
        foreach (var x in pts.Where(x => x.Src.Retenue_Libelle != "typ").Take(1))
            notes.Add($"Vf : valeur {x.Src.Retenue_Libelle} utilisée (pas de typique) : le modèle suit le pire cas publié, pas le comportement typique.");
        double isv, n, rs;
        if (pts.Count == 1)
        {
            n = NDefaut; rs = 0; isv = pts[0].I / (Math.Exp(pts[0].V / (n * vt)) - 1);
            notes.Add("Vf : un seul point. N (1,5) est une valeur par défaut et Rs = 0 : le modèle n'est fiable qu'au voisinage de ce courant.");
            p.Add(new("Is", isv, OrigineParametre.Calibre, $"{src}, avec N par défaut"));
            p.Add(new("N", n, OrigineParametre.Defaut, "défaut du gabarit (un seul point Vf)"));
            p.Add(new("Rs", rs, OrigineParametre.Defaut, "0 (un seul point Vf)"));
            return;
        }
        if (pts.Count == 2)
        {
            var (a, b) = (pts[0], pts[1]);
            n = NDefaut;
            rs = (b.V - a.V - n * vt * Math.Log(b.I / a.I)) / (b.I - a.I);   // N fixé : les deux points donnent Rs puis Is
            if (rs >= 0)
            {
                isv = a.I / (Math.Exp((a.V - a.I * rs) / (n * vt)) - 1);
                notes.Add("Vf : deux points. N (1,5) est une valeur par défaut ; Is et Rs sont calés sur les deux points.");
                p.Add(new("Is", isv, OrigineParametre.Calibre, src)); p.Add(new("N", n, OrigineParametre.Defaut, "défaut du gabarit (deux points Vf)")); p.Add(new("Rs", rs, OrigineParametre.Calibre, src));
            }
            else
            {
                rs = 0; n = (b.V - a.V) / (vt * Math.Log(b.I / a.I));
                n = Math.Clamp(n, 1.0, 2.5); isv = a.I / (Math.Exp(a.V / (n * vt)) - 1);
                notes.Add("Vf : deux points, pente inférieure à celle de N = 1,5 : Rs = 0 et N est calé sur la pente.");
                p.Add(new("Is", isv, OrigineParametre.Calibre, src)); p.Add(new("N", n, OrigineParametre.Calibre, src)); p.Add(new("Rs", 0, OrigineParametre.Defaut, "0 (pente faible)"));
            }
            return;
        }
        // Trois points ou plus : ajustement de (ln Is, N, Rs) sur l'erreur relative de Vf.
        var (p0, pn) = (pts[0], pts[^1]);
        double n0 = Math.Clamp((pn.V - p0.V) / (vt * Math.Log(pn.I / p0.I)), 1.0, 2.0);
        double[] x0 = [Math.Log(p0.I / (Math.Exp(p0.V / (n0 * vt)) - 1)), n0, 0.1];
        double Obj(double[] x)
        {
            double lis = x[0], nn = x[1], r = x[2];
            double pen = 0;
            if (nn < 1) { pen += (1 - nn) * 1e3; nn = 1; } if (nn > 2.5) { pen += (nn - 2.5) * 1e3; nn = 2.5; }
            if (r < 0) { pen += -r * 1e3; r = 0; } if (r > 100) { pen += (r - 100) * 1e3; r = 100; }
            if (lis < Math.Log(1e-20)) { pen += (Math.Log(1e-20) - lis) * 1e3; lis = Math.Log(1e-20); }
            if (lis > Math.Log(1e-3)) { pen += (lis - Math.Log(1e-3)) * 1e3; lis = Math.Log(1e-3); }
            return pen + pts.Sum(q => { double e = (Vf(q.I, Math.Exp(lis), nn, r, tC) - q.V) / q.V; return e * e; });
        }
        var (best, _) = Optimiseur.NelderMead(Obj, x0, [1.0, 0.2, 0.5]);
        // Relance depuis le résultat : évite un arrêt prématuré sur un simplexe aplati.
        (best, _) = Optimiseur.NelderMead(Obj, best, [0.3, 0.05, 0.2]);
        isv = Math.Exp(best[0]); n = Math.Clamp(best[1], 1, 2.5); rs = Math.Clamp(best[2], 0, 100);
        p.Add(new("Is", isv, OrigineParametre.Calibre, src)); p.Add(new("N", n, OrigineParametre.Calibre, src)); p.Add(new("Rs", rs, OrigineParametre.Calibre, src));
    }

    static void ExtraireCj(FicheDatasheet f, List<ParametreModele> p, List<string> notes)
    {
        var pts = f.Valeurs.Where(v => v.Grandeur.Equals(GrandeurDiode.Cj, StringComparison.OrdinalIgnoreCase) && v.Calage && v.Retenue != null && v.A("Vr"))
            .Select(v => (Vr: v.Condition("Vr", 0), C: v.Retenue!.Value, Src: v)).OrderBy(x => x.Vr).GroupBy(x => x.Vr).Select(g => g.First()).ToList();
        if (pts.Count == 0)
        {
            notes.Add("Cj : aucune capacité de jonction dans la fiche : Cjo = 0, la capacité n'est pas modélisée.");
            p.Add(new("Cjo", 0, OrigineParametre.Defaut, "aucune valeur de capacité")); return;
        }
        string src = string.Join(" ; ", pts.Select(x => Ref(x.Src)));
        if (pts.Count == 1)
        {
            var a = pts[0];
            p.Add(new("Cjo", a.C * Math.Pow(1 + a.Vr / VjDefaut, MDefaut), OrigineParametre.Calibre, $"{src}, avec Vj et M par défaut"));
            p.Add(new("Vj", VjDefaut, OrigineParametre.Defaut, "défaut du gabarit (une seule capacité)"));
            p.Add(new("M", MDefaut, OrigineParametre.Defaut, "défaut du gabarit (une seule capacité)"));
            notes.Add("Cj : un seul point. Vj (0,7 V) et M (0,5) sont des valeurs par défaut : la capacité n'est juste qu'à cette tension.");
            return;
        }
        if (pts.Count == 2)
        {
            var (a, b) = (pts[0], pts[1]);
            double m = Math.Log(a.C / b.C) / Math.Log((1 + b.Vr / VjDefaut) / (1 + a.Vr / VjDefaut));
            string note = "";
            if (!double.IsFinite(m) || m < 0.1 || m > 1.0) { m = Math.Clamp(double.IsFinite(m) ? m : MDefaut, 0.1, 1.0); note = " (M ramené dans [0,1 ; 1])"; }
            p.Add(new("Cjo", a.C * Math.Pow(1 + a.Vr / VjDefaut, m), OrigineParametre.Calibre, src));
            p.Add(new("Vj", VjDefaut, OrigineParametre.Defaut, "défaut du gabarit (deux capacités)"));
            p.Add(new("M", m, OrigineParametre.Calibre, src + note));
            notes.Add("Cj : deux points. Vj (0,7 V) est une valeur par défaut ; M est calé sur le rapport des deux capacités." + note);
            return;
        }
        double Obj(double[] x)
        {
            double lc = x[0], vj = x[1], m = x[2], pen = 0;
            if (vj < 0.2) { pen += (0.2 - vj) * 1e3; vj = 0.2; } if (vj > 1.5) { pen += (vj - 1.5) * 1e3; vj = 1.5; }
            if (m < 0.1) { pen += (0.1 - m) * 1e3; m = 0.1; } if (m > 1.0) { pen += (m - 1.0) * 1e3; m = 1.0; }
            return pen + pts.Sum(q => { double e = Math.Log(Cj(q.Vr, Math.Exp(lc), vj, m) / q.C); return e * e; });
        }
        var (best, _) = Optimiseur.NelderMead(Obj, [Math.Log(pts[0].C * 1.2), VjDefaut, MDefaut], [0.3, 0.2, 0.1]);
        (best, _) = Optimiseur.NelderMead(Obj, best, [0.05, 0.05, 0.03]);
        p.Add(new("Cjo", Math.Exp(best[0]), OrigineParametre.Calibre, src));
        p.Add(new("Vj", Math.Clamp(best[1], 0.2, 1.5), OrigineParametre.Calibre, src));
        p.Add(new("M", Math.Clamp(best[2], 0.1, 1.0), OrigineParametre.Calibre, src));
    }

    static void ExtraireClaquage(FicheDatasheet f, List<ParametreModele> p, List<string> notes)
    {
        var v = f.Valeurs.FirstOrDefault(x => x.Grandeur.Equals(GrandeurDiode.Vbr, StringComparison.OrdinalIgnoreCase) && x.Calage && x.Retenue != null);
        if (v == null) { notes.Add("Vbr : pas de tension de claquage : le modèle n'a pas de claquage."); return; }
        double ibv = v.Condition("Ir", 1e-4);
        p.Add(new("Bv", v.Retenue!.Value, OrigineParametre.Calibre, $"{Ref(v)}"));
        p.Add(new("Ibv", ibv, OrigineParametre.Calibre, $"courant de test du claquage{(v.A("Ir") ? "" : " (100 µA par défaut)")}"));
    }
}
