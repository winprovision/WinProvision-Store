using System.Text;
using WinProvision.Gui.Shell;
using Xunit;

namespace WinProvision.Gui.Tests;

public sealed class CrashReportWriterTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "WinProvision-CrashTests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Melhor esforço na limpeza do diretório temporário de teste.
        }
    }

    [Fact]
    public void FormatReport_IncludesMetadataInnerExceptionsUpToDepth3AndSanitizes()
    {
        var fakeToken = "ghp_" + "abcdefghijklmnopqrstuvwxyz0123";
        var level4 = new InvalidOperationException("level-4-should-not-appear");
        var level3 = new InvalidOperationException("level-3-message", level4);
        var level2 = new InvalidOperationException("level-2-message", level3);
        var level1 = new InvalidOperationException("level-1-message", level2);
        var root = new InvalidOperationException(
            $"Boom at C:\\Users\\Gabriel\\secret\\app.log with {fakeToken}",
            level1);

        var fixedTime = new DateTimeOffset(2026, 12, 23, 12, 34, 56, TimeSpan.Zero);
        var report = CrashReportWriter.FormatReport(root, "Dispatcher.UIThread", "2.0.0", fixedTime);

        Assert.Contains("App version: 2.0.0", report, StringComparison.Ordinal);
        Assert.Contains("Source: Dispatcher.UIThread", report, StringComparison.Ordinal);
        Assert.Contains("2026-12-23T12:34:56.0000000+00:00", report, StringComparison.Ordinal);
        Assert.Contains("level-1-message", report, StringComparison.Ordinal);
        Assert.Contains("level-2-message", report, StringComparison.Ordinal);
        Assert.Contains("level-3-message", report, StringComparison.Ordinal);
        Assert.DoesNotContain("level-4-should-not-appear", report, StringComparison.Ordinal);
        Assert.DoesNotContain(@"C:\Users\Gabriel", report, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(fakeToken, report, StringComparison.Ordinal);
        Assert.Contains("%USERPROFILE%", report, StringComparison.Ordinal);
        Assert.Contains("***", report, StringComparison.Ordinal);
    }

    [Fact]
    public void TryWrite_WritesUtf8WithoutBomAndSanitizesContent()
    {
        var fakeToken = "ghp_" + "abcdefghijklmnopqrstuvwxyz0123";
        var ex = new InvalidOperationException($"Failure in C:\\Users\\Gabriel\\file.txt token={fakeToken}");

        var path = CrashReportWriter.TryWrite(_tempDir, ex, "AppDomain", "2.0.0");

        Assert.NotNull(path);
        Assert.True(File.Exists(path));

        var bytes = File.ReadAllBytes(path);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);

        var content = Encoding.UTF8.GetString(bytes);
        Assert.DoesNotContain(@"C:\Users\Gabriel", content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(fakeToken, content, StringComparison.Ordinal);
        Assert.Contains("%USERPROFILE%", content, StringComparison.Ordinal);
        Assert.Contains("***", content, StringComparison.Ordinal);
    }

    [Fact]
    public void TryWrite_RotatesKeepingAtMostMaxCrashFiles()
    {
        var baseTime = new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);

        for (var i = 0; i < CrashReportWriter.MaxCrashFiles + 4; i++)
        {
            var path = CrashReportWriter.TryWrite(
                _tempDir,
                new InvalidOperationException($"Crash #{i}"),
                "TaskScheduler",
                "2.0.0",
                baseTime.AddSeconds(i));
            Assert.NotNull(path);
            File.SetLastWriteTimeUtc(path!, baseTime.AddSeconds(i).UtcDateTime);
        }

        var files = Directory.GetFiles(_tempDir, "crash-*.log", SearchOption.TopDirectoryOnly);
        Assert.Equal(CrashReportWriter.MaxCrashFiles, files.Length);

        var oldestContent = files
            .Select(File.ReadAllText)
            .ToArray();
        Assert.DoesNotContain(oldestContent, text => text.Contains("Crash #0", StringComparison.Ordinal));
        Assert.Contains(oldestContent, text => text.Contains($"Crash #{CrashReportWriter.MaxCrashFiles + 3}", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("bad\0path")]
    public void TryWrite_ReturnsNullOnInvalidDirectoryWithoutThrowing(string invalidPath)
    {
        var result = CrashReportWriter.TryWrite(invalidPath, new InvalidOperationException("err"), "test");
        Assert.Null(result);
    }

    [Fact]
    public void TryWrite_ReturnsNullWhenDirectoryIsNull()
    {
        var result = CrashReportWriter.TryWrite(null!, new InvalidOperationException("err"), "test");
        Assert.Null(result);
    }
}
