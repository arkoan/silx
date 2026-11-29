using System.Text.Json;
using System.Text.Json.Serialization;
namespace Silx.Etude.Datasheet;

/// <summary>Famille de modèle générable depuis une datasheet (jalon M0 : diode ; BJT, MOSFET, logique viendront ensuite).</summary>
public enum FamilleComposant { Diode }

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
    /// <summary>Conditions de test en SI : If, Vr, f, Ir, Irr, Rl, Ta…</summary>
    public Dictionary<string, double> Conditions { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public int? Page { get; set; }
    /// <summary>Texte exact de la ligne du document (sert à vérifier la valeur contre le PDF).</summary>
    public string? Citation { get; set; }
    public StatutValeur Statut { get; set; } = StatutValeur.Saisi;
    /// <summary>false : valeur de contrôle, simulée et comparée mais non utilisée pour caler le modèle.</summary>
    public bool Calage { get; set; } = true;

    public double? Retenue => Grandeur == GrandeurDiode.Vbr ? Min ?? Typ ?? Max : Typ ?? Max ?? Min;
    public string Retenue_Libelle => Grandeur == GrandeurDiode.Vbr
        ? (Min != null ? "min" : Typ != null ? "typ" : "max")
        : (Typ != null ? "typ" : Max != null ? "max" : "min");
    public double Condition(string nom, double defaut) => Conditions.TryGetValue(nom, out var v) ? v : defaut;
    public bool A(string condition) => Conditions.ContainsKey(condition);
    public string ConditionsTexte() => string.Join(", ", Conditions.Select(c => $"{c.Key} = {Fmt.Si(c.Value)}"));
}

public sealed class FicheDatasheet
{
    public string Composant { get; set; } = "";
    public FamilleComposant Famille { get; set; } = FamilleComposant.Diode;
    /// <summary>Suffixe, boîtier ou grade auquel s'appliquent les valeurs (ex. « SOD-123 »).</summary>
    public string? Variante { get; set; }
    public SourceDocument Source { get; set; } = new();
    /// <summary>Température à laquelle le modèle est calé (°C). Défaut : 25.</summary>
    public double TemperatureC { get; set; } = 25;
    public List<ValeurDatasheet> Valeurs { get; set; } = new();

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true, Converters = { new JsonStringEnumConverter() }, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    public string VersJson() => JsonSerializer.Serialize(this, Json);
    public static FicheDatasheet DepuisJson(string json) => JsonSerializer.Deserialize<FicheDatasheet>(json, Json) ?? throw new InvalidDataException("Fiche vide");
}

/// <summary>Remarque sur une fiche ou sur l'extraction : erreur (génération impossible) ou avertissement.</summary>
public sealed record Remarque(bool Erreur, string Message);

public static class ControleFiche
{
    /// <summary>
    /// Vérifie une fiche avant génération : grandeurs connues, conditions présentes, ordres de grandeur plausibles
    /// (garde-fou contre une valeur mal recopiée ou une mauvaise unité), provenance des valeurs extraites.
    /// </summary>
    public static IReadOnlyList<Remarque> Verifier(FicheDatasheet f)
    {
        var l = new List<Remarque>();
        if (string.IsNullOrWhiteSpace(f.Composant)) l.Add(new(true, "Nom du composant manquant."));
        if (f.Valeurs.Count == 0) l.Add(new(true, "Aucune valeur de datasheet."));
        foreach (var v in f.Valeurs)
        {
            string id = $"{v.Grandeur} ({v.ConditionsTexte()})";
            if (!GrandeurDiode.Toutes.Contains(v.Grandeur, StringComparer.OrdinalIgnoreCase)) { l.Add(new(true, $"Grandeur inconnue « {v.Grandeur} » : {string.Join(", ", GrandeurDiode.Toutes)}.")); continue; }
            if (v.Min == null && v.Typ == null && v.Max == null) { l.Add(new(true, $"{id} : ni min, ni typ, ni max.")); continue; }
            foreach (var x in new[] { v.Min, v.Typ, v.Max }.OfType<double>())
                if (!double.IsFinite(x) || x <= 0 && v.Grandeur != GrandeurDiode.Vf) l.Add(new(true, $"{id} : valeur {x} invalide (unités SI attendues : V, A, F, s)."));
            if (v.Min is { } mi && v.Max is { } ma && mi > ma) l.Add(new(true, $"{id} : min > max."));
            switch (v.Grandeur.ToLowerInvariant())
            {
                case "vf":
                    if (!v.A("If")) l.Add(new(true, $"{id} : condition If (courant direct, en A) manquante."));
                    else if (v.Condition("If", 1) is <= 0 or > 1000) l.Add(new(true, $"{id} : If hors plage (A attendus)."));
                    if (v.Retenue is { } vf && (vf < 0.05 || vf > 5)) l.Add(new(true, $"{id} : Vf = {Fmt.Si(vf)} V peu plausible (0,05 à 5 V ; en volts, pas en mV)."));
                    break;
                case "cj":
                    if (!v.A("Vr")) l.Add(new(true, $"{id} : condition Vr (tension inverse, 0 si polarisation nulle) manquante."));
                    if (v.Retenue is { } c && (c < 1e-14 || c > 1e-6)) l.Add(new(true, $"{id} : Cj = {Fmt.Si(c)} F peu plausible (en farads : 4 pF = 4e-12)."));
                    break;
                case "trr":
                    if (!v.A("If")) l.Add(new(true, $"{id} : condition If manquante."));
                    if (!v.A("Ir") && !v.A("Vr")) l.Add(new(false, $"{id} : ni Ir ni Vr : on suppose Ir = If."));
                    if (v.Retenue is { } t && (t < 1e-12 || t > 1e-3)) l.Add(new(true, $"{id} : trr = {Fmt.Si(t)} s peu plausible (en secondes : 4 ns = 4e-9)."));
                    break;
                case "vbr":
                    if (v.Retenue is { } b && (b < 1 || b > 5000)) l.Add(new(true, $"{id} : Vbr = {Fmt.Si(b)} V peu plausible."));
                    break;
                case "ir":
                    if (!v.A("Vr")) l.Add(new(true, $"{id} : condition Vr manquante."));
                    break;
            }
            if (v.Statut != StatutValeur.Saisi && (v.Page == null || string.IsNullOrWhiteSpace(v.Citation)))
                l.Add(new(false, $"{id} : valeur extraite sans page ni citation : elle ne pourra pas être vérifiée contre le document."));
            if (v.Statut == StatutValeur.Extrait)
                l.Add(new(false, $"{id} : valeur extraite, non validée par l'utilisateur."));
        }
        if (!f.Valeurs.Any(v => v.Grandeur.Equals(GrandeurDiode.Vf, StringComparison.OrdinalIgnoreCase) && v.Calage))
            l.Add(new(true, "Au moins une tension directe Vf (avec If) est nécessaire pour caler le modèle."));
        return l;
    }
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
