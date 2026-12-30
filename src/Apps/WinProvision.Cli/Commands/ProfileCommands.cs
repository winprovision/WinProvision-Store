using WinProvision.Cli.Output;
using WinProvision.Cli.Parsing;
using WinProvision.Contracts.Operations;
using WinProvision.Providers.Provisioning.Profile;

namespace WinProvision.Cli.Commands;

/// <summary><c>winprovision apply &lt;fonte&gt;</c> e <c>winprovision profile validate</c>.</summary>
internal sealed class ProfileCommands(CliContext context)
{
    private const string Source = "profile";

    public async Task<int> ApplyAsync(CliArguments cli, CancellationToken ct)
    {
        const string command = "apply";
        var services = context.Services.Profiles;
        if (services is null)
            return Fail(cli, command, ExitCodes.Failure, OperationErrorCode.ProviderUnavailable, "motor de provisionamento indisponível.");

        var source = cli.Positional(0)!;
        IProfileSource profileSource;
        if (GitHubProfileSource.TryParseGist(source, out var gistId))
            profileSource = new GitHubProfileSource(gistId, services.GitHub);
        else if (source.StartsWith("http", StringComparison.OrdinalIgnoreCase) && source.Contains("://", StringComparison.Ordinal))
            return Fail(cli, command, ExitCodes.Usage, OperationErrorCode.InvalidArgument,
                "a única URL aceita é a de um Gist (https://gist.github.com/...).");
        else
            profileSource = new LocalProfileSource(source);

        var loaded = await profileSource.LoadAsync(ct);
        if (!loaded.IsSuccess || loaded.Value is null)
            return Fail(cli, command, ExitCodes.From(loaded), loaded.ErrorCode, loaded.Message ?? "perfil inválido.");

        var progress = context.ProgressFor(cli, Path.GetFileName(source));
        var report = await services.Runner.RunAsync(loaded.Value, cli.Has("dry-run"), progress, ct);
        progress?.Dispose();
        var items = report.Steps
            .Select(step => new CliItem("step", Source, step.Name, null, null, null, step.Warning ? "Warning" : step.Status.ToString(),
                $"{step.Message} ({step.DurationMs} ms)"))
            .ToList();
        var failures = report.Steps
            .Where(step => step.Status == ProvisioningStepStatus.Failed)
            .Select(step => new CliFailure(step.Name, nameof(OperationErrorCode.Unknown), step.Message))
            .ToList();
        var exitCode = !report.Succeeded ? ExitCodes.Failure : report.HasWarnings ? ExitCodes.Partial : ExitCodes.Success;
        var message = report.DryRun
            ? "Simulação concluída: nada foi alterado."
            : !report.Succeeded ? "Perfil aplicado com falhas."
            : report.HasWarnings ? "Perfil aplicado PARCIALMENTE: veja as etapas com aviso." : "Perfil aplicado.";
        return context.Emit(cli, command, exitCode, CliContext.StatusFor(exitCode), message, items, failures);
    }

    public async Task<int> ProfileAsync(CliArguments cli, CancellationToken ct)
    {
        const string command = "profile validate";
        var loaded = await new LocalProfileSource(cli.Positional(0)!).LoadAsync(ct);
        return loaded.IsSuccess
            ? context.Emit(cli, command, ExitCodes.Success, CliContext.StatusFor(ExitCodes.Success), "Perfil válido.")
            : Fail(cli, command, ExitCodes.Usage, loaded.ErrorCode, loaded.Message!);
    }

    private int Fail(CliArguments cli, string command, int exitCode, OperationErrorCode code, string message) =>
        context.Emit(cli, command, exitCode, CliContext.StatusFor(exitCode), null, null,
            [new CliFailure(Source, code.ToString(), message)]);
}
