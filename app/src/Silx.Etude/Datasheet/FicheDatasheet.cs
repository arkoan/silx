using System.Text.Json;
using System.Text.Json.Serialization;
namespace Silx.Etude.Datasheet;

/// <summary>Famille de modèle générable depuis une datasheet.</summary>
public enum FamilleComposant { Diode, Bipolaire, Mosfet, Jfet }

/// <summary>Polarité : N (diode, NPN, canal N) ou P (PNP, canal P). Les valeurs de la fiche sont toujours des valeurs absolues.</summary>
public enum Polarite { N, P }

/// <summary>Origine d'une valeur : saisie à la main, extraite par un outil ou une IA (non vérifiée), ou confirmée par l'utilisateur.</summary>
public enum StatutValeur { Saisi, Extrait, Valide }

/// <summary>Noms des grandeurs de datasheet comprises pour une diode. Toutes les valeurs sont en unités SI (V, A, F, s, Ω, Hz, °C).</summary>
public static class GrandeurDiode
{
    /// <summary>Tension directe. Conditions : If (A). Facultatif : Ta (°C).</summary>
    public const string Vf = "Vf";
    /// <summary>Courant inverse (fuite). Conditions : Vr (V). Informatif : le modèle de base ne reproduit pas la fuite.</summary>
    public const string Ir = "Ir";
    /// <summary>Capacité de jonction. Conditions : Vr (V, 0 si à polarisation nulle), f (Hz, 1 MHz par défaut).</summary>
    public const string Cj = "Cj";
    /// <summary>Temps de recouvrement inverse. Conditions : If (A), et Ir (A) ou Vr (V), Irr (A, 10 % de Ir par défaut), Rl (Ω, 100 par défaut).</summary>
    public const string Trr = "Trr";
    /// <summary>Tension de claquage inverse. Conditions : Ir (A, courant de test, 100 µA par défaut).</summary>
    public const string Vbr = "Vbr";

    public static readonly IReadOnlyList<string> Toutes = [Vf, Ir, Cj, Trr, Vbr];

    public static string Unite(string g) => g switch { Vf or Vbr => "V", Ir => "A", Cj => "F", Trr => "s", _ => "" };
}

/// <summary>Une grandeur de datasheet : unité, conditions de test obligatoires, ordre de grandeur plausible, rôle dans le modèle.</summary>
public sealed record DefGrandeur(string Nom, string Unite, string[] Conditions, double Min, double Max, string Aide, bool Informatif = false, bool PrefereMin = false);

/// <summary>Catalogue des grandeurs par famille : sert au contrôle des fiches, à la consigne donnée à l'IA et aux listes de l'interface.</summary>
public static class Catalogue
{
    static readonly IReadOnlyList<DefGrandeur> Diode =
    [
        new("Vf", "V", ["If"], 0.05, 5, "tension directe ; If (A) ; 3 points ou plus pour caler Is, N et Rs"),
        new("Cj", "F", ["Vr"], 1e-14, 1e-6, "capacité de jonction ; Vr (V), f (Hz) ; 2 points ou plus pour caler M"),
        new("Trr", "s", ["If"], 1e-12, 1e-3, "recouvrement inverse ; If (A), Ir (A) ou Vr (V), Irr (A), Rl (Ω)"),
        new("Vbr", "V", [], 1, 5000, "tension de claquage inverse (min) ; Ir (A) = courant de test", PrefereMin: true),
        new("Ir", "A", ["Vr"], 1e-15, 1, "courant inverse ; Vr (V) ; informatif, la fuite n'est pas modélisée", Informatif: true),
    ];
    static readonly IReadOnlyList<DefGrandeur> Bipolaire =
    [
        new("hFE", "", ["Ic", "Vce"], 1, 5000, "gain en courant continu ; Ic (A), Vce (V) ; un point par courant (5 points ou une courbe pour caler Bf, Ikf, Ise)"),
        new("Vbe", "V", ["Ic"], 0.2, 2, "tension base-émetteur en direct ; Ic (A), Vce (V)"),
        new("VceSat", "V", ["Ic", "Ib"], 0.005, 5, "tension de saturation collecteur-émetteur ; Ic (A), Ib (A)"),
        new("VbeSat", "V", ["Ic", "Ib"], 0.2, 3, "tension base-émetteur de saturation ; Ic (A), Ib (A)"),
        new("Ic", "A", ["Vce", "Ib"], 1e-9, 1000, "courant collecteur en fonction de Vce à Ib fixé (caractéristique de sortie) : donne la tension d'Early"),
        new("Cobo", "F", ["Vcb"], 1e-14, 1e-8, "capacité de sortie base-collecteur ; Vcb (V), f (Hz)"),
        new("Cibo", "F", ["Veb"], 1e-14, 1e-8, "capacité d'entrée base-émetteur ; Veb (V), f (Hz)"),
        new("fT", "Hz", ["Ic", "Vce"], 1e5, 1e11, "fréquence de transition ; Ic (A), Vce (V), f (Hz) de mesure"),
        new("ts", "s", ["Ic", "Ib1"], 1e-10, 1e-3, "temps de stockage ; Ic (A), Ib1 (A), Ib2 (A), Vcc (V)"),
        new("tf", "s", ["Ic", "Ib1"], 1e-10, 1e-3, "temps de descente ; Ic (A), Ib1 (A), Ib2 (A), Vcc (V)"),
    ];
    static readonly IReadOnlyList<DefGrandeur> Mosfet =
    [
        new("Vth", "V", [], 0.1, 20, "tension de seuil ; Id (A, 250 µA par défaut), Vds = Vgs"),
        new("Rds", "Ω", ["Vgs", "Id"], 1e-4, 1e3, "résistance à l'état passant Rds(on) ; Vgs (V), Id (A)"),
        new("gfs", "S", ["Vds", "Id"], 1e-4, 1e3, "transconductance ; Vds (V), Id (A)"),
        new("Id", "A", ["Vgs", "Vds"], 1e-9, 2000, "courant de drain (caractéristique de transfert ou de sortie) ; Vgs (V), Vds (V)"),
        new("Ciss", "F", ["Vds"], 1e-13, 1e-6, "capacité d'entrée ; Vds (V), f (Hz)"),
        new("Coss", "F", ["Vds"], 1e-13, 1e-6, "capacité de sortie ; Vds (V), f (Hz)"),
        new("Crss", "F", ["Vds"], 1e-14, 1e-6, "capacité de transfert inverse ; Vds (V), f (Hz)"),
        new("Vsd", "V", ["Is"], 0.2, 5, "tension directe de la diode de corps ; Is (A)"),
    ];
    static readonly IReadOnlyList<DefGrandeur> Jfet =
    [
        new("Idss", "A", ["Vds"], 1e-7, 1, "courant de drain à Vgs = 0 ; Vds (V)"),
        new("Vgsoff", "V", ["Vds"], 0.05, 30, "tension de pincement Vgs(off), en valeur absolue ; Vds (V), Id (A, courant de test)"),
        new("gfs", "S", ["Vds"], 1e-5, 10, "transconductance à Vgs = 0 ; Vds (V), f (Hz)"),
        new("gos", "S", ["Vds"], 1e-9, 1, "conductance de sortie à Vgs = 0 ; Vds (V)"),
        new("Id", "A", ["Vgs", "Vds"], 1e-9, 1, "courant de drain en fonction de Vgs (courbe de transfert) ; Vgs (V), Vds (V)"),
        new("Ciss", "F", ["Vds", "Vgs"], 1e-14, 1e-8, "capacité d'entrée ; Vds (V), Vgs (V), f (Hz)"),
        new("Crss", "F", ["Vds", "Vgs"], 1e-14, 1e-8, "capacité de transfert inverse ; Vds (V), Vgs (V), f (Hz)"),
    ];

    public static IReadOnlyList<DefGrandeur> Pour(FamilleComposant f) => f switch { FamilleComposant.Bipolaire => Bipolaire, FamilleComposant.Mosfet => Mosfet, FamilleComposant.Jfet => Jfet, _ => Diode };
    public static DefGrandeur? Trouver(FamilleComposant f, string nom) => Pour(f).FirstOrDefault(g => g.Nom.Equals(nom, StringComparison.OrdinalIgnoreCase));
    public static IReadOnlyList<string> Noms(FamilleComposant f) => Pour(f).Select(g => g.Nom).ToList();
    public static string Libelle(FamilleComposant f, Polarite p) => f switch
    {
        FamilleComposant.Bipolaire => p == Polarite.N ? "Bipolaire NPN" : "Bipolaire PNP",
        FamilleComposant.Mosfet => p == Polarite.N ? "MOSFET canal N" : "MOSFET canal P",
        FamilleComposant.Jfet => p == Polarite.N ? "JFET canal N" : "JFET canal P",
        _ => "Diode",
    };
}

/// <summary>Document d'où viennent les valeurs.</summary>
public sealed class SourceDocument
{
    public string Document { get; set; } = "";
    public string? Revision { get; set; }
    /// <summary>Empreinte SHA-256 du PDF (lie le modèle à la révision exacte du document).</summary>
    public string? Sha256 { get; set; }
}

/// <summary>
/// Une ligne du tableau « caractéristiques électriques » : min / typ / max dans des conditions de test, avec sa source (page, citation).
/// Format commun à la saisie manuelle, à l'IA connectée par MCP qui lit le PDF, et à un futur extracteur intégré.
/// </summary>
public sealed class ValeurDatasheet
{
    public string Grandeur { get; set; } = "";
    public double? Min { get; set; }
    public double? Typ { get; set; }
    public double? Max { get; set; }
    /// <summary>Conditions de test en SI : If, Vr, f, Ir, Irr, Rl, Ta, Ic, Vce, Ib, Vgs, Vds, Id…</summary>
    public Dictionary<string, double> Conditions { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public int? Page { get; set; }
    /// <summary>Texte exact de la ligne du document (sert à vérifier la valeur contre le PDF).</summary>
    public string? Citation { get; set; }
    public StatutValeur Statut { get; set; } = StatutValeur.Saisi;
    /// <summary>false : valeur de contrôle, simulée et comparée mais non utilisée pour caler le modèle.</summary>
    public bool Calage { get; set; } = true;
    /// <summary>Valeur lue sur une courbe (numérisation) et non dans un tableau : moins sûre, tolérance de validation élargie.</summary>
    public bool LueSurFigure { get; set; }
    /// <summary>Incertitude relative d'une lecture sur figure (ex. 0,08 = ±8 %).</summary>
    public double? Incertitude { get; set; }
    /// <summary>false : point de courbe utilisé pour le calage mais non simulé à la validation (on limite le nombre de simulations).</summary>
    public bool EnValidation { get; set; } = true;

    public double? Retenue => Grandeur == GrandeurDiode.Vbr ? Min ?? Typ ?? Max : Typ ?? Max ?? Min;
    public string Retenue_Libelle => Grandeur == GrandeurDiode.Vbr
        ? (Min != null ? "min" : Typ != null ? "typ" : "max")
        : (Typ != null ? "typ" : Max != null ? "max" : "min");
    public double Condition(string nom, double defaut) => Conditions.TryGetValue(nom, out var v) ? v : defaut;
    public bool A(string condition) => Conditions.ContainsKey(condition);
    public string ConditionsTexte() => string.Join(", ", Conditions.Select(c => $"{c.Key} = {Fmt.Si(c.Value)}"));
    public bool Est(string grandeur) => Grandeur.Equals(grandeur, StringComparison.OrdinalIgnoreCase);
}

public sealed class PointXY { public double X { get; set; } public double Y { get; set; } public PointXY() { } public PointXY(double x, double y) { X = x; Y = y; } }

/// <summary>
/// Courbe d'une figure de la datasheet, numérisée (voir <see cref="Numeriseur"/>) ou relevée par une IA : des points (x, y) en SI.
/// Elle est ramenée à des lignes de valeurs « lues sur figure » : le calage et la validation les traitent comme les autres valeurs,
/// avec une incertitude et une tolérance élargie.
/// </summary>
public sealed class CourbeDatasheet
{
    /// <summary>Grandeur en ordonnée (hFE, Id, Cobo, VceSat, Vf…).</summary>
    public string Grandeur { get; set; } = "";
    /// <summary>Condition portée en abscisse (Ic, Vgs, Vcb, Vds, If, Vr…).</summary>
    public string Abscisse { get; set; } = "";
    public List<PointXY> Points { get; set; } = new();
    /// <summary>Autres conditions de la figure (Vce = 5 V, Ta = 25 °C…).</summary>
    public Dictionary<string, double> Conditions { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool AbscisseLog { get; set; }
    public int? Page { get; set; }
    public string? Figure { get; set; }
    public StatutValeur Statut { get; set; } = StatutValeur.Extrait;
    public bool Calage { get; set; } = true;
    /// <summary>Incertitude relative de lecture (8 % par défaut).</summary>
    public double Incertitude { get; set; } = 0.08;

    /// <summary>Nombre maximal de points simulés à la validation pour une courbe (les autres ne servent qu'au calage).</summary>
    public const int PointsValides = 6;

    public IEnumerable<ValeurDatasheet> Aplatir()
    {
        var pts = Points.Where(p => double.IsFinite(p.X) && double.IsFinite(p.Y) && p.Y > 0).OrderBy(p => p.X).ToList();
        var choisis = new HashSet<int>();
        int n = pts.Count, m = Math.Min(n, PointsValides);
        for (int i = 0; i < m; i++) choisis.Add(m == 1 ? 0 : (int)Math.Round(i * (n - 1) / (double)(m - 1)));
        for (int i = 0; i < n; i++)
        {
            var v = new ValeurDatasheet
            {
                Grandeur = Grandeur, Typ = pts[i].Y, Page = Page, Statut = Statut, Calage = Calage, LueSurFigure = true, Incertitude = Incertitude,
                Citation = $"{Figure ?? "figure"} : {Abscisse} = {Fmt.Si(pts[i].X)} → {Fmt.Si(pts[i].Y)}", EnValidation = choisis.Contains(i),
            };
            foreach (var c in Conditions) v.Conditions[c.Key] = c.Value;
            v.Conditions[Abscisse] = pts[i].X;
            yield return v;
        }
    }
}

public sealed class FicheDatasheet
{
    public string Composant { get; set; } = "";
    public FamilleComposant Famille { get; set; } = FamilleComposant.Diode;
    public Polarite Polarite { get; set; } = Polarite.N;
    /// <summary>Suffixe, boîtier ou grade auquel s'appliquent les valeurs (ex. « SOD-123 »).</summary>
    public string? Variante { get; set; }
    public SourceDocument Source { get; set; } = new();
    /// <summary>Température à laquelle le modèle est calé (°C). Défaut : 25.</summary>
    public double TemperatureC { get; set; } = 25;
    public List<ValeurDatasheet> Valeurs { get; set; } = new();
    public List<CourbeDatasheet> Courbes { get; set; } = new();

    /// <summary>Valeurs du tableau suivies des points des courbes (lus sur figure).</summary>
    [JsonIgnore] public IReadOnlyList<ValeurDatasheet> Toutes => Valeurs.Concat(Courbes.SelectMany(c => c.Aplatir())).ToList();

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true, Converters = { new JsonStringEnumConverter() }, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    public string VersJson() => JsonSerializer.Serialize(this, Json);
    public static FicheDatasheet DepuisJson(string json) => JsonSerializer.Deserialize<FicheDatasheet>(json, Json) ?? throw new InvalidDataException("Fiche vide");
}

/// <summary>Remarque sur une fiche ou sur l'extraction : erreur (génération impossible) ou avertissement.</summary>
public sealed record Remarque(bool Erreur, string Message);

public static class ControleFiche
{
    /// <summary>
    /// Vérifie une fiche avant génération : grandeurs connues de la famille, conditions présentes, ordres de grandeur plausibles
    /// (garde-fou contre une valeur mal recopiée ou une mauvaise unité), provenance des valeurs extraites.
    /// </summary>
    public static IReadOnlyList<Remarque> Verifier(FicheDatasheet f)
    {
        var l = new List<Remarque>();
        if (string.IsNullOrWhiteSpace(f.Composant)) l.Add(new(true, "Nom du composant manquant."));
        if (f.Valeurs.Count + f.Courbes.Count == 0) l.Add(new(true, "Aucune valeur de datasheet."));
        foreach (var c in f.Courbes)
        {
            if (Catalogue.Trouver(f.Famille, c.Grandeur) == null) l.Add(new(true, $"Courbe : grandeur inconnue « {c.Grandeur} » ({string.Join(", ", Catalogue.Noms(f.Famille))})."));
            if (string.IsNullOrWhiteSpace(c.Abscisse)) l.Add(new(true, $"Courbe {c.Grandeur} : abscisse (condition en x) manquante."));
            if (c.Points.Count(p => p.Y > 0 && double.IsFinite(p.X)) < 2) l.Add(new(true, $"Courbe {c.Grandeur} : au moins 2 points sont nécessaires."));
            if (c.Incertitude is <= 0 or > 0.5) l.Add(new(true, $"Courbe {c.Grandeur} : incertitude relative hors de ]0 ; 0,5]."));
        }
        foreach (var v in f.Valeurs.Concat(f.Courbes.Where(c => Catalogue.Trouver(f.Famille, c.Grandeur) != null && !string.IsNullOrWhiteSpace(c.Abscisse) && c.Points.Count >= 2).SelectMany(c => c.Aplatir())))
        {
            string id = $"{v.Grandeur} ({v.ConditionsTexte()})";
            var d = Catalogue.Trouver(f.Famille, v.Grandeur);
            if (d == null) { l.Add(new(true, $"Grandeur inconnue « {v.Grandeur} » pour cette famille : {string.Join(", ", Catalogue.Noms(f.Famille))}.")); continue; }
            if (v.Min == null && v.Typ == null && v.Max == null) { l.Add(new(true, $"{id} : ni min, ni typ, ni max.")); continue; }
            foreach (var x in new[] { v.Min, v.Typ, v.Max }.OfType<double>())
                if (!double.IsFinite(x) || x <= 0) l.Add(new(true, $"{id} : valeur {x} invalide (valeurs absolues en unités SI : V, A, F, s, Ω)."));
            if (v.Min is { } mi && v.Max is { } ma && mi > ma) l.Add(new(true, $"{id} : min > max."));
            foreach (var cond in d.Conditions)
                if (!v.A(cond)) l.Add(new(true, $"{id} : condition {cond} manquante."));
            if (v.Retenue is { } r && r > 0 && (r < d.Min || r > d.Max))
                l.Add(new(true, $"{id} : {d.Nom} = {Fmt.Si(r)}{d.Unite} peu plausible (de {Fmt.Si(d.Min)} à {Fmt.Si(d.Max)}{d.Unite} ; unités SI : en volts, farads, secondes, pas en mV, pF, ns)."));
            if (v.Nom_Trr_SansIr()) l.Add(new(false, $"{id} : ni Ir ni Vr : on suppose Ir = If."));
            if (v.Statut != StatutValeur.Saisi && !v.LueSurFigure && (v.Page == null || string.IsNullOrWhiteSpace(v.Citation)))
                l.Add(new(false, $"{id} : valeur extraite sans page ni citation : elle ne pourra pas être vérifiée contre le document."));
            if (v.Statut == StatutValeur.Extrait && !v.LueSurFigure)
                l.Add(new(false, $"{id} : valeur extraite, non validée par l'utilisateur."));
        }
        foreach (var c in f.Courbes.Where(c => c.Statut == StatutValeur.Extrait && c.Points.Count >= 2))
            l.Add(new(false, $"Courbe {c.Grandeur} ({c.Figure ?? "figure"}) : lue sur figure, incertitude ±{c.Incertitude * 100:0} % : à vérifier par l'utilisateur."));
        bool Calee(string nom) => f.Toutes.Any(v => v.Est(nom) && v.Calage);
        switch (f.Famille)
        {
            case FamilleComposant.Diode when !Calee("Vf"): l.Add(new(true, "Au moins une tension directe Vf (avec If) est nécessaire pour caler le modèle.")); break;
            case FamilleComposant.Bipolaire when !Calee("hFE"): l.Add(new(true, "Au moins un gain hFE (avec Ic et Vce) est nécessaire pour caler le modèle.")); break;
            case FamilleComposant.Mosfet when !Calee("Vth") && f.Toutes.Count(v => v.Calage && v.Est("Id")) < 2:
                l.Add(new(true, "Une tension de seuil Vth, ou au moins deux points Id(Vgs), est nécessaire pour caler le modèle.")); break;
            case FamilleComposant.Mosfet when !Calee("gfs") && !Calee("Rds") && f.Toutes.Count(v => v.Calage && v.Est("Id")) < 2:
                l.Add(new(true, "Vth seul ne suffit pas : ajouter gfs (avec Vds, Id), Rds(on) (avec Vgs, Id) ou au moins deux points Id(Vgs).")); break;
            case FamilleComposant.Jfet when !Calee("Idss"): l.Add(new(true, "Le courant Idss est nécessaire pour caler le modèle.")); break;
            case FamilleComposant.Jfet when !Calee("Vgsoff") && !Calee("gfs") && f.Toutes.Count(v => v.Calage && v.Est("Id")) < 2:
                l.Add(new(true, "Idss seul ne suffit pas : ajouter Vgs(off), gfs ou au moins deux points Id(Vgs).")); break;
        }
        return l;
    }

    static bool Nom_Trr_SansIr(this ValeurDatasheet v) => v.Est("Trr") && !v.A("Ir") && !v.A("Vr");
}

/// <summary>Formats courts partagés (notation SI lisible).</summary>
public static class Fmt
{
    public static string Si(double v)
    {
        if (v == 0) return "0";
        double a = Math.Abs(v);
        var (f, s) = a >= 1e9 ? (1e9, "G") : a >= 1e6 ? (1e6, "M") : a >= 1e3 ? (1e3, "k") : a >= 1 ? (1.0, "") : a >= 1e-3 ? (1e-3, "m") : a >= 1e-6 ? (1e-6, "µ") : a >= 1e-9 ? (1e-9, "n") : a >= 1e-12 ? (1e-12, "p") : (1e-15, "f");
        return (v / f).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + s;
    }
    /// <summary>Nombre pour une netlist SPICE (point décimal, notation scientifique, 6 chiffres).</summary>
    public static string Spice(double v) => v.ToString("G6", System.Globalization.CultureInfo.InvariantCulture);
}
