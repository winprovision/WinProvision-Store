using System.Diagnostics;
using System.Text;
using WinProvision.Providers.Provisioning.Unattend;
using Xunit;

namespace Provisioning.Unattend.Tests;

public sealed class FirstLogonAppTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("wp-firstlogon-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void SnippetOnlyAppliesTheAppFolder()
    {
        var snippet = UnattendFirstLogonBuilder.BuildWinProvisionSnippet();

        Assert.Contains("& $exe collection apply $folder --yes;", snippet);
        Assert.Contains("WinProvision.Store-*.msi", snippet);
        Assert.DoesNotContain("bootstrap", snippet);
        Assert.DoesNotContain("& $exe apply ", snippet);
        Assert.DoesNotContain("Register-ScheduledTask", snippet);
    }

    [Fact]
    public async Task WithoutTheAppFolderNothingRuns()
    {
        var log = await RunAsync();

        Assert.Contains(@"No WinProvision\App folder", log);
        Assert.DoesNotContain("exit code", log);
    }

    [Fact]
    public async Task TheAppFolderOfAnotherDriveIsApplied()
    {
        var folder = Path.Combine(_root, "usb", "WinProvision", "App");
        Directory.CreateDirectory(folder);
        // Qualquer executável do sistema faz o papel do CLI: aqui só importa que ele é chamado.
        File.Copy(Path.Combine(Environment.SystemDirectory, "where.exe"), Path.Combine(folder, "winprovision.exe"));

        var log = await RunAsync();

        Assert.Contains("winprovision exit code:", log);
    }

    [Fact]
    public void AnOldProfileSnippetIsReplaced()
    {
        const string old = "echo antes\n# WinProvision zero-touch\n$log = 'x';\n& {\n    & $exe apply $recipe\n} 2>&1 | Out-File -FilePath $log -Append -Encoding utf8;\necho depois";
        var plan = new UnattendPlan
        {
            AppsAndScripts = new() { Scripts = [new(UnattendScriptStage.FirstLogon, UnattendScriptType.Ps1, old)] },
        };

        var content = Assert.Single(UnattendFirstLogonBuilder.InsertWinProvision(plan).AppsAndScripts.Scripts).Content;

        Assert.Equal($"echo antes\n{UnattendFirstLogonBuilder.BuildWinProvisionSnippet()}\necho depois", content);
    }

    private async Task<string> RunAsync()
    {
        var log = Path.Combine(_root, "log.txt");
        var script = Path.Combine(_root, "t.ps1");
        var usb = Path.Combine(_root, "usb") + "\\";
        await File.WriteAllTextAsync(script,
            $"$env:SystemDrive = '{_root}\\c'; $env:ProgramFiles = '{_root}\\pf';\n"
            + $"function Get-PSDrive {{ [pscustomobject]@{{ Root = '{usb}' }} }}\n"
            + UnattendFirstLogonBuilder.BuildWinProvisionSnippet().Replace(UnattendFirstLogonBuilder.LogPath, log, StringComparison.Ordinal),
            new UTF8Encoding(true));
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script]) { CreateNoWindow = true };
        using var process = Process.Start(start)!;
        await process.WaitForExitAsync();
        return await File.ReadAllTextAsync(log);
    }
}
