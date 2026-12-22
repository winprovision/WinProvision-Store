using WinProvision.Platform.Localization;
using WinProvision.Providers.Provisioning.Profile;

namespace WinProvision.Gui.Features.Provisioning;

/// <summary>BLOCO-313: o resumo discreto à direita de cada linha expansível de "Recursos avançados".</summary>
public sealed partial class ProvisioningViewModel
{
    /// <summary>Ex.: <c>PowerShell, Cascadia Code</c>; vazio quando o perfil não mexe no Terminal.</summary>
    public string TerminalSummary
    {
        get
        {
            var terminal = SelectedProfile.Profile.System.Terminal;
            var parts = new[] { terminal?.DefaultProfile, terminal?.FontFace, terminal?.ColorScheme }
                .Where(text => !string.IsNullOrWhiteSpace(text));
            var text = string.Join(", ", parts);
            return text.Length > 0 ? text : Localizer.T("Not configured");
        }
    }

    public string VariablesSummary => CountText(SelectedProfile.Profile.System.EnvironmentVariables?.Count ?? 0, "{0} variable", "{0} variables");

    public string AssociationsSummary => SelectedProfile.Profile.System.FileAssociations is { Count: > 0 }
        ? Localizer.T("Configured")
        : Localizer.T("Not configured");

    public string DrivesSummary => CountText(SelectedProfile.Profile.System.NetworkDrives?.Count ?? 0, "{0} drive", "{0} drives");

    private static string CountText(int count, string one, string many) =>
        count == 0 ? Localizer.T("Not configured") : string.Format(Localizer.T(count == 1 ? one : many), count);

    private void RaiseSystemSummary()
    {
        OnPropertyChanged(nameof(TerminalSummary));
        OnPropertyChanged(nameof(VariablesSummary));
        OnPropertyChanged(nameof(AssociationsSummary));
        OnPropertyChanged(nameof(DrivesSummary));
    }
}
