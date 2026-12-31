using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Sync;
using WinProvision.Gui.Features.Provisioning;
using WinProvision.Providers.Provisioning.Profile;
using Xunit;

namespace WinProvision.Gui.Tests;

public sealed class ProvisioningCloudSyncTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("wp-sync-ui-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private sealed class FakeSync : ICloudSyncService
    {
        public int Changes { get; private set; }
        public CloudSyncState State { get; set; } = CloudSyncState.Disabled;
        public event Action? StateChanged { add { } remove { } }
        public event Action? LocalFilesChanged { add { } remove { } }
        public void NotifyChanged() => Changes++;
        public Task<OperationResult> SyncNowAsync(CancellationToken cancellationToken = default) => Task.FromResult(OperationResult.Ok());
        public Task<OperationResult> PullAllAsync(CancellationToken cancellationToken = default) => Task.FromResult(OperationResult.Ok());
    }

    [Fact]
    public async Task SavingNotifiesTheSyncAndPulledProfilesAppear()
    {
        var sync = new FakeSync();
        var vm = new ProvisioningViewModel(
            (_, _, _) => throw new NotSupportedException(), new GitHubProfileClient(new HttpClient(), null!), _directory, sync: sync)
        {
            Prompt = (_, _, _) => Task.FromResult<string?>("Meu"),
        };
        Assert.False(vm.HasCloudSync);

        await vm.NewProfileCommand.ExecuteAsync(null);
        Assert.True(sync.Changes > 0);

        File.WriteAllText(Path.Combine(_directory, "remoto.json"),
            ProvisioningProfileSerializer.Serialize(ProvisioningLibrary.NewProfile("Remoto")));
        vm.ReloadLibrary();

        Assert.Contains(vm.Profiles, p => p.Name == "Remoto");
        Assert.Equal("Meu", vm.SelectedProfile.Name);
        sync.State = CloudSyncState.PendingOffline;
        Assert.True(vm.HasCloudSync);
    }
}
