using Microsoft.Win32;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Storage;

namespace WinProvision.Extensions.WinPe;

/// <summary>
/// Detecta Windows ADK (Deployment Tools), complemento Windows PE (conferindo <c>winpe.wim</c>) e <c>oscdimg.exe</c>.
/// As versões vêm das entradas <c>Uninstall\*</c> (<c>DisplayVersion</c>), pois <c>winpe.wim</c> não possui
/// <c>FileVersionInfo</c> e <c>dism.exe</c> usa numeração <c>10.0.x</c> em vez de <c>10.1.x</c>.
/// Os arquivos no disco provam apenas presença.
/// </summary>
public sealed class WinPeEnvironmentDetector : IWinPeEnvironmentDetector
{
    public const string InstalledRootsKey = @"SOFTWARE\WOW6432Node\Microsoft\Windows Kits\Installed Roots";
    public const string KitsRootValueName = "KitsRoot10";
    public const string UninstallKey64 = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    public const string UninstallKey32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";

    private const string AdkSetupFileName = "adksetup.exe";
    private const string WinPeSetupFileName = "adkwinpesetup.exe";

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

        var (adkVersion, winPeVersion) = ReadInstalledVersions();

        var deploymentTools = new WinPeComponentStatus(
            WinPeComponentKind.DeploymentTools,
            hasDism,
            hasDism ? dismPath : null,
            hasDism ? adkVersion : null,
            hasDism ? null : "dism.exe não encontrado em Deployment Tools.");

        var winPeAddon = new WinPeComponentStatus(
            WinPeComponentKind.WinPeAddon,
            hasWinPe,
            hasWinPe ? winpeWimPath : null,
            hasWinPe ? winPeVersion : null,
            hasWinPe ? null : "Complemento WinPE incompleto (copype.cmd, MakeWinPEMedia.cmd ou winpe.wim ausente).");

        var oscdimg = new WinPeComponentStatus(
            WinPeComponentKind.Oscdimg,
            hasOscdimg,
            hasOscdimg ? oscdimgPath : null,
            hasOscdimg ? adkVersion : null,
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

        if (!AreVersionsEqual(adkVersion, winPeVersion))
        {
            return Task.FromResult(new WinPeEnvironmentStatus(
                WinPeEnvironmentHealth.VersionMismatch,
                root,
                deploymentTools,
                winPeAddon,
                oscdimg,
                _requiredVersion,
                $"Versão divergente entre ADK ({adkVersion ?? "desconhecida"}) e complemento WinPE ({winPeVersion ?? "desconhecida"})."));
        }

        if (Version.TryParse(adkVersion, out var currentParsed) && Version.TryParse(_requiredVersion, out var requiredParsed))
        {
            if (currentParsed.Major != requiredParsed.Major
                || currentParsed.Minor != requiredParsed.Minor
                || currentParsed.Build != requiredParsed.Build)
            {
                var line = $"{requiredParsed.Major}.{requiredParsed.Minor}.{requiredParsed.Build}";
                return Task.FromResult(new WinPeEnvironmentStatus(
                    WinPeEnvironmentHealth.UnsupportedLine,
                    root,
                    deploymentTools,
                    winPeAddon,
                    oscdimg,
                    _requiredVersion,
                    $"Versão instalada ({adkVersion}) está fora da linha suportada ({line}.*)."));
            }

            if (currentParsed.Revision < requiredParsed.Revision)
            {
                return Task.FromResult(new WinPeEnvironmentStatus(
                    WinPeEnvironmentHealth.Outdated,
                    root,
                    deploymentTools,
                    winPeAddon,
                    oscdimg,
                    _requiredVersion,
                    $"Versão instalada ({adkVersion}) é inferior à exigida ({_requiredVersion})."));
            }

            return Task.FromResult(new WinPeEnvironmentStatus(
                WinPeEnvironmentHealth.Ready,
                root,
                deploymentTools,
                winPeAddon,
                oscdimg,
                _requiredVersion));
        }

        return Task.FromResult(new WinPeEnvironmentStatus(
            WinPeEnvironmentHealth.VersionMismatch,
            root,
            deploymentTools,
            winPeAddon,
            oscdimg,
            _requiredVersion,
            $"Versão instalada ({adkVersion ?? "desconhecida"}) não pôde ser comparada com a exigida ({_requiredVersion})."));
    }

    private (string? AdkVersion, string? WinPeVersion) ReadInstalledVersions()
    {
        string? adkVersion = null;
        string? winPeVersion = null;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        (string Key, RegistryView View)[] sources =
        [
            (UninstallKey64, RegistryView.Registry64),
            (UninstallKey32, RegistryView.Registry32),
        ];

        foreach (var (uninstallKey, view) in sources)
        {
            foreach (var subKeyName in _registry.GetSubKeyNames(RegistryHive.LocalMachine, uninstallKey, view))
            {
                if (!seen.Add($"{uninstallKey}\\{subKeyName}"))
                    continue;

                var fullKey = $@"{uninstallKey}\{subKeyName}";
                // O DisplayName é traduzido conforme o idioma do Windows; o executável do bundle não.
                var setupFile = Path.GetFileName(
                    _registry.GetString(RegistryHive.LocalMachine, fullKey, "BundleCachePath", view));
                var isWinPe = string.Equals(setupFile, WinPeSetupFileName, StringComparison.OrdinalIgnoreCase);
                if (!isWinPe && !string.Equals(setupFile, AdkSetupFileName, StringComparison.OrdinalIgnoreCase))
                    continue;

                var version = NormalizeVersion(_registry.GetString(RegistryHive.LocalMachine, fullKey, "DisplayVersion", view));
                if (string.IsNullOrWhiteSpace(version))
                    continue;

                if (isWinPe)
                    winPeVersion ??= version;
                else
                    adkVersion ??= version;

                if (adkVersion is not null && winPeVersion is not null)
                    return (adkVersion, winPeVersion);
            }
        }

        return (adkVersion, winPeVersion);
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

    internal static bool IsSatisfiedByVersion(string? current, string required)
    {
        if (string.IsNullOrWhiteSpace(current))
            return false;

        if (!Version.TryParse(current, out var vCurrent) || !Version.TryParse(required, out var vRequired))
            return false;

        return vCurrent.Major == vRequired.Major
               && vCurrent.Minor == vRequired.Minor
               && vCurrent.Build == vRequired.Build
               && vCurrent.Revision >= vRequired.Revision;
    }

    private static bool AreVersionsEqual(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
            return false;

        if (Version.TryParse(left, out var vLeft) && Version.TryParse(right, out var vRight))
            return vLeft == vRight;

        return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }
}
