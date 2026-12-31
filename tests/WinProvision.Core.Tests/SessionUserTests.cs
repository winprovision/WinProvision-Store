using System.Security.Principal;
using WinProvision.Core.WindowsApi;
using Xunit;

namespace WinProvision.Core.Tests;

public sealed class SessionUserTests
{
    private static readonly SecurityIdentifier Fulano = new("S-1-5-21-1-2-3-1001");
    private static readonly SecurityIdentifier Other = new("S-1-5-21-1-2-3-1002");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WithoutASessionUserOnlyAnElevatedProcessIsBlocked(bool elevated)
    {
        Assert.Equal(elevated, SessionUser.IsAnotherUser(null, null, _ => Fulano, Fulano, () => @"PC\Fulano", elevated));
        Assert.Equal(elevated, SessionUser.IsAnotherUser("", "PC", _ => Fulano, Fulano, () => @"PC\Fulano", elevated));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheTranslatedSessionUserIsComparedBySid(bool elevated)
    {
        Assert.False(SessionUser.IsAnotherUser("Fulano", "PC", _ => Fulano, Fulano, () => @"PC\Fulano", elevated));
        Assert.True(SessionUser.IsAnotherUser("Fulano", "PC", _ => Other, Fulano, () => @"PC\Admin", elevated));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WhenNeitherNameCanBeReadOnlyAnElevatedProcessIsBlocked(bool elevated)
    {
        Assert.Equal(elevated, SessionUser.IsAnotherUser("Fulano", "AzureAD",
            _ => throw new IdentityNotMappedException(), Other, () => throw new IdentityNotMappedException(), elevated));
    }

    [Theory]
    [InlineData(@"AzureAD\Fulano", true, false)]
    [InlineData(@"azuread\fulano", true, false)]
    [InlineData(@"PC\Admin", true, true)]
    [InlineData(@"PC\Admin", false, false)]
    public void AnUntranslatableSessionUserFallsBackToTheName(string owner, bool elevated, bool another)
    {
        Assert.Equal(another, SessionUser.IsAnotherUser("Fulano", "AzureAD",
            _ => throw new IdentityNotMappedException(), Other, () => owner, elevated));
    }
}
