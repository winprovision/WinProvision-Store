using WinProvision.Contracts.Operations;
using WinProvision.Core.Process;
using WinProvision.Providers.MicrosoftStore.Installer;
using WinProvision.Providers.MicrosoftStore.Interop;
using Xunit;

namespace WinProvision.Providers.Tests;

public sealed class MicrosoftStoreStallTests
{
    /// <summary>Writes the lines, then behaves as a process that only ends when told to.</summary>
    private sealed class HangingRunner(TimeSpan hang, params string[] lines) : IProcessRunner
    {
        public async Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default)
        {
            foreach (var line in lines)
                options.OnStandardOutput?.Invoke(line);
            await Task.Delay(hang, cancellationToken);
            return new ProcessRunResult(0, "", "", false);
        }
    }

    private static StoreInstaller Build(IProcessRunner runner, TimeSpan stall)
    {
        var files = new FakeStoreFiles();
        files.ExistingFiles.Add(files.StoreAlias);
        return new StoreInstaller(new StoreClient(runner, files), new FakeAppxRemover(_ => OperationResult.Ok("ok")), stall);
    }

    [Fact]
    public async Task StopsAnInstallStuckOnAWaitingStage()
    {
        var installer = Build(new HangingRunner(TimeSpan.FromMinutes(1), "Pending: 0%", "Pending: 0%"), TimeSpan.FromMilliseconds(50));

        var result = await installer.InstallAsync("9NCBCSZSJRSB");

        Assert.Equal(OperationErrorCode.Timeout, result.ErrorCode);
        Assert.Contains("Biblioteca", result.Message);
    }

    [Fact]
    public async Task LetsADownloadStayQuiet()
    {
        var installer = Build(new HangingRunner(TimeSpan.FromMilliseconds(300), "Pending: 0%", "Downloading: 10%"), TimeSpan.FromMilliseconds(50));

        var result = await installer.InstallAsync("9NCBCSZSJRSB");

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task UserCancellationStaysACancellation()
    {
        var installer = Build(new HangingRunner(TimeSpan.FromMinutes(1), "Pending: 0%"), TimeSpan.FromMinutes(2));
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => installer.InstallAsync("9NCBCSZSJRSB", cancellationToken: cancel.Token));
    }

    [Theory]
    [InlineData("Acquiring License: 0%", true)]
    [InlineData("Paused: 45.5 %", true)]
    [InlineData("Downloading: 45%", false)]
    [InlineData("Installing: 100%", false)]
    public void RecognizesWaitingStages(string line, bool expected) =>
        Assert.Equal(expected, StoreOperationOutput.IsWaitingStageLine(line));
}
