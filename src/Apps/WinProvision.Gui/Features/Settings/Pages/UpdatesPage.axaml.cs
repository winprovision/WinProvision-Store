using WinProvision.Gui.Shared.Controls.Settings;
using WinProvision.Platform.Localization;

namespace WinProvision.Gui.Features.Settings.Pages;

public partial class UpdatesPage : SettingsLayout
{
    public UpdatesPage()
    {
        InitializeComponent();
        IgnoredPackagesCard.Placeholder = Localizer.T("e.g. Git.Git, Microsoft.PowerToys");
    }
}
