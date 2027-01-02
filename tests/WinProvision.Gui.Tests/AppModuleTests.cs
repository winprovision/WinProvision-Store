using WinProvision.Composition;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Provisioning;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using WinProvision.Gui.Features.AppModule;
using WinProvision.Orchestration;
using Xunit;

namespace WinProvision.Gui.Tests;

/// <summary>BLOCO-705: a página do módulo App e o "Aplicar neste PC".</summary>
public sealed class AppModuleTests : IDisposable
{
    private const string Bundle =
        """{"export_version":3,"packages":[{"Id":"a","ManagerName":"WinGet","Source":"winget"},{"Id":"b","ManagerName":"WinGet","Source":"winget"}]}""";

    private readonly string _root = Directory.CreateTempSubdirectory("winprovision-app-tests-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string NewFile(string name, string content = "x")
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, content);
        return path;
    }

    private static AppViewModel NewModel(List<(string?, string?)> applied, OperationResult? result = null) =>
        new(new MultiProviderOrchestrator(new ProviderRegistry()), (collection, office, _, _) =>
        {
            applied.Add((collection, office.FirstOrDefault()));
            return Task.FromResult(result ?? OperationResult.Ok());
        });

    [Fact]
    public void TheChipsFollowTheSources()
    {
        using var orchestrator = new MultiProviderOrchestrator(new ProviderRegistry());
        var app = new AppViewModel(orchestrator, (_, _, _, _) => throw new NotSupportedException())
        {
            GetAppCollectionCount = () => 14,
            GetAppCollectionNames = () => [.. Enumerable.Range(1, 14).Select(i => $"App {i}")],
        };

        Assert.Equal(13, app.CollectionChips.Count);
        Assert.Equal("+2", app.CollectionChips[^1].Name);
        app.RemoveCollectionCommand.Execute(null);
        Assert.False(app.HasCollectionChips);
    }

    [Fact]
    public async Task OpeningACollectionShowsItsPackagesAndAnUnreadableFileKeepsThePreviousOne()
    {
        var model = NewModel([]);
        var good = NewFile("minha.ubundle", Bundle);
        Assert.False(model.ApplyCommand.CanExecute(null));

        await model.OpenCollectionAsync(good);

        Assert.Equal(good, model.CollectionPath);
        Assert.Contains("minha.ubundle", model.CollectionText);
        Assert.Contains("2", model.CollectionText);
        Assert.True(model.ApplyCommand.CanExecute(null));

        await model.OpenCollectionAsync(NewFile("quebrada.ubundle", "isto não é JSON"));

        Assert.Equal(good, model.CollectionPath);
        Assert.True(model.HasStatus);
    }

    [Fact]
    public async Task TheCollectionIsOptionalAndCanBeCleared()
    {
        var model = NewModel([]);
        var none = model.CollectionText;
        Assert.False(model.RemoveCollectionCommand.CanExecute(null));
        await model.OpenCollectionAsync(NewFile("c.ubundle", Bundle));

        model.RemoveCollectionCommand.Execute(null);

        Assert.Null(model.CollectionPath);
        Assert.False(model.HasCollection);
        Assert.Equal(none, model.CollectionText);
    }

    [Fact]
    public async Task TheCollectionOpenInTheAppIsUsedUntilAFileIsChosenOrItIsRemoved()
    {
        var sent = new List<string>();
        var model = new AppViewModel(new MultiProviderOrchestrator(new ProviderRegistry()), (collection, _, _, _) =>
        {
            sent.Add(File.ReadAllText(collection!));
            return Task.FromResult(OperationResult.Ok());
        })
        {
            GetAppCollectionCount = () => 2,
            SerializeAppCollection = () => System.Text.Encoding.UTF8.GetBytes(Bundle),
        };
        Assert.True(model.HasCollection);
        Assert.Contains("2", model.CollectionText);
        Assert.False(model.CanUseAppCollection);

        await model.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(Bundle, Assert.Single(sent));

        var file = NewFile("outra.ubundle", Bundle);
        await model.OpenCollectionAsync(file);
        Assert.Equal(file, model.TakeCollection(_root));
        model.RemoveCollectionCommand.Execute(null);
        Assert.True(model.UsesAppCollection);

        model.RemoveCollectionCommand.Execute(null);
        Assert.False(model.HasCollection);
        Assert.Null(model.TakeCollection(_root));
        Assert.False(model.ApplyCommand.CanExecute(null));

        model.UseAppCollectionCommand.Execute(null);
        Assert.True(model.UsesAppCollection);
    }

    [Fact]
    public void TheOfficePageSelectionIsUsedOnlyWhenTheUserChoseItAndGoesAsUpToTwoFiles()
    {
        var chosen = false;
        var model = NewModel([]);
        model.GetAppOfficeCount = () => 3;
        model.IsAppOfficeChosen = () => chosen;
        model.BuildAppOfficeXmls = () => OperationResults.Ok<IReadOnlyList<string>>(["<a/>", "<b/>"]);

        // Marcado sozinho pelo Office já instalado: não vai sem o usuário pedir.
        Assert.False(model.HasOffice);
        Assert.True(model.CanUseAppOffice);
        Assert.Empty(model.TakeOffice(_root).Value!);

        chosen = true;
        Assert.True(model.UsesAppOffice);
        var files = model.TakeOffice(_root).Value!;
        Assert.Equal(ProvisioningMediaLayout.OfficeXmlFileNames, files.Select(Path.GetFileName));
        Assert.Equal("<b/>", File.ReadAllText(files[1]));

        model.RemoveOfficeCommand.Execute(null);
        Assert.False(model.HasOffice);
        model.UseAppOfficeCommand.Execute(null);
        Assert.True(model.UsesAppOffice);

        var file = NewFile("meu.xml", "<c/>");
        model.OfficePath = file;
        Assert.Equal([file], model.TakeOffice(_root).Value!);
    }

    [Fact]
    public async Task ExportNeedsCollectionAndInstallerAndAnOfflineZipHasNoOnlineExport()
    {
        var model = NewModel([]);
        await model.OpenCollectionAsync(NewFile("c.ubundle", Bundle));
        Assert.False(model.ExportOnlineCommand.CanExecute(null));
        Assert.False(model.ExportOfflineCommand.CanExecute(null));

        model.MsiPath = NewFile("WinProvision.Store-2.0.0-x64.msi");
        Assert.True(model.ExportOnlineCommand.CanExecute(null));
        Assert.True(model.ExportOfflineCommand.CanExecute(null));

        await model.OpenCollectionAsync(NewFile("offline.zip"));
        Assert.False(model.ExportOnlineCommand.CanExecute(null));
        Assert.True(model.ExportOfflineCommand.CanExecute(null));
    }

    [Fact]
    public async Task ApplyAsksFirstAndSendsTheChosenFiles()
    {
        var applied = new List<(string?, string?)>();
        var model = NewModel(applied);
        var office = NewFile("office.xml", "<Configuration/>");
        model.OfficePath = office;

        model.Confirm = () => Task.FromResult(false);
        await model.ApplyCommand.ExecuteAsync(null);
        Assert.Empty(applied);

        model.Confirm = () => Task.FromResult(true);
        await model.ApplyCommand.ExecuteAsync(null);
        Assert.Equal((null, office), Assert.Single(applied));
        Assert.False(model.IsBusy);
    }

    [Fact]
    public async Task OnlineExportWritesTheAppFolder()
    {
        var model = NewModel([]);
        var output = Path.Combine(_root, "midia");
        await model.OpenCollectionAsync(NewFile("c.ubundle", Bundle));
        model.MsiPath = NewFile("WinProvision.Store-2.0.0-x64.msi");
        model.OfficePath = NewFile("meu-office.xml", "<Configuration/>");
        model.PickFolder = () => Task.FromResult<string?>(output);

        await model.ExportOnlineCommand.ExecuteAsync(null);

        var app = Path.Combine(output, "WinProvision", "App");
        Assert.Equal(Bundle, File.ReadAllText(Path.Combine(app, ProvisioningMediaLayout.OnlineCollectionFileName)));
        Assert.True(File.Exists(Path.Combine(app, "WinProvision.Store-2.0.0-x64.msi")));
        Assert.True(File.Exists(Path.Combine(app, ProvisioningMediaLayout.OfficeXmlFileName)));
    }

    private const string Profile =
        """{"schemaVersion":3,"appearance":{"lockScreen":{"image":{"relativePath":"tela.png"}}}}""";

    [Fact]
    public async Task ProfileAloneCanBeAppliedAndExportedWithItsImages()
    {
        var applied = new List<(string?, string?)>();
        var model = NewModel(applied);
        var profile = NewFile("meu-perfil.json", Profile);

        // Sem a imagem ao lado, o perfil não é aceito.
        await model.OpenProfileAsync(profile);
        Assert.Null(model.ProfilePath);
        Assert.True(model.HasStatus);

        NewFile("tela.png", "imagem");
        await model.OpenProfileAsync(profile);
        Assert.True(model.ApplyCommand.CanExecute(null));
        Assert.False(model.ExportOfflineCommand.CanExecute(null));

        model.MsiPath = NewFile("WinProvision.Store-2.0.0-x64.msi");
        model.PickFolder = () => Task.FromResult<string?>(Path.Combine(_root, "midia"));
        await model.ExportOnlineCommand.ExecuteAsync(null);

        var app = Path.Combine(_root, "midia", "WinProvision", "App");
        Assert.Equal(Profile, File.ReadAllText(Path.Combine(app, ProvisioningMediaLayout.ProfileFileName)));
        Assert.True(File.Exists(Path.Combine(app, "tela.png")));
    }

    [Fact]
    public async Task ApplyStagesTheProfileAndItsImages()
    {
        NewFile("tela.png", "imagem");
        var files = new List<string>();
        var runner = new Runner(options =>
        {
            files = [.. Directory.GetFiles(options.Arguments[^1]).Select(path => Path.GetFileName(path)).Order()];
            return new ProcessRunResult(0, "", "", false);
        });
        var launcher = new AppCollectionLauncher(new Elevation(), runner, "winprovision.exe", Path.Combine(_root, "work"));

        var result = await launcher.ApplyAsync(null, [], NewFile("p.json", Profile));

        Assert.True(result.IsSuccess);
        Assert.Equal([ProvisioningMediaLayout.ProfileFileName, "tela.png"], files);
    }

    [Theory]
    [InlineData("c.ubundle", "collection.ubundle", 0, OperationStatus.Success)]
    [InlineData("c.zip", "collection.zip", 3010, OperationStatus.NeedsReboot)]
    [InlineData("c.ubundle", "collection.ubundle", 1, OperationStatus.Failed)]
    public async Task ApplyRunsCollectionApplyElevatedOnAStagedFolder(string source, string staged, int exitCode, OperationStatus expected)
    {
        var work = Path.Combine(_root, "work");
        string? folder = null;
        var files = new List<string>();
        var runner = new Runner(options =>
        {
            Assert.Equal("elevador.exe", options.FileName);
            folder = options.Arguments[^1];
            files = [.. Directory.GetFiles(folder).Select(path => Path.GetFileName(path)).Order()];
            return new ProcessRunResult(exitCode, "", "", false);
        });
        var launcher = new AppCollectionLauncher(new Elevation(), runner, "winprovision.exe", work);

        var result = await launcher.ApplyAsync(NewFile(source), [NewFile("escolhido.xml")], null);

        Assert.Equal(expected, result.Status);
        Assert.Equal([staged, ProvisioningMediaLayout.OfficeXmlFileName], files);
        Assert.False(Directory.Exists(folder), "a pasta de trabalho é apagada depois");
    }

    [Fact]
    public async Task ApplyPassesTheNewUsersOptionToTheCommand()
    {
        var arguments = new List<string>();
        var runner = new Runner(options =>
        {
            arguments = [.. options.Arguments];
            return new ProcessRunResult(0, "", "", false);
        });
        var launcher = new AppCollectionLauncher(new Elevation(), runner, "winprovision.exe", Path.Combine(_root, "work"))
        {
            IncludeNewUsers = () => true,
        };

        var result = await launcher.ApplyAsync(NewFile("c.ubundle", Bundle), [], null);

        Assert.True(result.IsSuccess);
        Assert.Equal("--new-users", arguments[^1]);
    }

    [Fact]
    public async Task ApplyDoesNotRunWithoutAdministratorRights()
    {
        var launcher = new AppCollectionLauncher(new Elevation(refuse: true),
            new Runner(_ => throw new InvalidOperationException("não deveria executar")), "winprovision.exe",
            Path.Combine(_root, "work"));

        var result = await launcher.ApplyAsync(NewFile("c.ubundle", Bundle), [], null);

        Assert.Equal(OperationErrorCode.ElevationRequired, result.ErrorCode);
        Assert.Empty(Directory.GetDirectories(Path.Combine(_root, "work")));
    }

    [Fact]
    public async Task ApplyInAStandardAccountDoesNotAskForAnotherAdministrator()
    {
        var launcher = new AppCollectionLauncher(
            new Elevation(), new Runner(_ => throw new InvalidOperationException("não deveria executar")), "winprovision.exe",
            Path.Combine(_root, "work"), isAdministratorAccount: () => false);

        var result = await launcher.ApplyAsync(NewFile("c.ubundle", Bundle), [], null);

        Assert.Equal(OperationErrorCode.ElevationRequired, result.ErrorCode);
        Assert.Contains("não é administradora", result.Message, StringComparison.Ordinal);
    }

    private sealed class Elevation(bool refuse = false) : IElevationService
    {
        public Task<OperationResult<ElevatedCommand>> PrepareAsync(
            string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken = default)
        {
            Assert.Equal("winprovision.exe", fileName);
            Assert.Equal(["collection", "apply"], arguments.Take(2));
            return Task.FromResult(refuse
                ? OperationResults.Fail<ElevatedCommand>(OperationErrorCode.ElevationRequired, "sem administrador")
                : OperationResults.Ok(new ElevatedCommand("elevador.exe", [fileName, .. arguments])));
        }
    }

    private sealed class Runner(Func<ProcessRunOptions, ProcessRunResult> handler) : IProcessRunner
    {
        public Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default) =>
            Task.FromResult(handler(options));
    }
}
