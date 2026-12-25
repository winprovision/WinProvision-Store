using System.Globalization;
using WinProvision.Cli.Output;
using WinProvision.Cli.Parsing;
using WinProvision.Contracts.Execution;
using WinProvision.Contracts.Diagnostics;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Providers;
using WinProvision.Contracts.Scheduling;
using WinProvision.Contracts.Settings;
using WinProvision.Core.Diagnostics;
using WinProvision.Core.Tools;
using WinProvision.Engine.Base.Bundles;
using WinProvision.Platform.Scheduler;
using WinProvision.Platform.Settings;
using WinProvision.Providers.Provisioning.Orchestrator;
using WinProvision.Providers.WinProvisionCatalog.Catalog;
using WinProvision.Cli.Runtime;
using static WinProvision.Cli.Commands.CliContext;
using WinProvision.Orchestration;

namespace WinProvision.Cli.Commands;

/// <summary>Sistema: doctor, bootstrap, error, apply, config, logs, schedule e self-update.</summary>
internal sealed class SystemCommands(CliContext context)
{
    private readonly CliServices services = context.Services;
    private readonly TextWriter stderr = context.Stderr;

    private const int DefaultLogLines = 100;

    public async Task<int> DoctorAsync(CliArguments cli, CancellationToken ct)
    {
        var items = new List<CliItem>();
        var environment = services.Environment.GetCurrent();
        var healthy = true;

        using (context.StartActivity(cli, "Diagnosticando ambiente"))
        {
            items.Add(new CliItem("check", null, "privilégios", null, null, null,
                environment.Privilege == PrivilegeLevel.StandardUser ? "info" : "ok", environment.Privilege.ToString()));
            items.Add(new CliItem("check", null, "arquitetura", null, null, null, "info", environment.Architecture));

            var toolsPresent = Directory.Exists(services.ToolsRoot);
            items.Add(new CliItem("check", null, "tools", null, null, null, toolsPresent ? "ok" : "missing", services.ToolsRoot));
            healthy &= await CheckToolsAsync(items, ct);

            foreach (var providerId in services.Registry.ProviderIds)
            {
                var resolved = services.Registry.Resolve(providerId);
                if (!resolved.IsSuccess || resolved.Value is null)
                {
                    items.Add(new CliItem("engine", null, providerId, null, null, null, "unavailable", resolved.Message));
                    healthy = false;
                    continue;
                }

                var health = await resolved.Value.CheckHealthAsync(ct);
                var ready = health.IsSuccess && health.Value is true;
                items.Add(new CliItem("engine", null, providerId, null, null, null,
                    ready ? "ok" : "fail", health.Message ?? (ready ? "pronto" : "indisponível")));
                healthy &= ready;
            }

            var now = (services.Clock ?? TimeProvider.System).GetUtcNow();
            items.Add(BuildCatalogDoctorItem(services.CatalogStatus?.Invoke(), now));
        }

        var code = healthy ? ExitCodes.Success : ExitCodes.Failure;
        return context.Emit(cli, "doctor", code, StatusFor(code), null, items);
    }

    private static CliItem BuildCatalogDoctorItem(CatalogCacheStatus? status, DateTimeOffset now)
    {
        if (status is null)
        {
            return new CliItem(
                "catalog",
                null,
                "catalog-v3",
                null,
                null,
                null,
                "unavailable",
                "estado do catálogo indisponível",
                new CliCatalogInfo("unavailable", null, null, null, null, null, "n/d", null, 0, 0));
        }

        string state;
        string stateLabel;
        if (!status.HasCachedRoot)
        {
            state = "empty";
            stateLabel = "sem cache";
        }
        else if (status.IsSignatureValid)
        {
            state = "ready";
            stateLabel = "válido";
        }
        else if (status.CachedRootSequence is null && status.GeneratedUtc is null)
        {
            state = "corrupt";
            stateLabel = "cache corrompido";
        }
        else
        {
            state = "signature-invalid";
            stateLabel = "assinatura inválida ou chave ausente";
        }

        var sequence = status.CachedRootSequence ?? status.AcceptedSequence;
        var sequenceText = sequence is { } seq
            ? seq.ToString(CultureInfo.InvariantCulture)
            : "n/d";

        long? ageSeconds = null;
        string ageText;
        if (status.GeneratedUtc is { } generatedUtc)
        {
            var elapsed = now - generatedUtc;
            var seconds = elapsed <= TimeSpan.Zero ? 0L : (long)elapsed.TotalSeconds;
            ageSeconds = seconds;
            ageText = FormatCatalogAge(seconds);
        }
        else
        {
            ageText = "n/d";
        }

        var detail = status.PackageCount is { } packageCount
            ? $"{stateLabel} · sequence {sequenceText} · idade {ageText} · {packageCount.ToString(CultureInfo.InvariantCulture)} pacote(s)"
            : $"{stateLabel} · sequence {sequenceText} · idade {ageText}";

        return new CliItem(
            "catalog",
            null,
            "catalog-v3",
            null,
            null,
            null,
            state,
            detail,
            new CliCatalogInfo(
                state,
                sequence,
                status.AcceptedSequence,
                status.CachedRootSequence,
                status.GeneratedUtc,
                ageSeconds,
                ageText,
                status.PackageCount,
                status.CacheTotalBytes,
                status.CacheEntryCount));
    }

    private static string FormatCatalogAge(long totalSeconds) => totalSeconds switch
    {
        < 60 => string.Create(CultureInfo.InvariantCulture, $"{totalSeconds} s"),
        < 3600 => string.Create(CultureInfo.InvariantCulture, $"{totalSeconds / 60} min"),
        < 86400 => string.Create(CultureInfo.InvariantCulture, $"{totalSeconds / 3600} h"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{totalSeconds / 86400} d"),
    };

    /// <summary>
    /// Verifies every required tool through <see cref="IToolLocator"/>: binary present, SHA-256 declared and matching.
    /// Adds one item per tool and returns false when any of them is not usable.
    /// </summary>
    private async Task<bool> CheckToolsAsync(List<CliItem> items, CancellationToken ct)
    {
        var allUsable = true;
        foreach (var name in ToolCatalog.Required)
        {
            var resolved = await services.Tools.ResolveAsync(name, ct);
            if (resolved.Value is { } tool)
            {
                items.Add(new CliItem("tool", null, name, name, tool.Version, null, "ok",
                    $"sha256 {tool.Sha256[..16]}… verificado"));
                continue;
            }

            allUsable = false;
            var status = resolved.ErrorCode == OperationErrorCode.ProviderUnavailable ? "missing" : "fail";
            items.Add(new CliItem("tool", null, name, name, null, null, status, resolved.Message));
        }

        return allUsable;
    }

    public async Task<int> BootstrapAsync(CliArguments cli, CancellationToken ct)
    {
        var target = cli.Positional(0) ?? "all";
        var force = cli.Has("force");
        var engines = target switch
        {
            "all" => new[] { ProviderIds.WinGet, ProviderIds.MicrosoftStore, ProviderIds.Chocolatey, ProviderIds.WindowsPowerShell, ProviderIds.PowerShell7 },
            "winget" => new[] { ProviderIds.WinGet },
            "msstore" => new[] { ProviderIds.MicrosoftStore },
            "choco" => new[] { ProviderIds.Chocolatey },
            "winps" => new[] { ProviderIds.WindowsPowerShell },
            "pwsh" => new[] { ProviderIds.PowerShell7 },
            _ => Array.Empty<string>(),
        };

        var items = new List<CliItem>();
        var failures = new List<CliFailure>();
        var code = ExitCodes.Success;

        foreach (var engineId in engines)
        {
            var health = await services.Engines.CheckHealthAsync(engineId, ct);
            if (health.IsSuccess && health.Value is true && !force)
            {
                items.Add(new CliItem("engine", null, engineId, null, null, null, "ok", "já disponível"));
                continue;
            }

            OperationResult result;
            using (var progress = context.ProgressFor(cli, CliMessages.ProviderDisplayName(engineId)))
                result = await services.Engines.ProvisionAsync(engineId, progress, ct);
            code = ExitCodes.Combine(code, ExitCodes.From(result));
            items.Add(new CliItem("engine", null, engineId, null, null, null, StatusName(result.Status), result.Message));
            if (!result.IsSuccess)
                failures.Add(FailureOf(engineId, result));
        }

        if (target is "all" or "tools" && !await CheckToolsAsync(items, ct))
            code = ExitCodes.Combine(code, ExitCodes.Failure);

        return context.Emit(cli, "bootstrap", code, StatusFor(code), null, items, failures);
    }

    public int ErrorVerb(CliArguments cli)
    {
        var raw = cli.Positional(0)!;
        if (!ErrorCodeCatalog.TryParse(raw, out var code))
        {
            return context.Emit(cli, "error", ExitCodes.Usage, "invalid_argument", null, null,
                [new CliFailure(raw, nameof(OperationErrorCode.InvalidArgument), "código inválido; use decimal ou 0x hexadecimal.")]);
        }

        var entry = ErrorCodeCatalog.Find(code);
        if (entry is null)
        {
            if (!cli.Has("json"))
            {
                context.Writer.Error($"Código 0x{code:X8} não reconhecido.");
                return ExitCodes.Failure;
            }

            return context.Emit(cli, "error", ExitCodes.Failure, "failed", null, null,
                [new CliFailure($"0x{code:X8}", nameof(OperationErrorCode.Unknown), "código não reconhecido.")]);
        }

        return context.Emit(cli, "error", ExitCodes.Success, "success",
            $"0x{code:X8}  {entry.Name}  {entry.Description}");
    }

    public async Task<int> ApplyAsync(CliArguments cli, CancellationToken ct)
    {
        var fullPath = Path.GetFullPath(cli.Positional(0)!);
        if (!File.Exists(fullPath))
        {
            return context.Emit(cli, "apply", ExitCodes.Usage, "invalid_argument", null, null,
                [new CliFailure(fullPath, nameof(OperationErrorCode.InvalidArgument), "perfil não encontrado.")]);
        }

        var parsed = ProvisioningProfileCodec.Parse(await File.ReadAllTextAsync(fullPath, ct));
        if (!parsed.IsSuccess || parsed.Value is null)
        {
            return context.Emit(cli, "apply", ExitCodes.From(parsed), "invalid_argument", null, null,
                [FailureOf(fullPath, parsed)]);
        }

        if (services.Provisioning is null)
        {
            return context.Emit(cli, "apply", ExitCodes.Failure, "failed", null, null,
                [new CliFailure(fullPath, nameof(OperationErrorCode.ProviderUnavailable), "motor de provisionamento indisponível.")]);
        }

        // Sem --phase a receita veio do roteamento por schemaVersion (FirstLogon): fase interativa, sem parar na primeira falha.
        var implicitPhase = !cli.Has("phase");
        var phase = ParsePhase(cli.Value("phase") ?? "interactive");
        if (parsed.Value.IsEmpty)
        {
            return context.Emit(cli, "apply", ExitCodes.Usage, "invalid_argument", null, null,
                [new CliFailure(fullPath, nameof(OperationErrorCode.InvalidArgument),
                    "a receita não tem nada para aplicar (tweaks, appxCleanup, office ou packages). Perfis declarativos usam schemaVersion 2.")]);
        }

        var resumeCommand = phase == ExecutionPhase.SetupComplete
            ? ProvisioningPaths.Default.BuildResumeCommand(services.ExecutablePath)
            : null;

        using var log = await OpenPhaseLog(phase);
        log?.Log(LogLevel.Info, "apply", $"Início da fase {phase} com o perfil {fullPath}.");

        OperationResult result;
        using (var consoleProgress = context.ProgressFor(cli))
        {
            var progress = log is null
                ? (IProgress<OperationProgress>?)consoleProgress
                : new PhaseLogProgress(log, consoleProgress);

            using var _ = CliComposition.EnterApplyPhase(phase);
            result = await services.Provisioning.ApplyAsync(
                parsed.Value, phase, resumeCommand, implicitPhase || cli.Has("continue-on-error"), progress, ct);
        }
        var partial = result.Status == OperationStatus.PartialSuccess;
        log?.Log(!result.IsSuccess ? LogLevel.Error : partial ? LogLevel.Warning : LogLevel.Info, "apply",
            $"Fim da fase {phase}: {StatusName(result.Status)} {result.Message}".TrimEnd());

        // Itens pulados pela fase saem com código próprio e a lista deles, nunca como sucesso completo.
        return partial
            ? context.Emit(cli, "apply", ExitCodes.Partial, StatusName(result.Status),
                $"apply PARCIAL: {phase} ({fullPath}). {result.Message}")
            : context.EmitOperation(cli, "apply", $"{phase} ({fullPath})", result);
    }

    /// <summary>
    /// Preferências gerais. Chaves, faixas e valores são validados por <see cref="SettingCatalog"/> antes de qualquer
    /// gravação; uma falha de validação não altera o arquivo.
    /// </summary>
    public async Task<int> ConfigAsync(CliArguments cli, CancellationToken ct)
    {
        var command = $"config {cli.Subcommand}";
        var store = services.Settings;
        if (store is null)
        {
            return context.Emit(cli, command, ExitCodes.Failure, StatusFor(ExitCodes.Failure), null, null,
                [new CliFailure("config", nameof(OperationErrorCode.ProviderUnavailable), "armazenamento de configurações indisponível.")]);
        }

        switch (cli.Subcommand)
        {
            case "list":
            {
                var loaded = await store.LoadAsync(ct);
                if (!loaded.IsSuccess || loaded.Value is null)
                    return context.EmitOperation(cli, command, "configurações", loaded);

                var items = SettingCatalog.All.Select(definition => SettingItem(definition, loaded.Value)).ToList();
                return context.Emit(cli, command, ExitCodes.Success, StatusName(OperationStatus.Success), null, items);
            }
            case "get":
            {
                var key = cli.Positional(0)!;
                if (!SettingCatalog.TryFind(key, out var definition))
                    return UnknownSetting(cli, command, key);

                var loaded = await store.LoadAsync(ct);
                if (!loaded.IsSuccess || loaded.Value is null)
                    return context.EmitOperation(cli, command, key, loaded);

                return context.Emit(cli, command, ExitCodes.Success, StatusName(OperationStatus.Success), null,
                    [SettingItem(definition, loaded.Value)]);
            }
            case "set":
            {
                var key = cli.Positional(0)!;
                if (!SettingCatalog.TryFind(key, out var definition))
                    return UnknownSetting(cli, command, key);

                var loaded = await store.LoadAsync(ct);
                if (!loaded.IsSuccess || loaded.Value is null)
                    return context.EmitOperation(cli, command, key, loaded);

                var updated = SettingCatalog.Apply(loaded.Value, definition, cli.Positional(1)!);
                if (!updated.IsSuccess || updated.Value is null)
                    return context.EmitOperation(cli, command, key, updated);

                return context.EmitOperation(cli, command, key, await store.SaveAsync(updated.Value, ct));
            }
            case "reset":
                return context.EmitOperation(cli, command, "valores padrão", await store.SaveAsync(new AppSettings(), ct));
            case "export":
            {
                var path = Path.GetFullPath(cli.Positional(0)!);
                return context.EmitOperation(cli, command, path, await store.ExportAsync(path, ct));
            }
            default:
            {
                var path = Path.GetFullPath(cli.Positional(0)!);
                return context.EmitOperation(cli, command, path, await store.ImportAsync(path, ct));
            }
        }
    }

    public async Task<int> LogsAsync(CliArguments cli, CancellationToken ct)
    {
        var command = $"logs {cli.Subcommand}";
        var reader = services.Logs;
        if (reader is null)
        {
            return context.Emit(cli, command, ExitCodes.Failure, StatusFor(ExitCodes.Failure), null, null,
                [new CliFailure("logs", nameof(OperationErrorCode.ProviderUnavailable), "armazenamento de logs indisponível.")]);
        }

        switch (cli.Subcommand)
        {
            case "list":
            {
                var listed = await reader.ListAsync(ct);
                if (!listed.IsSuccess || listed.Value is null)
                    return context.EmitOperation(cli, command, "logs", listed);

                var items = listed.Value.Select(info => new CliItem("log", null, info.Source, null, null, null,
                    info.Exists ? "present" : "absent",
                    info.Exists ? $"{info.Bytes} bytes, {info.RotatedFiles} rotação(ões)" : "sem registros")).ToList();
                return context.Emit(cli, command, ExitCodes.Success, StatusName(OperationStatus.Success), null, items);
            }
            case "tail":
            {
                var source = cli.Value("source");
                var query = new LogQuery(source, SeverityOf(cli.Value("level")), LinesOf(cli));
                var tailed = await reader.TailAsync(query, ct);
                if (!tailed.IsSuccess || tailed.Value is null)
                    return context.EmitOperation(cli, command, source ?? "logs", tailed);

                var items = tailed.Value.Select(entry => new CliItem("log", null, entry.Source, entry.Module,
                    entry.Timestamp?.ToString("O", CultureInfo.InvariantCulture), null,
                    entry.Severity?.ToString(), entry.Message)).ToList();
                var message = items.Count == 0 ? "Nenhum registro encontrado." : null;
                return context.Emit(cli, command, ExitCodes.Success, StatusName(OperationStatus.Success), message, items);
            }
            case "clear":
            {
                var source = cli.Value("source");
                return context.EmitOperation(cli, command, source ?? "todos os logs", await reader.ClearAsync(source, ct));
            }
            default:
            {
                if (services.Diagnostics is null)
                {
                    return context.Emit(cli, command, ExitCodes.Failure, StatusFor(ExitCodes.Failure), null, null,
                        [new CliFailure("logs", nameof(OperationErrorCode.ProviderUnavailable), "gerador de diagnóstico indisponível.")]);
                }

                var path = Path.GetFullPath(cli.Positional(0)!);
                var exported = await services.Diagnostics.ExportAsync(path, DoctorReportAsync, ct);
                if (!exported.IsSuccess || exported.Value is null)
                    return context.EmitOperation(cli, command, path, exported);

                var summary = exported.Value;
                var message = $"Pacote de diagnóstico gerado: {summary.Path} ({summary.LogFiles} log(s), {summary.ToolFiles} arquivo(s) em Tools/).";
                return context.Emit(cli, command, ExitCodes.Success, StatusName(OperationStatus.Success), message);
            }
        }
    }

    /// <summary>
    /// Agendamento de manutenção (BLOCO-23). Sem processo residente: as tarefas ficam no Agendador de Tarefas do Windows.
    /// </summary>
    public async Task<int> ScheduleAsync(CliArguments cli, CancellationToken ct)
    {
        var command = $"schedule {cli.Subcommand}";
        var scheduler = services.Scheduler;
        if (scheduler is null)
        {
            return context.Emit(cli, command, ExitCodes.Failure, StatusFor(ExitCodes.Failure), null, null,
                [new CliFailure("schedule", nameof(OperationErrorCode.ProviderUnavailable), "agendador indisponível.")]);
        }

        switch (cli.Subcommand)
        {
            case "list":
            case "status":
            {
                var listed = await scheduler.ListAsync(inspectTaskScheduler: cli.Subcommand == "status", ct);
                if (!listed.IsSuccess || listed.Value is null)
                    return context.EmitOperation(cli, command, "agendamento", listed);

                var filter = cli.Positional(0);
                var items = listed.Value
                    .Where(task => filter is null || MaintenanceTaskNames.TryParse(filter, out var wanted) && wanted == task.Kind)
                    .Select(TaskItem)
                    .ToList();
                return context.Emit(cli, command, ExitCodes.Success, StatusName(OperationStatus.Success), null, items);
            }
            case "enable":
            {
                var kind = TaskOf(cli);
                var hours = cli.Value("interval") is { } raw
                    ? int.Parse(raw, CultureInfo.InvariantCulture)
                    : MaintenanceTaskNames.DefaultIntervalHours(kind);
                return context.EmitOperation(cli, command, MaintenanceTaskNames.Name(kind),
                    await scheduler.EnableAsync(kind, hours, services.ExecutablePath, ct));
            }
            case "disable":
            {
                var kind = TaskOf(cli);
                return context.EmitOperation(cli, command, MaintenanceTaskNames.Name(kind), await scheduler.DisableAsync(kind, ct));
            }
            default:
            {
                var kind = TaskOf(cli);
                return context.EmitOperation(cli, command, MaintenanceTaskNames.Name(kind),
                    await scheduler.RunAsync(kind, cli.Has("background"), ct));
            }
        }
    }

    /// <summary>
    /// Atualização do próprio WinProvision (BLOCO-24). Sem <c>--apply</c> apenas consulta o release (padrão: <c>--check</c>).
    /// </summary>
    public async Task<int> SelfUpdateAsync(CliArguments cli, CancellationToken ct)
    {
        const string command = "self-update";
        var updater = services.SelfUpdate;
        if (updater is null)
        {
            return context.Emit(cli, command, ExitCodes.Failure, StatusFor(ExitCodes.Failure), null, null,
                [new CliFailure("self-update", nameof(OperationErrorCode.ProviderUnavailable), "atualizador indisponível.")]);
        }

        if (cli.Has("apply"))
            return context.EmitOperation(cli, command, "WinProvision",
                await context.RunActivityAsync(cli, "Atualizando WinProvision", () => updater.ApplyAsync(ct)));

        var check = await context.RunActivityAsync(cli, "Verificando atualizações do WinProvision", () => updater.CheckAsync(ct));
        if (!check.IsSuccess || check.Value is null)
            return context.EmitOperation(cli, command, "WinProvision", check);

        var info = check.Value;
        var message = info.UpdateAvailable
            ? $"nova versão disponível: {info.LatestVersion} (instalada: {info.CurrentVersion}). Use 'self-update --apply'."
            : $"já está na versão mais recente ({info.CurrentVersion}).";
        var items = new List<CliItem>
        {
            new("check", null, "WinProvision", "WinProvision", info.CurrentVersion, info.LatestVersion,
                info.UpdateAvailable ? "update-available" : "up-to-date", null),
        };
        return context.Emit(cli, command, ExitCodes.Success, StatusName(OperationStatus.Success), message, items);
    }

    /// <summary>Tarefa informada na linha de comando. O parser já validou o nome antes do despacho.</summary>
    private static MaintenanceTaskKind TaskOf(CliArguments cli) =>
        MaintenanceTaskNames.TryParse(cli.Positional(0), out var kind)
            ? kind
            : throw new InvalidOperationException("tarefa de agendamento não validada pelo parser.");

    private static CliItem TaskItem(ScheduledTaskInfo task)
    {
        var registration = task.RegisteredInOs switch
        {
            true => " · registrada no Agendador de Tarefas",
            false => " · não registrada no Agendador de Tarefas",
            null => string.Empty,
        };

        return new CliItem("task", null, MaintenanceTaskNames.Name(task.Kind), null, null, null,
            task.Enabled ? "enabled" : "disabled",
            $"a cada {task.IntervalHours} h{registration}");
    }

    /// <summary>Executa <c>doctor --json</c> em um buffer e devolve o envelope, para ser incluído no pacote de diagnóstico.</summary>
    private async Task<string> DoctorReportAsync(CancellationToken ct)
    {
        var buffer = new StringWriter();
        var doctor = new CliRunner(services, buffer, TextWriter.Null);
        await doctor.RunAsync(["doctor", "--json"], ct);
        return buffer.ToString();
    }

    private static int LinesOf(CliArguments cli) =>
        int.Parse(cli.Value("lines") ?? DefaultLogLines.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    private static LogSeverity? SeverityOf(string? level) => level switch
    {
        "debug" => LogSeverity.Debug,
        "info" => LogSeverity.Info,
        "warning" => LogSeverity.Warning,
        "error" => LogSeverity.Error,
        _ => null,
    };

    private int UnknownSetting(CliArguments cli, string command, string key) =>
        context.Emit(cli, command, ExitCodes.Usage, StatusName(OperationStatus.Failed), null, null,
            [new CliFailure(key, nameof(OperationErrorCode.InvalidArgument), "chave de configuração desconhecida. Use 'winprovision config list'.")]);

    /// <summary>Uma linha por chave: id = chave, name = valor atual, detail = descrição.</summary>
    private static CliItem SettingItem(SettingDefinition definition, AppSettings settings) =>
        new("setting", null, definition.Key, SettingCatalog.Read(settings, definition), null, null, null, definition.Description);

    private async Task<BoundedFileLogger?> OpenPhaseLog(ExecutionPhase phase)
    {
        if (services.LogDirectory is null)
            return null;

        var name = phase switch
        {
            ExecutionPhase.SetupComplete => "setup-complete",
            ExecutionPhase.FirstLogon => "first-logon",
            _ => "interactive",
        };

        try
        {
            Directory.CreateDirectory(services.LogDirectory);
            var limits = services.Settings is null ? new LogSettings() : (await services.Settings.LoadAsync()).Value?.Logs ?? new LogSettings();
            return new BoundedFileLogger(Path.Combine(services.LogDirectory, $"{name}.log"),
                limits.MaxMegabytes * 1024L * 1024, limits.BackupCount);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            stderr.WriteLine($"aviso: log em arquivo indisponível: {ex.Message}");
            return null;
        }
    }

    private static ExecutionPhase ParsePhase(string value) => value switch
    {
        "setup-complete" => ExecutionPhase.SetupComplete,
        "first-logon" => ExecutionPhase.FirstLogon,
        _ => ExecutionPhase.Interactive,
    };

    /// <summary>
    /// Encaminha progresso de forma síncrona para o console e registra a decisão de roteamento
    /// (<c>catalog.route</c>) no log da fase antes que o arquivo de log seja fechado.
    /// </summary>
    internal sealed class PhaseLogProgress(IStructuredLogger log, IProgress<OperationProgress>? inner)
        : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value)
        {
            if (string.Equals(value.Stage, ProfilePackageApplier.CatalogRouteStage, StringComparison.Ordinal)
                && value.Message is { Length: > 0 } message)
            {
                log.Log(LogLevel.Info, ProfilePackageApplier.CatalogRouteStage, message);
            }

            inner?.Report(value);
        }
    }
}
