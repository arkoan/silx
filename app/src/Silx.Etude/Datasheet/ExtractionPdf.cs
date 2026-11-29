using System.Security.Cryptography;
namespace Silx.Etude.Datasheet;

/// <summary>
/// Point d'entrée « lecture d'un document » : transforme un PDF (datasheet, note d'application) en <see cref="FicheDatasheet"/>.
/// Toutes les voies produisent la même fiche, que le cœur de Silx contrôle puis transforme en modèle de façon déterministe :
/// <list type="bullet">
/// <item>saisie manuelle dans l'application ;</item>
/// <item>IA connectée par MCP (Claude Desktop, Claude Code…) : elle lit le PDF avec ses propres moyens et appelle <c>generate_model</c> ;</item>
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

        Choisis la famille : diode, bipolaire, mosfet ou jfet, et la polarité (N : diode, NPN, canal N ; P : PNP, canal P). Les valeurs
        sont TOUJOURS des valeurs absolues (un PNP a Vbe = 0.65, pas −0.65 ; un MOSFET canal P a Vth = 2, pas −2).
        Cherche dans le tableau « Electrical Characteristics » (les courbes seulement si le tableau est muet ou pour mieux caler) :

        Diode : Vf (If), Cj ou CT (Vr, f), Trr (If, Ir ou Vr, Irr, Rl), Vbr (Ir), Ir (Vr, informatif).
        Bipolaire : hFE (Ic, Vce) un point par courant ; Vbe (Ic, Vce) ; VceSat (Ic, Ib) ; VbeSat (Ic, Ib) ; Ic (Vce, Ib) sur la caractéristique de sortie
          (donne la tension d'Early) ; Cobo (Vcb, f) ; Cibo (Veb, f) ; fT (Ic, Vce, f) ; ts et tf (Ic, Ib1, Ib2, Vcc).
        MOSFET : Vth (Id = 250 µA par défaut, Vds = Vgs) ; Rds = Rds(on) (Vgs, Id) ; gfs (Vds, Id) ; Id (Vgs, Vds) points d'une courbe ;
          Ciss, Coss, Crss (Vds, f) ; Vsd (Is) tension de la diode de corps.
        JFET : Idss (Vds) ; Vgsoff = Vgs(off) ou Vp en valeur absolue (Vds, Id de test) ; gfs ou yfs (Vds) ; gos ou yos (Vds) ; Id (Vgs, Vds) ;
          Ciss, Crss (Vds, Vgs, f).

        Courbes (figures) : si le tableau ne donne qu'une valeur et que la figure montre l'évolution (hFE en fonction de Ic, Id en fonction de Vgs,
        Cobo en fonction de Vcb…), relève 4 à 10 points le long de la courbe : « courbes » avec la grandeur en ordonnée, la condition en
        abscisse (ex. Ic), les autres conditions de la figure (ex. Vce = 5), les points [x, y] en SI, la figure et la page. Une lecture sur figure est
        approximative : indique l'incertitude relative réaliste (0.08 = ±8 % par défaut). Ne mélange pas deux courbes dans une même entrée.

        Règles :
        1. Unités SI uniquement : V, A, F, s, Ω, Hz, S, °C. 715 mV s'écrit 0.715 ; 4 pF s'écrit 4e-12 ; 4 ns s'écrit 4e-9.
        2. Garde séparés min, typ et max tels que publiés ; laisse vide ce qui n'est pas donné. N'invente jamais une valeur.
        3. Pour chaque valeur : page du PDF et citation exacte (la ligne du tableau, telle qu'elle est écrite).
        4. Plusieurs variantes dans le même document (suffixes, boîtiers) : prends celle du composant demandé et note-la dans « variante ».
        5. Si une valeur te semble douteuse (illisible, unité ambiguë, conditions absentes), ne la devine pas : omets-la et dis-le à l'utilisateur.
        6. Statut « extrait » : l'utilisateur doit voir les valeurs et le rapport avant d'enregistrer le modèle.
        7. Garde une ou deux valeurs en « calage = faux » (contrôle) : elles ne servent pas à caler et prouvent que le modèle est juste ailleurs.
        """;
}
