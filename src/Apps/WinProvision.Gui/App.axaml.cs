// Inicialização inspirada em UniGetUI.Avalonia.App — Copyright (c) 2025 Martí Climent — MIT License.
// Reescrita mínima (sem serviços do UniGetUI.Core). Ver THIRD-PARTY-NOTICES.md (BLOCO-31).
using WinProvision.Providers.WinGet.ComInstaller;
using System.Text;
using System.Diagnostics;
using WinProvision.Providers.Provisioning.Profile;
using WinProvision.Gui.Features.Account;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using WinProvision.Gui.Features.Shortcuts;
using WinProvision.Gui.Features.Notifications;
using WinProvision.Gui.Features.Manual;
using WinProvision.Gui.Features.Bundles;
using WinProvision.Gui.Features.Discover;
using WinProvision.Gui.Features.Extensions.AgentSkills;
using WinProvision.Gui.Features.Extensions.Drivers;
using WinProvision.Gui.Features.Extensions.Git;
using WinProvision.Gui.Features.Extensions.Updates;
using WinProvision.Gui.Features.History;
using WinProvision.Gui.Features.Installed;
using WinProvision.Gui.Features.Lan;
using WinProvision.Gui.Features.Logs;
using WinProvision.Gui.Features.More;
using WinProvision.Gui.Features.Office;
using WinProvision.Gui.Features.Unattend;
using WinProvision.Gui.Shared.Controls;
using WinProvision.Gui.Features.ManagerIntegrity;
using WinProvision.Gui.Features.Managers;
using WinProvision.Gui.Features.Provisioning;
using WinProvision.Gui.Features.Settings;
using WinProvision.Gui.Features.Updates;
using WinProvision.Gui.Features.WinPe;
using WinProvision.Gui.Shared;
using WinProvision.Gui.Shared.Dialogs;
using WinProvision.Gui.Shared.Models;
using WinProvision.Gui.Shared.Styles;
using WinProvision.Gui.Shell;
using WinProvision.Composition;
using WinProvision.Gui.Features.AppModule;
using WinProvision.Contracts.Scheduling;
using WinProvision.Core.Ipc;
using WinProvision.Core.Diagnostics;
using WinProvision.Core.Storage;
using WinProvision.Core.WindowsApi;
using WinProvision.Orchestration;
using WinProvision.Platform.Icons;
using WinProvision.Platform.Leftovers;
using WinProvision.Platform.Localization;

namespace WinProvision.Gui;

public partial class App : Application
{
    private static int _crashDialogOpen;

    private MultiProviderOrchestrator? _orchestrator;
    private BackgroundHost? _background;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    private static LeftoverCleanup CreateLeftoverCleanup(ILeftoverService service, IClassicDesktopStyleApplicationLifetime desktop) => new(
        service,
        (name, items) => Dispatcher.UIThread.InvokeAsync(() => desktop.MainWindow is { } window
            ? LeftoversDialog.ShowAsync(window, name, items)
            : Task.FromResult<IReadOnlyList<Leftover>?>(null)),
        failed => Dispatcher.UIThread.InvokeAsync(() => desktop.MainWindow is { } window
            ? MessageDialog.ShowAsync(window, Localizer.T("Leftovers"),
                string.Join('\n', failed.Select(removal => $"- {removal.Item.Target}: {removal.Error}")))
            : Task.CompletedTask));

    private static async Task AskToDeleteShortcutsAsync(Avalonia.Controls.Window? window, IReadOnlyList<string> created)
    {
        if (window is null)
            return;

        var names = string.Join("\n", created.Select(path => "• " + path));
        if (!await Shared.Dialogs.MessageDialog.ShowAsync(window, Localizer.T("New shortcuts"),
                string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    Localizer.T("The installation created these shortcuts. Delete them? This choice is saved for future installations; to change it, use Manage shortcuts in Package operations.\n{0}"),
                    names),
                Localizer.T("Delete")))
        {
            ShortcutHost.Store?.SetMany(created.Select(path => (path, ShortcutVerdict.Maintain)));
            return;
        }

        var failed = ShortcutWatcher.Delete(created);
        // Excluir vira decisão permanente; Cancelar também: o atalho passa a ser mantido e não é mais perguntado.
        ShortcutHost.Store?.SetMany(created.Select(path => (path, ShortcutVerdict.Delete)));
        if (failed.Count > 0)
            await Shared.Dialogs.MessageDialog.ShowAsync(window, Localizer.T("New shortcuts"),
                Localizer.T("Could not delete:") + "\n" + string.Join("\n", failed));
    }

    private static async Task<IReadOnlyList<ScheduledTaskInfo>> ScheduledTasksAsync(GuiServices services) =>
        (await services.Scheduler.ListAsync(inspectTaskScheduler: false)).Value ?? [];

    private static async Task InitializeLanAsync(LanViewModel model, WinProvision.Contracts.Settings.ISettingsStore settings)
    {
        var enabled = (await settings.LoadAsync()).Value?.Extensions.Lan == true;
        await model.InitializeAsync(enabled);
    }

    /// <summary>Sai de verdade ("Mais" &gt; sair), mesmo com o modo segundo plano ligado.</summary>
    public void Quit() => _background?.Quit();

    public override void OnFrameworkInitializationCompleted()
    {
        Styles.Add(new ScrollBarStyles());
        SmoothWheelScrolling.Enable();

        // Mica (Windows 11) substitui as superfícies sólidas do Styles.Common.axaml.
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            Resources.MergedDictionaries.Add(new WindowsMicaStyles());

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { Args: [CollectionProgressChannel.Argument, var pipeName] } progressOnly)
        {
            progressOnly.MainWindow = CollectionProgressWindow.Open(pipeName);
        }
        else if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { Args: [CollectionProgressChannel.SetupArgument, var setupPipe] } setupOnly)
        {
            setupOnly.MainWindow = Features.Setup.SetupScreenWindow.Open(setupPipe);
        }
        else if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Raiz de composição da GUI (GuiComposition): provedores reais, orquestrador, gestão de motores,
            // provisionamento, LAN e logs. Os provedores só são criados no primeiro uso.
            // Notificações só quando a janela está minimizada ou oculta, como no UniGetUI.
            var startupTimer = Stopwatch.StartNew();
            var appOnScreen = true;
            var services = GuiComposition.Create(
                AppContext.BaseDirectory, () => ManagerPreferencesStore.Get(ProviderIds.WinGet).UsePinget,
                isAppOnScreen: () => Volatile.Read(ref appOnScreen), decorateBackup: BundlesService.AttachSavedOptions,
                preferCom: () => ManagerPreferencesStore.Get(ProviderIds.WinGet).ComApi is { } com
                    ? com != "Disabled"
                    : WinGetComPolicy.IsEnabled());
            // Idioma de exibição (AppSettings.DisplayLanguage) antes de montar as telas. Lido fora da thread de UI para não bloquear.
            var displayLanguage = Task.Run(async () => (await services.Settings.LoadAsync()).Value?.DisplayLanguage).GetAwaiter().GetResult();
            Localizer.Initialize(string.IsNullOrWhiteSpace(displayLanguage) ? Localizer.DefaultLocale : displayLanguage);
            var orchestrator = services.Packages;
            _orchestrator = orchestrator;
            AppLog.Info($"WinProvision {typeof(App).Assembly.GetName().Version} iniciado");
            Dispatcher.UIThread.UnhandledException += (_, args) =>
            {
                var version = typeof(App).Assembly.GetName().Version?.ToString(3);
                string report;
                string? savedPath;
                try
                {
                    report = CrashReportWriter.FormatReport(args.Exception, "Dispatcher.UIThread", version);
                    savedPath = CrashReportWriter.TryWrite(CrashReportWriter.DefaultLogsDirectory, args.Exception, "Dispatcher.UIThread", version);
                    AppLog.Error(args.Exception, "ui");
                }
                catch
                {
                    return;
                }

                if (desktop.MainWindow is not { IsVisible: true } window)
                    return;

                if (Interlocked.Exchange(ref _crashDialogOpen, 1) != 0)
                    return;

                args.Handled = true;
                Dispatcher.UIThread.Post(async () =>
                {
                    try
                    {
                        await CrashReportDialog.ShowAsync(window, report, savedPath);
                    }
                    catch
                    {
                        // Evita loop infinito se o próprio diálogo falhar.
                    }
                    finally
                    {
                        Interlocked.Exchange(ref _crashDialogOpen, 0);
                    }
                });
            };
            orchestrator.IsProviderEnabled = id => !ManagerPreferencesStore.Get(id).Disabled;
            var internet = new WinProvision.Core.Network.InternetConnectivity();
            orchestrator.WaitForInternet = async token =>
            {
                if (InterfacePreferences.Current.WaitForInternet)
                    await internet.WaitAsync(cancellationToken: token);
            };
            orchestrator.ListingTimeoutDisabled = () => InterfacePreferences.Current.DisableListingTimeout;
            orchestrator.ReadParallelLimit = async () => (await services.Settings.LoadAsync()).Value?.ParallelOperations ?? 1;
            var downloadPolicy = new WinProvision.Core.Download.SettingsInstallerDownloadPolicy(services.Settings);
            PackageFileActions.ConfiguredDirectory = () => downloadPolicy.GetDirectoryAsync();
            var iconRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinProvision");
            UiLayoutStore.Current = new UiLayoutStore(Path.Combine(iconRoot, "ui-layout.json"));
            var iconCache = new BoundedIconCache(Path.Combine(iconRoot, "icons"));
            var localIcons = new LocalIconStore(
                Path.Combine(iconRoot, "local-icons"),
                Path.Combine(iconRoot, "Cache", "local-icons-index.json"));
            var localIconCollector = new LocalIconCollector(localIcons);
            PackageIcons.Current = new PackageIcons(new PackageIconRepository(
                iconCache,
                Path.Combine(iconRoot, "Cache", "icon-index-v3.json"),
                localIcons: localIcons));
            ManualOperations.Orchestrator = orchestrator;
            var discover = new DiscoverSoftwarePage(new DiscoverPackagesService(orchestrator, iconCache));

            // Atualizações (BLOCO-33): ignorar uma versão grava em ignored-updates.json, ao lado do cache de ícones.
            var appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinProvision");
            var ignoredUpdates = new IgnoredUpdatesStore(Path.Combine(appData, "ignored-updates.json"));
            var updatesService = new UpdatesPackagesService(orchestrator, ignoredUpdates, iconCache,
                async () =>
                {
                    var packages = (await services.Settings.LoadAsync()).Value?.Packages;
                    return (Func<string, int>)(providerId => packages?.ResolveMinimumUpdateAgeDays(providerId) ?? 0);
                },
                async () => (await services.Settings.LoadAsync()).Value?.Packages.DisableInstallerHostChangeWarning == false);
            var leftovers = services.Leftovers is { } leftoverService ? CreateLeftoverCleanup(leftoverService, desktop) : null;
            var updates = new UpdatesSoftwarePage(updatesService) { Leftovers = leftovers };
            var installedService = new InstalledPackagesService(orchestrator, iconCache);
            var installed = new InstalledSoftwarePage(installedService, updatesService)
            {
                Leftovers = leftovers
            };
            // Ignorar ou atualizar pela página Instalados muda o que a página Atualizações mostra.
            installed.UpdatesChanged += () => updates.ViewModel.TriggerReload();
            // Lido aqui: a página só entrega o modelo na thread da interface, e o fim da operação vem de outra.
            var installedModel = installed.ViewModel;
            orchestrator.OperationStarted += new InstalledListRefresher(
                () => Dispatcher.UIThread.Post(installedModel.TriggerReload),
                () => installedService.HasPendingOperations).Track;

            AutomaticQuit? automaticQuit = null;
            var autoInstaller = new UpdatesAutoInstaller(
                services.Settings, updates.UpdatePackagesAsync, services.DeferAutoUpdates, services.Notifications,
                nothingToInstall => automaticQuit?.RequestAsync(nothingToInstall) ?? Task.CompletedTask,
                async () => (await ScheduledTasksAsync(services)).All(task =>
                    task.Kind != MaintenanceTaskKind.AutoUpdatePackages || !task.Enabled || task.Schedule?.IsTimeBased != true),
                installerHostChanged: row => updatesService.CheckInstallerHostAsync(row));
            updates.PackagesLoaded += rows => _ = autoInstaller.HandleAsync(rows);

            var operationNotifier = new OperationNotifier(services.Notifications);
            orchestrator.OperationStarted += operationNotifier.Track;

            var shortcutVerdicts = new ShortcutVerdictStore(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinProvision", "shortcut-verdicts.json"));
            ShortcutHost.Store = shortcutVerdicts;
            ShortcutHost.Settings = services.Settings;
            var startMenuFolders = new StartMenuFolderStore(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinProvision", "startmenu-folders.json"));
            var startMenuRelocator = new StartMenuRelocator(startMenuFolders);
            ShortcutHost.Folders = startMenuFolders;
            ShortcutHost.Relocator = startMenuRelocator;
            var shortcuts = new ShortcutWatcher(
                async () => (await services.Settings.LoadAsync()).Value,
                created => Dispatcher.UIThread.Post(async () => await AskToDeleteShortcutsAsync(desktop.MainWindow, created)),
                verdicts: shortcutVerdicts, relocator: startMenuRelocator, folders: startMenuFolders);
            orchestrator.OperationStarted += shortcuts.Track;

            var viewModel = new MainWindowViewModel(
                orchestrator,
                action => Dispatcher.UIThread.Post(action),
                async () => (await services.Settings.LoadAsync()).Value?.KeepSuccessfulOperations ?? false);

            viewModel.IgnoredUpdates = ignoredUpdates;
            viewModel.Leftovers = leftovers;
            viewModel.PendingReboots = orchestrator.PendingReboots = new PendingRebootStore(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinProvision", "pending-reboots.json"));
            orchestrator.StuckUpgrades = new StuckUpgradeStore(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinProvision", "stuck-upgrades.json"),
                provider => ManagerPreferencesStore.Get(provider).StuckUpgradeThreshold ?? StuckUpgradeStore.DefaultThreshold);

            // Repetir após reiniciar (UniGetUI): adiado para depois da janela abrir.
            viewModel.RetryAfterRestart = new RetryAfterRestartStore(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinProvision", "retry-after-restart.json"));

            // Coleções (BLOCO-43): como no UniGetUI, Descobrir e Instalados acrescentam à coleção aberta.
            var bundlesService = new BundlesService(orchestrator, services.Settings)
            {
                IncludeInstalled = () => InterfacePreferences.Current.InstallInstalledInBundles,
            };
            var bundles = new BundlesSoftwarePage(bundlesService);
            async void AddToBundle(IReadOnlyList<PackageRow> rows)
            {
                viewModel.Navigate(NavKeys.Bundles);
                await bundles.AddAsync(rows);
            }

            discover.AddToBundleRequested += AddToBundle;
            installed.AddToBundleRequested += AddToBundle;
            bundlesService.UnsavedChangesStateChanged += (_, _) => Dispatcher.UIThread.Post(() =>
                viewModel.Item(NavKeys.Bundles).ShowDot = bundlesService.HasUnsavedChanges);

            // Provisionamento, Gerenciadores, LAN e Logs (BLOCO-35), sempre sobre os serviços compostos.
            var unattendFile = new UnattendPlanFile(Path.Combine(appData, "unattend-plan.dat"));
            desktop.ShutdownRequested += (_, _) => unattendFile.Flush();
            desktop.Exit += (_, _) => unattendFile.Flush();
            var provisioningModel = new ProvisioningViewModel(
                // Fora da thread da interface: o registro e o aviso de tema não travam a janela.
                (profile, newUsers, ct) => Task.Run(
                    () => services.ProfileRunner.RunAsync(profile, dryRun: false, applyToNewUsers: newUsers, ct), ct),
                services.ProfileGitHub,
                services.ProfilesDirectory,
                sync: services.CloudSync,
                wallpapers: new OemWallpaperCache(new HttpClient { Timeout = TimeSpan.FromSeconds(60) }, OemWallpaperCache.DefaultDirectory),
                unattend: new UnattendViewModel(unattendFile))
            {
                GoBack = () => viewModel.NavigateBackCommand.Execute(null),
            };
            var managersModel = new ManagersViewModel(services.Engines, orchestrator, services.Settings);
            var lanModel = new LanViewModel(
                services.Lan,
                Path.Combine(appData, "lan", "share"),
                Path.Combine(appData, "lan", "received"),
                services.Settings,
                services.Secrets);
            lanModel.ImportBundle = async path =>
            {
                viewModel.Navigate(NavKeys.Bundles);
                await bundles.OpenContentAsync(await File.ReadAllBytesAsync(path));
            };
            lanModel.OpenFolder = folder =>
                Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose();
            var logsModel = new LogsViewModel(services.Logs, services.Diagnostics);

            // Configurações (BLOCO-36): a view existe antes do ViewModel para servir de âncora à confirmação de restauração.
            var settingsView = new SettingsView();
            var settingsModel = new SettingsViewModel(
                services.Settings,
                services.Backup,
                services.Scheduler,
                services.CliExecutablePath,
                message => MessageDialog.ShowAsync(settingsView, Localizer.T("Reset settings"), message, Localizer.T("Reset")),
                action => Dispatcher.UIThread.Post(action),
                services.ElevationCache,
                async contents =>
                {
                    viewModel.Navigate(NavKeys.Bundles);
                    await bundles.OpenContentAsync(Encoding.UTF8.GetBytes(contents));
                },
                services.RunMaintenanceTask,
                () => ManageAutoUpdatesDialog.ShowAsync(settingsView),
                selfUpdater: services.SelfUpdater,
                confirmUpdate: message => MessageDialog.ShowAsync(settingsView, Localizer.T("Update available"), message, Localizer.T("Install")),
                quitForUpdate: () => desktop.Shutdown(),
                secrets: services.Secrets,
                gitHub: services.GitHubAuth,
                gists: services.GistBackups,
                confirmGist: message => MessageDialog.ShowAsync(settingsView, Localizer.T("Backup in secret Gists"), message,
                    Localizer.T("Confirm")),
                preferencesReplaced: () =>
                {
                    // Reapontar o arquivo descarta o cache em memória.
                    ManagerPreferencesStore.FilePath = ManagerPreferencesStore.FilePath;
                    ignoredUpdates.Reload();
                    updates.ViewModel.TriggerReload();
                });
            settingsView.DataContext = settingsModel;
            settingsModel.ExtensionsChanged += viewModel.SetExtensions;
            settingsModel.IconCache = iconCache;
            settingsModel.NavigationResetRequested += viewModel.ResetNavigationPages;
            // BLOCO-110: atualizações novas chegam marcadas quando a preferência está ligada.
            updates.ViewModel.DefaultChecked = () => InterfacePreferences.Current.SelectUpdatesByDefault;
            // BLOCO-109: tema, fonte e modo do menu valem na hora.
            // BLOCO-135: proxy ligado, endereço, usuário ou senha valem na hora, sem reiniciar.
            settingsModel.ProxyChanged += () => _ = Task.Run(() => WinProvision.Core.Network.ProxyRuntime.ApplyAsync(services.Settings, services.Secrets));
            settingsModel.InterfaceChanged += interfaceSettings =>
            {
                InterfacePreferences.Current = interfaceSettings;
                _background?.Configure(interfaceSettings.KeepRunningInBackground, interfaceSettings.ShowTrayIcon);
                InterfaceAppearance.Apply(this, interfaceSettings);
                viewModel.NavMenuMode = interfaceSettings.NavMenuMode;
                viewModel.SetTitleBarVersionVisible(interfaceSettings.ShowVersionInTitleBar);
                WinProvision.Platform.Icons.PackageMediaDatabase.TryConfigure(interfaceSettings.IconDatabaseUrl);
            };
            viewModel.NavigationLayoutChanged += async layout =>
            {
                var stored = await services.Settings.LoadAsync();
                if (stored.Value is not { } preferences)
                    return;

                var saved = await services.Settings.SaveAsync(preferences with { Navigation = layout });
                if (!saved.IsSuccess)
                    AppLog.Info("Disposição do menu não gravada: " + saved.Message);
            };
            viewModel.ExtensionsRequested += () =>
            {
                viewModel.Navigate(NavKeys.Settings);
                settingsView.Open("Extensions");
            };
            settingsView.ManagersRequested += () =>
                viewModel.Navigate(NavKeys.Managers);
            settingsView.BackRequested += () => viewModel.NavigateBackCommand.Execute(null);

            var managersView = new ManagersView
            {
                Integrity = new ManagerIntegrityViewModel(services.ManagerHealth, managersModel, orchestrator),
                DataContext = managersModel,
            };
            managersView.BackRequested += () => viewModel.NavigateBackCommand.Execute(null);
            managersModel.ManagersChanged += () =>
            {
                updates.ViewModel.TriggerReload();
                installed.ViewModel.TriggerReload();
            };
            managersModel.LogsRequested += () =>
                viewModel.Navigate(NavKeys.Logs);

            InstallOptionsHost.Settings = services.Settings;
            InstallOptionsHost.Ignored = ignoredUpdates;
            InstallOptionsHost.ListVersions = identity => orchestrator.ListVersionsAsync(identity);
            InstallOptionsHost.IgnoredChanged = () => updates.ViewModel.TriggerReload();
            InstallOptionsHost.OpenManagerSettings = provider =>
            {
                viewModel.Navigate(NavKeys.Managers);
                managersView.OpenManager(provider);
            };
            InstallOptionsHost.OpenSecuritySettings = () =>
            {
                viewModel.Navigate(NavKeys.Settings);
                settingsView.Open("Administrator");
            };

            // Extensões (BLOCO-63): sem consulta nenhuma até a página ser usada.
            var windowsUpdateModel = new WindowsUpdatesViewModel(services.SystemUpdates);
            var driversView = new DriversView();
            var driversModel = new DriversViewModel(services.Drivers,
                (title, message, button) => MessageDialog.ShowAsync(driversView, title, message, button));
            driversView.DataContext = driversModel;
            var gitView = new GitRepositoriesView();
            var gitModel = new GitRepositoriesViewModel(services.GitRepositories,
                (title, message) => MessageDialog.ShowAsync(gitView, title, message, Localizer.T("Remove")));
            gitModel.ShowCloneDialog = () => CloneRepositoryView.ShowAsync(gitView, services.GitRepositories, services.GitHubRepositories);
            gitView.DataContext = gitModel;

            var skillsView = new AgentSkillsView();
            var skillsModel = new AgentSkillsViewModel(services.AgentSkills, services.AgentPlugins,
                (title, message, button) => MessageDialog.ShowAsync(skillsView, title, message, button));
            skillsView.DataContext = skillsModel;

            // Office (BLOCO-86): o motor do BLOCO-85, pelo mesmo orquestrador da CLI.
            var officeView = new OfficeView(
                new OfficeActions(
                    (tool, plan, progress, ct) => services.Provisioning.InstallOfficeAsync(tool, plan, progress, ct),
                    services.Provisioning.DetectOffice,
                    (tool, plan, folder, progress, ct) => services.Provisioning.DownloadOfficeAsync(tool, plan, folder, progress, ct),
                    services.Provisioning.LocateOdt,
                    (progress, ct) => services.Provisioning.ProvisionOdtAsync(progress, ct),
                    (aggressive, progress, ct) => services.Provisioning.UninstallOfficeAsync(aggressive, progress, ct)),
                services.Settings,
                Environment.GetEnvironmentVariable("WINPROVISION_ODT_URL"),
                Environment.GetEnvironmentVariable("WINPROVISION_ODT_SHA256"));

            // BLOCO-87: voltar e engrenagem do molde único das extensões.
            foreach (var page in new ExtensionPageViewModelBase[]
                { provisioningModel, lanModel, windowsUpdateModel, driversModel, gitModel, skillsModel })
            {
                page.GoBack = () => viewModel.NavigateBackCommand.Execute(null);
                page.OpenSettings = () =>
                {
                    viewModel.Navigate(NavKeys.Settings);
                    settingsView.Open("Extensions");
                };
            }

            // Página Office: volta pelo botão do próprio título.
            officeView.Model.GoBack = () => viewModel.NavigateBackCommand.Execute(null);

            var accountModel = new AccountViewModel(services.GitHubAuth,
                url => Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true })?.Dispose())
            {
                GoBack = () => viewModel.NavigateBackCommand.Execute(null),
            };
            var imageCacheHttp = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            var imageProcessRunner = new WinProvision.Core.Process.ProcessRunner();
            var imageTools = new WinProvision.Core.Tools.ToolRegistry(
                Path.Combine(AppContext.BaseDirectory, "Tools"),
                pins: WinProvision.Core.Tools.ToolPins.Official);
            var imageCacheService = new WinProvision.Extensions.WinPe.WindowsImageCacheService(
                new WinProvision.Extensions.WinPe.WindowsImageCatalog(imageProcessRunner, imageCacheHttp),
                new WinProvision.Extensions.WinPe.WindowsImageDownloader(imageTools, imageProcessRunner, imageCacheHttp));
            var winPeModel = new WinPeViewModel(
                services.WinPeDetector,
                services.WinPeInstaller,
                action => Dispatcher.UIThread.Post(action),
                mediaClient: services.WinPeMediaClient,
                answerFileService: services.WinPeAnswerFileService,
                usbMediaCreator: services.WinPeUsbMediaCreator,
                imageCacheService: imageCacheService)
            {
                GoBack = () => viewModel.NavigateBackCommand.Execute(null),
                OpenFolder = folder =>
                {
                    if (Directory.Exists(folder))
                        Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose();
                },
            };

            accountModel.SessionChanged += () => _ = settingsModel.RefreshCloudStatusAsync();
            // Conta conectada: restaura o que está no repositório e depois envia o que é só deste PC.
            accountModel.SessionChanged += () => _ = Task.Run(async () =>
            {
                await services.CloudSync.PullAllAsync();
                await services.CloudSync.SyncNowAsync();
            });
            services.CloudSync.StateChanged += () => Dispatcher.UIThread.Post(provisioningModel.RefreshCloudSync);
            services.CloudSync.LocalFilesChanged += () => Dispatcher.UIThread.Post(provisioningModel.ReloadLibrary);
            // A foto do botão da conta acompanha a página Conta; a sessão salva é lida logo após a janela abrir.
            accountModel.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(AccountViewModel.Avatar))
                    viewModel.AccountAvatar = accountModel.Avatar;
            };
            settingsView.AccountRequested += () => viewModel.Navigate(NavKeys.Account);

            var historyModel = new HistoryViewModel(
                orchestrator.History,
                new OperationActions(orchestrator) { Leftovers = leftovers },
                action => Dispatcher.UIThread.Post(action));
            provisioningModel.OpenHistory = () =>
            {
                historyModel.ShowProvisioning();
                viewModel.Navigate(NavKeys.History);
            };

            var appModel = new AppViewModel(orchestrator, services.AppLauncher!.ApplyAsync)
            {
                GetAppCollectionCount = () => bundlesService.PackageCount,
                GetAppCollectionNames = () => bundlesService.PackageNames,
                GetAppOfficeNames = () => officeView.Model.SelectedNames(),
                GetChipImage = name => officeView.Model.ImageOf(name)
                    ?? (bundlesService.IconPathOf(name) is { } icon && File.Exists(icon) ? new Avalonia.Media.Imaging.Bitmap(icon) : null),
                SerializeAppCollection = bundlesService.Serialize,
                GetAppOfficeCount = () => officeView.Model.SelectedIds().Count,
                IsAppOfficeChosen = () => officeView.Model.HasUserSelection,
                BuildAppOfficeXmls = officeView.Model.BuildConfigurationXmls,
            };
            // A opção fica na aba Configurações e vale para "Aplicar agora", em Programas.
            services.AppLauncher!.IncludeNewUsers = () => provisioningModel.ApplyToNewUsers;
            officeView.Model.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(officeView.Model.SelectedCountText))
                    appModel.RefreshAppSources();
            };
            bundlesService.UnsavedChangesStateChanged += (_, _) => Dispatcher.UIThread.Post(appModel.RefreshAppSources);
            var releaseCatalogClient = new WinProvision.Extensions.WinPe.WindowsReleaseCatalogClient();
            var provisioningHub = new ProvisioningHubViewModel(provisioningModel, appModel, winPeModel,
                services.OfficialInstaller is { } installer ? installer.GetAsync : null,
                releaseCatalogClient: releaseCatalogClient,
                dispatch: action => Dispatcher.UIThread.Post(action));

            var window = new MainWindow(
                discover,
                updates,
                installed,
                bundles,
                new ProvisioningHubView(provisioningHub),
                managersView,
                new LanView { DataContext = lanModel },
                new LogsView { DataContext = logsModel },
                settingsView,
                new HistoryView { DataContext = historyModel },
            new WindowsUpdatesView { DataContext = windowsUpdateModel },
            driversView,
            gitView,
                    skillsView,
                    new MoreView { DataContext = viewModel },
                    officeView,
                    new AccountView { DataContext = accountModel })
            { DataContext = viewModel };

            // BLOCO-53: consumo só durante o processamento (memória liberada ao terminar, EcoQoS se minimizado).
            var governor = new IdleResourceGovernor(
                ProcessIdleResources.TrimMemory, ProcessIdleResources.SetEfficiencyMode)
            {
                EfficiencyAllowed = () => InterfacePreferences.Current.OptimizeBackgroundCpu,
            };
            // BLOCO-130: ligar ou desligar a opção vale na hora, sem esperar a janela mudar de estado.
            settingsModel.InterfaceChanged += _ => governor.Refresh();
            foreach (var page in new[] { discover.ViewModel, updates.ViewModel, installed.ViewModel, bundles.ViewModel })
            {
                governor.Watch(page, () => page.IsLoading);
                page.ColumnDataLoaded += governor.NotifyInteraction;
            }
            governor.Watch(windowsUpdateModel, () => windowsUpdateModel.IsBusy);
            governor.Watch(driversModel, () => driversModel.IsBusy);
            governor.Watch(gitModel, () => gitModel.IsBusy);
            governor.Watch(skillsModel, () => skillsModel.IsBusy);
            governor.Watch(lanModel, () => lanModel.IsBusy || lanModel.IsServing);
            governor.Watch(logsModel, () => logsModel.IsBusy);
            governor.Watch(managersModel, () => managersModel.IsBusy);
            governor.Watch(officeView.Model, () => officeView.Model.IsBusy);
            governor.Watch(provisioningModel, () => provisioningModel.IsBusy);
            governor.Watch(winPeModel, () => winPeModel.IsBusy);
            governor.Watch(settingsModel, () => settingsModel.IsBusy);
            governor.Watch(() => viewModel.Operations.Any(item => !item.Run.IsFinished) || updatesService.IsBusy);
            orchestrator.OperationStarted += run =>
            {
                run.Changed += _ => Dispatcher.UIThread.Post(governor.Refresh);
                Dispatcher.UIThread.Post(governor.Refresh);
            };
            foreach (var input in new RoutedEvent[] { InputElement.PointerPressedEvent, InputElement.PointerWheelChangedEvent, InputElement.KeyDownEvent })
                window.AddHandler(input, new EventHandler<RoutedEventArgs>((_, _) => governor.NotifyInteraction()), RoutingStrategies.Tunnel, handledEventsToo: true);
            window.PropertyChanged += (_, e) =>
            {
                if (e.Property == Window.WindowStateProperty || e.Property == Visual.IsVisibleProperty)
                {
                    var onScreen = window.IsVisible && window.WindowState != WindowState.Minimized;
                    Volatile.Write(ref appOnScreen, onScreen);
                    governor.SetOnScreen(onScreen);
                }
            };

            // Badge de atualizações e carregamento da página ao entrar nela.
            updates.UpdatesCountChanged += viewModel.SetUpdatesCount;
            viewModel.NavigationChanged += item =>
            {
                governor.NotifyInteraction();
                switch (item.Key)
                {
                    case NavKeys.Updates:
                        updates.OnEnter();
                        break;
                    case NavKeys.Installed:
                        installed.OnEnter();
                        break;
                    case NavKeys.Managers:
                        managersView.ShowHome();
                        _ = managersModel.RefreshAsync();
                        break;
                    case NavKeys.AgentSkills:
                        _ = skillsModel.LoadAsync();
                        break;
                    case NavKeys.GitRepositories:
                        _ = gitModel.EnsureLoadedAsync();
                        break;
                    case NavKeys.Logs:
                        _ = logsModel.EnsureLoadedAsync();
                        break;
                    case NavKeys.Account:
                        _ = accountModel.RefreshAsync();
                        break;
                    case NavKeys.Provisioning:
                        provisioningHub.OnEnter();
                        break;
                    case NavKeys.Settings:
                        settingsView.Reset();
                        _ = settingsModel.LoadAsync();
                        break;
                }
            };

            // O backdrop Mica é pedido no próprio MainWindow.axaml (TransparencyLevelHint="Mica"), junto do WindowsMicaStyles.

            desktop.MainWindow = window;
            lanModel.ConfirmIncoming = (incoming, token) => Dispatcher.UIThread.InvokeAsync(() =>
            {
                _background?.ShowFromTray();
                return Features.Lan.LanDialogs.ConfirmIncomingAsync(window, incoming, token);
            });
            var idleUpdate = new IdleSelfUpdate(
                services.Settings, services.SelfUpdater, services.Notifications,
                () => viewModel.Operations.Any(item => !item.Run.IsFinished) || updatesService.IsBusy,
                () => Volatile.Read(ref appOnScreen),
                () => bundlesService.HasChangesToLose,
                () => new WinProvision.Core.Elevation.ExecutionEnvironment().GetCurrent().Privilege
                    != WinProvision.Contracts.Execution.PrivilegeLevel.StandardUser,
                () => Dispatcher.UIThread.Post(() => desktop.Shutdown()));
            var idleTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(30) };
            idleTimer.Tick += async (_, _) => await idleUpdate.TickAsync();
            idleTimer.Start();
            // Só na primeira abertura: voltar da bandeja não recarrega listas nem repete backup, tarefas e página inicial.
            var startup = new StartupTasks();
            window.Opened += (_, _) => startup.RunOnce();
            startup.Add(async () =>
            {
                AppLog.Info($"Janela principal aberta em {startupTimer.ElapsedMilliseconds} ms");
                Dispatcher.UIThread.Post(() =>
                {
                    _ = leftovers?.ResumeAsync();
                    viewModel.RunDueRetries();
                    _ = InitializeLanAsync(lanModel, services.Settings);
                    _ = accountModel.RefreshAsync();
                }, DispatcherPriority.Background);

                // BLOCO-133: sem a pasta Tools (execução de desenvolvimento) não há o que conferir, como no UniGetUI sem IntegrityTree.json.
                if (InterfacePreferences.Current.CheckIntegrityAtStartup
                    && Directory.Exists(Path.Combine(AppContext.BaseDirectory, "Tools")))
                {
                    await Task.Delay(TimeSpan.FromSeconds(2));
                    var registry = new WinProvision.Core.Tools.ToolRegistry(
                        Path.Combine(AppContext.BaseDirectory, "Tools"), pins: WinProvision.Core.Tools.ToolPins.Official);
                    var report = await Task.Run(() => WinProvision.Core.Tools.ToolIntegrityChecker.CheckAsync(
                        registry, WinProvision.Core.Tools.ToolIntegrityChecker.ExpectedFor(registry.RuntimeId, WinProvision.Core.Tools.ToolPins.Official)));
                    if (report.Passed)
                    {
                        AppLog.Info($"Integridade das ferramentas confirmada ({report.Verified.Count}).");
                    }
                    else
                    {
                        AppLog.Info("Integridade das ferramentas falhou: " + report.ToText().ReplaceLineEndings(" | "));
                        await Shared.Dialogs.MessageDialog.ShowAsync(window, Localizer.T("Integrity check"),
                            Localizer.T("Some tools in the Tools folder are missing or have been altered. Reinstall WinProvision.\n\n") + report.ToText());
                    }
                }

                if (services.TakeReleaseNotes() is { Length: > 0 } notes
                    && (await services.Settings.LoadAsync()).Value?.AutoUpdate.ShowReleaseNotes == true)
                {
                    await Shared.Dialogs.MessageDialog.ShowAsync(window, Localizer.T("What's new in this version"),
                        notes.Length > 1500 ? notes[..1500] + "…" : notes);
                }
            });

            // BLOCO-113: bandeja e "manter em execução ao fechar". Registrado antes da confirmação da coleção:
            // esconder a janela não perde nada, então não pergunta.
            var background = _background = new BackgroundHost(window, viewModel.Navigate);
            automaticQuit = new AutomaticQuit(
                services.Settings,
                () => viewModel.Operations.Any(item => !item.Run.IsFinished) || updatesService.IsBusy,
                () => Volatile.Read(ref appOnScreen),
                () => bundlesService.HasChangesToLose,
                () => background.Quit());
            updates.UpdatesCountChanged += background.SetUpdatesCount;
            Program.Instance?.ListenForShow(() => Dispatcher.UIThread.Post(background.ShowFromTray));
            settingsModel.StartupSettingsRequested += () =>
                Process.Start(new ProcessStartInfo("ms-settings:startupapps") { UseShellExecute = true })?.Dispose();
            desktop.ShutdownRequested += (_, _) => background.Dispose();

            // Coleção com alterações não salvas: pergunta antes de fechar, como no UniGetUI.
            var closeConfirmed = false;
            window.Closing += async (_, e) =>
            {
                if (e.Cancel || closeConfirmed || !bundlesService.HasChangesToLose)
                    return;

                e.Cancel = true;
                if (await bundles.ConfirmDiscardAsync())
                {
                    closeConfirmed = true;
                    window.Close();
                }
                else
                {
                    background.CancelQuit();
                }
            };

            // BLOCO-454: sair com operações pendentes pergunta antes. Registrado depois dos anteriores: esconder a janela
            // não perde nada, e quem já cancelou o fechamento decide primeiro.
            var quitGuard = new QuitGuard(
                () => viewModel.Operations.Any(item => !item.Run.IsFinished),
                async () =>
                {
                    background.ShowFromTray();
                    return await QuitDialog.ShowAsync(window);
                },
                () => window.IsVisible,
                window.Hide,
                background.Quit,
                background.SetWaitingToExit,
                () =>
                {
                    closeConfirmed = false;
                    background.CancelQuit();
                });
            window.Closing += async (_, e) =>
            {
                if (e.Cancel || !quitGuard.ShouldHold(e.CloseReason))
                    return;

                e.Cancel = true;
                await quitGuard.ConfirmAsync();
            };

            // Links winprovision:// e API em segundo plano (BLOCO-428).
            IReadOnlyList<PackageRow> pendingUpdates = [];
            updates.PackagesLoaded += rows => pendingUpdates = rows;
            var linkOpener = new PackageLinkOpener(orchestrator);
            async Task OpenLinkAsync(string text)
            {
                background.ShowFromTray();
                var link = PackageLink.TryParse(text);
                var (package, problem) = link is null
                    ? (null, Localizer.T("The link is invalid or is not supported by this version."))
                    : await linkOpener.FindAsync(link, CancellationToken.None);
                if (package is not null)
                    await discover.ShowDetailsAsync(window, package);
                else
                    await Shared.Dialogs.MessageDialog.ShowAsync(window, Localizer.T("The package link could not be opened"), problem!);
            }

            var channelStop = new CancellationTokenSource();
            desktop.ShutdownRequested += (_, _) => channelStop.Cancel();
            startup.Add(() => _ = Task.Run(() => AppChannel.ServeAsync(async (command, argument) =>
            {
                if (command == AppChannel.Open)
                {
                    Dispatcher.UIThread.Post(() => _ = OpenLinkAsync(argument));
                    return new AppReply(true);
                }

                if (!InterfacePreferences.Current.BackgroundApi)
                    return new AppReply(false, "disabled");

                if (command == AppChannel.Show)
                {
                    Dispatcher.UIThread.Post(background.ShowFromTray);
                    return new AppReply(true);
                }

                return command is AppChannel.Status or AppChannel.Updates
                    ? await Dispatcher.UIThread.InvokeAsync(() => new AppReply(true,
                        Version: typeof(App).Assembly.GetName().Version?.ToString(3),
                        Operations: viewModel.Operations.Count(item => !item.Run.IsFinished),
                        Updates: [.. pendingUpdates.Select(row => new AppUpdate(row.Identity.ProviderId, row.Id, row.Name, row.Version, row.NewVersionString))]))
                    : new AppReply(false, "unknown");
            }, AppChannel.DefaultPipeName, channelStop.Token)));

            // Um arquivo .ubundle passado na linha de comando abre direto na coleção.
            // Com um link, os demais argumentos vieram da mesma página e são ignorados.
            if (PackageLink.FindIn(desktop.Args) is { } startupLink)
                startup.Add(() => _ = OpenLinkAsync(startupLink));
            else if (desktop.Args?.FirstOrDefault(arg => arg.EndsWith(".ubundle", StringComparison.OrdinalIgnoreCase) && File.Exists(arg))
                is { } bundleFile)
            {
                startup.Add(() =>
                {
                    viewModel.Navigate(NavKeys.Bundles);
                    _ = bundles.OpenFileAsync(bundleFile);
                });
            }
            // Extensões ativadas e a disposição do menu voltam na abertura.
            startup.Add(async () =>
            {
                var stored = await services.Settings.LoadAsync();
                if (stored.Value is { } preferences)
                {
                    InterfacePreferences.Current = preferences.Interface;
                    _background?.Configure(preferences.Interface.KeepRunningInBackground, preferences.Interface.ShowTrayIcon);
                    InterfaceAppearance.Apply(this, preferences.Interface);
                    viewModel.NavMenuMode = preferences.Interface.NavMenuMode;
                    viewModel.RestoreNavigation(preferences.Navigation, preferences.Extensions.Pinned);
                    viewModel.SetExtensions(preferences.Extensions);
                    viewModel.OpenStartPage(preferences.Interface.StartupPage);
                }
            });
            startup.Add(() => _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                await services.CloudSync.SyncNowAsync().ConfigureAwait(false);
            }));
            // Como no UniGetUI, a verificação de atualizações começa junto com o app (e alimenta o badge).
            startup.Add(() => updates.ViewModel.TriggerReload());
            // A lista de instalados também carrega junto com o app, como no UniGetUI.
            startup.Add(() => installed.ViewModel.TriggerReload());
            // Coleta periódica de ícones locais (a cada 7 dias, sem travar a inicialização nem consumir RAM em excesso).
            startup.Add(() => _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(15)).ConfigureAwait(false);
                var result = await localIconCollector.CollectIfDueAsync(LocalIconStore.DefaultCollectionInterval).ConfigureAwait(false);
                if (result.Ran)
                {
                    AppLog.Info($"Coleta periódica de ícones locais: {result.Extracted} extraídos, {result.Skipped} ignorados, {result.Failed} falhas ({result.TotalBytes / 1024} KB).");
                    if (result.Extracted > 0)
                        Dispatcher.UIThread.Post(() => PackageIcons.Current?.ClearFailures());
                }
            }));
            // E se repete de hora em hora (intervalo padrão do UniGetUI), sem interromper uma operação em andamento.
            // Tarefas "ao abrir o app". Sem tarefa de backup configurada, vale o que está ativado em Backup de pacotes.
            startup.Add(() => _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
                var tasks = await ScheduledTasksAsync(services);
                if (!tasks.Any(task => task.Enabled
                    && task.Kind is MaintenanceTaskKind.LocalBackup or MaintenanceTaskKind.CloudBackup))
                {
                    var backup = await services.Backup.RunAutomaticAsync(CancellationToken.None);
                    AppLog.Info("Backup automático: " + backup.Message);
                }

                foreach (var task in tasks.Where(task => task.Enabled && task.Schedule?.Frequency == ScheduleFrequency.AtAppStart))
                {
                    var run = await services.RunMaintenanceTask(task.Kind);
                    AppLog.Info($"Tarefa {task.Kind} ao abrir: {(run.IsSuccess ? "concluída" : run.Message)}");
                }
            }));
            var updatesTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(1) };
            updatesTimer.Tick += (_, _) =>
            {
                if (!updatesService.IsBusy && !updates.ViewModel.IsLoading)
                    updates.ViewModel.TriggerReload();
            };
            updatesTimer.Start();
            desktop.ShutdownRequested += (_, _) =>
            {
                localIconCollector.Dispose();
                lanModel.Dispose();
                orchestrator.Dispose();
                AppLog.Info("WinProvision encerrado");
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
