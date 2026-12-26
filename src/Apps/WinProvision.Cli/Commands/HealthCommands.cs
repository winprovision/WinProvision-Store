using System.Globalization;
using WinProvision.Cli.Output;
using WinProvision.Cli.Parsing;
using WinProvision.Cli.Runtime;
using WinProvision.Contracts.Health;

namespace WinProvision.Cli.Commands;

/// <summary><c>health</c>: integridade dos gerenciadores a partir do histórico das listagens.</summary>
internal sealed class HealthCommands(CliContext context)
{
    private readonly CliServices services = context.Services;

    public async Task<int> HealthAsync(CliArguments cli, CancellationToken ct)
    {
        if (services.ManagerHealth is not { } health)
        {
            context.Stderr.WriteLine("Integridade dos gerenciadores indisponível.");
            return ExitCodes.Failure;
        }

        if (cli.Has("check"))
        {
            using (context.StartActivity(cli, "Verificando saúde dos gerenciadores"))
            {
                // As listagens registram o próprio desfecho no histórico.
                await services.Packages.GetInstalledAsync(cancellationToken: ct);
                await services.Packages.GetUpgradesAsync(cancellationToken: ct);
            }
        }

        var reports = services.Packages.EnabledProviderIds().Select(id => health.Evaluate(id)).ToList();
        var items = reports.Select(report => new CliItem(
            "health", null, report.ProviderId, null, null, null, StateCode(report), Describe(report))).ToList();

        var code = reports.Any(report => report.NeedsAttention) ? ExitCodes.Failure : ExitCodes.Success;
        return context.Emit(cli, "health", code, code == ExitCodes.Success ? "success" : "failed", null, items);
    }

    private static string StateCode(ManagerHealthReport report) => report.State switch
    {
        ManagerHealthState.Healthy => "ok",
        ManagerHealthState.Failing => report.NeedsAttention ? "fail" : "warn",
        ManagerHealthState.Malfunctioning => "fail",
        ManagerHealthState.Disabled => "disabled",
        ManagerHealthState.NotFound => "missing",
        _ => "unknown",
    };

    private static string Describe(ManagerHealthReport report) => report.State switch
    {
        ManagerHealthState.Healthy => "últimas listagens concluídas",
        ManagerHealthState.Failing => string.Create(CultureInfo.InvariantCulture,
            $"{ListingName(report.FailingListing)}: {report.ConsecutiveFailures} falha(s) seguida(s): {report.Reason}"),
        ManagerHealthState.Malfunctioning => "não listou nenhum pacote instalado",
        ManagerHealthState.Disabled => "desativado",
        ManagerHealthState.NotFound => "não encontrado",
        _ => "ainda não verificado; use --check",
    };

    private static string ListingName(ManagerListingKind? kind) => kind switch
    {
        ManagerListingKind.Search => "busca",
        ManagerListingKind.Installed => "instalados",
        _ => "atualizações",
    };
}
