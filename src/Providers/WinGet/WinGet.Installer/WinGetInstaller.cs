using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using WinProvision.Core.Storage;
using WinProvision.Core.WindowsApi;
using WinProvision.Providers.WinGet.Interop;

namespace WinProvision.Providers.WinGet.Installer;

/// <summary>Mutating WinGet action executed by <see cref="WinGetInstaller"/>.</summary>
public enum WinGetInstallAction
{
    Install = 0,
    Upgrade = 1,
    Uninstall = 2,
    Repair = 3
}

/// <summary>
/// WinGet installer specialist: runs install, upgrade, uninstall and repair through the shared Interop transport.
/// It receives the executable to use (winget.exe or pinget.exe) from its orchestrator and knows nothing about
/// routing, bootstrap or other specialists. Serialises MSI access through <see cref="WindowsInstallerLock"/> when
/// Windows Installer reports that it is busy.
/// </summary>
public sealed class WinGetInstaller
{
    /// <summary>Win32 <c>ERROR_INSTALL_ALREADY_RUNNING</c>: another MSI transaction holds <c>Global\_MSIExecute</c>.</summary>
    public const int InstallerBusyWin32 = 1618;

    /// <summary>Win32 <c>ERROR_SUCCESS_REBOOT_REQUIRED</c>.</summary>
    public const int RebootRequiredWin32 = 3010;

    /// <summary>Win32 <c>ERROR_SUCCESS_REBOOT_INITIATED</c>.</summary>
    public const int RebootInitiatedWin32 = 1641;

    public const int DefaultLockRetries = 1;

    public const string IgnoreHashArgument = "--ignore-security-hash";

    private const string Stage = "winget.installer";

    private readonly WinGetClient _client;
    private readonly Func<CancellationToken, Task> _waitForInstaller;
    private readonly int _lockRetries;
    private readonly IElevationService? _elevation;
    private readonly Func<TimeSpan, CancellationToken, Task> _waitForDownloadRetry;
    private readonly int _downloadRetries;
    private readonly Func<string, ArpUninstallInfo?> _readArpUninstall;
    private readonly LocalUninstaller _localUninstaller;

    /// <param name="client">Shared WinGet transport.</param>
    /// <param name="waitForInstaller">Back-off used before retrying a busy installer; defaults to <see cref="WindowsInstallerLock"/>.</param>
    /// <param name="lockRetries">How many times a busy installer (1618) is retried after waiting.</param>
    /// <param name="elevation">Optional elevation service used when machine scope or retry requires admin rights.</param>
    /// <param name="waitForDownloadRetry">Back-off used before retrying a transient download failure; defaults to <see cref="Task.Delay(TimeSpan, CancellationToken)"/>.</param>
    /// <param name="downloadRetries">How many times a transient download failure (<c>0x8A150008</c>) is retried before the installer starts.</param>
    /// <param name="readArpUninstall">Optional reader for local ARP uninstall registry entries; defaults to <see cref="ArpRegistryReader.TryReadUninstallInfo"/>.</param>
    /// <param name="localUninstaller">Optional local uninstaller used directly for Steam apps and as fallback for failed local ARP removals.</param>
    public WinGetInstaller(
        WinGetClient client,
        Func<CancellationToken, Task>? waitForInstaller = null,
        int lockRetries = DefaultLockRetries,
        IElevationService? elevation = null,
        Func<TimeSpan, CancellationToken, Task>? waitForDownloadRetry = null,
        int downloadRetries = WinGetDownloadRetryPolicy.DefaultMaxRetries,
        Func<string, ArpUninstallInfo?>? readArpUninstall = null,
        LocalUninstaller? localUninstaller = null)
    {
        _elevation = elevation;
        ArgumentOutOfRangeException.ThrowIfNegative(lockRetries);
        ArgumentOutOfRangeException.ThrowIfNegative(downloadRetries);
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _waitForInstaller = waitForInstaller ?? (ct => WindowsInstallerLock.WaitBeforeRetryAsync(ct));
        _lockRetries = lockRetries;
        _waitForDownloadRetry = waitForDownloadRetry ?? ((delay, ct) => Task.Delay(delay, ct));
        _downloadRetries = downloadRetries;
        _readArpUninstall = readArpUninstall ?? ArpRegistryReader.TryReadUninstallInfo;
        _localUninstaller = localUninstaller ?? new LocalUninstaller(RunLocalProcessAsync, _elevation, waitForInstaller: _waitForInstaller);
    }

    public Task<OperationResult> InstallAsync(
        InstallRequest request,
        string executable,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ExecuteAsync(WinGetInstallAction.Install, executable, request.Identity, request.Scope,
            request.Silent, request.Version, request.CustomArguments, request.Force, progress, cancellationToken,
            request.RunElevated, extraArguments: OptionArguments(request));
    }

    public Task<OperationResult> UpgradeAsync(
        InstallRequest request,
        string executable,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ExecuteAsync(WinGetInstallAction.Upgrade, executable, request.Identity, request.Scope,
            request.Silent, request.Version, request.CustomArguments, request.Force, progress, cancellationToken,
            request.RunElevated, extraArguments: request.Options?.UninstallPreviousVersions == true
                ? [.. OptionArguments(request), "--uninstall-previous"]
                : OptionArguments(request));
    }

    public async Task<OperationResult> UninstallAsync(
        UninstallRequest request,
        string executable,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        LocalUninstallPlan? plan = null;
        if (request.Identity.Source is null
            && request.Identity.PackageId.StartsWith(@"ARP\", StringComparison.OrdinalIgnoreCase))
        {
            var arpInfo = _readArpUninstall(request.Identity.PackageId);
            plan = arpInfo is null ? null : LocalUninstallPlanner.TryPlan(arpInfo, request.Silent, InstallerSignature.IsNsis);
            if (plan?.Kind == LocalUninstallKind.Steam)
            {
                return await _localUninstaller
                    .UninstallAsync(plan, request.Identity.PackageId, request.RunElevated, progress, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        var outcome = await ExecuteAsync(WinGetInstallAction.Uninstall, executable, request.Identity, request.Scope,
            request.Silent, null, null, force: false, progress, cancellationToken,
            request.RunElevated, request.RemoveData, request.ExtraArguments).ConfigureAwait(false);

        if (!outcome.IsSuccess
            && outcome.Status is not (OperationStatus.Cancelled or OperationStatus.RequiresElevation or OperationStatus.NeedsReboot)
            && plan is not null)
        {
            progress?.Report(new OperationProgress(Stage, Message: "WinGet não conseguiu remover o pacote local; executando o desinstalador registrado no Windows..."));
            return await _localUninstaller
                .UninstallAsync(plan, request.Identity.PackageId, request.RunElevated, progress, cancellationToken)
                .ConfigureAwait(false);
        }

        return outcome;
    }

    /// <summary>
    /// Desinstala pela entrada <c>ARP\...</c> indicada, sem o WinGet. Nulo quando não há plano confiável.
    /// </summary>
    public async Task<OperationResult?> TryUninstallLocallyAsync(
        string arpId,
        UninstallRequest request,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default,
        string message = "WinGet não conseguiu remover o pacote; executando o desinstalador registrado no Windows...")
    {
        ArgumentNullException.ThrowIfNull(request);
        var info = _readArpUninstall(arpId);
        var plan = info is null ? null : LocalUninstallPlanner.TryPlan(info, request.Silent, InstallerSignature.IsNsis);
        if (plan is null)
            return null;

        progress?.Report(new OperationProgress(Stage, Message: message));
        return await _localUninstaller
            .UninstallAsync(plan, arpId, request.RunElevated, progress, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<OperationResult<ProcessRunResult>> RunLocalProcessAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        Action<string>? onOutput,
        TimeSpan? timeout,
        CancellationToken cancellationToken)
    {
        var run = await _client.RunProcessAsync(fileName, arguments, onOutput, timeout, cancellationToken).ConfigureAwait(false);
        if (run.Value is null)
            return run.Status == OperationStatus.Cancelled
                ? OperationResults.Cancelled<ProcessRunResult>(run.Message)
                : OperationResults.Fail<ProcessRunResult>(run.ErrorCode, run.Message ?? "Falha ao executar o processo.", run.NativeExitCode);

        return OperationResults.Ok(new ProcessRunResult(run.Value.ExitCode, run.Value.StandardOutput, run.Value.StandardError, TimedOut: false));
    }

    public Task<OperationResult> RepairAsync(
        PackageIdentity identity,
        string executable,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(WinGetInstallAction.Repair, executable, identity, PackageScope.Default,
            silent: true, version: null, customArguments: null, force: false, progress, cancellationToken);

    /// <summary>Baixa o instalador para <paramref name="directory"/> ("winget download"), sem instalar.</summary>
    public async Task<OperationResult> DownloadAsync(
        PackageIdentity identity,
        string directory,
        string executable,
        IProgress<OperationProgress>? progress = null,
        bool skipHashCheck = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (string.IsNullOrWhiteSpace(directory) || string.IsNullOrWhiteSpace(executable))
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "Informe a pasta de destino e o executável do WinGet.");
        if (Validate(identity, null, null) is { } invalid)
            return invalid;

        List<string> arguments = ["download", "--id", identity.PackageId.Trim(), "--exact", "--download-directory", directory.Trim()];
        if (!string.IsNullOrWhiteSpace(identity.Source))
            arguments.AddRange(["--source", identity.Source.Trim()]);
        arguments.AddRange(["--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity"]);

        if (skipHashCheck)
            arguments.Add(IgnoreHashArgument);

        var meter = new DownloadMeter(TimeProvider.System);
        void Forward(string line)
        {
            if (!string.IsNullOrWhiteSpace(line))
                progress?.Report(meter.Read(line.Trim()));
        }

        var run = await _client.RunProcessAsync(executable, arguments, Forward, WinGetClient.InstallTimeout, cancellationToken).ConfigureAwait(false);
        // Sem fonte informada, o WinGet consulta todas e uma fonte com defeito (em geral a msstore) derruba o download.
        if (run.Value is { ExitCode: not 0 } && string.IsNullOrWhiteSpace(identity.Source))
        {
            progress?.Report(new OperationProgress(Stage, Message: "O download falhou; repetindo só na fonte 'winget'..."));
            arguments.AddRange(["--source", "winget"]);
            run = await _client.RunProcessAsync(executable, arguments, Forward, WinGetClient.InstallTimeout, cancellationToken).ConfigureAwait(false);
        }

        if (run.Value is null)
            return OperationResult.Fail(run.ErrorCode, run.Message ?? "Falha ao executar o WinGet.", run.NativeExitCode);

        return run.Value.ExitCode == 0
            ? OperationResult.Ok($"Instalador salvo em {directory}.")
            : OperationResult.Fail(OperationErrorCode.ProcessNonZeroExit,
                $"'winget download' terminou com código {run.Value.ExitCode}.", run.Value.ExitCode);
    }

    /// <summary>
    /// Builds the WinGet argument list for one action. Pure: no I/O, so every flag combination is testable.
    /// </summary>
    public static IReadOnlyList<string> BuildArguments(
        WinGetInstallAction action,
        PackageIdentity identity,
        PackageScope scope = PackageScope.Default,
        bool silent = true,
        string? version = null,
        string? customArguments = null,
        bool force = false)
    {
        ArgumentNullException.ThrowIfNull(identity);

        var arguments = new List<string> { VerbOf(action), "--id", identity.PackageId.Trim(), "--exact" };

        if (!string.IsNullOrWhiteSpace(identity.Source))
            arguments.AddRange(["--source", identity.Source.Trim()]);

        if (action is WinGetInstallAction.Repair)
        {
            arguments.Add("--disable-interactivity");
            return arguments;
        }

        if (action is WinGetInstallAction.Install or WinGetInstallAction.Upgrade && !string.IsNullOrWhiteSpace(version))
            arguments.AddRange(["--version", version.Trim()]);

        switch (scope)
        {
            case PackageScope.User:
                arguments.AddRange(["--scope", "user"]);
                break;
            case PackageScope.Machine:
                arguments.AddRange(["--scope", "machine"]);
                break;
        }

        arguments.Add(silent ? "--silent" : "--interactive");

        if (action is WinGetInstallAction.Uninstall)
            arguments.Add("--accept-source-agreements");

        if (action is WinGetInstallAction.Install or WinGetInstallAction.Upgrade)
        {
            arguments.AddRange(["--accept-package-agreements", "--accept-source-agreements"]);
            if (force)
                arguments.Add("--force"); // Overrides WinGet's non-security checks (for example an already-running installer check).
            if (!string.IsNullOrWhiteSpace(customArguments))
            {
                // "Ignorar verificação de hash" é opção do próprio WinGet; o restante segue para o instalador.
                var custom = customArguments.Trim();
                if (custom.Contains(IgnoreHashArgument, StringComparison.OrdinalIgnoreCase))
                {
                    arguments.Add(IgnoreHashArgument);
                    custom = custom.Replace(IgnoreHashArgument, "", StringComparison.OrdinalIgnoreCase).Trim();
                }

                if (custom.Length > 0)
                    arguments.AddRange(["--custom", custom]);
            }
        }

        arguments.Add("--disable-interactivity");
        return arguments;
    }

    /// <summary>Flags das opções de instalação além das de <see cref="BuildArguments"/>. Pure.</summary>
    public static IReadOnlyList<string> OptionArguments(InstallRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        List<string> arguments = [];
        if (request.SkipHashCheck && request.CustomArguments?.Contains(IgnoreHashArgument, StringComparison.OrdinalIgnoreCase) != true)
            arguments.Add(IgnoreHashArgument);
        if (request.Architecture is "x86" or "x64" or "arm64")
            arguments.AddRange(["--architecture", request.Architecture]);
        if (!string.IsNullOrWhiteSpace(request.InstallLocation))
            arguments.AddRange(["--location", request.InstallLocation]);
        arguments.AddRange(request.ExtraArguments);
        return arguments;
    }

    /// <summary>
    /// Translates a WinGet/Win32 exit code into an operation outcome. Pure and total: every code maps to exactly one result.
    /// </summary>
    public static OperationResult MapOutcome(WinGetInstallAction action, int exitCode, string packageId)
    {
        if (exitCode == 0)
            return OperationResult.Ok($"{VerbPastOf(action)}: {packageId}.");

        if (exitCode is RebootRequiredWin32 or RebootInitiatedWin32)
            return OperationResult.RebootRequired($"{VerbPastOf(action)}: {packageId}. Reinicialização necessária.");

        if (exitCode == InstallerBusyWin32)
            return OperationResult.Fail(OperationErrorCode.InstallerLocked, $"O Windows Installer está ocupado (1618) ao processar '{packageId}'.", exitCode);

        var known = WinGetReturnCodes.Describe(exitCode);
        switch (known)
        {
            case null:
                break;
            case "APPINSTALLER_CLI_ERROR_INSTALL_REBOOT_REQUIRED_TO_FINISH":
            case "APPINSTALLER_CLI_ERROR_INSTALL_REBOOT_INITIATED":
                return OperationResult.RebootRequired($"{VerbPastOf(action)}: {packageId}. Reinicialização necessária.");
            case "APPINSTALLER_CLI_ERROR_INSTALL_ALREADY_INSTALLED" when action is WinGetInstallAction.Install:
                return OperationResult.Ok($"'{packageId}' já está instalado.");
            case "APPINSTALLER_CLI_ERROR_UPDATE_NOT_APPLICABLE" when action is WinGetInstallAction.Upgrade:
                return OperationResult.Ok($"'{packageId}' já está na versão mais recente.");
            case "APPINSTALLER_CLI_ERROR_INSTALL_CANCELLED_BY_USER":
                return OperationResult.CancelledResult($"Operação cancelada para '{packageId}'.");
            case "APPINSTALLER_CLI_ERROR_INSTALL_PACKAGE_IN_USE":
            case "APPINSTALLER_CLI_ERROR_INSTALL_INSTALL_IN_PROGRESS":
            case "APPINSTALLER_CLI_ERROR_INSTALL_FILE_IN_USE":
            case "APPINSTALLER_CLI_ERROR_INSTALL_PACKAGE_IN_USE_BY_APPLICATION":
                return OperationResult.Fail(OperationErrorCode.InstallerLocked, $"'{packageId}' está em uso ({known}).", exitCode);
            case "APPINSTALLER_CLI_ERROR_NO_MANIFEST_FOUND":
            case "APPINSTALLER_CLI_ERROR_NO_APPLICATIONS_FOUND":
            case "APPINSTALLER_CLI_ERROR_MISSING_PACKAGE":
                return OperationResult.Fail(OperationErrorCode.PackageNotFound, $"Pacote '{packageId}' não encontrado no WinGet ({known}).", exitCode);
            case "APPINSTALLER_CLI_ERROR_COMMAND_REQUIRES_ADMIN":
                return OperationResult.ElevationRequired($"'{packageId}' exige privilégios de administrador ({known}).");
            case "APPINSTALLER_CLI_ERROR_BLOCKED_BY_POLICY":
            case "APPINSTALLER_CLI_ERROR_INSTALL_BLOCKED_BY_POLICY":
                return OperationResult.Fail(OperationErrorCode.ProviderUnavailable, $"Bloqueado por política para '{packageId}' ({known}).", exitCode);
        }

        if (WinGetOutcomes.TryMap(exitCode, packageId) is { } mapped)
            return mapped;

        var name = known is null ? string.Empty : $" ({known})";
        return OperationResult.Fail(
            OperationErrorCode.ProcessNonZeroExit,
            $"'winget {VerbOf(action)}' terminou com código {exitCode}{name}.",
            exitCode);
    }

    private async Task<OperationResult> ExecuteAsync(
        WinGetInstallAction action,
        string executable,
        PackageIdentity identity,
        PackageScope scope,
        bool silent,
        string? version,
        string? customArguments,
        bool force,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken,
        bool elevated = false,
        bool removeData = false,
        IReadOnlyList<string>? extraArguments = null)
    {
        ArgumentNullException.ThrowIfNull(identity);

        if (string.IsNullOrWhiteSpace(executable))
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "O executável do WinGet não foi informado.");

        var invalid = Validate(identity, version, customArguments);
        if (invalid is not null)
            return invalid;

        var arguments = BuildArguments(action, identity, scope, silent, version, customArguments, force);
        if (removeData && action is WinGetInstallAction.Uninstall)
            arguments = [.. arguments, "--purge"];
        if (extraArguments is { Count: > 0 })
            arguments = [.. arguments, .. extraArguments];

        // Machine-scope packages need admin rights: ask through the WinProvision Elevator up front, so the installer
        // never raises its own UAC prompt.
        var wrapped = false;
        var plain = (executable, arguments);
        var elevationRefused = false;
        if (elevated || (scope == PackageScope.Machine && _elevation is not null))
        {
            if (_elevation is null)
                return OperationResult.ElevationRequired("A elevação não está disponível nesta execução.");

            var prepared = await _elevation.PrepareAsync(executable, arguments, cancellationToken).ConfigureAwait(false);
            if (prepared.Value is null)
                return ElevationFailed(prepared);

            executable = prepared.Value.FileName;
            arguments = prepared.Value.Arguments;
            wrapped = true;
        }

        progress?.Report(new OperationProgress(Stage, Message: $"{VerbPresentOf(action)} {identity.PackageId}..."));

        var filtersDropped = false;
        var sourcePinned = false;
        var lockAttempts = 0;
        var downloadAttempts = 0;
        for (;;)
        {
            var installerStarted = false;
            void Forward(string line)
            {
                if (!string.IsNullOrWhiteSpace(line))
                {
                    if (WinGetDownloadRetryPolicy.IndicatesInstallerStarted(line))
                        installerStarted = true;
                    progress?.Report(new OperationProgress(Stage, Message: line));
                }
            }

            var run = await _client.RunProcessAsync(executable, arguments, Forward, WinGetClient.InstallTimeout, cancellationToken).ConfigureAwait(false);
            if (run.Value is null)
                return OperationResult.Fail(run.ErrorCode, run.Message ?? "Falha ao executar o WinGet.", run.NativeExitCode);

            var exitCode = run.Value.ExitCode;
            if (exitCode is InstallerBusyWin32 && lockAttempts < _lockRetries)
            {
                lockAttempts++;
                progress?.Report(new OperationProgress(Stage, Message: "Windows Installer ocupado; aguardando para tentar novamente..."));
                await _waitForInstaller(cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (WinGetDownloadRetryPolicy.CanRetry(action, exitCode, downloadAttempts, _downloadRetries, installerStarted, cancellationToken.IsCancellationRequested))
            {
                downloadAttempts++;
                var delay = WinGetDownloadRetryPolicy.GetDelay(downloadAttempts);
                progress?.Report(new OperationProgress(Stage, Message: $"Falha temporária no download; tentando novamente ({downloadAttempts}/{_downloadRetries}) em {(int)delay.TotalSeconds} s..."));
                await _waitForDownloadRetry(delay, cancellationToken).ConfigureAwait(false);
                continue;
            }

            // Elevador recusado (UAC negado ou sem resposta): o WinGet nem começou, e pedir de novo não ajuda.
            if (exitCode == ElevatorCommandLine.ErrorExitCode && ElevatorCommandLine.IsElevator(executable))
                return OperationResult.ElevationRequired("Permissão de administrador não concedida.");

            // Como no UniGetUI: o instalador que recusa administrador roda de novo sem elevação.
            if (exitCode == WinGetOutcomes.ElevationProhibited && wrapped)
            {
                progress?.Report(new OperationProgress(Stage, Message: "O instalador não aceita administrador; repetindo sem elevação..."));
                (executable, arguments, wrapped, elevationRefused) = (plain.executable, plain.arguments, false, true);
                continue;
            }

            // Mesma escada do UniGetUI na desinstalação: erros de permissão repetem elevado e "nenhum pacote
            // instalado" repete sem o filtro de fonte/escopo (o item pode vir do registro, com outra fonte).
            if (action is WinGetInstallAction.Uninstall)
            {
                // Quem já recusou administrador não volta a ser elevado: os dois códigos se alternariam sem fim.
                if (IsPermissionFailure(exitCode) && !wrapped && !elevationRefused && _elevation is not null)
                {
                    var elevatedRetry = await _elevation.PrepareAsync(executable, arguments, cancellationToken).ConfigureAwait(false);
                    if (elevatedRetry.Value is not null && elevatedRetry.Value.FileName != executable)
                    {
                        progress?.Report(new OperationProgress(Stage, Message: "Permissão insuficiente; repetindo como administrador..."));
                        (executable, arguments, wrapped) = (elevatedRetry.Value.FileName, elevatedRetry.Value.Arguments, true);
                        continue;
                    }
                }

                if (exitCode == NoApplicationsFoundCode && !filtersDropped)
                {
                    var relaxed = DropSourceAndScope(arguments);
                    if (relaxed.Count != arguments.Count)
                    {
                        filtersDropped = true;
                        progress?.Report(new OperationProgress(Stage, Message: "Pacote não encontrado com fonte/escopo; repetindo sem esses filtros..."));
                        arguments = relaxed;
                        continue;
                    }
                }
            }

            // Sem fonte informada, o WinGet consulta todas; uma fonte com defeito (em geral a msstore) derruba a
            // operação inteira. Repete só na fonte comunitária.
            if (!sourcePinned && exitCode == RestSourceFailureCode && string.IsNullOrWhiteSpace(identity.Source)
                && action is WinGetInstallAction.Install or WinGetInstallAction.Upgrade)
            {
                sourcePinned = true;
                progress?.Report(new OperationProgress(Stage, Message: "Uma fonte do WinGet falhou; repetindo só na fonte 'winget'..."));
                // Depois de elevado, os argumentos do WinGet são o final da lista: acrescentar no fim vale nos dois casos.
                arguments = [.. arguments, "--source", "winget"];
                continue;
            }

            var outcome = MapOutcome(action, exitCode, identity.PackageId);
            if (outcome.Status != OperationStatus.RequiresElevation || wrapped || elevationRefused || _elevation is null)
                return outcome;

            // WinGet asked for administrator rights: repeat once through the elevator.
            var retry = await _elevation.PrepareAsync(executable, arguments, cancellationToken).ConfigureAwait(false);
            if (retry.Value is null)
                return ElevationFailed(retry);
            if (retry.Value.FileName == executable)
                return outcome;

            (executable, arguments, wrapped) = (retry.Value.FileName, retry.Value.Arguments, true);
        }
    }

    /// <summary>Recusa de elevação tem status próprio, para nenhum chamador tentar por outro meio e pedir o UAC de novo.</summary>
    private static OperationResult ElevationFailed(OperationResult<ElevatedCommand> prepared) =>
        prepared.ErrorCode == OperationErrorCode.ElevationRequired
            ? OperationResult.ElevationRequired(prepared.Message ?? "Permissão de administrador não concedida.")
            : OperationResult.Fail(prepared.ErrorCode, prepared.Message ?? "Falha ao elevar.");

    /// <summary>0x8A15003B: erro da API REST de uma fonte.</summary>
    private static readonly int RestSourceFailureCode = unchecked((int)0x8A15003B);

    private static readonly int NoApplicationsFoundCode = unchecked((int)0x8A150014);

    /// <summary>0x8A150030 (acesso negado), 0x8A150019 e 0x80073D28: o desinstalador precisa de administrador.</summary>
    public static bool IsPermissionFailure(int exitCode) =>
        unchecked((uint)exitCode) is 0x8A150030 or 0x8A150019 or 0x80073D28;

    /// <summary>Remove "--source X" e "--scope X" da lista de argumentos. Pure.</summary>
    public static List<string> DropSourceAndScope(IReadOnlyList<string> arguments)
    {
        var result = new List<string>(arguments.Count);
        for (var i = 0; i < arguments.Count; i++)
        {
            if (arguments[i] is "--source" or "--scope" && i + 1 < arguments.Count)
            {
                i++;
                continue;
            }

            result.Add(arguments[i]);
        }

        return result;
    }

    private static OperationResult? Validate(PackageIdentity identity, string? version, string? customArguments)
    {
        if (string.IsNullOrWhiteSpace(identity.PackageId) || identity.PackageId.Trim().StartsWith('-'))
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "O identificador do pacote é obrigatório e não pode começar com '-'.");

        if (identity.Source is { } source && source.Trim().StartsWith('-'))
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "A fonte não pode começar com '-'.");

        if (version is { } v && v.Trim().StartsWith('-'))
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "A versão não pode começar com '-'.");

        if (customArguments is { } custom && custom.Length > 0 && string.IsNullOrWhiteSpace(custom))
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "Argumentos customizados não podem conter apenas espaços.");

        return null;
    }

    private static string VerbOf(WinGetInstallAction action) => action switch
    {
        WinGetInstallAction.Install => "install",
        WinGetInstallAction.Upgrade => "upgrade",
        WinGetInstallAction.Uninstall => "uninstall",
        _ => "repair"
    };

    private static string VerbPresentOf(WinGetInstallAction action) => action switch
    {
        WinGetInstallAction.Install => "Instalando",
        WinGetInstallAction.Upgrade => "Atualizando",
        WinGetInstallAction.Uninstall => "Desinstalando",
        _ => "Reparando"
    };

    private static string VerbPastOf(WinGetInstallAction action) => action switch
    {
        WinGetInstallAction.Install => "Instalação concluída",
        WinGetInstallAction.Upgrade => "Atualização concluída",
        WinGetInstallAction.Uninstall => "Desinstalação concluída",
        _ => "Reparo concluído"
    };
}
