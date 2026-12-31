using System.Text;
using System.Text.Json.Nodes;
using WinProvision.Contracts.Sync;
using WinProvision.Platform.CloudSync;
using Xunit;

namespace WinProvision.Platform.Tests;

public sealed class CloudSyncServiceTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("wp-sync-").FullName;
    private readonly FakeGitHubRepo _github = new();
    private readonly FakeSyncAuth _auth = new();
    private readonly List<CloudSyncService> _services = [];

    public void Dispose()
    {
        foreach (var service in _services)
            service.Dispose();
        _github.Dispose();
        Directory.Delete(_temp, recursive: true);
    }

    /// <summary>Um "PC": pastas próprias, mesmo repositório remoto.</summary>
    private (CloudSyncService Service, CloudSyncFolders Folders) Machine(string name, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        var root = Path.Combine(_temp, name);
        var folders = new CloudSyncFolders(Path.Combine(root, "profiles"), Path.Combine(root, "collections"),
            Path.Combine(root, "office"), Path.Combine(root, "sync"));
        var service = new CloudSyncService(new GitHubSyncRepository(new HttpClient(_github), _auth), _auth, folders, delay: delay);
        _services.Add(service);
        return (service, folders);
    }

    private static void Write(string folder, string file, string content)
    {
        var path = Path.Combine(folder, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private const string WithImage = """{"schemaVersion":3,"appearance":{"wallpaper":{"items":[{"relativePath":"dev.assets/a.png"}]}}}""";

    [Fact]
    public async Task UploadsOnlyChangedFilesAndStoresImagesByHash()
    {
        var (service, folders) = Machine("a");
        Write(folders.Profiles, "dev.json", WithImage);
        Write(folders.Profiles, "dev.assets/a.png", "image");
        Write(folders.Office, "configuration.xml", "<Configuration/>");

        Assert.True((await service.SyncNowAsync()).IsSuccess);

        var image = $"wallpapers/{SyncHashing.Sha256(Encoding.UTF8.GetBytes("image"))}.png";
        Assert.Equal(CloudSyncState.Synced, service.State);
        Assert.Contains(image, _github.Files.Keys);
        Assert.Contains("office/configuration.xml", _github.Files.Keys);
        var profile = JsonNode.Parse(_github.Files["profiles/dev.json"])!;
        Assert.Equal(image, profile["appearance"]!["wallpaper"]!["items"]![0]!["relativePath"]!.GetValue<string>());

        _github.Puts.Clear();
        await service.SyncNowAsync();
        Assert.Empty(_github.Puts);

        Write(folders.Office, "configuration.xml", "<Configuration changed=\"1\"/>");
        await service.SyncNowAsync();
        Assert.Equal(["office/configuration.xml", "manifest.json"], _github.Puts);
    }

    [Fact]
    public async Task LockScreenImageIsUploadedAndRewritten()
    {
        var (service, folders) = Machine("a");
        Write(folders.Profiles, "dev.json", """{"schemaVersion":3,"appearance":{"lockScreen":{"image":{"relativePath":"dev.assets/b.png"}}}}""");
        Write(folders.Profiles, "dev.assets/b.png", "lock");

        Assert.True((await service.SyncNowAsync()).IsSuccess);

        var image = $"wallpapers/{SyncHashing.Sha256(Encoding.UTF8.GetBytes("lock"))}.png";
        Assert.Contains(image, _github.Files.Keys);
        var profile = JsonNode.Parse(_github.Files["profiles/dev.json"])!;
        Assert.Equal(image, profile["appearance"]!["lockScreen"]!["image"]!["relativePath"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("""{"schemaVersion":2,"wallpaper":{"items":[{"relativePath":"dev.assets/a.png"}]}}""")]
    [InlineData("""{"schemaVersion":4,"outroLugar":"dev.assets/a.png"}""")]
    [InlineData("[]")]
    public async Task UnrecognizedProfileNeverDeletesRemoteImages(string unrecognized)
    {
        var (service, folders) = Machine("a");
        Write(folders.Profiles, "dev.json", WithImage);
        Write(folders.Profiles, "dev.assets/a.png", "image");
        await service.SyncNowAsync();

        Write(folders.Profiles, "dev.json", unrecognized);
        Assert.True((await service.SyncNowAsync()).IsSuccess);

        Assert.Empty(_github.Deletes);
    }

    [Fact]
    public async Task PullAllRestoresAFormattedPcWithoutUploading()
    {
        var (first, a) = Machine("a");
        Write(a.Profiles, "dev.json", WithImage);
        Write(a.Profiles, "dev.assets/a.png", "image");
        Write(a.Collections, "tools.json", "[]");
        await first.SyncNowAsync();
        _github.Puts.Clear();

        var (second, b) = Machine("b");
        var changed = false;
        second.LocalFilesChanged += () => changed = true;
        Assert.True((await second.PullAllAsync()).IsSuccess);

        Assert.True(changed);
        Assert.Empty(_github.Puts);
        Assert.Equal("[]", File.ReadAllText(Path.Combine(b.Collections, "tools.json")));
        Assert.Single(Directory.GetFiles(Path.Combine(b.Profiles, "wallpapers")));
        await second.SyncNowAsync();
        Assert.Empty(_github.Puts);
        Assert.Empty(_github.Deletes);
    }

    [Fact]
    public async Task DeletionPropagatesAndOtherPcKeepsACopy()
    {
        var (first, a) = Machine("a");
        Write(a.Collections, "tools.json", "[]");
        await first.SyncNowAsync();
        var (second, b) = Machine("b");
        await second.SyncNowAsync();

        File.Delete(Path.Combine(a.Collections, "tools.json"));
        await first.SyncNowAsync();
        await second.SyncNowAsync();

        Assert.Equal(["collections/tools.json"], _github.Deletes);
        Assert.False(File.Exists(Path.Combine(b.Collections, "tools.json")));
        Assert.Single(Directory.GetFiles(Path.Combine(b.State, "conflicts"), "tools.json", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task ConflictTakesRemoteAndPreservesLocal()
    {
        var (first, a) = Machine("a");
        Write(a.Collections, "tools.json", "remote");
        await first.SyncNowAsync();
        var (second, b) = Machine("b");
        Write(b.Collections, "tools.json", "local");

        await second.SyncNowAsync();

        Assert.Equal("remote", File.ReadAllText(Path.Combine(b.Collections, "tools.json")));
        var kept = Assert.Single(Directory.GetFiles(Path.Combine(b.State, "conflicts"), "tools.json", SearchOption.AllDirectories));
        Assert.Equal("local", File.ReadAllText(kept));
    }

    [Fact]
    public async Task OfflineStaysPendingAndRetries()
    {
        var (service, folders) = Machine("a");
        Write(folders.Collections, "tools.json", "[]");
        _github.Offline = true;

        await service.SyncNowAsync();
        Assert.Equal(CloudSyncState.PendingOffline, service.State);

        _github.Offline = false;
        await service.SyncNowAsync();
        Assert.Equal(CloudSyncState.Synced, service.State);
        Assert.Contains("collections/tools.json", _github.Files.Keys);
    }

    [Fact]
    public async Task DebounceGroupsChangesIntoOnePass()
    {
        var gate = new TaskCompletionSource();
        var (service, folders) = Machine("a", (_, token) => gate.Task.WaitAsync(token));
        var passes = 0;
        service.StateChanged += () => passes += service.State == CloudSyncState.Syncing ? 1 : 0;
        Write(folders.Collections, "tools.json", "[]");

        service.NotifyChanged();
        service.NotifyChanged();
        service.NotifyChanged();
        gate.SetResult();
        await service.Pending;

        Assert.Equal(1, passes);
        Assert.Equal(CloudSyncState.Synced, service.State);
    }

    [Fact]
    public async Task SignedOutIsDisabledAndSendsNothing()
    {
        _auth.SignedIn = false;
        var (service, folders) = Machine("a");
        Write(folders.Collections, "tools.json", "[]");

        await service.SyncNowAsync();

        Assert.Equal(CloudSyncState.Disabled, service.State);
        Assert.False(_github.Exists);
    }
}
