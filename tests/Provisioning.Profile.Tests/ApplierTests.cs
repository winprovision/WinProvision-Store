using System.Net;
using WinProvision.Contracts.Auth;
using WinProvision.Contracts.Operations;
using WinProvision.Providers.Provisioning.Profile;
using Xunit;

namespace Provisioning.Profile.Tests;

public sealed class ApplierTests
{
    [Fact]
    public void LockPolicyIsReversibleAndDoesNothingWhenAbsent()
    {
        var registry = new FakeRegistry();
        var policy = new WallpaperLockPolicy(registry);

        Assert.True(policy.Apply(false).IsSuccess);
        Assert.Equal(0, registry.Writes);
        policy.Apply(true);
        Assert.Equal(1, registry.Get(WallpaperLockPolicy.SubKey, WallpaperLockPolicy.ValueName));
        policy.Apply(false);
        Assert.Null(registry.Get(WallpaperLockPolicy.SubKey, WallpaperLockPolicy.ValueName));
    }

    [Fact]
    public void ThemeWritesOnlyDeclaredValues()
    {
        var registry = new FakeRegistry();
        var desktop = new FakeDesktop();

        var result = new ThemeApplier(registry, desktop).Apply(new() { AppsMode = ThemeMode.Dark, AccentColorHex = "#112233" });

        Assert.True(result.IsSuccess);
        Assert.Equal(0, registry.Get(ThemeApplier.PersonalizeKey, "AppsUseLightTheme"));
        Assert.Null(registry.Get(ThemeApplier.PersonalizeKey, "SystemUsesLightTheme"));
        Assert.Null(registry.Get(ThemeApplier.PersonalizeKey, "EnableTransparency"));
        Assert.Equal(unchecked((int)0xFF332211), registry.Get(ThemeApplier.AccentKey, "AccentColorMenu"));
        Assert.Equal(unchecked((int)0xC4112233), registry.Get(ThemeApplier.DwmKey, "ColorizationColor"));
        Assert.Equal(["theme"], desktop.Calls);
    }

    [Theory]
    [InlineData(WallpaperMode.Single, "single:")]
    [InlineData(WallpaperMode.Slideshow, "slideshow:")]
    public async Task WallpaperCopiesImagesBeforeApplying(WallpaperMode mode, string expected)
    {
        using var source = new TempFolder();
        using var target = new TempFolder();
        source.Write("img/a.jpg", "a");
        source.Write("profile.json", $$"""{"schemaVersion":2,"appearance":{"wallpaper":{"mode":"{{mode}}","items":[{"relativePath":"img/a.jpg"}]} } }""");
        var loaded = (await new LocalProfileSource(source.Path).LoadAsync()).Value!;
        var desktop = new FakeDesktop();

        var result = await new WallpaperApplier(new FakeRegistry(), desktop, target.Path).ApplyAsync(loaded.Profile.Appearance.Wallpaper!, loaded.Assets);

        Assert.True(result.IsSuccess, result.Message);
        Assert.StartsWith(expected + target.Path, Assert.Single(desktop.Calls));
        Assert.Single(Directory.GetFiles(target.Path, "*.jpg", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task WallpaperRejectsHashMismatchWithoutTouchingAnything()
    {
        using var source = new TempFolder();
        source.Write("a.jpg", "a");
        var file = source.Write("p.json", $$"""{"schemaVersion":2,"appearance":{"wallpaper":{"mode":"Single","items":[{"relativePath":"a.jpg","sha256":"{{new string('0', 64)}}"} ]} } }""");
        var loaded = (await new LocalProfileSource(file).LoadAsync()).Value!;
        var registry = new FakeRegistry();

        var result = await new WallpaperApplier(registry, new FakeDesktop(), source.Path).ApplyAsync(loaded.Profile.Appearance.Wallpaper!, loaded.Assets);

        Assert.Equal(OperationErrorCode.HashMismatch, result.ErrorCode);
        Assert.Equal(0, registry.Writes);
    }

    [Theory]
    [InlineData("gist:abc123", "abc123")]
    [InlineData("https://gist.github.com/someone/abc123", "abc123")]
    [InlineData("https://evil.example/abc123", null)]
    [InlineData("C:\\profile.json", null)]
    public void GistSourcesAreRecognised(string source, string? id)
    {
        Assert.Equal(id is not null, GitHubProfileSource.TryParseGist(source, out var parsed));
        if (id is not null)
            Assert.Equal(id, parsed);
    }

    [Fact]
    public async Task GitHubClientSendsTokenOnlyInHeaderAndHidesItFromErrors()
    {
        var handler = new Handler();
        var client = new GitHubProfileClient(new HttpClient(handler), new Auth());

        var result = await new GitHubProfileSource("abc", client).LoadAsync();

        Assert.False(result.IsSuccess);
        Assert.Equal("Bearer secret-token", handler.Authorization);
        Assert.DoesNotContain("secret-token", handler.Url);
        Assert.DoesNotContain("secret-token", result.Message);
    }

    private sealed class Handler : HttpMessageHandler
    {
        public string? Authorization { get; private set; }
        public string Url { get; private set; } = string.Empty;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Authorization = request.Headers.Authorization?.ToString();
            Url = request.RequestUri!.ToString();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    // Só o token é usado; os demais membros do contrato não participam.
    private sealed class Auth : IGitHubAuthService
    {
        public bool IsConfigured => true;
        public Task<OperationResult<string>> GetTokenAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok("secret-token"));
        public Task<OperationResult<GitHubAuthState>> GetStateAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<OperationResult<GitHubDeviceCode>> BeginSignInAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<OperationResult<GitHubUserProfile>> CompleteSignInAsync(GitHubDeviceCode code, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<OperationResult<IReadOnlyList<string>>> GetScopesAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<OperationResult<GitHubUserProfile>> GetProfileAsync(bool refresh = false, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<byte[]?> GetAvatarAsync(string url, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<OperationResult> SignOutAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task InvalidateAsync(string token, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
