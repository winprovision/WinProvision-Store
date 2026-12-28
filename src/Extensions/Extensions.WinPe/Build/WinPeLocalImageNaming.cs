using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;

namespace WinProvision.Extensions.WinPe.Build;

/// <summary>
/// Regras de nome e integridade da imagem local aplicadas tanto antes de construir o <c>boot.wim</c>
/// quanto antes de copiar arquivos para a pasta de saída da mídia.
/// </summary>
internal static class WinPeLocalImageNaming
{
    private const string ReservedBootWimName = "boot.wim";

    /// <summary>Valida <see cref="WinPeLocalImageConfig"/> contra o arquivo de origem, sem realizar E/S.</summary>
    internal static OperationResult Validate(WinPeLocalImageConfig config, string sourcePath)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(sourcePath);

        var sourceExtension = Path.GetExtension(sourcePath);

        if (!string.IsNullOrWhiteSpace(config.FileName))
        {
            if (string.Equals(config.FileName, ReservedBootWimName, StringComparison.OrdinalIgnoreCase))
            {
                return OperationResult.Fail(
                    OperationErrorCode.InvalidArgument,
                    $"O nome '{ReservedBootWimName}' é reservado para a imagem de inicialização do WinPE e não pode ser usado em 'image.local.fileName'.");
            }

            var targetExtension = Path.GetExtension(config.FileName);
            if (!string.Equals(targetExtension, sourceExtension, StringComparison.OrdinalIgnoreCase))
            {
                return OperationResult.Fail(
                    OperationErrorCode.InvalidArgument,
                    $"A extensão de 'image.local.fileName' ('{config.FileName}') deve ser igual à da imagem de origem ('{sourceExtension}').");
            }
        }

        if (string.Equals(sourceExtension, ".swm", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(config.ExpectedSha256))
        {
            return OperationResult.Fail(
                OperationErrorCode.InvalidArgument,
                "A validação 'image.local.expectedSha256' não é suportada para imagem dividida (.swm).");
        }

        return OperationResult.Ok();
    }
}
