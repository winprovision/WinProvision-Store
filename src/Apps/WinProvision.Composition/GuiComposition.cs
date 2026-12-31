using WinProvision.Platform.Leftovers;
using WinProvision.Providers.WinGet.ComCatalog;
using WinProvision.Providers.WinGet.ComInstaller;
using WinProvision.Providers.WinGet.Interop.Com;
using WinProvision.Contracts.Execution;
using WinProvision.Contracts.Packages;
using WinProvision.Contracts.Auth;
using WinProvision.Contracts.Gist;
using WinProvision.Contracts.Health;
using WinProvision.Contracts.Diagnostics;
using WinProvision.Contracts.Extensions;
using WinProvision.Extensions.AgentSkills;
using WinProvision.Extensions.Drivers;
using WinProvision.Contracts.Git;
using WinProvision.Extensions.GitRepositories.Services;
using WinProvision.Extensions.WindowsUpdate;
using WinProvision.Contracts.Notifications;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Scheduling;
using WinProvision.Contracts.Settings;
using WinProvision.Contracts.Sync;
using WinProvision.Orchestration;
using WinProvision.Core.Diagnostics;
using WinProvision.Core.Download;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using WinProvision.Core.Security;
using WinProvision.Core.Storage;
using WinProvision.Core.Tools;
using WinProvision.Core.WindowsApi;
using WinProvision.Engine.Base.NuGet;
using WinProvision.Engine.Base.Bundles;
using WinProvision.Platform.CloudBackup;
using WinProvision.Platform.CloudSync;
using WinProvision.Platform.GitHubAuth;
using WinProvision.Platform.LanDistribution;
using WinProvision.Platform.Logs;
using WinProvision.Platform.AutoUpdate;
using WinProvision.Contracts.Updates;
using WinProvision.Contracts.WinPe;
using WinProvision.Extensions.WinPe;
using WinProvision.Extensions.WinPe.Build;
using WinProvision.Extensions.WinPe.Disk;
using WinProvision.Providers.Provisioning.Unattend;
using WinProvision.Platform.Notifications;
using WinProvision.Platform.Scheduler;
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

namespace WinProvision.Composition;

/// <summary>
/// Serviços já compostos que a GUI consome. A GUI nunca referencia <c>Providers/*</c> nem <c>Platform/*</c> diretamente:
/// recebe apenas estas peças (BLOCO-35).
/// </summary>
public sealed record GuiServices(
    MultiProviderOrchestrator Packages,
    IEngineManagement Engines,
    ProvisioningOrchestrator Provisioning,
    ILanDistributionService Lan,
    ILogReader Logs,
    IDiagnosticsExporter Diagnostics,
    ISettingsStore Settings,
    IElevationCache ElevationCache,
    ISchedulerService Scheduler,
    IBackupService Backup,
    string CliExecutablePath,
    INotificationService Notifications,
    Func<AutoUpdateSettings, bool> DeferAutoUpdates,
    Func<MaintenanceTaskKind, Task<OperationResult>> RunMaintenanceTask,
    ISystemUpdatesExtension SystemUpdates,
    IDriverUpdatesExtension Drivers,
    IGitWorkspaceService GitRepositories,
    IGitHubRepoProvider GitHubRepositories,
    AgentSkillsService AgentSkills,
    IReadOnlyList<IAgentPluginService> AgentPlugins,
    IAppSelfUpdater SelfUpdater,
    Func<string?> TakeReleaseNotes,
    ISecureSettingsStore Secrets,
    IGitHubAuthService GitHubAuth,
    IGitHubSessionStore GitHubSessions,
    IGistBackupService GistBackups,
    ProvisioningRunner ProfileRunner,
    IProfileGitHubClient ProfileGitHub,
    ICloudSyncService CloudSync,
    string ProfilesDirectory,
    IManagerHealthService ManagerHealth,
    IWinPeEnvironmentDetector WinPeDetector,
    IWinPePrerequisiteInstaller WinPeInstaller,
    ILeftoverService? Leftovers = null,
    IWinPeAutonomousMediaClient? WinPeMediaClient = null,
    IWinPeProvisioningAnswerFileService? WinPeAnswerFileService = null,
    IWinPeUsbMediaCreator? WinPeUsbMediaCreator = null,
    AppCollectionLauncher? AppLauncher = null,
    OfficialInstallerProvider? OfficialInstaller = null);

/// <summary>
/// Raiz de composição da GUI. Espelha <c>CliComposition</c>: cada motor é criado sob demanda (<see cref="Lazy{T}"/>), e o
/// mesmo objeto é usado pelo registro, pela gestão de motores (saúde, reparo, fontes) e pelo orquestrador de pacotes.
/// </summary>
public static class GuiComposition
{
    public static GuiServices Create(string appDirectory, Func<bool>? preferPinget = null, Func<bool>? isAppOnScreen = null,
        Func<PackageBundle, PackageBundle>? decorateBackup = null, Func<bool>? preferCom = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appDirectory);

        var toolsRoot = Path.Combine(appDirectory, "Tools");
        var tools = new ToolRegistry(toolsRoot, pins: ToolPins.Official);
        var userData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinProvision");
        var settings = new JsonSettingsStore(Path.Combine(userData, "settings.json"));
        var logDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "WinProvision", "Logs");
        // Task.Run evita travar a thread da interface na leitura síncrona. Arquivo ilegível usa os padrões.
        var logPreferences = Task.Run(() => settings.LoadAsync()).GetAwaiter().GetResult().Value?.Logs ?? new LogSettings();
        LogSanitizer.HiddenUserName = logPreferences.RedactUsername ? Environment.UserName : null;
        var logHub = new LogHub(logDirectory, logPreferences.MaxMegabytes * 1024L * 1024, logPreferences.BackupCount);
        AppLog.Initialize(logHub.For(LogSources.App));
        var environment = new ExecutionEnvironment();
        var elevationModule = ElevationModule.Create(environment, tools, settings, () => Environment.UserInteractive,
            logger: logHub.For(LogSources.App));
        var processRunner = elevationModule.ProcessRunner;
        var elevation = elevationModule.Elevation;
        var downloads = logHub.Downloads(new DownloadService(tools, processRunner));
        var registryService = new WindowsRegistryService();

        var managerPaths = new SettingsManagerPathResolver(settings);

        // WinGet
        var winGetFiles = new SystemWinGetFileProbe();
        var winGetClient = new WinGetClient(logHub.Manager(LogSources.WinGet, processRunner), tools, winGetFiles);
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
            environment) { ComCatalog = new WinGetComCatalog(comFactory), ComInstaller = comInstaller, PreferCom = preferCom, KeepDownloadedManifest = () => optionsStore.LoadBehavior(ProviderIds.WinGet).DownloadFullManifest, PreferPinget = preferPinget, CustomExecutable = ct => managerPaths.GetCustomPathAsync("winget", ct), DownloadPolicy = new SettingsInstallerDownloadPolicy(settings) });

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

        var packages = new MultiProviderOrchestrator(
            registry, new OperationHistory(filePath: Path.Combine(userData, "operation-history.json")));
        var managerHealth = new ManagerHealthStore(Path.Combine(userData, "manager-health.json"));
        packages.Health = managerHealth;
        // Opções de instalação: salvas por pacote, aplicadas a toda operação (interface, CLI e tarefas agendadas).
        packages.InstallOptions = new InstallOptionsPipeline(
            optionsStore,
            processRunner,
            async token => (await settings.LoadAsync(token).ConfigureAwait(false)).Value?.InstallOptions ?? new InstallOptionsSettings());

        var engines = new EngineManagement(registry, winGet, store, chocolatey, windowsPowerShell, powerShell7);

        // ODT: localizado em disco ou instalado pelo mesmo caminho de pacotes dos perfis.
        var packageApplier = new ProfilePackageApplier(
            packages,
            new Dictionary<string, Func<IProgress<OperationProgress>?, CancellationToken, Task<OperationResult>>>(StringComparer.OrdinalIgnoreCase)
            {
                [ProviderIds.WinGet] = (progress, ct) => winGet.Value.ProvisionAsync(progress, ct),
                [ProviderIds.Chocolatey] = (progress, ct) => chocolatey.Value.ProvisionAsync(progress, ct),
                [ProviderIds.MicrosoftStore] = (progress, ct) => store.Value.ProvisionAsync(progress, ct),
            },
            checkNetwork: _ => Task.FromResult(System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable()));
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
            official: new OdtOfficialDownload(processRunner, elevation));
        var officeInstaller = new OfficeInstaller(downloads, processRunner, elevation: elevation, provisioner: odt);
        var provisioning = new ProvisioningOrchestrator(
            officeInstaller,
            registryService,
            odt: odt,
            uninstaller: new OfficeUninstaller(registryService, processRunner, new GetHelpCmdSource(), elevation));

        // LAN (BLOCO-35): descoberta, serve e envio/recebimento usando as mesmas pastas da CLI.
        var lanIdentity = LanNodeIdentity.CreateSecure(Environment.MachineName, "WinProvision",
            Path.Combine(userData, "lan", "identity.bin"), new DpapiDataProtector());
        var lanRegistry = new LanPeerRegistry(TimeSpan.FromMinutes(2));
        var lanClient = new LanTransferClient(LanTransferClient.CreateHttpClient(lanRegistry, lanIdentity));
        var lan = new LanDistributionService(lanIdentity, lanRegistry, lanClient, Path.Combine(userData, "lan"));

        // Configurações (BLOCO-36): mesmas preferências e segredos da CLI, lidos de %LOCALAPPDATA%\WinProvision.

        // Agendador: registra/remove tarefas no Task Scheduler apontando para o winprovision.exe ao lado da GUI.
        // A GUI só habilita/desabilita tarefas; a execução em si é do processo da CLI, então não há runners aqui.
        var cliExecutable = Path.Combine(appDirectory, "winprovision.exe");
        var scheduler = new SchedulerService(
            new MaintenanceScheduleStore(Path.Combine(userData, "schedule.json")),
            new WindowsTaskRegistrar(processRunner, elevation),
            new BackgroundEfficiencyGuard(new ProcessEfficiencyController(), new SystemPowerStatusProbe()),
            clock: null,
            runners: []);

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
        var gistBackups = new GitHubGistBackupService(gitHubAuth, gitHub, settings, new GuiPackageBackupSource(packages, decorateBackup),
            Path.Combine(userData, "gist"),
            (typeof(GuiComposition).Assembly.GetName().Version ?? new Version(0, 0, 0)).ToString(3));
        var backupService = new BackupService(
            settings,
            new GuiPackageBackupSource(packages, decorateBackup),
            gitHubAuth,
            gistBackups,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "WinProvision"));

        // Atualização do próprio app: a mesma cadeia da CLI, para o botão "Verificar agora".
        var releaseApi = Environment.GetEnvironmentVariable("WINPROVISION_RELEASE_API") is { Length: > 0 } fromEnvironment
            ? fromEnvironment
            : Task.Run(() => settings.LoadAsync()).GetAwaiter().GetResult().Value?.AutoUpdate.ReleaseApiUrl ?? GitHubReleaseFeed.DefaultUrl;
        IReleaseFeed releaseFeed = Uri.TryCreate(releaseApi, UriKind.Absolute, out var releaseUri) && releaseUri.Scheme == Uri.UriSchemeHttps
            ? new GitHubReleaseFeed(new HttpClient(), releaseUri,
                async ct => (await settings.LoadAsync(ct)).Value?.AutoUpdate.IncludePrerelease == true)
            : new UnconfiguredReleaseFeed();
        var selfUpdater = new AppSelfUpdater(
            releaseFeed,
            new ReleaseCacheStore(Path.Combine(userData, "update-cache.json")),
            downloads,
            new IdleSelfUpdateGate(new SystemUpdateActivityProbe()),
            new MsiSelfUpdateInstaller(elevation),
            settings,
            typeof(GuiComposition).Assembly.GetName().Version ?? new Version(0, 0, 0),
            Path.Combine(userData, "update"));

        var desktop = new WindowsDesktopShell();

        // Sync automático no repositório privado (BLOCO-274): mesmo login do GitHub das demais funções.
        var profilesDirectory = Path.Combine(userData, "ProvisioningProfiles");
        var cloudSync = new CloudSyncService(
            new GitHubSyncRepository(new HttpClient { Timeout = TimeSpan.FromMinutes(5) }, gitHubAuth),
            gitHubAuth,
            new CloudSyncFolders(profilesDirectory, Path.Combine(userData, "collections"),
                Path.Combine(userData, "office"), Path.Combine(userData, "sync")));
        // Voltou a conexão: envia o que ficou pendente.
        System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged += (_, e) =>
        {
            if (e.IsAvailable)
                cloudSync.NotifyChanged();
        };

        var winPeDetector = new WinPeEnvironmentDetector(registryService);
        // Criação preguiçosa: mantém o WinGetOrchestrator sem instanciar até que o usuário instale ou repare o WinPE.
        var winPeInstaller = new WinPePrerequisiteInstaller(
            new LazyWinPePackageInstaller(() => new WinPeWinGetPackageInstaller(winGet.Value)));
        var winPeMediaClient = new WinPeElevatedMediaClient(
            elevation,
            processRunner,
            () => File.Exists(cliExecutable) ? cliExecutable : null,
            Path.Combine(userData, "winpe-ipc"));
        var winPeAnswerFileService = new WinPeProvisioningAnswerFileService(
            Path.Combine(userData, "unattend-plan.dat"),
            new DpapiDataProtector());
        var winPeUsbMediaCreator = new WinPeUsbMediaCreator(
            processRunner,
            environment,
            new Win32WinPeDiskProbe(),
            RealWinPeBuildFileSystem.Instance,
            new RealWinPeUsbHostContext(registryService));

        var gate = new ElevationGate(elevation, processRunner);
        return new GuiServices(
            packages,
            engines,
            provisioning,
            lan,
            new LogReaderService(logDirectory),
            new DiagnosticsBundleExporter(logDirectory, toolsRoot),
            settings,
            elevationModule.Cache,
            scheduler,
            backupService,
            cliExecutable,
            new WindowsNotificationService(
                settings,
                environment,
                new UserNotificationStateProbe(),
                new ShellNotificationSink(TimeSpan.FromSeconds(8)),
                isAppOnScreen),
            ShouldDeferAutoUpdates,
            kind => RunMaintenanceTaskAsync(processRunner, cliExecutable, kind),
            // Extensões: cada uma é um projeto isolado e só faz algo quando a página é usada.
            new SystemUpdatesExtension(processRunner, elevation),
            new DriverUpdatesExtension(processRunner, elevation),
            new GitWorkspaceService(Path.Combine(userData, "git-repositories.json")),
            new GitHubRepoProvider(backupHttp, gitHubAuth),
            new AgentSkillsService(),
            [new ClaudePluginService(), new CodexPluginService(), new CursorPluginService(), new CopilotPluginService()],
            selfUpdater,
            () => AppSelfUpdater.TakeReleaseNotes(Path.Combine(userData, "update"),
                typeof(GuiComposition).Assembly.GetName().Version ?? new Version(0, 0, 0)),
            secrets,
            gitHubAuth,
            gitHubSessions,
            gistBackups,
            // Perfis declarativos (BLOCO-265): os mesmos aplicadores da CLI.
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
            new GitHubProfileClient(backupHttp, gitHubAuth),
            cloudSync,
            profilesDirectory,
            Leftovers: new LeftoverService(processRunner, elevation, Path.Combine(userData, "Backup", "Leftovers"),
                new PendingLeftoverStore(Path.Combine(userData, "pending-leftovers.json"))),
            ManagerHealth: managerHealth,
            WinPeDetector: winPeDetector,
            WinPeInstaller: winPeInstaller,
            WinPeMediaClient: winPeMediaClient,
            WinPeAnswerFileService: winPeAnswerFileService,
            WinPeUsbMediaCreator: winPeUsbMediaCreator,
            AppLauncher: new AppCollectionLauncher(elevation, processRunner, cliExecutable, Path.Combine(userData, "app-apply"),
                SessionUser.IsAdministratorAccount),
            // MSI que Gerar mídia leva quando a pessoa não escolhe um: só a release oficial desta versão.
            OfficialInstaller: new OfficialInstallerProvider(new HttpClient(), downloads,
                typeof(GuiComposition).Assembly.GetName().Version ?? new Version(0, 0, 0),
                Path.Combine(userData, "media-installer")));
    }

    /// <summary>"Executar agora": a tarefa roda no processo da CLI, o mesmo que o agendador dispara.</summary>
    private static async Task<OperationResult> RunMaintenanceTaskAsync(IProcessRunner runner, string cliExecutable, MaintenanceTaskKind kind)
    {
        try
        {
            var run = await runner.RunAsync(new ProcessRunOptions(cliExecutable, ["schedule", "run", MaintenanceTaskNames.Name(kind)],
                Timeout: TimeSpan.FromHours(2))).ConfigureAwait(false);
            return run.ExitCode == 0
                ? OperationResult.Ok()
                : OperationResult.Fail(OperationErrorCode.ProcessNonZeroExit, $"a tarefa terminou com o código {run.ExitCode}.", run.ExitCode);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            return OperationResult.Fail(OperationErrorCode.ProcessLaunchFailed, $"não foi possível executar o winprovision.exe: {ex.Message}");
        }
    }

    /// <summary>Restrições escolhidas em Manutenção agendada: bateria, economia de bateria e conexão limitada.</summary>
    private static bool ShouldDeferAutoUpdates(AutoUpdateSettings preferences)
    {
        var power = new SystemPowerStatusProbe();
        return preferences.IsBlocked(power.Query() is { IsSuccess: true, Value: PowerSource.Battery },
            power.IsBatterySaverOn(), SystemPowerStatusProbe.IsNetworkMetered());
    }

    private sealed class LazyWinPePackageInstaller(Func<IWinPePackageInstaller> factory) : IWinPePackageInstaller
    {
        private readonly Lazy<IWinPePackageInstaller> _inner = new(factory);

        public Task<OperationResult> InstallPackageAsync(
            string packageId,
            string version,
            string? overrideArguments = null,
            IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            _inner.Value.InstallPackageAsync(packageId, version, overrideArguments, progress, cancellationToken);
    }

}
