using WinProvision.Contracts.Operations;

namespace WinProvision.Contracts.WinPe;

/// <summary>Coloca na mídia o que o <c>pe.cmd</c> procura: o answer file e a imagem do Windows.</summary>
public interface IWinPeMediaStager
{
    /// <param name="imagePath">ESD já conferido; é copiado para <c>media\sources\install.esd</c>.</param>
    /// <param name="answerFile">Conteúdo do <c>autounattend.xml</c>, gravado na raiz da mídia.</param>
    Task<OperationResult> StageAsync(
        WinPeWorkspace workspace,
        string imagePath,
        ReadOnlyMemory<byte> answerFile,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
