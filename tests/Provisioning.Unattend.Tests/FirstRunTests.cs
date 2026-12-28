using System.Diagnostics;
using WinProvision.Providers.Provisioning.Unattend;
using Xunit;

namespace Provisioning.Unattend.Tests;

/// <summary>Executa no PowerShell do Windows os scripts da mídia WinPE, com o msiexec e o WinProvision simulados.</summary>
public sealed class FirstRunTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("wp-firstrun-").FullName;

    public FirstRunTests()
    {
        Directory.CreateDirectory(At("WinProvision", "FirstRun"));
        File.WriteAllText(At("WinProvision", "WinProvision.Store-2.0.0-x64.msi"), "msi");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string At(params string[] parts) => Path.Combine([_root, .. parts]);

    private string Calls => File.Exists(At("calls.txt")) ? File.ReadAllText(At("calls.txt")).ReplaceLineEndings("\n") : "";

    // O executável vira um .cmd que anota os argumentos; a "instalação" do MSI o cria.
    private async Task RunAsync(string script, string arguments = "", int exitCode = 0)
    {
        script = script
            .Replace(@"WinProvision Store\winprovision.exe", @"WinProvision Store\winprovision.cmd", StringComparison.Ordinal)
            .Replace("'winprovision.exe'", "'winprovision.cmd'", StringComparison.Ordinal)
            .Replace("Get-PSDrive -PSProvider FileSystem", $"[pscustomobject]@{{ Root = '{_root}' }}", StringComparison.Ordinal)
            .Replace(UnattendFirstRunBuilder.LogPath, At("first-run.log"), StringComparison.Ordinal)
            .Replace(UnattendFirstLogonBuilder.LogPath, At("profile.log"), StringComparison.Ordinal);
        var file = At("WinProvision", "FirstRun", "t.ps1");
        await File.WriteAllBytesAsync(file, UnattendFirstRunBuilder.Encode(script));
        var stubs = At("stubs.ps1");
        await File.WriteAllTextAsync(stubs, $$"""
            $env:ProgramFiles = '{{At("pf")}}'; $env:ProgramData = '{{At("pd")}}';
            function global:Start-Process {
                $null = New-Item -ItemType Directory -Force "$env:ProgramFiles\WinProvision Store";
                Set-Content "$env:ProgramFiles\WinProvision Store\winprovision.cmd" "@echo %*>>""{{At("calls.txt")}}""`r`n@exit /b {{exitCode}}" -Encoding Ascii;
                Add-Content '{{At("calls.txt")}}' 'msi' -Encoding Ascii;
                [pscustomobject]@{ ExitCode = 0 }
            }
            function global:Remove-ItemProperty { }
            function global:Get-NetConnectionProfile { [pscustomobject]@{ IPv4Connectivity = 'Internet'; IPv6Connectivity = 'Internet' } }
            & '{{file}}' {{arguments}}
            """);
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", stubs]) { CreateNoWindow = true, RedirectStandardError = true };
        // Herdado do PowerShell 7 que lança os testes, impede o 5.1 de carregar os próprios módulos.
        start.Environment.Remove("PSModulePath");
        using var process = Process.Start(start)!;
        Assert.Equal("", await process.StandardError.ReadToEndAsync());
        await process.WaitForExitAsync();
    }

    [Fact]
    public async Task FirstLogonOnlyCompletesWhatSetupCompleteDid()
    {
        var zip = At("WinProvision", "offline.zip");
        var profile = At("WinProvision", "winprovision-profile.json");
        File.WriteAllText(zip, "zip");
        File.WriteAllText(profile, "{}");

        await RunAsync(UnattendFirstRunBuilder.BuildSetupComplete());
        Assert.Equal($"msi\noffline install {zip} --yes --phase setup-complete\n", Calls);

        File.Delete(At("calls.txt"));
        await RunAsync(UnattendFirstRunBuilder.BuildFirstLogon());
        Assert.Equal($"offline install {zip} --yes --phase first-logon\napply {profile}\n", Calls);
    }

    [Fact]
    public async Task FirstLogonDoesEverythingWhenWindowsIgnoredSetupComplete()
    {
        var zip = At("WinProvision", "offline.zip");
        File.WriteAllText(zip, "zip");
        File.WriteAllText(At("WinProvision", "winprovision-profile.json"), "{}");

        await RunAsync(UnattendFirstRunBuilder.BuildFirstLogon(allowUnsigned: true), "-SkipProfile");

        Assert.Equal($"msi\noffline install {zip} --yes --phase setup-complete --allow-unsigned\noffline install {zip} --yes --phase first-logon --allow-unsigned\n", Calls);
    }

    [Fact]
    public async Task OnlyTheAppIsInstalledWithoutProfileOrPackageAndAFailedPackageIsRetried()
    {
        await RunAsync(UnattendFirstRunBuilder.BuildSetupComplete());
        await RunAsync(UnattendFirstRunBuilder.BuildFirstLogon());
        Assert.Equal("msi\n", Calls);

        Directory.Delete(At("pf"), recursive: true);
        File.Delete(At("calls.txt"));
        File.WriteAllText(At("WinProvision", "offline.zip"), "zip");
        await RunAsync(UnattendFirstRunBuilder.BuildSetupComplete(), exitCode: 1);
        await RunAsync(UnattendFirstRunBuilder.BuildFirstLogon());
        Assert.Equal(2, Calls.Split('\n').Count(line => line.EndsWith("--phase setup-complete", StringComparison.Ordinal)));
    }
}
