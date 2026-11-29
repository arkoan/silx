using System.Text;
using Silx.Core.Simulation;
namespace Silx.Etude.Datasheet;

public enum VerdictValidation { Ok, HorsTolerance, Informatif, Impossible }
public enum StatutModele { Valide, Ecarts }

/// <summary>Une grandeur de la datasheet, simulée avec le modèle généré et comparée.</summary>
public sealed record LigneValidation(string Grandeur, string Conditions, string Reference, double? Datasheet, double? Simule, double? Ecart,
    double Tolerance, VerdictValidation Verdict, string Role, string? Commentaire, string Unite, string? Plage);

public sealed record RapportValidation(StatutModele Statut, IReadOnlyList<LigneValidation> Lignes, IReadOnlyList<string> NonCalibres, IReadOnlyList<string> Notes)
{
    public int Ok => Lignes.Count(l => l.Verdict == VerdictValidation.Ok);
    public int Controlees => Lignes.Count(l => l.Verdict != VerdictValidation.Informatif);
    public string Resume => $"{Ok}/{Controlees} grandeurs dans la tolérance" + (Lignes.Any(l => l.Verdict == VerdictValidation.Informatif) ? $", {Lignes.Count(l => l.Verdict == VerdictValidation.Informatif)} informative(s)" : "");

    public string VersMarkdown()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"**Validation contre la datasheet : {(Statut == StatutModele.Valide ? "VALIDÉ" : "ÉCARTS")}** ({Resume})").AppendLine();
        sb.AppendLine("| Grandeur | Conditions | Datasheet | Simulé | Écart | Tolérance | Rôle | Verdict |").AppendLine("|---|---|---|---|---|---|---|---|");
        foreach (var l in Lignes)
            sb.AppendLine($"| {l.Grandeur} | {l.Conditions} | {Val(l.Datasheet, l.Unite)}{(l.Plage != null ? $" ({l.Plage})" : "")} | {Val(l.Simule, l.Unite)} | {Pourcent(l.Ecart)} | {(l.Verdict == VerdictValidation.Informatif ? "—" : $"±{l.Tolerance * 100:0} %")} | {l.Role} | {Etiquette(l.Verdict)}{(l.Commentaire != null ? " — " + l.Commentaire : "")} |");
        if (NonCalibres.Count > 0) { sb.AppendLine().AppendLine("**Paramètres non calibrés (valeur par défaut du gabarit) :** " + string.Join(", ", NonCalibres)); }
        foreach (var n in Notes) sb.AppendLine("- " + n);
        return sb.ToString();
    }
    static string Pourcent(double? e)
    {
        if (e is not { } x) return "—";
        double r = Math.Round(x * 100, 1);
        return r == 0 ? "0,0 %" : $"{(r > 0 ? "+" : "−")}{Math.Abs(r):0.0} %".Replace('.', ',');
    }
    static string Val(double? v, string u) => v is { } x ? Fmt.Si(x) + u : "—";
    static string Etiquette(VerdictValidation v) => v switch { VerdictValidation.Ok => "OK", VerdictValidation.HorsTolerance => "HORS TOLÉRANCE", VerdictValidation.Informatif => "informatif", _ => "IMPOSSIBLE" };
}

/// <summary>Modèle généré : texte SPICE prêt à importer, paramètres avec leur origine, rapport de validation, fiche d'origine.</summary>
public sealed record ModeleGenere(string Nom, string Texte, IReadOnlyList<ParametreModele> Parametres, RapportValidation Rapport, FicheDatasheet Fiche, IReadOnlyList<Remarque> Remarques);

public sealed class ToleranceDiode
{
    public double Vf { get; set; } = 0.05;
    public double Cj { get; set; } = 0.15;
    public double Trr { get; set; } = 0.15;
    public double Vbr { get; set; } = 0.05;
}

/// <summary>
/// Chaîne complète pour une diode : contrôle de la fiche → extraction → calage de TT par simulation → texte du .model →
/// validation par simulation contre chaque valeur de la datasheet. Tout est déterministe : l'IA (s'il y en a une) ne fournit
/// que la fiche, jamais les paramètres.
/// </summary>
public static class GenerateurDiode
{
    public const string VersionGabarit = "diode v1";

    public static NgspiceRunner RunnerParDefaut()
    {
        var exe = NgspiceEmbarque.Executable ?? "ngspice";
        return new NgspiceRunner { Executable = exe, Environnement = NgspiceEmbarque.Environnement(exe) };
    }

    public static async Task<ModeleGenere> GenererAsync(FicheDatasheet fiche, NgspiceRunner? runner = null, ToleranceDiode? tol = null, CancellationToken ct = default)
    {
        runner ??= RunnerParDefaut(); tol ??= new();
        var remarques = ControleFiche.Verifier(fiche);
        if (remarques.Any(r => r.Erreur)) throw new ErreurDatasheet(string.Join("\n", remarques.Where(r => r.Erreur).Select(r => "• " + r.Message)));
        var ext = ExtracteurDiode.Extraire(fiche);
        var parametres = ext.Parametres.ToList(); var notes = ext.Notes.ToList();
        double tC = ext.TemperatureC;
        double isv = ext.Valeur("Is")!.Value, n = ext.Valeur("N")!.Value, rs = ext.Valeur("Rs")!.Value;

        // TT : calé par simulation du banc de recouvrement de la datasheet (dichotomie sur TT).
        var vtrr = fiche.Toutes.FirstOrDefault(v => v.Grandeur.Equals(GrandeurDiode.Trr, StringComparison.OrdinalIgnoreCase) && v.Calage && v.Retenue != null);
        if (vtrr != null)
        {
            var essai = EssaiDepuis(vtrr); double cible = vtrr.Retenue!.Value;
            double vfEst = ExtracteurDiode.Vf(essai.If, isv, n, rs, tC);
            string modeleSans(double tt) => BancsDiode.LigneModele(parametres.Where(p => p.Nom != "Tt").Append(new("Tt", tt, OrigineParametre.Calibre, "")));
            async Task<double> Trr(double tt) => await BancsDiode.TrrAsync(runner, modeleSans(tt), tC, essai, vfEst, cible, ct);
            double t0 = await Trr(0);
            double tt = 0; string detail;
            if (double.IsNaN(t0)) { detail = "essai non concluant à TT = 0"; notes.Add("trr : le courant inverse n'atteint pas Irr dans l'essai simulé ; TT = 0, à vérifier."); }
            else if (t0 >= cible) { detail = "TT = 0 : le recouvrement simulé est déjà au moins égal à la valeur de la datasheet"; notes.Add($"trr : avec TT = 0, la capacité de jonction donne déjà {Fmt.Si(t0)}s (cible {Fmt.Si(cible)}s) ; TT = 0 conservé."); }
            else
            {
                double lo = 0, hi = 1e-9; double fh = await Trr(hi);
                while ((double.IsNaN(fh) || fh < cible) && hi < 1e-2) { lo = hi; hi *= 4; fh = await Trr(hi); }
                for (int it = 0; it < 40; it++)
                {
                    double mid = lo == 0 ? hi / 2 : Math.Sqrt(lo * hi); double fm = await Trr(mid);
                    if (double.IsNaN(fm)) { hi = mid; continue; }
                    if (Math.Abs(fm - cible) <= 0.003 * cible) { lo = hi = mid; break; }
                    if (fm < cible) lo = mid; else hi = mid;
                }
                tt = lo == hi ? lo : Math.Sqrt(Math.Max(lo, 1e-15) * hi);
                detail = $"calé sur trr = {Fmt.Si(cible)}s ({vtrr.Retenue_Libelle}{(vtrr.Page is { } pg ? $", p.{pg}" : "")}) dans l'essai {Fmt.Si(essai.If)}A → {(essai.Vr is { } vv ? $"−{Fmt.Si(vv)}V" : $"−{Fmt.Si(essai.Ir)}A")} sur {Fmt.Si(essai.Rl)}Ω, mesuré jusqu'à Irr = {Fmt.Si(essai.Irr)}A";
            }
            parametres.Add(new("Tt", tt, OrigineParametre.Calibre, detail));
        }
        else
        {
            parametres.Add(new("Tt", 0, OrigineParametre.Defaut, "0 : aucun temps de recouvrement dans la fiche"));
            notes.Add("trr : aucune valeur dans la fiche : TT = 0, la commutation est idéale.");
        }

        var ordre = new[] { "Is", "N", "Rs", "Cjo", "Vj", "M", "Tt", "Bv", "Ibv" };
        parametres = parametres.OrderBy(p => Array.IndexOf(ordre, p.Nom)).ToList();
        var rapport = await ValiderAsync(fiche, parametres, notes, runner, tol, ct);
        string nom = NomModele(fiche.Composant);
        return new ModeleGenere(nom, Texte(fiche, nom, parametres, rapport), parametres, rapport, fiche, remarques);
    }

    static EssaiTrr EssaiDepuis(ValeurDatasheet v)
    {
        double i = v.Condition("If", 0.01), rl = v.Condition("Rl", 100), ir = v.Condition("Ir", i);
        double irr = v.Condition("Irr", 0.1 * ir);
        return new EssaiTrr(i, ir, v.A("Vr") ? v.Condition("Vr", 0) : null, irr, rl);
    }

    /// <summary>Nom utilisable comme nom de modèle SPICE (lettres, chiffres, _).</summary>
    public static string NomModele(string composant)
    {
        var s = new string(composant.Trim().Select(c => char.IsLetterOrDigit(c) || c is '_' ? c : '_').ToArray());
        return s.Length == 0 ? "DIODE" : char.IsDigit(s[0]) || char.IsLetter(s[0]) ? s : "D" + s;
    }

    /// <summary>Simule chaque valeur de la fiche avec les paramètres donnés et compare. Les valeurs hors calage sont des contrôles.</summary>
    public static async Task<RapportValidation> ValiderAsync(FicheDatasheet fiche, IReadOnlyList<ParametreModele> p, IList<string> notes, NgspiceRunner runner, ToleranceDiode tol, CancellationToken ct)
    {
        var modele = BancsDiode.LigneModele(p); double tC = fiche.TemperatureC;
        double isv = p.First(x => x.Nom == "Is").Valeur, n = p.First(x => x.Nom == "N").Valeur, rs = p.First(x => x.Nom == "Rs").Valeur;
        var lignes = new List<LigneValidation>();
        foreach (var v in fiche.Toutes.Where(x => x.EnValidation))
        {
            string g = GrandeurDiode.Toutes.First(x => x.Equals(v.Grandeur, StringComparison.OrdinalIgnoreCase));
            double? cible = v.Retenue; string role = (v.Calage ? "calage" : "contrôle") + (v.LueSurFigure ? " figure" : "");
            string plage = v.Min != null && v.Max != null ? $"{Fmt.Si(v.Min.Value)}…{Fmt.Si(v.Max.Value)}" : "";
            string refer = $"{(v.Page is { } pg ? $"p.{pg}" : "")}{(v.Statut == StatutValeur.Saisi ? "" : $" {v.Statut.ToString().ToLowerInvariant()}")}".Trim();
            double sim = double.NaN; double t = 0; string? com = null; var verdict = VerdictValidation.Ok; string unite = GrandeurDiode.Unite(g);
            try
            {
                switch (g)
                {
                    case GrandeurDiode.Vf: sim = await BancsDiode.VfAsync(runner, modele, tC, v.Condition("If", 0), ct); t = tol.Vf; break;
                    case GrandeurDiode.Cj: sim = await BancsDiode.CjAsync(runner, modele, tC, v.Condition("Vr", 0), v.Condition("f", 1e6), ct); t = tol.Cj; break;
                    case GrandeurDiode.Trr:
                        {
                            var e = EssaiDepuis(v); double vfEst = ExtracteurDiode.Vf(e.If, isv, n, rs, tC);
                            sim = await BancsDiode.TrrAsync(runner, modele, tC, e, vfEst, cible!.Value, ct); t = tol.Trr;
                            if (double.IsNaN(sim)) com = "essai non concluant"; break;
                        }
                    case GrandeurDiode.Vbr: sim = await BancsDiode.VbrAsync(runner, modele, tC, v.Condition("Ir", 1e-4), ct); t = tol.Vbr; break;
                    case GrandeurDiode.Ir:
                        sim = await BancsDiode.IrAsync(runner, modele, tC, v.Condition("Vr", 0), ct); verdict = VerdictValidation.Informatif;
                        com = "fuite inverse non modélisée (modèle de base) : à comparer à la main"; break;
                }
            }
            catch (Exception ex) when (ex is NgspiceException or KeyNotFoundException) { com = "simulation impossible : " + ex.Message.Split('\n')[0]; sim = double.NaN; }
            if (g == GrandeurDiode.Vbr && !p.Any(x => x.Nom == "Bv")) { com = "modèle sans claquage (Vbr non calé)"; }
            if (v.LueSurFigure) t = Math.Max(t, 2 * (v.Incertitude ?? 0.08));   // lecture sur courbe : tolérance élargie
            double? ecart = double.IsNaN(sim) || cible == null || cible == 0 ? null : (sim - cible.Value) / cible.Value;
            if (verdict != VerdictValidation.Informatif)
                verdict = double.IsNaN(sim) ? VerdictValidation.Impossible : Math.Abs(ecart ?? 1) <= t ? VerdictValidation.Ok : VerdictValidation.HorsTolerance;
            lignes.Add(new LigneValidation(g, v.ConditionsTexte(), refer, cible, double.IsNaN(sim) ? null : sim, ecart, t, verdict, role + (cible != null ? $" ({v.Retenue_Libelle})" : ""), com, unite, plage.Length > 0 ? plage : null));
        }
        var non = p.Where(x => x.Origine == OrigineParametre.Defaut).Select(x => x.Nom).ToList();
        if (!lignes.Any(l => l.Role.StartsWith("contrôle")))
            notes.Add("Aucune valeur de contrôle : les écarts ci-dessus ne portent que sur les points qui ont servi au calage, ils ne prouvent pas que le modèle est juste ailleurs.");
        notes.Add($"Simulé avec ngspice à {Fmt.Si(tC)} °C (modèle de base .model D : fuite inverse, claquage progressif et dérive en température non calibrés sauf mention).");
        bool ok = lignes.Where(l => l.Verdict != VerdictValidation.Informatif).All(l => l.Verdict == VerdictValidation.Ok) && lignes.Any(l => l.Verdict == VerdictValidation.Ok);
        return new RapportValidation(ok ? StatutModele.Valide : StatutModele.Ecarts, lignes, non, notes.ToList());
    }

    public static string Texte(FicheDatasheet f, string nom, IReadOnlyList<ParametreModele> p, RapportValidation r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"* {nom} — modèle de diode généré par Silx à partir d'une datasheet, NON OFFICIEL");
        sb.AppendLine($"* Source : {f.Source.Document}{(f.Source.Revision != null ? $" rév. {f.Source.Revision}" : "")}{(f.Source.Sha256 != null ? $" (sha256 {f.Source.Sha256[..Math.Min(12, f.Source.Sha256.Length)]}…)" : "")}{(f.Variante != null ? $", variante {f.Variante}" : "")}");
        sb.AppendLine($"* Gabarit {VersionGabarit}, calé à {Fmt.Si(f.TemperatureC)} °C, généré le {DateTime.UtcNow:yyyy-MM-dd}. Validation : {(r.Statut == StatutModele.Valide ? "validé" : "ÉCARTS")} ({r.Resume}).");
        foreach (var x in p) sb.AppendLine($"* {x.Nom} = {Fmt.Spice(x.Valeur)} : {(x.Origine == OrigineParametre.Defaut ? "défaut — " : "calibré — ")}{x.Detail}");
        sb.Append($".model {nom} D(").Append(string.Join(" ", p.Select(x => $"{x.Nom}={Fmt.Spice(x.Valeur)}"))).AppendLine(")");
        return sb.ToString();
    }
}

public sealed class ErreurDatasheet(string message) : Exception(message);
