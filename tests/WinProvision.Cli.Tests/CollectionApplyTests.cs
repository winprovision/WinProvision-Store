using System.Diagnostics;
using Microsoft.Win32;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using WinProvision.Cli.Commands;
using WinProvision.Cli.Output;
using WinProvision.Cli.Runtime;
using WinProvision.Contracts.Operations;
using WinProvision.Extensions.OfflinePackage;
using WinProvision.Contracts.Packages;
using WinProvision.Contracts.Providers;
using WinProvision.Contracts.Provisioning;
using WinProvision.Core.Elevation;
using WinProvision.Core.Ipc;
using WinProvision.Core.Process;
using WinProvision.Core.Storage;
using WinProvision.Core.Tools;
using WinProvision.Engine.Base.Bundles;
using WinProvision.Orchestration;
using WinProvision.Platform.InstallOptions;
using WinProvision.Providers.Provisioning.Profile;
using Xunit;

namespace WinProvision.Cli.Tests;

public sealed class CollectionApplyTests : IDisposable
{
    private readonly string _tempDir = Directory.CreateTempSubdirectory("wp-collection-apply-").FullName;

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public async Task MissingOrEmptyFolderReturnsUsageError()
    {
        var missing = Path.Combine(_tempDir, "nao-existe");
        var empty = Path.Combine(_tempDir, "vazia");
        Directory.CreateDirectory(empty);

        var harness = Build(new FakeProvider("winget", [], []), new FakeEngines(healthy: true));

        Assert.Equal(ExitCodes.Usage, await harness.Runner.RunAsync(["collection", "apply", missing, "--json"]));
        Assert.Equal(ExitCodes.Usage, await harness.Runner.RunAsync(["collection", "apply", empty, "--json"]));
    }

    [Fact]
    public async Task OnlineCollectionPreparesMissingManagerSkipsInstalledContinuesAfterFailureAndWritesResultJson()
    {
        var folder = Path.Combine(_tempDir, "App");
        Directory.CreateDirectory(folder);
        var bundlePath = Path.Combine(folder, ProvisioningMediaLayout.OnlineCollectionFileName);
        var resultPath = Path.Combine(_tempDir, "result.json");
        var resumeDir = Path.Combine(_tempDir, "resume");

        using (var stream = File.Create(bundlePath))
        {
            PackageBundleCodec.Write(stream, new PackageBundle([
                new BundleEntry("winget", "App.Already", "Already"),
                new BundleEntry("winget", "App.Fail", "Fail"),
                new BundleEntry("winget", "App.Ok", "Ok"),
            ]), BundleFormat.UniGetUI);
        }

        var provider = new FakeProvider(
            "winget",
            installed: ["App.Already"],
            failIds: ["App.Fail"]);
        var engines = new FakeEngines(healthy: false);
        var processes = new RecordingProcesses();
        var harness = Build(provider, engines, resultPath, resumeDir, processes);

        var code = await harness.Runner.RunAsync(["collection", "apply", folder, "--json"]);

        Assert.Equal(ExitCodes.Failure, code);
        Assert.Equal(["winget"], engines.Provisioned);
        // Duas novas tentativas para o que falha; o item seguinte não é afetado.
        Assert.Equal(["App.Fail", "App.Fail", "App.Fail", "App.Ok"], provider.InstalledAttempts);

        var result = JsonSerializer.Deserialize(await File.ReadAllTextAsync(resultPath), CollectionJsonContext.Default.AppCollectionResult);
        Assert.NotNull(result);
        Assert.Equal(AppCollectionResult.CurrentSchemaVersion, result.SchemaVersion);
        Assert.Equal(3, result.Items.Count);
        Assert.Equal(AppCollectionItemStatus.Skipped, result.Items.Single(i => i.Id == "App.Already").Status);
        Assert.Equal(AppCollectionItemStatus.Failed, result.Items.Single(i => i.Id == "App.Fail").Status);
        Assert.Equal(AppCollectionItemStatus.Installed, result.Items.Single(i => i.Id == "App.Ok").Status);

        // Retomada automática foi registrada antes da primeira instalação e mantida porque houve falha.
        Assert.True(File.Exists(Path.Combine(resumeDir, "resume.ps1")));
        Assert.NotEmpty(processes.Commands);
    }

    private static IEnumerable<string?> GroupsOf(string json) =>
        JsonSerializer.Deserialize(json, CollectionJsonContext.Default.AppCollectionResult)!.Items.Select(item => item.Group);

    [Fact]
    public async Task ResumeIsRegisteredBeforeFirstInstallAndWarnsWhenRegistrationFails()
    {
        var folder = Path.Combine(_tempDir, "App-Before");
        Directory.CreateDirectory(folder);
        var bundlePath = Path.Combine(folder, ProvisioningMediaLayout.OnlineCollectionFileName);
        var resultPath = Path.Combine(_tempDir, "result-before.json");
        var resumeDir = Path.Combine(_tempDir, "resume-before");

        using (var stream = File.Create(bundlePath))
        {
            PackageBundleCodec.Write(stream, new PackageBundle([
                new BundleEntry("winget", "App.First", "First"),
            ]), BundleFormat.UniGetUI);
        }

        var events = new List<string>();
        var processes = new RecordingProcesses(
            onRun: options =>
            {
                // A consulta de internet da primeira execução não é o registro da tarefa.
                if (options.Arguments.Any(a => a.Contains("Test-WinProvisionOnline", StringComparison.Ordinal)))
                    return new ProcessRunResult(0, "", "", TimedOut: false);
                events.Add("register");
                return new ProcessRunResult(5, "", "Acesso negado", TimedOut: false);
            });
        var provider = new FakeProvider(
            "winget",
            installed: [],
            failIds: [],
            onInstall: _ => events.Add("install"));
        var harness = Build(provider, new FakeEngines(healthy: true), resultPath, resumeDir, processes);

        var code = await harness.Runner.RunAsync(["collection", "apply", folder, "--json"]);

        Assert.Equal(ExitCodes.Success, code);
        Assert.Equal(["register", "install", "register"], events);
        Assert.Contains("aviso: falha ao registrar tarefa de retomada", harness.Error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SecondRunResumesOnlyMatchingCollectionFromResumeState()
    {
        var folder = Path.Combine(_tempDir, "App");
        Directory.CreateDirectory(folder);
        var bundlePath = Path.Combine(folder, ProvisioningMediaLayout.OnlineCollectionFileName);
        var resultPath = Path.Combine(_tempDir, "result.json");
        var resumeDir = Path.Combine(_tempDir, "resume");

        using (var stream = File.Create(bundlePath))
        {
            PackageBundleCodec.Write(stream, new PackageBundle([
                new BundleEntry("winget", "App.Done", "Done"),
                new BundleEntry("winget", "App.Retry", "Retry"),
            ]), BundleFormat.UniGetUI);
        }

        // Primeira execução falha em App.Retry e grava resume-state.json na pasta de retomada.
        var firstProvider = new FakeProvider("winget", installed: [], failIds: ["App.Retry"]);
        var firstHarness = Build(firstProvider, new FakeEngines(healthy: true), resultPath, resumeDir, new RecordingProcesses());
        Assert.Equal(ExitCodes.Failure, await firstHarness.Runner.RunAsync(["collection", "apply", folder, "--json"]));
        Assert.True(File.Exists(Path.Combine(resumeDir, "resume-state.json")));

        // Segunda execução com a mesma coleção pula App.Done (estado de retomada) e tenta apenas App.Retry.
        var secondProvider = new FakeProvider("winget", installed: [], failIds: []);
        var secondHarness = Build(secondProvider, new FakeEngines(healthy: true), resultPath, resumeDir, new RecordingProcesses());
        Assert.Equal(ExitCodes.Success, await secondHarness.Runner.RunAsync(["collection", "apply", folder, "--json"]));
        Assert.Equal(["App.Retry"], secondProvider.InstalledAttempts);
        Assert.All(GroupsOf(await File.ReadAllTextAsync(resultPath)), group => Assert.Equal(AppCollectionGroup.Programs, group));

        var updated = JsonSerializer.Deserialize(await File.ReadAllTextAsync(resultPath), CollectionJsonContext.Default.AppCollectionResult);
        Assert.NotNull(updated);
        Assert.Equal(AppCollectionItemStatus.Skipped, updated.Items.Single(i => i.Id == "App.Done").Status);
        Assert.Equal(AppCollectionItemStatus.Installed, updated.Items.Single(i => i.Id == "App.Retry").Status);
        Assert.False(Directory.Exists(resumeDir));

        // Terceira execução após conclusão (sem resume-state.json) reinstala se o app não estiver instalado.
        var thirdProvider = new FakeProvider("winget", installed: [], failIds: []);
        var thirdHarness = Build(thirdProvider, new FakeEngines(healthy: true), resultPath, resumeDir, new RecordingProcesses());
        Assert.Equal(ExitCodes.Success, await thirdHarness.Runner.RunAsync(["collection", "apply", folder, "--json"]));
        Assert.Equal(["App.Done", "App.Retry"], thirdProvider.InstalledAttempts);
    }

    [Fact]
    public async Task DifferentCollectionIgnoresPreviousResumeState()
    {
        var folder = Path.Combine(_tempDir, "App-Diff");
        Directory.CreateDirectory(folder);
        var bundlePath = Path.Combine(folder, ProvisioningMediaLayout.OnlineCollectionFileName);
        var resultPath = Path.Combine(_tempDir, "result-diff.json");
        var resumeDir = Path.Combine(_tempDir, "resume-diff");

        using (var stream = File.Create(bundlePath))
        {
            PackageBundleCodec.Write(stream, new PackageBundle([
                new BundleEntry("winget", "App.One", "One"),
                new BundleEntry("winget", "App.Two", "Two"),
            ]), BundleFormat.UniGetUI);
        }

        // Grava resume-state.json de outra coleção.
        Directory.CreateDirectory(resumeDir);
        var foreignState = new CollectionResumeState
        {
            CollectionHash = "HASH-DE-OUTRA-COLECAO",
            StartedAt = DateTimeOffset.UtcNow.AddMinutes(-5),
            Items = [new AppCollectionResultItem { Provider = "winget", Id = "App.One", Status = AppCollectionItemStatus.Installed }],
        };
        await File.WriteAllTextAsync(
            Path.Combine(resumeDir, "resume-state.json"),
            JsonSerializer.Serialize(foreignState, CollectionJsonContext.Default.CollectionResumeState));

        var provider = new FakeProvider("winget", installed: [], failIds: []);
        var harness = Build(provider, new FakeEngines(healthy: true), resultPath, resumeDir, new RecordingProcesses());
        Assert.Equal(ExitCodes.Success, await harness.Runner.RunAsync(["collection", "apply", folder, "--json"]));
        Assert.Equal(["App.One", "App.Two"], provider.InstalledAttempts);
    }

    /// <summary>A tarefa do primeiro logon pode não existir (conta comum, retomada depois de reinício).</summary>
    [Fact]
    public void RegisteringTheResumeSucceedsWithoutAFirstRunApplyTask()
    {
        var script = """
            function Get-CimClass { }
            function New-CimInstance { }
            function New-ScheduledTaskTrigger { }
            function New-ScheduledTaskAction { }
            function New-ScheduledTaskPrincipal { }
            function New-ScheduledTaskSettingsSet { }
            function Register-ScheduledTask { }
            function Unregister-ScheduledTask { [CmdletBinding()] param($TaskName, [switch]$Confirm) $PSCmdlet.WriteError([Management.Automation.ErrorRecord]::new([Exception]::new('missing'), 'missing', 'ObjectNotFound', $TaskName)) }

            """ + CollectionResumePlanner.BuildRegisterCommand(@"C:\Windows\Setup\Scripts\resume.ps1");
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            CreateNoWindow = true,
            UseShellExecute = false,
        };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script)) })
            start.ArgumentList.Add(argument);

        using var process = Process.Start(start)!;
        process.WaitForExit();

        Assert.Equal(0, process.ExitCode);
    }

    [Fact]
    public void ResumeScriptPreservesOnlineCheckRetriesEventTriggerAndLeastPrivilegeArgs()
    {
        var script = CollectionResumePlanner.BuildResumeScript(
            @"C:\Program Files\WinProvision Store\winprovision.exe",
            @"C:\WinProvision\App",
            allowUnsigned: true,
            @"C:\ProgramData\WinProvision\logs\collection-apply.log");

        Assert.Contains("Test-WinProvisionOnline", script, StringComparison.Ordinal);
        Assert.Contains("Get-NetConnectionProfile", script, StringComparison.Ordinal);
        Assert.Contains("collection apply", script, StringComparison.Ordinal);
        Assert.Contains("--allow-unsigned", script, StringComparison.Ordinal);
        Assert.Contains("$count -ge 3", script, StringComparison.Ordinal);
        Assert.Contains("Unregister-ScheduledTask", script, StringComparison.Ordinal);

        var register = CollectionResumePlanner.BuildRegisterCommand(@"C:\Windows\Setup\Scripts\WinProvisionCollectionResume\resume.ps1");
        Assert.Contains("EventID=10000", register, StringComparison.Ordinal);
        Assert.Contains("New-ScheduledTaskTrigger -AtLogOn", register, StringComparison.Ordinal);
        // Registrada a retomada, a tarefa do primeiro logon sai: ela não reaplica depois de um reinício.
        Assert.InRange(register.IndexOf("Unregister-ScheduledTask -TaskName 'WinProvision First Run Apply'", StringComparison.Ordinal),
            register.IndexOf("Register-ScheduledTask -Force -TaskName 'WinProvision Collection Resume'", StringComparison.Ordinal) + 1, register.Length);

        var leastPrivilegeArgs = CollectionResumePlanner.ArgumentsForLeastPrivilege(@"C:\WinProvision\App\", allowUnsigned: false, @"C:\Temp\child.json");
        Assert.Contains("--relaunched", leastPrivilegeArgs, StringComparison.Ordinal);
        Assert.Contains("--child-result", leastPrivilegeArgs, StringComparison.Ordinal);
        Assert.Contains("collection apply", leastPrivilegeArgs, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnwritableResultJsonWarnsWithoutCrashingCommand()
    {
        var folder = Path.Combine(_tempDir, "App-NoWrite");
        Directory.CreateDirectory(folder);
        var bundlePath = Path.Combine(folder, ProvisioningMediaLayout.OnlineCollectionFileName);
        var badResultPath = Path.Combine(_tempDir, "is-a-directory");
        Directory.CreateDirectory(badResultPath);

        using (var stream = File.Create(bundlePath))
        {
            PackageBundleCodec.Write(stream, new PackageBundle([
                new BundleEntry("winget", "App.Ok", "Ok"),
            ]), BundleFormat.UniGetUI);
        }

        var harness = Build(new FakeProvider("winget", [], []), new FakeEngines(healthy: true), badResultPath, Path.Combine(_tempDir, "resume-nw"), new RecordingProcesses());

        var code = await harness.Runner.RunAsync(["collection", "apply", folder, "--json"]);

        Assert.Equal(ExitCodes.Success, code);
        Assert.Contains("aviso: não foi possível gravar", harness.Error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task OfflineResumeScriptRunsWithoutNetworkCheckInWindowsPowerShell51()
    {
        var resumeDir = Path.Combine(_tempDir, "ps51-resume");
        Directory.CreateDirectory(resumeDir);
        var markerFile = Path.Combine(_tempDir, "fake-exe-args.txt");
        var fakeExe = Path.Combine(_tempDir, "fake-winprovision.cmd");
        var logFile = Path.Combine(_tempDir, "resume.log");
        await File.WriteAllTextAsync(fakeExe, $"@echo %* > \"{markerFile}\"\r\n@exit /b 0\r\n");

        var script = CollectionResumePlanner.BuildResumeScript(
            fakeExe,
            @"C:\Temp\App",
            allowUnsigned: true,
            logFile,
            requiresInternet: false);
        // Evita tocar em tarefas agendadas reais durante o teste.
        script = script.Replace("Unregister-ScheduledTask", "# Unregister-ScheduledTask", StringComparison.Ordinal);
        Assert.DoesNotContain("Test-WinProvisionOnline", script, StringComparison.Ordinal);

        var scriptPath = Path.Combine(resumeDir, "resume.ps1");
        await File.WriteAllTextAsync(scriptPath, script);

        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{scriptPath}\"",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        using var process = System.Diagnostics.Process.Start(psi)!;
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            Assert.Fail("powershell.exe 5.1 travou executando resume.ps1 offline.");
        }

        _ = await stdoutTask;
        _ = await stderrTask;

        Assert.True(File.Exists(markerFile), "O executável falso deveria ter sido chamado pelo resume.ps1.");
        var args = await File.ReadAllTextAsync(markerFile);
        Assert.Contains("collection apply", args, StringComparison.Ordinal);
        Assert.Contains("--allow-unsigned", args, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WaitForChildResultWaitsForIncrementalWritesAndMarksMissingItemsFailed()
    {
        var childResultPath = Path.Combine(_tempDir, "incremental-child.json");
        var polls = 0;

        var expected = new List<(string Provider, string Id, string Name)>
        {
            ("winget", "App.UserOne", "User One"),
            ("winget", "App.UserTwo", "User Two"),
            ("winget", "App.Missing", "Missing"),
        };

        // O filho grava o arquivo uma única vez, ao terminar, e sem reportar um dos itens.
        async Task<bool> IsAliveAsync(CancellationToken token)
        {
            if (++polls == 3)
            {
                var final = new AppCollectionResult
                {
                    SchemaVersion = AppCollectionResult.CurrentSchemaVersion,
                    StartedAt = DateTimeOffset.UtcNow,
                    FinishedAt = DateTimeOffset.UtcNow,
                    Items =
                    [
                        new AppCollectionResultItem { Provider = "winget", Id = "App.UserOne", Status = AppCollectionItemStatus.Installed },
                        new AppCollectionResultItem { Provider = "winget", Id = "App.UserTwo", Status = AppCollectionItemStatus.Installed },
                    ],
                };
                await File.WriteAllTextAsync(childResultPath, JsonSerializer.Serialize(final, CollectionJsonContext.Default.AppCollectionResult), token);
            }

            return true;
        }

        var (timedOut, items) = await CollectionCommands.WaitForChildResultAsync(
            childResultPath,
            expected,
            IsAliveAsync,
            timeout: TimeSpan.FromSeconds(5),
            pollInterval: TimeSpan.FromMilliseconds(10),
            CancellationToken.None);

        Assert.False(timedOut);
        Assert.Equal(3, items.Count);
        Assert.Equal(AppCollectionItemStatus.Installed, items.Single(i => i.Id == "App.UserOne").Status);
        Assert.Equal(AppCollectionItemStatus.Installed, items.Single(i => i.Id == "App.UserTwo").Status);
        var missing = items.Single(i => i.Id == "App.Missing");
        Assert.Equal(AppCollectionItemStatus.Failed, missing.Status);
        Assert.Contains("não foi reportado", missing.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DelegationFailureNeverFallsBackToElevatedInstallAndEndsTimedOutTask()
    {
        var folder = Path.Combine(_tempDir, "App-Delegate-Fail");
        Directory.CreateDirectory(folder);
        var processes = new RecordingProcesses(
            onRun: options =>
            {
                if (options.Arguments.Contains("/Create"))
                    return new ProcessRunResult(5, "", "Acesso negado", TimedOut: false);
                return new ProcessRunResult(0, "", "", TimedOut: false);
            });

        var harness = Build(new FakeProvider("winget", [], []), new FakeEngines(healthy: true), processes: processes);
        var commands = new CollectionCommands(new CliContext(harness.Services, harness.Output, harness.Error));
        var expected = new List<(string Provider, string Id, string Name)>
        {
            ("winget", "App.UserOne", "User One"),
            ("msstore", "9NBLGGH4NNS1", "Store App"),
        };

        var delegation = await commands.RunUserItemsWithoutElevationAsync(
            folder,
            allowUnsigned: false,
            expected,
            timeout: TimeSpan.FromSeconds(1),
            pollInterval: TimeSpan.FromMilliseconds(10),
            CancellationToken.None);

        Assert.NotNull(delegation.Error);
        Assert.Equal(2, delegation.Items.Count);
        Assert.All(delegation.Items, item =>
        {
            Assert.Equal(AppCollectionItemStatus.Failed, item.Status);
            Assert.Contains("Acesso negado", item.Message, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public async Task DelegationWaitsForChildFileWhateverTheLanguageOfTheTaskScheduler()
    {
        var folder = Path.Combine(_tempDir, "App-Delegate-PtBr");
        Directory.CreateDirectory(folder);
        string? childResultPath = null;
        var queries = 0;
        var processes = new RecordingProcesses(
            onRun: options =>
            {
                if (options.Arguments.Contains("/Create"))
                {
                    var xml = File.ReadAllText(options.Arguments[options.Arguments.ToList().IndexOf("/XML") + 1]);
                    childResultPath = System.Text.RegularExpressions.Regex.Match(
                        xml.Replace("&quot;", "\"", StringComparison.Ordinal), "--child-result \"([^\"]+)\"").Groups[1].Value;
                }

                var isStateQuery = options.Arguments.Contains("/Query")
                    || options.Arguments.Any(a => a.Contains("Get-ScheduledTask", StringComparison.Ordinal));
                if (!isStateQuery)
                    return new ProcessRunResult(0, "", "", TimedOut: false);

                if (++queries == 3)
                {
                    var result = new AppCollectionResult
                    {
                        SchemaVersion = AppCollectionResult.CurrentSchemaVersion,
                        StartedAt = DateTimeOffset.UtcNow,
                        FinishedAt = DateTimeOffset.UtcNow,
                        Items = [new AppCollectionResultItem { Provider = "winget", Id = "App.User", Status = AppCollectionItemStatus.Installed }],
                    };
                    File.WriteAllText(childResultPath!, JsonSerializer.Serialize(result, CollectionJsonContext.Default.AppCollectionResult));
                }

                // O schtasks escreve na página OEM; lido como UTF-8, "Em execução" chega com os acentos corrompidos.
                var output = options.Arguments.Contains("/Query") ? "Status: Em execu\uFFFD\uFFFDo\r\n" : "4\r\n";
                return new ProcessRunResult(0, output, "", TimedOut: false);
            });

        var harness = Build(new FakeProvider("winget", [], []), new FakeEngines(healthy: true), processes: processes);
        var commands = new CollectionCommands(new CliContext(harness.Services, harness.Output, harness.Error));

        var delegation = await commands.RunUserItemsWithoutElevationAsync(
            folder,
            allowUnsigned: false,
            [("winget", "App.User", "User")],
            timeout: TimeSpan.FromSeconds(5),
            pollInterval: TimeSpan.FromMilliseconds(10),
            CancellationToken.None);

        Assert.Null(delegation.Error);
        Assert.Equal(AppCollectionItemStatus.Installed, Assert.Single(delegation.Items).Status);
    }

    [Fact]
    public async Task DelegationTimeoutEndsAndDeletesScheduledTaskBeforeReturning()
    {
        var folder = Path.Combine(_tempDir, "App-Delegate-Timeout");
        Directory.CreateDirectory(folder);
        var commands = new List<string[]>();
        var processes = new RecordingProcesses(
            onRun: options =>
            {
                commands.Add(options.Arguments.ToArray());
                if (options.Arguments.Any(a => a.Contains("Get-ScheduledTask", StringComparison.Ordinal)))
                    return new ProcessRunResult(0, "4\r\n", "", TimedOut: false);
                return new ProcessRunResult(0, "", "", TimedOut: false);
            });

        var harness = Build(new FakeProvider("winget", [], []), new FakeEngines(healthy: true), processes: processes);
        var cmd = new CollectionCommands(new CliContext(harness.Services, harness.Output, harness.Error));
        var expected = new List<(string Provider, string Id, string Name)>
        {
            ("winget", "App.Slow", "Slow App"),
        };

        var delegation = await cmd.RunUserItemsWithoutElevationAsync(
            folder,
            allowUnsigned: false,
            expected,
            timeout: TimeSpan.FromMilliseconds(50),
            pollInterval: TimeSpan.FromMilliseconds(10),
            CancellationToken.None);

        Assert.NotNull(delegation.Error);
        Assert.Contains(commands, args => args.Contains("/End"));
        Assert.Contains(commands, args => args.Contains("/Delete"));
        Assert.Single(delegation.Items);
        Assert.Equal(AppCollectionItemStatus.Failed, delegation.Items[0].Status);
    }

    [Fact]
    public void BundleInstallOptionsMapperAppliesDefaultSecurityPolicyAndPreservesAllowedOptions()
    {
        var entry = new BundleEntry("winget", "Git.Git", "Git", "2.45.0", Source: "winget")
        {
            InstallationOptions = """
                {
                  "Version": "2.46.0",
                  "InstallationScope": "user",
                  "InteractiveInstallation": false,
                  "Force": true,
                  "CustomArguments": "/VERYSILENT",
                  "RunAsAdministrator": false,
                  "SkipHashCheck": true,
                  "PreRelease": true,
                  "Architecture": "x64",
                  "CustomInstallLocation": "C:\\Tools\\Git",
                  "CustomParameters_Install": ["/NORESTART"],
                  "KillBeforeOperation": ["git.exe"],
                  "PreInstallCommand": "calc.exe"
                }
                """,
        };

        var request = BundleInstallOptionsMapper.ToInstallRequest(entry, BundleImportPolicy.Default, out var findings);

        Assert.Equal("winget", request.Identity.Source);
        Assert.Equal("2.46.0", request.Version);
        Assert.Equal(PackageScope.User, request.Scope);
        Assert.True(request.Silent);
        Assert.True(request.Force);
        Assert.Null(request.CustomArguments);
        Assert.False(request.RunElevated);
        Assert.True(request.SkipHashCheck);
        Assert.True(request.PreRelease);
        Assert.Equal("x64", request.Architecture);
        Assert.Null(request.InstallLocation);
        Assert.NotNull(request.Options);
        Assert.Null(request.Options.InstallParameters);
        Assert.Null(request.Options.KillBeforeOperation);
        Assert.Null(request.Options.PreInstallCommand);
        Assert.Contains(findings, f => f.Removed && f.Label == "Arguments for the installer");
        Assert.Contains(findings, f => f.Removed && f.Label == "Custom installation location");
        Assert.Contains(findings, f => f.Removed && f.Label == "Processes stopped before the operation");
        Assert.Contains(findings, f => f.Removed && f.Label == "Command before installation");
    }

    [Fact]
    public void BundleInstallOptionsMapperKeepsPermittedArgumentsAndCommandsButAlwaysRemovesKillAndLocation()
    {
        var entry = new BundleEntry("winget", "Git.Git", "Git", "2.45.0", Source: "winget")
        {
            InstallationOptions = """
                {
                  "CustomArguments": "/VERYSILENT",
                  "CustomParameters_Install": ["/NORESTART"],
                  "PreInstallCommand": "echo before",
                  "KillBeforeOperation": ["git.exe"],
                  "CustomInstallLocation": "C:\\Tools\\Git"
                }
                """,
        };

        var policy = new BundleImportPolicy(Arguments: true, Commands: true);
        var request = BundleInstallOptionsMapper.ToInstallRequest(entry, policy, out var findings);

        Assert.Equal("/VERYSILENT", request.CustomArguments);
        Assert.NotNull(request.Options);
        Assert.Equal("/NORESTART", request.Options.InstallParameters);
        Assert.Equal("echo before", request.Options.PreInstallCommand);
        Assert.Null(request.Options.KillBeforeOperation);
        Assert.Null(request.InstallLocation);
        Assert.Contains(findings, f => f.KeptByPermission && f.Label == "Arguments for the installer");
        Assert.Contains(findings, f => f.KeptByPermission && f.Label == "Command before installation");
        Assert.Contains(findings, f => f.Removed && f.Label == "Processes stopped before the operation");
        Assert.Contains(findings, f => f.Removed && f.Label == "Custom installation location");
    }

    [Fact]
    public async Task OnlineCollectionLogsSecurityWarningInStderrAndItemMessage()
    {
        var folder = Path.Combine(_tempDir, "App-Sec-Warn");
        Directory.CreateDirectory(folder);
        var bundlePath = Path.Combine(folder, ProvisioningMediaLayout.OnlineCollectionFileName);
        var resultPath = Path.Combine(_tempDir, "result-sec.json");

        using (var stream = File.Create(bundlePath))
        {
            PackageBundleCodec.Write(stream, new PackageBundle([
                new BundleEntry("winget", "App.Filtered", "Filtered")
                {
                    InstallationOptions = """{"CustomArguments":"/BAD","CustomInstallLocation":"C:\\Bad"}""",
                },
            ]), BundleFormat.UniGetUI);
        }

        var harness = Build(new FakeProvider("winget", [], []), new FakeEngines(healthy: true), resultPath, Path.Combine(_tempDir, "resume-sec"));
        var code = await harness.Runner.RunAsync(["collection", "apply", folder, "--json"]);

        Assert.Equal(ExitCodes.Success, code);
        Assert.Contains("opções removidas pela política de segurança", harness.Error.ToString(), StringComparison.OrdinalIgnoreCase);

        var result = JsonSerializer.Deserialize(await File.ReadAllTextAsync(resultPath), CollectionJsonContext.Default.AppCollectionResult);
        Assert.NotNull(result);
        var item = Assert.Single(result.Items);
        Assert.Contains("opções removidas pela política de segurança", item.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OnlineCollectionScopeClassificationMatchesProvisioningOrchestrator()
    {
        Assert.True(CollectionCommands.IsUserScopedOnlineEntry(new BundleEntry("msstore", "9NBLGGH4NNS1", "Store App")));
        Assert.True(CollectionCommands.IsUserScopedOnlineEntry(new BundleEntry("winget", "App.User", "User")
        {
            InstallationOptions = """{"InstallationScope":"user"}""",
        }));
        Assert.False(CollectionCommands.IsUserScopedOnlineEntry(new BundleEntry("winget", "App.Default", "Default")));
        Assert.False(CollectionCommands.IsUserScopedOnlineEntry(new BundleEntry("winget", "App.Machine", "Machine")
        {
            InstallationOptions = """{"InstallationScope":"machine"}""",
        }));
        Assert.False(CollectionCommands.IsUserScopedOnlineEntry(new BundleEntry("chocolatey", "git", "Git")));
    }

    [Fact]
    public async Task RelaunchedChildProcessesOnlyUserScopedOnlineEntriesWithoutProvisioningManagers()
    {
        var folder = Path.Combine(_tempDir, "App-Online-Child");
        Directory.CreateDirectory(folder);
        var bundlePath = Path.Combine(folder, ProvisioningMediaLayout.OnlineCollectionFileName);
        var childResultPath = Path.Combine(_tempDir, "online-child-result.json");

        using (var stream = File.Create(bundlePath))
        {
            PackageBundleCodec.Write(stream, new PackageBundle([
                new BundleEntry("winget", "App.UserOne", "User One") { InstallationOptions = """{"InstallationScope":"user"}""" },
                new BundleEntry("msstore", "9NBLGGH4NNS1", "Store App"),
                new BundleEntry("winget", "App.Machine", "Machine"),
            ]), BundleFormat.UniGetUI);
        }

        var fileExistedDuringInstall = false;
        var winget = new FakeProvider("winget", [], [], onInstall: _ => fileExistedDuringInstall |= File.Exists(childResultPath));
        var store = new FakeProvider("msstore", [], [], onInstall: _ => fileExistedDuringInstall |= File.Exists(childResultPath));
        var registry = new ProviderRegistry();
        registry.Register("winget", () => winget);
        registry.Register("msstore", () => store);
        var engines = new FakeEngines(healthy: false);
        var services = new CliServices(
            registry,
            new MultiProviderOrchestrator(registry),
            engines,
            Provisioning: null,
            new FakeEnvironment(),
            _tempDir,
            new FakeTools(),
            _tempDir,
            @"C:\Program Files\WinProvision Store\winprovision.exe")
        {
            AppResultPath = Path.Combine(_tempDir, "unused.json"),
            CollectionResumeDirectory = Path.Combine(_tempDir, "resume-online-child"),
            Processes = new RecordingProcesses(),
        };
        var runner = new CliRunner(services, new StringWriter(), new StringWriter());

        var code = await runner.RunAsync(["collection", "apply", folder, "--yes", "--relaunched", "--child-result", childResultPath, "--json"]);

        Assert.Equal(ExitCodes.Success, code);
        Assert.Empty(engines.Provisioned);
        Assert.Equal(["App.UserOne"], winget.InstalledAttempts);
        Assert.Equal(["9NBLGGH4NNS1"], store.InstalledAttempts);
        Assert.False(fileExistedDuringInstall, "O filho não deve gravar --child-result antes de terminar todos os itens.");

        var result = JsonSerializer.Deserialize(await File.ReadAllTextAsync(childResultPath), CollectionJsonContext.Default.AppCollectionResult);
        Assert.NotNull(result);
        Assert.Equal(2, result.Items.Count);
        Assert.Contains(result.Items, i => i.Id == "App.UserOne" && i.Status == AppCollectionItemStatus.Installed);
        Assert.Contains(result.Items, i => i.Id == "9NBLGGH4NNS1" && i.Status == AppCollectionItemStatus.Installed);
    }

    [Fact]
    public async Task ElevatedParentDelegatesPendingUserEntriesAndPreparesAllManagers()
    {
        var folder = Path.Combine(_tempDir, "App-Online-Parent");
        Directory.CreateDirectory(folder);
        var bundlePath = Path.Combine(folder, ProvisioningMediaLayout.OnlineCollectionFileName);

        using (var stream = File.Create(bundlePath))
        {
            PackageBundleCodec.Write(stream, new PackageBundle([
                new BundleEntry("winget", "App.Default", "Default"),
                new BundleEntry("winget", "App.User", "User") { InstallationOptions = """{"InstallationScope":"user"}""" },
                new BundleEntry("msstore", "9NBLGGH4NNS1", "Store App"),
            ]), BundleFormat.UniGetUI);
        }

        var winget = new FakeProvider("winget", [], []);
        var store = new FakeProvider("msstore", [], []);
        var registry = new ProviderRegistry();
        registry.Register("winget", () => winget);
        registry.Register("msstore", () => store);
        var engines = new FakeEngines(healthy: false);
        var processes = new RecordingProcesses(onRun: options =>
        {
            if (options.Arguments.Contains("/Create"))
                return new ProcessRunResult(5, "", "Simulação sem tarefa", TimedOut: false);
            return new ProcessRunResult(0, "", "", TimedOut: false);
        });
        var services = new CliServices(
            registry,
            new MultiProviderOrchestrator(registry),
            engines,
            Provisioning: null,
            new FakeEnvironment(),
            _tempDir,
            new FakeTools(),
            _tempDir,
            @"C:\Program Files\WinProvision Store\winprovision.exe")
        {
            AppResultPath = Path.Combine(_tempDir, "parent-result.json"),
            CollectionResumeDirectory = Path.Combine(_tempDir, "resume-parent"),
            Processes = processes,
        };
        var stderr = new StringWriter();
        var cmd = new CollectionCommands(new CliContext(services, new StringWriter(), stderr));
        var recorded = new List<(string Provider, string Id, string Status)>();

        await cmd.ApplyOnlineAsync(
            folder,
            bundlePath,
            allowUnsigned: false,
            relaunched: false,
            isPrivileged: true,
            alreadyDone: new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            record: (provider, id, _, status, _, _) => recorded.Add((provider, id, status)),
            cli: WinProvision.Cli.Parsing.CliParser.Parse(["collection", "apply", folder, "--json"]),
            CancellationToken.None);

        // Todos os provedores são preparados no pai.
        Assert.Equal(["winget", "msstore"], engines.Provisioned);
        // Apenas o item sem escopo (elevado) é instalado pelo processo pai; os de usuário nunca caem para elevação.
        Assert.Equal(["App.Default"], winget.InstalledAttempts);
        Assert.Empty(store.InstalledAttempts);
        Assert.Contains(recorded, r => r.Id == "App.User" && r.Status == AppCollectionItemStatus.Failed);
        Assert.Contains(recorded, r => r.Id == "9NBLGGH4NNS1" && r.Status == AppCollectionItemStatus.Failed);
        Assert.Contains(recorded, r => r.Id == "App.Default" && r.Status == AppCollectionItemStatus.Installed);
        Assert.Contains("não foram instalados com elevação", stderr.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ElevatedParentInstallsMachineDependenciesBeforeDelegatingUserEntries()
    {
        var folder = Path.Combine(_tempDir, "App-Online-Deps");
        Directory.CreateDirectory(folder);
        var bundlePath = Path.Combine(folder, ProvisioningMediaLayout.OnlineCollectionFileName);
        using (var stream = File.Create(bundlePath))
        {
            PackageBundleCodec.Write(stream, new PackageBundle([
                new BundleEntry("winget", "App.User", "User") { InstallationOptions = """{"InstallationScope":"user"}""" },
            ]), BundleFormat.UniGetUI);
        }

        var events = new List<string>();
        var winget = new FakeProvider("winget", ["Lib.Present"], [], onInstall: id => events.Add($"install {id}"),
            dependencies: new Dictionary<string, string[]> { ["App.User"] = ["Lib.Runtime [>= 1.0]", "Lib.Present"] });
        var processes = new RecordingProcesses(onRun: options =>
        {
            if (!options.Arguments.Contains("/Create"))
                return new ProcessRunResult(0, "", "", TimedOut: false);
            events.Add("delegate");
            return new ProcessRunResult(5, "", "Simulação sem tarefa", TimedOut: false);
        });
        var harness = Build(winget, new FakeEngines(healthy: true), processes: processes);
        var cmd = new CollectionCommands(new CliContext(harness.Services, harness.Output, harness.Error));

        await cmd.ApplyOnlineAsync(
            folder,
            bundlePath,
            allowUnsigned: false,
            relaunched: false,
            isPrivileged: true,
            alreadyDone: new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            record: (_, _, _, _, _, _) => { },
            cli: WinProvision.Cli.Parsing.CliParser.Parse(["collection", "apply", folder, "--json"]),
            CancellationToken.None);

        Assert.Equal(["install Lib.Runtime", "delegate"], events);
    }

    [Fact]
    public async Task ProviderExceptionWhileReadingDependenciesDoesNotAbortTheApply()
    {
        var folder = Path.Combine(_tempDir, "App-Broken-Details");
        Directory.CreateDirectory(folder);
        var bundlePath = Path.Combine(folder, ProvisioningMediaLayout.OnlineCollectionFileName);
        using (var stream = File.Create(bundlePath))
        {
            PackageBundleCodec.Write(stream, new PackageBundle([
                new BundleEntry("winget", "App.User", "A") { InstallationOptions = """{"InstallationScope":"user"}""" },
                new BundleEntry("winget", "App.Machine", "B"),
            ]), BundleFormat.UniGetUI);
        }

        var provider = new FakeProvider("winget", [], []) { DetailsThrow = true };
        var harness = Build(provider, new FakeEngines(healthy: true),
            processes: new RecordingProcesses(onRun: options => new ProcessRunResult(options.Arguments.Contains("/Create") ? 5 : 0, "", "", TimedOut: false)));
        var cmd = new CollectionCommands(new CliContext(harness.Services, harness.Output, harness.Error));

        await cmd.ApplyOnlineAsync(folder, bundlePath, allowUnsigned: false, relaunched: false, isPrivileged: true,
            alreadyDone: new HashSet<string>(StringComparer.OrdinalIgnoreCase), record: (_, _, _, _, _, _) => { },
            cli: WinProvision.Cli.Parsing.CliParser.Parse(["collection", "apply", folder, "--json"]), CancellationToken.None);

        Assert.Equal(["App.Machine"], provider.InstalledAttempts);
    }

    [Fact]
    public async Task RelaunchedChildProcessesOnlyWhatTheParentDelegated()
    {
        var folder = Path.Combine(_tempDir, "App");
        Directory.CreateDirectory(folder);
        using (var stream = File.Create(Path.Combine(folder, ProvisioningMediaLayout.OnlineCollectionFileName)))
        {
            const string user = """{"InstallationScope":"user"}""";
            PackageBundleCodec.Write(stream, new PackageBundle([
                new BundleEntry("winget", "App.FailedInParent", "A") { InstallationOptions = user },
                new BundleEntry("winget", "App.Delegated", "B") { InstallationOptions = user },
            ]), BundleFormat.UniGetUI);
        }

        var childResultPath = Path.Combine(_tempDir, "child.json");
        await File.WriteAllLinesAsync(childResultPath + ".items", ["winget|App.Delegated"]);
        var provider = new FakeProvider("winget", [], []);
        var harness = Build(provider, new FakeEngines(healthy: true));

        await harness.Runner.RunAsync(["collection", "apply", folder, "--yes", "--relaunched", "--child-result", childResultPath, "--json"]);

        Assert.Equal(["App.Delegated"], provider.InstalledAttempts);
    }

    [Fact]
    public async Task RelaunchedChildDoesNotRepeatWhatTheParentAlreadyRecorded()
    {
        var folder = Path.Combine(_tempDir, "App-Child-State");
        Directory.CreateDirectory(folder);
        var bundlePath = Path.Combine(folder, ProvisioningMediaLayout.OnlineCollectionFileName);
        var resumeDir = Path.Combine(_tempDir, "resume-child-state");
        var childResultPath = Path.Combine(_tempDir, "child-state-result.json");
        using (var stream = File.Create(bundlePath))
        {
            PackageBundleCodec.Write(stream, new PackageBundle([
                new BundleEntry("winget", "App.Done", "Done") { InstallationOptions = """{"InstallationScope":"user"}""" },
                new BundleEntry("winget", "App.Pending", "Pending") { InstallationOptions = """{"InstallationScope":"user"}""" },
            ]), BundleFormat.UniGetUI);
        }

        // O pai grava o estado da retomada antes de delegar; o filho o lê, sem alterar.
        var first = new FakeProvider("winget", [], ["App.Pending"]);
        var parent = Build(first, new FakeEngines(healthy: true), Path.Combine(_tempDir, "parent.json"), resumeDir, new RecordingProcesses());
        await parent.Runner.RunAsync(["collection", "apply", folder, "--json"]);
        var statePath = Path.Combine(resumeDir, "resume-state.json");
        var stateBefore = await File.ReadAllTextAsync(statePath);

        var child = new FakeProvider("winget", [], []);
        var harness = Build(child, new FakeEngines(healthy: true), Path.Combine(_tempDir, "unused.json"), resumeDir, new RecordingProcesses());
        await harness.Runner.RunAsync(["collection", "apply", folder, "--yes", "--relaunched", "--child-result", childResultPath, "--json"]);

        Assert.Equal(["App.Pending"], child.InstalledAttempts);
        Assert.Equal(stateBefore, await File.ReadAllTextAsync(statePath));
    }

    [Fact]
    public void ChildItemsThatWereNotDelegatedAreNotRepeatedInTheResult()
    {
        var merged = CollectionCommands.ReconcileChildItems(
            [("winget", "App.User", "User")],
            [
                new AppCollectionResultItem { Provider = "msstore", Id = "9NBLGGH4NNS1", Status = AppCollectionItemStatus.Installed },
                new AppCollectionResultItem { Provider = "winget", Id = "App.User", Status = AppCollectionItemStatus.Installed },
            ],
            timedOut: false);

        Assert.Equal("App.User", Assert.Single(merged).Id);
    }

    [Fact]
    public async Task OfflineCollectionAcceptsUnsignedOnlyFromWinGetPackages()
    {
        var folder = Path.Combine(_tempDir, "App-Offline-Hash");
        Directory.CreateDirectory(folder);
        var builder = new OfflinePackageBuilder(async (request, directory, token) =>
        {
            await File.WriteAllTextAsync(Path.Combine(directory, request.PackageId + ".exe"), "instalador", token);
            await File.WriteAllTextAsync(Path.Combine(directory, request.PackageId + ".json"), """{ "version": "1.0" }""", token);
            return OperationResult.Ok();
        });
        await builder.BuildAsync(
            [new OfflineRequest("winget", "Do.WinGet", "Do WinGet"), new OfflineRequest("installer", "Da.Pasta", "Da Pasta")],
            Path.Combine(folder, ProvisioningMediaLayout.OfflineCollectionFileName));
        var files = new FakeFileInstaller();
        var harness = Build(files, new FakeEngines(healthy: true));

        await harness.Runner.RunAsync(["collection", "apply", folder, "--yes", "--json"]);

        Assert.Equal([("0001", true), ("0002", false)], files.Installed);
    }

    [Theory]
    [InlineData(true, null, true)]
    [InlineData(true, "--silent", false)]
    [InlineData(true, "--json", false)]
    [InlineData(false, null, false)]
    public async Task ProgressWindowFollowsTheRunAndTheResumeKeepsSilence(bool interactive, string? option, bool shown)
    {
        var folder = Path.Combine(_tempDir, "App");
        Directory.CreateDirectory(folder);
        using (var stream = File.Create(Path.Combine(folder, ProvisioningMediaLayout.OnlineCollectionFileName)))
        {
            PackageBundleCodec.Write(stream, new PackageBundle([
                new BundleEntry("winget", "App.Fail", "Fail"),
                new BundleEntry("winget", "App.Ok", "Ok"),
            ]), BundleFormat.UniGetUI);
        }

        var messages = new List<CollectionProgressMessage>();
        Task? window = null;
        var resumeDir = Path.Combine(_tempDir, "resume");
        var harness = Build(new FakeProvider("winget", [], ["App.Fail"]), new FakeEngines(healthy: true), resumeDir: resumeDir,
            processes: new RecordingProcesses());
        var runner = new CliRunner(
            harness.Services with
            {
                Environment = new FakeEnvironment(interactive),
                ProgressWindow = pipe =>
                {
                    window = CollectionProgressChannel.ReadAsync(pipe, messages.Add, CancellationToken.None);
                    return true;
                },
            },
            new StringWriter(), new StringWriter());

        await runner.RunAsync(option is null ? ["collection", "apply", folder, "--yes"] : ["collection", "apply", folder, "--yes", option]);

        var script = await File.ReadAllTextAsync(Path.Combine(resumeDir, "resume.ps1"));
        Assert.Equal(option is not null, script.Contains("--yes --silent;", StringComparison.Ordinal));
        Assert.Equal(shown, window is not null);
        if (window is null)
            return;

        await window;
        Assert.Contains(messages, m => m.Kind == CollectionProgressChannel.Working && m.Name == "Ok");
        Assert.Equal(
            [("Fail", AppCollectionItemStatus.Failed), ("Ok", AppCollectionItemStatus.Installed)],
            messages.Where(m => m.Kind == CollectionProgressChannel.Item).Select(m => (m.Name!, m.Status!)));
        Assert.True(messages[^1] is { Kind: CollectionProgressChannel.Done, Resume: true });
    }

    [Fact]
    public async Task ParentReceivesWhatTheChildAlreadyFinished()
    {
        var path = Path.Combine(_tempDir, "child.json");
        string Result(string id) => JsonSerializer.Serialize(new AppCollectionResult
        {
            SchemaVersion = AppCollectionResult.CurrentSchemaVersion,
            Items = [new() { Provider = "winget", Id = id, Status = AppCollectionItemStatus.Installed }],
        }, CollectionJsonContext.Default.AppCollectionResult);
        await File.WriteAllTextAsync(path + ".progress", Result("A.Um"));
        var seen = new List<string>();

        await CollectionCommands.WaitForChildResultAsync(path, [("winget", "A.Um", "Um")],
            async token =>
            {
                await File.WriteAllTextAsync(path, Result("A.Um"), token);
                return true;
            },
            TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(10), CancellationToken.None,
            items => seen.AddRange(items.Select(i => i.Id)));

        Assert.Equal(["A.Um"], seen);
    }

    [Theory]
    [InlineData("2", true)]
    [InlineData("3", false)]
    public async Task TheWindowOnlyPromisesAnotherAttemptWhenThereIsOne(string attempts, bool resume)
    {
        var folder = Path.Combine(_tempDir, "App");
        Directory.CreateDirectory(folder);
        using (var stream = File.Create(Path.Combine(folder, ProvisioningMediaLayout.OnlineCollectionFileName)))
        {
            PackageBundleCodec.Write(stream, new PackageBundle([new BundleEntry("winget", "App.Fail", "Fail")]), BundleFormat.UniGetUI);
        }

        var resumeDir = Path.Combine(_tempDir, "resume");
        Directory.CreateDirectory(resumeDir);
        // As tentativas só contam para a coleção que já rodou.
        var previous = Build(new FakeProvider("winget", [], ["App.Fail"]), new FakeEngines(healthy: true), resumeDir: resumeDir,
            processes: new RecordingProcesses());
        await previous.Runner.RunAsync(["collection", "apply", folder, "--yes", "--json"]);
        await File.WriteAllTextAsync(Path.Combine(resumeDir, "attempts.txt"), attempts + "\r\n");
        var messages = new List<CollectionProgressMessage>();
        Task? window = null;
        var harness = Build(new FakeProvider("winget", [], ["App.Fail"]), new FakeEngines(healthy: true), resumeDir: resumeDir,
            processes: new RecordingProcesses());
        var runner = new CliRunner(
            harness.Services with
            {
                Environment = new FakeEnvironment(interactive: true),
                ProgressWindow = pipe =>
                {
                    window = CollectionProgressChannel.ReadAsync(pipe, messages.Add, CancellationToken.None);
                    return true;
                },
            },
            new StringWriter(), new StringWriter());

        await runner.RunAsync(["collection", "apply", folder, "--yes"]);

        await window!;
        Assert.Equal(resume, messages[^1].Resume);
    }

    [Fact]
    public async Task ResumeWorksAfterTheOriginalFolderIsGone()
    {
        var folder = Path.Combine(_tempDir, "pendrive", "App");
        Directory.CreateDirectory(folder);
        var bundle = Path.Combine(folder, ProvisioningMediaLayout.OnlineCollectionFileName);
        using (var stream = File.Create(bundle))
        {
            PackageBundleCodec.Write(stream, new PackageBundle([new BundleEntry("winget", "App.Ok", "Ok")]), BundleFormat.UniGetUI);
        }

        // Como num DVD.
        File.SetAttributes(bundle, FileAttributes.ReadOnly);
        var resumeDir = Path.Combine(_tempDir, "resume");
        var first = Build(new FakeProvider("winget", [], ["App.Ok"]), new FakeEngines(healthy: true), resumeDir: resumeDir,
            processes: new RecordingProcesses());
        await first.Runner.RunAsync(["collection", "apply", folder, "--yes", "--json"]);
        File.SetAttributes(bundle, FileAttributes.Normal);
        Directory.Delete(folder, recursive: true);

        var local = Path.Combine(resumeDir, "App");
        Assert.Contains($"collection apply '{local}'", await File.ReadAllTextAsync(Path.Combine(resumeDir, "resume.ps1")), StringComparison.Ordinal);
        var second = Build(new FakeProvider("winget", [], []), new FakeEngines(healthy: true), resumeDir: resumeDir,
            processes: new RecordingProcesses());

        Assert.Equal(ExitCodes.Success, await second.Runner.RunAsync(["collection", "apply", local, "--yes", "--json"]));
        Assert.False(Directory.Exists(resumeDir));
    }

    /// <summary>Só vale o que o hipervisor pede e está num CD/DVD: VirtualBox não roda o instalador do VirtIO.</summary>
    [Theory]
    [InlineData("innotek GmbH", "VirtualBoxWindowsAdditions", "VirtualBox Guest Additions")]
    [InlineData("QEMU", "virtio", "VirtIO Guest Tools")]
    [InlineData("VMware, Inc.", "vmware", "VMware Tools")]
    [InlineData("Dell Inc.", "virtio", null)]
    public void GuestToolsFollowTheHypervisor(string manufacturer, string disc, string? expected)
    {
        foreach (var file in new[] { "VBoxWindowsAdditions.exe", "virtio-win-guest-tools.exe", "setup.exe" })
        {
            if (file.StartsWith(disc == "vmware" ? "setup" : disc == "virtio" ? "virtio" : "VBox", StringComparison.Ordinal))
                File.WriteAllText(Path.Combine(_tempDir, file), "");
        }

        var tools = new VmGuestTools(new BiosRegistry(manufacturer), new RecordingProcesses(), () => [_tempDir], _ => "VMware Tools");

        Assert.Equal(expected, tools.Find()?.Name);
    }

    [Fact]
    public async Task GuestToolsAcceptRebootPendingAndReportFailure()
    {
        var installer = new VmGuestTools.Installer("VMware Tools", [(@"D:\setup.exe", ["/s"])]);
        var codes = new Queue<int>([3010, 1603]);
        var processes = new FixedExitProcesses(codes.Dequeue);
        var tools = new VmGuestTools(new BiosRegistry("VMware, Inc."), processes);

        Assert.True((await tools.InstallAsync(installer)).IsSuccess);
        Assert.False((await tools.InstallAsync(installer)).IsSuccess);
    }

    [Fact]
    public async Task ApplyInstallsGuestToolsAndReportsThem()
    {
        var folder = Path.Combine(_tempDir, "App");
        Directory.CreateDirectory(folder);
        using (var stream = File.Create(Path.Combine(folder, ProvisioningMediaLayout.OnlineCollectionFileName)))
            PackageBundleCodec.Write(stream, new PackageBundle([new BundleEntry("winget", "App.Ok", "Ok")]), BundleFormat.UniGetUI);
        File.WriteAllText(Path.Combine(_tempDir, "virtio-win-guest-tools.exe"), "");
        var tools = new VmGuestTools(new BiosRegistry("QEMU"), new FixedExitProcesses(() => 0), () => [_tempDir]);
        var harness = Build(new FakeProvider("winget", [], []), new FakeEngines(healthy: true), guestTools: tools);

        await harness.Runner.RunAsync(["collection", "apply", folder, "--yes", "--json"]);

        Assert.Contains("\"VirtIO Guest Tools\"", harness.Output.ToString(), StringComparison.Ordinal);
    }

    private const string SettingsProfile = """{"schemaVersion":3,"system":{"explorer":{"showFileExtensions":true},"longPaths":true}}""";

    private string SettingsFolder(string name, string profile = SettingsProfile, string? packageId = null)
    {
        var folder = Path.Combine(_tempDir, name);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, ProvisioningMediaLayout.ProfileFileName), profile);
        if (packageId is not null)
        {
            using var stream = File.Create(Path.Combine(folder, ProvisioningMediaLayout.OnlineCollectionFileName));
            PackageBundleCodec.Write(stream, new PackageBundle([new BundleEntry("winget", packageId, packageId)]), BundleFormat.UniGetUI);
        }

        return folder;
    }

    /// <summary>Perfil aplicado só em dublês: o registro em memória e o processo "elevado" que devolve o código dado.</summary>
    private Harness BuildWithSettings(
        FakeProvider provider, Func<int> elevatedExit, List<string> events, string resumeDir, bool refuseElevation = false)
    {
        var harness = Build(provider, new FakeEngines(healthy: true), Path.Combine(_tempDir, "settings-result.json"), resumeDir,
            new RecordingProcesses());
        var elevated = new RecordingProcesses(onRun: options =>
        {
            events.Add(options.Arguments.Contains("-EncodedCommand") ? "newUsers" : "elevated");
            return new ProcessRunResult(elevatedExit(), "", "", TimedOut: false);
        });
        var gate = new ElevationGate(new FakeElevation(refuseElevation), elevated);
        var registry = new MemoryRegistry();
        var desktop = new SilentDesktop();
        var runner = new ProvisioningRunner(
            new ThemeApplier(registry, desktop),
            new TaskbarApplier(registry, desktop, gate, gate),
            new SystemSettingsApplier(registry, gate, gate),
            new WallpaperApplier(registry, desktop),
            new WallpaperLockPolicy(registry),
            new TerminalSettingsApplier(),
            new AdvancedFeaturesApplier(registry, gate, gate),
            new ProvisioningLog(Path.Combine(_tempDir, "provisioning.log"), Path.Combine(_tempDir, "provisioning-2.log")),
            gate: gate,
            newUsers: new NewUsersApplier(gate, gate, Path.Combine(_tempDir, "NewUsers")));
        var services = harness.Services with
        {
            Profiles = new ProfileServices(runner, null!),
            RetryDelay = _ => Task.CompletedTask,
        };
        return new Harness(new CliRunner(services, harness.Output, harness.Error), services, harness.Output, harness.Error);
    }

    private AppCollectionResult SettingsResult() => JsonSerializer.Deserialize(
        File.ReadAllText(Path.Combine(_tempDir, "settings-result.json")), CollectionJsonContext.Default.AppCollectionResult)!;

    [Fact]
    public async Task SettingsRunBeforeProgramsWithRetriesAndTheResumeDoesNotRepeatWhatWasDone()
    {
        var folder = SettingsFolder("App-Settings", packageId: "App.Ok");
        var resumeDir = Path.Combine(_tempDir, "resume-settings");
        var events = new List<string>();
        var provider = new FakeProvider("winget", [], [], onInstall: id => events.Add($"install {id}"));
        var first = BuildWithSettings(provider, () => 1, events, resumeDir);

        Assert.NotEqual(ExitCodes.Success, await first.Runner.RunAsync(["collection", "apply", folder, "--yes", "--json"]));

        // A etapa que falha é tentada três vezes e não impede o programa.
        Assert.Equal(["elevated", "elevated", "elevated", "install App.Ok"], events);
        var items = SettingsResult().Items;
        Assert.Equal(["explorer", "longPaths", "App.Ok"], items.Select(i => i.Id));
        Assert.Equal([AppCollectionGroup.Settings, AppCollectionGroup.Settings, AppCollectionGroup.Programs], items.Select(i => i.Group));
        Assert.Equal(AppCollectionItemStatus.Failed, items[1].Status);

        events.Clear();
        var second = BuildWithSettings(new FakeProvider("winget", [], [], onInstall: id => events.Add($"install {id}")), () => 0,
            events, resumeDir);

        Assert.Equal(ExitCodes.Success, await second.Runner.RunAsync(["collection", "apply", folder, "--yes", "--json"]));

        Assert.Equal(["elevated"], events);
        Assert.Equal([AppCollectionItemStatus.Skipped, AppCollectionItemStatus.Installed, AppCollectionItemStatus.Skipped],
            SettingsResult().Items.Select(i => i.Status));
        Assert.False(Directory.Exists(resumeDir));
    }

    [Fact]
    public async Task ProfileAloneIsAValidFolderAndItsResumeDoesNotWaitForTheInternet()
    {
        var folder = SettingsFolder("App-Only-Profile", """
            {"schemaVersion":3,"appearance":{"lockScreen":{"disableTips":true}},"system":{"longPaths":true}}
            """);
        var resumeDir = Path.Combine(_tempDir, "resume-only-profile");
        var events = new List<string>();
        var harness = BuildWithSettings(new FakeProvider("winget", [], []), () => 1, events, resumeDir);

        await harness.Runner.RunAsync(["collection", "apply", folder, "--yes", "--json"]);

        var script = await File.ReadAllTextAsync(Path.Combine(resumeDir, "resume.ps1"));
        Assert.DoesNotContain("Test-WinProvisionOnline", script, StringComparison.Ordinal);
        Assert.DoesNotContain("--new-users", script, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(resumeDir, "App", ProvisioningMediaLayout.ProfileFileName)));
        Assert.Contains(SettingsResult().Items, i => i.Id == "longPaths");
    }

    [Fact]
    public async Task RefusedElevationIsNotAskedAgain()
    {
        var folder = SettingsFolder("App-Refused");
        var events = new List<string>();
        var harness = BuildWithSettings(new FakeProvider("winget", [], []), () => 0, events, Path.Combine(_tempDir, "resume-refused"),
            refuseElevation: true);

        await harness.Runner.RunAsync(["collection", "apply", folder, "--yes", "--json"]);

        Assert.Empty(events);
        Assert.Equal(AppCollectionItemStatus.Failed, SettingsResult().Items.Single(i => i.Id == "longPaths").Status);
    }

    [Fact]
    public async Task NewUsersOptionAppliesToFutureAccountsAndSurvivesTheResume()
    {
        var folder = SettingsFolder("App-NewUsers", """{"schemaVersion":3,"system":{"explorer":{"showFileExtensions":true}}}""");
        var resumeDir = Path.Combine(_tempDir, "resume-new-users");
        var events = new List<string>();
        var harness = BuildWithSettings(new FakeProvider("winget", [], []), () => 1, events, resumeDir);

        await harness.Runner.RunAsync(["collection", "apply", folder, "--yes", "--new-users", "--json"]);

        Assert.Equal(["newUsers", "newUsers", "newUsers"], events);
        Assert.Contains(SettingsResult().Items, i => i.Id.StartsWith("newUsers:", StringComparison.Ordinal));
        Assert.Contains("--yes --new-users --silent;", await File.ReadAllTextAsync(Path.Combine(resumeDir, "resume.ps1")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ProgressChannelSaysWhichGroupEachStepBelongsTo()
    {
        var folder = SettingsFolder("App-Window", packageId: "App.Ok");
        var messages = new List<CollectionProgressMessage>();
        Task? window = null;
        var harness = BuildWithSettings(new FakeProvider("winget", [], []), () => 0, [], Path.Combine(_tempDir, "resume-window"));
        var runner = new CliRunner(
            harness.Services with
            {
                Environment = new FakeEnvironment(interactive: true),
                ProgressWindow = pipe =>
                {
                    window = CollectionProgressChannel.ReadAsync(pipe, messages.Add, CancellationToken.None);
                    return true;
                },
            },
            new StringWriter(), new StringWriter());

        await runner.RunAsync(["collection", "apply", folder, "--yes"]);
        await window!;

        Assert.Equal(
            [AppCollectionGroup.Settings, AppCollectionGroup.Settings, AppCollectionGroup.Programs],
            messages.Where(m => m.Kind == CollectionProgressChannel.Item).Select(m => m.Group));
        Assert.Contains(messages, m => m.Kind == CollectionProgressChannel.Working && m.Group == AppCollectionGroup.Settings);
    }

    [Fact]
    public async Task SetupScreenGetsThePlanTheRetriesAndTheResultAndTheResumeKeepsIt()
    {
        var folder = SettingsFolder("App-Screen", packageId: "App.Fail");
        var resumeDir = Path.Combine(_tempDir, "resume-screen");
        var messages = new List<CollectionProgressMessage>();
        Task? screen = null;
        var harness = BuildWithSettings(new FakeProvider("winget", [], ["App.Fail"]), () => 0, [], resumeDir);
        var runner = new CliRunner(
            harness.Services with
            {
                Environment = new FakeEnvironment(interactive: true),
                LogDirectory = _tempDir,
                ProgressWindow = _ => throw new InvalidOperationException("a janela pequena não abre no primeiro logon"),
                SetupScreen = pipe =>
                {
                    screen = CollectionProgressChannel.ReadAsync(pipe, messages.Add, CancellationToken.None);
                    return true;
                },
            },
            new StringWriter(), new StringWriter());

        await runner.RunAsync(["collection", "apply", folder, "--yes", "--setup-screen"]);
        await screen!;

        var plan = messages[0];
        Assert.Equal(CollectionProgressChannel.Plan, plan.Kind);
        Assert.Equal(["settings|explorer", "settings|longPaths", "winget|App.Fail"], plan.Items!.Select(i => i.Key));
        Assert.Equal(["collection", "apply", folder, "--yes", "--setup-screen"], plan.Retry!);
        Assert.Equal([2, 3], messages.Where(m => m.Kind == CollectionProgressChannel.Retrying && m.Key == "winget|App.Fail")
            .Select(m => m.Attempt!.Value));
        Assert.True(messages[^1] is { Kind: CollectionProgressChannel.Done, Resume: true });
        Assert.Contains("winget/App.Fail: failed", await File.ReadAllTextAsync(plan.LogPath!), StringComparison.Ordinal);
        Assert.Contains("--yes --setup-screen;", await File.ReadAllTextAsync(Path.Combine(resumeDir, "resume.ps1")), StringComparison.Ordinal);
    }

    /// <summary>"Tentar de novo": a tela já está aberta e a CLI só publica no canal que ela escolheu.</summary>
    [Fact]
    public async Task RetryFromTheScreenPublishesOnItsChannelWithoutOpeningAnother()
    {
        var folder = SettingsFolder("App-Screen-Retry", "{\"schemaVersion\":3}", packageId: "App.Ok");
        var pipe = CollectionProgressChannel.NewPipeName();
        var messages = new List<CollectionProgressMessage>();
        var screen = CollectionProgressChannel.ReadAsync(pipe, messages.Add, CancellationToken.None);
        var harness = Build(new FakeProvider("winget", [], []), new FakeEngines(healthy: true),
            resumeDir: Path.Combine(_tempDir, "resume-screen-retry"));
        var runner = new CliRunner(
            harness.Services with
            {
                Environment = new FakeEnvironment(interactive: true),
                SetupScreen = _ => throw new InvalidOperationException("a tela já está aberta"),
            },
            new StringWriter(), new StringWriter());

        await runner.RunAsync(["collection", "apply", folder, "--yes", "--setup-screen", "--progress-pipe", pipe]);
        await screen;

        Assert.Equal(CollectionProgressChannel.Done, messages[^1].Kind);
    }

    [Fact]
    public async Task SetupScreenShowsTheOfflineCheckBeforeItsItems()
    {
        var folder = Path.Combine(_tempDir, "App-Screen-Zip");
        Directory.CreateDirectory(folder);
        var builder = new OfflinePackageBuilder(async (request, directory, token) =>
        {
            await File.WriteAllTextAsync(Path.Combine(directory, request.PackageId + ".exe"), "instalador", token);
            await File.WriteAllTextAsync(Path.Combine(directory, request.PackageId + ".json"), """{ "version": "1.0" }""", token);
            return OperationResult.Ok();
        });
        await builder.BuildAsync([new OfflineRequest("winget", "Do.WinGet", "Do WinGet")],
            Path.Combine(folder, ProvisioningMediaLayout.OfflineCollectionFileName));
        var messages = new List<CollectionProgressMessage>();
        Task? screen = null;
        var harness = Build(new FakeFileInstaller(), new FakeEngines(healthy: true), resumeDir: Path.Combine(_tempDir, "resume-screen-zip"));
        var runner = new CliRunner(
            harness.Services with
            {
                Environment = new FakeEnvironment(interactive: true),
                LogDirectory = _tempDir,
                SetupScreen = pipe =>
                {
                    screen = CollectionProgressChannel.ReadAsync(pipe, messages.Add, CancellationToken.None);
                    return true;
                },
            },
            new StringWriter(), new StringWriter());

        await runner.RunAsync(["collection", "apply", folder, "--yes", "--setup-screen"]);
        await screen!;

        var check = messages.FindIndex(m => m.Key == CollectionProgressChannel.OfflineCheckKey);
        var items = messages.FindIndex(m => m.Kind == CollectionProgressChannel.Plan && m.Items is { Count: > 0 });
        Assert.InRange(check, 0, items - 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SetupScreenSaysTheAccountIsNotAnAdministrator(bool armingChild)
    {
        var folder = SettingsFolder("App-Screen-Standard-" + armingChild, packageId: "App.User");
        var messages = new List<CollectionProgressMessage>();
        Task? screen = null;
        var harness = Build(new FakeProvider("winget", [], []), new FakeEngines(healthy: true),
            resumeDir: Path.Combine(_tempDir, "resume-screen-standard-" + armingChild), processes: new RecordingProcesses());
        var errors = new StringWriter();
        var runner = new CliRunner(
            harness.Services with
            {
                Environment = new FakeEnvironment(interactive: true),
                IsAdministratorAccount = () => false,
                LogDirectory = _tempDir,
                SetupScreen = pipe =>
                {
                    screen = CollectionProgressChannel.ReadAsync(pipe, messages.Add, CancellationToken.None);
                    return true;
                },
            },
            new StringWriter(), errors);
        string[] wait = armingChild ? ["--wait-for-admin"] : [];

        Assert.Equal(ExitCodes.AccessDenied,
            await runner.RunAsync(["collection", "apply", folder, "--yes", "--setup-screen", .. wait]));

        // O processo elevado que só registra a retomada não abre uma segunda tela.
        Assert.Equal(!armingChild, screen is not null);
        // Só com a entrega confirmada o script do primeiro logon dispensa a caixa de mensagem.
        Assert.Equal(!armingChild, errors.ToString().Contains(ProvisioningMediaLayout.SetupScreenShownMarker, StringComparison.Ordinal));
        if (screen is not null)
        {
            await screen;
            var message = Assert.Single(messages);
            Assert.Equal((CollectionProgressChannel.Administrator, false), (message.Kind, message.Resume));
        }
    }

    [Fact]
    public async Task ResumeCopyTakesTheImagesOfTheProfile()
    {
        var folder = SettingsFolder("App-Images", """
            {"schemaVersion":3,"appearance":{"wallpaper":{"mode":"Single","items":[{"relativePath":"img/fundo.jpg"}]}}}
            """);
        Directory.CreateDirectory(Path.Combine(folder, "img"));
        File.WriteAllText(Path.Combine(folder, "img", "fundo.jpg"), "imagem");
        var resumeDir = Path.Combine(_tempDir, "resume-images");
        var harness = BuildWithSettings(new FakeProvider("winget", [], []), () => 0, [], resumeDir);
        // Sem interface gráfica real: o dublê aceita o papel de parede; a falha abaixo mantém a pasta de retomada.
        File.WriteAllText(Path.Combine(folder, ProvisioningMediaLayout.OnlineCollectionFileName), "isto não é uma coleção");

        await harness.Runner.RunAsync(["collection", "apply", folder, "--yes", "--json"]);

        Assert.Equal("imagem", File.ReadAllText(Path.Combine(resumeDir, "App", "img", "fundo.jpg")));
    }

    [Fact]
    public async Task ExportTakesTheProfileWithOrWithoutACollection()
    {
        var source = SettingsFolder("perfil-origem", """
            {"schemaVersion":3,"appearance":{"lockScreen":{"image":{"relativePath":"img/tela.png"}}}}
            """);
        Directory.CreateDirectory(Path.Combine(source, "img"));
        File.WriteAllText(Path.Combine(source, "img", "tela.png"), "imagem");
        var msi = Path.Combine(_tempDir, "WinProvision.Store-1.0.msi");
        File.WriteAllText(msi, "msi");
        var output = Path.Combine(_tempDir, "midia");
        var harness = Build(new FakeProvider("winget", [], []), new FakeEngines(healthy: true));

        Assert.Equal(ExitCodes.Success,
            await harness.Runner.RunAsync(["collection", "export", output, "--msi", msi, "--profile", source, "--json"]));

        var app = Path.Combine(output, "WinProvision", "App");
        Assert.True(File.Exists(Path.Combine(app, ProvisioningMediaLayout.ProfileFileName)));
        Assert.Equal("imagem", File.ReadAllText(Path.Combine(app, "img", "tela.png")));
        Assert.False(File.Exists(Path.Combine(app, ProvisioningMediaLayout.OnlineCollectionFileName)));

        File.Delete(Path.Combine(source, "img", "tela.png"));
        Assert.Equal(ExitCodes.Usage,
            await harness.Runner.RunAsync(["collection", "export", output, "--msi", msi, "--profile", source, "--json"]));
        Assert.Equal(ExitCodes.Usage,
            await harness.Runner.RunAsync(["collection", "apply", app, "--profile", source, "--json"]));
    }

    private sealed class FakeElevation(bool refuse) : IElevationService
    {
        public Task<OperationResult<ElevatedCommand>> PrepareAsync(
            string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken = default) =>
            Task.FromResult(refuse
                ? OperationResults.Fail<ElevatedCommand>(OperationErrorCode.ElevationRequired, "sem administrador")
                : OperationResults.Ok(new ElevatedCommand(fileName, arguments)));
    }

    private sealed class MemoryRegistry : IRegistryService
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);

        public string? GetString(RegistryHive hive, string subKey, string valueName, RegistryView view = RegistryView.Default) =>
            _values.GetValueOrDefault($"{hive}|{subKey}|{valueName}");

        public void SetString(RegistryHive hive, string subKey, string valueName, string value, RegistryView view = RegistryView.Default) =>
            _values[$"{hive}|{subKey}|{valueName}"] = value;

        public void SetDWord(RegistryHive hive, string subKey, string valueName, int value, RegistryView view = RegistryView.Default) =>
            SetString(hive, subKey, valueName, value.ToString(System.Globalization.CultureInfo.InvariantCulture), view);

        public void DeleteValue(RegistryHive hive, string subKey, string valueName, RegistryView view = RegistryView.Default) =>
            _values.Remove($"{hive}|{subKey}|{valueName}");

        public IReadOnlyList<string> GetSubKeyNames(RegistryHive hive, string subKey, RegistryView view = RegistryView.Default) => [];
    }

    private sealed class SilentDesktop : IDesktopShell
    {
        public OperationResult SetWallpaper(string imagePath) => OperationResult.Ok();
        public OperationResult SetSlideshow(string folder, WallpaperFit fit, TimeSpan interval, bool shuffle) => OperationResult.Ok();
        public void NotifyThemeChanged()
        {
        }

        public void NotifyTaskbarChanged()
        {
        }

        public OperationResult SetTaskbarAutoHide(bool autoHide) => OperationResult.Ok();

        public void RefreshExplorer()
        {
        }
    }

    /// <summary>Com a senha de outro administrador no UAC, os itens por usuário iriam para a conta errada.</summary>
    [Fact]
    public async Task ElevatedWithAnotherAdministratorInstallsNothingAndWaitsForAnAdministratorLogon()
    {
        var folder = SettingsFolder("App-Other-Account", packageId: "App.User");
        var resumeDir = Path.Combine(_tempDir, "resume-other-account");
        var provider = new FakeProvider("winget", [], []);
        var processes = new RecordingProcesses();
        var harness = Build(provider, new FakeEngines(healthy: true), resumeDir: resumeDir, processes: processes);
        var awake = new Awake();
        var runner = new CliRunner(harness.Services with
        {
            Environment = new FakeEnvironment(elevated: true),
            ElevatedAsAnotherUser = () => true,
            KeepAwake = awake.Start,
            LogDirectory = _tempDir,
        }, harness.Output, harness.Error);

        Assert.Equal(ExitCodes.AccessDenied, await runner.RunAsync(["collection", "apply", folder, "--yes", "--json"]));

        Assert.Empty(provider.InstalledAttempts);
        Assert.True(File.Exists(Path.Combine(resumeDir, "resume.ps1")));
        var register = Assert.Single(processes.Commands).Arguments[^1];
        Assert.Contains("-GroupId 'S-1-5-32-544'", register, StringComparison.Ordinal);
        Assert.DoesNotContain("-UserId", register, StringComparison.Ordinal);
        Assert.Contains("próximo logon de um administrador", harness.Error.ToString(), StringComparison.Ordinal);
        Assert.Contains("não é administradora", await File.ReadAllTextAsync(Path.Combine(_tempDir, "collection-apply.log")),
            StringComparison.Ordinal);
        Assert.Equal((1, 0), (awake.Started, awake.Held));
    }

    /// <summary>Processo elevado que nunca pode instalar: a retomada precisa chegar ao limite, e não recomeçar.</summary>
    [Fact]
    public async Task AnElevatedResumeThatCannotInstallKeepsCountingUntilItGivesUp()
    {
        var folder = SettingsFolder("App-Never-Installs", packageId: "App.User");
        var resumeDir = Path.Combine(_tempDir, "resume-never-installs");
        var processes = new RecordingProcesses();
        var harness = Build(new FakeProvider("winget", [], []), new FakeEngines(healthy: true), resumeDir: resumeDir,
            processes: processes);
        var runner = new CliRunner(harness.Services with
        {
            Environment = new FakeEnvironment(elevated: true),
            ElevatedAsAnotherUser = () => true,
            LogDirectory = _tempDir,
        }, harness.Output, harness.Error);
        string[] command = ["collection", "apply", folder, "--yes"];
        await runner.RunAsync(command);
        var attempts = Path.Combine(resumeDir, "attempts.txt");

        // A tarefa conta a tentativa antes de chamar a CLI.
        await File.WriteAllTextAsync(attempts, "2");
        await runner.RunAsync(command);
        Assert.Equal("2", await File.ReadAllTextAsync(attempts));

        // Desistiu: não é registrada de novo.
        await File.WriteAllTextAsync(Path.Combine(resumeDir, "gave-up"), "3");
        var registered = processes.Commands.Count;
        Assert.Equal(ExitCodes.AccessDenied, await runner.RunAsync(command));
        Assert.Equal(registered, processes.Commands.Count);
        Assert.True(File.Exists(Path.Combine(resumeDir, "gave-up")));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task StandardAccountAsksOnceToArmTheResumeAndInstallsNothing(bool refused, bool armed)
    {
        var folder = SettingsFolder($"App-Standard-{refused}", packageId: "App.User");
        var resumeDir = Path.Combine(_tempDir, $"resume-standard-{refused}");
        var provider = new FakeProvider("winget", [], []);
        var processes = new RecordingProcesses(onRun: _ =>
        {
            // O processo elevado registra a retomada, deixa a confirmação e termina com o mesmo código.
            Directory.CreateDirectory(resumeDir);
            File.WriteAllText(Path.Combine(resumeDir, ProvisioningMediaLayout.ResumeArmedFileName), "");
            return new ProcessRunResult(ExitCodes.AccessDenied, "", "", TimedOut: false);
        });
        var harness = Build(provider, new FakeEngines(healthy: true), resumeDir: resumeDir, processes: processes);
        var runner = new CliRunner(harness.Services with
        {
            IsAdministratorAccount = () => false,
            Elevation = new FakeElevation(refused),
            LogDirectory = _tempDir,
        }, harness.Output, harness.Error);

        Assert.Equal(ExitCodes.AccessDenied, await runner.RunAsync(["collection", "apply", folder, "--yes", "--new-users", "--json"]));

        Assert.Empty(provider.InstalledAttempts);
        if (armed)
            {
            var child = Assert.Single(processes.Commands);
            // Com --json a retomada precisa ser silenciosa; a cópia grande não tem tempo máximo.
            Assert.Equal(["collection", "apply", folder, "--yes", "--wait-for-admin", "--new-users", "--silent"], child.Arguments);
            Assert.Null(child.Timeout);
        }
        else
            Assert.Empty(processes.Commands);
        Assert.Contains(armed ? "próximo logon de um administrador" : "rode o collection apply de novo", harness.Error.ToString(),
            StringComparison.Ordinal);
    }

    /// <summary>Confirmação que sobrou de outra vez, ou tarefa que não foi registrada: nada de prometer retomada.</summary>
    [Fact]
    public async Task AResumeThatWasNotRegisteredIsNotAnnounced()
    {
        var folder = SettingsFolder("App-Not-Armed", packageId: "App.User");
        var resumeDir = Directory.CreateDirectory(Path.Combine(_tempDir, "resume-not-armed")).FullName;
        var armed = Path.Combine(resumeDir, ProvisioningMediaLayout.ResumeArmedFileName);
        await File.WriteAllTextAsync(armed, "");
        File.SetLastWriteTimeUtc(armed, DateTime.UtcNow.AddHours(-1));
        var harness = Build(new FakeProvider("winget", [], []), new FakeEngines(healthy: true), resumeDir: resumeDir,
            processes: new RecordingProcesses(onRun: _ => new ProcessRunResult(ExitCodes.AccessDenied, "", "", false)));
        var parent = new CliRunner(harness.Services with
        {
            IsAdministratorAccount = () => false,
            Elevation = new FakeElevation(refuse: false),
            LogDirectory = _tempDir,
        }, harness.Output, harness.Error);

        await parent.RunAsync(["collection", "apply", folder, "--yes"]);

        Assert.DoesNotContain("continua sozinha", harness.Error.ToString(), StringComparison.Ordinal);

        var child = new CliRunner(harness.Services with
        {
            Environment = new FakeEnvironment(elevated: true),
            Processes = new RecordingProcesses(onRun: _ => new ProcessRunResult(1, "", "Acesso negado", false)),
            LogDirectory = _tempDir,
        }, harness.Output, harness.Error);

        await child.RunAsync(["collection", "apply", folder, "--yes", "--wait-for-admin"]);

        Assert.False(File.Exists(armed));
        Assert.DoesNotContain("continua sozinha", harness.Error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheElevatedWaitSchedulesTheAnswerFileCleanupOfTheInstallationMedia()
    {
        var folder = SettingsFolder("App-Cleanup", packageId: "App.User");
        var resumeDir = Path.Combine(_tempDir, "resume-cleanup");
        var script = Path.Combine(_tempDir, ProvisioningMediaLayout.FirstRunScriptName);
        await File.WriteAllTextAsync(script, "#");
        var processes = new RecordingProcesses();
        var harness = Build(new FakeProvider("winget", [], []), new FakeEngines(healthy: true), resumeDir: resumeDir, processes: processes);
        var runner = new CliRunner(harness.Services with
        {
            Environment = new FakeEnvironment(elevated: true),
            FirstRunScriptPath = script,
        }, harness.Output, harness.Error);

        await runner.RunAsync(["collection", "apply", folder, "--yes", "--wait-for-admin", "--json"]);

        var cleanup = processes.Commands[0].Arguments[^1];
        Assert.Contains("WinProvision Answer File Cleanup", cleanup, StringComparison.Ordinal);
        Assert.Contains("-LogonType ServiceAccount", cleanup, StringComparison.Ordinal);
        Assert.Contains($"-File \"{script}\" -Phase Startup", cleanup, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(resumeDir, ProvisioningMediaLayout.ResumeArmedFileName)));
    }

    [Fact]
    public async Task TheResumeScriptIsWrittenWithABom()
    {
        var folder = SettingsFolder("App-Coleção", packageId: "App.Fail");
        var resumeDir = Path.Combine(_tempDir, "retomada-ação");
        var harness = Build(new FakeProvider("winget", [], ["App.Fail"]), new FakeEngines(healthy: true), resumeDir: resumeDir,
            processes: new RecordingProcesses());

        await harness.Runner.RunAsync(["collection", "apply", folder, "--yes", "--json"]);

        var bytes = await File.ReadAllBytesAsync(Path.Combine(resumeDir, "resume.ps1"));
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes.Take(3));
        Assert.Contains("retomada-ação", System.Text.Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task AttemptsBelongToOneCollection(bool anotherCollection, bool waitForAdministrator)
    {
        var name = $"attempts-{anotherCollection}-{waitForAdministrator}";
        var folder = SettingsFolder($"App-{name}", packageId: "App.Fail");
        var resumeDir = Path.Combine(_tempDir, name);
        CliRunner Run() => new(Build(new FakeProvider("winget", [], ["App.Fail", "App.Other"]), new FakeEngines(healthy: true),
            resumeDir: resumeDir, processes: new RecordingProcesses()).Services with
        {
            Environment = new FakeEnvironment(elevated: true),
        }, new StringWriter(), new StringWriter());
        await Run().RunAsync(["collection", "apply", folder, "--yes", "--json", "--relaunched"]);
        await Run().RunAsync(["collection", "apply", folder, "--yes", "--json"]);
        var attempts = Path.Combine(resumeDir, CollectionResumePlanner.AttemptsFileName);
        await File.WriteAllTextAsync(attempts, "2");

        var next = anotherCollection ? SettingsFolder($"App-{name}-b", packageId: "App.Other") : folder;
        string[] wait = waitForAdministrator ? ["--wait-for-admin"] : [];
        await Run().RunAsync(["collection", "apply", next, "--yes", "--json", .. wait]);

        Assert.Equal(!anotherCollection && !waitForAdministrator, File.Exists(attempts));
    }

    [Fact]
    public async Task TheFirstResumeAfterWaitingForAnAdministratorKeepsItsAttemptCounted()
    {
        var folder = SettingsFolder("App-WaitAttempts", packageId: "App.Fail");
        var resumeDir = Path.Combine(_tempDir, "attempts-after-wait");
        CliRunner Run() => new(Build(new FakeProvider("winget", [], ["App.Fail"]), new FakeEngines(healthy: true),
            resumeDir: resumeDir, processes: new RecordingProcesses()).Services with
        {
            Environment = new FakeEnvironment(elevated: true),
        }, new StringWriter(), new StringWriter());
        await Run().RunAsync(["collection", "apply", folder, "--yes", "--json", "--wait-for-admin"]);

        // O script de retomada conta a tentativa e só então chama a CLI com a cópia.
        var attempts = Path.Combine(resumeDir, CollectionResumePlanner.AttemptsFileName);
        await File.WriteAllTextAsync(attempts, "1");
        await Run().RunAsync(["collection", "apply", Path.Combine(resumeDir, "App"), "--yes", "--json"]);

        Assert.Equal("1", (await File.ReadAllTextAsync(attempts)).Trim());
    }

    [Fact]
    public async Task AResumeAlreadyPastTheLimitGivesUpWithoutCallingTheCommand()
    {
        var resumeDir = Directory.CreateDirectory(Path.Combine(_tempDir, "resume-past")).FullName;
        var marker = Path.Combine(_tempDir, "past-marker.txt");
        var fakeExe = Path.Combine(_tempDir, "past-winprovision.cmd");
        await File.WriteAllTextAsync(fakeExe, $"@echo %* > \"{marker}\"\r\n@exit /b 1\r\n");
        await File.WriteAllTextAsync(Path.Combine(resumeDir, CollectionResumePlanner.AttemptsFileName), "3");
        var script = CollectionResumePlanner.BuildResumeScript(
                fakeExe, @"C:\Temp\App", allowUnsigned: false, Path.Combine(_tempDir, "past.log"), requiresInternet: false,
                lockPath: CollectionResumePlanner.LockPath(resumeDir))
            .Replace("Unregister-ScheduledTask", "# Unregister-ScheduledTask", StringComparison.Ordinal);
        var scriptPath = Path.Combine(resumeDir, "resume.ps1");
        await File.WriteAllTextAsync(scriptPath, script, new System.Text.UTF8Encoding(true));

        var start = new System.Diagnostics.ProcessStartInfo(
            Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", scriptPath])
        { UseShellExecute = false, CreateNoWindow = true };
        using var process = System.Diagnostics.Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await process.WaitForExitAsync(timeout.Token);

        Assert.False(File.Exists(marker));
        Assert.True(File.Exists(Path.Combine(resumeDir, CollectionResumePlanner.GaveUpFileName)));
    }

    [Fact]
    public async Task WaitForAdministratorOnlyArmsTheResumeEvenIfTheAccountLooksFine()
    {
        var folder = SettingsFolder("App-Wait", packageId: "App.User");
        var resumeDir = Path.Combine(_tempDir, "resume-wait");
        var provider = new FakeProvider("winget", [], []);
        var harness = Build(provider, new FakeEngines(healthy: true), resumeDir: resumeDir, processes: new RecordingProcesses());
        var runner = new CliRunner(harness.Services with { Environment = new FakeEnvironment(elevated: true) },
            harness.Output, harness.Error);

        Assert.Equal(ExitCodes.AccessDenied, await runner.RunAsync(["collection", "apply", folder, "--yes", "--wait-for-admin", "--json"]));

        Assert.Empty(provider.InstalledAttempts);
        Assert.True(File.Exists(Path.Combine(resumeDir, "resume.ps1")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheComputerStaysAwakeOnlyWhileTheApplyRuns(bool fails)
    {
        var folder = SettingsFolder($"App-Awake-{fails}", packageId: "App.Ok");
        var awake = new Awake();
        var heldDuringInstall = 0;
        var provider = new FakeProvider("winget", [], fails ? ["App.Ok"] : [], onInstall: _ => heldDuringInstall = awake.Held);
        var harness = Build(provider, new FakeEngines(healthy: true), resumeDir: Path.Combine(_tempDir, $"resume-awake-{fails}"));
        var runner = new CliRunner(harness.Services with { KeepAwake = awake.Start }, harness.Output, harness.Error);

        await runner.RunAsync(["collection", "apply", folder, "--yes", "--json"]);

        Assert.Equal((1, 1, 0), (awake.Started, heldDuringInstall, awake.Held));
    }

    private sealed class Awake
    {
        public int Started { get; private set; }
        public int Held { get; private set; }

        public IDisposable Start()
        {
            Started++;
            Held++;
            return new Release(this);
        }

        private sealed class Release(Awake owner) : IDisposable
        {
            public void Dispose() => owner.Held--;
        }
    }

    [Fact]
    public async Task AfterGivingUpTheSameCollectionRunsByHandWithoutArmingTheResumeAgain()
    {
        var folder = SettingsFolder("App-GaveUp", packageId: "App.Fail");
        var resumeDir = Path.Combine(_tempDir, "resume-gave-up");
        var first = Build(new FakeProvider("winget", [], ["App.Fail"]), new FakeEngines(healthy: true), resumeDir: resumeDir,
            processes: new RecordingProcesses());
        await first.Runner.RunAsync(["collection", "apply", folder, "--yes", "--json"]);
        var marker = Path.Combine(resumeDir, CollectionResumePlanner.GaveUpFileName);
        await File.WriteAllTextAsync(marker, "3");

        var processes = new RecordingProcesses();
        var again = new FakeProvider("winget", [], ["App.Fail"]);
        var second = Build(again, new FakeEngines(healthy: true), resumeDir: resumeDir, processes: processes);
        Assert.Equal(ExitCodes.Failure, await second.Runner.RunAsync(["collection", "apply", folder, "--yes", "--json"]));

        Assert.NotEmpty(again.InstalledAttempts);
        Assert.DoesNotContain(processes.Commands, c => c.Arguments[^1].Contains("Register-ScheduledTask", StringComparison.Ordinal));
        Assert.True(File.Exists(marker));

        // Outra coleção é um começo novo.
        var other = SettingsFolder("App-GaveUp-Other", packageId: "App.Other");
        var third = Build(new FakeProvider("winget", [], ["App.Other"]), new FakeEngines(healthy: true), resumeDir: resumeDir,
            processes: processes);
        await third.Runner.RunAsync(["collection", "apply", other, "--yes", "--json"]);

        Assert.Contains(processes.Commands, c => c.Arguments[^1].Contains("Register-ScheduledTask", StringComparison.Ordinal));
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task TheThirdFailedResumeStopsTheTaskAndKeepsTheSummary()
    {
        var resumeDir = Directory.CreateDirectory(Path.Combine(_tempDir, "resume-third")).FullName;
        var fakeExe = Path.Combine(_tempDir, "failing-winprovision.cmd");
        await File.WriteAllTextAsync(fakeExe, "@exit /b 1\r\n");
        var log = Path.Combine(_tempDir, "third.log");
        var state = Path.Combine(resumeDir, "resume-state.json");
        await File.WriteAllTextAsync(state, "{}");
        var script = CollectionResumePlanner.BuildResumeScript(
                fakeExe, @"C:\Temp\App", allowUnsigned: false, log, requiresInternet: false,
                lockPath: CollectionResumePlanner.LockPath(resumeDir))
            // Sem tocar no Agendador de Tarefas: a remoção só é registrada.
            .Replace("Unregister-ScheduledTask -TaskName", "Add-Content -LiteralPath (Join-Path $folder 'unregistered') -Value", StringComparison.Ordinal)
            .Replace(" -Confirm:$false -ErrorAction SilentlyContinue", "", StringComparison.Ordinal);
        var scriptPath = Path.Combine(resumeDir, "resume.ps1");
        await File.WriteAllTextAsync(scriptPath, script, new System.Text.UTF8Encoding(true));
        var unregistered = Path.Combine(resumeDir, "unregistered");

        for (var attempt = 1; attempt <= CollectionResumePlanner.MaxAttempts; attempt++)
        {
            Assert.False(File.Exists(unregistered));
            var start = new System.Diagnostics.ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", scriptPath])
            { UseShellExecute = false, CreateNoWindow = true };
            using var process = System.Diagnostics.Process.Start(start)!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await process.WaitForExitAsync(timeout.Token);
        }

        Assert.True(File.Exists(unregistered));
        Assert.True(File.Exists(state));
        Assert.True(File.Exists(Path.Combine(resumeDir, CollectionResumePlanner.GaveUpFileName)));
        Assert.False(File.Exists(Path.Combine(resumeDir, CollectionResumePlanner.AttemptsFileName)));
        Assert.Contains("desistiu", await File.ReadAllTextAsync(log), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DnsWithoutAnAdapterAndOnlineEndsAsAWarning()
    {
        var folder = SettingsFolder("App-Dns", """{"schemaVersion":3,"system":{"dns":{"preset":"Cloudflare"}}}""");
        var resumeDir = Path.Combine(_tempDir, "resume-dns");
        var events = new List<string>();
        var harness = BuildWithSettings(new FakeProvider("winget", [], []), () => 3, events, resumeDir);

        Assert.Equal(ExitCodes.Partial, await harness.Runner.RunAsync(["collection", "apply", folder, "--yes", "--json"]));

        var dns = SettingsResult().Items.Single();
        Assert.True(dns.Warning);
        Assert.NotEqual(AppCollectionItemStatus.Failed, dns.Status);
        Assert.Equal(["elevated", "elevated"], events);
        Assert.False(Directory.Exists(resumeDir));
    }

    [Fact]
    public async Task SecondApplyWhileOneIsRunningDoesNothing()
    {
        var folder = SettingsFolder("App-Busy", packageId: "App.Ok");
        var resumeDir = Path.Combine(_tempDir, "resume-busy");
        var provider = new FakeProvider("winget", [], []);
        var processes = new RecordingProcesses();
        var harness = Build(provider, new FakeEngines(healthy: true), resumeDir: resumeDir, processes: processes);

        using (CollectionCommands.TryHoldApplyLock(CollectionResumePlanner.LockPath(resumeDir), privileged: false, out _))
        {
            Assert.Equal(ExitCodes.Failure, await harness.Runner.RunAsync(["collection", "apply", folder, "--yes", "--json"]));
        }

        Assert.Empty(provider.InstalledAttempts);
        Assert.Empty(processes.Commands);
        Assert.False(Directory.Exists(resumeDir));
    }

    [Fact]
    public async Task ResumeWhileApplyIsRunningLeavesTheAttemptAndTheResume()
    {
        var resumeDir = Directory.CreateDirectory(Path.Combine(_tempDir, "resume-held")).FullName;
        var marker = Path.Combine(_tempDir, "held-marker.txt");
        var fakeExe = Path.Combine(_tempDir, "held-winprovision.cmd");
        await File.WriteAllTextAsync(fakeExe, $"@echo %* > \"{marker}\"\r\n@exit /b 0\r\n");
        var lockPath = CollectionResumePlanner.LockPath(resumeDir);
        var log = Path.Combine(_tempDir, "held.log");
        var script = CollectionResumePlanner.BuildResumeScript(
                fakeExe, @"C:\Temp\App", allowUnsigned: false, log, requiresInternet: false, lockPath: lockPath)
            .Replace("Unregister-ScheduledTask", "# Unregister-ScheduledTask", StringComparison.Ordinal);
        var scriptPath = Path.Combine(resumeDir, "resume.ps1");
        await File.WriteAllTextAsync(scriptPath, script);

        using (var held = CollectionCommands.TryHoldApplyLock(lockPath, privileged: false, out _))
        {
            Assert.NotNull(held);
            var start = new System.Diagnostics.ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", scriptPath])
            { UseShellExecute = false, CreateNoWindow = true };
            using var process = System.Diagnostics.Process.Start(start)!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await process.WaitForExitAsync(timeout.Token);
        }

        Assert.False(File.Exists(marker));
        Assert.False(File.Exists(Path.Combine(resumeDir, CollectionResumePlanner.AttemptsFileName)));
        Assert.True(File.Exists(scriptPath));
        Assert.Contains("em andamento", await File.ReadAllTextAsync(log), StringComparison.Ordinal);
        // Fechada a trava, o arquivo some.
        Assert.False(File.Exists(lockPath));
    }

    [Fact]
    public void ElevatedApplyLockIsOnlyForAdministratorsAndTheSystem()
    {
        var path = Path.Combine(_tempDir, "admin.lock");

        using var held = CollectionCommands.TryHoldApplyLock(path, privileged: true, out var error);

        Assert.Null(error);
        var security = new FileInfo(path).GetAccessControl(AccessControlSections.Access);
        Assert.True(security.AreAccessRulesProtected);
        Assert.Equal(["S-1-5-18", "S-1-5-32-544"], security.GetAccessRules(true, true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>().Select(r => r.IdentityReference.Value).Order());
        using var second = CollectionCommands.TryHoldApplyLock(path, privileged: false, out var busy);
        Assert.Null(second);
        // Sem elevação o acesso é negado e não dá para saber se está em uso; elevado, o erro é de compartilhamento.
        Assert.Contains(Environment.IsPrivilegedProcess ? "andamento" : "administrador", busy, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WhenTheNetworkComesBackDuringTheRunPendingSettingsAreRetried()
    {
        var folder = SettingsFolder("App-Back", """{"schemaVersion":3,"system":{"dns":{"preset":"Cloudflare"}}}""", packageId: "App.Ok");
        var resumeDir = Path.Combine(_tempDir, "resume-back");
        var online = false;
        var polls = 0;
        var processes = new RecordingProcesses(onRun: options =>
        {
            if (!options.Arguments.Any(a => a.Contains("Test-WinProvisionOnline", StringComparison.Ordinal)))
                return new ProcessRunResult(0, "", "", TimedOut: false);
            online = ++polls > 31;
            return new ProcessRunResult(online ? 0 : 10, "", "", TimedOut: false);
        });
        var events = new List<string>();
        // A etapa de rede só falha enquanto não há internet; a rede volta logo depois das 31 consultas da primeira espera.
        var harness = BuildWithSettings(new FakeProvider("winget", [], []), () => online ? 0 : 3, events, resumeDir);
        var runner = new CliRunner(
            harness.Services with { Processes = processes },
            harness.Output, harness.Error);

        await runner.RunAsync(["collection", "apply", folder, "--yes", "--json"]);

        var items = SettingsResult().Items;
        Assert.Equal((AppCollectionItemStatus.Installed, false), (items.Single(i => i.Id == "dns").Status, items.Single(i => i.Id == "dns").Warning));
        Assert.Equal(AppCollectionItemStatus.Installed, items.Single(i => i.Id == "App.Ok").Status);
    }

    [Fact]
    public async Task HashOfACollectionOverTwoGigabytesDoesNotLoadItIntoMemory()
    {
        var path = Path.Combine(_tempDir, "big.zip");
        await File.WriteAllBytesAsync(path, []);
        // Esparso: o arquivo não ocupa o disco.
        using (var fsutil = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            Path.Combine(Environment.SystemDirectory, "fsutil.exe"), ["sparse", "setflag", path])
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!)
        {
            await fsutil.WaitForExitAsync();
        }

        await using (var stream = new FileStream(path, FileMode.Open, FileAccess.Write))
            stream.SetLength(int.MaxValue + 1L);

        Assert.Equal(64, CollectionCommands.ComputeCollectionHash(path, null, null, []).Length);
    }

    [Theory]
    [InlineData(3, true)]
    [InlineData(int.MaxValue, false)]
    public async Task WithoutInternetTheFirstRunWaitsBeforeInstalling(int offlinePolls, bool installs)
    {
        var folder = SettingsFolder("App-Offline-" + installs, packageId: "App.Ok");
        var resumeDir = Path.Combine(_tempDir, "resume-offline-" + installs);
        var polls = 0;
        var processes = new RecordingProcesses(onRun: options =>
            new ProcessRunResult(
                options.Arguments.Any(a => a.Contains("Test-WinProvisionOnline", StringComparison.Ordinal)) && ++polls <= offlinePolls ? 10 : 0,
                "", "", TimedOut: false));
        var provider = new FakeProvider("winget", [], []);
        var messages = new List<CollectionProgressMessage>();
        Task? window = null;
        var harness = BuildWithSettings(provider, () => 0, [], resumeDir);
        var runner = new CliRunner(
            harness.Services with
            {
                Processes = processes,
                Environment = new FakeEnvironment(interactive: true),
                ProgressWindow = pipe =>
                {
                    window = CollectionProgressChannel.ReadAsync(pipe, messages.Add, CancellationToken.None);
                    return true;
                },
            },
            harness.Output, harness.Error);

        var exit = await runner.RunAsync(["collection", "apply", folder, "--yes"]);
        await window!;

        Assert.Equal(installs ? ["App.Ok"] : [], provider.InstalledAttempts);
        Assert.Equal(installs ? ExitCodes.Success : ExitCodes.Failure, exit);
        Assert.Equal(installs ? 4 : 31, polls);
        // A espera leva a etapa que vai esperar, antes de qualquer item dela.
        Assert.Equal(AppCollectionGroup.Programs, Assert.Single(messages, m => m.WaitingForNetwork == true).Group);
        Assert.Equal(!installs, File.Exists(Path.Combine(resumeDir, "resume.ps1")));
    }

    [Fact]
    public async Task HashMismatchIsNotTriedAgain()
    {
        var folder = SettingsFolder("App-Hash", "{\"schemaVersion\":3}", packageId: "App.Hash");
        var provider = new FakeProvider("winget", [], ["App.Hash"])
        {
            Failure = OperationResult.Fail(OperationErrorCode.ProcessNonZeroExit, "hash divergente", unchecked((int)0x8A150011)),
        };
        var harness = Build(provider, new FakeEngines(healthy: true));

        await harness.Runner.RunAsync(["collection", "apply", folder, "--yes", "--json"]);

        Assert.Equal(["App.Hash"], provider.InstalledAttempts);
    }

    [Fact]
    public async Task FailedCleanupOfTheNewUsersHiveRedoesTheirSettings()
    {
        var folder = SettingsFolder("App-Cleanup", """{"schemaVersion":3,"system":{"explorer":{"showFileExtensions":true}}}""",
            packageId: "App.Fail");
        var resumeDir = Path.Combine(_tempDir, "resume-cleanup");
        var events = new List<string>();
        var first = BuildWithSettings(new FakeProvider("winget", [], ["App.Fail"]), () => 0, events, resumeDir);
        await first.Runner.RunAsync(["collection", "apply", folder, "--yes", "--new-users", "--json"]);
        Assert.Contains("newUsers", events);

        var statePath = Path.Combine(resumeDir, "resume-state.json");
        var state = JsonSerializer.Deserialize(File.ReadAllText(statePath), CollectionJsonContext.Default.CollectionResumeState)!;
        state.Items = [.. state.Items, new AppCollectionResultItem { Provider = "settings", Id = "newUsers:cleanup", Status = AppCollectionItemStatus.Failed }];
        File.WriteAllText(statePath, JsonSerializer.Serialize(state, CollectionJsonContext.Default.CollectionResumeState));
        events.Clear();

        var second = BuildWithSettings(new FakeProvider("winget", [], []), () => 0, events, resumeDir);
        await second.Runner.RunAsync(["collection", "apply", folder, "--yes", "--new-users", "--json"]);

        Assert.Contains("newUsers", events);
    }

    [Fact]
    public async Task OneMissingImageDoesNotDropTheOthersFromTheResumeCopy()
    {
        var folder = SettingsFolder("App-Missing-Image", """
            {"schemaVersion":3,"appearance":{"wallpaper":{"mode":"Single","items":[{"relativePath":"img/fundo.jpg"}]},"lockScreen":{"image":{"relativePath":"img/sumiu.png"}}}}
            """);
        Directory.CreateDirectory(Path.Combine(folder, "img"));
        File.WriteAllText(Path.Combine(folder, "img", "fundo.jpg"), "imagem");
        File.WriteAllText(Path.Combine(folder, ProvisioningMediaLayout.OnlineCollectionFileName), "isto não é uma coleção");
        var resumeDir = Path.Combine(_tempDir, "resume-missing-image");
        var harness = BuildWithSettings(new FakeProvider("winget", [], []), () => 0, [], resumeDir);

        await harness.Runner.RunAsync(["collection", "apply", folder, "--yes", "--json"]);

        Assert.True(File.Exists(Path.Combine(resumeDir, "App", "img", "fundo.jpg")));
    }

    private sealed class FixedExitProcesses(Func<int> exitCode) : IProcessRunner
    {
        public Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProcessRunResult(exitCode(), "", "", false));
    }

    private sealed class BiosRegistry(string manufacturer) : IRegistryService
    {
        public string? GetString(RegistryHive hive, string subKey, string valueName, RegistryView view = RegistryView.Default) =>
            valueName == "SystemManufacturer" ? manufacturer : null;

        public void SetString(RegistryHive hive, string subKey, string valueName, string value, RegistryView view = RegistryView.Default) => throw new NotSupportedException();
        public void SetDWord(RegistryHive hive, string subKey, string valueName, int value, RegistryView view = RegistryView.Default) => throw new NotSupportedException();
        public void DeleteValue(RegistryHive hive, string subKey, string valueName, RegistryView view = RegistryView.Default) => throw new NotSupportedException();
        public IReadOnlyList<string> GetSubKeyNames(RegistryHive hive, string subKey, RegistryView view = RegistryView.Default) => [];
    }

    private sealed class FakeFileInstaller : IPackageProvider, IPackageFileInstaller
    {
        public List<(string Folder, bool AllowUnsigned)> Installed { get; } = [];
        public string ProviderId => "installer";

        public Task<OperationResult<PackageFileInfo>> InspectFileAsync(string path, CancellationToken cancellationToken = default)
        {
            var id = Path.GetFileNameWithoutExtension(path);
            return Task.FromResult(OperationResults.Ok(new PackageFileInfo(id, id, "1.0", null, null, false, false)));
        }

        public Task<OperationResult> InstallFileAsync(string path, bool allowUnsigned, IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Installed.Add((Path.GetFileName(Path.GetDirectoryName(path))!, allowUnsigned));
            return Task.FromResult(OperationResult.Ok());
        }

        public Task<OperationResult<bool>> CheckHealthAsync(CancellationToken cancellationToken = default) => Task.FromResult(OperationResults.Ok(true));
        public Task<OperationResult<IReadOnlyList<PackageSearchResult>>> SearchAsync(string query, int limit = 25, CancellationToken cancellationToken = default) => Task.FromResult(OperationResults.Ok<IReadOnlyList<PackageSearchResult>>([]));
        public Task<OperationResult<IReadOnlyList<InstalledPackage>>> GetInstalledAsync(CancellationToken cancellationToken = default) => Task.FromResult(OperationResults.Ok<IReadOnlyList<InstalledPackage>>([]));
        public Task<OperationResult<IReadOnlyList<InstalledPackage>>> GetUpgradesAsync(bool includeUnknown = false, CancellationToken cancellationToken = default) => Task.FromResult(OperationResults.Ok<IReadOnlyList<InstalledPackage>>([]));
        public Task<OperationResult> InstallAsync(InstallRequest request, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default) => Task.FromResult(OperationResult.Ok());
        public Task<OperationResult> UpgradeAsync(InstallRequest request, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default) => Task.FromResult(OperationResult.Ok());
        public Task<OperationResult> UninstallAsync(UninstallRequest request, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default) => Task.FromResult(OperationResult.Ok());
    }

    private Harness Build(
        IPackageProvider provider,
        FakeEngines engines,
        string? resultPath = null,
        string? resumeDir = null,
        RecordingProcesses? processes = null,
        VmGuestTools? guestTools = null)
    {
        var registry = new ProviderRegistry();
        registry.Register(provider.ProviderId, () => provider);
        var packages = new MultiProviderOrchestrator(registry);
        var services = new CliServices(
            registry,
            packages,
            engines,
            Provisioning: null,
            new FakeEnvironment(elevated: guestTools is not null),
            _tempDir,
            new FakeTools(),
            _tempDir,
            @"C:\Program Files\WinProvision Store\winprovision.exe")
        {
            AppResultPath = resultPath ?? Path.Combine(_tempDir, "result.json"),
            CollectionResumeDirectory = resumeDir ?? Path.Combine(_tempDir, "resume"),
            Processes = processes,
            GuestTools = guestTools,
            // O executor do CI é elevado; sem isto o pai delegaria os itens por usuário em vez de instalá-los.
            IsPrivilegedProcess = () => false,
            RetryDelay = _ => Task.CompletedTask,
        };

        var stdout = new StringWriter();
        var stderr = new StringWriter();
        return new Harness(new CliRunner(services, stdout, stderr), services, stdout, stderr);
    }

    private sealed record Harness(CliRunner Runner, CliServices Services, StringWriter Output, StringWriter Error);

    private sealed class FakeEngines(bool healthy) : ICliEngines
    {
        public List<string> Provisioned { get; } = [];

        public Task<OperationResult<bool>> CheckHealthAsync(string providerId, CancellationToken cancellationToken) =>
            Task.FromResult(OperationResults.Ok(healthy));

        public Task<OperationResult> ProvisionAsync(string providerId, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
        {
            Provisioned.Add(providerId);
            return Task.FromResult(OperationResult.Ok());
        }
    }

    private sealed class FakeEnvironment(bool interactive = false, bool elevated = false) : IExecutionEnvironment
    {
        public WinProvision.Contracts.Execution.ExecutionContextInfo GetCurrent(
            WinProvision.Contracts.Execution.ExecutionPhase? explicitPhase = null) =>
            new(explicitPhase ?? WinProvision.Contracts.Execution.ExecutionPhase.Interactive,
                elevated ? WinProvision.Contracts.Execution.PrivilegeLevel.Administrator : WinProvision.Contracts.Execution.PrivilegeLevel.StandardUser,
                IsInteractiveSession: interactive,
                "X64");
    }

    private sealed class FakeTools : IToolLocator
    {
        public Task<OperationResult<ToolLocation>> ResolveAsync(string toolName, CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Fail<ToolLocation>(OperationErrorCode.Unknown, "unused"));
    }

    private sealed class RecordingProcesses(Func<ProcessRunOptions, ProcessRunResult>? onRun = null) : IProcessRunner
    {
        public List<ProcessRunOptions> Commands { get; } = [];

        public Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default)
        {
            Commands.Add(options);
            var result = onRun is null
                ? new ProcessRunResult(0, "", "", TimedOut: false)
                : onRun(options);
            return Task.FromResult(result);
        }
    }

    private sealed class FakeProvider(
        string id,
        IReadOnlyList<string> installed,
        IReadOnlyList<string> failIds,
        Action<string>? onInstall = null,
        IReadOnlyDictionary<string, string[]>? dependencies = null)
        : IPackageProvider, IPackageDetailsProvider
    {
        public Task<OperationResult<PackageDetails>> GetDetailsAsync(PackageIdentity identity, CancellationToken cancellationToken = default) =>
            DetailsThrow ? throw new IOException("consulta quebrada") : Task.FromResult(OperationResults.Ok(new PackageDetails(identity, identity.PackageId, "1.0.0", null, null, null, null)
            {
                Dependencies = dependencies?.GetValueOrDefault(identity.PackageId) ?? [],
            }));

        public Task<OperationResult<IReadOnlyList<string>>> ListVersionsAsync(PackageIdentity identity, CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok<IReadOnlyList<string>>([]));

        public string ProviderId { get; } = id;
        public OperationResult? Failure { get; init; }
        public bool DetailsThrow { get; init; }
        public List<string> InstalledAttempts { get; } = [];

        public Task<OperationResult<bool>> CheckHealthAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok(true));

        public Task<OperationResult<IReadOnlyList<PackageSearchResult>>> SearchAsync(string query, int limit = 25, CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok<IReadOnlyList<PackageSearchResult>>([]));

        public Task<OperationResult<IReadOnlyList<InstalledPackage>>> GetInstalledAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok<IReadOnlyList<InstalledPackage>>(
                installed.Select(pkgId => new InstalledPackage(new PackageIdentity(ProviderId, pkgId), pkgId, "1.0.0", "1.0.0")).ToList()));

        public Task<OperationResult<IReadOnlyList<InstalledPackage>>> GetUpgradesAsync(bool includeUnknown = false, CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok<IReadOnlyList<InstalledPackage>>([]));

        public Task<OperationResult> InstallAsync(
            InstallRequest request,
            IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            onInstall?.Invoke(request.Identity.PackageId);
            InstalledAttempts.Add(request.Identity.PackageId);
            return failIds.Contains(request.Identity.PackageId)
                ? Task.FromResult(Failure ?? OperationResult.Fail(OperationErrorCode.NetworkUnavailable, "falha simulada"))
                : Task.FromResult(OperationResult.Ok("instalado"));
        }

        public Task<OperationResult> UpgradeAsync(InstallRequest request, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResult.Ok());

        public Task<OperationResult> UninstallAsync(UninstallRequest request, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResult.Ok());
    }
}
