using System.ComponentModel;
using System.Security;
using System.Text;
using System.Xml;
using Microsoft.Win32;
using WinProvision.Cli.Output;
using WinProvision.Cli.Parsing;
using WinProvision.Cli.Runtime;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Contracts.Providers;
using WinProvision.Contracts.Settings;
using WinProvision.Core.Diagnostics;
using WinProvision.Core.Process;
using WinProvision.Core.Storage;
using WinProvision.Extensions.OfflinePackage;
using WinProvision.Orchestration;
using WinProvision.Providers.Provisioning.Orchestrator;
using static WinProvision.Cli.Commands.CliContext;
using static WinProvision.Cli.Runtime.CliRunner;

namespace WinProvision.Cli.Commands;

/// <summary><c>offline install</c>: instala um pacote offline, sem rede (BLOCO-465).</summary>
internal sealed class OfflineCommands(CliContext context)
{
    private const string Command = "offline install";
    private const string RunOnceValueName = "WinProvisionOfflineFirstLogon";
    // O Windows ignora entradas de RunOnce maiores que isto.
    private const int RunOnceLimit = 260;

    public async Task<int> InstallAsync(CliArguments cli, CancellationToken ct)
    {
        var zipPath = Path.GetFullPath(cli.Positional(0)!);
        if (!File.Exists(zipPath) && !Directory.Exists(zipPath))
            return Refuse(cli, ExitCodes.Usage, zipPath, OperationErrorCode.InvalidArgument, "arquivo não encontrado.");

        var resolved = context.Services.Registry.Resolve(ProviderIds.InstallerPackages);
        if (resolved.Value is not IPackageFileInstaller installer)
            return Refuse(cli, ExitCodes.Failure, ProviderIds.InstallerPackages, OperationErrorCode.ProviderUnavailable, resolved.Message ?? "Installer packages indisponível.");

        var opened = await context.RunActivityAsync(cli, "Conferindo pacote offline",
            () => OfflinePackageReader.OpenAsync(zipPath, ct));
        if (opened.Value is null)
            return Refuse(cli, ExitCodes.Failure, zipPath, opened.ErrorCode, opened.Message!);

        using var package = opened.Value;
        var planned = await context.RunActivityAsync(cli, "Planejando instalação offline",
            () => OfflinePackageInstallation.PlanAsync(package, installer.InspectFileAsync, ct));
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

        var phase = cli.Value("phase");
        // O RunOnce da máquina chega elevado numa conta administradora; os itens por usuário não devem herdar isso.
        if (phase == "first-logon" && !cli.Has("relaunched") && System.Environment.IsPrivilegedProcess)
        {
            if (await RunWithoutElevationAsync(zipPath, allowUnsigned, ct) is not { } reason)
                return context.Emit(cli, Command, ExitCodes.Success, StatusFor(ExitCodes.Success),
                    "Itens por usuário entregues a uma tarefa sem elevação.");
            context.Stderr.WriteLine($"aviso: instalando com elevação: {reason}");
        }

        var deferred = 0;
        if (phase == "setup-complete")
        {
            deferred = OfflinePackageInstallation.ForPhase(steps, firstLogon: true).Count;
            steps = OfflinePackageInstallation.ForPhase(steps, firstLogon: false);
            // Agendado antes de instalar: uma reinicialização no meio não pode perder os itens do usuário.
            if (deferred > 0 && Schedule(zipPath, allowUnsigned) is { } problem)
                return Refuse(cli, ExitCodes.Failure, zipPath, OperationErrorCode.RegistryError, problem);
        }
        else if (phase == "first-logon")
        {
            steps = OfflinePackageInstallation.ForPhase(steps, firstLogon: true);
        }

        var outcomes = await context.RunActivityAsync(cli, "Instalando pacote offline",
            () => OfflinePackageInstallation.RunAsync(steps, (step, token) => context.Services.Packages.InstallFileAsync(
                new PackageIdentity(ProviderIds.InstallerPackages, step.File.Id, "offline"), step.Path, allowUnsigned, token), ct));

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

        var message = $"{outcomes.Count(o => o.Result.IsSuccess)} de {outcomes.Count} concluído(s)."
            + (deferred > 0 ? $" {deferred} por usuário ficaram para o primeiro logon." : "");
        if (phase is "setup-complete" or "first-logon")
            Log(phase, message, items);
        return context.Emit(cli, Command, code, StatusFor(code), message, items, failures);
    }

    // Nulo quando agendou; o texto é o motivo de não ter agendado.
    private string? Schedule(string packagePath, bool allowUnsigned)
    {
        if (context.Services.SystemRegistry is not { } registry)
            return "registro do Windows indisponível para agendar o primeiro logon.";

        var command = OfflinePackageInstallation.FirstLogonCommand(context.Services.ExecutablePath, packagePath, allowUnsigned);
        if (command.Length > RunOnceLimit)
            return "o caminho do pacote é longo demais para agendar o primeiro logon; extraia-o numa pasta mais curta.";

        try
        {
            registry.SetString(RegistryHive.LocalMachine, ProvisioningPaths.RunOnceSubKey, RunOnceValueName, command);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return $"não foi possível agendar o primeiro logon: {ex.Message}";
        }
    }

    // Nulo quando a tarefa foi disparada; o texto é o motivo de não ter sido.
    private async Task<string?> RunWithoutElevationAsync(string packagePath, bool allowUnsigned, CancellationToken ct)
    {
        if (context.Services.Processes is not { } processes)
            return "executor de processos indisponível.";

        const string name = @"\WinProvision\OfflineFirstLogon";
        var xml = Path.Combine(Path.GetTempPath(), $"winprovision-task-{Guid.NewGuid():N}.xml");
        try
        {
            var definition = FirstLogonTask.Definition(context.Services.ExecutablePath,
                FirstLogonTask.Arguments(packagePath, allowUnsigned), DateTime.Now);
            using (var writer = XmlWriter.Create(xml, new XmlWriterSettings { Encoding = Encoding.Unicode }))
                definition.Save(writer);

            var schtasks = Path.Combine(System.Environment.SystemDirectory, "schtasks.exe");
            foreach (var arguments in new string[][] { ["/Create", "/TN", name, "/XML", xml, "/F"], ["/Run", "/TN", name] })
            {
                var run = await processes.RunAsync(new ProcessRunOptions(schtasks, arguments, Timeout: TimeSpan.FromSeconds(60)), ct);
                if (run.ExitCode != 0)
                    return $"schtasks {arguments[0]} falhou ({run.ExitCode}): {run.StandardError.Trim()}";
            }

            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            return ex.Message;
        }
        finally
        {
            if (File.Exists(xml))
                File.Delete(xml);
        }
    }

    // Sem console no SetupComplete e no primeiro logon: o resultado fica no log da fase.
    private void Log(string phase, string message, IReadOnlyList<CliItem> items)
    {
        if (context.Services.LogDirectory is not { } directory)
            return;

        try
        {
            Directory.CreateDirectory(directory);
            var limits = new LogSettings();
            using var log = new BoundedFileLogger(Path.Combine(directory, $"{phase}.log"), limits.MaxMegabytes * 1024L * 1024, limits.BackupCount);
            foreach (var item in items)
                log.Log(LogLevel.Info, Command, $"{item.Name}: {item.Status} {item.Detail}".TrimEnd());
            log.Log(LogLevel.Info, Command, message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            context.Stderr.WriteLine($"aviso: log em arquivo indisponível: {ex.Message}");
        }
    }

    private static bool Confirmed() => Console.ReadLine()?.Trim().ToLowerInvariant() is "s" or "sim";

    private int Refuse(CliArguments cli, int code, string subject, OperationErrorCode error, string message) =>
        context.Emit(cli, Command, code, "failed", null, null, [new CliFailure(subject, error.ToString(), message)]);
}
