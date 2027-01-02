using System.Text;
using Avalonia;
using WinProvision.Gui.Shared.Models;
using WinProvision.Gui.Shared.ViewModels;
using WinProvision.Gui.Shell;
using Xunit;

namespace WinProvision.Gui.Tests;

/// <summary>Troca o <c>UiLayoutStore.Current</c> global: não pode rodar junto de testes que criam páginas de pacotes.</summary>
[CollectionDefinition("UiLayoutStore", DisableParallelization = true)]
public sealed class UiLayoutStoreCollectionDefinition;

/// <summary>BLOCO-377: persistência atômica de layout (NativeAOT), contenção de janela e integração com PackagesPageViewModel.</summary>
[Collection("UiLayoutStore")]
public sealed class UiLayoutStoreTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _layoutPath;

    public UiLayoutStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "WinProvision.UiLayoutTests." + Guid.NewGuid().ToString("N"));
        _layoutPath = Path.Combine(_tempDir, "ui-layout.json");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public void PersistsWindowAndMultiplePagesAcrossInstancesWithoutBomOrTempFile()
    {
        var writer = new UiLayoutStore(_layoutPath);
        writer.SaveWindow(new WindowLayoutData
        {
            Width = 1320,
            Height = 840,
            X = 120,
            Y = 80,
            IsMaximized = true,
        });
        writer.SavePage("Discover", new PageLayoutData
        {
            HiddenColumns = ["Version", "Source"],
            SortFieldIndex = 2,
            SortAscending = false,
            ViewMode = (int)PackageViewMode.Grid,
            FilterPaneWidth = 280,
        });
        writer.SavePage("Installed", new PageLayoutData
        {
            HiddenColumns = ["Id"],
            SortFieldIndex = 4,
            SortAscending = true,
            ViewMode = (int)PackageViewMode.Icons,
            FilterPaneWidth = 200,
        });

        Assert.True(File.Exists(_layoutPath));
        Assert.False(File.Exists(_layoutPath + ".tmp"));

        var bytes = File.ReadAllBytes(_layoutPath);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);

        var reader = new UiLayoutStore(_layoutPath);
        var window = reader.GetWindow();
        Assert.NotNull(window);
        Assert.Equal(1320, window.Width);
        Assert.Equal(840, window.Height);
        Assert.Equal(120, window.X);
        Assert.Equal(80, window.Y);
        Assert.True(window.IsMaximized);

        var discover = reader.GetPage("discover");
        Assert.NotNull(discover);
        Assert.Equal(["Version", "Source"], discover.HiddenColumns);
        Assert.Equal(2, discover.SortFieldIndex);
        Assert.False(discover.SortAscending);
        Assert.Equal((int)PackageViewMode.Grid, discover.ViewMode);
        Assert.Equal(280, discover.FilterPaneWidth);

        var installed = reader.GetPage("INSTALLED");
        Assert.NotNull(installed);
        Assert.Equal(["Id"], installed.HiddenColumns);
        Assert.Equal(4, installed.SortFieldIndex);
        Assert.True(installed.SortAscending);
        Assert.Equal((int)PackageViewMode.Icons, installed.ViewMode);
        Assert.Equal(200, installed.FilterPaneWidth);
    }

    [Fact]
    public void MissingOrCorruptedFileDoesNotThrowAndReturnsNullEntries()
    {
        var missing = new UiLayoutStore(_layoutPath);
        Assert.Null(missing.GetWindow());
        Assert.Null(missing.GetPage("Discover"));

        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(_layoutPath, "{ invalido !!!", new UTF8Encoding(false));

        var corrupted = new UiLayoutStore(_layoutPath);
        Assert.Null(corrupted.GetWindow());
        Assert.Null(corrupted.GetPage("Discover"));
    }

    [Fact]
    public void ClampToWorkAreasReturnsDefaultsWhenSavedIsNull()
    {
        var result = WindowPlacementMath.ClampToWorkAreas(
            saved: null,
            workAreas: [new PixelRect(0, 0, 1920, 1040)]);

        Assert.Equal(1450, result.Width);
        Assert.Equal(900, result.Height);
        Assert.Null(result.Position);
        Assert.False(result.IsMaximized);
    }

    [Fact]
    public void ClampToWorkAreasKeepsValidPositionAndMaximizedFlag()
    {
        var result = WindowPlacementMath.ClampToWorkAreas(
            new WindowLayoutData { Width = 1280, Height = 720, X = 200, Y = 100, IsMaximized = true },
            [new PixelRect(0, 0, 1920, 1040)]);

        Assert.Equal(1280, result.Width);
        Assert.Equal(720, result.Height);
        Assert.Equal(new PixelPoint(200, 100), result.Position);
        Assert.True(result.IsMaximized);
    }

    [Fact]
    public void ClampToWorkAreasClearsPositionWhenMonitorIsDisconnected()
    {
        var result = WindowPlacementMath.ClampToWorkAreas(
            new WindowLayoutData { Width = 1200, Height = 800, X = 2500, Y = 100 },
            [new PixelRect(0, 0, 1920, 1040)]);

        Assert.Equal(1200, result.Width);
        Assert.Equal(800, result.Height);
        Assert.Null(result.Position);
    }

    [Fact]
    public void ClampToWorkAreasEnforcesMinimumSizeAndFitsWithinMonitor()
    {
        var tooSmall = WindowPlacementMath.ClampToWorkAreas(
            new WindowLayoutData { Width = 300, Height = 200, X = 50, Y = 50 },
            [new PixelRect(0, 0, 1920, 1040)],
            minWidth: 800,
            minHeight: 560);

        Assert.Equal(800, tooSmall.Width);
        Assert.Equal(560, tooSmall.Height);
        Assert.Equal(new PixelPoint(50, 50), tooSmall.Position);

        var tooLarge = WindowPlacementMath.ClampToWorkAreas(
            new WindowLayoutData { Width = 3000, Height = 2000, X = 0, Y = 0 },
            [new PixelRect(0, 0, 1366, 728)],
            minWidth: 800,
            minHeight: 560);

        Assert.Equal(1366, tooLarge.Width);
        Assert.Equal(728, tooLarge.Height);
        Assert.Equal(new PixelPoint(0, 0), tooLarge.Position);
    }

    [Fact]
    public void PackagesPageViewModelPersistsAndRestoresLayoutSettings()
    {
        var previous = UiLayoutStore.Current;
        var pageName = "Tests.LayoutPage." + Guid.NewGuid().ToString("N");

        try
        {
            UiLayoutStore.Current = new UiLayoutStore(_layoutPath);

            var data = new PackagesPageData
            {
                PageName = pageName,
                PageTitle = "Layout Test",
                IconName = "icon:action.search",
                RoleIsUpdateLike = true,
            };

            using (var vm = new PackagesPageViewModel(data))
            {
                vm.SetColumnVisible(PackagesPageViewModel.VersionColumn, false);
                vm.SetColumnVisible(PackagesPageViewModel.SourceColumn, false);
                vm.SetColumnVisible(PackagesPageViewModel.IdColumn, false);
                Assert.False(vm.InstallerHostColumnVisible);
                vm.SetColumnVisible(PackagesPageViewModel.InstallerHostColumn, true);
                vm.SetColumnVisible(PackagesPageViewModel.DownloadSizeColumn, true);
                vm.SetColumnVisible(PackagesPageViewModel.ReleaseDateColumn, true);
                Assert.True(vm.DownloadSizeColumnVisible);
                vm.SetColumnVisible(PackagesPageViewModel.DownloadSizeColumn, false);
                vm.SortFieldIndex = 2;
                vm.SortAscending = false;
                vm.ViewMode = PackageViewMode.Grid;
                vm.TrackedFilterPaneWidth = 310;
            }

            // Nova instância do store lendo do disco para validar persistência ponta a ponta.
            UiLayoutStore.Current = new UiLayoutStore(_layoutPath);

            using (var restored = new PackagesPageViewModel(data))
            {
                Assert.True(restored.NameColumnVisible);
                Assert.False(restored.VersionColumnVisible);
                Assert.False(restored.SourceColumnVisible);
                Assert.False(restored.IdColumnVisible);
                Assert.True(restored.InstallerHostColumnVisible);
                Assert.True(restored.ReleaseDateColumnVisible);
                Assert.False(restored.DownloadSizeColumnVisible);
                Assert.Equal(2, restored.SortFieldIndex);
                Assert.False(restored.SortAscending);
                Assert.Equal(PackageViewMode.Grid, restored.ViewMode);
                Assert.True(restored.IsGridViewMode);
                Assert.Equal(310, restored.TrackedFilterPaneWidth);
            }
        }
        finally
        {
            UiLayoutStore.Current = previous;
        }
    }

    [Fact]
    public void LegacyProvisioningTargetWithoutVersionPinnedFollowsLatestInsteadOf25H2()
    {
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(_layoutPath, """
        {
          "SchemaVersion": 1,
          "ProvisioningTarget": {
            "OsFamily": "win11",
            "Version": "25H2",
            "Edition": "enterprise",
            "Architecture": "x64"
          }
        }
        """, new UTF8Encoding(false));

        var store = new UiLayoutStore(_layoutPath);
        var saved = store.GetProvisioningTarget();

        Assert.NotNull(saved);
        Assert.False(saved.VersionPinned);
        Assert.Null(saved.Version);
        Assert.Equal("enterprise", saved.Edition);
    }
}
