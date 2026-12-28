using System.Xml.Linq;
using WinProvision.Extensions.WinPe.Agent;
using Xunit;

namespace Extensions.WinPe.Tests;

public sealed class WinPeFirstRunHooksTests
{
    private const string SetupComplete = @"W:\Windows\Setup\Scripts\SetupComplete.cmd";
    private const string Answer = @"W:\Windows\Panther\unattend.xml";
    private static readonly XNamespace Ns = "urn:schemas-microsoft-com:unattend";

    private static WinPePartitionPlannerTests.FakePartitionFileSystem WithScripts()
    {
        var fs = new WinPePartitionPlannerTests.FakePartitionFileSystem();
        fs.AddFile(@"W:\WinProvision\FirstRun\setup-complete.ps1", "s");
        fs.AddFile(@"W:\WinProvision\FirstRun\first-logon.ps1", "f");
        return fs;
    }

    private static async Task RunAsync(WinPePartitionPlannerTests.FakePartitionFileSystem fs)
    {
        var warnings = new List<string>();
        await WinPeFirstRunHooks.InstallAsync(fs, @"W:\", warnings, CancellationToken.None);
        Assert.Empty(warnings);
    }

    [Fact]
    public async Task WithoutAnswerFileBothTriggersAreCreatedAndTheOobeKeepsItsQuestions()
    {
        var fs = WithScripts();

        await RunAsync(fs);

        Assert.Contains(@"-File ""C:\WinProvision\FirstRun\setup-complete.ps1""", fs.ReadAllText(SetupComplete), StringComparison.Ordinal);
        var root = XDocument.Parse(fs.ReadAllText(Answer)!).Root!;
        Assert.Equal(["FirstLogonCommands"], root.Descendants(Ns + "component").Single().Elements().Select(e => e.Name.LocalName));
        Assert.EndsWith(@"-File C:\WinProvision\FirstRun\first-logon.ps1", root.Descendants(Ns + "CommandLine").Single().Value, StringComparison.Ordinal);
        Assert.Equal(fs.ReadAllText(Answer), fs.ReadAllText(@"W:\Windows\Panther\Unattend\unattend.xml"));
    }

    [Fact]
    public async Task ExistingSetupCompleteAndAnswerFileKeepWorkingAndNothingIsAddedTwice()
    {
        var fs = WithScripts();
        fs.AddFile(SetupComplete, "echo do cliente");
        fs.AddFile(Answer, """
            <?xml version="1.0" encoding="utf-16"?>
            <unattend xmlns="urn:schemas-microsoft-com:unattend" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
              <settings pass="oobeSystem">
                <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
                  <TimeZone>UTC</TimeZone>
                  <FirstLogonCommands>
                    <SynchronousCommand wcm:action="add"><Order>1</Order><CommandLine>cliente.cmd</CommandLine></SynchronousCommand>
                  </FirstLogonCommands>
                </component>
              </settings>
              <Extensions xmlns="urn:x"><File>
            linha 1
              linha 2
            </File></Extensions>
            </unattend>
            """);

        await RunAsync(fs);
        var first = (fs.ReadAllText(SetupComplete), fs.ReadAllText(Answer));
        await RunAsync(fs);

        Assert.Equal(first, (fs.ReadAllText(SetupComplete), fs.ReadAllText(Answer)));
        Assert.Equal("echo do cliente", fs.ReadAllText(@"W:\Windows\Setup\Scripts\SetupComplete.original.cmd"));
        Assert.Contains(@"call ""%~dp0SetupComplete.original.cmd""", first.Item1, StringComparison.Ordinal);
        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"utf-8\"?>", first.Item2, StringComparison.Ordinal);
        Assert.Contains("linha 1\n  linha 2\n", first.Item2!.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        var commands = XDocument.Parse(first.Item2!).Descendants(Ns + "SynchronousCommand").ToList();
        Assert.Equal(["1", "2"], commands.Select(c => c.Element(Ns + "Order")!.Value));
        Assert.Equal("cliente.cmd", commands[1].Element(Ns + "CommandLine")!.Value);
        Assert.DoesNotContain("-SkipProfile", commands[0].Value, StringComparison.Ordinal);
    }

    [Fact]
    public void AnswerFileThatAlreadyAppliesAProfileIsNotOverridden()
    {
        var updated = WinPeFirstRunHooks.AddFirstLogonCommand(
            "<unattend xmlns=\"urn:schemas-microsoft-com:unattend\"><Extensions># WinProvision zero-touch</Extensions></unattend>");

        Assert.Contains("first-logon.ps1 -SkipProfile", updated, StringComparison.Ordinal);
        Assert.Equal("settings", XDocument.Parse(updated!).Root!.Elements().First().Name.LocalName);
    }

    [Fact]
    public async Task MediaWithoutTheScriptsChangesNothingAndABrokenAnswerFileIsOnlyAWarning()
    {
        var empty = new WinPePartitionPlannerTests.FakePartitionFileSystem();
        await RunAsync(empty);
        Assert.False(empty.FileExists(SetupComplete));
        Assert.False(empty.FileExists(Answer));

        var broken = WithScripts();
        broken.AddFile(Answer, "<unattend>");
        var warnings = new List<string>();
        await WinPeFirstRunHooks.InstallAsync(broken, @"W:\", warnings, CancellationToken.None);
        Assert.Single(warnings);
        Assert.True(broken.FileExists(SetupComplete));
        Assert.Equal("<unattend>", broken.ReadAllText(Answer));
    }
}
