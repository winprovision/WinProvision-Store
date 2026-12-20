using WinProvision.Contracts.Operations;

namespace WinProvision.Providers.Provisioning.Profile;

/// <summary><c>profile.json</c> de um Gist secreto; imagens de um repositório privado (<c>remoteRef</c>).</summary>
public sealed class GitHubProfileSource(string gistId, IProfileGitHubClient client, string? cacheDirectory = null) : IProfileSource, IProfileAssets
{
    private readonly string _cache = cacheDirectory ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinProvision", "Cache", "Profile");

    /// <summary>Aceita <c>gist:ID</c> ou <c>https://gist.github.com/[usuário/]ID</c>.</summary>
    public static bool TryParseGist(string source, out string gistId)
    {
        ArgumentNullException.ThrowIfNull(source);
        gistId = string.Empty;
        if (source.StartsWith("gist:", StringComparison.OrdinalIgnoreCase))
            gistId = source[5..];
        else if (Uri.TryCreate(source, UriKind.Absolute, out var uri)
                 && uri.Scheme == Uri.UriSchemeHttps && uri.Host == "gist.github.com" && uri.UserInfo.Length == 0)
            gistId = uri.AbsolutePath.TrimEnd('/').Split('/')[^1];

        return gistId.Length > 0 && gistId.All(char.IsAsciiLetterOrDigit);
    }

    public async Task<OperationResult<LoadedProfile>> LoadAsync(CancellationToken cancellationToken = default)
    {
        var content = await client.GetGistFileAsync(gistId, LocalProfileSource.FileName, cancellationToken).ConfigureAwait(false);
        if (!content.IsSuccess)
            return OperationResults.Fail<LoadedProfile>(content.ErrorCode, content.Message!);

        var parsed = ProvisioningProfileSerializer.Parse(content.Value!);
        return parsed.IsSuccess
            ? OperationResults.Ok(new LoadedProfile(parsed.Value!, this))
            : OperationResults.Fail<LoadedProfile>(parsed.ErrorCode, parsed.Message!);
    }

    public async Task<OperationResult<string>> GetFileAsync(ProfileFileRef item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!GitHubFileRef.TryParse(item.RemoteRef, out var reference))
            return OperationResults.Fail<string>(OperationErrorCode.InvalidArgument,
                "um perfil remoto precisa de remoteRef (owner/repo/caminho) em cada arquivo.");

        var bytes = await client.GetRepositoryFileAsync(reference, cancellationToken).ConfigureAwait(false);
        if (!bytes.IsSuccess)
            return OperationResults.Fail<string>(bytes.ErrorCode, bytes.Message!);

        try
        {
            Directory.CreateDirectory(_cache);
            var target = Path.Combine(_cache, Guid.NewGuid().ToString("N") + Path.GetExtension(reference.Path));
            await File.WriteAllBytesAsync(target, bytes.Value!, cancellationToken).ConfigureAwait(false);
            return OperationResults.Ok(target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return OperationResults.Fail<string>(OperationErrorCode.Unknown, $"não foi possível gravar a imagem: {ex.Message}");
        }
    }
}
