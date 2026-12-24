using System.Globalization;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinProvision.Contracts.Auth;
using WinProvision.Contracts.Operations;
using WinProvision.Core.Diagnostics;
using WinProvision.Platform.Localization;

namespace WinProvision.Gui.Features.Account;

/// <summary>Página "Conta": só autenticação no GitHub. Não conhece backups e nunca vê o token.</summary>
public sealed partial class AccountViewModel : ObservableObject
{
    private readonly IGitHubAuthService _auth;
    private readonly Action<Uri> _openUrl;
    private readonly TimeProvider _time;
    private Uri? _verificationUri;
    private DateTimeOffset _expiresAt;
    private string _login = string.Empty;

    public AccountViewModel(IGitHubAuthService auth, Action<Uri>? openUrl = null, TimeProvider? time = null)
    {
        _auth = auth ?? throw new ArgumentNullException(nameof(auth));
        _openUrl = openUrl ?? (_ => { });
        _time = time ?? TimeProvider.System;
        BackCommand = new RelayCommand(() => GoBack());
        LoginCommand = new AsyncRelayCommand(LoginAsync);
        CancelCommand = new RelayCommand(LoginCommand.Cancel);
        LogoutCommand = new AsyncRelayCommand(() => LogoutAsync());
        OpenProfileCommand = new RelayCommand(() => _openUrl(new Uri("https://github.com/" + Uri.EscapeDataString(_login))));
        OpenVerificationCommand = new RelayCommand(OpenVerification);
    }

    public Action GoBack { get; set; } = () => { };

    /// <summary>Login ou saída concluídos: quem mais mostra a conta se atualiza.</summary>
    public event Action? SessionChanged;

    public IRelayCommand BackCommand { get; }

    public IAsyncRelayCommand LoginCommand { get; }

    public IRelayCommand CancelCommand { get; }

    public IAsyncRelayCommand LogoutCommand { get; }

    public IRelayCommand OpenVerificationCommand { get; }

    public IRelayCommand OpenProfileCommand { get; }

    public bool IsConfigured => _auth.IsConfigured;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSignedOut))]
    private bool _isSignedIn;

    /// <summary>Código do Device Flow enquanto o GitHub não confirma o login.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAwaiting))]
    [NotifyPropertyChangedFor(nameof(IsSignedOut))]
    private string? _userCode;

    public bool IsAwaiting => UserCode is not null;

    public bool IsSignedOut => !IsSignedIn && !IsAwaiting;

    [ObservableProperty]
    private bool _isCodeCopied;

    [ObservableProperty]
    private string _expiresText = string.Empty;

    [ObservableProperty]
    private string _message = string.Empty;

    [ObservableProperty]
    private string _displayName = string.Empty;

    [ObservableProperty]
    private string _handle = string.Empty;

    [ObservableProperty]
    private Bitmap? _avatar;

    [ObservableProperty]
    private string _scopesText = string.Empty;

    /// <summary>Conferência do perfil e da foto, em andamento após <see cref="RefreshAsync"/>.</summary>
    public Task PendingProfile { get; private set; } = Task.CompletedTask;

    /// <summary>Contagem regressiva do código; a tela chama a cada segundo enquanto espera.</summary>
    public void Tick()
    {
        var left = _expiresAt - _time.GetUtcNow();
        if (left < TimeSpan.Zero)
            left = TimeSpan.Zero;
        var clock = string.Create(CultureInfo.InvariantCulture, $"{(int)left.TotalMinutes}:{left.Seconds:00}");
        ExpiresText = string.Format(CultureInfo.InvariantCulture, Localizer.T("Expires in {0}"), clock);
    }

    /// <summary>Relê a sessão salva, sem rede: a CLI ou um 401 podem tê-la mudado.</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        var state = await _auth.GetStateAsync(cancellationToken);
        Message = state.IsSuccess ? string.Empty : state.Message ?? Localizer.T("GitHub login failed.");
        var profile = state.Value == GitHubAuthState.SignedIn
            ? (await _auth.GetProfileAsync(cancellationToken: cancellationToken)).Value
            : null;
        IsSignedIn = profile is not null;
        if (profile is null)
        {
            Avatar = null;
            DisplayName = Handle = ScopesText = _login = string.Empty;
            return;
        }

        Show(profile);
        ScopesText = string.Join(", ", (await _auth.GetScopesAsync(cancellationToken)).Value ?? []);
        PendingProfile = LoadProfileAsync(cancellationToken);
    }

    private void Show(GitHubUserProfile user)
    {
        DisplayName = string.IsNullOrWhiteSpace(user.Name) ? user.Login : user.Name;
        Handle = "@" + user.Login;
        _login = user.Login;
    }

    /// <summary>Confere a sessão no GitHub e busca a foto; offline, vale o perfil salvo.</summary>
    private async Task LoadProfileAsync(CancellationToken cancellationToken)
    {
        var account = await _auth.GetProfileAsync(refresh: true, cancellationToken);
        if (!account.IsSuccess)
        {
            // Um 401 apaga a sessão: a tela volta a pedir o login.
            if ((await _auth.GetStateAsync(cancellationToken)).Value == GitHubAuthState.SignedOut)
            {
                IsSignedIn = false;
                Message = account.Message ?? string.Empty;
                SessionChanged?.Invoke();
                return;
            }

            account = await _auth.GetProfileAsync(cancellationToken: cancellationToken);
        }

        if (!IsSignedIn || account.Value is not { } user)
            return;

        Show(user);
        if (user.AvatarUrl is { } url && await _auth.GetAvatarAsync(url, cancellationToken) is { Length: > 0 } bytes)
        {
            try
            {
                using var stream = new MemoryStream(bytes);
                Avatar = Bitmap.DecodeToWidth(stream, 128);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                Avatar = null; // a foto é só enfeite
            }
        }
    }

    private void OpenVerification()
    {
        if (_verificationUri is not { } url)
            return;

        try
        {
            _openUrl(url);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            // Sem navegador padrão o código continua na tela, para abrir o endereço à mão.
            AppLog.Error(ex, "abrir-link");
        }
    }

    /// <summary>Login no GitHub por Device Flow.</summary>
    private async Task LoginAsync(CancellationToken cancellationToken)
    {
        Message = string.Empty;
        try
        {
            var code = await _auth.BeginSignInAsync(cancellationToken);
            if (code.Value is not { } device)
            {
                Fail(code.Message, cancellationToken);
                return;
            }

            _verificationUri = device.VerificationUri;
            _expiresAt = device.ExpiresAt;
            IsCodeCopied = false;
            Tick();
            UserCode = device.UserCode;
            OpenVerification();

            var signedIn = await _auth.CompleteSignInAsync(device, cancellationToken);
            if (!signedIn.IsSuccess)
            {
                Fail(signedIn.Message, cancellationToken);
                return;
            }

            // Primeiro a sessão, depois o código some: a tela não pisca o estado desconectado.
            await RefreshAsync(CancellationToken.None);
            SessionChanged?.Invoke();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // "Cancelar" volta ao estado desconectado, sem mensagem.
        }
        finally
        {
            UserCode = null;
        }
    }

    private void Fail(string? message, CancellationToken cancellationToken)
    {
        if (!cancellationToken.IsCancellationRequested)
            Message = message ?? Localizer.T("GitHub login failed.");
    }

    /// <summary>Apaga a sessão DPAPI deste computador.</summary>
    public async Task LogoutAsync(CancellationToken cancellationToken = default)
    {
        var result = await _auth.SignOutAsync(cancellationToken);
        if (!result.IsSuccess)
        {
            Message = result.Message ?? Localizer.T("Could not remove the login.");
            return;
        }

        await RefreshAsync(cancellationToken);
        SessionChanged?.Invoke();
    }
}
