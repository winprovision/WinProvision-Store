using WinProvision.Providers.Provisioning.Unattend;
using Xunit;

namespace Provisioning.Unattend.Tests;

public sealed class FirstLogonProfileTests
{
    [Fact]
    public void ShowHiddenKeepsProtectedSystemFilesHidden()
    {
        var showHidden = new UnattendPlan { Appearance = new() { HiddenFiles = UnattendHiddenFiles.ShowHidden } };
        var xmlHidden = UnattendXmlBuilder.Build(showHidden);

        Assert.Contains("/v \"ShowSuperHidden\" /t REG_DWORD /d 0 /f;", xmlHidden);
        Assert.Contains("/v \"Hidden\" /t REG_DWORD /d 1 /f;", xmlHidden);

        var showAll = new UnattendPlan { Appearance = new() { HiddenFiles = UnattendHiddenFiles.ShowAll } };
        var xmlAll = UnattendXmlBuilder.Build(showAll);

        Assert.Contains("/v \"ShowSuperHidden\" /t REG_DWORD /d 1 /f;", xmlAll);
    }

    /// <summary>Log em UTF-8, sem o NativeCommandError do stderr nem texto de progresso serializado.</summary>
    [Fact]
    public void SnippetWritesACleanUtf8Log()
    {
        var snippet = UnattendFirstLogonBuilder.BuildWinProvisionSnippet();

        Assert.Contains("[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false", snippet);
        Assert.Contains("$ProgressPreference = 'SilentlyContinue'", snippet);
        Assert.Contains("} 2>&1 | ForEach-Object { \"$_\" } | Out-File -FilePath $log -Append -Encoding utf8;", snippet);
        Assert.DoesNotContain("Tee-Object", snippet, StringComparison.Ordinal);
        Assert.DoesNotContain("*>&1", snippet, StringComparison.Ordinal);
    }
}
