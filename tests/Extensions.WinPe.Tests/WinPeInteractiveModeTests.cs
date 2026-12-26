using WinProvision.Contracts.WinPe;
using WinProvision.Extensions.WinPe;
using Xunit;

namespace WinProvision.Extensions.WinPe.Tests;

public sealed class WinPeInteractiveModeTests
{
    [Fact]
    public void Validate_RejectsInteractiveModeWhileItDoesNotExist()
    {
        var result = WinPeConfigValidator.Validate(new WinPeAutonomousConfig { Mode = WinPeExecutionMode.Interactive });

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Code == "mode.interactiveUnavailable");
    }
}
