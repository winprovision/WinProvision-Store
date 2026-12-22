using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using WinProvision.Contracts.Auth;
using WinProvision.Contracts.Operations;

namespace WinProvision.Platform.CloudSync;

/// <summary>Manifesto remoto e o <c>sha</c> do blob usado no controle de concorrência (<c>null</c>: ainda não existe).</summary>
public sealed record RemoteManifest(SyncManifest Manifest, string? Sha);

/// <summary>
/// Repositório privado <c>winprovision-data</c> pela API REST do GitHub. Falhas viram resultados tipados:
/// <see cref="OperationErrorCode.NetworkUnavailable"/> é transitória; <see cref="IsConflict"/> indica sha desatualizado.
/// O token só vai ao cabeçalho <c>Authorization</c> e nunca aparece em mensagens.
/// </summary>
public sealed class GitHubSyncRepository(HttpClient http, IGitHubAuthService auth, Uri? apiBase = null)
{
    public const string RepositoryName = "winprovision-data";

    private const string Json = "application/vnd.github+json";
    private const string Raw = "application/vnd.github.raw+json";
    private readonly Uri _api = apiBase ?? new Uri("https://api.github.com/");
    private RepositoryDto? _repository;
    private string? _login;

    public static bool IsConflict(OperationResult result) => result.NativeExitCode is 409 or 422;

    /// <summary>Confere o repositório da conta atual e o cria (privado) se não existir. Devolve <c>owner/nome</c>.</summary>
    public async Task<OperationResult<string>> EnsureRepositoryAsync(CancellationToken cancellationToken = default)
    {
        var profile = await auth.GetProfileAsync(refresh: false, cancellationToken).ConfigureAwait(false);
        if (profile.Value is not { } user)
            return OperationResults.Fail<string>(OperationErrorCode.InvalidArgument, "entre com o GitHub.");

        if (_repository is not null && _login == user.Login)
            return OperationResults.Ok(_repository.FullName!);

        _repository = null;
        var found = await SendJsonAsync(HttpMethod.Get, $"repos/{Uri.EscapeDataString(user.Login)}/{RepositoryName}", null,
            SyncApiJsonContext.Default.RepositoryDto, cancellationToken).ConfigureAwait(false);
        if (found.NativeExitCode == (int)HttpStatusCode.NotFound)
        {
            var body = JsonSerializer.SerializeToUtf8Bytes(
                new CreateRepositoryDto(RepositoryName, Private: true, AutoInit: true, "WinProvision sync"),
                SyncApiJsonContext.Default.CreateRepositoryDto);
            found = await SendJsonAsync(HttpMethod.Post, "user/repos", new ByteArrayContent(body),
                SyncApiJsonContext.Default.RepositoryDto, cancellationToken).ConfigureAwait(false);
        }

        if (found.Value is not { FullName.Length: > 0 } repository)
            return OperationResults.Fail<string>(found.ErrorCode, found.Message ?? "resposta inválida do GitHub.", found.NativeExitCode);

        // Os dados do usuário nunca vão para um repositório público de mesmo nome.
        if (!repository.Private)
            return OperationResults.Fail<string>(OperationErrorCode.InvalidArgument,
                $"o repositório {RepositoryName} é público; torne-o privado para sincronizar.");

        _repository = repository;
        _login = user.Login;
        return OperationResults.Ok(repository.FullName);
    }

    /// <summary>Caminho → sha do blob de tudo que está no repositório.</summary>
    public async Task<OperationResult<IReadOnlyDictionary<string, string>>> ListBlobsAsync(CancellationToken cancellationToken = default)
    {
        var branch = _repository?.DefaultBranch ?? "main";
        var tree = await SendJsonAsync(HttpMethod.Get, $"{Repo}/git/trees/{Uri.EscapeDataString(branch)}?recursive=1", null,
            SyncApiJsonContext.Default.TreeDto, cancellationToken).ConfigureAwait(false);
        return tree.Value?.Tree is { } items
            ? OperationResults.Ok<IReadOnlyDictionary<string, string>>(
                items.Where(i => i.Type == "blob").ToDictionary(i => i.Path, i => i.Sha, StringComparer.Ordinal))
            : OperationResults.Fail<IReadOnlyDictionary<string, string>>(tree.ErrorCode, tree.Message ?? "resposta inválida do GitHub.", tree.NativeExitCode);
    }

    public async Task<OperationResult<RemoteManifest>> GetManifestAsync(CancellationToken cancellationToken = default)
    {
        var file = await SendJsonAsync(HttpMethod.Get, Contents(SyncPaths.Manifest), null,
            SyncApiJsonContext.Default.ContentDto, cancellationToken).ConfigureAwait(false);
        if (file.NativeExitCode == (int)HttpStatusCode.NotFound)
            return OperationResults.Ok(new RemoteManifest(SyncManifest.Empty, null));
        if (file.Value is not { Content: { } content, Sha: { } sha })
            return OperationResults.Fail<RemoteManifest>(file.ErrorCode, file.Message ?? "resposta inválida do GitHub.", file.NativeExitCode);

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(content.ReplaceLineEndings(""));
        }
        catch (FormatException)
        {
            bytes = [];
        }

        return SyncManifest.Parse(bytes) is { } manifest
            ? OperationResults.Ok(new RemoteManifest(manifest, sha))
            : OperationResults.Fail<RemoteManifest>(OperationErrorCode.CatalogError, "o manifesto remoto é inválido ou de uma versão mais nova.");
    }

    public async Task<OperationResult> PutManifestAsync(SyncManifest manifest, string? sha, CancellationToken cancellationToken = default)
    {
        using var source = new MemoryStream(manifest.ToUtf8());
        return await PutAsync(SyncPaths.Manifest, source, sha, cancellationToken).ConfigureAwait(false);
    }

    public async Task<OperationResult> UploadFileAsync(
        string relativePath, string sourcePath, string? existingSha = null, CancellationToken cancellationToken = default)
    {
        if (!SyncPaths.IsValid(relativePath))
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "caminho de sincronização inválido.");

        try
        {
            await using var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 81920, useAsync: true);
            return await PutAsync(relativePath, source, existingSha, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return OperationResult.Fail(OperationErrorCode.Unknown, "não foi possível ler um arquivo local.");
        }
    }

    /// <summary>Baixa para um temporário e só substitui o destino se o SHA-256 conferir.</summary>
    public async Task<OperationResult> DownloadFileAsync(
        string relativePath, string destinationPath, string expectedSha256, CancellationToken cancellationToken = default)
    {
        if (!SyncPaths.IsValid(relativePath))
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "caminho de sincronização inválido.");

        var partial = destinationPath + ".partial";
        var sent = await SendAsync(HttpMethod.Get, Contents(relativePath), null, Raw, cancellationToken).ConfigureAwait(false);
        using var response = sent.Value;
        if (response is null)
            return OperationResult.Fail(sent.ErrorCode, sent.Message!, sent.NativeExitCode);

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
            await using (var target = File.Create(partial))
                await response.Content.CopyToAsync(target, cancellationToken).ConfigureAwait(false);

            var hash = await SyncHashing.FileSha256Async(partial, cancellationToken).ConfigureAwait(false);
            if (!hash.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(partial);
                return OperationResult.Fail(OperationErrorCode.HashMismatch, "um arquivo baixado não confere com o manifesto.");
            }

            File.Move(partial, destinationPath, overwrite: true);
            return OperationResult.Ok();
        }
        catch (HttpRequestException)
        {
            return OperationResult.Fail(OperationErrorCode.NetworkUnavailable, "a conexão caiu durante o download.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return OperationResult.Fail(OperationErrorCode.Unknown, "não foi possível gravar um arquivo local.");
        }
    }

    public async Task<OperationResult> DeleteFileAsync(string relativePath, string existingSha, CancellationToken cancellationToken = default)
    {
        if (!SyncPaths.IsValid(relativePath))
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "caminho de sincronização inválido.");

        var body = JsonSerializer.SerializeToUtf8Bytes(
            new DeleteContentDto($"sync: remove {relativePath}", existingSha), SyncApiJsonContext.Default.DeleteContentDto);
        var sent = await SendAsync(HttpMethod.Delete, Contents(relativePath), new ByteArrayContent(body), Json, cancellationToken)
            .ConfigureAwait(false);
        sent.Value?.Dispose();
        return sent.IsSuccess ? OperationResult.Ok() : OperationResult.Fail(sent.ErrorCode, sent.Message!, sent.NativeExitCode);
    }

    private string Repo => $"repos/{_repository?.FullName ?? throw new InvalidOperationException("chame EnsureRepositoryAsync antes.")}";

    private string Contents(string relativePath) =>
        $"{Repo}/contents/{string.Join('/', relativePath.Split('/').Select(Uri.EscapeDataString))}";

    private async Task<OperationResult> PutAsync(string relativePath, Stream source, string? sha, CancellationToken cancellationToken)
    {
        var sent = await SendAsync(HttpMethod.Put, Contents(relativePath),
            new Base64FileContent($"sync: {relativePath}", sha, source), Json, cancellationToken).ConfigureAwait(false);
        sent.Value?.Dispose();
        return sent.IsSuccess ? OperationResult.Ok() : OperationResult.Fail(sent.ErrorCode, sent.Message!, sent.NativeExitCode);
    }

    private async Task<OperationResult<T>> SendJsonAsync<T>(
        HttpMethod method, string path, HttpContent? content, JsonTypeInfo<T> type, CancellationToken cancellationToken)
    {
        var sent = await SendAsync(method, path, content, Json, cancellationToken).ConfigureAwait(false);
        using var response = sent.Value;
        if (response is null)
            return OperationResults.Fail<T>(sent.ErrorCode, sent.Message!, sent.NativeExitCode);

        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            return await JsonSerializer.DeserializeAsync(stream, type, cancellationToken).ConfigureAwait(false) is { } value
                ? OperationResults.Ok(value)
                : OperationResults.Fail<T>(OperationErrorCode.CatalogError, "resposta vazia do GitHub.");
        }
        catch (JsonException)
        {
            return OperationResults.Fail<T>(OperationErrorCode.CatalogError, "resposta inválida do GitHub.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            return OperationResults.Fail<T>(OperationErrorCode.NetworkUnavailable, "a conexão com o GitHub caiu.");
        }
    }

    /// <summary>Só devolve a resposta em caso de sucesso; quem chama a descarta.</summary>
    private async Task<OperationResult<HttpResponseMessage>> SendAsync(
        HttpMethod method, string path, HttpContent? content, string accept, CancellationToken cancellationToken)
    {
        var token = await auth.GetTokenAsync(cancellationToken).ConfigureAwait(false);
        if (token.Value is null)
        {
            content?.Dispose();
            return OperationResults.Fail<HttpResponseMessage>(OperationErrorCode.InvalidArgument, "entre com o GitHub.");
        }

        using var request = new HttpRequestMessage(method, new Uri(_api, path)) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Value);
        request.Headers.Accept.ParseAdd(accept);
        request.Headers.UserAgent.ParseAdd("WinProvision-CloudSync");
        request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
        try
        {
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
                return OperationResults.Ok(response);

            var status = (int)response.StatusCode;
            var throttled = status is 429 or >= 500
                || (status == 403 && response.Headers.TryGetValues("x-ratelimit-remaining", out var left) && left.FirstOrDefault() == "0");
            response.Dispose();
            if (status == 401)
                await auth.InvalidateAsync(token.Value, cancellationToken).ConfigureAwait(false);

            var (code, message) = status switch
            {
                _ when throttled => (OperationErrorCode.NetworkUnavailable, "o GitHub está indisponível ou limitou os pedidos."),
                401 => (OperationErrorCode.InvalidArgument, "o login do GitHub expirou ou foi revogado; entre novamente."),
                403 => (OperationErrorCode.InvalidArgument, "o login do GitHub não tem permissão; entre novamente."),
                409 or 422 => (OperationErrorCode.CatalogError, "o arquivo remoto mudou durante a sincronização."),
                _ => (OperationErrorCode.CatalogError, $"o GitHub respondeu HTTP {status}."),
            };
            return OperationResults.Fail<HttpResponseMessage>(code, message, status);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException
            || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return OperationResults.Fail<HttpResponseMessage>(OperationErrorCode.NetworkUnavailable, "sem conexão com o GitHub.");
        }
    }

    /// <summary>Corpo do <c>PUT contents</c> com o arquivo em base64 por blocos, sem montá-lo inteiro na memória.</summary>
    private sealed class Base64FileContent(string message, string? sha, Stream source) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            var head = new StringBuilder("{\"message\":\"").Append(JsonEncodedText.Encode(message)).Append('"');
            if (sha is not null)
                head.Append(",\"sha\":\"").Append(JsonEncodedText.Encode(sha)).Append('"');
            await stream.WriteAsync(Encoding.UTF8.GetBytes(head.Append(",\"content\":\"").ToString())).ConfigureAwait(false);

            source.Position = 0;
            using (var transform = new ToBase64Transform())
            {
                var encoder = new CryptoStream(stream, transform, CryptoStreamMode.Write, leaveOpen: true);
                await using (encoder.ConfigureAwait(false))
                    await source.CopyToAsync(encoder).ConfigureAwait(false);
            }

            await stream.WriteAsync("\"}"u8.ToArray()).ConfigureAwait(false);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}

internal sealed record RepositoryDto(
    [property: JsonPropertyName("full_name")] string? FullName,
    [property: JsonPropertyName("private")] bool Private,
    [property: JsonPropertyName("default_branch")] string? DefaultBranch);

internal sealed record CreateRepositoryDto(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("private")] bool Private,
    [property: JsonPropertyName("auto_init")] bool AutoInit,
    [property: JsonPropertyName("description")] string Description);

internal sealed record TreeDto([property: JsonPropertyName("tree")] TreeItemDto[]? Tree);

internal sealed record TreeItemDto(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("sha")] string Sha);

internal sealed record ContentDto(
    [property: JsonPropertyName("content")] string? Content,
    [property: JsonPropertyName("sha")] string? Sha);

internal sealed record DeleteContentDto(
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("sha")] string Sha);

[JsonSerializable(typeof(RepositoryDto))]
[JsonSerializable(typeof(CreateRepositoryDto))]
[JsonSerializable(typeof(TreeDto))]
[JsonSerializable(typeof(ContentDto))]
[JsonSerializable(typeof(DeleteContentDto))]
internal sealed partial class SyncApiJsonContext : JsonSerializerContext
{
}
