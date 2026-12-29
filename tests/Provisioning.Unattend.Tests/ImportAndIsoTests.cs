using System.Buffers.Binary;
using System.Text;
using WinProvision.Providers.Provisioning.Unattend;
using Xunit;
using static WinProvision.Provisioning.Unattend.Tests.TestPlans;

namespace WinProvision.Provisioning.Unattend.Tests;

public sealed class ImportAndIsoTests
{
    public static TheoryData<string> Plans() => new([.. UnattendPresets.All.Select(p => p.Id), "everything", "profile", "builtin"]);

    private static UnattendPlan Plan(string name) => name switch
    {
        "everything" => Everything(),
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
    public void ForeignFileWithDiskOrImageWarnsAndIgnoresThem()
    {
        const string xml = """
            <unattend xmlns="urn:schemas-microsoft-com:unattend">
              <settings pass="windowsPE">
                <component name="Microsoft-Windows-Setup" processorArchitecture="amd64">
                  <DiskConfiguration>
                    <Disk><DiskID>0</DiskID><WillWipeDisk>true</WillWipeDisk></Disk>
                  </DiskConfiguration>
                  <ImageInstall>
                    <OSImage><InstallTo><DiskID>0</DiskID><PartitionID>3</PartitionID></InstallTo></OSImage>
                  </ImageInstall>
                </component>
              </settings>
            </unattend>
            """;

        var imported = UnattendXmlImporter.Import(xml);
        Assert.Contains(imported.Warnings, w => w.Code == "import.commands");
    }

    [Fact]
    public void ForeignFileWithWinPeDriversWarnsAndIgnoresThem()
    {
        const string xml = """
            <unattend xmlns="urn:schemas-microsoft-com:unattend" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
              <settings pass="windowsPE">
                <component name="Microsoft-Windows-PnpCustomizationsWinPE" processorArchitecture="amd64">
                  <DriverPaths>
                    <PathAndCredentials wcm:action="add" wcm:keyValue="1">
                      <Path>D:\Drivers\IRST</Path>
                    </PathAndCredentials>
                  </DriverPaths>
                </component>
              </settings>
            </unattend>
            """;

        var imported = UnattendXmlImporter.Import(xml);
        Assert.Contains(imported.Warnings, w => w.Code == "import.commands");
    }

    [Theory]
    [InlineData("pt-BR")]
    [InlineData("en")]
    public void ImporterWarningsHaveTranslations(string language)
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var path = Path.Combine(repoRoot, "src", "Languages", language, "Modules", "Provisioning.json");
        var translations = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))!;

        var warnings = new List<UnattendIssue>();
        warnings.AddRange(UnattendXmlImporter.Import("""
            <unattend xmlns="urn:schemas-microsoft-com:unattend">
              <settings pass="windowsPE">
                <component name="Microsoft-Windows-Setup" processorArchitecture="amd64">
                  <DiskConfiguration />
                </component>
              </settings>
            </unattend>
            """).Warnings);

        var edited = UnattendXmlBuilder.Build(new UnattendPlan()).Replace("</unattend>", "<!-- edited --></unattend>", StringComparison.Ordinal);
        warnings.AddRange(UnattendXmlImporter.Import(edited).Warnings);

        Assert.Contains(warnings, w => w.Code == "import.foreign");
        Assert.Contains(warnings, w => w.Code == "import.commands");
        Assert.Contains(warnings, w => w.Code == "import.edited");

        foreach (var warning in warnings.DistinctBy(w => w.Code))
        {
            Assert.True(translations.TryGetValue(warning.Template, out var translated) && !string.IsNullOrWhiteSpace(translated),
                $"Missing {language} translation for warning '{warning.Code}': \"{warning.Template}\"");
        }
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
            Assert.DoesNotContain("DiskConfiguration", xmlText, StringComparison.Ordinal);
            Assert.DoesNotContain("ImageInstall", xmlText, StringComparison.Ordinal);
            Assert.DoesNotContain("call %d:\\pe.cmd", xmlText, StringComparison.Ordinal);
            Assert.DoesNotContain(">>X:\\pe.cmd", xmlText, StringComparison.Ordinal);
        }
    }
}
