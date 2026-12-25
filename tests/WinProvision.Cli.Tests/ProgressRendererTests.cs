using WinProvision.Cli.Output;
using WinProvision.Contracts.Operations;
using Xunit;

namespace WinProvision.Cli.Tests;

public sealed class ProgressRendererTests
{
    private static TerminalCapabilities InteractiveCaps(bool color = true, bool unicode = true, int width = 80) =>
        TerminalCapabilities.From(
            stdoutRedirected: false,
            stderrRedirected: false,
            noColor: color ? null : "1",
            vtEnabledOut: color,
            vtEnabledErr: color,
            unicode: unicode,
            width: width);

    [Fact]
    public void RendersBarPercentageAndBytesWhenInteractive()
    {
        var stderr = new StringWriter();
        var writer = new CliWriter(new StringWriter(), stderr, InteractiveCaps(width: 100));
        using (var progress = new CliProgressRenderer(writer, "Git.Git", enableSpinnerTimer: false))
        {
            progress.Report(new OperationProgress("download", 42, "baixando", (long)(25.1 * 1024 * 1024), (long)(59.8 * 1024 * 1024)));
        }

        var text = stderr.ToString();
        Assert.Contains("Git.Git", text);
        Assert.Contains("Baixando", text);
        Assert.Contains("42%", text);
        Assert.Contains("25,1 de 59,8 MB", text);
        Assert.Contains("█", text);
        Assert.Contains("░", text);
        Assert.Contains("\x1b[?25l", text);
        Assert.Contains("\x1b[?25h", text);
    }

    [Fact]
    public void ClampsPercentageBetweenZeroAndHundred()
    {
        var stderr = new StringWriter();
        var writer = new CliWriter(new StringWriter(), stderr, InteractiveCaps(color: false, unicode: false, width: 100));
        using (var progress = new CliProgressRenderer(writer, "App", enableSpinnerTimer: false, clock: () => DateTimeOffset.UtcNow.AddSeconds(10)))
        {
            progress.Report(new OperationProgress("download", -20));
            progress.Report(new OperationProgress("download", 180));
        }

        var text = stderr.ToString();
        Assert.Contains("0%", text);
        Assert.Contains("100%", text);
        Assert.Contains("#", text);
        Assert.Contains("-", text);
    }

    [Fact]
    public void RendersSpinnerWithoutPercentage()
    {
        var stderr = new StringWriter();
        var writer = new CliWriter(new StringWriter(), stderr, InteractiveCaps(color: true, unicode: true, width: 80));
        using (var progress = new CliProgressRenderer(writer, "Git.Git", enableSpinnerTimer: false))
        {
            progress.Report(new OperationProgress("winget.installer", Message: "Instalando Git.Git..."));
        }

        var text = stderr.ToString();
        Assert.Contains("Instalando", text);
        Assert.Contains("⠋", text);
        Assert.Contains("\x1b[?25h", text);
    }

    [Fact]
    public void RedirectedModeEmitsOnePlainLinePerStageWithoutCarriageReturnOrAnsi()
    {
        var stderr = new StringWriter();
        var writer = new CliWriter(new StringWriter(), stderr, TerminalCapabilities.Plain);
        using (var progress = new CliProgressRenderer(writer, "Git.Git", enableSpinnerTimer: false))
        {
            progress.Report(new OperationProgress("download", 10, "raw line 1"));
            progress.Report(new OperationProgress("download", 50, "raw line 2"));
            progress.Report(new OperationProgress("winget.installer", Message: "raw installer stdout"));
        }

        var text = stderr.ToString().ReplaceLineEndings("\n");
        Assert.DoesNotContain("\r", text);
        Assert.DoesNotContain("\x1b[", text);
        Assert.DoesNotContain("raw line", text);
        Assert.DoesNotContain("raw installer stdout", text);
        Assert.Equal("  Git.Git  Baixando\n  Git.Git  Instalando\n", text);
    }

    [Fact]
    public void TruncatesLinesToSmallTerminalWidth()
    {
        var stderr = new StringWriter();
        var writer = new CliWriter(new StringWriter(), stderr, InteractiveCaps(color: false, unicode: false, width: 24));
        using (var progress = new CliProgressRenderer(writer, "VeryLongPackageIdentifier.Name", enableSpinnerTimer: false))
        {
            progress.Report(new OperationProgress("download", 50, BytesProcessed: 500, TotalBytes: 1000));
        }

        var segments = stderr.ToString().Split('\r', StringSplitOptions.RemoveEmptyEntries);
        Assert.All(segments, segment => Assert.True(segment.Length <= 23, $"Segment too wide: '{segment}' ({segment.Length})"));
    }

    [Fact]
    public void ShowsUsefulNoticesAndDiscardsRawLines()
    {
        Assert.NotNull(CliProgressRenderer.UsefulNotice("Windows Installer ocupado; aguardando para tentar novamente..."));
        Assert.NotNull(CliProgressRenderer.UsefulNotice("Permissão insuficiente; repetindo como administrador..."));
        Assert.Null(CliProgressRenderer.UsefulNotice("Downloading https://example.com/file.exe"));
        Assert.Null(CliProgressRenderer.UsefulNotice("  32.4 MB / 60.0 MB"));
    }

    [Theory]
    [InlineData("download", "Baixando")]
    [InlineData("winget.download", "Baixando")]
    [InlineData("winget.installer", "Instalando")]
    [InlineData("chocolatey.installer", "Instalando")]
    [InlineData("local.uninstaller", "Removendo")]
    [InlineData("network.check", "Verificando")]
    [InlineData("winget.bootstrap", "Preparando")]
    [InlineData("unknown.stage", "Processando")]
    public void TranslatesRealStagesToShortVerbs(string stage, string expected) =>
        Assert.Equal(expected, CliProgressRenderer.TranslateStage(stage));

    [Fact]
    public void ThrottlesUpdatesToMinInterval()
    {
        var now = DateTimeOffset.UtcNow;
        var stderr = new StringWriter();
        var writer = new CliWriter(new StringWriter(), stderr, InteractiveCaps(color: false, unicode: false, width: 80));
        using (var progress = new CliProgressRenderer(writer, "Git.Git", TimeSpan.FromMilliseconds(100), enableSpinnerTimer: false, clock: () => now))
        {
            progress.Report(new OperationProgress("download", 10));
            now = now.AddMilliseconds(20);
            progress.Report(new OperationProgress("download", 20));
            now = now.AddMilliseconds(100);
            progress.Report(new OperationProgress("download", 30));
        }

        var text = stderr.ToString();
        Assert.Contains("10%", text);
        Assert.DoesNotContain("20%", text);
        Assert.Contains("30%", text);
    }

    [Fact]
    public async Task ConcurrentReportsAreThreadSafeAndDisposeRestoresCursor()
    {
        var stderr = new StringWriter();
        var writer = new CliWriter(new StringWriter(), stderr, InteractiveCaps(color: true, unicode: true, width: 80));
        var progress = new CliProgressRenderer(writer, "Git.Git", TimeSpan.Zero, enableSpinnerTimer: true);

        var tasks = Enumerable.Range(0, 8)
            .Select(worker => Task.Run(() =>
            {
                for (var i = 0; i <= 20; i++)
                    progress.Report(new OperationProgress("download", i * 5));
            }))
            .ToArray();

        await Task.WhenAll(tasks);
        progress.Dispose();
        progress.Dispose(); // Idempotente.

        Assert.EndsWith("\x1b[?25h", stderr.ToString());
    }
}
