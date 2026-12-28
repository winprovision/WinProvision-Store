using System.ComponentModel;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using WinProvision.Contracts.Download;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using WinProvision.Core.Tools;
using WinProvision.Extensions.OfflinePackage;
using WinProvision.Providers.InstallerPackages.Catalog;
using WinProvision.Providers.InstallerPackages.Installer;
using WinProvision.Providers.InstallerPackages.Interop;
using WinProvision.Providers.InstallerPackages.Inventory;
using WinProvision.Providers.InstallerPackages.Orchestrator;
using Xunit;

namespace WinProvision.Providers.Tests;

public sealed class InstallerPackagesTests : IDisposable
{
    private const string UpgradeCode = "{11111111-2222-3333-4444-555555555555}";
    private const string ProductCode = "{AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE}";
    private static readonly string SystemExe = Path.Combine(Environment.SystemDirectory, "where.exe");

    private readonly string _root = Directory.CreateTempSubdirectory("wp-installer-tests-").FullName;
    private readonly string _feed;
    private readonly List<ArpEntry> _entries = [];
    private readonly FakeProcessRunner _runner;
    private readonly Elevation _elevation = new();
    private readonly StubHttp _http = new();
    private readonly FeedSourceStore _sources;
    private Func<ProcessRunOptions, int> _onRun = _ => 0;
    private bool _signed = true;

    public InstallerPackagesTests()
    {
        _feed = Directory.CreateDirectory(Path.Combine(_root, "feed")).FullName;
        _runner = new FakeProcessRunner(options => new ProcessRunResult(_onRun(options), "", "", false));
        _sources = new FeedSourceStore(Path.Combine(_root, "data", "sources.json"));
    }

    public void Dispose()
    {
        _http.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private InstallerPackagesOrchestrator Create() => new(
        _sources,
        new FeedReader(new HttpClient(_http, disposeHandler: false), Path.Combine(_root, "data", "cache")),
        new InstalledFeedPackages(new InstallReceipts(Path.Combine(_root, "data", "receipts.json")), () => _entries),
        new FeedPackageInstaller(_runner, _elevation, _http, _ => _signed, _ => Task.CompletedTask, (_, _) => Task.CompletedTask),
        Architecture.X64);

    private static ArpEntry Entry(string key, string name, string version, bool perMachine = true, bool msi = false, string? uninstall = null, string? quiet = null) =>
        new(key, perMachine, name, version, null, uninstall, quiet, msi, false, []);

    private static PackageIdentity Package(string id) => new(InstallerPackagesOrchestrator.Id, id);

    /// <summary>Um .exe de verdade com o manifesto dado.</summary>
    private string Exe(string name, string manifest)
    {
        var path = Path.Combine(_feed, name + ".exe");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Copy(SystemExe, path, overwrite: true);
        File.WriteAllText(Path.ChangeExtension(path, ".json"), manifest);
        return path;
    }

    [Fact]
    public void SourcesAreValidatedAndKept()
    {
        Assert.True(_sources.Add("Empresa", _feed).IsSuccess);
        Assert.False(_sources.Add("empresa", "https://exemplo.test/feed").IsSuccess);
        Assert.False(_sources.Add("Outra", "http://exemplo.test/feed").IsSuccess);
        Assert.False(_sources.Add("Outra", @"pasta\relativa").IsSuccess);
        Assert.False(_sources.Add("-x", _feed).IsSuccess);
        Assert.True(_sources.Add("Web", "https://exemplo.test/feed").IsSuccess);
        Assert.True(_sources.SetAllowUnsigned("web", true).IsSuccess);

        var reloaded = new FeedSourceStore(Path.Combine(_root, "data", "sources.json")).Load();
        Assert.Equal([("Empresa", false), ("Web", true)], reloaded.Select(f => (f.Name, f.AllowUnsigned)));
        Assert.True(_sources.Remove("Empresa").IsSuccess);
        Assert.False(_sources.Remove("Empresa").IsSuccess);
    }

    [Fact]
    public void ACorruptSourceFileIsNeverOverwritten()
    {
        var path = Path.Combine(_root, "data", "sources.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{quebrado");

        Assert.False(_sources.Add("Empresa", _feed).IsSuccess);
        Assert.Equal("{quebrado", File.ReadAllText(path));
    }

    [Fact]
    public async Task WithoutSourcesNothingIsListed()
    {
        var provider = Create();
        Assert.Empty((await provider.SearchAsync("")).Value!);
        Assert.Empty((await provider.GetInstalledAsync()).Value!);
        Assert.True((await provider.CheckHealthAsync()).Value);
    }

    [Fact]
    public async Task AFolderIsReadWithoutAnIndex()
    {
        Exe("ferramenta-1.0", """{ "id": "Empresa.Ferramenta", "name": "Ferramenta", "version": "1.0", "installer": "nsis" }""");
        Exe("sub/ferramenta-2.0", """{ "id": "Empresa.Ferramenta", "name": "Ferramenta", "version": "2.0", "installer": "nsis" }""");
        Exe("arm", """{ "id": "Empresa.Arm", "version": "1.0", "installer": "nsis", "architectures": ["arm64"] }""");
        Exe("uninstall", """{ "id": "Empresa.Uninst", "version": "1.0", "installer": "nsis" }""");
        File.WriteAllText(Path.Combine(_feed, "quebrado.exe"), "não é um executável");
        _sources.Add("Empresa", _feed);
        var provider = Create();

        var found = Assert.Single((await provider.SearchAsync("ferra")).Value!);
        Assert.Equal(("Empresa.Ferramenta", "2.0", "Empresa"), (found.Identity.PackageId, found.Version, found.Identity.Source));
        Assert.Single((await provider.SearchAsync("")).Value!);
        Assert.Equal(["2.0", "1.0"], (await provider.ListVersionsAsync(Package("empresa.ferramenta"))).Value!);
    }

    [Fact]
    public async Task ASilentInstallRunsTheCopyAndRemembersTheFeedVersion()
    {
        Exe("app", """{ "id": "App", "name": "App", "version": "2.0", "installer": "nsis", "uninstallKey": "AppKey" }""");
        _sources.Add("Empresa", _feed);
        var provider = Create();
        string? ran = null;
        _onRun = options =>
        {
            ran = options.FileName;
            Assert.Equal(["/S", "/D=C:\\Meu App"], options.Arguments);
            // O arquivo executado não pode ser trocado depois da conferência.
            Assert.Throws<IOException>(() => File.WriteAllText(options.FileName, "outro"));
            _entries.Add(Entry("AppKey", "App", "2.0.0.777", perMachine: false));
            return 0;
        };

        var result = await provider.InstallAsync(new InstallRequest(Package("App"), CustomArguments: "\"/D=C:\\Meu App\""));

        Assert.True(result.IsSuccess, result.Message);
        Assert.False(File.Exists(ran));
        Assert.Empty(_elevation.Calls);
        Assert.Equal("2.0", Assert.Single((await provider.GetInstalledAsync()).Value!).InstalledVersion);
        Assert.Empty((await provider.GetUpgradesAsync()).Value!);

        // Repetir não reinstala; uma versão nova no feed vira atualização.
        Assert.True((await provider.InstallAsync(new InstallRequest(Package("App")))).IsSuccess);
        Assert.Single(_runner.Calls);
        Exe("app-novo", """{ "id": "App", "name": "App", "version": "3.0", "installer": "nsis", "uninstallKey": "AppKey" }""");
        Assert.Equal("3.0", Assert.Single((await Create().GetUpgradesAsync()).Value!).AvailableVersion);
    }

    [Fact]
    public async Task AnUnsignedInstallerNeedsTheSourceToAllowIt()
    {
        Exe("app", """{ "id": "App", "version": "1.0", "installer": "inno" }""");
        _sources.Add("Empresa", _feed);
        _signed = false;
        var provider = Create();

        Assert.False((await provider.InstallAsync(new InstallRequest(Package("App")))).IsSuccess);
        Assert.Empty(_runner.Calls);

        Assert.True((await provider.SetSourceTrustedAsync("Empresa", true)).IsSuccess);
        Assert.True((await provider.InstallAsync(new InstallRequest(Package("App")))).IsSuccess);
        Assert.Contains("/VERYSILENT", Assert.Single(_runner.Calls).Arguments);
    }

    [Fact]
    public async Task AnInstallerThatAsksForAdministratorIsRetriedElevated()
    {
        Exe("app", """{ "id": "App", "version": "1.0", "installer": "nsis" }""");
        _sources.Add("Empresa", _feed);
        _onRun = options => options.FileName == Elevation.Tool ? 3010 : throw new Win32Exception(740);

        var result = await Create().InstallAsync(new InstallRequest(Package("App")));

        Assert.Equal(OperationStatus.NeedsReboot, result.Status);
        Assert.Single(_elevation.Calls);
    }

    [Theory]
    [InlineData(1602, OperationStatus.Cancelled)]
    [InlineData(5, OperationStatus.Failed)]
    public async Task ExitCodesAreInterpreted(int code, OperationStatus expected)
    {
        Exe("app", """{ "id": "App", "version": "1.0", "installer": "nsis" }""");
        _sources.Add("Empresa", _feed);
        _onRun = _ => code;
        Assert.Equal(expected, (await Create().InstallAsync(new InstallRequest(Package("App")))).Status);
    }

    [Fact]
    public async Task AnMsiDescribesItselfAndInstallsElevatedForTheMachine()
    {
        Msi.Write(Path.Combine(_feed, "app.msi"), new()
        {
            ["ProductCode"] = ProductCode, ["UpgradeCode"] = UpgradeCode, ["ProductName"] = "Exemplo 3.1 (x64)",
            ["ProductVersion"] = "3.1.0", ["Manufacturer"] = "Empresa", ["ALLUSERS"] = "1",
        });
        _sources.Add("Empresa", _feed);
        var provider = Create();

        var details = (await provider.GetDetailsAsync(Package(UpgradeCode))).Value!;
        Assert.Equal(("Exemplo", "3.1.0", "Empresa"), (details.Name, details.Version, details.Publisher));

        // Ocupado uma vez, o Windows Installer é tentado de novo.
        var attempts = 0;
        _onRun = _ => attempts++ == 0 ? 1618 : 0;
        Assert.True((await provider.InstallAsync(new InstallRequest(Package(UpgradeCode)))).IsSuccess);
        Assert.Equal(2, attempts);
        var (file, arguments) = _elevation.Calls[0];
        Assert.Equal(FeedPackageInstaller.MsiExecPath, file);
        Assert.Equal("/i", arguments[0]);
        Assert.Equal(["/qn", "/norestart", "/l*v"], arguments.Skip(2).Take(3));
    }

    [Fact]
    public void AnMsiWithFilesOutsideItIsRefused()
    {
        var path = Path.Combine(_feed, "externo.msi");
        Msi.Write(path, new() { ["ProductCode"] = ProductCode, ["ProductVersion"] = "1.0" },
            "CREATE TABLE `Media` (`DiskId` SHORT NOT NULL, `LastSequence` LONG NOT NULL, `Cabinet` CHAR(255) PRIMARY KEY `DiskId`)",
            "INSERT INTO `Media` (`DiskId`, `LastSequence`, `Cabinet`) VALUES (1, 1, 'dados.cab')");
        Assert.Contains("dados.cab", Assert.Throws<InvalidDataException>(() => InstallerFile.Read(path)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UninstallSucceedsOnlyWhenTheEntryIsGone()
    {
        Exe("app", """{ "id": "App", "version": "1.0", "installer": "nsis", "uninstallKey": "AppKey" }""");
        _sources.Add("Empresa", _feed);
        _entries.Add(Entry("AppKey", "App", "1.0", perMachine: false, uninstall: $"\"{SystemExe}\" /keep"));
        var provider = Create();

        Assert.False((await provider.UninstallAsync(new UninstallRequest(Package("App")))).IsSuccess);
        Assert.Equal(["/keep", "/S"], Assert.Single(_runner.Calls).Arguments);

        _onRun = _ => { _entries.Clear(); return 0; };
        Assert.True((await provider.UninstallAsync(new UninstallRequest(Package("App")))).IsSuccess);
        var runs = _runner.Calls.Count;
        Assert.True((await provider.UninstallAsync(new UninstallRequest(Package("App")))).IsSuccess);
        Assert.True((await Create().UninstallAsync(new UninstallRequest(Package("App")))).IsSuccess); // outra execução do aplicativo
        Assert.Equal(runs, _runner.Calls.Count);
        Assert.Equal(OperationErrorCode.PackageNotFound, (await provider.UninstallAsync(new UninstallRequest(Package("NaoExiste")))).ErrorCode);
    }

    [Fact]
    public async Task UninstallNeverClaimsAProgramOfTheSameNameIsGone()
    {
        Exe("app", """{ "id": "App", "name": "App", "version": "2.0", "installer": "nsis", "uninstallKey": "AppKey" }""");
        _sources.Add("Empresa", _feed);
        _entries.Add(Entry("OutraChave", "App", "1.0"));

        Assert.Equal(OperationErrorCode.PackageNotFound, (await Create().UninstallAsync(new UninstallRequest(Package("App")))).ErrorCode);
    }

    [Fact]
    public async Task AnUninstallerThatAsksForAdministratorIsRetriedElevated()
    {
        Exe("app", """{ "id": "App", "version": "1.0", "installer": "nsis", "uninstallKey": "AppKey" }""");
        _sources.Add("Empresa", _feed);
        _entries.Add(Entry("AppKey", "App", "1.0", perMachine: false, uninstall: $"\"{SystemExe}\""));
        _onRun = options => options.FileName == Elevation.Tool ? 3010 : throw new Win32Exception(740);

        var result = await Create().UninstallAsync(new UninstallRequest(Package("App")));

        Assert.Equal(OperationStatus.NeedsReboot, result.Status);
        Assert.Single(_elevation.Calls);
    }

    [Fact]
    public void UninstallPlansFollowTheTechnology()
    {
        var request = new UninstallRequest(Package("x"));
        var msi = FeedPackageInstaller.PlanUninstall(new InstallerDetails(InstallerKind.Msi), Entry(ProductCode, "X", "1", msi: true), request)!;
        Assert.Equal(["/x", ProductCode, "/qn", "/norestart"], msi.Arguments);
        Assert.True(msi.RequiresElevation);

        var quiet = Entry("k", "X", "1", uninstall: $"\"{SystemExe}\"", quiet: $"\"{SystemExe}\" /quieto");
        Assert.Equal(["/quieto"], FeedPackageInstaller.PlanUninstall(new InstallerDetails(InstallerKind.Exe), quiet, request)!.Arguments);
        Assert.Equal(["/feed"], FeedPackageInstaller.PlanUninstall(new InstallerDetails(InstallerKind.Exe, UninstallArguments: "/feed"), quiet, request)!.Arguments);
        // Sem parâmetro silencioso conhecido, não abre um desinstalador escondido esperando resposta.
        Assert.Null(FeedPackageInstaller.PlanUninstall(new InstallerDetails(InstallerKind.Exe), quiet with { QuietUninstallString = null }, request));
        Assert.NotNull(FeedPackageInstaller.PlanUninstall(new InstallerDetails(InstallerKind.Exe), quiet with { QuietUninstallString = null }, request with { Silent = false }));
    }

    [Fact]
    public void AnExeIsMatchedByNameAndPublisherAndAnMsiNeverByName()
    {
        FeedItem Item(InstallerKind kind, string? publisher) =>
            new("x", "Exemplo", "2.0", new Uri("https://exemplo.test/x"), null, 0, [], new InstallerDetails(kind, publisher));
        var entry = Entry("k", "Exemplo 2.0 (x64)", "2.0") with { Publisher = "Empresa SA" };

        Assert.Same(entry, InstalledMatcher.Find(Item(InstallerKind.Nsis, "Empresa Ltda"), [entry]));
        Assert.Null(InstalledMatcher.Find(Item(InstallerKind.Nsis, "Outra"), [entry]));
        Assert.Null(InstalledMatcher.Find(Item(InstallerKind.Nsis, "Empresa"), [entry with { DisplayName = "Exemplo 1.4" }]));
        Assert.Null(InstalledMatcher.Find(Item(InstallerKind.Msi, "Empresa"), [entry]));
    }

    [Fact]
    public async Task AnIndexedFolderWorksAsAWebFeed()
    {
        var exe = Exe("sub/meu app", """{ "id": "App", "name": "App", "version": "1.0", "installer": "nsis", "uninstallKey": "AppKey" }""");
        File.WriteAllText(Path.Combine(_feed, "ruim.exe"), "x");
        File.WriteAllText(Path.Combine(_feed, "index.json"), """{ "version": 1, "packages": [{ "id": "mac" }] }""");
        var report = await FeedIndexWriter.WriteAsync(_feed);
        Assert.Equal("sub/meu app.exe", Assert.Single(report.Packages).File);
        Assert.Equal("ruim.exe", Assert.Single(report.Skipped).File);
        using (var index = JsonDocument.Parse(File.ReadAllBytes(report.IndexPath)))
            Assert.Equal("mac", index.RootElement.GetProperty("packages")[0].GetProperty("id").GetString());

        _http.Files["https://exemplo.test/feed/index.json"] = File.ReadAllBytes(report.IndexPath);
        _http.Files["https://exemplo.test/feed/sub/meu%20app.exe"] = File.ReadAllBytes(exe);
        _sources.Add("Web", "https://exemplo.test/feed/");
        var provider = Create();
        Assert.Single((await provider.SearchAsync("app")).Value!);
        Assert.True((await provider.InstallAsync(new InstallRequest(Package("App")))).IsSuccess);

        var target = Path.Combine(_root, "baixados");
        Assert.True((await provider.DownloadInstallerAsync(Package("App"), target)).IsSuccess);
        Assert.Equal(File.ReadAllBytes(exe), File.ReadAllBytes(Path.Combine(target, "meu app.exe")));

        // O conteúdo mudou no servidor sem o índice: recusado antes de executar.
        _http.Files["https://exemplo.test/feed/sub/meu%20app.exe"] = [1, 2, 3];
        Assert.Equal(OperationErrorCode.HashMismatch, (await provider.InstallAsync(new InstallRequest(Package("App"), Force: true))).ErrorCode);
        Assert.Single(_runner.Calls);
    }

    [Fact]
    public async Task AnUnreachableWebFeedKeepsItsListingButNeverInstallsFromIt()
    {
        Exe("app", """{ "id": "App", "version": "1.0", "installer": "nsis", "uninstallKey": "AppKey" }""");
        _http.Files["https://exemplo.test/feed/index.json"] = File.ReadAllBytes((await FeedIndexWriter.WriteAsync(_feed)).IndexPath);
        _sources.Add("Web", "https://exemplo.test/feed");
        Assert.Single((await Create().SearchAsync("")).Value!);

        _http.Files.Clear();
        _entries.Add(Entry("AppKey", "App", "0.9"));
        var restarted = Create();
        Assert.Single((await restarted.GetInstalledAsync()).Value!);
        Assert.False((await restarted.UpgradeAsync(new InstallRequest(Package("App")))).IsSuccess);
        Assert.Empty(_runner.Calls);
    }

    [Fact]
    public async Task ABrokenSourceFailsTheInstalledListInsteadOfHidingPackages()
    {
        _sources.Add("Sumiu", Path.Combine(_root, "nao-existe"));
        var result = await Create().GetInstalledAsync();
        Assert.False(result.IsSuccess);
        Assert.Contains("Sumiu", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnInstallerWithoutKnownSwitchesIsListedAndOnlyInstallsWithItsWindow()
    {
        Exe("app", """{ "id": "App", "version": "1.0" }""");
        _sources.Add("Empresa", _feed);
        var provider = Create();

        Assert.Single((await provider.SearchAsync("")).Value!);
        Assert.True(await provider.RequiresInteractiveAsync(Package("App")));
        Assert.Contains("sem instalação silenciosa", (await provider.GetDetailsAsync(Package("App"))).Value!.InstallerType, StringComparison.Ordinal);

        var silent = await provider.InstallAsync(new InstallRequest(Package("App")));
        Assert.Equal(OperationErrorCode.NotSupported, silent.ErrorCode);
        Assert.Empty(_runner.Calls);

        _onRun = options =>
        {
            Assert.Empty(options.Arguments);
            return 0;
        };
        var shown = await provider.InstallAsync(new InstallRequest(Package("App"), Silent: false));
        Assert.True(shown.IsSuccess, shown.Message);
        Assert.Single(_runner.Calls);
    }

    [Fact]
    public async Task AKnownKindDoesNotNeedTheWindow()
    {
        Exe("app", """{ "id": "App", "version": "1.0", "installer": "nsis" }""");
        _sources.Add("Empresa", _feed);
        Assert.False(await Create().RequiresInteractiveAsync(Package("App")));
    }

    [Fact]
    public async Task UnreadableFilesAreReportedAndUnknownSwitchesStayOutOfTheWebIndex()
    {
        Exe("app", """{ "id": "App", "version": "1.0" }""");
        File.WriteAllText(Path.Combine(_feed, "quebrado.exe"), "não é um executável");
        _sources.Add("Empresa", _feed);

        Assert.StartsWith("quebrado.exe: ", Assert.Single(await Create().GetSourceProblemsAsync()), StringComparison.Ordinal);

        var report = await FeedIndexWriter.WriteAsync(_feed);
        Assert.Empty(report.Packages);
        Assert.Equal(2, report.Skipped.Count);
    }

    [Fact]
    public async Task AProgramRegisteredUnderAnotherNameIsLearnedFromTheInstall()
    {
        Exe("app", """{ "id": "App", "name": "App Installer", "version": "2.0", "publisher": "Empresa" }""");
        _sources.Add("Empresa", _feed);
        _entries.Add(Entry("Antigo", "Outro programa", "1.0"));
        _onRun = _ =>
        {
            _entries.Add(new ArpEntry("AppNeo", false, "App Neo", null, "Empresa", null, null, false, false, []));
            return 0;
        };

        var result = await Create().InstallAsync(new InstallRequest(Package("App"), Silent: false));

        Assert.True(result.IsSuccess, result.Message);
        var installed = Assert.Single((await Create().GetInstalledAsync()).Value!);
        Assert.Equal(("App", "2.0"), (installed.Identity.PackageId, installed.InstalledVersion));
        Assert.Empty((await Create().GetUpgradesAsync()).Value!);
    }

    [Fact]
    public async Task TwoNewProgramsAreNotGuessed()
    {
        Exe("app", """{ "id": "App", "version": "2.0", "publisher": "Empresa" }""");
        _sources.Add("Empresa", _feed);
        _onRun = _ =>
        {
            _entries.Add(new ArpEntry("Um", false, "Um", null, "Empresa", null, null, false, false, []));
            _entries.Add(new ArpEntry("Dois", false, "Dois", null, "Empresa", null, null, false, false, []));
            return 0;
        };

        Assert.True((await Create().InstallAsync(new InstallRequest(Package("App"), Silent: false))).IsSuccess);
        Assert.Empty((await Create().GetInstalledAsync()).Value!);
    }

    private static string WinGetYaml(string sha, string type, string extra = "") => $"""
        PackageIdentifier: Empresa.App
        PackageVersion: '2.0'
        PackageName: App
        Publisher: Empresa
        InstallerSwitches:
          Custom: /ALLUSERS
        Installers:
        - Architecture: x64
          InstallerType: {type}
          InstallerSha256: {sha}
          ElevationRequirement: elevationRequired
          ProductCode: AppKey
          InstallerSuccessCodes:
          - 7
          - 3010
          ExpectedReturnCodes:
          - InstallerReturnCode: 8
            ReturnResponse: rebootRequiredToFinish
        {extra}
        """;

    [Theory]
    [InlineData(7, OperationStatus.Success)]
    [InlineData(8, OperationStatus.NeedsReboot)]
    [InlineData(3010, OperationStatus.NeedsReboot)]
    public async Task AWinGetManifestBecomesAWorkingSidecar(int exitCode, OperationStatus expected)
    {
        var path = Exe("app", "{}");
        var sha = await FileHashing.Sha256FileAsync(path);
        var converted = WinGetSidecar.Convert(WinGetYaml(sha, "nullsoft"), "app.exe", sha);
        Assert.True(converted.IsSuccess, converted.Message);
        File.WriteAllText(Path.ChangeExtension(path, ".json"), converted.Value);
        _sources.Add("Empresa", _feed);
        var provider = Create();
        _onRun = _ => exitCode;

        var result = await provider.InstallAsync(new InstallRequest(Package("Empresa.App")));

        Assert.Equal(expected, result.Status);
        // Escopo de máquina: passa pelo elevador, com o silencioso do NSIS e o argumento fixo do manifesto.
        Assert.Equal(["/S", "/ALLUSERS"], Assert.Single(_elevation.Calls).Arguments);
    }

    [Theory]
    [InlineData("portable", "app.exe", OperationErrorCode.NotSupported)]
    [InlineData("zip", "app.zip", OperationErrorCode.NotSupported)]
    [InlineData("exe", "app.exe", OperationErrorCode.NotSupported)]
    [InlineData("inno", "app.msix", OperationErrorCode.NotSupported)]
    public void WhatCannotBeInstalledOfflineIsRefusedWithAReason(string type, string file, OperationErrorCode expected)
    {
        var sha = new string('a', 64);
        var converted = WinGetSidecar.Convert(WinGetYaml(sha, type), file, sha);
        Assert.Equal(expected, converted.ErrorCode);
        Assert.Contains("Empresa.App", converted.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AFileThatDoesNotMatchTheManifestIsRefused()
    {
        var yaml = WinGetYaml(new string('a', 64), "inno");
        Assert.Equal(OperationErrorCode.HashMismatch, WinGetSidecar.Convert(yaml, "app.exe", new string('b', 64)).ErrorCode);
        Assert.Equal(OperationErrorCode.CatalogError, WinGetSidecar.Convert("[", "app.exe", new string('a', 64)).ErrorCode);
    }

    [Fact]
    public async Task TheOfflineZipCarriesInstallersThatInstallFromTheExtractedFolder()
    {
        Exe("proprio", """{ "id": "Proprio", "name": "Proprio", "version": "1.0", "installer": "nsis", "uninstallKey": "ProprioKey" }""");
        _sources.Add("Empresa", _feed);
        var provider = Create();
        var builder = new OfflinePackageBuilder(async (request, directory, token) =>
        {
            if (request.ProviderId == InstallerPackagesOrchestrator.Id)
                return await provider.DownloadForOfflineAsync(Package(request.PackageId), directory, cancellationToken: token);
            if (request.ProviderId != "winget")
                return OperationResult.Fail(OperationErrorCode.NotSupported, "não entra");

            // Como o winget download: instalador e .yaml, com as dependências numa subpasta.
            async Task Put(string folder, string name, string type)
            {
                Directory.CreateDirectory(folder);
                var exe = Path.Combine(folder, name + ".exe");
                File.Copy(SystemExe, exe);
                var yaml = WinGetYaml(await FileHashing.Sha256FileAsync(exe, token), type);
                File.WriteAllText(Path.Combine(folder, name + ".yaml"), yaml);
            }

            await Put(directory, "App_2.0", request.PackageId == "Portatil" ? "portable" : "inno");
            await Put(Path.Combine(directory, "Dependencies"), "Runtime_1.0", "burn");
            return OperationResult.Ok();
        });
        var zip = Path.Combine(_root, "saida", "pacote.zip");

        var report = await builder.BuildAsync(
        [
            new OfflineRequest(InstallerPackagesOrchestrator.Id, "Proprio", "Proprio"),
            new OfflineRequest("winget", "Empresa.App", "App", "1.5"),
            new OfflineRequest("winget", "Portatil", "Portátil"),
            new OfflineRequest("msstore", "9ABC", "Da loja"),
        ], zip);

        Assert.Equal(zip, report.ZipPath);
        Assert.Equal(["Proprio", "Empresa.App"], report.Items.Select(i => i.PackageId));
        Assert.Equal(["Portatil", "9ABC"], report.Skipped.Select(i => i.PackageId));
        Assert.Contains("1.5", report.Items[1].Note, StringComparison.Ordinal);

        var extracted = Path.Combine(_root, "extraido");
        ZipFile.ExtractToDirectory(zip, extracted);
        var index = JsonSerializer.Deserialize(File.ReadAllBytes(Path.Combine(extracted, "offline.json")), OfflineIndexJsonContext.Default.OfflineIndex)!;
        foreach (var file in index.Files)
            Assert.Equal(file.Sha256, await FileHashing.Sha256FileAsync(Path.Combine(extracted, file.Path)), ignoreCase: true);
        var dependency = Assert.Single(index.Items[1].Dependencies);
        Assert.Equal("burn", InstallerFile.Read(Path.Combine(extracted, dependency)).Details.Kind.ToString(), ignoreCase: true);

        var own = InstallerFile.Read(Path.Combine(extracted, index.Items[0].File));
        Assert.Equal(("Proprio", "1.0", "ProprioKey"), (own.Id, own.Version, own.Details.UninstallKey));
        Assert.Equal("Empresa.App", InstallerFile.Read(Path.Combine(extracted, index.Items[1].File)).Id);
    }

    [Fact]
    public async Task NoZipIsWrittenWhenNothingCanBeIncluded()
    {
        var builder = new OfflinePackageBuilder((_, _, _) => Task.FromResult(OperationResult.Fail(OperationErrorCode.NotSupported, "não entra")));
        var zip = Path.Combine(_root, "vazio.zip");

        var report = await builder.BuildAsync([new OfflineRequest("choco", "git", "Git")], zip);

        Assert.Null(report.ZipPath);
        Assert.False(File.Exists(zip));
        Assert.Equal("não entra", Assert.Single(report.Skipped).Reason);
    }

    private async Task<string> OfflineZip()
    {
        var builder = new OfflinePackageBuilder(async (request, directory, token) =>
        {
            async Task Put(string folder, string id)
            {
                Directory.CreateDirectory(folder);
                File.Copy(SystemExe, Path.Combine(folder, id + ".exe"));
                File.WriteAllText(Path.Combine(folder, id + ".json"), $$"""{ "id": "{{id}}", "name": "{{id}}", "version": "1.0", "installer": "nsis" }""");
                await Task.CompletedTask;
            }

            // Uma dependência igual nos dois pacotes; o .yaml dá nome à pasta de dependências.
            await Put(directory, request.PackageId);
            var dependencies = Path.Combine(directory, "Dependencies");
            Directory.CreateDirectory(dependencies);
            var exe = Path.Combine(dependencies, "Comum.exe");
            File.Copy(SystemExe, exe);
            File.WriteAllText(Path.ChangeExtension(exe, ".yaml"), WinGetYaml(await FileHashing.Sha256FileAsync(exe, token), "burn"));
            return OperationResult.Ok();
        });
        var zip = Path.Combine(_root, "instalar.zip");
        await builder.BuildAsync([new OfflineRequest("winget", "Um", "Um"), new OfflineRequest("winget", "Dois", "Dois")], zip);
        return zip;
    }

    [Fact]
    public async Task TheOfflineZipInstallsDependenciesFirstAndOnlyOnce()
    {
        var provider = Create();
        using var package = (await OfflinePackageReader.OpenAsync(await OfflineZip())).Value!;

        var steps = (await OfflinePackageInstallation.PlanAsync(package, provider.InspectFileAsync)).Value!;
        var outcomes = await OfflinePackageInstallation.RunAsync(steps, (step, token) => provider.InstallFileAsync(step.Path, false, cancellationToken: token));

        Assert.Equal(["Empresa.App", "Um", "Dois"], steps.Select(s => s.File.Id));
        Assert.All(outcomes, o => Assert.True(o.Result.IsSuccess, o.Result.Message));
        // Nenhuma fonte fica cadastrada.
        Assert.Empty(_sources.Load());
    }

    [Fact]
    public async Task APackageWhoseDependencyFailsIsNotRun()
    {
        var provider = Create();
        using var package = (await OfflinePackageReader.OpenAsync(await OfflineZip())).Value!;
        var steps = (await OfflinePackageInstallation.PlanAsync(package, provider.InspectFileAsync)).Value!;
        var ran = new List<string>();

        var outcomes = await OfflinePackageInstallation.RunAsync(steps, (step, _) =>
        {
            ran.Add(step.File.Id);
            return Task.FromResult(OperationResult.Fail(OperationErrorCode.ProcessNonZeroExit, "falhou"));
        });

        Assert.Equal(["Empresa.App"], ran);
        Assert.All(outcomes, o => Assert.False(o.Result.IsSuccess));
    }

    [Theory]
    [InlineData("../fora.txt", OperationErrorCode.CatalogError)]
    [InlineData("instaladores/0001/extra.json", OperationErrorCode.HashMismatch)]
    public async Task ATamperedZipIsRefusedBeforeAnythingRuns(string added, OperationErrorCode expected)
    {
        var zip = await OfflineZip();
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Update))
            archive.CreateEntry(added);

        var opened = await OfflinePackageReader.OpenAsync(zip);

        Assert.Null(opened.Value);
        Assert.Equal(expected, opened.ErrorCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyANativeCliGoesIntoTheZipWithTheScript(bool ordinaryBuild)
    {
        var app = Directory.CreateDirectory(Path.Combine(_root, "app-" + ordinaryBuild)).FullName;
        File.WriteAllText(Path.Combine(app, "winprovision.exe"), "cli");
        Directory.CreateDirectory(Path.Combine(app, "Tools", "gsudo", "win-x64"));
        File.WriteAllText(Path.Combine(app, "Tools", "gsudo", "tool.json"), "{}");
        Directory.CreateDirectory(Path.Combine(app, "Tools", "pinget"));
        File.WriteAllText(Path.Combine(app, "Tools", "pinget", "pinget.exe"), "outro");
        if (ordinaryBuild)
            File.WriteAllText(Path.Combine(app, "winprovision.runtimeconfig.json"), "{}");
        var builder = new OfflinePackageBuilder((_, directory, _) =>
        {
            File.Copy(SystemExe, Path.Combine(directory, "um.exe"));
            File.WriteAllText(Path.Combine(directory, "um.json"), """{ "id": "Um", "name": "Um", "version": "1.0", "installer": "nsis" }""");
            return Task.FromResult(OperationResult.Ok());
        }, app);
        var zip = Path.Combine(_root, $"autonomo-{ordinaryBuild}.zip");

        var report = await builder.BuildAsync([new OfflineRequest("winget", "Um", "Um")], zip);

        Assert.Equal(!ordinaryBuild, report.Standalone);
        var folder = Path.Combine(_root, "solto-" + ordinaryBuild);
        ZipFile.ExtractToDirectory(zip, folder);
        Assert.Equal(!ordinaryBuild, File.Exists(Path.Combine(folder, "Instalar.cmd")));
        Assert.Equal(!ordinaryBuild, File.Exists(Path.Combine(folder, "app", "Tools", "gsudo", "tool.json")));
        Assert.False(Directory.Exists(Path.Combine(folder, "app", "Tools", "pinget")));

        // A pasta extraída abre como o ZIP e continua lá depois.
        using (var opened = (await OfflinePackageReader.OpenAsync(folder)).Value)
            Assert.NotNull(opened);
        Assert.True(File.Exists(Path.Combine(folder, "offline.json")));

        // Para a mídia do WinPE, o mesmo pacote vai sem o aplicativo e continua válido.
        var lean = Path.Combine(_root, $"enxuto-{ordinaryBuild}.zip");
        Assert.Equal(!ordinaryBuild, await OfflinePackageBuilder.CopyWithoutApplicationAsync(zip, lean));
        Assert.Equal(!ordinaryBuild, File.Exists(lean));
        if (ordinaryBuild)
            return;
        using (var archive = ZipFile.OpenRead(lean))
            Assert.All(archive.Entries, entry => Assert.True(entry.FullName == "offline.json" || entry.FullName.StartsWith("instaladores/", StringComparison.Ordinal)));
        using (var opened = (await OfflinePackageReader.OpenAsync(lean)).Value)
            Assert.NotNull(opened);
    }

    [Fact]
    public void PerUserItemsWaitForTheFirstLogon()
    {
        OfflineStep Step(string id, bool perUser) => new(id, new WinProvision.Contracts.Providers.PackageFileInfo(id, id, "1.0", null, null, false, perUser), false, []);
        OfflineStep[] steps = [Step("maquina", false), Step("usuario", true)];

        Assert.Equal(["maquina"], OfflinePackageInstallation.ForPhase(steps, firstLogon: false).Select(s => s.File.Id));
        Assert.Equal(["usuario"], OfflinePackageInstallation.ForPhase(steps, firstLogon: true).Select(s => s.File.Id));
        Assert.Equal("\"C:\\a\\winprovision.exe\" offline install \"C:\\Pacote\" --phase first-logon --yes --allow-unsigned",
            OfflinePackageInstallation.FirstLogonCommand(@"C:\a\winprovision.exe", @"C:\Pacote\", allowUnsigned: true));
    }

    [Fact]
    public void TheFirstLogonTaskRunsWithoutElevationAndExpires()
    {
        var xml = FirstLogonTask.Definition(@"C:\a\winprovision.exe", FirstLogonTask.Arguments(@"C:\Pacote\", true), new DateTime(2026, 1, 1, 12, 0, 0)).ToString();

        Assert.Contains("<RunLevel>LeastPrivilege</RunLevel>", xml);
        Assert.Contains("<DeleteExpiredTaskAfter>PT0S</DeleteExpiredTaskAfter>", xml);
        Assert.Contains("<EndBoundary>2026-01-01T15:00:00</EndBoundary>", xml);
        Assert.Contains("\"C:\\Pacote\" --phase first-logon --yes --relaunched --allow-unsigned", xml);
    }

    [Theory]
    [InlineData("2.0", true)]
    [InlineData("1.0", false)]
    public async Task AFileIsNotInstalledOverTheSameOrANewerProgramWithAnotherProductCode(string installed, bool skipped)
    {
        var path = Path.Combine(_root, "app.exe");
        File.Copy(SystemExe, path);
        File.WriteAllText(Path.ChangeExtension(path, ".json"),
            """{ "id": "App", "name": "Meu App", "version": "1.5", "installer": "nsis", "uninstallKey": "{CODIGO-DA-1.5}" }""");
        _entries.Add(Entry("{OUTRO-CODIGO}", "Meu App", installed));

        Assert.Equal(skipped, (await Create().InspectFileAsync(path)).Value!.Installed);
    }

    [Theory]
    [InlineData("user", true)]
    [InlineData("machine", false)]
    public async Task TheInstallerFileSaysWhetherItIsPerUser(string scope, bool perUser)
    {
        var path = Path.Combine(_root, scope + ".exe");
        File.Copy(SystemExe, path);
        File.WriteAllText(Path.ChangeExtension(path, ".json"),
            $$"""{ "id": "Um", "name": "Um", "version": "1.0", "installer": "nsis", "scope": "{{scope}}" }""");

        Assert.Equal(perUser, (await Create().InspectFileAsync(path)).Value!.PerUser);
    }

    [Fact]
    public async Task AChangedInstallerIsRefused()
    {
        var zip = await OfflineZip();
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Update))
        {
            archive.GetEntry("instaladores/0001/Um.exe")!.Delete();
            archive.CreateEntry("instaladores/0001/Um.exe");
        }

        Assert.Equal(OperationErrorCode.HashMismatch, (await OfflinePackageReader.OpenAsync(zip)).ErrorCode);
    }

    [Theory]
    [InlineData("../fora.exe")]
    [InlineData("https://outro.test/a.exe")]
    [InlineData("/a.exe")]
    [InlineData("a\\b.exe")]
    public void IndexEntriesCannotLeaveTheFeed(string file)
    {
        var json = $$"""{ "version": 1, "windowsPackages": [{ "id": "a", "name": "a", "version": "1", "file": {{JsonSerializer.Serialize(file)}}, "sha256": "{{new string('a', 64)}}", "windows": { "installer": "nsis" } }] }""";
        Assert.Empty(FeedReader.ParseIndex(Encoding.UTF8.GetBytes(json), new Uri("https://exemplo.test/feed/index.json")));
    }

    private sealed class Elevation : IElevationService
    {
        public const string Tool = "elevator.exe";

        public List<(string File, IReadOnlyList<string> Arguments)> Calls { get; } = [];

        public Task<OperationResult<ElevatedCommand>> PrepareAsync(string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken = default)
        {
            Calls.Add((fileName, arguments));
            return Task.FromResult(OperationResults.Ok(new ElevatedCommand(Tool, [fileName, .. arguments])));
        }
    }

    /// <summary>Servidor em memória; como serviço de download confere o hash igual ao real.</summary>
    private sealed class StubHttp : HttpMessageHandler, IDownloadService
    {
        public Dictionary<string, byte[]> Files { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(Files.TryGetValue(request.RequestUri!.AbsoluteUri, out var body)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));

        public async Task<OperationResult> DownloadAsync(DownloadRequest request, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            await File.WriteAllBytesAsync(request.DestinationPath, Files[request.Source.AbsoluteUri], cancellationToken);
            return await FileHashing.Sha256FileAsync(request.DestinationPath, cancellationToken) == request.ExpectedSha256
                ? OperationResult.Ok()
                : OperationResult.Fail(OperationErrorCode.HashMismatch, "hash");
        }
    }

    /// <summary>Grava um .msi mínimo com a API do Windows Installer; nunca é instalado.</summary>
    private static class Msi
    {
        public static void Write(string path, Dictionary<string, string> properties, params string[] queries)
        {
            Check(MsiOpenDatabase(path, 3, out var database));
            try
            {
                Execute(database, "CREATE TABLE `Property` (`Property` CHAR(72) NOT NULL, `Value` LONGCHAR NOT NULL LOCALIZABLE PRIMARY KEY `Property`)");
                foreach (var (key, value) in properties)
                    Execute(database, $"INSERT INTO `Property` (`Property`, `Value`) VALUES ('{key}', '{value}')");
                foreach (var query in queries)
                    Execute(database, query);
                Check(MsiGetSummaryInformation(database, null, 2, out var summary));
                Check(MsiSummaryInfoSetProperty(summary, 7, 30, 0, 0, "x64;1033"));
                Check(MsiSummaryInfoPersist(summary));
                Check(MsiCloseHandle(summary));
                Check(MsiDatabaseCommit(database));
            }
            finally
            {
                Check(MsiCloseHandle(database));
            }
        }

        private static void Execute(nint database, string query)
        {
            Check(MsiDatabaseOpenView(database, query, out var view));
            try
            {
                Check(MsiViewExecute(view, 0));
            }
            finally
            {
                Check(MsiCloseHandle(view));
            }
        }

        private static void Check(uint result) => Assert.Equal(0u, result);

        [DllImport("msi.dll", CharSet = CharSet.Unicode, EntryPoint = "MsiOpenDatabaseW")]
        private static extern uint MsiOpenDatabase(string path, nint persist, out nint database);

        [DllImport("msi.dll", CharSet = CharSet.Unicode, EntryPoint = "MsiDatabaseOpenViewW")]
        private static extern uint MsiDatabaseOpenView(nint database, string query, out nint view);

        [DllImport("msi.dll")]
        private static extern uint MsiViewExecute(nint view, nint record);

        [DllImport("msi.dll")]
        private static extern uint MsiDatabaseCommit(nint database);

        [DllImport("msi.dll", CharSet = CharSet.Unicode, EntryPoint = "MsiGetSummaryInformationW")]
        private static extern uint MsiGetSummaryInformation(nint database, string? path, uint updateCount, out nint summary);

        [DllImport("msi.dll", CharSet = CharSet.Unicode, EntryPoint = "MsiSummaryInfoSetPropertyW")]
        private static extern uint MsiSummaryInfoSetProperty(nint summary, uint property, uint dataType, int integer, nint fileTime, string? value);

        [DllImport("msi.dll")]
        private static extern uint MsiSummaryInfoPersist(nint summary);

        [DllImport("msi.dll")]
        private static extern uint MsiCloseHandle(nint handle);
    }
}
