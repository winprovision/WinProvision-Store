using System.Text;
using WinProvision.Core.Storage;
using Xunit;

namespace WinProvision.Core.Tests;

public sealed class UninstallerElevationTests
{
    [Theory]
    [InlineData("""<requestedExecutionLevel level="requireAdministrator" uiAccess="false"/>""", false, true)]
    [InlineData("""<ms:requestedExecutionLevel uiAccess='false' level='requireAdministrator'/>""", false, true)]
    [InlineData("""<requestedExecutionLevel level="highestAvailable"/>""", true, true)]
    [InlineData("""<requestedExecutionLevel level="highestAvailable"/>""", false, false)] // conta comum: o Windows não pede nada
    [InlineData("""<requestedExecutionLevel level="asInvoker"/>""", true, false)]
    [InlineData("""requestedExecutionLevel <requestedExecutionLevel level="requireAdministrator"/>""", false, true)]
    [InlineData("""<requestedExecutionLevel/> level="requireAdministrator" """, true, false)]
    [InlineData("sem manifesto", true, false)]
    public void ReadsTheExecutionLevelOfTheEmbeddedManifest(string manifest, bool administratorAccount, bool expected)
    {
        byte[] image = [0x4D, 0x5A, 0x00, 0xFF, .. Encoding.ASCII.GetBytes(manifest), 0x00, 0xFE];

        Assert.Equal(expected, UninstallerElevation.RequestsAdministrator(image, () => administratorAccount));
    }
}
