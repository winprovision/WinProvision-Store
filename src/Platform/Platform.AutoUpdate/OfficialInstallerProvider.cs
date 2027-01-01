using WinProvision.Contracts.Download;
using WinProvision.Contracts.Operations;
using WinProvision.Core.Tools;

namespace WinProvision.Platform.AutoUpdate;

/// <summary>
/// Baixa o MSI da release oficial de uma versão do WinProvision, para a mídia de instalação. O SHA-256 publicado na
/// própria release é obrigatório. A URL configurável de autoatualização não vale aqui: só o repositório oficial.
/// </summary>
public sealed class OfficialInstallerProvider(HttpClient http, IDownloadService downloads, Version version, string directory)
{
    private const string TagsUrl = "https://api.github.com/repos/winprovision/WinProvision-Store/releases/tags/v";

    /// <summary>
    /// Até esta versão, o MSI publicado não tem os comandos <c>collection</c> nem lê perfil <c>schemaVersion 3</c>: o
    /// Windows novo não aplicaria a pasta App e nada avisaria na geração. Para essas versões não há download.
    /// </summary>
    private static readonly Version LastReleaseWithoutProvisioning = new(2, 0, 0);

    public async Task<OperationResult<string>> GetAsync(IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await DownloadAsync(progress, cancellationToken).ConfigureAwait(false);
        }
        // O tempo esgotado do HttpClient chega como cancelamento sem ninguém ter cancelado.
        catch (Exception ex) when (ex is HttpRequestException or IOException
            || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return OperationResults.Fail<string>(OperationErrorCode.NetworkUnavailable,
                $"falha de rede ao obter o instalador: {ex.Message}");
        }
    }

    private async Task<OperationResult<string>> DownloadAsync(IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        // Três partes: 2.0.0.0 é maior que 2.0.0 para o tipo Version, e ToString(3) lança numa versão de duas.
        var release3 = new Version(version.Major, version.Minor, Math.Max(version.Build, 0));
        var wanted = release3.ToString();
        if (release3 <= LastReleaseWithoutProvisioning)
            return OperationResults.Fail<string>(OperationErrorCode.NotSupported,
                $"a release {wanted} não aplica a pasta App no Windows novo.");

        var fetched = await new GitHubReleaseFeed(http, new Uri(TagsUrl + wanted))
            .FetchLatestAsync(null, cancellationToken).ConfigureAwait(false);
        if (!fetched.IsSuccess || fetched.Value?.Release is not { } release)
            return OperationResults.Fail<string>(fetched.ErrorCode, fetched.Message ?? "release sem dados.");

        if (release.Sha256 is null)
            return OperationResults.Fail<string>(OperationErrorCode.HashMismatch, "a release não publica o SHA-256 do instalador.");

        var destination = Path.Combine(directory, $"WinProvision.Store-{wanted}-x64.msi");
        try
        {
            if (File.Exists(destination) && string.Equals(
                    await FileHashing.Sha256FileAsync(destination, cancellationToken).ConfigureAwait(false),
                    release.Sha256, StringComparison.OrdinalIgnoreCase))
                return OperationResults.Ok(destination);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Sem ler a cópia anterior, baixa de novo.
        }

        var downloaded = await downloads.DownloadAsync(
            new DownloadRequest(release.DownloadUrl, destination, release.Sha256, release.SizeBytes),
            progress, cancellationToken).ConfigureAwait(false);
        return downloaded.IsSuccess
            ? OperationResults.Ok(destination)
            : OperationResults.Fail<string>(downloaded.ErrorCode, downloaded.Message ?? "o download do instalador falhou.");
    }
}
