using Microsoft.Win32;
using WinProvision.Contracts.Operations;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using WinProvision.Providers.Provisioning.Profile;
using Xunit;

namespace Provisioning.Profile.Tests;

internal sealed class FakeProcesses : IProcessRunner
{
    public List<ProcessRunOptions> Runs { get; } = [];
    public string Output { get; set; } = "";
    public int ExitCode { get; set; }

    public Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default)
    {
        Runs.Add(options);
        return Task.FromResult(new ProcessRunResult(ExitCode, Output, "", false));
    }
}

internal sealed class FakeElevation : IElevationService
{
    public bool Deny { get; set; }
    public bool UseElevator { get; set; }
    public int Requests { get; private set; }
    public List<string> Batches { get; } = [];

    public IAsyncDisposable BeginBatch()
    {
        Batches.Add($"begin {Requests}");
        return new Batch(this);
    }

    private sealed class Batch(FakeElevation owner) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            owner.Batches.Add($"end {owner.Requests}");
            return ValueTask.CompletedTask;
        }
    }

    public Task<OperationResult<ElevatedCommand>> PrepareAsync(
        string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken = default)
    {
        Requests++;
        return Task.FromResult(Deny
            ? OperationResults.Fail<ElevatedCommand>(OperationErrorCode.ElevationRequired, "sem administrador")
            : OperationResults.Ok(new ElevatedCommand(UseElevator ? "WinProvision Elevator.exe" : fileName, arguments)));
    }
}

public sealed class SystemSettingsTests
{
    private readonly FakeRegistry _registry = new();
    private readonly FakeProcesses _processes = new();
    private readonly FakeElevation _elevation = new();

    private SystemSettingsApplier Applier => new(_registry, _processes, _elevation);

    [Fact]
    public void ExplorerWritesOnlyDefinedValuesAndKeepsSystemFilesHidden()
    {
        Assert.True(Applier.ApplyExplorer(new()).IsSuccess);
        Assert.Equal(0, _registry.Writes);

        Applier.ApplyExplorer(new() { ShowHiddenFiles = true, ShowFileExtensions = true, OpenExplorerToThisPc = true });

        Assert.Equal(1, _registry.Get(SystemSettingsApplier.AdvancedKey, "Hidden"));
        Assert.Equal(0, _registry.Get(SystemSettingsApplier.AdvancedKey, "ShowSuperHidden"));
        Assert.Equal(0, _registry.Get(SystemSettingsApplier.AdvancedKey, "HideFileExt"));
        Assert.Equal(1, _registry.Get(SystemSettingsApplier.AdvancedKey, "LaunchTo"));
    }

    [Fact]
    public async Task MissingPowerPlanWarnsAndChangesNothing()
    {
        _processes.Output = "GUID do Esquema de Energia: 381b4222-f694-41f0-9685-ff5bb260df2e  (Equilibrado) *";

        var missing = await Applier.ApplyPowerPlanAsync(PowerPlan.HighPerformance);

        Assert.Equal(OperationStatus.PartialSuccess, missing.Status);
        Assert.Single(_processes.Runs);
        Assert.True((await Applier.ApplyPowerPlanAsync(PowerPlan.Balanced)).IsSuccess);
        Assert.Equal(["/setactive", "381b4222-f694-41f0-9685-ff5bb260df2e"], _processes.Runs[^1].Arguments);
    }

    [Fact]
    public async Task DnsTargetsPhysicalAdaptersWithTheChosenServers()
    {
        await Applier.ApplyDnsAsync(new() { Preset = DnsPreset.Cloudflare });
        await Applier.ApplyDnsAsync(new() { Preset = DnsPreset.Automatic });
        await Applier.ApplyDnsAsync(new() { Preset = DnsPreset.Custom, Primary = "10.0.0.1" });

        Assert.Equal(3, _elevation.Requests);
        Assert.Contains("Get-NetAdapter -Physical", _processes.Runs[0].Arguments[^1], StringComparison.Ordinal);
        Assert.Contains("'1.1.1.1','1.0.0.1'", _processes.Runs[0].Arguments[^1], StringComparison.Ordinal);
        Assert.Contains("-ResetServerAddresses", _processes.Runs[1].Arguments[^1], StringComparison.Ordinal);
        Assert.Contains("-ServerAddresses '10.0.0.1'", _processes.Runs[2].Arguments[^1], StringComparison.Ordinal);

        var injected = await Applier.ApplyDnsAsync(new() { Preset = DnsPreset.Custom, Primary = "1';calc" });
        Assert.False(injected.IsSuccess);
        Assert.Equal(3, _processes.Runs.Count);
    }

    [Fact]
    public async Task LongPathsAsksForAdministratorOnlyWhenNeeded()
    {
        _elevation.Deny = true;
        var denied = await Applier.ApplyLongPathsAsync(true);
        Assert.Equal(OperationErrorCode.ElevationRequired, denied.ErrorCode);
        Assert.Empty(_processes.Runs);

        _registry.SetDWord(RegistryHive.LocalMachine, SystemSettingsApplier.FileSystemKey, "LongPathsEnabled", 1);
        Assert.True((await Applier.ApplyLongPathsAsync(true)).IsSuccess);
        Assert.Equal(1, _elevation.Requests);
    }

    [Fact]
    public async Task ExecutionPolicyIsPerUserAndNotElevated()
    {
        await Applier.ApplyExecutionPolicyAsync();

        Assert.Contains("-Scope CurrentUser", Assert.Single(_processes.Runs).Arguments[^1], StringComparison.Ordinal);
        Assert.Equal(0, _elevation.Requests);
    }
}
