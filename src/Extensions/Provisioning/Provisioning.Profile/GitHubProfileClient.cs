using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using WinProvision.Contracts.Auth;
using WinProvision.Contracts.Operations;

namespace WinProvision.Providers.Provisioning.Profile;

/// <summary>O pouco da API do GitHub que um perfil remoto usa.</summary>
public interface IProfileGitHubClient
{
    Task<OperationResult<string>> GetGistFileAsync(string gistId, string fileName, CancellationToken cancellationToken = default);

    Task<OperationResult<byte[]>> GetRepositoryFileAsync(GitHubFileRef file, CancellationToken cancellationToken = default);
}

/// <summary>
/// Usa o login OAuth existente. O token vai só no cabeçalho <c>Authorization</c> de <c>api.github.com</c> e nunca
/// entra em mensagens. Ler repositório privado exige que o login tenha o escopo <c>repo</c>.
/// </summary>
public sealed class GitHubProfileClient(HttpClient http, IGitHubAuthService auth) : IProfileGitHubClient
{
    private const int MaxBytes = 50 * 1024 * 1024;
    private static readonly Uri Api = new("https://api.github.com/");

    public async Task<OperationResult<string>> GetGistFileAsync(string gistId, string fileName, CancellationToken cancellationToken = default)
    {
        var body = await GetAsync($"gists/{Uri.EscapeDataString(gistId)}", "application/vnd.github+json", cancellationToken).ConfigureAwait(false);
        if (!body.IsSuccess)
            return OperationResults.Fail<string>(body.ErrorCode, body.Message!);

        try
        {
            var gist = JsonSerializer.Deserialize(body.Value!, ProfileGitHubJsonContext.Default.ProfileGist);
            if (gist?.Files is null || !gist.Files.TryGetValue(fileName, out var file) || file.Content is null)
                return OperationResults.Fail<string>(OperationErrorCode.InvalidArgument, $"o Gist não tem o arquivo '{fileName}'.");
            return file.Truncated
                ? OperationResults.Fail<string>(OperationErrorCode.InvalidArgument, $"'{fileName}' é grande demais para um Gist.")
                : OperationResults.Ok(file.Content);
        }
        catch (JsonException)
        {
            return OperationResults.Fail<string>(OperationErrorCode.CatalogError, "resposta inválida do GitHub.");
        }
    }

    public Task<OperationResult<byte[]>> GetRepositoryFileAsync(GitHubFileRef file, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        var path = string.Join('/', file.Path.Split('/', '\\').Select(Uri.EscapeDataString));
        var query = file.Ref is null ? string.Empty : $"?ref={Uri.EscapeDataString(file.Ref)}";
        return GetAsync($"repos/{Uri.EscapeDataString(file.Owner)}/{Uri.EscapeDataString(file.Repository)}/contents/{path}{query}",
            "application/vnd.github.raw+json", cancellationToken);
    }

    private async Task<OperationResult<byte[]>> GetAsync(string path, string accept, CancellationToken cancellationToken)
    {
        var token = await auth.GetTokenAsync(cancellationToken).ConfigureAwait(false);
        if (!token.IsSuccess || string.IsNullOrEmpty(token.Value))
            return OperationResults.Fail<byte[]>(OperationErrorCode.InvalidArgument,
                "entre no GitHub primeiro (winprovision backup gist login).");

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(Api, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Value);
        request.Headers.Accept.ParseAdd(accept);
        request.Headers.UserAgent.ParseAdd("WinProvision-Profile");
        request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return OperationResults.Fail<byte[]>(OperationErrorCode.NetworkUnavailable, response.StatusCode == HttpStatusCode.NotFound
                    ? "não encontrado no GitHub, ou o login não tem permissão (repositório privado exige o escopo 'repo'; quem entrou antes precisa sair e entrar de novo)."
                    : $"o GitHub respondeu HTTP {(int)response.StatusCode}.");

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > MaxBytes)
                    return OperationResults.Fail<byte[]>(OperationErrorCode.InvalidArgument, "arquivo grande demais.");
                buffer.Write(chunk, 0, read);
            }

            return OperationResults.Ok(buffer.ToArray());
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            return OperationResults.Fail<byte[]>(OperationErrorCode.NetworkUnavailable, "falha ao falar com o GitHub.");
        }
    }
}

internal sealed record ProfileGist(Dictionary<string, ProfileGistFile>? Files);

internal sealed record ProfileGistFile(string? Content, bool Truncated);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ProfileGist))]
internal sealed partial class ProfileGitHubJsonContext : JsonSerializerContext
{
}
