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
    [Description("Grandeur, parmi celles de la famille (voir describe_datasheet_format) : Vf, Cj, Trr, Vbr, Ir pour une diode ; hFE, Vbe, VceSat, Cobo, fT… pour un bipolaire ; Vth, Rds, gfs, Ciss… pour un MOSFET ; Idss, Vgsoff, gfs… pour un JFET.")] public string Grandeur { get; set; } = "";
    [Description("Valeur minimale publiée, en unités SI. Laisser vide si absente.")] public double? Min { get; set; }
    [Description("Valeur typique publiée, en unités SI. Laisser vide si absente.")] public double? Typ { get; set; }
    [Description("Valeur maximale publiée, en unités SI. Laisser vide si absente.")] public double? Max { get; set; }
    [Description("Conditions de test en unités SI : If, Ic, Ib, Id (A), Vr, Vce, Vgs, Vds (V), f (Hz), Rl (Ω), Ta (°C)… Ex. {\"Ic\": 0.01, \"Vce\": 5}.")] public Dictionary<string, double>? Conditions { get; set; }
    [Description("Page du PDF où figure la ligne.")] public int? Page { get; set; }
    [Description("Texte exact de la ligne du document, recopié tel quel.")] public string? Citation { get; set; }
    [Description("Faux : valeur de contrôle, simulée et comparée mais non utilisée pour caler le modèle. Vrai par défaut.")] public bool? Calage { get; set; }
}

/// <summary>Une courbe d'une figure de la datasheet, relevée point par point (lecture approximative).</summary>
public sealed class CourbeArg
{
    [Description("Grandeur en ordonnée : hFE, Id, Cobo, VceSat, Vf…")] public string Grandeur { get; set; } = "";
    [Description("Condition portée en abscisse : Ic, Vgs, Vcb, Vds, If, Vr…")] public string Abscisse { get; set; } = "";
    [Description("Points [x, y] en unités SI, 4 à 10 points le long de la courbe.")] public List<double[]> Points { get; set; } = new();
    [Description("Autres conditions de la figure (ex. {\"Vce\": 5}).")] public Dictionary<string, double>? Conditions { get; set; }
    [Description("Libellé de la figure (« Fig. 3 »).")] public string? Figure { get; set; }
    [Description("Page du PDF.")] public int? Page { get; set; }
    [Description("Incertitude relative de lecture : 0.08 = ±8 % (par défaut). Plus la figure est petite ou l'échelle logarithmique serrée, plus elle est grande.")] public double? Incertitude { get; set; }
    [Description("Faux : courbe de contrôle, simulée et comparée mais non utilisée pour le calage.")] public bool? Calage { get; set; }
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
    [Description("Consigne pour générer un modèle SPICE depuis une datasheet : familles prises en charge (diode, bipolaire, MOSFET, JFET), grandeurs à recopier du tableau pour chacune, unités, conditions, lecture de courbes, citation. À lire avant de lire le PDF et d'appeler generate_model.")]
    public string DescribeDatasheetFormat() => Garde(() => new
    {
        familles_prises_en_charge = new[] { "diode (signal, redresseuse, Schottky)", "bipolaire NPN / PNP", "MOSFET canal N / P (signal et puissance)", "JFET canal N / P" },
        a_venir = new[] { "diode Zener", "portes et bascules logiques" },
        grandeurs = Enum.GetValues<FamilleComposant>().ToDictionary(f => f.ToString().ToLowerInvariant(), f => Catalogue.Pour(f).ToDictionary(g => g.Nom, g => g.Aide + (g.Informatif ? " [informatif]" : ""))),
        polarite = "N (diode, NPN, canal N) ou P (PNP, canal P) ; toutes les valeurs sont des valeurs absolues.",
        courbes = "Une figure se transmet dans « courbes » : grandeur en ordonnée, condition en abscisse, points [x, y] en SI, incertitude de lecture (8 % par défaut). Les valeurs lues sur figure sont validées avec une tolérance élargie.",
        consigne = ExtractionPdf.ConsigneExtraction,
        suite = "generate_model avec ces valeurs → rapport d'écarts à montrer à l'utilisateur → save_model avec son accord.",
    });

    [McpServerTool(Name = "generate_model", ReadOnly = true, Idempotent = true)]
    [Description("Génère le modèle SPICE d'une diode, d'un bipolaire, d'un MOSFET ou d'un JFET à partir de valeurs et de courbes recopiées d'une datasheet. Silx calcule les paramètres (formules et ajustements déterministes, calage de résistances et de temps par simulation), génère le texte du modèle (.model, ou .subckt pour un MOSFET), le simule avec ngspice dans les conditions de la datasheet et le compare à chaque valeur : le rapport d'écarts dit ce qui est dans la tolérance. Ne calculez aucun paramètre vous-même. Rien n'est enregistré : montrez le rapport à l'utilisateur, puis appelez save_model avec son accord.")]
    public Task<string> GenerateModel(
        [Description("Famille : diode, bipolaire, mosfet ou jfet.")] string famille,
        [Description("Référence du composant (1N4148, 2N2222, IRF540, 2N5486…). Devient le nom du modèle.")] string composant,
        [Description("Nom ou fichier du document source (ex. 2N2222.pdf).")] string document,
        [Description("Valeurs du tableau de la datasheet, recopiées avec page et citation (voir describe_datasheet_format pour les grandeurs de la famille). Facultatif si des courbes suffisent.")] List<ValeurArg>? valeurs = null,
        [Description("Polarité : N (diode, NPN, canal N) ou P (PNP, canal P). N par défaut.")] string polarite = "N",
        [Description("Courbes des figures relevées point par point (lecture approximative, tolérance élargie). Facultatif.")] List<CourbeArg>? courbes = null,
        [Description("Révision ou date du document. Facultatif.")] string? revision = null,
        [Description("Empreinte SHA-256 du PDF, si vous pouvez la calculer. Facultatif.")] string? sha256 = null,
        [Description("Variante, suffixe ou boîtier auquel s'appliquent les valeurs. Facultatif.")] string? variante = null,
        [Description("Température du calage en °C (25 par défaut, ou celle des conditions de test).")] double temperature_c = 25,
        [Description("Statut des valeurs : « extrait » (par défaut : lues par une IA, à faire valider), « saisi » (tapées par l'utilisateur) ou « valide » (confirmées par lui).")] string statut = "extrait",
        CancellationToken ct = default) =>
        GardeAsync(async () =>
        {
            if (!Enum.TryParse<FamilleComposant>(famille.Trim(), true, out var fam)) throw new ErreurSilx("Famille inconnue : diode, bipolaire, mosfet ou jfet.");
            var pol = polarite.Trim().StartsWith('P') || polarite.Trim().StartsWith('p') ? Polarite.P : Polarite.N;
            if (!Enum.TryParse<StatutValeur>(statut, true, out var st)) throw new ErreurSilx("Statut inconnu : extrait, saisi ou valide.");
            string Nom(string g) => Catalogue.Noms(fam).FirstOrDefault(x => x.Equals(g, StringComparison.OrdinalIgnoreCase)) ?? g;
            var fiche = new FicheDatasheet
            {
                Composant = composant, Famille = fam, Polarite = pol, Variante = variante, TemperatureC = temperature_c,
                Source = new SourceDocument { Document = document, Revision = revision, Sha256 = sha256 },
                Valeurs = (valeurs ?? new()).Select(v => new ValeurDatasheet
                {
                    Grandeur = Nom(v.Grandeur), Min = v.Min, Typ = v.Typ, Max = v.Max, Page = v.Page, Citation = v.Citation, Statut = st, Calage = v.Calage ?? true,
                    Conditions = new Dictionary<string, double>(v.Conditions ?? new(), StringComparer.OrdinalIgnoreCase),
                }).ToList(),
                Courbes = (courbes ?? new()).Select(c => new CourbeDatasheet
                {
                    Grandeur = Nom(c.Grandeur), Abscisse = c.Abscisse, Figure = c.Figure, Page = c.Page, Statut = st == StatutValeur.Saisi ? StatutValeur.Saisi : StatutValeur.Extrait,
                    Incertitude = c.Incertitude ?? 0.08, Calage = c.Calage ?? true,
                    Points = c.Points.Where(p => p.Length >= 2).Select(p => new PointXY(p[0], p[1])).ToList(),
                    Conditions = new Dictionary<string, double>(c.Conditions ?? new(), StringComparer.OrdinalIgnoreCase),
                }).ToList(),
            };
            var m = await GenerateurModeles.GenererAsync(fiche, ct: ct);
            string id = session.NouvelIdModele();
            session.ModelesGeneres[id] = m;
            return Vue(id, m);
        });

    [McpServerTool(Name = "generate_diode_model", ReadOnly = true, Idempotent = true)]
    [Description("Raccourci de generate_model pour une diode (famille = diode) : Vf, Cj, Trr, Vbr, Ir. Mêmes règles : ne calculez aucun paramètre, montrez le rapport à l'utilisateur puis appelez save_model avec son accord.")]
    public Task<string> GenerateDiodeModel(
        [Description("Référence du composant (1N4148, BAT54…). Devient le nom du modèle.")] string composant,
        [Description("Valeurs du tableau de la datasheet, recopiées avec page et citation. Au moins une tension directe Vf avec son courant If ; plus il y a de points, plus le modèle est fiable.")] List<ValeurArg> valeurs,
        [Description("Nom ou fichier du document source (ex. 1N4148.pdf).")] string document,
        [Description("Révision ou date du document. Facultatif.")] string? revision = null,
        [Description("Empreinte SHA-256 du PDF, si vous pouvez la calculer. Facultatif.")] string? sha256 = null,
        [Description("Variante, suffixe ou boîtier auquel s'appliquent les valeurs. Facultatif.")] string? variante = null,
        [Description("Température du calage en °C (25 par défaut, ou celle des conditions de test).")] double temperature_c = 25,
        [Description("Statut des valeurs : « extrait » (par défaut), « saisi » ou « valide ».")] string statut = "extrait",
        CancellationToken ct = default) =>
        GenerateModel("diode", composant, document, valeurs, "N", null, revision, sha256, variante, temperature_c, statut, ct);

    [McpServerTool(Name = "save_model", Destructive = true)]
    [Description("Enregistre un modèle généré (generate_model) dans la bibliothèque de composants de l'utilisateur, avec sa provenance (document, valeurs citées, rapport de validation). N'appelez cet outil qu'après avoir montré le rapport à l'utilisateur et obtenu son accord. Un composant de même nom n'est remplacé qu'avec ecraser = true ; un modèle avec des écarts hors tolérance n'est enregistré qu'avec accepter_ecarts = true.")]
    public string SaveModel(
        [Description("Identifiant du modèle (m1, m2…) donné par generate_model.")] string modele,
        [Description("Vrai seulement si l'utilisateur a vu le rapport de validation et accepte d'enregistrer le modèle.")] bool accord_utilisateur = false,
        [Description("Autorise à remplacer un composant de même nom dans la bibliothèque.")] bool ecraser = false,
        [Description("Autorise à enregistrer un modèle dont des grandeurs sont hors tolérance (l'utilisateur le sait).")] bool accepter_ecarts = false) =>
        Garde(() =>
        {
            if (!session.ModelesGeneres.TryGetValue(modele, out var m)) throw new ErreurSilx($"Modèle « {modele} » inconnu. Générez-le d'abord avec generate_model (identifiants de cette session : {string.Join(", ", session.ModelesGeneres.Keys)}).");
            if (!accord_utilisateur) throw new ErreurSilx("Montrez d'abord le rapport de validation à l'utilisateur, puis rappelez save_model avec accord_utilisateur = true s'il est d'accord.");
            if (m.Rapport.Statut != StatutModele.Valide && !accepter_ecarts) throw new ErreurSilx("Le modèle a des grandeurs hors tolérance (voir le rapport). Corrigez les valeurs de la fiche, ou rappelez save_model avec accepter_ecarts = true si l'utilisateur veut quand même l'enregistrer.");
            var bib = session.Bibliotheque;
            if (!ecraser && bib.Definitions.Any(d => string.Equals(d.Nom, m.Nom, StringComparison.OrdinalIgnoreCase)))
                throw new ErreurSilx($"Un composant « {m.Nom} » existe déjà dans la bibliothèque ; rappelez avec ecraser = true pour le remplacer.");
            var d = m.Enregistrer(bib);
            session.SignalerModeleEnregistre(d);
            return new { enregistre = d.Nom, dossier = bib.Dossier, statut = m.Rapport.Statut.ToString(), message = $"Le composant est dans la palette de Silx (catégorie {Catalogue.Libelle(m.Fiche.Famille, m.Fiche.Polarite)}) : l'utilisateur peut le placer sur le schéma." };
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
