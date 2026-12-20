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

    /// <summary>A receita não pode pular HKLM nem pacotes sem escopo User: o FirstLogon roda elevado.</summary>
    [Fact]
    public void SnippetWithoutSourceAppliesTheWholeRecipe()
    {
        var snippet = UnattendFirstLogonBuilder.BuildWinProvisionSnippet();

        Assert.Contains("apply $recipe --phase interactive --continue-on-error", snippet);
        Assert.DoesNotContain("--phase first-logon", snippet);
    }

    [Fact]
    public void LineBreaksAreRejected() =>
        Assert.Throws<ArgumentException>(() => UnattendFirstLogonBuilder.BuildWinProvisionSnippet("a\nb"));
}
