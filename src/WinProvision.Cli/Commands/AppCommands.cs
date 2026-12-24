using System.Globalization;
using WinProvision.Cli.Output;
using WinProvision.Cli.Parsing;
using WinProvision.Core.Ipc;

namespace WinProvision.Cli.Commands;

/// <summary><c>app</c>: consulta o WinProvision Store aberto, quando ele libera a API em segundo plano.</summary>
internal sealed class AppCommands(CliContext context)
{
    public async Task<int> AppAsync(CliArguments cli, CancellationToken ct)
    {
        var action = cli.Subcommand!;
        var send = context.Services.AppChannel ?? ((command, token) => AppChannel.SendAsync(command, "", AppChannel.DefaultPipeName, token));
        var reply = await send(action, ct);
        if (reply is not { Ok: true })
        {
            var message = reply?.Error == "disabled"
                ? "a API em segundo plano está desligada. Ligue em Configurações → Experimentais, ou use 'winprovision config set interface.backgroundApi true' e reabra o aplicativo."
                : "o WinProvision Store não está aberto ou não respondeu.";
            return context.Emit(cli, $"app {action}", ExitCodes.Failure, "failed", null, null,
                [new CliFailure("app", reply?.Error ?? "NotRunning", message)]);
        }

        var updates = reply.Updates ?? [];
        var items = action switch
        {
            AppChannel.Updates => updates.Select(update => new CliItem(
                "update", update.Provider, update.Id, update.Name, update.Version, update.Available, null, null)).ToList(),
            AppChannel.Status =>
            [
                Status("versão", reply.Version),
                Status("operações em andamento", reply.Operations?.ToString(CultureInfo.InvariantCulture)),
                Status("atualizações", updates.Count.ToString(CultureInfo.InvariantCulture)),
            ],
            _ => new List<CliItem>(),
        };
        return context.Emit(cli, $"app {action}", ExitCodes.Success, "success", null, items);
    }

    private static CliItem Status(string id, string? value) => new("app", null, id, null, null, null, "info", value);
}
