using System.Globalization;
using WinProvision.Platform.Localization;

namespace WinProvision.Gui.Features.WinPe;

/// <summary>Resumo somente leitura de um volume montado em um disco USB candidato.</summary>
public sealed record WinPeVolumeSummary(
    string RootPath,
    string Label,
    long UsedBytes,
    long TotalBytes,
    IReadOnlyList<string> RootEntries,
    bool HasMoreEntries,
    bool IsAccessible)
{
    public string SummaryLine
    {
        get
        {
            var root = RootPath.TrimEnd('\\');
            if (!IsAccessible)
                return string.Format(CultureInfo.InvariantCulture, Localizer.T("{0} (unreadable volume)"), root);

            var labelPart = string.IsNullOrWhiteSpace(Label)
                ? Localizer.T("(no label)")
                : Label;
            var spacePart = TotalBytes > 0
                ? string.Format(
                    CultureInfo.InvariantCulture,
                    Localizer.T("{0} used of {1}"),
                    WinPeSizeFormatter.FormatBytes(UsedBytes),
                    WinPeSizeFormatter.FormatBytes(TotalBytes))
                : Localizer.T("size unavailable");

            string entriesPart;
            if (RootEntries.Count == 0)
            {
                entriesPart = Localizer.T("empty");
            }
            else
            {
                entriesPart = string.Join(", ", RootEntries);
                if (HasMoreEntries)
                    entriesPart += ", ...";
            }

            return $"{root} [{labelPart}] — {spacePart} — {entriesPart}";
        }
    }
}

/// <summary>Inspeciona rótulo, espaço usado e nomes na raiz de um volume montado (somente leitura).</summary>
public interface IWinPeVolumeInspector
{
    Task<WinPeVolumeSummary> InspectAsync(string volumeRoot, CancellationToken cancellationToken = default);
}

/// <summary>Implementação real de <see cref="IWinPeVolumeInspector"/> usando <see cref="DriveInfo"/> e enumeração superficial da raiz.</summary>
public sealed class RealWinPeVolumeInspector : IWinPeVolumeInspector
{
    public const int MaxRootEntries = 6;

    public static RealWinPeVolumeInspector Instance { get; } = new();

    public Task<WinPeVolumeSummary> InspectAsync(string volumeRoot, CancellationToken cancellationToken = default)
    {
        return Task.Run(() => InspectCore(volumeRoot, cancellationToken), cancellationToken);
    }

    private static WinPeVolumeSummary InspectCore(string volumeRoot, CancellationToken cancellationToken)
    {
        var normalized = string.IsNullOrWhiteSpace(volumeRoot)
            ? string.Empty
            : volumeRoot.EndsWith('\\') ? volumeRoot : volumeRoot + "\\";

        if (string.IsNullOrWhiteSpace(normalized))
            return new WinPeVolumeSummary(volumeRoot, string.Empty, 0, 0, [], false, false);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var drive = new DriveInfo(normalized);
            if (!drive.IsReady)
                return new WinPeVolumeSummary(normalized, string.Empty, 0, 0, [], false, false);

            var label = drive.VolumeLabel ?? string.Empty;
            var total = drive.TotalSize;
            var used = Math.Max(0L, total - drive.AvailableFreeSpace);

            var entries = new List<string>(MaxRootEntries);
            var hasMore = false;
            try
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(normalized))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var name = Path.GetFileName(entry);
                    if (string.IsNullOrWhiteSpace(name))
                        continue;

                    if (entries.Count < MaxRootEntries)
                    {
                        entries.Add(name);
                    }
                    else
                    {
                        hasMore = true;
                        break;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Volume acessível para DriveInfo, mas sem permissão de listagem na raiz.
            }

            return new WinPeVolumeSummary(normalized, label, used, total, entries, hasMore, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return new WinPeVolumeSummary(normalized, string.Empty, 0, 0, [], false, false);
        }
    }
}

/// <summary>Formatação legível de tamanhos em bytes usando <see cref="CultureInfo.InvariantCulture"/> (compatível com InvariantGlobalization).</summary>
public static class WinPeSizeFormatter
{
    public static string FormatBytes(long bytes)
    {
        if (bytes < 0)
            return "0 B";

        const double kb = 1024.0;
        const double mb = kb * 1024.0;
        const double gb = mb * 1024.0;
        const double tb = gb * 1024.0;

        if (bytes >= tb)
            return string.Format(CultureInfo.InvariantCulture, "{0:0.00} TB", bytes / tb);
        if (bytes >= gb)
            return string.Format(CultureInfo.InvariantCulture, "{0:0.0} GB", bytes / gb);
        if (bytes >= mb)
            return string.Format(CultureInfo.InvariantCulture, "{0:0.0} MB", bytes / mb);
        if (bytes >= kb)
            return string.Format(CultureInfo.InvariantCulture, "{0:0.0} KB", bytes / kb);

        return string.Format(CultureInfo.InvariantCulture, "{0} B", bytes);
    }
}
