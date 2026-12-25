using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace WinProvision.Gui.Tests;

/// <summary>
/// Garante que a aba de licenças de terceiros em <c>AboutDialog.cs</c> mantenha sincronismo
/// com os pacotes NuGet de <c>Directory.Packages.props</c> e com os manifestos <c>Tools/*/tool.json</c>.
/// </summary>
public sealed partial class AboutDialogComponentsTests
{
    private static readonly HashSet<string> TestOnlyPackages = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft.NET.Test.Sdk",
        "xunit",
        "xunit.runner.visualstudio",
    };

    private static string RepoRoot
    {
        get
        {
            string root = AppContext.BaseDirectory;
            while (!File.Exists(Path.Combine(root, "Directory.Packages.props")))
                root = Path.GetDirectoryName(root) ?? throw new DirectoryNotFoundException("Raiz do repositório não encontrada.");
            return root;
        }
    }

    private static string ReadComponentsBlock()
    {
        string path = Path.Combine(RepoRoot, "src", "Apps", "WinProvision.Gui", "Features", "More", "AboutDialog.cs");
        string source = File.ReadAllText(path);

        int start = source.IndexOf("Components =", StringComparison.Ordinal);
        Assert.True(start >= 0, "Bloco 'Components =' não encontrado em AboutDialog.cs.");

        int end = source.IndexOf("];", start, StringComparison.Ordinal);
        Assert.True(end > start, "Fechamento '];' do bloco Components não encontrado em AboutDialog.cs.");

        return source[start..end];
    }

    private static List<(string Name, string License, string Url)> ParseComponents(string block)
    {
        var entries = new List<(string Name, string License, string Url)>();
        foreach (Match match in TupleEntryRegex().Matches(block))
        {
            entries.Add((
                match.Groups[1].Value,
                match.Groups[2].Value,
                match.Groups[3].Value));
        }
        return entries;
    }

    [Fact]
    public void EveryComponentEntryHasNonEmptyFieldsAndHttpsUrl()
    {
        string block = ReadComponentsBlock();
        var entries = ParseComponents(block);

        Assert.NotEmpty(entries);
        foreach (var (name, license, url) in entries)
        {
            Assert.False(string.IsNullOrWhiteSpace(name), "Entrada de Components com Name vazio.");
            Assert.False(string.IsNullOrWhiteSpace(license), $"Entrada '{name}' com License vazio.");
            Assert.StartsWith("https://", url, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void EveryToolManifestIsListedInAboutDialogComponents()
    {
        string toolsRoot = Path.Combine(RepoRoot, "Tools");
        string block = ReadComponentsBlock();
        var entries = ParseComponents(block);

        string[] manifests = Directory.GetDirectories(toolsRoot)
            .Select(dir => Path.Combine(dir, "tool.json"))
            .Where(File.Exists)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        Assert.NotEmpty(manifests);

        foreach (string manifest in manifests)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(manifest));
            var root = doc.RootElement;

            string? name = root.TryGetProperty("name", out var nameProp) ? nameProp.GetString() : null;
            string? id = root.TryGetProperty("id", out var idProp) ? idProp.GetString() : name;
            string? sourceUrl = root.TryGetProperty("sourceUrl", out var sourceProp) ? sourceProp.GetString() : null;
            string? homepage = root.TryGetProperty("homepage", out var homeProp) ? homeProp.GetString() : null;

            Assert.False(string.IsNullOrWhiteSpace(id), $"Manifesto '{manifest}' sem propriedade 'id' ou 'name'.");
            Assert.False(string.IsNullOrWhiteSpace(sourceUrl), $"Manifesto '{manifest}' sem propriedade 'sourceUrl'.");

            if (string.Equals(id, "gsudo", StringComparison.OrdinalIgnoreCase))
            {
                Assert.Contains("https://github.com/winprovision-services/gsudo", block, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("https://github.com/gerardog/gsudo", block, StringComparison.OrdinalIgnoreCase);
            }

            bool urlMatches = entries.Any(entry =>
                string.Equals(entry.Url, sourceUrl, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(homepage)
                    && sourceUrl.StartsWith(homepage, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(entry.Url, homepage, StringComparison.OrdinalIgnoreCase)));

            Assert.True(urlMatches,
                $"Ferramenta '{id}' ({manifest}) não possui URL correspondente ({sourceUrl}) em AboutDialog.Components.");
        }
    }

    [Fact]
    public void EveryNonTestCentralPackageIsListedInAboutDialogComponents()
    {
        string propsPath = Path.Combine(RepoRoot, "Directory.Packages.props");
        string block = ReadComponentsBlock();

        var doc = XDocument.Load(propsPath);
        string[] packages = doc.Descendants("PackageVersion")
            .Select(element => element.Attribute("Include")?.Value)
            .Where(include => !string.IsNullOrWhiteSpace(include))
            .Select(include => include!)
            .Where(include => !TestOnlyPackages.Contains(include))
            .ToArray();

        Assert.NotEmpty(packages);

        foreach (string package in packages)
        {
            Assert.Contains(package, block, StringComparison.Ordinal);
        }
    }

    [GeneratedRegex("""\(\s*"([^"]*)"\s*,\s*"([^"]*)"\s*,\s*"([^"]*)"\s*\)""")]
    private static partial Regex TupleEntryRegex();
}
