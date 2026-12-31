using WinProvision.Contracts.Operations;
using WinProvision.Gui.Features.Provisioning;
using WinProvision.Providers.Provisioning.Profile;
using Xunit;

namespace WinProvision.Gui.Tests;

public sealed class ProvisioningPageTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "wp-provisioning-" + Guid.NewGuid().ToString("N"));
    private readonly FakeGist _gist = new();
    private readonly List<LoadedProfile> _applied = [];

    private readonly List<bool> _newUsers = [];

    private ProvisioningViewModel Create() => new(
        (profile, newUsers, _) =>
        {
            _applied.Add(profile);
            _newUsers.Add(newUsers);
            return Task.FromResult(new ProvisioningReport(false, [new("validation", ProvisioningStepStatus.Applied, "ok", 0)]));
        },
        _gist, _directory, new ProvisioningLog(Path.Combine(_directory, "provisioning.log")))
    {
        Confirm = (_, _, _) => Task.FromResult(true),
    };

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void AFreshLibraryStartsWithOneEmptyProfileThatIsNotWrittenUntilUsed()
    {
        var vm = Create();

        var entry = Assert.Single(vm.Profiles);
        Assert.Empty(ProvisioningProfileValidator.Validate(entry.Profile));
        Assert.Null(entry.Profile.Appearance.Theme);
        Assert.True(Assert.Single(vm.Cards).IsSelected);
        Assert.False(Directory.Exists(_directory));
    }

    [Fact]
    public async Task NewUsersAreIncludedOnlyWhenTheBoxIsChecked()
    {
        var vm = Create();
        Assert.False(vm.ApplyToNewUsers);

        await vm.ApplyCommand.ExecuteAsync(null);
        vm.ApplyToNewUsers = true;
        await vm.ApplyCommand.ExecuteAsync(null);

        Assert.Equal([false, true], _newUsers);
    }

    [Fact]
    public async Task ApplyRunsTheProfileLoadedByTheBackendOnlyAfterConfirmation()
    {
        var vm = Create();
        vm.Confirm = (_, _, _) => Task.FromResult(false);
        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.Empty(_applied);

        vm.Confirm = (_, _, _) => Task.FromResult(true);
        await vm.ApplyCommand.ExecuteAsync(null);

        Assert.Equal(vm.SelectedProfile.Name, Assert.Single(_applied).Profile.Metadata!.Name);
    }

    [Fact]
    public void StepperWalksTheFourStepsAndHidesTheEdgeButtons()
    {
        var vm = Create();

        Assert.Equal(4, vm.Steps.Count);
        Assert.True(vm.IsStartStep);
        Assert.False(vm.CanGoPrevious);
        Assert.Equal("Próximo: Sistema e Privacidade", vm.NextLabel);

        for (var i = 1; i < ProvisioningViewModel.StepCount; i++)
            vm.NextStepCommand.Execute(null);

        Assert.True(vm.IsApplyStep);
        Assert.False(vm.CanGoNext);
        Assert.All(vm.Steps.Take(3), step => Assert.True(step.IsDone));
        Assert.True(vm.Steps[3].IsActive);

        vm.PreviousStepCommand.Execute(null);
        Assert.True(vm.IsPersonalizationStep);
        Assert.False(vm.Steps[3].IsDone);
    }

    [Fact]
    public void FirstLogonCommandPointsToTheProfileFile()
    {
        var vm = Create();

        Assert.Equal($"winprovision apply \"{vm.SelectedProfile.Path}\"", vm.FirstLogonCommand);
        Assert.DoesNotContain("gist", vm.FirstLogonCommand, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("gist", vm.SyncText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ThemeSegmentAndTaskbarTogglesEditTheProfile()
    {
        var vm = Create();

        vm.IsThemeLight = true;
        Assert.True(vm.IsThemeLight);
        Assert.False(vm.IsThemeDark);
        Assert.Equal(ThemeMode.Light, vm.SelectedProfile.Profile.Appearance.Theme!.SystemMode);
        Assert.Equal(ThemeMode.Light, vm.SelectedProfile.Profile.Appearance.Theme.AppsMode);

        vm.IsThemeSystem = true;
        Assert.True(vm.IsThemeSystem);
        Assert.Equal(ThemeMode.SystemDefault, vm.SelectedProfile.Profile.Appearance.Theme.AppsMode);

        // Sem valor no perfil as chaves mostram o padrão do Windows 11; mexer grava a escolha.
        Assert.True(vm.WidgetsVisible);
        vm.WidgetsVisible = false;
        vm.ClockSecondsVisible = true;
        var bar = vm.SelectedProfile.Profile.Appearance.Taskbar!;
        Assert.False(bar.ShowWidgets);
        Assert.True(bar.ShowClockSeconds);
        Assert.Null(bar.AutoHide);
    }

    [Fact]
    public void AdvancedFeaturesShowAShortSummaryOnTheRow()
    {
        var vm = Create();
        Assert.Equal("Não configurado", vm.TerminalSummary);
        Assert.Equal("Não configurado", vm.AssociationsSummary);

        vm.TerminalProfileIndex = 1;
        vm.TerminalFontFace = "Cascadia Code";
        vm.NewVariableName = "EDITOR";
        vm.NewVariableValue = "code";
        vm.AddVariableCommand.Execute(null);

        Assert.Equal("PowerShell, Cascadia Code", vm.TerminalSummary);
        Assert.Equal("1 variável", vm.VariablesSummary);
        Assert.Equal("2 ajustes ativos", vm.SummarySystem);
    }

    [Fact]
    public void WindowsSettingsAndLockScreenSurviveSaveAndReload()
    {
        var vm = Create();
        vm.ProfileTweaks.Single(t => t.Id == "DisableUac").IsChecked = true;
        vm.RecommendedProfileAppsCommand.Execute(null);
        vm.DisableLockScreenTips = true;
        vm.Prompt = (_, _, _) => Task.FromResult<string?>("o/r/bloqueio.png");
        vm.AddRemoteLockScreenImageCommand.Execute(null);

        var reloaded = Create();
        var saved = reloaded.SelectedProfile.Profile;

        Assert.Equal(["DisableUac"], saved.System.Tweaks!);
        Assert.Contains("Copilot", saved.System.RemovedApps!);
        Assert.True(reloaded.ProfileApps.Single(a => a.Id == "Copilot").IsChecked);
        Assert.True(reloaded.DisableLockScreenTips);
        Assert.Equal("bloqueio.png", reloaded.LockScreenImageName);
        Assert.DoesNotContain(reloaded.ProfileTweaks, t => t.Id is "EnableLongPaths" or "AllowPowerShellScripts");

        reloaded.ClearProfileAppsCommand.Execute(null);
        reloaded.ProfileTweaks.Single(t => t.Id == "DisableUac").IsChecked = false;
        reloaded.RemoveLockScreenImageCommand.Execute(null);
        reloaded.DisableLockScreenTips = false;

        var cleared = Create().SelectedProfile.Profile;
        Assert.Null(cleared.System.Tweaks);
        Assert.Null(cleared.System.RemovedApps);
        Assert.Null(cleared.Appearance.LockScreen);
    }

    [Fact]
    public async Task EmptyListsAndEmptyLockScreenAreNotCountedAsChanges()
    {
        var source = Path.Combine(_directory, "origem");
        Directory.CreateDirectory(source);
        await File.WriteAllTextAsync(Path.Combine(source, "vazio.json"), """
            { "schemaVersion": 3, "appearance": { "lockScreen": {} }, "system": { "tweaks": [], "removedApps": [] } }
            """);
        var vm = Create();
        var empty = vm.SummarySystem;

        await vm.ImportFileAsync(Path.Combine(source, "vazio.json"));

        Assert.Equal("vazio", vm.SelectedProfile.Name);
        Assert.Equal(empty, vm.SummarySystem);
        Assert.False(vm.Readiness[2].IsOk);
        Assert.DoesNotContain("bloqueio", vm.ReviewCards[2].Summary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Lock screen", vm.ReviewCards[2].Summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ImportKeepsImagesAlongsideTheProfile()
    {
        var source = Path.Combine(_directory, "origem");
        Directory.CreateDirectory(source);
        await File.WriteAllBytesAsync(Path.Combine(source, "fundo.png"), [1]);
        await File.WriteAllTextAsync(Path.Combine(source, "profile.json"), """
            { "schemaVersion": 3, "metadata": { "name": "Com imagem" },
              "appearance": { "wallpaper": { "mode": "Single", "items": [ { "relativePath": "fundo.png" } ] } } }
            """);
        var vm = Create();

        await vm.ImportFileAsync(Path.Combine(source, "profile.json"));

        var item = Assert.Single(vm.SelectedProfile.Profile.Appearance.Wallpaper!.Items);
        Assert.True(File.Exists(Path.Combine(_directory, item.RelativePath!)));
    }

    [Fact]
    public void PreviewFollowsThemeAccentAndSlides()
    {
        var vm = Create();
        vm.IsSystemLight = true;
        vm.IsAppsLight = true;
        vm.ToggleAccentCommand.Execute("#9A4FBF");

        Assert.Equal("#F3F3F3", vm.TaskbarColor);
        Assert.Equal("#FBFBFB", vm.WindowColor);
        Assert.Equal("#9A4FBF", vm.AccentPreview);

        vm.IsSystemDark = true;
        Assert.Equal("#202020", vm.TaskbarColor);

        vm.IsSlideshow = true;
        vm.AddImage(new WallpaperItem { RemoteRef = "o/r/um.png" });
        vm.AddImage(new WallpaperItem { RemoteRef = "o/r/dois.png" });
        Assert.Equal("2 / 2", vm.SlideLabel);
        vm.NextSlideCommand.Execute(null);
        Assert.Equal("um.png", vm.PreviewCaption);
        vm.PreviousSlideCommand.Execute(null);
        Assert.Equal("dois.png", vm.PreviewCaption);

        var saved = Create().SelectedProfile.Profile;
        Assert.Equal(WallpaperMode.Slideshow, saved.Appearance.Wallpaper!.Mode);
        Assert.Equal(2, saved.Appearance.Wallpaper.Items.Count);
        Assert.Equal(ThemeMode.Dark, saved.Appearance.Theme!.SystemMode);
    }

    [Fact]
    public void SingleModeReplacesImageAndKeepsOnlyOne()
    {
        var vm = Create();
        vm.AddImage(new WallpaperItem { RemoteRef = "o/r/um.png" });
        vm.AddImage(new WallpaperItem { RemoteRef = "o/r/dois.png" });
        Assert.Single(vm.Thumbs);
        Assert.Single(vm.SelectedProfile.Profile.Appearance.Wallpaper!.Items);
        Assert.Equal("o/r/dois.png", vm.SelectedProfile.Profile.Appearance.Wallpaper.Items[0].RemoteRef);

        vm.IsSlideshow = true;
        vm.AddImage(new WallpaperItem { RemoteRef = "o/r/tres.png" });
        Assert.Equal(2, vm.Thumbs.Count);
        Assert.Equal(2, vm.SelectedProfile.Profile.Appearance.Wallpaper.Items.Count);

        vm.AddImage(new WallpaperItem { RemoteRef = "invalida" });
        Assert.Equal(2, vm.Thumbs.Count);

        vm.IsSingle = true;
        Assert.Single(vm.Thumbs);
        Assert.Single(vm.SelectedProfile.Profile.Appearance.Wallpaper.Items);
        Assert.Equal("o/r/tres.png", vm.SelectedProfile.Profile.Appearance.Wallpaper.Items[0].RemoteRef);
    }

    [Fact]
    public void HistoryComesFromTheProvisioningLog()
    {
        var log = new ProvisioningLog(Path.Combine(_directory, "provisioning.log"));
        log.Write("Início: Antigo.");
        log.Write("validation: Applied - perfil válido.");
        log.Write("Fim.");
        log.Write("Início: Com falha.");
        log.Write("package:winget:X: Failed - instalar X: erro");
        log.Write("Fim.");

        var vm = Create();

        Assert.Equal(["Com falha", "Antigo"], vm.Runs.Select(run => run.Title));
        Assert.Contains("Failed", vm.RunLog);
        vm.ShowsCompletedRuns = true;
        Assert.Equal("Antigo", Assert.Single(vm.Runs).Title);
        vm.ShowsAlertRuns = true;
        Assert.Equal("Com falha", Assert.Single(vm.Runs).Title);
    }

    [Fact]
    public async Task ApplyingReportsTheResultAndRefreshesTheHistory()
    {
        var log = new ProvisioningLog(Path.Combine(_directory, "provisioning.log"));
        var vm = new ProvisioningViewModel(
            (profile, _, _) =>
            {
                log.Write($"Início: {profile.Profile.Metadata!.Name}.");
                log.Write("package:winget:X: Failed - instalar X: erro");
                log.Write("Fim.");
                return Task.FromResult(new ProvisioningReport(false, [new("package:winget:X", ProvisioningStepStatus.Failed, "erro", 1)]));
            },
            _gist, _directory, log)
        {
            Confirm = (_, _, _) => Task.FromResult(true),
        };

        await vm.ApplyCommand.ExecuteAsync(null);

        Assert.Contains("erro", vm.StatusMessage);
        Assert.False(vm.IsBusy);
        Assert.Equal(vm.SelectedProfile.Name, Assert.Single(vm.Runs).Title);
    }

    [Fact]
    public void ProvisioningInterfaceNeverMentionsGSudo()
    {
        var folder = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "Apps", "WinProvision.Gui", "Features", "Provisioning"));
        var files = Directory.GetFiles(folder);

        Assert.NotEmpty(files);
        Assert.All(files, file => Assert.DoesNotContain("gsudo", File.ReadAllText(file), StringComparison.OrdinalIgnoreCase));
    }

    internal sealed class FakeGist : IProfileGitHubClient
    {
        public string Content { get; set; } = "";

        public Task<OperationResult<string>> GetGistFileAsync(string gistId, string fileName, CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok(Content));

        public Task<OperationResult<byte[]>> GetRepositoryFileAsync(GitHubFileRef file, CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok<byte[]>([1]));

        public Task<OperationResult<string>> SaveGistFileAsync(string? gistId, string fileName, string content, CancellationToken cancellationToken = default)
        {
            Content = content;
            return Task.FromResult(OperationResults.Ok(gistId ?? "abc123"));
        }
    }
}
