// Porte adaptado de UniGetUI.Avalonia.Views.MainWindow — Copyright (c) 2025 Martí Climent — MIT License.
// Origem: https://github.com/Devolutions/UniGetUI. Ver THIRD-PARTY-NOTICES.md (BLOCO-31).
// Mantém apenas o comportamento de janela do Windows (arrastar, minimizar, maximizar, fechar) e
// trata os cliques do painel de operações. O restante do code-behind do UniGetUI
// depende de serviços do UniGetUI.Core e não é portado nesta etapa.
using WinProvision.Platform.Localization;
using System.Diagnostics;
using WinProvision.Gui.Shared.Dialogs;
using WinProvision.Orchestration;
using WinProvision.Core.Storage;
using WinProvision.Gui.Shared.Models;
using WinProvision.Gui.Features.Manual;
using System.IO;
using WinProvision.Gui.Features.Account;
using Avalonia.Platform.Storage;
using WinProvision.Gui.Features.Extensions.AgentSkills;
using WinProvision.Gui.Features.Extensions.Drivers;
using WinProvision.Gui.Features.Extensions.Git;
using WinProvision.Gui.Features.Extensions.Updates;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using WinProvision.Gui.Shared.Extensions;
using WinProvision.Gui.Shared;
using Avalonia.VisualTree;
using WinProvision.Gui.Features.History;
using WinProvision.Gui.Features.Bundles;
using WinProvision.Gui.Features.Discover;
using WinProvision.Gui.Features.Installed;
using WinProvision.Gui.Features.Lan;
using WinProvision.Gui.Features.Logs;
using WinProvision.Gui.Features.More;
using WinProvision.Gui.Features.Office;
using WinProvision.Gui.Features.Unattend;
using WinProvision.Gui.Shared.Controls;
using WinProvision.Gui.Features.Managers;
using WinProvision.Gui.Features.AppModule;
using WinProvision.Gui.Features.Provisioning;
using WinProvision.Gui.Features.Settings;
using WinProvision.Gui.Features.Updates;
using WinProvision.Gui.Features.WinPe;

namespace WinProvision.Gui.Shell;

public partial class MainWindow : Window
{
    public MainWindow(
        DiscoverSoftwarePage discoverPage,
        UpdatesSoftwarePage updatesPage,
        InstalledSoftwarePage installedPage,
        BundlesSoftwarePage bundlesPage,
        ProvisioningPageView provisioningPage,
        ManagersView managersPage,
        LanView lanPage,
        LogsView logsPage,
        SettingsView settingsPage,
        HistoryView historyPage,
        WindowsUpdatesView windowsUpdatePage,
        DriversView driversPage,
        GitRepositoriesView gitRepositoriesPage,
        AgentSkillsView agentSkillsPage,
        MoreView morePage,
        OfficeView officePage,
        AccountView accountPage,
        WinPeView winPePage,
        AppPageView appPage)
    {
        InitializeComponent();
        Taskbar.TaskbarProgressPresenter.Attach(this);
        DataContextChanged += (_, _) =>
        {
            RegisterSearch();
            WireActivePage();
            WirePowerAfterQueue();
        };
        _pageHosts = new Dictionary<string, (ContentControl Host, Control Page)>(StringComparer.Ordinal)
        {
            [NavKeys.Discover] = (DiscoverPageHost, discoverPage),
            [NavKeys.Updates] = (UpdatesPageHost, updatesPage),
            [NavKeys.Installed] = (InstalledPageHost, installedPage),
            [NavKeys.Bundles] = (BundlesPageHost, bundlesPage),
            [NavKeys.WinPe] = (WinPePageHost, winPePage),
            [NavKeys.Unattend] = (UnattendPageHost, provisioningPage),
            [NavKeys.App] = (AppPageHost, appPage),
            [NavKeys.Managers] = (ManagersPageHost, managersPage),
            [NavKeys.Lan] = (LanPageHost, lanPage),
            [NavKeys.Logs] = (LogsPageHost, logsPage),
            [NavKeys.WindowsUpdate] = (WindowsUpdatePageHost, windowsUpdatePage),
            [NavKeys.Drivers] = (DriversPageHost, driversPage),
            [NavKeys.GitRepositories] = (GitRepositoriesPageHost, gitRepositoriesPage),
            [NavKeys.AgentSkills] = (AgentSkillsPageHost, agentSkillsPage),
            [NavKeys.Settings] = (SettingsPageHost, settingsPage),
            [NavKeys.More] = (MorePageHost, morePage),
            [NavKeys.Office] = (OfficePageHost, officePage),
            [NavKeys.Account] = (AccountPageHost, accountPage),
            [NavKeys.History] = (HistoryPageHost, historyPage),
        };

        // Busca por página: cada uma entrega a sua; a caixa da barra de título é uma só.
        _searchPages =
        [
            (NavKeys.Discover, discoverPage),
            (NavKeys.Updates, updatesPage),
            (NavKeys.Installed, installedPage),
            (NavKeys.Bundles, bundlesPage),
            (NavKeys.Office, officePage.Model.Search),
            (NavKeys.History, historyPage.Search),
            (NavKeys.Logs, logsPage.Search),
            (NavKeys.Managers, managersPage.Search),
            (NavKeys.Settings, settingsPage.Search),
            (NavKeys.WindowsUpdate, SearchOf(windowsUpdatePage)),
            (NavKeys.Drivers, SearchOf(driversPage)),
            (NavKeys.GitRepositories, SearchOf(gitRepositoriesPage)),
            (NavKeys.AgentSkills, SearchOf(agentSkillsPage)),
            (NavKeys.Lan, SearchOf(lanPage)),
            (NavKeys.Unattend, SearchOf(provisioningPage)),
            (NavKeys.More, morePage.Search),
        ];
        foreach (var page in new AbstractPackagesPage[] { discoverPage, updatesPage, installedPage, bundlesPage })
            page.SearchFocusRequested += FocusSearchBox;

        this.GetObservable(BoundsProperty).SubscribeTo(bounds =>
        {
            if (bounds.Width > 0 && DataContext is MainWindowViewModel viewModel)
                viewModel.WindowWidth = bounds.Width;

            if (_placementRestored && WindowState == WindowState.Normal && bounds.Width > 0 && bounds.Height > 0)
            {
                _lastNormalWidth = bounds.Width;
                _lastNormalHeight = bounds.Height;
            }
        });
        PositionChanged += (_, e) =>
        {
            if (_placementRestored && WindowState == WindowState.Normal)
                _lastNormalPosition = e.Point;
        };
        Opened += (_, _) => RestoreWindowPlacement();
        Closing += (_, e) =>
        {
            if (!e.Cancel)
            {
                CancelPowerCountdown();
                SaveWindowPlacement();
            }
        };
        TitleBarGrid.GetObservable(BoundsProperty).SubscribeTo(_ => LayoutTitleBarSearch());
        BackButton.GetObservable(IsVisibleProperty).SubscribeTo(_ => LayoutTitleBarSearch());
        AddHandler(KeyDownEvent, Window_KeyDown, RoutingStrategies.Tunnel);

        var discover = discoverPage.ViewModel;
        discover.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(discover.IsLoading) && DataContext is MainWindowViewModel viewModel)
                viewModel.Item(NavKeys.Discover).IsLoading = discover.IsLoading;
        };

        RestoreWindowPlacement();
    }

    private double _lastNormalWidth;
    private double _lastNormalHeight;
    private PixelPoint? _lastNormalPosition;
    private bool _placementRestored;

    private void RestoreWindowPlacement()
    {
        if (_placementRestored)
            return;

        IReadOnlyList<PixelRect> workAreas = Screens?.All is { Count: > 0 } screens
            ? screens.Select(s => s.WorkingArea).ToList()
            : [];
        var result = WindowPlacementMath.ClampToWorkAreas(
            UiLayoutStore.Current?.GetWindow(),
            workAreas,
            defaultWidth: 1450,
            defaultHeight: 900,
            minWidth: 800,
            minHeight: 560);

        Width = result.Width;
        Height = result.Height;
        if (result.Position is { } pos)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = pos;
        }

        if (result.IsMaximized)
            WindowState = WindowState.Maximized;

        _lastNormalWidth = Width;
        _lastNormalHeight = Height;
        _lastNormalPosition = result.Position;
        _placementRestored = true;
    }

    private void SaveWindowPlacement()
    {
        if (!_placementRestored)
            return;

        UiLayoutStore.Current?.SaveWindow(new WindowLayoutData
        {
            Width = _lastNormalWidth > 0 ? _lastNormalWidth : Width,
            Height = _lastNormalHeight > 0 ? _lastNormalHeight : Height,
            X = _lastNormalPosition?.X,
            Y = _lastNormalPosition?.Y,
            IsMaximized = WindowState == WindowState.Maximized,
        });
    }

    private static ISearchBoxPage SearchOf(Control page) => ((ExtensionPageViewModelBase)page.DataContext!).Search;

    private readonly (string Key, ISearchBoxPage Page)[] _searchPages;
    private readonly Dictionary<string, (ContentControl Host, Control Page)> _pageHosts;
    private MainWindowViewModel? _searchHost;
    private MainWindowViewModel? _navHost;
    private MainWindowViewModel? _powerHost;
    private CancellationTokenSource? _powerCountdownCts;
    private string? _activePageKey;

    private void WirePowerAfterQueue()
    {
        if (DataContext is not MainWindowViewModel viewModel || ReferenceEquals(viewModel, _powerHost))
            return;

        _powerHost = viewModel;
        viewModel.PowerAfterQueue.CountdownCancelled += OnPowerCountdownCancelled;
        viewModel.PowerAfterQueue.TriggerRequested += OnPowerTriggerRequested;
    }

    private void OnPowerCountdownCancelled()
    {
        if (Dispatcher.UIThread.CheckAccess())
            CancelPowerCountdown();
        else
            Dispatcher.UIThread.Post(CancelPowerCountdown);
    }

    private void CancelPowerCountdown()
    {
        var cts = _powerCountdownCts;
        if (cts is null)
            return;

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void OnPowerTriggerRequested(PostQueuePowerAction action)
    {
        Dispatcher.UIThread.Post(async () =>
        {
            var previous = _powerCountdownCts;
            var cts = new CancellationTokenSource();
            _powerCountdownCts = cts;
            try
            {
                previous?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            try
            {
                var confirmed = await PowerActionCountdownDialog.ShowAsync(this, action, cts.Token);
                if (!confirmed || cts.IsCancellationRequested)
                    return;

                var args = action == PostQueuePowerAction.Shutdown ? "/s /t 0" : "/r /t 0";
                using var process = Process.Start(new ProcessStartInfo(
                    Path.Combine(Environment.SystemDirectory, "shutdown.exe"), args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                });
            }
            finally
            {
                if (ReferenceEquals(_powerCountdownCts, cts))
                    _powerCountdownCts = null;
                cts.Dispose();
            }
        });
    }

    private void WireActivePage()
    {
        if (DataContext is not MainWindowViewModel viewModel || ReferenceEquals(viewModel, _navHost))
            return;

        _navHost = viewModel;
        MountActivePage(viewModel.SelectedNav.Key);
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainWindowViewModel.SelectedNav))
                MountActivePage(viewModel.SelectedNav.Key);
        };
    }

    private void MountActivePage(string key)
    {
        if (key == _activePageKey)
            return;

        if (_activePageKey is { } previous && _pageHosts.TryGetValue(previous, out var oldEntry))
        {
            oldEntry.Host.Content = null;
            if (previous == NavKeys.Unattend)
                CanvasAssetCache.Shared.ClearBitmaps();
        }

        _activePageKey = key;
        if (_pageHosts.TryGetValue(key, out var nextEntry))
            nextEntry.Host.Content = nextEntry.Page;
    }

    private void RegisterSearch()
    {
        if (DataContext is not MainWindowViewModel viewModel || ReferenceEquals(_searchHost, viewModel))
            return;

        _searchHost = viewModel;
        foreach (var (key, page) in _searchPages)
            viewModel.RegisterSearchPage(key, page);
    }

    private void FocusSearchBox()
    {
        GlobalSearchBox.Focus();
        GlobalSearchBox.CaretIndex = GlobalSearchBox.Text?.Length ?? 0;
    }

    private const double SearchTextWidth = 320;
    private const double SearchButtonWidth = 38;
    private const double SearchCentreOffset = 40;
    private const double SearchMinWidth = 120;

    // Porte de SetupTitleBarSearchLayout: centraliza a busca e a encolhe antes de invadir o título.
    private void LayoutTitleBarSearch()
    {
        var width = TitleBarGrid.Bounds.Width;
        if (width <= 0)
            return;

        const double chrome = SearchButtonWidth + 2;
        const double naturalWidth = SearchTextWidth + chrome;
        var gap = HamburgerPanel.Margin.Right;
        var leading = HamburgerPanel.Margin.Left + SidebarToggleButton.Width + HamburgerPanel.Spacing
            + (BackButton.IsVisible ? BackButton.Width + HamburgerPanel.Spacing : 0);
        var trailing = width - WindowButtons.Bounds.Width - gap;

        TitleBarTextBlock.Measure(Size.Infinity);
        var left = Math.Max((width - SearchCentreOffset - naturalWidth) / 2, leading + TitleBarTextBlock.DesiredSize.Width + gap);
        var searchWidth = Math.Clamp(trailing - left, SearchMinWidth, naturalWidth);
        left = Math.Max(0, Math.Min(left, trailing - searchWidth));

        Grid.SetColumn(GlobalSearchContainer, 0);
        Grid.SetColumnSpan(GlobalSearchContainer, 3);
        GlobalSearchContainer.HorizontalAlignment = HorizontalAlignment.Left;
        GlobalSearchContainer.Margin = new Thickness(left, 0, 0, 0);
        GlobalSearchContainer.Width = searchWidth;
        GlobalSearchGrid.ColumnDefinitions[0].Width = new GridLength(searchWidth - chrome);
        TitleBarTextBlock.MaxWidth = Math.Max(0, left - gap - leading);
    }

    private void Window_KeyDown(object? sender, KeyEventArgs e)
    {
        var textInputFocused = FocusManager?.GetFocusedElement() is TextBox;
        var action = GlobalShortcutRouter.Resolve(e.Key, e.KeyModifiers, textInputFocused, _modals.Count > 0);
        if (action == GlobalShortcutAction.None)
            return;

        switch (action)
        {
            case GlobalShortcutAction.FocusSearch:
                GlobalSearchBox.Focus();
                GlobalSearchBox.SelectAll();
                e.Handled = true;
                break;

            case GlobalShortcutAction.ReloadPage:
                if (_activePageKey is not null
                    && _pageHosts.TryGetValue(_activePageKey, out var reloadEntry)
                    && reloadEntry.Page is AbstractPackagesPage reloadPage
                    && !reloadPage.ViewModel.DisableReload)
                {
                    reloadPage.ViewModel.TriggerReload();
                    e.Handled = true;
                }
                break;

            case GlobalShortcutAction.NavigateBack:
                if (DataContext is MainWindowViewModel { CanGoBack: true } backVm)
                {
                    backVm.NavigateBackCommand.Execute(null);
                    e.Handled = true;
                }
                break;

            case GlobalShortcutAction.OpenSettings:
                if (DataContext is MainWindowViewModel settingsVm)
                {
                    settingsVm.Navigate(NavKeys.Settings);
                    e.Handled = true;
                }
                break;

            case GlobalShortcutAction.NavigateDiscover:
                e.Handled = TryNavigate(NavKeys.Discover);
                break;

            case GlobalShortcutAction.NavigateUpdates:
                e.Handled = TryNavigate(NavKeys.Updates);
                break;

            case GlobalShortcutAction.NavigateInstalled:
                e.Handled = TryNavigate(NavKeys.Installed);
                break;

            case GlobalShortcutAction.NavigateBundles:
                e.Handled = TryNavigate(NavKeys.Bundles);
                break;

            case GlobalShortcutAction.NavigateUnattend:
                e.Handled = TryNavigate(NavKeys.Unattend);
                break;

            case GlobalShortcutAction.CloseOverlay:
                if (DataContext is MainWindowViewModel overlayVm && overlayVm.IsNavExpanded)
                {
                    overlayVm.IsNavExpanded = false;
                    e.Handled = true;
                }
                else if (_activePageKey is not null
                    && _pageHosts.TryGetValue(_activePageKey, out var overlayEntry)
                    && overlayEntry.Page is AbstractPackagesPage overlayPage
                    && overlayPage.CanToggleDetailsPane
                    && overlayPage.DetailsPane.IsVisible)
                {
                    overlayPage.ToggleDetailsPane();
                    e.Handled = true;
                }
                break;
        }
    }

    private bool TryNavigate(string key)
    {
        if (DataContext is not MainWindowViewModel vm)
            return false;

        if (!vm.NavItems.Any(item => item.Key == key)
            && !vm.FooterNavItems.Any(item => item.Key == key)
            && !vm.MoreNavItems.Any(item => item.Key == key))
            return false;

        vm.Navigate(key);
        return true;
    }

    private void FlyoutDismiss_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel)
            viewModel.IsNavExpanded = false;
    }

    /// <summary>Clique no cartão (fora dos botões) abre a saída da operação.</summary>
    private void OperationCard_Tapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) is not null)
            return;

        if ((sender as Control)?.DataContext is OperationItemViewModel item)
            _ = OperationLogDialog.ShowAsync(this, item.Run);
    }

    private void OperationOutput_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is OperationItemViewModel item)
            _ = OperationLogDialog.ShowAsync(this, item.Run);
    }

    private void OperationMore_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: OperationItemViewModel item } button
            || DataContext is not MainWindowViewModel viewModel)
            return;

        var flyout = new MenuFlyout { Placement = PlacementMode.TopEdgeAlignedRight };
        flyout.Items.Add(OperationMenu.Item(Localizer.T("View output"), "icon:object.log",
            () => _ = OperationLogDialog.ShowAsync(this, item.Run)));
        void Add(string header, string icon, Action action) => flyout.Items.Add(OperationMenu.Item(header, icon, action));

        if (item.IsQueued)
        {
            Add(Localizer.T("Run now"), "icon:action.repeat", () => viewModel.RunNow(item));
            Add(Localizer.T("Run next"), "icon:action.repeat", () => viewModel.RunNext(item));
            Add(Localizer.T("Run last"), "icon:action.undo", () => viewModel.RunLast(item));
        }

        if (!item.IsFinished)
        {
            Add(Localizer.T("Cancel"), "icon:action.dismiss", item.Run.Cancel);
        }
        else if (item.Run.DownloadDirectory is { } directory)
        {
            if (item.IsSucceeded)
                Add(Localizer.T("Open folder"), "icon:object.log", () => _ = Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(directory)));
            else
                Add(Localizer.T("Try again"), "icon:action.repeat", () => viewModel.Retry(item, RetryMode.Retry));
            if (item.IsFailed && item.Run.Result is { } failure && OperationDiagnostics.IsHashMismatch(failure))
                Add(Localizer.T("Try without hash check"), "icon:action.repeat", () => viewModel.Retry(item, RetryMode.SkipHashCheck));
        }
        else if (!item.IsSucceeded && item.Run.Install is not null | item.Run.Uninstall is not null)
        {
            var run = item.Run;
            Add(Localizer.T("Try again"), "icon:action.repeat", () => viewModel.Retry(item, RetryMode.Retry));
            if (run.LockingProcesses.Count > 0)
                Add(Localizer.T("Close programs and try again"), "icon:action.dismiss",
                    () => viewModel.Retry(item, RetryMode.CloseLockingProcesses));
            Add(Localizer.T("Try as administrator"), "icon:action.repeat",
                () => viewModel.Retry(item, RetryMode.AsAdministrator));
            Add(Localizer.T("Try in interactive mode"), "icon:action.repeat",
                () => viewModel.Retry(item, RetryMode.Interactive));
            if (run.Install is { SkipHashCheck: false } && run.Result is { } result && OperationDiagnostics.IsHashMismatch(result))
                Add(Localizer.T("Try without hash check"), "icon:action.repeat",
                    () => viewModel.Retry(item, RetryMode.SkipHashCheck));
            if (item.IsFailed && viewModel.RetryAfterRestart is { } store)
                Add(store.IsQueued(run.Identity) ? Localizer.T("Don't try after restart") : Localizer.T("Try after restarting the computer"),
                    "icon:action.repeat", () => viewModel.ToggleRetryAfterRestart(item));
        }

        if (item.Run.Action is "install" or "upgrade" or "uninstall")
            AddPackageItems(flyout, viewModel, item.Run);

        flyout.ShowAt(button);
    }

    /// <summary>Itens do pacote no menu do cartão: detalhes, opções, pasta e ignorar atualizações.</summary>
    private void AddPackageItems(MenuFlyout flyout, MainWindowViewModel viewModel, OperationRun run)
    {
        var orchestrator = viewModel.Orchestrator;
        var row = new PackageRow(run.Identity, run.Description.Name, run.Description.VersionBefore ?? "", run.Description.VersionAfter);
        var (role, kind) = run.Action switch
        {
            "upgrade" => (PackageDetailsRole.Update, ManualOperationKind.Update),
            "uninstall" => (PackageDetailsRole.Uninstall, ManualOperationKind.Uninstall),
            _ => (PackageDetailsRole.Install, ManualOperationKind.Install),
        };

        flyout.Items.Add(new Separator());
        flyout.Items.Add(OperationMenu.Item(Localizer.T("Package details"), "icon:object.log",
            () => _ = PackageDetailsDialog.ShowAsync(this, row,
                new PackageDetailsActions(role, ShowInstallOptions: false, RunMainAction: null, LoadDetails: orchestrator.GetDetailsAsync))));
        flyout.Items.Add(OperationMenu.Item(Localizer.T("Installation options"), "icon:object.log",
            () => _ = InstallOptionsDialog.ShowAsync(this, row, proceedLabel: null, kind: kind)));
        flyout.Items.Add(OperationMenu.Item(Localizer.T("Open install location"), "icon:object.log", async () =>
        {
            var folder = await orchestrator.GetInstallLocationAsync(row.Identity, row.Name, row.Version);
            if (folder is null)
                await MessageDialog.ShowAsync(this, row.Name, Localizer.T("Could not find where the package is installed."));
            else
                await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(folder));
        }));

        if (run.Action == "upgrade" && run.State == OperationRunState.Failed && viewModel.IgnoredUpdates is { } ignored)
        {
            flyout.Items.Add(OperationMenu.Item(Localizer.T("Ignore updates for this package"), "icon:action.dismiss", async () =>
            {
                try
                {
                    ignored.Set([new IgnoredUpdate(IgnoredUpdatesStore.KeyFor(row.Identity.ProviderId, row.Identity.Source, row.Id),
                        row.Name, row.Id, row.Identity.Source ?? row.Identity.ProviderId, IgnoredUpdatesStore.AllVersions)]);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    await MessageDialog.ShowAsync(this, row.Name, Localizer.T("Could not save: ") + ex.Message);
                }
            }));
        }
    }

    private async void Restart_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel { PendingReboots: { } store })
            return;

        var names = string.Join("\n", store.Pending.Select(entry => "• " + entry.Name));
        if (await MessageDialog.ShowAsync(this, Localizer.T("Restart the computer?"),
            Localizer.T("These packages only finish after restarting:") + "\n" + names + "\n\n" + Localizer.T("Save your work before continuing."),
            Localizer.T("Restart now")))
        {
            using var process = Process.Start(new ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory, "shutdown.exe"), "/r /t 0") { UseShellExecute = false, CreateNoWindow = true });
        }
    }

    private void GlobalSearchBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;

        SubmitGlobalSearch();
        e.Handled = true;
    }

    private void GlobalSearchButton_Click(object? sender, RoutedEventArgs e) => SubmitGlobalSearch();

    /// <summary>O X limpa o texto da busca global e devolve o foco à caixa.</summary>
    private void GlobalSearchClearButton_Click(object? sender, RoutedEventArgs e)
    {
        GlobalSearchBox.Text = "";
        GlobalSearchBox.Focus();
    }

    /// <summary>Mostra o X só enquanto a busca global tiver texto.</summary>
    private void GlobalSearchBox_TextChanged(object? sender, TextChangedEventArgs e)
    {
        GlobalSearchClearButton.IsVisible = !string.IsNullOrEmpty(GlobalSearchBox.Text);
    }

    private void SubmitGlobalSearch() => (DataContext as MainWindowViewModel)?.SubmitGlobalSearch();

    private void TitleBar_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.ClickCount == 1 && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginMoveDrag(e);
    }

    private void MinimizeButton_Click(object? sender, RoutedEventArgs e)
        => WindowState = WindowState.Minimized;

    private void MaximizeButton_Click(object? sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseButton_Click(object? sender, RoutedEventArgs e)
        => Close();
}
