using WinProvision.Providers.Provisioning.Profile;
using Xunit;

namespace Provisioning.Profile.Tests;

/// <summary>Versão 3: ajustes do catálogo, aplicativos a remover e tela de bloqueio.</summary>
public sealed class WindowsSettingsTests
{
    [Theory]
    [InlineData("""{"schemaVersion":2}""")]
    [InlineData("""{"schemaVersion":2,"software":{"packages":[]}}""")]
    [InlineData("""{"schemaVersion":2,"system":{"tempCleanup":{"userTemp":true}}}""")]
    public void PreviousVersionIsRejectedWithClearMessage(string json)
    {
        var parsed = ProvisioningProfileSerializer.Parse(json);

        Assert.False(parsed.IsSuccess);
        Assert.Contains("schemaVersion deve ser 3", parsed.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"schemaVersion":3,"software":{}}""")]
    [InlineData("""{"schemaVersion":3,"system":{"tempCleanup":{"userTemp":true}}}""")]
    [InlineData("""{"schemaVersion":3,"system":{"tweaks":["Nada"]}}""")]
    [InlineData("""{"schemaVersion":3,"system":{"tweaks":["disableuac"]}}""")]
    [InlineData("""{"schemaVersion":3,"system":{"tweaks":[null]}}""")]
    [InlineData("""{"schemaVersion":3,"system":{"tweaks":["DisableUac","DisableUac"]}}""")]
    [InlineData("""{"schemaVersion":3,"system":{"tweaks":["EnableLongPaths"]}}""")]
    [InlineData("""{"schemaVersion":3,"system":{"tweaks":["AllowPowerShellScripts"]}}""")]
    [InlineData("""{"schemaVersion":3,"system":{"removedApps":["Nada"]}}""")]
    [InlineData("""{"schemaVersion":3,"system":{"removedApps":["Copilot","Copilot"]}}""")]
    [InlineData("""{"schemaVersion":3,"appearance":{"lockScreen":{"image":{}}}}""")]
    [InlineData("""{"schemaVersion":3,"appearance":{"lockScreen":{"image":{"relativePath":"../a.jpg"}}}}""")]
    [InlineData("""{"schemaVersion":3,"appearance":{"lockScreen":{"image":{"relativePath":"a.exe"}}}}""")]
    public void InvalidSettingsAreRejected(string json) => Assert.False(ProvisioningProfileSerializer.Parse(json).IsSuccess);

    [Fact]
    public async Task DryRunListsWhatIsNotAppliedWithoutWarning()
    {
        using var harness = new RunnerTests.Harness();

        var report = await harness.RunAsync("""{"schemaVersion":3,"system":{"tweaks":["DisableUac"]}}""", dryRun: true);

        Assert.False(report.HasWarnings);
        Assert.Equal(ProvisioningStepStatus.Skipped, report.Steps.Single(s => s.Name == "tweaks").Status);
    }

    [Fact]
    public async Task ListsAndLockScreenAreReportedAsNotApplied()
    {
        using var harness = new RunnerTests.Harness();

        var report = await harness.RunAsync("""
            {"schemaVersion":3,
             "appearance":{"lockScreen":{"image":{"relativePath":"a.jpg"},"disableTips":true}},
             "system":{"tweaks":["DisableUac"],"removedApps":["Copilot"]}}
            """);

        Assert.True(report.Succeeded);
        Assert.True(report.HasWarnings);
        Assert.Equal(0, harness.Registry.Writes);
        foreach (var name in new[] { "lockScreenImage", "lockScreenTips", "tweaks", "removedApps" })
        {
            var step = report.Steps.Single(s => s.Name == name);
            Assert.Equal(ProvisioningStepStatus.Skipped, step.Status);
            Assert.Contains("não aplicado", step.Message, StringComparison.Ordinal);
        }
    }
}
