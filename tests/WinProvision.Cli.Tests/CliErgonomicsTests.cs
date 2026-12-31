using System.Text.Json;
using WinProvision.Cli.Output;
using WinProvision.Cli.Parsing;
using WinProvision.Cli.Runtime;
using Xunit;

namespace WinProvision.Cli.Tests;

/// <summary>BLOCO-239: versão, ajuda por comando, mensagens do parser e erros de sintaxe em JSON.</summary>
public sealed class CliErgonomicsTests
{
    private static async Task<(int Code, string Output, string Error)> Run(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        // Ajuda, versão e erros de sintaxe são resolvidos antes de tocar em qualquer serviço.
        var code = await new CliRunner(null!, output, error).RunAsync(args);
        return (code, output.ToString(), error.ToString());
    }

    [Theory]
    [InlineData("--version")]
    [InlineData("-v")]
    public async Task VersionPrintsAssemblyVersion(string flag)
    {
        var (code, output, _) = await Run(flag);

        Assert.Equal(ExitCodes.Success, code);
        Assert.Matches(@"^winprovision \d+\.\d+\.\d+\r?\n$", output);
    }

    [Fact]
    public async Task VersionSupportsJson()
    {
        var (code, output, _) = await Run("--version", "--json");

        Assert.Equal(ExitCodes.Success, code);
        using var document = JsonDocument.Parse(output);
        Assert.Equal("version", document.RootElement.GetProperty("command").GetString());
    }

    [Fact]
    public void VersionOptionOfInstallStillTakesAValue()
    {
        var cli = CliParser.Parse(["install", "Git.Git", "--version", "2.45.0"]);

        Assert.False(cli.ShowVersion);
        Assert.Equal("2.45.0", cli.Value("version"));
    }

    [Theory]
    [InlineData("search", "winprovision search", "winprovision show")]
    [InlineData("installed", "winprovision list", "winprovision install <id>")]
    [InlineData("export", "winprovision export <caminho", "winprovision import")]
    [InlineData("lan", "winprovision lan pull", "winprovision office")]
    [InlineData("office", "Produtos:", "winprovision lan")]
    public async Task VerbHelpShowsOnlyThatVerb(string verb, string expected, string unexpected)
    {
        var (code, output, _) = await Run(verb, "--help");

        Assert.Equal(ExitCodes.Success, code);
        Assert.Contains(expected, output);
        Assert.DoesNotContain(unexpected, output);
    }

    [Fact]
    public async Task VerbHelpKeepsContinuationLines()
    {
        var (_, output, _) = await Run("install", "-h");

        Assert.Contains("--override <args>", output);
    }

    [Theory]
    [InlineData("search")]
    [InlineData("show")]
    [InlineData("list")]
    [InlineData("updates")]
    [InlineData("install")]
    [InlineData("upgrade")]
    [InlineData("uninstall")]
    [InlineData("source")]
    [InlineData("export")]
    [InlineData("import")]
    [InlineData("doctor")]
    [InlineData("bootstrap")]
    [InlineData("error")]
    [InlineData("apply")]
    [InlineData("config")]
    [InlineData("logs")]
    [InlineData("schedule")]
    [InlineData("self-update")]
    [InlineData("backup")]
    [InlineData("lan")]
    [InlineData("office")]
    [InlineData("profile")]
    public void EveryVerbHasItsOwnHelp(string verb) => Assert.NotEqual(CliHelp.Text, CliHelp.For(verb));

    [Fact]
    public void ApplyHelpExplainsNewUsers() =>
        Assert.Contains("--new-users aplica os ajustes de usuário", CliHelp.For("apply"), StringComparison.Ordinal);

    [Fact]
    public async Task HelpWithoutKnownVerbShowsEverything()
    {
        var (_, output, _) = await Run("--help");

        Assert.Equal(CliHelp.Text, output);
    }

    [Theory]
    [InlineData("bootstrap", "nada")]
    [InlineData("upgrade", "Git.Git", "--source", "all")]
    public void ParserMessagesListPowerShellSources(params string[] args)
    {
        var error = Assert.Throws<CliUsageException>(() => CliParser.Parse(args));

        Assert.Contains("winps", error.Message);
        Assert.Contains("pwsh", error.Message);
    }

    [Fact]
    public void RemovedPatFlagIsUnknown()
    {
        var error = Assert.Throws<CliUsageException>(() => CliParser.Parse(["backup", "gist", "login", "--pat"]));

        Assert.Contains("opção desconhecida: --pat", error.Message);
    }

    [Fact]
    public async Task UsageErrorWithJsonUsesTheEnvelope()
    {
        var (code, output, error) = await Run("search", "--json");

        Assert.Equal(ExitCodes.Usage, code);
        Assert.Empty(error);
        using var document = JsonDocument.Parse(output);
        Assert.Equal("search", document.RootElement.GetProperty("command").GetString());
        Assert.Equal(2, document.RootElement.GetProperty("exitCode").GetInt32());
        Assert.Equal("InvalidArgument", document.RootElement.GetProperty("failures")[0].GetProperty("errorCode").GetString());
    }
}
