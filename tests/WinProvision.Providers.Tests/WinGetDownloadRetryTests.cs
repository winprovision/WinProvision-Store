using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Core.Process;
using WinProvision.Providers.WinGet.Installer;
using WinProvision.Providers.WinGet.Interop;
using WinProvision.Providers.WinGet.Orchestrator;
using Xunit;

namespace WinProvision.Providers.Tests;

public sealed class WinGetDownloadRetryTests
{
    private const int DownloadFailedExit = unchecked((int)0x8A150008);
    private const int HashMismatchExit = unchecked((int)0x8A150011);
    private const int RequiresAdminExit = unchecked((int)0x8A150019);
    private const int BlockedByPolicyExit = unchecked((int)0x8A15001B);
    private const int CancelledExit = unchecked((int)0x8A150005);
    private const int RebootExit = 3010;

    private static readonly PackageIdentity Git = new(WinGetOrchestrator.Id, "Git.Git", "winget");

    private static ProcessRunResult Exit(int code) => new(code, string.Empty, string.Empty, TimedOut: false);

    // ---- Política pura: CanRetry ----

    [Theory]
    [InlineData(WinGetInstallAction.Install, true)]
    [InlineData(WinGetInstallAction.Upgrade, true)]
    [InlineData(WinGetInstallAction.Uninstall, false)]
    [InlineData(WinGetInstallAction.Repair, false)]
    public void CanRetryAllowsOnlyInstallAndUpgrade(WinGetInstallAction action, bool expected)
    {
        var result = WinGetDownloadRetryPolicy.CanRetry(
            action,
            DownloadFailedExit,
            retryCount: 0,
            maxRetries: WinGetDownloadRetryPolicy.DefaultMaxRetries,
            installerStarted: false,
            cancellationRequested: false);

        Assert.Equal(expected, result);
    }

    [Fact]
    public void CanRetryBlocksWhenInstallerAlreadyStarted()
    {
        Assert.False(WinGetDownloadRetryPolicy.CanRetry(
            WinGetInstallAction.Install, DownloadFailedExit, retryCount: 0, maxRetries: 4, installerStarted: true, cancellationRequested: false));
    }

    [Fact]
    public void CanRetryBlocksWhenCancellationWasRequested()
    {
        Assert.False(WinGetDownloadRetryPolicy.CanRetry(
            WinGetInstallAction.Install, DownloadFailedExit, retryCount: 0, maxRetries: 4, installerStarted: false, cancellationRequested: true));
    }

    [Theory]
    [InlineData(4, 4)]
    [InlineData(5, 4)]
    [InlineData(0, 0)]
    public void CanRetryBlocksWhenRetryLimitIsReached(int retryCount, int maxRetries)
    {
        Assert.False(WinGetDownloadRetryPolicy.CanRetry(
            WinGetInstallAction.Install, DownloadFailedExit, retryCount, maxRetries, installerStarted: false, cancellationRequested: false));
    }

    [Theory]
    [InlineData(HashMismatchExit)]
    [InlineData(RequiresAdminExit)]
    [InlineData(BlockedByPolicyExit)]
    [InlineData(CancelledExit)]
    [InlineData(RebootExit)]
    [InlineData(0)]
    public void CanRetryBlocksNonTransientOrForbiddenExitCodes(int exitCode)
    {
        Assert.False(WinGetDownloadRetryPolicy.CanRetry(
            WinGetInstallAction.Install, exitCode, retryCount: 0, maxRetries: 4, installerStarted: false, cancellationRequested: false));
    }

    // ---- Política pura: GetDelay ----

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    [InlineData(4, 8)]
    [InlineData(5, 16)]
    [InlineData(6, 30)]
    [InlineData(10, 30)]
    [InlineData(50, 30)]
    public void GetDelayUsesExponentialBackoffCappedAt30Seconds(int retryNumber, int expectedSeconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), WinGetDownloadRetryPolicy.GetDelay(retryNumber));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void GetDelayThrowsForInvalidRetryNumber(int retryNumber)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => WinGetDownloadRetryPolicy.GetDelay(retryNumber));
    }

    // ---- Política pura: IndicatesInstallerStarted ----

    [Theory]
    [InlineData("Starting package install...", true)]
    [InlineData("starting package install", true)]
    [InlineData("Iniciando instalação do pacote...", true)]
    [InlineData("Successfully verified installer hash", true)]
    [InlineData("Hash do instalador verificado com sucesso", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("Downloading https://example.com/setup.exe", false)]
    [InlineData("12.3 MB / 40 MB", false)]
    public void IndicatesInstallerStartedDetectsOnlyReliableMarkers(string? line, bool expected)
    {
        Assert.Equal(expected, WinGetDownloadRetryPolicy.IndicatesInstallerStarted(line));
    }

    // ---- Fluxos no WinGetInstaller ----

    [Fact]
    public async Task InstallerRetriesDownloadFailureTwiceAndSucceedsOnThirdAttempt()
    {
        var delays = new List<TimeSpan>();
        var codes = new Queue<int>([DownloadFailedExit, DownloadFailedExit, 0]);
        var runner = new FakeProcessRunner(_ => Exit(codes.Dequeue()));
        var installer = new WinGetInstaller(
            NewClient(runner),
            waitForDownloadRetry: (delay, _) =>
            {
                delays.Add(delay);
                return Task.CompletedTask;
            });

        var result = await installer.InstallAsync(new InstallRequest(Git), "winget.exe");

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal(3, runner.Calls.Count);
        Assert.Equal([TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)], delays);
    }

    [Fact]
    public async Task InstallerDoesNotRetryDownloadFailureAfterInstallerHashVerified()
    {
        var delays = new List<TimeSpan>();
        var runner = new FakeProcessRunner(options =>
        {
            options.OnStandardOutput?.Invoke("Successfully verified installer hash");
            return Exit(DownloadFailedExit);
        });
        var installer = new WinGetInstaller(
            NewClient(runner),
            waitForDownloadRetry: (delay, _) =>
            {
                delays.Add(delay);
                return Task.CompletedTask;
            });

        var result = await installer.InstallAsync(new InstallRequest(Git), "winget.exe");

        Assert.Equal(OperationStatus.Failed, result.Status);
        Assert.Equal(DownloadFailedExit, result.NativeExitCode);
        Assert.Single(runner.Calls);
        Assert.Empty(delays);
    }

    [Fact]
    public async Task InstallerStopsAfterMaxDownloadRetriesAndReturnsFailure()
    {
        var delays = new List<TimeSpan>();
        var runner = new FakeProcessRunner(_ => Exit(DownloadFailedExit));
        var installer = new WinGetInstaller(
            NewClient(runner),
            waitForDownloadRetry: (delay, _) =>
            {
                delays.Add(delay);
                return Task.CompletedTask;
            },
            downloadRetries: 2);

        var result = await installer.InstallAsync(new InstallRequest(Git), "winget.exe");

        Assert.Equal(OperationStatus.Failed, result.Status);
        Assert.Equal(DownloadFailedExit, result.NativeExitCode);
        Assert.Equal(3, runner.Calls.Count);
        Assert.Equal([TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)], delays);
    }

    [Fact]
    public async Task InstallerRespectsCancellationDuringDownloadRetryWait()
    {
        using var cts = new CancellationTokenSource();
        var runner = new FakeProcessRunner(_ => Exit(DownloadFailedExit));
        var installer = new WinGetInstaller(
            NewClient(runner),
            waitForDownloadRetry: async (_, ct) =>
            {
                await cts.CancelAsync();
                ct.ThrowIfCancellationRequested();
            });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => installer.InstallAsync(new InstallRequest(Git), "winget.exe", cancellationToken: cts.Token));

        Assert.Single(runner.Calls);
    }

    [Fact]
    public void InstallerRejectsNegativeDownloadRetries()
    {
        var runner = new FakeProcessRunner(_ => Exit(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WinGetInstaller(NewClient(runner), downloadRetries: -1));
    }

    [Fact]
    public async Task DownloadWithoutSourceRetriesOnTheCommunitySource()
    {
        // Sem --source o winget consulta todas as fontes, e a Store com defeito derruba o download.
        var runner = new FakeProcessRunner(start => Exit(start.Arguments.Contains("--source") ? 0 : unchecked((int)0x8A15005E)));
        var installer = new WinGetInstaller(NewClient(runner));

        var result = await installer.DownloadAsync(new PackageIdentity(WinGetOrchestrator.Id, "Git.Git"), Path.GetTempPath(), "winget.exe");

        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal(2, runner.Calls.Count);
        Assert.Equal(["--source", "winget"], runner.Calls[1].Arguments.TakeLast(2));
    }

    private static WinGetClient NewClient(FakeProcessRunner runner)
    {
        var files = new FakeWinGetFiles();
        files.ExistingFiles.Add(files.WinGetAlias);
        return new WinGetClient(runner, new FakeToolLocator(), files);
    }
}
