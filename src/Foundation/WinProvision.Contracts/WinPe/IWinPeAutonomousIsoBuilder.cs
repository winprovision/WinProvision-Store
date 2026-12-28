using WinProvision.Contracts.Operations;

namespace WinProvision.Contracts.WinPe;

/// <summary>Parâmetros para geração da imagem ISO da mídia WinPE autônoma via <c>oscdimg.exe</c>.</summary>
public sealed record WinPeAutonomousIsoBuildRequest(
    WinPeEnvironmentStatus Environment,
    string MediaDirectory,
    string OutputIsoPath,
    bool BootWithoutPrompt = false);

/// <summary>Resultado da geração da imagem ISO da mídia WinPE autônoma.</summary>
public sealed record WinPeAutonomousIsoBuildResult(
    string OutputIsoPath,
    long SizeBytes,
    bool BootWithoutPrompt);

/// <summary>
/// Gera a imagem ISO da mídia WinPE autônoma diretamente com <c>oscdimg.exe</c> do Windows ADK
/// a partir de uma pasta de staging válida, sem usar <c>cmd.exe</c> e sem sobrescrever arquivos existentes.
/// </summary>
public interface IWinPeAutonomousIsoBuilder
{
    Task<OperationResult<WinPeAutonomousIsoBuildResult>> BuildAsync(
        WinPeAutonomousIsoBuildRequest request,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
