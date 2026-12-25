using WinProvision.Cli.Output;
using WinProvision.Cli.Runtime;
using Xunit;

namespace WinProvision.Cli.Tests;

public sealed class CliErrorMessageTests
{
    [Theory]
    [InlineData("app", "disabled", "A consulta ao aplicativo falhou.", "Ligue a API")]
    [InlineData("app", "NotRunning", "A consulta ao aplicativo falhou.", "Abra o WinProvision Store")]
    [InlineData("unattend", "io", "O arquivo de resposta falhou.", "Corrija o problema")]
    [InlineData("profile", "InvalidArgument", "O perfil falhou.", "Confira o caminho")]
    [InlineData("nao.existe", "InvalidArgument", "Valor inválido: nao.existe.", "Confira a sintaxe")]
    [InlineData("winget", "InvalidArgument", "WinGet falhou.", "Confira a sintaxe")]
    [InlineData("winget/Git.Git", "Unknown", "Git.Git (WinGet) falhou.", "Tente novamente")]
    public void HeadlineAndAdviceMatchTheProblem(string provider, string code, string headline, string action)
    {
        var error = new StringWriter();
        var writer = new CliWriter(new StringWriter(), error, TerminalCapabilities.Plain);

        CliMessages.WriteFailure(writer, new CliFailure(provider, code, "motivo"), isWarning: false);

        Assert.Contains(headline, error.ToString());
        Assert.Contains(action, error.ToString());
    }

    [Theory]
    [InlineData("-2147024891", 0x80070005u)]
    [InlineData("0x80070005", 0x80070005u)]
    [InlineData("3010", 3010u)]
    public void ErrorCodesAcceptSignedDecimalAndHex(string raw, uint expected)
    {
        Assert.True(ErrorCodeCatalog.TryParse(raw, out var code));
        Assert.Equal(expected, code);
    }
}
