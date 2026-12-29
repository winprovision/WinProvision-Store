using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Provisioning;

namespace WinProvision.Extensions.OfflinePackage;

public sealed record AppFolderExportRequest(
    string OutputDirectory,
    string MsiPath,
    string? OnlineBundlePath = null,
    string? OfflineZipPath = null,
    string? OfficeXmlPath = null,
    IReadOnlyList<OfflineSkipped>? Skipped = null);

public sealed record AppFolderExportResult(
    string AppDirectory,
    string MsiPath,
    string? CollectionPath,
    string? OfficeXmlPath,
    IReadOnlyList<OfflineSkipped> Skipped);

/// <summary>
/// Monta a pasta <c>WinProvision\App\</c> pronta para a mídia de instalação (MSI + coleção online ou ZIP offline +
/// <c>office.xml</c> opcional), usando os caminhos canônicos de <see cref="ProvisioningMediaLayout"/>.
/// </summary>
public static class AppFolderExporter
{
    public static OperationResult<AppFolderExportResult> Export(AppFolderExportRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.OutputDirectory))
            return OperationResults.Fail<AppFolderExportResult>(OperationErrorCode.InvalidArgument, "Informe a pasta de destino.");

        if (string.IsNullOrWhiteSpace(request.MsiPath) || !File.Exists(request.MsiPath))
            return OperationResults.Fail<AppFolderExportResult>(OperationErrorCode.InvalidArgument, $"Instalador MSI não encontrado: '{request.MsiPath}'.");

        var hasOnline = !string.IsNullOrWhiteSpace(request.OnlineBundlePath);
        var hasOffline = !string.IsNullOrWhiteSpace(request.OfflineZipPath);
        if (hasOnline == hasOffline)
            return OperationResults.Fail<AppFolderExportResult>(OperationErrorCode.InvalidArgument, "Informe exatamente uma coleção: online (.ubundle) ou offline (.zip).");

        var sourceCollection = hasOffline ? request.OfflineZipPath! : request.OnlineBundlePath!;
        if (!File.Exists(sourceCollection))
            return OperationResults.Fail<AppFolderExportResult>(OperationErrorCode.InvalidArgument, $"Coleção não encontrada: '{sourceCollection}'.");

        if (!string.IsNullOrWhiteSpace(request.OfficeXmlPath) && !File.Exists(request.OfficeXmlPath))
            return OperationResults.Fail<AppFolderExportResult>(OperationErrorCode.InvalidArgument, $"Arquivo do Office não encontrado: '{request.OfficeXmlPath}'.");

        var appDirectory = ResolveAppDirectory(request.OutputDirectory);
        try
        {
            Directory.CreateDirectory(appDirectory);

            var destMsi = Path.Combine(appDirectory, Path.GetFileName(request.MsiPath));
            var destCollectionName = hasOffline
                ? ProvisioningMediaLayout.OfflineCollectionFileName
                : ProvisioningMediaLayout.OnlineCollectionFileName;
            var otherCollectionName = hasOffline
                ? ProvisioningMediaLayout.OnlineCollectionFileName
                : ProvisioningMediaLayout.OfflineCollectionFileName;
            var destCollection = Path.Combine(appDirectory, destCollectionName);
            var otherCollection = Path.Combine(appDirectory, otherCollectionName);
            var officeDestination = Path.Combine(appDirectory, ProvisioningMediaLayout.OfficeXmlFileName);

            // Copia primeiro para não apagar nada antes de garantir que os novos arquivos foram gravados.
            CopyIfDifferent(request.MsiPath, destMsi);
            CopyIfDifferent(sourceCollection, destCollection);

            string? destOffice = null;
            if (!string.IsNullOrWhiteSpace(request.OfficeXmlPath))
            {
                CopyIfDifferent(request.OfficeXmlPath, officeDestination);
                destOffice = officeDestination;
            }
            else
            {
                DeleteIfExists(officeDestination);
            }

            DeleteIfExists(otherCollection);
            RemovePreviousExportedMsis(appDirectory, destMsi);

            return OperationResults.Ok(new AppFolderExportResult(
                appDirectory,
                destMsi,
                destCollection,
                destOffice,
                request.Skipped ?? []));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return OperationResults.Fail<AppFolderExportResult>(OperationErrorCode.Unknown, $"Não foi possível montar '{appDirectory}': {ex.Message}");
        }
    }

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path))
            File.Delete(path);
    }

    private static void RemovePreviousExportedMsis(string appDirectory, string keepMsiPath)
    {
        var keepFull = Path.GetFullPath(keepMsiPath);
        foreach (var file in Directory.EnumerateFiles(appDirectory, "WinProvision.Store-*.msi"))
        {
            if (!string.Equals(Path.GetFullPath(file), keepFull, StringComparison.OrdinalIgnoreCase))
                File.Delete(file);
        }
    }

    public static string ResolveAppDirectory(string outputDirectory)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirectory));
        var suffix = Path.DirectorySeparatorChar + ProvisioningMediaLayout.AppRelativeFolder;
        return full.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
            ? full
            : Path.Combine(full, ProvisioningMediaLayout.AppRelativeFolder);
    }

    private static void CopyIfDifferent(string source, string destination)
    {
        var fullSource = Path.GetFullPath(source);
        var fullDestination = Path.GetFullPath(destination);
        if (string.Equals(fullSource, fullDestination, StringComparison.OrdinalIgnoreCase))
            return;

        File.Copy(fullSource, fullDestination, overwrite: true);
    }
}
