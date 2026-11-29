namespace Silx.Etude.Datasheet;

/// <summary>Passage d'un modèle généré à un composant de la bibliothèque, avec sa provenance.</summary>
public static class EnregistrementModele
{
    /// <summary>
    /// Définition de composant prête pour la bibliothèque : texte SPICE complet (commentaires de provenance compris), symbole
    /// standard de la diode, et rapport de validation dans les notes. L'enregistrement lui-même (<see cref="BibliothequeComposants.Enregistrer"/>)
    /// reste à la charge de l'appelant, après accord de l'utilisateur.
    /// </summary>
    public static DefinitionComposant VersDefinition(this ModeleGenere m)
    {
        var a = ModelesSpice.Analyser(m.Texte);
        var mi = a.Modeles.Single();
        var d = DefinitionComposant.Depuis(mi);
        d.TexteSpice = m.Texte;
        d.Description = $"{Catalogue.Libelle(m.Fiche.Famille, m.Fiche.Polarite)} — générée par Silx depuis la datasheet, non officielle ({(m.Rapport.Statut == StatutModele.Valide ? "validée" : "ÉCARTS")})";
        d.Notes = $"Source : {m.Fiche.Source.Document}{(m.Fiche.Source.Revision != null ? $" rév. {m.Fiche.Source.Revision}" : "")}\n\n{m.Rapport.VersMarkdown()}";
        return d;
    }

    /// <summary>Enregistre le composant dans la bibliothèque et écrit la fiche d'origine à côté (fichier .fiche.json), pour pouvoir régénérer le modèle.</summary>
    public static DefinitionComposant Enregistrer(this ModeleGenere m, BibliothequeComposants bib)
    {
        var d = m.VersDefinition();
        bib.Enregistrer(d);
        if (bib.Dossier != null)
            File.WriteAllText(Path.Combine(bib.Dossier, string.Concat(d.Nom.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == ' ' ? '_' : c)) + ".fiche.json"), m.Fiche.VersJson());
        return d;
    }
}
