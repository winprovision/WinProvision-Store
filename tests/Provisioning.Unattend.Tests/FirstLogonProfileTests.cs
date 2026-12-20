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

    /// <summary>A receita não pode pular HKLM nem pacotes sem escopo User: o FirstLogon roda elevado, e perfis declarativos rodam sem --phase.</summary>
    [Fact]
    public void SnippetWithoutSourceAppliesBothFormatsAndInstallsMsi()
    {
        var snippet = UnattendFirstLogonBuilder.BuildWinProvisionSnippet();

        Assert.Contains("WinProvision.Store-*.msi", snippet);
        Assert.Contains("msiexec.exe", snippet);
        Assert.Contains("apply $recipe --phase interactive --continue-on-error", snippet);
        Assert.Contains("else { & $exe apply $recipe }", snippet);
        Assert.DoesNotContain("--phase first-logon", snippet);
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

    /// <summary>Um perfil declarativo com <c>wallpaper.items</c> não pode cair no formato antigo (<c>--phase</c>), que ignora tema, barra e Explorador.</summary>
    [Fact]
    public void SnippetRoutesDeclarativeProfilesWithWallpaperItemsToPlainApply()
    {
        var snippet = UnattendFirstLogonBuilder.BuildWinProvisionSnippet();
        var start = snippet.IndexOf("-match '", StringComparison.Ordinal) + "-match '".Length;
        var pattern = snippet[start..snippet.IndexOf('\'', start)];

        Assert.DoesNotMatch(pattern, """{"schemaVersion":1,"wallpaper":{"mode":"Single","items":[{"relativePath":"wall.png"}]},"packages":[]}""");
        Assert.Matches(pattern, """{"schemaVersion":1,"tweaks":[],"packages":[]}""");
        Assert.Matches(pattern, """{"schemaVersion":1,"appxCleanup":{"packages":[]}}""");
    }

    [Fact]
    public void LineBreaksAreRejected() =>
        Assert.Throws<ArgumentException>(() => UnattendFirstLogonBuilder.BuildWinProvisionSnippet("a\nb"));
}
