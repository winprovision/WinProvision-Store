// Adaptado de UniGetUI.PackageEngine.Managers.WinInstaller.Internal.ArpEntries — Copyright (c) 2025 Martí Climent — MIT License.
// Origem: https://github.com/Devolutions/UniGetUI. Ver THIRD-PARTY-NOTICES.md (BLOCO-429).
using Microsoft.Win32;
using WinProvision.Core.Diagnostics;

namespace WinProvision.Providers.InstallerPackages.Interop;

public sealed record ArpEntry(
    string Key,
    bool PerMachine,
    string? DisplayName,
    string? DisplayVersion,
    string? Publisher,
    string? UninstallString,
    string? QuietUninstallString,
    bool WindowsInstaller,
    bool Hidden,
    IReadOnlyList<string> BundleUpgradeCodes,
    string? InstallLocation = null);

public static class ArpEntries
{
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    private static readonly (RegistryHive Hive, RegistryView View)[] Roots =
    [
        (RegistryHive.LocalMachine, RegistryView.Registry64),
        (RegistryHive.LocalMachine, RegistryView.Registry32),
        (RegistryHive.CurrentUser, RegistryView.Registry64),
        (RegistryHive.CurrentUser, RegistryView.Registry32),
    ];

    public static IReadOnlyList<ArpEntry> Read()
    {
        var entries = new List<ArpEntry>();
        var seen = new HashSet<(bool, string)>();
        foreach (var (hive, view) in Roots)
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var uninstall = root.OpenSubKey(UninstallKey);
                if (uninstall is null)
                    continue;
                foreach (string name in uninstall.GetSubKeyNames())
                {
                    bool perMachine = hive == RegistryHive.LocalMachine;
                    if (!perMachine && !seen.Add((perMachine, name)))
                        continue;
                    using var key = uninstall.OpenSubKey(name);
                    if (key is null)
                        continue;
                    bool windowsInstaller = key.GetValue("WindowsInstaller") is int installer && installer != 0;
                    if (windowsInstaller && InstallerDetails.ParseGuid(name) is { } productCode)
                    {
                        if (MsiDatabase.ProductInfo(productCode, "AssignmentType") is not { } assignment)
                            continue;
                        perMachine = assignment == "1";
                    }
                    entries.Add(new ArpEntry(name, perMachine,
                        Text(key, "DisplayName"), Text(key, "DisplayVersion"), Text(key, "Publisher"),
                        Text(key, "UninstallString"), Text(key, "QuietUninstallString"),
                        windowsInstaller,
                        (key.GetValue("SystemComponent") is int system && system != 0) || Text(key, "ParentKeyName") is not null,
                        key.GetValue("BundleUpgradeCode") switch
                        {
                            string[] codes => codes.Select(InstallerDetails.ParseGuid).OfType<string>().ToArray(),
                            string code when InstallerDetails.ParseGuid(code) is { } guid => [guid],
                            _ => [],
                        },
                        Text(key, "InstallLocation")));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                AppLog.Warn($"Não foi possível ler os programas instalados de {hive} ({view}): {ex.Message}");
            }
        }
        return entries;
    }

    private static string? Text(RegistryKey key, string name) =>
        key.GetValue(name) is string value && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;
}
