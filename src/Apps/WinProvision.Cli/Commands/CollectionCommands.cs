using System.ComponentModel;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using WinProvision.Core.Ipc;
using WinProvision.Cli.Output;
using WinProvision.Cli.Parsing;
using WinProvision.Cli.Runtime;
using WinProvision.Contracts.Execution;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Contracts.Providers;
using WinProvision.Contracts.Provisioning;
using WinProvision.Core.Diagnostics;
using WinProvision.Core.Process;
using WinProvision.Engine.Base.Bundles;
using WinProvision.Extensions.OfflinePackage;
using WinProvision.Orchestration;
using WinProvision.Platform.InstallOptions;
using WinProvision.Providers.Provisioning.Profile;
using static WinProvision.Cli.Commands.CliContext;
using static WinProvision.Cli.Runtime.CliRunner;

namespace WinProvision.Cli.Commands;

/// <summary>
/// <c>winprovision collection apply &lt;pasta&gt;</c>: aplica, nesta ordem, o <c>profile.json</c> (Configurações),
/// <c>collection.zip</c> (offline) ou <c>collection.ubundle</c> (online) e o <c>office.xml</c>, todos opcionais,
/// com novas tentativas por item, gravando <c>result.json</c> e
/// preservando a regra de elevação por usuário (<see cref="FirstLogonTask"/>) e a retomada após reinício ou queda de rede.
/// </summary>
internal sealed class CollectionCommands(CliContext context)
{
    private CollectionProgressPublisher? _window;

    // Só na tela do primeiro logon: item em andamento, tentativas dele e o log que o botão "Ver log" abre.
    private bool _setup;
    private bool _reboot;
    private string? _currentKey;
    private int _attempt;

    private const string ApplyCommand = "collection apply";
    private const string ExportCommand = "collection export";
    private const string OfficeProvider = "office";
    private const string VmToolsProvider = "vmtools";
    private const string SettingsProvider = "settings";
    private const int Retries = 2;
    private static readonly TimeSpan RetryPause = TimeSpan.FromSeconds(10);

    /// <summary>Com a pausa entre as consultas, cerca de 5 minutos, como na tarefa de retomada.</summary>
    private const int NetworkPolls = 30;

    private const int OfflineExitCode = 10;
    private const string LeftForResume = "sem internet; fica para a retomada.";
    private bool? _online;
    private readonly CliServices services = context.Services;

    public async Task<int> ExportAsync(CliArguments cli, CancellationToken ct)
    {
        var outputDir = Path.GetFullPath(cli.Positional(0)!);
        var collectionPath = cli.Value("collection") is { } collection ? Path.GetFullPath(collection) : null;
        var profilePath = cli.Value("profile") is { } profile ? Path.GetFullPath(profile) : null;
        var msiPath = Path.GetFullPath(cli.Value("msi")!);
        var officePath = cli.Value("office") is { } office ? Path.GetFullPath(office) : null;
        var offline = cli.Has("offline");

        if (collectionPath is not null && !File.Exists(collectionPath))
            return Refuse(ExportCommand, cli, ExitCodes.Usage, collectionPath, OperationErrorCode.InvalidArgument, "arquivo de coleção não encontrado.");
        if (!File.Exists(msiPath))
            return Refuse(ExportCommand, cli, ExitCodes.Usage, msiPath, OperationErrorCode.InvalidArgument, "instalador MSI não encontrado.");
        if (officePath is not null && !File.Exists(officePath))
            return Refuse(ExportCommand, cli, ExitCodes.Usage, officePath, OperationErrorCode.InvalidArgument, "arquivo office.xml não encontrado.");

        PortableProfile? portable = null;
        if (profilePath is not null)
        {
            var read = await ProfileFolder.ReadAsync(profilePath, ct);
            if (!read.IsSuccess || read.Value is null)
                return Refuse(ExportCommand, cli, ExitCodes.Usage, profilePath, read.ErrorCode, read.Message ?? "perfil inválido.");
            portable = read.Value;
        }

        IReadOnlyList<OfflineSkipped> skipped = [];
        string? tempZip = null;
        string? onlineBundlePath = null;
        string? offlineZipPath = null;

        try
        {
            if (offline && collectionPath!.EndsWith(".ubundle", StringComparison.OrdinalIgnoreCase))
            {
                var parsed = PackageBundleCodec.Parse(await File.ReadAllBytesAsync(collectionPath, ct));
                if (!parsed.IsSuccess || parsed.Value is null)
                    return Refuse(ExportCommand, cli, ExitCodes.From(parsed), collectionPath, parsed.ErrorCode, parsed.Message ?? "coleção inválida.");

                tempZip = Path.Combine(Path.GetTempPath(), $"winprovision-app-{Guid.NewGuid():N}.zip");
                var requests = parsed.Value.Entries.Select(e => new OfflineRequest(e.ProviderId, e.PackageId, e.Name ?? e.PackageId, e.Version)).ToList();
                var builder = new OfflinePackageBuilder((request, directory, token) => services.Packages.DownloadForOfflineAsync(
                    new PackageIdentity(request.ProviderId, request.PackageId, null), directory, token), AppContext.BaseDirectory);

                using var progress = context.ProgressFor(cli, ProvisioningMediaLayout.OfflineCollectionFileName);
                var report = await builder.BuildAsync(requests, tempZip, progress, ct);
                skipped = report.Skipped;
                if (report.ZipPath is null)
                {
                    var skippedFailures = skipped.Select(s => new CliFailure($"{s.ProviderId}/{s.PackageId}", nameof(OperationErrorCode.NotSupported), s.Reason)).ToList();
                    return context.Emit(cli, ExportCommand, ExitCodes.Failure, "failed",
                        "nenhum pacote pôde ser incluído no ZIP offline.", null, skippedFailures);
                }

                offlineZipPath = report.ZipPath;
            }
            else if (collectionPath?.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) == true)
            {
                offlineZipPath = collectionPath;
            }
            else
            {
                onlineBundlePath = collectionPath;
            }

            var exported = AppFolderExporter.Export(new AppFolderExportRequest(
                outputDir,
                msiPath,
                OnlineBundlePath: onlineBundlePath,
                OfflineZipPath: offlineZipPath,
                OfficeXmlPath: officePath,
                Skipped: skipped,
                ProfilePath: portable?.ProfilePath,
                ProfileImages: portable?.Images));

            if (!exported.IsSuccess || exported.Value is null)
                return Refuse(ExportCommand, cli, ExitCodes.From(exported), outputDir, exported.ErrorCode, exported.Message ?? "falha ao exportar pasta App.");

            var value = exported.Value;
            var items = new List<CliItem>
            {
                new("file", "app", Path.GetFileName(value.MsiPath), Path.GetFileName(value.MsiPath), null, null, "copied", value.MsiPath),
            };
            if (value.CollectionPath is not null)
                items.Add(new("file", "app", Path.GetFileName(value.CollectionPath), Path.GetFileName(value.CollectionPath), null, null, "copied", value.CollectionPath));
            if (value.OfficeXmlPath is not null)
                items.Add(new("file", "app", Path.GetFileName(value.OfficeXmlPath), Path.GetFileName(value.OfficeXmlPath), null, null, "copied", value.OfficeXmlPath));

            if (value.ProfilePath is not null)
                items.Add(new("file", "app", Path.GetFileName(value.ProfilePath), Path.GetFileName(value.ProfilePath), null, null, "copied", value.ProfilePath));

            var failures = skipped.Select(s => new CliFailure($"{s.ProviderId}/{s.PackageId}", nameof(OperationErrorCode.NotSupported), s.Reason)).ToList();
            var code = failures.Count > 0 ? ExitCodes.Partial : ExitCodes.Success;
            var message = $"Pasta pronta em {value.AppDirectory}." + (failures.Count > 0 ? $" {failures.Count} pacote(s) ficaram fora do ZIP offline." : "");
            return context.Emit(cli, ExportCommand, code, StatusFor(code), message, items, failures);
        }
        finally
        {
            if (tempZip is not null && File.Exists(tempZip))
                File.Delete(tempZip);
        }
    }

    public async Task<int> ApplyAsync(CliArguments cli, CancellationToken ct)
    {
        var folder = Path.GetFullPath(cli.Positional(0)!);
        if (!Directory.Exists(folder))
            return Refuse(ApplyCommand, cli, ExitCodes.Usage, folder, OperationErrorCode.InvalidArgument, "pasta da coleção não encontrada.");

        var zipPath = Path.Combine(folder, ProvisioningMediaLayout.OfflineCollectionFileName);
        var bundlePath = Path.Combine(folder, ProvisioningMediaLayout.OnlineCollectionFileName);
        var officePath = Path.Combine(folder, ProvisioningMediaLayout.OfficeXmlFileName);

        var hasZip = File.Exists(zipPath);
        var hasBundle = !hasZip && File.Exists(bundlePath);
        var hasOffice = File.Exists(officePath);
        var officeFiles = !hasOffice ? []
            : ProvisioningMediaLayout.OfficeXmlFileNames.Select(name => Path.Combine(folder, name)).Where(File.Exists).ToList();
        var profilePath = Path.Combine(folder, ProvisioningMediaLayout.ProfileFileName);
        var hasProfile = File.Exists(profilePath);

        if (!hasZip && !hasBundle && !hasOffice && !hasProfile)
        {
            return Refuse(ApplyCommand, cli, ExitCodes.Usage, folder, OperationErrorCode.InvalidArgument,
                $"nenhum arquivo esperado encontrado ({ProvisioningMediaLayout.ProfileFileName}, {ProvisioningMediaLayout.OfflineCollectionFileName}, {ProvisioningMediaLayout.OnlineCollectionFileName} ou {ProvisioningMediaLayout.OfficeXmlFileName}).");
        }

        // Uma imagem que falte vira falha da própria etapa; aqui ela só não entra na cópia nem no hash.
        var portable = hasProfile ? (await ProfileFolder.ReadAvailableAsync(profilePath, ct)).Value : null;
        var profileFiles = !hasProfile ? []
            : portable is null ? [profilePath]
            : portable.Images.Select(image => Path.GetFullPath(image, folder)).Prepend(profilePath).ToList();
        var newUsers = cli.Has("new-users");

        var relaunched = cli.Has("relaunched");

        // O computador não suspende no meio; o pedido é solto ao sair, com ou sem erro.
        using var awake = relaunched ? null : services.KeepAwake?.Invoke();
        var childResultPath = cli.Value("child-result");
        var resultPath = relaunched && !string.IsNullOrWhiteSpace(childResultPath)
            ? Path.GetFullPath(childResultPath)
            : services.AppResultPath ?? ProvisioningMediaLayout.InstalledAppResultPath;
        var startedAt = DateTimeOffset.UtcNow;
        var resumeFolder = System.Environment.ExpandEnvironmentVariables(
            services.CollectionResumeDirectory ?? CollectionResumePlanner.DefaultFolder);
        var resumeStatePath = Path.Combine(resumeFolder, "resume-state.json");
        // A instalação é de um administrador, na própria sessão: numa conta comum (mesmo com a senha de outro
        // administrador no UAC) os itens por usuário iriam para a conta errada. Nada é instalado.
        var waitsForAdministrator = !relaunched && (cli.Has("wait-for-admin")
            || services.ElevatedAsAnotherUser?.Invoke() == true
            || services.IsAdministratorAccount?.Invoke() == false);
        if (waitsForAdministrator && services.Environment.GetCurrent().Privilege == PrivilegeLevel.StandardUser)
            return await RefuseStandardAccountAsync(cli, folder, resumeFolder, await ArmThroughElevationAsync(cli, folder, resumeFolder, ct));

        // A retomada pode disparar enquanto a primeira execução ainda espera a internet: instalaria tudo duas vezes.
        string? lockError = null;
        using var running = relaunched ? null
            : TryHoldApplyLock(CollectionResumePlanner.LockPath(resumeFolder), System.Environment.IsPrivilegedProcess, out lockError);
        if (lockError is not null)
            return Refuse(ApplyCommand, cli, ExitCodes.Failure, folder, OperationErrorCode.InstallerLocked, lockError);

        var requiresInternet = hasBundle || hasOffice || portable?.Profile.System.Dns?.Preset is not null;
        var collectionHash = ComputeCollectionHash(
            hasZip ? zipPath : null,
            hasBundle ? bundlePath : null,
            hasOffice ? officePath : null,
            [.. officeFiles.Skip(1), .. profileFiles]);
        if (waitsForAdministrator)
        {
            var armedPath = Path.Combine(resumeFolder, ProvisioningMediaLayout.ResumeArmedFileName);
            var waiting = LoadResumeState(resumeStatePath, collectionHash);
            Forget(armedPath);
            // A contagem só recomeça com outra coleção ou a pedido de uma conta comum (--wait-for-admin). Uma retomada
            // elevada que continua sem poder instalar gasta tentativas e desiste, em vez de repetir para sempre.
            if (waiting is null || cli.Has("wait-for-admin"))
            {
                Forget(Path.Combine(resumeFolder, CollectionResumePlanner.GaveUpFileName));
                Forget(Path.Combine(resumeFolder, CollectionResumePlanner.AttemptsFileName));
            }
            else if (File.Exists(Path.Combine(resumeFolder, CollectionResumePlanner.GaveUpFileName)))
            {
                return await RefuseStandardAccountAsync(cli, folder, resumeFolder, armed: false);
            }

            // Sem o estado, a primeira retomada se veria como outra coleção e zeraria a própria contagem.
            SaveResumeState(resumeStatePath, collectionHash, DateTimeOffset.UtcNow, waiting?.Items ?? []);
            await TryScheduleAnswerCleanupAsync(ct);
            var armed = await TryScheduleResumeAsync(folder, portable, allowUnsigned: cli.Has("allow-unsigned"), requiresInternet,
                IsSilent(cli), newUsers, anyAdministrator: true, cli.Has("setup-screen"), ct);
            if (armed)
                MarkArmed(armedPath);
            return await RefuseStandardAccountAsync(cli, folder, resumeFolder, armed);
        }

        // O filho também lê o estado (só o pai o grava): sem isso ele repetiria o que o pai já registrou.
        var previousState = LoadResumeState(resumeStatePath, collectionHash);
        var alreadyDone = previousState?.Items
            .Where(i => i.Status is AppCollectionItemStatus.Installed or AppCollectionItemStatus.Skipped)
            .Select(i => ItemKey(i.Provider, i.Id))
            .ToHashSet(StringComparer.OrdinalIgnoreCase)
            ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var reportItems = new List<AppCollectionResultItem>();
        var cliItems = new List<CliItem>();
        var failures = new List<CliFailure>();
        var exitCode = ExitCodes.Success;
        var allowUnsigned = cli.Has("allow-unsigned");

        await using var window = relaunched ? null : OpenProgressWindow(cli);
        _window = window;
        _setup = window is not null && cli.Has("setup-screen");

        var previousWarnings = (previousState?.Items ?? []).Where(i => i.Warning)
            .ToDictionary(i => ItemKey(i.Provider, i.Id), i => i.Message, StringComparer.OrdinalIgnoreCase);
        // Os ajustes de novos usuários vão num script só: se a limpeza ou a descarga do hive falhou, são todos refeitos.
        if (previousState?.Items.Any(i => i.Provider == SettingsProvider && i.Status == AppCollectionItemStatus.Failed
                && i.Id is "newUsers:" + NewUsersApplier.CleanupStep or "newUsers:" + NewUsersApplier.UnloadStep) == true)
        {
            alreadyDone.RemoveWhere(key => key.StartsWith(ItemKey(SettingsProvider, "newUsers:"), StringComparison.OrdinalIgnoreCase));
        }

        // O que já estava concluído continua no estado mesmo que esta execução pare antes de chegar lá.
        IReadOnlyList<AppCollectionResultItem> StateItems() =>
        [
            .. reportItems,
            .. (previousState?.Items ?? []).Where(previous => alreadyDone.Contains(ItemKey(previous.Provider, previous.Id))
                && !reportItems.Any(i => ItemKey(i.Provider, i.Id) == ItemKey(previous.Provider, previous.Id))),
        ];

        void Record(string provider, string id, string name, string status, string? message, int itemExitCode)
        {
            Show(provider, id, name, status, message, itemExitCode == ExitCodes.Partial, itemExitCode == ExitCodes.RebootRequired);
            AppendScreenLog($"{provider}/{id}: {status}{(message is null ? "" : $" - {message}")}");
            reportItems.Add(new AppCollectionResultItem
            {
                Provider = provider,
                Id = id,
                Status = status,
                Message = message,
                Group = GroupOf(provider),
                Warning = itemExitCode == ExitCodes.Partial,
            });
            cliItems.Add(new CliItem(provider == SettingsProvider ? "step" : "package", provider, id, name, null, null, status, message));
            if (status == AppCollectionItemStatus.Failed)
                failures.Add(new CliFailure($"{provider}/{id}", nameof(OperationErrorCode.Unknown), message ?? "falha ao instalar."));
            exitCode = ExitCodes.Combine(exitCode, itemExitCode);
            if (!relaunched)
            {
                SaveResult(resultPath, startedAt, reportItems);
                SaveResumeState(resumeStatePath, collectionHash, startedAt, StateItems());
            }
            else if (!string.IsNullOrWhiteSpace(childResultPath))
            {
                // Andamento para a janela do processo pai; o resultado continua sendo gravado só no fim.
                SaveResult(ChildProgressPath(resultPath), startedAt, reportItems);
            }
        }

        // Depois de desistir, a mesma coleção só roda de novo quando alguém pedir: não volta a disparar sozinha.
        var gaveUpPath = Path.Combine(resumeFolder, CollectionResumePlanner.GaveUpFileName);
        var gaveUp = File.Exists(gaveUpPath) && previousState is not null;
        if (!relaunched && !gaveUp)
        {
            Forget(gaveUpPath);
            // Outra coleção não herda as tentativas. O estado é gravado já aqui para a retomada a reconhecer mesmo que o
            // primeiro item reinicie o computador.
            if (previousState is null)
            {
                Forget(Path.Combine(resumeFolder, CollectionResumePlanner.AttemptsFileName));
                if (services.Processes is not null)
                    SaveResumeState(resumeStatePath, collectionHash, startedAt, []);
            }
            await TryScheduleResumeAsync(folder, portable, allowUnsigned, requiresInternet, IsSilent(cli), newUsers, anyAdministrator: false,
                cli.Has("setup-screen"), ct);
        }

        if (_setup)
            await PublishPlanAsync(cli, folder, hasBundle ? bundlePath : null, officeFiles, hasProfile ? profilePath : null, newUsers, ct);

        Func<Task>? pendingSettings = null;
        try
        {
            // Antes dos pacotes: os drivers da VM podem ser o que falta para a rede.
            if (!relaunched)
                await ApplyVmToolsAsync(alreadyDone, Record, ct);

            // Configurações primeiro: não dependem de internet e não esperam os programas.
            if (hasProfile && !relaunched)
                pendingSettings = await ApplySettingsAsync(profilePath, newUsers, alreadyDone, previousWarnings, Record, ct);

            if (hasZip)
            {
                await ApplyOfflineAsync(folder, zipPath, allowUnsigned, relaunched, alreadyDone, Record, cli, ct);
            }
            else if (hasBundle && !relaunched && await PendingOnlineEntriesAsync(bundlePath, alreadyDone, ct) is { } pending
                && !await WaitForInternetAsync(AppCollectionGroup.Programs, ct))
            {
                foreach (var entry in pending)
                {
                    var done = alreadyDone.Contains(ItemKey(entry.ProviderId, entry.PackageId));
                    Record(entry.ProviderId, entry.PackageId, entry.Name ?? entry.PackageId,
                        done ? AppCollectionItemStatus.Skipped : AppCollectionItemStatus.Failed,
                        done ? "já processado anteriormente." : LeftForResume, done ? ExitCodes.Success : ExitCodes.Failure);
                }
            }
            else if (hasBundle)
            {
                await ApplyOnlineAsync(folder, bundlePath, allowUnsigned, relaunched, IsElevated(), alreadyDone, Record, cli, ct);
            }

            if (pendingSettings is not null)
                await pendingSettings();

            foreach (var file in relaunched ? [] : officeFiles)
            {
                var name = Path.GetFileName(file);
                if (!alreadyDone.Contains(ItemKey(OfficeProvider, name))
                    && !await WaitForInternetAsync(AppCollectionGroup.Programs, ct))
                {
                    Record(OfficeProvider, name, "Microsoft Office",
                        AppCollectionItemStatus.Failed, LeftForResume, ExitCodes.Failure);
                }
                else
                {
                    await ApplyOfficeAsync(file, alreadyDone, Record, cli, ct);
                }
            }
        }
        finally
        {
            // O filho (--relaunched) grava --child-result uma única vez ao final para o pai nunca ler resultado parcial.
            SaveResult(resultPath, startedAt, reportItems);
        }

        if (!relaunched && failures.Count > 0)
            SaveResumeState(resumeStatePath, collectionHash, startedAt, StateItems());

        if (!relaunched && failures.Count == 0)
            await TryClearResumeAsync(ct);

        // A retomada continua registrada quando há falha.
        window?.Publish(new CollectionProgressMessage(CollectionProgressChannel.Done, Resume: failures.Count > 0 && !gaveUp && !IsLastResumeAttempt(resumeFolder),
            Reboot: _reboot ? true : null, LogPath: _setup ? ScreenLogPath() : null));

        var installedCount = reportItems.Count(i => i.Status == AppCollectionItemStatus.Installed);
        var skippedCount = reportItems.Count(i => i.Status == AppCollectionItemStatus.Skipped);
        var failedCount = reportItems.Count(i => i.Status == AppCollectionItemStatus.Failed);
        var warningCount = reportItems.Count(i => i.Warning);
        var warnings = warningCount > 0 ? $", {warningCount} com aviso" : "";
        var summary = $"{installedCount} instalado(s), {skippedCount} pulado(s), {failedCount} falha(s){warnings}. Resultado em {resultPath}.";
        return context.Emit(cli, ApplyCommand, exitCode, StatusFor(exitCode), summary, cliItems, failures);
    }

    internal static bool IsUserScopedOnlineEntry(BundleEntry entry)
    {
        if (string.Equals(entry.ProviderId, ProviderIds.MicrosoftStore, StringComparison.OrdinalIgnoreCase))
            return true;

        var options = BundleInstallOptionsMapper.Parse(entry.InstallationOptions, entry.Version);
        return options.Scope == PackageScope.User;
    }

    internal async Task ApplyOnlineAsync(
        string folder,
        string bundlePath,
        bool allowUnsigned,
        bool relaunched,
        bool isPrivileged,
        HashSet<string> alreadyDone,
        Action<string, string, string, string, string?, int> record,
        CliArguments cli,
        CancellationToken ct)
    {
        var parsed = PackageBundleCodec.Parse(await File.ReadAllBytesAsync(bundlePath, ct));
        if (!parsed.IsSuccess || parsed.Value is null)
        {
            record("collection", Path.GetFileName(bundlePath), Path.GetFileName(bundlePath),
                AppCollectionItemStatus.Failed, parsed.Message ?? "coleção inválida.", ExitCodes.From(parsed));
            return;
        }

        IReadOnlyList<BundleEntry> entries = parsed.Value.Entries;
        if (relaunched)
        {
            var delegated = DelegatedKeys(cli);
            entries = entries.Where(e => IsUserScopedOnlineEntry(e)
                && (delegated is null || delegated.Contains(ItemKey(e.ProviderId, e.PackageId)))).ToList();
        }

        var providerReady = new Dictionary<string, OperationResult>(StringComparer.OrdinalIgnoreCase);
        var installedByProvider = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var providerId in entries.Select(e => e.ProviderId).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!relaunched)
            {
                // Preparação de gerenciador que exija administrador fica sempre no processo pai.
                var ready = await EnsureProviderReadyAsync(providerId, cli, ct);
                providerReady[providerId] = ready;
                if (ready.IsSuccess)
                    installedByProvider[providerId] = await LoadInstalledIdsAsync(providerId, ct);
            }
            else
            {
                providerReady[providerId] = OperationResult.Ok();
                installedByProvider[providerId] = await LoadInstalledIdsAsync(providerId, ct);
            }
        }

        if (!relaunched && isPrivileged)
        {
            var userEntries = entries.Where(IsUserScopedOnlineEntry).ToList();
            if (userEntries.Count > 0)
            {
                var pendingUserEntries = new List<BundleEntry>();
                foreach (var entry in userEntries)
                {
                    var name = entry.Name ?? entry.PackageId;
                    if (alreadyDone.Contains(ItemKey(entry.ProviderId, entry.PackageId)))
                    {
                        record(entry.ProviderId, entry.PackageId, name, AppCollectionItemStatus.Skipped, "já processado anteriormente.", ExitCodes.Success);
                        continue;
                    }

                    if (providerReady.TryGetValue(entry.ProviderId, out var ready) && !ready.IsSuccess)
                    {
                        record(entry.ProviderId, entry.PackageId, name, AppCollectionItemStatus.Failed,
                            ready.Message ?? $"gerenciador '{entry.ProviderId}' indisponível.", ExitCodes.From(ready));
                        continue;
                    }

                    if (installedByProvider.TryGetValue(entry.ProviderId, out var installed) && installed.Contains(entry.PackageId))
                    {
                        record(entry.ProviderId, entry.PackageId, name, AppCollectionItemStatus.Skipped, "já instalado.", ExitCodes.Success);
                        continue;
                    }

                    pendingUserEntries.Add(entry);
                }

                if (pendingUserEntries.Count > 0)
                {
                    await InstallDependenciesAsync(pendingUserEntries, installedByProvider, cli, ct);
                    var expected = pendingUserEntries.Select(e => (e.ProviderId, e.PackageId, e.Name ?? e.PackageId)).ToList();
                    ShowDelegation(expected);
                    var delegation = await RunUserItemsWithoutElevationAsync(folder, allowUnsigned, expected, ct: ct);
                    // A janela fica com o nome de cada item; o resultado abaixo só traz o id.
                    ShowChildItems(expected, delegation.Items);
                    foreach (var childItem in delegation.Items)
                    {
                        var childCode = childItem.Status == AppCollectionItemStatus.Failed ? ExitCodes.Failure : ExitCodes.Success;
                        record(childItem.Provider, childItem.Id, childItem.Id, childItem.Status, childItem.Message, childCode);
                    }
                    if (delegation.Error is not null)
                        context.Stderr.WriteLine($"aviso: itens por usuário não foram instalados com elevação: {delegation.Error}");
                }

                // Item por usuário nunca herda o token elevado do processo pai; segue só o restante.
                entries = entries.Where(e => !IsUserScopedOnlineEntry(e)).ToList();
            }
        }

        var policy = await LoadBundleImportPolicyAsync(ct);
        foreach (var entry in entries)
        {
            var name = entry.Name ?? entry.PackageId;
            if (alreadyDone.Contains(ItemKey(entry.ProviderId, entry.PackageId)))
            {
                record(entry.ProviderId, entry.PackageId, name, AppCollectionItemStatus.Skipped, "já processado anteriormente.", ExitCodes.Success);
                continue;
            }

            if (providerReady.TryGetValue(entry.ProviderId, out var ready) && !ready.IsSuccess)
            {
                record(entry.ProviderId, entry.PackageId, name, AppCollectionItemStatus.Failed,
                    ready.Message ?? $"gerenciador '{entry.ProviderId}' indisponível.", ExitCodes.From(ready));
                continue;
            }

            if (installedByProvider.TryGetValue(entry.ProviderId, out var installed) && installed.Contains(entry.PackageId))
            {
                record(entry.ProviderId, entry.PackageId, name, AppCollectionItemStatus.Skipped, "já instalado.", ExitCodes.Success);
                continue;
            }

            Working(name, key: ItemKey(entry.ProviderId, entry.PackageId));
            using var progress = context.ProgressFor(cli, name);
            var request = BundleInstallOptionsMapper.ToInstallRequest(entry, policy, out var findings);
            var securityWarning = BundleImportFilter.FormatRemovedWarning(findings);
            if (securityWarning is not null)
                context.Stderr.WriteLine($"aviso: {entry.ProviderId}/{entry.PackageId}: {securityWarning}.");

            var shown = Tap(progress);
            var result = await WithRetriesAsync(() => services.Packages.InstallAsync(request, shown, ct), ct);
            var message = CombineMessages(result.Message ?? (result.IsSuccess || result.Status == OperationStatus.NeedsReboot ? null : "falha ao instalar."), securityWarning);
            if (result.IsSuccess || result.Status == OperationStatus.NeedsReboot)
                record(entry.ProviderId, entry.PackageId, name, AppCollectionItemStatus.Installed, message, ExitCodes.From(result));
            else
                record(entry.ProviderId, entry.PackageId, name, AppCollectionItemStatus.Failed, message ?? "falha ao instalar.", ExitCodes.From(result));
        }
    }

    /// <summary>
    /// Um item por usuário roda sem elevação e não consegue instalar o que exige da máquina (ex.: o Visual C++):
    /// essas dependências são instaladas antes, aqui no processo elevado. A falha só avisa: o item relata a causa.
    /// </summary>
    private async Task InstallDependenciesAsync(
        IReadOnlyList<BundleEntry> userEntries,
        Dictionary<string, HashSet<string>> installedByProvider,
        CliArguments cli,
        CancellationToken ct)
    {
        var pending = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in userEntries.Where(e => string.Equals(e.ProviderId, ProviderIds.WinGet, StringComparison.OrdinalIgnoreCase)))
        {
            OperationResult<PackageDetails>? details = null;
            var queried = await WithRetriesAsync(async () => details = await services.Packages.GetDetailsAsync(
                new PackageIdentity(entry.ProviderId, entry.PackageId, entry.Source), ct), ct);
            if (!queried.IsSuccess || details?.Value is null)
            {
                context.Stderr.WriteLine($"aviso: dependências de {entry.PackageId} não consultadas: {queried.Message}");
                continue;
            }

            // O winget pode anexar a versão mínima ao id: "Id [>= 1.0]".
            foreach (var dependency in details.Value.Dependencies)
                pending.Add(dependency.Split(' ', 2)[0]);
        }

        if (installedByProvider.TryGetValue(ProviderIds.WinGet, out var installed))
            pending.ExceptWith(installed);

        foreach (var id in pending)
        {
            Working(id);
            using var progress = context.ProgressFor(cli, id);
            var result = await WithRetriesAsync(() => services.Packages.InstallAsync(
                new InstallRequest(new PackageIdentity(ProviderIds.WinGet, id), Silent: true), progress, ct), ct);
            if (!result.IsSuccess && result.Status != OperationStatus.NeedsReboot)
                context.Stderr.WriteLine($"aviso: dependência {id} não instalada: {result.Message}");
        }
    }

    private bool IsElevated() => services.IsPrivilegedProcess?.Invoke() ?? System.Environment.IsPrivilegedProcess;

    private async Task<BundleImportPolicy> LoadBundleImportPolicyAsync(CancellationToken ct)
    {
        if (services.Settings is not { } settings)
            return BundleImportPolicy.Default;

        var loaded = await settings.LoadAsync(ct);
        return BundleImportPolicy.FromSettings(loaded.Value?.InstallOptions);
    }

    private static string? CombineMessages(string? primary, string? warning) =>
        (string.IsNullOrWhiteSpace(primary), string.IsNullOrWhiteSpace(warning)) switch
        {
            (true, true) => null,
            (false, true) => primary,
            (true, false) => warning,
            (false, false) => $"{primary} ({warning})",
        };

    private async Task ApplyOfflineAsync(
        string folder,
        string zipPath,
        bool allowUnsigned,
        bool relaunched,
        HashSet<string> alreadyDone,
        Action<string, string, string, string, string?, int> record,
        CliArguments cli,
        CancellationToken ct)
    {
        var resolved = services.Registry.Resolve(ProviderIds.InstallerPackages);
        if (resolved.Value is not IPackageFileInstaller installer)
        {
            record(ProviderIds.InstallerPackages, Path.GetFileName(zipPath), Path.GetFileName(zipPath),
                AppCollectionItemStatus.Failed, resolved.Message ?? "Installer packages indisponível.", ExitCodes.Failure);
            return;
        }

        // Conferir um ZIP grande demora, e os itens dele ainda não entram na contagem.
        if (_setup)
            Working("Conferindo pacote offline", key: CollectionProgressChannel.OfflineCheckKey);

        var opened = await context.RunActivityAsync(cli, "Conferindo pacote offline",
            () => OfflinePackageReader.OpenAsync(zipPath, ct));
        if (opened.Value is null)
        {
            record(ProviderIds.InstallerPackages, Path.GetFileName(zipPath), Path.GetFileName(zipPath),
                AppCollectionItemStatus.Failed, opened.Message ?? "pacote offline inválido.", ExitCodes.From(opened));
            return;
        }

        using var package = opened.Value;
        var planned = await context.RunActivityAsync(cli, "Planejando instalação offline",
            () => OfflinePackageInstallation.PlanAsync(package, installer.InspectFileAsync, ct));
        if (planned.Value is not { } steps)
        {
            record(ProviderIds.InstallerPackages, Path.GetFileName(zipPath), Path.GetFileName(zipPath),
                AppCollectionItemStatus.Failed, planned.Message ?? "falha ao planejar pacote offline.", ExitCodes.From(planned));
            return;
        }

        // Os itens do ZIP só são conhecidos aqui: a tela os acrescenta ao total.
        if (_setup)
        {
            _window?.Publish(new CollectionProgressMessage(CollectionProgressChannel.Plan, Items:
                [.. steps.Select(s => Planned(ProviderIds.InstallerPackages, s.File.Id, s.File.Name))]));
        }

        // Regra de elevação preservada de FirstLogonTask: itens por usuário não herdam privilégio de administrador.
        if (relaunched)
        {
            steps = OfflinePackageInstallation.ForPhase(steps, firstLogon: true);
        }
        else if (IsElevated())
        {
            var userSteps = OfflinePackageInstallation.ForPhase(steps, firstLogon: true);
            if (userSteps.Count > 0)
            {
                var expected = userSteps.Select(s => (ProviderIds.InstallerPackages, s.File.Id, s.File.Name)).ToList();
                ShowDelegation(expected);
                var delegation = await RunUserItemsWithoutElevationAsync(folder, allowUnsigned, expected, ct: ct);
                // A janela fica com o nome de cada item; o resultado abaixo só traz o id.
                ShowChildItems(expected, delegation.Items);
                foreach (var childItem in delegation.Items)
                {
                    var childCode = childItem.Status == AppCollectionItemStatus.Failed ? ExitCodes.Failure : ExitCodes.Success;
                    record(childItem.Provider, childItem.Id, childItem.Id, childItem.Status, childItem.Message, childCode);
                }
                if (delegation.Error is not null)
                    context.Stderr.WriteLine($"aviso: itens por usuário não foram instalados com elevação: {delegation.Error}");

                // Item por usuário nunca herda o token elevado do processo pai; segue só o que é de máquina.
                steps = OfflinePackageInstallation.ForPhase(steps, firstLogon: false);
            }
        }

        foreach (var step in steps)
        {
            var id = step.File.Id;
            var name = step.File.Name;
            if (step.File.Installed || alreadyDone.Contains(ItemKey(ProviderIds.InstallerPackages, id)))
            {
                record(ProviderIds.InstallerPackages, id, name, AppCollectionItemStatus.Skipped, "já instalado.", ExitCodes.Success);
                continue;
            }

            Working(name, key: ItemKey(ProviderIds.InstallerPackages, id));
            var result = await WithRetriesAsync(() => services.Packages.InstallFileAsync(
                new PackageIdentity(ProviderIds.InstallerPackages, id, "offline"),
                step.Path,
                // Instalador sem assinatura (ex.: 7-Zip) vale quando o hash dele veio do manifesto do WinGet.
                allowUnsigned || step.FromWinGet,
                ct), ct);
            if (result.IsSuccess || result.Status == OperationStatus.NeedsReboot)
                record(ProviderIds.InstallerPackages, id, name, AppCollectionItemStatus.Installed, result.Message, ExitCodes.From(result));
            else
                record(ProviderIds.InstallerPackages, id, name, AppCollectionItemStatus.Failed, result.Message ?? "falha ao instalar.", ExitCodes.From(result));
        }
    }

    private async Task ApplyVmToolsAsync(
        HashSet<string> alreadyDone,
        Action<string, string, string, string, string?, int> record,
        CancellationToken ct)
    {
        // Instalar driver exige administrador.
        if (services.GuestTools is not { } tools
            || services.Environment.GetCurrent().Privilege == PrivilegeLevel.StandardUser
            || tools.Find() is not { } installer)
        {
            return;
        }

        var name = installer.Name;
        if (alreadyDone.Contains(ItemKey(VmToolsProvider, name)))
        {
            record(VmToolsProvider, name, name, AppCollectionItemStatus.Skipped, "já processado anteriormente.", ExitCodes.Success);
            return;
        }

        Working(name, AppCollectionGroup.Preparation, ItemKey(VmToolsProvider, name));
        var result = await WithRetriesAsync(() => tools.InstallAsync(installer, ct), ct);
        record(VmToolsProvider, name, name,
            result.IsSuccess ? AppCollectionItemStatus.Installed : AppCollectionItemStatus.Failed,
            result.Message, ExitCodes.From(result));
    }

    private async Task ApplyOfficeAsync(
        string officePath,
        HashSet<string> alreadyDone,
        Action<string, string, string, string, string?, int> record,
        CliArguments cli,
        CancellationToken ct)
    {
        var id = Path.GetFileName(officePath);
        if (alreadyDone.Contains(ItemKey(OfficeProvider, id)))
        {
            record(OfficeProvider, id, "Microsoft Office", AppCollectionItemStatus.Skipped, "já processado anteriormente.", ExitCodes.Success);
            return;
        }

        if (services.Provisioning is not { } provisioning)
        {
            record(OfficeProvider, id, "Microsoft Office", AppCollectionItemStatus.Failed, "motor do Office indisponível.", ExitCodes.Failure);
            return;
        }

        Working("Microsoft Office", key: ItemKey(OfficeProvider, id));
        using var progress = context.ProgressFor(cli, "Microsoft Office");
        var shown = Tap(progress);
        var result = await WithRetriesAsync(() => provisioning.InstallOfficeFromConfigAsync(null, officePath, shown, ct), ct);
        if (result.IsSuccess || result.Status == OperationStatus.NeedsReboot)
            record(OfficeProvider, id, "Microsoft Office", AppCollectionItemStatus.Installed, result.Message, ExitCodes.From(result));
        else
            record(OfficeProvider, id, "Microsoft Office", AppCollectionItemStatus.Failed, result.Message ?? "falha ao instalar o Office.", ExitCodes.From(result));
    }

    /// <returns>O que ficou esperando rede, para tentar de novo depois dos programas; nulo se não sobrou nada.</returns>
    private async Task<Func<Task>?> ApplySettingsAsync(
        string profilePath,
        bool newUsers,
        HashSet<string> alreadyDone,
        Dictionary<string, string?> previousWarnings,
        Action<string, string, string, string, string?, int> record,
        CancellationToken ct)
    {
        const string file = ProvisioningMediaLayout.ProfileFileName;
        if (services.Profiles is not { } profiles)
        {
            record(SettingsProvider, file, file, AppCollectionItemStatus.Failed, "motor de provisionamento indisponível.", ExitCodes.Failure);
            return null;
        }

        var loaded = await new LocalProfileSource(profilePath).LoadAsync(ct);
        if (!loaded.IsSuccess || loaded.Value is null)
        {
            record(SettingsProvider, file, file, AppCollectionItemStatus.Failed, loaded.Message ?? "perfil inválido.", ExitCodes.From(loaded));
            return null;
        }

        void Report(ProvisioningStep step, string description)
        {
            var key = ItemKey(SettingsProvider, step.Name);
            // O aviso de uma execução anterior continua valendo quando a etapa não é refeita.
            var carried = step is { Status: ProvisioningStepStatus.Skipped, Warning: false } && previousWarnings.ContainsKey(key);
            record(SettingsProvider, step.Name, description,
                step.Status switch
                {
                    ProvisioningStepStatus.Applied => AppCollectionItemStatus.Installed,
                    ProvisioningStepStatus.Skipped => AppCollectionItemStatus.Skipped,
                    _ => AppCollectionItemStatus.Failed,
                },
                carried ? previousWarnings[key] : step.Message,
                step.Status == ProvisioningStepStatus.Failed ? ExitCodes.Failure
                    : step.NeedsReboot ? ExitCodes.RebootRequired
                    : step.Warning || carried ? ExitCodes.Partial : ExitCodes.Success);
        }

        var waiting = new Dictionary<string, (ProvisioningStep Step, string Description)>(StringComparer.OrdinalIgnoreCase);
        var hooks = new ProvisioningRunHooks
        {
            IsDone = name => alreadyDone.Contains(ItemKey(SettingsProvider, name)),
            Retries = Retries,
            Delay = token =>
            {
                Retrying();
                return PauseAsync(token);
            },
            Starting = (name, description) => Working(description, AppCollectionGroup.Settings, ItemKey(SettingsProvider, name)),
            Finished = (step, description) =>
            {
                if (step.NeedsNetwork)
                    waiting[step.Name] = (step, description);
                else
                    Report(step, description);
            },
        };
        await profiles.Runner.RunAsync(loaded.Value, hooks, dryRun: false, newUsers, ct);
        if (waiting.Count == 0)
            return null;

        // As etapas que dependem de rede esperam a internet e são refeitas sozinhas.
        async Task RetryAsync()
        {
            var pending = waiting.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
            waiting.Clear();
            await profiles.Runner.RunAsync(loaded.Value, hooks with
            {
                IsDone = name => !pending.Contains(name),
                Finished = (step, description) =>
                {
                    if (!pending.Contains(step.Name))
                        return;
                    // Com a internet confirmada, o que só avisa (DNS sem adaptador físico) não fica pendente para sempre.
                    if (step is { NeedsNetwork: true, Status: ProvisioningStepStatus.Failed })
                        waiting[step.Name] = (step, description);
                    else
                        Report(step, description);
                },
            }, dryRun: false, newUsers, ct);
        }

        void LeaveForResume()
        {
            foreach (var (step, description) in waiting.Values)
            {
                record(SettingsProvider, step.Name, description, AppCollectionItemStatus.Failed,
                    $"{step.Message} Fica para a retomada.", ExitCodes.Failure);
            }
        }

        if (await WaitForInternetAsync(AppCollectionGroup.Settings, ct))
        {
            await RetryAsync();
            LeaveForResume();
            return null;
        }

        return async () =>
        {
            if (await WaitForInternetAsync(AppCollectionGroup.Settings, ct))
                await RetryAsync();
            LeaveForResume();
        };
    }

    /// <summary>Os itens da coleção online, se algum ainda precisa de rede.</summary>
    private static async Task<IReadOnlyList<BundleEntry>?> PendingOnlineEntriesAsync(
        string bundlePath, HashSet<string> alreadyDone, CancellationToken ct)
    {
        var parsed = PackageBundleCodec.Parse(await File.ReadAllBytesAsync(bundlePath, ct));
        return parsed.Value?.Entries is { } entries && entries.Any(e => !alreadyDone.Contains(ItemKey(e.ProviderId, e.PackageId)))
            ? entries
            : null;
    }

    /// <summary>Espera uma vez por execução, sem gastar tentativas dos itens. Falso: sem internet agora.</summary>
    private async Task<bool> WaitForInternetAsync(string group, CancellationToken ct)
    {
        if (_online == true)
            return true;
        // Já esperou: a rede pode ter voltado (a retomada sai porque esta execução segue), então pergunta uma vez.
        if (_online == false)
        {
            if ((_online = await IsOnlineAsync(ct)) == true)
                _window?.Publish(new CollectionProgressMessage(CollectionProgressChannel.Online));
            return _online.Value;
        }

        for (var poll = 0; ; poll++)
        {
            if (await IsOnlineAsync(ct))
            {
                if (poll > 0)
                    _window?.Publish(new CollectionProgressMessage(CollectionProgressChannel.Online));
                return (_online = true).Value;
            }
            if (poll >= NetworkPolls)
                return (_online = false).Value;
            if (poll == 0)
            {
                context.Stderr.WriteLine("aviso: sem internet; aguardando a conexão antes de continuar.");
                _window?.Publish(new CollectionProgressMessage(
                    CollectionProgressChannel.Working, Group: group, WaitingForNetwork: true));
            }

            await PauseAsync(ct);
        }
    }

    /// <summary>A mesma pergunta que a tarefa de retomada faz. Se não der para perguntar, segue como se houvesse internet.</summary>
    private async Task<bool> IsOnlineAsync(CancellationToken ct)
    {
        if (services.Processes is not { } processes)
            return true;

        var powershell = Path.Combine(System.Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        var command = $"{CollectionResumePlanner.TestOnlineFunction}; if (-not (Test-WinProvisionOnline)) {{ exit {OfflineExitCode} }}";
        var run = await processes.RunAsync(
            new ProcessRunOptions(powershell, ["-NoProfile", "-NonInteractive", "-Command", command], Timeout: TimeSpan.FromSeconds(30)),
            ct);
        return run.ExitCode != OfflineExitCode;
    }

    private Task PauseAsync(CancellationToken ct) => services.RetryDelay?.Invoke(ct) ?? Task.Delay(RetryPause, ct);

    /// <summary>Até duas novas tentativas. Um provedor que lança vira falha do item e não para os demais.</summary>
    private async Task<OperationResult> WithRetriesAsync(Func<Task<OperationResult>> action, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            OperationResult result;
            try
            {
                result = await action();
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                result = OperationResult.Fail(OperationErrorCode.Unknown, ex.Message);
            }

            // O hash divergente do WinGet é do manifesto: repetir baixaria o mesmo arquivo.
            if (attempt >= Retries || !ProvisioningRunner.IsWorthRetrying(result) || OperationDiagnostics.IsHashMismatch(result))
                return result;
            Retrying();
            await PauseAsync(ct);
        }
    }

    private static string GroupOf(string provider) => provider switch
    {
        SettingsProvider => AppCollectionGroup.Settings,
        VmToolsProvider => AppCollectionGroup.Preparation,
        _ => AppCollectionGroup.Programs,
    };

    private async Task<OperationResult> EnsureProviderReadyAsync(string providerId, CliArguments cli, CancellationToken ct)
    {
        var health = await services.Engines.CheckHealthAsync(providerId, ct);
        if (health.IsSuccess && health.Value)
            return OperationResult.Ok();

        // A preparação da Microsoft Store pode levar minutos: a janela diz o que está esperando.
        Working(providerId == ProviderIds.MicrosoftStore ? "Microsoft Store" : providerId, AppCollectionGroup.Preparation);
        using var progress = context.ProgressFor(cli, $"Preparando {providerId}");
        var provisioned = await WithRetriesAsync(() => services.Engines.ProvisionAsync(providerId, progress, ct), ct);
        return provisioned.IsSuccess ? OperationResult.Ok() : provisioned;
    }

    private async Task<HashSet<string>> LoadInstalledIdsAsync(string providerId, CancellationToken ct)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var resolved = services.Registry.Resolve(providerId);
        if (!resolved.IsSuccess || resolved.Value is not { } provider)
            return set;

        var listed = await provider.GetInstalledAsync(ct);
        if (listed.IsSuccess && listed.Value is not null)
        {
            foreach (var pkg in listed.Value)
                set.Add(pkg.Identity.PackageId);
        }

        return set;
    }

    internal static async Task<(bool TimedOut, IReadOnlyList<AppCollectionResultItem> Items)> WaitForChildResultAsync(
        string childResultPath,
        IReadOnlyList<(string Provider, string Id, string Name)> expectedItems,
        Func<CancellationToken, Task<bool>> isTaskAlive,
        TimeSpan timeout,
        TimeSpan pollInterval,
        CancellationToken ct,
        Action<IReadOnlyList<AppCollectionResultItem>>? onProgress = null)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        var timedOut = false;
        var stopped = 0;
        AppCollectionResult? childResult = null;

        // O filho grava o arquivo uma única vez, ao terminar: o arquivo existir é o resultado completo.
        // A tarefa só serve para perceber um filho que morreu sem gravar, e logo após o /Run ela pode ainda não ter saído.
        while (!ct.IsCancellationRequested && (childResult = LoadPreviousResult(childResultPath)) is null)
        {
            if (DateTimeOffset.UtcNow >= deadline)
            {
                timedOut = true;
                break;
            }

            if (onProgress is not null && LoadPreviousResult(ChildProgressPath(childResultPath)) is { } partial)
                onProgress(partial.Items);

            stopped = await isTaskAlive(ct) ? 0 : stopped + 1;
            if (stopped >= StoppedChecksBeforeGivingUp)
                break;

            await Task.Delay(pollInterval, ct);
        }

        // Releitura: o filho pode ter gravado entre a última leitura e o fim da tarefa.
        childResult ??= LoadPreviousResult(childResultPath);
        return (timedOut, ReconcileChildItems(expectedItems, childResult?.Items ?? [], timedOut));
    }

    private const int StoppedChecksBeforeGivingUp = 5;

    internal static IReadOnlyList<AppCollectionResultItem> ReconcileChildItems(
        IReadOnlyList<(string Provider, string Id, string Name)> expectedItems,
        IReadOnlyList<AppCollectionResultItem> reportedItems,
        bool timedOut)
    {
        var byKey = new Dictionary<string, AppCollectionResultItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in reportedItems)
            byKey[ItemKey(item.Provider, item.Id)] = item;

        var merged = new List<AppCollectionResultItem>(expectedItems.Count);
        foreach (var (provider, id, _) in expectedItems)
        {
            // Só o que foi delegado entra: o resto o pai já registrou.
            if (byKey.TryGetValue(ItemKey(provider, id), out var found))
            {
                merged.Add(found);
            }
            else
            {
                var reason = timedOut
                    ? "tempo esgotado aguardando item por usuário sem elevação."
                    : "item por usuário não foi reportado pelo processo sem elevação.";
                merged.Add(new AppCollectionResultItem
                {
                    Provider = provider,
                    Id = id,
                    Status = AppCollectionItemStatus.Failed,
                    Message = reason,
                });
            }
        }

        return merged;
    }

    internal async Task<(string? Error, IReadOnlyList<AppCollectionResultItem> Items)> RunUserItemsWithoutElevationAsync(
        string appFolder,
        bool allowUnsigned,
        IReadOnlyList<(string Provider, string Id, string Name)> expectedItems,
        TimeSpan? timeout = null,
        TimeSpan? pollInterval = null,
        CancellationToken ct = default)
    {
        if (services.Processes is not { } processes)
        {
            const string reason = "executor de processos indisponível.";
            return (reason, MarkAllFailed(expectedItems, reason));
        }

        const string name = @"\WinProvision\CollectionFirstLogon";
        var id = Guid.NewGuid().ToString("N");
        var xml = Path.Combine(Path.GetTempPath(), $"winprovision-collection-task-{id}.xml");
        var childResultPath = Path.Combine(Path.GetTempPath(), $"winprovision-collection-child-{id}.json");
        var schtasks = Path.Combine(System.Environment.SystemDirectory, "schtasks.exe");
        var taskCreated = false;
        var taskStarted = false;
        try
        {
            var definition = FirstLogonTask.Definition(
                services.ExecutablePath,
                CollectionResumePlanner.ArgumentsForLeastPrivilege(appFolder, allowUnsigned, childResultPath),
                DateTime.Now);
            // O filho processa só o delegado: o que o pai já registrou (inclusive falha) não se repete.
            await File.WriteAllLinesAsync(DelegatedItemsPath(childResultPath), expectedItems.Select(e => ItemKey(e.Provider, e.Id)), ct);
            using (var writer = XmlWriter.Create(xml, new XmlWriterSettings { Encoding = Encoding.Unicode }))
                definition.Save(writer);

            var create = await processes.RunAsync(
                new ProcessRunOptions(schtasks, ["/Create", "/TN", name, "/XML", xml, "/F"], Timeout: TimeSpan.FromSeconds(60)),
                ct);
            if (create.ExitCode != 0)
            {
                var reason = $"schtasks /Create falhou ({create.ExitCode}): {create.StandardError.Trim()}";
                return (reason, MarkAllFailed(expectedItems, reason));
            }

            taskCreated = true;
            var run = await processes.RunAsync(
                new ProcessRunOptions(schtasks, ["/Run", "/TN", name], Timeout: TimeSpan.FromSeconds(60)),
                ct);
            if (run.ExitCode != 0)
            {
                var reason = $"schtasks /Run falhou ({run.ExitCode}): {run.StandardError.Trim()}";
                return (reason, MarkAllFailed(expectedItems, reason));
            }

            taskStarted = true;
            var (timedOut, items) = await WaitForChildResultAsync(
                childResultPath,
                expectedItems,
                token => IsScheduledTaskAliveAsync(processes, token),
                timeout ?? TimeSpan.FromMinutes(30),
                pollInterval ?? TimeSpan.FromSeconds(2),
                ct,
                _window is null ? null : items => ShowChildItems(expectedItems, items));

            return (timedOut ? "tempo esgotado aguardando itens por usuário." : null, items);
        }
        catch (OperationCanceledException) when (taskStarted)
        {
            return ("espera pelos itens por usuário cancelada.", MarkAllFailed(expectedItems, "espera pelos itens por usuário cancelada."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            return (ex.Message, MarkAllFailed(expectedItems, ex.Message));
        }
        finally
        {
            if (taskCreated)
            {
                // /Delete não para o processo: encerra antes, para nada continuar rodando quando o pai desiste.
                await EndScheduledTaskAsync(processes, schtasks, name);
                await DeleteScheduledTaskAsync(processes, schtasks, name);
            }
            if (File.Exists(xml))
                File.Delete(xml);
            if (File.Exists(childResultPath))
                File.Delete(childResultPath);
            if (File.Exists(DelegatedItemsPath(childResultPath)))
                File.Delete(DelegatedItemsPath(childResultPath));
            if (File.Exists(ChildProgressPath(childResultPath)))
                File.Delete(ChildProgressPath(childResultPath));
        }
    }

    private static IReadOnlyList<AppCollectionResultItem> MarkAllFailed(
        IReadOnlyList<(string Provider, string Id, string Name)> expectedItems,
        string reason) =>
        expectedItems.Select(item => new AppCollectionResultItem
        {
            Provider = item.Provider,
            Id = item.Id,
            Status = AppCollectionItemStatus.Failed,
            Message = reason,
        }).ToList();

    private static async Task EndScheduledTaskAsync(IProcessRunner processes, string schtasks, string name)
    {
        try
        {
            await processes.RunAsync(
                new ProcessRunOptions(schtasks, ["/End", "/TN", name], Timeout: TimeSpan.FromSeconds(15)),
                CancellationToken.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or OperationCanceledException)
        {
            // Melhor esforço ao abortar.
        }
    }

    private static async Task DeleteScheduledTaskAsync(IProcessRunner processes, string schtasks, string name)
    {
        try
        {
            await processes.RunAsync(
                new ProcessRunOptions(schtasks, ["/Delete", "/TN", name, "/F"], Timeout: TimeSpan.FromSeconds(15)),
                CancellationToken.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or OperationCanceledException)
        {
            // Melhor esforço ao limpar a tarefa temporária.
        }
    }

    /// <summary>
    /// Estado numérico da tarefa (2 = na fila, 4 = em execução). O texto do <c>schtasks /Query</c> é traduzido e sai na
    /// página OEM, por isso não serve. Sem resposta, considera viva: quem limita a espera é o tempo máximo.
    /// </summary>
    private static async Task<bool> IsScheduledTaskAliveAsync(IProcessRunner processes, CancellationToken ct)
    {
        var powershell = Path.Combine(System.Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        const string command = @"[int](Get-ScheduledTask -TaskPath '\WinProvision\' -TaskName 'CollectionFirstLogon' -ErrorAction Stop).State";
        var run = await processes.RunAsync(
            new ProcessRunOptions(powershell, ["-NoProfile", "-NonInteractive", "-Command", command], Timeout: TimeSpan.FromSeconds(30)),
            ct);
        return run.TimedOut || run.ExitCode != 0 || run.StandardOutput.Trim() is "2" or "4";
    }

    private void Forget(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            context.Stderr.WriteLine($"aviso: não foi possível apagar '{path}': {ex.Message}");
        }
    }

    /// <summary>Quem pediu a elevação confere este arquivo: o código de saída é o mesmo com ou sem retomada.</summary>
    private void MarkArmed(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            context.Stderr.WriteLine($"aviso: não foi possível gravar '{path}': {ex.Message}");
        }
    }

    /// <summary>Só a mídia WinPE grava o script; sem ele não há cópias do arquivo de resposta a cuidar.</summary>
    private async Task TryScheduleAnswerCleanupAsync(CancellationToken ct)
    {
        var script = System.Environment.ExpandEnvironmentVariables(services.FirstRunScriptPath ?? CollectionResumePlanner.DefaultFirstRunScript);
        if (services.Processes is not { } processes || !File.Exists(script))
            return;

        try
        {
            var powershell = Path.Combine(System.Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            var run = await processes.RunAsync(new ProcessRunOptions(powershell,
                ["-NoProfile", "-NonInteractive", "-Command", CollectionResumePlanner.BuildCleanupRegisterCommand(script)],
                Timeout: TimeSpan.FromSeconds(30)), ct);
            if (run.TimedOut || run.ExitCode != 0)
                AppendLog($"a limpeza do arquivo de resposta não foi registrada (exit {run.ExitCode}): {run.StandardError.Trim()}");
        }
        catch (Exception ex) when (ex is IOException or Win32Exception)
        {
            AppendLog($"a limpeza do arquivo de resposta não foi registrada: {ex.Message}");
        }
    }

    private async Task<int> RefuseStandardAccountAsync(CliArguments cli, string folder, string resumeFolder, bool armed)
    {
        var message = "esta conta não é administradora; nada foi instalado. " + (armed
            ? "A instalação continua sozinha no próximo logon de um administrador."
            : "Entre com uma conta de administrador e rode o collection apply de novo.");
        context.Stderr.WriteLine($"aviso: {message}");
        AppendLog($"{message} Pasta: {folder}");
        // O processo elevado que só registra a retomada (--wait-for-admin) não abre uma segunda tela.
        if (cli.Has("setup-screen") && !cli.Has("wait-for-admin"))
        {
            // Num computador lento a tela demora a abrir: aqui só há esta mensagem, então vale esperar mais.
            var screen = OpenProgressWindow(cli, TimeSpan.FromMinutes(2));
            if (screen is not null)
            {
                screen.Publish(new CollectionProgressMessage(CollectionProgressChannel.Administrator, Name: folder, Resume: armed,
                    LogPath: ApplyLogPath()));
                await screen.DisposeAsync();
                if (screen.Delivered)
                    context.Stderr.WriteLine(ProvisioningMediaLayout.SetupScreenShownMarker);
            }
        }

        return Refuse(ApplyCommand, cli, ExitCodes.AccessDenied, folder, OperationErrorCode.ElevationRequired, message);
    }

    /// <summary>
    /// Sem administrador não dá para registrar a retomada: pede a elevação uma vez, só para isso. O processo elevado
    /// não instala nada.
    /// </summary>
    private async Task<bool> ArmThroughElevationAsync(CliArguments cli, string folder, string resumeFolder, CancellationToken ct)
    {
        if (cli.Has("wait-for-admin") || services.Elevation is not { } elevation || services.Processes is not { } processes)
            return false;

        List<string> arguments = ["collection", "apply", folder, "--yes", "--wait-for-admin"];
        foreach (var flag in new[] { "allow-unsigned", "new-users", "setup-screen" })
        {
            if (cli.Has(flag))
                arguments.Add($"--{flag}");
        }

        // Com --json a retomada também não pode abrir janela.
        if (IsSilent(cli))
            arguments.Add("--silent");

        var prepared = await elevation.PrepareAsync(services.ExecutablePath, arguments, ct);
        if (prepared.Value is not { } command)
            return false;

        var armedPath = Path.Combine(resumeFolder, ProvisioningMediaLayout.ResumeArmedFileName);
        var since = DateTime.UtcNow.AddSeconds(-5);
        try
        {
            // Sem tempo máximo: copiar um collection.zip grande demora, e o UAC expira sozinho.
            var run = await processes.RunAsync(new ProcessRunOptions(command.FileName, command.Arguments), ct);
            // Só conta o que o processo elevado confirmou agora, não o que sobrou de outra vez.
            return run is { TimedOut: false, ExitCode: ExitCodes.AccessDenied }
                && File.Exists(armedPath) && File.GetLastWriteTimeUtc(armedPath) >= since;
        }
        catch (Exception ex) when (ex is IOException or Win32Exception)
        {
            return false;
        }
    }

    private string ApplyLogPath() => Path.Combine(
        services.LogDirectory ?? Path.GetDirectoryName(services.AppResultPath ?? ProvisioningMediaLayout.InstalledAppResultPath)!,
        "collection-apply.log");

    private void AppendLog(string line)
    {
        try
        {
            var path = ApplyLogPath();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path, $"{DateTime.Now:s} {line}{System.Environment.NewLine}", new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Sem administrador o log da máquina pode ser só de leitura: a mensagem já saiu no console.
        }
    }

    private async Task<bool> TryScheduleResumeAsync(
        string appFolder, PortableProfile? profile, bool allowUnsigned, bool requiresInternet, bool silent, bool newUsers,
        bool anyAdministrator, bool setupScreen, CancellationToken ct)
    {
        if (services.Processes is not { } processes)
            return false;

        var folder = System.Environment.ExpandEnvironmentVariables(services.CollectionResumeDirectory ?? CollectionResumePlanner.DefaultFolder);
        var scriptPath = Path.Combine(folder, "resume.ps1");
        var logPath = ApplyLogPath();
        try
        {
            Directory.CreateDirectory(folder);
            var localFolder = CopyCollection(appFolder, Path.Combine(folder, "App"), profile);
            var script = CollectionResumePlanner.BuildResumeScript(
                services.ExecutablePath, localFolder, allowUnsigned, logPath, requiresInternet, silent, newUsers,
                CollectionResumePlanner.LockPath(folder), setupScreen);
            // Com BOM: sem ele o PowerShell 5.1 lê o arquivo na página ANSI e corrompe os caminhos com acento.
            await File.WriteAllTextAsync(scriptPath, script, new UTF8Encoding(true), ct);

            var powershell = Path.Combine(System.Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            var register = CollectionResumePlanner.BuildRegisterCommand(scriptPath, anyAdministrator);
            var run = await processes.RunAsync(new ProcessRunOptions(powershell, ["-NoProfile", "-NonInteractive", "-Command", register], Timeout: TimeSpan.FromSeconds(30)), ct);
            if (run.TimedOut || run.ExitCode != 0)
            {
                context.Stderr.WriteLine($"aviso: falha ao registrar tarefa de retomada (exit {run.ExitCode}): {run.StandardError.Trim()}");
                return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            context.Stderr.WriteLine($"aviso: retomada automática indisponível: {ex.Message}");
            return false;
        }
    }

    private async Task TryClearResumeAsync(CancellationToken ct)
    {
        var folder = System.Environment.ExpandEnvironmentVariables(services.CollectionResumeDirectory ?? CollectionResumePlanner.DefaultFolder);
        try
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);

            if (services.Processes is { } processes)
            {
                var powershell = Path.Combine(System.Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
                await processes.RunAsync(
                    new ProcessRunOptions(powershell, ["-NoProfile", "-NonInteractive", "-Command", CollectionResumePlanner.BuildUnregisterCommand()], Timeout: TimeSpan.FromSeconds(15)),
                    ct);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            // Melhor esforço: não transforma instalação concluída em falha.
        }
    }

    private static CollectionResumeState? LoadResumeState(string path, string expectedHash)
    {
        if (!File.Exists(path))
            return null;

        try
        {
            var state = JsonSerializer.Deserialize(File.ReadAllText(path), CollectionJsonContext.Default.CollectionResumeState);
            return state is not null && string.Equals(state.CollectionHash, expectedHash, StringComparison.OrdinalIgnoreCase)
                ? state
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private void SaveResumeState(string path, string collectionHash, DateTimeOffset startedAt, IReadOnlyList<AppCollectionResultItem> items)
    {
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            var state = new CollectionResumeState
            {
                CollectionHash = collectionHash,
                StartedAt = startedAt,
                Items = items,
            };
            var json = JsonSerializer.Serialize(state, CollectionJsonContext.Default.CollectionResumeState);
            var temp = $"{path}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(temp, json, new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            context.Stderr.WriteLine($"aviso: não foi possível gravar '{path}': {ex.Message}");
        }
    }

    /// <summary>
    /// Trava por arquivo aberto sem compartilhamento, apagado ao fechar. Com administrador, só administradores e o sistema
    /// têm acesso: um usuário comum não consegue ocupá-la. Nulo sem <paramref name="error"/>: sem permissão para criar a
    /// trava (sem administrador também não há retomada a disputar).
    /// </summary>
    internal static FileStream? TryHoldApplyLock(string path, bool privileged, out string? error)
    {
        const string busy = "outro collection apply já está em andamento.";
        error = null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (!privileged)
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);

            var security = new FileSecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            foreach (var sid in new[] { WellKnownSidType.BuiltinAdministratorsSid, WellKnownSidType.LocalSystemSid })
                security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null), FileSystemRights.FullControl, AccessControlType.Allow));
            return new FileInfo(path).Create(FileMode.OpenOrCreate, FileSystemRights.FullControl, FileShare.None, 1,
                FileOptions.DeleteOnClose, security);
        }
        catch (IOException ex) when ((ex.HResult & 0xFFFF) is 32 or 33)
        {
            error = busy;
        }
        catch (UnauthorizedAccessException ex)
        {
            // Sem acesso não dá para saber se há alguém usando: a trava de um apply elevado é só de administrador.
            if (File.Exists(path))
                error = "a trava do collection apply é de administrador; execute o comando em um terminal elevado (como administrador).";
            else if (privileged)
                error = $"não foi possível criar a trava da instalação: {ex.Message}";
        }
        catch (IOException ex)
        {
            error = $"não foi possível criar a trava da instalação: {ex.Message}";
        }

        return null;
    }

    internal static string ComputeCollectionHash(
        string? zipPath, string? bundlePath, string? officePath, IReadOnlyList<string> profileFiles)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var path in new[] { zipPath, bundlePath, officePath }.Concat(profileFiles))
        {
            if (path is null || !File.Exists(path))
                continue;

            sha.AppendData(Encoding.UTF8.GetBytes(Path.GetFileName(path)));
            sha.AppendData([0]);
            // Em blocos: um collection.zip passa de 2 GB, o limite de um array.
            using (var stream = File.OpenRead(path))
            {
                var buffer = new byte[1 << 20];
                for (int read; (read = stream.Read(buffer)) > 0;)
                    sha.AppendData(buffer, 0, read);
            }

            sha.AppendData([0]);
        }

        return Convert.ToHexString(sha.GetHashAndReset());
    }

    private static AppCollectionResult? LoadPreviousResult(string path)
    {
        if (!File.Exists(path))
            return null;

        try
        {
            return JsonSerializer.Deserialize(File.ReadAllText(path), CollectionJsonContext.Default.AppCollectionResult);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private void SaveResult(string path, DateTimeOffset startedAt, IReadOnlyList<AppCollectionResultItem> items)
    {
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            var result = new AppCollectionResult
            {
                SchemaVersion = AppCollectionResult.CurrentSchemaVersion,
                StartedAt = startedAt,
                FinishedAt = DateTimeOffset.UtcNow,
                Items = items,
            };
            var json = JsonSerializer.Serialize(result, CollectionJsonContext.Default.AppCollectionResult);
            var temp = $"{path}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(temp, json, new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            context.Stderr.WriteLine($"aviso: não foi possível gravar '{path}': {ex.Message}");
        }
    }

    private static string ItemKey(string provider, string id) => $"{provider}|{id}";

    /// <summary>
    /// A retomada lê uma cópia local: o pendrive ou a mídia de onde a coleção veio pode não estar mais lá depois do reinício.
    /// </summary>
    private static string CopyCollection(string source, string destination, PortableProfile? profile)
    {
        if (string.Equals(Path.TrimEndingDirectorySeparator(source), destination, StringComparison.OrdinalIgnoreCase))
            return destination;

        Directory.CreateDirectory(destination);
        foreach (var name in new[] { ProvisioningMediaLayout.OfflineCollectionFileName, ProvisioningMediaLayout.OnlineCollectionFileName,
                     ProvisioningMediaLayout.OfficeXmlFileName, ProvisioningMediaLayout.SecondOfficeXmlFileName,
                     ProvisioningMediaLayout.ProfileFileName })
        {
            var file = Path.Combine(source, name);
            var copy = Path.Combine(destination, name);
            if (File.Exists(file))
            {
                File.Copy(file, copy, overwrite: true);
                // Vindo de um DVD, o arquivo chega somente leitura e travaria a limpeza da pasta.
                File.SetAttributes(copy, FileAttributes.Normal);
            }
            else
            {
                File.Delete(copy);
            }
        }

        if (profile is not null)
            ProfileFolder.Copy(profile, destination);

        return destination;
    }

    /// <summary>O script de retomada conta a tentativa antes de chamar a CLI; na última, ele remove a tarefa.</summary>
    private static bool IsLastResumeAttempt(string resumeFolder)
    {
        var path = Path.Combine(resumeFolder, CollectionResumePlanner.AttemptsFileName);
        return File.Exists(path) && int.TryParse(File.ReadAllText(path).Trim(), out var count)
            && count >= CollectionResumePlanner.MaxAttempts;
    }

    private static string DelegatedItemsPath(string childResultPath) => childResultPath + ".items";

    private static HashSet<string>? DelegatedKeys(CliArguments cli)
    {
        var path = cli.Value("child-result") is { Length: > 0 } result ? DelegatedItemsPath(Path.GetFullPath(result)) : null;
        return path is not null && File.Exists(path)
            ? new HashSet<string>(File.ReadAllLines(path), StringComparer.OrdinalIgnoreCase)
            : null;
    }

    private static string ChildProgressPath(string childResultPath) => childResultPath + ".progress";

    private static bool IsSilent(CliArguments cli) => cli.Has("silent") || cli.Has("json");

    /// <summary>A janela é só exibição: sem ela (modo silencioso, sessão sem tela ou falha ao abrir) nada muda.</summary>
    private CollectionProgressPublisher? OpenProgressWindow(CliArguments cli, TimeSpan? flushTimeout = null)
    {
        if (IsSilent(cli) || !services.Environment.GetCurrent().IsInteractiveSession)
            return null;

        var setup = cli.Has("setup-screen");
        // "Tentar de novo": a tela já está aberta, esperando neste canal.
        if (setup && cli.Value("progress-pipe") is { Length: > 0 } waiting)
            return new CollectionProgressPublisher(waiting, flushTimeout);

        if ((setup ? services.SetupScreen : services.ProgressWindow) is not { } open)
            return null;

        var pipeName = CollectionProgressChannel.NewPipeName();
        var publisher = new CollectionProgressPublisher(pipeName, flushTimeout);
        if (open(pipeName))
            return publisher;

        // Ninguém vai conectar: encerra sem esperar.
        _ = publisher.DisposeAsync().AsTask();
        return null;
    }

    private void Working(string name, string group = AppCollectionGroup.Programs, string? key = null)
    {
        _currentKey = key;
        _attempt = 0;
        _window?.Publish(new CollectionProgressMessage(CollectionProgressChannel.Working, key, name, Group: group));
    }

    private void Show(string provider, string id, string name, string status, string? message, bool warning = false, bool reboot = false)
    {
        _currentKey = null;
        _reboot |= reboot;
        _window?.Publish(new CollectionProgressMessage(CollectionProgressChannel.Item, ItemKey(provider, id), name, status, message,
            Group: GroupOf(provider), Warning: warning ? true : null, Reboot: reboot ? true : null));
    }

    /// <summary>O processo sem elevação só devolve o que terminou: a janela mostra o primeiro como em andamento.</summary>
    private void ShowDelegation(IReadOnlyList<(string Provider, string Id, string Name)> items)
    {
        if (items is [var (provider, id, name), ..])
            Working(name, key: ItemKey(provider, id));
    }

    private void Retrying()
    {
        if (_currentKey is { } key)
            _window?.Publish(new CollectionProgressMessage(CollectionProgressChannel.Retrying, key, Attempt: ++_attempt + 1));
    }

    private IProgress<OperationProgress>? Tap(IProgress<OperationProgress>? console) =>
        _setup && _window is { } window && _currentKey is { } key ? new ScreenProgress(console, window, key) : console;

    /// <summary>Repassa o andamento ao console e, quando o número inteiro muda, à tela.</summary>
    private sealed class ScreenProgress(IProgress<OperationProgress>? console, CollectionProgressPublisher window, string key)
        : IProgress<OperationProgress>
    {
        private int _last = -1;

        public void Report(OperationProgress value)
        {
            console?.Report(value);
            if (value.Percentage is not { } percentage || (int)percentage == _last)
                return;

            _last = (int)percentage;
            window.Publish(new CollectionProgressMessage(CollectionProgressChannel.Progress, key, Percentage: Math.Clamp(_last, 0, 100)));
        }
    }

    private static CollectionPlanItem Planned(string provider, string id, string name, string? version = null) =>
        new(ItemKey(provider, id), name, GroupOf(provider), provider, id, version);

    /// <summary>O que se sabe antes de começar, para a tela contar "N de M" e mostrar as etapas.</summary>
    private async Task PublishPlanAsync(
        CliArguments cli, string folder, string? bundlePath, IReadOnlyList<string> officeFiles, string? profilePath, bool newUsers, CancellationToken ct)
    {
        var items = new List<CollectionPlanItem>();
        string? profileName = null;
        try
        {
            if (services.GuestTools is { } tools && services.Environment.GetCurrent().Privilege != PrivilegeLevel.StandardUser
                && tools.Find() is { } installer)
            {
                items.Add(Planned(VmToolsProvider, installer.Name, installer.Name));
            }

            if (profilePath is not null && services.Profiles is { } profiles
                && (await new LocalProfileSource(profilePath).LoadAsync(ct)).Value is { } loaded)
            {
                profileName = loaded.Profile.Metadata?.Name;
                await profiles.Runner.RunAsync(loaded, new ProvisioningRunHooks
                {
                    Planned = (name, description) => items.Add(Planned(SettingsProvider, name, description)),
                }, dryRun: true, newUsers, ct);
            }

            if (bundlePath is not null && PackageBundleCodec.Parse(await File.ReadAllBytesAsync(bundlePath, ct)).Value is { } bundle)
                items.AddRange(bundle.Entries.Select(e => Planned(e.ProviderId, e.PackageId, e.Name ?? e.PackageId, e.Version)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A etapa que não puder ser lida aqui falha depois, no lugar dela.
            context.Stderr.WriteLine($"aviso: a lista de itens está incompleta: {ex.Message}");
        }

        foreach (var file in officeFiles)
            items.Add(Planned(OfficeProvider, Path.GetFileName(file), "Microsoft Office"));

        // O que "Tentar de novo" repete; a tela acrescenta o canal dela.
        List<string> retry = ["collection", "apply", folder, "--yes", "--setup-screen"];
        foreach (var flag in new[] { "allow-unsigned", "new-users" })
        {
            if (cli.Has(flag))
                retry.Add($"--{flag}");
        }

        _window?.Publish(new CollectionProgressMessage(CollectionProgressChannel.Plan, Name: profileName, Items: items,
            LogPath: ScreenLogPath(), Retry: retry));
    }

    private string ScreenLogPath() => Path.Combine(Path.GetDirectoryName(ApplyLogPath())!, "collection-setup.log");

    /// <summary>A saída da CLI só sai no fim; este arquivo é o que "Ver log" mostra enquanto a tela está aberta.</summary>
    private void AppendScreenLog(string line)
    {
        if (!_setup)
            return;

        try
        {
            var path = ScreenLogPath();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path, $"{DateTime.Now:s} {LogSanitizer.Sanitize(line)}{System.Environment.NewLine}", new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Só o log da tela; a instalação segue.
        }
    }

    /// <summary>Repassa à janela o que o processo sem elevação já concluiu; a janela atualiza a linha pela chave.</summary>
    private void ShowChildItems(
        IReadOnlyList<(string Provider, string Id, string Name)> expectedItems,
        IReadOnlyList<AppCollectionResultItem> items)
    {
        foreach (var item in items)
        {
            var name = expectedItems.FirstOrDefault(e => ItemKey(e.Provider, e.Id) == ItemKey(item.Provider, item.Id)).Name;
            Show(item.Provider, item.Id, name ?? item.Id, item.Status, item.Message, item.Warning);
        }
    }

    private int Refuse(string command, CliArguments cli, int code, string subject, OperationErrorCode error, string message) =>
        context.Emit(cli, command, code, "failed", null, null, [new CliFailure(subject, error.ToString(), message)]);
}
