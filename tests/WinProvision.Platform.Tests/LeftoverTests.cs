using System.Text;
using Microsoft.Win32;
using WinProvision.Contracts.Operations;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using WinProvision.Platform.Leftovers;
using Xunit;

namespace WinProvision.Platform.Tests;

public sealed class LeftoverTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("leftovers").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData(@"C:\PF\App", true)]
    [InlineData(@"C:\PF", false)]
    [InlineData(@"C:\PF\Common Files\App", false)]
    [InlineData(@"C:\PF\Vendor", false)] // outro programa dentro
    [InlineData(@"C:\PF\Host\plugins", false)] // dentro de outro programa
    [InlineData(@"C:\PF\Shared", false)] // mesma pasta de outro
    [InlineData(@"C:\Windows\App", false)]
    public void OnlyOwnFoldersQualify(string path, bool expected) =>
        Assert.Equal(expected, LeftoverRules.IsOwnFolder(path, [@"C:\PF"],
            [@"C:\PF\Vendor\Other", @"C:\PF\Host", @"C:\PF\Shared\"]));

    [Fact]
    public async Task ListsWhatRemainsAndRemovesOnlyTheChosenItems()
    {
        var install = Directory.CreateDirectory(Path.Combine(_root, "pf", "App")).FullName;
        var data = Directory.CreateDirectory(Path.Combine(_root, "data", "My App")).FullName;
        var menu = Directory.CreateDirectory(Path.Combine(_root, "menu")).FullName;
        File.WriteAllBytes(Path.Combine(menu, "App.lnk"), Encoding.Unicode.GetBytes(install + @"\app.exe"));
        File.WriteAllText(Path.Combine(menu, "Other.lnk"), "nada");
        var system = new FakeSystem(_root, install);
        var scanner = new LeftoverScanner(system);

        var snapshot = await scanner.CaptureAsync("My App", "1.0");
        var remaining = await scanner.ScanAsync(snapshot);

        Assert.Equal([install, Path.Combine(menu, "App.lnk"), data], remaining.Select(item => item.Target));
        Assert.False(remaining[2].Certain);

        var remover = new LeftoverRemover(scanner, system, new FakeRunner(), new NoElevation(), _root);
        var stranger = new Leftover(LeftoverKind.Folder, Path.Combine(_root, "pf"), true, "fora da foto");
        var results = await remover.RemoveAsync(snapshot, [remaining[0], stranger]);

        Assert.Equal([install], system.Recycled);
        Assert.False(results.Single(result => result.Item == stranger).Removed);
    }

    [Fact]
    public async Task WaitsWhileTheUninstallerIsStillDeleting()
    {
        var install = Directory.CreateDirectory(Path.Combine(_root, "pf", "App")).FullName;
        for (var file = 0; file < 8; file++)
            File.WriteAllText(Path.Combine(install, $"{file}.dll"), "x");
        var polls = 0;
        var scanner = new LeftoverScanner(new FakeSystem(_root, install), (_, _) =>
        {
            // Um arquivo por consulta e, no fim, a pasta.
            if (polls < 8)
                File.Delete(Path.Combine(install, $"{polls}.dll"));
            else
                Directory.Delete(install);
            polls++;
            return Task.CompletedTask;
        });
        var snapshot = await scanner.CaptureAsync("My App", "1.0");

        await scanner.WaitForUninstallerAsync(snapshot);

        Assert.Equal(9, polls);
        Assert.Empty(await scanner.ScanAsync(snapshot));
    }

    // A lista aberta tira o que já sumiu; serviço e tarefa não têm caminho para conferir.
    [Fact]
    public void KnowsWhenAFolderOrShortcutIsGone()
    {
        Assert.False(new Leftover(LeftoverKind.Folder, _root, true, "").IsGone);
        Assert.True(new Leftover(LeftoverKind.Folder, Path.Combine(_root, "nada"), true, "").IsGone);
        Assert.True(new Leftover(LeftoverKind.Shortcut, Path.Combine(_root, "nada.lnk"), true, "").IsGone);
        Assert.False(new Leftover(LeftoverKind.Service, "AppSvc", true, "").IsGone);
    }

    [Theory]
    [InlineData(false, 5)] // nada muda: é sobra de verdade
    [InlineData(true, 60)] // muda sem parar: a espera tem limite
    public async Task StopsWaitingForARealLeftover(bool changing, int expected)
    {
        var install = Directory.CreateDirectory(Path.Combine(_root, "pf", "App")).FullName;
        var polls = 0;
        var scanner = new LeftoverScanner(new FakeSystem(_root, install), (_, _) =>
        {
            polls++;
            if (changing)
                File.WriteAllText(Path.Combine(install, $"{polls}.log"), "x");
            return Task.CompletedTask;
        });
        var snapshot = await scanner.CaptureAsync("My App", "1.0");

        await scanner.WaitForUninstallerAsync(snapshot);

        Assert.Equal(expected, polls);
        Assert.Single(await scanner.ScanAsync(snapshot));
    }

    [Fact]
    public async Task RetriesUntilTheFileIsReleased()
    {
        var world = new World(_root);
        world.System.RecycleCodes.Enqueue(32);
        world.System.RecycleCodes.Enqueue(0x75);

        var result = await world.RemoveAsync(LeftoverKind.Folder);

        Assert.True(result.Removed);
        Assert.Equal(3, world.System.Recycled.Count);
        Assert.Equal([250, 500], world.Waits);
        Assert.Empty(world.Runner.Commands);
    }

    [Fact]
    public async Task ReportsWhoHoldsTheFileWithoutElevating()
    {
        var world = new World(_root);
        world.System.AlwaysFailsWith = 32;
        world.System.Held = new LeftoverLock(Path.Combine(_root, "pf", "App", "notas.txt"), ["App.exe"]);

        var result = await world.RemoveAsync(LeftoverKind.Folder);

        Assert.False(result.Removed);
        Assert.Equal("Arquivo em uso: notas.txt. Aberto por: App.exe. (código 32)", result.Error);
        Assert.Equal(5, world.System.Recycled.Count);
        Assert.Empty(world.Runner.Commands);
    }

    [Theory]
    [InlineData(null, false, true)] // o aplicativo fechou no meio, mas o programa saiu
    [InlineData(@"C:\PF\App", true, false)] // continua registrado, ou foi reinstalado
    public void ASavedSnapshotOnlyServesAProgramThatIsGone(string? registered, bool uninstalled, bool expected)
    {
        var entry = new PendingLeftover("winget/App", new LeftoverSnapshot("App", Path.Combine(_root, "pf", "App"), []),
            uninstalled, AfterReboot: false, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

        Assert.Equal(expected, new LeftoverScanner(new FakeSystem(_root, registered)).CanResume(entry));
    }

    // O nome registrado traz a versão e a entrada não tem InstallLocation: só a pasta mostra que o programa continua lá.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void ASavedSnapshotIsRefusedWhileItsFolderIsRegistered(bool registered, bool expected)
    {
        var folder = Path.Combine(_root, "pf", "App");
        var system = new FakeSystem(_root, null) { RegisteredFolder = registered ? folder : null };
        var entry = new PendingLeftover("winget/App", new LeftoverSnapshot("App", folder, []),
            Uninstalled: false, AfterReboot: false, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

        Assert.Equal(expected, new LeftoverScanner(system).CanResume(entry));
    }

    [Fact]
    public void WindowsKnowsAFolderOnlyTheUninstallerPointsTo()
    {
        const string uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        var name = "WinProvisionTeste" + Guid.NewGuid().ToString("N");
        var system = new WindowsLeftoverSystem(new FakeRunner());
        using var root = Registry.CurrentUser.CreateSubKey(uninstall);
        try
        {
            using (var entry = root.CreateSubKey(name))
            {
                entry.SetValue("DisplayName", name + " versão 1.19.1");
                entry.SetValue("UninstallString", $"\"{Path.Combine(_root, "unins000.exe")}\"");
            }

            Assert.True(system.IsRegisteredFolder(_root + @"\"));
        }
        finally
        {
            root.DeleteSubKeyTree(name, throwOnMissingSubKey: false);
        }

        Assert.False(system.IsRegisteredFolder(_root));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WithoutAnInstallFolderOnlyAFinishedUninstallServes(bool uninstalled)
    {
        var entry = new PendingLeftover("winget/App", new LeftoverSnapshot("App", null, []),
            uninstalled, AfterReboot: false, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

        Assert.Equal(uninstalled, new LeftoverScanner(new FakeSystem(_root, null)).CanResume(entry));
    }

    [Theory]
    [InlineData(32, "O item ou a Lixeira está em uso. (código 32)")]
    [InlineData(124, "A Lixeira recusou o item. (código 124)")]
    public async Task ReportsTheCodeWhenNothingHoldsTheItem(int code, string expected)
    {
        var world = new World(_root);
        world.System.AlwaysFailsWith = code;

        Assert.Equal(expected, (await world.RemoveAsync(LeftoverKind.Shortcut)).Error);
    }

    // Encontrado no Windows Sandbox: o arquivo preso não era .exe nem .dll, e o erro não dizia qual era.
    [Fact]
    public async Task WindowsFindsWhoHoldsAnyKindOfFile()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "App", "sub")).FullName;
        File.WriteAllText(Path.Combine(folder, "livre.txt"), "x");
        var path = Path.Combine(folder, "preso.txt");
        var system = new WindowsLeftoverSystem(new FakeRunner());
        using (new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            var held = await system.FindLockAsync(Path.Combine(_root, "App"), CancellationToken.None);

            Assert.Equal(path, held?.File);
            Assert.NotEmpty(held!.Programs);
            Assert.Equal(path, (await system.FindLockAsync(path, CancellationToken.None))?.File);
        }

        Assert.Null(await system.FindLockAsync(Path.Combine(_root, "App"), CancellationToken.None));
    }

    // O nome no registro traz a versão ("LocalSend versão 1.19.1"), mas o pacote se chama só "LocalSend".
    [Fact]
    public void FindsTheFolderWhenTheRegisteredNameHasTheVersion()
    {
        const string uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        var name = "WinProvisionTeste" + Guid.NewGuid().ToString("N");
        using var root = Registry.CurrentUser.CreateSubKey(uninstall);
        try
        {
            using (var entry = root.CreateSubKey(name))
            {
                entry.SetValue("DisplayName", name + " versão 1.19.1");
                entry.SetValue("DisplayVersion", "1.19.1");
                entry.SetValue("InstallLocation", _root + @"\");
            }

            var system = new WindowsLeftoverSystem(new FakeRunner());
            Assert.Equal(_root, system.FindInstallLocation(name, "1.19.1"));
            Assert.Null(system.FindInstallLocation(name, "2.0"));
        }
        finally
        {
            root.DeleteSubKeyTree(name, throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public async Task DoesNotRetryAPathThatIsTooLong()
    {
        var world = new World(_root);
        world.System.AlwaysFailsWith = 0x79;

        var result = await world.RemoveAsync(LeftoverKind.Folder);

        Assert.Contains("260", result.Error, StringComparison.Ordinal);
        Assert.Single(world.System.Recycled);
    }

    [Fact]
    public async Task RemovingAgainIsNotAnError()
    {
        var world = new World(_root);
        world.System.State = LeftoverServiceState.Stopped;
        var snapshot = await world.Scanner.CaptureAsync("My App", "1.0");
        Assert.Equal(4, snapshot.Items.Count);

        Assert.All(await world.Remover.RemoveAsync(snapshot, snapshot.Items), result => Assert.True(result.Removed, result.Error));
        world.Runner.Commands.Clear();
        world.System.Recycled.Clear();

        Assert.All(await world.Remover.RemoveAsync(snapshot, snapshot.Items), result => Assert.True(result.Removed, result.Error));
        Assert.Empty(world.System.Recycled);
        // Só a consulta que confirma a ausência da tarefa.
        Assert.Equal([@"schtasks.exe /query /tn \App\Update"], world.Runner.Commands);
    }

    [Fact]
    public async Task UnreadableTaskListIsNotTakenAsRemoved()
    {
        var world = new World(_root);
        var snapshot = await world.Scanner.CaptureAsync("My App", "1.0");
        world.System.Tasks = [];

        var result = await world.RemoveAsync(snapshot, LeftoverKind.ScheduledTask);

        Assert.False(result.Removed);
    }

    [Fact]
    public async Task StopsARunningServiceBeforeDeletingIt()
    {
        var world = new World(_root);
        world.System.State = LeftoverServiceState.Running;
        world.System.PollsUntilStopped = 3;

        var result = await world.RemoveAsync(LeftoverKind.Service);

        Assert.True(result.Removed, result.Error);
        Assert.Equal(["reg.exe export", "sc.exe stop", "sc.exe delete"], world.Runner.Commands.Select(FirstTwo));
        Assert.All(world.Runner.Timeouts, timeout => Assert.NotNull(timeout));
    }

    [Theory]
    [InlineData(0, "30 segundos")] // aceitou parar, mas não parou
    [InlineData(1051, "código 1051")] // outros serviços dependem dele
    public async Task KeepsAServiceThatDoesNotStop(int stopCode, string expected)
    {
        var world = new World(_root);
        world.System.State = LeftoverServiceState.Running;
        world.Runner.ExitCodes["sc.exe stop"] = stopCode;

        var result = await world.RemoveAsync(LeftoverKind.Service);

        Assert.False(result.Removed);
        Assert.Contains(expected, result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("sc.exe delete", world.Runner.Commands.Select(FirstTwo));
    }

    [Fact]
    public async Task ServiceAlreadyMarkedForDeletionCountsAsRemoved()
    {
        var world = new World(_root);
        world.System.State = LeftoverServiceState.Stopped;
        world.Runner.ExitCodes["sc.exe delete"] = 1072;

        Assert.True((await world.RemoveAsync(LeftoverKind.Service)).Removed);
        Assert.DoesNotContain("sc.exe stop", world.Runner.Commands.Select(FirstTwo));
    }

    // Trocado por um dublê, um arquivo preso não provaria o que o Windows devolve.
    [Fact]
    public void WindowsReportsALockedFile()
    {
        var path = Path.Combine(_root, "preso.txt");
        using (new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.NotEqual(0, WindowsLeftoverSystem.RecycleCode(path));
            Assert.True(File.Exists(path));
        }
    }

    [Fact]
    public void WindowsReportsServiceState()
    {
        var system = new WindowsLeftoverSystem(new FakeRunner());

        Assert.Equal(LeftoverServiceState.Missing, system.ServiceState("WinProvision-nao-existe"));
        Assert.Equal(LeftoverServiceState.Running, system.ServiceState("RpcSs"));
    }

    [Theory]
    [InlineData("a'; calc; '")]
    [InlineData("a\u2019b $(calc)")]
    public void ScriptNeverCarriesThePathAsCode(string path)
    {
        var script = LeftoverRemover.RecycleScript(path);

        Assert.DoesNotContain("calc", script, StringComparison.Ordinal);
        Assert.Contains(Convert.ToBase64String(Encoding.UTF8.GetBytes(path)), script, StringComparison.Ordinal);
    }

    // O script de verdade, sem elevação: item ausente é sucesso, item preso devolve o código do Windows.
    [Fact]
    public async Task ElevatedScriptReportsTheResult()
    {
        var path = Path.Combine(_root, "preso.txt");
        Assert.Equal(0, await RunScriptAsync(path));

        using var locked = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        Assert.NotInRange(await RunScriptAsync(path), 0, 1);
    }

    private static async Task<int> RunScriptAsync(string path) =>
        (await new ProcessRunner().RunAsync(new ProcessRunOptions(
            WindowsLeftoverSystem.SystemTool(@"WindowsPowerShell\v1.0\powershell.exe"),
            ["-NoProfile", "-NonInteractive", "-EncodedCommand",
                Convert.ToBase64String(Encoding.Unicode.GetBytes(LeftoverRemover.RecycleScript(path)))],
            Timeout: TimeSpan.FromMinutes(1)))).ExitCode;

    private static string FirstTwo(string command) => string.Join(' ', command.Split(' ').Take(2));

    [Fact]
    public void ReadsTaskNamesAndCommands()
    {
        const string xml = "<?xml version=\"1.0\"?><Tasks><!-- \\App\\Update --><Task><Actions><Exec>"
            + "<Command>C:\\PF\\App\\u.exe</Command></Exec></Actions></Task></Tasks>";

        Assert.Equal([(@"\App\Update", @"C:\PF\App\u.exe")], WindowsLeftoverSystem.ParseTasks(xml));
    }

    /// <summary>Um programa com pasta, atalho, serviço e tarefa, dentro do perfil do usuário.</summary>
    private sealed class World
    {
        public World(string root)
        {
            var install = Directory.CreateDirectory(Path.Combine(root, "pf", "App")).FullName;
            var menu = Directory.CreateDirectory(Path.Combine(root, "menu")).FullName;
            File.WriteAllBytes(Path.Combine(menu, "App.lnk"), Encoding.Unicode.GetBytes(install + @"\app.exe"));
            System = new FakeSystem(root, install)
            {
                Service = ("AppSvc", install + @"\svc.exe"),
                Tasks = [(@"\App\Update", install + @"\u.exe"), (@"\Other", @"C:\other.exe")],
            };
            Runner = new FakeRunner { System = System };
            Scanner = new LeftoverScanner(System);
            Remover = new LeftoverRemover(Scanner, System, Runner, new PassThroughElevation(), Path.Combine(root, "backup"),
                (wait, _) =>
                {
                    Waits.Add((int)wait.TotalMilliseconds);
                    return Task.CompletedTask;
                });
        }

        public FakeSystem System { get; }
        public FakeRunner Runner { get; }
        public LeftoverScanner Scanner { get; }
        public LeftoverRemover Remover { get; }
        public List<int> Waits { get; } = [];

        public async Task<LeftoverRemoval> RemoveAsync(LeftoverKind kind) =>
            await RemoveAsync(await Scanner.CaptureAsync("My App", "1.0"), kind);

        public async Task<LeftoverRemoval> RemoveAsync(LeftoverSnapshot snapshot, LeftoverKind kind) =>
            Assert.Single(await Remover.RemoveAsync(snapshot, [snapshot.Items.Single(item => item.Kind == kind)]));
    }

    private sealed class FakeSystem(string root, string? install) : ILeftoverSystem
    {
        public List<string> Recycled { get; } = [];
        public Queue<int> RecycleCodes { get; } = new();
        public int AlwaysFailsWith { get; set; }
        public LeftoverLock? Held { get; set; }
        public (string Name, string Command)? Service { get; set; }
        public IReadOnlyList<(string Name, string Command)> Tasks { get; set; } = [];
        public LeftoverServiceState State { get; set; }
        public int PollsUntilStopped { get; set; } = int.MaxValue;
        public bool StopRequested { get; set; }

        public IReadOnlyList<string> Roots => [Path.Combine(root, "pf"), Path.Combine(root, "data")];
        public IReadOnlyList<string> DataRoots => [Path.Combine(root, "data")];
        public IReadOnlyList<string> ShortcutFolders => [Path.Combine(root, "menu")];
        public string? FindInstallLocation(string name, string? version) => install;
        public IReadOnlyList<string> InstallLocations() => [];
        public string? RegisteredFolder { get; init; }
        public bool IsRegisteredFolder(string path) => path == RegisteredFolder;
        public IReadOnlyList<(string Name, string Command)> Services() => Service is { } service ? [service] : [];
        public Task<IReadOnlyList<(string Name, string Command)>> TasksAsync(CancellationToken cancellationToken) => Task.FromResult(Tasks);

        public LeftoverServiceState ServiceState(string name)
        {
            if (Service is null)
                return LeftoverServiceState.Missing;
            if (StopRequested && --PollsUntilStopped <= 0)
                State = LeftoverServiceState.Stopped;
            return State;
        }

        public Task<LeftoverLock?> FindLockAsync(string path, CancellationToken cancellationToken) => Task.FromResult(Held);

        public int Recycle(string path)
        {
            Recycled.Add(path);
            var code = AlwaysFailsWith != 0 ? AlwaysFailsWith : RecycleCodes.TryDequeue(out var next) ? next : 0;
            if (code == 0 && Directory.Exists(path))
                Directory.Delete(path, recursive: true);
            else if (code == 0)
                File.Delete(path);
            return code;
        }
    }

    private sealed class FakeRunner : IProcessRunner
    {
        public FakeSystem? System { get; init; }
        public List<string> Commands { get; } = [];
        public List<TimeSpan?> Timeouts { get; } = [];
        public Dictionary<string, int> ExitCodes { get; } = [];

        public Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default)
        {
            var system = System ?? throw new InvalidOperationException("não deveria executar");
            var command = $"{Path.GetFileName(options.FileName)} {string.Join(' ', options.Arguments)}";
            Commands.Add(command);
            Timeouts.Add(options.Timeout);

            var key = FirstTwo(command);
            var exitCode = ExitCodes.GetValueOrDefault(key);
            if (key == "schtasks.exe /query" && system.Tasks.All(task => task.Name != options.Arguments[2]))
                exitCode = 1;
            else if (key == "sc.exe stop" && exitCode == 0)
                system.StopRequested = true;
            else if (key == "sc.exe delete" && exitCode == 0)
                system.Service = null;
            else if (key == "schtasks.exe /delete" && exitCode == 0)
                system.Tasks = [.. system.Tasks.Where(task => task.Name != options.Arguments[2])];
            return Task.FromResult(new ProcessRunResult(exitCode, "", "", TimedOut: false));
        }
    }

    private sealed class PassThroughElevation : IElevationService
    {
        public Task<OperationResult<ElevatedCommand>> PrepareAsync(string fileName, IReadOnlyList<string> arguments,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok(new ElevatedCommand(fileName, arguments)));
    }

    private sealed class NoElevation : IElevationService
    {
        public Task<OperationResult<ElevatedCommand>> PrepareAsync(string fileName, IReadOnlyList<string> arguments,
            CancellationToken cancellationToken = default) => throw new InvalidOperationException("não deveria elevar");
    }
}
