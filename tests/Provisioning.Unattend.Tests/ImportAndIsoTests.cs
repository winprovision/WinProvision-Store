using System.Buffers.Binary;
using System.Text;
using WinProvision.Providers.Provisioning.Unattend;
using Xunit;
using static WinProvision.Provisioning.Unattend.Tests.TestPlans;

namespace WinProvision.Provisioning.Unattend.Tests;

public sealed class ImportAndIsoTests
{
    public static TheoryData<string> Plans() => new([.. UnattendPresets.All.Select(p => p.Id), "everything", "native", "profile", "builtin"]);

    private static UnattendPlan Plan(string name) => name switch
    {
        "everything" => Everything(),
        "native" => new()
        {
            General = new() { BypassWindows11Requirements = true },
            DiskAndPe = new()
            {
                PeMode = UnattendPeMode.Native,
                Layout = UnattendPartitionLayout.Gpt,
                Recovery = UnattendRecoveryMode.Partition,
                CompactOs = true,
                DriverPaths = [@"D:\Drivers\IRST"],
            },
        },
        "profile" => new()
        {
            AccountsAndNetwork = new()
            {
                Wifi = new()
                {
                    Mode = UnattendWifiMode.ProfileXml,
                    ProfileXml = "<WLANProfile xmlns=\"http://www.microsoft.com/networking/WLAN/profile/v1\">\n  <name>rede</name>\n</WLANProfile>",
                },
            },
        },
        "builtin" => new()
        {
            AccountsAndNetwork = new()
            {
                Mode = UnattendAccountMode.LocalAccounts,
                AutoLogon = UnattendAutoLogonMode.BuiltinAdministrator,
                BuiltinAdministratorPassword = "Raiz#2026",
                ObscurePasswords = false,
            },
        },
        _ => Preset(name),
    };

    [Theory]
    [MemberData(nameof(Plans))]
    public void RoundTripsEveryOption(string name)
    {
        var xml = UnattendXmlBuilder.Build(Plan(name));
        var imported = UnattendXmlImporter.Import(xml);

        Assert.Empty(imported.Warnings);
        Assert.Equal(xml, UnattendXmlBuilder.Build(imported.Plan));
        Assert.True(UnattendValidator.ValidateXml(xml).IsValid);
    }

    [Theory]
    [InlineData("pro")]
    [InlineData(UnattendCatalogs.InteractiveEdition)]
    [InlineData(UnattendCatalogs.FirmwareEdition)]
    public void ProductKeyRoundTripsWithoutBeingStoredInThePlan(string edition)
    {
        const string key = "ABCDE-12345-ABCDE-12345-ABCDE";
        var xml = UnattendXmlBuilder.Build(new UnattendPlan { General = new() { Edition = edition, ProductKey = key } });
        var stored = UnattendXmlBuilder.ParseXml(xml).Descendants(UnattendXmlBuilder.Extensions + "Plan").Single().Value;

        Assert.DoesNotContain(key, stored);
        var imported = UnattendXmlImporter.Import(xml).Plan;
        Assert.Equal(key, imported.General.ProductKey);
        Assert.Equal(edition, imported.General.Edition);
    }

    private static string Foreign(string windowsPe) =>
        $"<unattend xmlns=\"urn:schemas-microsoft-com:unattend\"><settings pass=\"windowsPE\">{windowsPe}</settings></unattend>";

    [Theory]
    [InlineData("BypassTPMCheck")]
    [InlineData("BypassSecureBootCheck")]
    [InlineData("BypassRAMCheck")]
    [InlineData("BypassCPUCheck")]
    [InlineData("BypassStorageCheck")]
    public void AnyLabConfigKeyMeansWindows11Bypass(string key)
    {
        var xml = Foreign($"<component name=\"Microsoft-Windows-Setup\"><RunSynchronous><RunSynchronousCommand><Path>reg add x /v {key}</Path></RunSynchronousCommand></RunSynchronous></component>");
        Assert.True(UnattendXmlImporter.Import(xml).Plan.General.BypassWindows11Requirements);
    }

    [Fact]
    public void ForeignFileFallsBackToWinPeLanguageAndReadsConfigurationSet()
    {
        var plan = UnattendXmlImporter.Import(Foreign(
            "<component name=\"Microsoft-Windows-International-Core-WinPE\"><InputLocale>0416:00010416</InputLocale><UILanguage>pt-BR</UILanguage></component>"
            + "<component name=\"Microsoft-Windows-Setup\"><UseConfigurationSet>true</UseConfigurationSet></component>")).Plan;

        Assert.Equal("pt-BR", plan.General.DisplayLanguage);
        Assert.Equal(["0416:00010416"], plan.General.Keyboards);
        Assert.True(plan.General.UseDistributionShare);
    }

    [Fact]
    public void StoredPlanHoldsNoPasswords()
    {
        var xml = UnattendXmlBuilder.Build(Everything());
        var stored = UnattendXmlBuilder.ParseXml(xml).Descendants(UnattendXmlBuilder.Extensions + "Plan").Single().Value;

        Assert.DoesNotContain("p@ss", stored);
        Assert.DoesNotContain("12345678", stored);
        Assert.Equal(Everything().AccountsAndNetwork.Accounts[0].Password, UnattendXmlImporter.Import(xml).Plan.AccountsAndNetwork.Accounts[0].Password);
    }

    [Fact]
    public void HandEditedFileWarnsAndKeepsTheEdit()
    {
        var xml = UnattendXmlBuilder.Build(new UnattendPlan { General = new() { ComputerName = "ANTES" } });
        var imported = UnattendXmlImporter.Import(xml.Replace("<ComputerName>ANTES<", "<ComputerName>DEPOIS<"));

        Assert.Equal("import.edited", Assert.Single(imported.Warnings).Code);
        Assert.Equal("DEPOIS", imported.Plan.General.ComputerName);
    }

    [Fact]
    public void ForeignFileImportsTheStandardSettings()
    {
        var xml = $"""
            <unattend xmlns="urn:schemas-microsoft-com:unattend">
              <settings pass="specialize">
                <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="arm64">
                  <ComputerName>FORA</ComputerName><TimeZone>UTC</TimeZone>
                </component>
              </settings>
              <settings pass="oobeSystem">
                <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="arm64">
                  <UserAccounts><LocalAccounts><LocalAccount><Name>ti</Name><Group>Administrators</Group>
                    <Password><Value>{UnattendPasswordEncoder.Encode("abc", "Password")}</Value><PlainText>false</PlainText></Password>
                  </LocalAccount></LocalAccounts></UserAccounts>
                </component>
              </settings>
            </unattend>
            """;
        var imported = UnattendXmlImporter.Import(xml);

        Assert.Contains(imported.Warnings, w => w.Code == "import.foreign");
        Assert.Equal(("FORA", "UTC", UnattendArchitecture.Arm64), (imported.Plan.General.ComputerName, imported.Plan.General.TimeZone, imported.Plan.General.Architecture));
        Assert.Equal("abc", Assert.Single(imported.Plan.AccountsAndNetwork.Accounts).Password);
    }

    [Fact]
    public void ForeignFileImportsWinPeDriverPaths()
    {
        const string xml = """
            <unattend xmlns="urn:schemas-microsoft-com:unattend" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
              <settings pass="windowsPE">
                <component name="Microsoft-Windows-PnpCustomizationsWinPE" processorArchitecture="amd64">
                  <DriverPaths>
                    <PathAndCredentials wcm:action="add" wcm:keyValue="1">
                      <Path>D:\Drivers\IRST</Path>
                    </PathAndCredentials>
                    <PathAndCredentials wcm:action="add" wcm:keyValue="2">
                      <Path>D:\Drivers\VirtIO</Path>
                    </PathAndCredentials>
                  </DriverPaths>
                </component>
              </settings>
            </unattend>
            """;

        var imported = UnattendXmlImporter.Import(xml);
        Assert.Equal([@"D:\Drivers\IRST", @"D:\Drivers\VirtIO"], imported.Plan.DiskAndPe.DriverPaths);
    }

    [Theory]
    [InlineData("<!DOCTYPE unattend [<!ENTITY e SYSTEM \"file:///C:/Windows/win.ini\">]><unattend xmlns=\"urn:schemas-microsoft-com:unattend\">&e;</unattend>")]
    [InlineData("<unattend")]
    [InlineData("<root />")]
    public void RejectsUnsafeOrForeignDocuments(string xml)
    {
        Assert.Throws<UnattendException>(() => UnattendXmlImporter.Import(xml));
        Assert.False(UnattendValidator.ValidateXml(xml).IsValid);
    }

    [Fact]
    public void ValidateXmlFindsStructuralProblems()
    {
        const string xml = """
            <unattend xmlns="urn:schemas-microsoft-com:unattend">
              <settings pass="oobe"><component name="x" processorArchitecture="ia64">
                <AdministratorPassword><Value>???</Value><PlainText>false</PlainText></AdministratorPassword>
              </component></settings>
            </unattend>
            """;
        var codes = UnattendValidator.ValidateXml(xml).Errors.Select(e => e.Code).ToList();
        Assert.Equal(["xml.pass", "xml.component", "xml.password"], codes);
    }

    [Theory]
    [InlineData(false, "autounattend.xml")]
    [InlineData(true, "notautounattend.xml")]
    public void IsoHoldsTheAnswerFileInBothDirectories(bool notAuto, string name)
    {
        var plan = Everything() with { OutputOptions = new() { UseNotAutounattendName = notAuto } };
        var image = UnattendIsoWriter.Build(plan, new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));

        Assert.Equal(0, image.Length % 2048);
        Assert.Equal(image.Length / 2048, BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(16 * 2048 + 80)));
        foreach (var (descriptor, encoding, expected) in new[] { (16, Encoding.ASCII, name.ToUpperInvariant()), (17, Encoding.BigEndianUnicode, name) })
        {
            var sector = image.AsSpan(descriptor * 2048);
            Assert.Equal("CD001", Encoding.ASCII.GetString(sector.Slice(1, 5)));
            var directory = image.AsSpan(BinaryPrimitives.ReadInt32LittleEndian(sector[158..]) * 2048);
            var file = directory[(directory[0] + directory[directory[0]])..];
            Assert.Equal(expected + ";1", encoding.GetString(file.Slice(33, file[32])));
            var content = image.AsSpan(BinaryPrimitives.ReadInt32LittleEndian(file[2..]) * 2048, BinaryPrimitives.ReadInt32LittleEndian(file[10..]));
            var xmlText = Encoding.UTF8.GetString(content);
            Assert.Contains("call %d:\\pe.cmd", xmlText);
            Assert.DoesNotContain(">>X:\\pe.cmd", xmlText);

            var secondFile = file[file[0]..];
            var expectedPe = encoding == Encoding.ASCII ? "PE.CMD;1" : "pe.cmd;1";
            Assert.Equal(expectedPe, encoding.GetString(secondFile.Slice(33, secondFile[32])));
            var peContent = image.AsSpan(BinaryPrimitives.ReadInt32LittleEndian(secondFile[2..]) * 2048, BinaryPrimitives.ReadInt32LittleEndian(secondFile[10..]));
            Assert.Equal(UnattendWinPeScriptBuilder.BuildScriptBytes(plan), peContent.ToArray());
        }
    }
}
