using WinProvision.Platform.Leftovers;
using System.Globalization;
using WinProvision.Cli.Output;
using WinProvision.Cli.Parsing;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Contracts.Providers;
using WinProvision.Contracts.Settings;
using WinProvision.Cli.Runtime;
using static WinProvision.Cli.Commands.CliContext;
using WinProvision.Orchestration;
using static WinProvision.Cli.Runtime.CliRunner;
using WinProvision.Providers.MicrosoftStore.Interop;

namespace WinProvision.Cli.Commands;

/// <summary>Pacotes: search, show, list, updates, install, upgrade e uninstall.</summary>
internal sealed class PackageCommands(CliContext context)
{
    private readonly CliServices services = context.Services;

    private const int DefaultSearchLimit = 25;

    private const int ShowSearchLimit = 50;

    private const string IncompleteUpgradesMessage =
        "A verificação de atualizações ficou incompleta; não foi possível consultar todos os gerenciadores.";

    public async Task<int> SearchAsync(CliArguments cli, CancellationToken ct)
    {
        var query = cli.Positional(0)!;
        var limit = LimitOf(cli);
        AggregatedResult<PackageSearchResult> result;
        using (StartQueryProgress(cli, $"Buscando {query}"))
        {
            result = await context.QueryAsync<PackageSearchResult>(
                cli.Value("source"),
                orchestrator => orchestrator.SearchAsync(query, limit, null, ct),
                (provider, token) => provider.SearchAsync(query, limit, token),
                ct);
        }

        var exact = cli.Has("exact");
        var matches = result.Items
            .Where(package => !exact || Same(package.Name, query) || Same(package.Identity.PackageId, query))
            .ToList();

        var items = matches.Select(package => PackageItem(package.Identity, package.Name, package.Version, null)).ToList();
        var code = matches.Count == 0 ? ExitCodes.Failure : ExitCodes.Success;
        var message = matches.Count == 0 ? "Nenhum pacote encontrado." : null;
        return context.Emit(cli, "search", code, StatusFor(code), message, items, FailuresOf(result));
    }

    public async Task<int> ShowAsync(CliArguments cli, CancellationToken ct)
    {
        var id = cli.Positional(0)!;
        if (cli.Has("versions"))
            return await ShowVersionsAsync(cli, id, ct);

        AggregatedResult<PackageSearchResult> result;
        List<CliItem> items;
        CliItem? directMatch = null;
        PackageDetails? details = null;
        using (StartQueryProgress(cli, $"Buscando {id}"))
        {
            result = await context.QueryAsync<PackageSearchResult>(
                cli.Value("source"),
                orchestrator => orchestrator.SearchAsync(id, ShowSearchLimit, null, ct),
                (provider, token) => provider.SearchAsync(id, ShowSearchLimit, token),
                ct);

            var matches = result.Items.Where(package => Same(package.Identity.PackageId, id)).ToList();
            items = matches.Select(package => PackageItem(package.Identity, package.Name, package.Version, null)).ToList();

            // A busca por texto pode não trazer o ID (uma fonte com defeito muda a saída): consulta o ID diretamente.
            if (items.Count == 0)
                directMatch = await FindByIdAsync(cli, id, ct);

            // Os detalhes só aparecem na saída humana: o envelope --json continua como era.
            if (!cli.Has("json") && (directMatch ?? items.FirstOrDefault()) is { Provider: { } provider, Id: { } packageId })
                details = await DetailsAsync(new PackageIdentity(provider, packageId), ct);
        }

        if (directMatch is not null)
        {
            var found = context.Emit(cli, "show", ExitCodes.Success, StatusFor(ExitCodes.Success), null, [directMatch], FailuresOf(result));
            WriteDetails(details);
            return found;
        }

        var code = items.Count == 0 ? ExitCodes.Failure : ExitCodes.Success;
        var message = items.Count == 0 ? $"Pacote '{id}' não encontrado." : null;
        var exit = context.Emit(cli, "show", code, StatusFor(code), message, items, FailuresOf(result));
        WriteDetails(details);
        return exit;
    }

    private async Task<PackageDetails?> DetailsAsync(PackageIdentity identity, CancellationToken ct) =>
        services.Registry.Resolve(identity.ProviderId).Value is IPackageDetailsProvider provider
            ? (await provider.GetDetailsAsync(identity, ct)).Value
            : null;

    private void WriteDetails(PackageDetails? details)
    {
        if (details is null)
            return;

        (string Label, string? Value)[] fields =
        [
            ("Editor", details.Publisher),
            ("Licença", details.License),
            ("Site", details.Homepage),
            ("Descrição", details.Description?.ReplaceLineEndings(" ").Trim()),
        ];
        var filled = fields.Where(field => !string.IsNullOrWhiteSpace(field.Value)).ToList();
        if (filled.Count == 0)
            return;

        context.Writer.BlankLine();
        foreach (var (label, value) in filled)
            context.Stdout.WriteLine($"{label}: {value}");
    }

    /// <summary>
    /// Consulta o ID exato no provedor; nulo quando ele não existe ou o provedor não tem essa consulta. Sem fonte
    /// informada, procura no WinGet e, se o ID tiver o formato da Microsoft Store, também nela.
    /// </summary>
    private async Task<CliItem?> FindByIdAsync(CliArguments cli, string id, CancellationToken ct)
    {
        if (ProviderIdFor(cli.Value("source")) is { } chosen)
            return await FindByIdAsync(chosen, id, ct);

        return await FindByIdAsync(ProviderIds.WinGet, id, ct)
            ?? (StoreIdentity.IsProductId(id) ? await FindByIdAsync(ProviderIds.MicrosoftStore, id, ct) : null);
    }

    private async Task<CliItem?> FindByIdAsync(string providerId, string id, CancellationToken ct)
    {
        if (services.Registry.Resolve(providerId).Value is not IPackageDetailsProvider details)
            return null;

        var identity = new PackageIdentity(providerId, id);
        var versions = await details.ListVersionsAsync(identity, ct);
        if (versions.Value is [var latest, ..])
            return PackageItem(identity, id, latest, null);

        // A Store não lista versões e a busca dela não aceita o ID do produto: só os detalhes dizem se ele existe.
        return versions.Value is not null && (await details.GetDetailsAsync(identity, ct)).Value is { } found
            ? PackageItem(found.Identity, found.Name, found.Version, null)
            : null;
    }

    /// <summary>Lists every version the provider offers for one package (<c>show --versions</c>), in the order the provider reports them.</summary>
    private async Task<int> ShowVersionsAsync(CliArguments cli, string id, CancellationToken ct)
    {
        var providerId = ProviderIdFor(cli.Value("source")) ?? ProviderIds.WinGet;
        var resolved = services.Registry.Resolve(providerId);
        if (!resolved.IsSuccess || resolved.Value is null)
            return context.Emit(cli, "show", ExitCodes.Failure, StatusFor(ExitCodes.Failure), null, null,
                [new CliFailure(providerId, nameof(OperationErrorCode.ProviderUnavailable), resolved.Message ?? "provedor indisponível.")]);

        if (resolved.Value is not IPackageDetailsProvider details)
            return context.Emit(cli, "show", ExitCodes.Failure, StatusFor(ExitCodes.Failure), null, null,
                [new CliFailure(providerId, nameof(OperationErrorCode.NotSupported), $"'show --versions' não é suportado pelo provedor {providerId}.")]);

        var versions = await details.ListVersionsAsync(new PackageIdentity(providerId, id), ct);
        if (versions.Value is null)
            return context.Emit(cli, "show", ExitCodes.Failure, StatusFor(ExitCodes.Failure), null, null,
                [new CliFailure(providerId, nameof(OperationErrorCode.Unknown), versions.Message ?? $"falha ao listar versões de '{id}'.")]);

        var items = versions.Value.Select(version => PackageItem(new PackageIdentity(providerId, id), id, version, null)).ToList();
        var message = items.Count == 0 ? $"Nenhuma versão encontrada para '{id}'." : null;
        var code = items.Count == 0 ? ExitCodes.Failure : ExitCodes.Success;
        return context.Emit(cli, "show", code, StatusFor(code), message, items);
    }

    public async Task<int> ListAsync(CliArguments cli, CancellationToken ct)
    {
        var filter = cli.Value("query");
        AggregatedResult<InstalledPackage> result;
        using (StartQueryProgress(cli, "Listando pacotes instalados"))
        {
            result = await context.QueryAsync<InstalledPackage>(
                cli.Value("source"),
                orchestrator => orchestrator.GetInstalledAsync(null, ct),
                (provider, token) => provider.GetInstalledAsync(token),
                ct);
        }

        var items = result.Items
            .Where(package => filter is null || Contains(package.Name, filter) || Contains(package.Identity.PackageId, filter))
            .Select(package => PackageItem(package.Identity, package.Name, package.InstalledVersion, package.AvailableVersion))
            .ToList();

        // Sem nada para mostrar e com falha na consulta, não há como afirmar que não há pacotes.
        var failures = FailuresOf(result);
        var incomplete = items.Count == 0 && failures.Count > 0;
        var code = incomplete ? ExitCodes.Failure : ExitCodes.Success;
        var message = incomplete ? "A listagem ficou incompleta; não foi possível consultar todos os gerenciadores."
            : items.Count == 0 ? "Nenhum pacote instalado encontrado." : null;
        return context.Emit(cli, "list", code, StatusFor(code), message, items, failures);
    }

    public async Task<int> UpdatesAsync(CliArguments cli, CancellationToken ct)
    {
        var includeSuppressed = cli.Has("include-suppressed");
        AggregatedResult<InstalledPackage> result;
        using (StartQueryProgress(cli, "Verificando atualizações"))
        {
            result = await context.QueryAsync<InstalledPackage>(
                cli.Value("source"),
                orchestrator => orchestrator.GetUpgradesAsync(
                    includeUnknown: cli.Has("include-unknown"),
                    cancellationToken: ct,
                    includeSuppressed: true),
                (provider, token) => provider.GetUpgradesAsync(cli.Has("include-unknown"), token),
                ct);
        }

        var stuck = services.Packages.StuckUpgrades;
        var suppressedCount = stuck is null
            ? 0
            : result.Items.Count(package => stuck.IsSuppressed(package.Identity, package.InstalledVersion, package.AvailableVersion));

        var visible = includeSuppressed || stuck is null
            ? result.Items
            : result.Items
                .Where(package => !stuck.IsSuppressed(package.Identity, package.InstalledVersion, package.AvailableVersion))
                .ToList();

        var items = visible
            .Select(package => PackageItem(package.Identity, package.Name, package.InstalledVersion, package.AvailableVersion))
            .ToList();

        var failures = FailuresOf(result);
        var incomplete = items.Count == 0 && failures.Count > 0;
        var code = incomplete ? ExitCodes.Failure : ExitCodes.Success;
        var message = incomplete ? IncompleteUpgradesMessage
            : items.Count == 0
            ? suppressedCount > 0
                ? $"Nenhuma atualização disponível ({suppressedCount} suprimida(s) após repetições sem avanço de versão; use --include-suppressed para exibir)."
                : "Nenhuma atualização disponível."
            : null;
        return context.Emit(cli, "updates", code, StatusFor(code), message, items, failures);
    }

    public async Task<int> InstallAsync(CliArguments cli, CancellationToken ct)
    {
        var id = cli.Positional(0)!;
        var providerId = ProviderIdFor(cli.Value("source")) ?? await DefaultProviderIdAsync(ct);
        var request = new InstallRequest(
            new PackageIdentity(providerId, id),
            cli.Value("version"),
            ParseScope(cli.Value("scope") ?? (await PackageSettingsAsync(ct))?.DefaultScope),
            Silent: !cli.Has("interactive"),
            CustomArguments: cli.Value("override"),
            Force: cli.Has("force"));

        if (cli.Has("json"))
        {
            var installed = await services.Packages.InstallAsync(request, null, ct);
            return context.EmitOperation(cli, "install", $"{id} ({providerId})", installed);
        }

        context.Writer.Title($"Instalando {id} ({CliMessages.ProviderDisplayName(providerId)})");
        context.Writer.BlankLine();
        var (result, code) = await RunOneAsync(cli, new CliOperationTarget(id, cli.Value("version"), null), providerId, "Instalando",
            progress => services.Packages.InstallAsync(request, progress, ct));
        return Finish(result, "instalado", "instalados", code);
    }

    public async Task<int> UpgradeAsync(CliArguments cli, CancellationToken ct)
    {
        if (cli.Has("all"))
            return await UpgradeAllAsync(cli, ct);

        var id = cli.Positional(0)!;
        var providerId = ProviderIdFor(cli.Value("source")) ?? await DefaultProviderIdAsync(ct);
        var request = new InstallRequest(new PackageIdentity(providerId, id));

        if (cli.Has("json"))
        {
            var upgraded = await services.Packages.UpgradeAsync(request, null, ct);
            return context.EmitOperation(cli, "upgrade", $"{id} ({providerId})", upgraded);
        }

        context.Writer.Title($"Atualizando {id} ({CliMessages.ProviderDisplayName(providerId)})");
        context.Writer.BlankLine();
        var (result, code) = await RunOneAsync(cli, new CliOperationTarget(id, null, null), providerId, "Instalando",
            progress => services.Packages.UpgradeAsync(request, progress, ct));
        return Finish(result, "atualizado", "atualizados", code);
    }

    private async Task<int> UpgradeAllAsync(CliArguments cli, CancellationToken ct)
    {
        var json = cli.Has("json");
        var includeUnknown = cli.Has("include-unknown");

        AggregatedResult<InstalledPackage> upgrades;
        using (StartQueryProgress(cli, "Verificando atualizações"))
        {
            upgrades = await context.QueryAsync<InstalledPackage>(
                cli.Value("source"),
                orchestrator => orchestrator.GetUpgradesAsync(includeUnknown: includeUnknown, cancellationToken: ct, includeSuppressed: true),
                (provider, token) => provider.GetUpgradesAsync(includeUnknown, token),
                ct);
        }

        // Filtra aqui, e não no orquestrador, para contar os retidos e valer também com --source.
        var stuck = services.Packages.StuckUpgrades;
        var eligible = upgrades.Items
            .Where(package => stuck is null
                || !stuck.IsSuppressed(package.Identity, package.InstalledVersion, package.AvailableVersion))
            .ToList();

        var failures = FailuresOf(upgrades);
        var queryFailures = failures.Count;
        var items = new List<CliItem>();
        var code = eligible.Count == 0 && failures.Count > 0 ? ExitCodes.Failure : ExitCodes.Success;

        var targets = eligible
            .Select(package => new CliOperationTarget(package.Identity.PackageId, package.InstalledVersion, package.AvailableVersion))
            .ToList();
        var report = new CliOperationReport(context.Writer, targets);
        if (!json)
        {
            var blocked = upgrades.Items.Count - eligible.Count;
            if (eligible.Count > 0)
            {
                context.Writer.Title($"Atualizando {CliMessages.Count(eligible.Count, "pacote", "pacotes")}");
                if (queryFailures > 0)
                    context.Writer.Warning("A verificação de atualizações ficou incompleta; nem todos os gerenciadores responderam.");
            }
            else if (queryFailures == 0)
            {
                context.Writer.Summary("Nenhuma atualização disponível.");
            }
            else
            {
                context.Writer.Warning(IncompleteUpgradesMessage);
            }

            if (blocked > 0)
                context.Writer.Warning($"{CliMessages.Count(blocked, "atualização retida", "atualizações retidas")} por repetir sem avanço de versão.");

            if (eligible.Count > 0)
                context.Writer.BlankLine();

            WriteFailures(failures);
        }

        var succeeded = 0;
        for (var index = 0; index < eligible.Count; index++)
        {
            var package = eligible[index];
            ct.ThrowIfCancellationRequested();
            var request = new InstallRequest(package.Identity);
            OperationResult result;
            if (json)
            {
                result = await services.Packages.UpgradeAsync(request, null, ct);
            }
            else
            {
                var label = report.ProgressLabel(index, targets[index]);
                result = await ReportAsync(cli, report, targets[index], label, "Instalando",
                    progress => services.Packages.UpgradeAsync(request, progress, ct));
            }

            code = ExitCodes.Combine(code, ExitCodes.From(result));
            items.Add(OperationItem(package.Identity.PackageId, package.Identity.ProviderId, package.Name, result));
            if (result.IsSuccess)
            {
                succeeded++;
                continue;
            }

            var failure = FailureOf($"{package.Identity.ProviderId}/{package.Identity.PackageId}", result);
            failures.Add(failure);
            if (!json)
                WriteFailures([failure]);
        }

        if (json)
        {
            var message = eligible.Count > 0 ? null
                : queryFailures > 0 ? IncompleteUpgradesMessage : "Nenhuma atualização disponível.";
            return context.Emit(cli, "upgrade", code, StatusFor(code), message, items, failures);
        }

        if (eligible.Count > 0)
            context.Writer.BlankLine();

        var failed = eligible.Count - succeeded + queryFailures;
        if (eligible.Count > 0 || failed > 0)
            context.Writer.Summary(CliMessages.OperationSummary(succeeded, failed, "atualizado", "atualizados"));
        return code;
    }

    private CliProgressRenderer? StartQueryProgress(CliArguments cli, string message) =>
        context.StartActivity(cli, message);

    private async Task<OperationResult> ReportAsync(
        CliArguments cli,
        CliOperationReport report,
        CliOperationTarget target,
        string? progressLabel,
        string initialStageMessage,
        Func<IProgress<OperationProgress>?, Task<OperationResult>> operation)
    {
        OperationResult result;
        using (var progress = context.ProgressFor(cli, progressLabel))
        {
            progress?.Report(new OperationProgress("operation", Message: initialStageMessage));
            try
            {
                result = await operation(progress);
            }
            catch (OperationCanceledException)
            {
                progress?.Dispose();
                report.Abort(target);
                throw;
            }
        }

        report.Complete(target, result);
        return result;
    }

    private async Task<(OperationResult Result, int Code)> RunOneAsync(
        CliArguments cli,
        CliOperationTarget target,
        string providerId,
        string initialStageMessage,
        Func<IProgress<OperationProgress>?, Task<OperationResult>> operation)
    {
        var report = new CliOperationReport(context.Writer, [target]);
        var result = await ReportAsync(cli, report, target, target.Id, initialStageMessage, operation);
        context.Writer.BlankLine();
        if (!result.IsSuccess)
            WriteFailures([FailureOf($"{providerId}/{target.Id}", result)]);

        return (result, ExitCodes.From(result));
    }

    private int Finish(OperationResult result, string singular, string plural, int code)
    {
        var succeeded = result.IsSuccess ? 1 : 0;
        context.Writer.Summary(CliMessages.OperationSummary(succeeded, 1 - succeeded, singular, plural));
        return code;
    }

    private void WriteFailures(IReadOnlyList<CliFailure> failures)
    {
        foreach (var failure in failures)
            CliMessages.WriteFailure(context.Writer, failure, isWarning: false);
    }

    public async Task<int> UninstallAsync(CliArguments cli, CancellationToken ct)
    {
        var id = cli.Positional(0)!;
        var providerId = ProviderIdFor(cli.Value("source")) ?? ProviderIds.WinGet;
        var request = new UninstallRequest(new PackageIdentity(providerId, id), ParseScope(cli.Value("scope")), Silent: true);
        var mode = cli.Value("leftovers");
        var snapshot = mode is null ? null : await CaptureLeftoversAsync(cli, id, providerId, ct);
        var json = cli.Has("json");
        // Só "remove" pediu limpeza: a foto fica gravada para continuar se este comando for interrompido.
        var key = PendingLeftoverStore.KeyOf(providerId, id);
        var pending = mode == "remove" && snapshot is not null
            ? services.Leftovers!.Pending.Save(key, snapshot, uninstalled: false)
            : null;
        OperationResult result;
        if (json)
        {
            result = await services.Packages.UninstallAsync(request, null, ct);
        }
        else
        {
            context.Writer.Title($"Desinstalando {id} ({CliMessages.ProviderDisplayName(providerId)})");
            context.Writer.BlankLine();
            (result, _) = await RunOneAsync(cli, new CliOperationTarget(id, null, null), providerId, "Removendo",
                progress => services.Packages.UninstallAsync(request, progress, ct));
        }

        if (mode is null || !result.IsSuccess)
        {
            return json
                ? context.EmitOperation(cli, "uninstall", $"{id} ({providerId})", result)
                : Finish(result, "desinstalado", "desinstalados", ExitCodes.From(result));
        }

        var items = new List<CliItem>();
        var suffix = string.Empty;
        var code = ExitCodes.From(result);
        if (snapshot is null)
        {
            suffix = "Não foi possível identificar as sobras deste pacote.";
        }
        else if (result.Status == OperationStatus.NeedsReboot)
        {
            // Antes do reinício o Windows ainda vai apagar arquivos: a lista estaria errada.
            suffix = "As sobras só podem ser verificadas depois de reiniciar o Windows.";
            if (pending is not null)
            {
                services.Leftovers!.Pending.Save(key, snapshot, uninstalled: true, afterReboot: true);
                suffix += " O aplicativo oferece a limpeza quando for aberto.";
            }
        }
        else
        {
            if (pending is not null)
                pending = services.Leftovers!.Pending.Save(key, snapshot, uninstalled: true);
            var leftovers = await services.Leftovers!.ScanAsync(snapshot, ct);
            // "remove" só apaga o que é provadamente do pacote; sugestões nunca saem pela CLI.
            var removals = mode == "remove"
                ? await services.Leftovers.RemoveAsync(snapshot, leftovers.Where(item => item.Certain).ToList(), ct)
                : [];
            if (pending is not null)
                services.Leftovers.Pending.Settle(pending, removals);
            foreach (var item in leftovers)
            {
                var removal = removals.FirstOrDefault(done => done.Item == item);
                var status = removal is null ? item.Certain ? "leftover" : "suggestion" : removal.Removed ? "removed" : "failed";
                items.Add(new CliItem("leftover", providerId, item.Target, item.Kind.ToString(), null, null, status,
                    removal?.Error ?? item.Reason));
            }

            suffix = leftovers.Count == 0 ? "Nenhuma sobra encontrada." : $"Sobras: {leftovers.Count}.";
            if (removals.Count(removal => !removal.Removed) is > 0 and var failed)
            {
                suffix += $" Não removidas: {failed}.";
                code = ExitCodes.Combine(code, ExitCodes.Failure);
            }
        }

        if (json)
            return context.Emit(cli, "uninstall", code, StatusFor(code), $"uninstall concluído: {id} ({providerId}). {suffix}", items);

        if (items.Count > 0)
            context.Emit(cli, "uninstall", code, StatusFor(code), null, items);

        context.Writer.Summary($"{CliMessages.OperationSummary(1, 0, "desinstalado", "desinstalados")} {suffix}");
        return code;
    }

    // O nome e a versão vêm da lista de instalados, antes de desinstalar.
    private async Task<LeftoverSnapshot?> CaptureLeftoversAsync(CliArguments cli, string id, string providerId, CancellationToken ct)
    {
        if (services.Leftovers is null)
            return null;

        var installed = await context.QueryAsync<InstalledPackage>(
            providerId,
            orchestrator => orchestrator.GetInstalledAsync(cancellationToken: ct),
            (provider, token) => provider.GetInstalledAsync(token),
            ct);
        var package = installed.Items.FirstOrDefault(item => Same(item.Identity.PackageId, id));
        return package is null ? null : await services.Leftovers.CaptureAsync(package.Name, package.InstalledVersion, ct);
    }

    /// <summary>Preferências de <c>config</c>; nulo quando não há armazenamento ou a leitura falha.</summary>
    private async Task<PackageSettings?> PackageSettingsAsync(CancellationToken ct) =>
        services.Settings is { } store ? (await store.LoadAsync(ct)).Value?.Packages : null;

    private async Task<string> DefaultProviderIdAsync(CancellationToken ct) =>
        ProviderIdFor((await PackageSettingsAsync(ct))?.DefaultSource) ?? ProviderIds.WinGet;

    private static int LimitOf(CliArguments cli) =>
        int.Parse(cli.Value("limit") ?? DefaultSearchLimit.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    private static bool Same(string? left, string right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static bool Contains(string? text, string fragment) =>
        text is not null && text.Contains(fragment, StringComparison.OrdinalIgnoreCase);
}
