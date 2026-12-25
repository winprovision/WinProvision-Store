using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using WinProvision.Contracts.Operations;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using WinProvision.Core.WindowsApi;

namespace WinProvision.Core.Storage;

/// <summary>
/// Executes validated <see cref="LocalUninstallPlan"/> instances (Steam, Msiexec, Inno Setup and QuietUninstallString).
/// Machine-wide elevations always go through <see cref="IElevationService"/>.
/// </summary>
public sealed class LocalUninstaller
{
    public static readonly TimeSpan DefaultProcessTimeout = TimeSpan.FromMinutes(20);
    public static readonly TimeSpan DefaultSteamPollInterval = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan DefaultSteamTimeout = TimeSpan.FromMinutes(15);

    /// <summary>NSIS e InstallShield se copiam para %TEMP% e retornam antes de terminar.</summary>
    public static readonly TimeSpan RemovalTimeout = TimeSpan.FromMinutes(2);

    private const string Stage = "local.uninstaller";
    private const int InstallerBusyWin32 = 1618;
    private const int UnknownProductWin32 = 1605;
    private const int ProductUninstalledWin32 = 1614;
    private const int RebootRequiredWin32 = 3010;
    private const int RebootInitiatedWin32 = 1641;
    private const int ElevationRequiredWin32 = 740;

    private readonly Func<string, IReadOnlyList<string>, Action<string>?, TimeSpan?, CancellationToken, Task<OperationResult<ProcessRunResult>>> _runProcess;
    private readonly IElevationService? _elevation;
    private readonly Func<string, bool> _isSteamRegistered;
    private readonly Func<string, bool> _isRegistered;
    private readonly Action<string, IReadOnlyList<string>> _launchSteam;
    private readonly Func<CancellationToken, Task> _waitForInstaller;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly TimeSpan _steamPollInterval;
    private readonly TimeSpan _steamTimeout;

    public LocalUninstaller(
        Func<string, IReadOnlyList<string>, Action<string>?, TimeSpan?, CancellationToken, Task<OperationResult<ProcessRunResult>>> runProcess,
        IElevationService? elevation = null,
        Func<string, bool>? isSteamRegistered = null,
        Action<string, IReadOnlyList<string>>? launchSteam = null,
        Func<CancellationToken, Task>? waitForInstaller = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        TimeSpan? steamPollInterval = null,
        TimeSpan? steamTimeout = null,
        Func<string, bool>? isRegistered = null)
    {
        _isRegistered = isRegistered ?? (id => ArpRegistryReader.TryReadUninstallInfo(id) is not null);
        _runProcess = runProcess ?? throw new ArgumentNullException(nameof(runProcess));
        _elevation = elevation;
        _isSteamRegistered = isSteamRegistered ?? ArpRegistryReader.IsSteamAppRegistered;
        _launchSteam = launchSteam ?? DefaultLaunchSteam;
        _waitForInstaller = waitForInstaller ?? (ct => WindowsInstallerLock.WaitBeforeRetryAsync(ct));
        _delay = delay ?? ((duration, ct) => Task.Delay(duration, ct));
        _steamPollInterval = steamPollInterval ?? DefaultSteamPollInterval;
        _steamTimeout = steamTimeout ?? DefaultSteamTimeout;
    }

    public async Task<OperationResult> UninstallAsync(
        LocalUninstallPlan plan,
        string packageId,
        bool forceElevation,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);

        if (plan.Kind == LocalUninstallKind.Steam)
            return await UninstallSteamAsync(plan, packageId, progress, cancellationToken).ConfigureAwait(false);

        if (plan.Kind == LocalUninstallKind.Unknown)
            return OperationResult.Fail(OperationErrorCode.NotSupported, $"Estratégia de desinstalação desconhecida para '{packageId}'.");

        var executable = plan.Executable;
        var arguments = plan.Arguments;

        var elevated = false;

        // Nulo quando a linha de comando ficou pronta para rodar como administrador.
        async Task<OperationResult?> ElevateAsync()
        {
            elevated = true;
            if (_elevation is null)
                return OperationResult.ElevationRequired($"'{packageId}' exige privilégios de administrador para desinstalação.");

            var prepared = await _elevation.PrepareAsync(executable, arguments, cancellationToken).ConfigureAwait(false);
            if (prepared.Value is null)
            {
                return prepared.Status switch
                {
                    OperationStatus.Cancelled => OperationResult.CancelledResult(prepared.Message ?? $"Desinstalação de '{packageId}' cancelada."),
                    // O serviço recusa com status Failed e este código: recusa precisa chegar como falta de permissão.
                    _ when prepared.ErrorCode == OperationErrorCode.ElevationRequired => OperationResult.ElevationRequired(prepared.Message ?? $"'{packageId}' exige privilégios de administrador."),
                    _ => OperationResult.Fail(prepared.ErrorCode, prepared.Message ?? "Falha ao elevar o desinstalador.", prepared.NativeExitCode)
                };
            }

            executable = prepared.Value.FileName;
            arguments = prepared.Value.Arguments;
            return null;
        }

        if ((plan.RequiresElevation || forceElevation) && await ElevateAsync().ConfigureAwait(false) is { } refused)
            return refused;

        progress?.Report(new OperationProgress(Stage, Message: $"Desinstalando {packageId}..."));

        void Forward(string line)
        {
            if (!string.IsNullOrWhiteSpace(line))
                progress?.Report(new OperationProgress(Stage, Message: line));
        }

        var lockAttempts = 0;
        for (;;)
        {
            if (cancellationToken.IsCancellationRequested)
                return OperationResult.CancelledResult($"Desinstalação de '{packageId}' cancelada antes de começar.");

            OperationResult<ProcessRunResult> run;
            try
            {
                run = await _runProcess(executable, arguments, Forward, DefaultProcessTimeout, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
            {
                return CancelledState(packageId, _isRegistered(packageId), mayBeRunning: ex is ProcessStillRunningException);
            }

            // 740: o Windows recusou iniciar sem administrador, então nada foi removido ainda. Repete uma vez pelo Elevator.
            if (!elevated && (run.Value is null ? run.NativeExitCode : run.Value.ExitCode) == ElevationRequiredWin32)
            {
                progress?.Report(new OperationProgress(Stage, Message: "O desinstalador exige administrador; repetindo pelo WinProvision Elevator..."));
                if (await ElevateAsync().ConfigureAwait(false) is { } denied)
                    return denied;
                continue;
            }

            if (run.Value is null)
            {
                return run.Status == OperationStatus.Cancelled
                    ? OperationResult.CancelledResult(run.Message ?? $"Desinstalação de '{packageId}' cancelada.")
                    : OperationResult.Fail(run.ErrorCode, run.Message ?? "Falha ao executar o desinstalador.", run.NativeExitCode);
            }

            if (run.Value.TimedOut)
                return OperationResult.Fail(OperationErrorCode.Timeout, $"Tempo esgotado ao desinstalar '{packageId}'.");

            var exitCode = run.Value.ExitCode;
            if (exitCode == InstallerBusyWin32 && lockAttempts == 0)
            {
                lockAttempts++;
                progress?.Report(new OperationProgress(Stage, Message: "Windows Installer ocupado; aguardando para tentar novamente..."));
                await _waitForInstaller(cancellationToken).ConfigureAwait(false);
                continue;
            }

            // UAC negado ou sem resposta: o desinstalador nem começou.
            if (exitCode == ElevatorCommandLine.ErrorExitCode && ElevatorCommandLine.IsElevator(executable))
                return OperationResult.ElevationRequired("Permissão de administrador não concedida.");

            var result = MapExitCode(plan.Kind, exitCode, packageId);
            // O código pode acusar falha (1605 e 1614 inclusive) com o programa já fora do registro.
            if (result.ErrorCode == OperationErrorCode.ProcessNonZeroExit && !_isRegistered(packageId))
                return OperationResult.Ok($"'{packageId}' já não está instalado.");

            // Com reinicialização pendente a entrada pode só sumir depois dela.
            return result.Status == OperationStatus.Success
                ? await ConfirmRemovedAsync(packageId, result, progress, cancellationToken).ConfigureAwait(false)
                : result;
        }
    }

    /// <summary>Código de saída 0 não basta: a desinstalação só vale quando a entrada some do registro.</summary>
    private async Task<OperationResult> ConfirmRemovedAsync(
        string packageId, OperationResult success, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        for (var elapsed = TimeSpan.Zero; _isRegistered(packageId); elapsed += DefaultSteamPollInterval)
        {
            if (elapsed >= RemovalTimeout)
                return OperationResult.Fail(OperationErrorCode.ProcessNonZeroExit,
                    $"O desinstalador de '{packageId}' terminou, mas o programa continua registrado no Windows.");

            progress?.Report(new OperationProgress(Stage, Message: "Aguardando o desinstalador terminar..."));
            try
            {
                await _delay(DefaultSteamPollInterval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // O desinstalador já se copiou e segue sozinho: cancelar só encerra a espera.
                return CancelledState(packageId, _isRegistered(packageId), mayBeRunning: true);
            }
        }

        return success;
    }

    /// <summary>O que o cancelamento deixou, conferido no registro: cancelar não desfaz o que já foi removido.</summary>
    private static OperationResult CancelledState(string packageId, bool registered, bool mayBeRunning) => (registered, mayBeRunning) switch
    {
        (false, false) => OperationResult.Ok($"'{packageId}' já tinha sido removido quando o cancelamento chegou."),
        (false, true) => OperationResult.CancelledResult(
            $"Cancelado, mas '{packageId}' já saiu do Windows e o desinstalador pode ainda estar terminando."),
        (true, true) => OperationResult.CancelledResult(
            $"Cancelado, mas o desinstalador de '{packageId}' pode continuar em execução. Confira a lista de instalados antes de repetir."),
        _ => OperationResult.CancelledResult(
            $"Desinstalador encerrado. '{packageId}' continua registrado no Windows e pode estar incompleto; desinstale de novo para concluir."),
    };

    private async Task<OperationResult> UninstallSteamAsync(
        LocalUninstallPlan plan,
        string packageId,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(plan.SteamAppId))
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, $"AppId da Steam ausente para '{packageId}'.");

        if (!_isSteamRegistered(plan.SteamAppId))
            return OperationResult.Ok($"'{packageId}' já não está registrado na Steam.");

        try
        {
            _launchSteam(plan.Executable, plan.Arguments);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or IOException)
        {
            return OperationResult.Fail(OperationErrorCode.ProcessLaunchFailed, $"Falha ao iniciar a Steam para remover '{packageId}': {ex.Message}");
        }

        progress?.Report(new OperationProgress(Stage, Message: "Aguardando a Steam concluir a remoção..."));

        var elapsed = TimeSpan.Zero;
        while (true)
        {
            if (cancellationToken.IsCancellationRequested)
                return CancelledState(packageId, registered: true, mayBeRunning: true);

            if (elapsed >= _steamTimeout)
                return OperationResult.Fail(OperationErrorCode.Timeout, $"Tempo esgotado aguardando a Steam concluir a remoção de '{packageId}'.");

            try
            {
                await _delay(_steamPollInterval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return CancelledState(packageId, _isSteamRegistered(plan.SteamAppId), mayBeRunning: true);
            }

            elapsed += _steamPollInterval;

            if (!_isSteamRegistered(plan.SteamAppId))
                return OperationResult.Ok($"Desinstalação concluída: {packageId}.");
        }
    }

    private static OperationResult MapExitCode(LocalUninstallKind kind, int exitCode, string packageId)
    {
        if (exitCode == 0 || (kind == LocalUninstallKind.Msiexec && exitCode is UnknownProductWin32 or ProductUninstalledWin32))
            return OperationResult.Ok($"Desinstalação concluída: {packageId}.");

        if (exitCode is RebootRequiredWin32 or RebootInitiatedWin32)
            return OperationResult.RebootRequired($"Desinstalação concluída: {packageId}. Reinicialização necessária.");

        // 1602 e 1223: o próprio usuário fechou o desinstalador ou o aviso do Windows.
        if (exitCode is 1602 or 1223)
            return OperationResult.CancelledResult($"Desinstalação cancelada: {packageId}.");

        if (exitCode == InstallerBusyWin32)
            return OperationResult.Fail(
                OperationErrorCode.InstallerLocked,
                $"Outra instalação está em andamento no Windows. Aguarde e tente '{packageId}' de novo.",
                exitCode);

        return OperationResult.Fail(
            OperationErrorCode.ProcessNonZeroExit,
            $"O desinstalador local de '{packageId}' terminou com código {exitCode}.",
            exitCode);
    }

    private static void DefaultLaunchSteam(string executable, IReadOnlyList<string> arguments)
    {
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = true,
            Arguments = string.Join(' ', arguments.Select(QuoteArgument)),
        };
        System.Diagnostics.Process.Start(startInfo);
    }

    private static string QuoteArgument(string argument)
    {
        if (argument.Length == 0)
            return "\"\"";

        if (!argument.Any(ch => char.IsWhiteSpace(ch) || ch == '"'))
            return argument;

        var builder = new StringBuilder(argument.Length + 2);
        builder.Append('"');
        var backslashes = 0;

        foreach (var ch in argument)
        {
            if (ch == '\\')
            {
                backslashes++;
                continue;
            }

            if (ch == '"')
            {
                builder.Append('\\', (backslashes * 2) + 1);
                builder.Append('"');
                backslashes = 0;
                continue;
            }

            if (backslashes > 0)
            {
                builder.Append('\\', backslashes);
                backslashes = 0;
            }

            builder.Append(ch);
        }

        if (backslashes > 0)
            builder.Append('\\', backslashes * 2);

        builder.Append('"');
        return builder.ToString();
    }
}
