using WinProvision.Providers.Provisioning.Unattend;
using Xunit;
using static WinProvision.Provisioning.Unattend.Tests.TestPlans;

namespace WinProvision.Provisioning.Unattend.Tests;

public sealed class ValidatorTests
{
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

    private static UnattendPlan Disk(UnattendDiskSection disk) =>
        new() { DiskAndPe = disk with { PeMode = UnattendPeMode.GeneratedScript } };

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
    }

    [Fact]
    public void RejectsBadDiskSettings()
    {
        Rejects("disk.index", Disk(new() { DiskIndex = -1 }));
        Rejects("disk.layout", Disk(new() { Layout = UnattendPartitionLayout.Mbr }) with { General = new() { Architecture = UnattendArchitecture.Arm64 } });
        Rejects("disk.layoutConflict", Disk(new() { Layout = UnattendPartitionLayout.Mbr, CustomDiskpartScript = "CONVERT GPT\nASSIGN LETTER=W\nASSIGN LETTER=S" }));
        Rejects("disk.diskpartLetters", Disk(new() { CustomDiskpartScript = "CLEAN" }));
        Rejects("disk.peScript", new() { DiskAndPe = new() { PeMode = UnattendPeMode.CustomScript } });
        Rejects("build", new() { DiskAndPe = new() { PeMode = UnattendPeMode.CustomScript, CustomPeScript = new string('x', 300) } });
        Rejects("disk.nativeLayout", new() { DiskAndPe = new() { PeMode = UnattendPeMode.Native, Layout = UnattendPartitionLayout.Automatic } });
        Rejects("disk.driverPath", new() { DiskAndPe = new() { DriverPaths = [@"D:\bad""path"] } });
        Rejects("disk.driverPath", new() { DiskAndPe = new() { DriverPaths = ["  "] } });
    }

    [Fact]
    public void RejectsEmptyScriptsBadXmlAndBadCharacters()
    {
        Rejects("scripts.empty", new() { AppsAndScripts = new() { Scripts = [new(UnattendScriptStage.System, UnattendScriptType.Ps1, "  ")] } });
        Rejects("xml.chars", new() { AppsAndScripts = new() { Scripts = [new(UnattendScriptStage.System, UnattendScriptType.Ps1, "a\u0001b")] } });
        Rejects("apps.appLocker", new() { AppsAndScripts = new() { AppLockerPolicyXml = "<!DOCTYPE x [<!ENTITY e SYSTEM \"file:///c:/x\">]><AppLockerPolicy/>" } });
        Rejects("apps.component", new() { AppsAndScripts = new() { ExtraComponents = [new("Microsoft-Windows-Shell-Setup", "specialize", "<component/>")] } });
        Rejects("wifi.password", new() { AccountsAndNetwork = new() { Wifi = new() { Mode = UnattendWifiMode.Configure, Ssid = "x", Password = "123" } } });
        Rejects("general.productKey", new() { General = new() { ProductKey = "123" } });
    }

    [Fact]
    public void WarnsAboutRiskyChoicesWithoutBlocking()
    {
        var result = UnattendValidator.Validate(Preset(UnattendPresets.VirtualMachine));
        Assert.True(result.IsValid);
        Assert.Contains(result.Warnings, w => w.Code == "disk.wipe");
        Assert.Contains(result.Warnings, w => w.Code == "accounts.emptyPassword");

        var classic = UnattendValidator.Validate(new UnattendPlan { Appearance = new() { ClassicContextMenu = true } });
        Assert.True(classic.IsValid);
        Assert.Contains(classic.Warnings, w => w.Code == "appearance.classicContextMenu");
    }

    [Fact]
    public void FirstLogonSnippetIsInsertedOnceAndUsesProcessScopedBypass()
    {
        var plan = UnattendFirstLogonBuilder.InsertWinProvision(UnattendFirstLogonBuilder.InsertWinProvision(new UnattendPlan()));
        var script = Assert.Single(plan.AppsAndScripts.Scripts);
        Assert.Equal(UnattendScriptStage.FirstLogon, script.Stage);
        Assert.Contains("Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass", script.Content);
        Assert.Contains("winprovision.exe", script.Content);
        Assert.Contains(UnattendFirstLogonBuilder.LogPath, script.Content);
        Assert.Contains("unattend-01.ps1", Files(Build(plan))["FirstLogon.ps1"]);
    }
}
