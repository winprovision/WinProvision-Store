using WinProvision.Gui.Features.Provisioning;
using WinProvision.Providers.Provisioning.Profile;
using Xunit;

namespace WinProvision.Gui.Tests;

public sealed class ProvisioningAdvancedTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("wp-advanced-ui-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private ProvisioningViewModel Create() => new(
        (_, _, _) => throw new NotSupportedException(), new GitHubProfileClient(new HttpClient(), null!), _directory);

    [Fact]
    public void TerminalChoicesArePersistedAndClearingThemRemovesTheSection()
    {
        var vm = Create();
        vm.TerminalProfileIndex = 4;
        vm.TerminalFontFace = "Cascadia Mono";
        vm.TerminalFontSize = 13;

        var reopened = Create();
        Assert.Equal(4, reopened.TerminalProfileIndex);
        Assert.Equal("Wsl", reopened.SelectedProfile.Profile.System.Terminal!.DefaultProfile);
        Assert.Equal(13, reopened.TerminalFontSize);

        reopened.TerminalProfileIndex = 5;
        reopened.TerminalCustomProfile = "Ubuntu";
        Assert.Equal(5, Create().TerminalProfileIndex);
        Assert.Equal("Ubuntu", Create().TerminalCustomProfile);

        reopened.TerminalProfileIndex = 0;
        reopened.TerminalFontFace = "";
        reopened.TerminalFontSize = null;
        Assert.Null(Create().SelectedProfile.Profile.System.Terminal);
    }

    [Fact]
    public void ListsAreAddedReplacedPersistedAndRemoved()
    {
        var vm = Create();
        vm.NewVariableName = "JAVA_HOME";
        vm.NewVariableValue = @"C:\Java";
        vm.AddVariableCommand.Execute(null);
        vm.NewVariableName = "java_home";
        vm.NewVariableValue = @"D:\Java";
        vm.AddVariableCommand.Execute(null);
        vm.NewExtension = "TXT";
        vm.NewProgId = "txtfile";
        vm.AddAssociationCommand.Execute(null);
        vm.NewDrivePath = @"\\srv\dados";
        vm.AddDriveCommand.Execute(null);

        var reopened = Create();
        Assert.Equal(@"D:\Java", Assert.Single(reopened.SelectedProfile.Profile.System.EnvironmentVariables!).Value);
        Assert.Equal(".txt", Assert.Single(reopened.SelectedProfile.Profile.System.FileAssociations!).Extension);
        Assert.Equal("Z:", Assert.Single(reopened.SelectedProfile.Profile.System.NetworkDrives!).Letter);

        Assert.Single(reopened.Variables).Remove.Execute(null);
        Assert.Single(reopened.Associations).Remove.Execute(null);
        Assert.Single(reopened.Drives).Remove.Execute(null);

        var emptied = Create().SelectedProfile.Profile;
        Assert.Null(emptied.System.EnvironmentVariables);
        Assert.Null(emptied.System.FileAssociations);
        Assert.Null(emptied.System.NetworkDrives);
    }

    [Fact]
    public void InvalidEntriesShowAWarningAndAreNotSaved()
    {
        var vm = Create();
        vm.NewVariableName = "Path";
        vm.NewVariableValue = "x";
        vm.AddVariableCommand.Execute(null);
        vm.AddAssociationCommand.Execute(null);
        vm.NewDrivePath = "srv";
        vm.AddDriveCommand.Execute(null);

        Assert.NotEmpty(vm.VariableWarning);
        Assert.NotEmpty(vm.AssociationWarning);
        Assert.NotEmpty(vm.DriveWarning);
        Assert.Empty(vm.Variables);
        Assert.Null(vm.SelectedProfile.Profile.System.NetworkDrives);
    }

    [Fact]
    public void ImportingAssociationsKeepsOnlyExtensions()
    {
        var file = Path.Combine(_directory, "apps.xml.import");
        File.WriteAllText(file, """
            <?xml version="1.0" encoding="UTF-8"?>
            <DefaultAssociations>
              <Association Identifier=".pdf" ProgId="AcroExch.Document" ApplicationName="Reader" />
              <Association Identifier="http" ProgId="ChromeHTML" ApplicationName="Chrome" />
            </DefaultAssociations>
            """);
        var vm = Create();

        vm.ImportAssociationsFile(file);

        Assert.Equal(".pdf", Assert.Single(Create().SelectedProfile.Profile.System.FileAssociations!).Extension);
        Assert.Contains("1", vm.AssociationWarning, StringComparison.Ordinal);
    }
}
