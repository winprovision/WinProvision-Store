using WinProvision.Contracts.Operations;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;

namespace WinProvision.Providers.Provisioning.Profile;

/// <summary>
/// Elevação de uma execução de perfil: depois de uma recusa, os itens seguintes falham sem pedir de novo.
/// Os aplicadores usam esta instância como serviço de elevação e como executor de processos, porque a recusa
/// do UAC pode aparecer no preparo ou só no código de saída do elevador.
/// </summary>
public sealed class ElevationGate(IElevationService elevation, IProcessRunner processes) : IElevationService, IProcessRunner
{
    public const string RefusedMessage = "a permissão de administrador já foi recusada nesta execução; não foi pedida de novo.";

    private volatile bool _refused;

    public void Reset() => _refused = false;

    public IAsyncDisposable BeginBatch() => elevation.BeginBatch();

    public async Task<OperationResult<ElevatedCommand>> PrepareAsync(
        string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken = default)
    {
        if (_refused)
            return OperationResults.Fail<ElevatedCommand>(OperationErrorCode.ElevationRequired, RefusedMessage);

        var prepared = await elevation.PrepareAsync(fileName, arguments, cancellationToken).ConfigureAwait(false);
        if (prepared.ErrorCode == OperationErrorCode.ElevationRequired)
            _refused = true;
        return prepared;
    }

    public async Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var run = await processes.RunAsync(options, cancellationToken).ConfigureAwait(false);
        if (run.ExitCode == ElevatorCommandLine.ErrorExitCode && ElevatorCommandLine.IsElevator(options.FileName))
            _refused = true;
        return run;
    }
}
