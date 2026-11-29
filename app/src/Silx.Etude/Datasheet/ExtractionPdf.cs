using System.Security.Cryptography;
namespace Silx.Etude.Datasheet;

/// <summary>
/// Point d'entrée « lecture d'un document » : transforme un PDF (datasheet, note d'application) en <see cref="FicheDatasheet"/>.
/// Toutes les voies produisent la même fiche, que le cœur de Silx contrôle puis transforme en modèle de façon déterministe :
/// <list type="bullet">
/// <item>saisie manuelle dans l'application ;</item>
/// <item>IA connectée par MCP (Claude Desktop, Claude Code…) : elle lit le PDF avec ses propres moyens et appelle <c>generate_diode_model</c> ;</item>
/// <item>(prévu) fournisseur d'IA configuré par l'utilisateur avec sa clé d'API : implémentation de cette interface qui envoie le PDF
/// avec <see cref="ConsigneExtraction"/> et la forme de <see cref="FicheDatasheet"/> comme sortie structurée ;</item>
/// <item>(prévu) extracteur intégré (texte, tableaux) du chapitre « assistant_documents ».</item>
/// </list>
/// Dans tous les cas l'IA ne fournit que des valeurs recopiées avec leur page et leur citation, jamais des paramètres de modèle.
/// </summary>
public interface IExtracteurDatasheet
{
    string Nom { get; }
    Task<FicheDatasheet> ExtraireAsync(string cheminPdf, string composant, CancellationToken ct = default);
}

public static class ExtractionPdf
{
    /// <summary>Empreinte SHA-256 d'un fichier (relie le modèle à la révision exacte du document).</summary>
    public static string Sha256(string chemin)
    {
        using var f = File.OpenRead(chemin);
        return Convert.ToHexString(SHA256.HashData(f)).ToLowerInvariant();
    }

    /// <summary>
    /// Consigne donnée à l'IA qui lit le document (affichée par l'outil MCP describe_datasheet_format, réutilisable telle quelle avec un
    /// fournisseur d'API). Ses règles reprennent le principe de Silx : recopier, citer, ne jamais calculer ni inventer.
    /// </summary>
    public const string ConsigneExtraction = """
        Tu remplis une fiche de datasheet pour Silx. Tu RECOPIES des valeurs du document ; tu ne calcules aucun paramètre de modèle,
        Silx s'en charge de façon déterministe, puis simule le modèle et le compare à la datasheet.

        Pour une diode, cherche dans le tableau « Electrical Characteristics » (et les courbes seulement si le tableau est muet) :
        - Vf : tension directe. Une ligne par courant de test. Condition If en ampères.
        - Cj (ou CT, Ctot) : capacité. Une ligne par tension inverse. Conditions Vr en volts (0 si à polarisation nulle), f en Hz.
        - Trr : temps de recouvrement inverse. Conditions If (A), et Ir (A) ou Vr (V), Irr (A) et Rl (Ω) si le document les donne.
        - Vbr : tension de claquage inverse (min). Condition Ir (A) = courant de test.
        - Ir : courant inverse (fuite). Condition Vr (V). Informatif.

        Règles :
        1. Unités SI uniquement : V, A, F, s, Ω, Hz, °C. 715 mV s'écrit 0.715 ; 4 pF s'écrit 4e-12 ; 4 ns s'écrit 4e-9.
        2. Garde séparés min, typ et max tels que publiés ; laisse vide ce qui n'est pas donné. N'invente jamais une valeur.
        3. Pour chaque valeur : page du PDF et citation exacte (la ligne du tableau, telle qu'elle est écrite).
        4. Plusieurs variantes dans le même document (suffixes, boîtiers) : prends celle du composant demandé et note-la dans « variante ».
        5. Si une valeur te semble douteuse (illisible, unité ambiguë, conditions absentes), ne la devine pas : omets-la et dis-le à l'utilisateur.
        6. Statut « extrait » : l'utilisateur doit voir les valeurs et le rapport avant d'enregistrer le modèle.
        """;
}
