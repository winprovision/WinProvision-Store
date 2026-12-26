using System.Globalization;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Extensions.WinPe.Disk;

namespace WinProvision.Extensions.WinPe.Agent;

/// <summary>Implementação real de <see cref="IWinPeConsole"/> ligada a <see cref="System.Console"/>.</summary>
public sealed class SystemWinPeConsole : IWinPeConsole
{
    public static SystemWinPeConsole Instance { get; } = new();

    public void WriteLine(string message) => Console.WriteLine(message);
    public void Write(string message) => Console.Write(message);
    public bool IsInputRedirected => Console.IsInputRedirected;
    public bool KeyAvailable => !Console.IsInputRedirected && Console.KeyAvailable;
    public ConsoleKeyInfo ReadKey(bool intercept) => Console.ReadKey(intercept);
}

/// <summary>
/// Implementação real de <see cref="IWinPeCountdownGuard"/> no console: exibe a tabela de discos alvo,
/// a estratégia de particionamento e aguarda a contagem regressiva cancelável por tecla (Esc/C/Q) ou <see cref="CancellationToken"/>.
/// </summary>
public sealed class ConsoleWinPeCountdownGuard : IWinPeCountdownGuard
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    private readonly IWinPeConsole _console;
    private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;
    private readonly TimeProvider _timeProvider;

    public ConsoleWinPeCountdownGuard(
        IWinPeConsole? console = null,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null,
        TimeProvider? timeProvider = null)
    {
        _console = console ?? SystemWinPeConsole.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _delayAsync = delayAsync ?? ((delay, ct) => Task.Delay(delay, _timeProvider, ct));
    }

    public async Task<OperationResult> WaitAsync(
        int seconds,
        WinPePartitionPlan plan,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);

        PrintPlanHeader(plan);

        if (seconds <= 0)
        {
            _console.WriteLine("Contagem regressiva desativada (0 s). Prosseguindo...");
            return OperationResult.Ok();
        }

        _console.WriteLine($"ATENÇÃO: Pressione ESC ou C (ou Ctrl+C) nos próximos {seconds} s para cancelar sem alterar nenhum disco.");

        for (var remaining = seconds; remaining > 0; remaining--)
        {
            if (cancellationToken.IsCancellationRequested)
                return OperationResult.CancelledResult("Instalação cancelada pelo usuário durante a contagem regressiva.");

            _console.Write($"\rIniciando alterações em disco em {remaining,3} s... (ESC/C para cancelar) ");

            var stepDeadline = _timeProvider.GetTimestamp();
            var oneSecond = TimeSpan.FromSeconds(1);

            while (_timeProvider.GetElapsedTime(stepDeadline) < oneSecond)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    _console.WriteLine(string.Empty);
                    return OperationResult.CancelledResult("Instalação cancelada pelo usuário durante a contagem regressiva.");
                }

                if (CheckCancelKeyPressed())
                {
                    _console.WriteLine(string.Empty);
                    _console.WriteLine("Cancelado pelo usuário. Nenhum disco foi alterado.");
                    return OperationResult.CancelledResult("Instalação cancelada pelo usuário na contagem regressiva.");
                }

                var left = oneSecond - _timeProvider.GetElapsedTime(stepDeadline);
                var slice = left < PollInterval ? left : PollInterval;
                if (slice <= TimeSpan.Zero)
                    break;

                try
                {
                    await _delayAsync(slice, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    _console.WriteLine(string.Empty);
                    return OperationResult.CancelledResult("Instalação cancelada pelo usuário durante a contagem regressiva.");
                }
            }
        }

        _console.WriteLine(string.Empty);
        _console.WriteLine("Contagem regressiva concluída. Iniciando execução...");
        return OperationResult.Ok();
    }

    private bool CheckCancelKeyPressed()
    {
        if (_console.IsInputRedirected)
            return false;

        while (_console.KeyAvailable)
        {
            var key = _console.ReadKey(intercept: true);
            if (key.Key is ConsoleKey.Escape or ConsoleKey.C or ConsoleKey.Q)
                return true;
        }

        return false;
    }

    private void PrintPlanHeader(WinPePartitionPlan plan)
    {
        _console.WriteLine("========================================================================");
        _console.WriteLine($" WinProvision WinPE Autônomo — Estratégia: {plan.Strategy}");
        _console.WriteLine("========================================================================");
        _console.WriteLine($" Disco do Windows (SO): {FormatDiskLine(plan.OsDisk)}");
        if (plan.SecondaryDisks.Count > 0)
        {
            _console.WriteLine(" Discos secundários que serão formatados:");
            foreach (var sec in plan.SecondaryDisks)
                _console.WriteLine($"   - {FormatDiskLine(sec)}");
        }
        else
        {
            _console.WriteLine(" Discos secundários a formatar: nenhum");
        }

        _console.WriteLine($" Layout resolvido: {plan.ResolvedLayout} | Passos: {plan.Steps.Count}");
        _console.WriteLine("========================================================================");
    }

    private static string FormatDiskLine(WinPeDiskInfo disk)
    {
        var gib = (disk.SizeBytes / (double)WinPeDiskSelector.BytesPerGiB).ToString("0.0", CultureInfo.InvariantCulture);
        var model = string.IsNullOrWhiteSpace(disk.Model) ? "(modelo desconhecido)" : disk.Model.Trim();
        var serial = string.IsNullOrWhiteSpace(disk.SerialNumber) ? "-" : disk.SerialNumber.Trim();
        return $"Disco {disk.DiskNumber} | {disk.BusType}/{disk.MediaKind} | {gib} GiB | {model} | Serial: {serial}";
    }
}
