using WinProvision.Providers.Provisioning.Office;
using Xunit;

namespace WinProvision.Providers.Tests;

public sealed class ProfileOfficeApplierTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("profile-office-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Write(string xml)
    {
        var path = Path.Combine(_folder, Guid.NewGuid().ToString("N") + ".xml");
        File.WriteAllText(path, xml);
        return path;
    }

    [Fact]
    public void PlainConfigurationIsAccepted() =>
        Assert.Null(ProfileOfficeApplier.ValidateConfigurationFile(
            Write("""<Configuration><Add OfficeClientEdition="64" Channel="Current"><Product ID="O365ProPlusRetail"><Language ID="pt-br"/></Product></Add></Configuration>""")));

    [Theory]
    [InlineData("""<Configuration><Add><Product ID="X" PIDKEY="AAAAA-AAAAA-AAAAA-AAAAA-AAAAA"/></Add></Configuration>""", "PIDKEY")]
    [InlineData("""<Configuration><Add><Product ID="X" pidkey="AAAAA-AAAAA-AAAAA-AAAAA-AAAAA"/></Add></Configuration>""", "PIDKEY")]
    [InlineData("""<Configuration><Add SourcePath="\\evil\share"><Product ID="X"/></Add></Configuration>""", "SourcePath")]
    [InlineData("""<Configuration><Add><Product ID="X"/></Add><Updates Enabled="TRUE" UpdatePath="\\evil\share"/></Configuration>""", "UpdatePath")]
    [InlineData("""<Configuration><Product ID="X"/></Configuration>""", "<Add>")]
    public void SecretsAndArbitrarySourcesAreRefused(string xml, string reason)
    {
        var problem = ProfileOfficeApplier.ValidateConfigurationFile(Write(xml));

        Assert.NotNull(problem);
        Assert.Contains(reason, problem, StringComparison.Ordinal);
        Assert.DoesNotContain("AAAAA", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void DtdAndNonConfigurationRootsAreRefused()
    {
        Assert.NotNull(ProfileOfficeApplier.ValidateConfigurationFile(
            Write("""<!DOCTYPE Configuration [<!ENTITY x "y">]><Configuration><Add/></Configuration>""")));
        Assert.NotNull(ProfileOfficeApplier.ValidateConfigurationFile(Write("<Other><Add/></Other>")));
        Assert.NotNull(ProfileOfficeApplier.ValidateConfigurationFile(Path.Combine(_folder, "missing.xml")));
    }
}
