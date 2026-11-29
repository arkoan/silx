namespace Silx.Etude.Datasheet;

/// <summary>
/// Extraction déterministe d'un modèle Gummel-Poon (.model NPN/PNP) à partir d'une fiche : Is (Vbe), Bf, Ikf, Ise (courbe hFE(Ic)),
/// Vaf (caractéristique de sortie), jonctions Cje/Cjc (Cibo, Cobo). Rb, Rc, Tf, Tr se calent ensuite par simulation, voir <see cref="GenerateurBjt"/>.
/// </summary>
public static class ExtracteurBjt
{
    public const double NeDef = 1.5, BrDef = 4, VafDef = 100, VjDef = 0.75, MjcDef = 0.33, MjeDef = 0.33;
    static double Vt(double tC) => ExtracteurDiode.Vt(tC);

    /// <summary>Gain statique du modèle (Is, Bf, Ikf, Ise, Ne, Vaf) au courant ic et à Vce. E = Is·e^(Vbe/Vt) : courant « idéal » de la jonction.</summary>
    public static (double Hfe, double Vbe) Hfe(double ic, double vce, double isv, double bf, double ikf, double ise, double ne, double vaf, double tC)
    {
        double vt = Vt(tC);
        double Vbe(double e) => vt * Math.Log(e / isv);
        double u = ic, e0 = u * (1 + (double.IsInfinity(ikf) ? 0 : u / ikf));
        double ea = Math.Max(0.1, 1 + (vce - Vbe(e0)) / vaf);        // effet Early sur le courant collecteur
        u = ic / ea; double e = u * (1 + (double.IsInfinity(ikf) ? 0 : u / ikf));
        double ib = e / bf + ise * Math.Pow(e / isv, 1 / ne);
        return (ic / ib, Vbe(e));
    }

    public static ExtractionDiode Extraire(FicheDatasheet f)
    {
        var p = new List<ParametreModele>(); var notes = new List<string>();
        double tC = f.TemperatureC, vt = Vt(tC);
        var T = f.Toutes.Where(v => v.Calage && v.Retenue != null).ToList();
        string Ref(ValeurDatasheet v) => TexteModele.Origine(v);

        // --- Vaf : droites Ic(Vce) à Ib constant, en zone active (Vce ≥ 1 V) ---
        double vaf = VafDef; bool vafCale = false;
        var groupes = T.Where(v => v.Est("Ic") && v.A("Vce") && v.A("Ib") && v.Condition("Vce", 0) >= 1).GroupBy(v => Math.Round(v.Condition("Ib", 0), 12)).Where(g => g.Select(x => x.Condition("Vce", 0)).Distinct().Count() >= 2).ToList();
        if (groupes.Count > 0)
        {
            var vs = new List<double>();
            foreach (var g in groupes)
            {
                var xs = g.Select(v => v.Condition("Vce", 0)).ToArray(); var ys = g.Select(v => v.Retenue!.Value).ToArray();
                double mx = xs.Average(), my = ys.Average();
                double b = xs.Zip(ys, (x, y) => (x - mx) * (y - my)).Sum() / xs.Sum(x => (x - mx) * (x - mx)); double a = my - b * mx;
                if (b > 0 && a > 0) vs.Add(a / b + 0.7);
            }
            if (vs.Count > 0) { vs.Sort(); vaf = Math.Clamp(vs[vs.Count / 2], 10, 2000); vafCale = true; }
        }
        if (vafCale) p.Add(new("Vaf", vaf, OrigineParametre.Calibre, $"pente de Ic(Vce) à Ib constant, {groupes.Count} groupe(s) de points"));
        else { p.Add(new("Vaf", vaf, OrigineParametre.Defaut, "défaut du gabarit (aucune caractéristique de sortie Ic(Vce))")); notes.Add("Vaf : aucune caractéristique de sortie, tension d'Early par défaut (100 V)."); }

        // --- Is : tension Vbe au plus faible courant (là où les chutes ohmiques sont négligeables) ---
        var vbes = T.Where(v => v.Est("Vbe") && v.A("Ic")).OrderBy(v => v.Condition("Ic", 0)).ToList();
        double isv = 1e-14; bool isCale = false; ValeurDatasheet? vbe0 = null;
        if (vbes.Count > 0)
        {
            vbe0 = vbes[0]; double ic = vbe0.Condition("Ic", 0), vce = vbe0.Condition("Vce", 5);
            double ea = Math.Max(0.1, 1 + (vce - vbe0.Retenue!.Value) / vaf);
            isv = ic / ea / Math.Exp(vbe0.Retenue!.Value / vt); isCale = true;
        }
        else notes.Add("Vbe : aucune tension base-émetteur dans la fiche : Is = 1e-14 A (défaut) ; Vbe simulé non fiable.");

        // --- Bf, Ikf, Ise : courbe hFE(Ic) ---
        var h = T.Where(v => v.Est("hFE") && v.A("Ic")).GroupBy(v => Math.Round(v.Condition("Ic", 0), 12)).Select(g => g.First()).OrderBy(v => v.Condition("Ic", 0)).ToList();
        double bf = 100, ikf = double.PositiveInfinity, ise = 0; bool ikfCale = false, iseCale = false;
        if (h.Count > 0)
        {
            var pts = h.Select(v => (Ic: v.Condition("Ic", 0), Vce: v.Condition("Vce", 5), H: v.Retenue!.Value)).ToList();
            double hmax = pts.Max(x => x.H);
            bool bas = pts.Count >= 2 && pts[0].H < 0.97 * hmax, haut = pts.Count >= 2 && pts[^1].H < 0.97 * hmax;
            if (pts.Count == 1 || (!bas && !haut))
            {
                bf = pts.Average(x => x.H / Math.Max(0.1, 1 + (x.Vce - 0.65) / vaf));   // gain « plat » : Bf = hFE corrigé de l'effet Early
                if (pts.Count == 1) notes.Add("hFE : un seul point. Ikf et Ise sont omis : le gain est supposé constant avec le courant (valable au voisinage de ce courant seulement).");
            }
            else
            {
                var libres = new List<string> { "Bf" }; if (haut) libres.Add("Ikf"); if (bas) libres.Add("Ise");
                double ikf0 = 1, ise0 = 1e-14;
                if (haut) { var l = pts[^1]; double qh = hmax / l.H; ikf0 = l.Ic / Math.Max(0.05, qh - 1); }
                if (bas) { var l = pts[0]; double e = l.Ic; ise0 = Math.Max(1e-17, (1 / l.H - 1 / hmax) * l.Ic / Math.Pow(e / isv, 1 / NeDef)); }
                double[] Ecrit(double[] x)
                {
                    int k = 1; double b = Math.Exp(x[0]), ik = haut ? Math.Exp(x[k++]) : double.PositiveInfinity, se = bas ? Math.Exp(x[k++]) : 0;
                    return [b, ik, se];
                }
                double Obj(double[] x)
                {
                    double pen = 0; int k = 1;
                    double lb = Math.Clamp(x[0], Math.Log(5), Math.Log(3000)); pen += Math.Abs(x[0] - lb) * 1e3;
                    double b = Math.Exp(lb), ik = double.PositiveInfinity, se = 0;
                    if (haut) { double l = Math.Clamp(x[k], Math.Log(1e-5), Math.Log(1e3)); pen += Math.Abs(x[k] - l) * 1e3; ik = Math.Exp(l); k++; }
                    if (bas) { double l = Math.Clamp(x[k], Math.Log(1e-17), Math.Log(1e-6)); pen += Math.Abs(x[k] - l) * 1e3; se = Math.Exp(l); k++; }
                    return pen + pts.Sum(q => { double e = Math.Log(Hfe(q.Ic, q.Vce, isv, b, ik, se, NeDef, vaf, tC).Hfe / q.H); return e * e; });
                }
                var x0 = new List<double> { Math.Log(hmax * 1.1) }; var pas = new List<double> { 0.3 };
                if (haut) { x0.Add(Math.Log(ikf0)); pas.Add(0.5); } if (bas) { x0.Add(Math.Log(ise0)); pas.Add(0.5); }
                var (best, _) = Optimiseur.NelderMead(Obj, x0.ToArray(), pas.ToArray());
                (best, _) = Optimiseur.NelderMead(Obj, best, pas.Select(s => s / 6).ToArray());
                var r = Ecrit(best); bf = Math.Clamp(r[0], 5, 3000); ikf = haut ? Math.Clamp(r[1], 1e-5, 1e3) : ikf; ise = bas ? Math.Clamp(r[2], 1e-17, 1e-6) : 0;
                ikfCale = haut; iseCale = bas;
                if (pts.Count == 2) notes.Add($"hFE : deux points : seul l'effet visible ({(haut ? "chute à fort courant → Ikf" : "chute à faible courant → Ise")}) est calé.");
            }
        }
        else notes.Add("hFE : aucun gain dans la fiche : Bf = 100 (défaut), à ne pas utiliser tel quel.");
        string srcH = string.Join(" ; ", h.Take(4).Select(Ref)) + (h.Count > 4 ? $" … ({h.Count} points)" : "");
        if (isCale) p.Add(new("Is", isv, OrigineParametre.Calibre, Ref(vbe0!) + " (Is = Ic / e^(Vbe/Vt), effet Early corrigé ; affiné par simulation)"));
        else p.Add(new("Is", isv, OrigineParametre.Defaut, "défaut du gabarit (aucun Vbe)"));
        p.Add(new("Bf", bf, h.Count > 0 ? OrigineParametre.Calibre : OrigineParametre.Defaut, h.Count > 0 ? srcH : "défaut du gabarit (aucun hFE)"));
        p.Add(new("Ikf", ikf, ikfCale ? OrigineParametre.Calibre : OrigineParametre.Defaut, ikfCale ? srcH : "∞ : pas de chute du gain à fort courant dans la fiche"));
        p.Add(new("Ise", ise, iseCale ? OrigineParametre.Calibre : OrigineParametre.Defaut, iseCale ? srcH : "0 : pas de chute du gain à faible courant dans la fiche"));
        p.Add(new("Ne", NeDef, OrigineParametre.Defaut, "défaut du gabarit (1,5)"));
        p.Add(new("Br", BrDef, OrigineParametre.Defaut, "défaut du gabarit (gain inverse 4, aucune donnée dans la fiche)"));

        // --- Jonctions ---
        (double Cjo, double Vj, double M, bool Cale)? Jonction(string grandeur, string cond, double mDef, string nom, out string src)
        {
            var q = T.Where(v => v.Est(grandeur) && v.A(cond)).Select(v => (Vr: v.Condition(cond, 0), C: v.Retenue!.Value)).ToList();
            src = string.Join(" ; ", T.Where(v => v.Est(grandeur) && v.A(cond)).Take(3).Select(Ref));
            if (q.Count == 0) return null;
            var r = Calage.Jonction(q, VjDef, mDef);
            if (q.Count > 1 || true) notes.Add($"{nom} : {r.Note}.");
            return (r.Cjo, r.Vj, r.M, true);
        }
        var jc = Jonction("Cobo", "Vcb", MjcDef, "Cobo (Cjc, Vjc, Mjc)", out var srcC);
        var je = Jonction("Cibo", "Veb", MjeDef, "Cibo (Cje, Vje, Mje)", out var srcE);
        if (jc is { } c) { p.Add(new("Cjc", c.Cjo, OrigineParametre.Calibre, srcC)); p.Add(new("Vjc", c.Vj, c.Vj == VjDef ? OrigineParametre.Defaut : OrigineParametre.Calibre, c.Vj == VjDef ? "défaut (0,75)" : srcC)); p.Add(new("Mjc", c.M, c.M == MjcDef ? OrigineParametre.Defaut : OrigineParametre.Calibre, c.M == MjcDef ? "défaut (0,33)" : srcC)); }
        else { p.Add(new("Cjc", 0, OrigineParametre.Defaut, "0 : aucune capacité Cobo dans la fiche")); notes.Add("Cobo : absent, Cjc = 0."); }
        if (je is { } e2) { p.Add(new("Cje", e2.Cjo, OrigineParametre.Calibre, srcE)); p.Add(new("Vje", e2.Vj, e2.Vj == VjDef ? OrigineParametre.Defaut : OrigineParametre.Calibre, e2.Vj == VjDef ? "défaut (0,75)" : srcE)); p.Add(new("Mje", e2.M, e2.M == MjeDef ? OrigineParametre.Defaut : OrigineParametre.Calibre, e2.M == MjeDef ? "défaut (0,33)" : srcE)); }
        else if (jc is { } c2) { p.Add(new("Cje", 2 * c2.Cjo, OrigineParametre.Defaut, "2 × Cjc (aucune capacité Cibo dans la fiche : valeur typique)")); p.Add(new("Vje", VjDef, OrigineParametre.Defaut, "défaut (0,75)")); p.Add(new("Mje", MjeDef, OrigineParametre.Defaut, "défaut (0,33)")); notes.Add("Cibo : absent, Cje = 2 × Cjc (hypothèse du gabarit)."); }
        else { p.Add(new("Cje", 0, OrigineParametre.Defaut, "0 : aucune capacité dans la fiche")); }
        return new ExtractionDiode(p, notes, tC);
    }
}
