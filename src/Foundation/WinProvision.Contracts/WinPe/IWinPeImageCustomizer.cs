using WinProvision.Contracts.Operations;

namespace WinProvision.Contracts.WinPe;

/// <summary>Injeta o script de implantação no <c>boot.wim</c> de um diretório de trabalho.</summary>
public interface IWinPeImageCustomizer
{
    /// <param name="status">Ambiente detectado; precisa estar pronto.</param>
    /// <param name="peScript">Conteúdo do <c>pe.cmd</c>, executado no boot logo após o <c>wpeinit</c>.</param>
    /// <remarks>Em falha ou cancelamento as alterações são descartadas e o <c>boot.wim</c> fica como estava.</remarks>
    Task<OperationResult> CustomizeAsync(
        WinPeEnvironmentStatus status,
        WinPeWorkspace workspace,
        ReadOnlyMemory<byte> peScript,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
