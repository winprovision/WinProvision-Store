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
        model.PeMode = model.PeModes[2];
        model.UseNotAutounattendName = true;

        Assert.True(model.IsXmlValid);
        Assert.Equal(4, model.PeModes.Count);
        Assert.Equal(UnattendPeMode.GeneratedScript, model.Plan.DiskAndPe.PeMode);
        Assert.Equal("notautounattend.xml", model.Plan.OutputOptions.FileName);
    }

    [Fact]
    public void AccountsCanBeAddedEditedAndRemoved()
    {
        var model = new UnattendViewModel();

        model.SaveAccount(null, new UnattendAccount { Name = "maria", Administrator = false });
        Assert.Equal(2, model.Accounts.Count);
        model.SaveAccount(model.Accounts[1].Account, new UnattendAccount { Name = "joana" });
        Assert.Equal("joana", model.Plan.AccountsAndNetwork.Accounts[1].Name);
        model.RemoveAccountCommand.Execute(model.Accounts[1]);
        Assert.Single(model.Accounts);
    }

    [Fact]
    public void AppsScriptsAndTweaksStayInSyncWithThePlan()
    {
        var model = new UnattendViewModel();

        model.ClearAppsCommand.Execute(null);
        model.Apps[0].IsChecked = true;
        Assert.Equal([model.Apps[0].Id], model.Plan.AppsAndScripts.RemovedApps);

        model.ScriptStage = model.ScriptStages[0];
        model.ScriptText = "Write-Output 1";
        model.ScriptText = "Write-Output 2";
        Assert.Equal("Write-Output 2", Assert.Single(model.Plan.AppsAndScripts.Scripts, s => s.Stage == UnattendScriptStage.System).Content);
        model.ScriptText = "";
        Assert.DoesNotContain(model.Plan.AppsAndScripts.Scripts, s => s.Stage == UnattendScriptStage.System);

        model.InsertWinProvisionCommand.Execute(null);
        Assert.Contains("winprovision", model.ScriptText, StringComparison.OrdinalIgnoreCase);
        Assert.Single(model.Plan.AppsAndScripts.Scripts);

        model.TweakFilter = model.TweakFilters[1];
        model.Tweaks[0].IsChecked = true;
        Assert.Contains(model.Tweaks[0].Id, model.Plan.System.Tweaks);
    }

    [Fact]
    public void ImportRestoresThePlan()
    {
        var path = Path.Combine(Path.GetTempPath(), $"unattend-{Guid.NewGuid():N}.xml");
        try
        {
            var source = new UnattendViewModel { ComputerName = "IMPORTADO" };
            File.WriteAllText(path, source.PreviewText());
            var model = new UnattendViewModel();

            model.Import(path);

            Assert.Equal("IMPORTADO", model.ComputerName);
            Assert.Null(model.SelectedPreset);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SummaryAndScriptPreviewFollowTheDiskChoice()
    {
        var model = new UnattendViewModel();

        Assert.Contains("GPT", model.Summary[1], StringComparison.Ordinal);
        Assert.Contains("diskpart.exe", model.PeScriptText(), StringComparison.Ordinal);
        var fixedDisk = model.Summary[1];
        model.PartitionAsk = true;
        Assert.NotEqual(fixedDisk, model.Summary[1]);
        Assert.Contains("ERASE", model.Summary[1], StringComparison.Ordinal);
    }

    [Fact]
    public void ClickingAProblemOpensTheTabThatFixesIt()
    {
        var model = new UnattendViewModel { ComputerName = "1234", DiskIndex = -1 };

        var disk = model.Problems.Single(p => p.Tab == 1);
        Assert.Contains(model.Problems, p => p.Tab == 0);
        model.OpenProblemCommand.Execute(disk);
        Assert.True(model.IsDiskTab);
        Assert.True(model.IsAdvancedOpen);
    }

    [Fact]
    public void InstallStepControlsEditTheSamePlanAsTheAdvancedTabs()
    {
        var model = new UnattendViewModel();

        model.PartitionAutomatic = true;
        Assert.Equal(UnattendPeMode.GeneratedScript, model.Plan.DiskAndPe.PeMode);
        Assert.True(model.IsGeneratedScript);
        Assert.True(model.HasPartitionOptions);
        model.PartitionAsk = true;
        Assert.Equal(UnattendPeMode.GeneratedScript, model.Plan.DiskAndPe.PeMode);
        Assert.True(model.Plan.DiskAndPe.AskTargetDisk);
        Assert.True(model.PartitionAsk);
        Assert.False(model.UsesFixedDisk);
        model.PartitionAutomatic = true;
        Assert.False(model.Plan.DiskAndPe.AskTargetDisk);
        Assert.True(model.UsesFixedDisk);

        model.SkipOobeScreens = false;
        Assert.Equal(UnattendExpressSettings.Interactive, model.Plan.System.ExpressSettings);

        Assert.True(model.PreventDeviceEncryption);
        model.PreventDeviceEncryption = false;
        Assert.DoesNotContain("PreventDeviceEncryption", model.Plan.System.Tweaks);
        model.PreventDeviceEncryption = true;
        Assert.Contains("PreventDeviceEncryption", model.Plan.System.Tweaks);

        model.LocalAccountName = "Usuario";
        Assert.Equal("Usuario", model.Plan.AccountsAndNetwork.Accounts[0].Name);
        Assert.Equal(UnattendAccountMode.LocalAccounts, model.Plan.AccountsAndNetwork.Mode);

        model.AutoLogonFirstAccount = false;
        Assert.Equal(UnattendAutoLogonMode.None, model.Plan.AccountsAndNetwork.AutoLogon);

        model.RemoveRecommendedApps = false;
        Assert.Empty(model.Plan.AppsAndScripts.RemovedApps);
        model.RemoveRecommendedApps = true;
        Assert.NotEmpty(model.Plan.AppsAndScripts.RemovedApps);
        Assert.True(model.RemoveRecommendedApps);

        model.DriverPathsText = "  D:\\Drivers\\IRST \n\n E:\\VirtIO  ";
        Assert.Equal([@"D:\Drivers\IRST", @"E:\VirtIO"], model.Plan.DiskAndPe.DriverPaths);
        Assert.True(model.IsXmlValid);
    }
}
