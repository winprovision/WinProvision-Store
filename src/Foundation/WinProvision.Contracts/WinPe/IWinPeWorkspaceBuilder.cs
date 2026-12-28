using WinProvision.Contracts.Operations;

namespace WinProvision.Contracts.WinPe;

/// <summary>Diretório de trabalho gerado pelo <c>copype</c>.</summary>
public sealed record WinPeWorkspace(string Root, string MediaPath, string BootWimPath);

/// <summary>Cria o diretório de trabalho do WinPE (amd64) a partir do ambiente ADK instalado.</summary>
public interface IWinPeWorkspaceBuilder
{
    /// <param name="status">Ambiente detectado; precisa estar pronto.</param>
    /// <param name="workDirectory">Caminho absoluto ainda inexistente; em caso de falha é removido.</param>
    Task<OperationResult<WinPeWorkspace>> CreateAsync(
        WinPeEnvironmentStatus status,
        string workDirectory,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
