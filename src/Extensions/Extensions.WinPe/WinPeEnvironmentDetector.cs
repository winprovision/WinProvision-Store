using Microsoft.Win32;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Storage;

namespace WinProvision.Extensions.WinPe;

/// <summary>
/// Detecta Windows ADK (Deployment Tools), complemento Windows PE (conferindo <c>winpe.wim</c>) e <c>oscdimg.exe</c>.
/// A presença de <c>KitsRoot10</c> no registro não basta, pois o Windows SDK também grava essa chave.
/// </summary>
public sealed class WinPeEnvironmentDetector : IWinPeEnvironmentDetector
{
    public const string InstalledRootsKey = @"SOFTWARE\WOW6432Node\Microsoft\Windows Kits\Installed Roots";
    public const string KitsRootValueName = "KitsRoot10";

    private readonly IRegistryService _registry;
    private readonly IWinPeFileSystem _fileSystem;
    private readonly string _requiredVersion;

    public WinPeEnvironmentDetector(
        IRegistryService registry,
        IWinPeFileSystem? fileSystem = null,
        string requiredVersion = WinPeRequiredVersions.AdkAndWinPeVersion)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _fileSystem = fileSystem ?? new WindowsWinPeFileSystem();
        _requiredVersion = string.IsNullOrWhiteSpace(requiredVersion)
            ? throw new ArgumentException("Versão exigida é obrigatória.", nameof(requiredVersion))
            : requiredVersion.Trim();
    }

    public Task<WinPeEnvironmentStatus> DetectAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var kitsRoot = _registry.GetString(RegistryHive.LocalMachine, InstalledRootsKey, KitsRootValueName, RegistryView.Registry32);
        if (string.IsNullOrWhiteSpace(kitsRoot))
            kitsRoot = _registry.GetString(RegistryHive.LocalMachine, InstalledRootsKey, KitsRootValueName, RegistryView.Default);

        if (string.IsNullOrWhiteSpace(kitsRoot))
        {
            return Task.FromResult(BuildMissingStatus(null, "Windows ADK não encontrado (chave KitsRoot10 ausente)."));
        }

        var root = kitsRoot.Trim();
        var dismPath = Path.Combine(root, "Assessment and Deployment Kit", "Deployment Tools", "amd64", "DISM", "dism.exe");
        var oscdimgPath = Path.Combine(root, "Assessment and Deployment Kit", "Deployment Tools", "amd64", "Oscdimg", "oscdimg.exe");
        var copypePath = Path.Combine(root, "Assessment and Deployment Kit", "Windows Preinstallation Environment", "copype.cmd");
        var makeWinPeMediaPath = Path.Combine(root, "Assessment and Deployment Kit", "Windows Preinstallation Environment", "MakeWinPEMedia.cmd");
        var winpeWimPath = Path.Combine(root, "Assessment and Deployment Kit", "Windows Preinstallation Environment", "amd64", "en-us", "winpe.wim");

        var hasDism = _fileSystem.FileExists(dismPath);
        var hasOscdimg = _fileSystem.FileExists(oscdimgPath);
        var hasWinPe = _fileSystem.FileExists(copypePath)
                       && _fileSystem.FileExists(makeWinPeMediaPath)
                       && _fileSystem.FileExists(winpeWimPath);

        var dismVersion = hasDism ? NormalizeVersion(_fileSystem.GetFileVersion(dismPath)) : null;
        var oscdimgVersion = hasOscdimg ? NormalizeVersion(_fileSystem.GetFileVersion(oscdimgPath)) : null;
        var winpeVersion = hasWinPe ? NormalizeVersion(_fileSystem.GetFileVersion(winpeWimPath)) : null;

        var deploymentTools = new WinPeComponentStatus(
            WinPeComponentKind.DeploymentTools,
            hasDism,
            hasDism ? dismPath : null,
            dismVersion,
            hasDism ? null : "dism.exe não encontrado em Deployment Tools.");

        var winPeAddon = new WinPeComponentStatus(
            WinPeComponentKind.WinPeAddon,
            hasWinPe,
            hasWinPe ? winpeWimPath : null,
            winpeVersion,
            hasWinPe ? null : "Complemento WinPE incompleto (copype.cmd, MakeWinPEMedia.cmd ou winpe.wim ausente).");

        var oscdimg = new WinPeComponentStatus(
            WinPeComponentKind.Oscdimg,
            hasOscdimg,
            hasOscdimg ? oscdimgPath : null,
            oscdimgVersion,
            hasOscdimg ? null : "oscdimg.exe não encontrado.");

        if (!hasDism && !hasWinPe && !hasOscdimg)
            return Task.FromResult(BuildMissingStatus(root, "KitsRoot10 encontrado, mas nenhum componente do Windows ADK/WinPE está presente (possível instalação apenas do Windows SDK)."));

        if (!hasDism || !hasWinPe || !hasOscdimg)
            return Task.FromResult(new WinPeEnvironmentStatus(
                WinPeEnvironmentHealth.Partial,
                root,
                deploymentTools,
                winPeAddon,
                oscdimg,
                _requiredVersion,
                "Instalação parcial do Windows ADK / complemento WinPE."));

        if (!AreVersionsEqual(dismVersion, winpeVersion))
        {
            return Task.FromResult(new WinPeEnvironmentStatus(
                WinPeEnvironmentHealth.VersionMismatch,
                root,
                deploymentTools,
                winPeAddon,
                oscdimg,
                _requiredVersion,
                $"Versão divergente entre ADK ({dismVersion ?? "desconhecida"}) e complemento WinPE ({winpeVersion ?? "desconhecida"})."));
        }

        if (IsOlderThanRequired(dismVersion, _requiredVersion) || IsOlderThanRequired(winpeVersion, _requiredVersion))
        {
            return Task.FromResult(new WinPeEnvironmentStatus(
                WinPeEnvironmentHealth.Outdated,
                root,
                deploymentTools,
                winPeAddon,
                oscdimg,
                _requiredVersion,
                $"Versão instalada ({dismVersion ?? winpeVersion ?? "desconhecida"}) é inferior à exigida ({_requiredVersion})."));
        }

        return Task.FromResult(new WinPeEnvironmentStatus(
            WinPeEnvironmentHealth.Ready,
            root,
            deploymentTools,
            winPeAddon,
            oscdimg,
            _requiredVersion));
    }

    private WinPeEnvironmentStatus BuildMissingStatus(string? kitsRoot, string message) =>
        new(
            WinPeEnvironmentHealth.Missing,
            kitsRoot,
            new WinPeComponentStatus(WinPeComponentKind.DeploymentTools, false, Detail: "ADK ausente."),
            new WinPeComponentStatus(WinPeComponentKind.WinPeAddon, false, Detail: "Complemento WinPE ausente."),
            new WinPeComponentStatus(WinPeComponentKind.Oscdimg, false, Detail: "oscdimg.exe ausente."),
            _requiredVersion,
            message);

    internal static string? NormalizeVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var trimmed = raw.Trim();
        var space = trimmed.IndexOf(' ');
        if (space > 0)
            trimmed = trimmed[..space];

        return Version.TryParse(trimmed, out var parsed)
            ? parsed.ToString()
            : trimmed;
    }

    private static bool AreVersionsEqual(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
            return false;

        if (Version.TryParse(left, out var vLeft) && Version.TryParse(right, out var vRight))
            return vLeft == vRight;

        return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsOlderThanRequired(string? current, string required)
    {
        if (string.IsNullOrWhiteSpace(current))
            return true;

        if (Version.TryParse(current, out var vCurrent) && Version.TryParse(required, out var vRequired))
            return vCurrent < vRequired;

        return !string.Equals(current, required, StringComparison.OrdinalIgnoreCase);
    }
}
