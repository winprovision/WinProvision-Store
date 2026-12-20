using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using WinProvision.Contracts.Auth;
using WinProvision.Contracts.Operations;

namespace WinProvision.Platform.Tests;

/// <summary>GitHub em memória com um único repositório.</summary>
internal sealed class FakeGitHubRepo : HttpMessageHandler
{
    public bool Exists { get; set; }
    public bool Private { get; set; } = true;
    public bool Offline { get; set; }
    public string? CreateBody { get; private set; }
    public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);
    public List<string> Puts { get; } = [];
    public List<string> Deletes { get; } = [];

    public static string BlobSha(byte[] content) =>
#pragma warning disable CA5350 // o Git identifica blobs por SHA-1
        Convert.ToHexStringLower(SHA1.HashData([.. Encoding.ASCII.GetBytes($"blob {content.Length}\0"), .. content]));
#pragma warning restore CA5350

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (Offline)
            throw new HttpRequestException("offline");

        var path = Uri.UnescapeDataString(request.RequestUri!.AbsolutePath.TrimStart('/'));
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);

        if (path == "user/repos")
        {
            CreateBody = body;
            Exists = true;
            return Json(Repository());
        }

        if (!Exists)
            return new(HttpStatusCode.NotFound);
        if (path == "repos/octo/winprovision-data")
            return Json(Repository());
        if (path.StartsWith("repos/octo/winprovision-data/git/trees/", StringComparison.Ordinal))
        {
            var items = Files.Select(f => (JsonNode)new JsonObject { ["path"] = f.Key, ["type"] = "blob", ["sha"] = BlobSha(f.Value) });
            return Json(new JsonObject { ["tree"] = new JsonArray([.. items]) });
        }

        var file = path["repos/octo/winprovision-data/contents/".Length..];
        var found = Files.TryGetValue(file, out var content);
        if (request.Method == HttpMethod.Get)
        {
            if (!found)
                return new(HttpStatusCode.NotFound);
            return request.Headers.Accept.ToString().Contains("raw", StringComparison.Ordinal)
                ? new(HttpStatusCode.OK) { Content = new ByteArrayContent(content!) }
                : Json(new JsonObject { ["content"] = Convert.ToBase64String(content!), ["sha"] = BlobSha(content!) });
        }

        var sent = JsonNode.Parse(body!)!;
        var sha = sent["sha"]?.GetValue<string>();
        if (sha != (found ? BlobSha(content!) : null))
            return new(HttpStatusCode.Conflict);

        if (request.Method == HttpMethod.Delete)
        {
            Files.Remove(file);
            Deletes.Add(file);
        }
        else
        {
            Files[file] = Convert.FromBase64String(sent["content"]!.GetValue<string>());
            Puts.Add(file);
        }

        return Json(new JsonObject());
    }

    private JsonObject Repository() =>
        new() { ["full_name"] = "octo/winprovision-data", ["private"] = Private, ["default_branch"] = "main" };

    private static HttpResponseMessage Json(JsonNode node) =>
        new(HttpStatusCode.OK) { Content = new StringContent(node.ToJsonString()) };
}

internal sealed class FakeSyncAuth : IGitHubAuthService
{
    public bool SignedIn { get; set; } = true;
    public string Scope { get; set; } = "repo";
    public bool IsConfigured => true;

    public Task<OperationResult<GitHubAuthState>> GetStateAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(OperationResults.Ok(SignedIn ? GitHubAuthState.SignedIn : GitHubAuthState.SignedOut));

    public Task<OperationResult<string>> GetTokenAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(OperationResults.Ok("token"));

    public Task<OperationResult<IReadOnlyList<string>>> GetScopesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(OperationResults.Ok<IReadOnlyList<string>>(Scope.Split(' ')));

    public Task<OperationResult<GitHubUserProfile>> GetProfileAsync(bool refresh = false, CancellationToken cancellationToken = default) =>
        Task.FromResult(OperationResults.Ok(new GitHubUserProfile("octo")));

    public Task<OperationResult<GitHubDeviceCode>> BeginSignInAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<OperationResult<GitHubUserProfile>> CompleteSignInAsync(GitHubDeviceCode code, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<byte[]?> GetAvatarAsync(string url, CancellationToken cancellationToken = default) => Task.FromResult<byte[]?>(null);
    public Task<OperationResult> SignOutAsync(CancellationToken cancellationToken = default) => Task.FromResult(OperationResult.Ok());
    public Task InvalidateAsync(string token, CancellationToken cancellationToken = default) => Task.CompletedTask;
}
