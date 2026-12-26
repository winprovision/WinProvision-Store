using System.Net;
using System.Text;
using WinProvision.Contracts.Execution;
using WinProvision.Contracts.Packages;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using WinProvision.Engine.Base.Bundles;
using WinProvision.Engine.Base.NuGet;
using WinProvision.Engine.Base.PowerShell;
using WinProvision.Providers.PowerShell.Bootstrap;
using WinProvision.Providers.PowerShell.Installer;
using WinProvision.Providers.PowerShell.Interop;
using WinProvision.Providers.PowerShell7.Bootstrap;
using WinProvision.Providers.PowerShell7.Installer;
using WinProvision.Providers.PowerShell7.Interop;
using Xunit;

namespace WinProvision.Providers.Tests;

public sealed class PowerShellTests
{
    private sealed class NoProcess : IProcessRunner
    {
        public Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Nenhum processo deveria ser iniciado.");
    }

    private sealed class NoElevation : IElevationService
    {
        public Task<WinProvision.Contracts.Operations.OperationResult<ElevatedCommand>> PrepareAsync(
            string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Nenhuma elevação deveria ser pedida.");
    }

    private sealed class Pages(params string[] bodies) : HttpMessageHandler
    {
        private int _next;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(bodies[_next++], Encoding.UTF8) });
    }

    private static readonly PackageIdentity Module = new("winps", "Pester", "PSGallery");

    private static string Feed(string id, string version, string? next = null) => $"""
        <feed xmlns="http://www.w3.org/2005/Atom" xmlns:d="http://schemas.microsoft.com/ado/2007/08/dataservices"
              xmlns:m="http://schemas.microsoft.com/ado/2007/08/dataservices/metadata">
          <title type="text">Search</title>
          <entry>
            <title type="text">{id}</title>
            <content />
            <m:properties><d:Version>{version}</d:Version><d:Description>Desc de {id}</d:Description></m:properties>
          </entry>
          {(next is null ? "" : $"<link rel=\"next\" href=\"{next}\" />")}
        </feed>
        """;

    [Fact]
    public async Task GallerySearchReadsEntriesAcrossPages()
    {
        var client = new NuGetLiteClient(new HttpClient(new Pages(
            Feed("Pester", "5.7.1", "https://example.test/next"), Feed("PSReadLine", "2.4.0"))));

        var found = await client.SearchV2Async(PowerShellGalleryCatalog.Gallery, "p", 10);

        Assert.Equal(["Pester 5.7.1", "PSReadLine 2.4.0"], found.Value!.Select(entry => $"{entry.Id} {entry.Version}"));
        Assert.Equal("Desc de Pester", found.Value![0].Field("Description"));
    }

    private sealed class SlowRunner(Task<ProcessRunResult> result) : IProcessRunner
    {
        public int Runs;

        public Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Runs);
            return result;
        }
    }

    [Fact]
    public async Task InstalledAndUpdatesShareOneProcess()
    {
        var output = new TaskCompletionSource<ProcessRunResult>();
        var runner = new SlowRunner(output.Task);
        var inventory = new WinProvision.Providers.PowerShell.Inventory.WindowsPowerShellInventory(
            new WindowsPowerShellHost(runner), new NuGetLiteClient(new HttpClient(new Pages(Feed("Pester", "5.7.1")))));

        var installed = inventory.ListInstalledAsync();
        var upgrades = inventory.ListUpgradesAsync();
        output.SetResult(new ProcessRunResult(0, "Pester\t5.0.0\tPSGallery\tC:\\m\\Pester\r\n", string.Empty, false));

        Assert.Equal("5.0.0", Assert.Single((await installed).Value!).InstalledVersion);
        Assert.Equal("5.7.1", Assert.Single((await upgrades).Value!).AvailableVersion);
        Assert.Equal(1, runner.Runs);
    }

    [Fact]
    public void WinGetUpdatesAreTheInstalledOnesWithANewVersion()
    {
        InstalledPackage Package(string id, string version, string? available) =>
            new(new PackageIdentity("winget", id), id, version, available);
        InstalledPackage[] all = [Package("a", "1", null), Package("b", "1", "2"), Package("c", "Unknown", "2")];

        string[] Ids(bool includeUnknown) => [.. WinProvision.Providers.WinGet.ComCatalog.WinGetComCatalog
            .UpgradesOf(all, includeUnknown).Select(package => package.Identity.PackageId)];

        Assert.Equal(["b"], Ids(false));
        Assert.Equal(["b", "c"], Ids(true));
    }

    [Fact]
    public void ListingKeepsTheHighestVersionAndDerivesTheScope()
    {
        var output = "Pester\t3.4.0\tPSGallery\tC:\\Program Files\\WindowsPowerShell\\Modules\\Pester\\3.4.0\r\n"
            + "Pester\t5.7.1\tPSGallery\tC:\\Users\\a\\Documents\\WindowsPowerShell\\Modules\\Pester\\5.7.1\r\nruido\r\n";

        var package = Assert.Single(PowerShellModuleInventory.Parse("winps", output, "C:\\Program Files"));

        Assert.Equal(("5.7.1", PackageScope.User), (package.InstalledVersion, package.Scope));
    }

    [Theory]
    [InlineData("Pester; Remove-Item C:\\", null, null)]
    [InlineData("Pester", "1.0'; calc", null)]
    [InlineData("Pester", null, "-Verbose; calc")]
    [InlineData("Pester", null, "$(calc)")]
    public void InstallerRefusesValuesThatWouldRunAsCode(string id, string? version, string? custom)
    {
        var installer = new WindowsPowerShellInstaller(new WindowsPowerShellHost(new NoProcess()), new NoElevation());

        var plan = installer.Plan(PowerShellModuleAction.Install, Module with { PackageId = id }, PackageScope.User, version, custom);

        Assert.False(plan.IsSuccess);
    }

    [Fact]
    public void EachEditionUsesItsOwnCmdlets()
    {
        var windows = new WindowsPowerShellInstaller(new WindowsPowerShellHost(new NoProcess()), new NoElevation());
        var core = new PowerShell7Installer(new PowerShell7Host(new NoProcess()), new NoElevation());

        var install = windows.Plan(PowerShellModuleAction.Install, Module, PackageScope.User, "5.7.1", "-AllowClobber").Value;
        var update = windows.Plan(PowerShellModuleAction.Upgrade, Module, PackageScope.User).Value;
        var modern = core.Plan(PowerShellModuleAction.Install, Module, PackageScope.Machine).Value;

        Assert.Equal("Install-Module -Name 'Pester' -Force -Confirm:$false -Repository 'PSGallery' -Scope 'CurrentUser' -RequiredVersion '5.7.1' -AllowClobber",
            PowerShellModuleInstaller.BuildScript(install.Cmdlet, install.Arguments));
        Assert.DoesNotContain("-Scope", update.Arguments);
        Assert.Equal("Install-PSResource", modern.Cmdlet);
        Assert.Contains("PSGallery", modern.Arguments);
        Assert.Contains("AllUsers", modern.Arguments);
    }

    private sealed class StandardUser : IExecutionEnvironment
    {
        public ExecutionContextInfo GetCurrent(ExecutionPhase? phase = null) =>
            new(ExecutionPhase.Interactive, PrivilegeLevel.StandardUser, true, "x64");
    }

    [Fact]
    public async Task BootstrapIsNotReadyWithoutTheNuGetProvider()
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            foreach (var pin in WindowsPowerShellBootstrap.Pins)
            {
                Directory.CreateDirectory(Path.Combine(root, pin.Name));
                File.WriteAllText(Path.Combine(root, pin.Name, pin.Name + ".psd1"), "@{}");
            }

            var bootstrap = new WindowsPowerShellBootstrap(new WindowsPowerShellHost(new NoProcess()), new StandardUser(),
                new HttpClient(), () => [root], () => [root]);
            Assert.Equal("NuGetProviderMissing", (await bootstrap.CheckHealthAsync()).Message);

            var provider = Directory.CreateDirectory(Path.Combine(root, "nuget", "2.8.5.208")).FullName;
            File.WriteAllText(Path.Combine(provider, "Microsoft.PackageManagement.NuGetProvider.dll"), "");
            Assert.True((await bootstrap.CheckHealthAsync()).Value);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private const string EmptyFeed = """<feed xmlns="http://www.w3.org/2005/Atom" />""";

    // O script vai em Base64 no último argumento (-EncodedCommand).
    private static bool IsUninstall(ProcessRunOptions options) =>
        Encoding.Unicode.GetString(Convert.FromBase64String(options.Arguments[^1])).Contains("Uninstall-Module", StringComparison.Ordinal);

    [Theory]
    [InlineData("Pester", true)]
    [InlineData("NaoExiste", false)]
    public async Task UninstallingAModuleThatIsGoneSucceedsOnlyForAKnownId(string id, bool known)
    {
        var root = Directory.CreateTempSubdirectory("wp-winps-").FullName;
        try
        {
            foreach (var module in new[] { "PowerShellGet", "PackageManagement" })
                File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(root, module, "9.9.9")).FullName, module + ".psd1"), "");
            var provider = Directory.CreateDirectory(Path.Combine(root, "nuget", "2.8.5.208")).FullName;
            File.WriteAllText(Path.Combine(provider, "Microsoft.PackageManagement.NuGetProvider.dll"), "");

            // Uninstall-Module falha e a listagem vem vazia.
            var runner = new FakeProcessRunner(options => new ProcessRunResult(
                IsUninstall(options) ? 1 : 0, "", "", false));
            var host = new WindowsPowerShellHost(runner);
            var nuget = new NuGetLiteClient(new HttpClient(new Pages(known ? Feed(id, "5.7.1") : EmptyFeed)));
            var orchestrator = new WinProvision.Providers.PowerShell.Orchestrator.WindowsPowerShellOrchestrator(
                new WindowsPowerShellBootstrap(host, new FakeExecutionEnvironment(PrivilegeLevel.StandardUser), new HttpClient(), () => [root], () => [root]),
                host,
                new WinProvision.Providers.PowerShell.Catalog.WindowsPowerShellCatalog(host, nuget),
                new WinProvision.Providers.PowerShell.Inventory.WindowsPowerShellInventory(host, nuget),
                new WindowsPowerShellInstaller(host, new NoElevation()));

            var result = await orchestrator.UninstallAsync(new UninstallRequest(new PackageIdentity("winps", id)));

            Assert.True(known == result.IsSuccess, result.Message);
            Assert.Contains(runner.Calls, IsUninstall);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("5.7.1")]
    public async Task UpdatingAModuleKeepsTheRequestedVersion(string? version)
    {
        var root = Directory.CreateTempSubdirectory("wp-winps-").FullName;
        try
        {
            foreach (var module in new[] { "PowerShellGet", "PackageManagement" })
                File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(root, module, "9.9.9")).FullName, module + ".psd1"), "");
            var provider = Directory.CreateDirectory(Path.Combine(root, "nuget", "2.8.5.208")).FullName;
            File.WriteAllText(Path.Combine(provider, "Microsoft.PackageManagement.NuGetProvider.dll"), "");

            var runner = new FakeProcessRunner(_ => new ProcessRunResult(0, "", "", false));
            var host = new WindowsPowerShellHost(runner);
            var nuget = new NuGetLiteClient(new HttpClient(new Pages(EmptyFeed)));
            var orchestrator = new WinProvision.Providers.PowerShell.Orchestrator.WindowsPowerShellOrchestrator(
                new WindowsPowerShellBootstrap(host, new FakeExecutionEnvironment(PrivilegeLevel.StandardUser), new HttpClient(), () => [root], () => [root]),
                host,
                new WinProvision.Providers.PowerShell.Catalog.WindowsPowerShellCatalog(host, nuget),
                new WinProvision.Providers.PowerShell.Inventory.WindowsPowerShellInventory(host, nuget),
                new WindowsPowerShellInstaller(host, new NoElevation()));
            var request = new InstallRequest(Module, version);

            var result = await orchestrator.UpgradeAsync(request);

            Assert.True(result.IsSuccess, result.Message);
            var script = Encoding.Unicode.GetString(Convert.FromBase64String(
                runner.Calls.Single(call => Script(call).Contains("Update-Module", StringComparison.Ordinal)).Arguments[^1]));
            var manual = orchestrator.BuildInstallCommand(request, update: true).Value!;
            if (version is null)
            {
                Assert.DoesNotContain("-RequiredVersion", script, StringComparison.Ordinal);
                Assert.DoesNotContain("-RequiredVersion", manual, StringComparison.Ordinal);
            }
            else
            {
                // No script o valor é um literal; no comando manual, aspas só quando necessárias.
                Assert.Contains("-RequiredVersion '5.7.1'", script, StringComparison.Ordinal);
                Assert.Contains("-RequiredVersion 5.7.1", manual, StringComparison.Ordinal);
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void PowerShell7UpdateKeepsTheRequestedVersion()
    {
        var core = new PowerShell7Installer(new PowerShell7Host(new NoProcess()), new NoElevation());

        var update = core.Plan(PowerShellModuleAction.Upgrade, Module, PackageScope.User, "5.7.1").Value;

        Assert.Equal("Update-PSResource", update.Cmdlet);
        Assert.Contains("-Version 5.7.1", string.Join(' ', update.Arguments), StringComparison.Ordinal);
    }

    private static string Script(ProcessRunOptions options) =>
        Encoding.Unicode.GetString(Convert.FromBase64String(options.Arguments[^1]));

    [Fact]
    public void PinnedInstallerHasAWellFormedHash()
    {
        if (PowerShell7Package.Official is { } package)
            Assert.True(WinProvision.Core.Tools.FileHashing.IsSha256Hex(package.ExpectedSha256));
    }

    [Theory]
    [InlineData("PowerShell", "winps")]
    [InlineData("PowerShell7", "pwsh")]
    public void UniGetUiManagerNamesMapToProviders(string manager, string provider) =>
        Assert.Equal(provider, PackageBundleCodec.NormalizeProvider(manager));
}
