using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Provisioning;

namespace WinProvision.Extensions.OfflinePackage;

public sealed record AppFolderExportRequest(
    string OutputDirectory,
    string MsiPath,
    string? OnlineBundlePath = null,
    string? OfflineZipPath = null,
    string? OfficeXmlPath = null,
    IReadOnlyList<OfflineSkipped>? Skipped = null,
    string? ProfilePath = null,
    IReadOnlyList<string>? ProfileImages = null,
    string? SecondOfficeXmlPath = null);

public sealed record AppFolderExportResult(
    string AppDirectory,
    string MsiPath,
    string? CollectionPath,
    string? OfficeXmlPath,
    IReadOnlyList<OfflineSkipped> Skipped,
    string? ProfilePath = null);

/// <summary>
/// Monta a pasta <c>WinProvision\App\</c> pronta para a mídia de instalação (MSI + coleção online ou ZIP offline +
/// <c>office.xml</c> e <c>profile.json</c> com as imagens dele, opcionais), usando os caminhos canônicos de <see cref="ProvisioningMediaLayout"/>.
/// </summary>
public static class AppFolderExporter
{
    public static OperationResult<AppFolderExportResult> Export(AppFolderExportRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.OutputDirectory))
            return OperationResults.Fail<AppFolderExportResult>(OperationErrorCode.InvalidArgument, "Informe a pasta de destino.");

        if (string.IsNullOrWhiteSpace(request.MsiPath) || !File.Exists(request.MsiPath))
            return OperationResults.Fail<AppFolderExportResult>(OperationErrorCode.InvalidArgument, $"Instalador MSI não encontrado: '{request.MsiPath}'.");

        // Com outro nome o primeiro logon não o acharia, e a mídia seria recusada.
        if (!ProvisioningMediaLayout.IsInstallerFileName(request.MsiPath))
        {
            return OperationResults.Fail<AppFolderExportResult>(OperationErrorCode.InvalidArgument,
                $"O instalador precisa ter o nome {ProvisioningMediaLayout.InstallerSearchPattern}: '{Path.GetFileName(request.MsiPath)}' não seria reconhecido.");
        }

        var hasOnline = !string.IsNullOrWhiteSpace(request.OnlineBundlePath);
        var hasOffline = !string.IsNullOrWhiteSpace(request.OfflineZipPath);
        var hasProfile = !string.IsNullOrWhiteSpace(request.ProfilePath);
        var hasOffice = !string.IsNullOrWhiteSpace(request.OfficeXmlPath);
        if ((hasOnline && hasOffline) || (!hasOnline && !hasOffline && !hasProfile && !hasOffice))
            return OperationResults.Fail<AppFolderExportResult>(OperationErrorCode.InvalidArgument, "Informe uma coleção, online (.ubundle) ou offline (.zip), um perfil ou um office.xml.");

        var profileImages = request.ProfileImages ?? [];
        // As imagens são gravadas no mesmo caminho dentro da pasta App: nada pode sair dela.
        if (profileImages.FirstOrDefault(image => Path.IsPathRooted(image) || image.Split('/', '\\').Contains("..")) is { } outside)
            return OperationResults.Fail<AppFolderExportResult>(OperationErrorCode.InvalidArgument, $"Caminho de imagem inválido no perfil: '{outside}'.");
        var profileFolder = hasProfile ? Path.GetDirectoryName(Path.GetFullPath(request.ProfilePath!))! : "";
        if (hasProfile && profileImages.Select(image => Path.GetFullPath(image, profileFolder)).Prepend(request.ProfilePath!)
                .FirstOrDefault(file => !File.Exists(file)) is { } missing)
        {
            return OperationResults.Fail<AppFolderExportResult>(OperationErrorCode.InvalidArgument, $"Arquivo do perfil não encontrado: '{missing}'.");
        }

        var sourceCollection = hasOffline ? request.OfflineZipPath : hasOnline ? request.OnlineBundlePath : null;
        if (sourceCollection is not null && !File.Exists(sourceCollection))
            return OperationResults.Fail<AppFolderExportResult>(OperationErrorCode.InvalidArgument, $"Coleção não encontrada: '{sourceCollection}'.");

        if (!string.IsNullOrWhiteSpace(request.OfficeXmlPath) && !File.Exists(request.OfficeXmlPath))
            return OperationResults.Fail<AppFolderExportResult>(OperationErrorCode.InvalidArgument, $"Arquivo do Office não encontrado: '{request.OfficeXmlPath}'.");

        if (!string.IsNullOrWhiteSpace(request.SecondOfficeXmlPath) && (!hasOffice || !File.Exists(request.SecondOfficeXmlPath)))
            return OperationResults.Fail<AppFolderExportResult>(OperationErrorCode.InvalidArgument, $"Segundo arquivo do Office inválido: '{request.SecondOfficeXmlPath}'.");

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
            CopyIfDifferent(request.MsiPath, destMsi, cancellationToken);
            if (sourceCollection is not null)
                CopyIfDifferent(sourceCollection, destCollection, cancellationToken);

            var profileDestination = Path.Combine(appDirectory, ProvisioningMediaLayout.ProfileFileName);
            if (hasProfile)
            {
                CopyIfDifferent(request.ProfilePath!, profileDestination, cancellationToken);
                foreach (var image in profileImages)
                {
                    var destination = Path.GetFullPath(image, appDirectory);
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    CopyIfDifferent(Path.GetFullPath(image, profileFolder), destination, cancellationToken);
                }
            }
            else
            {
                DeleteIfExists(profileDestination);
            }

            string? destOffice = null;
            if (!string.IsNullOrWhiteSpace(request.OfficeXmlPath))
            {
                CopyIfDifferent(request.OfficeXmlPath, officeDestination, cancellationToken);
                destOffice = officeDestination;
            }
            else
            {
                DeleteIfExists(officeDestination);
            }

            var secondOffice = Path.Combine(appDirectory, ProvisioningMediaLayout.SecondOfficeXmlFileName);
            if (!string.IsNullOrWhiteSpace(request.SecondOfficeXmlPath))
                CopyIfDifferent(request.SecondOfficeXmlPath, secondOffice, cancellationToken);
            else
                DeleteIfExists(secondOffice);

            DeleteIfExists(otherCollection);
            if (sourceCollection is null)
                DeleteIfExists(destCollection);
            RemovePreviousExportedMsis(appDirectory, destMsi);

            return OperationResults.Ok(new AppFolderExportResult(
                appDirectory,
                destMsi,
                sourceCollection is null ? null : destCollection,
                destOffice,
                request.Skipped ?? [],
                hasProfile ? profileDestination : null));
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
        foreach (var file in Directory.EnumerateFiles(appDirectory, ProvisioningMediaLayout.InstallerSearchPattern))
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

    private static void CopyIfDifferent(string source, string destination, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fullSource = Path.GetFullPath(source);
        var fullDestination = Path.GetFullPath(destination);
        if (string.Equals(fullSource, fullDestination, StringComparison.OrdinalIgnoreCase))
            return;

        // Somente leitura (o que veio de um DVD) impediria sobrescrever agora ou na próxima exportação.
        if (File.Exists(fullDestination))
            File.SetAttributes(fullDestination, FileAttributes.Normal);
        if (cancellationToken.CanBeCanceled)
        {
            // Em blocos: o ZIP offline tem gigabytes e o File.Copy não pode ser interrompido.
            using var input = File.OpenRead(fullSource);
            using var output = File.Create(fullDestination);
            var buffer = new byte[1024 * 1024];
            int read;
            while ((read = input.Read(buffer)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                output.Write(buffer, 0, read);
            }
        }
        else
        {
            File.Copy(fullSource, fullDestination, overwrite: true);
        }

        File.SetAttributes(fullDestination, FileAttributes.Normal);
    }
}
