namespace Silx.Etude.Datasheet;

/// <summary>
/// Extraction déterministe d'un MOSFET de niveau 1 : seuil et gain (Vth, Id(Vgs), gfs, Rds), pente de sortie (Lambda), capacités Ciss/Coss/Crss
/// et diode de corps (Vsd). La résistance externe de drain se cale ensuite par simulation sur Rds(on), voir <see cref="GenerateurMosfet"/>.
/// </summary>
public static class ExtracteurMosfet
{
    public const double IdSeuilDefaut = 250e-6;
    public const double VjDiodeDef = 0.7, MDiodeDef = 0.5;

    public static ExtractionDiode Extraire(FicheDatasheet f)
    {
        var p = new List<ParametreModele>(); var notes = new List<string>();
        var T = f.Toutes.Where(v => v.Calage && v.Retenue != null).ToList();
        string Ref(ValeurDatasheet v) => TexteModele.Origine(v);

        var vth = T.FirstOrDefault(v => v.Est("Vth"));
        double idth = vth?.Condition("Id", IdSeuilDefaut) ?? IdSeuilDefaut;
        if (vth != null && !vth.A("Id")) notes.Add($"Vth : courant de seuil non précisé, {Fmt.Si(IdSeuilDefaut)}A supposé (usage courant des fabricants).");
        double vthEst = vth?.Retenue ?? 0;

        // --- Lambda : pente de Id(Vds) à Vgs constant, en saturation (Vds ≥ Vgs − Vth + 0,5 V) ---
        var idPts = T.Where(v => v.Est("Id") && v.A("Vgs") && v.A("Vds")).ToList();
        var lam = new List<double>();
        foreach (var g in idPts.GroupBy(v => Math.Round(v.Condition("Vgs", 0), 3)))
        {
            var q = g.Where(v => v.Condition("Vds", 0) >= v.Condition("Vgs", 0) - vthEst + 0.5).OrderBy(v => v.Condition("Vds", 0)).ToList();
            if (q.Select(v => v.Condition("Vds", 0)).Distinct().Count() < 2) continue;
            var xs = q.Select(v => v.Condition("Vds", 0)).ToArray(); var ys = q.Select(v => v.Retenue!.Value).ToArray();
            double mx = xs.Average(), my = ys.Average();
            double b = xs.Zip(ys, (x, y) => (x - mx) * (y - my)).Sum() / xs.Sum(x => (x - mx) * (x - mx)), a = my - b * mx;
            if (a > 0 && b > 0) lam.Add(b / a);
        }
        double lambda = 0;
        if (lam.Count > 0) { lam.Sort(); lambda = Math.Min(lam[lam.Count / 2], 0.5); p.Add(new("Lambda", lambda, OrigineParametre.Calibre, "pente de Id(Vds) en saturation")); }
        else p.Add(new("Lambda", 0, OrigineParametre.Defaut, "0 : aucune caractéristique de sortie Id(Vds) à Vgs fixé"));

        // --- Points de saturation : (Vgs, Id) ---
        var sat = new List<(double Vgs, double Id, ValeurDatasheet Src)>();
        if (vth != null) sat.Add((vth.Retenue!.Value, idth / (1 + lambda * vth.Retenue!.Value), vth));
        foreach (var v in idPts)
            if (vth == null || v.Condition("Vds", 0) >= v.Condition("Vgs", 0) - vthEst) sat.Add((v.Condition("Vgs", 0), v.Retenue!.Value / (1 + lambda * v.Condition("Vds", 0)), v));
        sat = sat.OrderBy(x => x.Vgs).ToList();

        double vto = double.NaN, kp = double.NaN; string srcK = "";
        if (sat.Count >= 2)
        {
            var xs = sat.Select(x => x.Vgs).ToArray(); var ys = sat.Select(x => Math.Sqrt(x.Id)).ToArray();
            double mx = xs.Average(), my = ys.Average();
            double a = xs.Zip(ys, (x, y) => (x - mx) * (y - my)).Sum() / xs.Sum(x => (x - mx) * (x - mx)), b = my - a * mx;
            if (a > 0 && xs.Distinct().Count() >= 2 && -b / a is > 0.05 and < 25) { kp = 2 * a * a; vto = -b / a; srcK = string.Join(" ; ", sat.Select(x => Ref(x.Src))); notes.Add($"Id(Vgs) : loi quadratique ajustée sur {sat.Count} points ; les datasheets de puissance s'écartent de cette loi à fort courant."); }
        }
        var gfs = T.FirstOrDefault(v => v.Est("gfs"));
        var rds = T.FirstOrDefault(v => v.Est("Rds"));
        if (double.IsNaN(kp) && vth != null && gfs != null)
        {
            kp = gfs.Retenue!.Value * gfs.Retenue!.Value / (2 * gfs.Condition("Id", 0) * (1 + lambda * gfs.Condition("Vds", 0))); srcK = Ref(gfs);
            vto = Math.Max(0.05, vth.Retenue!.Value - Math.Sqrt(2 * idth / kp));
            notes.Add("Kp : déduit de gfs (gm² / 2Id) ; Vto = Vth − √(2·Id seuil / Kp).");
        }
        if (double.IsNaN(kp) && vth != null && rds != null)
        {
            double vgs = rds.Condition("Vgs", 10); vto = vth.Retenue!.Value;
            for (int i = 0; i < 8; i++) { kp = 1 / (rds.Retenue!.Value * (vgs - vto)); vto = Math.Max(0.05, vth.Retenue!.Value - Math.Sqrt(2 * idth / kp)); }
            srcK = Ref(rds); notes.Add("Kp : déduit de Rds(on) en supposant toute la résistance dans le canal (pas de gfs) : à vérifier.");
        }
        if (double.IsNaN(kp)) { kp = 1; vto = vthEst > 0 ? vthEst : 2; srcK = "défaut"; notes.Add("Kp : données insuffisantes (ni Id(Vgs) à 2 points, ni gfs, ni Rds avec Vth) : Kp = 1 A/V² par défaut."); }
        bool kCale = srcK != "défaut";
        p.Add(new("Vto", vto, kCale ? OrigineParametre.Calibre : OrigineParametre.Defaut, kCale ? srcK : "défaut du gabarit"));
        p.Add(new("Kp", kp, kCale ? OrigineParametre.Calibre : OrigineParametre.Defaut, kCale ? srcK : "défaut du gabarit"));

        p.Add(new("Rd", 0, OrigineParametre.Defaut, "0 : résistance externe calée sur Rds(on) si présent"));

        // --- Capacités ---
        var crss = T.Where(v => v.Est("Crss") && v.A("Vds")).OrderByDescending(v => v.Condition("Vds", 0)).FirstOrDefault();
        var ciss = T.FirstOrDefault(v => v.Est("Ciss") && v.A("Vds"));
        double cgd = crss?.Retenue ?? 0;
        if (crss != null) p.Add(new("Cgd", cgd, OrigineParametre.Calibre, Ref(crss) + " (capacité fixe : Crss ne varie pas avec Vds dans ce gabarit)")); else { p.Add(new("Cgd", 0, OrigineParametre.Defaut, "0 : aucune capacité Crss")); notes.Add("Crss : absent, Cgd = 0."); }
        if (ciss != null) p.Add(new("Cgs", Math.Max(ciss.Retenue!.Value - cgd, 0.1 * ciss.Retenue!.Value), OrigineParametre.Calibre, Ref(ciss) + " − Cgd")); else { p.Add(new("Cgs", 0, OrigineParametre.Defaut, "0 : aucune capacité Ciss")); notes.Add("Ciss : absent, Cgs = 0."); }
        var coss = T.Where(v => v.Est("Coss") && v.A("Vds")).Select(v => (Vr: v.Condition("Vds", 0), C: v.Retenue!.Value - cgd, Src: v)).Where(x => x.C > 0).ToList();
        var dio = new List<ParametreModele>();
        if (coss.Count > 0)
        {
            var j = Calage.Jonction(coss.Select(x => (x.Vr, x.C)).ToList(), VjDiodeDef, MDiodeDef);
            string src = string.Join(" ; ", coss.Take(3).Select(x => Ref(x.Src))) + " − Cgd";
            dio.Add(new("D_Cjo", j.Cjo, OrigineParametre.Calibre, src));
            dio.Add(new("D_Vj", j.Vj, j.VjMDefaut ? OrigineParametre.Defaut : OrigineParametre.Calibre, j.VjMDefaut ? "défaut (0,7)" : src));
            dio.Add(new("D_M", j.M, j.MCalibre ? OrigineParametre.Calibre : OrigineParametre.Defaut, j.MCalibre ? src : "défaut (0,5)"));
            notes.Add($"Coss : jonction de la diode de corps (Coss − Cgd) : {j.Note}.");
        }
        else notes.Add("Coss : absent (ou inférieur à Crss) : capacité drain-source nulle.");

        // --- Diode de corps : Vsd(Is) → mêmes formules que la diode ---
        var vsd = T.Where(v => v.Est("Vsd") && v.A("Is")).ToList();
        if (vsd.Count > 0)
        {
            var fd = new FicheDatasheet { Composant = f.Composant, Famille = FamilleComposant.Diode, TemperatureC = f.TemperatureC };
            foreach (var v in vsd) fd.Valeurs.Add(new() { Grandeur = "Vf", Typ = v.Retenue, Min = null, Conditions = { ["If"] = v.Condition("Is", 0) }, Page = v.Page, Citation = v.Citation, Statut = v.Statut });
            var e = ExtracteurDiode.Extraire(fd);
            foreach (var x in e.Parametres.Where(x => x.Nom is "Is" or "N" or "Rs")) dio.Add(new("D_" + x.Nom, x.Valeur, x.Origine, x.Detail));
            notes.AddRange(e.Notes.Select(n => "Diode de corps — " + n));
        }
        else
        {
            dio.Add(new("D_Is", 1e-12, OrigineParametre.Defaut, "défaut du gabarit (aucun Vsd)")); dio.Add(new("D_N", 1.2, OrigineParametre.Defaut, "défaut du gabarit")); dio.Add(new("D_Rs", 0.01, OrigineParametre.Defaut, "défaut du gabarit"));
            notes.Add("Vsd : absent, diode de corps générique (Is = 1e-12 A, N = 1,2, Rs = 10 mΩ).");
        }
        p.AddRange(dio);
        return new ExtractionDiode(p, notes, f.TemperatureC);
    }
}
