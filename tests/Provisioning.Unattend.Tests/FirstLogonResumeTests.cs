using System.Diagnostics;
using System.Text;
using System.Text.Json;
using WinProvision.Providers.Provisioning.Unattend;
using Xunit;

namespace Provisioning.Unattend.Tests;

/// <summary>BLOCO-442: executa no PowerShell do Windows o trecho que agenda a retomada, com o Agendador de Tarefas simulado.</summary>
public sealed class FirstLogonResumeTests : IDisposable
{
    private const string Profile = """
        {"schemaVersion":2,"metadata":{"name":"João"},"appearance":{"theme":{"appsMode":"Dark"}},"system":{"longPaths":true},
        "software":{"packages":[{"provider":"winget","id":"7zip.7zip"}],"office":{"configurationFile":{"relativePath":"a.assets/configuration.xml","sha256":"x"}}}}
        """;

    private readonly string _root = Directory.CreateTempSubdirectory("wp-resume-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string At(params string[] parts) => Path.Combine([_root, .. parts]);

    private string Folder => At("windir", "Setup", "Scripts", "WinProvisionResume");

    private async Task<string> RunAsync(string script)
    {
        const string stubs = """
            function Get-NetConnectionProfile { if ($env:WP_ONLINE) { [pscustomobject]@{ IPv4Connectivity = $env:WP_ONLINE; IPv6Connectivity = 'NoTraffic' } } }
            function Get-CimClass { 'classe' }
            function New-CimInstance { param([switch]$ClientOnly, $Property) $Property.Subscription }
            function New-ScheduledTaskAction { param($Execute, $Argument) "$Execute $Argument" }
            function New-ScheduledTaskTrigger { param([switch]$AtLogOn, $User) 'logon' }
            function New-ScheduledTaskPrincipal { param($UserId, $LogonType, $RunLevel) $RunLevel }
            function New-ScheduledTaskSettingsSet { param([switch]$AllowStartIfOnBatteries, [switch]$DontStopIfGoingOnBatteries, $MultipleInstances, $ExecutionTimeLimit) 'ajustes' }
            function Register-ScheduledTask { param([switch]$Force, $TaskName, $Action, $Trigger, $Principal, $Settings) [Console]::WriteLine("REGISTRADA|$TaskName|$Action|$($Trigger -join '+')|$Principal") }
            function Unregister-ScheduledTask { param($TaskName, $Confirm) Set-Content "$env:WP_ROOT\removida.txt" $TaskName }
            function Start-Sleep { }
            """;
        var file = At("t.ps1");
        await File.WriteAllTextAsync(file, $"$env:windir = '{At("windir")}'; $env:ProgramFiles = '{At("pf")}'; $env:WP_ROOT = '{_root}';\n{stubs}\n{script}", new UTF8Encoding(true));
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", file]) { CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.Equal("", await error);
        return output;
    }

    /// <summary>O trecho real, da conferência da rede até o fim, com a aplicação trocada por um código de saída.</summary>
    private Task<string> ScheduleAsync(int exitCode, string onlineBefore, string onlineAfter, bool installed = true)
    {
        Directory.CreateDirectory(At("usb", "a.assets"));
        Directory.CreateDirectory(At("pf"));
        File.WriteAllText(At("usb", "winprovision-profile.json"), Profile);
        File.WriteAllText(At("usb", "a.assets", "configuration.xml"), "<Configuration/>");
        if (installed)
            File.WriteAllText(At("pf", "winprovision.exe"), "");
        File.WriteAllText(At("usb", "winprovision.exe"), "");
        var snippet = UnattendFirstLogonBuilder.BuildWinProvisionSnippet();
        var apply = snippet.IndexOf("    $recipe = ", StringComparison.Ordinal);
        var before = snippet[snippet.IndexOf("    function Test-WinProvisionOnline", StringComparison.Ordinal)..apply];
        var after = snippet[snippet.IndexOf("    \"winprovision exit code", StringComparison.Ordinal)..snippet.LastIndexOf("} 2>&1", StringComparison.Ordinal)];
        return RunAsync($"""
            $installed = '{At("pf", "winprovision.exe")}'; $recipe = '{At("usb", "winprovision-profile.json")}';
            $exe = '{(installed ? At("pf", "winprovision.exe") : At("usb", "winprovision.exe"))}';
            $env:WP_ONLINE = '{onlineBefore}';
            {before}
            $env:WP_ONLINE = '{onlineAfter}';
            cmd.exe /c exit {exitCode};
            {after}
            """);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("LocalNetwork", "Internet")]
    [InlineData("Internet", "")]
    public async Task ProgramsAreScheduledWhenTheInternetWasMissing(string before, string after)
    {
        var output = await ScheduleAsync(1, before, after);

        Assert.Contains("REGISTRADA|WinProvision Resume|powershell.exe", output, StringComparison.Ordinal);
        Assert.Contains("|logon+<QueryList>", output, StringComparison.Ordinal);
        Assert.Contains("|Highest", output, StringComparison.Ordinal);
        using var profile = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(Folder, "winprovision-profile.json")));
        var root = profile.RootElement;
        Assert.Equal(["schemaVersion", "metadata", "software"], root.EnumerateObject().Select(p => p.Name));
        Assert.Equal("João", root.GetProperty("metadata").GetProperty("name").GetString());
        Assert.Equal("7zip.7zip", root.GetProperty("software").GetProperty("packages")[0].GetProperty("id").GetString());
        Assert.Equal("<Configuration/>", await File.ReadAllTextAsync(Path.Combine(Folder, "a.assets", "configuration.xml")));
    }

    [Fact]
    public async Task WithoutTheInstalledAppTheTaskRunsACopyFromTheMedia()
    {
        var output = await ScheduleAsync(1, "", "", installed: false);

        Assert.Contains("REGISTRADA|WinProvision Resume", output, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(Folder, "app", "winprovision.exe")));
    }

    [Theory]
    [InlineData(0, "")]
    [InlineData(3010, "")]
    [InlineData(1, "Internet")]
    public async Task NothingIsScheduledWhenItWorkedOrTheFailureWasNotTheNetwork(int exitCode, string online)
    {
        var output = await ScheduleAsync(exitCode, online, online);

        Assert.DoesNotContain("REGISTRADA", output, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Folder));
    }

    [Fact]
    public async Task TheTaskWaitsForTheNetworkAndGivesUpAfterThreeAttempts()
    {
        await ScheduleAsync(1, "", "");
        // Um executável qualquer no lugar do WinProvision: sempre termina com erro para estes argumentos.
        Directory.CreateDirectory(At("pf", "WinProvision Store"));
        File.Copy(Path.Combine(Environment.SystemDirectory, "where.exe"), At("pf", "WinProvision Store", "winprovision.exe"));
        var resume = Path.Combine(Folder, "resume.ps1");
        await File.WriteAllTextAsync(resume, (await File.ReadAllTextAsync(resume)).Replace(UnattendFirstLogonBuilder.LogPath, At("log.txt"), StringComparison.Ordinal));

        await RunAsync($"$env:WP_ONLINE = ''; & '{resume}'");
        Assert.False(File.Exists(Path.Combine(Folder, "attempts.txt")));

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            Assert.False(File.Exists(At("removida.txt")));
            await RunAsync($"$env:WP_ONLINE = 'Internet'; & '{resume}'");
        }

        Assert.Equal("WinProvision Resume", (await File.ReadAllTextAsync(At("removida.txt"))).Trim());
        Assert.False(Directory.Exists(Folder));
        Assert.Contains("attempt 3", await File.ReadAllTextAsync(At("log.txt")), StringComparison.Ordinal);
    }

    /// <summary>Arquivos gerados antes da retomada ainda recebem o perfil novo.</summary>
    [Fact]
    public void SnippetsFromBeforeTheResumeAreStillReplaced()
    {
        var current = UnattendFirstLogonBuilder.BuildWinProvisionSnippet();
        var apply = current.IndexOf("    $recipe = ", StringComparison.Ordinal);
        var start = current.IndexOf("    function Test-WinProvisionOnline", StringComparison.Ordinal);
        var code = current.IndexOf("    $source = if ($embedded)", StringComparison.Ordinal);
        var old = current[..start] + current[apply..code] + current[current.LastIndexOf("} 2>&1", StringComparison.Ordinal)..];
        var plan = new UnattendPlan { AppsAndScripts = new() { Scripts = [new(UnattendScriptStage.FirstLogon, UnattendScriptType.Ps1, old)] } };

        Assert.Equal(current, Assert.Single(UnattendFirstLogonBuilder.WithProfile(plan).AppsAndScripts.Scripts).Content);
    }
}
