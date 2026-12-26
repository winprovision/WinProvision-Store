// Testes das opções de instalação: herança, política de segurança, resolução do pedido e comandos pré-operação.
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Contracts.Providers;
using WinProvision.Contracts.Settings;
using WinProvision.Core.Process;
using WinProvision.Orchestration;
using WinProvision.Platform.InstallOptions;
using Xunit;

namespace WinProvision.Platform.Tests;

using InstallOptions = WinProvision.Contracts.Packages.InstallOptions;

public sealed class InstallOptionsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wp-options-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        // O Windows libera o .exe de um processo encerrado um pouco depois da saída dele.
        for (var attempt = 1; Directory.Exists(_root); attempt++)
        {
            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (Exception ex) when (attempt < 50 && ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(100);
            }
        }
    }

    private JsonInstallOptionsStore Store() =>
        new(() => Path.Combine(_root, "options.json"), () => Path.Combine(_root, "managers.json"));

    private InstallOptionsPipeline Pipeline(InstallOptionsSettings policy, int exitCode = 0) =>
        new(Store(), new FakeRunner(exitCode), _ => Task.FromResult(policy));

    [Fact]
    public void PackageInheritsManagerDefaultsUntilItHasItsOwn()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "managers.json"), """{"winget":{"InstallDefaults":{"Force":true}}}""");
        var store = Store();

        Assert.True(store.Load("winget", "a").Force);
        Assert.True(store.Load("winget", "a").AbortOnPreInstallFail);

        store.Save("winget", "a", new InstallOptions("2.0") { Architecture = "x64" });
        Assert.Equal("x64", Store().Load("winget", "a").Architecture);
        Assert.False(Store().Load("winget", "a").Force);

        store.Save("winget", "a", new InstallOptions(Force: true));
        Assert.DoesNotContain("winget|a", File.ReadAllText(Path.Combine(_root, "options.json")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ResolveDropsWhatPolicyForbidsAndKeepsExplicitRequestValues()
    {
        var options = new InstallOptions("1.0") { InstallParameters = "--foo & calc", PreInstallCommand = "calc" };
        var request = new InstallRequest(new PackageIdentity("winget", "a"), "3.0") { Options = options };

        var denied = await Pipeline(new InstallOptionsSettings())
            .ResolveAsync(request, PackageOperationKind.Install, "A", default);
        Assert.Empty(denied.ExtraArguments);
        Assert.Null(denied.Options!.PreInstallCommand);
        Assert.Equal("3.0", denied.Version);

        var allowed = await Pipeline(new InstallOptionsSettings { AllowCustomArguments = true, AllowPrePostCommands = true })
            .ResolveAsync(request, PackageOperationKind.Install, "A", default);
        Assert.Equal(["--foo", "calc"], allowed.ExtraArguments);
        Assert.Equal("calc", allowed.Options!.PreInstallCommand);
    }

    [Theory]
    [InlineData("winget", false, PackageOperationKind.Update, false)]
    [InlineData("winget", true, PackageOperationKind.Update, true)]
    [InlineData("winget", false, PackageOperationKind.Install, true)]
    [InlineData("choco", false, PackageOperationKind.Update, true)]
    public async Task InheritedLocationOnlyMovesWinGetUpdatesWhenForced(string provider, bool force, PackageOperationKind kind, bool applied)
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "managers.json"),
            """{"ID":{"ForceLocationOnUpdate":FORCE,"InstallDefaults":{"InstallLocation":"D:\\Apps"}}}"""
                .Replace("ID", provider, StringComparison.Ordinal).Replace("FORCE", force ? "true" : "false", StringComparison.Ordinal));

        var resolved = await Pipeline(new InstallOptionsSettings())
            .ResolveAsync(new InstallRequest(new PackageIdentity(provider, "a")), kind, "A", default);

        Assert.Equal(applied ? @"D:\Apps" : null, resolved.InstallLocation);
    }

    [Fact]
    public async Task LocationChosenForThePackageAlwaysAppliesToItsUpdates()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "managers.json"), """{"winget":{"InstallDefaults":{"InstallLocation":"D:\\Apps"}}}""");
        Store().Save("winget", "a", new InstallOptions { InstallLocation = @"D:\Apps", FollowDefaults = false });

        var resolved = await Pipeline(new InstallOptionsSettings())
            .ResolveAsync(new InstallRequest(new PackageIdentity("winget", "a")), PackageOperationKind.Update, "A", default);

        Assert.Equal(@"D:\Apps", resolved.InstallLocation);
    }

    [Fact]
    public void ManagerBehaviorIsReadFromTheManagersFile()
    {
        Assert.Equal(new ManagerBehavior(false, false, 0), Store().LoadBehavior("winget"));
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "managers.json"),
            """{"winget":{"ForceLocationOnUpdate":true,"DownloadFullManifest":true,"StuckUpgradeThreshold":5}}""");

        Assert.Equal(new ManagerBehavior(true, true, 5), Store().LoadBehavior("WinGet"));
    }

    [Fact]
    public async Task SavedVersionDoesNotPinUpdates()
    {
        Store().Save("winget", "a", new InstallOptions("1.0"));

        var resolved = await Pipeline(new InstallOptionsSettings())
            .ResolveAsync(new InstallRequest(new PackageIdentity("winget", "a")), PackageOperationKind.Update, "A", default);

        Assert.Null(resolved.Version);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task FailedPreCommandCancelsOnlyWhenAsked(bool abort, bool proceeds)
    {
        var options = new InstallOptions { PreInstallCommand = "exit 1", AbortOnPreInstallFail = abort };

        var result = await Pipeline(new InstallOptionsSettings(), exitCode: 1)
            .RunBeforeAsync(options, PackageOperationKind.Install, null, default);

        Assert.Equal(proceeds, result.IsSuccess);
    }

    /// <summary>Inicia uma cópia sem janela do ping com nome único, que não atende ao pedido educado de fechar.</summary>
    private System.Diagnostics.Process StartStubbornProcess(out string name)
    {
        Directory.CreateDirectory(_root);
        name = "wpkill" + Guid.NewGuid().ToString("N")[..8];
        var exe = Path.Combine(_root, name + ".exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "PING.EXE"), exe);
        return System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, "-n 120 127.0.0.1")
        { CreateNoWindow = true, UseShellExecute = false })!;
    }

    [Fact]
    public async Task StubbornProcessBlocksOperationUnlessForceKillIsAllowed()
    {
        using var process = StartStubbornProcess(out var name);
        try
        {
            var options = new InstallOptions { KillBeforeOperation = name };

            var blocked = await Pipeline(new InstallOptionsSettings { ForceKillProcesses = false })
                .RunBeforeAsync(options, PackageOperationKind.Install, null, default);
            Assert.False(blocked.IsSuccess);
            Assert.Contains(name, blocked.Message);
            Assert.False(process.HasExited);

            var allowed = await Pipeline(new InstallOptionsSettings { ForceKillProcesses = true })
                .RunBeforeAsync(options, PackageOperationKind.Install, null, default);
            Assert.True(allowed.IsSuccess);
            Assert.True(process.HasExited);
        }
        finally
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
    }

    [Theory]
    [InlineData(null, PackageScope.Default, PackageScope.Default)]
    [InlineData(PackageScope.User, PackageScope.Default, PackageScope.User)]
    [InlineData(null, PackageScope.Machine, PackageScope.Machine)]
    public async Task UninstallIgnoresTheScopeInheritedFromTheManager(PackageScope? own, PackageScope asked, PackageScope expected)
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "managers.json"), """{"winget":{"InstallDefaults":{"Scope":2}}}""");
        var identity = new PackageIdentity("winget", "a");
        if (own is { } scope)
            Store().Save("winget", "a", new InstallOptions(Scope: scope) { FollowDefaults = false });
        var pipeline = Pipeline(new InstallOptionsSettings());

        var direct = await pipeline.ResolveAsync(new UninstallRequest(identity, asked), "A", default);
        // A interface manda as opções já carregadas junto com o pedido.
        var fromPage = await pipeline.ResolveAsync(
            new UninstallRequest(identity, asked) { Options = Store().Load("winget", "a") }, "A", default);
        var install = await pipeline.ResolveAsync(new InstallRequest(identity), PackageOperationKind.Install, "A", default);

        Assert.Equal(expected, direct.Scope);
        Assert.Equal(expected, fromPage.Scope);
        Assert.Equal(own ?? PackageScope.Machine, install.Scope);
    }

    [Theory]
    [InlineData(OperationStatus.Failed)]
    [InlineData(OperationStatus.Cancelled)]
    [InlineData(OperationStatus.RequiresElevation)]
    public async Task UninstallBeforeUpdateAlwaysTellsThatThePackageIsGone(OperationStatus install)
    {
        var provider = new RemovesThenStops(new OperationResult(install));
        var registry = new ProviderRegistry();
        registry.Register("fake", () => provider);
        using var orchestrator = new MultiProviderOrchestrator(registry) { InstallOptions = Pipeline(new InstallOptionsSettings()) };

        orchestrator.OperationStarted += run => provider.Cancel = run.Cancel;

        var result = await orchestrator.UpgradeAsync(new InstallRequest(new PackageIdentity("fake", "a"), Scope: PackageScope.Machine)
        {
            Options = new InstallOptions { UninstallBeforeUpdate = true },
        }, description: new OperationDescription("App"));

        Assert.Equal(OperationStatus.Failed, result.Status);
        Assert.Contains("App foi desinstalado", result.Message, StringComparison.Ordinal);
        Assert.Equal(PackageScope.Default, provider.Uninstalled!.Scope);
    }

    [Theory]
    [InlineData(true, OperationStatus.Success)]
    [InlineData(false, OperationStatus.Failed)]
    public async Task UninstallBeforeUpdateAcceptsTheVersionListWhenThereAreNoDetails(bool published, OperationStatus expected)
    {
        var provider = new VersionsOnly(published);
        var registry = new ProviderRegistry();
        registry.Register("fake", () => provider);
        using var orchestrator = new MultiProviderOrchestrator(registry) { InstallOptions = Pipeline(new InstallOptionsSettings()) };

        var result = await orchestrator.UpgradeAsync(new InstallRequest(new PackageIdentity("fake", "a"))
        {
            Options = new InstallOptions { UninstallBeforeUpdate = true },
        });

        Assert.Equal(expected, result.Status);
        Assert.Equal(published, provider.Uninstalled is not null);
    }

    [Theory]
    [InlineData(PackageScope.User, PackageScope.Default)]
    [InlineData(PackageScope.Machine, PackageScope.Machine)]
    [InlineData(PackageScope.Default, PackageScope.Machine)]
    public async Task UninstallBeforeUpdateKeepsAnInstallThatIsOnlyForTheUser(PackageScope installed, PackageScope expected)
    {
        var provider = new RemovesThenStops(OperationResult.Ok(), installed);
        var registry = new ProviderRegistry();
        registry.Register("fake", () => provider);
        using var orchestrator = new MultiProviderOrchestrator(registry) { InstallOptions = Pipeline(new InstallOptionsSettings()) };

        await orchestrator.UpgradeAsync(new InstallRequest(new PackageIdentity("fake", "a"), Scope: PackageScope.Machine)
        {
            Options = new InstallOptions { UninstallBeforeUpdate = true, Scope = PackageScope.Machine },
        });

        Assert.Equal(expected, provider.Requested!.Scope);
    }

    [Theory]
    [InlineData(PackageScope.User, PackageScope.Default, PackageScope.Default)]
    [InlineData(PackageScope.Machine, PackageScope.Default, PackageScope.Machine)]
    [InlineData(PackageScope.User, PackageScope.Machine, PackageScope.Machine)] // pedido explícito
    public async Task UninstallDoesNotUseASavedScopeThatIsNotTheInstalledOne(PackageScope installed, PackageScope asked, PackageScope expected)
    {
        var provider = new RemovesThenStops(OperationResult.Ok(), installed);
        var registry = new ProviderRegistry();
        registry.Register("fake", () => provider);
        using var orchestrator = new MultiProviderOrchestrator(registry) { InstallOptions = Pipeline(new InstallOptionsSettings()) };

        await orchestrator.UninstallAsync(new UninstallRequest(new PackageIdentity("fake", "a"), asked)
        {
            Options = new InstallOptions(Scope: PackageScope.Machine) { FollowDefaults = false },
        });

        Assert.Equal(expected, provider.Uninstalled!.Scope);
    }

    [Fact]
    public async Task MissingProcessIsNotAFailure() =>
        Assert.True((await Pipeline(new InstallOptionsSettings())
            .RunBeforeAsync(new InstallOptions { KillBeforeOperation = "wpnaoexiste" + Guid.NewGuid().ToString("N")[..6] },
                PackageOperationKind.Install, null, default)).IsSuccess);

    [Fact]
    public void FollowingDefaultsKeepsOnlyThePackageUpdateChoices()
    {
        var store = Store();
        store.Save("winget", "a", new InstallOptions { FollowDefaults = true, Force = true, SkipMajorUpdates = true });

        var loaded = Store().Load("winget", "a");
        Assert.False(loaded.Force);
        Assert.True(loaded.SkipMajorUpdates);
        Assert.True(store.LoadOwn("winget", "a")!.Force);

        store.Save("winget", "a", new InstallOptions { FollowDefaults = true });
        Assert.Null(store.LoadOwn("winget", "a"));

        store.Save("winget", "a", new InstallOptions { FollowDefaults = false });
        Assert.NotNull(store.LoadOwn("winget", "a"));
    }

    [Theory]
    [InlineData("1.2.3", "2.0.0", false, true, true)]
    [InlineData("1.2.3", "1.3.0", true, false, true)]
    [InlineData("1.2.3", "1.3.0", false, true, false)]
    [InlineData("1.2.3", "2.0.0", true, false, false)]
    [InlineData("1.0", "1.0.0", true, true, false)]
    [InlineData("Unknown", "2.0", true, true, false)]
    public void SkipsOnlyTheChosenKindOfUpdate(string installed, string available, bool minor, bool major, bool skipped) =>
        Assert.Equal(skipped, new InstallOptions { SkipMinorUpdates = minor, SkipMajorUpdates = major }.SkipsUpdate(installed, available));

    [Fact]
    public void LocationExpandsPlaceholdersWithoutEscapingTheFolder() =>
        Assert.Equal(@"C:\Apps\a.b\My App", InstallOptionsPipeline.ExpandLocation("C:/Apps/%PACKAGE%/%NAME%", @"a\.b", @"My\ App"));

    private sealed class RemovesThenStops(OperationResult install, PackageScope installed = PackageScope.Default) : IPackageProvider
    {
        public string ProviderId => "fake";

        public Action? Cancel { get; set; }

        public UninstallRequest? Uninstalled { get; private set; }

        public InstallRequest? Requested { get; private set; }

        public Task<OperationResult> InstallAsync(InstallRequest request, IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Requested = request;
            if (install.Status == OperationStatus.Cancelled)
                Cancel!();
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(install);
        }

        public Task<OperationResult> UninstallAsync(UninstallRequest request, IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Uninstalled = request;
            return Task.FromResult(OperationResult.Ok());
        }

        public Task<OperationResult> UpgradeAsync(InstallRequest request, IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<OperationResult<bool>> CheckHealthAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<OperationResult<IReadOnlyList<PackageSearchResult>>> SearchAsync(string query, int limit = 25,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<OperationResult<IReadOnlyList<InstalledPackage>>> GetInstalledAsync(CancellationToken cancellationToken = default) =>
            // Depois de desinstalar o escopo já não aparece: precisa ser lido antes.
            Task.FromResult(OperationResults.Ok<IReadOnlyList<InstalledPackage>>(Uninstalled is null
                ? [new InstalledPackage(new PackageIdentity("fake", "a"), "App", "1.0", Scope: installed)]
                : []));

        public Task<OperationResult<IReadOnlyList<InstalledPackage>>> GetUpgradesAsync(bool includeUnknown = false,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    /// <summary>Como o Chocolatey: não informa detalhes, só as versões publicadas.</summary>
    private sealed class VersionsOnly(bool published) : IPackageProvider, IPackageDetailsProvider
    {
        public string ProviderId => "fake";

        public UninstallRequest? Uninstalled { get; private set; }

        public Task<OperationResult<PackageDetails>> GetDetailsAsync(PackageIdentity identity, CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Fail<PackageDetails>(OperationErrorCode.NotSupported, "sem detalhes"));

        public Task<OperationResult<IReadOnlyList<string>>> ListVersionsAsync(PackageIdentity identity, CancellationToken cancellationToken = default) =>
            Task.FromResult(published
                ? OperationResults.Ok<IReadOnlyList<string>>(["2.0"])
                : OperationResults.Fail<IReadOnlyList<string>>(OperationErrorCode.PackageNotFound, "não encontrado"));

        public Task<OperationResult> InstallAsync(InstallRequest request, IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default) => Task.FromResult(OperationResult.Ok());

        public Task<OperationResult> UninstallAsync(UninstallRequest request, IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Uninstalled = request;
            return Task.FromResult(OperationResult.Ok());
        }

        public Task<OperationResult> UpgradeAsync(InstallRequest request, IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<OperationResult<bool>> CheckHealthAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<OperationResult<IReadOnlyList<PackageSearchResult>>> SearchAsync(string query, int limit = 25,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<OperationResult<IReadOnlyList<InstalledPackage>>> GetInstalledAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok<IReadOnlyList<InstalledPackage>>([]));

        public Task<OperationResult<IReadOnlyList<InstalledPackage>>> GetUpgradesAsync(bool includeUnknown = false,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class FakeRunner(int exitCode) : IProcessRunner
    {
        public Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProcessRunResult(exitCode, "", "", false));
    }
}
