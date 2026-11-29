using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Silx.Etude;
using Silx.Etude.Datasheet;
namespace Silx.Mcp;

/// <summary>Une ligne du tableau de caractéristiques d'une datasheet, telle que l'IA la recopie du PDF.</summary>
public sealed class ValeurArg
{
    [Description("Grandeur : Vf, Cj, Trr, Vbr ou Ir.")] public string Grandeur { get; set; } = "";
    [Description("Valeur minimale publiée, en unités SI. Laisser vide si absente.")] public double? Min { get; set; }
    [Description("Valeur typique publiée, en unités SI. Laisser vide si absente.")] public double? Typ { get; set; }
    [Description("Valeur maximale publiée, en unités SI. Laisser vide si absente.")] public double? Max { get; set; }
    [Description("Conditions de test en unités SI : If (A), Vr (V), f (Hz), Ir (A), Irr (A), Rl (Ω), Ta (°C). Ex. {\"If\": 0.01}.")] public Dictionary<string, double>? Conditions { get; set; }
    [Description("Page du PDF où figure la ligne.")] public int? Page { get; set; }
    [Description("Texte exact de la ligne du document, recopié tel quel.")] public string? Citation { get; set; }
    [Description("Faux : valeur de contrôle, simulée et comparée mais non utilisée pour caler le modèle. Vrai par défaut.")] public bool? Calage { get; set; }
}

/// <summary>
/// Outils MCP de génération de modèles depuis une datasheet. L'IA connectée lit le document (PDF) avec ses propres moyens et
/// recopie des valeurs sourcées ; Silx extrait les paramètres, génère le modèle, le simule et le compare à la datasheet.
/// </summary>
[McpServerToolType]
public sealed class OutilsModeles(SessionSilx session)
{
    static string Garde<T>(Func<T> f)
    {
        try { return JsonSerializer.Serialize<object?>(f(), OutilsSilx.Json); }
        catch (ErreurDatasheet ex) { throw new McpException(ex.Message); }
        catch (ErreurSilx ex) { throw new McpException(ex.Message); }
    }

    static async Task<string> GardeAsync<T>(Func<Task<T>> f)
    {
        try { return JsonSerializer.Serialize<object?>(await f(), OutilsSilx.Json); }
        catch (ErreurDatasheet ex) { throw new McpException(ex.Message); }
        catch (ErreurSilx ex) { throw new McpException(ex.Message); }
    }

    [McpServerTool(Name = "describe_datasheet_format", ReadOnly = true, Idempotent = true)]
    [Description("Consigne pour générer un modèle SPICE depuis une datasheet : quelles lignes du tableau recopier (Vf, Cj, Trr, Vbr, Ir pour une diode), en quelles unités, avec quelles conditions, et comment citer. À lire avant de lire le PDF et d'appeler generate_diode_model.")]
    public string DescribeDatasheetFormat() => Garde(() => new
    {
        familles_prises_en_charge = new[] { "diode (signal, redresseuse, Schottky)" },
        a_venir = new[] { "diode Zener", "transistor bipolaire", "MOSFET", "portes et bascules logiques" },
        grandeurs = new Dictionary<string, string>
        {
            [GrandeurDiode.Vf] = "tension directe ; conditions : If (A) ; un point par courant, 3 points ou plus pour caler Is, N et Rs",
            [GrandeurDiode.Cj] = "capacité de jonction ; conditions : Vr (V), f (Hz) ; 2 points ou plus pour caler M",
            [GrandeurDiode.Trr] = "temps de recouvrement inverse ; conditions : If (A), Ir (A) ou Vr (V), Irr (A), Rl (Ω)",
            [GrandeurDiode.Vbr] = "tension de claquage inverse (min) ; condition : Ir (A)",
            [GrandeurDiode.Ir] = "courant inverse ; condition : Vr (V) ; informatif, la fuite n'est pas modélisée",
        },
        consigne = ExtractionPdf.ConsigneExtraction,
        suite = "generate_diode_model avec ces valeurs → rapport d'écarts à montrer à l'utilisateur → save_model avec son accord.",
    });

    [McpServerTool(Name = "generate_diode_model", ReadOnly = true, Idempotent = true)]
    [Description("Génère le modèle SPICE (.model D) d'une diode à partir de valeurs recopiées d'une datasheet. Silx calcule les paramètres (Shockley, capacité de jonction, calage du temps de recouvrement par simulation), génère le texte du modèle, le simule avec ngspice dans les conditions de la datasheet et le compare à chaque valeur : le rapport d'écarts dit ce qui est dans la tolérance. Ne calculez aucun paramètre vous-même. Rien n'est enregistré : montrez le rapport à l'utilisateur, puis appelez save_model avec son accord.")]
    public Task<string> GenerateDiodeModel(
        [Description("Référence du composant (1N4148, BAT54…). Devient le nom du modèle.")] string composant,
        [Description("Valeurs du tableau de la datasheet, recopiées avec page et citation. Au moins une tension directe Vf avec son courant If ; plus il y a de points, plus le modèle est fiable.")] List<ValeurArg> valeurs,
        [Description("Nom ou fichier du document source (ex. 1N4148.pdf).")] string document,
        [Description("Révision ou date du document. Facultatif.")] string? revision = null,
        [Description("Empreinte SHA-256 du PDF, si vous pouvez la calculer. Facultatif.")] string? sha256 = null,
        [Description("Variante, suffixe ou boîtier auquel s'appliquent les valeurs. Facultatif.")] string? variante = null,
        [Description("Température du calage en °C (25 par défaut, ou celle des conditions de test).")] double temperature_c = 25,
        [Description("Statut des valeurs : « extrait » (par défaut : lues par une IA, à faire valider), « saisi » (tapées par l'utilisateur) ou « valide » (confirmées par lui).")] string statut = "extrait",
        CancellationToken ct = default) =>
        GardeAsync(async () =>
        {
            if (!Enum.TryParse<StatutValeur>(statut, true, out var st)) throw new ErreurSilx("Statut inconnu : extrait, saisi ou valide.");
            var fiche = new FicheDatasheet
            {
                Composant = composant, Variante = variante, TemperatureC = temperature_c,
                Source = new SourceDocument { Document = document, Revision = revision, Sha256 = sha256 },
                Valeurs = valeurs.Select(v => new ValeurDatasheet
                {
                    Grandeur = GrandeurDiode.Toutes.FirstOrDefault(g => g.Equals(v.Grandeur, StringComparison.OrdinalIgnoreCase)) ?? v.Grandeur,
                    Min = v.Min, Typ = v.Typ, Max = v.Max, Page = v.Page, Citation = v.Citation, Statut = st, Calage = v.Calage ?? true,
                    Conditions = new Dictionary<string, double>(v.Conditions ?? new(), StringComparer.OrdinalIgnoreCase),
                }).ToList(),
            };
            var m = await GenerateurDiode.GenererAsync(fiche, ct: ct);
            string id = session.NouvelIdModele();
            session.ModelesGeneres[id] = m;
            return Vue(id, m);
        });

    [McpServerTool(Name = "save_model", Destructive = true)]
    [Description("Enregistre un modèle généré (generate_diode_model) dans la bibliothèque de composants de l'utilisateur, avec sa provenance (document, valeurs citées, rapport de validation). N'appelez cet outil qu'après avoir montré le rapport à l'utilisateur et obtenu son accord. Un composant de même nom n'est remplacé qu'avec ecraser = true ; un modèle avec des écarts hors tolérance n'est enregistré qu'avec accepter_ecarts = true.")]
    public string SaveModel(
        [Description("Identifiant du modèle (m1, m2…) donné par generate_diode_model.")] string modele,
        [Description("Vrai seulement si l'utilisateur a vu le rapport de validation et accepte d'enregistrer le modèle.")] bool accord_utilisateur = false,
        [Description("Autorise à remplacer un composant de même nom dans la bibliothèque.")] bool ecraser = false,
        [Description("Autorise à enregistrer un modèle dont des grandeurs sont hors tolérance (l'utilisateur le sait).")] bool accepter_ecarts = false) =>
        Garde(() =>
        {
            if (!session.ModelesGeneres.TryGetValue(modele, out var m)) throw new ErreurSilx($"Modèle « {modele} » inconnu. Générez-le d'abord avec generate_diode_model (identifiants de cette session : {string.Join(", ", session.ModelesGeneres.Keys)}).");
            if (!accord_utilisateur) throw new ErreurSilx("Montrez d'abord le rapport de validation à l'utilisateur, puis rappelez save_model avec accord_utilisateur = true s'il est d'accord.");
            if (m.Rapport.Statut != StatutModele.Valide && !accepter_ecarts) throw new ErreurSilx("Le modèle a des grandeurs hors tolérance (voir le rapport). Corrigez les valeurs de la fiche, ou rappelez save_model avec accepter_ecarts = true si l'utilisateur veut quand même l'enregistrer.");
            var bib = session.Bibliotheque;
            if (!ecraser && bib.Definitions.Any(d => string.Equals(d.Nom, m.Nom, StringComparison.OrdinalIgnoreCase)))
                throw new ErreurSilx($"Un composant « {m.Nom} » existe déjà dans la bibliothèque ; rappelez avec ecraser = true pour le remplacer.");
            var d = m.Enregistrer(bib);
            session.SignalerModeleEnregistre(d);
            return new { enregistre = d.Nom, dossier = bib.Dossier, statut = m.Rapport.Statut.ToString(), message = "Le composant est dans la palette de Silx (catégorie Diode) : l'utilisateur peut le placer sur le schéma." };
        });

    static object Vue(string id, ModeleGenere m) => new
    {
        modele = id, nom = m.Nom, statut = m.Rapport.Statut.ToString(), resume = m.Rapport.Resume,
        parametres = m.Parametres.Select(p => new { nom = p.Nom, valeur = p.Valeur, origine = p.Origine == OrigineParametre.Calibre ? "calibré" : "défaut du gabarit", detail = p.Detail }),
        validation = m.Rapport.Lignes.Select(l => new
        {
            grandeur = l.Grandeur, conditions = l.Conditions, role = l.Role, datasheet = l.Datasheet, plage_datasheet = l.Plage, simule = l.Simule, unite = l.Unite,
            ecart_relatif = l.Ecart, tolerance = l.Verdict == VerdictValidation.Informatif ? (double?)null : l.Tolerance, verdict = l.Verdict.ToString(), commentaire = l.Commentaire,
        }),
        non_calibres = m.Rapport.NonCalibres, notes = m.Rapport.Notes,
        remarques_sur_la_fiche = m.Remarques.Select(r => r.Message),
        rapport = m.Rapport.VersMarkdown(),
        texte_spice = m.Texte,
        a_faire = "Montrez le rapport à l'utilisateur (et les valeurs recopiées, pour qu'il les compare au PDF), puis save_model avec son accord.",
    };
}
