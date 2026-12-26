using System.Text;
using WinProvision.Contracts.WinPe;
using WinProvision.Extensions.WinPe.Agent;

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

        var console = SystemWinPeConsole.Instance;
        using var host = WinPeAgentHost.Create(
            options,
            console,
            new ConsoleWinPeCountdownGuard(console),
            new ConsoleWinPeInteractiveSession(console),
            cancellationToken: cts.Token);

        var result = await host.Orchestrator.RunAsync(options, cts.Token).ConfigureAwait(false);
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
