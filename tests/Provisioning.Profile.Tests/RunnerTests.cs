using WinProvision.Core.Process;
using WinProvision.Providers.Provisioning.Profile;
using Xunit;

namespace Provisioning.Profile.Tests;

public sealed class RunnerTests
{
    private const string Profile = """
        {"schemaVersion":3,
         "appearance":{"theme":{"appsMode":"Dark"},
           "wallpaper":{"mode":"Single","lockChanges":true,"items":[{"relativePath":"a.jpg"}]}},
         "system":{"explorer":{"showFileExtensions":true}}}
        """;

    [Fact]
    public async Task DryRunTouchesNothing()
    {
        using var harness = new Harness();

        var report = await harness.RunAsync(Profile, dryRun: true);

        Assert.True(report.Succeeded);
        Assert.Equal(0, harness.Registry.Writes);
        Assert.Empty(harness.Desktop.Calls);
        Assert.Equal(["validation", "theme", "wallpaper", "wallpaperLock", "explorer"],
            report.Steps.Select(s => s.Name));
    }

    [Fact]
    public async Task PlanningListsTheStepsWithoutApplyingOrWritingToTheLog()
    {
        using var harness = new Harness();
        var planned = new List<string>();

        await harness.RunAsync("""{"schemaVersion":3,"system":{"explorer":{"showFileExtensions":true},"longPaths":true}}""",
            dryRun: true, hooks: new ProvisioningRunHooks { Planned = (name, _) => planned.Add(name) });

        Assert.Equal(["explorer", "longPaths"], planned);
        Assert.False(File.Exists(harness.LogFile));
    }

    [Fact]
    public async Task OneFailureDoesNotStopTheOthers()
    {
        using var harness = new Harness();

        var report = await harness.RunAsync(Profile.Replace("a.jpg", "missing.jpg", StringComparison.Ordinal));

        Assert.False(report.Succeeded);
        Assert.Equal(ProvisioningStepStatus.Failed, report.Steps.Single(s => s.Name == "wallpaper").Status);
        Assert.Equal(ProvisioningStepStatus.Applied, report.Steps.Single(s => s.Name == "explorer").Status);
        Assert.Contains("explorer", File.ReadAllText(harness.LogFile));
    }

    [Fact]
    public async Task StepThatDidNotDoEverythingIsFlaggedAsWarning()
    {
        using var harness = new Harness();

        // Não há settings.json do Terminal na pasta de teste.
        var report = await harness.RunAsync("""{"schemaVersion":3,"system":{"terminal":{"defaultProfile":"Cmd"}}}""");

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
        await harness.RunAsync("""{"schemaVersion":3,"appearance":{"theme":{"appsMode":"Dark"},"taskbar":{"alignment":"Left"}},"system":{"explorer":{"showFileExtensions":true}}}""");
        Assert.Equal(1, harness.Desktop.Calls.Count(c => c == "refresh-explorer"));

        using var dryRunHarness = new Harness();
        await dryRunHarness.RunAsync("""{"schemaVersion":3,"system":{"explorer":{"showFileExtensions":true}}}""", dryRun: true);
        Assert.DoesNotContain("refresh-explorer", dryRunHarness.Desktop.Calls);

        using var noShellHarness = new Harness();
        await noShellHarness.RunAsync("""{"schemaVersion":3,"system":{"powerPlan":"Balanced"}}""");
        Assert.DoesNotContain("refresh-explorer", noShellHarness.Desktop.Calls);
    }

    internal sealed class Harness : IDisposable
    {
        private readonly TempFolder _folder = new();

        public void Dispose() => _folder.Dispose();

        public FakeRegistry Registry { get; } = new();
        public FakeDesktop Desktop { get; } = new();
        public Func<ProcessRunResult>? OnProcess { get; set; }
        public FakeElevation Elevation { get; } = new();
        public List<ProcessRunOptions> Runs { get; } = [];
        public Func<string, ProcessRunResult>? OnScript { get; set; }
        public string LockScreenDirectory => Path.Combine(_folder.Path, "lock");
        public string NewUsersDirectory => Path.Combine(_folder.Path, "newusers");

        /// <summary>Scripts de PowerShell pedidos, já decodificados.</summary>
        public IEnumerable<string> Scripts => Runs.Select(Decode).OfType<string>();

        public static string? Decode(ProcessRunOptions run) =>
            run.Arguments is [.., "-EncodedCommand", var encoded]
                ? System.Text.Encoding.Unicode.GetString(Convert.FromBase64String(encoded))
                : null;
        public string LogFile => Path.Combine(_folder.Path, "provisioning.log");

        public async Task<ProvisioningReport> RunAsync(
            string json, bool dryRun = false, CancellationToken cancellationToken = default, bool applyToNewUsers = false,
            ProvisioningRunHooks? hooks = null)
        {
            _folder.Write("a.jpg", "a");
            var loaded = (await new LocalProfileSource(_folder.Write("profile.json", json)).LoadAsync()).Value!;
            var gate = new ElevationGate(Elevation, new HookedProcesses(this));
            var runner = new ProvisioningRunner(
                new ThemeApplier(Registry, Desktop),
                new TaskbarApplier(Registry, Desktop),
                new SystemSettingsApplier(Registry, gate, gate),
                new WallpaperApplier(Registry, Desktop, Path.Combine(_folder.Path, "out")),
                new WallpaperLockPolicy(Registry),
                new TerminalSettingsApplier(_folder.Path),
                new AdvancedFeaturesApplier(Registry, new FakeProcesses(), gate, new FakeEnvironment()),
                new ProvisioningLog(LogFile),
                Desktop,
                windows: new WindowsChangesApplier(Registry, gate, gate, () => "S-1-5-21-1", _ => false),
                lockImage: new LockScreenImageApplier(Registry, gate, gate, LockScreenDirectory),
                gate: gate,
                newUsers: new NewUsersApplier(gate, gate, NewUsersDirectory));
            return await runner.RunAsync(loaded, hooks ?? new ProvisioningRunHooks(), dryRun, applyToNewUsers, cancellationToken);
        }
    }

    private const string PowerPlanThenExplorer = """{"schemaVersion":3,"system":{"powerPlan":"Balanced","longPaths":true,"powerShellExecutionPolicy":"RemoteSigned"}}""";

    /// <summary>A execução para na etapa cancelada e o log diz que foi cancelada, sem contar como falha.</summary>
    [Fact]
    public async Task CancellingStopsTheRunAndIsNotRecordedAsFailure()
    {
        using var harness = new Harness();
        using var cancel = new CancellationTokenSource();
        harness.OnProcess = () =>
        {
            cancel.Cancel();
            throw new OperationCanceledException(cancel.Token);
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => harness.RunAsync(PowerPlanThenExplorer, cancellationToken: cancel.Token));

        var run = Assert.Single(ProvisioningHistory.Read([harness.LogFile]));
        Assert.True(run.Cancelled);
        Assert.False(run.Completed);
        Assert.Equal(0, run.Failures);
    }

    [Fact]
    public async Task ATimeoutInsideAStepIsAFailureNotACancellation()
    {
        using var harness = new Harness();
        harness.OnProcess = () => throw new TaskCanceledException("tempo esgotado");

        var report = await harness.RunAsync(PowerPlanThenExplorer);

        Assert.True(report.Steps.Count(s => s.Status == ProvisioningStepStatus.Failed) >= 2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OneElevationBatchCoversEveryMachineStep(bool dryRun)
    {
        using var harness = new Harness();

        await harness.RunAsync(PowerPlanThenExplorer, dryRun);

        if (dryRun)
            Assert.Empty(harness.Elevation.Batches);
        else
            Assert.Equal(["begin 0", $"end {harness.Elevation.Requests}"], harness.Elevation.Batches);
    }

    private sealed class HookedProcesses(Harness harness) : IProcessRunner
    {
        public Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default)
        {
            harness.Runs.Add(options);
            var scripted = Harness.Decode(options) is { } script ? harness.OnScript?.Invoke(script) : null;
            return Task.FromResult(scripted ?? harness.OnProcess?.Invoke() ?? new ProcessRunResult(0, "", "", false));
        }
    }
}
