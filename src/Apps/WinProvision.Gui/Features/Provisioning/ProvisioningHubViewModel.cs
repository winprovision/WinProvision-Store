using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinProvision.Gui.Features.AppModule;
using WinProvision.Gui.Features.WinPe;
using WinProvision.Platform.Localization;

namespace WinProvision.Gui.Features.Provisioning;

/// <summary>BLOCO-714: a página Provisionamento. Cada aba usa o modelo que já existia; aqui só se guarda qual está aberta.</summary>
public sealed partial class ProvisioningHubViewModel : ObservableObject
{
    public const int SettingsTab = 0;
    public const int ProgramsTab = 1;
    public const int WindowsTab = 2;
    public const int MediaTab = 3;

    public ProvisioningHubViewModel(ProvisioningViewModel settings, AppViewModel app, WinPeViewModel winPe)
    {
        Settings = settings;
        App = app;
        WinPe = winPe;
        settings.OpenWindows = () => SelectedTab = WindowsTab;
        winPe.Config.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(WinPeAutonomousConfigViewModel.BootstrapSourceDirectory)
                or nameof(WinPeAutonomousConfigViewModel.AnswerFileMode))
                RaiseCards();
        };
    }

    /// <summary>Perfil (aba Configurações) e arquivo de resposta (aba Windows).</summary>
    public ProvisioningViewModel Settings { get; }

    public AppViewModel App { get; }

    public WinPeViewModel WinPe { get; }

    [ObservableProperty]
    private int _selectedTab;

    // ---- Os três cartões de Gerar mídia ----

    public string SettingsStatus =>
        $"{ChangeText.Of(Settings.Changes.Total)} · {Status(Settings.Readiness[1].IsOk)}";

    public string ProgramsStatus => App.ProgramsSummary;

    public string WindowsStatus => WinPe.Config.HasAnswerFile
        ? $"{Settings.Unattend.Plan.OutputOptions.FileName} · {Status(Settings.Readiness[0].IsOk)}"
        : Localizer.T("No answer file");

    public string WindowsDetail => WinPe.Config.HasAnswerFile ? Settings.InstallationSummary : "";

    /// <summary>
    /// Perfil, coleção e Office só chegam à mídia pela pasta App: sem ela, o que os cartões mostram fica de fora.
    /// </summary>
    public bool HasAppFolderWarning =>
        (App.HasProfile || App.HasCollection || App.HasOffice || Settings.Changes.Total > 0)
        && IsMissingOrEmpty(WinPe.Config.BootstrapSourceDirectory);

    private static bool IsMissingOrEmpty(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
            return true;

        try
        {
            return !Directory.Exists(folder.Trim()) || !Directory.EnumerateFiles(folder.Trim()).Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return true;
        }
    }

    private void RaiseCards()
    {
        OnPropertyChanged(nameof(SettingsStatus));
        OnPropertyChanged(nameof(ProgramsStatus));
        OnPropertyChanged(nameof(WindowsStatus));
        OnPropertyChanged(nameof(WindowsDetail));
        OnPropertyChanged(nameof(HasAppFolderWarning));
    }

    [RelayCommand]
    private void Edit(string tab) => SelectedTab = int.Parse(tab, System.Globalization.CultureInfo.InvariantCulture);

    private static string Status(bool ready) => Localizer.T(ready ? "Ready" : "With errors");

    partial void OnSelectedTabChanged(int value) => CheckMedia();

    /// <summary>A página foi aberta pela navegação.</summary>
    public void OnEnter() => CheckMedia();

    // O ADK só é verificado quando a aba que precisa dele está aberta.
    private void CheckMedia()
    {
        if (SelectedTab != MediaTab)
            return;

        RaiseCards();
        _ = WinPe.OnEnterAsync();
    }
}
