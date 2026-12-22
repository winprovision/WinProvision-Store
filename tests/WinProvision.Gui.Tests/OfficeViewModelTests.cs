using WinProvision.Contracts.Operations;
using WinProvision.Gui.Features.Office;
using WinProvision.Providers.Provisioning.Office;
using Xunit;

namespace WinProvision.Gui.Tests;

public sealed class OfficeViewModelTests
{
    private readonly List<OfficeDeploymentPlan> _installed = [];
    private bool _confirm = true;

    private OfficeViewModel Create(string url = "https://example.test/odt.exe", OperationResult? result = null) => new(
        new OfficeActions(
            (_, plan, _, _) =>
            {
                _installed.Add(plan);
                return Task.FromResult(result ?? OperationResult.Ok());
            }),
        _ => Task.FromResult(_confirm),
        url,
        new string('a', 64));

    [Theory]
    [InlineData("Word", "office/media/word.png")]
    [InlineData("Visio", "office/media/visio-normalized.png")]
    [InlineData("OneDrive", "office/media/onedrive.png")]
    public void IconFilePointsToTheCdnMedia(string app, string? expected) =>
        Assert.Equal(expected, OfficeViewModel.IconFile(app));

    [Fact]
    public void DefaultsToHomeAndListsOnlyItsApps()
    {
        var vm = Create();

        var ids = vm.AvailableApps().Select(app => app.Id).ToList();

        Assert.Equal("HomeBusiness2024Retail", vm.SelectedProduct.Value);
        Assert.Contains("Word", ids);
        Assert.Contains("Visio", ids);
        Assert.DoesNotContain("Access", ids);
    }

    [Fact]
    public void SelectedAppsBecomeSuitePlanAndSeparateProducts()
    {
        var vm = Create();
        vm.SelectedArchitecture = vm.Architectures.Single(a => a.Value == "32");

        var plans = vm.BuildPlans(["Word", "Excel", "Visio"]);

        Assert.Equal(["HomeBusiness2024Retail", "VisioPro2024Volume"], plans.Select(p => p.ProductId));
        Assert.DoesNotContain("Word", plans[0].ExcludedApps);
        Assert.Contains("PowerPoint", plans[0].ExcludedApps);
        Assert.Equal("PerpetualVL2024", plans[1].Channel);
        Assert.Equal("32", plans[1].Architecture);
    }

    [Fact]
    public void SettingsRoundTripWithoutPersistingToolDefaults()
    {
        var vm = Create();
        vm.SelectedProduct = vm.Products.Single(p => p.Value == "O365ProPlusRetail");
        var stored = vm.ToSettings();

        var other = Create();
        other.Load(stored);

        Assert.Equal("", stored.ToolUrl);
        Assert.Equal(stored, other.ToSettings());
        Assert.Equal("https://example.test/odt.exe", other.ToolUrl);
    }

    [Fact]
    public async Task InstallNeedsToolSourceAndSingleConfirmation()
    {
        var withoutTool = Create(url: "");
        await withoutTool.InstallAsync(["Word"]);
        Assert.Contains("WINPROVISION_ODT_SHA256", withoutTool.StatusMessage);

        _confirm = false;
        await Create().InstallAsync(["Word"]);
        Assert.Empty(_installed);

        _confirm = true;
        var vm = Create();
        await vm.InstallAsync(["Word", "Project"]);
        Assert.Equal(2, _installed.Count);
        Assert.Equal("Office instalado.", vm.StatusMessage);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task InstallShowsEngineFailure()
    {
        var vm = Create(result: OperationResult.Fail(OperationErrorCode.Timeout, "Tempo esgotado."));

        await vm.InstallAsync(["Word"]);

        Assert.Equal("Tempo esgotado.", vm.StatusMessage);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task ExportWritesConfigurationXml()
    {
        var path = Path.Combine(Path.GetTempPath(), $"office-{Guid.NewGuid():N}.xml");
        try
        {
            await Create(url: "").ExportAsync(["Word"], path);

            Assert.Contains("HomeBusiness2024Retail", await File.ReadAllTextAsync(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void DetectedOfficeSelectsItsProductAndApps()
    {
        var installed = new OfficeInstallation(
            ["O365ProPlusRetail"], "16.0.1", "64", "pt-br", "Current",
            new Dictionary<string, IReadOnlyList<string>> { ["O365ProPlusRetail"] = ["teams"] });
        var ok = Task.FromResult(OperationResult.Ok());
        var vm = new OfficeViewModel(
            new OfficeActions((_, _, _, _) => ok, () => installed),
            _ => Task.FromResult(true));

        vm.Refresh();

        Assert.Equal("O365ProPlusRetail", vm.SelectedProduct.Value);
        Assert.Contains("Word", vm.SelectedIds());
        Assert.DoesNotContain("Teams", vm.SelectedIds());
        Assert.DoesNotContain("Visio", vm.SelectedIds());
        Assert.Contains($"({vm.SelectedIds().Count})", vm.Actions.Last().Label);
        Assert.Contains("v16.0.1", vm.VisibleItems.First(row => row.Title == "Word").Subtitle);
        Assert.Equal("Instalado", vm.VisibleItems.First(row => row.Title == "Word").StatusText);
        Assert.Equal("Não instalado", vm.VisibleItems.First(row => row.Title == "Microsoft Teams").StatusText);
    }

    [Fact]
    public void SelectAllMarksSuiteAppsOnlyAndClearRemovesEverything()
    {
        var vm = Create();
        vm.SelectAllCommand.Execute(null);

        Assert.Equal(["Visio", "Project"], vm.ExtraRows.Select(row => (string)row.Source!));
        Assert.All(vm.SuiteRows, row => Assert.True(row.IsSelected));
        Assert.All(vm.ExtraRows, row => Assert.False(row.IsSelected));
        Assert.All(vm.ExtraRows, row => Assert.Equal("Opcional", row.Subtitle));

        vm.ExtraRows[0].IsSelected = true;
        vm.ClearSelectionCommand.Execute(null);
        Assert.Empty(vm.SelectedIds());
    }

    [Fact]
    public void ComputerPanelCountsInstalledApps()
    {
        var installed = new OfficeInstallation(
            ["HomeBusiness2024Retail"], "16.0.1", "64", "pt-br", "Current",
            new Dictionary<string, IReadOnlyList<string>> { ["HomeBusiness2024Retail"] = ["outlook"] });
        var vm = new OfficeViewModel(
            new OfficeActions((_, _, _, _) => Task.FromResult(OperationResult.Ok()), () => installed),
            _ => Task.FromResult(true));

        vm.Refresh();

        var count = vm.ComputerRows.Count(row => row.IsInstalled);
        Assert.Equal($"{count} de {vm.ComputerRows.Count} instalados", vm.InstalledCountText);
        Assert.False(vm.ComputerRows.Single(row => row.Title == "Outlook").IsInstalled);
    }

    [Fact]
    public void SameChannelProductsShareOneXmlAndPreviewHidesTheKey()
    {
        var vm = Create();
        vm.SelectedProduct = vm.Products.Single(p => p.Value == "ProPlus2024Volume");
        vm.PidKey = "abcde-12345-fghij-67890-klmno";
        vm.SharedLicensing = true;
        vm.AdditionalLanguages.Single(l => l.Value == "en-us").IsSelected = true;
        vm.SelectAllCommand.Execute(null);
        foreach (var row in vm.ExtraRows)
            row.IsSelected = true;

        var plan = Assert.Single(vm.BuildPlans(vm.SelectedIds()));

        Assert.Equal(["VisioPro2024Volume", "ProjectPro2024Volume"], plan.AdditionalProducts.Select(p => p.ProductId));
        Assert.Equal(["pt-br", "en-us"], plan.Languages);
        Assert.Contains("SharedComputerLicensing", vm.ConfigurationXml);
        Assert.DoesNotContain("ABCDE-12345", vm.ConfigurationXml);
    }

    [Fact]
    public async Task RemovalNeedsConfirmationAndPassesTheCleanupChoice()
    {
        var calls = new List<bool>();
        var confirm = false;
        var vm = new OfficeViewModel(
            new OfficeActions((_, _, _, _) => Task.FromResult(OperationResult.Ok()), Uninstall: (aggressive, _, _) =>
            {
                calls.Add(aggressive);
                return Task.FromResult(OperationResult.Ok("Office removido."));
            }),
            _ => Task.FromResult(true))
        {
            ConfirmRemoval = _ => Task.FromResult(confirm),
        };
        Assert.False(vm.CanRemoveOffice);
        vm.AggressiveRemoval = true;

        await vm.RemoveOfficeCommand.ExecuteAsync(null);
        Assert.Empty(calls);

        confirm = true;
        await vm.RemoveOfficeCommand.ExecuteAsync(null);
        Assert.Equal([true], calls);
        Assert.Equal("Office removido.", vm.StatusMessage);
    }

    [Fact]
    public void PinTaskbarChoiceReachesTheXml()
    {
        var vm = Create();
        vm.SelectAllCommand.Execute(null);
        Assert.Contains("Name=\"PinIconsToTaskbar\" Value=\"FALSE\"", vm.ConfigurationXml);

        vm.PinTaskbarIcons = true;

        Assert.Contains("Name=\"PinIconsToTaskbar\" Value=\"TRUE\"", vm.ConfigurationXml);
    }

    [Fact]
    public void PrimaryLanguageIsNotOfferedAsAdditional()
    {
        var vm = Create();
        Assert.False(vm.AdditionalLanguages.Single(l => l.Value == "pt-br").IsOffered);

        vm.SelectedLanguage = vm.Languages.Single(l => l.Value == "en-us");

        Assert.True(vm.AdditionalLanguages.Single(l => l.Value == "pt-br").IsOffered);
        Assert.False(vm.AdditionalLanguages.Single(l => l.Value == "en-us").IsOffered);
    }

    [Fact]
    public async Task InstallWithoutToolSourceUsesTheLocalOdtAndRejectsInvalidValues()
    {
        var vm = Create(url: "");
        vm.ToolSha256 = "";
        vm.Version = "x";
        await vm.InstallAsync(["Word"]);
        Assert.Empty(_installed);

        vm.Version = "";
        await vm.InstallAsync(["Word"]);
        Assert.Single(_installed);
    }

    [Fact]
    public void AdvancedOptionsSnapshotRestoresAndReachesTheXml()
    {
        var vm = Create();
        vm.SelectAllCommand.Execute(null);
        Assert.False(vm.AutoActivate);
        Assert.False(vm.SharedLicensing);
        var before = vm.CaptureAdvanced();

        vm.AdditionalLanguages.Single(l => l.Value == "es-es").IsSelected = true;
        vm.SharedLicensing = true;
        Assert.Contains("es-es", vm.ConfigurationXml);

        vm.ApplyAdvanced(before);
        Assert.DoesNotContain("es-es", vm.ConfigurationXml);
        Assert.False(vm.SharedLicensing);

        vm.RemoveMsi = true;
        vm.RestoreAdvancedDefaults();
        Assert.False(vm.RemoveMsi);
    }

    [Fact]
    public void VersionIsChosenFromLatestAndInstalledBuild()
    {
        var installed = new OfficeInstallation(
            ["HomeBusiness2024Retail"], "16.0.1.2", "64", "pt-br", "Current",
            new Dictionary<string, IReadOnlyList<string>>());
        var vm = new OfficeViewModel(
            new OfficeActions((_, _, _, _) => Task.FromResult(OperationResult.Ok()), () => installed),
            _ => Task.FromResult(true));
        vm.Refresh();

        Assert.Equal(["", "16.0.1.2"], vm.VersionChoices.Select(c => c.Value));
        Assert.Equal("Última versão", vm.SelectedVersion!.Label);

        vm.SelectedVersion = vm.VersionChoices[1];
        Assert.Contains("Version=\"16.0.1.2\"", vm.ConfigurationXml);
    }

    [Fact]
    public void PreviewBadgeFollowsTheBuilder()
    {
        var vm = Create();
        Assert.False(vm.IsXmlValid);

        vm.SelectAllCommand.Execute(null);
        Assert.True(vm.IsXmlValid);
        Assert.Equal("Válido para ODT", vm.XmlBadgeText);
        Assert.Equal(vm.ConfigurationXml.Split('\n').Length, vm.XmlLineNumbers.Split('\n').Length);

        vm.PidKey = "abc";
        Assert.False(vm.IsXmlValid);
    }

    [Fact]
    public async Task ComputerStateRefreshesItselfAfterInstallAndRemoval()
    {
        var office = new OfficeInstallation(
            ["HomeBusiness2024Retail"], "16.0.1.2", "64", "pt-br", "Current",
            new Dictionary<string, IReadOnlyList<string>>());
        // O registro demora duas leituras para refletir cada operação.
        OfficeInstallation? current = null, next = null;
        var delays = 0;
        var ok = Task.FromResult(OperationResult.Ok());
        var vm = new OfficeViewModel(
            new OfficeActions(
                (_, _, _, _) => { next = office; return ok; },
                () => current,
                Uninstall: (_, _, _) => { next = null; return ok; }),
            _ => Task.FromResult(true))
        {
            ConfirmRemoval = _ => Task.FromResult(true),
        };
        vm.Delay = _ =>
        {
            if (++delays % 2 == 0)
                current = next;
            return Task.CompletedTask;
        };

        await vm.InstallAsync(["Word"]);
        Assert.True(vm.ComputerRows.Single(row => row.Title == "Word").IsInstalled);

        await vm.RemoveOfficeCommand.ExecuteAsync(null);
        Assert.DoesNotContain(vm.ComputerRows, row => row.IsInstalled);
        Assert.Equal(4, delays);
    }
}
