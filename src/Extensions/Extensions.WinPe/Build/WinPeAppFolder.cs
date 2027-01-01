using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Provisioning;

namespace WinProvision.Extensions.WinPe.Build;

/// <summary>A pasta <c>WinProvision\App\</c> levada na mídia precisa do instalador que o primeiro logon usa.</summary>
internal static class WinPeAppFolder
{
    public static OperationResult RequireInstaller(string directory, IWinPeBuildFileSystem fileSystem)
    {
        // A cópia não segue atalho de pasta: a mídia sairia com a App vazia.
        if (fileSystem.IsReparsePoint(Path.TrimEndingDirectorySeparator(directory)))
        {
            return OperationResult.Fail(
                OperationErrorCode.InvalidArgument,
                $"A pasta App '{directory}' é um link ou junção, que não é copiado para a mídia. Indique a pasta de destino; a mídia não foi gerada.");
        }

        return fileSystem.EnumerateFiles(directory, recursive: false)
            .Any(file => ProvisioningMediaLayout.IsInstallerFileName(file) && !fileSystem.IsReparsePoint(file))
            ? OperationResult.Ok()
            : OperationResult.Fail(
                OperationErrorCode.PackageNotFound,
                $"A pasta App '{directory}' não tem o instalador {ProvisioningMediaLayout.InstallerSearchPattern}. Sem ele o WinProvision não é instalado no Windows novo; a mídia não foi gerada.");
    }
}
