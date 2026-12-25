namespace WinProvision.Core.Process;

/// <summary>
/// Cancelamento em que o fim do processo não pôde ser garantido. Um programa elevado roda fora do alcance deste processo:
/// encerrar o WinProvision Elevator não prova que ele parou.
/// </summary>
public sealed class ProcessStillRunningException(string fileName, CancellationToken cancellationToken)
    : OperationCanceledException(
        $"Cancelado, mas '{Path.GetFileName(fileName)}' pode continuar em execução.", cancellationToken);
