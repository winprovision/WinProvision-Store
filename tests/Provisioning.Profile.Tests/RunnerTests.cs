using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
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
        public string LogFile => Path.Combine(_folder.Path, "provisioning.log");

        public async Task<ProvisioningReport> RunAsync(string json, bool dryRun = false)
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
                Desktop);
            return await runner.RunAsync(loaded, dryRun);
        }

    }

    private sealed class FakePackages : IProfilePackageApplier
    {
        public List<string> Installed { get; } = [];

        public Task<OperationResult> InstallAsync(PackageApplyItem item, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            Installed.Add($"{item.Provider}:{item.PackageId}");
            return item.PackageId == "Bad.App"
                ? throw new InvalidOperationException("falhou")
                : Task.FromResult(OperationResult.Ok());
        }
    }
}
