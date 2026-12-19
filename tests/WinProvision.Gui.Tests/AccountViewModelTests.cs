using WinProvision.Contracts.Auth;
using WinProvision.Contracts.Operations;
using WinProvision.Gui.Features.Account;
using Xunit;

namespace WinProvision.Gui.Tests;

public sealed class AccountViewModelTests
{
    private readonly FakeAuth _auth = new();
    private readonly List<Uri> _opened = [];
    private int _sessionChanges;

    private AccountViewModel NewViewModel()
    {
        var vm = new AccountViewModel(_auth, _opened.Add);
        vm.SessionChanged += () => _sessionChanges++;
        return vm;
    }

    [Fact]
    public async Task LoginOpensTheBrowserShowsTheCodeAndThenSignsOut()
    {
        var vm = NewViewModel();

        var login = vm.LoginCommand.ExecuteAsync(null);

        Assert.True(vm.IsAwaiting);
        Assert.False(vm.IsSignedOut);
        Assert.Equal("ABCD-1234", vm.UserCode);
        // O navegador abre sozinho; o botão continua servindo para abrir de novo.
        Assert.Equal("github.com", Assert.Single(_opened).Host);
        vm.OpenVerificationCommand.Execute(null);
        Assert.Equal(2, _opened.Count);

        _auth.Authorize();
        await login;
        await vm.PendingProfile;

        Assert.False(vm.IsAwaiting);
        Assert.True(vm.IsSignedIn);
        Assert.Equal("Octo", vm.DisplayName);
        Assert.Equal("@octocat", vm.Handle);
        Assert.Equal("read:user, gist", vm.ScopesText);
        vm.OpenProfileCommand.Execute(null);
        Assert.Equal("https://github.com/octocat", _opened[^1].AbsoluteUri);

        await vm.LogoutAsync();

        Assert.True(vm.IsSignedOut);
        Assert.Equal(2, _sessionChanges);
    }

    [Fact]
    public async Task CancelReturnsToSignedOutWithoutAnError()
    {
        var vm = NewViewModel();
        var login = vm.LoginCommand.ExecuteAsync(null);

        vm.CancelCommand.Execute(null);
        await login;

        Assert.True(vm.IsSignedOut);
        Assert.Empty(vm.Message);
        Assert.Equal(0, _sessionChanges);
    }

    [Fact]
    public async Task FailedLoginShowsTheReason()
    {
        var vm = NewViewModel();
        var login = vm.LoginCommand.ExecuteAsync(null);

        _auth.Refuse("o login foi recusado no GitHub.");
        await login;

        Assert.True(vm.IsSignedOut);
        Assert.Equal("o login foi recusado no GitHub.", vm.Message);
    }

    private sealed class FakeAuth : IGitHubAuthService
    {
        private TaskCompletionSource<OperationResult<GitHubUserProfile>> _pending = new();
        private bool _signedIn;

        private static OperationResult<GitHubUserProfile> Profile => OperationResults.Ok(new GitHubUserProfile("octocat", "Octo"));

        public void Authorize()
        {
            _signedIn = true;
            _pending.SetResult(Profile);
        }

        public void Refuse(string message) =>
            _pending.SetResult(OperationResults.Fail<GitHubUserProfile>(OperationErrorCode.Cancelled, message));

        public bool IsConfigured => true;

        public Task<OperationResult<GitHubAuthState>> GetStateAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok(_signedIn ? GitHubAuthState.SignedIn : GitHubAuthState.SignedOut));

        public Task<OperationResult<GitHubDeviceCode>> BeginSignInAsync(CancellationToken cancellationToken = default)
        {
            _pending = new TaskCompletionSource<OperationResult<GitHubUserProfile>>();
            return Task.FromResult(OperationResults.Ok(new GitHubDeviceCode(
                "device", "ABCD-1234", new Uri("https://github.com/login/device"), 5, DateTimeOffset.UtcNow.AddMinutes(15))));
        }

        public Task<OperationResult<GitHubUserProfile>> CompleteSignInAsync(
            GitHubDeviceCode code, CancellationToken cancellationToken = default) => _pending.Task.WaitAsync(cancellationToken);

        public Task<OperationResult<GitHubUserProfile>> GetProfileAsync(
            bool refresh = false, CancellationToken cancellationToken = default) => Task.FromResult(Profile);

        public Task<OperationResult> SignOutAsync(CancellationToken cancellationToken = default)
        {
            _signedIn = false;
            return Task.FromResult(OperationResult.Ok());
        }

        public Task<byte[]?> GetAvatarAsync(string url, CancellationToken cancellationToken = default) =>
            Task.FromResult<byte[]?>(null);

        public Task<OperationResult<IReadOnlyList<string>>> GetScopesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok<IReadOnlyList<string>>(["read:user", "gist"]));

        public Task<OperationResult<string>> GetTokenAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task InvalidateAsync(string token, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
