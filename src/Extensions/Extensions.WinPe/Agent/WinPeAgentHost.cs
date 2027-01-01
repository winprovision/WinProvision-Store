using System.Collections.Concurrent;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Process;
using WinProvision.Core.Tools;
using WinProvision.Extensions.WinPe.Disk;
using WinProvision.Extensions.WinPe.Ffu;
using WinProvision.Extensions.WinPe.Network;

namespace WinProvision.Extensions.WinPe.Agent;

/// <summary>Monta o agente com as implementações reais. Usado pelo agente de console e pela interface do WinPE.</summary>
public sealed class WinPeAgentHost : IDisposable
{
    private readonly HttpClient _httpClient;

    private WinPeAgentHost(WinPeAgentOrchestrator orchestrator, HttpClient httpClient)
    {
        Orchestrator = orchestrator;
        _httpClient = httpClient;
    }

    public WinPeAgentOrchestrator Orchestrator { get; }

    public static WinPeAgentHost Create(
        WinPeAgentOptions options,
        IWinPeConsole console,
        IWinPeCountdownGuard countdownGuard,
        IWinPeInteractiveSession interactiveSession,
        Action<string>? onStageStarted = null,
        WinPeAgentObserver? observer = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(console);

        var environment = new WindowsWinPeRuntimeEnvironment();
        var processRunner = new ProcessRunner();
        var fileSystem = RealWinPePartitionFileSystem.Instance;
        var diskProbe = new Win32WinPeDiskProbe();
        var partitionCollector = new WinPeOsPartitionCollector(processRunner, fileSystem);
        var stageRecoveryDetector = new WinPeStageRecoveryDetector(fileSystem);
        var ffuService = new WinPeFfuBackupService(processRunner);
        var imageApplier = new DismWinPeImageApplier(processRunner);
        var postApplyService = new WinPePostApplyService(processRunner, fileSystem);
        var powerActionService = new WinPePowerActionService(processRunner, console);
        var configLoader = new WinPeConfigLoader();

        var toolsDir = options.ToolsDirectory ?? Path.Combine(AppContext.BaseDirectory, "Tools");
        var toolRegistry = new ToolRegistry(toolsDir, pins: ToolPins.Official);

        var httpClient = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };

        // Um catálogo por versão: a tela de sistema e a identificação da imagem usam o mesmo.
        var catalogs = new ConcurrentDictionary<string, IReadOnlyList<WindowsImage>>(StringComparer.OrdinalIgnoreCase);
        async Task<OperationResult<IReadOnlyList<WindowsImage>>> LoadCatalogAsync(WindowsReleaseInfo release, CancellationToken ct)
        {
            if (catalogs.TryGetValue(release.Id, out var cached))
                return OperationResults.Ok(cached);

            var images = await new WindowsImageCatalog(processRunner, httpClient).GetImagesAsync(release, ct).ConfigureAwait(false);
            if (images.IsSuccess && images.Value is not null)
                catalogs[release.Id] = images.Value;
            return images;
        }

        var orchestrator = new WinPeAgentOrchestrator(
            environment: environment,
            configLoader: configLoader,
            diskProbe: diskProbe,
            partitionCollector: partitionCollector,
            stageRecoveryDetector: stageRecoveryDetector,
            ffuBackupService: ffuService,
            imageApplier: imageApplier,
            countdownGuard: countdownGuard,
            postApplyService: postApplyService,
            powerActionService: powerActionService,
            processRunner: processRunner,
            partitionFileSystem: fileSystem,
            networkVerifier: (cfg, dryRun, progress) =>
            {
                IWinPeSystemClock clock = dryRun
                    ? new ReadOnlyWinPeSystemClock()
                    : new WindowsWinPeSystemClock();
                var sntp = new SntpClockSync(clock, new UdpSntpClient(), httpClient, proxy: cfg.Network.Proxy);
                var initializer = new WinPeNetworkInitializer(processRunner, httpClient, clockSync: sntp);
                return initializer.InitializeAndVerifyAsync(cfg.Network, progress, cancellationToken);
            },
            downloadImageIdentifier: async (cfg, ct) =>
            {
                var images = await LoadCatalogAsync(cfg.Image.Download.ToReleaseInfo(), ct).ConfigureAwait(false);
                if (!images.IsSuccess || images.Value is null)
                    return OperationResults.Fail<WindowsImage>(images.ErrorCode, images.Message ?? "Falha ao obter o catálogo do Windows.");

                return WindowsImageCatalog.SelectImage(
                    images.Value,
                    cfg.Image.Download.LanguageCode,
                    cfg.Image.Download.Architecture,
                    cfg.Image.Download.EditionId);
            },
            downloaderFactory: cfg => new WindowsImageDownloader(
                toolRegistry,
                processRunner,
                httpClient,
                cfg.Network.Proxy,
                Path.Combine(options.LogDirectory ?? environment.DefaultLogDirectory, "temp")),
            console: console,
            onStageStarted: onStageStarted,
            interactiveSession: interactiveSession,
            observer: observer,
            catalogLoader: (_, release, ct) => LoadCatalogAsync(release, ct));

        return new WinPeAgentHost(orchestrator, httpClient);
    }

    public void Dispose() => _httpClient.Dispose();
}
