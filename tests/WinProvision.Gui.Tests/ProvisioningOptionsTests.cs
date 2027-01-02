using System.Net;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Sync;
using WinProvision.Gui.Features.Provisioning;
using WinProvision.Providers.Provisioning.Profile;
using Xunit;

namespace WinProvision.Gui.Tests;

public sealed class ProvisioningOptionsTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("wp-options-ui-").FullName;
    private readonly Server _server = new();
    private readonly FakeSync _sync = new();

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private ProvisioningViewModel Create() => new(
        (_, _, _) => throw new NotSupportedException(), new GitHubProfileClient(new HttpClient(), null!), _directory, sync: _sync,
        wallpapers: new OemWallpaperCache(new HttpClient(_server), Path.Combine(_directory, "cache")));

    [Fact]
    public async Task ChoosingAnOemWallpaperStoresItByHashNotifiesSyncAndUpdatesThePreview()
    {
        var vm = Create();

        await vm.SelectOemWallpaperAsync(OemWallpaperCatalog.All[0]);

        var item = Assert.Single(vm.SelectedProfile.Profile.Appearance.Wallpaper!.Items);
        Assert.Equal($"wallpapers/{item.Sha256}.jpg", item.RelativePath);
        Assert.Equal(Path.GetFullPath(item.RelativePath!, _directory), vm.PreviewImagePath);
        Assert.True(_sync.Changes > 0);
        Assert.True(vm.Gallery[0].IsSelected);

        // Reaberto e sem rede, o perfil continua com a imagem.
        _server.Offline = true;
        var reopened = Create();
        Assert.NotNull(reopened.PreviewImagePath);
    }

    [Fact]
    public async Task GalleryFollowsTheTargetWindowsAndSwapsToItsDefaultWallpaper()
    {
        var vm = Create();
        _server.Unique = true;
        await vm.SelectOemWallpaperAsync(OemWallpaperCatalog.Windows11[1]);
        Assert.Equal(OemWallpaperCatalog.Windows11, vm.Gallery.Select(tile => tile.Wallpaper));

        vm.IsWindows10Target = true;
        await vm.PendingWallpaperSwap;

        Assert.Equal(OemWallpaperCatalog.Windows10, vm.Gallery.Select(tile => tile.Wallpaper));
        var item = Assert.Single(vm.SelectedProfile.Profile.Appearance.Wallpaper!.Items);
        Assert.Equal(OemWallpaperCatalog.Default(windows10: true).FileName, item.FileName);
        Assert.True(vm.Gallery[1].IsSelected);

        vm.IsWindows10Target = false;
        await vm.PendingWallpaperSwap;

        item = Assert.Single(vm.SelectedProfile.Profile.Appearance.Wallpaper!.Items);
        Assert.Equal(OemWallpaperCatalog.Default(windows10: false).FileName, item.FileName);
    }

    [Fact]
    public async Task SwitchingWindowsKeepsTheUsersOwnImage()
    {
        var vm = Create();
        var own = Path.Combine(_directory, "minha.jpg");
        await File.WriteAllBytesAsync(own, [0xFF, 0xD8, 0xFF, 9]);
        vm.AddImageFile(own);
        var chosen = vm.PreviewImagePath;

        vm.IsWindows10Target = true;
        await vm.PendingWallpaperSwap;

        Assert.Equal(chosen, vm.PreviewImagePath);
    }

    [Fact]
    public void TaskbarColorFollowsTheTargetWindows()
    {
        var vm = Create();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        vm.IsWindows10Target = true;

        Assert.Equal("#101010", vm.TaskbarColor);
        Assert.Contains(nameof(vm.TaskbarColor), changed);
    }

    [Fact]
    public async Task OfflineChoiceKeepsTheProfileUntouched()
    {
        _server.Offline = true;
        var vm = Create();

        await vm.SelectOemWallpaperAsync(OemWallpaperCatalog.All[1]);

        Assert.Null(vm.SelectedProfile.Profile.Appearance.Wallpaper);
        Assert.Equal(0, _sync.Changes);
        Assert.NotEmpty(vm.StatusMessage!);
    }

    [Fact]
    public void TaskbarChoicesUpdateThePreviewAndSurviveReopening()
    {
        var vm = Create();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        vm.AlignmentIndex = 1;
        vm.SearchIndex = 2;
        vm.TaskViewIndex = 2;
        vm.SecondsIndex = 1;

        Assert.Equal(Avalonia.Layout.HorizontalAlignment.Left, vm.TaskbarAlignmentPreview);
        Assert.True(vm.IsSearchIcon);
        Assert.False(vm.ShowPreviewTaskView);
        Assert.Equal("12:00:00", vm.ClockText);
        Assert.Contains(nameof(vm.TaskbarAlignmentPreview), changed);
        Assert.Equal(TaskbarSearch.Icon, Create().SelectedProfile.Profile.Appearance.Taskbar!.Search);

        vm.AlignmentIndex = vm.SearchIndex = vm.TaskViewIndex = vm.SecondsIndex = 0;
        Assert.Null(vm.SelectedProfile.Profile.Appearance.Taskbar);
    }

    [Fact]
    public async Task SlideshowAccumulatesOemImagesWithoutDuplicates()
    {
        var vm = Create();
        vm.IsSlideshow = true;
        _server.Unique = true;

        await vm.SelectOemWallpaperAsync(OemWallpaperCatalog.All[0]);
        await vm.SelectOemWallpaperAsync(OemWallpaperCatalog.All[1]);
        await vm.SelectOemWallpaperAsync(OemWallpaperCatalog.All[0]);

        Assert.Equal(2, vm.SelectedProfile.Profile.Appearance.Wallpaper!.Items.Count);
        Assert.True(vm.Gallery[0].IsSelected);
        Assert.False(vm.Gallery[1].IsSelected);
    }

    private sealed class Server : HttpMessageHandler
    {
        public bool Offline { get; set; }

        /// <summary>Um conteúdo diferente por endereço, para hashes diferentes.</summary>
        public bool Unique { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Offline
                ? throw new HttpRequestException("offline")
                : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([0xFF, 0xD8, 0xFF, Unique ? (byte)request.RequestUri!.AbsolutePath.Length : (byte)1]) });
    }

    private sealed class FakeSync : ICloudSyncService
    {
        public int Changes { get; private set; }
        public CloudSyncState State => CloudSyncState.Disabled;
        public event Action? StateChanged { add { } remove { } }
        public event Action? LocalFilesChanged { add { } remove { } }
        public void NotifyChanged() => Changes++;
        public Task<OperationResult> SyncNowAsync(CancellationToken cancellationToken = default) => Task.FromResult(OperationResult.Ok());
        public Task<OperationResult> PullAllAsync(CancellationToken cancellationToken = default) => Task.FromResult(OperationResult.Ok());
    }
}
