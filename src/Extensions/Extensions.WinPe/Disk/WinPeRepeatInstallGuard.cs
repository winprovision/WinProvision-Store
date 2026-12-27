using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;

namespace WinProvision.Extensions.WinPe.Disk;

/// <summary>
/// Verifica e cria o marcador de instalação (<c>Windows\Panther\winprovision-media-stamp.json</c>)
/// para impedir reinstalação repetida pela mesma mídia.
/// </summary>
public static class WinPeRepeatInstallGuard
{
    public static WinPeMediaStamp CreateStamp(
        Guid mediaId,
        WinPeDiskInfo osDisk,
        DateTimeOffset installedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(osDisk);
        if (mediaId == Guid.Empty)
            throw new ArgumentException("O identificador da mídia (mediaId) não pode ser vazio.", nameof(mediaId));

        return new WinPeMediaStamp
        {
            SchemaVersion = WinPeMediaStamp.CurrentSchemaVersion,
            MediaId = mediaId,
            InstalledAtUtc = installedAtUtc.UtcDateTime.ToString("O"),
            DiskNumber = osDisk.DiskNumber,
            DiskSerialNumber = osDisk.SerialNumber,
        };
    }

    /// <summary>
    /// Verifica nos volumes de <paramref name="targetDisk"/> se já existe marcador com o mesmo <paramref name="currentMediaId"/>.
    /// Em marcador corrompido ou com <c>mediaId</c> igual, bloqueia para evitar apagar uma instalação já concluída.
    /// </summary>
    public static OperationResult<WinPeRepeatInstallCheckResult> CheckDisk(
        WinPeDiskInfo targetDisk,
        Guid currentMediaId,
        bool blockRepeatInstall,
        Func<string, string?> readFileText)
    {
        ArgumentNullException.ThrowIfNull(targetDisk);
        ArgumentNullException.ThrowIfNull(readFileText);

        if (!blockRepeatInstall)
            return OperationResults.Ok(new WinPeRepeatInstallCheckResult(IsBlocked: false));

        if (currentMediaId == Guid.Empty)
        {
            return OperationResults.Fail<WinPeRepeatInstallCheckResult>(
                OperationErrorCode.InvalidArgument,
                "O identificador da mídia (mediaId) atual não pode ser vazio.");
        }

        var visitedRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawRoot in targetDisk.VolumeRoots)
        {
            var root = WinPeDiskSelector.NormalizeVolumeRoot(rawRoot);
            if (root is null
                || root.Equals("X:\\", StringComparison.OrdinalIgnoreCase)
                || !visitedRoots.Add(root))
            {
                continue;
            }

            var stampPath = Path.Combine(root, WinPeMediaStamp.DefaultRelativePath);
            var content = readFileText(stampPath);
            if (content is null)
                continue;

            var parsed = WinPeConfigSerializer.DeserializeMediaStamp(content);
            if (!parsed.IsSuccess || parsed.Value is null)
            {
                return OperationResults.Ok(new WinPeRepeatInstallCheckResult(
                    IsBlocked: true,
                    MatchedStampPath: stampPath,
                    ExistingStamp: null,
                    Reason: $"Marcador de instalação corrompido em '{stampPath}': {parsed.Message}"));
            }

            if (parsed.Value.SchemaVersion != WinPeMediaStamp.CurrentSchemaVersion)
            {
                return OperationResults.Ok(new WinPeRepeatInstallCheckResult(
                    IsBlocked: true,
                    MatchedStampPath: stampPath,
                    ExistingStamp: parsed.Value,
                    Reason: $"Versão desconhecida de marcador ({parsed.Value.SchemaVersion}) em '{stampPath}'."));
            }

            if (parsed.Value.MediaId == currentMediaId)
            {
                return OperationResults.Ok(new WinPeRepeatInstallCheckResult(
                    IsBlocked: true,
                    MatchedStampPath: stampPath,
                    ExistingStamp: parsed.Value,
                    Reason: $"O disco {targetDisk.DiskNumber} já foi instalado por esta mídia em {FormatInstalledAt(parsed.Value.InstalledAtUtc)}."));
            }
        }

        return OperationResults.Ok(new WinPeRepeatInstallCheckResult(IsBlocked: false));
    }

    /// <summary>Data e hora locais, como a pessoa lê.</summary>
    public static string FormatInstalledAt(string installedAtUtc) =>
        DateTimeOffset.TryParse(installedAtUtc, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var installedAt)
            ? installedAt.ToLocalTime().ToString("dd/MM/yyyy 'às' HH:mm", System.Globalization.CultureInfo.InvariantCulture)
            : installedAtUtc;
}
