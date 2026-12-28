using WinProvision.Contracts.WinPe;
using WinProvision.Extensions.WinPe;
using Xunit;

namespace Extensions.WinPe.Tests;

public sealed class WinPeUiProfileLoaderTests
{
    [Fact]
    public void PartialFileKeepsTheDefaultsForWhatItOmits()
    {
        var result = WinPeUiProfileLoader.Parse("""{ "editions": [ { "id": "Professional", "label": "Pro" } ] }""");

        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal("Professional", Assert.Single(result.Value!.Editions).Id);
        Assert.Equal("Disco", result.Value.Steps.Disk);
        Assert.Contains(result.Value.ReviewLeft, r => r.Field == WinPeUiReviewField.WipedDisks);
    }

    [Theory]
    [InlineData("""{ "campoNovo": 1 }""")]
    [InlineData("""{ "schemaVersion": 2 }""")]
    [InlineData("""{ "editions": [] }""")]
    [InlineData("""{ "reviewLeft": [ { "field": "System" } ] }""")]
    [InlineData("""{ "reviewLeft": [ { "field": "OsDisk" }, { "field": "WipedDisks", "when": "FfuEnabled" } ] }""")]
    [InlineData("""{ "steps": { "disk": " " } }""")]
    [InlineData("não é json")]
    public void InvalidFilesAreRefused(string json) => Assert.False(WinPeUiProfileLoader.Parse(json).IsSuccess);

    [Fact]
    public void MissingFileUsesTheDefaultWithoutWarning()
    {
        var (profile, warning) = WinPeUiProfileLoader.LoadOrDefault(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));

        Assert.Null(warning);
        Assert.Equal(6, profile.Editions.Count);
    }
}
