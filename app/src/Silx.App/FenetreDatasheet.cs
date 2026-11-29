using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Silx.Etude;
using Silx.Etude.Datasheet;
namespace Silx.App;

/// <summary>
/// Modèle de diode depuis une datasheet, saisie à la main : l'utilisateur recopie les lignes du tableau des caractéristiques
/// (Vf, Cj, Trr, Vbr, Ir) avec leurs conditions ; Silx calcule les paramètres, simule le modèle et affiche le rapport d'écarts
/// contre la datasheet ; l'utilisateur enregistre le modèle dans la bibliothèque s'il est satisfait. La fiche saisie est la
/// même que celle que remplit une IA connectée par MCP : seul le moyen de la remplir change.
/// </summary>
public sealed class FenetreDatasheet : Window
{
    sealed class Ligne
    {
        public ComboBox Grandeur = new() { ItemsSource = GrandeurDiode.Toutes, SelectedIndex = 0, Width = 80 };
        public TextBox Conditions = new() { Width = 200, Watermark = "If=10m" };
        public TextBox Min = new() { Width = 80, Watermark = "min" }, Typ = new() { Width = 80, Watermark = "typ" }, Max = new() { Width = 80, Watermark = "max" };
        public TextBox Page = new() { Width = 50, Watermark = "page" };
        public CheckBox Calage = new() { IsChecked = true, Content = "calage" };
        public StackPanel Vue = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    }
    static readonly Dictionary<string, string> Exemples = new() { ["Vf"] = "If=10m", ["Cj"] = "Vr=0 f=1meg", ["Trr"] = "If=10m Ir=10m Rl=100", ["Vbr"] = "Ir=100u", ["Ir"] = "Vr=20" };

    readonly TextBox _composant = new() { Width = 160, Watermark = "1N4148" }, _document = new() { Width = 260, Watermark = "datasheet.pdf" }, _temperature = new() { Width = 60, Text = "25" };
    readonly StackPanel _lignes = new() { Spacing = 4 };
    readonly List<Ligne> _l = new();
    readonly TextBox _rapport = new() { IsReadOnly = true, AcceptsReturn = true, FontFamily = new FontFamily("Menlo,Consolas,monospace"), FontSize = 11.5, TextWrapping = TextWrapping.NoWrap, MinHeight = 200 };
    readonly TextBlock _etat = new() { FontSize = Ui.Aide, Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap };
    readonly Button _generer = new() { Content = "Générer et valider" }, _enregistrer = new() { Content = "Enregistrer dans la bibliothèque", IsEnabled = false };
    readonly BibliothequeComposants _bib;
    readonly Action<DefinitionComposant> _apres;
    string? _sha;

    public ModeleGenere? Resultat { get; private set; }
    public TextBox Rapport => _rapport;
    public Button Generer => _generer;
    public Button Enregistrer => _enregistrer;
    public TextBlock Etat => _etat;

    public FenetreDatasheet(BibliothequeComposants bib, Action<DefinitionComposant> apresEnregistrement)
    {
        _bib = bib; _apres = apresEnregistrement;
        Title = "Modèle de diode depuis une datasheet"; Width = 900; Height = 760; MinWidth = 760; MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; Background = Ui.Surface;
        var pdf = new Button { Content = "Choisir le PDF…" };
        pdf.Click += async (_, _) => await ChoisirPdfAsync();
        var entete = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        entete.Children.Add(Ui.Label("Composant")); entete.Children.Add(_composant);
        entete.Children.Add(Ui.Label("Document")); entete.Children.Add(_document); entete.Children.Add(pdf);
        entete.Children.Add(Ui.Label("Calage à (°C)")); entete.Children.Add(_temperature);

        var ajouter = new Button { Content = "+ Ligne" };
        ajouter.Click += (_, _) => AjouterLigne();
        _generer.Click += async (_, _) => await GenererAsync();
        _enregistrer.Click += (_, _) => EnregistrerModele();
        var boutons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        boutons.Children.Add(ajouter); boutons.Children.Add(_generer); boutons.Children.Add(_enregistrer);

        var haut = new StackPanel { Spacing = 8, Margin = new Thickness(16, 14, 16, 8) };
        haut.Children.Add(Ui.Title("Modèle de diode depuis une datasheet"));
        haut.Children.Add(Ui.Hint("Recopiez les lignes du tableau « Electrical Characteristics » du document : une ligne par valeur et par condition de test. Notation ingénieur (10m, 4p, 4n, 1meg) ; " +
            "le min, le typ et le max sont séparés, laissez vide ce qui n'est pas publié. Au moins une tension directe Vf (avec If) est nécessaire ; avec trois points Vf et deux capacités Cj, le modèle est calé sans valeur par défaut."));
        haut.Children.Add(entete);
        haut.Children.Add(Ui.Section("Valeurs de la datasheet"));
        haut.Children.Add(_lignes);
        haut.Children.Add(boutons);
        haut.Children.Add(_etat);
        var racine = new DockPanel();
        DockPanel.SetDock(haut, Dock.Top); racine.Children.Add(haut);
        racine.Children.Add(new Border { Margin = new Thickness(16, 4, 16, 14), Child = new ScrollViewer { Content = _rapport, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto } });
        Content = new ScrollViewer { Content = racine };
        foreach (var g in new[] { "Vf", "Vf", "Vf", "Cj", "Cj", "Trr" }) AjouterLigne(g);
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    Ligne AjouterLigne(string grandeur = "Vf")
    {
        var l = new Ligne { Grandeur = { SelectedItem = grandeur } };
        l.Conditions.Watermark = Exemples[grandeur];
        l.Grandeur.SelectionChanged += (_, _) => l.Conditions.Watermark = Exemples.GetValueOrDefault(l.Grandeur.SelectedItem as string ?? "Vf", "");
        var suppr = new Button { Content = "✕", Padding = new Thickness(6, 2) };
        suppr.Click += (_, _) => { _l.Remove(l); _lignes.Children.Remove(l.Vue); };
        foreach (Control c in new Control[] { l.Grandeur, l.Conditions, l.Min, l.Typ, l.Max, l.Page, l.Calage, suppr }) l.Vue.Children.Add(c);
        _l.Add(l); _lignes.Children.Add(l.Vue);
        return l;
    }

    /// <summary>Remplit une ligne (utilisé par les tests et par un futur import de fiche).</summary>
    public void Remplir(string grandeur, string conditions, string? min, string? typ, string? max, string? page = null, bool calage = true)
    {
        var l = _l.FirstOrDefault(x => (x.Grandeur.SelectedItem as string) == grandeur && string.IsNullOrWhiteSpace(x.Conditions.Text) && string.IsNullOrWhiteSpace(x.Min.Text + x.Typ.Text + x.Max.Text)) ?? AjouterLigne(grandeur);
        l.Conditions.Text = conditions; l.Min.Text = min; l.Typ.Text = typ; l.Max.Text = max; l.Page.Text = page; l.Calage.IsChecked = calage;
    }

    public void NommerComposant(string composant, string document) { _composant.Text = composant; _document.Text = document; }

    async Task ChoisirPdfAsync()
    {
        var f = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Datasheet (PDF)", AllowMultiple = false, FileTypeFilter = [new("PDF") { Patterns = ["*.pdf"] }] });
        if (f.Count == 0) return;
        _document.Text = f[0].Name;
        if (f[0].TryGetLocalPath() is { } chemin) { try { _sha = ExtractionPdf.Sha256(chemin); } catch (IOException) { _sha = null; } }
        if (string.IsNullOrWhiteSpace(_composant.Text)) _composant.Text = Path.GetFileNameWithoutExtension(f[0].Name);
    }

    /// <summary>Fiche saisie. Lève <see cref="ErreurDatasheet"/> si une cellule n'est pas lisible.</summary>
    public FicheDatasheet Fiche()
    {
        var fiche = new FicheDatasheet { Composant = (_composant.Text ?? "").Trim(), Source = new SourceDocument { Document = (_document.Text ?? "").Trim(), Sha256 = _sha } };
        if (!SpiceNumber.TryParse(_temperature.Text, out var t)) throw new ErreurDatasheet($"Température illisible : « {_temperature.Text} ».");
        fiche.TemperatureC = t;
        int n = 0;
        foreach (var l in _l)
        {
            n++;
            string g = (l.Grandeur.SelectedItem as string) ?? "Vf";
            if (string.IsNullOrWhiteSpace(l.Min.Text + l.Typ.Text + l.Max.Text + l.Conditions.Text)) continue;   // ligne vide : ignorée
            double? Val(TextBox b, string nom)
            {
                if (string.IsNullOrWhiteSpace(b.Text)) return null;
                if (!SpiceNumber.TryParse(b.Text, out var v)) throw new ErreurDatasheet($"Ligne {n} ({g}) : {nom} illisible : « {b.Text} ».");
                return v;
            }
            var v = new ValeurDatasheet { Grandeur = g, Min = Val(l.Min, "min"), Typ = Val(l.Typ, "typ"), Max = Val(l.Max, "max"), Statut = StatutValeur.Saisi, Calage = l.Calage.IsChecked == true };
            if (!string.IsNullOrWhiteSpace(l.Page.Text)) v.Page = int.TryParse(l.Page.Text, out var p) ? p : throw new ErreurDatasheet($"Ligne {n} : numéro de page illisible.");
            foreach (var jeton in (l.Conditions.Text ?? "").Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = jeton.Split('=', 2);
                if (kv.Length != 2 || !SpiceNumber.TryParse(kv[1], out var cv)) throw new ErreurDatasheet($"Ligne {n} ({g}) : condition illisible « {jeton} » (écrire par exemple If=10m).");
                v.Conditions[kv[0]] = cv;
            }
            fiche.Valeurs.Add(v);
        }
        return fiche;
    }

    public async Task GenererAsync()
    {
        _enregistrer.IsEnabled = false; Resultat = null;
        try
        {
            var fiche = Fiche();
            _generer.IsEnabled = false; _etat.Text = "Calcul des paramètres et simulation avec ngspice…"; _etat.Foreground = Ui.Muted;
            var m = await GenerateurDiode.GenererAsync(fiche);
            Resultat = m;
            _rapport.Text = m.Rapport.VersMarkdown().Replace("**", "") + "\n" + string.Join("\n", m.Remarques.Select(r => "• " + r.Message)) + "\n\n" + m.Texte;
            bool ok = m.Rapport.Statut == StatutModele.Valide;
            _etat.Text = ok ? $"Modèle « {m.Nom} » validé contre la datasheet ({m.Rapport.Resume})." : $"Modèle « {m.Nom} » : des grandeurs sont hors tolérance ({m.Rapport.Resume}). Vérifiez les valeurs recopiées avant d'enregistrer.";
            _etat.Foreground = ok ? Ui.PassBrush : Ui.WarnBrush;
            _enregistrer.IsEnabled = true;
            _enregistrer.Content = ok ? "Enregistrer dans la bibliothèque" : "Enregistrer malgré les écarts";
        }
        catch (ErreurDatasheet ex) { _etat.Text = "⛔ " + ex.Message; _etat.Foreground = Ui.FailBrush; }
        catch (Exception ex) when (ex is Silx.Core.Simulation.NgspiceException or InvalidOperationException or IOException)
        { _etat.Text = "⛔ Simulation impossible : " + ex.Message.Split('\n')[0]; _etat.Foreground = Ui.FailBrush; }
        finally { _generer.IsEnabled = true; }
    }

    public void EnregistrerModele()
    {
        if (Resultat is not { } m) return;
        var d = m.Enregistrer(_bib);
        _apres(d);
        _etat.Text = $"« {d.Nom} » est dans la bibliothèque (catégorie Diode de la palette). Le rapport de validation est dans ses notes.";
        _etat.Foreground = Ui.PassBrush; _enregistrer.IsEnabled = false;
    }
}
