namespace WinProvision.Contracts.WinPe;

public enum WinPeComponentKind
{
    DeploymentTools = 0,
    WinPeAddon = 1,
    Oscdimg = 2,
}

public enum WinPeEnvironmentHealth
{
    Ready = 0,
    Missing = 1,
    Partial = 2,
    VersionMismatch = 3,
    Outdated = 4,
    UnsupportedLine = 5,
}

/// <summary>Estado de um componente individual do ambiente ADK/WinPE.</summary>
public sealed record WinPeComponentStatus(
    WinPeComponentKind Kind,
    bool IsInstalled,
    string? Path = null,
    string? Version = null,
    string? Detail = null);

/// <summary>Resultado consolidado da detecção do Windows ADK, complemento WinPE e oscdimg.</summary>
public sealed record WinPeEnvironmentStatus(
    WinPeEnvironmentHealth Health,
    string? KitsRoot,
    WinPeComponentStatus DeploymentTools,
    WinPeComponentStatus WinPeAddon,
    WinPeComponentStatus Oscdimg,
    string RequiredVersion,
    string? Message = null)
{
    public bool IsReady => Health == WinPeEnvironmentHealth.Ready;
}
