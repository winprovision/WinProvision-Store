using System.Text.Json;
using WinProvision.Cli.Commands;
using WinProvision.Cli.Output;
using WinProvision.Cli.Parsing;
using WinProvision.Contracts.Operations;
using Xunit;

namespace WinProvision.Cli.Tests;

public sealed class CliMessagesTests
{
    [Fact]
    public void EveryOperationErrorCodeHasHumanAdviceWithoutInternalName()
    {
        foreach (var code in Enum.GetValues<OperationErrorCode>())
        {
            var advice = CliMessages.AdviceFor(code);
            Assert.False(string.IsNullOrWhiteSpace(advice.Reason), $"Missing reason for {code}");
            Assert.False(string.IsNullOrWhiteSpace(advice.Action), $"Missing action for {code}");
            Assert.DoesNotContain(code.ToString(), advice.Reason);
            Assert.DoesNotContain(code.ToString(), advice.Action);
            Assert.Equal(code, CliMessages.ParseErrorCode(code.ToString()));
        }
    }

    [Fact]
    public void ProviderDisplayNamesAreFriendly()
    {
        Assert.Equal("WinGet", CliMessages.ProviderDisplayName("winget"));
        Assert.Equal("Microsoft Store", CliMessages.ProviderDisplayName("msstore"));
        Assert.Equal("Chocolatey", CliMessages.ProviderDisplayName("choco"));
        Assert.Equal("Chocolatey", CliMessages.ProviderDisplayName("chocolatey"));
        Assert.Equal("Windows PowerShell", CliMessages.ProviderDisplayName("winps"));
        Assert.Equal("PowerShell 7", CliMessages.ProviderDisplayName("pwsh"));
        Assert.Equal("Installer Packages", CliMessages.ProviderDisplayName("installer"));
    }

    [Fact]
    public void FailureOutputUsesPlainReasonAndActionWithoutErrorCode()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var writer = new CliWriter(stdout, stderr, TerminalCapabilities.Plain);

        CliMessages.WriteFailure(writer,
            new CliFailure("winget/Git.Git", nameof(OperationErrorCode.NetworkUnavailable), "Falha na operação."),
            isWarning: false);

        var err = stderr.ToString().ReplaceLineEndings("\n");
        Assert.Contains("Erro: Git.Git (WinGet) falhou.", err);
        Assert.Contains("Motivo: Sem conexão com a internet.", err);
        Assert.Contains("O que fazer:", err);
        Assert.Contains("Detalhes: winprovision logs tail --level error", err);
        Assert.DoesNotContain(nameof(OperationErrorCode.NetworkUnavailable), err);
    }

    [Fact]
    public void FailureOutputPreservesSpecificProviderMessage()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var writer = new CliWriter(stdout, stderr, TerminalCapabilities.Plain);

        CliMessages.WriteFailure(writer,
            new CliFailure("winget/Git.Git", nameof(OperationErrorCode.PackageNotFound), "Versão 9.9 não existe no catálogo"),
            isWarning: false);

        var err = stderr.ToString();
        Assert.Contains("Motivo: Versão 9.9 não existe no catálogo.", err);
        Assert.DoesNotContain(nameof(OperationErrorCode.PackageNotFound), err);
    }

    [Fact]
    public void EmitOperationKeepsJsonByteForByteCompatibleAndHumanNatural()
    {
        var jsonOut = new StringWriter();
        var jsonErr = new StringWriter();
        var jsonCtx = new CliContext(null!, jsonOut, jsonErr, TerminalCapabilities.Plain);
        var jsonCli = new CliArguments("install", null, [], new Dictionary<string, string?> { ["json"] = null });

        jsonCtx.EmitOperation(jsonCli, "install", "Git.Git (winget)", OperationResult.Ok());
        Assert.Equal(
            "{\"command\":\"install\",\"exitCode\":0,\"status\":\"success\",\"message\":\"install conclu\\u00EDdo: Git.Git (winget).\",\"items\":[],\"failures\":[]}\n",
            jsonOut.ToString().ReplaceLineEndings("\n"));
        Assert.Empty(jsonErr.ToString());

        var jsonFailOut = new StringWriter();
        var jsonFailCtx = new CliContext(null!, jsonFailOut, new StringWriter(), TerminalCapabilities.Plain);
        jsonFailCtx.EmitOperation(jsonCli, "install", "Git.Git (winget)",
            OperationResult.Fail(OperationErrorCode.NetworkUnavailable, "sem rede"));
        Assert.Equal(
            "{\"command\":\"install\",\"exitCode\":1,\"status\":\"failed\",\"items\":[],\"failures\":[{\"provider\":\"Git.Git (winget)\",\"errorCode\":\"NetworkUnavailable\",\"message\":\"sem rede\"}]}\n",
            jsonFailOut.ToString().ReplaceLineEndings("\n"));

        var humanOut = new StringWriter();
        var humanCtx = new CliContext(null!, humanOut, new StringWriter(), TerminalCapabilities.Plain);
        var humanCli = new CliArguments("install", null, [], new Dictionary<string, string?>());
        humanCtx.EmitOperation(humanCli, "install", "Git.Git (WinGet)", OperationResult.Ok());
        Assert.Equal("O Git.Git (WinGet) foi instalado.\n", humanOut.ToString().ReplaceLineEndings("\n"));
    }

    [Fact]
    public void OperationSummaryOmitsExitCodeAndZeroCounts()
    {
        Assert.Equal("2 atualizados.", CliMessages.OperationSummary(2, 0, "atualizado", "atualizados"));
        Assert.Equal("1 atualizado.", CliMessages.OperationSummary(1, 0, "atualizado", "atualizados"));
        Assert.Equal("1 falha.", CliMessages.OperationSummary(0, 1, "atualizado", "atualizados"));
        Assert.Equal("1 atualizado, 2 falhas.", CliMessages.OperationSummary(1, 2, "atualizado", "atualizados"));
    }
}
