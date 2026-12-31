using System.Diagnostics;
using System.Text;
using System.Xml.Linq;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Provisioning;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Process;
using WinProvision.Extensions.WinPe;
using WinProvision.Extensions.WinPe.Agent;
using WinProvision.Extensions.WinPe.Disk;
using WinProvision.Providers.Provisioning.Unattend;
using Xunit;

namespace Extensions.WinPe.Tests;

public sealed class WinPeFirstRunTests
{
    private static readonly XNamespace Ns = "urn:schemas-microsoft-com:unattend";

    private const string Scripts = @"W:\Windows\Setup\Scripts";
    private const string Panther = @"W:\Windows\Panther\unattend.xml";

    [Fact]
    public async Task AppFolderCreatesBothTriggersAndAMinimalAnswerFile()
    {
        var fs = MediaWithApp();

        var result = await ApplyAsync(fs, robocopyExitCode: 1);

        Assert.True(result.IsSuccess, result.Message);
        Assert.Contains("-Phase SetupComplete", fs.ReadAllText(Scripts + @"\SetupComplete.cmd"), StringComparison.Ordinal);
        Assert.StartsWith("\uFEFFparam(", fs.ReadAllText(Scripts + @"\WinProvisionFirstRun.ps1"), StringComparison.Ordinal);
        var answer = XDocument.Parse(fs.ReadAllText(Panther)!);
        var settings = Assert.Single(answer.Root!.Elements(Ns + "settings"));
        Assert.Equal("oobeSystem", (string?)settings.Attribute("pass"));
        // Só o comando: nada que pule as perguntas do OOBE.
        var component = Assert.Single(settings.Elements(Ns + "component"));
        Assert.Equal("FirstLogonCommands", Assert.Single(component.Elements()).Name.LocalName);
        Assert.Equal(["FirstLogon", "Cleanup"], answer.Descendants(Ns + "CommandLine").Select(c => c.Value.Split(' ')[^1]));
        Assert.True(fs.FileExists(@"W:\Windows\Panther\Unattend\unattend.xml"));
        // Antes de qualquer FirstLogonCommand, e também sem SetupComplete (chave OEM).
        Assert.True(fs.FileExists(Scripts + @"\" + ProvisioningMediaLayout.FirstRunPendingName));
    }

    [Theory]
    [InlineData(1, true)] // o valor não existe: é criado e marcado para sair
    [InlineData(0, false)] // já estava na imagem: nem é regravado nem será apagado
    public async Task TheDefaultProfileKeepsStartClosedOnlyWhenTheImageDoesNotAlready(int queryExitCode, bool adds)
    {
        var fs = MediaWithApp();
        fs.AddFile(@"W:\Users\Default\NTUSER.DAT", "hive");
        var calls = new List<ProcessRunOptions>();

        var result = await ApplyAsync(fs, robocopyExitCode: 1, calls, regQueryExitCode: queryExitCode);

        Assert.True(result.IsSuccess, result.Message);
        var verbs = calls.Where(c => Path.GetFileName(c.FileName) == "reg.exe").Select(c => c.Arguments[0]);
        Assert.Equal(adds ? ["load", "query", "add", "unload"] : ["load", "query", "unload"], verbs);
        Assert.Equal(adds, fs.FileExists(Scripts + @"\" + WinPeFirstRunHooks.StartMarkerFileName));
    }

    [Fact]
    public async Task AMarkerThatCannotBeWrittenIsOnlyAWarningAndTheValueIsNotCreated()
    {
        var fs = MediaWithApp();
        fs.AddFile(@"W:\Users\Default\NTUSER.DAT", "hive");
        fs.FailingWriteSuffix = WinPeFirstRunHooks.StartMarkerFileName;
        var calls = new List<ProcessRunOptions>();

        var result = await ApplyAsync(fs, robocopyExitCode: 1, calls);

        Assert.True(result.IsSuccess, result.Message);
        Assert.Contains(result.Value!.Warnings, w => w.Contains("falha simulada", StringComparison.Ordinal));
        var verbs = calls.Where(c => Path.GetFileName(c.FileName) == "reg.exe").Select(c => c.Arguments[0]);
        Assert.Equal(["load", "query", "unload"], verbs);
    }

    [Theory]
    [InlineData(true, true, true)] // administrador: tarefa que volta no logon seguinte, se o computador reiniciar
    [InlineData(true, false, true)] // o MSI falha: a tarefa já foi agendada
    [InlineData(false, true, false)] // conta comum: um processo à parte
    public void TheFirstLogonSchedulesTheStartMenuRestoreBeforeWhatMayFail(bool administrator, bool installed, bool task)
    {
        using var machine = new FakeMachine(administrator, installed);
        machine.MarkStartSetting();
        if (!installed)
            machine.AddInstaller();

        var output = machine.Run("FirstLogon", refused: false, $@"Local\WinProvision.Test.{Guid.NewGuid():N}");

        Assert.Equal(task, output.Contains("start -TaskName WinProvision Restore Start Menu", StringComparison.Ordinal));
        Assert.Equal(!task, output.Contains("restore ", StringComparison.Ordinal));
        // Só depois da área de trabalho: nada é apagado dentro dos comandos do primeiro logon.
        Assert.True(machine.UserStartSetting);
        Assert.DoesNotContain("reg ", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, "", true, true)] // tudo sai
    [InlineData(true, "load", false, false)] // o perfil Default não carrega: tenta no logon seguinte
    [InlineData(true, "delete", false, false)]
    [InlineData(true, "unload", false, false)] // o hive ficou carregado: não vale como feito
    [InlineData(false, "", false, true)] // conta comum: sai da conta; o Default espera um administrador
    public void TheStartMenuSettingLeavesAfterTheDesktop(bool administrator, string failing, bool unmarked, bool unregistered)
    {
        using var machine = new FakeMachine(administrator, installed: false);
        machine.MarkStartSetting();

        var output = machine.Run("RestoreStart", refused: false, $@"Local\WinProvision.Test.{Guid.NewGuid():N}",
            failingReg: failing);

        Assert.False(machine.UserStartSetting);
        Assert.Equal(administrator, output.Contains("reg load ", StringComparison.Ordinal));
        Assert.Equal(administrator && failing != "load", output.Contains("reg delete ", StringComparison.Ordinal));
        Assert.Equal(unmarked, !File.Exists(machine.StartMarker));
        Assert.Equal(unregistered, output.Contains("unregister -TaskName WinProvision Restore Start Menu", StringComparison.Ordinal));
    }

    [Fact]
    public void TheStartMenuRestoreWaitsForTheApplyThatMayHoldTheDefaultProfile()
    {
        using var machine = new FakeMachine(administrator: true, installed: true);
        machine.MarkStartSetting();
        var mutex = $@"Local\WinProvision.Test.{Guid.NewGuid():N}";
        using var applying = new Mutex(false, mutex);

        var output = machine.Run("RestoreStart", refused: false, mutex);

        // Os dublês não dormem: a espera chega ao limite antes de o perfil ser carregado.
        Assert.InRange(output.LastIndexOf("slept 5", StringComparison.Ordinal), 0,
            output.IndexOf("reg load ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("RestoreStart")]
    [InlineData("FirstLogon")]
    [InlineData("Startup")]
    public void AStartMenuSettingTheMediaDidNotCreateStays(string phase)
    {
        using var machine = new FakeMachine(administrator: true, installed: true);
        machine.MarkStartSetting();
        File.Delete(machine.StartMarker);

        var output = machine.Run(phase, refused: false, $@"Local\WinProvision.Test.{Guid.NewGuid():N}");

        Assert.True(machine.UserStartSetting);
        Assert.DoesNotContain("reg ", output, StringComparison.Ordinal);
        Assert.DoesNotContain("Restore Start Menu", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithoutAppFolderNothingIsHooked()
    {
        var fs = new WinPePartitionPlannerTests.FakePartitionFileSystem();

        var result = await ApplyAsync(fs, robocopyExitCode: 1);

        Assert.True(result.IsSuccess, result.Message);
        Assert.False(fs.FileExists(Scripts + @"\SetupComplete.cmd"));
        Assert.False(fs.FileExists(Panther));
    }

    [Fact]
    public async Task AppFolderCopyFailureFailsTheInstallation()
    {
        var result = await ApplyAsync(MediaWithApp(), robocopyExitCode: 8);

        Assert.False(result.IsSuccess);
        Assert.Contains(ProvisioningMediaLayout.AppRelativeFolder, result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExistingSetupCompleteAndCommandsAreKept()
    {
        var fs = MediaWithApp();
        fs.AddFile(Scripts + @"\SetupComplete.cmd", "echo oem");
        fs.AddFile(Panther, """
            <unattend xmlns="urn:schemas-microsoft-com:unattend" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
              <settings pass="oobeSystem">
                <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64">
                  <FirstLogonCommands>
                    <SynchronousCommand wcm:action="add"><Order>1</Order><CommandLine>user.cmd</CommandLine></SynchronousCommand>
                  </FirstLogonCommands>
                </component>
              </settings>
            </unattend>
            """);

        var result = await ApplyAsync(fs, robocopyExitCode: 1);

        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal("echo oem", fs.ReadAllText(Scripts + @"\SetupComplete.original.cmd"));
        Assert.Contains("call \"%~dp0SetupComplete.original.cmd\"", fs.ReadAllText(Scripts + @"\SetupComplete.cmd"), StringComparison.Ordinal);
        var commands = XDocument.Parse(fs.ReadAllText(Panther)!).Descendants(Ns + "SynchronousCommand").ToList();
        Assert.Equal(["1", "2", "3"], commands.Select(c => c.Element(Ns + "Order")!.Value));
        Assert.Equal("user.cmd", commands[1].Element(Ns + "CommandLine")!.Value);

        // Aplicar de novo não duplica o gatilho.
        var again = WinPeFirstRunHooks.AddFirstLogonCommand(fs.ReadAllBytes(Panther));
        Assert.Equal(3, XDocument.Parse(again).Descendants(Ns + "SynchronousCommand").Count());
    }

    [Fact]
    public void SnippetOfTheGeneratedAnswerFileIsRemovedSoOnlyOneTriggerApplies()
    {
        // O trecho que as versões anteriores geravam: arquivos já exportados continuam existindo.
        const string oldTrigger = """
            # WinProvision zero-touch
            $log = 'C:\ProgramData\WinProvision\Logs\unattend-first-logon.log';
            & {
                & $exe collection apply $folder --yes;
            } 2>&1 | ForEach-Object { "$_" } | Out-File -FilePath $log -Append -Encoding utf8;
            """;
        var generated = UnattendXmlBuilder.Build(new UnattendPlan
        {
            AppsAndScripts = new() { Scripts = [new(UnattendScriptStage.FirstLogon, UnattendScriptType.Ps1, "'antes';\n" + oldTrigger)] },
        });
        Assert.Contains("collection apply", FirstLogonScripts(generated), StringComparison.Ordinal);

        var merged = WinPeFirstRunHooks.AddFirstLogonCommand(Encoding.UTF8.GetBytes(generated));
        var scripts = FirstLogonScripts(merged);

        Assert.DoesNotContain("collection apply", scripts, StringComparison.Ordinal);
        Assert.Contains("'antes';", scripts, StringComparison.Ordinal);
        AssertParses(scripts);
    }

    [Fact]
    public void FirstRunScriptParsesAndAppliesForNewUsers()
    {
        var script = WinPeFirstRunHooks.BuildScript();

        Assert.Contains("collection apply $folder --yes --new-users --setup-screen", script, StringComparison.Ordinal);
        // A caixa de mensagem depende da entrega à tela, e a tela espera o script antes de reiniciar ou sair.
        Assert.Contains($"-eq '{ProvisioningMediaLayout.SetupScreenShownMarker}'", script, StringComparison.Ordinal);
        Assert.Contains("if (-not $screenShown)", script, StringComparison.Ordinal);
        Assert.Contains($"Mutex($false, '{ProvisioningMediaLayout.FirstRunRunningName}')", script, StringComparison.Ordinal);
        AssertParses(script);
    }

    [Fact]
    public void ShellSetupInASecondOobePassIsReusedAndOrdersStayUnique()
    {
        const string answer = """
            <unattend xmlns="urn:schemas-microsoft-com:unattend">
              <settings pass="oobeSystem"><component name="Microsoft-Windows-International-Core" processorArchitecture="amd64" /></settings>
              <settings pass="oobeSystem">
                <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64">
                  <FirstLogonCommands>
                    <SynchronousCommand><Order>1</Order><CommandLine>segundo.cmd</CommandLine></SynchronousCommand>
                    <SynchronousCommand><Order>0</Order><CommandLine>primeiro.cmd</CommandLine></SynchronousCommand>
                  </FirstLogonCommands>
                </component>
              </settings>
            </unattend>
            """;

        var document = XDocument.Parse(WinPeFirstRunHooks.AddFirstLogonCommand(Encoding.UTF8.GetBytes(answer)));

        Assert.Single(document.Descendants(), e => (string?)e.Attribute("name") == "Microsoft-Windows-Shell-Setup");
        var commands = document.Descendants().Where(e => e.Name.LocalName == "SynchronousCommand")
            .Select(e => (Order: (int)e.Elements().Single(c => c.Name.LocalName == "Order"), Line: e.Elements().Single(c => c.Name.LocalName == "CommandLine").Value))
            .OrderBy(c => c.Order)
            .ToList();
        Assert.Equal([1, 2, 3, 4], commands.Select(c => c.Order));
        Assert.Contains("WinProvisionFirstRun.ps1", commands[0].Line, StringComparison.Ordinal);
        Assert.Equal(["primeiro.cmd", "segundo.cmd"], commands.Skip(1).SkipLast(1).Select(c => c.Line));
        Assert.EndsWith("-Phase Cleanup", commands[^1].Line, StringComparison.Ordinal);
    }

    [Fact]
    public void AnswerFileInWindows1252KeepsItsAccents()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var bytes = Encoding.GetEncoding(1252).GetBytes(
            "<?xml version=\"1.0\" encoding=\"windows-1252\"?><unattend xmlns=\"urn:schemas-microsoft-com:unattend\"><!-- João Conceição --></unattend>");

        var merged = WinPeFirstRunHooks.AddFirstLogonCommand(bytes);

        Assert.Contains("João Conceição", merged, StringComparison.Ordinal);
    }

    [Fact]
    public void FirstLogonClearsTheSecretsOfEveryCopyBeforeApplyingAndCleanupDeletesThem()
    {
        var script = WinPeFirstRunHooks.BuildScript();

        foreach (var copy in new[] { @"Panther\unattend.xml", @"Panther\unattend-original.xml", @"Panther\Unattend\unattend.xml" })
            Assert.Contains(copy, script, StringComparison.Ordinal);

        Assert.True(script.IndexOf("Clear-AnswerFileSecrets $answers", StringComparison.Ordinal)
            < script.IndexOf("collection apply $folder", StringComparison.Ordinal));

        // Executa o trecho de verdade numa pasta temporária no lugar do Windows.
        var windows = Directory.CreateTempSubdirectory("winprovision-answers-");
        try
        {
            var unattend = Directory.CreateDirectory(Path.Combine(windows.FullName, "Panther", "Unattend"));
            var plan = UnattendPresets.Find(UnattendPresets.Default)!.Create();
            plan = plan with
            {
                AccountsAndNetwork = plan.AccountsAndNetwork with
                {
                    ObscurePasswords = false,
                    Accounts = [new() { Name = "Fulano", Password = "segredo-da-conta" }],
                    Wifi = new() { Mode = UnattendWifiMode.Configure, Ssid = "rede", Password = "segredo-do-wifi" },
                },
            };
            var answer = WinPeFirstRunHooks.AddFirstLogonCommand(UnattendXmlBuilder.BuildBytes(plan));
            string[] copies = [Path.Combine(windows.FullName, "Panther", "unattend.xml"), Path.Combine(unattend.FullName, "unattend.xml")];
            foreach (var copy in copies)
                File.WriteAllText(copy, answer, new UTF8Encoding(false));

            var file = Path.Combine(windows.FullName, "script.ps1");
            File.WriteAllText(file, script, new UTF8Encoding(true));
            var test = Path.Combine(windows.FullName, "test.ps1");
            File.WriteAllText(test, $$"""
                $ast = [System.Management.Automation.Language.Parser]::ParseFile('{{file}}', [ref]$null, [ref]$null);
                $ast.FindAll({ $args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $args[0].Name -eq 'Clear-AnswerFileSecrets' }, $true) |
                    ForEach-Object { Invoke-Expression $_.Extent.Text };
                function Write-FirstRunLog($Text) { $Text }
                Clear-AnswerFileSecrets @('{{copies[0]}}', '{{copies[1]}}');
                """, new UTF8Encoding(true));

            var output = RunPowerShell("-ExecutionPolicy", "Bypass", "-File", test);

            Assert.DoesNotContain("Could not clear", output, StringComparison.Ordinal);
            foreach (var copy in copies)
            {
                var cleared = File.ReadAllText(copy);
                Assert.DoesNotContain("segredo-da-conta", cleared, StringComparison.Ordinal);
                Assert.DoesNotContain("segredo-do-wifi", cleared, StringComparison.Ordinal);
                Assert.Equal(XDocument.Parse(answer).Descendants(Ns + "CommandLine").Select(c => c.Value),
                    XDocument.Parse(cleared).Descendants(Ns + "CommandLine").Select(c => c.Value));
            }
        }
        finally
        {
            windows.Delete(recursive: true);
        }
    }

    [Fact]
    public void SetupCompleteAndFirstLogonScheduleTheCleanupAsSystemBeforeAnythingElse()
    {
        var script = WinPeFirstRunHooks.BuildScript();

        var register = script.IndexOf("Register-ScheduledTask -Force -ErrorAction Stop -TaskName 'WinProvision Answer File Cleanup'", StringComparison.Ordinal);
        Assert.InRange(register, 0, script.IndexOf("if ($Phase -eq 'SetupComplete') { return }", StringComparison.Ordinal));
        Assert.InRange(register, 0, script.IndexOf("Clear-AnswerFileSecrets $answers }", StringComparison.Ordinal));
        Assert.Contains("-UserId 'S-1-5-18' -LogonType ServiceAccount", script, StringComparison.Ordinal);
        Assert.Contains("-AtStartup", script, StringComparison.Ordinal);
        Assert.Contains("-Phase Startup", script, StringComparison.Ordinal);
        AssertParses(script);
    }

    /// <summary>O trecho roda de verdade, com o Windows trocado por uma pasta temporária e o Agendador por dublês.</summary>
    [Theory]
    [InlineData("Fulano", null, false, false)] // primeiro logon em andamento
    [InlineData("Fulano", null, true, true)] // alguém já tinha entrado antes deste boot
    [InlineData("Fulano", -2, false, true)] // a fase FirstLogon terminou antes deste boot
    [InlineData("Fulano", 0, false, false)] // terminou neste boot: os comandos seguintes podem estar rodando
    [InlineData("defaultuser0", null, true, false)]
    public void StartupClearsSecretsAndKeepsTheCopiesWhileTheFirstLogonMayBeRunning(
        string user, int? doneHoursFromNow, bool profileFromEarlierBoot, bool deletes)
    {
        var windows = Directory.CreateTempSubdirectory("winprovision-startup-");
        try
        {
            const string answer = "<unattend><Password><Value>segredo</Value></Password><CommandLine>fica.cmd</CommandLine></unattend>";
            var copies = new[] { @"Panther\unattend.xml", @"System32\Sysprep\unattend.xml", "unattend.xml", "autounattend.xml" }
                .Select(relative => Path.Combine(windows.FullName, relative)).ToList();
            foreach (var copy in copies)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.WriteAllText(copy, answer);
            }

            var profile = Directory.CreateDirectory(Path.Combine(windows.FullName, "Users", user)).FullName;
            if (doneHoursFromNow is { } hours)
            {
                var logs = Directory.CreateDirectory(Path.Combine(windows.FullName, "WinProvision", "Logs"));
                var done = Path.Combine(logs.FullName, "first-logon.done");
                File.WriteAllText(done, "");
                File.SetLastWriteTime(done, DateTime.Now.AddHours(hours));
            }

            var file = Path.Combine(windows.FullName, "script.ps1");
            // No texto, e não no ambiente: sem o SystemRoot verdadeiro o PowerShell não carrega os módulos.
            var script = WinPeFirstRunHooks.BuildScript()
                .Replace("$env:SystemRoot", windows.FullName, StringComparison.Ordinal)
                .Replace("$env:SystemDrive", windows.FullName, StringComparison.Ordinal)
                .Replace("$env:ProgramData", windows.FullName, StringComparison.Ordinal);
            Assert.DoesNotContain("$env:System", script, StringComparison.Ordinal);
            File.WriteAllText(file, script, new UTF8Encoding(true));
            var test = Path.Combine(windows.FullName, "test.ps1");
            var boot = profileFromEarlierBoot ? 1 : -1;
            File.WriteAllText(test, $$"""
                function Get-CimInstance($ClassName) {
                    if ($ClassName -eq 'Win32_OperatingSystem') { return [pscustomobject]@{ LastBootUpTime = (Get-Date).AddHours({{boot}}) } }
                    [pscustomobject]@{ LocalPath = '{{profile}}' }
                }
                function Unregister-ScheduledTask { 'unregistered' }
                & '{{file}}' -Phase Startup;
                """, new UTF8Encoding(true));

            var output = RunPowerShell("-ExecutionPolicy", "Bypass", "-File", test);

            Assert.Equal(deletes, output.Contains("unregistered", StringComparison.Ordinal));
            foreach (var copy in copies)
            {
                Assert.Equal(!deletes, File.Exists(copy));
                if (!deletes)
                {
                    var left = File.ReadAllText(copy);
                    Assert.DoesNotContain("segredo", left, StringComparison.Ordinal);
                    Assert.Contains("fica.cmd", left, StringComparison.Ordinal);
                }
            }
        }
        finally
        {
            windows.Delete(recursive: true);
        }
    }

    /// <summary>O SetupComplete (SYSTEM) cria o log; uma conta comum só o lê e mesmo assim a CLI precisa rodar.</summary>
    [Fact]
    public void AReadOnlyFirstRunLogDoesNotKeepTheApplyFromRunning()
    {
        var root = Directory.CreateTempSubdirectory("winprovision-readonly-log-");
        var log = Path.Combine(root.FullName, "WinProvision", "Logs", "first-run.log");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(log)!);
            File.WriteAllText(log, "antes");
            File.SetAttributes(log, FileAttributes.ReadOnly);
            var app = Directory.CreateDirectory(Path.Combine(root.FullName, "WinProvision", "App"));
            File.WriteAllText(Path.Combine(app.FullName, "profile.json"), "{}");
            var cli = Path.Combine(root.FullName, "winprovision.cmd");
            File.WriteAllText(cli, "@echo aplicado %*\r\n@exit /b 3\r\n");

            var script = WinPeFirstRunHooks.BuildScript()
                .Replace("$env:SystemRoot", root.FullName, StringComparison.Ordinal)
                .Replace("$env:SystemDrive", root.FullName, StringComparison.Ordinal)
                .Replace("$env:ProgramData", root.FullName, StringComparison.Ordinal)
                .Replace("$env:LOCALAPPDATA", Path.Combine(root.FullName, "Local"), StringComparison.Ordinal)
                .Replace("Join-Path \"$env:ProgramFiles\\WinProvision Store\" 'winprovision.exe'", $"'{cli}'", StringComparison.Ordinal);
            Assert.Contains(cli, script, StringComparison.Ordinal);
            var marker = $@"Software\WinProvisionTest-{Guid.NewGuid():N}";
            script = script.Replace(WinPeFirstRunHooks.LogonMarkerKey, marker, StringComparison.Ordinal)
                .Replace(WinPeFirstRunHooks.NetworkPromptOffKey, $@"HKCU:\{marker}-net\NetworkPromptOff", StringComparison.Ordinal);
            var file = Path.Combine(root.FullName, "script.ps1");
            File.WriteAllText(file, script, new UTF8Encoding(true));
            var test = Path.Combine(root.FullName, "test.ps1");
            File.WriteAllText(test, $$"""
                function Register-ScheduledTask { }
                function New-ScheduledTaskAction { }
                function New-ScheduledTaskTrigger { }
                function New-ScheduledTaskPrincipal { }
                function New-ScheduledTaskSettingsSet { }
                function Start-ScheduledTask { }
                function Unregister-ScheduledTask { }
                function Start-Sleep { }
                & '{{file}}' -Phase FirstLogon;
                """, new UTF8Encoding(true));

            RunPowerShell("-ExecutionPolicy", "Bypass", "-File", test);
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(marker, throwOnMissingSubKey: false);
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(marker + "-net", throwOnMissingSubKey: false);

            var userLog = Path.Combine(root.FullName, "Local", "WinProvision", "Logs", "first-run.log");
            Assert.True(File.Exists(userLog), "sem log por usuário");
            var written = File.ReadAllText(userLog);
            Assert.Contains("aplicado collection apply", written, StringComparison.Ordinal);
            Assert.Contains("collection apply exit code: 3", written, StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(root.FullName, "WinProvision", "Logs", "first-logon.done")));
        }
        finally
        {
            File.SetAttributes(log, FileAttributes.Normal);
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void AStandardAccountIsToldTheRealOutcomeAfterTheApply()
    {
        var script = WinPeFirstRunHooks.BuildScript();

        var apply = script.IndexOf("collection apply $folder", StringComparison.Ordinal);
        Assert.InRange(apply, 0, script.IndexOf("Esta conta não é administradora", StringComparison.Ordinal));
        Assert.Contains(@"Setup\Scripts\WinProvisionCollectionResume\armed", script, StringComparison.Ordinal);
        Assert.Contains("$code -eq 5", script, StringComparison.Ordinal);
        Assert.Contains("WinProvision Store > Provisioning > Programs.", script, StringComparison.Ordinal);
        Assert.Contains("WinProvision Store > Provisionamento > Programas.", script, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public async Task OnlyAdministratorsAndTheSystemWriteInTheInstalledFolder(int icaclsExitCode)
    {
        var calls = new List<ProcessRunOptions>();

        var result = await ApplyAsync(MediaWithApp(), robocopyExitCode: 1, calls, icaclsExitCode);

        var names = calls.Select(c => Path.GetFileName(c.FileName)).ToList();
        var icacls = calls[names.IndexOf("icacls.exe")];
        Assert.Equal([@"W:\WinProvision", "/inheritance:r", "/grant:r", "*S-1-5-18:(OI)(CI)F", "*S-1-5-32-544:(OI)(CI)F", "*S-1-5-32-545:(OI)(CI)RX"],
            icacls.Arguments);
        Assert.Equal(icaclsExitCode == 0, result.IsSuccess);
        Assert.Equal(icaclsExitCode == 0, calls.Any(c => c.Arguments.Contains(@"W:\WinProvision\App")));
    }

    [Fact]
    public async Task AppFolderLeavesATriggerThatWaitsForAnAdministrator()
    {
        var fs = MediaWithApp();

        var result = await ApplyAsync(fs, robocopyExitCode: 1);

        Assert.True(result.IsSuccess, result.Message);
        var trigger = fs.ReadAllText(@"W:\ProgramData\Microsoft\Windows\Start Menu\Programs\StartUp\WinProvisionAwaitAdministrator.cmd");
        Assert.Contains(@"""%SystemRoot%\Setup\Scripts\WinProvisionFirstRun.ps1"" -Phase AwaitAdministrator", trigger, StringComparison.Ordinal);
        // Pastas com arquivo de administrador não viram junção de uma conta comum.
        foreach (var file in WinPeFirstRunHooks.ProtectedDataFiles)
            Assert.Equal("", fs.ReadAllText(@"W:\" + file));
    }

    [Fact]
    public void TheInstallerRemovesTheWaitingTrigger()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "WinProvision.Next.slnx")))
            root = root.Parent;
        var package = XDocument.Load(Path.Combine(root!.FullName, "installer", "WinProvision.Installer", "Package.wxs"));

        var remove = Assert.Single(package.Descendants(), e => e.Name.LocalName == "RemoveFile");
        Assert.Equal(WinPeFirstRunHooks.AwaitAdministratorName, (string?)remove.Attribute("Name"));
        var folder = package.Descendants().Single(e => e.Name.LocalName == "Directory"
            && (string?)e.Attribute("Id") == (string?)remove.Parent!.Attribute("Directory"));
        var names = folder.AncestorsAndSelf().Where(e => e.Name.LocalName == "Directory").Select(e => (string?)e.Attribute("Name")).Reverse();
        Assert.Equal(WinPeFirstRunHooks.StartupFolder, @"ProgramData\" + string.Join('\\', names));
    }

    [Theory]
    [InlineData(true, 1, false)] // o MSI falha: tenta de novo nos dois logons seguintes
    [InlineData(true, 3, true)] // terceira falha: para de pedir
    [InlineData(false, 1, true)] // sem MSI não há o que pedir
    public void AFailingInstallationStopsAskingForElevation(bool hasInstaller, int logons, bool removed)
    {
        using var machine = new FakeMachine(administrator: true, installed: false);
        if (hasInstaller)
            machine.AddInstaller();

        var output = "";
        for (var logon = 0; logon < logons; logon++)
            output = machine.Run("FirstLogon -FromStartup", refused: false, $@"Local\WinProvision.Test.{Guid.NewGuid():N}");

        Assert.Equal(!removed, File.Exists(machine.Trigger));
        Assert.Contains("popup ", output, StringComparison.Ordinal);
    }

    [Fact]
    public void AFirstLogonThatAlreadyFailedIsThisLogonsAttempt()
    {
        using var machine = new FakeMachine(administrator: true, installed: false);
        machine.AddInstaller();
        var mutex = $@"Local\WinProvision.Test.{Guid.NewGuid():N}";

        machine.Run("FirstLogon", refused: false, mutex);
        var output = machine.Run("AwaitAdministrator", refused: false, mutex);

        Assert.DoesNotContain("runas ", output, StringComparison.Ordinal);
    }

    [Fact]
    public void TheRunningSignalIsSeenFromEverySession() =>
        Assert.StartsWith(@"Global\", ProvisioningMediaLayout.FirstRunRunningName, StringComparison.Ordinal);

    [Fact]
    public void TheRestartWaitLastsFromTheMediaUntilTheCleanup()
    {
        using var machine = new FakeMachine(administrator: true, installed: true);
        var mutex = $@"Local\WinProvision.Test.{Guid.NewGuid():N}";

        // Quem cria é a mídia: o primeiro comando pode começar depois da limpeza e não pode recriar a espera.
        machine.Run("FirstLogon", refused: false, mutex);
        Assert.False(File.Exists(machine.Pending));

        File.WriteAllText(machine.Pending, "");
        machine.Run("FirstLogon", refused: false, mutex);
        Assert.True(File.Exists(machine.Pending));

        machine.Run("Cleanup", refused: false, mutex);
        Assert.False(File.Exists(machine.Pending));
        Assert.Contains("[Cleanup] Cleanup started.", machine.Log, StringComparison.Ordinal);
        Assert.Contains("[Cleanup] Cleanup finished.", machine.Log, StringComparison.Ordinal);

        // O gatilho da pasta Inicializar não tem comandos depois dele.
        File.WriteAllText(machine.Pending, "");
        machine.Run("FirstLogon -FromStartup", refused: false, mutex);
        Assert.False(File.Exists(machine.Pending));
    }

    [Theory]
    [InlineData(false, false, false, false, false)] // conta comum: nada
    [InlineData(true, true, false, false, false)] // app já instalado: nada
    [InlineData(true, false, false, false, true)] // administrador: avisa e pede o UAC uma vez
    [InlineData(true, false, true, false, true)] // UAC recusado: não repete no mesmo logon e o gatilho fica
    [InlineData(true, false, false, true, false)] // primeiro logon em andamento
    public void TheWaitingTriggerAsksOnlyAnAdministratorWhileTheAppIsMissing(
        bool administrator, bool installed, bool refused, bool running, bool asks)
    {
        using var machine = new FakeMachine(administrator, installed);
        var mutex = $@"Local\WinProvision.Test.{Guid.NewGuid():N}";
        using var held = running ? new Mutex(false, mutex) : null;

        var output = machine.Run("AwaitAdministrator", refused, mutex);

        Assert.Equal(asks ? 1 : 0, output.Split("runas ").Length - 1);
        Assert.Equal(asks ? 1 : 0, output.Split("popup ").Length - 1);
        if (asks)
            Assert.Contains("-Phase FirstLogon", output, StringComparison.Ordinal);
        Assert.True(File.Exists(machine.Trigger));
        Assert.Equal(refused, File.Exists(machine.UserLog)
            && File.ReadAllText(machine.UserLog).Contains("Elevation was not granted", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false, false, true)] // conta comum sem o app: espera um administrador
    [InlineData(true, true, false)] // instalado: o gatilho some
    public void FirstLogonWaitsForAnAdministratorOrRemovesTheTrigger(bool administrator, bool installed, bool waits)
    {
        using var machine = new FakeMachine(administrator, installed);

        var output = machine.Run("FirstLogon", refused: false, $@"Local\WinProvision.Test.{Guid.NewGuid():N}");

        Assert.Equal(waits, File.Exists(machine.Trigger));
        // O comando não fica preso num aviso sob a animação: outro processo o mostra.
        Assert.DoesNotContain("popup ", output, StringComparison.Ordinal);
        Assert.Equal(waits, output.Contains("-Phase Message", StringComparison.Ordinal));
        Assert.DoesNotContain("msiexec ", output, StringComparison.Ordinal);
    }

    [Fact]
    public void FirstLogonOnlySchedulesTheApplyForTheSameUserElevated()
    {
        using var machine = new FakeMachine(administrator: true, installed: true);
        machine.AddProfile();

        var output = machine.Run("FirstLogon", refused: false, $@"Local\WinProvision.Test.{Guid.NewGuid():N}");

        Assert.DoesNotContain("aplicado", machine.Log, StringComparison.Ordinal);
        Assert.Contains("start -TaskName WinProvision First Run Apply", output, StringComparison.Ordinal);
        Assert.DoesNotContain("WinProvision Open App", output, StringComparison.Ordinal);
        var script = WinPeFirstRunHooks.BuildScript();
        Assert.Contains("-LogonType Interactive -RunLevel Highest", script, StringComparison.Ordinal);
        Assert.Contains("-AtLogOn -User $user", script, StringComparison.Ordinal);
        Assert.True(machine.NetworkPromptOff);
    }

    [Fact]
    public void TheTaskAppliesOpensTheAppAndRemovesItself()
    {
        using var machine = new FakeMachine(administrator: true, installed: true);
        machine.AddProfile();

        var output = machine.Run("Apply", refused: false, $@"Local\WinProvision.Test.{Guid.NewGuid():N}");

        Assert.Contains("aplicado collection apply", machine.Log, StringComparison.Ordinal);
        Assert.Contains("start -TaskName WinProvision Open App", output, StringComparison.Ordinal);
        // A tarefa sai antes de o aplicativo abrir: um reinício ali não aplica tudo de novo.
        Assert.InRange(output.IndexOf("unregister -TaskName WinProvision First Run Apply", StringComparison.Ordinal),
            0, output.IndexOf("start -TaskName WinProvision Open App", StringComparison.Ordinal));
        Assert.False(File.Exists(machine.Attempts));
        Assert.DoesNotContain("did not show up", machine.Log, StringComparison.Ordinal);
    }

    /// <summary>Sem o Explorer ou com a animação a área de trabalho não chegou; com ela, o pendente espera pouco.</summary>
    [Theory]
    [InlineData("", false, "did not show up", 180)]
    [InlineData("explorer,FirstLogonAnim", false, "did not show up", 180)]
    [InlineData("explorer", true, "did not report their end", 23)]
    public void TheTaskWaitsForTheDesktopButNotForever(string processes, bool commandsPending, string logged, int waits)
    {
        using var machine = new FakeMachine(administrator: true, installed: true);
        machine.AddProfile();
        if (commandsPending)
            File.WriteAllText(machine.Pending, "");

        var output = machine.Run("Apply", refused: false, $@"Local\WinProvision.Test.{Guid.NewGuid():N}", shell: processes);

        Assert.Contains(logged, machine.Log, StringComparison.Ordinal);
        Assert.Contains("aplicado collection apply", machine.Log, StringComparison.Ordinal);
        Assert.Equal(waits, output.Split("slept 5").Length - 1);
    }

    /// <summary>Os três avisos do primeiro logon: instalador ausente, instalação que falha e conta comum.</summary>
    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    public void NoMessageHoldsTheFirstLogon(bool administrator, bool installed, bool hasInstaller)
    {
        using var machine = new FakeMachine(administrator, installed);
        if (hasInstaller)
            machine.AddInstaller();
        if (installed)
        {
            machine.AddProfile();
            machine.RefuseApply();
        }

        var output = machine.Run("FirstLogon", refused: false, $@"Local\WinProvision.Test.{Guid.NewGuid():N}");

        Assert.DoesNotContain("popup ", output, StringComparison.Ordinal);
        Assert.Single(output.Split('\n'), line => line.Contains("-Phase Message -Message ", StringComparison.Ordinal));
    }

    [Fact]
    public void TheMessageProcessShowsTheTextOnTheDesktopWithoutHoldingTheRestart()
    {
        using var machine = new FakeMachine(administrator: false, installed: false);
        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes("Não foi possível"));
        var mutex = $@"Local\WinProvision.Test.{Guid.NewGuid():N}";

        var output = machine.Run($"Message -Message {encoded} -Icon 48", refused: false, mutex);

        Assert.Contains("popup Não foi possível", output, StringComparison.Ordinal);
        Assert.Contains("mutex False", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("1", true)] // reinício antes de a CLI registrar a retomada: aplica de novo
    [InlineData("3", false)] // no máximo três vezes
    [InlineData("\0\0", true)] // arquivo cortado por queda de energia: não trava a tarefa
    [InlineData("x", true)]
    public void AnInterruptedApplyContinuesAtTheNextLogonWithoutLooping(string attempts, bool applies)
    {
        using var machine = new FakeMachine(administrator: true, installed: true);
        machine.AddProfile();
        File.WriteAllText(machine.Attempts, attempts);

        var output = machine.Run("Apply", refused: false, $@"Local\WinProvision.Test.{Guid.NewGuid():N}");

        Assert.Equal(applies, machine.Log.Contains("aplicado collection apply", StringComparison.Ordinal));
        Assert.Contains("unregister -TaskName WinProvision First Run Apply", output, StringComparison.Ordinal);
        Assert.False(File.Exists(machine.Attempts));
    }

    [Theory]
    [InlineData(true, false)] // a tarefa não começa (outra conta no UAC, Agendador recusando)
    [InlineData(false, true)] // conta comum
    public void WithoutTheTaskTheApplyRunsWithinTheFirstLogon(bool administrator, bool taskStarts)
    {
        using var machine = new FakeMachine(administrator, installed: true);
        machine.AddProfile();

        var output = machine.Run("FirstLogon", refused: false, $@"Local\WinProvision.Test.{Guid.NewGuid():N}", taskStarts);

        Assert.Contains("aplicado collection apply", machine.Log, StringComparison.Ordinal);
        Assert.Contains("start -TaskName WinProvision Open App", output, StringComparison.Ordinal);
        Assert.False(File.Exists(machine.Attempts));
        // Uma tarefa só atrasada é encerrada antes de a aplicação rodar aqui.
        Assert.InRange(output.IndexOf("stop -TaskName WinProvision First Run Apply", StringComparison.Ordinal),
            0, output.IndexOf("start -TaskName WinProvision Open App", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("SetupComplete", true)]
    [InlineData("Cleanup", false)]
    public void TheNetworkQuestionIsTurnedOffOnlyBeforeTheDesktop(string phase, bool off)
    {
        using var machine = new FakeMachine(administrator: true, installed: true);

        machine.Run(phase, refused: false, $@"Local\WinProvision.Test.{Guid.NewGuid():N}");

        Assert.Equal(off, machine.NetworkPromptOff);
    }

    /// <summary>O script de verdade, com as pastas, a conta, a janela de aviso e o UAC trocados por dublês.</summary>
    private sealed class FakeMachine : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("winprovision-await-");
        private readonly bool _administrator;
        private readonly string _exe;

        private readonly string _marker = $@"Software\WinProvisionTest-{Guid.NewGuid():N}";

        public FakeMachine(bool administrator, bool installed)
        {
            _administrator = administrator;
            _exe = Path.Combine(_root.FullName, "winprovision.cmd");
            if (installed)
                File.WriteAllText(_exe, "@echo aplicado %*\r\n@exit /b 0\r\n");
            Directory.CreateDirectory(Path.GetDirectoryName(Trigger)!);
            File.WriteAllText(Trigger, "");
        }

        public string Trigger => Path.Combine(_root.FullName, @"Microsoft\Windows\Start Menu\Programs\StartUp", WinPeFirstRunHooks.AwaitAdministratorName);

        public string Pending => Path.Combine(_root.FullName, ProvisioningMediaLayout.FirstRunPendingName);

        public string StartMarker => Path.Combine(_root.FullName, WinPeFirstRunHooks.StartMarkerFileName);

        /// <summary>O valor na conta (numa chave de teste) e o marcador de que a mídia o criou.</summary>
        public void MarkStartSetting()
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(_marker + "-start");
            key.SetValue(WinPeFirstRunHooks.StartShownValue, 1);
            File.WriteAllText(StartMarker, "");
        }

        public bool UserStartSetting
        {
            get
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(_marker + "-start");
                return key?.GetValue(WinPeFirstRunHooks.StartShownValue) is not null;
            }
        }

        /// <summary>Um MSI que falha: o msiexec é trocado por um dublê.</summary>
        public void AddInstaller()
        {
            var app = Directory.CreateDirectory(Path.Combine(_root.FullName, "WinProvision", "App"));
            File.WriteAllText(Path.Combine(app.FullName, "WinProvision.Store-2.0.0-x64.msi"), "");
        }

        public string Log => File.ReadAllText(Path.Combine(_root.FullName, "WinProvision", "Logs", "first-run.log"));

        public string Attempts => Path.Combine(_root.FullName, WinPeFirstRunHooks.ApplyAttemptsFileName);

        /// <summary>A CLI recusa como numa conta comum.</summary>
        public void RefuseApply() => File.WriteAllText(_exe, "@echo recusado\r\n@exit /b 5\r\n");

        public void AddProfile()
        {
            var app = Directory.CreateDirectory(Path.Combine(_root.FullName, "WinProvision", "App"));
            File.WriteAllText(Path.Combine(app.FullName, "profile.json"), "{}");
        }

        /// <summary>Se a chave que cala a pergunta de rede foi criada (numa chave de teste do usuário).</summary>
        public bool NetworkPromptOff
        {
            get
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(_marker + @"-net\NetworkPromptOff");
                return key is not null;
            }
        }

        public string UserLog => Path.Combine(_root.FullName, "Local", "WinProvision", "Logs", "first-run.log");

        public string Run(string phase, bool refused, string mutex, bool taskStarts = true, string shell = "explorer",
            string failingReg = "")
        {
            var script = WinPeFirstRunHooks.BuildScript()
                .Replace("$env:SystemRoot", _root.FullName, StringComparison.Ordinal)
                .Replace("$env:SystemDrive", _root.FullName, StringComparison.Ordinal)
                .Replace("$env:ProgramData", _root.FullName, StringComparison.Ordinal)
                .Replace("$env:LOCALAPPDATA", Path.Combine(_root.FullName, "Local"), StringComparison.Ordinal)
                .Replace("Join-Path \"$env:ProgramFiles\\WinProvision Store\" 'winprovision.exe'", $"'{_exe}'", StringComparison.Ordinal)
                .Replace($@"HKCU:\{WinPeFirstRunHooks.StartShownKey}", $@"HKCU:\{_marker}-start", StringComparison.Ordinal)
                .Replace(ProvisioningMediaLayout.FirstRunRunningName, mutex, StringComparison.Ordinal)
                .Replace(WinPeFirstRunHooks.LogonMarkerKey, _marker, StringComparison.Ordinal)
                .Replace(WinPeFirstRunHooks.NetworkPromptOffKey, $@"HKCU:\{_marker}-net\NetworkPromptOff", StringComparison.Ordinal)
                .Replace("[bool]([Security.Principal.WindowsIdentity]::GetCurrent().Claims | Where-Object Value -eq 'S-1-5-32-544')",
                    _administrator ? "$true" : "$false", StringComparison.Ordinal);
            var file = Path.Combine(_root.FullName, "script.ps1");
            File.WriteAllText(file, script, new UTF8Encoding(true));
            var test = Path.Combine(_root.FullName, "test.ps1");
            File.WriteAllText(test, $$"""
                function New-Object {
                    if ($args -contains '-ComObject') {
                        $shell = [pscustomobject]@{};
                        $shell | Add-Member -MemberType ScriptMethod -Name Popup -Value {
                            $held = $null;
                            [Console]::WriteLine("popup $($args[0])");
                            [Console]::WriteLine("mutex $([Threading.Mutex]::TryOpenExisting('{{mutex}}', [ref]$held))");
                            1
                        };
                        return $shell
                    }
                    Microsoft.PowerShell.Utility\New-Object @args
                }
                function Start-Process {
                    if ($args -contains 'msiexec.exe') { return [pscustomobject]@{ ExitCode = 1603 } }
                    if ("$args" -like '*-Phase Message*') { [Console]::WriteLine("message $args"); return }
                    if ("$args" -like '*-Phase RestoreStart*') { [Console]::WriteLine("restore $args"); return }
                    [Console]::WriteLine("runas $args");
                    if ('{{refused}}' -eq 'True') { throw 'canceled by the user' }
                }
                # Never the real reg.exe: these tests must not load or change any hive.
                function reg.exe {
                    [Console]::WriteLine("reg $args");
                    $global:LASTEXITCODE = if ($args[0] -eq '{{failingReg}}') { 1 } else { 0 }
                }
                function Start-Sleep($Seconds) { [Console]::WriteLine("slept $Seconds") }
                function Register-ScheduledTask { [Console]::WriteLine("register $args") }
                function New-ScheduledTaskAction { "action $args" }
                function New-ScheduledTaskTrigger { "trigger $args" }
                function New-ScheduledTaskPrincipal { "principal $args" }
                function New-ScheduledTaskSettingsSet { "settings $args" }
                function Stop-ScheduledTask { [Console]::WriteLine("stop $args") }
                # The real task starts in another process and counts itself first.
                function Start-ScheduledTask {
                    [Console]::WriteLine("start $args");
                    if ('{{taskStarts}}' -eq 'True' -and "$args" -like '*First Run Apply*') { Set-Content -LiteralPath '{{Attempts}}' -Value 0 }
                }
                function Unregister-ScheduledTask { [Console]::WriteLine("unregister $args") }
                function Get-Process {
                    $session = [Diagnostics.Process]::GetCurrentProcess().SessionId;
                    '{{shell}}' -split ',' | Where-Object { $_ } | ForEach-Object { [pscustomobject]@{ ProcessName = $_; SessionId = $session } }
                }
                [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false;
                & '{{file}}' -Phase {{phase}};
                """, new UTF8Encoding(true));
            return RunPowerShell("-ExecutionPolicy", "Bypass", "-File", test);
        }

        public void Dispose()
        {
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(_marker, throwOnMissingSubKey: false);
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(_marker + "-start", throwOnMissingSubKey: false);
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(_marker + "-net", throwOnMissingSubKey: false);
            _root.Delete(recursive: true);
        }
    }

    [Fact]
    public void LockRetriesOnlyWhileTheOtherTriggerHoldsIt()
    {
        var folder = Directory.CreateTempSubdirectory("winprovision-lock-");
        try
        {
            var script = Path.Combine(folder.FullName, "script.ps1");
            File.WriteAllText(script, WinPeFirstRunHooks.BuildScript(), new UTF8Encoding(true));
            var held = Path.Combine(folder.FullName, "held.lock");
            using var other = new FileStream(held, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
            // Só a função da trava é carregada do script; uma pasta no lugar do arquivo dá acesso negado.
            var test = Path.Combine(folder.FullName, "test.ps1");
            File.WriteAllText(test, $$"""
                $ast = [System.Management.Automation.Language.Parser]::ParseFile('{{script}}', [ref]$null, [ref]$null);
                $ast.FindAll({ $args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $args[0].Name -eq 'Open-FirstRunLock' }, $true) |
                    ForEach-Object { Invoke-Expression $_.Extent.Text };
                function Write-FirstRunLog($Text) { }
                $script:slept = 0;
                function Start-Sleep { $script:slept++ }
                $denied = Open-FirstRunLock '{{folder.FullName}}';
                "denied=$($null -eq $denied) slept=$script:slept";
                $busy = Open-FirstRunLock '{{held}}' 3;
                "busy=$($null -eq $busy) slept=$script:slept";
                """, new UTF8Encoding(true));

            var output = RunPowerShell("-ExecutionPolicy", "Bypass", "-File", test);

            Assert.Contains("denied=True slept=0", output, StringComparison.Ordinal);
            Assert.Contains("busy=True slept=3", output, StringComparison.Ordinal);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static string RunPowerShell(params string[] arguments)
    {
        var start = new ProcessStartInfo("powershell.exe")
        {
            RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8,
            UseShellExecute = false,
        };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive" }.Concat(arguments))
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(TimeSpan.FromSeconds(60)))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("o PowerShell não terminou.");
        }

        return output.Result;
    }

    private static string FirstLogonScripts(string answerXml) => string.Join('\n', XDocument.Parse(answerXml)
        .Descendants()
        .Where(e => e.Name.LocalName == "File" && ((string?)e.Attribute("path"))?.EndsWith(".ps1", StringComparison.Ordinal) == true)
        .Select(e => e.Value));

    private static void AssertParses(string script)
    {
        var path = Path.Combine(Path.GetTempPath(), $"winprovision-firstrun-{Guid.NewGuid():N}.ps1");
        File.WriteAllText(path, script, new UTF8Encoding(true));
        try
        {
            var command = $"$e = $null; $null = [System.Management.Automation.Language.Parser]::ParseFile('{path}', [ref]$null, [ref]$e); $e | ForEach-Object Message";
            var start = new ProcessStartInfo("powershell.exe") { RedirectStandardOutput = true, UseShellExecute = false };
            foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-Command", command })
                start.ArgumentList.Add(argument);
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            Assert.Equal(0, process.ExitCode);
            Assert.Equal(string.Empty, output.Trim());
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static WinPePartitionPlannerTests.FakePartitionFileSystem MediaWithApp()
    {
        var fs = new WinPePartitionPlannerTests.FakePartitionFileSystem();
        fs.CreateDirectory(@"M:\WinProvision\App");
        return fs;
    }

    private static async Task<OperationResult<WinPePostApplyResult>> ApplyAsync(
        WinPePartitionPlannerTests.FakePartitionFileSystem fs, int robocopyExitCode,
        List<ProcessRunOptions>? calls = null, int icaclsExitCode = 0, int regQueryExitCode = 1)
    {
        var runner = new Runner(options =>
        {
            calls?.Add(options);
            var exit = options.FileName.EndsWith("robocopy.exe", StringComparison.OrdinalIgnoreCase) ? robocopyExitCode
                : options.FileName.EndsWith("icacls.exe", StringComparison.OrdinalIgnoreCase) ? icaclsExitCode
                : options.FileName.EndsWith("reg.exe", StringComparison.OrdinalIgnoreCase) && options.Arguments[0] == "query" ? regQueryExitCode : 0;
            return new ProcessRunResult(exit, "", "", false);
        });
        var disk = new WinPeDiskInfo(
            0, "NVMe", "SER-0", 256L * WinPeDiskSelector.BytesPerGiB, WinPeStorageBusType.Nvme, false, false, true, false, false,
            WinPeDiskPartitionStyle.Gpt, 3, ["S:\\", "W:\\"]);
        var service = new WinPePostApplyService(runner, fs, TimeProvider.System, @"X:\Windows\System32");
        return await service.ApplyAsync(new WinPePostApplyRequest(
            Config: new WinPeAutonomousConfig
            {
                Disk = new WinPeDiskConfig { Recovery = WinPeRecoveryMode.None },
                AnswerFile = new WinPeAnswerFileConfig { Mode = WinPeAnswerFileMode.None },
            },
            DiskPlan: new WinPeDiskSelectionPlan(disk, [disk], [], [], [], WinPePartitionLayout.Gpt, [WinPeDiskIdentity.FromDisk(disk)]),
            PostPartitionSnapshot: new WinPeDiskProbeSnapshot(WinPeFirmwareType.Uefi, null, [disk], []),
            MediaRoot: @"M:\",
            AnswerFilePath: null));
    }

    private sealed class Runner(Func<ProcessRunOptions, ProcessRunResult> handler) : IProcessRunner
    {
        public Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default) =>
            Task.FromResult(handler(options));
    }
}
