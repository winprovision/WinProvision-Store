using WinProvision.Contracts.Operations;

namespace WinProvision.Contracts.WinPe;

/// <summary>Gera a ISO inicializável a partir de um diretório de trabalho do WinPE.</summary>
public interface IWinPeIsoBuilder
{
    /// <param name="status">Ambiente detectado; precisa estar pronto.</param>
    /// <param name="isoPath">Caminho absoluto de um arquivo <c>.iso</c> ainda inexistente; em caso de falha é removido.</param>
    Task<OperationResult> CreateIsoAsync(
        WinPeEnvironmentStatus status,
        WinPeWorkspace workspace,
        string isoPath,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
