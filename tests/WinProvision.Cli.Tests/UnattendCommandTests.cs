using System.Text.Json;
using WinProvision.Cli.Output;
using WinProvision.Cli.Parsing;
using WinProvision.Cli.Runtime;
using WinProvision.Core.Elevation;
using WinProvision.Core.Tools;
using WinProvision.Orchestration;
using Xunit;

namespace WinProvision.Cli.Tests;

/// <summary>BLOCO-257: <c>winprovision unattend presets|generate|validate</c>.</summary>
public sealed class UnattendCommandTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("unattend-cli-").FullName;

    public void Dispose() => Directory.Delete(folder, recursive: true);

    [Theory]
    [InlineData("unattend")]
    [InlineData("unattend remove")]
    [InlineData("unattend generate --out a.xml")]
    [InlineData("unattend generate --preset default")]
    [InlineData("unattend presets --preset default")]
    [InlineData("unattend generate --preset default --plan p.json --out a.xml")]
    [InlineData("unattend generate --edition pro --out a.xml")]
    [InlineData("unattend validate a.xml --bypass-win11")]
    [InlineData("unattend validate")]
    [InlineData("unattend validate a.xml b.xml")]
    [InlineData("unattend validate a.xml --out b.xml")]
    public void RejectsInvalidSyntax(string line) =>
        Assert.Throws<CliUsageException>(() => CliParser.Parse(line.Split(' ')));

    [Fact]
    public async Task ListsPresetsAsJson()
    {
        var (code, output) = await Run("unattend", "presets", "--json");

        Assert.Equal(ExitCodes.Success, code);
        using var json = JsonDocument.Parse(output);
        Assert.Equal(["default", "corporate", "vm"],
            json.RootElement.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString()));
    }

    [Theory]
    [InlineData("default", false, "autounattend.xml")]
    [InlineData("VM", true, "notautounattend.xml")]
    public async Task GeneratesIntoAFolderAndValidates(string preset, bool notAuto, string name)
    {
        string[] extra = notAuto ? ["--not-autounattend"] : [];
        var (code, _) = await Run(["unattend", "generate", "--preset", preset, "--out", folder, .. extra]);

        Assert.Equal(ExitCodes.Success, code);
        var (valid, output) = await Run("unattend", "validate", Path.Combine(folder, name), "--json");
        Assert.Equal(ExitCodes.Success, valid);
        Assert.Contains("\"failures\":[]", output.Replace(" ", "").ReplaceLineEndings(""));
    }

    [Fact]
    public async Task ExportsAnEditablePlanThatGeneratesAndIsNeverOverwritten()
    {
        var plan = Path.Combine(folder, "plano.json");
        var (code, _) = await Run("unattend", "plan", "--preset", "default", "--bypass-win11", "--out", plan);

        Assert.Equal(ExitCodes.Success, code);
        var json = File.ReadAllText(plan);
        Assert.Contains("\"BypassWindows11Requirements\": true", json, StringComparison.Ordinal);

        var (generated, _) = await Run("unattend", "generate", "--plan", plan, "--out", folder);
        Assert.Equal(ExitCodes.Success, generated);

        var (again, _) = await Run("unattend", "plan", "--preset", "vm", "--out", plan);
        Assert.Equal(ExitCodes.Usage, again);
        Assert.Equal(json, File.ReadAllText(plan));
    }

    [Fact]
    public async Task GeneratesFromPlanWithOverrides()
    {
        var plan = Path.Combine(folder, "plan.json");
        await File.WriteAllTextAsync(plan, """{ "General": { "ComputerName": "DO-PLANO" } }""");
        var first = Path.Combine(folder, "first.xml");
        Assert.Equal(ExitCodes.Success, (await Run("unattend", "generate", "--plan", plan, "--out", first)).Code);
        Assert.Contains("<ComputerName>DO-PLANO</ComputerName>", await File.ReadAllTextAsync(first));

        var second = Path.Combine(folder, "second.xml");
        Assert.Equal(ExitCodes.Success, (await Run("unattend", "generate", "--plan", plan, "--out", second,
            "--computer-name", "NOVO-PC", "--edition", "HOME", "--language", "en-US", "--bypass-win11")).Code);
        var xml = await File.ReadAllTextAsync(second);
        Assert.Contains("<ComputerName>NOVO-PC</ComputerName>", xml);
        Assert.Contains("<UILanguage>en-US</UILanguage>", xml);
        Assert.Contains("BypassStorageCheck", xml);
    }

    [Theory]
    [InlineData("generate", "out.xml")]
    [InlineData("plan", "out.json")]
    public async Task WarnsAboutChoicesThatLeftTheProduct(string action, string target)
    {
        var plan = Path.Combine(folder, "old.json");
        await File.WriteAllTextAsync(plan, """
            { "Appearance": { "Theme": "Dark" }, "System": { "Tweaks": [ "x" ], "NumLock": "Default" },
              "AppsAndScripts": { "RemovedApps": [ "y" ], "AppLockerPolicyXml": "<AppLockerPolicy/>", "ExtraComponents": [] } }
            """);

        var (code, output) = await Run("unattend", action, "--plan", plan, "--out", Path.Combine(folder, target), "--json");

        Assert.Equal(ExitCodes.Success, code);
        Assert.Contains("plan.removed", output, StringComparison.Ordinal);
        Assert.Contains("Appearance, System.Tweaks, AppsAndScripts.RemovedApps, AppsAndScripts.AppLockerPolicyXml.", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DoesNotWarnAboutACurrentPlan()
    {
        var plan = Path.Combine(folder, "plano.json");
        await Run("unattend", "plan", "--preset", "default", "--out", plan);

        var (_, output) = await Run("unattend", "generate", "--plan", plan, "--out", folder, "--json");

        Assert.DoesNotContain("plan.removed", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("unattend generate --from-xml a.xml --out b.xml")]
    [InlineData("unattend plan --preset default --from-xml=a.xml --out b.json")]
    public void RefusesTheRemovedXmlImport(string line)
    {
        var error = Assert.Throws<CliUsageException>(() => CliParser.Parse(line.Split(' ')));

        Assert.Contains("--from-xml foi removida", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ "general": {} }""")]
    [InlineData("[]")]
    [InlineData("{ quebrado")]
    public async Task RejectsAnInvalidPlanFile(string json)
    {
        var plan = Path.Combine(folder, "bad.json");
        await File.WriteAllTextAsync(plan, json);

        Assert.Equal(ExitCodes.Usage, (await Run("unattend", "generate", "--plan", plan, "--out", folder)).Code);
        Assert.False(File.Exists(Path.Combine(folder, "autounattend.xml")));
    }

    [Fact]
    public async Task RefusesTheRemovedCleanPreset()
    {
        var (code, output) = await Run("unattend", "generate", "--preset", "clean", "--out", folder, "--json");

        Assert.Equal(ExitCodes.Usage, code);
        using var json = JsonDocument.Parse(output);
        Assert.Contains("'clean'. Use: default, corporate, vm.", json.RootElement.ToString().Replace("\\u0027", "'"), StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(folder, "autounattend.xml")));
    }

    [Fact]
    public async Task ReportsUsageErrors()
    {
        Assert.Equal(ExitCodes.Usage, (await Run("unattend", "generate", "--preset", "nada", "--out", folder)).Code);
        Assert.Equal(ExitCodes.Usage, (await Run("unattend", "generate", "--preset", "default", "--not-autounattend",
            "--out", Path.Combine(folder, "autounattend.xml"))).Code);
        Assert.Equal(ExitCodes.Usage, (await Run("unattend", "validate", Path.Combine(folder, "nao-existe.xml"))).Code);

        var broken = Path.Combine(folder, "broken.xml");
        await File.WriteAllTextAsync(broken, "<unattend");
        Assert.Equal(ExitCodes.Usage, (await Run("unattend", "validate", broken)).Code);
    }

    private static async Task<(int Code, string Output)> Run(params string[] args)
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
        var output = new StringWriter();
        var code = await new CliRunner(services, output, new StringWriter()).RunAsync(args);
        return (code, output.ToString());
    }
}
