using CommunityToolkit.Mvvm.ComponentModel;
using WinProvision.Gui.Features.Unattend;
using WinProvision.Platform.Localization;

namespace WinProvision.Gui.Features.Provisioning;

/// <summary>Contagem de alterações por seção, busca em "Remover bloatware" e resumos usados fora da aba.</summary>
public sealed partial class ProvisioningViewModel
{
    /// <summary>Do perfil selecionado.</summary>
    public ProfileChanges Changes => ProfileChanges.Count(SelectedProfile.Profile);

    /// <summary>Do arquivo de resposta.</summary>
    public UnattendChanges WindowsChanges => UnattendChanges.Count(Unattend.Plan);

    [ObservableProperty] private string _bloatwareSearch = "";

    partial void OnBloatwareSearchChanged(string value) => OnPropertyChanged(nameof(FilteredProfileApps));

    /// <summary>A busca só esconde; a seleção continua em <see cref="ProfileApps"/>.</summary>
    public IReadOnlyList<UnattendToggle> FilteredProfileApps =>
        [.. ProfileApps.Where(app => Matches(app.Label, BloatwareSearch))];

    public static bool Matches(string label, string? query) =>
        string.IsNullOrWhiteSpace(query) || Fold(label).Contains(Fold(query.Trim()), StringComparison.OrdinalIgnoreCase);

    // O app roda com InvariantGlobalization: sem comparação linguística, os acentos saem na mão.
    private static string Fold(string text)
    {
        // á à â ã ä é ê ë í î ï ó ô õ ö ú û ü ç, minúsculas e maiúsculas.
        const string Accented = "\u00e1\u00e0\u00e2\u00e3\u00e4\u00e9\u00ea\u00eb\u00ed\u00ee\u00ef\u00f3\u00f4\u00f5\u00f6\u00fa\u00fb\u00fc\u00e7\u00c1\u00c0\u00c2\u00c3\u00c4\u00c9\u00ca\u00cb\u00cd\u00ce\u00cf\u00d3\u00d4\u00d5\u00d6\u00da\u00db\u00dc\u00c7";
        const string Plain = "aaaaaeeeiiioooouuucAAAAAEEEIIIOOOOUUUC";
        return string.Create(text.Length, text, static (chars, source) =>
        {
            for (var i = 0; i < chars.Length; i++)
            {
                var at = Accented.IndexOf(source[i]);
                chars[i] = at < 0 ? source[i] : Plain[at];
            }
        });
    }

    /// <summary>A instalação em uma linha: o resumo do cartão Windows em Gerar mídia.</summary>
    public string InstallationSummary
    {
        get
        {
            var plan = Unattend.Plan;
            var accounts = plan.AccountsAndNetwork.Accounts;
            return string.Join(" · ", new[]
            {
                Unattend.Edition?.Label, Unattend.Architecture?.Label, plan.General.DisplayLanguage.ToUpperInvariant(),
                accounts.Count > 0 ? accounts[0].Name : Unattend.AccountMode?.Label,
                Unattend.PreventDeviceEncryption ? Localizer.T("BitLocker blocked") : null,
                Unattend.Disable8Dot3 ? Localizer.T("Disable 8.3 file names") : null,
                Unattend.PagingMode?.Label,
            }.Where(part => !string.IsNullOrEmpty(part)));
        }
    }
}
