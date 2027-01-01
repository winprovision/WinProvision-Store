using WinProvision.Gui.Features.Unattend;
using WinProvision.Providers.Provisioning.Unattend;
using Xunit;

namespace WinProvision.Gui.Tests;

/// <summary>BLOCO-258/259: estado da tela "Arquivo de resposta".</summary>
public sealed class UnattendViewModelTests
{
    [Fact]
    public void StartsWithTheDefaultPresetAndAValidFile()
    {
        var model = new UnattendViewModel();

        Assert.True(model.IsXmlValid);
        Assert.Single(model.Accounts);
        Assert.Equal(4, model.Summary.Count);
        Assert.Contains("<unattend", model.PreviewText());
        Assert.DoesNotContain("Schneegans", string.Join(' ', model.Tabs.Select(t => t.Label).Concat(model.Summary)));
    }

    [Fact]
    public void EditingFieldsChangesThePlanAndValidation()
    {
        var model = new UnattendViewModel();

        model.ComputerName = "NOME-LONGO-DEMAIS";
        Assert.False(model.IsXmlValid);
        Assert.NotEmpty(model.Problems);

        model.ComputerName = "PC01";
        model.UseNotAutounattendName = true;

        Assert.True(model.IsXmlValid);
        Assert.Equal("notautounattend.xml", model.Plan.OutputOptions.FileName);
    }

    [Fact]
    public void AccountsCanBeAddedEditedAndRemoved()
    {
        var model = new UnattendViewModel();

        model.SaveAccount(null, new UnattendAccount { Name = "maria", Administrator = false });
        Assert.Equal(2, model.Accounts.Count);
        model.SaveAccount(model.Accounts[1].Account, new UnattendAccount { Name = "joana", Administrator = false });
        Assert.Equal("joana", model.Plan.AccountsAndNetwork.Accounts[1].Name);
        model.RemoveAccountCommand.Execute(model.Accounts[1]);
        Assert.Single(model.Accounts);
    }

    [Fact]
    public void TheFirstAccountIsAlwaysAnAdministrator()
    {
        var model = new UnattendViewModel();
        model.SaveAccount(null, new UnattendAccount { Name = "maria", Administrator = false });

        model.SaveAccount(model.Accounts[0].Account, new UnattendAccount { Name = "Admin", Administrator = false });
        Assert.True(model.Plan.AccountsAndNetwork.Accounts[0].Administrator);
        Assert.False(model.Plan.AccountsAndNetwork.Accounts[1].Administrator);

        model.RemoveAccountCommand.Execute(model.Accounts[0]);
        var only = Assert.Single(model.Plan.AccountsAndNetwork.Accounts);
        Assert.Equal("maria", only.Name);
        Assert.True(only.Administrator);

        Assert.False(new UnattendAccountEditor(only, isFirst: true).CanChooseAdministrator);
        Assert.True(new UnattendAccountEditor(only with { Administrator = false }, isFirst: true).IsAdministrator);
        Assert.True(new UnattendAccountEditor(null, isFirst: false).CanChooseAdministrator);
    }

    [Fact]
    public void ScriptsStayInSyncWithThePlan()
    {
        var model = new UnattendViewModel();

        model.ScriptStage = model.ScriptStages[0];
        model.ScriptText = "Write-Output 1";
        model.ScriptText = "Write-Output 2";
        Assert.Equal("Write-Output 2", Assert.Single(model.Plan.AppsAndScripts.Scripts).Content);
        model.ScriptText = "";
        Assert.Empty(model.Plan.AppsAndScripts.Scripts);
    }

    [Fact]
    public void SummaryAndScriptPreviewFollowTheDiskChoice()
    {
        var model = new UnattendViewModel();

        Assert.Contains("Windows Setup", model.Summary[1], StringComparison.Ordinal);
    }

    [Fact]
    public void ClickingAProblemOpensTheTabThatFixesIt()
    {
        var model = new UnattendViewModel
        {
            ComputerName = "1234",
            PagingMode = new UnattendViewModel().PagingModes.Single(m => m.Value is WinProvision.Providers.Provisioning.Unattend.UnattendPagingFileMode.Custom),
            PagingInitialMb = 4096,
            PagingMaximumMb = 1024,
        };

        var system = model.Problems.Single(p => p.Tab == (int)UnattendSection.System);
        Assert.Contains(model.Problems, p => p.Tab == (int)UnattendSection.General);
        model.OpenProblemCommand.Execute(system);
        Assert.True(model.IsSystemTab);
        Assert.True(model.IsAdvancedOpen);
    }

    [Fact]
    public void InstallStepControlsEditTheSamePlanAsTheAdvancedTabs()
    {
        var model = new UnattendViewModel();

        model.SkipOobeScreens = false;
        Assert.Equal(UnattendExpressSettings.Interactive, model.Plan.System.ExpressSettings);

        Assert.True(model.PreventDeviceEncryption);
        model.PreventDeviceEncryption = false;
        Assert.False(model.Plan.System.PreventDeviceEncryption);
        model.PreventDeviceEncryption = true;
        Assert.Contains("PreventDeviceEncryption", model.PreviewText(), StringComparison.Ordinal);

        model.LocalAccountName = "Usuario";
        Assert.Equal("Usuario", model.Plan.AccountsAndNetwork.Accounts[0].Name);
        Assert.Equal(UnattendAccountMode.LocalAccounts, model.Plan.AccountsAndNetwork.Mode);

        Assert.True(model.IsXmlValid);
    }

    [Fact]
    public void EditionModeSwitchesBetweenSelectorFirmwareAndInteractive()
    {
        var model = new UnattendViewModel { SelectorEdition = () => "enterprise" };

        model.EditionMode = model.EditionModes.Single(m => Equals(m.Value, UnattendCatalogs.FirmwareEdition));
        Assert.Equal(UnattendCatalogs.FirmwareEdition, model.Plan.General.Edition);

        model.EditionMode = model.EditionModes.Single(m => Equals(m.Value, UnattendCatalogs.InteractiveEdition));
        Assert.Equal(UnattendCatalogs.InteractiveEdition, model.Plan.General.Edition);

        model.EditionMode = model.EditionModes.Single(m => Equals(m.Value, "selector"));
        Assert.Equal("enterprise", model.Plan.General.Edition);
    }

    [Fact]
    public void WifiSummaryReflectsConfiguredSsid()
    {
        var model = new UnattendViewModel();
        model.WifiMode = model.WifiModes.Single(m => Equals(m.Value, UnattendWifiMode.Configure));
        model.WifiSsid = "MinhaRede";

        Assert.Contains("MinhaRede", model.WifiSummary, StringComparison.Ordinal);
    }
}
