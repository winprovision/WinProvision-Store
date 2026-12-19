using System.Xml.Linq;
using WinProvision.Cli.Output;
using WinProvision.Cli.Parsing;
using WinProvision.Cli.Runtime;
using WinProvision.Core.Elevation;
using WinProvision.Core.Tools;
using WinProvision.Orchestration;
using Xunit;

namespace WinProvision.Cli.Tests;

/// <summary>BLOCO-85: sintaxe e comportamento de <c>winprovision office</c> sem motor real.</summary>
public sealed class OfficeCommandTests
{
    [Fact]
    public void ParsesInstallWithLists()
    {
        var cli = CliParser.Parse(["office", "install", "--product", "O365ProPlusRetail", "--arch", "32",
            "--lang", "pt-br,en-us", "--exclude=teams,OneDrive", "--remove-msi"]);

        Assert.Equal("office", cli.Verb);
        Assert.Equal("install", cli.Subcommand);
        Assert.Equal("teams,OneDrive", cli.Value("exclude"));
        Assert.True(cli.Has("remove-msi"));
    }

    [Theory]
    [InlineData("office odt status --json", "odt status")]
    [InlineData("office odt install", "odt install")]
    [InlineData("office uninstall --aggressive --json", "uninstall")]
    [InlineData("office install --config a.xml", "install")]
    [InlineData("office download --config a.xml", "download")]
    [InlineData("office install --product X --version 16.0.1.2 --migrate-arch --display full --force-shutdown --pin-taskbar --logging standard", "install")]
    public void ParsesNewForms(string line, string subcommand)
    {
        Assert.Equal(subcommand, CliParser.Parse(line.Split(' ')).Subcommand);
    }

    [Fact]
    public async Task ExportXmlCarriesTheNewOptions()
    {
        var path = Path.Combine(Path.GetTempPath(), $"office-{Guid.NewGuid():N}.xml");
        try
        {
            var code = await Run(["office", "export-xml", "--product", "O365ProPlusRetail", "--add-product", "VisioPro2024Volume",
                "--shared-licensing", "--pin-taskbar", "--target-version", "16.0.1.2", "--out", path], new StringWriter());

            Assert.Equal(ExitCodes.Success, code);
            var root = XDocument.Load(path).Root!;
            Assert.Equal(2, root.Descendants("Product").Count());
            Assert.Equal("SharedComputerLicensing", root.Element("Property")!.Attribute("Name")!.Value);
            Assert.Equal("TRUE", root.Elements("Property")
                .Single(p => p.Attribute("Name")!.Value == "PinIconsToTaskbar").Attribute("Value")!.Value);
            Assert.Equal("16.0.1.2", root.Element("Updates")!.Attribute("TargetVersion")!.Value);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task MissingConfigFileIsAUsageError()
    {
        var code = await Run(["office", "install", "--config", "nao-existe.xml"], new StringWriter());

        Assert.Equal(ExitCodes.Usage, code);
    }

    [Theory]
    [InlineData("office odt")]
    [InlineData("office odt remove")]
    [InlineData("office uninstall --product X")]
    [InlineData("office install --product X --aggressive")]
    [InlineData("office odt status --product X")]
    [InlineData("office install --config a.xml --product X")]
    [InlineData("office export-xml --config a.xml --out b.xml")]
    [InlineData("office install --product X --display basic")]
    [InlineData("office install --product X --log-path c:\\logs")]
    [InlineData("office")]
    [InlineData("office repair --product X")]
    [InlineData("office install")]
    [InlineData("office install --product X --out c:\\a")]
    [InlineData("office download --product X")]
    [InlineData("office export-xml --product X")]
    [InlineData("office install --product X --arch 86")]
    [InlineData("office install --product X --exclude Paint")]
    [InlineData("office export-xml --product X --out a.xml --odt-url https://x")]
    public void RejectsInvalidSyntax(string line)
    {
        Assert.Throws<CliUsageException>(() => CliParser.Parse(line.Split(' ')));
    }

    [Fact]
    public async Task ExportXmlWritesTheFileWithThePresetChannel()
    {
        var folder = Path.Combine(Path.GetTempPath(), "wp-office-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = Path.Combine(folder, "configuration.xml");

            var code = await Run(["office", "export-xml", "--product", "ProPlus2024Volume", "--out", path], new StringWriter());

            Assert.Equal(ExitCodes.Success, code);
            var add = XDocument.Load(path).Descendants("Add").Single();
            Assert.Equal("PerpetualVL2024", add.Attribute("Channel")!.Value);
            Assert.Equal("64", add.Attribute("OfficeClientEdition")!.Value);
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task InvalidProductIsAUsageError()
    {
        var code = await Run(["office", "export-xml", "--product", "a b", "--out", "x.xml"], new StringWriter());

        Assert.Equal(ExitCodes.Usage, code);
    }

    [Fact]
    public async Task InstallWithoutOdtSourceIsAUsageError()
    {
        var errors = new StringWriter();

        var code = await Run(["office", "install", "--product", "O365ProPlusRetail", "--odt-url", "https://example.invalid/odt.exe"], errors);

        Assert.Equal(ExitCodes.Usage, code);
        Assert.Contains("--odt-sha256", errors.ToString());
    }

    private static Task<int> Run(string[] args, StringWriter errors)
    {
        var toolsRoot = Path.GetTempPath();
        var registry = new ProviderRegistry();
        var services = new CliServices(
            registry,
            new MultiProviderOrchestrator(registry),
            Engines: null!,
            Provisioning: null,
            Environment: new ExecutionEnvironment(),
            ToolsRoot: toolsRoot,
            Tools: new ToolRegistry(toolsRoot, "win-x64"),
            LogDirectory: null,
            ExecutablePath: "winprovision.exe");

        return new CliRunner(services, new StringWriter(), errors).RunAsync(args);
    }
}
