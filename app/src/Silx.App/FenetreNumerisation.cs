using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Silx.Etude;
using Silx.Etude.Datasheet;
namespace Silx.App;

/// <summary>
/// Lecture d'une courbe d'une figure de datasheet : on charge l'image (capture PNG/JPG de la figure), on pose deux repères sur chaque
/// axe avec leur valeur lue sur la graduation (axe linéaire ou logarithmique), puis on clique des points sur la courbe. Les pixels sont
/// convertis par le <see cref="Numeriseur"/> ; la courbe obtenue rejoint la fiche comme valeurs « lues sur figure », avec une
/// incertitude (8 % par défaut) et une tolérance de validation élargie. L'utilisateur vérifie les points lus dans le tableau avant de les ajouter.
/// </summary>
public sealed class FenetreNumerisation : Window
{
    public enum Mode { Aucun, X1, X2, Y1, Y2, Points }

    readonly FamilleComposant _famille;
    readonly Action<CourbeDatasheet> _ajouter;
    readonly Image _image = new() { Stretch = Stretch.None, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    readonly Canvas _calque = new() { IsHitTestVisible = false };
    readonly ComboBox _grandeur = new() { Width = 100 };
    readonly TextBox _abscisse = new() { Width = 70, Watermark = "Ic" }, _conditions = new() { Width = 150, Watermark = "Vce=5" }, _incertitude = new() { Width = 50, Text = "8" }, _figure = new() { Width = 120, Watermark = "Fig. 3" }, _page = new() { Width = 40 };
    readonly CheckBox _logX = new() { Content = "x log" }, _logY = new() { Content = "y log" };
    readonly TextBox _vx1 = new() { Width = 70 }, _vx2 = new() { Width = 70 }, _vy1 = new() { Width = 70 }, _vy2 = new() { Width = 70 };
    readonly Dictionary<Mode, Button> _boutons = new();
    readonly Dictionary<Mode, double?> _pixel = new() { [Mode.X1] = null, [Mode.X2] = null, [Mode.Y1] = null, [Mode.Y2] = null };
    readonly List<(double X, double Y)> _points = new();
    readonly TextBlock _etat = new() { FontSize = Ui.Aide, Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap };
    readonly TextBox _table = new() { IsReadOnly = true, AcceptsReturn = true, FontFamily = new FontFamily("Menlo,Consolas,monospace"), FontSize = 11.5, Height = 110 };
    readonly Button _ajouterBtn = new() { Content = "Ajouter la courbe à la fiche", IsEnabled = false };
    Mode _mode = Mode.Aucun;
    Bitmap? _bitmap;

    public FenetreNumerisation(FamilleComposant famille, Action<CourbeDatasheet> ajouter)
    {
        _famille = famille; _ajouter = ajouter;
        Title = "Lire une courbe de la datasheet"; Width = 1100; Height = 820; MinWidth = 800; MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; Background = Ui.Surface;
        _grandeur.ItemsSource = Catalogue.Noms(famille); _grandeur.SelectedIndex = 0;

        var charger = new Button { Content = "Choisir l'image…" };
        charger.Click += async (_, _) => await ChoisirImageAsync();
        var l1 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (Control c in new Control[] { charger, Ui.Label("Grandeur (y)"), _grandeur, Ui.Label("Abscisse (x)"), _abscisse, Ui.Label("Autres conditions"), _conditions, Ui.Label("Figure"), _figure, Ui.Label("Page"), _page, Ui.Label("Incertitude %"), _incertitude })
            l1.Children.Add(c);
        var l2 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        void Repere(Mode m, string titre, TextBox valeur)
        {
            var b = new Button { Content = titre }; b.Click += (_, _) => Choisir(m); _boutons[m] = b;
            l2.Children.Add(b); l2.Children.Add(valeur);
        }
        Repere(Mode.X1, "Repère x 1", _vx1); Repere(Mode.X2, "Repère x 2", _vx2); l2.Children.Add(_logX);
        l2.Children.Add(Ui.Separator());
        Repere(Mode.Y1, "Repère y 1", _vy1); Repere(Mode.Y2, "Repère y 2", _vy2); l2.Children.Add(_logY);
        var pts = new Button { Content = "Cliquer des points" }; pts.Click += (_, _) => Choisir(Mode.Points); _boutons[Mode.Points] = pts;
        var annuler = new Button { Content = "Retirer le dernier point" }; annuler.Click += (_, _) => { if (_points.Count > 0) { _points.RemoveAt(_points.Count - 1); Redessiner(); } };
        var effacer = new Button { Content = "Effacer les points" }; effacer.Click += (_, _) => { _points.Clear(); Redessiner(); };
        _ajouterBtn.Click += (_, _) => AjouterALaFiche();
        var l3 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (Control c in new Control[] { pts, annuler, effacer, _ajouterBtn }) l3.Children.Add(c);
        foreach (var t in new[] { _vx1, _vx2, _vy1, _vy2, _abscisse, _conditions, _incertitude }) t.TextChanged += (_, _) => Redessiner();
        _logX.IsCheckedChanged += (_, _) => Redessiner(); _logY.IsCheckedChanged += (_, _) => Redessiner();

        var haut = new StackPanel { Spacing = 8, Margin = new Thickness(16, 14, 16, 8) };
        haut.Children.Add(Ui.Title("Lire une courbe de la datasheet"));
        haut.Children.Add(Ui.Hint("1) Choisissez une capture de la figure. 2) Pour chaque axe, cliquez « Repère », puis cliquez sur une graduation de l'image et tapez sa valeur (notation ingénieur : 10m, 100n). Prenez deux graduations éloignées. " +
            "3) « Cliquer des points » : cliquez 4 à 10 points le long de la courbe. Les valeurs lues sont approximatives (± l'incertitude) : Silx élargit la tolérance de validation en conséquence."));
        haut.Children.Add(l1); haut.Children.Add(l2); haut.Children.Add(l3); haut.Children.Add(_etat);
        var zone = new Grid(); zone.Children.Add(_image); zone.Children.Add(_calque);
        zone.PointerPressed += (_, e) => { var p = e.GetPosition(_image); Cliquer(p.X, p.Y); };
        var racine = new DockPanel();
        DockPanel.SetDock(haut, Dock.Top); racine.Children.Add(haut);
        DockPanel.SetDock(_table, Dock.Bottom); _table.Margin = new Thickness(16, 4, 16, 14); racine.Children.Add(_table);
        racine.Children.Add(new Border { Margin = new Thickness(16, 4), BorderBrush = Ui.Line, BorderThickness = new Thickness(1), Child = new ScrollViewer { Content = zone, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto } });
        Content = racine;
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Redessiner();
    }

    public TextBlock Etat => _etat;
    public TextBox Table => _table;
    public Button AjouterBouton => _ajouterBtn;
    public IReadOnlyList<(double X, double Y)> Points => _points;

    public void Configurer(string grandeur, string abscisse, string conditions = "", bool logX = false, bool logY = false, string figure = "", string page = "")
    { _grandeur.SelectedItem = grandeur; _abscisse.Text = abscisse; _conditions.Text = conditions; _logX.IsChecked = logX; _logY.IsChecked = logY; _figure.Text = figure; _page.Text = page; }

    public void ChargerImage(Bitmap b) { _bitmap = b; _image.Source = b; _image.Width = b.Size.Width; _image.Height = b.Size.Height; _etat.Text = $"Image chargée ({b.PixelSize.Width} × {b.PixelSize.Height} pixels)."; Redessiner(); }

    async Task ChoisirImageAsync()
    {
        var f = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Capture de la figure", AllowMultiple = false, FileTypeFilter = [FilePickerFileTypes.ImageAll] });
        if (f.Count == 0) return;
        try { await using var s = await f[0].OpenReadAsync(); ChargerImage(new Bitmap(s)); }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException) { _etat.Text = "⛔ Image illisible : " + ex.Message; _etat.Foreground = Ui.FailBrush; }
    }

    void Choisir(Mode m) { _mode = m; foreach (var b in _boutons) Ui.SetActive(b.Value, b.Key == m); }

    /// <summary>Clic sur l'image (pixels de l'image). Selon le mode : pose un repère d'axe ou ajoute un point de la courbe.</summary>
    public void Cliquer(double x, double y)
    {
        switch (_mode)
        {
            case Mode.X1 or Mode.X2: _pixel[_mode] = x; break;
            case Mode.Y1 or Mode.Y2: _pixel[_mode] = y; break;
            case Mode.Points: _points.Add((x, y)); break;
            default: _etat.Text = "Choisissez d'abord ce que vous voulez poser : un repère d'axe ou des points."; return;
        }
        Redessiner();
    }

    /// <summary>Pose un repère d'axe sans passer par la souris (tests).</summary>
    public void PoserRepere(Mode m, double pixel, string valeur)
    {
        _pixel[m] = pixel;
        (m switch { Mode.X1 => _vx1, Mode.X2 => _vx2, Mode.Y1 => _vy1, _ => _vy2 }).Text = valeur;
        Redessiner();
    }
    public void ChoisirMode(Mode m) => Choisir(m);

    Numeriseur? Construire(out string? erreur)
    {
        erreur = null;
        if (_pixel.Values.Any(v => v == null)) { erreur = "Posez les quatre repères (deux par axe)."; return null; }
        double? V(TextBox t) => SpiceNumber.TryParse(t.Text, out var v) ? v : null;
        if (V(_vx1) is not { } a || V(_vx2) is not { } b || V(_vy1) is not { } c || V(_vy2) is not { } d) { erreur = "Tapez la valeur de chaque repère (ex. 10m)."; return null; }
        try { return new Numeriseur(new(_pixel[Mode.X1]!.Value, a), new(_pixel[Mode.X2]!.Value, b), new(_pixel[Mode.Y1]!.Value, c), new(_pixel[Mode.Y2]!.Value, d), _logX.IsChecked == true, _logY.IsChecked == true); }
        catch (ErreurDatasheet ex) { erreur = ex.Message; return null; }
    }

    Dictionary<string, double> Conditions()
    {
        var r = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var jeton in (_conditions.Text ?? "").Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = jeton.Split('=', 2);
            if (kv.Length != 2 || !SpiceNumber.TryParse(kv[1], out var v)) throw new ErreurDatasheet($"Condition illisible « {jeton} » (écrire par exemple Vce=5).");
            r[kv[0]] = v;
        }
        return r;
    }

    /// <summary>Courbe lue, ou lève <see cref="ErreurDatasheet"/> si les repères ou les champs sont incomplets.</summary>
    public CourbeDatasheet Courbe()
    {
        var n = Construire(out var err) ?? throw new ErreurDatasheet(err!);
        if (_points.Count < 2) throw new ErreurDatasheet("Cliquez au moins deux points sur la courbe.");
        if (string.IsNullOrWhiteSpace(_abscisse.Text)) throw new ErreurDatasheet("Indiquez la condition portée en abscisse (Ic, Vgs, Vcb, Vds…).");
        if (!double.TryParse(_incertitude.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var inc) && !double.TryParse(_incertitude.Text, out inc) || inc <= 0 || inc > 50)
            throw new ErreurDatasheet("Incertitude : un pourcentage entre 0 et 50.");
        int? page = int.TryParse(_page.Text, out var pg) ? pg : null;
        return n.Courbe((string)_grandeur.SelectedItem!, _abscisse.Text!.Trim(), _points, string.IsNullOrWhiteSpace(_figure.Text) ? null : _figure.Text!.Trim(), page, Conditions(), inc / 100);
    }

    public void AjouterALaFiche()
    {
        try
        {
            var c = Courbe(); _ajouter(c);
            _etat.Text = $"Courbe {c.Grandeur} ajoutée à la fiche ({c.Points.Count} points). Vous pouvez en lire une autre."; _etat.Foreground = Ui.PassBrush;
            _points.Clear(); Redessiner();
        }
        catch (ErreurDatasheet ex) { _etat.Text = "⛔ " + ex.Message; _etat.Foreground = Ui.FailBrush; }
    }

    void Redessiner()
    {
        _calque.Children.Clear();
        foreach (var (m, p) in _pixel.Where(k => k.Value != null).Select(k => (k.Key, k.Value!.Value)))
        {
            bool horizontal = m is Mode.Y1 or Mode.Y2;
            var l = new Line { Stroke = Ui.AccentBrush, StrokeThickness = 1, StartPoint = horizontal ? new Point(0, p) : new Point(p, 0), EndPoint = horizontal ? new Point(_image.Width is double w && !double.IsNaN(w) ? w : 2000, p) : new Point(p, _image.Height is double h && !double.IsNaN(h) ? h : 2000) };
            _calque.Children.Add(l);
        }
        foreach (var (x, y) in _points)
        {
            var e = new Ellipse { Width = 9, Height = 9, Stroke = Ui.FailBrush, StrokeThickness = 1.5, Fill = new SolidColorBrush(Color.FromArgb(70, 185, 28, 28)) };
            Canvas.SetLeft(e, x - 4.5); Canvas.SetTop(e, y - 4.5); _calque.Children.Add(e);
        }
        var n = Construire(out var err);
        if (n == null || _points.Count == 0) { _table.Text = n == null ? (err ?? "") : "Cliquez des points sur la courbe."; _ajouterBtn.IsEnabled = false; return; }
        var pts = _points.Select(p => n.Point(p.X, p.Y)).OrderBy(p => p.X).ToList();
        _table.Text = $"{_abscisse.Text,-8} {_grandeur.SelectedItem}\n" + string.Join("\n", pts.Select(p => $"{Fmt.Si(p.X),-8} {Fmt.Si(p.Y)}"));
        _ajouterBtn.IsEnabled = _points.Count >= 2;
    }
}
