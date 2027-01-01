using WinProvision.Extensions.OfflinePackage;
using WinProvision.Platform.Leftovers;
using WinProvision.Providers.WinGet.ComCatalog;
using WinProvision.Providers.WinGet.ComInstaller;
using WinProvision.Providers.WinGet.Interop.Com;
using WinProvision.Contracts.Execution;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Contracts.Diagnostics;
using WinProvision.Core.Diagnostics;
using WinProvision.Core.Download;
using WinProvision.Contracts.Scheduling;
using WinProvision.Contracts.Settings;
using WinProvision.Contracts.Updates;
using WinProvision.Core.Process;
using WinProvision.Core.WindowsApi;
using WinProvision.Platform.AutoUpdate;
using WinProvision.Platform.CloudBackup;
using WinProvision.Platform.GitHubAuth;
using WinProvision.Core.Security;
using WinProvision.Platform.Notifications;
using WinProvision.Platform.Scheduler;
using WinProvision.Core.Storage;
using WinProvision.Core.Tools;
using WinProvision.Core.Ipc;
using WinProvision.Core.Elevation;
using WinProvision.Engine.Base.NuGet;
using WinProvision.Extensions.WinPe;
using WinProvision.Extensions.WinPe.Build;
using WinProvision.Extensions.WinPe.Disk;
using WinProvision.Orchestration;
using WinProvision.Platform.LanDistribution;
using WinProvision.Platform.Logs;
using WinProvision.Platform.InstallOptions;
using WinProvision.Platform.ManagerHealth;
using WinProvision.Platform.Settings;
using WinProvision.Providers.Chocolatey.Bootstrap;
using WinProvision.Providers.Chocolatey.Catalog;
using WinProvision.Providers.Chocolatey.Interop;
using WinProvision.Providers.Chocolatey.Inventory;
using WinProvision.Providers.Chocolatey.Installer;
using WinProvision.Providers.Chocolatey.Orchestrator;
using WinProvision.Providers.InstallerPackages.Catalog;
using WinProvision.Providers.InstallerPackages.Installer;
using WinProvision.Providers.InstallerPackages.Inventory;
using WinProvision.Providers.InstallerPackages.Orchestrator;
using WinProvision.Providers.MicrosoftStore.Bootstrap;
using WinProvision.Providers.MicrosoftStore.Catalog;
using WinProvision.Providers.MicrosoftStore.Installer;
using WinProvision.Providers.MicrosoftStore.Interop;
using WinProvision.Providers.MicrosoftStore.Inventory;
using WinProvision.Providers.MicrosoftStore.Orchestrator;
using WinProvision.Providers.Provisioning.Office;
using WinProvision.Providers.Provisioning.Orchestrator;
using WinProvision.Providers.Provisioning.Profile;
using WinProvision.Providers.PowerShell.Interop;
using WinProvision.Providers.PowerShell.Bootstrap;
using WinProvision.Providers.PowerShell.Catalog;
using WinProvision.Providers.PowerShell.Inventory;
using WinProvision.Providers.PowerShell.Installer;
using WinProvision.Providers.PowerShell.Orchestrator;
using WinProvision.Providers.PowerShell7.Interop;
using WinProvision.Providers.PowerShell7.Bootstrap;
using WinProvision.Providers.PowerShell7.Catalog;
using WinProvision.Providers.PowerShell7.Inventory;
using WinProvision.Providers.PowerShell7.Installer;
using WinProvision.Providers.PowerShell7.Orchestrator;
using WinProvision.Providers.WinGet.Bootstrap;
using WinProvision.Providers.WinGet.Catalog;
using WinProvision.Providers.WinGet.Installer;
using WinProvision.Providers.WinGet.Interop;
using WinProvision.Providers.WinGet.Interop.WinRt;
using WinProvision.Providers.WinGet.Inventory;
using WinProvision.Providers.WinGet.Orchestrator;
using WinProvision.Providers.WinProvisionCatalog.Catalog;
using WinProvision.Providers.WinProvisionCatalog.Installer;
using WinProvision.Providers.WinProvisionCatalog.Orchestrator;

namespace WinProvision.Cli.Runtime;

/// <summary>
/// Raiz de composição: a única parte que conhece os especialistas concretos. Cada motor é criado sob demanda
/// (<see cref="Lazy{T}"/>), então um motor ausente não atrasa os demais comandos.
/// </summary>
public static class CliComposition
{
    private sealed class LazyCatalogPackageApplier(Lazy<CatalogOrchestrator> orchestrator) : ICatalogPackageApplier
    {
        public Task<CatalogApplyResult> TryInstallAsync(
            CatalogApplyRequest request,
            IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            orchestrator.Value.TryInstallAsync(request, progress, cancellationToken);

        public CatalogCacheStatus GetCacheStatus() => orchestrator.Value.GetCacheStatus();
    }

    /// <summary>Verbo interno: executa uma operação COM no processo elevado pelo WinProvision Elevator (BLOCO-384).</summary>
    public static Task<int> RunWinGetComWorkerAsync(string appDirectory, IReadOnlyList<string> arguments, TextWriter output)
    {
        var environment = new ExecutionEnvironment();
        var tools = new ToolRegistry(Path.Combine(appDirectory, "Tools"), pins: ToolPins.Official);
        bool IsElevated() => environment.GetCurrent().Privilege != PrivilegeLevel.StandardUser;
        return ElevatedComWorker.RunAsync(arguments, new WinGetComEngine(new WinGetComFactory(tools, IsElevated)), IsElevated(), output);
    }

    /// <summary>Worker elevado: gera a mídia WinPE autônoma e emite eventos JSON por linha na saída padrão.</summary>
    public static async Task<int> RunWinPeGenerateWorkerAsync(
        string appDirectory,
        IReadOnlyList<string> arguments,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        var environment = new ExecutionEnvironment();
        var isElevated = environment.GetCurrent().Privilege != PrivilegeLevel.StandardUser;
        var registry = new WindowsRegistryService();
        var tools = new ToolRegistry(Path.Combine(appDirectory, "Tools"), pins: ToolPins.Official);
        var processRunner = new ProcessRunner();
        var fileSystem = RealWinPeBuildFileSystem.Instance;

        var detector = new WinPeEnvironmentDetector(registry);
        var bootBuilder = new WinPeBootImageBuilder(processRunner, environment, tools, fileSystem);
        var stager = new WinPeAutonomousMediaStager(fileSystem);
        var isoBuilder = new WinPeAutonomousIsoBuilder(processRunner, fileSystem);
        var usbCreator = new WinPeUsbMediaCreator(
            processRunner,
            environment,
            new Win32WinPeDiskProbe(),
            fileSystem,
            new RealWinPeUsbHostContext(registry));

        var protectedWorkRoot = new WindowsWinPeProtectedWorkRoot(fileSystem: fileSystem);
        using var imageHttp = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        var imageCache = new WindowsImageCacheService(
            new WindowsImageCatalog(processRunner, imageHttp),
            new WindowsImageDownloader(tools, processRunner, imageHttp));
        var generator = new WinPeAutonomousMediaGenerator(
            detector,
            bootBuilder,
            stager,
            isoBuilder,
            usbCreator,
            environment,
            peAgentExecutableResolver: () => Path.Combine(appDirectory, "winpe-agent.exe"),
            fileSystem: fileSystem,
            protectedWorkRoot: protectedWorkRoot,
            imageCacheService: imageCache);

        return await WinPeGenerateWorker.RunAsync(
            arguments,
            generator,
            isElevated,
            output,
            fileSystem: fileSystem,
            hostCancellationToken: cancellationToken).ConfigureAwait(false);
    }

    public static CliServices Create(string appDirectory, string executablePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);

        var toolsRoot = Path.Combine(appDirectory, "Tools");
        var tools = new ToolRegistry(toolsRoot, pins: ToolPins.Official);

        var userData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinProvision");
        var settings = new JsonSettingsStore(Path.Combine(userData, "settings.json"));
        var logDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "WinProvision", "Logs");
        // Task.Run evita travar a thread da interface na leitura síncrona. Arquivo ilegível usa os padrões.
        var logPreferences = Task.Run(() => settings.LoadAsync()).GetAwaiter().GetResult().Value?.Logs ?? new LogSettings();
        LogSanitizer.HiddenUserName = logPreferences.RedactUsername ? Environment.UserName : null;
        var logHub = new LogHub(logDirectory, logPreferences.MaxMegabytes * 1024L * 1024, logPreferences.BackupCount);
        var environment = new ExecutionEnvironment();
        var elevationModule = ElevationModule.Create(environment, tools, settings, () => Environment.UserInteractive,
            logger: logHub.For(LogSources.App));
        var processRunner = elevationModule.ProcessRunner;

        // LAN (BLOCO-27): cache de instaladores consultado pelo download só quando lan.enabled está ligado.
        var lanIdentity = LanNodeIdentity.CreateSecure(Environment.MachineName, "WinProvision",
            Path.Combine(userData, "lan", "identity.bin"), new DpapiDataProtector());
        var lanRegistry = new LanPeerRegistry(TimeSpan.FromMinutes(2));
        var lanClient = new LanTransferClient(LanTransferClient.CreateHttpClient(lanRegistry, lanIdentity));
        var lan = new LanDistributionService(lanIdentity, lanRegistry, lanClient, Path.Combine(userData, "lan"));
        var lanCache = new LanPeerCache(settings, lanRegistry, lanClient, ct => lan.DiscoverAsync(ct));

        var downloads = logHub.Downloads(new DownloadService(tools, processRunner, lanCache: lanCache));
        var registryService = new WindowsRegistryService();

        var managerPaths = new SettingsManagerPathResolver(settings);

        // WinGet
        var winGetFiles = new SystemWinGetFileProbe();
        var winGetClient = new WinGetClient(logHub.Manager(LogSources.WinGet, processRunner), tools, winGetFiles);
        var elevation = elevationModule.Elevation;
        // Opções salvas por pacote e por gerenciador, as mesmas na interface e na CLI.
        var optionsStore = new JsonInstallOptionsStore(
            () => Path.Combine(userData, "install-options.json"),
            () => Path.Combine(userData, "managers.json"));
        // API COM do WinGet (BLOCO-383/385): primeira tentativa; a CLI fica de reserva.
        bool IsElevated() => environment.GetCurrent().Privilege != PrivilegeLevel.StandardUser;
        var comFactory = new WinGetComFactory(tools, IsElevated);
        var comInstaller = new WinGetComInstaller(new WinGetComEngine(comFactory), elevation,
            logHub.Manager(LogSources.WinGet, processRunner), IsElevated,
            () => Path.Combine(appDirectory, "winprovision.exe") is var worker && File.Exists(worker) ? worker : null);
        var winGet = new Lazy<WinGetOrchestrator>(() => new WinGetOrchestrator(
            winGetClient,
            new WinGetBootstrap(
                winGetClient,
                winGetFiles,
                environment,
                new WinGetDirectBootstrap(
                    downloads,
                    new WinRtPackageRegistrar(),
                    winGetFiles,
                    WinGetReleasePins.Official,
                    WinGetReleasePins.CurrentArchitecture)),
            new WinGetCatalog(winGetClient),
            new WinGetInventory(winGetClient, new ArpRegistryReader()),
            new WinGetInstaller(winGetClient, elevation: elevation),
            environment) { ComCatalog = new WinGetComCatalog(comFactory), ComInstaller = comInstaller, PreferCom = WinGetComPolicy.IsEnabled, KeepDownloadedManifest = () => optionsStore.LoadBehavior(ProviderIds.WinGet).DownloadFullManifest, CustomExecutable = ct => managerPaths.GetCustomPathAsync("winget", ct), DownloadPolicy = new SettingsInstallerDownloadPolicy(settings) });

        // Microsoft Store
        var storeFiles = new SystemStoreFileProbe();
        var storeClient = new StoreClient(logHub.Manager(LogSources.MicrosoftStore, processRunner), storeFiles);
        var storeIdentities = new StoreIdentityMap();
        var appxIndex = new InstalledAppxIndex(new RegistryAppxPackageSource());
        var store = new Lazy<StoreOrchestrator>(() => new StoreOrchestrator(
            storeClient,
            new StoreBootstrap(storeClient, storeFiles, environment),
            new StoreCatalog(storeClient, storeIdentities),
            new StoreInventory(storeClient, storeIdentities, appxIndex),
            new StoreInstaller(storeClient, new WinRtAppxPackageRemover()),
            storeIdentities,
            appxIndex,
            environment,
            productIds: new StoreProductIdLookup()));

        // Chocolatey
        var chocoFiles = new SystemChocolateyFileProbe();
        var chocoClient = new ChocolateyClient(logHub.Manager(LogSources.Chocolatey, processRunner), chocoFiles)
        {
            CustomExecutable = () => managerPaths.GetCustomPath("choco"),
        };
        var chocolatey = new Lazy<ChocolateyOrchestrator>(() => new ChocolateyOrchestrator(
            new ChocolateyBootstrap(chocoClient, chocoFiles, environment, downloads, ChocolateyPackageSource.Official, elevation,
                () => Path.Combine(appDirectory, "winprovision.exe") is var worker && File.Exists(worker) ? worker : null),
            new ChocolateyCatalog(chocoClient, new NuGetLiteClient(new HttpClient())),
            new ChocolateyInventory(chocoClient),
            new ChocolateyInstaller(chocoClient, elevation)));

        // PowerShell 5.x e 7.x
        var galleryHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        var gallery = new NuGetLiteClient(galleryHttp);
        var winPsHost = new WindowsPowerShellHost(logHub.Manager(LogSources.WindowsPowerShell, processRunner))
        {
            CustomExecutable = () => managerPaths.GetCustomPath("winps"),
        };
        var windowsPowerShell = new Lazy<WindowsPowerShellOrchestrator>(() => new WindowsPowerShellOrchestrator(
            new WindowsPowerShellBootstrap(winPsHost, environment, galleryHttp),
            winPsHost,
            new WindowsPowerShellCatalog(winPsHost, gallery),
            new WindowsPowerShellInventory(winPsHost, gallery),
            new WindowsPowerShellInstaller(winPsHost, elevation)));
        var pwshHost = new PowerShell7Host(logHub.Manager(LogSources.PowerShell7, processRunner))
        {
            CustomExecutable = () => managerPaths.GetCustomPath("pwsh"),
        };
        var powerShell7 = new Lazy<PowerShell7Orchestrator>(() => new PowerShell7Orchestrator(
            new PowerShell7Bootstrap(pwshHost, environment, downloads, PowerShell7Package.Official, elevation,
                () => Path.Combine(appDirectory, "winprovision.exe") is var worker && File.Exists(worker) ? worker : null),
            pwshHost,
            new PowerShell7Catalog(pwshHost, gallery),
            new PowerShell7Inventory(pwshHost, gallery),
            new PowerShell7Installer(pwshHost, elevation)));

        // Installer packages: feeds cadastrados pelo usuário, os mesmos na interface e na CLI.
        var installerData = Path.Combine(userData, "installer-packages");
        var installerPackages = new Lazy<InstallerPackagesOrchestrator>(() => new InstallerPackagesOrchestrator(
            new FeedSourceStore(Path.Combine(installerData, "sources.json")),
            new FeedReader(new HttpClient { Timeout = Timeout.InfiniteTimeSpan }, Path.Combine(installerData, "cache")),
            new InstalledFeedPackages(new InstallReceipts(Path.Combine(installerData, "receipts.json"))),
            new FeedPackageInstaller(logHub.Manager(LogSources.InstallerPackages, processRunner), elevation, downloads)));

        var registry = new ProviderRegistry();
        registry.Register(ProviderIds.WinGet, () => winGet.Value);
        registry.Register(ProviderIds.MicrosoftStore, () => store.Value);
        registry.Register(ProviderIds.Chocolatey, () => chocolatey.Value);
        registry.Register(ProviderIds.WindowsPowerShell, () => windowsPowerShell.Value);
        registry.Register(ProviderIds.PowerShell7, () => powerShell7.Value);
        registry.Register(ProviderIds.InstallerPackages, () => installerPackages.Value);

        var packages = new MultiProviderOrchestrator(registry);
        var managerHealth = new ManagerHealthStore(Path.Combine(userData, "manager-health.json"));
        packages.Health = managerHealth;
        packages.StuckUpgrades = new StuckUpgradeStore(Path.Combine(userData, "stuck-upgrades.json"),
            provider => optionsStore.LoadBehavior(provider).StuckUpgradeThreshold);
        // Opções de instalação: salvas por pacote, aplicadas a toda operação (interface, CLI e tarefas agendadas).
        packages.InstallOptions = new InstallOptionsPipeline(
            optionsStore,
            processRunner,
            async token => (await settings.LoadAsync(token).ConfigureAwait(false)).Value?.InstallOptions ?? new InstallOptionsSettings());

        var engines = new ProviderEngines(registry, winGet, store, chocolatey, windowsPowerShell, powerShell7);

        // Catálogo v3 (BLOCO-412): usado primeiro em SetupComplete e FirstLogon para pacotes winget; WinGet fica de reserva.
        var catalogCacheDirectory = Path.Combine(userData, "CatalogV3");
        var catalogClient = new Lazy<CatalogClient>(() => new CatalogClient(
            CreateCatalogClientOptions(catalogCacheDirectory)));
        var catalogOrchestrator = new Lazy<CatalogOrchestrator>(() => new CatalogOrchestrator(
            catalogClient.Value,
            new CatalogPackageInstaller(
                downloads,
                processRunner,
                elevation,
                new RegistryProductVerifier(registryService)),
            environment));
        var catalogApplier = new LazyCatalogPackageApplier(catalogOrchestrator);

        // ODT: localizado em disco ou instalado pelo mesmo caminho de pacotes dos perfis.
        var packageApplier = new ProfilePackageApplier(
            packages,
            new Dictionary<string, Func<IProgress<OperationProgress>?, CancellationToken, Task<OperationResult>>>(StringComparer.OrdinalIgnoreCase)
            {
                [ProviderIds.WinGet] = (progress, ct) => winGet.Value.ProvisionAsync(progress, ct),
                [ProviderIds.Chocolatey] = (progress, ct) => chocolatey.Value.ProvisionAsync(progress, ct),
                [ProviderIds.MicrosoftStore] = (progress, ct) => store.Value.ProvisionAsync(progress, ct),
            },
            checkNetwork: _ => Task.FromResult(System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable()),
            retryDelay: null,
            networkAttempts: ProfilePackageApplier.NetworkAttempts,
            catalogApplier: catalogApplier,
            executionPhase: ExecutionPhase.Interactive,
            phaseProvider: () => environment.GetCurrent().Phase);
        // Sem escopo: o pacote do ODT não declara um, e "--scope machine" não acha instalador.
        var odt = new OdtProvisioner(
            (progress, ct) =>
            {
                // Também é usado fora de um perfil: uma falha de rede anterior não pode valer aqui.
                packageApplier.BeginRun();
                return packageApplier.InstallAsync(
                    new PackageApplyItem("winget", OdtProvisioner.PackageId, null, PackageScope.Default), progress, ct);
            },
            toolsRoot,
            official: new OdtOfficialDownload(processRunner, elevationModule.Elevation));
        var officeInstaller = new OfficeInstaller(downloads, processRunner, elevation: elevationModule.Elevation, provisioner: odt);
        var provisioning = new ProvisioningOrchestrator(
            officeInstaller,
            registryService,
            odt: odt,
            uninstaller: new OfficeUninstaller(registryService, processRunner, new GetHelpCmdSource(), elevationModule.Elevation));

        var logs = new LogReaderService(logDirectory);
        var diagnostics = new DiagnosticsBundleExporter(logDirectory, toolsRoot);

        // Atualizações automáticas (BLOCO-24): pacotes e self-update, ligados ao agendador por IMaintenanceTaskRunner.
        var notifications = new WindowsNotificationService(
            settings,
            environment,
            new UserNotificationStateProbe(),
            new ShellNotificationSink(TimeSpan.FromSeconds(8)));
        var releaseHttp = new HttpClient();
        var releaseApi = ResolveSetting("WINPROVISION_RELEASE_API", settings, s => s.AutoUpdate.ReleaseApiUrl)
            ?? GitHubReleaseFeed.DefaultUrl;
        IReleaseFeed releaseFeed = Uri.TryCreate(releaseApi, UriKind.Absolute, out var releaseUri) && releaseUri.Scheme == Uri.UriSchemeHttps
            ? new GitHubReleaseFeed(releaseHttp, releaseUri,
                async ct => (await settings.LoadAsync(ct)).Value?.AutoUpdate.IncludePrerelease == true)
            : new UnconfiguredReleaseFeed();

        // Mesmas regras de ignorar/pular/pausar gravadas pela tela de Atualizações da GUI.
        var ignoredUpdates = new IgnoredUpdatesStore(Path.Combine(userData, "ignored-updates.json"));
        var packageUpdater = new PackageAutoUpdater(
            packages,
            settings,
            new AutoUpdateHistoryStore(Path.Combine(userData, "autoupdate-history.json")),
            notifications,
            WindowsInstallerLock.WaitBeforeRetryAsync,
            isIgnoredByUser: item => ignoredUpdates.IsIgnored(
                IgnoredUpdatesStore.KeyFor(item.Identity.ProviderId, item.Identity.Source, item.Identity.PackageId),
                item.AvailableVersion ?? ""),
            installOptions: item => new JsonInstallOptionsStore(
                () => Path.Combine(userData, "install-options.json"), () => Path.Combine(userData, "managers.json"))
                .Load(item.Identity.ProviderId, item.Identity.PackageId),
            isBlocked: preferences =>
            {
                var power = new SystemPowerStatusProbe();
                return preferences.IsBlocked(power.Query() is { IsSuccess: true, Value: PowerSource.Battery },
                    power.IsBatterySaverOn(), SystemPowerStatusProbe.IsNetworkMetered());
            });
        var selfUpdater = new AppSelfUpdater(
            releaseFeed,
            new ReleaseCacheStore(Path.Combine(userData, "update-cache.json")),
            downloads,
            new IdleSelfUpdateGate(new SystemUpdateActivityProbe()),
            new MsiSelfUpdateInstaller(elevationModule.Elevation),
            settings,
            typeof(CliComposition).Assembly.GetName().Version ?? new Version(0, 0, 0),
            Path.Combine(userData, "update"),
            notifications);

        // Backup em nuvem/local (BLOCO-25): login por Device Flow com a sessão no DPAPI.
        var backupHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        var secrets = new DpapiSecureSettingsStore(Path.Combine(userData, "secure.dat"), new DpapiDataProtector());
        // Proxy personalizado (BLOCO-135): vale para todo HttpClient e para os processos filhos antes da primeira requisição.
        Task.Run(() => WinProvision.Core.Network.ProxyRuntime.ApplyAsync(settings, secrets)).GetAwaiter().GetResult();
        var gitHub = GitHubApiClient.ForGitHub(backupHttp);
        // Login único (Device Flow); a sessão salva é lida só quando alguém precisa dela.
        var gitHubSessions = new DpapiGitHubSessionStore(
            Path.Combine(userData, "auth", "github-session.dat"), new DpapiDataProtector());
        var gitHubAuth = new GitHubDeviceAuthService(backupHttp, gitHubSessions, GitHubOAuthClient.ClientIdFromBuildOrEnvironment());
        var gistBackups = new GitHubGistBackupService(gitHubAuth, gitHub, settings, new CliPackageBackupSource(packages),
            Path.Combine(userData, "gist"),
            (typeof(CliComposition).Assembly.GetName().Version ?? new Version(0, 0, 0)).ToString(3));
        var backupService = new BackupService(
            settings,
            new CliPackageBackupSource(packages),
            gitHubAuth,
            gistBackups,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "WinProvision"));
        var cloudBackupRunner = new CloudBackupRunner(backupService);

        // Perfis declarativos (BLOCO-264).
        var gate = new ElevationGate(elevationModule.Elevation, processRunner);
        var desktop = new WindowsDesktopShell();
        var profiles = new ProfileServices(
            new ProvisioningRunner(
                new ThemeApplier(registryService, desktop),
                new TaskbarApplier(registryService, desktop, gate, gate),
                new SystemSettingsApplier(registryService, gate, gate),
                new WallpaperApplier(registryService, desktop),
                new WallpaperLockPolicy(registryService),
                new TerminalSettingsApplier(),
                new AdvancedFeaturesApplier(registryService, gate, gate),
                desktop: desktop,
                machine: new MachineSettingsApplier(registryService, gate, gate),
                windows: new WindowsChangesApplier(registryService, gate, gate),
                lockImage: new LockScreenImageApplier(registryService, gate, gate),
                gate: gate,
                newUsers: new NewUsersApplier(gate, gate)),
            new GitHubProfileClient(backupHttp, gitHubAuth));

        var scheduler = new SchedulerService(
            new MaintenanceScheduleStore(Path.Combine(userData, "schedule.json")),
            new WindowsTaskRegistrar(processRunner, elevation),
            new BackgroundEfficiencyGuard(new ProcessEfficiencyController(), new SystemPowerStatusProbe()),
            clock: null,
            runners: new IMaintenanceTaskRunner[]
            {
                packageUpdater, selfUpdater, cloudBackupRunner,
                new LocalBackupRunner(backupService),
                new UpdateCheckRunner(packages, notifications),
                // Instaladores baixados para auto-update e cache LAN com mais de 7 dias.
                new CacheCleanupRunner([Path.Combine(userData, "update"), Path.Combine(userData, "lan")], TimeSpan.FromDays(7)),
            });

        return new CliServices(
            registry,
            packages,
            engines,
            provisioning,
            environment,
            toolsRoot,
            tools,
            logDirectory,
            executablePath,
            settings,
            logs,
            diagnostics,
            scheduler,
            selfUpdater,
            backupService,
            lan,
            GitHubAuth: gitHubAuth,
            Gists: gistBackups,
            Profiles: profiles,
            Leftovers: new LeftoverService(processRunner, elevationModule.Elevation,
                Path.Combine(userData, "Backup", "Leftovers"),
                new PendingLeftoverStore(Path.Combine(userData, "pending-leftovers.json"))),
            ManagerHealth: managerHealth,
            CatalogStatus: () => Directory.Exists(catalogCacheDirectory)
                ? catalogClient.Value.GetCachedStatus()
                : new CatalogCacheStatus(
                    HasCachedRoot: false,
                    IsSignatureValid: false,
                    AcceptedSequence: null,
                    CachedRootSequence: null,
                    GeneratedUtc: null,
                    PackageCount: null,
                    CacheTotalBytes: 0,
                    CacheEntryCount: 0))
        {
            Processes = processRunner,
            ProgressWindow = pipe => OpenProgressWindow(CollectionProgressChannel.Argument, pipe),
            SetupScreen = pipe => OpenProgressWindow(CollectionProgressChannel.SetupArgument, pipe),
            GuestTools = new VmGuestTools(registryService, processRunner),
            ElevatedAsAnotherUser = SessionUser.IsAnotherUser,
            IsAdministratorAccount = SessionUser.IsAdministratorAccount,
            Elevation = elevationModule.Elevation,
            KeepAwake = () => SleepBlocker.TryStart("WinProvision collection apply"),
        };
    }

    /// <summary>
    /// Abre o aplicativo instalado ao lado da CLI no modo de andamento. Pelo shell, para a janela não herdar a saída da CLI:
    /// quem lê essa saída (o primeiro logon e a retomada) ficaria esperando a janela fechar.
    /// </summary>
    private static bool OpenProgressWindow(string mode, string pipeName)
    {
        var app = Path.Combine(AppContext.BaseDirectory, "WinProvision.Gui.exe");
        if (!File.Exists(app))
            return false;

        try
        {
            var start = new System.Diagnostics.ProcessStartInfo(app) { UseShellExecute = true };
            start.ArgumentList.Add(mode);
            start.ArgumentList.Add(pipeName);
            using var process = System.Diagnostics.Process.Start(start);
            return process is not null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            return false;
        }
    }

    internal static CatalogClientOptions CreateCatalogClientOptions(
        string catalogCacheDirectory,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(catalogCacheDirectory);
        _ = getEnvironmentVariable;

#if DEBUG
        var readEnv = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        var baseUrl = CatalogClientOptions.DefaultBaseUrl;
        var allowLoopbackHttp = false;

        var devBaseUrlRaw = readEnv("WPN_CATALOG_DEV_BASEURL");
        if (!string.IsNullOrWhiteSpace(devBaseUrlRaw)
            && Uri.TryCreate(devBaseUrlRaw.Trim(), UriKind.Absolute, out var devUri)
            && string.Equals(devUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            && CatalogPathValidator.IsAllowedUrl(devUri, allowLoopbackHttp: true))
        {
            baseUrl = devUri;
            allowLoopbackHttp = true;
        }

        string? devPublicKeyPem = null;
        var devPubKeyFile = readEnv("WPN_CATALOG_DEV_PUBKEY_FILE");
        if (!string.IsNullOrWhiteSpace(devPubKeyFile) && File.Exists(devPubKeyFile.Trim()))
        {
            var pem = File.ReadAllText(devPubKeyFile.Trim());
            if (!string.IsNullOrWhiteSpace(pem))
                devPublicKeyPem = pem;
        }

        return new CatalogClientOptions
        {
            BaseUrl = baseUrl,
            CacheDirectory = catalogCacheDirectory,
            AllowDevelopmentLoopbackHttp = allowLoopbackHttp,
            DevelopmentPublicKeyPem = devPublicKeyPem,
        };
#else
        return new CatalogClientOptions
        {
            CacheDirectory = catalogCacheDirectory,
        };
#endif
    }

    /// <summary>
    /// Variável de ambiente tem prioridade; sem ela, usa o valor de <c>settings.json</c>. Ausência de ambos (ou
    /// arquivo ilegível) resulta em <c>null</c>, que mantém o recurso desabilitado com mensagem clara.
    /// </summary>
    private static string? ResolveSetting(string environmentName, JsonSettingsStore settings, Func<AppSettings, string?> read)
    {
        var fromEnvironment = Environment.GetEnvironmentVariable(environmentName);
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
            return fromEnvironment.Trim();

        var loaded = settings.LoadAsync().GetAwaiter().GetResult();
        return loaded.IsSuccess && loaded.Value is not null ? read(loaded.Value) : null;
    }
}
