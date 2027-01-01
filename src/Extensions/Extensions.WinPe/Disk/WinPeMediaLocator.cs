using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Provisioning;
using WinProvision.Contracts.WinPe;

namespace WinProvision.Extensions.WinPe.Disk;

/// <summary>Resultado da descoberta da mídia que contém <c>WinProvision\WinPE\winpe-config.json</c>.</summary>
public sealed record WinPeLocatedMedia(string RootPath, string ConfigPath, WinPeAutonomousConfig Config);

/// <summary>
/// Localiza a mídia WinPE a partir de <c>WinProvision\WinPE\winpe-config.json</c> e do <c>mediaId</c>.
/// Necessário porque <c>PEBootRamdiskSourceDrive</c> vem vazio em boot por ISO.
/// </summary>
public static class WinPeMediaLocator
{
    public const string ConfigRelativePath = ProvisioningMediaLayout.WinPeConfigRelativePath;

    /// <summary>
    /// Encontra exatamente uma mídia contendo <c>WinProvision\WinPE\winpe-config.json</c> com o <paramref name="expectedMediaId"/>.
    /// Zero ou mais de uma correspondência abortam.
    /// </summary>
    public static OperationResult<WinPeLocatedMedia> LocateByMediaId(
        IEnumerable<string> volumeRoots,
        Guid expectedMediaId,
        Func<string, string?> readFileText)
    {
        ArgumentNullException.ThrowIfNull(volumeRoots);
        ArgumentNullException.ThrowIfNull(readFileText);

        if (expectedMediaId == Guid.Empty)
        {
            return OperationResults.Fail<WinPeLocatedMedia>(
                OperationErrorCode.InvalidArgument,
                "O identificador da mídia (mediaId) esperado não pode ser vazio.");
        }

        var matches = new List<WinPeLocatedMedia>();
        var visitedRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawRoot in volumeRoots)
        {
            var root = WinPeDiskSelector.NormalizeVolumeRoot(rawRoot);
            if (root is null
                || root.Equals("X:\\", StringComparison.OrdinalIgnoreCase)
                || !visitedRoots.Add(root))
            {
                continue;
            }

            var configPath = Path.Combine(root, ConfigRelativePath);
            var json = readFileText(configPath);
            if (json is null)
                continue;

            var parsed = WinPeConfigSerializer.DeserializeConfig(json);
            if (!parsed.IsSuccess || parsed.Value is null)
                continue;

            if (parsed.Value.MediaId == expectedMediaId)
                matches.Add(new WinPeLocatedMedia(root, configPath, parsed.Value));
        }

        if (matches.Count == 0)
        {
            return OperationResults.Fail<WinPeLocatedMedia>(
                OperationErrorCode.PackageNotFound,
                $"Nenhuma mídia WinPE encontrada com mediaId '{expectedMediaId}'.");
        }

        if (matches.Count > 1)
        {
            var roots = string.Join(", ", matches.Select(m => m.RootPath));
            return OperationResults.Fail<WinPeLocatedMedia>(
                OperationErrorCode.InvalidArgument,
                $"Mais de uma mídia encontrada com o mesmo mediaId '{expectedMediaId}': {roots}.");
        }

        return OperationResults.Ok(matches[0]);
    }
}
