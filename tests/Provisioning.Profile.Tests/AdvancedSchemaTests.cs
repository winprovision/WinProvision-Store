using WinProvision.Providers.Provisioning.Profile;
using Xunit;

namespace Provisioning.Profile.Tests;

public sealed class AdvancedSchemaTests
{
    [Fact]
    public void AdvancedFieldsRoundTripAndStayAbsentWhenUnused()
    {
        var empty = ProvisioningProfileSerializer.Serialize(new() { SchemaVersion = 2 });
        Assert.DoesNotContain("terminal", empty, StringComparison.Ordinal);
        Assert.DoesNotContain("networkDrives", empty, StringComparison.Ordinal);
        Assert.Null(ProvisioningProfileSerializer.Parse(empty).Value!.System.EnvironmentVariables);

        var json = ProvisioningProfileSerializer.Serialize(new()
        {
            SchemaVersion = 2,
            System = new()
            {
                Terminal = new() { DefaultProfile = "Cmd", ColorScheme = "Campbell", FontFace = "Cascadia Mono", FontSize = 12 },
                EnvironmentVariables = [new() { Name = "JAVA_HOME", Value = @"C:\Java", Scope = EnvironmentScope.Machine }],
                FileAssociations = [new() { Extension = ".txt", ProgId = "txtfile" }],
                NetworkDrives = [new() { Letter = "Z:", Path = @"\\srv\dados", Label = "Dados" }],
            },
        });

        var parsed = ProvisioningProfileSerializer.Parse(json).Value!;
        Assert.Equal(12, parsed.System.Terminal!.FontSize);
        Assert.Equal(EnvironmentScope.Machine, Assert.Single(parsed.System.EnvironmentVariables!).Scope);
        Assert.Equal(".txt", Assert.Single(parsed.System.FileAssociations!).Extension);
        Assert.True(Assert.Single(parsed.System.NetworkDrives!).Persistent);
        Assert.DoesNotContain("password", json, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("""{"terminal":{"fontSize":7}}""")]
    [InlineData("""{"terminal":{"fontSize":33}}""")]
    [InlineData("""{"environmentVariables":[{"name":"A=B","value":"1"}]}""")]
    [InlineData("""{"environmentVariables":[{"name":"","value":"1"}]}""")]
    [InlineData("""{"environmentVariables":[{"name":"PATH","value":"C:\\x"}]}""")]
    [InlineData("""{"fileAssociations":[{"extension":"txt","progId":"txtfile"}]}""")]
    [InlineData("""{"fileAssociations":[{"extension":".txt"}]}""")]
    [InlineData("""{"networkDrives":[{"letter":"C:","path":"\\\\srv\\a"}]}""")]
    [InlineData("""{"networkDrives":[{"letter":"Z:","path":"\\\\srv"}]}""")]
    [InlineData("""{"networkDrives":[{"letter":"Z:","path":"\\\\?\\C:\\a"}]}""")]
    [InlineData("""{"networkDrives":[{"letter":"Z:","path":"\\\\srv\\a","password":"x"}]}""")]
    [InlineData("""{"networkDrives":[{"letter":"Z:","path":"\\\\srv\\a"},{"letter":"z:","path":"\\\\srv\\b"}]}""")]
    public void InvalidValuesAreRejected(string body) =>
        Assert.False(ProvisioningProfileSerializer.Parse("{\"schemaVersion\":2,\"system\":" + body + "}").IsSuccess);

    [Fact]
    public void ExtensionIsNormalized() => Assert.Equal(".json", ProvisioningProfileValidator.NormalizeExtension(" JSON "));
}
