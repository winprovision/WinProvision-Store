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
        var old = ProvisioningProfileSerializer.Parse("""{"schemaVersion":1}""").Value!;
        Assert.Null(old.Taskbar);
        Assert.DoesNotContain("taskbar", ProvisioningProfileSerializer.Serialize(old), StringComparison.Ordinal);

        old.Taskbar = All;
        var read = ProvisioningProfileSerializer.Parse(ProvisioningProfileSerializer.Serialize(old)).Value!.Taskbar!;

        Assert.Equal(TaskbarAlignment.Left, read.Alignment);
        Assert.Equal(TaskbarSearch.IconAndLabel, read.Search);
        Assert.False(read.ShowWidgets);
        Assert.True(read.AutoHide);
        Assert.False(ProvisioningProfileSerializer.Parse("""{"schemaVersion":1,"taskbar":{"search":9}}""").IsSuccess);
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
    public void ProtectedWidgetsValueDoesNotBlockTheOthers()
    {
        var registry = new FakeRegistry { DenyValue = "TaskbarDa" };
        var desktop = new FakeDesktop();

        var result = new TaskbarApplier(registry, desktop).Apply(All);

        Assert.Equal(OperationErrorCode.ElevationRequired, result.ErrorCode);
        Assert.Equal(1, registry.Get(TaskbarApplier.AdvancedKey, "ShowSecondsInSystemClock"));
        Assert.Contains("taskbar", desktop.Calls);
    }
}
