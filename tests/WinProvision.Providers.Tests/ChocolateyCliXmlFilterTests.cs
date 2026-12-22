using WinProvision.Providers.Chocolatey.Bootstrap;
using Xunit;

namespace WinProvision.Providers.Tests;

public sealed class ChocolateyCliXmlFilterTests
{
    [Theory]
    [InlineData("#< CLIXML", true)]
    [InlineData("<Objs Version=\"1.1.0.1\" xmlns=\"http://schemas.microsoft.com/powershell/2004/04\"><Obj S=\"information\"", true)]
    [InlineData("Chocolatey (choco.exe) is now ready.", false)]
    [InlineData("WARNING: It's very likely you will need to close and reopen your shell", false)]
    [InlineData("", false)]
    public void OnlySerializedPowerShellStreamsAreDropped(string line, bool expected) =>
        Assert.Equal(expected, ChocolateyBootstrap.IsSerializedPowerShellStream(line));
}
