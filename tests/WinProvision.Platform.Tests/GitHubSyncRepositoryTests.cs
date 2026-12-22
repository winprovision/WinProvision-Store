using System.Text;
using WinProvision.Contracts.Operations;
using WinProvision.Platform.CloudSync;
using Xunit;

namespace WinProvision.Platform.Tests;

public sealed class GitHubSyncRepositoryTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("wp-sync-").FullName;
    private readonly FakeGitHubRepo _github = new();
    private readonly GitHubSyncRepository _repo;

    public GitHubSyncRepositoryTests() => _repo = new(new HttpClient(_github), new FakeSyncAuth());

    public void Dispose()
    {
        _github.Dispose();
        Directory.Delete(_temp, recursive: true);
    }

    [Fact]
    public async Task CreatesPrivateRepositoryOnFirstUse()
    {
        Assert.True((await _repo.EnsureRepositoryAsync()).IsSuccess);
        Assert.Contains("\"private\":true", _github.CreateBody, StringComparison.Ordinal);
        Assert.Contains("\"auto_init\":true", _github.CreateBody, StringComparison.Ordinal);
        Assert.Null((await _repo.GetManifestAsync()).Value!.Sha);
    }

    [Fact]
    public async Task RefusesPublicRepository()
    {
        _github.Exists = true;
        _github.Private = false;
        Assert.False((await _repo.EnsureRepositoryAsync()).IsSuccess);
    }

    [Fact]
    public async Task UploadsDownloadsAndValidatesHash()
    {
        await _repo.EnsureRepositoryAsync();
        var source = Path.Combine(_temp, "a.json");
        var content = Encoding.UTF8.GetBytes(new string('x', 200_000));
        await File.WriteAllBytesAsync(source, content);

        Assert.True((await _repo.UploadFileAsync("profiles/a.json", source)).IsSuccess);
        Assert.Equal(content, _github.Files["profiles/a.json"]);

        var target = Path.Combine(_temp, "b.json");
        var bad = await _repo.DownloadFileAsync("profiles/a.json", target, new string('0', 64));
        Assert.Equal(OperationErrorCode.HashMismatch, bad.ErrorCode);
        Assert.False(File.Exists(target));
        Assert.True((await _repo.DownloadFileAsync("profiles/a.json", target, SyncHashing.Sha256(content))).IsSuccess);
        Assert.Equal(content, await File.ReadAllBytesAsync(target));
    }

    [Fact]
    public async Task StaleShaIsAConflict()
    {
        await _repo.EnsureRepositoryAsync();
        Assert.True((await _repo.PutManifestAsync(SyncManifest.Empty, null)).IsSuccess);

        var conflict = await _repo.PutManifestAsync(SyncManifest.Empty, "stale");

        Assert.True(GitHubSyncRepository.IsConflict(conflict));
    }

    [Fact]
    public async Task OfflineIsTransient()
    {
        _github.Offline = true;
        Assert.Equal(OperationErrorCode.NetworkUnavailable, (await _repo.EnsureRepositoryAsync()).ErrorCode);
    }
}
