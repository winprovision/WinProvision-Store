using Microsoft.Win32;
using WinProvision.Contracts.Operations;
using WinProvision.Providers.Provisioning.Profile;
using Xunit;

namespace Provisioning.Profile.Tests;

public sealed class TaskbarTests
{
    private static TaskbarSection All => new()
    {
        Alignment = TaskbarAlignment.Left,
        Search = TaskbarSearch.IconAndLabel,
        ShowTaskView = false,
        ShowWidgets = false,
        ShowClockSeconds = true,
        AutoHide = true,
    };

    [Fact]
    public void JsonRoundTripsAndOldProfilesStayValid()
    {
        var old = ProvisioningProfileSerializer.Parse("""{"schemaVersion":3}""").Value!;
        Assert.Null(old.Appearance.Taskbar);
        Assert.DoesNotContain("taskbar", ProvisioningProfileSerializer.Serialize(old), StringComparison.Ordinal);

        old.Appearance.Taskbar = All;
        var read = ProvisioningProfileSerializer.Parse(ProvisioningProfileSerializer.Serialize(old)).Value!.Appearance.Taskbar!;

        Assert.Equal(TaskbarAlignment.Left, read.Alignment);
        Assert.Equal(TaskbarSearch.IconAndLabel, read.Search);
        Assert.False(read.ShowWidgets);
        Assert.True(read.AutoHide);
        Assert.False(ProvisioningProfileSerializer.Parse("""{"schemaVersion":3,"appearance":{"taskbar":{"search":9}}}""").IsSuccess);
    }

    [Fact]
    public void AppliesOnlyTheDefinedValues()
    {
        var registry = new FakeRegistry();
        var desktop = new FakeDesktop();
        var applier = new TaskbarApplier(registry, desktop);

        Assert.True(applier.Apply(new TaskbarSection { ShowTaskView = true }).IsSuccess);
        Assert.Equal(1, registry.Writes);

        Assert.True(applier.Apply(All).IsSuccess);
        Assert.Equal(0, registry.Get(TaskbarApplier.AdvancedKey, "TaskbarAl"));
        Assert.Equal(3, registry.Get(TaskbarApplier.SearchKey, "SearchboxTaskbarMode"));
        Assert.Equal(1, registry.Get(TaskbarApplier.AdvancedKey, "ShowSecondsInSystemClock"));
        Assert.Contains("autohide:True", desktop.Calls);
    }

    [Fact]
    public async Task ProtectedWidgetsValueFallsBackToOfficialPolicy()
    {
        var registry = new FakeRegistry { DenyValue = "TaskbarDa" };
        var desktop = new FakeDesktop();

        var result = await new TaskbarApplier(registry, desktop).ApplyAsync(All);

        Assert.True(result.IsSuccess);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal(0, registry.Get(RegistryHive.LocalMachine, TaskbarApplier.DshPolicyKey, TaskbarApplier.AllowNewsAndInterestsValue));
        Assert.Equal(1, registry.Get(TaskbarApplier.AdvancedKey, "ShowSecondsInSystemClock"));
        Assert.Contains("taskbar", desktop.Calls);
    }

    [Fact]
    public async Task ProtectedWidgetsValueUsesElevationWhenLocalMachineIsDenied()
    {
        var registry = new FakeRegistry { DenyValue = "TaskbarDa", DenyHive = RegistryHive.LocalMachine };
        var desktop = new FakeDesktop();
        var processes = new FakeProcesses();
        var elevation = new FakeElevation();

        var result = await new TaskbarApplier(registry, desktop, processes, elevation).ApplyAsync(All);

        Assert.True(result.IsSuccess);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal(1, elevation.Requests);
        var run = Assert.Single(processes.Runs);
        Assert.EndsWith("reg.exe", run.FileName, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(
            ["add", @"HKLM\" + TaskbarApplier.DshPolicyKey, "/v", TaskbarApplier.AllowNewsAndInterestsValue, "/t", "REG_DWORD", "/d", "0", "/f"],
            run.Arguments);
    }

    [Fact]
    public async Task ProtectedWidgetsValueWarnsWithoutFailingWhenElevationIsDenied()
    {
        var registry = new FakeRegistry { DenyValue = "TaskbarDa", DenyHive = RegistryHive.LocalMachine };
        var desktop = new FakeDesktop();
        var processes = new FakeProcesses();
        var elevation = new FakeElevation { Deny = true };

        var result = await new TaskbarApplier(registry, desktop, processes, elevation).ApplyAsync(All);

        Assert.True(result.IsSuccess);
        Assert.Equal(OperationStatus.PartialSuccess, result.Status);
        Assert.Equal(1, registry.Get(TaskbarApplier.AdvancedKey, "ShowSecondsInSystemClock"));
        Assert.Contains("taskbar", desktop.Calls);
        Assert.Empty(processes.Runs);
    }

    [Fact]
    public async Task ProtectedWidgetsValueSkipsElevationWhenPolicyAlreadyMatches()
    {
        var registry = new FakeRegistry { DenyValue = "TaskbarDa" };
        registry.SetDWord(RegistryHive.LocalMachine, TaskbarApplier.DshPolicyKey, TaskbarApplier.AllowNewsAndInterestsValue, 0);
        registry.DenyHive = RegistryHive.LocalMachine;
        var desktop = new FakeDesktop();
        var processes = new FakeProcesses();
        var elevation = new FakeElevation();

        var result = await new TaskbarApplier(registry, desktop, processes, elevation).ApplyAsync(All);

        Assert.True(result.IsSuccess);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal(0, elevation.Requests);
        Assert.Empty(processes.Runs);
    }

    [Fact]
    public async Task ProtectedWidgetsValueExplainsUcpdWhenElevatedWriteIsBlocked()
    {
        var registry = new FakeRegistry { DenyValue = "TaskbarDa", DenyHive = RegistryHive.LocalMachine };
        var desktop = new FakeDesktop();
        var processes = new FakeProcesses { ExitCode = 1 };
        var elevation = new FakeElevation();

        var result = await new TaskbarApplier(registry, desktop, processes, elevation).ApplyAsync(All);

        Assert.True(result.IsSuccess);
        Assert.Equal(OperationStatus.PartialSuccess, result.Status);
        Assert.Contains("autounattend.xml", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, elevation.Requests);
        Assert.Single(processes.Runs);
    }

    [Fact]
    public async Task BeforeWindows11SkipsWindows11OnlyTaskbarSettingsWithWarning()
    {
        var registry = new FakeRegistry();
        registry.SetString(RegistryHive.LocalMachine, WindowsChangesApplier.EditionKey, "CurrentBuildNumber", "19045");
        var desktop = new FakeDesktop();
        var taskbar = new TaskbarSection
        {
            Alignment = TaskbarAlignment.Center,
            Search = TaskbarSearch.IconAndLabel,
            ShowWidgets = false,
            ShowEndTask = true,
            ShowClockSeconds = true,
        };

        var result = await new TaskbarApplier(registry, desktop).ApplyAsync(taskbar);

        Assert.Equal(OperationStatus.PartialSuccess, result.Status);
        Assert.Null(registry.Get(TaskbarApplier.AdvancedKey, "TaskbarAl"));
        Assert.Null(registry.Get(TaskbarApplier.SearchKey, "SearchboxTaskbarMode"));
        Assert.Null(registry.Get(TaskbarApplier.AdvancedKey, "TaskbarDa"));
        Assert.Null(registry.Get(TaskbarApplier.AdvancedKey + @"\TaskbarDeveloperSettings", "TaskbarEndTask"));
        Assert.Equal(1, registry.Get(TaskbarApplier.AdvancedKey, "ShowSecondsInSystemClock"));
    }

    [Fact]
    public void Windows11OnlyMetadataCoversSmartAppControlIconsAndApps()
    {
        Assert.True(WindowsChanges.Tweak("DisableSmartAppControl").Windows11Only);
        Assert.True(WindowsChanges.Removal(WinProvision.Contracts.Provisioning.WindowsCatalogs.Apps.Single(a => a.Id == "Recall")).Windows11Only);
        Assert.True(WindowsChanges.Removal(WinProvision.Contracts.Provisioning.WindowsCatalogs.Apps.Single(a => a.Id == "DevHome")).Windows11Only);
        Assert.True(WindowsChanges.Removal(WinProvision.Contracts.Provisioning.WindowsCatalogs.Apps.Single(a => a.Id == "GameAssist")).Windows11Only);
        Assert.True(WinProvision.Contracts.Provisioning.WindowsCompatibility.IsWindows11OnlyDesktopIcon("Gallery"));
        Assert.True(WinProvision.Contracts.Provisioning.WindowsCompatibility.IsWindows11OnlyDesktopIcon("Home"));
    }
}
