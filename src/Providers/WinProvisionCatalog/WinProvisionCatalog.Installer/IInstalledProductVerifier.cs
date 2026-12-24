using WinProvision.Contracts.Packages;

namespace WinProvision.Providers.WinProvisionCatalog.Installer;

/// <summary>
/// Verifica se o produto instalado aparece no registro ARP (Add/Remove Programs) do Windows.
/// </summary>
public interface IInstalledProductVerifier
{
    bool IsInstalled(string? productCode, string? upgradeCode, string? displayName, PackageScope scope);
}
