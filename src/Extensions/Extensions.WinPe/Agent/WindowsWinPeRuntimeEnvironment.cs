using Microsoft.Win32;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Process;

namespace WinProvision.Extensions.WinPe.Agent;

/// <summary>Implementação real de <see cref="IWinPeRuntimeEnvironment"/> para execução no Windows PE.</summary>
public sealed class WindowsWinPeRuntimeEnvironment : IWinPeRuntimeEnvironment
{
    public bool IsWinPe
    {
        get
        {
            if (!OperatingSystem.IsWindows())
                return false;

            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\MiniNT");
                return key is not null;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
                return false;
            }
        }
    }

    public bool? IsOnBattery => null;

    public string SystemDirectory => Environment.SystemDirectory;

    public string DefaultLogDirectory => IsWinPe ? @"X:\" : Path.GetTempPath();

    public string? DismLogPath => IsWinPe ? @"X:\Windows\Logs\DISM\dism.log" : null;

    public IReadOnlyList<string> GetMountedVolumeRoots()
    {
        try
        {
            return DriveInfo.GetDrives()
                .Where(d => d.IsReady)
                .Select(d => d.RootDirectory.FullName)
                .OrderBy(r => r, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}

/// <summary>Relógio somente leitura usado em <c>--dry-run</c> para nunca alterar a hora do sistema.</summary>
public sealed class ReadOnlyWinPeSystemClock : IWinPeSystemClock
{
    private readonly TimeProvider _timeProvider;

    public ReadOnlyWinPeSystemClock(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public DateTimeOffset UtcNow => _timeProvider.GetUtcNow();

    public OperationResult SetUtcNow(DateTimeOffset utcNow) =>
        OperationResult.Ok("Modo --dry-run: ajuste de relógio simulado (nenhuma alteração feita).");
}

/// <summary>Executa a ação final de energia configurada (<c>wpeutil.exe reboot</c> / <c>shutdown</c>).</summary>
public sealed class WinPePowerActionService : IWinPePowerActionService
{
    private static readonly TimeSpan ActionTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    private readonly IProcessRunner _processRunner;
    private readonly IWinPeConsole _console;
    private readonly TimeProvider _timeProvider;
    private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;
    private readonly string _wpeutilPath;

    public WinPePowerActionService(
        IProcessRunner processRunner,
        IWinPeConsole? console = null,
        TimeProvider? timeProvider = null,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null,
        string? wpeutilPath = null)
    {
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _console = console ?? SystemWinPeConsole.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _delayAsync = delayAsync ?? ((delay, ct) => Task.Delay(delay, _timeProvider, ct));
        _wpeutilPath = string.IsNullOrWhiteSpace(wpeutilPath)
            ? Path.Combine(Environment.SystemDirectory, "wpeutil.exe")
            : wpeutilPath;
    }

    public async Task<OperationResult> ExecuteAsync(
        WinPePostInstallAction action,
        int countdownSeconds,
        bool pauseBeforeReboot,
        CancellationToken cancellationToken = default)
    {
        if (action == WinPePostInstallAction.StayInWinPe)
        {
            _console.WriteLine("Configurado para permanecer no WinPE após a instalação.");
            return OperationResult.Ok("Permanecendo no WinPE conforme configuração.");
        }

        if (pauseBeforeReboot && !_console.IsInputRedirected)
        {
            _console.WriteLine("Pressione qualquer tecla para continuar com o encerramento/reinício...");
            _console.ReadKey(intercept: true);
        }

        var actionVerb = action == WinPePostInstallAction.Shutdown ? "Desligando" : "Reiniciando";
        if (countdownSeconds > 0)
        {
            _console.WriteLine($"{actionVerb} em {countdownSeconds} s. Remova o pendrive de instalação (ESC/C para cancelar).");
            for (var remaining = countdownSeconds; remaining > 0; remaining--)
            {
                if (cancellationToken.IsCancellationRequested)
                    return OperationResult.CancelledResult("Ação de reinício/desligamento cancelada.");

                _console.Write($"\r{actionVerb} em {remaining,2} s... ");
                var started = _timeProvider.GetTimestamp();
                var oneSec = TimeSpan.FromSeconds(1);

                while (_timeProvider.GetElapsedTime(started) < oneSec)
                {
                    if (cancellationToken.IsCancellationRequested)
                        return OperationResult.CancelledResult("Ação de reinício/desligamento cancelada.");

                    if (!_console.IsInputRedirected && _console.KeyAvailable)
                    {
                        var key = _console.ReadKey(intercept: true);
                        if (key.Key is ConsoleKey.Escape or ConsoleKey.C or ConsoleKey.Q)
                        {
                            _console.WriteLine(string.Empty);
                            _console.WriteLine("Reinício/desligamento cancelado pelo usuário.");
                            return OperationResult.CancelledResult("Ação de reinício/desligamento cancelada pelo usuário.");
                        }
                    }

                    var left = oneSec - _timeProvider.GetElapsedTime(started);
                    var slice = left < PollInterval ? left : PollInterval;
                    if (slice <= TimeSpan.Zero)
                        break;

                    await _delayAsync(slice, cancellationToken).ConfigureAwait(false);
                }
            }

            _console.WriteLine(string.Empty);
        }

        var wpeArg = action == WinPePostInstallAction.Shutdown ? "shutdown" : "reboot";
        var run = await _processRunner.RunAsync(
            new ProcessRunOptions(
                FileName: _wpeutilPath,
                Arguments: [wpeArg],
                Timeout: ActionTimeout,
                CloseStandardInput: true),
            cancellationToken).ConfigureAwait(false);

        if (run.TimedOut || run.ExitCode != 0)
        {
            return OperationResult.Fail(
                OperationErrorCode.ProcessNonZeroExit,
                $"Falha ao executar 'wpeutil.exe {wpeArg}' (código {run.ExitCode}).",
                run.ExitCode);
        }

        return OperationResult.Ok($"Comando 'wpeutil.exe {wpeArg}' executado.");
    }
}
