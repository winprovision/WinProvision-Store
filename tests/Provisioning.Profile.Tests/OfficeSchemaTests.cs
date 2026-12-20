using WinProvision.Providers.Provisioning.Profile;
using Xunit;

namespace Provisioning.Profile.Tests;

public sealed class OfficeSchemaTests
{
    private static string Hash => new('a', 64);

    [Fact]
    public void ConfigurationFileRoundTrips()
    {
        var json = """{"schemaVersion":2,"software":{"office":{"configurationFile":{"relativePath":"office/configuration.xml","sha256":"HASH"}}}}""".Replace("HASH", Hash, StringComparison.Ordinal);

        var parsed = ProvisioningProfileSerializer.Parse(json);

        Assert.True(parsed.IsSuccess, parsed.Message);
        Assert.Equal("office/configuration.xml", parsed.Value!.Software.Office!.ConfigurationFile!.RelativePath);
        Assert.Contains("\"office\"", ProvisioningProfileSerializer.Serialize(parsed.Value), StringComparison.Ordinal);
    }

    [Fact]
    public void DeclarativeFieldsRoundTrip()
    {
        var parsed = ProvisioningProfileSerializer.Parse(
            """{"schemaVersion":2,"software":{"office":{"productId":"O365ProPlusRetail","channel":"Current","languages":["pt-br","MatchOS"],"architecture":"X64","excludedApps":["Teams","OneDrive"]}}}""");

        Assert.True(parsed.IsSuccess, parsed.Message);
        Assert.Equal(OfficeArchitecture.X64, parsed.Value!.Software.Office!.Architecture);
        Assert.Equal(["Teams", "OneDrive"], parsed.Value.Software.Office.ExcludedApps);
    }

    [Fact]
    public void EmptyProfilesHaveNoOfficeKey() =>
        Assert.DoesNotContain("office", ProvisioningProfileSerializer.Serialize(new() { SchemaVersion = 2 }), StringComparison.Ordinal);

    [Theory]
    [InlineData("""{"productId":"O365ProPlusRetail","configurationFile":{"relativePath":"c.xml","sha256":"HASH"}}""")]
    [InlineData("""{"configurationFile":{"sha256":"HASH"}}""")]
    [InlineData("""{"configurationFile":{"relativePath":"c.xml","remoteRef":"a/b/c.xml","sha256":"HASH"}}""")]
    [InlineData("""{"configurationFile":{"relativePath":"c.xml"}}""")]
    [InlineData("""{"configurationFile":{"relativePath":"c.xml","sha256":"123"}}""")]
    [InlineData("""{"configurationFile":{"relativePath":"../c.xml","sha256":"HASH"}}""")]
    [InlineData("""{"configurationFile":{"relativePath":"c.txt","sha256":"HASH"}}""")]
    [InlineData("""{"configurationFile":{"remoteRef":"https://t@github.com/a/b.xml","sha256":"HASH"}}""")]
    [InlineData("""{"channel":"Current"}""")]
    [InlineData("""{"productId":"x y"}""")]
    [InlineData("""{"productId":"O365ProPlusRetail","languages":[]}""")]
    [InlineData("""{"productId":"O365ProPlusRetail","languages":["pt br"]}""")]
    [InlineData("""{"productId":"O365ProPlusRetail","excludedApps":["Word\"/>"]}""")]
    [InlineData("""{"productId":"O365ProPlusRetail","architecture":"Arm"}""")]
    [InlineData("""{"productId":"O365ProPlusRetail","productKey":"AAAAA-AAAAA-AAAAA-AAAAA-AAAAA"}""")]
    [InlineData("""{"productId":"O365ProPlusRetail","pidKey":"AAAAA-AAAAA-AAAAA-AAAAA-AAAAA"}""")]
    public void InvalidOfficeSectionsAreRejected(string office) =>
        Assert.False(ProvisioningProfileSerializer.Parse(
            "{\"schemaVersion\":2,\"software\":{\"office\":" + office.Replace("HASH", Hash, StringComparison.Ordinal) + "}}").IsSuccess);
}
