using System.Text;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Process;
using WinProvision.Core.Tools;
using WinProvision.Extensions.WinPe;
using WinProvision.Extensions.WinPe.Agent;
using WinProvision.Extensions.WinPe.Disk;
using WinProvision.Extensions.WinPe.Ffu;
using WinProvision.Extensions.WinPe.Network;

namespace WinProvision.PeAgent;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        if (!TryParseArgs(args, out var options, out var showHelp, out var parseError))
        {
            Console.Error.WriteLine($"Erro nos argumentos: {parseError}");
            PrintUsage();
            return 2;
        }

        if (showHelp)
        {
            PrintUsage();
            return 0;
        }

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        var environment = new WindowsWinPeRuntimeEnvironment();
        var processRunner = new ProcessRunner();
        var fileSystem = RealWinPePartitionFileSystem.Instance;
        var diskProbe = new Win32WinPeDiskProbe();
        var partitionCollector = new WinPeOsPartitionCollector(processRunner, fileSystem);
        var stageRecoveryDetector = new WinPeStageRecoveryDetector(fileSystem);
        var ffuService = new WinPeFfuBackupService(processRunner);
        var imageApplier = new DismWinPeImageApplier(processRunner);
        var countdownGuard = new ConsoleWinPeCountdownGuard(SystemWinPeConsole.Instance);
        var postApplyService = new WinPePostApplyService(processRunner, fileSystem);
        var powerActionService = new WinPePowerActionService(processRunner, SystemWinPeConsole.Instance);
        var configLoader = new WinPeConfigLoader();

        var toolsDir = options.ToolsDirectory ?? Path.Combine(AppContext.BaseDirectory, "Tools");
        var toolRegistry = new ToolRegistry(toolsDir, pins: ToolPins.Official);

        using var httpHandler = new HttpClientHandler();
        using var httpClient = new HttpClient(httpHandler) { Timeout = TimeSpan.FromMinutes(5) };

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
            networkVerifier: (cfg, dryRun) =>
            {
                IWinPeSystemClock clock = dryRun
                    ? new ReadOnlyWinPeSystemClock()
                    : new WindowsWinPeSystemClock();
                var sntp = new SntpClockSync(clock, new UdpSntpClient(), httpClient, proxy: cfg.Network.Proxy);
                var initializer = new WinPeNetworkInitializer(processRunner, httpClient, clockSync: sntp);
                return initializer.InitializeAndVerifyAsync(cfg.Network, cancellationToken: cts.Token);
            },
            downloadImageIdentifier: async (cfg, ct) =>
            {
                var catalog = new WindowsImageCatalog(processRunner, httpClient);
                var images = await catalog.GetImagesAsync(cfg.Image.Download.Release, ct).ConfigureAwait(false);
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
            console: SystemWinPeConsole.Instance,
            interactiveSession: new ConsoleWinPeInteractiveSession(SystemWinPeConsole.Instance));

        var result = await orchestrator.RunAsync(options, cts.Token).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            Console.Error.WriteLine();
            Console.Error.WriteLine($"ERRO: {result.Message}");
            if (!string.IsNullOrWhiteSpace(result.LogFilePath))
                Console.Error.WriteLine($"Log salvo em: {result.LogFilePath}");
            Console.Error.WriteLine("O computador não será reiniciado automaticamente.");
        }

        return result.ExitCode;
    }

    private static bool TryParseArgs(
        string[] args,
        out WinPeAgentOptions options,
        out bool showHelp,
        out string? error)
    {
        var dryRun = false;
        string? configPath = null;
        string? logDir = null;
        string? toolsDir = null;
        showHelp = false;
        error = null;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "--dry-run":
                    dryRun = true;
                    break;
                case "--help" or "-h" or "/?":
                    showHelp = true;
                    break;
                case "--config":
                    if (i + 1 >= args.Length)
                    {
                        error = "Falta o caminho após --config.";
                        options = new WinPeAgentOptions();
                        return false;
                    }

                    configPath = args[++i];
                    break;
                case "--log-dir":
                    if (i + 1 >= args.Length)
                    {
                        error = "Falta o caminho após --log-dir.";
                        options = new WinPeAgentOptions();
                        return false;
                    }

                    logDir = args[++i];
                    break;
                case "--tools-dir":
                    if (i + 1 >= args.Length)
                    {
                        error = "Falta o caminho após --tools-dir.";
                        options = new WinPeAgentOptions();
                        return false;
                    }

                    toolsDir = args[++i];
                    break;
                default:
                    error = $"Argumento desconhecido: '{arg}'.";
                    options = new WinPeAgentOptions();
                    return false;
            }
        }

        options = new WinPeAgentOptions(
            DryRun: dryRun,
            ExplicitConfigPath: configPath,
            LogDirectory: logDir,
            ToolsDirectory: toolsDir);
        return true;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("WinProvision WinPE Agent (winpe-agent.exe)");
        Console.WriteLine("Uso: winpe-agent.exe [--dry-run] [--config <caminho>] [--log-dir <pasta>] [--tools-dir <pasta>]");
        Console.WriteLine("  --dry-run             Executa apenas validações de leitura, imprime o plano e não altera nada.");
        Console.WriteLine("  --config <caminho>    Caminho explícito para winpe-config.json.");
        Console.WriteLine("  --log-dir <pasta>     Pasta de saída para winprovision-pe.log e winprovision-pe.jsonl.");
        Console.WriteLine("  --tools-dir <pasta>   Pasta Tools/ contendo aria2 (padrão: Tools ao lado do executável).");
    }
}
