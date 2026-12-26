namespace WinProvision.Contracts.WinPe;

/// <summary>
/// Versão exigida e identificadores de pacote para o ambiente Windows ADK / WinPE, definidos em um único lugar.
/// </summary>
public static class WinPeRequiredVersions
{
    /// <summary>
    /// Linha 10.1.26100.x (Windows 10/11 x64). A 10.1.26100.9457 é a versão indicada pela Microsoft sem patch adicional.
    /// Fonte: https://learn.microsoft.com/en-us/windows-hardware/get-started/adk-servicing
    /// </summary>
    public const string AdkAndWinPeVersion = "10.1.26100.9457";

    /// <summary>Identificador do Windows ADK no WinGet.</summary>
    public const string AdkWinGetPackageId = "Microsoft.WindowsADK";

    /// <summary>Identificador do complemento Windows PE no WinGet.</summary>
    public const string WinPeAddonWinGetPackageId = "Microsoft.WindowsADK.WinPEAddon";

    /// <summary>
    /// Argumentos passados ao instalador do ADK via <c>--override</c> para instalar somente Deployment Tools sem reiniciar.
    /// </summary>
    public const string AdkDeploymentToolsOverride = "/quiet /norestart /features OptionId.DeploymentTools";
}
