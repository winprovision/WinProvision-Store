using System.Xml.Linq;
using Microsoft.Win32;
using WinProvision.Contracts.Download;
using WinProvision.Contracts.Execution;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Core.Process;
using WinProvision.Core.Storage;
using WinProvision.Providers.Provisioning.Office;
using Xunit;

namespace WinProvision.Providers.Tests;

public sealed class ProvisioningTests
{
    private const string Sha = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private static string NewTempRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "WinProvision-Tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    [Fact]
    public void OfficeConfigurationXmlIsSilentAndCarriesThePlan()
    {
        var built = OfficeConfigurationBuilder.Build(new OfficeDeploymentPlan("O365ProPlusRetail", ["pt-br"], ["Teams"]));

        var doc = XDocument.Parse(built.Value!);
        Assert.Equal("O365ProPlusRetail", doc.Descendants("Product").Single().Attribute("ID")!.Value);
        Assert.Equal("pt-br", doc.Descendants("Language").Single().Attribute("ID")!.Value);
        Assert.Equal("Teams", doc.Descendants("ExcludeApp").Single().Attribute("ID")!.Value);
        Assert.Equal("None", doc.Descendants("Display").Single().Attribute("Level")!.Value);
    }

    [Fact]
    public void OfficeConfigurationXmlCarriesArchitectureRemoveMsiUpdatesAndCanonicalNames()
    {
        var plan = new OfficeDeploymentPlan(
            "ProPlus2024Volume", ["pt-br", "matchos"], ["onedrive"], "PerpetualVL2024", "32", RemoveMsi: true, UpdatesEnabled: false);

        var doc = XDocument.Parse(OfficeConfigurationBuilder.Build(plan, @"D:\cache").Value!);

        var add = doc.Descendants("Add").Single();
        Assert.Equal("32", add.Attribute("OfficeClientEdition")!.Value);
        Assert.Equal(@"D:\cache", add.Attribute("SourcePath")!.Value);
        Assert.Equal(["pt-br", "MatchOS"], doc.Descendants("Language").Select(e => e.Attribute("ID")!.Value));
        Assert.Equal("OneDrive", doc.Descendants("ExcludeApp").Single().Attribute("ID")!.Value);
        Assert.Single(doc.Descendants("RemoveMSI"));
        Assert.Equal("FALSE", doc.Descendants("Updates").Single().Attribute("Enabled")!.Value);
    }

    [Fact]
    public void OfficeRejectsUnknownArchitecture()
    {
        var built = OfficeConfigurationBuilder.Build(new OfficeDeploymentPlan("O365ProPlusRetail", ["pt-br"], [], Architecture: "86"));

        Assert.Equal(OperationErrorCode.InvalidArgument, built.ErrorCode);
    }

    [Fact]
    public async Task OfficeDownloadRunsSetupDownloadIntoTheRequestedFolder()
    {
        var root = NewTempRoot();
        try
        {
            var work = Path.Combine(root, "work");
            var cache = Path.Combine(root, "cache");
            string? configXml = null;
            var runner = new FakeProcessRunner(o =>
            {
                if (o.FileName.EndsWith("setup.exe", StringComparison.OrdinalIgnoreCase))
                    configXml = File.ReadAllText(o.Arguments[1]);
                return new ProcessRunResult(0, "", "", false);
            });
            var installer = new OfficeInstaller(new ProvisioningFakeDownloads(), runner, work);

            var result = await installer.DownloadAsync(
                new OfficeDeploymentToolSource(new Uri("https://example.invalid/odt.exe"), Sha),
                new OfficeDeploymentPlan("O365ProPlusRetail", ["pt-br"], []),
                cache);

            Assert.True(result.IsSuccess);
            Assert.Equal("/download", runner.Calls[1].Arguments[0]);
            Assert.Equal(cache, XDocument.Parse(configXml!).Descendants("Add").Single().Attribute("SourcePath")!.Value);
            Assert.True(Directory.Exists(cache));
            Assert.Empty(Directory.GetFileSystemEntries(work));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task OfficeDownloadRejectsRelativeFolder()
    {
        var installer = new OfficeInstaller(
            new ProvisioningFakeDownloads(), new FakeProcessRunner(_ => new ProcessRunResult(0, "", "", false)), Path.GetTempPath());

        var result = await installer.DownloadAsync(
            new OfficeDeploymentToolSource(new Uri("https://example.invalid/odt.exe"), Sha),
            new OfficeDeploymentPlan("O365ProPlusRetail", ["pt-br"], []),
            "cache");

        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
    }

    [Fact]
    public void OfficeRejectsInjectedMarkupInProductId()
    {
        var built = OfficeConfigurationBuilder.Build(new OfficeDeploymentPlan("X\"/><Evil", ["pt-br"], []));

        Assert.Equal(OperationErrorCode.InvalidArgument, built.ErrorCode);
    }

    [Fact]
    public async Task OfficeRequiresHttpsAndSha256BeforeAnyDownload()
    {
        var downloads = new ProvisioningFakeDownloads();
        var installer = new OfficeInstaller(downloads, new FakeProcessRunner(_ => new ProcessRunResult(0, "", "", false)), Path.GetTempPath());
        var plan = new OfficeDeploymentPlan("O365ProPlusRetail", ["pt-br"], []);

        var http = await installer.InstallAsync(new OfficeDeploymentToolSource(new Uri("http://example.invalid/odt.exe"), Sha), plan);
        var noHash = await installer.InstallAsync(new OfficeDeploymentToolSource(new Uri("https://example.invalid/odt.exe"), "abc"), plan);

        Assert.Equal(OperationErrorCode.InvalidArgument, http.ErrorCode);
        Assert.Equal(OperationErrorCode.InvalidArgument, noHash.ErrorCode);
        Assert.Empty(downloads.Requests);
    }

    [Fact]
    public async Task OfficeReportsARefusedElevationAsSuch()
    {
        var root = NewTempRoot();
        try
        {
            var runner = new FakeProcessRunner(_ => new ProcessRunResult(999, "", "", false));
            var installer = new OfficeInstaller(new ProvisioningFakeDownloads(), runner, root, new RefusingElevator());

            var result = await installer.InstallAsync(
                new OfficeDeploymentToolSource(new Uri("https://example.invalid/odt.exe"), Sha),
                new OfficeDeploymentPlan("O365ProPlusRetail", ["pt-br"], []));

            Assert.Equal(OperationErrorCode.ElevationRequired, result.ErrorCode);
            Assert.Single(runner.Calls);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class RefusingElevator : WinProvision.Core.Elevation.IElevationService
    {
        public Task<OperationResult<WinProvision.Core.Elevation.ElevatedCommand>> PrepareAsync(
            string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok(new WinProvision.Core.Elevation.ElevatedCommand(
                WinProvision.Core.Elevation.ElevatorCommandLine.ExecutableName, [fileName, .. arguments])));
    }

    [Fact]
    public async Task OfficeVerifiedDownloadThenExtractThenConfigureLeavesNothingOnDisk()
    {
        var root = NewTempRoot();
        try
        {
            var downloads = new ProvisioningFakeDownloads();
            var configExistedDuringSetup = false;
            string? configXml = null;
            var runner = new FakeProcessRunner(o =>
            {
                if (o.FileName.EndsWith("setup.exe", StringComparison.OrdinalIgnoreCase))
                {
                    configExistedDuringSetup = File.Exists(o.Arguments[1]);
                    configXml = File.ReadAllText(o.Arguments[1]);
                }
                return new ProcessRunResult(0, "", "", false);
            });
            var installer = new OfficeInstaller(downloads, runner, root);

            var result = await installer.InstallAsync(
                new OfficeDeploymentToolSource(new Uri("https://example.invalid/odt.exe"), Sha),
                new OfficeDeploymentPlan("O365ProPlusRetail", ["pt-br"], []));

            Assert.True(result.IsSuccess);
            Assert.Equal(Sha, downloads.Requests.Single().ExpectedSha256);
            Assert.Equal(2, runner.Calls.Count);
            Assert.StartsWith("/extract:", runner.Calls[0].Arguments[0]);
            Assert.True(configExistedDuringSetup);
            Assert.Contains("O365ProPlusRetail", configXml);
            Assert.Empty(Directory.GetFileSystemEntries(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // ---------- Orchestrator ----------
}

internal sealed class ProvisioningFakeRegistry : IRegistryService
{
    private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);

    public List<string> Writes { get; } = [];

    private static string Key(RegistryHive hive, string subKey, string valueName) => $"{hive}|{subKey}|{valueName}";

    public string? GetString(RegistryHive hive, string subKey, string valueName, RegistryView view = RegistryView.Default) =>
        _values.TryGetValue(Key(hive, subKey, valueName), out var value) ? value : null;

    public void SetString(RegistryHive hive, string subKey, string valueName, string value, RegistryView view = RegistryView.Default)
    {
        _values[Key(hive, subKey, valueName)] = value;
        Writes.Add(Key(hive, subKey, valueName));
    }

    public void SetDWord(RegistryHive hive, string subKey, string valueName, int value, RegistryView view = RegistryView.Default)
    {
        _values[Key(hive, subKey, valueName)] = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Writes.Add(Key(hive, subKey, valueName));
    }

    public void DeleteValue(RegistryHive hive, string subKey, string valueName, RegistryView view = RegistryView.Default)
    {
        _values.Remove(Key(hive, subKey, valueName));
        Writes.Add("delete " + Key(hive, subKey, valueName));
    }

    public IReadOnlyList<string> GetSubKeyNames(RegistryHive hive, string subKey, RegistryView view = RegistryView.Default)
    {
        var prefix = $"{hive}|{subKey}\\";
        return [.. _values.Keys.Where(key => key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(key => key[prefix.Length..].Split('|', '\\')[0])
            .Distinct(StringComparer.OrdinalIgnoreCase)];
    }
}

/// <summary>Records every package install. <see cref="Respond"/> decides each outcome; success by default.</summary>
internal sealed class ProvisioningFakePackages : IProfilePackageApplier
{
    public List<PackageApplyItem> Calls { get; } = [];

    public Func<PackageApplyItem, OperationResult> Respond { get; set; } = _ => OperationResult.Ok();

    public Task<OperationResult> InstallAsync(
        PackageApplyItem item,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        Calls.Add(item);
        return Task.FromResult(Respond(item));
    }
}

internal sealed class ProvisioningFakeDownloads : IDownloadService
{
    public List<DownloadRequest> Requests { get; } = [];

    public Task<OperationResult> DownloadAsync(
        DownloadRequest request,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        Requests.Add(request);
        return Task.FromResult(OperationResult.Ok());
    }
}
