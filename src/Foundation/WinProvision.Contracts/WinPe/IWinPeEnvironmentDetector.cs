namespace WinProvision.Contracts.WinPe;

/// <summary>Detecta a instalação do Windows ADK, complemento WinPE e oscdimg na máquina.</summary>
public interface IWinPeEnvironmentDetector
{
    Task<WinPeEnvironmentStatus> DetectAsync(CancellationToken cancellationToken = default);
}
