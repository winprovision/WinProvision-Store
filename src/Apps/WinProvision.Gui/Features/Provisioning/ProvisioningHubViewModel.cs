using CommunityToolkit.Mvvm.ComponentModel;
using WinProvision.Gui.Features.AppModule;
using WinProvision.Gui.Features.WinPe;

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
    }

    /// <summary>Perfil (aba Configurações) e arquivo de resposta (aba Windows).</summary>
    public ProvisioningViewModel Settings { get; }

    public AppViewModel App { get; }

    public WinPeViewModel WinPe { get; }

    [ObservableProperty]
    private int _selectedTab;

    partial void OnSelectedTabChanged(int value) => CheckMedia();

    /// <summary>A página foi aberta pela navegação.</summary>
    public void OnEnter() => CheckMedia();

    // O ADK só é verificado quando a aba que precisa dele está aberta.
    private void CheckMedia()
    {
        if (SelectedTab == MediaTab)
            _ = WinPe.OnEnterAsync();
    }
}
