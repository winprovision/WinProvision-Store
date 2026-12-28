using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;

namespace WinProvision.Extensions.WinPe.Build;

/// <summary>Confere os arquivos que vão para a pasta <c>WinProvision</c> da mídia antes de copiar qualquer coisa.</summary>
internal static class WinPeBootstrapFiles
{
    public static OperationResult Validate(IReadOnlyList<WinPeBootstrapFile>? files, IWinPeBuildFileSystem fileSystem)
    {
        foreach (var file in files ?? [])
        {
            var parts = (file.RelativePath ?? string.Empty).Split('/', '\\');
            if (parts.Any(part => string.IsNullOrWhiteSpace(part) || part is "." or ".." || part.Contains(':', StringComparison.Ordinal))
                || file.RelativePath!.Equals(WinPeAutonomousConfig.DefaultFileName, StringComparison.OrdinalIgnoreCase)
                || file.RelativePath.Equals(WinPeManifest.DefaultFileName, StringComparison.OrdinalIgnoreCase))
                return OperationResult.Fail(OperationErrorCode.InvalidArgument, $"Destino inválido na pasta WinProvision da mídia: '{file.RelativePath}'.");

            if (string.IsNullOrWhiteSpace(file.SourcePath)
                || !Path.IsPathFullyQualified(file.SourcePath)
                || !fileSystem.FileExists(file.SourcePath))
                return OperationResult.Fail(OperationErrorCode.PackageNotFound, $"Arquivo do WinProvision para a mídia não encontrado: '{file.SourcePath}'.");

            if (fileSystem.IsReparsePoint(file.SourcePath))
                return OperationResult.Fail(OperationErrorCode.InvalidArgument, $"O arquivo '{file.SourcePath}' é um link simbólico (reparse point) e foi recusado por segurança.");
        }

        return OperationResult.Ok();
    }
}
