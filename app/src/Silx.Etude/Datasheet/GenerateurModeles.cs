using Silx.Core.Simulation;
namespace Silx.Etude.Datasheet;

/// <summary>Point d'entrée unique : choisit la chaîne de génération d'après la famille de la fiche.</summary>
public static class GenerateurModeles
{
    public static Task<ModeleGenere> GenererAsync(FicheDatasheet fiche, NgspiceRunner? runner = null, CancellationToken ct = default) => fiche.Famille switch
    {
        FamilleComposant.Bipolaire => GenerateurBjt.GenererAsync(fiche, runner, ct),
        FamilleComposant.Mosfet => GenerateurMosfet.GenererAsync(fiche, runner, ct),
        FamilleComposant.Jfet => GenerateurJfet.GenererAsync(fiche, runner, ct),
        _ => GenerateurDiode.GenererAsync(fiche, runner, null, ct),
    };
}
