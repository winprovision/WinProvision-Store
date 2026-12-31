using WinProvision.Core.WindowsApi;
using Xunit;

namespace WinProvision.Core.Tests;

public sealed class SleepBlockerTests
{
    /// <summary>O pedido vale só enquanto o objeto existe e some com o processo do teste: nada muda no Windows.</summary>
    [Fact]
    public void WindowsAcceptsTheRequestAndItCanBeReleased()
    {
        var request = SleepBlocker.TryStart("WinProvision tests");

        Assert.NotNull(request);
        request.Dispose();
        request.Dispose();
    }
}
