using WinProvision.Providers.Provisioning.Unattend;
using Xunit;

namespace Provisioning.Unattend.Tests;

public sealed class FirstLogonProfileTests
{
    [Theory]
    [InlineData("gist:abc", "& $exe apply 'gist:abc'")]
    [InlineData(@"C:\it's.json", @"& $exe apply 'C:\it''s.json'")]
    [InlineData("profile.json", "& $exe apply (Join-Path (Split-Path -Parent $exe) 'profile.json')")]
    public void SnippetAppliesTheGivenSource(string source, string expected)
    {
        var snippet = UnattendFirstLogonBuilder.BuildWinProvisionSnippet(source);

        Assert.Contains(expected, snippet);
        Assert.DoesNotContain("--phase", snippet);
    }

    /// <summary>A receita não pode pular HKLM nem pacotes sem escopo User: o FirstLogon roda elevado, e o CLI escolhe o formato pelo schemaVersion.</summary>
    [Fact]
    public void SnippetWithoutSourceInstallsMsiAndAppliesTheRecipe()
    {
        var snippet = UnattendFirstLogonBuilder.BuildWinProvisionSnippet();

        Assert.Contains("WinProvision.Store-*.msi", snippet);
        Assert.Contains("msiexec.exe", snippet);
        Assert.Contains("if ($recipe) { & $exe apply $recipe } else { & $exe bootstrap }", snippet);
        Assert.DoesNotContain("--phase", snippet);
    }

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

    /// <summary>O snippet não escolhe formato nem fase: o CLI decide pelo schemaVersion do arquivo.</summary>
    [Fact]
    public void SnippetAlwaysCallsPlainApplyWithoutFormatDetection()
    {
        var snippet = UnattendFirstLogonBuilder.BuildWinProvisionSnippet();

        Assert.Contains("if ($recipe) { & $exe apply $recipe } else { & $exe bootstrap }", snippet);
        Assert.DoesNotContain("-match", snippet, StringComparison.Ordinal);
        Assert.DoesNotContain("--phase", snippet, StringComparison.Ordinal);
        Assert.DoesNotContain("--continue-on-error", snippet, StringComparison.Ordinal);
    }

    /// <summary>Log em UTF-8, sem o NativeCommandError do stderr nem texto de progresso serializado.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("profile.json")]
    public void SnippetWritesACleanUtf8Log(string? source)
    {
        var snippet = UnattendFirstLogonBuilder.BuildWinProvisionSnippet(source);

        Assert.Contains("[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false", snippet);
        Assert.Contains("$ProgressPreference = 'SilentlyContinue'", snippet);
        Assert.Contains("} 2>&1 | ForEach-Object { \"$_\" } | Out-File -FilePath $log -Append -Encoding utf8;", snippet);
        Assert.DoesNotContain("Tee-Object", snippet, StringComparison.Ordinal);
        Assert.DoesNotContain("*>&1", snippet, StringComparison.Ordinal);
    }

    [Fact]
    public void LineBreaksAreRejected() =>
        Assert.Throws<ArgumentException>(() => UnattendFirstLogonBuilder.BuildWinProvisionSnippet("a\nb"));
}
