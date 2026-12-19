using WinProvision.Cli.Output;
using WinProvision.Cli.Parsing;
using WinProvision.Cli.Runtime;
using Xunit;

namespace WinProvision.Cli.Tests;

/// <summary>BLOCO-241: <c>completion powershell</c> e o Ctrl+C duplo.</summary>
public sealed class CompletionAndCancelTests
{
    [Fact]
    public void ParserAcceptsCompletionPowerShell()
    {
        var cli = CliParser.Parse(["completion", "powershell"]);

        Assert.Equal("completion", cli.Verb);
        Assert.Equal("powershell", cli.Subcommand);
    }

    [Theory]
    [InlineData("completion")]
    [InlineData("completion", "bash")]
    [InlineData("completion", "powershell", "extra")]
    [InlineData("completion", "powershell", "--json")]
    public void ParserRejectsOtherForms(params string[] args) =>
        Assert.Throws<CliUsageException>(() => CliParser.Parse(args));

    [Fact]
    public async Task CompletionWritesTheScriptToStdout()
    {
        var output = new StringWriter();
        var error = new StringWriter();

        var code = await new CliRunner(null!, output, error).RunAsync(["completion", "powershell"]);

        Assert.Equal(ExitCodes.Success, code);
        Assert.Empty(error.ToString());
        var script = output.ToString();
        Assert.StartsWith("Register-ArgumentCompleter -Native -CommandName winprovision", script);
        Assert.Contains("'backup gist' = @('login'", script);
        Assert.Contains("'--scope' = @('user', 'machine')", script);
        foreach (var verb in new[] { "search", "install", "lan", "office", "self-update", "completion" })
            Assert.Contains($"'{verb}' = @(", script);
    }

    [Fact]
    public void FirstCtrlCCancelsAndTheSecondForcesExit()
    {
        using var cancellation = new CancellationTokenSource();
        var error = new StringWriter();
        var exits = new List<int>();
        var handler = new CancelKeyHandler(cancellation, error, exits.Add);

        handler.Press();

        Assert.True(cancellation.IsCancellationRequested);
        Assert.Empty(exits);
        Assert.Contains("Ctrl+C", error.ToString());

        handler.Press();

        Assert.Equal([ExitCodes.Cancelled], exits);
    }
}
