using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
namespace Silx.Mcp.Tests;

/// <summary>
/// Bout en bout : le serveur est lancé comme le ferait un client MCP (processus séparé, transport stdio), et piloté
/// par le client du SDK officiel.
/// </summary>
public class ProtocoleTests
{
    static async Task<McpClient> Client(string? composants = null)
    {
        var dll = Path.Combine(AppContext.BaseDirectory, "silx-mcp.dll");
        Assert.True(File.Exists(dll), $"Serveur absent : {dll}");
        var transport = new StdioClientTransport(new StdioClientTransportOptions { Name = "silx", Command = "dotnet", Arguments = [dll],
            // Arrière-plan : une application Silx ouverte sur la machine de test ne doit pas recevoir ces appels.
            EnvironmentVariables = new Dictionary<string, string?> { ["SILX_DIRECT"] = "off", ["SILX_COMPOSANTS"] = composants } });
        return await McpClient.CreateAsync(transport);
    }

    static async Task<(JsonElement Json, bool Erreur, string Texte)> Appel(McpClient c, string outil, Dictionary<string, object?>? args = null)
    {
        var r = await c.CallToolAsync(outil, args ?? new());
        var texte = string.Concat(r.Content.OfType<TextContentBlock>().Select(t => t.Text));
        bool erreur = r.IsError == true;
        return (erreur ? default : JsonDocument.Parse(texte).RootElement.Clone(), erreur, texte);
    }

    [Fact]
    public async Task Outils_annonces_en_francais()
    {
        await using var c = await Client();
        Assert.Equal("silx", c.ServerInfo.Name);
        Assert.Contains("bancs de test", c.ServerInstructions);
        var outils = (await c.ListToolsAsync()).Select(t => t.Name).ToHashSet();
        foreach (var n in new[] { "list_projects", "open_project", "open_demo", "describe_project", "list_testbenches", "list_measurements", "list_signals",
                     "get_netlist", "get_operating_point", "get_noise", "run_simulation", "run_campaign", "get_test_summary", "get_worst_case", "get_raw_curve", "set_component_value", "save_project", "close_project", "describe_datasheet_format", "generate_model", "generate_diode_model", "save_model" })
            Assert.Contains(n, outils);
    }

    [Fact]
    public async Task Demo_simulee_puis_monte_carlo()
    {
        await using var c = await Client();
        var (p, _, _) = await Appel(c, "open_demo", new() { ["nom"] = "Ampli émetteur commun" });
        Assert.Equal("p1", p.GetProperty("id").GetString());

        var (sim, err, texte) = await Appel(c, "run_simulation", new() { ["projet"] = "p1" });
        Assert.False(err, texte);
        var banc = sim[0];
        Assert.Equal("PASS", banc.GetProperty("verdict").GetString());
        var gain = banc.GetProperty("criteres").EnumerateArray().Single(x => x.GetProperty("nom").GetString() == "Gain maximal").GetProperty("valeur").GetDouble();
        Assert.InRange(gain, 41, 44);   // ≈ 42 dB (voir Demos)
        Assert.Contains("Réponse en fréquence", texte);   // accents lisibles, non échappés

        var (mc, err2, t2) = await Appel(c, "run_campaign", new() { ["tirages"] = 12, ["graine"] = 3 });
        Assert.False(err2, t2);
        Assert.Equal(12, mc.GetProperty("tirages").GetInt32());
        Assert.True(mc.TryGetProperty("pire_cas", out _));

        var (pire, err3, t3) = await Appel(c, "get_worst_case", new() { ["nombre"] = 3 });
        Assert.False(err3, t3);
        Assert.Equal(3, pire.GetProperty("pires_cas").GetArrayLength());
        Assert.True(pire.GetProperty("pires_cas")[0].GetProperty("valeurs").TryGetProperty("RC", out _));

        var (resume, _, _) = await Appel(c, "get_test_summary");
        Assert.Equal("PASS", resume.GetProperty("verdict").GetString());
        Assert.Contains("12 conformes", resume.GetProperty("bancs")[0].GetProperty("campagne").GetString() ?? "");

        var (courbe, _, _) = await Appel(c, "get_raw_curve", new() { ["signal"] = "V(OUT)", ["max_points"] = 50 });
        Assert.Equal("dB", courbe.GetProperty("unite_y").GetString());
        Assert.InRange(courbe.GetProperty("x").GetArrayLength(), 2, 50);
    }

    [Fact]
    public async Task Erreurs_lisibles()
    {
        await using var c = await Client();
        var (_, err, texte) = await Appel(c, "run_simulation");
        Assert.True(err);
        Assert.Contains("Aucun projet ouvert", texte);
        var (_, err2, t2) = await Appel(c, "open_project", new() { ["chemin"] = "/nulle/part/projet.silx" });
        Assert.True(err2);
        Assert.Contains("introuvable", t2);
    }

    [Fact]
    public async Task Modele_de_diode_depuis_une_datasheet_puis_enregistrement_avec_accord()
    {
        var dossier = Path.Combine(Path.GetTempPath(), "silx-mcp-bib-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            await using var c = await Client(dossier);
            var (fmt, e0, t0) = await Appel(c, "describe_datasheet_format");
            Assert.False(e0, t0);
            Assert.Contains("RECOPIES", fmt.GetProperty("consigne").GetString());

            // Valeurs d'une diode fictive (Is = 2.5 nA, N = 1.75, Rs = 0.57 Ω ; Cjo = 4 pF), recopiées comme le ferait l'IA qui lit le PDF.
            static double Vf(double i) => 1.75 * 8.617333262e-5 * 298.15 * Math.Log(i / 2.5e-9 + 1) + i * 0.57;
            static double Cj(double v) => 4e-12 / Math.Pow(1 + v / 0.7, 0.4);
            var valeurs = new List<Dictionary<string, object?>>();
            foreach (var i in new[] { 1e-3, 1e-2, 0.1 })
                valeurs.Add(new() { ["grandeur"] = "Vf", ["typ"] = Vf(i), ["conditions"] = new Dictionary<string, double> { ["If"] = i }, ["page"] = 2, ["citation"] = $"VF {i} A" });
            foreach (var v in new[] { 0.0, 1.0, 10.0 })
                valeurs.Add(new() { ["grandeur"] = "Cj", ["typ"] = Cj(v), ["conditions"] = new Dictionary<string, double> { ["Vr"] = v, ["f"] = 1e6 }, ["page"] = 3, ["citation"] = $"CT {v} V" });
            var args = new Dictionary<string, object?> { ["composant"] = "TD-1", ["document"] = "td1.pdf", ["revision"] = "B", ["valeurs"] = valeurs };

            var (m, err, texte) = await Appel(c, "generate_diode_model", args);
            Assert.False(err, texte);
            Assert.Equal("m1", m.GetProperty("modele").GetString());
            Assert.Equal("Valide", m.GetProperty("statut").GetString());
            var cjo = m.GetProperty("parametres").EnumerateArray().Single(p => p.GetProperty("nom").GetString() == "Cjo").GetProperty("valeur").GetDouble();
            Assert.InRange(cjo, 3.9e-12, 4.1e-12);
            Assert.Contains("NON OFFICIEL", m.GetProperty("texte_spice").GetString());
            Assert.Contains("Validation contre la datasheet", m.GetProperty("rapport").GetString());

            // Rien n'est enregistré sans l'accord de l'utilisateur.
            var (_, e1, t1) = await Appel(c, "save_model", new() { ["modele"] = "m1" });
            Assert.True(e1); Assert.Contains("accord", t1);
            Assert.False(Directory.Exists(dossier) && Directory.GetFiles(dossier, "*.silxcomp").Length > 0);

            var (ok, e2, t2) = await Appel(c, "save_model", new() { ["modele"] = "m1", ["accord_utilisateur"] = true });
            Assert.False(e2, t2);
            Assert.Equal("TD_1", ok.GetProperty("enregistre").GetString());
            Assert.True(File.Exists(Path.Combine(dossier, "TD_1.silxcomp")));
            Assert.True(File.Exists(Path.Combine(dossier, "TD_1.fiche.json")));

            var (_, e3, t3) = await Appel(c, "save_model", new() { ["modele"] = "m1", ["accord_utilisateur"] = true });
            Assert.True(e3); Assert.Contains("existe déjà", t3);

            var (_, e4, t4) = await Appel(c, "generate_diode_model", new() { ["composant"] = "X", ["document"] = "x.pdf", ["valeurs"] = new[] { new Dictionary<string, object?> { ["grandeur"] = "Vf", ["typ"] = 715.0, ["conditions"] = new Dictionary<string, double> { ["If"] = 0.005 } } } });
            Assert.True(e4); Assert.Contains("peu plausible", t4);   // mV recopiés comme des V : refusé avant toute simulation
        }
        finally { if (Directory.Exists(dossier)) Directory.Delete(dossier, true); }
    }

    [Fact]
    public async Task Modele_de_bipolaire_avec_courbe_lue_sur_une_figure_puis_enregistrement()
    {
        var dossier = Path.Combine(Path.GetTempPath(), "silx-mcp-bib-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            await using var c = await Client(dossier);
            var (fmt, e0, t0) = await Appel(c, "describe_datasheet_format");
            Assert.False(e0, t0);
            Assert.True(fmt.GetProperty("grandeurs").GetProperty("bipolaire").TryGetProperty("hFE", out _));

            // « Datasheet » d'un NPN de petit signal : Is = 1e-14, Bf = 250, Ise = 3e-14, Ikf = 0,3 A, Vaf = 80 V (gain calculé avec la formule du modèle).
            double H(double ic) => Silx.Etude.Datasheet.ExtracteurBjt.Hfe(ic, 5, 1e-14, 250, 0.3, 3e-14, 1.5, 80, 25).Hfe;
            double Vbe(double ic) => Silx.Etude.Datasheet.ExtracteurBjt.Hfe(ic, 5, 1e-14, 250, 0.3, 3e-14, 1.5, 80, 25).Vbe;
            var courbe = new Dictionary<string, object?>
            {
                ["grandeur"] = "hFE", ["abscisse"] = "Ic", ["figure"] = "Fig. 3", ["page"] = 4, ["incertitude"] = 0.05,
                ["conditions"] = new Dictionary<string, double> { ["Vce"] = 5 },
                ["points"] = new[] { 1e-5, 1e-4, 1e-3, 1e-2, 0.1, 0.5 }.Select(i => new[] { i, H(i) }).ToArray(),
            };
            var vbe = new Dictionary<string, object?> { ["grandeur"] = "Vbe", ["typ"] = Vbe(1e-3), ["conditions"] = new Dictionary<string, double> { ["Ic"] = 1e-3, ["Vce"] = 5 }, ["page"] = 3, ["citation"] = "VBE(on) 1 mA" };
            var args = new Dictionary<string, object?> { ["famille"] = "bipolaire", ["polarite"] = "N", ["composant"] = "TQ-1", ["document"] = "tq1.pdf", ["valeurs"] = new[] { vbe }, ["courbes"] = new[] { courbe } };
            var (m, err, texte) = await Appel(c, "generate_model", args);
            Assert.False(err, texte);
            Assert.Equal("Valide", m.GetProperty("statut").GetString());
            double Pm(string n) => m.GetProperty("parametres").EnumerateArray().Single(p => p.GetProperty("nom").GetString() == n).GetProperty("valeur").GetDouble();
            Assert.InRange(Pm("Bf"), 200, 300);
            Assert.Contains(".model TQ_1 NPN(", m.GetProperty("texte_spice").GetString());
            Assert.Contains(m.GetProperty("remarques_sur_la_fiche").EnumerateArray().Select(x => x.GetString()), r => r!.Contains("lue sur figure"));

            var (ok, e2, t2) = await Appel(c, "save_model", new() { ["modele"] = "m1", ["accord_utilisateur"] = true });
            Assert.False(e2, t2);
            Assert.Contains("Bipolaire NPN", ok.GetProperty("message").GetString());
            Assert.True(File.Exists(Path.Combine(dossier, "TQ_1.silxcomp")));

            var (_, e3, t3) = await Appel(c, "generate_model", new() { ["famille"] = "transistor", ["composant"] = "X", ["document"] = "x.pdf" });
            Assert.True(e3); Assert.Contains("Famille inconnue", t3);
        }
        finally { if (Directory.Exists(dossier)) Directory.Delete(dossier, true); }
    }
}
