using System.Diagnostics;
using WinProvision.Providers.Provisioning.Unattend;
using Xunit;

namespace Provisioning.Unattend.Tests;

/// <summary>BLOCO-439: o arquivo de resposta leva o perfil; nada aponta para o computador que o gerou.</summary>
public sealed class EmbeddedProfileTests
{
    private static readonly UnattendEmbeddedFile[] Files =
    [
        new("winprovision-profile.json", "{\"nome\":\"João\"}"u8.ToArray()),
        new("d'água.assets/configuration.xml", [0, 1, 254, 255]),
    ];

    private static UnattendPlan PlanWith(string content) => new()
    {
        AppsAndScripts = new() { Scripts = [new(UnattendScriptStage.FirstLogon, UnattendScriptType.Ps1, content)] },
    };

    private static string Content(UnattendPlan plan) => Assert.Single(plan.AppsAndScripts.Scripts).Content;

    [Fact]
    public void GeneratedSnippetsAreReplacedInPlaceWhateverProfileTheyHad()
    {
        var embedded = UnattendFirstLogonBuilder.BuildEmbeddedSnippet(Files);
        string[] generated =
        [
            UnattendFirstLogonBuilder.BuildWinProvisionSnippet(),
            UnattendFirstLogonBuilder.BuildWinProvisionSnippet(@"C:\Users\Ana\AppData\Local\WinProvision\ProvisioningProfiles\a.json"),
            UnattendFirstLogonBuilder.BuildEmbeddedSnippet([new("outro.json", [1])]),
        ];

        foreach (var old in generated)
        {
            var plan = PlanWith($"echo antes\n{old}\necho depois");
            Assert.Equal($"echo antes\n{embedded}\necho depois", Content(UnattendFirstLogonBuilder.WithProfile(plan, Files)));
            Assert.Equal($"echo antes\n{generated[0]}\necho depois", Content(UnattendFirstLogonBuilder.WithProfile(plan)));
        }
    }

    [Fact]
    public void ASnippetEditedByThePersonIsKept()
    {
        var custom = UnattendFirstLogonBuilder.BuildWinProvisionSnippet("gist:abc");

        Assert.Equal(custom, Content(UnattendFirstLogonBuilder.WithProfile(PlanWith(custom), Files)));
    }

    [Theory]
    [InlineData(@"..\a.json")]
    [InlineData(@"C:\a.json")]
    public void UnsafePathsAreRejected(string path) =>
        Assert.Throws<ArgumentException>(() => UnattendFirstLogonBuilder.BuildEmbeddedSnippet([new(path, [1])]));

    /// <summary>Executa no PowerShell do Windows só as linhas que gravam os arquivos, numa pasta temporária.</summary>
    [Fact]
    public async Task PowerShellWritesTheEmbeddedFilesByteForByte()
    {
        var folder = Directory.CreateTempSubdirectory("wp-embedded-");
        try
        {
            var lines = UnattendFirstLogonBuilder.BuildEmbeddedSnippet(Files).Split('\n').Where(line => line.Contains("$embedded", StringComparison.Ordinal)
                && !line.Contains("apply", StringComparison.Ordinal));
            var script = Path.Combine(folder.FullName, "t.ps1");
            await File.WriteAllTextAsync(script, string.Join('\n', lines), new System.Text.UTF8Encoding(true));
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script]) { CreateNoWindow = true };
            start.Environment["ProgramData"] = folder.FullName;
            using var process = Process.Start(start)!;
            await process.WaitForExitAsync();

            Assert.Equal(0, process.ExitCode);
            foreach (var file in Files)
                Assert.Equal(file.Content, await File.ReadAllBytesAsync(Path.Combine(folder.FullName, "WinProvision", "Profile", file.RelativePath)));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
