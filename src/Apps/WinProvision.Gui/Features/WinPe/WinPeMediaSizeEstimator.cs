using WinProvision.Contracts.WinPe;

namespace WinProvision.Gui.Features.WinPe;

/// <summary>Arquivos que entram na mídia; caminho vazio não entra.</summary>
public sealed record WinPeMediaSizeInputs(
    string KitsRoot,
    IReadOnlyList<string> OptionalComponents,
    bool PortugueseLanguagePack,
    bool InjectDrivers,
    string? LocalImageFile,
    string? DriversFolder,
    string? PackagesFolder,
    string? OemFolder,
    string? AppFolder,
    long? OfficialImageBytes = null);

/// <summary>
/// Estimativa do tamanho da mídia antes de gerar, pela soma dos arquivos reais: <c>winpe.wim</c>, a pasta <c>Media</c>
/// e os <c>.cab</c> escolhidos no ADK, mais o que o usuário apontou. A imagem baixada no WinPE não entra.
/// </summary>
public static class WinPeMediaSizeEstimator
{
    public static long? Estimate(WinPeMediaSizeInputs inputs, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(inputs.KitsRoot))
            return null;

        var winPe = Path.Combine(inputs.KitsRoot, "Assessment and Deployment Kit", "Windows Preinstallation Environment", "amd64");
        var wim = Path.Combine(winPe, "en-us", "winpe.wim");
        if (!File.Exists(wim))
            return null;

        var total = FileSize(wim) + FolderSize(Path.Combine(winPe, "Media"), cancellationToken);
        var components = Path.Combine(winPe, "WinPE_OCs");
        if (inputs.PortugueseLanguagePack)
            total += FileSize(Path.Combine(components, "pt-br", "lp.cab"));
        foreach (var id in inputs.OptionalComponents)
        {
            total += FileSize(Path.Combine(components, id + ".cab"));
            total += FileSize(Path.Combine(components, "en-us", $"{id}_en-us.cab"));
            if (inputs.PortugueseLanguagePack)
                total += FileSize(Path.Combine(components, "pt-br", $"{id}_pt-br.cab"));
        }

        var drivers = FolderSize(inputs.DriversFolder, cancellationToken);
        // Injetados no boot.wim, os drivers ocupam espaço duas vezes.
        total += inputs.InjectDrivers ? drivers * 2 : drivers;
        total += ImageSize(inputs.LocalImageFile)
            + (inputs.OfficialImageBytes is { } official && official > 0 ? official : 0)
            + FolderSize(inputs.PackagesFolder, cancellationToken)
            + FolderSize(inputs.OemFolder, cancellationToken)
            + FolderSize(inputs.AppFolder, cancellationToken);
        return total;
    }

    /// <summary>Uma imagem <c>.swm</c> leva junto as partes <c>nome2.swm</c>, <c>nome3.swm</c>…, como o gerador.</summary>
    private static long ImageSize(string? path)
    {
        var total = FileSize(path);
        if (total == 0 || !path!.Trim().EndsWith(".swm", StringComparison.OrdinalIgnoreCase))
            return total;

        var first = path.Trim();
        var folder = Path.GetDirectoryName(first);
        var name = Path.GetFileNameWithoutExtension(first);
        for (var part = 2; !string.IsNullOrEmpty(folder); part++)
        {
            var size = FileSize(Path.Combine(folder, $"{name}{part}.swm"));
            if (size == 0)
                break;
            total += size;
        }

        return total;
    }

    private static long FileSize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return 0;

        try
        {
            var file = new FileInfo(path.Trim());
            return file.Exists ? file.Length : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return 0;
        }
    }

    private static long FolderSize(string? path, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path))
            return 0;

        try
        {
            var folder = new DirectoryInfo(path.Trim());
            // Um caminho pela metade (como "C:\") não pode varrer o disco inteiro.
            if (!folder.Exists || folder.Parent is null)
                return 0;

            long total = 0;
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
            };
            foreach (var file in folder.EnumerateFiles("*", options))
            {
                cancellationToken.ThrowIfCancellationRequested();
                total += file.Length;
            }

            return total;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return 0;
        }
    }
}
