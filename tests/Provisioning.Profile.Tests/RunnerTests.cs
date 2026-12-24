using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Contracts.Provisioning;
using WinProvision.Providers.Provisioning.Profile;
using Xunit;

namespace Provisioning.Profile.Tests;

public sealed class RunnerTests
{
    private const string Profile = """
        {"schemaVersion":2,
         "appearance":{"theme":{"appsMode":"Dark"},
           "wallpaper":{"mode":"Single","lockChanges":true,"items":[{"relativePath":"a.jpg"}]}},
         "software":{"packages":[{"provider":"winget","id":"Bad.App"},{"provider":"store","id":"9NBLGGH4NNS1"}]}}
        """;

    [Fact]
    public async Task DryRunTouchesNothing()
    {
        using var harness = new Harness();

        var report = await harness.RunAsync(Profile, dryRun: true);

        Assert.True(report.Succeeded);
        Assert.Equal(0, harness.Registry.Writes);
        Assert.Empty(harness.Desktop.Calls);
        Assert.Empty(harness.Packages.Installed);
        Assert.Equal(["validation", "theme", "wallpaper", "wallpaperLock", "package:winget:Bad.App", "package:store:9NBLGGH4NNS1"],
            report.Steps.Select(s => s.Name));
    }

    [Fact]
    public async Task OnePackageFailureDoesNotStopTheOthers()
    {
        using var harness = new Harness();

        var report = await harness.RunAsync(Profile);

        Assert.False(report.Succeeded);
        Assert.Equal(["winget:Bad.App", "msstore:9NBLGGH4NNS1"], harness.Packages.Installed);
        Assert.Equal(ProvisioningStepStatus.Failed, report.Steps[4].Status);
        Assert.Equal(ProvisioningStepStatus.Applied, report.Steps[5].Status);
        Assert.Contains("package:store", File.ReadAllText(harness.LogFile));
    }

    [Fact]
    public async Task StepThatDidNotDoEverythingIsFlaggedAsWarning()
    {
        using var harness = new Harness();

        // Não há settings.json do Terminal na pasta de teste.
        var report = await harness.RunAsync("""{"schemaVersion":2,"system":{"terminal":{"defaultProfile":"Cmd"}}}""");

        Assert.True(report.Succeeded);
        Assert.True(report.HasWarnings);
        Assert.True(report.Steps.Single(s => s.Name == "terminal").Warning);
    }

    [Fact]
    public async Task FailedWallpaperIsNotLocked()
    {
        using var harness = new Harness();

        var report = await harness.RunAsync(Profile.Replace("a.jpg", "missing.jpg", StringComparison.Ordinal));

        Assert.Equal(ProvisioningStepStatus.Failed, report.Steps[2].Status);
        Assert.Equal(ProvisioningStepStatus.Skipped, report.Steps[3].Status);
        Assert.Null(harness.Registry.Get(WallpaperLockPolicy.SubKey, WallpaperLockPolicy.ValueName));
    }

    [Fact]
    public void LogFallsBackWhenTheFirstDestinationFails()
    {
        using var folder = new TempFolder();
        var blocked = folder.Write("blocked", "arquivo no lugar da pasta");
        var fallback = Path.Combine(folder.Path, "ok", "provisioning.log");

        new ProvisioningLog(Path.Combine(blocked, "provisioning.log"), fallback).Write("oi");

        Assert.Contains("oi", File.ReadAllText(fallback));
    }

    [Fact]
    public async Task RefreshesExplorerOnceWhenShellSettingsChange()
    {
        using var harness = new Harness();
        await harness.RunAsync("""{"schemaVersion":2,"appearance":{"theme":{"appsMode":"Dark"},"taskbar":{"alignment":"Left"}},"system":{"explorer":{"showFileExtensions":true}}}""");
        Assert.Equal(1, harness.Desktop.Calls.Count(c => c == "refresh-explorer"));

        using var dryRunHarness = new Harness();
        await dryRunHarness.RunAsync("""{"schemaVersion":2,"system":{"explorer":{"showFileExtensions":true}}}""", dryRun: true);
        Assert.DoesNotContain("refresh-explorer", dryRunHarness.Desktop.Calls);

        using var packagesOnlyHarness = new Harness();
        await packagesOnlyHarness.RunAsync("""{"schemaVersion":2,"software":{"packages":[{"provider":"winget","id":"7zip.7zip"}]}}""");
        Assert.DoesNotContain("refresh-explorer", packagesOnlyHarness.Desktop.Calls);
    }

    private sealed class Harness : IDisposable
    {
        private readonly TempFolder _folder = new();

        public void Dispose() => _folder.Dispose();

        public FakeRegistry Registry { get; } = new();
        public FakeDesktop Desktop { get; } = new();
        public FakePackages Packages { get; } = new();
        public FakeOffice Office { get; } = new();
        public string FolderPath => _folder.Path;
        public void Write(string name, string content) => _folder.Write(name, content);
        public string LogFile => Path.Combine(_folder.Path, "provisioning.log");

        public async Task<ProvisioningReport> RunAsync(string json, bool dryRun = false, CancellationToken cancellationToken = default)
        {
            _folder.Write("a.jpg", "a");
            var loaded = (await new LocalProfileSource(_folder.Write("profile.json", json)).LoadAsync()).Value!;
            var runner = new ProvisioningRunner(
                new ThemeApplier(Registry, Desktop),
                new TaskbarApplier(Registry, Desktop),
                new SystemSettingsApplier(Registry, new FakeProcesses(), new FakeElevation()),
                new WallpaperApplier(Registry, Desktop, Path.Combine(_folder.Path, "out")),
                new WallpaperLockPolicy(Registry),
                Packages,
                new TerminalSettingsApplier(_folder.Path),
                new AdvancedFeaturesApplier(Registry, new FakeProcesses(), new FakeElevation(), new FakeEnvironment()),
                new ProvisioningLog(LogFile),
                Desktop,
                Office,
                new ProvisioningCheckpointStore(Path.Combine(_folder.Path, "checkpoints")));
            return await runner.RunAsync(loaded, dryRun, cancellationToken: cancellationToken);
        }

    }

    private sealed class FakeOffice : IProfileOfficeApplier
    {
        public List<ProfileOfficeRequest> Requests { get; } = [];
        public bool Fail { get; set; }

        public Task<OperationResult> InstallAsync(ProfileOfficeRequest request, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(Fail ? OperationResult.Fail(OperationErrorCode.Unknown, "ODT indisponível") : OperationResult.Ok());
        }
    }

    [Fact]
    public async Task DeclarativeOfficeIsInstalledAfterThePackages()
    {
        using var harness = new Harness();

        var report = await harness.RunAsync("""{"schemaVersion":2,"software":{"packages":[{"provider":"winget","id":"7zip.7zip"}],"office":{"productId":"O365ProPlusRetail","languages":["pt-br"],"excludedApps":["Teams"],"architecture":"X86"}}}""");

        Assert.True(report.Succeeded);
        var request = Assert.Single(harness.Office.Requests);
        Assert.Equal("O365ProPlusRetail", request.ProductId);
        Assert.Equal("x86", request.Architecture);
        Assert.Null(request.ConfigurationPath);
        var names = report.Steps.Select(s => s.Name).ToList();
        Assert.True(names.IndexOf("package:winget:7zip.7zip") < names.IndexOf("office"));
    }

    [Fact]
    public async Task OfficeFailureIsANonFatalWarning()
    {
        using var harness = new Harness();
        harness.Office.Fail = true;

        var report = await harness.RunAsync("""{"schemaVersion":2,"software":{"office":{"productId":"O365ProPlusRetail"},"packages":[{"provider":"winget","id":"7zip.7zip"}]}}""");

        Assert.True(report.Succeeded);
        Assert.True(report.HasWarnings);
        var step = report.Steps.Single(s => s.Name == "office");
        Assert.Equal(ProvisioningStepStatus.Skipped, step.Status);
        Assert.True(step.Warning);
        Assert.Contains("ODT indisponível", step.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OfficeConfigurationFileMustMatchItsSha256()
    {
        using var harness = new Harness();
        harness.Write("office.xml", "<Configuration><Add/></Configuration>");
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("<Configuration><Add/></Configuration>")));

        var good = await harness.RunAsync("""{"schemaVersion":2,"software":{"office":{"configurationFile":{"relativePath":"office.xml","sha256":"HASH"}}}}""".Replace("HASH", hash, StringComparison.Ordinal));
        Assert.Equal(Path.Combine(harness.FolderPath, "office.xml"), Assert.Single(harness.Office.Requests).ConfigurationPath);
        Assert.False(good.HasWarnings);

        using var other = new Harness();
        other.Write("office.xml", "<Configuration><Add/></Configuration>");
        var bad = await other.RunAsync("""{"schemaVersion":2,"software":{"office":{"configurationFile":{"relativePath":"office.xml","sha256":"HASH"}}}}""".Replace("HASH", new string('0', 64), StringComparison.Ordinal));
        Assert.Empty(other.Office.Requests);
        Assert.True(bad.Succeeded);
        Assert.True(bad.Steps.Single(s => s.Name == "office").Warning);
    }

    [Fact]
    public async Task DryRunOnlyDescribesOffice()
    {
        using var harness = new Harness();

        var report = await harness.RunAsync("""{"schemaVersion":2,"software":{"office":{"productId":"O365ProPlusRetail"}}}""", dryRun: true);

        Assert.Empty(harness.Office.Requests);
        Assert.Equal(ProvisioningStepStatus.Skipped, report.Steps.Single(s => s.Name == "office").Status);
    }

    private const string TwoPackages = """{"schemaVersion":2,"software":{"packages":[{"provider":"winget","id":"7zip.7zip"},{"provider":"winget","id":"Bad.App"}]}}""";

    [Fact]
    public async Task ResumeSkipsWhatAlreadyFinishedAndRetriesTheFailure()
    {
        using var harness = new Harness();
        await harness.RunAsync(TwoPackages);

        var report = await harness.RunAsync(TwoPackages);

        Assert.Equal(["winget:7zip.7zip", "winget:Bad.App", "winget:Bad.App"], harness.Packages.Installed);
        Assert.Equal(ProvisioningStepStatus.Skipped, report.Steps.Single(s => s.Name == "package:winget:7zip.7zip").Status);
    }

    [Fact]
    public async Task ACleanRunStartsOverNextTime()
    {
        using var harness = new Harness();
        const string json = """{"schemaVersion":2,"software":{"packages":[{"provider":"winget","id":"7zip.7zip"}]}}""";

        await harness.RunAsync(json);
        await harness.RunAsync(json);

        Assert.Equal(2, harness.Packages.Installed.Count);
    }

    [Fact]
    public void InterruptedItemsSurviveARestartAndExpire()
    {
        using var folder = new TempFolder();
        var clock = new ShiftedClock();
        new ProvisioningCheckpointStore(folder.Path, clock).Open("p").Set("a", CheckpointState.Started);

        var reopened = new ProvisioningCheckpointStore(folder.Path, clock).Open("p");
        Assert.Equal(CheckpointState.Started, reopened.StateOf("a"));

        clock.Offset = ProvisioningCheckpointStore.Lifetime + TimeSpan.FromMinutes(1);
        Assert.Null(reopened.StateOf("a"));
    }

    [Fact]
    public async Task InstalledPackagesAreSkipped()
    {
        using var harness = new Harness();
        harness.Packages.Present.Add("7zip.7zip");

        var report = await harness.RunAsync(TwoPackages);

        Assert.Equal(["winget:Bad.App"], harness.Packages.Installed);
        var step = report.Steps.Single(s => s.Name == "package:winget:7zip.7zip");
        Assert.Equal(ProvisioningStepStatus.Skipped, step.Status);
        Assert.False(step.Warning);
        Assert.Contains("já está instalado", step.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EachRunStartsWithoutTheOutcomesOfThePreviousOne()
    {
        using var harness = new Harness();
        await harness.RunAsync(TwoPackages);
        await harness.RunAsync(TwoPackages);
        Assert.Equal(2, harness.Packages.Runs);
    }

    /// <summary>Os provedores devolvem o cancelamento como resultado: a execução para ali e o log diz que foi cancelada.</summary>
    [Fact]
    public async Task CancellingStopsTheRunAndIsNotRecordedAsFailure()
    {
        using var harness = new Harness();
        using var cancel = new CancellationTokenSource();
        harness.Packages.OnInstall = () =>
        {
            cancel.Cancel();
            return OperationResult.CancelledResult();
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => harness.RunAsync(TwoPackages, cancellationToken: cancel.Token));

        Assert.Single(harness.Packages.Installed);
        var run = Assert.Single(ProvisioningHistory.Read([harness.LogFile]));
        Assert.True(run.Cancelled);
        Assert.False(run.Completed);
        Assert.Equal(0, run.Failures);

        // O item cancelado é tentado de novo, sem aviso de interrupção.
        harness.Packages.OnInstall = null;
        await harness.RunAsync(TwoPackages);
        Assert.Equal(["winget:7zip.7zip", "winget:7zip.7zip", "winget:Bad.App"], harness.Packages.Installed);
    }

    [Fact]
    public async Task ATimeoutInsideAStepIsAFailureNotACancellation()
    {
        using var harness = new Harness();
        harness.Packages.OnInstall = () => throw new TaskCanceledException("tempo esgotado");

        var report = await harness.RunAsync(TwoPackages);

        Assert.Equal(2, report.Steps.Count(s => s.Status == ProvisioningStepStatus.Failed));
    }

    private sealed class ShiftedClock : TimeProvider
    {
        public TimeSpan Offset { get; set; }

        public override DateTimeOffset GetUtcNow() => System.GetUtcNow() + Offset;
    }

    private sealed class FakePackages : IProfilePackageApplier
    {
        public List<string> Installed { get; } = [];
        public HashSet<string> Present { get; } = [];
        public Func<OperationResult>? OnInstall { get; set; }
        public int Runs { get; private set; }

        public void BeginRun() => Runs++;

        public Task<bool> IsInstalledAsync(PackageApplyItem item, CancellationToken cancellationToken = default) =>
            Task.FromResult(Present.Contains(item.PackageId));

        public Task<OperationResult> InstallAsync(PackageApplyItem item, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            Installed.Add($"{item.Provider}:{item.PackageId}");
            if (OnInstall is { } custom)
                return Task.FromResult(custom());
            return item.PackageId == "Bad.App"
                ? throw new InvalidOperationException("falhou")
                : Task.FromResult(OperationResult.Ok());
        }
    }
}
