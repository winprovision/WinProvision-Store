using WinProvision.Cli.Output;
using WinProvision.Cli.Parsing;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Contracts.Providers;
using WinProvision.Cli.Commands;
using WinProvision.Orchestration;

namespace WinProvision.Cli.Runtime;

/// <summary>
/// Executa um comando já analisado. Não conhece especialistas: fala só com <see cref="MultiProviderOrchestrator"/>,
/// <see cref="ICliEngines"/> e <see cref="ProvisioningOrchestrator"/>.
/// </summary>
public sealed class CliRunner(
    CliServices services,
    TextWriter stdout,
    TextWriter stderr,
    TerminalCapabilities capabilities)
{
    public CliRunner(CliServices services, TextWriter stdout, TextWriter stderr)
        : this(services, stdout, stderr, TerminalCapabilities.Plain)
    {
    }

    private readonly CliContext context = new(services, stdout, stderr, capabilities);

    public async Task<int> RunAsync(IReadOnlyList<string> args, CancellationToken cancellationToken = default)
    {
        CliArguments cli;
        try
        {
            cli = CliParser.Parse(args);
        }
        catch (CliUsageException ex)
        {
            if (args.Contains("--json"))
                return EmitUsageError(args, ex.Message);

            context.Writer.Error(ex.Message);
            context.Writer.ErrorDetail("O que fazer", "Use 'winprovision --help' para ver a sintaxe.");
            return ExitCodes.Usage;
        }

        if (cli.ShowHelp)
        {
            stdout.Write(CliHelp.For(cli.Verb));
            return ExitCodes.Success;
        }

        if (cli.ShowVersion)
            return ShowVersion(cli);

        var packages = new PackageCommands(context);
        var sources = new SourceAndBundleCommands(context);
        var backup = new BackupCommands(context);
        var lan = new LanCommands(context);
        var office = new OfficeCommands(context);
        var system = new SystemCommands(context);
        var unattend = new UnattendCommands(context);
        var profiles = new ProfileCommands(context);
        var health = new HealthCommands(context);

        try
        {
            return cli.Verb switch
            {
                "search" => await packages.SearchAsync(cli, cancellationToken),
                "show" => await packages.ShowAsync(cli, cancellationToken),
                "list" => await packages.ListAsync(cli, cancellationToken),
                "updates" => await packages.UpdatesAsync(cli, cancellationToken),
                "install" => await packages.InstallAsync(cli, cancellationToken),
                "upgrade" => await packages.UpgradeAsync(cli, cancellationToken),
                "uninstall" => await packages.UninstallAsync(cli, cancellationToken),
                "source" => await sources.SourceVerbAsync(cli, cancellationToken),
                "pkg-index" => await sources.PackageIndexAsync(cli, cancellationToken),
                "offline" => cli.Subcommand == "install"
                    ? await new OfflineCommands(context).InstallAsync(cli, cancellationToken)
                    : await sources.OfflineExportAsync(cli, cancellationToken),
                "collection" => cli.Subcommand == "export"
                    ? await new CollectionCommands(context).ExportAsync(cli, cancellationToken)
                    : await new CollectionCommands(context).ApplyAsync(cli, cancellationToken),
                "export" => await sources.ExportAsync(cli, cancellationToken),
                "import" => await sources.ImportAsync(cli, cancellationToken),
                "health" => await health.HealthAsync(cli, cancellationToken),
                "app" => await new AppCommands(context).AppAsync(cli, cancellationToken),
                "doctor" => await system.DoctorAsync(cli, cancellationToken),
                "bootstrap" => await system.BootstrapAsync(cli, cancellationToken),
                "error" => system.ErrorVerb(cli),
                "apply" => await profiles.RouteApplyAsync(cli, system, cancellationToken),
                "profile" => await profiles.ProfileAsync(cli, cancellationToken),
                "config" => await system.ConfigAsync(cli, cancellationToken),
                "logs" => await system.LogsAsync(cli, cancellationToken),
                "schedule" => await system.ScheduleAsync(cli, cancellationToken),
                "self-update" => await system.SelfUpdateAsync(cli, cancellationToken),
                "backup" => await backup.BackupAsync(cli, cancellationToken),
                "lan" => await lan.LanAsync(cli, cancellationToken),
                "office" => await office.OfficeAsync(cli, cancellationToken),
                "unattend" => await unattend.UnattendAsync(cli, cancellationToken),
                "completion" => WriteCompletion(),
                _ => ExitCodes.Usage,
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            context.StopProgress();
            context.Writer.Warning("Operação cancelada.");
            return ExitCodes.Cancelled;
        }
        finally
        {
            context.StopProgress();
        }
    }

    /// <summary>O script vai cru para o stdout, pronto para <c>Invoke-Expression</c>.</summary>
    private int WriteCompletion()
    {
        stdout.Write(PowerShellCompletion.Script());
        return ExitCodes.Success;
    }

    private int ShowVersion(CliArguments cli)
    {
        var version = (typeof(CliRunner).Assembly.GetName().Version ?? new Version(0, 0, 0)).ToString(3);
        return context.Emit(cli, "version", ExitCodes.Success, CliContext.StatusName(OperationStatus.Success),
            cli.Has("json") ? version : $"winprovision {version}");
    }

    /// <summary>Erro de sintaxe quando a linha pede <c>--json</c>: mesmo envelope dos demais comandos.</summary>
    private int EmitUsageError(IReadOnlyList<string> args, string message)
    {
        var verb = args.Select(CliParser.KnownVerb).FirstOrDefault(candidate => candidate is not null) ?? "winprovision";
        var json = new CliArguments(verb, null, [], new Dictionary<string, string?> { ["json"] = null });
        return context.Emit(json, verb, ExitCodes.Usage, "invalid_argument", null, null,
            [new CliFailure("cli", nameof(OperationErrorCode.InvalidArgument), message)]);
    }

    /// <summary>Converte o nome de fonte da CLI no identificador do provedor. <c>null</c> ou <c>all</c> significa todos.</summary>
    public static string? ProviderIdFor(string? source) => source switch
    {
        null or "all" => null,
        "winget" => ProviderIds.WinGet,
        "msstore" => ProviderIds.MicrosoftStore,
        "choco" or "chocolatey" => ProviderIds.Chocolatey,
        "winps" => ProviderIds.WindowsPowerShell,
        "pwsh" => ProviderIds.PowerShell7,
        "installer" => ProviderIds.InstallerPackages,
        _ => null,
    };

    public static PackageScope ParseScope(string? scope) => scope switch
    {
        "user" => PackageScope.User,
        "machine" => PackageScope.Machine,
        _ => PackageScope.Default,
    };
}
