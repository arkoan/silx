using Silx.App;
using Xunit;
namespace Silx.App.Tests;

/// <summary>Courbe décimée au rendu : même image que la courbe complète (trait lissé), pour beaucoup moins de points.</summary>
public class CourbeDecimeeTests
{
    static (double[] X, double[] Y) Signal(int n)
    {
        var xs = new double[n]; var ys = new double[n];
        for (int i = 0; i < n; i++) { xs[i] = i * 5e-8; ys[i] = Math.Sin(2 * Math.PI * 1e3 * xs[i]) + 0.05 * Math.Sin(2 * Math.PI * 2.3e6 * xs[i]) * Math.Exp(-((xs[i] * 1e3) % 1) * 5); }
        return (xs, ys);
    }

    static SkiaSharp.SKBitmap Image(Action<ScottPlot.Plot> tracer, double? x0 = null, double? x1 = null)
    {
        var p = new ScottPlot.Plot(); tracer(p); p.Axes.Frameless(); p.HideGrid();
        p.Axes.SetLimits(x0 ?? 0, x1 ?? 0.01, -1.2, 1.2);
        return SkiaSharp.SKBitmap.Decode(p.GetImageBytes(800, 300, ScottPlot.ImageFormat.Png));
    }

    /// <summary>
    /// Part des pixels encrés d'une image sans pixel encré à 1 px près dans l'autre (dans les deux sens) :
    /// la forme du trait est comparée, pas l'intensité de l'anticrénelage.
    /// </summary>
    static double Ecart(SkiaSharp.SKBitmap a, SkiaSharp.SKBitmap b)
    {
        bool Encre(SkiaSharp.SKBitmap im, int x, int y) => x >= 0 && y >= 0 && x < im.Width && y < im.Height && im.GetPixel(x, y).Red < 128;
        bool Proche(SkiaSharp.SKBitmap im, int x, int y)
        { for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++) if (Encre(im, x + dx, y + dy)) return true; return false; }
        int encre = 0, seul = 0;
        for (int y = 0; y < a.Height; y++) for (int x = 0; x < a.Width; x++)
        {
            if (Encre(a, x, y)) { encre++; if (!Proche(b, x, y)) seul++; }
            if (Encre(b, x, y)) { encre++; if (!Proche(a, x, y)) seul++; }
        }
        return (double)seul / Math.Max(encre, 1);
    }

    [Theory]
    [InlineData(0, 0.01)]        // vue complète, 10 périodes avec oscillations amorties : ~250 points par pixel
    [InlineData(0.0025, 0.00252)]   // zoom fort : tous les points visibles tracés tels quels
    public void Meme_image_que_la_courbe_complete(double x0, double x1)
    {
        var (xs, ys) = Signal(200_000);
        CourbeDecimee? dec = null;
        var a = Image(p => { dec = new CourbeDecimee(xs, ys) { Color = ScottPlot.Colors.Black, LineWidth = 1.5f }; p.Add.Plottable(dec); }, x0, x1);
        var b = Image(p => { var s = p.Add.ScatterLine(xs, ys); s.Color = ScottPlot.Colors.Black; s.LineWidth = 1.5f; }, x0, x1);
        var dir = Environment.GetEnvironmentVariable("SILX_SHOTS");
        if (dir != null) { File.WriteAllBytes(Path.Combine(dir, $"dec-{x0}.png"), a.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100).ToArray()); File.WriteAllBytes(Path.Combine(dir, $"full-{x0}.png"), b.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100).ToArray()); }
        Assert.True(Ecart(a, b) < 0.01, $"écart {Ecart(a, b):P1}");
        Assert.True(dec!.PointsTraces < 4 * 800 * 2 + 10);   // borné par la largeur, pas par les 200 000 points
    }
}
