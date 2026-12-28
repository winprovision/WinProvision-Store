using WinProvision.Contracts.Download;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Updates;
using WinProvision.Core.Tools;

namespace WinProvision.Platform.AutoUpdate;

/// <summary>
/// Baixa o MSI do release mais recente, com o SHA-256 publicado, para levar numa mídia de instalação. O arquivo fica em
/// <paramref name="directory"/> e só é baixado de novo quando a versão ou o hash muda.
/// </summary>
public sealed class ReleaseInstallerSource(IReleaseFeed feed, IDownloadService downloads, string directory) : IAppInstallerSource
{
    // As versões 1.x não têm a CLI que o primeiro logon usa.
    private static readonly Version Minimum = new(2, 0);

    public async Task<OperationResult<string>> GetAsync(IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var fetched = await feed.FetchLatestAsync(etag: null, cancellationToken).ConfigureAwait(false);
        if (!fetched.IsSuccess || fetched.Value?.Release is not { } release)
            return Fail(fetched.IsSuccess ? OperationErrorCode.CatalogError : fetched.ErrorCode, fetched.Message ?? "consulta de release indisponível.");
        if (!Version.TryParse(release.Version, out var version) || version < Minimum)
            return Fail(OperationErrorCode.NotSupported, $"o release {release.Version} não serve para a mídia: é preciso a versão 2.0 ou mais nova.");
        if (release.Sha256 is not { } sha256)
            return Fail(OperationErrorCode.HashMismatch, $"o release {release.Version} não publicou o SHA-256 do instalador.");

        try
        {
            Directory.CreateDirectory(directory);
            var target = Path.Combine(directory, $"WinProvision.Store-{version}-x64.msi");
            if (File.Exists(target)
                && string.Equals(await FileHashing.Sha256FileAsync(target, cancellationToken).ConfigureAwait(false), sha256, StringComparison.OrdinalIgnoreCase))
                return OperationResults.Ok(target);

            var downloaded = await downloads.DownloadAsync(
                new DownloadRequest(release.DownloadUrl, target, sha256, release.SizeBytes), progress, cancellationToken).ConfigureAwait(false);
            return downloaded.IsSuccess ? OperationResults.Ok(target) : Fail(downloaded.ErrorCode, downloaded.Message ?? "falha ao baixar o instalador.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Fail(OperationErrorCode.Unknown, $"não foi possível guardar o instalador: {ex.Message}");
        }
    }

    private static OperationResult<string> Fail(OperationErrorCode code, string message) => OperationResults.Fail<string>(code, message);
}
