using System.Security.Cryptography;
using WinProvision.Contracts.Operations;

namespace WinProvision.Providers.Provisioning.Profile;

/// <summary>Obtém e confere uma imagem do perfil (tamanho e <c>sha256</c>) antes de qualquer alteração.</summary>
internal static class ImageFiles
{
    private const long MaxImageBytes = 50 * 1024 * 1024;

    public static async Task<OperationResult<(string Path, string Hash, string Name)>> ReadAsync(
        WallpaperItem item, IProfileAssets assets, CancellationToken cancellationToken)
    {
        try
        {
            var file = await assets.GetFileAsync(item, cancellationToken).ConfigureAwait(false);
            if (!file.IsSuccess || file.Value is null)
                return Fail(file.ErrorCode, file.Message!);

            var name = ProvisioningProfileValidator.TargetName(item);
            if (new FileInfo(file.Value).Length > MaxImageBytes)
                return Fail(OperationErrorCode.InvalidArgument, $"imagem '{name}' grande demais.");

            string hash;
            await using (var stream = File.OpenRead(file.Value))
                hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
            return item.Sha256 is { } expected && !expected.Equals(hash, StringComparison.OrdinalIgnoreCase)
                ? Fail(OperationErrorCode.HashMismatch, $"imagem '{name}' não confere com o sha256 do perfil.")
                : OperationResults.Ok((file.Value, hash, name));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Fail(OperationErrorCode.Unknown, $"não foi possível ler as imagens: {ex.Message}");
        }

        static OperationResult<(string, string, string)> Fail(OperationErrorCode code, string message) =>
            OperationResults.Fail<(string, string, string)>(code, message);
    }
}
