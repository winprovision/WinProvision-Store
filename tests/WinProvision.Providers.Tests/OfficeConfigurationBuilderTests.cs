using System.Xml.Linq;
using WinProvision.Providers.Provisioning.Office;
using Xunit;

namespace WinProvision.Providers.Tests;

public sealed class OfficeConfigurationBuilderTests
{
    private const string Key = "ABCDE-12345-FGHIJ-67890-KLMNO";

    private static OfficeDeploymentPlan Plan() => new("O365ProPlusRetail", ["pt-br"], ["Teams"]);

    [Fact]
    public void EveryOctOptionReachesTheXml()
    {
        var plan = Plan() with
        {
            RemoveMsi = true,
            IgnoredMsiProducts = ["InfoPath"],
            AdditionalProducts = [new("VisioPro2024Volume")],
            Version = "16.0.18000.20000",
            MigrateArch = true,
            SourcePath = @"\\server\office",
            UpdateTargetVersion = "16.0.18000.20001",
            UpdatePath = @"D:\updates",
            UpdateDeadline = "01/31/2027 18:00",
            DisplayLevel = "Full",
            ForceAppShutdown = true,
            PinIconsToTaskbar = true,
            LoggingLevel = "Standard",
            LoggingPath = @"C:\Logs",
            SharedComputerLicensing = true,
            AutoActivate = true,
            PidKey = Key.ToLowerInvariant(),
        };

        var root = XDocument.Parse(OfficeConfigurationBuilder.Build(plan).Value!).Root!;

        var add = root.Element("Add")!;
        Assert.Equal("16.0.18000.20000", add.Attribute("Version")!.Value);
        Assert.Equal("TRUE", add.Attribute("MigrateArch")!.Value);
        Assert.Equal(@"\\server\office", add.Attribute("SourcePath")!.Value);
        Assert.Equal(["O365ProPlusRetail", "VisioPro2024Volume"], add.Elements("Product").Select(p => p.Attribute("ID")!.Value));
        Assert.Equal(Key, add.Elements("Product").First().Attribute("PIDKEY")!.Value);
        Assert.Equal("pt-br", add.Elements("Product").Last().Element("Language")!.Attribute("ID")!.Value);
        Assert.Equal(["FORCEAPPSHUTDOWN", "SharedComputerLicensing", "AUTOACTIVATE", "PinIconsToTaskbar"],
            root.Elements("Property").Select(p => p.Attribute("Name")!.Value));
        Assert.Equal("01/31/2027 18:00", root.Element("Updates")!.Attribute("Deadline")!.Value);
        Assert.Equal("InfoPath", root.Element("RemoveMSI")!.Element("IgnoreProduct")!.Attribute("ID")!.Value);
        Assert.Equal("Full", root.Element("Display")!.Attribute("Level")!.Value);
        Assert.Equal(@"C:\Logs", root.Element("Logging")!.Attribute("Path")!.Value);
    }

    [Theory]
    [InlineData(false, "FALSE")]
    [InlineData(true, "TRUE")]
    public void PinIconsToTaskbarIsAlwaysExplicit(bool pin, string expected)
    {
        var root = XDocument.Parse(OfficeConfigurationBuilder.Build(Plan() with { PinIconsToTaskbar = pin }).Value!).Root!;

        var property = Assert.Single(root.Elements("Property"), p => p.Attribute("Name")!.Value == "PinIconsToTaskbar");
        Assert.Equal(expected, property.Attribute("Value")!.Value);
    }

    public static TheoryData<OfficeDeploymentPlan> Invalid() => new()
    {
        Plan() with { Version = "latest" },
        Plan() with { UpdateTargetVersion = "16.0" },
        Plan() with { UpdateDeadline = "31/12/2027 10:00" },
        Plan() with { DisplayLevel = "Basic" },
        Plan() with { LoggingLevel = "Verbose" },
        Plan() with { LoggingPath = @"C:\Logs" },
        Plan() with { SourcePath = "a\"><x" },
        Plan() with { AdditionalProducts = [new("O365ProPlusRetail")] },
        Plan() with { AdditionalProducts = [new("a b")] },
        Plan() with { RemoveMsi = true, IgnoredMsiProducts = ["<x>"] },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public void InvalidValuesAreRefused(OfficeDeploymentPlan plan) =>
        Assert.False(OfficeConfigurationBuilder.Build(plan).IsSuccess);

    [Fact]
    public void ProductKeyNeverAppearsInTextOrErrors()
    {
        var plan = Plan() with { PidKey = Key, AdditionalProducts = [new("VisioPro2024Volume", PidKey: Key)] };
        var bad = OfficeConfigurationBuilder.Build(Plan() with { PidKey = "SECRET" });

        Assert.DoesNotContain(Key, plan.ToString());
        Assert.DoesNotContain(Key, plan.AdditionalProducts[0].ToString());
        Assert.DoesNotContain("SECRET", bad.Message);
    }

    [Theory]
    [InlineData("<Configuration><Add /></Configuration>", true)]
    [InlineData("<Other />", false)]
    [InlineData("<Configuration>", false)]
    [InlineData("<!DOCTYPE Configuration [<!ENTITY a \"b\">]><Configuration />", false)]
    public void LoadAcceptsOnlyConfigurationXml(string xml, bool valid)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, xml);
            Assert.Equal(valid, OfficeConfigurationBuilder.Load(path).IsSuccess);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void LoadForDownloadNeedsASourcePath()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "<Configuration><Add /></Configuration>");

            Assert.False(OfficeConfigurationBuilder.Load(path, requireSourcePath: true).IsSuccess);
            Assert.Contains(@"D:\cache", OfficeConfigurationBuilder.Load(path, @"D:\cache", true).Value);
            Assert.False(OfficeConfigurationBuilder.Load(path + ".missing").IsSuccess);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
