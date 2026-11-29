using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Silx.Etude;
using Silx.Etude.Datasheet;
using Xunit;
namespace Silx.App.Tests;

/// <summary>Fenêtre « modèle de diode depuis une datasheet » : saisie à la main, rapport, enregistrement dans la palette.</summary>
public class UiDatasheetTests
{
    static string E(double v) => v.ToString("G6", System.Globalization.CultureInfo.InvariantCulture);

    [AvaloniaFact]
    public async Task Saisie_manuelle_rapport_et_enregistrement_dans_la_palette()
    {
        var w = new MainWindow { Width = 1440, Height = 900 }; w.Show();
        var f = w.OuvrirModeleDatasheet();
        f.NommerComposant("UI-1", "ui1.pdf");
        // Valeurs d'une diode fictive (Is = 2.5 nA, N = 1.75, Rs = 0.57 Ω, Cjo = 4 pF, M = 0.4).
        foreach (var i in new[] { 1e-3, 1e-2, 0.1 })
            f.Remplir("Vf", $"If={E(i)}", null, E(ExtracteurDiode.Vf(i, 2.5e-9, 1.75, 0.57, 25)), null, "2");
        foreach (var v in new[] { 0.0, 4.0 })
            f.Remplir("Cj", $"Vr={E(v)} f=1meg", null, E(ExtracteurDiode.Cj(v, 4e-12, 0.7, 0.4)), null, "3");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        await f.GenererAsync();
        Assert.NotNull(f.Resultat);
        Assert.Contains("validé", f.Etat.Text);
        Assert.Contains("Validation contre la datasheet", f.Rapport.Text);
        Assert.True(f.Enregistrer.IsEnabled);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var frame = f.CaptureRenderedFrame();
        if (frame != null && Environment.GetEnvironmentVariable("SILX_SHOT_DIR") is { } dir) frame.Save(Path.Combine(dir, "40-modele-datasheet.png"));

        f.EnregistrerModele();
        Assert.Contains(w.Bibliotheque.Definitions, d => d.Nom == "UI_1" && d.Type == TypeModele.Diode);
        Assert.Contains("ui1.pdf", w.Bibliotheque.Definitions.Single(d => d.Nom == "UI_1").Notes);
        Assert.False(f.Enregistrer.IsEnabled);
    }

    [AvaloniaFact]
    public async Task Cellule_illisible_et_fiche_incomplete_sont_signalees_sans_simuler()
    {
        var w = new MainWindow { Width = 1440, Height = 900 }; w.Show();
        var f = w.OuvrirModeleDatasheet();
        f.NommerComposant("UI-2", "ui2.pdf");
        f.Remplir("Vf", "If=10m", null, "7,15 volts-ish", null);   // cellule illisible : refusée en clair, rien n'est simulé
        await f.GenererAsync();
        Assert.Null(f.Resultat);
        Assert.StartsWith("⛔", f.Etat.Text);

        // Nouvelle fenêtre, nom du composant vide : « 715mV » est lu comme 0,715 V, mais la fiche est refusée avant toute simulation.
        var g = w.OuvrirModeleDatasheet();
        g.Remplir("Vf", "If=10m", null, "715mV", null);
        g.NommerComposant("", "ui2.pdf");
        await g.GenererAsync();
        f = g;
        await f.GenererAsync();
        Assert.Contains("Nom du composant", f.Etat.Text);   // lève une erreur de fiche avant toute simulation
        Assert.False(f.Enregistrer.IsEnabled);
    }
}
