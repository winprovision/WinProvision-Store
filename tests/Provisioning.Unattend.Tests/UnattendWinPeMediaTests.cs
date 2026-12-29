using System.Text;
using WinProvision.Providers.Provisioning.Unattend;
using Xunit;

namespace Provisioning.Unattend.Tests;

public sealed class UnattendWinPeMediaTests
{
    [Fact]
    public void BuildLeavesTheScriptOnlyToTheImage()
    {
        var files = UnattendWinPeMedia.Build(new UnattendPlan { DiskAndPe = new() { PeMode = UnattendPeMode.GeneratedScript } });

        var xml = Encoding.UTF8.GetString(files.AnswerFile.Span);
        Assert.DoesNotContain("RunSynchronousCommand", xml[..xml.IndexOf("pass=\"specialize\"", StringComparison.Ordinal)]);
        Assert.Contains("dism.exe /Apply-Image", Encoding.UTF8.GetString(files.PeScript.Span));
    }

    [Fact]
    public void BuildRequiresAScriptPlan()
    {
        var plan = new UnattendPlan { DiskAndPe = new() { PeMode = UnattendPeMode.Interactive } };

        Assert.Throws<UnattendException>(() => UnattendWinPeMedia.Build(plan));
    }
}
