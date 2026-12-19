using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinProvision.Contracts.Auth;
using WinProvision.Platform.Localization;

namespace WinProvision.Gui.Features.Account;

/// <summary>Página "Conta": só autenticação no GitHub. Não conhece backups e nunca vê o token.</summary>
public sealed partial class AccountViewModel : ObservableObject
{
    private readonly IGitHubAuthService _auth;

    public AccountViewModel(IGitHubAuthService auth)
    {
        _auth = auth ?? throw new ArgumentNullException(nameof(auth));
        BackCommand = new RelayCommand(() => GoBack());
    }

    public Action GoBack { get; set; } = () => { };

    public IRelayCommand BackCommand { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSignedOut))]
    private bool _isSignedIn;

    public bool IsSignedOut => !IsSignedIn;

    [ObservableProperty]
    private string _message = string.Empty;

    /// <summary>Relê a sessão salva, sem rede: a CLI ou um 401 podem tê-la mudado.</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        var state = await _auth.GetStateAsync(cancellationToken);
        IsSignedIn = state.Value == GitHubAuthState.SignedIn;
        Message = state.IsSuccess ? string.Empty : state.Message ?? Localizer.T("GitHub login failed.");
    }
}
