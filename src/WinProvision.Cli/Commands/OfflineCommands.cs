using WinProvision.Cli.Output;
using WinProvision.Cli.Parsing;
using WinProvision.Cli.Runtime;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Contracts.Providers;
using WinProvision.Extensions.OfflinePackage;
using WinProvision.Orchestration;
using static WinProvision.Cli.Commands.CliContext;
using static WinProvision.Cli.Runtime.CliRunner;

namespace WinProvision.Cli.Commands;

/// <summary><c>offline install</c>: instala um pacote offline, sem rede (BLOCO-465).</summary>
internal sealed class OfflineCommands(CliContext context)
{
    private const string Command = "offline install";

    public async Task<int> InstallAsync(CliArguments cli, CancellationToken ct)
    {
        var zipPath = Path.GetFullPath(cli.Positional(0)!);
        if (!File.Exists(zipPath) && !Directory.Exists(zipPath))
            return Refuse(cli, ExitCodes.Usage, zipPath, OperationErrorCode.InvalidArgument, "arquivo não encontrado.");

        var resolved = context.Services.Registry.Resolve(ProviderIds.InstallerPackages);
        if (resolved.Value is not IPackageFileInstaller installer)
            return Refuse(cli, ExitCodes.Failure, ProviderIds.InstallerPackages, OperationErrorCode.ProviderUnavailable, resolved.Message ?? "Installer packages indisponível.");

        context.Stderr.WriteLine("Conferindo o pacote...");
        var opened = await OfflinePackageReader.OpenAsync(zipPath, ct);
        if (opened.Value is null)
            return Refuse(cli, ExitCodes.Failure, zipPath, opened.ErrorCode, opened.Message!);

        using var package = opened.Value;
        var planned = await OfflinePackageInstallation.PlanAsync(package, installer.InspectFileAsync, ct);
        if (planned.Value is not { } steps)
            return Refuse(cli, ExitCodes.Failure, zipPath, planned.ErrorCode, planned.Message!);

        var allowUnsigned = cli.Has("allow-unsigned");
        foreach (var step in steps)
        {
            var signature = step.File.Signer is { } signer ? $"assinado por {signer}" : "SEM ASSINATURA";
            context.Stderr.WriteLine($"  {(step.IsDependency ? "dependência" : "programa   ")}  {step.File.Name} {step.File.Version} | {step.File.Publisher ?? "publicador não informado"} | {signature}{(step.File.Installed ? " | já instalado" : "")}");
        }

        var unsigned = steps.Count(s => !s.File.Installed && s.File.Signer is null);
        var interactive = !cli.Has("yes") && !cli.Has("json") && !Console.IsInputRedirected;
        // Quem abriu pelo Instalar.cmd não tem como acrescentar a opção: o aceite é perguntado.
        if (unsigned > 0 && !allowUnsigned && interactive)
        {
            context.Stderr.Write($"{unsigned} instalador(es) sem assinatura digital. Executá-los mesmo assim? [s/N] ");
            allowUnsigned = Confirmed();
        }

        if (unsigned > 0 && !allowUnsigned)
            context.Stderr.WriteLine($"{unsigned} instalador(es) sem assinatura não serão executados. Para aceitá-los, use --allow-unsigned.");

        if (!cli.Has("yes"))
        {
            // Sem terminal para responder, só o --yes confirma.
            if (!interactive)
                return Refuse(cli, ExitCodes.Usage, zipPath, OperationErrorCode.InvalidArgument, "confirme com --yes.");

            context.Stderr.Write("Estes programas serão executados neste computador. Instalar? [s/N] ");
            if (!Confirmed())
                return Refuse(cli, ExitCodes.Failure, zipPath, OperationErrorCode.Cancelled, "instalação não confirmada; nada foi instalado.");
        }

        var outcomes = await OfflinePackageInstallation.RunAsync(steps, (step, token) => context.Services.Packages.InstallFileAsync(
            new PackageIdentity(ProviderIds.InstallerPackages, step.File.Id, "offline"), step.Path, allowUnsigned, token), ct);

        var items = new List<CliItem>();
        var failures = new List<CliFailure>();
        var code = ExitCodes.Success;
        foreach (var outcome in outcomes)
        {
            code = ExitCodes.Combine(code, ExitCodes.From(outcome.Result));
            items.Add(OperationItem(outcome.File.Id, ProviderIds.InstallerPackages, outcome.File.Name, outcome.Result));
            if (!outcome.Result.IsSuccess)
                failures.Add(FailureOf(outcome.File.Id, outcome.Result));
        }

        return context.Emit(cli, Command, code, StatusFor(code), $"{outcomes.Count(o => o.Result.IsSuccess)} de {outcomes.Count} concluído(s).", items, failures);
    }

    private static bool Confirmed() => Console.ReadLine()?.Trim().ToLowerInvariant() is "s" or "sim";

    private int Refuse(CliArguments cli, int code, string subject, OperationErrorCode error, string message) =>
        context.Emit(cli, Command, code, "failed", null, null, [new CliFailure(subject, error.ToString(), message)]);
}
