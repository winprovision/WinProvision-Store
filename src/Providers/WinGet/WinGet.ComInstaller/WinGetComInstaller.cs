using System.ComponentModel;
using WinProvision.Contracts.Operations;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;

namespace WinProvision.Providers.WinGet.ComInstaller;

/// <summary>Instala pela API COM, no próprio processo ou num worker elevado.</summary>
public interface IWinGetComInstaller
{
    /// <param name="needsElevation">Pede o worker elevado quando o processo atual não é administrador.</param>
    Task<ComOperationOutcome> ExecuteAsync(ComOperationRequest request, bool needsElevation,
        IProgress<OperationProgress>? progress, CancellationToken cancellationToken);
}

public sealed class WinGetComInstaller : IWinGetComInstaller
{
    private readonly IWinGetComEngine _engine;
    private readonly IElevationService _elevation;
    private readonly IProcessRunner _processes;
    private readonly Func<bool> _isElevated;
    private readonly Func<string?> _workerPath;

    /// <param name="workerPath">Caminho do <c>winprovision.exe</c>; nulo quando não está instalado ao lado.</param>
    public WinGetComInstaller(IWinGetComEngine engine, IElevationService elevation, IProcessRunner processes,
        Func<bool> isElevated, Func<string?> workerPath)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _elevation = elevation ?? throw new ArgumentNullException(nameof(elevation));
        _processes = processes ?? throw new ArgumentNullException(nameof(processes));
        _isElevated = isElevated ?? throw new ArgumentNullException(nameof(isElevated));
        _workerPath = workerPath ?? throw new ArgumentNullException(nameof(workerPath));
    }

    public Task<ComOperationOutcome> ExecuteAsync(ComOperationRequest request, bool needsElevation,
        IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return needsElevation && !_isElevated()
            ? RunWorkerAsync(request, progress, cancellationToken)
            : _engine.ExecuteAsync(request, progress, cancellationToken);
    }

    private async Task<ComOperationOutcome> RunWorkerAsync(ComOperationRequest request,
        IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        if (!request.IsValid() || _workerPath() is not { } worker)
            return NotStarted("O worker COM não está disponível nesta instalação.");

        var id = Guid.NewGuid().ToString("N");
        using var cancelEvent = new EventWaitHandle(false, EventResetMode.ManualReset, ElevatedComProtocol.CancelEventPrefix + id);
        var prepared = await _elevation.PrepareAsync(worker,
            [ElevatedComProtocol.Command, ElevatedComProtocol.Encode(request), id], cancellationToken).ConfigureAwait(false);
        if (prepared.Value is null)
            // Sem permissão de administrador, a CLI também não teria: é o resultado final.
            return new ComOperationOutcome(OperationResult.ElevationRequired(prepared.Message ?? "Elevação não concedida."), false);

        var ready = false;
        var results = 0;
        ComWorkerMessage? final = null;
        // O cancelamento vai pelo evento: encerrar só o lado sem elevação deixaria o worker instalando.
        using var registration = cancellationToken.Register(() => cancelEvent.Set());
        try
        {
            var run = await _processes.RunAsync(new ProcessRunOptions(prepared.Value.FileName, prepared.Value.Arguments,
                OnStandardOutput: line =>
                {
                    if (line == ElevatedComProtocol.ReadyMarker)
                        ready = true;
                    else if (ElevatedComProtocol.Parse(line) is { } message)
                    {
                        if (message.Progress is { } value)
                            progress?.Report(value);
                        if (message.Result is not null)
                        {
                            results++;
                            final = message;
                        }
                    }
                }), CancellationToken.None).ConfigureAwait(false);

            if (ready && results == 1 && final?.Result is { } result)
                return new ComOperationOutcome(result, final.InstallerStarted);

            // UAC negado ou sem resposta: a CLI só faria o mesmo pedido outra vez.
            if (!ready && run.ExitCode == ElevatorCommandLine.ErrorExitCode && ElevatorCommandLine.IsElevator(prepared.Value.FileName))
                return new ComOperationOutcome(OperationResult.ElevationRequired("Permissão de administrador não concedida."), false);

            if (!ready)
                return NotStarted($"O worker COM não iniciou (código {run.ExitCode}).");

            // O worker pode ter entregue o instalador antes de cair: não repetir por outro meio.
            return new ComOperationOutcome(OperationResult.Fail(OperationErrorCode.ProviderUnavailable,
                "O worker COM não devolveu um resultado válido; a operação não será repetida automaticamente.", run.ExitCode), true);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
        {
            return ready
                ? new ComOperationOutcome(OperationResult.Fail(OperationErrorCode.ProviderUnavailable, ex.Message), true)
                : NotStarted($"O worker COM não iniciou: {ex.Message}");
        }
    }

    private static ComOperationOutcome NotStarted(string message) =>
        new(OperationResult.Fail(OperationErrorCode.ProviderUnavailable, message), false);
}
