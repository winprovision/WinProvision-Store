using System.Globalization;
using WinProvision.Cli.Output;
using WinProvision.Cli.Parsing;
using WinProvision.Contracts.Operations;
using WinProvision.Platform.LanDistribution;
using WinProvision.Cli.Runtime;
using static WinProvision.Cli.Commands.CliContext;

namespace WinProvision.Cli.Commands;

/// <summary>Distribuição LAN.</summary>
internal sealed class LanCommands(CliContext context)
{
    private readonly CliServices services = context.Services;
    private readonly TextWriter stderr = context.Stderr;

    /// <summary>Distribuição LAN (BLOCO-27): peers, serve, send e pull. Toda a lógica de rede fica em <see cref="ILanDistributionService"/>.</summary>
    public async Task<int> LanAsync(CliArguments cli, CancellationToken ct)
    {
        var command = $"lan {cli.Subcommand}";
        var lan = services.Lan;
        if (lan is null)
            return EmitLanFailure(cli, command, OperationErrorCode.ProviderUnavailable, "distribuição LAN indisponível.");

        switch (cli.Subcommand)
        {
            case "peers":
            {
                var found = await lan.DiscoverAsync(ct);
                if (!found.IsSuccess || found.Value is null)
                    return EmitLanFailure(cli, command, found.ErrorCode, found.Message);

                var items = found.Value
                    .Select(peer => new CliItem("peer", null, peer.Info.Fingerprint[..Math.Min(12, peer.Info.Fingerprint.Length)],
                        peer.Info.Alias, null, null, peer.Info.Download ? "seed" : "receive", $"{peer.Address}:{peer.Info.Port}"))
                    .ToList();
                return context.Emit(cli, command, ExitCodes.Success, StatusName(OperationStatus.Success),
                    $"{items.Count} peer(s) encontrado(s).", items);
            }
            case "serve":
            {
                var port = cli.Value("port") is { } rawPort
                    ? int.Parse(rawPort, CultureInfo.InvariantCulture)
                    : LanProtocol.DefaultPort;
                var served = await lan.ServeAsync(new LanServeRequest(cli.Value("dir") ?? string.Empty, port, cli.Value("pin")),
                    message => stderr.WriteLine(message), ct);
                if (!served.IsSuccess)
                    return EmitLanFailure(cli, command, served.ErrorCode, served.Message);

                return context.Emit(cli, command, ExitCodes.Success, StatusName(OperationStatus.Success), "servidor LAN encerrado.",
                    [new CliItem("lan", null, "serve", null, null, null, "stopped", $"porta {served.Value}")]);
            }
            case "send":
            {
                var target = cli.Value("to")!;
                var files = SourceFilesOf(cli.Positional(0)!);
                if (files.Count == 0)
                    return EmitLanFailure(cli, command, OperationErrorCode.PackageNotFound, "nenhum arquivo para enviar nesse caminho.");

                OperationResult<LanSendResult> sent;
                using (var sendProgress = context.ProgressFor(cli, Path.GetFileName(files[0])))
                    sent = await lan.SendAsync(target, files, cli.Value("pin"), sendProgress, ct);
                if (!sent.IsSuccess || sent.Value is null)
                    return EmitLanFailure(cli, command, sent.ErrorCode, sent.Message);

                return context.Emit(cli, command, ExitCodes.Success, StatusName(OperationStatus.Success), sent.Message,
                    [new CliItem("transfer", null, target, null, null, null, "sent", $"{sent.Value.FilesSent} arquivo(s)")]);
            }
            default:
            {
                OperationResult<string> pulled;
                using (var pullProgress = context.ProgressFor(cli, cli.Positional(0)!))
                    pulled = await lan.PullAsync(cli.Value("from")!, cli.Positional(0)!, cli.Value("out"), cli.Value("pin"), pullProgress, ct);
                if (!pulled.IsSuccess || pulled.Value is null)
                    return EmitLanFailure(cli, command, pulled.ErrorCode, pulled.Message);

                return context.Emit(cli, command, ExitCodes.Success, StatusName(OperationStatus.Success), pulled.Message,
                    [new CliItem("file", null, pulled.Value, Path.GetFileName(pulled.Value), null, null, "verified", null)]);
            }
        }
    }

    /// <summary>Arquivo único, ou os arquivos do primeiro nível de uma pasta (ordem ordinal). Caminho inexistente resulta em lista vazia.</summary>
    private static List<string> SourceFilesOf(string path)
    {
        if (File.Exists(path))
            return [path];
        if (!Directory.Exists(path))
            return [];

        return Directory.EnumerateFiles(path)
            .OrderBy(file => Path.GetFileName(file), StringComparer.Ordinal)
            .ToList();
    }

    private int EmitLanFailure(CliArguments cli, string command, OperationErrorCode code, string? message)
    {
        var text = message ?? "falha na operação LAN.";
        return context.Emit(cli, command, ExitCodes.Failure, StatusFor(ExitCodes.Failure), text, null,
            [new CliFailure("lan", code.ToString(), text)]);
    }
}
