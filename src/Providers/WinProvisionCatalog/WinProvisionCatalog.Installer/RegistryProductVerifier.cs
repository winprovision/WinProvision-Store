using Microsoft.Win32;
using WinProvision.Contracts.Packages;
using WinProvision.Core.Storage;

namespace WinProvision.Providers.WinProvisionCatalog.Installer;

/// <summary>
/// Implementação real de <see cref="IInstalledProductVerifier"/> que consulta
/// <c>SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall</c> (incluindo visão 32-bit / <c>WOW6432Node</c>)
/// em <c>HKLM</c> (para <c>machine</c>) e/ou <c>HKCU</c> (para <c>user</c>).
/// </summary>
public sealed class RegistryProductVerifier(IRegistryService? registryService = null) : IInstalledProductVerifier
{
    private const string UninstallSubKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    private static readonly (RegistryHive Hive, RegistryView View)[] MachineRoots =
    [
        (RegistryHive.LocalMachine, RegistryView.Registry64),
        (RegistryHive.LocalMachine, RegistryView.Registry32)
    ];

    private static readonly (RegistryHive Hive, RegistryView View)[] UserRoots =
    [
        (RegistryHive.CurrentUser, RegistryView.Registry64),
        (RegistryHive.CurrentUser, RegistryView.Registry32)
    ];

    private static readonly (RegistryHive Hive, RegistryView View)[] AllRoots =
    [
        .. MachineRoots,
        .. UserRoots
    ];

    private readonly IRegistryService _registry = registryService ?? new WindowsRegistryService();

    public bool IsInstalled(string? productCode, string? upgradeCode, string? displayName, PackageScope scope)
    {
        var expectedProductCode = NormalizeOptional(productCode);
        var expectedUpgradeCode = NormalizeOptional(upgradeCode);
        var expectedDisplayName = NormalizeOptional(displayName);

        if (expectedProductCode is null && expectedUpgradeCode is null && expectedDisplayName is null)
            return true;

        var roots = scope switch
        {
            PackageScope.Machine => MachineRoots,
            PackageScope.User => UserRoots,
            _ => AllRoots
        };

        foreach (var (hive, view) in roots)
        {
            IReadOnlyList<string> subKeys;
            try
            {
                subKeys = _registry.GetSubKeyNames(hive, UninstallSubKey, view);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                continue;
            }

            foreach (var subKeyName in subKeys)
            {
                if (expectedProductCode is not null)
                {
                    if (string.Equals(subKeyName.Trim(), expectedProductCode, StringComparison.OrdinalIgnoreCase))
                        return true;

                    continue;
                }

                var entryPath = $"{UninstallSubKey}\\{subKeyName}";
                try
                {
                    if (expectedUpgradeCode is not null)
                    {
                        var bundleUpgradeCode = _registry.GetString(hive, entryPath, "BundleUpgradeCode", view);
                        var directUpgradeCode = _registry.GetString(hive, entryPath, "UpgradeCode", view);
                        if (ContainsToken(bundleUpgradeCode, expectedUpgradeCode)
                            || ContainsToken(directUpgradeCode, expectedUpgradeCode))
                        {
                            return true;
                        }
                    }

                    if (expectedDisplayName is not null)
                    {
                        var entryDisplayName = _registry.GetString(hive, entryPath, "DisplayName", view);
                        if (entryDisplayName is not null
                            && string.Equals(entryDisplayName.Trim(), expectedDisplayName, StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    // Ignora chaves ilegíveis.
                }
            }
        }

        return false;
    }

    private static bool ContainsToken(string? rawValue, string expected)
    {
        if (string.IsNullOrWhiteSpace(rawValue))
            return false;

        return rawValue.Contains(expected, StringComparison.OrdinalIgnoreCase);
    }

    private static string? NormalizeOptional(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }
}
