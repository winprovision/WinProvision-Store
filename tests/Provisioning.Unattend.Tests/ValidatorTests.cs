using WinProvision.Providers.Provisioning.Unattend;
using Xunit;
using static WinProvision.Provisioning.Unattend.Tests.TestPlans;

namespace WinProvision.Provisioning.Unattend.Tests;

public sealed class ValidatorTests
{
    [Theory]
    [InlineData("""["PreventDeviceEncryption"]""", true, false)]
    [InlineData("""["PreventDeviceEncryption","Outro"]""", true, true)]
    [InlineData("""["Outro"]""", false, true)]
    public void EncryptionSavedAmongTheOldTweaksBecomesThePlanOption(string tweaks, bool prevents, bool reported)
    {
        var json = $$$"""{"System":{"Tweaks":{{{tweaks}}}}}""";

        Assert.Equal(prevents, UnattendPlanStore.FromJson(json)!.System.PreventDeviceEncryption);
        Assert.Equal(reported, UnattendPlanStore.RemovedChoices(json).Contains("System.Tweaks"));
    }

    [Fact]
    public void ExternalXmlAccountProblemsAreWarnings()
    {
        static string Account(string name) => $"<LocalAccount><Name>{name}</Name><Group>Users</Group></LocalAccount>";
        var xml = "<unattend xmlns=\"urn:schemas-microsoft-com:unattend\"><settings pass=\"oobeSystem\">"
            + $"<LocalAccounts>{Account("Ana")}{Account("ANA")}</LocalAccounts></settings></unattend>";

        var result = UnattendValidator.ValidateXml(xml);

        Assert.True(result.IsValid);
        Assert.Contains(result.Warnings, w => w.Code == "accounts.duplicate");
        Assert.Contains(result.Warnings, w => w.Code == "accounts.noAdministrator");
    }

    private static void Rejects(string code, UnattendPlan plan)
    {
        var result = UnattendValidator.Validate(plan);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Code == code);
        Assert.Throws<UnattendException>(() => UnattendXmlBuilder.Build(plan));
    }

    private static UnattendPlan Accounts(params UnattendAccount[] accounts) =>
        new() { AccountsAndNetwork = new() { Mode = UnattendAccountMode.LocalAccounts, Accounts = accounts } };

    [Fact]
    public void PresetsAndFullPlanAreValid()
    {
        foreach (var plan in UnattendPresets.All.Select(p => p.Create()).Append(Everything()).Append(new UnattendPlan()))
            Assert.Empty(UnattendValidator.Validate(plan).Errors);
    }

    [Theory]
    [InlineData("NOME-LONGO-DEMAIS")]
    [InlineData("com espaço")]
    [InlineData("123456")]
    [InlineData("a.b")]
    public void RejectsInvalidComputerNames(string name) =>
        Rejects("general.computerName", new() { General = new() { ComputerName = name } });

    [Fact]
    public void RejectsBadAccounts()
    {
        Rejects("accounts.empty", Accounts(new UnattendAccount()));
        Rejects("accounts.name", Accounts(new UnattendAccount { Name = "Administrator" }));
        Rejects("accounts.duplicate", Accounts(new UnattendAccount { Name = "a" }, new UnattendAccount { Name = "A" }));
        Rejects("accounts.administrator", Accounts(new UnattendAccount { Name = "a", Administrator = false }));
        Rejects("accounts.administrator", Accounts());
        Rejects("accounts.administrator", Accounts(
            new UnattendAccount { Name = "a", Administrator = false }, new UnattendAccount { Name = "b" }));
    }

    [Fact]
    public void RejectsEmptyScriptsBadXmlAndBadCharacters()
    {
        Rejects("scripts.empty", new() { AppsAndScripts = new() { Scripts = [new(UnattendScriptStage.System, UnattendScriptType.Ps1, "  ")] } });
        Rejects("xml.chars", new() { AppsAndScripts = new() { Scripts = [new(UnattendScriptStage.System, UnattendScriptType.Ps1, "a\u0001b")] } });
        Rejects("wifi.password", new() { AccountsAndNetwork = new() { Wifi = new() { Mode = UnattendWifiMode.Configure, Ssid = "x", Password = "123" } } });
        Rejects("general.productKey", new() { General = new() { ProductKey = "123" } });
    }

    [Fact]
    public void WarnsAboutRiskyChoicesWithoutBlocking()
    {
        var result = UnattendValidator.Validate(Preset(UnattendPresets.VirtualMachine));
        Assert.True(result.IsValid);
        Assert.Contains(result.Warnings, w => w.Code == "accounts.emptyPassword");
    }

    [Fact]
    public void WarnsAboutX86OnlyForWindows11Target()
    {
        var plan = new UnattendPlan { General = new() { Architecture = UnattendArchitecture.X86 } };

        Assert.Contains(UnattendValidator.Validate(plan, isWindows10: false).Warnings, w => w.Code == "general.x86");
        Assert.DoesNotContain(UnattendValidator.Validate(plan, isWindows10: true).Warnings, w => w.Code == "general.x86");
    }

    [Theory]
    [InlineData("<!DOCTYPE unattend [<!ENTITY e SYSTEM \"file:///C:/Windows/win.ini\">]><unattend xmlns=\"urn:schemas-microsoft-com:unattend\">&e;</unattend>")]
    [InlineData("<unattend")]
    [InlineData("<root />")]
    public void RejectsUnsafeOrForeignDocuments(string xml) => Assert.False(UnattendValidator.ValidateXml(xml).IsValid);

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
}
