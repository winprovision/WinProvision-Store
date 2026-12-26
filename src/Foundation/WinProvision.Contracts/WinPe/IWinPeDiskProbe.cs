using WinProvision.Contracts.Operations;

namespace WinProvision.Contracts.WinPe;

/// <summary>Sonda discos físicos, volumes montados e informações de boot/firmware no WinPE.</summary>
public interface IWinPeDiskProbe
{
    Task<OperationResult<WinPeDiskProbeSnapshot>> ProbeAsync(CancellationToken cancellationToken = default);
}
