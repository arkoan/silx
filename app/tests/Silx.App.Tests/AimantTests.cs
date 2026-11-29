using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Xunit;

namespace Silx.App.Tests;

/// <summary>Aimant des curseurs (Cmd, ou Ctrl hors macOS) : selon la partie saisie, le curseur se cale sur un point remarquable.</summary>
public class AimantTests
{
    static void Shot(MainWindow w, string name)
    {
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var frame = w.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (Environment.GetEnvironmentVariable("SILX_SHOT_DIR") is { } dir) frame!.Save(Path.Combine(dir, name));
    }

    const RawInputModifiers Cmd = RawInputModifiers.Control;   // Ctrl hors macOS ; Cmd (Meta) est aussi accepté

    static async Task<(MainWindow W, Func<double, double, Point> Ecran)> Ouvrir(bool bode, bool sinus = false)
    {
        var w = new MainWindow { Width = 1440, Height = 900 }; w.Show();
        if (bode) w.SelectBanc(w.EtudeCourante.Bancs[1]);
        if (sinus) w.EtudeCourante.Bancs[0].Calque.Components.Single(c => c.Ref == "V1").Value = "SIN(0 1 1000 0)";   // V(OUT) : sinus atténué et retardé
        await w.SimulateAsync();
        w.SetModeTest(false);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var plot = w.PlotControl;
        Point Ecran(double x, double y)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs(); w.CaptureRenderedFrame();
            var px = plot.Plot.GetPixel(new ScottPlot.Coordinates(bode ? Math.Log10(x) : x, y));
            return plot.TranslatePoint(new Point(px.X / plot.DisplayScale, px.Y / plot.DisplayScale), w)!.Value;
        }
        return (w, Ecran);
    }

    static void Clic(MainWindow w, Point p)
    {
        w.MouseDown(p, MouseButton.Left); w.MouseUp(p, MouseButton.Left);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Ligne verticale : sur V(IN) (échelon 0 → 1 V, signal à deux niveaux), Cmd cale le curseur sur le front à 0,5 ms.</summary>
    [AvaloniaFact]
    public async Task Ligne_verticale_avec_Cmd_se_cale_sur_le_front()
    {
        var (w, Ecran) = await Ouvrir(false);
        w.SetCursorMode(true); Clic(w, Ecran(3.0, 1.02)); w.SetCursorMode(false);
        var a = Assert.Single(w.Curseurs);
        Assert.Equal("IN", a.Noeud);
        // Saisie de la ligne verticale (loin du point, à 0,3 V), glisser vers 0,58 ms : sans Cmd, le curseur suit le pointeur.
        w.MouseMove(Ecran(3.0, 0.3)); w.MouseDown(Ecran(3.0, 0.3), MouseButton.Left);
        Assert.Equal(PartieCurseur.Verticale, w.PartieSaisie);
        w.MouseMove(Ecran(0.58, 0.3)); Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(0.58e-3, a.X, 0.01e-3);
        Assert.Null(w.Aimant);
        // Avec Cmd : front montant à 0,5 ms, cercle et étiquette.
        w.MouseMove(Ecran(0.59, 0.3), Cmd); Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.NotNull(w.Aimant);
        Assert.Equal("↑ front", w.Aimant!.Etiquette);
        Assert.Equal(0.5e-3, a.X, 0.01e-3);
        Shot(w, "93-aimant-front.png");
        // Cmd relâché : le curseur reprend le pointeur.
        w.MouseMove(Ecran(0.6, 0.3)); Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Null(w.Aimant); Assert.Equal(0.6e-3, a.X, 0.01e-3);
        w.MouseMove(Ecran(0.59, 0.3), Cmd); w.MouseUp(Ecran(0.59, 0.3), MouseButton.Left, Cmd);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(0.5e-3, a.X, 0.01e-3);   // reste calé après le relâcher
        Assert.Null(w.Aimant);
    }

    /// <summary>Ligne horizontale : le curseur suit le niveau le long de V(OUT) ; avec Cmd, il se cale au niveau de l'autre curseur.</summary>
    [AvaloniaFact]
    public async Task Ligne_horizontale_suit_le_niveau_et_se_cale_sur_l_autre_curseur()
    {
        var (w, Ecran) = await Ouvrir(false);
        static double Vout(double tMs) => tMs <= 0.5 ? 0 : 1 - Math.Exp(-(tMs - 0.5) / 1.0);   // RC 1 kΩ · 1 µF, échelon à 0,5 ms
        w.SetCursorMode(true); Clic(w, Ecran(1.5, Vout(1.5) - 0.02)); Clic(w, Ecran(4.0, Vout(4.0) - 0.02)); w.SetCursorMode(false);
        Assert.Equal(2, w.Curseurs.Count); Assert.All(w.Curseurs, c => Assert.Equal("OUT", c.Noeud));
        var a = w.Curseurs.Single(c => c.Nom == 'A');
        // Saisie de la ligne horizontale de A loin du point (à 8 ms), descente à 0,3 V : t = 0,5 + ln(1/0,7) ms.
        double ya = Vout(a.X * 1e3);
        w.MouseMove(Ecran(8, ya)); w.MouseDown(Ecran(8, ya), MouseButton.Left);
        Assert.Equal(PartieCurseur.Horizontale, w.PartieSaisie);
        w.MouseMove(Ecran(8, 0.3)); Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal((0.5 + Math.Log(1 / 0.7)) * 1e-3, a.X, 0.02e-3);
        // Avec Cmd près du niveau de B (≈ 0,97 V) : A rejoint ce niveau.
        double yb = Vout(4.0);
        w.MouseMove(Ecran(8, yb - 0.01), Cmd); Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.StartsWith("= niveau B", w.Aimant?.Etiquette);
        Assert.Equal(4e-3, a.X, 0.05e-3);
        w.MouseUp(Ecran(8, yb - 0.01), MouseButton.Left, Cmd);
    }

    /// <summary>Bode (RC passe-bas) : ligne verticale avec Cmd près de 150 Hz, calage sur −3 dB (≈ 160 Hz) ; puis 0 dB n'existe pas.</summary>
    [AvaloniaFact]
    public async Task Bode_ligne_verticale_se_cale_sur_moins_3_dB()
    {
        var (w, Ecran) = await Ouvrir(true);
        w.SetCursorMode(true); Clic(w, Ecran(1000, -30)); w.SetCursorMode(false);
        var a = Assert.Single(w.Curseurs);
        w.MouseMove(Ecran(1000, -40)); w.MouseDown(Ecran(1000, -40), MouseButton.Left);
        Assert.Equal(PartieCurseur.Verticale, w.PartieSaisie);
        w.MouseMove(Ecran(152, -40), Cmd); Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal("−3 dB", w.Aimant?.Etiquette);
        Assert.Equal(160.8, a.X, 3.0);
        Shot(w, "94-aimant-bode.png");
        w.MouseUp(Ecran(152, -40), MouseButton.Left, Cmd);
    }

    /// <summary>Point saisi : pointeur en forme de croix fléchée ; la saisie du point prime sur les lignes.</summary>
    [AvaloniaFact]
    public async Task Le_point_du_curseur_se_saisit_en_premier()
    {
        var (w, Ecran) = await Ouvrir(false);
        w.SetCursorMode(true); Clic(w, Ecran(3.0, 1.02)); w.SetCursorMode(false);
        var a = Assert.Single(w.Curseurs);
        w.MouseMove(Ecran(a.X * 1e3, 1)); w.MouseDown(Ecran(a.X * 1e3, 1), MouseButton.Left);
        Assert.Equal(PartieCurseur.Point, w.PartieSaisie);
        // Avec Cmd près de 0,5 ms (front de V(IN) à mi-hauteur) : tous les points, donc le front aussi.
        w.MouseMove(Ecran(0.52, 0.55), Cmd); Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal("↑ front", w.Aimant?.Etiquette);
        w.MouseUp(Ecran(0.52, 0.55), MouseButton.Left, Cmd);
    }

    /// <summary>
    /// Sinus 1 kHz sur le RC : ligne horizontale de V(IN) montée au-dessus de la crête, Cmd → « max » sur la crête ;
    /// ligne verticale près de 3,5 ms, Cmd → passage à 0 V ou intersection avec V(OUT), à l'endroit le plus proche.
    /// </summary>
    [AvaloniaFact]
    public async Task Sinus_maximum_passage_a_zero_et_intersection()
    {
        var (w, Ecran) = await Ouvrir(false, sinus: true);
        static double Vin(double tMs) => Math.Sin(2 * Math.PI * tMs);
        w.SetCursorMode(true); Clic(w, Ecran(3.1, Vin(3.1) + 0.02)); w.SetCursorMode(false);
        var a = Assert.Single(w.Curseurs);
        Assert.Equal("IN", a.Noeud);
        double ya = Vin(a.X * 1e3);
        w.MouseMove(Ecran(8.6, ya)); w.MouseDown(Ecran(8.6, ya), MouseButton.Left);
        Assert.Equal(PartieCurseur.Horizontale, w.PartieSaisie);
        w.MouseMove(Ecran(8.6, 1.08)); Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(3.25e-3, a.X, 0.02e-3);                 // sans Cmd : arrêt au sommet
        w.MouseMove(Ecran(8.6, 1.03), Cmd); Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal("max", w.Aimant?.Etiquette);
        Assert.Equal(3.25e-3, a.X, 0.03e-3);              // point de simulation le plus haut (pas de calcul adaptatif de ngspice)
        Shot(w, "95-aimant-max.png");
        w.MouseUp(Ecran(8.6, 1.03), MouseButton.Left, Cmd);
        // Ligne verticale près de 3,5 ms.
        w.MouseMove(Ecran(3.25, -0.6)); w.MouseDown(Ecran(3.25, -0.6), MouseButton.Left);
        Assert.Equal(PartieCurseur.Verticale, w.PartieSaisie);
        w.MouseMove(Ecran(3.53, -0.6), Cmd); Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Contains(w.Aimant?.Etiquette, new[] { "0 V", "∩ V(OUT)" });
        Assert.Equal(3.5e-3, a.X, 0.05e-3);
        Shot(w, "96-aimant-zero.png");
        w.MouseUp(Ecran(3.53, -0.6), MouseButton.Left, Cmd);
    }

    /// <summary>FFT d'un sinus 1 kHz : glisser la ligne verticale (ou le point) avec Cmd près de 1 kHz cale le curseur sur le pic.</summary>
    [AvaloniaFact]
    public async Task Fft_ligne_verticale_avec_Cmd_se_cale_sur_le_pic()
    {
        var w = new MainWindow { Width = 1440, Height = 900 }; w.Show();
        w.EtudeCourante.Bancs[0].Calque.Components.Single(c => c.Ref == "V1").Value = "SIN(0 1 1000 0)";
        await w.SimulateAsync();
        w.SetModeTest(false);
        w.AfficherFft(true);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs(); w.CaptureRenderedFrame();
        var plot = w.PlotControl;
        Point Ecran(double f, double db)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs(); w.CaptureRenderedFrame();
            var px = plot.Plot.GetPixel(new ScottPlot.Coordinates(Math.Log10(f), db));
            return plot.TranslatePoint(new Point(px.X / plot.DisplayScale, px.Y / plot.DisplayScale), w)!.Value;
        }
        var l = plot.Plot.Axes.GetLimits();
        double yBas = l.Bottom + 0.5 * (l.Top - l.Bottom);
        w.SetCursorMode(true); Clic(w, Ecran(5000, -10)); w.SetCursorMode(false);
        var a = w.Curseurs.First();
        // Ligne verticale, saisie loin du point, glissée vers 1,04 kHz avec Cmd : pic du fondamental à 1 kHz.
        w.MouseMove(Ecran(a.X, yBas)); w.MouseDown(Ecran(a.X, yBas), MouseButton.Left);
        Assert.Equal(PartieCurseur.Verticale, w.PartieSaisie);
        w.MouseMove(Ecran(1040, yBas), Cmd); Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal("pic", w.Aimant?.Etiquette);
        Assert.InRange(a.X, 940, 1060);
        Shot(w, "98-aimant-fft.png");
        w.MouseUp(Ecran(1040, yBas), MouseButton.Left, Cmd);
    }
}
