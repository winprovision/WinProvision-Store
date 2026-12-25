using WinProvision.Cli.Output;
using Xunit;

namespace WinProvision.Cli.Tests;

public sealed class TerminalOutputTests
{
    [Fact]
    public void InteractiveTerminalWithVtAndUnicodeEnablesEverything()
    {
        var caps = TerminalCapabilities.From(
            stdoutRedirected: false,
            stderrRedirected: false,
            noColor: null,
            vtEnabledOut: true,
            vtEnabledErr: true,
            unicode: true,
            width: 120);

        Assert.True(caps.Stdout.Interactive);
        Assert.True(caps.Stdout.Color);
        Assert.True(caps.Stdout.Unicode);
        Assert.Equal(120, caps.Stdout.Width);
        Assert.True(caps.Stderr.Interactive);
        Assert.True(caps.Stderr.Color);
        Assert.True(caps.Stderr.Unicode);
        Assert.True(caps.CanAnimate);
        Assert.Equal("✓", caps.Stdout.Symbols.Success);
        Assert.Equal("█", caps.Stdout.Symbols.BarFilled);
    }

    [Fact]
    public void RedirectedStreamsAreDetectedSeparately()
    {
        var stdoutOnly = TerminalCapabilities.From(
            stdoutRedirected: true,
            stderrRedirected: false,
            noColor: null,
            vtEnabledOut: true,
            vtEnabledErr: true,
            unicode: true,
            width: 100);

        Assert.False(stdoutOnly.Stdout.Interactive);
        Assert.False(stdoutOnly.Stdout.Color);
        Assert.False(stdoutOnly.Stdout.Unicode);
        Assert.True(stdoutOnly.Stderr.Interactive);
        Assert.True(stdoutOnly.Stderr.Color);
        Assert.True(stdoutOnly.CanAnimate);

        var stderrOnly = TerminalCapabilities.From(
            stdoutRedirected: false,
            stderrRedirected: true,
            noColor: null,
            vtEnabledOut: true,
            vtEnabledErr: true,
            unicode: true,
            width: 100);

        Assert.True(stderrOnly.Stdout.Interactive);
        Assert.True(stderrOnly.Stdout.Color);
        Assert.False(stderrOnly.Stderr.Interactive);
        Assert.False(stderrOnly.Stderr.Color);
        Assert.False(stderrOnly.CanAnimate);
    }

    [Theory]
    [InlineData("1")]
    [InlineData("true")]
    [InlineData("anything")]
    public void NoColorDisablesColorOnBothStreams(string value)
    {
        var caps = TerminalCapabilities.From(
            stdoutRedirected: false,
            stderrRedirected: false,
            noColor: value,
            vtEnabledOut: true,
            vtEnabledErr: true,
            unicode: true,
            width: 80);

        Assert.False(caps.Stdout.Color);
        Assert.False(caps.Stderr.Color);
        Assert.True(caps.CanAnimate);
        Assert.True(caps.Stdout.Unicode);
    }

    [Fact]
    public void EmptyNoColorDoesNotDisableColor()
    {
        var caps = TerminalCapabilities.From(
            stdoutRedirected: false,
            stderrRedirected: false,
            noColor: string.Empty,
            vtEnabledOut: true,
            vtEnabledErr: true,
            unicode: true,
            width: 80);

        Assert.True(caps.Stdout.Color);
        Assert.True(caps.Stderr.Color);
    }

    [Fact]
    public void VtFailureFallsBackToPlainText()
    {
        var caps = TerminalCapabilities.From(
            stdoutRedirected: false,
            stderrRedirected: false,
            noColor: null,
            vtEnabledOut: false,
            vtEnabledErr: false,
            unicode: true,
            width: 80);

        Assert.False(caps.Stdout.Color);
        Assert.False(caps.Stderr.Color);
        Assert.True(caps.Stdout.Interactive);
    }

    [Fact]
    public void WithoutUnicodeUsesAsciiSymbols()
    {
        var caps = TerminalCapabilities.From(
            stdoutRedirected: false,
            stderrRedirected: false,
            noColor: null,
            vtEnabledOut: true,
            vtEnabledErr: true,
            unicode: false,
            width: 80);

        Assert.Equal("OK", caps.Stdout.Symbols.Success);
        Assert.Equal("X", caps.Stdout.Symbols.Failure);
        Assert.Equal("#", caps.Stdout.Symbols.BarFilled);
        Assert.Equal("-", caps.Stdout.Symbols.BarEmpty);
        Assert.Equal("->", caps.Stdout.Symbols.Arrow);
    }

    [Fact]
    public void WriterEmitsPlainTextWithoutAnsiWhenPlain()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var writer = new CliWriter(stdout, stderr, TerminalCapabilities.Plain);

        writer.Title("Atualizando 2 pacotes");
        writer.Success("7zip.7zip");
        writer.FailedItem("Git.Git");
        writer.Summary("1 atualizado.");
        writer.Warning("atenção");
        writer.Error("falhou.");
        writer.ErrorDetail("Motivo", "sem rede.");

        var outText = stdout.ToString().ReplaceLineEndings("\n");
        var errText = stderr.ToString().ReplaceLineEndings("\n");

        Assert.DoesNotContain("\x1b[", outText);
        Assert.DoesNotContain("\x1b[", errText);
        Assert.Equal("Atualizando 2 pacotes\n  OK 7zip.7zip\n  X Git.Git\n1 atualizado.\n", outText);
        Assert.Equal("Aviso: atenção\nErro: falhou.\n  Motivo: sem rede.\n", errText);
    }

    [Fact]
    public void WriterEmitsAnsiAndUnicodeWhenSupported()
    {
        var caps = TerminalCapabilities.From(
            stdoutRedirected: false,
            stderrRedirected: false,
            noColor: null,
            vtEnabledOut: true,
            vtEnabledErr: true,
            unicode: true,
            width: 80);
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var writer = new CliWriter(stdout, stderr, caps);

        writer.Title("Título");
        writer.Success("Git.Git");
        writer.Warning("aviso");
        writer.Error("erro");

        Assert.Contains("\x1b[1mTítulo\x1b[0m", stdout.ToString());
        Assert.Contains("\x1b[32m✓\x1b[0m Git.Git", stdout.ToString());
        Assert.Contains("\x1b[33mAviso: aviso\x1b[0m", stderr.ToString());
        Assert.Contains("\x1b[31mErro: erro\x1b[0m", stderr.ToString());
    }
}
