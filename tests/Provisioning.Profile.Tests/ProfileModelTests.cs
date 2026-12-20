using WinProvision.Providers.Provisioning.Profile;
using Xunit;

namespace Provisioning.Profile.Tests;

public sealed class ProfileModelTests
{
    [Fact]
    public void RoundTripKeepsEveryField()
    {
        var profile = new ProvisioningProfile
        {
            SchemaVersion = 1,
            Metadata = new() { Name = "Lab", UpdatedAtUtc = new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.Zero) },
            Wallpaper = new() { Mode = WallpaperMode.Slideshow, Fit = WallpaperFit.Span, Shuffle = true, LockChanges = true, Items = [new() { RelativePath = "img/a.jpg" }] },
            Theme = new() { AppsMode = ThemeMode.Dark, AccentColorHex = "#0078D4", EnableTransparency = false },
            Packages = [new() { Provider = "winget", Id = "Git.Git", Scope = "machine" }],
        };

        var json = ProvisioningProfileSerializer.Serialize(profile);
        var parsed = ProvisioningProfileSerializer.Parse(json);

        Assert.True(parsed.IsSuccess, parsed.Message);
        Assert.Equal(json, ProvisioningProfileSerializer.Serialize(parsed.Value!));
    }

    [Fact]
    public void MissingFieldsKeepDefaults()
    {
        var parsed = ProvisioningProfileSerializer.Parse("""{"schemaVersion":1,"wallpaper":{}}""");

        Assert.True(parsed.IsSuccess, parsed.Message);
        Assert.Equal(30, parsed.Value!.Wallpaper!.SlideshowIntervalMinutes);
        Assert.Empty(parsed.Value.Wallpaper.Items);
        Assert.Empty(parsed.Value.Packages);
    }

    [Theory]
    [InlineData("""{"schemaVersion":2}""")]
    [InlineData("""{"schemaVersion":1,"token":"x"}""")]
    [InlineData("""{"schemaVersion":1,"theme":{"accentColorHex":"blue"}}""")]
    [InlineData("""{"schemaVersion":1,"packages":[{"provider":"winget","id":""}]}""")]
    [InlineData("""{"schemaVersion":1,"packages":[{"provider":"winget","id":"--force"}]}""")]
    [InlineData("""{"schemaVersion":1,"packages":[{"provider":"npm","id":"x"}]}""")]
    [InlineData("""{"schemaVersion":1,"wallpaper":{"mode":"Slideshow"}}""")]
    [InlineData("""{"schemaVersion":1,"wallpaper":{"mode":"Single","items":[{"relativePath":"../a.jpg"}]}}""")]
    [InlineData("""{"schemaVersion":1,"wallpaper":{"mode":"Single","items":[{"relativePath":"C:\\a.jpg"}]}}""")]
    [InlineData("""{"schemaVersion":1,"wallpaper":{"mode":"Single","items":[{"relativePath":"a.jpg","fileName":"..\\b.jpg"}]}}""")]
    [InlineData("""{"schemaVersion":1,"wallpaper":{"mode":"Single","items":[{"remoteRef":"https://t@github.com/a/b.jpg"}]}}""")]
    [InlineData("""{"schemaVersion":1,"wallpaper":{"slideshowIntervalMinutes":0}}""")]
    [InlineData("""{"schemaVersion":1,"wallpaper":{"mode":7}}""")]
    public void InvalidProfilesAreRejected(string json) => Assert.False(ProvisioningProfileSerializer.Parse(json).IsSuccess);
}
